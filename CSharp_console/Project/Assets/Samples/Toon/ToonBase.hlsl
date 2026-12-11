// 見本 : トゥーンの基本 (TS2)。部位を分けない物 (小物、杖、着せ替えの部品、分けていないモデル全体)
//   値は ToonCommon.hlsl の共通の物だけ。Toon > Make Toon Materials が当てられない部位にも付ける
// @include "ToonCommon.hlsl"
float4 Surface(SurfaceInput IN)
{
    return ToonLighting(IN, ToonDefaults(IN));
}
