using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// サウンド (wav / ogg) の読み込み / 読み直し / 取り込みの設定 / 波形 (v4.3 SD3。LoadSound は Model.cs から移した)
//   読み方 (Decompress / Compressed / Stream) とループ点は .meta の "audio" (SoundImportSettings) から決まる
//   読み直す (ファイル / 設定が変わった) と、同じ Sound (ハンドル) のまま中身が変わる。鳴っていた AudioSource は止まる
// ==========================================================================
public sealed partial class AssetManager
{
    // 読んだ時のファイルの時刻と大きさ (見張りの知らせが来ても、変わっていなければ読み直さない。作ったばかりのファイルの知らせなど)
    private readonly Dictionary<string, (DateTime Time, long Size)> _soundStamps = new(StringComparer.OrdinalIgnoreCase);

    private static (DateTime, long) soundStamp(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }
    /// <summary>
    /// サウンド (wav / ogg) を読み込む。パスは実行ファイルのフォルダからの相対パスか絶対パス
    /// 音の出る機器が無い環境でも読み込みはできる (鳴らないだけ)
    /// </summary>
    public Sound LoadSound(string path)
    {
        (path, var file) = resolve(path);
        if (_sounds.TryGetValue(path, out var cached)) return cached;
        if (!AudioLoaded) throw new InvalidOperationException("Audio.dll is not loaded. Build the Audio project (x64) first.");

        var settings = SoundImportSettings.ForFile(file);
        uint handle;
        float length;
        SoundInfo? info = null;
        try
        {
            handle = AudioNativeMethods.Audio_LoadSoundEx(file, settings.ToNative(), out var native);
            length = native.Length;
            if (handle != AudioNativeMethods.InvalidHandle) info = SoundInfo.From(native);
        }
        catch (EntryPointNotFoundException)
        {
            handle = AudioNativeMethods.Audio_LoadSound(file, out length);   // 古い Audio.dll
        }
        if (handle == AudioNativeMethods.InvalidHandle)
        {
            var reason = AudioNativeMethods.LastError();
            throw new FileNotFoundException(reason.Length > 0 ? $"Failed to load sound: {path} ({reason})" : $"Failed to load sound: {path}", path);
        }

        if (info is { } loaded) Sound.SetInfo(handle, loaded);
        var sound = new Sound(handle, length, path);
        _sounds.Add(path, sound);
        _soundStamps[path] = soundStamp(file);
        return sound;
    }

    /// <summary>サウンドを読み直した回数 (エディターが波形を作り直す印)</summary>
    public int SoundReloadCount { get; private set; }

    /// <summary>読み込んだ事があるサウンドか</summary>
    public bool IsSoundLoaded(string path) => _sounds.ContainsKey(resolve(path).Key);

    /// <summary>
    /// サウンドのファイル / 取り込みの設定が変わった時 : 同じ Sound のまま読み直す (読んだ事が無ければ何もしない)。
    /// 鳴っていた AudioSource は止まる (PlayOnStart の物はまた鳴る)。読めなければ前のまま false (error に理由)
    /// </summary>
    public bool ReloadSound(string path) => ReloadSound(path, out _);

    public bool ReloadSound(string path, out string? error) => reloadSound(path, false, out error);

    // force : ファイルが変わっていなくても読み直す (取り込みの設定が変わった時)
    private bool reloadSound(string path, bool force, out string? error)
    {
        error = null;
        (path, var file) = resolve(path);
        if (!_sounds.TryGetValue(path, out var sound) || !AudioLoaded) return false;
        var stamp = soundStamp(file);
        if (!force && _soundStamps.TryGetValue(path, out var before) && before == stamp) return false;   // 中身は同じ
        var settings = SoundImportSettings.ForFile(file);
        try
        {
            if (!AudioNativeMethods.Audio_ReloadSound(sound.Handle, file, settings.ToNative(), out var native))
            {
                error = AudioNativeMethods.LastError();
                return false;
            }
            var info = SoundInfo.From(native);
            Sound.SetInfo(sound.Handle, info);
            _sounds[path] = new Sound(sound.Handle, info.Length, path);
            _soundStamps[path] = stamp;
        }
        catch (EntryPointNotFoundException)
        {
            error = "Audio.dll is old (no Audio_ReloadSound)";
            return false;
        }
        SoundReloadCount++;
        AudioSystem.NotifySoundReloaded(sound.Handle);
        return true;
    }

    /// <summary>音のファイルの取り込みの設定 (.meta の "audio"。無ければ既定)</summary>
    public SoundImportSettings GetSoundImportSettings(string path) => SoundImportSettings.ForFile(resolve(path).File);

    /// <summary>取り込みの設定を .meta に書き、読み込んであれば読み直す。戻り値 = 書けたか</summary>
    public bool SetSoundImportSettings(string path, SoundImportSettings settings)
    {
        var file = resolve(path).File;
        if (!SoundImportSettings.WriteMeta(file + ".meta", settings)) return false;
        reloadSound(path, true, out _);
        return true;
    }

    /// <summary>
    /// 波形 (エディターの表示用) : チャンネルごとに columns 個の (最小, 最大)。並びは [ch][col][min, max]。作れない時は空
    /// </summary>
    public unsafe float[] GetSoundWaveform(Sound sound, int columns, out int channels)
    {
        channels = 0;
        if (!sound.IsValid || columns <= 0) return Array.Empty<float>();
        var maxChannels = Math.Max(1, sound.Channels);
        var result = new float[maxChannels * columns * 2];
        try
        {
            fixed (float* p = result) channels = (int)AudioNativeMethods.Audio_GetSoundWaveform(sound.Handle, (uint)columns, p, (ulong)result.Length);
        }
        catch (EntryPointNotFoundException) { return Array.Empty<float>(); }
        if (channels <= 0) return Array.Empty<float>();
        if (channels < maxChannels) Array.Resize(ref result, channels * columns * 2);
        return result;
    }

    /// <summary>全部を float (チャンネルを交互に) に解凍する (確認 / テスト用)。作れない時は空</summary>
    public unsafe float[] DecodeSound(Sound sound)
    {
        if (!sound.IsValid || sound.Channels <= 0) return Array.Empty<float>();
        try
        {
            var frames = AudioNativeMethods.Audio_DecodeSound(sound.Handle, null, 0);
            if (frames == 0 || frames * (ulong)sound.Channels > int.MaxValue) return Array.Empty<float>();
            var result = new float[(int)frames * sound.Channels];
            fixed (float* p = result) frames = AudioNativeMethods.Audio_DecodeSound(sound.Handle, p, frames);
            if ((long)frames * sound.Channels < result.Length) Array.Resize(ref result, (int)frames * sound.Channels);
            return result;
        }
        catch (EntryPointNotFoundException) { return Array.Empty<float>(); }
    }
}
