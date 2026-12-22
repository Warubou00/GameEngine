using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v7.6 ST2 : メッシュの LOD の速さ (--editor-test-section lod-bench。全体のテストには入らない)
//   環境変数 LOD_BENCH_FBX の .mod.fbx (LOD 付きのステージなど) を Place by Nodes で置き、
//   いくつかの視点で「全部 LOD0 (Force LOD 0)」と「画面の大きさで選ぶ」の三角形の数 / GPU の時間 / LOD の内訳を比べる
//   v7.7 ST3 : 「画面の大きさで選ぶ + 影の LOD (Lod Offset 1 / Min Caster Texels 2)」も比べ、影の三角形の数も出す
//   v7.8 ST5a : 「画面の大きさで選ぶ」の時に、塊 (メッシュレット) にすると省ける三角形を CPU で見積もる ([cluster-est])
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> meshLodBench()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var source = Environment.GetEnvironmentVariable("LOD_BENCH_FBX");
        if (source == null || !File.Exists(source)) { check(false, $"[lod-bench] set LOD_BENCH_FBX to a .mod.fbx ({source})"); yield break; }
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 2; i++) yield return 0;
        var world = World;
        var database = _app.Database;
        const string folder = "Assets/_LodBench";
        Directory.CreateDirectory(database.FullPath(folder));
        var modelPath = $"{folder}/{Path.GetFileName(source)}";
        File.Copy(source, database.FullPath(modelPath), true);
        // v8.1 ST6 : LOD_BENCH_STAGE = "4x6,0.13,0.25,0.08,0.1" (塊 X x Z, LOD0, LOD1.., 当たり用) ならステージとして取り込む。隣の画像も写す
        var stageSpec = Environment.GetEnvironmentVariable("LOD_BENCH_STAGE");
        if (stageSpec != null)
            foreach (var image in Directory.GetFiles(Path.GetDirectoryName(source)!, "*.png"))
                File.Copy(image, database.FullPath($"{folder}/{Path.GetFileName(image)}"), true);
        database.Refresh();
        var entry = database.Find(modelPath);
        if (entry == null) { check(false, "[lod-bench] the FBX is not in the database"); yield break; }
        if (stageSpec != null)
        {
            var spec = stageSpec.Split(',');
            var grid = spec[0].Split('x');
            var values = spec.Skip(1).Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var stageSettings = new StageImportSettings { GridX = int.Parse(grid[0]), GridZ = int.Parse(grid[1]), Detail = values[0], Lods = values[1..^1], Collision = values[^1] };
            _app.Engine.Assets.SetStageImport(modelPath, stageSettings);
            _app.Engine.Assets.SetShadowLod(modelPath, false);
            var stageWatch = System.Diagnostics.Stopwatch.StartNew();
            var stageJob = _app.Engine.Assets.BeginStageImport(modelPath);
            while (!stageJob.IsDone) yield return 0;
            var stageOk = _app.Engine.Assets.FinishStageImport(stageJob);
            var stage = stageJob.Result;
            Console.WriteLine($"[lod-bench] stage import {stageSettings.Key} : {(stageOk ? "ok" : stageJob.Error)} in {stageWatch.Elapsed.TotalSeconds:F1} s (process {stage?.ProcessMilliseconds / 1000.0:F1} s), " +
                              $"LOD tris {string.Join(" / ", Enumerable.Range(0, stage?.LevelCount ?? 0).Select(k => stage!.TriangleCount(k).ToString("N0")))}, collision {stage?.Collision?.TriangleCount:N0}, forced {stage?.ForcedCollapses}, left {stage?.RemainingChain}");
        }
        var root = _app.PlaceModelByNodes(entry, Vector3.Zero, Entity.Null);
        var benchScale = float.TryParse(Environment.GetEnvironmentVariable("LOD_BENCH_SCALE"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 1.0f;
        if (benchScale != 1.0f) { var t = world.Get<Transform>(root); t.Scale = new Vector3(benchScale); world.Set(root, t); }   // v8.1 ST6 : Meshy の FBX は m で 1 〜 2 m
        for (int i = 0; i < 10; i++) yield return 0;
        var parts = world.Entities.Where(e => world.Has<MeshRenderer>(e) && world.Has<Transform>(e) && world.Get<Transform>(e).Parent == root).ToList();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var p in parts)
        {
            var info = _app.Engine.Assets.GetLods(world.Get<MeshRenderer>(p).Model);
            var c = world.Get<Transform>(p).WorldPosition;
            var r = (info?.Radius ?? 1.0f) * benchScale;
            min = Vector3.Min(min, c - new Vector3(r));
            max = Vector3.Max(max, c + new Vector3(r));
        }
        var center = (min + max) * 0.5f;
        var size = max - min;
        Console.WriteLine($"[lod-bench] {parts.Count} parts, bounds {min} .. {max}");
        var views = new (string Name, Vector3 Position, float Yaw, float Pitch)[]
        {
            ("ground (inside)", new Vector3(center.X, max.Y * 0.5f + min.Y * 0.5f + 2.0f, min.Z + size.Z * 0.25f), 0.0f, 5.0f),
            ("edge", new Vector3(center.X, center.Y + size.Y * 0.3f, min.Z - size.Z * 0.15f), 0.0f, 15.0f),
            ("overview", new Vector3(center.X, center.Y + size.Y, min.Z - size.Z * 0.8f), 0.0f, 25.0f),
        };
        // v7.8 ST5 : 置いた直後は GPU の時間が揺れる (最初の視点だけ数倍になった) ので、少し待ってから測る
        _app.SetEditorCamera(views[0].Position, views[0].Yaw, views[0].Pitch);
        for (int i = 0; i < 180; i++) yield return 0;
        var clusterEstimates = new List<string>();
        if (Environment.GetEnvironmentVariable("LOD_BENCH_PASSES") == "1") Profiler.PassTimingEnabled = true;
        var clusterCache = new Dictionary<string, (MeshCluster[] Clusters, int Triangles, double Ms)>();
        var skipMeasure = Environment.GetEnvironmentVariable("LOD_BENCH_HOLD_ONLY") == "1";   // v7.8 ST5 : 見るだけ (測らない)
        foreach (var view in skipMeasure ? Array.Empty<(string Name, Vector3 Position, float Yaw, float Pitch)>() : views)
        {
            _app.SetEditorCamera(view.Position, view.Yaw, view.Pitch);
            var results = new List<string>();
            var savedShadows = ProjectSettings.Current.Rendering.Shadows;
            var savedClusters = ProjectSettings.Current.Rendering.ClusterCulling;
            foreach (var (force, shadowLod, clusters) in new[] { (0, false, true), (-1, false, false), (-1, false, true), (-1, true, true) })
            {
                ProjectSettings.Current.Rendering.ClusterCulling = clusters;   // v7.8 ST5 : 塊ごとのカリングの有無も比べる
                foreach (var p in parts) world.Get<MeshRenderer>(p).ForceLod = force;
                ProjectSettings.Current.Rendering.Shadows.LodOffset = shadowLod ? 1 : 0;
                ProjectSettings.Current.Rendering.Shadows.MinCasterTexels = shadowLod ? 2.0f : 0.0f;
                for (int i = 0; i < 20; i++) yield return 0;
                double gpu = 0; ulong triangles = 0; var n = 0;
                double cpuFrame = 0, record = 0; var reused = 0;   // v7.8 ST5 : CPU の時間 / 引数を書き直さずに使えたフレーム
                for (int i = 0; i < 60; i++)
                {
                    if (Environment.GetEnvironmentVariable("LOD_BENCH_PASSES") == "1") Profiler.PassTimingEnabled = true;   // エディターが毎フレーム戻すので
                    yield return 0;
                    if (!Profiler.GetFrame(out var frame) || !frame.GpuValid) continue;
                    gpu += frame.GpuSceneMs; triangles = Math.Max(triangles, frame.Triangles); n++;
                    cpuFrame += frame.FrameMs; record += frame.SceneRecordMs; if (frame.IndirectArgsReused) reused++;
                }
                if (Environment.GetEnvironmentVariable("LOD_BENCH_PASSES") == "1")
                {
                    // v7.8 ST5 : パスごとの GPU の時間 (最後のフレーム)
                    var passes = new List<PassTimingSample>();
                    Profiler.ReadPassTimings(passes);
                    Console.WriteLine($"[lod-bench]   passes ({view.Name}, force {force}, shadow LOD {shadowLod}, clusters {clusters}) : " +
                        string.Join(", ", passes.Where(x => x.GpuMilliseconds >= 0.02).Select(x => $"{new string('>', x.Depth)}{x.Name} {x.GpuMilliseconds:F3}")));
                }
                var levels = string.Join(" ", parts.GroupBy(p => world.Get<MeshRenderer>(p).CurrentLod).OrderBy(g => g.Key).Select(g => $"L{g.Key}:{g.Count()}"));
                var shadowTriangles = profilerValue("Shadow triangles");
                var drawn = profilerValue("Camera triangles drawn");   // v7.8 ST5 : GPU カリングの後
                var draws = profilerValue("Camera draws");
                results.Add($"{(force == 0 ? "all LOD0" : shadowLod ? "auto + shadow LOD" : clusters ? "auto" : "auto, no clusters")} : {triangles:N0} tris (drawn {drawn:N0}, {draws:N0} draws), shadow {shadowTriangles:N0} tris, GPU scene {(n > 0 ? gpu / n : double.NaN):F3} ms, CPU frame {(n > 0 ? cpuFrame / n : double.NaN):F2} ms / record {(n > 0 ? record / n : double.NaN):F2} ms, args reused {reused}/{n} ({levels})");
                if (force < 0 && !shadowLod && clusters)
                {
                    clusterEstimates.Add($"{view.Name} : {estimateClusters(world, parts, clusterCache)}");
                    clusterEstimates.Add($"{view.Name} shadow : {estimateShadowClusters(world, parts, clusterCache)}");
                }
            }
            ProjectSettings.Current.Rendering.Shadows = savedShadows;
            ProjectSettings.Current.Rendering.ClusterCulling = savedClusters;
            Console.WriteLine($"[lod-bench] {view.Name} : {string.Join(" | ", results)}");
            check(true, $"[lod-bench] {view.Name} : {string.Join(" | ", results)}");
        }
        // v7.8 ST5a : 塊 (メッシュレット) で省ける三角形の見積もり (CPU。画面の外 + 背向き。隠れた物 (Hi-Z) は見ない)
        var buildMs = clusterCache.Values.Sum(c => c.Ms);
        var clusterCount = clusterCache.Values.Sum(c => c.Clusters.Length);
        var clusterTris = clusterCache.Values.Sum(c => c.Triangles);
        Console.WriteLine($"[cluster-est] {clusterCache.Count} meshes, {clusterTris:N0} triangles → {clusterCount:N0} clusters ({(double)clusterTris / Math.Max(clusterCount, 1):F1} triangles each), built in {buildMs:F0} ms");
        foreach (var line in clusterEstimates)
        {
            Console.WriteLine($"[cluster-est] {line}");
            check(true, $"[cluster-est] {line}");
        }
        if (Environment.GetEnvironmentVariable("SHADOW_LOD_VIEW") is { } hold)
        {
            // v7.7 ST3 : 目で見る用 (SHADOW_LOD_VIEW=影の Lod Offset)。地面の中の視点で 30 秒止める
            _app.SetEditorCamera(views[0].Position, views[0].Yaw, views[0].Pitch);
            foreach (var p in parts) world.Get<MeshRenderer>(p).ForceLod = -1;
            ProjectSettings.Current.Rendering.Shadows.LodOffset = int.TryParse(hold, out var offset) ? offset : 1;
            if (Environment.GetEnvironmentVariable("CLUSTER_VIEW") is { } clusterView) ProjectSettings.Current.Rendering.ClusterCulling = clusterView != "0";   // v7.8 ST5
            if (Environment.GetEnvironmentVariable("LOD_BENCH_VIEW_MODE") is { } viewMode) _app.ViewModes.Select(viewMode);   // v7.8 ST5 : 例 Clusters
            if (Environment.GetEnvironmentVariable("LOD_BENCH_HOLD_VIEW") is { } holdView && views.FirstOrDefault(v => v.Name.StartsWith(holdView)) is { Name: not null } picked)
                _app.SetEditorCamera(picked.Position, picked.Yaw, picked.Pitch);
            Console.WriteLine($"[lod-bench] holding the ground view with shadow Lod Offset {ProjectSettings.Current.Rendering.Shadows.LodOffset}");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < 30) yield return 0;
        }
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        if (Directory.Exists(database.FullPath(folder))) Directory.Delete(database.FullPath(folder), true);
        if (File.Exists(database.FullPath(folder) + ".meta")) File.Delete(database.FullPath(folder) + ".meta");
        database.Refresh();
    }

    // v7.8 ST5a : 影。物ごと (全段を囲む箱で 1 回 → 全段に描く / 段ごと) と、塊ごとに段の錐台で省いた時の三角形 (段の合計)
    private string estimateShadowClusters(World world, List<Entity> parts, Dictionary<string, (MeshCluster[] Clusters, int Triangles, double Ms)> cache)
    {
        var all = new Vector4[(8 + 1) * 6];
        var cascades = _app.Engine.Graphics.GetShadowCascadePlanes(all);
        if (cascades <= 0) return "no shadow cascades";
        var union = all.AsSpan(cascades * 6, 6).ToArray();
        long unionTris = 0, perCascadeTris = 0, clusterTris = 0;
        var perCascade = new long[cascades];
        foreach (var p in parts)
        {
            var renderer = world.Get<MeshRenderer>(p);
            var info = _app.Engine.Assets.GetLods(renderer.Model);
            var lod = renderer.CurrentLod;
            var model = lod > 0 && info != null && lod <= info.Levels.Length ? info.Levels[lod - 1] : renderer.Model;
            if (!cache.TryGetValue(model.Path, out var entry)) continue;   // カメラの見積もりで作った物
            var m = Hierarchy.GetWorldMatrix(world, p);
            var scale = MathF.Max(new Vector3(m.M11, m.M12, m.M13).Length(), MathF.Max(new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length()));
            var c0 = info != null ? Vector3.Transform(info.Center, m) : m.Translation;
            var r0 = (info?.Radius ?? float.MaxValue) * scale;
            if (MeshClusters.SphereInFrustum(union, c0, r0)) unionTris += (long)entry.Triangles * cascades;
            for (int c = 0; c < cascades; c++)
            {
                var planes = all.AsSpan(c * 6, 6);
                if (!MeshClusters.SphereInFrustum(planes, c0, r0)) continue;
                perCascadeTris += entry.Triangles;
                foreach (var k in entry.Clusters)
                {
                    if (!MeshClusters.SphereInFrustum(planes, Vector3.Transform(k.Center, m), k.Radius * scale)) continue;
                    clusterTris += k.TriangleCount;
                    perCascade[c] += k.TriangleCount;
                }
            }
        }
        string pct(long v) => unionTris > 0 ? $"{100.0 * v / unionTris:F0}%" : "-";
        return $"{cascades} cascades | objects (union box, every cascade) {unionTris:N0} tris | objects per cascade {perCascadeTris:N0} ({pct(perCascadeTris)}) | clusters per cascade {clusterTris:N0} ({pct(clusterTris)}) [{string.Join(" / ", perCascade.Select(v => v.ToString("N0")))}]";
    }

    // 今の LOD の形を塊にして、物ごとのカリングで残る三角形 / 塊の錐台で残る / 塊の錐台 + 背向きで残る を数える
    private string estimateClusters(World world, List<Entity> parts, Dictionary<string, (MeshCluster[] Clusters, int Triangles, double Ms)> cache)
    {
        var assets = _app.Engine.Assets;
        if (!_app.Engine.Graphics.TryGetCameraMatrices(0, out var viewProj, out _)) return "no camera";
        Span<Vector4> planes = stackalloc Vector4[6];
        MeshClusters.FrustumPlanes(viewProj, planes);
        Matrix4x4.Invert(viewProj, out var inverse);
        var eyeH = Vector4.Transform(new Vector4(0, 0, 0, 1), inverse);   // 近い面の中心 ≒ カメラ
        var eye = _app.Engine.Graphics.CameraOverride?.Position ?? new Vector3(eyeH.X, eyeH.Y, eyeH.Z) / eyeH.W;
        long objectTris = 0, frustumTris = 0, coneTris = 0, all = 0;
        int clustersIn = 0, clustersTotal = 0;
        foreach (var p in parts)
        {
            var renderer = world.Get<MeshRenderer>(p);
            var info = assets.GetLods(renderer.Model);
            var lod = renderer.CurrentLod;
            var model = lod > 0 && info != null && lod <= info.Levels.Length ? info.Levels[lod - 1] : renderer.Model;
            if (!cache.TryGetValue(model.Path, out var entry))
            {
                if (!assets.GetModelGeometry(model, out var positions, out var indices)) continue;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var built = MeshClusters.Build(positions, indices);
                entry = (built.Clusters, indices.Length / 3, watch.Elapsed.TotalMilliseconds);
                cache[model.Path] = entry;
            }
            var m = Hierarchy.GetWorldMatrix(world, p);
            var scale = MathF.Max(new Vector3(m.M11, m.M12, m.M13).Length(), MathF.Max(new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length()));
            Matrix4x4.Invert(m, out var toLocal);
            var eyeLocal = Vector3.Transform(eye, toLocal);
            all += entry.Triangles;
            // 物ごと (包み球)
            var c0 = info != null ? Vector3.Transform(info.Center, m) : m.Translation;
            if (!MeshClusters.SphereInFrustum(planes, c0, (info?.Radius ?? float.MaxValue) * scale)) continue;
            objectTris += entry.Triangles;
            foreach (var c in entry.Clusters)
            {
                clustersTotal++;
                if (!MeshClusters.SphereInFrustum(planes, Vector3.Transform(c.Center, m), c.Radius * scale)) continue;
                frustumTris += c.TriangleCount;
                clustersIn++;
                if (!c.IsBackFacing(eyeLocal)) coneTris += c.TriangleCount;
            }
        }
        string pct(long v) => objectTris > 0 ? $"{100.0 * v / objectTris:F0}%" : "-";
        return $"drawn by objects {objectTris:N0} of {all:N0} tris | clusters in the frustum {frustumTris:N0} ({pct(frustumTris)}) | + back-facing culled {coneTris:N0} ({pct(coneTris)}) | clusters {clustersIn:N0} / {clustersTotal:N0}";
    }
}
