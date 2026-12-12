// ==========================================================================
// 見本 : トゥーン (アニメ調) の共通 (TS2 / TS5 / TS6)。ToonBase / ToonSkin / ToonCloth / ToonHair / ToonEye / ToonFace が // @include "ToonCommon.hlsl" で読む
//   エンジンには入っていない (SampleProject の自分のシェーダー)。他のプロジェクトで使う時は Samples/Toon のフォルダを写す
//   - 段の影 : 半ランバート (N・L × 0.5 + 0.5) を ShadowThreshold で 2 段 (Shadow2Enabled で 3 段)。影の色 = 色 × ShadowColor (黒を混ぜない)
//   - シャドーマップの影も同じ ShadowColor で塗る (段の影と同じ色。境目は ShadowMapSoftness で段にそろえる)
//   - リム / 段の鏡面 / 他のライト (段にした N・L × 色) / 環境光 (平らにできる) / 光る色
//   - 色の値は sRGB で書く (シェーダーの中で線形にする)
//   - TS5 : 輪郭線 (エンジン v7.3 の @outline。裏面を画面の px で押し出す。太さ × 頂点の色の A。線の色 = OutlineColor × 暗くした色)
//           頭の空間 (ToonHead) : 見本のスクリプト ToonCharacter が頭の骨から毎フレーム入れる。無ければ物の行列で近似する
//           キャラだけの光 (ToonLightDirection / ToonLightColor。ToonCharacter の LightOverride)
//   部位のシェーダーは ToonDefaults(IN) で ToonParts を作り、変えたい所を変えて ToonLighting(IN, parts) を返す
// ==========================================================================
// @group Base
// @tooltip The color atlas (Toon > Make Toon Materials copies the material's texture here)
// @param texture BaseMap white
// @param color BaseColor (1, 1, 1, 1)
// @group Shadow
// @tooltip Where the lit side ends (half-Lambert: 0 = facing away, 0.5 = edge, 1 = facing the light)
// @param float ShadowThreshold 0.5 range(0, 1)
// @tooltip Blur width of the shadow edge (0 = hard step)
// @param float ShadowSoftness 0.02 range(0, 0.5)
// @tooltip Shadow color = base color x this (no black is mixed in)
// @param color ShadowColor (0.78, 0.72, 0.88, 1)
// @tooltip A second, darker step
// @param toggle Shadow2Enabled 0
// @if Shadow2Enabled
// @param float Shadow2Threshold 0.25 range(0, 1)
// @param color Shadow2Color (0.58, 0.52, 0.72, 1)
// @endif
// @tooltip Use a ramp texture instead of the steps (left = dark, right = lit; sRGB)
// @param toggle UseRamp 0
// @if UseRamp
// @param texture RampMap white
// @endif
// @tooltip How much the shadow map (cast shadows) darkens; it is painted with Shadow Color too
// @param float ReceiveShadowStrength 1 range(0, 1)
// @param float ShadowMapSoftness 0.1 range(0, 0.5)
// @group Ambient
// @param float AmbientStrength 1 range(0, 2)
// @tooltip 1 = the same ambient everywhere (flat, anime-like), 0 = by the normal
// @param float AmbientFlatten 0.8 range(0, 1)
// @group Rim
// @param color RimColor (1, 1, 1, 1)
// @param float RimStrength 0.3 range(0, 2)
// @param float RimWidth 0.35 range(0, 1)
// @param float RimSoftness 0.05 range(0, 0.5)
// @tooltip 1 = only on the side facing the light
// @param float RimLightSide 0.5 range(0, 1)
// @tooltip Rim strength inside shadows
// @param float RimInShadow 0.3 range(0, 1)
// @group Specular
// @param color SpecularColor (1, 1, 1, 1)
// @tooltip 0 = no highlight
// @param float SpecularSize 0 range(0, 1)
// @param float SpecularSoftness 0.02 range(0, 0.5)
// @group Lights
// @tooltip Point / spot lights and the second sun (stepped N.L x color)
// @param float AdditionalLightStrength 1 range(0, 2)
// @tooltip Light colors brighter than this are scaled down (a strong sun does not wash out)
// @param float LightClamp 1.2 range(0.1, 4)
// @group Emission
// @param color EmissionColor (0, 0, 0, 1)
// @param float EmissionStrength 1 range(0, 10)
// @group Outline
// @tooltip Line width in screen pixels (x the vertex color A). 0 = no line
// @param float OutlineWidth 1.5 range(0, 8)
// @tooltip Line color (sRGB). It is multiplied by the base color (Outline Texture Blend)
// @param color OutlineColor (0.32, 0.26, 0.36, 1)
// @tooltip 0 = Outline Color only, 1 = Outline Color x the base color
// @param float OutlineTextureBlend 0.7 range(0, 1)
// @tooltip Pushes the line away from the camera (m) so it does not cover nearby parts
// @param float OutlineDepthOffset 0 range(0, 0.05)
// @tooltip Beyond this distance (m) the line gets thinner (0 = never)
// @param float OutlineFade 0 range(0, 50)
// @outline on
// @outline-width OutlineWidth
// @outline-offset OutlineDepthOffset
// @outline-fade OutlineFade
// @group Character
// @tooltip The head (center, right, up, face forward in the world). The ToonCharacter script writes them every frame (w = 1)
// @param vector HeadPosition (0, 0, 0, 0)
// @param vector HeadRight (1, 0, 0, 0)
// @param vector HeadUp (0, 1, 0, 0)
// @param vector HeadForward (0, 0, -1, 0)
// @tooltip Without ToonCharacter : the head center in the object's own space (m). The object's axes are used (face = -Z)
// @param vector HeadFallbackCenter (0, 1.6, 0, 0)
// @tooltip Without ToonCharacter : up and face directions in the object's own space (Make Toon Materials sets them for rotated FBX meshes)
// @param vector HeadFallbackUp (0, 1, 0, 0)
// @param vector HeadFallbackForward (0, 0, -1, 0)
// @tooltip ToonCharacter's light override : the direction the light travels (w = 1 : used)
// @param vector ToonLightDirection (0, -1, 0, 0)
// @tooltip ToonCharacter's light override : the light color (linear, w = 1 : used)
// @param vector ToonLightColor (1, 1, 1, 0)
// @group

struct ToonParts
{
    float3 Albedo;            // 線形
    float  Alpha;
    float3 Normal;            // ワールド (カメラ側)
    float3 ShadowColor;       // 線形 (1 段目)
    float3 Shadow2Color;      // 線形 (2 段目)
    float3 TerminatorColor;   // 影の境目に足す色 (線形。肌の赤み)
    float  TerminatorWidth;   // 0 = 無し
    float  SpecularMask;      // 鏡面を出す割合
    // TS5
    float3 AddLit;            // 光の色を掛けて足す (天使の輪 / 光沢。線形)
    float  AddLitInShadow;    // AddLit の影の中の強さ
    float3 AddEmission;       // そのまま足す (線形)
    float  ShadowMapScale;    // シャドーマップの影の強さの倍率 (目は 0)
    float  LightInfluence;    // 1 = 普通 / 0 = 光と影で明るさが変わらない (色のまま)
    float  LitOverride;       // TS6 : -1 = 主の光の段は N・L で / 0〜1 = 光の割合をこの値にする (顔の影の Sdf)
};

// 頭の空間 (TS5)。ToonCharacter が入れた値 (HeadPosition.w = 1)、無ければ物の行列 (HeadFallbackCenter、顔は -Z)
struct ToonHeadFrame
{
    float3 Center;
    float3 Right;
    float3 Up;
    float3 Forward;
};

ToonHeadFrame ToonHead(SurfaceInput IN)
{
    ToonHeadFrame h;
    if (HeadPosition.w > 0.5f)
    {
        h.Center = HeadPosition.xyz; h.Right = HeadRight.xyz; h.Up = HeadUp.xyz; h.Forward = HeadForward.xyz;
        return h;
    }
    h.Center  = mul(float4(HeadFallbackCenter.xyz, 1.0f), IN.LocalToWorld).xyz;
    h.Up      = normalize(mul(float4(HeadFallbackUp.xyz, 0.0f), IN.LocalToWorld).xyz + 1e-6f);
    h.Forward = normalize(mul(float4(HeadFallbackForward.xyz, 0.0f), IN.LocalToWorld).xyz + 1e-6f);
    h.Right   = normalize(cross(h.Up, h.Forward));
    return h;
}

float ToonStep(float x, float threshold, float softness)
{
    return smoothstep(threshold - softness, threshold + softness + 1e-4f, x);
}

ToonParts ToonDefaults(SurfaceInput IN)
{
    ToonParts p;
    const float4 c = BaseMap.Sample(g_Sampler, IN.UV) * BaseColor * IN.Color;
    p.Albedo          = ToLinear(c.rgb);
    p.Alpha           = c.a;
    p.Normal          = IN.Normal;
    p.ShadowColor     = ToLinear(ShadowColor.rgb);
    p.Shadow2Color    = ToLinear(Shadow2Color.rgb);
    p.TerminatorColor = 0.0f.xxx;
    p.TerminatorWidth = 0.0f;
    p.SpecularMask    = 1.0f;
    p.AddLit          = 0.0f.xxx;
    p.AddLitInShadow  = 0.3f;
    p.AddEmission     = 0.0f.xxx;
    p.ShadowMapScale  = 1.0f;
    p.LightInfluence  = 1.0f;
    p.LitOverride     = -1.0f;
    return p;
}

float3 ToonClampLight(float3 c)
{
    const float m = max(max(c.r, c.g), c.b);
    return m > LightClamp ? c * (LightClamp / m) : c;
}

// 光の当たり方の乗数 (1 = 光、ShadowColor = 影)。lit = 光の割合 (段の影とシャドーマップの小さい方)
float3 ToonShade(ToonParts p, float halfLambert, float shadowMap, out float lit)
{
    lit = min(ToonStep(halfLambert, ShadowThreshold, ShadowSoftness), shadowMap);
    float3 shade;
    if (UseRamp > 0.5f)
    {
        // シャドーマップの影の中は 1 段目の影の明るさより上へ行かない
        const float x = lerp(min(halfLambert, ShadowThreshold - ShadowSoftness - 0.01f), halfLambert, shadowMap);
        shade = ToLinear(RampMap.SampleLevel(g_LinearClamp, float2(saturate(x), 0.5f), 0).rgb);
    }
    else
    {
        shade = p.ShadowColor;
        if (Shadow2Enabled > 0.5f) shade = lerp(p.Shadow2Color, p.ShadowColor, ToonStep(halfLambert, Shadow2Threshold, ShadowSoftness));
        shade = lerp(shade, 1.0f.xxx, lit);
    }
    if (p.TerminatorWidth > 0.0f)
    {
        const float band = saturate(1.0f - abs(halfLambert - ShadowThreshold) / p.TerminatorWidth) * shadowMap;
        shade += p.TerminatorColor * band;
    }
    return shade;
}

float4 ToonLighting(SurfaceInput IN, ToonParts p)
{
    if (LightingModel() == 0) return float4(p.Albedo, p.Alpha);   // シーンビューの Unlit
    const float3 N = p.Normal;
    const float3 V = -IN.ViewDirection;   // 点 → カメラ
    float3 dir, lightColor;
    if (!MainLight(dir, lightColor)) { dir = float3(0.0f, -1.0f, 0.0f); lightColor = 0.0f.xxx; }
    if (ToonLightDirection.w > 0.5f) dir = normalize(ToonLightDirection.xyz + float3(0.0f, -1e-5f, 0.0f));   // TS5 : キャラだけの光
    if (ToonLightColor.w > 0.5f) lightColor = ToonLightColor.rgb;
    const float3 L = -dir;
    lightColor = ToonClampLight(lightColor);

    // 主の光 : 段の影 + シャドーマップ
    float halfLambert = dot(N, L) * 0.5f + 0.5f;
    if (p.LitOverride >= 0.0f)   // TS6 : 段の境目の前後へ (Sdf の顔の影)
        halfLambert = lerp(ShadowThreshold - ShadowSoftness - 0.05f, ShadowThreshold + ShadowSoftness + 0.05f, saturate(p.LitOverride));
    const float shadowMap = lerp(1.0f, ToonStep(MainLightShadow(IN.WorldPosition, N), 0.5f, ShadowMapSoftness), ReceiveShadowStrength * p.ShadowMapScale);
    float lit;
    const float3 shade = ToonShade(p, halfLambert, shadowMap, lit);
    float3 color = p.Albedo * shade * lightColor;

    // 環境光 (法線を上へ寄せて平らに)
    const float3 ambientNormal = normalize(lerp(N, float3(0.0f, 1.0f, 0.0f), AmbientFlatten) + 1e-5f);
    const float3 ambient = AmbientColor(ambientNormal) * AmbientStrength;
    color += p.Albedo * ambient;

    // 段の鏡面
    if (SpecularSize > 0.0f)
    {
        const float3 H = normalize(L + V);
        const float spec = ToonStep(dot(N, H), 1.0f - SpecularSize * 0.3f, SpecularSoftness) * lit * p.SpecularMask;
        color += ToLinear(SpecularColor.rgb) * lightColor * spec;
    }

    // リム (縁の光)
    if (RimStrength > 0.0f)
    {
        const float fresnel = 1.0f - saturate(dot(N, V));
        float rim = ToonStep(fresnel, 1.0f - RimWidth, RimSoftness);
        rim *= lerp(1.0f, ToonStep(halfLambert, ShadowThreshold, 0.1f), RimLightSide);
        rim *= lerp(RimInShadow, 1.0f, lit);
        color += ToLinear(RimColor.rgb) * RimStrength * rim * (lightColor + ambient);
    }

    // 他のライト (段にした N・L × 色)
    const uint count = AdditionalLightCount(IN.WorldPosition);
    for (uint i = 0; i < count; ++i)
    {
        float3 Ld, c;
        float  attenuation;
        if (!AdditionalLight(i, IN.WorldPosition, N, Ld, c, attenuation)) continue;
        const float s = ToonStep(dot(N, Ld) * 0.5f + 0.5f, ShadowThreshold, ShadowSoftness);
        color += p.Albedo * ToonClampLight(c * attenuation) * s * AdditionalLightStrength;
    }

    // TS5 : 部位が足す光 (天使の輪 / 光沢) と、光の影響を弱める (目)
    color += p.AddLit * lightColor * lerp(p.AddLitInShadow, 1.0f, lit);
    color = lerp(p.Albedo, color, p.LightInfluence);
    color += p.AddEmission + ToLinear(EmissionColor.rgb) * EmissionStrength;
    return float4(color, p.Alpha);
}

// 輪郭線の色 (TS5。エンジン v7.3 の @outline の線のパスで呼ばれる。光は当てない)
float4 Outline(SurfaceInput IN)
{
    const float3 albedo = ToLinear((BaseMap.Sample(g_Sampler, IN.UV) * BaseColor).rgb);
    return float4(ToLinear(OutlineColor.rgb) * lerp(1.0f.xxx, albedo, OutlineTextureBlend), 1.0f);
}
