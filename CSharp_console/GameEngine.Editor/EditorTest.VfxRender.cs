using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;

namespace GameEngine.Editor;

// ==========================================================================
// v5.3 VX3 の確認 (--editor-test-section vfx-render / vfx-render-view) : Ribbon / Trail / Beam / Mesh の粒
//   1. アセット : Render.Type / Ribbon / Mesh / Beam の欄が読めて書ける。前の形 (欄が無い) は Sprite のまま
//   2. Ribbon : 軌跡 (PerDistance) は動いた時だけ出る / リング (2 の累乗) を取って、消えたら返す / 四角の一覧に入らない (Visible は 0)
//   3. Beam : 1 本 = 分割の数 + 1 個 (Bursts 1 本で 10 個、3 本で 30 個) / 決まった乱数 (同じ種なら同じ数の移り変わり)
//   4. Mesh : Bursts の数だけ生まれる / メッシュの種類の表 (同じ物は 1 つ、違う物は 2 つ) / 無いメッシュは赤 (VFX Editor)
//   5. 見本 : SwordTrail / Lightning / Debris と vfx_trail_beam のシーン (書き直しても同じバイト列。再生すると 3 つとも出る)
//   6. VFX Editor : 見本の形 Trail / Beam / Debris
//   画は数で確かめられないので、vfx-render-view で撮って見る
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> vfxRender()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var settings = _app.Engine.Graphics.Vfx;
        var exceptions = _app.GameCodeExceptionCount;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);   // 前の区画で変えたシーン (聞かれたままだと物が残る)
        for (int i = 0; i < 3; i++) yield return 0;
        // 前の区画 (vfx-editor のプレビューなど) の粒が消えるまで (全体の数を見るので。フレームの数でなく時間で待つ)
        var settle = Stopwatch.StartNew();
        while ((settings.AliveCount > 0 || settings.EmitterCount > 0 || !settings.StatsValid) && settle.Elapsed.TotalSeconds < 10) yield return 0;
        Console.WriteLine($"[vfx-render] start : alive {settings.AliveCount}, visible {settings.VisibleCount}, emitters {settings.EmitterCount} after {settle.Elapsed.TotalSeconds:F1} s");

        // ---------- 1. アセット ----------
        var json = """
        { "Emitters": [
            { "Name": "R", "Render": { "Type": "Ribbon", "RibbonFacing": "EmitterZ", "RibbonUV": "Repeat", "RibbonTilePoints": 6, "RibbonMaxPoints": 100 } },
            { "Name": "M", "Render": { "Type": "Mesh", "Mesh": "builtin:Sphere", "SubMesh": 0, "MeshOrientation": "Velocity", "Unlit": true, "Blend": "Opaque" } },
            { "Name": "B", "Initialize": { "Shape": "Beam", "BeamEnd": { "Param": "Target" }, "BeamSpace": "World", "BeamSegments": 300, "BeamJitter": 0.3 } },
            { "Name": "Old", "Render": { "Blend": "Alpha" } } ] }
        """;
        var parsed = VisualEffectAsset.FromJson(json);
        var r = parsed.Emitters[0].Render;
        var m = parsed.Emitters[1].Render;
        var b = parsed.Emitters[2].Initialize;
        var old = parsed.Emitters[3];
        check(r is { Type: VfxRenderType.Ribbon, RibbonFacing: VfxRibbonFacing.EmitterZ, RibbonUV: VfxRibbonUV.Repeat, RibbonTilePoints: 6, RibbonMaxPoints: 100 } &&
              m is { Type: VfxRenderType.Mesh, Mesh: "builtin:Sphere", MeshOrientation: VfxMeshOrientation.Velocity, Unlit: true, Blend: VfxBlend.Opaque } &&
              b is { Shape: VfxShape.Beam, BeamSpace: VfxBeamSpace.World, BeamSegments: 255, BeamJitter: 0.3f } && b.BeamEnd.Param == "Target" &&
              old.Render.Type == VfxRenderType.Sprite && old.Initialize.BeamSegments == 12 && old.Render.Mesh == "builtin:Cube",
              $"[vfx-render] Ribbon / Mesh / Beam read (segments clamped to {b.BeamSegments}); an emitter without them stays a Sprite");
        check(VisualEffectAsset.FromJson(parsed.ToJson()).ToJson() == parsed.ToJson(), "[vfx-render] the new fields are written and read again the same");

        Time.CaptureDeltaTime = 1.0f / 60.0f;
        _app.SetEditorCamera(new Vector3(0, 1.0f, -6.0f), 0, 0);

        // ---------- 2. Ribbon (軌跡) ----------
        var trailAsset = new VisualEffectAsset();
        trailAsset.Emitters.Add(VfxEditor.CreateTemplate("Trail"));
        trailAsset.Changed();
        var trail = World.CreateEntity("_VfxTrail");
        World.Add(trail, new Transform(Vector3.Zero));
        World.Add(trail, new VisualEffect(trailAsset) { Seed = 11 });
        var clock = Stopwatch.StartNew();
        var movingPeak = 0;
        var slots = 0;
        var visibleMax = 0;
        // 1 フレームに 0.1 m 動かす (dt は 1/60 に固定なので、フレームの速さに寄らず 1 フレーム 3 点、寿命 0.4 秒 = 24 フレームで約 70 点)
        for (int frame = 0; frame < 120 || clock.Elapsed.TotalSeconds < 0.5; frame++)
        {
            var a = frame * (0.1f / 1.5f);
            World.Get<Transform>(trail).Position = new Vector3(MathF.Cos(a) * 1.5f, 1.0f, MathF.Sin(a) * 1.5f);
            yield return 0;
            movingPeak = Math.Max(movingPeak, World.Get<VisualEffect>(trail).AliveCount);
            slots = Math.Max(slots, settings.RibbonSlots);
            visibleMax = Math.Max(visibleMax, settings.VisibleCount);
        }
        check(movingPeak > 20 && slots >= 16 && (slots & (slots - 1)) == 0 && visibleMax == 0,
              $"[vfx-render] a moving trail spawns ribbon points ({movingPeak} alive) into a ring of {slots} slots, not into the sprite list (visible {visibleMax})");
        // 止める → 新しく出ない (寿命 0.4 秒で全部消える)
        clock.Restart();
        while (clock.Elapsed.TotalSeconds < 1.0) yield return 0;
        var still = World.Get<VisualEffect>(trail).AliveCount;
        check(still == 0, $"[vfx-render] a trail standing still spawns nothing ({still} alive after 1 s)");
        World.DestroyEntity(trail);
        clock.Restart();
        while (settings.RibbonSlots > 0 && clock.Elapsed.TotalSeconds < 3.0) yield return 0;
        check(settings.RibbonSlots == 0, $"[vfx-render] the ring comes back when the effect is gone ({settings.RibbonSlots} slots)");

        // ---------- 3. Beam ----------
        IEnumerable<int> beamRun(int bolts, int seed, List<int> counts)
        {
            var asset = VisualEffectAsset.FromJson($$"""
            { "Emitters": [ { "Spawn": { "Rate": 0, "Bursts": [ { "Time": 0, "Count": {{bolts}} } ] },
                              "Initialize": { "Shape": "Beam", "BeamSegments": 9, "BeamJitter": 0.2, "Lifetime": 0.6, "Speed": 0, "Size": 0.03 },
                              "Render": { "Type": "Ribbon" } } ] }
            """);
            var e = World.CreateEntity("_VfxBeam");
            World.Add(e, new Transform(new Vector3(0, 1, 0)));
            World.Add(e, new VisualEffect(asset) { Seed = seed });
            for (int i = 0; i < 24; i++) { yield return 0; counts.Add(World.Get<VisualEffect>(e).AliveCount); }
            World.DestroyEntity(e);
        }
        var one = new List<int>();
        foreach (var s in beamRun(1, 5, one)) yield return s;
        var three = new List<int>();
        foreach (var s in beamRun(3, 5, three)) yield return s;
        var threeAgain = new List<int>();
        foreach (var s in beamRun(3, 5, threeAgain)) yield return s;
        check(one.Max() == 10 && three.Max() == 30 && three.SequenceEqual(threeAgain),
              $"[vfx-render] a beam is segments + 1 particles (1 bolt : {one.Max()}, 3 bolts : {three.Max()}) and the same seed gives the same counts");

        // ---------- 4. Mesh ----------
        var debrisAsset = new VisualEffectAsset();
        var debrisEmitter = VfxEditor.CreateTemplate("Debris");
        debrisEmitter.Spawn.Loop = false;
        debrisAsset.Emitters.Add(debrisEmitter);
        debrisAsset.Changed();
        var debris = World.CreateEntity("_VfxDebris");
        World.Add(debris, new Transform(new Vector3(0, 0.5f, 0)));
        World.Add(debris, new VisualEffect(debrisAsset) { Seed = 2 });
        var meshPeak = 0;
        var meshVisible = 0;
        for (int i = 0; i < 30; i++) { yield return 0; meshPeak = Math.Max(meshPeak, World.Get<VisualEffect>(debris).AliveCount); meshVisible = Math.Max(meshVisible, settings.VisibleCount); }
        var types1 = settings.MeshTypes;
        var sphereAsset = VisualEffectAsset.FromJson(debrisAsset.ToJson());
        sphereAsset.Emitters[0].Render.Mesh = "builtin:Sphere";
        sphereAsset.Changed();
        var debris2 = World.CreateEntity("_VfxDebris2");
        World.Add(debris2, new Transform(new Vector3(1, 0.5f, 0)));
        World.Add(debris2, new VisualEffect(sphereAsset) { Seed = 3 });
        for (int i = 0; i < 5; i++) yield return 0;
        var types2 = settings.MeshTypes;
        check(meshPeak == 24 && meshVisible == 0 && types1 == 1 && types2 == 2,
              $"[vfx-render] mesh particles : 24 from the burst ({meshPeak}), not sprites (visible {meshVisible}), mesh types {types1} → {types2}");
        World.DestroyEntity(debris);
        World.DestroyEntity(debris2);

        // ---------- 5. 見本 ----------
        var written = VfxSamples.Write(database, assets);
        string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database.FullPath(path))));
        var newFiles = new[] { VfxSamples.SwordTrailPath, VfxSamples.LightningPath, VfxSamples.DebrisPath };
        var hashes = newFiles.ToDictionary(p => p, hash);
        VfxSamples.Write(database, assets);
        var same = hashes.All(kv => hash(kv.Key) == kv.Value);
        var lightning = assets.LoadVisualEffect(VfxSamples.LightningPath);
        check(same && newFiles.All(written.Contains) && database.Find(VfxSamples.TrailScenePath)?.Kind == AssetKind.Scene &&
              File.Exists(Path.Combine(database.ProjectRoot, VfxSamples.Script)) &&
              lightning.Emitters.Select(e => e.Name).SequenceEqual(new[] { "Bolt", "Branch", "Glow" }) && lightning.FindParameter("Target")?.Type == VfxParameterType.Vector3,
              $"[vfx-render] samples : SwordTrail / Lightning / Debris, the scene and Scripts/VfxDemo.cs; the same bytes when written again ({same})");
        _app.OpenScene(database.FullPath(VfxSamples.TrailScenePath));
        yield return 0;
        _app.TogglePlay();
        clock.Restart();
        int aliveOf(string name) { var e = find(name); return World.IsAlive(e) && World.Has<VisualEffect>(e) ? World.Get<VisualEffect>(e).AliveCount : -1; }
        // 一番多い時の数 (Debris は 2 秒ごとの破裂で寿命 1.4〜1.9 秒 = 0 の時がある。稲妻も間がある)
        int swordAlive = -1, boltAlive = -1, debrisAlive = -1;
        while (clock.Elapsed.TotalSeconds < 3.0)
        {
            yield return 0;
            if (clock.Elapsed.TotalSeconds < 1.0) continue;
            swordAlive = Math.Max(swordAlive, aliveOf("Sword Trail"));
            boltAlive = Math.Max(boltAlive, aliveOf("Lightning"));
            debrisAlive = Math.Max(debrisAlive, aliveOf("Debris"));
        }
        var pivot = find("Sword Pivot");
        var swinging = World.IsAlive(pivot) && Quaternion.Dot(World.Get<Transform>(pivot).Rotation, Quaternion.Identity) < 0.9999f;
        check(swordAlive > 10 && boltAlive > 10 && debrisAlive > 0 && swinging && _app.GameCodeExceptionCount == exceptions,
              $"[vfx-render] the trail / beam scene plays (sword trail {swordAlive}, lightning {boltAlive}, debris {debrisAlive}, swinging {swinging}, ribbon slots {settings.RibbonSlots})");
        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        yield return 0;

        // ---------- 6. VFX Editor の見本の形 ----------
        var beamTemplate = VfxEditor.CreateTemplate("Beam");
        var trailTemplate = VfxEditor.CreateTemplate("Trail");
        check(VfxEditor.Templates.Contains("Trail") && VfxEditor.Templates.Contains("Beam") && VfxEditor.Templates.Contains("Debris") &&
              beamTemplate.Initialize.Shape == VfxShape.Beam && beamTemplate.Render.Type == VfxRenderType.Ribbon &&
              trailTemplate.Spawn.PerDistance.Max > 0 && trailTemplate.Render.Type == VfxRenderType.Ribbon,
              "[vfx-render] the VFX Editor has the Trail / Beam / Debris templates");
        if (_app.OpenVfxEditor(VfxSamples.DebrisPath))
        {
            for (int i = 0; i < 3; i++) yield return 0;
            var editor = _app.VfxEditor;
            var e0 = editor.Asset!.Emitters[0];
            var ok = editor.ProblemOf(e0, VfxModule.Sprite) == null;
            e0.Render.Mesh = "Assets/NoSuchMesh.obj";
            var problem = editor.ProblemOf(e0, VfxModule.Sprite);
            e0.Render.Mesh = "builtin:Cube";
            check(ok && problem != null && problem.Contains("NoSuchMesh"), $"[vfx-render] a missing mesh is shown in red in the VFX Editor ({problem})");
            _app.CloseToolWindowsForTest();
        }
        else check(false, "[vfx-render] the VFX Editor opens Debris.vfx.json");
        _app.RequestNewScene();
        for (int i = 0; i < 3; i++) yield return 0;
    }

    // 撮影用 (--editor-test-section vfx-render-view) : 剣の軌跡 / 電撃のビーム / 破片 のシーンを再生したまま 40 秒
    private IEnumerable<int> vfxRenderView()
    {
        VfxSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(VfxSamples.TrailScenePath));
        yield return 0;
        _app.SetEditorCamera(new Vector3(0, 2.0f, -4.6f), 0, 15);
        _app.TogglePlay();
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalSeconds < 40) yield return 0;
        _app.TogglePlay();
    }
}
