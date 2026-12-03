using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v4.5 (SD5) の確認 (--editor-test-section audio-event)。音は C:\Windows\Media の wav (無ければ鳴らす所は飛ばす)
//   MasterVolume = 0 (マスタリングボイス) で外に音を出さず、インスタンスの音量 / バスのメーター / 実ボイスの数で確かめる
//   - .soundevent.json : 読む / 書く (JSON が同じ) / AssetKind
//   - 選び方 : Random の重み 1 / 2 / 7 の偏り (10000 回) / AvoidRepeat (続けて同じ物を選ばない) / Sequence / Switch (SetParameter)
//   - 鳴らす : Layer は全部いっしょに / MaxInstances (None / Oldest / Quietest) / Cooldown / Delay と Output のバス / FadeIn /
//              BGM のクロスフェード (2 つのインスタンスの音量が入れ替わり、前の物は消える) / AudioSource.Event の Play / Stop (FadeOut) /
//              位置を付けた PlayOneShot (3D)
//   - エディター : Create > Sound Event / Inspector で変えて書く・元に戻す / 試聴 / Hierarchy へ落とすと AudioSource (Event) の物
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> audioEvent()
    {
        // ---------- .soundevent.json の形 (音の装置が無くても) ----------
        var sample = new SoundEvent
        {
            Mode = SoundEventMode.Switch, Parameter = "Surface", VolumeMin = 0.8f, VolumeMax = 1.0f, PitchMin = 0.9f, PitchMax = 1.1f, Output = "UI",
            Loop = true, Priority = 10, MaxInstances = 3, Steal = SoundEventSteal.Quietest, Cooldown = 0.1f, FadeIn = 0.2f, FadeOut = 0.3f,
            MinDistance = 2, MaxDistance = 30, Rolloff = AudioRolloff.Linear,
        };
        sample.Entries.Add(new SoundEventEntry { Sound = "Assets/a.wav", Weight = 2, Volume = 0.5f, Pitch = 1.2f, Delay = 0.1f, SwitchValue = 1 });
        sample.Entries.Add(new SoundEventEntry { Sound = "Assets/b.wav" });
        var json = sample.ToJson();
        var back = SoundEvent.FromJson(json);
        check(back.ToJson() == json && back.Mode == SoundEventMode.Switch && back.Entries.Count == 2 && back.Entries[0].Delay == 0.1f && back.Steal == SoundEventSteal.Quietest &&
              AssetDatabase.KindOf("Assets/x/Step.soundevent.json") == AssetKind.SoundEvent && json.Contains("\r\n"),
              "[audio-event] a .soundevent.json reads back the same values and is a SoundEvent asset");

        // ---------- 選び方 ----------
        SoundEvent picker(SoundEventMode mode, params float[] weights)
        {
            var ev = new SoundEvent { Mode = mode, AvoidRepeat = 0 };
            for (int i = 0; i < weights.Length; i++) ev.Entries.Add(new SoundEventEntry { Sound = $"Assets/{i}.wav", Weight = weights[i], SwitchValue = i });
            ev.SetRandomSeed(1234);
            return ev;
        }
        var random = picker(SoundEventMode.Random, 1, 2, 7);
        var counts = new int[3];
        for (int i = 0; i < 10000; i++) counts[random.Choose()[0]]++;
        check(MathF.Abs(counts[0] / 10000.0f - 0.1f) < 0.015f && MathF.Abs(counts[1] / 10000.0f - 0.2f) < 0.02f && MathF.Abs(counts[2] / 10000.0f - 0.7f) < 0.02f,
              $"[audio-event] Random follows the weights 1 / 2 / 7 ({counts[0]} / {counts[1]} / {counts[2]} of 10000)");
        var avoid = picker(SoundEventMode.Random, 1, 1, 1);
        avoid.AvoidRepeat = 1;
        var repeats = 0;
        var seen = new int[3];
        var last = -1;
        for (int i = 0; i < 3000; i++)
        {
            var pick = avoid.Choose()[0];
            if (pick == last) repeats++;
            seen[pick]++;
            last = pick;
        }
        avoid.AvoidRepeat = 2;
        var cycleBroken = 0;
        int a1 = -1, a2 = -1;
        for (int i = 0; i < 300; i++)
        {
            var pick = avoid.Choose()[0];
            if (pick == a1 || pick == a2) cycleBroken++;
            a2 = a1;
            a1 = pick;
        }
        var heavy = picker(SoundEventMode.Random, 100, 1);
        heavy.AvoidRepeat = 1;
        var alternate = 0;
        for (int i = 0, prev = -1; i < 200; i++) { var p = heavy.Choose()[0]; if (p != prev) alternate++; prev = p; }
        check(repeats == 0 && seen.All(c => c > 800) && cycleBroken == 0 && alternate == 200,
              $"[audio-event] AvoidRepeat never picks the last sounds again (repeats {repeats}, {string.Join(" / ", seen)} of 3000; AvoidRepeat 2 breaks {cycleBroken}; weights 100 / 1 still alternate {alternate} / 200)");
        var sequence = picker(SoundEventMode.Sequence, 1, 1, 1);
        var order = string.Join("", Enumerable.Range(0, 7).Select(_ => sequence.Choose()[0]));
        var layer = picker(SoundEventMode.Layer, 1, 1, 1);
        var sw = picker(SoundEventMode.Switch, 1, 1, 1);
        check(order == "0120120" && layer.Choose().Length == 3 && sw.Choose(1.2f)[0] == 1 && sw.Choose(-5)[0] == 0 && sw.Choose(9)[0] == 2 && picker(SoundEventMode.Single, 1, 1).Choose().SequenceEqual(new[] { 0 }),
              $"[audio-event] Sequence goes in order ({order}), Layer picks all, Switch picks the nearest value, Single the first");
        var variation = picker(SoundEventMode.Single, 1);
        variation.VolumeMin = 0.5f; variation.VolumeMax = 0.7f; variation.PitchMin = 0.9f; variation.PitchMax = 1.2f;
        var rolls = Enumerable.Range(0, 500).Select(_ => variation.RollVariation()).ToList();
        check(rolls.All(r => r.Volume >= 0.5f && r.Volume <= 0.7f && r.Pitch >= 0.9f && r.Pitch <= 1.2f) && rolls.Max(r => r.Volume) - rolls.Min(r => r.Volume) > 0.15f,
              $"[audio-event] the volume / pitch variation stays between min and max ({rolls.Min(r => r.Volume):F2}-{rolls.Max(r => r.Volume):F2}, {rolls.Min(r => r.Pitch):F2}-{rolls.Max(r => r.Pitch):F2})");

        var path = prepareAudioTestSound();
        if (path == null)
        {
            Console.WriteLine("[Test] (audio-event playback skipped : no sound device or no wav)");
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

        // ---------- エディター : 作る / Inspector / 落とす ----------
        var evPath = _app.Project.CreateSoundEvent("_TestStep", new[] { path, pathB }, AudioTestFolder);
        check(evPath != null && evPath.EndsWith(SoundEvent.Extension) && database.Find(evPath)?.Kind == AssetKind.SoundEvent,
              $"[audio-event] Create > Sound Event writes a .soundevent.json ({evPath})");
        if (evPath == null) yield break;
        var step = assets.LoadSoundEvent(evPath);
        check(step.Entries.Count == 2 && step.Mode == SoundEventMode.Random && ReferenceEquals(assets.LoadSoundEvent(evPath), step), "[audio-event] the created event has the two sounds and loads as one instance");
        _app.Project.Select(database.Find(evPath));
        for (int i = 0; i < 3; i++) yield return 0;
        var before = File.ReadAllText(database.FullPath(evPath));
        var edited = _app.Inspector.EditingSoundEventPath == evPath && _app.Inspector.EditSoundEventForTest(ev => ev.Cooldown = 0.25f);
        for (int i = 0; i < 3; i++) yield return 0;
        var after = File.ReadAllText(database.FullPath(evPath));
        check(edited && after != before && after.Contains("0.25"), "[audio-event] the Sound Event Inspector draws and saves edits to the file");
        _app.Undo();
        for (int i = 0; i < 3; i++) yield return 0;
        check(File.ReadAllText(database.FullPath(evPath)) == before && step.Cooldown == 0.0f, "[audio-event] Undo restores the sound event (file and the loaded instance)");
        var previewed = _app.Inspector.PreviewSoundEvent(step);
        yield return 0;
        check(previewed >= 0 && SoundPreview.IsPlaying, $"[audio-event] the Inspector's Play previews one of the sounds (#{previewed + 1})");
        SoundPreview.Stop();
        _app.Project.Select(null);
        yield return 0;
        var dropped = _app.CreateSoundEventSource(database.Find(evPath)!, new Vector3(1, 2, 3), Entity.Null);
        var droppedOk = World.IsAlive(dropped) && World.Has<AudioSource>(dropped) && ReferenceEquals(World.Get<AudioSource>(dropped).Event, step) &&
                        World.Get<EntityInfo>(dropped).Name == "_TestStep" && SceneSerializer.Save(World, new[] { dropped }).Contains(evPath);
        _app.Undo();
        yield return 0;
        check(droppedOk && !World.IsAlive(dropped), "[audio-event] dropping a .soundevent.json makes an AudioSource with the Event (saved by path, undoable)");

        // ---------- 鳴らす ----------
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;
        var listener = World.CreateEntity("_EventListener");
        World.Add(listener, new Transform(Vector3.Zero));
        World.Add(listener, new AudioListener());
        _ = audio.GetBusMeter("SFX");
        _ = audio.GetBusMeter("UI");
        _ = audio.GetBusMeter("Music");
        foreach (var s in waitReal(0.1f)) yield return s;
        var baseVoices = audio.RealVoices;

        SoundEvent make(SoundEventMode mode, params string[] sounds)
        {
            var ev = assets.Bind(new SoundEvent { Mode = mode, AvoidRepeat = 0 });
            foreach (var sound in sounds) ev.Entries.Add(new SoundEventEntry { Sound = sound });
            return ev;
        }

        // Layer : 1 つのインスタンスで全部の音
        var layered = make(SoundEventMode.Layer, path, pathB);
        var layerId = audio.PlayOneShot(layered);
        for (int i = 0; i < 4; i++) yield return 0;
        var layerVoices = audio.RealVoices - baseVoices;
        check(layerId != 0 && audio.IsPlaying(layerId) && layerVoices == 2 && audio.InstanceCount(layered) == 1,
              $"[audio-event] Layer plays all its sounds together as one instance ({layerVoices} voices)");
        audio.Stop(layerId);
        for (int i = 0; i < 3; i++) yield return 0;
        check(!audio.IsPlaying(layerId) && audio.RealVoices == baseVoices, "[audio-event] Audio.Stop(instance) stops every sound of the instance");

        // MaxInstances
        var limited = make(SoundEventMode.Single, path);
        limited.MaxInstances = 2;
        limited.Steal = SoundEventSteal.None;
        var n1 = audio.PlayOneShot(limited);
        var n2 = audio.PlayOneShot(limited);
        var n3 = audio.PlayOneShot(limited);
        check(n1 != 0 && n2 != 0 && n3 == 0 && audio.InstanceCount(limited) == 2, $"[audio-event] MaxInstances 2 + Steal None refuses the third ({n1}, {n2}, {n3})");
        limited.Steal = SoundEventSteal.Oldest;
        var n4 = audio.PlayOneShot(limited);
        check(n4 != 0 && audio.InstancesOf(limited).SequenceEqual(new[] { n2, n4 }), $"[audio-event] Steal Oldest stops the oldest ({string.Join(", ", audio.InstancesOf(limited))})");
        foreach (var id in audio.InstancesOf(limited)) audio.Stop(id);
        yield return 0;
        limited.Steal = SoundEventSteal.Quietest;
        var loud = audio.PlayOneShot(limited, 1.0f);
        var quiet = audio.PlayOneShot(limited, 0.2f);
        for (int i = 0; i < 4; i++) yield return 0;
        var n5 = audio.PlayOneShot(limited, 1.0f);
        check(n5 != 0 && audio.InstancesOf(limited).SequenceEqual(new[] { loud, n5 }), $"[audio-event] Steal Quietest stops the quietest ({string.Join(", ", audio.InstancesOf(limited))}; quiet was {quiet})");
        foreach (var id in audio.InstancesOf(limited)) audio.Stop(id);

        // Cooldown
        var cool = make(SoundEventMode.Single, path);
        cool.Cooldown = 0.3f;
        var c1 = audio.PlayOneShot(cool);
        yield return 0;
        var c2 = audio.PlayOneShot(cool);
        foreach (var s in waitReal(0.4f)) yield return s;
        var c3 = audio.PlayOneShot(cool);
        check(c1 != 0 && c2 == 0 && c3 != 0, $"[audio-event] Cooldown 0.3 s ignores a request right after ({c1}, {c2}) and plays after 0.4 s ({c3})");
        audio.Stop(c1); audio.Stop(c3);

        // Delay と Output のバス
        var delayed = make(SoundEventMode.Single, path);
        delayed.Entries[0].Delay = 0.4f;
        delayed.Output = "UI";
        foreach (var s in waitReal(0.1f)) yield return s;
        var d1 = audio.PlayOneShot(delayed);
        foreach (var s in waitReal(0.15f)) yield return s;
        var uiWaiting = audio.GetBusMeter("UI").Rms;
        var waiting = audio.IsPlaying(d1);
        foreach (var s in waitReal(0.45f)) yield return s;
        var uiPlaying = audio.GetBusMeter("UI").Rms;
        check(waiting && uiWaiting < 1e-5f && uiPlaying > 1e-4f,
              $"[audio-event] Delay 0.4 s waits before playing, into the event's Output bus (UI {uiWaiting:E1} while waiting, {uiPlaying:E1} after)");
        audio.Stop(d1);

        // FadeIn
        var fading = make(SoundEventMode.Single, path);
        fading.FadeIn = 0.5f;
        var f1 = audio.PlayOneShot(fading);
        foreach (var s in waitReal(0.25f)) yield return s;
        var halfway = audio.GetInstanceVolume(f1);
        foreach (var s in waitReal(0.45f)) yield return s;
        var full = audio.GetInstanceVolume(f1);
        check(halfway > 0.2f && halfway < 0.8f && full == 1.0f, $"[audio-event] FadeIn 0.5 s raises the volume ({halfway:F2} at 0.25 s, {full:F2} at 0.7 s)");
        audio.Stop(f1);

        // BGM のクロスフェード
        var musicA = make(SoundEventMode.Single, path);
        var musicB = make(SoundEventMode.Single, pathB);
        var m1 = audio.PlayMusic(musicA, 0.0f);
        foreach (var s in waitReal(0.2f)) yield return s;
        var musicMeter = audio.GetBusMeter("Music").Rms;
        var m1Full = audio.GetInstanceVolume(m1);
        var m2 = audio.PlayMusic(musicB, 0.6f);
        var same = audio.PlayMusic(musicB, 0.6f);
        foreach (var s in waitReal(0.3f)) yield return s;
        var oldMid = audio.GetInstanceVolume(m1);
        var newMid = audio.GetInstanceVolume(m2);
        foreach (var s in waitReal(0.5f)) yield return s;
        var oldEnd = audio.IsPlaying(m1);
        var newEnd = audio.GetInstanceVolume(m2);
        check(m1 != 0 && m1Full == 1.0f && musicMeter > 1e-4f && same == m2 && oldMid > 0.2f && oldMid < 0.8f && newMid > 0.2f && newMid < 0.8f &&
              MathF.Abs(oldMid + newMid - 1.0f) < 0.15f && !oldEnd && newEnd == 1.0f && audio.MusicInstance == m2,
              $"[audio-event] PlayMusic crossfades : the two volumes swap ({m1Full:F2}/0 → {oldMid:F2}/{newMid:F2} → gone/{newEnd:F2}), the old one is removed, Music bus {musicMeter:E1}");
        audio.StopMusic(0.2f);
        foreach (var s in waitReal(0.4f)) yield return s;
        check(!audio.IsPlaying(m2) && audio.MusicInstance == 0, "[audio-event] StopMusic fades out and stops the music");

        // AudioSource.Event : Play / Stop (FadeOut)
        var looping = make(SoundEventMode.Random, path, pathB);
        looping.Loop = true;
        looping.FadeOut = 0.4f;
        var sourceEntity = World.CreateEntity("_EventSource");
        World.Add(sourceEntity, new Transform(Vector3.Zero));
        World.Add(sourceEntity, new AudioSource { Event = looping, PlayOnStart = true, Volume = 1.0f });
        foreach (var s in waitReal(0.2f)) yield return s;
        var sourcePlaying = World.Get<AudioSource>(sourceEntity).IsPlaying && audio.InstanceCount(looping) == 1;
        World.Get<AudioSource>(sourceEntity).Play();   // もう一度 : 前の物は止めて新しく
        foreach (var s in waitReal(0.6f)) yield return s;
        var replaced = audio.InstanceCount(looping) == 1;
        var sourceId = audio.InstancesOf(looping).FirstOrDefault();
        World.Get<AudioSource>(sourceEntity).Stop();
        foreach (var s in waitReal(0.2f)) yield return s;
        var stopping = World.Get<AudioSource>(sourceEntity).IsPlaying;
        var stoppingVolume = audio.GetInstanceVolume(sourceId);
        foreach (var s in waitReal(0.4f)) yield return s;
        check(sourcePlaying && replaced && stopping && stoppingVolume > 0.2f && stoppingVolume < 0.8f && !World.Get<AudioSource>(sourceEntity).IsPlaying,
              $"[audio-event] AudioSource.Event plays with Play / PlayOnStart and Stop fades out with FadeOut ({stoppingVolume:F2} at 0.2 s of 0.4 s)");
        World.Get<AudioSource>(sourceEntity).PlayOneShot(limited);
        yield return 0;
        check(audio.InstanceCount(limited) == 1, "[audio-event] AudioSource.PlayOneShot(SoundEvent) plays the event");
        World.DestroyEntity(sourceEntity);
        for (int i = 0; i < 3; i++) yield return 0;
        check(audio.InstanceCount(limited) == 0, "[audio-event] the owner's event sounds stop when the object is destroyed");

        // 位置を付けた PlayOneShot (3D)
        var sound = assets.LoadSound(path);
        var near = audio.PlayOneShot(sound, new Vector3(1, 0, 0));
        foreach (var s in waitReal(0.25f)) yield return s;
        var nearLevel = audio.GetBusMeter("SFX").Rms;
        audio.Stop(near);
        var far = audio.PlayOneShot(sound, new Vector3(500, 0, 0));
        foreach (var s in waitReal(0.25f)) yield return s;
        var farLevel = audio.GetBusMeter("SFX").Rms;
        audio.Stop(far);
        check(near != 0 && far != 0 && nearLevel > 1e-4f && farLevel < nearLevel * 0.1f,
              $"[audio-event] Audio.PlayOneShot(sound, position) is 3D (SFX {nearLevel:E1} at 1 m, {farLevel:E1} at 500 m)");

        // パラメーター
        audio.SetParameter("Surface", 2);
        var surface = make(SoundEventMode.Switch, path, pathB, path);
        for (int i = 0; i < 3; i++) surface.Entries[i].SwitchValue = i;
        surface.Parameter = "surface";
        check(audio.GetParameter("SURFACE") == 2 && surface.Choose(audio.GetParameter(surface.Parameter))[0] == 2 && Audio.GetParameter("Surface") == 2,
              "[audio-event] SetParameter chooses the Switch sound (names ignore case)");

        // ---------- 後片付け ----------
        World.DestroyEntity(listener);
        audio.MasterVolume = masterVolume;
        _app.TogglePlay();
        yield return 0;
        cleanupAudioTest();
    }
}
