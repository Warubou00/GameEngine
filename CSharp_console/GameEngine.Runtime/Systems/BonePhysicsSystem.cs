using System.Diagnostics;
using System.Numerics;
using System.Text.RegularExpressions;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v6.3 BP1 : 揺れもの (BonePhysics) の System。エンジンと PreviewScene が持つ。解くのは C++ (Physics.dll の BoneSim)
//   RestoreAnimatedPose (AnimationSystem の前) :
//     前のフレームに書いた回転を、アニメーションの姿勢に戻す。
//     AnimationSystem は Clip に列のある骨にしか書かないので、戻さないと「自分が書いた値」をアニメーションの姿勢と間違える。
//     今の値が書いた値と違えば、誰か (ゲームのコード / エディター) が書いたので、その値をアニメーションの姿勢にする
//   Update (剛体の物理の後、LateUpdate の前) :
//     1. 結ぶ : アセットの鎖の骨を、この物の子孫から名前で探し、C++ のインスタンス (粒 / 骨の表) を作る。
//        アセットの Version が上がった / 骨が消えた時は作り直す。値だけの変更 (ValuesVersion) は値を送るだけ
//     2. 集める : 行列の表 (骨と、その親の骨の世界の行列) を 1 つの配列に。TransformSystem の後なので LocalToWorld を読むだけ
//     3. 全部のインスタンスを 1 回の P/Invoke で解く
//     4. 書く : 骨のローカルの回転 (Transform.Rotation)。MarkDirty するので、呼んだ側が TransformSystem.UpdateAgain する
//   v6.4 BP2 :
//     - 当たり : アセットの Colliders (骨の名前) と BonePhysics.ExtraColliders (シーンの物の 球 / カプセルの Collider)。
//       当たりの骨も行列の表に入れる。グループの名前ごとに 1 ビット (アセットをまたいで同じ名前は同じビット) で、効くグループを選ぶ
//     - 横の拘束 : グループの Lateral が有効なら、そのグループの鎖を「基準の骨から見た根元の向きの角度」の順に並べ、となりの鎖の
//       同じ段の粒をつなぐ (Loop で輪、Shear で斜め)。アセットの LateralLinks があれば、そのアセットは手で書いた組だけ
//     - 慣性 / テレポートの基準 = Settings.ReferenceBone (無ければ BonePhysics の物)
//     - 再生の開始 / 停止で全部を Reset
//   v6.5 BP3 :
//     - 風 : VfxForceField (AffectsBonePhysics) を毎フレーム集めて C++ へ (64 個まで。カメラに近い物から)
//     - 画面の外 : 骨の行列の位置を包む箱 (+ 余白) がどのカメラの錐台にも入らなければ解かない (アセットの CullOffScreen)。映った時に Reset
//     - 距離の LOD : 一番近いカメラから箱までの距離。LodDistance[0] より遠いと刻みの数を半分、[1] より遠いと 0.3 秒で Weight を 0 へ下げて
//       止める (近づいたら Reset して 0.3 秒で戻す)。カメラが無い (プレビュー / テスト) 時は何もしない
//     - 並列 : C++ がインスタンスごとに並列で解く (JobSystem)
// ==========================================================================
internal sealed class BonePhysicsSystem
{
    private sealed class ChainInfo
    {
        public BonePhysicsAsset Asset = null!;
        public BonePhysicsGroup Group = null!;
        public string RootName = "";
        public int[] Particles = Array.Empty<int>();   // 根元 → 毛先 (最後は毛先の仮の粒)
        public Vector3 RootWorld;
        public float Angle;
    }

    private sealed class State
    {
        public uint Handle;
        public BonePhysicsAsset?[] Assets = Array.Empty<BonePhysicsAsset?>();
        public int[] Versions = Array.Empty<int>();
        public int[] ValuesVersions = Array.Empty<int>();
        public Entity[] Extras = Array.Empty<Entity>();
        public (ColliderShape Shape, Vector3 Size, Vector3 Center)[] ExtraValues = Array.Empty<(ColliderShape, Vector3, Vector3)>();
        public Entity[] Drivers = Array.Empty<Entity>();
        public Dictionary<Entity, int> DriverIndex = new();
        public Dictionary<string, Entity> ByName = new(StringComparer.Ordinal);
        public Entity[] Bones = Array.Empty<Entity>();
        public Quaternion[] Written = Array.Empty<Quaternion>();
        public Quaternion[] AnimLocal = Array.Empty<Quaternion>();
        public BonePhysicsGroup[] ParticleGroups = Array.Empty<BonePhysicsGroup>();
        public float[] ParticleT = Array.Empty<float>();
        public List<ChainInfo> Chains = new();
        public Dictionary<string, uint> GroupBits = new(StringComparer.Ordinal);
        public string ReferenceName = "";
        public int ReferenceDriver = -1;
        public int ColliderCount;
        public int LinkCount;
        public BonePhysicsSettings Settings = new();
        public bool HasWritten;
        public bool NeedsReset = true;
        public bool WasRunning;
        public bool Broken;          // 骨が消えた (次のフレームで結び直す)
        public int  RetryFrame;      // 結べなかった時、次に試すフレーム
        public int  RotationOffset;
        // v6.5 BP3
        public float LodWeight = 1;  // 遠くの段で下げる重み (0〜1)
        public bool  Sleeping;       // 遠いので止めている
        public bool  Culled;         // 画面の外で止めている
        public int   Lod;
        public float Distance;
        // v6.7 BP5 : 表示用 (粒の親 / 横の組の粒 / 当たりの元のアセットの当たりの Id (0 = ExtraColliders))
        public int[] ParticleParents = Array.Empty<int>();
        public (int A, int B)[] LinkPairs = Array.Empty<(int, int)>();
        public int[] ColliderIds = Array.Empty<int>();
    }

    public int InstanceCount { get; private set; }
    public int ParticleCount { get; private set; }
    public int BonesWritten { get; private set; }
    public int Steps { get; private set; }
    public int Rebinds { get; private set; }
    public int Contacts { get; private set; }     // v6.4 BP2 : 当たりが押し出した回数
    public int Teleports { get; private set; }    // v6.4 BP2
    public double LastMilliseconds { get; private set; }
    public double NativeMilliseconds { get; private set; }
    public int Culled { get; private set; }       // v6.5 BP3 : 画面の外で止めた物
    public int Sleeping { get; private set; }     // v6.5 BP3 : 遠いので止めた物
    public int HalfRate { get; private set; }     // v6.5 BP3 : 刻みの数を半分にした物
    public int Winds { get; private set; }        // v6.5 BP3 : 送った風の数
    public int Workers { get; private set; }      // v6.5 BP3 : C++ の並列の追加のスレッド

    /// <summary>v6.5 BP3 : カメラ (Engine が渡す。前のフレームの錐台 / 位置。無ければ画面の外 / LOD を見ない)</summary>
    internal CameraSystem? Cameras { get; set; }
    /// <summary>v6.5 BP3 : テスト / プレビュー用のカメラ (ビュー × 投影, 位置)。あれば Cameras より先に使う</summary>
    internal (Matrix4x4 ViewProjection, Vector3 Position)[]? Views { get; set; }
    /// <summary>v6.5 BP3 : 骨の箱に足す余白 (m。毛先 / 揺れの分)</summary>
    internal const float BoundsPadding = 0.4f;
    internal const float LodFadeSeconds = 0.3f;

    private readonly bool _available;
    private readonly Dictionary<Entity, State> _states = new();
    private readonly List<State> _running = new();
    private readonly List<Entity> _remove = new();
    private float[] _matrices = new float[12 * 256];
    private float[] _rotations = new float[4 * 256];
    private PhysicsNativeMethods.BoneSimFrame[] _frames = new PhysicsNativeMethods.BoneSimFrame[16];
    private readonly PhysicsNativeMethods.BoneSimWind[] _winds = new PhysicsNativeMethods.BoneSimWind[MaxWinds];
    private readonly List<(float Distance, PhysicsNativeMethods.BoneSimWind Wind)> _windCandidates = new();
    private const int MaxWinds = 64;
    private Vector4[] _planes = new Vector4[6 * 8];
    private Vector3[] _viewPositions = new Vector3[8];
    private int _viewCount;
    private int _frame;
    private bool? _lastPlaying;

    public BonePhysicsSystem(bool available) { _available = available; }

    // ---------------------------------------------------------------------
    // アニメーションの前
    // ---------------------------------------------------------------------
    public void RestoreAnimatedPose(World world)
    {
        if (_states.Count == 0) return;
        var transforms = world.GetPool<Transform>();
        foreach (var state in _states.Values)
        {
            if (!state.HasWritten) continue;
            state.HasWritten = false;
            for (int k = 0; k < state.Bones.Length; k++)
            {
                var e = state.Bones[k];
                if (!world.IsAlive(e) || !transforms.Has(e.Id)) continue;
                ref var t = ref transforms.Get(e.Id);
                if (t.Rotation != state.Written[k]) continue;   // 誰かが書いた → その値がアニメーションの姿勢 (Update で読む)
                t.Rotation = state.AnimLocal[k];
                t.MarkDirty();
            }
        }
    }

    // ---------------------------------------------------------------------
    // 解く (戻り値 = 書いた骨の数。0 より大きければ呼んだ側が UpdateAgain)
    // ---------------------------------------------------------------------
    public unsafe int Update(World world, bool playing, float deltaTime)
    {
        var start = Stopwatch.GetTimestamp();
        _frame++;
        InstanceCount = 0; ParticleCount = 0; BonesWritten = 0; Steps = 0; Rebinds = 0; Contacts = 0; Teleports = 0; NativeMilliseconds = 0;
        Culled = 0; Sleeping = 0; HalfRate = 0;
        var pool = world.GetPool<BonePhysics>();
        // v6.4 BP2 : 再生を始めた / 止めた → 全部を Reset
        if (_lastPlaying is { } last && last != playing) foreach (var s in _states.Values) s.NeedsReset = true;
        _lastPlaying = playing;
        if (pool.Count == 0 && _states.Count == 0) { LastMilliseconds = 0; return 0; }

        // 1. 外された / 消えた物
        _remove.Clear();
        foreach (var (e, _) in _states) if (!world.IsAlive(e) || !pool.Has(e.Id)) _remove.Add(e);
        foreach (var e in _remove) { destroy(_states[e]); _states.Remove(e); }
        if (!_available) { LastMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds; return 0; }

        // 2. 結ぶ / 集める
        _running.Clear();
        collectViews();
        var transforms = world.GetPool<Transform>();
        var entities = pool.Entities;
        var components = pool.Components;
        int matrixCount = 0, rotationCount = 0;
        for (int i = 0; i < components.Length; i++)
        {
            var entity = entities[i];
            ref var bp = ref components[i];
            _states.TryGetValue(entity, out var state);
            var running = bp.Enabled && bp.Assets is { Length: > 0 } && world.IsActive(entity) && (playing || bp.SimulateInEditMode);
            if (!running)
            {
                if (state != null)
                {
                    if (state.WasRunning && bp.ResetOnEnable) state.NeedsReset = true;
                    state.WasRunning = false;
                }
                continue;
            }
            if (state == null) { state = new State(); _states.Add(entity, state); }
            if (needsBind(state, ref bp)) { bind(world, entity, ref bp, state); Rebinds++; }
            if (state.Handle == 0) continue;
            if (valuesChanged(state, ref bp)) sendValues(world, state, ref bp);
            else if (state.Extras.Length > 0 && extraValuesChanged(world, state)) sendColliders(world, state, ref bp);

            state.WasRunning = true;

            // 行列 (と、その位置を包む箱 = 画面の外 / 距離に使う)
            var drivers = state.Drivers;
            ensure(ref _matrices, (matrixCount + drivers.Length) * 12);
            var boundsMin = new Vector3(float.MaxValue);
            var boundsMax = new Vector3(float.MinValue);
            for (int d = 0; d < drivers.Length; d++)
            {
                var e = drivers[d];
                Matrix4x4 m;
                ref var t = ref transforms.TryGet(e.Id, out var found);
                if (found && world.IsAlive(e)) m = t.HasMatrix ? t.LocalToWorld : Hierarchy.GetWorldMatrix(world, e);
                else { m = Matrix4x4.Identity; state.Broken = true; }
                var o = (matrixCount + d) * 12;
                _matrices[o]     = m.M11; _matrices[o + 1]  = m.M12; _matrices[o + 2]  = m.M13;
                _matrices[o + 3] = m.M21; _matrices[o + 4]  = m.M22; _matrices[o + 5]  = m.M23;
                _matrices[o + 6] = m.M31; _matrices[o + 7]  = m.M32; _matrices[o + 8]  = m.M33;
                _matrices[o + 9] = m.M41; _matrices[o + 10] = m.M42; _matrices[o + 11] = m.M43;
                var position = new Vector3(m.M41, m.M42, m.M43);
                boundsMin = Vector3.Min(boundsMin, position);
                boundsMax = Vector3.Max(boundsMax, position);
            }

            // v6.5 BP3 : 画面の外 / 距離の段
            var lodWeight = 1.0f;
            var divisor = 1u;
            if (_viewCount > 0 && drivers.Length > 0)
            {
                boundsMin -= new Vector3(BoundsPadding);
                boundsMax += new Vector3(BoundsPadding);
                var inside = false;
                var distance = float.MaxValue;
                for (int v = 0; v < _viewCount; v++)
                {
                    if (!inside && VisualEffectSystem.boxInFrustum(_planes.AsSpan(v * 6, 6), boundsMin, boundsMax)) inside = true;
                    distance = MathF.Min(distance, VisualEffectSystem.distanceToBox(_viewPositions[v], boundsMin, boundsMax));
                }
                state.Distance = distance;
                var settings = state.Settings;
                if (settings.CullOffScreen && !inside)
                {
                    // 映っていない : 解かない (骨はアニメーションの姿勢)。映った時は Reset
                    state.Culled = true;
                    state.NeedsReset = true;
                    Culled++;
                    continue;
                }
                state.Culled = false;
                state.Lod = settings.LodOf(distance);
                var fade = deltaTime / LodFadeSeconds;
                if (state.Lod >= 2)
                {
                    state.LodWeight = state.Sleeping ? 0 : Math.Max(0, state.LodWeight - fade);
                    if (state.LodWeight <= 0)
                    {
                        // 遠い : 重みが 0 になったら止める。近づいた時は Reset して重みを戻す
                        state.Sleeping = true;
                        state.NeedsReset = true;
                        Sleeping++;
                        continue;
                    }
                }
                else
                {
                    if (state.Sleeping) { state.Sleeping = false; state.LodWeight = 0; }
                    state.LodWeight = Math.Min(1, state.LodWeight + fade);
                }
                lodWeight = state.LodWeight;
                if (state.Lod >= 1) { divisor = 2; HalfRate++; }
            }
            else { state.Culled = false; state.Sleeping = false; state.Lod = 0; state.LodWeight = 1; state.Distance = 0; }

            var flags = 0u;
            if (state.NeedsReset || bp.ResetRequested) flags |= PhysicsNativeMethods.BoneSimFlagReset;
            if (bp.TeleportRequested) flags |= PhysicsNativeMethods.BoneSimFlagTeleport;
            state.NeedsReset = false;
            bp.ResetRequested = false;
            bp.TeleportRequested = false;
            if (_running.Count >= _frames.Length) Array.Resize(ref _frames, _frames.Length * 2);
            _frames[_running.Count] = new PhysicsNativeMethods.BoneSimFrame
            {
                Handle = state.Handle, Flags = flags, Weight = Math.Clamp(bp.Weight, 0, 1) * lodWeight,
                MatrixOffset = (uint)matrixCount, RotationOffset = (uint)rotationCount,
                RateDivisor = divisor, WindScale = float.IsFinite(bp.WindScale) ? bp.WindScale : 1,
            };
            state.RotationOffset = rotationCount;
            matrixCount += drivers.Length;
            rotationCount += state.Bones.Length;
            _running.Add(state);
            InstanceCount++;
            ParticleCount += bp.BoundParticles;
        }

        // 3. 解く
        if (_running.Count > 0)
        {
            sendWinds(world);
            ensure(ref _rotations, rotationCount * 4);
            fixed (PhysicsNativeMethods.BoneSimFrame* f = _frames)
            fixed (float* m = _matrices)
            fixed (float* r = _rotations)
                Steps = (int)PhysicsNativeMethods.Physics_BoneSimStep(f, (uint)_running.Count, deltaTime, m, (uint)matrixCount, r, (uint)rotationCount);
            PhysicsNativeMethods.Physics_BoneSimGetStats(out var stats);
            NativeMilliseconds = stats.Milliseconds;
            Contacts = (int)stats.Contacts;
            Teleports = (int)stats.Teleports;
            Workers = (int)stats.Workers;

            // 4. 書く
            foreach (var state in _running)
            {
                var bones = state.Bones;
                for (int k = 0; k < bones.Length; k++)
                {
                    var e = bones[k];
                    ref var t = ref transforms.TryGet(e.Id, out var found);
                    if (!found || !world.IsAlive(e)) { state.Broken = true; continue; }
                    var o = (state.RotationOffset + k) * 4;
                    var q = new Quaternion(_rotations[o], _rotations[o + 1], _rotations[o + 2], _rotations[o + 3]);
                    state.AnimLocal[k] = t.Rotation;
                    state.Written[k] = q;
                    if (t.Rotation == q) continue;
                    t.Rotation = q;
                    t.MarkDirty();
                    BonesWritten++;
                }
                state.HasWritten = true;
            }
        }
        LastMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return BonesWritten;
    }

    // v6.5 BP3 : カメラの錐台 / 位置 (Views があればそれ、無ければ CameraSystem の前のフレームの値)
    private void collectViews()
    {
        _viewCount = 0;
        if (Views is { } views)
        {
            var count = Math.Min(views.Length, 8);
            for (int v = 0; v < count; v++)
            {
                VisualEffectSystem.framePlanes(views[v].ViewProjection, _planes.AsSpan(v * 6, 6));
                _viewPositions[v] = views[v].Position;
            }
            _viewCount = count;
            return;
        }
        if (Cameras is not { } cameras) return;
        var n = Math.Min(Math.Min(cameras.ViewCount, 8), cameras.ViewProjections.Length);
        for (int v = 0; v < n; v++)
        {
            VisualEffectSystem.framePlanes(cameras.ViewProjections[v], _planes.AsSpan(v * 6, 6));
            _viewPositions[v] = cameras.ViewPositions[v];
        }
        _viewCount = n;
    }

    // v6.5 BP3 : 風 (VfxForceField の AffectsBonePhysics)。64 個を超えたら、カメラ (無ければ原点) に近い物から
    private unsafe void sendWinds(World world)
    {
        _windCandidates.Clear();
        var pool = world.GetPool<VfxForceField>();
        if (pool.Count > 0)
        {
            var transforms = world.GetPool<Transform>();
            var eye = _viewCount > 0 ? _viewPositions[0] : Vector3.Zero;
            var entities = pool.Entities;
            var fields = pool.Components;
            for (int i = 0; i < fields.Length; i++)
            {
                ref var f = ref fields[i];
                var e = entities[i];
                if (!f.AffectsBonePhysics || f.Strength == 0 || !world.IsActive(e) || !transforms.Has(e.Id)) continue;
                ref var t = ref transforms.Get(e.Id);
                var m = t.HasMatrix ? t.LocalToWorld : Hierarchy.GetWorldMatrix(world, e);
                Matrix4x4.Decompose(m, out _, out var rotation, out var position);
                var wind = new PhysicsNativeMethods.BoneSimWind
                {
                    Kind = (uint)f.Kind, Shape = (uint)f.Shape, Strength = f.Strength, Radius = f.Radius, Position = position, Falloff = f.Falloff,
                    Rotation = rotation, Size = f.Size, Pull = f.Pull,
                };
                var reach = f.Shape == VfxForceShape.Everywhere ? 0 : f.Shape == VfxForceShape.Sphere ? f.Radius : f.Size.Length() * 0.5f;
                _windCandidates.Add((MathF.Max(0, Vector3.Distance(eye, position) - reach), wind));
            }
            if (_windCandidates.Count > MaxWinds) _windCandidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        }
        var count = Math.Min(_windCandidates.Count, MaxWinds);
        for (int k = 0; k < count; k++) _winds[k] = _windCandidates[k].Wind;
        fixed (PhysicsNativeMethods.BoneSimWind* w = _winds) PhysicsNativeMethods.Physics_BoneSimSetWind(w, (uint)count);
        Winds = count;
    }

    /// <summary>v6.5 BP3 : entity の 画面の外 / 遠いので止めている / 距離の段 / 距離 (確かめ用)</summary>
    public (bool Culled, bool Sleeping, int Lod, float Distance, float LodWeight) GetLod(Entity entity) =>
        _states.TryGetValue(entity, out var state) ? (state.Culled, state.Sleeping, state.Lod, state.Distance, state.LodWeight) : (false, false, 0, 0, 1);

    /// <summary>確かめ / 表示用 : entity の粒 (解いた位置, アニメーションの位置)。無ければ空</summary>
    public unsafe (Vector3 Simulated, Vector3 Animated)[] GetParticles(Entity entity)
    {
        if (!_available || !_states.TryGetValue(entity, out var state) || state.Handle == 0) return Array.Empty<(Vector3, Vector3)>();
        var count = state.ParticleT.Length;
        var buffer = new float[count * 6];
        uint got;
        fixed (float* b = buffer) got = PhysicsNativeMethods.Physics_BoneSimGetParticles(state.Handle, b, (uint)count);
        var result = new (Vector3, Vector3)[got];
        for (int i = 0; i < got; i++)
            result[i] = (new Vector3(buffer[i * 6], buffer[i * 6 + 1], buffer[i * 6 + 2]), new Vector3(buffer[i * 6 + 3], buffer[i * 6 + 4], buffer[i * 6 + 5]));
        return result;
    }

    /// <summary>v6.4 BP2 : 確かめ / 表示用 : entity の当たり (描画の時刻の世界の形。球 : A = B = 中心 / カプセル : 両端 / 平面 : A = 点、B = 表の向き)</summary>
    public unsafe BonePhysicsColliderInfo[] GetColliders(Entity entity)
    {
        if (!_available || !_states.TryGetValue(entity, out var state) || state.Handle == 0 || state.ColliderCount == 0) return Array.Empty<BonePhysicsColliderInfo>();
        var buffer = new float[state.ColliderCount * 8];
        uint got;
        fixed (float* b = buffer) got = PhysicsNativeMethods.Physics_BoneSimGetColliders(state.Handle, b, (uint)state.ColliderCount);
        var result = new BonePhysicsColliderInfo[got];
        for (int i = 0; i < got; i++)
        {
            var o = i * 8;
            var kind = (int)buffer[o + 7];
            result[i] = new BonePhysicsColliderInfo(new Vector3(buffer[o], buffer[o + 1], buffer[o + 2]), new Vector3(buffer[o + 3], buffer[o + 4], buffer[o + 5]),
                                                    buffer[o + 6], (BonePhysicsColliderShape)(kind & 3), (kind >> 2 & 1) != 0,
                                                    (kind >> 3 & 1) != 0, i < state.ColliderIds.Length ? state.ColliderIds[i] : 0);
        }
        return result;
    }

    /// <summary>v6.7 BP5 : 表示用 : entity の粒の親 (GetParticles と同じ順。-1 = 根元)</summary>
    public int[] GetParticleParents(Entity entity) => _states.TryGetValue(entity, out var state) && state.Handle != 0 ? state.ParticleParents : Array.Empty<int>();

    /// <summary>v6.7 BP5 : 表示 / 編集用 : entity の結べた鎖 (根元の骨の名前 / グループ / 粒の番号 (根元 → 毛先))。横の拘束の並び (自動) の順</summary>
    public (string Root, string Group, int[] Particles)[] GetChains(Entity entity) =>
        _states.TryGetValue(entity, out var state) && state.Handle != 0
            ? state.Chains.OrderBy(c => c.Group.Name, StringComparer.Ordinal).ThenBy(c => c.Angle).Select(c => (c.RootName, c.Group.Name, c.Particles)).ToArray()
            : Array.Empty<(string, string, int[])>();

    /// <summary>v6.7 BP5 : 表示用 : entity の横の拘束の組 (粒の番号)</summary>
    public (int A, int B)[] GetLinks(Entity entity) => _states.TryGetValue(entity, out var state) && state.Handle != 0 ? state.LinkPairs : Array.Empty<(int, int)>();

    /// <summary>v6.7 BP5 : 粒をつかむ (エディターで引っ張る)。target が null で離す。つかんだ粒は解くたびに target へ置く (離すと速さが残る)</summary>
    public void SetPin(Entity entity, int particle, Vector3? target)
    {
        if (!_available || !_states.TryGetValue(entity, out var state) || state.Handle == 0) return;
        var t = target ?? Vector3.Zero;
        PhysicsNativeMethods.Physics_BoneSimSetPin(state.Handle, target.HasValue ? particle : -1, t.X, t.Y, t.Z);
    }

    /// <summary>v6.4 BP2 : entity の 当たりの数 / 横の拘束の数 (結んだ後)</summary>
    public (int Colliders, int Links) GetCounts(Entity entity) =>
        _states.TryGetValue(entity, out var state) ? (state.ColliderCount, state.LinkCount) : (0, 0);

    /// <summary>全部のインスタンスを消す (エンジンを閉じる時 / プレビューの世界を消す時)</summary>
    public void Clear()
    {
        foreach (var state in _states.Values) destroy(state);
        _states.Clear();
    }

    // ---------------------------------------------------------------------
    // 結ぶ
    // ---------------------------------------------------------------------
    private bool needsBind(State state, ref BonePhysics bp)
    {
        if (state.Broken) return true;
        var assets = bp.Assets;
        if (assets.Length != state.Assets.Length) return true;
        for (int a = 0; a < assets.Length; a++)
        {
            if (!ReferenceEquals(assets[a], state.Assets[a])) return true;
            if (assets[a] != null && assets[a]!.Version != state.Versions[a]) return true;
        }
        var extras = bp.ExtraColliders ?? Array.Empty<Entity>();
        if (!extras.AsSpan().SequenceEqual(state.Extras)) return true;
        // 結べなかった物は 30 フレームごとに試し直す (骨が後から作られた時のため)
        return state.Handle == 0 && _frame >= state.RetryFrame;
    }

    private static bool valuesChanged(State state, ref BonePhysics bp)
    {
        var assets = bp.Assets;
        for (int a = 0; a < assets.Length; a++)
            if (assets[a] != null && assets[a]!.ValuesVersion != state.ValuesVersions[a]) return true;
        return false;
    }

    private static bool extraValuesChanged(World world, State state)
    {
        for (int k = 0; k < state.Extras.Length; k++)
        {
            var e = state.Extras[k];
            var now = world.IsAlive(e) && world.Has<Collider>(e) ? (world.Get<Collider>(e).Shape, world.Get<Collider>(e).Size, world.Get<Collider>(e).Center) : default;
            if (now != state.ExtraValues[k]) return true;
        }
        return false;
    }

    private static void destroy(State state)
    {
        if (state.Handle != 0) PhysicsNativeMethods.Physics_BoneSimDestroy(state.Handle);
        state.Handle = 0;
    }

    private unsafe void bind(World world, Entity root, ref BonePhysics bp, State state)
    {
        destroy(state);
        state.Broken = false;
        state.NeedsReset = true;
        state.HasWritten = false;
        state.RetryFrame = _frame + 30;
        var assets = bp.Assets;
        state.Assets = (BonePhysicsAsset?[])assets.Clone();
        state.Versions = assets.Select(a => a?.Version ?? 0).ToArray();
        state.ValuesVersions = assets.Select(a => a?.ValuesVersion ?? 0).ToArray();
        state.Extras = (bp.ExtraColliders ?? Array.Empty<Entity>()).ToArray();
        state.ExtraValues = new (ColliderShape, Vector3, Vector3)[state.Extras.Length];
        state.Settings = assets.FirstOrDefault(a => a != null)?.Settings ?? new BonePhysicsSettings();
        state.Chains.Clear();
        state.ColliderCount = 0;
        state.LinkCount = 0;

        // 子の表 (1 回だけ全部の Transform を見る) と、子孫の名前 (幅優先。同じ名前は近い方)
        var transforms = world.GetPool<Transform>();
        var children = new Dictionary<Entity, List<Entity>>();
        {
            var ents = transforms.Entities;
            var comps = transforms.Components;
            for (int i = 0; i < comps.Length; i++)
            {
                var parent = comps[i].Parent;
                if (parent.IsNull) continue;
                if (!children.TryGetValue(parent, out var list)) children[parent] = list = new List<Entity>();
                list.Add(ents[i]);
            }
        }
        var byName = new Dictionary<string, Entity>(StringComparer.Ordinal);
        var names = new List<string>();
        var queue = new Queue<Entity>();
        if (children.TryGetValue(root, out var top)) foreach (var c in top) queue.Enqueue(c);
        var guard = 0;
        while (queue.Count > 0 && guard++ < 100000)
        {
            var e = queue.Dequeue();
            if (world.Has<EntityInfo>(e))
            {
                var name = world.Get<EntityInfo>(e).Name;
                if (byName.TryAdd(name, e)) names.Add(name);
            }
            if (children.TryGetValue(e, out var list)) foreach (var c in list) queue.Enqueue(c);
        }
        state.ByName = byName;

        var warnings = new List<string>();
        var claimed = new HashSet<Entity>();
        var driverIndex = new Dictionary<Entity, int>();
        var drivers = new List<Entity>();
        var particles = new List<PhysicsNativeMethods.BoneSimParticleDesc>();
        var bones = new List<PhysicsNativeMethods.BoneSimBoneDesc>();
        var boneEntities = new List<Entity>();
        var groups = new List<BonePhysicsGroup>();
        var ts = new List<float>();
        var chainCount = 0;
        int driverOf(Entity e)
        {
            if (driverIndex.TryGetValue(e, out var index)) return index;
            index = drivers.Count;
            drivers.Add(e);
            driverIndex.Add(e, index);
            return index;
        }

        // 基準 (慣性 / テレポート / 横の拘束の並び)
        state.ReferenceName = state.Settings.ReferenceBone ?? "";
        var reference = root;
        if (state.ReferenceName.Length > 0)
        {
            if (byName.TryGetValue(state.ReferenceName, out var refBone)) reference = refBone;
            else warnings.Add($"no reference bone '{state.ReferenceName}' (uses the BonePhysics object)");
        }
        state.ReferenceDriver = driverOf(reference);
        Matrix4x4.Invert(Hierarchy.GetWorldMatrix(world, reference), out var referenceInverse);

        foreach (var asset in assets)
        {
            if (asset == null) continue;
            foreach (var chain in asset.Chains)
            {
                if (!chain.Enabled || string.IsNullOrWhiteSpace(chain.Root)) continue;
                var group = asset.GroupOf(chain.Group);
                var roots = matchRoots(chain.Root, byName, names);
                if (roots.Count == 0) { warnings.Add($"no bone '{chain.Root}'"); continue; }
                foreach (var rootBone in roots)
                {
                    var path = chainPath(world, rootBone, chain.End, byName, children);
                    if (path == null) { warnings.Add($"'{chain.End}' is not below '{world.Get<EntityInfo>(rootBone).Name}'"); continue; }
                    if (path.Any(claimed.Contains)) { warnings.Add($"'{world.Get<EntityInfo>(rootBone).Name}' is already in another chain"); continue; }
                    foreach (var b in path) claimed.Add(b);

                    // 粒 : 骨の根元 (path の数) + 最後の骨の先 (1)
                    var parentEntity = transforms.Get(rootBone.Id).Parent;
                    var parentDriver = !parentEntity.IsNull && world.IsAlive(parentEntity) && transforms.Has(parentEntity.Id) ? driverOf(parentEntity) : -1;
                    var first = particles.Count;
                    var count = path.Count + 1;
                    for (int k = 0; k < path.Count; k++)
                    {
                        particles.Add(new PhysicsNativeMethods.BoneSimParticleDesc { Parent = k == 0 ? -1 : first + k - 1, Driver = driverOf(path[k]), Offset = Vector3.Zero });
                        groups.Add(group);
                        ts.Add(k / (float)(count - 1));
                    }
                    var last = path[^1];
                    var lastLocal = transforms.Get(last.Id).Position;
                    Vector3 direction;
                    float length;
                    if (path.Count >= 2 && lastLocal.LengthSquared() > 1e-12f) { direction = Vector3.Normalize(lastLocal); length = lastLocal.Length(); }
                    else
                    {
                        // 骨 1 本の鎖 : 骨の長さが分からないので、親からの向き / TipLength (無ければ 5 cm)
                        var rootLocal = transforms.Get(rootBone.Id).Position;
                        direction = rootLocal.LengthSquared() > 1e-12f ? Vector3.Normalize(rootLocal) : Vector3.UnitY;
                        length = 0.05f;
                    }
                    if (chain.TipLength > 0) length = chain.TipLength;
                    particles.Add(new PhysicsNativeMethods.BoneSimParticleDesc { Parent = first + path.Count - 1, Driver = driverOf(last), Offset = direction * length });
                    groups.Add(group);
                    ts.Add(1);

                    // 骨 (親の骨が先)
                    var firstBone = bones.Count;
                    for (int k = 0; k < path.Count; k++)
                    {
                        bones.Add(new PhysicsNativeMethods.BoneSimBoneDesc
                        {
                            Head = first + k, Tail = first + k + 1, Driver = driverOf(path[k]),
                            ParentBone = k == 0 ? -1 : firstBone + k - 1, ParentDriver = k == 0 ? parentDriver : -1,
                        });
                        boneEntities.Add(path[k]);
                    }
                    state.Chains.Add(new ChainInfo
                    {
                        Asset = asset, Group = group, RootName = world.Get<EntityInfo>(rootBone).Name,
                        Particles = Enumerable.Range(first, count).ToArray(),
                        RootWorld = Vector3.Transform(Hierarchy.GetWorldMatrix(world, rootBone).Translation, referenceInverse),
                    });
                    chainCount++;
                }
            }

            // 当たりの骨 (行列の表に入れる。見つからない骨は注意)
            foreach (var collider in asset.Colliders)
            {
                if (!collider.Enabled) continue;
                if (byName.TryGetValue(collider.Bone, out var bone)) driverOf(bone);
                else warnings.Add($"no bone '{collider.Bone}' for the collider '{(collider.Name.Length > 0 ? collider.Name : collider.Id.ToString())}'");
            }
        }
        // シーンの物の当たり
        foreach (var extra in state.Extras)
        {
            if (!world.IsAlive(extra) || !world.Has<Collider>(extra) || !world.Has<Transform>(extra)) { warnings.Add($"extra collider {extra} has no Collider"); continue; }
            var shape = world.Get<Collider>(extra).Shape;
            if (shape is not (ColliderShape.Sphere or ColliderShape.Capsule)) { warnings.Add($"extra collider '{nameOf(world, extra)}' is {shape} (only Sphere / Capsule)"); continue; }
            driverOf(extra);
        }

        // 横の拘束の並び : 基準から見た根元の向きの角度 (同じアセット / グループの鎖の真ん中から)
        foreach (var set in state.Chains.GroupBy(c => (c.Asset, c.Group)))
        {
            var center = set.Aggregate(Vector3.Zero, (s, c) => s + c.RootWorld) / set.Count();
            foreach (var c in set) c.Angle = MathF.Atan2(c.RootWorld.X - center.X, c.RootWorld.Z - center.Z);
        }

        // 当たりの組のビット (グループの名前ごと。32 を超えたら最後のビットを共有)
        state.GroupBits.Clear();
        foreach (var asset in assets)
            if (asset != null)
                foreach (var g in asset.Groups)
                    if (!state.GroupBits.ContainsKey(g.Name)) state.GroupBits[g.Name] = 1u << Math.Min(state.GroupBits.Count, 31);

        state.Drivers = drivers.ToArray();
        state.DriverIndex = driverIndex;
        state.Bones = boneEntities.ToArray();
        state.Written = new Quaternion[state.Bones.Length];
        state.AnimLocal = new Quaternion[state.Bones.Length];
        state.ParticleGroups = groups.ToArray();
        state.ParticleT = ts.ToArray();
        bp.BoundChains = chainCount;
        bp.BoundParticles = particles.Count;
        bp.BoundBones = boneEntities.Count;
        bp.BindWarning = warnings.Count > 0 ? string.Join("; ", warnings.Distinct()) : null;
        if (bp.BindWarning != null) Console.WriteLine($"[BonePhysics] {nameOf(world, root)} : {bp.BindWarning}");
        if (particles.Count == 0 || drivers.Count == 0) return;

        var p = particles.ToArray();
        var b2 = bones.ToArray();
        state.ParticleParents = p.Select(x => x.Parent).ToArray();   // v6.7 BP5
        fixed (PhysicsNativeMethods.BoneSimParticleDesc* pp = p)
        fixed (PhysicsNativeMethods.BoneSimBoneDesc* bb = b2)
            state.Handle = PhysicsNativeMethods.Physics_BoneSimCreate(pp, (uint)p.Length, bb, (uint)b2.Length, (uint)state.Drivers.Length);
        if (state.Handle == 0) { Console.WriteLine("[BonePhysics] the chains could not be created (bad shape)"); return; }
        sendValues(world, state, ref bp);
    }

    private static string nameOf(World world, Entity e) => world.Has<EntityInfo>(e) ? world.Get<EntityInfo>(e).Name : e.ToString();

    // 粒ごとの値 (グループの値と曲線) / 設定 / 当たり / 横の拘束を送る (作り直さない)
    private static unsafe void sendValues(World world, State state, ref BonePhysics bp)
    {
        var assets = bp.Assets;
        for (int a = 0; a < assets.Length && a < state.ValuesVersions.Length; a++) state.ValuesVersions[a] = assets[a]?.ValuesVersion ?? 0;
        if (state.Handle == 0) return;
        var s = state.Settings = assets.FirstOrDefault(x => x != null)?.Settings ?? state.Settings;
        // 基準の骨が変わった時は結び直す (行列の表が変わる)
        if ((s.ReferenceBone ?? "") != state.ReferenceName) { state.Broken = true; return; }
        var settings = new PhysicsNativeMethods.BoneSimSettings
        {
            Rate = s.Rate, Substeps = (uint)s.Substeps, MaxSteps = (uint)s.MaxStepsPerFrame, PrerollTime = s.PrerollTime, Gravity = s.Gravity,
            ReferenceDriver = state.ReferenceDriver, TeleportDistance = s.TeleportDistance, TeleportAngle = s.TeleportAngle,
            TeleportMode = s.TeleportMode == BonePhysicsTeleportMode.Reset ? 1u : 0u,
        };
        var count = state.ParticleT.Length;
        var values = new PhysicsNativeMethods.BoneSimParticleParams[count];
        for (int i = 0; i < count; i++)
        {
            var g = state.ParticleGroups[i];
            var t = state.ParticleT[i];
            values[i] = new PhysicsNativeMethods.BoneSimParticleParams
            {
                Stiffness = g.Stiffness.Evaluate(t), Bend = g.Bend.Evaluate(t), Stretch = g.Stretch, Damping = g.Damping.Evaluate(t),
                Drag = g.Drag, GravityScale = g.GravityScale, MaxVelocity = g.MaxVelocity, Radius = g.Radius.Evaluate(t),
                LinearInertia = g.LinearInertia, AngularInertia = g.AngularInertia, AngleLimit = g.AngleLimit, Friction = g.Friction,
                ColliderMask = state.GroupBits.TryGetValue(g.Name, out var bit) ? bit : 0x80000000u,
                Flags = g.SegmentCollision ? PhysicsNativeMethods.BoneSimParticleSegmentCollision : 0,
                WindScale = g.WindScale, WindTurbulence = g.WindTurbulence,
            };
        }
        fixed (PhysicsNativeMethods.BoneSimParticleParams* v = values)
            PhysicsNativeMethods.Physics_BoneSimSetParams(state.Handle, &settings, v, (uint)count);
        sendColliders(world, state, ref bp);
        sendLinks(state, ref bp);
    }

    // 当たり : アセットの Colliders (骨の行列のローカル) + ExtraColliders (シーンの物の Collider)
    private static unsafe void sendColliders(World world, State state, ref BonePhysics bp)
    {
        var list = new List<PhysicsNativeMethods.BoneSimColliderDesc>();
        var ids = new List<int>();   // v6.7 BP5 : 表示用 (アセットの当たりの Id)
        foreach (var asset in bp.Assets)
        {
            if (asset == null) continue;
            foreach (var c in asset.Colliders)
            {
                if (!c.Enabled || !state.ByName.TryGetValue(c.Bone, out var bone)) continue;
                // 結んだ後に足した当たりの骨 → 結び直す (行列の表に無い)
                if (!state.DriverIndex.TryGetValue(bone, out var driver)) { state.Broken = true; continue; }
                var mask = 0u;
                if (c.Groups.Count == 0) mask = 0xFFFFFFFFu;
                else foreach (var g in c.Groups) if (state.GroupBits.TryGetValue(g, out var bit)) mask |= bit;
                ids.Add(c.Id);
                list.Add(new PhysicsNativeMethods.BoneSimColliderDesc
                {
                    Driver = driver, Shape = (uint)c.Shape, Flags = c.Inside ? 1u : 0u, GroupMask = mask,
                    Position = c.Position, Rotation = c.RotationQuaternion(), Radius = c.Radius, HalfHeight = c.HalfHeight,
                });
            }
        }
        for (int k = 0; k < state.Extras.Length; k++)
        {
            var e = state.Extras[k];
            if (!world.IsAlive(e) || !world.Has<Collider>(e)) { state.ExtraValues[k] = default; continue; }
            var col = world.Get<Collider>(e);
            state.ExtraValues[k] = (col.Shape, col.Size, col.Center);
            if (col.Shape is not (ColliderShape.Sphere or ColliderShape.Capsule) || !state.DriverIndex.TryGetValue(e, out var driver)) continue;
            ids.Add(0);
            list.Add(new PhysicsNativeMethods.BoneSimColliderDesc
            {
                Driver = driver, Shape = col.Shape == ColliderShape.Capsule ? 1u : 0u, GroupMask = 0xFFFFFFFFu,
                Position = col.Center, Rotation = Quaternion.Identity, Radius = col.Size.X, HalfHeight = col.Shape == ColliderShape.Capsule ? col.Size.Y : 0,
            });
        }
        var array = list.ToArray();
        state.ColliderIds = ids.ToArray();
        fixed (PhysicsNativeMethods.BoneSimColliderDesc* c = array)
            state.ColliderCount = (int)PhysicsNativeMethods.Physics_BoneSimSetColliders(state.Handle, c, (uint)array.Length);
    }

    // 横の拘束
    private static unsafe void sendLinks(State state, ref BonePhysics bp)
    {
        var links = new List<PhysicsNativeMethods.BoneSimLinkDesc>();
        void connect(ChainInfo a, ChainInfo b, BonePhysicsLateral lateral)
        {
            var depth = Math.Min(a.Particles.Length, b.Particles.Length);
            for (int j = 0; j < depth; j++)
            {
                if (j > 0) add(a.Particles[j], b.Particles[j]);   // 根元どうしは動かないので要らない
                if (lateral.Shear && j + 1 < b.Particles.Length) add(a.Particles[j], b.Particles[j + 1]);
            }
            void add(int x, int y) => links.Add(new PhysicsNativeMethods.BoneSimLinkDesc { A = x, B = y, MinRatio = lateral.MinRatio, MaxRatio = lateral.MaxRatio, Stiffness = lateral.Stiffness });
        }
        foreach (var asset in bp.Assets)
        {
            if (asset == null) continue;
            var chains = state.Chains.Where(c => ReferenceEquals(c.Asset, asset)).ToList();
            if (asset.LateralLinks.Count > 0)
            {
                // 手で書いた組だけ
                foreach (var l in asset.LateralLinks)
                {
                    var a = chains.FirstOrDefault(c => c.RootName == l.A);
                    var b = chains.FirstOrDefault(c => c.RootName == l.B);
                    if (a != null && b != null && a != b) connect(a, b, a.Group.Lateral);
                }
                continue;
            }
            foreach (var set in chains.GroupBy(c => c.Group))
            {
                var lateral = set.Key.Lateral;
                if (!lateral.Enabled) continue;
                var ordered = set.OrderBy(c => c.Angle).ToList();
                for (int k = 0; k + 1 < ordered.Count; k++) connect(ordered[k], ordered[k + 1], lateral);
                if (lateral.Loop && ordered.Count >= 3) connect(ordered[^1], ordered[0], lateral);
            }
        }
        var array = links.ToArray();
        state.LinkPairs = array.Select(l => (l.A, l.B)).ToArray();   // v6.7 BP5
        fixed (PhysicsNativeMethods.BoneSimLinkDesc* l = array)
            state.LinkCount = (int)PhysicsNativeMethods.Physics_BoneSimSetLinks(state.Handle, l, (uint)array.Length);
    }

    // 根元の骨 (* ? の型なら合う名前を全部。名前の順)
    private static List<Entity> matchRoots(string pattern, Dictionary<string, Entity> byName, List<string> names)
    {
        var result = new List<Entity>();
        if (pattern.IndexOfAny(new[] { '*', '?' }) < 0)
        {
            if (byName.TryGetValue(pattern, out var e)) result.Add(e);
            return result;
        }
        var regex = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.CultureInvariant);
        foreach (var name in names.Where(n => regex.IsMatch(n)).OrderBy(n => n, StringComparer.Ordinal)) result.Add(byName[name]);
        return result;
    }

    // 根元 → 最後の骨。end が空なら「骨の子 (メッシュの部品でない Transform の子) が 1 つ」の間たどる。見つからなければ null
    private static List<Entity>? chainPath(World world, Entity rootBone, string end, Dictionary<string, Entity> byName, Dictionary<Entity, List<Entity>> children)
    {
        var path = new List<Entity> { rootBone };
        if (!string.IsNullOrEmpty(end))
        {
            if (!byName.TryGetValue(end, out var endBone)) return null;
            var reversed = new List<Entity>();
            var transforms = world.GetPool<Transform>();
            for (var cur = endBone; !cur.IsNull && reversed.Count < 256; cur = transforms.Has(cur.Id) ? transforms.Get(cur.Id).Parent : Entity.Null)
            {
                reversed.Add(cur);
                if (cur == rootBone) { reversed.Reverse(); return reversed; }
            }
            return null;
        }
        var current = rootBone;
        for (int guard = 0; guard < 256; guard++)
        {
            if (!children.TryGetValue(current, out var list)) break;
            Entity next = Entity.Null;
            var found = 0;
            foreach (var c in list)
            {
                if (world.Has<MeshRenderer>(c)) continue;   // 骨に付けたメッシュの部品は骨ではない
                next = c;
                found++;
            }
            if (found != 1) break;
            path.Add(next);
            current = next;
        }
        return path;
    }

    private static void ensure(ref float[] array, int length)
    {
        if (array.Length < length) Array.Resize(ref array, Math.Max(length, array.Length * 2));
    }
}

/// <summary>v6.4 BP2 : 揺れものの当たりの世界の形 (確かめ / 表示用)。球 : A = B = 中心 / カプセル : 両端の中心 / 平面 : A = 点、B = 表の向き</summary>
public readonly record struct BonePhysicsColliderInfo(Vector3 A, Vector3 B, float Radius, BonePhysicsColliderShape Shape, bool Inside,
                                                     bool Touched = false, int ColliderId = 0);   // v6.7 BP5 : 前の Step で押し出した / アセットの当たりの Id (0 = ExtraColliders)
