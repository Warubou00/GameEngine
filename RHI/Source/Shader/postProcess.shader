// ==============================================================
// postProcess.shader
//
// ポストエフェクト (全画面のシェーダー)。C# の描画パスが LoadFullscreenShader で読み込む
//   VSFullscreen : 全画面の三角形
//   PSTonemap    : HDR (線形) → 画面の色 (露出 / トーンマップ / ガンマ)
//   PSParticleComposite : 縮小バッファに描いた GPU パーティクルを HDR へ重ねる (乗算済みアルファの合成で)
//
// ルートシグネチャはシーンと同じ (Pipeline.cpp)。読むテクスチャは g_Inputs の番号で受け取る
// ※この文字コードは UTF-8 (BOMなし)。FXC は BOM を読めないため BOM を付けないこと
// ==============================================================

Texture2D    g_Textures[4096] : register(t0, space1);
SamplerState g_PointClamp     : register(s1);
SamplerState g_LinearClamp    : register(s2);

// フレームの定数 (hlslTemplate.shader の FrameData と同じ並び)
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

// パスの値 (RenderCommand.Inputs / Params)
cbuffer PassConstants : register(b1)
{
    uint4  g_Inputs[2];
    float4 g_Params[2];
};

// v2.5 : 値の塊 (C# の DrawFullscreenConstants)。先頭の位置は g_Params[1].w)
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

// ACES (Narkowicz の近似)。明るい所を白く飛ばさず、なだらかに丸める
float3 acesFilm(float3 x)
{
    return saturate((x * (2.51f * x + 0.03f)) / (x * (2.43f * x + 0.59f) + 0.14f));
}

// v7.2 : Khronos PBR Neutral。0.76 までの色はほぼそのまま (色相 / 彩度を保つ)、それより明るい所だけ丸めて白へ少し寄せる
float3 neutralTonemap(float3 color)
{
    const float startCompression = 0.8f - 0.04f;
    const float desaturation     = 0.15f;
    const float x      = min(color.r, min(color.g, color.b));
    const float offset = x < 0.08f ? x - 6.25f * x * x : 0.04f;
    color -= offset;
    const float peak = max(color.r, max(color.g, color.b));
    if (peak < startCompression) return color;
    const float d       = 1.0f - startCompression;
    const float newPeak = 1.0f - d * d / (peak + d - startCompression);
    color *= newPeak / peak;
    const float g = 1.0f - 1.0f / (desaturation * (peak - newPeak) + 1.0f);
    return lerp(color, newPeak.xxx, g);
}

// 方法 (0 なし / 1 Reinhard / 2 ACES / 3 Neutral) で丸める。v7.2 : PSTonemap と PSTonemapUber で同じ式にするため関数にした
float3 applyTonemap(float3 color, uint method)
{
    if (method == 1)      return color / (1.0f + color);
    if (method == 2)      return acesFilm(color);
    if (method == 3)      return neutralTonemap(color);
    return color;
}

// ==============================================================
// トーンマップ
//   g_Inputs[0]   : x = HDR の色 / y = 環境光 / z = 遮蔽 (y, z は g_Params[1].x = 1 の時だけ)
//   g_Params[0]   : x = 露出 (倍率) / y = 方法 (0 なし / 1 Reinhard / 2 ACES / 3 Neutral) / z = ガンマ (2.2)
//                   w = 1 ならアルファに明るさ (luma) を書く (FXAA が GatherAlpha で 4 ピクセル分をまとめて読む)
//   g_Params[1]   : x = 1 なら「環境光 × 遮蔽」を足す (Forward + SSAO。環境光とライトの光を分けて描いた時)
//                   以前は全画面のパス (ssao.shader の PSApplyAmbient) で HDR に足してからトーンマップしていた。
//                   ここで足すと HDR の読み書き (加算のブレンド) が 1 回減る (MSAA では 4 サンプル分)
// ==============================================================
float4 PSTonemap(FullscreenOutput input) : SV_TARGET
{
    const int3 pixel = int3(input.Position.xy, 0);
    float3 color = g_Textures[g_Inputs[0].x].Load(pixel).rgb;
    if (g_Params[1].x > 0.5f)
    {
        const float3 ambient = g_Textures[g_Inputs[0].y].Load(pixel).rgb;
        const float  ao      = g_Textures[g_Inputs[0].z].SampleLevel(g_LinearClamp, input.UV, 0).r;   // 縮小したバッファでもよい
        color += ambient * ao;
    }
    color *= g_Params[0].x;

    color = applyTonemap(color, (uint)g_Params[0].y);   // v7.2 : Neutral を足した (以前は Reinhard / ACES をここに書いていた)

    // 線形 → 画面 (バックバッファは UNORM なので自分でガンマをかける)
    color = pow(saturate(color), 1.0f / max(g_Params[0].z, 0.01f));
    const float luma = dot(color, float3(0.299f, 0.587f, 0.114f));   // ガンマを掛けた後 (人の目の感じ方に近い)
    // v1.5 : DepthOnly のカメラ (g_Params[1].y = 1) : アルファ = 写った所 (深度 g_Inputs[0].w が奥でない / HDR のアルファ)
    //        背景は HDR を 0 で消してあるので、色も 0 (乗算済みアルファのまま前のカメラの絵に重ねられる)
    if (g_Params[1].y > 0.5f)
    {
        const float depth = g_Textures[g_Inputs[0].w].Load(pixel).r;
        const float alpha = depth < 1.0f ? 1.0f : saturate(g_Textures[g_Inputs[0].x].Load(pixel).a);
        return float4(color, alpha);
    }
    return float4(color, g_Params[0].w > 0.5f ? luma : 1.0f);
}

// ==============================================================
// v2.5 : トーンマップ + 軽いポストエフェクト (Uber。1 回の全画面パスで)
//   ポストエフェクトの Vignette / Chromatic Aberration (/ PE2 で Bloom / Lens Flare の合成) を使う時だけ。
//   使わない時は今までの PSTonemap (見た目も重さも以前と同じ)
//   g_Inputs[0]  : x = HDR / y = 環境光 / z = 遮蔽 / w = 深度 (PSTonemap と同じ)
//   PassData(0)  : x = 露出 / y = 方法 / z = ガンマ / w = 1 ならアルファに明るさ
//   PassData(1)  : x = 1 なら環境光 × 遮蔽を足す / y = 1 なら DepthOnly の印 / z = 色収差の強さ / w = ビネットの強さ
//   PassData(2)  : xyz = ビネットの色 (線形) / w = なめらかさ
//   PassData(3)  : xy = ビネットの中心 (UV) / z = 丸さ / w = 1 なら画面の比に関係なく丸く
//   v2.6 : g_Inputs[1] : x = Bloom (縮小) / y = レンズの汚れ / z = Lens Flare (縮小)
//   PassData(4)  : x = Bloom の強さ (0 なら無し) / yzw = Bloom の色
//   PassData(5)  : x = 汚れの強さ / y = Lens Flare の強さ (0 なら無し)
// ==============================================================
float3 uberHdr(float2 uv, bool ambient)
{
    float3 color = g_Textures[g_Inputs[0].x].SampleLevel(g_LinearClamp, uv, 0).rgb;
    if (ambient)
    {
        color += g_Textures[g_Inputs[0].y].SampleLevel(g_LinearClamp, uv, 0).rgb *
                 g_Textures[g_Inputs[0].z].SampleLevel(g_LinearClamp, uv, 0).r;
    }
    return color;
}

float4 PSTonemapUber(FullscreenOutput input) : SV_TARGET
{
    const int3   pixel = int3(input.Position.xy, 0);
    const float4 p0 = PassData(0);
    const float4 p1 = PassData(1);
    const bool   ambient = p1.x > 0.5f;

    float3 color;
    if (p1.z > 0.0f)
    {
        // 色収差 : 画面の端ほど R を内側、B を外側へずらして読む (中心からの距離の 2 乗で強くなる)
        const float2 fromCenter = input.UV - 0.5f;
        const float2 offset = fromCenter * dot(fromCenter, fromCenter) * p1.z * 0.1f;
        color.r = uberHdr(input.UV - offset, ambient).r;
        color.g = uberHdr(input.UV, ambient).g;
        color.b = uberHdr(input.UV + offset, ambient).b;
    }
    else
    {
        color = g_Textures[g_Inputs[0].x].Load(pixel).rgb;
        if (ambient) color += g_Textures[g_Inputs[0].y].Load(pixel).rgb * g_Textures[g_Inputs[0].z].SampleLevel(g_LinearClamp, input.UV, 0).r;
    }

    // v2.6 : Bloom / Lens Flare (縮小した絵を線形補間で拡大して足す。露出の前 = HDR のまま)
    const float4 p4 = PassData(4);
    const float4 p5 = PassData(5);
    if (p4.x > 0.0f)
    {
        const float3 bloom = g_Textures[g_Inputs[1].x].SampleLevel(g_LinearClamp, input.UV, 0).rgb;
        color += bloom * p4.x * p4.yzw;
        if (p5.x > 0.0f) color += bloom * g_Textures[g_Inputs[1].y].SampleLevel(g_LinearClamp, input.UV, 0).rgb * p5.x;
    }
    if (p5.y > 0.0f) color += g_Textures[g_Inputs[1].z].SampleLevel(g_LinearClamp, input.UV, 0).rgb * p5.y;

    if (p1.w > 0.0f)
    {
        // ビネット : 中心からの距離 (縦横の比を合わせると丸く) で暗くする (線形の色のまま。トーンマップの前)
        const float4 p2 = PassData(2);
        const float4 p3 = PassData(3);
        float2 d = abs(input.UV - p3.xy) * p1.w;
        d.x *= lerp(1.0f, g_ScreenSize.x / max(g_ScreenSize.y, 1.0f), p3.w);
        d = pow(saturate(d), max(p3.z, 0.01f) * 4.0f + 1.0f);
        const float factor = pow(saturate(1.0f - dot(d, d)), max(p2.w, 0.01f) * 5.0f);
        color *= lerp(p2.rgb, 1.0f, factor);
    }

    color *= p0.x;
    color = applyTonemap(color, (uint)p0.y);   // v7.2
    color = pow(saturate(color), 1.0f / max(p0.z, 0.01f));
    const float luma = dot(color, float3(0.299f, 0.587f, 0.114f));
    if (p1.y > 0.5f)
    {
        const float depth = g_Textures[g_Inputs[0].w].Load(pixel).r;
        const float alpha = depth < 1.0f ? 1.0f : saturate(g_Textures[g_Inputs[0].x].Load(pixel).a);
        return float4(color, alpha);
    }
    return float4(color, p0.w > 0.5f ? luma : 1.0f);
}

// ==============================================================
// v2.5 : Forward + SSAO で HDR のポストエフェクトを掛ける時 : 「ライトの光 + 環境光 × 遮蔽」を 1 枚にまとめる
//   (ぼかしなどが環境光の分も一緒に扱えるように。トーンマップでは足さない)
//   g_Inputs[0] : x = HDR / y = 環境光 / z = 遮蔽
// ==============================================================
float4 PSCombineAmbient(FullscreenOutput input) : SV_TARGET
{
    const int3 pixel = int3(input.Position.xy, 0);
    const float4 hdr = g_Textures[g_Inputs[0].x].Load(pixel);
    const float3 ambient = g_Textures[g_Inputs[0].y].Load(pixel).rgb;
    const float  ao      = g_Textures[g_Inputs[0].z].SampleLevel(g_LinearClamp, input.UV, 0).r;
    return float4(hdr.rgb + ambient * ao, hdr.a);
}

// v2.5 : 写す (UV で読むので、大きさの違う物にも写せる)。g_Inputs[0].x
float4 PSCopy(FullscreenOutput input) : SV_TARGET
{
    return g_Textures[g_Inputs[0].x].SampleLevel(g_LinearClamp, input.UV, 0);
}

// ==============================================================
// v1.5 : カメラの絵を画面の範囲 (Viewport Rect) に重ねる
//   g_Inputs[0].x : カメラの絵 (画面と同じ大きさ。UV で読むので範囲の大きさに縮む)
//   DepthOnly のカメラは乗算済みアルファで重ねる (C# の FullscreenBlend.Premultiplied)
// ==============================================================
float4 PSComposite(FullscreenOutput input) : SV_TARGET
{
    return g_Textures[g_Inputs[0].x].SampleLevel(g_LinearClamp, input.UV, 0);
}

// ==============================================================
// 縮小バッファに描いた GPU パーティクルを重ねる
//   g_Inputs[0].x : パーティクルを描いた縮小バッファ (rgb = 乗算済みの色の合計 / a = 覆った割合 (1 - 透けて見える割合))
//   線形補間で拡大して出す。合成は 色 + HDR × (1 - a) (C# の FullscreenBlend.Premultiplied)
//   縮小バッファに描くと、画面を覆う大きな煙の塗りつぶしが 1/4 になる (細かい粒は少しぼやける)
// ==============================================================
// v8.3.2 : 2 枚目 = Forward + SSAO の環境光の描画先 (後ろの物の環境光を、覆った分だけ消す)
//   乗算済みアルファのブレンド (自分 + 下 × (1 - a)) がそのまま掛かるので、色 0 とアルファだけ書く。加算 (a = 0) は何も消さない
//   描画先が 1 枚の時 (SSAO 無し / Deferred) は捨てられる
struct ParticleCompositeOutput
{
    float4 Color   : SV_TARGET0;
    float4 Ambient : SV_TARGET1;
};

ParticleCompositeOutput particleCompositeOutput(float4 color)
{
    ParticleCompositeOutput output;
    output.Color   = color;
    output.Ambient = float4(0.0f, 0.0f, 0.0f, color.a);
    return output;
}

ParticleCompositeOutput PSParticleComposite(FullscreenOutput input)
{
    return particleCompositeOutput(g_Textures[g_Inputs[0].x].SampleLevel(g_LinearClamp, input.UV, 0));
}
