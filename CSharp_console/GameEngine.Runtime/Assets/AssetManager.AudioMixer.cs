namespace GameEngine;

// ==========================================================================
// v4.4 (SD4) : オーディオミキサー (.mixer.json)。同じパスは同じインスタンス。ファイルが変わったら中身を差し替える (Changed で鳴っている音に効く)
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, AudioMixer> _mixers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>ミキサーを読む。同じパスは同じインスタンス (読めなければ例外)</summary>
    public AudioMixer LoadAudioMixer(string path)
    {
        (path, var file) = resolve(path);
        if (_mixers.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load audio mixer: {path}", path);
        var mixer = AudioMixer.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8), path);
        _mixers.Add(path, mixer);
        return mixer;
    }

    /// <summary>読めなければ null (理由は Console)</summary>
    public AudioMixer? TryLoadAudioMixer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return LoadAudioMixer(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[Assets] Audio mixer not loaded : {path} ({ex.Message})");
            return null;
        }
    }

    /// <summary>ファイルが変わった時 : 同じインスタンスの中身を差し替える</summary>
    public bool ReloadAudioMixer(string path)
    {
        (path, var file) = resolve(path);
        if (!_mixers.TryGetValue(path, out var mixer) || !File.Exists(file)) return false;
        try
        {
            var json = File.ReadAllText(file, System.Text.Encoding.UTF8);
            if (json == mixer.ToJson()) return true;   // 自分で書いた物
            mixer.SetJson(json);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[Assets] Audio mixer not reloaded : {path} ({ex.Message})");
            return false;
        }
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>ミキサーをファイルに書く (エディター)。パスが無ければ例外</summary>
    public void SaveAudioMixer(AudioMixer mixer)
    {
        if (string.IsNullOrEmpty(mixer.Path)) throw new InvalidOperationException("The audio mixer has no path.");
        var (key, file) = resolve(mixer.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        NoteOwnWrite(file);
        File.WriteAllText(file, mixer.ToJson(), new System.Text.UTF8Encoding(false));
        _mixers[key] = mixer;
    }

    public IEnumerable<AudioMixer> LoadedAudioMixers => _mixers.Values;

    /// <summary>そのミキサーがファイルの中身と違うか (再生中に変えた)</summary>
    public bool IsAudioMixerModified(AudioMixer mixer)
    {
        if (string.IsNullOrEmpty(mixer.Path)) return false;
        var (_, file) = resolve(mixer.Path);
        try { return File.Exists(file) && AudioMixer.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8)).ToJson() != mixer.ToJson(); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return false; }
    }

    /// <summary>ファイルの値に戻す (再生を止めた時に、再生中に変えた値を捨てる)。戻した数</summary>
    public int RevertAudioMixers()
    {
        var reverted = 0;
        foreach (var mixer in _mixers.Values)
        {
            if (!IsAudioMixerModified(mixer)) continue;
            var (_, file) = resolve(mixer.Path!);
            try
            {
                mixer.SetJson(File.ReadAllText(file, System.Text.Encoding.UTF8));
                reverted++;
            }
            catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
        }
        return reverted;
    }
}
