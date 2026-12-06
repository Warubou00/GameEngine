using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// カットシーンの窓の絵 (v3.3 CS3)。状態と操作は CutsceneEditor.cs
//   行 = 役の見出し / トラック / 全体の見出し / 全体のトラック。左の木と中央のタイムラインは同じ行の高さ (同じ子の窓でまとめて縦に動く)
//   タイムライン : フレーム → x = 左端 + (フレーム - _viewStart) × _pixelsPerFrame
//     Ctrl + ホイール : マウスの所を中心に拡大 / 縮小、Shift + ホイール / 中ボタンのドラッグ : 横に動かす
// ==========================================================================
public sealed partial class CutsceneEditor
{
    private const float RowHeight = 22f, TreeWidth = 250f, DetailsWidth = 300f, RulerHeight = 24f;
    private float _pixelsPerFrame = 6f;
    private float _viewStart = -5f;

    private enum DragKind { None, Key, SectionMove, SectionStart, SectionEnd, Event }
    private DragKind _drag;
    private int _dragBinding, _dragTrack, _dragIndex, _dragFrame, _dragStartValue, _dragEndValue;
    private float _dragMouseX;
    private (int Binding, int Track, int Frame) _popup;

    private readonly record struct Row(int Binding, int Track);   // Track = -1 は見出し (Binding = -1 は全体)

    private List<Row> rows()
    {
        var list = new List<Row>();
        for (int b = 0; b < Asset!.Bindings.Count; b++)
        {
            list.Add(new Row(b, -1));
            for (int t = 0; t < Asset.Bindings[b].Tracks.Count; t++) list.Add(new Row(b, t));
        }
        list.Add(new Row(-1, -1));
        for (int t = 0; t < Asset.Tracks.Count; t++) list.Add(new Row(-1, t));
        return list;
    }

    private float xOf(float frame, float left) => left + (frame - _viewStart) * _pixelsPerFrame;
    private float frameAt(float x, float left) => (x - left) / _pixelsPerFrame + _viewStart;

    public void Draw()
    {
        HasFocus = false;
        if (!IsOpen || Asset == null) return;
        var asset = Asset;
        UpdatePreview(ImGui.GetIO().DeltaTime);
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowSize(new Vector2(Math.Min(1400, viewport.WorkSize.X * 0.85f), Math.Min(520, viewport.WorkSize.Y * 0.5f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(viewport.WorkPos + new Vector2(viewport.WorkSize.X * 0.5f, viewport.WorkSize.Y * 0.7f), ImGuiCond.FirstUseEver, new Vector2(0.5f, 0.5f));
        if (_focusNext) { ImGui.SetNextWindowFocus(); _focusNext = false; }
        ImGui.SetNextWindowBgAlpha(1f);
        bool open = true;
        var title = $"Cutscene - {System.IO.Path.GetFileName(Path)}{(_dirty ? " *" : "")}###CutsceneEditor";
        var visible = ImGui.Begin(title, ref open, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!open) { ImGui.End(); Close(); return; }
        if (visible)
        {
            HasFocus = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
            drawToolbar(asset);
            var avail = ImGui.GetContentRegionAvail();
            ImGui.BeginChild("##main", new Vector2(Math.Max(200, avail.X - DetailsWidth - 8), avail.Y), ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            drawTimeline(asset);
            ImGui.EndChild();
            ImGui.SameLine();
            ImGui.BeginChild("##details", new Vector2(DetailsWidth, avail.Y), ImGuiChildFlags.Borders);
            drawDetails(asset);
            ImGui.EndChild();
            if (HasFocus) handleKeys();
        }
        ImGui.End();
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) Commit();
        if (_dirty && ImGui.GetTime() - _changedAt > SaveDelay && !ImGui.IsAnyItemActive()) Flush();
    }

    private void handleKeys()
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput) return;
        if (io.KeyCtrl)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Z)) { if (io.KeyShift) Redo(); else Undo(); }
            if (ImGui.IsKeyPressed(ImGuiKey.Y)) Redo();
            if (ImGui.IsKeyPressed(ImGuiKey.S)) Flush();
            return;
        }
        if (ImGui.IsKeyPressed(ImGuiKey.Space)) Playing = !Playing;
        if (ImGui.IsKeyPressed(ImGuiKey.LeftArrow)) { Playing = false; Frame = MathF.Max(0, MathF.Round(Frame) - 1); }
        if (ImGui.IsKeyPressed(ImGuiKey.RightArrow)) { Playing = false; Frame = MathF.Min(Asset!.Length, MathF.Round(Frame) + 1); }
        if (ImGui.IsKeyPressed(ImGuiKey.Home)) Frame = 0;
        if (ImGui.IsKeyPressed(ImGuiKey.End)) Frame = Asset!.Length;
        if (ImGui.IsKeyPressed(ImGuiKey.S) && SelectedTrack >= 0) KeyCurrent(SelectedBinding, SelectedTrack);
        if (ImGui.IsKeyPressed(ImGuiKey.Delete)) deleteSelection();
    }

    private void deleteSelection()
    {
        switch (Selection)
        {
        case SelectionKind.Key: DeleteKeys(SelectedBinding, SelectedTrack, SelectedFrame); break;
        case SelectionKind.Section: RemoveSection(SelectedBinding, SelectedTrack, SelectedIndex); break;
        case SelectionKind.Event: RemoveEvent(SelectedBinding, SelectedTrack, SelectedIndex); break;
        case SelectionKind.Track: RemoveTrack(SelectedBinding, SelectedTrack); break;
        case SelectionKind.Binding: RemoveBinding(SelectedBinding); break;
        }
    }

    // ---------------------------------------------------------------------
    // 道具
    // ---------------------------------------------------------------------

    private void drawToolbar(Cutscene asset)
    {
        if (ImGui.Button("Save")) Flush();
        ImGui.SameLine();
        ImGui.BeginDisabled(_undo.Count == 0);
        if (ImGui.Button("Undo")) Undo();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(_redo.Count == 0);
        if (ImGui.Button("Redo")) Redo();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();
        if (ImGui.Button("|<")) { Frame = 0; Playing = false; }
        ImGui.SameLine();
        if (ImGui.Button(Playing ? "Pause" : "Play")) Playing = !Playing;
        ImGui.SameLine();
        if (ImGui.Button("Stop")) { Playing = false; Frame = 0; }
        ImGui.SameLine();
        if (ImGui.Button(">|")) { Frame = asset.Length; Playing = false; }
        ImGui.SameLine();
        ImGui.Checkbox("Loop", ref Loop);
        ImGui.SameLine();
        drawAudioToolbar();   // v4.6 : 確認の音 / スクラブ
        ImGui.SameLine();
        ImGui.SetNextItemWidth(70);
        var frame = (int)MathF.Round(Frame);
        if (ImGui.DragInt("##frame", ref frame, 0.2f, 0, Math.Max(0, asset.Length))) { Frame = frame; Playing = false; }
        ImGui.SameLine();
        ImGui.TextDisabled($"/ {asset.Length}  ({asset.TimeOf(frame):F2} / {asset.Duration:F2} s)");
        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();
        ImGui.Checkbox("Preview in scene", ref PreviewInScene);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Show the values at this time in the scene while editing (put back when the window closes, before saving the scene and before Play)");
        ImGui.SameLine();
        ImGui.BeginDisabled(!PreviewInScene);
        ImGui.Checkbox("Camera", ref LookThroughCamera);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Look through the camera of the Camera Cuts track in the scene view");
        ImGui.SameLine();
        ImGui.Checkbox("Auto Key", ref AutoKey);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Moving a bound object in the scene view sets Transform keys at this time");
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.Checkbox("Curves", ref ShowCurves);   // v3.4
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Show the curve editor of the selected track under the timeline");
        ImGui.SameLine();
        ImGui.BeginDisabled(SelectedTrack < 0 || SelectedTrackObject is not (CutsceneTransformTrack or CutscenePropertyTrack or CutsceneFadeTrack) || (SelectedBinding < 0 && SelectedTrackObject is not CutsceneFadeTrack));
        if (ImGui.Button("Key (S)")) KeyCurrent(SelectedBinding, SelectedTrack);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Set a key at this time from the bound object's current value (select a Transform / Property track)");
        var player = PreviewPlayer;
        ImGui.SameLine();
        ImGui.TextDisabled(player.IsNull ? "(no Cutscene Player uses this)" : $"player : {EditorApp.NameOf(_engine.World, player)}");
    }

    // ---------------------------------------------------------------------
    // 木 + タイムライン
    // ---------------------------------------------------------------------

    private void drawTimeline(Cutscene asset)
    {
        var origin = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        var left = origin.X + TreeWidth;
        var width = Math.Max(50, avail.X - TreeWidth);
        var draw = ImGui.GetWindowDrawList();

        // 見出しの行 : 役を足す + 目盛り
        if (ImGui.Button("+ Binding")) ImGui.OpenPopup("##addBinding");
        if (ImGui.BeginPopup("##addBinding"))
        {
            var selected = SelectedEntity?.Invoke() ?? Entity.Null;
            ImGui.BeginDisabled(selected.IsNull || !_engine.World.IsAlive(selected));
            if (ImGui.MenuItem(selected.IsNull ? "Selected object (select one in Hierarchy)" : $"Selected object : {EditorApp.NameOf(_engine.World, selected)}")) AddBinding(selected);
            ImGui.EndDisabled();
            if (ImGui.MenuItem("Runtime binding (set by a script / Cutscene Player)")) AddBinding(Entity.Null, "Actor");
            ImGui.TextDisabled("Spawn binding : drag a prefab from Project onto the track list");   // v3.4
            ImGui.EndPopup();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Or drag objects from Hierarchy onto the track list");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(TreeWidth - ImGui.GetCursorPosX() - 8);
        var ppf = _pixelsPerFrame;
        if (ImGui.SliderFloat("##zoom", ref ppf, 0.5f, 40f, "zoom %.1f px/f", ImGuiSliderFlags.Logarithmic)) _pixelsPerFrame = ppf;
        var rulerY = origin.Y;
        ImGui.SetCursorScreenPos(new Vector2(left, rulerY));
        ImGui.InvisibleButton("##ruler", new Vector2(width, RulerHeight));
        if (ImGui.IsItemActive()) { Playing = false; Frame = Math.Clamp(MathF.Round(frameAt(ImGui.GetIO().MousePos.X, left)), 0, asset.Length); }
        drawRuler(draw, asset, left, rulerY, width);
        var rowsTop = rulerY + RulerHeight + 2;
        ImGui.SetCursorScreenPos(new Vector2(origin.X, rowsTop));

        // 行 (縦に動く子の窓)
        var curvesHeight = ShowCurves ? Math.Min(CurvesHeight, avail.Y * 0.55f) : 0;   // v3.4 : 曲線エディターの分
        ImGui.BeginChild("##rows", new Vector2(avail.X, Math.Max(40, avail.Y - RulerHeight - 2 - curvesHeight)), ImGuiChildFlags.None);
        var rowDraw = ImGui.GetWindowDrawList();
        var list = rows();
        var top = ImGui.GetCursorScreenPos().Y;
        var clipMin = ImGui.GetWindowPos();
        var clipMax = clipMin + ImGui.GetWindowSize();
        for (int i = 0; i < list.Count; i++)
        {
            var y = top + i * RowHeight;
            if (y + RowHeight < clipMin.Y || y > clipMax.Y) continue;   // 見えている行だけ描く (大きいカットシーンでも重くならない)
            ImGui.PushID(i);
            drawTreeRow(list[i], origin.X, y);
            drawTimelineRow(rowDraw, list[i], left, y, width);
            ImGui.PopID();
        }
        ImGui.SetCursorScreenPos(new Vector2(origin.X, top + list.Count * RowHeight));
        // 木の下 (何も無い所) へ Hierarchy の物を落とすと役になる
        ImGui.Dummy(new Vector2(TreeWidth, Math.Max(RowHeight * 2, clipMax.Y - (top + list.Count * RowHeight))));
        acceptEntityDrop();
        // 今の時間の線
        var px = xOf(Frame, left);
        if (px >= left && px <= left + width) rowDraw.AddLine(new Vector2(px, clipMin.Y), new Vector2(px, clipMax.Y), 0xFF3080FFu, 1.5f);
        handleZoomAndPan(asset, left, width);
        ImGui.EndChild();
        if (ShowCurves) drawCurves(origin.X, left, width, rowsTop + Math.Max(40, avail.Y - RulerHeight - 2 - curvesHeight) + 2, curvesHeight - 4);   // v3.4
    }

    private void drawRuler(ImDrawListPtr draw, Cutscene asset, float left, float y, float width)
    {
        draw.AddRectFilled(new Vector2(left, y), new Vector2(left + width, y + RulerHeight), 0xFF2A2A2Au);
        // 目盛りの間隔 : 文字が重ならない程度 (1 / 5 / 10 / 30 / 60 ... フレーム)
        int step = 1;
        foreach (var s in new[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800 }) { step = s; if (s * _pixelsPerFrame >= 50) break; }
        var first = (int)MathF.Floor(_viewStart / step) * step;
        for (int f = first; xOf(f, left) <= left + width; f += step)
        {
            var x = xOf(f, left);
            if (x < left) continue;
            draw.AddLine(new Vector2(x, y + RulerHeight - 8), new Vector2(x, y + RulerHeight), 0xFF909090u);
            draw.AddText(new Vector2(x + 2, y + 2), 0xFFB0B0B0u, f.ToString());
        }
        // 長さの外は暗く
        var endX = xOf(asset.Length, left);
        if (endX < left + width) draw.AddRectFilled(new Vector2(Math.Max(left, endX), y), new Vector2(left + width, y + RulerHeight), 0x60000000u);
        var px = xOf(Frame, left);
        if (px >= left && px <= left + width)
        {
            draw.AddTriangleFilled(new Vector2(px - 6, y + RulerHeight - 10), new Vector2(px + 6, y + RulerHeight - 10), new Vector2(px, y + RulerHeight), 0xFF3080FFu);
            draw.AddText(new Vector2(px + 4, y + 2), 0xFFFFFFFFu, $"{MathF.Round(Frame)}");
        }
    }

    private void drawTreeRow(Row row, float x, float y)
    {
        var asset = Asset!;
        ImGui.SetCursorScreenPos(new Vector2(x, y));
        if (row.Track < 0)
        {
            // 見出し
            if (row.Binding < 0)
            {
                ImGui.SetCursorScreenPos(new Vector2(x + 2, y + 3));
                ImGui.TextColored(new Vector4(0.7f, 0.8f, 1f, 1f), "Master tracks");
                ImGui.SameLine();
                ImGui.SetCursorScreenPos(new Vector2(x + TreeWidth - 26, y));
                if (ImGui.SmallButton("+##master")) ImGui.OpenPopup("##addMaster");
                if (ImGui.BeginPopup("##addMaster"))
                {
                    if (ImGui.MenuItem("Camera Cuts")) AddTrack(-1, CutsceneTrackKind.CameraCut);
                    if (ImGui.MenuItem("Events")) AddTrack(-1, CutsceneTrackKind.Event);
                    if (ImGui.MenuItem("Audio")) AddTrack(-1, CutsceneTrackKind.Audio);
                    if (ImGui.MenuItem("Shots (sub cutscenes)")) AddTrack(-1, CutsceneTrackKind.SubCutscene);   // v3.4
                    if (ImGui.MenuItem("Fade")) AddTrack(-1, CutsceneTrackKind.Fade);
                    if (ImGui.MenuItem("Subtitles")) AddTrack(-1, CutsceneTrackKind.Subtitle);
                    ImGui.EndPopup();
                }
                return;
            }
            var b = asset.Bindings[row.Binding];
            var e = EntityOf(row.Binding);
            var found = !e.IsNull && _engine.World.IsAlive(e);
            var label = $"{b.Name}{(b.Kind == CutsceneBindingKind.Runtime ? "  (runtime)" : b.Kind == CutsceneBindingKind.Spawn ? "  (spawn)" : "")}{(found || b.Kind == CutsceneBindingKind.Spawn ? "" : "  - not found")}";
            if (ImGui.Selectable($"{label}##b", Selection == SelectionKind.Binding && SelectedBinding == row.Binding, ImGuiSelectableFlags.None, new Vector2(TreeWidth - 30, RowHeight - 2)))
                Select(SelectionKind.Binding, row.Binding);
            if (ImGui.BeginDragDropTarget()) { acceptEntityOnBinding(row.Binding); ImGui.EndDragDropTarget(); }
            if (ImGui.BeginPopupContextItem("##bctx"))
            {
                if (ImGui.MenuItem("Remove Binding")) RemoveBinding(row.Binding);
                ImGui.EndPopup();
            }
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new Vector2(x + TreeWidth - 26, y));
            if (ImGui.SmallButton("+##track")) ImGui.OpenPopup("##addTrack");
            if (ImGui.BeginPopup("##addTrack"))
            {
                drawAddTrackMenu(row.Binding, e);
                ImGui.EndPopup();
            }
            return;
        }
        var track = TracksOf(row.Binding)[row.Track];
        ImGui.SetCursorScreenPos(new Vector2(x + 16, y));
        var enabled = !track.Muted;
        if (ImGui.Checkbox("##mute", ref enabled)) { track.Muted = !enabled; Changed(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Unchecked = muted");
        ImGui.SameLine();
        var name = string.IsNullOrEmpty(track.Name) ? track.Kind.ToString() : track.Name;
        if (ImGui.Selectable($"{name}##t", Selection != SelectionKind.None && Selection != SelectionKind.Binding && SelectedBinding == row.Binding && SelectedTrack == row.Track,
                             ImGuiSelectableFlags.None, new Vector2(TreeWidth - 52, RowHeight - 2)))
            Select(SelectionKind.Track, row.Binding, row.Track);
        if (ImGui.BeginPopupContextItem("##tctx"))
        {
            if (ImGui.MenuItem("Remove Track")) RemoveTrack(row.Binding, row.Track);
            ImGui.EndPopup();
        }
    }

    private void drawAddTrackMenu(int binding, Entity entity)
    {
        var world = _engine.World;
        if (ImGui.MenuItem("Transform")) AddTrack(binding, CutsceneTrackKind.Transform);
        if (ImGui.BeginMenu("Property"))
        {
            // 役の物の、動かせるフィールド (float / int / enum / bool / Vector2-4)
            if (entity.IsNull || !world.IsAlive(entity)) ImGui.TextDisabled("(the binding has no object)");
            else
            {
                foreach (var type in ComponentRegistry.KnownComponents())
                {
                    if (type.Hidden || !world.GetPool(type.Type).Has(entity.Id) || type.Type == typeof(Transform) || type.Type == typeof(EntityInfo)) continue;
                    var fields = type.Fields.Where(f => !f.HideInInspector && CutscenePropertyTrack.TypeOf(f.FieldType) != null).ToList();
                    if (fields.Count == 0 || !ImGui.BeginMenu(type.DisplayName)) continue;
                    foreach (var f in fields) if (ImGui.MenuItem($"{f.Name}  ({f.FieldType.Name})")) AddTrack(binding, CutsceneTrackKind.Property, type.TypeName, f.Name);
                    ImGui.EndMenu();
                }
            }
            ImGui.EndMenu();
        }
        if (ImGui.MenuItem("Activation")) AddTrack(binding, CutsceneTrackKind.Activation);
        if (ImGui.MenuItem("Animation")) AddTrack(binding, CutsceneTrackKind.Animation);
        if (ImGui.MenuItem("Events")) AddTrack(binding, CutsceneTrackKind.Event);
        if (ImGui.MenuItem("Audio")) AddTrack(binding, CutsceneTrackKind.Audio);
        if (ImGui.MenuItem("Sprite Animation")) AddTrack(binding, CutsceneTrackKind.SpriteAnimation);   // v3.4
        if (ImGui.MenuItem("VFX")) AddTrack(binding, CutsceneTrackKind.Vfx);   // v5.7
    }

    private unsafe void acceptEntityDrop()
    {
        if (!ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload("ENTITY");
        var dragged = DraggedEntity?.Invoke() ?? Entity.Null;
        if (payload.NativePtr != null && !dragged.IsNull) AddBinding(dragged);
        if (ProjectPanel.AcceptDrop(AssetKind.Prefab) is { } prefab) AddSpawnBinding(prefab.Path);   // v3.4 : プレハブ = Spawn の役
        ImGui.EndDragDropTarget();
    }

    // 役の見出しへ落とす : 役の物を差し替える (Scene の役にする)
    private unsafe void acceptEntityOnBinding(int binding)
    {
        var payload = ImGui.AcceptDragDropPayload("ENTITY");
        var dragged = DraggedEntity?.Invoke() ?? Entity.Null;
        if (payload.NativePtr == null || dragged.IsNull) return;
        SetBindingObject(binding, dragged);
    }

    /// <summary>役をシーンの物に結ぶ (Scene の役になる)</summary>
    public void SetBindingObject(int binding, Entity entity)
    {
        var world = _engine.World;
        if (Asset == null || binding < 0 || binding >= Asset.Bindings.Count || !world.IsAlive(entity) || !world.Has<EntityInfo>(entity)) return;
        var b = Asset.Bindings[binding];
        var info = world.Get<EntityInfo>(entity);
        b.Kind = CutsceneBindingKind.Scene;
        b.SceneObject = info.Id;
        b.ObjectName = info.Name ?? "";
        Changed(structure: true);
        Commit();
    }

    private void drawTimelineRow(ImDrawListPtr draw, Row row, float left, float y, float width)
    {
        var asset = Asset!;
        var min = new Vector2(left, y);
        var max = new Vector2(left + width, y + RowHeight - 1);
        var header = row.Track < 0;
        draw.AddRectFilled(min, max, header ? 0xFF303030u : 0xFF242424u);
        var endX = xOf(asset.Length, left);
        if (endX < max.X) draw.AddRectFilled(new Vector2(Math.Max(left, endX), y), max, 0x50000000u);
        if (header) return;
        var track = TracksOf(row.Binding)[row.Track];
        var muted = track.Muted ? 0x80u : 0xFFu;
        uint color(uint rgb) => (muted << 24) | rgb;
        draw.PushClipRect(min, max, true);

        // 見えない釦 : 押す / ドラッグ / 右クリック
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton("##tl", max - min, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var mouse = ImGui.GetIO().MousePos;
        var mouseFrame = (int)MathF.Round(frameAt(mouse.X, left));
        var hovered = ImGui.IsItemHovered();

        switch (track)
        {
        case CutsceneTransformTrack or CutscenePropertyTrack or CutsceneFadeTrack:
        {
            var frames = KeyFramesOf(track);
            foreach (var f in frames)
            {
                var x = xOf(f, left);
                if (x < left - 8 || x > max.X + 8) continue;
                var selected = Selection == SelectionKind.Key && SelectedBinding == row.Binding && SelectedTrack == row.Track && SelectedFrame == f;
                diamond(draw, new Vector2(x, y + RowHeight * 0.5f), 5.5f, selected ? 0xFF40D0FFu : color(0xE0E0E0));
            }
            if (ImGui.IsItemActivated() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                var hit = frames.Where(f => MathF.Abs(xOf(f, left) - mouse.X) <= 6).Select(f => (int?)f).FirstOrDefault();
                if (hit is { } f) { Select(SelectionKind.Key, row.Binding, row.Track, f); beginDrag(DragKind.Key, row, -1, f); }
                else { Select(SelectionKind.Track, row.Binding, row.Track); Frame = Math.Clamp(mouseFrame, 0, asset.Length); Playing = false; }
            }
            break;
        }
        case CutsceneEventTrack et:
            for (int i = 0; i < et.Keys.Count; i++)
            {
                var k = et.Keys[i];
                var x = xOf(k.Frame, left);
                if (x < left - 80 || x > max.X) continue;
                var selected = Selection == SelectionKind.Event && SelectedBinding == row.Binding && SelectedTrack == row.Track && SelectedIndex == i;
                var c = selected ? 0xFF40D0FFu : color(0x60C0FF);
                draw.AddTriangleFilled(new Vector2(x - 5, y + 3), new Vector2(x + 5, y + 3), new Vector2(x, y + RowHeight - 4), c);
                draw.AddText(new Vector2(x + 7, y + 3), color(0xD0D0D0), k.Name);
            }
            if (ImGui.IsItemActivated() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                var hit = Enumerable.Range(0, et.Keys.Count).Where(i => MathF.Abs(xOf(et.Keys[i].Frame, left) - mouse.X) <= 6).Select(i => (int?)i).FirstOrDefault();
                if (hit is { } i) { Select(SelectionKind.Event, row.Binding, row.Track, index: i); beginDrag(DragKind.Event, row, i, et.Keys[i].Frame); }
                else { Select(SelectionKind.Track, row.Binding, row.Track); Frame = Math.Clamp(mouseFrame, 0, asset.Length); Playing = false; }
            }
            break;
        default:
        {
            var sections = SectionsOf(track) ?? new List<CutsceneSection>();
            for (int i = 0; i < sections.Count; i++)
            {
                var s = sections[i];
                var x0 = xOf(s.Start, left);
                var x1 = xOf(s.End, left);
                if (x1 < left || x0 > max.X) continue;
                var selected = Selection == SelectionKind.Section && SelectedBinding == row.Binding && SelectedTrack == row.Track && SelectedIndex == i;
                var fill = track switch
                {
                    CutsceneAnimationTrack => 0x3C8040u, CutsceneAudioTrack => 0x8C6030u, CutsceneCameraCutTrack => 0x305AA0u,
                    CutsceneSubCutsceneTrack => 0x7040A0u, CutsceneSpriteAnimationTrack => 0x4C9090u, CutsceneSubtitleTrack => 0x505050u,   // v3.4
                    CutsceneVfxTrack => 0xA05030u, _ => 0x607080u,   // v5.7
                };
                draw.AddRectFilled(new Vector2(x0, y + 2), new Vector2(x1, y + RowHeight - 3), color(fill), 3f);
                draw.AddRect(new Vector2(x0, y + 2), new Vector2(x1, y + RowHeight - 3), selected ? 0xFF40D0FFu : color(0x101010), 3f, ImDrawFlags.None, selected ? 2f : 1f);
                var text = s switch
                {
                    CutsceneAnimationSection a => string.IsNullOrEmpty(a.Clip) ? "(no clip)" : System.IO.Path.GetFileName(a.Clip),
                    CutsceneAudioSection a => !string.IsNullOrEmpty(a.Event) ? System.IO.Path.GetFileName(a.Event) : string.IsNullOrEmpty(a.Sound) ? "(no sound)" : System.IO.Path.GetFileName(a.Sound),
                    CutsceneCameraSection c => string.IsNullOrEmpty(c.Camera) ? "(no camera)" : c.Camera,
                    CutsceneSubSection sub => string.IsNullOrEmpty(sub.Cutscene) ? "(no cutscene)" : System.IO.Path.GetFileName(sub.Cutscene).Replace(Cutscene.Extension, ""),   // v3.4
                    CutsceneSpriteSection sp => string.IsNullOrEmpty(sp.Animation) ? "(no sprite animation)" : System.IO.Path.GetFileName(sp.Animation),
                    CutsceneSubtitleSection su => string.IsNullOrEmpty(su.Text) ? "(empty)" : su.Text,
                    CutsceneVfxSection v => vfxSectionLabel(row.Binding, v),   // v5.7
                    _ => "active",
                };
                if (s is CutsceneAudioSection audioSection) drawAudioSectionContents(draw, audioSection, x0, x1, y + 3, y + RowHeight - 4, left, max.X);   // v4.6 : 波形 / 音量の線
                draw.AddText(new Vector2(Math.Max(x0, left) + 4, y + 3), 0xFFFFFFFFu, text);
            }
            if (ImGui.IsItemActivated() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                int hit = -1;
                for (int i = sections.Count - 1; i >= 0 && hit < 0; i--)
                    if (mouse.X >= xOf(sections[i].Start, left) - 4 && mouse.X <= xOf(sections[i].End, left) + 4) hit = i;
                if (hit >= 0)
                {
                    var s = sections[hit];
                    Select(SelectionKind.Section, row.Binding, row.Track, index: hit);
                    var kind = MathF.Abs(mouse.X - xOf(s.Start, left)) <= 5 ? DragKind.SectionStart : MathF.Abs(mouse.X - xOf(s.End, left)) <= 5 ? DragKind.SectionEnd : DragKind.SectionMove;
                    beginDrag(kind, row, hit, 0);
                    _dragStartValue = s.Start;
                    _dragEndValue = s.End;
                }
                else { Select(SelectionKind.Track, row.Binding, row.Track); Frame = Math.Clamp(mouseFrame, 0, asset.Length); Playing = false; }
            }
            break;
        }
        }
        draw.PopClipRect();

        // ドラッグ中
        if (ImGui.IsItemActive() && _drag != DragKind.None && _dragBinding == row.Binding && _dragTrack == row.Track && ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var delta = (int)MathF.Round((mouse.X - _dragMouseX) / _pixelsPerFrame);
            switch (_drag)
            {
            case DragKind.Key:
                var to = _dragFrame + delta;
                if (to != SelectedFrame && MoveKeys(row.Binding, row.Track, SelectedFrame, to)) { }
                break;
            case DragKind.Event:
                if (_dragFrame + delta != (track as CutsceneEventTrack)!.Keys[SelectedIndex].Frame) SelectedIndex = MoveEvent(row.Binding, row.Track, SelectedIndex, _dragFrame + delta);
                break;
            case DragKind.SectionMove: SetSection(row.Binding, row.Track, _dragIndex, _dragStartValue + delta, _dragEndValue + delta); break;
            case DragKind.SectionStart: SetSection(row.Binding, row.Track, _dragIndex, Math.Min(_dragStartValue + delta, _dragEndValue - 1), _dragEndValue); break;
            case DragKind.SectionEnd: SetSection(row.Binding, row.Track, _dragIndex, _dragStartValue, Math.Max(_dragEndValue + delta, _dragStartValue + 1)); break;
            }
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && _drag != DragKind.None) { _drag = DragKind.None; asset.FitLength(); }

        // 右クリック : 足す / 消す
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _popup = (row.Binding, row.Track, mouseFrame);
            ImGui.OpenPopup("##rowMenu");
        }
        if (ImGui.BeginPopup("##rowMenu"))
        {
            var (pb, pt, pf) = _popup;
            var t = TrackAt(pb, pt);
            ImGui.TextDisabled($"frame {pf}");
            switch (t)
            {
            case CutsceneTransformTrack or CutscenePropertyTrack or CutsceneFadeTrack:
                if (ImGui.MenuItem("Set key here (current value)")) { Frame = Math.Max(0, pf); KeyCurrent(pb, pt); }
                if (KeyFramesOf(t).Contains(pf) && ImGui.MenuItem("Delete key")) DeleteKeys(pb, pt, pf);
                break;
            case CutsceneEventTrack:
                if (ImGui.MenuItem("Add event here")) AddEvent(pb, pt, Math.Max(0, pf));
                break;
            default:
                if (ImGui.MenuItem("Add section here")) AddSection(pb, pt, Math.Max(0, pf));
                break;
            }
            if (ImGui.MenuItem("Remove track")) RemoveTrack(pb, pt);
            ImGui.EndPopup();
        }
    }

    // v5.7 : VFX の区間の名前 (役の VisualEffect のアセット)
    private string vfxSectionLabel(int binding, CutsceneVfxSection v)
    {
        var e = EntityOf(binding);
        var world = _engine.World;
        var name = !e.IsNull && world.IsAlive(e) && world.Has<VisualEffect>(e) ? world.Get<VisualEffect>(e).Asset?.Path : null;
        var label = name == null ? "(no VisualEffect)" : System.IO.Path.GetFileName(name).Replace(".vfx.json", "");
        return v.StartTime != 0 || v.Speed != 1 ? $"{label} ({v.StartTime:0.##}s x{v.Speed:0.##})" : label;
    }

    private void beginDrag(DragKind kind, Row row, int index, int frame)
    {
        _drag = kind;
        _dragBinding = row.Binding;
        _dragTrack = row.Track;
        _dragIndex = index;
        _dragFrame = frame;
        _dragMouseX = ImGui.GetIO().MousePos.X;
    }

    private static void diamond(ImDrawListPtr draw, Vector2 c, float r, uint color)
    {
        draw.AddQuadFilled(c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), color);
        draw.AddQuad(c + new Vector2(0, -r), c + new Vector2(r, 0), c + new Vector2(0, r), c + new Vector2(-r, 0), 0xFF101010u);
    }

    private void handleZoomAndPan(Cutscene asset, float left, float width)
    {
        if (!ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows)) return;
        var io = ImGui.GetIO();
        if (io.MousePos.X < left) return;
        if (io.MouseWheel != 0 && io.KeyCtrl)
        {
            var at = frameAt(io.MousePos.X, left);
            _pixelsPerFrame = Math.Clamp(_pixelsPerFrame * MathF.Pow(1.2f, io.MouseWheel), 0.5f, 40f);
            _viewStart = at - (io.MousePos.X - left) / _pixelsPerFrame;
        }
        else if (io.MouseWheel != 0 && io.KeyShift) _viewStart -= io.MouseWheel * 40 / _pixelsPerFrame;
        if (ImGui.IsMouseDragging(ImGuiMouseButton.Middle)) _viewStart -= io.MouseDelta.X / _pixelsPerFrame;
        _viewStart = Math.Clamp(_viewStart, -50, Math.Max(0, asset.Length));
    }

    /// <summary>今の時間が見える所へ (確認用)</summary>
    public void FrameAll(float width)
    {
        if (Asset == null || width <= 0) return;
        _pixelsPerFrame = Math.Clamp(width / Math.Max(30, Asset.Length + 10), 0.5f, 40f);
        _viewStart = -5;
    }

    // ---------------------------------------------------------------------
    // 右 : 選んだ物の設定
    // ---------------------------------------------------------------------

    private void drawDetails(Cutscene asset)
    {
        switch (Selection)
        {
        case SelectionKind.Key: drawKeyDetails(); break;
        case SelectionKind.Section: drawSectionDetails(); break;
        case SelectionKind.Event: drawEventDetails(); break;
        case SelectionKind.Track: drawTrackDetails(); break;
        case SelectionKind.Binding: drawBindingDetails(); break;
        default: drawCutsceneDetails(asset); break;
        }
    }

    private void drawCutsceneDetails(Cutscene asset)
    {
        ImGui.SeparatorText("Cutscene");
        var rate = asset.FrameRate;
        if (ImGui.DragFloat("Frame Rate", ref rate, 0.5f, 1, 240, "%.0f fps")) { asset.FrameRate = Math.Max(1, rate); Changed(); }
        var length = asset.Length;
        if (ImGui.DragInt("Length (frames)", ref length, 1, 0, 1_000_000)) { asset.Length = Math.Max(0, length); Changed(); }
        ImGui.TextDisabled($"= {asset.Duration:F2} s");
        var wrap = (int)asset.Wrap;
        if (ImGui.Combo("Wrap", ref wrap, "Once\0Loop\0")) { asset.Wrap = (CutsceneWrapMode)wrap; Changed(); }
        if (ImGui.Button("Fit length to the keys")) { asset.FitLength(); Changed(); }
        ImGui.Spacing();
        ImGui.TextDisabled($"{asset.Bindings.Count} bindings, {asset.Bindings.Sum(b => b.Tracks.Count) + asset.Tracks.Count} tracks");
        ImGui.TextWrapped("Drag objects from Hierarchy onto the track list to add bindings. Right-click a track row to add keys, sections and events.");
    }

    private void drawBindingDetails()
    {
        var asset = Asset!;
        if (SelectedBinding < 0 || SelectedBinding >= asset.Bindings.Count) { Select(SelectionKind.None); return; }
        var b = asset.Bindings[SelectedBinding];
        ImGui.SeparatorText("Binding");
        var name = b.Name;
        if (ImGui.InputText("Name", ref name, 64, ImGuiInputTextFlags.EnterReturnsTrue)) RenameBinding(SelectedBinding, name);
        var kind = (int)b.Kind;
        if (ImGui.Combo("Kind", ref kind, "Scene\0Runtime\0Spawn\0")) { b.Kind = (CutsceneBindingKind)kind; Changed(structure: true); }
        if (b.Kind == CutsceneBindingKind.Spawn)   // v3.4
        {
            assetPathField("Prefab", ref b.Prefab, AssetKind.Prefab);
            ImGui.TextWrapped("Created from the prefab while the cutscene plays (and while previewing), removed when it stops.");
        }
        if (b.Kind == CutsceneBindingKind.Scene)
        {
            var e = EntityOf(SelectedBinding);
            ImGui.Text(e.IsNull ? "Object : (not found)" : $"Object : {EditorApp.NameOf(_engine.World, e)}");
            ImGui.Button("Drop an object here", new Vector2(-1, 0));
            if (ImGui.BeginDragDropTarget()) { acceptEntityOnBinding(SelectedBinding); ImGui.EndDragDropTarget(); }
            var selected = SelectedEntity?.Invoke() ?? Entity.Null;
            ImGui.BeginDisabled(selected.IsNull);
            if (ImGui.Button("Use the selected object")) SetBindingObject(SelectedBinding, selected);
            ImGui.EndDisabled();
            var objectName = b.ObjectName;
            if (ImGui.InputText("Object name", ref objectName, 128)) { b.ObjectName = objectName; Changed(structure: true); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Used when the object's Id is not found (World.Find : name or path)");
        }
        else ImGui.TextWrapped("Set by CutscenePlayer.Bind(name, object) or the Cutscene Player's Bindings in the Inspector.");
        ImGui.Spacing();
        if (ImGui.Button("Remove Binding")) RemoveBinding(SelectedBinding);
    }

    private void drawTrackDetails()
    {
        var t = SelectedTrackObject;
        if (t == null) { Select(SelectionKind.None); return; }
        ImGui.SeparatorText($"{t.Kind} track");
        var name = t.Name;
        if (ImGui.InputText("Name", ref name, 64)) { t.Name = name; Changed(); }
        var muted = t.Muted;
        if (ImGui.Checkbox("Muted", ref muted)) { t.Muted = muted; Changed(); }
        if (t is CutscenePropertyTrack pt)
        {
            ImGui.Text($"{pt.Component}.{pt.Field} ({pt.ValueType})");
            if (ComponentRegistry.Find(pt.Component)?.Type.GetField(pt.Field) == null) ImGui.TextColored(new Vector4(1, 0.6f, 0.3f, 1), "The field was not found");
        }
        var keys = KeyFramesOf(t);
        if (keys.Count > 0) ImGui.TextDisabled($"{keys.Count} keys ({keys.Min} - {keys.Max})");
        if (SectionsOf(t) is { } sections) ImGui.TextDisabled($"{sections.Count} sections");
        if (t is CutsceneEventTrack et) ImGui.TextDisabled($"{et.Keys.Count} events");
        ImGui.Spacing();
        if ((t is CutsceneTransformTrack or CutscenePropertyTrack && SelectedBinding >= 0 || t is CutsceneFadeTrack) && ImGui.Button("Set key at the current time (S)")) KeyCurrent(SelectedBinding, SelectedTrack);
        if (t is CutsceneEventTrack && ImGui.Button("Add event at the current time")) AddEvent(SelectedBinding, SelectedTrack, (int)MathF.Round(Frame));
        if (SectionsOf(t) != null && ImGui.Button("Add section at the current time")) AddSection(SelectedBinding, SelectedTrack, (int)MathF.Round(Frame));
        if (ImGui.Button("Remove Track")) RemoveTrack(SelectedBinding, SelectedTrack);
    }

    private void drawKeyDetails()
    {
        var t = SelectedTrackObject;
        if (t == null) { Select(SelectionKind.None); return; }
        var frame = SelectedFrame;
        ImGui.SeparatorText($"Key at frame {frame}");
        var newFrame = frame;
        if (ImGui.DragInt("Frame", ref newFrame, 0.2f) && newFrame != frame) MoveKeys(SelectedBinding, SelectedTrack, frame, newFrame);
        var curves = CurvesOf(t);
        var first = curves.Select(c => indexOf(c, frame)).Select((i, c) => (i, c)).FirstOrDefault(p => p.i >= 0);
        var interpolation = first.i >= 0 ? (int)curves[first.c][first.i].Interpolation : 3;
        if (ImGui.Combo("Interpolation", ref interpolation, "Constant\0Linear\0Cubic\0Auto\0")) SetInterpolation(SelectedBinding, SelectedTrack, frame, (CutsceneInterpolation)interpolation);
        if (t is CutsceneTransformTrack tt)
        {
            keyVector("Position", tt.Position, frame);
            keyVector("Rotation", tt.Rotation, frame);
            keyVector("Scale", tt.Scale, frame);
        }
        else if (t is CutscenePropertyTrack pt) keyVector(pt.Field, pt.Channels, frame);
        else if (t is CutsceneFadeTrack ft) keyVector("Color (RGBA)", ft.Color, frame);   // v3.4
        ImGui.Spacing();
        if (ImGui.Button("Go to this key")) { Frame = frame; Playing = false; }
        ImGui.SameLine();
        if (ImGui.Button("Delete key")) DeleteKeys(SelectedBinding, SelectedTrack, frame);
    }

    // 曲線のそのフレームのキーの値 (キーの無い曲線は灰色。触るとキーを足す)
    private void keyVector(string label, CutsceneCurve[] curves, int frame)
    {
        ImGui.TextDisabled(label);
        if (curves.All(c => c.IsEmpty))
        {
            ImGui.TextDisabled("  (not animated. Use Key (S) to add keys from the object)");
            return;
        }
        for (int c = 0; c < curves.Length; c++)
        {
            var i = indexOf(curves[c], frame);
            var value = i >= 0 ? curves[c][i].Value : curves[c].Evaluate(frame);
            ImGui.PushID($"{label}{c}");
            if (i < 0) ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.55f, 0.55f, 0.55f, 1));
            ImGui.SetNextItemWidth(-1);
            if (ImGui.DragFloat($"##v", ref value, label == "Rotation" ? 0.5f : 0.01f, 0, 0, $"{"XYZW"[c]} %.3f"))
            {
                if (i >= 0) { var k = curves[c][i]; k.Value = value; curves[c].SetKey(i, k); }
                else curves[c].AddKey(frame, value);
                Changed();
            }
            if (i < 0) ImGui.PopStyleColor();
            ImGui.PopID();
        }
    }

    private void drawSectionDetails()
    {
        var t = SelectedTrackObject;
        var sections = SectionsOf(t);
        if (t == null || sections == null || SelectedIndex < 0 || SelectedIndex >= sections.Count) { Select(SelectionKind.None); return; }
        var s = sections[SelectedIndex];
        ImGui.SeparatorText($"{t.Kind} section");
        int start = s.Start, end = s.End;
        if (ImGui.DragInt("Start", ref start, 0.2f)) SetSection(SelectedBinding, SelectedTrack, SelectedIndex, start, Math.Max(start + 1, end));
        if (ImGui.DragInt("End", ref end, 0.2f)) SetSection(SelectedBinding, SelectedTrack, SelectedIndex, start, Math.Max(start + 1, end));
        ImGui.TextDisabled($"{(end - start) / Math.Max(1, Asset!.FrameRate):F2} s");
        switch (s)
        {
        case CutsceneAnimationSection a:
            assetPathField("Clip", ref a.Clip, AssetKind.FbxAnimation);
            if (ImGui.DragFloat("Clip start (s)", ref a.ClipStart, 0.01f)) Changed();
            if (ImGui.DragFloat("Speed", ref a.Speed, 0.01f, 0, 10)) Changed();
            if (ImGui.Checkbox("Loop", ref a.Loop)) Changed();
            break;
        case CutsceneAudioSection a:
            assetPathField("Sound", ref a.Sound, AssetKind.Sound);
            if (ImGui.SliderFloat("Volume", ref a.Volume, 0, 2)) Changed();
            // v4.2 : 役の位置で 3D
            if (ImGui.Checkbox("Spatial (3D at the binding)", ref a.Spatial)) Changed();
            if (a.Spatial)
            {
                if (ImGui.DragFloat("Min distance", ref a.MinDistance, 0.1f, 0, 10000)) { a.MaxDistance = MathF.Max(a.MaxDistance, a.MinDistance); Changed(); }
                if (ImGui.DragFloat("Max distance", ref a.MaxDistance, 0.1f, 0, 10000)) { a.MinDistance = MathF.Min(a.MinDistance, a.MaxDistance); Changed(); }
                ImGui.TextDisabled("Plays at the binding's position (2D on a global track and in the editor preview). No doppler.");
            }
            drawAudioSectionDetails(a);   // v4.6
            break;
        // v3.4
        case CutsceneSubSection sub:
            assetPathField("Cutscene", ref sub.Cutscene, AssetKind.Cutscene);
            if (ImGui.DragFloat("Start time (s)", ref sub.StartTime, 0.01f)) Changed();
            if (ImGui.DragFloat("Speed", ref sub.Speed, 0.01f, 0, 10)) Changed();
            if (!string.IsNullOrEmpty(sub.Cutscene) && ImGui.Button("Open this shot")) { var shot = sub.Cutscene; Flush(); Open(shot); return; }
            ImGui.TextWrapped("The shot's bindings are found by name (this Cutscene Player's bindings) or in the scene. Its camera cuts win over this cutscene's.");
            break;
        case CutsceneVfxSection v:   // v5.7 VX7
            if (ImGui.DragFloat("Start time (s)", ref v.StartTime, 0.01f, 0, 3600)) Changed();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The effect's time at the start of the section");
            if (ImGui.DragFloat("Speed", ref v.Speed, 0.01f, 0, 10)) Changed();
            if (ImGui.DragInt("Seed", ref v.Seed, 0.2f)) Changed();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Random seed (0 = the VisualEffect's Seed, or the section's start frame)");
            ImGui.TextWrapped("Shows the binding's VisualEffect during the section. Jumping / scrubbing seeks the effect (re-simulated in 1/30 s steps), so the look is the same from any frame. Turn off Play On Start on the VisualEffect.");
            break;
        case CutsceneSpriteSection sp:
            assetPathField("Animation", ref sp.Animation, AssetKind.SpriteAnimation);
            if (ImGui.DragFloat("Start time (s)", ref sp.StartTime, 0.01f)) Changed();
            if (ImGui.DragFloat("Speed", ref sp.Speed, 0.01f, 0, 10)) Changed();
            break;
        case CutsceneSubtitleSection su:
        {
            var text = su.Text;
            if (ImGui.InputTextMultiline("Text", ref text, 1024, new Vector2(-1, 80))) { su.Text = text; Changed(); }
            break;
        }
        case CutsceneCameraSection c:
        {
            var names = Asset.Bindings.Select(b => b.Name).ToList();
            var current = Math.Max(0, names.IndexOf(c.Camera));
            if (names.Count == 0) ImGui.TextDisabled("Add a binding for a camera first");
            else if (ImGui.Combo("Camera", ref current, string.Join('\0', names) + '\0')) { c.Camera = names[current]; Changed(); }
            break;
        }
        }
        ImGui.Spacing();
        if (ImGui.Button("Delete section")) RemoveSection(SelectedBinding, SelectedTrack, SelectedIndex);
    }

    // アセットのパスの欄 (Project からドラッグで入れる)
    private void assetPathField(string label, ref string path, AssetKind kind)
    {
        var text = path;
        if (ImGui.InputText(label, ref text, 260)) { path = text; Changed(structure: true); }
        if (ImGui.BeginDragDropTarget())
        {
            if (ProjectPanel.AcceptDrop(kind) is { } dropped) { path = dropped.Path; Changed(structure: true); }
            ImGui.EndDragDropTarget();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Drag a {kind} asset from Project");
    }

    private void drawEventDetails()
    {
        if (SelectedTrackObject is not CutsceneEventTrack et || SelectedIndex < 0 || SelectedIndex >= et.Keys.Count) { Select(SelectionKind.None); return; }
        var k = et.Keys[SelectedIndex];
        ImGui.SeparatorText("Event");
        var frame = k.Frame;
        if (ImGui.DragInt("Frame", ref frame, 0.2f) && frame != k.Frame) SelectedIndex = MoveEvent(SelectedBinding, SelectedTrack, SelectedIndex, frame);
        var name = k.Name;
        if (ImGui.InputText("Name", ref name, 64)) { k.Name = name; Changed(); }
        var argument = k.Argument;
        if (ImGui.InputText("Argument", ref argument, 256)) { k.Argument = argument; Changed(); }
        ImGui.TextWrapped(SelectedBinding < 0 ? "Sent to the Cutscene Player's object (Behaviour<T>.OnCutsceneEvent)." : "Sent to the bound object (Behaviour<T>.OnCutsceneEvent).");
        if (ImGui.Button("Delete event")) RemoveEvent(SelectedBinding, SelectedTrack, SelectedIndex);
    }
}
