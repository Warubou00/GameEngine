using System.Numerics;
using GameEngine.Rendering;

namespace GameEngine.Editor;

// ==========================================================================
// v7.3 (TS4) 自分のシェーダーの輪郭線のパス (@outline) の確認 (--editor-test-section customshader-outline)
//   合成のシェーダー (トゥーンには依らない) と、頂点の色の A が 1 / 0.5 / 0 の 3 つの球 (FbxSamples.OutlineSpheres)
//   1. 書き方 : @outline / @outline-width / -offset / -fade が読める。間違い (太さが無い / float でない / 半透明 / on・off 以外) はエラー
//      Outline() を書かなければ黒 (コンパイルできる)。@outline の無いシェーダーには輪郭線の入り口が無い
//   2. 描く数 : 線のある物だけ数える。太さ 0 / @outline off / 線の無いシェーダーは描かない。読み直し (on ↔ off) が効く
//   3. Render Graph : 線がある時だけ「Outline (custom)」のパス (無いシーンは前と同じパスの並び)
//   4. Forward / Forward+SSAO / Deferred / MSAA 4x / Deferred+SSAO で描ける。影を付けても数が同じ (影のパスには入らない)
// 撮る (--editor-test-section customshader-outline-view-<forward|msaa|deferred|ssao>) : 青い球 3 つ + 赤い線 + 緑の背景 (外の PrintWindow で数える)
// ベンチ (--editor-test-section customshader-outline-bench) : Girl (無ければ Arm) 1 / 10 体、線 なし / あり の GPU の時間
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string OutlineTestFolder = "Assets/_OutlineTest";

    private static string outlineShaderText(bool outline = true, bool userColor = true, string header = "") => string.Join("\n",
        header,
        outline ? "// @outline on" : "// @outline off",
        "// @outline-width  OutlineWidth",
        "// @outline-offset OutlineOffset",
        "// @outline-fade   OutlineFade",
        "// @param color Base (0, 0, 1, 1)",
        "// @param float OutlineWidth 4 range(0, 20)",
        "// @param float OutlineOffset 0",
        "// @param float OutlineFade 0",
        "// @param color LineColor (1, 0, 0, 1)",
        "float4 Surface(SurfaceInput IN) { return float4(Base.rgb, 1.0f); }",
        userColor ? "float4 Outline(SurfaceInput IN) { return float4(LineColor.rgb, 1.0f); }" : "");

    // 共通の準備 : シェーダー / マテリアル / 球のモデルを書く
    private (ShaderAsset Shader, Material Material, string ModelPath) outlinePrepare(float width = 4.0f)
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        Directory.CreateDirectory(database.FullPath(OutlineTestFolder));
        var shaderPath = $"{OutlineTestFolder}/Lined.hlsl";
        File.WriteAllText(database.FullPath(shaderPath), outlineShaderText());
        var modelPath = $"{OutlineTestFolder}/OutlineSpheres.mod.fbx";
        File.WriteAllBytes(database.FullPath(modelPath), FbxSamples.OutlineSpheres());
        database.Refresh();
        var shader = assets.LoadShader(shaderPath);
        var material = assets.CreateMaterialAsset(OutlineTestFolder, "Lined");
        material.Shader = shaderPath;
        material.ShaderValues["OutlineWidth"] = width;
        material.Apply();
        material.Save();
        return (shader, material, modelPath);
    }

    private Entity outlineSpheres(string modelPath, Material material, Vector3 position)
    {
        var e = _app.PlaceModel(_app.Database.Find(modelPath)!, position, Entity.Null);
        foreach (var r in EditorWorld.WithDescendants(World, e).Where(x => World.Has<MeshRenderer>(x)).ToList())
        {
            ref var mr = ref World.Get<MeshRenderer>(r);
            mr.Materials = Enumerable.Repeat<Material?>(material, Math.Max(1, mr.Materials.Length)).ToArray();
        }
        return e;
    }

    private void outlineCleanup()
    {
        var database = _app.Database;
        toonNewScene();
        if (Directory.Exists(database.FullPath(OutlineTestFolder))) Directory.Delete(database.FullPath(OutlineTestFolder), true);
        if (File.Exists(database.FullPath(OutlineTestFolder) + ".meta")) File.Delete(database.FullPath(OutlineTestFolder) + ".meta");
        database.Refresh();
    }

    private IEnumerable<int> customShaderOutline()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var graphics = _app.Engine.Graphics;
        var (shader, material, modelPath) = outlinePrepare();

        // ---------- 1. 書き方 ----------
        check(shader.IsValid && shader.Error == null && shader.Outline && shader.OutlineWidthParam == "OutlineWidth" &&
              shader.OutlineOffsetParam == "OutlineOffset" && shader.OutlineFadeParam == "OutlineFade" && shader.GeneratedSource.Contains("PSCustomOutline("),
              $"@outline / @outline-width / -offset / -fade are read ({Inspector.firstErrors(shader.Error ?? "ok").Split('\n')[0]})");
        string write(string name, string text) { var path = $"{OutlineTestFolder}/{name}"; File.WriteAllText(database.FullPath(path), text); return path; }
        var off      = assets.LoadShader(write("Off.hlsl", outlineShaderText(outline: false)));
        var black    = assets.LoadShader(write("Black.hlsl", outlineShaderText(userColor: false)));
        var noWidth  = assets.LoadShader(write("NoWidth.hlsl", "// @outline on\nfloat4 Surface(SurfaceInput IN) { return 1; }"));
        var notFloat = assets.LoadShader(write("NotFloat.hlsl", "// @outline on\n// @outline-width W\n// @param color W (1, 1, 1, 1)\nfloat4 Surface(SurfaceInput IN) { return 1; }"));
        var missing  = assets.LoadShader(write("Missing.hlsl", "// @outline on\n// @outline-width Nothing\nfloat4 Surface(SurfaceInput IN) { return 1; }"));
        var transparent = assets.LoadShader(write("Transparent.hlsl", outlineShaderText(header: "// @queue transparent")));
        var badValue = assets.LoadShader(write("BadValue.hlsl", "// @outline maybe\nfloat4 Surface(SurfaceInput IN) { return 1; }"));
        check(off.IsValid && !off.Outline && !off.GeneratedSource.Contains("PSCustomOutline("), "@outline off : no outline entry point");
        check(black.IsValid && black.Outline && black.GeneratedSource.Contains("return float4(0.0f, 0.0f, 0.0f, 1.0f)"), $"without Outline() the line is black ({Inspector.firstErrors(black.Error ?? "ok").Split('\n')[0]})");
        var errors = new[] { (noWidth, "needs '// @outline-width"), (notFloat, "@outline-width W needs '// @param float W"), (missing, "@outline-width Nothing needs"),
                             (transparent, "@outline needs @queue opaque"), (badValue, "@outline must be on or off") };
        var wrong = errors.Where(x => x.Item1.IsValid || !(x.Item1.Error ?? "").Contains(x.Item2)).Select(x => $"{x.Item1.Path} : {x.Item1.Error}").ToList();
        check(wrong.Count == 0, $"mistakes in @outline are errors (no width / not a float / missing / transparent / not on-off) {string.Join(" | ", wrong)}");
        yield return 0;

        // ---------- 2. 描く数 ----------
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        toonCameraAndSun(RenderPath.Forward, AntiAliasing.Fxaa, false, Tonemapper.ACES, 30.0f, 45.0f);
        outlineSpheres(modelPath, material, Vector3.Zero);
        var primitive = toonPrimitive(PrimitiveShape.Sphere, material, new Vector3(0, 0.5f, 1.5f), Vector3.One, "Lined Sphere");
        var plain = assets.CreateMaterialAsset(OutlineTestFolder, "Plain");
        plain.Shader = off.Path;
        plain.Apply();
        toonPrimitive(PrimitiveShape.Cube, plain, new Vector3(2.5f, 0.5f, 1.5f), Vector3.One, "Plain Cube");
        _app.Selected = Entity.Null;
        _app.SetEditorCamera(new Vector3(0, 1.5f, -6.0f), 0.0f, 10.0f);
        for (int i = 0; i < 4; i++) yield return 0;
        var lined = graphics.CustomOutlineCount;
        var drawn = graphics.CustomDrawCount;
        check(lined == 2 && drawn == 3, $"objects with @outline draw a line pass (lines {lined} / custom draws {drawn} : expected 2 / 3)");

        // 太さ 0 は描かない
        material.ShaderValues["OutlineWidth"] = 0.0f;
        material.Apply();
        for (int i = 0; i < 3; i++) yield return 0;
        var zeroWidth = graphics.CustomOutlineCount;
        material.ShaderValues["OutlineWidth"] = 4.0f;
        material.Apply();
        for (int i = 0; i < 3; i++) yield return 0;
        check(zeroWidth == 0 && graphics.CustomOutlineCount == 2, $"a width of 0 draws no line ({zeroWidth}, back to {graphics.CustomOutlineCount})");

        // ---------- 3. Render Graph ----------
        //   (エディターは窓が閉じていると毎フレーム記録を止めるので、読む前のフレームごとに付け直す。VFX のテストと同じ)
        RenderGraphSnapshot? withLines = null;
        for (int i = 0; i < 30 && withLines == null; i++)
        {
            RenderGraphCapture.Capture = true;
            yield return 0;
            if (i >= 3 && RenderGraphCapture.Read() is { } f && f.Passes.Any(p => p.Name == "Outline (custom)")) withLines = f;
        }
        var outlinePass = withLines == null ? -1 : Array.FindIndex(withLines.Passes, p => p.Name == "Outline (custom)");
        var parentName = outlinePass >= 0 && withLines!.Passes[outlinePass].Parent >= 0 ? withLines.Passes[withLines.Passes[outlinePass].Parent].Name : "-";

        // 読み直し : off にすると線が消え、パスも無い
        File.WriteAllText(database.FullPath(shader.Path), outlineShaderText(outline: false));
        assets.ReloadShader(shader.Path);
        var noPass = false;
        for (int i = 0; i < 30 && !noPass; i++)
        {
            RenderGraphCapture.Capture = true;
            yield return 0;
            noPass = i >= 3 && RenderGraphCapture.Read() is { } f && f.Passes.Length > 5 && !f.Passes.Any(p => p.Name == "Outline (custom)");
        }
        var reloadedOff = graphics.CustomOutlineCount;
        RenderGraphCapture.Capture = false;
        File.WriteAllText(database.FullPath(shader.Path), outlineShaderText());
        assets.ReloadShader(shader.Path);
        for (int i = 0; i < 3; i++) yield return 0;
        var reloadedOn = graphics.CustomOutlineCount;
        check(outlinePass >= 0 && parentName == "Opaque" && noPass,
              $"the Render Graph shows an \"Outline (custom)\" pass inside Opaque only while lines are drawn (pass {outlinePass}, parent {parentName}, none without lines {noPass})");
        check(reloadedOff == 0 && reloadedOn == 2 && shader.Outline, $"reloading the shader turns the line pass off / on ({reloadedOff} / {reloadedOn})");

        // ---------- 4. 描き方 (影は付けたまま) ----------
        var counts = new List<string>();
        var allDrawn = true;
        foreach (var (label, path, aa, ssao) in new[] { ("Forward+SSAO", RenderPath.Forward, AntiAliasing.Fxaa, true), ("Deferred", RenderPath.Deferred, AntiAliasing.Fxaa, false),
                                                       ("MSAA 4x", RenderPath.Forward, AntiAliasing.Msaa4x, false), ("Deferred+SSAO", RenderPath.Deferred, AntiAliasing.None, true),
                                                       ("Forward", RenderPath.Forward, AntiAliasing.None, false) })
        {
            toonCameraAndSun(path, aa, ssao, Tonemapper.ACES, 30.0f, 45.0f);
            for (int i = 0; i < 4; i++) yield return 0;
            counts.Add($"{label} {graphics.CustomOutlineCount}");
            allDrawn &= graphics.CustomOutlineCount == 2;
        }
        check(allDrawn, $"lines are drawn once per object with every render path, shadows on (not in the shadow pass) ({string.Join(", ", counts)})");

        // 画面の外の物は線も描かない
        World.Get<Transform>(primitive).Position = new Vector3(0, 0.5f, -200.0f);
        World.Get<Transform>(primitive).MarkDirty();
        for (int i = 0; i < 4; i++) yield return 0;
        check(graphics.CustomOutlineCount == 1, $"objects outside the view draw no line either ({graphics.CustomOutlineCount})");

        outlineCleanup();
        for (int i = 0; i < 2; i++) yield return 0;
    }

    // 撮る : 青い球 3 つ (A 1 / 0.5 / 0、左から) を真横から。線の太さ 6 px、赤。背景は緑、トーンマップ無し。40 秒待つ
    private IEnumerable<int> customShaderOutlineView(string mode)
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        var (_, material, modelPath) = outlinePrepare(6.0f);
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        var (path, aa, ssao) = mode switch
        {
            "ssao"     => (RenderPath.Forward, AntiAliasing.None, true),
            "deferred" => (RenderPath.Deferred, AntiAliasing.None, false),
            "msaa"     => (RenderPath.Forward, AntiAliasing.Msaa4x, false),
            _          => (RenderPath.Forward, AntiAliasing.None, false),
        };
        toonCameraAndSun(path, aa, ssao, Tonemapper.None, 30.0f, 45.0f);
        foreach (var e in World.Entities.Where(e => World.Has<Camera>(e)).ToList()) { ref var c = ref World.Get<Camera>(e); c.ClearFlags = CameraClearFlags.SolidColor; c.BackgroundColor = new Vector3(0, 1, 0); }
        outlineSpheres(modelPath, material, Vector3.Zero);
        _app.Selected = Entity.Null;
        _app.SetEditorCamera(new Vector3(0, 0.5f, -5.0f), 0.0f, 0.0f);
        Console.WriteLine($"[Test] customshader-outline-view ready ({mode})");
        var end = DateTime.Now.AddSeconds(40);
        while (DateTime.Now < end) yield return 0;
        outlineCleanup();
    }

    // ベンチ : Girl (無ければ Arm) 1 / 10 体の全部の部位を線のシェーダーに。太さ 0 (線なし) と 3 px。GPU の合計の平均
    private IEnumerable<int> customShaderOutlineBench()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        var graphics = _app.Engine.Graphics;
        var (_, material, _) = outlinePrepare(0.0f);
        foreach (var n in new[] { 1, 10 })
        {
            toonNewScene();
            for (int i = 0; i < 2; i++) yield return 0;
            toonCameraAndSun(RenderPath.Forward, AntiAliasing.Fxaa, true, Tonemapper.ACES, 30.0f, 45.0f);
            for (int k = 0; k < n; k++)
            {
                var c = toonCharacter(new Vector3((k % 5 - 2) * 0.9f, 0, (k / 5) * 1.2f), out _);
                foreach (var r in EditorWorld.WithDescendants(World, c).Where(x => World.Has<MeshRenderer>(x)).ToList())
                {
                    ref var mr = ref World.Get<MeshRenderer>(r);
                    mr.Materials = Enumerable.Repeat<Material?>(material, Math.Max(1, mr.Materials.Length)).ToArray();
                }
            }
            _app.Selected = Entity.Null;
            _app.SetEditorCamera(new Vector3(0, 1.2f, -4.5f), 0.0f, 8.0f);
            foreach (var width in new[] { 0.0f, 3.0f })
            {
                material.ShaderValues["OutlineWidth"] = width;
                material.Apply();
                for (int i = 0; i < 30; i++) yield return 0;
                double gpu = 0;
                int frames = 0;
                for (int i = 0; i < 300; i++)
                {
                    yield return 0;
                    if (Profiler.GetFrame(out var pf) && pf.GpuValid) { gpu += pf.GpuTotalMs; frames++; }
                }
                Console.WriteLine($"[Perf] outline-bench {(toonHasGirl ? "Girl" : "Arm")} x{n} {(width > 0 ? "lines   " : "no lines")} : GPU {gpu / Math.Max(frames, 1):F3} ms ({frames} frames, custom draws {graphics.CustomDrawCount}, lines {graphics.CustomOutlineCount})");
            }
        }
        // toonCharacter が作った Girl の部位のマテリアルは前からある物 (CreateModelMaterialAssets) なので消さない
        outlineCleanup();
    }
}
