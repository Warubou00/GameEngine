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
//   v4.2 (SD2) :
//     - 3D : Spatial で Transform のある音は、位置 / 速さ / 向きとリスナーを C++ へ送り、X3DAudio で定位 / 距離の減衰 / コーン / ドップラーを
//       計算する (Audio_UpdateEx。以前は C# で距離から音量を下げるだけで、左右は変わらなかった)
//     - ボイスの管理 : 鳴っている音が MaxRealVoices を超えたら、Priority の低い物 → 聞こえにくい物 (音量 × 距離の減衰) から仮想ボイスにする。
//       距離の減衰が 0 (Linear で MaxDistance より遠い) の 3D の音は、いつも仮想ボイス。仮想ボイスは XAudio2 のボイスを止め、位置は C# が
//       実際の時間 × ピッチで進める (ループは戻り、ループしない音は最後で止まる)。実ボイスに戻る時はその位置へ Seek して続ける
//     - 処理する物を絞った : 鳴っている物 / 頼みの来た物 / 付けた・置き換えた物 / PlayOneShot の持ち主 / 一覧の一部 (1 フレーム最大
//       ScanPerFrame 個。Clip を ref で差し替えた物を見つける) だけ。以前は毎フレーム全部の AudioSource を調べていた
//   v4.4 (SD4) : ミキサー (AudioMixerRuntime)。ボイスは AudioSource.Output のバスへ出す (変わった時だけ Audio_SetVoiceOutput)。
//               シーンに AudioReverbZone があれば、聞く位置で一番強いゾーンをリバーブのバスに入れ、3D の音は ReverbSend で送る。
//               スナップショット / ダッキングはフレームの最後 (Mixer.Update)
//   v4.5 (SD5) : 音のイベント (SoundEvent) と BGM。イベントの音は PlayOneShot と同じ「持ち主に付いた別のボイス」(インスタンス番号で束ねる。
//               Layer は 1 回で何本も) で、揺らぎ / 遅らせる / フェード / ループ / 自分のバスを持つ。持ち主の無い物 (Audio.PlayOneShot /
//               PlayMusic) は位置 (3D) とバスを自分で持つ。AudioSource.Event の音は Play() / Stop() / IsPlaying がその音のインスタンスに掛かる。
//               止める / 奪う時は印 (Kill) を付けて次の送りで止める (このフレームに並べた番号をずらさない)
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
        public bool  Playing;   // C++ で鳴らしている (一時停止中 / 仮想ボイスも true)
        // v4.1
        public bool  Paused;
        public float Time;
        public float Pitch, Pan, LowPass, HighPass;
        // v4.2
        public bool    Virtual;         // 仮想ボイス (C++ のボイスは止めてある。Time は C# が進める)
        public bool    Spatial;         // C++ に 3D を送っている (やめる時に Set2D)
        public float   Length;          // 音の長さ (秒)
        public Vector3 LastPosition;    // 速さ (ドップラー) 用
        public bool    HasLastPosition;
        public int     ActiveSlot;      // _active の番号 + 1 (0 = 入っていない)
        public int     WorkStamp;       // このフレームの処理に入れた (重ねて入れない)
        // v4.4 : 出力先 (Want = 決めた物、Sent = C++ に送った物。C++ のボイスは作った時マスター)
        public int     RouteVersion;
        public string? Output;
        public float   ReverbWanted;
        public uint    WantBus, WantReverbBus, SentBus, SentReverbBus;
        public float   WantReverbLevel, SentReverbLevel;
    }

    // v4.1 : PlayOneShot の音 (1 回鳴らして、鳴り終わったら消す)
    private struct OneShot
    {
        public Entity Owner;
        public uint   Voice;
        public float  Scale;
        public float  Volume, Pitch, Pan, LowPass, HighPass;
        public bool   Started, Paused;
        // v4.2
        public bool   Virtual, Spatial;
        public float  Time, Length;
        // v4.4 : 送った出力先
        public uint   SentBus, SentReverbBus;
        public float  SentReverbLevel;
        // v4.5 : 音のイベント / BGM / 持ち主の無い音
        public SoundEvent? Event;
        public int    Instance;            // 1 回鳴らした物の番号 (Layer の音は同じ番号)
        public float  Gain, PitchScale;    // Entry の音量 × 揺らぎ / Entry のピッチ × 揺らぎ
        public float  Delay;               // 鳴らし始めるまでの秒 (待っている間はボイスを鳴らさない)
        public float  Fade, FadeTarget, FadeSpeed;   // フェード (0〜1。FadeSpeed は 1 秒に動く量)
        public bool   StopWhenFaded;       // フェードで 0 になったら止める (Stop / 奪う / クロスフェード)
        public bool   Loop, Main, Music, Kill;   // Main = AudioSource.Event の Play の音、Kill = 次の送りで止めて消す
        public string? Output;             // 自分のバス (null = 持ち主の Output。持ち主が無ければ既定)
        public bool   HasPosition;         // 持ち主の無い 3D の音
        public Vector3 Position;
        public int    PriorityOverride;    // -1 = 持ち主の Priority (持ち主が無ければ 128)
        public float  Audibility;          // 最後に決めた聞こえる大きさ (Quietest で奪う物)
        public string? SoundPath;          // v4.6 : 鳴らしている音のパス (音のプロファイラー)
    }

    // v4.2 : このフレームに処理する物 (ボイスの管理で実 / 仮想を決めてから C++ へ送る)
    private struct Pending
    {
        public int   Target;          // >= 0 : プールの番号、< 0 : ~(PlayOneShot の番号)
        public int   Id;              // エンティティの番号
        public uint  Voice;
        public VoiceUpdateFlags Flags;
        public float Volume, Pitch, Pan, LowPass, HighPass, Time;
        public float CurrentTime;     // 仮想ボイスの今の位置 (実ボイスに戻す時の Seek)
        public Voice3D Spatial;
        public bool  Is3D;            // 3D で送る
        public bool  Was3D;           // C++ に 3D を送っていた
        public bool  Candidate;       // このフレームの頼みの後も鳴っている (一時停止でない)
        public bool  Playing;         // このフレームの頼みの後も C++ で鳴らしている (一時停止 / 仮想を含む)
        public bool  Virtual;         // 今 (このフレームの前) の状態
        public bool  ForceVirtual;    // 距離の減衰が 0 (実ボイスにしない)
        public bool  WantVirtual;     // 決めた後の状態
        public int   Priority;
        public float Audibility;      // 聞こえる大きさ (音量 × 距離の減衰。優先度が同じ物の順番)
    }

    private readonly bool _enabled;
    private VoiceState[] _states = new VoiceState[64];   // エンティティの番号 → ボイス
    private readonly List<uint> _pendingDestroy = new();
    private readonly List<OneShot> _oneShots = new();

    // v4.2 : 鳴っている (C++ で Play した) AudioSource のエンティティの番号 / 次のフレームに調べる物 (付けた / 置き換えた / 頼みが残った)
    private readonly List<int> _active = new();
    private List<int> _dirty = new(), _nextDirty = new();
    private readonly List<int> _work = new();
    private readonly List<int> _rank = new();
    private readonly Comparison<int> _compareRank;
    private int _frame;
    private int _scanCursor;
    private long _lastTimestamp;
    private Vector3 _lastListenerPosition;
    private bool _hasLastListener;

    // 毎フレームの割り当てを避けるため、配列は使い回す (足りなくなった時だけ大きくする)
    //   _targets : >= 0 なら AudioSource の番号 (プールの並び)、< 0 なら ~(PlayOneShot の番号)、int.MinValue は外から頼まれた 3D (カットシーン)
    private VoiceUpdate[] _updates   = new VoiceUpdate[16];
    private Voice3D[]     _spatial   = new Voice3D[16];
    private VoiceStatus[] _results   = new VoiceStatus[16];
    private int[]         _targets   = new int[16];
    private int[]         _pendingOf = new int[16];   // 送った物 → _pending の番号
    private Pending[]     _pending   = new Pending[16];

    // v4.2 : カットシーンの 3D の音 (CutsceneSystem が毎フレーム頼む。同じ Audio_UpdateEx で送る)
    private readonly List<(uint Voice, Voice3D Spatial)> _external = new();

    // v4.4 (SD4) : ミキサー (バス)。音が使えない時は null
    private readonly AudioMixerRuntime? _mixer;
    internal AudioMixerRuntime? Mixer => _mixer;
    private bool _zonesPresent;          // シーンに有効な AudioReverbZone がある (3D の音をリバーブへ送る)
    private long _lastMixerTimestamp;
    /// <summary>v4.4 : 最後の更新でミキサーが C++ を呼んだ回数 (音量 / エフェクト / メーター)</summary>
    public int MixerNativeCalls => _mixer?.NativeCalls ?? 0;
    /// <summary>v4.4 : 最後の更新でボイスの出力先を変えた回数</summary>
    public int RouteCalls { get; private set; }
    /// <summary>v4.4 : 聞く位置のリバーブのゾーン (一番強い物のプリセットと重み。ゾーンが無ければ Present = false)</summary>
    public (bool Present, ReverbPreset Preset, float Weight) Zone { get; private set; }

    /// <summary>v4.4 : 使うミキサーを替える (null = 既定)。次の更新でバスを作り直し、ボイスは出力先を入れ直す</summary>
    internal void SetMixer(AudioMixer? mixer)
    {
        _projectMixer = mixer;
        if (!_mixerOverridden) _mixer?.SetMixer(mixer);   // v5.0 : Audio.UseMixer の間はプロジェクトのミキサーを覚えるだけ
    }

    // v5.0 : Audio.UseMixer (この再生の間だけ使うミキサー。再生を終える (StopAll) とプロジェクトのミキサーに戻る)
    private AudioMixer? _projectMixer;
    private bool _mixerOverridden;

    /// <summary>v5.0 : この再生の間だけ使うミキサー (null = プロジェクトのミキサーへ戻す)</summary>
    internal void UseMixer(AudioMixer? mixer)
    {
        _mixerOverridden = mixer != null;
        _mixer?.SetMixer(mixer ?? _projectMixer);
    }
    internal bool MixerOverridden => _mixerOverridden;

    // プロファイラー用 : 鳴っている AudioSource の数 (v4.1 : PlayOneShot の音も数える。一時停止中は数えない)
    public int PlayingCount { get; private set; }
    // v4.1 : 最後の更新で C++ に送ったボイスの数 / Audio_Update を呼んだ回数 (確認 / 測定用)
    public int VoicesSent { get; private set; }
    public int NativeCalls { get; private set; }
    public int OneShotCount => _oneShots.Count;
    // v4.1 : 最後の Update にかかった時間 (ms。C++ の呼び出しを含む)
    public double LastMilliseconds { get; private set; }
    // v4.2 : 最後の更新の実ボイス (音を出している) / 仮想ボイスの数 / 調べた AudioSource の数
    public int RealVoices { get; private set; }
    public int VirtualVoices { get; private set; }
    public int SourcesProcessed { get; private set; }

    // PlayOneShot で同時に鳴らせる数 (超えたら一番古い物を止める)
    public const int MaxOneShots = 256;
    // v4.2 : 同時に音を出すボイスの上限 (engine.Audio.MaxRealVoices / ProjectSettings の Audio)
    public int MaxRealVoices = AudioSettings.DefaultMaxRealVoices;
    // v4.2 : 鳴っていない AudioSource を 1 フレームに調べる数 (これ以下なら毎フレーム全部。Clip を ref で差し替えた物を見つける)
    public const int ScanPerFrame = 1024;
    // 速さ (m/s) がこれを超えたら瞬間移動として 0 にする (ドップラーで変な高さにならないように)
    private const float TeleportSpeed = 340.0f;

    // v1.6 : AudioSource のコピーからの Play() / Stop() (持ち主のエンティティ宛て)。次の Update の始めに本物へ入れる
    //   エンジンは 1 つなので、最後に作った AudioSystem が受け取る
    private static AudioSystem? s_current;

    // v4.3 (SD3) : Sound を読み直した (C++ はそのサウンドのボイスを破棄した)。使っていた AudioSource は次の更新でボイスを作り直す
    //   (鳴っていた物は止まる。PlayOnStart の物はまた鳴る)
    internal static void NotifySoundReloaded(uint clip)
    {
        if (s_current is not { _enabled: true } system) return;
        system.soundReloaded(clip);
    }

    private void soundReloaded(uint clip)
    {
        for (int id = 0; id < _states.Length; id++)
        {
            ref var state = ref _states[id];
            if (!state.Active || state.Clip != clip) continue;
            setActive(id, false);
            state = default;   // ボイスは C++ が破棄した (消さない)
            _dirty.Add(id);
        }
        // PlayOneShot の音は、次の Audio_Update で「ボイスが無い」と返って消える
    }
    private readonly List<(Entity Entity, AudioRequest Request, float Time, Sound Clip, float Scale, SoundEvent? Event)> _posted = new();

    internal static void Post(Entity owner, AudioRequest request, float time = 0.0f)
    {
        if (owner.IsNull || s_current is not { _enabled: true } system) return;
        system._posted.Add((owner, request, time, default, 0.0f, null));
    }

    // v4.1 : PlayOneShot (Request の欄を使わずに、いつもこちらを通る)
    internal static void PostOneShot(Entity owner, Sound clip, float scale)
    {
        if (owner.IsNull || !clip.IsValid || s_current is not { _enabled: true } system) return;
        system._posted.Add((owner, AudioRequest.None, 0.0f, clip, scale, null));
    }

    // v4.5 : AudioSource.PlayOneShot(SoundEvent)
    internal static void PostEvent(Entity owner, SoundEvent ev, float scale)
    {
        if (owner.IsNull || s_current is not { _enabled: true } system) return;
        system._posted.Add((owner, AudioRequest.None, 0.0f, default, scale, ev));
    }

    // v4.2 : カットシーンの 3D の音 (このフレームの Audio_UpdateEx で 3D を計算する。毎フレーム頼む)
    internal static void PostSpatial(uint voice, in Voice3D spatial)
    {
        if (voice == AudioNativeMethods.InvalidHandle || s_current is not { _enabled: true } system) return;
        system._external.Add((voice, spatial));
    }

    // AudioSource.IsPlaying : 持ち主のボイスの状態 (知らなければ fallback = その AudioSource が覚えている値)
    internal static bool IsPlayingOf(Entity owner, bool fallback)
    {
        if (owner.IsNull || s_current is not { } system) return fallback;
        if (system.mainState(owner) == 1) return true;   // v4.5 : AudioSource.Event の音が鳴っている
        if ((uint)owner.Id >= (uint)system._states.Length) return fallback;
        ref var state = ref system._states[owner.Id];
        return state.Active ? state.Playing && !state.Paused : fallback;
    }

    internal static bool IsPausedOf(Entity owner, bool fallback)
    {
        if (owner.IsNull || s_current is not { } system) return fallback;
        if (system.mainState(owner) == 2) return true;
        if ((uint)owner.Id >= (uint)system._states.Length) return fallback;
        ref var state = ref system._states[owner.Id];
        return state.Active ? state.Playing && state.Paused : fallback;
    }

    // v4.5 : AudioSource.Event の Play の音 : 0 = 無い、1 = 鳴っている (待っている物も)、2 = 全部一時停止
    private int mainState(Entity owner)
    {
        var result = 0;
        foreach (var shot in _oneShots)
        {
            if (!shot.Main || shot.Owner != owner || shot.Kill) continue;
            if (!shot.Paused) return 1;
            result = 2;
        }
        return result;
    }

    // ---------------------------------------------------------------------
    // v4.5 (SD5) : 音のイベント / 持ち主の無い音 / BGM / パラメーター
    // ---------------------------------------------------------------------
    private int _nextInstance = 1;
    private double _clock;   // 鳴らしている時間 (秒。Cooldown に使う。一時停止の間は進まない)
    private readonly Dictionary<SoundEvent, double> _lastPlayed = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, float> _parameters = new(StringComparer.OrdinalIgnoreCase);
    private int _music;
    private object? _musicAsset;

    internal void SetParameter(string name, float value) { if (!string.IsNullOrEmpty(name)) _parameters[name] = value; }
    internal float GetParameter(string name) => _parameters.TryGetValue(name ?? "", out var v) ? v : 0.0f;
    internal int MusicInstance => _music;

    /// <summary>持ち主の無い音 (位置があれば 3D)。戻り値 = インスタンス番号 (0 = 鳴らさなかった)</summary>
    internal int PlayGlobal(SoundEvent? ev, Sound clip, Vector3? position, float scale)
    {
        if (!_enabled) return 0;
        return ev != null ? spawnEvent(Entity.Null, ev, scale, main: false, music: false, position, -1.0f)
                          : spawnClip(Entity.Null, clip, scale, music: false, position, 0.0f);
    }

    /// <summary>BGM : 今の BGM を crossFade 秒で小さくして止め、新しい物を crossFade 秒で大きくする (同じ物が鳴っていれば何もしない)</summary>
    internal int PlayMusic(SoundEvent? ev, Sound clip, float crossFade)
    {
        if (!_enabled) return 0;
        object? asset = ev != null ? ev : clip.IsValid ? clip.Path : null;
        if (asset == null) return 0;
        crossFade = MathF.Max(0.0f, float.IsFinite(crossFade) ? crossFade : 0.0f);
        if (_music != 0 && Equals(asset, _musicAsset) && isInstanceAlive(_music, includeStopping: false)) return _music;
        if (_music != 0) StopInstance(_music, crossFade);
        var id = ev != null ? spawnEvent(Entity.Null, ev, 1.0f, main: false, music: true, null, crossFade > 0.0f ? crossFade : ev.FadeIn)
                            : spawnClip(Entity.Null, clip, 1.0f, music: true, null, crossFade);
        _music = id;
        _musicAsset = id != 0 ? asset : null;
        return id;
    }

    internal void StopMusic(float fade)
    {
        if (_music != 0) StopInstance(_music, fade);
        _music = 0;
        _musicAsset = null;
    }

    /// <summary>インスタンスを止める (fade 秒で小さくしてから。0 ならすぐ)</summary>
    internal void StopInstance(int instance, float fade)
    {
        if (instance == 0) return;
        for (int i = 0; i < _oneShots.Count; i++)
        {
            var shot = _oneShots[i];
            if (shot.Instance != instance || shot.Kill) continue;
            beginStop(ref shot, fade);
            _oneShots[i] = shot;
        }
    }

    private static void beginStop(ref OneShot shot, float fade)
    {
        if (fade > 0.0f && float.IsFinite(fade) && shot.Started && shot.Fade > 0.0f)
        {
            shot.FadeTarget = 0.0f;
            shot.FadeSpeed = MathF.Max(shot.Fade, 1e-3f) / fade;
            shot.StopWhenFaded = true;
        }
        else shot.Kill = true;
    }

    internal bool IsInstancePlaying(int instance) => isInstanceAlive(instance, includeStopping: true);

    private bool isInstanceAlive(int instance, bool includeStopping)
    {
        if (instance == 0) return false;
        foreach (var shot in _oneShots)
            if (shot.Instance == instance && !shot.Kill && (includeStopping || !shot.StopWhenFaded)) return true;
        return false;
    }

    /// <summary>インスタンスの今の音量の倍率 (揺らぎ × フェード × 倍率。持ち主 / 全体の音量は掛けない)。無ければ -1</summary>
    internal float InstanceVolume(int instance)
    {
        var result = -1.0f;
        foreach (var shot in _oneShots)
            if (shot.Instance == instance && !shot.Kill) result = MathF.Max(result, shot.Scale * shot.Gain * shot.Fade);
        return result;
    }

    /// <summary>そのイベントの鳴っている (止めている途中でない) インスタンスの数</summary>
    internal int InstanceCount(SoundEvent ev)
    {
        var seen = new HashSet<int>();
        foreach (var shot in _oneShots)
            if (ReferenceEquals(shot.Event, ev) && !shot.Kill && !shot.StopWhenFaded) seen.Add(shot.Instance);
        return seen.Count;
    }

    /// <summary>そのイベントのインスタンスの番号 (古い順)</summary>
    internal int[] InstancesOf(SoundEvent ev)
    {
        var list = new SortedSet<int>();
        foreach (var shot in _oneShots)
            if (ReferenceEquals(shot.Event, ev) && !shot.Kill && !shot.StopWhenFaded) list.Add(shot.Instance);
        return list.ToArray();
    }

    // イベントを 1 回鳴らす : Cooldown / 数の上限 (奪う) / 選ぶ / 揺らぎ。fadeIn < 0 ならイベントの FadeIn
    private int spawnEvent(Entity owner, SoundEvent ev, float scale, bool main, bool music, Vector3? position, float fadeIn)
    {
        if (ev.Cooldown > 0.0f && _lastPlayed.TryGetValue(ev, out var last) && _clock - last < ev.Cooldown) return 0;
        if (ev.MaxInstances > 0)
        {
            var instances = InstancesOf(ev);
            if (instances.Length >= ev.MaxInstances)
            {
                if (ev.Steal == SoundEventSteal.None) return 0;
                var victim = instances[0];   // 一番古い物
                if (ev.Steal == SoundEventSteal.Quietest)
                {
                    var quietest = float.MaxValue;
                    foreach (var id in instances)
                    {
                        var loudness = 0.0f;
                        foreach (var shot in _oneShots)
                            if (shot.Instance == id && !shot.Kill) loudness = MathF.Max(loudness, shot.Started ? shot.Audibility : shot.Scale * shot.Gain);
                        if (loudness < quietest) { quietest = loudness; victim = id; }
                    }
                }
                StopInstance(victim, 0.0f);
            }
        }
        var chosen = ev.Choose(GetParameter(ev.Parameter));
        if (chosen.Length == 0) return 0;
        var (volume, pitch) = ev.RollVariation();
        var instance = nextInstance();
        var added = 0;
        if (fadeIn < 0.0f) fadeIn = ev.FadeIn;
        foreach (var index in chosen)
        {
            var clip = ev.ClipOf(index);
            if (!clip.IsValid) continue;
            var entry = ev.Entries[index];
            if (addShot(owner, clip, scale, instance, ev, Math.Max(0.0f, entry.Volume) * volume, Math.Clamp(entry.Pitch, 0.001f, 4.0f) * pitch,
                        MathF.Max(0.0f, entry.Delay), fadeIn, ev.Loop || music, main, music, string.IsNullOrEmpty(ev.Output) ? (music ? "Music" : null) : ev.Output,
                        position, music ? 0 : ev.Priority)) added++;
        }
        if (added == 0) return 0;
        _lastPlayed[ev] = _clock;
        return instance;
    }

    private int spawnClip(Entity owner, Sound clip, float scale, bool music, Vector3? position, float fadeIn)
    {
        if (!clip.IsValid) return 0;
        var instance = nextInstance();
        return addShot(owner, clip, scale, instance, null, 1.0f, 1.0f, 0.0f, fadeIn, music, false, music, music ? "Music" : null, position, music ? 0 : -1) ? instance : 0;
    }

    private int nextInstance()
    {
        var id = _nextInstance++;
        if (_nextInstance <= 0) _nextInstance = 1;
        return id;
    }

    // ボイスを作って一覧に足す (鳴らすのは次の送り)。上限を超えたら一番古い物に Kill を付ける (番号をずらさない)
    private bool addShot(Entity owner, Sound clip, float scale, int instance, SoundEvent? ev, float gain, float pitch, float delay, float fadeIn,
                         bool loop, bool main, bool music, string? output, Vector3? position, int priority)
    {
        var voice = AudioNativeMethods.Audio_CreateVoice(clip.Handle);
        if (voice == AudioNativeMethods.InvalidHandle) return false;
        var alive = 0;
        foreach (var s in _oneShots) if (!s.Kill) alive++;
        if (alive >= MaxOneShots)
        {
            for (int i = 0; i < _oneShots.Count; i++)
            {
                if (_oneShots[i].Kill || _oneShots[i].Music) continue;
                var oldest = _oneShots[i];
                oldest.Kill = true;
                _oneShots[i] = oldest;
                break;
            }
        }
        _oneShots.Add(new OneShot
        {
            Owner = owner, Voice = voice, Scale = Math.Max(0.0f, scale), Volume = 1.0f, Pitch = 1.0f, Length = clip.Length,
            SentBus = AudioNativeMethods.InvalidHandle, SentReverbBus = AudioNativeMethods.InvalidHandle,
            Event = ev, Instance = instance, Gain = gain, PitchScale = pitch, Delay = delay, SoundPath = clip.Path,
            Fade = fadeIn > 0.0f ? 0.0f : 1.0f, FadeTarget = 1.0f, FadeSpeed = fadeIn > 0.0f ? 1.0f / fadeIn : 0.0f,
            Loop = loop, Main = main, Music = music, Output = output,
            HasPosition = position.HasValue, Position = position ?? default, PriorityOverride = priority,
        });
        return true;
    }

    // ---------------------------------------------------------------------
    // v4.6 (SD6) : 聞く人の警告 / 音のプロファイラー
    // ---------------------------------------------------------------------
    private bool _listenerWarned;

    /// <summary>有効な AudioListener の数 (最後の更新)。0 ならカメラの位置で聞く</summary>
    public int ListenerCount { get; private set; }
    /// <summary>聞いている位置 (最後の更新)</summary>
    public Vector3 ListenerPosition { get; private set; }
    /// <summary>聞く人の警告を出した回数 (確認 / テスト用)</summary>
    public int ListenerWarnings { get; private set; }

    // 3D の音が鳴っているのに AudioListener が無い / 2 つ以上ある時、再生ごとに 1 回だけ Console に出す
    private void warnListener(int count)
    {
        var spatial = false;
        foreach (var id in _active) if (_states[id].Spatial && _states[id].Playing) { spatial = true; break; }
        if (!spatial) foreach (var shot in _oneShots) if (shot.Spatial || shot.HasPosition) { spatial = true; break; }
        if (!spatial) return;
        _listenerWarned = true;
        ListenerWarnings++;
        Console.WriteLine(count == 0
            ? "[Audio] Warning : no active AudioListener in the scene. 3D sounds are heard from the main camera (add an AudioListener to the camera or the player)."
            : $"[Audio] Warning : {count} active AudioListeners. Only the first one is used (remove the others).");
    }

    /// <summary>鳴っている音の一覧 (音のプロファイラー)。into を空にして入れる</summary>
    internal void CollectVoices(World world, List<AudioVoiceInfo> into)
    {
        into.Clear();
        var pool = world.GetPool<AudioSource>();
        foreach (var id in _active)
        {
            ref var state = ref _states[id];
            if (!state.Playing || !pool.Has(id)) continue;
            ref var source = ref pool.Get(id);
            into.Add(new AudioVoiceInfo
            {
                Owner = source.Owner, Kind = AudioVoiceKind.Source, Sound = source.Clip.IsValid ? source.Clip.Path : "",
                Volume = state.Volume, Pitch = state.Pitch, Time = state.Time, Length = state.Length,
                Virtual = state.Virtual, Paused = state.Paused, Spatial = state.Spatial, Bus = string.IsNullOrEmpty(state.Output) ? AudioMixer.DefaultBus : state.Output,
            });
        }
        foreach (var shot in _oneShots)
        {
            if (shot.Kill) continue;
            var output = shot.Output;
            if (output == null && !shot.Owner.IsNull && pool.Has(shot.Owner.Id)) output = pool.Get(shot.Owner.Id).Output;
            into.Add(new AudioVoiceInfo
            {
                Owner = shot.Owner, Instance = shot.Instance, Event = shot.Event?.Path ?? (shot.Event != null ? "(code)" : null),
                Kind = shot.Music ? AudioVoiceKind.Music : shot.Event != null ? AudioVoiceKind.Event : AudioVoiceKind.OneShot,
                Sound = shot.SoundPath ?? "", Volume = shot.Volume * shot.Scale * shot.Gain * shot.Fade, Pitch = shot.Pitch * shot.PitchScale,
                Time = shot.Time, Length = shot.Length, Virtual = shot.Virtual, Paused = shot.Paused, Spatial = shot.Spatial || shot.HasPosition,
                Waiting = shot.Delay > 0.0f, Fading = shot.StopWhenFaded || shot.Fade < shot.FadeTarget,
                Bus = string.IsNullOrEmpty(output) ? AudioMixer.DefaultBus : output,
            });
        }
    }

    internal static float TimeOf(Entity owner, float fallback)
    {
        if (owner.IsNull || s_current is not { } system || (uint)owner.Id >= (uint)system._states.Length) return fallback;
        ref var state = ref system._states[owner.Id];
        return state.Active ? state.Time : fallback;
    }

    // v4.2
    internal static bool IsVirtualOf(Entity owner)
    {
        if (owner.IsNull || s_current is not { } system || (uint)owner.Id >= (uint)system._states.Length) return false;
        ref var state = ref system._states[owner.Id];
        return state.Active && state.Playing && state.Virtual;
    }

    // v4.2 : 確認用 (C++ のボイスの今の出力)
    internal AudioVoiceDebug DebugVoice(Entity owner)
    {
        if (!_enabled || owner.IsNull || (uint)owner.Id >= (uint)_states.Length) return default;
        ref var state = ref _states[owner.Id];
        if (!state.Active || state.Voice == AudioNativeMethods.InvalidHandle) return default;
        AudioNativeMethods.Audio_GetVoiceDebug(state.Voice, out var native);
        return new AudioVoiceDebug(native, state.Virtual && state.Playing);
    }

    // v4.4 : Audio (静的) から
    internal static AudioSystem? Current => s_current;

    internal static AudioVoiceDebug DebugHandle(uint voice)
    {
        if (voice == AudioNativeMethods.InvalidHandle) return default;
        AudioNativeMethods.Audio_GetVoiceDebug(voice, out var native);
        return new AudioVoiceDebug(native, false);
    }

    // v4.2 : 距離の減衰 (C++ の曲線と同じ形。Inspector のグラフ / 仮想ボイスの判定)
    internal static float RolloffGain(AudioRolloff rolloff, float minDistance, float maxDistance, float distance)
    {
        var max = MathF.Max(maxDistance, 0.01f);
        var min = Math.Clamp(minDistance, 0.0f, max);
        if (distance <= min) return 1.0f;
        if (rolloff == AudioRolloff.Linear)
        {
            if (distance >= max) return 0.0f;
            var range = MathF.Max(max - min, 1e-3f);
            return Math.Clamp(1.0f - (distance - min) / range, 0.0f, 1.0f);
        }
        min = MathF.Max(min, max * 0.001f);
        if (distance <= min) return 1.0f;
        var gain = min / MathF.Min(distance, max);
        return rolloff == AudioRolloff.InverseSquare ? gain * gain : gain;
    }

    public AudioSystem(World world, bool enabled)
    {
        _enabled = enabled;
        if (enabled) _mixer = new AudioMixerRuntime(null);
        s_current = this;
        _compareRank = compareRank;
        // 付けた時に持ち主を書く (v1.6。Behaviour の Start で GetComponent したコピーにも入っているように)
        var sources = world.GetPool<AudioSource>();
        sources.Added += entity =>
        {
            sources.Get(entity.Id).Owner = entity;
            _dirty.Add(entity.Id);   // v4.2 : 次の更新で調べる (PlayOnStart)
        };
        sources.Replaced += entity => _dirty.Add(entity.Id);   // v4.2 : World.Set で丸ごと置き換えた (持ち主 / Clip / 頼みが変わる)
        // AudioSource が外れたら (エンティティの削除も含む)、C++ のボイスも消す (v4.1 : PlayOneShot の音も)
        sources.Removed += (entity, _) =>
        {
            for (int i = _oneShots.Count - 1; i >= 0; i--)
            {
                if (_oneShots[i].Owner != entity) continue;
                _pendingDestroy.Add(_oneShots[i].Voice);
                _oneShots.RemoveAt(i);
            }
            if ((uint)entity.Id >= (uint)_states.Length) return;
            setActive(entity.Id, false);
            ref var state = ref _states[entity.Id];
            if (state.Active && state.Voice != AudioNativeMethods.InvalidHandle) _pendingDestroy.Add(state.Voice);
            state = default;
        };
    }

    public void Update(World world) => Update(world, Vector3.Zero);
    public void Update(World world, Vector3 listenerFallback) => Update(world, listenerFallback, Vector3.UnitZ, Vector3.UnitY);

    // listenerFallback : AudioListener が無い時に聞く位置 (カメラの位置。ED6)。v4.2 : 向きもカメラ
    public void Update(World world, Vector3 listenerFallback, Vector3 fallbackForward, Vector3 fallbackUp)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try { update(world, listenerFallback, fallbackForward, fallbackUp); }
        finally { LastMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
    }

    private ref VoiceState stateOf(int id)
    {
        if (id >= _states.Length) Array.Resize(ref _states, Math.Max(id + 1, _states.Length * 2));
        return ref _states[id];
    }

    private void addWork(int id)
    {
        ref var state = ref stateOf(id);
        if (state.WorkStamp == _frame) return;
        state.WorkStamp = _frame;
        _work.Add(id);
    }

    private void setActive(int id, bool active)
    {
        ref var state = ref _states[id];
        if (active == (state.ActiveSlot != 0)) return;
        if (active)
        {
            _active.Add(id);
            state.ActiveSlot = _active.Count;
            return;
        }
        var slot = state.ActiveSlot - 1;
        var last = _active[^1];
        _active[slot] = last;
        _states[last].ActiveSlot = slot + 1;
        _active.RemoveAt(_active.Count - 1);
        state.ActiveSlot = 0;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]   // 最初から最適化 (エディターでは Tier0 のまま残りやすい)
    private void update(World world, Vector3 listenerFallback, Vector3 fallbackForward, Vector3 fallbackUp)
    {
        VoicesSent = 0;
        NativeCalls = 0;
        SourcesProcessed = 0;
        RouteCalls = 0;
        if (!_enabled) return;
        SetGamePaused(false);
        flushDestroy();
        _mixer?.Sync();   // v4.4 : バスを作る / アセットの変更を入れる (ボイスの出力先を決める前に)
        unchecked { _frame++; }
        if (_frame == 0) _frame = 1;   // WorkStamp の 0 は「入れていない」

        // 実際の時間 (仮想ボイスの位置 / 速さ)。一時停止 / 編集中の間は数えない (UpdateStopped で 0 に戻す)
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = _lastTimestamp != 0 ? (float)Math.Min(System.Diagnostics.Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalSeconds, 0.25) : 0.0f;
        _lastTimestamp = now;
        _clock += dt;   // v4.5 : Cooldown の時間

        var pool = world.GetPool<AudioSource>();
        _work.Clear();
        applyPosted(world, pool);
        // 持ち主の AudioSource が無くなった PlayOneShot の音は消す (下で番号を配る前に)
        if (_oneShots.Count > 0) removeOrphanOneShots(world, pool);

        // 聞く位置と全体の音量 (ED6) : 最初の有効な AudioListener。v4.2 : 向き / 速さ / ドップラーの強さ
        var listener = new ListenerParams { Position = listenerFallback, Front = fallbackForward, Top = fallbackUp, DopplerFactor = 1.0f };
        var listenerVolume = 1.0f;
        var listeners = world.GetPool<AudioListener>();
        var transforms = world.GetPool<Transform>();
        var activeListeners = 0;   // v4.6 : 有効な AudioListener の数 (警告 / プロファイラー)
        for (int i = 0; i < listeners.Count; i++) if (world.IsActive(listeners.Entities[i])) activeListeners++;
        ListenerCount = activeListeners;
        for (int i = 0; i < listeners.Count; i++)
        {
            var entity = listeners.Entities[i];
            if (!world.IsActive(entity)) continue;
            listenerVolume = listeners.Components[i].Volume;
            listener.DopplerFactor = MathF.Max(0.0f, listeners.Components[i].DopplerFactor);
            if (transforms.Has(entity.Id))
            {
                ref var t = ref transforms.Get(entity.Id);
                listener.Position = t.WorldPosition;
                listener.Front = t.Forward;
                listener.Top = t.Up;
            }
            break;
        }
        if (_hasLastListener && dt > 0.0f)
        {
            var v = (listener.Position - _lastListenerPosition) / dt;
            listener.Velocity = v.LengthSquared() < TeleportSpeed * TeleportSpeed ? v : Vector3.Zero;
        }
        _lastListenerPosition = listener.Position;
        _hasLastListener = true;
        ListenerPosition = listener.Position;
        if (!_listenerWarned && activeListeners != 1) warnListener(activeListeners);
        updateZones(world, transforms, listener.Position);

        var entities   = pool.Entities;
        var components = pool.Components;

        // 1. 処理する物 : 鳴っている物 / 頼みの来た物 (applyPosted) / 付けた・置き換えた物 / PlayOneShot の持ち主 / 一覧の一部
        foreach (var id in _active) addWork(id);
        (_dirty, _nextDirty) = (_nextDirty, _dirty);
        foreach (var id in _nextDirty) addWork(id);
        _nextDirty.Clear();
        foreach (var shot in _oneShots) if (!shot.Owner.IsNull) addWork(shot.Owner.Id);   // v4.5 : 持ち主の無い物は下で
        scan(entities, components);

        // 2. 変わった物と頼みを集める (まだ送らない)
        var count = 0;
        foreach (var id in _work)
        {
            if (!pool.Has(id)) continue;
            var i = pool.IndexOf(id);
            ref var source = ref components[i];
            var entity = entities[i];
            ref var state = ref _states[id];
            SourcesProcessed++;
            // World.Set などで丸ごと置き換えられた時は持ち主が消えているので書き直す (v1.6)
            if (source.Owner != entity) source.Owner = entity;

            // ボイスを作る (初めて見た / Clip が変わった)
            var clip = source.Clip.IsValid ? source.Clip.Handle : AudioNativeMethods.InvalidHandle;
            if (!state.Active || state.Clip != clip)
            {
                if (state.Active && state.Voice != AudioNativeMethods.InvalidHandle) AudioNativeMethods.Audio_DestroyVoice(state.Voice);
                var stamp = state.WorkStamp;
                setActive(id, false);
                state = new VoiceState
                {
                    Active = true,
                    Clip   = clip,
                    // 再生できない環境 (音の出る機器が無い) では InvalidHandle になり、以後は何もしない
                    Voice  = clip != AudioNativeMethods.InvalidHandle ? AudioNativeMethods.Audio_CreateVoice(clip) : AudioNativeMethods.InvalidHandle,
                    Volume = 1.0f,    // C++ のボイスの初期値と同じ (同じなら送らない)
                    Loop   = false,
                    Pitch  = 1.0f,
                    Length = source.Clip.IsValid ? source.Clip.Length : 0.0f,   // v4.3 : 読み直した Sound はその長さ
                    WorkStamp = stamp,
                    // v4.4 : C++ のボイスは作った時マスターへ出している
                    SentBus = AudioNativeMethods.InvalidHandle, SentReverbBus = AudioNativeMethods.InvalidHandle,
                    WantBus = AudioNativeMethods.InvalidHandle, WantReverbBus = AudioNativeMethods.InvalidHandle,
                };
                if (source.PlayOnStart && source.Request == AudioRequest.None) source.Request = AudioRequest.Play;
            }

            var flags = VoiceUpdateFlags.None;
            // v4.2 : 仮想ボイスの位置を進める (ループは戻る。ループしない音は最後で止める)
            if (state.Playing && state.Virtual && !state.Paused && dt > 0.0f && !(_mixer != null && _mixer.IsPaused && _mixer.IsPausedHandle(state.SentBus)))
            {
                state.Time += dt * Math.Clamp(state.Pitch, 0.001f, 4.0f);
                if (state.Length > 0.0f && state.Time >= state.Length)
                {
                    if (state.Loop) state.Time %= state.Length;
                    else
                    {
                        flags |= VoiceUpdateFlags.Stop;
                        state.Playing = false;
                        state.Paused  = false;
                        state.Time    = 0.0f;
                    }
                }
            }

            // v4.1 : 鳴らしていない・頼みも無い物は何もしない (数千の止まった AudioSource で時間を使わない。
            //        音量 / ピッチなどは鳴らす時に今の値と比べて送る)
            if (!state.Playing && flags == VoiceUpdateFlags.None && source.Request == AudioRequest.None && !source.SeekPending && _oneShots.Count == 0)
            {
                source.Playing = false;
                source.Paused  = false;
                setActive(id, false);
                continue;
            }

            // 音量 = Volume × 全体 (ED6)。v4.2 : 3D の音の距離の減衰は C++ (X3DAudio の曲線) が掛ける
            var volume = source.Mute ? 0.0f : source.Volume * listenerVolume;
            var is3D = source.Spatial && transforms.Has(id);
            var spatial = default(Voice3D);
            var audibility = volume;
            var forceVirtual = false;
            if (is3D)
            {
                ref var t = ref transforms.Get(id);
                var position = t.WorldPosition;
                var velocity = Vector3.Zero;
                if (state.HasLastPosition && dt > 0.0f)
                {
                    velocity = (position - state.LastPosition) / dt;
                    if (velocity.LengthSquared() >= TeleportSpeed * TeleportSpeed) velocity = Vector3.Zero;
                }
                state.LastPosition = position;
                state.HasLastPosition = true;
                var cone = source.ConeInnerAngle < 360.0f || source.ConeOuterAngle < 360.0f;
                spatial = new Voice3D
                {
                    Position = position, Velocity = velocity,
                    // 向きはコーンの時だけ使う (WorldRotation は行列を分けるので、要らない時は求めない)
                    Front = cone ? t.Forward : Vector3.UnitZ, Top = cone ? t.Up : Vector3.UnitY,
                    MinDistance = source.MinDistance, MaxDistance = source.MaxDistance,
                    SpatialBlend = Math.Clamp(source.SpatialBlend, 0.0f, 1.0f),
                    DopplerLevel = MathF.Max(0.0f, source.DopplerLevel),
                    ConeInnerAngle = source.ConeInnerAngle, ConeOuterAngle = source.ConeOuterAngle, ConeOuterVolume = source.ConeOuterVolume,
                    Rolloff = (uint)source.Rolloff,
                };
                var gain = RolloffGain(source.Rolloff, source.MinDistance, source.MaxDistance, Vector3.Distance(position, listener.Position));
                audibility = volume * (1.0f - spatial.SpatialBlend + spatial.SpatialBlend * gain);
                forceVirtual = spatial.SpatialBlend >= 0.999f && gain <= 0.0f;
            }
            else state.HasLastPosition = false;

            var active = world.IsActive(entity);
            // v4.4 : 出力先 (Output のバス / リバーブへの送り)。変わった時だけ C++ へ
            if (_mixer != null) route(ref state, source, is3D);
            // v4.5 : AudioSource.Event : Play は Event の音 (Clip の音は鳴らさない)。前の Play の音は FadeOut で止める
            if (source.Event != null && active && source.Request == AudioRequest.Play)
            {
                for (int k = 0; k < _oneShots.Count; k++)
                {
                    var old = _oneShots[k];
                    if (!old.Main || old.Owner != entity || old.Kill) continue;
                    beginStop(ref old, source.Event.FadeOut);
                    _oneShots[k] = old;
                }
                spawnEvent(entity, source.Event, 1.0f, main: true, music: false, null, -1.0f);
                source.Request = AudioRequest.None;
                source.SeekPending = false;
            }
            // PlayOneShot の音は持ち主の値に合わせる (持ち主が無効でも鳴り終わるまでは調べる)
            if (_oneShots.Count > 0) prepareOneShots(entity, volume, ref source, active, is3D, spatial, audibility, forceVirtual, dt, ref count, state.WantBus, state.WantReverbBus, state.WantReverbLevel);

            if (state.Voice == AudioNativeMethods.InvalidHandle)
            {
                source.Request = AudioRequest.None;
                source.Playing = false;
                source.Paused  = false;
                continue;
            }

            var playing = state.Playing;
            var paused  = state.Paused;
            var time = 0.0f;
            // 無効な物 (ED2) : 鳴っていれば止める。Play の頼みは有効になるまで残す (PlayOnStart は有効になった時に鳴る)
            if (!active)
            {
                if (state.Playing) { flags |= VoiceUpdateFlags.Stop; playing = false; paused = false; }
                if (source.Request is AudioRequest.Stop or AudioRequest.Pause or AudioRequest.UnPause) source.Request = AudioRequest.None;
                if (source.Request != AudioRequest.None) _dirty.Add(id);   // v4.2 : 有効になったら鳴らす (次のフレームも調べる)
            }
            else
            {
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
                switch (source.Request)
                {
                    case AudioRequest.Play:
                        flags |= VoiceUpdateFlags.Play;
                        flags &= ~VoiceUpdateFlags.Stop;   // 仮想ボイスが最後まで来たのと同じフレームの Play
                        time = source.SeekPending ? source.SeekTime : Math.Max(0.0f, source.StartTime);
                        source.SeekPending = false;
                        playing = true;
                        paused = false;
                        break;
                    case AudioRequest.Stop:
                        flags |= VoiceUpdateFlags.Stop;
                        playing = false;
                        paused = false;
                        break;
                    case AudioRequest.Pause:
                        flags |= VoiceUpdateFlags.Pause;
                        if (playing) paused = true;
                        break;
                    case AudioRequest.UnPause:
                        flags |= VoiceUpdateFlags.Resume;
                        paused = false;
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
            }

            ref var p = ref addPending(ref count);
            p = new Pending
            {
                Target = i, Id = id, Voice = state.Voice, Flags = flags,
                Volume = state.Volume, Pitch = state.Pitch, Pan = state.Pan, LowPass = state.LowPass, HighPass = state.HighPass,
                Time = time, CurrentTime = state.Time,
                Spatial = spatial, Is3D = is3D && active, Was3D = state.Spatial,
                Playing = playing, Candidate = playing && !paused, Virtual = state.Virtual && state.Playing,
                ForceVirtual = forceVirtual, Priority = Math.Clamp(source.Priority, 0, 256), Audibility = audibility,
            };
        }

        // v4.5 : 持ち主の無い音 (Audio.PlayOneShot / PlayMusic)
        if (_oneShots.Count > 0) prepareGlobalShots(listener, listenerVolume, dt, ref count);

        // 3. ボイスの管理 : 実ボイス / 仮想ボイスを決める
        decideVoices(count);

        // 4. 送る物を並べる (変わった物 / 頼み / 実ボイスで鳴っている物 (状態を受け取る))
        var sent = 0;
        for (int n = 0; n < count; n++)
        {
            ref var p = ref _pending[n];
            if (p.Flags == VoiceUpdateFlags.None && !(p.Candidate && !p.WantVirtual)) continue;
            ensureCapacity(sent + 1);
            _updates[sent] = new VoiceUpdate
            {
                Voice = p.Voice, Flags = p.Flags, Volume = p.Volume, Pitch = p.Pitch, Pan = p.Pan,
                LowPassHz = p.LowPass, HighPassHz = p.HighPass, Time = p.Time,
            };
            _spatial[sent] = p.Spatial;
            _targets[sent] = p.Target;
            _pendingOf[sent] = n;
            sent++;
        }
        foreach (var (voice, s) in _external)
        {
            ensureCapacity(sent + 1);
            _updates[sent] = new VoiceUpdate { Voice = voice, Flags = VoiceUpdateFlags.SetSpatial };
            _spatial[sent] = s;
            _targets[sent] = int.MinValue;
            _pendingOf[sent] = -1;
            sent++;
        }
        _external.Clear();

        if (sent > 0)
        {
            fixed (VoiceUpdate* updates = _updates)
            fixed (Voice3D* spatial = _spatial)
            fixed (VoiceStatus* results = _results)
            {
                AudioNativeMethods.Audio_UpdateEx(updates, spatial, (uint)sent, &listener, results);
            }
            NativeCalls = 1;
            VoicesSent = sent;
            for (int n = 0; n < sent; n++)
            {
                var target = _targets[n];
                if (target == int.MinValue) continue;
                ref var p = ref _pending[_pendingOf[n]];
                ref var result = ref _results[n];
                // 仮想ボイスの位置は C# が持つ (なった時は C++ の止めた位置、Play / Seek ならその位置から)
                float time;
                if (!p.WantVirtual) time = result.Time;
                else if ((p.Flags & (VoiceUpdateFlags.Play | VoiceUpdateFlags.Seek)) != 0) time = p.Time;
                else if ((p.Flags & VoiceUpdateFlags.Virtualize) != 0) time = result.Time;
                else time = p.CurrentTime;
                if (target >= 0)
                {
                    ref var state = ref _states[p.Id];
                    state.Playing = result.Playing != 0;
                    state.Paused  = result.Paused != 0;
                    state.Time    = time;
                }
                else
                {
                    var shot = _oneShots[~target];
                    shot.Started = result.Playing != 0;
                    shot.Paused  = result.Paused != 0;
                    shot.Time    = time;
                    _oneShots[~target] = shot;
                }
            }
        }

        // 5. AudioSource へ結果を書く / 鳴っている物の一覧 / 数
        var playingCount = 0;
        var real = 0;
        var virt = 0;
        for (int n = 0; n < count; n++)
        {
            ref var p = ref _pending[n];
            if (p.Target < 0) continue;
            ref var state = ref _states[p.Id];
            ref var source = ref components[p.Target];
            if (!state.Playing) state.Virtual = false;
            source.Playing  = state.Playing && !state.Paused;
            source.Paused   = state.Playing && state.Paused;
            source.PlayTime = state.Time;
            setActive(p.Id, state.Playing);
            if (source.Playing) playingCount++;
            if (state.Playing && state.Virtual) { if (!state.Paused) virt++; }
            else if (source.Playing) real++;
        }
        // 鳴り終わった PlayOneShot の音は消す
        for (int n = _oneShots.Count - 1; n >= 0; n--)
        {
            var shot = _oneShots[n];
            if (!shot.Started)
            {
                if (!shot.Kill && shot.Delay > 0.0f) continue;   // v4.5 : 鳴らし始めるのを待っている
                AudioNativeMethods.Audio_DestroyVoice(shot.Voice);
                _oneShots.RemoveAt(n);
                continue;
            }
            if (shot.Paused) continue;
            playingCount++;
            if (shot.Virtual) virt++;
            else real++;
        }
        PlayingCount = playingCount;
        RealVoices = real;
        VirtualVoices = virt;

        // v4.4 : ミキサー (スナップショット / ダッキング / 変わった音量とエフェクトを送る)
        updateMixer();
    }

    // v4.4 : ミキサーの時間は実際の時間 (エディターの一時停止の間も進む : 止めた画面でもミキサーの窓の値が効く)
    private void updateMixer()
    {
        if (_mixer == null) return;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var dt = _lastMixerTimestamp != 0 ? (float)Math.Min(System.Diagnostics.Stopwatch.GetElapsedTime(_lastMixerTimestamp, now).TotalSeconds, 0.25) : 0.0f;
        _lastMixerTimestamp = now;
        _mixer.Update(dt);
    }

    // v4.4 : 出力先を決めて、C++ に送った物と違えば送る
    private void route(ref VoiceState state, in AudioSource source, bool is3D)
    {
        var mixer = _mixer!;
        var wanted = is3D && _zonesPresent ? Math.Clamp(source.ReverbSend, 0.0f, 1.0f) : 0.0f;
        if (state.RouteVersion != mixer.RouteVersion || !ReferenceEquals(state.Output, source.Output) || state.ReverbWanted != wanted)
        {
            state.RouteVersion = mixer.RouteVersion;
            state.Output = source.Output;
            state.ReverbWanted = wanted;
            state.WantBus = mixer.Resolve(source.Output);
            state.WantReverbBus = wanted > 0.0f ? mixer.ReverbHandle : AudioNativeMethods.InvalidHandle;
            state.WantReverbLevel = state.WantReverbBus != AudioNativeMethods.InvalidHandle ? wanted : 0.0f;
        }
        if (state.Voice == AudioNativeMethods.InvalidHandle) return;
        if (state.SentBus == state.WantBus && state.SentReverbBus == state.WantReverbBus && state.SentReverbLevel == state.WantReverbLevel) return;
        AudioNativeMethods.Audio_SetVoiceOutput(state.Voice, state.WantBus, state.WantReverbBus, state.WantReverbLevel);
        state.SentBus = state.WantBus;
        state.SentReverbBus = state.WantReverbBus;
        state.SentReverbLevel = state.WantReverbLevel;
        RouteCalls++;
    }

    // v4.4 : リバーブのゾーン (聞く位置で一番強い物)。ゾーンが無いシーンは何もしない
    private void updateZones(World world, ComponentPool<Transform> transforms, Vector3 listener)
    {
        if (_mixer == null) return;
        var zones = world.GetPool<AudioReverbZone>();
        if (zones.Count == 0 && !_zonesPresent) return;
        var present = false;
        var best = 0.0f;
        var preset = ReverbPreset.Generic;
        for (int i = 0; i < zones.Count; i++)
        {
            var entity = zones.Entities[i];
            if (!world.IsActive(entity) || !transforms.Has(entity.Id)) continue;
            present = true;
            ref var zone = ref zones.Components[i];
            ref var t = ref transforms.Get(entity.Id);
            var weight = zone.WeightAt(listener, t.WorldPosition, zone.Shape == ReverbZoneShape.Box ? t.WorldRotation : Quaternion.Identity) * Math.Clamp(zone.Strength, 0.0f, 1.0f);
            if (weight > best) { best = weight; preset = zone.Preset; }
        }
        _zonesPresent = present && _mixer.HasZoneBus;
        _mixer.SetZone(present, preset, best);
        Zone = (present, preset, best);
    }

    // 鳴っていない物から、ボイスを作る / Clip を差し替えた / 頼みが入った / 持ち主が違う物を探す (1 フレームに ScanPerFrame 個まで)
    private void scan(ReadOnlySpan<Entity> entities, Span<AudioSource> components)
    {
        var total = components.Length;
        if (total == 0) return;
        var n = Math.Min(total, ScanPerFrame);
        if (_scanCursor >= total) _scanCursor = 0;
        for (int k = 0; k < n; k++)
        {
            var i = _scanCursor++;
            if (_scanCursor >= total) _scanCursor = 0;
            ref var source = ref components[i];
            var id = entities[i].Id;
            if (id >= _states.Length) { addWork(id); continue; }
            ref var state = ref _states[id];
            if (state.WorkStamp == _frame) continue;
            var clip = source.Clip.IsValid ? source.Clip.Handle : AudioNativeMethods.InvalidHandle;
            if (!state.Active || state.Clip != clip || source.Request != AudioRequest.None || source.Owner != entities[i]) addWork(id);
        }
    }

    private ref Pending addPending(ref int count)
    {
        if (count >= _pending.Length) Array.Resize(ref _pending, _pending.Length * 2);
        return ref _pending[count++];
    }

    // 実ボイスにする物 : 鳴っている物 (一時停止でない) を Priority (小さいほど先) → 聞こえる大きさ (大きいほど先。今実ボイスの物を少し優先して
    // 行ったり来たりしないように) の順に MaxRealVoices 個。距離の減衰が 0 の 3D の音はいつも仮想
    private void decideVoices(int count)
    {
        _rank.Clear();
        for (int n = 0; n < count; n++)
        {
            ref var p = ref _pending[n];
            p.WantVirtual = false;
            if (p.Candidate && !p.ForceVirtual) _rank.Add(n);
        }
        var max = Math.Max(1, MaxRealVoices);
        if (_rank.Count > max)
        {
            _rank.Sort(_compareRank);
            for (int k = max; k < _rank.Count; k++) _pending[_rank[k]].WantVirtual = true;
        }

        for (int n = 0; n < count; n++)
        {
            ref var p = ref _pending[n];
            bool want;
            if (p.Candidate) want = p.ForceVirtual || p.WantVirtual;
            else want = p.Playing && p.Virtual;   // 一時停止中はそのまま。止める物は戻す (C++ の印を消す)
            p.WantVirtual = want;
            if (want && !p.Virtual) p.Flags |= VoiceUpdateFlags.Virtualize;
            else if (!want && p.Virtual)
            {
                p.Flags |= VoiceUpdateFlags.Realize;
                // 実ボイスに戻る : C# の位置から続ける (Play / Stop / Seek の頼みがあればそちら)
                if ((p.Flags & (VoiceUpdateFlags.Play | VoiceUpdateFlags.Stop | VoiceUpdateFlags.Seek)) == 0 && p.Playing)
                {
                    p.Flags |= VoiceUpdateFlags.Seek;
                    p.Time = p.CurrentTime;
                }
            }
            // 3D : 実ボイスで鳴っている物は毎フレーム (聞く人も動くので)。仮想ボイスは計算しない (戻った時に送る)
            if (p.Is3D)
            {
                if (!want && p.Playing) p.Flags |= VoiceUpdateFlags.SetSpatial;
            }
            else if (p.Was3D) p.Flags |= VoiceUpdateFlags.Set2D;

            // 状態を覚える
            if (p.Target >= 0)
            {
                ref var state = ref _states[p.Id];
                state.Virtual = want;
                if ((p.Flags & VoiceUpdateFlags.SetSpatial) != 0) state.Spatial = true;
                else if ((p.Flags & VoiceUpdateFlags.Set2D) != 0) state.Spatial = false;
            }
            else
            {
                var shot = _oneShots[~p.Target];
                shot.Virtual = want;
                if ((p.Flags & VoiceUpdateFlags.SetSpatial) != 0) shot.Spatial = true;
                else if ((p.Flags & VoiceUpdateFlags.Set2D) != 0) shot.Spatial = false;
                _oneShots[~p.Target] = shot;
            }
        }
    }

    private int compareRank(int a, int b)
    {
        ref var x = ref _pending[a];
        ref var y = ref _pending[b];
        if (x.Priority != y.Priority) return x.Priority.CompareTo(y.Priority);
        var ax = x.Audibility * (x.Virtual ? 1.0f : 1.1f);
        var ay = y.Audibility * (y.Virtual ? 1.0f : 1.1f);
        if (ax != ay) return ay.CompareTo(ax);
        return a.CompareTo(b);
    }

    private void ensureCapacity(int size)
    {
        if (size <= _updates.Length) return;
        var newSize = Math.Max(size, _updates.Length * 2);
        Array.Resize(ref _updates, newSize);
        Array.Resize(ref _spatial, newSize);
        Array.Resize(ref _results, newSize);
        Array.Resize(ref _targets, newSize);
        Array.Resize(ref _pendingOf, newSize);
    }

    // PlayOneShot : 持ち主の今の値 (音量 / ピッチ / パン / フィルター / 3D) を、変わった時だけ送る。鳴っている物は鳴り終わりを調べる
    //   持ち主が無効になったら止める (AudioSource の音と同じ)。結果で Started が false (鳴り終わった / 鳴らせなかった) になった物は消す
    //   v4.2 : 持ち主の Priority / 聞こえる大きさで、AudioSource と一緒に実 / 仮想を決める
    //   v4.5 : イベントの音 (揺らぎ / 遅らせる / フェード / ループ / 自分のバス)。持ち主への Stop はイベントの FadeOut で小さくしてから止める
    private void prepareOneShots(Entity owner, float volume, ref AudioSource source, bool active, bool is3D, in Voice3D spatial,
        float audibility, bool forceVirtual, float dt, ref int count, uint bus, uint reverbBus, float reverbLevel)
    {
        for (int n = 0; n < _oneShots.Count; n++)
        {
            var shot = _oneShots[n];
            if (shot.Owner != owner) continue;
            prepareShot(ref shot, n, volume, source.Pitch, source.StereoPan, source.LowPass, source.HighPass, active, active ? source.Request : AudioRequest.None,
                        is3D, spatial, audibility, forceVirtual, dt, ref count, bus, reverbBus, reverbLevel, source.Priority);
            _oneShots[n] = shot;
        }
    }

    // v4.5 : 持ち主の無い音 (Audio.PlayOneShot / PlayMusic)。位置があれば 3D (イベントの MinDistance / MaxDistance / Rolloff)
    private void prepareGlobalShots(in ListenerParams listener, float listenerVolume, float dt, ref int count)
    {
        for (int n = 0; n < _oneShots.Count; n++)
        {
            var shot = _oneShots[n];
            if (!shot.Owner.IsNull) continue;
            var spatial = default(Voice3D);
            var audibility = listenerVolume;
            var forceVirtual = false;
            if (shot.HasPosition)
            {
                var ev = shot.Event;
                var min = ev?.MinDistance ?? 1.0f;
                var max = ev?.MaxDistance ?? 50.0f;
                var rolloff = ev?.Rolloff ?? AudioRolloff.Inverse;
                spatial = new Voice3D
                {
                    Position = shot.Position, Front = Vector3.UnitZ, Top = Vector3.UnitY,
                    MinDistance = min, MaxDistance = max, SpatialBlend = 1.0f, DopplerLevel = 1.0f,
                    ConeInnerAngle = 360.0f, ConeOuterAngle = 360.0f, ConeOuterVolume = 0.0f, Rolloff = (uint)rolloff,
                };
                var gain = RolloffGain(rolloff, min, max, Vector3.Distance(shot.Position, listener.Position));
                audibility *= gain;
                forceVirtual = gain <= 0.0f;
            }
            uint bus = AudioNativeMethods.InvalidHandle, reverbBus = AudioNativeMethods.InvalidHandle;
            var reverbLevel = 0.0f;
            if (_mixer != null)
            {
                bus = _mixer.Resolve(shot.Output);
                if (shot.HasPosition && _zonesPresent && _mixer.ReverbHandle != AudioNativeMethods.InvalidHandle) { reverbBus = _mixer.ReverbHandle; reverbLevel = 1.0f; }
            }
            prepareShot(ref shot, n, listenerVolume, 1.0f, 0.0f, 0.0f, 0.0f, true, AudioRequest.None, shot.HasPosition, spatial, audibility, forceVirtual,
                        dt, ref count, bus, reverbBus, reverbLevel, 128);
            _oneShots[n] = shot;
        }
    }

    private void prepareShot(ref OneShot shot, int n, float volume, float pitch, float pan, float lowPass, float highPass, bool active, AudioRequest request,
        bool is3D, in Voice3D spatial, float audibility, bool forceVirtual, float dt, ref int count, uint bus, uint reverbBus, float reverbLevel, int priority)
    {
        // 持ち主への Stop : イベントの音は FadeOut で小さくしてから止める (それ以外はすぐ)
        if (request == AudioRequest.Stop && !shot.Kill) beginStop(ref shot, shot.Event?.FadeOut ?? 0.0f);
        // 待っている (Delay) : 秒を減らすだけ (ボイスは鳴らさない)
        if (!shot.Started && !shot.Kill && shot.Delay > 0.0f)
        {
            if (active && dt > 0.0f && request != AudioRequest.Pause) shot.Delay -= dt;
            if (shot.Delay > 0.0f) return;
        }
        var flags = VoiceUpdateFlags.None;
        var playing = shot.Started;
        var paused = shot.Paused;
        // v4.4 : 持ち主と同じバスへ (v4.5 : 自分のバスがあればそこへ)
        if (shot.Output != null && _mixer != null && !shot.Owner.IsNull) bus = _mixer.Resolve(shot.Output);
        if (_mixer != null && (shot.SentBus != bus || shot.SentReverbBus != reverbBus || shot.SentReverbLevel != reverbLevel))
        {
            AudioNativeMethods.Audio_SetVoiceOutput(shot.Voice, bus, reverbBus, reverbLevel);
            shot.SentBus = bus;
            shot.SentReverbBus = reverbBus;
            shot.SentReverbLevel = reverbLevel;
            RouteCalls++;
        }
        // 仮想ボイスの位置を進める (最後まで来たら止める。ループは戻る)
        if (shot.Started && shot.Virtual && !shot.Paused && dt > 0.0f)
        {
            shot.Time += dt * Math.Clamp(shot.Pitch, 0.001f, 4.0f);
            if (shot.Length > 0.0f && shot.Time >= shot.Length)
            {
                if (shot.Loop) shot.Time %= shot.Length;
                else { flags |= VoiceUpdateFlags.Stop; playing = false; }
            }
        }
        // v4.5 : フェード
        if (shot.Fade != shot.FadeTarget && !shot.Paused && dt > 0.0f && (shot.Started || shot.FadeTarget < shot.Fade))
        {
            var step = shot.FadeSpeed > 0.0f ? shot.FadeSpeed * dt : 1.0f;
            shot.Fade = shot.FadeTarget > shot.Fade ? MathF.Min(shot.FadeTarget, shot.Fade + step) : MathF.Max(shot.FadeTarget, shot.Fade - step);
        }
        if (shot.StopWhenFaded && shot.Fade <= 0.0f) shot.Kill = true;
        if (shot.Kill || !active)
        {
            flags |= VoiceUpdateFlags.Stop;
            playing = false;
        }
        else
        {
            var v = volume * shot.Scale * shot.Gain * shot.Fade;
            if (v != shot.Volume) { flags |= VoiceUpdateFlags.SetVolume; shot.Volume = v; }
            var pt = pitch * shot.PitchScale;
            if (pt != shot.Pitch) { flags |= VoiceUpdateFlags.SetPitch; shot.Pitch = pt; }
            if (pan != shot.Pan) { flags |= VoiceUpdateFlags.SetPan; shot.Pan = pan; }
            if (lowPass != shot.LowPass || highPass != shot.HighPass)
            {
                flags |= VoiceUpdateFlags.SetFilter;
                shot.LowPass = lowPass;
                shot.HighPass = highPass;
            }
            // 持ち主への Pause / UnPause は PlayOneShot の音にも (Play は掛けない : Unity と同じ)
            if (request == AudioRequest.Pause) { flags |= VoiceUpdateFlags.Pause; paused = playing; }
            else if (request == AudioRequest.UnPause) { flags |= VoiceUpdateFlags.Resume; paused = false; }
            if (!shot.Started)
            {
                flags |= VoiceUpdateFlags.Play;   // 頼まれたばかり (次の更新で鳴らす)
                if (shot.Loop) flags |= VoiceUpdateFlags.LoopOn;
                playing = true;
                paused = false;
            }
        }
        if (!playing) paused = false;
        shot.Audibility = audibility * shot.Scale * shot.Gain * shot.Fade;
        ref var p = ref addPending(ref count);
        p = new Pending
        {
            Target = ~n, Id = shot.Owner.IsNull ? 0 : shot.Owner.Id, Voice = shot.Voice, Flags = flags,
            Volume = shot.Volume, Pitch = shot.Pitch, Pan = shot.Pan, LowPass = shot.LowPass, HighPass = shot.HighPass,
            Time = 0.0f, CurrentTime = shot.Time,
            Spatial = spatial, Is3D = is3D && active, Was3D = shot.Spatial,
            Playing = playing, Candidate = playing && !paused, Virtual = shot.Virtual && shot.Started,
            ForceVirtual = forceVirtual, Priority = Math.Clamp(shot.PriorityOverride >= 0 ? shot.PriorityOverride : priority, 0, 256), Audibility = shot.Audibility,
        };
    }

    // 持ち主の AudioSource が無い (Removed より前に作った頼みなど) PlayOneShot の音 : 止めて消す
    private void removeOrphanOneShots(World world, ComponentPool<AudioSource> pool)
    {
        for (int n = _oneShots.Count - 1; n >= 0; n--)
        {
            var owner = _oneShots[n].Owner;
            if (owner.IsNull || (world.IsAlive(owner) && pool.Has(owner.Id))) continue;   // v4.5 : 持ち主の無い音は残す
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
        // v4.3 : ストリームのスレッドの働いた時間 (QueryPerformanceCounter の刻み = Stopwatch の刻み) ÷ 前に読んでからの時間
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var elapsed = _lastStatsTimestamp != 0 ? now - _lastStatsTimestamp : 0;
        _lastStatsTimestamp = now;
        var streamUsage = elapsed > 0 ? (double)native.StreamBusyTicks / elapsed : 0.0;
        return new AudioStats(native, PlayingCount, _oneShots.Count, VoicesSent, NativeCalls, LastMilliseconds, RealVoices, VirtualVoices, SourcesProcessed, streamUsage,
                              MixerNativeCalls, RouteCalls);
    }
    private long _lastStatsTimestamp;

    // 再生していない間 (エディターの編集中 / 一時停止) に毎フレーム呼ぶ (v1.6)
    //   外された AudioSource のボイスの削除だけ行う。以前は Update が再生中しか呼ばれず、Stop でシーンを消しても
    //   削除の予約が残ったままで、音が鳴り続けた。編集中に届いた Play() は捨てる (編集中は鳴らさない)
    //   v4.1 : 一時停止中は鳴っている音を止める (以前は Pause しても鳴り続けた)。続きは再生に戻った時の Update で
    //   v4.2 : 止めている間は仮想ボイスの位置も進めない / ドップラーの速さを測り直す
    public void UpdateStopped()
    {
        if (!_enabled) return;
        SetGamePaused(true);
        flushDestroy();
        // v4.4 : 編集中もミキサーの窓の値 / メーターを動かす (何も変わっていなければ C++ は呼ばない)
        _mixer?.Sync();
        updateMixer();
        _posted.Clear();
        _external.Clear();
        _lastTimestamp = 0;
        _hasLastListener = false;
    }

    // 全部の音を止めて、ボイスを削除する (v1.6。Engine.EndPlay : エディターの Stop)
    //   AudioSource は次に再生した時に、ボイスを作り直す (PlayOnStart ならその時に鳴る)
    public void StopAll()
    {
        if (!_enabled) return;
        flushDestroy();
        _posted.Clear();
        _external.Clear();
        for (int i = 0; i < _states.Length; i++)
        {
            ref var state = ref _states[i];
            if (state.Active && state.Voice != AudioNativeMethods.InvalidHandle) AudioNativeMethods.Audio_DestroyVoice(state.Voice);
            state = default;
        }
        _active.Clear();
        _dirty.Clear();
        _nextDirty.Clear();
        foreach (var shot in _oneShots) AudioNativeMethods.Audio_DestroyVoice(shot.Voice);
        _oneShots.Clear();
        // v4.5 : BGM / Cooldown / パラメーターも最初から
        _music = 0;
        _musicAsset = null;
        _lastPlayed.Clear();
        _parameters.Clear();
        _clock = 0.0;
        _listenerWarned = false;   // v4.6 : 次の再生でもう一度見る
        if (_mixerOverridden) UseMixer(null);   // v5.0 : Audio.UseMixer はこの再生の間だけ
        PlayingCount = 0;
        RealVoices = 0;
        VirtualVoices = 0;
        _lastTimestamp = 0;
        _hasLastListener = false;
    }

    // コピーから届いた頼みを本物の AudioSource へ (届いた順。同じ物へ何度も来たら最後の物)
    //   v4.1 : PlayOneShot はここでボイスを作る (鳴らすのはこのフレームの Audio_Update)
    //   v4.2 : 頼みの来た物はこのフレームに調べる
    private void applyPosted(World world, ComponentPool<AudioSource> pool)
    {
        if (_posted.Count == 0) return;
        foreach (var (entity, request, time, clip, scale, ev) in _posted)
        {
            if (!world.IsAlive(entity) || !pool.Has(entity.Id)) continue;   // もう無い物 (削除された) は捨てる
            ref var source = ref pool.Get(entity.Id);
            addWork(entity.Id);
            if (ev != null)
            {
                // v4.5 : AudioSource.PlayOneShot(SoundEvent)
                if (world.IsActive(entity)) spawnEvent(entity, ev, scale, main: false, music: false, null, -1.0f);
                continue;
            }
            if (clip.IsValid)
            {
                if (!world.IsActive(entity)) continue;   // 無効な物では鳴らさない
                var voice = AudioNativeMethods.Audio_CreateVoice(clip.Handle);
                if (voice == AudioNativeMethods.InvalidHandle) continue;
                if (_oneShots.Count >= MaxOneShots)
                {
                    // 一番古い物を止める (v4.5 : BGM は止めない。ここは update の始めなので一覧から消してよい)
                    var oldest = _oneShots.FindIndex(s => !s.Music);
                    if (oldest >= 0)
                    {
                        AudioNativeMethods.Audio_DestroyVoice(_oneShots[oldest].Voice);
                        _oneShots.RemoveAt(oldest);
                    }
                }
                _oneShots.Add(new OneShot { Owner = entity, Voice = voice, Scale = Math.Max(0.0f, scale), Volume = 1.0f, Pitch = 1.0f, Length = clip.Length,
                                            SentBus = AudioNativeMethods.InvalidHandle, SentReverbBus = AudioNativeMethods.InvalidHandle,
                                            Instance = nextInstance(), Gain = 1.0f, PitchScale = 1.0f, Fade = 1.0f, FadeTarget = 1.0f, PriorityOverride = -1, SoundPath = clip.Path });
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
    internal AudioStats(in NativeAudioStats n, int playing, int oneShots, int voicesSent, int nativeCalls, double milliseconds,
        int realVoices, int virtualVoices, int sourcesProcessed, double streamThreadUsage = 0.0, int mixerCalls = 0, int routeCalls = 0)
    {
        Buses = (int)n.Buses;
        BusEffects = (int)n.BusEffects;
        MixerCallsLastFrame = mixerCalls;
        RouteCallsLastFrame = routeCalls;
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
        RealVoices = realVoices;
        VirtualVoices = virtualVoices;
        SourcesProcessedLastFrame = sourcesProcessed;
        Streams = (int)n.Streams;
        StreamStarves = (int)n.StreamStarves;
        StreamMemoryBytes = (long)n.StreamMemoryBytes;
        StreamThreadUsage = streamThreadUsage;
    }

    /// <summary>読み込んだサウンドの数 / メモリ (バイト)</summary>
    public int Sounds { get; }
    public long SoundBytes { get; }
    /// <summary>作ったボイス / C++ で鳴らしているボイス (一時停止中 / 仮想ボイスを含む) / XAudio2 が処理しているボイス</summary>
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
    /// <summary>鳴っている AudioSource + PlayOneShot の数 (仮想ボイスを含む) / そのうち PlayOneShot</summary>
    public int SourcesPlaying { get; }
    public int OneShots { get; }
    /// <summary>最後の更新で C++ に送ったボイスの数 / 呼んだ回数 (0 か 1)</summary>
    public int VoicesSentLastFrame { get; }
    public int NativeCallsLastFrame { get; }
    /// <summary>最後の AudioSystem の更新 (C#) にかかった時間 (ms。C++ の呼び出しを含む)</summary>
    public double UpdateMilliseconds { get; }
    /// <summary>v4.2 : 最後の更新で音を出している (実) / 位置だけ進めている (仮想) ボイスの数 (一時停止中は数えない)</summary>
    public int RealVoices { get; }
    public int VirtualVoices { get; }
    /// <summary>v4.2 : 最後の更新で調べた AudioSource の数 (鳴っている物 / 頼みの来た物 / 一覧の一部)</summary>
    public int SourcesProcessedLastFrame { get; }
    /// <summary>v4.3 : 鳴らしているストリーム / バッファが間に合わなかった回数 (起動してから) / ストリームのバッファと解凍の作業領域 (バイト)</summary>
    public int Streams { get; }
    public int StreamStarves { get; }
    public long StreamMemoryBytes { get; }
    /// <summary>v4.3 : ストリームのスレッドの使用率 (1 コアに対する割合。前に Stats を読んでからの平均)</summary>
    public double StreamThreadUsage { get; }

    /// <summary>v4.4 : C++ のバス / バスのエフェクトの数</summary>
    public int Buses { get; }
    public int BusEffects { get; }
    /// <summary>v4.4 : 最後の更新でミキサーが C++ を呼んだ回数 (音量 / エフェクト / メーター) と、ボイスの出力先を変えた回数</summary>
    public int MixerCallsLastFrame { get; }
    public int RouteCallsLastFrame { get; }
}

/// <summary>
/// v4.2 : 1 つの AudioSource の C++ のボイスの今の様子 (確認 / テスト用。engine.Audio.DebugVoice)
/// </summary>
public readonly struct AudioVoiceDebug
{
    internal AudioVoiceDebug(in NativeVoiceDebug n, bool isVirtual)
    {
        Valid = n.Valid != 0;
        Left = n.Left;
        Right = n.Right;
        Total = n.Total;
        FrequencyRatio = n.FrequencyRatio;
        Volume = n.Volume;
        Running = n.Running != 0;
        Virtual = isVirtual || n.Virtualized != 0;
        Spatial = n.Spatial != 0;
    }

    public bool  Valid { get; }
    /// <summary>前の左 / 右のスピーカーへの大きさ / 全部のスピーカーの和 (出力の行列の和。音量 (Volume) は掛けない。3D なら距離の減衰とコーンを含む)</summary>
    public float Left { get; }
    public float Right { get; }
    public float Total { get; }
    /// <summary>今の周波数の比 (Pitch × ドップラー)</summary>
    public float FrequencyRatio { get; }
    public float Volume { get; }
    /// <summary>XAudio2 のボイスが鳴っている (一時停止 / 仮想ボイスでない)</summary>
    public bool  Running { get; }
    public bool  Virtual { get; }
    /// <summary>3D (X3DAudio) で計算している</summary>
    public bool  Spatial { get; }
}

/// <summary>v4.6 : 音のプロファイラーの 1 行の種類</summary>
public enum AudioVoiceKind : byte { Source, OneShot, Event, Music }

/// <summary>v4.6 : 鳴っている音 1 つ (音のプロファイラー。engine.Audio.GetVoices)</summary>
public struct AudioVoiceInfo
{
    public Entity Owner;          // 持ち主 (Audio.PlayOneShot / PlayMusic は Entity.Null)
    public AudioVoiceKind Kind;
    public int Instance;          // 1 回鳴らした物の番号 (AudioSource の Clip の音は 0)
    public string Sound;          // 音のパス
    public string? Event;         // 音のイベントのパス
    public float Volume, Pitch;   // 音量の倍率 (揺らぎ / フェード込み。距離は入らない) / 周波数の比
    public float Time, Length;    // 位置 / 長さ (秒)
    public bool Virtual, Paused, Spatial, Waiting, Fading;
    public string Bus;            // 出力のバス
}
