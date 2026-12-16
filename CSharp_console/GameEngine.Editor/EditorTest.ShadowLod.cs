using System.Numerics;
using GameEngine.Fbx;

namespace GameEngine.Editor;

// ==========================================================================
// v7.7 ST3 : 影の LOD の確認 (--editor-test-section shadowlod。全体のテストにも入る)
//   FbxSamples.LodRock (Rock の LOD0 / LOD1 / LOD2) を並べ、影の視点の GPU カリングの結果 (C++ の計測値) で比べる
//   "Shadow triangles" : 影で描いた三角形 / "Shadow small casters culled" : 小さくて外した数 / "Shadow cull views" : カリングした影の視点の数
//   1. Lod Offset 0 → 1 : 影の三角形が減る。カメラの三角形は同じ。描画リストに影だけの形が増える
//   1b. モデルごとに切る (.meta の "shadowLod": false。地形用) / 読み直しても残る / 戻すと消える
//   2. 影だけの形は ShadowLevel (カメラ + offset、一番粗い LOD まで)
//   3. Lod From Cascade 0 は 1 より少ない / Union Culling でも遠い段は段ごとにカリングする (視点の数が増える)
//   4. Min Caster Texels : 小さな物が遠い段から外れる (0 では外れない)
//   5. GPU カリングを切る : 影だけの形は描かない (描画の数が減る。カメラの三角形は同じ)
//   6. 速さ (印刷だけ) : 影の LOD 無し / 有りの GPU の時間
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string ShadowLodTestFolder = "Assets/_ShadowLodTest";

    private readonly List<(string Name, double Value)> _shadowLodValues = new();

    private double profilerValue(string name)
    {
        Profiler.ReadValues(_shadowLodValues);
        foreach (var (n, v) in _shadowLodValues) if (n == name) return v;
        return -1;
    }

    private IEnumerable<int> shadowLod()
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
        var savedThrottle = graphics.Shadows.ThrottleFarCascades;
        var savedUnion = graphics.Shadows.UnionCulling;
        ProjectSettings.Current.Rendering.LodBias = 4.0f;   // カメラの LOD を細かく保つ (影だけ粗くなる差を見る)
        ProjectSettings.Current.Rendering.Shadows.Enabled = true;
        ProjectSettings.Current.Rendering.Shadows.Distance = 60.0f;
        ProjectSettings.Current.Rendering.Shadows.CascadeCount = 3;
        graphics.Shadows.ThrottleFarCascades = false;   // 毎フレーム全部の段を描く (数を比べるため)
        graphics.Shadows.UnionCulling = true;

        Directory.CreateDirectory(database.FullPath(ShadowLodTestFolder));
        var modelPath = $"{ShadowLodTestFolder}/LodRock.mod.fbx";
        File.WriteAllBytes(database.FullPath(modelPath), FbxSamples.LodRock());
        database.Refresh();
        var rock = assets.LoadModel($"{modelPath}#Rock");
        var info = assets.GetLods(rock);
        check(info != null && info.Levels.Length == 2, "[shadowlod] the sample rock has 2 LODs");
        if (info == null) yield break;

        var baseItems = engine.DrawItemCount();
        // 太陽 (影を落とす) と、立てた岩を 11 x 16 個 (2 m の板。影が落ちるように立てる) + 遠くの小さな岩 40 個
        var sun = world.CreateEntity("ShadowLodSun");
        world.Add(sun, new Transform { Rotation = Quaternion.CreateFromYawPitchRoll(0.5f, 0.9f, 0.0f) });
        world.Add(sun, new DirectionalLight { CastShadows = true });
        var standing = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        var rocks = new List<Entity>();
        for (int z = 0; z < 16; z++)
        for (int x = 0; x < 11; x++)
        {
            var e = world.CreateEntity($"ShadowRock{x}_{z}");
            world.Add(e, new Transform { Position = new Vector3(-20 + x * 4.0f, 1.0f, z * 4.0f), Rotation = standing });
            world.Add(e, new MeshRenderer(rock));
            rocks.Add(e);
        }
        var pebbles = new List<Entity>();
        for (int i = 0; i < 40; i++)
        {
            var e = world.CreateEntity($"ShadowPebble{i}");
            world.Add(e, new Transform { Position = new Vector3(-10 + (i % 10) * 2.0f, 0.02f, 32.0f + (i / 10) * 6.0f), Rotation = standing, Scale = new Vector3(0.01f) });
            world.Add(e, new MeshRenderer(rock));
            pebbles.Add(e);
        }
        _app.SetEditorCamera(new Vector3(0, 3, -6), 0, 8);

        // 設定を変えて、計測値が落ち着くまで待つ (読み戻しは数フレーム遅れ)
        (double Shadow, double Small, double Views, ulong Camera, int Items) measure()
        {
            Profiler.GetFrame(out var frame);
            return (profilerValue("Shadow triangles"), profilerValue("Shadow small casters culled"), profilerValue("Shadow cull views"), frame.Triangles, engine.DrawItemCount());
        }
        IEnumerable<int> apply(int offset, int from, float minTexels)
        {
            ProjectSettings.Current.Rendering.Shadows.LodOffset = offset;
            ProjectSettings.Current.Rendering.Shadows.LodFromCascade = from;
            ProjectSettings.Current.Rendering.Shadows.MinCasterTexels = minTexels;
            for (int i = 0; i < 10; i++) yield return 0;
        }

        // ---------- 1. Lod Offset 0 → 1 ----------
        foreach (var s in apply(0, 1, 0.0f)) yield return s;
        var off = measure();
        foreach (var s in apply(1, 1, 0.0f)) yield return s;
        var on = measure();
        check(off.Shadow > 0 && on.Shadow > 0 && on.Shadow < off.Shadow,
              $"[shadowlod] Lod Offset 1 draws fewer shadow triangles : {off.Shadow:N0} → {on.Shadow:N0}");
        check(on.Camera == off.Camera, $"[shadowlod] the camera triangles stay the same : {off.Camera:N0} / {on.Camera:N0}");
        check(on.Items > off.Items, $"[shadowlod] the draw list gets the shadow-only meshes : {off.Items} → {on.Items} items");
        check(on.Views > off.Views, $"[shadowlod] Union Culling : far cascades are culled one by one ({off.Views} → {on.Views} shadow cull views)");
        var levels = rocks.GroupBy(e => world.Get<MeshRenderer>(e).CurrentLod).OrderBy(g => g.Key).Select(g => $"L{g.Key}:{g.Count()}");
        Console.WriteLine($"[shadowlod] camera LODs {string.Join(" ", levels)}, shadow tris {off.Shadow:N0} → {on.Shadow:N0}, views {off.Views} → {on.Views}");

        // ---------- 1b. モデルごとに切る (.meta の "lod" の "shadowLod")。地形など自分に影を落とす物用 ----------
        var shadowMeta = database.FullPath(modelPath) + ".meta";
        check(assets.SetShadowLod(modelPath, false) && File.ReadAllText(shadowMeta).Contains("\"shadowLod\": false") && !assets.GetShadowLod(modelPath) && info.ShadowLod == false,
              "[shadowlod] Coarser LOD for shadows off : \"shadowLod\": false in the .meta");
        for (int i = 0; i < 10; i++) yield return 0;
        var modelOff = measure();
        check(modelOff.Items == off.Items && modelOff.Camera == on.Camera, $"[shadowlod] off for the model : no shadow-only meshes ({modelOff.Items} items, {off.Items} without shadow LOD)");
        check(assets.ReloadFbx(modelPath) && assets.GetLods(rock) is { ShadowLod: false }, "[shadowlod] ReloadFbx keeps the model's setting");
        for (int i = 0; i < 4; i++) yield return 0;
        check(engine.DrawItemCount() == off.Items, $"[shadowlod] still off after the reload ({engine.DrawItemCount()} items)");
        check(assets.SetShadowLod(modelPath, true) && !File.ReadAllText(shadowMeta).Contains("shadowLod") && assets.GetLods(rock) is { ShadowLod: true },
              "[shadowlod] back on : \"shadowLod\" is removed from the .meta");
        for (int i = 0; i < 4; i++) yield return 0;
        check(engine.DrawItemCount() == on.Items, $"[shadowlod] on again : {engine.DrawItemCount()} items ({on.Items})");

        // ---------- 2. 影の LOD の段 ----------
        check(ModelLods.ShadowLevel(0, 2, 1) == 1 && ModelLods.ShadowLevel(1, 2, 1) == 2 && ModelLods.ShadowLevel(2, 2, 1) == 2 && ModelLods.ShadowLevel(0, 2, 3) == 2 && ModelLods.ShadowLevel(1, 2, 0) == 1,
              "[shadowlod] ShadowLevel : camera LOD + offset, up to the coarsest LOD");
        // 全部が一番粗い LOD なら影だけの形は要らない
        foreach (var e in rocks.Concat(pebbles)) world.Get<MeshRenderer>(e).ForceLod = 2;
        for (int i = 0; i < 4; i++) yield return 0;
        var coarsest = engine.DrawItemCount();
        foreach (var e in rocks.Concat(pebbles)) world.Get<MeshRenderer>(e).ForceLod = -1;
        for (int i = 0; i < 4; i++) yield return 0;
        check(coarsest - baseItems == rocks.Count + pebbles.Count, $"[shadowlod] objects already at the coarsest LOD get no shadow-only mesh ({coarsest - baseItems} items for {rocks.Count + pebbles.Count} objects with 1 sub mesh)");

        // ---------- 3. Lod From Cascade ----------
        foreach (var s in apply(1, 0, 0.0f)) yield return s;
        var fromZero = measure();
        check(fromZero.Shadow < on.Shadow, $"[shadowlod] Lod From Cascade 0 (the near cascade too) : {on.Shadow:N0} → {fromZero.Shadow:N0}");
        graphics.Shadows.UnionCulling = false;
        foreach (var s in apply(1, 1, 0.0f)) yield return s;
        var perCascade = measure();
        foreach (var s in apply(0, 1, 0.0f)) yield return s;
        var perCascadeOff = measure();
        check(perCascade.Shadow < perCascadeOff.Shadow, $"[shadowlod] without Union Culling too : {perCascadeOff.Shadow:N0} → {perCascade.Shadow:N0}");
        graphics.Shadows.UnionCulling = true;

        // ---------- 4. 小さな物 ----------
        foreach (var s in apply(1, 1, 2.0f)) yield return s;
        var small = measure();
        check(small.Small > 0 && small.Shadow <= on.Shadow, $"[shadowlod] Min Caster Texels 2 : {small.Small} small casters skipped, shadow tris {on.Shadow:N0} → {small.Shadow:N0}");
        foreach (var s in apply(1, 1, 0.0f)) yield return s;
        var noSmall = measure();
        check(noSmall.Small == 0, $"[shadowlod] Min Caster Texels 0 : nothing skipped ({noSmall.Small})");

        // ---------- 5. GPU カリングを切る ----------
        foreach (var s in apply(1, 1, 2.0f)) yield return s;
        var withCulling = measure();
        Profiler.GetFrame(out var culledFrame);
        var savedCulling = graphics.GpuCulling;
        graphics.GpuCulling = false;
        for (int i = 0; i < 6; i++) yield return 0;
        var noCulling = measure();
        Profiler.GetFrame(out var unculledFrame);
        graphics.GpuCulling = savedCulling;
        for (int i = 0; i < 6; i++) yield return 0;
        check(!unculledFrame.GpuCulling && unculledFrame.DrawCalls < culledFrame.DrawCalls && noCulling.Camera == withCulling.Camera,
              $"[shadowlod] GPU culling off : the shadow-only meshes are not drawn (draws {culledFrame.DrawCalls} → {unculledFrame.DrawCalls}, camera triangles {withCulling.Camera:N0} / {noCulling.Camera:N0})");

        // ---------- 6. 速さ (印刷だけ) ----------
        foreach (var (name, offset, minTexels) in new[] { ("no shadow LOD", 0, 0.0f), ("shadow LOD", 1, 2.0f) })
        {
            foreach (var s in apply(offset, 1, minTexels)) yield return s;
            double gpu = 0; var n = 0;
            for (int i = 0; i < 60; i++)
            {
                yield return 0;
                if (Profiler.GetFrame(out var frame) && frame.GpuValid) { gpu += frame.GpuSceneMs; n++; }
            }
            var m = measure();
            Console.WriteLine($"[shadowlod] bench {name} : shadow {m.Shadow:N0} tris, {m.Small} small skipped, GPU scene {(n > 0 ? gpu / n : double.NaN):F3} ms");
        }

        // 片付け
        ProjectSettings.Current.Rendering = savedRendering;
        graphics.Shadows.ThrottleFarCascades = savedThrottle;
        graphics.Shadows.UnionCulling = savedUnion;
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        assets.UnloadUnused(world);
        yield return 0;
        if (Directory.Exists(database.FullPath(ShadowLodTestFolder))) Directory.Delete(database.FullPath(ShadowLodTestFolder), true);
        if (File.Exists(database.FullPath(ShadowLodTestFolder) + ".meta")) File.Delete(database.FullPath(ShadowLodTestFolder) + ".meta");
        database.Refresh();
    }
}
