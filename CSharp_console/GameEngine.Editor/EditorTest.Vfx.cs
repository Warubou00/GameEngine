using System.Numerics;
using System.Security.Cryptography;

namespace GameEngine.Editor;

// ==========================================================================
// v5.1 VX1 の確認 (--editor-test-section vfx / vfx-bench) : VFX のアセット (.vfx.json) / VisualEffect / Vfx.PlayAt / 見本の焚き火
//   1. アセット : 値の書き方 (数 / [最小, 最大] / {"Param"}) / 曲線とグラデーション / JSON を書いて読むと同じ / 種類 (.vfx.json)
//   2. GPU : VFX が無い時は描画パスに何も足さない (今までと同じ) → 置くと "VFX Update" が入り、粒が生まれて映る
//   3. 決まった乱数 : 同じ Seed・同じ時間の進み方なら、生きている数の移り変わりが同じ
//   4. パラメーター (SetFloat で出す数が変わる) / Bursts だけの物は出し終えて消える / Vfx.PlayAt は終わったら自分で消える
//   5. エディター : Create > Visual Effect / Convert to Visual Effect (元に戻せる) / シーンの保存と読み込み / ファイルの読み直し
//   6. 見本 : 焚き火 (書き直しても同じバイト列 / 炎のシート / 4 つのエミッターが出る)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> vfx()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var settings = _app.Engine.Graphics.Vfx;
        var exceptions = _app.GameCodeExceptionCount;   // v5.2 : 前の区画の (わざと出す) 例外は数えない
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        for (int i = 0; i < 3; i++) yield return 0;

        // ---------- 1. アセット ----------
        var json = """
        { "Parameters": [ { "Name": "Rate", "Type": "Float", "Value": [25, 0, 0, 0] } ],
          "Emitters": [ { "Name": "A",
            "Spawn": { "Rate": { "Param": "Rate" }, "Bursts": [ { "Time": 0.5, "Count": [3, 5] } ] },
            "Initialize": { "Shape": "Cone", "Speed": [1, 2], "Lifetime": 0.75, "Size": { "Param": "Rate", "Min": 0.01, "Max": 0.02 }, "Color": [2, 1, 0.5, 1] },
            "Update": { "Gravity": [0, -9.8, 0], "SizeOverLife": { "Mode": "Linear", "Keys": [[0, 1], [1, 0]] },
                        "ColorOverLife": { "Keys": [[0, 1, 1, 1, 1], [1, 1, 0, 0, 0]] } },
            "Render": { "Blend": "Alpha", "Facing": "Velocity", "Columns": 4, "Rows": 2 } } ] }
        """;
        var parsed = VisualEffectAsset.FromJson(json);
        var e0 = parsed.Emitters[0];
        var values = new VfxParameterValues();
        values.Set("Rate", new Vector4(10, 0, 0, 0));
        var sizeRange = e0.Initialize.Size.Resolve(values);
        check(e0.Spawn.Rate.Param == "Rate" && e0.Initialize.Speed is { Min: 1, Max: 2, Param: null } && e0.Initialize.Lifetime is { Min: 0.75f, Max: 0.75f } &&
              MathF.Abs(sizeRange.Min - 0.1f) < 1e-5f && MathF.Abs(sizeRange.Max - 0.2f) < 1e-5f && e0.Initialize.Shape == VfxShape.Cone && e0.Render is { Blend: VfxBlend.Alpha, Facing: VfxFacing.Velocity } &&
              e0.Spawn.Bursts[0].Count is { Min: 3, Max: 5 } && e0.Update.Gravity.Value == new Vector3(0, -9.8f, 0) && e0.FrameCount == 8,
              $"[vfx] the value forms read ({e0.Spawn.Rate} / {e0.Initialize.Speed} / {e0.Initialize.Lifetime} / size {sizeRange} / {e0.Initialize.Shape} / {e0.Render.Blend} {e0.Render.Facing} / burst {e0.Spawn.Bursts[0].Count} / gravity {e0.Update.Gravity.Value} / frames {e0.FrameCount})");
        var curve = e0.Update.SizeOverLife!;
        var gradient = e0.Update.ColorOverLife!;
        var baked = new float[VfxCurve.BakeSamples * 4];
        gradient.Bake(baked);
        check(MathF.Abs(curve.Evaluate(0.25f) - 0.75f) < 1e-4f && MathF.Abs(gradient.Evaluate(0.5f).Y - 0.5f) < 1e-4f &&
              MathF.Abs(baked[^3] - 0.0f) < 1e-4f && MathF.Abs(baked[1] - 1.0f) < 1e-4f &&
              new VfxCurve(VfxCurveMode.Smooth, (0, 0), (0.5f, 1), (1, 0)).Evaluate(0.5f) == 1.0f,
              "[vfx] curves / gradients evaluate and bake to the LUT (128 points a row)");
        var again = VisualEffectAsset.FromJson(parsed.ToJson());
        var defaults = VisualEffectAsset.CreateDefault();
        check(again.ToJson() == parsed.ToJson() && VisualEffectAsset.FromJson(defaults.ToJson()).ToJson() == defaults.ToJson() && parsed.ToJson().Contains("\r\n") &&
              AssetDatabase.KindOf("Assets/x/Fire.vfx.json") == AssetKind.VisualEffect && AssetDatabase.SplitName("Fire.vfx.json", false) == ("Fire", ".vfx.json"),
              "[vfx] JSON written and read again is the same (CRLF), .vfx.json is a Visual Effect asset");
        var badMessage = "";
        try { VisualEffectAsset.FromJson("""{ "Version": 99 }"""); } catch (System.Text.Json.JsonException ex) { badMessage = ex.Message; }
        check(badMessage.Contains("newer"), $"[vfx] a newer format is refused ({badMessage})");

        // ---------- 2. GPU : 無い時は何も足さない ----------
        RenderGraphCapture.Capture = true;
        RenderGraphSnapshot? before = null;
        for (int i = 0; i < 60 && before == null; i++) { yield return 0; if (i >= 3) before = RenderGraphCapture.Read(); }
        var namesBefore = before?.Passes.Select(p => p.Name).ToList() ?? new List<string>();
        check(before != null && !settings.Active && !namesBefore.Contains("VFX Update") && !namesBefore.Contains("VFX"),
              $"[vfx] without visual effects nothing is added to the frame (passes {namesBefore.Count}, Active {settings.Active})");

        // Create > Visual Effect
        var createdPath = _app.Project.CreateVisualEffect("_VfxTest", "Assets");
        var created = createdPath != null ? assets.TryLoadVisualEffect(createdPath) : null;
        check(created is { Emitters.Count: 1, Parameters.Count: 2 } && database.Find(createdPath!)?.Kind == AssetKind.VisualEffect,
              $"[vfx] Create > Visual Effect writes {createdPath}");
        for (int i = 0; i < 2; i++) yield return 0;   // Inspector に出す (例外が出ないか)

        Time.CaptureDeltaTime = 1.0f / 60.0f;
        _app.SetEditorCamera(new Vector3(0, 1.0f, -6.0f), 0, 0);
        var entity = World.CreateEntity("_Vfx");
        World.Add(entity, new Transform(new Vector3(0, 0.5f, 0)));
        World.Add(entity, new VisualEffect(created) { Seed = 1234 });
        RenderGraphSnapshot? after = null;
        for (int i = 0; i < 90; i++)
        {
            RenderGraphCapture.Capture = true;
            yield return 0;
            if (i > 20 && after == null && RenderGraphCapture.Read() is { } f && f.Passes.Any(p => p.Name == "VFX Update")) after = f;
        }
        RenderGraphCapture.Capture = false;
        var effect = World.Get<VisualEffect>(entity);
        check(after != null && settings.Active && settings.StatsValid && settings.AppliedCapacity >= 1 << 18,
              $"[vfx] a VisualEffect adds the pass \"VFX Update\" and the pool is made (capacity {settings.AppliedCapacity})");
        check(effect.IsPlaying && effect.AliveCount > 20 && settings.AliveCount >= effect.AliveCount && settings.VisibleCount > 0 && effect.Time > 1.0f,
              $"[vfx] particles are born on the GPU and seen ({effect.AliveCount} alive for the effect, {settings.AliveCount} in all, {settings.VisibleCount} visible, time {effect.Time:F2} s)");

        // ---------- 3. 決まった乱数 ----------
        List<int> record(VisualEffect fx, List<int> output)
        {
            output.Add(fx.AliveCount);
            return output;
        }
        var runs = new List<List<int>>();
        for (int run = 0; run < 2; run++)
        {
            World.Get<VisualEffect>(entity).Stop();
            for (int i = 0; i < 200 && (World.Get<VisualEffect>(entity).AliveCount > 0 || i < 10); i++) yield return 0;
            World.Get<VisualEffect>(entity).Restart();
            var counts = new List<int>();
            for (int i = 0; i < 45; i++) { yield return 0; record(World.Get<VisualEffect>(entity), counts); }
            runs.Add(counts);
        }
        check(runs[0].SequenceEqual(runs[1]) && runs[0].Max() > 0,
              $"[vfx] the same Seed and time steps give the same alive counts ({string.Join(",", runs[0].Skip(30).Take(6))} / {string.Join(",", runs[1].Skip(30).Take(6))})");

        // ---------- 4. パラメーター / Bursts / PlayAt ----------
        var fxRef = World.Get<VisualEffect>(entity);
        fxRef.SetFloat("Rate", 0.0f);
        for (int i = 0; i < 150; i++) yield return 0;
        var zero = World.Get<VisualEffect>(entity).AliveCount;
        fxRef.SetFloat("Rate", 400.0f);
        for (int i = 0; i < 60; i++) yield return 0;
        var many = World.Get<VisualEffect>(entity).AliveCount;
        check(zero == 0 && many > 200 && fxRef.GetFloat("Rate") == 400.0f,
              $"[vfx] SetFloat from a copy changes the spawn rate (Rate 0 : {zero} alive, Rate 400 : {many} alive)");
        World.DestroyEntity(entity);

        var burst = VisualEffectAsset.FromJson("""
        { "Emitters": [ { "Spawn": { "Rate": 0, "Bursts": [ { "Time": 0, "Count": 50 } ] }, "Initialize": { "Lifetime": 0.5, "Speed": 1 } } ] }
        """);
        var burstEntity = World.CreateEntity("_VfxBurst");
        World.Add(burstEntity, new Transform(Vector3.Zero));
        World.Add(burstEntity, new VisualEffect(burst));
        var peak = 0;
        var stoppedAt = -1;
        for (int i = 0; i < 90; i++)
        {
            yield return 0;
            var fx = World.Get<VisualEffect>(burstEntity);
            peak = Math.Max(peak, fx.AliveCount);
            if (stoppedAt < 0 && !fx.IsPlaying) stoppedAt = i;
        }
        var burstFx = World.Get<VisualEffect>(burstEntity);
        check(peak == 50 && stoppedAt >= 0 && stoppedAt < 5 && !burstFx.IsAlive && burstFx.AliveCount == 0,
              $"[vfx] a burst-only emitter spawns 50 once, stops (frame {stoppedAt}) and dies ({peak} at most, alive {burstFx.IsAlive})");
        World.DestroyEntity(burstEntity);

        var handle = Vfx.PlayAt(burst, new Vector3(1, 1, 0));
        var handlePeak = 0;
        for (int i = 0; i < 20; i++) { yield return 0; handlePeak = Math.Max(handlePeak, handle.AliveCount); }
        var aliveMid = handle.IsAlive;
        for (int i = 0; i < 90 && Vfx.PlayingCount > 0; i++) yield return 0;
        check(handlePeak == 50 && aliveMid && Vfx.PlayingCount == 0 && !handle.IsAlive,
              $"[vfx] Vfx.PlayAt spawns without an entity and removes itself when done ({handlePeak} at most)");

        // ---------- 5. エディター ----------
        // Convert to Visual Effect
        var particles = World.CreateEntity("_VfxConvert");
        World.Add(particles, new Transform(new Vector3(-1, 0.5f, 0)));
        World.Add(particles, new ParticleEmitter { Rate = 77, Shape = ParticleShape.Sphere, ShapeRadius = 0.3f, SizeStart = 0.1f, SizeEnd = 0.02f, Blend = ParticleBlend.Alpha, StretchScale = 0.1f, Collide = true });
        var convertedPath = _app.Inspector.ConvertToVisualEffect(particles);
        var converted = World.Has<VisualEffect>(particles) ? World.Get<VisualEffect>(particles).Asset : null;
        var ce = converted?.Emitters.FirstOrDefault();
        check(convertedPath != null && !World.Has<ParticleEmitter>(particles) && ce != null && ce.Spawn.Rate.Min == 77 && ce.Initialize is { Shape: VfxShape.Sphere, Radius: 0.3f } &&
              ce.Initialize.Size.Min == 0.1f && ce.Update.SizeOverLife != null && MathF.Abs(ce.Update.SizeOverLife.Evaluate(1) - 0.2f) < 1e-4f &&
              ce.Render is { Blend: VfxBlend.Alpha, Facing: VfxFacing.Velocity, StretchScale: 0.1f } && ce.Update.Collision == VfxCollisionMode.Bounce,
              $"[vfx] Convert to Visual Effect makes {convertedPath} with the same settings and replaces the ParticleEmitter");
        _app.Undo();
        yield return 0;
        check(World.Has<ParticleEmitter>(particles) && !World.Has<VisualEffect>(particles) && World.Get<ParticleEmitter>(particles).Rate == 77,
              "[vfx] Undo brings the ParticleEmitter back");
        _app.Redo();
        yield return 0;
        check(World.Has<VisualEffect>(particles) && !World.Has<ParticleEmitter>(particles) && World.Get<VisualEffect>(particles).Asset?.Path == convertedPath,
              "[vfx] Redo converts it again");

        // シーンの保存と読み込み
        var saved = World.CreateEntity("_VfxSaved");
        World.Add(saved, new Transform(Vector3.Zero));
        World.Add(saved, new VisualEffect(created) { Seed = 99, TimeScale = 0.5f, PlayOnStart = false });
        var sceneJson = SceneSerializer.Save(World, new[] { saved });
        World.DestroyEntity(saved);
        SceneSerializer.Load(World, sceneJson, assets);
        var loaded = find("_VfxSaved");
        check(World.IsAlive(loaded) && World.Get<VisualEffect>(loaded) is { Seed: 99, TimeScale: 0.5f, PlayOnStart: false } fx2 && ReferenceEquals(fx2.Asset, created) &&
              sceneJson.Contains(createdPath!),
              "[vfx] the scene saves and loads the asset path / Seed / TimeScale / PlayOnStart");
        if (World.IsAlive(loaded)) World.DestroyEntity(loaded);

        // ファイルを外で書き換える → 同じインスタンスの中身が替わる
        var changeBefore = created!.ChangeCount;
        var edited = VisualEffectAsset.FromJson(created.ToJson());
        edited.Emitters[0].Name = "Edited";
        File.WriteAllText(database.FullPath(createdPath!), edited.ToJson());
        var reloaded = assets.ReloadVisualEffect(createdPath!);
        check(reloaded && created.Emitters[0].Name == "Edited" && created.ChangeCount > changeBefore && ReferenceEquals(assets.LoadVisualEffect(createdPath!), created),
              "[vfx] editing the file outside reloads the same instance");
        // 有効 / 無効 のチェック (Inspector と同じ)。Ctrl+Z で戻る
        _app.Project.Select(database.Find(createdPath!));
        for (int i = 0; i < 3; i++) yield return 0;
        var previewHandle = _app.Inspector.PreviewVisualEffectForTest(created, Vector3.Zero);
        for (int i = 0; i < 10; i++) yield return 0;
        check(previewHandle.IsValid && previewHandle.IsAlive, "[vfx] the asset Inspector's ▶ plays it at the scene view's pivot");
        previewHandle.Stop();

        // ---------- 6. 見本 ----------
        var written = VfxSamples.Write(database, assets);
        string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database.FullPath(path))));
        var hashes = written.Where(p => !p.EndsWith(".scene.json")).ToDictionary(p => p, hash);
        VfxSamples.Write(database, assets);
        var same = hashes.All(kv => hash(kv.Key) == kv.Value);
        var campfire = assets.LoadVisualEffect(VfxSamples.CampfirePath);
        var flameTexture = assets.LoadSpriteTexture(VfxSamples.FlamePath);
        check(same && campfire.Emitters.Select(e => e.Name).SequenceEqual(new[] { "Flames", "Embers", "Smoke", "Sparks" }) && flameTexture is { IsValid: true, Width: 256, Height: 256 } &&
              database.Find(VfxSamples.ScenePath)?.Kind == AssetKind.Scene,
              $"[vfx] samples written ({written.Count} files : Flame.png 4x4 sheet, Campfire.vfx.json, the scene); the same bytes when written again ({same})");
        _app.OpenScene(database.FullPath(VfxSamples.ScenePath));
        yield return 0;
        var fire = find("Campfire");
        _app.TogglePlay();
        // 実時間で 3 秒 (テストのフレームは速いので、フレームの数だと 1 秒ほどしか出ない)
        var played = System.Diagnostics.Stopwatch.StartNew();
        while (played.Elapsed.TotalSeconds < 3.0) yield return 0;
        var fireFx = World.IsAlive(fire) ? World.Get<VisualEffect>(fire) : default;
        check(fireFx.IsPlaying && fireFx.AliveCount > 40 && settings.EmitterCount >= 4 && _app.GameCodeExceptionCount == exceptions,
              $"[vfx] the campfire plays ({fireFx.AliveCount} particles, {settings.EmitterCount} emitters, {settings.LutRows} LUT rows)");
        fireFx.SetFloat("Intensity", 0.0f);
        for (int i = 0; i < 360; i++) yield return 0;
        var faded = World.Get<VisualEffect>(fire).AliveCount;
        check(faded < 30, $"[vfx] Intensity 0 stops the flames / embers / smoke (the sparks keep their bursts) ({faded} alive)");
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;

        // 片付け
        foreach (var path in new[] { createdPath, convertedPath })
        {
            if (path == null) continue;
            var file = database.FullPath(path);
            if (File.Exists(file)) File.Delete(file);
            if (File.Exists(file + ".meta")) File.Delete(file + ".meta");
        }
        var vfxFolder = database.FullPath("Assets/VFX");
        if (Directory.Exists(vfxFolder) && !Directory.EnumerateFileSystemEntries(vfxFolder).Any(f => !f.EndsWith(".meta"))) Directory.Delete(vfxFolder, true);
        if (File.Exists(vfxFolder + ".meta") && !Directory.Exists(vfxFolder)) File.Delete(vfxFolder + ".meta");
        database.Refresh();
        _app.RequestNewScene();
        for (int i = 0; i < 3; i++) yield return 0;
    }

    // 計測 (--editor-test-section vfx-bench) : 焚き火 100 / 1000 個の CPU (出す数を決めて送る) と GPU (VFX Update / 描画) の時間、粒 20 万個の時間
    private IEnumerable<int> vfxBench()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var settings = _app.Engine.Graphics.Vfx;
        VfxSamples.Write(database, assets);
        _app.RequestNewScene();
        for (int i = 0; i < 3; i++) yield return 0;
        var campfire = assets.LoadVisualEffect(VfxSamples.CampfirePath);
        _app.SetEditorCamera(new Vector3(0, 12, -40), 0, 15);
        var showGpu = _app.ProfilerWindows.ShowGpu;
        _app.ProfilerWindows.ShowGpu = true;   // Profiler.PassTimingEnabled は毎フレーム ProfilerWindows が上書きする
        var passes = new List<PassTimingSample>();
        // v5.8 VX8 : 今までの行はカリングを切って測る (v5.7 と同じ仕事で比べる)。カリングの行は最後
        var oldCulling = settings.Culling;
        settings.Culling = false;
        // ゲームのスクリプトの読み直し (Game.dll を作り直した時) はシーンを JSON にして作り直すので、持っている Entity は古くなる。
        // 消す時は名前で今の物を探す (以前は作った時の Entity で消していたので、ベンチの途中で読み直すと作り直された物が残り、
        //  そのスロットが戻らなかった : "the slots of 100 destroyed campfires come back (800 left)")
        var loadsAtStart = _app.Scripts.LoadCount;
        List<Entity> benchEntities(string name) => World.Entities.Where(e => World.Has<EntityInfo>(e) && World.Get<EntityInfo>(e).Name == name).ToList();
        void destroyBench()
        {
            foreach (var e in World.Entities.Where(e => World.Has<EntityInfo>(e) && World.Get<EntityInfo>(e).Name.StartsWith("_VfxBench")).ToList()) World.DestroyEntity(e);
        }

        IEnumerable<int> measure(string label, int frames)
        {
            var cpu = new List<double>();
            var update = new List<double>();
            var draw = new List<double>();
            // 数が落ち着くまで (寿命 2〜4 秒。フレームの数でなく時間で待つ)
            var warm = System.Diagnostics.Stopwatch.StartNew();
            while (warm.Elapsed.TotalSeconds < 4.5) yield return 0;
            for (int i = 0; i < frames; i++)
            {
                yield return 0;
                cpu.Add(settings.CpuMilliseconds);
                Profiler.ReadPassTimings(passes);
                var u = passes.FirstOrDefault(p => p.Name == "VFX Update");
                var d = passes.FirstOrDefault(p => p.Name == "Particles" || p.Name == "VFX");
                if (u.HasGpu) update.Add(u.GpuMilliseconds);
                var dd = passes.FirstOrDefault(p => p.Name == "VFX Distortion");   // v5.4 : 歪みのパス (写し + 描く) も描画に入れる
                if (d.HasGpu) draw.Add(d.GpuMilliseconds + (dd.HasGpu ? dd.GpuMilliseconds : 0.0));
            }
            static double median(List<double> l) { if (l.Count == 0) return -1; l.Sort(); return l[l.Count / 2]; }
            Console.WriteLine($"[Bench] vfx {label,-28} CPU median {median(cpu):F3} ms, GPU update {median(update):F3} ms, draw {median(draw):F3} ms, alive {settings.AliveCount}, visible {settings.VisibleCount}, emitters {settings.EmitterCount}");
            check(settings.AliveCount > 0 && settings.StatsValid, $"[vfx-bench] {label} runs ({settings.AliveCount} particles)");
        }

        foreach (var count in new[] { 100, 1000 })
        {
            var list = new List<Entity>();
            for (int i = 0; i < count; i++)
            {
                var e = World.CreateEntity("_VfxBench");
                World.Add(e, new Transform(new Vector3(i % 40 * 2.0f - 40, 0, i / 40 * 2.0f)));
                World.Add(e, new VisualEffect(campfire) { Seed = i + 1 });
                list.Add(e);
            }
            foreach (var s in measure($"{count} campfires", 120)) yield return s;
            destroyBench();
            // 粒が消えてスロットと容量が戻るまで (寿命 4.2 秒 + 0.25 秒。フレームの数でなく時間で待つ)
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (settings.EmitterCount > 0 && wait.Elapsed.TotalSeconds < 10) yield return 0;
            check(settings.EmitterCount == 0, $"[vfx-bench] the slots of {count} destroyed campfires come back ({settings.EmitterCount} left after {wait.Elapsed.TotalSeconds:F1} s)");
        }

        var heavy = VisualEffectAsset.FromJson("""
        { "Emitters": [ { "Spawn": { "Rate": 100000 }, "Initialize": { "Shape": "Sphere", "Radius": 6, "Lifetime": 2, "Speed": [0.2, 0.5], "Size": 0.04 },
                          "Update": { "NoiseStrength": 2, "SizeOverLife": { "Keys": [[0, 1], [1, 0]] }, "ColorOverLife": { "Keys": [[0, 1, 0.6, 0.2, 1], [1, 0.2, 0.1, 1, 0]] } },
                          "Render": { "Shape": "SoftCircle", "Blend": "Additive" } } ] }
        """);
        var big = World.CreateEntity("_VfxBenchBig");
        World.Add(big, new Transform(new Vector3(0, 6, 10)));
        World.Add(big, new VisualEffect(heavy));
        foreach (var s in measure("200k particles (noise)", 120)) yield return s;
        heavy.Emitters[0].Render.Blend = VfxBlend.Alpha;
        heavy.Changed();
        foreach (var s in measure("200k particles (sorted)", 120)) yield return s;
        destroyBench();

        // v5.3 VX3 : リボン (稲妻 200 個) とメッシュの粒 (4 万個)
        var lightning = assets.LoadVisualEffect(VfxSamples.LightningPath);
        var bolts = new List<Entity>();
        for (int i = 0; i < 200; i++)
        {
            var e = World.CreateEntity("_VfxBenchBolt");
            World.Add(e, new Transform(new Vector3(i % 20 * 2.0f - 20, 0, i / 20 * 2.0f)));
            World.Add(e, new VisualEffect(lightning) { Seed = i + 1 });
            bolts.Add(e);
        }
        foreach (var s in measure("200 lightning (ribbon)", 120)) yield return s;
        destroyBench();
        var meshes = VisualEffectAsset.FromJson("""
        { "Emitters": [ { "Spawn": { "Rate": 20000 }, "Initialize": { "Shape": "Box", "BoxSize": [15, 0.5, 15], "Lifetime": 2, "Speed": [1, 3], "Size": [0.08, 0.16] },
                          "Update": { "Gravity": [0, -2, 0] },
                          "Render": { "Type": "Mesh", "Mesh": "builtin:Cube", "Blend": "Opaque" } } ] }
        """);
        var debris = World.CreateEntity("_VfxBenchMesh");
        World.Add(debris, new Transform(new Vector3(0, 2, 10)));
        World.Add(debris, new VisualEffect(meshes));
        foreach (var s in measure("40k mesh particles", 120)) yield return s;
        destroyBench();

        // v5.4 VX4 : 光を受ける煙 / 衝撃波 (歪み) / ShaderGraph の光の玉 を 200 個ずつ
        foreach (var (path, label) in new[] { (VfxSamples.LitSmokePath, "200 lit smoke"), (VfxSamples.ShockwavePath, "200 shockwaves (distortion)"), (VfxSamples.OrbsPath, "200 orbs (shader graph)") })
        {
            var asset = assets.LoadVisualEffect(path);
            var list = new List<Entity>();
            for (int i = 0; i < 200; i++)
            {
                var e = World.CreateEntity("_VfxBenchLook");
                World.Add(e, new Transform(new Vector3(i % 20 * 2.0f - 20, 0.1f, i / 20 * 2.0f)));
                World.Add(e, new VisualEffect(asset) { Seed = i + 1 });
                list.Add(e);
            }
            foreach (var s in measure(label, 120)) yield return s;
            destroyBench();
        }

        // v5.5 VX5 : 自分のモジュール (VFX のグラフ) : 字に集まる粒 20 個 (約 17 万粒。グラフのカーネル + 自分の値 + 点の表)
        assets.LoadVfxGraph(VfxSamples.LettersGraphPath).WaitForCompile(15000, assets);
        {
            var asset = assets.LoadVisualEffect(VfxSamples.GatherLettersPath);
            var list = new List<Entity>();
            for (int i = 0; i < 20; i++)
            {
                var e = World.CreateEntity("_VfxBenchGraph");
                World.Add(e, new Transform(new Vector3(i % 5 * 6.0f - 12, 2.0f, i / 5 * 4.0f)));
                World.Add(e, new VisualEffect(asset) { Seed = i + 1 });
                list.Add(e);
            }
            var warm = System.Diagnostics.Stopwatch.StartNew();
            while (warm.Elapsed.TotalSeconds < 4.0) yield return 0;   // 寿命いっぱいまで増やす
            foreach (var s in measure("20 gather letters (graph)", 120)) yield return s;
            destroyBench();
        }

        // v5.6 VX6 : 当たりと力 : 屋根の雨 20 個 (箱の Collider 40 個 + 深度、約 10 万粒) / 像にまとわりつく粒 10 個 (SDF 10 個 + ベクトル場、約 13 万粒)
        {
            var rain = assets.LoadVisualEffect(VfxSamples.RainPath);
            var list = new List<Entity>();
            for (int i = 0; i < 20; i++)
            {
                var at = new Vector3(i % 5 * 6.0f - 12, 0, i / 5 * 5.0f);
                foreach (var side in new[] { -1.0f, 1.0f })
                {
                    var roof = World.CreateEntity("_VfxBenchRoof");
                    World.Add(roof, new Transform(at + new Vector3(side * 0.62f, 1.86f, 0)) { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * -0.62f), Scale = new Vector3(1.5f, 0.08f, 2.6f) });
                    World.Add(roof, Collider.Box(new Vector3(0.5f)));
                    list.Add(roof);
                }
                var e = World.CreateEntity("_VfxBenchRain");
                World.Add(e, new Transform(at + new Vector3(-0.3f, 5.0f, 0)));
                World.Add(e, new VisualEffect(rain) { Seed = i + 1 });
                list.Add(e);
            }
            var warm = System.Diagnostics.Stopwatch.StartNew();
            while (warm.Elapsed.TotalSeconds < 3.0) yield return 0;
            foreach (var s in measure("20 rain on roofs (colliders)", 120)) yield return s;
            destroyBench();
        }
        {
            var sdf = assets.LoadSdf(VfxSamples.StatueSdfPath);
            sdf.WaitForBake(assets);
            var cling = assets.LoadVisualEffect(VfxSamples.ClingPath);
            var list = new List<Entity>();
            for (int i = 0; i < 10; i++)
            {
                var at = new Vector3(i % 5 * 6.0f - 12, 1.5f, i / 5 * 6.0f);
                var statue = World.CreateEntity("_VfxBenchStatue");
                World.Add(statue, new Transform(at) { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI * 0.5f), Scale = new Vector3(1.8f) });
                World.Add(statue, new VfxCollisionVolume(sdf));
                var e = World.CreateEntity("_VfxBenchCling");
                World.Add(e, new Transform(at));
                World.Add(e, new VisualEffect(cling) { Seed = i + 1 });
                list.Add(statue);
                list.Add(e);
            }
            var warm = System.Diagnostics.Stopwatch.StartNew();
            while (warm.Elapsed.TotalSeconds < 4.0) yield return 0;
            foreach (var s in measure("10 cling statues (SDF)", 120)) yield return s;
            destroyBench();
        }
        // v5.7 VX7 : 子のイベント (1 秒に 60 万個死んで、子を 1 個ずつ) と、無い時 / 花火 20 個 / Seek (5 秒 = 150 刻み)
        foreach (var linked in new[] { false, true })
        {
            var asset = new VisualEffectAsset();
            var parent = vfxTestEmitter("Parent", 60000.0f, 0.1f, 1.0f);
            if (linked) parent.Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Death, Emitter = "Child", Count = 1 } };
            asset.Emitters.Add(parent);
            asset.Emitters.Add(vfxTestEmitter("Child", 0, 0.2f, 0.5f, fromEvent: true));
            asset.Changed();
            var list = new List<Entity>();
            for (int i = 0; i < 10; i++)
            {
                var e = World.CreateEntity("_VfxBenchEvents");
                World.Add(e, new Transform(new Vector3(i * 3.0f - 15, 2, 10)));
                World.Add(e, new VisualEffect(asset) { Seed = i + 1 });
                list.Add(e);
            }
            var events = new List<int>();
            foreach (var s in measure(linked ? "600k/s deaths + child events" : "600k/s deaths (no events)", 120)) { events.Add(settings.EventsGpu); yield return s; }
            events.Sort();
            if (linked) Console.WriteLine($"[Bench] vfx child events per frame median {events[events.Count / 2]}, dropped {settings.EventsDropped}");
            destroyBench();
        }
        {
            var fireworks = assets.LoadVisualEffect(VfxSamples.FireworksPath);
            var list = new List<Entity>();
            for (int i = 0; i < 20; i++)
            {
                var e = World.CreateEntity("_VfxBenchFireworks");
                World.Add(e, new Transform(new Vector3(i % 5 * 8.0f - 16, 0, i / 5 * 8.0f)));
                World.Add(e, new VisualEffect(fireworks) { Seed = i + 1 });
                list.Add(e);
            }
            foreach (var s in measure("20 fireworks (events)", 120)) yield return s;
            // Seek : 5 秒 (150 刻み) を 1 つ。Seek したフレームの GPU 更新 (の一番大きい物) と CPU
            var seekUpdate = new List<double>();
            var seekCpu = new List<double>();
            for (int k = 0; k < 8; k++)
            {
                World.Get<VisualEffect>(benchEntities("_VfxBenchFireworks")[k]).Seek(5.0f);   // 読み直しの後も今の物
                double maxUpdate = 0;
                for (int f = 0; f < 6; f++)
                {
                    yield return 0;
                    if (f == 0) seekCpu.Add(settings.CpuMilliseconds);
                    Profiler.ReadPassTimings(passes);
                    var u = passes.FirstOrDefault(p => p.Name == "VFX Update");
                    if (u.HasGpu) maxUpdate = Math.Max(maxUpdate, u.GpuMilliseconds);
                }
                seekUpdate.Add(maxUpdate);
            }
            seekUpdate.Sort();
            seekCpu.Sort();
            Console.WriteLine($"[Bench] vfx seek 5 s ({settings.SeekSteps} steps, fireworks) GPU update median {seekUpdate[seekUpdate.Count / 2]:F3} ms (max {seekUpdate[^1]:F3}), CPU median {seekCpu[seekCpu.Count / 2]:F3} ms");
            check(settings.SeekSteps == 150 && seekUpdate[seekUpdate.Count / 2] < 16.0, $"[vfx-bench] Seek(5 s) re-simulates in {settings.SeekSteps} steps under 16 ms of GPU ({seekUpdate[seekUpdate.Count / 2]:F2} ms)");
            destroyBench();
        }

        // v5.8 VX8 : カリング (焚き火 1000 個 : 全部見える = 範囲を測る分 / 半分がカメラの後ろ = 止めた分)
        settings.Culling = true;
        var culledInView = 0;
        foreach (var behind in new[] { false, true })
        {
            var list = new List<Entity>();
            for (int i = 0; i < 1000; i++)
            {
                var e = World.CreateEntity("_VfxBenchCull");
                var back = behind && i % 2 == 1;
                World.Add(e, new Transform(new Vector3(i % 40 * 2.0f - 40, 0, back ? -100.0f - i / 40 * 2.0f : i / 40 * 2.0f)));
                World.Add(e, new VisualEffect(campfire) { Seed = i + 1 });
                list.Add(e);
            }
            foreach (var s in measure(behind ? "1000 campfires culled half" : "1000 campfires culling on", 120)) yield return s;
            Console.WriteLine($"[Bench] vfx culling : {settings.VisibleEffects} visible, {settings.CulledEffects} culled, {settings.BoundsMeasured} emitters measured, cull CPU {settings.CullMilliseconds:F3} ms");
            // 格子の端の数個はカメラの外 (全部見える時の数を引く)
            if (!behind) culledInView = settings.CulledEffects;
            check(behind ? settings.CulledEffects - culledInView >= 495 && settings.CulledEffects - culledInView <= 500 : settings.CulledEffects < 20,
                  $"[vfx-bench] culling : {settings.CulledEffects} of 1000 campfires culled ({(behind ? "half behind the camera" : "all in view")})");
            destroyBench();
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (settings.EmitterCount > 0 && wait.Elapsed.TotalSeconds < 10) yield return 0;
        }
        settings.Culling = oldCulling;
        _app.ProfilerWindows.ShowGpu = showGpu;
        if (_app.Scripts.LoadCount != loadsAtStart)
            Console.WriteLine($"[Bench] warning : Game.dll was reloaded {_app.Scripts.LoadCount - loadsAtStart} time(s) during the bench (the scripts were rebuilt). The rows around it are not comparable");
        _app.RequestNewScene();
        for (int i = 0; i < 3; i++) yield return 0;
    }

    // 撮影用 (--editor-test-section vfx-view) : 焚き火のシーンを再生したまま 40 秒 (シーンのカメラ。シーンビューは火の近く)
    private IEnumerable<int> vfxView()
    {
        VfxSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(VfxSamples.ScenePath));
        yield return 0;
        _app.SetEditorCamera(new Vector3(0, 1.1f, -2.6f), 0, 8);
        _app.TogglePlay();
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalSeconds < 40) yield return 0;
        _app.TogglePlay();
    }
}
