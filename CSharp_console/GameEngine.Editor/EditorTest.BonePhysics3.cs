using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// エディターの確認 (v6.5 BP3) : 揺れものの 風 (VFX Force Field) / 画面の外で止める / 距離の LOD / カットシーンの Seek とスクラブで Reset
//   --editor-test --editor-test-section bonephysics3   (bonephysics の節と全体の --editor-test にも入る)
//   並列の速さは bonephysics-bench (1 / 10 / 100 / 300 体)
// ==========================================================================
internal sealed partial class EditorTest
{
    // 左手系のカメラ (CameraSystem と同じ作り) : (ビュー × 投影, 位置)
    private static (Matrix4x4 ViewProjection, Vector3 Position) bpView(Vector3 position, Vector3 forward) =>
        (Matrix4x4.CreateLookToLeftHanded(position, forward, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(1.0f, 16 / 9f, 0.1f, 1000f), position);

    // 下へ垂れた鎖 (Hips の下に Hair_0..3、0.1 m ずつ)
    private static Entity bpHangingRig(World world, string name)
    {
        var root = world.CreateEntity(name);
        world.Add(root, new Transform { Rotation = Quaternion.Identity, Scale = Vector3.One });
        var hips = bpBone(world, "Hips", root, new Vector3(0, 1, 0));
        bpDownChain(world, "Hair", hips, Vector3.Zero, 4, 0.1f);
        return root;
    }

    private static BonePhysicsAsset bpWindAsset(float turbulence)
    {
        var asset = new BonePhysicsAsset();
        asset.Settings.PrerollTime = 1.5f;   // 風の中で先に落ち着かせる (Reset の Preroll も風を受ける)
        var group = bpGroup("Hair", stiffness: 0.05f, damping: 0.9f);
        group.WindTurbulence = turbulence;
        asset.Groups.Add(group);
        asset.Chains.Add(new BonePhysicsChain { Root = "Hair_0", Group = "Hair" });
        return asset;
    }

    private IEnumerable<int> bonePhysics3()
    {
        var engine = _app.Engine;

        // ---------- アセット : 風 / LOD / 画面の外 の値 ----------
        {
            var asset = BonePhysicsAsset.FromJson(BonePhysicsAsset.DefaultJson());
            asset.Settings.LodDistance = new float[] { 15, 40 };
            asset.Settings.CullOffScreen = false;
            asset.Groups[0].WindScale = 2;
            asset.Groups[0].WindTurbulence = 0.2f;
            var json = asset.ToJson();
            var copy = BonePhysicsAsset.FromJson(json);
            var reversed = BonePhysicsAsset.FromJson(json);
            reversed.Settings.LodDistance = new float[] { 30, 10 };
            var bad = BonePhysicsAsset.FromJson(reversed.ToJson());
            var old = BonePhysicsAsset.FromJson(json.Replace("\"WindScale\"", "\"_WindScale\""));
            check(copy.ToJson() == json && copy.Settings.LodDistance.SequenceEqual(new float[] { 15, 40 }) && !copy.Settings.CullOffScreen &&
                  copy.Groups[0].WindScale == 2 && copy.Groups[0].WindTurbulence == 0.2f && old.Groups[0].WindScale == 1 &&
                  new BonePhysicsSettings().LodOf(10) == 0 && new BonePhysicsSettings().LodOf(30) == 1 && new BonePhysicsSettings().LodOf(60) == 2 &&
                  new VfxForceField().AffectsBonePhysics && new BonePhysics().WindScale == 1 && bad.Settings.LodDistance.SequenceEqual(new float[] { 30, 30 }),
                  $"bone physics asset (BP3) : LodDistance / CullOffScreen / WindScale / WindTurbulence survive JSON, a missing value is the default, a far distance below the near one is raised to it, " +
                  $"VFX Force Field affects bone physics by default ({json.Length} chars)");
        }
        yield return 0;

        // ---------- 風 : 向きになびく / 場の外・切った物・倍率 0 では効かない / 揺らぎ ----------
        {
            (float MeanX, float MeanZ, float Spread, int Winds) run(Action<World, Entity>? addWind, float turbulence = 0, float componentScale = 1)
            {
                using var runner = new BonePhysicsRunner(engine);
                var w = runner.World;
                var root = bpHangingRig(w, "Rig");
                w.Add(root, new BonePhysics(bpWindAsset(turbulence)) { WindScale = componentScale });
                addWind?.Invoke(w, root);
                var xs = new List<float>();
                float sumZ = 0;
                var winds = 0;
                for (int f = 0; f < 360; f++)
                {
                    runner.Step(1 / 60f);
                    if (f < 180) continue;
                    var p = runner.GetParticles(root);
                    xs.Add(p[^1].Simulated.X - p[0].Simulated.X);
                    sumZ += p[^1].Simulated.Z - p[0].Simulated.Z;
                    winds = Math.Max(winds, runner.Stats.Winds);
                }
                var mean = xs.Average();
                return (mean, sumZ / xs.Count, MathF.Sqrt(xs.Average(x => (x - mean) * (x - mean))), winds);
            }
            // 風 : +Z を +X へ向けた (Y の周りに 90 度) Everywhere の場、5 m/s²
            Action<World, Entity> wind(VfxForceShape shape, Vector3 position, bool affects = true) => (w, _) =>
            {
                var e = w.CreateEntity("Wind");
                w.Add(e, new Transform { Position = position, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), Scale = Vector3.One });
                w.Add(e, new VfxForceField { Kind = VfxForceKind.Wind, Shape = shape, Strength = 5, Radius = 2, AffectsBonePhysics = affects });
            };
            var none = run(null);
            var blown = run(wind(VfxForceShape.Everywhere, Vector3.Zero));
            var outside = run(wind(VfxForceShape.Sphere, new Vector3(10, 1, 0)));
            var inside = run(wind(VfxForceShape.Sphere, new Vector3(0, 0.8f, 0)));
            var off = run(wind(VfxForceShape.Everywhere, Vector3.Zero, affects: false));
            var scaled = run(wind(VfxForceShape.Everywhere, Vector3.Zero), componentScale: 0);
            var gusty = run(wind(VfxForceShape.Everywhere, Vector3.Zero), turbulence: 1);
            check(blown.MeanX > 0.08f && MathF.Abs(blown.MeanZ) < 0.002f && blown.Winds == 1 && MathF.Abs(none.MeanX) < 0.0005f &&
                  MathF.Abs(outside.MeanX - none.MeanX) < 0.0001f && inside.MeanX > 0.05f && MathF.Abs(off.MeanX - none.MeanX) < 0.0001f && off.Winds == 0 &&
                  MathF.Abs(scaled.MeanX - none.MeanX) < 0.0001f && blown.Spread < 0.002f && gusty.Spread > 0.01f,
                  $"wind : a VFX Force Field (5 m/s² to +X) blows the chain tip {blown.MeanX * 1000:F0} mm to +X (z {blown.MeanZ * 1000:F1} mm, no wind {none.MeanX * 1000:F2} mm), " +
                  $"a sphere field around it {inside.MeanX * 1000:F0} mm / away from it {(outside.MeanX - none.MeanX) * 1000:F2} mm, AffectsBonePhysics off / WindScale 0 do nothing, " +
                  $"turbulence 1 sways it (spread {gusty.Spread * 1000:F1} mm, turbulence 0 : {blown.Spread * 1000:F2} mm)");
        }
        yield return 0;

        // ---------- 画面の外 / 距離の LOD ----------
        {
            using var runner = new BonePhysicsRunner(engine);
            var w = runner.World;
            var root = makeBpChainRig(w, "Rig", new[] { "Hair_A" }, 4);
            var asset = makeBpAsset(0.1f, 0.1f, preroll: 0.5f, damping: 0.3f);
            w.Add(root, new BonePhysics(asset));
            var bone0 = bpFind(w, root, "Hair_A_0");
            // 頭を揺らし続ける (止めている間に動く → 戻った時は Reset で暴れない)
            var time = 0.0f;
            (int Steps, int Culled, int Sleeping, int HalfRate) run(int frames, (Matrix4x4, Vector3)? view)
            {
                if (view is { } v) runner.SetViews(v); else runner.SetViews(null);
                int steps = 0, culled = 0, sleeping = 0, half = 0;
                for (int f = 0; f < frames; f++)
                {
                    time += 1 / 60f;
                    var t = time;
                    runner.Step(1 / 60f, ww =>
                    {
                        ref var rt = ref ww.Get<Transform>(root);
                        rt.Position = new Vector3(0.3f * MathF.Sin(t * 3), 0, 0);
                        rt.MarkDirty();
                    });
                    var s = runner.Stats;
                    steps += s.Steps; culled += s.Culled; sleeping += s.Sleeping; half += s.HalfRate;
                }
                return (steps, culled, sleeping, half);
            }
            float tipSpeed()
            {
                var a = runner.GetParticles(root)[^1].Simulated;
                time += 1 / 60f;
                var t = time;
                runner.Step(1 / 60f, ww => { ref var rt = ref ww.Get<Transform>(root); rt.Position = new Vector3(0.3f * MathF.Sin(t * 3), 0, 0); rt.MarkDirty(); });
                return Vector3.Distance(runner.GetParticles(root)[^1].Simulated, a) * 60;
            }
            var near = run(60, bpView(new Vector3(0, 1.5f, -5), Vector3.UnitZ));
            var nearLod = runner.GetLod(root);
            var normalSpeed = 0.0f;
            for (int i = 0; i < 30; i++) normalSpeed = MathF.Max(normalSpeed, tipSpeed());
            var away = run(60, bpView(new Vector3(0, 1.5f, -5), -Vector3.UnitZ));
            var awayLod = runner.GetLod(root);
            var awayRotation = bpAngleDegrees(w.Get<Transform>(bone0).Rotation, Quaternion.Identity);
            var back = run(1, bpView(new Vector3(0, 1.5f, -5), Vector3.UnitZ));
            var backSpeed = tipSpeed();
            var mid = run(60, bpView(new Vector3(0, 1.5f, -30), Vector3.UnitZ));
            var midLod = runner.GetLod(root);
            // 遠い : 0.3 秒で重みを 0 へ下げてから止める
            var fading = run(6, bpView(new Vector3(0, 1.5f, -60), Vector3.UnitZ));
            var fadingLod = runner.GetLod(root);
            var far = run(60, bpView(new Vector3(0, 1.5f, -60), Vector3.UnitZ));
            var farLod = runner.GetLod(root);
            var farRotation = bpAngleDegrees(w.Get<Transform>(bone0).Rotation, Quaternion.Identity);
            var returned = run(1, bpView(new Vector3(0, 1.5f, -5), Vector3.UnitZ));
            var returnedLod = runner.GetLod(root);
            var returnSpeed = tipSpeed();
            run(30, bpView(new Vector3(0, 1.5f, -5), Vector3.UnitZ));
            var settledLod = runner.GetLod(root);
            // CullOffScreen = false なら後ろを向いても解く
            asset.Settings.CullOffScreen = false;
            asset.MarkValuesChanged();
            var keep = run(30, bpView(new Vector3(0, 1.5f, -5), -Vector3.UnitZ));
            // 最初のフレームと戻ったフレームは Reset (Preroll だけ解く = 刻み 0)
            check(near.Steps >= 116 && near.Culled == 0 && nearLod is { Culled: false, Lod: 0 } &&
                  away.Steps == 0 && away.Culled == 60 && awayLod.Culled && awayRotation < 1e-4f && back.Culled == 0 && backSpeed < normalSpeed + 0.05f &&
                  mid.Steps >= 58 && mid.Steps <= 62 && mid.HalfRate == 60 && midLod.Lod == 1 &&
                  fadingLod.LodWeight is > 0 and < 1 && fading.Steps > 0 && far.Sleeping >= 40 && far.Steps < fading.Steps + 30 && farLod.Sleeping && farRotation < 1e-4f &&
                  returned.Sleeping == 0 && !returnedLod.Sleeping && returnedLod.LodWeight < 0.1f && returnSpeed < normalSpeed + 0.05f && settledLod.LodWeight == 1 &&
                  keep.Culled == 0 && keep.Steps == 60,
                  $"culling / LOD : visible = 2 steps / frame, looking away stops it ({away.Culled} frames culled, bones at the animated pose) and turning back resets it " +
                  $"(tip {backSpeed:F2} m/s, normal up to {normalSpeed:F2} m/s), 30 m = half rate ({mid.Steps} steps / 60 frames), " +
                  $"60 m fades the weight ({fadingLod.LodWeight:F2} after 0.1 s) then sleeps ({far.Sleeping} frames), coming back resets and fades in " +
                  $"(weight {returnedLod.LodWeight:F2} -> {settledLod.LodWeight:F2}, tip {returnSpeed:F2} m/s), CullOffScreen off keeps simulating");
        }
        yield return 0;

        // ---------- カットシーン : 確認のスクラブ / 再生中の Seek で、役の揺れものを Reset ----------
        {
            var database = _app.Database;
            _app.Project.CreateFbxSamples();
            database.Refresh();
            yield return 0;
            var clipPath = $"{FbxSamples.Folder}/Arm_Wave.anm.fbx";
            Cutscene makeCutscene(Entity actor)
            {
                var cs = new Cutscene(2f, 30);
                var binding = cs.AddBinding("Actor", CutsceneBindingKind.Scene);
                binding.SceneObject = World.Get<EntityInfo>(actor).Id;
                binding.AddAnimationTrack().AddSection(0, 60, clipPath);
                return cs;
            }
            Entity makeActor(string name)
            {
                var actor = World.CreateEntity(name);
                World.Add(actor, new Transform(new Vector3(0, 80, 0)));
                World.Add(actor, new Animator());
                // 揺れものは止めておく (Reset の頼みが残るので見える)
                World.Add(actor, new BonePhysics(makeBpAsset(0.3f, 0.3f)) { Enabled = false });
                return actor;
            }
            // 確認 (編集中) : 同じ時間 → 頼まない / 時間を動かした → 頼む。役でない物は頼まない
            var previewActor = makeActor("_BpCsActor");
            var bystander = makeActor("_BpCsBystander");
            var previewCs = makeCutscene(previewActor);
            engine.CutscenePreview.Show(previewCs, 0.2f);
            engine.CutscenePreview.Show(previewCs, 0.2f);
            var sameTime = World.Get<BonePhysics>(previewActor).ResetPending;
            engine.CutscenePreview.Show(previewCs, 1.0f);
            var scrubbed = World.Get<BonePhysics>(previewActor).ResetPending;
            var bystanderScrub = World.Get<BonePhysics>(bystander).ResetPending;
            engine.CutscenePreview.End();
            Hierarchy.DestroyWithChildren(World, previewActor);
            Hierarchy.DestroyWithChildren(World, bystander);
            yield return 0;

            // 再生中 : 普通に進む間は頼まない / Seek → 頼む
            _app.TogglePlay();
            yield return 0;
            var actor = makeActor("_BpCsActor");
            var player = World.CreateEntity("_BpCsPlayer");
            World.Add(player, new Transform(Vector3.Zero));
            World.Add(player, new CutscenePlayer(makeCutscene(actor)));
            for (int i = 0; i < 5; i++) yield return 0;
            var playingPending = World.Get<BonePhysics>(actor).ResetPending;
            var animated = World.Get<Animator>(actor).Clip != null;
            World.Get<CutscenePlayer>(player).Seek(1.5f);
            yield return 0;
            var seekPending = World.Get<BonePhysics>(actor).ResetPending;
            _app.TogglePlay();
            yield return 0;
            check(!sameTime && scrubbed && !bystanderScrub && animated && !playingPending && seekPending,
                  $"cutscene : scrubbing the preview and Seek while playing ask the bound actor's BonePhysics to Reset " +
                  $"(same time : {sameTime}, scrubbed : {scrubbed}, not bound : {bystanderScrub}, playing : {playingPending}, after Seek : {seekPending})");
        }
        yield return 0;
    }
}
