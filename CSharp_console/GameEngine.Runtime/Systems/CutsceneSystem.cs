using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using GameEngine.Native;

namespace GameEngine;

internal enum CutsceneRequest : byte { None, Play, Stop, Pause, Resume, Seek, Skip }

// 再生の様子 (CutscenePlayer が持つ。class なので、コンポーネントのコピーも同じ物を見る)
internal sealed class CutscenePlayback
{
    public Cutscene? Cutscene;
    public bool Playing, Paused, Started;
    public bool Fresh;          // 始めた / 飛んだばかり (このフレームは時間を進めない)
    public bool Jumped;         // v6.5 BP3 : 時間が飛んだ (Seek / Skip / 確認のスクラブ)。アニメーションの役の揺れもの (BonePhysics) を Reset する
    public bool SkipRequested;
    public float Time;
    public float Frame;
    public float PrevFrame = -1;   // 前に評価したフレーム (-1 = 最初から。イベント / 音はこの次から)
    // 結んだ物
    public Cutscene? BoundCutscene;
    public int BoundVersion = -1, BoundShape, BoundBindVersion = -1;
    public Entity[] BindingEntities = Array.Empty<Entity>();
    public CutsceneTrackRuntime[] Tracks = Array.Empty<CutsceneTrackRuntime>();
    public List<CutsceneRestore> Restores = new();   // v3.4 : ショット (SubCutscene) は親と同じ物を使う
    public Entity Camera = Entity.Null;
    // v3.4 : Spawn の役で出した物 (役の名前 → 根。ショットも親と同じ物) / 出せなかった役 (毎フレーム試さない)
    public Dictionary<string, Entity> Spawned = new();
    public HashSet<string>? SpawnFailed;
    public int Depth;          // ショットの深さ (0 = CutscenePlayer の物)
    public Vector4 Fade;       // v3.4 : このフレームの画面のフェード (A = 0 で無し)
    public string? Subtitle;   // v3.4 : このフレームの字幕
    public float AudioRate = 1;   // v4.1 : 音の速さ (= CutscenePlayer.Speed × ショットの Speed。0 = 一時停止 / 止まっている)

    public Entity BoundEntity(string name)
    {
        if (BoundCutscene == null) return Entity.Null;
        for (int i = 0; i < BoundCutscene.Bindings.Count && i < BindingEntities.Length; i++)
            if (BoundCutscene.Bindings[i].Name == name) return BindingEntities[i];
        return Entity.Null;
    }
}

// 曲線ごとの「前に使ったキーの番号」(トラックの中に直接持つ。以前は int[] で、読むたびに別の物を辿っていた)
[System.Runtime.CompilerServices.InlineArray(9)]
internal struct CutsceneCursors { private int _first; }

// トラック 1 本の再生の様子 (結んだ時に作る)
internal sealed class CutsceneTrackRuntime
{
    public CutsceneTrack Track = null!;
    public int Binding = -1;          // -1 = 全体のトラック
    public Entity Target = Entity.Null;
    public CutsceneCursors Cursors;
    public Vector3 LastEuler = new(float.NaN);   // 回転 : 前のオイラー角 (同じなら三角関数を省く)
    public Quaternion LastRotation;
    // Transform / Property / 有効 / Animator : 最初に書く時に元の値を覚える
    public bool Snapshotted;
    public Vector3 BasePosition, BaseEuler, BaseScale;
    public Quaternion BaseRotation;
    // Property
    public IComponentPool? Pool;
    public FieldInfo? Field;
    public bool Unresolved;           // 型 / フィールドが無い (警告は 1 回)
    public Vector4 BaseValue;
    public Vector4 LastValue;
    public bool HasLast;
    // Activation
    public int LastActive = -1;       // -1 = まだ / 0 / 1
    // Animation
    public Dictionary<string, AnimationClip?>? Clips;
    // Audio : 区間ごとのボイス (InvalidHandle = 鳴らしていない)
    public uint[] Voices = Array.Empty<uint>();
    // v4.1 : 区間ごとの今の音の速さ (C++ に送った物。0 = 一時停止している)
    public float[] VoiceRates = Array.Empty<float>();
    // v4.6 : 区間ごとの鳴らしている音の様子 (送った音量 / イベントの揺らぎ / 長さ)。ずれを見る数え
    public CutsceneVoiceInfo[] AudioInfo = Array.Empty<CutsceneVoiceInfo>();
    public int DriftCounter;
    // v3.4 : SubCutscene : 区間ごとのショットの再生の様子 / 今の区間 / 読んだカットシーン
    public CutscenePlayback?[] Subs = Array.Empty<CutscenePlayback?>();
    public int ActiveSub = -1;
    public Dictionary<string, Cutscene?>? SubAssets;
    // v3.4 : SpriteAnimation
    public Dictionary<string, SpriteAnimation?>? Sprites;
    // v5.7 VX7 : Vfx : 今の区間 (-1 = 外) / 前に書いたエフェクトの時間
    public int VfxSection = -1;
    public float VfxTime;
}

// v4.6 : 鳴らしている区間の音
internal struct CutsceneVoiceInfo
{
    public float SentGain;    // C++ に送った音量
    public float EventGain;   // イベントで選んだ音の音量 × 揺らぎ (イベントでなければ 1)
    public float Pitch;       // イベントのピッチ × 揺らぎ (イベントでなければ 1)
    public float Length;      // 音の長さ (秒)
    public string Sound;      // 鳴らしている音のパス
}

/// <summary>v4.6 : 編集中の確認で音を鳴らすか (Cutscene Editor)</summary>
public struct CutscenePreviewAudio
{
    /// <summary>音を鳴らす (false なら鳴らさない。v4.5 までと同じ)</summary>
    public bool Enabled;
    /// <summary>確認再生中 (Speed の速さで鳴らす)。false の時はスクラブ (時間を動かした時だけ少し鳴らす)</summary>
    public bool Playing;
    public float Speed;
    /// <summary>スクラブの音 : 時間を動かした時に鳴らす長さ (秒。0 なら鳴らさない)</summary>
    public float ScrubSeconds;
}

internal enum CutsceneRestoreKind : byte { Transform, Property, Active, Animator, SpriteAnimator, Vfx }   // v3.4 : SpriteAnimator / v5.7 : Vfx

// 元に戻す値 (RestoreOnStop)
internal struct CutsceneRestore
{
    public CutsceneRestoreKind Kind;
    public Entity Entity;
    public Vector3 Position, Scale;
    public Quaternion Rotation;
    public IComponentPool? Pool;
    public FieldInfo? Field;
    public object? Value;
    public bool Active;
    public AnimationClip? Clip;
    public float AnimationTime;
    public bool AnimationPlaying;
    public SpriteAnimation? Sprite;   // v3.4
}

// ==========================================================================
// カットシーンの System (v3.1 CS1。エンジン組み込み。ゲームの Update / スプライトの後、AnimationSystem / TransformSystem の前)
//   1. 頼み (Play / Stop / Seek ...) を本物のコンポーネントに書く。PlayOnStart
//   2. 結ぶ : 役 → 物 (CutscenePlayer.Bindings の差し替え → Scene は Id → 名前)。カットシーンの中身 / 差し替え / 物が消えた時に結び直す
//   3. 時間を進め (Speed 倍。Loop は戻る / Once は最後で終わる)、全部のトラックを評価して書く (変わった値だけ)
//   4. イベント : 前のフレームより後 〜 今のフレームのキーを集め、Dispatch で Behaviour<T> へ (OnCutsceneEvent / OnCutsceneFinished)
//   5. カメラ : CameraCut の区間のカメラを ActiveCamera に (Engine が CameraSystem に渡す。エディターのカメラの方が強い)
//   編集中 (ゲームを再生していない) は何もしない (CS3 のエディターの確認再生は別の道で作る)
//   トラックの曲線はキーの番号を覚えておく (普通に進む時は探さない)。物ごとに覚える値は CutsceneTrackRuntime (結んだ時に 1 回だけ作る)
// ==========================================================================
internal sealed class CutsceneSystem
{
    private static readonly List<(Entity Entity, CutsceneRequest Request, Cutscene? Cutscene, float Time)> _requests = new();
    private static int _bindVersion;
    private readonly List<(Entity Entity, CutsceneRequest Request, Cutscene? Cutscene, float Time)> _pending = new();
    private readonly List<(Entity Target, CutsceneEvent Event, bool Finished)> _events = new();
    private readonly AssetManager? _assets;
    private readonly bool _audio;
    private readonly List<CutscenePlayback> _despawn = new();   // 外された CutscenePlayer の Spawn した物 (次の更新で消す。Removed の中では World を変えない)

    /// <summary>今カットシーンが写しているカメラ (無ければ Entity.Null)</summary>
    public Entity ActiveCamera { get; private set; } = Entity.Null;
    public int PlayerCount { get; private set; }
    public int PlayingCount { get; private set; }
    public int TracksEvaluated { get; private set; }
    public int ValuesWritten { get; private set; }
    public int EventsSent { get; private set; }
    public int VoicesPlaying { get; private set; }
    public double LastMilliseconds { get; private set; }
    /// <summary>v3.4 : 画面のフェードの色 (A = 0 で無し) / 字幕 (無ければ null)。Engine が UI に出す (CutsceneOverlay)</summary>
    public Vector4 Fade { get; private set; }
    public string? Subtitle { get; private set; }
    /// <summary>v3.4 : Spawn の役で出している物の数 (確認用)</summary>
    public int SpawnedCount { get; private set; }

    internal static void Post(Entity owner, CutsceneRequest request, Cutscene? cutscene = null, float time = 0)
    {
        if (!owner.IsNull) lock (_requests) _requests.Add((owner, request, cutscene, time));
    }

    internal static void BindingsChanged() => Interlocked.Increment(ref _bindVersion);

    public CutsceneSystem(World world, AssetManager? assets, bool audio)
    {
        _assets = assets;
        _audio = audio;
        // 外された / 消された CutscenePlayer の音を止める (v3.4 : Spawn で出した物も消す)
        world.GetPool<CutscenePlayer>().Removed += (_, p) => { if (p.Playback != null) { stopVoices(p.Playback); _despawn.Add(p.Playback); } };
    }

    public void Update(World world, bool playing, float deltaTime)
    {
        var start = Stopwatch.GetTimestamp();
        try { update(world, playing, deltaTime); }
        finally { LastMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // 最初から最適化 (Cutscene.cs の CutsceneCurve.Evaluate を参照)
    private void update(World world, bool playing, float deltaTime)
    {
        _events.Clear();
        TracksEvaluated = 0;
        ValuesWritten = 0;
        var pool = world.GetPool<CutscenePlayer>();
        PlayerCount = pool.Count;
        if (!playing)
        {
            // 編集中 / 一時停止中 : 何もしない (時間も進めない。頼みは再生に戻った時に。カメラも一時停止の前のまま)。
            //   再生の始め / 終わり (Engine.BeginPlay / EndPlay) で ResetAll
            var owners = pool.Entities;
            var players = pool.Components;
            for (int i = 0; i < players.Length; i++) players[i].Owner = owners[i];
            return;
        }
        ActiveCamera = Entity.Null;
        PlayingCount = 0;
        Fade = Vector4.Zero;
        Subtitle = null;
        foreach (var gone in _despawn) despawn(world, gone);
        _despawn.Clear();
        _pending.Clear();
        lock (_requests) { _pending.AddRange(_requests); _requests.Clear(); }
        if (pool.Count == 0) { EventsSent = 0; VoicesPlaying = 0; return; }

        var entities = pool.Entities;
        var components = pool.Components;
        int voices = 0;
        for (int i = 0; i < components.Length; i++)
        {
            ref var p = ref components[i];
            var entity = entities[i];
            p.Owner = entity;
            var pb = p.Playback ??= new CutscenePlayback();
            if (!pb.Started)
            {
                pb.Started = true;
                if (p.PlayOnStart && p.Cutscene != null) startPlayback(world, ref p, pb, p.Cutscene);
            }
            if (p.PendingRequest != CutsceneRequest.None)
            {
                apply(world, ref p, pb, p.PendingRequest, p.PendingCutscene, p.PendingTime);
                p.PendingRequest = CutsceneRequest.None;
                p.PendingCutscene = null;
            }
            foreach (var (target, request, cutscene, time) in _pending)
                if (target == entity) apply(world, ref p, pb, request, cutscene, time);

            if (!pb.Playing || pb.Cutscene is not { } cs) continue;
            PlayingCount++;
            if (!world.IsActive(entity)) continue;   // 無効の間は止まる (時間も進めない)

            ensureBound(world, ref p, pb, cs);

            // 時間
            if (!pb.Paused && !pb.Fresh) pb.Time += deltaTime * Math.Max(0, p.Speed);
            pb.Fresh = false;
            var wrap = p.Wrap switch { CutsceneWrapOverride.Once => CutsceneWrapMode.Once, CutsceneWrapOverride.Loop => CutsceneWrapMode.Loop, _ => cs.Wrap };
            float length = cs.Length;
            float frame = pb.Time * cs.FrameRate;
            // 秒を足し続けた誤差 (29.99998 など) で、整数のフレームのイベントが 1 フレーム遅れないように、すぐ近くなら丸める
            var nearest = MathF.Round(frame);
            if (MathF.Abs(frame - nearest) < 1e-3f) frame = nearest;
            bool finished = false, wrapped = false;
            if (pb.SkipRequested)
            {
                pb.SkipRequested = false;
                frame = length;
                finished = true;
            }
            else if (frame >= length)
            {
                if (wrap == CutsceneWrapMode.Loop && length > 0)
                {
                    frame %= length;
                    pb.Time = frame / cs.FrameRate;
                    wrapped = true;
                }
                else { frame = length; finished = true; }
            }
            if (finished) pb.Time = cs.Duration;
            pb.Frame = frame;

            pb.AudioRate = pb.Paused ? 0 : Math.Max(0, p.Speed);   // v4.1 : 音の速さ (ピッチ)。0 なら音も一時停止
            evaluate(world, entity, ref p, pb, cs, frame, wrapped, length);
            pb.PrevFrame = frame;
            pb.Jumped = false;
            if (finished) finish(world, ref p, pb, entity);
            else
            {
                if (pb.Camera != Entity.Null && world.IsAlive(pb.Camera)) ActiveCamera = pb.Camera;
                if (pb.Fade.W > Fade.W) Fade = pb.Fade;
                if (pb.Subtitle != null) Subtitle = pb.Subtitle;
            }
            voices += countVoices(pb);
        }
        VoicesPlaying = voices;
        SpawnedCount = 0;
        foreach (ref var c in pool.Components) if (c.Playback != null) SpawnedCount += c.Playback.Spawned.Count;
        EventsSent = _events.Count;
    }

    // ---------------------------------------------------------------------
    // 頼み / 始める / 止める
    // ---------------------------------------------------------------------

    private void apply(World world, ref CutscenePlayer p, CutscenePlayback pb, CutsceneRequest request, Cutscene? cutscene, float time)
    {
        switch (request)
        {
        case CutsceneRequest.Play:
            if ((cutscene ?? p.Cutscene) is { } cs) startPlayback(world, ref p, pb, cs);
            break;
        case CutsceneRequest.Stop:
            if (pb.Playing) stopPlayback(world, ref p, pb);
            break;
        case CutsceneRequest.Pause:
            // v4.1 : 音は止めずに一時停止する (評価の evaluateAudio で。Resume で続きから鳴る)。以前は止めて捨てていた
            if (pb.Playing) pb.Paused = true;
            break;
        case CutsceneRequest.Resume:
            pb.Paused = false;
            break;
        case CutsceneRequest.Seek:
            if (pb.Playing && pb.Cutscene != null)
            {
                pb.Time = Math.Clamp(time, 0, pb.Cutscene.Duration);
                pb.PrevFrame = pb.Time * pb.Cutscene.FrameRate;   // 飛ばした間のイベント / 音は無し
                pb.Fresh = true;
                pb.Jumped = true;
                stopVoices(pb);
            }
            break;
        case CutsceneRequest.Skip:
            if (pb.Playing && pb.Cutscene != null)
            {
                pb.SkipRequested = true;
                pb.PrevFrame = pb.Cutscene.Length;
                pb.Fresh = true;
                pb.Jumped = true;
                stopVoices(pb);
            }
            break;
        }
    }

    private void startPlayback(World world, ref CutscenePlayer p, CutscenePlayback pb, Cutscene cutscene)
    {
        if (pb.Playing) stopPlayback(world, ref p, pb);
        pb.Cutscene = cutscene;
        pb.Playing = true;
        pb.Paused = false;
        pb.Fresh = true;
        pb.SkipRequested = false;
        pb.Time = 0;
        pb.Frame = 0;
        pb.PrevFrame = -1;
        pb.Restores.Clear();
        pb.BoundVersion = -1;   // 結び直す (元の値も覚え直す)
    }

    private void stopPlayback(World world, ref CutscenePlayer p, CutscenePlayback pb)
    {
        stopVoices(pb);
        pb.Playing = false;
        pb.Paused = false;
        pb.Camera = Entity.Null;
        if (p.RestoreOnStop) restore(world, pb);
        despawn(world, pb);   // v3.4 : Spawn の役の物は止めると消す (UE の Spawnable と同じ)
        pb.Time = 0;
        pb.Frame = 0;
        pb.PrevFrame = -1;
    }

    private void finish(World world, ref CutscenePlayer p, CutscenePlayback pb, Entity player)
    {
        stopVoices(pb);
        pb.Playing = false;
        pb.Paused = false;
        pb.Camera = Entity.Null;
        if (p.RestoreOnStop) restore(world, pb);
        despawn(world, pb);   // v3.4
        _events.Add((player, new CutsceneEvent("", "", pb.Cutscene!, player, pb.Cutscene!.Length), true));
    }

    // ---------------------------------------------------------------------
    // 編集中の確認 (v3.3 CS3。Cutscene Editor のスクラブ / 確認再生)
    //   ゲームを再生していない時に、カットシーンをその時間で評価して、編集中のシーンに書く (イベント / 音は無し)。
    //   最初に書く時に元の値を覚え、EndPreview で戻す (シーンを汚さない。保存 / 再生の前にエディターが呼ぶ)
    // ---------------------------------------------------------------------

    private CutscenePlayback? _preview;
    private Entity _previewPlayer = Entity.Null;

    public bool IsPreviewing => _preview != null;
    public Cutscene? PreviewCutscene => _preview?.Cutscene;
    /// <summary>確認している時間の CameraCut のカメラ (無ければ Entity.Null)</summary>
    public Entity PreviewCamera { get; private set; } = Entity.Null;
    /// <summary>確認で結んだ物 (役の名前 → 物。まだなら Entity.Null)</summary>
    public Entity PreviewBoundEntity(string binding) => _preview?.BoundEntity(binding) ?? Entity.Null;

    // v4.6 : 確認の音
    private CutscenePreviewAudio _previewAudio;
    private readonly System.Diagnostics.Stopwatch _scrubClock = new();
    private double _scrubUntil;

    /// <summary>v4.6 : 確認で鳴らした区間の音の数 / ずれを直した回数 (確認 / テスト用)</summary>
    public int VoicesStarted { get; private set; }
    public int DriftCorrections { get; private set; }
    /// <summary>v4.6 : 確認で鳴っている (一時停止していない) 区間の音の数</summary>
    public int PreviewVoicesPlaying
    {
        get
        {
            if (_preview == null) return 0;
            var n = 0;
            forEachRuntime(_preview, t => { for (int i = 0; i < t.Voices.Length; i++) if (t.Voices[i] != AudioNativeMethods.InvalidHandle && t.VoiceRates[i] > 0) n++; });
            return n;
        }
    }
    /// <summary>v4.6 : 確認で鳴らしている最初の区間の音の位置 (秒。無ければ -1)</summary>
    public float PreviewVoiceTime
    {
        get
        {
            if (_preview == null) return -1;
            uint found = AudioNativeMethods.InvalidHandle;
            forEachRuntime(_preview, t => { foreach (var v in t.Voices) if (found == AudioNativeMethods.InvalidHandle && v != AudioNativeMethods.InvalidHandle) found = v; });
            return found != AudioNativeMethods.InvalidHandle ? AudioNativeMethods.Audio_GetTime(found) : -1;
        }
    }

    public void Preview(World world, Cutscene cutscene, float seconds, Entity player) => Preview(world, cutscene, seconds, player, default);

    public void Preview(World world, Cutscene cutscene, float seconds, Entity player, CutscenePreviewAudio audio)
    {
        if (_preview != null && (_preview.Cutscene != cutscene || _previewPlayer != player)) EndPreview(world);
        var pb = _preview ??= new CutscenePlayback { Cutscene = cutscene, Playing = true };
        // v4.6 : 確認の音の速さ。再生中は Speed、止まっている時は時間を動かした後の ScrubSeconds 秒だけ 1 (スクラブ)、それ以外は一時停止
        _previewAudio = audio;
        if (!_scrubClock.IsRunning) _scrubClock.Start();
        var now = _scrubClock.Elapsed.TotalSeconds;
        var newFrame = Math.Clamp(seconds * cutscene.FrameRate, 0, cutscene.Length);
        if (audio.Enabled && !audio.Playing && audio.ScrubSeconds > 0 && MathF.Abs(newFrame - pb.PrevFrame) > 0.01f) _scrubUntil = now + audio.ScrubSeconds;
        pb.AudioRate = !audio.Enabled ? 0 : audio.Playing ? Math.Max(0, audio.Speed) : now < _scrubUntil ? 1 : 0;
        _previewPlayer = player;
        // 役の差し替えは、その CutscenePlayer の Bindings を使う (無ければ空の物)
        var dummy = new CutscenePlayer();
        ref var p = ref dummy;
        if (!player.IsNull && world.IsAlive(player) && world.Has<CutscenePlayer>(player)) p = ref world.Get<CutscenePlayer>(player);
        ensureBound(world, ref p, pb, cutscene);
        float length = cutscene.Length;
        var frame = Math.Clamp(seconds * cutscene.FrameRate, 0, length);
        pb.Time = frame / Math.Max(cutscene.FrameRate, 0.001f);
        pb.Frame = frame;
        // v6.5 BP3 : 確認で時間を動かした (止まっている時のスクラブ / 2 フレームより大きく飛んだ) → 揺れものを Reset
        if (pb.PrevFrame >= 0 && frame != pb.PrevFrame && (!audio.Playing || MathF.Abs(frame - pb.PrevFrame) > 2.0f)) pb.Jumped = true;
        evaluate(world, player, ref p, pb, cutscene, frame, false, length, preview: true);
        pb.PrevFrame = frame;
        pb.Jumped = false;
        PreviewCamera = pb.Camera != Entity.Null && world.IsAlive(pb.Camera) ? pb.Camera : Entity.Null;
        Fade = pb.Fade;          // v3.4 : 編集中もフェード / 字幕を出す
        Subtitle = pb.Subtitle;
    }

    public void EndPreview(World world)
    {
        if (_preview == null) return;
        stopVoices(_preview);   // v4.6 : 確認の音も止める
        restore(world, _preview);
        despawn(world, _preview);   // v3.4 : 確認で出した Spawn の物も消す
        _preview = null;
        Fade = Vector4.Zero;
        Subtitle = null;
        _previewPlayer = Entity.Null;
        PreviewCamera = Entity.Null;
    }

    /// <summary>全部の再生の様子を消す (音も止める)。再生の始め / 終わり</summary>
    public void ResetAll(World world)
    {
        lock (_requests) _requests.Clear();
        foreach (ref var p in world.GetPool<CutscenePlayer>().Components)
        {
            if (p.Playback != null) resetForEdit(p.Playback);
            p.PendingRequest = CutsceneRequest.None;
            p.PendingCutscene = null;
        }
        foreach (var gone in _despawn) despawn(world, gone);
        _despawn.Clear();
        ActiveCamera = Entity.Null;
        Fade = Vector4.Zero;
        Subtitle = null;
    }

    private void resetForEdit(CutscenePlayback pb)
    {
        stopVoices(pb);
        pb.Spawned.Clear();   // 再生の始め / 終わり : World は作り直される / 今のまま (出した物はエディターが消す)
        pb.Playing = pb.Paused = pb.Started = false;
        pb.Time = pb.Frame = 0;
        pb.PrevFrame = -1;
        pb.Restores.Clear();
        pb.Tracks = Array.Empty<CutsceneTrackRuntime>();
        pb.BindingEntities = Array.Empty<Entity>();
        pb.BoundVersion = -1;
        pb.BoundCutscene = null;
        pb.Camera = Entity.Null;
    }

    // 覚えた値を後から順に戻す (同じ物を何度も覚えた時は、最初の値 = 再生の前の値になる)
    private static void restore(World world, CutscenePlayback pb)
    {
        for (int i = pb.Restores.Count - 1; i >= 0; i--)
        {
            var r = pb.Restores[i];
            if (!world.IsAlive(r.Entity)) continue;
            switch (r.Kind)
            {
            case CutsceneRestoreKind.Transform:
                if (!world.Has<Transform>(r.Entity)) break;
                ref var t = ref world.Get<Transform>(r.Entity);
                t.Position = r.Position; t.Rotation = r.Rotation; t.Scale = r.Scale;
                t.MarkDirty();
                break;
            case CutsceneRestoreKind.Property:
                if (r.Pool == null || r.Field == null || !r.Pool.Has(r.Entity.Id)) break;
                var boxed = r.Pool.GetBoxed(r.Entity.Id);
                r.Field.SetValue(boxed, r.Value);
                r.Pool.SetBoxed(r.Entity, boxed);
                break;
            case CutsceneRestoreKind.Active:
                world.SetActive(r.Entity, r.Active);
                break;
            case CutsceneRestoreKind.Animator:
                if (!world.Has<Animator>(r.Entity)) break;
                ref var a = ref world.Get<Animator>(r.Entity);
                a.Clip = r.Clip; a.Time = r.AnimationTime; a.Playing = r.AnimationPlaying;
                a.BlendClip = null; a.BlendWeight = 0;   // v3.4 : クロスフェードも止める
                break;
            case CutsceneRestoreKind.SpriteAnimator:   // v3.4
                if (!world.Has<SpriteAnimator>(r.Entity)) break;
                ref var sa = ref world.Get<SpriteAnimator>(r.Entity);
                sa.Animation = r.Sprite; sa.Time = r.AnimationTime; sa.Playing = r.AnimationPlaying; sa.CutsceneStamp = -10;
                break;
            case CutsceneRestoreKind.Vfx:   // v5.7 : 止めて、止めた時間 / 種を外す (確認の時は粒も消す)
                if (r.Active) VisualEffectSystem.Seek(r.Entity, 0.0f);
                VisualEffectSystem.Post(r.Entity, VfxRequest.Stop);
                VisualEffectSystem.SetHold(r.Entity, false);
                VisualEffectSystem.SetSeedOverride(r.Entity, 0);
                break;
            }
        }
        pb.Restores.Clear();
        forEachRuntime(pb, t => { t.Snapshotted = false; t.HasLast = false; t.LastActive = -1; t.LastEuler = new Vector3(float.NaN); t.VfxSection = -1; });
    }

    // v3.4 : ショットの中のトラックも含めて全部
    private static void forEachRuntime(CutscenePlayback pb, Action<CutsceneTrackRuntime> action)
    {
        foreach (var t in pb.Tracks)
        {
            action(t);
            foreach (var sub in t.Subs) if (sub != null) forEachRuntime(sub, action);
        }
    }

    // v4.1 : 最初に見つかった、鳴らしている (一時停止中を含む) 音の再生位置 (秒。無ければ -1)。確認用
    public float FirstVoiceTime(World world)
    {
        var voice = firstVoice(world);
        return voice != AudioNativeMethods.InvalidHandle ? AudioNativeMethods.Audio_GetTime(voice) : -1;
    }

    // v4.2 : 確認用 (最初の音の出力の左右 / 3D か)
    public AudioVoiceDebug FirstVoiceDebug(World world) => AudioSystem.DebugHandle(firstVoice(world));

    private uint firstVoice(World world)
    {
        if (!_audio) return AudioNativeMethods.InvalidHandle;
        foreach (ref var p in world.GetPool<CutscenePlayer>().Components)
        {
            if (p.Playback == null) continue;
            uint found = AudioNativeMethods.InvalidHandle;
            forEachRuntime(p.Playback, t => { foreach (var v in t.Voices) if (found == AudioNativeMethods.InvalidHandle && v != AudioNativeMethods.InvalidHandle) found = v; });
            if (found != AudioNativeMethods.InvalidHandle) return found;
        }
        return AudioNativeMethods.InvalidHandle;
    }

    // 鳴らしている音の数 (v4.1 : 一時停止している物は数えない)
    private static int countVoices(CutscenePlayback pb)
    {
        int n = 0;
        forEachRuntime(pb, t => { for (int i = 0; i < t.Voices.Length; i++) if (t.Voices[i] != AudioNativeMethods.InvalidHandle && t.VoiceRates[i] > 0) n++; });
        return n;
    }

    private static void stopVoices(CutscenePlayback pb) =>
        forEachRuntime(pb, t => { for (int i = 0; i < t.Voices.Length; i++) stopVoice(ref t.Voices[i]); });

    // v3.4 : Spawn の役で出した物を消す
    private static void despawn(World world, CutscenePlayback pb)
    {
        foreach (var e in pb.Spawned.Values) if (world.IsAlive(e)) Hierarchy.DestroyWithChildren(world, e);
        pb.Spawned.Clear();
        pb.SpawnFailed = null;
    }

    private static void stopVoice(ref uint voice)
    {
        if (voice == AudioNativeMethods.InvalidHandle) return;
        try { AudioNativeMethods.Audio_Stop(voice); AudioNativeMethods.Audio_DestroyVoice(voice); }
        catch (DllNotFoundException) { }
        voice = AudioNativeMethods.InvalidHandle;
    }

    // ---------------------------------------------------------------------
    // 結ぶ
    // ---------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // 最初から最適化 (Cutscene.cs の CutsceneCurve.Evaluate を参照)
    private void ensureBound(World world, ref CutscenePlayer p, CutscenePlayback pb, Cutscene cs)
    {
        bool rebind = pb.BoundCutscene != cs || pb.BoundVersion != cs.Version || pb.BoundBindVersion != _bindVersion || pb.BoundShape != cs.ShapeStamp();
        if (!rebind)
        {
            // 結んだ物が消えた / まだ見つかっていない Scene の物が現れた
            var be = pb.BindingEntities;
            for (int b = 0; b < be.Length && !rebind; b++)
            {
                if (be[b] != Entity.Null) rebind = !world.IsAlive(be[b]);
                else rebind = resolve(world, ref p, pb, cs.Bindings[b]) != Entity.Null;
            }
        }
        if (!rebind) return;

        stopVoices(pb);
        var entities = new Entity[cs.Bindings.Count];
        for (int b = 0; b < entities.Length; b++) entities[b] = resolve(world, ref p, pb, cs.Bindings[b]);
        var tracks = new List<CutsceneTrackRuntime>();
        for (int b = 0; b < cs.Bindings.Count; b++)
            foreach (var track in cs.Bindings[b].Tracks) tracks.Add(createRuntime(world, track, b, entities[b]));
        foreach (var track in cs.Tracks) tracks.Add(createRuntime(world, track, -1, Entity.Null));
        pb.BindingEntities = entities;
        pb.Tracks = tracks.ToArray();
        pb.BoundCutscene = cs;
        pb.BoundVersion = cs.Version;
        pb.BoundShape = cs.ShapeStamp();
        pb.BoundBindVersion = _bindVersion;
    }

    private Entity resolve(World world, ref CutscenePlayer p, CutscenePlayback pb, CutsceneBinding binding)
    {
        if (p.Bindings != null)
            foreach (var o in p.Bindings)
                if (o.Name == binding.Name && o.Target.IsValid && ReferenceEquals(o.Target.World, world)) return o.Target;
        if (binding.Kind == CutsceneBindingKind.Spawn) return spawn(world, pb, binding);   // v3.4
        if (binding.Kind != CutsceneBindingKind.Scene) return Entity.Null;
        var e = world.FindById(binding.SceneObject);
        if (e == Entity.Null && !string.IsNullOrEmpty(binding.ObjectName)) e = world.Find(binding.ObjectName, includeInactive: true);
        return e;
    }

    // v3.4 : Spawn の役 : プレハブから出す (出した物は覚えておき、結び直しても出し直さない)。読めなければ以後は試さない
    private Entity spawn(World world, CutscenePlayback pb, CutsceneBinding binding)
    {
        if (pb.Spawned.TryGetValue(binding.Name, out var existing))
        {
            // ゲームのコードが消した物は出し直さない (以前は毎フレーム出し直し、そのたびに全部を結び直していた)
            return world.IsAlive(existing) ? existing : Entity.Null;
        }
        if (_assets == null || string.IsNullOrEmpty(binding.Prefab) || pb.SpawnFailed?.Contains(binding.Name) == true) return Entity.Null;
        try
        {
            var e = _assets.LoadPrefab(binding.Prefab).Instantiate(world, Vector3.Zero);
            if (world.Has<EntityInfo>(e)) world.SetName(e, binding.Name);
            pb.Spawned[binding.Name] = e;
            return e;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            (pb.SpawnFailed ??= new HashSet<string>()).Add(binding.Name);
            Console.WriteLine($"[Cutscene] Spawn binding '{binding.Name}' : prefab not loaded {binding.Prefab} ({ex.Message})");
            return Entity.Null;
        }
    }

    private static CutsceneTrackRuntime createRuntime(World world, CutsceneTrack track, int binding, Entity target)
    {
        var rt = new CutsceneTrackRuntime { Track = track, Binding = binding, Target = target };
        ((Span<int>)rt.Cursors).Fill(-1);
        switch (track)
        {
        case CutscenePropertyTrack pt:
            var type = ComponentRegistry.Find(pt.Component);
            var field = type?.Type.GetField(pt.Field, BindingFlags.Instance | BindingFlags.Public);
            if (type == null || field == null || CutscenePropertyTrack.TypeOf(field.FieldType) == null)
            {
                rt.Unresolved = true;
                Console.WriteLine($"[Cutscene] Property track '{pt.Name}' : {pt.Component}.{pt.Field} was not found (or cannot be animated)");
            }
            else { rt.Pool = world.GetPool(type.Type); rt.Field = field; }
            break;
        case CutsceneAudioTrack at:
            rt.Voices = new uint[at.Sections.Count];
            Array.Fill(rt.Voices, AudioNativeMethods.InvalidHandle);
            rt.VoiceRates = new float[at.Sections.Count];
            rt.AudioInfo = new CutsceneVoiceInfo[at.Sections.Count];
            break;
        case CutsceneSubCutsceneTrack st:   // v3.4
            rt.Subs = new CutscenePlayback?[st.Sections.Count];
            break;
        }
        return rt;
    }

    // ---------------------------------------------------------------------
    // 評価
    // ---------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // 最初から最適化 (Cutscene.cs の CutsceneCurve.Evaluate を参照)
    private void evaluate(World world, Entity player, ref CutscenePlayer p, CutscenePlayback pb, Cutscene cs, float frame, bool wrapped, float length, bool preview = false)
    {
        pb.Camera = Entity.Null;
        pb.Fade = Vector4.Zero;
        pb.Subtitle = null;
        var subCamera = Entity.Null;   // v3.4 : ショットのカメラ (親のカメラより強い)
        Vector4 subFade = default;
        string? subSubtitle = null;
        float prev = pb.PrevFrame;
        var transforms = world.GetPool<Transform>();
        foreach (var rt in pb.Tracks)
        {
            var track = rt.Track;
            if (track.Muted)
            {
                for (int v = 0; v < rt.Voices.Length; v++) stopVoice(ref rt.Voices[v]);
                continue;
            }
            TracksEvaluated++;
            switch (track)
            {
            case CutsceneTransformTrack tt:
                if (rt.Target != Entity.Null) evaluateTransform(world, transforms, pb, rt, tt, frame);
                break;
            case CutscenePropertyTrack pt:
                if (rt.Target != Entity.Null && !rt.Unresolved) evaluateProperty(world, pb, rt, pt, frame);
                break;
            case CutsceneActivationTrack at:
                if (rt.Target != Entity.Null) evaluateActivation(world, pb, rt, at, frame);
                break;
            case CutsceneEventTrack et:
            {
                var target = rt.Binding < 0 ? player : rt.Target;
                if (target == Entity.Null || preview) break;   // 編集中の確認ではイベントを送らない
                if (wrapped) { collectEvents(et, prev, length, cs, player, target); collectEvents(et, -1, frame, cs, player, target); }
                else collectEvents(et, prev, frame, cs, player, target);
                break;
            }
            case CutsceneAnimationTrack an:
                if (rt.Target != Entity.Null) evaluateAnimation(world, pb, rt, an, cs, frame);
                break;
            case CutsceneAudioTrack au:
                // v4.6 : 編集中の確認でも鳴らす (Cutscene Editor の Preview Audio。切ってあれば鳴らさない)
                if (!preview) evaluateAudio(world, transforms, pb, rt, au, cs, frame, wrapped);
                else if (_previewAudio.Enabled) evaluateAudio(world, transforms, pb, rt, au, cs, frame, wrapped, preview: true);
                else for (int v = 0; v < rt.Voices.Length; v++) stopVoice(ref rt.Voices[v]);
                break;
            case CutsceneCameraCutTrack ct:
                foreach (var s in ct.Sections)
                {
                    if (!s.Contains(frame) && !(frame >= length && s.End >= length && s.Start < length)) continue;
                    var camera = pb.BoundEntity(s.Camera);
                    if (camera != Entity.Null && world.IsAlive(camera) && world.Has<Camera>(camera)) pb.Camera = camera;
                    break;
                }
                break;
            // v3.4
            case CutsceneSpriteAnimationTrack sp:
                if (rt.Target != Entity.Null) evaluateSprite(world, pb, rt, sp, cs, frame);
                break;
            case CutsceneVfxTrack vt:   // v5.7
                if (rt.Target != Entity.Null) evaluateVfx(world, pb, rt, vt, cs, frame, prev, wrapped, preview);
                break;
            case CutsceneFadeTrack ft:
            {
                ref var c = ref rt.Cursors;
                var color = new Vector4(ft.Color[0].Evaluate(frame, ref c[0]), ft.Color[1].Evaluate(frame, ref c[1]), ft.Color[2].Evaluate(frame, ref c[2]), ft.Color[3].Evaluate(frame, ref c[3]));
                color = Vector4.Clamp(color, Vector4.Zero, Vector4.One);
                if (color.W > pb.Fade.W) pb.Fade = color;
                break;
            }
            case CutsceneSubtitleTrack su:
                foreach (var s in su.Sections) if (s.Contains(frame)) { pb.Subtitle = s.Text; break; }
                break;
            case CutsceneSubCutsceneTrack st:
                if (pb.Depth >= 8) break;   // 自分を中に入れた物 (無限に入れ子になる) は 8 段で止める
                if (evaluateSub(world, player, ref p, pb, rt, st, cs, frame, prev, wrapped, preview) is { } sub)
                {
                    if (sub.Camera != Entity.Null) subCamera = sub.Camera;
                    if (sub.Fade.W > subFade.W) subFade = sub.Fade;
                    if (sub.Subtitle != null) subSubtitle = sub.Subtitle;
                }
                break;
            }
        }
        if (subCamera != Entity.Null) pb.Camera = subCamera;
        if (subFade.W > pb.Fade.W) pb.Fade = subFade;
        pb.Subtitle ??= subSubtitle;
    }

    // v3.4 : ショット (SubCutscene) : 今の区間のカットシーンを、区間の中の時間で評価する (役は同じ CutscenePlayer の差し替え / シーンの物で結ぶ)
    //   区間の始まりを越えて入った時はショットの最初からイベントを送り、途中から (Seek / 確認) の時は送らない。出た時は音を止める
    private CutscenePlayback? evaluateSub(World world, Entity player, ref CutscenePlayer p, CutscenePlayback pb, CutsceneTrackRuntime rt, CutsceneSubCutsceneTrack st,
                                          Cutscene cs, float frame, float prev, bool wrapped, bool preview)
    {
        if (rt.Subs.Length != st.Sections.Count) return null;   // 区間の数が変わった (次のフレームで結び直す)
        int index = -1;
        for (int i = 0; i < st.Sections.Count; i++) if (st.Sections[i].Contains(frame) || (frame >= cs.Length && st.Sections[i].End >= cs.Length && st.Sections[i].Start < cs.Length)) { index = i; break; }
        var justActivated = index != rt.ActiveSub;
        if (justActivated)
        {
            if (rt.ActiveSub >= 0 && rt.ActiveSub < rt.Subs.Length && rt.Subs[rt.ActiveSub] is { } old) stopVoices(old);
            rt.ActiveSub = index;
        }
        if (index < 0) return null;
        var section = st.Sections[index];
        var subCs = subAssetOf(rt, section.Cutscene);
        if (subCs == null || subCs == cs) return null;
        var sub = rt.Subs[index];
        if (sub == null || sub.Cutscene != subCs)
        {
            sub = rt.Subs[index] = new CutscenePlayback { Cutscene = subCs, Playing = true, Restores = pb.Restores, Spawned = pb.Spawned, Depth = pb.Depth + 1 };
        }
        ensureBound(world, ref p, sub, subCs);
        sub.AudioRate = pb.AudioRate * Math.Max(0, section.Speed);   // v4.1 : ショットの音も同じ速さで
        var local = (frame - section.Start) / Math.Max(cs.FrameRate, 0.001f) * section.Speed + section.StartTime;
        var subFrame = Math.Clamp(local * subCs.FrameRate, 0, subCs.Length);
        // 区間の始まりを越えて入った (最初に戻った時も) → ショットの最初から / 戻った・飛んだ → 今から (イベント無し)
        var effectivePrev = wrapped ? -1 : prev;
        if (effectivePrev < section.Start) sub.PrevFrame = section.StartTime * subCs.FrameRate - 0.5f;
        else if (justActivated || frame < prev) sub.PrevFrame = subFrame;   // 途中から入った (Seek) 時は飛ばした間のイベントを送らない
        evaluate(world, player, ref p, sub, subCs, subFrame, false, subCs.Length, preview);
        sub.PrevFrame = subFrame;
        return sub;
    }

    private Cutscene? subAssetOf(CutsceneTrackRuntime rt, string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        rt.SubAssets ??= new Dictionary<string, Cutscene?>(StringComparer.OrdinalIgnoreCase);
        if (rt.SubAssets.TryGetValue(path, out var cs)) return cs;
        try { cs = _assets?.LoadCutscene(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Cutscene] Shot not loaded : {path} ({ex.Message})");
        }
        rt.SubAssets[path] = cs;
        return cs;
    }

    // v3.4 : SpriteAnimation : 区間のアニメーションと時間を SpriteAnimator に書く (区間の外は前の区間の最後のまま)
    private void evaluateSprite(World world, CutscenePlayback pb, CutsceneTrackRuntime rt, CutsceneSpriteAnimationTrack sp, Cutscene cs, float frame)
    {
        var e = rt.Target;
        if (!world.IsAlive(e) || !world.Has<SpriteAnimator>(e)) return;
        CutsceneSpriteSection? section = null;
        float local = 0;
        foreach (var s in sp.Sections)
        {
            if (frame < s.Start) continue;
            if (section == null || s.Start >= section.Start) { section = s; local = Math.Min(frame, s.End) - s.Start; }
        }
        if (section == null || string.IsNullOrEmpty(section.Animation)) return;
        rt.Sprites ??= new Dictionary<string, SpriteAnimation?>(StringComparer.OrdinalIgnoreCase);
        if (!rt.Sprites.TryGetValue(section.Animation, out var anim))
        {
            try { anim = _assets?.LoadSpriteAnimation(section.Animation); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Cutscene] Sprite animation not loaded : {section.Animation} ({ex.Message})");
            }
            rt.Sprites[section.Animation] = anim;
        }
        if (anim == null) return;
        ref var a = ref world.Get<SpriteAnimator>(e);
        if (!rt.Snapshotted)
        {
            rt.Snapshotted = true;
            pb.Restores.Add(new CutsceneRestore { Kind = CutsceneRestoreKind.SpriteAnimator, Entity = e, Sprite = a.Animation, AnimationTime = a.Time, AnimationPlaying = a.Playing });
        }
        a.Animation = anim;
        var time = section.StartTime + local / Math.Max(cs.FrameRate, 0.001f) * section.Speed;
        if (a.Time != time) ValuesWritten++;
        a.Time = Math.Max(0, time);
        a.Playing = true;
        a.Paused = false;
        a.Started = true;
        a.CutsceneStamp = GameEngine.Time.FrameCount;   // SpriteAnimationSystem はこの時間を使う (自分で進めない)
    }

    // v5.7 VX7 : Vfx : 区間の中の時間 (StartTime + 経過 × Speed) のエフェクトを見せる
    //   区間に始まりから入った → 最初から (Restart)。途中から入った / 戻った / 飛んだ → その時間へ Seek (1/30 秒の刻みで GPU で進め直す)
    //   ふつうに進む間はエフェクト自身が進む。区間の外は止める (確認の時は粒も消す)
    //   確認で止まっている時 (スクラブ) は粒と時間を止め (Hold)、時間が変わるたびに Seek する
    private void evaluateVfx(World world, CutscenePlayback pb, CutsceneTrackRuntime rt, CutsceneVfxTrack vt, Cutscene cs, float frame, float prev, bool wrapped, bool preview)
    {
        var e = rt.Target;
        if (!world.IsAlive(e) || !world.Has<VisualEffect>(e)) return;
        if (!rt.Snapshotted)
        {
            rt.Snapshotted = true;
            pb.Restores.Add(new CutsceneRestore { Kind = CutsceneRestoreKind.Vfx, Entity = e, Active = preview });
        }
        int index = -1;
        for (int i = 0; i < vt.Sections.Count; i++)
        {
            var s = vt.Sections[i];
            if (s.Contains(frame) || (frame >= cs.Length && s.End >= cs.Length && s.Start < cs.Length)) { index = i; break; }
        }
        var hold = preview && !_previewAudio.Playing;
        if (index < 0)
        {
            if (rt.VfxSection >= 0)
            {
                if (preview) VisualEffectSystem.Seek(e, 0.0f);   // 確認 : 粒もすぐ消す
                VisualEffectSystem.Post(e, VfxRequest.Stop);
                VisualEffectSystem.SetHold(e, false);
                VisualEffectSystem.SetSeedOverride(e, 0);
                rt.VfxSection = -1;
                ValuesWritten++;
            }
            return;
        }
        var section = vt.Sections[index];
        var rate = Math.Max(cs.FrameRate, 0.001f);
        var time = Math.Max(0.0f, section.StartTime + (Math.Min(frame, section.End) - section.Start) / rate * Math.Max(0.0f, section.Speed));
        ref var component = ref world.Get<VisualEffect>(e);
        VisualEffectSystem.SetSeedOverride(e, section.Seed != 0 ? section.Seed : component.Seed != 0 ? component.Seed : 1 + section.Start);
        VisualEffectSystem.SetHold(e, hold);
        var entered = index != rt.VfxSection;
        var fromStart = entered && !wrapped && prev < section.Start && prev >= 0 && time <= section.StartTime + 0.5f / rate;
        bool seek;
        if (hold) seek = entered || MathF.Abs(time - rt.VfxTime) > 1e-4f;
        else seek = entered || wrapped || time < rt.VfxTime - 1e-4f || time - rt.VfxTime > 0.25f;
        if (seek)
        {
            if (fromStart && section.StartTime <= 0.0f && !hold) VisualEffectSystem.Post(e, VfxRequest.Restart);
            else VisualEffectSystem.Seek(e, time);
            ValuesWritten++;
        }
        rt.VfxSection = index;
        rt.VfxTime = time;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // 最初から最適化 (Cutscene.cs の CutsceneCurve.Evaluate を参照)
    private void evaluateTransform(World world, ComponentPool<Transform> transforms, CutscenePlayback pb, CutsceneTrackRuntime rt, CutsceneTransformTrack tt, float frame)
    {
        var e = rt.Target;
        if (!world.IsAlive(e) || !transforms.Has(e.Id)) return;
        ref var t = ref transforms.Get(e.Id);
        if (!rt.Snapshotted)
        {
            rt.Snapshotted = true;
            rt.BasePosition = t.Position; rt.BaseRotation = t.Rotation; rt.BaseScale = t.Scale;
            rt.BaseEuler = CutsceneMath.ToEulerDegrees(t.Rotation);
            pb.Restores.Add(new CutsceneRestore { Kind = CutsceneRestoreKind.Transform, Entity = e, Position = t.Position, Rotation = t.Rotation, Scale = t.Scale });
        }
        ref var c = ref rt.Cursors;
        bool changed = false;
        if (tt.HasPosition)
        {
            var p = new Vector3(tt.Position[0].Evaluate(frame, ref c[0], rt.BasePosition.X), tt.Position[1].Evaluate(frame, ref c[1], rt.BasePosition.Y), tt.Position[2].Evaluate(frame, ref c[2], rt.BasePosition.Z));
            if (p != t.Position) { t.Position = p; changed = true; }
        }
        if (tt.HasRotation)
        {
            var euler = new Vector3(tt.Rotation[0].Evaluate(frame, ref c[3], rt.BaseEuler.X), tt.Rotation[1].Evaluate(frame, ref c[4], rt.BaseEuler.Y), tt.Rotation[2].Evaluate(frame, ref c[5], rt.BaseEuler.Z));
            if (euler != rt.LastEuler) { rt.LastEuler = euler; rt.LastRotation = CutsceneMath.FromEulerDegrees(euler); }
            var q = rt.LastRotation;
            if (q != t.Rotation) { t.Rotation = q; changed = true; }
        }
        if (tt.HasScale)
        {
            var s = new Vector3(tt.Scale[0].Evaluate(frame, ref c[6], rt.BaseScale.X), tt.Scale[1].Evaluate(frame, ref c[7], rt.BaseScale.Y), tt.Scale[2].Evaluate(frame, ref c[8], rt.BaseScale.Z));
            if (s != t.Scale) { t.Scale = s; changed = true; }
        }
        if (!changed) return;
        t.MarkDirty();
        ValuesWritten++;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]   // 最初から最適化 (Cutscene.cs の CutsceneCurve.Evaluate を参照)
    private void evaluateProperty(World world, CutscenePlayback pb, CutsceneTrackRuntime rt, CutscenePropertyTrack pt, float frame)
    {
        var e = rt.Target;
        var pool = rt.Pool!;
        if (!world.IsAlive(e) || !pool.Has(e.Id)) return;
        var field = rt.Field!;
        if (!rt.Snapshotted)
        {
            var original = field.GetValue(pool.GetBoxed(e.Id));
            rt.Snapshotted = true;
            rt.BaseValue = toChannels(original);
            pb.Restores.Add(new CutsceneRestore { Kind = CutsceneRestoreKind.Property, Entity = e, Pool = pool, Field = field, Value = original });
        }
        var ch = pt.Channels;
        ref var c = ref rt.Cursors;
        var v = rt.BaseValue;
        if (ch.Length > 0) v.X = ch[0].Evaluate(frame, ref c[0], v.X);
        if (ch.Length > 1) v.Y = ch[1].Evaluate(frame, ref c[1], v.Y);
        if (ch.Length > 2) v.Z = ch[2].Evaluate(frame, ref c[2], v.Z);
        if (ch.Length > 3) v.W = ch[3].Evaluate(frame, ref c[3], v.W);
        if (rt.HasLast && v == rt.LastValue) return;
        rt.LastValue = v;
        rt.HasLast = true;
        var boxed = pool.GetBoxed(e.Id);
        field.SetValue(boxed, fromChannels(v, field.FieldType));
        pool.SetBoxed(e, boxed);
        ValuesWritten++;
    }

    private static Vector4 toChannels(object? value) => value switch
    {
        float f => new Vector4(f, 0, 0, 0),
        double d => new Vector4((float)d, 0, 0, 0),
        int i => new Vector4(i, 0, 0, 0),
        uint u => new Vector4(u, 0, 0, 0),
        bool b => new Vector4(b ? 1 : 0, 0, 0, 0),
        Enum en => new Vector4(Convert.ToInt64(en), 0, 0, 0),
        Vector2 v2 => new Vector4(v2, 0, 0),
        Vector3 v3 => new Vector4(v3, 0),
        Vector4 v4 => v4,
        _ => Vector4.Zero,
    };

    private static object fromChannels(Vector4 v, Type type)
    {
        if (type == typeof(float)) return v.X;
        if (type == typeof(double)) return (double)v.X;
        if (type == typeof(int)) return (int)MathF.Round(v.X);
        if (type == typeof(uint)) return (uint)Math.Max(0, MathF.Round(v.X));
        if (type == typeof(bool)) return v.X >= 0.5f;
        if (type.IsEnum) return Enum.ToObject(type, (long)MathF.Round(v.X));
        if (type == typeof(Vector2)) return new Vector2(v.X, v.Y);
        if (type == typeof(Vector3)) return new Vector3(v.X, v.Y, v.Z);
        return v;
    }

    private void evaluateActivation(World world, CutscenePlayback pb, CutsceneTrackRuntime rt, CutsceneActivationTrack at, float frame)
    {
        var e = rt.Target;
        if (!world.IsAlive(e)) return;
        bool active = false;
        foreach (var s in at.Sections) if (s.Contains(frame)) { active = true; break; }
        int state = active ? 1 : 0;
        if (rt.LastActive == state) return;
        if (!rt.Snapshotted)
        {
            rt.Snapshotted = true;
            var self = !world.Has<EntityInfo>(e) || world.Get<EntityInfo>(e).Active;
            pb.Restores.Add(new CutsceneRestore { Kind = CutsceneRestoreKind.Active, Entity = e, Active = self });
        }
        rt.LastActive = state;
        world.SetActive(e, active);
        ValuesWritten++;
    }

    // 区間が重なった所はクロスフェード (v3.4) : 後から始まった区間へ、重なりの間に滑らかに移る (前の区間の重み = 重なりの残り)
    private void evaluateAnimation(World world, CutscenePlayback pb, CutsceneTrackRuntime rt, CutsceneAnimationTrack an, Cutscene cs, float frame)
    {
        var e = rt.Target;
        if (!world.IsAlive(e) || !world.Has<Animator>(e)) return;
        // 今の区間 = 始まりを越えた中で一番後に始まる物 (無ければ前の区間の最後の姿勢のまま)
        CutsceneAnimationSection? section = null;
        foreach (var s in an.Sections)
        {
            if (frame < s.Start) continue;
            if (section == null || s.Start >= section.Start) section = s;
        }
        if (section == null || string.IsNullOrEmpty(section.Clip)) return;
        var clip = clipOf(rt, section.Clip);
        if (clip == null) return;
        // 重なっている前の区間 (今の区間の始まりより前に始まり、まだ終わっていない物の中で一番後に始まる物)
        CutsceneAnimationSection? from = null;
        foreach (var s in an.Sections)
        {
            if (s == section || s.Start > section.Start || frame >= s.End || s.End <= section.Start || string.IsNullOrEmpty(s.Clip)) continue;
            if (from == null || s.Start > from.Start) from = s;
        }
        var fromClip = from != null ? clipOf(rt, from.Clip) : null;
        ref var a = ref world.Get<Animator>(e);
        if (!rt.Snapshotted)
        {
            rt.Snapshotted = true;
            pb.Restores.Add(new CutsceneRestore { Kind = CutsceneRestoreKind.Animator, Entity = e, Clip = a.Clip, AnimationTime = a.Time, AnimationPlaying = a.Playing });
        }
        if (pb.Jumped) resetBonePhysics(world, e);
        var time = sectionTime(section, clip, cs, frame);
        if (a.Clip != clip) a.Clip = clip;
        a.Playing = false;
        if (a.Time != time) { a.Time = time; ValuesWritten++; }
        if (from != null && fromClip != null)
        {
            var overlap = Math.Max(1, from.End - section.Start);
            a.BlendClip = fromClip;
            a.BlendTime = sectionTime(from, fromClip, cs, frame);
            a.BlendWeight = Math.Clamp(1 - (frame - section.Start) / overlap, 0, 1);
            a.FadeDuration = 0;   // 重みはカットシーンが毎フレーム書く
        }
        else if (a.BlendClip != null && a.FadeDuration == 0) { a.BlendClip = null; a.BlendWeight = 0; }
    }

    // v6.5 BP3 : 時間が飛んだ時、役 (と、その親) の揺れもの (BonePhysics) を Reset する (飛んだ姿勢へ引っ張られて暴れないように)
    private static void resetBonePhysics(World world, Entity e)
    {
        for (int depth = 0; depth < 64 && !e.IsNull && world.IsAlive(e); depth++)
        {
            if (world.Has<BonePhysics>(e)) world.Get<BonePhysics>(e).Reset();
            if (!world.Has<Transform>(e)) break;
            e = world.Get<Transform>(e).Parent;
        }
    }

    // 区間の中の Clip の時間 (秒)
    private static float sectionTime(CutsceneAnimationSection section, AnimationClip clip, Cutscene cs, float frame)
    {
        var local = Math.Min(frame, section.End) - section.Start;
        var time = section.ClipStart + local / cs.FrameRate * section.Speed;
        if (clip.Duration > 0) time = section.Loop ? ((time % clip.Duration) + clip.Duration) % clip.Duration : Math.Clamp(time, 0, clip.Duration);
        return time;
    }

    private AnimationClip? clipOf(CutsceneTrackRuntime rt, string path)
    {
        rt.Clips ??= new Dictionary<string, AnimationClip?>(StringComparer.OrdinalIgnoreCase);
        if (rt.Clips.TryGetValue(path, out var clip)) return clip;
        try { clip = _assets?.LoadAnimationClip(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.WriteLine($"[Cutscene] Animation clip not loaded : {path} ({ex.Message})");
        }
        rt.Clips[path] = clip;
        return clip;
    }

    // 音 : 区間の中にいる間、区間の中の時間の位置で鳴らす
    //   v4.1 (SD1) : 区間の途中から始めた時 / Seek の後 / ループで戻った時も、区間の中の位置 (秒) から鳴らす
    //               (以前は区間の始まりを越えたフレームでしか鳴らさず、途中からは次に区間に入るまで無音だった)
    //               一時停止 (Pause / Speed 0) では音も一時停止し、Resume で続きから。Speed は音の速さ (ピッチ) に掛かる
    //               鳴り終わった短い音は、区間を出るまで鳴らし直さない (ボイスは区間を出る時に消す)
    //   v4.2 (SD2) : Spatial の区間は役の位置で 3D (毎フレーム AudioSystem の Audio_UpdateEx で一緒に計算する。鳴らし始めは先に 1 回)
    //   v4.6 (SD6) : Offset (音の中の始まり) / FadeIn・FadeOut / 音量の曲線 (変わった時だけ送る) / Output のバス / 音のイベント (区間に入るたびに選ぶ) /
    //               ずれの直し (音の位置とカットシーンの時間が DriftTolerance 秒より離れたら Seek。数フレームに 1 回と、時間が飛んだ時) /
    //               編集中の確認 (preview) でも鳴らす (ゲームの一時停止を無視するボイス。3D の区間も 2D)
    internal const float DriftTolerance = 0.06f;
    private const int DriftCheckInterval = 6;

    private void evaluateAudio(World world, ComponentPool<Transform> transforms, CutscenePlayback pb, CutsceneTrackRuntime rt, CutsceneAudioTrack au, Cutscene cs, float frame, bool wrapped,
                               bool preview = false)
    {
        if (rt.Voices.Length != au.Sections.Count) return;   // 区間の数が変わった (次のフレームで結び直す)
        var rate = Math.Min(pb.AudioRate, 4.0f);   // XAudio2 のボイスの最大の周波数の比 (C++ の MAX_PITCH)
        var fps = Math.Max(cs.FrameRate, 0.001f);
        var jumped = MathF.Abs(frame - pb.PrevFrame) > 4.0f || preview;   // 時間が飛んだ (Seek / スクラブ) : ずれをすぐ見る
        var checkDrift = jumped || ++rt.DriftCounter >= DriftCheckInterval;
        if (checkDrift) rt.DriftCounter = 0;
        for (int i = 0; i < au.Sections.Count; i++)
        {
            var s = au.Sections[i];
            bool inside = s.Contains(frame);
            if (rt.Voices[i] != AudioNativeMethods.InvalidHandle && (!inside || wrapped)) stopVoice(ref rt.Voices[i]);
            if (!inside) continue;
            var local = (frame - s.Start) / fps;   // 区間の中の秒
            if (rt.Voices[i] != AudioNativeMethods.InvalidHandle)
            {
                ref var info = ref rt.AudioInfo[i];
                var voice = rt.Voices[i];
                if (!preview && spatialOf(world, transforms, rt, s, out var spatial)) AudioSystem.PostSpatial(voice, spatial);
                // 音量 (フェード / 曲線) : 変わった時だけ送る
                var gain = s.GainAt(frame, fps) * info.EventGain;
                if (MathF.Abs(gain - info.SentGain) > 1e-4f) { AudioNativeMethods.Audio_SetVolume(voice, gain); info.SentGain = gain; }
                // ずれの直し : 音の中の今あるべき位置 (イベントのピッチの揺らぎも掛かる)
                if (checkDrift)
                {
                    var expected = s.Offset + local * info.Pitch;
                    if (expected < info.Length - 0.1f)
                    {
                        var actual = AudioNativeMethods.Audio_GetTime(voice);
                        if (MathF.Abs(actual - expected) > DriftTolerance)
                        {
                            DriftCorrections++;
                            if (!AudioNativeMethods.Audio_Seek(voice, expected)) stopVoice(ref rt.Voices[i]);   // 鳴り終わっていた (スクラブで戻った) : 作り直す
                        }
                    }
                }
                if (rt.Voices[i] != AudioNativeMethods.InvalidHandle)
                {
                    // 鳴らしている : 速さが変わった時だけ送る (0 ⇔ 0 より大きい は一時停止 / 続き)
                    var last = rt.VoiceRates[i];
                    if (rate == last) continue;
                    if (rate <= 0) AudioNativeMethods.Audio_PauseVoice(voice);
                    else
                    {
                        AudioNativeMethods.Audio_SetPitch(voice, Math.Min(rate * info.Pitch, 4.0f));
                        if (last <= 0) AudioNativeMethods.Audio_ResumeVoice(voice);
                    }
                    rt.VoiceRates[i] = rate;
                    continue;
                }
            }
            if (rate <= 0 || !_audio || _assets == null) continue;
            // 音 : イベントがあれば区間に入るたびに選ぶ (揺らぎも)。無ければ Sound
            var eventGain = 1.0f;
            var pitch = 1.0f;
            var path = s.Sound;
            if (!string.IsNullOrEmpty(s.Event))
            {
                if (_assets.TryLoadSoundEvent(s.Event) is not { } ev) continue;
                var chosen = ev.Choose(AudioSystem.Current?.GetParameter(ev.Parameter) ?? 0.0f);
                if (chosen.Length == 0) continue;
                var entry = ev.Entries[chosen[0]];
                var (volume, variation) = ev.RollVariation();
                eventGain = Math.Max(0, entry.Volume) * volume;
                pitch = Math.Clamp(entry.Pitch * variation, 0.25f, 4.0f);
                path = entry.Sound;
            }
            if (string.IsNullOrEmpty(path)) continue;
            Sound sound;
            try { sound = _assets.LoadSound(path); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Cutscene] Sound not loaded : {path} ({ex.Message})");
                continue;
            }
            if (!sound.IsValid) continue;
            // 区間の中の位置 (秒)。音の長さより後なら鳴らさない (区間を出るまで何もしない : 空のボイスは作らない)
            var offset = Math.Max(0, s.Offset + local * pitch);
            if (offset >= sound.Length) continue;
            var created = AudioNativeMethods.Audio_CreateVoice(sound.Handle);
            if (created == AudioNativeMethods.InvalidHandle) continue;
            var startGain = s.GainAt(frame, fps) * eventGain;
            AudioNativeMethods.Audio_SetVolume(created, startGain);
            AudioNativeMethods.Audio_SetLoop(created, false);
            if (rate * pitch != 1) AudioNativeMethods.Audio_SetPitch(created, Math.Min(rate * pitch, 4.0f));
            if (preview) AudioNativeMethods.Audio_SetVoiceIgnoreGamePause(created, true);   // 編集中はゲームが一時停止している
            else if (spatialOf(world, transforms, rt, s, out var first)) setSpatialNow(created, first);   // 最初のフレームから 3D (2D で一瞬鳴らない)
            // v4.4 (SD4) : ミキサーのバスへ出す (v4.6 : 区間の Output。空ならミキサーの既定 (SFX))。リバーブには送らない
            if (AudioSystem.Current?.Mixer is { } mixer && mixer.Resolve(s.Output) is var bus && bus != AudioNativeMethods.InvalidHandle)
                AudioNativeMethods.Audio_SetVoiceOutput(created, bus, AudioNativeMethods.InvalidHandle, 0.0f);
            if (AudioNativeMethods.Audio_PlayAt(created, offset))
            {
                rt.Voices[i] = created;
                rt.VoiceRates[i] = rate;
                rt.AudioInfo[i] = new CutsceneVoiceInfo { SentGain = startGain, EventGain = eventGain, Pitch = pitch, Length = sound.Length, Sound = path };
                VoicesStarted++;
            }
            else AudioNativeMethods.Audio_DestroyVoice(created);
        }
    }

    // v4.2 : 3D の区間の値 (役に Transform がある時だけ。全体のトラックは 2D)
    private static bool spatialOf(World world, ComponentPool<Transform> transforms, CutsceneTrackRuntime rt, CutsceneAudioSection s, out Voice3D spatial)
    {
        spatial = default;
        if (!s.Spatial || rt.Target == Entity.Null || !world.IsAlive(rt.Target) || !transforms.Has(rt.Target.Id)) return false;
        spatial = new Voice3D
        {
            Position = transforms.Get(rt.Target.Id).WorldPosition,
            Front = Vector3.UnitZ, Top = Vector3.UnitY,
            MinDistance = s.MinDistance, MaxDistance = s.MaxDistance,
            SpatialBlend = 1.0f, DopplerLevel = 0.0f,
            ConeInnerAngle = 360.0f, ConeOuterAngle = 360.0f, ConeOuterVolume = 0.0f,
            Rolloff = (uint)AudioRolloff.Linear,
        };
        return true;
    }

    private static unsafe void setSpatialNow(uint voice, in Voice3D spatial)
    {
        var update = new VoiceUpdate { Voice = voice, Flags = VoiceUpdateFlags.SetSpatial };
        var s = spatial;
        AudioNativeMethods.Audio_UpdateEx(&update, &s, 1, null, null);   // リスナーは前の AudioSystem の更新の物
    }

    private void collectEvents(CutsceneEventTrack et, float from, float to, Cutscene cs, Entity player, Entity target)
    {
        var keys = et.Keys;
        if (keys.Count == 0 || to <= from) return;
        // from より後の最初のキー (二分探索)
        int lo = 0, hi = keys.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (keys[mid].Frame <= from) lo = mid + 1; else hi = mid;
        }
        for (int i = lo; i < keys.Count && keys[i].Frame <= to; i++)
            _events.Add((target, new CutsceneEvent(keys[i].Name, keys[i].Argument, cs, player, keys[i].Frame), false));
    }

    // ---------------------------------------------------------------------
    // イベントを Behaviour<T> へ (ゲームのコード)
    // ---------------------------------------------------------------------

    public void Dispatch(World world, IReadOnlyList<ISystem> systems)
    {
        if (_events.Count == 0) return;
        foreach (var system in systems)
        {
            if (system is not ICutsceneEventReceiver receiver || !receiver.WantsCutsceneEvents) continue;
            foreach (var (target, e, finished) in _events)
                if (world.IsAlive(target)) receiver.ReceiveCutscene(world, target, e, finished);
            receiver.AfterCutsceneEvents(world);
        }
    }

    /// <summary>全部の音を止める (エンジンの終わり)</summary>
    public void StopAll(World world)
    {
        foreach (ref var p in world.GetPool<CutscenePlayer>().Components)
            if (p.Playback != null) stopVoices(p.Playback);
    }
}

/// <summary>カットシーンのイベントを受け取る物 (Behaviour&lt;T&gt;)</summary>
internal interface ICutsceneEventReceiver
{
    bool WantsCutsceneEvents { get; }
    void ReceiveCutscene(World world, Entity entity, in CutsceneEvent e, bool finished);
    void AfterCutsceneEvents(World world);
}
