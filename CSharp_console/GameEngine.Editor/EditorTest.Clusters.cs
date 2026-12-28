using System.Numerics;
using GameEngine.Fbx;

namespace GameEngine.Editor;

// ==========================================================================
// v7.8 ST5 : 塊 (クラスター / メッシュレット) の確認 (--editor-test-section cluster。全体のテストにも入る)
//   FbxSamples.ClusterShapes (Ground : 8192 三角形の格子 / Pillar : 円柱) を置き、GPU カリングの結果 (C++ の計測値) で比べる
//   "Camera triangles drawn" : カメラで描いた三角形 (カリングの後) / "Cluster draws" : 塊に分けた描画の数
//   1. 作り方 : 全部の三角形が 1 回ずつ / 塊は 124 個まで / 包み球が頂点を含む / 円錐の外に面が無い /
//               背向きと判定した塊は本当に全部背を向けている / 同じ形なら同じ結果
//   2. Library/Clusters に保存 (読み直しても同じ中身)
//   3. カメラ : 後ろ半分 (錐台の外) の塊を描かない (Ground) / 背を向けた側を描かない (Pillar)
//   4. 影 : 影の三角形が減る
//   5. Cluster Culling を切る : 塊に分けない (描く三角形は物ごと)。GPU カリングを切っても分けない
//   6. Clusters の表示 : 描画をつなげない (描画の数が増える)。戻すと元どおり
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string ClusterTestFolder = "Assets/_ClusterTest";

    private IEnumerable<int> clusterCulling()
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
        var graphics = engine.Graphics;
        var savedRendering = ProjectSettings.Current.Rendering;
        ProjectSettings.Current.Rendering.ClusterCulling = true;
        ProjectSettings.Current.Rendering.Shadows.Enabled = false;

        // ---------- 1. 作り方 ----------
        {
            var grid = FbxSamples.Grid(40, 1000);
            var positions = new float[grid.Positions.Count * 3];
            for (int i = 0; i < grid.Positions.Count; i++) { positions[i * 3] = grid.Positions[i].X; positions[i * 3 + 1] = grid.Positions[i].Y; positions[i * 3 + 2] = grid.Positions[i].Z; }
            // 少し曲げる (向きの違う面が混ざるように)
            for (int i = 0; i < grid.Positions.Count; i++) positions[i * 3 + 1] += MathF.Sin(positions[i * 3] * 0.01f) * 120.0f;
            var indices = new List<uint>();
            foreach (var p in grid.Polygons) { indices.AddRange([(uint)p[0], (uint)p[1], (uint)p[2], (uint)p[0], (uint)p[2], (uint)p[3]]); }
            var source = indices.ToArray();
            var (clusters, order) = MeshClusters.Build(positions, source);
            var triCount = source.Length / 3;
            var seen = new bool[triCount];
            var once = order.Length == triCount && order.All(t => t >= 0 && t < triCount && !seen[t] && (seen[t] = true));
            check(once, $"[cluster] every triangle is used once ({order.Length} of {triCount})");
            var next = 0;
            bool contiguous = true, sizes = true, spheres = true, cones = true;
            Vector3 vertex(int t, int k) { var v = (int)source[order[t] * 3 + k]; return new Vector3(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]); }
            foreach (var c in clusters)
            {
                contiguous &= c.FirstTriangle == next;
                next += c.TriangleCount;
                sizes &= c.TriangleCount is > 0 and <= MeshClusters.MaxTriangles;
                var cosSpread = c.ConeCutoff < 1.0f ? MathF.Sqrt(1.0f - c.ConeCutoff * c.ConeCutoff) : -2.0f;
                for (int t = c.FirstTriangle; t < c.FirstTriangle + c.TriangleCount; t++)
                {
                    Vector3 a = vertex(t, 0), b = vertex(t, 1), d = vertex(t, 2);
                    foreach (var v in new[] { a, b, d }) spheres &= Vector3.Distance(v, c.Center) <= c.Radius * 1.001f + 1e-3f;
                    var n = Vector3.Cross(b - a, d - a);
                    if (n.LengthSquared() > 1e-12f && c.ConeCutoff < 1.0f) cones &= Vector3.Dot(Vector3.Normalize(n), c.ConeAxis) >= cosSpread - 1e-3f;
                }
            }
            check(contiguous && next == triCount, $"[cluster] clusters follow each other ({clusters.Length} clusters, {next} triangles)");
            check(sizes, $"[cluster] each cluster has 1..{MeshClusters.MaxTriangles} triangles (average {triCount / (double)clusters.Length:F1})");
            check(spheres, "[cluster] each bounding sphere holds its vertices");
            check(cones, "[cluster] each face normal is inside the cluster's cone");
            // 背向きと判定した塊 : どの三角形も目から見て裏 (dot(n, 三角形 - 目) >= 0)
            var random = new Random(5);
            int backFacing = 0; var honest = true;
            for (int k = 0; k < 64; k++)
            {
                var eye = new Vector3(random.NextSingle() * 3000 - 1500, random.NextSingle() * 2000 - 1000, random.NextSingle() * 3000 - 1500);
                foreach (var c in clusters)
                {
                    if (!c.IsBackFacing(eye)) continue;
                    backFacing++;
                    for (int t = c.FirstTriangle; t < c.FirstTriangle + c.TriangleCount; t++)
                    {
                        Vector3 a = vertex(t, 0), b = vertex(t, 1), d = vertex(t, 2);
                        honest &= Vector3.Dot(Vector3.Cross(b - a, d - a), a - eye) >= -1e-2f;
                    }
                }
            }
            check(backFacing > 0 && honest, $"[cluster] clusters judged back-facing really face away ({backFacing} cluster checks from 64 eyes)");
            var (again, againOrder) = MeshClusters.Build(positions, source);
            check(again.SequenceEqual(clusters) && againOrder.SequenceEqual(order), "[cluster] the same mesh gives the same clusters");
        }

        // ---------- 2. 置く / Library/Clusters ----------
        Directory.CreateDirectory(database.FullPath(ClusterTestFolder));
        var modelPath = $"{ClusterTestFolder}/ClusterShapes.mod.fbx";
        File.WriteAllBytes(database.FullPath(modelPath), FbxSamples.ClusterShapes());
        database.Refresh();
        var cacheFolder = Path.Combine(database.ProjectRoot, "Library", "Clusters");
        var startTime = DateTime.Now.AddSeconds(-2);
        var ground = assets.LoadModel($"{modelPath}#Ground");
        var pillar = assets.LoadModel($"{modelPath}#Pillar");
        string[] newCacheFiles() => Directory.Exists(cacheFolder) ? Directory.GetFiles(cacheFolder, "*.clusters").Where(f => File.GetLastWriteTime(f) >= startTime).OrderBy(f => f).ToArray() : [];
        var written = newCacheFiles();
        var cacheOk = written.Length > 0 && written.All(f =>
        {
            using var reader = new BinaryReader(File.OpenRead(f));
            return reader.ReadUInt32() == 0x31544C43 && reader.ReadInt32() > 0 && reader.ReadInt32() > 0;
        });
        check(cacheOk, $"[cluster] the clusters are saved in Library/Clusters ({written.Length} files)");
        var before = written.ToDictionary(f => f, File.ReadAllBytes);
        foreach (var f in written) File.Delete(f);
        check(assets.ReloadFbx(modelPath), "[cluster] ReloadFbx");
        var rewritten = newCacheFiles();
        check(rewritten.Length == before.Count && rewritten.All(f => before.TryGetValue(f, out var old) && old.AsSpan().SequenceEqual(File.ReadAllBytes(f))),
              $"[cluster] building again writes the same cache ({rewritten.Length} files)");

        (double Drawn, double ClusterDraws, double Draws, double Shadow) measure() =>
            (profilerValue("Camera triangles drawn"), profilerValue("Cluster draws"), profilerValue("Camera draws"), profilerValue("Shadow triangles"));
        IEnumerable<int> settle() { for (int i = 0; i < 10; i++) yield return 0; }
        IEnumerable<int> clustersOn(bool on) { ProjectSettings.Current.Rendering.ClusterCulling = on; return settle(); }

        // ---------- 3. カメラ : Ground の後ろ半分 ----------
        var groundEntity = world.CreateEntity("ClusterGround");
        world.Add(groundEntity, new Transform());
        world.Add(groundEntity, new MeshRenderer(ground));
        _app.SetEditorCamera(new Vector3(0, 1.5f, 0), 0, 5);
        foreach (var s in clustersOn(false)) yield return s;
        var groundOff = measure();
        foreach (var s in clustersOn(true)) yield return s;
        var groundOn = measure();
        check(groundOff.Drawn == FbxSamples.ClusterGroundTriangles && groundOff.ClusterDraws == 0,
              $"[cluster] off : the whole ground is drawn ({groundOff.Drawn:N0} tris, {groundOff.ClusterDraws} cluster draws)");
        check(groundOn.ClusterDraws > 0 && groundOn.Drawn > 0 && groundOn.Drawn < groundOff.Drawn * 0.7,
              $"[cluster] on : clusters behind the camera are culled ({groundOff.Drawn:N0} → {groundOn.Drawn:N0} tris, {groundOn.ClusterDraws} cluster draws)");

        // ---------- 4. 影 ----------
        var sun = world.CreateEntity("ClusterSun");
        world.Add(sun, new Transform { Rotation = Quaternion.CreateFromYawPitchRoll(0.5f, 0.9f, 0.0f) });
        world.Add(sun, new DirectionalLight { CastShadows = true });
        ProjectSettings.Current.Rendering.Shadows.Enabled = true;
        ProjectSettings.Current.Rendering.Shadows.Distance = 15.0f;
        ProjectSettings.Current.Rendering.Shadows.CascadeCount = 3;
        var savedThrottle = graphics.Shadows.ThrottleFarCascades;
        graphics.Shadows.ThrottleFarCascades = false;
        foreach (var s in clustersOn(false)) yield return s;
        var shadowOff = measure();
        foreach (var s in clustersOn(true)) yield return s;
        var shadowOn = measure();
        check(shadowOff.Shadow > 0 && shadowOn.Shadow > 0 && shadowOn.Shadow < shadowOff.Shadow * 0.8,
              $"[cluster] shadows : each cascade draws only its clusters ({shadowOff.Shadow:N0} → {shadowOn.Shadow:N0} tris)");
        graphics.Shadows.ThrottleFarCascades = savedThrottle;
        ProjectSettings.Current.Rendering.Shadows.Enabled = false;
        world.DestroyEntity(sun);

        // ---------- 5. GPU カリングを切る ----------
        var savedCulling = graphics.GpuCulling;
        graphics.GpuCulling = false;
        foreach (var s in settle()) yield return s;
        var noCulling = measure();
        graphics.GpuCulling = savedCulling;
        foreach (var s in settle()) yield return s;
        check(noCulling.ClusterDraws == 0, $"[cluster] GPU culling off : no cluster draws ({noCulling.ClusterDraws})");

        // ---------- 6. Clusters の表示 ----------
        var normal = measure();
        _app.ViewModes.Select(ClusterViewMode.ModeName);
        foreach (var s in settle()) yield return s;
        var viewed = measure();
        check(_app.ViewModes.CurrentName == ClusterViewMode.ModeName && graphics.ClusterView && viewed.Draws > normal.Draws,
              $"[cluster] the Clusters view keeps one draw per cluster ({normal.Draws} → {viewed.Draws} draws)");
        _app.ViewModes.Select(SceneViewModes.DefaultName);
        foreach (var s in settle()) yield return s;
        var back = measure();
        check(!graphics.ClusterView && back.Draws == normal.Draws, $"[cluster] back to Default : draws joined again ({back.Draws})");
        world.DestroyEntity(groundEntity);

        // ---------- 3b. カメラ : 円柱の背を向けた側 ----------
        var pillarEntity = world.CreateEntity("ClusterPillar");
        world.Add(pillarEntity, new Transform());
        world.Add(pillarEntity, new MeshRenderer(pillar));
        _app.SetEditorCamera(new Vector3(0, 2.0f, -9.0f), 0, 0);   // 部品だけ読むと、部品の位置は物の Transform になる (原点)
        foreach (var s in clustersOn(false)) yield return s;
        var pillarOff = measure();
        foreach (var s in clustersOn(true)) yield return s;
        var pillarOn = measure();
        check(pillarOff.Drawn > 4000 && pillarOn.Drawn > 0 && pillarOn.Drawn < pillarOff.Drawn * 0.8,
              $"[cluster] the far side of the pillar faces away and is culled ({pillarOff.Drawn:N0} → {pillarOn.Drawn:N0} tris)");
        world.DestroyEntity(pillarEntity);

        // ---------- 7. 枠が足りない時 (v8.3.3) : 塊をやめる物はあっても、描かない物は無い ----------
        //   地面を枠 (65536) に入りきらない数だけ置く (塊にすると 1 個で 70 前後の枠を使う)。自分のシェーダーの物は枠の後ろに入るので、先に塊で埋めると描けなくなる
        var crowd = new List<Entity>();
        for (int i = 0; i < 1200; i++)
        {
            var e = world.CreateEntity($"ClusterCrowd{i}");
            world.Add(e, new Transform { Position = new Vector3(i % 40 * 3 - 60, -2, i / 40 * 3), Scale = new Vector3(0.02f) });
            world.Add(e, new MeshRenderer(ground));
            crowd.Add(e);
        }
        var crowdShader = $"{ClusterTestFolder}/Crowd.hlsl";
        File.WriteAllText(database.FullPath(crowdShader), "float4 Surface(SurfaceInput IN) { return float4(1, 0, 0, 1); }");
        database.Refresh();
        var crowdMaterial = assets.CreateMaterialAsset(ClusterTestFolder, "Crowd");
        crowdMaterial.Shader = crowdShader;
        crowdMaterial.Apply();
        for (int i = 0; i < 1500; i++) crowd.Add(toonPrimitive(PrimitiveShape.Cube, crowdMaterial, new Vector3(i % 50 - 25, 0, i / 50), new Vector3(0.4f), $"ClusterCustom{i}"));
        _app.SetEditorCamera(new Vector3(0, 40.0f, -60.0f), 0, 35);
        foreach (var s in settle()) yield return s;
        double slots = profilerValue("Draw slots used"), skipped = profilerValue("Draws skipped"), split = profilerValue("Cluster draws");
        check(skipped == 0 && slots is > 40000 and <= 65536, $"[cluster] out of draw slots : nothing is skipped ({slots:N0} slots used, {split:N0} cluster draws, {skipped:N0} objects skipped)");
        for (int i = crowd.Count - 1; i >= 0; i--) world.DestroyEntity(crowd[i]);   // 後ろから消す (番号は最後に消した物から使い回す。前から消すと、次に作る物が逆の順に並ぶ)

        // 片付け
        ProjectSettings.Current.Rendering = savedRendering;
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        assets.UnloadUnused(world);
        yield return 0;
        foreach (var f in newCacheFiles()) File.Delete(f);
        if (Directory.Exists(database.FullPath(ClusterTestFolder))) Directory.Delete(database.FullPath(ClusterTestFolder), true);
        if (File.Exists(database.FullPath(ClusterTestFolder) + ".meta")) File.Delete(database.FullPath(ClusterTestFolder) + ".meta");
        database.Refresh();
    }
}
