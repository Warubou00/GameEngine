using System.Numerics;
using GameEngine.Fbx;

namespace GameEngine;

// ==========================================================================
// v7.5 ST1 : FBX のモデルをノードごとのエンティティにする (Place by Nodes)
//   root の子に、メッシュのあるノード 1 つにつき 1 つのエンティティ (名前 = ノードの名前) を作る
//     見た目のノード     : MeshRenderer (xxx.mod.fbx#ノード) + モデルのマテリアルのアセット
//     名前が _COL で終わる : Collider (Mesh) + Static (見た目は無い。当たりだけ)
//   位置 / 回転 / 大きさ = FBX のノードの世界の行列 (エンジンの空間)。#ノード で読んだ形はノードの空間なので、
//   Transform に入れないと Blender の FBX (ノードに -90 度の回転が付く) は横倒しになる
//   1 つのモデル (ファイルまるごと) で置くと、描く / 隠れて省く の単位が 1 つになり、大きなステージは画面の外でも全部描かれる
//   → ノードごとにすると、ブロックごとに省ける
//   v7.6 ST2 : 名前が _LOD1 / _LOD2 ... のノードは飛ばす (_LOD0 のノードの LOD として読まれる)。_LOD0 は名前から _LOD0 を取る
//   戻り値 = 作ったエンティティ (FBX の順)
// ==========================================================================
public static class ModelNodes
{
    /// <summary>当たりだけのノードの名前の終わり (大文字 / 小文字は見ない)</summary>
    public const string CollisionSuffix = "_COL";

    /// <summary>名前が _COL で終わるノードか (Collider にする)</summary>
    public static bool IsCollisionNode(string name) => name.EndsWith(CollisionSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>FBX のモデルのメッシュのあるノードの名前 (FBX の順。同じ名前は 1 つ目だけ)</summary>
    public static List<string> MeshNodeNames(AssetManager assets, string modelPath)
    {
        var names = new List<string>();
        if (FbxAsset.TypeOf(modelPath) != FbxAssetType.Model) return names;
        if (assets.GetStageImport(modelPath) != null && assets.GetStage(modelPath) is { } stage)   // v8.1 ST6 : ステージとして取り込んだ FBX
        {
            names.AddRange(stage.Chunks.Select(c => c.Name));
            if (stage.Collision != null) names.Add(StageImport.CollisionName(stage.BaseName));
            return names;
        }
        var fbx = assets.LoadFbx(modelPath);
        if (fbx.Scene is not { } scene || !fbx.IsValid) return names;
        foreach (var node in scene.OfKind("Model", "Mesh"))
            if (node.Children.Any(c => c.Child.Kind == "Geometry") && !names.Contains(node.Name)) names.Add(node.Name);
        return names;
    }

    public static List<Entity> Build(World world, AssetManager assets, Entity root, string modelPath)
    {
        var created = new List<Entity>();
        if (FbxAsset.TypeOf(modelPath) != FbxAssetType.Model) return created;
        var fbx = assets.LoadFbx(modelPath);
        if (fbx.Scene is not { } scene || !fbx.IsValid) return created;
        if (assets.GetStageImport(modelPath) != null && assets.GetStage(modelPath) is { } stage) return buildStage(world, assets, root, modelPath, stage);
        var space = FbxAnimationImporter.SpaceMatrix(scene);
        Matrix4x4.Invert(space, out var spaceInverse);
        var globals = new Dictionary<long, Matrix4x4>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in scene.OfKind("Model", "Mesh"))
        {
            if (!node.Children.Any(c => c.Child.Kind == "Geometry") || !done.Add(node.Name)) continue;   // #ノード は名前で引くので、同じ名前は 1 つ目だけ
            if (ModelLods.IsLowerLod(node.Name)) continue;   // v7.6 ST2 : LOD1 以降は本体 (_LOD0) と一緒に読まれる
            var (lodBase, lodLevel) = ModelLods.Split(node.Name);
            var name = lodLevel == 0 ? lodBase : node.Name;   // Rock_LOD0 → Rock (#Rock で Rock_LOD0 と LOD を読む)
            FbxAnimationImporter.Decompose(FbxAnimationImporter.ToEngine(FbxTransforms.Global(node, globals), space, spaceInverse), out var position, out var rotation, out var scale);
            Model model;
            try { model = assets.LoadModel($"{modelPath}#{name}"); }
            catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException) { Console.WriteLine($"[ModelNodes] {ex.Message}"); continue; }
            var part = world.CreateEntity(name);
            world.Add(part, new Transform { Position = position, Rotation = rotation, Scale = scale, Parent = root });
            if (IsCollisionNode(name))
            {
                if (assets.PhysicsLoaded) world.Add(part, Collider.FromMesh(assets.LoadCollisionMesh(model)));
                else Console.WriteLine($"[ModelNodes] {node.Name} : Physics.dll is not loaded, the collision node has no collider");
                world.Add(part, new Static());
            }
            else world.Add(part, new MeshRenderer(model) { Materials = assets.CreateModelMaterialAssets(model) });
            created.Add(part);
        }
        return created;
    }

    // v8.1 ST6 : ステージとして取り込んだ FBX : 塊ごと (位置 = 塊の中心) + 当たり用 (原点)
    private static List<Entity> buildStage(World world, AssetManager assets, Entity root, string modelPath, StageData stage)
    {
        var created = new List<Entity>();
        foreach (var chunk in stage.Chunks)
        {
            Model model;
            try { model = assets.LoadModel($"{modelPath}#{chunk.Name}"); }
            catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException) { Console.WriteLine($"[ModelNodes] {ex.Message}"); continue; }
            var part = world.CreateEntity(chunk.Name);
            world.Add(part, new Transform { Position = chunk.Center, Rotation = Quaternion.Identity, Scale = Vector3.One, Parent = root });
            world.Add(part, new MeshRenderer(model) { Materials = assets.CreateModelMaterialAssets(model) });
            created.Add(part);
        }
        if (stage.Collision != null)
        {
            var name = StageImport.CollisionName(stage.BaseName);
            try
            {
                var model = assets.LoadModel($"{modelPath}#{name}");
                var part = world.CreateEntity(name);
                world.Add(part, new Transform { Position = Vector3.Zero, Rotation = Quaternion.Identity, Scale = Vector3.One, Parent = root });
                if (assets.PhysicsLoaded) world.Add(part, Collider.FromMesh(assets.LoadCollisionMesh(model)));
                else Console.WriteLine($"[ModelNodes] {name} : Physics.dll is not loaded, the collision node has no collider");
                world.Add(part, new Static());
                created.Add(part);
            }
            catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException) { Console.WriteLine($"[ModelNodes] {ex.Message}"); }
        }
        return created;
    }
}
