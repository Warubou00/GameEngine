// 見本 : トゥーンの肌 (TS2)。影の色を赤み寄りにし (Make Toon Materials の値)、影の境目に赤い帯を足す (肌の下の散乱の代わり)
// @include "ToonCommon.hlsl"
// @group Skin
// @tooltip Color added along the shadow edge (sRGB)
// @param color TerminatorColor (0.55, 0.16, 0.10, 1)
// @tooltip Width of the edge band (0 = none)
// @param float TerminatorWidth 0.08 range(0, 0.3)
// @param float TerminatorStrength 0.5 range(0, 2)
// @group
float4 Surface(SurfaceInput IN)
{
    ToonParts p = ToonDefaults(IN);
    p.TerminatorColor = ToLinear(TerminatorColor.rgb) * TerminatorStrength;
    p.TerminatorWidth = TerminatorWidth;
    return ToonLighting(IN, p);
}
