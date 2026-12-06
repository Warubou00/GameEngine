using System.Numerics;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v5.6 VX6 : SDF (.sdf.json)。同じパスは同じインスタンス。読んだ時に別のスレッドで格子を作る (キャッシュは Library/Sdf)
//   ファイルが変わったら同じインスタンスで作り直す。出来た物は VisualEffectSystem が PollSdfs で受け取る
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, SdfAsset> _sdfs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>SDF のキャッシュの場所 (プロジェクトの Library/Sdf。プロジェクトが無ければ null = 作るだけ)</summary>
    internal string? SdfCacheFolder => _database != null ? System.IO.Path.Combine(_database.ProjectRoot, "Library", "Sdf") : null;

    /// <summary>SDF を読む (格子は別のスレッドで作り始める。出来るまで Data は null)。同じパスは同じインスタンス (読めなければ例外)</summary>
    public SdfAsset LoadSdf(string path)
    {
        (path, var file) = resolve(path);
        if (_sdfs.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load SDF: {path}", path);
        var asset = SdfAsset.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8), path);
        _sdfs.Add(path, asset);
        asset.StartBake(this);
        return asset;
    }

    /// <summary>読めなければ null (理由は Console)</summary>
    public SdfAsset? TryLoadSdf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return LoadSdf(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[Assets] SDF not loaded : {path} ({ex.Message})");
            return null;
        }
    }

    /// <summary>ファイルが変わった時 : 同じインスタンスで作り直す (読んだ事が無ければ何もしない)</summary>
    public bool ReloadSdf(string path)
    {
        (path, var file) = resolve(path);
        if (!_sdfs.TryGetValue(path, out var asset) || !File.Exists(file)) return false;
        try
        {
            var json = File.ReadAllText(file, System.Text.Encoding.UTF8);
            if (json == asset.ToJson() && asset.Data != null) return true;
            asset.SetJson(json);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[Assets] SDF not reloaded : {path} ({ex.Message})");
            return false;
        }
        asset.StartBake(this);
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>SDF をファイルに書いて作り直す (エディター)</summary>
    public void SaveSdf(SdfAsset asset)
    {
        if (string.IsNullOrEmpty(asset.Path)) throw new InvalidOperationException("The SDF has no path.");
        var (key, file) = resolve(asset.Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file))!);
        NoteOwnWrite(file);
        File.WriteAllText(file, asset.ToJson(), new System.Text.UTF8Encoding(false));
        _sdfs[key] = asset;
        asset.StartBake(this);
    }

    /// <summary>出来た格子を受け取る (メインのスレッド。VisualEffectSystem が毎フレーム呼ぶ)</summary>
    public void PollSdfs()
    {
        foreach (var sdf in _sdfs.Values) sdf.Poll(this);
    }

    public IEnumerable<SdfAsset> LoadedSdfs => _sdfs.Values;

    /// <summary>SDF の形の三角形 (モデルの空間)。プリミティブは CPU で作り、モデルは C++ から読む (メインのスレッド)</summary>
    internal unsafe (Vector3[] Positions, uint[] Indices) GetSdfGeometry(string modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) throw new ArgumentException("No model.");
        if (Primitives.TryParse(modelPath, out var shape, out var segments))
        {
            var mesh = Primitives.Build(shape, segments);
            return (mesh.Positions.ToArray(), mesh.Indices.ToArray());
        }
        var model = LoadModel(modelPath);
        if (!NativeMethods.Renderer_GetModelGeometry(model.Handle, null, 0, null, 0, out var vertexCount, out var indexCount) || indexCount < 3)
            throw new InvalidOperationException($"The model has no geometry: {modelPath}");
        var positions = new Vector3[vertexCount];
        var indices = new uint[indexCount];
        fixed (Vector3* p = positions)
        fixed (uint* i = indices)
        {
            NativeMethods.Renderer_GetModelGeometry(model.Handle, (float*)p, vertexCount, i, indexCount, out _, out _);
        }
        return (positions, indices);
    }
}
