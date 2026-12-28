// ==============================================================
// vfxDraw.shader
//
// v5.1 VX1 : VFX (VisualEffect) の粒を描く (Sprite)。ExecuteIndirect の DrawIndexedInstanced 1 回 (四角 × 画面に映る数)
//   particleDraw.shader と同じ形 (ルートシグネチャはシーンの物。CommandContext::drawVfx がルート SRV の t1 / t2 を差し替える)
//     t1 → 描画用 48byte (vfxSim.shader の storeDrawData)
//     t2 → 描く順 (キー, 位置)。ソートした時は奥から順
//   g_Inputs[0].x : シーンの深度 (g_Textures の番号。無ければ 0xFFFFFFFF)
//   g_Params[0].y : 描画先のピクセル → シーンの深度のピクセルの倍率 (縮小バッファなら 2)
//
//   RenderBits (エミッターごと。C# の VisualEffectSystem が作る)
//     0〜11bit  : テクスチャ (g_Textures の番号。0xFFF = テクスチャ無し → 形をシェーダーで描く)
//     12〜16bit : フリップブックの列の数 - 1 / 17〜21bit : 行の数 - 1
//     22〜23bit : 向き (0 カメラ / 1 速度 / 2 水平 (上を向く) / 3 縦 (Y 軸の周りだけ回る))
//     24bit     : 加算 / 25bit : コマを混ぜる / 26〜27bit : テクスチャ無しの時の形 (0 ぼやけた丸 / 1 火花 / 2 輪 / 3 四角)
//     28〜31bit : ソフトパーティクルの距離 (× 0.1 m。0 = 切る)
//   ブレンドは乗算済みアルファ (半透明 → (色 × α, α)、加算 → (色 × α, 0))。1 つの PSO で両方
//
//   v5.3 VX3 : Ribbon (VSVfxRibbon + PSVfx) と Mesh (VSVfxMesh + PSVfxMesh)
//     Ribbon : 四角 × リングの点の数 (DrawIndexedInstanced)。インスタンス i = 点 i と次の点の間の帯。t1 → Ribbon の点 (48byte)
//              点 [0] 位置 / 幅  [1] 色 (half4) / 生まれた番号 / 書いたフレームの印  [2] 横の向き (0 = カメラ) / 寿命の割合 / 印 / RenderBits
//              印 : bit0 この点の前で切る / bit1 プレビュー / 4〜7bit log2 (リングの容量)。g_Inputs[0].w = 今のフレームの印 (古い点は描かない)
//              RenderBits の 12bit = UV を繰り返す (13〜21bit の点の数ごとに 1 回) / 0 = 寿命の割合 (頭 0 → 尾 1)。22〜23bit は Emit が使う
//     Mesh   : メッシュの種類ごとに ExecuteIndirect (インデックス × Mesh の粒の数)。t0 → シーンのメガ頂点バッファ、t2 → Mesh の粒の一覧
//              g_Inputs[1].x = BaseVertex / .y = メッシュの番号。RenderBits : 12bit 不透明 / 13〜14bit メッシュの番号 / 15bit 光を当てない /
//              22〜23bit 向き (0 乱数の軸で回る / 1 速度へ Y を向ける / 2 Y 軸で回る)。大きさ = メッシュ × (Size, Size × 縦横比, Size)
//
//   v5.4 VX4 : 光 / 歪み / ShaderGraph
//     このファイルは 2 通りにコンパイルする
//       1. このファイルだけ (VSVfx / PSVfx / PSVfxDistort / VSVfxRibbon / VSVfxMesh。光の無い粒)
//       2. hlslTemplate.shader の後ろに "#define VFX_WITH_SCENE 1" を付けて続ける (Pipeline::vfxSceneSource)。
//          シーンのライト / クラスター / 影 (shade / shadeLights) を使う PSVfxLit / PSVfxMeshLit。宣言はシーンの物を使う
//          さらに自分のシェーダー (ShaderAsset の Surface) を前に置き "#define VFX_CUSTOM_SURFACE 1" で PSVfxCustom (ShaderGraph の粒)
//     粒ごとの 16bit (Extra。エミッターの RenderExtra の下 16bit。描画用の [2].y の上 16bit / Ribbon の点の Flags の上 16bit)
//       0〜1bit : 0 光なし / 1 光を受ける / 2 歪み / 3 自分のシェーダー
//       光     : 2〜13bit 法線マップ (g_Textures の番号、0xFFF = 無し) / 14〜15bit 裏からの光 (Wrap、× 1/3)
//       歪み   : 2〜15bit 強さ × 1024
//       自分の : 2〜5bit 自分のシェーダーの番号 (0〜15)
//     g_Inputs[1].x (四角 / 帯) : 0 ふつう (光なし / 光) / 1 歪み / 2 + n 自分のシェーダー n。違う粒は頂点シェーダーが消す
//
// ※この文字コードは UTF-8 (BOMなし)。FXC は BOM を読めないため BOM を付けないこと
// ==============================================================

static const uint TEXTURE_NONE   = 0xFFFu;
static const uint FACING_CAMERA     = 0;
static const uint FACING_VELOCITY   = 1;
static const uint FACING_HORIZONTAL = 2;
static const uint FACING_VERTICAL   = 3;
static const uint SHAPE_SOFT  = 0;
static const uint SHAPE_SPARK = 1;
static const uint SHAPE_RING  = 2;

#ifndef VFX_WITH_SCENE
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

cbuffer PassConstants : register(b1)
{
    uint4  g_Inputs[2];
    float4 g_Params[2];
};

Texture2D g_Textures[4096] : register(t0, space1);
SamplerState g_LinearWrap  : register(s0);   // v5.3 : Ribbon の UV の繰り返し / Mesh
SamplerState g_LinearClamp : register(s2);
#endif

// シーンのシェーダーの g_Draws (t1) / g_Objects (t2) と同じ場所 (使うのはどちらか一方なので重なってよい)
StructuredBuffer<uint4>    g_DrawData  : register(t1);
StructuredBuffer<uint2>    g_DrawList  : register(t2);
#ifdef VFX_WITH_SCENE
#define g_LinearWrap g_Sampler
#endif

// v5.3 VX3 : シーンのメガ頂点バッファ (preview.shader と同じ並び)
#ifndef VFX_WITH_SCENE
struct Vertex
{
    float3 Position;
    float  Padding1;
    float3 Normal;
    float  Padding2;
    float4 Color;
    float2 UV;
};
StructuredBuffer<Vertex> g_MegaVB : register(t0);
#endif

static const uint RIBBON_BREAK   = 1;
static const uint RIBBON_PREVIEW = 2;

struct VfxOutput
{
    float4 Position : SV_POSITION;
    float4 Color    : COLOR;
    float2 Corner   : TEXCOORD0;     // 四角の中の位置 (-1〜1)
    float4 UV       : TEXCOORD1;     // xy = このコマ / zw = 次のコマ
    float  Blend    : TEXCOORD2;     // 次のコマの割合
    float  ViewZ    : VIEWZ;
    nointerpolation uint Bits : BITS;
    nointerpolation uint Wrap : WRAP;   // v5.3 : bit0 = テクスチャを繰り返す (Ribbon)。v5.4 : 上 16bit = Extra
#ifdef VFX_WITH_SCENE
    nointerpolation float3 TangentX : TANGENTX;   // v5.4 : 四角の横 (Corner.x) / 縦 (Corner.y) のワールドの向き (光)
    nointerpolation float3 TangentY : TANGENTY;
#endif
#ifdef VFX_CUSTOM_SURFACE
    nointerpolation float4 Particle : PARTICLE;   // v5.4 : 寿命の割合 / 粒の乱数 / 大きさ
    nointerpolation float3 Velocity : VELOCITY;
#endif
};

static const uint VFX_MODE_UNLIT   = 0;
static const uint VFX_MODE_LIT     = 1;
static const uint VFX_MODE_DISTORT = 2;
static const uint VFX_MODE_CUSTOM  = 3;

// v5.4 : このパス (g_Inputs[1].x) で描く粒か
bool vfxPassAccepts(uint extra)
{
    const uint mode = extra & 3u;
    const uint pass = g_Inputs[1].x;
    if (pass == 0u) return mode <= VFX_MODE_LIT;
    if (pass == 1u) return mode == VFX_MODE_DISTORT;
    return mode == VFX_MODE_CUSTOM && ((extra >> 2) & 15u) == pass - 2u;
}

float4 unpackColor(uint2 c)
{
    return float4(f16tof32(c.x), f16tof32(c.x >> 16), f16tof32(c.y), f16tof32(c.y >> 16));
}

uint hashUint(uint v)
{
    const uint state = v * 747796405u + 2891336453u;
    const uint word  = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

float2 cellUV(uint cell, uint columns, uint rows, float2 uv)
{
    const float2 grid = float2(columns, rows);
    return (float2(cell % columns, cell / columns) + uv) / grid;
}

VfxOutput VSVfx(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
{
    static const float2 CORNERS[4] = { float2(-1, -1), float2(-1, 1), float2(1, 1), float2(1, -1) };
    const float2 corner = CORNERS[vertexID];
    // v5.2 : g_Inputs[0].y = 0 シーン / 1 プレビューの窓。違う方の粒は描かない (面積 0 の四角)
    const uint  item     = g_DrawList[instanceID].y;
    const bool  previewParticle = (item & 0x80000000u) != 0;
    const uint  slot  = item & 0x7FFFFFFFu;
    const uint4 d0 = g_DrawData[slot * 3];
    const uint4 d1 = g_DrawData[slot * 3 + 1];
    const uint4 d2 = g_DrawData[slot * 3 + 2];
    const float3 position = asfloat(d0.xyz);
    const float2 size     = float2(asfloat(d0.w), asfloat(d1.z));
    const float  rotation = asfloat(d1.w);
    const uint   bits     = d2.w;
    const uint   facing   = (bits >> 22) & 3u;
    const uint   extra    = d2.y >> 16;   // v5.4 : 光 / 歪み / 自分のシェーダー

    float s, c;
    sincos(rotation, s, c);
    const float2 rotated = float2(corner.x * c - corner.y * s, corner.x * s + corner.y * c);

    // v5.4 : 四角の横 / 縦のワールドの向き (光の法線と法線マップ。向きごとに下で決める)
    const float3 cameraRight = float3(g_ViewMatrix[0][0], g_ViewMatrix[1][0], g_ViewMatrix[2][0]);
    const float3 cameraUp    = float3(g_ViewMatrix[0][1], g_ViewMatrix[1][1], g_ViewMatrix[2][1]);
    float3 tangentX = cameraRight * c + cameraUp * s;
    float3 tangentY = cameraUp * c - cameraRight * s;

    float3 world;
    if (facing == FACING_VELOCITY)
    {
        // 速度の向きを長い辺に (y)、横はカメラの方を向く (回転しない)
        const float3 velocity = float3(f16tof32(d2.x), f16tof32(d2.x >> 16), f16tof32(d2.y));
        const float  speed    = length(velocity);
        const float3 toCamera = normalize(g_CameraPosition - position);
        float3 axis = speed > 1e-5f ? velocity / speed : float3(0.0f, 1.0f, 0.0f);
        float3 side = cross(axis, toCamera);
        const float sideLength = length(side);
        side = sideLength > 1e-5f ? side / sideLength : float3(1.0f, 0.0f, 0.0f);
        world = position + axis * (corner.y * size.y) + side * (corner.x * size.x);
        tangentX = side;
        tangentY = axis;
    }
    else if (facing == FACING_HORIZONTAL)
    {
        world = position + float3(rotated.x * size.x, 0.0f, rotated.y * size.y);
        tangentX = float3(c, 0.0f, s);
        tangentY = float3(-s, 0.0f, c);
    }
    else if (facing == FACING_VERTICAL)
    {
        // Y 軸の周りだけカメラを向く
        float3 toCamera = g_CameraPosition - position;
        toCamera.y = 0.0f;
        const float lengthXZ = length(toCamera);
        const float3 forward = lengthXZ > 1e-5f ? toCamera / lengthXZ : float3(0.0f, 0.0f, 1.0f);
        const float3 right   = float3(forward.z, 0.0f, -forward.x);
        world = position + right * (rotated.x * size.x) + float3(0.0f, rotated.y * size.y, 0.0f);
        tangentX = right * c + float3(0.0f, s, 0.0f);
        tangentY = float3(0.0f, c, 0.0f) - right * s;
    }
    else
    {
        world = 0.0f.xxx;
    }

    float4 viewPos;
    if (facing == FACING_CAMERA)
    {
        viewPos = mul(float4(position, 1.0f), g_ViewMatrix);
        viewPos.xy += rotated * size;
    }
    else
    {
        viewPos = mul(float4(world, 1.0f), g_ViewMatrix);
    }

    // フリップブック (コマは左上から右へ、行は上から下へ)
    const uint columns = ((bits >> 12) & 31u) + 1u;
    const uint rows    = ((bits >> 17) & 31u) + 1u;
    const uint frames  = columns * rows;
    const float frame  = asfloat(d2.z);
    const uint  cell   = min((uint)frame, frames - 1u);
    const float2 uv    = float2(corner.x * 0.5f + 0.5f, 0.5f - corner.y * 0.5f);

    VfxOutput output;
    output.Position = mul(viewPos, g_ProjectionMatrix);
    if (previewParticle != (g_Inputs[0].y == 1u) || !vfxPassAccepts(extra)) output.Position = float4(0.0f, 0.0f, -1.0f, 1.0f);
    output.Color    = unpackColor(d1.xy);
    output.Corner   = corner;
    output.UV       = float4(cellUV(cell, columns, rows, uv), cellUV((cell + 1u) % frames, columns, rows, uv));
    output.Blend    = (bits & (1u << 25)) != 0 ? frac(frame) : 0.0f;
    output.ViewZ    = viewPos.z;
    output.Bits     = bits;
    output.Wrap     = extra << 16;
#ifdef VFX_WITH_SCENE
    output.TangentX = tangentX;
    output.TangentY = tangentY;
#endif
#ifdef VFX_CUSTOM_SURFACE
    // 自分のシェーダーの粒 : [2].z はコマでなく寿命の割合 (vfxSim.shader が入れる)。乱数はスロットから
    output.Particle = float4(frame, (hashUint(slot) & 0xFFFFu) / 65535.0f, size);
    output.Velocity = float3(f16tof32(d2.x), f16tof32(d2.x >> 16), f16tof32(d2.y));
#endif
    return output;
}

// 画像 / 形 (rgb = 線形の色、a = 濃さ)
float4 vfxShape(VfxOutput input, uint bits)
{
    const uint textureIndex = bits & 0xFFFu;
    if (textureIndex != TEXTURE_NONE)
    {
        float4 a = (input.Wrap & 1u) != 0 ? g_Textures[textureIndex].Sample(g_LinearWrap, input.UV.xy) : g_Textures[textureIndex].Sample(g_LinearClamp, input.UV.xy);
        if (input.Blend > 0.0f) a = lerp(a, g_Textures[textureIndex].Sample(g_LinearClamp, input.UV.zw), input.Blend);
        // 画像は sRGB で入っている (UI のテクスチャ) → 線形へ (シェーダーの toLinear と同じ近似)
        return float4(pow(saturate(a.rgb), 2.2f), a.a);
    }
    const float d2 = dot(input.Corner, input.Corner);
    const uint  kind = (bits >> 26) & 3u;
    float v;
    if (kind == SHAPE_SPARK)     { v = saturate(1.0f - sqrt(d2)); v = v * v * v * 2.0f; }
    else if (kind == SHAPE_RING) { v = saturate(1.0f - abs(sqrt(d2) - 0.75f) * 6.0f); }
    else if (kind == SHAPE_SOFT) { v = saturate(1.0f - d2); v *= v; }
    else                         { v = 1.0f; }
    return float4(1.0f, 1.0f, 1.0f, v);
}

// シーンの深度 : 奥なら false (描かない)。fade = ソフトの割合
bool vfxDepthFade(float4 svPosition, float viewZ, uint bits, out float fade)
{
    fade = 1.0f;
    const uint depthTexture = g_Inputs[0].x;
    if (depthTexture == 0xFFFFFFFFu) return true;
    const float2 screen = svPosition.xy * g_Params[0].y;
    const float depth = g_Textures[depthTexture].Load(int3(screen, 0)).r;
    if (depth >= 1.0f) return true;
    const float2 ndc   = float2(screen.x * g_InvScreenSize.x * 2.0f - 1.0f, 1.0f - screen.y * g_InvScreenSize.y * 2.0f);
    const float4 world = mul(float4(ndc, depth, 1.0f), g_InvViewProj);
    const float  sceneZ = mul(float4(world.xyz / world.w, 1.0f), g_ViewMatrix).z;
    const float  gap    = sceneZ - viewZ;
    if (gap <= 0.0f) return false;
    const float softDistance = ((bits >> 28) & 15u) * 0.1f;
    if (softDistance > 0.0f) fade = saturate(gap / softDistance);
    return true;
}

#ifdef VFX_WITH_SCENE
// v5.4 VX4 : 光を受ける粒 (シーンのライト / クラスター / 主のライトの影 / 環境光)
float3 vfxWorldPosition(float4 svPosition)
{
    const float2 screen = svPosition.xy * g_Params[0].y;
    const float2 ndc    = float2(screen.x * g_InvScreenSize.x * 2.0f - 1.0f, 1.0f - screen.y * g_InvScreenSize.y * 2.0f);
    const float4 world  = mul(float4(ndc, svPosition.z, 1.0f), g_InvViewProj);
    return world.xyz / world.w;
}

// 法線 : 法線マップ (Extra の 2〜13bit。フリップブックのコマも同じ) か、丸みを付けた四角の向き (カメラ側)
float3 vfxNormal(VfxOutput input, uint extra, float3 V)
{
    const float3 tx = normalize(input.TangentX);
    const float3 ty = normalize(input.TangentY);
    float3 n0 = normalize(cross(tx, ty));
    if (dot(n0, V) < 0.0f) n0 = -n0;
    const uint normalMap = (extra >> 2) & 0xFFFu;
    float3 n;
    if (normalMap != TEXTURE_NONE)
    {
        float4 a = (input.Wrap & 1u) != 0 ? g_Textures[normalMap].Sample(g_LinearWrap, input.UV.xy) : g_Textures[normalMap].Sample(g_LinearClamp, input.UV.xy);
        if (input.Blend > 0.0f) a = lerp(a, g_Textures[normalMap].Sample(g_LinearClamp, input.UV.zw), input.Blend);
        n.xy = a.rg * 2.0f - 1.0f;
        n.z  = sqrt(saturate(1.0f - dot(n.xy, n.xy)));
    }
    else
    {
        n = normalize(float3(input.Corner * 0.6f, 1.0f));   // 端ほど外を向く (球に近い光)
    }
    return normalize(n.x * tx + n.y * ty + n.z * n0);
}

float3 vfxLit(VfxOutput input, float3 albedo, uint extra)
{
    const float3 P = vfxWorldPosition(input.Position);
    const float3 V = normalize(g_CameraPosition - P);
    const float3 N = vfxNormal(input, extra, V);
    const float wrap = ((extra >> 14) & 3u) / 3.0f;   // 裏からの光 (煙 : 光の向こうからも明るい)
    if (g_Inputs[0].y == 1u)
    {
        // VFX Editor のプレビュー : 決まった光 (窓にはシーンのライトが無い)
        const float3 L = normalize(float3(0.45f, 0.8f, -0.4f));
        return albedo * (0.3f + 0.9f * saturate(dot(N, L)) + wrap * 0.5f * saturate(dot(-N, L)));
    }
    g_ReceiveShadows = true;
    float3 color = shade(albedo, N, V, P, 0.0f, 1.0f, 1.0f);
    if (wrap > 0.0f && g_LightingModel != LIGHTING_UNLIT) color += shadeLights(albedo * (wrap * 0.6f), -N, V, P, 0.0f, 1.0f);
    return color;
}
#endif

float4 shadeVfx(VfxOutput input, bool sceneLit)
{
    const uint bits = input.Bits;
    const float4 shape = vfxShape(input, bits);
    if (shape.a <= 0.0f) discard;
    float fade;
    if (!vfxDepthFade(input.Position, input.ViewZ, bits, fade)) discard;

    // v5.2 : 重なりの熱の色 (g_Inputs[0].z = 1。四角の 1 枚ごとに足す)
    if (g_Inputs[0].z == 1u) return shape.a > 0.02f ? float4(0.045f, 0.018f, 0.006f, 0.0f) : 0.0f.xxxx;

    const float4 color = input.Color * shape;
    const float  alpha = saturate(color.a * fade);
    float3 rgb = max(color.rgb, 0.0f);
#ifdef VFX_WITH_SCENE
    const uint extra = input.Wrap >> 16;
    if (sceneLit && (extra & 3u) == VFX_MODE_LIT) rgb = vfxLit(input, rgb, extra);
#endif
    const bool additive = (bits & (1u << 24)) != 0;
    return float4(rgb * alpha, additive ? 0.0f : alpha);
}

// v8.3.2 : 2 枚目 = Forward + SSAO の環境光の描画先 (後ろの物の環境光を、覆った分だけ消す)
//   乗算済みアルファのブレンド (自分 + 下 × (1 - a)) がそのまま掛かるので、色 0 とアルファだけ書く。加算 (a = 0) は何も消さない
//   描画先が 1 枚の時 (SSAO 無し / Deferred / 縮小バッファ) は捨てられる
struct VfxTargets
{
    float4 Color   : SV_TARGET0;
    float4 Ambient : SV_TARGET1;
};

VfxTargets vfxOutput(float4 color)
{
    VfxTargets output;
    output.Color   = color;
    output.Ambient = float4(0.0f, 0.0f, 0.0f, color.a);
    return output;
}

VfxTargets PSVfx(VfxOutput input)
{
    return vfxOutput(shadeVfx(input, false));
}

#ifdef VFX_WITH_SCENE
VfxTargets PSVfxLit(VfxOutput input)
{
    return vfxOutput(shadeVfx(input, true));
}
#endif

// ==============================================================
// v5.4 VX4 : 歪み (Blend = Distortion)。g_Inputs[1].y = 描く前の画面の写し (g_Textures の番号)
//   画像があれば法線マップ (rg) で、無ければ形 (ぼやけた丸 = レンズ / 輪 = 衝撃波) で、写しを読む場所をずらす
//   ずれ = 強さ (Extra) × 0.05 × 粒の濃さ (色の a) × ソフト。写しを読み直して置き換える (乗算済みアルファで a = 形の濃さ)
// ==============================================================
float4 PSVfxDistort(VfxOutput input) : SV_TARGET
{
    const uint bits  = input.Bits;
    const uint extra = input.Wrap >> 16;
    const float strength = ((extra >> 2) & 0x3FFFu) / 1024.0f;
    float fade;
    if (!vfxDepthFade(input.Position, input.ViewZ, bits, fade)) discard;

    float2 n;
    float  mask;
    const uint textureIndex = bits & 0xFFFu;
    if (textureIndex != TEXTURE_NONE)
    {
        float4 a = g_Textures[textureIndex].Sample(g_LinearClamp, input.UV.xy);
        if (input.Blend > 0.0f) a = lerp(a, g_Textures[textureIndex].Sample(g_LinearClamp, input.UV.zw), input.Blend);
        n    = a.rg * 2.0f - 1.0f;
        mask = a.a;
    }
    else
    {
        const float d = length(input.Corner);
        const float2 dir = d > 1e-4f ? input.Corner / d : float2(0.0f, 0.0f);
        const uint kind = (bits >> 26) & 3u;
        float v;
        if (kind == SHAPE_RING) { const float t = saturate(1.0f - abs(d - 0.75f) * 5.0f); v = t * t * (3.0f - 2.0f * t); }
        else                    { v = saturate(1.0f - d * d); v = v * d * 2.0f; }
        n    = dir * v;
        mask = d < 1.0f ? 1.0f : 0.0f;
    }
    if (mask <= 0.0f) discard;
    if (g_Inputs[0].z == 1u) return float4(0.045f, 0.018f, 0.006f, 0.0f);

    const float amount = strength * 0.05f * saturate(input.Color.a) * fade;
    const float2 screen = input.Position.xy * g_Params[0].y;
    const float2 uv = screen * g_InvScreenSize + float2(n.x, -n.y) * amount;
    const float3 color = g_Textures[g_Inputs[1].y].SampleLevel(g_LinearClamp, uv, 0).rgb;
    const float alpha = saturate(mask);
    return float4(color * alpha, alpha);
}

#ifdef VFX_CUSTOM_SURFACE
// ==============================================================
// v5.4 VX4 : 自分のシェーダー (ShaderGraph / .hlsl の Surface) の粒。g_Inputs[1].y = パラメーターの先頭 (g_CustomData)、g_Params[0].x = 時間
//   IN.UV = 四角の UV / Color = 粒の色 / Particle* = 粒の値。Lit() はシーンの光
// ==============================================================
VfxTargets PSVfxCustom(VfxOutput input)
{
    const uint bits = input.Bits;
    float fade;
    if (!vfxDepthFade(input.Position, input.ViewZ, bits, fade)) discard;
    if (g_Inputs[0].z == 1u) return vfxOutput(float4(0.045f, 0.018f, 0.006f, 0.0f));

    _shaderParamBase = g_Inputs[1].y;
    _initShaderParams();
    SurfaceInput IN = (SurfaceInput)0;
    const float4x4 identity = float4x4(1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f);
    IN.LocalToWorld   = identity;
    IN.WorldToLocal   = identity;
    IN.WorldPosition  = vfxWorldPosition(input.Position);
    IN.LocalPosition  = IN.WorldPosition;
    IN.CameraPosition = g_CameraPosition;
    IN.ViewDirection  = normalize(IN.WorldPosition - g_CameraPosition);
    float3 n = normalize(cross(normalize(input.TangentX), normalize(input.TangentY)));
    IN.Normal   = dot(n, IN.ViewDirection) > 0.0f ? -n : n;
    IN.VertexNormal = n;      // v7.2 : 粒の四角の法線 (向け直す前)
    IN.FrontFacing  = true;   // v7.2 : 粒は表として扱う
    IN.UV       = input.UV.xy;
    IN.Color    = input.Color;
    IN.ScreenUV = input.Position.xy * g_Params[0].y * g_InvScreenSize;
    IN.Time     = g_Params[0].x;
    IN.ParticleColor    = input.Color;
    IN.ParticleAge      = input.Particle.x;
    IN.ParticleRandom   = input.Particle.y;
    IN.ParticleSize     = input.Particle.zw;
    IN.ParticleVelocity = input.Velocity;
    IN.ParticleCorner   = input.Corner;
    g_ReceiveShadows = true;
    const float4 color = Surface(IN);
    const float  alpha = saturate(color.a * fade);
    const bool additive = (bits & (1u << 24)) != 0;
    return vfxOutput(float4(max(color.rgb, 0.0f) * alpha, additive ? 0.0f : alpha));
}
#endif

// ==============================================================
// v5.3 VX3 : Ribbon (帯)
// ==============================================================
struct RibbonPoint
{
    float3 Position;
    float  Width;
    uint2  Color;
    uint   Birth;
    uint   Stamp;
    uint   Axis;
    float  T;
    uint   Flags;
    uint   Bits;
};

RibbonPoint loadRibbon(uint slot)
{
    const uint4 a = g_DrawData[slot * 3];
    const uint4 b = g_DrawData[slot * 3 + 1];
    const uint4 c = g_DrawData[slot * 3 + 2];
    RibbonPoint r;
    r.Position = asfloat(a.xyz);
    r.Width    = asfloat(a.w);
    r.Color    = b.xy;
    r.Birth    = b.z;
    r.Stamp    = b.w;
    r.Axis     = c.x;
    r.T        = asfloat(c.y);
    r.Flags    = c.z;
    r.Bits     = c.w;
    return r;
}

float3 unpackAxis(uint packed)
{
    const float2 o = (float2(packed & 0xFFFFu, packed >> 16) - 1.0f) / 65534.0f * 2.0f - 1.0f;
    float3 n = float3(o, 1.0f - abs(o.x) - abs(o.y));
    if (n.z < 0.0f) n.xy = (1.0f - abs(n.yx)) * float2(n.x >= 0.0f ? 1.0f : -1.0f, n.y >= 0.0f ? 1.0f : -1.0f);
    return normalize(n);
}

VfxOutput VSVfxRibbon(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
{
    static const float2 CORNERS[4] = { float2(-1, -1), float2(-1, 1), float2(1, 1), float2(1, -1) };
    const float2 corner = CORNERS[vertexID];
    VfxOutput output = (VfxOutput)0;
    output.Position = float4(0.0f, 0.0f, -1.0f, 1.0f);   // 描かない (面積 0)

    // この点 (a) と次の点 (b) が今のフレームの物で、生まれた番号が続いていて、b の前で切っていない時だけ描く
    const uint stamp = g_Inputs[0].w;
    const uint i = instanceID;
    const RibbonPoint a = loadRibbon(i);
    if (a.Stamp != stamp) return output;
    const uint shift = (a.Flags >> 4) & 15u;
    const uint mask  = (1u << shift) - 1u;
    const uint base  = i & ~mask;   // リングは容量の倍数の場所から
    const RibbonPoint b = loadRibbon(base | ((i + 1u) & mask));
    if (b.Stamp != stamp || b.Birth != a.Birth + 1u || (b.Flags & RIBBON_BREAK) != 0) return output;
    if (((a.Flags & RIBBON_PREVIEW) != 0) != (g_Inputs[0].y == 1u)) return output;
    const uint extra = a.Flags >> 16;   // v5.4 : 光 / 歪み / 自分のシェーダー
    if (!vfxPassAccepts(extra)) return output;

    // 帯の向き (接線) : 前後の点も続いていれば使う (角がなめらか)
    RibbonPoint here;
    float3 tangent;
    if (corner.x < 0.0f)
    {
        const RibbonPoint before = loadRibbon(base | ((i - 1u) & mask));
        const bool ok = before.Stamp == stamp && before.Birth + 1u == a.Birth && (a.Flags & RIBBON_BREAK) == 0;
        tangent = b.Position - (ok ? before.Position : a.Position);
        here = a;
    }
    else
    {
        const RibbonPoint after = loadRibbon(base | ((i + 2u) & mask));
        const bool ok = after.Stamp == stamp && after.Birth == b.Birth + 1u && (after.Flags & RIBBON_BREAK) == 0;
        tangent = (ok ? after.Position : b.Position) - a.Position;
        here = b;
    }

    float3 side;
    if (here.Axis != 0)
    {
        side = unpackAxis(here.Axis);   // 生まれた時のエミッターの軸 (剣の軌跡)
    }
    else
    {
        side = cross(tangent, g_CameraPosition - here.Position);   // カメラを向く
        const float sideLength = length(side);
        side = sideLength > 1e-6f ? side / sideLength : float3(0.0f, 1.0f, 0.0f);
    }
    const float3 world   = here.Position + side * (corner.y * here.Width);
    const float4 viewPos = mul(float4(world, 1.0f), g_ViewMatrix);

    // UV : 繰り返す時は生まれた番号 (点の数ごとに 1 回。a の場所から数えて b は + 1 点) / それ以外は寿命の割合
    const uint bits = here.Bits;
    const bool repeat = (bits & (1u << 12)) != 0;
    float u;
    if (repeat)
    {
        const uint points = max((bits >> 13) & 511u, 1u);
        u = ((a.Birth % points) + (corner.x < 0.0f ? 0.0f : 1.0f)) / points;
    }
    else
    {
        u = here.T;
    }
    const float v = 0.5f - corner.y * 0.5f;

    output.Position = mul(viewPos, g_ProjectionMatrix);
    output.Color    = unpackColor(here.Color);
    output.Corner   = float2(0.0f, corner.y);   // 形 (ぼやけた丸など) は横の方向だけ
    output.UV       = float4(u, v, u, v);
    output.Blend    = 0.0f;
    output.ViewZ    = viewPos.z;
    output.Bits     = bits & ~(1u << 25);
    output.Wrap     = (repeat ? 1u : 0u) | (extra << 16);
#ifdef VFX_WITH_SCENE
    const float tangentLength = length(tangent);
    output.TangentX = tangentLength > 1e-6f ? tangent / tangentLength : float3(1.0f, 0.0f, 0.0f);
    output.TangentY = side;
#endif
#ifdef VFX_CUSTOM_SURFACE
    output.Particle = float4(here.T, (hashUint(here.Birth) & 0xFFFFu) / 65535.0f, here.Width, here.Width);
    output.Velocity = 0.0f.xxx;
#endif
    return output;
}

// ==============================================================
// v5.3 VX3 : Mesh の粒
// ==============================================================
struct MeshOutput
{
    float4 Position : SV_POSITION;
    float4 Color    : COLOR;
    float2 UV       : TEXCOORD0;
    float3 Normal   : NORMAL;
    float  ViewZ    : VIEWZ;
    nointerpolation uint Bits : BITS;
    nointerpolation uint Extra : EXTRA;   // v5.4 : 光を受ける (Extra の 0〜1bit = 1)
};

float4 axisAngle(float3 axis, float angle)
{
    float s, c;
    sincos(angle * 0.5f, s, c);
    return float4(axis * s, c);
}

float3 rotateByQuaternion(float4 q, float3 v)
{
    const float3 t = 2.0f * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

MeshOutput VSVfxMesh(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
{
    MeshOutput output = (MeshOutput)0;
    output.Position = float4(0.0f, 0.0f, -1.0f, 1.0f);
    const uint item = g_DrawList[instanceID].y;
    const bool previewParticle = (item & 0x80000000u) != 0;
    const uint slot = item & 0x7FFFFFFFu;
    const uint4 d0 = g_DrawData[slot * 3];
    const uint4 d1 = g_DrawData[slot * 3 + 1];
    const uint4 d2 = g_DrawData[slot * 3 + 2];
    const uint bits = d2.w;
    if (((bits >> 13) & 3u) != g_Inputs[1].y) return output;           // 別のメッシュの粒
    if (previewParticle != (g_Inputs[0].y == 1u)) return output;

    const Vertex v = g_MegaVB[g_Inputs[1].x + vertexID];
    const float3 position = asfloat(d0.xyz);
    const float3 scale    = float3(asfloat(d0.w), asfloat(d1.z), asfloat(d0.w));
    const float  rotation = asfloat(d1.w);
    const uint   mode     = (bits >> 22) & 3u;

    float4 spin;
    float4 align = float4(0.0f, 0.0f, 0.0f, 1.0f);
    if (mode == 1u)
    {
        // 速度の向きへ Y を向け、その周りに回す
        const float3 velocity = float3(f16tof32(d2.x), f16tof32(d2.x >> 16), f16tof32(d2.y));
        const float speed = length(velocity);
        const float3 dir = speed > 1e-5f ? velocity / speed : float3(0.0f, 1.0f, 0.0f);
        const float d = dot(float3(0.0f, 1.0f, 0.0f), dir);
        if (d < -0.9999f) align = float4(1.0f, 0.0f, 0.0f, 0.0f);
        else align = normalize(float4(cross(float3(0.0f, 1.0f, 0.0f), dir), 1.0f + d));
        spin = axisAngle(float3(0.0f, 1.0f, 0.0f), rotation);
    }
    else if (mode == 2u)
    {
        spin = axisAngle(float3(0.0f, 1.0f, 0.0f), rotation);
    }
    else
    {
        // 粒ごとの乱数の軸 (描画用の [2].z = 粒の種)
        const uint h0 = hashUint(d2.z);
        const uint h1 = hashUint(h0);
        const float z   = (h0 & 0xFFFFu) / 65535.0f * 2.0f - 1.0f;
        const float phi = (h1 & 0xFFFFu) / 65535.0f * 6.2831853f;
        const float r   = sqrt(saturate(1.0f - z * z));
        spin = axisAngle(float3(r * cos(phi), r * sin(phi), z), rotation);
    }

    const float3 world   = position + rotateByQuaternion(align, rotateByQuaternion(spin, v.Position * scale));
    const float4 viewPos = mul(float4(world, 1.0f), g_ViewMatrix);
    output.Position = mul(viewPos, g_ProjectionMatrix);
    output.Color    = unpackColor(d1.xy) * v.Color;
    output.UV       = v.UV;
    output.Normal   = rotateByQuaternion(align, rotateByQuaternion(spin, v.Normal));
    output.ViewZ    = viewPos.z;
    output.Bits     = bits;
    output.Extra    = d2.y >> 16;
    return output;
}

float4 shadeVfxMesh(MeshOutput input, bool sceneLit)
{
    const uint bits = input.Bits;
    float4 color = input.Color;
    const uint textureIndex = bits & 0xFFFu;
    if (textureIndex != TEXTURE_NONE)
    {
        const float4 a = g_Textures[textureIndex].Sample(g_LinearWrap, input.UV);
        color *= float4(pow(saturate(a.rgb), 2.2f), a.a);
    }

    // 深度を付けていない時 (縮小バッファ) : シーンの深度より奥なら描かない
    const uint depthTexture = g_Inputs[0].x;
    if (depthTexture != 0xFFFFFFFFu)
    {
        const float2 screen = input.Position.xy * g_Params[0].y;
        const float depth = g_Textures[depthTexture].Load(int3(screen, 0)).r;
        if (depth < 1.0f)
        {
            const float2 ndc   = float2(screen.x * g_InvScreenSize.x * 2.0f - 1.0f, 1.0f - screen.y * g_InvScreenSize.y * 2.0f);
            const float4 world = mul(float4(ndc, depth, 1.0f), g_InvViewProj);
            const float  sceneZ = mul(float4(world.xyz / world.w, 1.0f), g_ViewMatrix).z;
            if (sceneZ - input.ViewZ <= 0.0f) discard;
        }
    }
    if (g_Inputs[0].z == 1u) return float4(0.045f, 0.018f, 0.006f, 0.0f);   // 重なりの熱の色

    // 光 : 上からの柔らかい光 (v5.3 と同じ)。v5.4 : Lighting = Lit ならシーンの光 (ライト / 影 / 環境光)
    bool lit = false;
#ifdef VFX_WITH_SCENE
    if (sceneLit && (input.Extra & 3u) == VFX_MODE_LIT && (bits & (1u << 15)) == 0)
    {
        lit = true;
        const float3 P = vfxWorldPosition(input.Position);
        const float3 V = normalize(g_CameraPosition - P);
        float3 n = normalize(input.Normal);
        if (g_Inputs[0].y == 1u)
        {
            color.rgb *= 0.3f + 0.9f * saturate(dot(n, normalize(float3(0.45f, 0.8f, -0.4f))));
        }
        else
        {
            g_ReceiveShadows = true;
            color.rgb = shade(max(color.rgb, 0.0f), n, V, P, 0.0f, 0.6f, 1.0f);
        }
    }
#endif
    if (!lit && (bits & (1u << 15)) == 0)
    {
        const float3 n = normalize(input.Normal);
        color.rgb *= 0.45f + 0.55f * saturate(dot(n, normalize(float3(0.35f, 1.0f, 0.25f))));
    }
    if ((bits & (1u << 12)) != 0) return float4(max(color.rgb, 0.0f), 1.0f);   // 不透明
    const float alpha = saturate(color.a);
    const bool additive = (bits & (1u << 24)) != 0;
    return float4(max(color.rgb, 0.0f) * alpha, additive ? 0.0f : alpha);
}

VfxTargets PSVfxMesh(MeshOutput input)
{
    return vfxOutput(shadeVfxMesh(input, false));
}

#ifdef VFX_WITH_SCENE
VfxTargets PSVfxMeshLit(MeshOutput input)
{
    return vfxOutput(shadeVfxMesh(input, true));
}
#endif
