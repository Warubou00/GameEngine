using System.Numerics;
using GameEngine.Fbx;

namespace GameEngine.Editor;

// ==========================================================================
// v7.5 ST1 : FBX のモデルをノードごとに置く (Place by Nodes) の確認 (--editor-test-section modelnodes。全体のテストにも入る)
//   FbxSamples.Pieces (Blender の書き出しと同じ形 : Y 上 / ノードに -90 度 / メッシュは Z 上) を置く
//   1. 根 (モデル名) の子に、メッシュのノードごとのエンティティ (FBX の順)
//   2. 見た目のノード : MeshRenderer (xxx.mod.fbx#ノード) とマテリアルのアセット / _COL : Collider (Mesh) + Static、MeshRenderer は無い
//   3. 世界での形の範囲 = Blender の (x, y, z) → エンジンの (x, z, y) + 根の位置 (横倒しにならない)。まるごと読んだ範囲とも合う
//   4. 元に戻す → 全部消える / やり直す → 戻る (#ノード の形と当たりのメッシュも読み直される)
//   5. メッシュの無いモデル (.obj) は今までどおり 1 つのモデルで置く
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string ModelNodesTestFolder = "Assets/_ModelNodesTest";

    private IEnumerable<int> modelNodes()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 2; i++) yield return 0;
        var world = World;
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        Directory.CreateDirectory(database.FullPath(ModelNodesTestFolder));
        var modelPath = $"{ModelNodesTestFolder}/Pieces.mod.fbx";
        File.WriteAllBytes(database.FullPath(modelPath), FbxSamples.Pieces());
        database.Refresh();
        var entry = database.Find(modelPath);
        check(entry is { Kind: AssetKind.FbxModel }, $"[modelnodes] the sample is an FBX model ({entry?.Kind})");
        if (entry == null) yield break;

        var origin = new Vector3(10, 0, 0);
        var root = _app.PlaceModelByNodes(entry, origin, Entity.Null);
        yield return 0;
        yield return 0;

        // ---------- 1. 根と子 ----------
        var names = FbxSamples.PieceNodes.Select(p => p.Name).ToArray();
        var children = world.Entities.Where(e => world.Has<Transform>(e) && world.Get<Transform>(e).Parent == root).ToList();
        check(world.IsAlive(root) && EditorApp.NameOf(world, root) == "Pieces" && world.Get<Transform>(root).Position == origin && !world.Has<MeshRenderer>(root),
              $"[modelnodes] root 'Pieces' at {origin} without a mesh ({(world.IsAlive(root) ? EditorApp.NameOf(world, root) : "none")})");
        check(children.Select(e => EditorApp.NameOf(world, e)).SequenceEqual(names),
              $"[modelnodes] one child per mesh node in FBX order : {string.Join(", ", children.Select(e => EditorApp.NameOf(world, e)))}");
        check(string.Join(",", ModelNodes.MeshNodeNames(assets, modelPath)) == string.Join(",", names), "[modelnodes] MeshNodeNames lists the 3 nodes");

        // ---------- 2. 見た目 / 当たり ----------
        foreach (var child in children)
        {
            var name = EditorApp.NameOf(world, child);
            if (ModelNodes.IsCollisionNode(name))
            {
                var collider = world.Has<Collider>(child) ? world.Get<Collider>(child) : default;
                check(world.Has<Collider>(child) && collider.Shape == ColliderShape.Mesh && collider.Mesh is { TriangleCount: 12 } && world.Has<Static>(child) && !world.Has<MeshRenderer>(child),
                      $"[modelnodes] '{name}' : Mesh collider ({collider.Mesh}) + Static, no MeshRenderer");
            }
            else
            {
                var renderer = world.Has<MeshRenderer>(child) ? world.Get<MeshRenderer>(child) : default;
                check(world.Has<MeshRenderer>(child) && renderer.Model.Path == $"{modelPath}#{name}" && renderer.Materials.Length == 1 && renderer.Materials[0] != null && !world.Has<Collider>(child),
                      $"[modelnodes] '{name}' : MeshRenderer {renderer.Model.Path} with material {renderer.Materials.FirstOrDefault()?.Path}");
            }
        }

        // ---------- 3. 世界での範囲 ----------
        var fbx = assets.LoadFbx(modelPath);
        (Vector3 Min, Vector3 Max) bounds(IEnumerable<Vector3> points) =>
            points.Aggregate((new Vector3(float.MaxValue), new Vector3(float.MinValue)), (b, p) => (Vector3.Min(b.Item1, p), Vector3.Max(b.Item2, p)));
        bool near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-3f;
        var union = new List<Vector3>();
        foreach (var (name, at, size) in FbxSamples.PieceNodes)
        {
            var child = children.FirstOrDefault(e => EditorApp.NameOf(world, e) == name);
            if (child.IsNull) continue;
            var part = FbxModelImporter.Import(fbx.Scene!, database.FullPath(modelPath), null, null, name);
            var matrix = world.Get<Transform>(child).Matrix;
            var placed = part.Positions.Select(p => Vector3.Transform(p, matrix)).ToList();
            union.AddRange(placed);
            var got = bounds(placed);
            var blenderMin = at - size * 0.5f;
            var blenderMax = at + size * 0.5f;
            var expectMin = origin + new Vector3(blenderMin.X, blenderMin.Z, blenderMin.Y);
            var expectMax = origin + new Vector3(blenderMax.X, blenderMax.Z, blenderMax.Y);
            check(near(got.Min, expectMin) && near(got.Max, expectMax), $"[modelnodes] '{name}' world bounds {got.Min}..{got.Max} (expected {expectMin}..{expectMax}, Blender (x, y, z) → (x, z, y))");
        }
        var whole = FbxModelImporter.Import(fbx.Scene!, database.FullPath(modelPath));
        var wholeBounds = bounds(whole.Positions.Select(p => p + origin));
        var unionBounds = bounds(union);
        check(near(unionBounds.Min, wholeBounds.Min) && near(unionBounds.Max, wholeBounds.Max) && whole.TriangleCount == 36,
              $"[modelnodes] all nodes together = the whole model ({unionBounds.Min}..{unionBounds.Max} vs {wholeBounds.Min}..{wholeBounds.Max})");

        // ---------- 4. 元に戻す / やり直す ----------
        var count = world.Entities.Count();
        _app.Undo();
        yield return 0;
        check(!world.IsAlive(root) && names.All(n => find(n).IsNull) && world.Entities.Count() == count - 4, $"[modelnodes] undo removes the root and the 3 nodes ({world.Entities.Count()} entities)");
        _app.Redo();
        yield return 0;
        yield return 0;
        var redoneCol = find("Pieces_COL");
        var redoneA = find("Piece_A");
        check(!find("Pieces").IsNull && world.Entities.Count() == count &&
              !redoneCol.IsNull && world.Has<Collider>(redoneCol) && world.Get<Collider>(redoneCol).Mesh is { TriangleCount: 12 } &&
              !redoneA.IsNull && world.Has<MeshRenderer>(redoneA) && world.Get<MeshRenderer>(redoneA).Model.Path == $"{modelPath}#Piece_A",
              $"[modelnodes] redo brings back the nodes (collider {(redoneCol.IsNull ? "none" : world.Get<Collider>(redoneCol).Mesh?.ToString())})");

        // ---------- 5. .obj は 1 つのモデル ----------
        var obj = database.Entries.FirstOrDefault(e => e.Kind == AssetKind.Model);
        if (obj != null)
        {
            var single = _app.PlaceModelByNodes(obj, Vector3.Zero, Entity.Null);
            check(world.IsAlive(single) && world.Has<MeshRenderer>(single) && !world.Entities.Any(e => world.Has<Transform>(e) && world.Get<Transform>(e).Parent == single),
                  $"[modelnodes] a non-FBX model ({obj.Path}) is placed as one model");
        }

        // 片付け
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        if (Directory.Exists(database.FullPath(ModelNodesTestFolder))) Directory.Delete(database.FullPath(ModelNodesTestFolder), true);
        if (File.Exists(database.FullPath(ModelNodesTestFolder) + ".meta")) File.Delete(database.FullPath(ModelNodesTestFolder) + ".meta");
        database.Refresh();
    }
}
