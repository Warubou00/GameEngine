// ポストエフェクトの見本 (v2.7)。プロファイルの Add Effect > Project に出る
// @posteffect "Samples/Underwater Wave"
// @point beforeTonemap
// @order 500
// @param float Distortion 0.6 range(0, 1)
// @param color Tint (0.45, 0.75, 1.0, 1)
float4 PostEffect(PostEffectInput IN)
{
    float2 uv = IN.UV + float2(sin(IN.UV.y * 35.0 + IN.Time * 2.0), cos(IN.UV.x * 28.0 + IN.Time * 1.7)) * Distortion * 0.004;
    float4 color = SampleSource(uv);
    color.rgb *= Tint.rgb;
    return color;
}
