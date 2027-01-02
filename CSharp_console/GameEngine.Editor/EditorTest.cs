using System.Numerics;
using System.Text.Json;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// エディターの自動の確認 (ED4。GameEngine.Editor.exe --editor-test)
//   ロードマップの確認 : 「物を置いて動かし、保存して開き直すと同じ」「再生して止めると元に戻る」「元に戻すが全部の操作で効く」
//   エディターの操作 (EditorApp の Create / Delete / Duplicate / SetParent / WriteTransform / Play・Stop) を同じ道で呼ぶ
//   1 フレームに 1 歩ずつ進める (再生は本当にフレームを回す)。最後に pass / fail を出して終わる
// ==========================================================================
internal sealed partial class EditorTest
{
    private readonly EditorApp _app;
    private readonly IEnumerator<int> _steps;
    private int _pass, _fail;
    private World World => _app.Engine.World;

    // section : 一部だけ確認する (v1.9。--editor-test-section collision。null なら全部)
    public EditorTest(EditorApp app, string? section = null)
    {
        _app = app;
        if (section != null && new[] { "battle", "girl-", "stage-travel" }.Any(section.StartsWith)) app.Engine.Audio.MasterVolume = 0;   // 技の音を外へ出さない (音は鳴らしたことになる)
        _steps = (section == "collision" ? only(collisionAssets()) : section == "bonephysics" ? only(bonePhysics().Concat(bonePhysics2()).Concat(bonePhysics3()).Concat(bonePhysicsEditor()).Concat(bonePhysics5()).Concat(bonePhysics6())) : section == "bonephysics2" ? only(bonePhysics2()) : section == "bonephysics3" ? only(bonePhysics3()) : section == "bonephysics-editor" ? only(bonePhysicsEditor()) : section == "bonephysics5" ? only(bonePhysics5()) : section == "bonephysics6" ? only(bonePhysics6()) : section == "bonephysics6-view" ? only(bonePhysics6View()) : section == "bonephysics-girl" ? only(bonePhysicsGirl()) : section == "girl-rebone" ? only(girlRebone()) : section == "bonephysics-view" ? only(bonePhysicsView()) : section == "bonephysics-bench" ? only(bonePhysicsBench()) : section == "userdata" ? only(userDataAssets().Concat(userDataEditor()).Concat(userDataBinary()).Concat(userDataDemo())) : section == "userdata-bench" ? only(userDataBench()) : section == "userdata-view" ? only(userDataView()) : section == "userdata-build" ? only(userDataBuild()) : section == "userdata-demo-view" ? only(userDataDemoView()) : section == "scenes" ? only(sceneManager().Concat(sceneDemo()).Concat(sceneEditor()).Concat(sceneAsyncAnimator()).Concat(sceneMaterialCopies()).Concat(liveImage()).Concat(sceneAsyncModels())) : section == "scenes-animator" ? only(sceneAsyncAnimator()) : section == "scenes-copies" ? only(sceneMaterialCopies()) : section == "live-image" ? only(liveImage()) : section == "scenes-demo-hold" ? only(sceneDemoHold()) : section == "scenes-bench-sync" ? only(sceneBench(false)) : section == "scenes-bench-async" ? only(sceneBench(true)) : section == "objects" ? only(gameObjects().Concat(objectFields()).Concat(assetRefs()).Concat(objectFieldsDrag()).Concat(objectsDemo())) : section == "objects-view" ? only(objectFieldsView()) : section == "objects-drag" ? only(objectFieldsDrag()) : section == "objects-bench" ? only(gameObjectsBench()) : section == "objects-picker-bench" ? only(objectPickerBench()) : section == "profiler" ? only(profilerWindows()) : section == "profiler-view" ? only(profilerView()) : section == "fd-view" ? only(frameDebuggerView()) : section == "layouts" ? only(layoutsAndLastScene()) : section == "layouts-view" ? only(layoutsView()) : section == "lights" ? only(localLights()) : section == "customshader2" ? only(customShader2()) : section == "customshader-ambient-view" ? only(customShaderAmbientView()) : section == "particle-ambient" ? only(particleAmbient()) : section == "customshader-ambient" ? only(customShaderAmbient()) : section == "spawn-material" ? only(spawnMaterial()) : section == "build-assets" ? only(buildAssets()) : section == "customshader-outline" ? only(customShaderOutline()) : section?.StartsWith("customshader-outline-view-") == true ? only(customShaderOutlineView(section[26..])) : section == "customshader-outline-bench" ? only(customShaderOutlineBench()) : section == "toon" ? only(toonSamples().Concat(toonCharacterChecks()).Concat(toonFaceChecks())) : section?.StartsWith("toon-view-") == true ? only(toonView(section[10..])) : section == "toon-bench" ? only(toonBench()) : section == "toon-write-demo" ? only(toonWriteDemo()) : section == "modelnodes" ? only(modelNodes()) : section == "lod" ? only(meshLod()) : section == "lod-bench" ? only(meshLodBench()) : section == "shadowlod" ? only(shadowLod()) : section == "cluster" ? only(clusterCulling()) : section == "math" ? only(mathUtilities()) : section == "hierarchy-nav" ? only(hierarchyNav()) : section == "girl-controller" ? only(girlController()) : section == "girl-stage" ? only(girlStage()) : section == "girl-stage-pad" ? only(girlStagePad()) : section == "girl-actions" ? only(girlActions()) : section == "girl-magic" ? only(girlMagic()) : section == "girl-spells" ? only(girlSpells()) : section == "battle" ? only(battleStage()) : section == "battle-debug" ? only(battleDebug()) : section == "battle-player" ? only(battlePlayer()) : section == "battle-routes" ? only(battleRoutes()) : section == "battle-music" ? only(battleMusic()) : section == "battle-sounds" ? only(battleSounds()) : section == "stage-travel" ? only(stageTravel()) : section == "stageimport" ? only(stageImport()) : section == "attachment" ? only(attachments()) : section == "live2d" ? only(live2DEditor().Concat(live2DBuild())) : section == "live2d-build" ? only(live2DBuild()) : section == "attachment-view" ? only(attachmentView()) : section == "customshader2-view" ? only(customShader2View(false)) : section == "customshader2-view-neutral" ? only(customShader2View(true)) : section == "viewmodes" ? only(sceneViewModes()) : section == "imaging" ? only(imageEditor()) : section == "imaging-view" ? only(imageEditorView()) : section == "sprites" ? only(spriteAnimations()) : section == "sprites-bench" ? only(spriteBench()) : section == "sprites-view" ? only(spriteView()) : section == "audio" ? only(audioSd1()) : section == "audio-bench" ? only(audioBench()) : section == "audio-3d" ? only(audio3d()) : section == "audio-voices" ? only(audioVoices()) : section == "audio-formats" ? only(audioFormats()) : section == "audio-stream" ? only(audioStream()) : section == "vorbis-bench" ? only(vorbisBench()) : section == "audio-mixer" ? only(audioMixer()) : section == "audio-event" ? only(audioEvent()) : section == "cutscene-audio" ? only(cutsceneAudio()) : section == "audio-samples" ? only(audioSamples()) : section == "vfx" ? only(vfx()) : section == "vfx-bench" ? only(vfxBench()) : section == "vfx-view" ? only(vfxView()) : section == "vfx-editor" ? only(vfxEditor()) : section == "vfx-editor-view" ? only(vfxEditorView()) : section == "vfx-render" ? only(vfxRender()) : section == "vfx-all" ? only(vfx().Concat(vfxEditor()).Concat(vfxRender()).Concat(vfxLook()).Concat(vfxGraph()).Concat(vfxCollision()).Concat(vfxEvents()).Concat(vfxCutscene()).Concat(vfxLod()).Concat(vfxBuild()).Concat(vfxSamples()).Concat(vfxReload())) : section == "vfx-samples" ? only(vfxSamples()) : section == "vfx-reload" ? only(vfxReload()) : section == "vfx-demo-view" ? only(vfxDemoView()) : section == "vfx-lod" ? only(vfxLod()) : section == "vfx-build" ? only(vfxBuild()) : section == "vfx-events" ? only(vfxEvents()) : section == "vfx-cutscene" ? only(vfxCutscene()) : section == "vfx-events-view" ? only(vfxEventsView()) : section == "vfx-collision" ? only(vfxCollision()) : section == "vfx-collision-view" ? only(vfxCollisionView()) : section == "vfx-graph" ? only(vfxGraph()) : section == "vfx-graph-view" ? only(vfxGraphView()) : section == "vfx-render-view" ? only(vfxRenderView()) : section == "vfx-look" ? only(vfxLook()) : section == "vfx-look-view" ? only(vfxLookView()) : section == "cutscene" ? only(cutscenes().Concat(cutsceneBinary())) : section == "cutscene-bench" ? only(cutsceneBench()) : section == "cutscene-build" ? only(cutsceneBuild()) : section == "cutscene-editor" ? only(cutsceneEditor()) : section == "cutscene-cs4" ? only(cutsceneCs4()) : section == "cutscene-samples" ? only(cutsceneSamples()) : section == "cutscene-samples-view" ? only(cutsceneSamplesView()) : section == "cutscene-view" ? only(cutsceneView()) : section == "help" ? only(helpPages()) : section == "postfx" ? only(postEffects()) : section == "postfx-samples" ? only(postEffectSamples()) : section?.StartsWith("postfx-samples-view") == true ? only(postEffectSamplesView(section.Length > 20 ? section[20..] : "")) : section == "postfx-bench" ? only(postEffectsBench()) : section?.StartsWith("postfx-view") == true ? only(postEffectsView(section.Length > 12 ? section[12..] : "All")) :section == "viewmodes-wire" ? only(collisionStyleView(CollisionMapViewMode.DrawStyle.Wireframe)) : section == "viewmodes-solidwire" ? only(collisionStyleView(CollisionMapViewMode.DrawStyle.SolidWireframe)) : run()).GetEnumerator();   // v1.10 : profiler / v1.14 : scenes
    }

    private static IEnumerable<int> only(IEnumerable<int> steps)
    {
        for (int i = 0; i < 10; i++) yield return 0;   // 読み込みと最初の描画を待つ
        foreach (var step in steps) yield return step;
    }

    public void Frame(EditorApp _)
    {
        if (_steps.MoveNext()) return;
        // 何回読み直しても、古い Game.dll が残り続けない (今の 1 つだけ)
        for (int i = 0; i < 10; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        var alive = AppDomain.CurrentDomain.GetAssemblies().Count(a => a.GetName().Name == "Game");
        check(alive == 1, $"old Game.dll copies do not pile up ({alive} alive after {_app.Scripts.LoadCount} loads)");
        Console.WriteLine($"[Test] editor : pass {_pass} / fail {_fail}");
        _app.FrameHook = null;
        _app.ForceQuit();   // 確認で変えたシーンは保存しない (ED10 : 聞く窓を出さない)
    }

    private void check(bool ok, string name)
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"[Test] {(ok ? "PASS" : "FAIL")} {name}");
    }

    // ゲームの DLL の型 (ED7 : エディターはゲームのコードを参照しないので、名前で引く)
    private Type gameType(string name) => ComponentRegistry.Find($"GameEngine_console.{name}")?.Type ?? throw new InvalidOperationException($"No game type {name}");
    private float getField(Entity e, string type, string field)
    {
        var t = gameType(type);
        return Convert.ToSingle(t.GetField(field)!.GetValue(World.GetPool(t).GetBoxed(e.Id)));
    }
    private void setField(Entity e, string type, string field, object value)
    {
        var t = gameType(type);
        var pool = World.GetPool(t);
        var boxed = pool.GetBoxed(e.Id);
        t.GetField(field)!.SetValue(boxed, value);
        pool.SetBoxed(e, boxed);
    }
    private bool has(Entity e, string type) => World.IsAlive(e) && World.GetPool(gameType(type)).Has(e.Id);

    private Entity find(string name) => World.Entities.FirstOrDefault(e => World.Has<EntityInfo>(e) && World.Get<EntityInfo>(e).Name == name);

    // シーンを「Id → そのエンティティの JSON」にする (番号の順に依らずに比べる)
    private static Dictionary<string, string> entitiesById(string json)
    {
        using var document = JsonDocument.Parse(json);
        var map = new Dictionary<string, string>();
        foreach (var e in document.RootElement.GetProperty("entities").EnumerateArray()) map[e.GetProperty("id").GetString()!] = e.GetRawText();
        return map;
    }

    private static bool sameScene(string a, string b, out string detail)
    {
        var x = entitiesById(a);
        var y = entitiesById(b);
        detail = $"{x.Count} vs {y.Count} entities";
        if (x.Count != y.Count) return false;
        foreach (var (id, text) in x)
        {
            if (!y.TryGetValue(id, out var other)) { detail = $"missing {id}"; return false; }
            if (other != text) { detail = $"differs {id}"; return false; }
        }
        return true;
    }

    private IEnumerable<int> run()
    {
        for (int i = 0; i < 10; i++) yield return 0;   // 読み込みと最初の描画を待つ
        var original = SceneSerializer.Save(World);
        var count = World.EntityCount;
        var undo = _app.UndoHistory;

        // ---------- 作る / 元に戻す / やり直す ----------
        var created = _app.CreateEntity(Entity.Null);
        var createdId = World.Get<EntityInfo>(created).Id;
        check(World.EntityCount == count + 1, "create entity");
        _app.Undo();
        check(World.EntityCount == count && SceneSerializer.FindEntity(World, createdId).IsNull, "undo create");
        _app.Redo();
        check(World.EntityCount == count + 1 && !SceneSerializer.FindEntity(World, createdId).IsNull, "redo create (same id)");
        _app.Undo();
        check(!_app.IsDirty, "undo back to the opened state is not dirty");
        yield return 0;

        // ---------- 動かす (ギズモと同じ書き方) / ドラッグ中は 1 つにまとめる ----------
        var pivot = find("Hierarchy pivot");
        check(!pivot.IsNull, "find 'Hierarchy pivot'");
        var start = World.Get<Transform>(pivot);
        var before = undo.Count;
        _app.WriteTransform(pivot, start.Position + new Vector3(1, 0, 0), start.Rotation, start.Scale);
        _app.WriteTransform(pivot, start.Position + new Vector3(2, 0, 0), start.Rotation, start.Scale);
        _app.WriteTransform(pivot, start.Position + new Vector3(3, 0, 0), start.Rotation, start.Scale);
        undo.EndFrame(editing: false);
        check(undo.Count == before + 1, $"drag merges into one undo ({undo.Count - before})");
        yield return 0;
        yield return 0;
        // 子は親に付いて動く (ワールドの位置が 3 m 動いた)
        var child = find("Hierarchy child");
        var childWorld = World.Get<Transform>(child).WorldPosition;
        _app.WriteTransform(pivot, start.Position + new Vector3(3, 0, 0) + new Vector3(0, 0, 1), start.Rotation, start.Scale);
        undo.EndFrame(editing: false);
        yield return 0;
        yield return 0;
        check(Vector3.Distance(World.Get<Transform>(child).WorldPosition, childWorld + new Vector3(0, 0, 1)) < 1e-3f, "child follows moved parent");
        _app.Undo();
        _app.Undo();
        check(Vector3.Distance(World.Get<Transform>(find("Hierarchy pivot")).Position, start.Position) < 1e-5f, "undo move x2");
        yield return 0;

        // ---------- 消す (子ごと) / 元に戻すと親子も戻る ----------
        _app.Selected = find("Hierarchy pivot");
        _app.DeleteSelected();
        check(World.EntityCount == count - 3 && find("Hierarchy grandchild").IsNull, "delete with children");
        yield return 0;
        _app.Undo();
        pivot = find("Hierarchy pivot");
        child = find("Hierarchy child");
        var grandchild = find("Hierarchy grandchild");
        check(World.EntityCount == count && World.Get<Transform>(child).Parent == pivot && World.Get<Transform>(grandchild).Parent == child, "undo delete restores hierarchy");
        check(_app.Selected == pivot, "selection follows undo (by id)");
        yield return 0;

        // ---------- 複製 (中の参照は複製どうし) ----------
        var copy = _app.Duplicate();
        var copyChildren = Hierarchy.GetChildren(World, copy);
        check(World.EntityCount == count + 3 && copyChildren.Count == 1 && copyChildren[0] != child, "duplicate with children");
        check(World.Get<EntityInfo>(copy).Name == "Hierarchy pivot (copy)" && World.Get<EntityInfo>(copy).Id != World.Get<EntityInfo>(pivot).Id, "duplicate has new id");
        _app.Undo();
        check(World.EntityCount == count, "undo duplicate");
        yield return 0;

        // ---------- 親を変える ----------
        var lone = World.Entities.First(e => World.Has<MeshRenderer>(e) && World.Has<Transform>(e) && World.Get<Transform>(e).Parent.IsNull && e != pivot);
        var loneId = World.Get<EntityInfo>(lone).Id;
        yield return 0;
        var loneWorld = World.Get<Transform>(lone).WorldPosition;
        _app.SetParent(lone, find("Hierarchy grandchild"));
        yield return 0;
        yield return 0;
        lone = SceneSerializer.FindEntity(World, loneId);
        check(World.Get<Transform>(lone).Parent == find("Hierarchy grandchild") && Vector3.Distance(World.Get<Transform>(lone).WorldPosition, loneWorld) < 1e-3f, "set parent keeps world position");
        check(!_app.SetParent(find("Hierarchy pivot"), lone), "cycle is refused");
        _app.Undo();
        check(World.Get<Transform>(lone).Parent.IsNull, "undo set parent");
        yield return 0;

        // ---------- 消した物を参照していた外のコンポーネント (Joint) を繋ぎ直す ----------
        var a = World.CreateEntity("Joint A");
        World.Add(a, new Transform(new Vector3(0, 50, 0)));
        var b = World.CreateEntity("Joint B");
        World.Add(b, new Transform(new Vector3(2, 50, 0)));
        World.Add(a, Joint.Distance(b, Vector3.Zero, Vector3.Zero, 2.0f));
        var bId = World.Get<EntityInfo>(b).Id;
        yield return 0;
        _app.Selected = b;
        _app.DeleteSelected();
        _app.Undo();
        var restoredB = SceneSerializer.FindEntity(World, bId);
        check(!restoredB.IsNull && World.Get<Joint>(a).ConnectedBody == restoredB, "undo delete reconnects joint reference");
        World.DestroyEntity(a);
        World.DestroyEntity(restoredB);
        yield return 0;

        // ---------- コンポーネントを足す / 外す / 値 (インスペクターと同じ ComponentEdit) ----------
        var spinTarget = find("Hierarchy grandchild");
        var targetId = World.Get<EntityInfo>(spinTarget).Id;
        World.Add(spinTarget, new AudioSource());
        undo.Record(new ComponentEdit(targetId, typeof(AudioSource), null, SceneSerializer.SaveComponent(World, spinTarget, typeof(AudioSource))));
        _app.Undo();
        yield return 0;
        check(!World.Has<AudioSource>(find("Hierarchy grandchild")), "undo add component");
        _app.Redo();
        check(World.Has<AudioSource>(find("Hierarchy grandchild")), "redo add component");
        _app.Undo();
        var spinType = gameType("Spin");
        var spinBefore = SceneSerializer.SaveComponent(World, spinTarget, spinType);
        setField(spinTarget, "Spin", "DegreesPerSecond", 999.0f);
        undo.Record(new ComponentEdit(targetId, spinType, spinBefore, SceneSerializer.SaveComponent(World, spinTarget, spinType)));
        _app.Undo();
        var spinValue = getField(find("Hierarchy grandchild"), "Spin", "DegreesPerSecond");
        _app.Redo();
        check(spinValue != 999.0f && getField(find("Hierarchy grandchild"), "Spin", "DegreesPerSecond") == 999.0f, "undo / redo component value");
        _app.Undo();
        yield return 0;

        // ---------- 全部戻すと元のシーンと同じ ----------
        check(sameScene(original, SceneSerializer.Save(World), out var detail), $"after undo everything, scene equals original ({detail})");

        // ---------- 再生して止めると元に戻る ----------
        var spinning = World.Entities.First(e => has(e, "Spin") && World.Has<Transform>(e) && getField(e, "Spin", "DegreesPerSecond") != 0.0f);
        var spinningId = World.Get<EntityInfo>(spinning).Id;
        var rotation = World.Get<Transform>(spinning).Rotation;
        _app.Selected = spinning;
        var snapshot = SceneSerializer.Save(World);
        _app.TogglePlay();
        check(_app.IsPlaying && _app.Engine.IsPlaying, "play");
        for (int i = 0; i < 30; i++) yield return 0;
        var rotated = World.Get<Transform>(SceneSerializer.FindEntity(World, spinningId)).Rotation;
        check(Quaternion.Dot(rotated, rotation) < 0.999999f, "systems run while playing (Spin rotated)");
        _app.TogglePause();
        yield return 0;
        var paused = World.Get<Transform>(SceneSerializer.FindEntity(World, spinningId)).Rotation;
        for (int i = 0; i < 5; i++) yield return 0;
        check(World.Get<Transform>(SceneSerializer.FindEntity(World, spinningId)).Rotation == paused, "pause stops systems");
        _app.Step();
        yield return 0;
        yield return 0;
        yield return 0;
        check(World.Get<Transform>(SceneSerializer.FindEntity(World, spinningId)).Rotation != paused && !_app.Engine.IsPlaying, "step advances one frame");
        _app.CreateEntity(Entity.Null);   // 再生中の変更 (止めると消える)
        _app.Selected = SceneSerializer.FindEntity(World, spinningId);
        var undoCount = undo.Count;
        _app.TogglePlay();
        check(!_app.IsPlaying && !_app.Engine.IsPlaying, "stop");
        check(sameScene(snapshot, SceneSerializer.Save(World), out detail), $"stop restores the scene ({detail})");
        check(_app.Selected == SceneSerializer.FindEntity(World, spinningId) && !_app.Selected.IsNull, "selection kept after stop");
        check(undo.Count == undoCount, "changes while playing are not recorded");
        yield return 0;

        // ---------- 置いて動かして保存 → 開き直すと同じ ----------
        var placed = _app.CreateEntity(Entity.Null);
        World.Get<EntityInfo>(placed).Name = "Placed box";
        var box = World.Entities.First(e => World.Has<MeshRenderer>(e) && World.Get<MeshRenderer>(e).Model.IsValid);
        World.Add(placed, new MeshRenderer(World.Get<MeshRenderer>(box).Model));
        _app.WriteTransform(placed, new Vector3(1.5f, 2.0f, -3.25f), Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.1f), new Vector3(0.5f));
        yield return 0;
        var path = Path.Combine(Path.GetTempPath(), "ge_editor_test.scene.json");
        _app.SaveSceneTo(path);
        var saved = SceneSerializer.Save(World);
        _app.OpenScene(path);
        yield return 0;
        check(sameScene(saved, SceneSerializer.Save(World), out detail), $"save and reopen gives the same scene ({detail})");
        File.Delete(path);

        // ---------- クリックで選ぶ (モデルの真ん中を通る光線) ----------
        var picker = new Picker(_app.Engine);
        int hits = 0, tried = 0;
        var eye = new Vector3(0, 20, -25);
        foreach (var e in World.Entities.ToList())
        {
            if (!World.Has<MeshRenderer>(e) || !World.Has<Transform>(e) || !picker.TryGetBounds(World.Get<MeshRenderer>(e).Model, out var min, out var max)) continue;
            var center = Vector3.Transform((min + max) * 0.5f, Hierarchy.GetWorldMatrix(World, e));
            var picked = picker.Pick(eye, Vector3.Normalize(center - eye), out _);
            tried++;
            if (picked == e || (World.Has<Transform>(picked) && Hierarchy.IsAncestor(World, picked, e)) || Hierarchy.IsAncestor(World, e, picked)) hits++;
        }
        Console.WriteLine($"[Test] pick : {hits} / {tried} models hit by a ray through their center (others are hidden behind something)");
        check(tried > 0 && hits * 2 >= tried, "pick models");
        check(picker.Pick(eye, Vector3.UnitY, out _).IsNull, "pick sky gives nothing");
        var pickStart = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < 10; i++) picker.Pick(eye, Vector3.Normalize(new Vector3(0, -0.6f, 1)), out _);
        Console.WriteLine($"[Test] pick time {System.Diagnostics.Stopwatch.GetElapsedTime(pickStart).TotalMilliseconds / 10:F2} ms / click ({World.EntityCount} entities)");
        yield return 0;

        // ---------- ED5 : アセット ----------
        var database = _app.Database;
        var boxAsset = database.Find("Assets/Models/obj/box.obj");
        check(boxAsset != null && boxAsset.Kind == AssetKind.Model, "asset database knows box.obj");
        check(_app.Engine.Assets.LoadModel("../Model/obj/box.obj").Path == "Assets/Models/obj/box.obj", "old sample path is read as the asset path");

        // Assets にファイルを置くと一覧に出る (.meta が付く)
        var testFolder = database.FullPath("Assets/_EditorTest");
        if (Directory.Exists(testFolder)) Directory.Delete(testFolder, true);
        Directory.CreateDirectory(testFolder);
        foreach (var name in new[] { "box.obj", "box.mtl", "grass.jpg", "gravel.jpg" }) File.Copy(database.FullPath($"Assets/Models/obj/{name}"), Path.Combine(testFolder, name));
        AssetEntry? added = null;
        for (int i = 0; i < 300 && (added = database.Find("Assets/_EditorTest/box.obj")) == null; i++) yield return 0;
        check(added != null && File.Exists(Path.Combine(testFolder, "box.obj.meta")), "new file in Assets appears with a .meta (file watcher)");
        if (added == null) yield break;

        // 置く (シーンビューへ落とすのと同じ) → 元に戻す / やり直す
        var countBefore = World.EntityCount;
        var placedModel = _app.PlaceModel(added, new Vector3(0, 0, 3), Entity.Null);
        check(!placedModel.IsNull && World.Get<MeshRenderer>(placedModel).Model.Path == "Assets/_EditorTest/box.obj", "place model asset");
        // v1.5 : 1 Mesh / 1 Material : サブメッシュごとのマテリアルのアセットが <モデル名>_Materials にでき、置いた物に入る
        var placedMaterials = World.Get<MeshRenderer>(placedModel).Materials;
        check(placedMaterials.Length == World.Get<MeshRenderer>(placedModel).Model.SubMeshCount && placedMaterials.All(m => m != null && m.Path.StartsWith("Assets/_EditorTest/box_Materials/")) &&
              placedMaterials.All(m => File.Exists(database.FullPath(m!.Path))),
              $"placing a model creates a material asset per sub mesh ({string.Join(", ", placedMaterials.Select(m => m?.Path))})");
        var modelMaterials = _app.Engine.Assets.GetModelMaterials(World.Get<MeshRenderer>(placedModel).Model);
        check(modelMaterials.Count == placedMaterials.Length && placedMaterials.Select((m, i) => m!.Color == modelMaterials[i].Color && m.Texture == modelMaterials[i].Texture).All(x => x),
              "the material assets copy the model's colors and textures");
        _app.Undo();
        check(World.EntityCount == countBefore, "undo place");
        _app.Redo();
        placedModel = _app.Selected;
        yield return 0;

        // シーンには Id で書く → ファイルを .meta ごと名前を変えても、開き直すと見つかる
        var scenePath = Path.Combine(Path.GetTempPath(), "ge_editor_test_assets.scene.json");
        _app.SaveSceneTo(scenePath);
        check(File.ReadAllText(scenePath).Contains(added.Guid.ToString()), "scene stores the asset id");
        File.Move(Path.Combine(testFolder, "box.obj"), Path.Combine(testFolder, "renamed.obj"));
        File.Move(Path.Combine(testFolder, "box.obj.meta"), Path.Combine(testFolder, "renamed.obj.meta"));
        database.Refresh();
        check(database.Find(added.Guid)?.Path == "Assets/_EditorTest/renamed.obj", "renamed file keeps its id");
        _app.OpenScene(scenePath);
        var reopened = World.Entities.FirstOrDefault(e => World.Has<MeshRenderer>(e) && World.Get<MeshRenderer>(e).Model.Path == "Assets/_EditorTest/renamed.obj");
        check(!reopened.IsNull, "reopened scene finds the renamed model by id");
        File.Delete(scenePath);
        Directory.Delete(testFolder, true);
        File.Delete(testFolder + ".meta");
        database.Refresh();
        yield return 0;

        // ---------- ED5 後半 : マテリアル / 読み直し / 解放 ----------
        var assets = _app.Engine.Assets;
        var graphics = _app.Engine.Graphics;
        var folder2 = database.FullPath("Assets/_EditorTest2");
        if (Directory.Exists(folder2)) Directory.Delete(folder2, true);
        Directory.CreateDirectory(folder2);
        foreach (var name in new[] { "box.obj", "box.mtl", "grass.jpg", "gravel.jpg" }) File.Copy(database.FullPath($"Assets/Models/obj/{name}"), Path.Combine(folder2, name));
        database.Refresh();
        var boxEntry = database.Find("Assets/_EditorTest2/box.obj")!;
        var placedBox = _app.PlaceModel(boxEntry, new Vector3(2, 0, 2), Entity.Null);
        var placedBoxId = World.Get<EntityInfo>(placedBox).Id;
        yield return 0;

        // マテリアルを作って付ける → 次のフレームで C++ の描画オブジェクトに付く
        var material = assets.CreateMaterialAsset("Assets/_EditorTest2", "Test Material");
        check(File.Exists(database.FullPath(material.Path)) && database.Find(material.Path)?.Kind == AssetKind.Material, "create material asset");
        check(_app.AssignMaterial(placedBox, database.Find(material.Path)!), "assign material");
        yield return 0;
        yield return 0;
        check(World.Get<MeshRenderer>(placedBox).IsMaterialApplied, "material is applied to the render object");
        material.Color = new Vector4(1.0f, 0.2f, 0.1f, 1.0f);
        material.Texture = "Assets/_EditorTest2/gravel.jpg";
        material.Roughness = 0.25f;
        material.Apply();
        material.Save();
        using var reread = new Material();
        reread.FromJson(File.ReadAllText(database.FullPath(material.Path)));
        check(reread.Color == material.Color && reread.Texture == material.Texture && reread.Roughness == 0.25f, "material file round trip");
        check(File.ReadAllText(database.FullPath(material.Path)).Contains(database.Find("Assets/_EditorTest2/gravel.jpg")!.Guid.ToString()), "material stores the texture id");
        _app.Undo();
        check(World.Get<MeshRenderer>(SceneSerializer.FindEntity(World, placedBoxId)).Materials.All(m => m != material), "undo assign material");
        _app.Redo();
        placedBox = SceneSerializer.FindEntity(World, placedBoxId);
        var materialScene = Path.Combine(Path.GetTempPath(), "ge_editor_test_material.scene.json");
        _app.SaveSceneTo(materialScene);
        _app.OpenScene(materialScene);
        yield return 0;
        placedBox = SceneSerializer.FindEntity(World, placedBoxId);
        check(World.Get<MeshRenderer>(placedBox).Materials.Length > 0 && World.Get<MeshRenderer>(placedBox).Materials.All(m => m == material), "reopened scene uses the same material (by id)");
        yield return 0;
        yield return 0;
        check(World.Get<MeshRenderer>(placedBox).IsMaterialApplied, "material applied after reopen");
        File.Delete(materialScene);

        // モデルの読み直し : 何回読み直しても GPU の頂点 / インデックスの量は増えない (返した所を使い回す)
        var bytesBefore = graphics.MeshBytesUsed;
        var reloads = assets.ReloadCount;
        for (int i = 0; i < 10; i++) assets.ReloadModel("Assets/_EditorTest2/box.obj");
        check(assets.ReloadCount == reloads + 10 && graphics.MeshBytesUsed == bytesBefore, $"reload model x10 keeps mesh memory ({bytesBefore} -> {graphics.MeshBytesUsed} bytes)");
        yield return 0;

        // ファイルを書き換えると読み直す (見張り) : モデル → rock.obj の中身に / テクスチャ → 別の画像に
        reloads = assets.ReloadCount;
        File.Copy(database.FullPath("Assets/Models/obj/rock.obj"), Path.Combine(folder2, "box.obj"), true);
        for (int i = 0; i < 300 && assets.ReloadCount == reloads; i++) yield return 0;
        check(assets.ReloadCount > reloads, "changed model file is reloaded (file watcher)");
        check(_app.Engine.Assets.LoadedModels.First(m => m.Path == "Assets/_EditorTest2/box.obj").IsValid, "reloaded model is valid");
        reloads = assets.ReloadCount;
        File.Copy(database.FullPath("Assets/Models/obj/Rock030_1K_Color.jpg"), Path.Combine(folder2, "gravel.jpg"), true);
        for (int i = 0; i < 300 && assets.ReloadCount == reloads; i++) yield return 0;
        check(assets.ReloadCount > reloads, "changed texture file is reloaded (material uses it)");

        // シェーダーの読み直し (中身は変えない : 全部コンパイルできる)
        check(_app.Shaders != null && _app.Shaders.Reload(), "reload shaders");
        for (int i = 0; i < 3; i++) yield return 0;   // 次のフレームで PSO を作り直して描ける

        // 使っていない物の解放 → 減る。もう一度読むと読める
        World.DestroyEntity(placedBox);
        yield return 0;
        var modelsBefore = graphics.LoadedModelCount;
        bytesBefore = graphics.MeshBytesUsed;
        var (unloadedModels, unloadedMaterials) = _app.UnloadUnused();
        check(unloadedModels >= 1 && unloadedMaterials >= 1 && graphics.LoadedModelCount < modelsBefore && graphics.MeshBytesUsed < bytesBefore,
              $"unload unused ({unloadedModels} models, {unloadedMaterials} materials, {bytesBefore} -> {graphics.MeshBytesUsed} bytes)");
        var bytesAfterUnload = graphics.MeshBytesUsed;
        check(assets.LoadModel("Assets/_EditorTest2/box.obj").IsValid && graphics.MeshBytesUsed <= bytesBefore, "load again after unload reuses the freed memory");
        assets.UnloadUnused(World);
        check(graphics.MeshBytesUsed == bytesAfterUnload, "unload again returns to the same size");

        Directory.Delete(folder2, true);
        File.Delete(folder2 + ".meta");
        database.Refresh();
        yield return 0;

        // ---------- ED6 / v1.5 : カメラの描き方 / Volume / ProjectSettings ----------
        //   v1.5 : 以前はシーンの RenderSettings の部品で試した。描き方はメインのカメラ (Depth が一番小さい)、全体の値は Project Settings
        var countBeforeSettings = World.EntityCount;
        var settingsEntity = _app.CreateCamera();
        check(World.EntityCount == countBeforeSettings + 1 && World.Has<Camera>(settingsEntity) && World.Has<Transform>(settingsEntity), "create camera");
        ref var rs = ref World.Get<Camera>(settingsEntity);
        rs.Depth = -100;   // メインのカメラにする
        rs.Exposure = 2.0f;
        rs.RenderPath = RenderPath.Deferred;
        rs.Ssao.Intensity = 0.7f;
        rs.BackgroundColor = new Vector3(0.5f, 0.1f, 0.1f);
        var savedRendering = ProjectSettings.Current.Rendering;
        ProjectSettings.Current.Rendering.Shadows.CascadeCount = 2;   // 全体の値は Project Settings の Rendering
        yield return 0;
        yield return 0;
        check(graphics.Exposure == 2.0f && graphics.Ssao.Intensity == 0.7f && graphics.Shadows.CascadeCount == 2 && graphics.BackgroundColor == new Vector3(0.5f, 0.1f, 0.1f),
              "the main camera and project rendering settings are applied to Graphics");
        check(graphics.Pipeline is GameEngine.Rendering.DeferredRenderPipeline, "render path switches to Deferred");
        graphics.Exposure = 3.0f;   // キーやコードで変えた値は、設定を変えるまでそのまま
        yield return 0;
        check(graphics.Exposure == 3.0f, "code changes stay until the settings change");
        World.Get<Camera>(settingsEntity).Exposure = 2.5f;
        yield return 0;
        World.Get<Camera>(settingsEntity).Exposure = 2.0f;
        yield return 0;
        check(graphics.Exposure == 2.0f, "changing the camera writes the value again");
        ProjectSettings.Current.Rendering = savedRendering;
        yield return 0;
        check(graphics.Shadows.CascadeCount == savedRendering.Shadows.CascadeCount, "project rendering settings go back");

        // 保存して開き直すと同じ (入れ子の値も)
        var settingsScene = Path.Combine(Path.GetTempPath(), "ge_editor_test_settings.scene.json");
        _app.SaveSceneTo(settingsScene);
        graphics.Exposure = 1.0f;
        _app.OpenScene(settingsScene);
        yield return 0;
        yield return 0;
        settingsEntity = World.Entities.First(e => World.Has<Camera>(e) && World.Get<Camera>(e).Depth == -100);
        var reopenedSettings = World.Get<Camera>(settingsEntity);
        check(reopenedSettings.Exposure == 2.0f && reopenedSettings.RenderPath == RenderPath.Deferred && reopenedSettings.Ssao.Intensity == 0.7f && reopenedSettings.BackgroundColor == new Vector3(0.5f, 0.1f, 0.1f),
              "camera settings round trip (nested values)");
        check(graphics.Exposure == 2.0f && graphics.Pipeline is GameEngine.Rendering.DeferredRenderPipeline, "reopened scene applies its camera settings");
        File.Delete(settingsScene);

        // Volume : 箱 (原点、辺 10 m、外側 4 m で混ざる)。中 → 上書き、混ざる所 → 間、外 → 元の値
        var volumeEntity = _app.CreateVolume(VolumeShape.Box);
        World.Get<Transform>(volumeEntity).Position = new Vector3(0, 50, 0);
        World.Get<Transform>(volumeEntity).MarkDirty();
        ref var vol = ref World.Get<Volume>(volumeEntity);
        vol.Size = new Vector3(10);
        vol.BlendDistance = 4.0f;
        vol.OverrideExposure = true;
        vol.Exposure = 6.0f;
        _app.SetEditorCamera(new Vector3(0, 50, 0));
        yield return 0;
        yield return 0;
        check(MathF.Abs(graphics.Exposure - 6.0f) < 1e-4f, $"inside the volume ({graphics.Exposure})");
        _app.SetEditorCamera(new Vector3(7, 50, 0));   // 箱の面から 2 m 外 = 重み 0.5
        yield return 0;
        yield return 0;
        check(MathF.Abs(graphics.Exposure - 4.0f) < 1e-3f, $"half way in the blend distance ({graphics.Exposure})");
        _app.SetEditorCamera(new Vector3(20, 50, 0));
        yield return 0;
        yield return 0;
        check(MathF.Abs(graphics.Exposure - 2.0f) < 1e-4f, $"outside the volume ({graphics.Exposure})");
        World.Get<Volume>(volumeEntity).Shape = VolumeShape.Global;
        yield return 0;
        check(MathF.Abs(graphics.Exposure - 6.0f) < 1e-4f, "global volume works everywhere");

        // カメラと Volume を消すと、次のメインのカメラ (無ければ既定) の値に戻る
        World.DestroyEntity(volumeEntity);
        World.DestroyEntity(settingsEntity);
        yield return 0;
        yield return 0;
        var nextMain = World.Entities.Where(e => World.Has<Camera>(e) && World.Has<Transform>(e) && World.IsActive(e))
                                     .Select(e => World.Get<Camera>(e)).OrderBy(c => c.Depth).DefaultIfEmpty(new Camera()).First();
        check(graphics.Exposure == nextMain.Exposure && (graphics.Pipeline is GameEngine.Rendering.DeferredRenderPipeline) == (nextMain.RenderPath == RenderPath.Deferred) && graphics.Ssao.Intensity == nextMain.Ssao.Intensity,
              "removing the camera returns to the next camera's values");

        // ProjectSettings : engine へ書く / JSON の読み書き (プロジェクトのファイルには書かない)
        var project = new ProjectSettings();
        project.Physics.Gravity = new Vector3(0, -3.0f, 0);
        project.FixedDeltaTime = 1.0f / 120.0f;
        project.LayerNames[1] = "Player";
        project.LayerNames[2] = "Enemy";
        project.SetLayerCollision(1, 2, false);
        project.Apply(_app.Engine);
        check(_app.Engine.Physics.Solver.Gravity == new Vector3(0, -3.0f, 0) && Math.Abs(Time.FixedDeltaTime - 1.0f / 120.0f) < 1e-7f, "project settings apply physics and time");
        check(!_app.Engine.Physics.Available || (!_app.Engine.Physics.GetLayerCollision(1, 2) && !_app.Engine.Physics.GetLayerCollision(2, 1) && _app.Engine.Physics.GetLayerCollision(1, 1)),
              "project settings apply the layer collision table");
        var json = project.ToJson();
        var parsed = ProjectSettings.FromJson(json);
        check(parsed.ToJson() == json && parsed.LayerName(1) == "Player" && !parsed.GetLayerCollision(2, 1) && parsed.LayerName(5) == "Layer 5", "project settings JSON round trip");
        // 入力のアクション (ED6 後半) : 既定の名前 / JSON にキーの名前で書く / 知らない名前は false と 0
        check(project.InputActions.Any(a => a.Name == "Jump") && project.InputAxes.Any(a => a.Name == "Horizontal"), "default input actions and axes");
        check(json.Contains("\"Space\"") && parsed.InputActions.First(a => a.Name == "Jump").Keys.SequenceEqual(new[] { Keys.Space }), "input actions are written by key names");
        check(InputActions.ActionNames.Contains("Jump", StringComparer.OrdinalIgnoreCase) && !InputActions.Get("Jump") && InputActions.GetAxis("Horizontal") == 0.0f, "input actions are applied");
        check(!InputActions.Get("NoSuchAction") && InputActions.GetAxis("NoSuchAxis") == 0.0f, "unknown action / axis gives false / 0");
        _app.ProjectSettingsWindow.Settings.Apply(_app.Engine);   // 元の設定に戻す
        check(_app.Engine.Physics.Solver.Gravity == new Vector3(0, -9.81f, 0) && _app.Engine.Physics.GetLayerCollision(1, 2) == _app.ProjectSettingsWindow.Settings.GetLayerCollision(1, 2),
              "restore project settings");
        yield return 0;

        // 確認用の表示 (ED6 後半) : 全部入れて数フレーム描いても落ちない
        _app.Engine.Physics.ShowJoints = true;
        _app.Engine.Physics.ShowContacts = true;
        graphics.Shadows.ShowCascades = true;
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Engine.Physics.ShowJoints = false;
        _app.Engine.Physics.ShowContacts = false;
        graphics.Shadows.ShowCascades = false;
        check(true, "debug displays draw");

        // AudioListener / カメラのコンポーネントが一覧に出る (分類付き)
        var known = ComponentRegistry.KnownComponents().ToList();
        check(known.Any(t => t.Type == typeof(AudioListener) && t.Category == "Audio") && known.Any(t => t.Type == typeof(FreeCamera) && t.Category == "Camera"),
              "audio listener / camera components are listed");
        yield return 0;

        // ---------- ED9 : スクリプトリファレンス ----------
        //   ゲームの型を出したまま、この後の ED7 の読み直しを通す (リファレンスがゲームの型を持ち続けると、古い Game.dll が解放されない)
        var reference = _app.Reference;
        var referenceEntries = reference.Entries.ToList();
        check(referenceEntries.Any(e => e.Name == "Collider" && e.Group.StartsWith("Components/Engine")) && referenceEntries.Any(e => e.Name == "Spin" && e.Group == "Components/Game") &&
              referenceEntries.Any(e => e.Name == "SpinSystem" && e.Group == "Systems/Game") && referenceEntries.Any(e => e.Name == "World" && e.Group == "Engine API") &&
              referenceEntries.Any(e => e.Name == "ComponentEditor<T>" && e.Group == "Editor API"),
              $"reference : engine / game components, systems, engine and editor API ({referenceEntries.Count} types)");
        var colliderDoc = reference.DocFor(typeof(Collider));
        var spinDoc = reference.DocFor(gameType("Spin"));
        check(colliderDoc is { } cd && cd.Summary.Contains("コライダー") && !cd.Summary.Contains("====") && cd.Members >= 3 && spinDoc is { Summary.Length: > 0 },
              $"reference : descriptions from the source comments (Collider : {colliderDoc?.Members} members, game : {(spinDoc?.Summary.Length > 0 ? "ok" : "none")})");
        var colliderUsage = reference.usageOf(typeof(Collider));
        check(colliderUsage.Contains("world.Add(entity, new Collider") && colliderUsage.Contains("Collider.Box(") && colliderUsage.Contains("world.ForEach") &&
              reference.usageOf(typeof(ISystem)).Contains("[GameSystem]") && reference.usageOf(typeof(ComponentEditor<>)).Contains("override"),
              "reference : usage examples (component / system / editor extension)");
        check(ScriptReference.kindOf(typeof(Collider)) == "struct (component)" && ScriptReference.nameOf(typeof(ComponentEditor<>)) == "ComponentEditor<T>" &&
              _app.OpenReference(gameType("Spin")) && reference.Selected == "G:GameEngine_console.Spin", "reference : open a game component from the inspector");
        yield return 0;
        yield return 0;

        // ---------- ED7 : ゲームのコード (Game.dll) / 読み直し ----------
        var scripts = _app.Scripts;
        check(scripts.Assembly != null && scripts.SystemCount >= 6 && known.Any(t => t.Type.FullName == "GameEngine_console.Spin"), $"game scripts are loaded ({scripts.SystemCount} systems)");
        var scriptFile = Path.Combine(database.ProjectRoot, "Scripts", "_EditorTestBouncer.cs");
        const string bouncerV1 = """
            using System.Numerics;
            using GameEngine;
            namespace GameEngine_console;
            public struct TestBouncer : IComponent { public float Speed; }
            [GameSystem]
            public sealed class TestBouncerSystem : ISystem
            {
                public void Update(World world) => world.ForEach((Entity _, ref Transform t, ref TestBouncer b) => t.Position += new Vector3(0, b.Speed * Time.DeltaTime, 0));
            }
            """;
        // 1. 新しいコンポーネントを書いて保存 → ビルド → 読み直し (エディターを閉じない)
        // 確認の側が古い DLL の型を持っていると解放されないので、手放しておく
        known = null!;
        spinType = null!;
        var loads = scripts.LoadCount;
        var bouncerHost = find("Hierarchy pivot");
        var hostId = World.Get<EntityInfo>(bouncerHost).Id;
        File.WriteAllText(scriptFile, bouncerV1);
        var waitStart = Time.TotalTime;
        while (scripts.LoadCount == loads && Time.TotalTime - waitStart < 90) yield return 0;
        check(scripts.LoadCount == loads + 1 && ComponentRegistry.Find("GameEngine_console.TestBouncer") != null, $"new component is usable after saving the file ({scripts.LastBuildMs:F0} ms build)");
        // 捨てた AssemblyLoadContext の解放は非同期 (すぐには終わらないことがある) ので、フレームを進めながら 3 秒まで待つ
        var unloaded = false;
        waitStart = Time.TotalTime;
        while (!(unloaded = scripts.PreviousUnloaded() == true) && Time.TotalTime - waitStart < 3.0) yield return 0;
        check(unloaded, $"the previous Game.dll is unloaded (collectible, {Time.TotalTime - waitStart:F2} s)");
        bouncerHost = SceneSerializer.FindEntity(World, hostId);
        var bouncerType = gameType("TestBouncer");
        World.GetPool(bouncerType).SetBoxed(bouncerHost, bouncerType.GetConstructor(Type.EmptyTypes)?.Invoke(null) ?? Activator.CreateInstance(bouncerType)!);
        setField(bouncerHost, "TestBouncer", "Speed", 3.0f);
        var countBeforeReload = World.EntityCount;

        // 2. コードを書き換える (フィールドを足す) → 読み直しても値は引き継ぐ
        loads = scripts.LoadCount;
        File.WriteAllText(scriptFile, bouncerV1.Replace("public float Speed; }", "public float Speed; public float Extra; }"));
        waitStart = Time.TotalTime;
        while (scripts.LoadCount == loads && Time.TotalTime - waitStart < 90) yield return 0;
        bouncerHost = SceneSerializer.FindEntity(World, hostId);
        check(scripts.LoadCount == loads + 1 && World.EntityCount == countBeforeReload && has(bouncerHost, "TestBouncer") && getField(bouncerHost, "TestBouncer", "Speed") == 3.0f,
              "values are kept across a reload");
        check(gameType("TestBouncer").GetField("Extra") != null && gameType("TestBouncer") != bouncerType, "the new type is used after the reload");
        bouncerType = null!;   // 古い DLL の型を手放す (確認の側が持つと解放されない)
        check(_app.Selected == SceneSerializer.FindEntity(World, _app.SelectedId) , "selection is kept across a reload");

        // 3. 再生すると新しい System が動く
        var y0 = World.Get<Transform>(bouncerHost).Position.Y;
        _app.TogglePlay();
        for (int i = 0; i < 20; i++) yield return 0;
        var y1 = World.Get<Transform>(SceneSerializer.FindEntity(World, hostId)).Position.Y;
        _app.TogglePlay();
        check(y1 > y0 + 0.01f, $"the new game system runs while playing ({y0:F3} -> {y1:F3})");
        yield return 0;

        // 4. ビルドのエラー : 前の Game.dll のまま
        loads = scripts.LoadCount;
        File.WriteAllText(scriptFile, bouncerV1 + "\nthis is not C#");
        waitStart = Time.TotalTime;
        while (scripts.LastError == null && Time.TotalTime - waitStart < 90) yield return 0;
        check(scripts.LastError != null && scripts.LoadCount == loads && ComponentRegistry.Find("GameEngine_console.TestBouncer") != null, "build errors keep the previous Game.dll");

        // 5. 片付け : コンポーネントを外してファイルを消す → 読み直し
        bouncerHost = SceneSerializer.FindEntity(World, hostId);
        World.GetPool(gameType("TestBouncer")).Remove(bouncerHost.Id);
        File.Delete(scriptFile);
        waitStart = Time.TotalTime;
        while (scripts.LoadCount == loads && Time.TotalTime - waitStart < 90) yield return 0;
        check(scripts.LoadCount == loads + 1 && scripts.LastError == null && ComponentRegistry.Find("GameEngine_console.TestBouncer") == null, "removing the file removes the type");
        yield return 0;

        // ---------- ED7 後半 : エディターの拡張 (GameEditor.dll) ----------
        check(scripts.EditorAssembly != null && EditorExtensions.EditorFor(gameType("Spin")) != null && EditorExtensions.EditorFor(gameType("OrbitMover")) != null,
              "custom inspectors are loaded (after reloads too)");
        check(EditorExtensions.Windows.Any(w => w.Path == "Game/Game Stats") && EditorExtensions.MenuItems.Any(m => m.Path == "Game/Create Spinning Box") &&
              EditorExtensions.ImporterFor("Assets/x/colors.palette.txt") != null, "custom window / menu item / importer are loaded");

        // ギズモ : 見本の周回する物の道 (全部) + 選んだ回る物の輪
        _app.SetEditorCamera(new Vector3(0, 6, -12), 0.0f, 20.0f);
        _app.Selected = Entity.Null;
        yield return 0;
        yield return 0;
        var orbitGizmos = _app.LastGizmoCount;
        _app.Selected = World.Entities.First(e => has(e, "Spin") && World.Has<Transform>(e));
        yield return 0;
        yield return 0;
        check(orbitGizmos > 0 && _app.LastGizmoCount > orbitGizmos, $"gizmos are drawn (orbits {orbitGizmos}, + selected spin {_app.LastGizmoCount - orbitGizmos})");

        // メニューの項目 : カメラの前に回る箱 → 元に戻す
        var countBeforeMenu = World.EntityCount;
        EditorExtensions.MenuItems.First(m => m.Path == "Game/Create Spinning Box").Method.Invoke(null, null);
        var spinningBox = _app.Selected;
        check(World.EntityCount == countBeforeMenu + 1 && World.Get<EntityInfo>(spinningBox).Name == "Spinning Box" && has(spinningBox, "Spin") &&
              getField(spinningBox, "Spin", "DegreesPerSecond") == 90.0f && World.Has<MeshRenderer>(spinningBox), "menu item creates an entity");
        _app.Undo();
        check(World.EntityCount == countBeforeMenu, "undo the menu item");

        // EditorApi.Modify : 元に戻せる値の変更
        var modified = find("Hierarchy pivot");
        var oldPosition = World.Get<Transform>(modified).Position;
        EditorApi.Modify<Transform>(modified, t => t with { Position = t.Position + new Vector3(0, 5, 0) });
        var movedY = World.Get<Transform>(modified).Position.Y;
        _app.Undo();
        check(movedY == oldPosition.Y + 5 && World.Get<Transform>(find("Hierarchy pivot")).Position == oldPosition, "EditorApi.Modify is undoable");

        // 独自の取り込み : .palette.txt を置くと、同じフォルダにマテリアルができる / 書き換えると直る
        var paletteFolder = database.FullPath("Assets/_EditorTest3");
        if (Directory.Exists(paletteFolder)) Directory.Delete(paletteFolder, true);
        Directory.CreateDirectory(paletteFolder);
        File.WriteAllText(Path.Combine(paletteFolder, "colors.palette.txt"), "Red #FF0000\nSky #3399FF\n");
        waitStart = Time.TotalTime;
        while ((database.Find("Assets/_EditorTest3/Sky.material.json") == null) && Time.TotalTime - waitStart < 20) yield return 0;
        var sky = database.Find("Assets/_EditorTest3/Sky.material.json") != null ? _app.Engine.Assets.LoadMaterial("Assets/_EditorTest3/Sky.material.json") : null;
        check(sky != null && MathF.Abs(sky.Color.Y - 0.6f) < 0.01f && database.Find("Assets/_EditorTest3/Red.material.json") != null, "palette importer creates materials");
        File.WriteAllText(Path.Combine(paletteFolder, "colors.palette.txt"), "Red #FF0000\nSky #00FF00\n");
        waitStart = Time.TotalTime;
        while (sky != null && sky.Color.Y < 0.99f && Time.TotalTime - waitStart < 20) yield return 0;
        check(sky != null && sky.Color.Y > 0.99f && sky.Color.Z < 0.01f, "changing the palette updates the material");
        _app.Engine.Assets.UnloadUnused(World);
        Directory.Delete(paletteFolder, true);
        File.Delete(paletteFolder + ".meta");
        database.Refresh();
        yield return 0;

        // ---------- ED8 : プレハブ ----------
        var prefabFolder = database.FullPath("Assets/Prefabs");
        var hadPrefabFolder = Directory.Exists(prefabFolder);
        var countBeforePrefab = World.EntityCount;
        var rootA = find("Hierarchy pivot");
        var prefab = _app.CreatePrefab(rootA);
        check(prefab != null && File.Exists(database.FullPath(prefab.Path)) && prefab.EntityIds.Count == 3 &&
              EditorWorld.WithDescendants(World, rootA).All(e => World.Has<PrefabLink>(e)), "create a prefab from a subtree (3 entities)");
        if (prefab == null) yield break;
        var prefabAsset = database.Find(prefab.Path)!;
        check(prefabAsset.Kind == AssetKind.Prefab && !prefab.Json.Contains("PrefabLink"), "prefab asset (no links inside)");

        // 2 つ目を置く : 親子も繋がる、根はその場所
        var rootB = _app.InstantiatePrefab(prefabAsset, new Vector3(6, 0, 0), Entity.Null);
        yield return 0;
        yield return 0;
        var childA = Hierarchy.GetChildren(World, rootA)[0];
        var childB = Hierarchy.GetChildren(World, rootB)[0];
        var grandA = Hierarchy.GetChildren(World, childA)[0];
        var grandB = Hierarchy.GetChildren(World, childB)[0];
        check(World.EntityCount == countBeforePrefab + 3 && World.Get<Transform>(rootB).Position == new Vector3(6, 0, 0) &&
              World.Get<EntityInfo>(childB).Name == "Hierarchy child" && World.Get<PrefabLink>(childB).Source == World.Get<PrefabLink>(childA).Source &&
              World.Get<EntityInfo>(rootB).Id != World.Get<EntityInfo>(rootA).Id, "instantiate the prefab (children connected, new ids)");
        check(_app.PrefabRootOf(grandB) == rootB && _app.PrefabRootOf(childA) == rootA, "find the instance root");

        // A で変えた値は印が付く
        var childT = World.Get<Transform>(childA);
        _app.WriteTransform(childA, childT.Position, childT.Rotation, new Vector3(2));
        undo.EndFrame(editing: false);
        check(World.Get<PrefabLink>(childA).IsOverridden("GameEngine.Transform.Scale") && !World.Get<PrefabLink>(childA).IsOverridden("GameEngine.Transform.Position"),
              "an edit is recorded as an override (only the changed field)");

        // B で変えて Apply : プレハブが変わり、A は自分で変えた値 (Scale) を保つ / 変えていない値は受け取る
        var childBT = World.Get<Transform>(childB);
        _app.WriteTransform(childB, childBT.Position, childBT.Rotation, new Vector3(3));
        var grandBT = World.Get<Transform>(grandB);
        _app.WriteTransform(grandB, grandBT.Position + new Vector3(0, 1, 0), grandBT.Rotation, grandBT.Scale);
        undo.EndFrame(editing: false);
        check(_app.ApplyPrefab(childB), "apply");
        yield return 0;
        check(World.Get<Transform>(childA).Scale == new Vector3(2) && World.Get<Transform>(childB).Scale == new Vector3(3),
              "apply : the other instance keeps its override");
        check(MathF.Abs(World.Get<Transform>(grandA).Position.Y - World.Get<Transform>(grandB).Position.Y) < 1e-5f, "apply : the other instance receives non-overridden values");
        check(World.Get<PrefabLink>(childB).Overrides.Length == 0 && World.Get<Transform>(rootB).Position == new Vector3(6, 0, 0) && World.Get<Transform>(rootA).Position != new Vector3(6, 0, 0),
              "apply clears overrides, root positions stay");

        // Revert : A の変えた値を捨てる
        _app.RevertPrefab(childA);
        check(World.Get<Transform>(childA).Scale == new Vector3(3) && World.Get<PrefabLink>(childA).Overrides.Length == 0, "revert");

        // B に子を足して Apply → A にも増える
        var countBeforeAdd = World.EntityCount;
        var addedChild = _app.CreateEntity(childB);
        World.Get<EntityInfo>(addedChild).Name = "Added child";
        _app.ApplyPrefab(rootB);
        yield return 0;
        check(prefab.EntityIds.Count == 4 && World.EntityCount == countBeforeAdd + 2 &&
              Hierarchy.GetChildren(World, childA).Any(e => World.Get<EntityInfo>(e).Name == "Added child"), "a child added and applied appears in the other instance");

        // 保存して開き直す → 置いた物は繋がったまま / 閉じている間にプレハブを書き換えても、開くと効く
        var prefabScene = Path.Combine(Path.GetTempPath(), "ge_editor_test_prefab.scene.json");
        _app.SaveSceneTo(prefabScene);
        var prefabFile = database.FullPath(prefab.Path);
        File.WriteAllText(prefabFile, File.ReadAllText(prefabFile).Replace("\"Hierarchy grandchild\"", "\"Renamed grandchild\""));
        _app.OpenScene(prefabScene);
        yield return 0;
        var renamed = World.Entities.Count(e => World.Get<EntityInfo>(e).Name == "Renamed grandchild");
        check(World.Entities.Count(e => World.Has<PrefabLink>(e)) == 8 && renamed == 2, $"reopen : links kept and prefab changes applied ({renamed} renamed)");
        File.Delete(prefabScene);

        // 置くのを元に戻す / ゲームのコードから置く (Prefab.Instantiate)
        var countBeforePlace = World.EntityCount;
        _app.InstantiatePrefab(prefabAsset, new Vector3(-6, 0, 0), Entity.Null);
        _app.Undo();
        check(World.EntityCount == countBeforePlace, "undo instantiate");
        var runtimeRoot = _app.Engine.Assets.LoadPrefab(prefabAsset.Guid)!.Instantiate(World, new Vector3(0, 0, 8));
        check(!runtimeRoot.IsNull && World.Get<PrefabLink>(runtimeRoot).Source == prefab.RootId && World.EntityCount == countBeforePlace + 4, "Prefab.Instantiate from game code");

        // Unpack : 繋がりを切る
        var unpackRoot = World.Entities.First(e => World.Has<PrefabLink>(e) && World.Get<PrefabLink>(e).Source == prefab.RootId && e != runtimeRoot);
        _app.UnpackPrefab(unpackRoot);
        check(EditorWorld.WithDescendants(World, unpackRoot).All(e => !World.Has<PrefabLink>(e)), "unpack");

        // 片付け
        File.Delete(prefabFile);
        File.Delete(prefabFile + ".meta");
        if (!hadPrefabFolder) { Directory.Delete(prefabFolder, true); File.Delete(prefabFolder + ".meta"); }
        database.Refresh();
        yield return 0;

        // ---------- ED8 後半 : ゲームの書き出し ----------
        //   一時フォルダへ書き出す (プロジェクトの BuildSettings.json は変えない) → 入っている物を確かめる →
        //   書き出した exe を決まった時間刻みで N フレーム動かした様子と、エディターで同じだけ再生した様子を比べる
        // 物理の世界のやり直し (BeginPlay) の確認用のシーン : showcase の Entity 0 を、落ちて回る物に押され続ける剛体にした物
        //   以前は、エディターで前に別のシーンを使った後だと物理の体の番号が変わり、書き出したゲームと 1 cm ずれた
        var determinismFolder = "Assets/_DeterminismTest";   // 名前に "Editor" を入れない (書き出しに「エディターの物」が無いかの確認が名前で見るため)
        Directory.CreateDirectory(database.FullPath(determinismFolder));
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
        var faller = World.Entities.First(e => World.Get<EntityInfo>(e).Name == "Entity 0");
        if (World.Has<Static>(faller)) World.Remove<Static>(faller);
        World.Set(faller, new Rigidbody());
        World.Get<Transform>(faller).Position = new Vector3(0, 1.74f, 0);
        World.Get<Transform>(faller).MarkDirty();
        var rigidScene = $"{determinismFolder}/showcase_rigid.scene.json";
        _app.SaveSceneTo(database.FullPath(rigidScene));
        database.Refresh();
        yield return 0;

        // ---------- SH1 : プリミティブ ----------
        var shapes = Enum.GetValues<PrimitiveShape>();
        var primitivesOk = true;
        var primitiveReport = new List<string>();
        foreach (var shape in shapes)
        {
            // 面の向き : 三角形の表 (cross(b - a, c - a)) が外を向いている (凸の形は中心から外 / トーラスは管の中心から外 / 平面は上 / クアッドは -Z)
            var mesh = Primitives.Build(shape);
            var outward = 0;
            for (int t = 0; t < mesh.Indices.Count; t += 3)
            {
                var p0 = mesh.Positions[(int)mesh.Indices[t]]; var p1 = mesh.Positions[(int)mesh.Indices[t + 1]]; var p2 = mesh.Positions[(int)mesh.Indices[t + 2]];
                var face = Vector3.Cross(p1 - p0, p2 - p0);
                var center = (p0 + p1 + p2) / 3;
                var expected = shape switch
                {
                    PrimitiveShape.Plane => Vector3.UnitY,
                    PrimitiveShape.Quad  => -Vector3.UnitZ,
                    PrimitiveShape.Torus => center - Vector3.Normalize(new Vector3(center.X, 0, center.Z)) * 0.35f,
                    _ => center,
                };
                if (Vector3.Dot(face, expected) > 0) outward++;
            }
            var triangles = mesh.Indices.Count / 3;
            primitiveReport.Add($"{shape} {mesh.Positions.Count}v/{triangles}t");
            if (outward != triangles || triangles == 0) { primitivesOk = false; Console.WriteLine($"[Test]   {shape} : {triangles - outward} triangles face inward"); }
        }
        check(primitivesOk, $"primitive meshes face outward ({string.Join(", ", primitiveReport)})");

        var primitiveCount = World.EntityCount;
        var createdPrimitives = shapes.Select(shape => _app.CreatePrimitive(shape, Entity.Null)).ToList();
        var renderers = createdPrimitives.Select(e => World.Get<MeshRenderer>(e)).ToList();
        check(World.EntityCount == primitiveCount + shapes.Length && renderers.All(r => r.Model.IsValid && r.Model.Path.StartsWith("builtin:")) &&
              World.Get<Collider>(createdPrimitives[0]).Shape == ColliderShape.Box && World.Get<Collider>(createdPrimitives[1]).Shape == ColliderShape.Sphere &&
              World.Get<Collider>(createdPrimitives[(int)PrimitiveShape.Torus]).Shape == ColliderShape.Mesh,
              "GameObject > 3D Object creates every primitive with a fitting collider");
        check(_app.Engine.Assets.LoadModel("builtin:Cube").Equals(renderers[0].Model) && _app.Engine.Assets.LoadModel("builtin:Sphere:8").Path == "builtin:Sphere:8" &&
              Primitives.Build(PrimitiveShape.Sphere, 8).Positions.Count < Primitives.Build(PrimitiveShape.Sphere).Positions.Count,
              "the same primitive is shared; a segment count makes a different mesh");
        var unknownRejected = false;
        try { _app.Engine.Assets.LoadModel("builtin:Teapot"); } catch (ArgumentException) { unknownRejected = true; }
        check(unknownRejected, "an unknown primitive is refused");
        _app.Undo();
        check(World.EntityCount == primitiveCount + shapes.Length - 1, "undo create primitive");
        _app.Redo();

        // 保存して開き直す : パスだけ (ファイルの Id は無い) / 書き出し (下) でも同じ形を作る
        var primitiveScene = $"{determinismFolder}/primitives.scene.json";
        _app.SaveSceneTo(database.FullPath(primitiveScene));
        var primitiveJson = File.ReadAllText(database.FullPath(primitiveScene));
        _app.OpenScene(database.FullPath(primitiveScene));
        yield return 0;
        check(primitiveJson.Contains("\"path\": \"builtin:Torus\"") && World.Entities.Count(e => World.Has<MeshRenderer>(e) && World.Get<MeshRenderer>(e).Model.Path.StartsWith("builtin:")) == shapes.Length,
              "a scene with primitives saves and reopens");
        database.Refresh();
        yield return 0;

        // ---------- SH2 : 自分のシェーダー ----------
        var opaqueShaderPath = $"{determinismFolder}/Bands.hlsl";
        File.WriteAllText(database.FullPath(opaqueShaderPath), string.Join("\n",
            "// @param color     Tint   (1, 0.5, 0.25, 1)",
            "// @param float     Bands  4 range(1, 16)",
            "// @param texture   Mask   white",
            "// @param texture3d Volume builtin:ValueNoise3D:16",
            "float4 Surface(SurfaceInput IN)",
            "{",
            "    float stripe = step(0.5f, frac(IN.LocalPosition.y * Bands));",
            "    float noise  = Volume.Sample(g_Sampler, IN.LocalPosition + 0.5f).r;",
            "    float3 albedo = ToLinear(Tint.rgb) * Mask.Sample(g_Sampler, IN.UV).rgb * (0.5f + 0.5f * stripe) * (0.5f + noise);",
            "    return float4(Lit(albedo, IN.Normal, IN.WorldPosition, 0.0f, 0.6f), 1.0f);",
            "}"));
        var glassShaderPath = $"{determinismFolder}/Glass.hlsl";
        File.WriteAllText(database.FullPath(glassShaderPath), string.Join("\n",
            "// @queue transparent",
            "// @cull none",
            "// @param color Tint (0.3, 0.7, 1, 0.4)",
            "float4 Surface(SurfaceInput IN) { return float4(ToLinear(Tint.rgb) * (0.6f + 0.4f * abs(IN.Normal.y)), Tint.a); }"));
        database.Refresh();
        var bands = _app.Engine.Assets.LoadShader(opaqueShaderPath);
        var glass = _app.Engine.Assets.LoadShader(glassShaderPath);
        check(bands.IsValid && bands.Error == null && bands.Parameters.Count == 4 && bands.Parameters[1].Range == new Vector2(1, 16) &&
              bands.Parameters[0].DefaultValue == new System.Numerics.Vector4(1, 0.5f, 0.25f, 1) && bands.Parameters[3].Type == ShaderParamType.Texture3D &&
              glass.IsValid && glass.Transparent && glass.Blend == ShaderBlend.Alpha && !glass.DepthWrite && glass.Cull == ShaderCull.None,
              $"shaders compile and their parameters / settings are read ({string.Join(", ", bands.Parameters.Select(p => $"{p.Name}:{p.Type}"))})");

        // マテリアル : シェーダーと値 (ファイルに書いて読み直しても同じ)
        var bandsMaterial = _app.Engine.Assets.CreateMaterialAsset(determinismFolder, "Bands");
        bandsMaterial.Shader = opaqueShaderPath;
        bandsMaterial.ShaderValues["Bands"] = 6.0f;
        bandsMaterial.ShaderValues["Tint"] = new System.Numerics.Vector4(0.2f, 0.8f, 0.4f, 1);
        bandsMaterial.Apply();
        bandsMaterial.Save();
        var glassMaterial = _app.Engine.Assets.CreateMaterialAsset(determinismFolder, "Glass");
        glassMaterial.Shader = glassShaderPath;
        glassMaterial.Apply();
        glassMaterial.Save();
        var rereadMaterial = new Material();
        rereadMaterial.FromJson(File.ReadAllText(database.FullPath(bandsMaterial.Path)));
        check(rereadMaterial.Shader == opaqueShaderPath && rereadMaterial.ShaderValues["Bands"] is float b6 && b6 == 6.0f &&
              rereadMaterial.ShaderValues["Tint"] is System.Numerics.Vector4 tint && tint.Y == 0.8f && bandsMaterial.ShaderAsset == bands,
              "a material keeps its shader and values (save / load)");
        rereadMaterial.Dispose();

        // シーン : 自分のシェーダーの立方体 2 個 + 半透明の球 1 個 → 3 個を自分のシェーダーで描く
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        var customCubeA = _app.CreatePrimitive(PrimitiveShape.Cube, Entity.Null);
        var customCubeB = _app.CreatePrimitive(PrimitiveShape.Cube, Entity.Null);
        var customSphere = _app.CreatePrimitive(PrimitiveShape.Sphere, Entity.Null);
        World.Get<Transform>(customCubeA).Position = new Vector3(-1.5f, 0.5f, 0);
        World.Get<Transform>(customCubeB).Position = new Vector3(0, 0.5f, 0);
        World.Get<Transform>(customSphere).Position = new Vector3(1.5f, 0.5f, 0);
        foreach (var e in new[] { customCubeA, customCubeB, customSphere }) World.Get<Transform>(e).MarkDirty();
        _app.AssignMaterial(customCubeA, database.Find(bandsMaterial.Path)!);
        _app.AssignMaterial(customCubeB, database.Find(bandsMaterial.Path)!);
        _app.AssignMaterial(customSphere, database.Find(glassMaterial.Path)!);
        for (int i = 0; i < 3; i++) yield return 0;
        var customDraws = _app.Engine.Graphics.CustomDrawCount;
        check(customDraws == 3 && _app.Engine.Assets.LoadTexture3D("builtin:ValueNoise3D:16") != 0 && _app.Engine.Assets.LoadTexture3D("builtin:Nothing3D") == 0,
              $"objects with shader materials are drawn by their shaders (opaque + transparent : {customDraws}), 3D noise texture");

        // コンパイルのエラー : ファイルの行番号が出る / 前の物で描き続ける / 直すと戻る
        var goodSource = File.ReadAllText(database.FullPath(opaqueShaderPath));
        File.WriteAllText(database.FullPath(opaqueShaderPath), goodSource.Replace("float stripe", "float stripe = undefinedThing;\n    float stripe2"));
        var reloadFailed = !_app.Engine.Assets.ReloadShader(opaqueShaderPath);
        for (int i = 0; i < 2; i++) yield return 0;
        var errorText = bands.Error ?? "";
        check(reloadFailed && bands.IsValid && errorText.Contains("Bands.hlsl:7:") && errorText.Contains("undefinedThing") && _app.Engine.Graphics.CustomDrawCount == 3,
              $"a compile error names the file and line, and the previous version keeps drawing ({Inspector.firstErrors(errorText).Split('\n')[0]})");
        var versionBefore = bands.Version;
        File.WriteAllText(database.FullPath(opaqueShaderPath), goodSource.Replace("// @param float     Bands  4 range(1, 16)", "// @param float     Bands  4 range(1, 16)\n// @param float     Glow   0.5"));
        check(_app.Engine.Assets.ReloadShader(opaqueShaderPath) && bands.Error == null && bands.Version == versionBefore + 1 && bands.Parameters.Count == 5,
              "fixing the file recompiles it (a new parameter appears)");

        // シェーダーを外すと共通のシェーダーに戻る
        glassMaterial.Shader = null;
        glassMaterial.Apply();
        for (int i = 0; i < 2; i++) yield return 0;
        check(_app.Engine.Graphics.CustomDrawCount == 2, "removing the shader returns the object to the standard path");
        glassMaterial.Shader = glassShaderPath;
        glassMaterial.Apply();
        glassMaterial.Save();
        var customScene = $"{determinismFolder}/custom.scene.json";
        _app.SaveSceneTo(database.FullPath(customScene));
        var customDependencies = _app.BuildWindow.Builder.CollectAssets(new BuildSettings { Scenes = { customScene } });
        check(customDependencies.Assets.Contains(opaqueShaderPath) && customDependencies.Assets.Contains(glassShaderPath) && customDependencies.Assets.Contains(bandsMaterial.Path),
              "the build includes the shaders that the scene's materials use");
        database.Refresh();
        yield return 0;

        // ---------- SH3 : 雲 ----------
        // 3D ノイズ : いつも同じ値 / 端が繋がる (繰り返しで継ぎ目が出ない) / キャッシュ
        var noise = Noise3D.Generate("PerlinWorley3D", 32);
        var noiseAgain = Noise3D.Generate("PerlinWorley3D", 32);
        double edgeDiff(int channel, bool wrap)
        {
            double sum = 0;
            for (int z = 0; z < 32; z++)
                for (int y = 0; y < 32; y++)
                {
                    int a = wrap ? 31 : 15, b = wrap ? 0 : 16;
                    sum += Math.Abs(noise[((z * 32 + y) * 32 + a) * 4 + channel] - noise[((z * 32 + y) * 32 + b) * 4 + channel]);
                }
            return sum / (32 * 32);
        }
        var tiles = Enumerable.Range(0, 4).All(c => edgeDiff(c, true) < edgeDiff(c, false) * 2.5 + 1);
        check(noise.Length == 32 * 32 * 32 * 4 && noise.AsSpan().SequenceEqual(noiseAgain) && tiles,
              $"3D noise is deterministic and tiles (wrap / inner difference : {string.Join(", ", Enumerable.Range(0, 4).Select(c => $"{edgeDiff(c, true):F1}/{edgeDiff(c, false):F1}"))})");
        var noiseCache = Path.Combine(Path.GetTempPath(), "ge_editor_test_noise");
        if (Directory.Exists(noiseCache)) Directory.Delete(noiseCache, true);
        var first = Noise3D.Load("Worley3D", 16, noiseCache);
        var second = Noise3D.Load("Worley3D", 16, noiseCache);
        check(first.Generated && !second.Generated && first.Data.AsSpan().SequenceEqual(second.Data), "3D noise is cached on disk");
        Directory.Delete(noiseCache, true);

        // 雲のシェーダー (ユーザーの volumetricCloud2.hlsl を移した物)
        var cloudShader = _app.Engine.Assets.LoadShader("Assets/Shaders/VolumetricCloud.hlsl");
        check(cloudShader.IsValid && cloudShader.ReadsDepth && cloudShader.Transparent && !cloudShader.DepthWrite && cloudShader.Blend == ShaderBlend.Premultiplied &&
              cloudShader.Cull == ShaderCull.Front && cloudShader.Parameters.Any(p => p.Name == "Volume" && p.Type == ShaderParamType.Texture3D) &&
              cloudShader.Parameters.Any(p => p.Name == "DetailNoise" && p.Type == ShaderParamType.Texture),
              $"the cloud shader compiles ({cloudShader.Error ?? $"{cloudShader.Parameters.Count} parameters, reads the scene depth"})");
        var badDepthPath = $"{determinismFolder}/BadDepth.hlsl";
        File.WriteAllText(database.FullPath(badDepthPath), "// @depth read\nfloat4 Surface(SurfaceInput IN) { return 1; }");
        database.Refresh();
        var badDepth = _app.Engine.Assets.LoadShader(badDepthPath);
        check(!badDepth.IsValid && (badDepth.Error ?? "").Contains("@depth read needs @queue transparent"), "@depth read is refused in the opaque queue");

        // 雲のシーン : 雲海 + 浮かぶ雲 2 個 = 3 個を雲のシェーダーで (深度を読む命令で) 描く
        var cloudScene = "Assets/Scenes/clouds.scene.json";
        _app.OpenScene(database.FullPath(cloudScene));
        for (int i = 0; i < 3; i++) yield return 0;
        var cloudDraws = _app.Engine.Graphics.CustomDrawCount;
        check(cloudDraws == 3, $"the clouds scene draws the cloud cubes with the cloud shader ({cloudDraws})");

        // ---------- SH4 : シェーダーグラフ ----------
        // 全部の種類のノードを 1 つのグラフに置いて (数の出力を全部足して Emission へ)、1 回のコンパイルで全部の HLSL を確かめる
        var allGraph = new ShaderGraph();
        var allOutput = allGraph.Add("Output", new System.Numerics.Vector2(2000, 0));
        var tex2D = allGraph.Add("Texture2DParameter", System.Numerics.Vector2.Zero);
        var tex3D = allGraph.Add("Texture3DParameter", System.Numerics.Vector2.Zero);
        tex3D.Values["Default"] = "builtin:ValueNoise3D:16";
        var sums = new List<(int Node, string Port)>();
        foreach (var def in ShaderGraph.Library.Values.Where(d => !d.IsOutput))
        {
            var node = def.Type switch { "Texture2DParameter" => tex2D, "Texture3DParameter" => tex3D, _ => allGraph.Add(def.Type, System.Numerics.Vector2.Zero) };
            if (def.Type == "Noise3D") node.Values["Size"] = "16";
            foreach (var input in def.Inputs.Where(p => p.Type == PortType.Texture2D)) allGraph.Connect(tex2D.Id, "Texture", node.Id, input.Name);
            foreach (var input in def.Inputs.Where(p => p.Type == PortType.Texture3D)) allGraph.Connect(tex3D.Id, "Texture", node.Id, input.Name);
            sums.AddRange(def.Outputs.Where(p => (int)p.Type < 16).Select(p => (node.Id, p.Name)));
        }
        var total = sums[0];
        foreach (var next in sums.Skip(1))
        {
            var add = allGraph.Add("Add", System.Numerics.Vector2.Zero);
            allGraph.Connect(total.Node, total.Port, add.Id, "A");
            allGraph.Connect(next.Node, next.Port, add.Id, "B");
            total = (add.Id, "Out");
        }
        var scaled = allGraph.Add("Multiply", System.Numerics.Vector2.Zero);
        allGraph.Connect(total.Node, total.Port, scaled.Id, "A");
        scaled.Values["B"] = "0.001";
        allGraph.Connect(scaled.Id, "Out", allOutput.Id, "Emission");
        var allGraphPath = $"{determinismFolder}/AllNodes{ShaderGraph.Extension}";
        File.WriteAllText(database.FullPath(allGraphPath), allGraph.ToJson());
        database.Refresh();
        var allShader = _app.Engine.Assets.LoadShader(allGraphPath);
        var allResult = allGraph.Generate();
        check(allShader.IsValid && allShader.IsGraph && allShader.Error == null && allResult.Errors.Count == 0 && database.Find(allGraphPath)?.Kind == AssetKind.ShaderGraph,
              $"every node type generates HLSL that compiles ({ShaderGraph.Library.Count} types, {allGraph.Nodes.Count} nodes : {Inspector.firstErrors(allShader.Error ?? string.Join("; ", allResult.Errors.Values)).Split('\n')[0]})");
        var reparsed = ShaderGraph.FromJson(allGraph.ToJson());
        check(reparsed.ToJson() == allGraph.ToJson() && reparsed.NextId == allGraph.NextId, "a graph saves and loads the same (.shadergraph.json)");

        // Dynamic : float2 + float → float2 / 自動の型の変え方 / 輪は繋がない
        var typeGraph = new ShaderGraph();
        var uvNode = typeGraph.Add("UV", System.Numerics.Vector2.Zero);
        var addA = typeGraph.Add("Add", System.Numerics.Vector2.Zero);
        var addB = typeGraph.Add("Add", System.Numerics.Vector2.Zero);
        typeGraph.Connect(uvNode.Id, "UV", addA.Id, "A");
        typeGraph.Connect(addA.Id, "Out", addB.Id, "A");
        var loopRefused = !typeGraph.Connect(addB.Id, "Out", addA.Id, "B");
        var typeResult = typeGraph.Generate();
        check(typeResult.OutputTypes[addA.Id][0] == 2 && typeResult.OutputTypes[addB.Id][0] == 2 && loopRefused && typeResult.Error != null && typeResult.Error.Contains("Output") &&
              ShaderGraph.Cast("x", 1, 3) == "((float3)(x))" && ShaderGraph.Cast("x", 4, 2) == "(x).xy" && ShaderGraph.Cast("x", 3, 4) == "float4(x, 1.0f)",
              "dynamic pins follow the connected size, sizes convert, loops and graphs without an Output are refused");

        // 窓 : 開く → ノードを足して繋ぐ → 保存してコンパイル → マテリアル (立方体) がそのシェーダーで描く
        var graphPath = $"{determinismFolder}/Graph{ShaderGraph.Extension}";
        File.WriteAllText(database.FullPath(graphPath), ShaderGraph.CreateDefault().ToJson());
        database.Refresh();
        var window = _app.Graph;
        check(_app.OpenShaderGraph(graphPath) && window.Graph != null && window.Graph.Nodes.Count == 3 && window.Shader is { IsValid: true, Parameters.Count: 2 },
              $"the Shader Graph window opens a graph and compiles it ({window.Shader?.Error ?? $"{window.Shader?.Parameters.Count} parameters"})");
        var outputId = window.Graph!.Nodes.First(n => n.Type == "Output").Id;
        var noiseNode = window.AddNode("GradientNoise", new System.Numerics.Vector2(100, 380))!;
        var speedNode = window.AddNode("FloatParameter", new System.Numerics.Vector2(-150, 380))!;
        window.SetValue(speedNode.Id, "Name", "Speed");
        var pannerNode = window.AddNode("Panner", new System.Numerics.Vector2(-150, 300))!;
        window.Connect(speedNode.Id, "Value", pannerNode.Id, "Time");
        window.Connect(pannerNode.Id, "UV", noiseNode.Id, "UV");
        window.Connect(noiseNode.Id, "Out", outputId, "Emission");
        var versionBeforeGraph = window.Shader!.Version;
        window.Flush();
        var graphShader = window.Shader!;
        check(graphShader.Error == null && graphShader.Version == versionBeforeGraph + 1 && graphShader.Parameters.Any(p => p.Name == "Speed") && window.Errors.Count == 0 &&
              ShaderGraph.FromJson(File.ReadAllText(database.FullPath(graphPath))).Links.Count == 5,
              $"editing in the window saves and recompiles ({string.Join(", ", graphShader.Parameters.Select(p => p.Name))}, {window.LastCompileMs:F0} ms)");
        var graphMaterial = _app.Engine.Assets.CreateMaterialAsset(determinismFolder, "GraphMaterial");
        graphMaterial.Shader = graphPath;
        graphMaterial.ShaderValues["Speed"] = 2.0f;
        graphMaterial.Apply();
        graphMaterial.Save();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        var graphCube = _app.CreatePrimitive(PrimitiveShape.Cube, Entity.Null);
        _app.AssignMaterial(graphCube, database.Find(graphMaterial.Path)!);
        for (int i = 0; i < 3; i++) yield return 0;
        check(_app.Engine.Graphics.CustomDrawCount == 1 && graphMaterial.ShaderAsset == graphShader, $"a material with the graph draws with it ({_app.Engine.Graphics.CustomDrawCount})");

        // 元に戻す / やり直す / 消す / 複製 (グラフの窓の中だけ)
        var nodesBefore = window.Graph!.Nodes.Count;
        var linksBefore = window.Graph.Links.Count;
        window.Selected.Clear();
        window.Selected.Add(pannerNode.Id);
        window.DeleteSelected();
        var afterDelete = (window.Graph!.Nodes.Count, window.Graph.Links.Count);
        window.Undo();
        var afterUndo = (window.Graph!.Nodes.Count, window.Graph.Links.Count);
        window.Redo();
        var afterRedo = (window.Graph!.Nodes.Count, window.Graph.Links.Count);
        window.Undo();
        window.Selected.Clear();
        window.Selected.Add(noiseNode.Id);
        window.DuplicateSelected();
        var afterDuplicate = window.Graph!.Nodes.Count;
        window.Undo();
        check(afterDelete == (nodesBefore - 1, linksBefore - 2) && afterUndo == (nodesBefore, linksBefore) && afterRedo == afterDelete && afterDuplicate == nodesBefore + 1 &&
              window.Graph!.Nodes.Count == nodesBefore && window.Graph.Links.Count == linksBefore,
              $"undo / redo / delete / duplicate in the graph ({afterDelete} → {afterUndo} → {afterRedo})");

        // エラー : 名前が重なるパラメーター (グラフを作る時) → 2 個のノードが赤い。コンパイルのエラー → 行からノードに戻る。前の版で描き続ける
        window.SetValue(speedNode.Id, "Name", "Roughness");
        window.Flush();
        var duplicateErrors = window.Errors.Keys.ToHashSet();
        var roughnessId = window.Graph!.Nodes.First(n => n.Type == "FloatParameter" && n.Id != speedNode.Id).Id;
        check(duplicateErrors.Contains(speedNode.Id) && duplicateErrors.Contains(roughnessId) && window.Shader!.Error != null && window.Shader.IsValid,
              "nodes with errors are reported (a parameter name used twice) and the last good version keeps drawing");
        window.SetValue(speedNode.Id, "Name", "lerp");   // HLSL の関数の名前 : グラフは通るが、コンパイルが Lerp のノードの行で失敗する
        var lerpNode = window.AddNode("Lerp", new System.Numerics.Vector2(200, 500))!;
        window.Connect(speedNode.Id, "Value", lerpNode.Id, "T");
        window.Connect(lerpNode.Id, "Out", outputId, "Metallic");
        window.Flush();
        var compileErrors = ShaderGraph.ErrorsByNode(window.Shader!.Error);
        check(window.Result?.Error == null && compileErrors.Count > 0 && compileErrors.Keys.All(id => window.Graph!.Find(id) != null) && window.Errors.Keys.Any(compileErrors.ContainsKey) && window.Shader.IsValid,
              $"a compile error is traced back to its node ({string.Join(", ", compileErrors.Select(e => $"#{e.Key} {window.Graph!.Find(e.Key)?.Type}"))} : {Inspector.firstErrors(window.Shader.Error ?? "").Split('\n')[0]})");
        window.SetValue(speedNode.Id, "Name", "Speed");
        window.Flush();
        check(window.Shader!.Error == null && window.Errors.Count == 0, "fixing the node recompiles the graph");
        var graphScene = $"{determinismFolder}/graph.scene.json";
        _app.SaveSceneTo(database.FullPath(graphScene));
        var graphDependencies = _app.BuildWindow.Builder.CollectAssets(new BuildSettings { Scenes = { graphScene } });
        check(graphDependencies.Assets.Contains(graphPath) && graphDependencies.Assets.Contains(graphMaterial.Path), "the build includes the shader graph that a material uses");
        database.Refresh();
        yield return 0;

        // ---------- AN1 : FBX を読む (自作の inflate / ノードの木 / 種類ごとの中身の確認) ----------
        // inflate を .NET の ZLibStream (比べる相手だけに使う) と比べる : 縮め方 4 通り × 大きさ 9 通り × 中身 3 通り
        var inflateRandom = new Random(7);
        var inflateCases = 0;
        var inflateWrong = new List<string>();
        foreach (var level in new[] { System.IO.Compression.CompressionLevel.NoCompression, System.IO.Compression.CompressionLevel.Fastest, System.IO.Compression.CompressionLevel.Optimal, System.IO.Compression.CompressionLevel.SmallestSize })
            foreach (var size in new[] { 0, 1, 7, 100, 1000, 65535, 65536, 70000, 300000 })
                foreach (var pattern in new[] { 0, 1, 2 })
                {
                    var raw = new byte[size];
                    if (pattern == 0) inflateRandom.NextBytes(raw);
                    else if (pattern == 1) for (int i = 0; i < size; i++) raw[i] = (byte)(i % 7 == 0 ? inflateRandom.Next(256) : i % 13);
                    else for (int i = 0; i + 4 <= size; i += 4) BitConverter.TryWriteBytes(raw.AsSpan(i), MathF.Sin(i * 0.01f) * 10);
                    inflateCases++;
                    try { if (!GameEngine.Fbx.Inflate.Zlib(FbxWriter.Zlib(raw, level), size).AsSpan().SequenceEqual(raw)) inflateWrong.Add($"{level}/{size}/{pattern}"); }
                    catch (GameEngine.Fbx.FbxFormatException ex) { inflateWrong.Add($"{level}/{size}/{pattern} : {ex.Message}"); }
                }
        // 壊したデータはエラー (FbxFormatException だけ。他の例外で落ちない)
        var packedSample = FbxWriter.Zlib(Enumerable.Range(0, 20000).Select(i => (byte)(i * 31 % 251)).ToArray());
        var corruptCaught = 0;
        for (int trial = 0; trial < 200; trial++)
        {
            var broken = (byte[])packedSample.Clone();
            broken[2 + inflateRandom.Next(broken.Length - 2)] ^= (byte)(1 + inflateRandom.Next(255));
            try { GameEngine.Fbx.Inflate.Zlib(broken, 20000); }
            catch (GameEngine.Fbx.FbxFormatException) { corruptCaught++; }
        }
        check(inflateWrong.Count == 0 && corruptCaught == 200,
              $"the own inflate matches ZLibStream ({inflateCases} cases) and rejects corrupted data ({corruptCaught} / 200){(inflateWrong.Count > 0 ? " : " + string.Join("; ", inflateWrong.Take(3)) : "")}");
        var bigRaw = new byte[16 << 20];
        for (int i = 0; i + 4 <= bigRaw.Length; i += 4) BitConverter.TryWriteBytes(bigRaw.AsSpan(i), MathF.Round(MathF.Sin(i * 0.001f) * 100, 2));
        var bigPacked = FbxWriter.Zlib(bigRaw);
        GameEngine.Fbx.Inflate.Zlib(bigPacked, bigRaw.Length);
        var inflateStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var bigBack = GameEngine.Fbx.Inflate.Zlib(bigPacked, bigRaw.Length);
        var inflateMs = System.Diagnostics.Stopwatch.GetElapsedTime(inflateStart).TotalMilliseconds;
        check(bigBack.AsSpan().SequenceEqual(bigRaw), $"inflate speed : 16 MB in {inflateMs:F0} ms ({16 / (inflateMs / 1000):F0} MB/s)");

        // サンプル (Assets > Create FBX Samples と同じ道) : 7 個とも読めて、中身の数が合う
        var fbxWritten = _app.Project.CreateFbxSamples();
        var fbxAssets = fbxWritten.ToDictionary(n => n, n => _app.Engine.Assets.LoadFbx($"{FbxSamples.Folder}/{n}"));
        string summary(string name, string label) => fbxAssets[name].Summary.FirstOrDefault(s => s.Label == label).Value ?? "";
        check(fbxWritten.Count == 9 && fbxAssets.Values.All(a => a.IsValid) &&
              database.Find($"{FbxSamples.Folder}/Arm.mod.fbx")?.Kind == AssetKind.FbxModel && database.Find($"{FbxSamples.Folder}/Arm.skl.fbx")?.Kind == AssetKind.FbxSkeleton &&
              database.Find($"{FbxSamples.Folder}/Arm_Wave.anm.fbx")?.Kind == AssetKind.FbxAnimation,
              $"the FBX samples (9 : AN1 7 + AN2 Crate / Panel) are written and read as their kinds ({string.Join(", ", fbxAssets.Select(a => $"{a.Key} {a.Value.LoadMilliseconds:F1} ms"))}){string.Join("; ", fbxAssets.Values.Where(a => !a.IsValid).Select(a => a.Error))}");
        check(summary("Arm.mod.fbx", "Vertices") == "84" && summary("Arm.mod.fbx", "Polygons") == "74 (164 triangles)" && summary("Arm.mod.fbx", "Skins").StartsWith("1 (3 bones") &&
              summary("Arm.skl.fbx", "Bones") == "4" && summary("Arm.skl.fbx", "Depth") == "4" &&
              summary("Arm_Wave.anm.fbx", "Length").StartsWith("2.000 s (60 frames") && summary("Arm_Wave.anm.fbx", "Curves") == "2 (10 keys)" &&
              summary("Robot.mod.fbx", "Meshes") == "7" && summary("Robot.mod.fbx", "FBX").StartsWith("7.5 (64-bit") &&
              summary("Robot.skl.fbx", "Bones") == "7" && summary("Robot_Walk.anm.fbx", "Animated nodes") == "5" &&
              fbxAssets["Arm.mod.fbx"].Document!.CompressedArrays > 0 && fbxAssets["Box.mod.fbx"].Document!.CompressedArrays == 0,
              "the FBX contents are counted (vertices / polygons / skin / bones / depth / length / curves, 32- and 64-bit records, compressed and plain arrays)");
        // 中の物と繋がり : 曲線 → CurveNode → 骨の "Lcl Rotation"、骨の親子、Cluster の重み
        var waveScene = fbxAssets["Arm_Wave.anm.fbx"].Scene!;
        var midBone = waveScene.OfKind("Model", "LimbNode").First(b => b.Name == "Arm_Mid");
        var midRotation = midBone.Children.FirstOrDefault(c => c.Property == "Lcl Rotation").Child;
        var midCurve = midRotation?.Children.FirstOrDefault(c => c.Property == "d|Z").Child;
        var midKeys = midCurve?.Node.ChildArray<float>("KeyValueFloat");
        var armScene = fbxAssets["Arm.mod.fbx"].Scene!;
        var weightSums = new float[84];
        foreach (var cluster in armScene.OfKind("Deformer", "Cluster"))
        {
            var idx = cluster.Node.ChildArray<int>("Indexes")!;
            var w = cluster.Node.ChildArray<double>("Weights")!;
            for (int i = 0; i < idx.Length; i++) weightSums[idx[i]] += (float)w[i];
        }
        check(midBone.Parents.Any(p => p.Parent.Name == "Arm_Root") && midKeys != null && midKeys.SequenceEqual(new[] { 0f, 40f, 0f, -40f, 0f }) &&
              weightSums.All(s => MathF.Abs(s - 1) < 1e-5f) && waveScene.FrameRate == 30 && armScene.UnitScaleFactor == 1 &&
              armScene.GlobalSettings["UpAxis"].Number() == 1 && armScene.GlobalSettings["UnitScaleFactor"].Number() == 1 && armScene.GlobalSettings["FrontAxis"].Number() == 2,   // 書いた値そのもの (読む側の既定に頼らない)
              "objects and connections : curve → curve node → bone rotation, bone parents, skin weights add up to 1, frame rate and unit");

        // 種類に合わない中身はエラー (名前の決まり)
        string fbxError(string name, byte[] data)
        {
            var path = $"{determinismFolder}/{name}";
            File.WriteAllBytes(database.FullPath(path), data);
            database.Refresh();
            return _app.Engine.Assets.LoadFbx(path).Error ?? "(no error)";
        }
        var noSkeleton = fbxError("BoxAsSkeleton.skl.fbx", FbxSamples.Box());
        var noAnimation = fbxError("SkeletonAsAnimation.anm.fbx", FbxSamples.Arm(FbxSamples.ArmPart.Skeleton));
        var noMesh = fbxError("AnimationAsModel.mod.fbx", FbxSamples.Arm(FbxSamples.ArmPart.Animation));
        check(noSkeleton.Contains("no skeleton") && noAnimation.Contains("no animation") && noMesh.Contains("no mesh"),
              $"a file whose content does not match its name is an error ({noSkeleton} / {noAnimation} / {noMesh})");
        var goodArm = FbxSamples.Arm(FbxSamples.ArmPart.Model);
        var oldVersion = (byte[])goodArm.Clone();
        BitConverter.TryWriteBytes(oldVersion.AsSpan(23), 6100);
        var brokenErrors = new[]
        {
            fbxError("Truncated.mod.fbx", goodArm[..(goodArm.Length / 2)]),
            fbxError("Garbage.mod.fbx", Enumerable.Range(0, 4000).Select(i => (byte)(i * 7919 % 256)).ToArray()),
            fbxError("Ascii.mod.fbx", System.Text.Encoding.ASCII.GetBytes("; FBX 7.4.0 project file\nFBXHeaderExtension:  {\n}\n")),
            fbxError("Old.mod.fbx", oldVersion),
            fbxError("Empty.mod.fbx", Array.Empty<byte>()),
        };
        check(brokenErrors[0].Contains("end") && brokenErrors[1].Contains("not an FBX") && brokenErrors[2].Contains("ASCII") && brokenErrors[3].Contains("6.1") && brokenErrors[4].Contains("not an FBX"),
              $"broken files are errors, not crashes ({string.Join(" / ", brokenErrors)})");
        File.WriteAllBytes(database.FullPath($"{determinismFolder}/Plain.fbx"), FbxSamples.Box());
        database.Refresh();
        check(database.Find($"{determinismFolder}/Plain.fbx")?.Kind == AssetKind.Other, "a plain .fbx (no .mod / .skl / .anm) is not an FBX asset");
        // 書き換え → 読み直し (中身が合わなくなればエラー、戻せば直る) / 名前を変えても .mod.fbx は残る
        var reloadPath = $"{determinismFolder}/Reload.mod.fbx";
        File.WriteAllBytes(database.FullPath(reloadPath), FbxSamples.Box());
        database.Refresh();
        var reloadAsset = _app.Engine.Assets.LoadFbx(reloadPath);
        var firstOk = reloadAsset.IsValid;
        File.WriteAllBytes(database.FullPath(reloadPath), FbxSamples.Arm(FbxSamples.ArmPart.Skeleton));
        var fbxReloadFailed = !_app.Engine.Assets.ReloadFbx(reloadPath) && (reloadAsset.Error ?? "").Contains("no mesh");
        File.WriteAllBytes(database.FullPath(reloadPath), FbxSamples.Box(compress: true, version: 7500));
        var reloadFixed = _app.Engine.Assets.ReloadFbx(reloadPath) && reloadAsset.Summary.Any(s => s.Value.StartsWith("7.5"));
        var fbxRenamed = database.Rename(reloadPath, "Renamed");
        check(firstOk && fbxReloadFailed && reloadFixed && fbxRenamed.EndsWith("/Renamed.mod.fbx") && _app.Engine.Assets.LoadFbx(fbxRenamed) == reloadAsset,
              $"an FBX asset reloads when its file changes and keeps its .mod.fbx name when renamed ({fbxRenamed})");
        // 大きなメッシュの時間 (300 × 300 の格子 = 9 万頂点 / 9 万の四角形、縮めた配列)
        var gridPath = $"{determinismFolder}/Grid.mod.fbx";
        var gridBytes = FbxSamples.MeshModel("Grid", FbxSamples.Grid(300, 1000), System.Numerics.Vector3.Zero, "Ground", new System.Numerics.Vector3(0.4f, 0.6f, 0.3f));
        File.WriteAllBytes(database.FullPath(gridPath), gridBytes);
        database.Refresh();
        var gridAsset = _app.Engine.Assets.LoadFbx(gridPath);
        _app.Engine.Assets.ReloadFbx(gridPath);   // 2 回目 (JIT の後) を測る
        check(gridAsset.IsValid && gridAsset.Summary.Any(s => s.Label == "Vertices" && s.Value == "90,601"),
              $"a large FBX mesh : {gridBytes.Length / 1024} KB, 90,601 vertices / 90,000 quads read and checked in {gridAsset.LoadMilliseconds:F1} ms");
        database.Refresh();
        yield return 0;

        // ---------- AN2 : FBX のモデル (.mod.fbx) を描く ----------
        // サンプルを読んでモデルにする : 頂点 / 三角形 / サブメッシュ / 大きさ (cm → m、ノードの階層) / マテリアルとテクスチャ
        GameEngine.Fbx.FbxModelData modelData(string name)
        {
            var path = $"{FbxSamples.Folder}/{name}";
            _app.Engine.Assets.LoadModel(path);
            return _app.Engine.Assets.LoadFbx(path).ModelData!;
        }
        bool near(System.Numerics.Vector3 a, System.Numerics.Vector3 b, float eps = 1e-4f) => System.Numerics.Vector3.Distance(a, b) < eps;
        var boxData = modelData("Box.mod.fbx");
        var armData = modelData("Arm.mod.fbx");
        var robotData = modelData("Robot.mod.fbx");
        var crateData = modelData("Crate.mod.fbx");
        var panelData = modelData("Panel.mod.fbx");
        check(boxData.Positions.Count == 24 && boxData.TriangleCount == 12 && near(boxData.BoundsMin, new(-0.5f, 0, -0.5f)) && near(boxData.BoundsMax, new(0.5f, 1, 0.5f)) &&
              armData.TriangleCount == 164 && near(armData.BoundsMax, new(0.2f, 3, 0.2f), 1e-3f) &&
              robotData.SubMeshes.Count == 2 && robotData.MeshCount == 7 && MathF.Abs(robotData.BoundsMin.Y - 0.05f) < 1e-4f && MathF.Abs(robotData.BoundsMax.Y - 2.11f) < 1e-4f,
              $"FBX models : vertices / triangles / sub meshes, cm → m and the node hierarchy (Robot parts under bones : {robotData.BoundsMin.Y:F3} .. {robotData.BoundsMax.Y:F3} m)");
        var crateTop = crateData.Materials.First(m => m.Name == "Top");
        var panelMaterial = panelData.Materials[0];
        check(crateData.SubMeshes.Count == 2 && crateTop.TexturePath != null && crateTop.TexturePath.Replace('\\', '/').EndsWith("Assets/Textures/Noise/fbm.png") &&
              crateData.Materials.First(m => m.Name == "Side").Color.Z > 0.7f &&
              panelMaterial.TextureEmbedded && File.Exists(panelMaterial.TexturePath) && panelMaterial.TexturePath!.Contains(Path.Combine("Library", "FbxTextures")),
              $"materials : per-polygon materials, a texture by relative path ({Path.GetFileName(crateTop.TexturePath)}), an embedded texture written to Library ({Path.GetFileName(panelMaterial.TexturePath)})");
        // Z 上 / m の FBX が地面に寝る (厚みが Y)、凹んだ 10 角形、頂点の色、法線を作った
        check(MathF.Abs(panelData.BoundsMin.Y - 0.52f) < 1e-3f && MathF.Abs(panelData.BoundsMax.Y - 0.60f) < 1e-3f && MathF.Abs(panelData.BoundsMin.X + 1.0f) < 1e-3f &&
              panelData.TriangleCount == 36 && panelData.Colors.Select(c => c.X).Distinct().Count() >= 20 && panelData.Normals.All(n => MathF.Abs(n.Length() - 1) < 1e-3f),
              $"a Z-up file in meters lies flat ({panelData.BoundsMin.Y:F2} .. {panelData.BoundsMax.Y:F2} m), PreRotation / Geometric, concave 10-gons (36 triangles), vertex colors, made normals");
        // 面の向き : エンジンは cross(b - a, c - a) が頂点の法線の側 (Primitives と同じ)
        var windingBad = 0;
        foreach (var d in new[] { boxData, armData, robotData, crateData, panelData })
            for (int t = 0; t < d.Indices.Count; t += 3)
            {
                var (pa, pb, pc) = (d.Positions[(int)d.Indices[t]], d.Positions[(int)d.Indices[t + 1]], d.Positions[(int)d.Indices[t + 2]]);
                if (System.Numerics.Vector3.Dot(System.Numerics.Vector3.Cross(pb - pa, pc - pa), d.Normals[(int)d.Indices[t]] + d.Normals[(int)d.Indices[t + 1]] + d.Normals[(int)d.Indices[t + 2]]) <= 0) windingBad++;
            }
        check(windingBad == 0, $"every FBX triangle faces the same way as the engine's (right-handed FBX → left-handed engine), {windingBad} wrong");

        // ノードの式 : 回す中心 (RotationPivot) / 大きさの中心 (ScalingPivot) / 回す順番 (RotationOrder)
        GameEngine.Fbx.FbxObject transformNode(params GameEngine.Fbx.FbxNode[] properties)
        {
            var doc = FbxWriter.Write(new[] { FbxWriter.Node("Objects").With(FbxWriter.Object("Model", 1, "N", "Null", FbxWriter.Node("Properties70").With(properties))) });
            return new GameEngine.Fbx.FbxScene(GameEngine.Fbx.FbxDocument.Read(doc)).Objects[1];
        }
        var pivoted = GameEngine.Fbx.FbxTransforms.Local(transformNode(FbxWriter.P3("Lcl Rotation", "Lcl Rotation", new(0, 90, 0)), FbxWriter.P3("RotationPivot", "Vector3D", new(1, 0, 0), "")));
        var scaledNode = GameEngine.Fbx.FbxTransforms.Local(transformNode(FbxWriter.P3("Lcl Scaling", "Lcl Scaling", new(2, 2, 2)), FbxWriter.P3("ScalingPivot", "Vector3D", new(1, 0, 0), "")));
        var xyz = GameEngine.Fbx.FbxTransforms.Local(transformNode(FbxWriter.P3("Lcl Rotation", "Lcl Rotation", new(90, 90, 0)), FbxWriter.P("RotationOrder", "enum", "", "", 0)));
        var zyx = GameEngine.Fbx.FbxTransforms.Local(transformNode(FbxWriter.P3("Lcl Rotation", "Lcl Rotation", new(90, 90, 0)), FbxWriter.P("RotationOrder", "enum", "", "", 5)));
        check(near(System.Numerics.Vector3.Transform(new(1, 0, 0), pivoted), new(1, 0, 0)) && near(System.Numerics.Vector3.Transform(new(2, 0, 0), pivoted), new(1, 0, -1)) &&
              near(System.Numerics.Vector3.Transform(new(1, 0, 0), scaledNode), new(1, 0, 0)) && near(System.Numerics.Vector3.Transform(new(2, 0, 0), scaledNode), new(3, 0, 0)) &&
              near(System.Numerics.Vector3.Transform(new(0, 1, 0), xyz), new(1, 0, 0)) && near(System.Numerics.Vector3.Transform(new(0, 1, 0), zyx), new(0, 0, 1)),
              "the FBX node formula : rotation pivot, scaling pivot and rotation order (XYZ / ZYX)");
        // 凹んだ多角形 (L の形) : 三角形の面積の合計 = 多角形の面積、外に出る三角形が無い
        var lShape = new System.Numerics.Vector3[] { new(0, 0, 0), new(2, 0, 0), new(2, 1, 0), new(1, 1, 0), new(1, 2, 0), new(0, 2, 0) };
        var lTriangles = new List<int>();
        GameEngine.Fbx.FbxModelImporter.Triangulate(lShape, lTriangles);
        var lArea = 0f;
        for (int t = 0; t < lTriangles.Count; t += 3)
            lArea += System.Numerics.Vector3.Cross(lShape[lTriangles[t + 1]] - lShape[lTriangles[t]], lShape[lTriangles[t + 2]] - lShape[lTriangles[t]]).Z / 2;
        check(lTriangles.Count == 12 && MathF.Abs(lArea - 3) < 1e-5f, $"ear clipping a concave polygon : {lTriangles.Count / 3} triangles, area {lArea:F3} (3)");

        // シーンに置く → 保存 → 開き直す (FBX のモデルが同じパスで読まれる)
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        var fbxPlaced = new[] { "Robot.mod.fbx", "Crate.mod.fbx", "Panel.mod.fbx", "Arm.mod.fbx" }
            .Select((n, i) => _app.PlaceModel(database.Find($"{FbxSamples.Folder}/{n}")!, new System.Numerics.Vector3(-3 + i * 2, 0, 3), Entity.Null)).ToList();
        for (int i = 0; i < 3; i++) yield return 0;
        var fbxPlacedNames = fbxPlaced.Select(e => World.Get<EntityInfo>(e).Name).ToList();
        var fbxScene = $"{determinismFolder}/fbx.scene.json";
        _app.SaveSceneTo(database.FullPath(fbxScene));
        _app.OpenScene(database.FullPath(fbxScene));
        for (int i = 0; i < 2; i++) yield return 0;
        var fbxReopened = World.Entities.Where(e => World.Has<MeshRenderer>(e)).Select(e => World.Get<MeshRenderer>(e).Model).ToList();
        var robotMaterials = World.Entities.Where(e => World.Has<MeshRenderer>(e) && World.Get<MeshRenderer>(e).Model.Path.EndsWith("Robot.mod.fbx")).Select(e => World.Get<MeshRenderer>(e).Materials).FirstOrDefault();
        check(robotMaterials is { Length: 2 } && robotMaterials.All(m => m != null && m.Path.StartsWith($"{FbxSamples.Folder}/Robot_Materials/")),
              $"FBX models get a material asset per sub mesh too ({(robotMaterials == null ? "none" : string.Join(", ", robotMaterials.Select(m => m?.Path)))})");
        check(fbxPlaced.All(e => e != Entity.Null) && fbxPlacedNames.SequenceEqual(new[] { "Robot", "Crate", "Panel", "Arm" }) && fbxReopened.Count == 4 &&
              fbxReopened.All(m => m.IsValid && m.Path.EndsWith(".mod.fbx")) && fbxReopened.First(m => m.Path.EndsWith("Robot.mod.fbx")).SubMeshCount == 2,
              $"FBX models are placed (names {string.Join(", ", fbxPlacedNames)}), saved and reopened");

        // 書き換え → 同じ番号のまま作り直す / 壊れた中身なら前の形のまま
        var hotPath = $"{determinismFolder}/Hot.mod.fbx";
        File.WriteAllBytes(database.FullPath(hotPath), FbxSamples.Box());
        database.Refresh();
        var hotEntity = _app.PlaceModel(database.Find(hotPath)!, System.Numerics.Vector3.Zero, Entity.Null);
        yield return 0;
        var hotBefore = _app.Engine.Assets.LoadModel(hotPath);
        File.WriteAllBytes(database.FullPath(hotPath), FbxSamples.Crate());
        var hotReloaded = _app.Engine.Assets.ReloadFbx(hotPath);
        var hotAfter = _app.Engine.Assets.LoadModel(hotPath);
        yield return 0;
        File.WriteAllBytes(database.FullPath(hotPath), FbxSamples.Arm(FbxSamples.ArmPart.Skeleton));
        var hotBroken = !_app.Engine.Assets.ReloadFbx(hotPath);
        var hotKept = _app.Engine.Assets.LoadModel(hotPath);
        yield return 0;
        check(hotEntity != Entity.Null && hotReloaded && hotBefore.SubMeshCount == 1 && hotAfter.SubMeshCount == 2 && hotBroken && hotKept.SubMeshCount == 2 &&
              hotAfter.Equals(hotKept) && new Model[] { hotBefore, hotAfter }.Select(m => m.ToString()).All(s => s.Contains("Hot.mod.fbx")),
              "changing a placed FBX file rebuilds the model in place (1 → 2 sub meshes); broken content keeps the previous model");
        // 見つからないテクスチャ : 名前で Assets から探す / 無ければ色だけ (警告)
        var foundByName = $"{determinismFolder}/ByName.mod.fbx";
        var missing = $"{determinismFolder}/Missing.mod.fbx";
        File.WriteAllBytes(database.FullPath(foundByName), FbxSamples.Crate());   // 相対パスはここからだと無い → 名前 (fbm.png) で探す
        File.WriteAllBytes(database.FullPath(missing), FbxSamples.Crate(texture: "nowhere/no_such_texture.png"));
        database.Refresh();
        var byNameTop = (_app.Engine.Assets.LoadModel(foundByName) is var _ ? _app.Engine.Assets.LoadFbx(foundByName).ModelData! : null)!.Materials.First(m => m.Name == "Top");
        var missingData = _app.Engine.Assets.LoadModel(missing) is var _ ? _app.Engine.Assets.LoadFbx(missing).ModelData! : null;
        check(byNameTop.TexturePath != null && byNameTop.TexturePath.Replace('\\', '/').EndsWith("Textures/Noise/fbm.png") &&
              missingData!.Materials.First(m => m.Name == "Top").TexturePath == null && missingData.Warnings.Any(w => w.Contains("no_such_texture.png")),
              "a texture is found by name in Assets when the path is wrong; a missing one draws the color and warns");
        // 書き出し : FBX のモデルと、それが使うテクスチャ (ファイルの物) が入る
        var fbxDependencies = _app.BuildWindow.Builder.CollectAssets(new BuildSettings { Scenes = { fbxScene } });
        check(fbxDependencies.Assets.Contains($"{FbxSamples.Folder}/Crate.mod.fbx") && fbxDependencies.Assets.Contains("Assets/Textures/Noise/fbm.png") &&
              fbxDependencies.Assets.Contains($"{FbxSamples.Folder}/Panel.mod.fbx") && !fbxDependencies.Warnings.Any(w => w.Contains("texture")),
              "the build includes FBX models and the texture files they use");
        // 時間 : 9 万頂点の格子 (面ごとの法線なので 36 万頂点になる) を読んでモデルにする
        var gridModelPath = $"{determinismFolder}/GridModel.mod.fbx";
        File.WriteAllBytes(database.FullPath(gridModelPath), FbxSamples.MeshModel("Grid", FbxSamples.Grid(300, 1000), System.Numerics.Vector3.Zero, "Ground", new(0.4f, 0.6f, 0.3f)));
        database.Refresh();
        var gridStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _app.Engine.Assets.LoadModel(gridModelPath);
        var gridTotal = System.Diagnostics.Stopwatch.GetElapsedTime(gridStart).TotalMilliseconds;
        var gridFbx = _app.Engine.Assets.LoadFbx(gridModelPath);
        check(gridFbx.ModelData!.TriangleCount == 180000,
              $"a large FBX model : read {gridFbx.LoadMilliseconds:F0} ms + triangles / vertices {gridFbx.ModelData.ImportMilliseconds:F0} ms, {gridTotal:F0} ms in all ({gridFbx.ModelData.Positions.Count:N0} vertices, 180,000 triangles)");
        _app.OpenScene(database.FullPath(fbxScene));
        database.Refresh();
        yield return 0;

        // ---------- AN3 : スケルトン (.skl.fbx) とアニメーション (.anm.fbx)、CPU で骨を動かす ----------
        Entity findChild(Entity root, string name)
        {
            var queue = new Queue<Entity>(Hierarchy.GetChildren(World, root));
            while (queue.Count > 0)
            {
                var e = queue.Dequeue();
                if (World.Has<EntityInfo>(e) && World.Get<EntityInfo>(e).Name == name) return e;
                foreach (var c in Hierarchy.GetChildren(World, e)) queue.Enqueue(c);
            }
            return Entity.Null;
        }
        System.Numerics.Vector3 worldOf(Entity e) => Hierarchy.GetWorldMatrix(World, e).Translation;
        // 曲線 : 一定 / 直線 / 3 次 (自動の傾き = 手で計算した値) / 自分で決めた傾き
        var walkScene = _app.Engine.Assets.LoadFbx($"{FbxSamples.Folder}/Robot_Walk.anm.fbx").Scene!;
        var legLBone = walkScene.OfKind("Model", "LimbNode").First(b => b.Name == "LegL");
        var legLCurve = GameEngine.Fbx.FbxCurve.From(legLBone.Children.First(c => c.Property == "Lcl Rotation").Child.Children.First(c => c.Property == "d|X").Child)!;
        GameEngine.Fbx.FbxCurve curveOf(int flags, float[] data, double[] seconds, float[] values)
        {
            var bytes = FbxWriter.Write(new[] { FbxWriter.Node("Objects").With(FbxWriter.Object("AnimationCurve", 9, "", "",
                FbxWriter.Node("KeyTime", seconds.Select(GameEngine.Fbx.FbxScene.Time).ToArray()), FbxWriter.Node("KeyValueFloat", values),
                FbxWriter.Node("KeyAttrFlags", new[] { flags }), FbxWriter.Node("KeyAttrDataFloat", data), FbxWriter.Node("KeyAttrRefCount", new[] { values.Length }))) });
            return GameEngine.Fbx.FbxCurve.From(new GameEngine.Fbx.FbxScene(GameEngine.Fbx.FbxDocument.Read(bytes)).Objects[9])!;
        }
        var constantCurve = curveOf(GameEngine.Fbx.FbxCurve.Constant, new float[4], new[] { 0.0, 1.0 }, new[] { 2f, 6f });
        var linearCurve = curveOf(GameEngine.Fbx.FbxCurve.Linear, new float[4], new[] { 0.0, 1.0 }, new[] { 2f, 6f });
        var userCurve = curveOf(GameEngine.Fbx.FbxCurve.Cubic | GameEngine.Fbx.FbxCurve.TangentUser, new[] { 8f, 8f, 0f, 0f }, new[] { 0.0, 1.0 }, new[] { 0f, 0f });
        check(MathF.Abs(legLCurve.Evaluate(0.125) - 15.625f) < 1e-3f && legLCurve.Evaluate(0.25) == 0 && MathF.Abs(legLCurve.Evaluate(0.5) + 25) < 1e-4f &&
              constantCurve.Evaluate(0.7) == 2 && MathF.Abs(linearCurve.Evaluate(0.25) - 3) < 1e-5f && MathF.Abs(userCurve.Evaluate(0.5)) < 1e-5f && MathF.Abs(userCurve.Evaluate(0.25) - 0.75f) < 1e-4f,
              $"FBX curves : cubic with auto tangents (LegL at 0.125 s = {legLCurve.Evaluate(0.125):F3}, 15.625 by hand), constant, linear, user tangents (0.25 s = {userCurve.Evaluate(0.25):F4}, 0.75 by hand)");
        // スケルトン : 根の Null + 骨、親、休みの姿勢 (cm → m)
        var robotSkeleton = _app.Engine.Assets.LoadSkeleton($"{FbxSamples.Folder}/Robot.skl.fbx");
        var armSkeleton = _app.Engine.Assets.LoadSkeleton($"{FbxSamples.Folder}/Arm.skl.fbx");
        var legLIndex = robotSkeleton.IndexOf("LegL");
        check(robotSkeleton.Bones.Count == 8 && robotSkeleton.Bones[0].Name == "Robot" && !robotSkeleton.Bones[0].IsBone && robotSkeleton.Bones[robotSkeleton.Bones[legLIndex].Parent].Name == "Hips" &&
              near(robotSkeleton.Bones[legLIndex].BindGlobal.Translation, new(0.14f, 0.95f, 0)) && armSkeleton.Bones.Count == 4 &&
              near(armSkeleton.Bones[3].BindGlobal.Translation, new(0, 3, 0)),
              $"skeletons : {robotSkeleton.Bones.Count} nodes (Null root + 7 bones), parents, bind pose in meters (LegL {robotSkeleton.Bones[legLIndex].BindGlobal.Translation:F2})");
        // アニメーション : 長さ / 刻み / 動く骨
        var waveClip = _app.Engine.Assets.LoadAnimationClip($"{FbxSamples.Folder}/Arm_Wave.anm.fbx");
        var walkClip = _app.Engine.Assets.LoadAnimationClip($"{FbxSamples.Folder}/Robot_Walk.anm.fbx");
        check(waveClip.Duration == 2 && waveClip.FrameCount == 61 && waveClip.Tracks.Count == 2 && waveClip.TrackIndex("Arm_Mid") >= 0 && waveClip.Tracks.All(t => t.HasRotation) &&
              walkClip.Duration == 1 && walkClip.FrameCount == 31 && walkClip.Tracks.Count == 5 && walkClip.Tracks[walkClip.TrackIndex("Hips")].HasTranslation,
              $"clips : Wave {waveClip.Duration} s / {waveClip.FrameCount} frames / {waveClip.Tracks.Count} tracks, Walk {walkClip.Duration} s / {walkClip.Tracks.Count} tracks");

        // 動く物を作る (.skl.fbx をシーンに落とすのと同じ) : 骨のエンティティ + 部品 + クリップ
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        var robotRoot = _app.CreateAnimated(database.Find($"{FbxSamples.Folder}/Robot.skl.fbx")!, System.Numerics.Vector3.Zero, Entity.Null);
        var armRoot = _app.CreateAnimated(database.Find($"{FbxSamples.Folder}/Arm.skl.fbx")!, new System.Numerics.Vector3(2, 0, 0), Entity.Null);
        World.Get<Animator>(armRoot).Time = 0.5f;
        for (int i = 0; i < 3; i++) yield return 0;
        var robotAnimator = World.Get<Animator>(robotRoot);
        var legLBox = findChild(robotRoot, "LegLBox");
        var robotParts = new[] { "Pelvis", "Torso", "HeadBox", "ArmLBox", "ArmRBox", "LegLBox", "LegRBox" }.Select(n => findChild(robotRoot, n)).ToList();
        var expectedLeg = new System.Numerics.Vector3(0.14f, 0.95f - 0.45f * MathF.Cos(25 * MathF.PI / 180), 0.45f * MathF.Sin(25 * MathF.PI / 180));
        check(robotAnimator.Clip == walkClip && robotAnimator.BoundBoneCount == 8 && robotParts.All(p => p != Entity.Null && World.Has<MeshRenderer>(p) && World.Get<MeshRenderer>(p).Model.Path.Contains(".mod.fbx#")) &&
              World.Get<Transform>(legLBox).Parent == findChild(robotRoot, "LegL") && near(worldOf(legLBox), expectedLeg, 1e-3f),
              $"a rigid hierarchical model : 8 bones, 7 parts under their bones, the walk at 0 s puts the left leg at {worldOf(legLBox):F3} (by hand {expectedLeg:F3})");
        var armEnd = findChild(armRoot, "Arm_End");
        var expectedEnd = new System.Numerics.Vector3(2 - MathF.Sin(40 * MathF.PI / 180) - MathF.Sin(100 * MathF.PI / 180), 1 + MathF.Cos(40 * MathF.PI / 180) + MathF.Cos(100 * MathF.PI / 180), 0);
        check(World.Get<Animator>(armRoot).Clip == waveClip && World.Get<Animator>(armRoot).ShowBones == false && near(worldOf(armEnd), expectedEnd, 1e-3f),
              $"bone rotations go through the hierarchy : the wave at 0.5 s puts Arm_End at {worldOf(armEnd):F3} (by hand {expectedEnd:F3})");
        // 元に戻す (作った全部が消える) / やり直す (戻って、骨も見つかる)
        var countWithRobot = World.EntityCount;
        _app.Undo();
        var animAfterUndo = World.EntityCount;
        _app.Redo();
        for (int i = 0; i < 2; i++) yield return 0;
        var redoRobot = World.Entities.FirstOrDefault(e => World.Has<Animator>(e) && World.Get<Animator>(e).Skeleton == armSkeleton);
        check(countWithRobot - animAfterUndo == 1 + 4 + 1 && World.EntityCount == countWithRobot && redoRobot != Entity.Null && World.Get<Animator>(redoRobot).BoundBoneCount == 4,
              $"creating an animated object is one undo step (removed {countWithRobot - animAfterUndo} : root + 4 bones + the skinned mesh) and redo restores it");
        armRoot = redoRobot;
        // 再生 : 時間が進む (決まった刻み)、ループ、止めると元に戻る
        Time.CaptureDeltaTime = 1.0f / 30;
        _app.TogglePlay();
        for (int i = 0; i < 45; i++) yield return 0;
        var playedTime = World.Get<Animator>(World.Entities.First(e => World.Has<Animator>(e) && World.Get<Animator>(e).Clip == walkClip)).Time;
        var bonesWritten = _app.Engine.AnimationStats.BonesWritten;
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;
        var stoppedTime = World.Get<Animator>(World.Entities.First(e => World.Has<Animator>(e) && World.Get<Animator>(e).Clip == walkClip)).Time;
        check(playedTime > 0.3f && playedTime < 0.8f && bonesWritten > 0 && stoppedTime == 0,
              $"playing advances the time and loops (walk 1 s after ~45 frames : {playedTime:F3} s, {bonesWritten} bones written in a frame) and stopping restores it");
        // 保存 → 開き直す (スケルトン / クリップ / 部品のモデル xxx.mod.fbx#ノード が戻る)
        var animScene = $"{determinismFolder}/anim.scene.json";
        _app.SaveSceneTo(database.FullPath(animScene));
        var animJson = File.ReadAllText(database.FullPath(animScene));
        _app.OpenScene(database.FullPath(animScene));
        for (int i = 0; i < 3; i++) yield return 0;
        var reopenedAnimators = World.Entities.Where(e => World.Has<Animator>(e)).ToList();
        check(reopenedAnimators.Count == 2 && reopenedAnimators.All(e => World.Get<Animator>(e).Skeleton != null && World.Get<Animator>(e).Clip != null && World.Get<Animator>(e).BoundBoneCount == World.Get<Animator>(e).Skeleton!.Bones.Count) &&
              animJson.Contains("Robot.mod.fbx#LegLBox") && animJson.Contains("\"guid\""),
              "an animated scene saves and reopens (skeleton / clip / part models by id with #node)");
        // クリップを書き換える → 同じ物の中身が変わる (Animator が持ったまま)
        var hotClipPath = $"{determinismFolder}/Hot_Wave.anm.fbx";
        File.WriteAllBytes(database.FullPath(hotClipPath), FbxSamples.Arm(FbxSamples.ArmPart.Animation));
        database.Refresh();
        var hotClip = _app.Engine.Assets.LoadAnimationClip(hotClipPath);
        var hotVersion = hotClip.Version;
        File.WriteAllBytes(database.FullPath(hotClipPath), FbxSamples.Robot(FbxSamples.ArmPart.Animation));
        _app.Engine.Assets.ReloadFbx(hotClipPath);
        check(hotClip.Version == hotVersion + 1 && hotClip.Tracks.Count == 5 && hotClip.Duration == 1,
              "changing an .anm.fbx file updates the same clip in place (2 → 5 tracks)");
        // 時間 : 100 体の Robot (骨 8 本) を動かす
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 100; i++) _app.CreateAnimated(database.Find($"{FbxSamples.Folder}/Robot.skl.fbx")!, new System.Numerics.Vector3(i % 10 * 1.2f - 6, 0, i / 10 * 1.2f), Entity.Null);
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 10; i++) yield return 0;
        var animationMs = new List<double>();
        for (int i = 0; i < 60; i++) { yield return 0; animationMs.Add(_app.Engine.AnimationStats.Milliseconds); }
        var stats = _app.Engine.AnimationStats;
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        check(stats.Animators == 100 && stats.BonesWritten == 500,
              $"100 animated robots : {stats.Animators} animators, {stats.BonesWritten} bones written per frame, animation {animationMs.Average():F3} ms (max {animationMs.Max():F3}), C# update {_app.Engine.UpdateMilliseconds:F3} ms");
        _app.OpenScene(database.FullPath(animScene));
        database.Refresh();
        yield return 0;

        // ---------- AN4 : GPU スキニング ----------
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        var skinRoot = _app.CreateAnimated(database.Find($"{FbxSamples.Folder}/Arm.skl.fbx")!, System.Numerics.Vector3.Zero, Entity.Null);
        var skinPart = findChild(skinRoot, "Arm");
        World.Get<Animator>(skinRoot).Time = 0;
        for (int i = 0; i < 3; i++) yield return 0;
        var armSkin = _app.Engine.Assets.GetSkin(World.Get<MeshRenderer>(skinPart).Model)!;
        // 休みの姿勢 : GPU の頂点 = 休みの姿勢の頂点
        _app.Engine.RequestSkinReadback(skinPart);
        for (int i = 0; i < 3; i++) yield return 0;
        var bindRead = _app.Engine.ReadSkinReadback(armSkin.BindPositions.Count);
        var bindError = bindRead.Length == armSkin.BindPositions.Count ? bindRead.Select((v, i) => System.Numerics.Vector3.Distance(v.Position, armSkin.BindPositions[i])).Max() : float.MaxValue;
        check(World.Has<SkinnedMesh>(skinPart) && World.Get<SkinnedMesh>(skinPart).BoundBoneCount == 3 && armSkin.BoneNames.Count == 3 && bindError < 1e-4f,
              $"a skinned part : 3 bones bound, the GPU output in the bind pose equals the bind vertices ({bindRead.Length} vertices, max error {bindError:G3})");
        // 振りの 0.5 秒 : 上の輪 (休みの姿勢で高さ 3 m。先の骨に重み 1) の中心 = Arm_End (手で計算)
        World.Get<Animator>(skinRoot).Time = 0.5f;
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Engine.RequestSkinReadback(skinPart);
        for (int i = 0; i < 3; i++) yield return 0;
        var poseRead = _app.Engine.ReadSkinReadback(armSkin.BindPositions.Count);
        var topRing = Enumerable.Range(0, armSkin.BindPositions.Count).Where(i => MathF.Abs(armSkin.BindPositions[i].Y - 3) < 1e-3f).ToList();
        var topCenter = topRing.Aggregate(System.Numerics.Vector3.Zero, (acc, i) => acc + poseRead[i].Position) / topRing.Count;
        var expectedTop = new System.Numerics.Vector3(-MathF.Sin(40 * MathF.PI / 180) - MathF.Sin(100 * MathF.PI / 180), 1 + MathF.Cos(40 * MathF.PI / 180) + MathF.Cos(100 * MathF.PI / 180), 0);
        check(poseRead.Length == armSkin.BindPositions.Count && topRing.Count > 0 && near(topCenter, expectedTop, 2e-3f),
              $"GPU skinning bends the mesh with the bones : the top ring at 0.5 s is centered at {topCenter:F3} (Arm_End by hand {expectedTop:F3})");
        // CPU で同じ計算 (重み付きの行列) と比べる : 全部の頂点
        System.Numerics.Matrix4x4.Invert(Hierarchy.GetWorldMatrix(World, skinPart), out var partInverse);
        var bones = armSkin.BoneNames.Select(n => findChild(skinRoot, n)).ToList();
        var cpuError = 0f;
        var normalError = 0f;
        for (int v = 0; v < armSkin.BindPositions.Count; v++)
        {
            var (b0, b1, b2, b3) = armSkin.BoneIndices[v];
            var w = armSkin.BoneWeights[v];
            var expected = System.Numerics.Vector3.Zero;
            foreach (var (bi, weight) in new[] { (b0, w.X), (b1, w.Y), (b2, w.Z), (b3, w.W) })
            {
                if (weight <= 0) continue;
                var m = bi < bones.Count ? armSkin.InverseBind[bi] * Hierarchy.GetWorldMatrix(World, bones[bi]) * partInverse : System.Numerics.Matrix4x4.Identity;
                expected += weight * System.Numerics.Vector3.Transform(armSkin.BindPositions[v], m);
            }
            cpuError = MathF.Max(cpuError, System.Numerics.Vector3.Distance(expected, poseRead[v].Position));
            normalError = MathF.Max(normalError, MathF.Abs(poseRead[v].Normal.Length() - 1));
        }
        check(cpuError < 1e-3f && normalError < 1e-3f,
              $"GPU = CPU for every vertex (the same weighted bone matrices) : max error {cpuError * 1000:F3} mm, normals unit length (max error {normalError:G2})");
        // 姿勢が同じなら曲げ直さない / 変わった物だけ
        World.Get<Animator>(skinRoot).Time = 0.5f;
        for (int i = 0; i < 3; i++) yield return 0;
        var idleStats = _app.Engine.SkinningStats;
        World.Get<Animator>(skinRoot).Time = 0.75f;
        yield return 0;
        yield return 0;
        var movedStats = _app.Engine.SkinningStats;
        check(idleStats.Objects == 1 && idleStats.GpuInstances == 0 && movedStats.GpuInstances == 1 && movedStats.GpuVertices == armSkin.BindPositions.Count,
              $"the GPU skins only when the pose changes (still : {idleStats.GpuInstances} instances, moved : {movedStats.GpuInstances} instance / {movedStats.GpuVertices} vertices)");
        // 元に戻す / やり直す、保存して開き直す : また曲がる
        _app.Undo();
        yield return 0;
        _app.Redo();
        for (int i = 0; i < 3; i++) yield return 0;
        var redoPart = World.Entities.FirstOrDefault(e => World.Has<SkinnedMesh>(e));
        var skinScene = $"{determinismFolder}/skin.scene.json";
        _app.SaveSceneTo(database.FullPath(skinScene));
        _app.OpenScene(database.FullPath(skinScene));
        foreach (var e in World.Entities.Where(e => World.Has<Animator>(e)).ToList()) World.Get<Animator>(e).Time = 0.3f;
        for (int i = 0; i < 3; i++) yield return 0;
        var reopenedPart = World.Entities.FirstOrDefault(e => World.Has<SkinnedMesh>(e));
        check(redoPart != Entity.Null && reopenedPart != Entity.Null && World.Get<SkinnedMesh>(reopenedPart).BoundBoneCount == 3 && _app.Engine.SkinningStats.Objects == 1,
              "a skinned object survives undo / redo and save / reopen (bones bound, skinned again)");
        // 時間 : 細かい腕 (周り 64 × 縦 96 = 約 1.9 万頂点) を 100 本、再生
        foreach (var (name, data) in new[] { ("Dense.mod.fbx", FbxSamples.Arm(FbxSamples.ArmPart.Model, sides: 64, rings: 96)), ("Dense.skl.fbx", FbxSamples.Arm(FbxSamples.ArmPart.Skeleton)), ("Dense_Wave.anm.fbx", FbxSamples.Arm(FbxSamples.ArmPart.Animation)) })
            File.WriteAllBytes(database.FullPath($"{determinismFolder}/{name}"), data);
        database.Refresh();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 100; i++) _app.CreateAnimated(database.Find($"{determinismFolder}/Dense.skl.fbx")!, new System.Numerics.Vector3(i % 10 * 1.0f - 5, 0, i / 10 * 1.0f), Entity.Null);
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 10; i++) yield return 0;
        var skinMs = new List<double>();
        var skinGpuMs = new List<double>();
        for (int i = 0; i < 60; i++) { yield return 0; skinMs.Add(_app.Engine.SkinningStats.Milliseconds); if (_app.Engine.SkinningStats.GpuMilliseconds > 0) skinGpuMs.Add(_app.Engine.SkinningStats.GpuMilliseconds); }
        var denseStats = _app.Engine.SkinningStats;
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        check(denseStats.Objects == 100 && denseStats.GpuInstances == 100 && denseStats.GpuVertices > 1_500_000 && skinGpuMs.Count > 30,
              $"100 dense skinned arms : {denseStats.GpuInstances} instances / {denseStats.GpuVertices:N0} vertices skinned on the GPU per frame in {(skinGpuMs.Count > 0 ? skinGpuMs.Average() : 0):F3} ms (max {(skinGpuMs.Count > 0 ? skinGpuMs.Max() : 0):F3}, {skinGpuMs.Count} frames), " +
              $"C# {skinMs.Average():F3} ms (max {skinMs.Max():F3}) for {denseStats.Matrices} bone matrices");
        _app.OpenScene(database.FullPath(skinScene));
        database.Refresh();
        yield return 0;

        // ---------- AN5 : プレビューの窓 ----------
        for (int i = 0; i < 2; i++) yield return 0;
        var sceneItems = _app.Engine.DrawItemCount(0);
        var sceneObjects = _app.Engine.RenderObjectCount;
        var sceneEntities = World.EntityCount;
        var preview = _app.Preview;
        var previewOpened = _app.OpenPreview($"{FbxSamples.Folder}/Arm_Wave.anm.fbx");
        for (int i = 0; i < 3; i++) yield return 0;
        var previewView = preview.Preview?.View ?? 0;
        check(previewOpened && preview.IsOpen && preview.ModelPath == $"{FbxSamples.Folder}/Arm.mod.fbx" && preview.SkeletonPath == $"{FbxSamples.Folder}/Arm.skl.fbx" &&
              preview.ClipPath == $"{FbxSamples.Folder}/Arm_Wave.anm.fbx" && preview.BoneEntities.Count == 4 && preview.Parts.Count == 1 && previewView > 0,
              $"opening Arm_Wave.anm.fbx finds Arm.mod.fbx + Arm.skl.fbx (4 bones, 1 part, view {previewView})");
        check(_app.Engine.DrawItemCount(previewView) == 1 && _app.Engine.DrawItemCount(0) == sceneItems && _app.Engine.RenderObjectCount == sceneObjects + 1 && World.EntityCount == sceneEntities,
              $"the preview world is separate : 1 draw in the window, scene draws {_app.Engine.DrawItemCount(0)} (before {sceneItems}), scene entities {World.EntityCount} (before {sceneEntities})");
        // 時間のバーを動かす : 先の骨が動く (0 秒はまっすぐ / 0.5 秒は手で計算した位置)
        var pvArmEnd = preview.Skeleton!.IndexOf("Arm_End");
        preview.Playing = false;
        preview.Time = 0;
        for (int i = 0; i < 3; i++) yield return 0;
        var pvEndAt0 = Hierarchy.GetWorldMatrix(preview.Preview!.World, preview.BoneEntities[pvArmEnd]).Translation;
        preview.Time = 0.5f;
        for (int i = 0; i < 3; i++) yield return 0;
        var pvEndAtHalf = Hierarchy.GetWorldMatrix(preview.Preview!.World, preview.BoneEntities[pvArmEnd]).Translation;
        var pvExpectedEnd = new System.Numerics.Vector3(-MathF.Sin(40 * MathF.PI / 180) - MathF.Sin(100 * MathF.PI / 180), 1 + MathF.Cos(40 * MathF.PI / 180) + MathF.Cos(100 * MathF.PI / 180), 0);
        check(near(pvEndAt0, new System.Numerics.Vector3(0, 3, 0), 1e-3f) && near(pvEndAtHalf, pvExpectedEnd, 2e-3f),
              $"moving the time bar moves the bones : Arm_End {pvEndAt0:F3} at 0 s, {pvEndAtHalf:F3} at 0.5 s (by hand {pvExpectedEnd:F3})");
        // 窓の物も GPU で曲げる (シーンは編集中で止まっている)
        preview.Time = 0.75f;
        yield return 0;   // 窓の世界はシーンの後 (このフックの後) に動くので、1 フレーム後に前のフレームの数が読める
        var previewSkin = _app.Engine.SkinningStats;
        check(preview.Preview!.SkinnedObjects == 1 && previewSkin.GpuInstances == 1 && previewSkin.GpuVertices == 242,
              $"the window's skinned arm is bent on the GPU ({previewSkin.GpuInstances} instance / {previewSkin.GpuVertices} vertices when only the window moves)");
        // 再生 : 時間が進む
        Time.CaptureDeltaTime = 1.0f / 60;
        preview.Time = 0;
        preview.Playing = true;
        for (int i = 0; i < 12; i++) yield return 0;
        var pvPlayedTime = preview.Time;
        preview.Playing = false;
        Time.CaptureDeltaTime = 0;
        check(pvPlayedTime > 0.1f && pvPlayedTime < 0.3f && !_app.Engine.IsPlaying, $"Play advances the window's clip while the scene stays in edit mode ({pvPlayedTime:F3} s after 12 frames)");
        // 骨を選ぶ / 骨と法線の線
        preview.SelectBone("Arm_Mid");
        preview.ShowBones = true;
        preview.ShowNormals = true;
        yield return 0;
        yield return 0;
        check(preview.SelectedBone == preview.Skeleton!.IndexOf("Arm_Mid") && preview.BoneLineCount == 3 && preview.NormalLineCount == 242,
              $"bone tree selection and lines : Arm_Mid selected, {preview.BoneLineCount} bone lines, {preview.NormalLineCount} normals (skinned on the CPU like the GPU)");
        // モデルだけ (.mod.fbx) : マテリアルの一覧と数
        _app.OpenPreview($"{FbxSamples.Folder}/Box.mod.fbx");
        for (int i = 0; i < 3; i++) yield return 0;
        check(preview.SkeletonPath == null && preview.ModelData is { Materials.Count: 1 } pvBoxData && pvBoxData.Materials[0].Name == "Red" && preview.Preview!.World.Has<MeshRenderer>(preview.Root) &&
              _app.Engine.DrawItemCount(preview.Preview!.View) == 1 && preview.NormalLineCount == pvBoxData.Positions.Count,
              $"a model alone : {preview.ModelData?.Positions.Count} vertices / {preview.ModelData?.TriangleCount} triangles, material {preview.ModelData?.Materials.FirstOrDefault()?.Name}, {preview.NormalLineCount} normals");
        // スケルトン (.skl.fbx) : 同じ名前のモデルの部品が骨に付く
        _app.OpenPreview($"{FbxSamples.Folder}/Robot.skl.fbx");
        for (int i = 0; i < 3; i++) yield return 0;
        check(preview.BoneEntities.Count == 8 && preview.Skeleton!.Bones.Count == 8 && preview.Parts.Count == 7 && preview.ClipPath == $"{FbxSamples.Folder}/Robot_Walk.anm.fbx" && _app.Engine.DrawItemCount(preview.Preview!.View) == 7,
              $"a skeleton : {preview.BoneEntities.Count} bones (with the Robot null), {preview.Parts.Count} parts from Robot.mod.fbx, clip {Path.GetFileName(preview.ClipPath ?? "")}");
        // 閉じる : 描く物が残らない
        var closedView = preview.Preview!.View;
        preview.Close();
        yield return 0;
        yield return 0;
        check(!preview.IsOpen && _app.Engine.Graphics.Previews.Count == 0 && _app.Engine.DrawItemCount(closedView) == 0 && _app.Engine.RenderObjectCount == sceneObjects &&
              _app.Engine.DrawItemCount(0) == sceneItems,
              $"closing the window leaves nothing to draw (render objects {_app.Engine.RenderObjectCount} = before {sceneObjects})");

        var builder = _app.BuildWindow.Builder;
        var buildFolder = Path.Combine(Path.GetTempPath(), "ge_editor_test_build");
        if (Directory.Exists(buildFolder)) Directory.Delete(buildFolder, true);
        var buildSettings = new BuildSettings
        {
            ProductName = "Test Game", Width = 640, Height = 360, VSync = false, OutputFolder = buildFolder,
            Scenes = { "Assets/Scenes/showcase.scene.json", "Assets/Scenes/physics.scene.json", "Assets/Scenes/particles.scene.json", rigidScene, primitiveScene, customScene, cloudScene, graphScene, fbxScene, animScene, skinScene, "Assets/Scenes/objects_demo.scene.json", "Assets/Scenes/userdata_demo.scene.json", CutsceneSamples.ScenePath },   // v1.21 GO4 : 物とアセットの参照の見本 / v2.0 UD3 : UserData の見本 / v4.0 : カットシーンの見本
        };
        var dependencies = builder.CollectAssets(buildSettings);
        var included = dependencies.Assets;
        check(included.Contains("Assets/Models/obj/box.obj") && included.Contains("Assets/Models/obj/box.mtl") && included.Contains("Assets/Models/obj/rock.obj") &&
              included.Any(a => a.EndsWith("Tomimi.pmx")) && included.Any(a => a.EndsWith("/tex/face.png")),
              $"dependencies : models, .mtl and pmx textures ({included.Count} assets)");
        check(!included.Any(a => a.EndsWith("ReadMe.txt") || a.EndsWith(".vmd")), "dependencies : unused assets are not included");
        check(!dependencies.Warnings.Any(w => w.Contains("builtin:")), "dependencies : primitives need no files (no warnings)");   // SH1
        // v1.3 : exe のアイコン (Project Settings の Icon)。赤い 40x30 の画像 (正方形でない : 透明の余白を足して正方形にする)
        var iconAsset = "Assets/_IconTest/red.png";
        Directory.CreateDirectory(database.FullPath("Assets/_IconTest"));
        using (var red = new System.Drawing.Bitmap(40, 30))
        {
            using (var g = System.Drawing.Graphics.FromImage(red)) g.Clear(System.Drawing.Color.FromArgb(255, 230, 20, 20));
            red.Save(database.FullPath(iconAsset), System.Drawing.Imaging.ImageFormat.Png);
        }
        database.Refresh();
        var settingsFile = Path.Combine(database.ProjectRoot, ProjectSettings.FileName);
        var settingsBackup = File.Exists(settingsFile) ? File.ReadAllBytes(settingsFile) : null;
        var iconSettings = settingsBackup != null ? ProjectSettings.Load(settingsFile) : new ProjectSettings();
        iconSettings.Icon = iconAsset;
        iconSettings.Save(settingsFile);
        var buildTask = Task.Run(() => builder.Build(buildSettings, dependencies));
        while (!buildTask.IsCompleted) yield return 0;
        var build = buildTask.Result;
        if (settingsBackup != null) File.WriteAllBytes(settingsFile, settingsBackup); else File.Delete(settingsFile);   // 元に戻す
        check(build.Ok && File.Exists(build.ExePath), $"build the game ({(build.Ok ? $"{build.FileCount} files, {build.Bytes / 1024 / 1024} MB, {build.TotalMs / 1000:F1} s" : build.Error)})");
        if (!build.Ok) yield break;
        var diskFiles = Directory.EnumerateFiles(buildFolder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(buildFolder, f).Replace('\\', '/')).ToList();
        // v1.3 : Data / Shader / Game.dll は Data.pak の中 (ディスクには無い)。下の確かめは pak の中の名前も入れて行う
        List<string> pakNames;
        using (var pak = new Pak.Reader(Path.Combine(buildFolder, Pak.FileName))) pakNames = pak.Entries.Select(e => e.Name).ToList();
        check(diskFiles.Contains(Pak.FileName) && !diskFiles.Any(f => f.StartsWith("Data/") || f.StartsWith("Shader/") || f == "Game.dll") &&
              pakNames.Contains("Game.dll") && pakNames.Contains("Data/player.json") && build.PakBytes < build.PakOriginalBytes,
              $"Data / Shader / Game.dll are packed into Data.pak ({build.PakFiles} files, {build.PakUniqueFiles} unique, " +
              $"{build.PakOriginalBytes / 1024.0 / 1024.0:F1} MB -> {build.PakBytes / 1024.0 / 1024.0:F1} MB, {build.PackMs:F0} ms)");
        var pakBytes = File.ReadAllBytes(Path.Combine(buildFolder, Pak.FileName));
        check(System.Text.Encoding.UTF8.GetString(pakBytes).IndexOf("GameEngineScene", StringComparison.Ordinal) < 0 &&
              System.Text.Encoding.UTF8.GetString(pakBytes).IndexOf("showcase", StringComparison.Ordinal) < 0,
              "Data.pak does not show file names or scene text when opened directly");
        check(!diskFiles.Any(f => f.StartsWith("dotnet/") && (f.Contains("PresentationFramework") || f.Contains("/ja/") || f.EndsWith("createdump.exe"))),
              $".NET is trimmed (no WPF / translations / debugging tools) : {build.DotnetBytes / 1024.0 / 1024.0:F1} MB");
        // アイコン : 7 つの大きさ。真ん中は赤 (正方形にした余白の外)
        var iconSizes = ExeIcon.ReadSizes(build.ExePath);
        System.Drawing.Color iconCenter;
        using (var extracted = System.Drawing.Icon.ExtractIcon(build.ExePath, 0, 48)!) using (var bitmap = extracted.ToBitmap()) iconCenter = bitmap.GetPixel(24, 24);
        check(build.IconFile == iconAsset && iconSizes.Order().SequenceEqual(ExeIcon.Sizes.Order()) && iconCenter.R > 200 && iconCenter.G < 60 && iconCenter.A > 200,
              $"the exe has the icon from Project Settings ({string.Join("/", iconSizes)} px, center {iconCenter.R},{iconCenter.G},{iconCenter.B})");
        Directory.Delete(database.FullPath("Assets/_IconTest"), true);
        File.Delete(database.FullPath("Assets/_IconTest") + ".meta");
        database.Refresh();
        var builtFiles = diskFiles.Concat(pakNames).ToList();
        // dotnet (同梱の .NET) は除いて調べる (.NET の WinForms に System.Windows.Forms.Design.Editors.dll があるため。Package 化で足した)
        check(!builtFiles.Where(f => !f.StartsWith("dotnet/")).Any(f => f.Contains("Editor", StringComparison.OrdinalIgnoreCase) || f.Contains("ImGui", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pdb")) &&
              builtFiles.Contains("Game.dll") && builtFiles.Contains("RHI.dll") && builtFiles.Contains("Shader/hlslTemplate.shader") && builtFiles.Contains("Data/player.json"),
              "the build has the player, engine, game code and shaders, and no editor files");
        // .NET を入れていない PC でも動くように、exe の隣の dotnet に .NET (hostfxr / coreclr / WinForms) と OpenMP (vcomp140.dll) が入る
        check(builtFiles.Any(f => f.StartsWith("dotnet/host/fxr/") && f.EndsWith("/hostfxr.dll")) &&
              builtFiles.Any(f => f.StartsWith("dotnet/shared/Microsoft.NETCore.App/") && f.EndsWith("/coreclr.dll")) &&
              builtFiles.Any(f => f.StartsWith("dotnet/shared/Microsoft.WindowsDesktop.App/") && f.EndsWith("/System.Windows.Forms.dll")) &&
              builtFiles.Contains("vcomp140.dll"),
              $"the build has the .NET runtime next to the exe ({builtFiles.Count(f => f.StartsWith("dotnet/"))} files)");
        var builtAssets = builtFiles.Where(f => f.StartsWith("Data/Assets/") && !f.EndsWith(".meta") && !f.EndsWith(".dds")).ToList();
        check(builtAssets.Count == included.Count && builtAssets.All(f => builtFiles.Contains(f + ".meta")), $"only used assets, each with its .meta ({builtAssets.Count} of {database.Entries.Count(e => e.Kind != AssetKind.Folder)})");

        // 書き出したゲームと、エディターの再生を比べる (決まった時間刻みで 120 フレーム)
        const int compareFrames = 120;
        var dt = Time.FixedDeltaTime;
        foreach (var compareScene in buildSettings.Scenes)
        {
            var dumpFile = Path.Combine(buildFolder, "dump.txt");
            var info = new System.Diagnostics.ProcessStartInfo(build.ExePath) { UseShellExecute = false };
            foreach (var argument in new[] { "--scene", compareScene, "--capture-dt", dt.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                                             "--frames", compareFrames.ToString(), "--dump", dumpFile })
                info.ArgumentList.Add(argument);
            var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            var player = System.Diagnostics.Process.Start(info)!;
            while (!player.HasExited && System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalSeconds < 60) yield return 0;
            if (!player.HasExited) player.Kill();
            var playerLog = File.Exists(Path.Combine(buildFolder, "Player.log")) ? File.ReadAllText(Path.Combine(buildFolder, "Player.log")) : "";
            var playerDump = File.Exists(dumpFile) ? File.ReadAllText(dumpFile) : "";
            check(player.ExitCode == 0 && playerDump.Length > 0 && playerLog.Contains($"{_app.Scripts.SystemCount} systems"),
                  $"the built game runs {Path.GetFileName(compareScene)} ({System.Diagnostics.Stopwatch.GetElapsedTime(startedAt).TotalSeconds:F1} s, exit {player.ExitCode})");
            if (playerDump.Length == 0) { Console.WriteLine(playerLog); continue; }
            if (compareScene == buildSettings.Scenes[0])   // v1.3 : Data.pak を一時フォルダへ展開し、Game.dll はメモリから
                check(playerLog.Contains($"[Player] Unpacked {Pak.FileName}") && playerLog.Contains("(Game.dll in memory)"),
                      $"the built game unpacks Data.pak ({System.Text.RegularExpressions.Regex.Match(playerLog, @"Unpacked [^\r\n]*").Value})");
            if (compareScene == buildSettings.Scenes[0])   // 書き出したゲームは exe の隣の dotnet の .NET で動く (PC の .NET ではない。Package 化で足した)
                check(playerLog.Contains($".NET {Environment.Version} : {Path.Combine(buildFolder, "dotnet")}", StringComparison.OrdinalIgnoreCase),
                      "the built game runs on the .NET next to the exe");
            if (compareScene == customScene)   // SH2 : 書き出したゲームも自分のシェーダーをコンパイルできる (DXC も入っている)
                check(!playerLog.Contains("compile failed") && !playerLog.Contains("Failed to load shader"), "the built game compiles the custom shaders");
            if (compareScene == animScene)     // AN3 : 書き出したゲームも骨を同じに動かす (下の比べるのは再生した後の全部の Transform)
                check(!playerLog.Contains("[FBX]") && !playerLog.Contains("[Animation]"), "the built game loads the skeletons and clips");
            if (compareScene == fbxScene)      // AN2 : 書き出したゲームも FBX を読んでモデルを作る (テクスチャも入っている)
                check(!playerLog.Contains("[FBX]") && !playerLog.Contains("Failed to load model"), "the built game reads the FBX models");
            if (compareScene == graphScene)    // SH4 : シェーダーグラフも書き出したゲームで HLSL を作ってコンパイルする
                check(!playerLog.Contains("compile failed") && !playerLog.Contains("Failed to load shader"), "the built game compiles the shader graph");
            if (compareScene == "Assets/Scenes/objects_demo.scene.json")   // v1.21 GO4 : 書き出したゲームでも参照が戻る (プレハブ / シーンのファイルも入っている)
                check(playerLog.Contains("[ObjectsDemo] ready : player=Player muzzle=Muzzle target=Enemy B enemies=3 bullet=Assets/Samples/Objects/Bullet.prefab.json next=scenes_demo") &&
                      builtFiles.Contains("Data/Assets/Samples/Objects/Bullet.prefab.json") && builtFiles.Contains("Data/Assets/Scenes/scenes_demo.scene.json"),
                      "the built game resolves GameObject / ComponentRef / Prefab / SceneReference fields (the prefab and the next scene are packed)");
            if (compareScene == "Assets/Scenes/userdata_demo.scene.json")   // v2.0 UD3 : UserData は bin (.userdata.bin) で入り、書き出したゲームでも読める
                check(playerLog.Contains(UserDataDemoReady) && !playerLog.Contains("[UserData]") &&
                      builtFiles.Contains("Data/Assets/Samples/UserData/Stage1.userdata.bin") && builtFiles.Contains("Data/Assets/Samples/UserData/Stage1.userdata.bin.meta") &&
                      builtFiles.Contains("Data/Assets/Samples/UserData/Slime.userdata.bin") && builtFiles.Contains("Data/Assets/Samples/UserData/Golem.prefab.json") &&
                      !builtFiles.Any(f => f.EndsWith(".userdata.json")) && build.UserDataCount == 3 && build.UserDataBinaryBytes < build.UserDataJsonBytes,
                      $"the built game reads the UserData from .userdata.bin (no .userdata.json in the build, {build.UserDataCount} files {build.UserDataJsonBytes} -> {build.UserDataBinaryBytes} bytes)");
            if (compareScene == CutsceneSamples.ScenePath)   // v4.0 : カットシーンは bin (.cutscene.bin) で入り、ショット / プレハブ / 音も入る。書き出したゲームでも同じに動く (下の比べる)
                check(playerLog.Contains("[CutsceneDemo] ready") && playerLog.Contains("[CutsceneDemo] event 'start'") && !playerLog.Contains("[Cutscene]") &&
                      builtFiles.Contains("Data/Assets/Samples/Cutscenes/Opening.cutscene.bin") && builtFiles.Contains("Data/Assets/Samples/Cutscenes/Shot_Closeup.cutscene.bin") &&
                      builtFiles.Contains("Data/Assets/Samples/Cutscenes/Spark.prefab.json") && builtFiles.Contains("Data/Assets/Samples/Cutscenes/Chime.wav") &&
                      !builtFiles.Any(f => f.EndsWith(".cutscene.json")) && build.CutsceneCount == 2 && build.CutsceneBinaryBytes < build.CutsceneJsonBytes,
                      $"the built game plays the cutscene from .cutscene.bin (shot / prefab / sound are packed, {build.CutsceneCount} files {build.CutsceneJsonBytes} -> {build.CutsceneBinaryBytes} bytes)");
            if (compareScene == cloudScene)    // SH3 : 雲のシェーダーと、3D ノイズはキャッシュから (作り直さない)
                check(!playerLog.Contains("compile failed") && playerLog.Contains("PerlinWorley3D:128 : 128^3 x4 from cache"),
                      "the built game draws the clouds (shader compiled, 3D noise from the shipped cache)");
            // 初めての起動でも、シェーダーは入れたキャッシュから (コンパイルしない)
            if (compareScene == buildSettings.Scenes[0])
                check(build.ShaderCacheFiles > 0 && playerLog.Contains("shader from cache") && !playerLog.Contains("shader compiled"),
                      $"the first start of the built game uses the shipped compiled shaders ({build.ShaderCacheFiles} files)");

            // エディター : 同じシーンを開いて、同じ刻みで同じフレーム数だけ再生する
            _app.OpenScene(database.FullPath(compareScene));
            yield return 0;
            Time.CaptureDeltaTime = dt;
            _app.TogglePlay();
            for (int i = 0; i < compareFrames; i++) yield return 0;
            var editorDump = SceneState.Dump(World);
            _app.TogglePlay();
            Time.CaptureDeltaTime = 0;
            var differences = new List<string>();
            var (differenceCount, maxError) = SceneState.Compare(editorDump, playerDump, 1e-4f, differences);            foreach (var difference in differences) Console.WriteLine($"[Test]   {difference}");
            check(differenceCount == 0, $"the built game moves the same as play in the editor : {Path.GetFileName(compareScene)} ({World.EntityCount} entities, max error {maxError:G3})");
            File.Delete(dumpFile);
        }
        Directory.Delete(buildFolder, true);
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
        Directory.Delete(database.FullPath(determinismFolder), true);
        File.Delete(database.FullPath(determinismFolder) + ".meta");
        database.Refresh();
        yield return 0;

        // ---------- ED10 : 名前を変える ----------
        var io = ImGui.GetIO();
        // 入力の欄に文字を打って Enter / Esc を押す (ImGui の入力の列に積む。本当の窓の入力と同じ道)
        IEnumerable<int> typeAndPress(string text, ImGuiKey key)
        {
            yield return 0;   // 欄にフォーカスが入る
            yield return 0;
            io.AddInputCharactersUTF8(text);   // 全部選ばれているので置き換わる
            yield return 0;
            io.AddKeyEvent(key, true);
            yield return 0;
            io.AddKeyEvent(key, false);
            yield return 0;
        }
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
        var renameTarget = _app.CreateEntity(Entity.Null);
        var originalName = World.Get<EntityInfo>(renameTarget).Name;
        _app.RenameEntity(renameTarget, "Renamed Entity");
        var renamedOk = World.Get<EntityInfo>(renameTarget).Name == "Renamed Entity";
        _app.Undo();
        var undone = World.Get<EntityInfo>(renameTarget).Name == originalName;
        _app.Redo();
        check(renamedOk && undone && World.Get<EntityInfo>(renameTarget).Name == "Renamed Entity", "rename an entity (undo / redo)");

        // Hierarchy で F2 と同じ : 欄に打って Enter / Esc
        ImGui.SetWindowFocus("Hierarchy");
        _app.BeginRename(renameTarget);
        foreach (var _ in typeAndPress("Typed Name", ImGuiKey.Enter)) yield return 0;
        check(!_app.IsRenaming && World.Get<EntityInfo>(renameTarget).Name == "Typed Name", "rename in the hierarchy : type and Enter");
        _app.BeginRename(renameTarget);
        foreach (var _ in typeAndPress("Cancelled", ImGuiKey.Escape)) yield return 0;
        check(!_app.IsRenaming && World.Get<EntityInfo>(renameTarget).Name == "Typed Name", "rename in the hierarchy : Esc cancels");

        // アセット : マテリアル → 名前を変える (.meta ごと。Id は同じ。読み込んだ物のパスも変わる)
        var renameFolder = "Assets/_EditorTestRename";
        Directory.CreateDirectory(database.FullPath(renameFolder));
        database.Refresh();
        var renameMaterial = _app.Engine.Assets.CreateMaterialAsset(renameFolder, "Rock Paint");
        var materialGuid = database.Find(renameMaterial.Path)!.Guid;
        var oldMaterialPath = renameMaterial.Path;
        var newMaterialPath = _app.Project.Rename(oldMaterialPath, "Stone Paint");
        check(newMaterialPath == $"{renameFolder}/Stone Paint.material.json" && File.Exists(database.FullPath(newMaterialPath)) &&
              File.Exists(database.FullPath(newMaterialPath) + ".meta") && !File.Exists(database.FullPath(oldMaterialPath)) &&
              database.Find(newMaterialPath)?.Guid == materialGuid && renameMaterial.Path == newMaterialPath,
              "rename an asset (.meta moves, same id, the loaded material follows)");
        check(database.Find(oldMaterialPath)?.Path == newMaterialPath && database.ToAssetPath(oldMaterialPath) == newMaterialPath, "the old path still finds the renamed asset");
        check(_app.Project.Rename(newMaterialPath!, "bad/name") == null && _app.Project.Rename(newMaterialPath!, "  ") == null && File.Exists(database.FullPath(newMaterialPath!)),
              "invalid names are refused");

        // マテリアルを付けたシーンを保存 → フォルダの名前を変える → 開き直しても繋がっている (Id で探す)
        var painted = World.Entities.First(e => World.Has<MeshRenderer>(e));
        var paintedId = World.Get<EntityInfo>(painted).Id;
        _app.AssignMaterial(painted, database.Find(newMaterialPath!)!);
        var renameScene = $"{renameFolder}/Rename Test.scene.json";
        _app.SaveSceneTo(database.FullPath(renameScene));
        database.Refresh();
        var newFolder = _app.Project.Rename(renameFolder, "_EditorTestRenamed");
        var movedScene = $"{newFolder}/Rename Test.scene.json";
        check(newFolder == "Assets/_EditorTestRenamed" && renameMaterial.Path == $"{newFolder}/Stone Paint.material.json" &&
              _app.ScenePath == database.FullPath(movedScene) && !Directory.Exists(database.FullPath(renameFolder)),
              "rename a folder (children, the loaded material and the open scene follow)");
        _app.Project.Rename(movedScene, "Renamed Scene");
        var renamedScene = $"{newFolder}/Renamed Scene.scene.json";
        _app.SaveSceneTo(_app.ScenePath!);
        _app.OpenScene(database.FullPath(renamedScene));
        yield return 0;
        var repainted = SceneSerializer.FindEntity(World, paintedId);
        check(_app.ScenePath == database.FullPath(renamedScene) && World.IsAlive(repainted) &&
              World.Get<MeshRenderer>(repainted).MaterialOf(0)?.Path == $"{newFolder}/Stone Paint.material.json",
              "rename the open scene; the saved scene still finds the renamed material");

        // Project で F2 と同じ : タイルの欄に打って Enter
        ImGui.SetWindowFocus("Project");   // 下のタブの中で前に出す
        _app.Project.BeginRename(database.Find(renamedScene)!);
        foreach (var _ in typeAndPress("Typed Scene", ImGuiKey.Enter)) yield return 0;
        check(!_app.Project.IsRenaming && File.Exists(database.FullPath($"{newFolder}/Typed Scene.scene.json")) && _app.ScenePath!.EndsWith("Typed Scene.scene.json"),
              "rename in the project panel : type and Enter (the extension is kept)");

        // ---------- 表示名 : Project に出す名前だけを変える (ファイル / フォルダの名前はそのまま。.meta の displayName) ----------
        var dnRoot = "Assets/_DisplayNameTest";
        Directory.CreateDirectory(database.FullPath($"{dnRoot}/aaa"));
        File.WriteAllText(database.FullPath($"{dnRoot}/aaa/note.txt"), "display name test");
        database.Refresh();
        var dnFolder = $"{dnRoot}/aaa";
        var dnGuid = database.Find(dnFolder)!.Guid;
        // 右クリック > Display Name... と同じ : 欄に日本語を打って Enter
        ImGui.SetWindowFocus("Project");
        _app.Project.BeginDisplayName(database.Find(dnFolder)!);
        foreach (var _ in typeAndPress("モデル", ImGuiKey.Enter)) yield return 0;
        var dnEntry = database.Find(dnFolder)!;
        var dnMeta = File.ReadAllText(database.FullPath(dnFolder) + ".meta");
        check(!_app.Project.IsRenaming && dnEntry.DisplayName == "モデル" && dnEntry.Label == "モデル" && dnEntry.Name == "aaa" && dnEntry.Guid == dnGuid &&
              Directory.Exists(database.FullPath(dnFolder)) && dnMeta.Contains("\"displayName\": \"モデル\""),
              $"display name : type モデル for the folder aaa (the folder stays aaa on disk, the .meta has the name as text)");
        // ファイルにも / パスを表示名でつなぐ / 表示名でも探せる (一覧の並びも表示名)
        check(_app.Project.SetDisplayName($"{dnFolder}/note.txt", "  メモ\n ") && database.Find($"{dnFolder}/note.txt")!.DisplayName == "メモ" &&
              database.LabelPath($"{dnFolder}/note.txt") == $"{dnRoot}/モデル/メモ" && File.Exists(database.FullPath($"{dnFolder}/note.txt")),
              $"display name of a file (trimmed) : {database.LabelPath($"{dnFolder}/note.txt")}");
        // 開き直しても残る (.meta から読む)
        var dnReopened = new AssetDatabase(database.ProjectRoot);
        dnReopened.Refresh();
        check(dnReopened.Find(dnFolder)?.DisplayName == "モデル" && dnReopened.Find($"{dnFolder}/note.txt")?.DisplayName == "メモ" && dnReopened.Find(dnFolder)?.Guid == dnGuid,
              "display names are read back from the .meta files");
        // 名前を変えても表示名はそのまま (.meta ごと動く)
        var dnRenamed = _app.Project.Rename(dnFolder, "bbb");
        check(dnRenamed == $"{dnRoot}/bbb" && database.Find(dnRenamed!)?.DisplayName == "モデル" && database.Find(dnRenamed!)?.Guid == dnGuid,
              "renaming the folder keeps its display name");
        // 外で .meta を書き換えた (git で取ってきた) 時も読み直す
        var dnMetaPath = database.FullPath(dnRenamed!) + ".meta";
        File.WriteAllText(dnMetaPath, File.ReadAllText(dnMetaPath).Replace("モデル", "外から"));
        File.SetLastWriteTimeUtc(dnMetaPath, DateTime.UtcNow.AddSeconds(2));
        database.Refresh();
        check(database.Find(dnRenamed!)?.DisplayName == "外から", "a display name changed outside the editor (.meta) is read again on refresh");
        // 消す : 空にするとファイルの名前に戻り、.meta から displayName が無くなる。Assets には付けられない
        check(_app.Project.SetDisplayName(dnRenamed!, "") && database.Find(dnRenamed!)?.DisplayName == null && database.Find(dnRenamed!)?.Label == "bbb" &&
              !File.ReadAllText(dnMetaPath).Contains("displayName") && !_app.Project.SetDisplayName("Assets", "全部"),
              "clearing the display name shows the file name again (and the Assets folder cannot have one)");
        Directory.Delete(database.FullPath(dnRoot), true);
        File.Delete(database.FullPath(dnRoot) + ".meta");
        database.Refresh();

        // ---------- v1.1 : Create > Scripts > Behaviour / .cs を開く sln / Delete ----------
        var scRoot = "Assets/_ScriptTest";
        Directory.CreateDirectory(database.FullPath(scRoot));
        database.Refresh();
        var scLoads = _app.Scripts.LoadCount;
        // 1. 作る : 今のフォルダに NewBehaviour.cs ができ、すぐ名前を書く欄になる → "Mover Test" と書くと、型の名前は Mover_Test
        ImGui.SetWindowFocus("Project");
        _app.Project.CreateFolderForTest(scRoot);
        var scCreated = _app.Project.CreateBehaviour();
        check(scCreated == $"{scRoot}/NewBehaviour.cs" && database.Find(scCreated)?.Kind == AssetKind.Script && _app.Project.IsRenaming &&
              File.ReadAllText(database.FullPath(scCreated)).Contains("public struct NewBehaviour : IComponent"),
              $"Create > Scripts > Behaviour makes {scCreated} (Script) and starts renaming");
        foreach (var _ in typeAndPress("Mover Test", ImGuiKey.Enter)) yield return 0;
        var scPath = $"{scRoot}/Mover Test.cs";
        var scText = File.Exists(database.FullPath(scPath)) ? File.ReadAllText(database.FullPath(scPath)) : "";
        check(!File.Exists(database.FullPath(scCreated)) && scText.Contains("public struct Mover_Test : IComponent") && scText.Contains("class Mover_TestSystem : Behaviour<Mover_Test>") &&
              File.ReadAllBytes(database.FullPath(scPath)).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }),
              "naming the new script renames the types too (Mover Test -> Mover_Test, UTF-8 BOM)");
        // 2. Assets の .cs もビルドされる (Game.csproj)。コンポーネントと System が使える
        var scWait = Time.TotalTime;
        while (ComponentRegistry.Find("GameEngine_console.Mover_Test") == null && Time.TotalTime - scWait < 120) yield return 0;
        check(ComponentRegistry.Find("GameEngine_console.Mover_Test") != null && _app.Scripts.LastError == null && _app.Scripts.LoadCount > scLoads,
              $"the script in Assets is built and its component is usable ({_app.Scripts.LastBuildMs:F0} ms)");
        // 3. ダブルクリックで開く sln (Visual Studio は確認では起動しない) : Game / GameEditor の csproj と、IDE 用の DLL の場所
        var scSln = ScriptEditor.WriteSolution(database.ProjectRoot);
        var scSlnText = File.ReadAllText(scSln);
        var scProps = File.ReadAllText(Path.Combine(database.ProjectRoot, "Library", "EngineReferences.props"));
        check(scSln == ScriptEditor.SolutionPath(database.ProjectRoot) && scSlnText.Contains(@"Scripts\Game.csproj") && scSlnText.Contains(@"Scripts\Editor\GameEditor.csproj") &&
              scProps.Contains(DotnetTool.EditorDir) && ScriptEditor.WriteSolution(database.ProjectRoot) == scSln && File.ReadAllText(scSln) == scSlnText,
              $"double-click makes {Path.GetFileName(scSln)} (Game + GameEditor, same ids when written again) and EngineReferences.props");
        // 4. 消す : 右クリック > Delete / Delete キー → 確かめる窓 → 消す (.meta も)。型も無くなる
        _app.Project.Select(database.Find(scPath));
        ImGui.SetWindowFocus("Project");
        yield return 0;
        var scEntities = World.EntityCount;
        io.AddKeyEvent(ImGuiKey.Delete, true);
        yield return 0;
        io.AddKeyEvent(ImGuiKey.Delete, false);
        yield return 0;
        check(_app.Project.PendingDelete == scPath && File.Exists(database.FullPath(scPath)) && World.EntityCount == scEntities,
              "Delete key in Project asks before deleting the asset (the file is still there, no scene object deleted)");
        var scLoads2 = _app.Scripts.LoadCount;
        check(_app.Project.DeleteAsset(scPath, toRecycleBin: false) && !File.Exists(database.FullPath(scPath)) && !File.Exists(database.FullPath(scPath) + ".meta") &&
              database.Find(scPath) == null && _app.Project.Selected == null && _app.Project.PendingDelete == null,
              "Delete removes the file and its .meta");
        scWait = Time.TotalTime;
        while (_app.Scripts.LoadCount == scLoads2 && Time.TotalTime - scWait < 120) yield return 0;
        check(ComponentRegistry.Find("GameEngine_console.Mover_Test") == null && _app.Scripts.LastError == null, "deleting the script removes its type");
        // フォルダは中の物ごと / Assets は消せない / シーンの物は Project にフォーカスがあると消えない
        File.WriteAllText(database.FullPath($"{scRoot}/a.txt"), "a");
        Directory.CreateDirectory(database.FullPath($"{scRoot}/sub"));
        File.WriteAllText(database.FullPath($"{scRoot}/sub/b.txt"), "b");
        database.Refresh();
        check(!_app.Project.DeleteAsset("Assets", toRecycleBin: false) && Directory.Exists(database.AssetsRoot), "the Assets folder cannot be deleted");
        check(_app.Project.DeleteAsset(scRoot, toRecycleBin: false) && !Directory.Exists(database.FullPath(scRoot)) && !File.Exists(database.FullPath(scRoot) + ".meta") &&
              !database.Entries.Any(e => e.Path.StartsWith(scRoot, StringComparison.OrdinalIgnoreCase)),
              "deleting a folder deletes what is in it");
        yield return 0;

        // ---------- v1.1 : エディターのカメラ (右ボタン + WASD QE = カメラの軸に位置と注視点を平行移動 / ホイール = ズーム) ----------
        {
            var camPos = _app.CameraPosition;
            var camPivot = _app.CameraPivot;
            var camForward = _app.CameraForward;
            _app.MoveCamera(new Vector3(1.0f, 0.5f, 2.0f));
            var camDelta = _app.CameraPosition - camPos;
            check(Vector3.Distance(_app.CameraPivot - camPivot, camDelta) < 1e-4f && MathF.Abs(Vector3.Dot(camDelta, camForward) - 2.0f) < 1e-3f &&
                  MathF.Abs(camDelta.Length() - new Vector3(1.0f, 0.5f, 2.0f).Length()) < 1e-3f,
                  $"WASD QE moves the camera and the pivot together along the camera axes ({camDelta.X:F2}, {camDelta.Y:F2}, {camDelta.Z:F2})");
            var zoomPivot = _app.CameraPivot;
            var zoomDistance = _app.CameraPivotDistance;
            _app.ZoomCamera(1.0f);
            check(Vector3.Distance(_app.CameraPivot, zoomPivot) < 1e-3f && MathF.Abs(_app.CameraPivotDistance - zoomDistance * 0.85f) < 1e-3f,
                  $"wheel up zooms in toward the pivot ({zoomDistance:F2} -> {_app.CameraPivotDistance:F2} m)");
            _app.ZoomCamera(-1.0f);
            check(Vector3.Distance(_app.CameraPivot, zoomPivot) < 1e-3f && MathF.Abs(_app.CameraPivotDistance - zoomDistance) < 1e-3f, "wheel down zooms out by the same amount");
            for (int i = 0; i < 60; i++) _app.ZoomCamera(1.0f);
            var nearPos = _app.CameraPosition;
            _app.ZoomCamera(1.0f);
            check(_app.CameraPivotDistance >= 0.199f && Vector3.Dot(_app.CameraPosition - nearPos, camForward) > 0.0f, "zooming in at the nearest distance keeps moving forward");
            _app.FocusSelected();
        }

        // ---------- v1.2 : Behaviour<T> の GetComponent と OnCollisionEnter / Stay / Exit (OnTrigger*) ----------
        {
            var bvEngine = _app.Engine;
            var probes = new CollisionProbeSystem();
            _app.TogglePlay();   // 衝突のメソッドは再生中だけ (作る物は再生を止めると消える)
            yield return 0;
            bvEngine.AddSystem(probes);
            // 見本のシーンから離れた高い所に、動く箱 A / 止まっている箱 B / トリガー C / Enter で自分を消す D と相手 E
            Entity bvMake(string name, Vector3 position, bool trigger, bool probe, bool destroyOnEnter = false)
            {
                var e = World.CreateEntity(name);
                World.Add(e, new Transform(position));
                var collider = Collider.Box(new Vector3(0.5f));
                collider.IsTrigger = trigger;
                World.Add(e, collider);
                if (probe) World.Add(e, new CollisionProbe { DestroyOnEnter = destroyOnEnter });
                return e;
            }
            var bvA = bvMake("ProbeA", new Vector3(-3, 60, 0), false, true);
            var bvB = bvMake("ProbeB", new Vector3(0, 60, 0), false, true);
            var bvC = bvMake("ProbeTrigger", new Vector3(0, 60, 6), true, false);
            var bvD = bvMake("ProbeD", new Vector3(10, 60, 0), false, true, destroyOnEnter: true);
            var bvE = bvMake("ProbeE", new Vector3(10.6f, 60, 0), false, false);
            void bvMove(Entity e, Vector3 p) { ref var t = ref World.Get<Transform>(e); t.Position = p; t.MarkDirty(); }
            for (int i = 0; i < 5; i++) yield return 0;
            ref var bvProbeA = ref World.Get<CollisionProbe>(bvA);
            check(bvProbeA.Updates >= 4 && MathF.Abs(bvProbeA.SeenX + 3.0f) < 1e-4f && bvProbeA.Enter == 0,
                  $"Behaviour.Update runs for each entity with T, GetComponent<Transform>() reads the entity's transform ({bvProbeA.Updates} updates)");
            // A を B に重ねる → Enter (両方) → Stay (毎フレーム) → 離す → Exit
            bvMove(bvA, new Vector3(-0.6f, 60, 0));
            for (int i = 0; i < 12; i++) yield return 0;
            var bvA1 = World.Get<CollisionProbe>(bvA);
            var bvB1 = World.Get<CollisionProbe>(bvB);
            check(bvA1.Enter == 1 && bvB1.Enter == 1 && bvA1.OtherIsProbe && bvB1.OtherIsProbe && bvA1.Exit == 0 && bvA1.TriggerEnter == 0,
                  $"OnCollisionEnter is called once on both entities, collision.HasComponent<T>() sees the other ({bvA1.Enter}, {bvB1.Enter})");
            check(bvA1.Stay >= 9 && bvA1.Stay <= 12 && bvB1.Stay == bvA1.Stay, $"OnCollisionStay is called every frame while touching ({bvA1.Stay} of 12 frames, not on the Enter frame)");
            check(bvA1.HadContact && bvA1.Normal.X < -0.7f && bvB1.Normal.X > 0.7f,
                  $"collision.TryGetContact gives the normal from the other to self (A {bvA1.Normal.X:F2}, B {bvB1.Normal.X:F2})");
            bvMove(bvA, new Vector3(-3, 60, 0));
            for (int i = 0; i < 4; i++) yield return 0;
            var bvA2 = World.Get<CollisionProbe>(bvA);
            var bvB2 = World.Get<CollisionProbe>(bvB);
            var bvStayAfter = bvA2.Stay;
            yield return 0;
            check(bvA2.Exit == 1 && bvB2.Exit == 1 && World.Get<CollisionProbe>(bvA).Stay == bvStayAfter, "OnCollisionExit is called once when they separate (no more Stay)");
            // トリガー : OnTrigger* だけ (OnCollision* は呼ばない)
            bvMove(bvA, new Vector3(0, 60, 5.6f));
            for (int i = 0; i < 6; i++) yield return 0;
            bvMove(bvA, new Vector3(-3, 60, 0));
            for (int i = 0; i < 4; i++) yield return 0;
            var bvA3 = World.Get<CollisionProbe>(bvA);
            check(bvA3.TriggerEnter == 1 && bvA3.TriggerStay >= 3 && bvA3.TriggerExit == 1 && bvA3.Enter == 1 && bvA3.Exit == 1,
                  $"a trigger calls OnTriggerEnter / Stay / Exit instead ({bvA3.TriggerEnter} / {bvA3.TriggerStay} / {bvA3.TriggerExit})");
            // Destroy (Enter の中で自分を消す) : 呼び終わった後で消える
            // (重なっている組の数は見本のシーンの物 (地面と箱など) も入るので見ない。消した物の組が残らないことは次の再生のフレームが動くことで見る)
            var bvPairs = bvEngine.CollisionPairCount;
            yield return 0;
            check(!World.IsAlive(bvD) && World.IsAlive(bvE) && bvEngine.CollisionPairCount <= bvPairs,
                  $"Destroy(Entity) in OnCollisionEnter deletes it after the callbacks ({bvEngine.CollisionPairCount} pairs in the scene)");
            bvEngine.RemoveSystems(new object[] { probes });
            _app.TogglePlay();
            yield return 0;
            check(!World.Entities.Any(e => World.Has<CollisionProbe>(e)), "stopping play removes the test objects");
            World.RemovePools(t => t == typeof(CollisionProbe));
        }
        // 速さ : 1 万個の物の Update で GetComponent を 2 回ずつ (Behaviour) と、World.ForEach (2 つの型) を比べる。別の World で
        {
            var bvWorld = new World();
            for (int i = 0; i < 10000; i++)
            {
                var e = bvWorld.CreateEntity();
                bvWorld.Add(e, new Transform(new Vector3(i, 0, 0)));
                bvWorld.Add(e, new BenchData());
            }
            ISystem bench = new BenchBehaviour();
            void forEach(World w) => w.ForEach((Entity _, ref Transform t, ref BenchData d) => { t.Position += new Vector3(0.001f, 0, 0); d.Sum += t.Position.X; });
            for (int i = 0; i < 5; i++) { bench.Update(bvWorld); forEach(bvWorld); }   // JIT
            double best(Action action) { var b = double.MaxValue; for (int r = 0; r < 20; r++) { var s = System.Diagnostics.Stopwatch.GetTimestamp(); action(); b = Math.Min(b, System.Diagnostics.Stopwatch.GetElapsedTime(s).TotalMilliseconds); } return b; }
            var behaviourMs = best(() => bench.Update(bvWorld));
            var forEachMs = best(() => forEach(bvWorld));
            // 型ごとの入れ物を引く : 覚えた物 (GetPool<T>) と、辞書を引く (GetPool(Type)。以前の GetPool<T> と同じ)
            var cachedMs = best(() => { for (int i = 0; i < 100000; i++) bvWorld.GetPool<Transform>(); });
            var dictMs = best(() => { for (int i = 0; i < 100000; i++) bvWorld.GetPool(typeof(Transform)); });
            check(behaviourMs < Math.Max(forEachMs * 3.0, 1.0),
                  $"speed : Behaviour.Update with 2 GetComponent x 10000 = {behaviourMs:F3} ms (World.ForEach of 2 types {forEachMs:F3} ms), " +
                  $"GetPool x 100000 = {cachedMs:F3} ms (dictionary {dictMs:F3} ms)");
        }

        // ---------- v1.3 : アセットをドラッグで動かす / スクリプトを Inspector へ / 日本語の入力 (IME) ----------
        {
            var v13Scene = _app.ScenePath!;   // 最後に開き直す (物を足して消すとシーンが変わった扱いになり、次の ED10 の確かめが変わるため)
            var mvRoot = "Assets/_MoveTest";
            Directory.CreateDirectory(database.FullPath($"{mvRoot}/a"));
            Directory.CreateDirectory(database.FullPath($"{mvRoot}/c"));
            File.WriteAllText(database.FullPath($"{mvRoot}/b.txt"), "b");
            database.Refresh();
            var mvGuid = database.Find($"{mvRoot}/b.txt")!.Guid;
            var mvMoved = _app.Project.MoveAsset($"{mvRoot}/b.txt", $"{mvRoot}/a");
            check(mvMoved == $"{mvRoot}/a/b.txt" && database.Find(mvMoved)?.Guid == mvGuid && File.Exists(database.FullPath(mvMoved) + ".meta") &&
                  !File.Exists(database.FullPath($"{mvRoot}/b.txt")) && database.Find($"{mvRoot}/b.txt")?.Guid == mvGuid,
                  "moving an asset into a folder keeps its id and .meta (the old path still finds it)");
            var mvFolder = _app.Project.MoveAsset($"{mvRoot}/a", $"{mvRoot}/c");
            check(mvFolder == $"{mvRoot}/c/a" && database.Find($"{mvRoot}/c/a/b.txt")?.Guid == mvGuid, "moving a folder moves what is in it");
            check(!_app.Project.CanMove($"{mvRoot}/c", $"{mvRoot}/c/a") && !_app.Project.CanMove($"{mvRoot}/c/a", $"{mvRoot}/c") &&
                  _app.Project.MoveAsset($"{mvRoot}/c", $"{mvRoot}/c/a") == null && Directory.Exists(database.FullPath($"{mvRoot}/c")),
                  "a folder cannot be moved into itself (or into the folder it is already in)");
            Directory.Delete(database.FullPath(mvRoot), true);
            File.Delete(database.FullPath(mvRoot) + ".meta");
            database.Refresh();

            // スクリプト (.cs) を Inspector へ落とした時と同じ : 中のコンポーネントを付ける (2 回目は何もしない)
            var atEntity = _app.CreateEntity(Entity.Null);
            var spinFile = Path.Combine(database.ProjectRoot, "Scripts", "Spin.cs");
            var atAdded = _app.Inspector.AttachScript(atEntity, spinFile);
            check(atAdded.Count == 1 && atAdded[0].Name == "Spin" && has(atEntity, "Spin") && _app.Inspector.AttachScript(atEntity, spinFile).Count == 0,
                  "dropping a script on the Inspector adds its component (once)");
            var noComponent = Path.Combine(database.ProjectRoot, "Scripts", "CollisionGame.cs");
            check(_app.Inspector.AttachScript(Entity.Null, spinFile).Count == 0, "a script dropped with nothing selected adds nothing");
            _app.Undo();   // 足したのを元に戻せる
            check(!has(atEntity, "Spin"), "attaching a script can be undone");
            _app.Selected = atEntity;
            _app.DeleteSelected();

            // 日本語の入力 : 名前の欄を書いている間だけ IME を付ける (欄の外では外す)
            check(!_app.Backend.ImeEnabled, "IME is off while no text field is active");
            var imeTarget = database.Find("Assets/Scenes")!;
            ImGui.SetWindowFocus("Project");
            _app.Project.BeginDisplayName(imeTarget);
            for (int i = 0; i < 4; i++) yield return 0;
            var imeOn = _app.Backend.ImeEnabled;
            io.AddKeyEvent(ImGuiKey.Escape, true);
            yield return 0;
            io.AddKeyEvent(ImGuiKey.Escape, false);
            for (int i = 0; i < 3; i++) yield return 0;
            check(imeOn && !_app.Backend.ImeEnabled && database.Find("Assets/Scenes")?.DisplayName == null,
                  "IME is on while typing a display name (Japanese can be typed) and off again after");
            _app.OpenScene(v13Scene);
            yield return 0;
        }

        // ---------- v1.4 : Behaviour の Awake / Start / FixedUpdate / LateUpdate ----------
        {
            var lcScene = _app.ScenePath!;
            var lcSystem = new LifecycleProbeSystem();
            _app.TogglePlay();
            yield return 0;
            _app.Engine.AddSystem(lcSystem);
            Entity lcMake(string name, bool active)
            {
                var e = World.CreateEntity(name);
                World.Add(e, new Transform(new Vector3(0, 0, 50)));
                World.Add(e, new LifecycleProbe());
                if (!active) World.SetActive(e, false);
                return e;
            }
            var lcA = lcMake("LifecycleA", true);
            var lcB = lcMake("LifecycleB", true);
            var lcC = lcMake("LifecycleOff", false);
            var lcStart = Time.TotalTime;
            for (int i = 0; i < 30 || Time.TotalTime - lcStart < 0.1; i++) yield return 0;
            var lcPa = World.Get<LifecycleProbe>(lcA);
            var lcPb = World.Get<LifecycleProbe>(lcB);
            check(lcPa.Awake == 1 && lcPa.Start == 1 && lcPb.Awake == 1 && lcPb.Start == 1 && lcPa.OrderErrors == 0 && lcPb.OrderErrors == 0 &&
                  lcSystem.Log.Take(4).SequenceEqual(new[] { "Awake", "Awake", "Start", "Start" }),
                  $"Awake then Start once each, before the first Update (all Awake before any Start : {string.Join(" ", lcSystem.Log.Take(4))})");
            check(lcPa.Updates >= 30 && lcPa.Late == lcPa.Updates && lcPa.Fixed > 0 && lcPa.Fixed < lcPa.Updates,
                  $"Update every frame, LateUpdate after it every frame, FixedUpdate per fixed step ({lcPa.Updates} / {lcPa.Late} / {lcPa.Fixed})");
            check(MathF.Abs(World.Get<Transform>(lcA).WorldPosition.Y - (100.0f + lcPa.Late)) < 1e-3f,
                  $"a Transform moved in LateUpdate is in this frame's matrix (y {World.Get<Transform>(lcA).WorldPosition.Y:F1})");
            var lcPc = World.Get<LifecycleProbe>(lcC);
            World.SetActive(lcC, true);
            yield return 0;
            yield return 0;
            var lcPc2 = World.Get<LifecycleProbe>(lcC);
            check(lcPc.Awake == 0 && lcPc.Updates == 0 && lcPc2.Awake == 1 && lcPc2.Start == 1 && lcPc2.Updates >= 1 && lcPc2.OrderErrors == 0,
                  "an inactive object gets Awake / Start when it becomes active");
            _app.Engine.RemoveSystems(new object[] { lcSystem });
            _app.TogglePlay();
            yield return 0;
            World.RemovePools(t => t == typeof(LifecycleProbe));

            // ---------- v1.4 : Skybox (既定の空) ----------
            var skyGraphics = _app.Engine.Graphics;
            var skyPass = skyGraphics.Pipeline!.Sky;
            var defaultTexture = skyPass.TextureOf(null);
            check(skyGraphics.Skybox.Enabled && skyGraphics.Skybox.Texture == null && defaultTexture != 0xFFFFFFFFu && skyPass.TextureOf("Assets/NoSuchSky.png") == defaultTexture,
                  "the sky is on by default with the built-in image (a missing image falls back to it)");
            var skyDrawn = skyPass.DrawCount;
            for (int i = 0; i < 3; i++) yield return 0;
            var drawnOn = skyPass.DrawCount - skyDrawn;
            skyGraphics.Skybox.Enabled = false;
            yield return 0;
            skyDrawn = skyPass.DrawCount;
            for (int i = 0; i < 3; i++) yield return 0;
            check(drawnOn >= 3 && skyPass.DrawCount == skyDrawn, $"the sky is drawn every frame, and not when turned off ({drawnOn} draws in 3 frames)");
            skyGraphics.Skybox.Enabled = true;
            // v1.5 : 空を出すかはカメラの ClearFlags、空の明るさ / 回転は Project Settings の Rendering
            //        (以前はシーンの RenderSettings の Skybox)
            var skyRs = _app.CreateCamera();
            World.Get<Camera>(skyRs).Depth = -1000;
            World.Get<Camera>(skyRs).ClearFlags = CameraClearFlags.SolidColor;
            var skySaved = ProjectSettings.Current.Rendering;
            ProjectSettings.Current.Rendering.SkyboxIntensity = 2.0f;
            ProjectSettings.Current.Rendering.SkyboxRotation  = 90.0f;
            yield return 0;
            yield return 0;
            check(!skyGraphics.Skybox.Enabled && skyGraphics.Skybox.Intensity == 2.0f && skyGraphics.Skybox.Rotation == 90.0f, "camera clear flags and project settings set the skybox (on / intensity / rotation)");
            // ディファードでも描く (ライティングは背景に触らない)
            var skyForward = skyGraphics.Pipeline;
            World.Get<Camera>(skyRs).ClearFlags = CameraClearFlags.Skybox;
            World.Get<Camera>(skyRs).RenderPath = RenderPath.Deferred;
            for (int i = 0; i < 3; i++) yield return 0;
            var deferredSky = skyGraphics.Pipeline!.Sky;
            var deferredDrawn = deferredSky.DrawCount;
            for (int i = 0; i < 3; i++) yield return 0;
            check(skyGraphics.Pipeline is GameEngine.Rendering.DeferredRenderPipeline && deferredSky.DrawCount - deferredDrawn >= 3, "the deferred pipeline draws the sky too");
            ProjectSettings.Current.Rendering = skySaved;
            _app.OpenScene(lcScene);   // 試しのカメラも消える (シーンを開き直す)
            for (int i = 0; i < 3; i++) yield return 0;
            check(skyGraphics.Skybox.Enabled && skyGraphics.Skybox.Intensity == skySaved.SkyboxIntensity, "a scene without the test camera goes back to the default sky");

            // ---------- v1.5 : 複数のカメラ / 影の印 / レイヤー / マテリアルの配列 / シェーダーの雛形 ----------
            var mcEntry = database.Find("Assets/Scenes/multicamera.scene.json");
            check(mcEntry != null, "the multi camera test scene exists");
            if (mcEntry != null)
            {
                _app.OpenScene(database.FullPath(mcEntry.Path));
                for (int i = 0; i < 3; i++) yield return 0;
                var mg = _app.Engine.Graphics;
                Entity named(string name) => World.Entities.First(e => World.Get<EntityInfo>(e).Name == name);
                check(mg.CameraCount == 1, $"edit mode draws only the editor camera ({mg.CameraCount})");
                var noCast    = named("Cube (Cast Shadows Off)");
                var noReceive = named("Sphere (Receive Shadows Off)");
                var marker    = World.Entities.First(e => World.Get<EntityInfo>(e).Name.StartsWith("Minimap Marker"));
                check(World.Get<EntityInfo>(marker).Layer == 8, "the entity layer is read from the scene");
                check(World.Get<MeshRenderer>(noCast).AppliedObjectFlags == 1u && World.Get<MeshRenderer>(noReceive).AppliedObjectFlags == 2u &&
                      World.Get<MeshRenderer>(marker).AppliedObjectFlags == (1u | 8u << 8) && World.Get<MeshRenderer>(named("Pillar")).AppliedObjectFlags == 0u,
                      "cast / receive shadows and the layer are sent per object");
                World.Get<MeshRenderer>(noCast).CastShadows = true;
                yield return 0;
                yield return 0;
                check(World.Get<MeshRenderer>(noCast).AppliedObjectFlags == 0u, "turning cast shadows back on is sent");
                World.Get<MeshRenderer>(noCast).CastShadows = false;

                // 以前の Material (1 つ) は Materials (サブメッシュごと) に移る
                var pillar = named("Pillar");
                var pillarMaterial = World.Get<MeshRenderer>(pillar).MaterialOf(0);
                World.Get<MeshRenderer>(pillar).Materials = [];
                World.Get<MeshRenderer>(pillar).Material  = pillarMaterial;
                yield return 0;
                yield return 0;
                var pr = World.Get<MeshRenderer>(pillar);
                check(pillarMaterial != null && pr.Material == null && pr.Materials.Length == 1 && pr.Materials[0] == pillarMaterial && pr.IsMaterialApplied,
                      "a legacy Material moves into Materials and is applied");

                // 再生 : シーンのカメラ 4 台を Depth の順に
                _app.TogglePlay();
                for (int i = 0; i < 6; i++) yield return 0;
                var full = mg.GetCameraViewport(0);
                var mini = mg.GetCameraViewport(1);
                var pip  = mg.GetCameraViewport(2);
                check(mg.CameraCount == 4 && mg.GetCameraSettings(0).Depth == 0 && mg.GetCameraSettings(1).Depth == 1 && mg.GetCameraSettings(3).ClearFlags == CameraClearFlags.DepthOnly,
                      $"playing draws the scene cameras in Depth order ({mg.CameraCount})");
                check(mini.X > full.Width / 2 && mini.Y < full.Height / 2 && mini.Width < full.Width / 2 && pip.X < full.Width / 4 && pip.Y > full.Height / 2,
                      $"viewport rects use a bottom-left origin like Unity (minimap {mini}, small window {pip}, screen {full})");
                check(mg.GetCameraPipeline(1) is GameEngine.Rendering.DeferredRenderPipeline && mg.GetCameraPipeline(2) is GameEngine.Rendering.ForwardRenderPipeline &&
                      mg.Pipeline is GameEngine.Rendering.ForwardRenderPipeline, "each camera uses its own render path");
                check(mg.CompositedCameras == 3, $"cameras with a part of the screen or Depth Only are composited ({mg.CompositedCameras})");
                check(mg.ClearFlags == CameraClearFlags.Skybox && mg.CameraTarget == GameEngine.Rendering.RenderTexture.BackBuffer && mg.Exposure == 1.0f,
                      "the main camera's values are back after the other cameras are drawn");
                foreach (var e in World.Entities.Where(e => World.Has<Camera>(e) && World.Get<Camera>(e).Depth > 0).ToList()) World.SetActive(e, false);
                for (int i = 0; i < 3; i++) yield return 0;
                check(mg.CameraCount == 1 && mg.CompositedCameras == 0, "inactive cameras are not drawn");
                _app.TogglePlay();
                for (int i = 0; i < 2; i++) yield return 0;

                // シェーダーの雛形 (Unlit / PBR) がコンパイルできる
                var templateFolder = "Assets/_TemplateTest";
                Directory.CreateDirectory(database.FullPath(templateFolder));
                File.WriteAllText(database.FullPath($"{templateFolder}/Unlit.hlsl"), ProjectPanel.UnlitShaderTemplate, new System.Text.UTF8Encoding(false));
                File.WriteAllText(database.FullPath($"{templateFolder}/Pbr.hlsl"), ProjectPanel.PbrShaderTemplate, new System.Text.UTF8Encoding(false));
                database.Refresh();
                var unlitShader = _app.Engine.Assets.LoadShader($"{templateFolder}/Unlit.hlsl");
                var pbrShader   = _app.Engine.Assets.LoadShader($"{templateFolder}/Pbr.hlsl");
                check(unlitShader.IsValid && unlitShader.Error == null && unlitShader.Parameters.Count == 3, $"the Unlit shader template compiles ({unlitShader.Error})");
                check(pbrShader.IsValid && pbrShader.Error == null && pbrShader.Parameters.Count == 6, $"the PBR shader template compiles ({pbrShader.Error})");
                _app.OpenScene(lcScene);
                for (int i = 0; i < 2; i++) yield return 0;
                _app.Engine.Assets.UnloadUnused(World);
                Directory.Delete(database.FullPath(templateFolder), true);
                File.Delete(database.FullPath(templateFolder) + ".meta");
                database.Refresh();
            }
        }

        // ---------- ED10 : 保存していない変更を聞く ----------
        var promptScene = _app.ScenePath!;
        var otherScene = database.FullPath("Assets/Scenes/physics.scene.json");
        check(!_app.IsDirty, "saved scene is not dirty");
        _app.RequestOpenScene(otherScene);   // 変更が無ければ聞かない
        yield return 0;
        check(_app.PendingPrompt == null && _app.ScenePath == otherScene, "no prompt when there are no changes");
        _app.OpenScene(promptScene);
        yield return 0;
        var promptEntity = World.Entities.First(e => World.Get<EntityInfo>(e).Name == "Typed Name");
        _app.RenameEntity(promptEntity, "Unsaved Name");

        // 新しいシーン → 聞く → Cancel : 何もしない
        _app.RequestNewScene();
        yield return 0;
        check(_app.PendingPrompt == "creating a new scene" && ImGui.IsPopupOpen("Unsaved Changes") && _app.ScenePath == promptScene, "changing scenes with changes shows the prompt");
        _app.ResolvePrompt(UnsavedChoice.Cancel);
        yield return 0;
        check(_app.PendingPrompt == null && _app.IsDirty && _app.ScenePath == promptScene && World.IsAlive(promptEntity), "Cancel keeps the scene and the changes");

        // 開く → Don't Save : 保存せずに開く
        _app.RequestOpenScene(otherScene);
        _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        check(_app.ScenePath == otherScene && !_app.IsDirty && !File.ReadAllText(promptScene).Contains("Unsaved Name"), "Don't Save opens the other scene without saving");

        // 新しいシーン → Save : 保存してから
        _app.OpenScene(promptScene);
        yield return 0;
        _app.RenameEntity(World.Entities.First(e => World.Get<EntityInfo>(e).Name == "Typed Name"), "Saved Name");
        _app.RequestNewScene();
        _app.ResolvePrompt(UnsavedChoice.Save);
        yield return 0;
        check(_app.ScenePath == null && File.ReadAllText(promptScene).Contains("Saved Name"), "Save saves, then creates the new scene");

        // 窓の × : 変更があれば閉じずに聞く
        _app.OpenScene(promptScene);
        yield return 0;
        _app.RenameEntity(World.Entities.First(e => World.Get<EntityInfo>(e).Name == "Saved Name"), "Close Test");
        _app.Engine.Window.Close();
        yield return 0;
        check(!_app.Engine.Window.IsDisposed && _app.Engine.Window.Visible && _app.PendingPrompt == "closing the editor", "closing the window with changes shows the prompt");
        _app.ResolvePrompt(UnsavedChoice.Cancel);
        yield return 0;
        check(!_app.Engine.Window.IsDisposed && _app.IsDirty, "Cancel keeps the editor open");

        // 片付け
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
        Directory.Delete(database.FullPath(newFolder!), true);
        File.Delete(database.FullPath(newFolder!) + ".meta");
        database.Refresh();
        yield return 0;

        foreach (var step in dropAndAudio()) yield return step;
        foreach (var step in uiWidgets()) yield return step;   // v1.7
        foreach (var step in collisionAssets()) yield return step;   // v1.9
        foreach (var step in profilerWindows()) yield return step;   // v1.10
        foreach (var step in sceneManager()) yield return step;   // v1.14
        foreach (var step in sceneDemo()) yield return step;   // v1.14 S2
        foreach (var step in sceneEditor()) yield return step;   // v1.14 S3
        foreach (var step in sceneAsyncModels()) yield return step;   // v1.17 S4
        foreach (var step in sceneAsyncAnimator()) yield return step;   // v8.3.7
        foreach (var step in gameObjects()) yield return step;   // v1.18 GO1
        foreach (var step in objectFields()) yield return step;   // v1.18 GO2
        foreach (var step in assetRefs()) yield return step;   // v1.20 GO3
        foreach (var step in objectFieldsDrag()) yield return step;   // v1.18 GO2
        foreach (var step in objectsDemo()) yield return step;   // v1.21 GO4
        foreach (var step in userDataAssets()) yield return step;   // v2.0 UD1
        foreach (var step in userDataEditor()) yield return step;   // v2.0 UD2
        foreach (var step in userDataBinary()) yield return step;   // v2.0 UD3
        foreach (var step in userDataDemo()) yield return step;   // v2.0 UD3
        foreach (var step in layoutsAndLastScene()) yield return step;   // v2.1
        foreach (var step in localLights()) yield return step;   // v2.2
        foreach (var step in sceneViewModes()) yield return step;   // v2.2
        foreach (var step in imageEditor()) yield return step;   // v2.3
        foreach (var step in spriteAnimations()) yield return step;   // v2.4
        foreach (var step in postEffects()) yield return step;   // v2.5
        foreach (var step in cutscenes()) yield return step;   // v3.1
        foreach (var step in cutsceneBinary()) yield return step;   // v3.2
        foreach (var step in cutsceneEditor()) yield return step;   // v3.3
        foreach (var step in cutsceneCs4()) yield return step;   // v3.4
        foreach (var step in cutsceneSamples()) yield return step;   // v4.0
        foreach (var step in audioSd1()) yield return step;   // v4.1 (SD1)
        foreach (var step in audio3d()) yield return step;    // v4.2 (SD2)
        foreach (var step in audioVoices()) yield return step;
        foreach (var step in audioFormats()) yield return step;   // v4.3 (SD3)
        foreach (var step in audioStream()) yield return step;
        foreach (var step in audioMixer()) yield return step;   // v4.4 (SD4)
        foreach (var step in audioEvent()) yield return step;   // v4.5 (SD5)
        foreach (var step in cutsceneAudio()) yield return step;   // v4.6 (SD6)
        foreach (var step in audioSamples()) yield return step;   // v5.0 (SD7)
        foreach (var step in vfx()) yield return step;   // v5.1 (VX1)
        foreach (var step in vfxEditor()) yield return step;   // v5.2 (VX2)
        foreach (var step in vfxRender()) yield return step;   // v5.3 (VX3)
        foreach (var step in vfxLook()) yield return step;     // v5.4 (VX4)
        foreach (var step in vfxGraph()) yield return step;    // v5.5 (VX5)
        foreach (var step in vfxCollision()) yield return step;   // v5.6 (VX6)
        foreach (var step in vfxEvents()) yield return step;      // v5.7 (VX7)
        foreach (var step in vfxCutscene()) yield return step;    // v5.7 (VX7)
        foreach (var step in vfxLod()) yield return step;         // v5.8 (VX8)
        foreach (var step in vfxBuild()) yield return step;       // v5.8 (VX8)
        foreach (var step in vfxSamples()) yield return step;     // v6.0 (VX9)
        foreach (var step in vfxReload()) yield return step;      // v6.0 : スクリプトの読み直しと VFX のスロット
        foreach (var step in bonePhysics()) yield return step;    // v6.3 BP1 : 揺れもの
        foreach (var step in bonePhysics2()) yield return step;   // v6.4 BP2 : 当たり / 横の拘束 / 慣性 / テレポート
        foreach (var step in bonePhysics3()) yield return step;   // v6.5 BP3 : 風 / 画面の外 / 距離の LOD / カットシーン
        foreach (var step in bonePhysicsEditor()) yield return step;   // v6.6 BP4 : Bone Physics Editor の窓
        foreach (var step in bonePhysics5()) yield return step;   // v6.7 BP5 : 当たり / 自動の準備 / 横の組 / 粒を引っ張る / ShowDebug
        foreach (var step in bonePhysics6()) yield return step;   // v7.0 BP6 : 揺れものの見本 (書く / 再生 / Build Game の比較)
        foreach (var step in customShader2()) yield return step;   // v7.2 TS1 : 自分のシェーダーの汎用の機能 (ライトの口 / @include / まとまり / 写し / カリング)
        foreach (var step in customShaderOutline()) yield return step;   // v7.3 TS4 : 自分のシェーダーの輪郭線のパス (@outline)
        foreach (var step in customShaderAmbient()) yield return step;   // v8.3.1 : 自分のシェーダーの後ろの物が SSAO で透けない
        foreach (var step in particleAmbient()) yield return step;   // v8.3.2 : 粒の後ろの物が SSAO で透けない
        foreach (var step in spawnMaterial()) yield return step;   // v8.3.4 : 置いたばかりの物が、最初の 1 コマからマテリアル付きで描かれる
        foreach (var step in buildAssets()) yield return step;   // v8.3.5 : Build Game が、モデルの部品と Assets のコードが使う物を入れる
        foreach (var step in attachments()) yield return step;   // v7.4 : 付ける (Attachment。骨に武器など)
        foreach (var step in modelNodes()) yield return step;    // v7.5 ST1 : FBX をノードごとに置く (Place by Nodes)
        foreach (var step in meshLod()) yield return step;       // v7.6 ST2 : メッシュの LOD
        foreach (var step in shadowLod()) yield return step;     // v7.7 ST3 : 影の LOD
        foreach (var step in clusterCulling()) yield return step;   // v7.8 ST5 : 塊 (クラスター)
        foreach (var step in stageImport()) yield return step;   // v8.1 ST6 : ステージとして取り込む
        foreach (var step in mathUtilities()) yield return step;   // v8.2 : 数学の補助 (MathEx / RandomEx / VectorEx)
        foreach (var step in hierarchyNav()) yield return step;    // v8.3 : Hierarchy の十字キー / .hlsl を Visual Studio で開く
        foreach (var step in live2DEditor()) yield return step;     // v7.10 L2D3 : Live2D のエディター対応 (アセット / Inspector / 当たり / 見本)
        foreach (var step in live2DBuild()) yield return step;      // v8.0 L2D4 : Live2D.dll を探す場所 / Build Game に入れる
        foreach (var step in toonSamples()) yield return step;   // TS2 (見本) : トゥーンのシェーダー / Make Toon Materials / 見本の物
        foreach (var step in toonCharacterChecks()) yield return step;   // TS5 (見本) : 髪 / 目 / 光沢 / 輪郭線 / ToonCharacter
        foreach (var step in toonFaceChecks()) yield return step;   // TS6 (見本) : 顔 / 顔の影の地図 / toon_demo の Build Game
        foreach (var step in postEffectSamples()) yield return step;   // v2.7
        foreach (var step in helpPages()) yield return step;   // v3.0 : ヘルプの HTML (Editor Manual / Developer Reference)
    }

    // v1.6 : エクスプローラーからのドロップ (写す) / AudioSource のコピーからの Play / Stop で音が止まる
    private IEnumerable<int> dropAndAudio()
    {
        var database = _app.Database;
        const string dropRoot = "Assets/_DropTest";
        var source = Path.Combine(Path.GetTempPath(), "TsumugiDropTest");
        if (Directory.Exists(source)) Directory.Delete(source, true);
        Directory.CreateDirectory(Path.Combine(source, "pack", "tex"));
        var wav = Directory.EnumerateFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media"), "*.wav").FirstOrDefault();
        var sourceWav = Path.Combine(source, "drop.wav");
        if (wav != null) File.Copy(wav, sourceWav); else File.WriteAllBytes(sourceWav, new byte[44]);
        File.WriteAllText(Path.Combine(source, "pack", "note.txt"), "pack");
        File.WriteAllText(Path.Combine(source, "pack", "note.txt.meta"), "SOURCE-META");
        File.WriteAllText(Path.Combine(source, "pack", "tex", "a.txt"), "a");
        Directory.CreateDirectory(database.FullPath(dropRoot));
        database.Refresh();

        var imported = _app.Project.ImportFiles(new[] { sourceWav, Path.Combine(source, "pack"), Path.Combine(source, "missing.png") }, dropRoot);
        var again = _app.Project.ImportFiles(new[] { sourceWav, Path.Combine(source, "pack") }, dropRoot);
        var noteMeta = database.FullPath($"{dropRoot}/pack/note.txt.meta");
        check(imported.SequenceEqual(new[] { $"{dropRoot}/drop.wav", $"{dropRoot}/pack" }) && again.SequenceEqual(new[] { $"{dropRoot}/drop 1.wav", $"{dropRoot}/pack 1" }) &&
              File.Exists(sourceWav) && database.Find($"{dropRoot}/pack/tex/a.txt") != null && File.Exists(noteMeta) && !File.ReadAllText(noteMeta).Contains("SOURCE-META"),
              "dropped files and folders are copied into the folder (new names, new ids, originals kept)");
        check(_app.Project.ImportFiles(new[] { database.FullPath(dropRoot) }, $"{dropRoot}/pack").Count == 0, "a folder is not copied into itself");

        if (wav != null && _app.Engine.Audio.Available)
        {
            var speaker = World.CreateEntity();
            World.Add(speaker, new EntityInfo("Drop Speaker"));
            World.Add(speaker, new AudioSource(_app.Engine.Assets.LoadSound($"{dropRoot}/drop.wav")) { Loop = true, PlayOnStart = false, Volume = 0.0f });
            _app.TogglePlay();
            yield return 0;
            yield return 0;
            var speakerNow = find("Drop Speaker");
            AudioSource copy = World.Get<AudioSource>(speakerNow);   // Behaviour のフィールドに取っておくのと同じ (コピー)
            check(!copy.IsPlaying && _app.Engine.Audio.PlayingCount == 0, "AudioSource with PlayOnStart off is silent");
            copy.Play();
            yield return 0;
            yield return 0;
            check(copy.IsPlaying && World.Get<AudioSource>(speakerNow).IsPlaying && _app.Engine.Audio.PlayingCount == 1, $"Play() on a copy of AudioSource plays the sound (copy {copy.IsPlaying}, real {World.Get<AudioSource>(speakerNow).IsPlaying}, count {_app.Engine.Audio.PlayingCount})");
            copy.Stop();
            yield return 0;
            check(!copy.IsPlaying && _app.Engine.Audio.PlayingCount == 0, "Stop() on a copy stops the sound");
            copy.Play();
            yield return 0;
            _app.TogglePlay();   // Stop
            yield return 0;
            yield return 0;
            check(_app.Engine.Audio.PlayingCount == 0 && !World.Get<AudioSource>(find("Drop Speaker")).IsPlaying, "stopping the editor play stops the sound");
            World.DestroyEntity(find("Drop Speaker"));
        }
        else Console.WriteLine("[Test] (audio checks skipped : no sound device or no wav)");

        Directory.Delete(database.FullPath(dropRoot), true);
        File.Delete(database.FullPath(dropRoot) + ".meta");
        Directory.Delete(source, true);
        database.Refresh();
        yield return 0;
    }

    // ---------------------------------------------------------------------
    // v1.7 : UI (Widget)。並べ方 / 保存 / シーンの UIWidget / 重ね表示 / on / off / クリック / Widget Designer / 書き出し
    // ---------------------------------------------------------------------
    private IEnumerable<int> uiWidgets()
    {
        var database = _app.Database;
        var ui = UI.Manager!;

        // ---- 並べ方 (UE と同じ計算) ----
        var slot = new UIPanelSlot { Anchors = new UIAnchors(1, 1), Offsets = new UIMargin(-20, -10, 200, 50), Alignment = new Vector2(1, 1) };
        var (p1, s1) = UCanvasPanel.Layout(slot, Vector2.Zero, new Vector2(1000, 500));
        var stretch = new UIPanelSlot { Anchors = new UIAnchors(0, 0, 1, 1), Offsets = new UIMargin(10, 20, 30, 40) };
        var (p2, s2) = UCanvasPanel.Layout(stretch, Vector2.Zero, new Vector2(1000, 500));
        check(p1 == new Vector2(780, 440) && s1 == new Vector2(200, 50) && p2 == new Vector2(10, 20) && s2 == new Vector2(960, 440),
              $"canvas anchors / offsets / alignment ({p1} {s1} / {p2} {s2})");
        var box = new UHorizontalBox();
        var fixedSpacer = new USpacer { Size2D = new Vector2(100, 10) };
        var fillA = new USpacer();
        var fillB = new USpacer();
        box.AddChild(fixedSpacer);
        box.AddChild(fillA)!.Size = UISizeRule.Fill;
        var slotB = box.AddChild(fillB)!;
        slotB.Size = UISizeRule.Fill;
        slotB.FillWeight = 3;
        slotB.Padding = new UIMargin(10, 0, 10, 0);
        ui.LayoutTree(box, new Vector2(520, 40), Matrix3x2.Identity, new Vector4(0, 0, 10000, 10000));
        check(fixedSpacer.Size.X == 100 && fillA.Size.X == 100 && fillB.Size.X == 300 && Vector2.Transform(Vector2.Zero, fillB.Transform).X == 210,
              $"horizontal box auto + fill weights + padding ({fixedSpacer.Size.X}, {fillA.Size.X}, {fillB.Size.X})");
        check(UIManager.ScaleFor(new Vector2(1280, 720), new Vector2(1920, 1080)) == 1280f / 1920f && UIManager.ScaleFor(new Vector2(2560, 1080), new Vector2(1920, 1080)) == 1.0f,
              "DPI scale follows the shorter side of the design size");
        var lines = UIText.Wrap("aaa bbb ccc", new UIFont(20), ui.Resources.Fonts.Measure("aaa bbb", new UIFont(20)) + 1, ui.Resources.Fonts);
        check(lines.Count == 2 && lines[0] == (0, 7) && lines[1] == (8, 3), $"text wraps at spaces ({string.Join(",", lines)})");
        var jp = "日本語の文章は空白が無くても折れる。";
        var jpLines = UIText.Wrap(jp, new UIFont(20), ui.Resources.Fonts.Measure("日本語の文章", new UIFont(20)) + 1, ui.Resources.Fonts);
        check(jpLines.Count >= 2 && jpLines[0] == (0, 6) && jpLines.Sum(l => l.Length) == jp.Length && !jpLines.Skip(1).Any(l => jp[l.Start] == '。'),
              $"Japanese wraps between characters, not before '。' ({string.Join(",", jpLines)})");

        // ---- 保存 / 読み込み (サンプルの 3 つ : 読んで書くと同じ中身) ----
        var names = new[] { "HUD", "Menu", "Popup" };
        var same = true;
        var counts = new List<int>();
        foreach (var name in names)
        {
            var json = File.ReadAllText(database.FullPath($"Assets/UI/{name}.widget.json"));
            var (root, size) = WidgetSerializer.Load(json);
            var again = WidgetSerializer.Save(root, size);
            var (root2, _) = WidgetSerializer.Load(again);
            same &= again == WidgetSerializer.Save(root2, size) && root!.Descendants().Count() == root2!.Descendants().Count();
            counts.Add(root!.Descendants().Count());
        }
        check(same && counts.All(c => c > 5), $"widget assets round-trip (save → load → save is the same; {string.Join("/", counts)} widgets)");
        check(database.Find("Assets/UI/HUD.widget.json")?.Kind == AssetKind.Widget, "*.widget.json is a Widget asset");

        // ---- シーン (1 つのシーンに 3 つ。同じアセットを別のシーンからも使える) ----
        var scenePath = database.FullPath("Assets/Scenes/ui.scene.json");
        _app.OpenScene(scenePath);
        yield return 0;
        check(ui.Widgets.Count == 0, "edit mode shows no game UI");
        _app.ForceGameUIInput = true;
        _app.TogglePlay();
        for (int i = 0; i < 4; i++) yield return 0;
        var hud = ui.Widgets.FirstOrDefault(w => w.Name == "HUD");
        var menu = ui.Widgets.FirstOrDefault(w => w.Name == "Menu");
        var popup = ui.Widgets.FirstOrDefault(w => w.Name == "Popup");
        check(ui.Widgets.Count == 3 && hud != null && menu != null && popup != null && ui.Widgets[0] == hud && ui.Widgets[1] == menu && ui.Widgets[2] == popup,
              $"playing the scene shows its UIWidget components in z order ({string.Join(", ", ui.Widgets)})");
        check(popup != null && !popup.IsVisible && hud!.IsVisible && UI.GetWidget(find("HUD")) == hud && hud.Entity == find("HUD"), "Visible = false starts hidden / UI.GetWidget(entity)");
        check(ui.DrawList.Count > 20 && ui.Resources.Fonts.TextureCount > 0, $"UI is drawn ({ui.DrawList.Count} quads, {ui.Resources.Fonts.TextureCount} glyph textures)");
        if (hud == null || menu == null || popup == null) { _app.TogglePlay(); yield break; }

        // 同じ Widget アセットを別のシーンで使っても、作った物は別
        var other = UI.CreateWidget("Assets/UI/HUD.widget.json");
        check(other != hud && other.Asset == hud.Asset && other.Root != hud.Root, "one widget asset → many instances (scenes / code)");

        // ---- クリック (Menu の「スコア +10」) ----
        var add = menu.GetWidget<UButton>("AddScore")!;
        var center = Vector2.Transform(add.Size * 0.5f, add.Transform);
        IEnumerable<int> click(Vector2 at)
        {
            Input.Simulate(at, MouseButtons.None);
            yield return 0;
            Input.Simulate(at, MouseButtons.Left);
            yield return 0;
            Input.Simulate(at, MouseButtons.None);
            yield return 0;
        }
        var tester = find("UI Test");
        foreach (var step in click(center)) yield return step;
        check(add.ClickCount == 1 && getField(tester, "UITest", "Score") == 10, $"clicking a button calls OnClicked (score {getField(tester, "UITest", "Score")})");

        // ---- 重ね表示 : Popup (z 20) の暗い背景が Menu (z 10) のクリックを止める ----
        popup.IsVisible = true;
        yield return 0;
        foreach (var step in click(center)) yield return step;
        var hitName = ui.HitTest(center)?.Name;
        check(add.ClickCount == 1 && hitName == "Dim" && UI.IsPointerOverUI, $"a widget in front blocks the one behind (hit {hitName})");
        menu.SetZOrder(30);   // Z キーと同じ
        yield return 0;
        check(ui.Widgets[^1] == menu, "SetZOrder moves the widget to the front");
        foreach (var step in click(center)) yield return step;
        check(add.ClickCount == 2, "after moving Menu to the front, its button gets the click");
        menu.SetZOrder(10);
        // Popup の「閉じる」で隠れる
        var close = popup.GetWidget<UButton>("Close")!;
        foreach (var step in click(Vector2.Transform(close.Size * 0.5f, close.Transform))) yield return step;
        check(!popup.IsVisible, "Popup's Close button hides it (script event)");

        // ---- on / off : コンポーネントの Visible (HUD) ----
        var quads = ui.DrawList.Count;
        World.Get<UIWidget>(find("HUD")).Visible = false;
        yield return 0;
        yield return 0;
        check(!hud.IsVisible && ui.DrawList.Count < quads, $"UIWidget.Visible = false hides it ({quads} → {ui.DrawList.Count} quads)");
        World.Get<UIWidget>(find("HUD")).Visible = true;
        yield return 0;
        check(hud.IsVisible, "UIWidget.Visible = true shows it again");
        // 無効なエンティティの物は出さない
        World.SetActive(find("Menu"), false);
        yield return 0;
        yield return 0;
        check(!menu.IsInViewport, "inactive entity removes its widget from the screen");
        World.SetActive(find("Menu"), true);
        yield return 0;
        yield return 0;
        check(menu.IsInViewport, "active again → back on the screen");

        // ---- コードで組んだ物 (AddToViewport / RemoveFromParent) ----
        var toast = UI.CreateWidget(new UCanvasPanel { Name = "TestToast" });
        toast.AddToViewport(50);
        check(ui.Widgets.Count == 4 && ui.Widgets[^1] == toast && toast.IsInViewport, "AddToViewport (code)");
        toast.RemoveFromParent();
        check(ui.Widgets.Count == 3 && !toast.IsInViewport, "RemoveFromParent (code)");

        // ---- 入力の部品 : CheckBox / Slider / EditableTextBox / WidgetSwitcher ----
        var check1 = menu.GetWidget<UCheckBox>("SpinCheck")!;
        var before = check1.IsChecked;
        foreach (var step in click(Vector2.Transform(new Vector2(10, check1.Size.Y * 0.5f), check1.Transform))) yield return step;
        check(check1.IsChecked != before && Convert.ToBoolean(gameType("UITest").GetField("Spin")!.GetValue(World.GetPool(gameType("UITest")).GetBoxed(tester.Id))) == check1.IsChecked,
              "CheckBox toggles and calls OnCheckStateChanged");
        var slider = menu.GetWidget<USlider>("SpeedSlider")!;
        var left = Vector2.Transform(new Vector2(slider.HandleSize * 0.5f, slider.Size.Y * 0.5f), slider.Transform);
        var right = Vector2.Transform(new Vector2(slider.Size.X - slider.HandleSize * 0.5f, slider.Size.Y * 0.5f), slider.Transform);
        Input.Simulate(left, MouseButtons.None);
        yield return 0;
        Input.Simulate(left, MouseButtons.Left);
        yield return 0;
        var atLeft = slider.Value;
        Input.Simulate(right, MouseButtons.Left);
        yield return 0;
        Input.Simulate(right, MouseButtons.None);
        yield return 0;
        check(atLeft == 0 && slider.Value == 360 && getField(tester, "UITest", "SpinSpeed") == 360, $"Slider drag ({atLeft} → {slider.Value})");
        var nameBox = menu.GetWidget<UEditableTextBox>("NameBox")!;
        foreach (var step in click(Vector2.Transform(nameBox.Size * 0.5f, nameBox.Transform))) yield return step;
        check(UI.FocusedWidget == nameBox, "clicking a text box gives it keyboard focus");
        Input.SimulateTyping("Tsumugi");
        yield return 0;
        check(nameBox.Text == "Tsumugi", $"typing goes to the focused text box ('{nameBox.Text}')");
        ui.SetFocus(null);   // フォーカスが外れる → OnTextCommitted (UITest が HUD に書く)
        yield return 0;
        check(hud.GetWidget<UTextBlock>("Hello")?.Text.Contains("Tsumugi") == true, "OnTextCommitted reaches the script");
        var tab2 = menu.GetWidget<UButton>("Tab2")!;
        foreach (var step in click(Vector2.Transform(tab2.Size * 0.5f, tab2.Transform))) yield return step;
        check(menu.GetWidget<UWidgetSwitcher>("Pages")!.ActiveWidgetIndex == 1, "tab button switches the WidgetSwitcher");
        // 速さ : UI の処理の時間
        // 速さ : 新しい文字の無い (落ち着いた) フレームの平均。1 フレーム目は文字を作るので除く
        yield return 0;
        double uiTotal = 0, uiMax = 0;
        for (int i = 0; i < 120; i++) { yield return 0; uiTotal += ui.LastMilliseconds; uiMax = Math.Max(uiMax, ui.LastMilliseconds); }
        Console.WriteLine($"[Test] UI update average {uiTotal / 120:F3} ms, max {uiMax:F3} ms ({ui.DrawList.Count} quads, {ui.Widgets.Count} widgets, {ui.Resources.Fonts.TextureCount} glyph textures)");

        // ---- 止めると消える ----
        _app.ForceGameUIInput = false;
        _app.TogglePlay();
        yield return 0;
        yield return 0;
        check(ui.Widgets.Count == 0, "stopping the play removes all game UI");

        // ---- Widget Designer ----
        const string folder = "Assets/_UITest";
        Directory.CreateDirectory(database.FullPath(folder));
        database.Refresh();
        _app.Project.CreateFolderForTest(folder);
        var created = _app.Project.CreateWidget("Test Widget");
        check(created != null && _app.OpenWidget(created!) && _app.WidgetDesigner.Root is UCanvasPanel, "Create > Widget makes a widget with a CanvasPanel root and opens the designer");
        var designer = _app.WidgetDesigner;
        var text = designer.AddWidget("TextBlock");
        var button = designer.AddWidget("Button", designer.Root);
        check(text != null && button != null && designer.Root!.Children.Count == 2 && button.Children.Count == 1, "palette adds widgets (Button gets a text)");
        designer.Undo();
        check(designer.Root!.Children.Count == 1, "designer undo");
        designer.Redo();
        check(designer.Root!.Children.Count == 2, "designer redo");
        designer.Selected = designer.Root.Children[1];
        designer.DuplicateSelected();
        check(designer.Root.Children.Count == 3 && designer.Root.Children[2].Name != designer.Root.Children[1].Name, "duplicate (new name)");
        check(designer.Move(designer.Root.Children[2], designer.Root.Children[0], into: false) && designer.Root.Children[0].TypeName == "Button", "move (reorder)");
        designer.Flush();
        var saved = File.ReadAllText(database.FullPath(created!));
        check(saved.Contains("\"TextBlock\"") && saved.Contains("\"Button\"") && !designer.Dirty, "designer saves the widget");
        yield return 0;
        for (int i = 0; i < 3; i++) yield return 0;
        check(designer.LastQuadCount > 0, $"designer draws the widget ({designer.LastQuadCount} quads)");
        // 保存した物から作ると同じ物
        var fromAsset = _app.Engine.Assets.LoadWidget(created!).CreateInstance();
        check(fromAsset.Root!.Children.Count == 3, "the saved asset creates the same tree");
        // 名前を変えても .widget.json のまま (以前は ".widget" が消えて "Renamed.json" (Text) になり、UI.CreateWidget で読めなかった)
        var renamedWidget = database.Rename(created!, "Renamed Widget");
        check(renamedWidget == $"{folder}/Renamed Widget.widget.json" && database.Find(renamedWidget)?.Kind == AssetKind.Widget &&
              AssetDatabase.SplitName("Renamed Widget.widget.json", false) == ("Renamed Widget", ".widget.json"),
              $"renaming a widget keeps the .widget.json extension ({renamedWidget})");

        // ---- ゲームのコードの例外 (無い Widget を読む) : エディターは落ちず、Console に出して一時停止 ----
        //   以前は Start の例外を誰も受け取らず、エディターごと落ちた (showcase で WidgetController を付けて再生)
        _app.TogglePlay();
        yield return 0;
        var thrower = new MissingWidgetSystem();
        _app.Engine.AddSystem(thrower);
        var exceptionsBefore = _app.GameCodeExceptionCount;
        for (int i = 0; i < 3; i++) yield return 0;
        check(thrower.Calls == 1 && _app.GameCodeExceptionCount == exceptionsBefore + 1 && _app.IsPlaying && _app.IsPaused,
              $"an exception in game code pauses the play instead of crashing the editor (calls {thrower.Calls}, errors {_app.GameCodeExceptionCount - exceptionsBefore})");
        _app.Engine.RemoveSystems(new object[] { thrower });
        _app.TogglePlay();
        yield return 0;
        check(!_app.IsPlaying, "stop after the error");

        // ---- 書き出し : シーンの Widget アセットが入る ----
        var deps = new AssetDependencies(database);
        deps.AddScene("Assets/Scenes/ui.scene.json");
        check(names.All(n => deps.Assets.Contains($"Assets/UI/{n}.widget.json")), "game export includes the widget assets used by the scene");

        // 書き出したゲーム (Player) でも、シーンの UI が出てスクリプトが繋がる (Player.log で確かめる。フォルダは残す : 見た目の確認用)
        var uiBuildFolder = Path.Combine(Path.GetTempPath(), "ge_ui_build");
        if (Directory.Exists(uiBuildFolder)) Directory.Delete(uiBuildFolder, true);
        var uiBuildSettings = new BuildSettings
        {
            ProductName = "UI Test", Width = 1280, Height = 720, VSync = true, OutputFolder = uiBuildFolder, IncludeDotnet = false,
            Scenes = { "Assets/Scenes/ui.scene.json" },
        };
        var uiBuilder = _app.BuildWindow.Builder;
        var uiBuildTask = Task.Run(() => uiBuilder.Build(uiBuildSettings, uiBuilder.CollectAssets(uiBuildSettings)));
        while (!uiBuildTask.IsCompleted) yield return 0;
        var uiBuild = uiBuildTask.Result;
        check(uiBuild.Ok, $"export the UI scene ({(uiBuild.Ok ? $"{uiBuild.FileCount} files" : uiBuild.Error)})");
        if (uiBuild.Ok)
        {
            var playerLog = Path.Combine(uiBuildFolder, "ui_test.log");
            var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uiBuild.ExePath, $"--frames 60 --log \"{playerLog}\"") { UseShellExecute = false });
            var runTask = Task.Run(() => run!.WaitForExit(60000));
            while (!runTask.IsCompleted) yield return 0;
            var logText = File.Exists(playerLog) ? File.ReadAllText(playerLog) : "";
            check(logText.Contains("[UITest] bound : HUD True, Menu True, Popup True") && logText.Contains("60 frames done"),
                  "the exported game shows the scene's widgets and the script binds them");
        }

        // 片付け
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
        Directory.Delete(database.FullPath(folder), true);
        File.Delete(database.FullPath(folder) + ".meta");
        database.Refresh();
        yield return 0;
    }

    // v1.7 : 無い Widget を読むゲームの System (例外のテスト用。Start で UI.CreateWidget を呼ぶスクリプトと同じ)
    private sealed class MissingWidgetSystem : ISystem
    {
        public int Calls;
        public void Update(World world)
        {
            Calls++;
            UI.CreateWidget("Assets/UI/Missing.widget.json").AddToViewport();
        }
    }
}
