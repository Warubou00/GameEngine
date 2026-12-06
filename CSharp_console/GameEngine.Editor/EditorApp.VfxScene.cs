using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v5.2 VX2 : シーンビューの VFX
//   - 選んだ VisualEffect の出す形の線 (エミッターごと。VFX Editor で選んでいるエミッターは明るく)
//   - 左下の小さな操作 (▶ Play / ■ Stop / ↺ Restart、状態と粒の数)。編集中でも動く (Inspector の ▶ と同じ)
// ==========================================================================
internal sealed partial class EditorApp
{
    /// <summary>確認用 : 最後のフレームでシーンビューに VFX の形の線を描いたか / 操作を出したか</summary>
    internal int VfxGizmoLines { get; private set; }
    internal bool VfxOverlayShown { get; private set; }

    private void drawVfxGizmo(SceneCamera camera, ImDrawListPtr draw, Vector2 min, Vector2 size)
    {
        VfxGizmoLines = 0;
        VfxOverlayShown = false;
        if (!World.IsAlive(_selected) || !World.Has<VisualEffect>(_selected) || !World.Has<Transform>(_selected)) return;
        var effect = World.Get<VisualEffect>(_selected);
        if (effect.Asset == null) return;
        Matrix4x4.Decompose(Hierarchy.GetWorldMatrix(World, _selected), out _, out var rotation, out var position);
        var editing = _vfxEditor.IsOpen && ReferenceEquals(_vfxEditor.Asset, effect.Asset);
        for (int i = 0; i < effect.Asset.Emitters.Count; i++)
        {
            var e = effect.Asset.Emitters[i];
            if (!e.Enabled) continue;
            var color = !editing || i == _vfxEditor.SelectedEmitter ? 0xFF40D0FFu : 0x80A0A0A0u;
            VfxShapeGizmo.Draw(e.Initialize, position, rotation, color, (a, b, c) =>
            {
                if (camera.Project(a, out var pa) && camera.Project(b, out var pb)) { draw.AddLine(pa, pb, c, 1.5f); VfxGizmoLines++; }
            });
        }

        // 左下の操作
        VfxOverlayShown = true;
        var height = ImGui.GetFrameHeight();
        ImGui.SetCursorScreenPos(new Vector2(min.X + 8, min.Y + size.Y - height - 8));
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.1f, 0.1f, 0.12f, 0.8f));
        if (ImGui.Button("▶##vfxPlay")) effect.Play();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Play");
        ImGui.SameLine();
        if (ImGui.Button("■##vfxStop")) effect.Stop();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stop");
        ImGui.SameLine();
        if (ImGui.Button("↺##vfxRestart")) effect.Restart();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Restart");
        ImGui.SameLine();
        if (ImGui.Button("Edit##vfxEdit") && effect.Asset.Path is { Length: > 0 } path) OpenVfxEditor(path);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Open in VFX Editor");
        ImGui.PopStyleColor();
        ImGui.SameLine();
        var state = effect.IsPlaying ? "playing" : effect.IsAlive ? "stopped" : "idle";
        var text = $"{System.IO.Path.GetFileName(effect.Asset.Path)}  {state}  {effect.Time:0.0} s  {effect.AliveCount} particles";
        var at = ImGui.GetCursorScreenPos();
        draw.AddRectFilled(at - new Vector2(2, 0), at + ImGui.CalcTextSize(text) + new Vector2(6, 4), 0xA0101012u, 3.0f);
        ImGui.TextUnformatted(text);
    }

    /// <summary>VFX Editor で開く (アセットのパス)</summary>
    internal bool OpenVfxEditor(string path)
    {
        var ok = _vfxEditor.Open(path);
        if (ok) ImGui.SetWindowFocus("VFX Editor###VfxEditor");
        return ok;
    }

    internal VfxEditor VfxEditor => _vfxEditor;
    internal VfxProfiler VfxProfiler => _vfxProfiler;
}
