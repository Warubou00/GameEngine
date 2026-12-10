using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// エディターの確認 (v6.3 BP1) : 揺れもの (BonePhysics / .bonephysics.json / Physics.dll の BoneSim)
//   --editor-test --editor-test-section bonephysics        : 確かめ (合成の骨の鎖。決まった時間で進める BonePhysicsRunner と、エンジンの順)
//   --editor-test --editor-test-section bonephysics-bench  : 骨 80 本 (揺れ 59 本) の合成のキャラを 1 / 10 / 100 / 300 体
//     (v6.4 BP2 : 体の当たり 6 つ + スカートの横の拘束 24 組 + 慣性。目安 1 体 0.1 ms 以下。0.05 ms は BP3 の並列で)
// ==========================================================================
internal sealed partial class EditorTest
{
    private const float BpSpacing = 0.1f;

    // root → Head (動かない骨。root から (0, 1.5, 0)) → 鎖 prefix_0 .. prefix_{bones-1} (+X に BpSpacing ずつ。回転なし)
    private static Entity makeBpChainRig(World world, string rootName, IEnumerable<string> prefixes, int bones, Vector3 position = default)
    {
        var root = world.CreateEntity(rootName);
        world.Add(root, new Transform { Position = position, Rotation = Quaternion.Identity, Scale = Vector3.One });
        var head = world.CreateEntity("Head");
        world.Add(head, new Transform { Position = new Vector3(0, 1.5f, 0), Rotation = Quaternion.Identity, Scale = Vector3.One, Parent = root });
        var c = 0;
        foreach (var prefix in prefixes)
        {
            var parent = head;
            for (int k = 0; k < bones; k++)
            {
                var e = world.CreateEntity($"{prefix}_{k}");
                var local = k == 0 ? new Vector3(0, 0, 0.1f * c) : new Vector3(BpSpacing, 0, 0);
                world.Add(e, new Transform { Position = local, Rotation = Quaternion.Identity, Scale = Vector3.One, Parent = parent });
                parent = e;
            }
            c++;
        }
        return root;
    }

    private static BonePhysicsAsset makeBpAsset(float stiffness, float bend, string rootPattern = "Hair_*_0", float preroll = 0, float damping = 0.5f, float drag = 0)
    {
        var asset = new BonePhysicsAsset();
        asset.Settings.PrerollTime = preroll;
        asset.Groups.Add(new BonePhysicsGroup
        {
            Name = "Hair", Stiffness = VfxCurve.Constant(stiffness), Bend = VfxCurve.Constant(bend), Damping = VfxCurve.Constant(damping), Drag = drag, MaxVelocity = 0,
        });
        asset.Chains.Add(new BonePhysicsChain { Root = rootPattern, Group = "Hair" });
        return asset;
    }

    private static float bpAngleDegrees(Quaternion a, Quaternion b)
    {
        var d = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return MathF.Acos(MathF.Min(1, d)) * 2 * 180 / MathF.PI;
    }

    private static Entity bpFind(World world, Entity root, string name)
    {
        var queue = new Queue<Entity>(Hierarchy.GetChildren(world, root));
        while (queue.Count > 0)
        {
            var e = queue.Dequeue();
            if (world.Has<EntityInfo>(e) && world.Get<EntityInfo>(e).Name == name) return e;
            foreach (var c in Hierarchy.GetChildren(world, e)) queue.Enqueue(c);
        }
        return Entity.Null;
    }

    // 決まった dt で seconds 秒。sway = Head を X に 振れ幅 amplitude、周期 2 秒で動かす。keyed = 鎖の骨に休みの姿勢を毎フレーム書く (*_Body.anm と同じ形)
    private (Vector3 Simulated, Vector3 Animated)[] bpRun(BonePhysicsAsset asset, float dt, float seconds, float amplitude = 0, bool keyed = false, int chains = 1, int bones = 4)
    {
        using var runner = new BonePhysicsRunner(_app.Engine);
        var prefixes = Enumerable.Range(0, chains).Select(i => $"Hair_{(char)('A' + i)}").ToArray();
        var root = makeBpChainRig(runner.World, "Rig", prefixes, bones);
        runner.World.Add(root, new BonePhysics(asset));
        var head = bpFind(runner.World, root, "Head");
        var chainBones = prefixes.SelectMany(p => Enumerable.Range(0, bones).Select(k => bpFind(runner.World, root, $"{p}_{k}"))).ToArray();
        var frames = (int)MathF.Round(seconds / dt);
        var time = 0.0f;
        // 最初のフレーム (dt 0) で結んで Reset する (どのフレームの速さでも 0 秒から解き始める)
        for (int f = -1; f < frames; f++)
        {
            if (f >= 0) time += dt;
            var t = time;
            runner.Step(f >= 0 ? dt : 0, w =>
            {
                ref var h = ref w.Get<Transform>(head);
                var x = amplitude * MathF.Sin(MathF.PI * t);
                if (h.Position.X != x) { h.Position = new Vector3(x, 1.5f, 0); h.MarkDirty(); }
                if (keyed)
                    foreach (var b in chainBones)
                    {
                        ref var bt = ref w.Get<Transform>(b);
                        if (bt.Rotation != Quaternion.Identity) { bt.Rotation = Quaternion.Identity; bt.MarkDirty(); }
                    }
            });
        }
        return runner.GetParticles(root);
    }

    private IEnumerable<int> bonePhysics()
    {
        var engine = _app.Engine;
        var database = _app.Database;

        // ---------- アセット : JSON の往復 / 数 1 つの曲線 / 新しすぎる形 ----------
        var asset = BonePhysicsAsset.FromJson(BonePhysicsAsset.DefaultJson());
        asset.Chains.Add(new BonePhysicsChain { Root = "Hair_*_0", Group = "Hair", TipLength = 0.05f });
        asset.Groups[0].Stiffness = new VfxCurve(VfxCurveMode.Smooth, (0, 0.8f), (0.5f, 0.4f), (1, 0.1f));
        var json = asset.ToJson();
        var copy = BonePhysicsAsset.FromJson(json);
        check(copy.ToJson() == json && copy.Groups.Count == 3 && copy.Chains[0].TipLength == 0.05f && copy.Groups[0].Stiffness.Keys.Count == 3 &&
              MathF.Abs(copy.Groups[0].Stiffness.Evaluate(0.5f) - 0.4f) < 1e-5f,
              $"bone physics asset : JSON keeps groups / curves / chains (save -> load -> same file, {json.Length} chars)");
        var shorthand = BonePhysicsAsset.FromJson("{ \"format\": \"TsumugiBonePhysics\", \"version\": 1, \"Groups\": [ { \"Name\": \"H\", \"Stiffness\": 0.25, \"Bend\": 0 } ], " +
                                                 "\"Chains\": [ { \"Root\": \"A_0\" } ], \"Colliders\": [ { \"Bone\": \"Hips\" } ] }");
        check(MathF.Abs(shorthand.Groups[0].Stiffness.Evaluate(0.7f) - 0.25f) < 1e-6f && shorthand.Groups[0].Bend.Evaluate(0) == 0 && shorthand.Settings.Rate == 120 &&
              shorthand.Chains[0].Enabled,
              "bone physics asset : a plain number is a flat curve, unknown names (BP2 colliders) are skipped, defaults fill the rest");
        var newer = false;
        try { BonePhysicsAsset.FromJson("{ \"version\": 99 }"); } catch (System.Text.Json.JsonException) { newer = true; }
        check(newer, "bone physics asset : a newer format version is refused");

        // ---------- 重力で垂れる / 骨の長さ ----------
        {
            using var runner = new BonePhysicsRunner(engine);
            var root = makeBpChainRig(runner.World, "Rig", new[] { "Hair_A" }, 4);
            runner.World.Add(root, new BonePhysics(makeBpAsset(0, 0, damping: 0.95f, drag: 2)));
            for (int i = 0; i < 180; i++) runner.Step(1 / 60f);
            var p = runner.GetParticles(root);
            var maxError = 0.0f;
            for (int i = 1; i < p.Length; i++) maxError = MathF.Max(maxError, MathF.Abs(Vector3.Distance(p[i].Simulated, p[i - 1].Simulated) - BpSpacing) / BpSpacing);
            var last = runner.World.Get<Transform>(bpFind(runner.World, root, "Hair_A_3")).Matrix;
            var down = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, last)).Y;
            var stats = runner.Stats;
            check(p.Length == 5 && p[4].Simulated.Y < p[0].Simulated.Y - 0.3f && maxError < 0.001f && down < -0.9f &&
                  stats.Instances == 1 && runner.World.Get<BonePhysics>(root).ChainCount == 1 && runner.World.Get<BonePhysics>(root).BoneCount == 4,
                  $"gravity : the chain hangs (tip {p[^1].Simulated.Y - p[0].Simulated.Y:F3} m below the root, last bone points {down:F2} down), " +
                  $"bone length error {maxError * 100:F4} % (<= 0.1 %)");
        }
        yield return 0;

        // ---------- 戻す力 最大 = アニメーションのまま / Weight 0 = アニメーションのまま ----------
        {
            var p = bpRun(makeBpAsset(1, 0), 1 / 60f, 1.5f, amplitude: 0.3f);
            var maxDiff = p.Max(x => Vector3.Distance(x.Simulated, x.Animated));
            check(maxDiff < 1e-5f, $"Stiffness 1 : the chain keeps the animated pose while the head moves (max {maxDiff * 1000:F5} mm)");
        }
        {
            using var runner = new BonePhysicsRunner(engine);
            var root = makeBpChainRig(runner.World, "Rig", new[] { "Hair_A" }, 4);
            runner.World.Add(root, new BonePhysics(makeBpAsset(0, 0)) { Weight = 0 });
            for (int i = 0; i < 60; i++) runner.Step(1 / 60f);
            var maxAngle = Enumerable.Range(0, 4).Max(k => bpAngleDegrees(runner.World.Get<Transform>(bpFind(runner.World, root, $"Hair_A_{k}")).Rotation, Quaternion.Identity));
            var p = runner.GetParticles(root);
            check(maxAngle < 0.01f && p[^1].Simulated.Y < p[0].Simulated.Y - 0.05f,
                  $"Weight 0 : the bones stay in the animated pose ({maxAngle:F4} deg) while the particles still simulate");
        }
        yield return 0;

        // ---------- 決まった結果 / フレームの速さに依らない ----------
        {
            // 垂れて落ち着いた所 (PrerollTime 1 秒) から頭を揺らす (横から落とすと鎖の振り子は小さな差が大きく育つので、比べにくい)
            BonePhysicsAsset swing() => makeBpAsset(0.3f, 0.3f, preroll: 1, damping: 0.8f);
            var a = bpRun(swing(), 1 / 60f, 2, amplitude: 0.1f);
            var b = bpRun(swing(), 1 / 60f, 2, amplitude: 0.1f);
            check(a.Length == b.Length && a.Zip(b).All(z => z.First.Simulated == z.Second.Simulated),
                  "determinism : the same input twice gives bit-identical particles");
            var fps30 = bpRun(swing(), 1 / 30f, 2, amplitude: 0.1f);
            var fps60 = a;
            var fps144 = bpRun(swing(), 1 / 144f, 2, amplitude: 0.1f);
            var d30 = Vector3.Distance(fps30[^1].Simulated, fps60[^1].Simulated);
            var d144 = Vector3.Distance(fps144[^1].Simulated, fps60[^1].Simulated);
            check(d30 < 0.002f && d144 < 0.002f, $"frame rate : the tip after 2 s differs {d30 * 1000:F3} mm (30 fps) / {d144 * 1000:F3} mm (144 fps) from 60 fps (<= 2 mm)");
        }
        yield return 0;

        // ---------- 列の無い骨 / 休みの姿勢のキーのある骨 (*_Body と同じ) で同じ。止めると元の姿勢 ----------
        {
            var free = bpRun(makeBpAsset(0.3f, 0.3f), 1 / 60f, 1.5f, amplitude: 0.2f, keyed: false);
            var keyed = bpRun(makeBpAsset(0.3f, 0.3f), 1 / 60f, 1.5f, amplitude: 0.2f, keyed: true);
            var diff = free.Zip(keyed).Max(z => Vector3.Distance(z.First.Simulated, z.Second.Simulated));
            check(diff < 1e-6f, $"own writes are not taken as the animated pose : bones without tracks = bones keyed at rest ({diff * 1000:F6} mm)");

            using var runner = new BonePhysicsRunner(engine);
            var root = makeBpChainRig(runner.World, "Rig", new[] { "Hair_A" }, 4);
            runner.World.Add(root, new BonePhysics(makeBpAsset(0, 0)));
            for (int i = 0; i < 30; i++) runner.Step(1 / 60f);
            var bent = bpAngleDegrees(runner.World.Get<Transform>(bpFind(runner.World, root, "Hair_A_0")).Rotation, Quaternion.Identity);
            runner.World.Get<BonePhysics>(root).Enabled = false;
            runner.Step(1 / 60f);
            var back = Enumerable.Range(0, 4).Max(k => bpAngleDegrees(runner.World.Get<Transform>(bpFind(runner.World, root, $"Hair_A_{k}")).Rotation, Quaternion.Identity));
            // 誰か (ゲームのコード) が書いた回転は、次から「アニメーションの姿勢」になる
            runner.World.Get<BonePhysics>(root).Enabled = true;
            runner.World.Get<BonePhysics>(root).Weight = 0;
            var custom = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
            var hair1 = bpFind(runner.World, root, "Hair_A_1");
            runner.Step(1 / 60f, w => { ref var t = ref w.Get<Transform>(hair1); t.Rotation = custom; t.MarkDirty(); });
            runner.Step(1 / 60f);
            var kept = bpAngleDegrees(runner.World.Get<Transform>(hair1).Rotation, custom);
            check(bent > 5 && back < 1e-4f && kept < 0.01f,
                  $"Enabled = false puts the bones back to the animated pose (bent {bent:F1} deg -> {back:F5} deg); a rotation written by game code becomes the pose ({kept:F4} deg)");
        }
        yield return 0;

        // ---------- 型 (* ?) / 見つからない骨 / 値だけの変更は作り直さない / 形の変更は作り直す / Reset ----------
        {
            using var runner = new BonePhysicsRunner(engine);
            var root = makeBpChainRig(runner.World, "Rig", new[] { "Hair_A", "Hair_B", "Hair_C" }, 3);
            var wild = makeBpAsset(0, 0);
            wild.Chains.Add(new BonePhysicsChain { Root = "Nope_0", Group = "Hair" });
            wild.Chains.Add(new BonePhysicsChain { Root = "Hair_B_0", Group = "Hair" });   // Hair_*_0 と重なる
            runner.World.Add(root, new BonePhysics(wild));
            runner.Step(1 / 60f);
            var bp = runner.World.Get<BonePhysics>(root);
            check(bp.ChainCount == 3 && bp.BoneCount == 9 && bp.ParticleCount == 12 && bp.Warning != null && bp.Warning.Contains("Nope_0") && bp.Warning.Contains("already"),
                  $"chains : 'Hair_*_0' finds 3 chains, a missing bone and a doubled chain are warnings ({bp.Warning})");
            for (int i = 0; i < 30; i++) runner.Step(1 / 60f);
            wild.Groups[0].Stiffness = VfxCurve.Constant(1);
            wild.MarkValuesChanged();
            runner.Step(1 / 60f);
            var valuesRebinds = runner.Stats.Rebinds;
            for (int i = 0; i < 60; i++) runner.Step(1 / 60f);
            var p = runner.GetParticles(root);
            var settled = p.Max(x => Vector3.Distance(x.Simulated, x.Animated));
            wild.Chains.RemoveAt(1);
            wild.MarkChanged();
            runner.Step(1 / 60f);
            var shapeRebinds = runner.Stats.Rebinds;
            check(valuesRebinds == 0 && settled < 0.02f && shapeRebinds == 1 && runner.World.Get<BonePhysics>(root).Warning?.Contains("Nope") != true,
                  $"values only (MarkValuesChanged) are sent without rebuilding ({valuesRebinds} rebinds, Stiffness 1 pulls back to {settled * 1000:F1} mm); MarkChanged rebuilds ({shapeRebinds})");

            wild.Groups[0].Stiffness = VfxCurve.Constant(0);
            wild.MarkValuesChanged();
            for (int i = 0; i < 60; i++) runner.Step(1 / 60f);
            var sagged = runner.GetParticles(root).Max(x => Vector3.Distance(x.Simulated, x.Animated));
            runner.World.Get<BonePhysics>(root).Reset();
            runner.Step(1 / 60f);
            var afterReset = runner.GetParticles(root).Max(x => Vector3.Distance(x.Simulated, x.Animated));
            wild.Settings.PrerollTime = 0.5f;
            wild.MarkValuesChanged();
            runner.World.Get<BonePhysics>(root).Reset();
            runner.Step(1 / 60f);
            var preroll = runner.GetParticles(root);
            // Reset のフレームもそのフレームの時間 (1/60 秒) は解くので、重力で少しだけ (1 mm 程度) 動く
            check(sagged > 0.05f && afterReset < 0.002f && preroll[^1].Simulated.Y < preroll[0].Simulated.Y - 0.2f && runner.Stats.Rebinds == 0,
                  $"Reset() goes back to the animated pose ({sagged * 1000:F0} -> {afterReset * 1000:F2} mm); with PrerollTime the first frame already hangs " +
                  $"({(preroll[^1].Simulated.Y - preroll[0].Simulated.Y) * 1000:F0} mm)");
        }
        yield return 0;

        // ---------- エンジンの順 (編集中は解かない / SimulateInEditMode / 外すと元の姿勢) ----------
        {
            var world = World;
            var noneMs = engine.BonePhysicsStats.Milliseconds;
            var root = makeBpChainRig(world, "_BonePhysicsTest", new[] { "Hair_A" }, 4, new Vector3(50, 0, 50));
            var engineAsset = makeBpAsset(0, 0, damping: 0.95f, drag: 2);
            engineAsset.Settings.CullOffScreen = false;           // v6.5 BP3 : 離れた所 (カメラに映らない / 50 m より遠い) に置くので、画面の外 / LOD を切る
            engineAsset.Settings.LodDistance = new float[] { 0, 0 };
            world.Add(root, new BonePhysics(engineAsset));
            var bone0 = bpFind(world, root, "Hair_A_0");
            var last = bpFind(world, root, "Hair_A_3");
            for (int i = 0; i < 5; i++) yield return 0;
            var playing = engine.IsPlaying;
            var editStats = engine.BonePhysicsStats;
            var untouched = bpAngleDegrees(world.Get<Transform>(bone0).Rotation, Quaternion.Identity);
            world.Get<BonePhysics>(root).SimulateInEditMode = true;
            // エディターは速く回る (1 フレーム 2 ms 程度) ので、フレームの数ではなく経った時間 (1.5 秒) で待つ
            var waited = 0.0f;
            for (int i = 0; i < 5000 && waited < 1.5f; i++) { yield return 0; waited += Time.DeltaTime; }
            var simStats = engine.BonePhysicsStats;
            var hang = engine.GetBonePhysicsParticles(root) is { Length: 5 } pp ? pp[^1].Simulated.Y - pp[0].Simulated.Y : 0;
            var lastPos = world.Get<Transform>(last).Matrix.Translation.Y - world.Get<Transform>(bone0).Matrix.Translation.Y;
            world.Remove<BonePhysics>(root);
            for (int i = 0; i < 2; i++) yield return 0;
            var restored = Enumerable.Range(0, 4).Max(k => bpAngleDegrees(world.Get<Transform>(bpFind(world, root, $"Hair_A_{k}")).Rotation, Quaternion.Identity));
            var afterStats = engine.BonePhysicsStats;
            Hierarchy.DestroyWithChildren(world, root);
            check(noneMs == 0 && !playing && editStats.Instances == 0 && untouched < 1e-4f && simStats.Instances == 1 && simStats.Particles == 5 && hang < -0.3f && lastPos < -0.2f &&
                  restored < 1e-4f && afterStats.Instances == 0,
                  $"engine : no cost without BonePhysics ({noneMs} ms), edit mode does not simulate, SimulateInEditMode does (tip {hang * 1000:F0} mm, last bone {lastPos * 1000:F0} mm below the root after {waited:F1} s, " +
                  $"{simStats.Milliseconds:F3} ms), removing the component restores the pose ({restored:F5} deg)");
        }
        yield return 0;

        // ---------- Project : 種類 / 読み込み (同じインスタンス) / 読み直し / シーンに保存 ----------
        {
            const string folder = "Assets/_BonePhysicsTest";
            var path = $"{folder}/Hair.bonephysics.json";
            Directory.CreateDirectory(database.FullPath(folder));
            var fileAsset = BonePhysicsAsset.FromJson(BonePhysicsAsset.DefaultJson());
            fileAsset.Chains.Add(new BonePhysicsChain { Root = "Hair_*_0", Group = "Hair" });
            File.WriteAllText(database.FullPath(path), fileAsset.ToJson(), new System.Text.UTF8Encoding(false));
            database.Refresh();
            yield return 0;
            var loaded = engine.Assets.LoadBonePhysics(path);
            var again = engine.Assets.LoadBonePhysics(path);
            var version = loaded.Version;
            fileAsset.Groups[0].Drag = 3;
            File.WriteAllText(database.FullPath(path), fileAsset.ToJson(), new System.Text.UTF8Encoding(false));
            var reloaded = engine.Assets.ReloadBonePhysics(path);
            var world = World;
            var root = makeBpChainRig(world, "_BonePhysicsSave", new[] { "Hair_A" }, 2, new Vector3(60, 0, 60));
            world.Add(root, new BonePhysics(loaded) { Weight = 0.5f });
            var sceneJson = SceneSerializer.Save(world, new[] { root });
            Hierarchy.DestroyWithChildren(world, root);
            check(database.Find(path)?.Kind == AssetKind.BonePhysics && AssetDatabase.KindOf("X.BonePhysics.json") == AssetKind.BonePhysics &&
                  ReferenceEquals(loaded, again) && reloaded && loaded.Version > version && loaded.Groups[0].Drag == 3 &&
                  sceneJson.Contains(path) && sceneJson.Contains("\"Weight\""),
                  $"project : .bonephysics.json kind, one instance per path, reload replaces the content (version {version} -> {loaded.Version}), the scene saves the path");
            Directory.Delete(database.FullPath(folder), true);
            if (File.Exists(database.FullPath(folder) + ".meta")) File.Delete(database.FullPath(folder) + ".meta");
            database.Refresh();
            yield return 0;
        }
    }

    // ---------------------------------------------------------------------
    // ベンチ : 骨 80 本 (体 21 + 髪 25 + スカート 24 + リボン 10) の合成のキャラ
    // ---------------------------------------------------------------------
    private static Entity makeBpCharacter(World world, Vector3 position)
    {
        var root = world.CreateEntity("Character");
        world.Add(root, new Transform { Position = position, Rotation = Quaternion.Identity, Scale = Vector3.One });
        Entity bone(string name, Entity parent, Vector3 local)
        {
            var e = world.CreateEntity(name);
            world.Add(e, new Transform { Position = local, Rotation = Quaternion.Identity, Scale = Vector3.One, Parent = parent });
            return e;
        }
        var hips = bone("Hips", root, new Vector3(0, 0.9f, 0));
        var spine = bone("Spine", hips, new Vector3(0, 0.1f, 0));
        var chest = bone("Chest", spine, new Vector3(0, 0.15f, 0));
        var neck = bone("Neck", chest, new Vector3(0, 0.2f, 0));
        var head = bone("Head", neck, new Vector3(0, 0.1f, 0));
        foreach (var side in new[] { ("L", 1.0f), ("R", -1.0f) })
        {
            var s = bone($"Shoulder.{side.Item1}", chest, new Vector3(0.05f * side.Item2, 0.15f, 0));
            var u = bone($"UpperArm.{side.Item1}", s, new Vector3(0.1f * side.Item2, 0, 0));
            var l = bone($"LowerArm.{side.Item1}", u, new Vector3(0.25f * side.Item2, 0, 0));
            bone($"Hand.{side.Item1}", l, new Vector3(0.22f * side.Item2, 0, 0));
            var ul = bone($"UpperLeg.{side.Item1}", hips, new Vector3(0.1f * side.Item2, -0.05f, 0));
            var ll = bone($"LowerLeg.{side.Item1}", ul, new Vector3(0, -0.4f, 0));
            var f = bone($"Foot.{side.Item1}", ll, new Vector3(0, -0.4f, 0));
            bone($"Toes.{side.Item1}", f, new Vector3(0, -0.05f, 0.1f));
        }
        void chain(string prefix, Entity parent, Vector3 start, int count, float step)
        {
            var p = parent;
            for (int k = 0; k < count; k++) p = bone($"{prefix}_{k}", p, k == 0 ? start : new Vector3(0, -step, 0));
        }
        var i = 0;
        foreach (var n in new[] { "L01", "R01", "B01", "B02", "B03" }) chain($"Hair_{n}", head, new Vector3(-0.08f + 0.04f * i++, 0.05f, -0.05f), 5, 0.06f);
        i = 0;
        foreach (var n in new[] { "F01", "F02", "L01", "L02", "L03", "R01", "R02", "R03" })
        {
            var angle = i++ * MathF.PI * 2 / 8;
            chain($"Skirt_{n}", hips, new Vector3(MathF.Sin(angle) * 0.15f, -0.05f, MathF.Cos(angle) * 0.15f), 3, 0.1f);
        }
        chain("Ribbon_L01", head, new Vector3(0.08f, 0.08f, -0.05f), 5, 0.05f);
        chain("Ribbon_R01", head, new Vector3(-0.08f, 0.08f, -0.05f), 5, 0.05f);
        return root;
    }

    private static BonePhysicsAsset makeBpCharacterAsset()
    {
        var asset = BonePhysicsAsset.FromJson(BonePhysicsAsset.DefaultJson());
        asset.Chains.Add(new BonePhysicsChain { Root = "Hair_*_0", Group = "Hair" });
        asset.Chains.Add(new BonePhysicsChain { Root = "Skirt_*_0", Group = "Skirt" });
        asset.Chains.Add(new BonePhysicsChain { Root = "Ribbon_*_0", Group = "Ribbon" });
        // v6.4 BP2 : 体の当たり 6 つ (脚 4 本のカプセル / 胸 / 頭の球)。スカートは横の拘束 (輪)、基準は腰
        asset.Settings.ReferenceBone = "Hips";
        foreach (var side in new[] { "L", "R" })
        {
            asset.Colliders.Add(new BonePhysicsCollider { Name = $"UpperLeg.{side}", Bone = $"UpperLeg.{side}", Position = new Vector3(0, -0.2f, 0), Radius = 0.07f, HalfHeight = 0.15f });
            asset.Colliders.Add(new BonePhysicsCollider { Name = $"LowerLeg.{side}", Bone = $"LowerLeg.{side}", Position = new Vector3(0, -0.2f, 0), Radius = 0.05f, HalfHeight = 0.15f });
        }
        asset.Colliders.Add(new BonePhysicsCollider { Name = "Chest", Bone = "Chest", Shape = BonePhysicsColliderShape.Sphere, Radius = 0.14f });
        asset.Colliders.Add(new BonePhysicsCollider { Name = "Head", Bone = "Head", Shape = BonePhysicsColliderShape.Sphere, Position = new Vector3(0, 0.08f, 0), Radius = 0.1f });
        return asset;
    }

    private IEnumerable<int> bonePhysicsBench()
    {
        var asset = makeBpCharacterAsset();
        foreach (var count in new[] { 1, 10, 100, 300 })
        {
            using var runner = new BonePhysicsRunner(_app.Engine);
            var roots = new List<Entity>();
            var side = (int)MathF.Ceiling(MathF.Sqrt(count));
            for (int c = 0; c < count; c++) roots.Add(makeBpCharacter(runner.World, new Vector3(c % side * 3, 0, c / side * 3)));
            foreach (var r in roots) runner.World.Add(r, new BonePhysics(asset));
            var time = 0.0f;
            const float dt = 1 / 60f;
            double systemMs = 0, nativeMs = 0, stepMs = 0;
            int steps = 0, written = 0;
            const int warm = 30, frames = 300;
            var sw = new Stopwatch();
            for (int f = 0; f < warm + frames; f++)
            {
                time += dt;
                var t = time;
                sw.Restart();
                runner.Step(dt, w =>
                {
                    // 円を 3 m/s で回る (向きも回す) + 腰を上下に
                    for (int c = 0; c < roots.Count; c++)
                    {
                        ref var tr = ref w.Get<Transform>(roots[c]);
                        var a = t * 1.5f + c;
                        tr.Position = new Vector3(c % side * 3 + MathF.Cos(a) * 2, 0, c / side * 3 + MathF.Sin(a) * 2);
                        tr.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -a);
                        tr.MarkDirty();
                    }
                });
                var elapsed = sw.Elapsed.TotalMilliseconds;
                if (f < warm) continue;
                var s = runner.Stats;
                systemMs += s.Milliseconds;
                nativeMs += s.NativeMilliseconds;
                stepMs += elapsed;
                steps += s.Steps;
                written += s.BonesWritten;
            }
            var st = runner.Stats;
            var bp = runner.World.Get<BonePhysics>(roots[0]);
            var counts = runner.GetCounts(roots[0]);
            Console.WriteLine($"[Bench] BonePhysics x{count} (80 bones, {bp.ChainCount} chains, {bp.BoneCount} sim bones, {bp.ParticleCount} particles, " +
                              $"{counts.Colliders} colliders, {counts.Links} lateral links each, {st.Workers} worker threads) : " +
                              $"system {systemMs / frames:F3} ms (C++ {nativeMs / frames:F3} ms), whole step incl. transforms {stepMs / frames:F3} ms, " +
                              $"{steps / (float)frames:F1} steps / frame, {written / (float)frames:F0} bones written / frame");
            check(st.Instances == count && bp.ChainCount == 15 && bp.BoneCount == 59 && bp.ParticleCount == 74 && counts.Colliders == 6 && counts.Links == 24 &&
                  (count != 1 || systemMs / frames <= 0.1) && (count != 100 || systemMs / frames <= 2.0),
                  $"[bonephysics-bench] x{count} : {systemMs / frames:F3} ms / frame (1 character with colliders + lateral links <= 0.1 ms, 100 in parallel <= 2 ms; aim 1.5 ms)");
            yield return 0;
        }
    }
}
