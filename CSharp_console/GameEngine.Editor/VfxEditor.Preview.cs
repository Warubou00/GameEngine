using System.Numerics;
using GameEngine.Rendering;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v5.2 VX2 : VFX Editor のプレビュー
//   PreviewScene の窓に、Vfx.PlayPreview の粒だけを描く (シーンの粒は映らない / プレビューの粒はシーンに映らない)
//   ▶ / ‖ / 1 フレーム / 最初から / 速さ 0.1〜4 / ループ (出し終えて粒が消えたら最初から) / 種 (同じ種なら毎回同じ) /
//   熱の色 (重なりの多い所ほど明るい。黒の背景) / 形の線 / 床の格子
//   右ドラッグで回す / 中ドラッグで動かす / ホイールで寄る / F で全体
// ==========================================================================
public sealed partial class VfxEditor
{
    private PreviewScene? _scene;
    private VfxHandle _handle;
    private bool _hasHandle;
    private VisualEffectAsset? _handleAsset;

    public bool PreviewPaused;
    public float PreviewSpeed = 1.0f;
    public bool PreviewLoop = true;
    public int PreviewSeed = 1;
    public bool PreviewHeat;
    public bool PreviewShapes = true;
    public bool PreviewGrid = true;
    private readonly int[] _alive = new int[64];

    /// <summary>確認用 : プレビューの窓 (無ければ null)</summary>
    public PreviewScene? PreviewScene => _scene;
    /// <summary>確認用 : プレビューの再生</summary>
    public VfxHandle? PreviewHandle => _hasHandle ? _handle : null;

    private void openPreview()
    {
        if (_scene != null) return;
        _scene = _engine.CreatePreview();
        if (_scene == null) return;
        _scene.ShowVfx = true;
        _scene.Target = new Vector3(0, 0.7f, 0);
        _scene.Distance = 3.2f;
        _scene.Pitch = 15.0f;
        _scene.GridSize = 10.0f;
        _scene.VfxFloorY = 0.0f;
    }

    private void closePreview()
    {
        removeHandle();
        _scene?.Dispose();
        _scene = null;
    }

    private void removeHandle()
    {
        if (_hasHandle) _handle.RemovePreview();
        _hasHandle = false;
        _handleAsset = null;
    }

    /// <summary>プレビューを最初から (種が同じなら同じ動き)</summary>
    public void RestartPreview() => restartPreview();

    private void restartPreview()
    {
        if (_scene == null || Asset == null) return;
        // 作り直す (前の粒は消える。同じ種なら毎回同じ動き)
        removeHandle();
        _handle = Vfx.PlayPreview(Asset, _scene.View, Vector3.Zero, PreviewSeed);
        _hasHandle = true;
        _handleAsset = Asset;
        _handle.SetPreviewTime(PreviewSpeed, PreviewPaused);
    }

    /// <summary>1 フレーム (1/60 秒) 進める (止めている時)</summary>
    public void StepPreview()
    {
        if (!_hasHandle) return;
        PreviewPaused = true;
        _handle.SetPreviewTime(PreviewSpeed, true);
        _handle.StepPreview(1);
    }

    // 毎フレーム : 速さ / 止める、ループ
    private void updatePreview()
    {
        if (_scene == null || Asset == null) return;
        if (!_hasHandle || !ReferenceEquals(_handleAsset, Asset)) restartPreview();
        if (!_hasHandle) return;
        _handle.SetPreviewTime(PreviewSpeed, PreviewPaused);
        if (PreviewLoop && !PreviewPaused && !_handle.IsPlaying)
        {
            var alive = _handle.GetEmitterAliveCounts(_alive);
            var total = 0;
            for (int i = 0; i < alive; i++) total += _alive[i];
            if (total == 0 || !_handle.IsAlive) restartPreview();
        }
        _scene.VfxDebugMode = PreviewHeat ? 1 : 0;
        _scene.Background = PreviewHeat ? new Vector4(0, 0, 0, 1) : new Vector4(0.08f, 0.085f, 0.1f, 1.0f);
        _scene.Grid = PreviewGrid && !PreviewHeat;
    }

    private void drawPreview(Vector2 size)
    {
        updatePreview();
        if (_scene == null) { ImGui.TextDisabled("(no preview : too many preview windows are open)"); return; }

        // 操作の列
        if (ImGui.Button(PreviewPaused ? "▶##play" : "‖##pause", new Vector2(28, 0))) PreviewPaused = !PreviewPaused;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(PreviewPaused ? "Play" : "Pause");
        ImGui.SameLine();
        if (ImGui.Button("|>##step", new Vector2(28, 0))) StepPreview();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Step 1 frame (1/60 s)");
        ImGui.SameLine();
        if (ImGui.Button("↺##restart", new Vector2(28, 0))) restartPreview();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Restart");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110);
        ImGui.SliderFloat("Speed", ref PreviewSpeed, 0.1f, 4.0f, "%.2fx", ImGuiSliderFlags.Logarithmic);
        ImGui.SameLine();
        ImGui.Checkbox("Loop", ref PreviewLoop);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(70);
        if (ImGui.InputInt("Seed", ref PreviewSeed, 0)) restartPreview();
        ImGui.SameLine();
        ImGui.Checkbox("Heat", ref PreviewHeat);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Overdraw : brighter = more particles on top of each other");
        ImGui.SameLine();
        ImGui.Checkbox("Shapes", ref PreviewShapes);
        ImGui.SameLine();
        ImGui.Checkbox("Grid", ref PreviewGrid);

        // 数と時間
        var time = _hasHandle ? _handle.Time : 0.0f;
        var counts = _hasHandle ? _handle.GetEmitterAliveCounts(_alive) : 0;
        var total = 0;
        for (int i = 0; i < counts; i++) total += _alive[i];
        ImGui.TextDisabled($"Time {time:0.00} s   Alive {total}");
        if (Asset != null)
        {
            for (int i = 0; i < counts && i < Asset.Emitters.Count; i++)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"  {Asset.Emitters[i].Name} {_alive[i]}");
            }
        }

        var imageSize = new Vector2(Math.Max(1, size.X), Math.Max(1, ImGui.GetContentRegionAvail().Y));
        _scene.SetSize((int)imageSize.X, (int)imageSize.Y);
        var origin = ImGui.GetCursorScreenPos();
        if (_scene.TextureId != 0xFFFFFFFFu) ImGui.Image((IntPtr)_scene.TextureId, imageSize);
        else ImGui.Dummy(imageSize);
        var io = ImGui.GetIO();
        if (ImGui.IsItemHovered())
        {
            if (io.MouseWheel != 0) _scene.Distance = Math.Clamp(_scene.Distance * MathF.Pow(0.88f, io.MouseWheel), 0.1f, 500);
            if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
            {
                _scene.Yaw += io.MouseDelta.X * 0.4f;
                _scene.Pitch = Math.Clamp(_scene.Pitch + io.MouseDelta.Y * 0.4f, -89, 89);
            }
            if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
            {
                var yaw = _scene.Yaw * MathF.PI / 180;
                var right = new Vector3(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
                var scale = _scene.Distance * 0.0025f;
                _scene.Target += (-right * io.MouseDelta.X + Vector3.UnitY * io.MouseDelta.Y) * scale;
            }
            if (ImGui.IsKeyPressed(ImGuiKey.F)) { _scene.Target = new Vector3(0, 0.7f, 0); _scene.Distance = 3.2f; }
        }
        // 形の線 (選んだエミッターは明るく)
        if (PreviewShapes && Asset != null)
        {
            for (int i = 0; i < Asset.Emitters.Count; i++)
            {
                var e = Asset.Emitters[i];
                if (!e.Enabled) continue;
                var color = i == SelectedEmitter ? 0xFF40D0FFu : 0x60A0A0A0u;
                VfxShapeGizmo.Draw(e.Initialize, Vector3.Zero, Quaternion.Identity, color, (a, b, c) => _scene.Line(a, b, c, overlay: true));
            }
        }
        if (PreviewHeat)
            ImGui.GetWindowDrawList().AddText(origin + new Vector2(8, 6), 0xFFFFFFFFu, "Heat : overdraw (brighter = more layers)");
    }
}
