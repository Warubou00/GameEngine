// ==============================================================
// postEffects.shader
//
// v2.5 : エンジン共通のポストエフェクト (C# の GameEngine.Rendering.PostProcessing の組み込みのエフェクト)
//   PSGaussianBlur      : 縦か横に 1 方向ぼかす (線形補間で 2 点を 1 回で読む)
//   PSBlurComposite     : ぼかした物 (縮小してもよい) と元の絵を混ぜる
//   PSRadialBlur        : 中心から放射状にぼかす
//   PSDirectionalBlur   : 1 つの向きにぼかす
//   PSMosaic            : マスに区切って、マスの中心の色で塗る
//   ※ Vignette / Chromatic Aberration はトーンマップと 1 回で行う (postProcess.shader の PSTonemapUber)
//
// ルートシグネチャはシーンと同じ (Pipeline.cpp)。読むテクスチャは g_Inputs の番号で受け取る
// 値の塊 (DrawFullscreen の constants) は PassData(i) で読む (t5。先頭の位置は g_Params[1].w)
// ※この文字コードは UTF-8 (BOMなし)。FXC は BOM を読めないため BOM を付けないこと
// ==============================================================

Texture2D    g_Textures[4096] : register(t0, space1);
SamplerState g_PointClamp     : register(s1);
SamplerState g_LinearClamp    : register(s2);

// フレームの定数 (hlslTemplate.shader の FrameData と同じ並び。先頭だけ)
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

StructuredBuffer<float4> g_PassData : register(t5);
float4 PassData(uint i) { return g_PassData[(uint)g_Params[1].w + i]; }

struct FullscreenOutput
{
    float4 Position : SV_POSITION;
    float2 UV       : TEXCOORD;
};

FullscreenOutput VSFullscreen(uint vertexID : SV_VertexID)
{
    FullscreenOutput output;
    output.UV       = float2((vertexID << 1) & 2, vertexID & 2);
    output.Position = float4(output.UV * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
    return output;
}

float4 sampleInput(uint slot, float2 uv)
{
    return g_Textures[slot].SampleLevel(g_LinearClamp, uv, 0);
}

// 読む絵の 1 テクセルの大きさ (UV)。縮小したバッファを読む時も合うように、テクスチャから求める
float2 texelSize(uint slot)
{
    float w, h;
    g_Textures[slot].GetDimensions(w, h);
    return 1.0f / max(float2(w, h), 1.0f);
}

// ==============================================================
// ガウスぼかし (1 方向)
//   g_Inputs[0].x : 読む絵
//   g_Params[0]   : xy = 向き (1,0 = 横 / 0,1 = 縦) / z = シグマ (読む絵のテクセル) / w = 半径 (読む絵のテクセル。最大 64)
//   隣り合う 2 テクセルの重みを合わせて、その間の位置を線形補間で 1 回で読む (読む回数が半分)
// ==============================================================
float4 PSGaussianBlur(FullscreenOutput input) : SV_TARGET
{
    const uint   src    = g_Inputs[0].x;
    const float2 step   = g_Params[0].xy * texelSize(src);
    const float  sigma  = max(g_Params[0].z, 0.1f);
    const int    radius = (int)clamp(g_Params[0].w, 1.0f, 64.0f);
    const float  k      = -0.5f / (sigma * sigma);

    float4 sum    = sampleInput(src, input.UV);
    float  weight = 1.0f;
    [loop]
    for (int i = 1; i <= radius; i += 2)
    {
        const float w0 = exp(k * i * i);
        const float w1 = exp(k * (i + 1) * (i + 1));
        const float w  = w0 + w1;
        const float o  = i + w1 / w;
        sum += (sampleInput(src, input.UV + step * o) + sampleInput(src, input.UV - step * o)) * w;
        weight += w * 2.0f;
    }
    return sum / weight;
}

// ==============================================================
// ぼかした物と元の絵を混ぜる
//   g_Inputs[0] : x = 元の絵 / y = ぼかした物 (縮小してもよい。線形補間で拡大)
//   g_Params[0].x : ぼかした物の割合 (0〜1)
// ==============================================================
float4 PSBlurComposite(FullscreenOutput input) : SV_TARGET
{
    const float4 source  = g_Textures[g_Inputs[0].x].Load(int3(input.Position.xy, 0));
    const float4 blurred = sampleInput(g_Inputs[0].y, input.UV);
    return lerp(source, blurred, saturate(g_Params[0].x));
}

// ==============================================================
// 放射状のぼかし
//   g_Inputs[0].x : 読む絵
//   PassData(0) : xy = 中心 (UV) / z = 強さ (0〜1。中心へ向かって読む長さの割合) / w = 読む回数
//   PassData(1) : xyz = 中心のワールドの位置 / w = 1 ならワールドの位置を中心にする (カメラの後ろなら掛けない)
//   PassData(2) : x = ぼかさない中心の半径 (UV) / y = そこからぼかしが効くまでの幅
// ==============================================================
float4 PSRadialBlur(FullscreenOutput input) : SV_TARGET
{
    const uint   src = g_Inputs[0].x;
    const float4 p0  = PassData(0);
    const float4 p1  = PassData(1);
    const float4 p2  = PassData(2);
    float2 center   = p0.xy;
    float  strength = p0.z;
    if (p1.w > 0.5f)
    {
        const float4 clip = mul(mul(float4(p1.xyz, 1.0f), g_ViewMatrix), g_ProjectionMatrix);
        if (clip.w <= 0.0f) return sampleInput(src, input.UV);   // カメラの後ろ
        const float2 ndc = clip.xy / clip.w;
        center = float2(ndc.x * 0.5f + 0.5f, 0.5f - ndc.y * 0.5f);
    }

    const float2 toCenter = center - input.UV;
    float2 aspect = float2(g_ScreenSize.x / max(g_ScreenSize.y, 1.0f), 1.0f);
    const float distance = length(toCenter * aspect);
    strength *= smoothstep(p2.x, p2.x + max(p2.y, 0.0001f), distance);
    const int samples = (int)clamp(p0.w, 2.0f, 64.0f);
    const float2 delta = toCenter * strength / (samples - 1);
    float4 sum = 0.0f;
    [loop]
    for (int i = 0; i < samples; ++i) sum += sampleInput(src, input.UV + delta * i);
    return sum / samples;
}

// ==============================================================
// 向きのあるぼかし (動いている感じ)
//   g_Inputs[0].x : 読む絵
//   g_Params[0]   : xy = ぼかす向きと長さ (UV。中心から前後に半分ずつ) / z = 読む回数
// ==============================================================
float4 PSDirectionalBlur(FullscreenOutput input) : SV_TARGET
{
    const uint src = g_Inputs[0].x;
    const int samples = (int)clamp(g_Params[0].z, 2.0f, 64.0f);
    const float2 delta = g_Params[0].xy / (samples - 1);
    const float2 start = input.UV - g_Params[0].xy * 0.5f;
    float4 sum = 0.0f;
    [loop]
    for (int i = 0; i < samples; ++i) sum += sampleInput(src, start + delta * i);
    return sum / samples;
}

// ==============================================================
// モザイク
//   g_Inputs[0].x : 読む絵
//   g_Params[0]   : xy = マスの大きさ (ピクセル) / z = 混ぜる割合 (0〜1)
//   マスの中心の 1 点を読む (縮小のぼかしはしない。はっきりしたマスになる)
// ==============================================================
float4 PSMosaic(FullscreenOutput input) : SV_TARGET
{
    const uint   src  = g_Inputs[0].x;
    const float2 cell = max(g_Params[0].xy, 1.0f);
    const float2 pixel = input.Position.xy;
    const float2 centerPixel = (floor(pixel / cell) + 0.5f) * cell;
    const float4 mosaic = g_Textures[src].Load(int3(min(centerPixel, g_ScreenSize - 1.0f), 0));
    const float4 source = g_Textures[src].Load(int3(pixel, 0));
    return lerp(source, mosaic, saturate(g_Params[0].z));
}
