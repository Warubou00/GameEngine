using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace GameEngine.Editor;

// 確認用 (v5.7) : VFX のイベント (OnVfxEvent) を数える (エディターの中だけ。[GameSystem] を付けず、確認の間だけ AddSystem する)
internal struct VfxEventProbe : IComponent
{
    public int Count;
    public int Deaths, Births, Collisions;
    public float SumY;            // 届いた位置の Y の合計 (エフェクトの位置から)
    public float BaseY;
    public string? Emitter;
}

internal sealed class VfxEventProbeSystem : Behaviour<VfxEventProbe>
{
    protected override void OnVfxEvent(ref VfxEventProbe data, in VfxEvent e)
    {
        data.Count++;
        if (e.Kind == VfxEventKind.Death) data.Deaths++;
        else if (e.Kind == VfxEventKind.Birth) data.Births++;
        else data.Collisions++;
        data.SumY += e.Position.Y - data.BaseY;
        data.Emitter = e.Emitter;
    }
}

// ==========================================================================
// v5.7 VX7 の確認 (--editor-test-section vfx-events / vfx-cutscene) : イベントと GPU の生成 / カットシーンの VFX トラック
//   vfx-events
//     1. アセット : Events / FromEvent を書いて読める。無い物は書かない (v5.6 までのファイルと同じ中身)
//     2. 子のエミッター : Death / Birth / Collision で子が出る (子は FromEvent なので、結ばないと出ない)、2 段の連鎖
//     3. CPU : Notify → OnVfxEvent (ゲームの再生中だけ)。位置 / 種類 / エミッターの名前、子が親の速さを受け継ぐ
//     4. Seek : 決まった時間の粒の数 (ふつうに進めた物とほぼ同じ)、同じ時間へ 2 回 Seek すると同じ数、子のイベントも Seek の中で出る
//     5. 見本 : 花火 (音) / 雨のしぶき / カットシーンのシーン。書き直しても同じバイト列
//     6. エディター : VFX Editor の Events のモジュールと問題の印
//   vfx-cutscene
//     1. データ : Vfx トラックの JSON / bin の往復。bin は Vfx トラックがある時だけ形 5 (無ければ 4 のまま)
//     2. 再生 : 区間の外は出さない / 区間の中の時間 / カットシーンの Seek でエフェクトも Seek / 次の区間の StartTime
//     3. 確認 (編集中) : 止めている時は粒と時間を止め (Hold)、行き来しても同じ見た目 / 確認再生では進む / 終えると消える
//     4. Cutscene Editor : VFX のトラックと区間を足す
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string VfxEventsTestFolder = "Assets/_VfxEventsTest";

    // 決まった形の粒 (点から dir へ speed で。重力 / 抵抗なし)
    private static VfxEmitter vfxTestEmitter(string name, float rate, float lifetime, float speed = 0.0f, Vector3? direction = null, bool fromEvent = false)
    {
        return new VfxEmitter
        {
            Name = name,
            Spawn = fromEvent ? new VfxSpawn { FromEvent = true } : new VfxSpawn { Rate = rate },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Point, Direction = direction ?? Vector3.UnitY, Spread = 0, Speed = speed, Lifetime = lifetime, Size = 0.02f,
            },
            Update = new VfxUpdate { Gravity = Vector3.Zero, Drag = 0.0f },
        };
    }

    private IEnumerable<int> vfxEvents()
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
        Directory.CreateDirectory(database.FullPath(VfxEventsTestFolder));

        // ---------- 1. アセット ----------
        var plain = VisualEffectAsset.CreateDefault();
        var withEvents = VisualEffectAsset.CreateDefault();
        withEvents.Emitters[0].Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Collision, Emitter = "Kid", Count = 12, InheritVelocity = 0.5f, Sound = "Assets/a.soundevent.json", Notify = true } };
        withEvents.Emitters.Add(vfxTestEmitter("Kid", 0, 1.0f, fromEvent: true));
        var again = VisualEffectAsset.FromJson(withEvents.ToJson());
        check(!plain.ToJson().Contains("\"Events\"") && !plain.ToJson().Contains("FromEvent") && again.ToJson() == withEvents.ToJson() &&
              again.Emitters[0].Events is [{ On: VfxEventKind.Collision, Emitter: "Kid", Count: 12, InheritVelocity: 0.5f, Sound: "Assets/a.soundevent.json", Notify: true }] &&
              again.Emitters[1].Spawn.FromEvent && !again.Emitters[0].Spawn.FromEvent,
              "[vfx-events] Events / Spawn.FromEvent are written and read again; an effect without them writes neither (same file as v5.6)");

        // ---------- 2. 子のエミッター ----------
        Time.CaptureDeltaTime = 1.0f / 60.0f;
        var made = new List<Entity>();
        Entity spawn(string name, VisualEffectAsset asset, Vector3 at, bool playOnStart = true)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(at));
            World.Add(e, new VisualEffect(asset) { Seed = 53, PlayOnStart = playOnStart });
            made.Add(e);
            return e;
        }
        VisualEffectAsset parentChild(VfxEventKind? on, int count, float childLife = 0.5f)
        {
            var asset = new VisualEffectAsset();
            var parent = vfxTestEmitter("Parent", 1000.0f, 0.2f, 1.0f);
            if (on is { } kind) parent.Events = new List<VfxEventTrigger> { new() { On = kind, Emitter = "Child", Count = count } };
            asset.Emitters.Add(parent);
            asset.Emitters.Add(vfxTestEmitter("Child", 0, childLife, 0.5f, fromEvent: true));
            asset.Changed();
            return asset;
        }
        int alive(Entity e) => World.Get<VisualEffect>(e).AliveCount;
        var unlinked = spawn("_VfxEvUnlinked", parentChild(null, 0), new Vector3(60, 100, 60));
        var death = spawn("_VfxEvDeath", parentChild(VfxEventKind.Death, 4), new Vector3(70, 100, 60));
        var birth = spawn("_VfxEvBirth", parentChild(VfxEventKind.Birth, 2), new Vector3(80, 100, 60));
        // 連鎖 : A が消える → B (0.1 秒) が消える → C (1 秒)。B の Events が無ければ C は出ない
        VisualEffectAsset chain(bool linked)
        {
            var asset = new VisualEffectAsset();
            var a = vfxTestEmitter("A", 500.0f, 0.2f, 1.0f);
            a.Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Death, Emitter = "B", Count = 1 } };
            var b = vfxTestEmitter("B", 0, 0.1f, fromEvent: true);
            if (linked) b.Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Death, Emitter = "C", Count = 2 } };
            asset.Emitters.Add(a);
            asset.Emitters.Add(b);
            asset.Emitters.Add(vfxTestEmitter("C", 0, 1.0f, fromEvent: true));
            asset.Changed();
            return asset;
        }
        var chainOn = spawn("_VfxEvChain", chain(true), new Vector3(90, 100, 60));
        var chainOff = spawn("_VfxEvChainOff", chain(false), new Vector3(100, 100, 60));
        // 当たり : 箱の Collider に当たって消える時に子を 3 個 (子は当たらない)
        VisualEffectAsset hitter(bool linked)
        {
            var asset = new VisualEffectAsset();
            var shot = vfxTestEmitter("Shot", 1000.0f, 2.0f, 4.0f, Vector3.UnitX);
            shot.Update.Collision = VfxCollisionMode.Kill;
            shot.Update.Collide = new VfxCollide { With = VfxCollideWith.Colliders, Radius = 0.02f };
            if (linked) shot.Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Collision, Emitter = "Spray", Count = 3, InheritVelocity = -0.5f } };
            asset.Emitters.Add(shot);
            asset.Emitters.Add(vfxTestEmitter("Spray", 0, 0.5f, 0.5f, fromEvent: true));
            asset.Changed();
            return asset;
        }
        foreach (var y in new[] { 120.0f, 130.0f })
        {
            var wall = World.CreateEntity("_VfxEvWall");
            World.Add(wall, new Transform(new Vector3(-29.0f, y, 0)));
            World.Add(wall, Collider.Box(new Vector3(0.2f, 1.0f, 1.0f)));
            made.Add(wall);
        }
        var hitOn = spawn("_VfxEvHit", hitter(true), new Vector3(-30.0f, 120.0f, 0));
        var hitOff = spawn("_VfxEvHitOff", hitter(false), new Vector3(-30.0f, 130.0f, 0));
        int maxChildren = 0, maxGpuEvents = 0, dropped = 0;
        for (int i = 0; i < 120; i++)
        {
            yield return 0;
            maxChildren = Math.Max(maxChildren, settings.ChildSpawned);
            maxGpuEvents = Math.Max(maxGpuEvents, settings.EventsGpu);
            dropped += settings.EventsDropped;
        }
        var baseAlive = alive(unlinked);
        check(baseAlive is > 120 and < 300 && alive(death) > baseAlive * 6 && alive(birth) > baseAlive * 3 && maxChildren > 0 && maxGpuEvents > 0 && dropped == 0,
              $"[vfx-events] child emitters : Death x4 {alive(death)}, Birth x2 {alive(birth)} vs parents only {baseAlive} (a FromEvent child without a link spawns nothing); " +
              $"{maxChildren} children / {maxGpuEvents} events per frame, {dropped} dropped");
        check(alive(chainOn) > alive(chainOff) * 5 && alive(chainOff) > 50,
              $"[vfx-events] a chain of events (A dies → B dies → C) : {alive(chainOn)} alive, without B's event {alive(chainOff)}");
        check(alive(hitOff) < 300 && alive(hitOn) > alive(hitOff) + 800,
              $"[vfx-events] Collision events spawn the child where particles hit the collider : {alive(hitOn)} alive, without the event {alive(hitOff)}");
        foreach (var e in made) World.DestroyEntity(e);
        made.Clear();

        // ---------- 3. CPU : OnVfxEvent (ゲームの再生中だけ) ----------
        VisualEffectAsset notifier(float inherit)
        {
            var asset = new VisualEffectAsset();
            var up = vfxTestEmitter("Up", 200.0f, 0.4f, 5.0f);
            up.Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Death, Emitter = "Kid", Count = 1, InheritVelocity = inherit } };
            var kid = vfxTestEmitter("Kid", 0, 0.2f, 0.0f, fromEvent: true);
            kid.Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Death, Notify = true } };
            asset.Emitters.Add(up);
            asset.Emitters.Add(kid);
            asset.Changed();
            return asset;
        }
        var editNotify = spawn("_VfxEvEditNotify", notifier(1.0f), new Vector3(0, 150, 0));
        var notifiedBefore = settings.EventsNotifiedTotal;
        for (int i = 0; i < 40; i++) yield return 0;
        check(settings.EventsNotifiedTotal == notifiedBefore,
              $"[vfx-events] Notify sends nothing while editing (game not running) : {settings.EventsNotifiedTotal - notifiedBefore}");
        World.DestroyEntity(editNotify);
        made.Clear();
        var probes = new VfxEventProbeSystem();
        _app.TogglePlay();   // 作る物は再生を止めると消える
        _app.Engine.AddSystem(probes);
        var keep = spawn("_VfxEvInherit", notifier(1.0f), new Vector3(0, 150, 0));
        var still = spawn("_VfxEvStill", notifier(0.0f), new Vector3(10, 150, 0));
        World.Add(keep, new VfxEventProbe { BaseY = 150 });
        World.Add(still, new VfxEventProbe { BaseY = 150 });
        for (int i = 0; i < 90; i++) yield return 0;
        var pKeep = World.Get<VfxEventProbe>(keep);
        var pStill = World.Get<VfxEventProbe>(still);
        var yKeep = pKeep.Count > 0 ? pKeep.SumY / pKeep.Count : 0;
        var yStill = pStill.Count > 0 ? pStill.SumY / pStill.Count : 0;
        check(pKeep.Count > 100 && pStill.Count > 100 && pKeep.Deaths == pKeep.Count && pKeep.Emitter == "Kid" && settings.EventsNotifiedTotal > notifiedBefore,
              $"[vfx-events] Notify → OnVfxEvent on the effect's Behaviour : {pKeep.Count} / {pStill.Count} Death events from \"{pKeep.Emitter}\"");
        check(yKeep is > 2.65f and < 3.35f && yStill is > 1.75f and < 2.3f,
              $"[vfx-events] the event position and InheritVelocity : the child dies {yKeep:F2} m up with Inherit 1 (3.0), {yStill:F2} m with Inherit 0 (2.0)");
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        made.Clear();

        // ---------- 4. Seek ----------
        // 0 秒に 1000 個 (寿命 0.5〜2.5 秒) : 1.5 秒には約半分
        var burst = new VisualEffectAsset();
        burst.Emitters.Add(new VfxEmitter
        {
            Name = "Burst",
            Spawn = new VfxSpawn { Rate = 0, Bursts = { new VfxBurst { Time = 0.0f, Count = 1000 } } },
            Initialize = new VfxInitialize { Shape = VfxShape.Sphere, Radius = 0.5f, Speed = 0.2f, Lifetime = new VfxFloat(0.5f, 2.5f), Size = 0.02f },
        });
        burst.Changed();
        var seeker = spawn("_VfxEvSeek", burst, new Vector3(0, 170, 0), playOnStart: false);
        var natural = spawn("_VfxEvNatural", burst, new Vector3(10, 170, 0));
        var seeksBefore = settings.SeekCount;
        World.Get<VisualEffect>(seeker).Seek(1.5f);
        yield return 0;
        var steps = settings.SeekSteps;
        // 出し終えたエフェクトは時間が止まるので、フレームの数 (1/60 秒) で 1.55 秒を待つ (数は 2〜3 フレーム前 = 1.5 秒の頃)
        for (int i = 1; i < 93; i++) yield return 0;
        var naturalAlive = alive(natural);
        var seekTime = World.Get<VisualEffect>(seeker).Time;
        // 一度に出し終えたエフェクトなので時間は 1.5 秒のまま。同じ物をもう一度 Seek して数を比べる
        World.Get<VisualEffect>(seeker).Seek(1.5f);
        for (int i = 0; i < 4; i++) yield return 0;
        var seekAlive = alive(seeker);
        check(steps == 45 && settings.SeekCount >= seeksBefore + 2 && MathF.Abs(seekTime - 1.5f) < 0.01f && seekAlive is > 380 and < 620 && naturalAlive > 0 && Math.Abs(seekAlive - naturalAlive) < 120,
              $"[vfx-events] VisualEffect.Seek(1.5) re-simulates in {steps} steps of 1/30 s : {seekAlive} alive (played normally {naturalAlive}, of 1000)");
        var fireworks = spawn("_VfxEvSeekFireworks", VfxSamples.CreateFireworks(), new Vector3(30, 170, 0), playOnStart: false);
        World.Get<VisualEffect>(fireworks).Seek(2.0f);
        for (int i = 0; i < 5; i++) yield return 0;
        check(alive(fireworks) > 100,
              $"[vfx-events] child events run inside Seek : the fireworks have {alive(fireworks)} particles (sparks) right after Seek(2.0)");
        foreach (var e in made) World.DestroyEntity(e);
        made.Clear();

        // ---------- 5. 見本 ----------
        var written = VfxSamples.Write(database, assets);
        string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database.FullPath(path))));
        var newFiles = new[] { VfxSamples.FireworksPath, VfxSamples.RainSplashPath, VfxSamples.BoomSoundPath, VfxSamples.BoomEventPath, VfxSamples.ShowCutscenePath };   // シーンは物の id が毎回変わる (カットシーンの役は名前で結ぶ)
        var hashes = newFiles.ToDictionary(p => p, hash);
        VfxSamples.Write(database, assets);
        var changed = hashes.Where(kv => hash(kv.Key) != kv.Value).Select(kv => Path.GetFileName(kv.Key)).ToList();
        check(changed.Count == 0 && newFiles.All(written.Contains) && written.Contains(VfxSamples.EventsScenePath) && written.Contains(VfxSamples.ShowCutscenePath) &&
              assets.LoadCutscene(VfxSamples.ShowCutscenePath).Bindings[0].Tracks.OfType<CutsceneVfxTrack>().Single().Sections.Count == 2,
              $"[vfx-events] samples : Fireworks / RainSplash / the boom sound / the show cutscene and the scene; the same bytes when written again ({(changed.Count == 0 ? "yes" : string.Join(", ", changed))})");
        _app.OpenScene(database.FullPath(VfxSamples.EventsScenePath));
        for (int i = 0; i < 3; i++) yield return 0;
        var soundsBefore = settings.EventSoundsTotal;
        _app.TogglePlay();
        var play = Stopwatch.StartNew();
        int sampleChildren = 0, sampleAlive = 0;
        var showPlayed = false;
        while (play.Elapsed.TotalSeconds < 4.0)
        {
            yield return 0;
            sampleChildren = Math.Max(sampleChildren, settings.ChildSpawned);
            sampleAlive = Math.Max(sampleAlive, settings.AliveCount);
            var show = World.Find("Show Fireworks");
            if (!show.IsNull && World.Get<VisualEffect>(show).IsPlaying) showPlayed = true;
        }
        var sounds = settings.EventSoundsTotal - soundsBefore;
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        check(sampleChildren > 0 && sampleAlive > 1000 && showPlayed && (!_app.Engine.Audio.Available || sounds > 0),
              $"[vfx-events] the sample scene plays ({sampleAlive} alive, up to {sampleChildren} children per frame, {sounds} boom sounds, the cutscene shows its fireworks : {showPlayed})");

        // ---------- 6. エディター ----------
        var editAsset = new VisualEffectAsset();
        var p = vfxTestEmitter("P", 10.0f, 1.0f);
        p.Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Death, Emitter = "K", Count = 4 } };
        editAsset.Emitters.Add(p);
        editAsset.Emitters.Add(vfxTestEmitter("K", 0, 1.0f, fromEvent: true));
        var ribbon = vfxTestEmitter("R", 0, 1.0f, fromEvent: true);
        ribbon.Render.Type = VfxRenderType.Ribbon;
        editAsset.Emitters.Add(ribbon);
        editAsset.Changed();
        var editPath = $"{VfxEventsTestFolder}/Edit.vfx.json";
        assets.NoteOwnWrite(database.FullPath(editPath));
        File.WriteAllText(database.FullPath(editPath), editAsset.ToJson(), new UTF8Encoding(false));
        database.Refresh();
        var opened = _app.OpenVfxEditor(editPath);
        var editor = _app.VfxEditor;
        yield return 0;
        var ea = editor.Asset!;
        var ep = ea.Emitters[0];
        var ek = ea.Emitters[1];
        var ok = editor.ProblemOf(ep, VfxModule.Events) == null && editor.ProblemOf(ek, VfxModule.SpawnRate) == null && VfxEditor.IsEnabled(ep, VfxModule.Events) &&
                 !VfxEditor.IsEnabled(ek, VfxModule.Events) && VfxEditor.IsOptional(VfxModule.Events) && VfxEditor.StageOf(VfxModule.Events) == "Events";
        var trigger = ep.Events![0];
        trigger.Emitter = "Missing";
        var missing = editor.ProblemOf(ep, VfxModule.Events);
        var orphan = editor.ProblemOf(ek, VfxModule.SpawnRate);   // K を出す物が無い
        trigger.Emitter = "R";
        var ribbonProblem = editor.ProblemOf(ep, VfxModule.Events);
        trigger.Emitter = "K";
        trigger.On = VfxEventKind.Collision;
        var noCollision = editor.ProblemOf(ep, VfxModule.Events);
        trigger.On = VfxEventKind.Death;
        for (int i = 0; i < 4; i++) ep.Events.Add(new VfxEventTrigger { On = VfxEventKind.Birth, Emitter = "K" });
        var tooMany = editor.ProblemOf(ep, VfxModule.Events);
        ep.Events.RemoveRange(1, 4);
        check(opened && ok && missing != null && orphan != null && ribbonProblem != null && noCollision != null && tooMany != null && editor.ProblemOf(ep, VfxModule.Events) == null,
              $"[vfx-events] VFX Editor : the Events module (stage Events) and its problems : missing child / Ribbon child / Collision without the module / more than 4 children / a FromEvent emitter nobody spawns");

        // 片付け
        _app.CloseToolWindowsForTest();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        try { Directory.Delete(database.FullPath(VfxEventsTestFolder), true); } catch (IOException) { }
        var meta = database.FullPath(VfxEventsTestFolder) + ".meta";
        if (File.Exists(meta)) File.Delete(meta);
        database.Refresh();
        Time.CaptureDeltaTime = 0.0f;
        settings.Culling = cullingBefore;
    }

    private IEnumerable<int> vfxCutscene()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var settings = _app.Engine.Graphics.Vfx;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        Directory.CreateDirectory(database.FullPath(VfxEventsTestFolder));

        // ---------- 1. データ ----------
        var data = new Cutscene("Assets/_t.cutscene.json") { FrameRate = 30, Length = 120 };
        data.AddBinding("Fx").AddVfxTrack().AddSection(30, 90, 0.5f, 1.5f, 7).AddSection(90, 120);
        var json = Cutscene.FromJson(data.ToJson());
        var jt = json.Bindings[0].Tracks.OfType<CutsceneVfxTrack>().Single();
        var bin = data.Encode(null, out _);
        var decoded = Cutscene.Decode(bin);
        var bt = decoded.Bindings[0].Tracks.OfType<CutsceneVfxTrack>().Single();
        var noVfx = new Cutscene("Assets/_n.cutscene.json") { FrameRate = 30, Length = 60 };
        noVfx.AddBinding("Fx").AddActivationTrack().AddSection(0, 30);
        var oldBin = noVfx.Encode(null, out _);
        ushort versionOf(byte[] b) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(8));
        check(jt.Sections.Count == 2 && jt.Sections[0] is { Start: 30, End: 90, StartTime: 0.5f, Speed: 1.5f, Seed: 7 } && jt.Sections[1] is { StartTime: 0, Speed: 1, Seed: 0 } &&
              !data.ToJson().Contains("\"speed\": 1,") && bt.Sections.Count == 2 && bt.Sections[0] is { Start: 30, End: 90, StartTime: 0.5f, Speed: 1.5f, Seed: 7 } &&
              versionOf(bin) == 5 && versionOf(oldBin) == 4 && json.ToJson() == data.ToJson(),
              $"[vfx-cutscene] the VFX track is written to JSON and to the binary (format {versionOf(bin)} with a VFX track, {versionOf(oldBin)} without one)");

        // ---------- 2. 再生 ----------
        var burst = new VisualEffectAsset();
        burst.Emitters.Add(new VfxEmitter
        {
            Name = "Burst",
            Spawn = new VfxSpawn { Rate = 0, Bursts = { new VfxBurst { Time = 0.0f, Count = 1000 } } },
            Initialize = new VfxInitialize { Shape = VfxShape.Sphere, Radius = 0.5f, Speed = 0.2f, Lifetime = new VfxFloat(0.5f, 2.5f), Size = 0.02f },
        });
        burst.Emitters.Add(vfxTestEmitter("Keep", 40.0f, 0.5f));   // 出し続ける (出し終えたエフェクトは時間が止まるので、時間を見るため)
        burst.Changed();
        Time.CaptureDeltaTime = 1.0f / 30.0f;
        _app.TogglePlay();
        var fx = World.CreateEntity("_VfxCsFx");
        World.Add(fx, new Transform(new Vector3(0, 200, 0)));
        World.Add(fx, new VisualEffect(burst) { PlayOnStart = false });
        var cs = new Cutscene("Assets/_VfxCs.cutscene.json") { FrameRate = 30, Length = 150 };
        cs.AddBinding("Fx", new GameObject(World, fx)).AddVfxTrack().AddSection(30, 90).AddSection(90, 150, startTime: 2.0f, seed: 9);
        var player = World.CreateEntity("_VfxCsPlayer");
        World.Add(player, new Transform(Vector3.Zero));
        World.Add(player, new CutscenePlayer(cs));
        VisualEffect v() => World.Get<VisualEffect>(fx);
        for (int i = 0; i < 15; i++) yield return 0;   // フレーム 15
        var beforePlaying = v().IsPlaying;
        for (int i = 0; i < 30; i++) yield return 0;   // フレーム 45
        var t45 = v().Time;
        var playing45 = v().IsPlaying;
        var seeks = settings.SeekCount;
        World.Get<CutscenePlayer>(player).Seek(75 / 30.0f);   // 区間の中へ飛ぶ → 1.5 秒へ Seek
        for (int i = 0; i < 3; i++) yield return 0;
        var frameAfterSeek = World.Get<CutscenePlayer>(player).Frame;
        var tSeek = v().Time;
        var seeked = settings.SeekCount > seeks;
        for (int i = 0; i < 20; i++) yield return 0;   // 次の区間 (StartTime 2)
        var frameNext = World.Get<CutscenePlayer>(player).Frame;
        var tNext = v().Time;
        var expectedNext = 2.0f + (frameNext - 90) / 30.0f;
        World.Get<CutscenePlayer>(player).Seek(0.2f);   // 区間の外へ戻る → 止める
        for (int i = 0; i < 3; i++) yield return 0;
        var stoppedOutside = !v().IsPlaying;
        check(!beforePlaying && playing45 && MathF.Abs(t45 - 0.5f) < 0.1f,
              $"[vfx-cutscene] the effect is not played before the section, and at frame 45 its time is {t45:F2} s (0.5)");
        check(seeked && MathF.Abs(tSeek - (frameAfterSeek - 30) / 30.0f) < 0.1f && MathF.Abs(tNext - expectedNext) < 0.1f && stoppedOutside,
              $"[vfx-cutscene] a cutscene Seek seeks the effect ({tSeek:F2} s at frame {frameAfterSeek:F0}); the next section starts at its Start Time ({tNext:F2} s, {expectedNext:F2}); " +
              $"jumping out of the sections stops it ({stoppedOutside})");
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;

        // ---------- 3. 確認 (編集中) ----------
        var held = World.CreateEntity("_VfxCsHeld");
        World.Add(held, new Transform(new Vector3(0, 220, 0)));
        World.Add(held, new VisualEffect(burst) { PlayOnStart = false });
        var preview = new Cutscene("Assets/_VfxCsPreview.cutscene.json") { FrameRate = 30, Length = 300 };
        preview.AddBinding("Fx", new GameObject(World, held)).AddVfxTrack().AddSection(0, 300);
        var paused = new CutscenePreviewAudio { Enabled = false, Playing = false, Speed = 1 };
        var show = _app.Engine.CutscenePreview;
        VisualEffect h() => World.Get<VisualEffect>(held);
        show.Show(preview, 1.5f, Entity.Null, paused);
        for (int i = 0; i < 6; i++) { yield return 0; show.Show(preview, 1.5f, Entity.Null, paused); }
        var a15 = h().AliveCount;
        var time15 = h().Time;
        for (int i = 0; i < 10; i++) { yield return 0; show.Show(preview, 1.5f, Entity.Null, paused); }
        var a15Later = h().AliveCount;
        var time15Later = h().Time;
        show.Show(preview, 0.5f, Entity.Null, paused);
        for (int i = 0; i < 6; i++) { yield return 0; show.Show(preview, 0.5f, Entity.Null, paused); }
        var a05 = h().AliveCount;
        show.Show(preview, 1.5f, Entity.Null, paused);
        for (int i = 0; i < 6; i++) { yield return 0; show.Show(preview, 1.5f, Entity.Null, paused); }
        var a15Again = h().AliveCount;
        check(time15 == 1.5f && time15Later == 1.5f && a15 is > 380 and < 620 && a15Later == a15 && a05 > 950 && Math.Abs(a15Again - a15) <= 2,
              $"[vfx-cutscene] preview while stopped holds the effect at the frame's time ({time15:F2} s, {a15} → {a15Later} alive) and scrubbing gives the same look (0.5 s : {a05}, back to 1.5 s : {a15Again})");
        var playingPreview = new CutscenePreviewAudio { Enabled = false, Playing = true, Speed = 1 };
        var tp = 1.5f;
        for (int i = 0; i < 15; i++) { tp += 1.0f / 30.0f; show.Show(preview, tp, Entity.Null, playingPreview); yield return 0; }
        var timePlaying = h().Time;
        show.End();
        for (int i = 0; i < 8; i++) yield return 0;
        check(timePlaying > 1.7f && !h().IsPlaying && h().AliveCount == 0,
              $"[vfx-cutscene] preview playback runs the effect ({timePlaying:F2} s); ending the preview stops it and clears the particles ({h().AliveCount} alive)");

        // ---------- 4. Cutscene Editor ----------
        _app.Project.CreateCutsceneIn(VfxEventsTestFolder, "VfxTrack");
        var path = $"{VfxEventsTestFolder}/VfxTrack.cutscene.json";
        var editor = _app.CutsceneEditor;
        var opened = _app.OpenCutscene(path);
        editor.PreviewInScene = false;
        var binding = editor.AddBinding(held);
        var track = editor.AddTrack(binding, CutsceneTrackKind.Vfx);
        var section = editor.AddSection(binding, track, 15, 45);
        var sections = CutsceneEditor.SectionsOf(editor.TrackAt(binding, track));
        editor.Flush();
        var reread = Cutscene.FromJson(File.ReadAllText(database.FullPath(path)));
        check(opened && track >= 0 && section == 0 && sections is [CutsceneVfxSection { Start: 15, End: 60 }] &&
              reread.Bindings[binding].Tracks.OfType<CutsceneVfxTrack>().Single().Sections.Count == 1,
              "[vfx-cutscene] Cutscene Editor : a VFX track and a section on a binding (saved)");

        // 片付け
        _app.CloseToolWindowsForTest();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        try { Directory.Delete(database.FullPath(VfxEventsTestFolder), true); } catch (IOException) { }
        var meta = database.FullPath(VfxEventsTestFolder) + ".meta";
        if (File.Exists(meta)) File.Delete(meta);
        database.Refresh();
        Time.CaptureDeltaTime = 0.0f;
    }

    // 撮影用 (--editor-test-section vfx-events-view) : 花火と雨のしぶきのシーンを再生したまま 30 秒
    private IEnumerable<int> vfxEventsView()
    {
        VfxSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(VfxSamples.EventsScenePath));
        yield return 0;
        _app.SetEditorCamera(new Vector3(0, 2.2f, -13.0f), 14, 0);
        _app.TogglePlay();
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalSeconds < 30) yield return 0;
        _app.TogglePlay();
    }
}
