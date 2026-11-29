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

// ==============================================================
// v2.7 PE3 : 共通 : C# が送るカメラの行列 (System.Numerics の行ベクトル形式。float4x4(行 0..3) を mul(v, m) で使う)
// ==============================================================
float4x4 passMatrix(uint first)
{
    return float4x4(PassData(first), PassData(first + 1), PassData(first + 2), PassData(first + 3));
}

// 深度 → ワールドの位置 (逆行列 invViewProj は C# の行列)
float3 worldFromDepth(float2 uv, float depth, float4x4 invViewProj)
{
    const float4 clip  = float4(uv.x * 2.0f - 1.0f, 1.0f - uv.y * 2.0f, depth, 1.0f);
    const float4 world = mul(clip, invViewProj);
    return world.xyz / world.w;
}

float loadDepth(uint slot, float2 uv)
{
    float w, h;
    g_Textures[slot].GetDimensions(w, h);
    return g_Textures[slot].Load(int3(min(uv * float2(w, h), float2(w, h) - 1.0f), 0)).r;
}

// ==============================================================
// v2.7 PE3 : Motion Blur (カメラの動き。深度から位置を戻し、前のフレームの行列で前の画面の位置を求める)
//   g_Inputs[0] : x = 今の絵 / y = 深度
//   PassData(0..3) : 今のビュー × 投影の逆行列 / PassData(4..7) : 前のフレームのビュー × 投影
//   PassData(8)    : x = シャッター (速度の倍率。1 = 1 フレーム分) / y = 長さの上限 (UV) / z = 読む回数
// ==============================================================
float4 PSMotionBlur(FullscreenOutput input) : SV_TARGET
{
    const uint   src = g_Inputs[0].x;
    const float4 p8  = PassData(8);
    const float  depth = loadDepth(g_Inputs[0].y, input.UV);
    const float3 world = worldFromDepth(input.UV, depth, passMatrix(0));
    const float4 previous = mul(float4(world, 1.0f), passMatrix(4));
    if (previous.w <= 1e-4f) return g_Textures[src].Load(int3(input.Position.xy, 0));
    const float2 previousUv = float2(previous.x / previous.w * 0.5f + 0.5f, 0.5f - previous.y / previous.w * 0.5f);
    float2 velocity = (input.UV - previousUv) * p8.x;
    const float speed = length(velocity);
    if (speed > p8.y) velocity *= p8.y / speed;
    const float4 center = g_Textures[src].Load(int3(input.Position.xy, 0));
    if (length(velocity * g_ScreenSize) < 0.5f) return center;   // 半ピクセルより遅ければ読まない
    const int samples = (int)clamp(p8.z, 2.0f, 32.0f);
    float3 sum = 0.0f;
    [loop]
    for (int i = 0; i < samples; ++i)
    {
        const float t = i / (samples - 1.0f) - 0.5f;
        sum += sampleInput(src, input.UV + velocity * t).rgb;
    }
    return float4(sum / samples, center.a);
}

// ==============================================================
// v2.7 PE3 : DoF (被写界深度)
//   CoC (ボケの半径。ピクセル。手前は負、奥は正) を深度から求め、半分の解像度で円形に集めてぼかし、元の絵と混ぜる
//   PassData(0..3) : 今のビュー × 投影の逆行列
//   PassData(4) : xyz = カメラの位置 / w = 方式 (0 = Gaussian、1 = Bokeh)
//   PassData(5) : xyz = カメラの前の向き / w = ピントの距離 (自動の時は g_Inputs[1].x の 1x1 を読む)
//   PassData(6) : Gaussian : x = ピントの合う幅 (前後) / y = 奥がぼけきるまでの距離 / z = 手前がぼけきるまでの距離 / w = 1 なら手前もぼかす
//                 Bokeh    : x = 焦点距離 (mm) / y = 絞り (F 値) / z = 画面の高さのピクセル数 / w = 1 なら手前もぼかす
//   PassData(7) : x = ボケの最大の半径 (画面のピクセル) / y = 1 なら自動のピント / z = 集める点の数
// ==============================================================
float dofDistance(float2 uv, float depth)
{
    if (depth >= 1.0f) return 1e6f;
    const float3 world = worldFromDepth(uv, depth, passMatrix(0));
    return max(dot(world - PassData(4).xyz, PassData(5).xyz), 0.0f);
}

float dofFocus()
{
    const float4 p5 = PassData(5);
    if (PassData(7).y > 0.5f) return max(g_Textures[g_Inputs[1].x].Load(int3(0, 0, 0)).r, 0.01f);
    return max(p5.w, 0.01f);
}

// ピクセル (画面の大きさ) の CoC。手前は負
float dofCoc(float distance)
{
    const float4 p4 = PassData(4);
    const float4 p6 = PassData(6);
    const float  maxRadius = PassData(7).x;
    const float  focus = dofFocus();
    float coc;
    if (p4.w < 0.5f)
    {
        const float far  = saturate((distance - (focus + p6.x)) / max(p6.y, 1e-3f));
        const float near = saturate(((focus - p6.x) - distance) / max(p6.z, 1e-3f));
        coc = (far - near * p6.w) * maxRadius;
    }
    else
    {
        // 薄いレンズ : CoC (mm) = f^2 (d - s) / (N d (s - f))。センサーの高さ 24mm として画面のピクセルに
        const float f = p6.x;
        const float s = max(focus * 1000.0f, f + 1.0f);
        const float d = max(distance * 1000.0f, 1.0f);
        const float mm = f * f * (d - s) / (max(p6.y, 0.5f) * d * (s - f));
        coc = clamp(mm / 24.0f * p6.z, -maxRadius, maxRadius);
        if (coc < 0.0f) coc *= p6.w;
    }
    return coc;
}

//   自動のピント : 画面の中心 5 点の距離の近い物へ、少しずつ寄せる (1x1 の R32F。前の値 g_Inputs[0].y)
//   g_Inputs[0].x = 深度 / .y = 前のピント / g_Params[0].x = 寄せる割合 (0〜1)
float4 PSDofFocus(FullscreenOutput input) : SV_TARGET
{
    const uint depth = g_Inputs[0].x;
    float nearest = 1e6f;
    const float2 points[5] = { float2(0.5f, 0.5f), float2(0.47f, 0.5f), float2(0.53f, 0.5f), float2(0.5f, 0.46f), float2(0.5f, 0.54f) };
    [unroll]
    for (int i = 0; i < 5; ++i) nearest = min(nearest, dofDistance(points[i], loadDepth(depth, points[i])));
    nearest = min(nearest, 1000.0f);
    const float previous = g_Textures[g_Inputs[0].y].Load(int3(0, 0, 0)).r;
    const float focus = previous <= 0.0f ? nearest : lerp(previous, nearest, saturate(g_Params[0].x));
    return float4(focus, 0.0f, 0.0f, 1.0f);
}

//   半分の解像度へ : 色と CoC (半分の解像度のピクセル)。CoC は 4 つの深度の絶対値の一番大きい物 (ボケの縁を切らない)
//   g_Inputs[0] : x = 今の絵 / y = 深度 / g_Inputs[1].x = 自動のピント
float4 PSDofPrefilter(FullscreenOutput input) : SV_TARGET
{
    const uint src = g_Inputs[0].x;
    const float2 t = g_InvScreenSize;
    const float3 color = sampleInput(src, input.UV).rgb;
    float coc = 0.0f;
    [unroll]
    for (int i = 0; i < 4; ++i)
    {
        const float2 uv = input.UV + float2((i & 1) ? 0.5f : -0.5f, (i & 2) ? 0.5f : -0.5f) * t;
        const float c = dofCoc(dofDistance(uv, loadDepth(g_Inputs[0].y, uv)));
        if (abs(c) > abs(coc)) coc = c;
    }
    return float4(color, coc * 0.5f);
}

//   円形に集める (半分の解像度)。黄金角で並べた点。奥のボケはピントの合った手前の物に重ならないように、手前のボケは外へにじむように
//   g_Inputs[0].x = 半分の解像度の (色, CoC) / PassData(7) : x = 最大の半径 (画面のピクセル) / z = 点の数
//   出力 : rgb = ぼかした色 / a = 手前のボケが覆う割合
float4 PSDofGather(FullscreenOutput input) : SV_TARGET
{
    const uint   src = g_Inputs[0].x;
    const float2 texel = texelSize(src);
    const float4 center = sampleInput(src, input.UV);
    const float  maxRadius = PassData(7).x * 0.5f;   // 半分の解像度のピクセル
    const int    count = (int)clamp(PassData(7).z, 8.0f, 64.0f);
    float3 sum = center.rgb;
    float  weight = 1.0f;
    float  near = saturate(-center.a);
    [loop]
    for (int i = 1; i < count; ++i)
    {
        const float  r = sqrt((float)i / count) * maxRadius;
        const float  angle = i * 2.39996323f;
        const float2 offset = float2(cos(angle), sin(angle)) * r;
        const float4 s = sampleInput(src, input.UV + offset * texel);
        const float  reach = abs(s.a) - r + 1.0f;             // その点のボケがここまで届くか
        float w = saturate(reach);
        if (s.a > 0.0f) w *= saturate(abs(center.a) - r + 1.0f);   // 奥のボケは、ここ自体がぼけている時だけ (手前のピントの合った物に重ねない)
        sum += s.rgb * w;
        weight += w;
        if (s.a < 0.0f) near = max(near, saturate(reach) * saturate(-s.a / 2.0f));
    }
    return float4(sum / weight, near);
}

//   元の絵と混ぜる (画面の解像度)。g_Inputs[0] : x = 今の絵 / y = 深度 / z = ぼかした物 / g_Inputs[1].x = 自動のピント
float4 PSDofComposite(FullscreenOutput input) : SV_TARGET
{
    const float4 source  = g_Textures[g_Inputs[0].x].Load(int3(input.Position.xy, 0));
    const float4 blurred = sampleInput(g_Inputs[0].z, input.UV);
    const float  coc = dofCoc(dofDistance(input.UV, loadDepth(g_Inputs[0].y, input.UV)));
    const float  t = max(saturate(abs(coc) - 0.5f), blurred.a);
    return float4(lerp(source.rgb, blurred.rgb, t), source.a);
}

// ==============================================================
// v2.7 PE3 : Edge Outline (深度と法線の差で、画面全体に線を引く。トゥーンの線)
//   g_Inputs[0] : x = 今の絵 (画面の色) / y = 深度 / z = 法線 (Deferred の G-Buffer。無ければ深度だけ)
//   PassData(0..3) : 今のビュー × 投影の逆行列
//   PassData(4) : xyz = カメラの位置 / w = 線の太さ (ピクセル)
//   PassData(5) : xyz = カメラの前の向き / w = 深度のしきい値 (距離に対する割合)
//   PassData(6) : xyz = 線の色 / w = 強さ
//   PassData(7) : x = 法線のしきい値 (0〜2) / y = 1 なら法線を使う / z = 薄くし始める距離 / w = 消える距離
// ==============================================================
float edgeDistance(float2 uv)
{
    const float depth = loadDepth(g_Inputs[0].y, uv);
    if (depth >= 1.0f) return 1e5f;
    const float3 world = worldFromDepth(uv, depth, passMatrix(0));
    return max(dot(world - PassData(4).xyz, PassData(5).xyz), 1e-3f);
}

float4 PSEdgeOutline(FullscreenOutput input) : SV_TARGET
{
    const float4 p4 = PassData(4);
    const float4 p5 = PassData(5);
    const float4 p6 = PassData(6);
    const float4 p7 = PassData(7);
    const float4 source = g_Textures[g_Inputs[0].x].Load(int3(input.Position.xy, 0));
    const float2 step = g_InvScreenSize * max(p4.w, 0.5f);
    const float  c = edgeDistance(input.UV);
    const float  l = edgeDistance(input.UV - float2(step.x, 0));
    const float  r = edgeDistance(input.UV + float2(step.x, 0));
    const float  u = edgeDistance(input.UV - float2(0, step.y));
    const float  d = edgeDistance(input.UV + float2(0, step.y));
    // 2 次の差 (平らな面の傾きでは 0 になる) を距離で割る。手前の物の外側の縁だけを拾うように、手前 (近い方) の距離で割る
    const float laplace = abs(l + r - 2.0f * c) + abs(u + d - 2.0f * c);
    float edge = saturate((laplace / min(c, min(min(l, r), min(u, d))) - p5.w) * 8.0f);
    if (p7.y > 0.5f)
    {
        const uint n = g_Inputs[0].z;
        const float3 nc = g_Textures[n].SampleLevel(g_PointClamp, input.UV, 0).xyz;
        const float3 nl = g_Textures[n].SampleLevel(g_PointClamp, input.UV - float2(step.x, 0), 0).xyz;
        const float3 nr = g_Textures[n].SampleLevel(g_PointClamp, input.UV + float2(step.x, 0), 0).xyz;
        const float3 nu = g_Textures[n].SampleLevel(g_PointClamp, input.UV - float2(0, step.y), 0).xyz;
        const float3 nd = g_Textures[n].SampleLevel(g_PointClamp, input.UV + float2(0, step.y), 0).xyz;
        const float difference = length(nl - nc) + length(nr - nc) + length(nu - nc) + length(nd - nc);
        edge = max(edge, saturate((difference - p7.x) * 4.0f));
    }
    // 遠い所は薄く (細かい物が線だらけにならないように)
    edge *= 1.0f - saturate((c - p7.z) / max(p7.w - p7.z, 1e-3f));
    const float3 color = lerp(source.rgb, p6.rgb, saturate(edge * p6.w));
    return float4(color, dot(color, float3(0.299f, 0.587f, 0.114f)));   // アルファに明るさ (FXAA が読む)
}

// ==============================================================
// v2.7 PE3 : Object Outline (Outline の付いた物の形の周りを塗る)
//   1. 印 (ScenePass::Mask。R8 = 番号 / 255)
//   2. PSOutlineDilateH : 横に半径 R の中で一番近い印の物までの横の距離と番号 (RG16F)
//   3. PSOutlineDilateV : 縦に見て、(横の距離, 縦の距離) から一番近い物 (ユークリッド距離) と番号
//   4. PSOutlineComposite : 印の外で、距離が番号の太さより近い所を色で塗る (縁は 1 ピクセルでなめらかに)
//   g_Params[0].x = 探す半径 R (ピクセル。最大 24)
// ==============================================================
float outlineSlot(uint mask, int2 pixel)
{
    return round(g_Textures[mask].Load(int3(pixel, 0)).r * 255.0f);
}

float4 PSOutlineDilateH(FullscreenOutput input) : SV_TARGET
{
    const uint mask = g_Inputs[0].x;
    const int2 pixel = int2(input.Position.xy);
    const int  radius = (int)clamp(g_Params[0].x, 1.0f, 24.0f);
    float best = 1e4f, slot = 0.0f;
    [loop]
    for (int dx = -radius; dx <= radius; ++dx)
    {
        const float s = outlineSlot(mask, int2(clamp(pixel.x + dx, 0, (int)g_ScreenSize.x - 1), pixel.y));
        if (s > 0.0f && abs(dx) < best) { best = abs(dx); slot = s; }
    }
    return float4(best, slot, 0.0f, 0.0f);
}

float4 PSOutlineDilateV(FullscreenOutput input) : SV_TARGET
{
    const uint horizontal = g_Inputs[0].x;
    const int2 pixel = int2(input.Position.xy);
    const int  radius = (int)clamp(g_Params[0].x, 1.0f, 24.0f);
    float best = 1e8f, slot = 0.0f;
    [loop]
    for (int dy = -radius; dy <= radius; ++dy)
    {
        const float2 h = g_Textures[horizontal].Load(int3(pixel.x, clamp(pixel.y + dy, 0, (int)g_ScreenSize.y - 1), 0)).rg;
        if (h.y <= 0.0f) continue;
        const float d2 = h.x * h.x + dy * dy;
        if (d2 < best) { best = d2; slot = h.y; }
    }
    return float4(sqrt(best), slot, 0.0f, 0.0f);
}

//   g_Inputs[0] : x = 今の絵 / y = 縦の結果 / z = 印 / g_Params[0].y = 強さ
//   PassData(番号) : xyz = 色 (線形) / w = 太さ (ピクセルの整数) + 不透明度 × 0.999 (小数の部分。0 なら不透明)
float4 PSOutlineComposite(FullscreenOutput input) : SV_TARGET
{
    const float4 source = g_Textures[g_Inputs[0].x].Load(int3(input.Position.xy, 0));
    if (g_Params[0].z > 0.5f)   // 確認用 : 印 (赤) と、近い物までの距離 (緑)
    {
        const float2 n = g_Textures[g_Inputs[0].y].Load(int3(input.Position.xy, 0)).rg;
        return float4(outlineSlot(g_Inputs[0].z, int2(input.Position.xy)) > 0.0f ? 1.0f : 0.0f, n.y > 0.0f ? saturate(1.0f - n.x / 16.0f) : 0.0f, 0.0f, 1.0f);
    }
    if (outlineSlot(g_Inputs[0].z, int2(input.Position.xy)) > 0.0f) return source;   // 物の中は塗らない
    const float2 nearest = g_Textures[g_Inputs[0].y].Load(int3(input.Position.xy, 0)).rg;
    if (nearest.y <= 0.0f) return source;
    const float4 entry = PassData((uint)nearest.y);
    const float  width = floor(entry.w);
    const float  opacity = frac(entry.w) > 0.0f ? frac(entry.w) / 0.999f : 1.0f;
    const float  a = saturate(width + 0.5f - nearest.x) * opacity * g_Params[0].y;
    const float3 color = lerp(source.rgb, entry.rgb, a);
    return float4(color, dot(color, float3(0.299f, 0.587f, 0.114f)));
}

// ==============================================================
// v2.8 PE4 : SSR (画面の反射)
//   不透明を描いた後の HDR の写しと深度から、反射の向きへ光線を進め、画面の中で当たった所の色を読む (当たらなければ何もしない)
//   Deferred : G-Buffer の法線 (g_Inputs[0].z) と金属・粗さ (g_Inputs[0].w)。Forward : 法線は深度から作り、粗さは設定の値 (近似)
//   PSSsrTrace : 縮小バッファへ (rgb = 反射の色 / a = 混ぜる割合) → (ぼかす) → PSSsrComposite : アルファブレンドで HDR へ重ねる
//   PassData(0..3) : 今のビュー × 投影 / PassData(4..7) : その逆行列
//   PassData(8)  : xyz = カメラの位置 / w = 強さ
//   PassData(9)  : x = 最長の距離 (m) / y = 歩数 / z = 厚み (m) / w = 粗さの上限 (これより粗い所は反射しない)
//   PassData(10) : x = 1 なら G-Buffer を使う / y = Forward の粗さ / z = 画面の端で消す幅 (UV) / w = 歩幅の伸び (1 歩ごとの倍率)
// ==============================================================
float3 ssrNormal(float2 uv, float3 P)
{
    if (PassData(10).x > 0.5f)
    {
        const float3 n = g_Textures[g_Inputs[0].z].SampleLevel(g_PointClamp, uv, 0).xyz;
        if (dot(n, n) > 1e-4f) return normalize(n);
    }
    // 深度から作る : 左右 / 上下のうち、自分に近い方の点を使う (物の縁で隣の物の点を使わない)
    const float4x4 inv = passMatrix(4);
    const float2 t = g_InvScreenSize;
    const uint depth = g_Inputs[0].y;
    const float3 l = worldFromDepth(uv - float2(t.x, 0), loadDepth(depth, uv - float2(t.x, 0)), inv);
    const float3 r = worldFromDepth(uv + float2(t.x, 0), loadDepth(depth, uv + float2(t.x, 0)), inv);
    const float3 u = worldFromDepth(uv - float2(0, t.y), loadDepth(depth, uv - float2(0, t.y)), inv);
    const float3 d = worldFromDepth(uv + float2(0, t.y), loadDepth(depth, uv + float2(0, t.y)), inv);
    const float3 dx = length(r - P) < length(P - l) ? r - P : P - l;
    const float3 dy = length(d - P) < length(P - u) ? d - P : P - u;
    float3 n = normalize(cross(dy, dx));
    if (dot(n, PassData(8).xyz - P) < 0.0f) n = -n;
    return n;
}

float4 PSSsrTrace(FullscreenOutput input) : SV_TARGET
{
    const uint src = g_Inputs[0].x;
    const uint depthSlot = g_Inputs[0].y;
    const float4 p8  = PassData(8);
    const float4 p9  = PassData(9);
    const float4 p10 = PassData(10);
    const float depth = loadDepth(depthSlot, input.UV);
    if (depth >= 1.0f) return 0.0f;

    const float4x4 viewProj = passMatrix(0);
    const float4x4 inv = passMatrix(4);
    const float3 P = worldFromDepth(input.UV, depth, inv);
    const float3 N = ssrNormal(input.UV, P);
    float roughness = p10.y;
    float metallic  = 0.0f;
    if (p10.x > 0.5f)
    {
        const float4 m = g_Textures[g_Inputs[0].w].SampleLevel(g_PointClamp, input.UV, 0);
        metallic = m.x;
        roughness = m.y;
    }
    if (roughness > p9.w) return 0.0f;

    const float3 V = normalize(P - p8.xyz);
    const float3 R = reflect(V, N);
    const int steps = (int)clamp(p9.y, 4.0f, 128.0f);
    // 縞を抑えるため、ピクセルごとに最初の 1 歩をずらす (Interleaved Gradient Noise)
    const float noise = frac(52.9829189f * frac(dot(input.Position.xy, float2(0.06711056f, 0.00583715f))));
    const float growth = max(p10.w, 1.0f);
    float step = p9.x / steps;
    float t = step * (0.5f + noise);
    float2 hitUv = 0.0f;
    float hitStep = -1.0f;
    float previousT = 0.0f;
    [loop]
    for (int i = 0; i < steps; ++i)
    {
        const float3 Q = P + R * t;
        const float4 clip = mul(float4(Q, 1.0f), viewProj);
        if (clip.w <= 1e-4f) break;
        const float2 uv = float2(clip.x / clip.w * 0.5f + 0.5f, 0.5f - clip.y / clip.w * 0.5f);
        if (any(uv < 0.0f) || any(uv > 1.0f)) break;
        const float sceneDepth = loadDepth(depthSlot, uv);
        if (sceneDepth < 1.0f)
        {
            const float3 S = worldFromDepth(uv, sceneDepth, inv);
            const float diff = distance(Q, p8.xyz) - distance(S, p8.xyz);   // 正 = 光線が面の向こう側
            if (diff > 0.0f && diff < p9.z * (1.0f + t * 0.05f))
            {
                // 前の歩との間を 4 回半分に分けて、当たった所を詰める
                float lo = previousT, hi = t;
                [unroll]
                for (int k = 0; k < 4; ++k)
                {
                    const float mid = (lo + hi) * 0.5f;
                    const float3 M = P + R * mid;
                    const float4 c = mul(float4(M, 1.0f), viewProj);
                    const float2 muv = float2(c.x / c.w * 0.5f + 0.5f, 0.5f - c.y / c.w * 0.5f);
                    const float3 MS = worldFromDepth(muv, loadDepth(depthSlot, muv), inv);
                    if (distance(M, p8.xyz) > distance(MS, p8.xyz)) hi = mid; else lo = mid;
                }
                const float4 hc = mul(float4(P + R * hi, 1.0f), viewProj);
                hitUv = float2(hc.x / hc.w * 0.5f + 0.5f, 0.5f - hc.y / hc.w * 0.5f);
                hitStep = (float)i;
                break;
            }
        }
        previousT = t;
        t += step;
        step *= growth;
    }
    if (hitStep < 0.0f) return 0.0f;

    // 混ぜる割合 : フレネル × 粗さ × 画面の端 × 遠さ × 強さ
    const float3 color = sampleInput(src, hitUv).rgb;
    const float  f0 = lerp(0.04f, 0.9f, metallic);
    const float  fresnel = f0 + (1.0f - f0) * pow(1.0f - saturate(dot(N, -V)), 5.0f);
    const float2 edge = min(hitUv, 1.0f - hitUv);
    const float  edgeFade = saturate(min(edge.x, edge.y) / max(p10.z, 1e-3f));
    const float  distanceFade = 1.0f - hitStep / steps;
    const float  roughFade = 1.0f - saturate(roughness / max(p9.w, 1e-3f));
    const float  weight = saturate(p8.w * fresnel * edgeFade * distanceFade * roughFade);
    return float4(color * weight, weight);   // 乗算済み (ぼかしても縁が黒くならない)
}

//   乗算済みの反射を HDR へ重ねる (C# の FullscreenBlend.Premultiplied : 色 + HDR × (1 - a))。g_Inputs[0].x = 反射 (縮小してもよい)
float4 PSSsrComposite(FullscreenOutput input) : SV_TARGET
{
    return sampleInput(g_Inputs[0].x, input.UV);
}
