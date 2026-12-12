using System.Diagnostics;
using System.Numerics;
using GameEngine.Rendering;

namespace GameEngine.Editor;

// ==========================================================================
// 見本 : トゥーン TS6 の確認 (--editor-test-section toon の続き。見本のプロジェクトで。エンジンの機能ではない)
//   1. ToonFace がコンパイルできる / Face / Blush のまとまり / Make Toon Materials が Face に ToonFace と、隣の FaceShadowMap (.png / .json) の値を入れる
//   2. Build Game : toon_demo を書き出したゲームで、見本の .hlsl と @include が読め (シェーダーのエラーが無い)、太陽の見本 / ToonCharacter が動き、
//      エディターの再生と同じ値になる
// 撮る (外の PrintWindow で撮って画素を数える) :
//   toon-view-face-sdf-<角度> : 式で作った球の顔の影の地図 (Blender の Bake Face Shadow と同じ決まり) の球。光 (マゼンタ) / 影 (青) の面積と左右
//   toon-view-face-girl-<sphere|normal|sdf> : Girl の顔をマゼンタ / 青にして、影の島の数を数える (Package)
//   toon-view-face-girl-look : Girl の顔を近くから (Sdf、テクスチャのまま。ユーザーに見てもらう絵)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> toonFaceChecks()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        _app.CloseToolWindowsForTest();
        if (database.Find($"{ToonFolder}/ToonFace.hlsl") == null || ComponentRegistry.Find("GameEngine_console.ToonSunDemo") == null)
        {
            Console.WriteLine("[toon6] skipped : this project has no ToonFace / ToonSunDemo (the sample project only)");
            yield break;
        }

        // ---------- 1. ToonFace / 顔の影の地図 ----------
        var face = assets.LoadShader($"{ToonFolder}/ToonFace.hlsl");
        check(face.IsValid && face.Error == null && face.Outline && face.Parameters.Any(p => p.Name == "FaceShadowMap" && p.Group == "Face" && p.Condition == "UseFaceShadowMap") &&
              face.Parameters.Any(p => p.Name == "BlushStrength" && p.Group == "Blush"),
              $"[toon6] ToonFace compiles with the Face / Blush groups ({face.Error?.Split('\n')[0] ?? "ok"})");
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        Directory.CreateDirectory(database.FullPath(ToonTestFolder));
        var texture = $"{ToonTestFolder}/Test_BaseColor.png";
        foreach (var png in new[] { texture, $"{ToonTestFolder}/FaceShadowMap.png" })
            using (var bitmap = new System.Drawing.Bitmap(8, 8)) bitmap.Save(database.FullPath(png), System.Drawing.Imaging.ImageFormat.Png);
        File.WriteAllText(database.FullPath($"{ToonTestFolder}/FaceShadowMap.json"),
            "{ \"format\": \"TsumugiFaceShadowMap\", \"version\": 1, \"center\": [0.001, 0.05], \"size\": 0.3, \"headCenterUp\": 0.08, " +
            "\"headRadius\": [0.08, 0.1, 0.09], \"headCenter\": [0, 1.61, -0.03], \"resolution\": 512, \"pixels\": 1 }");
        database.Refresh();
        var parts = new[] { "Face", "Hair" }.Select(n => toonTestMaterial(n, null!)).ToList();
        foreach (var m in parts) { m.Texture = texture; m.Apply(); m.Save(); }
        var holder = toonPrimitive(PrimitiveShape.Cube, parts[0], new Vector3(0, 1, -3), Vector3.One, "Toon Face Holder");
        World.Get<MeshRenderer>(holder).Materials = parts.Cast<Material?>().ToArray();
        toonCall("MakeToonMaterialsFor", holder);
        var toon = World.Get<MeshRenderer>(holder).Materials;
        var f = toon[0]!;
        check(Path.GetFileName(f.Shader) == "ToonFace.hlsl" && f.ShaderValues["UseFaceShadowMap"] is float on && on == 1 && f.ShaderValues["FaceShadowMap"] as string == $"{ToonTestFolder}/FaceShadowMap.png" &&
              f.ShaderValues["FaceMapCenter"] is Vector4 c && MathF.Abs(c.Y - 0.05f) < 1e-6f && f.ShaderValues["FaceMapSize"] is float size && MathF.Abs(size - 0.3f) < 1e-6f &&
              f.ShaderValues["HeadRadius"] is Vector4 r && MathF.Abs(r.Z - 0.09f) < 1e-6f &&
              toon[1]!.ShaderValues["HeadFallbackCenter"] is Vector4 hc && MathF.Abs(hc.Y - 1.61f) < 1e-6f && !toon[1]!.ShaderValues.ContainsKey("UseFaceShadowMap"),
              "[toon6] Make Toon Materials : Face -> ToonFace with the FaceShadowMap next to the texture (map / center / size / head radius); every part gets the head center");
        toonCleanup();
        yield return 0;

        // ---------- 2. Build Game (toon_demo) ----------
        const string scene = "Assets/Scenes/toon_demo.scene.json";
        if (database.Find(scene) == null) { Console.WriteLine("[toon6] no toon_demo : the build is not checked"); yield break; }
        var builder = _app.BuildWindow.Builder;
        var buildFolder = Path.Combine(Path.GetTempPath(), "ge_editor_test_build_toon");
        if (Directory.Exists(buildFolder)) Directory.Delete(buildFolder, true);
        var settings = new BuildSettings
        {
            ProductName = "Toon Demo Test", Width = 640, Height = 360, VSync = false, OutputFolder = buildFolder,
            IncludeDotnet = false, PackAssets = false, Scenes = { scene },
        };
        var dependencies = builder.CollectAssets(settings);
        var task = Task.Run(() => builder.Build(settings, dependencies));
        while (!task.IsCompleted) yield return 0;
        var build = task.Result;
        string data(string path) => Path.Combine(buildFolder, "Data", path.Replace('/', Path.DirectorySeparatorChar));
        var shaders = new[] { "ToonCommon", "ToonBase", "ToonSkin", "ToonCloth" }.Select(n => $"{ToonFolder}/{n}.hlsl").ToList();
        if (toonHasGirl)   // Package : Girl の顔 / 髪 / 目と顔の影の地図
            shaders.AddRange(new[] { $"{ToonFolder}/ToonFace.hlsl", $"{ToonFolder}/ToonHair.hlsl", $"{ToonFolder}/ToonEye.hlsl", $"{ToonGirlFolder}/Girl_Textures/FaceShadowMap.png" });
        check(build.Ok && shaders.All(p => File.Exists(data(p))),
              $"[toon6] build toon_demo : the toon shaders and the @include ToonCommon are in Data ({(build.Ok ? $"{build.TotalMs / 1000:F1} s, {string.Join(", ", shaders.Select(p => $"{Path.GetFileName(p)} {File.Exists(data(p))}"))}" : build.Error)})");
        if (!build.Ok) yield break;
        const int frames = 90;
        var dt = Time.FixedDeltaTime;
        var dumpFile = Path.Combine(buildFolder, "dump.txt");
        string run()
        {
            var startInfo = new ProcessStartInfo(build.ExePath) { UseShellExecute = false };
            foreach (var argument in new[] { "--scene", scene, "--capture-dt", dt.ToString("R", System.Globalization.CultureInfo.InvariantCulture), "--frames", frames.ToString(), "--dump", dumpFile })
                startInfo.ArgumentList.Add(argument);
            using var player = Process.Start(startInfo)!;
            if (!player.WaitForExit(90000)) player.Kill();
            var log = Path.Combine(buildFolder, "Player.log");
            return File.Exists(log) ? File.ReadAllText(log) : "";
        }
        var playerTask = Task.Run(run);
        while (!playerTask.IsCompleted) yield return 0;
        var playerLog = playerTask.Result;
        var playerDump = File.Exists(dumpFile) ? File.ReadAllText(dumpFile) : "";
        var logOk = playerLog.Contains("[ToonSunDemo] ready") && !playerLog.Contains("compile failed") && !playerLog.Contains("[Error]") && !playerLog.Contains("Texture not loaded");
        check(playerDump.Length > 0 && logOk, "[toon6] the built game runs toon_demo (the sun demo is ready, no shader / texture errors)");
        if (!logOk) Console.WriteLine(playerLog);
        if (playerDump.Length > 0)
        {
            _app.OpenScene(database.FullPath(scene));
            yield return 0;
            Time.CaptureDeltaTime = dt;
            _app.TogglePlay();
            for (int i = 0; i < frames; i++) yield return 0;
            var editorDump = SceneState.Dump(World);
            _app.TogglePlay();
            Time.CaptureDeltaTime = 0;
            var differences = new List<string>();
            var (count, maxError) = SceneState.Compare(editorDump, playerDump, 1e-3f, differences);
            foreach (var d in differences.Take(20)) Console.WriteLine($"[Test]   {d}");
            check(count == 0, $"[toon6] the built game plays toon_demo the same as the editor ({World.EntityCount} entities, max error {maxError:G3})");
            toonNewScene();
        }
        Directory.Delete(buildFolder, true);
        yield return 0;
    }

    // 式で作る顔の影の地図 (半径 1 の球、中心 0、大きさ 2.2 m。Bake Face Shadow と同じ決まり : θ* = atan2(前, -右) / 180、0 行目 = 上、右 = +x)
    private string toonAnalyticFaceMap()
    {
        const int n = 256;
        var path = $"{ToonTestFolder}/AnalyticFace.png";
        Directory.CreateDirectory(_app.Database.FullPath(ToonTestFolder));
        // System.Drawing の PNG は gAMA が付き、読み込みが sRGB として線形に直すので、Blender のアドオンと同じく自分で書く (色空間の印なし)
        var rows = new byte[n * (n + 1)];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                var hx = ((x + 0.5f) / n - 0.5f) * 2.2f;
                var hy = (0.5f - (y + 0.5f) / n) * 2.2f;
                var nz = MathF.Sqrt(MathF.Max(0, 1 - hx * hx - hy * hy));
                var nx = Math.Clamp(hx, -1, 1);
                rows[y * (n + 1) + 1 + x] = (byte)MathF.Round(MathF.Atan2(nz, -nx) / MathF.PI * 255);
            }
        File.WriteAllBytes(_app.Database.FullPath(path), toonGrayPng(n, n, rows));
        _app.Database.Refresh();
        return path;
    }

    // 8 bit の白黒の PNG (rows : 行ごとに 0 (フィルター無し) + 画素)
    private static byte[] toonGrayPng(int width, int height, byte[] rows)
    {
        static void chunk(BinaryWriter w, string kind, byte[] body)
        {
            var k = System.Text.Encoding.ASCII.GetBytes(kind);
            w.Write(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(body.Length));
            w.Write(k);
            w.Write(body);
            uint crc = 0xFFFFFFFF;
            foreach (var b in k.Concat(body)) { crc ^= b; for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1)); }
            crc = ~crc;
            w.Write(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(crc));
        }
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, true))
        {
            w.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            var ihdr = new byte[13];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0), width);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
            ihdr[8] = 8;   // 8 bit、白黒 (色の型 0)
            chunk(w, "IHDR", ihdr);
            using var z = new MemoryStream();
            using (var zs = new System.IO.Compression.ZLibStream(z, System.IO.Compression.CompressionLevel.Optimal, true)) zs.Write(rows);
            chunk(w, "IDAT", z.ToArray());
            chunk(w, "IEND", Array.Empty<byte>());
        }
        return ms.ToArray();
    }

    private static (string, object)[] toonFaceDiagnostic => new (string, object)[] {
        ("BaseMap", "white"), ("BaseColor", new Vector4(1, 0, 1, 1)), ("ShadowColor", new Vector4(0, 1, 1, 1)), ("AmbientStrength", 0.0f), ("RimStrength", 0.0f),
        ("OutlineWidth", 0.0f), ("SpecularSize", 0.0f), ("ShadowSoftness", 0.0f), ("ShadowThreshold", 0.5f), ("Shadow2Enabled", 0.0f), ("UseRamp", 0.0f), ("BlushStrength", 0.0f),
        ("ReceiveShadowStrength", 0.0f), ("LightClamp", 10.0f) };

    private IEnumerable<int> toonFaceView(string mode)
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;
        var made = Array.Empty<string>();
        if (mode.StartsWith("sdf-", StringComparison.Ordinal))
        {
            var angle = float.Parse(mode[4..], System.Globalization.CultureInfo.InvariantCulture);
            var map = toonAnalyticFaceMap();
            var m = toonTestMaterial("ViewFaceSdf", $"{ToonFolder}/ToonFace.hlsl", toonFaceDiagnostic.Concat(new (string, object)[] {
                ("FaceNormalBlend", 0.0f), ("UseFaceShadowMap", 1.0f), ("FaceShadowMap", map), ("FaceMapCenter", Vector4.Zero), ("FaceMapSize", 2.2f),
                ("FaceShadowSoftness", 0.5f), ("HeadFallbackCenter", Vector4.Zero) }).ToArray());
            toonPrimitive(PrimitiveShape.Sphere, m, new Vector3(0, 1.5f, 0), new Vector3(2.0f), "Face Sdf");
            toonCameraAndSun(RenderPath.Forward, AntiAliasing.None, false, Tonemapper.None, angle, 0.5f);
            _app.SetEditorCamera(new Vector3(0, 1.5f, -8.0f), 0.0f, 0.0f);
        }
        else if (mode.StartsWith("girl-", StringComparison.Ordinal))
        {
            // girl-<sphere|normal|sdf|look>[-<光の角度>]
            var words = mode.Split('-');
            var kind = words[1];
            var yaw = words.Length > 2 ? float.Parse(words[2], System.Globalization.CultureInfo.InvariantCulture) : 60.0f;
            if (!toonHasGirl) { Console.WriteLine("[toon6] skipped : no Girl (Package only)"); yield break; }
            var girl = toonCharacter(Vector3.Zero, out var materials);
            World.Get<Animator>(girl).Playing = false;
            made = materials.Select(toonPathOf).Where(p => !File.Exists(_app.Database.FullPath(p))).ToArray();
            toonCall("MakeToonMaterialsFor", girl);
            var faceMaterial = EditorWorld.WithDescendants(World, girl).Where(e => World.Has<MeshRenderer>(e)).SelectMany(e => World.Get<MeshRenderer>(e).Materials)
                                          .First(m => m?.Shader?.EndsWith("ToonFace.hlsl") == true)!;
            var look = kind == "look";
            if (!look)
            {
                foreach (var (k, v) in toonFaceDiagnostic) faceMaterial.ShaderValues[k] = v;
                faceMaterial.ShaderValues["FaceNormalBlend"] = kind == "normal" ? 0.0f : 0.85f;
                faceMaterial.ShaderValues["UseFaceShadowMap"] = kind == "sdf" ? 1.0f : 0.0f;
                // 顔の外 (髪 / 目 / 服) は背景と同じ緑 (光でも影でも緑)。数えるのは顔の色に囲まれた島 (前髪で切れた顔のかけらは緑に触れるので数えない)
                var green = toonTestMaterial("ViewFaceGreen", $"{ToonFolder}/ToonBase.hlsl", ("BaseMap", "white"), ("BaseColor", new Vector4(0, 1, 0, 1)), ("ShadowColor", Vector4.One),
                                             ("AmbientStrength", 0.0f), ("RimStrength", 0.0f), ("OutlineWidth", 0.0f), ("SpecularSize", 0.0f), ("ReceiveShadowStrength", 0.0f), ("LightClamp", 1.0f));
                foreach (var e in EditorWorld.WithDescendants(World, girl).Where(e => World.Has<MeshRenderer>(e)).ToList())
                {
                    ref var renderer = ref World.Get<MeshRenderer>(e);
                    renderer.Materials = renderer.Materials.Select(m => ReferenceEquals(m, faceMaterial) ? m : green).ToArray();
                }
            }
            faceMaterial.Apply();   // 保存しない (片付けで _Toon を作り直す / 前の物は Make Toon Materials の値)
            toonCameraAndSun(RenderPath.Forward, look ? AntiAliasing.Fxaa : AntiAliasing.None, false, look ? Tonemapper.Neutral : Tonemapper.None, yaw, 15.0f);
            _app.SetEditorCamera(new Vector3(0, 1.57f, -0.6f), 0.0f, 0.0f);
        }
        if (!mode.StartsWith("girl-look", StringComparison.Ordinal))
            foreach (var e in World.Entities.Where(e => World.Has<Camera>(e)).ToList()) { ref var c = ref World.Get<Camera>(e); c.ClearFlags = CameraClearFlags.SolidColor; c.BackgroundColor = new Vector3(0, 1, 0); }
        _app.Selected = Entity.Null;
        Console.WriteLine($"[Test] toon-view ready (face {mode})");
        var end = DateTime.Now.AddSeconds(40);
        while (DateTime.Now < end) yield return 0;
        toonCleanup(made);
    }
}
