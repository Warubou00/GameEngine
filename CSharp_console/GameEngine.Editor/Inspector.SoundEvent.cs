using System.Numerics;
using System.Runtime.CompilerServices;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v4.5 (SD5) : 音のイベント (.soundevent.json) の Inspector
//   - Mode / 中の音の表 (音 / 重み / 音量 / ピッチ / 遅らせる / Switch の値) / 揺らぎ / Output (バス) / Loop / Priority
//   - 数の上限と奪い方 / Cooldown / フェード / Switch のパラメーター / 3D (Min / Max / Rolloff)
//   - 試聴 : 選び方と揺らぎで 1 つ選んで鳴らす (SoundPreview。ピッチと遅らせるのは試聴では使わない)
//   - 触り終わったらファイルに書く (Ctrl+Z で戻せる。再生中は書かない)
// ==========================================================================
internal sealed partial class Inspector
{
    private string? _sePath;
    private string? _seSnapshot;
    private int     _seSeenVersion;
    private int     _seInstance;
    private bool    _seDirty;
    private string  _sePreviewText = "";

    internal string? EditingSoundEventPath => _sePath;

    public void DrawSoundEvent(string path, bool playing)
    {
        SoundEvent ev;
        try { ev = _engine.Assets.LoadSoundEvent(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            FlushSoundEvent();
            _sePath = null;
            ImGui.TextDisabled(path);
            ImGui.PushTextWrapPos();
            ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.4f, 1.0f), ex.Message);
            ImGui.PopTextWrapPos();
            return;
        }
        var instance = RuntimeHelpers.GetHashCode(ev);
        if (_sePath != path)
        {
            FlushSoundEvent();
            beginSoundEvent(path, ev);
        }
        else if (instance != _seInstance || (ev.Version != _seSeenVersion && !_seDirty))
        {
            beginSoundEvent(path, ev);
        }

        ImGui.Text(Path.GetFileName(path));
        ImGui.TextDisabled(path);
        ImGui.TextDisabled("Sound Event : use it from AudioSource > Event, Audio.PlayOneShot or Audio.PlayMusic");
        if (playing) ImGui.TextColored(new Vector4(1.0f, 0.75f, 0.3f, 1.0f), "Playing : changes are not saved (the file values come back on Stop).");
        ImGui.Separator();

        var changed = drawSoundEventBody(ev);
        if (changed)
        {
            ev.Changed();
            _seSeenVersion = ev.Version;
            _seDirty = true;
        }
        if (_seDirty && !playing && !ImGui.IsAnyItemActive()) FlushSoundEvent();
    }

    private bool drawSoundEventBody(SoundEvent ev)
    {
        var changed = false;
        // ---------- 選び方 ----------
        var mode = (int)ev.Mode;
        if (ImGui.Combo("Mode", ref mode, "Single\0Random\0Sequence\0Layer\0Switch\0")) { ev.Mode = (SoundEventMode)mode; changed = true; }
        tooltip("Single: the first sound.  Random: by weight.  Sequence: in order.  Layer: all together.  Switch: the sound whose Switch Value is nearest to the parameter.");
        if (ev.Mode == SoundEventMode.Random)
        {
            var avoid = ev.AvoidRepeat;
            if (ImGui.DragInt("Avoid Repeat", ref avoid, 0.05f, 0, 16)) { ev.AvoidRepeat = Math.Clamp(avoid, 0, 16); changed = true; }
            tooltip("Do not pick the last N sounds again (when there are more sounds than N).");
        }
        if (ev.Mode == SoundEventMode.Switch)
        {
            var parameter = ev.Parameter;
            if (ImGui.InputText("Parameter", ref parameter, 64)) { ev.Parameter = parameter; changed = true; }
            tooltip("Audio.SetParameter(name, value) chooses the sound.");
            if (!string.IsNullOrEmpty(ev.Parameter)) { ImGui.SameLine(); ImGui.TextDisabled($"= {_engine.Audio.GetParameter(ev.Parameter):0.##}"); }
        }

        // ---------- 中の音 ----------
        ImGui.SeparatorText($"Sounds ({ev.Entries.Count})");
        var showSwitch = ev.Mode == SoundEventMode.Switch;
        var showWeight = ev.Mode == SoundEventMode.Random;
        int? remove = null;
        var columns = 5 + (showWeight ? 1 : 0) + (showSwitch ? 1 : 0);
        if (ImGui.BeginTable("##seEntries", columns, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Sound", ImGuiTableColumnFlags.WidthStretch, 3.0f);
            if (showWeight) ImGui.TableSetupColumn("Weight", ImGuiTableColumnFlags.WidthStretch, 0.8f);
            ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.WidthStretch, 0.8f);
            ImGui.TableSetupColumn("Pitch", ImGuiTableColumnFlags.WidthStretch, 0.8f);
            ImGui.TableSetupColumn("Delay", ImGuiTableColumnFlags.WidthStretch, 0.8f);
            if (showSwitch) ImGui.TableSetupColumn("Switch", ImGuiTableColumnFlags.WidthStretch, 0.8f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 22.0f);
            ImGui.TableHeadersRow();
            var totalWeight = ev.Entries.Sum(e => MathF.Max(0.0f, e.Weight));
            for (int i = 0; i < ev.Entries.Count; i++)
            {
                var entry = ev.Entries[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                var sound = entry.Sound;
                if (ImGui.InputText("##sound", ref sound, 260)) { entry.Sound = sound; changed = true; }
                if (ImGui.BeginDragDropTarget())
                {
                    if (ProjectPanel.AcceptDrop(AssetKind.Sound) is { } dropped) { entry.Sound = dropped.Path; changed = true; }
                    ImGui.EndDragDropTarget();
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(string.IsNullOrEmpty(entry.Sound) ? "Drag a sound (.wav / .ogg) from Project" : entry.Sound);
                if (showWeight)
                {
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(-1);
                    var weight = entry.Weight;
                    if (ImGui.DragFloat("##weight", ref weight, 0.05f, 0.0f, 1000.0f, "%.2f")) { entry.Weight = MathF.Max(0.0f, weight); changed = true; }
                    if (ImGui.IsItemHovered() && totalWeight > 0.0f) ImGui.SetTooltip($"{MathF.Max(0.0f, entry.Weight) / totalWeight * 100.0f:0.#} % (before Avoid Repeat)");
                }
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                var volume = entry.Volume;
                if (ImGui.DragFloat("##volume", ref volume, 0.01f, 0.0f, 4.0f, "%.2f")) { entry.Volume = Math.Clamp(volume, 0.0f, 4.0f); changed = true; }
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                var pitch = entry.Pitch;
                if (ImGui.DragFloat("##pitch", ref pitch, 0.01f, 0.1f, 4.0f, "%.2f")) { entry.Pitch = Math.Clamp(pitch, 0.1f, 4.0f); changed = true; }
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                var delay = entry.Delay;
                if (ImGui.DragFloat("##delay", ref delay, 0.01f, 0.0f, 30.0f, "%.2f s")) { entry.Delay = Math.Clamp(delay, 0.0f, 30.0f); changed = true; }
                if (showSwitch)
                {
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(-1);
                    var sw = entry.SwitchValue;
                    if (ImGui.DragFloat("##switch", ref sw, 0.05f)) { entry.SwitchValue = sw; changed = true; }
                }
                ImGui.TableNextColumn();
                if (ImGui.SmallButton("x")) remove = i;
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (remove is { } r) { ev.Entries.RemoveAt(r); changed = true; }
        if (ImGui.Button("Add Sound##seAdd")) { ev.Entries.Add(new SoundEventEntry()); changed = true; }
        ImGui.SameLine();
        ImGui.Button("Drop sounds here##seDrop", new Vector2(-1, 0));
        if (ImGui.BeginDragDropTarget())
        {
            if (ProjectPanel.AcceptDrop(AssetKind.Sound) is { } dropped) { ev.Entries.Add(new SoundEventEntry { Sound = dropped.Path }); changed = true; }
            ImGui.EndDragDropTarget();
        }

        // ---------- 試聴 ----------
        var previewing = SoundPreview.IsPlaying;
        if (ImGui.Button(previewing ? "Stop##sePreview" : "Play##sePreview"))
        {
            if (previewing) SoundPreview.Stop();
            else PreviewSoundEvent(ev);
        }
        ImGui.SameLine();
        ImGui.TextDisabled(_sePreviewText);

        // ---------- 揺らぎ ----------
        ImGui.SeparatorText("Variation");
        var vol = new Vector2(ev.VolumeMin, ev.VolumeMax);
        if (ImGui.DragFloat2("Volume (min / max)", ref vol, 0.01f, 0.0f, 4.0f, "%.2f"))
        {
            ev.VolumeMin = Math.Clamp(vol.X, 0.0f, 4.0f);
            ev.VolumeMax = Math.Clamp(MathF.Max(vol.Y, ev.VolumeMin), 0.0f, 4.0f);
            changed = true;
        }
        var pit = new Vector2(ev.PitchMin, ev.PitchMax);
        if (ImGui.DragFloat2("Pitch (min / max)", ref pit, 0.01f, 0.1f, 4.0f, "%.2f"))
        {
            ev.PitchMin = Math.Clamp(pit.X, 0.1f, 4.0f);
            ev.PitchMax = Math.Clamp(MathF.Max(pit.Y, ev.PitchMin), 0.1f, 4.0f);
            changed = true;
        }
        tooltip("A random value between min and max is multiplied every time the event plays.");

        // ---------- 出力 ----------
        ImGui.SeparatorText("Output");
        object? busValue = null;
        if (drawAudioBus("Output", ref busValue, ev.Output) && busValue is string bus) { ev.Output = bus; changed = true; }
        tooltip("Empty: SFX (or Music for Audio.PlayMusic / the AudioSource's Output when played from an AudioSource).");
        var loop = ev.Loop;
        if (ImGui.Checkbox("Loop", ref loop)) { ev.Loop = loop; changed = true; }
        var priority = ev.Priority;
        if (ImGui.DragInt("Priority", ref priority, 0.2f, -1, 256)) { ev.Priority = Math.Clamp(priority, -1, 256); changed = true; }
        tooltip("-1: the AudioSource's Priority (128 without an AudioSource). 0 = most important.");

        // ---------- 数 / 間隔 / フェード ----------
        ImGui.SeparatorText("Instances");
        var max = ev.MaxInstances;
        if (ImGui.DragInt("Max Instances", ref max, 0.05f, 0, 64)) { ev.MaxInstances = Math.Clamp(max, 0, 64); changed = true; }
        tooltip("0 = no limit. When the limit is reached, Steal decides what happens.");
        if (ev.MaxInstances > 0)
        {
            var steal = (int)ev.Steal;
            if (ImGui.Combo("Steal", ref steal, "Oldest\0Quietest\0None (do not play)\0")) { ev.Steal = (SoundEventSteal)steal; changed = true; }
        }
        var cooldown = ev.Cooldown;
        if (ImGui.DragFloat("Cooldown (s)", ref cooldown, 0.01f, 0.0f, 60.0f, "%.2f")) { ev.Cooldown = Math.Clamp(cooldown, 0.0f, 60.0f); changed = true; }
        tooltip("Requests within this many seconds after the last play are ignored.");
        var fadeIn = ev.FadeIn;
        if (ImGui.DragFloat("Fade In (s)", ref fadeIn, 0.01f, 0.0f, 60.0f, "%.2f")) { ev.FadeIn = Math.Clamp(fadeIn, 0.0f, 60.0f); changed = true; }
        var fadeOut = ev.FadeOut;
        if (ImGui.DragFloat("Fade Out (s)", ref fadeOut, 0.01f, 0.0f, 60.0f, "%.2f")) { ev.FadeOut = Math.Clamp(fadeOut, 0.0f, 60.0f); changed = true; }
        tooltip("Used by AudioSource.Stop() for the event's sounds.");

        // ---------- 3D ----------
        ImGui.SeparatorText("3D (Audio.PlayOneShot with a position)");
        var minDistance = ev.MinDistance;
        if (ImGui.DragFloat("Min Distance", ref minDistance, 0.05f, 0.01f, 10000.0f, "%.2f")) { ev.MinDistance = Math.Clamp(minDistance, 0.01f, 10000.0f); changed = true; }
        var maxDistance = ev.MaxDistance;
        if (ImGui.DragFloat("Max Distance", ref maxDistance, 0.1f, 0.01f, 100000.0f, "%.1f")) { ev.MaxDistance = Math.Clamp(MathF.Max(maxDistance, ev.MinDistance), 0.01f, 100000.0f); changed = true; }
        var rolloff = (int)ev.Rolloff;
        var names = Enum.GetNames<AudioRolloff>();
        if (ImGui.Combo("Rolloff", ref rolloff, string.Join('\0', names) + "\0")) { ev.Rolloff = (AudioRolloff)rolloff; changed = true; }
        return changed;
    }

    /// <summary>試聴 : 選び方と揺らぎで 1 つ選んで鳴らす。戻り値 = 選んだ番号 (鳴らせなければ -1)</summary>
    internal int PreviewSoundEvent(SoundEvent ev)
    {
        _engine.Assets.Bind(ev);
        var chosen = ev.Choose(_engine.Audio.GetParameter(ev.Parameter));
        if (chosen.Length == 0) { _sePreviewText = "No sound to play"; return -1; }
        var (volume, _) = ev.RollVariation();
        var index = chosen[0];
        var clip = ev.ClipOf(index);
        var old = SoundPreview.Volume;
        SoundPreview.Volume = volume * Math.Max(0.0f, ev.Entries[index].Volume);
        var ok = SoundPreview.Play(clip, 0.0f, ev.Loop);
        SoundPreview.Volume = old;
        _sePreviewText = ok ? $"#{index + 1} {Path.GetFileName(ev.Entries[index].Sound)}  volume {volume * ev.Entries[index].Volume:0.00}" +
                              (chosen.Length > 1 ? $"  (Layer: the preview plays the first of {chosen.Length})" : "")
                            : $"Cannot play #{index + 1} {ev.Entries[index].Sound}";
        return ok ? index : -1;
    }

    private void beginSoundEvent(string path, SoundEvent ev)
    {
        _sePath = path;
        _seSnapshot = ev.ToJson();
        _seSeenVersion = ev.Version;
        _seInstance = RuntimeHelpers.GetHashCode(ev);
        _seDirty = false;
    }

    /// <summary>変えた音のイベントをファイルに書き、元に戻す記録を積む</summary>
    public void FlushSoundEvent()
    {
        if (!_seDirty || _sePath == null) return;
        _seDirty = false;
        SoundEvent ev;
        try { ev = _engine.Assets.LoadSoundEvent(_sePath); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidOperationException) { return; }
        try
        {
            var after = ev.ToJson();
            if (after == _seSnapshot) return;
            _engine.Assets.SaveSoundEvent(ev);
            _undo.Record(new SoundEventEdit(_sePath, _seSnapshot ?? after, after));
            _seSnapshot = after;
            _seSeenVersion = ev.Version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[SoundEvent] Save failed {_sePath} : {ex.Message}");
        }
    }

    /// <summary>再生を止めた時 : 今の編集を捨てる</summary>
    public void ResetSoundEventEditing()
    {
        _sePath = null;
        _seDirty = false;
        _seSnapshot = null;
    }

    /// <summary>確認用 : Inspector で変えたのと同じに扱う (触り終わったら書く)</summary>
    internal bool EditSoundEventForTest(Action<SoundEvent> edit)
    {
        if (_sePath == null) return false;
        var ev = _engine.Assets.LoadSoundEvent(_sePath);
        edit(ev);
        ev.Changed();
        _seSeenVersion = ev.Version;
        _seDirty = true;
        return true;
    }
}

internal sealed class SoundEventEdit : EditCommand
{
    public readonly string Path;
    public readonly string Before;
    public readonly string After;

    public SoundEventEdit(string path, string before, string after)
    {
        Path = path; Before = before; After = after;
    }

    public override string Name => $"Edit {System.IO.Path.GetFileName(Path)}";
    public override bool AffectsScene => false;
    public override void Undo(World world, AssetManager assets) => apply(assets, Before);
    public override void Redo(World world, AssetManager assets) => apply(assets, After);

    private void apply(AssetManager assets, string json)
    {
        try
        {
            var ev = assets.LoadSoundEvent(Path);
            ev.SetJson(json);
            assets.SaveSoundEvent(ev);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[SoundEvent] Undo / Redo failed {Path} : {ex.Message}");
        }
    }
}
