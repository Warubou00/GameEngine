using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using GameEngine.Fbx;

namespace GameEngine;

// ==========================================================================
// v7.6 ST2 : メッシュの LOD (遠くの物を粗い形で描く)
//   FBX のノードの名前の終わりで決める (Unity / UE と同じ) : Rock_LOD0 (本体) / Rock_LOD1 / Rock_LOD2 ...
//     xxx.mod.fbx#Rock (または #Rock_LOD0) : Rock_LOD0 を本体として、Rock_LOD1 から番号が続く所までを LOD にする
//     xxx.mod.fbx (まるごと)             : _LOD1 以降を除いた物が本体、LOD k = 各ノードの k 以下で一番細かい物 (_LOD の無いノードはそのまま)
//   LOD の形のサブメッシュは、本体と同じマテリアルの名前に並べ直す (MeshRenderer.Materials をそのまま使う)
//   切り替え : 包み球の直径が画面の高さの何割か (Screen Relative Height)。ScreenHeights[k] より小さいと LOD k+1
//     設定は FBX の .meta の "lod" : { "screenHeights": [0.4, 0.15], "shadowLod": false } (無ければ既定。shadowLod は v7.7)
// ==========================================================================
public static class ModelLods
{
    /// <summary>LOD の番号の上限 (LOD0〜LOD7)</summary>
    public const int MaxLevels = 8;

    /// <summary>粗い方から細かい方へ戻る時の余裕 (切り替えの値 × これより大きくなったら戻す。行ったり来たりしないように)</summary>
    public const float Hysteresis = 1.1f;

    /// <summary>名前 → (LOD の無い名前, 番号)。_LODn で終わらなければ (名前, -1)</summary>
    public static (string Base, int Level) Split(string? name)
    {
        if (string.IsNullOrEmpty(name)) return (name ?? "", -1);
        var at = name.LastIndexOf("_LOD", StringComparison.OrdinalIgnoreCase);
        if (at <= 0 || at + 4 >= name.Length) return (name, -1);
        var digits = name[(at + 4)..];
        if (!digits.All(char.IsAsciiDigit) || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var level) || level >= MaxLevels) return (name, -1);
        return (name[..at], level);
    }

    /// <summary>LOD1 以降のノードか (Place by Nodes では飛ばす。本体の LOD として読まれる)</summary>
    public static bool IsLowerLod(string? name) => Split(name).Level >= 1;

    /// <summary>既定の切り替えの値 (LOD1 = 0.4 / LOD2 = 0.15 / その先は 0.4 倍ずつ)</summary>
    public static float DefaultScreenHeight(int level) => level switch
    {
        <= 1 => 0.4f,
        2 => 0.15f,
        _ => 0.15f * MathF.Pow(0.4f, level - 2),
    };

    // ---------------------------------------------------------------------
    // 読み込みの計画 : 本体と LOD k をどう取り出すか
    // ---------------------------------------------------------------------

    public sealed class Plan
    {
        public string? BaseNode;                       // #ノード の時 : 本体のノードの名前 (_LOD0 が付いた物かもしれない)
        public Func<string?, bool>? BaseFilter;        // まるごとの時 : 本体に入れるノード
        public readonly List<(string? Node, Func<string?, bool>? Filter)> Levels = new();   // LOD1, LOD2, ...
    }

    /// <summary>FBX の中の LOD の数 (一番大きい _LODn の n。LOD が無ければ 0)</summary>
    public static int LevelCount(FbxScene scene) => MeshNodes(scene).Select(n => Split(n).Level).DefaultIfEmpty(0).Max() is var max && max > 0 ? max : 0;

    /// <summary>メッシュのあるノードの名前 (FBX の順。同じ名前は 1 つ目だけ)</summary>
    public static List<string> MeshNodes(FbxScene scene)
    {
        var names = new List<string>();
        foreach (var node in scene.OfKind("Model", "Mesh"))
            if (node.Children.Any(c => c.Child.Kind == "Geometry") && !names.Contains(node.Name)) names.Add(node.Name);
        return names;
    }

    /// <summary>読み込みの計画 (node = #ノード の名前。null ならまるごと)。LOD が無ければ Levels は空</summary>
    public static Plan MakePlan(FbxScene scene, string? node)
    {
        var plan = new Plan();
        var names = MeshNodes(scene);
        if (node != null)
        {
            plan.BaseNode = node;
            var (baseName, level) = Split(node);
            if (level < 0)
            {
                // #Rock : Rock が無く Rock_LOD0 があれば、それを本体に
                if (!names.Contains(node) && names.FirstOrDefault(n => Split(n) is var s && s.Level == 0 && s.Base == node) is { } lod0) plan.BaseNode = lod0;
                else if (!names.Any(n => Split(n) is var s && s.Level >= 1 && s.Base == node)) return plan;   // LOD の無いノード
                baseName = node;
            }
            else if (level > 0) return plan;   // #Rock_LOD1 を直に置いた時は、その形だけ
            for (int k = 1; k < MaxLevels; k++)
            {
                var lod = names.FirstOrDefault(n => Split(n) is var s && s.Level == k && s.Base == baseName);
                if (lod == null) break;
                plan.Levels.Add((lod, null));
            }
            return plan;
        }

        // まるごと : ノードの組 (LOD の無い名前) ごとに、ある番号
        var groups = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);
        var maxLevel = 0;
        foreach (var name in names)
        {
            var (baseName, level) = Split(name);
            if (level < 0) continue;
            if (!groups.TryGetValue(baseName, out var set)) groups[baseName] = set = new SortedSet<int>();
            set.Add(level);
            maxLevel = Math.Max(maxLevel, level);
        }
        if (maxLevel < 1) return plan;
        plan.BaseFilter = name => Split(name).Level <= 0;
        for (int k = 1; k <= maxLevel; k++)
        {
            var level = k;
            plan.Levels.Add((null, name =>
            {
                var (baseName, l) = Split(name);
                if (l < 0) return true;   // LOD の無いノードは、どの LOD でもそのまま
                var chosen = groups[baseName].Where(x => x <= level).DefaultIfEmpty(-1).Max();
                return l == chosen;
            }));
        }
        return plan;
    }

    // ---------------------------------------------------------------------
    // 設定 (.meta の "lod")
    // ---------------------------------------------------------------------

    /// <summary>.meta の "lod" の切り替えの値 (無い / 読めない時は null)</summary>
    public static float[]? ReadMeta(string metaPath)
    {
        try
        {
            if (!File.Exists(metaPath)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("lod", out var lod) || lod.ValueKind != JsonValueKind.Object) return null;
            if (!lod.TryGetProperty("screenHeights", out var heights) || heights.ValueKind != JsonValueKind.Array) return null;
            var list = new List<float>();
            foreach (var value in heights.EnumerateArray())
                if (value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out var v) && float.IsFinite(v)) list.Add(Math.Clamp(v, 0.0f, 1.0f));
            return list.Count > 0 ? list.ToArray() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// v7.7 ST3 : .meta の "lod" の "shadowLod" (影を粗い LOD で描いてよいか。無ければ true)。
    /// 地形のように自分に影を落とす大きな物は false にする (粗い面が細かい面の上に出た所に、自分の影のしみが出る)
    /// </summary>
    public static bool ReadShadowLodMeta(string metaPath)
    {
        try
        {
            if (!File.Exists(metaPath)) return true;
            using var document = JsonDocument.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("lod", out var lod) || lod.ValueKind != JsonValueKind.Object) return true;
            return !(lod.TryGetProperty("shadowLod", out var value) && value.ValueKind == JsonValueKind.False);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// .meta の "lod" を書く (他の項目はそのまま)。screenHeights が null で shadowLod が true (既定) なら消す。.meta が無ければ false
    /// v7.7 : shadowLod が false の時だけ "shadowLod": false を書く
    /// </summary>
    public static bool WriteMeta(string metaPath, float[]? screenHeights, bool shadowLod = true)
    {
        if (!File.Exists(metaPath)) return false;
        using var document = JsonDocument.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
        if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
        var parts = new List<string>();
        if (screenHeights is { Length: > 0 }) parts.Add("\"screenHeights\": [" + string.Join(", ", screenHeights.Select(v => v.ToString("R", CultureInfo.InvariantCulture))) + "]");
        if (!shadowLod) parts.Add("\"shadowLod\": false");
        var json = parts.Count > 0 ? "{ " + string.Join(", ", parts) + " }" : null;
        var lines = new List<string>();
        var wrote = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.NameEquals("lod"))
            {
                if (json != null) lines.Add($"  \"lod\": {json}");
                wrote = true;
                continue;
            }
            var value = property.Value.ValueKind == JsonValueKind.String ? JsonSerializer.Serialize(property.Value.GetString(), SoundImportSettings.MetaJson) : property.Value.GetRawText();
            lines.Add($"  {JsonSerializer.Serialize(property.Name, SoundImportSettings.MetaJson)}: {value}");
        }
        if (!wrote && json != null) lines.Add($"  \"lod\": {json}");
        File.WriteAllText(metaPath, "{\r\n" + string.Join(",\r\n", lines) + "\r\n}\r\n", new UTF8Encoding(false));
        return true;
    }

    // ---------------------------------------------------------------------
    // 選び方
    // ---------------------------------------------------------------------

    /// <summary>
    /// 画面に占める高さの割合 (包み球の直径 / 画面の高さ)。projectionScaleY = 投影の M22 (透視 : 1 / tan(視野の半分) / 平行 : 2 / 高さ)
    /// </summary>
    /// <summary>
    /// v7.7 ST3 : 影で使う LOD (カメラの LOD + offset。一番粗い LOD = lodLevels まで)。
    /// 遠いカスケード (Shadows.LodFromCascade から) と点光源 / スポットの影で使う。近い段はカメラと同じ形
    /// </summary>
    public static int ShadowLevel(int cameraLevel, int lodLevels, int offset) =>
        Math.Clamp(cameraLevel + Math.Max(offset, 0), 0, Math.Max(lodLevels, 0));

    public static float ScreenHeight(float worldRadius, float distance, float projectionScaleY, bool orthographic) =>
        orthographic ? worldRadius * projectionScaleY : worldRadius * projectionScaleY / MathF.Max(distance, 1e-4f);

    /// <summary>
    /// 割合から番号を選ぶ (0 = 本体)。current = 今の番号 (粗い方から戻る時は Hysteresis 倍の余裕)。bias は割合に掛ける (大きいほど細かい形が長く続く)
    /// </summary>
    public static int Select(ReadOnlySpan<float> screenHeights, int levels, float screenHeight, int current, float bias = 1.0f)
    {
        var h = screenHeight * MathF.Max(bias, 1e-4f);
        var level = 0;
        for (int k = 0; k < levels; k++)
        {
            var threshold = k < screenHeights.Length ? screenHeights[k] : DefaultScreenHeight(k + 1);
            if (k < current) threshold *= Hysteresis;   // 今より細かい番号へ戻るには、少し大きくなる必要がある
            if (h < threshold) level = k + 1;
            else break;
        }
        return level;
    }
}

// 読み込んだモデルの LOD (AssetManager が持つ)
public sealed class ModelLodInfo
{
    /// <summary>LOD1, LOD2, ... のモデル (描画オブジェクトは作らない。本体のモデルの描く形を差し替える)</summary>
    public Model[] Levels = Array.Empty<Model>();
    /// <summary>切り替えの値 (Levels と同じ数。.meta の "lod" か既定)</summary>
    public float[] ScreenHeights = Array.Empty<float>();
    /// <summary>本体の包み球 (モデルの空間)</summary>
    public Vector3 Center;
    public float Radius;
    /// <summary>本体の箱の半分の大きさ (モデルの空間。シーンビューの LOD の表示)</summary>
    public Vector3 Extents;
    /// <summary>LOD ごとの三角形の数 (0 = 本体)</summary>
    public int[] Triangles = Array.Empty<int>();
    /// <summary>v7.7 ST3 : 影を粗い LOD で描いてよいか (.meta の "lod" の "shadowLod"。既定 true。地形は false 推奨)</summary>
    public bool ShadowLod = true;
}
