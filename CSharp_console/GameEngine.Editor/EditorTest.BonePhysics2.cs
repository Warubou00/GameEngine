using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// エディターの確認 (v6.4 BP2) : 揺れものの 当たり / 線分の当たり / 内側 / 平面 / 角度の制限 / 横の拘束 / 慣性 / テレポート /
//   シーンの物の当たり (ExtraColliders) / 再生の開始・停止とサブシーンの切り替えの Reset
//   --editor-test --editor-test-section bonephysics2   (bonephysics の節と全体の --editor-test にも入る)
// ==========================================================================
internal sealed partial class EditorTest
{
    // 骨を 1 本作る
    private static Entity bpBone(World world, string name, Entity parent, Vector3 local, Quaternion? rotation = null)
    {
        var e = world.CreateEntity(name);
        world.Add(e, new Transform { Position = local, Rotation = rotation ?? Quaternion.Identity, Scale = Vector3.One, Parent = parent });
        return e;
    }

    // parent の子に 下 (-Y) へ step ずつの鎖 prefix_0 .. prefix_{count-1}
    private static void bpDownChain(World world, string prefix, Entity parent, Vector3 start, int count, float step)
    {
        var p = parent;
        for (int k = 0; k < count; k++) p = bpBone(world, $"{prefix}_{k}", p, k == 0 ? start : new Vector3(0, -step, 0));
    }

    private static BonePhysicsGroup bpGroup(string name, float stiffness = 0, float bend = 0, float damping = 0.5f, float radius = 0.02f) => new()
    {
        Name = name, Stiffness = VfxCurve.Constant(stiffness), Bend = VfxCurve.Constant(bend), Damping = VfxCurve.Constant(damping), Drag = 0,
        MaxVelocity = 0, Radius = VfxCurve.Constant(radius), Friction = 0,
    };

    // 点 p から 当たり c の表面までの距離 (中なら負。平面は表の側が正)
    private static float bpSurfaceDistance(Vector3 p, BonePhysicsColliderInfo c)
    {
        if (c.Shape == BonePhysicsColliderShape.Plane) return Vector3.Dot(p - c.A, c.B);
        var ab = c.B - c.A;
        var t = ab.LengthSquared() > 1e-12f ? Math.Clamp(Vector3.Dot(p - c.A, ab) / ab.LengthSquared(), 0, 1) : 0;
        var d = Vector3.Distance(p, c.A + ab * t);
        return c.Inside ? c.Radius - d : d - c.Radius;
    }

    // 2 つの線分の一番近い距離 (細かく分けて調べる。確かめ用)
    private static float bpSegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        var best = float.MaxValue;
        for (int i = 0; i <= 40; i++)
        {
            var a = Vector3.Lerp(p1, q1, i / 40f);
            var ab = q2 - p2;
            var t = ab.LengthSquared() > 1e-12f ? Math.Clamp(Vector3.Dot(a - p2, ab) / ab.LengthSquared(), 0, 1) : 0;
            best = MathF.Min(best, Vector3.Distance(a, p2 + ab * t));
        }
        return best;
    }

    private IEnumerable<int> bonePhysics2()
    {
        var engine = _app.Engine;

        // ---------- アセット : 当たり / 横の拘束 / 慣性 / テレポートの JSON ----------
        {
            var asset = BonePhysicsAsset.FromJson(BonePhysicsAsset.DefaultJson());
            asset.Settings.ReferenceBone = "Hips";
            asset.Settings.TeleportMode = BonePhysicsTeleportMode.Reset;
            asset.Colliders.Add(new BonePhysicsCollider { Name = "UpperLeg.L", Bone = "UpperLeg.L", Position = new Vector3(0, -0.2f, 0), Rotation = new Vector3(0, 0, 10), Groups = { "Skirt" } });
            asset.Colliders.Add(new BonePhysicsCollider { Id = 1, Name = "Floor", Bone = "Root", Shape = BonePhysicsColliderShape.Plane });
            asset.LateralLinks.Add(new BonePhysicsLink { A = "Skirt_F01_0", B = "Skirt_F02_0" });
            var json = asset.ToJson();
            var copy = BonePhysicsAsset.FromJson(json);
            var skirt = copy.GroupOf("Skirt");
            var again = BonePhysicsAsset.FromJson(copy.ToJson()).ToJson();
            check(again == copy.ToJson() && copy.Colliders.Count == 2 && copy.Colliders.Select(c => c.Id).Distinct().Count() == 2 && copy.Colliders.All(c => c.Id > 0) &&
                  copy.Colliders[0].Groups[0] == "Skirt" && copy.Colliders[1].Shape == BonePhysicsColliderShape.Plane && copy.LateralLinks[0].B == "Skirt_F02_0" &&
                  copy.Settings.ReferenceBone == "Hips" && copy.Settings.TeleportMode == BonePhysicsTeleportMode.Reset && skirt.Lateral.Enabled && skirt.Lateral.Loop &&
                  skirt.LinearInertia == 0.6f && json.Contains("\"TeleportMode\": \"Reset\"") && json.Contains("\"Shape\": \"Plane\""),
                  $"bone physics asset (BP2) : colliders / lateral links / inertia / teleport survive JSON, missing or doubled collider Ids are renumbered ({json.Length} chars)");
        }
        yield return 0;

        // ---------- 当たり : 振り回す脚のカプセルに粒が入らない (10 秒) ----------
        {
            (float Penetration, int Contacts, int Colliders) run(bool withCollider)
            {
                using var runner = new BonePhysicsRunner(engine);
                var w = runner.World;
                var root = w.CreateEntity("Rig");
                w.Add(root, new Transform { Rotation = Quaternion.Identity, Scale = Vector3.One });
                var hips = bpBone(w, "Hips", root, new Vector3(0, 1, 0));
                var leg = bpBone(w, "Leg", hips, new Vector3(0, -0.05f, 0));
                bpDownChain(w, "Skirt_F", hips, new Vector3(0, 0, 0.12f), 4, 0.12f);
                var asset = new BonePhysicsAsset();
                asset.Settings.PrerollTime = 0.5f;
                asset.Groups.Add(bpGroup("Skirt", stiffness: 0.2f, damping: 0.6f));
                asset.Chains.Add(new BonePhysicsChain { Root = "Skirt_F_0", Group = "Skirt" });
                if (withCollider)
                    asset.Colliders.Add(new BonePhysicsCollider { Name = "Leg", Bone = "Leg", Shape = BonePhysicsColliderShape.Capsule, Position = new Vector3(0, -0.3f, 0), Radius = 0.07f, HalfHeight = 0.25f });
                w.Add(root, new BonePhysics(asset));
                var worst = 0.0f;
                var contacts = 0;
                var time = 0.0f;
                for (int f = 0; f < 600; f++)
                {
                    time += 1 / 60f;
                    var t = time;
                    runner.Step(1 / 60f, ww =>
                    {
                        // 脚を前後に ±45 度、1 秒で 1 往復 (X 軸の周り)
                        ref var lt = ref ww.Get<Transform>(leg);
                        lt.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.8f * MathF.Sin(MathF.PI * 2 * t));
                        lt.MarkDirty();
                    });
                    contacts += runner.Stats.Contacts;
                    if (f < 30) continue;
                    var particles = runner.GetParticles(root);
                    // 比べる当たり : 付けていない時も、同じ所のカプセルで測る
                    var legMatrix = w.Get<Transform>(leg).Matrix;
                    var capsule = withCollider ? runner.GetColliders(root)[0]
                        : new BonePhysicsColliderInfo(Vector3.Transform(new Vector3(0, -0.55f, 0), legMatrix), Vector3.Transform(new Vector3(0, -0.05f, 0), legMatrix), 0.07f, BonePhysicsColliderShape.Capsule, false);
                    for (int i = 1; i < particles.Length; i++) worst = MathF.Max(worst, -(bpSurfaceDistance(particles[i].Simulated, capsule) - 0.02f));
                }
                return (worst, contacts, runner.GetCounts(root).Colliders);
            }
            var with = run(true);
            var without = run(false);
            check(with.Colliders == 1 && with.Contacts > 0 && with.Penetration <= 0.001f && without.Penetration > 0.02f,
                  $"colliders : particles stay out of a swinging leg capsule for 10 s (deepest {with.Penetration * 1000:F2} mm <= 1 mm, {with.Contacts} pushes; " +
                  $"without the collider they go {without.Penetration * 1000:F0} mm in)");
        }
        yield return 0;

        // ---------- 線分の当たり : 細い棒が粒と粒の間をすり抜けない ----------
        {
            (float MinDistance, float ChainSide) run(bool segment)
            {
                using var runner = new BonePhysicsRunner(engine);
                var w = runner.World;
                var root = w.CreateEntity("Rig");
                w.Add(root, new Transform { Rotation = Quaternion.Identity, Scale = Vector3.One });
                var hips = bpBone(w, "Hips", root, new Vector3(0, 1, 0));
                // 棒 : X の向きのカプセル (ローカルの Y を Z 軸の周りに 90 度)。鎖の 1 本目の骨の真ん中の高さ
                var bar = bpBone(w, "Bar", root, new Vector3(0, 0.85f, 0.2f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
                bpDownChain(w, "Rope", hips, Vector3.Zero, 2, 0.3f);
                var asset = new BonePhysicsAsset();
                var group = bpGroup("Rope", damping: 0.8f, radius: 0.01f);
                group.SegmentCollision = segment;
                asset.Groups.Add(group);
                asset.Chains.Add(new BonePhysicsChain { Root = "Rope_0", Group = "Rope" });
                asset.Colliders.Add(new BonePhysicsCollider { Name = "Bar", Bone = "Bar", Shape = BonePhysicsColliderShape.Capsule, Radius = 0.02f, HalfHeight = 0.3f });
                w.Add(root, new BonePhysics(asset));
                var minDistance = float.MaxValue;
                var time = 0.0f;
                for (int f = 0; f < 90; f++)
                {
                    time += 1 / 60f;
                    var t = time;
                    runner.Step(1 / 60f, ww =>
                    {
                        // 棒を +0.2 → -0.1 (Z) へ 1 秒で
                        ref var bt = ref ww.Get<Transform>(bar);
                        bt.Position = new Vector3(0, 0.85f, 0.2f - 0.3f * MathF.Min(t, 1));
                        bt.MarkDirty();
                    });
                    var p = runner.GetParticles(root);
                    var c = runner.GetColliders(root)[0];
                    minDistance = MathF.Min(minDistance, bpSegmentDistance(p[0].Simulated, p[1].Simulated, c.A, c.B) - c.Radius - 0.01f);
                }
                var last = runner.GetParticles(root);
                var mid = Vector3.Lerp(last[0].Simulated, last[1].Simulated, 0.5f);
                return (minDistance, mid.Z);
            }
            var with = run(true);
            var without = run(false);
            check(with.MinDistance > -0.002f && with.ChainSide < -0.1f && without.MinDistance < -0.01f,
                  $"segment collision : a thin bar cannot pass between two particles (closest {with.MinDistance * 1000:F1} mm, the rope is pushed to z {with.ChainSide:F2}; " +
                  $"points only : {without.MinDistance * 1000:F0} mm = it passes through)");
        }
        yield return 0;

        // ---------- 内側の球 / 床の平面 / 角度の制限 ----------
        {
            using var runner = new BonePhysicsRunner(engine);
            var w = runner.World;
            // 横に出た鎖 3 本 (Hair_A / B / C。0.1 m × 4) を、それぞれ別の当たりで試す
            var root = makeBpChainRig(w, "Rig", new[] { "Hair_A", "Hair_B", "Hair_C" }, 4);
            var floor = bpBone(w, "Floor", root, new Vector3(0, 1.3f, 0));
            var asset = new BonePhysicsAsset();
            var inside = bpGroup("Inside", radius: 0.01f);
            var plane = bpGroup("Plane", radius: 0.01f);
            var limited = bpGroup("Limited", radius: 0.01f);
            limited.AngleLimit = 30;
            asset.Groups.AddRange(new[] { inside, plane, limited });
            asset.Chains.Add(new BonePhysicsChain { Root = "Hair_A_0", Group = "Inside" });
            asset.Chains.Add(new BonePhysicsChain { Root = "Hair_B_0", Group = "Plane" });
            asset.Chains.Add(new BonePhysicsChain { Root = "Hair_C_0", Group = "Limited" });
            asset.Colliders.Add(new BonePhysicsCollider { Name = "Ball", Bone = "Head", Shape = BonePhysicsColliderShape.Sphere, Radius = 0.25f, Inside = true, Groups = { "Inside" } });
            asset.Colliders.Add(new BonePhysicsCollider { Name = "Floor", Bone = "Floor", Shape = BonePhysicsColliderShape.Plane, Groups = { "Plane" } });
            w.Add(root, new BonePhysics(asset));
            var worstInside = 0.0f;
            var worstFloor = 0.0f;
            var worstAngle = 0.0f;
            for (int f = 0; f < 180; f++)
            {
                runner.Step(1 / 60f);
                var p = runner.GetParticles(root);
                var c = runner.GetColliders(root);
                for (int i = 1; i < 5; i++) worstInside = MathF.Max(worstInside, -(bpSurfaceDistance(p[i].Simulated, c[0]) - 0.01f));
                for (int i = 6; i < 10; i++) worstFloor = MathF.Max(worstFloor, -(bpSurfaceDistance(p[i].Simulated, c[1]) - 0.01f));
                for (int i = 11; i < 15; i++)
                {
                    var sim = Vector3.Normalize(p[i].Simulated - p[i - 1].Simulated);
                    var anim = Vector3.Normalize(p[i].Animated - p[i - 1].Animated);
                    worstAngle = MathF.Max(worstAngle, MathF.Acos(Math.Clamp(Vector3.Dot(sim, anim), -1, 1)) * 180 / MathF.PI);
                }
            }
            var end = runner.GetParticles(root);
            check(worstInside <= 0.001f && end[4].Simulated.Y < end[0].Simulated.Y - 0.1f && worstFloor <= 0.001f && end[9].Simulated.Y < 1.33f &&
                  worstAngle <= 30.5f && worstAngle > 25,
                  $"inside sphere / floor plane / angle limit : particles stay inside the ball ({worstInside * 1000:F2} mm out) and on the floor ({worstFloor * 1000:F2} mm under), " +
                  $"bones bend at most {worstAngle:F1} deg (limit 30)");
        }
        yield return 0;

        // ---------- 横の拘束 : スカートの輪 (8 本) の毛先どうしが離れすぎない (走る 10 秒) ----------
        {
            (float MaxRatio, int Links) run(bool lateral)
            {
                using var runner = new BonePhysicsRunner(engine);
                var w = runner.World;
                var root = w.CreateEntity("Rig");
                w.Add(root, new Transform { Rotation = Quaternion.Identity, Scale = Vector3.One });
                var hips = bpBone(w, "Hips", root, new Vector3(0, 0.9f, 0));
                for (int k = 0; k < 8; k++)
                {
                    var a = k * MathF.PI * 2 / 8;
                    bpDownChain(w, $"Skirt_{k}", hips, new Vector3(MathF.Sin(a) * 0.15f, -0.05f, MathF.Cos(a) * 0.15f), 3, 0.12f);
                }
                var asset = new BonePhysicsAsset();
                var group = bpGroup("Skirt", stiffness: 0.15f, bend: 0.2f, damping: 0.4f);
                group.Lateral = new BonePhysicsLateral { Enabled = lateral, Loop = true, MinRatio = 0.8f, MaxRatio = 1.1f };
                asset.Groups.Add(group);
                asset.Chains.Add(new BonePhysicsChain { Root = "Skirt_*_0", Group = "Skirt" });
                w.Add(root, new BonePhysics(asset));
                var worst = 0.0f;
                var time = 0.0f;
                for (int f = 0; f < 600; f++)
                {
                    time += 1 / 60f;
                    var t = time;
                    runner.Step(1 / 60f, ww =>
                    {
                        // 走って曲がる : 2 秒ごとに 走り出す / 止まる、向きも回す
                        ref var rt = ref ww.Get<Transform>(root);
                        var speed = MathF.Sin(t * MathF.PI / 2) > 0 ? 4f : 0f;
                        var heading = 0.8f * MathF.Sin(t * 1.3f);
                        rt.Position += Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading)) * speed / 60f;
                        rt.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading);
                        rt.MarkDirty();
                    });
                    if (f < 10) continue;
                    var p = runner.GetParticles(root);
                    // 鎖は Skirt_0 .. Skirt_7 の名前の順 = 角度の順 (粒は 鎖ごとに 4 つ。毛先 = 3 番目)
                    for (int k = 0; k < 8; k++)
                    {
                        int a = k * 4 + 3, b = (k + 1) % 8 * 4 + 3;
                        var rest = Vector3.Distance(p[a].Animated, p[b].Animated);
                        worst = MathF.Max(worst, Vector3.Distance(p[a].Simulated, p[b].Simulated) / rest);
                    }
                }
                return (worst, runner.GetCounts(root).Links);
            }
            var with = run(true);
            var without = run(false);
            check(with.Links == 24 && with.MaxRatio <= 1.1f * 1.01f && without.Links == 0,
                  $"lateral : 8 skirt chains in a loop get {with.Links} links, neighbouring tips stay within {with.MaxRatio:F3} x the rest distance (<= 1.1) while running 10 s " +
                  $"(without : {without.MaxRatio:F3} x)");
        }
        yield return 0;

        // ---------- 慣性 : 0 = 一定の速さで動いても止まっている時と同じ / 1 = 走り出すと後ろへなびく ----------
        {
            (Vector3[] Relative, float Trail) run(float inertia, float speed, float accelerate)
            {
                using var runner = new BonePhysicsRunner(engine);
                var w = runner.World;
                var root = makeBpChainRig(w, "Rig", new[] { "Hair_A" }, 4);
                var asset = makeBpAsset(0.3f, 0.3f, preroll: 0.5f, damping: 0.5f);
                asset.Groups[0].LinearInertia = inertia;
                asset.Groups[0].AngularInertia = inertia;
                asset.Groups[0].Drag = 1;
                w.Add(root, new BonePhysics(asset));
                var trail = 0.0f;
                var time = 0.0f;
                var x = 0.0f;
                for (int f = -1; f < 180; f++)
                {
                    if (f >= 0) time += 1 / 60f;
                    var t = time;
                    var v = speed + accelerate * MathF.Min(t, 0.5f);
                    if (f >= 0) x += v / 60f;
                    var px = x;
                    runner.Step(f >= 0 ? 1 / 60f : 0, ww =>
                    {
                        ref var rt = ref ww.Get<Transform>(root);
                        if (rt.Position.Z != px) { rt.Position = new Vector3(0, 0, px); rt.MarkDirty(); }
                    });
                    var p = runner.GetParticles(root);
                    trail = MathF.Min(trail, p[^1].Simulated.Z - p[^1].Animated.Z);
                }
                var end = runner.GetParticles(root);
                return (end.Select(e => e.Simulated - e.Animated).ToArray(), trail);
            }
            var still = run(0, 0, 0);
            var moving = run(0, 2, 0);
            var diff = still.Relative.Zip(moving.Relative).Max(z => Vector3.Distance(z.First, z.Second));
            var full = run(1, 0, 6);
            var none = run(0, 0, 6);
            check(diff <= 0.0001f && full.Trail < -0.03f && none.Trail > -0.001f,
                  $"inertia : 0 moves with the character (2 m/s gives the same shape as standing, {diff * 1000:F4} mm), " +
                  $"1 trails behind when starting to run ({full.Trail * 1000:F0} mm; inertia 0 : {none.Trail * 1000:F2} mm)");
        }
        yield return 0;

        // ---------- テレポート : 100 m 跳んでも暴れない (KeepShape) / Reset / Teleport() ----------
        {
            (float Jump, float Normal, int Teleports, float FromAnim) run(float teleportDistance, BonePhysicsTeleportMode mode, float jumpDistance, bool call, float preroll = 0.5f)
            {
                using var runner = new BonePhysicsRunner(engine);
                var w = runner.World;
                var root = makeBpChainRig(w, "Rig", new[] { "Hair_A" }, 4);
                var asset = makeBpAsset(0.2f, 0.2f, preroll: preroll, damping: 0.3f);
                asset.Settings.TeleportDistance = teleportDistance;
                asset.Settings.TeleportMode = mode;
                w.Add(root, new BonePhysics(asset));
                Vector3[]? before = null;
                float jump = 0, normal = 0, fromAnim = 0;
                var teleports = 0;
                var time = 0.0f;
                for (int f = 0; f < 120; f++)
                {
                    time += 1 / 60f;
                    var t = time;
                    var offset = f >= 60 ? jumpDistance : 0;
                    if (f == 60 && call) w.Get<BonePhysics>(root).Teleport();
                    runner.Step(1 / 60f, ww =>
                    {
                        // 頭を揺らしながら (動いている形のまま跳ぶ)
                        ref var rt = ref ww.Get<Transform>(root);
                        rt.Position = new Vector3(offset + 0.1f * MathF.Sin(MathF.PI * 2 * t), 0, 0);
                        rt.MarkDirty();
                    });
                    teleports += runner.Stats.Teleports;
                    var p = runner.GetParticles(root);
                    var relative = p.Select(e => e.Simulated - e.Animated).ToArray();
                    if (before != null)
                    {
                        var change = relative.Zip(before).Max(z => Vector3.Distance(z.First, z.Second));
                        // 跳んだフレームと、その後の 2 フレーム (速さが跳ねると次のフレームで飛んでいく)
                        if (f >= 60 && f <= 62) jump = MathF.Max(jump, change);
                        else normal = MathF.Max(normal, change);
                        if (f == 60) fromAnim = relative.Max(r => r.Length());
                    }
                    before = relative;
                }
                return (jump, normal, teleports, fromAnim);
            }
            var keep = run(1, BonePhysicsTeleportMode.KeepShape, 100, false);
            var off = run(0, BonePhysicsTeleportMode.KeepShape, 100, false);
            var reset = run(1, BonePhysicsTeleportMode.Reset, 100, false, preroll: 0);
            var called = run(1, BonePhysicsTeleportMode.KeepShape, 0.5f, true);
            var notCalled = run(1, BonePhysicsTeleportMode.KeepShape, 0.5f, false);
            check(keep.Teleports == 1 && keep.Jump <= keep.Normal * 1.5f + 0.002f && off.Teleports == 0 && off.Jump > 0.5f &&
                  reset.Teleports == 1 && reset.FromAnim < 0.003f && called.Teleports == 1 && called.Jump <= called.Normal * 1.5f + 0.002f && notCalled.Jump > 0.05f,
                  $"teleport : a 100 m jump keeps the shape (change {keep.Jump * 1000:F1} mm, normal frames up to {keep.Normal * 1000:F1} mm; without teleport {off.Jump:F1} m), " +
                  $"Reset mode goes back to the animated pose ({reset.FromAnim * 1000:F2} mm), Teleport() keeps the shape for a 0.5 m move ({called.Jump * 1000:F1} mm, " +
                  $"not called : {notCalled.Jump * 1000:F0} mm)");
        }
        yield return 0;

        // ---------- シーンの物の当たり (ExtraColliders) ----------
        {
            using var runner = new BonePhysicsRunner(engine);
            var w = runner.World;
            var root = makeBpChainRig(w, "Rig", new[] { "Hair_A" }, 4);
            var ball = w.CreateEntity("Ball");
            w.Add(ball, new Transform { Position = new Vector3(0.25f, 1.2f, 0), Rotation = Quaternion.Identity, Scale = Vector3.One });
            w.Add(ball, Collider.Sphere(0.1f));
            var box = w.CreateEntity("Box");
            w.Add(box, new Transform { Position = new Vector3(5, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.One });
            w.Add(box, Collider.Box(Vector3.One));
            var asset = makeBpAsset(0, 0, damping: 0.8f);
            asset.Groups[0].Radius = VfxCurve.Constant(0.01f);
            w.Add(root, new BonePhysics(asset) { ExtraColliders = new[] { ball, box } });
            var worst = 0.0f;
            for (int f = 0; f < 120; f++)
            {
                runner.Step(1 / 60f);
                var p = runner.GetParticles(root);
                var c = runner.GetColliders(root);
                for (int i = 1; i < p.Length; i++) worst = MathF.Max(worst, -(bpSurfaceDistance(p[i].Simulated, c[0]) - 0.01f));
            }
            var counts = runner.GetCounts(root);
            var warning = w.Get<BonePhysics>(root).Warning;
            var contacts = runner.Stats.Contacts;
            // 球を大きくすると (Collider の値を変えると) 作り直さずに送る
            w.Get<Collider>(ball).Size = new Vector3(0.15f, 0, 0);
            runner.Step(1 / 60f);
            var grown = runner.GetColliders(root)[0].Radius;
            check(counts.Colliders == 1 && worst <= 0.001f && warning?.Contains("Box") == true && grown == 0.15f && runner.Stats.Rebinds == 0,
                  $"extra colliders : a scene Sphere Collider pushes the chain ({worst * 1000:F2} mm in, {contacts} pushes in the last frame), a Box is a warning ({warning}), " +
                  $"changing the Collider size is sent without rebuilding (radius {grown})");
        }
        yield return 0;

        // ---------- 再生の開始 / 停止、物が有効に戻った時 (サブシーンの切り替え) は Reset ----------
        {
            using var runner = new BonePhysicsRunner(engine);
            var w = runner.World;
            var root = makeBpChainRig(w, "Rig", new[] { "Hair_A" }, 4);
            w.Add(root, new BonePhysics(makeBpAsset(0, 0)) { SimulateInEditMode = true });
            float sag() => runner.GetParticles(root).Max(x => Vector3.Distance(x.Simulated, x.Animated));
            for (int i = 0; i < 60; i++) runner.Step(1 / 60f, playing: true);
            var playingSag = sag();
            runner.Step(1 / 60f, playing: false);   // 再生を止めた
            var afterStop = sag();
            for (int i = 0; i < 60; i++) runner.Step(1 / 60f, playing: false);
            var editSag = sag();
            runner.Step(1 / 60f, playing: true);    // 再生を始めた
            var afterStart = sag();
            for (int i = 0; i < 60; i++) runner.Step(1 / 60f);
            w.SetActive(root, false);
            runner.Step(1 / 60f);
            w.SetActive(root, true);
            runner.Step(1 / 60f);
            var afterActive = sag();
            check(playingSag > 0.1f && afterStop < 0.002f && editSag > 0.1f && afterStart < 0.002f && afterActive < 0.002f,
                  $"reset : stopping / starting play and turning the object back on (sub-scene switch) start from the animated pose " +
                  $"({playingSag * 1000:F0} -> {afterStop * 1000:F2} / {editSag * 1000:F0} -> {afterStart * 1000:F2} / {afterActive * 1000:F2} mm)");
        }
        yield return 0;
    }
}
