using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.5 : シェーダーだけで作るポストエフェクト (Assets の「名前.posteffect.hlsl」。UE のポストプロセスマテリアルに当たる)
//
//   書き方 :
//     // @posteffect "Project/Underwater"        (メニューに出る名前。無ければファイルの名前)
//     // @point beforeTonemap                    (afterOpaque / beforeTonemap (既定) / afterTonemap / afterAntiAliasing)
//     // @order 500                              (同じ所の中で描く順)
//     // @param float   Distortion 0.1 range(0, 1)
//     // @param color   Tint (0.2, 0.5, 0.8, 1)   (線形の色)
//     // @param vector  Direction (1, 0, 0, 0)
//     // @param texture Noise white              (white / black / アセットのパス)
//     float4 PostEffect(PostEffectInput IN)
//     {
//         float2 uv = IN.UV + sin(IN.UV.yx * 30 + IN.Time) * Distortion * 0.01;
//         return SampleSource(uv) * Tint;
//     }
//   使える物は postEffectTemplate.shader の頭に書いてある (SampleSource / SceneDepth / WorldPosition / Luminance など)
//   @param の値はプロファイルに保存され、Volume で混ざる。保存すると作り直す (エラーは「ファイル:行」で Console)
//
//   C# のエフェクトから使う時は PostEffectShader.Load(path, entry) (@posteffect を書かずに、入口の名前を自分で決める)
// ==========================================================================
public sealed record ShaderPostEffectParam(string Name, ShaderParamType Type, Vector4 DefaultValue, string? DefaultTexture, Vector2? Range);

public sealed class ShaderPostEffect
{
    public const string Extension = ".posteffect.hlsl";
    public const string TemplatePath = "../Shader/postEffectTemplate.shader";
    public const int MaxTextures = 5;

    public string Path { get; }
    public string DisplayName { get; private set; } = "";
    public PostEffectPoint Point { get; private set; } = PostEffectPoint.BeforeTonemap;
    public int Order { get; private set; } = 500;
    public IReadOnlyList<ShaderPostEffectParam> Parameters { get; private set; } = Array.Empty<ShaderPostEffectParam>();
    /// <summary>@posteffect の行があるか (シェーダーだけのエフェクトとして使えるか)</summary>
    public bool IsEffect { get; private set; }
    /// <summary>@ の行を読めたか (コンパイルの前)</summary>
    public bool Parsed { get; private set; }
    /// <summary>最後のエラー (成功なら null)。前に成功していれば、その時のシェーダーで描き続ける</summary>
    public string? Error { get; private set; }
    /// <summary>コンパイルに成功するたびに増える</summary>
    public int Version { get; private set; }
    public string? SourceText { get; private set; }

    internal FullscreenShader? Shader { get; private set; }
    /// <summary>コンパイルできたシェーダーがあるか (エラーでも前に成功していれば true)</summary>
    public bool IsCompiled => Shader != null;
    private readonly Dictionary<string, FullscreenShader> _entries = new(StringComparer.Ordinal);   // C# のエフェクトが読む入口

    internal ShaderPostEffect(string path) => Path = path;

    private static readonly Regex Directive = new(@"^\s*//\s*@(\w+)\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex ParamLine = new(@"^(float|color|vector|texture|texture2d)\s+([A-Za-z_]\w*)\s*(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RangeText = new(@"range\s*\(\s*([-+0-9.eE]+)\s*,\s*([-+0-9.eE]+)\s*\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex VectorText = new(@"\(\s*([-+0-9.eE]+)\s*(?:,\s*([-+0-9.eE]+)\s*)?(?:,\s*([-+0-9.eE]+)\s*)?(?:,\s*([-+0-9.eE]+)\s*)?\)", RegexOptions.Compiled);

    /// <summary>ファイルの中身を読んでコンパイルする。戻り値 = @param / @point が前と変わったか (定義の作り直しが要る)</summary>
    internal bool SetSource(string text)
    {
        if (SourceText == text) return false;
        SourceText = text;
        var oldSignature = signature();
        parse(text);
        if (IsEffect) compileEffect(text);
        // C# のエフェクトが読んだ入口も作り直す
        foreach (var entry in _entries.Keys.ToList())
        {
            if (compile(text, entry, out _, withEntry: false) is { } compiled) _entries[entry] = compiled;
        }
        return oldSignature != signature();
    }

    private string signature() =>
        $"{DisplayName}|{Point}|{Order}|" + string.Join(";", Parameters.Select(p => $"{p.Name}:{p.Type}"));

    private void parse(string text)
    {
        var parameters = new List<ShaderPostEffectParam>();
        DisplayName = System.IO.Path.GetFileName(Path);
        if (DisplayName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) DisplayName = DisplayName[..^Extension.Length];
        Point = PostEffectPoint.BeforeTonemap;
        Order = 500;
        IsEffect = false;
        var textures = 0;
        foreach (var raw in text.Split('\n'))
        {
            var m = Directive.Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            var value = m.Groups[2].Value.Trim();
            switch (m.Groups[1].Value.ToLowerInvariant())
            {
                case "posteffect":
                    IsEffect = true;
                    var name = value.Trim('"');
                    if (name.Length > 0) DisplayName = name;
                    break;
                case "point":
                    Point = value.ToLowerInvariant() switch
                    {
                        "afteropaque" => PostEffectPoint.AfterOpaque,
                        "aftertonemap" => PostEffectPoint.AfterTonemap,
                        "afterantialiasing" or "final" => PostEffectPoint.AfterAntiAliasing,
                        _ => PostEffectPoint.BeforeTonemap,
                    };
                    break;
                case "order":
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var order)) Order = order;
                    break;
                case "param":
                    var p = ParamLine.Match(value);
                    if (!p.Success) continue;
                    var kind = p.Groups[1].Value.ToLowerInvariant();
                    var rest = p.Groups[3].Value;
                    Vector2? range = RangeText.Match(rest) is { Success: true } r
                        ? new Vector2(float.Parse(r.Groups[1].Value, CultureInfo.InvariantCulture), float.Parse(r.Groups[2].Value, CultureInfo.InvariantCulture)) : null;
                    if (kind is "texture" or "texture2d")
                    {
                        if (textures >= MaxTextures) continue;
                        textures++;
                        var tex = rest.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "white";
                        parameters.Add(new ShaderPostEffectParam(p.Groups[2].Value, ShaderParamType.Texture, Vector4.Zero, tex, null));
                        continue;
                    }
                    var type = kind switch { "color" => ShaderParamType.Color, "vector" => ShaderParamType.Vector, _ => ShaderParamType.Float };
                    var defaults = type == ShaderParamType.Color ? Vector4.One : Vector4.Zero;
                    var withoutRange = RangeText.Replace(rest, "");
                    if (VectorText.Match(withoutRange) is { Success: true } v)
                    {
                        float at(int i, float d) => v.Groups[i].Success ? float.Parse(v.Groups[i].Value, CultureInfo.InvariantCulture) : d;
                        defaults = new Vector4(at(1, 0), at(2, 0), at(3, 0), at(4, type == ShaderParamType.Color ? 1 : 0));
                    }
                    else if (float.TryParse(withoutRange.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f))
                    {
                        defaults = new Vector4(f, f, f, f);
                    }
                    parameters.Add(new ShaderPostEffectParam(p.Groups[2].Value, type, defaults, null, range));
                    break;
            }
        }
        Parameters = parameters;
        Parsed = true;
    }

    // @param の定義 (値は値の塊、テクスチャは g_Inputs の w から)
    private string paramDefines()
    {
        var sb = new StringBuilder();
        int slot = 0, texture = 0;
        string[] textureInputs = ["g_Inputs[0].w", "g_Inputs[1].x", "g_Inputs[1].y", "g_Inputs[1].z", "g_Inputs[1].w"];
        foreach (var p in Parameters)
        {
            if (p.Type == ShaderParamType.Texture)
            {
                sb.Append("#define ").Append(p.Name).Append(" (g_Textures[").Append(textureInputs[texture++]).Append("])\n");
                continue;
            }
            sb.Append("#define ").Append(p.Name).Append(p.Type == ShaderParamType.Float ? $" (PassData({slot}).x)\n" : $" (PassData({slot}))\n");
            slot++;
        }
        return sb.ToString();
    }

    /// <summary>値の塊の数 (float4。@param のテクスチャ以外の数)</summary>
    internal int ConstantCount => Parameters.Count(p => p.Type != ShaderParamType.Texture);

    private FullscreenShader? compile(string text, string entry, out string? error, bool withEntry)
    {
        if (buildSource(text, withEntry, out error) is not { } source) return null;
        var shader = FullscreenShader.FromSource(source, Path.Replace('\\', '/'), entry, out error);
        if (shader == null) Console.WriteLine($"[PostEffect] {Path} : {error}");
        return shader;
    }

    // v8.5 : 書き出し用。このファイルの入口を全部、変換してディスクのキャッシュに置く (番号は作らない)。戻り値 = キャッシュのファイル
    private static readonly Regex EntryLine = new(@"^\s*float4\s+([A-Za-z_]\w*)\s*\(\s*FullscreenOutput\b", RegexOptions.Compiled | RegexOptions.Multiline);
    internal static List<string> Precompile(string path, string text)
    {
        var effect = new ShaderPostEffect(path);
        effect.parse(text);
        var entries = EntryLine.Matches(text).Select(m => (Entry: m.Groups[1].Value, WithEntry: false)).ToList();
        if (effect.IsEffect) entries.Insert(0, ("PSPostEffect", true));
        var files = new List<string>();
        foreach (var (entry, withEntry) in entries)
            if (effect.buildSource(text, withEntry, out _) is { } source && ShaderPrecompiler.Fullscreen(source, path.Replace('\\', '/'), entry, out var written)) files.AddRange(written);
        return files;
    }

    // C++ に渡すソース (ひな形 + @param の定義 + ファイルの中身)
    private string? buildSource(string text, bool withEntry, out string? error)
    {
        error = null;
        string template;
        try { template = File.ReadAllText(TemplatePath, Encoding.UTF8); }
        catch (IOException ex) { error = $"{TemplatePath} not found ({ex.Message})"; return null; }
        var sb = new StringBuilder(template.Length + text.Length + 1024);
        sb.Append(template).Append('\n');
        sb.Append(paramDefines());
        sb.Append("#line 1 \"").Append(Path.Replace('\\', '/')).Append("\"\n");
        sb.Append(text).Append('\n');
        if (withEntry)
        {
            sb.Append("#line 1 \"PostEffectEntry\"\n");
            sb.Append("float4 PSPostEffect(FullscreenOutput input) : SV_TARGET\n{\n");
            sb.Append("    PostEffectInput IN;\n    IN.UV = input.UV;\n    IN.Pixel = input.Position.xy;\n");
            sb.Append("    IN.Time = g_Params[0].x;\n    IN.DeltaTime = g_Params[0].y;\n    return PostEffect(IN);\n}\n");
        }
        return sb.ToString();
    }

    private void compileEffect(string text)
    {
        var shader = compile(text, "PSPostEffect", out var error, withEntry: true);
        if (shader == null) { Error = error; return; }
        Shader = shader;
        Error = null;
        Version++;
    }

    /// <summary>C# のエフェクト用 : 入口 entry の全画面シェーダー (作れなければ null。理由は Error)</summary>
    internal FullscreenShader? GetEntry(string entry)
    {
        if (_entries.TryGetValue(entry, out var found)) return found;
        if (SourceText == null) return null;
        var shader = compile(SourceText, entry, out var error, withEntry: false);
        if (shader == null) { Error = error; return null; }
        _entries[entry] = shader;
        return shader;
    }
}

/// <summary>シェーダーだけのエフェクトの値 (@param の順の float / float4 とテクスチャのパス)</summary>
public sealed class ShaderPostEffectSettings : PostEffectSettings
{
    public float[]   Values   { get; }
    public string?[] Textures { get; }

    public ShaderPostEffectSettings()
    {
        Values = Array.Empty<float>();
        Textures = Array.Empty<string?>();
    }

    internal ShaderPostEffectSettings(int floats, int strings, float[] defaults, string?[] textures)
    {
        Values = (float[])defaults.Clone();
        Textures = (string?[])textures.Clone();
    }
}

// シェーダーだけのエフェクトを描く
internal sealed class ShaderPostEffectRunner : PostEffect<ShaderPostEffectSettings>
{
    private readonly ShaderPostEffect _asset;
    private Vector4[] _constants = Array.Empty<Vector4>();
    private readonly RenderTexture?[] _textures = new RenderTexture?[ShaderPostEffect.MaxTextures];
    private readonly string?[] _texturePaths = new string?[ShaderPostEffect.MaxTextures];

    public ShaderPostEffectRunner(ShaderPostEffect asset) => _asset = asset;

    protected override bool IsActive(ShaderPostEffectSettings settings) => _asset.Shader != null;

    protected override void Render(PostEffectContext context, ShaderPostEffectSettings settings)
    {
        var shader = _asset.Shader!;
        var count = _asset.ConstantCount;
        if (_constants.Length != count) _constants = new Vector4[count];
        int slot = 0, offset = 0, texture = 0;
        Span<RenderTexture> inputs = new RenderTexture[3 + ShaderPostEffect.MaxTextures];
        inputs[0] = context.Source;
        inputs[1] = RenderTexture.SceneDepth;
        inputs[2] = context.Normal ?? PostEffectTextures.White;
        var used = 3;
        foreach (var p in _asset.Parameters)
        {
            if (p.Type == ShaderParamType.Texture)
            {
                var path = texture < settings.Textures.Length ? settings.Textures[texture] : null;
                inputs[used++] = resolveTexture(texture, path);
                texture++;
                continue;
            }
            if (p.Type == ShaderParamType.Float)
            {
                var v = offset < settings.Values.Length ? settings.Values[offset] : 0;
                _constants[slot++] = new Vector4(v, 0, 0, 0);
                offset += 1;
            }
            else
            {
                var v = offset + 3 < settings.Values.Length ? new Vector4(settings.Values[offset], settings.Values[offset + 1], settings.Values[offset + 2], settings.Values[offset + 3]) : Vector4.Zero;
                _constants[slot++] = v;
                offset += 4;
            }
        }
        context.DrawFullscreenConstants(shader, inputs[..used], _constants, [(float)Time.TotalTime, Time.DeltaTime], context.Destination);
    }

    private RenderTexture resolveTexture(int index, string? path)
    {
        if (string.IsNullOrEmpty(path) || path == "white") return PostEffectTextures.White;
        if (path == "black") return PostEffectTextures.Black;
        if (_texturePaths[index] == path && _textures[index] != null) return _textures[index]!;
        _texturePaths[index] = path;
        _textures[index] = PostEffectTextures.Get(path);
        return _textures[index] ?? PostEffectTextures.White;
    }
}

/// <summary>v2.5 : ポストエフェクトが読むテクスチャ (白 / 黒 / アセットの画像)</summary>
public static class PostEffectTextures
{
    /// <summary>白 (何も渡さない時の既定のテクスチャ)</summary>
    public static RenderTexture White { get; } = RenderTexture.Invalid;

    private static RenderTexture? _black;
    /// <summary>黒 (1x1。初めて使う時に作る)</summary>
    public static unsafe RenderTexture Black
    {
        get
        {
            if (_black != null) return _black;
            var pixel = stackalloc byte[4] { 0, 0, 0, 255 };
            var texture = GameEngine.Native.NativeMethods.Renderer_CreateUITexture(1, 1, pixel);
            _black = texture == 0xFFFFFFFFu ? White : RenderTexture.WrapTexture(texture);
            return _black;
        }
    }

    /// <summary>アセットの画像 (png / jpg / bmp / tga)。読めなければ null。同じパスは共有 (スプライトのテクスチャと同じ物)</summary>
    public static RenderTexture? Get(string path)
    {
        var texture = PostEffectRegistry.Assets?.LoadSpriteTexture(path) ?? SpriteFrameTexture.Empty;
        return texture.IsValid ? RenderTexture.WrapTexture(texture.Texture) : null;
    }
}

/// <summary>
/// v2.5 : C# のポストエフェクトがプロジェクトのシェーダー (.hlsl) を読む (postEffectTemplate.shader を前に付けてコンパイルする)。
/// ファイルを保存すると次に使う時に作り直した物になる。失敗した時は前の物 (初めから失敗なら例外)
/// </summary>
public static class PostEffectShader
{
    public static FullscreenShader Load(string path, string entry)
    {
        var asset = PostEffectRegistry.Assets?.LoadPostEffectShader(path) ?? throw new InvalidOperationException("Assets are not ready.");
        return asset.GetEntry(entry) ?? throw new InvalidOperationException($"Failed to compile post effect shader {path} : {entry}. {asset.Error}");
    }
}
