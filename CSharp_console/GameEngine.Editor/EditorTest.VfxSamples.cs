using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;

namespace GameEngine.Editor;

// ==========================================================================
// v6.0 VX9 の確認 (--editor-test-section vfx-samples。vfx-all と全体の確認にも入る) : 見て回る見本 vfx_demo
//   1. 見本を書く : vfx_demo に今までの見本のシーン 6 つ (カメラ / 光 / 地面 / カットシーンは除く) と止まる所 9 つ、カメラに VfxTour。Id は新しい
//   2. シーンを開く : エフェクトが全部読める / 止まる所 9 つ
//   3. 再生 (0.1 秒刻み) : 1 → 9 の順に止まり、最後の次は 1 に戻る。止まった所の近くのエフェクトは見える、遠いエフェクトは止まる (画面の外)
//   4. キー : 5 でその所へ / T で見学に戻る
//   5. Build Game : vfx_demo を書き出し、書き出したゲームとエディターの再生が同じに動く (.vfx.bin / グラフのカーネルはキャッシュから)
//   vfx-demo-view : 撮影用 (vfx_demo を再生して VFX_DEMO_VIEW_STOP の所で止める)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> vfxSamples()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        _app.CloseToolWindowsForTest();
        var settings = _app.Engine.Graphics.Vfx;

        // ---------- 1. 見本を書く ----------
        var written = VfxSamples.Write(database, assets);
        yield return 0;
        var scene = JsonNode.Parse(File.ReadAllText(database.FullPath(VfxSamples.DemoScenePath)))!["entities"]!.AsArray();
        var names = scene.Select(e => e!["name"]!.GetValue<string>()).ToList();
        var ids = scene.Select(e => e!["id"]!.GetValue<string>()).ToList();
        bool hasType(JsonNode e, string type) => e["components"]!.AsArray().Any(c => c!["type"]?.GetValue<string>() == type);
        var stopCount = scene.Count(e => hasType(e!, VfxSamples.TourStopType));
        var sourceIds = new HashSet<string>();
        var expected = 3 + VfxSamples.DemoStops.Length;   // カメラ / 月 / 地面 / 止まる所 + 元のシーンの物
        var effects = 0;
        foreach (var path in VfxSamples.DemoScenes)
            foreach (var e in JsonNode.Parse(File.ReadAllText(database.FullPath(path)))!["entities"]!.AsArray())
            {
                sourceIds.Add(e!["id"]!.GetValue<string>());
                var name = e["name"]!.GetValue<string>();
                if (name is "Main Camera" or "Moon" or "Sun" or "Ground" or "Director" or "Show Fireworks") continue;
                expected++;
                if (hasType(e, "GameEngine.VisualEffect")) effects++;
            }
        var camJson = scene.First(e => e!["name"]!.GetValue<string>() == "Main Camera")!;
        check(written.Contains(VfxSamples.DemoScenePath) && stopCount == VfxSamples.DemoStops.Length && hasType(camJson, VfxSamples.TourType) &&
              scene.Count == expected && ids.Distinct().Count() == ids.Count && !ids.Any(sourceIds.Contains) &&
              !names.Contains("Director") && !names.Contains("Show Fireworks") && names.Count(n => n == "Main Camera") == 1 &&
              names.Contains("Campfire") && names.Contains("Sword Trail") && names.Contains("Gather Letters") && names.Contains("Statue") && names.Contains("Fireworks"),
              $"[vfx-samples] vfx_demo : {scene.Count} objects from 6 sample scenes, {stopCount} tour stops, VfxTour on the camera, new ids ({effects} effects)");
        // 置き場所 : 6 つのシーンは半径 45 m の輪の上、外を向く
        var (s3, r3) = VfxSamples.DemoStation(3);
        var letters = scene.First(e => e!["name"]!.GetValue<string>() == "Gather Letters")!["components"]!.AsArray().First(c => c!["type"]!.GetValue<string>() == "GameEngine.Transform")!;
        var lp = letters["Position"]!.AsArray();
        var lettersPos = new Vector3((float)lp[0]!, (float)lp[1]!, (float)lp[2]!);
        check(MathF.Abs(s3.Length() - VfxSamples.DemoRadius) < 0.01f && Vector3.Distance(new Vector3(s3.X, 0, s3.Z), new Vector3(lettersPos.X, 0, lettersPos.Z)) < 3.0f &&
              Vector3.Transform(Vector3.UnitZ, r3).Z < -0.99f,
              $"[vfx-samples] each sample scene is placed on the ring (letters at {lettersPos.X:F1}, {lettersPos.Y:F1}, {lettersPos.Z:F1})");

        // ---------- 2. 開く ----------
        _app.OpenScene(database.FullPath(VfxSamples.DemoScenePath));
        for (int i = 0; i < 3; i++) yield return 0;
        var tourType = gameType("VfxTour");
        var stopType = gameType("VfxTourStop");
        var camera = findByName("Main Camera");
        var vfxCount = 0;
        var loaded = true;
        foreach (var v in World.GetPool<VisualEffect>().Components) { vfxCount++; loaded &= v.Asset != null; }
        check(World.IsAlive(camera) && World.GetPool(tourType).Has(camera.Id) && World.GetPool(stopType).Count == VfxSamples.DemoStops.Length && vfxCount == effects && loaded,
              $"[vfx-samples] the scene loads ({World.EntityCount} entities, {vfxCount} effects, all assets loaded {loaded})");
        object tourField(string name)
        {
            var c = findByName("Main Camera");
            var boxed = World.GetPool(tourType).GetBoxed(c.Id);
            return boxed.GetType().GetField(name)!.GetValue(boxed)!;
        }
        var stops = new Vector3[VfxSamples.DemoStops.Length];
        for (int i = 0; i < stops.Length; i++) stops[i] = World.Get<Transform>(findByName($"Tour Stop {i + 1}")).Position;

        // ---------- 3. 見学 (0.1 秒刻み : 1 つ 8 秒 = 80 フレーム) ----------
        var cullingBefore = settings.Culling;
        settings.Culling = true;
        Time.CaptureDeltaTime = 0.1f;
        _app.TogglePlay();
        yield return 0;
        yield return 0;
        var order = new List<int>();
        var placed = true;
        var visibleNear = true;
        var culledFar = true;
        var detail = new List<string>();
        var infos = new List<VfxEffectInfo>();
        var lastArrived = 0;
        var frames = 0;
        while (order.Count < stops.Length + 1 && frames++ < 900)
        {
            var arrived = (int)tourField("Arrived");
            if (arrived != lastArrived)
            {
                lastArrived = arrived;
                var current = (int)tourField("Current");
                order.Add(current + 1);
                var position = World.Get<Transform>(findByName("Main Camera")).Position;
                placed &= Vector3.Distance(position, stops[current]) < 0.01f;
                for (int i = 0; i < 4; i++) yield return 0;   // カリングは次のフレームから
                frames += 4;
                infos.Clear();
                Vfx.GetEffects(infos);
                var near = infos.Where(x => x.Owner != Entity.Null && Vector3.Distance(x.Position, position) < 12.0f).ToList();
                var far = infos.Where(x => x.Owner != Entity.Null && Vector3.Distance(x.Position, position) > 30.0f).ToList();
                var nearVisible = near.Count(x => x.State == VfxCullState.Visible);
                var farCulled = far.Count(x => x.State == VfxCullState.Culled);
                visibleNear &= nearVisible >= 1;
                culledFar &= farCulled == far.Count;
                detail.Add($"{current + 1}:{nearVisible}/{near.Count} near visible, {farCulled}/{far.Count} far culled");
                continue;
            }
            yield return 0;
        }
        foreach (var d in detail) Console.WriteLine($"[Test]   {d}");
        check(order.SequenceEqual(Enumerable.Range(1, stops.Length).Append(1)) && placed,
              $"[vfx-samples-play] the tour visits the stops in order and comes back to the first ({string.Join(" ", order)}, {frames} frames)");
        check(visibleNear && culledFar,
              "[vfx-samples-play] at each stop the effects near the camera are visible and the far ones are paused (off-screen)");

        // ---------- 4. キー ----------
        Input.SimulateKeyPress(Keys.D5);
        yield return 0;
        yield return 0;
        var at5 = Vector3.Distance(World.Get<Transform>(findByName("Main Camera")).Position, stops[4]) < 0.01f && (int)tourField("Current") == 4;
        Input.SimulateKeyPress(Keys.T);
        yield return 0;
        yield return 0;
        check(at5 && (bool)tourField("AutoTour") && (float)tourField("Elapsed") < 0.5f,
              "[vfx-samples-play] key 5 goes to stop 5 and T keeps the tour going");
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        settings.Culling = cullingBefore;
        yield return 0;

        // ---------- 5. Build Game (書き出したゲームとエディターの再生を比べる) ----------
        var builder = _app.BuildWindow.Builder;
        var buildFolder = Path.Combine(Path.GetTempPath(), "ge_editor_test_build_vfxdemo");
        if (Directory.Exists(buildFolder)) Directory.Delete(buildFolder, true);
        var buildSettings = new BuildSettings
        {
            ProductName = "VFX Demo Test", Width = 640, Height = 360, VSync = false, OutputFolder = buildFolder,
            IncludeDotnet = false, PackAssets = false, Scenes = { VfxSamples.DemoScenePath },
        };
        var dependencies = builder.CollectAssets(buildSettings);
        var task = Task.Run(() => builder.Build(buildSettings, dependencies));
        while (!task.IsCompleted) yield return 0;
        var build = task.Result;
        check(build.Ok && build.VfxCount >= 12 && build.VfxKernels >= 1,
              $"[vfx-samples-build] build vfx_demo ({(build.Ok ? $"{build.TotalMs / 1000:F1} s, {build.VfxCount} effects, {build.VfxKernels} kernels" : build.Error)})");
        if (!build.Ok) yield break;
        const int compareFrames = 120;
        var dt = Time.FixedDeltaTime;
        var dumpFile = Path.Combine(buildFolder, "dump.txt");
        string run()
        {
            var info = new ProcessStartInfo(build.ExePath) { UseShellExecute = false };
            foreach (var argument in new[] { "--scene", VfxSamples.DemoScenePath, "--capture-dt", dt.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                                             "--frames", compareFrames.ToString(), "--dump", dumpFile })
                info.ArgumentList.Add(argument);
            using var player = Process.Start(info)!;
            if (!player.WaitForExit(90000)) player.Kill();
            var log = Path.Combine(buildFolder, "Player.log");
            return File.Exists(log) ? File.ReadAllText(log) : "";
        }
        var playerTask = Task.Run(run);
        while (!playerTask.IsCompleted) yield return 0;
        var playerLog = playerTask.Result;
        var playerDump = File.Exists(dumpFile) ? File.ReadAllText(dumpFile) : "";
        var builtVfx = Directory.EnumerateFiles(Path.Combine(buildFolder, "Data"), "*.vfx.*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
        var ok = playerDump.Length > 0 && playerLog.Contains($"[VfxTour] ready ({VfxSamples.DemoStops.Length} stops") && playerLog.Contains("[VfxTour] stop 1 :") &&
                 !playerLog.Contains("Visual effect not loaded") && !playerLog.Contains("Graph not compiled") && !playerLog.Contains("[Error]") &&
                 playerLog.Contains("(from cache") && builtVfx.Any(f => f!.EndsWith(".vfx.bin")) && !builtVfx.Any(f => f!.EndsWith(".vfx.json"));
        check(ok, $"[vfx-samples-build] the built game runs the tour from .vfx.bin ({builtVfx.Count(f => f!.EndsWith(".vfx.bin"))} files) and the graph kernel from the cache");
        if (!ok) Console.WriteLine(playerLog);
        if (playerDump.Length > 0)
        {
            _app.OpenScene(database.FullPath(VfxSamples.DemoScenePath));
            yield return 0;
            Time.CaptureDeltaTime = dt;
            _app.TogglePlay();
            for (int i = 0; i < compareFrames; i++) yield return 0;
            var editorDump = SceneState.Dump(World);
            _app.TogglePlay();
            Time.CaptureDeltaTime = 0;
            var differences = new List<string>();
            var (differenceCount, maxError) = SceneState.Compare(editorDump, playerDump, 1e-4f, differences);
            foreach (var difference in differences.Take(20)) Console.WriteLine($"[Test]   {difference}");
            check(differenceCount == 0, $"[vfx-samples-build] the built game moves the same as play in the editor : vfx_demo ({World.EntityCount} entities, max error {maxError:G3})");
        }
        Directory.Delete(buildFolder, true);
        // 次の区画のために showcase に戻す
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
    }

    // 撮影用 : vfx_demo を再生して、VFX_DEMO_VIEW_STOP (1〜9) の所で 20 秒止まる
    private IEnumerable<int> vfxDemoView()
    {
        VfxSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(VfxSamples.DemoScenePath));
        _app.ProfilerWindows.ShowOverview = false;
        _app.CloseToolWindowsForTest();
        yield return 0;
        var stop = int.TryParse(Environment.GetEnvironmentVariable("VFX_DEMO_VIEW_STOP"), out var s) ? Math.Clamp(s, 1, 9) : 1;
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        // 撮る間はその所に止まる (Hold を長く)
        var tourPool = World.GetPool(gameType("VfxTour"));
        var cam = findByName("Main Camera");
        var boxed = tourPool.GetBoxed(cam.Id);
        boxed.GetType().GetField("Hold")!.SetValue(boxed, 1000.0f);
        tourPool.SetBoxed(cam, boxed);
        Input.SimulateKeyPress(Keys.D1 + (stop - 1));
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 25) yield return 0;
        _app.TogglePlay();
    }
}
