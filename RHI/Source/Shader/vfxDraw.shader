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

StructuredBuffer<uint4>    g_DrawData  : register(t1);
StructuredBuffer<uint2>    g_DrawList  : register(t2);
Texture2D g_Textures[4096] : register(t0, space1);
SamplerState g_LinearWrap  : register(s0);   // v5.3 : Ribbon の UV の繰り返し / Mesh
SamplerState g_LinearClamp : register(s2);

// v5.3 VX3 : シーンのメガ頂点バッファ (preview.shader と同じ並び)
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

static const uint RIBBON_BREAK   = 1;
static const uint RIBBON_PREVIEW = 2;

struct VSOutput
{
    float4 Position : SV_POSITION;
    float4 Color    : COLOR;
    float2 Corner   : TEXCOORD0;     // 四角の中の位置 (-1〜1)
    float4 UV       : TEXCOORD1;     // xy = このコマ / zw = 次のコマ
    float  Blend    : TEXCOORD2;     // 次のコマの割合
    float  ViewZ    : VIEWZ;
    nointerpolation uint Bits : BITS;
    nointerpolation uint Wrap : WRAP;   // v5.3 : 1 = テクスチャを繰り返す (Ribbon)
};

float4 unpackColor(uint2 c)
{
    return float4(f16tof32(c.x), f16tof32(c.x >> 16), f16tof32(c.y), f16tof32(c.y >> 16));
}

float2 cellUV(uint cell, uint columns, uint rows, float2 uv)
{
    const float2 grid = float2(columns, rows);
    return (float2(cell % columns, cell / columns) + uv) / grid;
}

VSOutput VSVfx(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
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

    float s, c;
    sincos(rotation, s, c);
    const float2 rotated = float2(corner.x * c - corner.y * s, corner.x * s + corner.y * c);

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
    }
    else if (facing == FACING_HORIZONTAL)
    {
        world = position + float3(rotated.x * size.x, 0.0f, rotated.y * size.y);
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

    VSOutput output;
    output.Position = mul(viewPos, g_ProjectionMatrix);
    if (previewParticle != (g_Inputs[0].y == 1u)) output.Position = float4(0.0f, 0.0f, -1.0f, 1.0f);
    output.Color    = unpackColor(d1.xy);
    output.Corner   = corner;
    output.UV       = float4(cellUV(cell, columns, rows, uv), cellUV((cell + 1u) % frames, columns, rows, uv));
    output.Blend    = (bits & (1u << 25)) != 0 ? frac(frame) : 0.0f;
    output.ViewZ    = viewPos.z;
    output.Bits     = bits;
    output.Wrap     = 0;
    return output;
}

float4 PSVfx(VSOutput input) : SV_TARGET
{
    const uint bits    = input.Bits;
    const uint textureIndex = bits & 0xFFFu;
    float4 shape;
    if (textureIndex != TEXTURE_NONE)
    {
        float4 a = input.Wrap != 0 ? g_Textures[textureIndex].Sample(g_LinearWrap, input.UV.xy) : g_Textures[textureIndex].Sample(g_LinearClamp, input.UV.xy);
        if (input.Blend > 0.0f) a = lerp(a, g_Textures[textureIndex].Sample(g_LinearClamp, input.UV.zw), input.Blend);
        // 画像は sRGB で入っている (UI のテクスチャ) → 線形へ (シェーダーの toLinear と同じ近似)
        shape = float4(pow(saturate(a.rgb), 2.2f), a.a);
    }
    else
    {
        const float d2 = dot(input.Corner, input.Corner);
        const uint  kind = (bits >> 26) & 3u;
        float v;
        if (kind == SHAPE_SPARK)     { v = saturate(1.0f - sqrt(d2)); v = v * v * v * 2.0f; }
        else if (kind == SHAPE_RING) { v = saturate(1.0f - abs(sqrt(d2) - 0.75f) * 6.0f); }
        else if (kind == SHAPE_SOFT) { v = saturate(1.0f - d2); v *= v; }
        else                         { v = 1.0f; }
        shape = float4(1.0f, 1.0f, 1.0f, v);
    }
    if (shape.a <= 0.0f) discard;

    float fade = 1.0f;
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
            const float  gap    = sceneZ - input.ViewZ;
            if (gap <= 0.0f) discard;
            const float softDistance = ((bits >> 28) & 15u) * 0.1f;
            if (softDistance > 0.0f) fade = saturate(gap / softDistance);
        }
    }

    // v5.2 : 重なりの熱の色 (g_Inputs[0].z = 1。四角の 1 枚ごとに足す)
    if (g_Inputs[0].z == 1u) return shape.a > 0.02f ? float4(0.045f, 0.018f, 0.006f, 0.0f) : 0.0f.xxxx;

    const float4 color = input.Color * shape;
    const float  alpha = saturate(color.a * fade);
    const bool additive = (bits & (1u << 24)) != 0;
    return float4(max(color.rgb, 0.0f) * alpha, additive ? 0.0f : alpha);
}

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

VSOutput VSVfxRibbon(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
{
    static const float2 CORNERS[4] = { float2(-1, -1), float2(-1, 1), float2(1, 1), float2(1, -1) };
    const float2 corner = CORNERS[vertexID];
    VSOutput output = (VSOutput)0;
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
    output.Wrap     = repeat ? 1u : 0u;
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

uint hashUint(uint v)
{
    const uint state = v * 747796405u + 2891336453u;
    const uint word  = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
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
    return output;
}

float4 PSVfxMesh(MeshOutput input) : SV_TARGET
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

    // 光 : 上からの柔らかい光 (ライトの計算は VX4)
    if ((bits & (1u << 15)) == 0)
    {
        const float3 n = normalize(input.Normal);
        color.rgb *= 0.45f + 0.55f * saturate(dot(n, normalize(float3(0.35f, 1.0f, 0.25f))));
    }
    if ((bits & (1u << 12)) != 0) return float4(max(color.rgb, 0.0f), 1.0f);   // 不透明
    const float alpha = saturate(color.a);
    const bool additive = (bits & (1u << 24)) != 0;
    return float4(max(color.rgb, 0.0f) * alpha, additive ? 0.0f : alpha);
}
