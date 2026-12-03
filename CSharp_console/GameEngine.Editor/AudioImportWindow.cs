using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v4.6 (SD6) : 音の取り込みの設定をまとめて変える (Project のフォルダーの右クリック > Audio Import Settings...)
//   - そのフォルダー (と下のフォルダー) の音 (.wav / .ogg) の一覧と今の設定
//   - 変える項目にチェックを付けた物 (Load Type / Build Format / Force Mono) だけ、チェックを付けた音に書く (ループ点はそのまま)
//   - 書いた音は読み直す (鳴っていた物は止まる)。変わらない音は書かない
// ==========================================================================
internal sealed class AudioImportWindow
{
    private readonly Engine _engine;
    private readonly AssetDatabase _database;
    public bool Show;
    public string Folder = AssetDatabase.AssetsFolder;
    public bool IncludeSubfolders = true;

    // 変える値 (チェックの付いた物だけ)
    public bool ChangeLoadType, ChangeBuildFormat, ChangeForceMono;
    public SoundLoadType LoadType = SoundLoadType.Auto;
    public SoundBuildFormat BuildFormat = SoundBuildFormat.Auto;
    public bool ForceMono;
    private readonly HashSet<string> _unchecked = new(StringComparer.OrdinalIgnoreCase);
    private string _message = "";
    // 一覧に出す今の設定 (.meta を毎フレーム読まないように。開いた時 / 書いた時 / 2 秒ごとに読み直す)
    private readonly Dictionary<string, SoundImportSettings> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Diagnostics.Stopwatch _cacheAge = System.Diagnostics.Stopwatch.StartNew();

    public AudioImportWindow(Engine engine, AssetDatabase database)
    {
        _engine = engine;
        _database = database;
    }

    public void Open(string folder)
    {
        Folder = folder;
        Show = true;
        _unchecked.Clear();
        _cache.Clear();
        _message = "";
    }

    private SoundImportSettings settingsOf(string path)
    {
        if (_cacheAge.Elapsed.TotalSeconds > 2) { _cache.Clear(); _cacheAge.Restart(); }
        if (!_cache.TryGetValue(path, out var settings)) _cache[path] = settings = _engine.Assets.GetSoundImportSettings(path);
        return settings;
    }

    /// <summary>そのフォルダーの音 (パスの順)</summary>
    internal List<string> SoundsInFolder() => _database.Entries
        .Where(e => e.Kind == AssetKind.Sound && (IncludeSubfolders ? e.Path.StartsWith(Folder + "/", StringComparison.OrdinalIgnoreCase)
                                                                     : string.Equals(parentOf(e.Path), Folder, StringComparison.OrdinalIgnoreCase)))
        .Select(e => e.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();

    private static string parentOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

    /// <summary>チェックの付いた音に、チェックの付いた項目を書く。戻り値 = 書いた音の数</summary>
    internal int Apply()
    {
        var written = 0;
        foreach (var path in SoundsInFolder())
        {
            if (_unchecked.Contains(path)) continue;
            var current = _engine.Assets.GetSoundImportSettings(path);
            var next = current.Clone();
            if (ChangeLoadType) next.LoadType = LoadType;
            if (ChangeBuildFormat) next.BuildFormat = BuildFormat;
            if (ChangeForceMono) next.ForceMono = ForceMono;
            if (next.SameAs(current)) continue;
            if (_engine.Assets.SetSoundImportSettings(path, next)) written++;
            else Console.WriteLine($"[Assets] Cannot write the import settings of {path}");
        }
        _cache.Clear();
        _message = $"Wrote {written} sound(s)";
        Console.WriteLine($"[Assets] Audio import settings : {_message.ToLowerInvariant()} in {Folder}");
        return written;
    }

    /// <summary>確認 / テスト用 : その音を変える一覧から外す / 戻す</summary>
    internal void SetChecked(string path, bool on)
    {
        if (on) _unchecked.Remove(path); else _unchecked.Add(path);
    }

    public void Draw()
    {
        if (!Show) return;
        ImGui.SetNextWindowSize(new Vector2(640, 460), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Audio Import Settings", ref Show)) { ImGui.End(); return; }
        ImGui.Text($"Folder : {Folder}");
        ImGui.SameLine();
        ImGui.Checkbox("Include subfolders", ref IncludeSubfolders);
        var sounds = SoundsInFolder();
        ImGui.SeparatorText("Change (only the checked items)");
        ImGui.Checkbox("##loadType", ref ChangeLoadType);
        ImGui.SameLine();
        ImGui.BeginDisabled(!ChangeLoadType);
        var loadType = (int)LoadType;
        if (ImGui.Combo("Load Type", ref loadType, "Auto (> 10 s: Stream)\0Decompress\0Compressed\0Stream\0")) LoadType = (SoundLoadType)loadType;
        ImGui.EndDisabled();
        ImGui.Checkbox("##buildFormat", ref ChangeBuildFormat);
        ImGui.SameLine();
        ImGui.BeginDisabled(!ChangeBuildFormat);
        var buildFormat = (int)BuildFormat;
        if (ImGui.Combo("Build Format", ref buildFormat, "Auto (streamed WAV: ADPCM)\0Original\0ADPCM\0")) BuildFormat = (SoundBuildFormat)buildFormat;
        ImGui.EndDisabled();
        ImGui.Checkbox("##forceMono", ref ChangeForceMono);
        ImGui.SameLine();
        ImGui.BeginDisabled(!ChangeForceMono);
        ImGui.Checkbox("Force Mono (build)", ref ForceMono);
        ImGui.EndDisabled();
        ImGui.TextDisabled("Loop points stay as they are (they are per sound).");

        var selected = sounds.Count(p => !_unchecked.Contains(p));
        ImGui.BeginDisabled(selected == 0 || !(ChangeLoadType || ChangeBuildFormat || ChangeForceMono));
        if (ImGui.Button($"Apply to {selected} sound(s)")) Apply();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextDisabled(_message);

        ImGui.SeparatorText($"Sounds ({sounds.Count})");
        if (ImGui.SmallButton("All")) _unchecked.Clear();
        ImGui.SameLine();
        if (ImGui.SmallButton("None")) foreach (var p in sounds) _unchecked.Add(p);
        if (ImGui.BeginTable("##importSounds", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                             new Vector2(0, MathF.Max(100, ImGui.GetContentRegionAvail().Y))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 24);
            ImGui.TableSetupColumn("Sound", ImGuiTableColumnFlags.WidthStretch, 2.5f);
            ImGui.TableSetupColumn("Load Type", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("Build", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("Mono", ImGuiTableColumnFlags.WidthStretch, 0.5f);
            ImGui.TableHeadersRow();
            foreach (var path in sounds)
            {
                var settings = settingsOf(path);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var on = !_unchecked.Contains(path);
                if (ImGui.Checkbox($"##{path}", ref on)) SetChecked(path, on);
                ImGui.TableNextColumn(); ImGui.Text(path.StartsWith(Folder + "/") ? path[(Folder.Length + 1)..] : path);
                ImGui.TableNextColumn(); ImGui.Text(settings.LoadType.ToString());
                ImGui.TableNextColumn(); ImGui.Text(settings.BuildFormat.ToString());
                ImGui.TableNextColumn(); ImGui.Text(settings.ForceMono ? "yes" : "");
            }
            ImGui.EndTable();
        }
        ImGui.End();
    }
}
