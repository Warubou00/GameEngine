using System.Diagnostics;
using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v4.6 (SD6) : 音のプロファイラー (View > Analysis > Audio Profiler)
//   - 上 : 実 / 仮想ボイス (上限)、PlayOneShot、XAudio2 の処理のスレッドの使用率、ストリームのスレッド、途切れた回数、遅延、更新の時間
//          聞く人 (AudioListener の数。0 / 2 以上は警告の色)
//   - グラフ : 使用率と実ボイスの数 (最近 HistorySize 回。Stats は 1 フレームに 1 回だけ読む : 2 回読むと使用率が壊れる)
//   - バスのメーター (音量の後の RMS / ピーク)
//   - 鳴っている音の表 : 持ち主 / 種類 / 音 / イベント / 番号 / 音量 / ピッチ / 位置 / バス / 仮想・一時停止・3D・待ち・フェード。行をクリックで持ち主を選ぶ
//   閉じている間は何もしない
// ==========================================================================
internal sealed class AudioProfiler
{
    public const int HistorySize = 240;
    private readonly Engine _engine;
    public bool Show;
    /// <summary>行をクリックした時に選ぶ (EditorApp が渡す)</summary>
    public Action<Entity>? SelectEntity;

    private readonly float[] _usage = new float[HistorySize];
    private readonly float[] _voices = new float[HistorySize];
    private int _head, _count;
    private AudioStats _stats;
    private readonly List<AudioVoiceInfo> _list = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastSample = -1;
    private string _filter = "";

    /// <summary>確認 / テスト用 : 最後に描いた行の数 / 取った回数</summary>
    internal int LastRows { get; private set; }
    internal int Samples { get; private set; }
    internal IReadOnlyList<AudioVoiceInfo> Voices => _list;

    public AudioProfiler(Engine engine) => _engine = engine;

    /// <summary>毎フレーム (窓が開いている時だけ。0.1 秒ごとに読む)</summary>
    public void Update()
    {
        if (!Show) return;
        var now = _clock.Elapsed.TotalSeconds;
        if (_lastSample >= 0 && now - _lastSample < 0.1) return;
        _lastSample = now;
        _stats = _engine.Audio.Stats;
        _engine.Audio.GetVoices(_list);
        _usage[_head] = (float)(_stats.AudioThreadUsage * 100.0);
        _voices[_head] = _stats.RealVoices;
        _head = (_head + 1) % HistorySize;
        if (_count < HistorySize) _count++;
        Samples++;
    }

    public void Draw()
    {
        if (!Show) return;
        ImGui.SetNextWindowSize(new Vector2(760, 520), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Audio Profiler", ref Show)) { ImGui.End(); return; }
        var audio = _engine.Audio;
        if (!audio.Available)
        {
            ImGui.TextColored(new Vector4(1, 0.6f, 0.3f, 1), "Audio is not available (no Audio.dll or no output device).");
            ImGui.End();
            return;
        }
        var s = _stats;
        ImGui.Text($"Voices  real {s.RealVoices} / {audio.MaxRealVoices}   virtual {s.VirtualVoices}   one-shots {s.OneShots}   sources playing {s.SourcesPlaying}");
        ImGui.Text($"XAudio2 thread {s.AudioThreadUsage * 100:F2} %   stream thread {s.StreamThreadUsage * 100:F2} %   glitches {s.Glitches}   latency {s.LatencyMilliseconds:F1} ms   " +
                   $"{s.OutputChannels} ch {s.SampleRate} Hz");
        ImGui.Text($"Update {audio.UpdateMilliseconds:F3} ms   native calls {s.NativeCallsLastFrame}   buses {s.Buses} (effects {s.BusEffects})   sounds {s.Sounds} ({s.SoundBytes / 1024.0 / 1024.0:F1} MB)");
        // 聞く人
        var listeners = audio.ListenerCount;
        if (listeners == 1) ImGui.TextDisabled($"Listener : AudioListener at {fmt(audio.ListenerPosition)}");
        else ImGui.TextColored(new Vector4(1, 0.75f, 0.3f, 1), listeners == 0
            ? $"Listener : no active AudioListener. 3D sounds are heard from the main camera ({fmt(audio.ListenerPosition)})"
            : $"Listener : {listeners} active AudioListeners. Only the first one is used");
        if (!_engine.IsPlaying) ImGui.TextDisabled("Not playing : the list shows sounds while the game is playing (the Sound / Sound Event preview is not listed).");

        // グラフ
        plot("##usage", _usage, $"XAudio2 thread %  (max {max(_usage):F1})", 0, MathF.Max(5, max(_usage) * 1.2f));
        plot("##voices", _voices, $"Real voices  (max {max(_voices):F0})", 0, MathF.Max(8, audio.MaxRealVoices));

        // バスのメーター
        if (ImGui.CollapsingHeader("Buses", ImGuiTreeNodeFlags.DefaultOpen))
        {
            foreach (var m in audio.GetBusMeters(editorMeters: true))
            {
                ImGui.Text($"{m.Bus,-10}");
                ImGui.SameLine(110);
                var level = Math.Clamp((m.RmsDb + 60) / 60, 0, 1);
                ImGui.ProgressBar(level, new Vector2(220, 0), m.Rms > 1e-5f ? $"{m.RmsDb:F1} dB" : "-inf");
                ImGui.SameLine();
                ImGui.TextDisabled($"peak {(m.Peak > 1e-5f ? $"{m.PeakDb:F1} dB" : "-inf")}  volume {m.Volume:F2}");
            }
        }

        // 鳴っている音
        if (ImGui.CollapsingHeader($"Playing sounds ({_list.Count})###voices", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.SetNextItemWidth(200);
            ImGui.InputTextWithHint("##filter", "filter (name / sound / bus)", ref _filter, 128);
            var world = _engine.World;
            var rows = 0;
            if (ImGui.BeginTable("##audioVoices", 9, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp,
                                 new Vector2(0, MathF.Max(120, ImGui.GetContentRegionAvail().Y))))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Owner", ImGuiTableColumnFlags.WidthStretch, 1.4f);
                ImGui.TableSetupColumn("Kind", ImGuiTableColumnFlags.WidthStretch, 0.7f);
                ImGui.TableSetupColumn("Sound", ImGuiTableColumnFlags.WidthStretch, 1.6f);
                ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthStretch, 0.4f);
                ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.WidthStretch, 0.6f);
                ImGui.TableSetupColumn("Pitch", ImGuiTableColumnFlags.WidthStretch, 0.5f);
                ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthStretch, 0.9f);
                ImGui.TableSetupColumn("Bus", ImGuiTableColumnFlags.WidthStretch, 0.6f);
                ImGui.TableSetupColumn("State", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                ImGui.TableHeadersRow();
                for (int i = 0; i < _list.Count; i++)
                {
                    var v = _list[i];
                    var owner = v.Owner.IsNull || !world.IsAlive(v.Owner) ? "(global)" : EditorApp.NameOf(world, v.Owner);
                    var sound = Path.GetFileName(v.Sound);
                    if (!string.IsNullOrEmpty(_filter) && !(owner.Contains(_filter, StringComparison.OrdinalIgnoreCase) || sound.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                                                            v.Bus.Contains(_filter, StringComparison.OrdinalIgnoreCase))) continue;
                    rows++;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (ImGui.Selectable($"{owner}##v{i}", false, ImGuiSelectableFlags.SpanAllColumns) && !v.Owner.IsNull && world.IsAlive(v.Owner)) SelectEntity?.Invoke(v.Owner);
                    ImGui.TableNextColumn(); ImGui.Text(v.Kind.ToString());
                    ImGui.TableNextColumn(); ImGui.Text(v.Event != null ? $"{sound} ({Path.GetFileName(v.Event)})" : sound);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(v.Event != null ? $"{v.Sound}\nevent {v.Event}" : v.Sound);
                    ImGui.TableNextColumn(); ImGui.Text(v.Instance > 0 ? v.Instance.ToString() : "");
                    ImGui.TableNextColumn(); ImGui.Text($"{v.Volume:F2}");
                    ImGui.TableNextColumn(); ImGui.Text($"{v.Pitch:F2}");
                    ImGui.TableNextColumn(); ImGui.Text($"{v.Time:F2} / {v.Length:F2}");
                    ImGui.TableNextColumn(); ImGui.Text(v.Bus);
                    ImGui.TableNextColumn();
                    var state = string.Join(" ", new[] { v.Virtual ? "virtual" : "real", v.Paused ? "paused" : null, v.Spatial ? "3D" : "2D", v.Waiting ? "waiting" : null, v.Fading ? "fading" : null }.Where(x => x != null));
                    if (v.Virtual) ImGui.TextDisabled(state); else ImGui.Text(state);
                }
                ImGui.EndTable();
            }
            LastRows = rows;
        }
        ImGui.End();
    }

    private static string fmt(Vector3 v) => $"({v.X:F1}, {v.Y:F1}, {v.Z:F1})";

    private float max(float[] values)
    {
        var m = 0.0f;
        for (int i = 0; i < _count; i++) m = MathF.Max(m, values[i]);
        return m;
    }

    private void plot(string id, float[] values, string label, float min, float maxValue)
    {
        var ordered = new float[Math.Max(_count, 1)];
        for (int i = 0; i < _count; i++) ordered[i] = values[((_head - _count + i) % HistorySize + HistorySize) % HistorySize];
        ImGui.PlotLines(id, ref ordered[0], ordered.Length, 0, label, min, maxValue, new Vector2(-1, 50));
    }
}
