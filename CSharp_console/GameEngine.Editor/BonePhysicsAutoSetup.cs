using System.Numerics;
using GameEngine.Fbx;

namespace GameEngine.Editor;

// ==========================================================================
// v6.7 BP5 : 揺れものの自動の準備 (Bone Physics Editor の Auto Setup)
//   1. 鎖   : 名前に Hair / Skirt / Ribbon (と似た言葉) を含む骨で、親がその言葉を含まない物を根元にする (グループが無ければプリセットから足す)
//   2. 当たり : 体の骨 (Hips / Spine / Chest / Head / 脚 / 腕 …) に、子の骨へ向かうカプセル (頭は球)。
//              スキンのモデルがあれば、その骨が一番重い頂点を包む大きさ (FitCapsule)。無ければ骨の長さからの目安
//   どちらも、すでにある鎖 (同じ根元に合う物) / その骨の当たりは足さない (何度押しても増えない)
// ==========================================================================
public static class BonePhysicsAutoSetup
{
    public sealed class Result
    {
        public int HairChains, SkirtChains, RibbonChains, OtherChains;
        public int Colliders, FittedColliders;
        public List<string> Notes = new();
        public int Chains => HairChains + SkirtChains + RibbonChains + OtherChains;
        public override string ToString() =>
            $"{Chains} chains (hair {HairChains} / skirt {SkirtChains} / ribbon {RibbonChains}), {Colliders} colliders ({FittedColliders} fitted to the skin)";
    }

    // グループ : 名前の言葉 (小文字で含む)
    private static readonly (string Group, string[] Words)[] ChainWords =
    {
        ("Hair", new[] { "hair", "bang", "ponytail", "twintail", "braid", "髪" }),
        ("Skirt", new[] { "skirt", "スカート" }),
        ("Ribbon", new[] { "ribbon", "ribon", "tie", "リボン" }),
    };

    // 体の骨の種類 : 言葉 (小文字で含む) と、当たりの半径の目安 (m。スキンが無い時)
    private enum Body { Hips, Spine, Chest, Neck, Head, UpperLeg, LowerLeg, UpperArm, LowerArm }
    private static readonly (Body Kind, string[] Words, string[] Not, float Radius)[] BodyWords =
    {
        (Body.Hips,     new[] { "hips", "pelvis" }, Array.Empty<string>(), 0.10f),
        (Body.Chest,    new[] { "chest", "upperchest", "spine2" }, Array.Empty<string>(), 0.13f),
        (Body.Spine,    new[] { "spine", "torso" }, new[] { "spine2" }, 0.12f),
        (Body.Neck,     new[] { "neck" }, Array.Empty<string>(), 0.05f),
        (Body.Head,     new[] { "head" }, new[] { "headtop", "head_end", "headend" }, 0.11f),
        (Body.UpperLeg, new[] { "upleg", "upperleg", "thigh" }, Array.Empty<string>(), 0.08f),
        (Body.LowerLeg, new[] { "lowerleg", "calf", "shin", "knee" }, Array.Empty<string>(), 0.06f),
        (Body.UpperArm, new[] { "upperarm" }, new[] { "forearm" }, 0.05f),
        (Body.LowerArm, new[] { "forearm", "lowerarm", "elbow" }, Array.Empty<string>(), 0.04f),
    };

    private static bool hasWord(string name, string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static Body? bodyKind(string name)
    {
        var lower = name.ToLowerInvariant();
        foreach (var (kind, words, not, _) in BodyWords)
            if (hasWord(lower, words) && !hasWord(lower, not)) return kind;
        // 「Leg」だけ (LeftLeg / RightLeg / Leg_L) は膝から下。UpLeg は上で拾っている
        if (lower.Contains("leg") && !lower.Contains("up")) return Body.LowerLeg;
        if ((lower.EndsWith("arm") || lower.Contains("arm_") || lower.Contains("arm.")) && !lower.Contains("fore")) return Body.UpperArm;
        return null;
    }

    private static float defaultRadius(Body kind) => BodyWords.First(b => b.Kind == kind).Radius;

    /// <summary>world の bones (骨のエンティティ) から鎖と体の当たりを足す。skin = 骨の名前 → その骨の空間の頂点 (無ければ null = 長さの目安)</summary>
    public static Result Run(BonePhysicsAsset asset, World world, IReadOnlyList<Entity> bones, IReadOnlyDictionary<string, List<Vector3>>? skin = null)
    {
        var result = new Result();
        var boneSet = bones.ToHashSet();
        string nameOf(Entity e) => world.Get<EntityInfo>(e).Name;
        Entity parentOf(Entity e) => world.Get<Transform>(e).Parent;
        List<Entity> childrenOf(Entity e) => Hierarchy.GetChildren(world, e).Where(boneSet.Contains).ToList();

        // ---------- 1. 鎖 ----------
        var chainBones = new HashSet<Entity>();
        var chainRoots = new HashSet<Entity>();
        foreach (var (group, words) in ChainWords)
        {
            var roots = bones.Where(b => hasWord(nameOf(b), words) && !(boneSet.Contains(parentOf(b)) && hasWord(nameOf(parentOf(b)), words)))
                             .OrderBy(nameOf, StringComparer.Ordinal).ToList();
            if (roots.Count == 0) continue;
            if (asset.Groups.All(g => g.Name != group))
                asset.Groups.Add(group switch { "Hair" => BonePhysicsGroup.Hair(), "Skirt" => BonePhysicsGroup.Skirt(), _ => BonePhysicsGroup.Ribbon() });
            foreach (var root in roots)
            {
                // この鎖の骨 (言葉を含む子孫) は体の当たりにしない
                var stack = new Stack<Entity>();
                stack.Push(root);
                chainRoots.Add(root);
                while (stack.Count > 0) { var e = stack.Pop(); chainBones.Add(e); foreach (var c in childrenOf(e)) if (hasWord(nameOf(c), words)) stack.Push(c); }
                var name = nameOf(root);
                if (asset.Chains.Any(c => matches(c.Root, name))) continue;
                asset.Chains.Add(new BonePhysicsChain { Root = name, Group = group });
                switch (group) { case "Hair": result.HairChains++; break; case "Skirt": result.SkirtChains++; break; default: result.RibbonChains++; break; }
            }
        }

        // ---------- 2. 体の当たり ----------
        var nextId = asset.Colliders.Count == 0 ? 1 : asset.Colliders.Max(c => c.Id) + 1;
        // v7.0 BP6 : 当たりが鎖の骨 (根元を含む) を飲み込まないように半径を縮める。スキンから測ると、腰のカプセルがスカートの肉 (腰の重み) まで
        //   包んでスカートの根元の次の骨が 11 cm 中に入り、押し出された粒で骨が 3.5 倍に伸びた (Girl)。鎖の粒の太さ + 1 cm の隙間を空ける
        //   根元の骨は動かないので見ない (髪の根元は頭の中にあるのが普通)
        var chainPoints = chainBones.Where(b => !chainRoots.Contains(b)).Select(b => Hierarchy.GetWorldMatrix(world, b).Translation).ToList();
        void shrinkAroundChains(BonePhysicsCollider collider, Entity bone)
        {
            if (chainPoints.Count == 0 || collider.Inside) return;
            if (!Matrix4x4.Invert(Hierarchy.GetWorldMatrix(world, bone), out var toLocal)) return;
            var axis = Vector3.Transform(Vector3.UnitY, collider.RotationQuaternion());
            var nearest = float.MaxValue;
            foreach (var p in chainPoints)
            {
                var local = Vector3.Transform(p, toLocal);
                var h = collider.Shape == BonePhysicsColliderShape.Capsule ? collider.HalfHeight : 0;
                var t = Math.Clamp(Vector3.Dot(local - collider.Position, axis), -h, h);
                nearest = Math.Min(nearest, Vector3.Distance(local, collider.Position + axis * t));
            }
            const float gap = 0.04f;   // 鎖の粒の太さ (スカート 3 cm) + 1 cm
            var limit = Math.Max(0.02f, nearest - gap);
            if (collider.Radius <= limit) return;
            result.Notes.Add($"{collider.Name} : radius {collider.Radius * 100:F1} -> {limit * 100:F1} cm (a chain bone was {Math.Max(0, collider.Radius - nearest) * 100:F1} cm inside)");
            collider.Radius = limit;
        }
        foreach (var bone in bones)
        {
            if (chainBones.Contains(bone)) continue;
            var name = nameOf(bone);
            if (bodyKind(name) is not { } kind) continue;
            if (asset.Colliders.Any(c => c.Bone == name)) continue;
            // 子の骨 (体の骨を先に。無ければ一番遠い子)
            var children = childrenOf(bone).Where(c => !chainBones.Contains(c)).ToList();
            var child = children.FirstOrDefault(c => bodyKind(nameOf(c)) != null && kind != Body.Hips);
            if (child.IsNull) child = children.OrderByDescending(c => world.Get<Transform>(c).Position.LengthSquared()).FirstOrDefault();
            var tip = child.IsNull ? Vector3.Zero : world.Get<Transform>(child).Position;
            var collider = new BonePhysicsCollider { Id = nextId++, Name = name, Bone = name };
            Vector3? from = null;   // 骨の根元以外から伸ばす時の始まり (腰 : 左の脚 → 右の脚)
            if (kind == Body.Hips)
            {
                // 腰 : 左右の脚の付け根を結ぶ横のカプセル (スカートを押す)。脚が無ければ骨の長さの目安
                var legs = children.Where(c => bodyKind(nameOf(c)) == Body.UpperLeg).Select(c => world.Get<Transform>(c).Position).ToList();
                if (legs.Count >= 2) { from = legs[0]; tip = legs[1]; }
            }
            if (skin != null && skin.TryGetValue(name, out var points) && points.Count >= 8 && FitCapsule(points, tip - (from ?? Vector3.Zero)) is { } fit)
            {
                collider.Shape = fit.HalfHeight < 1e-4f ? BonePhysicsColliderShape.Sphere : BonePhysicsColliderShape.Capsule;
                collider.Position = fit.Center;
                collider.Rotation = EulerFromUp(fit.Axis);
                collider.Radius = fit.Radius;
                collider.HalfHeight = fit.HalfHeight;
                result.FittedColliders++;
            }
            else
            {
                var radius = defaultRadius(kind);
                var start = from ?? Vector3.Zero;
                var length = (tip - start).Length();
                if (kind == Body.Head || length < 1e-3f)
                {
                    // 頭 : 骨の先 (無ければ上) の真ん中の球
                    collider.Shape = BonePhysicsColliderShape.Sphere;
                    collider.Position = length > 1e-3f ? tip * 0.5f : new Vector3(0, radius, 0);
                    collider.Radius = Math.Max(radius, length * 0.5f);
                }
                else
                {
                    collider.Shape = BonePhysicsColliderShape.Capsule;
                    collider.Position = (start + tip) * 0.5f;
                    collider.Rotation = EulerFromUp((tip - start) / length);
                    collider.Radius = radius;
                    collider.HalfHeight = Math.Max(0, length * 0.5f - radius * 0.5f);
                }
            }
            shrinkAroundChains(collider, bone);
            asset.Colliders.Add(collider);
            result.Colliders++;
        }
        if (result.Chains == 0) result.Notes.Add("No bone names with Hair / Skirt / Ribbon were found (add chains by name).");
        if (result.Colliders == 0) result.Notes.Add("No body bones (Hips / Spine / Head / legs / arms) were found.");
        return result;
    }

    private static bool matches(string pattern, string name)
    {
        if (pattern.IndexOfAny(new[] { '*', '?' }) < 0) return pattern == name;
        return System.Text.RegularExpressions.Regex.IsMatch(name, "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$");
    }

    /// <summary>カプセルの軸 (Y) が dir を向く回転 (度のオイラー角。BonePhysicsCollider.Rotation の形)</summary>
    public static Vector3 EulerFromUp(Vector3 dir)
    {
        if (dir.LengthSquared() < 1e-12f) return Vector3.Zero;
        dir = Vector3.Normalize(dir);
        var axis = Vector3.Cross(Vector3.UnitY, dir);
        var q = axis.LengthSquared() < 1e-12f
            ? (dir.Y > 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI))
            : Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(dir.Y, -1, 1)));
        return EulerDegrees(q);
    }

    /// <summary>回転 → 度のオイラー角 (CreateFromYawPitchRoll(yaw = Y, pitch = X, roll = Z) の逆)</summary>
    public static Vector3 EulerDegrees(Quaternion q)
    {
        var sinPitch = 2.0f * (q.W * q.X - q.Y * q.Z);
        var pitch = MathF.Abs(sinPitch) >= 1.0f ? MathF.CopySign(MathF.PI / 2, sinPitch) : MathF.Asin(sinPitch);
        var yaw = MathF.Atan2(2.0f * (q.W * q.Y + q.X * q.Z), 1.0f - 2.0f * (q.X * q.X + q.Y * q.Y));
        var roll = MathF.Atan2(2.0f * (q.W * q.Z + q.X * q.Y), 1.0f - 2.0f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch, yaw, roll) * (180 / MathF.PI);
    }

    /// <summary>点 (骨の空間) を包むカプセル。軸は 骨の根元 → tip (子の骨の位置。0 なら点の広がりの向き)。
    /// 軸の向きの範囲は点の 5〜95 %、半径は軸からの距離の 90 % (ただし距離の中央値の 1.3 倍まで)。点が足りなければ null</summary>
    public static (Vector3 Center, Vector3 Axis, float Radius, float HalfHeight)? FitCapsule(IReadOnlyList<Vector3> points, Vector3 tip)
    {
        if (points.Count < 4) return null;
        var mean = points.Aggregate(Vector3.Zero, (s, p) => s + p) / points.Count;
        Vector3 axis;
        if (tip.LengthSquared() > 1e-8f) axis = Vector3.Normalize(tip);
        else
        {
            // 一番広がっている向き (共分散の主軸。べき乗法)
            var v = Vector3.UnitY;
            for (int k = 0; k < 16; k++)
            {
                var next = Vector3.Zero;
                foreach (var p in points) { var d = p - mean; next += d * Vector3.Dot(d, v); }
                if (next.LengthSquared() < 1e-12f) break;
                v = Vector3.Normalize(next);
            }
            axis = v;
        }
        // 軸の向きの範囲 (外れた点を除く)
        var t = points.Select(p => Vector3.Dot(p - mean, axis)).OrderBy(x => x).ToArray();
        var lo = t[(int)(t.Length * 0.05f)];
        var hi = t[Math.Min(t.Length - 1, (int)(t.Length * 0.95f))];
        var half = (hi - lo) * 0.5f;
        var center = mean + axis * ((lo + hi) * 0.5f);
        // 半径 : 線分からの距離の 92 % 目 (ただし中央値の 1.3 倍まで = 外れた点で太らない)
        var dist = points.Select(p => SegmentDistance(p, center, axis, half)).OrderBy(x => x).ToArray();
        var median = dist[dist.Length / 2];
        var radius = dist[Math.Min(dist.Length - 1, (int)MathF.Ceiling(dist.Length * 0.92f))];   // 90 % より少し多め (境目で落ちない)
        radius = Math.Max(0.005f, Math.Min(radius, median * 1.3f));
        return (center, axis, radius, half);
    }

    /// <summary>点から カプセルの軸の線分 (center ± axis × halfHeight) までの距離</summary>
    public static float SegmentDistance(Vector3 p, Vector3 center, Vector3 axis, float halfHeight)
    {
        var t = Math.Clamp(Vector3.Dot(p - center, axis), -halfHeight, halfHeight);
        return Vector3.Distance(p, center + axis * t);
    }

    /// <summary>カプセル (FitCapsule の結果) が点を包む割合 (0〜1)</summary>
    public static float Containment(IReadOnlyList<Vector3> points, Vector3 center, Vector3 axis, float radius, float halfHeight)
    {
        if (points.Count == 0) return 0;
        var inside = points.Count(p => SegmentDistance(p, center, axis, halfHeight) <= radius * 1.0001f);
        return inside / (float)points.Count;
    }

    /// <summary>スキンのモデル (.mod.fbx) から、骨の名前 → その骨が一番重い (0.5 以上) 頂点 (骨の空間) を集める。読めなければ空</summary>
    public static Dictionary<string, List<Vector3>> CollectSkin(AssetManager assets, AssetDatabase database, string modelPath)
    {
        var result = new Dictionary<string, List<Vector3>>(StringComparer.Ordinal);
        FbxAsset fbx;
        try { fbx = assets.LoadFbx(modelPath); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException) { Console.WriteLine($"[BonePhysics] {ex.Message}"); return result; }
        if (!fbx.IsValid || fbx.Scene is not { } scene) return result;
        foreach (var node in scene.OfKind("Model", "Mesh"))
        {
            FbxModelData data;
            try { data = FbxModelImporter.Import(scene, database.FullPath(modelPath), onlyNode: node.Name); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) { Console.WriteLine($"[BonePhysics] {ex.Message}"); continue; }
            if (!data.HasSkin) continue;
            for (int v = 0; v < data.Positions.Count && v < data.SkinIndices.Count; v++)
            {
                var (i0, i1, i2, i3) = data.SkinIndices[v];
                var w = data.SkinWeights[v];
                var best = w.X; int bone = i0;
                if (w.Y > best) { best = w.Y; bone = i1; }
                if (w.Z > best) { best = w.Z; bone = i2; }
                if (w.W > best) { best = w.W; bone = i3; }
                if (best < 0.5f || bone >= data.SkinBones.Count) continue;
                var name = data.SkinBones[bone];
                if (!result.TryGetValue(name, out var list)) result[name] = list = new List<Vector3>();
                list.Add(Vector3.Transform(data.Positions[v], data.SkinInverseBind[bone]));
            }
        }
        return result;
    }
}
