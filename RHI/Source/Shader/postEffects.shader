// ==============================================================
// postEffects.shader
//
// v2.5 : エンジン共通のポストエフェクト (C# の GameEngine.Rendering.PostProcessing の組み込みのエフェクト)
//   PSGaussianBlur      : 縦か横に 1 方向ぼかす (線形補間で 2 点を 1 回で読む)
//   PSBlurComposite     : ぼかした物 (縮小してもよい) と元の絵を混ぜる
//   PSRadialBlur        : 中心から放射状にぼかす
//   PSDirectionalBlur   : 1 つの向きにぼかす
//   PSMosaic            : マスに区切って、マスの中心の色で塗る
//   v2.6 : PSBloomPrefilter / PSBloomDownsample / PSBloomUpsample / PSLensFlare / PSGodRayMask / PSGodRayBlur / PSGodRayComposite
//   ※ Vignette / Chromatic Aberration / Bloom と Lens Flare の合成はトーンマップと 1 回で行う (postProcess.shader の PSTonemapUber)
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

// ==============================================================
// v2.6 PE2 : Bloom
//   1. PSBloomPrefilter  : HDR → 半分の解像度。13 点で縮小し、しきい値 (ひざでなだらかに) を超えた分だけ残す
//   2. PSBloomDownsample : 1/2 → 1/4 → … (13 点。縮小の時のちらつきが少ない並び)
//   3. PSBloomUpsample   : 小さい段から、テント (3x3) で拡大して 1 つ上の段と混ぜる (散らばり = 小さい段の割合)
//   合成はトーンマップ (PSTonemapUber) が行う
// ==============================================================
float3 downsample13(uint slot, float2 uv)
{
    const float2 t = texelSize(slot);
    const float3 a = sampleInput(slot, uv + t * float2(-2, -2)).rgb;
    const float3 b = sampleInput(slot, uv + t * float2( 0, -2)).rgb;
    const float3 c = sampleInput(slot, uv + t * float2( 2, -2)).rgb;
    const float3 d = sampleInput(slot, uv + t * float2(-1, -1)).rgb;
    const float3 e = sampleInput(slot, uv + t * float2( 1, -1)).rgb;
    const float3 f = sampleInput(slot, uv + t * float2(-2,  0)).rgb;
    const float3 g = sampleInput(slot, uv).rgb;
    const float3 h = sampleInput(slot, uv + t * float2( 2,  0)).rgb;
    const float3 i = sampleInput(slot, uv + t * float2(-1,  1)).rgb;
    const float3 j = sampleInput(slot, uv + t * float2( 1,  1)).rgb;
    const float3 k = sampleInput(slot, uv + t * float2(-2,  2)).rgb;
    const float3 l = sampleInput(slot, uv + t * float2( 0,  2)).rgb;
    const float3 m = sampleInput(slot, uv + t * float2( 2,  2)).rgb;
    // 真ん中の 4 点 (0.5) + 四隅の 4 つの 2x2 (0.125 ずつ)
    return (d + e + i + j) * 0.125f + (a + b + f + g) * 0.03125f + (b + c + g + h) * 0.03125f + (f + g + k + l) * 0.03125f + (g + h + l + m) * 0.03125f;
}

//   g_Inputs[0].x : HDR / g_Params[0] : x = しきい値 / y = ひざ (しきい値の前後のなだらかな幅) / z = 明るさの上限 (ちらつき止め)
float4 PSBloomPrefilter(FullscreenOutput input) : SV_TARGET
{
    const float3 color = min(downsample13(g_Inputs[0].x, input.UV), g_Params[0].z);
    const float brightness = max(color.r, max(color.g, color.b));
    const float threshold  = g_Params[0].x;
    const float knee       = max(g_Params[0].y, 1e-4f);
    float soft = clamp(brightness - threshold + knee, 0.0f, 2.0f * knee);
    soft = soft * soft / (4.0f * knee);
    const float contribution = max(soft, brightness - threshold) / max(brightness, 1e-4f);
    return float4(color * contribution, 1.0f);
}

float4 PSBloomDownsample(FullscreenOutput input) : SV_TARGET
{
    return float4(downsample13(g_Inputs[0].x, input.UV), 1.0f);
}

//   g_Inputs[0] : x = 同じ段の縮小した物 (細かい) / y = 1 つ下の段の結果 (粗い) / g_Params[0].x = 散らばり (0〜1)
float4 PSBloomUpsample(FullscreenOutput input) : SV_TARGET
{
    const uint   low = g_Inputs[0].y;
    const float2 t   = texelSize(low);
    float3 tent = sampleInput(low, input.UV).rgb * 4.0f;
    tent += (sampleInput(low, input.UV + float2(-t.x, 0)).rgb + sampleInput(low, input.UV + float2(t.x, 0)).rgb +
             sampleInput(low, input.UV + float2(0, -t.y)).rgb + sampleInput(low, input.UV + float2(0, t.y)).rgb) * 2.0f;
    tent += sampleInput(low, input.UV + float2(-t.x, -t.y)).rgb + sampleInput(low, input.UV + float2(t.x, -t.y)).rgb +
            sampleInput(low, input.UV + float2(-t.x,  t.y)).rgb + sampleInput(low, input.UV + float2(t.x,  t.y)).rgb;
    tent *= 1.0f / 16.0f;
    const float3 high = sampleInput(g_Inputs[0].x, input.UV).rgb;
    return float4(lerp(high, tent, saturate(g_Params[0].x)), 1.0f);
}

// ==============================================================
// v2.6 PE2 : Lens Flare (画面の明るい所から作る。ライトごとの設定は要らない)
//   画面の中心の反対側に明るい所を映した「ゴースト」を何個か並べ、中心の周りに輪 (ハロー) を作る
//   g_Inputs[0].x : 明るい所 (Bloom の 1/4 の段など)
//   PassData(0) : x = ゴーストの数 / y = 間隔 / z = ハローの半径 / w = ハローの強さ
//   PassData(1) : x = 色のずれ (色収差) / y = しきい値 (さらに引く) / z = ゴーストの強さ
//   PassData(2) : xyz = 色
// ==============================================================
float3 flareSample(uint slot, float2 uv, float2 direction, float distortion, float threshold)
{
    // 色ごとに少しずらして読む (レンズの色収差)
    const float3 c = float3(sampleInput(slot, uv - direction * distortion).r,
                            sampleInput(slot, uv).g,
                            sampleInput(slot, uv + direction * distortion).b);
    return max(c - threshold, 0.0f);
}

float4 PSLensFlare(FullscreenOutput input) : SV_TARGET
{
    const uint   src = g_Inputs[0].x;
    const float4 p0 = PassData(0);
    const float4 p1 = PassData(1);
    const float4 p2 = PassData(2);
    const float2 uv = 1.0f - input.UV;                  // 中心について反対側
    const float2 ghostVector = (0.5f - uv) * p0.y;
    const float2 direction = normalize(ghostVector + 1e-5f);
    const float  distortion = p1.x * 0.01f;
    float3 result = 0.0f;
    const int ghosts = (int)clamp(p0.x, 0.0f, 12.0f);
    [loop]
    for (int i = 0; i < ghosts; ++i)
    {
        const float2 offset = frac(uv + ghostVector * i);
        // 中心に近い物ほど強く (画面の端の物は弱く)
        const float weight = pow(saturate(1.0f - length(0.5f - offset) / 0.70710678f), 10.0f);
        // ゴーストごとに少し色を変える
        const float3 hue = 0.6f + 0.4f * cos(6.2831853f * (i * 0.17f + float3(0.0f, 0.33f, 0.67f)));
        result += flareSample(src, offset, direction, distortion, p1.y) * weight * hue;
    }
    result *= p1.z;
    // ハロー : 中心から一定の半径の輪
    const float2 aspect = float2(g_ScreenSize.x / max(g_ScreenSize.y, 1.0f), 1.0f);
    const float2 haloVector = normalize((0.5f - uv) * aspect + 1e-5f) / aspect * p0.z;
    const float2 haloUv = uv + haloVector;
    const float haloWeight = pow(saturate(1.0f - length((0.5f - frac(haloUv)) * aspect) / 0.70710678f), 5.0f);
    result += flareSample(src, haloUv, direction, distortion, p1.y) * haloWeight * p0.w;
    return float4(result * p2.rgb, 1.0f);
}

// ==============================================================
// v2.6 PE2 : God Ray (光の筋。太陽 = メインの平行光源の画面の位置へ向かって、明るい空を放射状にぼかす)
//   PSGodRayMask      : 光る所 (空 = 深度が一番奥。または明るい所) × 太陽の周りの円 → 縮小バッファ
//   PSGodRayBlur      : 太陽の位置へ向かって読み、だんだん弱く (減衰) 足す
//   PSGodRayComposite : 元の絵 + 筋 × 色 × 強さ (太陽が画面の外 / 後ろの時は弱める)
// ==============================================================

// 光の進む向き → 太陽の画面の位置 (UV)。fade = 見えている度合い (後ろなら 0、画面の外へ出るほど 0 へ)
float2 sunScreenUv(float3 lightDirection, out float fade)
{
    const float4 viewDir = mul(float4(-lightDirection, 0.0f), g_ViewMatrix);
    const float4 clip = mul(float4(viewDir.xyz, 0.0f), g_ProjectionMatrix);
    if (clip.w <= 1e-4f) { fade = 0.0f; return float2(0.5f, 0.5f); }
    const float2 ndc = clip.xy / clip.w;
    fade = saturate(1.0f - (max(abs(ndc.x), abs(ndc.y)) - 1.0f) / 0.75f);
    return float2(ndc.x * 0.5f + 0.5f, 0.5f - ndc.y * 0.5f);
}

//   g_Inputs[0] : x = HDR / y = 深度
//   PassData(0) : xyz = 光の進む向き / w = しきい値 (明るさ)
//   PassData(1) : x = 太陽の周りの円の半径 (画面の高さ = 1) / y = 1 なら空 (一番奥) だけ
float4 PSGodRayMask(FullscreenOutput input) : SV_TARGET
{
    const float4 p0 = PassData(0);
    const float4 p1 = PassData(1);
    float fade;
    const float2 sun = sunScreenUv(p0.xyz, fade);
    if (fade <= 0.0f) return 0.0f;
    float w, h;
    g_Textures[g_Inputs[0].y].GetDimensions(w, h);
    const float depth = g_Textures[g_Inputs[0].y].Load(int3(min(input.UV * float2(w, h), float2(w, h) - 1.0f), 0)).r;
    if (p1.y > 0.5f && depth < 1.0f) return 0.0f;
    const float3 color = downsample13(g_Inputs[0].x, input.UV);   // 縮小の時のちらつきを抑える
    const float  luma  = dot(color, float3(0.2126f, 0.7152f, 0.0722f));
    const float  bright = max(luma - p0.w, 0.0f) / max(luma, 1e-4f);
    const float2 aspect = float2(g_ScreenSize.x / max(g_ScreenSize.y, 1.0f), 1.0f);
    const float disc = saturate(1.0f - length((input.UV - sun) * aspect) / max(p1.x, 1e-3f));
    return float4(color * bright * disc * disc, 1.0f);
}

//   g_Inputs[0].x : マスク (縮小) / PassData(0) : xyz = 光の進む向き / w = 読む回数
//   PassData(1) : x = 長さ (1 で太陽まで) / y = 減衰 (1 回ごとの重みの倍率) / z = 重み
float4 PSGodRayBlur(FullscreenOutput input) : SV_TARGET
{
    const float4 p0 = PassData(0);
    const float4 p1 = PassData(1);
    float fade;
    const float2 sun = sunScreenUv(p0.xyz, fade);
    const int samples = (int)clamp(p0.w, 4.0f, 96.0f);
    const float2 delta = (sun - input.UV) * p1.x / samples;
    float2 uv = input.UV;
    float  weight = 1.0f;
    float3 sum = 0.0f;
    [loop]
    for (int i = 0; i < samples; ++i)
    {
        sum += sampleInput(g_Inputs[0].x, uv).rgb * weight;
        weight *= p1.y;
        uv += delta;
    }
    return float4(sum * p1.z / samples, 1.0f);
}

//   g_Inputs[0] : x = 元の絵 / y = 筋 (縮小) / PassData(0) : xyz = 光の進む向き / PassData(1) : xyz = 色 × 強さ
float4 PSGodRayComposite(FullscreenOutput input) : SV_TARGET
{
    const float4 p0 = PassData(0);
    const float4 p1 = PassData(1);
    float fade;
    sunScreenUv(p0.xyz, fade);
    const float4 source = g_Textures[g_Inputs[0].x].Load(int3(input.Position.xy, 0));
    const float3 rays = sampleInput(g_Inputs[0].y, input.UV).rgb;
    return float4(source.rgb + rays * p1.rgb * fade, source.a);
}
