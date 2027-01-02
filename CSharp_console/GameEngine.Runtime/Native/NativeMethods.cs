using System.Numerics;
using System.Runtime.InteropServices;

namespace GameEngine.Native;

// ==========================================================================
// Renderer.dll (C++) の関数の宣言
//   C# から呼ぶ C++ の入口はここだけ (C++ 側は Renderer/Source/rendererDll.cpp)
//   - モデル・描画オブジェクトはハンドル (uint) でやり取りする。ポインタは受け取らない
//   - 1 フレームに何度も使う操作は配列でまとめて渡す (P/Invoke は 1 回 数十 ns かかるため)
//   - 構造体は blittable (int / float / IntPtr だけ) にして、コピー無しで渡す
//   エンジンの利用者は直接使わない (Engine / AssetManager / System 経由で使う)
// ==========================================================================
internal static unsafe class NativeMethods
{
    private const string Dll = "Renderer.dll";

    // C++ の Renderer::INVALID_HANDLE と同じ
    public const uint InvalidHandle = 0xFFFFFFFFu;

    // C++ の WindowInfo と同じ並び
    [StructLayout(LayoutKind.Sequential)]
    public struct WindowDesc
    {
        public IntPtr HWnd;
        public uint   Width;
        public uint   Height;
        public uint   EnableVSync;
    }

    // C++ の RHI::InitializeResult と同じ並び (1 = 成功)
    [StructLayout(LayoutKind.Sequential)]
    public struct InitializeResult
    {
        public int Device;
        public int CommandContext;
        public int Buffer;
        public int Texture;
        public int Pipeline;

        public readonly bool AllSucceeded =>
            Device == 1 && CommandContext == 1 && Buffer == 1 && Texture == 1 && Pipeline == 1;
    }

    // C++ の Renderer::CameraDesc と同じ並び (float ×12 + uint)。左手系 (+Z が奥)
    [StructLayout(LayoutKind.Sequential)]
    public struct CameraDesc : IEquatable<CameraDesc>
    {
        public Vector3 Position;
        public Vector3 Forward;
        public Vector3 Up;
        public float   FieldOfViewY;   // ラジアン
        public float   NearZ;
        public float   FarZ;
        public uint    Orthographic;
        public float   Aspect;        // v1.5 : 幅 / 高さ (0 = 画面の比)
        public uint    CullingMask;   // v1.5 : 写すレイヤーのビット (0 / 0xFFFFFFFF = 全部)

        public readonly bool Equals(CameraDesc o) =>
            Position == o.Position && Forward == o.Forward && Up == o.Up &&
            FieldOfViewY == o.FieldOfViewY && NearZ == o.NearZ && FarZ == o.FarZ && Orthographic == o.Orthographic &&
            Aspect == o.Aspect && CullingMask == o.CullingMask;
        public override readonly bool Equals(object? obj) => obj is CameraDesc o && Equals(o);
        public override readonly int GetHashCode() => HashCode.Combine(Position, Forward, Up, FieldOfViewY, NearZ, FarZ, Orthographic, HashCode.Combine(Aspect, CullingMask));
    }

    // ---------- 描画パス (C++ の RHI::RenderTargetDesc / RenderCommand と同じ並び) ----------
    public const int MaxPassColorTargets = 4;
    public const int MaxPassInputs       = 8;
    public const int MaxPassParams       = 8;

    [StructLayout(LayoutKind.Sequential)]
    public struct RenderTargetDesc
    {
        public uint    Format;       // RenderTextureFormat
        public float   Scale;        // 画面に対する倍率 (0 なら Width / Height)
        public uint    Width;
        public uint    Height;
        public Vector4 ClearColor;
        public uint    SampleCount;  // MSAA のサンプル数 (1 / 2 / 4 / 8)
        public uint    ArraySize;    // 配列の枚数 (Depth32 だけ。カスケードのシャドーマップ)
    }

    // 120byte (C++ 側は static_assert で確かめている)
    [StructLayout(LayoutKind.Sequential)]
    public struct RenderCommand
    {
        public uint         Type;          // RHI::RenderCommandType
        public uint         ColorCount;
        public fixed uint   Colors[MaxPassColorTargets];
        public uint         Depth;
        public uint         Arg0;
        public uint         Arg1;
        public Vector4      ClearColor;
        public float        ClearDepth;
        public fixed uint   Inputs[MaxPassInputs];
        public fixed float  Params[MaxPassParams];
    }

    // C++ の RHI::LightData と同じ並び (80byte。v2.2 で 48byte から増やした)
    [StructLayout(LayoutKind.Sequential)]
    public struct LightData
    {
        public Vector3 Position;
        public float   Range;
        public Vector3 Direction;
        public uint    Type;        // 0 : 平行光源 / 1 : 点光源 / 2 : スポットライト (v2.2)
        public Vector3 Color;
        public float   Intensity;
        // ---------- v2.2 ----------
        public float   SpotScale;        // 1 / (cos(内側) - cos(外側))
        public float   SpotOffset;       // -cos(外側) × SpotScale
        public float   SourceRadius;
        public float   FalloffExponent;  // 0 : 距離の 2 乗で弱くなる
        public uint    ShadowIndex;      // 影のシャドーマップの枚の番号 (NoShadow = 無し)
        public float   ShadowNear;
        public float   ShadowBias;
        public float   ShadowTan;
    }
    public const uint NoShadow = 0xFFFFFFFFu;            // C++ の RHI::LIGHT_NO_SHADOW
    public const int  MaxLocalShadowSlices = 24;          // C++ の RHI::MAX_LOCAL_SHADOW_SLICES
    public const int  LocalShadowViewBegin = 1 + 4;       // C++ の RHI::LOCAL_SHADOW_VIEW_BEGIN (カメラ + カスケード 4 段)

    // C++ の RHI::LightingSettings と同じ並び (32byte。v2.2 で 16byte から増やした)
    [StructLayout(LayoutKind.Sequential)]
    public struct LightingSettings
    {
        public uint    Model;       // LightingModel
        public Vector3 Ambient;
        public uint    Flags;       // v2.2 : 1 = クラスター
        public uint    Padding0, Padding1, Padding2;
    }

    // C++ の RHI::ShadowSettings と同じ並び (64byte。以前は 48byte。その前は 32byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct ShadowSettings
    {
        public uint  Enabled;
        public uint  LightIndex;     // SetLights で送ったライトの番号
        public uint  ShadowMap;      // Depth32 のレンダーターゲット
        public uint  CascadeCount;
        public float Distance;
        public float NormalBias;
        public float Softness;
        public float SplitLambda;
        public float CascadeBlend;
        public uint  Flags;          // 1 : 全カスケードを囲む箱で 1 回だけカリング / 2 : 段ごとに色を付ける
        public uint  FrozenMask;     // このフレームは描き直さないカスケード (ビット)
        // ---------- v2.2 : 点光源 / スポットライトの影 (以前はここが Padding) ----------
        public uint  LocalShadowMap;   // Depth32 の配列 (InvalidHandle なら無し)
        public float LocalSoftness;
        public uint  LocalSliceCount;  // 使う枚数
        // ---------- ST3 (v7.7) : 影の LOD (以前はここが Padding) ----------
        public float MinCasterTexels;  // 包み球の直径がこの texel 数より小さい物は LodFromCascade からの段に描かない (0 = 省かない)
        public uint  LodFromCascade;   // この番号のカスケードから影だけの粗い形を使う (点光源 / スポットはいつも)

        // 値の比較 (Equals は object を受け取るので箱詰めが起きる。毎フレーム比べるので自分で比べる)
        public readonly bool SameAs(in ShadowSettings o) =>
            Enabled == o.Enabled && LightIndex == o.LightIndex && ShadowMap == o.ShadowMap && CascadeCount == o.CascadeCount &&
            Distance == o.Distance && NormalBias == o.NormalBias && Softness == o.Softness && SplitLambda == o.SplitLambda &&
            CascadeBlend == o.CascadeBlend && Flags == o.Flags && FrozenMask == o.FrozenMask &&
            LocalShadowMap == o.LocalShadowMap && LocalSoftness == o.LocalSoftness && LocalSliceCount == o.LocalSliceCount &&
            MinCasterTexels == o.MinCasterTexels && LodFromCascade == o.LodFromCascade;
    }

    // C++ の RHI::DebugLineVertex と同じ並び (16byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct DebugLineVertex
    {
        public Vector3 Position;
        public uint    Color;   // R8G8B8A8
    }

    // ---------- GPU パーティクル (C++ の RHI::ParticleEmitterData / ParticleFrameSettings / ParticleStats と同じ並び) ----------
    public const int MaxParticleEmitters = 1024;      // C++ の RHI::MAX_PARTICLE_EMITTERS
    public const int MaxParticleCapacity = 1 << 21;   // C++ の RHI::MAX_PARTICLE_CAPACITY

    // 160byte
    [StructLayout(LayoutKind.Sequential)]
    public struct ParticleEmitterData
    {
        public Vector3 Position;
        public uint    SpawnCount;      // このフレームに出す数
        public Vector3 PrevPosition;    // 前のフレームの位置 (この間に散らして出す)
        public uint    SpawnOffset;     // C++ が書く
        public Vector3 Direction;       // 出す向き (正規化済み)
        public float   ConeAngle;       // ラジアン (円錐の半角)
        public float   SpeedMin;
        public float   SpeedMax;
        public float   LifeMin;
        public float   LifeMax;
        public Vector3 Gravity;
        public float   Drag;
        public Vector4 ColorStart;
        public Vector4 ColorEnd;
        public float   SizeStart;
        public float   SizeEnd;
        public uint    Shape;           // 下位 8bit : ParticleShape / 8〜15bit : ParticleSprite
        public float   ShapeRadius;
        public uint    Flags;           // 1 : 加算 / 2 : 衝突 / 4 : 速度で伸ばす
        public float   Restitution;
        public float   AngularSpeed;    // ラジアン / 秒
        public uint    Seed;
        public float   Turbulence;
        public float   StretchScale;
        public Vector2 Padding;
    }

    // 32byte
    [StructLayout(LayoutKind.Sequential)]
    public struct ParticleFrameSettings
    {
        public float DeltaTime;
        public uint  Flags;               // 1 : 衝突 / 2 : ソート
        public float CollisionThickness;
        public float SoftDistance;
        public float Time;
        public uint  Padding0;
        public uint  Padding1;
        public uint  Padding2;
    }

    // 36byte (以前は 32byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct ParticleStats
    {
        public uint  Capacity;
        public uint  Alive;
        public uint  Free;
        public uint  Emitters;
        public float UpdateMs;
        public float SortMs;
        public float DrawMs;
        public uint  Valid;
        public uint  Visible;    // 画面に映った数 (描いた数)
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetParticleCapacity(uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetParticleEmitters(ParticleEmitterData* emitters, uint count, ref ParticleFrameSettings settings);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_GetParticleStats(out ParticleStats stats);

    // ---------- v5.1 VX1 : VFX (VisualEffect。C++ の RHI::VfxEmitterData / VfxFrameSettings / VfxStats と同じ並び) ----------
    public const int  MaxVfxEmitters = 4096;      // C++ の RHI::MAX_VFX_EMITTERS
    public const int  MaxVfxCapacity = 1 << 21;   // C++ の RHI::MAX_VFX_CAPACITY
    public const int  VfxLutSamples  = 128;       // C++ の RHI::VFX_LUT_SAMPLES (LUT の 1 行の点の数)
    public const uint VfxLutNone     = 0xFFFFFFFFu;

    // 352byte (vfxSim.shader の struct Emitter。v5.3 で 256 → 272、v5.6 で 272 → 304、v5.7 で 304 → 352)
    [StructLayout(LayoutKind.Sequential)]
    public struct VfxEmitterData
    {
        public Vector3    Position;
        public uint       SpawnCount;
        public Vector3    PrevPosition;
        public uint       SpawnOffset;      // C++ が書く
        public Quaternion Rotation;
        public Vector3    Velocity;         // エミッターの速度 × 受け継ぐ割合
        public uint       Seed;
        public uint       SpawnBase;        // これまでに出した数
        public float      Time;             // エフェクトの時間 (秒)
        public uint       Flags;            // 1 : 衝突 / 2 : カールノイズ / 4 : 揺れ / 8 : 半透明 (ソートが要る)
        public uint       RenderBits;       // vfxDraw.shader の RenderBits
        public uint       Shape;
        public float      ShapeRadius;
        public float      ShapeAngle;
        public float      ShapeThickness;
        public Vector3    ShapeSize;
        public float      LifeMin;
        public Vector3    Direction;
        public float      LifeMax;
        public float      ConeAngle;
        public float      SpeedMin;
        public float      SpeedMax;
        public uint       VelocityMode;
        public Vector2    SizeMin;
        public Vector2    SizeMax;
        public ulong      ColorA;           // half4 (線形)
        public ulong      ColorB;
        public float      RotationMin;
        public float      RotationMax;
        public float      AngularMin;
        public float      AngularMax;
        public Vector3    Gravity;
        public float      Drag;
        public float      NoiseStrength;
        public float      NoiseFrequency;
        public float      NoiseScroll;
        public float      Turbulence;
        public uint       SizeCurve;        // LUT の行 × 4 + チャンネル (VfxLutNone = 変えない)
        public uint       ColorGradient;    // LUT の行
        public uint       FlipbookFrames;
        public float      FlipbookRate;
        public uint       FlipbookMode;
        public float      Restitution;
        public uint       CollisionMode;
        public float      StretchScale;
        // v5.3 VX3 : 描き方
        public uint       RenderType;       // 0 Sprite / 1 Ribbon / 2 Mesh
        public uint       RibbonBase;       // Ribbon のリングの先頭 (容量の倍数)
        public uint       RibbonShift;      // log2 (リングの容量)。0 = リング無し
        public uint       RenderExtra;
        // v5.6 VX6 : 当たり / 力の場 / ベクトル場 / SDF へ引き寄せる
        public float      Friction;         // 当たった時の面に沿う速さを (1 - Friction) 倍 (今までは 0.1)
        public uint       CollideFlags;     // VfxCollideDepth / Colliders / Sdf
        public float      CollideRadius;    // 粒の半径 (m。形 / SDF に当てる時)
        public float      ForceFieldScale;  // VfxForceField の強さの倍率 (0 = 受けない)
        public uint       VectorField;      // 体積の番号 + 1 (0 = 無し)
        public float      VectorFieldStrength;
        public float      VectorFieldScale; // 1 つ分の大きさ (m)
        public float      ConformStrength;  // SDF の面へ引き寄せる強さ (0 = しない)
        // v5.7 VX7 : イベント (子のエミッター 4 つまで / CPU へ送る物)
        public uint       EventLink0, EventLink1, EventLink2, EventLink3;   // 0〜15bit = 子のスロット + 1 / 16〜17bit = 種類 / 24〜31bit = 数 - 1
        public Vector4    EventInherit;     // 子の粒が受け継ぐ親の粒の速さの割合 (リングごと)
        public uint       EventNotify;      // CPU へ送るイベント (1 << 種類)
        public uint       EventId;          // CPU のイベントの持ち主 (VisualEffectSystem が決める)
        public uint       EventPadding0, EventPadding1;
    }

    // v5.7 VX7 : 粒のイベント (C++ の RHI::VfxEventKind / MAX_VFX_*)
    public const uint VfxEmitterSeek      = 64;      // Seek の刻みで動かすエミッター
    public const uint VfxEmitterKill      = 128;     // 粒をすぐ消す (Seek で前の粒を消す。イベントは起きない)
    public const int  MaxVfxEvents        = 16384;
    public const int  MaxVfxCpuEvents     = 1024;
    public const int  MaxVfxEventSpawn    = 256;
    public const int  MaxVfxEventLinks    = 4;     // 1 つのエミッターの子のエミッター (EventLink0〜3)
    public const int  MaxVfxSeekSteps     = 600;
    public const int  MaxVfxSeekEntries   = 9600;

    // 32byte (C++ の RHI::VfxEventRecord)
    [StructLayout(LayoutKind.Sequential)]
    public struct VfxEventRecord
    {
        public Vector3 Position;
        public uint    Kind;        // 0 生まれた / 1 死んだ / 2 当たった
        public Vector3 Velocity;
        public uint    EventId;
    }

    // 32byte (C++ の RHI::VfxEventStats)
    [StructLayout(LayoutKind.Sequential)]
    public struct VfxEventStats
    {
        public uint Events;
        public uint Dropped;
        public uint CpuEvents;
        public uint ChildSpawned;
        public uint Frame;
        public uint Valid;
        public uint SeekSteps;
        public uint Padding;
    }

    /// <summary>v5.7 VX7 : Seek の刻み (次のフレームの更新の前に回す。steps = [刻み][slotCount]、SEEK の印の物だけ動く)</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxSeek(uint* slots, uint slotCount, VfxEmitterData* steps, uint stepCount, float stepDeltaTime);

    /// <summary>v5.7 VX7 : CPU へのイベント (FRAME_COUNT フレーム前)。写した数を返す</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetVfxEvents(VfxEventRecord* events, uint capacity, out VfxEventStats stats);

    // v5.8 VX8 : 画面の外 / 範囲を測る (RHI::VFX_EMITTER_HIDDEN / BOUNDS)
    public const uint VfxEmitterHidden    = 256;     // 描かない (動きはそのまま)
    public const uint VfxEmitterBounds    = 512;     // 生きている粒の範囲を測る (Renderer_GetVfxEmitterBounds)

    /// <summary>v5.8 VX8 : エミッターごとの粒の範囲 (FRAME_COUNT フレーム前。6 float = 最小 xyz / 最大 xyz。粒が無い / 測っていない時は 最小 &gt; 最大)。写した数</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetVfxEmitterBounds(float* bounds, uint count);

    /// <summary>v5.8 VX8 : VFX のグラフのカーネルを作り、コンパイルした物 (DXIL) も返す (bytecode が null なら返さない)。size = 要る大きさ</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateVfxKernelEx(byte* source, byte* bytecode, uint capacity, out uint size, byte* error, uint errorCapacity);

    /// <summary>v5.8 VX8 : コンパイルした物 (DXIL) からカーネルを作る (DXC を使わない。書き出したゲーム)</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateVfxKernelBytecode(byte* bytecode, uint size, byte* error, uint errorCapacity);

    /// <summary>v5.8 VX8 : カーネルのキャッシュの鍵 (vfxSim.shader + グラフの HLSL + コンパイラーの FNV-1a 64bit。0 = 読めない)</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong Renderer_GetVfxKernelKey(byte* source);

    // v5.6 VX6 : 当たりの相手 (C++ の RHI::VFX_COLLIDE_*) / 世界の表の上限 (RHI::MAX_VFX_*)
    public const uint VfxCollideDepth     = 1;
    public const uint VfxCollideColliders = 2;
    public const uint VfxCollideSdf       = 4;
    public const int  MaxVfxColliders     = 256;
    public const int  MaxVfxForceFields   = 64;
    public const int  MaxVfxVolumes       = 16;
    public const int  MaxVfxWorldVectors  = 1 + MaxVfxColliders * 4 + MaxVfxForceFields * 4 + MaxVfxVolumes * 6;
    public const int  MaxVfxVolumeVoxels  = 1 << 22;

    /// <summary>v5.6 VX6 : 当たりと力の世界 (float4 × count。[0] = 数、Collider 4 / 力の場 4 / 体積 6 ずつ。毎フレーム)</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxWorld(float* data, uint count);

    /// <summary>v5.6 VX6 : 体積の中身 (half4 = uint2 × count。変わった時だけ)</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxVolumes(uint* data, uint count);

    // v5.3 VX3 : C++ の RHI::MAX_VFX_RIBBON_SLOTS / MAX_VFX_MESHES
    public const int MaxVfxRibbonSlots = 1 << 16;
    public const int MaxVfxMeshes      = 4;

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxMeshes(uint* models, uint* subMeshes, uint count);

    // 32byte
    [StructLayout(LayoutKind.Sequential)]
    public struct VfxFrameSettings
    {
        public float DeltaTime;
        public uint  Flags;               // 1 : 衝突 / 2 : ソート
        public float CollisionThickness;
        public uint  RibbonSlots;          // v5.3 VX3 : Ribbon のリングの合計 (以前は Padding0)
        public uint  DrawFlags;            // v5.4 VX4 : 1 光を受ける粒がある / 2 歪みの粒がある (以前は Padding1)
        public float Time;                 // v5.4 VX4 : 自分のシェーダーの粒の時間 (秒。以前は Padding2)
        public uint  Padding3, Padding4;
    }

    // v5.4 VX4 : C++ の RHI::VFX_DRAW_* / MAX_VFX_SHADERS / MAX_VFX_SHADER_PARAMS
    public const uint VfxDrawLit        = 1;
    public const uint VfxDrawDistortion = 2;
    public const int  MaxVfxShaders      = 16;
    public const int  MaxVfxShaderParams = 64;

    /// <summary>v5.4 VX4 : 自分のシェーダーの粒のスロット (customShader = Renderer_CreateCustomShader の番号。0 = 外す / params = float4 × paramCount)</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxShader(uint slot, uint customShader, float* parameters, uint paramCount);

    // v5.5 VX5 : 自分のモジュール (VFX Graph)。C++ の RHI::MAX_VFX_KERNELS / VFX_CUSTOM_PARAMS_PER_EMITTER / MAX_VFX_CUSTOM_EMITTERS / MAX_VFX_POINTS
    public const int  MaxVfxKernels            = 16;
    public const int  VfxCustomParamsPerEmitter = 8;      // float4
    public const int  MaxVfxCustomEmitters     = 2048;
    public const int  MaxVfxPoints             = 1 << 18;
    public const uint VfxCustomAttributes      = 1;

    /// <summary>v5.5 VX5 : グラフの関数 (UTF-8 の 0 終わり) から計算のカーネルを作る。別のスレッドから呼んでよい。戻り値 = 番号 (0 = 失敗。error に文)</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateVfxKernel(byte* source, byte* error, uint errorCapacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_DestroyVfxKernel(uint kernel);

    /// <summary>v5.5 VX5 : 毎フレーム。kernels = スロットごとのカーネルの番号 / parameters = エミッターごとの値 (float4 × paramCount) / flags = VfxCustomAttributes</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxCustom(uint* kernels, uint kernelCount, float* parameters, uint paramCount, uint flags);

    /// <summary>v5.5 VX5 : 点の表 (float4 × count。変わった時だけ)</summary>
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxPoints(float* points, uint count);

    // 32byte
    [StructLayout(LayoutKind.Sequential)]
    public struct VfxStats
    {
        public uint Capacity;
        public uint Alive;
        public uint Visible;
        public uint Emitters;
        public uint LutRows;
        public uint Valid;
        public uint Frame;
        public uint Padding;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxCapacity(uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxLut(float* rgba, uint rows);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxEmitters(VfxEmitterData* emitters, uint count, ref VfxFrameSettings settings);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_GetVfxStats(out VfxStats stats);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetVfxEmitterAlive(uint* counts, uint count);

    // v5.2 VX2 : エミッターの印 (rhiTypes.h の VfxEmitterFlags)
    public const uint VfxEmitterPreview   = 16;   // VFX Editor のプレビューの粒 (その窓だけに描く。床で当たる)
    public const uint VfxEmitterTimeScale = 32;   // 粒の時間の速さ (Flags の上 16bit に half)

    // v5.2 VX2 : VFX Editor のプレビューの窓のカメラ (rhiTypes.h の VfxPreviewView と同じ並び : 160byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct VfxPreviewView
    {
        public Matrix4x4 View;          // 行ベクトル (RHI が転置する)
        public Matrix4x4 Projection;
        public Vector3   CameraPosition;
        public uint      PreviewView;   // 0 = 無し
        public float     FloorY;
        public uint      DebugMode;     // 0 = ふつう / 1 = 重なりの熱の色
        public uint      Width;
        public uint      Height;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetVfxPreview(VfxPreviewView* preview);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void LogCallback([MarshalAs(UnmanagedType.LPStr)] string message);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void WLogCallback([MarshalAs(UnmanagedType.LPWStr)] string message);

    // ---------- 初期化 / 終了 / 画面 ----------

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetLogCallback(LogCallback callback, WLogCallback wcallback);

    // C++ 側はポインタで受けるので ref で渡す (以前は値渡しで、x64 の呼び出し規約で偶然動いていた : 2-12)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_Initialize(out InitializeResult result, ref WindowDesc window);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_CleanUp();

    // C++ の bool は 1 バイトなので I1 で受ける (既定の 4 バイト BOOL だと上位バイトのゴミを拾う)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_Resize(uint width, uint height);

    // commands : 描画パイプラインが積んだ命令 (以前は引数が無く、シーンをバックバッファに描くだけだった)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_Render(RenderCommand* commands, uint commandCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_WaitForGpu();

    // ---------- モデル / 描画オブジェクト ----------

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_LoadModel([MarshalAs(UnmanagedType.LPWStr)] string filePath, out uint subMeshCount);

    // v1.17 (S4) : モデルを別のスレッドで読み始める (解析 + テクスチャのデコード)。戻り値 = 読み込みの番号 (0 = 始められなかった)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_BeginLoadModel([MarshalAs(UnmanagedType.LPWStr)] string filePath);

    // v1.17 (S4) : 読み込みを終える (メインスレッド。GPU への登録)。wait = 0 なら終わっていない時はすぐ戻る
    // 戻り値 = 0 まだ / 1 できた (handle) / 2 失敗 / 3 知らない番号
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern int Renderer_FinishLoadModel(uint job, int wait, out uint handle, out uint subMeshCount);

    // 頂点 (56 byte) とインデックスの配列からモデルを作る (SH1 : プリミティブ)。name はモデルの名前 ("builtin:Cube" など)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateMesh(Primitives.NativeVertex* vertices, uint vertexCount, uint* indices, uint indexCount,
                                                  [MarshalAs(UnmanagedType.LPWStr)] string name);

    // AN2 : サブメッシュ 1 つ分 (C++ の SceneRenderer::ModelSubMeshDesc と同じ並び : 40 byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct ModelSubMeshDesc
    {
        public uint    FirstIndex;
        public uint    IndexCount;
        public Vector4 Color;       // テクスチャがあれば掛ける色 (w = 不透明度)
        public float   Metallic;
        public float   Roughness;
        public uint    Flags;       // bit0 : 半透明 / bit1 : 両面 / bit2 : 空でも場所を残す (ST2 の LOD)
        public uint    Padding;
    }

    // AN2 : 頂点 / インデックス / サブメッシュ (マテリアル付き) からモデルを作る (FBX のモデル)。
    //   texturePaths : サブメッシュごと (null なら無し)。replace : 入れ替える番号 (InvalidHandle なら新しく作る)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateModel(Primitives.NativeVertex* vertices, uint vertexCount, uint* indices, uint indexCount,
                                                   ModelSubMeshDesc* subMeshes, uint subMeshCount,
                                                   [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string?[] texturePaths,
                                                   [MarshalAs(UnmanagedType.LPWStr)] string name, uint replace, out uint createdSubMeshCount);

    // ---------- AN4 : GPU スキニング ----------
    // 頂点ごとの骨 (C++ の RHI::SkinVertex と同じ並び : 16 byte。番号 16bit × 4 / 重み 16bit × 4)
    [StructLayout(LayoutKind.Sequential)]
    public struct SkinVertex
    {
        public uint Bones01;
        public uint Bones23;
        public uint Weights01;
        public uint Weights23;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_SetModelSkin(uint model, SkinVertex* vertices, uint count, uint boneCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetObjectsSkinned(uint* objects, uint count, [MarshalAs(UnmanagedType.I1)] bool skinned);

    // ---------- プレビューの窓 (AN5) ----------
    public const int MaxPreviewViews = 16;   // C++ の RHI::MAX_PREVIEW_VIEWS (視点の番号は 1〜15)

    // C++ の RHI::PreviewFrame と同じ並び (112 byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct PreviewFrame
    {
        public Matrix4x4 ViewProjection;   // 行ベクトル (v × M) のまま。C++ が転置する
        public Vector3   LightDirection;
        public uint      Flags;            // 1 = 面 / 2 = ワイヤーフレーム
        public Vector3   CameraPosition;
        public float     Padding0;
        public Vector4   WireColor;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetObjectsView(uint* objects, uint count, uint view);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetPreviewFrame(uint view, PreviewFrame* frame, DebugLineVertex* lines, uint lineVertexCount, uint depthLineVertexCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetRenderTargetTexture(uint target);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetDrawItemCount(uint view);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetRenderObjectCount();

    // 姿勢 : 骨の行列 (1 本 12 個 = 行ベクトルの行列の 3 列) を boneCounts[i] 本ずつ、境界球 (中心 xyz と半径) を 1 個ずつ
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetSkinPoses(uint* objects, uint count, float* matrices, uint* boneCounts, float* spheres);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_GetSkinStats(out uint instances, out uint vertices, out float gpuMs);

    // v7.8 ST5 (確認用) : 影のカスケードの錐台 (段ごとに 6 面 xyzw、そのあと囲む箱の 6 面)。戻り値 = 段の数
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetShadowCascadePlanes(float* planes, uint capacityPlanes);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_RequestSkinReadback(uint obj);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_ReadSkinReadback(Primitives.NativeVertex* vertices, uint maxCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_CreateRenderObjects(uint model, uint count, uint* outHandles);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_DestroyRenderObjects(uint* handles, uint count);

    // matrices : Matrix4x4 (16 float) × count。System.Numerics と DirectXMath は同じ並び (行優先・行ベクトル)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetRenderObjectTransforms(uint* handles, Matrix4x4* matrices, uint count);

    // ---------- カメラ / 設定 / プロファイラー ----------

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetCamera(ref CameraDesc camera);

    // v1.5 : 複数のカメラ (描画パスの SetCamera(番号) で切り替える。最大 MaxCameras)
    public const int MaxCameras = 8;
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern unsafe void Renderer_SetCameras(CameraDesc* cameras, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetIndirectDraw([MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetInstancing([MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetGpuCulling([MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetOcclusionCulling([MarshalAs(UnmanagedType.I1)] bool enabled);

    // v7.8 ST5 : 塊 (クラスター) ごとのカリング
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetClusterCulling([MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetClusterView([MarshalAs(UnmanagedType.I1)] bool enabled);

    // v7.8 ST5 : RHI::MeshClusterDesc と同じ並び (48byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct MeshClusterDesc
    {
        public uint FirstIndex;   // サブメッシュの先頭から
        public uint IndexCount;
        public uint SubMesh;      // RHI では Padding[0]
        public uint Padding;
        public Vector4 Sphere;
        public Vector4 Cone;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_SetModelClusters(uint model, MeshClusterDesc* clusters, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_ReportProfilerValue([MarshalAs(UnmanagedType.LPStr)] string name, double value);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetProfilerInfo([MarshalAs(UnmanagedType.LPStr)] string name, [MarshalAs(UnmanagedType.LPStr)] string text);

    // ---------- v1.10 : プロファイラーの計測値を読む (エディターの窓) ----------
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetProfilerOverlayEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_GetProfilerFrame(ProfilerFrameData* frame);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetProfilerValues(double* values, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetProfilerValueName(uint index, byte* name, uint size);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetProfilerInfoCount();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_GetProfilerInfo(uint index, byte* name, uint nameSize, byte* text, uint textSize);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetGpuName(byte* name, uint size);

    // ---------- v1.10 P2 : 描画パス (BeginPass / EndPass) / レンダーターゲットの名前 ----------
    // C++ の RHI::PassTiming と同じ並び (16 byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct PassTiming
    {
        public uint  NameId;
        public uint  Depth;
        public float GpuMs;   // 計っていない時は -1
        public float CpuMs;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_RegisterPassName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetPassName(uint id, byte* name, uint size);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetPassTimingEnabled([MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetPassTimings(PassTiming* timings, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetRenderTargetName(uint handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    // ---------- 描画パス / ライト ----------

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateRenderTarget(ref RenderTargetDesc desc);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_DestroyRenderTarget(uint handle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetMaxSampleCount();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_LoadFullscreenShader([MarshalAs(UnmanagedType.LPWStr)] string filePath, [MarshalAs(UnmanagedType.LPStr)] string entry);

    // v2.5 : 全画面のシェーダーをソースから (プロジェクトのポストエフェクト)。source / name / entry は UTF-8 の 0 終わり。いつも新しい番号
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateFullscreenShaderSource(byte* source, byte* name, byte* entry, byte* error, uint errorCapacity);

    // v2.5 : このフレームの全画面のパスが読む値の塊 (float4 × count)。Renderer_Render の直前に毎フレーム呼ぶ (0 個で空)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetPassData(Vector4* data, uint float4Count);

    // v2.5 : DrawFullscreen の Arg1 (下の 8 bit がブレンド)。値の塊を t5 で読む印
    public const uint FullscreenPassData = 0x100;

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetLights(LightData* lights, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetLightingSettings(ref LightingSettings settings);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetShadowSettings(ref ShadowSettings settings);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetDebugLines(DebugLineVertex* vertices, uint count);

    // v2.2 : 確認用の塗りつぶしの三角形 (3 頂点で 1 枚)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetDebugTriangles(DebugLineVertex* vertices, uint count);

    // ---------- エディター (ED3) ----------
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_SetRenderSize(uint width, uint height);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetUIDrawData(Rendering.UIVertex* vertices, uint vertexCount, ushort* indices, uint indexCount,
                                                     Rendering.UIDrawCommand* commands, uint commandCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateUITexture(uint width, uint height, byte* rgba);

    // v2.3 : UI のテクスチャを返す (実体は GPU が使い終わってから解放。GPU を待たない)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_ReleaseUITexture(uint texture);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetProfilerVisible([MarshalAs(UnmanagedType.I1)] bool visible);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_IsProfilerVisible();

    // v1.5 : C++ の Renderer::ModelMaterialInfo と同じ並び (28 byte)。読み込んだモデルのサブメッシュのマテリアル
    [StructLayout(LayoutKind.Sequential)]
    public struct ModelMaterialInfo
    {
        public Vector4 Color;
        public float   Metallic;
        public float   Roughness;
        public uint    Flags;   // 1 半透明 / 2 両面
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_GetModelMaterialInfo(uint model, uint subMesh, out ModelMaterialInfo info, char* texture, uint textureCapacity, char* name, uint nameCapacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_GetModelGeometry(uint model, float* positions, uint maxVertices, uint* indices, uint maxIndices,
                                                        out uint vertexCount, out uint indexCount);

    // ---------- ED5 : アセットの読み直し / 解放 / マテリアル ----------

    // C++ の RendererMaterialDesc と同じ並び (32 byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct MaterialDesc
    {
        public Vector4 Color;
        public float   Metallic;
        public float   Roughness;
        public uint    Texture;   // Renderer_LoadTexture の番号 (0 = 白)
        public uint    Flags;     // bit0 : 半透明 / bit1 : 両面
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_ReloadModel(uint model, out uint subMeshCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_UnloadModel(uint model);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_ReloadModelsUsingTexture([MarshalAs(UnmanagedType.LPWStr)] string filePath);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_ReloadShaders();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_LoadTexture([MarshalAs(UnmanagedType.LPWStr)] string filePath);

    // v8.5 : Renderer_LoadTexture を 2 つに分けた物。Decode は別のスレッドから呼んでよい / 戻り値は Create (メインのスレッド) か Release に 1 回だけ渡す
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr Renderer_DecodeTexture([MarshalAs(UnmanagedType.LPWStr)] string filePath);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateDecodedTexture(IntPtr decoded);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_ReleaseDecodedTexture(IntPtr decoded);

    // v8.5.1 : モデルが使う画像を、モデルを作る前に登録して持っておく (decoded は解放される)。戻り値は ReleaseModelTexture で返す (失敗時 0)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_HoldModelTexture([MarshalAs(UnmanagedType.LPWStr)] string filePath, IntPtr decoded);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_ReleaseModelTexture(uint texture);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_ReleaseTexture(uint texture);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateMaterial(in MaterialDesc desc);

    // ---------- SH2 : 自分のシェーダー / 3D テクスチャ ----------

    // C++ の RHI::CustomShaderSettings と同じ並び (32 byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct CustomShaderSettings
    {
        public uint Blend;         // 0 不透明 / 1 アルファ / 2 加算 / 3 乗算済み
        public uint Cull;          // 0 裏 / 1 表 / 2 なし
        public uint DepthWrite;
        public uint Transparent;   // 1 : 半透明の列
        public uint ReadDepth;     // 1 : シーンの深度を読む (SH3)
        public uint Outline;       // v7.3 (TS4) : 1 = 輪郭線のパス (@outline)
        public uint OutlineParams; // v7.3 : 太さ / ずらす量 / 薄くなる距離 のパラメーターの番号 (8 bit ずつ。0xFF = 無し)
        public uint Padding;
    }

    // source は UTF-8 の 0 終わり。error は 0 終わりの UTF-8 が入る
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateCustomShader(byte* source, in CustomShaderSettings settings, byte* error, uint errorCapacity);

    // v8.5 : 変換だけして、ディスクのキャッシュに置く (別のスレッドから呼んでよい)。文字は UTF-8 の 0 終わり
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_PrecompileShader(uint kind, byte* source, byte* name, byte* entry, byte* files, uint filesCapacity, byte* error, uint errorCapacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Renderer_UpdateCustomShader(uint shader, byte* source, in CustomShaderSettings settings, byte* error, uint errorCapacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_DestroyCustomShader(uint shader);

    // params : float4 × paramCount (shader = 0 で外す)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetMaterialShader(uint material, uint shader, float* parameters, uint paramCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_CreateTexture3D(uint width, uint height, uint depth, uint channels, byte* data);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetCustomDrawCount();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetCustomOutlineCount();   // v7.3 (TS4)

    // v7.9 L2D2 : 外の描画 (RenderCommandType 17 = DrawExternal)。callback は Live2D.dll などが返す関数。戻り値 = 番号 (失敗時 0)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_RegisterExternalDraw(IntPtr callback, IntPtr user);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_UnregisterExternalDraw(uint id);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetExternalDrawCount();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_UpdateMaterial(uint material, in MaterialDesc desc);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_DestroyMaterial(uint material);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetRenderObjectMaterial(uint renderObject, uint material);

    // v1.5 : サブメッシュごとのマテリアル (0xFFFFFFFF = モデルのマテリアル) / 物ごとの印 (1 影を落とさない / 2 影を受けない) とレイヤーのビット
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern unsafe void Renderer_SetRenderObjectMaterials(uint renderObject, uint* materials, uint count);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetRenderObjectFlags(uint renderObject, uint flags, uint layerMask);

    // ST2 (v7.6) : モデルの LOD (lods[k] = LOD k+1 のモデル。count = 0 で外す) / 描画オブジェクトごとの LOD の番号 (0 = モデルそのもの)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern unsafe void Renderer_SetModelLods(uint model, uint* lods, uint count);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern unsafe void Renderer_SetRenderObjectLods(uint* objects, uint* levels, uint count);
    // ST3 (v7.7) : 影は「カメラの LOD + offset」の形で描く (0 = カメラと同じ)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetShadowLodOffset(uint offset);
    // ST3 (v7.7) : このモデルの影を粗い LOD で描いてよいか (1 / 0。既定 1。地形など自分に影を落とす大きな物は 0)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Renderer_SetModelShadowLod(uint model, uint enabled);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong Renderer_GetMeshBytesUsed();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Renderer_GetLoadedModelCount();
}
