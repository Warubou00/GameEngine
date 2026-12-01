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
}
