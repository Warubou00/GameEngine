// 見本 : トゥーンの顔 (TS6)。鼻 / 唇 / 頬の細かい影を消し、顔全体を 1 つの丸い面のように段にする
//   - Sphere (既定) : 法線を「頭の中心からの向き」(楕円体 HeadRadius) と Face Normal Blend で混ぜる (1 = 球だけ、0 = モデルの法線のまま = Normal)
//   - Sdf (Use Face Shadow Map) : 顔の影の閾値のテクスチャ (Blender の Tsumugi FBX IO 1.4.0 の Bake Face Shadow が焼く FaceShadowMap.png)。
//     頭の正面から見た 2D (頭の空間の右 / 上。Face Map Center / Face Map Size) で読み、光の頭の空間の水平の角度 (正面 0〜180 度) が
//     値 × 180 より小さければ光 (焼いた絵は光が顔の右 (Head Right) から来る時。左からの時は左右を反転して読む)
//   - 頬の赤み : 頭の空間の左右 2 か所の楕円 (Blush Center は左右対称)。Blush Strength 0 (既定) なら無し
//   - 髪の影を顔に落とすか : Receive Hair Shadow (既定 OFF = シャドーマップの影を受けない)
//   頭の空間は ToonCharacter (見本のスクリプト) が頭の骨から入れる。付けていない時は物の行列で近似する (ToonCommon の ToonHead)
// @include "ToonCommon.hlsl"
// @group Face
// @tooltip 1 = the face is shaded like a ball (no small shadows under the nose), 0 = the model's normals
// @param float FaceNormalBlend 0.85 range(0, 1)
// @tooltip Half size of the head ball (m) : x = right, y = up, z = forward
// @param vector HeadRadius (0.085, 0.1, 0.095, 0)
// @tooltip Shadows of the hair (and other things) on the face
// @param toggle ReceiveHairShadow 0
// @tooltip Use the face shadow map baked in Blender (Tsumugi FBX IO > Toon Parts > Bake Face Shadow)
// @param toggle UseFaceShadowMap 0
// @if UseFaceShadowMap
// @param texture FaceShadowMap white
// @tooltip Center of the map in the head space (m, right / up from the head center). Written by Make Toon Materials from FaceShadowMap.json
// @param vector FaceMapCenter (0, 0, 0, 0)
// @tooltip Width and height of the map (m)
// @param float FaceMapSize 0.25 range(0.01, 1)
// @tooltip Blur of the shadow edge (degrees of the light angle)
// @param float FaceShadowSoftness 3 range(0, 30)
// @endif
// @group Blush
// @param color BlushColor (1, 0.55, 0.55, 1)
// @tooltip 0 = no blush
// @param float BlushStrength 0 range(0, 1)
// @tooltip Center of one cheek in the head space (m) : x = to the side (mirrored), y = up
// @param vector BlushCenter (0.035, -0.03, 0, 0)
// @tooltip Half size of the blush (m) : x = width, y = height
// @param vector BlushSize (0.02, 0.012, 0, 0)
// @param float BlushSoftness 0.5 range(0, 1)
// @group

// 楕円体の頭の法線 (ワールド)
float3 ToonFaceSphereNormal(float3 P, ToonHeadFrame h)
{
    const float3 rel = P - h.Center;
    const float3 r = max(HeadRadius.xyz, 1e-3f.xxx);
    const float3 q = float3(dot(rel, h.Right), dot(rel, h.Up), dot(rel, h.Forward)) / (r * r);
    return normalize(q.x * h.Right + q.y * h.Up + q.z * h.Forward + 1e-6f);
}

// Sdf の顔の影 : 光の割合 (0〜1)。光が真上 / 真下に近い時は -1 (使わない)
float ToonFaceMapLit(SurfaceInput IN, ToonHeadFrame h)
{
    float3 dir, color;
    if (!MainLight(dir, color)) dir = float3(0.0f, -1.0f, 0.0f);
    if (ToonLightDirection.w > 0.5f) dir = normalize(ToonLightDirection.xyz + float3(0.0f, -1e-5f, 0.0f));
    const float3 L = -dir;
    const float3 flat = L - h.Up * dot(L, h.Up);
    if (dot(flat, flat) < 1e-4f) return -1.0f;
    float angle = degrees(atan2(dot(flat, h.Right), dot(flat, h.Forward)));   // 0 = 正面、+ = 右から
    const float3 rel = IN.WorldPosition - h.Center;
    float x = dot(rel, h.Right);
    if (angle < 0.0f) { angle = -angle; x = -x; }   // 左からの光は左右を反転して読む
    const float2 uv = float2((x - FaceMapCenter.x) / FaceMapSize + 0.5f, 0.5f - (dot(rel, h.Up) - FaceMapCenter.y) / FaceMapSize);
    const float threshold = FaceShadowMap.SampleLevel(g_LinearClamp, uv, 0).g * 180.0f;   // 白黒 : BC1 で一番細かい G
    const float soft = max(FaceShadowSoftness, 0.01f);
    return smoothstep(-soft, soft, threshold - angle);
}

float ToonFaceBlush(SurfaceInput IN, ToonHeadFrame h)
{
    const float3 rel = IN.WorldPosition - h.Center;
    float2 local = float2(dot(rel, h.Right), dot(rel, h.Up));
    local.x = abs(local.x);
    const float2 d = (local - BlushCenter.xy) / max(BlushSize.xy, 1e-4f.xx);
    return 1.0f - smoothstep(1.0f - BlushSoftness, 1.0f, length(d));
}

float4 Surface(SurfaceInput IN)
{
    ToonParts p = ToonDefaults(IN);
    const ToonHeadFrame h = ToonHead(IN);
    if (FaceNormalBlend > 0.0f) p.Normal = normalize(lerp(p.Normal, ToonFaceSphereNormal(IN.WorldPosition, h), FaceNormalBlend));
    if (ReceiveHairShadow < 0.5f) p.ShadowMapScale = 0.0f;
    if (UseFaceShadowMap > 0.5f) p.LitOverride = ToonFaceMapLit(IN, h);
    if (BlushStrength > 0.0f) p.Albedo = lerp(p.Albedo, p.Albedo * ToLinear(BlushColor.rgb), BlushStrength * ToonFaceBlush(IN, h));
    return ToonLighting(IN, p);
}
