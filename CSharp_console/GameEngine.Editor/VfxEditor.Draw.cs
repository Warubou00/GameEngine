using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v5.2 VX2 : VFX Editor の窓の描き方
//   上   : 保存 / 元に戻す / やり直す、パラメーターの一覧 (名前 / 型 / 既定値。変えるとプレビューにすぐ出る)
//   左   : エミッターの列 (入 / 切、名前、右クリックで 名前を変える / 複製 / 消す、ドラッグで順を替える、「+ Emitter」で見本の形から足す)
//          選んだエミッターのモジュールのスタック (Spawn / Initialize / Update / Render。チェックで切る、問題のある物は赤、「+ Module」で足す)
//   右   : 選んだモジュールの値 (数 / 範囲 / パラメーター (▼) / 曲線 / グラデーション)
//   下   : プレビュー (VfxEditor.Preview.cs)
// ==========================================================================
public sealed partial class VfxEditor
{
    private const float LeftWidth = 270f;
    private string _renameBuffer = "";
    private int _renaming = -1;
    private int _curveKey = -1, _gradientKey = -1;
    private float _previewHeight = 300f;

    public void Draw()
    {
        HasFocus = false;
        if (!IsOpen) return;
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowSize(new Vector2(Math.Min(1200, viewport.WorkSize.X * 0.8f), Math.Min(860, viewport.WorkSize.Y * 0.85f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowBgAlpha(1.0f);
        var open = true;
        var title = Path != null ? $"VFX Editor - {System.IO.Path.GetFileName(Path)}{(Dirty ? " *" : "")}###VfxEditor" : "VFX Editor###VfxEditor";
        var visible = ImGui.Begin(title, ref open, ImGuiWindowFlags.MenuBar);
        if (!open) { ImGui.End(); Close(); return; }
        if (!visible) { ImGui.End(); trackChanges(); autoSave(); return; }
        HasFocus = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        if (Asset == null)
        {
            ImGui.TextWrapped(Error ?? "Double-click a .vfx.json in Project.");
            ImGui.End();
            return;
        }
        if (HasFocus) handleKeys();
        drawMenuBar();
        if (_app.IsPlaying) ImGui.TextColored(new Vector4(1.0f, 0.75f, 0.3f, 1.0f), "Playing : changes are not saved (the file values come back on Stop).");
        drawParameters();
        drawCulling();   // v5.8 VX8

        var avail = ImGui.GetContentRegionAvail();
        _previewHeight = Math.Clamp(_previewHeight, 120f, Math.Max(120f, avail.Y - 160f));
        var topHeight = Math.Max(80f, avail.Y - _previewHeight - 6f);
        if (ImGui.BeginChild("##left", new Vector2(LeftWidth, topHeight), ImGuiChildFlags.Borders)) drawEmitters();
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##right", new Vector2(0, topHeight), ImGuiChildFlags.Borders)) drawModule();
        ImGui.EndChild();
        // 区切り (ドラッグでプレビューの高さを変える)
        ImGui.InvisibleButton("##split", new Vector2(-1, 6));
        if (ImGui.IsItemActive()) _previewHeight -= ImGui.GetIO().MouseDelta.Y;
        if (ImGui.IsItemHovered() || ImGui.IsItemActive()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNS);
        drawPreview(new Vector2(ImGui.GetContentRegionAvail().X, Math.Max(80f, ImGui.GetContentRegionAvail().Y)));
        ImGui.End();

        trackChanges();
        autoSave();
    }

    private void handleKeys()
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput || !io.KeyCtrl) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Z)) { if (io.KeyShift) Redo(); else Undo(); }
        if (ImGui.IsKeyPressed(ImGuiKey.Y)) Redo();
        if (ImGui.IsKeyPressed(ImGuiKey.S)) { trackChanges(); SaveNow(); }
    }

    private void drawMenuBar()
    {
        if (!ImGui.BeginMenuBar()) return;
        if (ImGui.MenuItem("Save", "Ctrl+S", false, Dirty && !_app.IsPlaying)) { trackChanges(); SaveNow(); }
        if (ImGui.MenuItem("Undo", "Ctrl+Z", false, CanUndo || (Asset != null && Asset.ChangeCount != _committedChange))) Undo();
        if (ImGui.MenuItem("Redo", "Ctrl+Y", false, CanRedo)) Redo();
        ImGui.Separator();
        ImGui.TextDisabled(Path ?? "");
        ImGui.TextDisabled(Dirty ? "(auto-save soon)" : "(saved)");
        ImGui.EndMenuBar();
    }

    // ---------- パラメーター ----------

    private void drawParameters()
    {
        var asset = Asset!;
        if (!ImGui.CollapsingHeader($"Parameters ({asset.Parameters.Count})###vfxParams", ImGuiTreeNodeFlags.DefaultOpen)) return;
        var remove = -1;
        for (int i = 0; i < asset.Parameters.Count; i++)
        {
            var p = asset.Parameters[i];
            ImGui.PushID($"param{i}");
            var name = p.Name;
            ImGui.SetNextItemWidth(140);
            if (ImGui.InputText("##name", ref name, 64)) { p.Name = name; Touch(); }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(90);
            var type = (int)p.Type;
            if (ImGui.Combo("##type", ref type, "Float\0Vector3\0Color\0Bool\0")) { p.Type = (VfxParameterType)type; Touch(); }
            ImGui.SameLine();
            var value = p.Value;
            ImGui.SetNextItemWidth(260);
            var changed = p.Type switch
            {
                VfxParameterType.Float   => ImGui.DragFloat("##value", ref value.X, 0.05f),
                VfxParameterType.Vector3 => dragVector3(ref value),
                VfxParameterType.Color   => GradientEditorWidget.ColorWithIntensity("##value", ref value),
                _                        => checkbox(ref value),
            };
            if (changed) { p.Value = value; Touch(); }
            ImGui.SameLine();
            if (ImGui.SmallButton("x")) remove = i;
            ImGui.PopID();
        }
        if (remove >= 0) RemoveParameter(remove);
        if (ImGui.SmallButton("+ Parameter")) ImGui.OpenPopup("##addParam");
        if (ImGui.BeginPopup("##addParam"))
        {
            foreach (var t in Enum.GetValues<VfxParameterType>()) if (ImGui.MenuItem(t.ToString())) AddParameter(t);
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("Bind a value to a parameter with its ▼. Games change them with VisualEffect.SetFloat / SetColor ...");

        static bool dragVector3(ref Vector4 v)
        {
            var xyz = new Vector3(v.X, v.Y, v.Z);
            if (!ImGui.DragFloat3("##value", ref xyz, 0.05f)) return false;
            v = new Vector4(xyz, v.W);
            return true;
        }
        static bool checkbox(ref Vector4 v)
        {
            var b = v.X != 0.0f;
            if (!ImGui.Checkbox("##value", ref b)) return false;
            v.X = b ? 1.0f : 0.0f;
            return true;
        }
    }

    // ---------- v5.8 VX8 : 範囲 / カリング / LOD (エフェクトごと) ----------

    private void drawCulling()
    {
        var asset = Asset!;
        var c = asset.Culling;
        var label = c == null ? "Culling / LOD (default)" : $"Culling / LOD ({c.Bounds}, {c.WhenCulled}, {c.Levels.Count} levels)";
        if (!ImGui.CollapsingHeader($"{label}###vfxCulling")) return;
        if (c == null)
        {
            ImGui.TextDisabled("Default : Auto bounds (measured on the GPU), Pause when off screen, no LOD levels.");
            if (ImGui.SmallButton("Customize")) { asset.Culling = new VfxCulling(); Touch(); }
            return;
        }
        var changed = false;
        ImGui.PushID("culling");
        ImGui.SetNextItemWidth(160);
        changed |= enumCombo("Bounds", ref c.Bounds);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Auto : the GPU measures where the particles are (2-3 frames late, plus the spawn area while playing).\nFixed : this box around the effect (cheaper, no measuring).");
        if (c.Bounds == VfxBoundsMode.Fixed)
        {
            ImGui.SetNextItemWidth(260);
            changed |= ImGui.DragFloat3("Center", ref c.Center, 0.05f);
            ImGui.SetNextItemWidth(260);
            changed |= ImGui.DragFloat3("Size", ref c.Size, 0.05f, 0.0f, 10000.0f);
        }
        if (ImGui.SmallButton("Set Fixed from scene"))
        {
            if (measuredBounds(asset) is { } box)
            {
                c.Bounds = VfxBoundsMode.Fixed;
                c.Center = box.Center;
                c.Size = box.Size;
                changed = true;
            }
            else _cullingMessage = "No playing instance of this effect with measured bounds in the scene.";
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Use the bounds measured from an instance of this effect in the scene (Auto, playing).");
        if (_cullingMessage != null) { ImGui.SameLine(); ImGui.TextDisabled(_cullingMessage); }
        ImGui.SetNextItemWidth(160);
        changed |= enumCombo("When Culled", ref c.WhenCulled);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pause : stop time and particles, not drawn (resumes as it was)\nKeep Simulating : only not drawn\nKill : remove the particles and stop spawning");
        ImGui.SetNextItemWidth(160);
        changed |= ImGui.DragFloat("Cull Distance (0 = none)", ref c.CullDistance, 0.5f, 0.0f, 100000.0f);
        ImGui.SetNextItemWidth(160);
        changed |= ImGui.DragFloat("Priority", ref c.Priority, 0.05f, 0.0f, 1000.0f);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Importance in the budget (Graphics.Vfx.MaxParticles / MaxEffects) = Priority x size / distance.\nThe least important effects stop first.");
        var remove = -1;
        for (int i = 0; i < c.Levels.Count; i++)
        {
            var level = c.Levels[i];
            ImGui.PushID(i);
            ImGui.Text($"LOD {i + 1}");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110);
            changed |= ImGui.DragFloat("Distance", ref level.Distance, 0.5f, 0.0f, 100000.0f);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110);
            changed |= ImGui.SliderFloat("Spawn Scale", ref level.SpawnScale, 0.0f, 1.0f);
            ImGui.SameLine();
            changed |= ImGui.Checkbox("Unlit", ref level.Unlit);
            ImGui.SameLine();
            if (ImGui.SmallButton("x")) remove = i;
            ImGui.PopID();
        }
        if (remove >= 0) { c.Levels.RemoveAt(remove); changed = true; }
        if (c.Levels.Count < VfxCulling.MaxLodLevels && ImGui.SmallButton("+ LOD Level"))
        {
            var last = c.Levels.Count > 0 ? c.Levels[^1].Distance : 0.0f;
            c.Levels.Add(new VfxLodLevel { Distance = last + 20.0f });
            changed = true;
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Use Default")) { asset.Culling = null; changed = true; }
        ImGui.PopID();
        if (changed) { asset.Culling?.Normalize(); _cullingMessage = null; Touch(); }
    }

    private string? _cullingMessage;

    // シーンで動いているこのエフェクトの測った範囲 (位置からのずれ。回転は見ない)
    private static (Vector3 Center, Vector3 Size)? measuredBounds(VisualEffectAsset asset)
    {
        var list = new List<VfxEffectInfo>();
        Vfx.GetEffects(list);
        foreach (var e in list)
        {
            if (e.PreviewView != 0 || !ReferenceEquals(e.Asset, asset) || !e.BoundsValid) continue;
            return ((e.BoundsMin + e.BoundsMax) * 0.5f - e.Position, e.BoundsMax - e.BoundsMin);
        }
        return null;
    }

    // ---------- エミッターとモジュールのスタック ----------

    private void drawEmitters()
    {
        var asset = Asset!;
        ImGui.TextDisabled($"Emitters ({asset.Emitters.Count})");
        ImGui.SameLine();
        if (ImGui.SmallButton("+ Emitter")) ImGui.OpenPopup("##addEmitter");
        if (ImGui.BeginPopup("##addEmitter"))
        {
            foreach (var t in Templates) if (ImGui.MenuItem(t)) AddEmitter(t);
            ImGui.EndPopup();
        }
        int moveFrom = -1, moveTo = -1, duplicate = -1, delete = -1;
        for (int i = 0; i < asset.Emitters.Count; i++)
        {
            var e = asset.Emitters[i];
            ImGui.PushID($"emitter{i}");
            var enabled = e.Enabled;
            if (ImGui.Checkbox("##on", ref enabled)) { e.Enabled = enabled; Touch(); }
            ImGui.SameLine();
            if (_renaming == i)
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##rename", ref _renameBuffer, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll))
                {
                    if (_renameBuffer.Trim().Length > 0) { e.Name = _renameBuffer.Trim(); Touch(); }
                    _renaming = -1;
                }
                if (!ImGui.IsItemActive() && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsItemHovered()) _renaming = -1;
            }
            else
            {
                var problem = HasProblem(e);
                if (problem) ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1.0f, 0.45f, 0.4f, 1.0f));
                if (ImGui.Selectable($"{e.Name}##sel", i == SelectedEmitter, ImGuiSelectableFlags.AllowDoubleClick))
                {
                    SelectedEmitter = i;
                    if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) { _renaming = i; _renameBuffer = e.Name; }
                }
                if (problem) ImGui.PopStyleColor();
                // ドラッグで順を替える
                if (ImGui.BeginDragDropSource())
                {
                    unsafe { var index = i; ImGui.SetDragDropPayload("VFX_EMITTER", (IntPtr)(&index), sizeof(int)); }
                    ImGui.Text(e.Name);
                    ImGui.EndDragDropSource();
                }
                if (ImGui.BeginDragDropTarget())
                {
                    unsafe
                    {
                        var payload = ImGui.AcceptDragDropPayload("VFX_EMITTER");
                        if (payload.NativePtr != null) { moveFrom = *(int*)payload.Data; moveTo = i; }
                    }
                    ImGui.EndDragDropTarget();
                }
                if (ImGui.BeginPopupContextItem("##ctx"))
                {
                    if (ImGui.MenuItem("Rename")) { _renaming = i; _renameBuffer = e.Name; }
                    if (ImGui.MenuItem("Duplicate")) duplicate = i;
                    if (ImGui.MenuItem("Move Up", "", false, i > 0)) { moveFrom = i; moveTo = i - 1; }
                    if (ImGui.MenuItem("Move Down", "", false, i < asset.Emitters.Count - 1)) { moveFrom = i; moveTo = i + 1; }
                    ImGui.Separator();
                    if (ImGui.MenuItem("Delete")) delete = i;
                    ImGui.EndPopup();
                }
            }
            ImGui.PopID();
        }
        if (moveFrom >= 0) MoveEmitter(moveFrom, moveTo);
        if (duplicate >= 0) DuplicateEmitter(duplicate);
        if (delete >= 0) RemoveEmitter(delete);

        // モジュールのスタック
        var emitter = Emitter;
        if (emitter == null) return;
        ImGui.Separator();
        ImGui.TextDisabled($"{emitter.Name} : modules");
        ImGui.SameLine();
        if (ImGui.SmallButton("+ Module")) { ImGui.OpenPopup("##addModule"); _moduleSearch = ""; }
        if (ImGui.BeginPopup("##addModule"))
        {
            ImGui.SetNextItemWidth(180);
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.InputTextWithHint("##search", "search", ref _moduleSearch, 32);
            var any = false;
            foreach (var m in Enum.GetValues<VfxModule>())
            {
                if (!IsOptional(m) || IsEnabled(emitter, m)) continue;
                var label = $"{StageOf(m)} / {NameOf(m)}";
                if (_moduleSearch.Length > 0 && !label.Contains(_moduleSearch, StringComparison.OrdinalIgnoreCase)) continue;
                any = true;
                if (ImGui.MenuItem(label)) { SetModuleEnabled(emitter, m, true); SelectedModule = m; }
            }
            if (!any) ImGui.TextDisabled("(all modules are in)");
            ImGui.EndPopup();
        }
        string? stage = null;
        foreach (var m in Enum.GetValues<VfxModule>())
        {
            var optional = IsOptional(m);
            var on = IsEnabled(emitter, m);
            if (optional && !on) continue;   // 切った物は「+ Module」から
            if (StageOf(m) != stage)
            {
                stage = StageOf(m);
                ImGui.Spacing();
                ImGui.TextColored(stageColor(stage), stage);
            }
            ImGui.PushID((int)m);
            ImGui.Indent(8);
            if (optional)
            {
                if (ImGui.Checkbox("##on", ref on)) SetModuleEnabled(emitter, m, on);
            }
            else ImGui.Dummy(new Vector2(ImGui.GetFrameHeight(), ImGui.GetFrameHeight()));
            ImGui.SameLine();
            var problem = ProblemOf(emitter, m);
            if (problem != null) ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1.0f, 0.45f, 0.4f, 1.0f));
            if (ImGui.Selectable(NameOf(m), SelectedModule == m)) { SelectedModule = m; _curveKey = _gradientKey = -1; }
            if (problem != null) { ImGui.PopStyleColor(); if (ImGui.IsItemHovered()) ImGui.SetTooltip(problem); }
            ImGui.Unindent(8);
            ImGui.PopID();
        }
    }

    private string _moduleSearch = "";

    private static Vector4 stageColor(string stage) => stage switch
    {
        "Spawn"      => new Vector4(0.45f, 0.8f, 1.0f, 1.0f),
        "Initialize" => new Vector4(0.55f, 1.0f, 0.55f, 1.0f),
        "Update"     => new Vector4(1.0f, 0.8f, 0.4f, 1.0f),
        "Events"     => new Vector4(1.0f, 0.5f, 0.45f, 1.0f),   // v5.7
        _            => new Vector4(1.0f, 0.55f, 0.85f, 1.0f),
    };

    // ---------- 選んだモジュールの値 ----------

    private void drawModule()
    {
        var asset = Asset!;
        var e = Emitter;
        if (e == null) { ImGui.TextDisabled("Add an emitter (+ Emitter)."); return; }
        var m = SelectedModule;
        if (IsOptional(m) && !IsEnabled(e, m)) { m = SelectedModule = VfxModule.SpawnRate; }
        ImGui.TextColored(stageColor(StageOf(m)), $"{StageOf(m)} / {NameOf(m)}");
        ImGui.SameLine();
        ImGui.TextDisabled($"({e.Name})");
        if (ProblemOf(e, m) is { } problem) ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.4f, 1.0f), problem);
        ImGui.Separator();
        var changed = false;
        var spawn = e.Spawn;
        var init = e.Initialize;
        var update = e.Update;
        var render = e.Render;
        switch (m)
        {
            case VfxModule.SpawnRate:
                changed |= VfxFields.Float("Rate (per second)", ref spawn.Rate, asset, 0.5f, 0.0f);
                changed |= VfxFields.Float("Per Distance (per meter)", ref spawn.PerDistance, asset, 0.5f, 0.0f);
                changed |= stringCombo("Enabled Param (Bool)", ref e.EnabledParam, asset.Parameters.Where(p => p.Type == VfxParameterType.Bool).Select(p => p.Name));
                changed |= ImGui.Checkbox("Spawn from Event", ref spawn.FromEvent);   // v5.7 VX7
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Spawn only from another emitter's Events (Rate / Per Distance / Bursts are not used).");
                // v5.8 VX8 : 品質の段 / LOD で切る
                ImGui.SetNextItemWidth(160);
                changed |= enumCombo("Min Quality", ref e.MinQuality);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Spawn only when Graphics.Vfx.Quality is this tier or higher\n(Build Game can also leave it out with VFX Strip Quality).");
                ImGui.SetNextItemWidth(160);
                changed |= ImGui.SliderInt("Disable at LOD (0 = never)", ref e.DisableAtLod, 0, VfxCulling.MaxLodLevels);
                break;
            case VfxModule.SpawnBursts:
            {
                var remove = -1;
                for (int i = 0; i < spawn.Bursts.Count; i++)
                {
                    var b = spawn.Bursts[i];
                    ImGui.PushID($"burst{i}");
                    ImGui.SeparatorText($"Burst {i + 1}");
                    changed |= drag("Time (s)", ref b.Time, 0.01f, 0.0f);
                    changed |= VfxFields.Float("Count", ref b.Count, asset, 0.5f, 0.0f);
                    var cycles = b.Cycles;
                    ImGui.SetNextItemWidth(220);
                    if (ImGui.DragInt("Cycles", ref cycles, 0.1f, 1, 1000)) { b.Cycles = Math.Max(1, cycles); changed = true; }
                    changed |= drag("Interval (s)", ref b.Interval, 0.01f, 0.01f);
                    if (ImGui.SmallButton("Remove")) remove = i;
                    ImGui.PopID();
                }
                if (remove >= 0) { spawn.Bursts.RemoveAt(remove); changed = true; }
                if (ImGui.Button("+ Burst")) { spawn.Bursts.Add(new VfxBurst { Time = spawn.Bursts.Count > 0 ? spawn.Bursts[^1].Time + 0.5f : 0.0f, Count = 20.0f }); changed = true; }
                break;
            }
            case VfxModule.SpawnTiming:
                changed |= drag("Duration (s, 0 = forever)", ref spawn.Duration, 0.05f, 0.0f);
                changed |= ImGui.Checkbox("Loop", ref spawn.Loop);
                changed |= drag("Delay (s)", ref spawn.Delay, 0.05f, 0.0f);
                break;
            case VfxModule.Shape:
                changed |= enumCombo("Shape", ref init.Shape);
                if (init.Shape is VfxShape.Sphere or VfxShape.Shell or VfxShape.Disc or VfxShape.Cone or VfxShape.Ring) changed |= drag("Radius", ref init.Radius, 0.01f, 0.0f);
                if (init.Shape == VfxShape.Cone) changed |= drag("Angle (deg)", ref init.Angle, 0.5f, 0.0f, 89.0f);
                if (init.Shape is VfxShape.Sphere or VfxShape.Ring) changed |= drag("Thickness (0 = surface)", ref init.Thickness, 0.01f, 0.0f, 1.0f);
                if (init.Shape == VfxShape.Box) { ImGui.SetNextItemWidth(220); changed |= ImGui.DragFloat3("Box Half Size", ref init.BoxSize, 0.01f, 0.0f, 1000.0f); }
                if (init.Shape == VfxShape.Line) changed |= drag("Length", ref init.Length, 0.01f, 0.0f);
                if (init.Shape == VfxShape.Beam)
                {
                    // v5.3 VX3 : ビーム (Rate / Bursts = 1 秒 / 一度に出す本の数。1 本 = 分割の数 + 1 個)
                    changed |= VfxFields.Vector3("Beam End", ref init.BeamEnd, asset);
                    changed |= enumCombo("Beam Space", ref init.BeamSpace);
                    var segments = init.BeamSegments;
                    ImGui.SetNextItemWidth(220);
                    if (ImGui.DragInt("Segments", ref segments, 0.1f, 1, 255)) { init.BeamSegments = Math.Clamp(segments, 1, 255); changed = true; }
                    changed |= drag("Jitter (m)", ref init.BeamJitter, 0.005f, 0.0f);
                    ImGui.TextDisabled("Rate / Bursts count beams. Use Render > Ribbon to connect the points.");
                }
                break;
            case VfxModule.Velocity:
                changed |= enumCombo("Mode", ref init.VelocityMode);
                if (init.VelocityMode == VfxVelocityMode.Direction && init.Shape != VfxShape.Cone)
                {
                    ImGui.SetNextItemWidth(220);
                    changed |= ImGui.DragFloat3("Direction", ref init.Direction, 0.01f);
                    changed |= drag("Spread (deg)", ref init.Spread, 0.5f, 0.0f, 180.0f);
                }
                changed |= VfxFields.Float("Speed (m/s)", ref init.Speed, asset, 0.02f);
                changed |= drag("Inherit Velocity", ref init.InheritVelocity, 0.01f, 0.0f, 2.0f);
                break;
            case VfxModule.Lifetime:
                changed |= VfxFields.Float("Lifetime (s)", ref init.Lifetime, asset, 0.02f, 0.001f);
                break;
            case VfxModule.Size:
                changed |= VfxFields.Float("Size (half width, m)", ref init.Size, asset, 0.005f, 0.0f);
                changed |= drag("Aspect Ratio (height / width)", ref init.AspectRatio, 0.01f, 0.001f);
                break;
            case VfxModule.Color:
            {
                changed |= VfxFields.Color("Color", ref init.Color, asset);
                var two = init.Color2 != null;
                if (ImGui.Checkbox("Random between two colors", ref two)) { init.Color2 = two ? init.Color : null; changed = true; }
                if (init.Color2 is { } c2)
                {
                    var color2 = c2;
                    if (VfxFields.Color("Color 2", ref color2, asset)) { init.Color2 = color2; changed = true; }
                }
                break;
            }
            case VfxModule.Rotation:
                changed |= VfxFields.Float("Rotation (deg)", ref init.Rotation, asset, 1.0f);
                changed |= VfxFields.Float("Angular Velocity (deg/s)", ref init.AngularVelocity, asset, 1.0f);
                break;
            case VfxModule.Forces:
                changed |= VfxFields.Vector3("Gravity (m/s^2)", ref update.Gravity, asset);
                changed |= drag("Drag", ref update.Drag, 0.01f, 0.0f);
                break;
            case VfxModule.Turbulence:
                changed |= drag("Turbulence (m/s^2)", ref update.Turbulence, 0.05f, 0.0f);
                break;
            case VfxModule.Noise:
                changed |= drag("Strength (m/s^2)", ref update.NoiseStrength, 0.05f);
                changed |= drag("Frequency (1/m)", ref update.NoiseFrequency, 0.02f, 0.0f);
                changed |= drag("Scroll (up, m/s)", ref update.NoiseScroll, 0.02f);
                break;
            case VfxModule.SizeOverLife:
                ImGui.TextDisabled("Size × this curve over the lifetime (0 = born, 1 = dies)");
                changed |= CurveEditorWidget.Edit("sizeOverLife", update.SizeOverLife!, new Vector2(Math.Max(240, ImGui.GetContentRegionAvail().X - 8), 200), ref _curveKey);
                break;
            case VfxModule.ColorOverLife:
                ImGui.TextDisabled("Color × this gradient over the lifetime (0 = born, 1 = dies)");
                changed |= GradientEditorWidget.Edit("colorOverLife", update.ColorOverLife!, Math.Max(240, ImGui.GetContentRegionAvail().X - 8), ref _gradientKey);
                break;
            case VfxModule.Collision:
                changed |= enumCombo("Mode", ref update.Collision);
                if (update.Collision == VfxCollisionMode.Bounce) changed |= drag("Restitution", ref update.Restitution, 0.01f, 0.0f, 1.0f);
                {
                    // v5.6 VX6 : 相手 / 摩擦 / 粒の半径 (変えた時に Collide を作る。無ければ深度だけ・摩擦 0.1)
                    var collide = update.Collide ?? new VfxCollide();
                    var collideChanged = false;
                    void flag(string label, VfxCollideWith bit, string tip)
                    {
                        var on = (collide.With & bit) != 0;
                        if (ImGui.Checkbox(label, ref on)) { collide.With = on ? collide.With | bit : collide.With & ~bit; collideChanged = true; }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
                    }
                    ImGui.TextUnformatted("Collide With");
                    ImGui.SameLine(); flag("Depth", VfxCollideWith.Depth, "The depth buffer (Graphics.Vfx.Collision). Only what the camera sees.");
                    ImGui.SameLine(); flag("Colliders", VfxCollideWith.Colliders, "Scene Colliders (sphere / box / capsule; not triggers / meshes). Up to 256 near the emitters.");
                    ImGui.SameLine(); flag("SDF", VfxCollideWith.Sdf, "VFX Collision Volume (SDF of a model).");
                    collideChanged |= drag("Friction", ref collide.Friction, 0.01f, 0.0f, 1.0f);
                    if ((collide.With & (VfxCollideWith.Colliders | VfxCollideWith.Sdf)) != 0) collideChanged |= drag("Particle Radius (m)", ref collide.Radius, 0.002f, 0.0f, 10.0f);
                    if (collideChanged) { update.Collide = collide; changed = true; }
                }
                ImGui.TextDisabled("Preview : the floor only.");
                break;
            case VfxModule.External:   // v5.6 VX6
            {
                var forces = update.Forces!;
                changed |= drag("Force Fields ×", ref forces.ForceFields, 0.02f, -100.0f, 100.0f);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Scale of the VFX Force Field components (wind / attract / vortex). 0 = ignore. Without this module : × 1.");
                changed |= stringCombo("Vector Field", ref forces.VectorField, VfxVectorFields.Kinds.Select(k => VfxVectorFields.Prefix + k));
                if (forces.VectorField.Length > 0)
                {
                    changed |= drag("Field Strength (m/s^2)", ref forces.VectorFieldStrength, 0.05f, -1000.0f, 1000.0f);
                    changed |= drag("Field Size (m)", ref forces.VectorFieldScale, 0.05f, 0.01f, 10000.0f);
                }
                changed |= drag("Conform to SDF", ref forces.ConformToSdf, 0.1f, 0.0f, 10000.0f);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pull particles onto the surface of the nearest VFX Collision Volume (spring strength, 1/s^2). 0 = off.");
                ImGui.TextDisabled("Preview : not applied (scene only).");
                break;
            }
            case VfxModule.Events:   // v5.7 VX7
            {
                var events = e.Events!;
                var remove = -1;
                var children = asset.Emitters.Where(x => x != e && x.Render.Type != VfxRenderType.Ribbon).Select(x => x.Name);
                var sounds = _database.Entries.Where(x => x.Kind == AssetKind.SoundEvent).Select(x => x.Path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < events.Count; i++)
                {
                    var t = events[i];
                    ImGui.PushID($"event{i}");
                    ImGui.SeparatorText($"Event {i + 1}");
                    changed |= enumCombo("On", ref t.On);
                    changed |= stringCombo("Spawn Emitter", ref t.Emitter, children, allowEmpty: "(none)");
                    if (t.HasChild)
                    {
                        var count = t.Count;
                        ImGui.SetNextItemWidth(220);
                        if (ImGui.DragInt("Count", ref count, 0.2f, 1, VfxEventTrigger.MaxCount)) { t.Count = Math.Clamp(count, 1, VfxEventTrigger.MaxCount); changed = true; }
                        changed |= drag("Inherit Velocity", ref t.InheritVelocity, 0.01f, -10.0f, 10.0f);
                    }
                    changed |= stringCombo("Sound", ref t.Sound, sounds, allowEmpty: "(none)");
                    changed |= ImGui.Checkbox("Notify (OnVfxEvent)", ref t.Notify);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Call OnVfxEvent on the Behaviours of the object with this VisualEffect (2-3 frames later, up to 1024 per frame).");
                    if (ImGui.SmallButton("Remove")) remove = i;
                    ImGui.PopID();
                }
                if (remove >= 0) { events.RemoveAt(remove); changed = true; if (events.Count == 0) { e.Events = null; SelectedModule = VfxModule.SpawnRate; } }
                if (ImGui.Button("+ Event")) { (e.Events ??= new List<VfxEventTrigger>()).Add(new VfxEventTrigger()); changed = true; }
                ImGui.TextDisabled("Children are spawned on the GPU in the same frame. Sounds play in the game only.");
                break;
            }
            case VfxModule.Sprite:
                // v5.3 VX3 : 描き方 (Sprite / Ribbon / Mesh)
                changed |= enumCombo("Type", ref render.Type);
                if (render.Type == VfxRenderType.Mesh)
                {
                    var meshes = new[] { "builtin:Cube", "builtin:Sphere", "builtin:Cylinder", "builtin:Capsule", "builtin:Plane" }
                        .Concat(_database.Entries.Where(x => x.Kind is AssetKind.Model or AssetKind.FbxModel).Select(x => x.Path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                    changed |= stringCombo("Mesh", ref render.Mesh, meshes);
                    var sub = render.SubMesh;
                    ImGui.SetNextItemWidth(220);
                    if (ImGui.DragInt("Sub Mesh", ref sub, 0.1f, 0, 255)) { render.SubMesh = Math.Max(0, sub); changed = true; }
                }
                changed |= stringCombo("Texture", ref render.Texture,
                    _database.Entries.Where(x => x.Kind == AssetKind.Texture).Select(x => x.Path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
                    allowEmpty: render.Type == VfxRenderType.Mesh ? "(none)" : "(shape)");
                if (render.Texture.Length == 0 && render.Type != VfxRenderType.Mesh) changed |= enumCombo("Shape", ref render.Shape);
                changed |= enumCombo("Blend", ref render.Blend);
                switch (render.Type)
                {
                    case VfxRenderType.Ribbon:
                        changed |= enumCombo("Facing", ref render.RibbonFacing);
                        changed |= enumCombo("UV", ref render.RibbonUV);
                        if (render.RibbonUV == VfxRibbonUV.Repeat)
                        {
                            var tile = render.RibbonTilePoints;
                            ImGui.SetNextItemWidth(220);
                            if (ImGui.DragInt("Points per Tile", ref tile, 0.1f, 1, 511)) { render.RibbonTilePoints = Math.Clamp(tile, 1, 511); changed = true; }
                        }
                        var points = render.RibbonMaxPoints;
                        ImGui.SetNextItemWidth(220);
                        if (ImGui.DragInt("Max Points (0 = auto)", ref points, 1.0f, 0, 4096)) { render.RibbonMaxPoints = points <= 0 ? 0 : Math.Clamp(points, 16, 4096); changed = true; }
                        ImGui.TextDisabled("Width = Size. Points are connected in spawn order.");
                        break;
                    case VfxRenderType.Mesh:
                        changed |= enumCombo("Orientation", ref render.MeshOrientation);
                        changed |= ImGui.Checkbox("Unlit", ref render.Unlit);
                        ImGui.TextDisabled("Scale = mesh x Size. Opaque meshes write the depth.");
                        break;
                    default:
                        changed |= enumCombo("Facing", ref render.Facing);
                        if (render.Facing == VfxFacing.Velocity) changed |= drag("Stretch (s)", ref render.StretchScale, 0.002f, 0.0f);
                        break;
                }
                if (render.Type != VfxRenderType.Mesh) changed |= drag("Soft Distance (m)", ref render.SoftDistance, 0.01f, 0.0f, 1.5f);
                // v5.4 VX4 : 明るさ / 歪み / 光 / 自分のシェーダー
                if (render.Blend == VfxBlend.Distortion)
                {
                    changed |= drag("Distortion Strength", ref render.DistortionStrength, 0.01f, 0.0f, 16.0f);
                    ImGui.TextDisabled("Shifts the screen behind (shape x alpha). Use a normal map texture or a Ring shape.");
                }
                else
                {
                    changed |= drag("Intensity (HDR)", ref render.Intensity, 0.02f, 0.0f, 1000.0f);
                    var custom = render.Type != VfxRenderType.Mesh && render.Shader.Length > 0;
                    if (!custom)
                    {
                        changed |= enumCombo("Lighting", ref render.Lighting);
                        if (render.Lighting == VfxLighting.Lit)
                        {
                            changed |= stringCombo("Normal Map", ref render.NormalMap,
                                _database.Entries.Where(x => x.Kind == AssetKind.Texture).Select(x => x.Path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase), allowEmpty: "(rounded)");
                            changed |= drag("Light Wrap (back light)", ref render.LightWrap, 0.01f, 0.0f, 1.0f);
                        }
                    }
                    if (render.Type != VfxRenderType.Mesh)
                    {
                        changed |= stringCombo("Shader", ref render.Shader,
                            _database.Entries.Where(x => x.Kind is AssetKind.ShaderGraph or AssetKind.Shader).Select(x => x.Path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase), allowEmpty: "(standard)");
                        if (render.Shader.Length > 0) ImGui.TextDisabled("The shader's Surface draws the particle (Particle node: color, age, random ...).");
                    }
                }
                break;
            case VfxModule.Custom:   // v5.5 VX5 : 自分のモジュール
            {
                var custom = e.Custom ??= new VfxCustom();
                changed |= stringCombo("Graph", ref custom.Graph,
                    _database.Entries.Where(x => x.Kind == AssetKind.VfxGraph).Select(x => x.Path).OrderBy(x => x, StringComparer.OrdinalIgnoreCase), allowEmpty: "(none)");
                if (custom.Graph.Length > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Open")) _app.OpenVfxGraph(custom.Graph);
                    if (_engine.Assets.TryLoadVfxGraph(custom.Graph) is { } graph)
                    {
                        var state = graph.IsCompiling ? "compiling..." : graph.Error != null ? "error" : graph.Kernel != 0 ? $"running ({graph.LastCompileMs:F0} ms compile)" : "-";
                        ImGui.TextDisabled($"Kernel : {state}");
                        var layout = graph.Kernel != 0 ? graph.RunningLayout : graph.Layout;
                        foreach (var p in layout.Parameters)
                        {
                            var type = p.Size == 1 ? VfxParameterType.Float : p.Size == 3 ? VfxParameterType.Vector3 : VfxParameterType.Color;
                            var has = asset.Parameters.Any(x => x.Name == p.Name && x.Type == type);
                            ImGui.BulletText($"{p.Name} ({type}) : {(has ? "from this effect's parameter" : "graph default")}");
                            if (!has)
                            {
                                ImGui.SameLine();
                                if (ImGui.SmallButton($"Add##{p.Name}"))
                                {
                                    asset.Parameters.Add(new VfxParameter { Name = p.Name, Type = type, Value = p.Default });
                                    changed = true;
                                }
                            }
                        }
                        if (layout.AttributeFloats > 0) ImGui.TextDisabled($"Attributes : {string.Join(", ", layout.Attributes.Keys)} ({layout.AttributeFloats} floats per particle)");
                    }
                }
                ImGui.PushTextWrapPos();
                ImGui.TextDisabled("The graph's Initialize runs when a particle is born (after the Initialize modules), Update every frame before Gravity / Drag / Noise. " +
                                   "Keep the graph's Life within this emitter's Lifetime.");
                ImGui.PopTextWrapPos();
                break;
            }
            case VfxModule.Flipbook:
            {
                if (render.Type != VfxRenderType.Sprite) ImGui.TextColored(new Vector4(1.0f, 0.8f, 0.4f, 1.0f), "Flipbook is used by Sprite only.");
                var columns = render.Columns;
                var rows = render.Rows;
                ImGui.SetNextItemWidth(220);
                if (ImGui.DragInt("Columns", ref columns, 0.1f, 1, 32)) { render.Columns = columns; changed = true; }
                ImGui.SetNextItemWidth(220);
                if (ImGui.DragInt("Rows", ref rows, 0.1f, 1, 32)) { render.Rows = rows; changed = true; }
                var frames = render.Frames;
                ImGui.SetNextItemWidth(220);
                if (ImGui.DragInt("Frames (0 = columns x rows)", ref frames, 0.1f, 0, render.Columns * render.Rows)) { render.Frames = frames; changed = true; }
                changed |= enumCombo("Mode", ref render.FlipbookMode);
                changed |= drag(render.FlipbookMode == VfxFlipbookMode.Fps ? "Frames per Second" : "Cycles over Life", ref render.FlipbookRate, 0.05f, 0.0f);
                changed |= ImGui.Checkbox("Random Start Frame", ref render.RandomStartFrame);
                changed |= ImGui.Checkbox("Frame Blend", ref render.FrameBlend);
                break;
            }
        }
        if (changed) Touch();

        static bool drag(string label, ref float value, float speed, float min = float.MinValue, float max = float.MaxValue)
        {
            ImGui.SetNextItemWidth(220);
            if (!ImGui.DragFloat(label, ref value, speed, min, max, "%.3f")) return false;
            value = Math.Clamp(value, min, max);
            return true;
        }
    }

    private static bool enumCombo<T>(string label, ref T value) where T : struct, Enum
    {
        var changed = false;
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo(label, value.ToString()))
        {
            foreach (var v in Enum.GetValues<T>())
                if (ImGui.Selectable(v.ToString(), v.Equals(value))) { value = v; changed = true; }
            ImGui.EndCombo();
        }
        return changed;
    }

    private static bool stringCombo(string label, ref string value, IEnumerable<string> items, string allowEmpty = "(none)")
    {
        var changed = false;
        ImGui.SetNextItemWidth(220);
        if (ImGui.BeginCombo(label, value.Length > 0 ? value : allowEmpty))
        {
            if (ImGui.Selectable(allowEmpty, value.Length == 0)) { value = ""; changed = true; }
            foreach (var item in items)
                if (ImGui.Selectable(item, item == value)) { value = item; changed = true; }
            ImGui.EndCombo();
        }
        return changed;
    }
}
