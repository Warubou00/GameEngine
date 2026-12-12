using System.Numerics;
using System.Reflection;
using GameEngine.Rendering;

namespace GameEngine.Editor;

// ==========================================================================
// 見本 : トゥーン TS2 の確認 (--editor-test-section toon。見本のプロジェクトで。エンジンの機能ではない)
//   1. Samples/Toon の ToonBase / ToonSkin / ToonCloth が ToonCommon を @include してコンパイルできる / 値のまとまり
//   2. Toon > Create Toon Demo : 見本の物を置き、自分のシェーダーの物として描かれる
//   3. Toon > Make Toon Materials : 名前から部位を当てて 名前_Toon を作る / 元の色とテクスチャを写す / PBR と付け替える
//   4. スキンのモデル (Arm、Package では Girl) に Toon を付けても曲がって描ける
//      TS3 : Girl が Blender の Toon Parts で Face / Skin / Hair / Eye / Cloth に分かれていれば、部位ごとのシェーダー / 見本の値になる
//   5. Forward / Forward + SSAO / Deferred / MSAA で同じ数を描く
// 撮る (外の PrintWindow で撮って画素を数える) : toon-view-steps / toon-view-steps3 / toon-view-forward / -ssao / -deferred / -msaa
//   TS3 : toon-view-girl / toon-view-girl-pbr (Girl の上半身を近くから。Toon Parts の部位ごとの Toon / 比べる PBR。止めた姿勢)
// ベンチ : toon-bench (PBR と Toon、1 体 / 10 体の GPU の時間。Package では Girl)
// 見本のシーンを書く : toon-write-demo (Assets/Scenes/toon_demo.scene.json。Package では Girl も歩く)
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string ToonFolder = "Assets/Samples/Toon";
    private const string ToonTestFolder = "Assets/_ToonTest";

    private Type toonTools() => EditorExtensions.MenuItems.First(m => m.Path == "Toon/Make Toon Materials").Method.DeclaringType!;
    private object? toonCall(string method, params object?[] args) =>
        toonTools().GetMethods(BindingFlags.Public | BindingFlags.Static).First(m => m.Name == method && m.GetParameters().Length == args.Length).Invoke(null, args);
    private void toonMenu(string path) => EditorExtensions.MenuItems.First(m => m.Path == path).Method.Invoke(null, null);

    private void toonNewScene()
    {
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
    }

    // 新しいシーンのカメラ / 太陽を決まった値にする (撮る時に色を数えられるように : トーンマップ無し / 露出 1 / 太陽 白 1)
    private void toonCameraAndSun(RenderPath path, AntiAliasing aa, bool ssao, Tonemapper tonemapper, float yaw, float elevation)
    {
        foreach (var e in World.Entities.ToList())
        {
            if (World.Has<Camera>(e))
            {
                ref var c = ref World.Get<Camera>(e);
                c.RenderPath = path; c.AntiAliasing = aa; c.Ssao.Enabled = ssao; c.Tonemapper = tonemapper; c.Exposure = 1.0f; c.Gamma = 2.2f;
            }
            if (World.Has<DirectionalLight>(e))
            {
                ref var l = ref World.Get<DirectionalLight>(e);
                l.Color = Vector3.One; l.Intensity = 1.0f; l.CastShadows = true;
                ref var t = ref World.Get<Transform>(e);
                t.Rotation = Quaternion.CreateFromYawPitchRoll(yaw * MathF.PI / 180.0f, elevation * MathF.PI / 180.0f, 0.0f);
                t.MarkDirty();
            }
        }
        var g = _app.Engine.Graphics;
        g.Tonemapper = tonemapper;
        g.Exposure = 1.0f;
        g.AntiAliasing = aa;
    }

    private Entity toonPrimitive(PrimitiveShape shape, Material material, Vector3 position, Vector3 scale, string name)
    {
        var e = _app.CreatePrimitive(shape, Entity.Null);
        World.SetName(e, name);
        ref var t = ref World.Get<Transform>(e);
        t.Position = position; t.Scale = scale; t.MarkDirty();
        World.Get<MeshRenderer>(e).Materials = new Material?[] { material };
        return e;
    }

    private Material toonTestMaterial(string name, string shader, params (string Key, object Value)[] values)
    {
        var assets = _app.Engine.Assets;
        Directory.CreateDirectory(_app.Database.FullPath(ToonTestFolder));
        _app.Database.Refresh();
        var m = assets.CreateMaterialAsset(ToonTestFolder, name);
        m.Shader = shader;
        foreach (var (k, v) in values) m.ShaderValues[k] = v;
        m.Apply();
        m.Save();
        return m;
    }

    private void toonCleanup(params string[] extraFiles)
    {
        var database = _app.Database;
        toonNewScene();
        if (Directory.Exists(database.FullPath(ToonTestFolder))) Directory.Delete(database.FullPath(ToonTestFolder), true);
        if (File.Exists(database.FullPath(ToonTestFolder) + ".meta")) File.Delete(database.FullPath(ToonTestFolder) + ".meta");
        foreach (var f in extraFiles)
        {
            if (File.Exists(database.FullPath(f))) File.Delete(database.FullPath(f));
            if (File.Exists(database.FullPath(f) + ".meta")) File.Delete(database.FullPath(f) + ".meta");
        }
        database.Refresh();
    }

    private const string ToonGirlFolder = "Assets/Models/fbx/sampleGirl/Girl_reskininng";
    private bool toonHasGirl => _app.Database.Find($"{ToonGirlFolder}/Girl.skl.fbx") != null;

    // スキンのキャラクター (Package では Girl、無ければ Arm) を置き、マテリアルのファイルを付ける
    //   Girl : モデルのサブメッシュごとのマテリアル (TS3 の Toon Parts なら Face / Skin / Hair / Eye / Cloth。前の 1 つの物なら Material.001)
    //   Arm  : Arm_Materials/Skin を全部に
    private Entity toonCharacter(Vector3 position, out List<string> materialPaths)
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var girl = toonHasGirl;
        var skeleton = girl ? $"{ToonGirlFolder}/Girl.skl.fbx" : "Assets/Samples/Fbx/Arm.skl.fbx";
        var root = _app.CreateAnimated(database.Find(skeleton)!, position, Entity.Null);
        var paths = new List<string>();
        foreach (var e in EditorWorld.WithDescendants(World, root).Where(e => World.Has<MeshRenderer>(e)))
        {
            ref var r = ref World.Get<MeshRenderer>(e);
            var materials = girl ? assets.CreateModelMaterialAssets(r.Model)
                                 : Enumerable.Repeat<Material?>(assets.LoadMaterial("Assets/Samples/Fbx/Arm_Materials/Skin.material.json"), Math.Max(1, r.Materials.Length)).ToArray();
            r.Materials = materials;
            paths.AddRange(materials.Where(m => m != null).Select(m => m!.Path));
        }
        materialPaths = paths.Distinct().ToList();
        if (girl && database.Find($"{ToonGirlFolder}/Girl_Walk.anm.fbx") != null)
        {
            ref var a = ref World.Get<Animator>(root);
            a.Clip = _app.Engine.Assets.LoadAnimationClip($"{ToonGirlFolder}/Girl_Walk.anm.fbx");
            a.Loop = true;
            a.Playing = true;
        }
        return root;
    }

    private IEnumerable<int> toonSamples()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var graphics = _app.Engine.Graphics;
        _app.CloseToolWindowsForTest();
        if (database.Find($"{ToonFolder}/ToonCommon.hlsl") == null || !EditorExtensions.MenuItems.Any(m => m.Path == "Toon/Make Toon Materials"))
        {
            Console.WriteLine("[toon] skipped : this project has no Samples/Toon (the sample project only)");
            yield break;
        }

        // ---------- 1. シェーダー ----------
        var shaders = new[] { "ToonBase", "ToonSkin", "ToonCloth" }.Select(n => assets.LoadShader($"{ToonFolder}/{n}.hlsl")).ToList();
        check(shaders.All(s => s.IsValid && s.Error == null && s.Includes.Contains($"{ToonFolder}/ToonCommon.hlsl")),
              $"[toon] ToonBase / ToonSkin / ToonCloth compile with @include ToonCommon ({string.Join(" | ", shaders.Select(s => s.Error?.Split('\n')[0] ?? "ok"))})");
        var groups = shaders[0].Parameters.Select(p => p.Group).Distinct().ToList();
        var shadow2 = shaders[0].Parameters.FirstOrDefault(p => p.Name == "Shadow2Color");
        check(new[] { "Base", "Shadow", "Ambient", "Rim", "Specular", "Lights", "Emission" }.All(groups.Contains) && shadow2?.Condition == "Shadow2Enabled" &&
              shaders[0].Parameters.Any(p => p.Name == "Shadow2Enabled" && p.Toggle) &&
              shaders[1].Parameters.Any(p => p.Name == "TerminatorColor" && p.Group == "Skin") && shaders[2].Parameters.Any(p => p.Name == "NormalMap" && p.Group == "Cloth"),
              $"[toon] parameters are grouped ({string.Join(", ", groups)})");
        yield return 0;

        // ---------- 2. Create Toon Demo ----------
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        var demoMaterialsBefore = Directory.Exists(database.FullPath($"{ToonFolder}/Materials"));
        toonMenu("Toon/Create Toon Demo");
        var demo = World.Entities.Where(e => World.Has<EntityInfo>(e) && (World.GetName(e).StartsWith("Toon ") || World.GetName(e) == "PBR Sphere")).ToList();
        _app.SetEditorCamera(new Vector3(0, 4.0f, -13.0f), 0.0f, 15.0f);
        toonCameraAndSun(RenderPath.Forward, AntiAliasing.Fxaa, false, Tonemapper.ACES, 30.0f, 45.0f);
        for (int i = 0; i < 5; i++) yield return 0;
        var drawnForward = graphics.CustomDrawCount;
        check(demo.Count == 6 && drawnForward == 5, $"[toon] Create Toon Demo places 6 objects, 5 drawn with the toon shaders ({demo.Count}, {drawnForward})");

        // ---------- 5. 描き方 ----------
        var paths = new List<string>();
        foreach (var (label, path, aa, ssao) in new[] { ("Forward+SSAO", RenderPath.Forward, AntiAliasing.Fxaa, true), ("Deferred", RenderPath.Deferred, AntiAliasing.Fxaa, false),
                                                       ("MSAA 4x", RenderPath.Forward, AntiAliasing.Msaa4x, false), ("Deferred+SSAO", RenderPath.Deferred, AntiAliasing.None, true) })
        {
            toonCameraAndSun(path, aa, ssao, Tonemapper.ACES, 30.0f, 45.0f);
            for (int i = 0; i < 5; i++) yield return 0;
            paths.Add($"{label} {graphics.CustomDrawCount}");
            check(graphics.CustomDrawCount == drawnForward, $"[toon] {label} draws the same toon objects ({graphics.CustomDrawCount} / {drawnForward})");
        }
        toonCameraAndSun(RenderPath.Forward, AntiAliasing.Fxaa, false, Tonemapper.ACES, 30.0f, 45.0f);

        // ---------- 3. Make Toon Materials ----------
        var parts = new[] { "Face", "Hair_1", "Skin", "Cloth.001", "Eye", "Prop" }.Select(n => toonTestMaterial(n, null!)).ToList();
        var texture = database.Entries.FirstOrDefault(e => e.Kind == AssetKind.Texture)?.Path;
        parts[5].Texture = texture;
        parts[5].Color = new Vector4(0.2f, 0.4f, 0.6f, 1);
        parts[5].Apply();
        parts[5].Save();
        var holder = toonPrimitive(PrimitiveShape.Cube, parts[0], new Vector3(0, 1, -3), Vector3.One, "Toon Parts Holder");
        World.Get<MeshRenderer>(holder).Materials = parts.Cast<Material?>().ToArray();
        var count = (int)toonCall("MakeToonMaterialsFor", holder)!;
        var toon = World.Get<MeshRenderer>(holder).Materials;
        string shaderOf(int i) => Path.GetFileNameWithoutExtension(toon[i]?.Shader ?? "");
        check(count == 6 && toon.Select(m => m!.Path).SequenceEqual(new[] { "Face", "Hair_1", "Skin", "Cloth.001", "Eye", "Prop" }.Select(n => $"{ToonTestFolder}/{n}_Toon.material.json")) &&
              shaderOf(0) == "ToonFace" && shaderOf(1) == "ToonHair" && shaderOf(4) == "ToonEye" && shaderOf(2) == "ToonSkin" && shaderOf(3) == "ToonCloth" && shaderOf(5) == "ToonBase" &&
              toon[0]!.ShaderValues["ShadowColor"] is Vector4 faceShadow && faceShadow.X > 0.9f && toon[3]!.ShaderValues["Shadow2Enabled"] is float on && on == 1.0f &&
              toon[4]!.ShaderValues["ReceiveShadowStrength"] is float eye && eye == 0.0f,
              $"[toon] Make Toon Materials guesses the part from the name ({count} : {string.Join(", ", Enumerable.Range(0, toon.Length).Select(shaderOf))})");
        var reread = new Material();
        reread.FromJson(File.ReadAllText(database.FullPath(toon[5]!.Path)));
        check(texture == null || (reread.ShaderValues.TryGetValue("BaseMap", out var map) && map as string == texture) &&
              reread.ShaderValues["BaseColor"] is Vector4 baseColor && baseColor.Y == 0.4f && reread.Shader == $"{ToonFolder}/ToonBase.hlsl",
              $"[toon] the original texture and color are copied to BaseMap / BaseColor ({texture})");
        reread.Dispose();
        var again = (int)toonCall("MakeToonMaterialsFor", holder)!;
        var back = (int)toonCall("Swap", holder, false)!;
        var backPaths = World.Get<MeshRenderer>(holder).Materials.Select(m => m!.Path).ToList();
        var forth = (int)toonCall("Swap", holder, true)!;
        check(again == 0 && back == 6 && backPaths.SequenceEqual(parts.Select(m => m.Path)) && forth == 6 && World.Get<MeshRenderer>(holder).Materials[2]!.Path.EndsWith("Skin_Toon.material.json"),
              $"[toon] toon materials are not converted twice; Compare with PBR swaps back and forth ({again}, {back}, {forth})");
        yield return 0;

        // ---------- 4. スキン ----------
        var before = graphics.CustomDrawCount;
        var character = toonCharacter(new Vector3(0, 0, -1.5f), out var characterMaterials);
        var toonPaths = characterMaterials.Select(toonPathOf).ToList();
        var toonKept = toonPaths.Where(p => File.Exists(database.FullPath(p))).ToList();   // 前からある物 (見本の toon_demo が使う) は消さない
        for (int i = 0; i < 3; i++) yield return 0;
        var pbrDrawn = graphics.CustomDrawCount;
        var slots = (int)toonCall("MakeToonMaterialsFor", character)!;
        for (int i = 0; i < 5; i++) yield return 0;
        var toonDrawn = graphics.CustomDrawCount;
        check(slots > 0 && toonDrawn >= pbrDrawn + slots && toonPaths.All(p => assets.LoadMaterial(p).ShaderAsset?.IsValid == true),
              $"[toon] a skinned {(toonHasGirl ? "Girl" : "Arm")} with toon materials is drawn ({slots} parts, custom draws {pbrDrawn} -> {toonDrawn}, before {before})");
        // TS3 : Toon Parts で分けた Girl (Face / Skin / Hair / Eye / Cloth のサブメッシュ) は部位ごとのシェーダー / 見本の値
        var partNames = characterMaterials.Select(p => Path.GetFileName(p)[..^".material.json".Length]).ToList();
        if (new[] { "Face", "Skin", "Hair", "Eye", "Cloth" }.All(partNames.Contains))
        {
            Material toonOf(string part) => assets.LoadMaterial(toonPaths[partNames.IndexOf(part)]);
            string shaderOfPart(string part) => Path.GetFileNameWithoutExtension(toonOf(part).Shader ?? "");
            var drawn = World.Get<MeshRenderer>(EditorWorld.WithDescendants(World, character).First(e => World.Has<MeshRenderer>(e))).Materials;
            check(slots == 5 && drawn.Length == 5 && drawn.All(ToonIs) && shaderOfPart("Skin") == "ToonSkin" && shaderOfPart("Cloth") == "ToonCloth" &&
                  shaderOfPart("Face") == "ToonFace" && shaderOfPart("Hair") == "ToonHair" && shaderOfPart("Eye") == "ToonEye" &&   // TS5 : Hair / Eye
                  toonOf("Eye").ShaderValues["ReceiveShadowStrength"] is float eyeShadow && eyeShadow == 0.0f &&
                  toonOf("Hair").ShaderValues["ShadowColor"] is Vector4 hairShadow && hairShadow.Z > hairShadow.X,
                  $"[toon] the Girl's Toon Parts get their own shaders ({string.Join(", ", partNames.Select(p => $"{p} {shaderOfPart(p)}"))})");
        }
        else Console.WriteLine($"[toon] the {(toonHasGirl ? "Girl" : "Arm")} has no Toon Parts ({string.Join(", ", partNames)}) : part shaders not checked");

        // 片付け (このテストで作った _Toon だけ)
        toonCleanup(toonPaths.Except(toonKept).ToArray());
        if (!demoMaterialsBefore)
        {
            Directory.Delete(database.FullPath($"{ToonFolder}/Materials"), true);
            if (File.Exists(database.FullPath($"{ToonFolder}/Materials") + ".meta")) File.Delete(database.FullPath($"{ToonFolder}/Materials") + ".meta");
            database.Refresh();
        }
        yield return 0;
    }

    // ---------------------------------------------------------------------
    // 撮る : 白い Toon の球 / 床 / 柱 (環境光 0、リム 0、トーンマップ無し、太陽 白 1)。色は 白 (光) / ShadowColor (影) / Shadow2Color だけになるはず
    //   mode : steps / steps3 / forward / ssao / deferred / msaa
    // ---------------------------------------------------------------------
    private IEnumerable<int> toonView(string mode)
    {
        if (mode.StartsWith("face-", StringComparison.Ordinal))   // TS6
        {
            foreach (var step in toonFaceView(mode[5..])) yield return step;
            yield break;
        }
        if (mode is "ring" or "ring-tilt" or "eye" or "gloss")   // TS5
        {
            foreach (var step in toonView5(mode)) yield return step;
            yield break;
        }
        if (mode.StartsWith("girl", StringComparison.Ordinal))
        {
            foreach (var step in toonGirlView(mode == "girl-pbr")) yield return step;
            yield break;
        }
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        var three = mode == "steps3";
        var white = toonTestMaterial("ViewWhite", $"{ToonFolder}/ToonBase.hlsl", ("AmbientStrength", 0.0f), ("RimStrength", 0.0f), ("ShadowSoftness", 0.0f),
                                     ("ShadowMapSoftness", 0.0f), ("ShadowColor", new Vector4(0.80f, 0.70f, 0.90f, 1)), ("Shadow2Enabled", three ? 1.0f : 0.0f),
                                     ("Shadow2Threshold", 0.3f), ("Shadow2Color", new Vector4(0.50f, 0.40f, 0.70f, 1)));
        toonPrimitive(PrimitiveShape.Cube, white, new Vector3(0, -0.05f, 0), new Vector3(10, 0.1f, 10), "Toon Ground");
        toonPrimitive(PrimitiveShape.Sphere, white, new Vector3(0.6f, 1.0f, 0), new Vector3(1.8f), "Toon Sphere");
        toonPrimitive(PrimitiveShape.Cube, white, new Vector3(-2.2f, 1.0f, 0.8f), new Vector3(0.4f, 2.0f, 0.4f), "Toon Pillar");
        var (path, aa, ssao) = mode switch
        {
            "ssao"     => (RenderPath.Forward, AntiAliasing.None, true),
            "deferred" => (RenderPath.Deferred, AntiAliasing.None, false),
            "msaa"     => (RenderPath.Forward, AntiAliasing.Msaa4x, false),
            _          => (RenderPath.Forward, AntiAliasing.None, false),
        };
        // 太陽は左上の奥から (光は右 / 下 / 手前へ進む) : 球の右側が影、柱の影は床の右へ
        toonCameraAndSun(path, aa, ssao, Tonemapper.None, 70.0f, 35.0f);
        foreach (var e in World.Entities.Where(e => World.Has<Camera>(e)).ToList()) { ref var c = ref World.Get<Camera>(e); c.ClearFlags = CameraClearFlags.SolidColor; c.BackgroundColor = new Vector3(0, 1, 0); }
        _app.Selected = Entity.Null;
        _app.SetEditorCamera(new Vector3(0, 2.6f, -5.5f), 0.0f, 18.0f);
        Console.WriteLine($"[Test] toon-view ready ({mode})");
        var end = DateTime.Now.AddSeconds(40);
        while (DateTime.Now < end) yield return 0;
        toonCleanup();
    }

    // TS3 : Girl を近くから (歩きを止める)。pbr = モデルのマテリアルのまま、でなければ Make Toon Materials
    private IEnumerable<int> toonGirlView(bool pbr)
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        if (!toonHasGirl) { Console.WriteLine("[toon] skipped : no Girl (Package only)"); yield break; }
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        toonCameraAndSun(RenderPath.Forward, AntiAliasing.Fxaa, true, Tonemapper.Neutral, 30.0f, 40.0f);
        var girl = toonCharacter(Vector3.Zero, out var materials);
        World.Get<Animator>(girl).Playing = false;
        var made = materials.Select(toonPathOf).Where(p => !File.Exists(_app.Database.FullPath(p))).ToArray();
        if (!pbr) toonCall("MakeToonMaterialsFor", girl);
        _app.Selected = Entity.Null;
        _app.SetEditorCamera(new Vector3(0, 1.35f, -1.6f), 0.0f, 3.0f);
        Console.WriteLine($"[Test] toon-view ready (girl {(pbr ? "PBR" : "Toon")} : {string.Join(", ", materials.Select(Path.GetFileName))})");
        var end = DateTime.Now.AddSeconds(40);
        while (DateTime.Now < end) yield return 0;
        toonCleanup(made);
    }

    // ---------------------------------------------------------------------
    // ベンチ : PBR と Toon、1 体 / 10 体 (Girl、無ければ Arm)。GPU の合計の平均を Console に
    // ---------------------------------------------------------------------
    private IEnumerable<int> toonBench()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        var graphics = _app.Engine.Graphics;
        var made = new HashSet<string>();
        foreach (var n in new[] { 1, 10 })
        {
            toonNewScene();
            for (int i = 0; i < 2; i++) yield return 0;
            toonCameraAndSun(RenderPath.Forward, AntiAliasing.Fxaa, true, Tonemapper.ACES, 30.0f, 45.0f);
            var characters = new List<Entity>();
            for (int k = 0; k < n; k++)
            {
                characters.Add(toonCharacter(new Vector3((k % 5 - 2) * 0.9f, 0, (k / 5) * 1.2f), out var materials));
                foreach (var p in materials.Select(toonPathOf)) if (!File.Exists(_app.Database.FullPath(p))) made.Add(p);   // 前から無い _Toon だけ後で消す
            }
            _app.Selected = Entity.Null;
            _app.SetEditorCamera(new Vector3(0, 1.2f, -4.5f), 0.0f, 8.0f);
            foreach (var toon in new[] { false, true })
            {
                if (toon) foreach (var c in characters) toonCall("MakeToonMaterialsFor", c);
                for (int i = 0; i < 30; i++) yield return 0;
                double gpu = 0;
                int frames = 0;
                for (int i = 0; i < 300; i++)
                {
                    yield return 0;
                    if (Profiler.GetFrame(out var pf) && pf.GpuValid) { gpu += pf.GpuTotalMs; frames++; }
                }
                Console.WriteLine($"[Perf] toon-bench {(toonHasGirl ? "Girl" : "Arm")} x{n} {(toon ? "Toon" : "PBR ")} : GPU {gpu / Math.Max(frames, 1):F3} ms ({frames} frames, custom draws {graphics.CustomDrawCount})");
            }
        }
        toonCleanup(made.ToArray());
    }

    private static string toonPathOf(string materialPath) => materialPath[..^".material.json".Length] + "_Toon.material.json";
    private bool ToonIs(Material? m) => m?.Shader is { } s && s.StartsWith($"{ToonFolder}/Toon", StringComparison.Ordinal);

    // ---------------------------------------------------------------------
    // 見本のシーン toon_demo を書く (見本のファイルを作り直す時だけ流す。全体のテストには入れない)
    // ---------------------------------------------------------------------
    private IEnumerable<int> toonWriteDemo()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var database = _app.Database;
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        toonMenu("Toon/Create Toon Demo");
        foreach (var e in World.Entities.ToList())
        {
            if (World.Has<Camera>(e))
            {
                World.Get<Camera>(e).Tonemapper = Tonemapper.Neutral;
                World.Get<Transform>(e) = Transform.LookingAt(new Vector3(0, 3.2f, -9.0f), new Vector3(0, 1.0f, 0));
            }
            if (World.Has<DirectionalLight>(e))
            {
                ref var t = ref World.Get<Transform>(e);
                t.Rotation = Quaternion.CreateFromYawPitchRoll(30.0f * MathF.PI / 180.0f, 45.0f * MathF.PI / 180.0f, 0.0f);
                t.MarkDirty();
                if (ComponentRegistry.Find("GameEngine_console.ToonSunDemo") != null)   // TS6 : 再生中に太陽を回す (L / E)
                    World.GetPool(gameType("ToonSunDemo")).SetBoxed(e, Activator.CreateInstance(gameType("ToonSunDemo"))!);
            }
        }
        if (toonHasGirl)
        {
            var girl = toonCharacter(new Vector3(0, 0, -2.0f), out _);
            World.SetName(girl, "Toon Girl");
            toonCall("MakeToonMaterialsFor", girl);
            if (ComponentRegistry.Find("GameEngine_console.ToonCharacter") != null) toonAddCharacter(girl, "Head", new Vector3(0, 0.08f, 0));   // TS5 : 頭の空間 (再生中)
            // v7.4 : 杖 (Package の weapon.mod.fbx があれば) を右手の骨に付ける (Attachment)。大きさ 0.6 (長さ 1.9 m → 1.14 m)
            //   2026-12-12 : 新しい Girl は杖を握る骨 Weapon.R (指の輪の中、+Y = 杖の上) を持つ。杖の +Y をそのまま骨の +Y に、柄 (モデルの y = -0.38) を骨の元に。
            //   以前は Hand.R に付けていた (杖の +Y → 手の骨の +Z、柄を手の骨の空間の (0, 0.055, -0.012) に)。Weapon.R が無い骨なら以前の付け方
            const string weaponPath = "Assets/Models/fbx/sampleWapon/weapon.mod.fbx";
            if (database.Find(weaponPath) != null)
            {
                const float weaponScale = 0.6f;
                var weapon = World.CreateEntity("weapon");
                World.Add(weapon, new Transform(Vector3.Zero) { Scale = new Vector3(weaponScale) });
                var weaponModel = _app.Engine.Assets.LoadModel(weaponPath);
                World.Add(weapon, new MeshRenderer { Model = weaponModel, Materials = _app.Engine.Assets.CreateModelMaterialAssets(weaponModel) });
                bool socket = World.Entities.Any(e => World.GetName(e) == "Weapon.R");
                World.Add(weapon, socket
                    ? new Attachment(new GameObject(World, girl), "Weapon.R") { PositionOffset = new Vector3(0, 0.38f * weaponScale, 0) }
                    : new Attachment(new GameObject(World, girl), "Hand.R")
                    {
                        PositionOffset = new Vector3(0, 0.055f, -0.012f + 0.38f * weaponScale),
                        RotationOffset = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
                    });
            }
        }
        var scenePath = "Assets/Scenes/toon_demo.scene.json";
        _app.SaveSceneTo(database.FullPath(scenePath));
        database.Refresh();
        Console.WriteLine($"[Test] toon-write-demo : wrote {scenePath} ({World.Entities.Count()} entities, Girl {toonHasGirl})");
        yield return 0;
    }
}
