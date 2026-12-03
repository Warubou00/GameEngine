using System.Numerics;
using System.Reflection;

namespace GameEngine.Editor;

// ==========================================================================
// v4.6 (SD6) の確認 (--editor-test-section cutscene-audio)。音は C:\Windows\Media の wav (無ければ鳴らす所は飛ばす)
//   MasterVolume = 0 で外に音を出さず、ボイスの位置 / 音量 / 周波数の比 / バスのメーターで確かめる
//   - 区間の値 : Offset / FadeIn / FadeOut / 音量の曲線 / Output / Event の JSON と bin (形 4) の往復、形 3 のファイルも読める
//   - 再生 : 区間の途中から (Offset 込み) / Pause / Speed 2 で周波数の比 2 / フェードと曲線の音量 / Output のバス / Event の音 /
//            ずれ直し (カットシーンが実時間より速く進んでも音が付いてくる)
//   - エディター : 確認再生で鳴る / 止めると止まる / スクラブで少し鳴る / Audio を切ると鳴らない / 波形 / Audio Profiler の一覧 /
//                 AudioListener が無い時の警告 / Audio Import Settings (チェックした音だけ、ループ点は残す)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> cutsceneAudio()
    {
        // ---------- 区間の値の往復 (音の装置が無くても) ----------
        var sample = new Cutscene(12f, 30);
        sample.AddAudioTrack().AddSection(15, 240, "Assets/a.wav", 0.8f);
        var full = (CutsceneAudioSection)((CutsceneAudioTrack)sample.Tracks[^1]).Sections[^1];
        full.Offset = 1.25f; full.FadeIn = 0.5f; full.FadeOut = 0.75f; full.Output = "Voice"; full.Event = "Assets/x.soundevent.json";
        full.VolumeCurve.AddKey(0, 1, CutsceneInterpolation.Linear).AddKey(100, 0.25f, CutsceneInterpolation.Linear);
        sample.AddAudioTrack("Plain").AddSection(0, 30, "Assets/b.wav");
        sample.MarkChanged();
        var json = sample.ToJson();
        var fromJson = Cutscene.FromJson(json);
        var j = (CutsceneAudioSection)((CutsceneAudioTrack)fromJson.Tracks[^2]).Sections[0];
        var plainJson = (CutsceneAudioSection)((CutsceneAudioTrack)fromJson.Tracks[^1]).Sections[0];
        check(fromJson.ToJson() == json && j.Offset == 1.25f && j.FadeIn == 0.5f && j.FadeOut == 0.75f && j.Output == "Voice" && j.Event == "Assets/x.soundevent.json" &&
              j.VolumeCurve.Count == 2 && plainJson.IsBasic && !json.Contains("\"offset\": 0") && json.Contains("volumeCurve"),
              "[cutscene-audio] JSON : Offset / FadeIn / FadeOut / Output / Event / volume curve read back (a plain section writes none of them)");
        var bin = sample.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Lossless });
        var fromBin = Cutscene.Decode(bin);
        var b = (CutsceneAudioSection)((CutsceneAudioTrack)fromBin.Tracks[^2]).Sections[0];
        check(fromBin.ToJson() == json && b.Offset == 1.25f && b.VolumeCurve.Count == 2 && b.Event == j.Event && BitConverter.ToUInt16(bin, 8) == 4,
              $"[cutscene-audio] bin : format {BitConverter.ToUInt16(bin, 8)} keeps the new section values (same JSON {fromBin.ToJson() == json})");

        // 形 3 (v4.2〜v4.5) のファイル : 書く形を 3 にして作り、読めるか
        var binaryType = typeof(Cutscene).Assembly.GetType("GameEngine.CutsceneBinary")!;
        var writeVersion = binaryType.GetField("s_writeVersion", BindingFlags.NonPublic | BindingFlags.Static)!;
        var old = new Cutscene(4f, 30);
        old.AddAudioTrack().AddSection(0, 60, "Assets/c.wav", 0.5f);
        var oldSection = (CutsceneAudioSection)((CutsceneAudioTrack)old.Tracks[^1]).Sections[0];
        oldSection.Spatial = true; oldSection.MinDistance = 3; oldSection.MaxDistance = 40;
        old.MarkChanged();
        byte[] v3, v3WithSd6;
        writeVersion.SetValue(null, (ushort)3);
        try
        {
            v3 = old.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Lossless });
            v3WithSd6 = sample.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Lossless });
        }
        finally { writeVersion.SetValue(null, (ushort)4); }
        var fromV3 = Cutscene.Decode(v3);
        var s3 = (CutsceneAudioSection)((CutsceneAudioTrack)fromV3.Tracks[^1]).Sections[0];
        check(BitConverter.ToUInt16(v3, 8) == 3 && BitConverter.ToUInt16(v3WithSd6, 8) == 4 && s3.Spatial && s3.MinDistance == 3 && s3.MaxDistance == 40 && s3.Volume == 0.5f && s3.IsBasic &&
              fromV3.ToJson() == old.ToJson(),
              "[cutscene-audio] a format 3 file (v4.2-v4.5) still reads (Spatial / distances kept, new values at their defaults); sections with new values always write format 4");

        // 音量の倍率 (Volume × フェード × 曲線)
        var g = new CutsceneAudioSection { Start = 0, End = 300, Volume = 0.8f, FadeIn = 1, FadeOut = 2 };
        g.VolumeCurve.AddKey(0, 1, CutsceneInterpolation.Linear).AddKey(300, 0.5f, CutsceneInterpolation.Linear);
        float near(float a, float e) => MathF.Abs(a - e);
        check(near(g.GainAt(15, 30), 0.8f * 0.5f * 0.975f) < 1e-3f && near(g.GainAt(150, 30), 0.8f * 0.75f) < 1e-3f && near(g.GainAt(285, 30), 0.8f * 0.25f * 0.525f) < 1e-3f &&
              g.GainAt(0, 30) == 0 && g.GainAt(300, 30) == 0,
              $"[cutscene-audio] GainAt = Volume x fade in x fade out x curve ({g.GainAt(15, 30):F3} / {g.GainAt(150, 30):F3} / {g.GainAt(285, 30):F3})");

        var path = prepareAudioTestSound();
        if (path == null)
        {
            Console.WriteLine("[Test] (cutscene-audio playback skipped : no sound device or no wav)");
            yield break;
        }
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var audio = _app.Engine.Audio;
        var pathB = $"{AudioTestFolder}/b.wav";
        File.Copy(database.FullPath(path), database.FullPath(pathB), true);
        database.Refresh();
        var masterVolume = audio.MasterVolume;
        audio.MasterVolume = 0.0f;
        var evPath = _app.Project.CreateSoundEvent("_CsEvent", new[] { path, pathB }, AudioTestFolder);
        database.Refresh();
        yield return 0;

        // ---------- 再生 ----------
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;
        _ = audio.GetBusMeter("UI");
        _ = audio.GetBusMeter("SFX");

        // 区間の途中から (Offset 込み) : 区間は 1 秒から、Offset 2 秒 → 3 秒の所は音の 4 秒
        var cs = new Cutscene(12f, 30);
        cs.AddAudioTrack().AddSection(30, 300, path, 1);
        var section = (CutsceneAudioSection)((CutsceneAudioTrack)cs.Tracks[^1]).Sections[0];
        section.Offset = 2;
        var player = World.CreateEntity("_CsAudioPlayer");
        World.Add(player, new CutscenePlayer(cs));
        yield return 0;
        yield return 0;
        World.Get<CutscenePlayer>(player).Seek(3.0f);
        yield return 0;
        yield return 0;
        var midTime = _app.Engine.CutsceneAudioTime;
        check(_app.Engine.CutsceneStats.Voices == 1 && midTime >= 4.0f && midTime < 4.25f,
              $"[cutscene-audio] starting in the middle of a section plays from Offset + the time into the section ({midTime:F3} s, expected 4.0)");

        // Pause / Resume
        World.Get<CutscenePlayer>(player).Pause();
        yield return 0;
        var paused0 = _app.Engine.CutsceneAudioTime;
        foreach (var s in waitReal(0.3f)) yield return s;
        var paused1 = _app.Engine.CutsceneAudioTime;
        World.Get<CutscenePlayer>(player).Resume();
        foreach (var s in waitReal(0.2f)) yield return s;
        var resumed = _app.Engine.CutsceneAudioTime;
        check(MathF.Abs(paused1 - paused0) < 0.02f && resumed > paused1 && resumed - paused1 < 0.35f,
              $"[cutscene-audio] Pause keeps the position ({paused0:F3} → {paused1:F3}) and Resume continues from it ({resumed:F3})");

        // Speed 2 → 周波数の比 2
        World.Get<CutscenePlayer>(player).Speed = 2;
        yield return 0;
        yield return 0;
        var fast = _app.Engine.CutsceneAudioDebug;
        World.Get<CutscenePlayer>(player).Speed = 1;
        yield return 0;
        yield return 0;
        var normal = _app.Engine.CutsceneAudioDebug;
        check(fast.Valid && MathF.Abs(fast.FrequencyRatio - 2) < 0.01f && MathF.Abs(normal.FrequencyRatio - 1) < 0.01f,
              $"[cutscene-audio] Speed 2 plays at pitch 2 ({fast.FrequencyRatio:F3}, back to {normal.FrequencyRatio:F3} at Speed 1)");
        World.DestroyEntity(player);
        yield return 0;

        // フェードと曲線 : FadeIn 1 秒 × 曲線 (0 で 1 → 300 で 0.5)
        var fadeCs = new Cutscene(12f, 30);
        fadeCs.AddAudioTrack().AddSection(0, 300, path, 1);
        var fadeSection = (CutsceneAudioSection)((CutsceneAudioTrack)fadeCs.Tracks[^1]).Sections[0];
        fadeSection.FadeIn = 1;
        fadeSection.VolumeCurve.AddKey(0, 1, CutsceneInterpolation.Linear).AddKey(300, 0.5f, CutsceneInterpolation.Linear);
        fadeSection.Output = "UI";
        player = World.CreateEntity("_CsAudioFade");
        World.Add(player, new CutscenePlayer(fadeCs));
        yield return 0;
        World.Get<CutscenePlayer>(player).Seek(0.5f);
        yield return 0;
        yield return 0;
        var fadeVolume = _app.Engine.CutsceneAudioDebug.Volume;
        var expectedFade = fadeSection.GainAt(fadeCs.FrameRate * World.Get<CutscenePlayer>(player).Time, fadeCs.FrameRate);
        World.Get<CutscenePlayer>(player).Seek(6.0f);
        foreach (var s in waitReal(0.3f)) yield return s;
        var curveVolume = _app.Engine.CutsceneAudioDebug.Volume;
        var expectedCurve = fadeSection.GainAt(fadeCs.FrameRate * World.Get<CutscenePlayer>(player).Time, fadeCs.FrameRate);
        var uiLevel = audio.GetBusMeter("UI").Rms;
        check(MathF.Abs(fadeVolume - expectedFade) < 0.03f && fadeVolume > 0.3f && fadeVolume < 0.7f && MathF.Abs(curveVolume - expectedCurve) < 0.03f && curveVolume < 0.75f && uiLevel > 1e-4f,
              $"[cutscene-audio] the voice volume follows the fade and the curve ({fadeVolume:F3} at ~0.5 s, expected {expectedFade:F3}; {curveVolume:F3} at ~6 s, expected {expectedCurve:F3}); Output plays into the UI bus ({uiLevel:E1})");
        World.DestroyEntity(player);
        yield return 0;

        // Event : イベントで選んだ音と音量の揺らぎ
        if (evPath != null)
        {
            var ev = assets.LoadSoundEvent(evPath);
            ev.VolumeMin = ev.VolumeMax = 0.5f;
            var eventCs = new Cutscene(4f, 30);
            eventCs.AddAudioTrack().AddSection(0, 120, "", 1);
            ((CutsceneAudioSection)((CutsceneAudioTrack)eventCs.Tracks[^1]).Sections[0]).Event = evPath;
            var started = _app.Engine.CutscenePreview.VoicesStarted;
            player = World.CreateEntity("_CsAudioEvent");
            World.Add(player, new CutscenePlayer(eventCs));
            foreach (var s in waitReal(0.2f)) yield return s;
            var evVolume = _app.Engine.CutsceneAudioDebug.Volume;
            check(_app.Engine.CutsceneStats.Voices == 1 && _app.Engine.CutscenePreview.VoicesStarted == started + 1 && MathF.Abs(evVolume - 0.5f) < 0.03f,
                  $"[cutscene-audio] an Event section plays a sound chosen by the sound event, with its volume ({evVolume:F3})");
            World.DestroyEntity(player);
            yield return 0;
        }

        // ずれ直し : 1 フレーム 0.1 秒で進める (実時間より速い) → 音を Seek して付いてくる
        var driftCs = new Cutscene(12f, 30);
        driftCs.AddAudioTrack().AddSection(0, 330, path, 1);
        player = World.CreateEntity("_CsAudioDrift");
        World.Add(player, new CutscenePlayer(driftCs));
        yield return 0;
        yield return 0;
        var corrections = _app.Engine.CutscenePreview.DriftCorrections;
        Time.CaptureDeltaTime = 0.1f;
        for (int i = 0; i < 30; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
        var csTime = World.Get<CutscenePlayer>(player).Time;
        var driftTime = _app.Engine.CutsceneAudioTime;
        var fixedCount = _app.Engine.CutscenePreview.DriftCorrections - corrections;
        check(fixedCount >= 1 && csTime > 2.5f && driftTime > csTime - 0.8f && driftTime < csTime + 0.3f,
              $"[cutscene-audio] drift correction keeps the sound with the cutscene ({fixedCount} seeks; cutscene {csTime:F2} s, sound {driftTime:F2} s)");
        World.DestroyEntity(player);
        yield return 0;

        // Audio Profiler : 鳴っている音の一覧
        var profiler = _app.AudioProfiler;
        profiler.Show = true;
        var sourceEntity = World.CreateEntity("_CsProfiled");
        World.Add(sourceEntity, new Transform(Vector3.Zero));
        World.Add(sourceEntity, new AudioSource { Clip = assets.LoadSound(path), PlayOnStart = true, Loop = true, Volume = 1 });
        var shot = audio.PlayOneShot(assets.LoadSound(pathB));
        foreach (var s in waitReal(0.35f)) yield return s;
        var rows = profiler.Voices.ToList();
        var sourceRow = rows.FirstOrDefault(v => v.Owner == sourceEntity);
        check(profiler.Samples > 0 && profiler.LastRows >= 2 && sourceRow.Kind == AudioVoiceKind.Source && sourceRow.Sound == path && sourceRow.Time > 0.1f &&
              rows.Any(v => v.Kind == AudioVoiceKind.OneShot && v.Sound == pathB && v.Owner.IsNull),
              $"[cutscene-audio] the Audio Profiler lists the playing voices ({rows.Count} : source {sourceRow.Sound} at {sourceRow.Time:F2} s, one-shot {pathB})");
        audio.Stop(shot);
        World.DestroyEntity(sourceEntity);
        profiler.Show = false;
        yield return 0;
        _app.TogglePlay();
        yield return 0;

        // AudioListener が無い時の警告 (新しい再生で 1 回)
        _app.TogglePlay();
        yield return 0;
        var listenerPool = World.GetPool<AudioListener>();
        var disabled = new List<Entity>();
        for (int i = 0; i < listenerPool.Count; i++)
            if (World.IsActive(listenerPool.Entities[i])) disabled.Add(listenerPool.Entities[i]);
        foreach (var e in disabled) World.SetActive(e, false);
        var warnings = audio.ListenerWarnings;
        var spatial = World.CreateEntity("_CsSpatial");
        World.Add(spatial, new Transform(new Vector3(2, 0, 0)));
        World.Add(spatial, new AudioSource { Clip = assets.LoadSound(path), PlayOnStart = true, Loop = true, Spatial = true, Volume = 1 });
        foreach (var s in waitReal(0.2f)) yield return s;
        var warned = audio.ListenerWarnings - warnings;
        var noListener = audio.ListenerCount;
        foreach (var s in waitReal(0.1f)) yield return s;
        check(noListener == 0 && warned == 1 && audio.ListenerWarnings - warnings == 1,
              $"[cutscene-audio] a spatial sound with no active AudioListener warns once ({warned} warning, {noListener} listeners)");
        World.DestroyEntity(spatial);
        foreach (var e in disabled) if (World.IsAlive(e)) World.SetActive(e, true);
        yield return 0;
        _app.TogglePlay();
        yield return 0;

        // ---------- エディター : 確認再生の音 ----------
        Directory.CreateDirectory(database.FullPath(CutsceneTestFolder));
        var csPath = $"{CutsceneTestFolder}/AudioPreview.cutscene.json";
        var previewCs = new Cutscene(csPath) { FrameRate = 30, Length = 330 };
        previewCs.AddAudioTrack().AddSection(0, 330, path, 1);
        assets.SaveCutscene(previewCs);
        database.Refresh();
        yield return 0;
        var editor = _app.CutsceneEditor;
        var preview = _app.Engine.CutscenePreview;
        check(_app.OpenCutscene(csPath) && editor.PreviewAudio && editor.ScrubAudio, "[cutscene-audio] the cutscene window opens with Audio / Scrub on");
        editor.PreviewInScene = true;
        editor.Frame = 30;
        yield return 0;
        yield return 0;
        var silentWhenStopped = preview.VoicesPlaying;
        foreach (var s in waitReal(0.3f)) yield return s;
        editor.Playing = true;
        foreach (var s in waitReal(0.15f)) yield return s;
        var play0 = preview.VoiceTime;
        foreach (var s in waitReal(0.4f)) yield return s;
        var play1 = preview.VoiceTime;
        var playingVoices = preview.VoicesPlaying;
        var playFrame = editor.Frame;
        check(playingVoices == 1 && play0 >= 1.0f && play1 - play0 > 0.3f && play1 - play0 < 0.6f && MathF.Abs(play1 - playFrame / 30f) < 0.25f,
              $"[cutscene-audio] Play in the cutscene window plays the section's sound in the editor ({play0:F2} → {play1:F2} s, window at {playFrame / 30f:F2} s; {silentWhenStopped} while stopped)");
        editor.Playing = false;
        foreach (var s in waitReal(0.25f)) yield return s;
        var stop0 = preview.VoiceTime;
        foreach (var s in waitReal(0.25f)) yield return s;
        var stop1 = preview.VoiceTime;
        check(preview.VoicesPlaying == 0 && MathF.Abs(stop1 - stop0) < 0.02f, $"[cutscene-audio] Pause in the window pauses the sound ({stop0:F3} → {stop1:F3})");

        // スクラブ : 止めて時間を動かすと少しだけ鳴る
        editor.Frame = 150;
        yield return 0;
        yield return 0;
        var scrubPlaying = preview.VoicesPlaying;
        var scrubStart = preview.VoiceTime;
        foreach (var s in waitReal(0.4f)) yield return s;
        var scrub1 = preview.VoiceTime;
        foreach (var s in waitReal(0.2f)) yield return s;
        var scrub2 = preview.VoiceTime;
        check(scrubPlaying == 1 && scrubStart >= 4.95f && scrub1 - 5.0f < 0.3f && MathF.Abs(scrub2 - scrub1) < 0.02f && preview.VoicesPlaying == 0,
              $"[cutscene-audio] scrubbing plays a short piece at the new time and stops ({scrubStart:F3} → {scrub1:F3} → {scrub2:F3})");

        // Audio を切ると鳴らない
        editor.PreviewAudio = false;
        editor.Playing = true;
        foreach (var s in waitReal(0.3f)) yield return s;
        var offVoices = preview.VoicesPlaying;
        var offTime = preview.VoiceTime;
        editor.Playing = false;
        editor.PreviewAudio = true;
        yield return 0;
        check(offVoices == 0 && offTime < 0, $"[cutscene-audio] with Audio off the preview is silent ({offVoices} voices)");

        // 波形
        var built = editor.WaveformsBuilt;
        var wave = editor.WaveformOf(path);
        var again = editor.WaveformOf(path);
        check(wave is { } w && w.Peaks.Length == 2048 && w.Length > 12 && MathF.Abs(w.Peaks.Max() - 1) < 1e-4f && again != null && editor.WaveformsBuilt <= built + 1 && editor.WaveformOf("Assets/none.wav") == null,
              $"[cutscene-audio] the waveform of the section's sound is built once ({wave?.Peaks.Length} columns, {wave?.Length:F1} s, peak {wave?.Peaks.Max():F2})");
        editor.Close();
        for (int i = 0; i < 3; i++) yield return 0;
        check(preview.VoicesPlaying == 0 && preview.VoiceTime < 0, "[cutscene-audio] closing the window stops the preview sound");

        // ---------- Audio Import Settings ----------
        var importFolder = $"{AudioTestFolder}/Import";
        Directory.CreateDirectory(database.FullPath(importFolder));
        foreach (var name in new[] { "a", "b", "c" }) File.Copy(database.FullPath(path), database.FullPath($"{importFolder}/{name}.wav"), true);
        database.Refresh();
        assets.SetSoundImportSettings($"{importFolder}/a.wav", new SoundImportSettings { LoopStart = 1, LoopEnd = 2 });
        var window = _app.AudioImportWindow;
        window.Open(importFolder);
        window.ChangeLoadType = true;
        window.LoadType = SoundLoadType.Decompress;
        window.SetChecked($"{importFolder}/c.wav", false);
        var listed = window.SoundsInFolder().Count;
        yield return 0;
        var written = window.Apply();
        var sa = assets.GetSoundImportSettings($"{importFolder}/a.wav");
        var sb = assets.GetSoundImportSettings($"{importFolder}/b.wav");
        var sc = assets.GetSoundImportSettings($"{importFolder}/c.wav");
        var again2 = window.Apply();
        check(listed == 3 && written == 2 && sa.LoadType == SoundLoadType.Decompress && sa.LoopStart == 1 && sa.LoopEnd == 2 && sb.LoadType == SoundLoadType.Decompress &&
              sc.LoadType == SoundLoadType.Auto && again2 == 0,
              $"[cutscene-audio] Audio Import Settings writes only the checked field to the checked sounds ({written} of {listed}; loop points kept; nothing to write the second time : {again2})");
        window.Show = false;

        // ---------- 後片付け ----------
        audio.MasterVolume = masterVolume;
        Directory.Delete(database.FullPath(CutsceneTestFolder), true);
        if (File.Exists(database.FullPath(CutsceneTestFolder) + ".meta")) File.Delete(database.FullPath(CutsceneTestFolder) + ".meta");
        database.Refresh();
        yield return 0;
        cleanupAudioTest();
    }
}
