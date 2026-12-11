// 見本 : トゥーンの服 (TS2 / TS5)。Make Toon Materials の値は 3 段の影 / 柔らかい境目
//   法線マップ (しわ) : 頂点に接線が無いので、画面の微分 (ddx / ddy) から接線の枠を作る。NormalStrength 0 (既定) なら使わない
//   金具の光沢 (TS5) : GlossMask (Girl は Girl_Metallic.png。Make Toon Materials が隣の _Metallic.png を入れる) の白い所だけ
//     段の鏡面 (GlossSize) + MatCap 風の映り込み (カメラから見て上向きの所が明るい)。UseGlossMask が OFF なら光沢は無い
// @include "ToonCommon.hlsl"
// @group Cloth
// @tooltip Tangent-space normal map (DirectX style, green = down). Used only when Normal Strength > 0
// @param texture NormalMap white
// @param float NormalStrength 0 range(0, 2)
// @group Gloss
// @tooltip Shine only where the mask is white (metal parts, ribbons)
// @param toggle UseGlossMask 0
// @if UseGlossMask
// @tooltip The mask (Girl : Girl_Metallic.png). Read in linear, the red channel
// @param texture GlossMask white
// @tooltip The mask is a roughness map (dark = shiny)
// @param toggle GlossMaskInvert 0
// @param color GlossColor (1, 0.95, 0.85, 1)
// @tooltip Size of the stepped highlight (0 = none)
// @param float GlossSize 0.35 range(0, 1)
// @param float GlossSoftness 0.02 range(0, 0.5)
// @param float GlossStrength 1 range(0, 4)
// @tooltip A fake reflection (brighter where the surface faces up toward the camera)
// @param float MatCapStrength 0.3 range(0, 2)
// @endif
// @group
float3 toonClothNormal(float3 N, float3 P, float2 uv)
{
    float3 m = NormalMap.Sample(g_Sampler, uv).xyz * 2.0f - 1.0f;
    m.xy *= NormalStrength;
    const float3 dp1 = ddx(P), dp2 = ddy(P);
    const float2 duv1 = ddx(uv), duv2 = ddy(uv);
    const float3 dp2perp = cross(dp2, N), dp1perp = cross(N, dp1);
    const float3 T = dp2perp * duv1.x + dp1perp * duv2.x;
    const float3 B = dp2perp * duv1.y + dp1perp * duv2.y;
    const float  invMax = rsqrt(max(dot(T, T), dot(B, B)) + 1e-20f);
    return normalize(m.x * T * invMax - m.y * B * invMax + max(m.z, 1e-3f) * N);
}

float4 Surface(SurfaceInput IN)
{
    ToonParts p = ToonDefaults(IN);
    if (NormalStrength > 0.0f) p.Normal = toonClothNormal(IN.Normal, IN.WorldPosition, IN.UV);
    if (UseGlossMask > 0.5f)
    {
        float mask = GlossMask.Sample(g_Sampler, IN.UV).r;
        if (GlossMaskInvert > 0.5f) mask = 1.0f - mask;
        float3 dir, lightColor;
        if (!MainLight(dir, lightColor)) dir = float3(0.0f, -1.0f, 0.0f);
        if (ToonLightDirection.w > 0.5f) dir = normalize(ToonLightDirection.xyz + float3(0.0f, -1e-5f, 0.0f));
        const float3 V = -IN.ViewDirection;
        const float3 H = normalize(V - dir);
        const float gloss = GlossSize > 0.0f ? ToonStep(dot(p.Normal, H), 1.0f - GlossSize * 0.3f, GlossSoftness) * GlossStrength : 0.0f;
        // MatCap 風 : カメラの上の向き (画面の上) へ向いた所ほど明るい、段にした映り込み
        const float3 up = normalize(float3(0.0f, 1.0f, 0.0f) - V * V.y + 1e-5f);
        const float matcap = ToonStep(dot(p.Normal, normalize(up + V)), 0.75f, 0.1f) * MatCapStrength;
        p.AddLit = ToLinear(GlossColor.rgb) * (gloss + matcap) * mask;
        p.AddLitInShadow = 0.2f;
    }
    return ToonLighting(IN, p);
}
