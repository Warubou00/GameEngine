// 見本 : トゥーンの服 (TS2)。Make Toon Materials の値は 3 段の影 / 柔らかい境目
//   法線マップ (しわ) : 頂点に接線が無いので、画面の微分 (ddx / ddy) から接線の枠を作る。NormalStrength 0 (既定) なら使わない
//   金具の光沢 (GlossMask / MatCap 風) は TS5 で足す
// @include "ToonCommon.hlsl"
// @group Cloth
// @tooltip Tangent-space normal map (DirectX style, green = down). Used only when Normal Strength > 0
// @param texture NormalMap white
// @param float NormalStrength 0 range(0, 2)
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
    return ToonLighting(IN, p);
}
