using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;

namespace GameEngine.Editor;

// ==========================================================================
// エディターの確認 (v7.0 BP6) : 揺れものの見本 (Assets > Create Bone Physics Samples)
//   --editor-test --editor-test-section bonephysics6   (bonephysics の節と全体の --editor-test にも入る)
//   1. 書く : マテリアル / Doll.bonephysics.json / シーン / スクリプト。もう一度書いても同じバイト列
//   2. シーン : 人形 3 体 (15 本の鎖 + 13 の体のカプセル)、BonePhysicsDemo
//   3. 再生 : 走る人形の髪が後ろへ流れる / 風の人形が風下へ / テレポートの人形が飛ぶ / 暴れない (粒がアニメーションの位置から離れすぎない)
//   4. Build Game : 書き出したゲームとエディターの再生が同じに動く
//   bonephysics6-view : 撮影用 (見本のシーンを再生したまま BP_VIEW_SECONDS 秒)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> bonePhysics6()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var engine = _app.Engine;
        _app.CloseToolWindowsForTest();

        // ---------- 1. 書く ----------
        var written = BonePhysicsSamples.Write(database, assets);
        string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database.FullPath(path))));
        var hashes = written.Where(p => p.StartsWith("Assets/") && !p.EndsWith(".scene.json")).ToDictionary(p => p, hash);
        var again = BonePhysicsSamples.Write(database, assets);
        yield return 0;
        var same = hashes.All(kv => hash(kv.Key) == kv.Value);
        var scriptFile = Path.Combine(database.ProjectRoot, BonePhysicsSamples.Script);
        var doll = assets.LoadBonePhysics(BonePhysicsSamples.AssetPath);
        check(database.Find(BonePhysicsSamples.AssetPath)?.Kind == AssetKind.BonePhysics && database.Find(BonePhysicsSamples.ScenePath)?.Kind == AssetKind.Scene &&
              written.Count(p => p.EndsWith(".material.json")) == 5 && File.Exists(scriptFile) && File.ReadAllText(scriptFile) == BonePhysicsSamples.ScriptText && same &&
              doll.Chains.Count == 3 && doll.Colliders.Count == 13 && doll.Groups.Count == 3,
              $"[bonephysics6] samples written ({written.Count} files : 5 materials / Doll.bonephysics.json ({doll.Chains.Count} chain entries, {doll.Colliders.Count} colliders) / scene, " +
              $"the script is in Scripts); the same bytes when written again ({same})");

        // ---------- 2. シーン ----------
        _app.OpenScene(database.FullPath(BonePhysicsSamples.ScenePath));
        for (int i = 0; i < 3; i++) yield return 0;
        var demoType = gameType("BonePhysicsDemo");
        var dolls = BonePhysicsSamples.Dolls.Select(d => findByName(d.Name)).ToArray();
        var parts = 0;
        World.ForEach((Entity e, ref MeshRenderer _) => parts++);
        check(dolls.All(d => World.IsAlive(d) && World.Has<BonePhysics>(d) && World.GetPool(demoType).Has(d.Id)) && World.Has<VfxForceField>(findByName("Side Wind")) && parts > 200,
              $"[bonephysics6] the scene loads : 3 dolls with BonePhysics + BonePhysicsDemo, the side wind, {parts} mesh parts");

        // ---------- 3. 再生 ----------
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        var maxOffset = 0f;
        var dollMax = new float[3];
        var worst = new string[3];
        var teleportsSeen = 0;
        Vector3 runnerHair = default, windHair = default;
        for (int frame = 0; frame < 300; frame++)
        {
            yield return 0;
            teleportsSeen += engine.BonePhysicsStats.Teleports;
            // 暴れない : 粒と親の粒の距離が、アニメーションの距離の 1.25 倍を超えない (伸びない) / 数が有限
            for (int k = 0; k < dolls.Length; k++)
            {
                var ps = engine.GetBonePhysicsParticles(dolls[k]);
                var parents = engine.GetBonePhysicsParticleParents(dolls[k]);
                for (int i = 0; i < ps.Length && i < parents.Length; i++)
                {
                    var (s, a) = ps[i];
                    if (!float.IsFinite(s.X + s.Y + s.Z)) { dollMax[k] = 99; continue; }
                    if (parents[i] < 0) continue;
                    var rest = Vector3.Distance(a, ps[parents[i]].Animated);
                    var ratio = rest > 1e-4f ? Vector3.Distance(s, ps[parents[i]].Simulated) / rest : 0;
                    if (ratio > dollMax[k]) { dollMax[k] = ratio; worst[k] = $"{i} ({string.Join("", engine.GetBonePhysicsChains(dolls[k]).Where(c => c.Particles.Contains(i)).Select(c => c.Root))}) frame {frame}"; }
                }
            }
            maxOffset = dollMax.Max();
            if (frame >= 200)
            {
                // 髪 (最初の 25 粒) の 解いた − アニメーション、人形の向きの空間で (+Z = 前)
                Vector3 local(Entity d)
                {
                    var rotation = Quaternion.Inverse(World.Get<Transform>(d).Rotation);
                    var p = engine.GetBonePhysicsParticles(d).Take(25).ToArray();
                    return Vector3.Transform(bpMeanOffset(p), rotation);
                }
                runnerHair += local(dolls[0]) / 100;
                windHair += bpMeanOffset(engine.GetBonePhysicsParticles(dolls[1]).Take(25).ToArray()) / 100;
            }
        }
        var info = BonePhysicsSamples.Dolls.Select((d, i) => (d.Name, Bp: World.Get<BonePhysics>(dolls[i]))).ToArray();
        object demoValue(Entity d, string name)
        {
            var boxed = World.GetPool(demoType).GetBoxed(d.Id);
            return boxed.GetType().GetField(name)!.GetValue(boxed)!;
        }
        var teleports = (int)demoValue(dolls[2], "Teleports");
        var turns = (int)demoValue(dolls[2], "Turns");
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;
        check(info.All(x => x.Bp.ChainCount == 15 && x.Bp.Warning == null) && engine.BonePhysicsStats.Instances >= 0,
              $"[bonephysics6] each doll binds 15 chains without warnings ({string.Join(", ", info.Select(x => $"{x.Name} {x.Bp.ChainCount}"))})");
        var runnerSway = new Vector2(runnerHair.X, runnerHair.Z).Length();
        check(runnerSway > 0.01f && windHair.X > 0.02f && teleports >= 1 && teleportsSeen >= 1 && turns >= 1 && maxOffset < 1.2f,
              $"[bonephysics6] playing : the runner's hair swings ({runnerSway * 1000:F0} mm sideways, {runnerHair.X * 1000:F0} / {runnerHair.Z * 1000:F0} mm), the side wind blows the hair to +X ({windHair.X * 1000:F0} mm), " +
              $"the teleport doll jumps {teleports} times (the sim saw {teleportsSeen}), nothing explodes (longest stretch {string.Join(" / ", dollMax.Select(m => $"{m:F2}"))} x of the bone length : {string.Join(" / ", worst)})");

        // ---------- 4. Build Game (書き出したゲームとエディターの再生を比べる) ----------
        var builder = _app.BuildWindow.Builder;
        var buildFolder = Path.Combine(Path.GetTempPath(), "ge_editor_test_build_bonephysics");
        if (Directory.Exists(buildFolder)) Directory.Delete(buildFolder, true);
        var buildSettings = new BuildSettings
        {
            ProductName = "Bone Physics Demo Test", Width = 640, Height = 360, VSync = false, OutputFolder = buildFolder,
            IncludeDotnet = false, PackAssets = false, Scenes = { BonePhysicsSamples.ScenePath },
        };
        var dependencies = builder.CollectAssets(buildSettings);
        var task = Task.Run(() => builder.Build(buildSettings, dependencies));
        while (!task.IsCompleted) yield return 0;
        var build = task.Result;
        var builtAsset = build.Ok && File.Exists(Path.Combine(buildFolder, "Data", BonePhysicsSamples.AssetPath.Replace('/', Path.DirectorySeparatorChar)));
        check(build.Ok && builtAsset, $"[bonephysics6] build bonephysics_demo ({(build.Ok ? $"{build.TotalMs / 1000:F1} s, the .bonephysics.json is in Data : {builtAsset}" : build.Error)})");
        if (!build.Ok) yield break;
        const int compareFrames = 150;
        var dt = Time.FixedDeltaTime;
        var dumpFile = Path.Combine(buildFolder, "dump.txt");
        string run()
        {
            var startInfo = new ProcessStartInfo(build.ExePath) { UseShellExecute = false };
            foreach (var argument in new[] { "--scene", BonePhysicsSamples.ScenePath, "--capture-dt", dt.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                                             "--frames", compareFrames.ToString(), "--dump", dumpFile })
                startInfo.ArgumentList.Add(argument);
            using var player = Process.Start(startInfo)!;
            if (!player.WaitForExit(90000)) player.Kill();
            var log = Path.Combine(buildFolder, "Player.log");
            return File.Exists(log) ? File.ReadAllText(log) : "";
        }
        var playerTask = Task.Run(run);
        while (!playerTask.IsCompleted) yield return 0;
        var playerLog = playerTask.Result;
        var playerDump = File.Exists(dumpFile) ? File.ReadAllText(dumpFile) : "";
        var logOk = playerLog.Contains("[BonePhysicsDemo] ready") && !playerLog.Contains("[Error]") && !playerLog.Contains("[BonePhysics] ");
        check(playerDump.Length > 0 && logOk, "[bonephysics6] the built game runs the demo (BonePhysicsDemo ready, no Bone Physics warnings)");
        if (!logOk) Console.WriteLine(playerLog);
        if (playerDump.Length > 0)
        {
            _app.OpenScene(database.FullPath(BonePhysicsSamples.ScenePath));
            yield return 0;
            Time.CaptureDeltaTime = dt;
            _app.TogglePlay();
            for (int i = 0; i < compareFrames; i++) yield return 0;
            var editorDump = SceneState.Dump(World);
            _app.TogglePlay();
            Time.CaptureDeltaTime = 0;
            var differences = new List<string>();
            var (differenceCount, maxError) = SceneState.Compare(editorDump, playerDump, 1e-4f, differences);
            foreach (var difference in differences.Take(20)) Console.WriteLine($"[Test]   {difference}");
            check(differenceCount == 0, $"[bonephysics6] the built game sways the same as play in the editor : bonephysics_demo ({World.EntityCount} entities, max error {maxError:G3})");
        }
        Directory.Delete(buildFolder, true);
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
    }

    // ======================================================================
    // bonephysics-girl : Package の SampleProject の Girl で見本を作る (--project <SampleProject>。Girl が無いプロジェクトでは何もしない)
    //   Girl.bonephysics.json : Auto Setup (骨の名前 + スキンの頂点) → 髪 5 / スカート 8 / リボン 2 + 体のカプセル
    //     2026-12-16 : 手で合わせたファイル (鎖の根が全部今の骨にある) があれば、それを使い書き換えない (Auto Setup は無い時だけ)
    //   Assets/Scenes/bonephysics_girl.scene.json : fbx_girl を元に Girl を 3 人 (Idle / Walk / Dash) に揺れものを付ける
    // ======================================================================
    private const string GirlFolder = "Assets/Models/fbx/sampleGirl/Girl_reskininng";
    private IEnumerable<int> bonePhysicsGirl()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        _app.CloseToolWindowsForTest();
        if (database.Find($"{GirlFolder}/Girl.skl.fbx") == null || database.Find("Assets/Scenes/fbx_girl.scene.json") == null)
        {
            Console.WriteLine("[bonephysics-girl] skipped : this project has no Girl (run with --project <Package/Project/SampleProject>)");
            yield break;
        }
        // fbx_girl の地面 / 太陽 / カメラを使い、Girl は CreateAnimated で作り直す (fbx_girl の Girl は 1 つのメッシュで SkinnedMesh が無く、骨で曲がらない)
        _app.OpenScene(database.FullPath("Assets/Scenes/fbx_girl.scene.json"));
        for (int i = 0; i < 3; i++) yield return 0;
        Hierarchy.DestroyWithChildren(World, findByName("Girl"));
        var skeletonEntry = database.Find($"{GirlFolder}/Girl.skl.fbx")!;
        var girlMaterial = assets.LoadMaterial($"{GirlFolder}/Girl_Materials/Material.001.material.json");
        var girl = _app.CreateAnimated(skeletonEntry, Vector3.Zero, Entity.Null);
        var girlParts = EditorWorld.WithDescendants(World, girl).Where(e => World.Has<MeshRenderer>(e)).ToList();
        foreach (var part in girlParts) World.Get<MeshRenderer>(part).Materials = new Material?[] { girlMaterial };
        var bones = EditorWorld.WithDescendants(World, girl).Where(e => e != girl && !World.Has<MeshRenderer>(e)).ToList();

        // ---------- アセット ----------
        var assetPath = $"{GirlFolder}/Girl.bonephysics.json";
        var boneNames = bones.Select(b => World.GetName(b)).ToHashSet();
        var existingPath = database.FullPath(assetPath);
        var existing = File.Exists(existingPath) ? BonePhysicsAsset.FromJson(File.ReadAllText(existingPath)) : null;
        var handTuned = existing != null && existing.Chains.Count > 0 && existing.Chains.All(c => boneNames.Contains(c.Root)) &&
                        existing.Colliders.All(c => boneNames.Contains(c.Bone));
        int hairChains, skirtChains, ribbonChains;
        if (handTuned)
        {
            int countOf(string prefix) => existing!.Chains.Count(c => c.Enabled && c.Root.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            (hairChains, skirtChains, ribbonChains) = (countOf("Hair_"), countOf("Skirt_"), countOf("Ribbon_"));
            Console.WriteLine($"[bonephysics-girl] keep the tuned {assetPath} : groups {string.Join(", ", existing!.Groups.Select(g => g.Name))}, {existing.Chains.Count} chains, {existing.Colliders.Count} colliders");
            check(hairChains == 20 && skirtChains >= 8 && ribbonChains == 2 && existing.Colliders.Count >= 9,
                  $"[bonephysics-girl] Girl.bonephysics.json fits the skeleton : hair {hairChains} / skirt {skirtChains} / ribbon {ribbonChains} chains, {existing.Colliders.Count} colliders");
        }
        else
        {
            var asset = BonePhysicsAsset.FromJson(BonePhysicsAsset.DefaultJson());
            asset.Skeleton = $"{GirlFolder}/Girl.skl.fbx";
            asset.PreviewModel = $"{GirlFolder}/Girl.mod.fbx";
            asset.PreviewClips = new() { $"{GirlFolder}/Girl_Idle.anm.fbx", $"{GirlFolder}/Girl_Walk.anm.fbx", $"{GirlFolder}/Girl_Dash.anm.fbx" };
            var skin = BonePhysicsAutoSetup.CollectSkin(assets, database, asset.PreviewModel);
            var result = BonePhysicsAutoSetup.Run(asset, World, bones, skin);
            foreach (var note in result.Notes) Console.WriteLine($"[bonephysics-girl] {note}");
            // 2026-12-12 : 新しい Girl (Meshy の 1 つに繋がったメッシュ) は Head / UpperArm に髪の頂点も載るので、肌から測った形が髪の骨を呑み、
            //   2 cm まで縮められる (頭も腕も素通りになる)。そうなった物は前のファイルの形 (同じ体の骨で合わせた値) を残す
            var previousPath = database.FullPath(assetPath);
            if (File.Exists(previousPath))
            {
                var previous = BonePhysicsAsset.FromJson(File.ReadAllText(previousPath));
                foreach (var c in asset.Colliders)
                {
                    var old = previous.Colliders.FirstOrDefault(o => o.Bone == c.Bone);
                    if (c.Radius > 0.03f || old == null || old.Radius <= 0.03f) continue;
                    Console.WriteLine($"[bonephysics-girl] {c.Bone} : keep the previous shape (r {old.Radius * 100:F1} cm) instead of the shrunk {c.Radius * 100:F1} cm");
                    (c.Position, c.Rotation, c.Radius, c.HalfHeight) = (old.Position, old.Rotation, old.Radius, old.HalfHeight);
                }
            }
            Console.WriteLine($"[bonephysics-girl] Auto Setup : {result}");
            Console.WriteLine($"[bonephysics-girl] colliders : {string.Join(", ", asset.Colliders.Select(c => $"{c.Bone} r {c.Radius * 100:F1} cm h {c.HalfHeight * 100:F1} cm"))}");
            assets.NoteOwnWrite(database.FullPath(assetPath));
            File.WriteAllText(database.FullPath(assetPath), asset.ToJson(), new System.Text.UTF8Encoding(false));
            database.Refresh();
            assets.ReloadBonePhysics(assetPath);
            check(result.HairChains == 20 && result.SkirtChains >= 8 && result.RibbonChains == 2 && result.Colliders >= 9 && result.FittedColliders >= 5,
                  $"[bonephysics-girl] Auto Setup on Girl : {result} (skin of {skin.Count} bones)");
            (hairChains, skirtChains, ribbonChains) = (result.HairChains, result.SkirtChains, result.RibbonChains);
        }
        var chainCount = hairChains + skirtChains + ribbonChains;

        // ---------- シーン : 3 人 ----------
        var clips = new[] { ("Girl Idle", "Girl_Idle", -1.3f), ("Girl Walk", "Girl_Walk", 0.0f), ("Girl Dash", "Girl_Dash", 1.3f) };
        var loaded = assets.LoadBonePhysics(assetPath);
        var girls = new List<Entity>();
        foreach (var (name, clip, x) in clips)
        {
            _app.Selected = girl;
            var e = girls.Count == 0 ? girl : _app.Duplicate();
            World.SetName(e, name);
            ref var tr = ref World.Get<Transform>(e);
            tr.Position = new Vector3(x, tr.Position.Y, tr.Position.Z);
            tr.MarkDirty();
            ref var animator = ref World.Get<Animator>(e);
            animator.Clip = assets.LoadAnimationClip($"{GirlFolder}/{clip}.anm.fbx");
            animator.Loop = true;
            animator.Playing = true;
            if (!World.Has<BonePhysics>(e)) World.Add(e, new BonePhysics(loaded));   // 複製した 2 人目からは付いている
            girls.Add(e);
        }
        var camera = findByName("Main Camera");
        World.Get<Transform>(camera) = Transform.LookingAt(new Vector3(0, 1.1f, -4.4f), new Vector3(0, 0.85f, 0));
        var scenePath = "Assets/Scenes/bonephysics_girl.scene.json";
        _app.SaveSceneTo(database.FullPath(scenePath));
        database.Refresh();
        _app.OpenScene(database.FullPath(scenePath));
        for (int i = 0; i < 3; i++) yield return 0;
        girls = clips.Select(c => findByName(c.Item1)).ToList();

        // ---------- 再生 ----------
        var engine = _app.Engine;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        var stretch = new float[girls.Count];
        var worst = new string[girls.Count];
        for (int frame = 0; frame < 240; frame++)
        {
            yield return 0;
            for (int k = 0; k < girls.Count; k++)
            {
                var ps = engine.GetBonePhysicsParticles(girls[k]);
                var parents = engine.GetBonePhysicsParticleParents(girls[k]);
                for (int i = 0; i < ps.Length && i < parents.Length; i++)
                {
                    if (!float.IsFinite(ps[i].Simulated.X + ps[i].Simulated.Y + ps[i].Simulated.Z)) { stretch[k] = 99; continue; }
                    if (parents[i] < 0) continue;
                    var rest = Vector3.Distance(ps[i].Animated, ps[parents[i]].Animated);
                    var ratio = rest > 1e-4f ? Vector3.Distance(ps[i].Simulated, ps[parents[i]].Simulated) / rest : 0;
                    if (ratio > stretch[k])
                    {
                        stretch[k] = ratio;
                        worst[k] = $"{i} ({string.Join("", engine.GetBonePhysicsChains(girls[k]).Where(c => c.Particles.Contains(i)).Select(c => c.Root))}, rest {rest * 100:F1} cm) frame {frame}";
                    }
                }
            }
        }
        Console.WriteLine($"[bonephysics-girl] worst stretch : {string.Join(" / ", worst)}");
        var info = girls.Select(g => World.Get<BonePhysics>(g)).ToArray();
        var skinStats = engine.SkinningStats;
        Console.WriteLine($"[bonephysics-girl] skinning : {engine.SkinningStats}, skinned meshes {string.Join(",", EditorWorld.WithDescendants(World, girls[0]).Where(e => World.Has<SkinnedMesh>(e)).Select(e => $"{World.GetName(e)} bound {World.Get<SkinnedMesh>(e).BoundBoneCount}"))}");
        Console.WriteLine($"[bonephysics-girl] animation : {engine.AnimationStats} / " + string.Join(" / ", girls.Select(g => { var an = World.Get<Animator>(g); return $"{an.Clip?.Name} bound {an.BoundBoneCount} animated {an.AnimatedBoneCount} t {an.Time:F2}"; })));
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;
        check(info.All(b => b.ChainCount == chainCount && b.Warning == null) && stretch[0] < 1.25f && stretch.All(s => s < 2.5f) && skinStats.Objects >= 3,
              $"[bonephysics-girl] bonephysics_girl plays : {skinStats.Objects} skinned meshes, 3 girls bind {string.Join(" / ", info.Select(b => b.ChainCount))} chains, longest stretch (Idle / Walk / Dash) {string.Join(" / ", stretch.Select(s => $"{s:F2}"))} x (Walk / Dash : the thigh pushes the short first skirt bone (4 cm) a few cm)");
    }

    // 撮影用 : 見本のシーンを再生したまま待つ (PrintWindow で撮る)。BP_VIEW_SECONDS 秒 (既定 20)、BP_VIEW_SCENE でシーンを変えられる
    private IEnumerable<int> bonePhysics6View()
    {
        var database = _app.Database;
        _app.CloseToolWindowsForTest();
        var scene = Environment.GetEnvironmentVariable("BP_VIEW_SCENE") ?? BonePhysicsSamples.ScenePath;
        if (scene == BonePhysicsSamples.ScenePath && database.Find(scene) == null) BonePhysicsSamples.Write(database, _app.Engine.Assets);
        _app.OpenScene(database.FullPath(scene));
        yield return 0;
        _app.TogglePlay();
        var seconds = float.TryParse(Environment.GetEnvironmentVariable("BP_VIEW_SECONDS"), out var s) ? s : 20;
        Console.WriteLine($"[BonePhysicsView] playing {scene} for {seconds} s");
        foreach (var w in bpWait(seconds)) yield return w;
        check(_app.Engine.BonePhysicsStats.Instances >= 1, "bone physics sample view");
        _app.TogglePlay();
        yield return 0;
    }
}
