using System.Numerics;
using GameEngine.Rendering;

namespace GameEngine.Editor;

// ==========================================================================
// v2.5 の確認 (--editor-test-section postfx) : ポストエフェクト
//   1. 種類 : エンジン共通のエフェクト (PE1 の 6 つ) / 差し込む所
//   2. プロファイル : JSON の往復 / 知らないエフェクトと項目を残す / AssetKind
//   3. カメラのプロファイル + Volume (Global / Box / Weight / Priority / VolumeMask) で混ぜた値
//   4. 描く : 有効なエフェクトだけ / Uber / 一時的な絵の使い回し / Render Graph にパスが出る / Frame Debugger にシェーダーの名前が出る
//   5. シェーダーだけのエフェクト (.posteffect.hlsl) : @param / コンパイル / 壊した時は前の物のまま / 直すと戻る
//   6. Inspector で変える → ファイルに書く → 元に戻す / Post FX の on / off
//   postfx-view:<名前> : 撮影用 (エフェクトを 1 つ効かせたまま止まる。None / Vignette / Chromatic / Gaussian / Radial / Directional / Mosaic / Shader / All)
//   postfx-bench : エフェクトごとの GPU の時間 (パスの時間)
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string PostFxFolder = "Assets/_PostFxTest";

    // テスト用のカメラ (シーンに無ければ作る) と、元の値
    private (Entity Entity, Camera Original, bool Created) postFxCamera()
    {
        foreach (var e in World.Entities)
        {
            if (World.Has<Camera>(e) && World.IsActive(e)) return (e, World.Get<Camera>(e), false);
        }
        var created = World.CreateEntity("_PostFxCamera");
        World.Add(created, new Transform(new Vector3(0, 2, -8)));
        World.Add(created, new Camera());
        return (created, World.Get<Camera>(created), true);
    }

    private string writeProfile(string name, PostProcessProfile profile)
    {
        var path = $"{PostFxFolder}/{name}{PostProcessProfile.Extension}";
        Directory.CreateDirectory(_app.Database.FullPath(PostFxFolder));
        profile.Path = path;
        _app.Engine.Assets.SavePostProcessProfile(profile);
        _app.Database.Refresh();
        return path;
    }

    private PostProcessStack mainStack() => _app.Engine.Graphics.GetCameraPipeline(0)!.PostEffects;

    private IEnumerable<int> postEffects()
    {
        var assets = _app.Engine.Assets;
        var graphics = _app.Engine.Graphics;

        // ---------- 1. 種類 ----------
        string[] builtIn = ["Vignette", "Chromatic Aberration", "Gaussian Blur", "Radial Blur", "Directional Blur", "Mosaic", "Bloom", "Lens Flare", "God Ray",   // v2.6 : PE2 の 3 つ
                            "Depth Of Field", "Motion Blur", "Edge Outline", "Object Outline",   // v2.7 : PE3 の 4 つ
                            "Screen Space Reflection"];   // v2.8
        var known = PostEffectRegistry.Known;
        check(builtIn.All(n => known.Any(d => d.Name == n && d.BuiltIn)), $"[postfx] built-in effects ({string.Join(", ", known.Where(d => d.BuiltIn).Select(d => d.Name))})");
        check(PostEffectRegistry.Find("Mosaic")!.Point == PostEffectPoint.AfterAntiAliasing && PostEffectRegistry.Find("Gaussian Blur")!.Point == PostEffectPoint.BeforeTonemap,
              "[postfx] each effect has its point");
        var gaussFields = PostEffectRegistry.Find("Gaussian Blur")!.Fields;
        check(gaussFields.Any(f => f.Name == "Radius" && f.Range != null && f.Default is float r && r == 0) && gaussFields.Any(f => f.Name == "Downsample" && f.ValueType == typeof(BlurDownsample)),
              "[postfx] fields with range / default / enum");
        check(AssetDatabase.KindOf("a/b.postprocess.json") == AssetKind.PostProcessProfile && AssetDatabase.KindOf("a/b.posteffect.hlsl") == AssetKind.PostEffectShader &&
              AssetDatabase.KindOf("a/b.hlsl") == AssetKind.Shader, "[postfx] asset kinds");

        // ---------- 2. プロファイル ----------
        var p = new PostProcessProfile();
        p.Add("Vignette").SetOverride("Intensity", 0.5f);
        p.Find("Vignette")!.SetOverride("Color", new Vector3(0.1f, 0.2f, 0.3f));
        p.Add("Unknown Effect").Overrides["Foo"] = System.Text.Json.Nodes.JsonValue.Create(3)!;
        var json = p.ToJson();
        var q = PostProcessProfile.FromJson(json);
        check(q.ToJson() == json && q.Effects.Count == 2 && q.Find("Unknown Effect")!.Overrides.ContainsKey("Foo"), "[postfx] profile JSON round trip keeps unknown effects / values");
        check(PostEffectRegistry.Find("Vignette")!.GetValue(q.Find("Vignette")!, "Color") is Vector3 c && Math.Abs(c.Y - 0.2f) < 1e-6f, "[postfx] override values are read back with their type");
        var threw = false;
        try { PostProcessProfile.FromJson("{\"format\":\"Other\"}"); } catch (InvalidDataException) { threw = true; }
        check(threw, "[postfx] a different format is rejected");

        // ---------- 3. カメラ + Volume ----------
        var (cam, original, createdCamera) = postFxCamera();
        // v2.6 : プロファイルが無い時は Post FX の横に理由を出す
        World.Get<Camera>(cam).PostProcessProfile = "";
        for (int i = 0; i < 3; i++) yield return 0;
        check(_app.PostFxStatus == "no profile", $"[postfx] Post FX status explains a missing profile ({_app.PostFxStatus})");
        var camProfile = new PostProcessProfile();
        camProfile.Add("Vignette").SetOverride("Intensity", 0.2f);
        var camPath = writeProfile("Camera", camProfile);
        var volProfile = new PostProcessProfile();
        volProfile.Add("Vignette").SetOverride("Intensity", 0.6f);
        volProfile.Add("Gaussian Blur").SetOverride("Radius", 6.0f);
        var volPath = writeProfile("Volume", volProfile);

        ref var camera = ref World.Get<Camera>(cam);
        camera.PostProcessing = true;
        camera.PostProcessProfile = camPath;
        camera.VolumeMask = 0xFFFFFFFFu;
        for (int i = 0; i < 3; i++) yield return 0;
        float vignette() => (mainStack().GetSettings("Vignette") as VignetteSettings)?.Intensity ?? -1;
        check(mainStack().ProfileCount == 1 && mainStack().ActiveEffectCount == 1 && _app.PostFxStatus == "1 effect", $"[postfx] Post FX status shows the effect count ({_app.PostFxStatus})");
        check(Math.Abs(vignette() - 0.2f) < 1e-5f && mainStack().ActiveEffects.Contains("Vignette"), $"[postfx] the camera profile applies ({vignette():F3})");

        var volume = World.CreateEntity("_PostFxVolume");
        World.Add(volume, new Transform(Vector3.Zero));
        World.Add(volume, new Volume { Shape = VolumeShape.Global, Weight = 0.5f, Profile = volPath });
        for (int i = 0; i < 3; i++) yield return 0;
        check(Math.Abs(vignette() - 0.4f) < 1e-4f, $"[postfx] a global volume with weight 0.5 blends halfway (0.2 -> 0.6 : {vignette():F3})");
        check(mainStack().ActiveEffects.Contains("Gaussian Blur") && (mainStack().GetSettings("Gaussian Blur") as GaussianBlurSettings)?.Radius is float rad && Math.Abs(rad - 3.0f) < 1e-4f,
              "[postfx] effects only in the volume blend from their defaults (radius 0 -> 6 at 0.5 = 3)");

        // VolumeMask : 物のレイヤーが入っていなければ効かない
        World.Get<EntityInfo>(volume).Layer = 5;
        World.Get<Camera>(cam).VolumeMask = ~(1u << 5);
        for (int i = 0; i < 3; i++) yield return 0;
        check(Math.Abs(vignette() - 0.2f) < 1e-5f && !mainStack().ActiveEffects.Contains("Gaussian Blur"), "[postfx] Volume Mask excludes volumes on other layers");
        World.Get<Camera>(cam).VolumeMask = 0xFFFFFFFFu;

        // Box : とても大きい箱の中なら 1、遠くの箱なら 0。Priority の大きい方が後 (勝つ)
        ref var v = ref World.Get<Volume>(volume);
        v.Shape = VolumeShape.Box; v.Size = new Vector3(1.0e6f); v.Weight = 1.0f; v.BlendDistance = 0;
        for (int i = 0; i < 3; i++) yield return 0;
        check(Math.Abs(vignette() - 0.6f) < 1e-4f, $"[postfx] inside a box volume = full weight ({vignette():F3})");
        World.Get<Transform>(volume).Position = new Vector3(1.0e7f, 0, 0);
        World.Get<Volume>(volume).Size = new Vector3(10);
        for (int i = 0; i < 3; i++) yield return 0;
        check(Math.Abs(vignette() - 0.2f) < 1e-4f, $"[postfx] far from a box volume = no effect ({vignette():F3})");
        World.Get<Transform>(volume).Position = Vector3.Zero;
        World.Get<Volume>(volume).Shape = VolumeShape.Global;
        var low = new PostProcessProfile();
        low.Add("Vignette").SetOverride("Intensity", 0.9f);
        var lowPath = writeProfile("Low", low);
        var volume2 = World.CreateEntity("_PostFxVolume2");
        World.Add(volume2, new Volume { Shape = VolumeShape.Global, Weight = 1.0f, Profile = lowPath, Priority = -1 });
        for (int i = 0; i < 3; i++) yield return 0;
        check(Math.Abs(vignette() - 0.6f) < 1e-4f, $"[postfx] the higher priority volume wins ({vignette():F3})");
        World.DestroyEntity(volume2);

        // カメラの PostProcessing を切る / Post FX (エディター) を切る
        World.Get<Camera>(cam).PostProcessing = false;
        for (int i = 0; i < 3; i++) yield return 0;
        check(!mainStack().ActiveEffects.Any(), "[postfx] Camera.PostProcessing = false turns them off");
        World.Get<Camera>(cam).PostProcessing = true;
        graphics.PostEffectsEnabled = false;
        for (int i = 0; i < 3; i++) yield return 0;
        check(!mainStack().ActiveEffects.Any(), "[postfx] Graphics.PostEffectsEnabled = false (Post FX button) turns them off");
        graphics.PostEffectsEnabled = true;

        // ---------- 4. 描く : 全部のエフェクト → Render Graph / Frame Debugger ----------
        var all = assets.LoadPostProcessProfile(volPath);
        all.Find("Gaussian Blur")!.SetOverride("Radius", 8.0f);
        all.Add("Chromatic Aberration").SetOverride("Intensity", 0.5f);
        all.Add("Radial Blur").SetOverride("Strength", 0.1f);
        all.Add("Directional Blur").SetOverride("Length", 0.01f);
        all.Add("Mosaic").SetOverride("CellSize", 4.0f);
        all.Add("Bloom").SetOverride("Intensity", 0.5f);        // v2.6
        all.Add("Lens Flare").SetOverride("Intensity", 0.5f);
        all.Add("God Ray").SetOverride("Intensity", 1.0f);
        all.Add("Depth Of Field").SetOverride("MaxRadius", 6.0f);   // v2.7
        all.Add("Motion Blur").SetOverride("Intensity", 1.0f);
        all.Add("Edge Outline").SetOverride("Intensity", 1.0f);
        all.Add("Screen Space Reflection").SetOverride("Intensity", 1.0f);   // v2.8
        all.MarkChanged();
        graphics.MotionBlurInSceneView = true;   // エディターのカメラでも Motion Blur を掛ける (既定は掛けない)
        // Object Outline : MeshRenderer の付いた物に Outline を付ける (プロファイルに無くても効く)
        var outlined = World.Entities.FirstOrDefault(e => World.Has<MeshRenderer>(e) && World.IsActive(e) && !World.Has<Outline>(e));
        if (!outlined.IsNull) World.Add(outlined, new Outline { Width = 4 });
        assets.SavePostProcessProfile(all);   // 再生を止めるとファイルの値に戻るので、ファイルにも書く
        World.Get<Volume>(volume).Weight = 1.0f;
        // v2.6 : God Ray は平行光源が要る (シーンに無ければ作る)
        Entity? testLight = null;
        if (!graphics.HasMainLight)
        {
            var l = World.CreateEntity("_PostFxSun");
            World.Add(l, new Transform(Vector3.Zero) { Rotation = Quaternion.CreateFromYawPitchRoll(0.5f, 0.3f, 0) });
            World.Add(l, new DirectionalLight());
            testLight = l;
        }
        for (int i = 0; i < 4; i++) yield return 0;
        check(graphics.HasMainLight && graphics.MainLightDirection.LengthSquared() > 0.5f, $"[postfx] the main directional light is known ({graphics.MainLightDirection}, {graphics.MainLightColor})");
        // v2.7 : カメラの行列 (止まっていれば前のフレームと同じ) / アウトラインの番号
        check(graphics.TryGetCameraMatrices(0, out var vp, out var prevVp) && vp == prevVp && vp != Matrix4x4.Identity, "[postfx] camera matrices : previous == current while the camera does not move");
        check(OutlineSlots.ActiveCount >= 1 && OutlineSlots.SlotCount >= 1 && !outlined.IsNull && (World.Get<MeshRenderer>(outlined).AppliedObjectFlags >> 16) != 0,
              $"[postfx] Outline gives the renderer an outline slot ({OutlineSlots.ActiveCount} outlined, {OutlineSlots.SlotCount} slots)");
        var active = mainStack().ActiveEffects.ToList();
        check(builtIn.All(active.Contains), $"[postfx] every built-in effect is active ({string.Join(", ", active)})");
        var temps = mainStack().TemporaryCount;
        for (int i = 0; i < 5; i++) yield return 0;
        check(temps > 0 && temps <= 24 && mainStack().TemporaryCount == temps, $"[postfx] temporary targets are reused ({temps} targets, the same count every frame)");

        // Render Graph Viewer と同じ記録を直に読む (全体の確認では Viewer の窓が他の窓の後ろで更新されず、前の確認の表が残ることがあった)
        var viewer = _app.RenderGraphViewer;
        viewer.Show = true;
        viewer.Live = true;
        RenderGraphSnapshot? s = null;
        for (int i = 0; i < 120; i++)
        {
            RenderGraphCapture.Capture = true;
            yield return 0;
            if (i >= 3 && RenderGraphCapture.Read() is { } frame && frame.Passes.Any(p => p.Name == "Post Process (Uber)")) { s = frame; break; }
        }
        var names = s?.Passes.Select(x => x.Name).ToHashSet() ?? new HashSet<string>();
        check(names.Contains("Post Process (Before Tonemap)") && names.Contains("Gaussian Blur") && names.Contains("Blur Horizontal") && names.Contains("Radial Blur") &&
              names.Contains("Directional Blur") && names.Contains("Post Process (After AA)") && names.Contains("Mosaic") && names.Contains("Tonemap") &&
              names.Contains("Post Process (Uber)") && names.Contains("Bloom Upsample") && names.Contains("Lens Flare Ghosts") && names.Contains("God Ray Blur") &&
              names.Contains("DoF Gather") && names.Contains("Motion Blur") && names.Contains("Edge Outline") && names.Contains("Outline Mask") && names.Contains("Outline Dilate") &&
              names.Contains("Post Process (After Opaque)") && names.Contains("SSR Trace") && names.Contains("SSR Composite"),
              $"[postfx] Render Graph shows the effect passes ({string.Join(", ", names.Where(n => n.Contains("Post") || n.Contains("Blur") || n == "Mosaic"))})");
        check(s != null && s.Resources.Any(r => r.Name.StartsWith("PostFX RGBA16F") && r.IsUsed) && s.Resources.Any(r => r.Name.StartsWith("PostFX RGBA8") && r.IsUsed),
              "[postfx] Render Graph shows the temporary targets (HDR / LDR)");
        viewer.Show = false;
        RenderGraphCapture.Capture = false;
        yield return 0;

        // Frame Debugger : 全画面のイベントにエフェクトのシェーダーの名前
        var fd = _app.FrameDebuggerWindow;
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        fd.Show = true;
        fd.SetEnabled(true);
        for (int i = 0; i < 40 && fd.WaitingForList; i++) yield return 0;
        var shaderNames = fd.List?.Events.Where(e => e.Type == FrameDebugEventType.Fullscreen).Select(e => FrameDebugger.FullscreenShaderName(e.Arg0)).ToHashSet() ?? new HashSet<string>();
        check(shaderNames.Contains("postEffects.shader : PSGaussianBlur") && shaderNames.Contains("postEffects.shader : PSMosaic") && shaderNames.Contains("postProcess.shader : PSTonemapUber") &&
              shaderNames.Contains("postEffects.shader : PSBloomUpsample") && shaderNames.Contains("postEffects.shader : PSLensFlare") && shaderNames.Contains("postEffects.shader : PSGodRayComposite") &&
              shaderNames.Contains("postEffects.shader : PSDofGather") && shaderNames.Contains("postEffects.shader : PSMotionBlur") && shaderNames.Contains("postEffects.shader : PSEdgeOutline") &&
              shaderNames.Contains("postEffects.shader : PSOutlineComposite") && shaderNames.Contains("postEffects.shader : PSSsrTrace") &&
              (fd.List?.Events.Any(e => e.Type == FrameDebugEventType.SceneDraw && e.Arg0 == (uint)ScenePass.Mask) ?? false),
              $"[postfx] Frame Debugger lists the effect shaders ({string.Join(", ", shaderNames)})");
        if (fd.List is { } list)
        {
            var mosaic = Array.FindIndex(list.Events, e => e.Type == FrameDebugEventType.Fullscreen && FrameDebugger.FullscreenShaderName(e.Arg0) == "postEffects.shader : PSMosaic");
            if (mosaic >= 0)
            {
                foreach (var step in waitFrameDebugger(fd, mosaic)) yield return step;
                check(fd.Current is { Result.Captured: true }, $"[postfx] stopping at Mosaic shows its target ({fd.Current?.Result})");
            }
        }
        fd.SetEnabled(false);
        fd.Show = false;
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        cam = postFxCameraAfterStop(cam);

        // v2.7 : エディターのカメラでは既定で Motion Blur を掛けない / Outline を外すと Object Outline も止まる
        graphics.MotionBlurInSceneView = false;
        for (int i = 0; i < 3; i++) yield return 0;
        check(!mainStack().ActiveEffects.Contains("Motion Blur") && mainStack().ActiveEffects.Contains("Depth Of Field"), "[postfx] Motion Blur is off for the editor camera by default");
        var outlinedNow = World.Entities.FirstOrDefault(e => World.Has<Outline>(e));
        if (!outlinedNow.IsNull) World.Remove<Outline>(outlinedNow);
        for (int i = 0; i < 3; i++) yield return 0;
        check(!mainStack().ActiveEffects.Contains("Object Outline"), "[postfx] removing Outline stops Object Outline");

        // v2.6 : 平行光源が無いと God Ray は描かない
        var suns = World.Entities.Where(e => World.Has<DirectionalLight>(e) && World.IsActive(e)).ToList();
        foreach (var e in suns) World.SetActive(e, false);
        for (int i = 0; i < 3; i++) yield return 0;
        check(!graphics.HasMainLight && !mainStack().ActiveEffects.Contains("God Ray") && mainStack().ActiveEffects.Contains("Bloom"), "[postfx] God Ray is skipped without a directional light");
        foreach (var e in suns) World.SetActive(e, true);
        if (testLight is { } tl && World.IsAlive(tl)) World.DestroyEntity(tl);
        // Lens Flare だけ (Bloom なし) でも描ける
        var flareOnly = assets.LoadPostProcessProfile(volPath);
        flareOnly.Find("Bloom")!.Enabled = false;
        flareOnly.MarkChanged();
        for (int i = 0; i < 3; i++) yield return 0;
        check(mainStack().ActiveEffects.Contains("Lens Flare") && !mainStack().ActiveEffects.Contains("Bloom"), "[postfx] Lens Flare works without Bloom (own bright pass)");
        flareOnly.Find("Bloom")!.Enabled = true;
        flareOnly.MarkChanged();

        // ---------- 5. シェーダーだけのエフェクト ----------
        _app.Project.SelectFolder(PostFxFolder);
        var shaderPath = _app.Project.CreatePostEffectShader("Wave");
        yield return 0;
        check(shaderPath != null && _app.Database.Find(shaderPath!)?.Kind == AssetKind.PostEffectShader, "[postfx] Create > Post Effect Shader");
        var shaderDef = PostEffectRegistry.FindShader(shaderPath!);
        check(shaderDef != null && shaderDef.Name == "Project/Wave Tint" && shaderDef.Fields.Count == 3 && shaderDef.Shader!.Error == null && shaderDef.Shader.IsCompiled,
              $"[postfx] the shader effect is parsed and compiled ({shaderDef?.Name}, {shaderDef?.Fields.Count} params, {shaderDef?.Shader?.Error})");
        var withShader = assets.LoadPostProcessProfile(camPath);
        withShader.Add("Shader", shaderPath).SetOverride("Strength", 1.0f);
        withShader.MarkChanged();
        for (int i = 0; i < 3; i++) yield return 0;
        check(mainStack().ActiveEffects.Contains("Project/Wave Tint"), $"[postfx] the shader effect runs ({string.Join(", ", mainStack().ActiveEffects)})");
        var firstVersion = shaderDef!.Shader!.Version;
        var file = _app.Database.FullPath(shaderPath!);
        var good = File.ReadAllText(file);
        File.WriteAllText(file, good.Replace("return color;", "return colr;"));
        assets.ReloadPostEffectShader(shaderPath!);
        yield return 0;
        check(shaderDef.Shader.Error != null && shaderDef.Shader.Error.Contains("Wave.posteffect.hlsl") && shaderDef.Shader.Version == firstVersion && shaderDef.Shader.IsCompiled && mainStack().ActiveEffects.Contains("Project/Wave Tint"),
              $"[postfx] a broken shader keeps the previous one (error : {shaderDef.Shader.Error?.Split('\n')[0]})");
        File.WriteAllText(file, good.Replace("// @param float Wave 0 range(0, 1)", "// @param float Wave 0 range(0, 1)\r\n// @param float Extra 1"));
        assets.ReloadPostEffectShader(shaderPath!);
        for (int i = 0; i < 3; i++) yield return 0;
        var newDef = PostEffectRegistry.FindShader(shaderPath!);
        check(shaderDef.Retired && newDef != null && newDef != shaderDef && newDef.Fields.Count == 4 && newDef.Shader!.Error == null && mainStack().ActiveEffects.Contains("Project/Wave Tint"),
              "[postfx] a new @param recreates the effect (fixed shader compiles again)");

        // ---------- 6. Inspector : 変える → 書く → 元に戻す ----------
        assets.SavePostProcessProfile(withShader);   // 上でコードから足したシェーダーのエフェクトもファイルへ (比べる「前」をファイルと同じにする)
        _app.Project.Select(_app.Database.Find(camPath));
        for (int i = 0; i < 3; i++) yield return 0;
        var before = File.ReadAllText(_app.Database.FullPath(camPath));
        var edited = _app.Inspector.EditPostProcessForTest(pp => pp.Find("Vignette")!.SetOverride("Intensity", 0.33f));
        for (int i = 0; i < 3; i++) yield return 0;
        var after = File.ReadAllText(_app.Database.FullPath(camPath));
        check(edited && after != before && after.Contains("0.33"), "[postfx] Inspector edits are saved to the file");
        _app.Undo();
        for (int i = 0; i < 3; i++) yield return 0;
        var undone = assets.LoadPostProcessProfile(camPath);
        check(File.ReadAllText(_app.Database.FullPath(camPath)) == before && PostEffectRegistry.Find("Vignette")!.GetValue(undone.Find("Vignette")!, "Intensity") is float vi && Math.Abs(vi - 0.2f) < 1e-5f,
              "[postfx] Undo restores the profile (file and the loaded instance)");

        // ---------- 後片付け ----------
        World.DestroyEntity(volume);
        if (createdCamera) World.DestroyEntity(cam);
        else if (World.IsAlive(cam)) World.Get<Camera>(cam) = original;
        _app.Project.Select(null);
        yield return 0;
        try { Directory.Delete(_app.Database.FullPath(PostFxFolder), true); File.Delete(_app.Database.FullPath(PostFxFolder) + ".meta"); } catch (IOException) { }
        _app.Database.Refresh();
        yield return 0;
    }

    // ---------------------------------------------------------------------
    // v2.7 : 見本 (Assets > Create Post Effect Samples) : --editor-test-section postfx-samples
    // ---------------------------------------------------------------------
    private IEnumerable<int> postEffectSamples()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var graphics = _app.Engine.Graphics;
        var written = PostEffectSamples.Write(database, assets);
        yield return 0;
        check(written.Count >= 15 && database.Find(PostEffectSamples.ScenePath)?.Kind == AssetKind.Scene && database.Find(PostEffectSamples.CameraProfile)?.Kind == AssetKind.PostProcessProfile &&
              database.Find(PostEffectSamples.WaveShader)?.Kind == AssetKind.PostEffectShader, $"[postfx-samples] samples written ({written.Count} files)");
        _app.OpenScene(database.FullPath(PostEffectSamples.ScenePath));
        _app.SetEditorCamera(new Vector3(0, 2.0f, -12), 0.0f, 4.0f);
        for (int i = 0; i < 10; i++) yield return 0;
        var active = mainStack().ActiveEffects.ToList();
        check(new[] { "Bloom", "Lens Flare", "God Ray", "Vignette", "Object Outline" }.All(active.Contains) && mainStack().ProfileCount == 1,
              $"[postfx-samples] the scene camera profile and the outlines work ({string.Join(", ", active)})");
        check(_app.PostFxStatus.EndsWith("effects"), $"[postfx-samples] Post FX status ({_app.PostFxStatus})");
        // 歩いて入る Volume
        _app.SetEditorCamera(new Vector3(-9, 2, -8), 0.0f, 4.0f);
        for (int i = 0; i < 4; i++) yield return 0;
        check(mainStack().ActiveEffects.Contains("Gaussian Blur") && mainStack().ProfileCount == 2, "[postfx-samples] walking into the Blur Zone volume blurs");
        _app.SetEditorCamera(new Vector3(9, 2, -8), 0.0f, 4.0f);
        for (int i = 0; i < 4; i++) yield return 0;
        check(mainStack().ActiveEffects.Contains("Samples/Underwater Wave") && mainStack().ActiveEffects.Contains("Chromatic Aberration"), "[postfx-samples] the Underwater volume uses the shader effect");
        // 無効な Global の Volume を有効にする
        _app.SetEditorCamera(new Vector3(0, 2.0f, -12), 0.0f, 4.0f);
        string[] globals = ["Cinematic", "Toon", "Retro", "Speed"];
        string[] expect  = ["Depth Of Field", "Edge Outline", "Mosaic", "Radial Blur"];
        for (int g = 0; g < globals.Length; g++)
        {
            var e = World.Entities.FirstOrDefault(x => World.Has<EntityInfo>(x) && World.Get<EntityInfo>(x).Name.StartsWith($"Volume: {globals[g]}"));
            if (e.IsNull) { check(false, $"[postfx-samples] {globals[g]} volume exists"); continue; }
            World.SetActive(e, true);
            for (int i = 0; i < 3; i++) yield return 0;
            check(mainStack().ActiveEffects.Contains(expect[g]), $"[postfx-samples] enabling the {globals[g]} volume adds {expect[g]}");
            World.SetActive(e, false);
        }
        // v2.8 : SSR の Volume / C# のエフェクト (書いたスクリプトのビルドと読み直しを待つ)
        var reflections = World.Entities.FirstOrDefault(x => World.Has<EntityInfo>(x) && World.Get<EntityInfo>(x).Name.StartsWith("Volume: Reflections"));
        if (!reflections.IsNull)
        {
            World.SetActive(reflections, true);
            for (int i = 0; i < 3; i++) yield return 0;
            check(mainStack().ActiveEffects.Contains("Screen Space Reflection"), "[postfx-samples] enabling the Reflections volume adds SSR");
            World.SetActive(reflections, false);
        }
        else check(false, "[postfx-samples] Reflections volume exists");
        check(File.Exists(Path.Combine(database.ProjectRoot, PostEffectSamples.NightVisionScript)) &&
              File.ReadAllText(Path.Combine(database.ProjectRoot, PostEffectSamples.NightVisionScript)) == PostEffectSamples.NightVisionScriptText,
              "[postfx-samples] the C# effect script is in Scripts");
        var waitStart = DateTime.Now;
        while (PostEffectRegistry.Find("Samples/Night Vision") == null && (DateTime.Now - waitStart).TotalSeconds < 40)
        {
            if ((int)(DateTime.Now - waitStart).TotalSeconds % 2 == 0) PostEffectRegistry.Rescan();
            yield return 0;
        }
        var night = PostEffectRegistry.Find("Samples/Night Vision");
        check(night is { BuiltIn: false } && night.Fields.Count == 5, $"[postfx-samples] the C# effect is found after the script build ({(DateTime.Now - waitStart).TotalSeconds:F1} s)");
        // 読み直しでシーンが作り直されることがあるので、名前で探し直す
        for (int i = 0; i < 5; i++) yield return 0;
        var nv = World.Entities.FirstOrDefault(x => World.Has<EntityInfo>(x) && World.Get<EntityInfo>(x).Name.StartsWith("Volume: Night Vision"));
        if (!nv.IsNull)
        {
            World.SetActive(nv, true);
            for (int i = 0; i < 4; i++) yield return 0;
            check(mainStack().ActiveEffects.Contains("Samples/Night Vision"), $"[postfx-samples] enabling the Night Vision volume runs the C# effect ({string.Join(", ", mainStack().ActiveEffects)})");
            World.SetActive(nv, false);
        }
        else check(false, "[postfx-samples] Night Vision volume exists");
        yield return 0;
    }

    // 撮影用 : postfx-samples-view:<Default / Blur / Underwater / Cinematic / Toon / Retro / Speed>
    private IEnumerable<int> postEffectSamplesView(string which)
    {
        PostEffectSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(PostEffectSamples.ScenePath));
        var position = which switch { "Blur" => new Vector3(-9, 2, -8), "Underwater" => new Vector3(9, 2, -8), "Reflections" => new Vector3(0, 3.0f, -13), _ => new Vector3(0, 2.0f, -12) };
        var pitch = which == "Reflections" ? 14.0f : 4.0f;   // 正 = 下を向く (床の反射を見る)
        for (int i = 0; i < 5; i++) yield return 0;
        ObjectOutlineSettings.DebugShowMask = which == "Mask";
        if (which is "Cinematic" or "Toon" or "Retro" or "Speed" or "Reflections" or "Night")
        {
            var e = World.Entities.FirstOrDefault(x => World.Has<EntityInfo>(x) && World.Get<EntityInfo>(x).Name.StartsWith($"Volume: {which}"));
            if (!e.IsNull) World.SetActive(e, true);
            _app.Engine.Graphics.MotionBlurInSceneView = true;
        }
        var until = DateTime.Now.AddSeconds(25);
        var t = 0.0f;
        while (DateTime.Now < until)
        {
            // Cinematic / Speed : カメラを少し回して動きのボケを出す
            t += 0.016f;
            var yaw = which is "Cinematic" or "Speed" ? MathF.Sin(t * 3.0f) * 6.0f : 0.0f;
            _app.SetEditorCamera(position, yaw, pitch);
            yield return 0;
        }
    }

    // 再生を止めるとシーンが読み直される : 同じ名前のカメラを探し直す
    private Entity postFxCameraAfterStop(Entity old)
    {
        if (World.IsAlive(old) && World.Has<Camera>(old)) return old;
        return postFxCamera().Entity;
    }

    // ---------------------------------------------------------------------
    // 撮影用 : postfx-view:<名前>
    // ---------------------------------------------------------------------
    private IEnumerable<int> postEffectsView(string which)
    {
        var (cam, _, _) = postFxCamera();
        var profile = new PostProcessProfile();
        void add(string name, params (string Field, object Value)[] values)
        {
            var e = profile.Add(name);
            foreach (var (f, value) in values) e.SetOverride(f, value);
        }
        var w = which.ToLowerInvariant();
        // v2.6 : 撮影はいつも同じカメラ (+Z を向き、少し上を見る。空が上に入る)
        if (w is "none2" or "bloom" or "flare" or "godray" or "light") _app.SetEditorCamera(new Vector3(0, 2.0f, -16.0f), 0.0f, 6.0f);
        if (w is "vignette" or "all") add("Vignette", ("Intensity", 0.5f), ("Smoothness", 0.4f));
        if (w is "chromatic" or "all") add("Chromatic Aberration", ("Intensity", 1.0f));
        if (w is "gaussian") add("Gaussian Blur", ("Radius", 12.0f));
        if (w is "radial" or "all") add("Radial Blur", ("Strength", 0.15f), ("InnerRadius", 0.15f));
        if (w is "directional") add("Directional Blur", ("Length", 0.03f), ("Angle", 30.0f));
        if (w is "mosaic") add("Mosaic", ("CellSize", 12.0f));
        if (w is "bloom" or "light") add("Bloom", ("Intensity", 1.5f), ("Threshold", 0.6f));
        if (w is "flare" or "light") add("Lens Flare", ("Intensity", 1.0f), ("Threshold", 0.8f));
        if (w is "godray" or "light")
        {
            add("God Ray", ("Intensity", 1.5f), ("Threshold", 0.3f));
            // 撮影用 : 太陽 (メインの平行光源) をカメラの正面の少し上 (+Z、10 度) へ向ける (シーンは保存しない)
            var toSun = Vector3.Normalize(new Vector3(0.15f, MathF.Tan(10.0f * MathF.PI / 180.0f), 1.0f));
            var travel = -toSun;   // 光の進む向き
            var axis = Vector3.Cross(Vector3.UnitZ, travel);
            var rotation = axis.LengthSquared() < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.UnitZ, travel), -1, 1)));
            foreach (var e in World.Entities.Where(e => World.Has<DirectionalLight>(e) && World.Has<Transform>(e)).ToList()) World.Get<Transform>(e).Rotation = rotation;
        }
        if (w is "shader")
        {
            Directory.CreateDirectory(_app.Database.FullPath(PostFxFolder));
            _app.Database.Refresh();
            _app.Project.SelectFolder(PostFxFolder);
            var path = _app.Project.CreatePostEffectShader("ViewWave");
            profile.Add("Shader", path).SetOverride("Wave", 1.0f);
        }
        var profilePath = writeProfile("View", profile);
        World.Get<Camera>(cam).PostProcessProfile = w == "noprofile" ? "" : profilePath;   // v2.6 : noprofile = Post FX の横の理由を撮る
        _app.Project.Select(_app.Database.Find(profilePath));   // Inspector にプロファイルを出す
        Console.WriteLine($"[Test] postfx-view {which} : {string.Join(", ", profile.Effects.Select(e => e.Key))}");
        var until = DateTime.Now.AddSeconds(25);
        while (DateTime.Now < until) yield return 0;
        try { Directory.Delete(_app.Database.FullPath(PostFxFolder), true); File.Delete(_app.Database.FullPath(PostFxFolder) + ".meta"); } catch (IOException) { }
    }

    // ---------------------------------------------------------------------
    // postfx-bench : エフェクトごとの GPU の時間
    // ---------------------------------------------------------------------
    private IEnumerable<int> postEffectsBench()
    {
        var (cam, _, _) = postFxCamera();
        double? baseline = null;
        (string Name, (string Effect, string Field, object Value)[] Values)[] cases =
        [
            ("None", []),
            ("Vignette + Chromatic (Uber)", [("Vignette", "Intensity", 0.5f), ("Chromatic Aberration", "Intensity", 0.5f)]),
            ("Gaussian r8 half", [("Gaussian Blur", "Radius", 8.0f)]),
            ("Gaussian r32 quarter", [("Gaussian Blur", "Radius", 32.0f), ("Gaussian Blur", "Downsample", BlurDownsample.Quarter)]),
            ("Radial 16", [("Radial Blur", "Strength", 0.1f)]),
            ("Directional 16", [("Directional Blur", "Length", 0.02f)]),
            ("Mosaic", [("Mosaic", "CellSize", 8.0f)]),
            ("Bloom 6 levels", [("Bloom", "Intensity", 1.0f)]),
            ("Bloom + Lens Flare", [("Bloom", "Intensity", 1.0f), ("Lens Flare", "Intensity", 1.0f)]),
            ("Lens Flare only", [("Lens Flare", "Intensity", 1.0f)]),
            ("God Ray 48 half", [("God Ray", "Intensity", 1.0f), ("God Ray", "SkyOnly", false)]),
            ("DoF Gaussian 32", [("Depth Of Field", "MaxRadius", 8.0f)]),
            ("DoF Bokeh auto focus", [("Depth Of Field", "MaxRadius", 8.0f), ("Depth Of Field", "Mode", DepthOfFieldMode.Bokeh), ("Depth Of Field", "AutoFocus", true)]),
            ("Motion Blur 12", [("Motion Blur", "Intensity", 1.0f)]),
            ("Edge Outline", [("Edge Outline", "Intensity", 1.0f)]),
            ("Object Outline (1 object)", []),
            ("SSR half 48 (Forward)", [("Screen Space Reflection", "Intensity", 1.0f)]),
            ("Deferred : no effects", []),
            ("SSR half 48 (Deferred)", [("Screen Space Reflection", "Intensity", 1.0f)]),
        ];
        foreach (var (name, values) in cases)
        {
            var profile = new PostProcessProfile();
            foreach (var (effect, field, value) in values) (profile.Find(effect) ?? profile.Add(effect)).SetOverride(field, value);
            var path = writeProfile("Bench " + name.Replace(' ', '_').Replace('(', '_').Replace(')', '_').Replace('+', '_'), profile);
            World.Get<Camera>(cam).PostProcessProfile = path;
            _app.Engine.Graphics.MotionBlurInSceneView = name.StartsWith("Motion");
            World.Get<Camera>(cam).RenderPath = name.Contains("Deferred") ? RenderPath.Deferred : RenderPath.Forward;   // v2.8 : SSR は Deferred でも計る
            // Object Outline : Outline を 1 つ付けた時だけ (プロファイルは要らない)
            var outlinedBench = Entity.Null;
            if (name.StartsWith("Object Outline"))
            {
                outlinedBench = World.Entities.FirstOrDefault(e => World.Has<MeshRenderer>(e) && World.IsActive(e) && !World.Has<Outline>(e));
                if (!outlinedBench.IsNull) World.Add(outlinedBench, new Outline());
            }
            for (int i = 0; i < 60; i++) yield return 0;
            var scene = new List<double>();
            for (int i = 0; i < 240; i++)
            {
                yield return 0;
                Profiler.GetFrame(out var f);
                scene.Add(f.GpuSceneMs);   // シーン全体の GPU の時間 (エフェクトなしとの差がエフェクトの重さ)
            }
            scene.Sort();
            var median = scene[scene.Count / 2];
            baseline ??= median;
            Console.WriteLine($"[Bench] postfx {name,-30} scene GPU median {median:F3} ms (+{median - baseline.Value:F3} ms)");
            if (!outlinedBench.IsNull && World.IsAlive(outlinedBench)) World.Remove<Outline>(outlinedBench);
            _app.Engine.Graphics.MotionBlurInSceneView = false;
        }
        try { Directory.Delete(_app.Database.FullPath(PostFxFolder), true); File.Delete(_app.Database.FullPath(PostFxFolder) + ".meta"); } catch (IOException) { }
    }
}
