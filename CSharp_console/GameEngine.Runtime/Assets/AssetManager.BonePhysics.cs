namespace GameEngine;

// ==========================================================================
// v6.3 BP1 : 揺れもののアセット (.bonephysics.json) の読み込み
//   同じパスは同じ BonePhysicsAsset を返す (使っている BonePhysics は同じ物を見ている)
//   読み直すと中身を差し替えて Version が上がる → 使っている BonePhysics は次のフレームでインスタンスを作り直す
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, BonePhysicsAsset> _bonePhysicsAssets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>揺れもののアセットを読む。同じパスは同じ BonePhysicsAsset を返す (読めなければ例外)</summary>
    public BonePhysicsAsset LoadBonePhysics(string path)
    {
        (path, var file) = resolve(path);
        if (_bonePhysicsAssets.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load bone physics asset: {path}", path);
        var asset = BonePhysicsAsset.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8), path);
        _bonePhysicsAssets.Add(path, asset);
        return asset;
    }

    /// <summary>ファイルが変わった時 : 読み直す (同じ BonePhysicsAsset の中身を差し替える)</summary>
    public bool ReloadBonePhysics(string path)
    {
        (path, var file) = resolve(path);
        if (!_bonePhysicsAssets.TryGetValue(path, out var asset) || !File.Exists(file)) return false;
        try { asset.SetJson(File.ReadAllText(file, System.Text.Encoding.UTF8)); }
        catch (System.Text.Json.JsonException ex) { Console.WriteLine($"[BonePhysics] {path} : {ex.Message}"); return false; }
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>読み込み済みなら返す (エディターが保存した物を差し替えるため)</summary>
    public BonePhysicsAsset? FindLoadedBonePhysics(string path)
    {
        (path, _) = resolve(path);
        return _bonePhysicsAssets.TryGetValue(path, out var asset) ? asset : null;
    }

    public IEnumerable<BonePhysicsAsset> LoadedBonePhysics => _bonePhysicsAssets.Values;
}
