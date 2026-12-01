namespace GameEngine;

// ==========================================================================
// カットシーンのアセット (v3.1 CS1。.cutscene.json)
//   同じパスは同じインスタンス。ファイルが変わったら同じインスタンスの中身を差し替える (Version が上がる → 再生中の物は結び直す)
//   v3.2 CS2 : 書き出したゲームは .cutscene.bin (CutsceneBinary) を読む。パスは今まで通り .cutscene.json で良い (.bin のパスでも同じ物)
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, Cutscene> _cutscenes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>カットシーンを読む。同じパスは同じインスタンス</summary>
    public Cutscene LoadCutscene(string path)
    {
        (path, var file) = resolveCutscene(path);
        if (_cutscenes.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load cutscene: {path}", path);
        var asset = Cutscene.FromBytes(File.ReadAllBytes(file), path);
        _cutscenes.Add(path, asset);
        return asset;
    }

    /// <summary>ファイルが変わった時 : 読み直す (同じインスタンスの中身を差し替える)</summary>
    public bool ReloadCutscene(string path)
    {
        (path, var file) = resolveCutscene(path);
        if (!_cutscenes.TryGetValue(path, out var asset) || !File.Exists(file)) return false;
        try { asset.ReplaceWith(Cutscene.FromBytes(File.ReadAllBytes(file), path)); }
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
        (path, _) = resolveCutscene(path);
        return _cutscenes.TryGetValue(path, out var asset) ? asset : null;
    }

    public IEnumerable<Cutscene> LoadedCutscenes => _cutscenes.Values;

    // .cutscene.bin のパスは .cutscene.json の名前で覚える。.json が無く隣に .bin があれば bin を読む (書き出したゲーム)
    private (string Key, string File) resolveCutscene(string path)
    {
        (path, var file) = resolve(path);
        if (path.EndsWith(CutsceneBinary.Extension, StringComparison.OrdinalIgnoreCase)) return (CutsceneBinary.JsonPathOf(path), file);
        if (!File.Exists(file) && CutsceneBinary.BinaryPathOf(file) is var binary && File.Exists(binary)) return (path, binary);
        return (path, file);
    }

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
