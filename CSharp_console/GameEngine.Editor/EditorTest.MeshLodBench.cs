using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v7.6 ST2 : メッシュの LOD の速さ (--editor-test-section lod-bench。全体のテストには入らない)
//   環境変数 LOD_BENCH_FBX の .mod.fbx (LOD 付きのステージなど) を Place by Nodes で置き、
//   いくつかの視点で「全部 LOD0 (Force LOD 0)」と「画面の大きさで選ぶ」の三角形の数 / GPU の時間 / LOD の内訳を比べる
//   v7.7 ST3 : 「画面の大きさで選ぶ + 影の LOD (Lod Offset 1 / Min Caster Texels 2)」も比べ、影の三角形の数も出す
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
        database.Refresh();
        var entry = database.Find(modelPath);
        if (entry == null) { check(false, "[lod-bench] the FBX is not in the database"); yield break; }
        var root = _app.PlaceModelByNodes(entry, Vector3.Zero, Entity.Null);
        for (int i = 0; i < 10; i++) yield return 0;
        var parts = world.Entities.Where(e => world.Has<MeshRenderer>(e) && world.Has<Transform>(e) && world.Get<Transform>(e).Parent == root).ToList();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var p in parts)
        {
            var info = _app.Engine.Assets.GetLods(world.Get<MeshRenderer>(p).Model);
            var c = world.Get<Transform>(p).WorldPosition;
            var r = info?.Radius ?? 1.0f;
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
        foreach (var view in views)
        {
            _app.SetEditorCamera(view.Position, view.Yaw, view.Pitch);
            var results = new List<string>();
            var savedShadows = ProjectSettings.Current.Rendering.Shadows;
            foreach (var (force, shadowLod) in new[] { (0, false), (-1, false), (-1, true) })
            {
                foreach (var p in parts) world.Get<MeshRenderer>(p).ForceLod = force;
                ProjectSettings.Current.Rendering.Shadows.LodOffset = shadowLod ? 1 : 0;
                ProjectSettings.Current.Rendering.Shadows.MinCasterTexels = shadowLod ? 2.0f : 0.0f;
                for (int i = 0; i < 20; i++) yield return 0;
                double gpu = 0; ulong triangles = 0; var n = 0;
                for (int i = 0; i < 60; i++)
                {
                    yield return 0;
                    if (!Profiler.GetFrame(out var frame) || !frame.GpuValid) continue;
                    gpu += frame.GpuSceneMs; triangles = Math.Max(triangles, frame.Triangles); n++;
                }
                var levels = string.Join(" ", parts.GroupBy(p => world.Get<MeshRenderer>(p).CurrentLod).OrderBy(g => g.Key).Select(g => $"L{g.Key}:{g.Count()}"));
                var shadowTriangles = profilerValue("Shadow triangles");
                results.Add($"{(force == 0 ? "all LOD0" : shadowLod ? "auto + shadow LOD" : "auto")} : {triangles:N0} tris, shadow {shadowTriangles:N0} tris, GPU scene {(n > 0 ? gpu / n : double.NaN):F3} ms ({levels})");
            }
            ProjectSettings.Current.Rendering.Shadows = savedShadows;
            Console.WriteLine($"[lod-bench] {view.Name} : {string.Join(" | ", results)}");
            check(true, $"[lod-bench] {view.Name} : {string.Join(" | ", results)}");
        }
        if (Environment.GetEnvironmentVariable("SHADOW_LOD_VIEW") is { } hold)
        {
            // v7.7 ST3 : 目で見る用 (SHADOW_LOD_VIEW=影の Lod Offset)。地面の中の視点で 30 秒止める
            _app.SetEditorCamera(views[0].Position, views[0].Yaw, views[0].Pitch);
            foreach (var p in parts) world.Get<MeshRenderer>(p).ForceLod = -1;
            ProjectSettings.Current.Rendering.Shadows.LodOffset = int.TryParse(hold, out var offset) ? offset : 1;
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
}
