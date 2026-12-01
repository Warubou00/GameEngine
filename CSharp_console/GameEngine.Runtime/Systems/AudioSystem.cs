using System.Numerics;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// AudioSource を C++ (Audio.dll) のボイスへ反映する (エンジン組み込み。LightSystem の後に動く)
//   1. まだボイスの無い AudioSource は作る (Clip を差し替えた時は作り直す)。PlayOnStart なら鳴らす
//   2. Volume / Loop / Pitch / StereoPan / フィルターは変わった時だけ送る。Play / Stop / Pause / UnPause / Seek の頼みを送る
//   3. 鳴らしている物の「鳴り終わったか / 再生位置」を受け取る
//   4. 外された / 削除された AudioSource のボイスは次の更新で削除する
//   ボイスの状態はエンティティの番号で引く表に持つ (World.Set で AudioSource を置き換えても、ボイスを失わない)
//   何も鳴っていない・何も変わっていないシーンでは C++ を呼ばない (P/Invoke は 0 回)
//   v4.1 (SD1) : 2〜3 の C++ の呼び出しを 1 フレームに 1 回 (Audio_Update) にまとめた (以前は変わった物ごとに SetVolume / SetLoop /
//               Play / Stop を呼び、鳴り終わりは GetPlaying で別に調べていた)。PlayOneShot の音 (持ち主に付いた別のボイス) も同じ配列で送る。
//               エディターの Pause (Engine.IsPlaying = false) では全部の音を一時停止する (SetGamePaused)
// ==========================================================================
internal sealed unsafe class AudioSystem : ISystem
{
    private struct VoiceState
    {
        public uint  Voice;
        public uint  Clip;
        public float Volume;
        public bool  Loop;
        public bool  Active;
        public bool  Playing;   // C++ で鳴らしている (一時停止中も true)
        // v4.1
        public bool  Paused;
        public float Time;
        public float Pitch, Pan, LowPass, HighPass;
    }

    // v4.1 : PlayOneShot の音 (1 回鳴らして、鳴り終わったら消す)
    private struct OneShot
    {
        public Entity Owner;
        public uint   Voice;
        public float  Scale;
        public float  Volume, Pitch, Pan, LowPass, HighPass;
        public bool   Started, Paused;
    }

    private readonly bool _enabled;
    private VoiceState[] _states = new VoiceState[64];   // エンティティの番号 → ボイス
    private readonly List<uint> _pendingDestroy = new();
    private readonly List<OneShot> _oneShots = new();

    // 毎フレームの割り当てを避けるため、配列は使い回す (足りなくなった時だけ大きくする)
    //   _targets : >= 0 なら AudioSource の番号 (プールの並び)、< 0 なら ~(PlayOneShot の番号)
    private VoiceUpdate[] _updates  = new VoiceUpdate[16];
    private VoiceStatus[] _results  = new VoiceStatus[16];
    private int[]         _targets  = new int[16];

    // プロファイラー用 : 鳴っている AudioSource の数 (v4.1 : PlayOneShot の音も数える。一時停止中は数えない)
    public int PlayingCount { get; private set; }
    // v4.1 : 最後の更新で C++ に送ったボイスの数 / Audio_Update を呼んだ回数 (確認 / 測定用)
    public int VoicesSent { get; private set; }
    public int NativeCalls { get; private set; }
    public int OneShotCount => _oneShots.Count;
    // v4.1 : 最後の Update にかかった時間 (ms。C++ の呼び出しを含む)
    public double LastMilliseconds { get; private set; }

    // PlayOneShot で同時に鳴らせる数 (超えたら一番古い物を止める)
    public const int MaxOneShots = 256;

    // v1.6 : AudioSource のコピーからの Play() / Stop() (持ち主のエンティティ宛て)。次の Update の始めに本物へ入れる
    //   エンジンは 1 つなので、最後に作った AudioSystem が受け取る
    private static AudioSystem? s_current;
    private readonly List<(Entity Entity, AudioRequest Request, float Time, Sound Clip, float Scale)> _posted = new();

    internal static void Post(Entity owner, AudioRequest request, float time = 0.0f)
    {
        if (owner.IsNull || s_current is not { _enabled: true } system) return;
        system._posted.Add((owner, request, time, default, 0.0f));
    }

    // v4.1 : PlayOneShot (Request の欄を使わずに、いつもこちらを通る)
    internal static void PostOneShot(Entity owner, Sound clip, float scale)
    {
        if (owner.IsNull || !clip.IsValid || s_current is not { _enabled: true } system) return;
        system._posted.Add((owner, AudioRequest.None, 0.0f, clip, scale));
    }

    // AudioSource.IsPlaying : 持ち主のボイスの状態 (知らなければ fallback = その AudioSource が覚えている値)
    internal static bool IsPlayingOf(Entity owner, bool fallback)
    {
        if (owner.IsNull || s_current is not { } system || (uint)owner.Id >= (uint)system._states.Length) return fallback;
        ref var state = ref system._states[owner.Id];
        return state.Active ? state.Playing && !state.Paused : fallback;
    }

    internal static bool IsPausedOf(Entity owner, bool fallback)
    {
        if (owner.IsNull || s_current is not { } system || (uint)owner.Id >= (uint)system._states.Length) return fallback;
        ref var state = ref system._states[owner.Id];
        return state.Active ? state.Playing && state.Paused : fallback;
    }

    internal static float TimeOf(Entity owner, float fallback)
    {
        if (owner.IsNull || s_current is not { } system || (uint)owner.Id >= (uint)system._states.Length) return fallback;
        ref var state = ref system._states[owner.Id];
        return state.Active ? state.Time : fallback;
    }

    public AudioSystem(World world, bool enabled)
    {
        _enabled = enabled;
        s_current = this;
        // 付けた時に持ち主を書く (v1.6。Behaviour の Start で GetComponent したコピーにも入っているように)
        var sources = world.GetPool<AudioSource>();
        sources.Added += entity => sources.Get(entity.Id).Owner = entity;
        // AudioSource が外れたら (エンティティの削除も含む)、C++ のボイスも消す (v4.1 : PlayOneShot の音も)
        world.GetPool<AudioSource>().Removed += (entity, _) =>
        {
            for (int i = _oneShots.Count - 1; i >= 0; i--)
            {
                if (_oneShots[i].Owner != entity) continue;
                _pendingDestroy.Add(_oneShots[i].Voice);
                _oneShots.RemoveAt(i);
            }
            if ((uint)entity.Id >= (uint)_states.Length) return;
            ref var state = ref _states[entity.Id];
            if (state.Active && state.Voice != AudioNativeMethods.InvalidHandle) _pendingDestroy.Add(state.Voice);
            state = default;
        };
    }

    public void Update(World world) => Update(world, Vector3.Zero);

    // listenerFallback : AudioListener が無い時に聞く位置 (カメラの位置。ED6)
    public void Update(World world, Vector3 listenerFallback)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try { update(world, listenerFallback); }
        finally { LastMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]   // 最初から最適化 (エディターでは Tier0 のまま残りやすい)
    private void update(World world, Vector3 listenerFallback)
    {
        VoicesSent = 0;
        NativeCalls = 0;
        if (!_enabled) return;
        SetGamePaused(false);
        flushDestroy();
        var pool = world.GetPool<AudioSource>();
        applyPosted(world, pool);
        // 持ち主の AudioSource が無くなった PlayOneShot の音は消す (下で番号を配る前に)
        if (_oneShots.Count > 0) removeOrphanOneShots(world, pool);

        // 聞く位置と全体の音量 (ED6) : 最初の有効な AudioListener
        var listenerPosition = listenerFallback;
        var listenerVolume = 1.0f;
        var listeners = world.GetPool<AudioListener>();
        var transforms = world.GetPool<Transform>();
        for (int i = 0; i < listeners.Count; i++)
        {
            var entity = listeners.Entities[i];
            if (!world.IsActive(entity)) continue;
            listenerVolume = listeners.Components[i].Volume;
            if (transforms.Has(entity.Id)) listenerPosition = transforms.Get(entity.Id).WorldPosition;
            break;
        }

        var entities   = pool.Entities;
        var components = pool.Components;
        var count      = 0;

        for (int i = 0; i < components.Length; i++)
        {
            ref var source = ref components[i];
            var id = entities[i].Id;
            if (id >= _states.Length) Array.Resize(ref _states, Math.Max(id + 1, _states.Length * 2));
            ref var state = ref _states[id];
            // World.Set などで丸ごと置き換えられた時は持ち主が消えているので書き直す (v1.6)
            if (source.Owner != entities[i]) source.Owner = entities[i];

            // 1. ボイスを作る (初めて見た / Clip が変わった)
            var clip = source.Clip.IsValid ? source.Clip.Handle : AudioNativeMethods.InvalidHandle;
            if (!state.Active || state.Clip != clip)
            {
                if (state.Active && state.Voice != AudioNativeMethods.InvalidHandle) AudioNativeMethods.Audio_DestroyVoice(state.Voice);
                state = new VoiceState
                {
                    Active = true,
                    Clip   = clip,
                    // 再生できない環境 (音の出る機器が無い) では InvalidHandle になり、以後は何もしない
                    Voice  = clip != AudioNativeMethods.InvalidHandle ? AudioNativeMethods.Audio_CreateVoice(clip) : AudioNativeMethods.InvalidHandle,
                    Volume = 1.0f,    // C++ のボイスの初期値と同じ (同じなら送らない)
                    Loop   = false,
                    Pitch  = 1.0f,
                };
                if (source.PlayOnStart && source.Request == AudioRequest.None) source.Request = AudioRequest.Play;
            }

            // v4.1 : 鳴らしていない・頼みも無い物は何もしない (数千の止まった AudioSource で時間を使わない。
            //        音量 / ピッチなどは鳴らす時に今の値と比べて送る)
            if (!state.Playing && source.Request == AudioRequest.None && !source.SeekPending && _oneShots.Count == 0)
            {
                source.Playing = false;
                source.Paused  = false;
                continue;
            }

            // 2. 変わった物だけ送る (音量 = Volume × 全体 × 距離。ED6)
            var flags = VoiceUpdateFlags.None;
            var volume = source.Mute ? 0.0f : source.Volume * listenerVolume;
            if (source.Spatial && transforms.Has(id))
            {
                var distance = Vector3.Distance(transforms.Get(id).WorldPosition, listenerPosition);
                var range = MathF.Max(source.MaxDistance - source.MinDistance, 1e-3f);
                volume *= Math.Clamp(1.0f - (distance - source.MinDistance) / range, 0.0f, 1.0f);
            }

            // PlayOneShot の音は持ち主の値に合わせる (持ち主が無効でも鳴り終わるまでは調べる)
            if (_oneShots.Count > 0) prepareOneShots(entities[i], volume, ref source, world.IsActive(entities[i]), ref count);

            if (state.Voice == AudioNativeMethods.InvalidHandle)
            {
                source.Request = AudioRequest.None;
                source.Playing = false;
                source.Paused  = false;
                continue;
            }

            // 無効な物 (ED2) : 鳴っていれば止める。Play の頼みは有効になるまで残す (PlayOnStart は有効になった時に鳴る)
            if (!world.IsActive(entities[i]))
            {
                if (state.Playing) { flags |= VoiceUpdateFlags.Stop; state.Playing = false; state.Paused = false; }
                if (source.Request is AudioRequest.Stop or AudioRequest.Pause or AudioRequest.UnPause) source.Request = AudioRequest.None;
                source.Playing = false;
                source.Paused  = false;
                if (flags != VoiceUpdateFlags.None) add(ref count, state.Voice, flags, volume, state, i);
                continue;
            }

            if (volume != state.Volume) { flags |= VoiceUpdateFlags.SetVolume; state.Volume = volume; }
            if (source.Pitch != state.Pitch) { flags |= VoiceUpdateFlags.SetPitch; state.Pitch = source.Pitch; }
            if (source.StereoPan != state.Pan) { flags |= VoiceUpdateFlags.SetPan; state.Pan = source.StereoPan; }
            if (source.LowPass != state.LowPass || source.HighPass != state.HighPass)
            {
                flags |= VoiceUpdateFlags.SetFilter;
                state.LowPass  = source.LowPass;
                state.HighPass = source.HighPass;
            }
            if (source.Loop != state.Loop)
            {
                flags |= source.Loop ? VoiceUpdateFlags.LoopOn : VoiceUpdateFlags.LoopOff;
                state.Loop = source.Loop;
            }
            var time = 0.0f;
            switch (source.Request)
            {
                case AudioRequest.Play:
                    flags |= VoiceUpdateFlags.Play;
                    time = source.SeekPending ? source.SeekTime : Math.Max(0.0f, source.StartTime);
                    source.SeekPending = false;
                    break;
                case AudioRequest.Stop:
                    flags |= VoiceUpdateFlags.Stop;
                    break;
                case AudioRequest.Pause:
                    flags |= VoiceUpdateFlags.Pause;
                    break;
                case AudioRequest.UnPause:
                    flags |= VoiceUpdateFlags.Resume;
                    break;
            }
            // Time に書いた : 鳴らしていればそこへ飛ぶ (止まっていれば次の Play まで取っておく)
            if (source.SeekPending && state.Playing && (flags & (VoiceUpdateFlags.Play | VoiceUpdateFlags.Stop)) == 0)
            {
                flags |= VoiceUpdateFlags.Seek;
                time = source.SeekTime;
                source.SeekPending = false;
            }
            source.Request = AudioRequest.None;

            // 3. 変わった物と、鳴らしている物 (一時停止中は位置が変わらないので除く) を送る
            if (flags != VoiceUpdateFlags.None || (state.Playing && !state.Paused))
            {
                add(ref count, state.Voice, flags, volume, state, i);
                _updates[count - 1].Time = time;
            }
            else
            {
                source.Playing = state.Playing && !state.Paused;
                source.Paused  = state.Playing && state.Paused;
                source.PlayTime = state.Time;
            }
        }

        if (count > 0)
        {
            fixed (VoiceUpdate* updates = _updates)
            fixed (VoiceStatus* results = _results)
            {
                AudioNativeMethods.Audio_Update(updates, (uint)count, results);
            }
            NativeCalls = 1;
            VoicesSent = count;
            for (int n = 0; n < count; n++)
            {
                var target = _targets[n];
                ref var result = ref _results[n];
                if (target >= 0)
                {
                    ref var state = ref _states[entities[target].Id];
                    state.Playing = result.Playing != 0;
                    state.Paused  = result.Paused != 0;
                    state.Time    = result.Time;
                    ref var source = ref components[target];
                    source.Playing  = state.Playing && !state.Paused;
                    source.Paused   = state.Playing && state.Paused;
                    source.PlayTime = state.Time;
                }
                else
                {
                    var shot = _oneShots[~target];
                    shot.Started = result.Playing != 0;
                    shot.Paused  = result.Paused != 0;
                    _oneShots[~target] = shot;
                }
            }
            // 鳴り終わった PlayOneShot の音は消す
            for (int n = _oneShots.Count - 1; n >= 0; n--)
            {
                if (_oneShots[n].Started) continue;
                AudioNativeMethods.Audio_DestroyVoice(_oneShots[n].Voice);
                _oneShots.RemoveAt(n);
            }
        }

        var playing = 0;
        for (int i = 0; i < components.Length; i++) if (components[i].Playing) playing++;
        foreach (var shot in _oneShots) if (!shot.Paused) playing++;
        PlayingCount = playing;
    }

    private void add(ref int count, uint voice, VoiceUpdateFlags flags, float volume, in VoiceState state, int target)
    {
        ensureCapacity(count + 1);
        _updates[count] = new VoiceUpdate
        {
            Voice = voice, Flags = flags, Volume = volume, Pitch = state.Pitch, Pan = state.Pan,
            LowPassHz = state.LowPass, HighPassHz = state.HighPass,
        };
        _targets[count] = target;
        count++;
    }

    private void ensureCapacity(int size)
    {
        if (size <= _updates.Length) return;
        var newSize = Math.Max(size, _updates.Length * 2);
        Array.Resize(ref _updates, newSize);
        Array.Resize(ref _results, newSize);
        Array.Resize(ref _targets, newSize);
    }

    // PlayOneShot : 持ち主の今の値 (音量 / ピッチ / パン / フィルター) を、変わった時だけ送る。鳴っている物は鳴り終わりを調べる
    //   持ち主が無効になったら止める (AudioSource の音と同じ)。結果で Started が false (鳴り終わった / 鳴らせなかった) になった物は消す
    private void prepareOneShots(Entity owner, float volume, ref AudioSource source, bool active, ref int count)
    {
        for (int n = 0; n < _oneShots.Count; n++)
        {
            var shot = _oneShots[n];
            if (shot.Owner != owner) continue;
            var flags = VoiceUpdateFlags.None;
            if (!active)
            {
                flags |= VoiceUpdateFlags.Stop;
            }
            else
            {
                var v = volume * shot.Scale;
                if (v != shot.Volume) { flags |= VoiceUpdateFlags.SetVolume; shot.Volume = v; }
                if (source.Pitch != shot.Pitch) { flags |= VoiceUpdateFlags.SetPitch; shot.Pitch = source.Pitch; }
                if (source.StereoPan != shot.Pan) { flags |= VoiceUpdateFlags.SetPan; shot.Pan = source.StereoPan; }
                if (source.LowPass != shot.LowPass || source.HighPass != shot.HighPass)
                {
                    flags |= VoiceUpdateFlags.SetFilter;
                    shot.LowPass = source.LowPass;
                    shot.HighPass = source.HighPass;
                }
                // 持ち主への Stop / Pause / UnPause は PlayOneShot の音にも (Play は掛けない : Unity と同じ)
                if (source.Request == AudioRequest.Stop) flags |= VoiceUpdateFlags.Stop;
                else if (source.Request == AudioRequest.Pause) flags |= VoiceUpdateFlags.Pause;
                else if (source.Request == AudioRequest.UnPause) flags |= VoiceUpdateFlags.Resume;
                if (!shot.Started) flags |= VoiceUpdateFlags.Play;   // 頼まれたばかり (次の更新で鳴らす)
            }
            _oneShots[n] = shot;
            if (flags == VoiceUpdateFlags.None && shot.Paused) continue;
            ensureCapacity(count + 1);
            _updates[count] = new VoiceUpdate
            {
                Voice = shot.Voice, Flags = flags, Volume = shot.Volume, Pitch = shot.Pitch, Pan = shot.Pan,
                LowPassHz = shot.LowPass, HighPassHz = shot.HighPass,
            };
            _targets[count] = ~n;
            count++;
        }
    }

    // 持ち主の AudioSource が無い (Removed より前に作った頼みなど) PlayOneShot の音 : 止めて消す
    private void removeOrphanOneShots(World world, ComponentPool<AudioSource> pool)
    {
        for (int n = _oneShots.Count - 1; n >= 0; n--)
        {
            var owner = _oneShots[n].Owner;
            if (world.IsAlive(owner) && pool.Has(owner.Id)) continue;
            _pendingDestroy.Add(_oneShots[n].Voice);
            _oneShots.RemoveAt(n);
        }
    }

    // v4.1 : ゲーム全体の一時停止 (エディターの Pause)。変わった時だけ C++ を呼ぶ
    private bool _gamePaused;
    public void SetGamePaused(bool paused)
    {
        if (!_enabled || _gamePaused == paused) return;
        _gamePaused = paused;
        try { AudioNativeMethods.Audio_SetGamePaused(paused); }
        catch (EntryPointNotFoundException) { }   // 古い Audio.dll : 一時停止しない (以前と同じ)
    }

    // v4.1 : C++ 側の数 (確認 / プロファイラー用)
    public AudioStats GetStats()
    {
        if (!_enabled) return default;
        AudioNativeMethods.Audio_GetStats(out var native);
        return new AudioStats(native, PlayingCount, _oneShots.Count, VoicesSent, NativeCalls, LastMilliseconds);
    }

    // 再生していない間 (エディターの編集中 / 一時停止) に毎フレーム呼ぶ (v1.6)
    //   外された AudioSource のボイスの削除だけ行う。以前は Update が再生中しか呼ばれず、Stop でシーンを消しても
    //   削除の予約が残ったままで、音が鳴り続けた。編集中に届いた Play() は捨てる (編集中は鳴らさない)
    //   v4.1 : 一時停止中は鳴っている音を止める (以前は Pause しても鳴り続けた)。続きは再生に戻った時の Update で
    public void UpdateStopped()
    {
        if (!_enabled) return;
        SetGamePaused(true);
        flushDestroy();
        _posted.Clear();
    }

    // 全部の音を止めて、ボイスを削除する (v1.6。Engine.EndPlay : エディターの Stop)
    //   AudioSource は次に再生した時に、ボイスを作り直す (PlayOnStart ならその時に鳴る)
    public void StopAll()
    {
        if (!_enabled) return;
        flushDestroy();
        _posted.Clear();
        for (int i = 0; i < _states.Length; i++)
        {
            ref var state = ref _states[i];
            if (state.Active && state.Voice != AudioNativeMethods.InvalidHandle) AudioNativeMethods.Audio_DestroyVoice(state.Voice);
            state = default;
        }
        foreach (var shot in _oneShots) AudioNativeMethods.Audio_DestroyVoice(shot.Voice);
        _oneShots.Clear();
        PlayingCount = 0;
    }

    // コピーから届いた頼みを本物の AudioSource へ (届いた順。同じ物へ何度も来たら最後の物)
    //   v4.1 : PlayOneShot はここでボイスを作る (鳴らすのはこのフレームの Audio_Update)
    private void applyPosted(World world, ComponentPool<AudioSource> pool)
    {
        if (_posted.Count == 0) return;
        foreach (var (entity, request, time, clip, scale) in _posted)
        {
            if (!world.IsAlive(entity) || !pool.Has(entity.Id)) continue;   // もう無い物 (削除された) は捨てる
            ref var source = ref pool.Get(entity.Id);
            if (clip.IsValid)
            {
                if (!world.IsActive(entity)) continue;   // 無効な物では鳴らさない
                var voice = AudioNativeMethods.Audio_CreateVoice(clip.Handle);
                if (voice == AudioNativeMethods.InvalidHandle) continue;
                if (_oneShots.Count >= MaxOneShots)
                {
                    AudioNativeMethods.Audio_DestroyVoice(_oneShots[0].Voice);   // 一番古い物を止める
                    _oneShots.RemoveAt(0);
                }
                _oneShots.Add(new OneShot { Owner = entity, Voice = voice, Scale = Math.Max(0.0f, scale), Volume = 1.0f, Pitch = 1.0f });
                continue;
            }
            if (request == AudioRequest.Seek)
            {
                source.SeekPending = true;
                source.SeekTime    = time;
                continue;
            }
            source.Request = request;
        }
        _posted.Clear();
    }

    private void flushDestroy()
    {
        if (_pendingDestroy.Count == 0) return;
        foreach (var voice in _pendingDestroy) AudioNativeMethods.Audio_DestroyVoice(voice);
        _pendingDestroy.Clear();
    }
}

/// <summary>
/// v4.1 : 音の数と C++ (XAudio2) の様子 (確認 / プロファイラー用。engine.Audio.Stats)
/// </summary>
public readonly struct AudioStats
{
    internal AudioStats(in NativeAudioStats n, int playing, int oneShots, int voicesSent, int nativeCalls, double milliseconds)
    {
        UpdateMilliseconds = milliseconds;
        Sounds = (int)n.Sounds;
        Voices = (int)n.Voices;
        VoicesPlaying = (int)n.VoicesPlaying;
        ActiveSourceVoices = (int)n.ActiveSourceVoices;
        SoundBytes = (long)n.SoundBytes;
        AudioThreadUsage = n.TotalCycles > 0 ? (double)n.AudioCycles / n.TotalCycles : 0.0;
        Glitches = (int)n.Glitches;
        LatencyMilliseconds = n.SampleRate > 0 ? n.LatencySamples * 1000.0 / n.SampleRate : 0.0;
        SampleRate = (int)n.SampleRate;
        OutputChannels = (int)n.OutputChannels;
        GamePaused = n.GamePaused != 0;
        SourcesPlaying = playing;
        OneShots = oneShots;
        VoicesSentLastFrame = voicesSent;
        NativeCallsLastFrame = nativeCalls;
    }

    /// <summary>読み込んだサウンドの数 / メモリ (バイト)</summary>
    public int Sounds { get; }
    public long SoundBytes { get; }
    /// <summary>作ったボイス / C++ で鳴らしているボイス (一時停止中を含む) / XAudio2 が処理しているボイス</summary>
    public int Voices { get; }
    public int VoicesPlaying { get; }
    public int ActiveSourceVoices { get; }
    /// <summary>XAudio2 の処理のスレッドの使用率 (1 コアに対する割合。前に Stats を読んでからの平均。スレッドが複数なら足した物。続けて読むと間が短くて当てにならない)</summary>
    public double AudioThreadUsage { get; }
    /// <summary>音が途切れた回数 (起動してから) / 今の遅延 (ms)</summary>
    public int Glitches { get; }
    public double LatencyMilliseconds { get; }
    public int SampleRate { get; }
    public int OutputChannels { get; }
    /// <summary>エディターの Pause で全体を一時停止しているか</summary>
    public bool GamePaused { get; }
    /// <summary>鳴っている AudioSource + PlayOneShot の数 / そのうち PlayOneShot</summary>
    public int SourcesPlaying { get; }
    public int OneShots { get; }
    /// <summary>最後の更新で C++ に送ったボイスの数 / 呼んだ回数 (0 か 1)</summary>
    public int VoicesSentLastFrame { get; }
    public int NativeCallsLastFrame { get; }
    /// <summary>最後の AudioSystem の更新 (C#) にかかった時間 (ms。C++ の呼び出しを含む)</summary>
    public double UpdateMilliseconds { get; }
}
