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
//     → CSVfxFinish (1 スレッド) → (ソートあり) バイトニックソート / 計数ソート
//
// ※この文字コードは UTF-8 (BOMなし)。FXC は BOM を読めないため BOM を付けないこと
// ==============================================================

// RHI::VfxEmitterData と同じ並び (272byte。v5.3 で 256 → 272 : 描き方の 16byte を足した)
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

static const uint VFX_EMITTER_COLLIDE   = 1;   // 深度で当たる (CollisionMode が 0 以外)
static const uint VFX_EMITTER_NOISE     = 2;   // カールノイズ
static const uint VFX_EMITTER_TURBULENCE = 4;  // 揺れ (G の Turbulence と同じ式)
// v5.2 VX2 : VFX Editor のプレビュー (PreviewScene の窓だけに描く)。シーンのカメラで落とさず、床 (g_PreviewFloorY) で当たる
static const uint VFX_EMITTER_PREVIEW   = 16;
// v5.2 VX2 : この粒の時間の速さ (Flags の上 16bit に half。プレビューの一時停止 / 1 フレーム / 速さ)
static const uint VFX_EMITTER_TIME_SCALE = 32;
static const uint PREVIEW_SLOT_BIT       = 0x80000000u;   // 描く一覧 (g_KeyList.y) の印 : プレビューの粒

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

// g_Counters の場所 (byte。particleSim.shader と同じ)
static const uint COUNTER_IN        = 0;
static const uint COUNTER_OUT       = 4;
static const uint COUNTER_FREE      = 8;
static const uint COUNTER_SPAWNED   = 12;
static const uint COUNTER_EMIT_BASE = 16;
static const uint COUNTER_VISIBLE   = 20;
static const uint COUNTER_MESH      = 24;   // v5.3 VX3 : 描く Mesh の粒の数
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
    if (id.x < g_EmitterCount) g_EmitterAlive[id.x] = 0;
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
    if (id.x >= spawned) return;

    uint lo = 0, hi = g_EmitterCount;
    while (hi - lo > 1)
    {
        const uint mid = (lo + hi) / 2;
        if (g_Emitters[mid].SpawnOffset <= id.x) lo = mid; else hi = mid;
    }
    const Emitter e = g_Emitters[lo];
    const uint local = id.x - e.SpawnOffset;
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

    VFX_STORE(g_ParticlesIn, g_Counters.Load(COUNTER_EMIT_BASE) + id.x, g_Capacity, p);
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

bool collideWithDepth(inout Particle p, float restitution)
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

    const float vn = dot(p.Velocity, n);
    if (vn < 0.0f)
    {
        const float3 normalPart  = n * vn;
        const float3 tangentPart = p.Velocity - normalPart;
        p.Velocity = tangentPart * 0.9f - normalPart * restitution;
    }
    p.Position = surface + n * 0.01f;
    return true;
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
bool collideWithFloor(inout Particle p, float restitution)
{
    if (p.Position.y >= g_PreviewFloorY || p.Velocity.y >= 0.0f) return false;
    p.Position.y = g_PreviewFloorY + 0.005f;
    p.Velocity   = float3(p.Velocity.x * 0.9f, -p.Velocity.y * restitution, p.Velocity.z * 0.9f);
    return true;
}

// この粒のエミッターの時間の刻み (v5.2 : プレビューは窓の速さ / 一時停止)
float emitterDeltaTime(Emitter e)
{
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
        if (alive)
        {
            const bool stuck = (p.State & 1u) != 0;

            if (!stuck)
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
                p.Velocity *= exp(-e.Drag * dt);
                p.Position += p.Velocity * dt;
                p.Rotation += p.AngularVelocity * dt;

                // プレビューの粒は床で、シーンの粒は深度で当たる
                if ((e.Flags & VFX_EMITTER_COLLIDE) != 0 && (preview || (g_SimFlags & FRAME_COLLISION) != 0))
                {
                    if (preview ? collideWithFloor(p, e.Restitution) : collideWithDepth(p, e.Restitution))
                    {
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
                    if (e.RibbonShift > 0 && drawColor.a > 0.0f && next - 1u - birth < capacity)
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
    }

    // v5.3 VX3 : Ribbon は四角の一覧に入れない (上でリングに書いた)。Mesh は別の一覧 (並べない。深度で前後を決める)
    uint renderType = RENDER_SPRITE;
    if (valid) renderType = g_Emitters[p.Emitter].RenderType;
    if (renderType == RENDER_RIBBON) visible = false;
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
// CSVfxFinish : 描画の引数 (particleSim.shader と同じ)
// ==============================================================
[numthreads(1, 1, 1)]
void CSVfxFinish()
{
    const uint alive = g_Counters.Load(COUNTER_OUT);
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
