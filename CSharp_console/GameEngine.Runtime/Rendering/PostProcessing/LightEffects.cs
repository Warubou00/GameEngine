using System.Numerics;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.6 PE2 : 光のポストエフェクト (Bloom / Lens Flare / God Ray)
//   Bloom / Lens Flare : トーンマップの前に縮小した絵を作り、トーンマップ (PSTonemapUber) が足す (Uber。HDR の読み書きを増やさない)
//     Lens Flare は Bloom の 1/4 の段 (しきい値を通した明るい所) を使う。Bloom を切っている時は自分で作る
//   God Ray : メインの平行光源 (Graphics.MainLightDirection) の画面の位置へ向かって、明るい空を放射状にぼかして足す
//   シェーダーは postEffects.shader。縮小の絵は R11G11B10F (RGBA16F の半分の大きさ)
// ==========================================================================

// ---------------------------------------------------------------------
// Bloom (明るい所の光がにじむ)
// ---------------------------------------------------------------------
public sealed class BloomSettings : PostEffectSettings
{
    [Range(0.0f, 4.0f), Tooltip("0 = off")] public float Intensity = 0.0f;
    [Range(0.0f, 8.0f), Tooltip("Brightness (linear HDR, before exposure) where the bloom starts")] public float Threshold = 1.0f;
    [Range(0.0f, 1.0f), Tooltip("Soft knee (ratio of the threshold). 0 = hard cut")] public float Knee = 0.5f;
    [Range(0.0f, 1.0f), Tooltip("How far the light spreads (share of the smaller levels)")] public float Scatter = 0.7f;
    [Tooltip("Linear color")] public Vector3 Tint = Vector3.One;
    [Range(1.0f, 1000.0f), Tooltip("Brightest value used (stops flickering of tiny very bright pixels)")] public float MaxBrightness = 64.0f;
    [Range(1, 6), Tooltip("Number of levels (fewer = smaller and cheaper glow)")] public int Levels = 6;
    [Header("Lens Dirt")]
    [Tooltip("Image in Assets (empty = none). Added where the bloom is bright")] public string DirtTexture = "";
    [Range(0.0f, 8.0f)] public float DirtIntensity = 0.0f;
}

[PostEffect("Bloom", Point = PostEffectPoint.BeforeTonemap, Order = 800)]
internal sealed class BloomEffect : UberPostEffect<BloomSettings>
{
    private FullscreenShader? _prefilter, _down, _up;
    private readonly RenderTexture[] _levels = new RenderTexture[6];
    private string? _dirtPath;
    private RenderTexture? _dirt;

    protected override bool IsActive(BloomSettings s) => s.Intensity > 0.0f;
    protected override bool HasUberPass => true;

    protected override void WriteUber(ref UberValues values, BloomSettings s)
    {
        values.BloomIntensity = s.Intensity;
        values.BloomTint = s.Tint;
        values.DirtIntensity = s.DirtIntensity;
    }

    protected override void RenderUber(PostEffectContext ctx, ref UberValues values, BloomSettings s)
    {
        _prefilter ??= FullscreenShader.Load(PostEffectShaders.Path, "PSBloomPrefilter");
        _down      ??= FullscreenShader.Load(PostEffectShaders.Path, "PSBloomDownsample");
        _up        ??= FullscreenShader.Load(PostEffectShaders.Path, "PSBloomUpsample");
        var (_, height) = ctx.ScreenSize;
        var levels = Math.Clamp(s.Levels, 1, _levels.Length);
        var scale = 0.5f;
        var count = 0;
        using (ctx.BeginPass("Bloom Prefilter"))
        {
            _levels[0] = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, scale);
            var threshold = MathF.Max(s.Threshold, 0.0f);
            ctx.DrawFullscreen(_prefilter, [ctx.Source], [threshold, MathF.Max(threshold * s.Knee, 1e-4f), MathF.Max(s.MaxBrightness, 1.0f)], _levels[0]);
            count = 1;
        }
        using (ctx.BeginPass("Bloom Downsample"))
        {
            // 縦が 4 ピクセルより小さくなる段は作らない
            while (count < levels && height * scale * 0.5f >= 4.0f)
            {
                scale *= 0.5f;
                _levels[count] = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, scale);
                ctx.DrawFullscreen(_down, [_levels[count - 1]], [], _levels[count]);
                count++;
            }
        }
        var current = _levels[count - 1];
        using (ctx.BeginPass("Bloom Upsample"))
        {
            var scatter = Math.Clamp(s.Scatter, 0.0f, 1.0f);
            for (int i = count - 2; i >= 0; i--)
            {
                var target = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, 0.5f / (1 << i));
                ctx.DrawFullscreen(_up, [_levels[i], current], [scatter], target);
                current = target;
            }
        }
        values.Bloom = current;
        values.BloomQuarter = count > 1 ? _levels[1] : _levels[0];
        values.Dirt = s.DirtIntensity > 0.0f ? dirt(s.DirtTexture) : null;
    }

    private RenderTexture? dirt(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (_dirtPath != path) { _dirtPath = path; _dirt = PostEffectTextures.Get(path); }
        return _dirt;
    }
}

// ---------------------------------------------------------------------
// Lens Flare (画面の明るい所から、中心の反対側にゴースト / 輪を作る)
// ---------------------------------------------------------------------
public sealed class LensFlareSettings : PostEffectSettings
{
    [Range(0.0f, 4.0f), Tooltip("0 = off")] public float Intensity = 0.0f;
    [Range(0, 12)] public int Ghosts = 5;
    [Range(0.0f, 1.0f), Tooltip("Distance between ghosts")] public float GhostSpacing = 0.35f;
    [Range(0.0f, 1.0f), Tooltip("Radius of the ring around the center")] public float HaloWidth = 0.45f;
    [Range(0.0f, 4.0f)] public float HaloIntensity = 0.5f;
    [Range(0.0f, 5.0f), Tooltip("Color fringes of the ghosts")] public float ChromaticDistortion = 1.0f;
    [Tooltip("Linear color")] public Vector3 Tint = Vector3.One;
    [Range(0.0f, 8.0f), Tooltip("Extra threshold on top of the bloom threshold (also the threshold when Bloom is off)")] public float Threshold = 1.0f;
}

[PostEffect("Lens Flare", Point = PostEffectPoint.BeforeTonemap, Order = 810)]
internal sealed class LensFlareEffect : UberPostEffect<LensFlareSettings>
{
    private FullscreenShader? _prefilter, _down, _flare, _blur;
    private readonly Vector4[] _constants = new Vector4[3];

    protected override bool IsActive(LensFlareSettings s) => s.Intensity > 0.0f;
    protected override bool HasUberPass => true;

    protected override void WriteUber(ref UberValues values, LensFlareSettings s) => values.FlareIntensity = s.Intensity;

    protected override void RenderUber(PostEffectContext ctx, ref UberValues values, LensFlareSettings s)
    {
        _flare ??= FullscreenShader.Load(PostEffectShaders.Path, "PSLensFlare");
        _blur  ??= FullscreenShader.Load(PostEffectShaders.Path, "PSGaussianBlur");
        var source = values.BloomQuarter;
        var extraThreshold = 0.0f;
        if (source == null)
        {
            // Bloom を切っている時は自分で明るい所を作る (1/2 でしきい値 → 1/4)
            _prefilter ??= FullscreenShader.Load(PostEffectShaders.Path, "PSBloomPrefilter");
            _down      ??= FullscreenShader.Load(PostEffectShaders.Path, "PSBloomDownsample");
            using (ctx.BeginPass("Lens Flare Prefilter"))
            {
                var half = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, 0.5f);
                var threshold = MathF.Max(s.Threshold, 0.0f);
                ctx.DrawFullscreen(_prefilter, [ctx.Source], [threshold, MathF.Max(threshold * 0.5f, 1e-4f), 64.0f], half);
                source = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, 0.25f);
                ctx.DrawFullscreen(_down, [half], [], source);
            }
        }
        else
        {
            extraThreshold = MathF.Max(s.Threshold - 1.0f, 0.0f);   // Bloom のしきい値の上に足す分 (1 = Bloom と同じ)
        }
        var flare = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, 0.25f);
        _constants[0] = new Vector4(Math.Clamp(s.Ghosts, 0, 12), s.GhostSpacing, s.HaloWidth, s.HaloIntensity);
        _constants[1] = new Vector4(s.ChromaticDistortion, extraThreshold, 1.0f, 0.0f);
        _constants[2] = new Vector4(s.Tint, 0.0f);
        using (ctx.BeginPass("Lens Flare Ghosts")) ctx.DrawFullscreenConstants(_flare, [source], _constants, [], flare);
        // 縮小のままぼかして、ゴーストの縁をやわらかく
        var blurred = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, 0.25f);
        using (ctx.BeginPass("Lens Flare Blur"))
        {
            ctx.DrawFullscreen(_blur, [flare], [1.0f, 0.0f, 1.5f, 4.0f], blurred);
            ctx.DrawFullscreen(_blur, [blurred], [0.0f, 1.0f, 1.5f, 4.0f], flare);
        }
        values.Flare = flare;
    }
}

// ---------------------------------------------------------------------
// God Ray (光の筋。メインの平行光源の方向の明るい空から)
// ---------------------------------------------------------------------
public sealed class GodRaySettings : PostEffectSettings
{
    [Range(0.0f, 4.0f), Tooltip("0 = off. Needs a directional light")] public float Intensity = 0.0f;
    [Tooltip("Linear color (multiplied by the light color)")] public Vector3 Tint = Vector3.One;
    [Range(0.0f, 8.0f), Tooltip("Brightness where rays start")] public float Threshold = 0.5f;
    [Range(0.01f, 1.0f), Tooltip("Radius around the sun that emits rays (screen height = 1)")] public float SunSize = 0.4f;
    [Tooltip("Only the sky (nothing drawn) emits rays")] public bool SkyOnly = true;
    [Range(0.1f, 1.0f), Tooltip("Ray length (1 = to the sun)")] public float Length = 0.9f;
    [Range(0.8f, 1.0f), Tooltip("Weight kept per step")] public float Decay = 0.97f;
    [Range(8, 96)] public int Samples = 48;
    [Tooltip("Resolution of the rays")] public BlurDownsample Resolution = BlurDownsample.Half;
}

[PostEffect("God Ray", Point = PostEffectPoint.BeforeTonemap, Order = 600)]
internal sealed class GodRayEffect : PostEffect<GodRaySettings>
{
    private FullscreenShader? _mask, _blur, _composite;
    private readonly Vector4[] _constants = new Vector4[2];

    protected override bool IsActive(GodRaySettings s) => s.Intensity > 0.0f && Graphics is { HasMainLight: true };

    protected override void Render(PostEffectContext ctx, GodRaySettings s)
    {
        _mask      ??= FullscreenShader.Load(PostEffectShaders.Path, "PSGodRayMask");
        _blur      ??= FullscreenShader.Load(PostEffectShaders.Path, "PSGodRayBlur");
        _composite ??= FullscreenShader.Load(PostEffectShaders.Path, "PSGodRayComposite");
        var g = ctx.Graphics;
        var direction = Vector3.Normalize(g.MainLightDirection);
        var scale = 1.0f / (int)s.Resolution;
        var mask = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, scale);
        var rays = ctx.GetTemporary(RenderTextureFormat.R11G11B10F, scale);
        _constants[0] = new Vector4(direction, MathF.Max(s.Threshold, 0.0f));
        _constants[1] = new Vector4(s.SunSize, s.SkyOnly ? 1.0f : 0.0f, 0.0f, 0.0f);
        using (ctx.BeginPass("God Ray Mask")) ctx.DrawFullscreenConstants(_mask, [ctx.Source, RenderTexture.SceneDepth], _constants, [], mask);
        _constants[0] = new Vector4(direction, Math.Clamp(s.Samples, 8, 96));
        _constants[1] = new Vector4(Math.Clamp(s.Length, 0.1f, 1.0f), Math.Clamp(s.Decay, 0.8f, 1.0f), 1.0f, 0.0f);
        using (ctx.BeginPass("God Ray Blur")) ctx.DrawFullscreenConstants(_blur, [mask], _constants, [], rays);
        _constants[0] = new Vector4(direction, 0.0f);
        _constants[1] = new Vector4(s.Tint * g.MainLightColor * s.Intensity, 0.0f);
        using (ctx.BeginPass("God Ray Composite")) ctx.DrawFullscreenConstants(_composite, [ctx.Source, rays], _constants, [], ctx.Destination);
    }
}
