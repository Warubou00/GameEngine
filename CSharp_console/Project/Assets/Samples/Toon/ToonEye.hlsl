// 見本 : トゥーンの目 (TS5)。目はテクスチャに描いてあるので、目のまわりの面をこのマテリアルにする (Blender の Toon Parts の Eye)
//   - 光と影で明るさがあまり変わらない (LightInfluence。シャドーマップの影は受けない)、少し光る (EyeEmission)
//   - ハイライト : 頭の空間の目の中心 (EyeCenter。左右は X を反転) から EyeHighlightOffset の所に丸い点を 2 つ。
//     カメラの向きで少し動く (EyeHighlightFollow)。頭の空間は ToonCharacter が入れる (無ければ物の行列で近似)
// @include "ToonCommon.hlsl"
// @group Eye
// @tooltip How much the light and shadows change the eye (0 = always the same brightness)
// @param float LightInfluence 0.2 range(0, 1)
// @tooltip The eye glows a little (x the base color)
// @param float EyeEmission 0.1 range(0, 2)
// @param color EyeHighlightColor (1, 1, 1, 1)
// @tooltip The eye centers in the head space (m) : x = to one side (mirrored for the other eye), y = up, z = forward (not used)
// @param vector EyeCenter (0.032, 0.035, 0.08, 0)
// @tooltip Radius of the highlight dot (m, 0 = none)
// @param float EyeHighlightSize 0.004 range(0, 0.02)
// @tooltip Where the dot sits from the eye center (m, head space right / up)
// @param vector EyeHighlightOffset (0.004, 0.005, 0, 0)
// @param float EyeHighlight2Size 0.002 range(0, 0.02)
// @param vector EyeHighlight2Offset (-0.004, -0.004, 0, 0)
// @tooltip How far the dots move with the camera (m when the camera is 90 degrees to the side)
// @param float EyeHighlightFollow 0.003 range(0, 0.02)
// @group

float toonEyeDot(float2 p, float2 center, float radius)
{
    if (radius <= 0.0f) return 0.0f;
    return 1.0f - smoothstep(radius * 0.8f, radius, length(p - center));
}

// ハイライトの強さ (0〜1)
float ToonEyeHighlight(SurfaceInput IN, ToonHeadFrame h)
{
    const float3 rel = IN.WorldPosition - h.Center;
    const float2 local = float2(dot(rel, h.Right), dot(rel, h.Up));
    const float2 eye = float2(local.x < 0.0f ? -EyeCenter.x : EyeCenter.x, EyeCenter.y);
    const float3 toCamera = normalize(IN.CameraPosition - h.Center + 1e-6f);
    const float2 follow = float2(dot(toCamera, h.Right), dot(toCamera, h.Up)) * EyeHighlightFollow;
    return saturate(toonEyeDot(local, eye + EyeHighlightOffset.xy + follow, EyeHighlightSize) +
                    toonEyeDot(local, eye + EyeHighlight2Offset.xy + follow, EyeHighlight2Size));
}

float4 Surface(SurfaceInput IN)
{
    ToonParts p = ToonDefaults(IN);
    p.ShadowMapScale = 0.0f;
    p.LightInfluence = LightInfluence;
    p.AddEmission = p.Albedo * EyeEmission;
    float4 c = ToonLighting(IN, p);
    c.rgb = lerp(c.rgb, ToLinear(EyeHighlightColor.rgb), ToonEyeHighlight(IN, ToonHead(IN)));
    return c;
}
