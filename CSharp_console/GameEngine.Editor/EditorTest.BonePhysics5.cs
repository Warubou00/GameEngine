using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// エディターの確認 (v6.7 BP5) : Bone Physics Editor の 当たり / 自動の準備 / 横の組 / プリセット / 粒を引っ張る / シーンビューの ShowDebug
//   --editor-test --editor-test-section bonephysics5   (bonephysics の節と全体の --editor-test にも入る)
// ==========================================================================
internal sealed partial class EditorTest
{
    // 合わせたカプセルが、点 (骨の空間) の 90 % 以上を包み、太すぎない (半径 ≤ 軸の線分からの距離の中央値 × 1.3)
    private static (bool Ok, float Contained, float Ratio) bpFitOk(IReadOnlyList<Vector3> points, Vector3 tip)
    {
        if (BonePhysicsAutoSetup.FitCapsule(points, tip) is not { } fit) return (false, 0, 0);
        var contained = BonePhysicsAutoSetup.Containment(points, fit.Center, fit.Axis, fit.Radius, fit.HalfHeight);
        var distances = points.Select(p => BonePhysicsAutoSetup.SegmentDistance(p, fit.Center, fit.Axis, fit.HalfHeight)).OrderBy(x => x).ToArray();
        var ratio = fit.Radius / Math.Max(1e-6f, distances[distances.Length / 2]);
        return (contained >= 0.9f && ratio <= 1.3f + 1e-4f, contained, ratio);
    }

    private IEnumerable<int> bonePhysics5()
    {
        var engine = _app.Engine;
        var database = _app.Database;
        var editor = _app.BonePhysicsEditor;
        _app.CloseToolWindowsForTest();
        var folder = BonePhysicsEditorTestFolder;
        Directory.CreateDirectory(database.FullPath(folder));
        database.Refresh();
        _app.Project.CreateFolderForTest(folder);
        var created = _app.Project.CreateBonePhysicsAsset("Auto");
        yield return 0;
        var opened = created != null && _app.OpenBonePhysics(created);
        for (int i = 0; i < 3; i++) yield return 0;
        var asset = editor.Asset;
        if (!opened || asset == null || created == null || editor.Preview == null) { check(false, "[bonephysics5] the window opens"); yield break; }
        var preview = editor.Preview;
        BonePhysics previewBp() => preview.World.Get<BonePhysics>(editor.Root);

        // ---------- 1. Auto Setup : 見本の骨 → 髪 5 / スカート 8 / リボン 2 + 体のカプセル。2 回目は何も足さない ----------
        var auto = editor.RunAutoSetup();
        foreach (var w in bpWait(0.8f)) yield return w;
        var bodyBones = new[] { "Hips", "Spine", "Chest", "Neck", "Head", "LeftUpLeg", "RightUpLeg", "LeftLeg", "RightLeg", "LeftArm", "RightArm", "LeftForeArm", "RightForeArm" };
        var colliderBones = asset.Colliders.Select(c => c.Bone).ToHashSet();
        var again = editor.RunAutoSetup();
        for (int i = 0; i < 3; i++) yield return 0;
        check(auto.HairChains == 5 && auto.SkirtChains == 8 && auto.RibbonChains == 2 && previewBp().ChainCount == 15 &&
              bodyBones.All(colliderBones.Contains) && auto.Colliders == bodyBones.Length && !colliderBones.Any(b => b.StartsWith("Hair") || b.StartsWith("Skirt") || b == "HeadTop") &&
              asset.Colliders.Where(c => c.Bone != "Head").All(c => c.Shape == BonePhysicsColliderShape.Capsule) &&
              again.Chains == 0 && again.Colliders == 0 && previewBp().Warning == null,
              $"[bonephysics5] Auto Setup on the test rig : {auto} (hair 5 / skirt 8 / ribbon 2 expected), capsules on the {bodyBones.Length} body bones, " +
              $"running it again adds nothing ({again.Chains} / {again.Colliders})");

        // ---------- 2. スキンの重みからカプセル (作った点の雲 + Arm.mod.fbx のスキン) ----------
        var random = new Random(7);
        float noise(float s) => (float)(random.NextDouble() * 2 - 1) * s;
        var cases = new List<(string Name, List<Vector3> Points, Vector3 Tip)>();
        foreach (var (r, length, dir, outliers) in new[] { (0.06f, 0.4f, new Vector3(0, -1, 0), 0), (0.12f, 0.3f, Vector3.Normalize(new Vector3(0.3f, 1, 0.2f)), 0),
                                                         (0.04f, 0.25f, new Vector3(1, 0, 0), 12), (0.09f, 0.5f, Vector3.Normalize(new Vector3(0, -1, 0.5f)), 25) })
        {
            var x = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
            var z = Vector3.Cross(dir, x);
            var points = new List<Vector3>();
            for (int k = 0; k < 400; k++)
            {
                var t = (float)random.NextDouble() * length;
                var a = (float)random.NextDouble() * MathF.Tau;
                var rr = r * (1 + noise(0.08f));
                points.Add(dir * t + (x * MathF.Cos(a) + z * MathF.Sin(a)) * rr);
            }
            for (int k = 0; k < outliers; k++) points.Add(dir * ((float)random.NextDouble() * length) + x * r * 3.5f);   // 外れた点 (太らないこと)
            cases.Add(($"cylinder r {r} len {length}{(outliers > 0 ? $" + {outliers} outliers" : "")}", points, dir * length));
        }
        {
            // 頭 : 球の表面 (骨の先が無い = 広がりの向き)
            var points = new List<Vector3>();
            for (int k = 0; k < 300; k++)
            {
                var v = new Vector3(noise(1), noise(1), noise(1));
                if (v.LengthSquared() < 1e-4f) continue;
                points.Add(new Vector3(0, 0.1f, 0) + Vector3.Normalize(v) * 0.1f);
            }
            cases.Add(("sphere r 0.1", points, Vector3.Zero));
        }
        _app.Project.CreateFbxSamples();
        database.Refresh();
        yield return 0;
        var skin = BonePhysicsAutoSetup.CollectSkin(engine.Assets, database, $"{FbxSamples.Folder}/Arm.mod.fbx");
        foreach (var (bone, points) in skin.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var index = Array.IndexOf(FbxSamples.ArmBones, bone);
            cases.Add(($"Arm.mod.fbx skin {bone} ({points.Count} vertices)", points, index >= 0 && index + 1 < FbxSamples.ArmBones.Length ? new Vector3(0, 1, 0) : Vector3.Zero));
        }
        var fits = cases.Select(c => (c.Name, Result: bpFitOk(c.Points, c.Tip))).ToList();
        check(skin.Count >= 3 && fits.All(f => f.Result.Ok),
              "[bonephysics5] capsules fitted to skin weights contain >= 90 % of their vertices and are not fat (radius <= 1.3 x median distance) : " +
              string.Join(", ", fits.Select(f => $"{f.Name} {f.Result.Contained * 100:F0} % / {f.Result.Ratio:F2}")));

        // ---------- 3. 当たり : 足す / ギズモで動かす (骨のローカルへ) / 保存 / Undo ----------
        var chest = editor.Bones.First(b => preview.World.Get<EntityInfo>(b).Name == "Chest");
        editor.SelectedBone = chest;
        var added = editor.AddCollider(BonePhysicsColliderShape.Sphere);
        var index5 = asset.Colliders.Count - 1;
        for (int i = 0; i < 3; i++) yield return 0;
        var countAfterAdd = previewBp().ChainCount;
        var chestWorld = Hierarchy.GetWorldMatrix(preview.World, chest).Translation;
        var target = chestWorld + new Vector3(0.05f, 0.1f, -0.2f);
        var targetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
        var undoBefore = editor.UndoCount;
        editor.MoveCollider(index5, target, targetRotation);
        var pose = added != null ? editor.ColliderPose(added) : null;
        var local = added?.Position ?? Vector3.Zero;
        foreach (var w in bpWait(1.0f)) yield return w;
        var saved = BonePhysicsAsset.FromJson(File.ReadAllText(database.FullPath(created)));
        var savedCollider = saved.Colliders.FirstOrDefault(c => c.Id == added?.Id);
        var colliderInSim = preview.GetBonePhysicsColliders(editor.Root).Any(c => c.ColliderId == added?.Id && Vector3.Distance(c.A, target) < 1e-3f);
        var undoAfterMove = editor.UndoCount;
        editor.Undo();
        var undoneLocal = added != null ? asset.Colliders.FirstOrDefault(c => c.Id == added.Id)?.Position : null;
        check(added != null && added.Bone == "Chest" && editor.SelectedCollider?.Id == added.Id && pose is { } p && Vector3.Distance(p.Position, target) < 1e-4f &&
              MathF.Abs(Quaternion.Dot(p.Rotation, targetRotation)) > 0.9999f && Vector3.Distance(local, new Vector3(0.05f, 0.1f, -0.2f)) < 1e-4f &&
              undoAfterMove == undoBefore + 1 && savedCollider != null && Vector3.Distance(savedCollider.Position, local) < 1e-5f && colliderInSim &&
              undoneLocal is { } u && u == Vector3.Zero && countAfterAdd == 15,
              $"[bonephysics5] + Sphere adds a collider on the selected bone, moving it with the gizmo stores the bone-local value ({local.X:F3}, {local.Y:F3}, {local.Z:F3}), " +
              $"it is saved and the sim uses it at once, Undo brings it back ({undoneLocal}) " +
              $"[pose {(pose is { } pp ? Vector3.Distance(pp.Position, target) : -1):F5}, undo {undoAfterMove - undoBefore}, saved {savedCollider?.Position}, sim {colliderInSim}, chains {countAfterAdd}]");
        editor.Redo();
        added = added != null ? asset.Colliders.FirstOrDefault(c => c.Id == added.Id) : null;   // Undo / Redo で読み直した物

        // 効くグループ / 選ぶ / 消す
        var hit = added != null && editor.ColliderPose(added) is { } hp
            ? editor.PickCollider(hp.Position + new Vector3(0, 0, -2), Vector3.UnitZ) : -1;
        if (added != null) { added.Groups.Add("Hair"); editor.ValuesChanged(); }
        var collidersBeforeRemove = asset.Colliders.Count;
        editor.RemoveCollider(asset.Colliders.Count - 1);
        check(hit == index5 && asset.Colliders.Count == collidersBeforeRemove - 1 && editor.UndoCount > undoBefore + 1,
              $"[bonephysics5] clicking a collider in the preview picks it (ray -> {hit}), its groups can be set, it can be removed");

        // ---------- 4. 押し出した当たりは赤 (前の刻みで粒を押した当たり) ----------
        editor.Movement = BonePhysicsEditor.Motion.BackAndForth;
        editor.MotionSpeed = 3;
        var touchedMax = 0;
        var touchedIds = new HashSet<int>();
        foreach (var w in bpWait(1.0f))
        {
            yield return w;
            var infos = preview.GetBonePhysicsColliders(editor.Root);
            foreach (var c in infos) if (c.Touched) touchedIds.Add(c.ColliderId);
            touchedMax = Math.Max(touchedMax, editor.DrawnTouched);
        }
        editor.SuddenStop();
        check(touchedIds.Count > 0 && touchedMax > 0 && preview.BonePhysicsStats.Contacts >= 0,
              $"[bonephysics5] colliders that pushed particles in the last step are drawn red ({touchedIds.Count} colliders touched : " +
              $"{string.Join(", ", asset.Colliders.Where(c => touchedIds.Contains(c.Id)).Select(c => c.Bone))})");

        // ---------- 5. 横の組 : 線 / 自動の組を書き出す / 直す ----------
        for (int i = 0; i < 3; i++) yield return 0;
        var autoLinks = preview.GetBonePhysicsLinks(editor.Root).Length;
        var drawnAuto = editor.DrawnLinks;
        var copied = editor.CopyAutomaticLinks();
        for (int i = 0; i < 3; i++) yield return 0;
        var copiedLinks = preview.GetBonePhysicsLinks(editor.Root).Length;
        editor.RemoveLateralLink(0);
        for (int i = 0; i < 3; i++) yield return 0;
        var fewerLinks = preview.GetBonePhysicsLinks(editor.Root).Length;
        var roots = editor.ChainRoots();
        editor.AddLateralLink("Ribbon_L_0", "Ribbon_R_0");
        for (int i = 0; i < 3; i++) yield return 0;
        var ribbonLinks = preview.GetBonePhysicsLinks(editor.Root).Length;
        var savedLinks = BonePhysicsAsset.FromJson(asset.ToJson()).LateralLinks.Count;
        check(autoLinks > 0 && drawnAuto == autoLinks && copied >= 8 && copiedLinks == autoLinks && fewerLinks < copiedLinks && ribbonLinks > fewerLinks &&
              roots.Count == 15 && savedLinks == copied,
              $"[bonephysics5] lateral links are drawn ({drawnAuto} lines), Copy Automatic Pairs writes the {copied} automatic pairs ({copiedLinks} constraints, same as automatic), " +
              $"removing / adding a pair changes the constraints ({fewerLinks} / {ribbonLinks})");

        // ---------- 6. 粒を引っ張る (Ctrl + ドラッグ) → 離すと揺れる ----------
        editor.ResetSimulation();
        foreach (var w in bpWait(0.5f)) yield return w;
        var parents = preview.GetBonePhysicsParticleParents(editor.Root);
        var particles = preview.GetBonePhysicsParticles(editor.Root);
        var tipIndex = Enumerable.Range(0, parents.Length).Last(i => parents[i] >= 0 && !parents.Contains(i));   // 毛先 (子の無い粒)
        var rootPinRejected = true;
        editor.PullParticle(Array.IndexOf(parents, -1), particles[0].Simulated + Vector3.UnitX);
        rootPinRejected = editor.PulledParticle == -1;
        var pullTarget = particles[tipIndex].Simulated + new Vector3(0.15f, 0.05f, 0);
        editor.PullParticle(tipIndex, pullTarget);
        foreach (var w in bpWait(0.5f)) yield return w;
        var held = Vector3.Distance(preview.GetBonePhysicsParticles(editor.Root)[tipIndex].Simulated, pullTarget);
        editor.PullParticle(-1, null);
        var released = preview.GetBonePhysicsParticles(editor.Root)[tipIndex].Simulated;
        foreach (var w in bpWait(0.3f)) yield return w;
        var swung = Vector3.Distance(preview.GetBonePhysicsParticles(editor.Root)[tipIndex].Simulated, released);
        check(rootPinRejected && held < 0.02f && swung > 0.01f && editor.PulledParticle == -1,
              $"[bonephysics5] Ctrl + drag pulls a particle (held {held * 1000:F1} mm from the mouse), releasing lets it swing ({swung * 1000:F0} mm), root particles cannot be pulled");

        // ---------- 7. プリセット (名前は残す) ----------
        var skirt = asset.Groups.FindIndex(g => g.Name == "Skirt");
        asset.Groups[skirt].Drag = 9;
        asset.Groups[skirt].Stiffness = VfxCurve.Constant(0.01f);
        editor.ValuesChanged();
        editor.ApplyPreset(skirt, "Skirt");
        for (int i = 0; i < 3; i++) yield return 0;
        var preset = BonePhysicsGroup.Skirt();
        check(asset.Groups[skirt].Name == "Skirt" && asset.Groups[skirt].Drag == preset.Drag && asset.Groups[skirt].Stiffness.Keys.Count == preset.Stiffness.Keys.Count &&
              previewBp().ChainCount == 15 && asset.Chains.Count(c => c.Group == "Skirt") == 8,
              $"[bonephysics5] Apply Preset resets the group's values (drag 9 -> {asset.Groups[skirt].Drag}) and keeps its name and chains");
        editor.Close();
        yield return 0;

        // ---------- 8. シーンビューの ShowDebug ----------
        asset.Settings.CullOffScreen = false;   // シーンのカメラで止めない
        asset.Settings.LodDistance = new float[] { 0, 0 };
        asset.MarkValuesChanged();
        var rig = World.CreateEntity("_BpDebugRig");
        World.Add(rig, new Transform(new Vector3(0, 0, 0)));
        BonePhysicsSamples.BuildTestRig(World, rig);
        World.Add(rig, new BonePhysics(engine.Assets.LoadBonePhysics(created)) { SimulateInEditMode = true, ShowDebug = true });
        _app.Selected = Entity.Null;
        _app.SetEditorCamera(new Vector3(0, 1.3f, -3.0f), 0, 5);
        foreach (var w in bpWait(0.5f)) yield return w;
        var debugLines = _app.BonePhysicsDebugLines;
        var debugEntities = _app.BonePhysicsDebugEntities;
        World.Get<BonePhysics>(rig).ShowDebug = false;
        for (int i = 0; i < 3; i++) yield return 0;
        var hiddenLines = _app.BonePhysicsDebugLines;
        _app.Selected = rig;
        for (int i = 0; i < 3; i++) yield return 0;
        var selectedLines = _app.BonePhysicsDebugLines;
        _app.Selected = Entity.Null;
        Hierarchy.DestroyWithChildren(World, rig);
        check(debugEntities == 1 && debugLines > 200 && hiddenLines == 0 && selectedLines > 200,
              $"[bonephysics5] BonePhysics.ShowDebug draws particles / chains / links / colliders in the scene view ({debugLines} lines), off = nothing ({hiddenLines}), " +
              $"selecting the object draws it too ({selectedLines})");

        // 後片付け
        Directory.Delete(database.FullPath(folder), true);
        if (File.Exists(database.FullPath(folder) + ".meta")) File.Delete(database.FullPath(folder) + ".meta");
        database.Refresh();
        yield return 0;
    }
}
