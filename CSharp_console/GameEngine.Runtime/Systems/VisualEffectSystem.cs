using System.Numerics;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v5.1 VX1 : VFX の設定と計測値 (Graphics.Vfx)
// ==========================================================================
public sealed class VfxSettings
{
    // 使うか (false なら描画パスに VFX を積まない)
    public bool  Enabled            { get; set; } = true;
    // 同時に生きていられる最大数 (2 の累乗に切り上げ。最大 2^21)。1 個 約 220byte (本体 80byte × 2 本 + 描画用 48byte + 並べる列)
    // 変えると GPU の完了を待って作り直す (生きている物は消える)。最初の VisualEffect が現れた時に確保する
    public int   Capacity           { get; set; } = 1 << 18;
    // 半透明 (Blend = Alpha) のエミッターがある時、奥から手前へ並べ替えて描く
    public bool  Sorting            { get; set; } = true;
    // シーンの深度で当たる (Update.Collision の物だけ)
    public bool  Collision          { get; set; } = true;
    // 深度の面の後ろ、どこまでを「当たった」とみなすか (m)
    public float CollisionThickness { get; set; } = 0.5f;

    // v5.8 VX8 : LOD / カリング / 予算 (ProjectSettings の Vfx が起動時に書く)
    // 画面の外 / 遠い / 予算を超えたエフェクトを止める (false = v5.7 と同じ。どれも止めない)
    public bool       Culling           { get; set; } = true;
    // 品質の段 (エミッターの MinQuality がこれより上なら出さない)
    public VfxQuality Quality           { get; set; } = VfxQuality.High;
    // 距離の倍率 (CullDistance と LOD の Distance に掛ける。2 = 2 倍遠くまで細かい)
    public float      LodBias           { get; set; } = 1.0f;
    // 予算 : 生きている粒の合計の上限 / 動いているエフェクトの上限 / Vfx.PlayAt の同じアセットの同時の上限。0 = 無し
    //   超えたら重要度 (優先度 × 範囲の大きさ ÷ 距離) の低いエフェクトから止める (WhenCulled)。PlayAt の上限は古い物から消す
    public int        MaxParticles      { get; set; } = 1_000_000;
    public int        MaxEffects        { get; set; }
    public int        MaxPlayAtPerAsset { get; set; }

    // 描画パスに積むか (VisualEffectSystem が決める。VFX が 1 つも無い時は false で、今までと同じフレームになる)
    public bool  Active             { get; internal set; }

    // 計測値 (GPU の値は 2〜3 フレーム前)。毎フレーム VisualEffectSystem が読む
    public int   AliveCount      { get; internal set; }
    public int   VisibleCount    { get; internal set; }   // 画面に映った数 (描いた数)
    public int   EmitterCount    { get; internal set; }   // 送ったエミッターの数 (止めた物の残りも)
    public int   EffectCount     { get; internal set; }   // 動いている VisualEffect / Vfx.PlayAt の数
    public int   AppliedCapacity { get; internal set; }   // C++ が実際に作った容量 (2 の累乗)
    public int   LutRows         { get; internal set; }   // 曲線 / グラデーションの LUT の行の数
    public int   RibbonSlots     { get; internal set; }   // v5.3 : Ribbon のリングの合計 (描く帯の区間の数)
    public int   MeshTypes       { get; internal set; }   // v5.3 : 使っているメッシュの種類 (Mesh の粒。最大 4)
    // v5.4 : 歪みの粒がある (描画パスが画面を写して DrawVfxDistortion を積む) / 光を受ける粒がある / 使っている自分のシェーダーの数
    public bool  DistortionActive { get; internal set; }
    public bool  LitActive        { get; internal set; }
    public int   ShaderSlots      { get; internal set; }
    // v5.5 : 動いている自分のモジュール (グラフのカーネル) の数 / 点の表の数 / 粒ごとの自分の値を使っているか
    public int   GraphKernels     { get; internal set; }
    public int   GraphPoints      { get; internal set; }
    public bool  GraphAttributes  { get; internal set; }
    // v5.6 VX6 : 当たりと力の世界 (送った数)
    public int   WorldColliders  { get; internal set; }
    public int   WorldForceFields { get; internal set; }
    public int   WorldVolumes    { get; internal set; }
    public int   WorldVoxels     { get; internal set; }
    // v5.7 VX7 : イベント (GPU の値は 2〜3 フレーム前)
    public int   EventsGpu       { get; internal set; }   // 子のエミッターのイベント (このフレームに表へ書けた数)
    public int   EventsDropped   { get; internal set; }   // 表 (1 フレーム 16384) が一杯で捨てた数
    public int   EventsCpu       { get; internal set; }   // CPU へのイベントが起きた数 (1024 を越えた分は届かない)
    public int   ChildSpawned    { get; internal set; }   // 子の粒を出した数
    public int   EventsReceived  { get; internal set; }   // 読み戻したイベントの数 (このフレーム)
    public int   EventSounds     { get; internal set; }   // 鳴らした音 (このフレーム)
    public int   EventsNotified  { get; internal set; }   // OnVfxEvent へ送った数 (このフレーム)
    public long  EventSoundsTotal    { get; internal set; }
    public long  EventsNotifiedTotal { get; internal set; }
    public int   SeekSteps       { get; internal set; }   // 最後に送った Seek の刻みの数
    public long  SeekCount       { get; internal set; }   // Seek した数 (エフェクト)
    // v5.8 VX8 : このフレームの数 (プレビューは数えない)
    public int   VisibleEffects  { get; internal set; }   // 見えている (描いた) エフェクト
    public int   CulledEffects   { get; internal set; }   // 画面の外 / 遠いので止めた
    public int   BudgetCulled    { get; internal set; }   // 予算を超えたので止めた
    public int   PlayAtRecycled  { get; internal set; }   // Vfx.PlayAt の上限で消した数 (合計)
    public int   BoundsMeasured  { get; internal set; }   // 範囲を測ったエミッター
    public double CullMilliseconds { get; internal set; }  // カリング / LOD / 予算を決めた CPU の時間 (CpuMilliseconds に入っている)
    public bool  StatsValid      { get; internal set; }
    // CPU の時間 (ms。出す数を決めて送るまで)
    public double CpuMilliseconds { get; internal set; }
}

/// <summary>v5.2 : 動いているエフェクト 1 つの様子 (VFX Profiler / Vfx.GetEffects)</summary>
public readonly record struct VfxEffectInfo
{
    public Entity Owner { get; init; }              // Null = Vfx.PlayAt / プレビュー
    public int    Handle { get; init; }
    public VisualEffectAsset? Asset { get; init; }
    public Vector3 Position { get; init; }
    public bool   Playing { get; init; }
    public bool   Paused { get; init; }
    public float  Time { get; init; }
    public int    AliveCount { get; init; }
    public int    Emitters { get; init; }           // スロットを持っているエミッターの数
    public int    PreviewView { get; init; }        // 0 以外 = VFX Editor のプレビュー
    // v5.8 VX8 : 見えているか / 距離の段 / カメラからの距離 / 範囲 (ワールド。Valid でなければ無い)
    public VfxCullState State { get; init; }
    public int    Lod { get; init; }
    public float  Distance { get; init; }
    public Vector3 BoundsMin { get; init; }
    public Vector3 BoundsMax { get; init; }
    public bool   BoundsValid { get; init; }
}

/// <summary>v5.8 VX8 : エフェクトの様子</summary>
public enum VfxCullState
{
    Visible,    // 見えている (止めていない)
    Culled,     // 画面の外 / CullDistance より遠い
    Budget,     // 予算を超えたので止めた
}

// ==========================================================================
// v5.1 VX1 : VisualEffect / Vfx.PlayAt を集めて C++ へ送る (エンジン組み込み。ParticleSystem の後に動く)
//   1 つのエフェクト = アセットのエミッターの数だけ「エミッターの番号 (スロット)」を使う。粒は生まれたスロットで動かし方を読むので、
//   止めた / 外したエフェクトのスロットは、出た物が消える (寿命の最大 + 少し) まで使い回さない (ParticleSystem と同じ)
//   出す数 : エフェクトの時間 (Play からの経過 × TimeScale) の区間ごとに、Rate × 時間 (端数は持ち越す) + Bursts + 動いた距離 × PerDistance
//   乱数 : 粒ごとの乱数は「エミッターの種」と「そのエミッターがこれまでに出した数」で決まる (GPU)。
//          → 同じ Seed・同じ時間の進み方なら同じ粒が同じ所に出る (他のエフェクトの数やフレームの順に左右されない)
//   曲線 / グラデーションは LUT (1 行 128 点) に焼いて、使うアセットが変わった時だけ送る
//   v5.3 VX3 : Ribbon のエミッターはスロットごとに点のリング (2 の累乗 16〜4096 点。容量の倍数の場所) を持つ (スロットを返す時に返す)
//              Mesh のメッシュは 4 種類までの表 (使っているスロットが無くなるまで番号を変えない)。Beam は 1 本 = 分割の数 + 1 個で出す
//   v5.5 VX5 : 自分のモジュール (Custom.Graph) : グラフ → カーネルのスロット (0〜15。使われなくなったら空ける)。
//              RenderExtra の 16〜20bit = スロット + 1 / 21〜31bit = 値の場所 (= エミッターのスロット。2048 まで)。
//              値 (float4 × 8) はグラフの今のカーネルの並び (RunningLayout) で毎フレーム送る。点の表は使うグラフ / カーネルが変わった時だけ送る
// ==========================================================================
internal sealed unsafe partial class VisualEffectSystem : ISystem
{
    private const float RetireMargin = 0.25f;   // 止めたスロットを使い回すまでの余裕 (秒。GPU は 2〜3 フレーム遅れ)
    private const float AliveLatency = 0.15f;   // 止めてからこの秒の間は GPU の数が古いので、生きている扱い
    private const uint  TextureNone  = 0xFFFu;

    private enum SlotState : byte { Free, Active, Retiring }

    private sealed class EmitterState
    {
        public int     Slot = -1;
        public float   Remainder;          // Rate × 時間 の端数
        public float   DistanceRemainder;  // PerDistance × 距離 の端数
        public uint    Spawned;            // これまでに出した数 (GPU の乱数の SpawnBase)
        public bool    Finished;           // 出し終えた (Duration を過ぎた / Bursts だけで全部出した)
        public uint    Seed;
        public uint    EventId;            // v5.7 VX7 : CPU のイベントの持ち主の番号 (0 = まだ)
        public float   LodRemainder;       // v5.8 VX8 : 出す数 × LOD の倍率 の端数
    }

    private sealed class Instance
    {
        public Entity Owner;                 // Null = Vfx.PlayAt の物
        public VisualEffectAsset? Asset;
        public int    AssetChange = -1;
        public EmitterState[] Emitters = Array.Empty<EmitterState>();
        public readonly VfxParameterValues Overrides = new();
        public readonly List<VfxRequest> Requests = new();
        public bool   Seen;                  // PlayOnStart を見た
        public bool   Playing;
        public bool   Paused;
        public float  Time;                  // エフェクトの時間
        public float  IdleTime;              // 出していない時間 (止めてから)
        public uint   PlaySeed;
        public int    SeedSetting;
        public float  TimeScale = 1.0f;
        public Vector3    Position;
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3    LastPosition;
        public bool       HasLastPosition;
        public bool       Removed;
        public int        Handle;            // Vfx.PlayAt の番号
        public int        AliveCount;
        // v5.2 VX2 : VFX Editor のプレビュー (PreviewScene の窓だけに描く。シーンの再生 / 停止 / StopAll に左右されない)
        public int        PreviewView;       // 0 = ふつう
        public float      PreviewSpeed = 1.0f;
        public bool       PreviewPaused;
        public int        PreviewSteps;      // 一時停止中に進める 1 フレームの数
        public float      ParticleScale = 1.0f;   // 粒の時間の速さ (GPU。プレビューだけ)
        // v5.7 VX7 : カットシーン (Seek の時間 / 粒と時間を止める)
        public float      SeekTime;
        public bool       Hold;
        public int        SeedOverride;      // 0 = VisualEffect.Seed
        // v5.8 VX8 : LOD / カリング / 予算 (cull が毎フレーム決める)
        public VfxCullState CullState;
        public int        Lod;
        public float      Distance;
        public float      Importance;
        public Vector3    BoundsMin, BoundsMax;
        public bool       BoundsValid;
        public float      SpawnScale = 1.0f; // 出す数の倍率 (LOD)
        public bool       LodUnlit;
        public bool       CullFrozen;        // 時間と粒を止める (Pause)
        public bool       CullHidden;        // 描かない
        public bool       CullKill;          // 粒を消して出さない (Kill)
        public bool       StepActive;        // このフレームの step の active
        public float      StepDt;            // このフレームの step の dt (Vfx.PlayAt / プレビュー)
    }

    private static VisualEffectSystem? s_current;

    private readonly VfxSettings  _settings;
    private readonly AssetManager _assets;
    private readonly NativeMethods.VfxEmitterData[] _data = new NativeMethods.VfxEmitterData[NativeMethods.MaxVfxEmitters];
    private readonly SlotState[]  _states = new SlotState[NativeMethods.MaxVfxEmitters];
    private readonly float[]      _retireTimers = new float[NativeMethods.MaxVfxEmitters];
    private readonly VisualEffectAsset?[] _slotAssets = new VisualEffectAsset?[NativeMethods.MaxVfxEmitters];
    private readonly int[]        _slotEmitters = new int[NativeMethods.MaxVfxEmitters];
    private readonly uint[]       _alive = new uint[NativeMethods.MaxVfxEmitters];
    private readonly SortedSet<int> _freeSlots = new();   // 小さい番号から使う (送る数 = 一番大きい番号 + 1 を小さく保つ)
    private readonly Dictionary<Entity, Instance> _byOwner = new();
    private readonly List<Instance> _free = new();      // Vfx.PlayAt の物
    private readonly List<Instance> _work = new();
    private readonly List<Instance> _stepping = new();   // v5.8 VX8 : このフレームに進める VisualEffect の物
    private int  _slotCount;
    private int  _activeSlots;
    private int  _appliedCapacity = -1;
    private bool _warned;
    private uint _seedCounter = 0x9E3779B9u;
    private int  _nextHandle;
    private bool _everUsed;

    // LUT (使うアセットと、その変わった回数の組が変わった時だけ作り直して送る)
    private readonly Dictionary<(VisualEffectAsset Asset, int Emitter), (uint Size, uint Gradient)> _lutMap = new();
    private readonly List<(VisualEffectAsset Asset, int Change)> _lutKey = new();
    private readonly List<(VisualEffectAsset Asset, int Change)> _lutKeyScratch = new();
    private float[] _lut = Array.Empty<float>();
    private readonly Dictionary<string, uint> _textures = new(StringComparer.OrdinalIgnoreCase);
    private int _textureGeneration = -1;

    // v5.3 VX3 : Ribbon のリング (16 点の塊の使用中の印) / スロットごとのリング (Shift 0 = 無し)
    private const int RibbonBlock = 16;
    private readonly bool[] _ribbonBlocks = new bool[NativeMethods.MaxVfxRibbonSlots / RibbonBlock];
    private readonly int[]  _ringBase  = new int[NativeMethods.MaxVfxEmitters];
    private readonly byte[] _ringShift = new byte[NativeMethods.MaxVfxEmitters];
    private int  _ribbonExtent;
    private bool _ribbonWarned;
    // v5.3 VX3 : Mesh の表 (番号 = RenderBits の 13〜14bit)
    private readonly string?[] _meshPaths   = new string?[NativeMethods.MaxVfxMeshes];
    private readonly int[]     _meshSubIdx  = new int[NativeMethods.MaxVfxMeshes];
    private readonly uint[]    _meshModels  = new uint[NativeMethods.MaxVfxMeshes];
    private readonly uint[]    _meshSubs    = new uint[NativeMethods.MaxVfxMeshes];
    private readonly sbyte[]   _slotMesh    = new sbyte[NativeMethods.MaxVfxEmitters];
    private bool _meshesSent;
    private bool _meshWarned;
    // v5.4 VX4 : 自分のシェーダーの粒 (パス → スロット 0〜15) / 送った物 (シェーダーの番号と版) / 法線マップ / 時間
    private readonly string?[]     _shaderPaths   = new string?[NativeMethods.MaxVfxShaders];
    private readonly ShaderAsset?[] _shaderAssets = new ShaderAsset?[NativeMethods.MaxVfxShaders];
    private readonly (uint Id, int Version)[] _shaderSent = new (uint, int)[NativeMethods.MaxVfxShaders];
    private readonly bool[] _shaderUsed = new bool[NativeMethods.MaxVfxShaders];
    private readonly HashSet<string> _shaderFailed = new(StringComparer.OrdinalIgnoreCase);
    private bool _shaderWarned;
    private float _drawTime;
    // v5.5 VX5 : 自分のモジュール
    private readonly VfxGraphAsset?[] _graphSlots = new VfxGraphAsset?[NativeMethods.MaxVfxKernels];
    private readonly bool[] _graphUsed = new bool[NativeMethods.MaxVfxKernels];
    private readonly uint[] _kernelIds = new uint[NativeMethods.MaxVfxKernels];
    private readonly VfxGraphAsset?[] _slotGraph = new VfxGraphAsset?[NativeMethods.MaxVfxEmitters];
    private readonly VfxParameterValues?[] _slotValues = new VfxParameterValues?[NativeMethods.MaxVfxEmitters];
    private readonly HashSet<string> _graphFailed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(VfxGraphAsset Graph, int Cache), (int Offset, int Count)> _pointRanges = new();
    private readonly List<(VfxGraphAsset Graph, int Version)> _pointKey = new();
    private readonly List<(VfxGraphAsset Graph, int Version)> _pointKeyScratch = new();
    private float[] _customParams = Array.Empty<float>();
    private bool _customSent;
    private bool _graphWarned;
    // v5.6 VX6 : 当たりと力の世界
    private readonly float[] _world = new float[NativeMethods.MaxVfxWorldVectors * 4];
    private int _worldSent = -1;                      // 前に送った float4 の数 (0 = 空を送った)
    private readonly List<string> _vectorFields = new();   // ベクトル場 (体積の前の方。一度使ったら残す)
    private readonly List<object> _volumeKey = new();      // 送った体積の中身 (ベクトル場の名前 / SdfData)
    private readonly List<object> _volumeKeyScratch = new();
    private readonly Dictionary<string, uint[]> _vectorFieldVoxels = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Vector3> _queryPoints = new();
    private readonly List<(float Distance, int Index)> _ranking = new();
    private readonly List<(Vector3 Position, Quaternion Rotation, Vector3 Scale, SdfData Data)> _sdfVolumes = new();
    private bool _worldWarned;


    public VisualEffectSystem(World world, VfxSettings settings, AssetManager assets)
    {
        _settings = settings;
        _assets   = assets;
        s_current = this;
        Array.Fill(_slotMesh, (sbyte)-1);
        var pool = world.GetPool<VisualEffect>();
        pool.Added += entity => pool.Get(entity.Id).Owner = entity;
        // 外した / エンティティを削除した : 新しく出さなくし、出た物が消えるまでスロットを取っておく
        pool.Removed += (entity, _) =>
        {
            if (!_byOwner.Remove(entity, out var instance)) return;
            retireInstance(instance);
        };
        world.Cleared += StopFree;
    }

    // ---------------------------------------------------------------------
    // VisualEffect から (持ち主のエンティティで本物を探す)
    // ---------------------------------------------------------------------
    internal static void Post(Entity owner, VfxRequest request)
    {
        if (owner.IsNull || s_current is not { } system) return;
        system.instanceOf(owner).Requests.Add(request);
    }

    internal static void SetParameter(Entity owner, string name, Vector4 value)
    {
        if (owner.IsNull || string.IsNullOrEmpty(name) || s_current is not { } system) return;
        system.instanceOf(owner).Overrides.Set(name, value);
    }

    internal static void ResetParameters(Entity owner)
    {
        if (owner.IsNull || s_current is not { } system || !system._byOwner.TryGetValue(owner, out var instance)) return;
        instance.Overrides.Clear();
    }

    internal static Vector4 GetParameter(Entity owner, string name, VisualEffectAsset? asset)
    {
        if (!owner.IsNull && s_current is { } system && system._byOwner.TryGetValue(owner, out var instance) && instance.Overrides.TryGet(name, out var v)) return v;
        return asset?.FindParameter(name)?.Value ?? Vector4.Zero;
    }

    internal static bool  IsPlayingOf(Entity owner)  => s_current is { } s && s._byOwner.TryGetValue(owner, out var i) && i.Playing && !i.Paused;
    internal static bool  IsAliveOf(Entity owner)    => s_current is { } s && s._byOwner.TryGetValue(owner, out var i) && isAlive(i);
    internal static int   AliveCountOf(Entity owner) => s_current is { } s && s._byOwner.TryGetValue(owner, out var i) ? i.AliveCount : 0;
    internal static float TimeOf(Entity owner)       => s_current is { } s && s._byOwner.TryGetValue(owner, out var i) ? i.Time : 0.0f;

    private static bool isAlive(Instance i) => i.Playing || i.AliveCount > 0 || i.IdleTime < AliveLatency;

    private Instance instanceOf(Entity owner)
    {
        if (!_byOwner.TryGetValue(owner, out var instance))
        {
            instance = new Instance { Owner = owner };
            _byOwner.Add(owner, instance);
        }
        return instance;
    }

    // ---------------------------------------------------------------------
    // Vfx.PlayAt (エンティティ無し。出し終えて粒が消えたら自分で消える)
    // ---------------------------------------------------------------------
    internal static int PlayAt(VisualEffectAsset asset, Vector3 position, Quaternion rotation, int seed, Action<VfxParameterValues>? setup)
    {
        if (asset == null || s_current is not { } system) return 0;
        system.limitPlayAt(asset);   // v5.8 VX8 : 同じアセットの上限 (古い物から止める)
        var instance = new Instance
        {
            Owner = Entity.Null, Asset = asset, Position = position, Rotation = rotation, SeedSetting = seed, Seen = true,
            Handle = ++system._nextHandle,
        };
        setup?.Invoke(instance.Overrides);
        instance.Requests.Add(VfxRequest.Play);
        system._free.Add(instance);
        return instance.Handle;
    }

    private static Instance? freeInstance(int handle)
    {
        if (handle == 0 || s_current is not { } system) return null;
        foreach (var i in system._free) if (i.Handle == handle) return i;
        return null;
    }

    internal static void PostFree(int handle, VfxRequest request) => freeInstance(handle)?.Requests.Add(request);
    internal static void SetFreeParameter(int handle, string name, Vector4 value) => freeInstance(handle)?.Overrides.Set(name, value);
    internal static void MoveFree(int handle, Vector3 position, Quaternion rotation)
    {
        if (freeInstance(handle) is { } i) { i.Position = position; i.Rotation = rotation; }
    }
    internal static bool IsFreeAlive(int handle) => freeInstance(handle) is { } i && isAlive(i);
    internal static int  FreeAliveCount(int handle) => freeInstance(handle)?.AliveCount ?? 0;
    // v5.2 : プレビューの物は数えない (以前は _free の数)
    internal static int  FreeCount => s_current is { } s ? s._free.Count(i => i.PreviewView == 0) : 0;

    /// <summary>Vfx.PlayAt の物を全部止めて消す (再生を終えた / シーンを消した)。出た粒は寿命まで残る。v5.2 : プレビューの物は残す</summary>
    internal void StopFree()
    {
        for (int i = _free.Count - 1; i >= 0; i--)
        {
            if (_free[i].PreviewView != 0) continue;
            retireInstance(_free[i]);
            _free.RemoveAt(i);
        }
    }

    // ---------------------------------------------------------------------
    // v5.2 VX2 : VFX Editor のプレビュー (Vfx.PlayPreview)。粒は PreviewScene の窓 (view) だけに描く
    // ---------------------------------------------------------------------
    internal static int PlayPreview(VisualEffectAsset asset, int view, Vector3 position, int seed)
    {
        if (asset == null || view <= 0 || s_current is not { } system) return 0;
        var instance = new Instance
        {
            Owner = Entity.Null, Asset = asset, Position = position, SeedSetting = seed, Seen = true, PreviewView = view,
            Handle = ++system._nextHandle,
        };
        instance.Requests.Add(VfxRequest.Play);
        system._free.Add(instance);
        return instance.Handle;
    }

    /// <summary>プレビューを消す (出た粒も、スロットを返す時に消える)</summary>
    internal static void RemovePreview(int handle)
    {
        if (s_current is not { } system || freeInstance(handle) is not { } instance) return;
        system.retireInstance(instance);
        system._free.Remove(instance);
    }

    internal static void SetPreviewTime(int handle, float speed, bool paused)
    {
        if (freeInstance(handle) is not { } i) return;
        i.PreviewSpeed  = float.IsFinite(speed) ? Math.Clamp(speed, 0.0f, 16.0f) : 1.0f;
        i.PreviewPaused = paused;
    }

    internal static void StepPreview(int handle, int frames)
    {
        if (freeInstance(handle) is { } i) i.PreviewSteps += Math.Max(0, frames);
    }

    internal static float FreeTime(int handle) => freeInstance(handle)?.Time ?? 0.0f;
    internal static bool  IsFreePlaying(int handle) => freeInstance(handle) is { } i && i.Playing;

    /// <summary>エミッターごとの生きている数 (GPU の値。2〜3 フレーム前)。写した数</summary>
    internal static int FreeEmitterAlive(int handle, Span<int> counts)
    {
        if (s_current is not { } system || freeInstance(handle) is not { } i) return 0;
        var n = Math.Min(counts.Length, i.Emitters.Length);
        for (int k = 0; k < n; k++)
        {
            var slot = i.Emitters[k].Slot;
            counts[k] = slot >= 0 && slot < system._slotCount ? (int)Math.Min(system._alive[slot], int.MaxValue) : 0;
        }
        return n;
    }

    /// <summary>動いているエフェクトの一覧 (VFX Profiler)</summary>
    internal static void CollectEffects(List<VfxEffectInfo> list)
    {
        list.Clear();
        if (s_current is not { } system) return;
        foreach (var i in system._byOwner.Values) list.Add(system.infoOf(i));
        foreach (var i in system._free) list.Add(system.infoOf(i));
    }

    private VfxEffectInfo infoOf(Instance i) => new()
    {
        Owner = i.Owner, Handle = i.Handle, Asset = i.Asset, Position = i.Position, Playing = i.Playing, Paused = i.Paused || (i.PreviewView != 0 && i.PreviewPaused),
        Time = i.Time, AliveCount = i.AliveCount, Emitters = i.Emitters.Count(e => e.Slot >= 0), PreviewView = i.PreviewView,
        State = i.CullState, Lod = i.Lod, Distance = i.Distance, BoundsMin = i.BoundsMin, BoundsMax = i.BoundsMax, BoundsValid = i.BoundsValid,
    };

    internal static void StopAllFree() => s_current?.StopFree();

    // ---------------------------------------------------------------------
    // 毎フレーム
    // ---------------------------------------------------------------------
    public void Update(World world)
    {
        var pool = world.GetPool<VisualEffect>();
        if (pool.Count == 0 && _free.Count == 0 && _slotCount == 0 && !_everUsed) { _settings.Active = false; return; }
        _everUsed = true;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        _assets.PollVfxGraphs();   // v5.5 VX5 : 別のスレッドで出来たグラフのカーネルに替える
        _assets.PollSdfs();        // v5.6 VX6 : 別のスレッドで出来た SDF

        var capacity = _settings.Enabled ? Math.Clamp(_settings.Capacity, 0, NativeMethods.MaxVfxCapacity) : 0;
        if (capacity != _appliedCapacity)
        {
            NativeMethods.Renderer_SetVfxCapacity((uint)capacity);
            _appliedCapacity = capacity;
        }

        var dt = global::GameEngine.Time.DeltaTime;
        var transforms = world.GetPool<Transform>();
        var entities   = pool.Entities;
        var components = pool.Components;
        for (int i = 0; i < components.Length; i++)
        {
            ref var component = ref components[i];
            var entity = entities[i];
            if (component.Owner != entity) component.Owner = entity;
            var instance = instanceOf(entity);
            ref var transform = ref transforms.TryGet(entity.Id, out var hasTransform);
            instance.Position    = hasTransform ? transform.WorldPosition : Vector3.Zero;
            instance.Rotation    = hasTransform ? transform.WorldRotation : Quaternion.Identity;
            instance.TimeScale   = float.IsFinite(component.TimeScale) ? Math.Max(0.0f, component.TimeScale) : 1.0f;
            instance.SeedSetting = instance.SeedOverride != 0 ? instance.SeedOverride : component.Seed;
            if (!ReferenceEquals(instance.Asset, component.Asset))
            {
                // アセットを差し替えた : 前のスロットは粒が消えるまで残して、新しく出し直す
                releaseEmitters(instance);
                instance.Asset = component.Asset;
                instance.AssetChange = -1;
                instance.Playing = false;
                instance.Seen = false;
            }
            if (!instance.Seen)
            {
                instance.Seen = true;
                if (component.PlayOnStart && component.Asset != null) instance.Requests.Insert(0, VfxRequest.Play);
            }
            // v5.8 VX8 : 進めるのはカリングを決めた後 (下)
            instance.StepActive = world.IsActive(entity);
            _stepping.Add(instance);
        }
        // 持ち主が居なくなった物 (Post だけされて付いていない物) を消す
        if (_byOwner.Count > pool.Count)
        {
            _work.Clear();
            foreach (var instance in _byOwner.Values) if (!pool.Has(instance.Owner.Id) || pool.Get(instance.Owner.Id).Owner != instance.Owner) _work.Add(instance);
            foreach (var instance in _work)
            {
                _byOwner.Remove(instance.Owner);
                retireInstance(instance);
            }
        }

        // v5.8 VX8 : Vfx.PlayAt / プレビューの dt を決めてから、全部のカリング / LOD / 予算を決め、進める
        foreach (var instance in _free)
        {
            var instanceDt = dt;
            if (instance.PreviewView != 0)
            {
                // プレビュー : 窓の速さ / 一時停止 / 1 フレーム (1/60 秒)。粒の時間もエミッターごとの倍率で合わせる
                if (instance.PreviewPaused)
                {
                    instanceDt = instance.PreviewSteps > 0 && dt > 1e-6f ? 1.0f / 60.0f : 0.0f;
                    if (instance.PreviewSteps > 0) instance.PreviewSteps--;
                }
                else instanceDt = dt * instance.PreviewSpeed;
                instance.ParticleScale = dt > 1e-6f ? instanceDt / dt : 0.0f;
            }
            instance.StepDt = instanceDt;
        }
        cull(world);
        foreach (var instance in _stepping) step(instance, dt, instance.StepActive);
        _stepping.Clear();
        for (int i = _free.Count - 1; i >= 0; i--)
        {
            var instance = _free[i];
            step(instance, instance.StepDt, true);
            // 出し終えて、粒も消えた (GPU の数 / 寿命の最大) → 消す
            var maxLife = instance.Asset?.MaxLifetime(instance.Overrides) ?? 0.0f;
            if (!instance.Playing && ((instance.IdleTime > AliveLatency && instance.AliveCount == 0) || instance.IdleTime > maxLife + RetireMargin))
            {
                retireInstance(instance);
                _free.RemoveAt(i);
            }
        }

        // 止めたスロット : 出た物が消えるまで待ってから返す
        for (int slot = 0; slot < _slotCount; slot++)
        {
            if (_states[slot] != SlotState.Retiring) continue;
            _retireTimers[slot] -= dt;
            if (_retireTimers[slot] > 0.0f) continue;
            _states[slot] = SlotState.Free;
            _slotAssets[slot] = null;
            _data[slot] = default;
            freeRing(slot);          // v5.3 VX3
            _slotMesh[slot] = -1;
            _slotGraph[slot] = null; // v5.5 VX5
            _slotValues[slot] = null;
            _freeSlots.Add(slot);
        }
        while (_slotCount > 0 && _states[_slotCount - 1] == SlotState.Free) _freeSlots.Remove(--_slotCount);

        updateLut();

        var active = _settings.Enabled && capacity > 0 && _slotCount > 0;
        _settings.Active = active;
        if (active)
        {
            // v5.3 VX3 : リングの合計 (一番後ろのリングの終わり) とメッシュの表
            _ribbonExtent = 0;
            for (int slot = 0; slot < _slotCount; slot++)
                if (_ringShift[slot] != 0) _ribbonExtent = Math.Max(_ribbonExtent, _ringBase[slot] + (1 << _ringShift[slot]));
            sendMeshes();
            var drawFlags = sendShaders();   // v5.4 VX4
            sendCustom();                    // v5.5 VX5
            sendWorld(world);                // v5.6 VX6
            _drawTime += dt;
            if (_drawTime > 3600.0f) _drawTime -= 3600.0f;
            var frame = new NativeMethods.VfxFrameSettings
            {
                DeltaTime          = dt,
                Flags              = (_settings.Collision ? 1u : 0u) | (_settings.Sorting ? 2u : 0u),
                CollisionThickness = _settings.CollisionThickness,
                RibbonSlots        = (uint)_ribbonExtent,
                DrawFlags          = drawFlags,
                Time               = _drawTime,
            };
            sendSeek();   // v5.7 VX7 : Seek の刻み (このフレームの更新の前に C++ が回す)
            fixed (NativeMethods.VfxEmitterData* data = _data)
            {
                NativeMethods.Renderer_SetVfxEmitters(data, (uint)_slotCount, ref frame);
            }
        }
        else { _seekJobs.Clear(); _seekEntries = 0; }
        readEvents();   // v5.7 VX7 : 読み戻したイベント → 音 / OnVfxEvent

        // 計測値 / エフェクトごとの生きている数
        NativeMethods.Renderer_GetVfxStats(out var stats);
        _settings.AliveCount      = (int)stats.Alive;
        _settings.VisibleCount    = (int)stats.Visible;
        _settings.EmitterCount    = _slotCount;
        _settings.EffectCount     = _byOwner.Count + _free.Count;
        _settings.AppliedCapacity = (int)stats.Capacity;
        _settings.LutRows         = (int)stats.LutRows;
        _settings.RibbonSlots     = active ? _ribbonExtent : 0;
        if (!active) { _settings.WorldColliders = 0; _settings.WorldForceFields = 0; _settings.WorldVolumes = 0; _settings.WorldVoxels = 0; }
        if (!active) { _settings.DistortionActive = false; _settings.LitActive = false; _settings.ShaderSlots = 0; _settings.GraphKernels = 0; _settings.GraphPoints = 0; _settings.GraphAttributes = false; }
        var meshTypes = 0;
        if (_meshesSent) for (int i = 0; i < _meshPaths.Length; i++) if (_meshPaths[i] != null && meshUsedByOther(i, -1)) meshTypes++;
        _settings.MeshTypes       = meshTypes;
        _settings.StatsValid      = stats.Valid != 0;
        uint read;
        fixed (uint* alive = _alive) read = NativeMethods.Renderer_GetVfxEmitterAlive(alive, (uint)_slotCount);
        for (int i = (int)read; i < _slotCount; i++) _alive[i] = 0;
        foreach (var instance in _byOwner.Values) instance.AliveCount = aliveOf(instance);
        foreach (var instance in _free) instance.AliveCount = aliveOf(instance);
        _settings.CpuMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    // ---------------------------------------------------------------------
    // v5.6 VX6 : 当たりと力の世界 (Collider の形 / VfxForceField / 体積 = ベクトル場 + VfxCollisionVolume の SDF)
    //   使う粒がある物だけ詰める。Collider と力の場は多ければエミッターに近い物から。体積の中身は変わった時だけ送る
    // ---------------------------------------------------------------------
    private uint vectorFieldOf(string? path)
    {
        if (VfxVectorFields.KindOf(path) is not { } kind) return 0;
        var index = _vectorFields.IndexOf(kind);
        if (index < 0)
        {
            if (_vectorFields.Count >= NativeMethods.MaxVfxVolumes) return 0;
            _vectorFields.Add(kind);
            index = _vectorFields.Count - 1;
        }
        return (uint)index + 1;
    }

    private float nearest(Vector3 point)
    {
        if (_queryPoints.Count == 0) return 0.0f;
        var best = float.MaxValue;
        foreach (var q in _queryPoints) best = MathF.Min(best, Vector3.DistanceSquared(q, point));
        return best;
    }

    private static float bits(uint v) => BitConverter.UInt32BitsToSingle(v);

    private void put(ref int at, Vector3 xyz, float w)
    {
        _world[at] = xyz.X; _world[at + 1] = xyz.Y; _world[at + 2] = xyz.Z; _world[at + 3] = w;
        at += 4;
    }

    private void put(ref int at, Quaternion q) => put(ref at, new Vector3(q.X, q.Y, q.Z), q.W);

    private void sendWorld(World world)
    {
        var wantColliders = false;
        var wantSdf = false;
        var wantFields = false;
        _queryPoints.Clear();
        for (int slot = 0; slot < _slotCount; slot++)
        {
            if (_states[slot] == SlotState.Free) continue;
            ref var d = ref _data[slot];
            if ((d.Flags & NativeMethods.VfxEmitterPreview) != 0) continue;
            var collide   = (d.Flags & 1u) != 0;
            var colliders = collide && (d.CollideFlags & NativeMethods.VfxCollideColliders) != 0;
            var fields    = d.ForceFieldScale != 0.0f;
            wantColliders |= colliders;
            wantFields    |= fields;
            wantSdf       |= (collide && (d.CollideFlags & NativeMethods.VfxCollideSdf) != 0) || d.ConformStrength > 0.0f;
            if ((colliders || fields) && _queryPoints.Count < 64) _queryPoints.Add(d.Position);
        }
        var transforms = world.GetPool<Transform>();
        var at = 4;

        // ---- Collider (球 / 箱 / カプセル。CollisionSystem の表示と同じ拡大縮小) ----
        var colliderCount = 0;
        if (wantColliders)
        {
            var pool = world.GetPool<Collider>();
            var entities = pool.Entities;
            var components = pool.Components;
            _ranking.Clear();
            for (int i = 0; i < components.Length; i++)
            {
                ref var c = ref components[i];
                if (c.IsTrigger || c.Shape > ColliderShape.Capsule || !world.IsActive(entities[i])) continue;
                ref var t = ref transforms.TryGet(entities[i].Id, out var has);
                if (!has) continue;
                var center = t.WorldPosition + Vector3.Transform(c.Center * t.WorldScale, t.WorldRotation);
                _ranking.Add((nearest(center), i));
            }
            if (_ranking.Count > NativeMethods.MaxVfxColliders)
            {
                _ranking.Sort((a, b) => a.Distance.CompareTo(b.Distance));
                _ranking.RemoveRange(NativeMethods.MaxVfxColliders, _ranking.Count - NativeMethods.MaxVfxColliders);
            }
            foreach (var (_, i) in _ranking)
            {
                ref var c = ref components[i];
                ref var t = ref transforms.TryGet(entities[i].Id, out _);
                var rotation = t.WorldRotation;
                var scale = Vector3.Abs(t.WorldScale);
                var center = t.WorldPosition + Vector3.Transform(c.Center * t.WorldScale, rotation);
                var size = c.Shape switch
                {
                    ColliderShape.Box     => Vector3.Abs(c.Size) * scale,
                    ColliderShape.Capsule => new Vector3(MathF.Abs(c.Size.X) * MathF.Max(scale.X, scale.Z), MathF.Abs(c.Size.Y) * scale.Y, 0.0f),
                    _                     => new Vector3(MathF.Abs(c.Size.X) * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)), 0.0f, 0.0f),
                };
                put(ref at, center, bits((uint)c.Shape));
                put(ref at, rotation);
                put(ref at, size, 0.0f);
                put(ref at, Vector3.Zero, 0.0f);
                colliderCount++;
            }
        }

        // ---- 力の場 ----
        var fieldCount = 0;
        if (wantFields)
        {
            var pool = world.GetPool<VfxForceField>();
            if (pool.Count > 0)
            {
                var entities = pool.Entities;
                var components = pool.Components;
                _ranking.Clear();
                for (int i = 0; i < components.Length; i++)
                {
                    if (!world.IsActive(entities[i])) continue;
                    ref var t = ref transforms.TryGet(entities[i].Id, out var has);
                    _ranking.Add((has && components[i].Shape != VfxForceShape.Everywhere ? nearest(t.WorldPosition) : 0.0f, i));
                }
                if (_ranking.Count > NativeMethods.MaxVfxForceFields)
                {
                    _ranking.Sort((a, b) => a.Distance.CompareTo(b.Distance));
                    _ranking.RemoveRange(NativeMethods.MaxVfxForceFields, _ranking.Count - NativeMethods.MaxVfxForceFields);
                }
                foreach (var (_, i) in _ranking)
                {
                    ref var f = ref components[i];
                    ref var t = ref transforms.TryGet(entities[i].Id, out var has);
                    var position = has ? t.WorldPosition : Vector3.Zero;
                    var rotation = has ? t.WorldRotation : Quaternion.Identity;
                    var shape = (uint)f.Shape;
                    var size = f.Shape switch
                    {
                        VfxForceShape.Box    => Vector3.Max(Vector3.Abs(f.Size) * 0.5f, new Vector3(1e-4f)),
                        VfxForceShape.Sphere => new Vector3(MathF.Max(f.Radius, 1e-4f), 0.0f, 0.0f),
                        _                    => Vector3.One,
                    };
                    put(ref at, position, bits((uint)f.Kind | (shape << 8)));
                    put(ref at, rotation);
                    put(ref at, size, float.IsFinite(f.Strength) ? f.Strength : 0.0f);
                    put(ref at, new Vector3(f.Shape == VfxForceShape.Everywhere ? 0.0f : Math.Clamp(f.Falloff, 0.0f, 1.0f), MathF.Max(0.0f, f.Pull), 0.0f), 0.0f);
                    fieldCount++;
                }
            }
        }

        // 力の場が 1 つも無い : 粒ごとに力の場の数を読まないように、このフレームの倍率を 0 にする (次のフレームは fillData がまた入れる)
        if (fieldCount == 0 && wantFields)
            for (int slot = 0; slot < _slotCount; slot++) _data[slot].ForceFieldScale = 0.0f;

        // ---- 体積 : ベクトル場 (前の方。番号はエミッターの VectorField) + SDF ----
        _volumeKeyScratch.Clear();
        _sdfVolumes.Clear();
        foreach (var kind in _vectorFields) _volumeKeyScratch.Add(kind);
        var voxels = _vectorFields.Count * VfxVectorFields.Size * VfxVectorFields.Size * VfxVectorFields.Size;
        if (wantSdf)
        {
            var pool = world.GetPool<VfxCollisionVolume>();
            var entities = pool.Entities;
            var components = pool.Components;
            for (int i = 0; i < components.Length && _volumeKeyScratch.Count < NativeMethods.MaxVfxVolumes; i++)
            {
                if (components[i].Sdf?.Data is not { } data || !world.IsActive(entities[i])) continue;
                if (voxels + data.VoxelCount > NativeMethods.MaxVfxVolumeVoxels)
                {
                    if (!_worldWarned) Console.WriteLine($"[VFX] Too many SDF voxels (max {NativeMethods.MaxVfxVolumeVoxels}). Some VfxCollisionVolume are ignored.");
                    _worldWarned = true;
                    continue;
                }
                ref var t = ref transforms.TryGet(entities[i].Id, out var has);
                _sdfVolumes.Add((has ? t.WorldPosition : Vector3.Zero, has ? t.WorldRotation : Quaternion.Identity, has ? t.WorldScale : Vector3.One, data));
                _volumeKeyScratch.Add(data);
                voxels += data.VoxelCount;
            }
        }
        if (!_volumeKey.SequenceEqual(_volumeKeyScratch))
        {
            _volumeKey.Clear();
            _volumeKey.AddRange(_volumeKeyScratch);
            var all = new uint[voxels * 2];
            var offset = 0;
            foreach (var key in _volumeKey)
            {
                uint[] source;
                if (key is string kind)
                {
                    if (!_vectorFieldVoxels.TryGetValue(kind, out source!))
                    {
                        source = VfxVectorFields.Pack(VfxVectorFields.Generate(kind));
                        _vectorFieldVoxels[kind] = source;
                    }
                }
                else source = ((SdfData)key).Voxels;
                Array.Copy(source, 0, all, offset, source.Length);
                offset += source.Length;
            }
            fixed (uint* data = all) NativeMethods.Renderer_SetVfxVolumes(voxels > 0 ? data : null, (uint)voxels);
        }
        var voxelOffset = 0u;
        foreach (var _ in _vectorFields)
        {
            put(ref at, Vector3.Zero, 0.0f);
            put(ref at, Vector3.Zero, 0.0f);
            put(ref at, Vector3.Zero, 0.0f);
            const uint n = VfxVectorFields.Size;
            put(ref at, new Vector3(bits(n), bits(n), bits(n)), bits(voxelOffset));
            put(ref at, Quaternion.Identity);
            put(ref at, new Vector3(1.0f, 1.0f, 0.0f), 0.0f);
            voxelOffset += n * n * n;
        }
        foreach (var (position, rotation, worldScale, data) in _sdfVolumes)
        {
            // 世界 → マス : local = R^-1 (p - P) / S、grid = (local - Min) / h → 行 i = R の i 軸 / (S_i h)、w = -行・P - Min_i / h
            var scale = Vector3.Max(Vector3.Abs(worldScale), new Vector3(1e-6f));
            var h = data.VoxelSize;
            for (int axis = 0; axis < 3; axis++)
            {
                var basis = axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ;
                var s = axis == 0 ? scale.X : axis == 1 ? scale.Y : scale.Z;
                var m = axis == 0 ? data.Min.X : axis == 1 ? data.Min.Y : data.Min.Z;
                var row = Vector3.Transform(basis, rotation) / (s * h);
                put(ref at, row, -Vector3.Dot(row, position) - m / h);
            }
            put(ref at, new Vector3(bits((uint)data.ResX), bits((uint)data.ResY), bits((uint)data.ResZ)), bits(voxelOffset));
            put(ref at, rotation);
            put(ref at, new Vector3(h * (scale.X + scale.Y + scale.Z) / 3.0f, 0.0f, 0.0f), 0.0f);
            voxelOffset += (uint)data.VoxelCount;
        }
        var volumeCount = _vectorFields.Count + _sdfVolumes.Count;

        _settings.WorldColliders   = colliderCount;
        _settings.WorldForceFields = fieldCount;
        _settings.WorldVolumes     = volumeCount;
        _settings.WorldVoxels      = voxels;
        var total = at / 4;
        if (total <= 1)
        {
            if (_worldSent != 0) NativeMethods.Renderer_SetVfxWorld(null, 0);
            _worldSent = 0;
            return;
        }
        _world[0] = bits((uint)colliderCount);
        _world[1] = bits((uint)fieldCount);
        _world[2] = bits((uint)volumeCount);
        _world[3] = 0.0f;
        fixed (float* data = _world) NativeMethods.Renderer_SetVfxWorld(data, (uint)total);
        _worldSent = total;
    }

    private int aliveOf(Instance instance)
    {
        var sum = 0L;
        foreach (var e in instance.Emitters) if (e.Slot >= 0 && e.Slot < _slotCount) sum += _alive[e.Slot];
        return (int)Math.Min(sum, int.MaxValue);
    }

    // ---------------------------------------------------------------------
    // 1 つのエフェクトを進める
    // ---------------------------------------------------------------------
    private void step(Instance instance, float dt, bool active)
    {
        var asset = instance.Asset;
        // アセットの中身が変わった : エミッターの数を合わせる (スロットはそのまま)
        if (asset != null && instance.AssetChange != asset.ChangeCount)
        {
            instance.AssetChange = asset.ChangeCount;
            var count = asset.Emitters.Count;
            if (instance.Emitters.Length != count)
            {
                for (int i = count; i < instance.Emitters.Length; i++) retireSlot(instance.Emitters[i], asset);
                var old = instance.Emitters;
                instance.Emitters = new EmitterState[count];
                for (int i = 0; i < count; i++) instance.Emitters[i] = i < old.Length ? old[i] : new EmitterState();
                reseed(instance);
            }
        }

        foreach (var request in instance.Requests)
        {
            switch (request)
            {
                case VfxRequest.Play:
                case VfxRequest.Restart:
                    if (asset == null) break;
                    instance.Playing = true;
                    instance.Paused  = false;
                    instance.Time    = 0.0f;
                    instance.IdleTime = 0.0f;
                    instance.HasLastPosition = false;
                    instance.PlaySeed = instance.SeedSetting != 0 ? (uint)instance.SeedSetting : nextSeed();
                    foreach (var e in instance.Emitters) { e.Remainder = 0.0f; e.DistanceRemainder = 0.0f; e.Spawned = 0; e.Finished = false; }
                    reseed(instance);
                    break;
                case VfxRequest.Stop:   instance.Playing = false; break;
                case VfxRequest.Pause:  instance.Paused = true; break;
                case VfxRequest.Resume: instance.Paused = false; break;
                case VfxRequest.Seek:   if (asset != null) beginSeek(instance); break;   // v5.7 VX7
            }
        }
        instance.Requests.Clear();
        if (asset == null) return;

        // v5.7 VX7 : Hold (カットシーンの確認の一時停止) は時間も出すのも止める (粒も fillData で止める)
        // v5.8 VX8 : 画面の外 (Pause) も同じ。Kill は時間を進めて出さない
        var held = instance.Hold || instance.CullFrozen;
        var effectDt = instance.Paused || held ? 0.0f : dt * instance.TimeScale;
        var t0 = instance.Time;
        var spawning = instance.Playing && !instance.Paused && !held && !instance.CullKill && active;
        if (instance.Playing && !instance.Paused && !held) instance.Time += effectDt;
        var t1 = instance.Time;
        var previous = instance.HasLastPosition ? instance.LastPosition : instance.Position;
        var moved = Vector3.Distance(previous, instance.Position);
        var velocity = dt > 1e-6f && instance.HasLastPosition ? (instance.Position - previous) / dt : Vector3.Zero;
        instance.LastPosition = instance.Position;
        instance.HasLastPosition = true;

        var allFinished = true;
        var values = parameterValues(instance, asset);
        for (int i = 0; i < instance.Emitters.Length; i++)
        {
            var state = instance.Emitters[i];
            var emitter = asset.Emitters[i];
            if (state.Slot < 0)
            {
                if (!instance.Playing) continue;   // まだ出していない物にスロットは要らない
                state.Slot = allocateSlot();
                if (state.Slot < 0)
                {
                    if (!_warned) Console.WriteLine($"[VFX] Too many emitters. Only {NativeMethods.MaxVfxEmitters} are used.");
                    _warned = true;
                    continue;
                }
                _slotAssets[state.Slot] = asset;
                _slotEmitters[state.Slot] = i;
            }
            _slotAssets[state.Slot] = asset;
            _slotEmitters[state.Slot] = i;

            uint spawn = 0;
            var enabled = emitter.Enabled && (emitter.EnabledParam.Length == 0 || !values.TryGet(emitter.EnabledParam, out var flag) || flag.X != 0.0f)
                          && emitterAllowed(emitter, instance);   // v5.8 VX8 : 品質の段 / LOD
            if (emitter.Spawn.FromEvent) state.Finished = true;   // v5.7 VX7 : 親のイベントからだけ出す (自分では出さない)
            else if (spawning && enabled && !state.Finished) spawn = scaleSpawn(spawnCount(emitter, state, instance.PlaySeed, i, t0, t1, moved, values), state, instance.SpawnScale);
            // v5.3 VX3 : ビームは 1 本 = 分割の数 + 1 個 (Rate / Bursts は本の数)
            if (emitter.Initialize.Shape == VfxShape.Beam && spawn > 0)
                spawn = (uint)Math.Min((ulong)spawn * (ulong)(emitter.Initialize.BeamSegments + 1), (ulong)NativeMethods.MaxVfxCapacity);
            if (!state.Finished) allFinished = false;
            state.Spawned += spawn;

            fillData(ref _data[state.Slot], emitter, i, state, instance, values, spawn, previous, velocity, t1);   // SpawnBase = 出す前の数
        }
        // v5.7 VX7 : イベント (子のスロットが決まってから)
        for (int i = 0; i < instance.Emitters.Length; i++)
            if (instance.Emitters[i].Slot >= 0) fillEvents(ref _data[instance.Emitters[i].Slot], asset, i, instance);
        if (instance.Playing && allFinished && instance.Emitters.Length > 0) instance.Playing = false;   // 出し終えた
        if (asset.Emitters.Count == 0) instance.Playing = false;
        instance.IdleTime = instance.Playing && !instance.Paused ? 0.0f : instance.IdleTime + dt;
    }

    // 区間 [t0, t1) (エフェクトの時間) に出す数。出し終えたら state.Finished
    // v5.8 VX8 : 品質の段 (MinQuality) / LOD (DisableAtLod)
    private bool emitterAllowed(VfxEmitter emitter, Instance instance) =>
        emitter.MinQuality <= _settings.Quality && (emitter.DisableAtLod == 0 || instance.Lod < emitter.DisableAtLod);

    // v5.8 VX8 : 出す数 × LOD の倍率 (端数は次へ)
    private static uint scaleSpawn(uint spawn, EmitterState state, float scale)
    {
        if (scale >= 1.0f || spawn == 0) return spawn;
        var scaled = spawn * MathF.Max(0.0f, scale) + state.LodRemainder;
        var whole = MathF.Floor(scaled);
        state.LodRemainder = scaled - whole;
        return (uint)whole;
    }

    // v5.8 VX8 : LOD の Unlit (光を受ける粒 = RenderExtra の下 2bit が 1 → 光なし)
    private static uint lodExtra(uint extra, Instance instance) => instance.LodUnlit && (extra & 3u) == 1u ? 0u : extra;

    private static uint spawnCount(VfxEmitter emitter, EmitterState state, uint seed, int emitterIndex, float t0, float t1, float moved, VfxParameterValues values)
    {
        var spawn = emitter.Spawn;
        var a = MathF.Max(t0 - spawn.Delay, 0.0f);
        var b = t1 - spawn.Delay;
        var (rateMin, rateMax) = spawn.Rate.Resolve(values);
        var rate = MathF.Max(0.0f, (rateMin + rateMax) * 0.5f);
        var (pdMin, pdMax) = spawn.PerDistance.Resolve(values);
        var perDistance = MathF.Max(0.0f, (pdMin + pdMax) * 0.5f);
        var duration = spawn.Duration;
        var lastBurst = 0.0f;
        foreach (var burst in spawn.Bursts) lastBurst = MathF.Max(lastBurst, burst.Time + burst.Interval * (burst.Cycles - 1));

        double count = 0.0;
        if (b > a)
        {
            var end = b;
            if (duration > 0.0f && !spawn.Loop) end = MathF.Min(b, duration);
            if (end > a)
            {
                count += rate * (end - a) + state.Remainder;
                count += perDistance * moved * ((end - a) / (b - a));
                // Bursts : 1 周 (Duration。0 なら全体) の中の時刻で数える
                if (spawn.Bursts.Count > 0)
                {
                    if (duration > 0.0f && spawn.Loop)
                    {
                        var loop = (int)MathF.Floor(a / duration);
                        var start = a;
                        while (start < end && loop < int.MaxValue)
                        {
                            var loopEnd = MathF.Min(end, (loop + 1) * duration);
                            count += burstCount(spawn, seed, emitterIndex, loop, start - loop * duration, loopEnd - loop * duration, duration, values);
                            start = loopEnd;
                            loop++;
                        }
                    }
                    else count += burstCount(spawn, seed, emitterIndex, 0, a, end, duration > 0.0f ? duration : float.MaxValue, values);
                }
            }
            if (duration > 0.0f && !spawn.Loop && b >= duration) state.Finished = true;
            // Bursts だけの物 (Rate / PerDistance がパラメーターでなく 0) は、最後の Burst を出したら終わり
            //   (パラメーターで 0 にした時は終わらない。後で値を上げるとまた出る)
            var noRate = spawn.Rate.Param == null && rateMax <= 0.0f && spawn.PerDistance.Param == null && pdMax <= 0.0f;
            if (duration <= 0.0f && noRate && b > lastBurst) state.Finished = true;
        }
        var whole = Math.Floor(count);
        state.Remainder = (float)Math.Clamp(count - whole, 0.0, 1.0);
        return (uint)Math.Min(whole, NativeMethods.MaxVfxCapacity);
    }

    private static double burstCount(VfxSpawn spawn, uint seed, int emitterIndex, int loop, float a, float b, float loopLength, VfxParameterValues values)
    {
        double count = 0.0;
        for (int k = 0; k < spawn.Bursts.Count; k++)
        {
            var burst = spawn.Bursts[k];
            for (int c = 0; c < burst.Cycles; c++)
            {
                var t = burst.Time + burst.Interval * c;
                if (t >= loopLength) break;
                if (t < a || t >= b) continue;
                var (min, max) = burst.Count.Resolve(values);
                var r = hash(seed ^ hash((uint)emitterIndex * 0x9E3779B9u ^ hash((uint)k * 7919u + (uint)c * 104729u + (uint)loop * 1299709u))) * (1.0f / 4294967296.0f);
                count += MathF.Max(0.0f, MathF.Round(min + (max - min) * r));
            }
        }
        return count;
    }

    private void fillData(ref NativeMethods.VfxEmitterData data, VfxEmitter emitter, int emitterIndex, EmitterState state, Instance instance, VfxParameterValues values,
                          uint spawn, Vector3 previous, Vector3 velocity, float time)
    {
        var init = emitter.Initialize;
        var update = emitter.Update;
        var render = emitter.Render;
        var deg = MathF.PI / 180.0f;
        var (speedMin, speedMax) = init.Speed.Resolve(values);
        var (lifeMin, lifeMax)   = init.Lifetime.Resolve(values);
        var (sizeMin, sizeMax)   = init.Size.Resolve(values);
        var (rotMin, rotMax)     = init.Rotation.Resolve(values);
        var (angMin, angMax)     = init.AngularVelocity.Resolve(values);
        lifeMin = MathF.Max(0.001f, lifeMin);
        lifeMax = MathF.Max(lifeMin, lifeMax);
        var colorA = init.Color.Resolve(values);
        var colorB = init.Color2 is { } c2 ? c2.Resolve(values) : colorA;
        if (render.Intensity != 1.0f)   // v5.4 VX4 : 明るさ (HDR)。a はそのまま
        {
            colorA = new Vector4(colorA.X * render.Intensity, colorA.Y * render.Intensity, colorA.Z * render.Intensity, colorA.W);
            colorB = new Vector4(colorB.X * render.Intensity, colorB.Y * render.Intensity, colorB.Z * render.Intensity, colorB.W);
        }
        var direction = Vector3.Transform(init.Direction, instance.Rotation);
        direction = direction.LengthSquared() > 1e-12f ? Vector3.Normalize(direction) : Vector3.UnitY;

        uint flags = 0;
        if (update.Collision != VfxCollisionMode.None) flags |= 1u;
        if (update.NoiseStrength != 0.0f) flags |= 2u;
        if (update.Turbulence > 0.0f) flags |= 4u;
        if (render.Blend != VfxBlend.Additive && render.Type == VfxRenderType.Sprite) flags |= 8u;   // v5.3 : 並べ替えるのは四角だけ (Opaque の四角は Alpha と同じ)
        if (instance.PreviewView != 0)
        {
            // v5.2 : プレビューの粒 (その窓だけ / 床で当たる) と、粒の時間の速さ (上 16bit の half)
            var scale = (Half)Math.Clamp(instance.Hold ? 0.0f : instance.ParticleScale, 0.0f, 60000.0f);
            flags |= NativeMethods.VfxEmitterPreview | NativeMethods.VfxEmitterTimeScale | ((uint)BitConverter.HalfToUInt16Bits(scale) << 16);
        }
        else
        {
            if (instance.Hold || instance.CullFrozen) flags |= NativeMethods.VfxEmitterTimeScale;   // v5.7 VX7 / v5.8 VX8 : 粒も止める (速さ 0 = 上 16bit が 0)
            if (instance.CullHidden) flags |= NativeMethods.VfxEmitterHidden;   // v5.8 VX8 : 描かない
            if (instance.CullKill)   flags |= NativeMethods.VfxEmitterKill;     // v5.8 VX8 : 粒を消す
            if (_settings.Culling && instance.Asset!.CullingOrDefault.Bounds == VfxBoundsMode.Auto) flags |= NativeMethods.VfxEmitterBounds;   // v5.8 VX8 : 範囲を測る
        }

        var (size, gradient) = _lutMap.TryGetValue((instance.Asset!, emitterIndex), out var lut) ? lut : (NativeMethods.VfxLutNone, NativeMethods.VfxLutNone);
        var frames = (uint)Math.Max(1, emitter.FrameCount);

        data = new NativeMethods.VfxEmitterData
        {
            Position       = instance.Position,
            SpawnCount     = spawn,
            PrevPosition   = previous,
            Rotation       = instance.Rotation,
            Velocity       = velocity * init.InheritVelocity,
            Seed           = state.Seed,
            SpawnBase      = state.Spawned - spawn,
            Time           = time,
            Flags          = flags,
            RenderBits     = renderBits(emitter, state.Slot),
            Shape          = (uint)init.Shape,
            ShapeRadius    = MathF.Max(0.0f, init.Radius),
            ShapeAngle     = Math.Clamp(init.Angle, 0.0f, 89.0f) * deg,
            ShapeThickness = init.Thickness,
            ShapeSize      = init.Shape == VfxShape.Line ? new Vector3(MathF.Max(0.0f, init.Length), 0.0f, 0.0f) : Vector3.Max(init.BoxSize, Vector3.Zero),
            LifeMin        = lifeMin,
            Direction      = direction,
            LifeMax        = lifeMax,
            ConeAngle      = Math.Clamp(init.Spread, 0.0f, 180.0f) * deg,
            SpeedMin       = speedMin,
            SpeedMax       = speedMax,
            VelocityMode   = (uint)init.VelocityMode,
            SizeMin        = new Vector2(sizeMin, sizeMin * init.AspectRatio),
            SizeMax        = new Vector2(sizeMax, sizeMax * init.AspectRatio),
            ColorA         = packHalf4(colorA),
            ColorB         = packHalf4(colorB),
            RotationMin    = rotMin * deg,
            RotationMax    = rotMax * deg,
            AngularMin     = angMin * deg,
            AngularMax     = angMax * deg,
            Gravity        = update.Gravity.Resolve(values),
            Drag           = MathF.Max(0.0f, update.Drag),
            NoiseStrength  = update.NoiseStrength,
            NoiseFrequency = MathF.Max(0.0f, update.NoiseFrequency),
            NoiseScroll    = update.NoiseScroll,
            Turbulence     = MathF.Max(0.0f, update.Turbulence),
            SizeCurve      = size,
            ColorGradient  = gradient,
            FlipbookFrames = frames,
            FlipbookRate   = MathF.Max(0.0f, render.FlipbookRate),
            FlipbookMode   = (uint)render.FlipbookMode | (render.RandomStartFrame ? 0x100u : 0u),
            Restitution    = Math.Clamp(update.Restitution, 0.0f, 1.0f),
            CollisionMode  = (uint)update.Collision,
            StretchScale   = render.Facing == VfxFacing.Velocity ? MathF.Max(0.0f, render.StretchScale) : 0.0f,
            RenderType     = (uint)render.Type,
            RenderExtra    = lodExtra(renderExtra(render), instance) | customExtra(emitter, state.Slot, values),   // v5.4 VX4 / v5.5 VX5 / v5.8 VX8 : LOD の Unlit
            // v5.6 VX6 : 当たり (Collide が無ければ深度だけ・摩擦 0.1 = v5.5 と同じ) / 力
            Friction            = update.Collide?.Friction ?? 0.1f,
            CollideFlags        = (uint)(update.Collide?.With ?? VfxCollideWith.Depth),
            CollideRadius       = update.Collide?.Radius ?? 0.02f,
            ForceFieldScale     = update.Forces?.ForceFields ?? 1.0f,
            VectorField         = vectorFieldOf(update.Forces?.VectorField),
            VectorFieldStrength = update.Forces?.VectorFieldStrength ?? 0.0f,
            VectorFieldScale    = update.Forces?.VectorFieldScale ?? 4.0f,
            ConformStrength     = update.Forces?.ConformToSdf ?? 0.0f,
        };

        // v5.3 VX3 : ビーム : ShapeSize = 終わりの点 (エミッターの回転の前のずれ)、ShapeAngle = 分割の数、ShapeRadius = 揺れ
        if (init.Shape == VfxShape.Beam)
        {
            var end = init.BeamEnd.Resolve(values);
            if (init.BeamSpace == VfxBeamSpace.World)
                end = Vector3.Transform(end - instance.Position, Quaternion.Inverse(instance.Rotation));
            data.ShapeSize   = end;
            data.ShapeAngle  = init.BeamSegments;
            data.ShapeRadius = MathF.Max(0.0f, init.BeamJitter);
        }

        // v5.3 VX3 : Ribbon のリング (大きさが変わったら取り直す)
        var slot = state.Slot;
        if (render.Type == VfxRenderType.Ribbon)
        {
            var shift = ribbonShift(emitter, values);
            if (_ringShift[slot] != shift)
            {
                freeRing(slot);
                if (!allocateRing(slot, shift) && !_ribbonWarned)
                {
                    Console.WriteLine($"[VFX] Too many ribbon points. Only {NativeMethods.MaxVfxRibbonSlots} are used (some ribbons are not drawn).");
                    _ribbonWarned = true;
                }
            }
            data.RibbonBase  = (uint)_ringBase[slot];
            data.RibbonShift = _ringShift[slot];
        }
        else freeRing(slot);
        if (render.Type != VfxRenderType.Mesh) _slotMesh[slot] = -1;
    }

    // ---------------------------------------------------------------------
    // v5.3 VX3 : Ribbon のリング
    //   点の数 = 1 秒に出す数 (PerDistance は 15 m/s で動くとして) × 寿命の最大 × 1.25 + Bursts。2 の累乗 (16〜4096) に切り上げ
    //   リングは容量の倍数の場所に置く (シェーダーが次 / 前の点の場所を 先頭 | ((i ± 1) & (容量 - 1)) で求める)
    // ---------------------------------------------------------------------
    private static byte ribbonShift(VfxEmitter emitter, VfxParameterValues values)
    {
        int points;
        if (emitter.Render.RibbonMaxPoints > 0) points = emitter.Render.RibbonMaxPoints;
        else
        {
            var (_, rateMax) = emitter.Spawn.Rate.Resolve(values);
            var (_, pdMax)   = emitter.Spawn.PerDistance.Resolve(values);
            var (_, lifeMax) = emitter.Initialize.Lifetime.Resolve(values);
            var burst = 0.0f;
            foreach (var b in emitter.Spawn.Bursts) burst += MathF.Max(0.0f, b.Count.Resolve(values).Max);
            var perSecond = MathF.Max(0.0f, rateMax) + MathF.Max(0.0f, pdMax) * 15.0f;
            double n = perSecond * MathF.Max(0.001f, lifeMax) * 1.25 + burst + 2.0;
            if (emitter.Initialize.Shape == VfxShape.Beam) n *= emitter.Initialize.BeamSegments + 1;
            points = (int)Math.Clamp(n, 16.0, 4096.0);
        }
        byte shift = 4;
        while ((1 << shift) < points && shift < 12) shift++;
        return shift;
    }

    private bool allocateRing(int slot, byte shift)
    {
        var blocks = (1 << shift) / RibbonBlock;
        for (int b = 0; b + blocks <= _ribbonBlocks.Length; b += blocks)
        {
            var free = true;
            for (int k = 0; k < blocks && free; k++) free = !_ribbonBlocks[b + k];
            if (!free) continue;
            for (int k = 0; k < blocks; k++) _ribbonBlocks[b + k] = true;
            _ringBase[slot]  = b * RibbonBlock;
            _ringShift[slot] = shift;
            return true;
        }
        _ringBase[slot]  = 0;
        _ringShift[slot] = 0;
        return false;
    }

    private void freeRing(int slot)
    {
        var shift = _ringShift[slot];
        if (shift == 0) return;
        var first = _ringBase[slot] / RibbonBlock;
        var blocks = (1 << shift) / RibbonBlock;
        for (int k = 0; k < blocks && first + k < _ribbonBlocks.Length; k++) _ribbonBlocks[first + k] = false;
        _ringShift[slot] = 0;
        _ringBase[slot]  = 0;
    }

    // ---------------------------------------------------------------------
    // v5.3 VX3 : Mesh の表 (4 種類まで。他のスロットが使っていない番号を使い回す)
    // ---------------------------------------------------------------------
    private int meshIndex(int slot, VfxRender render)
    {
        var path = render.Mesh;
        for (int i = 0; i < _meshPaths.Length; i++)
        {
            if (_meshPaths[i] != null && _meshSubIdx[i] == render.SubMesh && string.Equals(_meshPaths[i], path, StringComparison.OrdinalIgnoreCase))
            {
                if (slot >= 0) _slotMesh[slot] = (sbyte)i;
                return i;
            }
        }
        var index = -1;
        for (int i = 0; i < _meshPaths.Length && index < 0; i++)
            if (_meshPaths[i] == null || !meshUsedByOther(i, slot)) index = i;
        if (index < 0)
        {
            if (!_meshWarned) Console.WriteLine($"[VFX] Too many mesh types. Only {NativeMethods.MaxVfxMeshes} meshes can be used at the same time.");
            _meshWarned = true;
            return 0;
        }
        _meshPaths[index]  = path;
        _meshSubIdx[index] = render.SubMesh;
        _meshModels[index] = NativeMethods.InvalidHandle;
        _meshSubs[index]   = 0;
        try
        {
            var model = _assets.LoadModel(path);
            if (model.IsValid)
            {
                _meshModels[index] = model.Handle;
                _meshSubs[index]   = (uint)Math.Clamp(render.SubMesh, 0, Math.Max(0, model.SubMeshCount - 1));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[VFX] Failed to load the mesh {path} : {ex.Message}");
        }
        if (slot >= 0) _slotMesh[slot] = (sbyte)index;
        return index;
    }

    private bool meshUsedByOther(int index, int slot)
    {
        for (int s = 0; s < _slotCount; s++)
            if (s != slot && _states[s] != SlotState.Free && _slotMesh[s] == index) return true;
        return false;
    }

    private void sendMeshes()
    {
        var any = false;
        for (int s = 0; s < _slotCount && !any; s++) any = _states[s] != SlotState.Free && _slotMesh[s] >= 0;
        if (!any)
        {
            if (_meshesSent) NativeMethods.Renderer_SetVfxMeshes(null, null, 0);
            _meshesSent = false;
            return;
        }
        fixed (uint* models = _meshModels)
        fixed (uint* subs = _meshSubs)
        {
            NativeMethods.Renderer_SetVfxMeshes(models, subs, (uint)NativeMethods.MaxVfxMeshes);
        }
        _meshesSent = true;
    }

    // vfxDraw.shader の RenderBits
    //   v5.3 VX3 : Ribbon は 12bit = UV を繰り返す / 13〜21bit = 繰り返す点の数 / 22〜23bit = 帯の横の向き (列 / 行 / コマを混ぜる は使わない)
    //              Mesh は 12bit = 不透明 / 13〜14bit = メッシュの番号 / 15bit = 光を当てない / 22〜23bit = 向き
    private uint renderBits(VfxEmitter emitter, int slot)
    {
        var render = emitter.Render;
        uint texture = TextureNone;
        if (!string.IsNullOrEmpty(render.Texture))
        {
            // 画像のパス → 番号 は覚えておく (毎フレームのパスの解決が重い。作り直し / 返した時は読み直す)
            if (_textureGeneration != _assets.SpriteTextureGeneration) { _textures.Clear(); _textureGeneration = _assets.SpriteTextureGeneration; }
            if (!_textures.TryGetValue(render.Texture, out texture))
            {
                var t = _assets.LoadSpriteTexture(render.Texture);
                texture = t.IsValid && t.Texture < TextureNone ? t.Texture : TextureNone;
                _textures[render.Texture] = texture;
            }
        }
        var soft = (uint)Math.Clamp((int)MathF.Round(render.SoftDistance * 10.0f), 0, 15);
        if (render.Type == VfxRenderType.Ribbon)
        {
            return texture
                 | (render.RibbonUV == VfxRibbonUV.Repeat ? 1u << 12 : 0u)
                 | ((uint)Math.Clamp(render.RibbonTilePoints, 1, 511) << 13)
                 | (((uint)render.RibbonFacing & 3u) << 22)
                 | (render.Blend == VfxBlend.Additive ? 1u << 24 : 0u)
                 | (((uint)render.Shape & 3u) << 26)
                 | (soft << 28);
        }
        if (render.Type == VfxRenderType.Mesh)
        {
            var mesh = (uint)meshIndex(slot, render);
            return texture
                 | (render.Blend == VfxBlend.Opaque ? 1u << 12 : 0u)
                 | ((mesh & 3u) << 13)
                 | (render.Unlit ? 1u << 15 : 0u)
                 | (((uint)render.MeshOrientation & 3u) << 22)
                 | (render.Blend == VfxBlend.Additive ? 1u << 24 : 0u);
        }
        return texture
             | ((uint)(Math.Clamp(render.Columns, 1, 32) - 1) << 12)
             | ((uint)(Math.Clamp(render.Rows, 1, 32) - 1) << 17)
             | (((uint)render.Facing & 3u) << 22)
             | (render.Blend == VfxBlend.Additive ? 1u << 24 : 0u)
             | (render.FrameBlend ? 1u << 25 : 0u)
             | (((uint)render.Shape & 3u) << 26)
             | (soft << 28);
    }

    // ---------------------------------------------------------------------
    // v5.4 VX4 : 光 / 歪み / 自分のシェーダー (vfxDraw.shader の Extra)
    //   0〜1bit : 0 光なし / 1 光 / 2 歪み / 3 自分のシェーダー
    //   光 : 2〜13bit 法線マップ / 14〜15bit 裏の光 (× 1/3)。歪み : 2〜15bit 強さ × 1024。自分の : 2〜5bit スロット
    // ---------------------------------------------------------------------
    private uint renderExtra(VfxRender render)
    {
        if (render.Type != VfxRenderType.Mesh)
        {
            if (render.Blend == VfxBlend.Distortion)
                return 2u | ((uint)Math.Clamp((int)MathF.Round(render.DistortionStrength * 1024.0f), 0, 0x3FFF) << 2);
            if (!string.IsNullOrEmpty(render.Shader))
            {
                var slot = shaderSlot(render.Shader);
                if (slot >= 0) return 3u | ((uint)slot << 2);
            }
        }
        if (render.Lighting != VfxLighting.Lit || (render.Type == VfxRenderType.Mesh && render.Unlit)) return 0u;
        var normal = string.IsNullOrEmpty(render.NormalMap) ? TextureNone : textureIndex(render.NormalMap);
        var wrap = (uint)Math.Clamp((int)MathF.Round(render.LightWrap * 3.0f), 0, 3);
        return 1u | (normal << 2) | (wrap << 14);
    }

    // 画像のパス → g_Textures の番号 (TextureNone = 無し)。覚えておく (renderBits と同じ表)
    private uint textureIndex(string path)
    {
        if (_textureGeneration != _assets.SpriteTextureGeneration) { _textures.Clear(); _textureGeneration = _assets.SpriteTextureGeneration; }
        if (_textures.TryGetValue(path, out var texture)) return texture;
        var t = _assets.LoadSpriteTexture(path);
        texture = t.IsValid && t.Texture < TextureNone ? t.Texture : TextureNone;
        _textures[path] = texture;
        return texture;
    }

    // 自分のシェーダーのスロット (同じパスは同じスロット。読めない / コンパイルできない物は -1 = 光なしの粒で描く)
    private int shaderSlot(string path)
    {
        for (int i = 0; i < _shaderPaths.Length; i++)
            if (_shaderPaths[i] != null && string.Equals(_shaderPaths[i], path, StringComparison.OrdinalIgnoreCase))
                return _shaderAssets[i] is { IsValid: true } ? i : -1;
        if (_shaderFailed.Contains(path)) return -1;
        ShaderAsset? shader = null;
        try { shader = _assets.LoadShader(path); }
        catch (Exception ex) { Console.WriteLine($"[VFX] Shader not loaded : {path} ({ex.Message})"); }
        if (shader == null) { _shaderFailed.Add(path); return -1; }
        if (!shader.IsValid) Console.WriteLine($"[VFX] Shader has errors : {path}");
        for (int i = 0; i < _shaderPaths.Length; i++)
        {
            if (_shaderPaths[i] != null) continue;
            _shaderPaths[i] = path;
            _shaderAssets[i] = shader;
            return shader.IsValid ? i : -1;
        }
        if (!_shaderWarned) Console.WriteLine($"[VFX] Too many particle shaders. Only {NativeMethods.MaxVfxShaders} are used.");
        _shaderWarned = true;
        _shaderFailed.Add(path);
        return -1;
    }

    // 送るエミッターの Extra から 光 / 歪み の印を決め、使っている自分のシェーダーだけ C++ に置く (使われなくなったスロットは外して空ける)
    private uint sendShaders()
    {
        uint flags = 0;
        Array.Clear(_shaderUsed);
        for (int s = 0; s < _slotCount; s++)
        {
            if (_states[s] == SlotState.Free) continue;
            var extra = _data[s].RenderExtra;
            switch (extra & 3u)
            {
                case 1u: flags |= NativeMethods.VfxDrawLit; break;
                case 2u: flags |= NativeMethods.VfxDrawDistortion; break;
                case 3u: _shaderUsed[(extra >> 2) & 15u] = true; break;
            }
        }
        var used = 0;
        for (int i = 0; i < NativeMethods.MaxVfxShaders; i++)
        {
            var shader = _shaderUsed[i] ? _shaderAssets[i] : null;
            var want = shader is { IsValid: true } ? (shader.Id, shader.Version) : (0u, 0);
            if (want.Item1 != 0) used++;
            else if (!_shaderUsed[i] && _shaderPaths[i] != null) { _shaderPaths[i] = null; _shaderAssets[i] = null; }   // 空ける (次に使う時に読み直す)
            if (_shaderSent[i] == want) continue;
            _shaderSent[i] = want;
            if (want.Item1 == 0) { NativeMethods.Renderer_SetVfxShader((uint)i, 0, null, 0); continue; }
            var data = shader!.Pack(new Dictionary<string, object>(), (p, path) =>
                string.IsNullOrEmpty(path) || path.Equals("white", StringComparison.OrdinalIgnoreCase) || p.Type != ShaderParamType.Texture ? 0u : textureIndexOrWhite(path));
            var count = Math.Min(data.Length / 4, NativeMethods.MaxVfxShaderParams);
            fixed (float* p = data) NativeMethods.Renderer_SetVfxShader((uint)i, shader.Id, p, (uint)count);
        }
        _settings.ShaderSlots      = used;
        _settings.LitActive        = (flags & NativeMethods.VfxDrawLit) != 0;
        _settings.DistortionActive = (flags & NativeMethods.VfxDrawDistortion) != 0;
        return flags;
    }

    // ---------------------------------------------------------------------
    // v5.5 VX5 : 自分のモジュール (VFX のグラフ)
    // ---------------------------------------------------------------------
    private uint customExtra(VfxEmitter emitter, int slot, VfxParameterValues values)
    {
        _slotGraph[slot] = null;
        _slotValues[slot] = null;
        if (emitter.Custom is not { IsUsed: true } custom || _graphFailed.Contains(custom.Graph)) return 0u;
        var graph = _assets.TryLoadVfxGraph(custom.Graph);
        if (graph == null) { _graphFailed.Add(custom.Graph); return 0u; }
        if (slot >= NativeMethods.MaxVfxCustomEmitters)
        {
            if (!_graphWarned) Console.WriteLine($"[VFX] Custom modules work on the first {NativeMethods.MaxVfxCustomEmitters} emitters only.");
            _graphWarned = true;
            return 0u;
        }
        var kernel = graphSlot(graph);
        if (kernel < 0) return 0u;
        _slotGraph[slot] = graph;
        _slotValues[slot] = values;
        return ((uint)(kernel + 1) << 16) | ((uint)slot << 21);
    }

    // グラフ → カーネルのスロット (同じグラフは同じスロット)
    private int graphSlot(VfxGraphAsset graph)
    {
        for (int i = 0; i < _graphSlots.Length; i++) if (ReferenceEquals(_graphSlots[i], graph)) return i;
        for (int i = 0; i < _graphSlots.Length; i++)
        {
            if (_graphSlots[i] != null) continue;
            _graphSlots[i] = graph;
            return i;
        }
        if (!_graphWarned) Console.WriteLine($"[VFX] Too many VFX graphs. Only {NativeMethods.MaxVfxKernels} are used at the same time.");
        _graphWarned = true;
        return -1;
    }

    /// <summary>グラフが今のカーネルを持っているか (テスト / VFX Editor の表示)</summary>
    internal static bool IsGraphRunning(VfxGraphAsset graph) =>
        s_current is { } s && Array.IndexOf(s._graphSlots, graph) is var i && i >= 0 && s._kernelIds[i] != 0 && s._kernelIds[i] == graph.Kernel;

    // カーネル / エミッターごとの値 / 点の表を C++ へ
    private unsafe void sendCustom()
    {
        Array.Clear(_graphUsed);
        var maxSlot = -1;
        for (int s = 0; s < _slotCount; s++)
        {
            if (_states[s] == SlotState.Free || _slotGraph[s] == null) continue;
            var k = (int)((_data[s].RenderExtra >> 16) & 31u) - 1;
            if (k < 0 || k >= _graphUsed.Length || !ReferenceEquals(_graphSlots[k], _slotGraph[s])) continue;
            _graphUsed[k] = true;
            maxSlot = s;
        }
        var attributes = false;
        var kernels = 0;
        for (int k = 0; k < _graphSlots.Length; k++)
        {
            if (!_graphUsed[k]) { _graphSlots[k] = null; _kernelIds[k] = 0; continue; }   // 空ける
            var graph = _graphSlots[k]!;
            _kernelIds[k] = graph.Kernel;
            if (graph.Kernel == 0) continue;
            kernels++;
            if (graph.RunningLayout.AttributeFloats > 0) attributes = true;
        }
        if (maxSlot < 0 && !_customSent)
        {
            _settings.GraphKernels = 0; _settings.GraphAttributes = false;
            return;
        }

        // 点の表 (使うグラフ / そのカーネルの版が変わった時だけ)
        _pointKeyScratch.Clear();
        for (int k = 0; k < _graphSlots.Length; k++)
            if (_graphUsed[k] && _graphSlots[k] is { Kernel: not 0 } g && g.Points.Count > 0) _pointKeyScratch.Add((g, g.KernelVersion));
        if (!_pointKeyScratch.SequenceEqual(_pointKey))
        {
            _pointKey.Clear();
            _pointKey.AddRange(_pointKeyScratch);
            _pointRanges.Clear();
            var all = new List<Vector4>();
            foreach (var (g, _) in _pointKey)
                for (int c = 0; c < g.Points.Count; c++)
                {
                    var take = Math.Min(g.Points[c].Length, NativeMethods.MaxVfxPoints - all.Count);
                    _pointRanges[(g, c)] = (all.Count, take);
                    for (int i = 0; i < take; i++) all.Add(g.Points[c][i]);
                }
            var data = all.ToArray();
            fixed (Vector4* p = data) NativeMethods.Renderer_SetVfxPoints((float*)p, (uint)data.Length);
            _settings.GraphPoints = data.Length;
        }

        // エミッターごとの値 (今のカーネルの並び)。点の表は (場所, 数) を uint のまま入れる
        var vectors = (maxSlot + 1) * NativeMethods.VfxCustomParamsPerEmitter;
        if (_customParams.Length < vectors * 4) _customParams = new float[Math.Max(vectors * 4, _customParams.Length * 2)];
        for (int s = 0; s <= maxSlot; s++)
        {
            if (_states[s] == SlotState.Free || _slotGraph[s] is not { } graph) continue;
            var block = s * NativeMethods.VfxCustomParamsPerEmitter * 4;
            Array.Clear(_customParams, block, NativeMethods.VfxCustomParamsPerEmitter * 4);
            var layout = graph.RunningLayout;
            var values = _slotValues[s];
            foreach (var p in layout.Parameters)
            {
                var v = values != null && values.TryGet(p.Name, out var given) ? given : p.Default;
                _customParams[block + p.Component] = v.X;
                if (p.Size >= 3) { _customParams[block + p.Component + 1] = v.Y; _customParams[block + p.Component + 2] = v.Z; }
                if (p.Size >= 4) _customParams[block + p.Component + 3] = v.W;
            }
            for (int c = 0; c < layout.PointCaches.Count; c++)
            {
                var range = _pointRanges.TryGetValue((graph, c), out var r) ? r : (0, 0);
                var at = block + layout.PointCaches[c].Vector * 4;
                _customParams[at]     = BitConverter.Int32BitsToSingle(range.Item1);
                _customParams[at + 1] = BitConverter.Int32BitsToSingle(range.Item2);
            }
        }
        fixed (uint* k = _kernelIds)
        fixed (float* p = _customParams)
            NativeMethods.Renderer_SetVfxCustom(k, (uint)_kernelIds.Length, p, (uint)Math.Max(0, vectors), attributes ? NativeMethods.VfxCustomAttributes : 0u);
        _customSent = maxSlot >= 0;
        _settings.GraphKernels = kernels;
        _settings.GraphAttributes = attributes;
    }

    private uint textureIndexOrWhite(string path)
    {
        var t = textureIndex(path);
        return t == TextureNone ? 0u : t;
    }

    private static ulong packHalf4(Vector4 c)
    {
        static ulong h(float v) => BitConverter.HalfToUInt16Bits((Half)(float.IsFinite(v) ? Math.Clamp(v, -65000.0f, 65000.0f) : 0.0f));
        return h(c.X) | (h(c.Y) << 16) | (h(c.Z) << 32) | (h(c.W) << 48);
    }

    // この物で変えた値 + 無ければアセットの既定値
    private static VfxParameterValues parameterValues(Instance instance, VisualEffectAsset asset)
    {
        instance.Overrides.Defaults = asset;
        return instance.Overrides;
    }

    // ---------------------------------------------------------------------
    // LUT (曲線は 4 つで 1 行、グラデーションは 1 つで 1 行)
    // ---------------------------------------------------------------------
    private void updateLut()
    {
        _lutKeyScratch.Clear();
        for (int slot = 0; slot < _slotCount; slot++)
        {
            var asset = _slotAssets[slot];
            if (_states[slot] == SlotState.Free || asset == null) continue;
            var key = (asset, asset.ChangeCount);
            if (!_lutKeyScratch.Contains(key)) _lutKeyScratch.Add(key);
        }
        if (!sameKey(_lutKeyScratch, _lutKey))
        {
            _lutKey.Clear();
            _lutKey.AddRange(_lutKeyScratch);
            rebuildLut();
        }
        // 止めた物のスロットも、今の LUT の番号に合わせる
        for (int slot = 0; slot < _slotCount; slot++)
        {
            var asset = _slotAssets[slot];
            if (_states[slot] == SlotState.Free || asset == null) continue;
            var (size, gradient) = _lutMap.TryGetValue((asset, _slotEmitters[slot]), out var lut) ? lut : (NativeMethods.VfxLutNone, NativeMethods.VfxLutNone);
            _data[slot].SizeCurve = size;
            _data[slot].ColorGradient = gradient;
        }
    }

    private static bool sameKey(List<(VisualEffectAsset, int)> a, List<(VisualEffectAsset, int)> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var k in a) if (!b.Contains(k)) return false;
        return true;
    }

    private void rebuildLut()
    {
        _lutMap.Clear();
        int curves = 0, gradients = 0;
        foreach (var (asset, _) in _lutKey)
            foreach (var e in asset.Emitters)
            {
                if (e.Update.SizeOverLife != null) curves++;
                if (e.Update.ColorOverLife != null) gradients++;
            }
        var rows = gradients + (curves + 3) / 4;
        const int samples = NativeMethods.VfxLutSamples;
        var needed = rows * samples * 4;
        if (_lut.Length < needed) _lut = new float[needed];
        int gradientRow = 0, curveIndex = 0;
        var curveBase = gradients;
        foreach (var (asset, _) in _lutKey)
        {
            for (int i = 0; i < asset.Emitters.Count; i++)
            {
                var e = asset.Emitters[i];
                uint size = NativeMethods.VfxLutNone, gradient = NativeMethods.VfxLutNone;
                if (e.Update.ColorOverLife is { } g)
                {
                    g.Bake(_lut.AsSpan(gradientRow * samples * 4, samples * 4));
                    gradient = (uint)gradientRow++;
                }
                if (e.Update.SizeOverLife is { } c)
                {
                    var row = curveBase + curveIndex / 4;
                    var channel = curveIndex % 4;
                    c.Bake(_lut.AsSpan(row * samples * 4 + channel), 4);
                    size = (uint)(row * 4 + channel);
                    curveIndex++;
                }
                _lutMap[(asset, i)] = (size, gradient);
            }
        }
        fixed (float* p = _lut) NativeMethods.Renderer_SetVfxLut(p, (uint)rows);
    }

    // ---------------------------------------------------------------------
    // スロット
    // ---------------------------------------------------------------------
    private int allocateSlot()
    {
        int slot;
        if (_freeSlots.Count > 0) { slot = _freeSlots.Min; _freeSlots.Remove(slot); }
        else if (_slotCount < NativeMethods.MaxVfxEmitters) slot = _slotCount;
        else return -1;
        _slotCount = Math.Max(_slotCount, slot + 1);
        _states[slot] = SlotState.Active;
        _activeSlots++;
        return slot;
    }

    private void retireSlot(EmitterState state, VisualEffectAsset? asset)
    {
        var slot = state.Slot;
        state.Slot = -1;
        if (slot < 0 || slot >= _states.Length || _states[slot] != SlotState.Active) return;
        _states[slot] = SlotState.Retiring;
        _retireTimers[slot] = MathF.Max(0.001f, _data[slot].LifeMax) + RetireMargin;
        _data[slot].SpawnCount = 0;   // 新しく出さない (動かし方はそのまま = 出た物はそのまま動く)
        // v5.8 VX8 : 画面の外で止めていた / 消していた物も、寿命まで動いて消える様に戻す (止めたままスロットを返すと、次の持ち主の粒になる)
        if ((_data[slot].Flags & NativeMethods.VfxEmitterPreview) == 0)
            _data[slot].Flags &= 0xFFFFu & ~(NativeMethods.VfxEmitterTimeScale | NativeMethods.VfxEmitterHidden | NativeMethods.VfxEmitterKill);
        // v5.7 VX7 : 子のエミッターへのイベントは止める (子のスロットは別のエフェクトに使い回されるかもしれない)。CPU へのイベントは残す
        _data[slot].EventLink0 = _data[slot].EventLink1 = _data[slot].EventLink2 = _data[slot].EventLink3 = 0;
        if ((_data[slot].Flags & NativeMethods.VfxEmitterPreview) != 0)
        {
            // v5.2 : プレビューの粒はすぐ消す (一時停止のまま残ると、スロットを使い回した時にシーンに出てしまう)。時間を 1000 倍に
            _data[slot].Flags = (_data[slot].Flags & 0xFFFFu) | NativeMethods.VfxEmitterTimeScale | ((uint)BitConverter.HalfToUInt16Bits((Half)1000.0f) << 16);
        }
        _activeSlots--;
    }

    private void releaseEmitters(Instance instance)
    {
        forgetEvents(instance);   // v5.7 VX7
        foreach (var e in instance.Emitters) retireSlot(e, instance.Asset);
        instance.Emitters = Array.Empty<EmitterState>();
    }

    private void retireInstance(Instance instance)
    {
        instance.Removed = true;
        instance.Playing = false;
        releaseEmitters(instance);
    }

    private void reseed(Instance instance)
    {
        for (int i = 0; i < instance.Emitters.Length; i++)
            instance.Emitters[i].Seed = hash(instance.PlaySeed ^ hash((uint)(i + 1) * 0x9E3779B9u));
    }

    private uint nextSeed()
    {
        _seedCounter = _seedCounter * 1664525u + 1013904223u;
        return hash(_seedCounter) | 1u;
    }

    private static uint hash(uint v)
    {
        var state = v * 747796405u + 2891336453u;
        var word  = ((state >> (int)((state >> 28) + 4u)) ^ state) * 277803737u;
        return (word >> 22) ^ word;
    }
}
