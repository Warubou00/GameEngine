using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v4.4 (SD4) : Audio Mixer の窓 (View > Audio Mixer / .mixer.json をダブルクリック)
//   - バスの帯 : 名前 / 親 / 縦のフェーダー (dB) / メーター (ピークと RMS) / Mute / Solo / エフェクト (種類・有効・値) / 消す
//   - スナップショット : 編集する値を選ぶ (Mixer の値 / スナップショット)。選ぶとその値で鳴る。足す (今の値から) / 消す / Transition (再生中)
//   - ダッキング : Trigger / Target / 量 / しきい値 / Attack / Release
//   - Reverb Zone Bus : AudioReverbZone が操るバス
//   値を変えるとすぐ鳴っている音に効く (mixer.Changed)。編集中は触り終わったらファイルに書く。再生中に変えた値は、止めた時に残すか聞く
//   プロジェクトのミキサー (ProjectSettings の Audio > Mixer) でない物を開いた時は、聞こえない (「Use In Project」で使う)
// ==========================================================================
internal sealed class AudioMixerWindow
{
    public bool Show;

    private readonly EditorApp _app;
    private readonly Engine _engine;
    private string? _path;            // 開いたミキサーのパス (null = プロジェクトのミキサー)
    private int _editSnapshot = -1;   // 編集する値 : -1 = ミキサーの値、>= 0 = スナップショットの番号
    private bool _dirty;
    private bool _askKeep;
    private float _transitionSeconds = 0.5f;
    private string _newSnapshot = "Snapshot";
    private AudioBusMeter[] _meters = Array.Empty<AudioBusMeter>();
    private readonly Dictionary<string, (float Peak, double Time)> _peakHold = new(StringComparer.OrdinalIgnoreCase);

    private const float StripWidth = 168.0f;
    private const float MinDb = -80.0f, MaxDb = 12.0f;

    public AudioMixerWindow(EditorApp app, Engine engine)
    {
        _app = app;
        _engine = engine;
    }

    /// <summary>開く (path = null ならプロジェクトのミキサー)</summary>
    public void Open(string? path)
    {
        _path = path;
        _editSnapshot = -1;
        Show = true;
        ImGui.SetWindowFocus("Audio Mixer");
    }

    // 編集しているミキサー
    private AudioMixer editing()
    {
        if (_path != null && _engine.Assets.TryLoadAudioMixer(_path) is { } asset) return asset;
        return _engine.Audio.Mixer;
    }

    private bool isActive(AudioMixer mixer) => ReferenceEquals(mixer, _engine.Audio.Mixer);

    /// <summary>再生を止めた時 : 再生中に変えた値を残すか聞く</summary>
    public void OnPlayStopped()
    {
        _dirty = false;   // 聞く前に自動で保存しない (Revert を選べるように)
        var mixer = _engine.Audio.Mixer;
        if (mixer.Path != null && _engine.Assets.IsAudioMixerModified(mixer)) _askKeep = true;
        _engine.Audio.TransitionTo(_editSnapshot >= 0 && _editSnapshot < mixer.Snapshots.Count ? mixer.Snapshots[_editSnapshot].Name : null);
    }

    public void Draw()
    {
        drawKeepPrompt();
        if (!Show) { saveIfDirty(); return; }
        ImGui.SetNextWindowSize(new Vector2(900, 560), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Audio Mixer", ref Show))
        {
            var mixer = editing();
            var changed = drawHeader(mixer);
            ImGui.Separator();
            if (isActive(mixer))
            {
                // メーター (全部のバスを 1 回で読む)
                _meters = _engine.Audio.GetBusMeters(editorMeters: true);
            }
            else _meters = Array.Empty<AudioBusMeter>();
            changed |= drawStrips(mixer);
            ImGui.Separator();
            changed |= drawDucking(mixer);
            if (changed)
            {
                mixer.Changed();
                _dirty = true;
            }
            if (_dirty && !ImGui.IsAnyItemActive()) saveIfDirty();
        }
        ImGui.End();
    }

    private void saveIfDirty()
    {
        if (!_dirty || _app.IsPlaying) return;
        _dirty = false;
        var mixer = editing();
        if (mixer.Path == null) return;   // 既定のミキサー (ファイルが無い) : Create Mixer Asset で書く
        try { _engine.Assets.SaveAudioMixer(mixer); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[AudioMixer] Could not save {mixer.Path} : {ex.Message}");
        }
    }

    private void drawKeepPrompt()
    {
        if (_askKeep)
        {
            ImGui.OpenPopup("Audio Mixer Changes");
            _askKeep = false;
        }
        if (!ImGui.BeginPopupModal("Audio Mixer Changes", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings)) return;
        ImGui.Text("The audio mixer was changed while playing.");
        ImGui.Text("Keep the changes? (Revert = back to the file)");
        if (ImGui.Button("Keep", new Vector2(120, 0)))
        {
            try { _engine.Assets.SaveAudioMixer(_engine.Audio.Mixer); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { Console.WriteLine($"[AudioMixer] {ex.Message}"); }
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Revert", new Vector2(120, 0)))
        {
            var n = _engine.Assets.RevertAudioMixers();
            Console.WriteLine($"[AudioMixer] Reverted {n} mixer(s)");
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    // ---------------------------------------------------------------------
    // 上 : ミキサー / スナップショット
    // ---------------------------------------------------------------------
    private bool drawHeader(AudioMixer mixer)
    {
        var changed = false;
        var active = isActive(mixer);
        ImGui.Text(mixer.Path ?? "(built-in default mixer)");
        ImGui.SameLine();
        if (mixer.Path == null)
        {
            if (ImGui.Button("Create Mixer Asset"))
            {
                // 今の値で Assets に作って、プロジェクトのミキサーにする
                if (_app.Project.CreateAudioMixer("Audio Mixer", mixer, AssetDatabase.AssetsFolder) is { } path)
                {
                    _app.ProjectSettingsWindow.SetMixer(path);
                    _path = null;
                }
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Save these buses as Assets/Audio Mixer.mixer.json and use it in Project Settings > Audio > Mixer");
        }
        else if (!active)
        {
            ImGui.TextColored(new Vector4(1.0f, 0.8f, 0.3f, 1.0f), "(not the project's mixer : not heard)");
            ImGui.SameLine();
            if (ImGui.Button("Use In Project")) { _app.ProjectSettingsWindow.SetMixer(mixer.Path); }
        }
        else ImGui.TextDisabled("(Project Settings > Audio > Mixer)");

        // 編集する値
        ImGui.SetNextItemWidth(200);
        var label = _editSnapshot >= 0 && _editSnapshot < mixer.Snapshots.Count ? $"Snapshot: {mixer.Snapshots[_editSnapshot].Name}" : "Mixer values";
        if (_editSnapshot >= mixer.Snapshots.Count) _editSnapshot = -1;
        if (ImGui.BeginCombo("Edit", label))
        {
            if (ImGui.Selectable("Mixer values", _editSnapshot < 0)) selectSnapshot(mixer, -1);
            for (int i = 0; i < mixer.Snapshots.Count; i++)
                if (ImGui.Selectable($"Snapshot: {mixer.Snapshots[i].Name}##s{i}", _editSnapshot == i)) selectSnapshot(mixer, i);
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Faders / effect values edit the mixer or the chosen snapshot (you hear the chosen one)");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110);
        ImGui.InputText("##newSnapshot", ref _newSnapshot, 64);
        ImGui.SameLine();
        if (ImGui.Button("+ Snapshot") && !string.IsNullOrWhiteSpace(_newSnapshot))
        {
            var name = _newSnapshot.Trim();
            for (int n = 2; mixer.FindSnapshot(name) != null; n++) name = $"{_newSnapshot.Trim()} {n}";
            mixer.Snapshots.Add(AudioSnapshot.Capture(mixer, name));
            changed = true;
            mixer.Changed();
            selectSnapshot(mixer, mixer.Snapshots.Count - 1);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Add a snapshot from the mixer values");
        if (_editSnapshot >= 0)
        {
            ImGui.SameLine();
            if (ImGui.Button("Delete Snapshot"))
            {
                mixer.Snapshots.RemoveAt(_editSnapshot);
                selectSnapshot(mixer, -1);
                changed = true;
            }
        }
        if (active && _app.IsPlaying && mixer.Snapshots.Count > 0)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(70);
            ImGui.DragFloat("s##transition", ref _transitionSeconds, 0.05f, 0.0f, 10.0f, "%.2f");
            ImGui.SameLine();
            if (ImGui.Button("Transition") && _editSnapshot >= 0) _engine.Audio.TransitionTo(mixer.Snapshots[_editSnapshot].Name, _transitionSeconds);
            ImGui.SameLine();
            ImGui.TextDisabled($"now: {_engine.Audio.CurrentSnapshot ?? "(mixer)"}");
        }

        // リバーブのゾーンのバス
        ImGui.SetNextItemWidth(160);
        if (ImGui.BeginCombo("Reverb Zone Bus", string.IsNullOrEmpty(mixer.ReverbZoneBus) ? "(none)" : mixer.ReverbZoneBus))
        {
            if (ImGui.Selectable("(none)", string.IsNullOrEmpty(mixer.ReverbZoneBus))) { mixer.ReverbZoneBus = ""; changed = true; }
            foreach (var bus in mixer.Buses.Where(b => b.Effects.Any(e => e.Type == AudioEffectType.Reverb)))
                if (ImGui.Selectable(bus.Name, bus.Name == mixer.ReverbZoneBus)) { mixer.ReverbZoneBus = bus.Name; changed = true; }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("AudioReverbZone sets the preset / strength of the first Reverb of this bus");
        if (active)
        {
            var zone = _engine.Audio.ReverbZone;
            ImGui.SameLine();
            ImGui.TextDisabled(zone.Present ? $"zone: {zone.Preset} {zone.Weight:P0}" : "no zones in the scene");
        }
        return changed;
    }

    private void selectSnapshot(AudioMixer mixer, int index)
    {
        _editSnapshot = index;
        // 選んだ値で鳴らす (プロジェクトのミキサーの時)
        if (isActive(mixer)) _engine.Audio.TransitionTo(index >= 0 ? mixer.Snapshots[index].Name : null);
    }

    // ---------------------------------------------------------------------
    // バスの帯
    // ---------------------------------------------------------------------
    private bool drawStrips(AudioMixer mixer)
    {
        var changed = false;
        var height = MathF.Max(260.0f, ImGui.GetContentRegionAvail().Y - 150.0f);
        if (!ImGui.BeginChild("##strips", new Vector2(0, height), ImGuiChildFlags.Borders, ImGuiWindowFlags.HorizontalScrollbar)) { ImGui.EndChild(); return false; }
        var snapshot = _editSnapshot >= 0 && _editSnapshot < mixer.Snapshots.Count ? mixer.Snapshots[_editSnapshot] : null;
        AudioBus? remove = null;
        var order = mixer.InTreeOrder();
        for (int i = 0; i < order.Count; i++)
        {
            var bus = order[i];
            ImGui.PushID(mixer.Buses.IndexOf(bus));
            if (i > 0) ImGui.SameLine();
            ImGui.BeginChild("##strip", new Vector2(StripWidth, 0), ImGuiChildFlags.Borders);
            changed |= drawStrip(mixer, bus, snapshot, ref remove);
            ImGui.EndChild();
            ImGui.PopID();
        }
        ImGui.SameLine();
        if (ImGui.Button("+ Bus", new Vector2(70, 0)))
        {
            var name = "Bus";
            for (int n = 2; mixer.Find(name) != null; n++) name = $"Bus {n}";
            mixer.Buses.Add(new AudioBus { Name = name, Parent = mixer.Root?.Name ?? "" });
            changed = true;
        }
        if (remove != null)
        {
            // 子は親へ、ダッキング / スナップショットからも外す
            var parent = mixer.ParentOf(remove)?.Name ?? "";
            foreach (var b in mixer.Buses) if (string.Equals(b.Parent, remove.Name, StringComparison.OrdinalIgnoreCase)) b.Parent = parent;
            mixer.Ducking.RemoveAll(d => string.Equals(d.Trigger, remove.Name, StringComparison.OrdinalIgnoreCase) || string.Equals(d.Target, remove.Name, StringComparison.OrdinalIgnoreCase));
            foreach (var s in mixer.Snapshots) s.Buses.RemoveAll(b => string.Equals(b.Bus, remove.Name, StringComparison.OrdinalIgnoreCase));
            mixer.Buses.Remove(remove);
            changed = true;
        }
        ImGui.EndChild();
        return changed;
    }

    private bool drawStrip(AudioMixer mixer, AudioBus bus, AudioSnapshot? snapshot, ref AudioBus? remove)
    {
        var changed = false;
        var isRoot = ReferenceEquals(bus, mixer.Root);
        // 名前 (変えると子 / ダッキング / スナップショットの名前も変える)
        var name = bus.Name;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##name", ref name, 64, ImGuiInputTextFlags.EnterReturnsTrue) && !string.IsNullOrWhiteSpace(name) && name != bus.Name && mixer.Find(name) == null)
        {
            renameBus(mixer, bus, name.Trim());
            changed = true;
        }
        // 親
        if (!isRoot)
        {
            ImGui.SetNextItemWidth(-1);
            var parent = mixer.ParentOf(bus);
            if (ImGui.BeginCombo("##parent", $"> {parent?.Name}"))
            {
                foreach (var candidate in mixer.Buses)
                {
                    if (ReferenceEquals(candidate, bus) || mixer.IsAncestorOf(bus, candidate)) continue;   // 自分の子孫は親にできない
                    if (ImGui.Selectable(candidate.Name, ReferenceEquals(candidate, parent))) { bus.Parent = candidate.Name; changed = true; }
                }
                ImGui.EndCombo();
            }
        }
        else ImGui.TextDisabled("(root)");

        // フェーダー + メーター
        var snapBus = snapshot?.Find(bus.Name);
        var db = snapBus?.VolumeDb ?? bus.VolumeDb;
        var faderHeight = 150.0f;
        if (ImGui.VSliderFloat("##fader", new Vector2(28, faderHeight), ref db, MinDb, MaxDb, ""))
        {
            if (snapshot != null)
            {
                snapBus ??= addSnapshotBus(snapshot, bus);
                snapBus.VolumeDb = db;
            }
            else bus.VolumeDb = db;
            changed = true;
        }
        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if (snapshot != null) (snapBus ??= addSnapshotBus(snapshot, bus)).VolumeDb = 0.0f;
            else bus.VolumeDb = 0.0f;
            changed = true;
        }
        ImGui.SameLine();
        drawMeter(bus.Name, new Vector2(16, faderHeight));
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.Text(db <= MinDb ? "-inf" : $"{db:+0.0;-0.0} dB");
        // Mute / Solo (ミキサーの値。スナップショットには入らない)
        changed |= toggle("M", ref bus.Mute, new Vector4(0.85f, 0.3f, 0.25f, 1.0f), "Mute");
        changed |= toggle("S", ref bus.Solo, new Vector4(0.9f, 0.75f, 0.2f, 1.0f), "Solo (only soloed buses and their parents / children are heard)");
        var meter = meterOf(bus.Name);
        if (meter.Bus != null) ImGui.TextDisabled($"{meter.RmsDb:0} dB");
        if (snapBus != null) ImGui.TextColored(new Vector4(0.5f, 0.8f, 1.0f, 1.0f), "snap");
        ImGui.EndGroup();

        // エフェクト
        ImGui.SeparatorText("Effects");
        int? removeEffect = null;
        for (int e = 0; e < bus.Effects.Count; e++)
        {
            var effect = bus.Effects[e];
            ImGui.PushID(e);
            var enabled = effect.Enabled;
            if (ImGui.Checkbox("##on", ref enabled)) { effect.Enabled = enabled; changed = true; }
            ImGui.SameLine();
            var open = ImGui.TreeNodeEx(effect.ToString(), ImGuiTreeNodeFlags.SpanAvailWidth);
            if (ImGui.BeginPopupContextItem())
            {
                if (ImGui.MenuItem("Remove")) removeEffect = e;
                if (e > 0 && ImGui.MenuItem("Move Up")) { (bus.Effects[e - 1], bus.Effects[e]) = (bus.Effects[e], bus.Effects[e - 1]); changed = true; }
                if (e < bus.Effects.Count - 1 && ImGui.MenuItem("Move Down")) { (bus.Effects[e + 1], bus.Effects[e]) = (bus.Effects[e], bus.Effects[e + 1]); changed = true; }
                ImGui.EndPopup();
            }
            if (open)
            {
                changed |= drawEffectParams(bus, e, snapshot);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (removeEffect is { } r)
        {
            bus.Effects.RemoveAt(r);
            foreach (var s in mixer.Snapshots) if (s.Find(bus.Name) is { } sb && r < sb.Effects.Count) sb.Effects.RemoveAt(r);
            changed = true;
        }
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##addEffect", "+ Effect"))
        {
            foreach (var type in Enum.GetValues<AudioEffectType>())
            {
                if (type == AudioEffectType.None) continue;
                if (ImGui.Selectable(type.ToString()))
                {
                    bus.Effects.Add(AudioEffect.Create(type));
                    changed = true;
                }
                if (type == AudioEffectType.Reverb && ImGui.IsItemHovered()) ImGui.SetTooltip("XAudio2 reverb (this bus becomes stereo). Usually on a bus that sounds are sent to");
            }
            ImGui.EndCombo();
        }
        if (!isRoot && ImGui.SmallButton("Delete Bus")) remove = bus;
        return changed;
    }

    private static AudioSnapshotBus addSnapshotBus(AudioSnapshot snapshot, AudioBus bus)
    {
        var sb = new AudioSnapshotBus { Bus = bus.Name, VolumeDb = bus.VolumeDb, Effects = bus.Effects.Select(e => (float[])e.Params.Clone()).ToList() };
        snapshot.Buses.Add(sb);
        return sb;
    }

    private bool drawEffectParams(AudioBus bus, int index, AudioSnapshot? snapshot)
    {
        var effect = bus.Effects[index];
        var info = AudioEffect.ParamsOf(effect.Type);
        var snapBus = snapshot?.Find(bus.Name);
        float[] values = effect.Params;
        if (snapBus != null && index < snapBus.Effects.Count && snapBus.Effects[index]?.Length == info.Length) values = snapBus.Effects[index];
        var changed = false;
        for (int k = 0; k < info.Length; k++)
        {
            var p = info[k];
            var v = k < values.Length ? values[k] : p.Default;
            var edited = false;
            ImGui.SetNextItemWidth(-1);
            if (effect.Type == AudioEffectType.Reverb && k == 0)
            {
                var preset = (ReverbPreset)Math.Clamp((int)v, 0, (int)ReverbPreset.Plate);
                if (ImGui.BeginCombo($"##p{k}", preset.ToString()))
                {
                    foreach (var option in Enum.GetValues<ReverbPreset>())
                        if (ImGui.Selectable(option.ToString(), option == preset)) { v = (int)option; edited = true; }
                    ImGui.EndCombo();
                }
            }
            else if (ImGui.SliderFloat($"##p{k}", ref v, p.Min, p.Max, $"{p.Name}: {p.Format}", p.Name.Contains("Hz") || p.Name.Contains("ms") ? ImGuiSliderFlags.Logarithmic : ImGuiSliderFlags.None))
            {
                if (p.Integer) v = MathF.Round(v);
                edited = true;
            }
            if (!edited) continue;
            if (snapshot != null)
            {
                snapBus ??= addSnapshotBus(snapshot, bus);
                while (snapBus.Effects.Count <= index) snapBus.Effects.Add((float[])bus.Effects[snapBus.Effects.Count].Params.Clone());
                if (snapBus.Effects[index] == null || snapBus.Effects[index].Length != info.Length) snapBus.Effects[index] = (float[])effect.Params.Clone();
                snapBus.Effects[index][k] = v;
                values = snapBus.Effects[index];
            }
            else
            {
                if (effect.Params.Length != info.Length) effect.Params = info.Select(i => i.Default).ToArray();
                effect.Params[k] = v;
            }
            changed = true;
        }
        return changed;
    }

    private static void renameBus(AudioMixer mixer, AudioBus bus, string name)
    {
        var old = bus.Name;
        foreach (var b in mixer.Buses) if (string.Equals(b.Parent, old, StringComparison.OrdinalIgnoreCase)) b.Parent = name;
        foreach (var d in mixer.Ducking)
        {
            if (string.Equals(d.Trigger, old, StringComparison.OrdinalIgnoreCase)) d.Trigger = name;
            if (string.Equals(d.Target, old, StringComparison.OrdinalIgnoreCase)) d.Target = name;
        }
        foreach (var s in mixer.Snapshots) foreach (var b in s.Buses) if (string.Equals(b.Bus, old, StringComparison.OrdinalIgnoreCase)) b.Bus = name;
        if (string.Equals(mixer.ReverbZoneBus, old, StringComparison.OrdinalIgnoreCase)) mixer.ReverbZoneBus = name;
        bus.Name = name;
    }

    private static bool toggle(string label, ref bool value, Vector4 onColor, string tooltip)
    {
        if (value) ImGui.PushStyleColor(ImGuiCol.Button, onColor);
        var clicked = ImGui.Button(label, new Vector2(26, 0));
        if (value) ImGui.PopStyleColor();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
        if (clicked) value = !value;
        return clicked;
    }

    private AudioBusMeter meterOf(string bus)
    {
        foreach (var m in _meters) if (string.Equals(m.Bus, bus, StringComparison.OrdinalIgnoreCase)) return m;
        return default;
    }

    // メーター : RMS (緑) とピーク (線。1.5 秒残す)。-60〜+6 dB
    private void drawMeter(string bus, Vector2 size)
    {
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, min + size, 0xFF181818);
        static float frac(float db) => Math.Clamp((db + 60.0f) / 66.0f, 0.0f, 1.0f);
        var m = meterOf(bus);
        if (m.Bus == null) { draw.AddRect(min, min + size, 0xFF404040); return; }
        var rms = frac(m.RmsDb);
        var color = m.RmsDb > -3.0f ? 0xFF3040E0u : m.RmsDb > -12.0f ? 0xFF30C0E0u : 0xFF40C040u;
        draw.AddRectFilled(new Vector2(min.X, min.Y + size.Y * (1 - rms)), min + size, color);
        var now = ImGui.GetTime();
        if (!_peakHold.TryGetValue(bus, out var hold) || m.Peak >= hold.Peak || now - hold.Time > 1.5) _peakHold[bus] = hold = (m.Peak, now);
        var holdDb = hold.Peak > 1e-6f ? 20.0f * MathF.Log10(hold.Peak) : -120.0f;
        var y = min.Y + size.Y * (1 - frac(holdDb));
        draw.AddLine(new Vector2(min.X, y), new Vector2(min.X + size.X, y), holdDb > 0.0f ? 0xFF2020FFu : 0xFFE0E0E0u, 2.0f);
        // 0 dB の線
        var zero = min.Y + size.Y * (1 - frac(0.0f));
        draw.AddLine(new Vector2(min.X, zero), new Vector2(min.X + size.X, zero), 0x80FFFFFF);
        draw.AddRect(min, min + size, 0xFF404040);
    }

    // ---------------------------------------------------------------------
    // ダッキング
    // ---------------------------------------------------------------------
    private bool drawDucking(AudioMixer mixer)
    {
        var changed = false;
        ImGui.Text("Ducking");
        ImGui.SameLine();
        if (ImGui.SmallButton("+ Rule"))
        {
            mixer.Ducking.Add(new AudioDucking());
            changed = true;
        }
        if (mixer.Ducking.Count == 0) { ImGui.SameLine(); ImGui.TextDisabled("(lower a bus while another bus is sounding, e.g. Music while Voice plays)"); return changed; }
        if (!ImGui.BeginTable("##ducking", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp)) return changed;
        foreach (var h in new[] { "Trigger", "Target", "Amount dB", "Threshold dB", "Attack s", "Release s", "" }) ImGui.TableSetupColumn(h);
        ImGui.TableHeadersRow();
        int? remove = null;
        for (int i = 0; i < mixer.Ducking.Count; i++)
        {
            var rule = mixer.Ducking[i];
            ImGui.PushID(i);
            ImGui.TableNextRow();
            ImGui.TableNextColumn(); changed |= busCombo("##trigger", mixer, ref rule.Trigger);
            ImGui.TableNextColumn(); changed |= busCombo("##target", mixer, ref rule.Target);
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1); changed |= ImGui.DragFloat("##amount", ref rule.AmountDb, 0.1f, -60.0f, 0.0f, "%.1f");
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1); changed |= ImGui.DragFloat("##threshold", ref rule.ThresholdDb, 0.2f, -80.0f, 0.0f, "%.1f");
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1); changed |= ImGui.DragFloat("##attack", ref rule.Attack, 0.005f, 0.0f, 5.0f, "%.3f");
            ImGui.TableNextColumn(); ImGui.SetNextItemWidth(-1); changed |= ImGui.DragFloat("##release", ref rule.Release, 0.01f, 0.0f, 10.0f, "%.2f");
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("x")) remove = i;
            if (isActive(mixer) && _engine.Audio.MixerRunning)
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"{_engine.Audio.GetBusDuckDb(rule.Target):0.0}");
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
        if (remove is { } r) { mixer.Ducking.RemoveAt(r); changed = true; }
        return changed;
    }

    private static bool busCombo(string id, AudioMixer mixer, ref string value)
    {
        var changed = false;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo(id, string.IsNullOrEmpty(value) ? "(none)" : value))
        {
            foreach (var bus in mixer.Buses)
                if (ImGui.Selectable(bus.Name, bus.Name == value)) { value = bus.Name; changed = true; }
            ImGui.EndCombo();
        }
        return changed;
    }
}
