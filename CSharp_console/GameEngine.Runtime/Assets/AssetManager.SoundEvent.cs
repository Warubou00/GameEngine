namespace GameEngine;

// ==========================================================================
// v4.5 (SD5) : 音のイベント (.soundevent.json)。同じパスは同じインスタンス。ファイルが変わったら中身を差し替える
//   中の音 (Entries のパス) は鳴らす時に LoadSound で読む (同じパスは 1 回)
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, SoundEvent> _soundEvents = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>音のイベントを読む。同じパスは同じインスタンス (読めなければ例外)</summary>
    public SoundEvent LoadSoundEvent(string path)
    {
        (path, var file) = resolve(path);
        if (_soundEvents.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load sound event: {path}", path);
        var ev = SoundEvent.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8), path);
        ev.Loader = LoadSound;
        _soundEvents.Add(path, ev);
        return ev;
    }

    /// <summary>読めなければ null (理由は Console)</summary>
    public SoundEvent? TryLoadSoundEvent(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return LoadSoundEvent(path); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[Assets] Sound event not loaded : {path} ({ex.Message})");
            return null;
        }
    }

    /// <summary>作っただけの音のイベント (コードで組む時) に、音の読み方を渡す</summary>
    public SoundEvent Bind(SoundEvent ev)
    {
        ev.Loader ??= LoadSound;
        return ev;
    }

    /// <summary>ファイルが変わった時 : 同じインスタンスの中身を差し替える</summary>
    public bool ReloadSoundEvent(string path)
    {
        (path, var file) = resolve(path);
        if (!_soundEvents.TryGetValue(path, out var ev) || !File.Exists(file)) return false;
        try
        {
            var json = File.ReadAllText(file, System.Text.Encoding.UTF8);
            if (json == ev.ToJson()) return true;   // 自分で書いた物
            ev.SetJson(json);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[Assets] Sound event not reloaded : {path} ({ex.Message})");
            return false;
        }
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>音のイベントをファイルに書く (エディター)。パスが無ければ例外</summary>
    public void SaveSoundEvent(SoundEvent ev)
    {
        if (string.IsNullOrEmpty(ev.Path)) throw new InvalidOperationException("The sound event has no path.");
        var (key, file) = resolve(ev.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        NoteOwnWrite(file);
        File.WriteAllText(file, ev.ToJson(), new System.Text.UTF8Encoding(false));
        ev.Loader ??= LoadSound;
        _soundEvents[key] = ev;
    }

    public IEnumerable<SoundEvent> LoadedSoundEvents => _soundEvents.Values;
}
