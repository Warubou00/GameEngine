using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v3.4 CS4 の確認 (--editor-test-section cutscene-cs4。全体の確認にも入る)
//   1. JSON / bin : Spawn の役 (プレハブ) / ショット / SpriteAnimation / Fade / Subtitle の往復
//   2. Animator.CrossFade (再生中に重みが下がって終わる)
//   3. 再生 : Animation の区間の重なり = クロスフェード (骨の姿勢 = 2 つの Clip を混ぜた物) / ショット (中の時間・イベント・カメラが親より強い) /
//            Spawn (プレハブから出し、終わると消す) / SpriteAnimation (時間を書く) / Fade・Subtitle (UI に出す / 終わると消す)
//   4. LoadCutsceneAsync / 5. 窓 : 新しいトラック / Spawn の役 / Fade のキー / 曲線エディター (接線) / 確認で Spawn した物は閉じると消える
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> cutsceneCs4()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        _app.CloseToolWindowsForTest();
        Directory.CreateDirectory(database.FullPath(CutsceneTestFolder));
        _app.Project.CreateFbxSamples();
        SpriteSamples.Write(database);
        File.Copy(database.FullPath($"{FbxSamples.Folder}/Arm_Wave.anm.fbx"), database.FullPath($"{CutsceneTestFolder}/Arm_Wave2.anm.fbx"), true);
        database.Refresh();
        yield return 0;
        // Spawn に使うプレハブ (自分で消えない物。見本の Bullet はスクリプトで自分を消す)
        var Prefab = $"{CutsceneTestFolder}/Thing.prefab.json";
        var source = World.CreateEntity("_Cs4Thing");
        World.Add(source, new Transform(Vector3.Zero));
        File.WriteAllText(database.FullPath(Prefab), SceneSerializer.Save(World, new List<Entity> { source }));
        World.DestroyEntity(source);
        database.Refresh();
        var wavePath = $"{FbxSamples.Folder}/Arm_Wave.anm.fbx";
        var wave2Path = $"{CutsceneTestFolder}/Arm_Wave2.anm.fbx";
        var runnerPath = $"{SpriteSamples.Folder}/Runner.spriteanim.json";

        // ---------- 1. JSON / bin ----------
        var shotPath = $"{CutsceneTestFolder}/Shot.cutscene.json";
        var shot = new Cutscene(shotPath) { FrameRate = 30, Length = 60 };
        var sm = shot.AddBinding("Mover", CutsceneBindingKind.Scene);
        sm.ObjectName = "_Cs4Mover";
        sm.AddTransformTrack().AddPositionKey(0, new Vector3(0, 30, 0), CutsceneInterpolation.Linear).AddPositionKey(60, new Vector3(6, 30, 0), CutsceneInterpolation.Linear);
        shot.AddBinding("ShotCam", CutsceneBindingKind.Scene).ObjectName = "_Cs4ShotCam";
        shot.AddCameraCutTrack().AddSection(0, 60, "ShotCam");
        shot.AddEventTrack().AddKey(5, "shot-event", "s");
        assets.SaveCutscene(shot);

        var mainPath = $"{CutsceneTestFolder}/Main.cutscene.json";
        var cs = new Cutscene(mainPath) { FrameRate = 30, Length = 120 };
        var arm = cs.AddBinding("Arm", CutsceneBindingKind.Scene);
        arm.ObjectName = "_Cs4Arm";
        arm.AddAnimationTrack().AddSection(0, 60, wavePath).AddSection(40, 100, wave2Path);
        var spawn = cs.AddSpawnBinding("_Cs4Spawned", Prefab);
        spawn.AddTransformTrack().AddPositionKey(0, new Vector3(0, 35, 0), CutsceneInterpolation.Linear).AddPositionKey(120, new Vector3(12, 35, 0), CutsceneInterpolation.Linear);
        var sprite = cs.AddBinding("Sprite", CutsceneBindingKind.Scene);
        sprite.ObjectName = "_Cs4Sprite";
        sprite.AddSpriteAnimationTrack().AddSection(0, 90, runnerPath);
        cs.AddBinding("MainCam", CutsceneBindingKind.Scene).ObjectName = "_Cs4MainCam";
        cs.AddCameraCutTrack().AddSection(0, 120, "MainCam");
        cs.AddSubCutsceneTrack().AddSection(30, 90, shotPath);
        cs.AddFadeTrack().AddKey(0, 0f).AddKey(30, 1f).AddKey(60, new Vector4(1, 1, 1, 0.5f));
        cs.AddSubtitleTrack().AddSection(10, 40, "Hello cutscene");
        var json = cs.ToJson();
        var back = Cutscene.FromJson(json);
        var bin = Cutscene.Decode(cs.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Lossless }));
        check(back.ToJson() == json && bin.ToJson() == json && back.FindBinding("_Cs4Spawned") is { Kind: CutsceneBindingKind.Spawn } sb && sb.Prefab == Prefab &&
              back.Tracks.OfType<CutsceneSubCutsceneTrack>().Single().Sections[0].Cutscene == shotPath && back.Tracks.OfType<CutsceneFadeTrack>().Single().Color[3].Count == 3,
              "[cutscene-cs4] JSON / bin (format 2) round trip with spawn / shots / sprite / fade / subtitle");
        assets.SaveCutscene(cs);
        database.Refresh();

        // ---------- 2. Animator.CrossFade ----------
        var wave = assets.LoadAnimationClip(wavePath);
        var wave2 = assets.LoadAnimationClip(wave2Path);
        Time.CaptureDeltaTime = 1f / 30f;
        _app.TogglePlay();
        var armRoot = _app.CreateAnimated(database.Find($"{FbxSamples.Folder}/Arm.skl.fbx")!, new Vector3(30, 0, 0), Entity.Null);
        World.SetName(armRoot, "_Cs4Arm");
        yield return 0;
        ref var an = ref World.Get<Animator>(armRoot);
        an.Clip = wave;
        an.Playing = true;
        an.CrossFade(wave2, 0.5f);
        check(World.Get<Animator>(armRoot) is { IsCrossFading: true, CrossFadeWeight: 1 } a0 && a0.Clip == wave2, "[cutscene-cs4] Animator.CrossFade starts a fade to the new clip");
        for (int i = 0; i < 8; i++) yield return 0;
        var midWeight = World.Get<Animator>(armRoot).CrossFadeWeight;
        for (int i = 0; i < 12; i++) yield return 0;
        check(midWeight > 0.2f && midWeight < 0.8f && !World.Get<Animator>(armRoot).IsCrossFading, $"[cutscene-cs4] the fade weight goes down while playing and ends (mid {midWeight:F2})");

        // ---------- 3. 再生 ----------
        var mover = World.CreateEntity("_Cs4Mover");
        World.Add(mover, new Transform(new Vector3(0, 30, 0)));
        var shotCam = World.CreateEntity("_Cs4ShotCam");
        World.Add(shotCam, new Transform(new Vector3(0, 32, -5)));
        World.Add(shotCam, new Camera { FieldOfView = 41 });
        var mainCam = World.CreateEntity("_Cs4MainCam");
        World.Add(mainCam, new Transform(new Vector3(0, 34, -8)));
        World.Add(mainCam, new Camera { FieldOfView = 52 });
        World.SetActive(shotCam, false);
        World.SetActive(mainCam, false);
        var spriteEntity = World.CreateEntity("_Cs4Sprite");
        World.Add(spriteEntity, new Transform(new Vector3(0, 33, 3)));
        World.Add(spriteEntity, new SpriteRenderer());
        World.Add(spriteEntity, new SpriteAnimator { PlayOnStart = false });
        var probes = new CutsceneProbeSystem();
        _app.Engine.AddSystem(probes);
        var player = World.CreateEntity("_Cs4Player");
        World.Add(player, new CutsceneProbe());
        World.Add(player, new CutscenePlayer(assets.LoadCutscene(mainPath)));
        yield return 0;   // フレーム 0
        var runner = assets.LoadSpriteAnimation(runnerPath);
        var spawned = findByName("_Cs4Spawned");
        check(World.IsAlive(spawned) && _app.Engine.CutsceneOverlayStats.Spawned == 1 && World.Get<Transform>(spawned).Position == new Vector3(0, 35, 0),
              "[cutscene-cs4] a spawn binding creates the prefab and the Transform track moves it");
        for (int i = 0; i < 15; i++) yield return 0;   // フレーム 15
        var overlay = _app.Engine.CutsceneOverlayStats;
        check(overlay.Visible && overlay.Subtitle == "Hello cutscene" && MathF.Abs(overlay.Fade.W - 0.5f) < 0.02f,
              $"[cutscene-cs4] Fade / Subtitle are shown by the UI (alpha {overlay.Fade.W:F2}, \"{overlay.Subtitle}\")");
        for (int i = 0; i < 15; i++) yield return 0;   // フレーム 30
        var sa = World.Get<SpriteAnimator>(spriteEntity);
        yield return 0;   // フレーム 31 (SpriteAnimationSystem は前のフレームに書いた時間のコマを出す)
        var sa31 = World.Get<SpriteAnimator>(spriteEntity);
        check(sa.Animation == runner && MathF.Abs(sa.CurrentTime - 1f) < 1e-3f && sa31.CurrentFrame == runner.Sample(1f, runner.Loop).Frame,
              $"[cutscene-cs4] SpriteAnimation track drives SpriteAnimator (time {sa.CurrentTime:F3}, frame {sa31.CurrentFrame})");
        for (int i = 0; i < 9; i++) yield return 0;   // フレーム 40 : ショットの 10 フレーム目
        var stats = _app.Engine.CutsceneStats;
        check(MathF.Abs(World.Get<Transform>(mover).Position.X - 1f) < 1e-3f && stats.Camera == shotCam && probes.Log.Contains("shot-event@5"),
              $"[cutscene-cs4] a shot plays its own tracks at its own time, its camera wins, its events are sent (x {World.Get<Transform>(mover).Position.X:F2}, log {string.Join(" ", probes.Log)})");
        for (int i = 0; i < 10; i++) yield return 0;   // フレーム 50 : Animation の区間の重なり (40〜60) の真ん中
        var am = World.Get<Animator>(armRoot);
        var armMid = Hierarchy.GetChildren(World, armRoot).SelectMany(c => new[] { c }.Concat(Hierarchy.GetChildren(World, c)).Concat(Hierarchy.GetChildren(World, c).SelectMany(g => Hierarchy.GetChildren(World, g))))
                              .FirstOrDefault(e => World.Has<EntityInfo>(e) && World.Get<EntityInfo>(e).Name == "Arm_Mid");
        float sectionTime(AnimationClip c, float local) => c.Duration > 0 ? local % c.Duration : local;
        var toTime = sectionTime(wave2, 10f / 30f);
        var fromTime = sectionTime(wave, 50f / 30f);
        wave2.Sample(wave2.TrackIndex("Arm_Mid"), toTime, out _, out var rTo, out _);
        wave.Sample(wave.TrackIndex("Arm_Mid"), fromTime, out _, out var rFrom, out _);
        var expected = Quaternion.Slerp(rTo, rFrom, 0.5f);
        var actual = World.Get<Transform>(armMid).Rotation;
        check(am.Clip == wave2 && MathF.Abs(am.CrossFadeWeight - 0.5f) < 0.02f && MathF.Abs(Quaternion.Dot(expected, actual)) > 0.9999f,
              $"[cutscene-cs4] overlapping Animation sections cross-fade (weight {am.CrossFadeWeight:F2}, the bone pose is the blend of both clips)");
        // ゲームのコードが Spawn の物を消した : 出し直さない
        Hierarchy.DestroyWithChildren(World, findByName("_Cs4Spawned"));
        for (int i = 0; i < 3; i++) yield return 0;
        check(!World.IsAlive(findByName("_Cs4Spawned")), "[cutscene-cs4] a spawned object destroyed by game code is not spawned again");
        for (int i = 0; i < 47; i++) yield return 0;   // フレーム 100 : ショットの後
        check(_app.Engine.CutsceneStats.Camera == mainCam && !World.Get<Animator>(armRoot).IsCrossFading, "[cutscene-cs4] after the shot the parent's camera cut is used again");
        for (int i = 0; i < 25; i++) yield return 0;   // 最後 (120) を越える
        overlay = _app.Engine.CutsceneOverlayStats;
        check(!World.IsAlive(spawned) && overlay.Spawned == 0 && !overlay.Visible && World.Get<CutsceneProbe>(player).Finished == 1,
              "[cutscene-cs4] at the end : the spawned object is removed and the fade / subtitle are hidden");
        _app.Engine.RemoveSystems(new object[] { probes });
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;

        // ---------- 4. LoadCutsceneAsync ----------
        var asyncPath = $"{CutsceneTestFolder}/Async.cutscene.json";
        File.WriteAllBytes(database.FullPath(asyncPath), cs.Encode());   // bin でも .json の名前で読める物は FromBytes で見分ける
        var load = assets.LoadCutsceneAsync(asyncPath);
        var missing = assets.LoadCutsceneAsync($"{CutsceneTestFolder}/Missing.cutscene.json");
        for (int i = 0; i < 300 && !(load.IsDone && missing.IsDone); i++) yield return 0;
        var loaded = load.Result;
        check(loaded != null && loaded.Bindings.Count == cs.Bindings.Count && assets.LoadCutscene(asyncPath) == loaded && missing.Result == null && missing.Error is FileNotFoundException,
              "[cutscene-cs4] LoadCutsceneAsync reads on a worker thread, Result is the same instance as LoadCutscene / a missing file gives an error");

        // ---------- 5. 窓 ----------
        _app.OpenCutscene(mainPath);
        var editor = _app.CutsceneEditor;
        var asset = editor.Asset!;
        editor.PreviewInScene = true;
        editor.Frame = 15;
        yield return 0;
        yield return 0;
        check(World.IsAlive(findByName("_Cs4Spawned")), "[cutscene-cs4] the preview spawns the prefab of a spawn binding while editing");
        var spawnBinding = editor.AddSpawnBinding(Prefab, "Extra");
        check(asset.Bindings[spawnBinding] is { Kind: CutsceneBindingKind.Spawn } eb && eb.Prefab == Prefab && asset.Bindings[spawnBinding].Tracks[0] is CutsceneTransformTrack,
              "[cutscene-cs4] Project prefab -> a spawn binding with a Transform track");
        var subtitleTrack = editor.AddTrack(-1, CutsceneTrackKind.Subtitle);
        var fadeIndex = asset.Tracks.FindIndex(t => t is CutsceneFadeTrack);
        editor.Frame = 90;
        check(subtitleTrack >= 0 && editor.AddSection(-1, subtitleTrack, 50) >= 0 && editor.KeyCurrent(-1, fadeIndex) && CutsceneEditor.KeyFramesOf(asset.Tracks[fadeIndex]).Contains(90),
              "[cutscene-cs4] the window adds subtitle sections and fade keys (Key = the current color)");
        // 曲線エディター : 接線を決めると曲線の形が変わる
        var spawnTrack = (CutsceneTransformTrack)asset.FindBinding("_Cs4Spawned")!.Tracks[0];
        var bIndex = asset.Bindings.IndexOf(asset.FindBinding("_Cs4Spawned")!);
        var before = spawnTrack.Position[0].Evaluate(30);
        editor.SetCurveTangents(bIndex, 0, 0, 0, 0, 0);   // 位置 X の最初のキーを平らな Cubic に
        var after = spawnTrack.Position[0].Evaluate(30);
        editor.SetCurveKey(bIndex, 0, 0, 1, 120, 24);
        check(MathF.Abs(before - 3) < 1e-4f && after < before - 0.5f && MathF.Abs(spawnTrack.Position[0].Evaluate(120) - 24) < 1e-4f,
              $"[cutscene-cs4] curve editor : tangents and key values change the curve (x at 30 : {before:F2} -> {after:F2})");
        editor.ShowCurves = true;
        editor.Select(CutsceneEditor.SelectionKind.Key, bIndex, 0, 0);
        for (int i = 0; i < 3; i++) yield return 0;
        check(editor.IsOpen && editor.ShowCurves, "[cutscene-cs4] the curve editor draws the selected track");
        editor.Undo(); editor.Undo(); editor.Undo(); editor.Undo(); editor.Undo();
        editor.Close();
        yield return 0;
        check(!World.IsAlive(findByName("_Cs4Spawned")) && !_app.Engine.CutscenePreview.IsActive, "[cutscene-cs4] closing the window removes the previewed spawn object");

        foreach (var name in new[] { "_Cs4Arm", "_Cs4Mover", "_Cs4ShotCam", "_Cs4MainCam", "_Cs4Sprite", "_Cs4Player" })
            if (findByName(name) is var e && World.IsAlive(e)) Hierarchy.DestroyWithChildren(World, e);
        Directory.Delete(database.FullPath(CutsceneTestFolder), true);
        if (File.Exists(database.FullPath(CutsceneTestFolder) + ".meta")) File.Delete(database.FullPath(CutsceneTestFolder) + ".meta");
        database.Refresh();
        yield return 0;
    }
}
