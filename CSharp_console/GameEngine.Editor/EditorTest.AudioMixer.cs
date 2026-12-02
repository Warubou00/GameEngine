using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v4.4 (SD4) の確認 (--editor-test-section audio-mixer)。音は C:\Windows\Media の wav (無ければ飛ばす)
//   MasterVolume = 0 (マスタリングボイス) にして、バスのメーター (その手前で測る) だけで確かめる。音は外に出ない
//   - 既定のバス (Master > Music / SFX / Voice / UI / Reverb)。Output が空の音は SFX へ
//   - バスの音量がメーターに出る (メーターは音量の後。Master のメーター ÷ SFX のメーター = Master の音量) / コードの Mute / ミキサーの Mute / Solo
//   - ダッキング : Voice が鳴ると Music が下がり、止まると戻る
//   - スナップショット : TransitionTo で途中の値を通って移る / null で戻る
//   - エフェクトを足す (作り直し) と、鳴っている音はつなぎ直されて鳴り続ける
//   - PauseAll(except) : 残したバスの音だけ進む / ResumeAll
//   - リバーブのゾーン : 中に入るとリバーブのバスに音が来る / 外ではリバーブのバスの音量 0
//   - 何も変わらなければミキサーの C++ の呼び出しはダッキングのメーターの 1 回だけ、つなぎ直しは 0 回
//   - .mixer.json : 作る / 読む / 書く (JSON が同じ) / Audio Mixer の窓を開いて描く
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> audioMixer()
    {
        var path = prepareAudioTestSound();
        if (path == null)
        {
            Console.WriteLine("[Test] (audio-mixer section skipped : no sound device or no wav)");
            yield break;
        }
        var audio = _app.Engine.Audio;
        var sound = _app.Engine.Assets.LoadSound(path);
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;

        // ---------- .mixer.json : 作る / 読む / 書く ----------
        var source = AudioMixer.CreateDefault();
        source.Ducking.Add(new AudioDucking());       // Voice → Music -8 dB
        var quiet = AudioSnapshot.Capture(source, "Quiet");
        quiet.Find("Music")!.VolumeDb = -20.0f;
        source.Snapshots.Add(quiet);
        source.ReverbZoneBus = "Reverb";
        var mixerPath = _app.Project.CreateAudioMixer("_TestMixer", source, AudioTestFolder);
        check(mixerPath != null && mixerPath.EndsWith(AudioMixer.Extension), $"[audio-mixer] Create > Audio Mixer writes a .mixer.json ({mixerPath})");
        if (mixerPath == null) yield break;
        var mixer = _app.Engine.Assets.LoadAudioMixer(mixerPath);
        check(mixer.ToJson() == source.ToJson() && mixer.Buses.Count == 6 && mixer.Snapshots.Count == 1 && mixer.Ducking.Count == 1,
              "[audio-mixer] the .mixer.json reads back the same buses / snapshot / ducking");
        audio.Mixer = mixer;
        var masterVolume = audio.MasterVolume;
        audio.MasterVolume = 0.0f;   // 外に音を出さない (マスタリングボイスで 0。バスのメーターはその手前)
        yield return 0;
        yield return 0;
        check(audio.Stats.Buses == 6 && audio.Stats.BusEffects == 1, $"[audio-mixer] 6 buses with 1 effect are made in C++ ({audio.Stats.Buses} buses, {audio.Stats.BusEffects} effects)");

        // ---------- 既定の出力 (Output が空 = SFX) とバスの音量 ----------
        var listener = World.CreateEntity("_MixerListener");
        World.Add(listener, new Transform(Vector3.Zero));
        World.Add(listener, new AudioListener());
        var sfx = World.CreateEntity("_MixerSfx");
        World.Add(sfx, new AudioSource(sound) { PlayOnStart = true, Loop = true, Volume = 1.0f });
        yield return 0;
        _ = audio.GetBusMeter("SFX");      // メーターをつける (次のフレームから値が出る)
        _ = audio.GetBusMeter("Master");
        _ = audio.GetBusMeter("Music");
        _ = audio.GetBusMeter("Reverb");
        foreach (var s in waitReal(0.3f)) yield return s;
        var sfxLevel = audio.GetBusMeter("SFX");
        check(sfxLevel.Rms > 1e-4f && audio.GetBusMeter("Music").Rms < 1e-5f,
              $"[audio-mixer] an AudioSource with an empty Output plays into SFX (SFX {sfxLevel.RmsDb:F1} dB, Music {audio.GetBusMeter("Music").RmsDb:F1} dB)");

        // メーターは音量を掛けた後 (フェーダーの後)。Master のメーター ÷ SFX のメーター = Master の音量 (同じ音が通るので、時間で変わっても比は同じ)
        IEnumerable<int> ratio(List<float> into)
        {
            into.Clear();
            for (int i = 0; i < 40 && into.Count < 10; i++)
            {
                yield return 0;
                var meters = audio.GetBusMeters();
                var input = meters.FirstOrDefault(m => m.Bus == "SFX").Rms;
                var output = meters.FirstOrDefault(m => m.Bus == "Master").Rms;
                if (input > 1e-4f) into.Add(output / input);
            }
        }
        var ratios = new List<float>();
        foreach (var s in ratio(ratios)) yield return s;
        var full = ratios.Count > 0 ? ratios.Average() : -1;
        audio.SetBusVolume("Master", 0.5f);
        foreach (var s in waitReal(0.15f)) yield return s;
        foreach (var s in ratio(ratios)) yield return s;
        var half = ratios.Count > 0 ? ratios.Average() : -1;
        check(MathF.Abs(full - 1.0f) < 0.08f && MathF.Abs(half - 0.5f) < 0.06f,
              $"[audio-mixer] the bus volume shows on the meter (Master / SFX = {full:F3} at 1, {half:F3} at SetBusVolume(\"Master\", 0.5))");
        audio.SetBusVolume("Master", 1.0f);

        // ---------- Mute (コード) / Mute (ミキサー) / Solo ----------
        audio.SetBusMute("SFX", true);
        foreach (var s in waitReal(0.15f)) yield return s;
        var muted = audio.GetBusMeters();
        check(audio.GetBusMute("SFX") && muted.First(m => m.Bus == "SFX").Volume == 0 && muted.First(m => m.Bus == "Master").Rms < 1e-5f && muted.First(m => m.Bus == "SFX").Rms < 1e-5f,
              $"[audio-mixer] SetBusMute silences the bus (Master {muted.First(m => m.Bus == "Master").RmsDb:F1} dB)");
        audio.SetBusMute("SFX", false);
        mixer.Find("SFX")!.Mute = true;
        mixer.Changed();
        foreach (var s in waitReal(0.15f)) yield return s;
        check(audio.GetBusMeter("Master").Rms < 1e-5f, "[audio-mixer] the mixer's Mute silences the bus");
        mixer.Find("SFX")!.Mute = false;
        mixer.Changed();

        var music = World.CreateEntity("_MixerMusic");
        World.Add(music, new AudioSource(sound) { PlayOnStart = true, Loop = true, Volume = 1.0f, Output = "Music" });
        foreach (var s in waitReal(0.2f)) yield return s;
        mixer.Find("Music")!.Solo = true;
        mixer.Changed();
        foreach (var s in waitReal(0.15f)) yield return s;
        var solo = audio.GetBusMeters();
        check(solo.First(m => m.Bus == "SFX").Volume == 0 && solo.First(m => m.Bus == "Music").Volume > 0.99f && solo.First(m => m.Bus == "Master").Volume > 0.99f &&
              solo.First(m => m.Bus == "Music").Rms > 1e-4f && solo.First(m => m.Bus == "SFX").Rms < 1e-5f,
              $"[audio-mixer] Solo on Music silences SFX (Music and its parent Master stay : {string.Join(", ", solo.Select(m => $"{m.Bus} {m.Volume:F2} {m.RmsDb:F0} dB"))})");
        mixer.Find("Music")!.Solo = false;
        mixer.Changed();
        yield return 0;
        check(audio.GetBusMeter("SFX").Volume > 0.99f, "[audio-mixer] turning Solo off brings SFX back");

        // ---------- ダッキング : Voice が鳴ると Music が下がり、止まると戻る ----------
        var voice = World.CreateEntity("_MixerVoice");
        World.Add(voice, new AudioSource(sound) { PlayOnStart = true, Loop = true, Volume = 1.0f, Output = "Voice" });
        var deepest = 0.0f;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 0.5)
        {
            yield return 0;
            deepest = MathF.Min(deepest, audio.GetBusDuckDb("Music"));
        }
        var duckedVolume = audio.GetBusMeter("Music").Volume;
        check(deepest <= -7.9f && duckedVolume < 0.45f,
              $"[audio-mixer] ducking lowers Music while Voice plays ({deepest:F1} dB, Music volume {duckedVolume:F3})");
        World.Get<AudioSource>(voice).Stop();
        foreach (var s in waitReal(0.25f)) yield return s;
        var recovering = audio.GetBusDuckDb("Music");
        foreach (var s in waitReal(0.6f)) yield return s;
        check(recovering > -7.9f && recovering < 0.0f && audio.GetBusDuckDb("Music") == 0.0f,
              $"[audio-mixer] Music recovers over the Release time after Voice stops ({recovering:F1} dB after 0.25 s, {audio.GetBusDuckDb("Music"):F1} dB after 0.85 s)");

        // ---------- スナップショット ----------
        check(audio.TransitionTo("Quiet", 0.5f) && audio.CurrentSnapshot == "Quiet" && !audio.TransitionTo("NoSuchSnapshot"), "[audio-mixer] TransitionTo finds snapshots by name");
        foreach (var s in waitReal(0.25f)) yield return s;
        var middle = audio.GetBusMeter("Music").Volume;
        foreach (var s in waitReal(0.4f)) yield return s;
        var end = audio.GetBusMeter("Music").Volume;
        check(middle > 0.15f && middle < 0.9f && MathF.Abs(end - 0.1f) < 0.005f,
              $"[audio-mixer] a snapshot transition passes through the middle (Music {middle:F3} at 0.25 s, {end:F3} at the end; -20 dB = 0.100)");
        audio.TransitionTo(null);
        yield return 0;
        check(audio.CurrentSnapshot == null && audio.GetBusMeter("Music").Volume > 0.99f, "[audio-mixer] TransitionTo(null) goes back to the mixer values");

        // ---------- エフェクトを足す (バスを作り直す) : 鳴っている音はつなぎ直される ----------
        var routes = audio.Stats.RouteCallsLastFrame;
        mixer.Find("Music")!.Effects.Add(AudioEffect.Create(AudioEffectType.EQ));
        mixer.Find("SFX")!.Effects.Add(AudioEffect.Create(AudioEffectType.LowPass));
        mixer.Changed();
        yield return 0;
        var rebuildRoutes = audio.Stats.RouteCallsLastFrame;
        foreach (var s in waitReal(0.25f)) yield return s;
        check(audio.Stats.BusEffects == 3 && rebuildRoutes >= 2 && World.Get<AudioSource>(music).IsPlaying && audio.GetBusMeter("Music").Rms > 1e-4f && audio.GetBusMeter("SFX").Rms > 1e-4f,
              $"[audio-mixer] adding effects rebuilds the buses and the playing voices are routed again ({rebuildRoutes} routes, {audio.Stats.BusEffects} effects)");

        // ---------- 何も変わらない時の呼び出し ----------
        yield return 0;
        yield return 0;
        var steady = audio.Stats;
        check(steady.MixerCallsLastFrame <= 1 && steady.RouteCallsLastFrame == 0,
              $"[audio-mixer] nothing changes : {steady.MixerCallsLastFrame} mixer C++ call (ducking meter), {steady.RouteCallsLastFrame} routes");

        // ---------- PauseAll(except) / ResumeAll ----------
        audio.PauseAll("Music");
        yield return 0;
        var sfxPaused = World.Get<AudioSource>(sfx).Time;
        var musicPaused = World.Get<AudioSource>(music).Time;
        foreach (var s in waitReal(0.3f)) yield return s;
        var sfxStill = World.Get<AudioSource>(sfx).Time;
        var musicMoved = World.Get<AudioSource>(music).Time;
        check(audio.IsPausedAll && MathF.Abs(sfxStill - sfxPaused) < 0.03f && musicMoved - musicPaused > 0.2f,
              $"[audio-mixer] PauseAll(\"Music\") pauses SFX ({sfxPaused:F3} → {sfxStill:F3}) and keeps Music ({musicPaused:F3} → {musicMoved:F3})");
        audio.ResumeAll();
        yield return 0;
        var sfxResumed = World.Get<AudioSource>(sfx).Time;
        foreach (var s in waitReal(0.3f)) yield return s;
        check(!audio.IsPausedAll && World.Get<AudioSource>(sfx).Time - sfxResumed > 0.2f && MathF.Abs(sfxResumed - sfxStill) < 0.1f,
              $"[audio-mixer] ResumeAll continues SFX from the same position ({sfxStill:F3} → {sfxResumed:F3} → {World.Get<AudioSource>(sfx).Time:F3})");

        // ---------- リバーブのゾーン ----------
        World.Get<AudioSource>(music).Stop();
        var spatial = World.CreateEntity("_MixerSpatial");
        World.Add(spatial, new Transform(new Vector3(2, 0, 0)));
        World.Add(spatial, new AudioSource(sound) { PlayOnStart = true, Loop = true, Volume = 1.0f, Spatial = true, MinDistance = 1, MaxDistance = 50, ReverbSend = 1.0f });
        foreach (var s in waitReal(0.2f)) yield return s;
        check(audio.GetBusMeter("Reverb").Rms < 1e-5f && !audio.ReverbZone.Present, "[audio-mixer] without a zone nothing is sent to the Reverb bus");
        var zone = World.CreateEntity("_MixerZone");
        World.Add(zone, new Transform(Vector3.Zero));
        World.Add(zone, new AudioReverbZone { Radius = 5.0f, BlendDistance = 2.0f, Preset = ReverbPreset.Hangar });
        foreach (var s in waitReal(0.3f)) yield return s;
        var inside = audio.GetBusMeter("Reverb");
        var zoneState = audio.ReverbZone;
        check(zoneState is { Present: true, Preset: ReverbPreset.Hangar } && zoneState.Weight == 1.0f && inside.Rms > 1e-4f && inside.Volume > 0.99f,
              $"[audio-mixer] inside a zone the 3D sound is sent to the Reverb bus ({zoneState.Preset}, weight {zoneState.Weight:F2}, Reverb {inside.RmsDb:F1} dB)");
        World.Get<Transform>(listener).Position = new Vector3(6, 0, 0);   // 境目 (半径 5 + 混ぜる幅 2 の中ほど)
        World.Get<Transform>(spatial).Position = new Vector3(8, 0, 0);
        foreach (var s in waitReal(0.1f)) yield return s;
        var blend = audio.ReverbZone.Weight;
        World.Get<Transform>(listener).Position = new Vector3(20, 0, 0);   // 外
        World.Get<Transform>(spatial).Position = new Vector3(22, 0, 0);
        foreach (var s in waitReal(0.1f)) yield return s;
        var outside = audio.GetBusMeter("Reverb");
        check(MathF.Abs(blend - 0.5f) < 0.05f && audio.ReverbZone.Weight == 0.0f && outside.Volume == 0.0f,
              $"[audio-mixer] the zone blends at its edge (weight {blend:F2}) and the Reverb bus is silent outside (volume {outside.Volume:F2})");

        // ---------- Audio Mixer の窓 ----------
        _app.AudioMixerWindow.Open(mixerPath);
        for (int i = 0; i < 5; i++) yield return 0;
        check(_app.AudioMixerWindow.Show, "[audio-mixer] the Audio Mixer window opens a .mixer.json and draws");
        _app.AudioMixerWindow.Show = false;

        // ---------- 書く : 値を変えて保存し、読み直す ----------
        foreach (var e in new[] { sfx, music, voice, spatial, zone, listener }) World.DestroyEntity(e);
        yield return 0;
        check(_app.Engine.Assets.IsAudioMixerModified(mixer), "[audio-mixer] values changed while playing are not written to the file by themselves");
        audio.Mixer = null;   // 止めた時に「残すか」を聞かれないように、先に既定のミキサーへ戻す
        audio.MasterVolume = masterVolume;
        _app.TogglePlay();
        yield return 0;
        mixer.Find("UI")!.VolumeDb = -6.0f;
        _app.Engine.Assets.SaveAudioMixer(mixer);
        var json = mixer.ToJson();
        var reread = AudioMixer.FromJson(File.ReadAllText(_app.Database.FullPath(mixerPath)));
        check(reread.ToJson() == json && reread.Find("UI")!.VolumeDb == -6.0f && !_app.Engine.Assets.IsAudioMixerModified(mixer),
              "[audio-mixer] SaveAudioMixer writes the changed values");
        yield return 0;
        check(audio.Mixer.Path == null && audio.Mixer.Buses.Count == 6, "[audio-mixer] Mixer = null goes back to the default buses");
        cleanupAudioTest();
    }
}
