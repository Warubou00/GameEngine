using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v4.0 の確認 (--editor-test-section cutscene-samples。全体の確認にも入る) : カットシーンの見本 (Assets > Create Cutscene Samples)
//   1. ファイル (カットシーン 2 / プレハブ / 音 / シーン / スクリプト) と種類
//   2. 見本のシーンを再生 : フェードで始まる / Cam A / 字幕 / ショット (Cam Close) とクロスフェード / 扉と Spark (Spawn) / Cam B /
//      最後 : CutsceneDemo に OnCutsceneFinished とイベント 4 つ / ゲームのカメラに戻る / Spark が消える
//   3. R で最初から / Space で飛ばす (CutsceneDemo のキー)
//   v6.0 VX9 : 役 Door Dust / Light Motes の VFX トラック (扉が開くと砂ぼこり、光の粒は Spark と同じ道を上がる。区間の外では出ない)
//   cutscene-samples-view : 撮影用 (見本を再生して、CUTSCENE_SAMPLES_VIEW_FRAME のフレームで止める)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> cutsceneSamples()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        _app.CloseToolWindowsForTest();
        var written = CutsceneSamples.Write(database, assets);
        yield return 0;
        check(written.Contains(CutsceneSamples.OpeningPath) && written.Contains(CutsceneSamples.ShotPath) && written.Contains(CutsceneSamples.PrefabPath) &&
              database.Find(CutsceneSamples.OpeningPath)?.Kind == AssetKind.Cutscene && database.Find(CutsceneSamples.ScenePath)?.Kind == AssetKind.Scene &&
              database.Find(CutsceneSamples.ChimePath)?.Kind == AssetKind.Sound && database.Find(CutsceneSamples.PrefabPath)?.Kind == AssetKind.Prefab &&
              File.Exists(Path.Combine(database.ProjectRoot, CutsceneSamples.Script)) && File.ReadAllText(Path.Combine(database.ProjectRoot, CutsceneSamples.Script)) == CutsceneSamples.ScriptText,
              $"[cutscene-samples] samples written ({written.Count} files : 2 cutscenes / prefab / sound / scene, the script is in Scripts)");
        var opening = assets.LoadCutscene(CutsceneSamples.OpeningPath);
        check(opening.Length == 360 && opening.Bindings.Count == 8 && opening.Tracks.Count == 6 && opening.FindBinding("Spark")?.Kind == CutsceneBindingKind.Spawn,
              "[cutscene-samples] Opening : 12 s, 8 bindings (one spawn), 6 master tracks");
        // v6.0 VX9 : VFX トラック (名前でつなぐシーンの物)
        var dustTrack = opening.FindBinding("Door Dust")?.FindTrack<CutsceneVfxTrack>();
        var motesB = opening.FindBinding("Light Motes");
        check(dustTrack?.Sections is [CutsceneVfxSection { Start: 200, End: 290 }] && motesB?.FindTrack<CutsceneVfxTrack>()?.Sections is [CutsceneVfxSection { Start: 205, End: 340 }] &&
              motesB.FindTrack<CutsceneTransformTrack>() != null && opening.FindBinding("Door Dust")!.ObjectName == "Door Dust" &&
              database.Find(CutsceneSamples.DustPath)?.Kind == AssetKind.VisualEffect && database.Find(CutsceneSamples.MotesPath)?.Kind == AssetKind.VisualEffect,
              "[cutscene-samples] v6.0 : VFX tracks (door dust 200-290, light motes 205-340 following the Spark's path)");
        // v5.0 : 役の 3D の音 (Hero の足音 : 歩き → 走り / Spark のうなり : フェード)
        var heroSteps = opening.FindBinding("Hero")!.Tracks.OfType<CutsceneAudioTrack>().FirstOrDefault();
        var sparkHum = opening.FindBinding("Spark")!.Tracks.OfType<CutsceneAudioTrack>().FirstOrDefault();
        check(heroSteps is { Sections.Count: 2 } && heroSteps.Sections.All(s => s.Spatial) && sparkHum?.Sections[0] is { Spatial: true, FadeIn: > 0, FadeOut: > 0 } &&
              database.Find(CutsceneSamples.WalkPath)?.Kind == AssetKind.Sound && database.Find(CutsceneSamples.HumPath)?.Kind == AssetKind.Sound,
              "[cutscene-samples] v5.0 : 3D sounds on the bindings (the robot's steps walk -> run, the light's hum with fades)");

        _app.OpenScene(database.FullPath(CutsceneSamples.ScenePath));
        yield return 0;
        var director = findByName("Director");
        var demoType = gameType("CutsceneDemo");
        check(World.IsAlive(director) && World.Get<CutscenePlayer>(director).Cutscene == opening && World.GetPool(demoType).Has(director.Id) &&
              World.Get<Animator>(findByName("Hero")).BoundBoneCount == 8,
              "[cutscene-samples] the sample scene loads (Director with CutscenePlayer + CutsceneDemo, the robot's bones)");
        int demoField(string name)
        {
            var d = findByName("Director");
            var boxed = World.GetPool(demoType).GetBoxed(d.Id);
            return (int)boxed.GetType().GetField(name)!.GetValue(boxed)!;
        }

        Time.CaptureDeltaTime = 1f / 30f;
        _app.TogglePlay();
        Entity camera(string name) => findByName(name);
        for (int i = 0; i < 11; i++) yield return 0;   // フレーム 10
        var o = _app.Engine.CutsceneOverlayStats;
        check(o.Visible && o.Fade.W > 0.5f && _app.Engine.CutsceneStats.Camera == camera("Cam A"), $"[cutscene-samples-play] starts from black on Cam A (alpha {o.Fade.W:F2})");
        for (int i = 0; i < 50; i++) yield return 0;   // フレーム 60
        o = _app.Engine.CutsceneOverlayStats;
        check(o.Subtitle.StartsWith("A small robot") && o.Fade.W < 0.01f, $"[cutscene-samples-play] subtitle \"{o.Subtitle}\"");
        if (_app.Engine.Audio.Available)   // v5.0 : ロボットの足音が 3D で鳴っている
            check(_app.Engine.CutsceneStats.Voices >= 1 && _app.Engine.CutsceneAudioDebug is { Valid: true, Spatial: true },
                  $"[cutscene-samples-play] the robot's footsteps play in 3D ({_app.Engine.CutsceneStats.Voices} voices)");
        for (int i = 0; i < 105; i++) yield return 0;   // フレーム 165 : ショット + 歩き → 走り
        var hero = findByName("Hero");
        check(_app.Engine.CutsceneStats.Camera == camera("Cam Close") && World.Get<Animator>(hero).IsCrossFading && o is { } &&
              _app.Engine.CutsceneOverlayStats.Subtitle.StartsWith("Closer"),
              $"[cutscene-samples-play] the close-up shot (its camera and subtitle) while the robot cross-fades from walk to run (weight {World.Get<Animator>(hero).CrossFadeWeight:F2})");
        var dustEntity = findByName("Door Dust");
        var motesEntity = findByName("Light Motes");
        var vfxBefore = World.Get<VisualEffect>(dustEntity).IsPlaying || World.Get<VisualEffect>(motesEntity).IsPlaying;
        for (int i = 0; i < 50; i++) yield return 0;   // フレーム 215 : 扉が開き始め、Spark が出る
        var dustNow = World.Get<VisualEffect>(dustEntity);
        var motesNow = World.Get<VisualEffect>(motesEntity);
        check(!vfxBefore && dustNow.IsPlaying && motesNow.IsPlaying && dustNow.AliveCount > 0 && motesNow.AliveCount > 0,
              $"[cutscene-samples-play] v6.0 : the door dust and the light motes play from their VFX sections (dust {dustNow.AliveCount}, motes {motesNow.AliveCount} particles, not before {!vfxBefore})");
        var spark = findByName("Spark");
        var doorY = World.Get<Transform>(findByName("Door")).Position.Y;
        check(World.IsAlive(spark) && World.Has<PointLight>(spark) && World.IsActive(spark) && doorY > 1.2f,
              $"[cutscene-samples-play] the door opens and the spawned Spark (prefab with a point light) appears (alive {World.IsAlive(spark)}, light {World.IsAlive(spark) && World.Has<PointLight>(spark)}, active {World.IsActive(spark)}, door y {doorY:F2}, spawned {_app.Engine.CutsceneOverlayStats.Spawned})");
        for (int i = 0; i < 90; i++) yield return 0;   // フレーム 305
        var motesY = World.Get<Transform>(motesEntity).Position.Y;
        var sparkY = World.IsAlive(findByName("Spark")) ? World.Get<Transform>(findByName("Spark")).Position.Y : -1;
        check(MathF.Abs(motesY - sparkY) < 0.05f && motesY > 4.0f && World.Get<VisualEffect>(motesEntity).IsPlaying,
              $"[cutscene-samples-play] v6.0 : the light motes follow the Spark (y {motesY:F2} / {sparkY:F2})");
        check(_app.Engine.CutsceneStats.Camera == camera("Cam B") && World.Get<DirectionalLight>(findByName("Sun")).Intensity < 1.2f,
              $"[cutscene-samples-play] Cam B and the sun goes down (intensity {World.Get<DirectionalLight>(findByName("Sun")).Intensity:F2})");
        for (int i = 0; i < 60; i++) yield return 0;   // 最後を越える
        check(!World.Get<VisualEffect>(motesEntity).IsPlaying && !World.Get<VisualEffect>(dustEntity).IsPlaying,
              "[cutscene-samples-play] v6.0 : the VFX stop after their sections");
        // Director に届くのは全体のトラックと、ショットの全体のトラックのイベント (start / closeup / door / end)。"run" は Hero の役のトラックなので Hero に届く
        check(demoField("Finished") == 1 && demoField("Events") == 4 && _app.Engine.CutsceneStats.Camera == Entity.Null && !World.IsAlive(findByName("Spark")) &&
              !_app.Engine.CutsceneOverlayStats.Visible,
              $"[cutscene-samples-play] the end : OnCutsceneFinished, {demoField("Events")} events, the game camera again, Spark removed");
        // R : 最初から / Space : 飛ばす
        Input.SimulateKeyPress(Keys.R);
        for (int i = 0; i < 20; i++) yield return 0;
        var replaying = World.Get<CutscenePlayer>(findByName("Director")).IsPlaying;
        Input.SimulateKeyPress(Keys.Space);
        for (int i = 0; i < 3; i++) yield return 0;
        check(replaying && !World.Get<CutscenePlayer>(findByName("Director")).IsPlaying && demoField("Finished") == 2,
              "[cutscene-samples-play] R replays and Space skips to the end (CutsceneDemo)");
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;
        // v5.0 : 見本の Opening に 3D の音が入ったので、次の区画 (audio。開いているシーンで再生する) のために showcase に戻す
        _app.OpenScene(_app.Database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
    }

    // 撮影用 : 見本を再生して、そのフレームで一時停止して待つ
    private IEnumerable<int> cutsceneSamplesView()
    {
        CutsceneSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(CutsceneSamples.ScenePath));
        _app.ProfilerWindows.ShowOverview = false;
        _app.CloseToolWindowsForTest();
        yield return 0;
        var frame = int.TryParse(Environment.GetEnvironmentVariable("CUTSCENE_SAMPLES_VIEW_FRAME"), out var f) ? f : 200;
        Time.CaptureDeltaTime = 1f / 30f;
        _app.TogglePlay();
        for (int i = 0; i <= frame; i++) yield return 0;
        _app.TogglePause();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 20) yield return 0;
        _app.TogglePause();
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
    }
}
