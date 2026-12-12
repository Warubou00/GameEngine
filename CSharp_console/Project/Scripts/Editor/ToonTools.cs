using System.Numerics;
using GameEngine;
using GameEngine.Editor;
using ImGuiNET;

namespace GameEngine_console.Editor;

// ==========================================================================
// 見本 : トゥーンの道具 (TS2。SampleProject のエディターのスクリプト。エンジンには入っていない)
//   Toon > Make Toon Materials : 選んだ物 (と子) のマテリアルの名前から部位を当て、隣に「名前_Toon.material.json」を作って付け替える
//                                (Samples/Toon の .hlsl と部位の見本の値。元のテクスチャ / 色を BaseMap / BaseColor に写す)
//                                TS3 : Blender の Tsumugi FBX IO 1.3.0「Toon Parts」で分けたモデルは、サブメッシュのマテリアルが
//                                Face / Skin / Hair / Eye / Cloth (.001 などの番号付きも) なので、そのまま部位ごとのシェーダー / 値になる
//                                TS5 : Hair → ToonHair (天使の輪) / Eye → ToonEye (影なし、ハイライト) / Cloth は隣の <名前>_Metallic.png を光沢のマスクに。
//                                前に作った Toon のマテリアルも、部位のシェーダーが変わっていれば付け替える (値は残し、無い見本の値だけ足す)
//                                TS6 : Face → ToonFace。テクスチャの隣に FaceShadowMap.png / .json (Blender の Bake Face Shadow) があれば
//                                Use Face Shadow Map と地図の中心 / 大きさ / 頭の大きさ、全部の部位の Head Fallback Center (ToonCharacter の無い時) を入れる
//   Toon > Create Toon Demo    : 今のシーンに見本の球 / 箱 / 床を置く (Base / Skin / Cloth / 比べる PBR)
//   Toon > Toon Preview (窓)   : 太陽の向きを回す / PBR と比べる / 見本の値 (やわらかい / くっきり / 夕方)
// ==========================================================================
public static class ToonTools
{
    public const string Folder         = "Assets/Samples/Toon";
    public const string MaterialFolder = "Assets/Samples/Toon/Materials";
    public const string Suffix         = "_Toon";

    public enum Part { Base, Skin, Face, Hair, Eye, Cloth }

    /// <summary>マテリアルの名前から部位を当てる (大文字小文字 / "_1" ".001" などの後ろの番号は見ない)</summary>
    public static Part Guess(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("face")) return Part.Face;
        if (n.Contains("skin") || n.Contains("body")) return Part.Skin;
        if (n.Contains("hair")) return Part.Hair;
        if (n.Contains("eye")) return Part.Eye;
        if (n.Contains("cloth") || n.Contains("dress") || n.Contains("shirt") || n.Contains("skirt")) return Part.Cloth;
        return Part.Base;
    }

    /// <summary>部位のシェーダー (TS2 : Base / Skin / Cloth、TS5 : Hair / Eye、TS6 : Face)</summary>
    public static string ShaderFor(Part part) => part switch
    {
        Part.Skin  => $"{Folder}/ToonSkin.hlsl",
        Part.Cloth => $"{Folder}/ToonCloth.hlsl",
        Part.Hair  => $"{Folder}/ToonHair.hlsl",
        Part.Face  => $"{Folder}/ToonFace.hlsl",
        Part.Eye   => $"{Folder}/ToonEye.hlsl",
        _          => $"{Folder}/ToonBase.hlsl",
    };

    /// <summary>部位の見本の値 (シェーダーの既定と違う物だけ)</summary>
    public static Dictionary<string, object> PresetFor(Part part) => part switch
    {
        Part.Skin or Part.Face => new() { ["ShadowColor"] = new Vector4(0.96f, 0.76f, 0.74f, 1), ["ShadowSoftness"] = 0.03f, ["RimStrength"] = 0.2f },
        Part.Hair  => new() { ["ShadowColor"] = new Vector4(0.70f, 0.66f, 0.86f, 1), ["RimStrength"] = 0.35f },
        Part.Eye   => new() { ["ShadowColor"] = new Vector4(0.92f, 0.92f, 0.96f, 1), ["ReceiveShadowStrength"] = 0.0f, ["RimStrength"] = 0.0f, ["OutlineWidth"] = 0.0f },
        Part.Cloth => new() { ["ShadowColor"] = new Vector4(0.76f, 0.73f, 0.88f, 1), ["Shadow2Enabled"] = 1.0f, ["Shadow2Color"] = new Vector4(0.56f, 0.53f, 0.74f, 1),
                              ["ShadowSoftness"] = 0.06f },
        _          => new(),
    };

    public static bool IsToon(Material? m) => m?.Shader is { } s && s.StartsWith($"{Folder}/Toon", StringComparison.Ordinal);

    /// <summary>元のマテリアルから Toon のマテリアルを作る / 直す (隣に 名前_Toon)。part を省くと名前から当てる</summary>
    public static Material MakeToon(Material source, Part? part = null)
    {
        var assets = EditorApi.Engine.Assets;
        var folder = Path.GetDirectoryName(source.Path)!.Replace('\\', '/');
        var stem = Path.GetFileName(source.Path)[..^".material.json".Length];
        var kind = part ?? Guess(stem);
        var path = $"{folder}/{stem}{Suffix}.material.json";
        var toon = File.Exists(EditorApi.Assets.FullPath(path)) ? assets.LoadMaterial(path) : assets.CreateMaterialAsset(folder, stem + Suffix);
        toon.Shader = ShaderFor(kind);
        toon.ShaderValues.Clear();
        if (source.Texture != null) toon.ShaderValues["BaseMap"] = source.Texture;
        toon.ShaderValues["BaseColor"] = source.Color;
        foreach (var (name, value) in PresetFor(kind)) toon.ShaderValues[name] = value;
        if (kind == Part.Cloth && GlossMaskFor(source.Texture) is { } mask) { toon.ShaderValues["UseGlossMask"] = 1.0f; toon.ShaderValues["GlossMask"] = mask; }
        ApplyFaceMap(toon, kind, source.Texture, overwrite: true);
        toon.Color = source.Color;
        toon.Texture = source.Texture;
        toon.DoubleSided = source.DoubleSided;
        toon.Apply();
        toon.Save();
        Console.WriteLine($"[Toon] {source.Path} ({kind}) -> {path} ({toon.Shader})");
        return toon;
    }

    /// <summary>TS5 : 色のテクスチャ (…_BaseColor.png など) の隣の …_Metallic.png (光沢のマスク)。無ければ null</summary>
    public static string? GlossMaskFor(string? texture)
    {
        if (string.IsNullOrEmpty(texture)) return null;
        var folder = Path.GetDirectoryName(texture)!.Replace('\\', '/');
        var stem = Path.GetFileNameWithoutExtension(texture);
        var cut = stem.LastIndexOf('_');
        var path = $"{folder}/{(cut > 0 ? stem[..cut] : stem)}_Metallic.png";
        return File.Exists(EditorApi.Assets.FullPath(path)) ? path : null;
    }

    /// <summary>TS6 : 色のテクスチャの隣の FaceShadowMap.png / .json (Blender の Bake Face Shadow)。無ければ null</summary>
    public static (string Png, Vector2 Center, float Size, Vector3 HeadRadius, Vector3 HeadCenter)? FaceMapFor(string? texture)
    {
        if (string.IsNullOrEmpty(texture)) return null;
        var folder = Path.GetDirectoryName(texture)!.Replace('\\', '/');
        var png = $"{folder}/FaceShadowMap.png";
        var json = EditorApi.Assets.FullPath($"{folder}/FaceShadowMap.json");
        if (!File.Exists(EditorApi.Assets.FullPath(png)) || !File.Exists(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(json));
            var r = doc.RootElement;
            float at(string name, int i) => r.GetProperty(name)[i].GetSingle();
            return (png, new Vector2(at("center", 0), at("center", 1)), r.GetProperty("size").GetSingle(),
                    new Vector3(at("headRadius", 0), at("headRadius", 1), at("headRadius", 2)), new Vector3(at("headCenter", 0), at("headCenter", 1), at("headCenter", 2)));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            Console.WriteLine($"[Toon] {json} : {ex.Message}");
            return null;
        }
    }

    /// <summary>TS6 : 顔の影の地図の値を入れる (Face : Use Face Shadow Map / 地図 / 頭の大きさ、全部の部位 : Head Fallback Center)。overwrite = false なら無い値だけ</summary>
    public static void ApplyFaceMap(Material toon, Part kind, string? texture, bool overwrite)
    {
        if (FaceMapFor(texture) is not { } map) return;
        void set(string name, object value) { if (overwrite) toon.ShaderValues[name] = value; else toon.ShaderValues.TryAdd(name, value); }
        set("HeadFallbackCenter", new Vector4(map.HeadCenter, 0));
        if (kind != Part.Face) return;
        set("UseFaceShadowMap", 1.0f);
        set("FaceShadowMap", map.Png);
        set("FaceMapCenter", new Vector4(map.Center, 0, 0));
        set("FaceMapSize", map.Size);
        set("HeadRadius", new Vector4(map.HeadRadius, 0));
    }

    /// <summary>
    /// TS6 : ToonCharacter の無い時 (編集中) の頭の空間を、メッシュの物の空間で入れる (Head Fallback Center / Up / Forward)。
    /// FBX のメッシュは物が回っている事がある (Girl は Blender の Z 上のまま X に 90 度) ので、キャラクター (root) の空間 (上 Y / 前 -Z) の値を
    /// メッシュの物の空間へ直す。値は FaceShadowMap.json の頭の中心 (色のテクスチャの隣にある時だけ)
    /// </summary>
    public static void HeadFallbackFor(Entity root, Entity mesh, Material?[] materials)
    {
        var world = EditorApi.World;
        if (!Matrix4x4.Invert(Hierarchy.GetWorldMatrix(world, mesh), out var worldToMesh)) return;
        var rootToMesh = Hierarchy.GetWorldMatrix(world, root) * worldToMesh;
        foreach (var toon in materials.Distinct())
        {
            if (toon == null || !IsToon(toon) || toon.Path == "") continue;
            var texture = toon.ShaderValues.TryGetValue("BaseMap", out var b) ? b as string : null;
            if (FaceMapFor(texture) is not { } map) continue;
            toon.ShaderValues["HeadFallbackCenter"] = new Vector4(Vector3.Transform(map.HeadCenter, rootToMesh), 0);
            toon.ShaderValues["HeadFallbackUp"] = new Vector4(Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, rootToMesh)), 0);
            toon.ShaderValues["HeadFallbackForward"] = new Vector4(Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, rootToMesh)), 0);
            toon.Apply();
            toon.Save();
        }
    }

    /// <summary>
    /// TS5 : 前に作った Toon のマテリアルの部位のシェーダーが、今の ShaderFor と違えば付け替える (Hair / Eye が ToonBase だった物)。
    /// 値は残し、無い見本の値だけ足す。付け替えたら true
    /// </summary>
    public static bool UpgradeToon(Material toon)
    {
        var stem = Path.GetFileName(toon.Path);
        if (!stem.EndsWith(Suffix + ".material.json", StringComparison.Ordinal)) return false;
        var kind = Guess(stem[..^(Suffix.Length + ".material.json".Length)]);
        var shader = ShaderFor(kind);
        if (toon.Shader == shader) return false;
        toon.Shader = shader;
        foreach (var (name, value) in PresetFor(kind)) toon.ShaderValues.TryAdd(name, value);
        if (kind == Part.Cloth && GlossMaskFor(toon.ShaderValues.TryGetValue("BaseMap", out var map) ? map as string : null) is { } mask)
        {
            toon.ShaderValues.TryAdd("UseGlossMask", 1.0f);
            toon.ShaderValues.TryAdd("GlossMask", mask);
        }
        ApplyFaceMap(toon, kind, toon.ShaderValues.TryGetValue("BaseMap", out var baseMap) ? baseMap as string : null, overwrite: false);   // TS6
        toon.Apply();
        toon.Save();
        Console.WriteLine($"[Toon] {toon.Path} ({kind}) : shader -> {shader}");
        return true;
    }

    /// <summary>Toon のマテリアルの元 (名前_Toon → 名前)。無ければ null</summary>
    public static Material? SourceOf(Material toon)
    {
        if (!toon.Path.EndsWith(Suffix + ".material.json", StringComparison.Ordinal)) return null;
        var path = toon.Path[..^(Suffix.Length + ".material.json".Length)] + ".material.json";
        return File.Exists(EditorApi.Assets.FullPath(path)) ? EditorApi.Engine.Assets.LoadMaterial(path) : null;
    }

    public static List<Entity> WithChildren(Entity root)
    {
        var list = new List<Entity>();
        void walk(Entity e)
        {
            list.Add(e);
            foreach (var child in Hierarchy.GetChildren(EditorApi.World, e)) walk(child);
        }
        if (EditorApi.World.IsAlive(root)) walk(root);
        return list;
    }

    /// <summary>選んだ物と子の MeshRenderer のマテリアルを Toon にする (元に戻せる)。作った / 付けた数を返す</summary>
    [MenuItem("Toon/Make Toon Materials")]
    public static void MakeToonMaterials() => MakeToonMaterialsFor(EditorApi.Selected);

    public static int MakeToonMaterialsFor(Entity root)
    {
        var world = EditorApi.World;
        if (!world.IsAlive(root)) { Console.WriteLine("[Toon] Select a model (its children are included)"); return 0; }
        var made = new Dictionary<Material, Material>();
        var upgraded = new HashSet<Material>();
        int count = 0;
        foreach (var e in WithChildren(root).Where(e => world.Has<MeshRenderer>(e)))
        {
            var materials = (Material?[])world.Get<MeshRenderer>(e).Materials.Clone();
            var changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                var m = materials[i];
                if (m == null) continue;
                if (IsToon(m))
                {
                    if (m.Path != "" && upgraded.Add(m) && UpgradeToon(m)) count++;   // TS5
                    continue;
                }
                if (m.Path == "") { Console.WriteLine($"[Toon] {world.GetName(e)} : material {i} has no file (save it as a material asset first)"); continue; }
                if (!made.TryGetValue(m, out var toon)) made[m] = toon = MakeToon(m);
                materials[i] = toon;
                changed = true;
                count++;
            }
            if (changed) EditorApi.Modify<MeshRenderer>(e, r => { r.Materials = materials; return r; });
            HeadFallbackFor(root, e, materials);   // TS6
        }
        Console.WriteLine($"[Toon] Make Toon Materials : {made.Count} materials, {count} slots");
        return count;
    }

    /// <summary>Toon ⇔ 元 (PBR) を付け替える (比べる時。元に戻せる)。toToon = false で元へ</summary>
    public static int Swap(Entity root, bool toToon)
    {
        var world = EditorApi.World;
        int count = 0;
        foreach (var e in WithChildren(root).Where(e => world.Has<MeshRenderer>(e)))
        {
            var materials = (Material?[])world.Get<MeshRenderer>(e).Materials.Clone();
            var changed = false;
            for (int i = 0; i < materials.Length; i++)
            {
                var m = materials[i];
                if (m == null) continue;
                Material? other = null;
                if (!toToon && IsToon(m)) other = SourceOf(m);
                else if (toToon && !IsToon(m) && m.Path.EndsWith(".material.json", StringComparison.Ordinal))
                {
                    var path = m.Path[..^".material.json".Length] + Suffix + ".material.json";
                    if (File.Exists(EditorApi.Assets.FullPath(path))) other = EditorApi.Engine.Assets.LoadMaterial(path);
                }
                if (other == null) continue;
                materials[i] = other;
                changed = true;
                count++;
            }
            if (changed) EditorApi.Modify<MeshRenderer>(e, r => { r.Materials = materials; return r; });
        }
        return count;
    }

    // ---------------------------------------------------------------------
    // 見本の物
    // ---------------------------------------------------------------------
    /// <summary>見本のマテリアル (Samples/Toon/Materials) を作る / 読む。名前 → マテリアル</summary>
    public static Dictionary<string, Material> DemoMaterials()
    {
        var assets = EditorApi.Engine.Assets;
        Directory.CreateDirectory(EditorApi.Assets.FullPath(MaterialFolder));
        EditorApi.Assets.Refresh();
        Material get(string name, Action<Material> setup)
        {
            var path = $"{MaterialFolder}/{name}.material.json";
            if (File.Exists(EditorApi.Assets.FullPath(path))) return assets.LoadMaterial(path);
            var m = assets.CreateMaterialAsset(MaterialFolder, name);
            setup(m);
            m.Apply();
            m.Save();
            return m;
        }
        void toon(Material m, Part part, Vector4 color)
        {
            m.Shader = ShaderFor(part);
            m.ShaderValues["BaseColor"] = color;
            foreach (var (k, v) in PresetFor(part)) m.ShaderValues[k] = v;
        }
        return new()
        {
            ["Base"]   = get("Toon_Base",   m => toon(m, Part.Base,  new Vector4(0.55f, 0.75f, 1.00f, 1))),
            ["Skin"]   = get("Toon_Skin",   m => toon(m, Part.Skin,  new Vector4(1.00f, 0.86f, 0.78f, 1))),
            ["Cloth"]  = get("Toon_Cloth",  m => toon(m, Part.Cloth, new Vector4(0.95f, 0.45f, 0.55f, 1))),
            ["Ground"] = get("Toon_Ground", m => { toon(m, Part.Base, new Vector4(0.80f, 0.86f, 0.78f, 1)); m.ShaderValues["RimStrength"] = 0.0f; m.ShaderValues["OutlineWidth"] = 0.0f; }),
            ["Pbr"]    = get("Pbr_Compare", m => { m.Color = new Vector4(0.55f, 0.75f, 1.00f, 1); m.Roughness = 0.5f; }),
        };
    }

    /// <summary>今のシーンに見本を置く (床 / 球 3 つ / 比べる PBR の球 / 影を落とす箱)。作った物の名前は "Toon ..."</summary>
    [MenuItem("Toon/Create Toon Demo")]
    public static void CreateToonDemo()
    {
        var assets = EditorApi.Engine.Assets;
        var mats = DemoMaterials();
        var sphere = assets.LoadPrimitive(PrimitiveShape.Sphere);
        var cube = assets.LoadPrimitive(PrimitiveShape.Cube);
        void place(string name, Model model, Material material, Vector3 position, Vector3 scale) =>
            EditorApi.CreateEntity(name, position, e =>
            {
                ref var t = ref EditorApi.World.Get<Transform>(e);
                t.Scale = scale;
                t.MarkDirty();
                EditorApi.World.Add(e, new MeshRenderer(model) { Materials = new Material?[] { material } });
            });
        place("Toon Ground",       cube,   mats["Ground"], new Vector3(0, -0.05f, 0),   new Vector3(14, 0.1f, 10));
        place("Toon Base Sphere",  sphere, mats["Base"],   new Vector3(-3.0f, 1, 0),    new Vector3(1.6f));
        place("Toon Skin Sphere",  sphere, mats["Skin"],   new Vector3(-1.0f, 1, 0),    new Vector3(1.6f));
        place("Toon Cloth Sphere", sphere, mats["Cloth"],  new Vector3(1.0f, 1, 0),     new Vector3(1.6f));
        place("PBR Sphere",        sphere, mats["Pbr"],    new Vector3(3.0f, 1, 0),     new Vector3(1.6f));
        place("Toon Pillar",       cube,   mats["Base"],   new Vector3(-2.0f, 1.25f, 2.2f), new Vector3(0.5f, 2.5f, 0.5f));
        Console.WriteLine("[Toon] Create Toon Demo : 6 objects (save the scene to keep them)");
    }

    // ---------------------------------------------------------------------
    // Toon Preview の値
    // ---------------------------------------------------------------------
    public enum Look { Soft, Crisp, Evening }

    /// <summary>見本の値を root の下の Toon のマテリアルへ (ファイルに保存する)。Evening は太陽の色も変える</summary>
    public static int ApplyLook(Entity root, Look look)
    {
        var world = EditorApi.World;
        var done = new HashSet<Material>();
        foreach (var e in WithChildren(root).Where(e => world.Has<MeshRenderer>(e)))
        {
            foreach (var m in world.Get<MeshRenderer>(e).Materials)
            {
                if (m == null || !IsToon(m) || !done.Add(m)) continue;
                switch (look)
                {
                    case Look.Soft:    m.ShaderValues["ShadowSoftness"] = 0.08f;  m.ShaderValues["RimStrength"] = 0.2f; m.ShaderValues["AmbientStrength"] = 1.2f; break;
                    case Look.Crisp:   m.ShaderValues["ShadowSoftness"] = 0.005f; m.ShaderValues["RimStrength"] = 0.4f; m.ShaderValues["AmbientStrength"] = 1.0f; break;
                    case Look.Evening: m.ShaderValues["ShadowColor"] = new Vector4(0.62f, 0.56f, 0.86f, 1); m.ShaderValues["RimColor"] = new Vector4(1.0f, 0.75f, 0.55f, 1);
                                       m.ShaderValues["RimStrength"] = 0.5f; break;
                }
                m.Apply();
                m.Save();
            }
        }
        if (look == Look.Evening && Sun() is { } sun) EditorApi.Modify<DirectionalLight>(sun, l => { l.Color = new Vector3(1.0f, 0.72f, 0.5f); return l; });
        return done.Count;
    }

    /// <summary>シーンの主の平行光源 (一番目)</summary>
    public static Entity? Sun()
    {
        foreach (var e in EditorApi.World.Entities)
            if (EditorApi.World.Has<DirectionalLight>(e) && EditorApi.World.Has<Transform>(e) && EditorApi.World.IsActive(e)) return e;
        return null;
    }

    /// <summary>太陽を「左右の角度 / 高さ」に向ける (光の進む向き = 回転 × +Z)</summary>
    public static Quaternion SunRotation(float yawDegrees, float elevationDegrees) =>
        Quaternion.CreateFromYawPitchRoll(yawDegrees * MathF.PI / 180.0f, elevationDegrees * MathF.PI / 180.0f, 0.0f);
}

[EditorWindow("Toon/Toon Preview")]
public sealed class ToonPreviewWindow : EditorWindow
{
    public override string Title => "Toon Preview";

    private float _yaw = 30.0f, _elevation = 45.0f;
    private Quaternion? _savedSun;   // 回す前の太陽の向き (Restore で戻す)
    private bool _pbr;

    public override void OnGUI()
    {
        var target = EditorApi.Selected;
        var name = World.IsAlive(target) ? World.GetName(target) : "(nothing)";
        ImGui.TextWrapped($"Character : {name}  (select the character's root; its children are included)");
        if (ImGui.Button("Make Toon Materials")) ToonTools.MakeToonMaterialsFor(target);
        ImGui.SameLine();
        if (ImGui.Checkbox("Compare with PBR", ref _pbr)) ToonTools.Swap(target, !_pbr);

        ImGui.SeparatorText("Sun");
        if (ToonTools.Sun() is { } sun)
        {
            var changed = ImGui.SliderFloat("Around", ref _yaw, -180.0f, 180.0f, "%.0f deg");
            changed |= ImGui.SliderFloat("Height", ref _elevation, 5.0f, 90.0f, "%.0f deg");
            if (changed)
            {
                _savedSun ??= World.Get<Transform>(sun).Rotation;
                var rotation = ToonTools.SunRotation(_yaw, _elevation);
                EditorApi.Modify<Transform>(sun, t => { t.Rotation = rotation; t.MarkDirty(); return t; });
            }
            ImGui.BeginDisabled(_savedSun == null);
            if (ImGui.Button("Restore the sun") && _savedSun is { } saved)
            {
                EditorApi.Modify<Transform>(sun, t => { t.Rotation = saved; t.MarkDirty(); return t; });
                _savedSun = null;
            }
            ImGui.EndDisabled();
        }
        else ImGui.TextDisabled("No directional light in the scene");

        ImGui.SeparatorText("Looks (saved to the Toon materials)");
        if (ImGui.Button("Soft")) ToonTools.ApplyLook(target, ToonTools.Look.Soft);
        ImGui.SameLine();
        if (ImGui.Button("Crisp")) ToonTools.ApplyLook(target, ToonTools.Look.Crisp);
        ImGui.SameLine();
        if (ImGui.Button("Evening")) ToonTools.ApplyLook(target, ToonTools.Look.Evening);
        ImGui.TextDisabled("Tip : Camera > Tonemapper = Neutral keeps the toon colors");
    }
}
