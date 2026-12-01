namespace GameEngine;

// ==========================================================================
// カットシーンのアセット (v3.1 CS1。.cutscene.json)
//   同じパスは同じインスタンス。ファイルが変わったら同じインスタンスの中身を差し替える (Version が上がる → 再生中の物は結び直す)
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, Cutscene> _cutscenes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>カットシーンを読む。同じパスは同じインスタンス</summary>
    public Cutscene LoadCutscene(string path)
    {
        (path, var file) = resolve(path);
        if (_cutscenes.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load cutscene: {path}", path);
        var asset = Cutscene.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8), path);
        _cutscenes.Add(path, asset);
        return asset;
    }

    /// <summary>ファイルが変わった時 : 読み直す (同じインスタンスの中身を差し替える)</summary>
    public bool ReloadCutscene(string path)
    {
        (path, var file) = resolve(path);
        if (!_cutscenes.TryGetValue(path, out var asset) || !File.Exists(file)) return false;
        try { asset.SetJson(File.ReadAllText(file, System.Text.Encoding.UTF8)); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[Assets] Cutscene not reloaded : {path} ({ex.Message})");
            return false;
        }
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>読み込み済みなら返す</summary>
    public Cutscene? FindLoadedCutscene(string path)
    {
        (path, _) = resolve(path);
        return _cutscenes.TryGetValue(path, out var asset) ? asset : null;
    }

    public IEnumerable<Cutscene> LoadedCutscenes => _cutscenes.Values;

    /// <summary>アセットをファイルに書く (エディター / ツール)。パスの無い物は書けない</summary>
    public void SaveCutscene(Cutscene asset)
    {
        if (string.IsNullOrEmpty(asset.Path)) throw new InvalidOperationException("The cutscene has no path.");
        var (key, file) = resolve(asset.Path);
        NoteOwnWrite(file);
        File.WriteAllText(file, asset.ToJson(), new System.Text.UTF8Encoding(false));
        _cutscenes.TryAdd(key, asset);
    }
}
