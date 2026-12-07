// ==============================================================
// vfxSim.shader
//
// v5.1 VX1 : VFX (VisualEffect) の粒の発生 / 更新 / 生死の管理 / ソート (コンピュートシェーダー)
//   GPU パーティクル (particleSim.shader) と同じしくみ (2 本のバッファの交互 + Wave でまとめた Atomic で詰める / SoA /
//   描画用の記録 / 画面の外を落とす / 計数ソートとバイトニックソート) を使い、粒を 80byte (16byte × 5 枚) にして
//   曲線 / グラデーション (LUT) / フリップブック / テクスチャ / 向き / カールノイズ を足した物。
//   今の ParticleEmitter (particleSim.shader) の道は変えない (このファイルは別の池を動かす)
//   設計 : .claud/log/v6.0.0.0_vfx_design_2026-12-05.txt
//
//   v5.5 VX5 : 自分のモジュール (VFX Graph) : C# が作った関数 (VfxGraphInit / VfxGraphUpdate) をこのファイルの後ろに足し、
//              VFX_CUSTOM を付けて CSVfxCustom をコンパイルする (グラフ 1 つ = カーネル 1 つ。Emit の後、Simulate の前に Dispatch)
//              粒ごとの自分の値 (8 個の float) は別のバッファ (g_AttrIn / g_AttrOut。粒と同じ場所。Simulate が一緒に詰める)
//
//   ソートの部分は particleSim.shader と同じ物を写した。
//   (#include で分けたかったが、シェーダーのキャッシュの鍵は元のファイルの中身だけで作るので、
//    include の側を直してもキャッシュが古いまま使われる。そのため 1 ファイルに入れた)
//
//   毎フレームの流れ (CommandContext::updateVfx)
//     CSVfxClearCounts (エミッターごとの数を 0) → CSVfxBegin (1 スレッド) → CSVfxEmit → CSVfxSimulate (DispatchIndirect)
//     → (v5.7 イベントあり) CSVfxEventEmit → CSVfxFinish (1 スレッド) → (ソートあり) バイトニックソート / 計数ソート
//
//   v5.7 VX7 : イベント : Emit (生まれた) / Simulate (死んだ / 当たった) が g_Events に書く
//              [0, MAX_EVENTS)                 : 子のエミッターのイベント (同じフレームの CSVfxEventEmit が子の粒を出す)
//              [MAX_EVENTS, + MAX_CPU_EVENTS)  : CPU へのイベント (読み戻して C# の OnVfxEvent / 音)
//              Seek : 刻みごとに同じ流れを回す (g_SimFlags の FRAME_STEP。SEEK の印の無いエミッターの粒は止める)
//
// ※この文字コードは UTF-8 (BOMなし)。FXC は BOM を読めないため BOM を付けないこと
// ==============================================================

// RHI::VfxEmitterData と同じ並び (352byte。v5.3 で 256 → 272 : 描き方の 16byte、v5.6 で 272 → 304 : 当たりと力の 32byte、
//   v5.7 で 304 → 352 : イベントの 48byte を足した)
struct Emitter
{
    float3 Position;        uint   SpawnCount;      // このフレームに出す数
    float3 PrevPosition;    uint   SpawnOffset;     // 前のエミッターまでの SpawnCount の合計 (RHI が書く)
    float4 Rotation;                                // エミッターの回転 (四元数。出す形の向き)
    float3 Velocity;        uint   Seed;            // エミッターの速度 × 受け継ぐ割合 / 乱数の種
    uint   SpawnBase;       float  Time;            // これまでに出した数 (決まった乱数) / エフェクトの時間 (秒)
    uint   Flags;           uint   RenderBits;      // VFX_EMITTER_* / 描画用 (テクスチャ / フリップブック / 向き / ブレンド / ソフト)
    uint   Shape;           float  ShapeRadius;     float  ShapeAngle;   float ShapeThickness;
    float3 ShapeSize;       float  LifeMin;
    float3 Direction;       float  LifeMax;
    float  ConeAngle;       float  SpeedMin;        float  SpeedMax;     uint  VelocityMode;
    float2 SizeMin;         float2 SizeMax;
    uint2  ColorA;          uint2  ColorB;          // half4 を詰めた物 (線形。生まれた時にこの間で選ぶ)
    float  RotationMin;     float  RotationMax;     float  AngularMin;   float AngularMax;
    float3 Gravity;         float  Drag;
    float  NoiseStrength;   float  NoiseFrequency;  float  NoiseScroll;  float Turbulence;
    uint   SizeCurve;       uint   ColorGradient;   uint   FlipbookFrames; float FlipbookRate;
    uint   FlipbookMode;    float  Restitution;     uint   CollisionMode;  float StretchScale;
    uint   RenderType;      uint   RibbonBase;      uint   RibbonShift;    uint  RenderExtra;   // v5.3 VX3 : 描き方 / Ribbon のリング
    float  Friction;        uint   CollideFlags;    float  CollideRadius;  float ForceFieldScale;   // v5.6 VX6 : 当たり / 力の場
    uint   VectorField;     float  VectorFieldStrength; float VectorFieldScale; float ConformStrength;   // v5.6 VX6 : ベクトル場 / SDF へ引き寄せる
    uint4  EventLinks;      // v5.7 VX7 : 子のエミッター (0〜15bit = 子 + 1 / 16〜17bit = イベントの種類 / 24〜31bit = 数 - 1)
    float4 EventInherit;    // v5.7 VX7 : 子の粒が受け継ぐ速さの割合
    uint   EventNotify;     uint   EventId;         uint   EventPadding0;  uint  EventPadding1;   // v5.7 VX7 : CPU へ送るイベント (1 << 種類) / 持ち主の番号
};

// 粒 1 個 (80byte。バッファの並びは下の VFX_LOAD / VFX_STORE)
struct Particle
{
    float3 Position;
    float  Age;
    float3 Velocity;
    float  Life;
    uint   Emitter;
    uint   Seed;
    float  Rotation;
    float  AngularVelocity;
    float2 Size;             // 生まれた時の大きさ (半分の幅。x / y)。描く大きさ = これ × 大きさの曲線
    uint2  Color;            // 生まれた時の色 (half4)。描く色 = これ × グラデーション
    float  Frame;            // フリップブックの始めのコマ
    float  Random;           // 粒ごとの 0〜1 (使わない時もある)
    uint   State;            // bit0 : 当たって止まった / v5.3 Ribbon : bit1 = ここで帯を切る、bit2〜 = 生まれた番号 (エミッターの中の順)
    uint   Reserved;         // v5.3 Ribbon : 帯の横の向き (8 面体で 16bit × 2。0 = カメラを向く)
};

static const uint VFX_EMITTER_COLLIDE   = 1;   // 当たる (CollisionMode が 0 以外。何と当たるかは CollideFlags)
static const uint COLLIDE_DEPTH     = 1;     // v5.6 VX6 : RHI::VfxCollideFlags
static const uint COLLIDE_COLLIDERS = 2;
static const uint COLLIDE_SDF       = 4;
static const uint VFX_EMITTER_NOISE     = 2;   // カールノイズ
static const uint VFX_EMITTER_TURBULENCE = 4;  // 揺れ (G の Turbulence と同じ式)
// v5.2 VX2 : VFX Editor のプレビュー (PreviewScene の窓だけに描く)。シーンのカメラで落とさず、床 (g_PreviewFloorY) で当たる
static const uint VFX_EMITTER_PREVIEW   = 16;
// v5.2 VX2 : この粒の時間の速さ (Flags の上 16bit に half。プレビューの一時停止 / 1 フレーム / 速さ)
static const uint VFX_EMITTER_TIME_SCALE = 32;
static const uint PREVIEW_SLOT_BIT       = 0x80000000u;   // 描く一覧 (g_KeyList.y) の印 : プレビューの粒
static const uint VFX_EMITTER_SEEK       = 64;    // v5.7 VX7 : Seek の刻みで動かすエミッター (RHI::VFX_EMITTER_SEEK)
static const uint VFX_EMITTER_KILL       = 128;   // v5.7 VX7 : 粒をすぐ消す (イベントは起きない)
static const uint VFX_EMITTER_HIDDEN     = 256;   // v5.8 VX8 : 描かない (画面の外 / 遠い / 予算。動きはそのまま)
static const uint VFX_EMITTER_BOUNDS     = 512;   // v5.8 VX8 : 生きている粒の範囲を測る
// v5.8 VX8 : g_EmitterAlive の後ろ半分 = エミッターごとの範囲 (uint × 6 : 最小 xyz / 最大 xyz を順序の付く uint にした物。RHI::MAX_VFX_EMITTERS から)
static const uint VFX_BOUNDS_BASE        = 4096;

// v5.7 VX7 : イベント (RHI::VfxEventKind / MAX_VFX_EVENTS / MAX_VFX_CPU_EVENTS)
static const uint EVENT_BIRTH     = 0;
static const uint EVENT_DEATH     = 1;
static const uint EVENT_COLLISION = 2;
static const uint MAX_EVENTS      = 16384;
static const uint MAX_CPU_EVENTS  = 1024;

static const uint SHAPE_POINT  = 0;
static const uint SHAPE_SPHERE = 1;
static const uint SHAPE_SHELL  = 2;
static const uint SHAPE_BOX    = 3;
static const uint SHAPE_DISC   = 4;
static const uint SHAPE_CONE   = 5;
static const uint SHAPE_LINE   = 6;
static const uint SHAPE_RING   = 7;
static const uint SHAPE_BEAM   = 8;    // v5.3 VX3 : 端点の間 (ShapeSize = 終わりの点 (ローカル)、ShapeAngle = 分割の数、ShapeRadius = 揺れ)

// v5.3 VX3 : 描き方 (Emitter.RenderType)
static const uint RENDER_SPRITE = 0;
static const uint RENDER_RIBBON = 1;
static const uint RENDER_MESH   = 2;
static const uint RIBBON_BREAK   = 1;      // Ribbon の点の印 : この点の前で帯を切る
static const uint RIBBON_PREVIEW = 2;      // プレビューの点
static const uint MAX_MESH_PARTICLES = 65536;   // RHI::MAX_VFX_MESH_PARTICLES

static const uint VELOCITY_DIRECTION = 0;
static const uint VELOCITY_OUTWARD   = 1;

static const uint FLIPBOOK_NONE     = 0;
static const uint FLIPBOOK_OVERLIFE = 1;   // 寿命の間に Rate 回まわす
static const uint FLIPBOOK_FPS      = 2;   // 1 秒に Rate コマ
static const uint FLIPBOOK_FIXED    = 3;   // 始めのコマのまま
static const uint FLIPBOOK_RANDOM_START = 0x100;   // 始めのコマを乱数で

static const uint COLLISION_NONE   = 0;
static const uint COLLISION_BOUNCE = 1;
static const uint COLLISION_KILL   = 2;
static const uint COLLISION_STICK  = 3;

static const uint FACING_VELOCITY = 1;     // RenderBits の向き (22〜23bit)

static const uint LUT_NONE    = 0xFFFFFFFFu;
static const uint LUT_SAMPLES = 128;       // VfxLut の 1 行の点の数 (C# の VfxCurve.BakeSamples)

static const uint FRAME_COLLISION  = 1;
static const uint FRAME_ATTRIBUTES = 2;    // v5.5 VX5 : 自分の値のバッファがある (Simulate が一緒に詰める)
static const uint FRAME_STEP       = 4;    // v5.7 VX7 : Seek の刻み (SEEK の印の無いエミッターの粒は止める / CPU へのイベントは送らない)
static const uint FRAME_EVENTS     = 8;    // v5.7 VX7 : イベントのあるエミッターがある

// g_Counters の場所 (byte。particleSim.shader と同じ)
static const uint COUNTER_IN        = 0;
static const uint COUNTER_OUT       = 4;
static const uint COUNTER_FREE      = 8;
static const uint COUNTER_SPAWNED   = 12;
static const uint COUNTER_EMIT_BASE = 16;
static const uint COUNTER_VISIBLE   = 20;
static const uint COUNTER_MESH      = 24;   // v5.3 VX3 : 描く Mesh の粒の数
static const uint COUNTER_EVENTS        = 28;   // v5.7 VX7 : 子のエミッターのイベント (書いた数。MAX_EVENTS を越えた分は捨てた)
static const uint COUNTER_EVENTS_DROPPED = 32;
static const uint COUNTER_CPU_EVENTS    = 36;   // CPU へのイベント (起きた数)
static const uint COUNTER_EVENT_SPAWNED = 40;   // 子の粒を出した数
static const uint ARGS_DISPATCH = 0;
static const uint ARGS_DRAW     = 16;
static const uint ARGS_MESH     = 64;       // v5.3 VX3 : Mesh の描画の引数 (20byte × 4。IndexCount / FirstIndex は CPU が写す)
static const uint ARGS_MESH_STRIDE = 20;

static const uint SIMULATE_GROUP = 256;     // Pipeline::PARTICLE_THREAD_GROUP
static const uint SORT_GROUP     = 2048;    // Pipeline::PARTICLE_SORT_GROUP

static const float PI = 3.14159265f;

// ==============================================================
// リソース (Pipeline::VfxRootParameterIndex と対応。0〜11 は GPU パーティクルと同じ番号)
// ==============================================================
cbuffer FrameData : register(b0)
{
    matrix g_ViewMatrix;
    matrix g_ProjectionMatrix;
    matrix g_InvViewProj;
    float3 g_CameraPosition;
    uint   g_LightCount;
    float3 g_Ambient;
    uint   g_LightingModel;
    float2 g_ScreenSize;
    float2 g_InvScreenSize;
};

cbuffer VfxConstants : register(b1)
{
    float g_DeltaTime;
    uint  g_EmitterCount;
    uint  g_SpawnRequested;
    uint  g_Capacity;
    uint  g_FrameSeed;
    uint  g_SimFlags;
    float g_CollisionThickness;
    float g_Time;
    uint  g_SortK;
    uint  g_SortJ;
    uint  g_SortLevels;
    uint  g_RibbonStamp;        // v5.3 VX3 : UpdateVfx の回数 (Ribbon の点に書く。以前は g_ConstantsPadding0)
    float3 g_PreviewCamera;     // v5.2 : プレビューのカメラの位置 (半透明の並べ替えの鍵)
    float  g_PreviewFloorY;     // v5.2 : プレビューの床の高さ (当たる)
};

StructuredBuffer<Emitter>      g_Emitters     : register(t0);
Texture2D<float>               g_SceneDepth   : register(t1);
StructuredBuffer<float4>       g_Lut          : register(t2);   // 曲線 / グラデーション (1 行 = 128 点)
RWStructuredBuffer<uint4>      g_ParticlesIn  : register(u0);   // 16byte × 5 枚
RWStructuredBuffer<uint4>      g_ParticlesOut : register(u1);
RWStructuredBuffer<uint2>      g_SortedList   : register(u2);
RWStructuredBuffer<uint2>      g_KeyList      : register(u3);
RWByteAddressBuffer            g_Counters     : register(u4);
RWByteAddressBuffer            g_Args         : register(u5);
RWStructuredBuffer<uint>       g_SortBins     : register(u6);
RWStructuredBuffer<uint4>      g_DrawData     : register(u7);   // 描画用 48byte (uint4 × 3。vfxDraw.shader)
RWStructuredBuffer<uint>       g_EmitterAlive : register(u8);   // エミッターごとの生きている数 (C# の VisualEffect.AliveCount)
RWStructuredBuffer<uint4>      g_Ribbon       : register(u9);   // v5.3 VX3 : Ribbon の点 (48byte。エミッターごとのリング。vfxDraw.shader の VSVfxRibbon)
RWStructuredBuffer<uint2>      g_MeshList     : register(u10);  // v5.3 VX3 : 描く Mesh の粒 (y = 描画用の場所 | プレビューの印)
// v5.5 VX5 : 自分のモジュール
RWStructuredBuffer<uint4>      g_AttrIn       : register(u11);  // 粒ごとの自分の値 (uint4 × 2 枚。i 番目の物の k 枚目 = [k × 容量 + i])
RWStructuredBuffer<uint4>      g_AttrOut      : register(u12);
StructuredBuffer<float4>       g_CustomParams : register(t3);   // エミッターごとの値 (float4 × 8。RenderExtra の 21〜31bit が場所)
StructuredBuffer<float4>       g_Points       : register(t4);   // 点の表 (Point Cache。xyz = 点 / w = 点の間の長さ)
StructuredBuffer<float4>       g_World        : register(t5);   // v5.6 VX6 : Collider / 力の場 / 体積の見出し (下の説明)
StructuredBuffer<uint2>        g_Volumes      : register(t6);   // v5.6 VX6 : 体積の中身 (half4。SDF = 面の向き xyz + 距離 (マス) / ベクトル場 = 向き xyz)
RWStructuredBuffer<uint4>      g_Events       : register(u13);  // v5.7 VX7 : イベント (uint4 × 2 = 32byte。上の説明)

// ==============================================================
// 粒の並び : 16byte × 5 枚 (SoA)。i 番目の物の k 枚目 = [k × 容量 + i]
//   0 (Position, Age) / 1 (Velocity, Life) / 2 (Emitter, Seed, Rotation, AngularVelocity) / 3 (Size, Color) / 4 (Frame, Random, State, Reserved)
// ==============================================================
#define VFX_LOAD(buffer, i, capacity, p)                                                                    \
    {                                                                                                      \
        const uint4 plane0 = buffer[(i)];                                                                  \
        const uint4 plane1 = buffer[(capacity) + (i)];                                                     \
        const uint4 plane2 = buffer[(capacity) * 2 + (i)];                                                 \
        const uint4 plane3 = buffer[(capacity) * 3 + (i)];                                                 \
        const uint4 plane4 = buffer[(capacity) * 4 + (i)];                                                 \
        p.Position = asfloat(plane0.xyz); p.Age  = asfloat(plane0.w);                                      \
        p.Velocity = asfloat(plane1.xyz); p.Life = asfloat(plane1.w);                                      \
        p.Emitter  = plane2.x; p.Seed = plane2.y; p.Rotation = asfloat(plane2.z); p.AngularVelocity = asfloat(plane2.w); \
        p.Size = asfloat(plane3.xy); p.Color = plane3.zw;                                                  \
        p.Frame = asfloat(plane4.x); p.Random = asfloat(plane4.y); p.State = plane4.z; p.Reserved = plane4.w; \
    }
#define VFX_STORE(buffer, i, capacity, p)                                                                   \
    {                                                                                                      \
        buffer[(i)]                  = uint4(asuint(p.Position), asuint(p.Age));                          \
        buffer[(capacity) + (i)]     = uint4(asuint(p.Velocity), asuint(p.Life));                         \
        buffer[(capacity) * 2 + (i)] = uint4(p.Emitter, p.Seed, asuint(p.Rotation), asuint(p.AngularVelocity)); \
        buffer[(capacity) * 3 + (i)] = uint4(asuint(p.Size), p.Color);                                    \
        buffer[(capacity) * 4 + (i)] = uint4(asuint(p.Frame), asuint(p.Random), p.State, p.Reserved);     \
    }

// ==============================================================
// 乱数 / 向き (particleSim.shader と同じ)
// ==============================================================
uint pcgHash(uint v)
{
    const uint state = v * 747796405u + 2891336453u;
    const uint word  = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

float random01(inout uint seed)
{
    seed = pcgHash(seed);
    return (seed & 0x00FFFFFFu) * (1.0f / 16777216.0f);
}

void makeBasis(float3 n, out float3 t, out float3 b)
{
    const float s = n.z >= 0.0f ? 1.0f : -1.0f;
    const float a = -1.0f / (s + n.z);
    const float c = n.x * n.y * a;
    t = float3(1.0f + s * n.x * n.x * a, s * c, -s * n.x);
    b = float3(c, s + n.y * n.y * a, -n.y);
}

float3 randomInCone(float3 dir, float angle, inout uint seed)
{
    const float cosTheta = lerp(1.0f, cos(min(angle, PI)), random01(seed));
    const float sinTheta = sqrt(saturate(1.0f - cosTheta * cosTheta));
    const float phi      = 2.0f * PI * random01(seed);
    float3 t, b;
    makeBasis(dir, t, b);
    return t * (sinTheta * cos(phi)) + b * (sinTheta * sin(phi)) + dir * cosTheta;
}

float3 randomUnitVector(inout uint seed)
{
    const float z   = random01(seed) * 2.0f - 1.0f;
    const float phi = 2.0f * PI * random01(seed);
    const float r   = sqrt(saturate(1.0f - z * z));
    return float3(r * cos(phi), r * sin(phi), z);
}

float3 rotateByQuaternion(float4 q, float3 v)
{
    const float3 t = 2.0f * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

// v5.3 VX3 : 単位ベクトル → 8 面体の 16bit × 2 (0 にはならない。0 = 向きなし)
uint packAxis(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    float2 o = n.z >= 0.0f ? n.xy : (1.0f - abs(n.yx)) * float2(n.x >= 0.0f ? 1.0f : -1.0f, n.y >= 0.0f ? 1.0f : -1.0f);
    const uint2 q = 1u + (uint2)round(saturate(o * 0.5f + 0.5f) * 65534.0f);
    return q.x | (q.y << 16);
}

uint2 packColor(float4 c)
{
    return uint2(f32tof16(c.x) | (f32tof16(c.y) << 16), f32tof16(c.z) | (f32tof16(c.w) << 16));
}

float4 unpackColor(uint2 c)
{
    return float4(f16tof32(c.x), f16tof32(c.x >> 16), f16tof32(c.y), f16tof32(c.y >> 16));
}

// ==============================================================
// LUT : 曲線 (1 つのチャンネル) / グラデーション (4 チャンネル) を 0〜1 で引く (前後の 2 点を直線で混ぜる)
//   曲線の番号 = 行 × 4 + チャンネル、グラデーションの番号 = 行。LUT_NONE なら 1 (変えない)
// ==============================================================
float4 sampleLutRow(uint row, float t)
{
    const float x  = saturate(t) * (LUT_SAMPLES - 1);
    const uint  i0 = min((uint)x, LUT_SAMPLES - 2);
    const float f  = x - i0;
    const uint  base = row * LUT_SAMPLES + i0;
    return lerp(g_Lut[base], g_Lut[base + 1], f);
}

float sampleCurve(uint curve, float t)
{
    if (curve == LUT_NONE) return 1.0f;
    const float4 v = sampleLutRow(curve >> 2, t);
    const uint channel = curve & 3u;
    return channel == 0 ? v.x : channel == 1 ? v.y : channel == 2 ? v.z : v.w;
}

float4 sampleGradient(uint gradient, float t)
{
    if (gradient == LUT_NONE) return 1.0f.xxxx;
    return sampleLutRow(gradient, t);
}

// ==============================================================
// カールノイズ : 勾配ノイズ (値と微分を一緒に出す) 3 つをベクトルポテンシャルにして、その回転 (curl) を力にする
//   回転は発散が 0 なので、粒が 1 か所に集まったり散ったりしない (煙らしい渦になる)
// ==============================================================
float3 gradientAt(int3 c)
{
    const uint h = pcgHash(asuint(c.x) + pcgHash(asuint(c.y) + pcgHash(asuint(c.z))));
    return float3(h & 1023u, (h >> 10) & 1023u, (h >> 20) & 1023u) * (2.0f / 1023.0f) - 1.0f;
}

// 戻り値 : x = 値 / yzw = 微分 (Inigo Quilez の gradient noise with derivatives と同じ式)
float4 noiseWithDerivatives(float3 x)
{
    const int3   i = (int3)floor(x);
    const float3 f = x - floor(x);
    const float3 u  = f * f * f * (f * (f * 6.0f - 15.0f) + 10.0f);
    const float3 du = 30.0f * f * f * (f * (f - 2.0f) + 1.0f);

    const float3 ga = gradientAt(i + int3(0, 0, 0));
    const float3 gb = gradientAt(i + int3(1, 0, 0));
    const float3 gc = gradientAt(i + int3(0, 1, 0));
    const float3 gd = gradientAt(i + int3(1, 1, 0));
    const float3 ge = gradientAt(i + int3(0, 0, 1));
    const float3 gf = gradientAt(i + int3(1, 0, 1));
    const float3 gg = gradientAt(i + int3(0, 1, 1));
    const float3 gh = gradientAt(i + int3(1, 1, 1));

    const float va = dot(ga, f - float3(0, 0, 0));
    const float vb = dot(gb, f - float3(1, 0, 0));
    const float vc = dot(gc, f - float3(0, 1, 0));
    const float vd = dot(gd, f - float3(1, 1, 0));
    const float ve = dot(ge, f - float3(0, 0, 1));
    const float vf = dot(gf, f - float3(1, 0, 1));
    const float vg = dot(gg, f - float3(0, 1, 1));
    const float vh = dot(gh, f - float3(1, 1, 1));

    const float value = va + u.x * (vb - va) + u.y * (vc - va) + u.z * (ve - va) +
                        u.x * u.y * (va - vb - vc + vd) + u.y * u.z * (va - vc - ve + vg) + u.z * u.x * (va - vb - ve + vf) +
                        u.x * u.y * u.z * (-va + vb + vc - vd + ve - vf - vg + vh);
    const float3 derivative = ga + u.x * (gb - ga) + u.y * (gc - ga) + u.z * (ge - ga) +
                        u.x * u.y * (ga - gb - gc + gd) + u.y * u.z * (ga - gc - ge + gg) + u.z * u.x * (ga - gb - ge + gf) +
                        u.x * u.y * u.z * (-ga + gb + gc - gd + ge - gf - gg + gh) +
                        du * (float3(vb - va, vc - va, ve - va) +
                              u.yzx * float3(va - vb - vc + vd, va - vc - ve + vg, va - vb - ve + vf) +
                              u.zxy * float3(va - vb - ve + vf, va - vb - vc + vd, va - vc - ve + vg) +
                              u.yzx * u.zxy * (-va + vb + vc - vd + ve - vf - vg + vh));
    return float4(value, derivative);
}

float3 curlNoise(float3 p)
{
    const float3 dx = noiseWithDerivatives(p).yzw;
    const float3 dy = noiseWithDerivatives(p + float3(31.416f, 47.853f, 12.793f)).yzw;
    const float3 dz = noiseWithDerivatives(p + float3(-23.119f, 15.274f, 61.537f)).yzw;
    // ψ = (Nx, Ny, Nz) の回転
    return float3(dz.y - dy.z, dx.z - dz.x, dy.x - dx.y);
}

// ==============================================================
// 出す場所 (エミッターの回転の前の形の中のずれ)。Cone は出す向きも決める
// ==============================================================
float3 spawnOffset(Emitter e, inout uint seed, inout float3 coneDirection)
{
    const uint  shape  = e.Shape;
    const float radius = e.ShapeRadius;
    // 厚み (Sphere / Disc / Ring / Cone) : 0 = 面 (ふち) だけ / 1 = 中まで全部
    const float inner = 1.0f - saturate(e.ShapeThickness);
    if (shape == SHAPE_SPHERE) return randomUnitVector(seed) * (radius * pow(lerp(inner * inner * inner, 1.0f, random01(seed)), 1.0f / 3.0f));
    if (shape == SHAPE_SHELL)  return randomUnitVector(seed) * radius;
    if (shape == SHAPE_BOX)    return (float3(random01(seed), random01(seed), random01(seed)) * 2.0f - 1.0f) * e.ShapeSize;
    if (shape == SHAPE_LINE)   return float3((random01(seed) - 0.5f) * e.ShapeSize.x, 0.0f, 0.0f);
    if (shape == SHAPE_DISC || shape == SHAPE_RING || shape == SHAPE_CONE)
    {
        // ローカルの XZ 面 (エミッターの上 = +Y に垂直)。面積で均一
        const float r   = shape == SHAPE_RING ? radius * lerp(1.0f, inner, random01(seed))
                                              : radius * sqrt(lerp(inner * inner, 1.0f, random01(seed)));
        const float phi = 2.0f * PI * random01(seed);
        const float2 xz = float2(cos(phi), sin(phi));
        if (shape == SHAPE_CONE)
        {
            // 円錐 : 中心からの距離に合わせて外へ開く (ふちで ShapeAngle)
            const float spread = radius > 0.0f ? (r / radius) * min(e.ShapeAngle, PI * 0.49f) : 0.0f;
            coneDirection = float3(xz.x * sin(spread), cos(spread), xz.y * sin(spread));
        }
        return float3(xz.x * r, 0.0f, xz.y * r);
    }
    return 0.0f.xxx;
}

// ==============================================================
// 数を数えて場所を取る (particleSim.shader と同じ。Wave の前に return しないこと)
// ==============================================================
uint appendSlot(uint counter, bool append)
{
#if defined(__SHADER_TARGET_MAJOR) && __SHADER_TARGET_MAJOR >= 6
    const uint count = WaveActiveCountBits(append);
    uint base = 0;
    if (count > 0 && WaveIsFirstLane()) g_Counters.InterlockedAdd(counter, count, base);
    base = WaveReadLaneFirst(base);
    return base + WavePrefixCountBits(append);
#else
    uint base = 0;
    if (append) g_Counters.InterlockedAdd(counter, 1, base);
    return base;
#endif
}

// エミッターごとの生きている数 (同じ Wave の粒はほとんど同じエミッター → まとめて 1 回の Atomic)
void countAlive(bool alive, uint emitter)
{
#if defined(__SHADER_TARGET_MAJOR) && __SHADER_TARGET_MAJOR >= 6
    const uint key      = alive ? emitter : 0xFFFFFFFFu;
    const uint firstKey = WaveActiveMin(key);
    const bool same     = alive && key == firstKey;
    const uint sameCount = WaveActiveCountBits(same);
    if (sameCount > 0 && WaveIsFirstLane()) InterlockedAdd(g_EmitterAlive[firstKey], sameCount);
    if (alive && !same) InterlockedAdd(g_EmitterAlive[key], 1);
#else
    if (alive) InterlockedAdd(g_EmitterAlive[emitter], 1);
#endif
}

// v5.8 VX8 : float → 大小の順が同じ uint (負は全部のビットを返す / 正は符号のビットを立てる)
uint orderedBits(float v)
{
    const uint bits = asuint(v);
    return (bits & 0x80000000u) != 0 ? ~bits : bits | 0x80000000u;
}

void boundsAtomic(uint emitter, float3 lo, float3 hi)
{
    const uint b = VFX_BOUNDS_BASE + emitter * 6;
    InterlockedMin(g_EmitterAlive[b],     orderedBits(lo.x));
    InterlockedMin(g_EmitterAlive[b + 1], orderedBits(lo.y));
    InterlockedMin(g_EmitterAlive[b + 2], orderedBits(lo.z));
    InterlockedMax(g_EmitterAlive[b + 3], orderedBits(hi.x));
    InterlockedMax(g_EmitterAlive[b + 4], orderedBits(hi.y));
    InterlockedMax(g_EmitterAlive[b + 5], orderedBits(hi.z));
}

// v5.8 VX8 : エミッターごとの粒の範囲。Wave の中のエミッターごとに 1 回ずつまとめて書く (Wave の前に return しないこと)
//   以前は countAlive と同じく最初のエミッターだけまとめ、他の粒は 1 つずつ 6 回の Interlocked (焚き火 1000 個で GPU +0.04〜0.11 ms) だった。
//   今はエミッターの数だけ回す (1 つの Wave の中は 1〜3 個がほとんど。多すぎる時は 8 回の後に残りを 1 つずつ)
void measureBounds(bool measure, uint emitter, float3 position, float radius)
{
    const float3 lo = position - radius;
    const float3 hi = position + radius;
#if defined(__SHADER_TARGET_MAJOR) && __SHADER_TARGET_MAJOR >= 6
    const float big = 3.0e38f;
    bool pending = measure;
    [loop]
    for (uint wavePass = 0; wavePass < 8; ++wavePass)
    {
        if (!WaveActiveAnyTrue(pending)) break;
        const uint key      = pending ? emitter : 0xFFFFFFFFu;
        const uint firstKey = WaveActiveMin(key);
        const bool same     = pending && key == firstKey;
        const float3 waveLo = WaveActiveMin(same ? lo : big.xxx);
        const float3 waveHi = WaveActiveMax(same ? hi : -big.xxx);
        if (WaveIsFirstLane()) boundsAtomic(firstKey, waveLo, waveHi);
        if (same) pending = false;
    }
    if (pending) boundsAtomic(emitter, lo, hi);
#else
    if (measure) boundsAtomic(emitter, lo, hi);
#endif
}

// ==============================================================
// v5.7 VX7 : イベントを書く (子のエミッター : リンクごとに 1 つ / CPU : 印があれば 1 つ)
//   子のイベント : [0] = 位置 xyz / 子のエミッター、[1] = 受け継ぐ速さ xyz / (種 の上 24bit | 数 - 1)
//   CPU のイベント : [0] = 位置 xyz / 種類、[1] = 速さ xyz / 持ち主の番号 (RHI::VfxEventRecord)
// ==============================================================
void raiseEvent(Emitter e, uint kind, float3 position, float3 velocity, uint seed)
{
    [unroll]
    for (uint k = 0; k < 4; ++k)
    {
        const uint link = e.EventLinks[k];
        if ((link & 0xFFFFu) == 0u || ((link >> 16) & 3u) != kind) continue;
        uint index = 0;
        g_Counters.InterlockedAdd(COUNTER_EVENTS, 1, index);
        if (index >= MAX_EVENTS)
        {
            g_Counters.InterlockedAdd(COUNTER_EVENTS_DROPPED, 1);
            continue;
        }
        const uint eventSeed = pcgHash(seed ^ (kind * 0x68E31DA4u) ^ (k * 0xB5297A4Du));
        g_Events[index * 2]     = uint4(asuint(position), (link & 0xFFFFu) - 1u);
        g_Events[index * 2 + 1] = uint4(asuint(velocity * e.EventInherit[k]), (eventSeed & 0xFFFFFF00u) | (link >> 24));
    }
    if ((e.EventNotify & (1u << kind)) != 0 && (g_SimFlags & FRAME_STEP) == 0)
    {
        uint index = 0;
        g_Counters.InterlockedAdd(COUNTER_CPU_EVENTS, 1, index);
        if (index < MAX_CPU_EVENTS)
        {
            g_Events[(MAX_EVENTS + index) * 2]     = uint4(asuint(position), kind);
            g_Events[(MAX_EVENTS + index) * 2 + 1] = uint4(asuint(velocity), e.EventId);
        }
    }
}

// ==============================================================
// CSVfxInit : 数を 0 にする (バッファを作った時だけ)
// ==============================================================
[numthreads(1, 1, 1)]
void CSVfxInit()
{
    g_Counters.Store4(0,  uint4(0, 0, g_Capacity, 0));
    g_Counters.Store4(16, uint4(0, 0, 0, 0));
    g_Args.Store4(ARGS_DISPATCH, uint4(0, 1, 1, 0));
    g_Args.Store4(ARGS_DRAW,     uint4(6, 0, 0, 0));
    g_Args.Store(ARGS_DRAW + 16, 0);
}

// CSVfxClearCounts : エミッターごとの数を 0 に (Dispatch(エミッターの数 / 256))
[numthreads(SIMULATE_GROUP, 1, 1)]
void CSVfxClearCounts(uint3 id : SV_DispatchThreadID)
{
    if (id.x < g_EmitterCount)
    {
        g_EmitterAlive[id.x] = 0;
        // v5.8 VX8 : 範囲 (最小は一番大きい値、最大は 0 = まだ無い)
        const uint b = VFX_BOUNDS_BASE + id.x * 6;
        g_EmitterAlive[b]     = 0xFFFFFFFFu;
        g_EmitterAlive[b + 1] = 0xFFFFFFFFu;
        g_EmitterAlive[b + 2] = 0xFFFFFFFFu;
        g_EmitterAlive[b + 3] = 0u;
        g_EmitterAlive[b + 4] = 0u;
        g_EmitterAlive[b + 5] = 0u;
    }
}

// ==============================================================
// CSVfxBegin : このフレームに出す数を決める (particleSim.shader と同じ)
// ==============================================================
[numthreads(1, 1, 1)]
void CSVfxBegin()
{
    const uint aliveIn = g_Counters.Load(COUNTER_IN);
    const uint spawn   = min(g_SpawnRequested, g_Capacity - aliveIn);
    g_Counters.Store(COUNTER_IN,        aliveIn + spawn);
    g_Counters.Store(COUNTER_OUT,       0);
    g_Counters.Store(COUNTER_VISIBLE,   0);
    g_Counters.Store(COUNTER_MESH,      0);
    g_Counters.Store4(COUNTER_EVENTS,   uint4(0, 0, 0, 0));   // v5.7 VX7 : EVENTS / DROPPED / CPU_EVENTS / EVENT_SPAWNED
    g_Counters.Store(COUNTER_SPAWNED,   spawn);
    g_Counters.Store(COUNTER_EMIT_BASE, aliveIn);
    g_Args.Store3(ARGS_DISPATCH, uint3((aliveIn + spawn + SIMULATE_GROUP - 1) / SIMULATE_GROUP, 1, 1));
}

// ==============================================================
// CSVfxEmit : 出す (1 スレッド 1 個)。スレッドの番号 → エミッター は SpawnOffset の二分探索
//   乱数の種 = エミッターの種 と「そのエミッターがこれまでに出した数 + このフレームの中の番号」
//   → 同じ種・同じ経過時間なら、同じ粒が同じ所に出る (他のエミッターの数に左右されない)
// ==============================================================
[numthreads(64, 1, 1)]
void CSVfxEmit(uint3 id : SV_DispatchThreadID)
{
    const uint spawned = g_Counters.Load(COUNTER_SPAWNED);
    uint lo = 0, hi = g_EmitterCount;
    uint index = id.x;
    if (g_SortLevels != 0)
    {
        // v5.7 VX7 : Seek の刻み : 1 つのエミッターだけ (g_SortLevels = エミッター + 1。SpawnOffset は刻みの中の場所)
        lo = g_SortLevels - 1u;
        if (id.x >= g_Emitters[lo].SpawnCount) return;
        index = g_Emitters[lo].SpawnOffset + id.x;
        if (index >= spawned) return;
    }
    else
    {
        if (id.x >= spawned) return;
        while (hi - lo > 1)
        {
            const uint mid = (lo + hi) / 2;
            if (g_Emitters[mid].SpawnOffset <= id.x) lo = mid; else hi = mid;
        }
    }
    const Emitter e = g_Emitters[lo];
    const uint local = index - e.SpawnOffset;
    const uint birth = e.SpawnBase + local;   // v5.3 : エミッターの中の生まれた番号 (Ribbon の順)
    uint seed = pcgHash(e.Seed ^ pcgHash(birth));
    const bool ribbon = e.RenderType == RENDER_RIBBON;

    Particle p;
    // v5.3 VX3 : Ribbon は動いた道の順に並べる (前の位置 → 今の位置。生まれた番号が若いほど前の位置の近く)
    //   以前 (と Sprite / Mesh) は道の上の乱数の場所
    const float pathRandom = random01(seed);
    const float pathT = ribbon ? (local + 1.0f) / max(e.SpawnCount, 1u) : pathRandom;
    const float3 origin = lerp(e.PrevPosition, e.Position, pathT);
    float3 coneDirection = float3(0.0f, 1.0f, 0.0f);
    bool  beamBreak = false;
    float beamLife  = -1.0f;
    float3 localOffset;
    if (e.Shape == SHAPE_BEAM)
    {
        // v5.3 VX3 : ビーム : 分割の数 + 1 個で 1 本 (C# が 1 本分ずつ出す)。端点の間に並べ、横へ揺らす (端は揺らさない)
        //   1 本の点は同じ寿命 (途中で切れない)。1 本目の点の前で帯を切る
        const uint segments = max((uint)e.ShapeAngle, 1u);
        const uint index    = birth % (segments + 1u);
        const uint bolt     = birth / (segments + 1u);
        const float t       = index / (float)segments;
        uint boltSeed = pcgHash(e.Seed ^ pcgHash(bolt * 7919u + 0x5BEAu));
        beamLife  = lerp(e.LifeMin, e.LifeMax, random01(boltSeed));
        beamBreak = index == 0u;
        const float3 axis = e.ShapeSize;
        const float axisLength = length(axis);
        float3 side = randomUnitVector(seed);
        if (axisLength > 1e-6f) side -= (axis / axisLength) * dot(side, axis / axisLength);
        localOffset = axis * t + side * (e.ShapeRadius * sin(PI * t));
    }
    else
    {
        localOffset = spawnOffset(e, seed, coneDirection);
    }
    const float3 offset = rotateByQuaternion(e.Rotation, localOffset);
    p.Position = (e.Shape == SHAPE_BEAM ? e.Position : origin) + offset;

    float3 direction;
    if (e.Shape == SHAPE_CONE)
    {
        direction = randomInCone(rotateByQuaternion(e.Rotation, coneDirection), e.ConeAngle, seed);
    }
    else if (e.VelocityMode == VELOCITY_OUTWARD)
    {
        const float lengthSq = dot(offset, offset);
        direction = lengthSq > 1e-12f ? offset * rsqrt(lengthSq) : randomUnitVector(seed);
    }
    else
    {
        direction = randomInCone(e.Direction, e.ConeAngle, seed);
    }
    p.Velocity = direction * lerp(e.SpeedMin, e.SpeedMax, random01(seed)) + e.Velocity;
    p.Life     = max(lerp(e.LifeMin, e.LifeMax, random01(seed)), 1e-3f);
    p.Age      = random01(seed) * g_DeltaTime;   // フレームの中で生まれた時刻を散らす
    if (ribbon) p.Age = (1.0f - pathT) * g_DeltaTime;   // v5.3 : 道の順 (前の位置の物ほど古い)
    if (beamLife >= 0.0f) { p.Life = max(beamLife, 1e-3f); p.Age = 0.0f; }
    p.Position += p.Velocity * p.Age;
    p.Emitter  = lo;
    const float sizeT = random01(seed);
    p.Size     = lerp(e.SizeMin, e.SizeMax, sizeT);
    p.Color    = packColor(lerp(unpackColor(e.ColorA), unpackColor(e.ColorB), random01(seed)));
    p.Rotation = lerp(e.RotationMin, e.RotationMax, random01(seed));
    p.AngularVelocity = lerp(e.AngularMin, e.AngularMax, random01(seed));
    const float frameRandom = random01(seed);
    p.Frame    = (e.FlipbookMode & FLIPBOOK_RANDOM_START) != 0 ? floor(frameRandom * max(e.FlipbookFrames, 1u)) : 0.0f;
    p.Random   = random01(seed);
    p.State    = 0;
    p.Reserved = 0;
    if (ribbon)
    {
        // v5.3 VX3 : 生まれた番号 / 帯を切る印 / 帯の横の向き (RenderBits の 22〜23bit : 0 カメラ / 1〜3 エミッターの X / Y / Z)
        p.State = (birth << 2) | (beamBreak ? 2u : 0u);
        const uint facing = (e.RenderBits >> 22) & 3u;
        if (facing != 0)
        {
            const float3 axes[3] = { float3(1, 0, 0), float3(0, 1, 0), float3(0, 0, 1) };
            p.Reserved = packAxis(rotateByQuaternion(e.Rotation, axes[facing - 1]));
        }
    }
    p.Seed     = seed;

    VFX_STORE(g_ParticlesIn, g_Counters.Load(COUNTER_EMIT_BASE) + index, g_Capacity, p);
    if ((g_SimFlags & FRAME_EVENTS) != 0) raiseEvent(e, EVENT_BIRTH, p.Position, p.Velocity, p.Seed);   // v5.7 VX7
}

// ==============================================================
// 衝突 : シーンの深度 (particleSim.shader と同じ考え)。戻り値 : 当たった
// ==============================================================
float3 depthToWorld(int2 pixel, float depth)
{
    const float2 ndc   = float2((pixel.x + 0.5f) * g_InvScreenSize.x * 2.0f - 1.0f, 1.0f - (pixel.y + 0.5f) * g_InvScreenSize.y * 2.0f);
    const float4 world = mul(float4(ndc, depth, 1.0f), g_InvViewProj);
    return world.xyz / world.w;
}

void respond(inout Particle p, float3 n, float restitution, float friction);   // v5.6 VX6 (下)

bool collideWithDepth(inout Particle p, float restitution, float friction)
{
    const float4 viewPos = mul(float4(p.Position, 1.0f), g_ViewMatrix);
    if (viewPos.z <= 0.0f) return false;
    const float4 clip = mul(viewPos, g_ProjectionMatrix);
    const float2 ndc  = clip.xy / clip.w;
    if (any(abs(ndc) >= 1.0f)) return false;

    uint width, height;
    g_SceneDepth.GetDimensions(width, height);
    const int2 pixel = int2(float2(ndc.x * 0.5f + 0.5f, 0.5f - ndc.y * 0.5f) * float2(width, height));
    const float depth = g_SceneDepth.Load(int3(pixel, 0));
    if (depth >= 1.0f) return false;

    const float3 surface  = depthToWorld(pixel, depth);
    const float  surfaceZ = mul(float4(surface, 1.0f), g_ViewMatrix).z;
    if (viewPos.z < surfaceZ || viewPos.z > surfaceZ + g_CollisionThickness) return false;

    const int2 dx = int2(pixel.x + 1 < (int)width  ? 1 : -1, 0);
    const int2 dy = int2(0, pixel.y + 1 < (int)height ? 1 : -1);
    const float3 px = depthToWorld(pixel + dx, g_SceneDepth.Load(int3(pixel + dx, 0))) - surface;
    const float3 py = depthToWorld(pixel + dy, g_SceneDepth.Load(int3(pixel + dy, 0))) - surface;
    float3 n = cross(py * dy.y, px * dx.x);
    const float lengthSq = dot(n, n);
    if (lengthSq < 1e-12f) return false;
    n *= rsqrt(lengthSq);
    if (dot(n, g_CameraPosition - surface) < 0.0f) n = -n;

    respond(p, n, restitution, friction);
    p.Position = surface + n * 0.01f;
    return true;
}

// ==============================================================
// v5.6 VX6 : 当たりと力の世界 (g_World。C# の VisualEffectSystem が毎フレーム送る)
//   [0]             : (Collider の数, 力の場の数, 体積の数, 0) (uint)
//   Collider 4 個   : [0] 中心 xyz / 形 (uint 0 球 / 1 箱 / 2 カプセル)  [1] 回転 (四元数)  [2] 球 x = 半径 / 箱 xyz = 半分の大きさ / カプセル x = 半径・y = 円柱の半分の高さ
//   力の場 4 個      : [0] 中心 xyz / 種類 (uint 下 8bit : 0 風 / 1 引き寄せ / 2 渦、8〜15bit 範囲 : 0 球 / 1 箱 / 2 どこでも)
//                     [1] 回転  [2] 球 x = 半径 / 箱 xyz = 半分の大きさ、w = 強さ (m/s^2)  [3] x = 端で弱める割合 (0〜1) / y = 渦の中へ引く強さ
//   体積 6 個        : [0〜2] 世界 → マスの座標 (行。0〜解像度 - 1 がマスの中心)  [3] 解像度 xyz / 中身の始め (uint)
//                     [4] マス → 世界の回転 (四元数。面の向きを戻す)  [5] x = マス 1 つの長さ (m) / y = 種類 (0 SDF / 1 ベクトル場)
// ==============================================================
static const uint WORLD_HEADER = 1;
uint   worldColliderCount() { return asuint(g_World[0].x); }
uint   worldFieldCount()    { return asuint(g_World[0].y); }
uint   worldVolumeCount()   { return asuint(g_World[0].z); }
uint   worldFieldBase()     { return WORLD_HEADER + worldColliderCount() * 4u; }
uint   worldVolumeBase()    { return worldFieldBase() + worldFieldCount() * 4u; }
float4 quatConjugate(float4 q) { return float4(-q.xyz, q.w); }

// 当たった時の速さ : 面に入る向きなら、面に沿う分を (1 - 摩擦) 倍、面の向きを反発の分だけ返す
void respond(inout Particle p, float3 n, float restitution, float friction)
{
    const float vn = dot(p.Velocity, n);
    if (vn >= 0.0f) return;
    const float3 normalPart = n * vn;
    p.Velocity = (p.Velocity - normalPart) * saturate(1.0f - friction) - normalPart * restitution;
}

// Collider の形 (球 / 箱 / カプセル)。粒の半径 radius で面の外へ押し出す
bool collideWithColliders(inout Particle p, float radius, float restitution, float friction)
{
    bool hit = false;
    const uint count = worldColliderCount();
    for (uint i = 0; i < count; ++i)
    {
        const uint   b  = WORLD_HEADER + i * 4u;
        const float4 c0 = g_World[b];
        const float4 c1 = g_World[b + 1];
        const float4 c2 = g_World[b + 2];
        const uint type = asuint(c0.w);
        const float3 local = rotateByQuaternion(quatConjugate(c1), p.Position - c0.xyz);
        float3 moved;
        float3 normalLocal;
        if (type == 1u)
        {
            // 箱 : 外なら一番近い点から、中なら一番近い面へ
            const float3 h = c2.xyz;
            const float3 q = clamp(local, -h, h);
            const float3 delta = local - q;
            const float  dist2 = dot(delta, delta);
            if (dist2 > 1e-12f)
            {
                if (dist2 >= radius * radius) continue;
                const float dist = sqrt(dist2);
                normalLocal = delta / dist;
                moved = q + normalLocal * radius;
            }
            else
            {
                const float3 d = h - abs(local);
                const float3 s = float3(local.x >= 0.0f ? 1.0f : -1.0f, local.y >= 0.0f ? 1.0f : -1.0f, local.z >= 0.0f ? 1.0f : -1.0f);
                if (d.x <= d.y && d.x <= d.z)      normalLocal = float3(s.x, 0.0f, 0.0f);
                else if (d.y <= d.z)               normalLocal = float3(0.0f, s.y, 0.0f);
                else                               normalLocal = float3(0.0f, 0.0f, s.z);
                moved = local * (1.0f - abs(normalLocal)) + normalLocal * (abs(normalLocal) * (h + radius));
            }
        }
        else
        {
            // 球 / カプセル (線分の一番近い点からの距離)
            const float3 center = type == 2u ? float3(0.0f, clamp(local.y, -c2.y, c2.y), 0.0f) : 0.0f.xxx;
            const float3 delta  = local - center;
            const float  limit  = c2.x + radius;
            const float  dist2  = dot(delta, delta);
            if (dist2 >= limit * limit) continue;
            const float dist = sqrt(dist2);
            normalLocal = dist > 1e-6f ? delta / dist : float3(0.0f, 1.0f, 0.0f);
            moved = center + normalLocal * limit;
        }
        p.Position = c0.xyz + rotateByQuaternion(c1, moved);
        respond(p, rotateByQuaternion(c1, normalLocal), restitution, friction);
        hit = true;
    }
    return hit;
}

// 体積の 1 マス (half4)
float4 loadVoxel(uint offset, uint3 res, uint3 i)
{
    const uint2 v = g_Volumes[offset + i.x + res.x * (i.y + res.y * i.z)];
    return float4(f16tof32(v.x), f16tof32(v.x >> 16), f16tof32(v.y), f16tof32(v.y >> 16));
}

// 体積の 8 マスを混ぜる (wrap = 繰り返す / そうでなければ端で止める)
float4 sampleVolume(uint offset, uint3 res, float3 g, bool wrap)
{
    const float3 top = float3(res) - 1.0f;
    if (!wrap) g = clamp(g, 0.0f, top);
    const float3 fl = floor(g);
    const float3 f  = g - fl;
    int3 i0 = int3(fl);
    int3 i1 = i0 + 1;
    if (wrap)
    {
        i0 = ((i0 % int3(res)) + int3(res)) % int3(res);
        i1 = ((i1 % int3(res)) + int3(res)) % int3(res);
    }
    else i1 = min(i1, int3(res) - 1);
    const uint3 a = uint3(i0);
    const uint3 c = uint3(i1);
    const float4 v000 = loadVoxel(offset, res, uint3(a.x, a.y, a.z)), v100 = loadVoxel(offset, res, uint3(c.x, a.y, a.z));
    const float4 v010 = loadVoxel(offset, res, uint3(a.x, c.y, a.z)), v110 = loadVoxel(offset, res, uint3(c.x, c.y, a.z));
    const float4 v001 = loadVoxel(offset, res, uint3(a.x, a.y, c.z)), v101 = loadVoxel(offset, res, uint3(c.x, a.y, c.z));
    const float4 v011 = loadVoxel(offset, res, uint3(a.x, c.y, c.z)), v111 = loadVoxel(offset, res, uint3(c.x, c.y, c.z));
    return lerp(lerp(lerp(v000, v100, f.x), lerp(v010, v110, f.x), f.y),
                lerp(lerp(v001, v101, f.x), lerp(v011, v111, f.x), f.y), f.z);
}

// SDF の体積 v の格子の外までの距離 (m)。距離はこれより短くならない (格子の端は余白の分だけ外 = 正)
float sdfLowerBound(uint v, float3 position)
{
    const uint b = worldVolumeBase() + v * 6u;
    const float3 grid = float3(dot(g_World[b].xyz, position) + g_World[b].w,
                               dot(g_World[b + 1].xyz, position) + g_World[b + 1].w,
                               dot(g_World[b + 2].xyz, position) + g_World[b + 2].w);
    const uint4 r = asuint(g_World[b + 3]);
    return length(grid - clamp(grid, 0.0f, float3(r.xyz) - 1.0f)) * g_World[b + 5].x;
}

// SDF の体積 v の距離 (m。中は負) と面の向き (世界)
void sdfQuery(uint v, float3 position, out float dist, out float3 n)
{
    const uint b = worldVolumeBase() + v * 6u;
    const float3 grid = float3(dot(g_World[b].xyz, position) + g_World[b].w,
                               dot(g_World[b + 1].xyz, position) + g_World[b + 1].w,
                               dot(g_World[b + 2].xyz, position) + g_World[b + 2].w);
    const uint4 r = asuint(g_World[b + 3]);
    const float3 clamped = clamp(grid, 0.0f, float3(r.xyz) - 1.0f);
    const float3 outside = grid - clamped;
    const float  away    = length(outside);
    const float4 s = sampleVolume(r.w, r.xyz, clamped, false);
    float3 nl = away > 0.5f ? outside / away : s.xyz;
    dist = (s.w + away) * g_World[b + 5].x;
    n = rotateByQuaternion(g_World[b + 4], nl);
    const float len2 = dot(n, n);
    n = len2 > 1e-10f ? n * rsqrt(len2) : float3(0.0f, 1.0f, 0.0f);
}

bool collideWithSdf(inout Particle p, float radius, float restitution, float friction)
{
    bool hit = false;
    const uint count = worldVolumeCount();
    for (uint v = 0; v < count; ++v)
    {
        if (g_World[worldVolumeBase() + v * 6u + 5].y != 0.0f) continue;   // ベクトル場
        if (sdfLowerBound(v, p.Position) >= radius) continue;              // 格子の外で遠い (マスを読まない)
        float dist;
        float3 n;
        sdfQuery(v, p.Position, dist, n);
        if (dist >= radius) continue;
        p.Position += n * (radius - dist);
        respond(p, n, restitution, friction);
        hit = true;
    }
    return hit;
}

// SDF の面へ引き寄せる (一番近い面。ばね + 面の向きの速さを抑える)
void conformToSdf(inout Particle p, float strength, float dt)
{
    const uint count = worldVolumeCount();
    float best = 1e30f;
    float3 bestN = 0.0f.xxx;
    for (uint v = 0; v < count; ++v)
    {
        if (g_World[worldVolumeBase() + v * 6u + 5].y != 0.0f) continue;
        if (sdfLowerBound(v, p.Position) >= abs(best)) continue;           // 今の一番近い物より遠い (マスを読まない)
        float dist;
        float3 n;
        sdfQuery(v, p.Position, dist, n);
        if (abs(dist) < abs(best)) { best = dist; bestN = n; }
    }
    if (best > 1e29f) return;
    const float vn = dot(p.Velocity, bestN);
    p.Velocity += (-bestN * best * strength - bestN * vn * (2.0f * sqrt(strength))) * dt;
}

// ベクトル場の体積 v (世界の位置 / 1 つ分の大きさ で繰り返す)
float3 sampleVectorField(uint v, float3 position, float scale)
{
    if (v >= worldVolumeCount()) return 0.0f.xxx;
    const uint b = worldVolumeBase() + v * 6u;
    const uint4 r = asuint(g_World[b + 3]);
    return sampleVolume(r.w, r.xyz, position / max(scale, 1e-3f) * float3(r.xyz), true).xyz;
}

// 力の場 (VfxForceField) の加速度の合計
float3 forceFieldAcceleration(float3 position)
{
    float3 sum = 0.0f.xxx;
    const uint count = worldFieldCount();
    const uint base  = worldFieldBase();
    for (uint i = 0; i < count; ++i)
    {
        const uint   b  = base + i * 4u;
        const float4 f0 = g_World[b];
        const float4 f1 = g_World[b + 1];
        const float4 f2 = g_World[b + 2];
        const float4 f3 = g_World[b + 3];
        const uint kind  = asuint(f0.w) & 0xFFu;
        const uint shape = (asuint(f0.w) >> 8) & 0xFFu;
        const float3 offset = position - f0.xyz;
        const float3 local  = rotateByQuaternion(quatConjugate(f1), offset);
        float t = 0.0f;   // 0 = 真ん中 / 1 = 端
        if (shape == 0u)
        {
            t = length(local) / max(f2.x, 1e-4f);
            if (t > 1.0f) continue;
        }
        else if (shape == 1u)
        {
            const float3 q = abs(local) / max(f2.xyz, 1e-4f.xxx);
            t = max(q.x, max(q.y, q.z));
            if (t > 1.0f) continue;
        }
        const float weight = f2.w * (1.0f - saturate(f3.x) * saturate(t));
        if (kind == 0u)
        {
            sum += rotateByQuaternion(f1, float3(0.0f, 0.0f, 1.0f)) * weight;   // 風 : 場の前 (+Z)
        }
        else if (kind == 1u)
        {
            const float len = length(offset);
            if (len > 1e-4f) sum -= offset / len * weight;                       // 引き寄せ (負なら押し出す)
        }
        else
        {
            const float3 axis   = rotateByQuaternion(f1, float3(0.0f, 1.0f, 0.0f));   // 渦 : 場の上 (+Y) の周り
            const float3 radial = offset - axis * dot(offset, axis);
            const float  len    = length(radial);
            if (len > 1e-4f) sum += normalize(cross(axis, radial)) * weight - radial / len * f3.y;
        }
    }
    return sum;
}

// ==============================================================
// 描画用 48byte (vfxDraw.shader の VSVfx が読む)
//   [0] 位置 xyz / 大きさ x   [1] 色 (half4) / 大きさ y / 回転   [2] 速度 (half3。.y の上 16bit は v5.4 の Extra) / フリップブックのコマ / RenderBits
// ==============================================================
void storeDrawData(uint slot, Particle p, float2 size, float4 color, float frame, uint renderBits, uint extra)
{
    g_DrawData[slot * 3]     = uint4(asuint(p.Position), asuint(size.x));
    g_DrawData[slot * 3 + 1] = uint4(packColor(color), asuint(size.y), asuint(p.Rotation));
    g_DrawData[slot * 3 + 2] = uint4(f32tof16(p.Velocity.x) | (f32tof16(p.Velocity.y) << 16), f32tof16(p.Velocity.z) | (extra << 16), asuint(frame), renderBits);
}

// v5.2 : プレビューの床 (平面 y = g_PreviewFloorY) で当たる
bool collideWithFloor(inout Particle p, float restitution, float friction)
{
    if (p.Position.y >= g_PreviewFloorY || p.Velocity.y >= 0.0f) return false;
    p.Position.y = g_PreviewFloorY + 0.005f;
    respond(p, float3(0.0f, 1.0f, 0.0f), restitution, friction);
    return true;
}

// この粒のエミッターの時間の刻み (v5.2 : プレビューは窓の速さ / 一時停止)
float emitterDeltaTime(Emitter e)
{
    if ((g_SimFlags & FRAME_STEP) != 0 && (e.Flags & VFX_EMITTER_SEEK) == 0) return 0.0f;   // v5.7 VX7 : Seek の刻みでは止める
    return (e.Flags & VFX_EMITTER_TIME_SCALE) != 0 ? g_DeltaTime * max(f16tof32(e.Flags >> 16), 0.0f) : g_DeltaTime;
}

bool isVisible(float4 viewPos, float radius)
{
    const float4 clip = mul(viewPos, g_ProjectionMatrix);
    const float2 margin = radius * float2(g_ProjectionMatrix[0][0], g_ProjectionMatrix[1][1]);
    return viewPos.z > -radius &&
           abs(clip.x) <= clip.w + margin.x &&
           abs(clip.y) <= clip.w + margin.y;
}

// ==============================================================
// CSVfxSimulate : 動かす / 生死を分ける (1 スレッド 1 個。DispatchIndirect)
// ==============================================================
[numthreads(SIMULATE_GROUP, 1, 1)]
void CSVfxSimulate(uint3 id : SV_DispatchThreadID)
{
    const uint count = g_Counters.Load(COUNTER_IN);
    const bool valid = id.x < count;
    bool  alive   = false;
    bool  visible = false;
    float key     = 0.0f;
    float2 drawSize  = 0.0f.xx;
    float4 drawColor = 0.0f.xxxx;
    float  drawFrame = 0.0f;
    uint   renderBits = 0;
    uint   drawExtra  = 0;   // v5.4 VX4 : 光 / 歪み / 自分のシェーダー (RenderExtra の下 16bit。vfxDraw.shader の Extra)
    Particle p = (Particle)0;
    bool preview = false;

    if (valid)
    {
        VFX_LOAD(g_ParticlesIn, id.x, g_Capacity, p);
        // 以前は g_DeltaTime だけだった (v5.2 : エミッターごとの時間の速さ)
        const Emitter e = g_Emitters[p.Emitter];
        const float dt = emitterDeltaTime(e);
        preview = (e.Flags & VFX_EMITTER_PREVIEW) != 0;
        p.Age += dt;
        alive = p.Age < p.Life;
        // v5.7 VX7 : Seek の刻みで止める粒 (他のエフェクト) は動かさない
        const bool frozen = (g_SimFlags & FRAME_STEP) != 0 && (e.Flags & VFX_EMITTER_SEEK) == 0;
        const bool killed = (e.Flags & VFX_EMITTER_KILL) != 0;
        if (killed) alive = false;
        const bool events = (g_SimFlags & FRAME_EVENTS) != 0 && !frozen && !killed;
        if (alive)
        {
            const bool stuck = (p.State & 1u) != 0;

            if (!stuck && !frozen)
            {
                p.Velocity += e.Gravity * dt;
                if ((e.Flags & VFX_EMITTER_TURBULENCE) != 0)
                {
                    // G (particleSim.shader) の Turbulence と同じ式 (ParticleEmitter から変換した物が同じに動くように)。時間はエフェクトの時間
                    const float phase = (p.Seed & 0xFFFFu) * (1.0f / 65536.0f) * 6.2831853f;
                    const float3 q = p.Position * 0.9f + e.Time * float3(0.7f, 1.1f, 0.9f);
                    const float3 field = float3(sin(q.y * 1.7f + q.z * 0.6f + phase),
                                                sin(q.z * 1.3f + q.x * 0.8f + phase * 1.3f),
                                                sin(q.x * 1.5f + q.y * 0.7f + phase * 0.7f));
                    p.Velocity += field * (e.Turbulence * dt);
                }
                if ((e.Flags & VFX_EMITTER_NOISE) != 0)
                {
                    const float3 q = p.Position * e.NoiseFrequency + float3(0.0f, -e.Time * e.NoiseScroll, 0.0f);
                    p.Velocity += curlNoise(q) * (e.NoiseStrength * dt);
                }
                // v5.6 VX6 : 力の場 / ベクトル場 / SDF の面へ (プレビューの粒は世界の物を受けない)
                if (!preview)
                {
                    if (e.ForceFieldScale != 0.0f) p.Velocity += forceFieldAcceleration(p.Position) * (e.ForceFieldScale * dt);
                    if (e.VectorField != 0u)       p.Velocity += sampleVectorField(e.VectorField - 1u, p.Position, e.VectorFieldScale) * (e.VectorFieldStrength * dt);
                    if (e.ConformStrength > 0.0f)  conformToSdf(p, e.ConformStrength, dt);
                }
                p.Velocity *= exp(-e.Drag * dt);
                p.Position += p.Velocity * dt;
                p.Rotation += p.AngularVelocity * dt;

                // プレビューの粒は床で、シーンの粒は深度 / Collider / SDF で当たる (v5.6 : CollideFlags で選ぶ。以前は深度だけ)
                if ((e.Flags & VFX_EMITTER_COLLIDE) != 0)
                {
                    bool hit = false;
                    if (preview) hit = collideWithFloor(p, e.Restitution, e.Friction);
                    else
                    {
                        if ((e.CollideFlags & COLLIDE_DEPTH) != 0 && (g_SimFlags & FRAME_COLLISION) != 0 && collideWithDepth(p, e.Restitution, e.Friction)) hit = true;
                        if ((e.CollideFlags & COLLIDE_COLLIDERS) != 0 && collideWithColliders(p, max(e.CollideRadius, 0.001f), e.Restitution, e.Friction)) hit = true;
                        if ((e.CollideFlags & COLLIDE_SDF) != 0 && collideWithSdf(p, max(e.CollideRadius, 0.001f), e.Restitution, e.Friction)) hit = true;
                    }
                    if (hit)
                    {
                        if (events) raiseEvent(e, EVENT_COLLISION, p.Position, p.Velocity, p.Seed);   // v5.7 VX7
                        if (e.CollisionMode == COLLISION_KILL) alive = false;
                        else if (e.CollisionMode == COLLISION_STICK) { p.Velocity = 0.0f.xxx; p.State |= 1u; }
                    }
                }
            }

            if (alive)
            {
                const float t = saturate(p.Age / p.Life);
                drawSize  = p.Size * sampleCurve(e.SizeCurve, t);
                drawColor = unpackColor(p.Color) * sampleGradient(e.ColorGradient, t);
                renderBits = e.RenderBits;
                // フリップブック : コマ (小数。描く時に前後のコマを混ぜられる)
                const uint frames = max(e.FlipbookFrames, 1u);
                const uint mode   = e.FlipbookMode & 0xFFu;
                if (mode == FLIPBOOK_OVERLIFE)  drawFrame = p.Frame + t * frames * max(e.FlipbookRate, 0.0f);
                else if (mode == FLIPBOOK_FPS)  drawFrame = p.Frame + p.Age * e.FlipbookRate;
                else                            drawFrame = p.Frame;
                // 寿命の最後のコマ (OverLife で 1 回) は最後で止める (0 に戻らない)
                if (mode == FLIPBOOK_OVERLIFE && e.FlipbookRate <= 1.0f) drawFrame = min(drawFrame, frames - 1e-3f);
                drawFrame = drawFrame - floor(drawFrame / frames) * frames;
                drawExtra = e.RenderExtra & 0xFFFFu;
                if ((drawExtra & 3u) == 3u) drawFrame = t;   // v5.4 : 自分のシェーダーの粒は [2].z = 寿命の割合 (ParticleAge)
                // 速度の向きの四角 : 長さに 速さ × StretchScale を足す
                if (e.RenderType == RENDER_SPRITE && ((renderBits >> 22) & 3u) == FACING_VELOCITY) drawSize.y += length(p.Velocity) * e.StretchScale;

                if (e.RenderType == RENDER_RIBBON)
                {
                    // v5.3 VX3 : Ribbon : 生まれた番号のリングの場所へ書く (同じ場所の 2 個目は無い : 容量より古い物は書かない)。四角の一覧には入れない
                    const uint birth = p.State >> 2;
                    const uint next  = e.SpawnBase + e.SpawnCount;
                    const uint capacity = 1u << e.RibbonShift;
                    if (e.RibbonShift > 0 && drawColor.a > 0.0f && next - 1u - birth < capacity && (e.Flags & VFX_EMITTER_HIDDEN) == 0)
                    {
                        const uint ribbonSlot = e.RibbonBase + (birth & (capacity - 1u));
                        const uint flags = ((p.State & 2u) != 0 ? RIBBON_BREAK : 0u) | (preview ? RIBBON_PREVIEW : 0u) | (e.RibbonShift << 4) | (drawExtra << 16);
                        g_Ribbon[ribbonSlot * 3]     = uint4(asuint(p.Position), asuint(drawSize.x));
                        g_Ribbon[ribbonSlot * 3 + 1] = uint4(packColor(drawColor), birth, g_RibbonStamp);
                        g_Ribbon[ribbonSlot * 3 + 2] = uint4(p.Reserved, asuint(t), flags, renderBits);
                    }
                }
                else if (preview)
                {
                    // プレビュー : 窓のカメラは別なので落とさない (数は少ない)。並べ替えの鍵は窓のカメラからの距離
                    key = max(distance(p.Position, g_PreviewCamera), 1e-6f);
                    visible = drawColor.a > 0.0f;
                }
                else
                {
                    const float4 viewPos = mul(float4(p.Position, 1.0f), g_ViewMatrix);
                    key = max(viewPos.z, 1e-6f);
                    visible = drawColor.a > 0.0f && isVisible(viewPos, max(drawSize.x, drawSize.y));
                }
            }
        }
        if (!alive && events) raiseEvent(e, EVENT_DEATH, p.Position, p.Velocity, p.Seed);   // v5.7 VX7 : 寿命 / 当たって消えた
    }

    // v5.3 VX3 : Ribbon は四角の一覧に入れない (上でリングに書いた)。Mesh は別の一覧 (並べない。深度で前後を決める)
    uint renderType = RENDER_SPRITE;
    uint emitterFlags = 0;
    if (valid)
    {
        renderType   = g_Emitters[p.Emitter].RenderType;
        emitterFlags = g_Emitters[p.Emitter].Flags;
    }
    if (renderType == RENDER_RIBBON) visible = false;
    if ((emitterFlags & VFX_EMITTER_HIDDEN) != 0) visible = false;   // v5.8 VX8 : 画面の外 / 遠い / 予算
    measureBounds(alive && (emitterFlags & VFX_EMITTER_BOUNDS) != 0, p.Emitter, p.Position, max(max(p.Size.x, p.Size.y), 0.0f));   // v5.8 VX8
    const bool mesh   = visible && renderType == RENDER_MESH;
    const bool sprite = visible && !mesh;

    countAlive(alive, p.Emitter);
    const uint slot = appendSlot(COUNTER_OUT, alive);
    if (alive) VFX_STORE(g_ParticlesOut, slot, g_Capacity, p);
    if (alive && (g_SimFlags & FRAME_ATTRIBUTES) != 0)
    {
        // v5.5 VX5 : 自分の値も同じ場所へ詰める
        g_AttrOut[slot]              = g_AttrIn[id.x];
        g_AttrOut[g_Capacity + slot] = g_AttrIn[g_Capacity + id.x];
    }
    const uint visibleSlot = appendSlot(COUNTER_VISIBLE, sprite);
    if (sprite)
    {
        storeDrawData(slot, p, drawSize, drawColor, drawFrame, renderBits, drawExtra);
        g_KeyList[visibleSlot] = uint2(asuint(key), slot | (preview ? PREVIEW_SLOT_BIT : 0u));
    }
    const uint meshSlot = appendSlot(COUNTER_MESH, mesh);
    if (mesh && meshSlot < MAX_MESH_PARTICLES)
    {
        // Mesh : 描画用の [2].z は粒の種 (回る軸の乱数)
        storeDrawData(slot, p, drawSize, drawColor, asfloat(p.Seed), renderBits, drawExtra);
        g_MeshList[meshSlot] = uint2(asuint(key), slot | (preview ? PREVIEW_SLOT_BIT : 0u));
    }
}

// ==============================================================
// v5.7 VX7 : CSVfxEventEmit : 子のエミッターの粒を出す (1 スレッド = イベント 1 つ。Simulate の後、Finish の前)
//   出した粒は次のフレームから動いて描かれる (このフレームは出力の池に足すだけ)。生まれた番号 (Ribbon) / グラフの Initialize は無い
// ==============================================================
[numthreads(64, 1, 1)]
void CSVfxEventEmit(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= min(g_Counters.Load(COUNTER_EVENTS), MAX_EVENTS)) return;
    const uint4 a = g_Events[id.x * 2];
    const uint4 b = g_Events[id.x * 2 + 1];
    const uint childIndex = a.w;
    if (childIndex >= g_EmitterCount) return;
    const Emitter e = g_Emitters[childIndex];
    const uint count = (b.w & 0xFFu) + 1u;
    uint base = 0;
    g_Counters.InterlockedAdd(COUNTER_OUT, count, base);
    if (base >= g_Capacity) return;
    const uint written = min(count, g_Capacity - base);
    g_Counters.InterlockedAdd(COUNTER_EVENT_SPAWNED, written);
    InterlockedAdd(g_EmitterAlive[childIndex], written);
    const float3 origin  = asfloat(a.xyz);
    const float3 inherit = asfloat(b.xyz);
    const bool attributes = (g_SimFlags & FRAME_ATTRIBUTES) != 0;
    for (uint i = 0; i < written; ++i)
    {
        uint seed = pcgHash((b.w & 0xFFFFFF00u) ^ pcgHash(i + 0x51EDu));
        float3 coneDirection = float3(0.0f, 1.0f, 0.0f);
        const float3 offset = rotateByQuaternion(e.Rotation, e.Shape == SHAPE_BEAM ? 0.0f.xxx : spawnOffset(e, seed, coneDirection));
        float3 direction;
        if (e.Shape == SHAPE_CONE) direction = randomInCone(rotateByQuaternion(e.Rotation, coneDirection), e.ConeAngle, seed);
        else if (e.VelocityMode == VELOCITY_OUTWARD)
        {
            const float lengthSq = dot(offset, offset);
            direction = lengthSq > 1e-12f ? offset * rsqrt(lengthSq) : randomUnitVector(seed);
        }
        else direction = randomInCone(e.Direction, e.ConeAngle, seed);
        Particle p;
        p.Position = origin + offset;
        p.Velocity = direction * lerp(e.SpeedMin, e.SpeedMax, random01(seed)) + inherit;
        p.Life     = max(lerp(e.LifeMin, e.LifeMax, random01(seed)), 1e-3f);
        p.Age      = 0.0f;
        p.Emitter  = childIndex;
        p.Size     = lerp(e.SizeMin, e.SizeMax, random01(seed));
        p.Color    = packColor(lerp(unpackColor(e.ColorA), unpackColor(e.ColorB), random01(seed)));
        p.Rotation = lerp(e.RotationMin, e.RotationMax, random01(seed));
        p.AngularVelocity = lerp(e.AngularMin, e.AngularMax, random01(seed));
        const float frameRandom = random01(seed);
        p.Frame    = (e.FlipbookMode & FLIPBOOK_RANDOM_START) != 0 ? floor(frameRandom * max(e.FlipbookFrames, 1u)) : 0.0f;
        p.Random   = random01(seed);
        p.State    = 0;
        p.Reserved = 0;
        p.Seed     = seed;
        VFX_STORE(g_ParticlesOut, base + i, g_Capacity, p);
        if (attributes)
        {
            g_AttrOut[base + i]              = 0u.xxxx;
            g_AttrOut[g_Capacity + base + i] = 0u.xxxx;
        }
    }
}

// ==============================================================
// CSVfxFinish : 描画の引数 (particleSim.shader と同じ)
// ==============================================================
[numthreads(1, 1, 1)]
void CSVfxFinish()
{
    const uint alive = min(g_Counters.Load(COUNTER_OUT), g_Capacity);   // v5.7 : 子の粒は容量を越えて数えることがある (書いていない)
    g_Counters.Store(COUNTER_IN,   alive);
    g_Counters.Store(COUNTER_OUT,  0);
    g_Counters.Store(COUNTER_FREE, g_Capacity - alive);
    g_Args.Store4(ARGS_DRAW, uint4(6, g_Counters.Load(COUNTER_VISIBLE), 0, 0));
    // v5.3 VX3 : Mesh の粒の数 (メッシュの種類ごとの引数の InstanceCount。違う種類の粒は頂点シェーダーが消す)
    const uint meshes = min(g_Counters.Load(COUNTER_MESH), MAX_MESH_PARTICLES);
    for (uint m = 0; m < 4; ++m) g_Args.Store(ARGS_MESH + m * ARGS_MESH_STRIDE + 4, meshes);
}

// ==============================================================
// ソート (particleSim.shader と同じ。名前だけ CSVfx*)
// ==============================================================
static const uint SORT_THREADS    = 1024;
static const uint SORT_PER_THREAD = SORT_GROUP / SORT_THREADS;
static const uint SORT_STEP_MAX   = 16;

groupshared uint2 gs_Sort[SORT_GROUP];

void compareSwap(inout uint2 a, inout uint2 b, bool descending)
{
    if ((a.x < b.x) == descending)
    {
        const uint2 t = a;
        a = b;
        b = t;
    }
}

uint2 loadSortItem(uint index, uint count)
{
    if (index >= count) return uint2(0, 0);
    return g_KeyList[index];
}

void sortInGroup(uint localIndex, uint groupBase, uint k, uint startJ)
{
    for (uint j = startJ; j > 0; j >>= 1)
    {
        GroupMemoryBarrierWithGroupSync();
        [unroll]
        for (uint p = 0; p < SORT_PER_THREAD / 2; ++p)
        {
            const uint q = localIndex + p * SORT_THREADS;
            const uint i = ((q & ~(j - 1)) << 1) | (q & (j - 1));
            uint2 a = gs_Sort[i];
            uint2 b = gs_Sort[i + j];
            compareSwap(a, b, ((groupBase + i) & k) == 0);
            gs_Sort[i]     = a;
            gs_Sort[i + j] = b;
        }
    }
    GroupMemoryBarrierWithGroupSync();
}

[numthreads(SORT_THREADS, 1, 1)]
void CSVfxSortLocal(uint3 groupId : SV_GroupID, uint3 localId : SV_GroupThreadID)
{
    const uint count = g_Counters.Load(COUNTER_VISIBLE);
    const uint base  = groupId.x * SORT_GROUP;
    const uint t     = localId.x;
    [unroll]
    for (uint e = 0; e < SORT_PER_THREAD; ++e) gs_Sort[t + e * SORT_THREADS] = loadSortItem(base + t + e * SORT_THREADS, count);
    for (uint k = 2; k <= SORT_GROUP; k <<= 1)
    {
        sortInGroup(t, base, k, k >> 1);
    }
    [unroll]
    for (uint e2 = 0; e2 < SORT_PER_THREAD; ++e2) g_SortedList[base + t + e2 * SORT_THREADS] = gs_Sort[t + e2 * SORT_THREADS];
}

[numthreads(SIMULATE_GROUP, 1, 1)]
void CSVfxSortStep(uint3 id : SV_DispatchThreadID)
{
    const uint levels = g_SortLevels;
    const uint n      = 1u << levels;
    const uint s      = g_SortJ >> (levels - 1);
    const uint base = ((id.x & ~(s - 1)) << levels) | (id.x & (s - 1));
    const bool descending = (base & g_SortK) == 0;

    uint2 v[SORT_STEP_MAX];
    [unroll]
    for (uint c = 0; c < SORT_STEP_MAX; ++c)
    {
        if (c < n) v[c] = g_SortedList[base + c * s];
    }
    [unroll]
    for (uint d = SORT_STEP_MAX / 2; d > 0; d >>= 1)
    {
        if (d < n)
        {
            [unroll]
            for (uint c2 = 0; c2 < SORT_STEP_MAX; ++c2)
            {
                if (c2 < n && (c2 & d) == 0) compareSwap(v[c2], v[c2 + d], descending);
            }
        }
    }
    [unroll]
    for (uint c3 = 0; c3 < SORT_STEP_MAX; ++c3)
    {
        if (c3 < n) g_SortedList[base + c3 * s] = v[c3];
    }
}

[numthreads(SORT_THREADS, 1, 1)]
void CSVfxSortMerge(uint3 groupId : SV_GroupID, uint3 localId : SV_GroupThreadID)
{
    const uint base = groupId.x * SORT_GROUP;
    const uint t    = localId.x;
    [unroll]
    for (uint e = 0; e < SORT_PER_THREAD; ++e) gs_Sort[t + e * SORT_THREADS] = g_SortedList[base + t + e * SORT_THREADS];
    sortInGroup(t, base, g_SortK, SORT_GROUP / 2);
    [unroll]
    for (uint e2 = 0; e2 < SORT_PER_THREAD; ++e2) g_SortedList[base + t + e2 * SORT_THREADS] = gs_Sort[t + e2 * SORT_THREADS];
}

static const uint SORT_BUCKETS     = 32768;
static const uint SORT_KEY_NEAR    = 0x3D800000u;
static const uint SORT_KEY_FAR     = 0x45800000u;
static const uint SORT_SCAN_THREADS = 1024;
static const uint SORT_BINS_PER_THREAD = SORT_BUCKETS / SORT_SCAN_THREADS;

uint sortBucket(uint key)
{
    const uint bucket = (clamp(key, SORT_KEY_NEAR, SORT_KEY_FAR - 1) - SORT_KEY_NEAR) >> 12;
    return SORT_BUCKETS - 1 - bucket;
}

[numthreads(SIMULATE_GROUP, 1, 1)]
void CSVfxBinClear(uint3 id : SV_DispatchThreadID)
{
    if (id.x < SORT_BUCKETS) g_SortBins[id.x] = 0;
}

[numthreads(SIMULATE_GROUP, 1, 1)]
void CSVfxBinCount(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= g_Counters.Load(COUNTER_VISIBLE)) return;
    InterlockedAdd(g_SortBins[sortBucket(g_KeyList[id.x].x)], 1);
}

groupshared uint gs_Scan[2][SORT_SCAN_THREADS];

[numthreads(SORT_SCAN_THREADS, 1, 1)]
void CSVfxBinScan(uint3 localId : SV_GroupThreadID)
{
    const uint t     = localId.x;
    const uint first = t * SORT_BINS_PER_THREAD;
    uint sum = 0;
    [unroll]
    for (uint i = 0; i < SORT_BINS_PER_THREAD; ++i) sum += g_SortBins[first + i];

    uint current = 0;
    gs_Scan[0][t] = sum;
    GroupMemoryBarrierWithGroupSync();
    for (uint offset = 1; offset < SORT_SCAN_THREADS; offset <<= 1)
    {
        const uint value = gs_Scan[current][t] + (t >= offset ? gs_Scan[current][t - offset] : 0);
        current ^= 1;
        gs_Scan[current][t] = value;
        GroupMemoryBarrierWithGroupSync();
    }
    uint position = gs_Scan[current][t] - sum;
    [unroll]
    for (uint j = 0; j < SORT_BINS_PER_THREAD; ++j)
    {
        const uint count = g_SortBins[first + j];
        g_SortBins[first + j] = position;
        position += count;
    }
}

[numthreads(SIMULATE_GROUP, 1, 1)]
void CSVfxBinScatter(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= g_Counters.Load(COUNTER_VISIBLE)) return;
    const uint2 item = g_KeyList[id.x];
    uint slot;
    InterlockedAdd(g_SortBins[sortBucket(item.x)], 1, slot);
    g_SortedList[slot] = item;
}

// ==============================================================
// v5.5 VX5 : 自分のモジュール (VFX Graph)。VFX_CUSTOM を付けた時だけ (C++ が C# の作った関数を後ろに足してコンパイルする)
//   CSVfxCustom : 1 スレッド 1 個 (Simulate と同じ DispatchIndirect)。このカーネルのスロット (g_SortK) のエミッターの粒だけ
//     このフレームに生まれた物 (COUNTER_EMIT_BASE 以降) → VfxGraphInit / 前からの物 → VfxGraphUpdate
//   この後の Simulate がいつもの動き (重力 / 空気抵抗 / ノイズ / 位置 += 速度 × 時間 / 寿命) をする
//   エミッターの RenderExtra : 16〜20bit = スロット + 1 / 21〜31bit = 値の場所 (g_CustomParams の 8 個ずつ)
// ==============================================================
#ifdef VFX_CUSTOM
#define g_CustomSlot g_SortK
static const uint VFX_PARAMS_PER_EMITTER = 8;

struct VfxGraphState
{
    float3 Position;
    float  Age;
    float3 Velocity;
    float  Life;
    float2 Size;
    float4 Color;
    float  Rotation;
    float  AngularVelocity;
    float  Random;
    uint   Seed;
    uint   Emitter;
    uint   ParamBase;
    bool   Alive;
    float  DeltaTime;
    float  Time;            // エフェクトの時間 (秒)
    float3 EmitterPosition;
    float4 EmitterRotation;
    float  Attr[8];         // 自分の値
};

float vfxRandom(inout VfxGraphState s) { return random01(s.Seed); }
float3 vfxRandomUnit(inout VfxGraphState s) { return randomUnitVector(s.Seed); }
float4 vfxParam(VfxGraphState s, uint index) { return g_CustomParams[s.ParamBase + index]; }

// 点の表 : t (0〜1) 番目の点 (xyz)、w = 点の間の長さ。表の場所 / 数は値の float4 (x = 場所 / y = 数)
float4 vfxPoint(VfxGraphState s, uint index, float t)
{
    const uint4 info = asuint(g_CustomParams[s.ParamBase + index]);
    if (info.y == 0) return 0.0f.xxxx;
    const uint i = min((uint)(saturate(t) * info.y), info.y - 1u);
    return g_Points[info.x + i];
}

float3 vfxToWorld(VfxGraphState s, float3 local) { return s.EmitterPosition + rotateByQuaternion(s.EmitterRotation, local); }

float3 ToLinear(float3 c) { return lerp(pow(max((c + 0.055f) / 1.055f, 0.0f), 2.4f), c / 12.92f, step(c, 0.04045f)); }

// C# の VfxGraph が作る (このファイルの後ろに足される)
void VfxGraphInit(inout VfxGraphState s);
void VfxGraphUpdate(inout VfxGraphState s);

[numthreads(SIMULATE_GROUP, 1, 1)]
void CSVfxCustom(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= g_Counters.Load(COUNTER_IN)) return;
    const uint emitterIndex = g_ParticlesIn[g_Capacity * 2 + id.x].x;
    const Emitter e = g_Emitters[emitterIndex];
    if (((e.RenderExtra >> 16) & 31u) != g_CustomSlot + 1u) return;
    if ((g_SimFlags & FRAME_STEP) != 0 && (e.Flags & VFX_EMITTER_SEEK) == 0) return;   // v5.7 VX7 : Seek の刻みで止める粒

    Particle p;
    VFX_LOAD(g_ParticlesIn, id.x, g_Capacity, p);
    const bool born = id.x >= g_Counters.Load(COUNTER_EMIT_BASE);
    const bool attributes = (g_SimFlags & FRAME_ATTRIBUTES) != 0;

    VfxGraphState s;
    s.Position = p.Position;  s.Age = p.Age;
    s.Velocity = p.Velocity;  s.Life = p.Life;
    s.Size     = p.Size;      s.Color = unpackColor(p.Color);
    s.Rotation = p.Rotation;  s.AngularVelocity = p.AngularVelocity;
    s.Random   = p.Random;    s.Seed = p.Seed ^ 0x9E3779B9u;
    s.Emitter  = emitterIndex;
    s.ParamBase = (e.RenderExtra >> 21) * VFX_PARAMS_PER_EMITTER;
    s.Alive    = true;
    s.DeltaTime = emitterDeltaTime(e);
    s.Time     = e.Time;
    s.EmitterPosition = e.Position;
    s.EmitterRotation = e.Rotation;
    uint4 a0 = 0u.xxxx, a1 = 0u.xxxx;
    if (attributes && !born)
    {
        a0 = g_AttrIn[id.x];
        a1 = g_AttrIn[g_Capacity + id.x];
    }
    s.Attr[0] = asfloat(a0.x); s.Attr[1] = asfloat(a0.y); s.Attr[2] = asfloat(a0.z); s.Attr[3] = asfloat(a0.w);
    s.Attr[4] = asfloat(a1.x); s.Attr[5] = asfloat(a1.y); s.Attr[6] = asfloat(a1.z); s.Attr[7] = asfloat(a1.w);

    if (born) VfxGraphInit(s); else VfxGraphUpdate(s);

    p.Position = s.Position;  p.Velocity = s.Velocity;
    p.Life     = max(s.Life, 1e-3f);
    p.Size     = s.Size;      p.Color = packColor(s.Color);
    p.Rotation = s.Rotation;  p.AngularVelocity = s.AngularVelocity;
    p.Seed     = s.Seed ^ 0x9E3779B9u;
    if (!s.Alive) p.Age = p.Life;   // 消す (Simulate が数えない)
    VFX_STORE(g_ParticlesIn, id.x, g_Capacity, p);
    if (attributes)
    {
        g_AttrIn[id.x]              = uint4(asuint(s.Attr[0]), asuint(s.Attr[1]), asuint(s.Attr[2]), asuint(s.Attr[3]));
        g_AttrIn[g_Capacity + id.x] = uint4(asuint(s.Attr[4]), asuint(s.Attr[5]), asuint(s.Attr[6]), asuint(s.Attr[7]));
    }
}
#endif
