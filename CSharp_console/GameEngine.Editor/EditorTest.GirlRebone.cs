using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// girl-rebone : Package の SampleProject の見本シーンの Girl の骨を、今の Girl.skl.fbx の骨で作り直す (--project <SampleProject>)
//   2026-12-16 : Girl の骨を体に合わせて置き直し、スカートを 12 本にした。シーンには前の骨のエンティティ (前の休みの位置 / 前のスカート) が残るので、
//   Animator の付いた Girl の骨だけを消して作り直す。Girl に付けた物 (スクリプト / Attachment / BonePhysics / モデルの部品) と、他の物はそのまま
//   骨の下に骨でない物 (モデルの部品など) があれば Girl の根へ付け替えて残す
// ==========================================================================
internal sealed partial class EditorTest
{
    private static readonly string[] GirlReboneScenes = { "Assets/Scenes/fbx_girl.scene.json", "Assets/Scenes/toon_demo.scene.json", "Assets/Scenes/bonephysics_girl.scene.json" };

    private IEnumerable<int> girlRebone()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        _app.CloseToolWindowsForTest();
        var skeletonPath = $"{GirlFolder}/Girl.skl.fbx";
        if (database.Find(skeletonPath) == null)
        {
            Console.WriteLine("[girl-rebone] skipped : this project has no Girl (run with --project <Package/Project/SampleProject>)");
            yield break;
        }
        var skeleton = assets.LoadSkeleton(skeletonPath);
        foreach (var scenePath in GirlReboneScenes)
        {
            if (database.Find(scenePath) == null) { Console.WriteLine($"[girl-rebone] {scenePath} : not found"); continue; }
            _app.OpenScene(database.FullPath(scenePath));
            for (int i = 0; i < 3; i++) yield return 0;
            var roots = World.Entities.Where(e => World.Has<Animator>(e) && World.Get<Animator>(e).Skeleton is { } s &&
                                                  s.Path.Equals(skeletonPath, StringComparison.OrdinalIgnoreCase)).ToList();
            int rebuilt = 0;
            foreach (var root in roots)
            {
                // 骨 = 根の子孫で MeshRenderer の無い物。骨の下の部品は根へ
                var descendants = EditorWorld.WithDescendants(World, root).Where(e => e != root).ToList();
                var bones = descendants.Where(e => !World.Has<MeshRenderer>(e)).ToHashSet();
                foreach (var part in descendants.Where(e => World.Has<MeshRenderer>(e)))
                {
                    ref var t = ref World.Get<Transform>(part);
                    if (!bones.Contains(t.Parent)) continue;
                    var world = Hierarchy.GetWorldMatrix(World, part);
                    Matrix4x4.Invert(Hierarchy.GetWorldMatrix(World, root), out var rootInverse);
                    Matrix4x4.Decompose(world * rootInverse, out var scale, out var rotation, out var position);
                    (t.Parent, t.Position, t.Rotation, t.Scale) = (root, position, rotation, scale);
                    t.MarkDirty();
                    Console.WriteLine($"[girl-rebone] {scenePath} : moved {World.GetName(part)} from a bone to {World.GetName(root)}");
                }
                var unknown = bones.Where(e => skeleton.IndexOf(World.GetName(e)) < 0).Select(e => World.GetName(e)).ToList();
                foreach (var top in bones.Where(e => World.Get<Transform>(e).Parent == root).ToList()) Hierarchy.DestroyWithChildren(World, top);
                World.Get<Animator>(root).Skeleton = skeleton;
                var created = AnimationRig.Build(World, assets, root, skeleton, null);
                Console.WriteLine($"[girl-rebone] {scenePath} : {World.GetName(root)} {bones.Count} -> {created.Count} bones (removed {unknown.Count} not in the skeleton : {string.Join(", ", unknown.Take(12))}{(unknown.Count > 12 ? " ..." : "")})");
                rebuilt++;
            }
            yield return 0;
            _app.SaveSceneTo(database.FullPath(scenePath));
            database.Refresh();
            _app.OpenScene(database.FullPath(scenePath));
            for (int i = 0; i < 3; i++) yield return 0;
            var reopened = World.Entities.Where(e => World.Has<Animator>(e) && World.Get<Animator>(e).Skeleton?.Path.Equals(skeletonPath, StringComparison.OrdinalIgnoreCase) == true).ToList();
            var boneCounts = reopened.Select(r => EditorWorld.WithDescendants(World, r).Count(e => e != r && !World.Has<MeshRenderer>(e) && skeleton.IndexOf(World.GetName(e)) >= 0)).ToList();
            check(rebuilt == reopened.Count && boneCounts.All(c => c == skeleton.Bones.Count),
                  $"[girl-rebone] {scenePath} : {rebuilt} Girl(s) rebuilt with {skeleton.Bones.Count} bones (after reopening : {string.Join(" / ", boneCounts)})");
        }
    }
}
