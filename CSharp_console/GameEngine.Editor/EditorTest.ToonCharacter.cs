using System.Numerics;
using GameEngine.Rendering;

namespace GameEngine.Editor;

// ==========================================================================
// 見本 : トゥーン TS5 の確認 (--editor-test-section toon の続き。見本のプロジェクトで。エンジンの機能ではない)
//   1. ToonHair / ToonEye がコンパイルできる / Toon の全部のシェーダーが輪郭線 (@outline、太さ = OutlineWidth) を持つ
//   2. Create Toon Demo の物に線が出る (床は OutlineWidth 0 で出ない)
//   3. ToonCharacter (見本のスクリプト) : 再生すると Toon のマテリアルを写しに替える。同じマテリアルの 2 体が別の頭の向きを持ち、
//      片方の頭を回しても他方の値が変わらない / 元の値の変更が写しに流れる / キャラ単位の値 / 外すと元に戻り写しが残らない (Material.LiveCount)
//      Package では Girl の頭の骨 (置いた姿勢で直した向き) : 上 ≈ +Y、顔 ≈ -Z
// 撮る (外の PrintWindow で撮って画素を数える) : toon-view-ring / toon-view-ring-tilt / toon-view-eye / toon-view-gloss
// ==========================================================================
internal sealed partial class EditorTest
{
    private Entity toonHead(string name, Vector3 position, Material material)
    {
        var root = _app.CreateEntity(Entity.Null);
        World.SetName(root, name);
        ref var t = ref World.Get<Transform>(root);
        t.Position = position; t.MarkDirty();
        var head = toonPrimitive(PrimitiveShape.Sphere, material, position, new Vector3(0.6f), "Head");
        Hierarchy.SetParent(World, head, root, true);
        return root;
    }

    private void toonAddCharacter(Entity root, string headBone, Vector3 centerOffset)
    {
        var type = gameType("ToonCharacter");
        World.GetPool(type).SetBoxed(root, Activator.CreateInstance(type)!);
        setField(root, "ToonCharacter", "HeadBone", headBone);
        setField(root, "ToonCharacter", "HeadCenterOffset", centerOffset);
    }

    private object toonCharacterValue(Entity root, string field)
    {
        var type = gameType("ToonCharacter");
        return type.GetField(field)!.GetValue(World.GetPool(type).GetBoxed(root.Id))!;
    }

    private static Vector4 toonV4(Material m, string name) => m.ShaderValues.TryGetValue(name, out var v) && v is Vector4 v4 ? v4 : new Vector4(float.NaN);
    private static float toonF(Material m, string name) => m.ShaderValues.TryGetValue(name, out var v) && v is float f ? f : float.NaN;

    private IEnumerable<int> toonCharacterChecks()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var graphics = _app.Engine.Graphics;
        _app.CloseToolWindowsForTest();
        if (database.Find($"{ToonFolder}/ToonHair.hlsl") == null || ComponentRegistry.Find("GameEngine_console.ToonCharacter") == null)
        {
            Console.WriteLine("[toon5] skipped : this project has no ToonHair / ToonCharacter (the sample project only)");
            yield break;
        }

        // ---------- 1. シェーダー ----------
        var names = new[] { "ToonBase", "ToonSkin", "ToonCloth", "ToonHair", "ToonEye" };
        var shaders = names.Select(n => assets.LoadShader($"{ToonFolder}/{n}.hlsl")).ToList();
        check(shaders.All(s => s.IsValid && s.Error == null && s.Outline && s.OutlineWidthParam == "OutlineWidth" &&
                               s.Parameters.Any(p => p.Name == "HeadPosition" && p.Group == "Character")),
              $"[toon5] the 5 toon shaders compile with the outline and the head values ({string.Join(" | ", shaders.Select((s, i) => $"{names[i]} {s.Error?.Split('\n')[0] ?? (s.Outline ? "outline" : "no outline")}"))})");
        check(shaders[3].Parameters.Any(p => p.Name == "RingHeight" && p.Group == "Hair Ring") && shaders[4].Parameters.Any(p => p.Name == "EyeHighlightSize" && p.Group == "Eye") &&
              shaders[2].Parameters.Any(p => p.Name == "GlossMask" && p.Group == "Gloss" && p.Condition == "UseGlossMask"),
              "[toon5] ToonHair has Hair Ring, ToonEye has Eye, ToonCloth has Gloss (shown when Use Gloss Mask is on)");
        yield return 0;

        // ---------- 2. 見本の物の線 ----------
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        var demoMaterialsBefore = Directory.Exists(database.FullPath($"{ToonFolder}/Materials"));
        toonMenu("Toon/Create Toon Demo");
        _app.SetEditorCamera(new Vector3(0, 4.0f, -13.0f), 0.0f, 15.0f);
        toonCameraAndSun(RenderPath.Forward, AntiAliasing.Fxaa, false, Tonemapper.ACES, 30.0f, 45.0f);
        for (int i = 0; i < 5; i++) yield return 0;
        check(graphics.CustomDrawCount == 5 && graphics.CustomOutlineCount == 4,
              $"[toon5] Create Toon Demo : the 3 toon spheres and the pillar get lines, not the ground (draws {graphics.CustomDrawCount}, lines {graphics.CustomOutlineCount})");

        // ---------- 3. ToonCharacter ----------
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        var hair = toonTestMaterial("CharacterHair", $"{ToonFolder}/ToonHair.hlsl", ("RingStrength", 0.5f), ("OutlineWidth", 2.0f));
        var plain = toonTestMaterial("CharacterPlain", null!);
        var a = toonHead("Toon A", new Vector3(-1, 1, 0), hair);
        var b = toonHead("Toon B", new Vector3(1, 1, 0), hair);
        var body = toonPrimitive(PrimitiveShape.Cube, plain, new Vector3(-1, 0.3f, 0), new Vector3(0.4f), "Body");
        Hierarchy.SetParent(World, body, a, true);
        toonAddCharacter(a, "Head", Vector3.Zero);
        toonAddCharacter(b, "Head", Vector3.Zero);
        _app.SetEditorCamera(new Vector3(0, 1.2f, -5.0f), 0.0f, 5.0f);
        for (int i = 0; i < 3; i++) yield return 0;
        Entity headOf(Entity root) => Hierarchy.GetChildren(World, root).First(e => World.GetName(e) == "Head");
        Material? drawn(Entity e) => World.Get<MeshRenderer>(e).Materials[0];
        var baseLive = Material.LiveCount;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 4; i++) yield return 0;
        a = find("Toon A"); b = find("Toon B");
        var instA = drawn(headOf(a));
        var instB = drawn(headOf(b));
        var bodyMaterial = drawn(Hierarchy.GetChildren(World, a).First(e => World.GetName(e) == "Body"));
        check(instA is { IsInstance: true } && instB is { IsInstance: true } && instA != instB && instA.InstanceOf == hair && instB.InstanceOf == hair &&
              bodyMaterial == plain && Material.LiveCount == baseLive + 2 && (int)toonCharacterValue(a, "Materials") == 1,
              $"[toon5] playing : each character gets its own copy of the shared toon material, not of other materials (live {baseLive} -> {Material.LiveCount})");
        var aPos = toonV4(instA!, "HeadPosition");
        var bUp = toonV4(instB!, "HeadUp");
        var bPos = toonV4(instB!, "HeadPosition");
        check(aPos.W == 1 && Vector3.Distance(new Vector3(aPos.X, aPos.Y, aPos.Z), new Vector3(-1, 1, 0)) < 1e-3f && Vector3.Distance(new Vector3(bUp.X, bUp.Y, bUp.Z), Vector3.UnitY) < 1e-3f &&
              toonF(instA!, "OutlineWidth") == 2.0f,
              $"[toon5] the copies get the head center and axes ({aPos}, up {bUp})");
        // A の頭を Z の周りに 90 度 (頭の上が -X へ)
        ref var ta = ref World.Get<Transform>(headOf(a));
        ta.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        ta.MarkDirty();
        for (int i = 0; i < 3; i++) yield return 0;
        var aUp = toonV4(instA!, "HeadUp");
        check(Vector3.Distance(new Vector3(aUp.X, aUp.Y, aUp.Z), Vector3.Transform(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2))) < 1e-3f &&
              toonV4(instB!, "HeadUp") == bUp && toonV4(instB!, "HeadPosition") == bPos,
              $"[toon5] turning A's head turns only A's head values (A up {aUp}, B up {toonV4(instB!, "HeadUp")})");
        // 元の値の変更 / キャラ単位の値
        hair.ShaderValues["RingStrength"] = 1.25f;
        hair.Apply();
        setField(a, "ToonCharacter", "OutlineWidthScale", 2.0f);
        setField(b, "ToonCharacter", "ShadowColorTint", new Vector3(0.5f, 1, 1));
        for (int i = 0; i < 3; i++) yield return 0;
        var shadowDefault = assets.LoadShader($"{ToonFolder}/ToonHair.hlsl").Parameters.First(p => p.Name == "ShadowColor").DefaultValue;
        check(toonF(instA!, "RingStrength") == 1.25f && toonF(instB!, "RingStrength") == 1.25f && toonF(instA!, "OutlineWidth") == 4.0f && toonF(instB!, "OutlineWidth") == 2.0f &&
              MathF.Abs(toonV4(instB!, "ShadowColor").X - shadowDefault.X * 0.5f) < 1e-5f && toonV4(instA!, "ShadowColor").X == shadowDefault.X && toonV4(instA!, "HeadPosition").W == 1,
              $"[toon5] the source's change flows into both copies; per-character values (A outline {toonF(instA!, "OutlineWidth")}, B shadow {toonV4(instB!, "ShadowColor").X:F3})");
        // 外す
        World.GetPool(gameType("ToonCharacter")).Remove(a.Id);
        for (int i = 0; i < 3; i++) yield return 0;
        check(drawn(headOf(a)) == hair && drawn(headOf(b)) == instB && Material.LiveCount == baseLive + 1,
              $"[toon5] removing ToonCharacter puts the file material back and disposes the copy (live {Material.LiveCount}, base {baseLive})");
        _app.TogglePlay();
        yield return 0;
        // 再生をもう一度 : 前の再生の写し (B) は System を作り直す時に捨てる。外した物は付いていない (止めるとシーンは再生前に戻る)
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        var again = Material.LiveCount;
        _app.TogglePlay();
        yield return 0;
        foreach (var root in new[] { find("Toon A"), find("Toon B") }) World.GetPool(gameType("ToonCharacter")).Remove(root.Id);
        _app.TogglePlay();
        for (int i = 0; i < 2; i++) yield return 0;
        var cleared = Material.LiveCount;
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;
        check(again == baseLive + 2 && cleared == baseLive,
              $"[toon5] copies left by Stop are released at the next Play (2nd play {again}, without characters {cleared}, base {baseLive})");

        // ---------- 4. Girl (Package) : 頭の骨 ----------
        if (toonHasGirl)
        {
            toonNewScene();
            for (int i = 0; i < 2; i++) yield return 0;
            var girl = toonCharacter(Vector3.Zero, out var girlMaterials);
            var made = girlMaterials.Select(toonPathOf).Where(p => !File.Exists(database.FullPath(p))).ToArray();
            toonCall("MakeToonMaterialsFor", girl);
            toonAddCharacter(girl, "Head", new Vector3(0, 0.08f, 0));
            World.Get<Animator>(girl).Playing = false;
            Time.CaptureDeltaTime = 1.0f / 60;
            _app.TogglePlay();
            for (int i = 0; i < 4; i++) yield return 0;
            girl = World.Entities.First(e => World.Has<Animator>(e) && has(e, "ToonCharacter"));
            var copies = (int)toonCharacterValue(girl, "Materials");
            var up = (Vector3)toonCharacterValue(girl, "HeadUp");
            var center = (Vector3)toonCharacterValue(girl, "HeadPosition");
            var forwardOf = EditorWorld.WithDescendants(World, girl).Where(e => World.Has<MeshRenderer>(e)).SelectMany(e => World.Get<MeshRenderer>(e).Materials)
                                       .FirstOrDefault(m => m is { IsInstance: true });
            var forward = forwardOf != null ? toonV4(forwardOf, "HeadForward") : default;
            _app.TogglePlay();
            Time.CaptureDeltaTime = 0;
            yield return 0;
            check(copies == 5 && up.Y > 0.9f && forward.Z < -0.8f && center.Y > 1.0f && center.Y < 2.0f,
                  $"[toon5] the Girl : 5 copies, the head bone (bind pose corrected) up {up:F2}, face {forward:F2}, center {center:F2}");
            toonCleanup(made);
        }
        else toonCleanup();
        if (!demoMaterialsBefore && Directory.Exists(database.FullPath($"{ToonFolder}/Materials")))
        {
            Directory.Delete(database.FullPath($"{ToonFolder}/Materials"), true);
            if (File.Exists(database.FullPath($"{ToonFolder}/Materials") + ".meta")) File.Delete(database.FullPath($"{ToonFolder}/Materials") + ".meta");
            database.Refresh();
        }
        yield return 0;
    }

    // ---------------------------------------------------------------------
    // 撮る : ring / ring-tilt (緑の背景、灰色の球に赤い天使の輪。仰角 35 ± 5 度、頭の中心 = 球の中心 (ToonCharacter なしの近似))
    //        eye (左 : ToonEye の床 / 右 : ToonBase の床、壁の影が両方に掛かる) / gloss (左 : マスク 白 / 右 : マスク 黒 の ToonCloth の球、光沢は赤)
    // ---------------------------------------------------------------------
    private IEnumerable<int> toonView5(string mode)
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        var flat = new (string, object)[] { ("AmbientStrength", 0.0f), ("RimStrength", 0.0f), ("OutlineWidth", 0.0f), ("ShadowSoftness", 0.0f), ("ShadowMapSoftness", 0.0f) };
        var extra = new List<string>();
        switch (mode)
        {
        case "ring":
        case "ring-tilt":
        {
            var m = toonTestMaterial("ViewRing", $"{ToonFolder}/ToonHair.hlsl", flat.Concat(new (string, object)[] {
                ("BaseColor", new Vector4(0.3f, 0.3f, 0.3f, 1)), ("ShadowColor", new Vector4(1, 1, 1, 1)), ("RingColor", new Vector4(1, 0, 0, 1)), ("RingStrength", 1.0f),
                ("RingNoise", 0.0f), ("RingHeight", 35.0f), ("RingWidth", 5.0f), ("RingSoftness", 0.0f), ("RingViewShift", 0.0f), ("HeadFallbackCenter", Vector4.Zero) }).ToArray());
            var s = toonPrimitive(PrimitiveShape.Sphere, m, new Vector3(0, 1.5f, 0), new Vector3(2.0f), "Ring Head");
            if (mode == "ring-tilt") { ref var t = ref World.Get<Transform>(s); t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 30.0f * MathF.PI / 180.0f); t.MarkDirty(); }
            toonCameraAndSun(RenderPath.Forward, AntiAliasing.None, false, Tonemapper.None, 0.0f, 5.0f);
            _app.SetEditorCamera(new Vector3(0, 1.5f, -8.0f), 0.0f, 0.0f);
            break;
        }
        case "eye":
        {
            var eye = toonTestMaterial("ViewEye", $"{ToonFolder}/ToonEye.hlsl", flat.Concat(new (string, object)[] { ("EyeEmission", 0.0f), ("EyeHighlightSize", 0.0f), ("EyeHighlight2Size", 0.0f),
                ("ShadowColor", new Vector4(0.5f, 0.5f, 0.5f, 1)) }).ToArray());
            var white = toonTestMaterial("ViewBase", $"{ToonFolder}/ToonBase.hlsl", flat.Concat(new (string, object)[] { ("ShadowColor", new Vector4(0.5f, 0.5f, 0.5f, 1)) }).ToArray());
            toonPrimitive(PrimitiveShape.Cube, eye, new Vector3(-1.1f, 0, 0), new Vector3(2.0f, 0.1f, 4.0f), "Eye Floor");
            toonPrimitive(PrimitiveShape.Cube, white, new Vector3(1.1f, 0, 0), new Vector3(2.0f, 0.1f, 4.0f), "Base Floor");
            toonPrimitive(PrimitiveShape.Cube, white, new Vector3(0, 1.0f, 2.6f), new Vector3(6.0f, 2.0f, 0.2f), "Wall");
            // 太陽は奥の上から手前へ (壁の影が床の奥半分に掛かる)
            toonCameraAndSun(RenderPath.Forward, AntiAliasing.None, false, Tonemapper.None, 180.0f, 40.0f);
            _app.SetEditorCamera(new Vector3(0, 6.0f, -2.5f), 0.0f, 70.0f);
            break;
        }
        case "gloss":
        {
            var black = $"{ToonTestFolder}/BlackMask.png";
            Directory.CreateDirectory(_app.Database.FullPath(ToonTestFolder));
            using (var bitmap = new System.Drawing.Bitmap(16, 16))
            {
                using (var g = System.Drawing.Graphics.FromImage(bitmap)) g.Clear(System.Drawing.Color.Black);
                bitmap.Save(_app.Database.FullPath(black), System.Drawing.Imaging.ImageFormat.Png);
            }
            _app.Database.Refresh();
            (string, object)[] gloss(string mask) => flat.Concat(new (string, object)[] { ("BaseColor", new Vector4(0.3f, 0.3f, 0.3f, 1)), ("ShadowColor", new Vector4(1, 1, 1, 1)),
                ("UseGlossMask", 1.0f), ("GlossMask", mask), ("GlossColor", new Vector4(1, 0, 0, 1)), ("GlossSize", 0.4f), ("GlossSoftness", 0.0f), ("MatCapStrength", 0.0f) }).ToArray();
            toonPrimitive(PrimitiveShape.Sphere, toonTestMaterial("ViewGlossWhite", $"{ToonFolder}/ToonCloth.hlsl", gloss("white")), new Vector3(-1.2f, 1.5f, 0), new Vector3(2.0f), "Gloss White");
            toonPrimitive(PrimitiveShape.Sphere, toonTestMaterial("ViewGlossBlack", $"{ToonFolder}/ToonCloth.hlsl", gloss(black)), new Vector3(1.2f, 1.5f, 0), new Vector3(2.0f), "Gloss Black");
            toonCameraAndSun(RenderPath.Forward, AntiAliasing.None, false, Tonemapper.None, 20.0f, 25.0f);
            _app.SetEditorCamera(new Vector3(0, 1.5f, -8.0f), 0.0f, 0.0f);
            break;
        }
        }
        foreach (var e in World.Entities.Where(e => World.Has<Camera>(e)).ToList()) { ref var c = ref World.Get<Camera>(e); c.ClearFlags = CameraClearFlags.SolidColor; c.BackgroundColor = new Vector3(0, 1, 0); }
        _app.Selected = Entity.Null;
        Console.WriteLine($"[Test] toon-view ready ({mode})");
        var end = DateTime.Now.AddSeconds(40);
        while (DateTime.Now < end) yield return 0;
        toonCleanup();
    }
}
