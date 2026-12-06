using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v5.2 VX2 の確認 (--editor-test-section vfx-editor / vfx-editor-view) : VFX Editor / プレビュー / VFX Profiler / シーンビューの形と操作
//   1. 開く : Project のダブルクリックと同じ OpenVfxEditor → プレビューの窓ができ、プレビューの粒が生まれる (Vfx.PlayingCount には数えない)
//   2. 操作 : エミッターを足す / 複製 / 消す / 順を替える、元に戻す / やり直す (窓の中だけ)、モジュールの入 / 切 (切って入れ直すと前の値)
//   3. 問題の印 : 無いパラメーターを使うと赤 (ProblemOf)
//   4. 自動保存 : 時間が過ぎるとファイルに書く (再生中は書かない)
//   5. プレビュー : 止める / 1 フレーム / 速さ / 同じ種なら同じ動き / 熱の色
//   6. VFX Profiler : プレビューの行が出る / GPU の時間を計る
//   7. シーンビュー : VisualEffect を選ぶと形の線と ▶ / ■ / ↺ が出る
//   8. 閉じる : プレビューの粒が消える
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> vfxEditor()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var editor = _app.VfxEditor;
        var effects = new List<VfxEffectInfo>();
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        for (int i = 0; i < 3; i++) yield return 0;

        // ---------- 1. 開く ----------
        var path = _app.Project.CreateVisualEffect("_VfxEditorTest", "Assets");
        check(path != null, $"[vfx-editor] a test asset is made ({path})");
        if (path == null) yield break;
        var opened = _app.OpenVfxEditor(path);
        yield return 0;
        check(opened && editor.IsOpen && editor.Asset != null && editor.PreviewScene != null && editor.PreviewHandle is { IsValid: true },
              "[vfx-editor] double-click opens the VFX Editor with a preview window");
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed.TotalSeconds < 1.5) yield return 0;
        var alive = previewAlive();
        Vfx.GetEffects(effects);
        check(alive > 0 && Vfx.PlayingCount == 0 && effects.Any(e => e.PreviewView != 0 && e.PreviewView == editor.PreviewScene!.View),
              $"[vfx-editor] the preview spawns particles ({alive}) and is not counted as Vfx.PlayAt ({Vfx.PlayingCount})");
        var asset = editor.Asset!;

        // ---------- 2. 操作 / 元に戻す ----------
        var before = asset.Emitters.Count;
        editor.AddEmitter("Fire");
        editor.CommitForTest();
        var added = asset.Emitters.Count == before + 1 && asset.Emitters[^1].Name == "Fire" && editor.SelectedEmitter == before && editor.CanUndo;
        editor.DuplicateEmitter(before);
        editor.CommitForTest();
        var duplicated = asset.Emitters.Count == before + 2 && asset.Emitters[before + 1].Name == "Fire Copy";
        editor.MoveEmitter(before + 1, 0);
        editor.CommitForTest();
        var moved = asset.Emitters[0].Name == "Fire Copy";
        editor.RemoveEmitter(0);
        editor.CommitForTest();
        var removed = asset.Emitters.Count == before + 1 && asset.Emitters[^1].Name == "Fire";
        editor.Undo();
        var undone = asset.Emitters.Count == before + 2 && asset.Emitters[0].Name == "Fire Copy";
        editor.Redo();
        var redone = asset.Emitters.Count == before + 1 && asset.Emitters[0].Name != "Fire Copy";
        check(added && duplicated && moved && removed && undone && redone,
              $"[vfx-editor] add / duplicate / move / remove emitters, Undo / Redo (add {added}, dup {duplicated}, move {moved}, remove {removed}, undo {undone}, redo {redone})");
        var fire = asset.Emitters.First(e => e.Name == "Fire");
        var strength = fire.Update.NoiseStrength;
        var gradient = fire.Update.ColorOverLife;
        editor.SetModuleEnabled(fire, VfxModule.Noise, false);
        editor.SetModuleEnabled(fire, VfxModule.ColorOverLife, false);
        var off = !VfxEditor.IsEnabled(fire, VfxModule.Noise) && fire.Update.ColorOverLife == null;
        editor.SetModuleEnabled(fire, VfxModule.Noise, true);
        editor.SetModuleEnabled(fire, VfxModule.ColorOverLife, true);
        editor.CommitForTest();
        check(off && fire.Update.NoiseStrength == strength && ReferenceEquals(fire.Update.ColorOverLife, gradient) && !VfxEditor.IsOptional(VfxModule.Shape),
              "[vfx-editor] a module switched off and on gets its old values back");

        // ---------- 3. 問題の印 ----------
        var rate = fire.Spawn.Rate;
        fire.Spawn.Rate = new VfxFloat(0.0f) { Param = "Missing" };
        asset.Changed();
        var problem = editor.ProblemOf(fire, VfxModule.SpawnRate);
        var flagged = editor.HasProblem(fire);
        fire.Spawn.Rate = rate;
        asset.Changed();
        editor.CommitForTest();
        check(problem != null && problem.Contains("Missing") && flagged && !editor.HasProblem(fire), $"[vfx-editor] a missing parameter is shown in red ({problem})");

        // ---------- 4. 自動保存 ----------
        var saves = editor.SaveCount;
        editor.ExpireAutoSaveForTest();
        var text = File.ReadAllText(database.FullPath(path));
        check(editor.SaveCount == saves + 1 && !editor.Dirty && text.Contains("\"Fire\"") && VisualEffectAsset.FromJson(text).Emitters.Count == asset.Emitters.Count,
              $"[vfx-editor] auto-save writes the file ({editor.SaveCount - saves} saves)");

        // ---------- 5. プレビュー ----------
        editor.PreviewPaused = true;
        for (int i = 0; i < 5; i++) yield return 0;
        var t0 = editor.PreviewHandle!.Value.Time;
        for (int i = 0; i < 20; i++) yield return 0;
        var t1 = editor.PreviewHandle!.Value.Time;
        editor.StepPreview();
        for (int i = 0; i < 3; i++) yield return 0;
        var t2 = editor.PreviewHandle!.Value.Time;
        check(MathF.Abs(t1 - t0) < 1e-5f && MathF.Abs(t2 - t1 - 1.0f / 60.0f) < 1e-3f, $"[vfx-editor] pause holds the time, Step moves 1/60 s ({t0:0.000} → {t1:0.000} → {t2:0.000})");
        editor.PreviewPaused = false;
        editor.PreviewSpeed = 2.0f;
        yield return 0;
        var clock = Stopwatch.StartNew();
        var s0 = editor.PreviewHandle!.Value.Time;
        while (clock.Elapsed.TotalSeconds < 0.5) yield return 0;
        var rateOfTime = (editor.PreviewHandle!.Value.Time - s0) / clock.Elapsed.TotalSeconds;
        editor.PreviewSpeed = 1.0f;
        check(rateOfTime > 1.6 && rateOfTime < 2.4, $"[vfx-editor] Speed 2 runs the preview twice as fast ({rateOfTime:0.00}x)");
        // 同じ種 → 同じ動き (止めて 1 フレームずつ 40 回)
        var runs = new List<string>();
        for (int run = 0; run < 2; run++)
        {
            editor.PreviewPaused = true;
            editor.RestartPreview();
            for (int i = 0; i < 3; i++) yield return 0;
            for (int i = 0; i < 40; i++) { editor.StepPreview(); yield return 0; }
            for (int i = 0; i < 12; i++) yield return 0;   // GPU の数は 2〜3 フレーム後
            var counts = new int[16];
            var n = editor.PreviewHandle!.Value.GetEmitterAliveCounts(counts);
            runs.Add(string.Join(",", counts.Take(n)) + $" t={editor.PreviewHandle!.Value.Time:0.000}");
        }
        check(runs[0] == runs[1] && !runs[0].StartsWith("0,0"), $"[vfx-editor] the same seed plays the same ({runs[0]} / {runs[1]})");
        editor.PreviewPaused = false;
        editor.PreviewHeat = true;
        for (int i = 0; i < 3; i++) yield return 0;
        check(editor.PreviewScene!.VfxDebugMode == 1, "[vfx-editor] Heat shows the overdraw colors");
        editor.PreviewHeat = false;

        // ---------- 6. VFX Profiler ----------
        _app.VfxProfiler.Show = true;
        wait.Restart();
        while (wait.Elapsed.TotalSeconds < 1.0) yield return 0;
        var profiler = _app.VfxProfiler;
        check(profiler.Samples > 0 && profiler.Effects.Any(e => e.PreviewView != 0) && profiler.LastRows >= 1 && Profiler.PassTimingEnabled && profiler.UpdateGpuMilliseconds >= 0,
              $"[vfx-editor] VFX Profiler lists the effects ({profiler.LastRows} rows, GPU update {profiler.UpdateGpuMilliseconds:0.000} ms, draw {profiler.DrawGpuMilliseconds:0.000} ms)");
        profiler.Show = false;

        // ---------- 7. シーンビュー ----------
        var entity = _app.CreateVisualEffectObject(database.Find(path), new Vector3(0, 0.5f, 0), Entity.Null);
        _app.SetEditorCamera(new Vector3(0, 1.5f, -4.0f), 0, 12);
        for (int i = 0; i < 5; i++) yield return 0;
        check(!entity.IsNull && _app.VfxGizmoLines > 0 && _app.VfxOverlayShown, $"[vfx-editor] the scene view draws the shape ({_app.VfxGizmoLines} lines) and ▶ / ■ / ↺");
        _app.Selected = Entity.Null;
        for (int i = 0; i < 2; i++) yield return 0;
        check(!_app.VfxOverlayShown && _app.VfxGizmoLines == 0, "[vfx-editor] nothing is drawn without a selected Visual Effect");

        // ---------- 8. 閉じる ----------
        editor.Close();
        for (int i = 0; i < 3; i++) yield return 0;
        Vfx.GetEffects(effects);
        check(!editor.IsOpen && editor.PreviewScene == null && !effects.Any(e => e.PreviewView != 0) && _app.Engine.Graphics.Previews.Count == 0,
              "[vfx-editor] closing removes the preview and its particles");

        // 片付け
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);   // v5.3 : 聞かれたままだと置いた物が次の区画に残っていた
        for (int i = 0; i < 3; i++) yield return 0;
        var file = database.FullPath(path);
        if (File.Exists(file)) File.Delete(file);
        if (File.Exists(file + ".meta")) File.Delete(file + ".meta");
        database.Refresh();

        int previewAlive()
        {
            var counts = new int[16];
            var n = editor.PreviewHandle?.GetEmitterAliveCounts(counts) ?? 0;
            return counts.Take(n).Sum();
        }
    }

    // 撮影用 (--editor-test-section vfx-editor-view) : 焚き火を VFX Editor で開いたまま 40 秒 (Flames を選ぶ)
    private IEnumerable<int> vfxEditorView()
    {
        VfxSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(VfxSamples.ScenePath));
        yield return 0;
        _app.OpenVfxEditor(VfxSamples.CampfirePath);
        _app.VfxEditor.SelectedModule = VfxModule.ColorOverLife;
        _app.VfxProfiler.Show = true;
        _app.SetEditorCamera(new Vector3(0, 1.1f, -2.6f), 0, 8);
        if (find("Campfire") is var fire && !fire.IsNull) _app.Selected = fire;
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalSeconds < 40)
        {
            _app.VfxEditor.PreviewHeat = (DateTime.Now - start).TotalSeconds > 25;   // 後半は熱の色
            yield return 0;
        }
        _app.VfxEditor.Close();
        _app.VfxProfiler.Show = false;
    }
}
