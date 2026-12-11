// 見本 : トゥーンの髪 (TS5)。頭の空間の「天使の輪」(髪の上の光の帯)
//   接線が無く UV も割れているので、UV の帯ではなく頭の空間で作る : 頭の中心から点への向きの仰角が RingHeight ± RingWidth の所が帯
//   カメラが上から見ると帯が下がる (RingViewShift)。帯の形は頭の水平の角度で揺らして、髪の筋のように途切れさせる (RingNoise)
//   下へ長い毛束は仰角が範囲の外なので帯が出ない (頭の上だけに出る)
//   頭の空間は ToonCharacter (見本のスクリプト) が頭の骨から入れる。付けていない時は物の行列で近似する (ToonCommon の ToonHead)
// @include "ToonCommon.hlsl"
// @group Hair Ring
// @param color RingColor (1, 1, 1, 1)
// @tooltip 0 = no ring
// @param float RingStrength 0.35 range(0, 2)
// @tooltip Height of the ring seen from the head center (degrees above the horizontal)
// @param float RingHeight 35 range(-30, 89)
// @tooltip Half width of the ring (degrees)
// @param float RingWidth 5 range(0, 30)
// @tooltip Blur of the ring's edge (degrees)
// @param float RingSoftness 1.5 range(0, 20)
// @tooltip Breaks the ring into strands (0 = a smooth ring)
// @param float RingNoise 0.5 range(0, 1)
// @tooltip How many strands around the head
// @param float RingNoiseScale 40 range(1, 200)
// @tooltip The ring moves down this many degrees when the camera looks straight down
// @param float RingViewShift 15 range(0, 45)
// @param float RingInShadow 0.3 range(0, 1)
// @group

float toonHairHash(float n) { return frac(sin(n * 12.9898f) * 43758.5453f); }

// 0〜1 のなめらかな揺れ (n の整数ごとに乱数、間はなめらかにつなぐ)
float toonHairNoise(float x)
{
    const float i = floor(x);
    const float f = frac(x);
    return lerp(toonHairHash(i), toonHairHash(i + 1.0f), f * f * (3.0f - 2.0f * f));
}

// 天使の輪の強さ (0〜1)
float ToonHairRing(SurfaceInput IN, ToonHeadFrame h)
{
    const float3 d = normalize(IN.WorldPosition - h.Center + 1e-6f);
    const float elevation = degrees(asin(clamp(dot(d, h.Up), -1.0f, 1.0f)));
    const float3 toCamera = normalize(IN.CameraPosition - h.Center + 1e-6f);
    const float cameraElevation = degrees(asin(clamp(dot(toCamera, h.Up), -1.0f, 1.0f)));
    const float target = RingHeight - RingViewShift * cameraElevation / 90.0f;
    const float around = atan2(dot(d, h.Right), dot(d, h.Forward)) / (2.0f * 3.14159265f) + 0.5f;   // 0〜1 (頭の周り)
    const float strand = toonHairNoise(around * RingNoiseScale);
    const float width = RingWidth * lerp(1.0f, 0.25f + 1.0f * strand, RingNoise);
    return 1.0f - smoothstep(width, width + RingSoftness + 1e-3f, abs(elevation - target));
}

float4 Surface(SurfaceInput IN)
{
    ToonParts p = ToonDefaults(IN);
    if (RingStrength > 0.0f)
    {
        p.AddLit = ToLinear(RingColor.rgb) * RingStrength * ToonHairRing(IN, ToonHead(IN));
        p.AddLitInShadow = RingInShadow;
    }
    return ToonLighting(IN, p);
}
