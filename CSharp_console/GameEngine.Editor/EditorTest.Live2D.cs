using System.Diagnostics;
using System.Numerics;
using System.Reflection;

namespace GameEngine.Editor;

// ==========================================================================
// v7.10 L2D3 : Live2D のエディター対応の確認 (--editor-test-section live2d。全体のテストにも入る)
//   1. アセットの種類 (.model3.json → Live2DModel)、Live2DModel.Model のアセットの欄
//   Live2D.dll / 見本のモデルが無ければ、ここで落ちずに飛ばす
//   2. 見本 (Assets > Create Live2D Samples) を書く : モデルを写す / シーン / スクリプト
//   3. Build Game の依存 : model3.json から moc3 / テクスチャ / 物理 / ポーズ / 表示の情報 / モーションを全部
//   4. シーンを開く → 読めて描く (テクスチャ / 描いた数)、HitAreas = Body
//   5. Inspector : 選んで描く (プレビュー / ボタン)、表情の欄を変える → 元に戻す、パラメーターの上書き → 戻す、保存に入らない
//   6. 当たり : 体の真ん中は Body、透明な隅は外れ。光線 → 板の UV → HitArea
//   7. シーンビューで選ぶ : 板に当てると選ばれ、当たった HitArea を Inspector に出す
//   8. 再生 : Body をクリック (Input.Simulate) → Live2DDemo が Tap@Body を再生 (Taps が増える)
//   9. 保存 → 読み込み で同じ値 / 10. 外す → 付け直す で Live2D のモデルが増え続けない
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> live2DEditor()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var engine = _app.Engine;
        _app.CloseToolWindowsForTest();

        // ---------- 1. アセットの種類 ----------
        var field = typeof(Live2DModel).GetField(nameof(Live2DModel.Model))!;
        var attribute = field.GetCustomAttribute<AssetPathAttribute>();
        check(AssetDatabase.KindOf("Assets/a/b.model3.json") == AssetKind.Live2DModel && AssetDatabase.KindOf("Assets/a/b.motion3.json") != AssetKind.Live2DModel &&
              attribute?.Kind == AssetKind.Live2DModel,
              "[live2d] .model3.json is the Live2DModel asset kind, and Live2DModel.Model is an asset field of that kind");
        check(AssetDependencies.NormalizeRelative("Assets/S/m/../t/a.png") == "Assets/S/t/a.png" && AssetDependencies.NormalizeRelative("Assets/../x.png") == null,
              "[live2d] relative paths in model3.json are resolved, and paths out of Assets are ignored");

        if (!Live2DInstance.IsAvailable)
        {
            check(true, "[live2d] Live2D.dll is not found : the rest is skipped");
            yield break;
        }
        if (Live2DSamples.FindSource(database) == null && !File.Exists(database.FullPath(Live2DSamples.ModelPath)))
        {
            var none = Live2DSamples.Write(database, assets, out var noneMessage);
            check(none.Count == 0 && noneMessage.Contains("not found"), $"[live2d] the sample model is not found : nothing is written, only a message ({noneMessage}). The rest is skipped");
            yield break;
        }

        // ---------- 2. 見本を書く ----------
        var written = Live2DSamples.Write(database, assets, out var message);
        var again = Live2DSamples.Write(database, assets, out _);
        yield return 0;
        var scriptFile = Path.Combine(database.ProjectRoot, Live2DSamples.Script);
        var modelFiles = Directory.EnumerateFiles(database.FullPath(Live2DSamples.ModelFolder), "*", SearchOption.AllDirectories)
                                  .Where(f => !f.EndsWith(".meta")).Select(f => database.ToAssetPath(f)!).ToList();
        check(database.Find(Live2DSamples.ModelPath)?.Kind == AssetKind.Live2DModel && database.Find(Live2DSamples.ScenePath)?.Kind == AssetKind.Scene &&
              File.Exists(scriptFile) && File.ReadAllText(scriptFile) == Live2DSamples.ScriptText && modelFiles.Count >= 10 && !again.Any(p => p.StartsWith(Live2DSamples.ModelFolder)),
              $"[live2d] samples written ({message}) : {modelFiles.Count} model files, the scene, the script in Scripts; the model is not copied again when written again");

        // ---------- 3. Build Game の依存 ----------
        var dependencies = new AssetDependencies(database);
        dependencies.AddScene(Live2DSamples.ScenePath);
        var missing = modelFiles.Where(f => !dependencies.Assets.Contains(f)).ToList();
        var extra = dependencies.Warnings.Where(w => w.Contains(Live2DSamples.ModelFolder)).ToList();
        check(missing.Count == 0 && extra.Count == 0 && modelFiles.Any(f => f.EndsWith(".moc3")) && modelFiles.Count(f => f.EndsWith(".png")) >= 2 && modelFiles.Count(f => f.EndsWith(".motion3.json")) >= 5,
              $"[live2d] Build Game takes every file the model3.json uses ({modelFiles.Count} : moc3 / textures / physics / pose / cdi / motions){(missing.Count > 0 ? $", missing {string.Join(", ", missing)}" : "")}{(extra.Count > 0 ? $", warnings {string.Join(" / ", extra)}" : "")}");

        // ---------- 4. シーンを開く ----------
        _app.OpenScene(database.FullPath(Live2DSamples.ScenePath));
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 10; i++) yield return 0;
        var hiyori = findByName(Live2DSamples.CharacterName);
        var demoType = gameType("Live2DDemo");
        var instance = World.IsAlive(hiyori) && World.Has<Live2DModel>(hiyori) ? World.Get<Live2DModel>(hiyori).Instance : null;
        var stats = Live2DInstance.GetStats();
        check(instance is { IsValid: true } && instance.TextureIndex != 0xFFFFFFFFu && World.GetPool(demoType).Has(hiyori.Id) && stats.Models >= 1 && stats.DrawnModels >= 1 &&
              instance.HitAreas.Contains("Body") && instance.MotionGroups.Contains("Tap@Body"),
              $"[live2d] the sample scene opens : Hiyori is loaded and drawn ({stats.Models} models / {stats.DrawnModels} drawn / {stats.DrawCalls} draw calls), " +
              $"hit areas [{string.Join(", ", instance?.HitAreas ?? Array.Empty<string>())}], {instance?.MotionGroups.Count ?? 0} motion groups, Live2DDemo is on");
        if (instance == null || !instance.IsValid) yield break;

        // ---------- 5. Inspector ----------
        _app.Selected = hiyori;
        for (int i = 0; i < 3; i++) yield return 0;   // プレビュー / ボタン / スライダーを描く
        var inspector = _app.Inspector;
        inspector.setLive2DExpression(hiyori, "Live2DTestFace");
        var setExpression = World.Get<Live2DModel>(hiyori).Expression;
        _app.Undo();
        yield return 0;
        check(setExpression == "Live2DTestFace" && World.Get<Live2DModel>(hiyori).Expression == "" && inspector.Live2DPreviewParameterCount(hiyori) == 0,
              $"[live2d] Inspector : drawn with the preview, the expression button sets Expression and Undo puts it back ({setExpression} → '{World.Get<Live2DModel>(hiyori).Expression}')");

        var angle = instance.FindParameter("ParamAngleX");
        instance.SetParameter(angle, 27.0f);
        for (int i = 0; i < 3; i++) yield return 0;
        var overridden = instance.GetParameter(angle).Value;
        var tempScene = "Assets/Scenes/_live2d_test.scene.json";
        _app.SaveSceneTo(database.FullPath(tempScene));
        var savedText = File.ReadAllText(database.FullPath(tempScene));
        instance.ClearParameter(angle);
        for (int i = 0; i < 3; i++) yield return 0;
        var cleared = instance.GetParameter(angle).Value;
        check(angle >= 0 && MathF.Abs(overridden - 27.0f) < 0.01f && MathF.Abs(cleared - 27.0f) > 0.01f && !savedText.Contains("ParamAngleX"),
              $"[live2d] parameter override : ParamAngleX held at {overridden:F2}, back to the motion ({cleared:F2}) after reset, and not written to the scene");

        // ---------- 6. 当たり (UV) ----------
        var bodyCells = new List<Vector2>();
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            var uv = new Vector2((x + 0.5f) / 32, (y + 0.5f) / 32);
            if (instance.HitTest("Body", uv)) bodyCells.Add(uv);
        }
        var bodyCenter = bodyCells.Count > 0 ? bodyCells.Aggregate(Vector2.Zero, (a, b) => a + b) / bodyCells.Count : new Vector2(0.5f);
        check(bodyCells.Count > 10 && instance.HitTestAny(bodyCenter) == "Body" && !instance.HitTest("Body", new Vector2(0.02f, 0.02f)) && instance.HitTestAny(new Vector2(0.98f, 0.98f)) == null &&
              !instance.HitTest("NoSuchArea", bodyCenter),
              $"[live2d] hit test : Body covers {bodyCells.Count} of 32 x 32 cells around uv ({bodyCenter.X:F2}, {bodyCenter.Y:F2}); the transparent corners and an unknown area miss");

        // ---------- 7. シーンビューで選ぶ ----------
        var m = World.Get<Live2DModel>(hiyori);
        var position = World.Get<Transform>(hiyori).Position;
        var size = new Vector2(m.Height * m.TextureWidth / Math.Max(1, m.TextureHeight), m.Height);
        // 板 (下の真ん中が根元) の上の点 : 縦のビルボードなので、カメラの前から真っ直ぐ当てる
        Vector3 onQuad(Vector2 uv) => position + new Vector3(0, (1.0f - uv.Y) * size.Y, 0);
        var bodyPoint = onQuad(bodyCenter);
        _app.Selected = Entity.Null;
        var picked = _app.PickForTest(bodyPoint - new Vector3(0, 0, 4), Vector3.UnitZ);
        var pickedHit = Inspector.LastLive2DHit;
        var rayHit = Live2DPicking.Raycast(World, position + new Vector3(size.X * 0.47f, size.Y * 0.03f, -4), Vector3.UnitZ, out var cornerHit);
        check(picked == hiyori && pickedHit is { HitArea: "Body" } && rayHit && cornerHit.Entity == hiyori && cornerHit.HitArea == null,
              $"[live2d] scene view picking : a ray on the body selects Hiyori and the inspector shows {pickedHit?.HitArea ?? "(none)"} at uv ({pickedHit?.Uv.X:F2}, {pickedHit?.Uv.Y:F2}); " +
              $"a ray on the transparent corner hits the quad but no area (uv {cornerHit.Uv.X:F2}, {cornerHit.Uv.Y:F2})");

        // ---------- 8. 再生 : Body をクリック ----------
        _app.TogglePlay();
        for (int i = 0; i < 10; i++) yield return 0;
        var player = findByName(Live2DSamples.CharacterName);
        var clicked = false;
        Vector2 pixel = default;
        if (engine.Graphics.TryGetCameraMatrices(0, out var viewProjection, out _) && engine.Graphics.RenderSize is { Width: > 0 } renderSize)
        {
            var target = new Vector3(World.Get<Transform>(player).Position.X, bodyPoint.Y, World.Get<Transform>(player).Position.Z);
            var clip = Vector4.Transform(new Vector4(target, 1), viewProjection);
            pixel = new Vector2((clip.X / clip.W * 0.5f + 0.5f) * renderSize.Width, (0.5f - clip.Y / clip.W * 0.5f) * renderSize.Height);
            var mouse = pixel + (UI.Manager?.ViewportOffset ?? Vector2.Zero);
            Input.Simulate(mouse, MouseButtons.Left);
            yield return 0;
            yield return 0;
            Input.Simulate(mouse, MouseButtons.None);
            yield return 0;
            clicked = true;
        }
        object demoValue(string name)
        {
            var boxed = World.GetPool(demoType).GetBoxed(player.Id);
            return boxed.GetType().GetField(name)!.GetValue(boxed)!;
        }
        var taps = World.GetPool(demoType).Has(player.Id) ? (int)demoValue("Taps") : -1;
        var lastHit = World.GetPool(demoType).Has(player.Id) ? (string)demoValue("LastHitArea") : "";
        var playing = World.Get<Live2DModel>(player).Instance is { } playInstance && !playInstance.IsMotionFinished;
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        check(clicked && taps == 1 && lastHit == "Body" && playing,
              $"[live2d] playing : clicking the body (pixel {pixel.X:F0}, {pixel.Y:F0}) starts Tap@Body through Live2DDemo (taps {taps}, last hit '{lastHit}', motion playing {playing})");

        // ---------- 9. 保存 → 読み込み ----------
        _app.OpenScene(database.FullPath(tempScene));
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 5; i++) yield return 0;
        var reloaded = findByName(Live2DSamples.CharacterName);
        var r = World.IsAlive(reloaded) && World.Has<Live2DModel>(reloaded) ? World.Get<Live2DModel>(reloaded) : default;
        check(r.Model == m.Model && r.Height == m.Height && r.Billboard == m.Billboard && r.TextureWidth == m.TextureWidth && r.Instance is { IsValid: true } &&
              World.GetPool(demoType).Has(reloaded.Id),
              $"[live2d] save → open : the same Live2D Model values ({r.Model}, height {r.Height}, {r.Billboard}) and it loads again, with Live2DDemo");

        // ---------- 10. 外す → 付け直す ----------
        var modelsBefore = Live2DInstance.GetStats().Models;
        var keep = r;
        for (int k = 0; k < 3; k++)
        {
            World.Remove<Live2DModel>(reloaded);
            yield return 0;
            World.Add(reloaded, new Live2DModel(keep.Model) { TextureWidth = keep.TextureWidth, TextureHeight = keep.TextureHeight, Height = keep.Height, Pivot = keep.Pivot, Billboard = keep.Billboard });
            for (int i = 0; i < 2; i++) yield return 0;
        }
        var modelsAfter = Live2DInstance.GetStats().Models;
        check(modelsAfter == modelsBefore && World.Get<Live2DModel>(reloaded).Instance is { IsValid: true },
              $"[live2d] removing and adding Live2D Model 3 times does not leak models ({modelsBefore} → {modelsAfter})");

        // 後片付け : 作業用のシーンを消して、見本のシーンに戻す
        _app.OpenScene(database.FullPath(Live2DSamples.ScenePath));
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        File.Delete(database.FullPath(tempScene));
        if (File.Exists(database.FullPath(tempScene) + ".meta")) File.Delete(database.FullPath(tempScene) + ".meta");
        database.Refresh();
        for (int i = 0; i < 2; i++) yield return 0;
    }

    // ======================================================================
    // v8.0 L2D4 : Live2D.dll を探す場所 / Build Game (--editor-test-section live2d-build。live2d と全体のテストにも入る)
    //   1. 探す場所の順 (exe の隣 → プロジェクトの Plugins/Live2D → %LOCALAPPDATA%/TsumugiEngine/Plugins/Live2D)、読んだ DLL の版
    //   2. Live2D を使うシーンだけが Live2D.dll を入れる (使わないシーンは入れない)
    //   3. live2d_demo を書き出す (Data.pak にまとめる) → Live2D.dll と注意が入る → 書き出したゲームを動かすとモデルを読む
    // ======================================================================
    private IEnumerable<int> live2DBuild()
    {
        var database = _app.Database;
        _app.CloseToolWindowsForTest();

        // ---------- 1. 探す場所 ----------
        var paths = Live2DInstance.LibrarySearchPaths(database.ProjectRoot);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        check(paths.Count == 3 && paths[0] == Path.Combine(AppContext.BaseDirectory, "Live2D.dll") &&
              paths[1] == Path.Combine(database.ProjectRoot, "Plugins", "Live2D", "Live2D.dll") &&
              paths[2] == Path.Combine(local, "TsumugiEngine", "Plugins", "Live2D", "Live2D.dll") && Live2DInstance.SharedLibraryFolder == Path.GetDirectoryName(paths[2]),
              $"[live2d-build] Live2D.dll is searched next to the exe, then in the project's Plugins/Live2D, then in %LOCALAPPDATA%/TsumugiEngine/Plugins/Live2D");
        if (!Live2DInstance.IsAvailable)
        {
            check(Live2DInstance.UnavailableReason is { Length: > 0 } && !Live2DInstance.RetryLoad(),
                  $"[live2d-build] Live2D.dll is not found : the reason is shown ({Live2DInstance.UnavailableReason}) and looking again does not crash. The rest is skipped");
            yield break;
        }
        check(Live2DInstance.LibraryPath is { } loaded && File.Exists(loaded) && Live2DInstance.UnavailableReason == null && Live2DInstance.RetryLoad(),
              $"[live2d-build] Live2D.dll is loaded from {Live2DInstance.LibraryPath} (a new enough API)");

        if (Live2DSamples.FindSource(database) == null && !File.Exists(database.FullPath(Live2DSamples.ModelPath)))
        {
            check(true, "[live2d-build] the sample model is not found : the build checks are skipped");
            yield break;
        }
        if (database.Find(Live2DSamples.ScenePath) == null || !File.Exists(database.FullPath(Live2DSamples.ModelPath))) Live2DSamples.Write(database, _app.Engine.Assets, out _);
        yield return 0;

        // ---------- 2. 使うシーンだけ ----------
        var builder = _app.BuildWindow.Builder;
        var other = builder.CollectAssets(new BuildSettings { Scenes = { "Assets/Scenes/showcase.scene.json" } });
        var uses = builder.CollectAssets(new BuildSettings { Scenes = { Live2DSamples.ScenePath } });
        check(!GameBuilder.UsesLive2D(other) && GameBuilder.UsesLive2D(uses) && builder.FindLive2DLibrary(null) == Live2DInstance.LibraryPath,
              "[live2d-build] only a scene with a Live2D model needs Live2D.dll, and the build takes the one the editor loaded");

        // ---------- 3. 書き出す → 動かす ----------
        var buildFolder = Path.Combine(Path.GetTempPath(), "ge_editor_test_build_live2d");
        if (Directory.Exists(buildFolder)) Directory.Delete(buildFolder, true);
        var settings = new BuildSettings
        {
            ProductName = "Live2D Demo Test", Width = 640, Height = 360, VSync = false, OutputFolder = buildFolder,
            IncludeDotnet = false, PackAssets = true, Scenes = { Live2DSamples.ScenePath },
        };
        var dependencies = builder.CollectAssets(settings);
        var task = Task.Run(() => builder.Build(settings, dependencies));
        while (!task.IsCompleted) yield return 0;
        var build = task.Result;
        var dll = Path.Combine(buildFolder, "Live2D.dll");
        check(build.Ok && build.UsesLive2D && File.Exists(dll) && build.Live2DLibrary == Live2DInstance.LibraryPath &&
              build.Warnings.Contains(GameBuilder.Live2DLicenseNotice) && File.Exists(Path.Combine(buildFolder, Pak.FileName)),
              $"[live2d-build] build live2d_demo (Data.pak) : Live2D.dll is next to the exe and the license notice is in the warnings ({(build.Ok ? $"{build.TotalMs / 1000:F1} s" : build.Error)})");
        if (!build.Ok) yield break;
        string run()
        {
            var startInfo = new ProcessStartInfo(build.ExePath) { UseShellExecute = false };
            foreach (var argument in new[] { "--scene", Live2DSamples.ScenePath, "--frames", "90" }) startInfo.ArgumentList.Add(argument);
            using var player = Process.Start(startInfo)!;
            if (!player.WaitForExit(90000)) player.Kill();
            var log = Path.Combine(buildFolder, "Player.log");
            return File.Exists(log) ? File.ReadAllText(log) : "";
        }
        var playerTask = Task.Run(run);
        while (!playerTask.IsCompleted) yield return 0;
        var playerLog = playerTask.Result;
        var loadedLine = playerLog.Split('\n').FirstOrDefault(l => l.Contains("[Live2D] ") && l.Contains("Live2D.dll"))?.Trim() ?? "";
        var ok = loadedLine.Contains(buildFolder, StringComparison.OrdinalIgnoreCase) && playerLog.Contains("[Live2DDemo] ready") &&
                 !playerLog.Contains("Live2D models are disabled") && !playerLog.Contains("[Error]") && !playerLog.Contains($"[Live2D] {Live2DSamples.ModelPath}");
        check(ok, $"[live2d-build] the built game loads Live2D.dll from its own folder and the model from Data.pak ({loadedLine})");
        if (!ok) Console.WriteLine(playerLog);
        Directory.Delete(buildFolder, true);
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
    }
}
