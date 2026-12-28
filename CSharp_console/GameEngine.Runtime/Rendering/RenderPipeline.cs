using System.Numerics;

namespace GameEngine.Rendering;

// ==========================================================================
// 描画パイプライン (Unity の Scriptable Render Pipeline に当たる)
//   1 フレームの描き方 (どの描画先に、何を、どの順番で描くか) を C# で組み立てる。
//   Graphics.Pipeline に入れると、次のフレームから使われる (前のパイプラインは Dispose される)
//   以前は C++ の中で「シーンをバックバッファに描く」1 通りに決まっていた
//
//   自分で作る時 :
//     Initialize : レンダーターゲットや全画面のシェーダーを作る (切り替えた時に 1 回)
//     Render     : 毎フレーム cmd に命令を積む (積むだけ。描くのはエンジンがまとめて C++ で行う)
// ==========================================================================
public abstract class RenderPipeline : IDisposable
{
    private FullscreenShader? _tonemap;
    private FullscreenShader? _fxaa;
    private RenderTexture?    _ldr;   // FXAA の時だけ : トーンマップの結果 (画面の色)
    private RenderTexture?    _particleTarget;      // GPU パーティクルを半分の解像度で描く時だけ
    private FullscreenShader? _particleComposite;

    // SSAO (Forward / Deferred 共通の部品)
    protected SsaoPass Ssao { get; } = new();
    // 影 (Forward / Deferred 共通の部品。カメラの描画の前にシャドーマップを描く)
    //   v1.5 : 2 台目からのカメラのパイプラインは、メインのパイプラインの物を使う (SharedShadows)
    //          影の設定 (読むシャドーマップ) は命令でなくすぐに C++ へ送るので、カメラごとに別のマップを持つと
    //          最後のカメラのマップがフレーム全体で使われた (GPU では命令の順に描き直すので、1 つを使い回せばカメラごとに正しい)
    private readonly ShadowPass _ownShadows = new();
    internal ShadowPass? SharedShadows { get; set; }
    protected ShadowPass Shadows => SharedShadows ?? _ownShadows;
    internal ShadowPass OwnShadows => _ownShadows;
    // 空 (v1.4。Forward / Deferred 共通。不透明の物の前に HDR へ描く)
    public SkyboxPass Sky { get; } = new();
    // v2.5 : ポストエフェクト (カメラのプロファイル + Volume。パイプラインはカメラごとなので、カメラごとの値と絵を持つ)
    public PostProcessStack PostEffects { get; } = new();
    private FullscreenShader? _tonemapUber;
    private FullscreenShader? _combineAmbient;
    private readonly System.Numerics.Vector4[] _uberConstants = new System.Numerics.Vector4[6];

    public abstract string Name { get; }

    protected internal abstract void Initialize(GraphicsSettings settings);
    protected internal abstract void Render(RenderCommandBuffer cmd, GraphicsSettings settings);

    public virtual void Dispose()
    {
        Ssao.Dispose();
        _ownShadows.Dispose();
        _ldr?.Dispose();
        _ldr = null;
        _particleTarget?.Dispose();
        _particleTarget = null;
        PostEffects.Dispose();   // v2.5
    }

    // v2.5 : このカメラに効くプロファイルを混ぜる (エンジンが Render の前に呼ぶ。enabled = false ならエフェクトを掛けない)
    internal void PreparePostEffects(GraphicsSettings settings, PostProcessLayers? layers, bool enabled) =>
        PostEffects.Prepare(settings, layers, enabled && !IsDepthOnly(settings));

    /// <summary>
    /// v2.5 : 差し込む所 point のポストエフェクトを積む (自作のパイプライン用。AfterOpaque は HDR を渡し、返った絵を HDR として使い続ける)。
    /// BeforeTonemap 以降は Tonemap が自分で呼ぶ
    /// </summary>
    protected RenderTexture RunPostEffects(RenderCommandBuffer cmd, PostEffectPoint point, RenderTexture source, RenderTexture? normal = null)
    {
        // v2.8 : AfterOpaque は source (HDR) の上に直接描く (返るのは同じ source。半透明はそのまま source と深度に描き続けられる)
        if (point == PostEffectPoint.AfterOpaque) { PostEffects.RunInPlace(cmd, point, source, normal); return source; }
        return PostEffects.Run(cmd, point, source, null, normal);
    }

    // ---------- アンチエイリアス ----------

    // このパイプラインが使う MSAA のサンプル数 (1 なら MSAA なし)。既定は MSAA を使わない (Deferred)
    protected virtual int MsaaSamples(GraphicsSettings settings) => 1;

    // FXAA を掛けるか。既定は FXAA の時と、MSAA を頼まれたが使えない時 (代わりに FXAA)
    //   v1.5 : DepthOnly のカメラには掛けない (アルファに写った所の印を入れるので、FXAA の明るさを入れられない)
    protected virtual bool UseFxaa(GraphicsSettings settings) =>
        settings.ClearFlags != CameraClearFlags.DepthOnly &&
        (settings.AntiAliasing == AntiAliasing.Fxaa ||
         (settings.AntiAliasing.SampleCount() > 1 && MsaaSamples(settings) <= 1));

    // v1.5 : 今のカメラが背景を描かない (DepthOnly : 前のカメラの絵の上に重ねる) か
    protected static bool IsDepthOnly(GraphicsSettings settings) => settings.ClearFlags == CameraClearFlags.DepthOnly;

    // 表示用 : 実際に使っているアンチエイリアス (毎フレーム呼ばれるので、文字列は作らず定数を返す)
    public string AntiAliasingName(GraphicsSettings settings)
    {
        var samples = MsaaSamples(settings);
        if (samples > 1) return samples switch { 2 => "MSAA 2x", 4 => "MSAA 4x", _ => "MSAA 8x" };
        if (UseFxaa(settings)) return settings.AntiAliasing == AntiAliasing.Fxaa ? "FXAA" : "FXAA (MSAA not available)";
        return "No AA";
    }

    // 頼まれた MSAA のサンプル数を、GPU が対応している数に合わせる (MSAA を使うパイプライン用)
    protected static int ClampMsaaSamples(GraphicsSettings settings) =>
        Math.Min(settings.AntiAliasing.SampleCount(), settings.MaxMsaaSamples);

    // SSAO を使うか (Unlit は環境光が無いので使わない)
    protected static bool UseSsao(GraphicsSettings settings) =>
        settings.Ssao.Enabled && settings.LightingModel != LightingModel.Unlit;

    // HDR (線形) → 画面 (露出 / トーンマップ / ガンマ)。最後にカメラの描き込み先 (settings.CameraTarget) へ描く
    //   v1.5 : 以前はいつもバックバッファへ描いた。範囲が一部のカメラは、自分の絵に描いてから範囲に重ねる
    //          DepthOnly のカメラは、アルファに「写った所 = 1」を書く (深度と、HDR のアルファ (半透明 / パーティクル) から)
    //   ao があり Ssao.ShowOnly なら、代わりに遮蔽を白黒で出す (確認用)
    //   ambient を渡すと「環境光 × 遮蔽 (ao)」を足してからトーンマップする (Forward + SSAO)
    //   v2.5 : ポストエフェクト (PostEffects) : HDR のエフェクト (BeforeTonemap) → トーンマップ (Vignette / 色収差は一緒に。Uber) →
    //          画面の色のエフェクト (AfterTonemap) → FXAA → 最後のエフェクト (AfterAntiAliasing) → output
    //          エフェクトが無い時は以前と同じ (PSTonemap。描画先も同じ)
    protected void Tonemap(RenderCommandBuffer cmd, RenderTexture hdr, GraphicsSettings settings, RenderTexture? ao = null, RenderTexture? ambient = null)
    {
        var output = settings.CameraTarget;
        if (ao != null && settings.Ssao.ShowOnly)
        {
            using (cmd.BeginPass("SSAO Show")) Ssao.Show(cmd, ao, output);   // v1.10 P2 : 描画パスの区切り
            PostEffects.EndCamera();
            return;
        }
        // v2.5 : HDR のポストエフェクト。Forward + SSAO は先に「環境光 × 遮蔽」を足した 1 枚にする (ぼかしなどが環境光も一緒に扱う)
        var post = PostEffects;
        var uberPasses = post.HasUberPasses;   // v2.6 : Bloom / Lens Flare (トーンマップの前に絵を作る)
        if (post.HasActive(PostEffectPoint.BeforeTonemap) || uberPasses)
        {
            if (ambient != null && ao != null)
            {
                _combineAmbient ??= FullscreenShader.Load(ShaderPaths.PostProcess, "PSCombineAmbient");
                var combined = post.AcquireTemporary(RenderTextureFormat.RGBA16F);
                using (cmd.BeginPass("Combine Ambient"))
                {
                    cmd.SetRenderTarget(combined);
                    cmd.DrawFullscreen(_combineAmbient, [hdr, ambient, ao], []);
                }
                hdr = combined;
                ambient = null;
                ao = null;
            }
            hdr = post.Run(cmd, PostEffectPoint.BeforeTonemap, hdr, null, PostEffectNormal);
            post.RunUber(cmd, hdr, PostEffectNormal);   // v2.6 : 最後の HDR から Bloom / Lens Flare の絵を作る
        }
        var ldrEffects   = post.HasActive(PostEffectPoint.AfterTonemap);
        var finalEffects = post.HasActive(PostEffectPoint.AfterAntiAliasing);
        ref readonly var uber = ref post.Uber;
        var useUber = post.Enabled && uber.Any;

        _tonemap ??= FullscreenShader.Load(ShaderPaths.PostProcess, "PSTonemap");
        // ライト無し (Unlit) は以前と同じ見た目になるよう、トーンマップを掛けない (色をそのまま出す)
        var unlit  = settings.LightingModel == LightingModel.Unlit;
        var method = unlit ? Tonemapper.None : settings.Tonemapper;

        // FXAA : トーンマップの結果 (ガンマを掛けた画面の色) を一度 RGBA8 に描き、FXAA でバックバッファへ
        //   トーンマップの後に掛ける : 明るさが画面の見た目と同じになり、縁の見つけ方が人の目に近い
        //   (HDR のまま掛けると、明るい所の小さな差を縁と見なしてしまう)
        var fxaa = UseFxaa(settings);
        if (fxaa) _ldr ??= RenderTexture.Create(RenderTextureFormat.RGBA8, name: "LDR (FXAA input)");
        // v2.5 : トーンマップの描き先。後に画面の色のエフェクトがあれば一時的な絵へ
        var tonemapTarget = fxaa ? _ldr! : (ldrEffects || finalEffects) ? post.AcquireTemporary(RenderTextureFormat.RGBA8) : output;
        var tonemapPass = cmd.BeginPass("Tonemap");   // v1.10 P2
        cmd.SetRenderTarget(tonemapTarget);
        // FXAA の時はアルファに明るさを書いてもらう (FXAA が 4 ピクセル分をまとめて読む)
        var exposure = unlit ? 1.0f : settings.Exposure;
        var luma     = fxaa || ldrEffects ? 1.0f : 0.0f;   // v2.5 : 画面の色のエフェクトもアルファの明るさを使える
        var coverage = IsDepthOnly(settings) ? 1.0f : 0.0f;   // v1.5 : Params[1].y = アルファに写った所の印 (g_Inputs[0].w = 深度)
        if (useUber)
        {
            // v2.5 : Uber (トーンマップ + Vignette / 色収差)。値は値の塊で渡す
            _tonemapUber ??= FullscreenShader.Load(ShaderPaths.PostProcess, "PSTonemapUber");
            var withAmbient = ambient != null && ao != null;
            _uberConstants[0] = new System.Numerics.Vector4(exposure, (float)method, settings.Gamma, luma);
            _uberConstants[1] = new System.Numerics.Vector4(withAmbient ? 1.0f : 0.0f, coverage, uber.ChromaticAberration, uber.VignetteIntensity);
            _uberConstants[2] = new System.Numerics.Vector4(uber.VignetteColor, uber.VignetteSmoothness);
            _uberConstants[3] = new System.Numerics.Vector4(uber.VignetteCenter.X, uber.VignetteCenter.Y, uber.VignetteRoundness, uber.VignetteRounded ? 1.0f : 0.0f);
            // v2.6 : Bloom (g_Inputs[1].x) / 汚れ (.y) / Lens Flare (.z)
            _uberConstants[4] = new System.Numerics.Vector4(uber.Bloom != null ? uber.BloomIntensity : 0.0f, uber.BloomTint.X, uber.BloomTint.Y, uber.BloomTint.Z);
            _uberConstants[5] = new System.Numerics.Vector4(uber.Bloom != null && uber.Dirt != null ? uber.DirtIntensity : 0.0f, uber.Flare != null ? uber.FlareIntensity : 0.0f, 0.0f, 0.0f);
            var none = PostEffectTextures.White;
            if (withAmbient) cmd.DrawFullscreenConstants(_tonemapUber, [hdr, ambient!, ao!, RenderTexture.SceneDepth, uber.Bloom ?? none, uber.Dirt ?? none, uber.Flare ?? none], _uberConstants);
            else             cmd.DrawFullscreenConstants(_tonemapUber, [hdr, hdr, hdr, RenderTexture.SceneDepth, uber.Bloom ?? none, uber.Dirt ?? none, uber.Flare ?? none], _uberConstants);
        }
        else if (ambient != null && ao != null)
        {
            cmd.DrawFullscreen(_tonemap, [hdr, ambient, ao, RenderTexture.SceneDepth], [exposure, (float)method, settings.Gamma, luma, 1.0f, coverage]);
        }
        else if (coverage > 0.0f)
        {
            cmd.DrawFullscreen(_tonemap, [hdr, hdr, hdr, RenderTexture.SceneDepth], [exposure, (float)method, settings.Gamma, luma, 0.0f, coverage]);
        }
        else
        {
            cmd.DrawFullscreen(_tonemap, [hdr], [exposure, (float)method, settings.Gamma, luma]);
        }
        tonemapPass.Dispose();

        // v2.5 : 画面の色のエフェクト (FXAA の前)。FXAA も最後のエフェクトも無ければ、最後のエフェクトが output へ描く
        var current = tonemapTarget;
        if (ldrEffects) current = post.Run(cmd, PostEffectPoint.AfterTonemap, current, fxaa || finalEffects ? null : output, PostEffectNormal);

        if (fxaa)
        {
            _fxaa ??= FullscreenShader.Load(ShaderPaths.AntiAliasing, "PSFxaa");
            var f = settings.Fxaa;
            var fxaaTarget = finalEffects ? post.AcquireTemporary(RenderTextureFormat.RGBA8) : output;
            using (cmd.BeginPass("FXAA"))   // v1.10 P2
            {
                cmd.SetRenderTarget(fxaaTarget);
                cmd.DrawFullscreen(_fxaa, [current], [Math.Clamp(f.Subpixel, 0.0f, 1.0f), f.EdgeThreshold, f.EdgeThresholdMin]);
            }
            current = fxaaTarget;
        }
        if (finalEffects) post.Run(cmd, PostEffectPoint.AfterAntiAliasing, current, output, PostEffectNormal);
        post.EndCamera();
    }

    /// <summary>v2.5 : ポストエフェクトに渡す法線 (Deferred の G-Buffer。Forward は null)</summary>
    protected virtual RenderTexture? PostEffectNormal => null;

    // ---------- GPU パーティクル (Forward / Deferred 共通の部品) ----------
    //   UpdateParticles : 不透明を描いた後 (シーンの深度で跳ね返るため)
    //   DrawParticles   : 半透明の後、トーンマップの前の HDR へ (光る物は 1 を超えた色でよい)
    //   描画先に深度は付けない (C++ のシェーダーがシーンの深度を読んで比べる。MSAA の時は解決した深度)
    //   v5.1 VX1 : VFX (VisualEffect) も同じ所で動かす。VFX が 1 つも無い時は何も足さない (今までのフレームと同じ)
    protected static void UpdateParticles(RenderCommandBuffer cmd, GraphicsSettings settings)
    {
        if (settings.Particles.Enabled)
        {
            using var pass = cmd.BeginPass("Particles Update");   // v1.10 P2
            cmd.UpdateParticles();
        }
        if (settings.Vfx.Enabled && settings.Vfx.Active)
        {
            using var pass = cmd.BeginPass("VFX Update");
            cmd.UpdateVfx();
        }
    }

    //   半分の解像度 (Particles.HalfResolution) : 縮小バッファ (RGBA16F) を 0 で消して描き、HDR へ乗算済みアルファで重ねる
    //     縮小バッファ : rgb = 乗算済みの色の合計 / a = 覆った割合。合成は 色 + HDR × (1 - a) で、HDR に直接描いた時と同じ式
    //     (以前は HDR に直接描くだけだった。画面を覆う大きな煙で、塗りつぶしと重ね描きが重かった)
    //   v5.1 VX1 : VFX も同じ描画先へ GPU パーティクルの後に描く (前後の並べ替えはそれぞれの中だけ)。VFX だけの時はパスの名前が "VFX"
    //   v8.3.2 : ambient (Forward + SSAO の環境光) を渡すと一緒に描画先にし、粒が覆った分だけ環境光を消す
    //     (消さないと、後ろの物の環境光が最後に足されて、煙などの上に透けて見える)
    protected void DrawParticles(RenderCommandBuffer cmd, RenderTexture hdr, GraphicsSettings settings, RenderTexture? ambient = null)
    {
        var particles = settings.Particles.Enabled;
        var vfx       = settings.Vfx.Enabled && settings.Vfx.Active;
        if (!particles && !vfx) return;
        using var pass = cmd.BeginPass(particles ? "Particles" : "VFX");   // v1.10 P2
        if (!settings.Particles.HalfResolution)
        {
            if (ambient != null) cmd.SetRenderTargets([hdr, ambient]);
            else                 cmd.SetRenderTarget(hdr);
            if (particles) cmd.DrawParticles();
            if (vfx) cmd.DrawVfx();
            if (vfx) DrawVfxDistortion(cmd, hdr, settings);
            return;
        }
        _particleTarget    ??= RenderTexture.Create(RenderTextureFormat.RGBA16F, 0.5f, name: "Particles (half res)");
        _particleComposite ??= FullscreenShader.Load(ShaderPaths.PostProcess, "PSParticleComposite");
        cmd.SetRenderTarget(_particleTarget);
        cmd.ClearColor(Vector4.Zero);
        if (particles) cmd.DrawParticles();
        if (vfx) cmd.DrawVfx();
        if (ambient != null) cmd.SetRenderTargets([hdr, ambient]);
        else                 cmd.SetRenderTarget(hdr);
        cmd.DrawFullscreen(_particleComposite, [_particleTarget], [], FullscreenBlend.Premultiplied);
        if (vfx) DrawVfxDistortion(cmd, hdr, settings);
    }

    //   v5.4 VX4 : 歪みの粒 (Blend = Distortion) : 粒を描いた後の HDR を写し、写しをずらして読んで HDR へ描く (いつも元の解像度)
    //     歪みの粒が無いフレームは何も足さない (写しのテクスチャも作らない)
    private RenderTexture? _distortionSource;
    private FullscreenShader? _distortionCopy;
    protected void DrawVfxDistortion(RenderCommandBuffer cmd, RenderTexture hdr, GraphicsSettings settings)
    {
        if (!settings.Vfx.DistortionActive) return;
        _distortionSource ??= RenderTexture.Create(RenderTextureFormat.RGBA16F, 1.0f, name: "VFX Distortion Source");
        _distortionCopy   ??= FullscreenShader.Load(ShaderPaths.PostProcess, "PSCopy");
        using var pass = cmd.BeginPass("VFX Distortion");
        cmd.SetRenderTarget(_distortionSource);
        cmd.DrawFullscreen(_distortionCopy, [hdr], []);
        cmd.SetRenderTarget(hdr);
        cmd.DrawVfxDistortion(_distortionSource);
    }

    // sRGB の色 → 線形 (シェーダーの toLinear と同じ近似)
    protected static Vector4 ToLinear(Vector3 srgb) =>
        new(MathF.Pow(srgb.X, 2.2f), MathF.Pow(srgb.Y, 2.2f), MathF.Pow(srgb.Z, 2.2f), 1.0f);
}

internal static class ShaderPaths
{
    public const string Scene       = "../Shader/hlslTemplate.shader";
    public const string PostProcess = "../Shader/postProcess.shader";
    public const string AntiAliasing = "../Shader/antiAliasing.shader";
    public const string Skybox       = "../Shader/skybox.shader";   // v1.4
}

// ==========================================================================
// フォワード : 物を描く時にライティングまで済ませる (HDR に描いてトーンマップ)
//   ライトが少ない / 半透明が多い場面向き。G-Buffer が要らないのでメモリと帯域が少ない
//   SSAO あり : ライトの光 (HDR) と環境光 (R11G11B10F) を分けて描き、深度から遮蔽を求めて
//               トーンマップが「ライトの光 + 環境光 × 遮蔽」にする (遮蔽が環境光にだけ掛かる。深度のプリパスも要らない)
//               (以前は全画面のパスで HDR に足してからトーンマップしていた。HDR の読み書きが 1 回減る)
//               半透明は環境光の RT を、覆った分だけ減らす (後ろの物の環境光が半透明の上に足されないように)
//   MSAA あり : HDR (と環境光) を MSAA にする。深度も C++ が同じサンプル数にする。
//               遮蔽 / トーンマップは C++ が 1 サンプルへ解決した物を読む
// ==========================================================================
public sealed class ForwardRenderPipeline : RenderPipeline
{
    private RenderTexture? _hdr;
    private RenderTexture? _ambient;   // SSAO の時だけ作る
    private Vector3 _background;
    private int _samples;

    public override string Name => "Forward";

    protected override int MsaaSamples(GraphicsSettings settings) => ClampMsaaSamples(settings);

    protected internal override void Initialize(GraphicsSettings settings)
    {
        CreateTargets(settings);
    }

    private void CreateTargets(GraphicsSettings settings)
    {
        _hdr?.Dispose();
        _ambient?.Dispose();
        _ambient    = null;
        _background = settings.BackgroundColor;
        _samples    = MsaaSamples(settings);
        // 背景の色を最適化クリア値にしておく (毎フレームその色で消すので速い)
        _hdr = RenderTexture.Create(RenderTextureFormat.RGBA16F, 1.0f, ToLinear(_background), _samples, "HDR (Forward)");
    }

    protected internal override void Render(RenderCommandBuffer cmd, GraphicsSettings settings)
    {
        if (settings.BackgroundColor != _background || MsaaSamples(settings) != _samples) CreateTargets(settings);
        var hdr = _hdr!;
        Shadows.Render(cmd, settings);   // シャドーマップ (影を使う時だけ)
        RenderTexture? ao = null;

        if (UseSsao(settings))
        {
            // 背景は環境光 0 (黒) で消す。足すのは環境光の分だけなので背景の色は変わらない
            // (同時に描くので、HDR と同じサンプル数にする)
            _ambient ??= RenderTexture.Create(RenderTextureFormat.R11G11B10F, 1.0f, default, _samples, "Ambient (Forward SSAO)");
            using (cmd.BeginPass("Clear + Sky"))   // v1.10 P2 : 描画パスの区切り
            {
                cmd.SetRenderTarget(_ambient);
                cmd.ClearColor(Vector4.Zero);
                cmd.SetRenderTarget(hdr);
                cmd.ClearColor(IsDepthOnly(settings) ? Vector4.Zero : hdr.ClearColor);   // v1.5 : DepthOnly は透明 (0) で消す
                Sky.Draw(cmd, settings);   // v1.4 : 空 (物はこの上に描く。遮蔽は掛からない)
                cmd.SetRenderTarget(hdr, RenderTexture.SceneDepth);
                cmd.ClearDepth();
            }
            using (cmd.BeginPass("Opaque"))
            {
                cmd.SetRenderTargets([hdr, _ambient], RenderTexture.SceneDepth);
                cmd.DrawScene(ScenePass.ForwardSplitAmbient, RenderQueue.Opaque);
                cmd.DrawCustom(RenderQueue.Opaque);   // 自分のシェーダー (SH2。環境光も 1 枚目に入る = 遮蔽を掛けない。環境光の RT は 0 にして、後ろの物が透けないようにする)
            }
            UpdateParticles(cmd, settings);   // GPU パーティクルを動かす (不透明の深度で跳ね返る)

            ao = Ssao.Render(cmd, settings.Ssao, normal: null);   // 法線は深度から作る
            RunPostEffects(cmd, PostEffectPoint.AfterOpaque, hdr);   // v2.8 : SSR など (ライトの光の HDR に重ねる。環境光は別の RT のまま)

            // 半透明 (遮蔽は掛けない)。環境光の RT も一緒に描画先にして、覆った分だけ減らす
            using (cmd.BeginPass("Transparent"))
            {
                cmd.SetRenderTargets([hdr, _ambient], RenderTexture.SceneDepth);
                cmd.DrawScene(ScenePass.ForwardSplitAmbient, RenderQueue.Transparent);
                cmd.DrawCustom(RenderQueue.Transparent);   // SH2
                cmd.DrawCustom(RenderQueue.Transparent, readDepth: true);   // SH3 : 深度を読む物 (雲)。深度を描画先から外して読む
            }
            DrawParticles(cmd, hdr, settings, _ambient);   // 粒には遮蔽を掛けない。環境光の RT は、覆った分だけ減らす (v8.3.2)
            Tonemap(cmd, hdr, settings, ao, _ambient);
            return;
        }

        using (cmd.BeginPass("Clear + Sky"))   // v1.10 P2 : 描画パスの区切り
        {
            cmd.SetRenderTarget(hdr);
            cmd.ClearColor(IsDepthOnly(settings) ? Vector4.Zero : hdr.ClearColor);   // v1.5 : DepthOnly は透明 (0) で消す
            Sky.Draw(cmd, settings);   // v1.4 : 空 (物はこの上に描く)
        }
        using (cmd.BeginPass("Opaque"))
        {
            cmd.SetRenderTarget(hdr, RenderTexture.SceneDepth);
            cmd.ClearDepth();
            cmd.DrawScene(ScenePass.Forward, RenderQueue.Opaque);
            cmd.DrawCustom(RenderQueue.Opaque);   // 自分のシェーダー (SH2)
        }
        UpdateParticles(cmd, settings);   // GPU パーティクルを動かす (C++ が深度を付け直すので、続けて半透明を描ける)
        // v2.8 : SSR など (不透明の後、半透明の前)。描画先が替わるので、半透明の前に HDR と深度を付け直す
        if (PostEffects.HasActive(PostEffectPoint.AfterOpaque))
        {
            RunPostEffects(cmd, PostEffectPoint.AfterOpaque, hdr);
            cmd.SetRenderTarget(hdr, RenderTexture.SceneDepth);
        }

        // 半透明
        using (cmd.BeginPass("Transparent"))
        {
            cmd.DrawScene(ScenePass.Forward, RenderQueue.Transparent);
            cmd.DrawCustom(RenderQueue.Transparent);   // SH2 (遠い順)
            cmd.DrawCustom(RenderQueue.Transparent, readDepth: true);   // SH3 : 深度を読む物 (雲)
        }
        DrawParticles(cmd, hdr, settings);

        Tonemap(cmd, hdr, settings);
    }

    public override void Dispose()
    {
        _hdr?.Dispose();
        _ambient?.Dispose();
        _hdr = _ambient = null;
        base.Dispose();
    }
}

// ==========================================================================
// ディファード : 先に G-Buffer (アルベド / 法線 / 金属・粗さ) と深度だけを描き、
//               ライティングは全画面で 1 ピクセル 1 回だけ行う
//   ライトが多い / 重なりが多い場面ほど得 (隠れた面のライティングをしない)。
//   半透明は G-Buffer に書けないので、ライティングの後にフォワードで重ねる
//   G-Buffer : RT0 RGBA8_SRGB アルベド / RT1 RGBA16F 法線 / RT2 RGBA8 金属・粗さ (1280x720 で約 14MB)
//   SSAO あり : G-Buffer の法線と深度から遮蔽を求め、ライティングが環境光に掛ける
//   MSAA は使わず、代わりに FXAA を掛ける (G-Buffer を MSAA にすると 4x で約 56MB・帯域 4 倍で、
//   ライティングも縁のサンプルごとに行う必要がある。RenderPipeline.UseFxaa)
// ==========================================================================
public sealed class DeferredRenderPipeline : RenderPipeline
{
    private RenderTexture? _albedo;
    private RenderTexture? _normal;
    private RenderTexture? _material;
    private RenderTexture? _hdr;
    private FullscreenShader? _lighting;

    public override string Name => "Deferred";

    protected override RenderTexture? PostEffectNormal => _normal;   // v2.5

    protected internal override void Initialize(GraphicsSettings settings)
    {
        _albedo   = RenderTexture.Create(RenderTextureFormat.RGBA8_SRGB, name: "GBuffer Albedo");
        _normal   = RenderTexture.Create(RenderTextureFormat.RGBA16F, name: "GBuffer Normal");
        _material = RenderTexture.Create(RenderTextureFormat.RGBA8, name: "GBuffer Material");
        _hdr      = RenderTexture.Create(RenderTextureFormat.RGBA16F, name: "HDR (Deferred)");
        _lighting = FullscreenShader.Load(ShaderPaths.Scene, "PSDeferredLighting");
    }

    protected internal override void Render(RenderCommandBuffer cmd, GraphicsSettings settings)
    {
        var hdr = _hdr!;

        // 1. G-Buffer (不透明だけ)。消すのは深度だけでよい (何も描かれていない所はライティングが深度で見分ける)
        Shadows.Render(cmd, settings);   // シャドーマップ (影はライティングの全画面パスが読む)
        using (cmd.BeginPass("GBuffer"))   // v1.10 P2 : 描画パスの区切り
        {
            cmd.SetRenderTargets([_albedo!, _normal!, _material!], RenderTexture.SceneDepth);
            cmd.ClearDepth();
            cmd.DrawScene(ScenePass.GBuffer, RenderQueue.Opaque);
        }
        UpdateParticles(cmd, settings);   // GPU パーティクルを動かす (G-Buffer の深度で跳ね返る)

        // 2. SSAO (G-Buffer の法線を使う)。使わない時は入力を渡さない (シェーダーは白 = 遮蔽なし を読む)
        var ao = UseSsao(settings) ? Ssao.Render(cmd, settings.Ssao, _normal) : null;

        // 3. ライティング (全画面。背景もここで塗る)
        var background = ToLinear(settings.BackgroundColor);
        var lightingPass = cmd.BeginPass("Deferred Lighting");   // v1.10 P2
        cmd.SetRenderTarget(hdr);
        // v1.4 : 空を先に描き、ライティングは背景 (何も描かれていない所) に触らない (Params[0].w = 1)
        // v1.5 : DepthOnly は透明 (0) で消して、背景に触らない (前のカメラの絵が見える)
        if (IsDepthOnly(settings)) cmd.ClearColor(Vector4.Zero);
        var sky = Sky.Draw(cmd, settings) || IsDepthOnly(settings) ? 1.0f : 0.0f;
        if (ao != null)
        {
            cmd.DrawFullscreen(_lighting!, [_albedo!, _normal!, _material!, RenderTexture.SceneDepth, ao], [background.X, background.Y, background.Z, sky]);
        }
        else
        {
            cmd.DrawFullscreen(_lighting!, [_albedo!, _normal!, _material!, RenderTexture.SceneDepth], [background.X, background.Y, background.Z, sky]);
        }
        lightingPass.Dispose();

        // v2.8 : SSR など (ライティングの後、半透明の前)。G-Buffer の法線 / 金属・粗さを使う
        PostEffects.MaterialTexture = _material;
        RunPostEffects(cmd, PostEffectPoint.AfterOpaque, hdr, _normal);

        // 4. 半透明はフォワードで重ねる (深度は G-Buffer のものを使う)
        //    自分のシェーダー (SH2) は G-Buffer に書かないので、ライティングの後にフォワードで描く (不透明 → 半透明)
        using (cmd.BeginPass("Forward (custom + transparent)"))   // v1.10 P2
        {
            cmd.SetRenderTarget(hdr, RenderTexture.SceneDepth);
            cmd.DrawCustom(RenderQueue.Opaque);
            cmd.DrawScene(ScenePass.Forward, RenderQueue.Transparent);
            cmd.DrawCustom(RenderQueue.Transparent);
            cmd.DrawCustom(RenderQueue.Transparent, readDepth: true);   // SH3
        }
        DrawParticles(cmd, hdr, settings);

        Tonemap(cmd, hdr, settings, ao);
    }

    public override void Dispose()
    {
        _albedo?.Dispose();
        _normal?.Dispose();
        _material?.Dispose();
        _hdr?.Dispose();
        _albedo = _normal = _material = _hdr = null;
        base.Dispose();
    }
}
