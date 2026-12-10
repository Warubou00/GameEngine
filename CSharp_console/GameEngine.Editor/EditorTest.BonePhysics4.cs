using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// エディターの確認 (v6.6 BP4) : Bone Physics Editor の窓
//   --editor-test --editor-test-section bonephysics-editor   (bonephysics の節と全体の --editor-test にも入る)
//   --editor-test-section bonephysics-view : 窓を開いたまま待つ (PrintWindow で撮る。BP_VIEW_SECONDS 秒、既定 20)
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string BonePhysicsEditorTestFolder = "Assets/_BonePhysicsEditorTest";

    // 経った時間 (秒) だけ待つ (エディターは 1 フレームが速いので、フレームの数で待たない)
    private static IEnumerable<int> bpWait(float seconds)
    {
        var waited = 0.0f;
        for (int i = 0; i < 20000 && waited < seconds; i++) { yield return 0; waited += Time.DeltaTime; }
    }

    // 粒の (解いた位置 − アニメーションの位置) の平均
    private static Vector3 bpMeanOffset((Vector3 Simulated, Vector3 Animated)[] particles) =>
        particles.Length == 0 ? Vector3.Zero : particles.Aggregate(Vector3.Zero, (s, p) => s + (p.Simulated - p.Animated)) / particles.Length;

    private IEnumerable<int> bonePhysicsEditor()
    {
        var engine = _app.Engine;
        var database = _app.Database;
        var editor = _app.BonePhysicsEditor;
        _app.CloseToolWindowsForTest();

        // ---------- Project : 作る / 窓で開く / 見本の骨 ----------
        var folder = BonePhysicsEditorTestFolder;
        Directory.CreateDirectory(database.FullPath(folder));
        database.Refresh();
        _app.Project.CreateFolderForTest(folder);
        var created = _app.Project.CreateBonePhysicsAsset("Girl");
        yield return 0;
        var opened = created != null && _app.OpenBonePhysics(created);
        for (int i = 0; i < 3; i++) yield return 0;
        var asset = editor.Asset;
        check(created == $"{folder}/Girl.bonephysics.json" && database.Find(created)?.Kind == AssetKind.BonePhysics && opened && editor.IsOpen &&
              editor.Preview != null && editor.UsingTestRig && editor.Bones.Count == 72 && asset != null && asset.Groups.Count == 3 && asset.Chains.Count == 0 &&
              ReferenceEquals(asset, engine.Assets.LoadBonePhysics(created)) && editor.MatchBones("Hair_*_0").Count == 5,
              $"Project > Create > Bone Physics makes a .bonephysics.json and opens Bone Physics Editor with a test rig ({editor.Bones.Count} bones, " +
              $"{asset?.Groups.Count} groups), the window edits the same asset instance the game loads");
        if (asset == null || created == null) yield break;
        var preview = editor.Preview!;
        BonePhysics previewBp() => preview.World.Get<BonePhysics>(editor.Root);

        // ---------- 名前で足す : Hair_*_0 → 5 本 ----------
        var matched = editor.AddChains("Hair_*_0", "Hair");
        foreach (var w in bpWait(0.8f)) yield return w;
        var hairBp = previewBp();
        var chainBones = editor.ChainOfBones();
        var hanging = bpMeanOffset(preview.GetBonePhysicsParticles(editor.Root));
        check(matched == 5 && asset.Chains.Count == 1 && asset.Chains[0].Group == "Hair" && hairBp.ChainCount == 5 && hairBp.ParticleCount == 25 &&
              chainBones.Count == 20 && preview.BonePhysicsInstances == 1 && editor.DrawnParticles == 25 && editor.LineCount > 100 && editor.UndoCount == 1,
              $"Add Chains by Name (Hair_*_0) adds one chain entry that binds 5 strands in the preview ({hairBp.ParticleCount} particles, {chainBones.Count} chain bones, " +
              $"{editor.LineCount} lines drawn)");

        // ---------- 値を変える → プレビューの粒が動く → Undo で戻る ----------
        asset.Groups[0].GravityScale = -1;
        editor.ValuesChanged();
        foreach (var w in bpWait(1.0f)) yield return w;
        var lifted = bpMeanOffset(preview.GetBonePhysicsParticles(editor.Root));
        var versionBefore = asset.Version;
        editor.Undo();
        foreach (var w in bpWait(1.0f)) yield return w;
        var undone = bpMeanOffset(preview.GetBonePhysicsParticles(editor.Root));
        check(lifted.Y > hanging.Y + 0.005f && asset.Groups[0].GravityScale == 1 && asset.Version > versionBefore && undone.Y < lifted.Y - 0.005f &&
              previewBp().ChainCount == 5,
              $"changing a value moves the preview particles at once (gravity scale -1 : mean offset {hanging.Y * 1000:F1} -> {lifted.Y * 1000:F1} mm) " +
              $"and Undo brings it back ({undone.Y * 1000:F1} mm)");
        editor.Redo();
        check(asset.Groups[0].GravityScale == -1, "redo");
        editor.Undo();

        // ---------- 止める / 1 刻み / Reset ----------
        editor.Playing = false;
        for (int i = 0; i < 3; i++) yield return 0;
        var paused = preview.GetBonePhysicsParticles(editor.Root).Select(p => p.Simulated).ToArray();
        for (int i = 0; i < 10; i++) yield return 0;
        var stillPaused = preview.GetBonePhysicsParticles(editor.Root).Select(p => p.Simulated).ToArray();
        var pausedDiff = paused.Zip(stillPaused, Vector3.Distance).Max();
        // 1 刻み : 先に揺らしておく (横へ速く動かす)
        editor.Playing = true;
        editor.Movement = BonePhysicsEditor.Motion.BackAndForth;
        editor.MotionSpeed = 4;
        foreach (var w in bpWait(0.3f)) yield return w;
        editor.Playing = false;
        for (int i = 0; i < 3; i++) yield return 0;
        var beforeStep = preview.GetBonePhysicsParticles(editor.Root).Select(p => p.Simulated).ToArray();
        editor.StepOnce();
        for (int i = 0; i < 3; i++) yield return 0;
        var stepSteps = 0;
        var afterStep = preview.GetBonePhysicsParticles(editor.Root).Select(p => p.Simulated).ToArray();
        var stepDiff = beforeStep.Zip(afterStep, Vector3.Distance).Max();
        editor.StepOnce();
        yield return 0;
        stepSteps = preview.BonePhysicsStats.Steps;
        check(pausedDiff < 1e-6f && stepDiff > 1e-5f && !editor.Playing,
              $"Pause freezes the sway ({pausedDiff * 1000:F4} mm in 10 frames) and Step advances one step ({stepDiff * 1000:F2} mm, {stepSteps} steps)");

        // ---------- キャラを動かす / テレポート / 急に止まる ----------
        editor.Playing = true;
        editor.Speed = 1;
        foreach (var w in bpWait(0.3f)) yield return w;
        var movedX = MathF.Abs(preview.World.Get<Transform>(editor.Root).Position.X);
        editor.SuddenStop();
        editor.Teleport();
        var teleports = 0;
        for (int i = 0; i < 10; i++) { yield return 0; teleports += preview.BonePhysicsStats.Teleports; }
        var rootZ = preview.World.Get<Transform>(editor.Root).Position.Z;
        editor.Movement = BonePhysicsEditor.Motion.Run;
        foreach (var w in bpWait(0.3f)) yield return w;
        var ranZ = preview.World.Get<Transform>(editor.Root).Position.Z;
        editor.SuddenStop();
        check(movedX > 0.05f && teleports >= 1 && MathF.Abs(rootZ - 3) < 1e-3f && ranZ > rootZ + 0.3f && editor.Movement == BonePhysicsEditor.Motion.Still,
              $"the character moves back and forth ({movedX:F2} m), Teleport jumps 3 m and the sim treats it as a teleport ({teleports}), Run moves forward ({ranZ - rootZ:F2} m), Stop stops");

        // ---------- 風 / 比べる (揺れなし) ----------
        editor.ResetSimulation();
        editor.WindStrength = 12;
        editor.WindYaw = 90;   // +X へ
        foreach (var w in bpWait(1.5f)) yield return w;
        var windy = bpMeanOffset(preview.GetBonePhysicsParticles(editor.Root));
        editor.WindStrength = 0;
        editor.PhysicsEnabled = false;
        for (int i = 0; i < 3; i++) yield return 0;
        var offInstances = preview.BonePhysicsInstances;
        editor.PhysicsEnabled = true;
        for (int i = 0; i < 3; i++) yield return 0;
        check(windy.X > 0.01f && offInstances == 0 && preview.BonePhysicsInstances == 1,
              $"the preview wind blows the strands to +X ({windy.X * 1000:F1} mm), Physics off shows the pose without sway");

        // ---------- 自動の保存 (JSON) ----------
        editor.AddChains("Skirt_*_0", "Skirt");
        editor.AddChains("Ribbon_*_0", "Ribbon");
        asset.Groups[1].Drag = 1.75f;
        editor.ValuesChanged();
        foreach (var w in bpWait(1.0f)) yield return w;
        var saved = File.ReadAllText(database.FullPath(created));
        var reread = BonePhysicsAsset.FromJson(saved);
        check(editor.SaveCount > 0 && !editor.Dirty && saved == asset.ToJson() && reread.Chains.Select(c => c.Root).SequenceEqual(new[] { "Hair_*_0", "Skirt_*_0", "Ribbon_*_0" }) &&
              reread.Groups[1].Drag == 1.75f && previewBp().ChainCount == 15,
              $"the window saves a little after a change ({editor.SaveCount} saves, {reread.Chains.Count} chain entries -> {previewBp().ChainCount} chains in the preview)");

        // ---------- 再生中のシーンのキャラに、窓で変えた値がすぐ効く ----------
        _app.TogglePlay();
        yield return 0;
        var rig = World.CreateEntity("_BpEditorRig");
        World.Add(rig, new Transform(new Vector3(30, 60, 30)));
        BonePhysicsSamples.BuildTestRig(World, rig);
        asset.Settings.CullOffScreen = false;   // カメラから離れた所に置くので
        asset.Settings.LodDistance = new float[] { 0, 0 };
        editor.ValuesChanged();
        World.Add(rig, new BonePhysics(engine.Assets.LoadBonePhysics(created)));
        foreach (var w in bpWait(1.0f)) yield return w;
        var sceneHang = bpMeanOffset(engine.GetBonePhysicsParticles(rig));
        var sceneChains = World.Get<BonePhysics>(rig).ChainCount;
        foreach (var g in asset.Groups) g.GravityScale = -1;
        editor.ValuesChanged();
        foreach (var w in bpWait(1.0f)) yield return w;
        var sceneLifted = bpMeanOffset(engine.GetBonePhysicsParticles(rig));
        foreach (var g in asset.Groups) g.GravityScale = 1;
        editor.ValuesChanged();
        _app.TogglePlay();
        yield return 0;
        check(sceneChains == 15 && sceneLifted.Y > sceneHang.Y + 0.005f,
              $"a value changed in the window takes effect at once on a character in the playing scene ({sceneChains} chains, mean offset {sceneHang.Y * 1000:F1} -> {sceneLifted.Y * 1000:F1} mm)");

        // ---------- キャラを変える (FBX の骨) / 骨の木から鎖を作る / 外す ----------
        _app.Project.CreateFbxSamples();
        database.Refresh();
        yield return 0;
        var skeletonPath = $"{FbxSamples.Folder}/Robot.skl.fbx";
        editor.SetCharacter(skeletonPath, $"{FbxSamples.Folder}/Robot.mod.fbx", $"{FbxSamples.Folder}/Robot_Walk.anm.fbx");
        for (int i = 0; i < 5; i++) yield return 0;
        var robotBones = editor.Bones.Count;
        var robotSkeleton = engine.Assets.LoadSkeleton(skeletonPath);
        var robotRig = !editor.UsingTestRig && editor.CharacterError == null && preview.World.Has<Animator>(editor.Root) && preview.World.Get<Animator>(editor.Root).Clip != null;
        var chainsBefore = asset.Chains.Count;
        var arm = editor.Bones.FirstOrDefault(b => preview.World.Get<EntityInfo>(b).Name.Contains("Arm", StringComparison.OrdinalIgnoreCase));
        if (!arm.IsNull) editor.AddChainFrom(arm, "Ribbon");
        var armChains = asset.Chains.Count;
        editor.RemoveChain(asset.Chains.Count - 1);
        editor.SetCharacter(null, null, null);
        for (int i = 0; i < 3; i++) yield return 0;
        check(robotRig && robotBones == robotSkeleton.Bones.Count && !arm.IsNull && armChains == chainsBefore + 1 && asset.Chains.Count == chainsBefore &&
              editor.UsingTestRig && editor.Bones.Count == 72 && asset.Skeleton == null,
              $"choosing a skeleton / model / clip previews that character ({robotBones} bones, animated), Make Chain From Here / Remove Chain, back to the test rig");

        // ---------- グループ : プリセットから足す / 名前を変える / 消す ----------
        var stiff = editor.AddGroup("Stiff");
        var groupsAfterAdd = asset.Groups.Count;
        editor.Undo();
        var groupsAfterUndo = asset.Groups.Count;
        editor.Close();
        yield return 0;
        var final = BonePhysicsAsset.FromJson(File.ReadAllText(database.FullPath(created)));
        check(stiff.Name == "Stiff" && groupsAfterAdd == 4 && groupsAfterUndo == 3 && !editor.IsOpen && final.Groups.Count == 3 && final.Chains.Count == 3,
              $"+ Group adds a preset group (undo removes it), closing the window saves ({final.Chains.Count} chains, {final.Groups.Count} groups)");

        // 後片付け
        Directory.Delete(database.FullPath(folder), true);
        if (File.Exists(database.FullPath(folder) + ".meta")) File.Delete(database.FullPath(folder) + ".meta");
        database.Refresh();
        yield return 0;
    }

    // 窓を開いたまま待つ (PrintWindow で撮る)。見本の骨に 15 本の鎖、円を回る + 風
    private IEnumerable<int> bonePhysicsView()
    {
        var database = _app.Database;
        _app.CloseToolWindowsForTest();
        var folder = BonePhysicsEditorTestFolder;
        Directory.CreateDirectory(database.FullPath(folder));
        var path = $"{folder}/View.bonephysics.json";
        File.WriteAllText(database.FullPath(path), BonePhysicsSamples.TestRigAsset().ToJson(), new System.Text.UTF8Encoding(false));
        database.Refresh();
        yield return 0;
        _app.OpenBonePhysics(path);
        var editor = _app.BonePhysicsEditor;
        editor.Movement = Enum.TryParse<BonePhysicsEditor.Motion>(Environment.GetEnvironmentVariable("BP_VIEW_MOTION"), out var motion) ? motion : BonePhysicsEditor.Motion.Circle;
        editor.WindStrength = float.TryParse(Environment.GetEnvironmentVariable("BP_VIEW_WIND"), out var wind) ? wind : 4;
        editor.Selection = BonePhysicsEditor.SelectionKind.Group;
        editor.SelectedIndex = 1;
        var seconds = float.TryParse(Environment.GetEnvironmentVariable("BP_VIEW_SECONDS"), out var s) ? s : 20;
        Console.WriteLine($"[BonePhysicsView] open for {seconds} s");
        foreach (var w in bpWait(seconds)) yield return w;
        check(editor.IsOpen && editor.Preview != null && editor.Preview.BonePhysicsInstances == 1, "bone physics editor view");
        editor.Close();
        Directory.Delete(database.FullPath(folder), true);
        if (File.Exists(database.FullPath(folder) + ".meta")) File.Delete(database.FullPath(folder) + ".meta");
        database.Refresh();
        yield return 0;
    }
}
