using System.Diagnostics;
using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v7.4 : Attachment の System (エンジンが持つ。揺れもの (Bone Physics) の後、LateUpdate の前。編集中も動く)
//   1. 付ける先を決める : Target (Bone が空) か、Target の子孫の Bone の名前の物。
//      Target / Bone が変わった時、付けていた物が消えた時だけ探し直す (子の表は探す時だけ 1 回作る)
//   2. 付ける先のワールドの行列 (このフレームで計算済みの物) × ずれ → 自分のワールドの位置 / 回転 →
//      自分の親から見た値にして Transform に書く (変わった時だけ)。
//   書いた物があれば、エンジンが行列を計算し直す (UpdateAgain。子の物も付いてくる)
//   ※付けた物どうしを繋いだ時 (A を B に付け、B を C に付ける) は、並びによって 1 フレーム遅れることがある
// ==========================================================================
internal sealed class AttachmentSystem
{
    public int AttachmentCount { get; private set; }
    public int AttachedCount { get; private set; }
    public int Written { get; private set; }
    public double LastMilliseconds { get; private set; }

    /// <summary>付ける先を合わせる。戻り値 = Transform を書いた数 (0 なら行列を計算し直さなくてよい)</summary>
    public int Update(World world)
    {
        AttachmentCount = 0;
        AttachedCount = 0;
        Written = 0;
        var pool = world.GetPool<Attachment>();
        if (pool.Count == 0) { LastMilliseconds = 0; return 0; }
        var start = Stopwatch.GetTimestamp();
        var transforms = world.GetPool<Transform>();
        Dictionary<Entity, List<Entity>>? children = null;   // 探す時だけ作る (このフレームの中で使い回す)
        var entities = pool.Entities;
        var components = pool.Components;
        for (int i = 0; i < components.Length; i++)
        {
            ref var a = ref components[i];
            var self = entities[i];
            AttachmentCount++;
            if (!world.IsActive(self)) continue;   // 無効な物は動かさない
            var target = Resolve(world, ref a, () => children ??= childTable(world));
            if (target.IsNull) continue;
            if (!transforms.Has(self.Id) || !transforms.Has(target.Id)) { a._status = AttachmentStatus.NoTransform; continue; }
            AttachedCount++;
            if (!a.FollowPosition && !a.FollowRotation) continue;
            ref var t = ref transforms.Get(target.Id);
            if (!t.HasMatrix) continue;   // まだ一度も計算していない (次のフレーム)
            ref var me = ref transforms.Get(self.Id);
            var targetMatrix = t.LocalToWorld;
            var targetRotation = RotationOf(targetMatrix);
            // 自分の親 (いれば) から見た値にする
            var parent = me.Parent;
            var hasParent = !parent.IsNull && parent != self && world.IsAlive(parent) && transforms.Has(parent.Id);
            Matrix4x4 parentInverse = Matrix4x4.Identity;
            var parentRotation = Quaternion.Identity;
            if (hasParent)
            {
                ref readonly var p = ref transforms.Get(parent.Id);
                if (!p.HasMatrix || !Matrix4x4.Invert(p.LocalToWorld, out parentInverse)) continue;
                parentRotation = RotationOf(p.LocalToWorld);
            }
            var changed = false;
            if (a.FollowPosition)
            {
                var world_ = Vector3.Transform(a.PositionOffset, targetMatrix);
                var local = hasParent ? Vector3.Transform(world_, parentInverse) : world_;
                if (me.Position != local) { me.Position = local; changed = true; }
            }
            if (a.FollowRotation)
            {
                var worldRotation = Quaternion.Concatenate(Quaternion.Normalize(a.RotationOffset), targetRotation);
                var local = Quaternion.Normalize(hasParent ? Quaternion.Concatenate(worldRotation, Quaternion.Inverse(parentRotation)) : worldRotation);
                if (me.Rotation != local) { me.Rotation = local; changed = true; }
            }
            if (!changed) continue;
            me.MarkDirty();
            Written++;
        }
        LastMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return Written;
    }

    /// <summary>付ける先 (無ければ Entity.Null。状態も書く)。children : 子の表 (null なら作る)</summary>
    internal static Entity Resolve(World world, ref Attachment a, Func<Dictionary<Entity, List<Entity>>>? children)
    {
        var target = a.Target.Entity;
        if (target.IsNull || (a.Target.World != null && !ReferenceEquals(a.Target.World, world)) || !world.IsAlive(target))
        {
            a._status = AttachmentStatus.NoTarget;
            a._bound = Entity.Null;
            return Entity.Null;
        }
        var bone = a.Bone ?? "";
        // 前に探した結果が使えるか (Target / Bone が同じで、付けていた物が生きている)
        if (a._boundTarget == target && string.Equals(a._boundBone ?? "", bone, StringComparison.Ordinal) && !a._bound.IsNull && world.IsAlive(a._bound))
        {
            a._status = AttachmentStatus.Attached;
            return a._bound;
        }
        a._boundTarget = target;
        a._boundBone = bone;
        a._bound = bone.Length == 0 ? target : find(world, target, bone, children?.Invoke() ?? childTable(world));
        a._status = a._bound.IsNull ? AttachmentStatus.BoneNotFound : AttachmentStatus.Attached;
        return a._bound;
    }

    // 子孫から名前の物を探す (幅優先。自分自身も見る)
    private static Entity find(World world, Entity root, string name, Dictionary<Entity, List<Entity>> children)
    {
        var queue = new Queue<Entity>();
        queue.Enqueue(root);
        var guard = 0;
        while (queue.Count > 0 && guard++ < 1000000)
        {
            var e = queue.Dequeue();
            if (world.Has<EntityInfo>(e) && world.Get<EntityInfo>(e).Name == name) return e;
            if (children.TryGetValue(e, out var list)) foreach (var c in list) queue.Enqueue(c);
        }
        return Entity.Null;
    }

    // 親 → 子の表 (Transform の Parent から 1 回で作る。以前の Hierarchy.GetChildren を何度も呼ぶ形は、物の数の 2 乗になる)
    private static Dictionary<Entity, List<Entity>> childTable(World world)
    {
        var table = new Dictionary<Entity, List<Entity>>();
        var transforms = world.GetPool<Transform>();
        var entities = transforms.Entities;
        var components = transforms.Components;
        for (int i = 0; i < components.Length; i++)
        {
            var parent = components[i].Parent;
            if (parent.IsNull) continue;
            if (!table.TryGetValue(parent, out var list)) table[parent] = list = new List<Entity>();
            list.Add(entities[i]);
        }
        return table;
    }

    /// <summary>行列の回転 (大きさを除く。歪んだ行列は軸を正規化して)</summary>
    internal static Quaternion RotationOf(in Matrix4x4 m)
    {
        if (Matrix4x4.Decompose(m, out _, out var rotation, out _)) return Quaternion.Normalize(rotation);
        var x = new Vector3(m.M11, m.M12, m.M13); var y = new Vector3(m.M21, m.M22, m.M23); var z = new Vector3(m.M31, m.M32, m.M33);
        if (x.LengthSquared() < 1e-24f || y.LengthSquared() < 1e-24f || z.LengthSquared() < 1e-24f) return Quaternion.Identity;
        x = Vector3.Normalize(x); y = Vector3.Normalize(y); z = Vector3.Normalize(z);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
    }
}
