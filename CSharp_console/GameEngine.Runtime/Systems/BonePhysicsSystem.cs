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
// ==========================================================================
internal sealed class BonePhysicsSystem
{
    private sealed class State
    {
        public uint Handle;
        public BonePhysicsAsset?[] Assets = Array.Empty<BonePhysicsAsset?>();
        public int[] Versions = Array.Empty<int>();
        public int[] ValuesVersions = Array.Empty<int>();
        public Entity[] Drivers = Array.Empty<Entity>();
        public Entity[] Bones = Array.Empty<Entity>();
        public Quaternion[] Written = Array.Empty<Quaternion>();
        public Quaternion[] AnimLocal = Array.Empty<Quaternion>();
        public BonePhysicsGroup[] ParticleGroups = Array.Empty<BonePhysicsGroup>();
        public float[] ParticleT = Array.Empty<float>();
        public BonePhysicsSettings Settings = new();
        public bool HasWritten;
        public bool NeedsReset = true;
        public bool WasRunning;
        public bool Broken;          // 骨が消えた (次のフレームで結び直す)
        public int  RetryFrame;      // 結べなかった時、次に試すフレーム
        public int  RotationOffset;
    }

    public int InstanceCount { get; private set; }
    public int ParticleCount { get; private set; }
    public int BonesWritten { get; private set; }
    public int Steps { get; private set; }
    public int Rebinds { get; private set; }
    public double LastMilliseconds { get; private set; }
    public double NativeMilliseconds { get; private set; }

    private readonly bool _available;
    private readonly Dictionary<Entity, State> _states = new();
    private readonly List<State> _running = new();
    private readonly List<Entity> _remove = new();
    private float[] _matrices = new float[12 * 256];
    private float[] _rotations = new float[4 * 256];
    private PhysicsNativeMethods.BoneSimFrame[] _frames = new PhysicsNativeMethods.BoneSimFrame[16];
    private int _frame;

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
        InstanceCount = 0; ParticleCount = 0; BonesWritten = 0; Steps = 0; Rebinds = 0; NativeMilliseconds = 0;
        var pool = world.GetPool<BonePhysics>();
        if (pool.Count == 0 && _states.Count == 0) { LastMilliseconds = 0; return 0; }

        // 1. 外された / 消えた物
        _remove.Clear();
        foreach (var (e, _) in _states) if (!world.IsAlive(e) || !pool.Has(e.Id)) _remove.Add(e);
        foreach (var e in _remove) { destroy(_states[e]); _states.Remove(e); }
        if (!_available) { LastMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds; return 0; }

        // 2. 結ぶ / 集める
        _running.Clear();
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
            if (valuesChanged(state, ref bp)) sendValues(state, ref bp);

            var flags = 0u;
            if (state.NeedsReset || bp.ResetRequested) flags |= PhysicsNativeMethods.BoneSimFlagReset;
            state.NeedsReset = false;
            bp.ResetRequested = false;
            state.WasRunning = true;

            // 行列
            var drivers = state.Drivers;
            ensure(ref _matrices, (matrixCount + drivers.Length) * 12);
            for (int d = 0; d < drivers.Length; d++)
            {
                var e = drivers[d];
                Matrix4x4 m;
                if (world.IsAlive(e) && transforms.Has(e.Id))
                {
                    ref var t = ref transforms.Get(e.Id);
                    m = t.HasMatrix ? t.LocalToWorld : Hierarchy.GetWorldMatrix(world, e);
                }
                else { m = Matrix4x4.Identity; state.Broken = true; }
                var o = (matrixCount + d) * 12;
                _matrices[o]     = m.M11; _matrices[o + 1]  = m.M12; _matrices[o + 2]  = m.M13;
                _matrices[o + 3] = m.M21; _matrices[o + 4]  = m.M22; _matrices[o + 5]  = m.M23;
                _matrices[o + 6] = m.M31; _matrices[o + 7]  = m.M32; _matrices[o + 8]  = m.M33;
                _matrices[o + 9] = m.M41; _matrices[o + 10] = m.M42; _matrices[o + 11] = m.M43;
            }
            if (_running.Count >= _frames.Length) Array.Resize(ref _frames, _frames.Length * 2);
            _frames[_running.Count] = new PhysicsNativeMethods.BoneSimFrame
            {
                Handle = state.Handle, Flags = flags, Weight = Math.Clamp(bp.Weight, 0, 1),
                MatrixOffset = (uint)matrixCount, RotationOffset = (uint)rotationCount,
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
            ensure(ref _rotations, rotationCount * 4);
            fixed (PhysicsNativeMethods.BoneSimFrame* f = _frames)
            fixed (float* m = _matrices)
            fixed (float* r = _rotations)
                Steps = (int)PhysicsNativeMethods.Physics_BoneSimStep(f, (uint)_running.Count, deltaTime, m, (uint)matrixCount, r, (uint)rotationCount);
            PhysicsNativeMethods.Physics_BoneSimGetStats(out var stats);
            NativeMilliseconds = stats.Milliseconds;

            // 4. 書く
            foreach (var state in _running)
            {
                var bones = state.Bones;
                for (int k = 0; k < bones.Length; k++)
                {
                    var e = bones[k];
                    if (!world.IsAlive(e) || !transforms.Has(e.Id)) { state.Broken = true; continue; }
                    var o = (state.RotationOffset + k) * 4;
                    var q = new Quaternion(_rotations[o], _rotations[o + 1], _rotations[o + 2], _rotations[o + 3]);
                    ref var t = ref transforms.Get(e.Id);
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
        state.Settings = assets.FirstOrDefault(a => a != null)?.Settings ?? new BonePhysicsSettings();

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
                    chainCount++;
                }
            }
        }

        state.Drivers = drivers.ToArray();
        state.Bones = boneEntities.ToArray();
        state.Written = new Quaternion[state.Bones.Length];
        state.AnimLocal = new Quaternion[state.Bones.Length];
        state.ParticleGroups = groups.ToArray();
        state.ParticleT = ts.ToArray();
        bp.BoundChains = chainCount;
        bp.BoundParticles = particles.Count;
        bp.BoundBones = boneEntities.Count;
        bp.BindWarning = warnings.Count > 0 ? string.Join("; ", warnings.Distinct()) : null;
        if (bp.BindWarning != null) Console.WriteLine($"[BonePhysics] {world.Get<EntityInfo>(root).Name} : {bp.BindWarning}");
        if (particles.Count == 0 || drivers.Count == 0) return;

        var p = particles.ToArray();
        var b2 = bones.ToArray();
        fixed (PhysicsNativeMethods.BoneSimParticleDesc* pp = p)
        fixed (PhysicsNativeMethods.BoneSimBoneDesc* bb = b2)
            state.Handle = PhysicsNativeMethods.Physics_BoneSimCreate(pp, (uint)p.Length, bb, (uint)b2.Length, (uint)state.Drivers.Length);
        if (state.Handle == 0) { Console.WriteLine("[BonePhysics] the chains could not be created (bad shape)"); return; }
        sendValues(state, ref bp);
    }

    // 粒ごとの値 (グループの値と曲線) と設定を送る (作り直さない)
    private static unsafe void sendValues(State state, ref BonePhysics bp)
    {
        var assets = bp.Assets;
        for (int a = 0; a < assets.Length && a < state.ValuesVersions.Length; a++) state.ValuesVersions[a] = assets[a]?.ValuesVersion ?? 0;
        if (state.Handle == 0) return;
        var s = state.Settings = assets.FirstOrDefault(x => x != null)?.Settings ?? state.Settings;
        var settings = new PhysicsNativeMethods.BoneSimSettings
        {
            Rate = s.Rate, Substeps = (uint)s.Substeps, MaxSteps = (uint)s.MaxStepsPerFrame, PrerollTime = s.PrerollTime, Gravity = s.Gravity,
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
            };
        }
        fixed (PhysicsNativeMethods.BoneSimParticleParams* v = values)
            PhysicsNativeMethods.Physics_BoneSimSetParams(state.Handle, &settings, v, (uint)count);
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
