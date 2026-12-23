using System.Diagnostics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v8.3 : Hierarchy の十字キー / .hlsl を Visual Studio で開く (--editor-test-section hierarchy-nav。全体のテストにも入る)
//   1. ↓ / ↑ : 見えている行の次 / 前の物が選ばれ、Inspector もその物を出す
//   2. ← : 子の無い物 → 親を選ぶ / 開いている物 → 閉じる。→ : 閉じている物 → 開く / 開いている物 → 最初の子
//   3. シーンビューなど別の所で選んだ物から続けて動く。一番上で ↑ は動かない
//   4. 名前を書いている間 / Hierarchy にフォーカスが無い時は動かない
//   5. .hlsl (Shader) / .posteffect.hlsl (PostEffectShader) を開く : Visual Studio があれば devenv /edit "<ファイル>"、無ければ関連付け
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> hierarchyNav()
    {
        var database = _app.Database;
        var io = ImGui.GetIO();
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;

        // 親 (子 2 つ) と、その後ろの物
        var parent = _app.CreateEntity(Entity.Null);
        _app.RenameEntity(parent, "Nav Parent");
        var child1 = _app.CreateEntity(parent);
        _app.RenameEntity(child1, "Nav Child 1");
        var child2 = _app.CreateEntity(parent);
        _app.RenameEntity(child2, "Nav Child 2");
        var after = _app.CreateEntity(Entity.Null);
        _app.RenameEntity(after, "Nav After");
        ImGui.SetWindowFocus("Hierarchy");
        yield return 0;
        yield return 0;

        IEnumerable<int> press(ImGuiKey key)
        {
            io.AddKeyEvent(key, true);
            yield return 0;
            io.AddKeyEvent(key, false);
            yield return 0;
            yield return 0;   // Inspector が新しい物を描く
        }
        bool shown(Entity e) => _app.Selected == e && _app.Inspector.LastDrawn == e && _app.Inspector.LastDrawnFrame >= ImGui.GetFrameCount() - 1;
        string nameOf(Entity e) => World.IsAlive(e) ? EditorApp.NameOf(World, e) : "(none)";

        var rows = _app.HierarchyRows.ToList();
        var order = rows.IndexOf(parent) is var p && p >= 0 && rows.IndexOf(child1) == p + 1 && rows.IndexOf(child2) == p + 2 && rows.IndexOf(after) == p + 3;
        check(order, $"[hierarchy-nav] rows are in the drawn order (parent, child 1, child 2, after) : {rows.Count} rows");

        // ---------- 1. ↓ / ↑ ----------
        _app.Selected = parent;
        yield return 0;
        foreach (var _ in press(ImGuiKey.DownArrow)) yield return 0;
        var down1 = shown(child1);
        foreach (var _ in press(ImGuiKey.DownArrow)) yield return 0;
        var down2 = shown(child2);
        foreach (var _ in press(ImGuiKey.DownArrow)) yield return 0;
        var down3 = shown(after);
        foreach (var _ in press(ImGuiKey.UpArrow)) yield return 0;
        check(down1 && down2 && down3 && shown(child2),
              $"[hierarchy-nav] Down / Up select the next / previous row and the Inspector shows it (now {nameOf(_app.Selected)}, inspector {nameOf(_app.Inspector.LastDrawn)})");

        // ---------- 2. ← / → ----------
        foreach (var _ in press(ImGuiKey.LeftArrow)) yield return 0;
        var toParent = shown(parent);
        foreach (var _ in press(ImGuiKey.LeftArrow)) yield return 0;
        var closed = shown(parent) && !_app.HierarchyRows.Contains(child1) && !_app.HierarchyRows.Contains(child2);
        foreach (var _ in press(ImGuiKey.DownArrow)) yield return 0;
        var skipsHidden = shown(after);
        foreach (var _ in press(ImGuiKey.UpArrow)) yield return 0;
        foreach (var _ in press(ImGuiKey.RightArrow)) yield return 0;
        var opened = shown(parent) && _app.HierarchyRows.Contains(child1);
        foreach (var _ in press(ImGuiKey.RightArrow)) yield return 0;
        check(toParent && closed && skipsHidden && opened && shown(child1),
              $"[hierarchy-nav] Left : leaf → parent, open → close (the closed children are skipped by Down). Right : closed → open, open → first child " +
              $"(parent {toParent}, closed {closed}, skip {skipsHidden}, opened {opened}, child {shown(child1)})");

        // ---------- 3. 別の所で選んだ物から / 一番上 ----------
        _app.Selected = after;   // シーンビューで選んだのと同じ (Selected を変えるだけ)
        yield return 0;
        foreach (var _ in press(ImGuiKey.UpArrow)) yield return 0;
        var fromPicked = shown(child2);
        _app.Selected = _app.HierarchyRows[0];
        var first = _app.Selected;
        yield return 0;
        foreach (var _ in press(ImGuiKey.UpArrow)) yield return 0;
        check(fromPicked && shown(first), $"[hierarchy-nav] moves on from an object selected elsewhere, and Up on the first row stays ({nameOf(first)})");

        // ---------- 4. 名前を書いている間 / フォーカスが無い時 ----------
        _app.Selected = child1;
        yield return 0;
        _app.BeginRename(child1);
        yield return 0;
        yield return 0;
        foreach (var _ in press(ImGuiKey.DownArrow)) yield return 0;
        var whileRenaming = _app.Selected == child1;
        foreach (var _ in press(ImGuiKey.Escape)) yield return 0;
        var renameKept = !_app.IsRenaming && nameOf(child1) == "Nav Child 1";
        ImGui.SetWindowFocus("Inspector");
        yield return 0;
        var moves = _app.HierarchyKeyMoves;
        foreach (var _ in press(ImGuiKey.DownArrow)) yield return 0;
        check(whileRenaming && renameKept && _app.Selected == child1 && _app.HierarchyKeyMoves == moves,
              $"[hierarchy-nav] no move while renaming (F2) or when the Hierarchy is not focused (selected {nameOf(_app.Selected)})");

        // ---------- 5. .hlsl を Visual Studio で開く ----------
        var started = new List<ProcessStartInfo>();
        var original = ScriptEditor.StartProcess;
        ScriptEditor.StartProcess = info => { started.Add(info); return null; };
        try
        {
            foreach (var kind in new[] { AssetKind.Shader, AssetKind.PostEffectShader })
            {
                started.Clear();
                var shader = database.Entries.FirstOrDefault(e => e.Kind == kind);
                if (shader == null) check(true, $"[hierarchy-nav] no {kind} in this project : opening is skipped");
                else
                {
                    _app.Project.OpenShaderFile(shader.Path);
                    var full = database.FullPath(shader.Path);
                    var devenv = ScriptEditor.VisualStudio;
                    var info = started.LastOrDefault();
                    var ok = devenv != null
                        ? info != null && info.FileName == devenv && !info.UseShellExecute && info.Arguments == $"/edit \"{full}\""
                        : info != null && info.FileName == full && info.UseShellExecute;
                    check(ok && started.Count == 1,
                          $"[hierarchy-nav] {kind} {shader.Path} opens with {(devenv != null ? $"Visual Studio ({Path.GetFileName(devenv)} {info?.Arguments})" : "the Windows file association (no Visual Studio)")}");
                }
            }
        }
        finally { ScriptEditor.StartProcess = original; }

        // 片付け : 足した物は保存せずに開き直す
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
    }
}
