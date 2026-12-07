using System.Diagnostics;
using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v5.2 VX2 : VFX のプロファイラー (View > Analysis > VFX Profiler)
//   - 上 : 生きている粒 / 容量、映った数、エミッター (スロット)、エフェクトの数、LUT の行、リボンの点の枠 / メッシュの種類 (v5.3)、CPU の時間、GPU の時間 (VFX Update / 描画のパス)
//   - グラフ : 生きている粒と GPU の時間 (最近 HistorySize 回)
//   - エフェクトの表 : 持ち主 / アセット / 粒 / 時間 / 状態 / 位置。行をクリックで持ち主を選ぶ (Vfx.PlayAt / プレビューは持ち主なし)
//   開いている間は描画パスの GPU の時間を計る (GPU Usage の窓と同じ。閉じている間は何もしない)
// ==========================================================================
internal sealed class VfxProfiler
{
    public const int HistorySize = 240;
    private readonly Engine _engine;
    public bool Show;
    public Action<Entity>? SelectEntity;

    private readonly float[] _alive = new float[HistorySize];
    private readonly float[] _gpu = new float[HistorySize];
    private int _head, _count;
    private readonly List<VfxEffectInfo> _effects = new();
    private readonly List<PassTimingSample> _passes = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastSample = -1;
    private double _updateMs = -1, _drawMs = -1;
    private string _filter = "";

    /// <summary>確認 / テスト用</summary>
    internal int LastRows { get; private set; }
    internal int Samples { get; private set; }
    internal IReadOnlyList<VfxEffectInfo> Effects => _effects;
    internal double UpdateGpuMilliseconds => _updateMs;
    internal double DrawGpuMilliseconds => _drawMs;

    public VfxProfiler(Engine engine) => _engine = engine;

    /// <summary>毎フレーム (開いている時だけ。0.1 秒ごとに読む)</summary>
    public void Update()
    {
        if (!Show) return;
        var now = _clock.Elapsed.TotalSeconds;
        if (_lastSample >= 0 && now - _lastSample < 0.1) return;
        _lastSample = now;
        Vfx.GetEffects(_effects);
        Profiler.ReadPassTimings(_passes);
        _updateMs = _drawMs = -1;
        foreach (var p in _passes)
        {
            if (!p.HasGpu) continue;
            if (p.Name == "VFX Update") _updateMs = Math.Max(0, _updateMs) + p.GpuMilliseconds;
            else if (p.Name is "VFX" or "Particles") _drawMs = Math.Max(0, _drawMs) + p.GpuMilliseconds;
        }
        _alive[_head] = _engine.Graphics.Vfx.AliveCount;
        _gpu[_head] = (float)(Math.Max(0, _updateMs) + Math.Max(0, _drawMs));
        _head = (_head + 1) % HistorySize;
        if (_count < HistorySize) _count++;
        Samples++;
    }

    public void Draw()
    {
        if (!Show) return;
        ImGui.SetNextWindowSize(new Vector2(780, 520), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("VFX Profiler", ref Show)) { ImGui.End(); return; }
        var vfx = _engine.Graphics.Vfx;
        var capacity = Math.Max(1, vfx.AppliedCapacity);
        ImGui.Text($"Alive {vfx.AliveCount:N0} / {vfx.AppliedCapacity:N0}");
        ImGui.SameLine();
        ImGui.ProgressBar(Math.Clamp(vfx.AliveCount / (float)capacity, 0, 1), new Vector2(140, 0), $"{100.0 * vfx.AliveCount / capacity:0.0} %");
        ImGui.SameLine();
        ImGui.Text($"  Visible {vfx.VisibleCount:N0}   Emitters {vfx.EmitterCount}   Effects {vfx.EffectCount}   LUT rows {vfx.LutRows}   Ribbon slots {vfx.RibbonSlots:N0}   Mesh types {vfx.MeshTypes}");
        ImGui.Text($"CPU {vfx.CpuMilliseconds:0.000} ms   GPU update {ms(_updateMs)}   GPU draw {ms(_drawMs)}");
        if (!vfx.Active) { ImGui.SameLine(); ImGui.TextDisabled("  (no VFX this frame)"); }
        if (!vfx.StatsValid) { ImGui.SameLine(); ImGui.TextDisabled("  (GPU counts not ready)"); }
        // v5.8 VX8 : カリング / 予算
        if (vfx.Culling)
            ImGui.Text($"Effects visible {vfx.VisibleEffects}   culled {vfx.CulledEffects}   budget {vfx.BudgetCulled}   PlayAt recycled {vfx.PlayAtRecycled}   bounds measured {vfx.BoundsMeasured}   quality {vfx.Quality}   cull CPU {vfx.CullMilliseconds:0.000} ms");
        else ImGui.TextDisabled("Culling off (Graphics.Vfx.Culling)");

        if (_count > 0)
        {
            var width = ImGui.GetContentRegionAvail().X * 0.5f - 4;
            var start = _count < HistorySize ? 0 : _head;
            var alive = ordered(_alive, start);
            var gpu = ordered(_gpu, start);
            ImGui.PlotLines("##alive", ref alive[0], alive.Length, 0, $"alive {vfx.AliveCount:N0}", 0, Math.Max(16, alive.Max() * 1.15f), new Vector2(width, 70));
            ImGui.SameLine();
            ImGui.PlotLines("##gpu", ref gpu[0], gpu.Length, 0, $"GPU {gpu[^1]:0.000} ms", 0, Math.Max(0.1f, gpu.Max() * 1.15f), new Vector2(width, 70));
        }

        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("##filter", "filter (asset / owner)", ref _filter, 64);
        ImGui.SameLine();
        ImGui.TextDisabled($"{_effects.Count} effects");
        var rows = 0;
        if (ImGui.BeginTable("##effects", 9, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.Sortable))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Owner");
            ImGui.TableSetupColumn("Asset");
            ImGui.TableSetupColumn("Alive", ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending);
            ImGui.TableSetupColumn("Emitters");
            ImGui.TableSetupColumn("Time");
            ImGui.TableSetupColumn("State");
            ImGui.TableSetupColumn("LOD");        // v5.8 VX8
            ImGui.TableSetupColumn("Distance");   // v5.8 VX8
            ImGui.TableSetupColumn("Position");
            ImGui.TableHeadersRow();
            var list = sorted();
            foreach (var e in list)
            {
                var owner = ownerName(e);
                var asset = e.Asset?.Path ?? "";
                if (_filter.Length > 0 && !owner.Contains(_filter, StringComparison.OrdinalIgnoreCase) && !asset.Contains(_filter, StringComparison.OrdinalIgnoreCase)) continue;
                rows++;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable($"{owner}##{e.Handle}", false, ImGuiSelectableFlags.SpanAllColumns) && !e.Owner.IsNull) SelectEntity?.Invoke(e.Owner);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(System.IO.Path.GetFileName(asset));
                ImGui.TableNextColumn(); ImGui.Text($"{e.AliveCount:N0}");
                ImGui.TableNextColumn(); ImGui.Text($"{e.Emitters}");
                ImGui.TableNextColumn(); ImGui.Text($"{e.Time:0.00}");
                ImGui.TableNextColumn();
                if (e.State == VfxCullState.Visible) ImGui.TextUnformatted(e.Paused ? "paused" : e.Playing ? "playing" : "fading");
                else ImGui.TextColored(new Vector4(0.6f, 0.6f, 0.65f, 1.0f), e.State == VfxCullState.Budget ? "budget" : "culled");
                ImGui.TableNextColumn(); ImGui.Text(e.PreviewView != 0 ? "-" : $"{e.Lod}");
                ImGui.TableNextColumn(); ImGui.Text(e.PreviewView != 0 || e.Distance <= 0.0f ? "-" : $"{e.Distance:0.0}");
                ImGui.TableNextColumn(); ImGui.Text($"{e.Position.X:0.0}, {e.Position.Y:0.0}, {e.Position.Z:0.0}");
            }
            ImGui.EndTable();
        }
        LastRows = rows;
        ImGui.End();

        static string ms(double v) => v < 0 ? "-" : $"{v:0.000} ms";
    }

    private string ownerName(in VfxEffectInfo e)
    {
        if (e.PreviewView != 0) return "(VFX Editor preview)";
        if (e.Owner.IsNull) return "(Vfx.PlayAt)";
        var world = _engine.World;
        return world.IsAlive(e.Owner) ? EditorApp.NameOf(world, e.Owner) : "(removed)";
    }

    private List<VfxEffectInfo> sorted()
    {
        var list = new List<VfxEffectInfo>(_effects);
        var specs = ImGui.TableGetSortSpecs();
        unsafe
        {
            if (specs.NativePtr == null || specs.SpecsCount == 0) return list;
        }
        var spec = specs.Specs;
        var descending = spec.SortDirection == ImGuiSortDirection.Descending;
        Comparison<VfxEffectInfo> compare = spec.ColumnIndex switch
        {
            0 => (a, b) => string.CompareOrdinal(ownerName(a), ownerName(b)),
            1 => (a, b) => string.CompareOrdinal(a.Asset?.Path, b.Asset?.Path),
            3 => (a, b) => a.Emitters.CompareTo(b.Emitters),
            4 => (a, b) => a.Time.CompareTo(b.Time),
            5 => (a, b) => a.State.CompareTo(b.State),
            6 => (a, b) => a.Lod.CompareTo(b.Lod),
            7 => (a, b) => a.Distance.CompareTo(b.Distance),
            _ => (a, b) => a.AliveCount.CompareTo(b.AliveCount),
        };
        list.Sort(descending ? (a, b) => compare(b, a) : compare);
        return list;
    }

    private float[] ordered(float[] ring, int start)
    {
        var result = new float[_count];
        for (int i = 0; i < _count; i++) result[i] = ring[(start + i) % HistorySize];
        return result;
    }
}
