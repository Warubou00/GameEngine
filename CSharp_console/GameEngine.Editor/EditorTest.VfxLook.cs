using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;

namespace GameEngine.Editor;

// ==========================================================================
// v5.4 VX4 の確認 (--editor-test-section vfx-look / vfx-look-view) : 光 / 歪み / 明るさ / ShaderGraph の粒
//   1. アセット : Lighting / NormalMap / LightWrap / Intensity / DistortionStrength / Shader / Blend Distortion が読めて書ける。前の形は Unlit / 1 / 空
//   2. 光 : Lit の粒がある時だけ LitActive。Unlit だけなら今までと同じ (パスも増えない)
//   3. 歪み : Distortion の粒がある時だけパス "VFX Distortion" が増える (無くなると消える)
//   4. ShaderGraph : Particle ノード / Render.Shader のスロット (同じシェーダーは 1 つ、無いシェーダーは使わない + VFX Editor で赤)
//   5. 見本 : LitSmoke / Shockwave / MagicOrbs / ParticleGlow と vfx_lit_distortion のシーン (書き直しても同じバイト列。再生すると 3 つとも出る)
//   6. VFX Editor : 光る煙のプレビュー (窓の決まった光で描く) / Renderer の欄
//   画は数で確かめられないので、vfx-look-view で撮って見る
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> vfxLook()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var settings = _app.Engine.Graphics.Vfx;
        var exceptions = _app.GameCodeExceptionCount;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        var settle = Stopwatch.StartNew();
        while ((settings.AliveCount > 0 || settings.EmitterCount > 0 || !settings.StatsValid) && settle.Elapsed.TotalSeconds < 10) yield return 0;
        Console.WriteLine($"[vfx-look] start : alive {settings.AliveCount}, emitters {settings.EmitterCount} after {settle.Elapsed.TotalSeconds:F1} s");

        // ---------- 1. アセット ----------
        var parsed = VisualEffectAsset.FromJson("""
        { "Emitters": [
            { "Name": "L", "Render": { "Lighting": "Lit", "NormalMap": "Assets/n.png", "LightWrap": 2.0, "Intensity": 3.5 } },
            { "Name": "D", "Render": { "Blend": "Distortion", "DistortionStrength": 40 } },
            { "Name": "S", "Render": { "Shader": "Assets/g.shadergraph.json" } },
            { "Name": "Old", "Render": { "Blend": "Alpha" } } ] }
        """);
        var l = parsed.Emitters[0].Render;
        var d = parsed.Emitters[1].Render;
        var old = parsed.Emitters[3].Render;
        check(l is { Lighting: VfxLighting.Lit, NormalMap: "Assets/n.png", LightWrap: 1.0f, Intensity: 3.5f } && d is { Blend: VfxBlend.Distortion, DistortionStrength: 16.0f } &&
              parsed.Emitters[2].Render.Shader == "Assets/g.shadergraph.json" &&
              old is { Lighting: VfxLighting.Unlit, Intensity: 1.0f, NormalMap: "", Shader: "" },
              $"[vfx-look] Lighting / NormalMap / Intensity / Distortion / Shader read (wrap clamped to {l.LightWrap}, strength to {d.DistortionStrength}); an old emitter stays Unlit");
        check(VisualEffectAsset.FromJson(parsed.ToJson()).ToJson() == parsed.ToJson(), "[vfx-look] the new fields are written and read again the same");

        Time.CaptureDeltaTime = 1.0f / 60.0f;
        _app.SetEditorCamera(new Vector3(0, 1.0f, -6.0f), 0, 0);

        // 数フレーム回して、パスの名前と印を読む
        List<string> passes = new();
        IEnumerable<int> run(int frames)
        {
            passes = new List<string>();
            for (int i = 0; i < frames; i++)
            {
                RenderGraphCapture.Capture = true;
                yield return 0;
                if (i >= frames - 3 && RenderGraphCapture.Read() is { } f) passes = f.Passes.Select(p => p.Name).ToList();
            }
            RenderGraphCapture.Capture = false;
        }
        Entity spawn(string name, VisualEffectAsset asset, Vector3 at)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(at));
            World.Add(e, new VisualEffect(asset) { Seed = 21 });
            return e;
        }
        VisualEffectAsset make(Action<VfxRender> render)
        {
            var asset = VisualEffectAsset.CreateDefault();
            render(asset.Emitters[0].Render);
            asset.Changed();
            return asset;
        }

        // ---------- 2. 光 ----------
        var unlit = spawn("_VfxUnlit", make(r => { }), new Vector3(-1, 1, 0));
        foreach (var s in run(30)) yield return s;
        var unlitPasses = passes.ToList();
        var unlitFlags = (settings.LitActive, settings.DistortionActive, settings.ShaderSlots);
        var lit = spawn("_VfxLit", make(r => { r.Lighting = VfxLighting.Lit; r.Blend = VfxBlend.Alpha; }), new Vector3(1, 1, 0));
        foreach (var s in run(30)) yield return s;
        var litAlive = World.Get<VisualEffect>(lit).AliveCount;
        check(unlitFlags == (false, false, 0) && settings.LitActive && !settings.DistortionActive && litAlive > 0 && !unlitPasses.Contains("VFX Distortion") && passes.SequenceEqual(unlitPasses),
              $"[vfx-look] a Lit emitter turns on the lit draw ({litAlive} alive) and adds no pass; Unlit only stays as before ({unlitFlags})");
        World.DestroyEntity(lit);

        // ---------- 3. 歪み ----------
        var distort = spawn("_VfxDistort", make(r => { r.Blend = VfxBlend.Distortion; r.Shape = VfxSpriteShape.Ring; r.DistortionStrength = 1.0f; }), new Vector3(0, 1, 0));
        foreach (var s in run(30)) yield return s;
        var withDistortion = passes.ToList();
        var distortActive = settings.DistortionActive;
        var distortAlive = World.Get<VisualEffect>(distort).AliveCount;
        World.DestroyEntity(distort);
        var gone = Stopwatch.StartNew();
        while (settings.DistortionActive && gone.Elapsed.TotalSeconds < 6.0) yield return 0;
        foreach (var s in run(10)) yield return s;
        check(distortActive && distortAlive > 0 && withDistortion.Contains("VFX Distortion") && !settings.DistortionActive && !passes.Contains("VFX Distortion"),
              $"[vfx-look] a Distortion emitter adds the pass \"VFX Distortion\" ({distortAlive} alive) and it goes away with the particles ({gone.Elapsed.TotalSeconds:F1} s)");
        World.DestroyEntity(unlit);

        // ---------- 4. ShaderGraph の粒 ----------
        var particleNode = ShaderGraph.Library.TryGetValue("Particle", out var def) ? def : null;
        check(particleNode != null && particleNode.Category == "Input" && particleNode.Outputs.Select(o => o.Name).SequenceEqual(new[] { "Color", "RGB", "Alpha", "Age", "Random", "Size", "Velocity", "Corner" }),
              "[vfx-look] ShaderGraph has the Particle input node (Color / Age / Random / Size / Velocity / Corner)");
        VfxSamples.Write(database, assets);   // ParticleGlow.shadergraph.json を書く (5 で同じバイト列か見る)
        var glow = assets.LoadShader(VfxSamples.GlowGraphPath);
        check(glow.IsValid && glow.GeneratedSource.Contains("IN.ParticleRandom") && glow.GeneratedSource.Contains("IN.ParticleCorner"),
              $"[vfx-look] the ParticleGlow graph compiles and reads the particle values ({glow.Error ?? "ok"})");
        var custom1 = spawn("_VfxCustom1", make(r => r.Shader = VfxSamples.GlowGraphPath), new Vector3(-1, 1, 0));
        var custom2 = spawn("_VfxCustom2", make(r => r.Shader = VfxSamples.GlowGraphPath), new Vector3(1, 1, 0));
        var missing = spawn("_VfxCustomMissing", make(r => r.Shader = "Assets/NoSuchShader.shadergraph.json"), new Vector3(0, 2, 0));
        foreach (var s in run(30)) yield return s;
        var slots = settings.ShaderSlots;
        var customAlive = World.Get<VisualEffect>(custom1).AliveCount;
        var missingAlive = World.Get<VisualEffect>(missing).AliveCount;
        World.DestroyEntity(custom1);
        World.DestroyEntity(custom2);
        World.DestroyEntity(missing);
        gone.Restart();
        while (settings.ShaderSlots > 0 && gone.Elapsed.TotalSeconds < 6.0) yield return 0;
        check(slots == 1 && customAlive > 0 && missingAlive > 0 && settings.ShaderSlots == 0,
              $"[vfx-look] two emitters with the same shader use one slot ({slots}); a missing shader draws as standard ({missingAlive} alive); the slot is freed ({settings.ShaderSlots})");

        // ---------- 5. 見本 ----------
        var written = VfxSamples.Write(database, assets);
        string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database.FullPath(path))));
        var newFiles = new[] { VfxSamples.SmokePath, VfxSamples.SmokeNormalPath, VfxSamples.LitSmokePath, VfxSamples.ShockwavePath, VfxSamples.GlowGraphPath, VfxSamples.OrbsPath };   // シーンは物の id が毎回変わるので比べない
        var hashes = newFiles.ToDictionary(p => p, hash);
        VfxSamples.Write(database, assets);
        var changed = hashes.Where(kv => hash(kv.Key) != kv.Value).Select(kv => Path.GetFileName(kv.Key)).ToList();
        var same = changed.Count == 0;
        var shock = assets.LoadVisualEffect(VfxSamples.ShockwavePath);
        check(same && newFiles.All(written.Contains) && written.Contains(VfxSamples.LitScenePath) && database.Find(VfxSamples.LitScenePath)?.Kind == AssetKind.Scene &&
              shock.Emitters.Any(e => e.Render.Blend == VfxBlend.Distortion) && assets.LoadVisualEffect(VfxSamples.LitSmokePath).Emitters[0].Render.Lighting == VfxLighting.Lit,
              $"[vfx-look] samples : LitSmoke / Shockwave / MagicOrbs / ParticleGlow, the textures and the scene; the same bytes when written again ({(same ? "yes" : string.Join(", ", changed))})");
        _app.OpenScene(database.FullPath(VfxSamples.LitScenePath));
        yield return 0;
        _app.TogglePlay();
        var clock = Stopwatch.StartNew();
        int aliveOf(string name) { var e = find(name); return World.IsAlive(e) && World.Has<VisualEffect>(e) ? World.Get<VisualEffect>(e).AliveCount : -1; }
        int smokeAlive = -1, waveAlive = -1, orbsAlive = -1;
        bool litSeen = false, distortSeen = false, shaderSeen = false, passSeen = false;
        while (clock.Elapsed.TotalSeconds < 3.5)
        {
            RenderGraphCapture.Capture = true;
            yield return 0;
            if (clock.Elapsed.TotalSeconds < 1.0) continue;
            smokeAlive = Math.Max(smokeAlive, aliveOf("Lit Smoke"));
            waveAlive = Math.Max(waveAlive, aliveOf("Shockwave"));
            orbsAlive = Math.Max(orbsAlive, aliveOf("Magic Orbs"));
            litSeen |= settings.LitActive;
            distortSeen |= settings.DistortionActive;
            shaderSeen |= settings.ShaderSlots == 1;
            if (RenderGraphCapture.Read() is { } f) passSeen |= f.Passes.Any(p => p.Name == "VFX Distortion");
        }
        RenderGraphCapture.Capture = false;
        check(smokeAlive > 10 && waveAlive > 0 && orbsAlive > 10 && litSeen && distortSeen && shaderSeen && passSeen && _app.GameCodeExceptionCount == exceptions,
              $"[vfx-look] the lit / distortion scene plays (smoke {smokeAlive}, shockwave {waveAlive}, orbs {orbsAlive}, lit {litSeen}, distortion {distortSeen} / pass {passSeen}, shader {shaderSeen})");
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;

        // ---------- 6. VFX Editor ----------
        if (_app.OpenVfxEditor(VfxSamples.LitSmokePath))
        {
            var preview = Stopwatch.StartNew();
            var previewAlive = 0;
            while (preview.Elapsed.TotalSeconds < 2.0) { yield return 0; previewAlive = Math.Max(previewAlive, settings.AliveCount); }
            var editor = _app.VfxEditor;
            var e0 = editor.Asset!.Emitters[0];
            var ok = editor.ProblemOf(e0, VfxModule.Sprite) == null;
            e0.Render.NormalMap = "Assets/NoSuchNormal.png";
            var normalProblem = editor.ProblemOf(e0, VfxModule.Sprite);
            e0.Render.NormalMap = VfxSamples.SmokeNormalPath;
            e0.Render.Shader = "Assets/NoSuchShader.shadergraph.json";
            var shaderProblem = editor.ProblemOf(e0, VfxModule.Sprite);
            e0.Render.Shader = "";
            check(ok && previewAlive > 0 && normalProblem?.Contains("NoSuchNormal") == true && shaderProblem?.Contains("NoSuchShader") == true && _app.GameCodeExceptionCount == exceptions,
                  $"[vfx-look] the VFX Editor previews the lit smoke ({previewAlive} alive) and shows a missing normal map / shader in red");
            _app.CloseToolWindowsForTest();
            if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        }
        else check(false, "[vfx-look] the VFX Editor opens LitSmoke.vfx.json");
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
    }

    // 撮影用 (--editor-test-section vfx-look-view) : 光る煙 / 衝撃波 / 光の玉 のシーンを再生したまま 40 秒
    private IEnumerable<int> vfxLookView()
    {
        VfxSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(VfxSamples.LitScenePath));
        yield return 0;
        _app.SetEditorCamera(new Vector3(0, 2.2f, -5.5f), 0, 12);
        _app.TogglePlay();
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalSeconds < 40) yield return 0;
        _app.TogglePlay();
    }
}
