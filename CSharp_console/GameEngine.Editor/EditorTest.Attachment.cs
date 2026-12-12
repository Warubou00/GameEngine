using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v7.4 : 付ける (Attachment) の確認 (--editor-test-section attachment。全体のテストにも入る)
//   1. Target の子孫の Bone の名前の物に付く (位置 = 付ける先の行列 × PositionOffset / 回転 = RotationOffset → 付ける先の回転)
//   2. 付ける先 (根) を動かす / 骨を回す → 次のフレームで付いてくる。付けた物の子も付いてくる
//   3. Bone が無い名前 → BoneNotFound で動かさない / Bone が空 → Target 自身 / Follow を切った方は自分の値のまま
//   4. 自分に親がある時も、ワールドの位置 / 回転が合う
//   5. 骨を消して同じ名前で作り直す → 探し直す
//   6. SetOffsetFromCurrent : 今の位置 / 回転を保つずれになる
//   7. 保存 → 読み込み (新しい Id) で、読み込んだ方の骨に付く
//   8. 速さ : 1000 個 (同じ骨) の 1 フレームの時間 ([Perf])
// 撮る : attachment-view (Package の toon_demo の Girl の右手の杖を近くから。歩きの 4 つの時間で止める。数でも手との距離を見る)
// ==========================================================================
internal sealed partial class EditorTest
{
    private static Quaternion atRotation(Matrix4x4 m) => Matrix4x4.Decompose(m, out _, out var r, out _) ? Quaternion.Normalize(r) : Quaternion.Identity;

    private IEnumerable<int> attachments()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 2; i++) yield return 0;
        var world = World;

        // 根 (1, 0, 0) → Arm (0, 1, 0) を Z で 90 度 → Hand (0, 0.5, 0) を X で 30 度、大きさ 2
        var root = world.CreateEntity("AT_Root");
        world.Add(root, new Transform(new Vector3(1, 0, 0)));
        var arm = world.CreateEntity("Arm");
        world.Add(arm, new Transform { Position = new Vector3(0, 1, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), Scale = Vector3.One, Parent = root });
        var hand = world.CreateEntity("Hand");
        world.Add(hand, new Transform { Position = new Vector3(0, 0.5f, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6), Scale = new Vector3(2), Parent = arm });
        var item = world.CreateEntity("AT_Item");
        world.Add(item, new Transform(new Vector3(9, 9, 9)) { Scale = new Vector3(0.5f) });
        var offsetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
        world.Add(item, new Attachment(new GameObject(world, root), "Hand") { PositionOffset = new Vector3(0, 0.25f, 0.1f), RotationOffset = offsetRotation });
        var child = world.CreateEntity("AT_ItemChild");
        world.Add(child, new Transform { Position = new Vector3(0, 0, 1), Rotation = Quaternion.Identity, Scale = Vector3.One, Parent = item });
        yield return 0;
        yield return 0;

        bool near(Vector3 a, Vector3 b, float tolerance = 1e-4f) => Vector3.Distance(a, b) < tolerance;
        bool sameRotation(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))) > 0.99999f;
        Vector3 expectPosition(Entity target, Vector3 offset) => Vector3.Transform(offset, world.Get<Transform>(target).Matrix);
        Quaternion expectRotation(Entity target, Quaternion offset) => Quaternion.Concatenate(offset, atRotation(world.Get<Transform>(target).Matrix));
        Vector3 worldPos(Entity e) => world.Get<Transform>(e).Matrix.Translation;
        Quaternion worldRot(Entity e) => atRotation(world.Get<Transform>(e).Matrix);

        // ---------- 1. 骨に付く ----------
        var a = world.Get<Attachment>(item);
        check(a.Status == AttachmentStatus.Attached && a.AttachedTo == hand && near(worldPos(item), expectPosition(hand, a.PositionOffset)) &&
              sameRotation(worldRot(item), expectRotation(hand, offsetRotation)) && near(world.Get<Transform>(item).Scale, new Vector3(0.5f)),
              $"[attachment] follows the bone 'Hand' under the target : position {worldPos(item)} (expected {expectPosition(hand, a.PositionOffset)}), rotation with the offset, own scale kept");
        var stats = _app.Engine.AttachmentStats;
        check(stats.Attachments == 1 && stats.Attached == 1, $"[attachment] stats : {stats.Attachments} attachments / {stats.Attached} attached / {stats.Written} written");

        // ---------- 2. 根を動かす / 骨を回す → 付いてくる (子も) ----------
        { ref var t = ref world.Get<Transform>(root); t.Position = new Vector3(-2, 0.5f, 3); t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.0f); }
        { ref var t = ref world.Get<Transform>(hand); t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.7f); }
        yield return 0;
        var childExpected = Vector3.Transform(new Vector3(0, 0, 1), world.Get<Transform>(item).Matrix);
        check(near(worldPos(item), expectPosition(hand, a.PositionOffset)) && sameRotation(worldRot(item), expectRotation(hand, offsetRotation)) && near(worldPos(child), childExpected),
              "[attachment] moving the root / turning the bone : follows in the same frame, and its child follows too");

        // ---------- 3. 無い骨 / Bone が空 / Follow を切る ----------
        { ref var at = ref world.Get<Attachment>(item); at.Bone = "NoSuchBone"; }
        var before = worldPos(item);
        { ref var t = ref world.Get<Transform>(root); t.Position += new Vector3(1, 0, 0); }
        yield return 0;
        check(world.Get<Attachment>(item).Status == AttachmentStatus.BoneNotFound && near(worldPos(item), before),
              "[attachment] a bone name that is not there : BoneNotFound, the object stays");
        { ref var at = ref world.Get<Attachment>(item); at.Bone = ""; }
        yield return 0;
        check(world.Get<Attachment>(item).AttachedTo == root && near(worldPos(item), expectPosition(root, a.PositionOffset)),
              "[attachment] empty Bone : follows the target itself");
        { ref var at = ref world.Get<Attachment>(item); at.Bone = "Hand"; at.FollowRotation = false; }
        { ref var t = ref world.Get<Transform>(item); t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f); }
        yield return 0;
        check(near(worldPos(item), expectPosition(hand, a.PositionOffset)) && sameRotation(worldRot(item), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f)),
              "[attachment] FollowRotation off : follows the position only, keeps its own rotation");
        { ref var at = ref world.Get<Attachment>(item); at.FollowRotation = true; }

        // ---------- 4. 自分に親がある ----------
        var holder = world.CreateEntity("AT_Holder");
        world.Add(holder, new Transform { Position = new Vector3(5, -1, 2), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.8f), Scale = new Vector3(3), Parent = Entity.Null });
        { ref var t = ref world.Get<Transform>(item); t.Parent = holder; t.MarkDirty(); }
        yield return 0;
        yield return 0;
        check(near(worldPos(item), expectPosition(hand, a.PositionOffset), 1e-3f) && sameRotation(worldRot(item), expectRotation(hand, offsetRotation)),
              $"[attachment] with a parent of its own (moved / turned / scaled) : the world position and rotation still match ({worldPos(item)})");
        { ref var t = ref world.Get<Transform>(item); t.Parent = Entity.Null; t.MarkDirty(); }
        yield return 0;

        // ---------- 5. 骨を作り直す ----------
        world.DestroyEntity(hand);
        var hand2 = world.CreateEntity("Hand");
        world.Add(hand2, new Transform { Position = new Vector3(0, 0.8f, 0), Rotation = Quaternion.Identity, Scale = Vector3.One, Parent = arm });
        yield return 0;
        yield return 0;
        check(world.Get<Attachment>(item).AttachedTo == hand2 && near(worldPos(item), expectPosition(hand2, a.PositionOffset)),
              "[attachment] the bone is destroyed and made again with the same name : found again");

        // ---------- 6. SetOffsetFromCurrent ----------
        { ref var at = ref world.Get<Attachment>(item); at.FollowPosition = false; at.FollowRotation = false; }
        var placed = new Vector3(0.3f, 2.2f, -0.4f);
        var placedRotation = Quaternion.CreateFromYawPitchRoll(0.4f, -0.2f, 0.9f);
        { ref var t = ref world.Get<Transform>(item); t.Position = placed; t.Rotation = placedRotation; }
        yield return 0;
        bool set;
        { ref var at = ref world.Get<Attachment>(item); set = at.SetOffsetFromCurrent(world, item); at.FollowPosition = true; at.FollowRotation = true; }
        { ref var t = ref world.Get<Transform>(root); t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2.0f); }
        yield return 0;
        var at6 = world.Get<Attachment>(item);
        check(set && near(Vector3.Transform(at6.PositionOffset, world.Get<Transform>(hand2).Matrix), worldPos(item)) &&
              near(Vector3.Transform(at6.PositionOffset, world.Get<Transform>(hand2).Matrix), expectPosition(hand2, at6.PositionOffset)),
              "[attachment] SetOffsetFromCurrent : the offset keeps the hand-placed pose and then follows");
        { ref var t = ref world.Get<Transform>(root); t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.0f); t.Position = new Vector3(-2, 0.5f, 3); }
        yield return 0;
        // 根を回す前の姿勢に戻すと、置いた所に戻る (ずれが置いた姿勢を保っている)
        { ref var t = ref world.Get<Transform>(root); t.Position = new Vector3(-1, 0.5f, 3); }
        yield return 0;
        check(near(worldPos(item), placed, 1e-3f) && sameRotation(worldRot(item), placedRotation),
              $"[attachment] SetOffsetFromCurrent : back at the hand-placed position when the target is back ({worldPos(item)} / {placed})");

        // ---------- 7. 保存 → 読み込み ----------
        var json = SceneSerializer.Save(world, new[] { root, arm, hand2, item, child });
        var loaded = SceneSerializer.Load(world, json, _app.Engine.Assets, freshIds: true);
        yield return 0;
        yield return 0;
        var loadedItem = loaded.FirstOrDefault(e => world.GetName(e) == "AT_Item");
        var loadedRoot = loaded.FirstOrDefault(e => world.GetName(e) == "AT_Root");
        var loadedHand = loaded.FirstOrDefault(e => world.GetName(e) == "Hand");
        var la = world.Get<Attachment>(loadedItem);
        check(json.Contains("\"GameEngine.Attachment\"") && json.Contains("\"Bone\": \"Hand\"") && la.Target.Entity == loadedRoot && la.AttachedTo == loadedHand && loadedHand != hand2 &&
              near(worldPos(loadedItem), expectPosition(loadedHand, la.PositionOffset)) && !json.Contains("_bound"),
              "[attachment] save → load (new ids) : Target points to the loaded root and it follows the loaded bone (the state is not saved)");
        foreach (var e in loaded.AsEnumerable().Reverse()) if (world.IsAlive(e)) world.DestroyEntity(e);

        // ---------- 8. 速さ ----------
        var many = new List<Entity>();
        for (int i = 0; i < 1000; i++)
        {
            var e = world.CreateEntity($"AT_Many{i}");
            world.Add(e, new Transform(Vector3.Zero));
            world.Add(e, new Attachment(new GameObject(world, root), "Hand") { PositionOffset = new Vector3(0, i * 0.001f, 0) });
            many.Add(e);
        }
        yield return 0;
        double ms = 0;
        for (int f = 0; f < 60; f++)
        {
            { ref var t = ref world.Get<Transform>(root); t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, f * 0.05f); }
            yield return 0;
            ms += _app.Engine.AttachmentStats.Milliseconds;
        }
        var s8 = _app.Engine.AttachmentStats;
        Console.WriteLine($"[Perf] attachment : 1001 attachments (moving target) {ms / 60:F4} ms / frame, written {s8.Written}");
        check(s8.Attached == 1001 && s8.Written == 1001, $"[attachment] 1001 attachments on a moving bone : all attached and written ({s8.Written}), {ms / 60:F4} ms / frame");
        foreach (var e in many) world.DestroyEntity(e);
        foreach (var e in new[] { child, item, holder, hand2, arm, root }) if (world.IsAlive(e)) world.DestroyEntity(e);
        yield return 0;
    }

    // 撮る : Package の toon_demo の Girl の右手の杖 (歩きを 4 つの時間で止めて近くから。外の PrintWindow で撮る)
    private IEnumerable<int> attachmentView()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        var scene = _app.Database.FullPath("Assets/Scenes/toon_demo.scene.json");
        if (!toonHasGirl || !File.Exists(scene)) { Console.WriteLine("[attachment] skipped : no Girl (Package only)"); yield break; }
        _app.OpenScene(scene);
        for (int i = 0; i < 5; i++) yield return 0;
        var girl = find("Toon Girl");
        var weapon = World.Entities.FirstOrDefault(e => World.Has<Attachment>(e));
        if (girl.IsNull || weapon.IsNull) { check(false, "[attachment-view] toon_demo has the Girl and an object with Attachment"); yield break; }
        var bone = World.Get<Attachment>(weapon).AttachedTo;
        check(!bone.IsNull && World.GetName(bone) is "Weapon.R" or "Hand.R", $"[attachment-view] the staff '{World.GetName(weapon)}' is attached to '{World.GetName(bone)}'");
        var angle = Environment.GetEnvironmentVariable("AT_VIEW_ANGLE") ?? "front";
        var camera = angle == "side" ? (new Vector3(-1.7f, 1.25f, -2.3f), 90.0f, 8.0f) : (new Vector3(-0.45f, 1.25f, -3.6f), 8.0f, 6.0f);
        _app.Selected = Entity.Null;
        _app.SetEditorCamera(camera.Item1, camera.Item2, camera.Item3);
        ref var animator = ref World.Get<Animator>(girl);
        animator.Playing = false;
        var duration = animator.Clip?.Duration ?? 1.0f;
        var hold = float.TryParse(Environment.GetEnvironmentVariable("AT_VIEW_SECONDS"), out var s) ? s : 4.0f;
        float worst = 0;
        for (int k = 0; k < 4; k++)
        {
            World.Get<Animator>(girl).Time = duration * k / 4.0f;
            for (int i = 0; i < 3; i++) yield return 0;
            // 杖は手の骨と同じだけ動く : 骨から見た杖の位置が、どの時間でもずれと同じ
            var boneMatrix = World.Get<Transform>(bone).Matrix;
            Matrix4x4.Invert(boneMatrix, out var inverse);
            var local = Vector3.Transform(World.Get<Transform>(weapon).Matrix.Translation, inverse);
            worst = MathF.Max(worst, Vector3.Distance(local, World.Get<Attachment>(weapon).PositionOffset));
            Console.WriteLine($"[Test] attachment-view ready t={World.Get<Animator>(girl).Time:F3} ({k + 1}/4, {angle}) hand {boneMatrix.Translation} staff {World.Get<Transform>(weapon).Matrix.Translation}");
            var end = DateTime.Now.AddSeconds(hold);
            while (DateTime.Now < end) yield return 0;
        }
        check(worst < 1e-3f, $"[attachment-view] the staff keeps its offset from the hand in all 4 walk poses (worst {worst * 1000:F3} mm)");
    }
}
