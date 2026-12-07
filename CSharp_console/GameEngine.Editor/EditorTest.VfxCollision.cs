using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace GameEngine.Editor;

// ==========================================================================
// v5.6 VX6 の確認 (--editor-test-section vfx-collision / vfx-collision-view) : 当たりと力
//   1. アセット : Collide / Forces を書いて読める。無い物は書かない (v5.5 までのファイルと同じ中身)
//   2. SDF を作る : 球の距離と向きが合う / 20k 三角形 64^3 が 2 秒以下 / キャッシュ / 読む時にメインのスレッドを止めない
//   3. Collider : 球 (拡大縮小) / 回した箱 / カプセルに当たって消える (Kill)、トリガーは当たらない、256 個を越えるとエミッターに近い物
//   4. SDF : VfxCollisionVolume の形に当たって消える
//   5. 力 : 風 / 引き寄せ / 渦 (Pull) / ForceFields 0 で受けない / ベクトル場 / SDF の面に集まる (VFX のグラフで「エミッターから 1 m 離れたら消す」)
//   6. 見本 : 屋根で跳ねる雨と像にまとわりつく粒のシーン。書き直しても同じバイト列
//   7. エディター : VFX Editor の External Forces のモジュール / Create の SDF
//   画は vfx-collision-view で撮って見る
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string VfxCollisionTestFolder = "Assets/_VfxCollisionTest";

    private IEnumerable<int> vfxCollision()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var settings = _app.Engine.Graphics.Vfx;
        var cullingBefore = settings.Culling;
        settings.Culling = false;   // v5.8 VX8 : カメラの外に置いた物も止めない (v5.7 と同じ。カリングは vfx-lod で確かめる)
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        var settle = Stopwatch.StartNew();
        while ((settings.AliveCount > 0 || settings.EmitterCount > 0 || !settings.StatsValid) && settle.Elapsed.TotalSeconds < 10) yield return 0;
        Console.WriteLine($"[vfx-collision] start : alive {settings.AliveCount}, emitters {settings.EmitterCount} after {settle.Elapsed.TotalSeconds:F1} s");
        Directory.CreateDirectory(database.FullPath(VfxCollisionTestFolder));

        // ---------- 1. アセット ----------
        var plain = VisualEffectAsset.CreateDefault();
        var withNew = VisualEffectAsset.CreateDefault();
        withNew.Emitters[0].Update.Collision = VfxCollisionMode.Stick;
        withNew.Emitters[0].Update.Collide = new VfxCollide { With = VfxCollideWith.Colliders | VfxCollideWith.Sdf, Friction = 0.6f, Radius = 0.05f };
        withNew.Emitters[0].Update.Forces = new VfxForces { ForceFields = 0.5f, VectorField = "builtin:Curl", VectorFieldStrength = 3, VectorFieldScale = 2, ConformToSdf = 9 };
        var again = VisualEffectAsset.FromJson(withNew.ToJson());
        var u = again.Emitters[0].Update;
        check(!plain.ToJson().Contains("Collide") && !plain.ToJson().Contains("Forces") && again.ToJson() == withNew.ToJson() &&
              u.Collide is { With: VfxCollideWith.Colliders | VfxCollideWith.Sdf, Friction: 0.6f, Radius: 0.05f } &&
              u.Forces is { ForceFields: 0.5f, VectorField: "builtin:Curl", VectorFieldStrength: 3, VectorFieldScale: 2, ConformToSdf: 9 },
              "[vfx-collision] Collide / Forces are written and read again; an effect without them writes neither (same file as v5.5)");

        // ---------- 2. SDF を作る ----------
        var sphereMesh = Primitives.Build(PrimitiveShape.Sphere, 64);
        var sphereSdf = SdfBaker.Bake(sphereMesh.Positions.ToArray(), sphereMesh.Indices.ToArray(), 32, 0.1f);
        var center = sphereSdf.Sample(new Vector3(0.2f, 0, 0)).Distance;   // 真ん中は円錐の先 (補間で浅くなる) なので少しずらす
        var near = sphereSdf.Sample(new Vector3(0.7f, 0, 0)).Distance;
        var far = sphereSdf.Sample(new Vector3(3.0f, 0, 0)).Distance;
        var probe = new Vector3(0.2f, 0.3f, 0.1f);
        var normal = sphereSdf.Sample(probe).Normal;
        var normalDot = Vector3.Dot(normal, Vector3.Normalize(probe));
        check(MathF.Abs(center + 0.3f) < 0.03f && MathF.Abs(near - 0.2f) < 0.03f && MathF.Abs(far - 2.5f) < 0.06f && normalDot > 0.98f,
              $"[vfx-collision] a sphere's SDF : 0.2 m {center:F3} (-0.3), 0.7 m {near:F3} (0.2), 3 m {far:F3} (2.5), normal · direction {normalDot:F3}");
        var torusMesh = Primitives.Build(PrimitiveShape.Torus, 142);
        var torusPositions = torusMesh.Positions.ToArray();
        var torusIndices = torusMesh.Indices.ToArray();
        SdfBaker.Bake(torusPositions, torusIndices, 16, 0.1f);   // JIT
        var bake = Stopwatch.StartNew();
        var torusSdf = SdfBaker.Bake(torusPositions, torusIndices, 64, 0.1f);
        var bakeMs = bake.Elapsed.TotalMilliseconds;
        var hole = torusSdf.Sample(Vector3.Zero).Distance;
        var tube = torusSdf.Sample(new Vector3(0.35f, 0, 0)).Distance;
        check(torusIndices.Length / 3 >= 20000 && bakeMs <= 2000.0 && MathF.Abs(hole - 0.2f) < 0.02f && MathF.Abs(tube + 0.15f) < 0.02f && torusSdf.ResX == 64 && torusSdf.ResY < 64,
              $"[vfx-collision] {torusIndices.Length / 3} triangles at 64^3 ({torusSdf.ResX}x{torusSdf.ResY}x{torusSdf.ResZ}) bake in {bakeMs:F0} ms (≤ 2000); hole {hole:F3} (0.2), tube {tube:F3} (-0.15)");
        var cacheFolder = Path.Combine(Path.GetTempPath(), $"vfx_sdf_cache_{Guid.NewGuid():N}");
        var first = SdfBaker.LoadOrBake(sphereMesh.Positions.ToArray(), sphereMesh.Indices.ToArray(), 24, 0.1f, cacheFolder);
        var second = SdfBaker.LoadOrBake(sphereMesh.Positions.ToArray(), sphereMesh.Indices.ToArray(), 24, 0.1f, cacheFolder);
        check(!first.Cached && second.Cached && first.Data != null && second.Data != null && first.Data.Voxels.AsSpan().SequenceEqual(second.Data.Voxels) && second.Data.Min == first.Data.Min,
              $"[vfx-collision] the SDF cache is read the second time ({first.Ms:F0} ms -> {second.Ms:F0} ms)");
        try { Directory.Delete(cacheFolder, true); } catch (IOException) { }

        string writeText(string name, string content)
        {
            var path = $"{VfxCollisionTestFolder}/{name}";
            var file = database.FullPath(path);
            assets.NoteOwnWrite(file);
            File.WriteAllText(file, content, new UTF8Encoding(false));
            return path;
        }
        var torusSdfPath = writeText($"Torus_{Guid.NewGuid():N}.sdf.json", new SdfAsset { Model = "builtin:Torus:142", Resolution = 64 }.ToJson());
        var ballSdfPath = writeText("Ball.sdf.json", new SdfAsset { Model = "builtin:Sphere:48", Resolution = 32 }.ToJson());
        database.Refresh();
        var load = Stopwatch.StartNew();
        var torusAsset = assets.LoadSdf(torusSdfPath);
        var loadMs = load.Elapsed.TotalMilliseconds;
        var bakingAfterLoad = torusAsset.IsBaking;
        var torusReady = torusAsset.WaitForBake(assets);
        var ball = assets.LoadSdf(ballSdfPath);
        ball.WaitForBake(assets);
        check(loadMs < 100.0 && bakingAfterLoad && torusReady && torusAsset.Data?.TriangleCount >= 20000 && ball.Data != null && database.Find(ballSdfPath)?.Kind == AssetKind.Sdf,
              $"[vfx-collision] LoadSdf returns in {loadMs:F1} ms and bakes on another thread ({torusAsset.BakeMilliseconds:F0} ms{(torusAsset.FromCache ? ", from the Library/Sdf cache" : "")})");

        // ---------- 3. Collider ----------
        Time.CaptureDeltaTime = 1.0f / 60.0f;
        VisualEffectAsset shooter(VfxCollisionMode mode, VfxCollideWith with, float speed = 4.0f, string? graph = null, VfxForces? forces = null, bool outward = false)
        {
            var asset = new VisualEffectAsset();
            asset.Emitters.Add(new VfxEmitter
            {
                Name = "Shot",
                Spawn = new VfxSpawn { Rate = 1000.0f },
                Initialize = new VfxInitialize
                {
                    Shape = outward ? VfxShape.Sphere : VfxShape.Point, Radius = 0.01f, Direction = Vector3.UnitX, Spread = 0,
                    VelocityMode = outward ? VfxVelocityMode.Outward : VfxVelocityMode.Direction, Speed = speed, Lifetime = 2.0f, Size = 0.02f,
                },
                Update = new VfxUpdate { Collision = mode, Collide = new VfxCollide { With = with, Radius = 0.02f }, Forces = forces },
                Custom = graph != null ? new VfxCustom { Graph = graph } : null,
            });
            asset.Changed();
            return asset;
        }
        Entity spawn(string name, VisualEffectAsset asset, Vector3 at)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(at));
            World.Add(e, new VisualEffect(asset) { Seed = 41 });
            return e;
        }
        Entity collider(string name, Collider c, Transform t)
        {
            var e = World.CreateEntity(name);
            World.Add(e, t);
            World.Add(e, c);
            return e;
        }
        var made = new List<Entity>();
        var hitAsset = shooter(VfxCollisionMode.Kill, VfxCollideWith.Colliders);
        // 球 : 大きさ 0.1 × 拡大 3 = 半径 0.3。線は中心から 0.2 ずれる (拡大を見ないと当たらない)
        made.Add(collider("_VfxSphere", Collider.Sphere(0.1f), new Transform(new Vector3(-9.0f, 20.0f, 0.2f)) { Scale = new Vector3(3.0f) }));
        // 箱 : 半分 0.3 を Y の周りに 45 度 → Z の幅 0.42。線は 0.35 ずれる (回転を見ないと当たらない)
        made.Add(collider("_VfxBox", Collider.Box(new Vector3(0.3f)), new Transform(new Vector3(-9.0f, 30.0f, 0.35f)) { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4) }));
        // カプセル : 軸を Z へ倒す (半径 0.15、円柱の半分 0.5)。線は軸の上を 0.4 ずれて通る
        made.Add(collider("_VfxCapsule", Collider.Capsule(0.15f, 0.5f), new Transform(new Vector3(-9.0f, 40.0f, 0.4f)) { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2) }));
        var trigger = Collider.Sphere(0.5f);
        trigger.IsTrigger = true;
        made.Add(collider("_VfxTrigger", trigger, new Transform(new Vector3(-9.0f, 50.0f, 0))));
        for (int i = 0; i < 300; i++) made.Add(collider($"_VfxDecoy{i}", Collider.Sphere(0.2f), new Transform(new Vector3(200.0f + i, -100.0f, 0))));   // 遠い物 (256 を越える)
        var sphereShot  = spawn("_VfxShotSphere", hitAsset, new Vector3(-10.0f, 20.0f, 0));
        var boxShot     = spawn("_VfxShotBox", hitAsset, new Vector3(-10.0f, 30.0f, 0));
        var capsuleShot = spawn("_VfxShotCapsule", hitAsset, new Vector3(-10.0f, 40.0f, 0));
        var triggerShot = spawn("_VfxShotTrigger", hitAsset, new Vector3(-10.0f, 50.0f, 0));
        var openShot    = spawn("_VfxShotOpen", hitAsset, new Vector3(50.0f, 60.0f, 50.0f));
        made.AddRange(new[] { sphereShot, boxShot, capsuleShot, triggerShot, openShot });
        for (int i = 0; i < 150; i++) yield return 0;
        int alive(Entity e) => World.Get<VisualEffect>(e).AliveCount;
        var open = alive(openShot);
        double ratio(Entity e) => open > 0 ? (double)alive(e) / open : 1.0;
        check(open > 1500 && ratio(sphereShot) < 0.25 && ratio(boxShot) < 0.25 && ratio(capsuleShot) < 0.25 && ratio(triggerShot) > 0.9 && settings.WorldColliders == 256,
              $"[vfx-collision] particles die on Colliders : sphere (scaled) {alive(sphereShot)}, rotated box {alive(boxShot)}, capsule {alive(capsuleShot)}, trigger {alive(triggerShot)} (passes) / open {open}; " +
              $"{settings.WorldColliders} of 304 colliders sent (the nearest)");

        // ---------- 4. SDF ----------
        var sdfAsset = shooter(VfxCollisionMode.Kill, VfxCollideWith.Sdf);
        var volume = World.CreateEntity("_VfxSdfVolume");
        World.Add(volume, new Transform(new Vector3(-9.0f, 70.0f, 0.15f)) { Scale = new Vector3(0.8f) });   // 半径 0.4。線は 0.15 ずれる
        World.Add(volume, new VfxCollisionVolume(ball));
        var sdfShot  = spawn("_VfxShotSdf", sdfAsset, new Vector3(-10.0f, 70.0f, 0));
        var sdfOpen  = spawn("_VfxShotSdfOpen", sdfAsset, new Vector3(50.0f, 80.0f, 50.0f));
        var depthOff = spawn("_VfxShotNoSdf", shooter(VfxCollisionMode.Kill, VfxCollideWith.Colliders), new Vector3(-10.0f, 70.0f, 0));   // SDF を選ばない物は通る
        made.AddRange(new[] { volume, sdfShot, sdfOpen, depthOff });
        for (int i = 0; i < 150; i++) yield return 0;
        var sdfOpenAlive = alive(sdfOpen);
        check(sdfOpenAlive > 1500 && alive(sdfShot) < sdfOpenAlive / 4 && alive(depthOff) > sdfOpenAlive * 9 / 10 && settings.WorldVolumes >= 1,
              $"[vfx-collision] particles die on the VFX Collision Volume (SDF) : {alive(sdfShot)} / open {sdfOpenAlive}; without SDF in Collide With they pass ({alive(depthOff)})");
        foreach (var e in made) World.DestroyEntity(e);
        made.Clear();

        // ---------- 5. 力 (エミッターから 1 m 離れたら消すグラフ) ----------
        var away = VfxGraph.Create();
        var particle = away.Add("GetParticle", Vector2.Zero);
        var emitterNode = away.Add("Emitter", new Vector2(0, 200));
        var distance = away.Add("Distance", new Vector2(200, 100));
        var step = away.Add("Step", new Vector2(400, 100));
        var kill = away.Add("Update", new Vector2(600, 100));
        away.Connect(particle.Id, "Position", distance.Id, "A");
        away.Connect(emitterNode.Id, "Position", distance.Id, "B");
        step.Values["Edge"] = "1";
        away.Connect(distance.Id, "Out", step.Id, "In");
        away.Connect(step.Id, "Out", kill.Id, "Kill");
        var awayPath = writeText("Away.vfxgraph.json", away.ToJson());
        database.Refresh();
        var awayGraph = assets.LoadVfxGraph(awayPath);
        awayGraph.WaitForCompile(15000, assets);
        Entity field(string name, VfxForceField f, Vector3 at, Quaternion rotation)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(at) { Rotation = rotation });
            World.Add(e, f);
            return e;
        }
        var still = shooter(VfxCollisionMode.None, VfxCollideWith.None, 0.0f, awayPath);
        var still0 = shooter(VfxCollisionMode.None, VfxCollideWith.None, 0.0f, awayPath, new VfxForces { ForceFields = 0.0f });
        var burst = shooter(VfxCollisionMode.None, VfxCollideWith.None, 3.0f, awayPath, null, outward: true);
        var windAt = new Vector3(-20, 20, 0);
        var attractAt = new Vector3(-20, 30, 0);
        var vortexAt = new Vector3(-20, 40, 0);
        var ignoreAt = new Vector3(-20, 50, 0);
        made.Add(field("_VfxWind", new VfxForceField { Kind = VfxForceKind.Wind, Shape = VfxForceShape.Sphere, Radius = 3, Strength = 20 }, windAt, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)));
        made.Add(field("_VfxWindIgnored", new VfxForceField { Kind = VfxForceKind.Wind, Shape = VfxForceShape.Sphere, Radius = 3, Strength = 20 }, ignoreAt, Quaternion.Identity));
        made.Add(field("_VfxAttract", new VfxForceField { Kind = VfxForceKind.Attract, Shape = VfxForceShape.Sphere, Radius = 3, Strength = 40 }, attractAt, Quaternion.Identity));
        made.Add(field("_VfxVortex", new VfxForceField { Kind = VfxForceKind.Vortex, Shape = VfxForceShape.Box, Size = new Vector3(4), Strength = 20 }, vortexAt, Quaternion.Identity));
        var windShot = spawn("_VfxWindShot", still, windAt);
        var stillShot = spawn("_VfxStill", still, new Vector3(50, 60, 50));
        var ignoreShot = spawn("_VfxIgnore", still0, ignoreAt);
        var attractShot = spawn("_VfxAttractShot", burst, attractAt);
        var vortexShot = spawn("_VfxVortexShot", still, vortexAt + new Vector3(0.5f, 0, 0));   // 軸から 0.5 m : 軸の周りへ流される
        var burstShot = spawn("_VfxBurst", burst, new Vector3(50, 70, 50));
        var flowShot = spawn("_VfxFlow", shooter(VfxCollisionMode.None, VfxCollideWith.None, 0.0f, awayPath, new VfxForces { ForceFields = 0, VectorField = "builtin:Flow", VectorFieldStrength = 30, VectorFieldScale = 4 }), new Vector3(50, 80, 50));
        var conformAt = new Vector3(-20, 60, 0);
        var conformVolume = World.CreateEntity("_VfxConformVolume");
        World.Add(conformVolume, new Transform(conformAt));   // 半径 0.5 の球の面に集まる
        World.Add(conformVolume, new VfxCollisionVolume(ball));
        var conformShot = spawn("_VfxConform", shooter(VfxCollisionMode.None, VfxCollideWith.None, 3.0f, awayPath, new VfxForces { ForceFields = 0, ConformToSdf = 200 }, outward: true), conformAt);
        made.AddRange(new[] { windShot, stillShot, ignoreShot, attractShot, vortexShot, burstShot, flowShot, conformVolume, conformShot });
        for (int i = 0; i < 150; i++) yield return 0;
        var stillAlive = alive(stillShot);
        var burstAlive = alive(burstShot);
        check(awayGraph.Error == null && stillAlive > 1500 && alive(windShot) < stillAlive / 3 && alive(vortexShot) < stillAlive / 3 && alive(ignoreShot) > stillAlive * 9 / 10,
              $"[vfx-collision] wind / vortex move still particles away : {alive(windShot)} / {alive(vortexShot)} of still {stillAlive}; Forces.ForceFields 0 ignores the wind ({alive(ignoreShot)})");
        check(burstAlive < 600 && alive(attractShot) > burstAlive * 3 && settings.WorldForceFields == 4,
              $"[vfx-collision] attract keeps the burst within 1 m : {alive(attractShot)} alive, without a field {burstAlive} ({settings.WorldForceFields} fields)");
        check(alive(flowShot) < stillAlive / 3 && alive(conformShot) > burstAlive * 3,
              $"[vfx-collision] the vector field builtin:Flow moves still particles ({alive(flowShot)} / {stillAlive}); Conform to SDF holds the burst on the ball ({alive(conformShot)} / {burstAlive})");
        // CPU の式 (シェーダーと同じ) : 風の向き / 端で弱まる / 渦は軸の周り
        var windField = new VfxForceField { Kind = VfxForceKind.Wind, Shape = VfxForceShape.Sphere, Radius = 2, Strength = 4, Falloff = 1 };
        var vortexField = new VfxForceField { Kind = VfxForceKind.Vortex, Shape = VfxForceShape.Everywhere, Strength = 2 };
        var w0 = windField.AccelerationAt(Vector3.Zero, Vector3.Zero, Quaternion.Identity);
        var w1 = windField.AccelerationAt(new Vector3(1, 0, 0), Vector3.Zero, Quaternion.Identity);
        var w2 = windField.AccelerationAt(new Vector3(3, 0, 0), Vector3.Zero, Quaternion.Identity);
        var v0 = vortexField.AccelerationAt(new Vector3(1, 5, 0), Vector3.Zero, Quaternion.Identity);
        var flow = VfxVectorFields.Generate("Flow");
        var tiles = Vector3.Distance(VfxVectorFields.Sample(flow, new Vector3(0.3f, 1.1f, 2.0f), 4), VfxVectorFields.Sample(flow, new Vector3(4.3f, -2.9f, 6.0f), 4)) < 1e-4f;
        check(Vector3.Distance(w0, new Vector3(0, 0, 4)) < 1e-4f && Vector3.Distance(w1, new Vector3(0, 0, 2)) < 1e-4f && w2 == Vector3.Zero &&
              Vector3.Distance(v0, new Vector3(0, 0, -2)) < 1e-4f && tiles && flow.Max(v => v.Length()) is > 0.99f and < 1.01f,
              $"[vfx-collision] the force formulas : wind {w0} / half way {w1} / outside {w2}, vortex {v0}; the vector field tiles ({tiles})");
        foreach (var e in made) World.DestroyEntity(e);
        made.Clear();

        // ---------- 6. 見本 ----------
        var written = VfxSamples.Write(database, assets);
        string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database.FullPath(path))));
        var newFiles = new[] { VfxSamples.RainPath, VfxSamples.StatueSdfPath, VfxSamples.ClingPath };   // シーンはエンティティの id が毎回変わる
        var hashes = newFiles.ToDictionary(p => p, hash);
        VfxSamples.Write(database, assets);
        var changed = hashes.Where(kv => hash(kv.Key) != kv.Value).Select(kv => Path.GetFileName(kv.Key)).ToList();
        var statue = assets.LoadSdf(VfxSamples.StatueSdfPath);
        statue.WaitForBake(assets);
        check(changed.Count == 0 && newFiles.All(written.Contains) && written.Contains(VfxSamples.ForcesScenePath) && statue.Data != null && database.Find(VfxSamples.StatueSdfPath)?.Kind == AssetKind.Sdf,
              $"[vfx-collision] samples : Rain / Statue SDF ({statue.Data?.ResX}x{statue.Data?.ResY}x{statue.Data?.ResZ}) / Cling and the scene; the same bytes when written again ({(changed.Count == 0 ? "yes" : string.Join(", ", changed))})");
        _app.OpenScene(database.FullPath(VfxSamples.ForcesScenePath));
        for (int i = 0; i < 3; i++) yield return 0;
        _app.TogglePlay();
        var play = Stopwatch.StartNew();
        int maxAlive = 0, maxColliders = 0, maxVolumes = 0, maxFields = 0;
        while (play.Elapsed.TotalSeconds < 4.0)
        {
            yield return 0;
            maxAlive = Math.Max(maxAlive, settings.AliveCount);
            maxColliders = Math.Max(maxColliders, settings.WorldColliders);
            maxVolumes = Math.Max(maxVolumes, settings.WorldVolumes);
            maxFields = Math.Max(maxFields, settings.WorldForceFields);
        }
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        check(maxAlive > 5000 && maxColliders == 2 && maxVolumes >= 2 && maxFields == 1,
              $"[vfx-collision] the sample scene plays ({maxAlive} alive, {maxColliders} roof colliders, {maxVolumes} volumes (Curl + statue + vector fields used before), {maxFields} wind)");

        // ---------- 7. エディター ----------
        var effect = VisualEffectAsset.CreateDefault();
        var emitter = effect.Emitters[0];
        check(VfxEditor.IsOptional(VfxModule.External) && VfxEditor.StageOf(VfxModule.External) == "Update" && VfxEditor.NameOf(VfxModule.External) == "External Forces" &&
              !VfxEditor.IsEnabled(emitter, VfxModule.External),
              "[vfx-collision] the VFX Editor has the External Forces module (Update, off by default)");
        var created = _app.Project.CreateSdf("Made", null, VfxCollisionTestFolder);
        database.Refresh();
        check(created != null && database.Find(created)?.Kind == AssetKind.Sdf && SdfAsset.FromJson(File.ReadAllText(database.FullPath(created))).Model == "builtin:Torus",
              $"[vfx-collision] Create > SDF writes {created}");

        // 片付け
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        try { Directory.Delete(database.FullPath(VfxCollisionTestFolder), true); } catch (IOException) { }
        var meta = database.FullPath(VfxCollisionTestFolder) + ".meta";
        if (File.Exists(meta)) File.Delete(meta);
        database.Refresh();
        Time.CaptureDeltaTime = 0.0f;
        settings.Culling = cullingBefore;
    }

    // 撮影用 (--editor-test-section vfx-collision-view) : 屋根の雨と像の粒のシーンを再生したまま 30 秒
    private IEnumerable<int> vfxCollisionView()
    {
        VfxSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(VfxSamples.ForcesScenePath));
        yield return 0;
        _app.SetEditorCamera(new Vector3(0.6f, 2.6f, -6.4f), 10, 0);
        _app.TogglePlay();
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalSeconds < 30) yield return 0;
        _app.TogglePlay();
    }
}
