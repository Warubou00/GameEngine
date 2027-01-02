using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// 自分のシェーダー (SH2)。Assets の「名前.hlsl」。マテリアルの Shader に付けると、そのマテリアルの物をこのシェーダーで描く
//
//   書き方 :
//     // @queue opaque | transparent          (既定 opaque。transparent は不透明の後に遠い順に描く)
//     // @blend opaque | alpha | additive | premultiplied   (既定 : opaque。transparent なら alpha)
//     // @cull back | front | none            (既定 back)
//     // @zwrite on | off                     (既定 : opaque は on / transparent は off)
//     // @depth test | read                   (read : シーンの深度を SceneDepth / SceneWorldPosition で読む。深度のテストはしない。SH3)
//     // @param float     Density   1.0  range(0, 4)
//     // @param color     Tint      (1, 0.5, 0.2, 1)
//     // @param vector    Wind      (1, 0, 0, 0)
//     // @param texture   Noise     white          (2D。white / black / アセットのパス)
//     // @param texture3d Volume    builtin:ValueNoise3D:64   (3D。エンジンが作るノイズ)
//     float4 Surface(SurfaceInput IN)
//     {
//         return float4(Tint.rgb * Density, 1);   // 色 (線形の HDR) と不透明度
//     }
//
//   使える物 (このファイルの前にエンジンが書く) :
//     IN.WorldPosition / LocalPosition / Normal (カメラ側を向いたワールドの法線) / ViewDirection (カメラ → 点) /
//     CameraPosition / UV / Color (頂点の色) / ScreenUV / Time (秒) / LocalToWorld / WorldToLocal (行ベクトル : mul(float4(p, 1), M))
//     v5.4 : ParticleColor / ParticleAge / ParticleRandom / ParticleSize / ParticleVelocity / ParticleCorner (VFX の粒に付けた時。マテリアルでは色 1、他は 0)
//     パラメーターは名前でそのまま (float / float4 の値、テクスチャは Texture2D / Texture3D として Noise.Sample(g_Sampler, uv))
//     Lit(albedo, normal, position, metallic, roughness) : シーンと同じライティング (ライト / 環境光 / 影)
//     MainLight(out direction, out color) : 一番目の平行光源 (光の進む向き / 色 × 強さ)。無ければ false
//     SceneDepth(screenUV) / SceneWorldPosition(screenUV) : @depth read の時だけ (それ以外は 1 = 一番奥)
//     ToLinear(color) : sRGB → 線形 / シーンのシェーダーの関数 / g_Sampler (線形・繰り返し) / g_LinearClamp
//   v7.2 (TS1) で足した物 :
//     // @include "Common.hlsl"              (同じフォルダ / "Assets/..." のファイルをここに入れる。同じファイルは 1 回だけ。中の @param も使える)
//     // @group Shadow                       (この後の @param をインスペクターの折りたためる見出しにまとめる。"// @group" だけで終わり)
//     // @tooltip 影の境目の明るさ           (次の @param の説明。インスペクターで値にマウスを載せると出る)
//     // @if UseRamp  …  // @endif           (間の @param は toggle の UseRamp が ON の時だけ出す。"!UseRamp" で OFF の時。次の @group でも終わる)
//     // @param toggle    UseRamp   0         (チェックボックス。シェーダーでは float の 0 / 1)
//     IN.VertexNormal (補間しただけの法線。カメラ側へ向け直す前) / IN.FrontFacing (表の面か)
//     LightingModel() : 0 Unlit / 1 Lambert / 2 PBR (シーンの照明のモデル)
//     AmbientColor(normal) : 環境光 (線形。Unlit なら 0)
//     MainLightShadow(position, normal) : 一番目の平行光源のシャドーマップの影だけ (1 = 光が当たる / 0 = 影。N・L は含まない)
//     AdditionalLightCount(position) / AdditionalLight(n, position, normal, out direction, out color, out attenuation) :
//       一番目の平行光源の他のライト (点光源 / スポット / 2 つ目からの平行光源)。direction = 点 → ライト、color = 色 × 強さ、
//       attenuation = 距離 / スポットの減衰 × 影。数を先に (同じ position で) 呼ぶこと。無い / 届かないライトは false
//   v7.3 (TS4) で足した物 : 輪郭線のパス (裏面を法線の向きへ押し出す Inverted Hull。不透明の物を描いた後に描く。影には入らない)
//     // @outline on                        (輪郭線を描く。既定 off。@queue opaque の時だけ)
//     // @outline-width  OutlineWidth       (太さ (画面の px) の float のパラメーター。必須。頂点の色の A を掛ける。0 なら描かない)
//     // @outline-offset OutlineOffset      (カメラから遠ざける長さ (ワールド) の float のパラメーター。省略可)
//     // @outline-fade   OutlineFade        (これより遠いと距離に反比例して細くする (ワールドの距離) float のパラメーター。省略可 / 0 = しない)
//     float4 Outline(SurfaceInput IN) { return float4(0, 0, 0, 1); }   (線の色 (線形)。書かなければ黒。IN は Surface と同じ)
//   コンパイルのエラーは「ファイル:行」で Console に出る (書いたファイルの行番号。@include したファイルはそのファイルの行)
// ==========================================================================
public enum ShaderParamType { Float, Color, Vector, Texture, Texture3D }
public enum ShaderBlend { Opaque = 0, Alpha = 1, Additive = 2, Premultiplied = 3 }
public enum ShaderCull { Back = 0, Front = 1, None = 2 }

public sealed record ShaderParam(string Name, ShaderParamType Type, int Slot, Vector4 DefaultValue, string? DefaultTexture, Vector2? Range)
{
    public bool IsTexture => Type is ShaderParamType.Texture or ShaderParamType.Texture3D;
    // v7.2 (TS1) : インスペクターの見せ方 (値の並び / シェーダーの中の型は変わらない)
    public string? Group     { get; init; }   // @group の見出し (null = 見出しの無い所)
    public string? Tooltip   { get; init; }   // @tooltip の説明
    public string? Condition { get; init; }   // @if の toggle の名前 ("!名前" = OFF の時だけ出す)
    public bool    Toggle    { get; init; }   // @param toggle (Type は Float。値は 0 / 1)
}

public sealed class ShaderAsset : IDisposable
{
    public string Path { get; internal set; }
    public IReadOnlyList<ShaderParam> Parameters { get; private set; } = Array.Empty<ShaderParam>();
    public ShaderBlend Blend { get; private set; }
    public ShaderCull  Cull  { get; private set; }
    public bool DepthWrite  { get; private set; } = true;
    public bool Transparent { get; private set; }
    public bool ReadsDepth  { get; private set; }   // @depth read (SH3)
    /// <summary>v7.3 (TS4) : 輪郭線のパスを描くか (@outline on)</summary>
    public bool Outline { get; private set; }
    /// <summary>v7.3 : 輪郭線の太さ (px) / ずらす量 / 薄くなる距離 のパラメーターの名前 (無ければ null)</summary>
    public string? OutlineWidthParam  { get; private set; }
    public string? OutlineOffsetParam { get; private set; }
    public string? OutlineFadeParam   { get; private set; }

    /// <summary>最後のコンパイルのエラー (成功なら null)。前に成功していれば、その時のシェーダーで描き続ける</summary>
    public string? Error { get; private set; }
    /// <summary>コンパイルに成功するたびに増える (パラメーターが変わるとマテリアルが送り直す)</summary>
    public int Version { get; private set; }
    /// <summary>エンジンが作った HLSL (確認用)</summary>
    public string GeneratedSource { get; private set; } = "";

    internal uint Id { get; private set; }
    public bool IsValid => Id != 0;
    private bool _disposed;

    internal ShaderAsset(string path) => Path = path;

    // ---------------------------------------------------------------------
    // 読む / コンパイル
    // ---------------------------------------------------------------------

    private static readonly Regex Directive = new(@"^\s*//\s*@([\w-]+)\s*(.*)$", RegexOptions.Compiled);   // v7.3 : "outline-width" の様に - も
    private static readonly Regex ParamLine = new(@"^(float|color|vector|texture|texture2d|texture3d)\s+([A-Za-z_]\w*)\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RangeText = new(@"range\s*\(\s*([-+0-9.eE]+)\s*,\s*([-+0-9.eE]+)\s*\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ParamToggle = new(@"^toggle\s+([A-Za-z_]\w*)\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);   // v7.2
    private static readonly Regex IncludeLine = new(@"^\s*//\s*@include\s+""([^""]+)""\s*$", RegexOptions.Compiled);                 // v7.2
    private static readonly Regex LineMarker  = new(@"^#line\s+(\d+)\s+""([^""]*)""", RegexOptions.Compiled);                          // v7.2
    // v7.2 : エンジンが書く関数の名前も使えない (以前は Surface / SurfaceInput / Lit / ToLinear / IN / Time だけ)
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "Surface", "SurfaceInput", "Lit", "ToLinear", "IN", "Time", "MainLight", "MainLightShadow", "AdditionalLight", "AdditionalLightCount",
        "AmbientColor", "LightingModel", "SceneDepth", "SceneWorldPosition", "HasSceneDepth", "Outline",
    };

    /// <summary>v7.2 : @include で読むファイル (アセットのパス → 中身。無ければ null)。AssetManager が入れる</summary>
    internal Func<string, string?>? ReadInclude { get; set; }
    /// <summary>v7.2 : 最後のコンパイルで @include したファイル (アセットのパス)。そのファイルが変わるとコンパイルし直す</summary>
    public IReadOnlyList<string> Includes { get; private set; } = Array.Empty<string>();
    private const int MaxIncludeDepth = 8;

    /// <summary>最後にコンパイルしたソース (同じ物はコンパイルし直さない : 保存の度に呼ばれても 1 回)</summary>
    public string? SourceText { get; private set; }
    /// <summary>ノードグラフから作った物か (SH4)。GeneratedSource の前の、グラフが作った HLSL は GraphSource</summary>
    public bool IsGraph => ShaderGraph.IsGraph(Path);
    public string GraphSource { get; private set; } = "";
    /// <summary>グラフの最後の結果 (ノードのエラー / ピンの型。SH4)</summary>
    public ShaderGraphResult? GraphResult { get; private set; }

    /// <summary>ファイルの中身 (.hlsl のソース / .shadergraph.json) でコンパイルする。前と同じ中身なら何もしない</summary>
    public bool CompileFile(string text)
    {
        if (SourceText == text) return Error == null;
        SourceText = text;
        if (!IsGraph) return Compile(text);
        // SH4 : グラフ → HLSL (SH2 の書き方) → いつものコンパイル。グラフのエラーは「node_番号」でノードに戻せる形
        ShaderGraphResult result;
        try { result = ShaderGraph.FromJson(text).Generate(); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            GraphResult = null;
            return fail($"graph:1:1: error: cannot read the graph ({ex.Message})");
        }
        GraphResult = result;
        GraphSource = result.Source;
        if (result.Error != null) return fail(result.Error);
        return Compile(result.Source);
    }

    /// <summary>v7.2 : 同じ中身でもコンパイルし直す (@include したファイルが変わった時)。前に読んだ中身が無ければ false</summary>
    public bool Recompile()
    {
        var text = SourceText;
        if (text == null) return false;
        SourceText = null;
        return CompileFile(text);
    }

    /// <summary>v8.5 : C++ に渡すソースだけを作る (番号は作らない。別のスレッドで使い捨ての ShaderAsset に対して呼ぶ)。エラーなら null</summary>
    internal string? GenerateOnly(string text)
    {
        if (IsGraph)
        {
            var result = ShaderGraph.FromJson(text).Generate();
            if (result.Error != null) return null;
            text = result.Source;
        }
        var includes = new List<string>();
        text = expandIncludes(text, Path, includes, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path }, 0, out var error);
        if (error != null) return null;
        var parsed = parse(text, out error);
        return error != null ? null : generate(parsed, text);
    }

    /// <summary>ソースを読んでコンパイルする。戻り値 = 成功したか (失敗しても前の物があればそれで描く)</summary>
    public bool Compile(string text)
    {
        // v7.2 : @include を中身に置き換える (#line で元のファイルの行を保つ)
        var includes = new List<string>();
        text = expandIncludes(text, Path, includes, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path }, 0, out var includeError);
        Includes = includes;
        if (includeError != null) return fail(includeError);
        var parsed = parse(text, out var parseError);
        if (parseError != null) return fail(parseError);
        GeneratedSource = generate(parsed, text);
        var settings = new NativeMethods.CustomShaderSettings
        {
            Blend = (uint)parsed.Blend, Cull = (uint)parsed.Cull, DepthWrite = parsed.DepthWrite ? 1u : 0u, Transparent = parsed.Transparent ? 1u : 0u,
            ReadDepth = parsed.ReadDepth ? 1u : 0u,
            Outline = parsed.Outline ? 1u : 0u,
            OutlineParams = slotOf(parsed, parsed.OutlineWidth) | slotOf(parsed, parsed.OutlineOffset) << 8 | slotOf(parsed, parsed.OutlineFade) << 16,
        };
        var source = Encoding.UTF8.GetBytes(GeneratedSource + "\0");
        var error = new byte[8192];
        bool ok;
        unsafe
        {
            fixed (byte* s = source)
            fixed (byte* e = error)
            {
                if (Id == 0)
                {
                    Id = NativeMethods.Renderer_CreateCustomShader(s, settings, e, (uint)error.Length);
                    ok = Id != 0;
                }
                else ok = NativeMethods.Renderer_UpdateCustomShader(Id, s, settings, e, (uint)error.Length);
            }
        }
        if (!ok)
        {
            var length = Array.IndexOf(error, (byte)0);
            return fail(Encoding.UTF8.GetString(error, 0, length < 0 ? error.Length : length).Trim());
        }
        Parameters  = parsed.Parameters;
        Blend       = parsed.Blend;
        Cull        = parsed.Cull;
        DepthWrite  = parsed.DepthWrite;
        Transparent = parsed.Transparent;
        ReadsDepth  = parsed.ReadDepth;
        Outline            = parsed.Outline;
        OutlineWidthParam  = parsed.OutlineWidth;
        OutlineOffsetParam = parsed.OutlineOffset;
        OutlineFadeParam   = parsed.OutlineFade;
        Error = null;
        Version++;
        return true;
    }

    // v7.3 : パラメーターの番号 (C++ の OutlineParams の 8 bit。無ければ 0xFF)
    private static uint slotOf(Parsed parsed, string? name)
    {
        if (name == null) return 0xFFu;
        var p = parsed.Parameters.FirstOrDefault(x => x.Name == name);
        return p != null ? (uint)p.Slot : 0xFFu;
    }

    private bool fail(string error)
    {
        Error = error;
        Console.WriteLine($"[Shader] {Path} : compile failed{(IsValid ? " (the previous version is kept)" : "")}");
        foreach (var line in error.Split('\n').Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Take(10)) Console.WriteLine($"  {line.Trim()}");
        return false;
    }

    // ---------------------------------------------------------------------
    // v7.2 (TS1) : @include
    //   "// @include "名前"" の行を、そのファイルの中身に置き換える。前に "#line 1 "ファイル""、後ろに "#line 次の行 "元のファイル"" を書くので、
    //   DXC のエラーも parse のエラーも、そのファイルの行で出る。同じファイルは 1 回だけ入れる (2 回目は空の行)。入れ子は 8 段まで
    // ---------------------------------------------------------------------

    /// <summary>@include の名前 → アセットのパス。"Assets/..." はそのまま、それ以外は書いたファイルのフォルダから ("../" も使える)</summary>
    public static string ResolveIncludePath(string fromPath, string name)
    {
        name = name.Replace('\\', '/').Trim();
        if (name.StartsWith(AssetDatabase.AssetsFolder + "/", StringComparison.OrdinalIgnoreCase)) return name;
        var slash = fromPath.Replace('\\', '/').LastIndexOf('/');
        var parts = new List<string>(slash >= 0 ? fromPath[..slash].Split('/') : Array.Empty<string>());
        foreach (var part in name.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); continue; }
            parts.Add(part);
        }
        return string.Join("/", parts);
    }

    private string expandIncludes(string text, string fromPath, List<string> includes, HashSet<string> seen, int depth, out string? error)
    {
        error = null;
        if (!text.Contains("@include", StringComparison.Ordinal)) return text;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var b = new StringBuilder(text.Length + 256);
        for (int i = 0; i < lines.Length; i++)
        {
            var match = IncludeLine.Match(lines[i]);
            if (!match.Success) { b.Append(lines[i]).Append('\n'); continue; }
            var path = ResolveIncludePath(fromPath, match.Groups[1].Value);
            string where() => $"{fromPath}({i + 1})";
            if (!seen.Add(path)) { b.Append('\n'); continue; }   // もう入れた (自分自身 / 2 回目)
            if (depth >= MaxIncludeDepth) { error = $"{where()}: @include is nested too deeply ({path})"; return text; }
            var included = ReadInclude?.Invoke(path);
            if (included == null) { error = $"{where()}: cannot read the @include file '{path}'"; return text; }
            includes.Add(path);
            included = expandIncludes(included, path, includes, seen, depth + 1, out error);
            if (error != null) return text;
            b.Append("#line 1 \"").Append(path.Replace("\"", "")).Append("\"\n");
            b.Append(included.Replace("\r\n", "\n").TrimEnd('\n')).Append('\n');
            b.Append("#line ").Append(i + 2).Append(" \"").Append(fromPath.Replace("\\", "/").Replace("\"", "")).Append("\"\n");
        }
        return b.ToString();
    }

    private sealed class Parsed
    {
        public List<ShaderParam> Parameters = new();
        public ShaderBlend Blend = ShaderBlend.Opaque;
        public ShaderCull Cull = ShaderCull.Back;
        public bool DepthWrite = true;
        public bool Transparent;
        public bool ReadDepth;
        public bool Outline;                                       // v7.3 (TS4)
        public string? OutlineWidth, OutlineOffset, OutlineFade;   // パラメーターの名前
        public bool UserOutline;                                   // float4 Outline(SurfaceInput) を書いたか
    }

    private Parsed parse(string text, out string? error)
    {
        error = null;
        var parsed = new Parsed();
        bool? zwrite = null;
        bool blendSet = false;
        var lineNumber = 0;
        var file = Path;                      // v7.2 : @include の中ではそのファイルの名前と行 (#line で切り替わる)
        string? group = null, tooltip = null, condition = null;   // v7.2 : @group / @tooltip / @if
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            lineNumber++;
            var marker = LineMarker.Match(raw);
            if (marker.Success) { lineNumber = int.Parse(marker.Groups[1].Value, CultureInfo.InvariantCulture) - 1; file = marker.Groups[2].Value; continue; }
            var match = Directive.Match(raw);
            if (!match.Success) continue;
            var key = match.Groups[1].Value.ToLowerInvariant();
            var value = match.Groups[2].Value.Trim();
            string where() => $"{file}({lineNumber})";
            switch (key)
            {
            case "group":
                group = value.Length > 0 ? value : null;
                condition = null;   // @if は見出しで終わる
                break;
            case "tooltip":
                tooltip = value.Length > 0 ? value : null;
                break;
            case "if":
                if (!Regex.IsMatch(value, @"^!?[A-Za-z_]\w*$")) { error = $"{where()}: @if <ToggleName> (or !ToggleName)"; return parsed; }
                condition = value;
                break;
            case "endif":
                condition = null;
                break;
            case "queue":
                if (value.Equals("transparent", StringComparison.OrdinalIgnoreCase)) parsed.Transparent = true;
                else if (!value.Equals("opaque", StringComparison.OrdinalIgnoreCase)) { error = $"{where()}: @queue must be opaque or transparent"; return parsed; }
                break;
            case "blend":
                if (!Enum.TryParse<ShaderBlend>(value, true, out var blend)) { error = $"{where()}: @blend must be opaque / alpha / additive / premultiplied"; return parsed; }
                parsed.Blend = blend;
                blendSet = true;
                break;
            case "cull":
                if (!Enum.TryParse<ShaderCull>(value, true, out var cull)) { error = $"{where()}: @cull must be back / front / none"; return parsed; }
                parsed.Cull = cull;
                break;
            case "zwrite":
                zwrite = value.Equals("on", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                break;
            case "depth":
                if (value.Equals("read", StringComparison.OrdinalIgnoreCase)) parsed.ReadDepth = true;
                else if (!value.Equals("test", StringComparison.OrdinalIgnoreCase)) { error = $"{where()}: @depth must be test or read"; return parsed; }
                break;
            case "outline":   // v7.3 (TS4)
                if (value.Equals("on", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase)) parsed.Outline = true;
                else if (value.Equals("off", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase)) parsed.Outline = false;
                else { error = $"{where()}: @outline must be on or off"; return parsed; }
                break;
            case "outline-width":
            case "outline-offset":
            case "outline-fade":
                if (!Regex.IsMatch(value, @"^[A-Za-z_]\w*$")) { error = $"{where()}: @{key} <FloatParameterName>"; return parsed; }
                if (key == "outline-width") parsed.OutlineWidth = value;
                else if (key == "outline-offset") parsed.OutlineOffset = value;
                else parsed.OutlineFade = value;
                break;
            case "param":
                // v7.2 : toggle (チェックボックス。シェーダーでは float の 0 / 1)
                var t = ParamToggle.Match(value);
                if (t.Success)
                {
                    var toggleName = t.Groups[1].Value;
                    if (Reserved.Contains(toggleName) || parsed.Parameters.Any(x => x.Name == toggleName)) { error = $"{where()}: parameter name '{toggleName}' is reserved or used twice"; return parsed; }
                    if (parsed.Parameters.Count >= 64) { error = $"{where()}: up to 64 parameters"; return parsed; }
                    var on = t.Groups[2].Value.Trim().ToLowerInvariant() switch
                    {
                        "" or "0" or "off" or "false" => 0.0f,
                        "1" or "on" or "true" => 1.0f,
                        _ => float.NaN,
                    };
                    if (float.IsNaN(on)) { error = $"{where()}: toggle default must be 0 or 1"; return parsed; }
                    parsed.Parameters.Add(new ShaderParam(toggleName, ShaderParamType.Float, parsed.Parameters.Count, new Vector4(on, 0, 0, 0), null, new Vector2(0, 1))
                                          { Group = group, Tooltip = tooltip, Condition = condition, Toggle = true });
                    tooltip = null;
                    break;
                }
                var p = ParamLine.Match(value);
                if (!p.Success) { error = $"{where()}: @param <float|color|vector|toggle|texture|texture3d> <Name> [default] [range(min, max)]"; return parsed; }
                var name = p.Groups[2].Value;
                if (Reserved.Contains(name) || parsed.Parameters.Any(x => x.Name == name)) { error = $"{where()}: parameter name '{name}' is reserved or used twice"; return parsed; }
                if (parsed.Parameters.Count >= 64) { error = $"{where()}: up to 64 parameters"; return parsed; }
                var type = p.Groups[1].Value.ToLowerInvariant() switch
                {
                    "float" => ShaderParamType.Float,
                    "color" => ShaderParamType.Color,
                    "vector" => ShaderParamType.Vector,
                    "texture3d" => ShaderParamType.Texture3D,
                    _ => ShaderParamType.Texture,
                };
                var rest = p.Groups[3].Value;
                Vector2? range = null;
                var r = RangeText.Match(rest);
                if (r.Success)
                {
                    range = new Vector2(float.Parse(r.Groups[1].Value, CultureInfo.InvariantCulture), float.Parse(r.Groups[2].Value, CultureInfo.InvariantCulture));
                    rest = rest.Remove(r.Index, r.Length);
                }
                rest = rest.Trim();
                var defaultValue = type switch
                {
                    ShaderParamType.Color => Vector4.One,
                    ShaderParamType.Float => Vector4.Zero,
                    _ => Vector4.Zero,
                };
                string? defaultTexture = null;
                if (type is ShaderParamType.Texture or ShaderParamType.Texture3D) defaultTexture = rest.Length > 0 ? rest : (type == ShaderParamType.Texture ? "white" : null);
                else if (rest.Length > 0 && !TryParseVector(rest, out defaultValue)) { error = $"{where()}: cannot read the default value '{rest}'"; return parsed; }
                if (type == ShaderParamType.Color && rest.Length > 0 && rest.Count(c => c == ',') == 2) defaultValue.W = 1;   // (r, g, b) なら不透明
                parsed.Parameters.Add(new ShaderParam(name, type, parsed.Parameters.Count, defaultValue, defaultTexture, range)
                                      { Group = group, Tooltip = tooltip, Condition = condition });
                tooltip = null;
                break;
            }
        }
        // v7.2 : @if の名前は toggle のパラメーターであること
        foreach (var param in parsed.Parameters)
        {
            if (param.Condition == null) continue;
            var target = param.Condition.TrimStart('!');
            if (!parsed.Parameters.Any(x => x.Toggle && x.Name == target)) { error = $"{Path}: @if {param.Condition} (for {param.Name}) needs '// @param toggle {target}'"; return parsed; }
        }
        // v7.3 : 輪郭線の値は float のパラメーター。@outline は不透明だけ (半透明の後ろの線は順番が決まらない)
        foreach (var (directive, name) in new[] { ("outline-width", parsed.OutlineWidth), ("outline-offset", parsed.OutlineOffset), ("outline-fade", parsed.OutlineFade) })
        {
            if (name == null) continue;
            var target = parsed.Parameters.FirstOrDefault(x => x.Name == name);
            if (target == null || target.Type != ShaderParamType.Float) { error = $"{Path}: @{directive} {name} needs '// @param float {name} <default>'"; return parsed; }
        }
        if (parsed.Outline)
        {
            if (parsed.OutlineWidth == null) { error = $"{Path}: @outline on needs '// @outline-width <FloatParameterName>' (the width in pixels)"; return parsed; }
            if (parsed.Transparent || parsed.ReadDepth) { error = $"{Path}: @outline needs @queue opaque"; return parsed; }
        }
        parsed.UserOutline = Regex.IsMatch(text, @"\bOutline\s*\(\s*SurfaceInput\b");
        if (parsed.Transparent && !blendSet) parsed.Blend = ShaderBlend.Alpha;
        parsed.DepthWrite = zwrite ?? !parsed.Transparent;
        if (parsed.ReadDepth)
        {
            // 深度を読む物は深度の描画先が無い所で描く (書けない)。不透明の列には入れない (半透明の後に描く)
            if (!parsed.Transparent) { error = $"{Path}: @depth read needs @queue transparent"; return parsed; }
            parsed.DepthWrite = false;
        }
        if (!Regex.IsMatch(text, @"\bSurface\s*\(\s*SurfaceInput\b")) error = $"{Path}: define float4 Surface(SurfaceInput IN)";
        return parsed;
    }

    // "1.5" / "(1, 2, 3, 4)" / "1 2 3" → Vector4 (足りない所は 0)
    public static bool TryParseVector(string text, out Vector4 value)
    {
        value = Vector4.Zero;
        var parts = text.Trim().TrimStart('(').TrimEnd(')').Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > 4) return false;
        var v = new float[4];
        for (int i = 0; i < parts.Length; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return false;
        value = new Vector4(v[0], v[1], v[2], v[3]);
        return true;
    }

    // シーンのシェーダーの後ろに付ける HLSL : 入力 / パラメーター / 便利な関数 / ユーザーのコード / エントリー (PSCustom)
    private string generate(Parsed parsed, string user)
    {
        var b = new StringBuilder();
        b.AppendLine("#line 1 \"(engine)\"");
        b.AppendLine("struct SurfaceInput");
        b.AppendLine("{");
        b.AppendLine("    float3   WorldPosition;");
        b.AppendLine("    float3   LocalPosition;");
        b.AppendLine("    float3   Normal;          // カメラ側を向いたワールドの法線");
        b.AppendLine("    float3   ViewDirection;   // カメラ → この点 (長さ 1)");
        b.AppendLine("    float3   CameraPosition;");
        b.AppendLine("    float2   UV;");
        b.AppendLine("    float4   Color;           // 頂点の色");
        b.AppendLine("    float2   ScreenUV;");
        b.AppendLine("    float    Time;");
        b.AppendLine("    float4x4 LocalToWorld;    // mul(float4(p, 1), LocalToWorld)");
        b.AppendLine("    float4x4 WorldToLocal;");
        // v5.4 VX4 : VFX の粒の値 (VFX の Renderer の Shader に付けた時だけ入る。マテリアルでは色 = 1、他は 0)
        b.AppendLine("    float4   ParticleColor;   // 粒の色 (Color over Life の後)");
        b.AppendLine("    float    ParticleAge;     // 寿命の割合 (0 生まれた → 1 消える)");
        b.AppendLine("    float    ParticleRandom;  // 粒ごとの乱数 (0〜1。寿命の間は同じ)");
        b.AppendLine("    float2   ParticleSize;");
        b.AppendLine("    float3   ParticleVelocity;");
        b.AppendLine("    float2   ParticleCorner;  // 四角の中の位置 (-1〜1)");
        // v7.2 (TS1)
        b.AppendLine("    float3   VertexNormal;    // 補間しただけのワールドの法線 (長さ 1。カメラ側へ向け直す前)");
        b.AppendLine("    bool     FrontFacing;     // 表の面か (両面の物の裏は false)");
        b.AppendLine("};");
        b.AppendLine("static uint _shaderParamBase;");
        b.AppendLine("float4 _shaderParam(uint i) { return g_CustomData[_shaderParamBase + i]; }");
        foreach (var p in parsed.Parameters)
        {
            switch (p.Type)
            {
            case ShaderParamType.Float:     b.AppendLine($"static float  {p.Name};"); break;
            case ShaderParamType.Texture:   b.AppendLine($"#define {p.Name} (g_Textures[asuint(_shaderParam({p.Slot}).x)])"); break;
            case ShaderParamType.Texture3D: b.AppendLine($"#define {p.Name} (g_Textures3D[asuint(_shaderParam({p.Slot}).x)])"); break;
            default:                        b.AppendLine($"static float4 {p.Name};"); break;
            }
        }
        b.AppendLine("float3 ToLinear(float3 c) { return toLinear(c); }");
        // シーンの深度 (SH3。@depth read の時だけ番号が来る。それ以外は 1 = 一番奥)
        b.AppendLine("bool HasSceneDepth() { return g_Inputs[0].z != 0xFFFFFFFFu; }");
        b.AppendLine("float SceneDepth(float2 screenUV) { return HasSceneDepth() ? g_Textures[g_Inputs[0].z].SampleLevel(g_PointClamp, screenUV, 0).r : 1.0f; }");
        b.AppendLine("float3 SceneWorldPosition(float2 screenUV)");
        b.AppendLine("{");
        b.AppendLine("    const float4 world = mul(float4(screenUV.x * 2.0f - 1.0f, 1.0f - screenUV.y * 2.0f, SceneDepth(screenUV), 1.0f), g_InvViewProj);");
        b.AppendLine("    return world.xyz / world.w;");
        b.AppendLine("}");
        // 一番目の平行光源 (光の進む向き / 色 × 強さ)
        b.AppendLine("bool MainLight(out float3 direction, out float3 color)");
        b.AppendLine("{");
        b.AppendLine("    direction = float3(0.0f, -1.0f, 0.0f); color = float3(0.0f, 0.0f, 0.0f);");
        b.AppendLine("    for (uint i = 0; i < g_LightCount; ++i)");
        b.AppendLine("    {");
        b.AppendLine("        if (g_Lights[i].Type != 0) continue;");
        b.AppendLine("        direction = normalize(g_Lights[i].Direction); color = g_Lights[i].Color * g_Lights[i].Intensity;");
        b.AppendLine("        return true;");
        b.AppendLine("    }");
        b.AppendLine("    return false;");
        b.AppendLine("}");
        // v7.2 (TS1) : ライトを自分で組み立てる口 (トゥーンなど。N・L と影を別々に段にしたい物)
        //   主の光 = 一番目の平行光源 (MainLight と同じ)。その影 = MainLightShadow。他のライト = AdditionalLight (点光源 / スポット /
        //   2 つ目からの平行光源。クラスターが有効なら、その点の段の一覧だけ)。影を受けない物 (ReceiveShadows OFF) は影が 1
        b.AppendLine("uint LightingModel() { return g_LightingModel; }");
        b.AppendLine("float3 AmbientColor(float3 normal) { return g_LightingModel == LIGHTING_UNLIT ? 0.0f.xxx : g_Ambient; }");
        b.AppendLine("uint _mainLightIndex()");
        b.AppendLine("{");
        b.AppendLine("    for (uint i = 0; i < g_LightCount; ++i) if (g_Lights[i].Type == LIGHT_DIRECTIONAL) return i;");
        b.AppendLine("    return 0xFFFFFFFFu;");
        b.AppendLine("}");
        b.AppendLine("float MainLightShadow(float3 position, float3 normal)");
        b.AppendLine("{");
        b.AppendLine("    if (!g_ReceiveShadows || g_LightingModel == LIGHTING_UNLIT) return 1.0f;");
        b.AppendLine("    const uint main = _mainLightIndex();");
        b.AppendLine("    if (main == 0xFFFFFFFFu || main != g_ShadowLightIndex) return 1.0f;");
        b.AppendLine("    return shadowFactor(position, normalize(normal));");
        b.AppendLine("}");
        b.AppendLine("static uint _additionalFirst;   // AdditionalLightCount が決めたクラスターの一覧の先頭");
        b.AppendLine("uint AdditionalLightCount(float3 position)");
        b.AppendLine("{");
        b.AppendLine("    _additionalFirst = 0;");
        b.AppendLine("    if (g_LightingModel == LIGHTING_UNLIT) return 0;");
        b.AppendLine("    if (g_ClusterEnabled == 0) return g_LightCount;");
        b.AppendLine("    uint count;");
        b.AppendLine("    clusterLightRange(position, _additionalFirst, count);");
        b.AppendLine("    return g_DirectionalCount + count;");
        b.AppendLine("}");
        b.AppendLine("bool AdditionalLight(uint n, float3 position, float3 normal, out float3 direction, out float3 color, out float attenuation)");
        b.AppendLine("{");
        b.AppendLine("    direction = float3(0.0f, 1.0f, 0.0f); color = 0.0f.xxx; attenuation = 0.0f;");
        b.AppendLine("    const uint i = (g_ClusterEnabled == 0 || n < g_DirectionalCount) ? n : g_Clusters[_additionalFirst + (n - g_DirectionalCount)];");
        b.AppendLine("    if (i >= g_LightCount || i == _mainLightIndex()) return false;");
        b.AppendLine("    const LightData light = g_Lights[i];");
        b.AppendLine("    const float3 N = normalize(normal);");
        b.AppendLine("    color = light.Color * light.Intensity;");
        b.AppendLine("    if (light.Type == LIGHT_DIRECTIONAL)");
        b.AppendLine("    {");
        b.AppendLine("        direction = -normalize(light.Direction);");
        b.AppendLine("        attenuation = (i == g_ShadowLightIndex && g_ReceiveShadows) ? shadowFactor(position, N) : 1.0f;");
        b.AppendLine("        return attenuation > 0.0f;");
        b.AppendLine("    }");
        b.AppendLine("    const float3 toLight  = light.Position - position;");
        b.AppendLine("    const float  distance = length(toLight);");
        b.AppendLine("    if (distance >= light.Range) return false;");
        b.AppendLine("    direction   = toLight / max(distance, 1e-4f);");
        b.AppendLine("    attenuation = localAttenuation(light, distance);");
        b.AppendLine("    if (light.Type == LIGHT_SPOT) attenuation *= spotAttenuation(light, direction);");
        b.AppendLine("    if (attenuation <= 0.0f) return false;");
        b.AppendLine("    attenuation *= localShadow(light, position, N);");
        b.AppendLine("    return attenuation > 0.0f;");
        b.AppendLine("}");
        b.AppendLine("float3 Lit(float3 albedo, float3 normal, float3 position, float metallic, float roughness)");
        b.AppendLine("{");
        b.AppendLine("    return shade(albedo, normalize(normal), normalize(g_CameraPosition - position), position, metallic, roughness, 1.0f);");
        b.AppendLine("}");
        b.AppendLine("float4x4 _inverse(float4x4 m)");
        b.AppendLine("{");
        b.AppendLine("    float n11 = m[0][0], n12 = m[1][0], n13 = m[2][0], n14 = m[3][0];");
        b.AppendLine("    float n21 = m[0][1], n22 = m[1][1], n23 = m[2][1], n24 = m[3][1];");
        b.AppendLine("    float n31 = m[0][2], n32 = m[1][2], n33 = m[2][2], n34 = m[3][2];");
        b.AppendLine("    float n41 = m[0][3], n42 = m[1][3], n43 = m[2][3], n44 = m[3][3];");
        b.AppendLine("    float t11 = n23 * n34 * n42 - n24 * n33 * n42 + n24 * n32 * n43 - n22 * n34 * n43 - n23 * n32 * n44 + n22 * n33 * n44;");
        b.AppendLine("    float t12 = n14 * n33 * n42 - n13 * n34 * n42 - n14 * n32 * n43 + n12 * n34 * n43 + n13 * n32 * n44 - n12 * n33 * n44;");
        b.AppendLine("    float t13 = n13 * n24 * n42 - n14 * n23 * n42 + n14 * n22 * n43 - n12 * n24 * n43 - n13 * n22 * n44 + n12 * n23 * n44;");
        b.AppendLine("    float t14 = n14 * n23 * n32 - n13 * n24 * n32 - n14 * n22 * n33 + n12 * n24 * n33 + n13 * n22 * n34 - n12 * n23 * n34;");
        b.AppendLine("    float det = n11 * t11 + n21 * t12 + n31 * t13 + n41 * t14;");
        b.AppendLine("    float idet = 1.0f / det;");
        b.AppendLine("    float4x4 r;");
        b.AppendLine("    r[0][0] = t11 * idet;");
        b.AppendLine("    r[0][1] = (n24 * n33 * n41 - n23 * n34 * n41 - n24 * n31 * n43 + n21 * n34 * n43 + n23 * n31 * n44 - n21 * n33 * n44) * idet;");
        b.AppendLine("    r[0][2] = (n22 * n34 * n41 - n24 * n32 * n41 + n24 * n31 * n42 - n21 * n34 * n42 - n22 * n31 * n44 + n21 * n32 * n44) * idet;");
        b.AppendLine("    r[0][3] = (n23 * n32 * n41 - n22 * n33 * n41 - n23 * n31 * n42 + n21 * n33 * n42 + n22 * n31 * n43 - n21 * n32 * n43) * idet;");
        b.AppendLine("    r[1][0] = t12 * idet;");
        b.AppendLine("    r[1][1] = (n13 * n34 * n41 - n14 * n33 * n41 + n14 * n31 * n43 - n11 * n34 * n43 - n13 * n31 * n44 + n11 * n33 * n44) * idet;");
        b.AppendLine("    r[1][2] = (n14 * n32 * n41 - n12 * n34 * n41 - n14 * n31 * n42 + n11 * n34 * n42 + n12 * n31 * n44 - n11 * n32 * n44) * idet;");
        b.AppendLine("    r[1][3] = (n12 * n33 * n41 - n13 * n32 * n41 + n13 * n31 * n42 - n11 * n33 * n42 - n12 * n31 * n43 + n11 * n32 * n43) * idet;");
        b.AppendLine("    r[2][0] = t13 * idet;");
        b.AppendLine("    r[2][1] = (n14 * n23 * n41 - n13 * n24 * n41 - n14 * n21 * n43 + n11 * n24 * n43 + n13 * n21 * n44 - n11 * n23 * n44) * idet;");
        b.AppendLine("    r[2][2] = (n12 * n24 * n41 - n14 * n22 * n41 + n14 * n21 * n42 - n11 * n24 * n42 - n12 * n21 * n44 + n11 * n22 * n44) * idet;");
        b.AppendLine("    r[2][3] = (n13 * n22 * n41 - n12 * n23 * n41 - n13 * n21 * n42 + n11 * n23 * n42 + n12 * n21 * n43 - n11 * n22 * n43) * idet;");
        b.AppendLine("    r[3][0] = t14 * idet;");
        b.AppendLine("    r[3][1] = (n13 * n24 * n31 - n14 * n23 * n31 + n14 * n21 * n33 - n11 * n24 * n33 - n13 * n21 * n34 + n11 * n23 * n34) * idet;");
        b.AppendLine("    r[3][2] = (n14 * n22 * n31 - n12 * n24 * n31 - n14 * n21 * n32 + n11 * n24 * n32 + n12 * n21 * n34 - n11 * n22 * n34) * idet;");
        b.AppendLine("    r[3][3] = (n12 * n23 * n31 - n13 * n22 * n31 + n13 * n21 * n32 - n11 * n23 * n32 - n12 * n21 * n33 + n11 * n22 * n33) * idet;");
        b.AppendLine("    return r;   // (n の並びを転置で読んでいるので、r がそのまま行ベクトルの形の逆行列)");
        b.AppendLine("}");
        // ユーザーのコード (エラーの行番号がファイルの行になるように)
        b.AppendLine($"#line 1 \"{Path.Replace("\\", "/").Replace("\"", "")}\"");
        b.AppendLine(user);
        b.AppendLine("#line 1 \"(engine entry)\"");
        // パラメーターを読む (v5.4 : VFX の粒の入り口 PSVfxCustom も使うので関数に分けた)
        b.AppendLine("void _initShaderParams()");
        b.AppendLine("{");
        foreach (var p in parsed.Parameters)
        {
            if (p.Type == ShaderParamType.Float) b.AppendLine($"    {p.Name} = _shaderParam({p.Slot}).x;");
            else if (!p.IsTexture)               b.AppendLine($"    {p.Name} = _shaderParam({p.Slot});");
        }
        b.AppendLine("}");
        // v7.3 : SurfaceInput を作る所を関数に分けた (輪郭線の PSCustomOutline も同じ物を使う)
        b.AppendLine("SurfaceInput _surfaceInput(VSOutput input, bool frontFacing)");
        b.AppendLine("{");
        b.AppendLine("    _shaderParamBase = g_Inputs[0].x;");
        b.AppendLine("    _initShaderParams();");
        b.AppendLine("    SurfaceInput IN = (SurfaceInput)0;");
        // ワールド行列 : g_CustomData の 4 個 (g_Objects と同じ並び = 列ごと。float4x4 の作り方は行ごとなので転置する)
        b.AppendLine("    const uint w = g_Inputs[0].y;");
        b.AppendLine("    IN.LocalToWorld   = transpose(float4x4(g_CustomData[w], g_CustomData[w + 1], g_CustomData[w + 2], g_CustomData[w + 3]));");
        b.AppendLine("    IN.WorldToLocal   = _inverse(IN.LocalToWorld);");
        // v1.5 : 物の印 (行列の後の 1 個。RHI::ObjectConstants の Flags)。2 = 影を受けない (Lit が見る)
        b.AppendLine("    g_ReceiveShadows = (asuint(g_CustomData[w + 4].x) & 2u) == 0;");
        b.AppendLine("    IN.WorldPosition  = worldPosition(input.Position);");
        b.AppendLine("    IN.LocalPosition  = mul(float4(IN.WorldPosition, 1.0f), IN.WorldToLocal).xyz;");
        b.AppendLine("    IN.CameraPosition = g_CameraPosition;");
        b.AppendLine("    IN.ViewDirection  = normalize(IN.WorldPosition - g_CameraPosition);");
        b.AppendLine("    float3 n = input.Normal;");
        b.AppendLine("    n = dot(n, n) > 1e-12f ? normalize(n) : -IN.ViewDirection;");
        b.AppendLine("    IN.VertexNormal = n;");             // v7.2
        b.AppendLine("    IN.FrontFacing  = frontFacing;");   // v7.2
        b.AppendLine("    IN.Normal = dot(n, IN.ViewDirection) > 0.0f ? -n : n;");
        b.AppendLine("    IN.UV       = input.UV;");
        b.AppendLine("    IN.Color    = input.Color;");
        b.AppendLine("    IN.ScreenUV = input.Position.xy * g_InvScreenSize;");
        b.AppendLine("    IN.Time     = g_Params[0].x;");
        b.AppendLine("    IN.ParticleColor = float4(1.0f, 1.0f, 1.0f, 1.0f);");
        b.AppendLine("    return IN;");
        b.AppendLine("}");
        // v8.3.1 : 2 枚目 = Forward + SSAO の環境光の描画先。後ろの物の環境光を消す (不透明 0 / 半透明は (1 - α) 倍。ブレンドは Pipeline.cpp)
        //   (消さないと、隠した物の環境光が最後に足されて透けて見える)。描画先が 1 枚の時は捨てられる
        b.AppendLine("struct _CustomOutput { float4 Color : SV_TARGET0; float4 Ambient : SV_TARGET1; };");
        b.AppendLine("_CustomOutput _customOutput(float4 color)");
        b.AppendLine("{");
        b.AppendLine("    _CustomOutput output;");
        b.AppendLine("    output.Color   = color;");
        b.AppendLine("    output.Ambient = float4(0.0f, 0.0f, 0.0f, saturate(color.a));");
        b.AppendLine("    return output;");
        b.AppendLine("}");
        b.AppendLine("_CustomOutput PSCustom(VSOutput input, bool frontFacing : SV_IsFrontFace)");   // v7.2 : 表の面か (以前は input だけ)
        b.AppendLine("{");
        b.AppendLine("    return _customOutput(Surface(_surfaceInput(input, frontFacing)));");
        b.AppendLine("}");
        if (parsed.Outline)
        {
            // v7.3 (TS4) : 輪郭線の色 (VSOutline が押し出した裏面。ユーザーの Outline() が無ければ黒)。不透明で書く
            if (!parsed.UserOutline) b.AppendLine("float4 Outline(SurfaceInput IN) { return float4(0.0f, 0.0f, 0.0f, 1.0f); }");
            b.AppendLine("_CustomOutput PSCustomOutline(VSOutput input, bool frontFacing : SV_IsFrontFace)");
            b.AppendLine("{");
            b.AppendLine("    return _customOutput(float4(Outline(_surfaceInput(input, frontFacing)).rgb, 1.0f));");
            b.AppendLine("}");
        }
        return b.ToString();
    }

    // ---------------------------------------------------------------------
    // マテリアルの値 → C++ に送る float4 の並び
    // ---------------------------------------------------------------------

    /// <summary>
    /// パラメーターの並びの値 (float4 × 数)。textureId はテクスチャのパラメーターの番号 (C++ のテクスチャの番号) を返す関数
    /// value は名前 → 値 (float / Vector4 / テクスチャのパス string)。無い物は既定の値
    /// </summary>
    internal float[] Pack(IReadOnlyDictionary<string, object> values, Func<ShaderParam, string?, uint> textureId)
    {
        var data = new float[Math.Max(1, Parameters.Count) * 4];
        foreach (var p in Parameters)
        {
            values.TryGetValue(p.Name, out var value);
            var o = p.Slot * 4;
            if (p.IsTexture)
            {
                var id = textureId(p, value as string ?? p.DefaultTexture);
                data[o] = BitConverter.Int32BitsToSingle((int)id);
                continue;
            }
            var v = value switch
            {
                float f => new Vector4(f, 0, 0, 0),
                double d => new Vector4((float)d, 0, 0, 0),
                Vector4 v4 => v4,
                Vector3 v3 => new Vector4(v3, 1),
                _ => p.DefaultValue,
            };
            data[o] = v.X; data[o + 1] = v.Y; data[o + 2] = v.Z; data[o + 3] = v.W;
        }
        return data;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Id != 0) NativeMethods.Renderer_DestroyCustomShader(Id);
        Id = 0;
    }

    public override string ToString() => $"ShaderAsset({Path}{(Error != null ? ", error" : "")})";
}
