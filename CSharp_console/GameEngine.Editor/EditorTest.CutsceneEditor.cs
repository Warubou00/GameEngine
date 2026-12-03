using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v3.3 CS3 の確認 (--editor-test-section cutscene-editor) : カットシーンの窓
//   1. 作る / 開く / 役 (Hierarchy の物 / Runtime) / トラック (Transform / Property / CameraCut / Events)
//   2. キーを打つ (今の値) / 確認 (スクラブで編集中のシーンに書く / 切ると元に戻る) / CameraCut のカメラで見る
//   3. 自動キー (シーンで動かすと今の時間にキー) / キー・区間・イベントを動かす / 消す / Undo / Redo / 自動の保存
//   4. 再生 (Play) の前に確認を終える (シーンの写しに確認の値が入らない) / .cutscene.json を落とすと CutscenePlayer / 閉じると元に戻る
//   5. 大きいカットシーン (役 500 × トラック 4) を開いてもフレームが重くならない
//   cutscene-view : 撮影用 (窓を開いたまま待つ)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> cutsceneEditor()
    {
        var database = _app.Database;
        var editor = _app.CutsceneEditor;
        _app.CloseToolWindowsForTest();
        Directory.CreateDirectory(database.FullPath(CutsceneTestFolder));
        database.Refresh();
        yield return 0;

        // ---------- 1. 作る / 開く / 役とトラック ----------
        _app.Project.CreateCutsceneIn(CutsceneTestFolder, "EditorTest");
        var path = $"{CutsceneTestFolder}/EditorTest.cutscene.json";
        check(_app.OpenCutscene(path) && editor.IsOpen && editor.Asset!.Path == path && editor.Asset.Length == 300 && editor.Asset.Tracks.Count == 2,
              "[cutscene-editor] Create > Cutscene makes a 10 s cutscene with Camera Cuts / Events, and the window opens it");
        editor.PreviewInScene = false;
        var mover = World.CreateEntity("_CseMover");
        World.Add(mover, new Transform(new Vector3(0, 40, 0)));
        var cam = World.CreateEntity("_CseCam");
        World.Add(cam, new Transform(new Vector3(1, 42, -6)));
        World.Add(cam, new Camera { FieldOfView = 35 });
        World.SetActive(cam, false);
        var lamp = World.CreateEntity("_CseLamp");
        World.Add(lamp, new Transform(new Vector3(0, 45, 0)));
        World.Add(lamp, new PointLight { Intensity = 2 });
        yield return 0;
        var bMover = editor.AddBinding(mover);
        var bCam = editor.AddBinding(cam);
        var bLamp = editor.AddBinding(Entity.Null, "Lamp");
        var asset = editor.Asset!;
        check(asset.Bindings.Count == 3 && asset.Bindings[bMover] is { Kind: CutsceneBindingKind.Scene, Name: "_CseMover" } && asset.Bindings[bMover].Tracks[0] is CutsceneTransformTrack &&
              asset.Bindings[bCam].Tracks.Count == 0 && asset.Bindings[bLamp].Kind == CutsceneBindingKind.Runtime && editor.EntityOf(bMover) == mover,
              "[cutscene-editor] bindings : a scene object (gets a Transform track) / a camera / a runtime binding");
        var pLamp = editor.AddTrack(bLamp, CutsceneTrackKind.Property, ComponentRegistry.Get<PointLight>().TypeName, "Intensity");
        check(pLamp == 0 && asset.Bindings[bLamp].Tracks[0] is CutscenePropertyTrack { ValueType: CutscenePropertyType.Float } && editor.AddTrack(-1, CutsceneTrackKind.Transform) == -1,
              "[cutscene-editor] add a Property track (master tracks refuse Transform)");

        // ---------- 2. キー / 確認 / カメラ ----------
        editor.Frame = 0;
        check(editor.KeyCurrent(bMover, 0), "[cutscene-editor] Key : sets a key from the object's current Transform at frame 0");
        ref var mt = ref World.Get<Transform>(mover);
        mt.Position = new Vector3(6, 40, 0);
        mt.Rotation = CutsceneMath.FromEulerDegrees(new Vector3(0, 170, 0));
        mt.MarkDirty();
        editor.Frame = 60;
        editor.KeyCurrent(bMover, 0);
        mt = ref World.Get<Transform>(mover);
        mt.Rotation = CutsceneMath.FromEulerDegrees(new Vector3(0, -170, 0));   // 190 度 : 前のキー (170) に近い角度で打つ
        editor.Frame = 90;
        editor.KeyCurrent(bMover, 0);
        var tt = (CutsceneTransformTrack)asset.Bindings[bMover].Tracks[0];
        check(CutsceneEditor.KeyFramesOf(tt).SequenceEqual(new[] { 0, 60, 90 }) && MathF.Abs(tt.Rotation[1].Evaluate(90) - 190) < 0.01f,
              $"[cutscene-editor] keys at 0 / 60 / 90, rotation keeps turning the short way (yaw {tt.Rotation[1].Evaluate(90):F1})");
        // 役の差し替え (Runtime) は CutscenePlayer の Bindings から
        var player = World.CreateEntity("_CsePlayer");
        var pc = new CutscenePlayer(asset) { PlayOnStart = false };
        pc.Bindings.Add(new CutsceneBindingOverride("Lamp", new GameObject(World, lamp)));
        World.Add(player, pc);
        check(editor.PreviewPlayer == player && editor.EntityOf(bLamp) == lamp, "[cutscene-editor] the Cutscene Player using this cutscene provides the runtime binding");
        editor.Frame = 0;
        World.Get<PointLight>(lamp).Intensity = 2;
        editor.KeyCurrent(bLamp, pLamp);
        editor.Frame = 60;
        World.Get<PointLight>(lamp).Intensity = 8;
        editor.KeyCurrent(bLamp, pLamp);
        World.Get<PointLight>(lamp).Intensity = 5;   // 確認の前の値
        mt = ref World.Get<Transform>(mover);
        mt.Position = new Vector3(0, 40, 0); mt.Rotation = Quaternion.Identity; mt.MarkDirty();
        // CameraCut : 30〜80 は _CseCam
        var cutTrack = asset.Tracks.FindIndex(t => t is CutsceneCameraCutTrack);
        var section = editor.AddSection(-1, cutTrack, 30, 50);
        check(section == 0 && ((CutsceneCameraCutTrack)asset.Tracks[cutTrack]).Sections[0] is { Start: 30, End: 80, Camera: "_CseCam" },
              "[cutscene-editor] a camera cut section picks the camera binding");

        editor.PreviewInScene = true;
        editor.Frame = 30;
        yield return 0;
        yield return 0;
        var preview = _app.Engine.CutscenePreview;
        var p30 = World.Get<Transform>(mover).Position;
        check(preview.IsActive && p30.X > 0.5f && p30.X < 5.5f && MathF.Abs(World.Get<PointLight>(lamp).Intensity - 5) < 0.01f,
              $"[cutscene-editor] Preview in scene writes the values at frame 30 (x {p30.X:F2}, intensity {World.Get<PointLight>(lamp).Intensity:F2})");
        check(preview.Camera == cam, "[cutscene-editor] the camera cut at frame 30 is the camera binding");
        editor.LookThroughCamera = true;
        yield return 0;
        var over = _app.Engine.Graphics.CameraOverride;
        check(over is { } o && Vector3.Distance(o.Position, new Vector3(1, 42, -6)) < 1e-3f && o.FieldOfView == 35, "[cutscene-editor] Camera : the scene view looks through the cut camera");
        editor.LookThroughCamera = false;
        editor.Frame = 100;
        yield return 0;
        check(preview.Camera == Entity.Null && MathF.Abs(World.Get<Transform>(mover).Position.X - 6) < 1e-3f, "[cutscene-editor] after the last key / outside the cut");
        editor.PreviewInScene = false;
        yield return 0;
        check(!preview.IsActive && World.Get<Transform>(mover).Position == new Vector3(0, 40, 0) && World.Get<Transform>(mover).Rotation == Quaternion.Identity &&
              World.Get<PointLight>(lamp).Intensity == 5, "[cutscene-editor] turning the preview off puts the scene values back");

        // ---------- 3. 自動キー / 動かす / 消す / Undo ----------
        editor.PreviewInScene = true;
        editor.AutoKey = true;
        editor.Frame = 45;
        yield return 0;
        yield return 0;
        mt = ref World.Get<Transform>(mover);
        mt.Position = new Vector3(3, 47, 1);   // シーンビューで動かした
        mt.MarkDirty();
        yield return 0;
        yield return 0;
        check(CutsceneEditor.KeyFramesOf(tt).Contains(45) && MathF.Abs(tt.Position[1].Evaluate(45) - 47) < 1e-4f && MathF.Abs(World.Get<Transform>(mover).Position.Y - 47) < 1e-4f,
              "[cutscene-editor] Auto Key : moving the object sets a key at the current time");
        editor.AutoKey = false;
        var undoBefore = editor.UndoCount;
        check(editor.MoveKeys(bMover, 0, 45, 50) && !editor.MoveKeys(bMover, 0, 50, 60) && CutsceneEditor.KeyFramesOf(tt).Contains(50),
              "[cutscene-editor] move keys (refused onto another key)");
        editor.Commit();
        editor.DeleteKeys(bMover, 0, 50);
        var ev = editor.AddEvent(-1, asset.Tracks.FindIndex(t => t is CutsceneEventTrack), 20, "Boom");
        var evTrack = (CutsceneEventTrack)asset.Tracks.First(t => t is CutsceneEventTrack);
        var moved = editor.MoveEvent(-1, asset.Tracks.IndexOf(evTrack), ev, 25);
        editor.SetSection(-1, cutTrack, 0, 35, 70);
        editor.Commit();
        check(!CutsceneEditor.KeyFramesOf(tt).Contains(50) && evTrack.Keys[moved] is { Frame: 25, Name: "Boom" } && ((CutsceneCameraCutTrack)asset.Tracks[cutTrack]).Sections[0] is { Start: 35, End: 70 },
              "[cutscene-editor] delete a key / move an event / move and resize a section");
        var undoAfter = editor.UndoCount;
        editor.Undo();
        check(((CutsceneCameraCutTrack)editor.Asset!.Tracks[cutTrack]).Sections[0] is { Start: 30, End: 80 } && undoAfter > undoBefore, $"[cutscene-editor] undo ({undoAfter - undoBefore} steps recorded)");
        editor.Redo();
        check(((CutsceneCameraCutTrack)editor.Asset!.Tracks[cutTrack]).Sections[0] is { Start: 35, End: 70 }, "[cutscene-editor] redo");
        editor.Flush();
        var saved = Cutscene.FromJson(File.ReadAllText(database.FullPath(path)));
        check(saved.ToJson() == editor.Asset!.ToJson() && editor.SaveCount > 0, "[cutscene-editor] the file has the edited cutscene");

        // ---------- 4. 再生の前 / 落とす / 閉じる ----------
        editor.Frame = 60;
        yield return 0;
        yield return 0;
        check(MathF.Abs(World.Get<Transform>(mover).Position.X - 6) < 1e-3f, "[cutscene-editor] (previewing frame 60)");
        _app.TogglePlay();
        var playMover = findByName("_CseMover");
        check(!preview.IsActive && World.Get<Transform>(playMover).Position == new Vector3(0, 40, 0), "[cutscene-editor] Play ends the preview first (the scene copy has the original values)");
        yield return 0;
        _app.TogglePlay();
        yield return 0;
        mover = findByName("_CseMover");
        check(World.IsAlive(mover) && World.Get<Transform>(mover).Position.X > 5.9f, "[cutscene-editor] after Stop the preview shows the cutscene again");
        var dropped = _app.CreateCutscenePlayer(database.Find(path)!, Entity.Null);
        check(World.Has<CutscenePlayer>(dropped) && World.Get<CutscenePlayer>(dropped).Cutscene == editor.Asset, "[cutscene-editor] dropping a .cutscene.json makes a Cutscene Player");
        World.DestroyEntity(dropped);
        editor.Close();
        yield return 0;
        mover = findByName("_CseMover");
        check(!editor.IsOpen && !preview.IsActive && World.Get<Transform>(mover).Position == new Vector3(0, 40, 0), "[cutscene-editor] closing the window puts the scene values back");

        // ---------- 5. 大きいカットシーン ----------
        var bigPath = $"{CutsceneTestFolder}/Big.cutscene.json";
        var big = new Cutscene(bigPath) { FrameRate = 30, Length = 1800 };
        for (int i = 0; i < 500; i++)
        {
            var b = big.AddBinding($"Actor{i}");
            var t = b.AddTransformTrack();
            for (int k = 0; k <= 60; k++) t.AddPositionKey(k * 30, new Vector3(i, k, 0));
            b.AddEventTrack().AddKey(i % 1800, "e");
            b.AddActivationTrack().AddSection(0, 900);
            b.AddAnimationTrack().AddSection(0, 1800, "");
        }
        _app.Engine.Assets.SaveCutscene(big);
        database.Refresh();
        yield return 0;
        // 1 フレームの時間 (実時間。ストップウォッチ)
        var closed = new List<double>();
        var frameClock = Stopwatch.StartNew();
        for (int i = 0; i < 120; i++) { frameClock.Restart(); yield return 0; closed.Add(frameClock.Elapsed.TotalMilliseconds); }
        _app.OpenCutscene(bigPath);
        editor.PreviewInScene = false;
        for (int i = 0; i < 10; i++) yield return 0;
        var opened = new List<double>();
        for (int i = 0; i < 120; i++) { frameClock.Restart(); yield return 0; opened.Add(frameClock.Elapsed.TotalMilliseconds); }
        closed.Sort(); opened.Sort();
        Console.WriteLine($"[Test] cutscene-editor big (500 bindings, 2000 tracks) : frame median {closed[60]:F2} ms closed -> {opened[60]:F2} ms open");
        check(opened[60] - closed[60] < 1.5, $"[cutscene-editor] a big cutscene does not slow the editor much (+{opened[60] - closed[60]:F2} ms per frame)");
        editor.Close();

        foreach (var name in new[] { "_CseMover", "_CseCam", "_CseLamp", "_CsePlayer" }) if (findByName(name) is var e && World.IsAlive(e)) World.DestroyEntity(e);
        Directory.Delete(database.FullPath(CutsceneTestFolder), true);
        if (File.Exists(database.FullPath(CutsceneTestFolder) + ".meta")) File.Delete(database.FullPath(CutsceneTestFolder) + ".meta");
        database.Refresh();
        yield return 0;
    }

    // 撮影用 (--editor-test-section cutscene-view) : 見本のカットシーンを窓で開いて、確認しながら待つ
    private IEnumerable<int> cutsceneView()
    {
        var database = _app.Database;
        Directory.CreateDirectory(database.FullPath(CutsceneTestFolder));
        var path = $"{CutsceneTestFolder}/View.cutscene.json";
        var cs = new Cutscene(path) { FrameRate = 30, Length = 240 };
        var cube = _app.CreatePrimitive(PrimitiveShape.Cube, Entity.Null);
        var cam = World.CreateEntity("Shot Camera");
        World.Add(cam, Transform.LookingAt(new Vector3(3, 3, 0), new Vector3(0, 1, 5)));
        World.Add(cam, new Camera { FieldOfView = 40 });
        World.SetActive(cam, false);
        var b = cs.AddBinding("Cube", new GameObject(World, cube));
        b.AddTransformTrack().AddPositionKey(0, new Vector3(-3, 1, 5)).AddPositionKey(120, new Vector3(3, 2, 5)).AddPositionKey(240, new Vector3(-3, 1, 5))
                             .AddRotationKey(0, Vector3.Zero).AddRotationKey(240, new Vector3(0, 360, 0));
        b.AddEventTrack().AddKey(60, "Hit").AddKey(150, "Spark", "big");
        b.AddActivationTrack().AddSection(0, 200);
        cs.AddBinding("Shot Camera", new GameObject(World, cam));
        cs.AddCameraCutTrack().AddSection(40, 160, "Shot Camera");
        cs.AddEventTrack().AddKey(0, "Start").AddKey(230, "End");
        // v4.6 : テストの音があれば波形 / フェード / 音量の曲線も写す
        var viewSound = prepareAudioTestSound();
        cs.AddAudioTrack().AddSection(10, viewSound != null ? 200 : 90, viewSound ?? "Assets/Sounds/bgm.wav");
        if (viewSound != null && ((CutsceneAudioTrack)cs.Tracks[^1]).Sections[0] is CutsceneAudioSection viewSection)
        {
            viewSection.Offset = 0.5f; viewSection.FadeIn = 0.8f; viewSection.FadeOut = 1.2f;
            viewSection.VolumeCurve.AddKey(0, 1, CutsceneInterpolation.Linear).AddKey(100, 0.6f, CutsceneInterpolation.Cubic).AddKey(190, 1);
        }
        cs.AddFadeTrack().AddKey(0, 0f).AddKey(120, 0.35f);         // v3.4
        cs.AddSubtitleTrack().AddSection(60, 120, "The cube flies past the camera.");
        _app.Engine.Assets.SaveCutscene(cs);
        database.Refresh();
        yield return 0;
        _app.OpenCutscene(path);
        var editor = _app.CutsceneEditor;
        editor.Frame = 80;
        editor.Select(CutsceneEditor.SelectionKind.Key, 0, 0, 120);
        editor.ShowCurves = Environment.GetEnvironmentVariable("CUTSCENE_VIEW_CURVES") == "1";   // v3.4 : 曲線エディターも撮る
        var seconds = float.TryParse(Environment.GetEnvironmentVariable("CUTSCENE_VIEW_SECONDS"), out var s) ? s : 30;
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 5; i++) yield return 0;
        var o = _app.Engine.CutsceneOverlayStats;
        Console.WriteLine($"[Test] cutscene-view : preview {_app.Engine.CutscenePreview.IsActive}, fade {o.Fade.W:F2}, subtitle \"{o.Subtitle}\", cube {World.Get<Transform>(cube).Position}");
        while (sw.Elapsed.TotalSeconds < seconds) yield return 0;
        editor.Close();
        World.DestroyEntity(cube);
        World.DestroyEntity(cam);
        Directory.Delete(database.FullPath(CutsceneTestFolder), true);
        if (File.Exists(database.FullPath(CutsceneTestFolder) + ".meta")) File.Delete(database.FullPath(CutsceneTestFolder) + ".meta");
        database.Refresh();
        if (viewSound != null) cleanupAudioTest();
    }
}
