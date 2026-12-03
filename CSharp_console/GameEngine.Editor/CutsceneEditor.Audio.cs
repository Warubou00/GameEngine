using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v4.6 (SD6) : カットシーンの窓の音
//   - 確認再生で鳴らす (Preview Audio) / 止まっている時に時間を動かすと少し鳴らす (Scrub)。道具の欄のチェックで切れる
//   - Audio の区間に波形 (Offset から区間の長さの分。チャンネルを混ぜた絶対値の最大) と、フェード / 音量の曲線の線
//   - 区間の設定 : Offset / Fade In / Fade Out / 音量の曲線のキー / Output (バス) / 音のイベント
// ==========================================================================
public sealed partial class CutsceneEditor
{
    /// <summary>確認再生で区間の音を鳴らす</summary>
    public bool PreviewAudio = true;
    /// <summary>止まっている時に時間を動かすと、その位置の音を少し鳴らす</summary>
    public bool ScrubAudio = true;
    public const float ScrubSeconds = 0.12f;

    private const int WaveColumns = 2048;
    // パス → 波形 (チャンネルを混ぜた絶対値の最大を、一番大きい所 = 1 にした物。音を読み直したら作り直す)
    private readonly Dictionary<string, (int Reloads, float Length, float[] Peaks)> _waves = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>確認 / テスト用 : 作った波形の数</summary>
    internal int WaveformsBuilt { get; private set; }

    internal CutscenePreviewAudio PreviewAudioSettings() => new()
    {
        Enabled = PreviewAudio, Playing = Playing, Speed = Speed, ScrubSeconds = ScrubAudio ? ScrubSeconds : 0,
    };

    private void drawAudioToolbar()
    {
        ImGui.Checkbox("Audio", ref PreviewAudio);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Play the Audio sections while previewing (Play in this window)");
        ImGui.SameLine();
        ImGui.BeginDisabled(!PreviewAudio);
        ImGui.Checkbox("Scrub", ref ScrubAudio);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Play a short piece of the sound when moving the time while stopped");
        ImGui.EndDisabled();
    }

    // 波形 (無ければ作る。読めなければ null)
    internal (float Length, float[] Peaks)? WaveformOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var reloads = _engine.Assets.SoundReloadCount;
        if (_waves.TryGetValue(path, out var w) && w.Reloads == reloads) return (w.Length, w.Peaks);
        Sound sound;
        try { sound = _engine.Assets.LoadSound(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            _waves[path] = (reloads, 0, Array.Empty<float>());
            return null;
        }
        var minMax = _engine.Assets.GetSoundWaveform(sound, WaveColumns, out var channels);
        var peaks = new float[channels > 0 && minMax.Length >= channels * WaveColumns * 2 ? WaveColumns : 0];
        for (int c = 0; c < channels && peaks.Length > 0; c++)
            for (int k = 0; k < WaveColumns; k++)
                peaks[k] = MathF.Max(peaks[k], MathF.Max(MathF.Abs(minMax[(c * WaveColumns + k) * 2]), MathF.Abs(minMax[(c * WaveColumns + k) * 2 + 1])));
        // 一番大きい所を 1 にする (小さい音でも形が見えるように。音量の線とは別)
        var loudest = peaks.Length > 0 ? peaks.Max() : 0;
        if (loudest > 1e-6f) for (int k = 0; k < peaks.Length; k++) peaks[k] /= loudest;
        _waves[path] = (reloads, sound.Length, peaks);
        WaveformsBuilt++;
        return peaks.Length > 0 ? (sound.Length, peaks) : null;
    }

    // 区間の中の絵 : 波形と、音量 (フェード × 曲線) の線
    private void drawAudioSectionContents(ImDrawListPtr draw, CutsceneAudioSection s, float x0, float x1, float top, float bottom, float clipLeft, float clipRight)
    {
        var fps = Math.Max(Asset!.FrameRate, 0.001f);
        var height = bottom - top;
        var center = (top + bottom) * 0.5f;
        var path = !string.IsNullOrEmpty(s.Sound) ? s.Sound : null;
        var from = MathF.Max(x0, clipLeft);
        var to = MathF.Min(x1, clipRight);
        if (path != null && WaveformOf(path) is { } wave && wave.Length > 0)
        {
            var columnsPerSecond = wave.Peaks.Length / wave.Length;
            for (var x = from; x < to; x += 1)
            {
                var t0 = s.Offset + (x - x0) / _pixelsPerFrame / fps;
                var t1 = s.Offset + (x + 1 - x0) / _pixelsPerFrame / fps;
                if (t0 >= wave.Length) break;
                int c0 = (int)(t0 * columnsPerSecond), c1 = Math.Max(c0 + 1, (int)(t1 * columnsPerSecond));
                var peak = 0.0f;
                for (int k = Math.Max(0, c0); k < c1 && k < wave.Peaks.Length; k++) peak = MathF.Max(peak, wave.Peaks[k]);
                var gain = s.GainAt(s.Start + (x - x0) / _pixelsPerFrame, fps);
                var h = Math.Clamp(peak * gain, 0, 1) * (height * 0.5f - 1);
                draw.AddLine(new Vector2(x + 0.5f, center - h), new Vector2(x + 0.5f, center + h + 1), 0xC8FFE8C8u);
            }
        }
        // 音量の線 (Volume × フェード × 曲線。上端 = 1)
        if (s.FadeIn > 0 || s.FadeOut > 0 || !s.VolumeCurve.IsEmpty || s.Volume != 1)
        {
            Vector2? previous = null;
            for (var x = from; x <= to; x += 3)
            {
                var gain = Math.Clamp(s.GainAt(s.Start + (x - x0) / _pixelsPerFrame, fps), 0, 1.5f);
                var point = new Vector2(x, bottom - 1 - gain / 1.5f * (height - 2));
                if (previous is { } p) draw.AddLine(p, point, 0xFF60E0FFu, 1.5f);
                previous = point;
            }
        }
        if (!string.IsNullOrEmpty(s.Event)) draw.AddText(new Vector2(from + 4, bottom - 14), 0xFFB0FFB0u, "event");
    }

    // 区間の設定 (Inspector の右の欄)
    private void drawAudioSectionDetails(CutsceneAudioSection a)
    {
        var fps = Math.Max(Asset!.FrameRate, 0.001f);
        if (ImGui.DragFloat("Offset (s)", ref a.Offset, 0.01f, 0, 3600, "%.3f")) { a.Offset = Math.Max(0, a.Offset); Changed(); }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Where in the sound the section starts (skips the head of the sound)");
        if (ImGui.DragFloat("Fade in (s)", ref a.FadeIn, 0.01f, 0, 600, "%.2f")) { a.FadeIn = Math.Max(0, a.FadeIn); Changed(); }
        if (ImGui.DragFloat("Fade out (s)", ref a.FadeOut, 0.01f, 0, 600, "%.2f")) { a.FadeOut = Math.Max(0, a.FadeOut); Changed(); }
        // Output (ミキサーのバス)
        var mixer = _engine.Audio.Mixer;
        if (ImGui.BeginCombo("Output", string.IsNullOrEmpty(a.Output) ? $"(default: {AudioMixer.DefaultBus})" : a.Output))
        {
            if (ImGui.Selectable($"(default: {AudioMixer.DefaultBus})", string.IsNullOrEmpty(a.Output))) { a.Output = ""; Changed(); }
            foreach (var b in mixer.Buses.Where(b => !string.IsNullOrEmpty(b.Name)))
                if (ImGui.Selectable(b.Name, string.Equals(b.Name, a.Output, StringComparison.OrdinalIgnoreCase))) { a.Output = b.Name; Changed(); }
            ImGui.EndCombo();
        }
        // 音のイベント
        assetPathField("Sound Event", ref a.Event, AssetKind.SoundEvent);
        if (!string.IsNullOrEmpty(a.Event)) ImGui.TextDisabled("The event chooses the sound each time the section starts (Sound is not used).");
        // 音量の曲線 (区間の始まりからのフレーム)
        ImGui.SeparatorText("Volume curve");
        var keys = a.VolumeCurve.Keys.ToArray();
        int? remove = null;
        for (int i = 0; i < keys.Length; i++)
        {
            ImGui.PushID(i);
            var k = keys[i];
            int frame = k.Frame;
            float value = k.Value;
            ImGui.SetNextItemWidth(70);
            var frameChanged = ImGui.DragInt("##frame", ref frame, 0.2f, 0, Math.Max(0, a.Length));
            ImGui.SameLine();
            ImGui.SetNextItemWidth(80);
            var valueChanged = ImGui.DragFloat("##value", ref value, 0.01f, 0, 2, "%.2f");
            ImGui.SameLine();
            ImGui.TextDisabled($"{frame / fps:F2} s");
            ImGui.SameLine();
            if (ImGui.SmallButton("x")) remove = i;
            if (frameChanged || valueChanged) { a.VolumeCurve.SetKey(i, new CutsceneCurveKey(frame, Math.Max(0, value), CutsceneInterpolation.Linear)); Changed(); }
            ImGui.PopID();
        }
        if (remove is { } r) { a.VolumeCurve.RemoveKey(keys[r].Frame); Changed(); }
        var local = (int)MathF.Round(Math.Clamp(Frame - a.Start, 0, a.Length));
        if (ImGui.Button("Add key at the current time"))
        {
            a.VolumeCurve.AddKey(local, a.VolumeCurve.IsEmpty ? 1 : Math.Max(0, a.VolumeCurve.Evaluate(local, 1)), CutsceneInterpolation.Linear);
            Changed();
        }
        if (!a.VolumeCurve.IsEmpty) { ImGui.SameLine(); if (ImGui.Button("Clear")) { a.VolumeCurve.Clear(); Changed(); } }
        ImGui.TextDisabled("Frames from the section start. Multiplied with Volume and the fades.");
    }
}
