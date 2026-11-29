using System.Numerics;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.7 PE3 : カメラのポストエフェクト (DoF / Motion Blur) とアウトライン (Edge Outline / Object Outline)
//   DoF / Motion Blur はカメラの行列 (Graphics.TryGetCameraMatrices。C# が C++ と同じ作り方で作る) で深度から位置を戻す
//   Motion Blur はカメラの動きだけ (物だけが動いてもかからない)。エディターのカメラでは既定で掛けない (Graphics.MotionBlurInSceneView)
//   Object Outline は Outline コンポーネントを付けた物だけ。プロファイルが無くても効く ([PostEffect(Implicit = true)])
//   シェーダーは postEffects.shader (印は hlslTemplate.shader の PSOutlineMask / C++ の ScenePass::Mask)
// ==========================================================================
internal static class CameraConstants
{
    // 今 / 前のビュー × 投影、逆行列、カメラの位置と前の向き。行列が無ければ false (エフェクトは描かない)
    public static bool TryGet(PostEffectContext ctx, out Matrix4x4 inverse, out Matrix4x4 previous, out Vector3 position, out Vector3 forward)
    {
        inverse = previous = Matrix4x4.Identity;
        position = forward = Vector3.Zero;
        if (!ctx.Graphics.TryGetCameraMatrices(ctx.Camera, out var viewProjection, out previous)) return false;
        if (!Matrix4x4.Invert(viewProjection, out inverse)) return false;
        position = ctx.Graphics.GetCameraPosition(ctx.Camera);
        var near = Vector4.Transform(new Vector4(0, 0, 0, 1), inverse);
        var far  = Vector4.Transform(new Vector4(0, 0, 1, 1), inverse);
        forward = Vector3.Normalize(new Vector3(far.X, far.Y, far.Z) / far.W - new Vector3(near.X, near.Y, near.Z) / near.W);
        return true;
    }

    public static void Write(Span<Vector4> constants, int first, in Matrix4x4 m)
    {
        constants[first]     = new Vector4(m.M11, m.M12, m.M13, m.M14);
        constants[first + 1] = new Vector4(m.M21, m.M22, m.M23, m.M24);
        constants[first + 2] = new Vector4(m.M31, m.M32, m.M33, m.M34);
        constants[first + 3] = new Vector4(m.M41, m.M42, m.M43, m.M44);
    }

    // 720p で決めたピクセルの値を、今の画面の高さに合わせる
    public static float Scale720(PostEffectContext ctx, float pixels) => pixels * Math.Max(ctx.ScreenSize.Height, 1) / 720.0f;
}

// ---------------------------------------------------------------------
// Motion Blur (カメラの動き)
// ---------------------------------------------------------------------
public sealed class MotionBlurSettings : PostEffectSettings
{
    [Range(0.0f, 2.0f), Tooltip("0 = off. Shutter (1 = blur over one frame of camera motion)")] public float Intensity = 0.0f;
    [Range(0.0f, 0.2f), Tooltip("Longest blur (screen = 1)")] public float MaxLength = 0.05f;
    [Range(2, 32)] public int Samples = 12;
}

[PostEffect("Motion Blur", Point = PostEffectPoint.BeforeTonemap, Order = 300)]
internal sealed class MotionBlurEffect : PostEffect<MotionBlurSettings>
{
    private FullscreenShader? _shader;
    private readonly Vector4[] _constants = new Vector4[9];

    protected override bool IsActive(MotionBlurSettings s) =>
        s.Intensity > 0.0f && Graphics is { } g && (g.CameraOverride == null || g.MotionBlurInSceneView);

    protected override void Render(PostEffectContext ctx, MotionBlurSettings s)
    {
        if (!CameraConstants.TryGet(ctx, out var inverse, out var previous, out _, out _)) { ctx.Blit(ctx.Source, ctx.Destination); return; }
        _shader ??= FullscreenShader.Load(PostEffectShaders.Path, "PSMotionBlur");
        CameraConstants.Write(_constants, 0, inverse);
        CameraConstants.Write(_constants, 4, previous);
        _constants[8] = new Vector4(s.Intensity, MathF.Max(s.MaxLength, 0.0f), Math.Clamp(s.Samples, 2, 32), 0.0f);
        ctx.DrawFullscreenConstants(_shader, [ctx.Source, RenderTexture.SceneDepth], _constants, [], ctx.Destination);
    }
}

// ---------------------------------------------------------------------
// DoF (被写界深度)
// ---------------------------------------------------------------------
public enum DepthOfFieldMode
{
    Gaussian = 0,   // ピントの合う幅と、ぼけきるまでの距離で決める (分かりやすい)
    Bokeh    = 1,   // 焦点距離と絞り (F 値) から、カメラと同じようにボケの大きさを決める
}

public sealed class DepthOfFieldSettings : PostEffectSettings
{
    [Range(0.0f, 24.0f), Tooltip("0 = off. Largest blur radius in pixels at 720p")] public float MaxRadius = 0.0f;
    public DepthOfFieldMode Mode = DepthOfFieldMode.Gaussian;
    [Range(0.1f, 1000.0f), Tooltip("Distance in focus (m)")] public float FocusDistance = 10.0f;
    [Tooltip("Focus on what is at the center of the screen")] public bool AutoFocus = false;
    [Range(0.01f, 1.0f), Tooltip("How fast the auto focus follows (per frame)")] public float AutoFocusSpeed = 0.1f;
    [Tooltip("Also blur what is in front of the focus")] public bool BlurNear = true;
    [Header("Gaussian")]
    [Range(0.0f, 100.0f), Tooltip("Sharp range in front of and behind the focus (m)")] public float FocusRange = 2.0f;
    [Range(0.01f, 500.0f), Tooltip("Distance behind the sharp range until the full blur (m)")] public float FarTransition = 10.0f;
    [Range(0.01f, 100.0f), Tooltip("Distance in front of the sharp range until the full blur (m)")] public float NearTransition = 2.0f;
    [Header("Bokeh")]
    [Range(10.0f, 300.0f), Tooltip("Focal length (mm)")] public float FocalLength = 50.0f;
    [Range(0.7f, 32.0f), Tooltip("Aperture (f-stop). Smaller = more blur")] public float Aperture = 2.8f;
    [Header("Quality")]
    [Range(8, 64), Tooltip("Samples per pixel (half resolution)")] public int Samples = 32;
}

[PostEffect("Depth Of Field", Point = PostEffectPoint.BeforeTonemap, Order = 200)]
internal sealed class DepthOfFieldEffect : PostEffect<DepthOfFieldSettings>
{
    private FullscreenShader? _focus, _prefilter, _gather, _composite;
    private readonly Vector4[] _constants = new Vector4[8];
    private readonly RenderTexture?[] _focusTargets = new RenderTexture?[2];   // 自動のピント (1x1 R32F を交互に)
    private int _focusIndex;
    private bool _focusCleared;

    protected override bool IsActive(DepthOfFieldSettings s) => s.MaxRadius > 0.0f;

    protected override void Render(PostEffectContext ctx, DepthOfFieldSettings s)
    {
        if (!CameraConstants.TryGet(ctx, out var inverse, out _, out var position, out var forward)) { ctx.Blit(ctx.Source, ctx.Destination); return; }
        _focus     ??= FullscreenShader.Load(PostEffectShaders.Path, "PSDofFocus");
        _prefilter ??= FullscreenShader.Load(PostEffectShaders.Path, "PSDofPrefilter");
        _gather    ??= FullscreenShader.Load(PostEffectShaders.Path, "PSDofGather");
        _composite ??= FullscreenShader.Load(PostEffectShaders.Path, "PSDofComposite");
        var cmd = ctx.Commands;
        var maxRadius = Math.Clamp(CameraConstants.Scale720(ctx, s.MaxRadius), 0.5f, 48.0f);

        // 自動のピント : 1x1 に前の値から少しずつ寄せた距離を書く (前のフレームの値を読むので 2 枚を交互に)
        var focusTexture = PostEffectTextures.White;
        if (s.AutoFocus)
        {
            for (int i = 0; i < 2; i++) _focusTargets[i] ??= RenderTexture.CreateFixed(RenderTextureFormat.R32F, 1, 1, name: $"DoF Focus {i}");
            if (!_focusCleared)
            {
                foreach (var t in _focusTargets) { cmd.SetRenderTarget(t!); cmd.ClearColor(Vector4.Zero); }
                _focusCleared = true;
            }
            var previousFocus = _focusTargets[_focusIndex]!;
            _focusIndex ^= 1;
            focusTexture = _focusTargets[_focusIndex]!;
            CameraConstants.Write(_constants, 0, inverse);
            _constants[4] = new Vector4(position, 0.0f);
            _constants[5] = new Vector4(forward, s.FocusDistance);
            using (ctx.BeginPass("DoF Auto Focus")) ctx.DrawFullscreenConstants(_focus, [RenderTexture.SceneDepth, previousFocus], _constants, [Math.Clamp(s.AutoFocusSpeed, 0.01f, 1.0f)], focusTexture);
        }

        CameraConstants.Write(_constants, 0, inverse);
        _constants[4] = new Vector4(position, (float)s.Mode);
        _constants[5] = new Vector4(forward, MathF.Max(s.FocusDistance, 0.01f));
        _constants[6] = s.Mode == DepthOfFieldMode.Gaussian
            ? new Vector4(MathF.Max(s.FocusRange, 0.0f), s.FarTransition, s.NearTransition, s.BlurNear ? 1.0f : 0.0f)
            : new Vector4(s.FocalLength, s.Aperture, Math.Max(ctx.ScreenSize.Height, 1), s.BlurNear ? 1.0f : 0.0f);
        _constants[7] = new Vector4(maxRadius, s.AutoFocus ? 1.0f : 0.0f, Math.Clamp(s.Samples, 8, 64), 0.0f);

        var half    = ctx.GetTemporary(RenderTextureFormat.RGBA16F, 0.5f);
        var blurred = ctx.GetTemporary(RenderTextureFormat.RGBA16F, 0.5f);
        // g_Inputs : [0].x 絵 / [0].y 深度 / [0].z ぼかした物 / [0].w 未使用 / [1].x 自動のピント
        using (ctx.BeginPass("DoF Prefilter")) ctx.DrawFullscreenConstants(_prefilter, [ctx.Source, RenderTexture.SceneDepth, PostEffectTextures.White, PostEffectTextures.White, focusTexture], _constants, [], half);
        using (ctx.BeginPass("DoF Gather"))    ctx.DrawFullscreenConstants(_gather, [half], _constants, [], blurred);
        using (ctx.BeginPass("DoF Composite")) ctx.DrawFullscreenConstants(_composite, [ctx.Source, RenderTexture.SceneDepth, blurred, PostEffectTextures.White, focusTexture], _constants, [], ctx.Destination);
    }

    public override void Dispose()
    {
        for (int i = 0; i < _focusTargets.Length; i++) { _focusTargets[i]?.Dispose(); _focusTargets[i] = null; }
        _focusCleared = false;
    }
}

// ---------------------------------------------------------------------
// Edge Outline (深度 / 法線の差で画面全体に線を引く)
// ---------------------------------------------------------------------
public sealed class EdgeOutlineSettings : PostEffectSettings
{
    [Range(0.0f, 1.0f), Tooltip("0 = off")] public float Intensity = 0.0f;
    [Tooltip("Linear color")] public Vector3 Color = Vector3.Zero;
    [Range(0.5f, 4.0f), Tooltip("Line width in pixels at 720p")] public float Thickness = 1.0f;
    [Range(0.0f, 1.0f), Tooltip("Depth step (ratio of the distance) that makes a line")] public float DepthThreshold = 0.1f;
    [Tooltip("Also draw lines at creases (needs the Deferred render path)")] public bool UseNormals = true;
    [Range(0.0f, 2.0f)] public float NormalThreshold = 0.4f;
    [Range(0.0f, 1000.0f), Tooltip("Lines start fading at this distance (m)")] public float FadeStart = 50.0f;
    [Range(0.0f, 2000.0f), Tooltip("No lines beyond this distance (m)")] public float FadeEnd = 150.0f;
}

[PostEffect("Edge Outline", Point = PostEffectPoint.AfterTonemap, Order = 400)]
internal sealed class EdgeOutlineEffect : PostEffect<EdgeOutlineSettings>
{
    private FullscreenShader? _shader;
    private readonly Vector4[] _constants = new Vector4[8];

    protected override bool IsActive(EdgeOutlineSettings s) => s.Intensity > 0.0f;

    protected override void Render(PostEffectContext ctx, EdgeOutlineSettings s)
    {
        if (!CameraConstants.TryGet(ctx, out var inverse, out _, out var position, out var forward)) { ctx.Blit(ctx.Source, ctx.Destination); return; }
        _shader ??= FullscreenShader.Load(PostEffectShaders.Path, "PSEdgeOutline");
        var normals = s.UseNormals && ctx.Normal != null;
        CameraConstants.Write(_constants, 0, inverse);
        _constants[4] = new Vector4(position, CameraConstants.Scale720(ctx, s.Thickness));
        _constants[5] = new Vector4(forward, MathF.Max(s.DepthThreshold, 0.0f));
        _constants[6] = new Vector4(s.Color, Math.Clamp(s.Intensity, 0.0f, 1.0f));
        _constants[7] = new Vector4(s.NormalThreshold, normals ? 1.0f : 0.0f, s.FadeStart, MathF.Max(s.FadeEnd, s.FadeStart + 0.01f));
        ctx.DrawFullscreenConstants(_shader, [ctx.Source, RenderTexture.SceneDepth, normals ? ctx.Normal! : PostEffectTextures.White], _constants, [], ctx.Destination);
    }
}

// ---------------------------------------------------------------------
// Object Outline (Outline コンポーネントを付けた物の形の周り)。プロファイルが無くても効く
// ---------------------------------------------------------------------
public sealed class ObjectOutlineSettings : PostEffectSettings
{
    [Range(0.0f, 1.0f), Tooltip("0 = off. Works without a profile (default 1) for objects with an Outline component")] public float Intensity = 1.0f;

    /// <summary>確認用 : 印 (赤) と、近い物までの距離 (緑) をそのまま画面に出す (全部のカメラ。プロファイルには入らない)</summary>
    public static bool DebugShowMask { get; set; }
}

[PostEffect("Object Outline", Point = PostEffectPoint.AfterTonemap, Order = 450, Implicit = true)]
internal sealed class ObjectOutlineEffect : PostEffect<ObjectOutlineSettings>
{
    private FullscreenShader? _horizontal, _vertical, _composite;
    private Vector4[] _table = new Vector4[OutlineSlots.MaxSlots + 1];

    protected override bool IsActive(ObjectOutlineSettings s) => s.Intensity > 0.0f && OutlineSlots.ActiveCount > 0;

    protected override void Render(PostEffectContext ctx, ObjectOutlineSettings s)
    {
        _horizontal ??= FullscreenShader.Load(PostEffectShaders.Path, "PSOutlineDilateH");
        _vertical   ??= FullscreenShader.Load(PostEffectShaders.Path, "PSOutlineDilateV");
        _composite  ??= FullscreenShader.Load(PostEffectShaders.Path, "PSOutlineComposite");
        var cmd = ctx.Commands;

        // 番号 → 色 / 太さ (画面の高さに合わせたピクセルの整数) + 不透明度 (小数)
        var source = OutlineSlots.Table;
        var count = source.Length;
        var radius = 1.0f;
        for (int i = 1; i < count; i++)
        {
            var width = MathF.Max(1.0f, MathF.Floor(CameraConstants.Scale720(ctx, source[i].W)));
            radius = MathF.Max(radius, width);
            var opacity = Math.Clamp(OutlineSlots.AlphaOf(i), 0.01f, 1.0f);
            _table[i] = new Vector4(source[i].X, source[i].Y, source[i].Z, width + opacity * 0.999f);
        }
        radius = MathF.Min(radius + 1.0f, 24.0f);

        var mask = ctx.GetTemporary(RenderTextureFormat.R8, 1.0f);
        using (ctx.BeginPass("Outline Mask"))
        {
            cmd.SetRenderTarget(mask);
            cmd.ClearColor(Vector4.Zero);
            cmd.DrawScene(ScenePass.Mask, RenderQueue.Opaque);
            cmd.DrawScene(ScenePass.Mask, RenderQueue.Transparent);
        }
        var horizontal = ctx.GetTemporary(RenderTextureFormat.RG16F, 1.0f);
        var vertical   = ctx.GetTemporary(RenderTextureFormat.RG16F, 1.0f);
        using (ctx.BeginPass("Outline Dilate"))
        {
            ctx.DrawFullscreen(_horizontal, [mask], [radius], horizontal);
            ctx.DrawFullscreen(_vertical, [horizontal], [radius], vertical);
        }
        using (ctx.BeginPass("Outline Composite"))
            ctx.DrawFullscreenConstants(_composite, [ctx.Source, vertical, mask], _table.AsSpan(0, Math.Max(count, 1)), [0.0f, Math.Clamp(s.Intensity, 0.0f, 1.0f), ObjectOutlineSettings.DebugShowMask ? 1.0f : 0.0f], ctx.Destination);
    }
}
