using System.Security.Cryptography;

namespace GameEngine.Editor;

// ==========================================================================
// v5.0 (SD7) の確認 (--editor-test-section audio-samples) : 音の見本 (Assets > Create Audio Samples)
//   1. 書く : 音 / 音のイベント / ミキサー / シーン / スクリプト。もう一度書いても同じバイト列 (決まった乱数)
//   2. 再生 (MasterVolume = 0) : UseMixer で見本のミキサー / 昼の BGM / 足音 / 夜の BGM へクロスフェード / 洞窟のリバーブ /
//      声でダッキング / 一時停止のメニュー (スナップショット + PauseAll) と戻る / Stop でプロジェクトのミキサーに戻る
//   3. 書き出す : 長い音 (噴水 / BGM) は ADPCM で小さくなり、書き出したゲームでも AudioDemo が動く
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> audioSamples()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        _app.CloseToolWindowsForTest();
        var written = AudioSamples.Write(database, assets);
        string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database.FullPath(path))));
        var hashes = written.Where(p => p.StartsWith("Assets/") && !p.EndsWith(".scene.json")).ToDictionary(p => p, hash);   // シーンは物の Id が毎回変わる
        var again = AudioSamples.Write(database, assets);
        yield return 0;
        var same = hashes.All(kv => hash(kv.Key) == kv.Value);
        var scriptFile = Path.Combine(database.ProjectRoot, AudioSamples.Script);
        check(written.Count(p => p.EndsWith(".wav")) == 10 && database.Find(AudioSamples.FootstepsPath)?.Kind == AssetKind.SoundEvent &&
              database.Find(AudioSamples.MixerPath)?.Kind == AssetKind.AudioMixer && database.Find(AudioSamples.ScenePath)?.Kind == AssetKind.Scene &&
              database.Find(AudioSamples.MusicDayPath)?.Kind == AssetKind.Sound && File.Exists(scriptFile) && File.ReadAllText(scriptFile) == AudioSamples.ScriptText && same,
              $"[audio-samples] samples written ({written.Count} files : 10 sounds / 4 sound events / mixer / scene, the script is in Scripts); sounds / events / mixer are the same bytes when written again ({same})");
        var footsteps = assets.LoadSoundEvent(AudioSamples.FootstepsPath);
        var mixerAsset = assets.LoadAudioMixer(AudioSamples.MixerPath);
        check(footsteps is { Mode: SoundEventMode.Random, AvoidRepeat: 1, Entries.Count: 4 } && mixerAsset.Ducking is [{ Trigger: "Voice", Target: "Music" }] &&
              mixerAsset.FindSnapshot("Paused") != null && mixerAsset.Find("Music")!.Effects is [{ Type: AudioEffectType.LowPass }],
              "[audio-samples] Footsteps (Random of 4, AvoidRepeat 1) and the mixer (Voice ducks Music, snapshot Paused, LowPass on Music)");

        if (!_app.Engine.Audio.Available)
        {
            Console.WriteLine("[Test] (audio-samples playback skipped : no sound device)");
            yield break;
        }
        var day = assets.LoadSound(AudioSamples.MusicDayPath);
        var fountainSound = assets.LoadSound(AudioSamples.FountainPath);
        check(MathF.Abs(day.Length - 16) < 0.01f && day.Channels == 2 && MathF.Abs(fountainSound.Length - 12) < 0.01f && fountainSound.Channels == 1,
              $"[audio-samples] the music is a 16 s stereo loop, the fountain a 12 s mono loop ({day.Length:F2} s x {day.Channels}, {fountainSound.Length:F2} s x {fountainSound.Channels})");

        _app.OpenScene(database.FullPath(AudioSamples.ScenePath));
        yield return 0;
        var demoType = gameType("AudioDemo");
        var director = findByName("Director");
        var water = findByName("Fountain Water");
        var zoneEntity = findByName("Cave Reverb");
        check(World.IsAlive(director) && World.GetPool(demoType).Has(director.Id) && World.Get<AudioSource>(water) is { Spatial: true, Loop: true, PlayOnStart: true } &&
              World.Get<AudioReverbZone>(zoneEntity).Preset == ReverbPreset.Cave && World.Has<AudioListener>(findByName("Main Camera")),
              "[audio-samples] the scene loads (Director with AudioDemo, the 3D fountain, the cave's reverb zone, the listener on the camera)");
        object demoValue(string name)
        {
            var boxed = World.GetPool(demoType).GetBoxed(findByName("Director").Id);
            return boxed.GetType().GetField(name)!.GetValue(boxed)!;
        }
        void setDemo(string name, object value)
        {
            var d = findByName("Director");
            var pool = World.GetPool(demoType);
            var boxed = pool.GetBoxed(d.Id);
            boxed.GetType().GetField(name)!.SetValue(boxed, value);
            pool.SetBoxed(d, boxed);
        }

        var audio = _app.Engine.Audio;
        var masterVolume = audio.MasterVolume;
        audio.MasterVolume = 0;
        var projectMixer = audio.Mixer;
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;
        _ = audio.GetBusMeter("Music");
        _ = audio.GetBusMeter("SFX");
        foreach (var s in waitReal(1.2f)) yield return s;
        var usesDemoMixer = ReferenceEquals(Audio.Mixer, assets.LoadAudioMixer(AudioSamples.MixerPath));
        var firstMusic = audio.MusicInstance;
        var musicLevel = audio.GetBusMeter("Music").Rms;
        var steps = (int)demoValue("Steps");
        var fountainPlaying = World.Get<AudioSource>(findByName("Fountain Water")).IsPlaying;
        check(usesDemoMixer && firstMusic != 0 && musicLevel > 1e-4f && steps >= 1 && fountainPlaying && !(bool)demoValue("Night"),
              $"[audio-samples] playing : the sample mixer (Audio.UseMixer), the day music ({musicLevel:E1} on Music), {steps} footsteps, the fountain loop");

        // 10 s : 夜の BGM へクロスフェード
        setDemo("TourTime", 9.6f);
        foreach (var s in waitReal(1.0f)) yield return s;
        var night = (bool)demoValue("Night");
        var crossing = audio.MusicInstance != firstMusic && audio.GetInstanceVolume(audio.MusicInstance) is > 0.1f and < 0.9f && audio.IsPlaying(firstMusic);
        check(night && crossing && (int)demoValue("MusicSwitches") == 2,
              $"[audio-samples] 10 s : the night music cross-fades in ({audio.GetInstanceVolume(audio.MusicInstance):F2}, the day music still fading out)");

        // 15 s : 洞窟の中 (リバーブ) / 16 s : 声でダッキング
        setDemo("TourTime", 15.2f);
        foreach (var s in waitReal(0.5f)) yield return s;
        var zone = audio.ReverbZone;
        var drips = (int)demoValue("DripsPlayed");
        foreach (var s in waitReal(0.8f)) yield return s;
        var duck = audio.GetBusDuckDb("Music");
        check(zone is { Present: true, Preset: ReverbPreset.Cave, Weight: > 0.5f } && drips >= 1, $"[audio-samples] 15 s : inside the cave the Cave reverb is on (weight {zone.Weight:F2}), {drips} drips so far");
        check((int)demoValue("VoicesPlayed") == 1 && duck < -3, $"[audio-samples] 16 s : the voice line ducks the music ({duck:F1} dB)");

        // 28.5 s : 一時停止のメニュー → 30.5 s で戻る
        setDemo("TourTime", 28.2f);
        foreach (var s in waitReal(0.7f)) yield return s;
        var menu = (bool)demoValue("MenuOpen");
        var snapshot = Audio.CurrentSnapshot;
        var paused = Audio.IsPausedAll;
        var fountain0 = World.Get<AudioSource>(findByName("Fountain Water")).Time;   // PauseAll はバスで止める (AudioSource.IsPaused は変わらない) → 位置が進まない
        var musicDuringMenu = audio.GetBusMeter("Music").Rms;
        foreach (var s in waitReal(0.5f)) yield return s;
        var fountain1 = World.Get<AudioSource>(findByName("Fountain Water")).Time;
        var fountainPaused = MathF.Abs(fountain1 - fountain0) < 0.05f;
        foreach (var s in waitReal(1.7f)) yield return s;
        check(menu && snapshot == "Paused" && paused && fountainPaused && musicDuringMenu > 1e-5f,
              $"[audio-samples] 28.5 s : the pause menu moves to the Paused snapshot and pauses everything but UI / Music (menu {menu}, snapshot {snapshot}, paused {paused}, fountain {fountain0:F2} -> {fountain1:F2} s, music {musicDuringMenu:E1})");
        check(!(bool)demoValue("MenuOpen") && !Audio.IsPausedAll && Audio.CurrentSnapshot == null && (int)demoValue("PauseToggles") == 2,
              "[audio-samples] 30.5 s : the menu closes, back to the mixer values and everything plays again");

        _app.TogglePlay();
        yield return 0;
        check(ReferenceEquals(audio.Mixer, projectMixer) && !ReferenceEquals(audio.Mixer, mixerAsset), "[audio-samples] after Stop the project's mixer is used again (Audio.UseMixer lasts one play)");
        audio.MasterVolume = masterVolume;

        // ---------- 書き出す : PCM → ADPCM の大きさ / 書き出したゲームでも動く ----------
        var buildFolder = Path.Combine(Path.GetTempPath(), "ge_audio_build");
        if (Directory.Exists(buildFolder)) Directory.Delete(buildFolder, true);
        var settings = new BuildSettings
        {
            ProductName = "Audio Demo", Width = 640, Height = 360, VSync = false, OutputFolder = buildFolder, IncludeDotnet = false,
            Scenes = { AudioSamples.ScenePath },
        };
        var builder = _app.BuildWindow.Builder;
        var buildTask = Task.Run(() => builder.Build(settings, builder.CollectAssets(settings)));
        while (!buildTask.IsCompleted) yield return 0;
        var build = buildTask.Result;
        var ratio = build.SoundBuiltBytes / (double)Math.Max(1, build.SoundOriginalBytes);
        check(build.Ok && build.SoundCount == 10 && build.SoundConverted == 3 && ratio < 0.45,
              $"[audio-samples] export : {build.SoundCount} sounds, {build.SoundConverted} long ones to ADPCM, {build.SoundOriginalBytes / 1024} KB -> {build.SoundBuiltBytes / 1024} KB ({ratio * 100:F0} %)");
        foreach (var line in build.SoundLines) Console.WriteLine($"[Test] audio-samples build : {line}");
        if (build.Ok)
        {
            var playerLog = Path.Combine(buildFolder, "audio_demo.log");
            var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(build.ExePath, $"--frames 90 --log \"{playerLog}\"") { UseShellExecute = false });
            var runTask = Task.Run(() => run!.WaitForExit(60000));
            while (!runTask.IsCompleted) yield return 0;
            var logText = File.Exists(playerLog) ? File.ReadAllText(playerLog) : "";
            check(logText.Contains("[AudioDemo] ready") && logText.Contains("[AudioDemo] music day") && logText.Contains("90 frames done") && !logText.Contains("Exception"),
                  "[audio-samples] the exported game plays the demo (AudioDemo ready, the day music)");
        }
        _app.OpenScene(database.FullPath("Assets/Scenes/showcase.scene.json"));
        yield return 0;
    }
}
