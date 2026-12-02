using System.Numerics;
using System.Runtime.InteropServices;

namespace GameEngine.Native;

// ==========================================================================
// Audio.dll (C++) の関数の宣言
//   C++ 側は Audio/Source/audioDll.cpp (XAudio2 で wav を鳴らす)
//   - サウンド (読み込んだ wav) とボイス (AudioSource 1 つに 1 個) はハンドル (uint) でやり取りする
//   - 「再生中か」は毎フレーム調べるので、配列でまとめて 1 回で聞く
//   - ログは Core.dll の Logger に出る (Renderer_SetLogCallback で設定したものと同じ)
//   エンジンの利用者は直接使わない (AssetManager.LoadSound / AudioSource / AudioSystem 経由で使う)
// ==========================================================================
internal static unsafe class AudioNativeMethods
{
    private const string Dll = "Audio.dll";

    // C++ の Audio::INVALID_HANDLE と同じ
    public const uint InvalidHandle = 0xFFFFFFFFu;

    // ---------- 初期化 / 終了 ----------

    // 戻り値 : 再生できるか (音の出る機器が無い時は false。それでも LoadSound はできる)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Audio_Initialize();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_Shutdown();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetMasterVolume(float volume);

    // v1.8 : 後ろにある間、XAudio2 の処理を止める / 再開する
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_Suspend();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_Resume();

    // ---------- サウンド ----------

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Audio_LoadSound([MarshalAs(UnmanagedType.LPWStr)] string filePath, out float lengthSeconds);

    // このサウンドを使っているボイスも破棄される
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_DestroySound(uint sound);

    // v4.3 (SD3) : ゲームの一時停止 (エディターの編集中) でも鳴らす (エディターの試聴)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetVoiceIgnoreGamePause(uint voice, [MarshalAs(UnmanagedType.I1)] bool ignore);

    // v4.3 (SD3) : 読み方 (Auto / Decompress / Compressed / Stream) とループ点を付けて読む。失敗時 InvalidHandle (理由は Audio_GetLastError)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Audio_LoadSoundEx([MarshalAs(UnmanagedType.LPWStr)] string filePath, in NativeSoundLoadDesc desc, out NativeSoundInfo info);

    // v4.3 (SD3) : 同じハンドルのまま読み直す (このサウンドのボイスは破棄される)。読めなければ前のまま false
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Audio_ReloadSound(uint sound, [MarshalAs(UnmanagedType.LPWStr)] string filePath, in NativeSoundLoadDesc desc, out NativeSoundInfo info);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Audio_GetSoundInfo(uint sound, out NativeSoundInfo info);

    // 波形 : チャンネルごとに columns 個の (最小, 最大)。[ch][col][2] の並び。返り値 = チャンネル数 (0 = 作れない)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Audio_GetSoundWaveform(uint sound, uint columns, float* outMinMax, ulong capacity);

    // 全部を float (チャンネルを交互に) に解凍する。out が null なら長さ (フレーム) だけ返す
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong Audio_DecodeSound(uint sound, float* output, ulong maxFrames);

    // 最後に失敗した理由 (UTF-8)。返り値 = 書いたバイト
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Audio_GetLastError(byte* buffer, int capacity);

    public static string LastError()
    {
        try
        {
            var buffer = stackalloc byte[512];
            var length = Audio_GetLastError(buffer, 512);
            return length > 0 ? System.Text.Encoding.UTF8.GetString(buffer, Math.Min(length, 511)) : "";
        }
        catch (EntryPointNotFoundException) { return ""; }
    }

    // ---------- ボイス ----------

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Audio_CreateVoice(uint sound);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_DestroyVoice(uint voice);

    // C++ の bool は 1 バイトなので I1 で受ける / 渡す
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Audio_Play(uint voice);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_Stop(uint voice);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetVolume(uint voice, float volume);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetLoop(uint voice, [MarshalAs(UnmanagedType.I1)] bool loop);

    // outPlaying[i] = 1 なら再生中
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_GetPlaying(uint* voices, uint count, byte* outPlaying);

    // ---------- v4.1 (SD1) : 位置 / 一時停止 / ピッチ / パン / フィルター / まとめて更新 / 全体の一時停止 / 統計 ----------
    //   古い Audio.dll には無い (呼ぶと EntryPointNotFoundException)。エンジンは同じ版の Audio.dll と一緒に配る

    // 位置 (秒) から鳴らす。ループしない音の長さより後なら false
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Audio_PlayAt(uint voice, float seconds);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_PauseVoice(uint voice);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_ResumeVoice(uint voice);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Audio_Seek(uint voice, float seconds);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern float Audio_GetTime(uint voice);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetPitch(uint voice, float ratio);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetPan(uint voice, float pan);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetFilter(uint voice, float lowPassHz, float highPassHz);

    // 1 フレームの変更と頼みをまとめて反映し、状態を返す (results は count 個)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_Update(VoiceUpdate* updates, uint count, VoiceStatus* results);

    // ゲーム全体の一時停止 (エディターの Pause)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetGamePaused([MarshalAs(UnmanagedType.I1)] bool paused);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_GetStats(out NativeAudioStats stats);

    // v4.2 (SD2) : Audio_Update + 3D (spatial は updates と同じ数。SetSpatial の要素だけ読む。null 可)。listener が null なら前のまま
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_UpdateEx(VoiceUpdate* updates, Voice3D* spatial, uint count, ListenerParams* listener, VoiceStatus* results);

    // v4.2 (SD2) : 確認用 (今の出力の左右の大きさ / 周波数の比 / 仮想か)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_GetVoiceDebug(uint voice, out NativeVoiceDebug debug);

    // ---------- v4.4 (SD4) : バス (サブミックスボイス) / エフェクト / メーター / ボイスの出力先 ----------

    // parent = InvalidHandle ならマスター (出力) へ。channels 0 = 出力と同じ (Reverb を持つバスは 2)。失敗時 InvalidHandle
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Audio_CreateBus(uint parent, uint channels);

    // 中のボイスはマスターへ、子のバスは親へつなぎ直してから壊す
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_DestroyBus(uint bus);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetBusVolume(uint bus, float volume);

    // エフェクトを並べる (種類が同じなら値だけ)。失敗時 false
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Audio_SetBusEffects(uint bus, NativeEffectDesc* effects, uint count);

    // そのバスへ直接出しているボイスを一時停止する
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetBusPaused(uint bus, [MarshalAs(UnmanagedType.I1)] bool paused);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetBusMeter(uint bus, [MarshalAs(UnmanagedType.I1)] bool enabled);

    // メーター (count 個。メーターを動かしていないバスは 0)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_GetBusMeters(uint* buses, uint count, NativeBusMeter* output);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Audio_GetBusChannels(uint bus);

    // ボイスの出力先 (InvalidHandle = マスター) とリバーブへの送り (reverbBus = InvalidHandle か level 0 で送らない)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Audio_SetVoiceOutput(uint voice, uint bus, uint reverbBus, float reverbLevel);
}

// v4.4 (SD4) : C++ の Audio::EffectDesc と同じ並び (64 バイト)
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeEffectDesc
{
    public uint Type;      // AudioEffectType
    public uint Enabled;
    public fixed float Params[14];
}

// v4.4 (SD4) : C++ の Audio::BusMeter と同じ並び
[StructLayout(LayoutKind.Sequential)]
internal struct NativeBusMeter
{
    public float Peak;
    public float Rms;
}

// C++ の Audio::VoiceUpdateFlags と同じ
[Flags]
internal enum VoiceUpdateFlags : uint
{
    None      = 0,
    SetVolume = 1u << 0,
    SetPitch  = 1u << 1,
    SetPan    = 1u << 2,
    SetFilter = 1u << 3,
    LoopOn    = 1u << 4,
    LoopOff   = 1u << 5,
    Stop      = 1u << 6,
    Play      = 1u << 7,
    Seek      = 1u << 8,
    Pause     = 1u << 9,
    Resume    = 1u << 10,
    // v4.2 (SD2)
    SetSpatial = 1u << 11,   // Voice3D から 3D を計算する
    Set2D      = 1u << 12,   // 3D を切る
    Virtualize = 1u << 13,   // 仮想ボイスにする (XAudio2 のボイスを止める)
    Realize    = 1u << 14,   // 実ボイスに戻す (Seek と一緒に)
}

// C++ の Audio::Voice3D と同じ並び (64 バイト)
[StructLayout(LayoutKind.Sequential)]
internal struct Voice3D
{
    public Vector3 Position;
    public float   MinDistance;
    public Vector3 Velocity;
    public float   MaxDistance;
    public Vector3 Front;
    public float   SpatialBlend;
    public Vector3 Top;
    public float   DopplerLevel;
    public float   ConeInnerAngle;
    public float   ConeOuterAngle;
    public float   ConeOuterVolume;
    public uint    Rolloff;
}

// C++ の Audio::ListenerParams と同じ並び (64 バイト)
[StructLayout(LayoutKind.Sequential)]
internal struct ListenerParams
{
    public Vector3 Position;
    public float   DopplerFactor;
    public Vector3 Velocity;
    private float  _r0;
    public Vector3 Front;
    private float  _r1;
    public Vector3 Top;
    private float  _r2;
}

// C++ の Audio::VoiceDebug と同じ並び (24 バイト)
[StructLayout(LayoutKind.Sequential)]
internal struct NativeVoiceDebug
{
    public float Left;
    public float Right;
    public float Total;
    public float FrequencyRatio;
    public float Volume;
    public byte  Valid;
    public byte  Running;
    public byte  Virtualized;
    public byte  Spatial;
}

// C++ の Audio::VoiceUpdate と同じ並び (32 バイト)
[StructLayout(LayoutKind.Sequential)]
internal struct VoiceUpdate
{
    public uint  Voice;
    public VoiceUpdateFlags Flags;
    public float Volume;
    public float Pitch;
    public float Pan;
    public float LowPassHz;
    public float HighPassHz;
    public float Time;
}

// C++ の Audio::VoiceStatus と同じ並び (8 バイト)
[StructLayout(LayoutKind.Sequential)]
internal struct VoiceStatus
{
    public byte  Playing;
    public byte  Paused;
    public byte  Valid;
    public byte  Reserved;
    public float Time;
}

// C++ の Audio::AudioStats と同じ並び (64 バイト)
[StructLayout(LayoutKind.Sequential)]
internal struct NativeAudioStats
{
    public uint  Sounds;
    public uint  Voices;
    public uint  VoicesPlaying;
    public uint  ActiveSourceVoices;
    public ulong SoundBytes;
    public ulong AudioCycles;
    public ulong TotalCycles;
    public uint  Glitches;
    public uint  LatencySamples;
    public uint  SampleRate;
    public uint  OutputChannels;
    public byte  GamePaused;
    private byte _r0, _r1, _r2, _r3, _r4, _r5, _r6;
    // v4.3 (SD3) : 後ろに足した (88 バイト)
    public uint  Streams;
    public uint  StreamStarves;
    public ulong StreamMemoryBytes;
    public ulong StreamBusyTicks;
    // v4.4 (SD4) : 後ろに足した (96 バイト)
    public uint  Buses;
    public uint  BusEffects;
}

// v4.3 (SD3) : C++ の Audio::SoundLoadDesc と同じ並び (24 バイト)
[StructLayout(LayoutKind.Sequential)]
internal struct NativeSoundLoadDesc
{
    public uint   LoadType;    // SoundLoadType
    public uint   Flags;
    public double LoopStart;   // 秒。LoopEnd > 0 の時だけ使う
    public double LoopEnd;
}

// v4.3 (SD3) : C++ の Audio::SoundInfo と同じ並び (64 バイト)
[StructLayout(LayoutKind.Sequential)]
internal struct NativeSoundInfo
{
    public float Length;
    public uint  Channels;
    public uint  SampleRate;
    public uint  LoadType;
    public uint  Codec;
    public uint  BitsPerSample;
    public ulong LengthFrames;
    public ulong LoopStart;
    public ulong LoopEnd;
    public ulong MemoryBytes;
    public ulong FileBytes;
}
