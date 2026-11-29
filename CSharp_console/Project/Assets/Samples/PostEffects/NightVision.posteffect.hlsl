// C# で作るエフェクト (Scripts/NightVisionEffect.cs) が読むシェーダー (v2.8 の見本)。@posteffect を書かない
// postEffectTemplate.shader が前に付く (SampleSource / LoadSource / Luminance / PassData など)
float4 PSNightVisionBright(FullscreenOutput input) : SV_TARGET
{
    const float l = Luminance(SampleSource(input.UV).rgb) * PassData(0).x;
    return float4(l / (1.0 + l), 0.0, 0.0, 1.0);   // 明るさを持ち上げて 0〜1 に丸める
}

float4 PSNightVisionComposite(FullscreenOutput input) : SV_TARGET
{
    const float4 p0 = PassData(0);   // xyz = 色 / w = 強さ
    const float4 p1 = PassData(1);   // x = ノイズ / y = 走査線 / z = 時間
    const float4 source = LoadSource(int2(input.Position.xy));
    float l = g_Textures[g_Inputs[0].w].SampleLevel(g_LinearClamp, input.UV, 0).r;
    const float noise = frac(sin(dot(floor(input.Position.xy) + floor(p1.z * 30.0), float2(12.9898, 78.233))) * 43758.5453);
    l *= 1.0 + (noise - 0.5) * p1.x;
    l *= 1.0 - p1.y * (0.5 + 0.5 * sin(input.Position.y * 3.14159));   // 走査線
    const float2 d = input.UV - 0.5;
    l *= saturate(1.0 - dot(d, d) * 2.2);   // 丸い視界
    return float4(lerp(source.rgb, l * p0.rgb * 2.0, p0.w), source.a);
}
