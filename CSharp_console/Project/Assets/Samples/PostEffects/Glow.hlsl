// 光る物 (v2.7 の見本)。Emission は線形の HDR の色 (1 を超えると Bloom でにじむ)
// @queue opaque
// @param color Emission (4, 2.4, 1.0, 1)
float4 Surface(SurfaceInput IN)
{
    return float4(Emission.rgb, 1.0);
}
