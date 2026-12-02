using System.Diagnostics;

namespace GameEngine.Editor;

// ==========================================================================
// v4.3 (SD3) の確認 (--editor-test-section audio-formats / audio-stream / vorbis-bench)
//   音はテストの中で作る (サイン波 + ノイズ。PCM の wav / 自前のエンコーダーの MS-ADPCM / テスト用の Vorbis エンコーダーの OGG)。音量 0 で鳴らす
//   audio-formats : 同じ音の PCM / ADPCM / OGG (ステレオ、モノラル、残り 0 / 1 / 2) を読み、長さが合う / 解凍した波形の差が小さい / 波形 /
//                   読み方 3 つでメモリの大きさが変わる / 試聴で鳴る (ADPCM 512 サンプルのブロックを XAudio2 が受け付ける) / メモリの Seek < 1 ms /
//                   壊れたファイル (途中で切れた / CRC が合わない / ゴミ / 空 / fmt が変) で落ちない / .meta の設定が表示名を変えても残る /
//                   Build Game の形 (Auto : 長い WAV だけ ADPCM、ForceMono、OGG はそのまま)
//   audio-stream  : 14 秒の OGG (LOOPSTART / LOOPLENGTH) と 12 秒の WAV (smpl) を Stream で鳴らす : 実際の時間どおりに進む / Seek (< 30 ms) /
//                   ループ点で戻る / 最後で止まる / 16 本同時に鳴らして欠け 0・ストリームのスレッド < 1 コアの 3 %・1 本 < 200 KB
//   vorbis-bench  : 20 秒のステレオの OGG の全部の解凍の速さ (目安 100 倍以上) / 波形を作る時間
// ==========================================================================
internal sealed partial class EditorTest
{
    private const int FormatRate = 44100;

    // テストの音 : 440 Hz + 3.1 kHz (左)、660 Hz (右) と 0.1 秒ごとのノイズ。右は 1.0〜1.5 秒が無音 (floor を使わないチャンネル)
    private static float[] testTone(int channels, int rate, double seconds, int seed = 1)
    {
        var frames = (int)(rate * seconds);
        var x = new float[frames * channels];
        var random = new Random(seed);
        for (int i = 0; i < frames; i++)
        {
            var t = (double)i / rate;
            var fade = Math.Min(1.0, t * 4);
            var burst = (i / (rate / 10)) % 7 == 3 ? (random.NextDouble() * 2 - 1) * 0.3 : 0.0;
            x[i * channels] = (float)(fade * (0.4 * Math.Sin(2 * Math.PI * 440 * t) + 0.15 * Math.Sin(2 * Math.PI * 3100 * t)) + burst);
            if (channels == 2) x[i * channels + 1] = t > 1.0 && t < 1.5 ? 0 : (float)(0.35 * Math.Sin(2 * Math.PI * 660 * t + 0.3) + 0.5 * burst);
        }
        return x;
    }

    private static AdpcmEncoder.WavData toWav(float[] samples, int channels, int rate, long loopStart = 0, long loopEnd = 0)
    {
        var shorts = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++) shorts[i] = (short)Math.Clamp((int)MathF.Round(samples[i] * 32767.0f), short.MinValue, short.MaxValue);
        return new AdpcmEncoder.WavData { Samples = shorts, Channels = channels, SampleRate = rate, BitsPerSample = 16, LoopStart = loopStart, LoopEnd = loopEnd };
    }

    // 相対の差 (差の二乗和 / 元の二乗和 の平方根)
    private static double relativeError(float[] a, float[] reference)
    {
        double e = 0, s = 0;
        var n = Math.Min(a.Length, reference.Length);
        for (int i = 0; i < n; i++) { var d = a[i] - reference[i]; e += d * d; s += reference[i] * (double)reference[i]; }
        return s > 0 ? Math.Sqrt(e / s) : 0;
    }

    private string writeTestFile(string name, byte[] bytes)
    {
        var database = _app.Database;
        Directory.CreateDirectory(database.FullPath(AudioTestFolder));
        var path = $"{AudioTestFolder}/{name}";
        File.WriteAllBytes(database.FullPath(path), bytes);
        return path;
    }

    // 試聴 (音量 0) で鳴らして、実際の時間どおりに進むか
    private IEnumerable<int> previewAdvances(Sound sound, string label)
    {
        SoundPreview.Volume = 0.0f;
        var ok = SoundPreview.Play(sound);
        var clock = Stopwatch.StartNew();
        foreach (var s in waitReal(0.35f)) yield return s;
        var time = SoundPreview.Time;
        var elapsed = (float)clock.Elapsed.TotalSeconds;
        var playing = SoundPreview.IsPlaying;
        check(ok && playing && MathF.Abs(time - elapsed) < 0.12f, $"[audio-formats] {label} plays in the preview while editing ({time:F3} s in {elapsed:F3} s{(ok && playing ? "" : $", play {ok}, playing {playing}")})");
        SoundPreview.Stop();
    }

    private IEnumerable<int> audioFormats()
    {
        if (!_app.Engine.Audio.Available)
        {
            Console.WriteLine("[Test] (audio-formats skipped : no sound device)");
            yield break;
        }
        var assets = _app.Engine.Assets;
        var database = _app.Database;
        const double Seconds = 3.0;
        var tone = testTone(2, FormatRate, Seconds);
        var frames = tone.Length / 2;
        var wav = toWav(tone, 2, FormatRate);
        var pcmPath   = writeTestFile("tone_pcm.wav", AdpcmEncoder.WritePcm16(wav));
        var adpcmPath = writeTestFile("tone_adpcm.wav", AdpcmEncoder.EncodeAdpcm(wav));
        var encodeClock = Stopwatch.StartNew();
        var oggPath   = writeTestFile("tone.ogg", VorbisTestEncoder.Encode(tone, 2, FormatRate));
        var encodeMs = encodeClock.Elapsed.TotalMilliseconds;
        var monoTone = testTone(1, 22050, 2.0, 7);
        var monoWav = toWav(monoTone, 1, 22050);
        var monoPcmPath   = writeTestFile("mono_pcm.wav", AdpcmEncoder.WritePcm16(monoWav));
        var monoAdpcmPath = writeTestFile("mono_adpcm.wav", AdpcmEncoder.EncodeAdpcm(monoWav));
        var monoOgg0Path  = writeTestFile("mono_r0.ogg", VorbisTestEncoder.Encode(monoTone, 1, 22050, new VorbisTestEncoder.Options { ResidueType = 0 }));
        var monoOgg1Path  = writeTestFile("mono_r1.ogg", VorbisTestEncoder.Encode(monoTone, 1, 22050));
        var stereoR1Path  = writeTestFile("tone_r1_nocoupling.ogg", VorbisTestEncoder.Encode(tone, 2, FormatRate, new VorbisTestEncoder.Options { ResidueType = 1, Coupling = false }));
        database.Refresh();
        // Project の見張り (書いたファイルを 0.3 秒後に読み直す。読み直すと鳴っている音は止まる) が済むまで待つ
        foreach (var s in waitReal(0.7f)) yield return s;
        Console.WriteLine($"[Test] audio-formats : PCM {new FileInfo(database.FullPath(pcmPath)).Length} / ADPCM {new FileInfo(database.FullPath(adpcmPath)).Length} / " +
                          $"OGG {new FileInfo(database.FullPath(oggPath)).Length} bytes (test encoder {encodeMs:F0} ms)");
        check(database.Find(oggPath)?.Kind == AssetKind.Sound, "[audio-formats] .ogg is a Sound asset");

        // ---------- 読む : 情報 / 長さ ----------
        var pcm = assets.LoadSound(pcmPath);
        var adpcm = assets.LoadSound(adpcmPath);
        var ogg = assets.LoadSound(oggPath);
        check(pcm.Info is { Codec: SoundCodec.Pcm, Channels: 2, SampleRate: FormatRate, BitsPerSample: 16, LoadType: SoundLoadType.Decompress } && pcm.Info.LengthFrames == frames,
              $"[audio-formats] PCM : {pcm.Info} ({pcm.Info.LengthFrames} frames)");
        check(adpcm.Info is { Codec: SoundCodec.Adpcm, Channels: 2, SampleRate: FormatRate } && adpcm.Info.LengthFrames == frames,
              $"[audio-formats] MS-ADPCM : {adpcm.Info} ({adpcm.Info.LengthFrames} frames, the same length)");
        check(ogg.Info is { Codec: SoundCodec.Vorbis, Channels: 2, SampleRate: FormatRate } && ogg.Info.LengthFrames == frames && MathF.Abs(ogg.Length - (float)Seconds) < 0.001f,
              $"[audio-formats] Ogg Vorbis : {ogg.Info} ({ogg.Info.LengthFrames} frames, the same length)");
        check(pcm.Channels == 2 && pcm.SampleRate == FormatRate && pcm.LoopEnd == 0, "[audio-formats] Sound.Channels / SampleRate / LoopEnd");

        // ---------- 解凍した波形の差 ----------
        var pcmData = assets.DecodeSound(pcm);
        var adpcmData = assets.DecodeSound(adpcm);
        var oggData = assets.DecodeSound(ogg);
        var pcmError = relativeError(pcmData, tone);
        var adpcmError = relativeError(adpcmData, pcmData);
        var oggError = relativeError(oggData, pcmData);
        check(pcmData.Length == tone.Length && pcmError < 0.001, $"[audio-formats] PCM decodes to the source ({pcmError:E2})");
        check(adpcmData.Length == pcmData.Length && adpcmError < 0.1, $"[audio-formats] MS-ADPCM is close to PCM (relative error {adpcmError:F4})");
        check(oggData.Length == pcmData.Length && oggError < 0.08, $"[audio-formats] Ogg Vorbis is close to PCM (relative error {oggError:F4})");
        var r1Error = relativeError(assets.DecodeSound(assets.LoadSound(stereoR1Path)), pcmData);
        check(r1Error < 0.08, $"[audio-formats] Ogg Vorbis residue 1 without coupling is close to PCM ({r1Error:F4})");
        var monoPcm = assets.DecodeSound(assets.LoadSound(monoPcmPath));
        var monoAdpcm = assets.LoadSound(monoAdpcmPath);
        var mono0 = assets.LoadSound(monoOgg0Path);
        var mono1 = assets.LoadSound(monoOgg1Path);
        var monoErrors = (relativeError(assets.DecodeSound(monoAdpcm), monoPcm), relativeError(assets.DecodeSound(mono0), monoPcm), relativeError(assets.DecodeSound(mono1), monoPcm));
        check(mono0.Info is { Channels: 1, SampleRate: 22050 } && mono0.Info.LengthFrames == monoTone.Length && monoAdpcm.Info.LengthFrames == monoTone.Length &&
              monoErrors.Item1 < 0.1 && monoErrors.Item2 < 0.08 && monoErrors.Item3 < 0.08,
              $"[audio-formats] mono 22.05 kHz : ADPCM {monoErrors.Item1:F4} / Ogg residue 0 {monoErrors.Item2:F4} / residue 1 {monoErrors.Item3:F4}");

        // ---------- 波形 (エディター) ----------
        var wavePcm = assets.GetSoundWaveform(pcm, 256, out var pcmChannels);
        var waveOgg = assets.GetSoundWaveform(ogg, 256, out var oggChannels);
        var waveDiff = 0.0f;
        for (int i = 0; i < Math.Min(wavePcm.Length, waveOgg.Length); i++) waveDiff = MathF.Max(waveDiff, MathF.Abs(wavePcm[i] - waveOgg[i]));
        check(pcmChannels == 2 && oggChannels == 2 && wavePcm.Length == 2 * 256 * 2 && waveDiff < 0.1f && wavePcm.Max() > 0.4f,
              $"[audio-formats] waveform : 2 channels × 256 columns, PCM and Ogg differ by {waveDiff:F3} at most");
        // 右の 1.0〜1.5 秒は無音
        var silentColumn = (int)(1.25 / Seconds * 256);
        check(MathF.Abs(waveOgg[(256 + silentColumn) * 2]) < 0.01f && MathF.Abs(waveOgg[(256 + silentColumn) * 2 + 1]) < 0.01f, "[audio-formats] the silent part of the right channel is silent in the waveform");

        // ---------- 読み方 3 つ ----------
        var sizes = new Dictionary<SoundLoadType, long>();
        foreach (var type in new[] { SoundLoadType.Compressed, SoundLoadType.Stream, SoundLoadType.Decompress })
        {
            check(assets.SetSoundImportSettings(oggPath, new SoundImportSettings { LoadType = type }), $"[audio-formats] import settings written ({type})");
            ogg = assets.LoadSound(oggPath);
            sizes[type] = ogg.Info.MemoryBytes;
            check(ogg.Info.LoadType == type && ogg.Info.LengthFrames == frames, $"[audio-formats] Ogg loaded as {type} ({ogg.Info.MemoryBytes} bytes in memory)");
            foreach (var s in previewAdvances(ogg, $"Ogg ({type})")) yield return s;
        }
        var oggFile = new FileInfo(database.FullPath(oggPath)).Length;
        check(sizes[SoundLoadType.Decompress] >= frames * 4 && sizes[SoundLoadType.Compressed] >= oggFile && sizes[SoundLoadType.Compressed] < frames * 4 &&
              sizes[SoundLoadType.Stream] < oggFile / 2,
              $"[audio-formats] memory : Decompress {sizes[SoundLoadType.Decompress]} / Compressed {sizes[SoundLoadType.Compressed]} / Stream {sizes[SoundLoadType.Stream]} bytes (file {oggFile})");
        assets.SetSoundImportSettings(adpcmPath, new SoundImportSettings { LoadType = SoundLoadType.Compressed });
        adpcm = assets.LoadSound(adpcmPath);
        check(adpcm.Info.LoadType == SoundLoadType.Compressed && adpcm.Info.MemoryBytes < frames * 4 / 3, $"[audio-formats] MS-ADPCM kept compressed in memory ({adpcm.Info.MemoryBytes} bytes)");
        foreach (var s in previewAdvances(adpcm, "MS-ADPCM (Compressed, 512 samples per block)")) yield return s;
        foreach (var s in previewAdvances(assets.LoadSound(monoAdpcmPath), "mono MS-ADPCM (Decompress)")) yield return s;
        foreach (var s in previewAdvances(pcm, "PCM")) yield return s;

        // ---------- Seek (メモリ) : 1 ms より短い ----------
        foreach (var (sound, label) in new[] { (pcm, "PCM"), (adpcm, "ADPCM (Compressed)"), (assets.LoadSound(oggPath), "Ogg (Decompress)") })
        {
            SoundPreview.Volume = 0.0f;
            SoundPreview.Play(sound);
            var random = new Random(3);
            var worst = 0.0;
            var total = 0.0;
            for (int i = 0; i < 20; i++)
            {
                var clock = Stopwatch.StartNew();
                SoundPreview.Seek((float)(random.NextDouble() * (Seconds - 0.5)));
                var ms = clock.Elapsed.TotalMilliseconds;
                worst = Math.Max(worst, ms);
                total += ms;
            }
            yield return 0;
            check(worst < 1.0, $"[audio-formats] seek in memory ({label}) : average {total / 20:F3} ms, worst {worst:F3} ms");
            SoundPreview.Stop();
        }

        // ---------- 壊れたファイル ----------
        var oggBytes = File.ReadAllBytes(database.FullPath(oggPath));
        var truncated = writeTestFile("broken_truncated.ogg", oggBytes.AsSpan(0, oggBytes.Length * 6 / 10).ToArray());
        var crc = (byte[])oggBytes.Clone();
        crc[crc.Length / 2] ^= 0x5A;
        var crcPath = writeTestFile("broken_crc.ogg", crc);
        var garbage = new byte[5000];
        new Random(5).NextBytes(garbage);
        "OggS"u8.CopyTo(garbage);
        var garbagePath = writeTestFile("broken_garbage.ogg", garbage);
        var headerOnly = writeTestFile("broken_headers.ogg", oggBytes.AsSpan(0, 200).ToArray());
        var emptyPath = writeTestFile("broken_empty.wav", Array.Empty<byte>());
        var badFmt = AdpcmEncoder.WritePcm16(toWav(tone.AsSpan(0, 2000).ToArray(), 2, FormatRate));
        badFmt[22] = 0;   // チャンネル 0
        var badFmtPath = writeTestFile("broken_fmt.wav", badFmt);
        var adpcmBytes = File.ReadAllBytes(database.FullPath(adpcmPath));
        adpcmBytes[20 + 18] = 0x10;   // samples per block が blockAlign と合わない
        var badAdpcmPath = writeTestFile("broken_adpcm.wav", adpcmBytes);
        database.Refresh();
        foreach (var (path, mayLoad) in new[] { (truncated, true), (crcPath, true), (garbagePath, false), (headerOnly, false), (emptyPath, false), (badFmtPath, false), (badAdpcmPath, false) })
        {
            string result;
            var loaded = false;
            try
            {
                var broken = assets.LoadSound(path);
                var data = assets.DecodeSound(broken);
                loaded = true;
                result = $"loaded {broken.Info.LengthFrames} frames ({broken.Length:F2} s), decoded {data.Length / Math.Max(1, broken.Channels)} frames";
                check(mayLoad && broken.Info.LengthFrames < frames && data.Length / Math.Max(1, broken.Channels) == (int)broken.Info.LengthFrames,
                      $"[audio-formats] broken {Path.GetFileName(path)} : {result}");
            }
            catch (FileNotFoundException ex)
            {
                result = ex.Message;
                check(!loaded, $"[audio-formats] broken {Path.GetFileName(path)} does not crash : {result}");
            }
        }

        // ---------- .meta の設定は表示名を変えても残る ----------
        assets.SetSoundImportSettings(oggPath, new SoundImportSettings { LoadType = SoundLoadType.Stream, LoopStart = 0.5, LoopEnd = 2.5, BuildFormat = SoundBuildFormat.Original });
        database.SetDisplayName(oggPath, "Test Tone");
        var kept = assets.GetSoundImportSettings(oggPath);
        database.SetDisplayName(oggPath, null);
        var keptAgain = assets.GetSoundImportSettings(oggPath);
        ogg = assets.LoadSound(oggPath);
        check(kept is { LoadType: SoundLoadType.Stream, LoopStart: 0.5, LoopEnd: 2.5, BuildFormat: SoundBuildFormat.Original } && keptAgain.SameAs(kept) &&
              File.ReadAllText(database.FullPath(oggPath) + ".meta").Contains("\"guid\""),
              $"[audio-formats] the \"audio\" settings in .meta survive a display name change ({kept})");
        check(ogg.Info.LoopStartFrame == FormatRate / 2 && ogg.Info.LoopEndFrame == FormatRate * 5 / 2 && MathF.Abs(ogg.LoopStart - 0.5f) < 0.001f,
              $"[audio-formats] loop points from the import settings ({ogg.Info.LoopStartFrame} - {ogg.Info.LoopEndFrame})");
        assets.SetSoundImportSettings(oggPath, new SoundImportSettings());
        check(!File.ReadAllText(database.FullPath(oggPath) + ".meta").Contains("\"audio\""), "[audio-formats] default settings remove \"audio\" from .meta");

        // ---------- Build Game の形 ----------
        var shortWav = File.ReadAllBytes(database.FullPath(pcmPath));
        var longTone = testTone(2, FormatRate, 12.0, 9);
        var longWav = AdpcmEncoder.WritePcm16(toWav(longTone, 2, FormatRate, FormatRate * 2, FormatRate * 10));
        var auto = new SoundImportSettings();
        var shortResult = AdpcmEncoder.ConvertForBuild("a.wav", shortWav, auto, out var shortDesc, out _);
        var longResult = AdpcmEncoder.ConvertForBuild("b.wav", longWav, auto, out var longDesc, out _);
        var monoResult = AdpcmEncoder.ConvertForBuild("c.wav", shortWav, new SoundImportSettings { ForceMono = true }, out var monoDesc, out _);
        var adpcmAll = AdpcmEncoder.ConvertForBuild("d.wav", shortWav, new SoundImportSettings { BuildFormat = SoundBuildFormat.Adpcm }, out _, out _);
        var original = AdpcmEncoder.ConvertForBuild("e.wav", longWav, new SoundImportSettings { BuildFormat = SoundBuildFormat.Original }, out _, out _);
        var oggResult = AdpcmEncoder.ConvertForBuild("f.ogg", oggBytes, new SoundImportSettings { BuildFormat = SoundBuildFormat.Adpcm }, out _, out _);
        check(shortResult == null && original == null && oggResult == null && adpcmAll != null, $"[audio-formats] build : a short WAV stays PCM ({shortDesc}), Original and Ogg are kept as is");
        check(longResult != null && longResult.Length < longWav.Length * 0.3, $"[audio-formats] build : a long WAV (Auto = Stream) becomes MS-ADPCM ({longDesc}, {longWav.Length} -> {longResult?.Length} bytes)");
        check(monoResult != null && monoResult.Length < shortWav.Length * 0.55, $"[audio-formats] build : Force Mono ({monoDesc}, {shortWav.Length} -> {monoResult?.Length} bytes)");
        if (longResult != null)
        {
            var builtPath = writeTestFile("built_long.wav", longResult);
            database.Refresh();
            var built = assets.LoadSound(builtPath);
            var builtError = relativeError(assets.DecodeSound(built), longTone);
            // ADPCM のループ点はブロック (512 フレーム) の境に揃う (XAudio2 の決まり。切り捨て)
            check(built.Info is { Codec: SoundCodec.Adpcm, LoadType: SoundLoadType.Stream } && built.Info.LengthFrames == longTone.Length / 2 &&
                  built.Info.LoopStartFrame == FormatRate * 2 / 512 * 512 && built.Info.LoopEndFrame == FormatRate * 10 / 512 * 512 && builtError < 0.1,
                  $"[audio-formats] the built ADPCM WAV streams with the same length and loop (smpl, on 512-frame blocks : {built.Info.LoopStartFrame} - {built.Info.LoopEndFrame}) ({built.Info}, error {builtError:F4})");
        }

        SoundPreview.Volume = 1.0f;
        cleanupAudioTest();
    }

    private IEnumerable<int> audioStream()
    {
        if (!_app.Engine.Audio.Available)
        {
            Console.WriteLine("[Test] (audio-stream skipped : no sound device)");
            yield break;
        }
        var assets = _app.Engine.Assets;
        var database = _app.Database;
        // 14 秒の OGG (ループ 2〜10 秒) / 12 秒の WAV (smpl 2〜10 秒) と ADPCM
        var tone = testTone(2, FormatRate, 14.0, 11);
        var oggPath = writeTestFile("stream.ogg", VorbisTestEncoder.Encode(tone, 2, FormatRate, new VorbisTestEncoder.Options { LoopStart = FormatRate * 2, LoopLength = FormatRate * 8 }));
        var wavTone = testTone(2, FormatRate, 12.0, 12);
        var wav = toWav(wavTone, 2, FormatRate, FormatRate * 2, FormatRate * 10);
        var pcmPath = writeTestFile("stream_pcm.wav", AdpcmEncoder.WritePcm16(wav));
        var adpcmPath = writeTestFile("stream_adpcm.wav", AdpcmEncoder.EncodeAdpcm(wav));
        database.Refresh();
        foreach (var s in waitReal(0.7f)) yield return s;   // Project の見張りの読み直しが済むまで
        var ogg = assets.LoadSound(oggPath);
        var pcm = assets.LoadSound(pcmPath);
        var adpcm = assets.LoadSound(adpcmPath);
        check(ogg.Info.LoadType == SoundLoadType.Stream && pcm.Info.LoadType == SoundLoadType.Stream && adpcm.Info.LoadType == SoundLoadType.Stream,
              $"[audio-stream] sounds longer than 10 s are streamed (Auto) ({ogg.Info.MemoryBytes} / {pcm.Info.MemoryBytes} / {adpcm.Info.MemoryBytes} bytes in memory)");
        check(ogg.Info.LoopStartFrame == FormatRate * 2 && ogg.Info.LoopEndFrame == FormatRate * 10 && pcm.Info.LoopStartFrame == FormatRate * 2 && pcm.Info.LoopEndFrame == FormatRate * 10,
              $"[audio-stream] loop points from Ogg LOOPSTART / LOOPLENGTH and WAV smpl ({ogg.LoopStart:F2} - {ogg.LoopEnd:F2} s, {pcm.LoopStart:F2} - {pcm.LoopEnd:F2} s)");

        // ---------- Seek (ストリーム) : 30 ms より短い ----------
        foreach (var (sound, label) in new[] { (ogg, "Ogg"), (pcm, "PCM"), (adpcm, "ADPCM") })
        {
            SoundPreview.Volume = 0.0f;
            SoundPreview.Play(sound);
            var random = new Random(4);
            double worst = 0, total = 0;
            for (int i = 0; i < 20; i++)
            {
                var clock = Stopwatch.StartNew();
                SoundPreview.Seek((float)(random.NextDouble() * 11.0));
                var ms = clock.Elapsed.TotalMilliseconds;
                worst = Math.Max(worst, ms);
                total += ms;
                yield return 0;
            }
            check(worst < 30.0, $"[audio-stream] seek in a stream ({label}) : average {total / 20:F3} ms, worst {worst:F3} ms");
            SoundPreview.Stop();
        }
        SoundPreview.Volume = 1.0f;

        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;
        var startStats = _app.Engine.Audio.Stats;
        foreach (var (sound, label) in new[] { (ogg, "Ogg"), (pcm, "PCM"), (adpcm, "ADPCM") })
        {
            var speaker = World.CreateEntity("_StreamSpeaker");
            World.Add(speaker, new AudioSource(sound) { PlayOnStart = false, Volume = 0.0f });
            yield return 0;
            World.Get<AudioSource>(speaker).Play();
            yield return 0;
            var clock = Stopwatch.StartNew();
            var t0 = World.Get<AudioSource>(speaker).Time;
            foreach (var s in waitReal(0.5f)) yield return s;
            var elapsed = (float)clock.Elapsed.TotalSeconds;
            var t1 = World.Get<AudioSource>(speaker).Time;
            var stats = _app.Engine.Audio.Stats;
            check(World.Get<AudioSource>(speaker).IsPlaying && MathF.Abs((t1 - t0) - elapsed) < 0.12f && stats.Streams == 1 && stats.StreamMemoryBytes < 200 * 1024,
                  $"[audio-stream] {label} : Time follows the real time ({t1 - t0:F3} s in {elapsed:F3} s), {stats.Streams} stream, {stats.StreamMemoryBytes / 1024.0:F1} KB of buffers");

            // Seek
            World.Get<AudioSource>(speaker).Time = 7.0f;
            yield return 0;
            yield return 0;
            var afterSeek = World.Get<AudioSource>(speaker).Time;
            var block = sound.Info.Codec == SoundCodec.Adpcm ? 512.0f / FormatRate : 0.0f;   // ADPCM はブロック (512 フレーム) の頭へ
            check(afterSeek >= 7.0f - block && afterSeek < 7.2f, $"[audio-stream] {label} : setting Time seeks ({afterSeek:F3} s, update {_app.Engine.Audio.UpdateMilliseconds:F3} ms)");

            // ループ点 : 終わり (10 秒) の手前から鳴らすと 2 秒に戻る
            World.Get<AudioSource>(speaker).Loop = true;
            World.Get<AudioSource>(speaker).Time = 9.8f;
            foreach (var s in waitReal(0.5f)) yield return s;
            var wrapped = World.Get<AudioSource>(speaker).Time;
            check(World.Get<AudioSource>(speaker).IsPlaying && wrapped >= 2.0f && wrapped < 2.6f, $"[audio-stream] {label} : the loop goes back from the loop end (10 s) to the loop start (2 s) ({wrapped:F3} s)");

            // ループを切ると最後まで鳴って止まる
            World.Get<AudioSource>(speaker).Loop = false;
            World.Get<AudioSource>(speaker).Time = sound.Length - 0.2f;
            foreach (var s in waitReal(0.6f)) yield return s;
            check(!World.Get<AudioSource>(speaker).IsPlaying, $"[audio-stream] {label} : without Loop the stream stops at the end");
            World.DestroyEntity(speaker);
            yield return 0;
        }

        // ---------- 16 本同時 ----------
        var speakers = new List<Entity>();
        for (int i = 0; i < 16; i++)
        {
            var e = World.CreateEntity("_StreamMany");
            var sound = i % 2 == 0 ? ogg : i % 4 == 1 ? pcm : adpcm;
            World.Add(e, new AudioSource(sound) { PlayOnStart = true, Loop = true, Volume = 0.0f, Pitch = 1.0f + i * 0.02f });
            speakers.Add(e);
        }
        for (int i = 0; i < 20; i++) yield return 0;
        var before = _app.Engine.Audio.Stats;   // 使用率の区切り
        var window = Stopwatch.StartNew();
        foreach (var s in waitReal(3.0f)) yield return s;
        var many = _app.Engine.Audio.Stats;
        var perStream = many.StreamMemoryBytes / Math.Max(1, many.Streams);
        Console.WriteLine($"[Test] audio-stream 16 streams (8 Ogg / 4 PCM / 4 ADPCM) for {window.Elapsed.TotalSeconds:F2} s : stream thread {many.StreamThreadUsage * 100:F3} % of a core, " +
                          $"XAudio2 thread {many.AudioThreadUsage * 100:F2} %, starves {many.StreamStarves - before.StreamStarves}, glitches {many.Glitches - before.Glitches}, " +
                          $"buffers {many.StreamMemoryBytes / 1024.0:F1} KB ({perStream / 1024.0:F1} KB per stream), sounds {many.SoundBytes / 1024.0:F1} KB");
        check(many.Streams == 16 && many.StreamStarves == before.StreamStarves && many.Glitches == before.Glitches,
              $"[audio-stream] 16 streams at once with no starved buffer and no glitch ({many.Streams} streams)");
        check(many.StreamThreadUsage < 0.03, $"[audio-stream] the stream thread uses under 3 % of a core ({many.StreamThreadUsage * 100:F3} %)");
        check(perStream < 200 * 1024, $"[audio-stream] under 200 KB per stream ({perStream / 1024.0:F1} KB)");
        foreach (var e in speakers) World.DestroyEntity(e);
        yield return 0;
        yield return 0;
        check(_app.Engine.Audio.Stats.Streams == 0 && _app.Engine.Audio.Stats.StreamStarves == startStats.StreamStarves, "[audio-stream] removing the sources ends the streams");

        // ---------- 読み直し (ファイルが変わった) : 同じ Sound のまま長さが変わる ----------
        var reloadSpeaker = World.CreateEntity("_StreamReload");
        World.Add(reloadSpeaker, new AudioSource(ogg) { PlayOnStart = false, Volume = 0.0f });
        yield return 0;
        World.Get<AudioSource>(reloadSpeaker).Play();
        yield return 0;
        File.WriteAllBytes(database.FullPath(oggPath), VorbisTestEncoder.Encode(testTone(2, FormatRate, 4.0, 13), 2, FormatRate));
        var reloaded = assets.ReloadSound(oggPath, out var reloadError);
        var after = assets.LoadSound(oggPath);
        yield return 0;
        yield return 0;
        check(reloaded && ogg.Info.LengthFrames == after.Info.LengthFrames && MathF.Abs(after.Length - 4.0f) < 0.001f && MathF.Abs(ogg.Length - 4.0f) < 0.001f && after.Info.LoadType == SoundLoadType.Decompress &&
              !World.Get<AudioSource>(reloadSpeaker).IsPlaying,
              $"[audio-stream] reloading a changed file keeps the Sound and updates it (4 s, Decompress; the playing source stops) {reloadError}");
        World.Get<AudioSource>(reloadSpeaker).Play();
        yield return 0;
        yield return 0;
        check(World.Get<AudioSource>(reloadSpeaker).IsPlaying, "[audio-stream] the source plays the reloaded sound");
        World.DestroyEntity(reloadSpeaker);
        yield return 0;
        _app.TogglePlay();
        yield return 0;
        cleanupAudioTest();
    }

    private IEnumerable<int> vorbisBench()
    {
        if (!_app.Engine.Audio.Available)
        {
            Console.WriteLine("[Test] (vorbis-bench skipped : no sound device)");
            yield break;
        }
        var assets = _app.Engine.Assets;
        const double Seconds = 20.0;
        var tone = testTone(2, FormatRate, Seconds, 21);
        var path = writeTestFile("bench.ogg", VorbisTestEncoder.Encode(tone, 2, FormatRate));
        _app.Database.Refresh();
        yield return 0;
        assets.SetSoundImportSettings(path, new SoundImportSettings { LoadType = SoundLoadType.Compressed });
        var sound = assets.LoadSound(path);
        var best = double.MaxValue;
        var decodedFrames = 0;
        for (int i = 0; i < 5; i++)
        {
            var clock = Stopwatch.StartNew();
            var data = assets.DecodeSound(sound);
            best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
            decodedFrames = data.Length / 2;
            yield return 0;
        }
        check(decodedFrames == tone.Length / 2, $"[vorbis-bench] decoded {decodedFrames} frames");
        var realtime = Seconds * 1000.0 / best;
        Console.WriteLine($"[Test] vorbis-bench : {Seconds:F0} s stereo 44.1 kHz decoded in {best:F1} ms = {realtime:F0}x realtime (best of 5, 1 thread)");
        check(realtime >= 100, $"[vorbis-bench] Vorbis decodes at least 100x faster than realtime ({realtime:F0}x)");
        var waveClock = Stopwatch.StartNew();
        assets.GetSoundWaveform(sound, 1024, out var channels);
        var waveMs = waveClock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"[Test] vorbis-bench : waveform of {Seconds:F0} s ({channels} channels × 1024 columns) in {waveMs:F1} ms");
        check(channels == 2 && waveMs < 500, $"[vorbis-bench] waveform in {waveMs:F1} ms");

        // 一番重い組み合わせ : 16 本全部を OGG のストリームで (ストリームのスレッドが全部を解凍する)
        assets.SetSoundImportSettings(path, new SoundImportSettings { LoadType = SoundLoadType.Stream });
        sound = assets.LoadSound(path);
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        yield return 0;
        var speakers = new List<Entity>();
        for (int i = 0; i < 16; i++)
        {
            var e = World.CreateEntity("_VorbisStream");
            World.Add(e, new AudioSource(sound) { PlayOnStart = true, Loop = true, Volume = 0.0f });
            speakers.Add(e);
        }
        for (int i = 0; i < 20; i++) yield return 0;
        var before = _app.Engine.Audio.Stats;
        foreach (var s in waitReal(3.0f)) yield return s;
        var stats = _app.Engine.Audio.Stats;
        Console.WriteLine($"[Test] vorbis-bench 16 Ogg streams for 3 s : stream thread {stats.StreamThreadUsage * 100:F3} % of a core, starves {stats.StreamStarves - before.StreamStarves}, " +
                          $"glitches {stats.Glitches - before.Glitches}, {stats.StreamMemoryBytes / 1024.0 / Math.Max(1, stats.Streams):F1} KB per stream");
        check(stats.Streams == 16 && stats.StreamStarves == before.StreamStarves && stats.StreamThreadUsage < 0.05,
              $"[vorbis-bench] 16 Ogg streams with no starved buffer ({stats.StreamThreadUsage * 100:F2} % of a core)");
        foreach (var e in speakers) World.DestroyEntity(e);
        yield return 0;
        _app.TogglePlay();
        yield return 0;
        cleanupAudioTest();
    }
}
