using System.Numerics;
using System.Runtime.CompilerServices;
using GameEngine.Rendering;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v2.5 : インスペクターのポストプロセスのプロファイル (.postprocess.json。Unity の Volume Profile と同じ形)
//   - エフェクトごとに折りたたみ。チェックで on / off、× で外す
//   - 項目ごとの左のチェック = 「上書きする」(外すと、混ぜる前の値 (既定 / 前の Volume) のまま。値は灰色)
//   - Add Effect : エンジン共通のエフェクト / プロジェクトの C# のエフェクト / プロジェクトの .posteffect.hlsl
//   - 触り終わったらファイルに書く。元に戻せる (PostProcessProfileEdit。シーンの未保存の印は付けない)
//   - 再生中に変えた値はファイルに書かない (止めるとファイルの値に戻る)
// ==========================================================================
internal sealed partial class Inspector
{
    private string? _ppPath;
    private string? _ppSnapshot;
    private int     _ppSeenVersion;
    private int     _ppInstance;
    private bool    _ppDirty;

    internal string? EditingPostProcessPath => _ppPath;

    public void DrawPostProcessProfile(string path, bool playing)
    {
        PostProcessProfile profile;
        try
        {
            profile = _engine.Assets.LoadPostProcessProfile(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            FlushPostProcessProfile();
            _ppPath = null;
            ImGui.TextDisabled(path);
            ImGui.PushTextWrapPos();
            ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.4f, 1.0f), ex.Message);
            ImGui.PopTextWrapPos();
            return;
        }
        var instance = RuntimeHelpers.GetHashCode(profile);
        if (_ppPath != path)
        {
            FlushPostProcessProfile();
            beginPostProcess(path, profile);
        }
        else if (instance != _ppInstance || (profile.Version != _ppSeenVersion && !_ppDirty))
        {
            beginPostProcess(path, profile);
        }

        ImGui.Text(Path.GetFileName(path));
        ImGui.TextDisabled(path);
        ImGui.TextDisabled("Post Process Profile : use it from Camera > Post Process Profile or Volume > Profile");
        if (playing) ImGui.TextColored(new Vector4(1.0f, 0.75f, 0.3f, 1.0f), "Playing : changes are not saved (the file values come back on Stop).");
        ImGui.Separator();

        var changed = false;
        for (int i = 0; i < profile.Effects.Count; i++)
        {
            var entry = profile.Effects[i];
            ImGui.PushID(i);
            if (drawProfileEffect(entry, out var remove)) changed = true;
            if (remove)
            {
                profile.Effects.RemoveAt(i);
                changed = true;
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }

        ImGui.Spacing();
        if (ImGui.Button("Add Effect", new Vector2(-1, 0))) ImGui.OpenPopup("##addPostEffect");
        if (ImGui.BeginPopup("##addPostEffect"))
        {
            if (drawAddEffectMenu(profile)) changed = true;
            ImGui.EndPopup();
        }

        if (changed)
        {
            profile.MarkChanged();
            _ppSeenVersion = profile.Version;
            _ppDirty = true;
        }
        if (_ppDirty && !playing && !ImGui.IsAnyItemActive()) FlushPostProcessProfile();
    }

    // 1 つのエフェクト。戻り値 = 変えたか
    private bool drawProfileEffect(PostProcessProfileEffect entry, out bool remove)
    {
        remove = false;
        var changed = false;
        var definition = PostEffectRegistry.Resolve(entry);
        var label = definition?.Name ?? (entry.Shader ?? entry.Type);
        var enabled = entry.Enabled;
        if (ImGui.Checkbox("##enabled", ref enabled)) { entry.Enabled = enabled; changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Use this effect");
        ImGui.SameLine();
        var open = ImGui.CollapsingHeader($"{label}###effect", ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.AllowOverlap);
        ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - 22);
        if (ImGui.SmallButton("x")) remove = true;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove this effect from the profile");
        if (!open) return changed;

        if (definition == null)
        {
            ImGui.TextColored(new Vector4(1.0f, 0.6f, 0.3f, 1.0f), entry.Shader != null ? $"Shader not found : {entry.Shader}" : $"Effect not found : {entry.Type}");
            ImGui.TextDisabled("The values are kept in the file (check the script / shader).");
            return changed;
        }
        if (definition.Shader is { Error: { } error })
        {
            ImGui.PushTextWrapPos();
            ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.4f, 1.0f), error);
            ImGui.PopTextWrapPos();
        }
        ImGui.TextDisabled($"{definition.Point}  (order {definition.Order}){(definition.BuiltIn ? "" : definition.Shader != null ? "  shader" : "  project")}");
        if (ImGui.SmallButton("All")) { foreach (var f in definition.Fields) if (!entry.Overrides.ContainsKey(f.Name) && f.Default != null) entry.SetOverride(f.Name, f.Default); changed = true; }
        ImGui.SameLine();
        if (ImGui.SmallButton("None")) { entry.Overrides.Clear(); changed = true; }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stop overriding every value (the values before this profile are used)");

        foreach (var field in definition.Fields)
        {
            ImGui.PushID(field.Name);
            if (field.Header != null) ImGui.SeparatorText(field.Header);
            var overridden = entry.Overrides.ContainsKey(field.Name);
            if (ImGui.Checkbox("##override", ref overridden))
            {
                if (overridden) { if (definition.GetValue(entry, field.Name) is { } v) entry.SetOverride(field.Name, v); }
                else entry.ClearOverride(field.Name);
                changed = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Override this value");
            ImGui.SameLine();
            if (!overridden) ImGui.BeginDisabled();
            var value = definition.GetValue(entry, field.Name);
            if (drawValue(field.Name, field.ValueType, ref value, field.Range, Entity.Null) && value != null && overridden)
            {
                entry.SetOverride(field.Name, value);
                changed = true;
            }
            if (!overridden) ImGui.EndDisabled();
            if (field.Tooltip != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(field.Tooltip);
            ImGui.PopID();
        }
        ImGui.Spacing();
        return changed;
    }

    // Add Effect のメニュー (名前の / で入れ子)。戻り値 = 足したか
    private bool drawAddEffectMenu(PostProcessProfile profile)
    {
        var added = false;
        var known = PostEffectRegistry.Known;
        ImGui.TextDisabled("Engine");
        foreach (var d in known.Where(d => d.BuiltIn)) added |= addItem(profile, d.Name, d.Name, null);
        var project = known.Where(d => !d.BuiltIn).ToList();
        var shaders = AssetDatabase.Current?.Entries.Where(e => e.Kind == AssetKind.PostEffectShader && _engine.Assets.LoadPostEffectShader(e.Path)?.IsEffect == true)   // v2.8 : C# 用のシェーダーは出さない
                          .OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList() ?? new();
        if (project.Count > 0 || shaders.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextDisabled("Project");
            foreach (var d in project) added |= addItem(profile, d.Name, d.Name, null);
            foreach (var s in shaders) added |= addItem(profile, $"{Path.GetFileName(s.Path)}  (shader)", "Shader", s.Path);
        }
        else
        {
            ImGui.Separator();
            ImGui.TextDisabled("Project effects : a PostEffect<T> class with [PostEffect] in Scripts,");
            ImGui.TextDisabled("or a .posteffect.hlsl file (Create > Post Effect Shader)");
        }
        return added;
    }

    private static bool addItem(PostProcessProfile profile, string label, string type, string? shader)
    {
        var exists = profile.Find(type, shader) != null;
        if (!ImGui.MenuItem(label, "", false, !exists)) return false;
        profile.Add(type, shader);
        return true;
    }

    private void beginPostProcess(string path, PostProcessProfile profile)
    {
        _ppPath = path;
        _ppSnapshot = profile.ToJson();
        _ppSeenVersion = profile.Version;
        _ppInstance = RuntimeHelpers.GetHashCode(profile);
        _ppDirty = false;
    }

    /// <summary>変えたプロファイルをファイルに書き、元に戻す記録を積む</summary>
    public void FlushPostProcessProfile()
    {
        if (!_ppDirty || _ppPath == null) return;
        _ppDirty = false;
        PostProcessProfile profile;
        try { profile = _engine.Assets.LoadPostProcessProfile(_ppPath); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { return; }
        try
        {
            var after = profile.ToJson();
            if (after == _ppSnapshot) return;
            _engine.Assets.SavePostProcessProfile(profile);
            _undo.Record(new PostProcessProfileEdit(_ppPath, _ppSnapshot ?? after, after));
            _ppSnapshot = after;
            _ppSeenVersion = profile.Version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[PostProcess] Save failed {_ppPath} : {ex.Message}");
        }
    }

    /// <summary>再生を止めた時 : 今の編集を捨てる (値はファイルの物に戻す)</summary>
    public void ResetPostProcessEditing()
    {
        _ppPath = null;
        _ppDirty = false;
        _ppSnapshot = null;
    }

    /// <summary>確認用 : Inspector で変えたのと同じに扱う (触り終わったら書く)</summary>
    internal bool EditPostProcessForTest(Action<PostProcessProfile> edit)
    {
        if (_ppPath == null) return false;
        var profile = _engine.Assets.LoadPostProcessProfile(_ppPath);
        edit(profile);
        profile.MarkChanged();
        _ppSeenVersion = profile.Version;
        _ppDirty = true;
        return true;
    }
}

// v2.5 : プロファイル (.postprocess.json) の変更。前 / 後の JSON を同じインスタンスに入れ、ファイルにも書く
internal sealed class PostProcessProfileEdit : EditCommand
{
    public readonly string Path;
    public readonly string Before;
    public readonly string After;

    public PostProcessProfileEdit(string path, string before, string after)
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
            var profile = assets.LoadPostProcessProfile(Path);
            profile.SetJson(json);
            assets.SavePostProcessProfile(profile);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[PostProcess] Undo / Redo failed {Path} : {ex.Message}");
        }
    }
}
