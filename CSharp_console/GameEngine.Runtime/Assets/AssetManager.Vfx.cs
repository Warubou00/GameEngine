namespace GameEngine;

// ==========================================================================
// v5.1 VX1 : VFX のアセット (.vfx.json)。同じパスは同じインスタンス。ファイルが変わったら中身を差し替える
//   テクスチャ (Render.Texture) は VisualEffectSystem が LoadSpriteTexture で読む (同じ画像は 1 枚)
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, VisualEffectAsset> _visualEffects = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>VFX のアセットを読む。同じパスは同じインスタンス (読めなければ例外)</summary>
    public VisualEffectAsset LoadVisualEffect(string path)
    {
        (path, var file) = resolve(path);
        if (_visualEffects.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load visual effect: {path}", path);
        var asset = VisualEffectAsset.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8), path);
        _visualEffects.Add(path, asset);
        return asset;
    }

    /// <summary>読めなければ null (理由は Console)</summary>
    public VisualEffectAsset? TryLoadVisualEffect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return LoadVisualEffect(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[Assets] Visual effect not loaded : {path} ({ex.Message})");
            return null;
        }
    }

    /// <summary>ファイルが変わった時 : 同じインスタンスの中身を差し替える</summary>
    public bool ReloadVisualEffect(string path)
    {
        (path, var file) = resolve(path);
        if (!_visualEffects.TryGetValue(path, out var asset) || !File.Exists(file)) return false;
        try
        {
            var json = File.ReadAllText(file, System.Text.Encoding.UTF8);
            if (json == asset.ToJson()) return true;   // 自分で書いた物
            asset.SetJson(json);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[Assets] Visual effect not reloaded : {path} ({ex.Message})");
            return false;
        }
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>VFX のアセットをファイルに書く (エディター)。パスが無ければ例外</summary>
    public void SaveVisualEffect(VisualEffectAsset asset)
    {
        if (string.IsNullOrEmpty(asset.Path)) throw new InvalidOperationException("The visual effect has no path.");
        var (key, file) = resolve(asset.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        NoteOwnWrite(file);
        File.WriteAllText(file, asset.ToJson(), new System.Text.UTF8Encoding(false));
        _visualEffects[key] = asset;
    }

    public IEnumerable<VisualEffectAsset> LoadedVisualEffects => _visualEffects.Values;
}
