using System.Numerics;
using GameEngine.Fbx;

namespace GameEngine.Editor;

// ==========================================================================
// v7.6 ST2 : メッシュの LOD の確認 (--editor-test-section lod。全体のテストにも入る)
//   FbxSamples.LodRock (Rock_LOD0 / LOD1 / LOD2 と LOD の無い Plain) を使う
//   1. 読み込み : #Rock / #Rock_LOD0 は LOD 2 つ (三角形 512 / 128 / 32)、#Rock_LOD1 は LOD 無し、まるごとも LOD 2 つ (Plain はどの LOD にも入る)
//      LOD のサブメッシュは LOD0 のマテリアルの並び (LOD1 は逆の並びを名前で直す / LOD2 の Moss は空)
//   2. 選び方 (計算だけ) : 画面の高さの割合 / 粗くする値 / 戻る時の余裕 (Hysteresis) / 倍率
//   3. Place by Nodes : Rock (#Rock) と Plain だけ (_LOD1 / _LOD2 は置かない)
//   4. 距離で切り替わる (エディターのカメラ)。近い 0 / 中 1 / 遠い 2、余裕の中では戻らない、近づくと戻る
//      C++ の描画リスト : LOD2 は Moss のサブメッシュが空なので描く項目が 1 つ減る
//   5. Lod Bias / Force LOD (シーンに保存しない) / LOD の無い Plain は 0
//   6. 切り替えの値 (.meta の "lod") を書く / 既定に戻すと消える / 読み直しても LOD は残る
//   7. 1000 個の時間 / 消すと LOD の形も解放される
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string MeshLodTestFolder = "Assets/_MeshLodTest";

    private IEnumerable<int> meshLod()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 2; i++) yield return 0;
        var world = World;
        var database = _app.Database;
        var engine = _app.Engine;
        var assets = engine.Assets;
        var bias = ProjectSettings.Current.Rendering.LodBias;
        var shadowLodOffset = ProjectSettings.Current.Rendering.Shadows.LodOffset;
        ProjectSettings.Current.Rendering.LodBias = 1.0f;
        ProjectSettings.Current.Rendering.Shadows.LodOffset = 0;   // v7.7 : 影だけの形を描画リストに入れない (項目の数を比べるため。影の LOD は shadowlod で確かめる)
        Directory.CreateDirectory(database.FullPath(MeshLodTestFolder));
        var modelPath = $"{MeshLodTestFolder}/LodRock.mod.fbx";
        File.WriteAllBytes(database.FullPath(modelPath), FbxSamples.LodRock());
        database.Refresh();
        var entry = database.Find(modelPath);
        check(entry is { Kind: AssetKind.FbxModel }, $"[lod] the sample is an FBX model ({entry?.Kind})");
        if (entry == null) yield break;
        var tris = FbxSamples.LodRockTriangles;

        // ---------- 1. 読み込み ----------
        var rock = assets.LoadModel($"{modelPath}#Rock");
        var info = assets.GetLods(rock);
        check(info != null && info.Levels.Length == 2 && info.Triangles.SequenceEqual(tris) && assets.GetLodCount(rock) == 3,
              $"[lod] #Rock : LOD0 + 2 LODs, triangles {(info != null ? string.Join(" / ", info.Triangles) : "none")} (expected {string.Join(" / ", tris)})");
        check(rock.SubMeshCount == 2 && info != null && info.Levels.All(l => l.SubMeshCount == 2), $"[lod] every LOD has LOD0's 2 sub meshes ({string.Join(", ", info?.Levels.Select(l => l.SubMeshCount) ?? [])})");
        bool sameColor(Vector4 a, Vector3 b) => Vector3.Distance(new Vector3(a.X, a.Y, a.Z), b) < 0.02f;
        var m0 = assets.GetModelMaterials(rock);
        check(m0.Count == 2 && m0[0].Name == "Stone" && m0[1].Name == "Moss", $"[lod] LOD0 sub meshes : {string.Join(", ", m0.Select(m => m.Name))}");
        if (info != null && info.Levels.Length == 2)
        {
            var m1 = assets.GetModelMaterials(info.Levels[0]);
            var m2 = assets.GetModelMaterials(info.Levels[1]);
            check(m1.Count == 2 && sameColor(m1[0].Color, FbxSamples.LodStoneColor) && sameColor(m1[1].Color, FbxSamples.LodMossColor),
                  $"[lod] LOD1 (written as Moss, Stone) is put in LOD0's order Stone, Moss ({string.Join(", ", m1.Select(m => m.Color))})");
            check(m2.Count >= 1 && sameColor(m2[0].Color, FbxSamples.LodStoneColor), $"[lod] LOD2 sub mesh 0 is Stone ({string.Join(", ", m2.Select(m => m.Color))}); Moss is empty");
            check(info.Radius > 1.3f && info.Radius < 1.5f, $"[lod] bounding radius {info.Radius:F3} (2 m square)");
        }
        var rock0 = assets.LoadModel($"{modelPath}#Rock_LOD0");
        check(assets.GetLodCount(rock0) == 3, $"[lod] #Rock_LOD0 also has the LODs ({assets.GetLodCount(rock0)})");
        var rock1 = assets.LoadModel($"{modelPath}#Rock_LOD1");
        check(assets.GetLods(rock1) == null && assets.GetModelMaterials(rock1).Count == 2, "[lod] #Rock_LOD1 alone : no LOD");
        var whole = assets.LoadModel(modelPath);
        var wholeInfo = assets.GetLods(whole);
        check(wholeInfo != null && wholeInfo.Triangles.SequenceEqual(tris.Select(t => t + 12)), $"[lod] the whole file : LOD triangles {(wholeInfo != null ? string.Join(" / ", wholeInfo.Triangles) : "none")} (Plain's 12 in every LOD)");
        var plain = assets.LoadModel($"{modelPath}#Plain");
        check(assets.GetLods(plain) == null && assets.GetLodCount(plain) == 1, "[lod] #Plain has no LOD");

        // ---------- 2. 選び方 (計算) ----------
        float[] heights = [0.4f, 0.15f];
        check(ModelLods.Select(heights, 2, 0.5f, 0) == 0 && ModelLods.Select(heights, 2, 0.3f, 0) == 1 && ModelLods.Select(heights, 2, 0.1f, 0) == 2,
              "[lod] Select : 0.5 → 0, 0.3 → 1, 0.1 → 2");
        check(ModelLods.Select(heights, 2, 0.42f, 1) == 1 && ModelLods.Select(heights, 2, 0.45f, 1) == 0 && ModelLods.Select(heights, 2, 0.16f, 2) == 2 && ModelLods.Select(heights, 2, 0.17f, 2) == 1,
              "[lod] Select : going back to a finer LOD needs 10 % more (0.42 stays 1, 0.45 → 0)");
        check(ModelLods.Select(heights, 2, 0.3f, 0, 2.0f) == 0 && ModelLods.Select(heights, 2, 0.3f, 0, 0.4f) == 2 && ModelLods.Select(heights, 2, 0.3f, 0, 0.5f) == 1 && ModelLods.Select(heights, 1, 0.01f, 0) == 1,
              "[lod] Select : bias 2 keeps LOD0, bias 0.4 gives LOD2 (0.5 : exactly 0.15 is still LOD1), never above the LOD count");
        check(MathF.Abs(ModelLods.ScreenHeight(1.0f, 10.0f, 2.0f, false) - 0.2f) < 1e-5f && MathF.Abs(ModelLods.ScreenHeight(1.0f, 100.0f, 0.1f, true) - 0.1f) < 1e-5f,
              "[lod] ScreenHeight : radius × M22 / distance (orthographic : radius × M22)");
        check(ModelLods.Split("Rock_LOD12").Level == -1 && ModelLods.Split("Rock_lod2") == ("Rock", 2) && ModelLods.Split("_LOD1").Level == -1 && ModelLods.Split("Rock_LODx").Level == -1,
              "[lod] Split : _LOD0〜7 only (case ignored)");

        // ---------- 3. Place by Nodes ----------
        var root = _app.PlaceModelByNodes(entry, Vector3.Zero, Entity.Null);
        yield return 0;
        yield return 0;
        var children = world.Entities.Where(e => world.Has<Transform>(e) && world.Get<Transform>(e).Parent == root).ToList();
        var childNames = children.Select(e => EditorApp.NameOf(world, e)).ToList();
        check(childNames.SequenceEqual(["Rock", "Plain"]), $"[lod] Place by Nodes : {string.Join(", ", childNames)} (no _LOD1 / _LOD2)");
        var rockEntity = find("Rock");
        var plainEntity = find("Plain");
        if (rockEntity.IsNull || plainEntity.IsNull) yield break;
        check(world.Get<MeshRenderer>(rockEntity).Model.Path == $"{modelPath}#Rock" && assets.GetLodCount(world.Get<MeshRenderer>(rockEntity).Model) == 3,
              $"[lod] Rock uses {world.Get<MeshRenderer>(rockEntity).Model.Path} with 3 LODs");
        var rockCenter = world.Get<Transform>(rockEntity).WorldPosition;
        check(Vector3.Distance(rockCenter, new Vector3(5, 0, 0)) < 1e-3f, $"[lod] Rock is at {rockCenter}");

        // ---------- 4. 距離で切り替わる ----------
        // エディターのカメラ (視野 1 rad。M22 = 1 / tan(0.5)) から、割合 h になる距離 = 半径 × M22 / h
        var m22 = 1.0f / MathF.Tan(0.5f);
        var radius = info?.Radius ?? 1.4f;
        float distanceFor(float h) => radius * m22 / h;
        var center = rockCenter + (info?.Center ?? Vector3.Zero);
        IEnumerable<int> lookFrom(float distance)
        {
            _app.SetEditorCamera(center - new Vector3(0, 0, distance), 0, 0);
            for (int i = 0; i < 3; i++) yield return 0;
        }
        int lodOf(Entity e) => world.Get<MeshRenderer>(e).CurrentLod;
        foreach (var s in lookFrom(distanceFor(0.6f))) yield return s;
        var itemsNear = engine.DrawItemCount();
        check(lodOf(rockEntity) == 0 && engine.MeshLodObjects >= 1, $"[lod] near (height 0.6) : LOD {lodOf(rockEntity)} ({engine.MeshLodObjects} LOD objects)");
        foreach (var s in lookFrom(distanceFor(0.3f))) yield return s;
        check(lodOf(rockEntity) == 1, $"[lod] middle (height 0.3) : LOD {lodOf(rockEntity)}");
        foreach (var s in lookFrom(distanceFor(0.1f))) yield return s;
        var itemsFar = engine.DrawItemCount();
        check(lodOf(rockEntity) == 2, $"[lod] far (height 0.1) : LOD {lodOf(rockEntity)}");
        check(itemsFar == itemsNear - 1, $"[lod] C++ draws one item less at LOD2 (Moss is empty) : {itemsNear} → {itemsFar}");
        foreach (var s in lookFrom(distanceFor(0.16f))) yield return s;
        check(lodOf(rockEntity) == 2, $"[lod] a bit nearer (0.16, inside the 10 % margin) : stays LOD {lodOf(rockEntity)}");
        foreach (var s in lookFrom(distanceFor(0.42f))) yield return s;
        check(lodOf(rockEntity) == 1, $"[lod] 0.42 : LOD {lodOf(rockEntity)} (LOD1 → LOD0 needs 0.44)");
        foreach (var s in lookFrom(distanceFor(0.6f))) yield return s;
        check(lodOf(rockEntity) == 0 && engine.DrawItemCount() == itemsNear, $"[lod] near again : LOD {lodOf(rockEntity)}, {engine.DrawItemCount()} items");
        check(lodOf(plainEntity) == 0, "[lod] Plain (no LOD) stays 0");

        // ---------- 5. Lod Bias / Force LOD ----------
        foreach (var s in lookFrom(distanceFor(0.3f))) yield return s;
        ProjectSettings.Current.Rendering.LodBias = 2.0f;
        for (int i = 0; i < 3; i++) yield return 0;
        check(lodOf(rockEntity) == 0, $"[lod] Lod Bias 2 at height 0.3 : LOD {lodOf(rockEntity)} (finer)");
        ProjectSettings.Current.Rendering.LodBias = 0.4f;
        for (int i = 0; i < 3; i++) yield return 0;
        check(lodOf(rockEntity) == 2, $"[lod] Lod Bias 0.4 at height 0.3 : LOD {lodOf(rockEntity)} (coarser)");
        ProjectSettings.Current.Rendering.LodBias = 1.0f;
        for (int i = 0; i < 3; i++) yield return 0;
        world.Get<MeshRenderer>(rockEntity).ForceLod = 2;
        foreach (var s in lookFrom(distanceFor(0.6f))) yield return s;
        check(lodOf(rockEntity) == 2, $"[lod] Force LOD 2 near the camera : LOD {lodOf(rockEntity)}");
        world.Get<MeshRenderer>(rockEntity).ForceLod = 9;
        for (int i = 0; i < 2; i++) yield return 0;
        check(lodOf(rockEntity) == 2, "[lod] Force LOD above the count : the coarsest (2)");
        var saved = SceneSerializer.SaveComponent(world, rockEntity, typeof(MeshRenderer));
        check(!saved.Contains("ForceLod", StringComparison.OrdinalIgnoreCase) && !saved.Contains("CurrentLod", StringComparison.OrdinalIgnoreCase), "[lod] Force LOD / Current LOD are not saved in the scene");
        world.Get<MeshRenderer>(rockEntity).ForceLod = -1;
        for (int i = 0; i < 2; i++) yield return 0;
        check(lodOf(rockEntity) == 0, $"[lod] Force LOD off : back to LOD {lodOf(rockEntity)}");

        // ---------- 6. 切り替えの値 (.meta) / 読み直し ----------
        var meta = database.FullPath(modelPath) + ".meta";
        check(assets.SetLodScreenHeights(modelPath, [0.8f, 0.5f]) && File.ReadAllText(meta).Contains("\"lod\"") && info != null && info.ScreenHeights.SequenceEqual([0.8f, 0.5f]),
              $"[lod] screen heights 0.8 / 0.5 are written to the .meta and used ({(info != null ? string.Join(", ", info.ScreenHeights) : "")})");
        for (int i = 0; i < 3; i++) yield return 0;
        check(lodOf(rockEntity) == 1, $"[lod] with LOD1 below 0.8, height 0.6 is LOD {lodOf(rockEntity)}");
        check(assets.GetLodScreenHeights(modelPath, 3).SequenceEqual([0.8f, 0.5f, ModelLods.DefaultScreenHeight(3)]), "[lod] GetLodScreenHeights reads the .meta (missing ones = default)");
        check(assets.SetLodScreenHeights(modelPath, [ModelLods.DefaultScreenHeight(1), ModelLods.DefaultScreenHeight(2)]) && !File.ReadAllText(meta).Contains("\"lod\"") && File.ReadAllText(meta).Contains("\"guid\""),
              "[lod] back to the defaults : \"lod\" is removed from the .meta (the guid stays)");
        var oldLevels = info?.Levels.ToArray() ?? [];
        check(assets.ReloadFbx(modelPath) && assets.GetLods(rock) is { } reloaded && reloaded.Levels.SequenceEqual(oldLevels),
              "[lod] ReloadFbx keeps the LODs in the same handles");
        for (int i = 0; i < 3; i++) yield return 0;
        check(lodOf(rockEntity) == 0, "[lod] still drawn after the reload");

        // ---------- 7. 1000 個 / 解放 ----------
        var many = new List<Entity>();
        var rockModel = world.Get<MeshRenderer>(rockEntity).Model;
        for (int i = 0; i < 1000; i++)
        {
            var e = world.CreateEntity($"LodMany{i}");
            world.Add(e, new Transform { Position = new Vector3((i % 40) * 3.0f, 0, (i / 40) * 3.0f + 20.0f) });
            world.Add(e, new MeshRenderer(rockModel));
            many.Add(e);
        }
        for (int i = 0; i < 5; i++) yield return 0;
        var times = new List<double>();
        for (int i = 0; i < 30; i++)
        {
            _app.SetEditorCamera(new Vector3(60, 5, -20 + i * 2.0f), 0, 0);   // 動かして選び直させる
            yield return 0;
            times.Add(engine.MeshLodMilliseconds);
        }
        var levels = many.GroupBy(lodOf).OrderBy(g => g.Key).Select(g => $"LOD{g.Key} {g.Count()}").ToList();
        var average = times.Skip(5).Average();
        check(engine.MeshLodObjects >= 1001 && average < 1.0, $"[lod] 1000 objects : {average:F3} ms a frame to choose ({string.Join(", ", levels)})");
        Console.WriteLine($"[lod] bench : {engine.MeshLodObjects} LOD objects, choose {average:F3} ms (max {times.Skip(5).Max():F3} ms), {string.Join(", ", levels)}");

        // 片付け
        ProjectSettings.Current.Rendering.LodBias = bias;
        ProjectSettings.Current.Rendering.Shadows.LodOffset = shadowLodOffset;
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        var lodModels = assets.LodModelCount;
        assets.UnloadUnused(world);
        check(assets.GetLods(rock) == null && assets.LodModelCount < lodModels, $"[lod] UnloadUnused frees the LODs too ({lodModels} → {assets.LodModelCount} models with LODs)");
        yield return 0;
        if (Directory.Exists(database.FullPath(MeshLodTestFolder))) Directory.Delete(database.FullPath(MeshLodTestFolder), true);
        if (File.Exists(database.FullPath(MeshLodTestFolder) + ".meta")) File.Delete(database.FullPath(MeshLodTestFolder) + ".meta");
        database.Refresh();
    }
}
