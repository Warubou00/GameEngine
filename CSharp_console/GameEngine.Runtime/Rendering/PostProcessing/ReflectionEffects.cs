using System.Numerics;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.8 PE4 : SSR (画面の反射)
//   不透明を描いた後 (半透明の前) の HDR に重ねる (PostEffectPoint.AfterOpaque。Destination は HDR そのもの)
//   画面に写っている物しか映らない (画面の外 / 物の裏は映らない)。当たらない所は何もしない (空 / 環境光のまま)
//   Deferred : G-Buffer の法線と金属・粗さ (本来の見た目) / Forward : 法線は深度から、粗さは ForwardRoughness (近似。Forward の描画は変えない)
//   縮小バッファに光線を進めて (rgb = 乗算済みの反射 / a = 割合)、少しぼかし、乗算済みアルファで HDR に重ねる
// ==========================================================================
public sealed class ScreenSpaceReflectionSettings : PostEffectSettings
{
    [Range(0.0f, 1.0f), Tooltip("0 = off")] public float Intensity = 0.0f;
    [Range(1.0f, 200.0f), Tooltip("Longest reflected ray (m)")] public float MaxDistance = 20.0f;
    [Range(8, 128), Tooltip("Steps along the ray")] public int Steps = 48;
    [Range(0.01f, 5.0f), Tooltip("Depth range counted as a hit behind a surface (m)")] public float Thickness = 0.5f;
    [Range(0.0f, 1.0f), Tooltip("Surfaces rougher than this do not reflect")] public float MaxRoughness = 0.6f;
    [Range(0.0f, 1.0f), Tooltip("Roughness used by the Forward render path (it has no roughness buffer)")] public float ForwardRoughness = 0.2f;
    [Range(0.0f, 0.5f), Tooltip("Fade near the screen edge (screen = 1)")] public float EdgeFade = 0.1f;
    [Tooltip("Resolution of the reflection")] public BlurDownsample Resolution = BlurDownsample.Half;
    [Range(0.0f, 8.0f), Tooltip("Blur of the reflection in pixels (0 = none)")] public float Blur = 3.0f;
}

[PostEffect("Screen Space Reflection", Point = PostEffectPoint.AfterOpaque, Order = 100)]
internal sealed class ScreenSpaceReflectionEffect : PostEffect<ScreenSpaceReflectionSettings>
{
    private FullscreenShader? _trace, _blur, _composite;
    private readonly Vector4[] _constants = new Vector4[11];

    protected override bool IsActive(ScreenSpaceReflectionSettings s) => s.Intensity > 0.0f;

    protected override void Render(PostEffectContext ctx, ScreenSpaceReflectionSettings s)
    {
        if (!ctx.Graphics.TryGetCameraMatrices(ctx.Camera, out var viewProjection, out _) || !Matrix4x4.Invert(viewProjection, out var inverse)) return;
        _trace     ??= FullscreenShader.Load(PostEffectShaders.Path, "PSSsrTrace");
        _blur      ??= FullscreenShader.Load(PostEffectShaders.Path, "PSGaussianBlur");
        _composite ??= FullscreenShader.Load(PostEffectShaders.Path, "PSSsrComposite");
        var gbuffer = ctx.Normal != null && ctx.Material != null;
        CameraConstants.Write(_constants, 0, viewProjection);
        CameraConstants.Write(_constants, 4, inverse);
        _constants[8]  = new Vector4(ctx.Graphics.GetCameraPosition(ctx.Camera), Math.Clamp(s.Intensity, 0.0f, 1.0f));
        _constants[9]  = new Vector4(MathF.Max(s.MaxDistance, 0.1f), Math.Clamp(s.Steps, 8, 128), MathF.Max(s.Thickness, 0.01f), Math.Clamp(s.MaxRoughness, 0.0f, 1.0f));
        _constants[10] = new Vector4(gbuffer ? 1.0f : 0.0f, Math.Clamp(s.ForwardRoughness, 0.0f, 1.0f), MathF.Max(s.EdgeFade, 0.0f), 1.05f);

        var scale = 1.0f / (int)s.Resolution;
        var reflection = ctx.GetTemporary(RenderTextureFormat.RGBA16F, scale);
        using (ctx.BeginPass("SSR Trace"))
            ctx.DrawFullscreenConstants(_trace, [ctx.Source, RenderTexture.SceneDepth, gbuffer ? ctx.Normal! : PostEffectTextures.White, gbuffer ? ctx.Material! : PostEffectTextures.White],
                                        _constants, [], reflection);
        if (s.Blur > 0.0f)
        {
            var radius = Math.Clamp(s.Blur * scale, 0.5f, 8.0f);
            var temp = ctx.GetTemporary(RenderTextureFormat.RGBA16F, scale);
            using (ctx.BeginPass("SSR Blur"))
            {
                ctx.DrawFullscreen(_blur, [reflection], [1.0f, 0.0f, MathF.Max(radius / 2.0f, 0.3f), MathF.Ceiling(radius)], temp);
                ctx.DrawFullscreen(_blur, [temp], [0.0f, 1.0f, MathF.Max(radius / 2.0f, 0.3f), MathF.Ceiling(radius)], reflection);
            }
        }
        using (ctx.BeginPass("SSR Composite"))
            ctx.DrawFullscreen(_composite, [reflection], [], ctx.Destination, FullscreenBlend.Premultiplied);
    }
}
