namespace GameEngine;

// ==========================================================================
// v5.5 VX5 : VFX のグラフ (.vfxgraph.json)。同じパスは同じインスタンス。ファイルが変わったら中身を差し替える (別のスレッドでコンパイルし直す)
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, VfxGraphAsset> _vfxGraphs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>VFX のグラフを読む (コンパイルは別のスレッドで始まる)。同じパスは同じインスタンス (読めなければ例外)</summary>
    public VfxGraphAsset LoadVfxGraph(string path)
    {
        (path, var file) = resolve(path);
        if (_vfxGraphs.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load VFX graph: {path}", path);
        var asset = new VfxGraphAsset(path) { KernelCacheFolder = VfxKernelCacheFolder };   // v5.8 VX8
        asset.SetJson(File.ReadAllText(file, System.Text.Encoding.UTF8));
        _vfxGraphs.Add(path, asset);
        return asset;
    }

    /// <summary>読めなければ null (理由は Console)</summary>
    public VfxGraphAsset? TryLoadVfxGraph(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return LoadVfxGraph(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException)
        {
            Console.WriteLine($"[Assets] VFX graph not loaded : {path} ({ex.Message})");
            return null;
        }
    }

    /// <summary>ファイルが変わった時 : 同じインスタンスの中身を差し替える (読んだ事が無ければ何もしない)</summary>
    public bool ReloadVfxGraph(string path)
    {
        (path, var file) = resolve(path);
        if (!_vfxGraphs.TryGetValue(path, out var asset) || !File.Exists(file)) return false;
        try
        {
            var json = File.ReadAllText(file, System.Text.Encoding.UTF8);
            if (json == asset.SourceText) return asset.Error == null;   // 同じ中身 (グラフの窓が保存して作り直し済み)
            asset.SetJson(json);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Console.WriteLine($"[Assets] VFX graph not reloaded : {path} ({ex.Message})");
            return false;
        }
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>終わったコンパイルを受け取る (メインのスレッド。VisualEffectSystem が毎フレーム呼ぶ)</summary>
    public void PollVfxGraphs()
    {
        foreach (var graph in _vfxGraphs.Values) graph.Poll(this);
    }

    public IEnumerable<VfxGraphAsset> LoadedVfxGraphs => _vfxGraphs.Values;

    /// <summary>v5.8 VX8 : グラフのカーネル (DXIL) のキャッシュ (Library/VfxKernels/鍵.bin。Build Game が写す)</summary>
    internal string? VfxKernelCacheFolder => _database != null ? System.IO.Path.Combine(_database.ProjectRoot, "Library", "VfxKernels") : null;

    /// <summary>アセットのパス → 読むファイル (Point Cache の画像など)</summary>
    public string ResolveFile(string path) => resolve(path).File;
}
