using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// Hierarchy の十字キー (v8.3)
//   - ↑ / ↓ : 見えている行の 1 つ上 / 下の物を選ぶ (Inspector・シーンビューの枠も変わる)
//   - → : 閉じている物を開く。開いていれば最初の子を選ぶ
//   - ← : 開いている物を閉じる。閉じていれば (子の無い物も) 親を選ぶ
//   以前は ImGui のキー操作 (NavEnableKeyboard) の枠だけが動き、選んでいる物 (Selected) は変わらなかった。
//   その枠とずれないように、木の子窓は ImGui のキー操作を切り (NoNavInputs)、選んでいる物から動かす
//   (シーンビューで選んだ物からでも続けて動ける)
// ==========================================================================
internal sealed partial class EditorApp
{
    private readonly List<Entity> _hierarchyRows = new();                 // 今のフレームに描いた行 (上から)
    private readonly Dictionary<Entity, (Entity Parent, bool Open, bool HasChildren)> _hierarchyRowInfo = new();
    private readonly Stack<Entity> _hierarchyRowParents = new();
    private Entity _hierarchyOpenRequest, _hierarchyCloseRequest;          // 次のフレームに開く / 閉じる物
    private bool   _hierarchyScrollToSelected;                            // 次のフレームに選んだ物の行が見えるようにする

    /// <summary>確認用 : 今のフレームに Hierarchy に描いた行 (上から)</summary>
    internal IReadOnlyList<Entity> HierarchyRows => _hierarchyRows;

    /// <summary>確認用 : 十字キーで動いた回数</summary>
    internal int HierarchyKeyMoves { get; private set; }

    private void beginHierarchyRows()
    {
        _hierarchyRows.Clear();
        _hierarchyRowInfo.Clear();
        _hierarchyRowParents.Clear();
    }

    // 行の TreeNodeEx の前 : 十字キーで開く / 閉じると決めた物
    private void beforeHierarchyRow(Entity entity)
    {
        if (entity == _hierarchyOpenRequest)  { ImGui.SetNextItemOpen(true);  _hierarchyOpenRequest  = Entity.Null; }
        if (entity == _hierarchyCloseRequest) { ImGui.SetNextItemOpen(false); _hierarchyCloseRequest = Entity.Null; }
    }

    // 行の TreeNodeEx の後 : 行を覚える。選んだ物へ動いた次のフレームは、その行が見えるようにスクロール
    private void afterHierarchyRow(Entity entity, bool open, bool hasChildren)
    {
        _hierarchyRows.Add(entity);
        _hierarchyRowInfo[entity] = (_hierarchyRowParents.Count > 0 ? _hierarchyRowParents.Peek() : Entity.Null, open, hasChildren);
        if (_hierarchyScrollToSelected && entity == _selected)
        {
            _hierarchyScrollToSelected = false;
            if (!ImGui.IsItemVisible() || ImGui.GetItemRectMax().Y > ImGui.GetWindowPos().Y + ImGui.GetWindowHeight() ||
                ImGui.GetItemRectMin().Y < ImGui.GetWindowPos().Y)
                ImGui.SetScrollHereY(0.5f);
        }
    }

    private void pushHierarchyRowParent(Entity entity) => _hierarchyRowParents.Push(entity);
    private void popHierarchyRowParent() => _hierarchyRowParents.Pop();

    // 木を描き終わった後 : Hierarchy にフォーカスがある時だけ、十字キーで選ぶ物を変える
    private void hierarchyKeys()
    {
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) || ImGui.GetIO().WantTextInput || !_renaming.IsNull) return;
        if (_hierarchyRows.Count == 0) return;
        var up    = ImGui.IsKeyPressed(ImGuiKey.UpArrow);
        var down  = ImGui.IsKeyPressed(ImGuiKey.DownArrow);
        var left  = ImGui.IsKeyPressed(ImGuiKey.LeftArrow);
        var right = ImGui.IsKeyPressed(ImGuiKey.RightArrow);
        if (!(up || down || left || right)) return;
        HierarchyMove(up ? ImGuiKey.UpArrow : down ? ImGuiKey.DownArrow : left ? ImGuiKey.LeftArrow : ImGuiKey.RightArrow);
    }

    /// <summary>Hierarchy の十字キー 1 回分 (確認用にも呼ぶ)。今のフレームに描いた行で動く</summary>
    internal void HierarchyMove(ImGuiKey key)
    {
        if (_hierarchyRows.Count == 0) return;
        var index = World.IsAlive(_selected) ? _hierarchyRows.IndexOf(_selected) : -1;
        Entity next = Entity.Null;
        if (key == ImGuiKey.DownArrow)    next = index < 0 ? _hierarchyRows[0] : _hierarchyRows[Math.Min(index + 1, _hierarchyRows.Count - 1)];
        else if (key == ImGuiKey.UpArrow) next = index < 0 ? _hierarchyRows[^1] : _hierarchyRows[Math.Max(index - 1, 0)];
        else if (index >= 0 && _hierarchyRowInfo.TryGetValue(_selected, out var info))
        {
            if (key == ImGuiKey.RightArrow && info.HasChildren)
            {
                if (!info.Open) _hierarchyOpenRequest = _selected;
                else if (index + 1 < _hierarchyRows.Count) next = _hierarchyRows[index + 1];   // 開いていれば、すぐ下の行が最初の子
            }
            else if (key == ImGuiKey.LeftArrow)
            {
                if (info.HasChildren && info.Open) _hierarchyCloseRequest = _selected;
                else if (!info.Parent.IsNull) next = info.Parent;
            }
        }
        if (next.IsNull || next == _selected) return;
        Selected = next;
        _hierarchyScrollToSelected = true;
        HierarchyKeyMoves++;
    }
}
