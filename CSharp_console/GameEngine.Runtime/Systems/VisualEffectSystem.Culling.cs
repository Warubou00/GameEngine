using System.Numerics;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v5.8 VX8 : LOD / カリング / 予算 (毎フレーム、エフェクトを進める前に決める)
//   範囲 : Auto = GPU が測ったエミッターごとの粒の箱 (2〜3 フレーム前) + 出している間は出す所の箱 / Fixed = アセットの箱をエフェクトの位置と回転で
//   見える : どれかのカメラの錐台に範囲が入る。距離 = 一番近いカメラから範囲まで
//   止める : 錐台の外 / CullDistance より遠い → WhenCulled (Pause = 時間と粒を止めて描かない / KeepSimulating = 描かないだけ / Kill = 粒を消して出さない)
//   LOD : 距離の段の出す数の倍率 / Unlit、エミッターの DisableAtLod。品質の段 : エミッターの MinQuality が Graphics.Vfx.Quality より上なら出さない
//   予算 : 見えている物の合計 (粒 / エフェクトの数) が上限を超えたら、重要度 (優先度 × 範囲の大きさ ÷ 距離) の低い物から止める
//   カットシーンの VFX トラックが動かしている物は Pause の代わりに KeepSimulating (カットシーンの時間とずれない)
//   プレビュー (VFX Editor の窓) は止めない。Graphics.Vfx.Culling = false なら何もしない (v5.7 と同じ)
// ==========================================================================
internal sealed unsafe partial class VisualEffectSystem
{
    /// <summary>カメラ (Engine が渡す。無ければ全部見える)</summary>
    internal CameraSystem? Cameras { get; set; }

    private const float BoundsPadding = 0.25f;   // 測った範囲に足す余白 (m。2〜3 フレームの遅れの間に動く分)
    private readonly float[] _bounds = new float[NativeMethods.MaxVfxEmitters * 6];
    private int _boundsRead;
    private readonly Vector4[] _planes = new Vector4[NativeMethods.MaxCameras * 6];
    private readonly Vector3[] _viewPositions = new Vector3[NativeMethods.MaxCameras];
    private int _viewCount;
    private readonly List<Instance> _budget = new();
    private int _boundsMeasured;

    private void cull(World world)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        cullAll();
        _settings.CullMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void cullAll()
    {
        uint read;
        fixed (float* b = _bounds) read = _slotCount > 0 ? NativeMethods.Renderer_GetVfxEmitterBounds(b, (uint)_slotCount) : 0u;
        _boundsRead = (int)read;
        var enabled = _settings.Culling;
        _viewCount = 0;
        if (enabled && Cameras is { } cameras)
        {
            var count = Math.Min(cameras.ViewCount, NativeMethods.MaxCameras);
            for (int v = 0; v < count; v++)
            {
                framePlanes(cameras.ViewProjections[v], _planes.AsSpan(v * 6, 6));
                _viewPositions[v] = cameras.ViewPositions[v];
            }
            _viewCount = count;
        }

        var bias = float.IsFinite(_settings.LodBias) ? Math.Clamp(_settings.LodBias, 0.01f, 100.0f) : 1.0f;
        _budget.Clear();
        _boundsMeasured = 0;
        long aliveSum = 0;
        int visible = 0, culled = 0, budgetCulled = 0;
        foreach (var instance in _stepping) cullOne(instance, enabled, bias, ref aliveSum, ref culled);
        foreach (var instance in _free) cullOne(instance, enabled, bias, ref aliveSum, ref culled);

        // 予算 : 重要度の低い物から止める (止めた物は WhenCulled。KeepSimulating は止めないと減らないので Pause)
        var maxEffects = Math.Max(0, _settings.MaxEffects);
        var maxParticles = Math.Max(0L, _settings.MaxParticles);
        if (enabled && ((maxEffects > 0 && _budget.Count > maxEffects) || (maxParticles > 0 && aliveSum > maxParticles)))
        {
            _budget.Sort((a, b) => a.Importance != b.Importance ? a.Importance.CompareTo(b.Importance) : b.Handle.CompareTo(a.Handle));
            var remaining = _budget.Count;
            foreach (var instance in _budget)
            {
                if ((maxEffects == 0 || remaining <= maxEffects) && (maxParticles == 0 || aliveSum <= maxParticles)) break;
                var action = instance.Asset!.CullingOrDefault.WhenCulled;
                applyCull(instance, action == VfxCullAction.KeepSimulating ? VfxCullAction.Pause : action);
                instance.CullState = VfxCullState.Budget;
                aliveSum -= instance.AliveCount;
                remaining--;
                budgetCulled++;
            }
        }
        foreach (var instance in _budget) if (instance.CullState == VfxCullState.Visible) visible++;
        _settings.VisibleEffects = visible;
        _settings.CulledEffects  = culled;
        _settings.BudgetCulled   = budgetCulled;
        _settings.BoundsMeasured = _boundsMeasured;
    }

    private void cullOne(Instance instance, bool enabled, float bias, ref long aliveSum, ref int culled)
    {
        instance.CullState  = VfxCullState.Visible;
        instance.Lod        = 0;
        instance.SpawnScale = 1.0f;
        instance.LodUnlit   = false;
        instance.CullFrozen = instance.CullHidden = instance.CullKill = false;
        instance.Distance   = 0.0f;
        instance.Importance = float.MaxValue;
        if (instance.PreviewView != 0 || instance.Asset is not { } asset) { instance.BoundsValid = false; return; }
        if (!enabled) { instance.BoundsValid = false; _budget.Add(instance); aliveSum += instance.AliveCount; return; }

        var c = asset.CullingOrDefault;
        computeBounds(instance, asset, c);
        if (_viewCount > 0)
        {
            Vector3 min, max;
            if (instance.BoundsValid) { min = instance.BoundsMin; max = instance.BoundsMax; }
            else { min = max = instance.Position; }
            var inside = !instance.BoundsValid;   // 範囲が無い (出し終えて粒も無い) 物は止めない
            var distance = float.MaxValue;
            for (int v = 0; v < _viewCount; v++)
            {
                if (!inside && boxInFrustum(_planes.AsSpan(v * 6, 6), min, max)) inside = true;
                distance = MathF.Min(distance, distanceToBox(_viewPositions[v], min, max));
            }
            instance.Distance = distance;
            var far = c.CullDistance > 0.0f && distance > c.CullDistance * bias;
            if (!inside || far)
            {
                applyCull(instance, c.WhenCulled);
                instance.CullState = VfxCullState.Culled;
                culled++;
                return;
            }
            instance.Lod = c.LodOf(distance, bias);
            if (instance.Lod > 0)
            {
                var level = c.Levels[instance.Lod - 1];
                instance.SpawnScale = level.SpawnScale;
                instance.LodUnlit   = level.Unlit;
            }
            var size = instance.BoundsValid ? Vector3.Distance(instance.BoundsMin, instance.BoundsMax) : 1.0f;
            instance.Importance = c.Priority * (size + 1.0f) / MathF.Max(distance, 1.0f);
        }
        _budget.Add(instance);
        aliveSum += instance.AliveCount;
    }

    private static void applyCull(Instance instance, VfxCullAction action)
    {
        // カットシーンの VFX トラックの区間の中 (SeedOverride がある) は止めない (時間がカットシーンとずれないように。描かないだけ)
        if (action == VfxCullAction.Pause && instance.SeedOverride != 0) action = VfxCullAction.KeepSimulating;
        instance.CullHidden = true;
        if (action == VfxCullAction.Pause) instance.CullFrozen = true;
        else if (action == VfxCullAction.Kill) instance.CullKill = true;
    }

    // 範囲 (ワールドの AABB)
    private void computeBounds(Instance instance, VisualEffectAsset asset, VfxCulling c)
    {
        if (c.Bounds == VfxBoundsMode.Fixed)
        {
            var center = instance.Position + Vector3.Transform(c.Center, instance.Rotation);
            var m = Matrix4x4.CreateFromQuaternion(instance.Rotation);
            var half = c.Size * 0.5f;
            var extent = new Vector3(
                MathF.Abs(m.M11) * half.X + MathF.Abs(m.M21) * half.Y + MathF.Abs(m.M31) * half.Z,
                MathF.Abs(m.M12) * half.X + MathF.Abs(m.M22) * half.Y + MathF.Abs(m.M32) * half.Z,
                MathF.Abs(m.M13) * half.X + MathF.Abs(m.M23) * half.Y + MathF.Abs(m.M33) * half.Z);
            instance.BoundsMin = center - extent;
            instance.BoundsMax = center + extent;
            instance.BoundsValid = true;
            return;
        }
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var any = false;
        foreach (var e in instance.Emitters)
        {
            if (e.Slot >= 0) _boundsMeasured++;
            if (e.Slot < 0 || e.Slot >= _boundsRead) continue;
            var o = e.Slot * 6;
            var lo = new Vector3(_bounds[o], _bounds[o + 1], _bounds[o + 2]);
            var hi = new Vector3(_bounds[o + 3], _bounds[o + 4], _bounds[o + 5]);
            if (!(lo.X <= hi.X && lo.Y <= hi.Y && lo.Z <= hi.Z)) continue;
            min = Vector3.Min(min, lo);
            max = Vector3.Max(max, hi);
            any = true;
        }
        if (any)
        {
            min -= new Vector3(BoundsPadding);
            max += new Vector3(BoundsPadding);
        }
        // 出している間 (止めていない) は出す所も入れる (測る前 / 出したばかりの粒)
        if (instance.Playing)
        {
            var r = new Vector3(asset.SpawnExtent() + BoundsPadding);
            min = Vector3.Min(min, instance.Position - r);
            max = Vector3.Max(max, instance.Position + r);
            any = true;
        }
        instance.BoundsMin = min;
        instance.BoundsMax = max;
        instance.BoundsValid = any;
    }

    // ビュー × 投影 (行ベクトル。D3D の z 0〜1) → 内向きの 6 面 (xyz = 向き、w = 距離)
    internal static void framePlanes(in Matrix4x4 m, Span<Vector4> planes)
    {
        var c0 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var c1 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var c2 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var c3 = new Vector4(m.M14, m.M24, m.M34, m.M44);
        planes[0] = c3 + c0;   // 左
        planes[1] = c3 - c0;   // 右
        planes[2] = c3 + c1;   // 下
        planes[3] = c3 - c1;   // 上
        planes[4] = c2;        // 手前
        planes[5] = c3 - c2;   // 奥
    }

    internal static bool boxInFrustum(ReadOnlySpan<Vector4> planes, Vector3 min, Vector3 max)
    {
        foreach (var p in planes)
        {
            var x = p.X >= 0.0f ? max.X : min.X;
            var y = p.Y >= 0.0f ? max.Y : min.Y;
            var z = p.Z >= 0.0f ? max.Z : min.Z;
            if (p.X * x + p.Y * y + p.Z * z + p.W < 0.0f) return false;
        }
        return true;
    }

    internal static float distanceToBox(Vector3 point, Vector3 min, Vector3 max) => Vector3.Distance(point, Vector3.Clamp(point, min, max));

    // ---------------------------------------------------------------------
    // Vfx.PlayAt の同じアセットの上限 (古い物から止める。出た粒は寿命まで残る)
    // ---------------------------------------------------------------------
    private void limitPlayAt(VisualEffectAsset asset)
    {
        var limit = _settings.MaxPlayAtPerAsset;
        if (limit <= 0) return;
        while (true)
        {
            Instance? oldest = null;
            var count = 0;
            foreach (var i in _free)
            {
                if (i.PreviewView != 0 || !ReferenceEquals(i.Asset, asset)) continue;
                count++;
                if (oldest == null || i.Handle < oldest.Handle) oldest = i;
            }
            if (count < limit || oldest == null) return;
            retireInstance(oldest);
            _free.Remove(oldest);
            _settings.PlayAtRecycled++;
        }
    }
}
