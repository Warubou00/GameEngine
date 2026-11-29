// ==============================================================
// postEffectTemplate.shader
//
// v2.5 : プロジェクトのポストエフェクト (Assets の「名前.posteffect.hlsl」) の前にエンジンが付けるソース
//   C# (ShaderPostEffect) が「このファイル + @param の定義 + 書いたファイル + 入口 (PSPostEffect)」をつないでコンパイルする
//   書いたファイルでは float4 PostEffect(PostEffectInput IN) を作る。使える物 :
//     IN.UV (0〜1。左上が 0) / IN.Pixel (ピクセルの位置) / IN.Time (秒) / IN.DeltaTime
//     SampleSource(uv) / LoadSource(pixel) : 今の絵 (HDR の所では線形の HDR、トーンマップの後は画面の色)
//     SourceTexelSize() : 1 ピクセルの大きさ (UV)
//     SceneDepth(uv) : 深度 (0〜1。1 = 何も無い所) / LinearDepth(uv) : カメラからの奥行き / WorldPosition(uv)
//     SceneNormal(uv) : ワールドの法線 (Deferred の G-Buffer だけ。Forward は深度から作る)
//     Luminance(color) / CameraPosition() / ScreenSize()
//   @param の値は名前でそのまま (float は float、color / vector は float4、texture は Texture2D)
//   トーンマップの後 (afterTonemap / afterAntiAliasing) は、アルファに Luminance を書いておくと FXAA が縁を見つけられる
// ※この文字コードは UTF-8 (BOMなし)
// ==============================================================

Texture2D    g_Textures[4096] : register(t0, space1);
SamplerState g_PointClamp     : register(s1);
SamplerState g_LinearClamp    : register(s2);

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

// g_Inputs[0] : x = 今の絵 / y = シーンの深度 / z = 法線 (無ければ白) / w, g_Inputs[1] : texture の @param (最大 5 枚)
// g_Params[0] : x = 時間 / y = 前のフレームからの時間 / g_Params[1].w = 値の塊の先頭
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

struct PostEffectInput
{
    float2 UV;
    float2 Pixel;
    float  Time;
    float  DeltaTime;
};

float4 SampleSource(float2 uv) { return g_Textures[g_Inputs[0].x].SampleLevel(g_LinearClamp, uv, 0); }
float4 LoadSource(int2 pixel)  { return g_Textures[g_Inputs[0].x].Load(int3(pixel, 0)); }
float2 SourceTexelSize()       { return g_InvScreenSize; }
float2 ScreenSize()            { return g_ScreenSize; }
float3 CameraPosition()        { return g_CameraPosition; }
float  Luminance(float3 color) { return dot(color, float3(0.299f, 0.587f, 0.114f)); }

float SceneDepth(float2 uv)
{
    return g_Textures[g_Inputs[0].y].Load(int3(min(uv * g_ScreenSize, g_ScreenSize - 1.0f), 0)).r;
}

float3 WorldPosition(float2 uv)
{
    const float2 ndc   = float2(uv.x * 2.0f - 1.0f, 1.0f - uv.y * 2.0f);
    const float4 world = mul(float4(ndc, SceneDepth(uv), 1.0f), g_InvViewProj);
    return world.xyz / world.w;
}

float LinearDepth(float2 uv)
{
    return mul(float4(WorldPosition(uv), 1.0f), g_ViewMatrix).z;
}

float3 SceneNormal(float2 uv)
{
    if (g_Inputs[0].z != 0)
    {
        const float3 n = g_Textures[g_Inputs[0].z].SampleLevel(g_PointClamp, uv, 0).xyz;
        if (dot(n, n) > 0.0001f) return normalize(n);
    }
    // 深度から作る (隣のピクセルとの差)
    const float2 texel = g_InvScreenSize;
    const float3 p  = WorldPosition(uv);
    const float3 px = WorldPosition(uv + float2(texel.x, 0.0f));
    const float3 py = WorldPosition(uv + float2(0.0f, texel.y));
    const float3 n  = normalize(cross(py - p, px - p));
    return dot(n, g_CameraPosition - p) < 0.0f ? -n : n;
}

// ---------- ここから下にエンジンが @param の定義と、書いたファイルをつなぐ ----------
