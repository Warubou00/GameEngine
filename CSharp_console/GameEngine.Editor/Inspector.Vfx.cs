using System.Numerics;
using System.Runtime.CompilerServices;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v5.1 VX1 : VFX の Inspector
//   - VisualEffect (コンポーネント) : ▶ Play / ■ Stop / Restart / Pause、状態 (出しているか / 生きている粒の数 / 時間)、
//                                    パラメーターをその場で変える (確認用。保存しない。SetFloat と同じ)
//   - ParticleEmitter : "Convert to Visual Effect" (同じ見た目の .vfx.json を作り、VisualEffect に置き換える。元に戻せる)
//   - .vfx.json (アセット) : 汎用の Inspector (エミッターの一覧と有効 / 無効、JSON をそのまま書き換えて Apply)
//                            ▶ でシーンビューの注視点に出して確かめる (Vfx.PlayAt)。VFX Editor (グラフの窓) は VX2
// ==========================================================================
internal sealed partial class Inspector
{
    /// <summary>▶ で出す位置 (エディターがシーンビューの注視点を渡す)</summary>
    public Func<Vector3>? VfxPreviewPosition;
    /// <summary>v5.2 VX2 : Open in VFX Editor</summary>
    public Action<string>? OpenVisualEffect;

    private string? _vfxPath;
    private int     _vfxInstance;
    private int     _vfxSeenChange = -1;
    private string  _vfxText = "";
    private string? _vfxError;
    private VfxHandle _vfxPreview;

    // ---------------------------------------------------------------------
    // VisualEffect (コンポーネント)
    // ---------------------------------------------------------------------
    private void drawVisualEffectInfo(Entity entity)
    {
        var effect = World.Get<VisualEffect>(entity);
        if (effect.Asset == null)
        {
            ImGui.TextDisabled("Put a .vfx.json in Asset (Assets > Create > Visual Effect).");
            return;
        }
        if (ImGui.Button("▶ Play")) effect.Play();
        ImGui.SameLine();
        if (ImGui.Button("■ Stop")) effect.Stop();
        ImGui.SameLine();
        if (ImGui.Button("Restart")) effect.Restart();
        if (OpenVisualEffect != null && effect.Asset.Path is { Length: > 0 } vfxPath) { ImGui.SameLine(); if (ImGui.Button("Edit")) OpenVisualEffect(vfxPath); }   // v5.2 VX2
        ImGui.SameLine();
        if (ImGui.Button(effect.IsPlaying || !effect.IsAlive ? "Pause" : "Resume"))
        {
            if (effect.IsPlaying) effect.Pause(); else effect.Resume();
        }
        var state = effect.IsPlaying ? "Playing" : effect.IsAlive ? "Stopped (particles remain)" : "Stopped";
        ImGui.TextDisabled($"{state}  |  time {effect.Time:0.00} s  |  particles {effect.AliveCount}  |  emitters {effect.Asset.Emitters.Count}");
        if (!_engine.Graphics.Vfx.Enabled) ImGui.TextColored(new Vector4(1.0f, 0.75f, 0.3f, 1.0f), "Graphics.Vfx.Enabled is off.");

        var parameters = effect.Asset.Parameters;
        if (parameters.Count == 0) return;
        if (!ImGui.TreeNode("Parameters (preview, not saved)")) return;
        foreach (var p in parameters)
        {
            ImGui.PushID(p.Name);
            var value = VisualEffectPreviewValue(entity, p);
            switch (p.Type)
            {
                case VfxParameterType.Float:
                    if (ImGui.DragFloat(p.Name, ref value.X, 0.05f)) effect.SetFloat(p.Name, value.X);
                    break;
                case VfxParameterType.Vector3:
                {
                    var v = new Vector3(value.X, value.Y, value.Z);
                    if (ImGui.DragFloat3(p.Name, ref v, 0.05f)) effect.SetVector(p.Name, v);
                    value = new Vector4(v, 0.0f);
                    break;
                }
                case VfxParameterType.Color:
                    if (ImGui.ColorEdit4(p.Name, ref value, ImGuiColorEditFlags.HDR | ImGuiColorEditFlags.Float)) effect.SetColor(p.Name, value);
                    break;
                case VfxParameterType.Bool:
                {
                    var b = value.X != 0.0f;
                    if (ImGui.Checkbox(p.Name, ref b)) effect.SetBool(p.Name, b);
                    value.X = b ? 1.0f : 0.0f;
                    break;
                }
            }
            _vfxPreviewValues[(entity, p.Name)] = value;
            ImGui.PopID();
        }
        if (ImGui.SmallButton("Reset Parameters"))
        {
            effect.ResetParameters();
            foreach (var p in parameters) _vfxPreviewValues.Remove((entity, p.Name));
        }
        ImGui.TreePop();
    }

    private readonly Dictionary<(Entity, string), Vector4> _vfxPreviewValues = new();
    private Vector4 VisualEffectPreviewValue(Entity entity, VfxParameter p) =>
        _vfxPreviewValues.TryGetValue((entity, p.Name), out var v) ? v : p.Value;

    // ---------------------------------------------------------------------
    // ParticleEmitter → VisualEffect
    // ---------------------------------------------------------------------
    private void drawParticleEmitterInfo(Entity entity)
    {
        if (ImGui.Button("Convert to Visual Effect")) ConvertToVisualEffect(entity);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Make Assets/VFX/<name>.vfx.json with the same look and replace this ParticleEmitter with a VisualEffect (Ctrl+Z to undo).");
    }

    /// <summary>ParticleEmitter を同じ見た目の VFX のアセットにして、VisualEffect に置き換える。戻り値 = 作ったアセットのパス (失敗は null)</summary>
    public string? ConvertToVisualEffect(Entity entity)
    {
        if (!World.IsAlive(entity) || !World.Has<ParticleEmitter>(entity)) return null;
        var emitter = World.Get<ParticleEmitter>(entity);
        var name = World.Has<EntityInfo>(entity) ? World.Get<EntityInfo>(entity).Name : "Particles";
        if (string.IsNullOrWhiteSpace(name)) name = "Particles";
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        var asset = VisualEffectAsset.FromParticleEmitter(emitter, name, _engine.Graphics.Particles.SoftDistance);

        string path;
        VisualEffectAsset loaded;
        try
        {
            var database = AssetDatabase.Current ?? throw new InvalidOperationException("No project.");
            path = $"Assets/VFX/{name}{VisualEffectAsset.Extension}";
            for (int i = 1; File.Exists(database.FullPath(path)); i++) path = $"Assets/VFX/{name} {i}{VisualEffectAsset.Extension}";
            var file = database.FullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            _engine.Assets.NoteOwnWrite(file);
            File.WriteAllText(file, asset.ToJson(), new System.Text.UTF8Encoding(false));
            database.Refresh();
            loaded = _engine.Assets.LoadVisualEffect(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[VFX] Convert failed : {ex.Message}");
            return null;
        }

        var id = EditorWorld.IdOf(World, entity);
        var edit = new CompoundEdit($"Convert {name} to Visual Effect");
        var particleBefore = SceneSerializer.SaveComponent(World, entity, typeof(ParticleEmitter));
        World.Add(entity, new VisualEffect(loaded));
        edit.Commands.Add(new ComponentEdit(id, typeof(VisualEffect), null, SceneSerializer.SaveComponent(World, entity, typeof(VisualEffect))));
        World.Remove<ParticleEmitter>(entity);
        edit.Commands.Add(new ComponentEdit(id, typeof(ParticleEmitter), particleBefore, null));
        _undo.Record(edit);
        Console.WriteLine($"[VFX] Converted {name} : {path}");
        return path;
    }

    // ---------------------------------------------------------------------
    // .vfx.json (アセット)
    // ---------------------------------------------------------------------
    public void DrawVisualEffectAsset(string path, bool playing)
    {
        VisualEffectAsset asset;
        try { asset = _engine.Assets.LoadVisualEffect(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            _vfxPath = null;
            ImGui.TextDisabled(path);
            ImGui.PushTextWrapPos();
            ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.4f, 1.0f), ex.Message);
            ImGui.PopTextWrapPos();
            return;
        }
        var instance = RuntimeHelpers.GetHashCode(asset);
        if (_vfxPath != path || instance != _vfxInstance || asset.ChangeCount != _vfxSeenChange)
        {
            if (_vfxPath != path && _vfxPreview.IsValid) { _vfxPreview.Stop(); _vfxPreview = default; }
            _vfxPath = path;
            _vfxInstance = instance;
            _vfxSeenChange = asset.ChangeCount;
            _vfxText = asset.ToJson().Replace("\r\n", "\n");
            _vfxError = null;
        }

        ImGui.Text(Path.GetFileName(path));
        ImGui.TextDisabled(path);
        ImGui.TextDisabled("Visual Effect : put it on a VisualEffect component, or Vfx.PlayAt(asset, position)");
        if (OpenVisualEffect != null && ImGui.Button("Open in VFX Editor")) OpenVisualEffect(path);   // v5.2 VX2
        if (playing) ImGui.TextColored(new Vector4(1.0f, 0.75f, 0.3f, 1.0f), "Playing : changes are not saved (the file values come back on Stop).");
        ImGui.Separator();

        // ---------- 確かめる ----------
        if (ImGui.Button("▶ Preview"))
        {
            if (_vfxPreview.IsValid) _vfxPreview.Stop();
            _vfxPreview = Vfx.PlayAt(asset, VfxPreviewPosition?.Invoke() ?? Vector3.Zero);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Play it once at the scene view's pivot (loops keep playing until ■).");
        ImGui.SameLine();
        if (ImGui.Button("■ Stop")) { _vfxPreview.Stop(); _vfxPreview = default; }
        ImGui.SameLine();
        ImGui.TextDisabled(_vfxPreview.IsValid && _vfxPreview.IsAlive ? $"particles {_vfxPreview.AliveCount}" : "");

        // ---------- エミッター ----------
        string? beforeToggle = null;
        ImGui.SeparatorText($"Emitters ({asset.Emitters.Count})");
        for (int i = 0; i < asset.Emitters.Count; i++)
        {
            var e = asset.Emitters[i];
            ImGui.PushID(i);
            var enabled = e.Enabled;
            if (ImGui.Checkbox("##enabled", ref enabled))
            {
                beforeToggle ??= asset.ToJson();   // 変える前 (元に戻す記録)
                e.Enabled = enabled;
            }
            ImGui.SameLine();
            ImGui.Text(e.Name);
            ImGui.SameLine();
            var texture = string.IsNullOrEmpty(e.Render.Texture) ? e.Render.Shape.ToString() : Path.GetFileName(e.Render.Texture);
            ImGui.TextDisabled($"rate {e.Spawn.Rate}  bursts {e.Spawn.Bursts.Count}  life {e.Initialize.Lifetime}  {e.Initialize.Shape}  {e.Render.Blend}  {e.Render.Facing}  {texture}");
            ImGui.PopID();
        }
        if (asset.Parameters.Count > 0)
        {
            ImGui.SeparatorText($"Parameters ({asset.Parameters.Count})");
            foreach (var p in asset.Parameters) ImGui.BulletText($"{p.Name} : {p.Type} = {formatParameter(p)}");
        }

        // ---------- JSON (汎用) ----------
        ImGui.SeparatorText("JSON");
        ImGui.InputTextMultiline("##vfxjson", ref _vfxText, 1 << 20, new Vector2(-1, MathF.Max(240.0f, ImGui.GetContentRegionAvail().Y - 40.0f)), ImGuiInputTextFlags.AllowTabInput);
        if (ImGui.Button("Apply"))
        {
            try
            {
                var before = asset.ToJson();
                asset.SetJson(_vfxText);
                saveVisualEffect(asset, before, playing);
                _vfxError = null;
            }
            catch (System.Text.Json.JsonException ex) { _vfxError = ex.Message; }
        }
        ImGui.SameLine();
        if (ImGui.Button("Revert")) { _vfxText = asset.ToJson().Replace("\r\n", "\n"); _vfxError = null; }
        if (_vfxError != null)
        {
            ImGui.PushTextWrapPos();
            ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.4f, 1.0f), _vfxError);
            ImGui.PopTextWrapPos();
        }

        if (beforeToggle != null)
        {
            asset.Changed();
            saveVisualEffect(asset, beforeToggle, playing);
        }
    }

    private static string formatParameter(VfxParameter p) => p.Type switch
    {
        VfxParameterType.Float   => $"{p.Value.X:0.###}",
        VfxParameterType.Vector3 => $"({p.Value.X:0.##}, {p.Value.Y:0.##}, {p.Value.Z:0.##})",
        VfxParameterType.Color   => $"({p.Value.X:0.##}, {p.Value.Y:0.##}, {p.Value.Z:0.##}, {p.Value.W:0.##})",
        _                        => p.Value.X != 0.0f ? "true" : "false",
    };

    private void saveVisualEffect(VisualEffectAsset asset, string? before, bool playing)
    {
        _vfxSeenChange = asset.ChangeCount;
        _vfxText = asset.ToJson().Replace("\r\n", "\n");
        if (playing || _vfxPath == null) return;
        try
        {
            var after = asset.ToJson();
            _engine.Assets.SaveVisualEffect(asset);
            if (before != null && before != after) _undo.Record(new VisualEffectEdit(_vfxPath, before, after));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[VFX] Save failed {_vfxPath} : {ex.Message}");
        }
    }

    /// <summary>確認用 : ▶ と同じに出す</summary>
    internal VfxHandle PreviewVisualEffectForTest(VisualEffectAsset asset, Vector3 position)
    {
        _vfxPreview = Vfx.PlayAt(asset, position);
        return _vfxPreview;
    }
}

internal sealed class VisualEffectEdit : EditCommand
{
    public readonly string Path;
    public readonly string Before;
    public readonly string After;

    public VisualEffectEdit(string path, string before, string after)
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
            var asset = assets.LoadVisualEffect(Path);
            asset.SetJson(json);
            assets.SaveVisualEffect(asset);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[VFX] Undo / Redo failed {Path} : {ex.Message}");
        }
    }
}
