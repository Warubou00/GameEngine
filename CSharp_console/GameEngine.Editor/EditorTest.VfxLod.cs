using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v5.8 VX8 の確認 (--editor-test-section vfx-lod / vfx-build) : 大きな数 (カリング / LOD / 予算) と書き出し
//   vfx-lod
//     1. アセット : Culling / MinQuality / DisableAtLod を書いて読める。無い物は書かない (v5.7 までのファイルと同じ中身)
//     2. 範囲 : Auto (GPU が測る) / Fixed (アセットの箱)
//     3. 画面の外 : Pause (時間も粒も止まる → 見えると続き) / KeepSimulating / Kill、Culling = false なら v5.7 と同じ
//     4. 距離 : LOD の段 (出す数の倍率)、CullDistance、エミッターの DisableAtLod
//     5. 品質の段 : MinQuality が Graphics.Vfx.Quality より上のエミッターは出さない
//     6. 予算 : MaxEffects / MaxParticles を超えると重要度の低い物から止める (Priority で残す)
//     7. Vfx.PlayAt の同じアセットの上限 (古い物から消す)
//     8. エディター : シーンビューの範囲の箱 / VFX Profiler の State / LOD
//   vfx-build
//     1. .vfx.bin : 往復 / 品質で外す (子へのつながりも) / 書き換えを見つける
//     2. カーネル (DXIL) のキャッシュ : Library/VfxKernels から作る (DXC を使わない)
//     3. Build Game : .vfx.bin と Library/VfxKernels を入れ、書き出したゲームがキャッシュからカーネルを作る
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string VfxLodTestFolder = "Assets/_VfxLodTest";

    private IEnumerable<int> vfxLod()
    {
        var database = _app.Database;
        var settings = _app.Engine.Graphics.Vfx;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        var settle = Stopwatch.StartNew();
        while ((settings.AliveCount > 0 || settings.EmitterCount > 0 || !settings.StatsValid) && settle.Elapsed.TotalSeconds < 10) yield return 0;
        var oldCulling = settings.Culling;
        var oldQuality = settings.Quality;
        settings.Culling = true;
        settings.Quality = VfxQuality.High;
        settings.LodBias = 1.0f;
        settings.MaxEffects = 0;
        settings.MaxParticles = 1_000_000;
        settings.MaxPlayAtPerAsset = 0;

        // ---------- 1. アセット ----------
        var plain = VisualEffectAsset.CreateDefault();
        var custom = VisualEffectAsset.CreateDefault();
        custom.Culling = new VfxCulling
        {
            Bounds = VfxBoundsMode.Fixed, Center = new Vector3(0, 2, 0), Size = new Vector3(3, 4, 5), WhenCulled = VfxCullAction.Kill, CullDistance = 80, Priority = 2,
            Levels = { new VfxLodLevel { Distance = 40, SpawnScale = 0.25f, Unlit = true }, new VfxLodLevel { Distance = 20, SpawnScale = 0.5f } },
        };
        custom.Emitters[0].MinQuality = VfxQuality.Epic;
        custom.Emitters[0].DisableAtLod = 2;
        custom.Changed();
        var again = VisualEffectAsset.FromJson(custom.ToJson());
        var plainJson = plain.ToJson();
        check(!plainJson.Contains("\"Culling\"") && !plainJson.Contains("MinQuality") && !plainJson.Contains("DisableAtLod") && again.ToJson() == custom.ToJson() &&
              again.Culling is { Bounds: VfxBoundsMode.Fixed, WhenCulled: VfxCullAction.Kill, CullDistance: 80, Priority: 2, Levels: [{ Distance: 20 }, { Distance: 40, SpawnScale: 0.25f, Unlit: true }] } &&
              again.Emitters[0].MinQuality == VfxQuality.Epic && again.Emitters[0].DisableAtLod == 2 && again.Culling.LodOf(10) == 0 && again.Culling.LodOf(30) == 1 && again.Culling.LodOf(50) == 2,
              "[vfx-lod] Culling / MinQuality / DisableAtLod are written and read again (LOD levels sorted by distance); an effect without them writes none (same file as v5.7)");

        // ---------- 準備 : カメラは (0, 5, -20) から +Z ----------
        Time.CaptureDeltaTime = 1.0f / 60.0f;
        _app.SetEditorCamera(new Vector3(0, 5, -20), 0, 0);
        var made = new List<Entity>();
        Entity spawn(string name, VisualEffectAsset asset, Vector3 at)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(at));
            World.Add(e, new VisualEffect(asset) { Seed = 31, PlayOnStart = true });
            made.Add(e);
            return e;
        }
        VisualEffectAsset effect(float rate, float lifetime = 1.0f, float speed = 0.0f, VfxCulling? culling = null)
        {
            var asset = new VisualEffectAsset { Culling = culling };
            asset.Emitters.Add(vfxTestEmitter("E", rate, lifetime, speed));
            asset.Changed();
            return asset;
        }
        var infos = new List<VfxEffectInfo>();
        VfxEffectInfo info(Entity e)
        {
            Vfx.GetEffects(infos);
            foreach (var x in infos) if (x.Owner == e) return x;
            return default;
        }
        IEnumerable<int> frames(int n) { for (int i = 0; i < n; i++) yield return 0; }
        void clear()
        {
            foreach (var e in made) if (World.IsAlive(e)) World.DestroyEntity(e);
            made.Clear();
        }
        IEnumerable<int> waitClear()
        {
            clear();
            var w = Stopwatch.StartNew();
            while ((settings.AliveCount > 0 || settings.EmitterCount > 0) && w.Elapsed.TotalSeconds < 5) yield return 0;
        }

        // ---------- 2. 範囲 ----------
        var up = spawn("_VfxLodUp", effect(200, 1.0f, 2.0f), new Vector3(0, 5, 0));
        var fixedBox = spawn("_VfxLodFixed", effect(50, 1.0f, 0.0f, new VfxCulling { Bounds = VfxBoundsMode.Fixed, Center = new Vector3(0, 1, 0), Size = new Vector3(2, 2, 2) }), new Vector3(4, 5, 0));
        foreach (var f in frames(60)) yield return f;
        var upInfo = info(up);
        var fixedInfo = info(fixedBox);
        check(upInfo.BoundsValid && upInfo.BoundsMax.Y > 6.5f && upInfo.BoundsMax.Y < 7.6f && upInfo.BoundsMin.Y < 5.0f && settings.BoundsMeasured > 0,
              $"[vfx-lod] Auto bounds are measured on the GPU (particles rising 2 m/s for 1 s : y {upInfo.BoundsMin.Y:0.00} .. {upInfo.BoundsMax.Y:0.00}, {settings.BoundsMeasured} emitters measured)");
        check(fixedInfo.BoundsValid && Vector3.Distance(fixedInfo.BoundsMin, new Vector3(3, 5, -1)) < 0.001f && Vector3.Distance(fixedInfo.BoundsMax, new Vector3(5, 7, 1)) < 0.001f,
              $"[vfx-lod] Fixed bounds = the asset box around the effect ({fixedInfo.BoundsMin} .. {fixedInfo.BoundsMax})");
        foreach (var f in waitClear()) yield return f;

        // ---------- 3. 画面の外 ----------
        var front = spawn("_VfxLodFront", effect(200), new Vector3(0, 5, 0));
        var behind = spawn("_VfxLodBehind", effect(200), new Vector3(0, 5, -60));
        var keep = spawn("_VfxLodKeep", effect(200, 1.0f, 0.0f, new VfxCulling { WhenCulled = VfxCullAction.KeepSimulating }), new Vector3(10, 5, -60));
        var kill = spawn("_VfxLodKill", effect(200, 1.0f, 0.0f, new VfxCulling { WhenCulled = VfxCullAction.Kill }), new Vector3(-10, 5, -60));
        foreach (var f in frames(60)) yield return f;
        var frontInfo = info(front);
        var behindInfo = info(behind);
        var keepInfo = info(keep);
        var killInfo = info(kill);
        check(frontInfo.State == VfxCullState.Visible && frontInfo.Time > 0.9f && frontInfo.AliveCount > 150 &&
              behindInfo.State == VfxCullState.Culled && behindInfo.Time < 0.1f && behindInfo.AliveCount < 30,
              $"[vfx-lod] off screen = Pause : time and particles stop (front {frontInfo.Time:0.00} s {frontInfo.AliveCount} / behind {behindInfo.State} {behindInfo.Time:0.00} s {behindInfo.AliveCount})");
        check(keepInfo.State == VfxCullState.Culled && keepInfo.Time > 0.9f && keepInfo.AliveCount > 150 && killInfo.State == VfxCullState.Culled && killInfo.Time > 0.9f && killInfo.AliveCount == 0 &&
              settings.CulledEffects == 3 && settings.VisibleEffects == 1,
              $"[vfx-lod] Keep Simulating runs hidden ({keepInfo.AliveCount}), Kill removes the particles ({killInfo.AliveCount}); {settings.VisibleEffects} visible / {settings.CulledEffects} culled");
        // 見るとその続き
        _app.SetEditorCamera(new Vector3(0, 5, -80), 0, 0);
        foreach (var f in frames(30)) yield return f;
        behindInfo = info(behind);
        var behindVisibleTime = behindInfo.Time;
        check(behindInfo.State == VfxCullState.Visible && behindInfo.Time > 0.4f && behindInfo.Time < 0.65f && behindInfo.AliveCount > 50,
              $"[vfx-lod] seen again : the paused effect continues from where it stopped ({behindInfo.Time:0.00} s, {behindInfo.AliveCount} particles)");
        settings.Culling = false;
        _app.SetEditorCamera(new Vector3(0, 5, -20), 0, 0);
        foreach (var f in frames(30)) yield return f;
        behindInfo = info(behind);
        check(behindInfo.State == VfxCullState.Visible && behindInfo.Time > behindVisibleTime + 0.4f && settings.CulledEffects == 0,
              $"[vfx-lod] Graphics.Vfx.Culling = false : nothing is culled (same as v5.7, {behindInfo.Time:0.00} s)");
        settings.Culling = true;
        foreach (var f in waitClear()) yield return f;

        // ---------- 4. 距離 ----------
        var lodCulling = new VfxCulling { Levels = { new VfxLodLevel { Distance = 30, SpawnScale = 0.25f } }, CullDistance = 70 };
        var lodAsset = effect(400, 1.0f, 0.0f, lodCulling);
        var near = spawn("_VfxLodNear", lodAsset, new Vector3(0, 5, -10));
        var far = spawn("_VfxLodFar", lodAsset, new Vector3(0, 5, 30));
        var tooFar = spawn("_VfxLodTooFar", lodAsset, new Vector3(0, 5, 70));
        var twoAsset = effect(200, 1.0f, 0.0f, new VfxCulling { Levels = { new VfxLodLevel { Distance = 30, SpawnScale = 1.0f } } });
        var second = vfxTestEmitter("Detail", 200, 1.0f);
        second.DisableAtLod = 1;
        twoAsset.Emitters.Add(second);
        twoAsset.Changed();
        var twoNear = spawn("_VfxLodTwoNear", twoAsset, new Vector3(3, 5, -10));
        var twoFar = spawn("_VfxLodTwoFar", twoAsset, new Vector3(3, 5, 30));
        foreach (var f in frames(70)) yield return f;
        var nearInfo = info(near);
        var farInfo = info(far);
        var tooFarInfo = info(tooFar);
        check(nearInfo.Lod == 0 && farInfo.Lod == 1 && nearInfo.AliveCount > 300 && farInfo.AliveCount > 50 && farInfo.AliveCount < nearInfo.AliveCount * 0.4f &&
              Math.Abs(nearInfo.Distance - 10.0f) < 1.0f && Math.Abs(farInfo.Distance - 50.0f) < 1.0f,
              $"[vfx-lod] distance LOD : Spawn Scale 0.25 beyond 30 m (near {nearInfo.Distance:0} m LOD {nearInfo.Lod} {nearInfo.AliveCount} / far {farInfo.Distance:0} m LOD {farInfo.Lod} {farInfo.AliveCount})");
        check(tooFarInfo.State == VfxCullState.Culled, $"[vfx-lod] Cull Distance 70 m : the effect at {tooFarInfo.Distance:0} m is culled");
        var twoNearInfo = info(twoNear);
        var twoFarInfo = info(twoFar);
        check(twoNearInfo.AliveCount > 300 && twoFarInfo.AliveCount > 150 && twoFarInfo.AliveCount < 260,
              $"[vfx-lod] Disable at LOD 1 : the detail emitter stops far away ({twoNearInfo.AliveCount} near / {twoFarInfo.AliveCount} far)");
        foreach (var f in waitClear()) yield return f;

        // ---------- 5. 品質の段 ----------
        var tiers = effect(200);
        var epic = vfxTestEmitter("Epic", 200, 1.0f);
        epic.MinQuality = VfxQuality.Epic;
        tiers.Emitters.Add(epic);
        tiers.Changed();
        var tiered = spawn("_VfxLodTiers", tiers, new Vector3(0, 5, 0));
        foreach (var f in frames(60)) yield return f;
        var highCount = info(tiered).AliveCount;
        settings.Quality = VfxQuality.Epic;
        foreach (var f in frames(60)) yield return f;
        var epicCount = info(tiered).AliveCount;
        settings.Quality = VfxQuality.High;
        check(highCount > 150 && highCount < 260 && epicCount > 330, $"[vfx-lod] quality tier : the Epic emitter spawns only with Quality = Epic (High {highCount} / Epic {epicCount})");
        foreach (var f in waitClear()) yield return f;

        // ---------- 6. 予算 ----------
        var budgetAsset = effect(100);
        var budget = new List<Entity>();
        for (int i = 0; i < 4; i++) budget.Add(spawn($"_VfxLodBudget{i}", budgetAsset, new Vector3(0, 5, i * 10)));
        settings.MaxEffects = 2;
        foreach (var f in frames(30)) yield return f;
        var states = budget.Select(e => info(e).State).ToArray();
        var budgetCulled = settings.BudgetCulled;
        check(states[0] == VfxCullState.Visible && states[1] == VfxCullState.Visible && states[2] == VfxCullState.Budget && states[3] == VfxCullState.Budget && budgetCulled == 2,
              $"[vfx-lod] Max Effects 2 : the two farthest stop ({string.Join(", ", states)})");
        var important = effect(100, 1.0f, 0.0f, new VfxCulling { Priority = 100 });
        World.Get<VisualEffect>(budget[3]).Asset = important;
        foreach (var f in frames(10)) yield return f;
        states = budget.Select(e => info(e).State).ToArray();
        check(states[3] == VfxCullState.Visible && states.Count(s => s == VfxCullState.Budget) == 2, $"[vfx-lod] Priority keeps an effect inside the budget ({string.Join(", ", states)})");
        settings.MaxEffects = 0;
        settings.MaxParticles = 250;
        foreach (var f in frames(60)) yield return f;
        var aliveVisible = budget.Select(info).Where(x => x.State == VfxCullState.Visible).Sum(x => x.AliveCount);
        check(settings.BudgetCulled >= 1 && aliveVisible <= 260, $"[vfx-lod] Max Particles 250 : {settings.BudgetCulled} effects stop ({aliveVisible} particles drawn)");
        settings.MaxParticles = 1_000_000;
        foreach (var f in waitClear()) yield return f;

        // ---------- 7. Vfx.PlayAt の上限 ----------
        settings.MaxPlayAtPerAsset = 3;
        var burstAsset = effect(50, 2.0f);
        var recycled = settings.PlayAtRecycled;
        for (int i = 0; i < 5; i++) Vfx.PlayAt(burstAsset, new Vector3(i, 5, 0));
        foreach (var f in frames(3)) yield return f;
        Vfx.GetEffects(infos);
        var sameAsset = infos.Count(x => x.Owner.IsNull && x.PreviewView == 0 && ReferenceEquals(x.Asset, burstAsset));
        check(sameAsset == 3 && settings.PlayAtRecycled - recycled == 2, $"[vfx-lod] Max PlayAt per asset 3 : the oldest are recycled ({sameAsset} left, {settings.PlayAtRecycled - recycled} recycled)");
        settings.MaxPlayAtPerAsset = 0;
        Vfx.StopAll();
        foreach (var f in waitClear()) yield return f;

        // ---------- 8. エディター ----------
        Directory.CreateDirectory(database.FullPath(VfxLodTestFolder));
        var path = $"{VfxLodTestFolder}/Lod.vfx.json";
        var saved = effect(100, 1.0f, 1.0f);
        File.WriteAllText(database.FullPath(path), saved.ToJson());
        database.Refresh();
        var entity = _app.CreateVisualEffectObject(database.Find(path), new Vector3(0, 5, 0), Entity.Null);
        _app.SetEditorCamera(new Vector3(0, 6, -8), 0, 5);
        _app.VfxProfiler.Show = true;
        foreach (var f in frames(30)) yield return f;
        var boxLines = _app.VfxBoundsLines;
        var rows = _app.VfxProfiler.LastRows;
        _app.VfxProfiler.Show = false;
        check(!entity.IsNull && boxLines >= 8 && rows >= 1, $"[vfx-lod] the scene view draws the bounds of the selected effect ({boxLines} lines) and VFX Profiler lists State / LOD ({rows} rows)");

        // 片付け
        clear();
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        try { Directory.Delete(database.FullPath(VfxLodTestFolder), true); } catch (IOException) { }
        var meta = database.FullPath(VfxLodTestFolder) + ".meta";
        if (File.Exists(meta)) File.Delete(meta);
        database.Refresh();
        settings.Culling = oldCulling;
        settings.Quality = oldQuality;
        Time.CaptureDeltaTime = 0.0f;
    }

    private IEnumerable<int> vfxBuild()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;

        // ---------- 1. .vfx.bin ----------
        var source = assets.LoadVisualEffect("Assets/Samples/Vfx/Fireworks.vfx.json");
        var bin = VfxBinary.Encode(source);
        var back = VfxBinary.Decode(bin);
        check(VfxBinary.IsBinary(bin) && !UserDataBinary.IsBinary(bin) && back.ToJson() == source.ToJson() && bin.Length < source.ToJson().Length,
              $"[vfx-build] .vfx.bin round trip ({source.ToJson().Length} -> {bin.Length} bytes)");
        var tiers = VisualEffectAsset.FromJson(source.ToJson());
        var child = tiers.Emitters.FirstOrDefault(e => tiers.Emitters.Any(p => p.Events?.Any(t => t.Emitter == e.Name) == true));
        if (child != null) child.MinQuality = VfxQuality.Epic;
        var stripped = VfxBinary.Decode(VfxBinary.Encode(tiers, VfxQuality.High, out var removed));
        check(child != null && removed == 1 && stripped.Emitters.Count == tiers.Emitters.Count - 1 && stripped.Emitters.All(e => e.Events?.All(t => t.Emitter != child.Name) ?? true) &&
              VfxBinary.Decode(VfxBinary.Encode(tiers, VfxQuality.Epic)).Emitters.Count == tiers.Emitters.Count,
              $"[vfx-build] strip quality High leaves out the Epic emitter and the links to it ({child?.Name})");
        var broken = (byte[])bin.Clone();
        broken[^5] ^= 0x55;
        var detected = false;
        try { VfxBinary.Decode(broken); }
        catch (InvalidDataException) { detected = true; }
        check(detected, "[vfx-build] a changed .vfx.bin is rejected (InvalidDataException)");

        // ---------- 2. カーネルのキャッシュ ----------
        var graph = assets.LoadVfxGraph("Assets/Samples/Vfx/GatherLetters.vfxgraph.json");
        graph.WaitForCompile(60000, assets);
        var cacheFolder = Path.Combine(database.ProjectRoot, "Library", "VfxKernels");
        var cacheFile = Path.Combine(cacheFolder, $"{graph.KernelKey:x16}.bin");
        var json = File.ReadAllText(database.FullPath(graph.Path), System.Text.Encoding.UTF8);
        var timer = Stopwatch.StartNew();
        var pre = Task.Run(() => VfxGraphAsset.PrecompileKernel(json, cacheFolder));
        while (!pre.IsCompleted) yield return 0;
        var fromCacheMs = timer.Elapsed.TotalMilliseconds;
        var (key, fromCache, error) = pre.Result;
        check(graph.Kernel != 0 && graph.KernelKey != 0 && File.Exists(cacheFile) && key == graph.KernelKey && fromCache && error == null,
              $"[vfx-build] the graph kernel DXIL is cached in Library/VfxKernels and made again from it without DXC ({new FileInfo(cacheFile).Length} bytes, {fromCacheMs:0} ms)");

        // ---------- 3. Build Game ----------
        var scenePath = "Assets/Scenes/vfx_gather_letters.scene.json";
        var builder = _app.BuildWindow.Builder;
        var buildFolder = Path.Combine(Path.GetTempPath(), "ge_editor_test_build_vfx");
        if (Directory.Exists(buildFolder)) Directory.Delete(buildFolder, true);
        var buildSettings = new BuildSettings
        {
            ProductName = "VFX Test", Width = 640, Height = 360, VSync = false, OutputFolder = buildFolder,
            IncludeDotnet = false, PackAssets = false, Scenes = { scenePath }, VfxStripQuality = VfxStripQuality.High,
        };
        var dependencies = builder.CollectAssets(buildSettings);
        check(dependencies.Assets.Contains("Assets/Samples/Vfx/GatherLetters.vfx.json") && dependencies.Assets.Contains("Assets/Samples/Vfx/GatherLetters.vfxgraph.json"),
              "[vfx-build] the effect and its graph are dependencies of the scene");
        var task = Task.Run(() => builder.Build(buildSettings, dependencies));
        while (!task.IsCompleted) yield return 0;
        var build = task.Result;
        check(build.Ok, $"[vfx-build] build ({(build.Ok ? $"{build.TotalMs / 1000:F1} s" : build.Error)})");
        if (build.Ok)
        {
            var folder = Path.Combine(buildFolder, "Data", "Assets", "Samples", "Vfx");
            var files = Directory.EnumerateFiles(folder).Select(Path.GetFileName).ToList();
            var kernels = Path.Combine(buildFolder, "Data", "Library", "VfxKernels");
            check(files.Contains("GatherLetters.vfx.bin") && files.Contains("GatherLetters.vfx.bin.meta") && !files.Contains("GatherLetters.vfx.json") &&
                  build.VfxCount >= 1 && build.VfxKernels >= 1 && File.Exists(Path.Combine(kernels, Path.GetFileName(cacheFile))),
                  $"[vfx-build] written as .vfx.bin with its .meta, and the kernel cache is copied ({build.VfxCount} effects, {build.VfxJsonBytes} -> {build.VfxBinaryBytes} bytes, {build.VfxKernels} kernels)");

            string run()
            {
                var info = new ProcessStartInfo(build.ExePath) { UseShellExecute = false };
                foreach (var argument in new[] { "--capture-dt", (1.0f / 60).ToString("R", System.Globalization.CultureInfo.InvariantCulture), "--frames", "60" }) info.ArgumentList.Add(argument);
                using var player = Process.Start(info)!;
                if (!player.WaitForExit(60000)) player.Kill();
                var log = Path.Combine(buildFolder, "Player.log");
                return File.Exists(log) ? File.ReadAllText(log) : "";
            }
            var playerTask = Task.Run(run);
            while (!playerTask.IsCompleted) yield return 0;
            var playerLog = playerTask.Result;
            var ok = playerLog.Length > 0 && !playerLog.Contains("Visual effect not loaded") && !playerLog.Contains("Graph not compiled") && !playerLog.Contains("[Error]") &&
                     playerLog.Contains("[VFX] Graph kernel : Assets/Samples/Vfx/GatherLetters.vfxgraph.json (from cache") &&
                     playerLog.Split('\n').Where(l => l.StartsWith("[Scene]")).All(l => l.Contains("Loaded"));
            check(ok, "[vfx-build] the built game loads the .vfx.bin and makes the graph kernel from the cache (no DXC)");
            if (!ok) Console.WriteLine(playerLog);
            Directory.Delete(buildFolder, true);
        }
    }
}
