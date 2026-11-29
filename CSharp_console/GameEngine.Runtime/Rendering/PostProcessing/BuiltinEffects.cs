using System.Numerics;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.5 PE1 : エンジン共通のポストエフェクト (軽い物)
//   Vignette / Chromatic Aberration : トーンマップと 1 回で描く (postProcess.shader の PSTonemapUber)
//   Gaussian Blur / Radial Blur / Directional Blur : トーンマップの前 (HDR)
//   Mosaic : 一番最後 (FXAA の後)
//   シェーダーは postEffects.shader。ゲームのエフェクトもこれと同じ作り方 (PostEffect<TSettings> + [PostEffect])
//   PE2 以降 : Bloom / Lens Flare / God Ray / DoF / Motion Blur / Outline / SSR
// ==========================================================================
internal static class PostEffectShaders
{
    public const string Path = "../Shader/postEffects.shader";
}

// ---------------------------------------------------------------------
// Vignette (画面の端を暗くする)
// ---------------------------------------------------------------------
public sealed class VignetteSettings : PostEffectSettings
{
    [Range(0.0f, 1.0f), Tooltip("0 = off")] public float Intensity = 0.0f;
    [Tooltip("Linear color of the dark edge")] public Vector3 Color = Vector3.Zero;
    [Tooltip("Center on the screen (0 to 1. 0, 0 = top left)")] public Vector2 Center = new(0.5f, 0.5f);
    [Range(0.01f, 1.0f)] public float Smoothness = 0.2f;
    [Range(0.0f, 1.0f)]  public float Roundness = 1.0f;
    [Tooltip("Always round (ignore the screen aspect)")] public bool Rounded = false;
}

[PostEffect("Vignette", Point = PostEffectPoint.BeforeTonemap, Order = 900)]
internal sealed class VignetteEffect : UberPostEffect<VignetteSettings>
{
    protected override bool IsActive(VignetteSettings s) => s.Intensity > 0.0f;

    protected override void WriteUber(ref UberValues values, VignetteSettings s)
    {
        values.VignetteIntensity  = Math.Clamp(s.Intensity, 0.0f, 1.0f) * 3.0f;   // 1 で画面の角がほぼ色になる
        values.VignetteColor      = s.Color;
        values.VignetteCenter     = s.Center;
        values.VignetteSmoothness = s.Smoothness;
        values.VignetteRoundness  = 1.0f - Math.Clamp(s.Roundness, 0.0f, 1.0f);
        values.VignetteRounded    = s.Rounded;
    }
}

// ---------------------------------------------------------------------
// Chromatic Aberration (色収差。画面の端で色がずれる)
// ---------------------------------------------------------------------
public sealed class ChromaticAberrationSettings : PostEffectSettings
{
    [Range(0.0f, 1.0f), Tooltip("0 = off")] public float Intensity = 0.0f;
}

[PostEffect("Chromatic Aberration", Point = PostEffectPoint.BeforeTonemap, Order = 890)]
internal sealed class ChromaticAberrationEffect : UberPostEffect<ChromaticAberrationSettings>
{
    protected override bool IsActive(ChromaticAberrationSettings s) => s.Intensity > 0.0f;

    protected override void WriteUber(ref UberValues values, ChromaticAberrationSettings s) =>
        values.ChromaticAberration = Math.Clamp(s.Intensity, 0.0f, 1.0f);
}

// ---------------------------------------------------------------------
// Gaussian Blur (画面全体をぼかす)
//   縦横に分けてぼかす。半径が大きい時は縮小してからぼかす (重さが半径に比例しないように)
// ---------------------------------------------------------------------
public enum BlurDownsample
{
    None = 1,
    Half = 2,
    Quarter = 4,
}

public sealed class GaussianBlurSettings : PostEffectSettings
{
    [Range(0.0f, 64.0f), Tooltip("Blur radius in screen pixels (0 = off)")] public float Radius = 0.0f;
    [Tooltip("Blur a smaller copy (faster for a large radius)")] public BlurDownsample Downsample = BlurDownsample.Half;
    [Range(0.0f, 1.0f), Tooltip("How much of the blurred image is shown")] public float Blend = 1.0f;
}

[PostEffect("Gaussian Blur", Point = PostEffectPoint.BeforeTonemap, Order = 700)]
internal sealed class GaussianBlurEffect : PostEffect<GaussianBlurSettings>
{
    private FullscreenShader? _blur;
    private FullscreenShader? _composite;

    protected override bool IsActive(GaussianBlurSettings s) => s.Radius > 0.25f && s.Blend > 0.0f;

    protected override void Render(PostEffectContext ctx, GaussianBlurSettings s)
    {
        _blur      ??= FullscreenShader.Load(PostEffectShaders.Path, "PSGaussianBlur");
        _composite ??= FullscreenShader.Load(PostEffectShaders.Path, "PSBlurComposite");
        var down = s.Downsample switch { BlurDownsample.Quarter => 4, BlurDownsample.Half => 2, _ => 1 };
        var scale = 1.0f / down;
        // 半径 (縮小した絵のテクセル)。シグマは半径の 1/2.5 (端の重みが 5% ほど)
        var radius = Math.Clamp(s.Radius / down, 0.5f, 64.0f);
        var sigma  = Math.Max(radius / 2.5f, 0.3f);
        var a = ctx.GetTemporary(scale);
        var b = ctx.GetTemporary(scale);
        var source = ctx.Source;
        if (down > 1)
        {
            using (ctx.BeginPass("Blur Downsample")) ctx.Blit(source, a);
            source = a;
        }
        using (ctx.BeginPass("Blur Horizontal")) ctx.DrawFullscreen(_blur, [source], [1.0f, 0.0f, sigma, MathF.Ceiling(radius)], b);
        using (ctx.BeginPass("Blur Vertical"))   ctx.DrawFullscreen(_blur, [b], [0.0f, 1.0f, sigma, MathF.Ceiling(radius)], a);
        using (ctx.BeginPass("Blur Composite"))  ctx.DrawFullscreen(_composite, [ctx.Source, a], [Math.Clamp(s.Blend, 0.0f, 1.0f)], ctx.Destination);
    }
}

// ---------------------------------------------------------------------
// Radial Blur (中心から放射状にぼかす。スピード感 / 衝撃)
// ---------------------------------------------------------------------
public sealed class RadialBlurSettings : PostEffectSettings
{
    [Range(0.0f, 1.0f), Tooltip("0 = off. Length toward the center (ratio)")] public float Strength = 0.0f;
    [Tooltip("Center on the screen (0 to 1. 0, 0 = top left)")] public Vector2 Center = new(0.5f, 0.5f);
    [Tooltip("Use World Center (a position in the world) instead of Center")] public bool UseWorldCenter = false;
    public Vector3 WorldCenter = Vector3.Zero;
    [Range(0.0f, 1.0f), Tooltip("No blur inside this radius (screen height = 1)")] public float InnerRadius = 0.1f;
    [Range(0.0f, 1.0f), Tooltip("Width from the inner radius to the full blur")] public float Falloff = 0.3f;
    [Range(2, 64)] public int Samples = 16;
}

[PostEffect("Radial Blur", Point = PostEffectPoint.BeforeTonemap, Order = 720)]
internal sealed class RadialBlurEffect : PostEffect<RadialBlurSettings>
{
    private FullscreenShader? _shader;

    protected override bool IsActive(RadialBlurSettings s) => s.Strength > 0.0f;

    protected override void Render(PostEffectContext ctx, RadialBlurSettings s)
    {
        _shader ??= FullscreenShader.Load(PostEffectShaders.Path, "PSRadialBlur");
        ctx.DrawFullscreenConstants(_shader, [ctx.Source],
            [new Vector4(s.Center.X, s.Center.Y, Math.Clamp(s.Strength, 0.0f, 1.0f), Math.Clamp(s.Samples, 2, 64)),
             new Vector4(s.WorldCenter, s.UseWorldCenter ? 1.0f : 0.0f),
             new Vector4(Math.Max(s.InnerRadius, 0.0f), Math.Max(s.Falloff, 0.0f), 0.0f, 0.0f)],
            [], ctx.Destination);
    }
}

// ---------------------------------------------------------------------
// Directional Blur (1 つの向きにぼかす)
// ---------------------------------------------------------------------
public sealed class DirectionalBlurSettings : PostEffectSettings
{
    [Range(0.0f, 0.2f), Tooltip("0 = off. Blur length (screen width = 1)")] public float Length = 0.0f;
    [Range(0.0f, 360.0f), Tooltip("Direction in degrees (0 = right, 90 = up)")] public float Angle = 0.0f;
    [Range(2, 64)] public int Samples = 16;
}

[PostEffect("Directional Blur", Point = PostEffectPoint.BeforeTonemap, Order = 730)]
internal sealed class DirectionalBlurEffect : PostEffect<DirectionalBlurSettings>
{
    private FullscreenShader? _shader;

    protected override bool IsActive(DirectionalBlurSettings s) => s.Length > 0.0f;

    protected override void Render(PostEffectContext ctx, DirectionalBlurSettings s)
    {
        _shader ??= FullscreenShader.Load(PostEffectShaders.Path, "PSDirectionalBlur");
        var (w, h) = ctx.ScreenSize;
        var aspect = h > 0 ? (float)w / h : 1.0f;
        var radians = s.Angle * MathF.PI / 180.0f;
        // 横 = 画面の幅 1。縦は画面の比で直して、同じ長さに見えるように (UV の y は下向き)
        var dir = new Vector2(MathF.Cos(radians), -MathF.Sin(radians) * aspect) * s.Length;
        ctx.DrawFullscreen(_shader, [ctx.Source], [dir.X, dir.Y, Math.Clamp(s.Samples, 2, 64)], ctx.Destination);
    }
}

// ---------------------------------------------------------------------
// Mosaic (モザイク)
// ---------------------------------------------------------------------
public sealed class MosaicSettings : PostEffectSettings
{
    [Range(1.0f, 128.0f), Tooltip("Cell size in pixels at 720p (1 = off)")] public float CellSize = 1.0f;
    [Tooltip("Scale the cell size with the screen height (same look at any resolution)")] public bool ScaleWithResolution = true;
    [Range(0.0f, 1.0f)] public float Blend = 1.0f;
}

[PostEffect("Mosaic", Point = PostEffectPoint.AfterAntiAliasing, Order = 500)]
internal sealed class MosaicEffect : PostEffect<MosaicSettings>
{
    private FullscreenShader? _shader;

    protected override bool IsActive(MosaicSettings s) => s.CellSize > 1.0f && s.Blend > 0.0f;

    protected override void Render(PostEffectContext ctx, MosaicSettings s)
    {
        _shader ??= FullscreenShader.Load(PostEffectShaders.Path, "PSMosaic");
        var (_, h) = ctx.ScreenSize;
        var size = s.ScaleWithResolution && h > 0 ? s.CellSize * h / 720.0f : s.CellSize;
        size = MathF.Max(1.0f, MathF.Round(size));
        ctx.DrawFullscreen(_shader, [ctx.Source], [size, size, Math.Clamp(s.Blend, 0.0f, 1.0f)], ctx.Destination);
    }
}
