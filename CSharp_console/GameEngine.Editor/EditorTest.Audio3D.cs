using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v4.2 (SD2) の確認 (--editor-test-section audio-3d / audio-voices)。音は C:\Windows\Media の wav (無ければ飛ばす)。
// 全体の音量 (MasterVolume) を 0 にして鳴らす (AudioSource の Volume は 1 のまま : 聞こえる大きさで仮想ボイスの順番が決まるので)
//   audio-3d : 右の音は右が大きい / 左は左 / 聞く人が振り向くと逆 / Linear の距離の減衰 (1 m と 16 m で 0.5 倍) / Inverse (8 m で 0.25 倍) /
//              MaxDistance より遠いと仮想ボイス (位置は進み、戻ると続きから) / SpatialBlend 0 は左右同じ / コーンの外は ConeOuterVolume /
//              近づくと高く (ドップラー)、遠ざかると低い / Spatial を切ると 2D に戻る /
//              カットシーンの 3D の区間 (役の位置で鳴る、JSON / bin の往復)
//   audio-voices : 実ボイスの上限を超えると Priority の低い物が仮想ボイス / 仮想ボイスの位置は進む / 送るのは実ボイスだけ /
//                  優先度を上げると実ボイスに戻って続きから / 一時停止した仮想ボイスは進まない / ループしない仮想ボイスは最後で止まる /
//                  優先度が同じなら聞こえにくい物から仮想 / 止まった AudioSource が多くても 1 フレームに調べる数は一部だけ
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> audio3d()
    {
        var path = prepareAudioTestSound();
        if (path == null)
        {
            Console.WriteLine("[Test] (audio-3d skipped : no sound device or no wav)");
            yield break;
        }
        var sound = _app.Engine.Assets.LoadSound(path);
        var audio = _app.Engine.Audio;
        var master = audio.MasterVolume;
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;
        audio.MasterVolume = 0.0f;

        var listener = World.CreateEntity("_Audio3DListener");
        World.Add(listener, new Transform(Vector3.Zero));
        World.Add(listener, new AudioListener());
        var speaker = World.CreateEntity("_Audio3DSpeaker");
        World.Add(speaker, new Transform(new Vector3(5, 0, 5)));
        World.Add(speaker, new AudioSource(sound) { PlayOnStart = false, Loop = true, Spatial = true, MinDistance = 2, MaxDistance = 30, DopplerLevel = 0 });
        World.Get<AudioSource>(speaker).Play();
        yield return 0;
        yield return 0;

        // ---------- 方向 : 右 / 左 / 振り向く ----------
        var d = audio.DebugVoice(speaker);
        check(d.Spatial && d.Running && d.Right > d.Left * 2 + 0.01f, $"[audio-3d] a sound front-right is louder on the right (L {d.Left:F3} / R {d.Right:F3})");
        World.Get<Transform>(speaker).Position = new Vector3(-5, 0, 5);
        yield return 0;
        yield return 0;
        d = audio.DebugVoice(speaker);
        check(d.Left > d.Right * 2 + 0.01f, $"[audio-3d] a sound front-left is louder on the left (L {d.Left:F3} / R {d.Right:F3})");
        World.Get<Transform>(listener).Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);   // 後ろ (-Z) を向く : 右は -X
        World.Get<Transform>(speaker).Position = new Vector3(-5, 0, -5);
        yield return 0;
        yield return 0;
        d = audio.DebugVoice(speaker);
        check(d.Right > d.Left * 2 + 0.01f, $"[audio-3d] when the listener turns around, -X is on the right (L {d.Left:F3} / R {d.Right:F3})");
        World.Get<Transform>(listener).Rotation = Quaternion.Identity;

        // ---------- 距離の減衰 (Linear 2〜30 : 16 m で 0.5) / Inverse (min 2 : 8 m で 0.25) ----------
        var direction = Vector3.Normalize(new Vector3(1, 0, 1));
        var totals = new Dictionary<string, float>();
        foreach (var (key, rolloff, distance) in new[] { ("lin1", AudioRolloff.Linear, 1f), ("lin16", AudioRolloff.Linear, 16f), ("inv1", AudioRolloff.Inverse, 1f), ("inv8", AudioRolloff.Inverse, 8f), ("sq8", AudioRolloff.InverseSquare, 8f) })
        {
            World.Get<AudioSource>(speaker).Rolloff = rolloff;
            World.Get<Transform>(speaker).Position = direction * distance;
            yield return 0;
            yield return 0;
            totals[key] = audio.DebugVoice(speaker).Total;
        }
        var linear = totals["lin16"] / totals["lin1"];
        check(MathF.Abs(linear - 0.5f) < 0.06f, $"[audio-3d] Linear rolloff : 16 m is half of 1 m (min 2 / max 30) ({linear:F3})");
        var inverse = totals["inv8"] / totals["inv1"];
        check(MathF.Abs(inverse - 0.25f) < 0.04f, $"[audio-3d] Inverse rolloff : 8 m is 1/4 of 1 m (min 2) ({inverse:F3})");
        var square = totals["sq8"] / totals["inv1"];
        check(MathF.Abs(square - 0.0625f) < 0.02f, $"[audio-3d] InverseSquare rolloff : 8 m is 1/16 of 1 m (min 2) ({square:F4})");
        World.Get<AudioSource>(speaker).Rolloff = AudioRolloff.Linear;

        // ---------- MaxDistance より遠いと仮想ボイス (位置は進む)、戻ると続きから ----------
        World.Get<Transform>(speaker).Position = direction * 5;
        yield return 0;
        yield return 0;
        var beforeFar = World.Get<AudioSource>(speaker).Time;
        var clock = Stopwatch.StartNew();
        World.Get<Transform>(speaker).Position = direction * 40;
        yield return 0;
        yield return 0;
        var src = World.Get<AudioSource>(speaker);
        d = audio.DebugVoice(speaker);
        check(src.IsVirtual && src.IsPlaying && !d.Running && audio.Stats is { VirtualVoices: 1, RealVoices: 0 },
              $"[audio-3d] beyond MaxDistance (Linear) the sound becomes a virtual voice (virtual {src.IsVirtual}, running {d.Running})");
        foreach (var s in waitReal(0.4f)) yield return s;
        World.Get<Transform>(speaker).Position = direction * 5;
        yield return 0;
        yield return 0;
        var elapsed = (float)clock.Elapsed.TotalSeconds;
        src = World.Get<AudioSource>(speaker);
        d = audio.DebugVoice(speaker);
        check(!src.IsVirtual && d.Running && MathF.Abs((src.Time - beforeFar) - elapsed) < 0.15f,
              $"[audio-3d] coming back it is real again and continues ({beforeFar:F3} → {src.Time:F3} s after {elapsed:F3} s)");

        // ---------- SpatialBlend 0 : 2D (左右同じ、遠くても仮想にしない) ----------
        World.Get<AudioSource>(speaker).SpatialBlend = 0;
        World.Get<Transform>(speaker).Position = new Vector3(40, 0, 0);
        yield return 0;
        yield return 0;
        d = audio.DebugVoice(speaker);
        check(MathF.Abs(d.Left - d.Right) < 0.01f && d.Left > 0.1f && !World.Get<AudioSource>(speaker).IsVirtual,
              $"[audio-3d] SpatialBlend 0 is 2D (L {d.Left:F3} / R {d.Right:F3}, not virtual at 40 m)");
        World.Get<AudioSource>(speaker).SpatialBlend = 1;

        // ---------- コーン (Inner 60 / Outer 120 / 外は 0.25) ----------
        ref var coned = ref World.Get<AudioSource>(speaker);
        coned.ConeInnerAngle = 60;
        coned.ConeOuterAngle = 120;
        coned.ConeOuterVolume = 0.25f;
        World.Get<Transform>(speaker).Position = new Vector3(0, 0, 5);
        World.Get<Transform>(speaker).Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);   // 聞く人の方を向く (-Z)
        yield return 0;
        yield return 0;
        var facing = audio.DebugVoice(speaker).Total;
        World.Get<Transform>(speaker).Rotation = Quaternion.Identity;   // 背を向ける (+Z)
        yield return 0;
        yield return 0;
        var away = audio.DebugVoice(speaker).Total;
        check(facing > 0 && MathF.Abs(away / facing - 0.25f) < 0.04f, $"[audio-3d] outside the cone the sound is ConeOuterVolume ({away / facing:F3} of facing)");
        coned = ref World.Get<AudioSource>(speaker);
        coned.ConeInnerAngle = 360;
        coned.ConeOuterAngle = 360;

        // ---------- ドップラー : 近づくと高く、遠ざかると低い (30 m/s) ----------
        World.Get<AudioSource>(speaker).DopplerLevel = 1;
        World.Get<Transform>(speaker).Position = new Vector3(2, 0, 25);
        yield return 0;
        yield return 0;
        var approach = 0.0f;
        clock.Restart();
        while (clock.Elapsed.TotalSeconds < 0.3)
        {
            World.Get<Transform>(speaker).Position = new Vector3(2, 0, 25 - 30 * (float)clock.Elapsed.TotalSeconds);
            yield return 0;
            approach = audio.DebugVoice(speaker).FrequencyRatio;
        }
        var recede = 0.0f;
        clock.Restart();
        while (clock.Elapsed.TotalSeconds < 0.3)
        {
            World.Get<Transform>(speaker).Position = new Vector3(2, 0, 16 + 30 * (float)clock.Elapsed.TotalSeconds);
            yield return 0;
            recede = audio.DebugVoice(speaker).FrequencyRatio;
        }
        check(approach > 1.04f && recede < 0.97f, $"[audio-3d] doppler : approaching is higher ({approach:F3}), receding is lower ({recede:F3}) (343/313 = 1.096, 343/373 = 0.920)");
        World.Get<AudioSource>(speaker).DopplerLevel = 0;
        World.Get<Transform>(speaker).Position = new Vector3(2, 0, 16);
        yield return 0;
        yield return 0;
        d = audio.DebugVoice(speaker);
        check(MathF.Abs(d.FrequencyRatio - 1) < 0.001f, $"[audio-3d] DopplerLevel 0 keeps the pitch ({d.FrequencyRatio:F4})");

        // ---------- Spatial を切ると 2D に戻る ----------
        World.Get<AudioSource>(speaker).Spatial = false;
        World.Get<Transform>(speaker).Position = new Vector3(10, 0, 0);
        yield return 0;
        yield return 0;
        d = audio.DebugVoice(speaker);
        check(!d.Spatial && MathF.Abs(d.Left - d.Right) < 0.01f, $"[audio-3d] turning Spatial off goes back to 2D (L {d.Left:F3} / R {d.Right:F3})");
        World.Get<AudioSource>(speaker).Stop();
        yield return 0;

        // ---------- カットシーンの 3D の区間 ----------
        var cs = new Cutscene(12f, 30);
        cs.AddBinding("Speaker").AddAudioTrack().AddSpatialSection(0, 300, path, 1, 2, 30);
        cs.AddAudioTrack("Flat").AddSection(0, 300, path, 1);
        var jsonBack = Cutscene.FromJson(cs.ToJson());
        var binBack = CutsceneBinary.Decode(CutsceneBinary.Encode(cs));
        bool sameSpatial(Cutscene c)
        {
            var section = ((CutsceneAudioTrack)c.Bindings[0].Tracks[0]).Sections[0];
            var flat = c.Tracks.OfType<CutsceneAudioTrack>().First().Sections[0];
            return section is { Spatial: true, MinDistance: 2, MaxDistance: 30 } && !flat.Spatial;
        }
        check(sameSpatial(jsonBack) && sameSpatial(binBack) && !cs.ToJson().Contains("\"spatial\": false") && cs.ToJson().Split("\"spatial\"").Length == 2,
              "[audio-3d] cutscene spatial audio sections survive JSON / bin (spatial is written only when on)");
        var target = World.CreateEntity("_Audio3DCutsceneTarget");
        World.Add(target, new Transform(new Vector3(5, 0, 5)));
        cs.Tracks.Clear();
        var player = World.CreateEntity("_Audio3DCutscene");
        var playerComponent = new CutscenePlayer(cs);
        playerComponent.Bind("Speaker", new GameObject(World, target));
        World.Add(player, playerComponent);
        for (int i = 0; i < 4; i++) yield return 0;
        d = _app.Engine.CutsceneAudioDebug;
        check(_app.Engine.CutsceneStats.Voices == 1 && d.Spatial && d.Right > d.Left * 2 + 0.01f,
              $"[audio-3d] a spatial cutscene section plays at the binding (L {d.Left:F3} / R {d.Right:F3})");
        World.Get<Transform>(target).Position = new Vector3(-5, 0, 5);
        yield return 0;
        yield return 0;
        d = _app.Engine.CutsceneAudioDebug;
        check(d.Left > d.Right * 2 + 0.01f, $"[audio-3d] the cutscene sound follows the binding (L {d.Left:F3} / R {d.Right:F3})");

        World.DestroyEntity(player);
        World.DestroyEntity(target);
        World.DestroyEntity(speaker);
        World.DestroyEntity(listener);
        yield return 0;
        audio.MasterVolume = master;
        _app.TogglePlay();
        yield return 0;
        cleanupAudioTest();
    }

    private IEnumerable<int> audioVoices()
    {
        var path = prepareAudioTestSound();
        if (path == null)
        {
            Console.WriteLine("[Test] (audio-voices skipped : no sound device or no wav)");
            yield break;
        }
        var sound = _app.Engine.Assets.LoadSound(path);
        var length = sound.Length;
        var audio = _app.Engine.Audio;
        var master = audio.MasterVolume;
        var maxVoices = audio.MaxRealVoices;
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;
        audio.MasterVolume = 0.0f;
        audio.MaxRealVoices = 4;

        // ---------- 上限 4 に 6 個 : Priority 200 の 2 個が仮想 ----------
        var high = new List<Entity>();
        var low = new List<Entity>();
        for (int i = 0; i < 6; i++)
        {
            var e = World.CreateEntity("_AudioVoice");
            World.Add(e, new AudioSource(sound) { Loop = true, Priority = i < 4 ? 10 : 200 });
            (i < 4 ? high : low).Add(e);
        }
        yield return 0;
        yield return 0;
        var stats = audio.Stats;
        check(stats is { RealVoices: 4, VirtualVoices: 2 } && low.All(e => World.Get<AudioSource>(e).IsVirtual && World.Get<AudioSource>(e).IsPlaying) &&
              high.All(e => !World.Get<AudioSource>(e).IsVirtual && audio.DebugVoice(e).Running),
              $"[audio-voices] over MaxRealVoices (4), the low-priority sources become virtual (real {stats.RealVoices}, virtual {stats.VirtualVoices})");
        check(stats.VoicesSentLastFrame == 4 && audio.PlayingCount == 6, $"[audio-voices] only real voices are sent each frame ({stats.VoicesSentLastFrame}), virtual ones still count as playing ({audio.PlayingCount})");

        // 仮想ボイスの位置は実際の時間で進む
        var clock = Stopwatch.StartNew();
        var v0 = World.Get<AudioSource>(low[0]).Time;
        foreach (var s in waitReal(0.5f)) yield return s;
        var elapsed = (float)clock.Elapsed.TotalSeconds;
        var v1 = World.Get<AudioSource>(low[0]).Time;
        check(MathF.Abs((v1 - v0) - elapsed) < 0.1f, $"[audio-voices] a virtual voice's Time advances with the real time ({v1 - v0:F3} s in {elapsed:F3} s)");

        // 優先度を上げると実ボイスに戻り、続きから (代わりに 10 の 1 個が仮想)
        World.Get<AudioSource>(low[0]).Priority = 0;
        yield return 0;
        yield return 0;
        var promoted = World.Get<AudioSource>(low[0]);
        var realTime = promoted.Time;
        check(!promoted.IsVirtual && audio.DebugVoice(low[0]).Running && realTime - v1 >= 0 && realTime - v1 < 0.1f &&
              high.Count(e => World.Get<AudioSource>(e).IsVirtual) == 1 && audio.Stats.RealVoices == 4,
              $"[audio-voices] raising Priority makes it real and it continues ({v1:F3} → {realTime:F3} s), one priority-10 source becomes virtual");

        // 一時停止した仮想ボイスは進まない / UnPause で進む
        World.Get<AudioSource>(low[1]).Pause();
        yield return 0;
        var p0 = World.Get<AudioSource>(low[1]).Time;
        foreach (var s in waitReal(0.3f)) yield return s;
        var pausedVirtual = World.Get<AudioSource>(low[1]);
        check(pausedVirtual.IsPaused && MathF.Abs(pausedVirtual.Time - p0) < 0.01f, $"[audio-voices] a paused virtual voice does not advance ({p0:F3} → {pausedVirtual.Time:F3})");
        World.Get<AudioSource>(low[1]).UnPause();
        yield return 0;

        // ループしない仮想ボイスは最後で止まる
        ref var ending = ref World.Get<AudioSource>(low[1]);
        ending.Loop = false;
        ending.Time = length - 0.2f;
        yield return 0;
        check(World.Get<AudioSource>(low[1]).IsVirtual, "[audio-voices] (the source near its end is still virtual)");
        foreach (var s in waitReal(0.45f)) yield return s;
        check(!World.Get<AudioSource>(low[1]).IsPlaying && !World.Get<AudioSource>(low[1]).IsVirtual,
              $"[audio-voices] a non-looping virtual voice stops at its end (playing {World.Get<AudioSource>(low[1]).IsPlaying})");

        // 上限を戻すと全部実ボイス
        audio.MaxRealVoices = 64;
        yield return 0;
        yield return 0;
        stats = audio.Stats;
        check(stats is { RealVoices: 5, VirtualVoices: 0 }, $"[audio-voices] with MaxRealVoices 64 all playing sources are real ({stats.RealVoices} real, {stats.VirtualVoices} virtual)");
        foreach (var e in high.Concat(low)) World.DestroyEntity(e);
        yield return 0;

        // ---------- 優先度が同じなら聞こえにくい物から仮想 (Volume 1 / 0.5 / 0.2、上限 2) ----------
        audio.MaxRealVoices = 2;
        var byVolume = new List<Entity>();
        foreach (var volume in new[] { 1.0f, 0.5f, 0.2f })
        {
            var e = World.CreateEntity("_AudioVoiceVolume");
            World.Add(e, new AudioSource(sound) { Loop = true, Volume = volume });
            byVolume.Add(e);
        }
        yield return 0;
        yield return 0;
        check(!World.Get<AudioSource>(byVolume[0]).IsVirtual && !World.Get<AudioSource>(byVolume[1]).IsVirtual && World.Get<AudioSource>(byVolume[2]).IsVirtual,
              "[audio-voices] with the same Priority, the quietest source becomes virtual");
        foreach (var e in byVolume) World.DestroyEntity(e);
        audio.MaxRealVoices = 64;
        yield return 0;

        // ---------- 止まった AudioSource が多くても、1 フレームに調べるのは一部 ----------
        var idle = new List<Entity>();
        for (int i = 0; i < 3000; i++)
        {
            var e = World.CreateEntity("_AudioIdle");
            World.Add(e, new AudioSource(sound) { PlayOnStart = false });
            idle.Add(e);
        }
        for (int i = 0; i < 6; i++) yield return 0;   // 付けた物を調べ終わる
        stats = audio.Stats;
        check(stats.SourcesProcessedLastFrame <= AudioSystemScanPerFrame && stats.NativeCallsLastFrame == 0,
              $"[audio-voices] 3000 idle sources : {stats.SourcesProcessedLastFrame} checked in a frame (at most {AudioSystemScanPerFrame}), no C++ call");
        // 一覧の一部しか調べなくても、Play() (コピーからでも) はそのフレームで鳴る
        World.Get<AudioSource>(idle[2500]).Play();
        yield return 0;
        check(World.Get<AudioSource>(idle[2500]).IsPlaying, "[audio-voices] Play() on one of many idle sources plays on the next update");
        foreach (var e in idle) World.DestroyEntity(e);
        yield return 0;

        audio.MasterVolume = master;
        audio.MaxRealVoices = maxVoices;
        _app.TogglePlay();
        yield return 0;
        cleanupAudioTest();
    }

    private const int AudioSystemScanPerFrame = 1024;   // AudioSystem.ScanPerFrame (Runtime の internal)
}
