using GameEngine.Rendering;

namespace GameEngine;

// ==========================================================================
// v2.5 : ポストプロセスのプロファイル (.postprocess.json) と、ポストエフェクトのシェーダー (.posteffect.hlsl)
//   どちらも同じパスは同じインスタンス。ファイルが変わったら中身を差し替える (使っているカメラ / Volume はそのまま新しい値になる)
//   カメラ / Volume は毎フレームパスで探すので、無いファイルは覚えておき、しばらく探しに行かない
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, PostProcessProfile> _postProfiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _missingPostProfiles = new(StringComparer.OrdinalIgnoreCase);   // パス → 次に探すフレーム
    private readonly Dictionary<string, ShaderPostEffect> _postShaders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>プロファイルを読む。同じパスは同じインスタンス (読めなければ例外)</summary>
    public PostProcessProfile LoadPostProcessProfile(string path)
    {
        (path, var file) = resolve(path);
        if (_postProfiles.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load post process profile: {path}", path);
        var profile = PostProcessProfile.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8), path);
        _postProfiles.Add(path, profile);
        _missingPostProfiles.Remove(path);
        return profile;
    }

    /// <summary>カメラ / Volume 用 : 読めなければ null (理由は 1 回だけ Console。無いファイルは 2 秒ほど探さない)</summary>
    internal PostProcessProfile? TryGetPostProcessProfile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (_postProfiles.TryGetValue(path, out var cached)) return cached;
        if (_missingPostProfiles.TryGetValue(path, out var next) && Time.FrameCount < next) return null;
        try
        {
            return LoadPostProcessProfile(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            if (!_missingPostProfiles.ContainsKey(path)) Console.WriteLine($"[Assets] Post process profile not loaded : {path} ({ex.Message})");
            _missingPostProfiles[path] = Time.FrameCount + 120;
            return null;
        }
    }

    /// <summary>ファイルが変わった時 : 同じインスタンスの中身を差し替える</summary>
    public bool ReloadPostProcessProfile(string path)
    {
        (path, var file) = resolve(path);
        _missingPostProfiles.Remove(path);
        if (!_postProfiles.TryGetValue(path, out var profile) || !File.Exists(file)) return false;
        try { profile.SetJson(File.ReadAllText(file, System.Text.Encoding.UTF8)); }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[Assets] Post process profile not reloaded : {path} ({ex.Message})");
            return false;
        }
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>プロファイルをファイルに書く (エディター)。パスが無ければ例外</summary>
    public void SavePostProcessProfile(PostProcessProfile profile)
    {
        if (string.IsNullOrEmpty(profile.Path)) throw new InvalidOperationException("The post process profile has no path.");
        var (key, file) = resolve(profile.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        NoteOwnWrite(file);
        File.WriteAllText(file, profile.ToJson(), new System.Text.UTF8Encoding(false));
        _postProfiles[key] = profile;
        _missingPostProfiles.Remove(key);
    }

    public IEnumerable<PostProcessProfile> LoadedPostProcessProfiles => _postProfiles.Values;

    /// <summary>エディターの再生を止めた時 : 再生中にコード / Inspector が変えたプロファイルをファイルの値に戻す。戻り値 = 戻した数</summary>
    public int RevertPostProcessProfiles()
    {
        var reverted = 0;
        foreach (var (path, profile) in _postProfiles)
        {
            var (_, file) = resolve(path);
            if (!File.Exists(file)) continue;
            try
            {
                var json = File.ReadAllText(file, System.Text.Encoding.UTF8);
                if (PostProcessProfile.FromJson(json).ToJson() == profile.ToJson()) continue;
                profile.SetJson(json);
                reverted++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { }
        }
        return reverted;
    }

    /// <summary>ポストエフェクトのシェーダーを読む (コンパイルもする。失敗しても返す : Error に理由)。ファイルが無ければ null</summary>
    public ShaderPostEffect? LoadPostEffectShader(string path)
    {
        (path, var file) = resolve(path);
        if (_postShaders.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) return null;
        var asset = new ShaderPostEffect(path);
        asset.SetSource(File.ReadAllText(file, System.Text.Encoding.UTF8));
        _postShaders.Add(path, asset);
        return asset;
    }

    /// <summary>ファイルが変わった時 : コンパイルし直す (@param / @point が変わったら、使っているカメラはエフェクトを作り直す)</summary>
    public bool ReloadPostEffectShader(string path)
    {
        (path, var file) = resolve(path);
        if (!_postShaders.TryGetValue(path, out var asset) || !File.Exists(file)) return false;
        if (asset.SetSource(File.ReadAllText(file, System.Text.Encoding.UTF8))) PostEffectRegistry.RetireShader(path);
        AssetReloaded?.Invoke(path);
        return asset.Error == null;
    }

    public IEnumerable<ShaderPostEffect> LoadedPostEffectShaders => _postShaders.Values;
}
