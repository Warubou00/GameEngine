using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v8.1 ST6 : ステージとして取り込む (--editor-test-section stageimport。全体のテストにも入る)
//   FbxSamples.StageHill (40 m 四方の起伏 18432 三角形、材質 2 つ) を 4 x 2 の塊 / LOD 3 つ / 当たり用に分ける
//   1. 設定 : .meta の "stage" を書く / 読む。書いただけでは処理しない (Ready でない)
//   2. 処理 (BeginStageImport → FinishStageImport) : Library/Imported に書く。塊 8 つ、LOD ごとの三角形の数
//   3. 隙間 : 塊ごとに LOD を変えたどの組み合わせ (3^8) でも、外周でない片側だけの辺が無い。境目の点は全部つぶせた
//   4. 形 : 材質の境目はまっすぐのまま / 起伏からのずれ (LOD0 / LOD2 / 当たり用) / 当たり用の外周は LOD0 と同じ
//   5. 同じ入力 → 同じキャッシュ (消して作り直すと同じバイト)
//   6. 読み込み : #StageHill_Chunk_0_0 は LOD 3 つ / #StageHill_COL / 無い塊は読めない
//   7. Place by Nodes : 塊 8 つ (位置 = 塊の中心) + StageHill_COL (Collider + Static)。描かれる / 遠くは粗い LOD
//   8. 設定を変えて Apply : 置いた塊が新しい LOD の数で作り直される (同じモデルの番号)
//   9. 設定を消す : 普通の FBX に戻る (ノード Hill)
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string StageTestFolder = "Assets/_StageImportTest";

    private IEnumerable<int> stageImport()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 2; i++) yield return 0;
        var world = World;
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var cacheFolder = Path.Combine(database.ProjectRoot, "Library", "Imported");
        var startTime = DateTime.Now.AddSeconds(-2);
        string[] newCacheFiles() => Directory.Exists(cacheFolder) ? Directory.GetFiles(cacheFolder, "*.stage").Where(f => File.GetLastWriteTime(f) >= startTime).OrderBy(f => f).ToArray() : [];

        Directory.CreateDirectory(database.FullPath(StageTestFolder));
        var modelPath = $"{StageTestFolder}/StageHill.mod.fbx";
        File.WriteAllBytes(database.FullPath(modelPath), FbxSamples.StageHill());
        database.Refresh();
        const string baseName = "StageHill";

        // ---------- 1. 設定 ----------
        check(assets.GetStageImport(modelPath) == null && ModelNodes.MeshNodeNames(assets, modelPath).SequenceEqual(["Hill"]), "[stage] a plain FBX has no stage settings (node Hill)");
        var settings = new StageImportSettings { GridX = 4, GridZ = 2, Detail = 0.5f, Lods = [0.3f, 0.3f], Collision = 0.2f };
        check(assets.SetStageImport(modelPath, settings), "[stage] SetStageImport writes the .meta");
        var meta = File.ReadAllText(database.FullPath(modelPath) + ".meta");
        var readBack = assets.GetStageImport(modelPath);
        check(meta.Contains("\"stage\"") && readBack?.Key == settings.Key, $"[stage] the .meta has \"stage\" and reads back ({readBack?.Key})");
        check(!assets.IsStageImportReady(modelPath), "[stage] writing the settings does not process (not ready)");

        // ---------- 2. 処理 ----------
        StageImportJob job = assets.BeginStageImport(modelPath);
        var waited = 0;
        while (!job.IsDone && waited++ < 3000) yield return 0;
        var finished = assets.FinishStageImport(job);
        check(finished && job.Result != null && assets.IsStageImportReady(modelPath), $"[stage] processed in the background ({job.Error ?? "ok"}, {job.Result?.ProcessMilliseconds:F0} ms)");
        var cacheFiles = newCacheFiles();
        check(cacheFiles.Length == 1, $"[stage] written to Library/Imported ({cacheFiles.Length} files)");
        var stage = job.Result!;
        var source = FbxSamples.StageHillQuads * FbxSamples.StageHillQuads * 2;
        var names = Enumerable.Range(0, 2).SelectMany(z => Enumerable.Range(0, 4).Select(x => StageImport.ChunkName(baseName, x, z))).ToHashSet();
        check(stage.Chunks.Count == 8 && stage.Chunks.All(c => names.Contains(c.Name) && c.Levels.Count == 3 && c.Levels.All(l => l.TriangleCount > 0)),
              $"[stage] 8 chunks with 3 LODs ({string.Join(", ", stage.Chunks.Select(c => $"{c.Name}:{string.Join("/", c.Levels.Select(l => l.TriangleCount))}"))})");
        int t0 = stage.TriangleCount(0), t1 = stage.TriangleCount(1), t2 = stage.TriangleCount(2);
        check(t0 > source * 0.4 && t0 < source * 0.6 && t1 < t0 * 0.45 && t2 < t1 * 0.45 && t2 > 0,
              $"[stage] triangles follow the settings ({source:N0} → LOD0 {t0:N0} / LOD1 {t1:N0} / LOD2 {t2:N0})");
        check(stage.Collision != null && stage.Collision.TriangleCount > t0 * 0.12 && stage.Collision.TriangleCount < t0 * 0.3,
              $"[stage] collision mesh ({stage.Collision?.TriangleCount:N0} triangles, 20 % of LOD0)");

        // ---------- 3. 隙間 ----------
        // 塊ごと / LOD ごとの片側だけの辺 (元の点の番号で)
        var half = FbxSamples.StageHillSize * 0.01f * 0.5f;
        var open = new List<HashSet<long>[]>();
        var outer = new HashSet<long>();
        foreach (var chunk in stage.Chunks)
        {
            var perLevel = new HashSet<long>[chunk.Levels.Count];
            for (int k = 0; k < chunk.Levels.Count; k++)
            {
                var mesh = chunk.Levels[k];
                var counts = new Dictionary<long, int>();
                for (int t = 0; t < mesh.TriangleCount; t++)
                    for (int e = 0; e < 3; e++)
                    {
                        int ia = (int)mesh.Indices[t * 3 + e], ib = (int)mesh.Indices[t * 3 + (e + 1) % 3];
                        int a = mesh.SourceVertices[ia], b = mesh.SourceVertices[ib];
                        var key = a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a;
                        counts[key] = counts.GetValueOrDefault(key) + 1;
                        bool edgeOfWorld(Vector3 p) => MathF.Abs(MathF.Abs(p.X) - half) < 1e-3f || MathF.Abs(MathF.Abs(p.Z) - half) < 1e-3f;
                        Vector3 pa = mesh.Positions[ia] + chunk.Center, pb = mesh.Positions[ib] + chunk.Center;
                        if (edgeOfWorld(pa) && edgeOfWorld(pb) && (MathF.Abs(pa.X - pb.X) < 1e-3f || MathF.Abs(pa.Z - pb.Z) < 1e-3f)) outer.Add(key);
                    }
                perLevel[k] = counts.Where(kv => kv.Value == 1).Select(kv => kv.Key).ToHashSet();
            }
            open.Add(perLevel);
        }
        var combos = (int)Math.Pow(3, stage.Chunks.Count);
        var worst = 0;
        for (int combo = 0; combo < combos; combo++)
        {
            var seen = new Dictionary<long, int>();
            var c = combo;
            for (int i = 0; i < stage.Chunks.Count; i++, c /= 3)
                foreach (var key in open[i][c % 3]) seen[key] = seen.GetValueOrDefault(key) + 1;
            worst = Math.Max(worst, seen.Count(kv => kv.Value == 1 && !outer.Contains(kv.Key)));
        }
        check(worst == 0 && stage.RemainingChain == 0, $"[stage] no gaps between chunks in any of the {combos} LOD mixes (worst {worst} open edges, {stage.RemainingChain} border points left)");

        // ---------- 4. 形 ----------
        // FBX (cm、右手) → エンジン (m) の向き : 元の点と同じになる (±x, ±z) を探す
        float hill(float x, float z) => FbxSamples.StageHillHeight(x * 100.0f, z * 100.0f) * 0.01f;
        var probe = stage.Chunks[0].Levels[0];
        var sx = 1.0f; var sz = 1.0f; var swap = false; var bestFit = float.MaxValue;
        foreach (var flip in new[] { false, true })
            foreach (var (fx, fz) in new[] { (1f, 1f), (1f, -1f), (-1f, 1f), (-1f, -1f) })
            {
                var fit = 0.0f;
                for (int i = 0; i < Math.Min(20, probe.Positions.Length); i++)
                {
                    var p = probe.Positions[i] + stage.Chunks[0].Center;
                    fit += MathF.Abs(p.Y - (flip ? hill(p.Z * fz, p.X * fx) : hill(p.X * fx, p.Z * fz)));
                }
                if (fit < bestFit) { bestFit = fit; sx = fx; sz = fz; swap = flip; }
            }
        float hillAt(float x, float z) => swap ? hill(z * sz, x * sx) : hill(x * sx, z * sz);
        var border = (-0.5f + 1.0f / 3.0f) * FbxSamples.StageHillSize * 0.01f;   // 材質の境目 (FBX の x)
        var straight = true;
        var bothMaterials = false;
        foreach (var chunk in stage.Chunks)
            foreach (var mesh in chunk.Levels)
            {
                foreach (var (material, first, count) in mesh.SubMeshes)
                {
                    var rock = stage.MaterialNames[material] == "Rock";
                    for (int i = first; i < first + count; i += 3)
                    {
                        var centroid = (mesh.Positions[mesh.Indices[i]] + mesh.Positions[mesh.Indices[i + 1]] + mesh.Positions[mesh.Indices[i + 2]]) / 3.0f + chunk.Center;
                        var fbxX = swap ? centroid.Z * sz : centroid.X * sx;
                        straight &= rock ? fbxX < border + 1e-3f : fbxX > border - 1e-3f;
                    }
                }
                bothMaterials |= mesh.SubMeshes.Length == 2 && mesh == chunk.Levels[^1];
            }
        check(straight && bothMaterials, $"[stage] the material border stays a straight line in every LOD (axes fit {bestFit:G3})");
        // 起伏からのずれ (塊の上の点で、その LOD の三角形の高さ - 起伏)
        float error(Func<Vector2, float?> heightAt)
        {
            var random = new Random(3);
            var max = 0.0f;
            for (int i = 0; i < 300; i++)
            {
                var x = (random.NextSingle() * 2 - 1) * half * 0.98f; var z = (random.NextSingle() * 2 - 1) * half * 0.98f;
                if (heightAt(new Vector2(x, z)) is { } y) max = MathF.Max(max, MathF.Abs(y - hillAt(x, z)));
            }
            return max;
        }
        float? surface(IEnumerable<(StageMesh Mesh, Vector3 Offset)> meshes, Vector2 at)
        {
            foreach (var (mesh, offset) in meshes)
                for (int t = 0; t < mesh.TriangleCount; t++)
                {
                    Vector3 a = mesh.Positions[mesh.Indices[t * 3]] + offset, b = mesh.Positions[mesh.Indices[t * 3 + 1]] + offset, c = mesh.Positions[mesh.Indices[t * 3 + 2]] + offset;
                    float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                    if (MathF.Abs(d) < 1e-9f) continue;
                    float w0 = ((b.Z - c.Z) * (at.X - c.X) + (c.X - b.X) * (at.Y - c.Z)) / d, w1 = ((c.Z - a.Z) * (at.X - c.X) + (a.X - c.X) * (at.Y - c.Z)) / d, w2 = 1 - w0 - w1;
                    if (w0 >= -1e-5f && w1 >= -1e-5f && w2 >= -1e-5f) return w0 * a.Y + w1 * b.Y + w2 * c.Y;
                }
            return null;
        }
        var e0 = error(p => surface(stage.Chunks.Select(c => (c.Levels[0], c.Center)), p));
        var e2 = error(p => surface(stage.Chunks.Select(c => (c.Levels[2], c.Center)), p));
        var ec = error(p => surface([(stage.Collision!, Vector3.Zero)], p));
        check(e0 < 0.1f && e2 < 1.0f && ec < 0.5f && e0 <= e2, $"[stage] the shape follows the hill (max error LOD0 {e0:F3} m / LOD2 {e2:F3} m / collision {ec:F3} m)");
        Vector3 boundsMin(IEnumerable<Vector3> points) => points.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        Vector3 boundsMax(IEnumerable<Vector3> points) => points.Aggregate(new Vector3(float.MinValue), Vector3.Max);
        var lodPoints = stage.Chunks.SelectMany(c => c.Levels[0].Positions.Select(p => p + c.Center)).ToList();
        var colMin = boundsMin(stage.Collision!.Positions); var colMax = boundsMax(stage.Collision.Positions);
        var lodMin = boundsMin(lodPoints); var lodMax = boundsMax(lodPoints);
        check(MathF.Abs(colMin.X - lodMin.X) < 1e-3f && MathF.Abs(colMin.Z - lodMin.Z) < 1e-3f && MathF.Abs(colMax.X - lodMax.X) < 1e-3f && MathF.Abs(colMax.Z - lodMax.Z) < 1e-3f,
              $"[stage] the collision mesh keeps the outline ({colMin} - {colMax})");

        // ---------- 5. 同じ入力 → 同じキャッシュ ----------
        var firstBytes = File.ReadAllBytes(cacheFiles[0]);
        File.Delete(cacheFiles[0]);
        job = assets.BeginStageImport(modelPath);
        waited = 0;
        while (!job.IsDone && waited++ < 3000) yield return 0;
        assets.FinishStageImport(job);
        var again = File.Exists(cacheFiles[0]) ? File.ReadAllBytes(cacheFiles[0]) : [];
        // 処理の時間 (ProcessMilliseconds) だけは違うので、そこを飛ばして比べる
        static byte[] withoutTime(byte[] bytes, int nameBytes) => bytes.Length > nameBytes + 8 ? bytes.Take(nameBytes).Concat(bytes.Skip(nameBytes + 8)).ToArray() : bytes;
        var header = 4 + 4 + 1 + baseName.Length + 1 + System.Text.Encoding.UTF8.GetByteCount(settings.Key) + 12;
        check(again.Length == firstBytes.Length && withoutTime(again, header).AsSpan().SequenceEqual(withoutTime(firstBytes, header)),
              $"[stage] processing again gives the same cache ({again.Length:N0} bytes)");
        stage = job.Result ?? stage;

        // ---------- 6. 読み込み ----------
        var chunkModel = assets.LoadModel($"{modelPath}#{StageImport.ChunkName(baseName, 0, 0)}");
        var lods = assets.GetLods(chunkModel);
        var chunk00 = stage.FindChunk(StageImport.ChunkName(baseName, 0, 0))!;
        check(chunkModel.IsValid && assets.GetLodCount(chunkModel) == 3 && lods != null && lods.Triangles.SequenceEqual(chunk00.Levels.Select(l => l.TriangleCount)),
              $"[stage] #{StageImport.ChunkName(baseName, 0, 0)} loads with 3 LODs ({string.Join("/", lods?.Triangles ?? [])})");
        var colModel = assets.LoadModel($"{modelPath}#{StageImport.CollisionName(baseName)}");
        check(colModel.IsValid && assets.GetLodCount(colModel) == 1, $"[stage] #{StageImport.CollisionName(baseName)} loads");
        var missing = false;
        try { assets.LoadModel($"{modelPath}#{StageImport.ChunkName(baseName, 9, 9)}"); }
        catch (InvalidDataException) { missing = true; }
        check(missing, "[stage] a chunk outside the grid does not load");

        // ---------- 7. Place by Nodes ----------
        check(ModelNodes.MeshNodeNames(assets, modelPath).Count == 9, "[stage] node names = 8 chunks + collision");
        var root = world.CreateEntity("StageHill");
        world.Add(root, new Transform());
        var parts = ModelNodes.Build(world, assets, root, modelPath);
        var chunkParts = parts.Where(e => world.Has<MeshRenderer>(e)).ToList();
        var colPart = parts.FirstOrDefault(e => EditorApp.NameOf(world, e) == StageImport.CollisionName(baseName));
        var centersOk = chunkParts.All(e => stage.FindChunk(EditorApp.NameOf(world, e)) is { } c && world.Get<Transform>(e).Position == c.Center);
        check(parts.Count == 9 && chunkParts.Count == 8 && centersOk && world.IsAlive(colPart) && world.Has<Static>(colPart) && !world.Has<MeshRenderer>(colPart),
              $"[stage] Place by Nodes : 8 chunks at their centers + collision ({parts.Count} objects)");
        if (world.Has<Collider>(colPart))
            check(world.Get<Collider>(colPart) is { Shape: ColliderShape.Mesh, Mesh: { } m } && m.TriangleCount == stage.Collision!.TriangleCount, "[stage] the collision object has the mesh collider");
        _app.SetEditorCamera(new Vector3(0, 8, -30), 0, 15);
        for (int i = 0; i < 10; i++) yield return 0;
        var drawn = profilerValue("Camera triangles drawn");
        var nearLods = chunkParts.Select(e => world.Get<MeshRenderer>(e).CurrentLod).ToArray();
        _app.SetEditorCamera(new Vector3(0, 300, -300), 0, 45);
        for (int i = 0; i < 10; i++) yield return 0;
        var farLods = chunkParts.Select(e => world.Get<MeshRenderer>(e).CurrentLod).ToArray();
        check(drawn > 0 && farLods.All(l => l == 2) && nearLods.Min() == 0, $"[stage] drawn ({drawn:N0} tris), near LOD {string.Join("", nearLods)} / far LOD {string.Join("", farLods)}");

        // ---------- 8. 設定を変えて Apply ----------
        var placedModel = world.Get<MeshRenderer>(chunkParts[0]).Model;
        settings.Lods = [0.3f];
        assets.SetStageImport(modelPath, settings);
        check(!assets.IsStageImportReady(modelPath), "[stage] changed settings are not ready until Apply");
        job = assets.BeginStageImport(modelPath);
        waited = 0;
        while (!job.IsDone && waited++ < 3000) yield return 0;
        assets.FinishStageImport(job);
        for (int i = 0; i < 3; i++) yield return 0;
        var rebuilt = world.Get<MeshRenderer>(chunkParts[0]).Model;
        check(rebuilt.Equals(placedModel) && assets.GetLodCount(rebuilt) == 2, $"[stage] Apply rebuilds the placed chunks (LODs {assets.GetLodCount(rebuilt)})");

        // ---------- 9. 設定を消す ----------
        check(assets.SetStageImport(modelPath, null) && !File.ReadAllText(database.FullPath(modelPath) + ".meta").Contains("\"stage\"") &&
              ModelNodes.MeshNodeNames(assets, modelPath).SequenceEqual(["Hill"]), "[stage] removing the settings makes it a plain FBX again");

        // 片付け
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        assets.UnloadUnused(world);
        yield return 0;
        foreach (var f in newCacheFiles()) File.Delete(f);
        if (Directory.Exists(database.FullPath(StageTestFolder))) Directory.Delete(database.FullPath(StageTestFolder), true);
        if (File.Exists(database.FullPath(StageTestFolder) + ".meta")) File.Delete(database.FullPath(StageTestFolder) + ".meta");
        database.Refresh();
    }
}
