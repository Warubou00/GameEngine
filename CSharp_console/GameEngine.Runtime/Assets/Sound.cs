using System.Collections.Concurrent;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// 読み込んだサウンド (wav / ogg。C++ (Audio.dll) 側にある音のデータを指すハンドル)
//   AudioSource に入れて使う。同じ Sound を何個の AudioSource で鳴らしても、データは共有される
//   対応形式 : リニア PCM (8 / 16 / 24 / 32bit)、32bit float、WAVE_FORMAT_EXTENSIBLE、
//              v4.3 (SD3) : MS-ADPCM / xWMA の wav、OGG Vorbis (自前の解凍)
//   v4.3 (SD3) : 読み方 (LoadType) / チャンネル数 / 周波数 / ループ点を持つ。ファイルが変わって読み直すと (AssetManager.ReloadSound)
//                同じハンドルのまま中身が変わり、Length などもその値になる
// ==========================================================================
public readonly struct Sound
{
    internal readonly uint Handle;
    private  readonly float _length;
    public readonly string Path;

    internal Sound(uint handle, float length, string path)
    {
        Handle  = handle;
        _length = length;
        Path    = path;
    }

    public bool IsValid => Path != null && Handle != AudioNativeMethods.InvalidHandle;

    /// <summary>長さ (秒)。読み直した時はその長さ</summary>
    public float Length => s_info.TryGetValue(Handle, out var info) ? info.Length : _length;

    /// <summary>読み込んだ時の情報 (読み方 / 形式 / チャンネル数 / 周波数 / ループ点 / メモリ)。古い Audio.dll では Length だけ</summary>
    public SoundInfo Info => s_info.TryGetValue(Handle, out var info) ? info : new SoundInfo { Length = _length };

    public int Channels => Info.Channels;
    public int SampleRate => Info.SampleRate;
    /// <summary>実際の読み方 (Auto は読み込みの時に Decompress / Stream に決まる)</summary>
    public SoundLoadType LoadType => Info.LoadType;
    /// <summary>ループ点 (秒)。LoopEnd が 0 ならループ点は無い (全体をループする)</summary>
    public float LoopStart => Info.LoopStartSeconds;
    public float LoopEnd => Info.LoopEndSeconds;

    public override string ToString() => $"Sound({Path}, {Length:F2} s)";

    // ハンドル → 情報 (読み込み / 読み直しで AssetManager が入れる)。ハンドルは世代を持つので、破棄した物と混ざらない
    private static readonly ConcurrentDictionary<uint, SoundInfo> s_info = new();
    internal static void SetInfo(uint handle, in SoundInfo info) => s_info[handle] = info;
    internal static void RemoveInfo(uint handle) => s_info.TryRemove(handle, out _);
}

/// <summary>読み方 (Unity の Load Type と同じ考え。v4.3 SD3)</summary>
public enum SoundLoadType
{
    /// <summary>10 秒より長いと Stream、それ以外は Decompress</summary>
    Auto = 0,
    /// <summary>読み込み時に全部 PCM にする (短い効果音)</summary>
    Decompress = 1,
    /// <summary>圧縮のまま持つ (ADPCM / xWMA は XAudio2 が鳴らしながら解凍、OGG は鳴らしながら自前で解凍)</summary>
    Compressed = 2,
    /// <summary>ファイルから少しずつ読む (長い BGM / 環境音)</summary>
    Stream = 3,
}

/// <summary>ファイルの形</summary>
public enum SoundCodec
{
    Pcm = 0,
    Float = 1,
    Adpcm = 2,
    Xwma = 3,
    Vorbis = 4,
}

/// <summary>書き出したゲームでの形 (Build Game。v4.3 SD3)</summary>
public enum SoundBuildFormat
{
    /// <summary>Stream で読む WAV (長い BGM) だけ MS-ADPCM、短い WAV は PCM のまま、OGG はそのまま</summary>
    Auto = 0,
    /// <summary>そのまま (変えない)</summary>
    Original = 1,
    /// <summary>WAV を MS-ADPCM にする (約 1/3.5。少し高い音がにごる)</summary>
    Adpcm = 2,
}

/// <summary>読み込んだサウンドの情報 (v4.3 SD3)</summary>
public struct SoundInfo
{
    public float Length;            // 秒
    public int   Channels;
    public int   SampleRate;
    public SoundLoadType LoadType;  // 実際の読み方
    public SoundCodec Codec;        // ファイルの形
    public int   BitsPerSample;     // ファイルの (OGG は 0)
    public long  LengthFrames;
    public long  LoopStartFrame;    // LoopEndFrame が 0 ならループ点は無い
    public long  LoopEndFrame;
    public long  MemoryBytes;       // メモリに持っている大きさ (ストリームのバッファは含まない)
    public long  FileBytes;

    public readonly float LoopStartSeconds => SampleRate > 0 && LoopEndFrame > 0 ? (float)((double)LoopStartFrame / SampleRate) : 0.0f;
    public readonly float LoopEndSeconds => SampleRate > 0 && LoopEndFrame > 0 ? (float)((double)LoopEndFrame / SampleRate) : 0.0f;

    internal static SoundInfo From(in NativeSoundInfo n) => new()
    {
        Length = n.Length, Channels = (int)n.Channels, SampleRate = (int)n.SampleRate,
        LoadType = (SoundLoadType)n.LoadType, Codec = (SoundCodec)n.Codec, BitsPerSample = (int)n.BitsPerSample,
        LengthFrames = (long)n.LengthFrames, LoopStartFrame = (long)n.LoopStart, LoopEndFrame = (long)n.LoopEnd,
        MemoryBytes = (long)n.MemoryBytes, FileBytes = (long)n.FileBytes,
    };

    public override readonly string ToString() => $"{Codec} {Channels}ch {SampleRate} Hz {Length:F2} s ({LoadType})";
}
