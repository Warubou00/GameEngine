using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// 確認用 (v3.1) : カットシーンのイベントを数える (エディターの中だけ。[GameSystem] を付けず、確認の間だけ AddSystem する)
internal struct CutsceneProbe : IComponent
{
    public int Events;
    public int Starts;
    public int Finished;
    public string? Last;
    public string? LastArgument;
    public int LastFrame;
}

internal sealed class CutsceneProbeSystem : Behaviour<CutsceneProbe>
{
    public readonly List<string> Log = new();

    protected override void OnCutsceneEvent(ref CutsceneProbe data, in CutsceneEvent e)
    {
        data.Events++;
        if (e.Name == "start") data.Starts++;
        data.Last = e.Name;
        data.LastArgument = e.Argument;
        data.LastFrame = e.Frame;
        Log.Add($"{e.Name}@{e.Frame}");
    }

    protected override void OnCutsceneFinished(ref CutsceneProbe data, Cutscene cutscene)
    {
        data.Finished++;
        Log.Add("finished");
    }
}

// ==========================================================================
// v3.1 CS1 の確認 (--editor-test-section cutscene) : カットシーン (実行時)
//   1. データ : 曲線 (Constant / Linear / Cubic / Auto、cursor と二分探索が同じ) / オイラー角の往復 / JSON の往復 / 違う形・新しい版を断る
//   2. アセット : .cutscene.json の種類 / 同じパスは同じインスタンス / 外で書き換えたら読み直し (Version が上がる)
//   3. 再生 : PlayOnStart / Transform / Property (Bindings で差し替えた Runtime の役) / Activation (名前で結ぶ) / Animation /
//            Event (役 / 全体) / CameraCut / Audio / Pause / Seek (イベント無し) / 最後 → OnCutsceneFinished + RestoreOnStop /
//            Loop / Skip / コードで作ったカットシーン + Bind / 外すと音が止まる / 再生を止めると何も残らない
//   cutscene-bench : 動かす物 1000 / 5000 (Transform) + Property 200 の CPU 時間、大きいカットシーンの JSON の大きさと読み書きの時間
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string CutsceneTestFolder = "Assets/_EditorTestCutscene";

    private IEnumerable<int> cutscenes()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;

        // ---------- 1. データ ----------
        var linear = new CutsceneCurve().AddKey(0, 0, CutsceneInterpolation.Linear).AddKey(10, 10, CutsceneInterpolation.Linear);
        var constant = new CutsceneCurve().AddKey(0, 1, CutsceneInterpolation.Constant).AddKey(10, 5);
        var cubic = new CutsceneCurve().AddKey(new CutsceneCurveKey(0, 0, CutsceneInterpolation.Cubic)).AddKey(new CutsceneCurveKey(10, 10, CutsceneInterpolation.Cubic));
        var auto = new CutsceneCurve().AddKey(0, 0).AddKey(10, 10).AddKey(20, 20);
        var peak = new CutsceneCurve().AddKey(0, 0).AddKey(10, 10).AddKey(20, 0);
        check(MathF.Abs(linear.Evaluate(5) - 5) < 1e-5f && linear.Evaluate(-3) == 0 && linear.Evaluate(99) == 10 &&
              constant.Evaluate(9.9f) == 1 && constant.Evaluate(10) == 5,
              "[cutscene] curve : Linear / Constant / before the first key / after the last key");
        check(MathF.Abs(cubic.Evaluate(5) - 5) < 1e-5f && MathF.Abs(cubic.Evaluate(2.5f) - 1.5625f) < 1e-4f,
              $"[cutscene] curve : Cubic with flat tangents ({cubic.Evaluate(2.5f):F4})");
        check(MathF.Abs(auto.Evaluate(15) - 16.25f) < 1e-4f && MathF.Abs(peak.Evaluate(10) - 10) < 1e-5f && peak.Evaluate(5) <= 10 && peak.Evaluate(15) <= 10,
              $"[cutscene] curve : Auto (smooth through the middle key {auto.Evaluate(15):F2}, no overshoot at a peak)");
        var random = new Random(31);
        var big = new CutsceneCurve();
        for (int i = 0; i < 500; i++) big.AddKey(i * 3 + random.Next(3), (float)random.NextDouble() * 100, (CutsceneInterpolation)random.Next(4));
        int cursor = -1, mismatches = 0;
        float f = 0;
        for (int i = 0; i < 3000; i++)
        {
            f = i % 50 == 0 ? (float)random.NextDouble() * 1600 - 50 : f + (float)random.NextDouble() * 2 - 0.4f;   // 進む / たまに飛ぶ / 少し戻る
            if (MathF.Abs(big.Evaluate(f, ref cursor) - big.Evaluate(f)) > 1e-4f) mismatches++;
        }
        check(mismatches == 0, $"[cutscene] curve : evaluating with a cursor = binary search (3000 frames, {mismatches} mismatches)");
        var edit = new CutsceneCurve().AddKey(0, 1).AddKey(10, 2).AddKey(20, 3);
        edit.AddKey(10, 5);
        var removed = edit.RemoveKey(0);
        edit.SetKey(0, new CutsceneCurveKey(30, 7));   // 10 のキーを 30 へ
        check(edit.Count == 2 && removed && edit[0].Frame == 20 && edit[1].Frame == 30 && edit[1].Value == 7 && !edit.RemoveKey(99),
              "[cutscene] curve : replace the same frame / remove / move a key keeps the order");
        int eulerBad = 0;
        for (int i = 0; i < 200; i++)
        {
            var e = new Vector3((float)random.NextDouble() * 178 - 89, (float)random.NextDouble() * 360 - 180, (float)random.NextDouble() * 360 - 180);
            var q = CutsceneMath.FromEulerDegrees(e);
            var back = CutsceneMath.FromEulerDegrees(CutsceneMath.ToEulerDegrees(q));
            if (MathF.Abs(Quaternion.Dot(q, back)) < 0.99999f) eulerBad++;
        }
        check(eulerBad == 0, $"[cutscene] Euler angles <-> rotation round trip (200, {eulerBad} bad)");

        var full = buildFullCutscene(Guid.NewGuid(), Guid.NewGuid());
        var json = full.ToJson();
        var copy = Cutscene.FromJson(json);
        check(copy.ToJson() == json && copy.Bindings.Count == full.Bindings.Count && copy.Tracks.Count == full.Tracks.Count &&
              copy.Bindings[0].Tracks[0] is CutsceneTransformTrack { HasPosition: true, HasRotation: true, HasScale: false } &&
              copy.Bindings.SelectMany(b => b.Tracks).Any(t => t.Muted) &&
              copy.Tracks.OfType<CutsceneEventTrack>().Single().Keys.Select(k => k.Name).SequenceEqual(new[] { "start", "same-a", "same-b", "mid", "late" }),
              $"[cutscene] JSON round trip (all track kinds, {json.Length / 1024.0:F1} KB, events at the same frame keep their order)");
        bool wrongFormat = false, newer = false;
        try { Cutscene.FromJson("{\"format\":\"Other\"}"); } catch (InvalidDataException) { wrongFormat = true; }
        try { Cutscene.FromJson("{\"format\":\"GameEngineCutscene\",\"version\":99}"); } catch (InvalidDataException) { newer = true; }
        check(wrongFormat && newer, "[cutscene] a different format / a newer version is rejected");
        var fit = new Cutscene(1);
        fit.AddEventTrack().AddKey(75, "x");
        fit.FitLength();
        check(fit.Length == 75 && new Cutscene(2.5f, 24).Length == 60, "[cutscene] Length from seconds / FitLength");

        // ---------- 2. アセット ----------
        Directory.CreateDirectory(database.FullPath(CutsceneTestFolder));
        var assetPath = $"{CutsceneTestFolder}/Test.cutscene.json";
        var asset = Cutscene.FromJson(json, assetPath);
        assets.SaveCutscene(asset);
        database.Refresh();
        yield return 0;
        var loaded = assets.LoadCutscene(assetPath);
        check(AssetDatabase.KindOf("a/b.cutscene.json") == AssetKind.Cutscene && database.Find(assetPath)?.Kind == AssetKind.Cutscene &&
              loaded == asset && loaded == assets.LoadCutscene(assetPath), "[cutscene] .cutscene.json is a Cutscene asset and the same path returns the same instance");
        var version = loaded.Version;
        var changedJson = json.Replace("\"length\": 60", "\"length\": 90");
        assets.NoteOwnWrite(database.FullPath(assetPath));
        File.WriteAllText(database.FullPath(assetPath), changedJson);
        check(assets.ReloadCutscene(assetPath) && loaded.Length == 90 && loaded.Version > version, $"[cutscene] reload replaces the contents of the same instance (length {loaded.Length})");

        // ---------- 3. 再生 ----------
        _app.Project.CreateFbxSamples();
        database.Refresh();
        var wave = assets.LoadAnimationClip($"{FbxSamples.Folder}/Arm_Wave.anm.fbx");
        string? wavPath = null;
        var media = Directory.EnumerateFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media"), "*.wav").FirstOrDefault();
        if (media != null && _app.Engine.Audio.Available)
        {
            wavPath = $"{CutsceneTestFolder}/beep.wav";
            File.Copy(media, database.FullPath(wavPath), true);
            database.Refresh();
        }

        Time.CaptureDeltaTime = 1f / 30f;
        var probes = new CutsceneProbeSystem();
        _app.TogglePlay();   // 作る物は再生を止めると消える
        _app.Engine.AddSystem(probes);
        Entity make(string name, Vector3 position)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(position));
            return e;
        }
        var mover = make("_CsMover", new Vector3(0, 50, 0));
        var lamp = make("_CsLamp", new Vector3(0, 52, 0));
        World.Add(lamp, new PointLight { Intensity = 1 });
        var toggle = make("_CsToggle", new Vector3(2, 52, 0));
        var actor = make("_CsActor", new Vector3(4, 52, 0));
        World.Add(actor, new Animator());
        World.Add(actor, new CutsceneProbe());
        var cam = make("_CsCam", new Vector3(0, 55, -10));
        World.Add(cam, new Camera { FieldOfView = 33 });
        World.SetActive(cam, false);   // 普段は写さないカメラ (カットの間だけ写す)
        var cs = buildFullCutscene(World.Get<EntityInfo>(mover).Id, World.Get<EntityInfo>(actor).Id, wavPath);
        cs.FindBinding("Cam")!.SceneObject = World.Get<EntityInfo>(cam).Id;
        cs.Bindings.SelectMany(b => b.Tracks).First(t => t.Muted).Muted = false;   // JSON の確認用に Mute した物を戻す
        cs.MarkChanged();
        var player = make("_CsPlayer", Vector3.Zero);
        World.Add(player, new CutsceneProbe());
        var component = new CutscenePlayer(cs) { RestoreOnStop = true };
        component.Bindings.Add(new CutsceneBindingOverride("Lamp", new GameObject(World, lamp)));
        World.Add(player, component);

        yield return 0;   // フレーム 0
        ref var pc = ref World.Get<CutscenePlayer>(player);
        check(pc.IsPlaying && pc.Frame == 0 && World.Get<Transform>(mover).Position == new Vector3(0, 50, 0) &&
              World.Get<CutsceneProbe>(player) is { Events: 1, Last: "start", LastFrame: 0 },
              $"[cutscene-play] PlayOnStart : frame 0 and the \"start\" event (log {string.Join(" ", probes.Log)})");
        for (int i = 0; i < 15; i++) yield return 0;   // フレーム 15
        var stats = _app.Engine.CutsceneStats;
        var mt = World.Get<Transform>(mover);
        var yaw = CutsceneMath.ToEulerDegrees(mt.Rotation).Y;
        check(MathF.Abs(mt.Position.X - 1.5f) < 1e-3f && MathF.Abs(yaw - 45) < 0.05f && World.Get<Transform>(mover).Matrix.Translation.X > 1.49f,
              $"[cutscene-play] Transform track (x {mt.Position.X:F3}, yaw {yaw:F2}, matrix updated)");
        check(MathF.Abs(World.Get<PointLight>(lamp).Intensity - 2.5f) < 1e-3f, $"[cutscene-play] Property track on a Runtime binding set by Bindings (PointLight.Intensity {World.Get<PointLight>(lamp).Intensity:F3})");
        check(World.IsActive(toggle), "[cutscene-play] Activation track (bound by name) : active inside the section");
        var an = World.Get<Animator>(actor);
        check(an.Clip == wave && !an.Playing && MathF.Abs(an.Time - (0.5f % wave.Duration)) < 1e-3f, $"[cutscene-play] Animation track drives Animator.Clip / Time ({an.Time:F3} s)");
        check(World.Get<CutsceneProbe>(actor) is { Last: "actor-hit", LastArgument: "x", LastFrame: 15 }, "[cutscene-play] an event on a binding goes to the bound object");
        check(stats.Camera == Entity.Null && stats.Playing == 1 && stats.Tracks >= 8, $"[cutscene-play] no camera cut yet ({stats.Tracks} tracks evaluated)");
        if (wavPath != null) check(stats.Voices == 1, $"[cutscene-play] Audio track plays the sound from frame 5 (voices {stats.Voices})");
        for (int i = 0; i < 10; i++) yield return 0;   // フレーム 25
        stats = _app.Engine.CutsceneStats;
        check(stats.Camera == cam && !World.IsActive(toggle), $"[cutscene-play] CameraCut uses the (inactive) camera / Activation turns it off after the section");
        check(_app.Engine.Graphics.CameraCount == 1 && _app.Engine.Graphics.GetCameraSettings(0).FieldOfView == 33,
              $"[cutscene-play] CameraSystem draws only the cut camera ({_app.Engine.Graphics.CameraCount} cameras, fov {_app.Engine.Graphics.GetCameraSettings(0).FieldOfView})");
        for (int i = 0; i < 10; i++) yield return 0;   // フレーム 35
        check(World.Get<CutsceneProbe>(player) is { Last: "mid", LastArgument: "42" } && MathF.Abs(World.Get<Transform>(mover).Position.X - 3) < 1e-4f &&
              _app.Engine.CutsceneStats.Camera == cam, "[cutscene-play] master event with an argument / values hold after the last key");
        // 一時停止 → 時間が進まない
        World.Get<CutscenePlayer>(player).Pause();
        yield return 0;
        var pausedAt = World.Get<CutscenePlayer>(player).Frame;
        for (int i = 0; i < 5; i++) yield return 0;
        check(World.Get<CutscenePlayer>(player) is { IsPaused: true, IsPlaying: true } p1 && p1.Frame == pausedAt && _app.Engine.CutsceneStats.Voices == 0,
              $"[cutscene-play] Pause stops the time and the sound (frame {pausedAt})");
        World.Get<CutscenePlayer>(player).Resume();
        // Seek : 飛ばした間のイベントは送らない
        var eventsBefore = World.Get<CutsceneProbe>(player).Events;
        World.Get<CutscenePlayer>(player).Seek(55f / 30f);
        yield return 0;
        check(MathF.Abs(World.Get<CutscenePlayer>(player).Frame - 55) < 1e-3f && World.Get<CutsceneProbe>(player).Events == eventsBefore,
              $"[cutscene-play] Seek jumps without sending the skipped events (frame {World.Get<CutscenePlayer>(player).Frame:F1})");
        for (int i = 0; i < 8; i++) yield return 0;   // 最後まで (60) + 余り
        var pp = World.Get<CutsceneProbe>(player);
        check(pp is { Finished: 1, Last: "late" } && !World.Get<CutscenePlayer>(player).IsPlaying, $"[cutscene-play] the last event and OnCutsceneFinished (log {string.Join(" ", probes.Log.TakeLast(3))})");
        check(World.Get<Transform>(mover).Position == new Vector3(0, 50, 0) && World.Get<Transform>(mover).Rotation == Quaternion.Identity &&
              World.Get<PointLight>(lamp).Intensity == 1 && World.IsActive(toggle) && World.Get<Animator>(actor) is { Clip: null, Playing: true },
              "[cutscene-play] RestoreOnStop puts Transform / Property / active / Animator back");
        yield return 0;
        stats = _app.Engine.CutsceneStats;
        check(stats.Camera == Entity.Null && stats.Voices == 0 && stats.Playing == 0, "[cutscene-play] after the end : the game camera again, no sound");

        // Loop (コンポーネントで上書き) : 最後から最初へ戻り、"start" がもう一度来る
        World.Get<CutscenePlayer>(player).Wrap = CutsceneWrapOverride.Loop;
        World.Get<CutscenePlayer>(player).Play();
        for (int i = 0; i < 70; i++) yield return 0;
        check(World.Get<CutscenePlayer>(player) is { IsPlaying: true } lp && lp.Frame < 15 && World.Get<CutsceneProbe>(player).Starts == 3,
              $"[cutscene-play] Loop wraps to the start and sends \"start\" again (starts {World.Get<CutsceneProbe>(player).Starts}, frame {World.Get<CutscenePlayer>(player).Frame:F0})");
        // Skip : 最後の値にして終わる (OnCutsceneFinished)。RestoreOnStop を切ると最後の値のまま
        World.Get<CutscenePlayer>(player).RestoreOnStop = false;
        World.Get<CutscenePlayer>(player).Skip();
        yield return 0;
        check(!World.Get<CutscenePlayer>(player).IsPlaying && World.Get<CutsceneProbe>(player).Finished == 2 && MathF.Abs(World.Get<Transform>(mover).Position.X - 3) < 1e-4f,
              "[cutscene-play] Skip finishes at the last values (RestoreOnStop off keeps them)");

        // コードで作るカットシーン + Bind (コンポーネントのコピーから呼んでも効く)
        var hero = make("_CsHero", new Vector3(0, 60, 0));
        var codePlayer = make("_CsCodePlayer", Vector3.Zero);
        World.Add(codePlayer, new CutscenePlayer { PlayOnStart = false });
        yield return 0;
        var code = new Cutscene(1f);
        code.AddBinding("Hero").AddTransformTrack().AddPositionKey(0, new Vector3(0, 60, 0), CutsceneInterpolation.Linear).AddPositionKey(30, new Vector3(0, 66, 0), CutsceneInterpolation.Linear);
        var copyOfPlayer = World.Get<CutscenePlayer>(codePlayer);   // コピー
        copyOfPlayer.Bind("Hero", new GameObject(World, hero));
        copyOfPlayer.Play(code);
        for (int i = 0; i < 16; i++) yield return 0;
        check(World.Get<CutscenePlayer>(codePlayer).IsPlaying && World.Get<CutscenePlayer>(codePlayer).BoundEntity("Hero") == hero &&
              MathF.Abs(World.Get<Transform>(hero).Position.Y - 63) < 0.21f,
              $"[cutscene-play] a cutscene made in code + Bind / Play from a copy of the component (y {World.Get<Transform>(hero).Position.Y:F2})");
        // 結び直し : 別の物を Bind すると次のフレームからそちらを動かす
        var hero2 = make("_CsHero2", new Vector3(5, 60, 0));
        World.Get<CutscenePlayer>(codePlayer).Bind("Hero", new GameObject(World, hero2));
        yield return 0; yield return 0;
        check(World.Get<CutscenePlayer>(codePlayer).BoundEntity("Hero") == hero2 && World.Get<Transform>(hero2).Position.Y > 63, "[cutscene-play] Bind while playing rebinds");
        // 音が鳴っている最中に CutscenePlayer を外す → 止まる
        if (wavPath != null)
        {
            World.Get<CutscenePlayer>(player).Wrap = CutsceneWrapOverride.Asset;
            World.Get<CutscenePlayer>(player).Play();
            for (int i = 0; i < 10; i++) yield return 0;
            var playingVoices = _app.Engine.CutsceneStats.Voices;
            World.Remove<CutscenePlayer>(player);
            yield return 0;
            check(playingVoices == 1 && _app.Engine.CutsceneStats.Voices == 0, "[cutscene-play] removing the CutscenePlayer stops its sound");
        }
        // 無効な CutscenePlayer は止まる
        World.Get<CutscenePlayer>(codePlayer).Play(code);
        yield return 0; yield return 0;
        World.SetActive(codePlayer, false);
        yield return 0;
        var frozen = World.Get<CutscenePlayer>(codePlayer).Frame;
        for (int i = 0; i < 4; i++) yield return 0;
        check(World.Get<CutscenePlayer>(codePlayer).Frame == frozen, "[cutscene-play] an inactive player does not advance");

        _app.Engine.RemoveSystems(new object[] { probes });
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;
        check(findByName("_CsMover") == Entity.Null && _app.Engine.CutsceneStats.Players == 0, "[cutscene-play] stopping play leaves nothing behind");

        // 片付け
        Directory.Delete(database.FullPath(CutsceneTestFolder), true);
        if (File.Exists(database.FullPath(CutsceneTestFolder) + ".meta")) File.Delete(database.FullPath(CutsceneTestFolder) + ".meta");
        database.Refresh();
    }

    // 全部の種類のトラックを持つカットシーン (30 fps / 60 フレーム)
    private static Cutscene buildFullCutscene(Guid moverId, Guid actorId, string? sound = null)
    {
        var cs = new Cutscene(2f, 30);
        var mover = cs.AddBinding("Mover", CutsceneBindingKind.Scene);
        mover.SceneObject = moverId;
        mover.AddTransformTrack()
             .AddPositionKey(0, new Vector3(0, 50, 0), CutsceneInterpolation.Linear).AddPositionKey(30, new Vector3(3, 50, 0), CutsceneInterpolation.Linear)
             .AddRotationKey(0, Vector3.Zero, CutsceneInterpolation.Linear).AddRotationKey(30, new Vector3(0, 90, 0), CutsceneInterpolation.Linear);
        mover.AddTransformTrack("Muted").Muted = true;
        cs.AddBinding("Lamp").AddPropertyTrack<PointLight>("Intensity").AddKey(0, 1f, CutsceneInterpolation.Linear).AddKey(30, 4f, CutsceneInterpolation.Linear);
        var toggle = cs.AddBinding("Toggle", CutsceneBindingKind.Scene);
        toggle.ObjectName = "_CsToggle";
        toggle.AddActivationTrack().AddSection(10, 20);
        var actor = cs.AddBinding("Actor", CutsceneBindingKind.Scene);
        actor.SceneObject = actorId;
        actor.AddAnimationTrack().AddSection(0, 60, $"{FbxSamples.Folder}/Arm_Wave.anm.fbx");
        actor.AddEventTrack().AddKey(15, "actor-hit", "x");
        cs.AddBinding("Cam", CutsceneBindingKind.Scene);
        var events = cs.AddEventTrack();
        events.AddKey(59, "late").AddKey(30, "mid", "42").AddKey(0, "start").AddKey(20, "same-a").AddKey(20, "same-b");
        cs.AddCameraCutTrack().AddSection(20, 40, "Cam");
        cs.AddAudioTrack().AddSection(5, 60, sound ?? "", 0);
        return cs;
    }

    // ==========================================================================
    // v3.2 CS2 の確認 (cutscene の区画に入る) : bin (.cutscene.bin)
    //   Lossless の往復 (JSON が同じ) / Default の間引き (誤差が許容値以下、キーが減る) / Compact (16 bit) / 塊 / 書き換え・壊れた物を断る /
    //   AssetManager が .json の無い所で隣の .bin を読む / Build Game (--editor-test-section cutscene-build)
    // ==========================================================================
    private IEnumerable<int> cutsceneBinary()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;

        // いろいろ入ったカットシーン : 長さ 40 秒 (塊 4 つ) / 負のフレーム / Cubic の接線 / 補い方が混ざった曲線 / 細かい曲線 (毎フレームのキー)
        var cs = buildFullCutscene(Guid.NewGuid(), Guid.NewGuid());
        cs.Length = 1200;
        var dense = cs.AddBinding("Dense").AddTransformTrack();
        for (int f = 0; f <= 1200; f++)
        {
            var t = f / 30f;
            dense.AddPositionKey(f, new Vector3(MathF.Sin(t) * 3, t * 0.5f, 2), CutsceneInterpolation.Linear);   // 直線 (Z) は間引ける / sin は少し残る
            dense.AddRotationKey(f, new Vector3(0, t * 45, 0), CutsceneInterpolation.Linear);
        }
        dense.Scale[0].AddKey(new CutsceneCurveKey(-15, 1, CutsceneInterpolation.Cubic, 0.1f, -0.2f)).AddKey(new CutsceneCurveKey(300, 2, CutsceneInterpolation.Cubic, 0.05f, 0))
                      .AddKey(500, 2, CutsceneInterpolation.Constant).AddKey(900, 1, CutsceneInterpolation.Linear);
        cs.AddBinding("Prop").AddPropertyTrack<PointLight>("CastShadows").AddKey(0, true).AddKey(100, false);
        cs.MarkChanged();
        var json = cs.ToJson();

        var lossless = cs.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Lossless }, out var ls);
        var back = Cutscene.Decode(lossless);
        // 1200 フレーム / 塊 300 フレーム → 0-299 / 300-599 / 600-899 / 900-1199 / 1200 の 5 つ
        check(CutsceneBinary.IsBinary(lossless) && back.ToJson() == json && ls.KeysIn == ls.KeysOut && ls.Chunks == 5,
              $"[cutscene-bin] Lossless round trip gives the same JSON (same {back.ToJson() == json}, {json.Length / 1024} KB JSON -> {lossless.Length / 1024} KB, {ls.Chunks} chunks, {ls.KeysIn} keys)");

        float worst(Cutscene a, Cutscene b)
        {
            float max = 0;
            var ca = a.Bindings.SelectMany(x => x.Tracks).OfType<CutsceneTransformTrack>().SelectMany(t => t.Position.Concat(t.Rotation).Concat(t.Scale)).ToList();
            var cb = b.Bindings.SelectMany(x => x.Tracks).OfType<CutsceneTransformTrack>().SelectMany(t => t.Position.Concat(t.Rotation).Concat(t.Scale)).ToList();
            for (int i = 0; i < ca.Count; i++)
            {
                if (ca[i].IsEmpty != cb[i].IsEmpty) return float.MaxValue;
                for (float f = -20; f <= 1210; f += 0.5f) max = MathF.Max(max, MathF.Abs(ca[i].Evaluate(f) - cb[i].Evaluate(f)));
            }
            return max;
        }
        var def = cs.Encode(new CutsceneEncodeOptions(), out var ds);
        var defBack = Cutscene.Decode(def);
        var defError = worst(cs, defBack);
        var denseBack = defBack.FindBinding("Dense")!.FindTrack<CutsceneTransformTrack>();
        check(defError <= 0.01f + 1e-5f && ds.KeysOut < ds.KeysIn / 2 && denseBack.Position[2].Count == 1 && denseBack.Position[1].Count <= 2 && def.Length < lossless.Length,
              $"[cutscene-bin] Default drops keys within the tolerance (keys {ds.KeysIn} -> {ds.KeysOut}, max error {defError:G3}, {lossless.Length / 1024} -> {def.Length / 1024} KB, straight Y {denseBack.Position[1].Count} keys)");
        check(defBack.FindBinding("Prop")!.FindTrack<CutscenePropertyTrack>().Channels[0].Count == 2 && defBack.FindBinding("Dense")!.FindTrack<CutsceneTransformTrack>().Scale[0].Count == 4,
              "[cutscene-bin] step values (bool) and Cubic / Constant keys that change the curve are kept");
        var compact = cs.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Compact }, out var cps);
        var cpError = worst(cs, Cutscene.Decode(compact));
        check(compact.Length < def.Length && cpError <= cps.MaxError + 0.01f + 1e-4f,
              $"[cutscene-bin] Compact (16-bit values) is smaller ({def.Length / 1024} -> {compact.Length / 1024} KB, max error {cpError:G3})");
        var again = cs.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Lossless });
        check(!again.SequenceEqual(lossless) && Cutscene.Decode(again).ToJson() == json, "[cutscene-bin] every encode uses a new salt (bytes differ, contents are the same)");
        bool refused(byte[] data) { try { Cutscene.Decode(data); return false; } catch (InvalidDataException) { return true; } }
        var tampered = (byte[])def.Clone(); tampered[^3] ^= 0x10;
        var header = (byte[])def.Clone(); header[30] ^= 0x01;
        check(refused(tampered) && refused(header) && refused(def[..(def.Length - 5)]) && refused(new byte[10]) && !CutsceneBinary.IsBinary(System.Text.Encoding.UTF8.GetBytes(json)),
              "[cutscene-bin] a modified / truncated / foreign file is refused");
        check(Cutscene.FromBytes(System.Text.Encoding.UTF8.GetBytes(json)).ToJson() == json && Cutscene.FromBytes(def).Bindings.Count == cs.Bindings.Count, "[cutscene-bin] FromBytes reads JSON or binary");
        var empty = Cutscene.Decode(new Cutscene().Encode());
        check(empty.Bindings.Count == 0 && empty.Length == 0, "[cutscene-bin] an empty cutscene");

        // 速さ (大きい物 : 役 500 × Transform 60 キー)
        var large = new Cutscene(60, 30);
        var rnd = new Random(5);
        for (int i = 0; i < 500; i++)
        {
            var t = large.AddBinding($"Actor{i}").AddTransformTrack();
            for (int k = 0; k < 60; k++)
            {
                t.AddPositionKey(k * 30, new Vector3((float)rnd.NextDouble() * 10, (float)rnd.NextDouble() * 10, (float)rnd.NextDouble() * 10));
                t.AddRotationKey(k * 30, new Vector3(0, (float)rnd.NextDouble() * 360, 0));
            }
        }
        var largeJson = large.ToJson();
        var sw = Stopwatch.StartNew();
        var largeBin = large.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Lossless });
        var encodeMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var largeBack = Cutscene.Decode(largeBin);
        var decodeMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        Cutscene.FromJson(largeJson);
        var jsonMs = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"[Test] cutscene-bin large : 180000 keys, JSON {largeJson.Length / 1024.0 / 1024.0:F2} MB read {jsonMs:F0} ms / bin {largeBin.Length / 1024.0 / 1024.0:F2} MB encode {encodeMs:F0} ms decode {decodeMs:F0} ms");
        check(largeBack.Bindings.Count == 500 && largeBin.Length * 4 < largeJson.Length, $"[cutscene-bin] large : bin is {100.0 * largeBin.Length / largeJson.Length:F0} % of JSON, decode {decodeMs:F0} ms (JSON {jsonMs:F0} ms)");
        yield return 0;

        // アセット : .json が無く .bin だけがある (書き出したゲーム)
        Directory.CreateDirectory(database.FullPath(CutsceneTestFolder));
        var jsonPath = $"{CutsceneTestFolder}/FromBin.cutscene.json";
        var binPath = CutsceneBinary.BinaryPathOf(jsonPath);
        File.WriteAllBytes(database.FullPath(binPath), def);
        database.Refresh();
        yield return 0;
        var fromBin = assets.LoadCutscene(jsonPath);
        check(database.Find(binPath)?.Kind == AssetKind.Cutscene && fromBin == assets.LoadCutscene(binPath) && fromBin.Path == jsonPath && fromBin.Bindings.Count == cs.Bindings.Count,
              "[cutscene-bin] AssetManager reads the .cutscene.bin next to a missing .cutscene.json (same instance for both paths)");
        var version = fromBin.Version;
        cs.Length = 900;
        assets.NoteOwnWrite(database.FullPath(binPath));
        File.WriteAllBytes(database.FullPath(binPath), cs.Encode());
        check(assets.ReloadCutscene(binPath) && fromBin.Length == 900 && fromBin.Version > version, "[cutscene-bin] reloading a .cutscene.bin replaces the same instance");
        File.WriteAllBytes(database.FullPath(binPath), tampered);
        check(!assets.ReloadCutscene(binPath) && fromBin.Length == 900, "[cutscene-bin] a modified .cutscene.bin is not loaded (the previous contents stay)");
        Directory.Delete(database.FullPath(CutsceneTestFolder), true);
        if (File.Exists(database.FullPath(CutsceneTestFolder) + ".meta")) File.Delete(database.FullPath(CutsceneTestFolder) + ".meta");
        database.Refresh();
        yield return 0;
    }

    // Build Game : シーンの CutscenePlayer が使うカットシーンが .cutscene.bin で入り、書き出したゲームが読める (--editor-test-section cutscene-build)
    private IEnumerable<int> cutsceneBuild()
    {
        var database = _app.Database;
        Directory.CreateDirectory(database.FullPath(CutsceneTestFolder));
        var csPath = $"{CutsceneTestFolder}/Build.cutscene.json";
        var scenePath = $"{CutsceneTestFolder}/cutscene_build.scene.json";
        var cs = new Cutscene(csPath) { FrameRate = 30, Length = 60 };
        var t = cs.AddBinding("Box", CutsceneBindingKind.Scene);
        t.ObjectName = "CutsceneBox";
        var track = t.AddTransformTrack();
        for (int f = 0; f <= 60; f++) track.AddPositionKey(f, new Vector3(0, f * 0.05f, 5), CutsceneInterpolation.Linear);   // 直線 : 2 キーに間引ける
        cs.AddEventTrack().AddKey(30, "half");
        _app.Engine.Assets.SaveCutscene(cs);
        var box = World.CreateEntity("CutsceneBox");
        World.Add(box, new Transform(new Vector3(0, 0, 5)));
        var director = World.CreateEntity("CutsceneDirector");
        World.Add(director, new CutscenePlayer(_app.Engine.Assets.LoadCutscene(csPath)));
        File.WriteAllText(database.FullPath(scenePath), SceneSerializer.Save(World, new List<Entity> { box, director }));
        World.DestroyEntity(box);
        World.DestroyEntity(director);
        database.Refresh();
        yield return 0;

        var builder = _app.BuildWindow.Builder;
        var buildFolder = Path.Combine(Path.GetTempPath(), "ge_editor_test_build_cutscene");
        if (Directory.Exists(buildFolder)) Directory.Delete(buildFolder, true);
        var settings = new BuildSettings
        {
            ProductName = "Cutscene Test", Width = 640, Height = 360, VSync = false, OutputFolder = buildFolder,
            IncludeDotnet = false, PackAssets = false, Scenes = { scenePath },
        };
        var dependencies = builder.CollectAssets(settings);
        check(dependencies.Assets.Contains(csPath), "[cutscene-build] the cutscene used by the scene is a dependency");
        var task = Task.Run(() => builder.Build(settings, dependencies));
        while (!task.IsCompleted) yield return 0;
        var build = task.Result;
        check(build.Ok, $"[cutscene-build] build ({(build.Ok ? $"{build.TotalMs / 1000:F1} s" : build.Error)})");
        if (build.Ok)
        {
            var folder = Path.Combine(buildFolder, "Data", CutsceneTestFolder.Replace('/', Path.DirectorySeparatorChar));
            var files = Directory.EnumerateFiles(folder).Select(Path.GetFileName).ToList();
            var bin = Path.Combine(folder, "Build.cutscene.bin");
            check(files.Contains("Build.cutscene.bin") && files.Contains("Build.cutscene.bin.meta") && !files.Contains("Build.cutscene.json") &&
                  build.CutsceneCount == 1 && build.CutsceneBinaryBytes * 5 < build.CutsceneJsonBytes,
                  $"[cutscene-build] written as .cutscene.bin with its .meta ({build.CutsceneJsonBytes} -> {build.CutsceneBinaryBytes} bytes)");
            var built = Cutscene.Decode(File.ReadAllBytes(bin));
            check(built.Bindings[0].FindTrack<CutsceneTransformTrack>().Position[1].Count == 2, "[cutscene-build] Default quality dropped the keys of the straight line");

            string run()
            {
                var info = new System.Diagnostics.ProcessStartInfo(build.ExePath) { UseShellExecute = false };
                foreach (var argument in new[] { "--capture-dt", (1.0f / 60).ToString("R", System.Globalization.CultureInfo.InvariantCulture), "--frames", "30" }) info.ArgumentList.Add(argument);
                using var player = System.Diagnostics.Process.Start(info)!;
                if (!player.WaitForExit(60000)) player.Kill();
                var log = Path.Combine(buildFolder, "Player.log");
                return File.Exists(log) ? File.ReadAllText(log) : "";
            }
            var playerTask = Task.Run(run);
            while (!playerTask.IsCompleted) yield return 0;
            var playerLog = playerTask.Result;
            var ok = playerLog.Length > 0 && !playerLog.Contains("Failed to load cutscene") && !playerLog.Contains("[Cutscene]") && !playerLog.Contains("binary file") &&
                     !playerLog.Contains("[Error]") && playerLog.Contains("cutscene_build.scene.json (Single) : 2 entities") &&
                     playerLog.Split('\n').Where(l => l.StartsWith("[Scene]")).All(l => l.Contains("Loaded"));   // シーンの警告 (読めないアセット) が無い
            check(ok, "[cutscene-build] the built game loads the scene with the .cutscene.bin (no cutscene errors in Player.log)");
            if (!ok) Console.WriteLine(playerLog);
            Directory.Delete(buildFolder, true);
        }
        Directory.Delete(database.FullPath(CutsceneTestFolder), true);
        if (File.Exists(database.FullPath(CutsceneTestFolder) + ".meta")) File.Delete(database.FullPath(CutsceneTestFolder) + ".meta");
        database.Refresh();
    }

    private IEnumerable<int> cutsceneBench()
    {
        Time.CaptureDeltaTime = 1f / 60f;
        _app.TogglePlay();
        yield return 0;
        foreach (var (count, properties) in new[] { (1000, 0), (1000, 200), (5000, 0) })
        {
            var cs = new Cutscene(10, 30) { Wrap = CutsceneWrapMode.Loop };
            var list = new List<Entity>();
            for (int i = 0; i < count; i++)
            {
                var e = World.CreateEntity("_CsBench");
                World.Add(e, new Transform(new Vector3(i % 100, 100 + i / 100, 0)));
                list.Add(e);
                var b = cs.AddBinding($"B{i}");
                var t = b.AddTransformTrack();
                for (int k = 0; k <= 4; k++)
                {
                    t.AddPositionKey(k * 75, new Vector3(i % 100, 100 + i / 100 + k % 2, 0));
                    t.AddRotationKey(k * 75, new Vector3(0, k * 90, 0));
                }
                if (i < properties)
                {
                    World.Add(e, new PointLight { Intensity = 0 });
                    b.AddPropertyTrack<PointLight>("Intensity").AddKey(0, 0f).AddKey(150, 1f).AddKey(300, 0f);
                }
            }
            var player = World.CreateEntity("_CsBenchPlayer");
            var pc = new CutscenePlayer(cs);
            for (int i = 0; i < count; i++) pc.Bindings.Add(new CutsceneBindingOverride($"B{i}", new GameObject(World, list[i])));
            World.Add(player, pc);
            for (int i = 0; i < 30; i++) yield return 0;
            var samples = new List<double>();
            for (int i = 0; i < 120; i++)
            {
                yield return 0;
                samples.Add(_app.Engine.CutsceneStats.Milliseconds);
            }
            samples.Sort();
            var s = _app.Engine.CutsceneStats;
            Console.WriteLine($"[Test] cutscene-bench {count} transform tracks + {properties} property tracks : median {samples[samples.Count / 2]:F3} ms, max {samples[^1]:F3} ms, values written {s.ValuesWritten}");
            check(s.Tracks == count + properties && s.ValuesWritten >= count, $"[cutscene-bench] {count} bindings + {properties} properties evaluated ({s.Tracks} tracks)");
            World.DestroyEntity(player);
            foreach (var e in list) World.DestroyEntity(e);
            for (int i = 0; i < 3; i++) yield return 0;
        }
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;

        // 大きいカットシーンの JSON : 役 500 × Transform (キー 60 × 6 曲線) = 18 万キー
        var large = new Cutscene(60, 30);
        var rnd = new Random(5);
        for (int i = 0; i < 500; i++)
        {
            var t = large.AddBinding($"Actor{i}").AddTransformTrack();
            for (int k = 0; k < 60; k++)
            {
                t.AddPositionKey(k * 30, new Vector3((float)rnd.NextDouble() * 10, (float)rnd.NextDouble() * 10, (float)rnd.NextDouble() * 10));
                t.AddRotationKey(k * 30, new Vector3(0, (float)rnd.NextDouble() * 360, 0));
            }
        }
        var sw = Stopwatch.StartNew();
        var json = large.ToJson();
        var writeMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        var back = Cutscene.FromJson(json);
        var readMs = sw.Elapsed.TotalMilliseconds;
        Console.WriteLine($"[Test] cutscene-bench JSON : 180000 keys, {json.Length / 1024.0 / 1024.0:F2} MB, write {writeMs:F1} ms, read {readMs:F1} ms");
        check(back.Bindings.Count == 500, "[cutscene-bench] large JSON round trip");
        yield return 0;
    }
}
