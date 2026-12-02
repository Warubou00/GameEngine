using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v4.3 (SD3) : 音のアセット (.wav / .ogg) の Inspector
//   - 波形 (チャンネルごと。C++ が解凍して作る最小 / 最大。ループ点の区間に色)。試聴中は位置の線、クリックでその位置から鳴らす
//   - 情報 : 形式 / チャンネル / 周波数 / 長さ / 実際の読み方 / メモリ / ファイルの大きさ
//   - 取り込みの設定 (.meta の "audio") : 読み方 / 書き出しの形 / モノラル / ループ点。変えたら .meta に書いて読み直す
//   - 試聴 : Play / Stop / Loop
// ==========================================================================
internal sealed partial class Inspector
{
    private const int WaveformColumns = 1024;

    // パス → 波形 (読み直した回数が変わったら作り直す)
    private readonly Dictionary<string, (int Reloads, int Channels, float[] MinMax, double Milliseconds)> _waveforms = new(StringComparer.OrdinalIgnoreCase);
    private bool _previewLoop;
    private (string Path, int Reloads, SoundImportSettings Settings)? _soundSettings;   // .meta を毎フレーム読まないように

    /// <summary>確認用 : 最後に作った波形の時間 (ms)</summary>
    internal double LastWaveformMilliseconds { get; private set; }

    public void DrawSound(string path)
    {
        Sound sound;
        try { sound = _engine.Assets.LoadSound(path); }
        catch (Exception ex)
        {
            ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), ex.Message);
            return;
        }
        var info = sound.Info;
        ImGui.Text(Path.GetFileName(path));
        ImGui.TextDisabled(path);
        ImGui.Separator();

        // ---------- 波形 ----------
        var reloads = _engine.Assets.SoundReloadCount;
        if (!_waveforms.TryGetValue(path, out var wave) || wave.Reloads != reloads)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            var minMax = _engine.Assets.GetSoundWaveform(sound, WaveformColumns, out var channels);
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            LastWaveformMilliseconds = ms;
            wave = (reloads, channels, minMax, ms);
            _waveforms[path] = wave;
        }
        drawWaveform(sound, info, wave.Channels, wave.MinMax);

        // ---------- 試聴 ----------
        var playing = SoundPreview.IsPlayingSound(sound);
        if (ImGui.Button(playing ? "Stop##soundPreview" : "Play##soundPreview"))
        {
            if (playing) SoundPreview.Stop();
            else SoundPreview.Play(sound, 0.0f, _previewLoop);
        }
        ImGui.SameLine();
        if (ImGui.Checkbox("Loop##soundPreview", ref _previewLoop) && playing) SoundPreview.SetLoop(_previewLoop);
        ImGui.SameLine();
        ImGui.TextDisabled(playing ? $"{SoundPreview.Time:0.00} / {info.Length:0.00} s" : $"{info.Length:0.00} s  (click the waveform to play from there)");

        // ---------- 情報 ----------
        ImGui.Separator();
        var format = info.Codec switch
        {
            SoundCodec.Pcm    => $"PCM {info.BitsPerSample} bit",
            SoundCodec.Float  => $"Float {info.BitsPerSample} bit",
            SoundCodec.Adpcm  => "MS-ADPCM",
            SoundCodec.Xwma   => "xWMA",
            SoundCodec.Vorbis => "Ogg Vorbis",
            _ => info.Codec.ToString(),
        };
        ImGui.Text($"Format       {format}");
        ImGui.Text($"Channels     {info.Channels}   {info.SampleRate} Hz");
        ImGui.Text($"Length       {info.Length:0.000} s ({info.LengthFrames:N0} frames)");
        ImGui.Text($"Load type    {info.LoadType}");
        ImGui.Text($"Loop points  {(info.LoopEndFrame > 0 ? $"{info.LoopStartSeconds:0.000} - {info.LoopEndSeconds:0.000} s" : "none (whole sound)")}");
        ImGui.Text($"Memory       {bytesText(info.MemoryBytes)}{(info.LoadType == SoundLoadType.Stream ? " (+ stream buffers while playing)" : "")}");
        ImGui.Text($"File         {bytesText(info.FileBytes)}");

        // ---------- 取り込みの設定 ----------
        ImGui.Separator();
        ImGui.Text("Import Settings");
        if (_soundSettings is not { } cachedSettings || !cachedSettings.Path.Equals(path, StringComparison.OrdinalIgnoreCase) || cachedSettings.Reloads != reloads)
            _soundSettings = cachedSettings = (path, reloads, _engine.Assets.GetSoundImportSettings(path));
        var settings = cachedSettings.Settings;
        var edited = settings.Clone();
        var commit = false;
        var loadType = (int)edited.LoadType;
        if (ImGui.Combo("Load Type", ref loadType, "Auto (> 10 s: Stream)\0Decompress\0Compressed\0Stream\0")) { edited.LoadType = (SoundLoadType)loadType; commit = true; }
        tooltip("Decompress: PCM in memory (short effects).  Compressed: keep the file's codec in memory (ADPCM / xWMA / Ogg).  Stream: read from the file while playing (music).");
        var buildFormat = (int)edited.BuildFormat;
        if (ImGui.Combo("Build Format", ref buildFormat, "Auto (streamed WAV: ADPCM)\0Original\0ADPCM\0")) { edited.BuildFormat = (SoundBuildFormat)buildFormat; commit = true; }
        tooltip("The format in the built game (File > Build Game). Auto: WAV loaded as Stream becomes MS-ADPCM (about 1/3.5), short WAV stays PCM, Ogg stays Ogg.");
        var mono = edited.ForceMono;
        if (ImGui.Checkbox("Force Mono (build)", ref mono)) { edited.ForceMono = mono; commit = true; }
        tooltip("Mixes WAV down to mono when building the game. The editor plays the original file.");
        var loopStart = (float)edited.LoopStart;
        var loopEnd = (float)edited.LoopEnd;
        ImGui.DragFloat("Loop Start (s)", ref loopStart, 0.01f, 0.0f, MathF.Max(info.Length, 0.0f), "%.3f");
        if (ImGui.IsItemDeactivatedAfterEdit()) { edited.LoopStart = Math.Max(0.0, loopStart); commit = true; }
        ImGui.DragFloat("Loop End (s)", ref loopEnd, 0.01f, 0.0f, MathF.Max(info.Length, 0.0f), "%.3f");
        if (ImGui.IsItemDeactivatedAfterEdit()) { edited.LoopEnd = Math.Max(0.0, loopEnd); commit = true; }
        tooltip("Loop End 0 = use the file's loop points (WAV smpl / Ogg LOOPSTART) or loop the whole sound.");
        if (!settings.IsDefault && ImGui.Button("Reset to Default##soundImport")) { edited = new SoundImportSettings(); commit = true; }
        if (commit && !edited.SameAs(settings))
        {
            SoundPreview.Stop();
            if (!_engine.Assets.SetSoundImportSettings(path, edited)) Console.WriteLine($"[Assets] Cannot write the import settings of {path}");
            else Console.WriteLine($"[Assets] {path} : {edited}");
            _soundSettings = null;
        }
    }

    private static void tooltip(string text)
    {
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    private static string bytesText(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024.0):0.00} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes} B";

    // 波形を描く (チャンネルごとに 1 段)。クリックでその位置から試聴
    private void drawWaveform(Sound sound, SoundInfo info, int channels, float[] minMax)
    {
        var width = MathF.Max(ImGui.GetContentRegionAvail().X, 120.0f);
        var laneHeight = channels > 2 ? 40.0f : 64.0f;
        var lanes = Math.Max(channels, 1);
        var size = new Vector2(width, laneHeight * lanes);
        var min = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, min + size, 0xFF1A1A1A);
        if (channels <= 0 || minMax.Length < channels * WaveformColumns * 2)
        {
            draw.AddText(min + new Vector2(8, 8), 0xFF8080FF, "No waveform (unsupported format such as xWMA, or Audio.dll is old)");
            ImGui.Dummy(size);
            return;
        }
        // ループ点の区間
        if (info.LoopEndFrame > 0 && info.Length > 0.0f)
        {
            var x0 = min.X + info.LoopStartSeconds / info.Length * width;
            var x1 = min.X + info.LoopEndSeconds / info.Length * width;
            draw.AddRectFilled(new Vector2(x0, min.Y), new Vector2(x1, min.Y + size.Y), 0x30FFC040);
        }
        var pixels = (int)width;
        for (int c = 0; c < channels; c++)
        {
            var top = min.Y + c * laneHeight;
            var center = top + laneHeight * 0.5f;
            var half = laneHeight * 0.5f - 2.0f;
            draw.AddLine(new Vector2(min.X, center), new Vector2(min.X + width, center), 0xFF404040);
            if (c > 0) draw.AddLine(new Vector2(min.X, top), new Vector2(min.X + width, top), 0xFF303030);
            var baseIndex = c * WaveformColumns * 2;
            for (int x = 0; x < pixels; x++)
            {
                var c0 = x * WaveformColumns / pixels;
                var c1 = Math.Max(c0 + 1, (x + 1) * WaveformColumns / pixels);
                float lo = 0.0f, hi = 0.0f;
                for (int k = c0; k < c1 && k < WaveformColumns; k++)
                {
                    lo = MathF.Min(lo, minMax[baseIndex + k * 2]);
                    hi = MathF.Max(hi, minMax[baseIndex + k * 2 + 1]);
                }
                lo = Math.Clamp(lo, -1.0f, 1.0f);
                hi = Math.Clamp(hi, -1.0f, 1.0f);
                var px = min.X + x + 0.5f;
                draw.AddLine(new Vector2(px, center - hi * half), new Vector2(px, center - lo * half + 1.0f), 0xFFE0A040);
            }
        }
        // 試聴の位置
        var playing = SoundPreview.IsPlayingSound(sound);
        if (playing && info.Length > 0.0f)
        {
            var x = min.X + Math.Clamp(SoundPreview.Time / info.Length, 0.0f, 1.0f) * width;
            draw.AddLine(new Vector2(x, min.Y), new Vector2(x, min.Y + size.Y), 0xFF40FF40, 1.5f);
        }
        draw.AddRect(min, min + size, 0xFF505050);
        ImGui.InvisibleButton("##waveform", size);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Left) && info.Length > 0.0f)
        {
            var t = Math.Clamp((ImGui.GetMousePos().X - min.X) / width, 0.0f, 1.0f) * info.Length;
            if (!(playing && SoundPreview.Seek(t))) SoundPreview.Play(sound, t, _previewLoop);
        }
        if (ImGui.IsItemHovered() && info.Length > 0.0f)
        {
            var t = Math.Clamp((ImGui.GetMousePos().X - min.X) / width, 0.0f, 1.0f) * info.Length;
            ImGui.SetTooltip($"{t:0.000} s");
        }
    }
}
