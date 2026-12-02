using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v4.1 (SD1) の確認 (--editor-test-section audio / audio-bench)。音は C:\Windows\Media の wav (無ければ飛ばす)。音量 0 で鳴らす
//   audio : AudioSource の Play → 位置が実際の時間どおりに進む / Pause・UnPause / Time に書く (Seek。コピーからも) / Pitch 2 で 2 倍速 /
//           StartTime / 最後まで鳴ると止まる / ループの途中から / PlayOneShot が重なり Stop で止まる / 変更はまとめて 1 回の呼び出し /
//           何も鳴っていなければ C++ を呼ばない / エディターの Pause で音も止まり、戻すと続きから /
//           カットシーンの音 : 途中から (Seek) 区間の中の位置で鳴る / Pause で一時停止して Resume で続き / Speed 2 で音も 2 倍速
//   audio-bench : AudioSource 1000 個 (200 個鳴らす) / 止まった 5000 個 の AudioSystem の更新の時間、XAudio2 の処理のスレッドの使用率
//                 v4.2 : 3D (X3DAudio) で、実ボイスは上限 64 (残りは仮想ボイス)。1000 個 (200 個) は 64 実 + 136 仮想
//                 v4.4 : ミキサーの重さ。64 実ボイス (3D) を、既定のバスだけ / 6 バス + リバーブ 1 (ゾーンの中で全部の音を送る) + EQ 2 で比べる (目標 5 % 以下。6 % を超えたら失敗)
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string AudioTestFolder = "Assets/_AudioTest";

    // テスト用の音 (Ring05.wav = 12.8 秒。無ければ一番長い wav)。使えなければ null
    private string? prepareAudioTestSound()
    {
        if (!_app.Engine.Audio.Available) return null;
        var media = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");
        if (!Directory.Exists(media)) return null;
        var wav = Path.Combine(media, "Ring05.wav");
        if (!File.Exists(wav)) wav = Directory.EnumerateFiles(media, "*.wav").OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault() ?? "";
        if (!File.Exists(wav)) return null;
        var database = _app.Database;
        Directory.CreateDirectory(database.FullPath(AudioTestFolder));
        var path = $"{AudioTestFolder}/long.wav";
        File.Copy(wav, database.FullPath(path), true);
        database.Refresh();
        return path;
    }

    // 実際の時間で待つ (エディターのテストはフレームが速い (100 fps 以上) ので、フレームの数では短すぎる)
    private static IEnumerable<int> waitReal(float seconds)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds) yield return 0;
    }

    private void cleanupAudioTest()
    {
        var database = _app.Database;
        var full = database.FullPath(AudioTestFolder);
        if (Directory.Exists(full)) Directory.Delete(full, true);
        if (File.Exists(full + ".meta")) File.Delete(full + ".meta");
        database.Refresh();
    }

    private IEnumerable<int> audioSd1()
    {
        var path = prepareAudioTestSound();
        if (path == null)
        {
            Console.WriteLine("[Test] (audio section skipped : no sound device or no wav)");
            yield break;
        }
        var sound = _app.Engine.Assets.LoadSound(path);
        var length = sound.Length;
        check(length > 8, $"[audio] test sound is long enough ({length:F2} s)");
        Time.CaptureDeltaTime = 0;   // 音は実際の時間で進むので、フレームの時間も実際の時間で
        _app.TogglePlay();
        yield return 0;

        var speaker = World.CreateEntity("_AudioSpeaker");
        World.Add(speaker, new AudioSource(sound) { PlayOnStart = false, Volume = 0.0f });
        yield return 0;
        yield return 0;
        check(_app.Engine.Audio.Stats.NativeCallsLastFrame == 0 && !World.Get<AudioSource>(speaker).IsPlaying, "[audio] a silent AudioSource does not call C++");

        // ---------- Play → 位置が実際の時間どおりに進む ----------
        World.Get<AudioSource>(speaker).Play();
        yield return 0;
        var clock = Stopwatch.StartNew();
        var t0 = World.Get<AudioSource>(speaker).Time;
        foreach (var s in waitReal(0.4f)) yield return s;
        var elapsed = (float)clock.Elapsed.TotalSeconds;
        var t1 = World.Get<AudioSource>(speaker).Time;
        check(World.Get<AudioSource>(speaker).IsPlaying && MathF.Abs((t1 - t0) - elapsed) < 0.1f,
              $"[audio] Time follows the real time ({t1 - t0:F3} s in {elapsed:F3} s)");
        check(_app.Engine.Audio.Stats.NativeCallsLastFrame == 1, $"[audio] a playing sound is updated by one C++ call ({_app.Engine.Audio.Stats.NativeCallsLastFrame})");

        // ---------- Pause / UnPause ----------
        World.Get<AudioSource>(speaker).Pause();
        yield return 0;
        var paused = World.Get<AudioSource>(speaker).Time;
        foreach (var s in waitReal(0.3f)) yield return s;
        var src = World.Get<AudioSource>(speaker);
        check(src.IsPaused && !src.IsPlaying && MathF.Abs(src.Time - paused) < 0.02f && _app.Engine.Audio.PlayingCount == 0 &&
              _app.Engine.Audio.Stats.NativeCallsLastFrame == 0,
              $"[audio] Pause keeps the position ({paused:F3} → {src.Time:F3}) and calls nothing while paused");
        World.Get<AudioSource>(speaker).UnPause();
        yield return 0;
        clock.Restart();
        t0 = World.Get<AudioSource>(speaker).Time;
        foreach (var s in waitReal(0.4f)) yield return s;
        elapsed = (float)clock.Elapsed.TotalSeconds;
        src = World.Get<AudioSource>(speaker);
        check(src.IsPlaying && !src.IsPaused && t0 - paused < 0.1f && MathF.Abs((src.Time - t0) - elapsed) < 0.1f,
              $"[audio] UnPause continues from the same position ({paused:F3} → {t0:F3} → {src.Time:F3})");

        // ---------- Time に書く (Seek)。コピーからでも ----------
        AudioSource copy = World.Get<AudioSource>(speaker);
        copy.Time = 5.0f;
        yield return 0;
        yield return 0;
        var afterSeek = World.Get<AudioSource>(speaker).Time;
        check(afterSeek >= 5.0f && afterSeek < 5.15f, $"[audio] setting Time (on a copy) seeks ({afterSeek:F3} s)");

        // ---------- Pitch 2 : 2 倍の速さで進む / 変更はまとめて 1 回 ----------
        var beforeFilter = World.Get<AudioSource>(speaker).Time;
        ref var live = ref World.Get<AudioSource>(speaker);
        live.Pitch = 2.0f;
        live.StereoPan = 0.5f;
        live.LowPass = 4000.0f;
        live.HighPass = 200.0f;
        yield return 0;
        check(_app.Engine.Audio.Stats is { NativeCallsLastFrame: 1, VoicesSentLastFrame: 1 }, "[audio] Pitch / StereoPan / LowPass / HighPass changes go in the same single call");
        // フィルターを初めて使うとボイスを作り直す (同じ位置から続く)
        var afterFilter = World.Get<AudioSource>(speaker).Time;
        check(World.Get<AudioSource>(speaker).IsPlaying && afterFilter - beforeFilter >= 0 && afterFilter - beforeFilter < 0.1f,
              $"[audio] the first LowPass / HighPass rebuilds the voice at the same position ({beforeFilter:F3} → {afterFilter:F3} s)");
        clock.Restart();
        t0 = World.Get<AudioSource>(speaker).Time;
        foreach (var s in waitReal(0.4f)) yield return s;
        elapsed = (float)clock.Elapsed.TotalSeconds;
        t1 = World.Get<AudioSource>(speaker).Time;
        check(MathF.Abs((t1 - t0) - elapsed * 2) < 0.15f, $"[audio] Pitch 2 plays twice as fast ({t1 - t0:F3} s in {elapsed:F3} s)");
        live = ref World.Get<AudioSource>(speaker);
        live.Pitch = 1.0f;
        live.StereoPan = 0;
        live.LowPass = 0;
        live.HighPass = 0;

        // ---------- 最後まで鳴ると止まる / StartTime ----------
        World.Get<AudioSource>(speaker).Time = length - 0.1f;
        foreach (var s in waitReal(0.4f)) yield return s;
        check(!World.Get<AudioSource>(speaker).IsPlaying && !World.Get<AudioSource>(speaker).IsPaused, "[audio] a sound that reaches its end stops");
        World.Get<AudioSource>(speaker).StartTime = 3.0f;
        World.Get<AudioSource>(speaker).Play();
        yield return 0;
        var started = World.Get<AudioSource>(speaker).Time;
        check(World.Get<AudioSource>(speaker).IsPlaying && started >= 3.0f && started < 3.1f, $"[audio] Play() starts at StartTime ({started:F3} s)");
        World.Get<AudioSource>(speaker).StartTime = 0;

        // ---------- ループの途中から : 最後を越えて最初へ戻り、鳴り続ける ----------
        World.Get<AudioSource>(speaker).Loop = true;
        World.Get<AudioSource>(speaker).Time = length - 0.1f;
        foreach (var s in waitReal(0.4f)) yield return s;
        src = World.Get<AudioSource>(speaker);
        check(src.IsPlaying && src.Time < 1.0f, $"[audio] a looping sound seeked near the end wraps to the start ({src.Time:F3} s)");
        World.Get<AudioSource>(speaker).Loop = false;

        // ---------- PlayOneShot : 重なる / Stop で止まる / 付ける前の AudioSource では鳴らない ----------
        var shooter = World.Get<AudioSource>(speaker);   // コピーから
        shooter.PlayOneShot(sound, 0.5f);
        shooter.PlayOneShot(sound);
        shooter.PlayOneShot(sound);
        yield return 0;
        yield return 0;
        var stats = _app.Engine.Audio.Stats;
        check(stats.OneShots == 3 && _app.Engine.Audio.PlayingCount == 4 && stats.NativeCallsLastFrame == 1,
              $"[audio] PlayOneShot overlaps on the same AudioSource ({stats.OneShots} one-shots, {_app.Engine.Audio.PlayingCount} playing, {stats.NativeCallsLastFrame} call)");
        new AudioSource(sound).PlayOneShot(sound);
        World.Get<AudioSource>(speaker).Stop();
        yield return 0;
        yield return 0;
        stats = _app.Engine.Audio.Stats;
        check(stats.OneShots == 0 && _app.Engine.Audio.PlayingCount == 0 && !World.Get<AudioSource>(speaker).IsPlaying,
              $"[audio] Stop() also stops the one-shots ({stats.OneShots} left, {_app.Engine.Audio.PlayingCount} playing)");
        yield return 0;
        check(_app.Engine.Audio.Stats.NativeCallsLastFrame == 0, "[audio] nothing playing : no C++ call");

        // ---------- エディターの Pause : 音も一時停止し、戻すと続きから ----------
        World.Get<AudioSource>(speaker).Play();
        foreach (var s in waitReal(0.2f)) yield return s;
        var beforePause = World.Get<AudioSource>(speaker).Time;
        _app.TogglePause();
        yield return 0;
        var pausedStats = _app.Engine.Audio.Stats;
        var realPause = Stopwatch.StartNew();
        foreach (var s in waitReal(0.4f)) yield return s;
        var pausedFor = (float)realPause.Elapsed.TotalSeconds;
        _app.TogglePause();
        yield return 0;
        yield return 0;
        var afterPause = World.Get<AudioSource>(speaker).Time;
        check(pausedStats.GamePaused && afterPause - beforePause < 0.1f && pausedFor >= 0.4f,
              $"[audio] the editor Pause pauses the sound ({beforePause:F3} → {afterPause:F3} s after {pausedFor:F2} s paused)");
        check(!_app.Engine.Audio.Stats.GamePaused && World.Get<AudioSource>(speaker).IsPlaying, "[audio] leaving the editor Pause plays again");
        World.Get<AudioSource>(speaker).Stop();
        yield return 0;

        // ---------- カットシーンの音 (v4.0 の約束) ----------
        var cs = new Cutscene(12f, 30);
        cs.AddAudioTrack().AddSection(0, 300, path, 0);   // 10 秒の区間 (音量 0)
        var player = World.CreateEntity("_AudioCutscene");
        World.Add(player, new CutscenePlayer(cs));
        yield return 0;
        yield return 0;
        // 途中から : Seek すると区間の中の位置から鳴る (以前は次に区間に入るまで無音)
        World.Get<CutscenePlayer>(player).Seek(4.0f);
        yield return 0;
        yield return 0;
        var csTime = _app.Engine.CutsceneAudioTime;
        check(_app.Engine.CutsceneStats.Voices == 1 && csTime >= 4.0f && csTime < 4.2f, $"[audio-cutscene] after Seek the sound plays from the middle of the section ({csTime:F3} s)");
        // Pause → 一時停止 (位置が止まる)、Resume → 続きから
        World.Get<CutscenePlayer>(player).Pause();
        yield return 0;
        var csPaused = _app.Engine.CutsceneAudioTime;
        foreach (var s in waitReal(0.3f)) yield return s;
        var csStill = _app.Engine.CutsceneAudioTime;
        check(_app.Engine.CutsceneStats.Voices == 0 && MathF.Abs(csStill - csPaused) < 0.02f && csPaused > 0,
              $"[audio-cutscene] Pause pauses the sound (position {csPaused:F3} → {csStill:F3})");
        World.Get<CutscenePlayer>(player).Resume();
        yield return 0;
        clock.Restart();
        var csResumed = _app.Engine.CutsceneAudioTime;
        foreach (var s in waitReal(0.4f)) yield return s;
        elapsed = (float)clock.Elapsed.TotalSeconds;
        var csAfter = _app.Engine.CutsceneAudioTime;
        check(_app.Engine.CutsceneStats.Voices == 1 && csResumed - csPaused < 0.1f && MathF.Abs((csAfter - csResumed) - elapsed) < 0.1f,
              $"[audio-cutscene] Resume continues from the same position ({csPaused:F3} → {csResumed:F3} → {csAfter:F3})");
        // Speed 2 : 音も 2 倍の速さ
        World.Get<CutscenePlayer>(player).Speed = 2;
        yield return 0;
        clock.Restart();
        var csFast0 = _app.Engine.CutsceneAudioTime;
        foreach (var s in waitReal(0.4f)) yield return s;
        elapsed = (float)clock.Elapsed.TotalSeconds;
        var csFast1 = _app.Engine.CutsceneAudioTime;
        check(MathF.Abs((csFast1 - csFast0) - elapsed * 2) < 0.15f, $"[audio-cutscene] Speed 2 plays the sound twice as fast ({csFast1 - csFast0:F3} s in {elapsed:F3} s)");
        // エディターの Pause でカットシーンの音も止まる
        var csBeforeEditorPause = _app.Engine.CutsceneAudioTime;
        _app.TogglePause();
        foreach (var s in waitReal(0.3f)) yield return s;
        var csInEditorPause = _app.Engine.CutsceneAudioTime;
        _app.TogglePause();
        yield return 0;
        check(csInEditorPause - csBeforeEditorPause < 0.1f, $"[audio-cutscene] the editor Pause also pauses cutscene sounds ({csBeforeEditorPause:F3} → {csInEditorPause:F3})");
        // 区間を出ると止まる (Seek で区間の後へ)
        World.Get<CutscenePlayer>(player).Seek(11.0f);
        yield return 0;
        yield return 0;
        check(_app.Engine.CutsceneStats.Voices == 0 && _app.Engine.CutsceneAudioTime < 0, "[audio-cutscene] leaving the section stops the sound");

        World.DestroyEntity(player);
        World.DestroyEntity(speaker);
        yield return 0;
        _app.TogglePlay();
        yield return 0;
        check(_app.Engine.Audio.Stats is { VoicesPlaying: 0, GamePaused: true }, "[audio] after the editor Stop no voice is playing");
        cleanupAudioTest();
    }

    private IEnumerable<int> audioBench()
    {
        var path = prepareAudioTestSound();
        if (path == null)
        {
            Console.WriteLine("[Test] (audio-bench skipped : no sound device or no wav)");
            yield break;
        }
        var sound = _app.Engine.Assets.LoadSound(path);
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;
        var listener = World.CreateEntity("_AudioBenchListener");
        World.Add(listener, new Transform(Vector3.Zero));
        World.Add(listener, new AudioListener());
        foreach (var (count, playing) in new[] { (1000, 200), (1000, 64), (5000, 0) })
        {
            var list = new List<Entity>();
            for (int i = 0; i < count; i++)
            {
                var e = World.CreateEntity("_AudioBench");
                World.Add(e, new Transform(new Vector3(i % 50, 0, i / 50)));
                World.Add(e, new AudioSource(sound) { PlayOnStart = i < playing, Loop = true, Volume = 0.0f, Spatial = true, MinDistance = 1, MaxDistance = 200 });
                list.Add(e);
            }
            for (int i = 0; i < 30; i++) yield return 0;
            _ = _app.Engine.Audio.Stats;   // 使用率の区切り (この間の平均を最後に読む。続けて読むと間が短くて当てにならない)
            var window = Stopwatch.StartNew();
            var samples = new List<double>();
            for (int i = 0; i < 120; i++)
            {
                // 動かす (3D の距離で音量が毎フレーム変わる = 毎フレーム全部送る)
                if (playing > 0) World.Get<Transform>(listener).Position = new Vector3(MathF.Sin(i * 0.1f) * 5, 0, 0);
                yield return 0;
                samples.Add(_app.Engine.Audio.UpdateMilliseconds);
            }
            var stats = _app.Engine.Audio.Stats;
            var seconds = window.Elapsed.TotalSeconds;
            samples.Sort();
            Console.WriteLine($"[Test] audio-bench {count} sources ({playing} playing) : median {samples[samples.Count / 2]:F3} ms, max {samples[^1]:F3} ms, " +
                              $"sent {stats.VoicesSentLastFrame} voices in {stats.NativeCallsLastFrame} call, real {stats.RealVoices} / virtual {stats.VirtualVoices}, checked {stats.SourcesProcessedLastFrame} sources, " +
                              $"XAudio2 thread {stats.AudioThreadUsage * 100:F2} % of a core over {seconds:F2} s, glitches {stats.Glitches}, latency {stats.LatencyMilliseconds:F1} ms");
            check(_app.Engine.Audio.PlayingCount == playing && stats.NativeCallsLastFrame == (playing > 0 ? 1 : 0),
                  $"[audio-bench] {count} sources, {playing} playing ({_app.Engine.Audio.PlayingCount}), {stats.NativeCallsLastFrame} C++ call per frame");
            foreach (var e in list) World.DestroyEntity(e);
            for (int i = 0; i < 3; i++) yield return 0;
        }

        // v4.4 (SD4) : ミキサーの重さ (64 実ボイス、3D、半分を Music / 半分を SFX)
        var usage = new List<double>();
        foreach (var effects in new[] { false, true })
        {
            var mixer = AudioMixer.CreateDefault();
            Entity zone = Entity.Null;
            if (effects)
            {
                mixer.Find("Music")!.Effects.Add(AudioEffect.Create(AudioEffectType.EQ));
                mixer.Find("SFX")!.Effects.Add(AudioEffect.Create(AudioEffectType.EQ));
                zone = World.CreateEntity("_AudioBenchZone");   // 全部の 3D の音をリバーブへ送る
                World.Add(zone, new Transform(Vector3.Zero));
                World.Add(zone, new AudioReverbZone { Radius = 500.0f });
            }
            else mixer.Find("Reverb")!.Effects.Clear();   // バスだけ (リバーブも無し)
            _app.Engine.Audio.Mixer = mixer;
            var list = new List<Entity>();
            for (int i = 0; i < 64; i++)
            {
                var e = World.CreateEntity("_AudioBench");
                World.Add(e, new Transform(new Vector3(i % 8 * 3, 0, i / 8 * 3)));
                World.Add(e, new AudioSource(sound) { PlayOnStart = true, Loop = true, Volume = 0.0f, Spatial = true, MinDistance = 1, MaxDistance = 200, Output = i % 2 == 0 ? "Music" : "SFX" });
                list.Add(e);
            }
            for (int i = 0; i < 30; i++) yield return 0;
            _ = _app.Engine.Audio.Stats;
            var window = Stopwatch.StartNew();
            var samples = new List<double>();
            for (int i = 0; window.Elapsed.TotalSeconds < 2.0; i++)   // 2 秒 (使用率は短いと揺れる)
            {
                World.Get<Transform>(listener).Position = new Vector3(MathF.Sin(i * 0.01f) * 5, 0, 0);
                yield return 0;
                samples.Add(_app.Engine.Audio.UpdateMilliseconds);
            }
            var stats = _app.Engine.Audio.Stats;
            samples.Sort();
            usage.Add(stats.AudioThreadUsage);
            Console.WriteLine($"[Test] audio-bench mixer {(effects ? "6 buses + Reverb (zone) + 2 EQ" : "6 buses, no effects")} : 64 real 3D voices, {stats.Buses} buses, {stats.BusEffects} effects, " +
                              $"update median {samples[samples.Count / 2]:F3} ms, mixer calls {stats.MixerCallsLastFrame}, routes {stats.RouteCallsLastFrame}, " +
                              $"XAudio2 thread {stats.AudioThreadUsage * 100:F2} % of a core over {window.Elapsed.TotalSeconds:F2} s, glitches {stats.Glitches}");
            check(stats.RealVoices == 64 && stats.Buses == 6 && stats.BusEffects == (effects ? 3 : 0) && (!effects || _app.Engine.Audio.ReverbZone.Weight == 1.0f),
                  $"[audio-bench] mixer bench setup ({stats.RealVoices} real voices, {stats.Buses} buses, {stats.BusEffects} effects)");
            foreach (var e in list) World.DestroyEntity(e);
            if (effects) World.DestroyEntity(zone);
            for (int i = 0; i < 3; i++) yield return 0;
        }
        // 目標は 5 % (7.1ch の出力ではバスが 8 チャンネル。このPCでは 4.7〜5.3 % を行き来する)。6 % を超えたら悪くなったとみて失敗にする
        Console.WriteLine($"[Test] audio-bench mixer goal 5 % : {(usage[1] <= 0.05 ? "met" : "over")} ({usage[1] * 100:F2} %)");
        check(usage[1] <= 0.06, $"[audio-bench] 64 real 3D voices + 6 buses + Reverb + 2 EQ use {usage[1] * 100:F2} % of a core (no effects {usage[0] * 100:F2} %, goal 5 %, fails over 6 %)");
        _app.Engine.Audio.Mixer = null;
        World.DestroyEntity(listener);
        _app.TogglePlay();
        yield return 0;
        cleanupAudioTest();
    }
}
