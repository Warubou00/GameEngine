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

    /// <summary>
    /// v3.4 : 別のスレッドで読む (ファイルを読む + JSON / bin を解く)。戻り値の IsDone を見て、終わったら Result で受け取る (メインのスレッドで)。
    /// 読み込み済みならすぐ終わる。同じパスを LoadCutscene で先に読んだ時は、そのインスタンスが Result になる (同じパスは同じインスタンス)
    /// ※ ショット / アニメ / 音 / プレハブは、再生で初めて使う時に読む (このメソッドでは読まない)
    /// </summary>
    public CutsceneLoad LoadCutsceneAsync(string path)
    {
        (path, var file) = resolveCutscene(path);
        if (_cutscenes.TryGetValue(path, out var cached)) return new CutsceneLoad(this, path, Task.FromResult(cached));
        var key = path;
        var task = Task.Run(() =>
        {
            if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load cutscene: {key}", key);
            return Cutscene.FromBytes(File.ReadAllBytes(file), key);
        });
        return new CutsceneLoad(this, key, task);
    }

    // 別のスレッドで読んだ物を覚える (先に同じパスを読んでいればそちら)
    internal Cutscene AdoptCutscene(string key, Cutscene loaded)
    {
        if (_cutscenes.TryGetValue(key, out var existing)) return existing;
        _cutscenes.Add(key, loaded);
        return loaded;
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

/// <summary>v3.4 : カットシーンの非同期の読み込み (AssetManager.LoadCutsceneAsync)</summary>
public sealed class CutsceneLoad
{
    private readonly AssetManager _owner;
    private readonly string _path;
    private Cutscene? _result;

    internal CutsceneLoad(AssetManager owner, string path, Task<Cutscene> task)
    {
        _owner = owner;
        _path = path;
        Task = task;
    }

    public string Path => _path;
    /// <summary>読み込みの Task (await もできる。続きはスレッドプールで動くことがあるので、World を触る時は Result をメインのスレッドで)</summary>
    public Task<Cutscene> Task { get; }
    public bool IsDone => Task.IsCompleted;
    /// <summary>失敗した理由 (無ければ null)</summary>
    public Exception? Error => Task.IsFaulted ? Task.Exception?.GetBaseException() : null;

    /// <summary>読んだカットシーン (まだ / 失敗なら null)。メインのスレッドで呼ぶ (AssetManager に覚える)</summary>
    public Cutscene? Result
    {
        get
        {
            if (_result != null) return _result;
            if (!Task.IsCompletedSuccessfully) return null;
            _result = _owner.AdoptCutscene(_path, Task.Result);
            return _result;
        }
    }
}
