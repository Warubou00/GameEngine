using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// 試聴 (v4.3 SD3) : シーンの外で Sound を 1 つだけ鳴らす (エディターの Project の ▶ / 音の Inspector)
//   AudioSource / AudioSystem を通さない。2D、音量 1。別の音を鳴らすと前の音は止まる。ゲームの一時停止 (エディターの編集中) でも鳴る
//   Audio.dll が無い / 音の出る機器が無い時は何もしない (false)
// ==========================================================================
public static class SoundPreview
{
    private static uint  s_voice = AudioNativeMethods.InvalidHandle;
    private static Sound s_sound;

    /// <summary>試聴の音量 (次の Play から。テストは 0)</summary>
    public static float Volume { get; set; } = 1.0f;

    /// <summary>今鳴らしている (最後に鳴らした) Sound</summary>
    public static Sound Current => s_sound;

    /// <summary>鳴っているか (終わった / 読み直しでボイスが消えた時は false)</summary>
    public static unsafe bool IsPlaying
    {
        get
        {
            if (s_voice == AudioNativeMethods.InvalidHandle) return false;
            try
            {
                var voice = s_voice;
                byte playing = 0;
                AudioNativeMethods.Audio_GetPlaying(&voice, 1, &playing);
                return playing != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }
    }

    /// <summary>この Sound を鳴らしているか</summary>
    public static bool IsPlayingSound(Sound sound) => sound.IsValid && s_sound.Handle == sound.Handle && s_sound.Path == sound.Path && IsPlaying;

    /// <summary>今の位置 (秒。ループはループの中の位置)</summary>
    public static float Time
    {
        get
        {
            if (s_voice == AudioNativeMethods.InvalidHandle) return 0.0f;
            try { return AudioNativeMethods.Audio_GetTime(s_voice); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return 0.0f; }
        }
    }

    /// <summary>鳴らす (start 秒から)。戻り値 = 鳴らせたか</summary>
    public static bool Play(Sound sound, float start = 0.0f, bool loop = false)
    {
        Stop();
        if (!sound.IsValid) return false;
        try
        {
            var voice = AudioNativeMethods.Audio_CreateVoice(sound.Handle);
            if (voice == AudioNativeMethods.InvalidHandle) return false;
            AudioNativeMethods.Audio_SetLoop(voice, loop);
            AudioNativeMethods.Audio_SetVoiceIgnoreGamePause(voice, true);   // エディターの編集中 (ゲームの一時停止) でも鳴らす
            if (Volume != 1.0f) AudioNativeMethods.Audio_SetVolume(voice, Math.Max(0.0f, Volume));
            var ok = start > 0.0f ? AudioNativeMethods.Audio_PlayAt(voice, start) : AudioNativeMethods.Audio_Play(voice);
            if (!ok)
            {
                AudioNativeMethods.Audio_DestroyVoice(voice);
                return false;
            }
            s_voice = voice;
            s_sound = sound;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>位置を変える (鳴っていなければ false)</summary>
    public static bool Seek(float seconds)
    {
        if (!IsPlaying) return false;
        try { return AudioNativeMethods.Audio_Seek(s_voice, Math.Max(0.0f, seconds)); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    public static void SetLoop(bool loop)
    {
        if (s_voice == AudioNativeMethods.InvalidHandle) return;
        try { AudioNativeMethods.Audio_SetLoop(s_voice, loop); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>止めてボイスを消す</summary>
    public static void Stop()
    {
        if (s_voice == AudioNativeMethods.InvalidHandle) return;
        try { AudioNativeMethods.Audio_DestroyVoice(s_voice); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        s_voice = AudioNativeMethods.InvalidHandle;
        s_sound = default;
    }
}
