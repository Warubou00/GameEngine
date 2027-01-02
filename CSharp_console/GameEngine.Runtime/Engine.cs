using System.Diagnostics;
using System.Numerics;
using GameEngine.Native;
using GameEngine.Rendering;

namespace GameEngine;

// ==========================================================================
// エンジンの起動設定
// ==========================================================================
public sealed class EngineSettings
{
    public string Title  { get; init; } = EngineInfo.Name;   // 以前は "GameEngine"
    public int    Width  { get; init; } = 1280;   // 描画領域 (クライアント領域) の大きさ
    public int    Height { get; init; } = 720;
    public bool   VSync  { get; init; } = false;  // false : 対応環境ではテアリングを許可して上限なしで描く
    // 相対パス (モデル / シェーダー / キャッシュ) の起点。null なら実行ファイルのフォルダ (ED3 : エディターは見本の出力フォルダを使う)
    public string? WorkingDirectory { get; init; }
    // v2.2 : false なら窓を隠したまま作り、最初のフレームを描いた後に出す (エディターのスプラッシュ画面。読み込み中に白い窓を見せない)
    //   以前はいつもすぐ出していた (読み込みの間、何も描かれない白い窓が出ていた)
    public bool   ShowWindow { get; init; } = true;
}

// シーンのカメラの代わりに使うカメラ (エディターのカメラ。ED3)
public struct CameraOverride
{
    public Vector3    Position;
    public Quaternion Rotation;
    public float      FieldOfView;   // 縦の視野角 (度)
    public float      NearClip;
    public float      FarClip;
}

// ==========================================================================
// 描画の設定 (プロファイラー (F1) のチェックボックスでも切り替えられる)
// ==========================================================================
public enum LightingModel : uint
{
    Unlit   = 0,   // ライト無し (テクスチャの色そのまま。以前の見た目)
    Lambert = 1,   // 拡散反射だけ
    PBR     = 2,   // 物理ベース (GGX / 金属・粗さ)
}

public enum Tonemapper : uint
{
    None     = 0,   // 1 を超えた所は白く飛ぶ
    Reinhard = 1,
    ACES     = 2,   // 映画の色 (明るい所をなだらかに丸める)
    Neutral  = 3,   // v7.2 : 色相と彩度を保つ (Khronos PBR Neutral。アニメ調 / 製品の色。明るい所だけ丸める)
}

public sealed class GraphicsSettings
{
    private bool _indirectDraw = true;
    private bool _instancing   = true;
    private bool _gpuCulling   = true;
    private bool _occlusion    = true;
    private bool _clusterCulling = true;   // v7.8 ST5

    // 描画パイプライン : 切り替えは次のフレームの始めに行う (C++ の準備ができる前に設定してもよいように)
    private RenderPipeline? _pipeline;
    private RenderPipeline? _pendingPipeline = new ForwardRenderPipeline();
    private LightingModel   _lightingModel   = LightingModel.PBR;
    private Vector3         _ambient         = new(0.25f, 0.27f, 0.30f);
    private bool            _lightingDirty   = true;
    private bool            _infoDirty       = true;

    internal GraphicsSettings()
    {
    }

    // ---------- 描画パイプライン / ライティング ----------

    // 1 フレームの描き方 (Forward / Deferred / 自作)。前のパイプラインは Dispose される
    public RenderPipeline Pipeline
    {
        get => _pendingPipeline ?? _pipeline!;
        set => _pendingPipeline = value ?? throw new ArgumentNullException(nameof(value));
    }

    public LightingModel LightingModel
    {
        get => _lightingModel;
        set { _lightingModel = value; _lightingDirty = true; }
    }

    // 環境光 (空の明るさ。線形)
    public Vector3 AmbientColor
    {
        get => _ambient;
        set { _ambient = value; _lightingDirty = true; }
    }

    // ---------- 複数のカメラ (v1.5) ----------
    //   メインのカメラ (Depth が一番小さい) の値は、このクラスの値 (Exposure / Ssao など) そのもの
    //   2 台目からは、描く間だけ、そのカメラの値に入れ替える (パイプラインはカメラごとに 1 つ。メインは Pipeline)

    /// <summary>このフレームに描くカメラの数 (シーンにカメラが無ければ 1 = 前のカメラのまま)</summary>
    public int CameraCount => Math.Max(1, RenderCameras.Count);

    /// <summary>今描いているカメラの消し方 (パイプラインが見る。DepthOnly なら背景を描かず、透明のまま前のカメラに重ねる)</summary>
    public CameraClearFlags ClearFlags { get; internal set; } = CameraClearFlags.Skybox;

    /// <summary>今描いているカメラの描き込み先 (トーンマップ / FXAA の行き先。画面全体のカメラならバックバッファ)</summary>
    public RenderTexture CameraTarget { get; internal set; } = RenderTexture.BackBuffer;

    /// <summary>今描いているカメラの番号 (0 = メイン)</summary>
    public int CurrentCamera { get; private set; }

    /// <summary>カメラ i の画面の範囲 (ピクセル。左上が原点。Viewport Rect は左下が原点)</summary>
    public (int X, int Y, int Width, int Height) GetCameraViewport(int index)
    {
        var rect = index >= 0 && index < RenderCameras.Count ? CameraSystem.ClampRect(RenderCameras[index].ViewportRect) : new Vector4(0, 0, 1, 1);
        var (w, h) = ScreenSize;
        var x0 = (int)MathF.Round(rect.X * w);
        var x1 = (int)MathF.Round((rect.X + rect.Z) * w);
        var y0 = (int)MathF.Round((1.0f - rect.Y - rect.W) * h);
        var y1 = (int)MathF.Round((1.0f - rect.Y) * h);
        return (x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
    }

    /// <summary>カメラ i の描き方の値 (Volume を混ぜた後。確認用)</summary>
    public Camera GetCameraSettings(int index) => index >= 0 && index < RenderCameras.Count ? RenderCameras[index] : new Camera();

    /// <summary>カメラ i のパイプライン (0 = Pipeline。2 台目からはカメラの RenderPath で作った物。まだ描いていなければ null)</summary>
    public RenderPipeline? GetCameraPipeline(int index) => index == 0 ? _pipeline : index > 0 && index < _cameraPipelines.Length ? _cameraPipelines[index] : null;

    /// <summary>最後のフレームで、自分の絵に描いてから画面の範囲に重ねたカメラの数 (範囲が一部 / DepthOnly)</summary>
    public int CompositedCameras { get; private set; }

    internal readonly List<Camera> RenderCameras = new();   // このフレームのカメラ (Volume を混ぜた値。RenderSettingsSystem が入れる)
    // v2.5 : カメラごとに効くポストプロセスのプロファイル (カメラの物 + Volume。RenderSettingsSystem が入れる)
    internal readonly PostProcessLayers[] CameraPostLayers = Enumerable.Range(0, NativeMethods.MaxCameras).Select(_ => new PostProcessLayers()).ToArray();

    /// <summary>
    /// v2.5 : ポストエフェクトを掛けるか (全部のカメラ。エディターのシーンビューの「Post Effects」)。
    /// カメラごとには Camera.PostProcessing、値はカメラ / Volume のプロファイル
    /// </summary>
    public bool PostEffectsEnabled { get; set; } = true;
    internal (int Width, int Height) ScreenSize { get; set; }
    private readonly RenderPipeline?[] _cameraPipelines = new RenderPipeline?[NativeMethods.MaxCameras];   // 2 台目から
    private readonly RenderTexture?[]  _cameraTargets   = new RenderTexture?[NativeMethods.MaxCameras];   // 範囲が一部 / DepthOnly のカメラの絵
    private FullscreenShader? _composite;
    private int _shownCameraCount = 1;

    public float      Exposure        { get; set; } = 1.0f;     // HDR の明るさの倍率
    public Tonemapper Tonemapper      { get; set; } = Tonemapper.ACES;
    public float      Gamma           { get; set; } = 2.2f;
    // ---------- v2.7 : カメラの行列 (Motion Blur などが前のフレームと比べる) ----------
    private readonly Matrix4x4[] _viewProjection     = new Matrix4x4[NativeMethods.MaxCameras];
    private readonly Matrix4x4[] _previousViewProj   = new Matrix4x4[NativeMethods.MaxCameras];
    private readonly Vector3[]   _cameraPositions    = new Vector3[NativeMethods.MaxCameras];
    private readonly bool[]      _hasCameraHistory   = new bool[NativeMethods.MaxCameras];
    private int  _matrixCount;
    private bool _resetCameraHistory;

    /// <summary>v2.7 : カメラが一度に動いた距離がこれを超えたら、前のフレームの行列を捨てる (瞬間移動で Motion Blur が掛からないように)</summary>
    public float CameraCutDistance { get; set; } = 50.0f;

    /// <summary>v2.7 : エディターのカメラで見ている時も Motion Blur を掛けるか (既定 false : シーンビューを動かすと見づらいので)</summary>
    public bool MotionBlurInSceneView { get; set; }

    /// <summary>v2.7 : 次のフレームは前のフレームの行列を使わない (シーンを切り替えた / カメラを動かした時。Motion Blur が一瞬掛からない)</summary>
    public void ResetCameraHistory() => _resetCameraHistory = true;

    internal void UpdateCameraMatrices(ReadOnlySpan<Matrix4x4> viewProjections, ReadOnlySpan<Vector3> positions, int count)
    {
        count = Math.Min(count, _viewProjection.Length);
        for (int i = 0; i < count; i++)
        {
            var cut = _resetCameraHistory || !_hasCameraHistory[i] || Vector3.Distance(positions[i], _cameraPositions[i]) > CameraCutDistance;
            _previousViewProj[i] = cut ? viewProjections[i] : _viewProjection[i];
            _viewProjection[i]   = viewProjections[i];
            _cameraPositions[i]  = positions[i];
            _hasCameraHistory[i] = true;
        }
        for (int i = count; i < _hasCameraHistory.Length; i++) _hasCameraHistory[i] = false;
        _matrixCount = count;
        _resetCameraHistory = false;
    }

    /// <summary>
    /// v7.8 ST5 (確認用) : 今の影のカスケードの錐台。段ごとに 6 面 (内側が正 : dot(n, p) + w &gt;= 0)、そのあと全段を囲む箱の 6 面。
    /// 戻り値 = 段の数 (planes が足りなければ何も写さない)
    /// </summary>
    public unsafe int GetShadowCascadePlanes(Span<Vector4> planes)
    {
        fixed (Vector4* p = planes) return (int)NativeMethods.Renderer_GetShadowCascadePlanes((float*)p, (uint)planes.Length);
    }

    /// <summary>
    /// v2.7 : カメラ index の今と前のフレームのビュー × 投影 (左手系、行ベクトル : clip = Vector4.Transform(world, m))。無ければ false
    /// </summary>
    public bool TryGetCameraMatrices(int index, out Matrix4x4 viewProjection, out Matrix4x4 previousViewProjection)
    {
        if (index < 0 || index >= _matrixCount) { viewProjection = previousViewProjection = Matrix4x4.Identity; return false; }
        viewProjection = _viewProjection[index];
        previousViewProjection = _previousViewProj[index];
        return true;
    }

    /// <summary>v2.7 : カメラ index の位置 (TryGetCameraMatrices と同じフレーム)</summary>
    public Vector3 GetCameraPosition(int index) => index >= 0 && index < _matrixCount ? _cameraPositions[index] : Vector3.Zero;

    /// <summary>v7.10 : 今のエンジンの描画の設定 (Engine を作ると入る。スクリプトから光線を作る時など)</summary>
    public static GraphicsSettings? Current { get; internal set; }

    /// <summary>
    /// v7.10 : マウスの下を通る、カメラ index の光線 (Input.MousePosition から。エディターの Game ビューのずれも引く)。
    /// マウスが描く範囲の外 / カメラがまだ無ければ false
    /// </summary>
    public bool MouseRay(out Vector3 origin, out Vector3 direction, int camera = 0)
    {
        var pixel = Input.MousePosition - (GameEngine.UI.Manager?.ViewportOffset ?? Vector2.Zero);
        var (w, h) = ScreenSize;
        if (pixel.X < 0 || pixel.Y < 0 || pixel.X >= w || pixel.Y >= h) { origin = direction = Vector3.Zero; return false; }
        return ScreenPointToRay(pixel, out origin, out direction, camera);
    }

    /// <summary>
    /// v7.10 : 描く範囲のピクセル (左上が 0,0。エディターの Game ビューでは Input.MousePosition から UI.Manager.ViewportOffset を引いた物) を通る、カメラ index の光線 (前のフレームの行列)。
    /// origin は近い面の上、direction は長さ 1。カメラがまだ無ければ false。正射影でも使える
    /// </summary>
    public bool ScreenPointToRay(Vector2 pixel, out Vector3 origin, out Vector3 direction, int camera = 0)
    {
        origin = direction = Vector3.Zero;
        var (w, h) = ScreenSize;
        if (w <= 0 || h <= 0 || !TryGetCameraMatrices(camera, out var viewProjection, out _) || !Matrix4x4.Invert(viewProjection, out var inverse)) return false;
        var x = pixel.X / w * 2.0f - 1.0f;
        var y = 1.0f - pixel.Y / h * 2.0f;
        var a = Vector4.Transform(new Vector4(x, y, 0.0f, 1.0f), inverse);
        var b = Vector4.Transform(new Vector4(x, y, 1.0f, 1.0f), inverse);
        if (MathF.Abs(a.W) < 1e-12f || MathF.Abs(b.W) < 1e-12f) return false;
        var pa = new Vector3(a.X, a.Y, a.Z) / a.W;
        var pb = new Vector3(b.X, b.Y, b.Z) / b.W;
        // 深度の向き (逆 Z か) に関係なく、カメラに近い方を始まりにする
        var eye = GetCameraPosition(camera);
        if (Vector3.DistanceSquared(pa, eye) > Vector3.DistanceSquared(pb, eye)) (pa, pb) = (pb, pa);
        var d = pb - pa;
        if (d.LengthSquared() < 1e-20f) return false;
        origin = pa;
        direction = Vector3.Normalize(d);
        return true;
    }

    /// <summary>
    /// v2.6 : メインの平行光源 (影を落とす物、無ければ最初の物) の光の進む向き / 色 × 強さ (線形)。LightSystem が入れる。
    /// 平行光源が無ければ HasMainLight = false (God Ray など太陽を使うポストエフェクトが見る)
    /// </summary>
    public bool    HasMainLight       { get; internal set; }
    public Vector3 MainLightDirection { get; internal set; } = new(0, -1, 0);
    public Vector3 MainLightColor     { get; internal set; }
    public Vector3    BackgroundColor { get; set; } = new(0.1f, 0.2f, 0.4f);   // 何も無い所の色 (sRGB。以前のクリア色)。Skybox を切った時
    public SkyboxSettings Skybox { get; } = new();   // v1.4 : 空 (既定で出す。画像が無ければエンジンの既定の空)

    // SSAO (環境光の遮蔽。Forward / Deferred の両方で使える。Unlit では使わない)
    public SsaoSettings Ssao { get; } = new();
    private int _shownSsaoState = -1;

    // 影 (CastShadows の付いた最初の DirectionalLight。Forward / Deferred の両方。Unlit では使わない)
    public ShadowSettings Shadows { get; } = new();
    // GPU パーティクル (ParticleEmitter。Forward / Deferred の両方。容量 / ソート / 衝突)
    public ParticleSettings Particles { get; } = new();
    // v5.1 VX1 : VFX (VisualEffect) の設定と計測値
    public VfxSettings Vfx { get; } = new();
    // 影を落とすライトの番号 (LightSystem が決める。-1 なら影を落とすライトが無い)
    public int ShadowLightIndex { get; internal set; } = -1;
    // v2.2 : 点光源 / スポットライト (クラスター / 影)
    public LocalLightSettings LocalLights { get; } = new();
    // v2.2 : 点光源 / スポットライトの影に使う枚数 (LightSystem が決める。ShadowPass が描く)
    public int LocalShadowSlices { get; internal set; }
    private uint _sentLightingFlags = uint.MaxValue;
    private int _shownShadowState = -1;

    // アンチエイリアス (FXAA = ポストエフェクト / MSAA = 固定機能。Deferred では MSAA の代わりに FXAA)
    public AntiAliasing AntiAliasing { get; set; } = AntiAliasing.Fxaa;
    public FxaaSettings Fxaa { get; } = new();
    // GPU が MSAA で使えるサンプル数の上限 (1 なら MSAA は使えない。C++ の準備ができた後に分かる)
    public int MaxMsaaSamples { get; private set; } = 1;
    private bool _maxSamplesQueried;
    private string _shownAntiAliasing = "";

    // フレームの始め : パイプラインの切り替えとライティングの設定を C++ へ (変わった時だけ)
    internal void BeginFrame()
    {
        if (!_maxSamplesQueried)
        {
            MaxMsaaSamples     = (int)Math.Max(1u, NativeMethods.Renderer_GetMaxSampleCount());
            _maxSamplesQueried = true;
        }
        if (_pendingPipeline != null)
        {
            _pipeline?.Dispose();
            _pipeline = _pendingPipeline;
            _pendingPipeline = null;
            _pipeline.Initialize(this);
            _infoDirty = true;
        }
        var lightingFlags = LocalLights.Clustered ? 1u : 0u;   // v2.2 : クラスター
        if (_lightingDirty || lightingFlags != _sentLightingFlags)
        {
            var settings = new NativeMethods.LightingSettings { Model = (uint)_lightingModel, Ambient = _ambient, Flags = lightingFlags };
            NativeMethods.Renderer_SetLightingSettings(ref settings);
            _sentLightingFlags = lightingFlags;
            _lightingDirty = false;
            _infoDirty     = true;
        }
        // SSAO の ON / OFF も表示する (変わった時だけ文字列を作る)
        var ssaoState = !Ssao.Enabled ? 0 : Ssao.ShowOnly ? 2 : 1;
        var shadowState = Shadows.Enabled && ShadowLightIndex >= 0 && _lightingModel != LightingModel.Unlit ? Shadows.Resolution * 8 + Shadows.CascadeCount : 0;
        var antiAliasing = _pipeline!.AntiAliasingName(this);   // 定数の文字列 (毎フレーム作らない)
        if (_infoDirty || ssaoState != _shownSsaoState || antiAliasing != _shownAntiAliasing || shadowState != _shownShadowState || CameraCount != _shownCameraCount)
        {
            var ssao   = ssaoState switch { 0 => "", 1 => " / SSAO", _ => " / SSAO (AO only)" };
            var shadow = shadowState > 0 ? $" / Shadows {Shadows.Resolution} x{Shadows.CascadeCount}" : "";
            var count  = CameraCount > 1 ? $" / {CameraCount} cameras" : "";   // v1.5
            NativeMethods.Renderer_SetProfilerInfo("Render pipeline", $"{_pipeline!.Name} / {_lightingModel}{ssao}{shadow} / {antiAliasing}{count}");
            _shownCameraCount  = CameraCount;
            _infoDirty         = false;
            _shownSsaoState    = ssaoState;
            _shownAntiAliasing = antiAliasing;
            _shownShadowState  = shadowState;
        }
    }

    // ---------- エディター (ED3) : シーンを描く大きさ / UI ----------

    /// <summary>シーンを描いたテクスチャ (RenderSize を決めた時。UI の Texture に入れるとシーンビューになる)</summary>
    public const uint ViewTexture = 0xFFFFFFF0u;

    /// <summary>シーンを描く大きさ (0 x 0 = 画面と同じ。以前と同じ)。決めると、シーンは ViewTexture に描かれ、画面には UI だけ</summary>
    public (int Width, int Height) RenderSize { get; private set; }

    public void SetRenderSize(int width, int height)
    {
        width  = Math.Max(0, width);
        height = Math.Max(0, height);
        if (width == 0 || height == 0) width = height = 0;
        if ((width, height) == RenderSize) return;
        if (NativeMethods.Renderer_SetRenderSize((uint)width, (uint)height)) RenderSize = (width, height);
    }

    /// <summary>UI の描画 (毎フレーム呼ぶ。空なら消える)。描くのはこのフレームの一番最後</summary>
    public unsafe void SubmitUI(ReadOnlySpan<UIVertex> vertices, ReadOnlySpan<ushort> indices, ReadOnlySpan<UIDrawCommand> commands)
    {
        fixed (UIVertex* v = vertices)
        fixed (ushort* i = indices)
        fixed (UIDrawCommand* c = commands)
        {
            NativeMethods.Renderer_SetUIDrawData(v, (uint)vertices.Length, i, (uint)indices.Length, c, (uint)commands.Length);
        }
    }

    /// <summary>UI のテクスチャ (RGBA8。フォントなど)。戻り値は UIDrawCommand.Texture に入れる番号 (失敗時 0xFFFFFFFF)</summary>
    public unsafe uint CreateUITexture(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (rgba.Length < width * height * 4) throw new ArgumentException("rgba is too small.");
        fixed (byte* p = rgba) return NativeMethods.Renderer_CreateUITexture((uint)width, (uint)height, p);
    }

    /// <summary>
    /// UI のテクスチャを返す (v2.3)。番号はすぐ使えなくなる (このフレームの UI がまだ描く分は描ける)。
    /// 実体は GPU が使い終わってから解放する (GPU を待たない)。戻り値 = 知っている番号だったか
    /// </summary>
    public bool ReleaseUITexture(uint texture) => texture != 0xFFFFFFFFu && NativeMethods.Renderer_ReleaseUITexture(texture);

    /// <summary>シェーダーを読み直す (ED5。GPU を待ってからコンパイルし直す。失敗したシェーダーは前の物のまま)。戻り値 = 全部成功したか</summary>
    public bool ReloadShaders() => NativeMethods.Renderer_ReloadShaders();

    /// <summary>GPU のメガバッファで使っている頂点 / インデックスの量 (byte。解放した分は除く。ED5)</summary>
    public long MeshBytesUsed => (long)NativeMethods.Renderer_GetMeshBytesUsed();

    /// <summary>C++ に読み込んであるモデルの数 (ED5)</summary>
    public int LoadedModelCount => (int)NativeMethods.Renderer_GetLoadedModelCount();

    /// <summary>C++ のプロファイラー (F1) を出すか</summary>
    /// <summary>最後のフレームで自分のシェーダー (SH2) で描いた物の数 (確認用)</summary>
    public int CustomDrawCount => (int)NativeMethods.Renderer_GetCustomDrawCount();

    /// <summary>v7.3 (TS4) : 最後のフレームで描いた輪郭線 (@outline) の数 (確認用。太さ 0 / 画面の外の物は数えない)</summary>
    public int CustomOutlineCount => (int)NativeMethods.Renderer_GetCustomOutlineCount();

    public bool ProfilerVisible
    {
        get => NativeMethods.Renderer_IsProfilerVisible();
        set => NativeMethods.Renderer_SetProfilerVisible(value);
    }

    /// <summary>
    /// シーンのカメラの代わりに使うカメラ (エディターのカメラ。null ならシーンの最初の Camera)
    /// </summary>
    public CameraOverride? CameraOverride { get; set; }

    internal void RenderFrame(RenderCommandBuffer commands)
    {
        commands.Clear();
        Live2DRuntime.Submit(commands, this);   // v7.9 L2D2 : Live2D のモデルを自分のテクスチャへ (カメラの板 / UI が読む)
        renderCameras(commands);
        foreach (var preview in _previews)
        {
            using var pass = commands.BeginPass("Preview");   // v1.10 P2 : 描画パスの区切り
            preview.Submit(commands);   // AN5 : プレビューの窓 (シーンの後、UI の前)
        }
        commands.Submit();
        // AN5 : 窓を閉じた / 大きさを変えたレンダーターゲットは、このフレームを描いた後で消す
        //       (以前はその場で消していたので、同じフレームの UI がもう消えたテクスチャを読み、GPU が止まった (デバイスの削除))
        foreach (var texture in _retiredTextures) texture.Dispose();
        _retiredTextures.Clear();
    }

    // v1.5 : カメラを Depth の順に描く (以前はパイプラインを 1 回だけ描いた)
    //   画面全体で背景を消すカメラ : バックバッファへ直接 (1 台だけの時は以前と同じ)
    //   範囲が一部 / DepthOnly のカメラ : 自分の絵 (RGBA8。画面と同じ大きさ) に描いてから、範囲に重ねる
    //     (DepthOnly は透明の所 (何も写っていない所) が前のカメラの絵のまま)
    // v1.10 P2 : カメラごとの描画パスの名前 (毎フレーム文字列を作らない)
    private static readonly string[] CameraPassNames = Enumerable.Range(0, 16).Select(i => $"Camera {i}").ToArray();

    private void renderCameras(RenderCommandBuffer cmd)
    {
        var count = Math.Min(CameraCount, NativeMethods.MaxCameras);
        var main  = RenderCameras.Count > 0 ? RenderCameras[0] : new Camera();
        var mainClear = RenderCameras.Count > 0 ? main.ClearFlags : CameraClearFlags.Skybox;

        // 使わなくなったカメラのパイプライン / 絵を片付ける
        for (int i = count; i < _cameraPipelines.Length; i++)
        {
            _cameraPipelines[i]?.Dispose();
            _cameraPipelines[i] = null;
        }
        for (int i = count; i < _cameraTargets.Length; i++)
        {
            RetireTexture(_cameraTargets[i]);
            _cameraTargets[i] = null;
        }

        // 1 台目が画面全体を塗らない時は、先にバックバッファを黒で消す
        if (!CameraSystem.IsFullRect(CameraSystem.ClampRect(main.ViewportRect)) || mainClear == CameraClearFlags.DepthOnly)
        {
            using var clearPass = cmd.BeginPass("Clear BackBuffer");   // v1.10 P2
            cmd.SetRenderTarget(RenderTexture.BackBuffer);
            cmd.ClearColor(new Vector4(0.0f, 0.0f, 0.0f, 1.0f));
        }

        // メインの値 (2 台目からの間、入れ替えるので覚えておく)
        var saved = count > 1 ? captureValues() : default;
        var composited = 0;
        for (int i = 0; i < count; i++)
        {
            var camera   = i < RenderCameras.Count ? RenderCameras[i] : main;
            // v2.2 : メインのカメラは、ViewPipelineOverride があればそれで描く (エディターのシーンビューの表示モード)
            var pipeline = i == 0 ? (viewOverride() ?? _pipeline!) : pipelineOf(i, camera.RenderPath);
            using var cameraPass = cmd.BeginPass(CameraPassNames[Math.Min(i, CameraPassNames.Length - 1)]);   // v1.10 P2 : カメラごとの描画パス
            pipeline.SharedShadows = i == 0 ? null : _pipeline!.OwnShadows;   // v1.5 : シャドーマップは 1 つを使い回す
            _pipeline!.OwnShadows.DrawEveryCascade = count > 1;
            if (i > 0)
            {
                applyValues(camera);
                cmd.SetCamera(i);   // C++ : このカメラの行列 / 定数に替えて、見える物を選び直す
            }
            CurrentCamera = i;
            ClearFlags = i == 0 ? mainClear : camera.ClearFlags;
            var rect   = CameraSystem.ClampRect(camera.ViewportRect);
            var direct = CameraSystem.IsFullRect(rect) && ClearFlags != CameraClearFlags.DepthOnly;
            CameraTarget = direct ? RenderTexture.BackBuffer : (_cameraTargets[i] ??= RenderTexture.Create(RenderTextureFormat.RGBA8, name: $"Camera {i} Target"));
            // v2.5 : このカメラのポストエフェクトの値を混ぜる (エディターの表示モードの差し替えには掛けない)
            var layers = CameraPostLayers[i];
            pipeline.PreparePostEffects(this, layers, PostEffectsEnabled && layers.Enabled && !(i == 0 && ViewPipelineOverride != null));
            pipeline.Render(cmd, this);
            if (!direct)
            {
                // 範囲へ重ねる (UV で読むので、画面の大きさの絵が範囲に縮む。投影は範囲の比で作ってある)
                _composite ??= FullscreenShader.Load(ShaderPaths.PostProcess, "PSComposite");
                var (x, y, w, h) = GetCameraViewport(i);
                cmd.SetRenderTarget(RenderTexture.BackBuffer);
                cmd.SetViewport(x, y, w, h);
                cmd.DrawFullscreen(_composite, [CameraTarget], [],
                                   ClearFlags == CameraClearFlags.DepthOnly ? FullscreenBlend.Premultiplied : FullscreenBlend.None);
                cmd.SetRenderTarget(RenderTexture.BackBuffer);   // 範囲を画面全体に戻す
                composited++;
            }
        }
        if (count > 1)
        {
            restoreValues(saved);
            cmd.SetCamera(0);   // この後の線 / プレビュー / UI はメインのカメラで
        }
        CompositedCameras = composited;
        CurrentCamera = 0;
        ClearFlags    = mainClear;
        CameraTarget  = RenderTexture.BackBuffer;
    }

    // ---------- v2.2 : メインのカメラの描き方の差し替え (エディターのシーンビューの DrawMap / CollisionMap など) ----------
    /// <summary>
    /// メインのカメラ (0 番) を、Pipeline / カメラの RenderPath の代わりにこのパイプラインで描く (null で元に戻る)。
    /// 初めて使うフレームに Initialize を呼ぶ。Dispose は置いた側がする (エンジンは持ち主にならない)
    /// </summary>
    public RenderPipeline? ViewPipelineOverride { get; set; }
    private RenderPipeline? _initializedOverride;

    private RenderPipeline? viewOverride()
    {
        var pipeline = ViewPipelineOverride;
        if (pipeline != null && !ReferenceEquals(pipeline, _initializedOverride))
        {
            pipeline.Initialize(this);
            _initializedOverride = pipeline;
        }
        return pipeline;
    }

    private RenderPipeline pipelineOf(int index, RenderPath path)
    {
        var pipeline = _cameraPipelines[index];
        var deferred = path == RenderPath.Deferred;
        if (pipeline != null && (pipeline is DeferredRenderPipeline) == deferred) return pipeline;
        pipeline?.Dispose();
        pipeline = deferred ? new DeferredRenderPipeline() : new ForwardRenderPipeline();
        pipeline.Initialize(this);
        _cameraPipelines[index] = pipeline;
        return pipeline;
    }

    // カメラごとの値 (入れ替える物だけ)
    private struct CameraValues
    {
        public AntiAliasing AntiAliasing;
        public Vector3 Background;
        public float Exposure, Gamma;
        public Tonemapper Tonemapper;
        public bool Sky;
        public SsaoValues Ssao;
        public FxaaValues Fxaa;
    }

    private CameraValues captureValues() => new()
    {
        AntiAliasing = AntiAliasing, Background = BackgroundColor, Exposure = Exposure, Gamma = Gamma, Tonemapper = Tonemapper, Sky = Skybox.Enabled,
        Ssao = new SsaoValues { Enabled = Ssao.Enabled, Radius = Ssao.Radius, Intensity = Ssao.Intensity, Bias = Ssao.Bias, SampleCount = Ssao.SampleCount, ResolutionScale = Ssao.ResolutionScale },
        Fxaa = new FxaaValues { Subpixel = Fxaa.Subpixel, EdgeThreshold = Fxaa.EdgeThreshold, EdgeThresholdMin = Fxaa.EdgeThresholdMin },
    };

    private void applyValues(in Camera c)
    {
        AntiAliasing    = c.AntiAliasing;
        BackgroundColor = c.BackgroundColor;
        Exposure        = c.Exposure;
        Gamma           = c.Gamma;
        Tonemapper      = c.Tonemapper;
        Skybox.Enabled  = c.ClearFlags == CameraClearFlags.Skybox;
        RenderSettingsSystem.ApplySsao(Ssao, c.Ssao, default, force: true);
        RenderSettingsSystem.ApplyFxaa(Fxaa, c.Fxaa, default, force: true);
    }

    private void restoreValues(in CameraValues v)
    {
        AntiAliasing    = v.AntiAliasing;
        BackgroundColor = v.Background;
        Exposure        = v.Exposure;
        Gamma           = v.Gamma;
        Tonemapper      = v.Tonemapper;
        Skybox.Enabled  = v.Sky;
        RenderSettingsSystem.ApplySsao(Ssao, v.Ssao, default, force: true);
        RenderSettingsSystem.ApplyFxaa(Fxaa, v.Fxaa, default, force: true);
    }

    private readonly List<RenderTexture> _retiredTextures = new();

    // このフレームの UI が読んでいるかもしれないレンダーターゲットを、描いた後で消す
    internal void RetireTexture(RenderTexture? texture)
    {
        if (texture != null) _retiredTextures.Add(texture);
    }

    // ---------- プレビューの窓 (AN5) ----------
    private readonly List<PreviewScene> _previews = new();

    /// <summary>今あるプレビューの窓の世界</summary>
    public IReadOnlyList<PreviewScene> Previews => _previews;

    /// <summary>プレビューの窓の世界を作る (視点の番号は 1〜15 の空いている物。全部使っていれば null)。使い終わったら Dispose</summary>
    internal PreviewScene? CreatePreview(Engine engine)
    {
        for (int view = 1; view < NativeMethods.MaxPreviewViews; view++)
        {
            if (_previews.Any(p => p.View == view)) continue;
            var preview = new PreviewScene(engine, view);
            _previews.Add(preview);
            return preview;
        }
        return null;
    }

    internal void RemovePreview(PreviewScene preview) => _previews.Remove(preview);

    internal void UpdatePreviews(float deltaTime)
    {
        for (int i = 0; i < _previews.Count; i++) _previews[i].Update(deltaTime);
    }

    internal void Shutdown()
    {
        _pipeline?.Dispose();
        _pipeline = null;
        for (int i = 0; i < _cameraPipelines.Length; i++) { _cameraPipelines[i]?.Dispose(); _cameraPipelines[i] = null; }
        for (int i = 0; i < _cameraTargets.Length; i++)   { _cameraTargets[i]?.Dispose();   _cameraTargets[i] = null; }
    }

    // ExecuteIndirect で描くか (false なら描画ごとに DrawIndexedInstanced)
    public bool IndirectDraw
    {
        get => _indirectDraw;
        set { _indirectDraw = value; NativeMethods.Renderer_SetIndirectDraw(value); }
    }

    // 同じメッシュを 1 回の描画にまとめるか
    public bool Instancing
    {
        get => _instancing;
        set { _instancing = value; NativeMethods.Renderer_SetInstancing(value); }
    }

    // GPU カリング (視錐台。ExecuteIndirect の時だけ効く)
    public bool GpuCulling
    {
        get => _gpuCulling;
        set { _gpuCulling = value; NativeMethods.Renderer_SetGpuCulling(value); }
    }

    // オクルージョンカリング (2 段階。GPU カリングの時だけ効く)
    public bool OcclusionCulling
    {
        get => _occlusion;
        set { _occlusion = value; NativeMethods.Renderer_SetOcclusionCulling(value); }
    }

    /// <summary>
    /// v7.8 ST5 : 塊 (クラスター) ごとのカリング (GPU カリングの時だけ効く)。大きなメッシュを約 124 三角形の塊に分けて、
    /// 画面の外 / 全部カメラに背を向けている / 隠れている塊を描かない。影のカスケードは段ごとにカリングする。
    /// 毎フレーム Project Settings > Rendering > Cluster Culling で上書きされる
    /// </summary>
    public bool ClusterCulling
    {
        get => _clusterCulling;
        set { if (_clusterCulling == value) return; _clusterCulling = value; NativeMethods.Renderer_SetClusterCulling(value); }
    }

    /// <summary>v7.8 ST5 : 塊の描画をつなげない (エディターの Clusters の表示。ScenePass.Clusters で塊ごとに色が分かれる)</summary>
    public bool ClusterView
    {
        get => _clusterView;
        set { if (_clusterView == value) return; _clusterView = value; NativeMethods.Renderer_SetClusterView(value); }
    }
    private bool _clusterView;
}

// ==========================================================================
// 音の設定 (C++ は Audio.dll)
// ==========================================================================
public sealed class AudioSettings
{
    private readonly bool _loaded;
    private float _masterVolume = 1.0f;

    internal AudioSettings(bool loaded, bool available)
    {
        _loaded   = loaded;
        Available = available;
    }

    // 音を鳴らせるか (Audio.dll が無い / 音の出る機器が無い時は false。その時 AudioSource は何もしない)
    public bool Available { get; }

    // 鳴っている AudioSource の数 (v1.6。最後の更新の時。確認 / プロファイラー用)
    public int PlayingCount => System?.PlayingCount ?? 0;
    internal AudioSystem? System
    {
        get => _system;
        set
        {
            _system = value;
            if (value != null) value.MaxRealVoices = _maxRealVoices;   // v4.2 : 先に決めた上限も渡す
            if (value != null && _mixer != null) value.SetMixer(_mixer);   // v4.4 : 先に決めたミキサーも
        }
    }
    private AudioSystem? _system;
    internal World? World;   // v4.6 : 音のプロファイラーの一覧 (AudioSource の持ち主を引く)

    /// <summary>
    /// v4.1 : 音の数と C++ (XAudio2) の様子 (読み込んだ音 / ボイス / 処理のスレッドの使用率 / 途切れた回数 / 遅延 / 最後の更新で送った数)。
    /// 読むたびに C++ を 1 回呼ぶ (使用率は前に読んでからの平均)
    /// </summary>
    public AudioStats Stats => System?.GetStats() ?? default;

    /// <summary>v4.1 : 最後の AudioSystem の更新 (C#) にかかった時間 (ms。C++ の呼び出しを含む。C++ は呼ばない)</summary>
    public double UpdateMilliseconds => System?.LastMilliseconds ?? 0;

    /// <summary>v4.2 : 同時に音を出すボイスの上限の既定</summary>
    public const int DefaultMaxRealVoices = 64;
    private int _maxRealVoices = DefaultMaxRealVoices;

    /// <summary>
    /// v4.2 : 同時に音を出すボイスの上限 (AudioSource + PlayOneShot。1〜512)。超えた分は Priority の低い物 → 聞こえにくい物から
    /// 仮想ボイス (音を出さずに位置だけ進める) にする。ProjectSettings の Audio > Max Real Voices でも決める
    /// </summary>
    public int MaxRealVoices
    {
        get => _maxRealVoices;
        set
        {
            _maxRealVoices = Math.Clamp(value, 1, 512);
            if (System != null) System.MaxRealVoices = _maxRealVoices;
        }
    }

    /// <summary>v4.2 : 最後の更新で音を出している (実) / 位置だけ進めている (仮想) ボイスの数 (C++ は呼ばない)</summary>
    public int RealVoices => System?.RealVoices ?? 0;
    public int VirtualVoices => System?.VirtualVoices ?? 0;

    /// <summary>v4.2 : その AudioSource の C++ のボイスの今の様子 (左右の大きさ / 周波数の比 / 仮想か。確認 / テスト用。C++ を 1 回呼ぶ)</summary>
    public AudioVoiceDebug DebugVoice(Entity entity) => System?.DebugVoice(entity) ?? default;

    // ---------- v4.4 (SD4) : ミキサー ----------
    private AudioMixer? _mixer;
    private AudioMixer? _defaultMixer;

    /// <summary>
    /// v4.4 : 使うミキサー (.mixer.json。ProjectSettings の Audio > Mixer でも決める)。null を入れると既定 (Master > Music / SFX / Voice / UI / Reverb)。
    /// 値を変えたら mixer.Changed() を呼ぶ (鳴っている音にすぐ効く)
    /// </summary>
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public AudioMixer Mixer
    {
        get => System?.Mixer?.Mixer ?? _mixer ?? (_defaultMixer ??= AudioMixer.CreateDefault());
        set
        {
            _mixer = value ?? (_defaultMixer ??= AudioMixer.CreateDefault());
            System?.SetMixer(_mixer);
        }
    }

    /// <summary>v4.4 : バスの音量の倍率 (1 = そのまま。ミキサーの dB / スナップショット / ダッキングに掛かる。ゲームの設定の音量に)。無いバスなら false</summary>
    public bool SetBusVolume(string bus, float volume) => System?.Mixer?.SetBusVolume(bus, volume) ?? false;
    public float GetBusVolume(string bus) => System?.Mixer?.GetBusVolume(bus) ?? 0.0f;
    /// <summary>v4.4 : バスを消音する (ミキサーの Mute とは別。コードから)</summary>
    public bool SetBusMute(string bus, bool mute) => System?.Mixer?.SetBusMute(bus, mute) ?? false;
    public bool GetBusMute(string bus) => System?.Mixer?.GetBusMute(bus) ?? false;
    /// <summary>v4.4 : スナップショットへ seconds 秒で移る (null = ミキサーの値へ戻る)。見つからなければ false</summary>
    public bool TransitionTo(string? snapshot, float seconds = 0.0f) => System?.Mixer?.TransitionTo(snapshot, seconds) ?? false;
    /// <summary>v4.4 : 今のスナップショット (null = ミキサーの値)</summary>
    public string? CurrentSnapshot => System?.Mixer?.CurrentSnapshot;
    /// <summary>v4.4 : except のバス (とその子) 以外の音を一時停止する (ポーズのメニューで UI の音だけ鳴らす)。位置は残る</summary>
    public void PauseAll(params string[] except) => System?.Mixer?.PauseAll(except);
    public void ResumeAll() => System?.Mixer?.ResumeAll();
    public bool IsPausedAll => System?.Mixer?.IsPaused ?? false;
    /// <summary>v4.4 : バスのメーター (初めて読んだバスは次のフレームから値が出る)。C++ を 1 回呼ぶ</summary>
    public AudioBusMeter GetBusMeter(string bus) => System?.Mixer?.ReadMeter(bus) ?? default;
    /// <summary>v4.4 : 全部のバスのメーター (C++ を 1 回呼ぶ)。editorMeters = true ならメーターを 30 フレームの間つけておく (エディターの窓)</summary>
    public AudioBusMeter[] GetBusMeters(bool editorMeters = false)
    {
        if (System?.Mixer is not { } mixer) return Array.Empty<AudioBusMeter>();
        if (editorMeters) mixer.RequestEditorMeters();
        return mixer.ReadMeters();
    }
    /// <summary>v4.4 : ダッキングで今そのバスを下げている量 (dB。0 = 下げていない)</summary>
    public float GetBusDuckDb(string bus) => System?.Mixer?.GetBusDuckDb(bus) ?? 0.0f;
    /// <summary>v4.4 : ミキサーが動いているか (音の初期化に失敗した時は false)</summary>
    public bool MixerRunning => System?.Mixer != null;
    /// <summary>v4.4 : 聞く位置のリバーブのゾーン (シーンにゾーンがあるか / 一番強い物のプリセット / 重み 0〜1)</summary>
    public (bool Present, ReverbPreset Preset, float Weight) ReverbZone => System?.Zone ?? default;

    // ---------- v4.5 (SD5) : 音のイベントと BGM (静的クラス Audio と同じ) ----------
    /// <summary>v4.5 : AudioSource 無しで 1 回鳴らす。戻り値 = インスタンスの番号 (0 = 鳴らさなかった)</summary>
    public int PlayOneShot(Sound sound, float volume = 1.0f) => System?.PlayGlobal(null, sound, null, volume) ?? 0;
    public int PlayOneShot(Sound sound, Vector3 position, float volume = 1.0f) => System?.PlayGlobal(null, sound, position, volume) ?? 0;
    public int PlayOneShot(SoundEvent soundEvent, float volume = 1.0f) => soundEvent == null ? 0 : System?.PlayGlobal(soundEvent, default, null, volume) ?? 0;
    public int PlayOneShot(SoundEvent soundEvent, Vector3 position, float volume = 1.0f) => soundEvent == null ? 0 : System?.PlayGlobal(soundEvent, default, position, volume) ?? 0;
    /// <summary>v4.5 : 鳴らした物を fade 秒で止める</summary>
    public void Stop(int instance, float fade = 0.0f) => System?.StopInstance(instance, fade);
    public bool IsPlaying(int instance) => System?.IsInstancePlaying(instance) ?? false;
    /// <summary>v4.5 : その番号の音の今の音量の倍率 (揺らぎ × フェード × volume。無ければ -1)</summary>
    public float GetInstanceVolume(int instance) => System?.InstanceVolume(instance) ?? -1.0f;
    public int InstanceCount(SoundEvent soundEvent) => soundEvent == null ? 0 : System?.InstanceCount(soundEvent) ?? 0;
    /// <summary>v4.5 : その音のイベントの鳴っているインスタンスの番号 (古い順)</summary>
    public int[] InstancesOf(SoundEvent soundEvent) => soundEvent == null ? Array.Empty<int>() : System?.InstancesOf(soundEvent) ?? Array.Empty<int>();
    /// <summary>v4.5 : BGM を替える (crossFade 秒で前の BGM と入れ替わる)</summary>
    public int PlayMusic(Sound sound, float crossFade = 1.0f) => System?.PlayMusic(null, sound, crossFade) ?? 0;
    public int PlayMusic(SoundEvent soundEvent, float crossFade = 1.0f) => soundEvent == null ? 0 : System?.PlayMusic(soundEvent, default, crossFade) ?? 0;
    public void StopMusic(float fade = 1.0f) => System?.StopMusic(fade);
    public int MusicInstance => System?.MusicInstance ?? 0;
    /// <summary>v4.5 : Switch の音のイベントが使う全体の値</summary>
    public void SetParameter(string name, float value) => System?.SetParameter(name, value);
    public float GetParameter(string name) => System?.GetParameter(name) ?? 0.0f;

    // ---------- v4.6 (SD6) : 音のプロファイラー / 聞く人 ----------
    /// <summary>v4.6 : 鳴っている音の一覧 (AudioSource / PlayOneShot / 音のイベント / BGM。カットシーンの音は入らない)。into を空にして入れる</summary>
    public void GetVoices(List<AudioVoiceInfo> into)
    {
        if (System is { } system && World is { } world) system.CollectVoices(world, into);
        else into.Clear();
    }
    /// <summary>v4.6 : 有効な AudioListener の数 (0 ならメインのカメラの位置で聞く。2 つ以上なら最初の物)</summary>
    public int ListenerCount => System?.ListenerCount ?? 0;
    /// <summary>v4.6 : 聞いている位置</summary>
    public Vector3 ListenerPosition => System?.ListenerPosition ?? default;
    /// <summary>v4.6 : 聞く人の警告を Console に出した回数</summary>
    public int ListenerWarnings => System?.ListenerWarnings ?? 0;

    // 全体の音量 (1 = そのまま)
    public float MasterVolume
    {
        get => _masterVolume;
        set
        {
            _masterVolume = Math.Max(0.0f, value);
            if (_loaded) AudioNativeMethods.Audio_SetMasterVolume(_masterVolume);
        }
    }
}

// ==========================================================================
// エンジン本体 : ウィンドウ・C++ の初期化・メインループ・ECS の World と System
//
//   using var engine = new Engine(new EngineSettings { Title = "Sample" });
//   var model = engine.Assets.LoadModel("Assets/Models/obj/box.obj");
//   var e = engine.World.CreateEntity();
//   engine.World.Add(e, new Transform());
//   engine.World.Add(e, new MeshRenderer(model));
//   engine.AddSystem(new MySystem());
//   engine.Run();
//
//   毎フレームの順番 :
//     ウィンドウのメッセージ → Time → ゲームパッド → 登録した System (登録順) → Transform の行列 → カメラ → 描画オブジェクトへ反映
//     → ライト → GPU パーティクルのエミッター → 音 (AudioSource) → 描画パイプライン (Graphics.Pipeline) が命令を積む → C++ で描画 → 入力のフレーム終わりの処理
//   以前 (GameEngine_console の RHI.cs) は、ウィンドウ・P/Invoke・テスト用の関数が 1 つのクラスに入っていた
// ==========================================================================
public sealed class Engine : IDisposable
{
    private readonly Form _window;
    private readonly List<ISystem> _systems = new();
    private readonly List<IFixedSystem> _fixedSystems = new();   // 固定の刻みで呼ぶ (物理の前。P1)
    private readonly List<ILateSystem>  _lateSystems  = new();   // Update と物理の後に呼ぶ (v1.4。Unity の LateUpdate)
    private readonly TransformSystem  _transformSystem = new();
    private readonly CameraSystem     _cameraSystem    = new();
    private readonly SpriteAnimationSystem _spriteAnimationSystem = new();   // v2.4
    private SpriteRenderSystem _spriteRenderSystem = null!;                  // v2.4 (AssetManager を使うので Engine を作る時に)
    private Live2DSystem _live2DSystem = null!;                              // v7.9 L2D2 : Live2D のモデル (Live2D.dll。無ければ何もしない)

    /// <summary>
    /// スプライトの様子 (v2.4。確認 / プロファイラー用) : SpriteRenderer の数 / 前のフレームで送った行列 / 共有のマテリアル / SpriteAnimator の数 /
    /// 送ったイベント / アニメーションと板の同期にかかった時間 (ms)
    /// </summary>
    public (int Sprites, int MatricesSent, int Materials, int Animators, int Events, double Milliseconds) SpriteStats =>
        (_spriteRenderSystem.SpriteCount, _spriteRenderSystem.MatricesSent, _spriteRenderSystem.MaterialCount, _spriteAnimationSystem.AnimatorCount, _spriteAnimationSystem.EventsSent,
         _spriteAnimationSystem.LastMilliseconds + _spriteRenderSystem.LastMilliseconds);
    private readonly RenderSyncSystem _renderSyncSystem;
    private readonly LodSystem _lodSystem;   // v7.6 ST2 : メッシュの LOD

    /// <summary>v7.6 ST2 : LOD のあるモデルの描画オブジェクトの数 / 前のフレームに LOD が変わった数 / 選ぶのにかかった時間 (ms)</summary>
    public int MeshLodObjects => _lodSystem.LodObjects;
    public int MeshLodSwitches => _lodSystem.SwitchedLastFrame;
    public double MeshLodMilliseconds => _lodSystem.LastMilliseconds;
    private readonly LightSystem      _lightSystem     = new();
    private readonly RenderSettingsSystem _renderSettingsSystem = new();   // カメラ / Project Settings / Volume → Graphics (ED6 / v1.5)
    private readonly ParticleSystem   _particleSystem;
    private readonly VisualEffectSystem _visualEffectSystem;   // v5.1 VX1
    private readonly AnimationSystem  _animationSystem = new();   // AN3
    private readonly SkinningSystem   _skinningSystem = new();    // AN4
    private readonly BonePhysicsSystem _bonePhysicsSystem;       // v6.3 BP1 : 揺れもの (Physics.dll の BoneSim)
    private readonly AttachmentSystem _attachmentSystem = new();  // v7.4 : 付ける (Attachment。手の骨に武器など)

    /// <summary>確認用 (AN4) : 曲げる物の GPU で曲げた頂点を読み戻す。Request の 2 フレーム以上後に Read (GPU を待つ。戻り値 = 位置と法線、まだなら空)</summary>
    public void RequestSkinReadback(Entity entity)
    {
        if (World.IsAlive(entity) && World.Has<MeshRenderer>(entity) && World.Get<MeshRenderer>(entity).IsCreated)
            NativeMethods.Renderer_RequestSkinReadback(World.Get<MeshRenderer>(entity).Handle);
    }

    public unsafe (Vector3 Position, Vector3 Normal)[] ReadSkinReadback(int maxCount)
    {
        var vertices = new Primitives.NativeVertex[Math.Max(0, maxCount)];
        uint count;
        fixed (Primitives.NativeVertex* v = vertices) count = NativeMethods.Renderer_ReadSkinReadback(v, (uint)vertices.Length);
        return vertices.Take((int)count).Select(v => (v.Position, v.Normal)).ToArray();
    }

    /// <summary>GPU スキニング (AN4) : 曲げる物の数 / 骨の行列の数 / C# の時間 (ms) / 前のフレームで GPU が曲げた物と頂点の数 /
    /// GPU の時間 (ms。数フレーム前の値。曲げなかったフレームは 0)</summary>
    public (int Objects, int Matrices, double Milliseconds, int GpuInstances, int GpuVertices, double GpuMilliseconds) SkinningStats
    {
        get
        {
            uint instances = 0, vertices = 0;
            float gpuMs = 0;
            try { NativeMethods.Renderer_GetSkinStats(out instances, out vertices, out gpuMs); } catch (EntryPointNotFoundException) { }
            return (_skinningSystem.ObjectCount, _skinningSystem.MatrixCount, _skinningSystem.LastMilliseconds, (int)instances, (int)vertices, gpuMs);
        }
    }

    /// <summary>プレビューの窓の世界を作る (AN5。視点の番号 1〜15 の空いている物。全部使っていれば null)。使い終わったら Dispose</summary>
    public PreviewScene? CreatePreview() => Graphics.CreatePreview(this);

    /// <summary>確認用 (AN5) : 描画リストの数 (view 0 = シーン / 1〜 = プレビューの窓)</summary>
    public int DrawItemCount(int view = 0) => (int)NativeMethods.Renderer_GetDrawItemCount((uint)Math.Max(0, view));
    /// <summary>確認用 (AN5) : C++ の生きている描画オブジェクトの数 (シーン + 窓)</summary>
    public int RenderObjectCount => (int)NativeMethods.Renderer_GetRenderObjectCount();

    /// <summary>アニメーション (AN3) : 動かした Animator の数 / このフレームで書いた骨の数 / かかった時間 (ms)</summary>
    public (int Animators, int BonesWritten, double Milliseconds) AnimationStats => (_animationSystem.AnimatorCount, _animationSystem.BonesWritten, _animationSystem.LastMilliseconds);
    /// <summary>v7.4 : 付ける (Attachment) : 全部の数 / 付いている数 / このフレームで書いた数 / かかった時間 (ms)</summary>
    public (int Attachments, int Attached, int Written, double Milliseconds) AttachmentStats => (_attachmentSystem.AttachmentCount, _attachmentSystem.AttachedCount, _attachmentSystem.Written, _attachmentSystem.LastMilliseconds);
    /// <summary>v6.3 BP1 : 揺れもの (確認 / プロファイラー用) : 解いたインスタンス / 粒 / 書いた骨 / 刻み / 結び直し / C# と C++ の時間 / C++ だけの時間</summary>
    public (int Instances, int Particles, int BonesWritten, int Steps, int Rebinds, double Milliseconds, double NativeMilliseconds, int Contacts, int Teleports,
            int Culled, int Sleeping, int HalfRate, int Winds, int Workers) BonePhysicsStats =>
        (_bonePhysicsSystem.InstanceCount, _bonePhysicsSystem.ParticleCount, _bonePhysicsSystem.BonesWritten, _bonePhysicsSystem.Steps, _bonePhysicsSystem.Rebinds,
         _bonePhysicsSystem.LastMilliseconds, _bonePhysicsSystem.NativeMilliseconds, _bonePhysicsSystem.Contacts, _bonePhysicsSystem.Teleports,
         _bonePhysicsSystem.Culled, _bonePhysicsSystem.Sleeping, _bonePhysicsSystem.HalfRate, _bonePhysicsSystem.Winds, _bonePhysicsSystem.Workers);
    /// <summary>v6.5 BP3 : 確かめ用 : BonePhysics の物の 画面の外 / 遠いので止めている / 距離の段 / 距離 / 遠くの重み</summary>
    public (bool Culled, bool Sleeping, int Lod, float Distance, float LodWeight) GetBonePhysicsLod(Entity entity) => _bonePhysicsSystem.GetLod(entity);
    /// <summary>v6.3 BP1 : 確かめ / 表示用 : BonePhysics の物の粒 (解いた位置, アニメーションの位置。描画の時刻)。解いていなければ空</summary>
    public (Vector3 Simulated, Vector3 Animated)[] GetBonePhysicsParticles(Entity entity) => _bonePhysicsSystem.GetParticles(entity);
    /// <summary>v6.4 BP2 : 確かめ / 表示用 : BonePhysics の物の当たり (描画の時刻の世界の形)</summary>
    public BonePhysicsColliderInfo[] GetBonePhysicsColliders(Entity entity) => _bonePhysicsSystem.GetColliders(entity);
    /// <summary>v6.7 BP5 : 表示用 : 揺れものの粒の親 (-1 = 根元) / 横の拘束の組 (粒の番号)</summary>
    public int[] GetBonePhysicsParticleParents(Entity entity) => _bonePhysicsSystem.GetParticleParents(entity);
    public (int A, int B)[] GetBonePhysicsLinks(Entity entity) => _bonePhysicsSystem.GetLinks(entity);
    /// <summary>v7.0 BP6 : 表示 / 確認用 : 結べた鎖 (根元の骨の名前 / グループ / 粒の番号)</summary>
    public (string Root, string Group, int[] Particles)[] GetBonePhysicsChains(Entity entity) => _bonePhysicsSystem.GetChains(entity);

    /// <summary>
    /// カットシーン (v3.1。確認 / プロファイラー用) : CutscenePlayer の数 / 再生中の数 / 評価したトラック / 書いた値 / 送ったイベント / 鳴らしている音 /
    /// 写しているカメラ / かかった時間 (ms)
    /// </summary>
    public (int Players, int Playing, int Tracks, int ValuesWritten, int Events, int Voices, Entity Camera, double Milliseconds) CutsceneStats =>
        (_cutsceneSystem.PlayerCount, _cutsceneSystem.PlayingCount, _cutsceneSystem.TracksEvaluated, _cutsceneSystem.ValuesWritten, _cutsceneSystem.EventsSent,
         _cutsceneSystem.VoicesPlaying, _cutsceneSystem.ActiveCamera, _cutsceneSystem.LastMilliseconds);
    /// <summary>v4.1 : カットシーンの音のトラックで鳴らしている最初の音の再生位置 (秒。無ければ -1。確認用)</summary>
    public float CutsceneAudioTime => _cutsceneSystem.FirstVoiceTime(World);
    /// <summary>v4.2 : 確認用 (最初のカットシーンの音の出力の左右 / 3D か)</summary>
    public AudioVoiceDebug CutsceneAudioDebug => _cutsceneSystem.FirstVoiceDebug(World);
    private readonly CutsceneSystem   _cutsceneSystem;   // v3.1
    private readonly CutsceneOverlay  _cutsceneOverlay = new();   // v3.4 : フェード / 字幕
    /// <summary>v3.4 : カットシーンのフェード / 字幕 (確認用) : 出しているか / 字幕 / 色 / Spawn の役で出している物の数</summary>
    public (bool Visible, string Subtitle, Vector4 Fade, int Spawned) CutsceneOverlayStats =>
        (_cutsceneOverlay.Visible, _cutsceneOverlay.SubtitleText, _cutsceneOverlay.FadeColor, _cutsceneSystem.SpawnedCount);

    /// <summary>v3.3 : 編集中のカットシーンの確認 (Cutscene Editor のスクラブ / 確認再生)</summary>
    public CutscenePreview CutscenePreview { get; }
    private readonly AudioSystem      _audioSystem;
    private readonly bool             _audioLoaded;
    private readonly CollisionSystem  _collisionSystem;
    private readonly CollisionCallbackSystem _collisionCallbacks = new();   // v1.2 : Behaviour<T> の OnCollisionEnter / Stay / Exit
    private readonly bool             _physicsLoaded;
    private readonly RenderCommandBuffer _commands     = new();
    private bool _closed;
    private bool _disposed;
    private double _updateTotalMs;
    private long   _updateFrames;

    // C++ からログを受け取る delegate (GC に回収されないよう持ち続ける)
    private static NativeMethods.LogCallback?  _logCallback;
    private static NativeMethods.WLogCallback? _wLogCallback;

    public World            World    { get; } = new();
    public AssetManager     Assets   { get; } = new();
    /// <summary>シーンの切り替え / 足す / サブシーン (v1.14)。SceneManager.Current と同じ物</summary>
    public SceneManager     Scenes   { get; }
    public GraphicsSettings Graphics { get; } = new();
    public AudioSettings    Audio    { get; }
    public PhysicsSettings  Physics  { get; }

    // エンジンが毎フレーム C# 側でかけた時間 (System の更新 + C++ への反映。描画は含まない)
    public double UpdateMilliseconds { get; private set; }

    public Engine(EngineSettings settings)
    {
        // 相対パス (モデル / シェーダー / キャッシュ) は実行ファイルのフォルダ (か WorkingDirectory) から辿る
        // (以前は必ず実行ファイルのフォルダだった。エディターが先に変えた作業フォルダも上書きされていた)
        Environment.CurrentDirectory = settings.WorkingDirectory ?? AppContext.BaseDirectory;

        // Width / Height は枠とタイトルバーを含んだサイズなので、描画領域 (ClientSize) で指定する (2-4)
        _window = new Form
        {
            ClientSize = new Size(settings.Width, settings.Height),
            Text       = settings.Title,
        };
        if (EngineInfo.ExeIcon() is { } icon) _window.Icon = icon;   // exe のアイコンを窓にも (以前は WinForms の既定のアイコン)
        _window.FormClosed += (_, _) => _closed = true;
        if (settings.ShowWindow) _window.Show();
        else _ = _window.Handle;   // v2.2 : 隠したまま窓を作る (スワップチェーンに渡すハンドルだけ要る)

        _logCallback  = message => Console.WriteLine(message);
        _wLogCallback = message => Console.WriteLine(message);
        NativeMethods.Renderer_SetLogCallback(_logCallback, _wLogCallback);

        var window = new NativeMethods.WindowDesc
        {
            HWnd        = _window.Handle,
            Width       = (uint)_window.ClientSize.Width,
            Height      = (uint)_window.ClientSize.Height,
            EnableVSync = settings.VSync ? 1u : 0u,
        };
        NativeMethods.Renderer_Initialize(out var result, ref window);
        Console.WriteLine($"[Engine] Device {result.Device} / CommandContext {result.CommandContext} / Buffer {result.Buffer} / Texture {result.Texture} / Pipeline {result.Pipeline} (1 = OK)");
        if (!result.AllSucceeded)
        {
            NativeMethods.Renderer_CleanUp();
            _window.Dispose();
            throw new InvalidOperationException("Failed to initialize the renderer. See the log above.");
        }

        // 描画領域のサイズが変わったらスワップチェーンを作り直す (最小化中は 0 になるので送らない)
        _window.ClientSizeChanged += (_, _) =>
        {
            if (_window.WindowState == FormWindowState.Minimized) return;
            if (_window.ClientSize.Width <= 0 || _window.ClientSize.Height <= 0) return;
            NativeMethods.Renderer_Resize((uint)_window.ClientSize.Width, (uint)_window.ClientSize.Height);
        };

        // 音 (Audio.dll)。無い / 音の出る機器が無い時も、描画はそのまま動かす (音だけ鳴らない)
        var audioAvailable = false;
        try
        {
            audioAvailable = AudioNativeMethods.Audio_Initialize();
            _audioLoaded   = true;
        }
        catch (DllNotFoundException)
        {
            Console.WriteLine("[Engine] Audio.dll was not found. Sound is disabled.");
        }
        Console.WriteLine($"[Engine] Audio {(audioAvailable ? "OK" : "unavailable")}");
        Audio = new AudioSettings(_audioLoaded, audioAvailable);
        Assets.AudioLoaded = _audioLoaded;
        PostEffectRegistry.Assets = Assets;   // v2.5 : シェーダーだけのポストエフェクト (.posteffect.hlsl) を読む
        _audioSystem = new AudioSystem(World, _audioLoaded);
        Audio.System = _audioSystem;
        Audio.World = World;   // v4.6
        _cutsceneSystem = new CutsceneSystem(World, Assets, audioAvailable);   // v3.1 : カットシーン
        CutscenePreview = new CutscenePreview(this, _cutsceneSystem);           // v3.3

        // 衝突判定 (Physics.dll)。無い時も描画はそのまま動かす (衝突判定だけしない)
        try
        {
            _physicsLoaded = PhysicsNativeMethods.Physics_Initialize();
        }
        catch (DllNotFoundException)
        {
            Console.WriteLine("[Engine] Physics.dll was not found. Collision detection is disabled.");
        }
        Physics = new PhysicsSettings(_physicsLoaded);
        Assets.PhysicsLoaded = _physicsLoaded;
        _collisionSystem = new CollisionSystem(World, Physics, _physicsLoaded);
        _bonePhysicsSystem = new BonePhysicsSystem(_physicsLoaded);   // v6.3 BP1 (Physics.dll が無ければ解かない)

        Input.Attach(_window);
        // ゲームパッド (Core.dll。XInput + DirectInput)。パッドが無くてもそのまま動く (何も繋がっていない扱い)
        Gamepad.Initialize();
        _renderSyncSystem = new RenderSyncSystem(World, _transformSystem);
        _lodSystem = new LodSystem();   // v7.6 ST2
        _spriteRenderSystem = new SpriteRenderSystem(World, Assets);   // v2.4
        _live2DSystem = new Live2DSystem(World, Assets);               // v7.9 L2D2
        GameEngine.UI.Manager = new UIManager(this);   // v1.7 : UI (Widget)
        Scenes = new SceneManager(World, Assets);      // v1.14 : シーンの管理
        SceneManager.Current = Scenes;
        GraphicsSettings.Current = Graphics;           // v7.10 : スクリプトから ScreenPointToRay / MouseRay を使えるように
        _particleSystem   = new ParticleSystem(World, Graphics.Particles);
        _visualEffectSystem = new VisualEffectSystem(World, Graphics.Vfx, Assets);   // v5.1 VX1
        _visualEffectSystem.Cameras = _cameraSystem;
        _bonePhysicsSystem.Cameras = _cameraSystem;    // v6.5 BP3 : 画面の外 / 距離の LOD (前のフレームの錐台)   // v5.8 VX8 : 錐台 / 距離 (CameraSystem が先に動く)

        // カメラを動かす System は既定で入れておく (コンポーネントを付けた物だけが動く)
        AddSystem(new FreeCameraSystem());
        AddSystem(new OrbitCameraSystem());
        InputActions.Set(ProjectSettings.Current.InputActions, ProjectSettings.Current.InputAxes);   // 入力のアクションの既定 (ED6。ProjectSettings.Apply で置き換わる)

        // v1.8 : クラッシュレポートに書くエンジンの様子 (落ちた時だけ呼ばれる)
        CrashReporter.StateProvider = () =>
            $"frame {Time.FrameCount}, total {Time.TotalTime:F1} s, play {Time.PlayTime:F1} s, dt {Time.DeltaTime * 1000:F2} ms, playing {IsPlaying}, " +
            $"background {IsInBackground}, entities {World.EntityCount}, systems {_systems.Count}, client {ClientSize.Width}x{ClientSize.Height}";
        CrashReporter.SetInfo("Playing", "False");
    }

    // ---------- エディター (ED3) ----------

    /// <summary>
    /// 再生中か (既定 true)。false (エディターの編集中) の間は、登録した System / FixedUpdate / 物理の時間 / 音を止める
    /// (描画 / 衝突判定の形 / パーティクルの見た目は動く)
    /// </summary>
    public bool IsPlaying { get; set; } = true;

    /// <summary>
    /// 再生を始める (ED8 後半)。再生の時間 (Time.PlayTime / FixedTime) と物理の刻みの余りを 0 に戻す
    /// エディターは再生ボタンで、Player は最初のシーンを読んだ後に呼ぶ (一時停止からの再開では呼ばない)
    /// 以前は時間が起動から数えられ、エディターで再生した時と書き出したゲームで、時間で動く物の位置が違った
    /// 物理の世界も作った直後と同じにして、体を次のフレームで作り直す (前に開いたシーンで体の番号が変わり、動きがずれたため)
    /// </summary>
    public void BeginPlay()
    {
        Time.ResetPlayTime();
        _collisionSystem.ResetForPlay();
        _collisionCallbacks.Reset(Physics);
        _cutsceneSystem.EndPreview(World);   // v3.3 : 確認で書いた値を戻してから
        _cutsceneSystem.ResetAll(World);   // v3.1 : カットシーンは PlayOnStart から始め直す
        IsPlaying = true;
        CrashReporter.SetInfo("Playing", "True");   // v1.8 : C++ で落ちた時のレポートにも書く
    }

    /// <summary>
    /// 再生を終える (v1.6)。鳴っている音を全部止めて、ボイスを削除する (エディターの Stop が、シーンを作り直す前に呼ぶ)
    /// 以前は Stop でシーンを消しても、音の削除が再生中の更新でしか行われず、鳴ったままになった
    /// </summary>
    public void EndPlay()
    {
        IsPlaying = false;
        CrashReporter.SetInfo("Playing", "False");   // v1.8
        _audioSystem.StopAll();
        _cutsceneSystem.ResetAll(World);   // v3.1 : カットシーンの音も止める
        _visualEffectSystem.StopFree();    // v5.1 VX1 : Vfx.PlayAt の物も止める
        GameEngine.UI.Manager?.Clear();   // v1.7 : 画面の UI も全部外す
    }

    /// <summary>
    /// ゲームのコード (System / Behaviour / FixedUpdate / LateUpdate / UI のイベント) が投げた例外を受け取る (v1.7)
    /// null (既定。Player) なら今まで通り投げる (ゲームが止まり、理由をログと箱で出す)。エディターは受け取って Console に出し、再生を一時停止する
    /// 例外の起きたフレームは、その System の残りの物は呼ばれない (次のフレームはまた呼ぶ)
    /// </summary>
    public Action<Exception>? GameCodeException { get; set; }

    /// <summary>System と物理の後、カメラと描画への反映の前に毎フレーム呼ばれる (エディターの GUI はここで作る)</summary>
    public event Action? LateUpdate;

    /// <summary>描画領域 (クライアント領域) の大きさ (ピクセル)</summary>
    public (int Width, int Height) ClientSize => (_window.ClientSize.Width, _window.ClientSize.Height);

    /// <summary>ウィンドウ (エディターがファイルのダイアログなどの親にする)</summary>
    public Form Window => _window;

    // 毎フレーム呼ばれる System を足す (登録した順に呼ばれる)。IFixedSystem も実装していれば FixedUpdate も呼ぶ
    /// <summary>今重なっている組の数 (Behaviour の衝突のメソッドの表。確認用。v1.2)</summary>
    public int CollisionPairCount => _collisionCallbacks.PairCount;

    public void AddSystem(ISystem system)
    {
        _systems.Add(system);
        if (system is IFixedSystem fixedSystem) _fixedSystems.Add(fixedSystem);
        if (system is ILateSystem lateSystem) _lateSystems.Add(lateSystem);   // v1.4
    }

    /// <summary>
    /// アセンブリの [GameSystem] の付いた System を作って登録する (ED7)。戻り値 = 作った物 (RemoveSystems で外す)
    /// コンストラクターは (Engine) か ()。作れなかった物は Console に出して飛ばす
    /// </summary>
    public List<object> AddGameSystems(System.Reflection.Assembly assembly)
    {
        var created = new List<object>();
        var types = assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsDefined(typeof(GameSystemAttribute), false) &&
                        (typeof(ISystem).IsAssignableFrom(t) || typeof(IFixedSystem).IsAssignableFrom(t)))
            .OrderBy(t => t.GetCustomAttributes(typeof(GameSystemAttribute), false).Cast<GameSystemAttribute>().First().Order)
            .ThenBy(t => t.FullName, StringComparer.Ordinal);
        foreach (var type in types)
        {
            try
            {
                var system = type.GetConstructor(new[] { typeof(Engine) }) is { } withEngine ? withEngine.Invoke(new object[] { this })
                           : Activator.CreateInstance(type)!;
                if (system is ISystem s) AddSystem(s);
                else AddFixedSystem((IFixedSystem)system);
                created.Add(system);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Engine] Cannot create {type.FullName} : {(ex.InnerException ?? ex).Message}");
            }
        }
        return created;
    }

    // 登録した System を順に回す (ED7 : 別のメソッドにした。Run の中に書くと、Debug のビルドでは
    //  foreach の変数 (最後のゲームの System) が Run が終わるまで残り、読み直した古いゲームの DLL が解放されなかった)
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void updateSystems()
    {
        foreach (var system in _systems)
        {
            // v1.10 : CPU Usage の窓が開いている間は System ごとに測る (例外が出ても区間を閉じる)
            if (!Profiler.Enabled) { system.Update(World); continue; }
            Profiler.BeginSample(system.GetType().Name);
            try { system.Update(World); }
            finally { Profiler.EndSample(); }
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void updateLateSystems()
    {
        foreach (var system in _lateSystems)
        {
            if (!Profiler.Enabled) { system.LateUpdate(World); continue; }   // v1.10
            Profiler.BeginSample(system.GetType().Name);
            try { system.LateUpdate(World); }
            finally { Profiler.EndSample(); }
        }
    }

    /// <summary>System を外す (ED7 : ゲームの DLL を読み直す前)</summary>
    public void RemoveSystems(IEnumerable<object> systems)
    {
        foreach (var system in systems)
        {
            if (system is ISystem s) _systems.Remove(s);
            if (system is IFixedSystem f) _fixedSystems.Remove(f);
            if (system is ILateSystem l) _lateSystems.Remove(l);
        }
    }

    // 固定の刻み (Time.FixedDeltaTime) で呼ばれる System を足す (物理の前。剛体に力をかけるのはここ)
    public void AddFixedSystem(IFixedSystem system)
    {
        if (!_fixedSystems.Contains(system)) _fixedSystems.Add(system);
    }

    // ---------- バックグラウンド (v1.8) ----------

    /// <summary>
    /// 後ろにある時 (他のアプリが前にある時) も動かし続けるか (既定 false。Unity の Run In Background と同じ)
    /// false なら、最小化中 / 後ろにある間は Update・物理・アニメーション・UI・描画・音の処理を全部止めて、CPU / GPU を休ませる
    /// 同じプロセスの窓 (ファイルのダイアログ / 箱) が前にある時は止めない。自動の確認 (テスト) では true にする
    /// true でも最小化中は止める (以前と同じ。描いても見えないため)
    /// </summary>
    public bool RunInBackground { get; set; }

    /// <summary>今、後ろにあって止めているか</summary>
    public bool IsInBackground => _backgroundSince != 0;

    /// <summary>止めた / 再開した時 (引数 = 止めたか)。エディターが表示を変えたりする</summary>
    public event Action<bool>? BackgroundChanged;

    // v2.2 : 隠して作った窓 (EngineSettings.ShowWindow = false) を、最初のフレームを描き終えた所で出した時
    public event Action? WindowShown;

    private long _backgroundSince;      // 止めた時の Stopwatch の値 (0 = 動いている)
    private bool _audioSuspended;
    private bool _audioCanSuspend = true;
    private readonly uint _processId = (uint)Environment.ProcessId;

    // 前の窓がこのプロセスの物か
    private bool isForeground()
    {
        var foreground = Win32NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        Win32NativeMethods.GetWindowThreadProcessId(foreground, out var processId);
        return processId == _processId;
    }

    // 止める必要があるか : 最小化中は常に。後ろにある時は RunInBackground = false の時だけ
    private bool shouldPause()
    {
        if (!_window.Visible) return false;   // v2.2 : 隠して作った窓は、出すまで止めない (後ろにあると最初のフレームを描かず、いつまでも出ない)
        if (_window.WindowState == FormWindowState.Minimized) return true;
        return !RunInBackground && !isForeground();
    }

    private void enterBackground()
    {
        _backgroundSince = Stopwatch.GetTimestamp();
        // 以前は最小化中も音の処理とパッドの振動が続いた。RunInBackground = true の最小化 (以前と同じ動き) だけは音を止めない
        if (!RunInBackground || _window.WindowState != FormWindowState.Minimized)
        {
            if (_audioLoaded && _audioCanSuspend)
            {
                try { AudioNativeMethods.Audio_Suspend(); _audioSuspended = true; }
                catch (EntryPointNotFoundException) { _audioCanSuspend = false; }   // 古い Audio.dll (v1.7 まで) : 音は止めない
            }
            for (int pad = 0; pad < GamepadNativeMethods.MaxPads; pad++) Gamepad.StopVibration(pad);
            Gamepad.Update();   // 振動を止めるのは次の Controller_Update で送られるため
        }
        Console.WriteLine($"[Engine] Paused ({(_window.WindowState == FormWindowState.Minimized ? "minimized" : "in background")})");
        BackgroundChanged?.Invoke(true);
    }

    private void leaveBackground()
    {
        var seconds = Stopwatch.GetElapsedTime(_backgroundSince).TotalSeconds;
        _backgroundSince = 0;
        if (_audioSuspended) { AudioNativeMethods.Audio_Resume(); _audioSuspended = false; }
        Time.ResetFrameClock();   // 止めていた間を DeltaTime に入れない (以前は 0.1 秒で切った分、1 フレームだけ大きく進んだ)
        Console.WriteLine($"[Engine] Resumed after {seconds:F1} s");
        BackgroundChanged?.Invoke(false);
    }

    // ウィンドウが閉じられるまで回す
    public void Run()
    {
        while (!_closed)
        {
            Application.DoEvents();
            if (_closed) break;

            // v1.8 : 最小化中 / 後ろにある間は何もしない (電力と CPU / GPU を使わない)
            //   以前は最小化中だけ止め、Thread.Sleep(16) で 1 秒に 60 回起きていた。後ろにある時は全部動いていた
            //   止めている間はメッセージが来るまで眠る (前に戻った / 窓の操作はすぐ分かる。100 ms ごとにも見直す)
            if (shouldPause())
            {
                if (!IsInBackground) enterBackground();
                Win32NativeMethods.MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, 100, Win32NativeMethods.QS_ALLINPUT, Win32NativeMethods.MWMO_INPUTAVAILABLE);
                continue;
            }
            if (IsInBackground) leaveBackground();

            Time.Tick();
            var start = Stopwatch.GetTimestamp();
            // v1.10 : CPU の区間 (エディターの CPU Usage の窓が開いている間だけ記録する。閉じている間は bool を見るだけ)
            Profiler.BeginFrame();

            // ゲームパッドはフレームの頭で 1 回、全パッド分をまとめて読む (System の中ではこの値を見る)
            Profiler.BeginSample("Gamepad");
            Gamepad.Update();
            Profiler.EndSample();

            if (IsPlaying) Time.AdvancePlayTime();   // ED8 後半
            // v1.14 : 前のフレームのゲームのコードが頼んだシーンの読み込み / 外す、サブシーンの持ち主の確認 (全部の System の前)
            //   SceneLoaded などのイベントはゲームのコードなので、例外は下と同じく受け取る
            Profiler.BeginSample("Scenes");
            try { Scenes.Update(); }
            catch (Exception ex) when (GameCodeException != null) { GameCodeException(ex); }
            Profiler.EndSample();
            Scenes.InGameCode = true;   // v1.14 : ここから UI まではゲームのコードを呼ぶ (シーンの読み込み / 外すは次のフレームの頭へ回す)
            // v1.7 : ゲームのコード (System / Behaviour / UI のイベント) の例外は、GameCodeException があればそこへ渡して続ける (エディター)
            //   以前はどこでも受け取らず、スクリプトの例外 (無い Widget を読んだ等) でエディターごと落ちていた
            Profiler.BeginSample("Update (game systems)");
            try
            {
                if (IsPlaying) _collisionCallbacks.Dispatch(World, Physics, _systems);   // v1.2 : 前の物理の刻みの衝突 → Behaviour の OnCollision* (Update の前。Unity と同じ順)
                if (IsPlaying) updateSystems();   // 編集中 (ED3) は止める
            }
            catch (Exception ex) when (GameCodeException != null) { GameCodeException(ex); }
            Profiler.EndSample();
            // v2.4 : スプライトのアニメーション (ゲームの Update で Play / Stop した物も、このフレームから) → イベントを Behaviour へ
            Profiler.BeginSample("Sprite animation");
            _spriteAnimationSystem.Update(World, IsPlaying, Time.DeltaTime);
            try { if (IsPlaying) _spriteAnimationSystem.Dispatch(World, _systems); }
            catch (Exception ex) when (GameCodeException != null) { GameCodeException(ex); }
            Profiler.EndSample();
            // v3.1 : カットシーン (ゲームの Update で Play した物も、このフレームから)。書いた Animator / Transform はこの後のアニメーション / 行列に間に合う
            Profiler.BeginSample("Cutscenes");
            _cutsceneSystem.Update(World, IsPlaying, Time.DeltaTime);
            try { if (IsPlaying) _cutsceneSystem.Dispatch(World, _systems); }
            catch (Exception ex) when (GameCodeException != null) { GameCodeException(ex); }
            _cutsceneOverlay.Apply(_cutsceneSystem.Fade, _cutsceneSystem.Subtitle);   // v3.4 : フェード / 字幕 (編集中の確認の物も)
            Profiler.EndSample();
            Profiler.BeginSample("Animation");
            _bonePhysicsSystem.RestoreAnimatedPose(World);   // v6.3 BP1 : 前のフレームの揺れの回転をアニメーションの姿勢に戻す (列の無い骨を間違えないため)
            _animationSystem.Update(World, IsPlaying, Time.DeltaTime);   // AN3 : 骨のエンティティに姿勢を書く (編集中は時間を進めず、その時間の姿勢)
            Profiler.EndSample();
            Profiler.BeginSample("Transform");
            _transformSystem.Update(World);
            Profiler.EndSample();
            Profiler.BeginSample("Physics (FixedUpdate + step)");
            try
            {
                _collisionSystem.Update(World, _fixedSystems, IsPlaying);   // Transform.Changed を見るので RenderSyncSystem (Changed を下ろす) より前。剛体はここで動く
            }
            catch (Exception ex) when (GameCodeException != null) { GameCodeException(ex); }   // v1.7 : FixedUpdate の例外
            Profiler.EndSample();
            _transformSystem.ChangedCount += _collisionSystem.TransformsWritten;
            // 剛体の子 : 剛体が位置を書いた後に、子のワールドの行列を計算し直す (ED2。親子が無ければ何もしない)
            if (_collisionSystem.TransformsWritten > 0 && _transformSystem.HasHierarchy) _transformSystem.UpdateAgain(World);
            // v6.3 BP1 : 揺れもの (アニメーション + 剛体の後の骨の行列を見て、骨のローカルの回転を書く → 子の行列を作り直す)。LateUpdate / スキンに間に合う
            Profiler.BeginSample("Bone physics");
            if (_bonePhysicsSystem.Update(World, IsPlaying, Time.DeltaTime) > 0) _transformSystem.UpdateAgain(World);
            Profiler.EndSample();
            // v7.4 : 付ける (Attachment)。アニメーション / 剛体 / 揺れものの後の付ける先の行列に合わせる → 書いた物 (と子) の行列を作り直す。LateUpdate / スキン / 描画に間に合う
            Profiler.BeginSample("Attachments");
            if (_attachmentSystem.Update(World) > 0) _transformSystem.UpdateAgain(World);
            Profiler.EndSample();
            _animationSystem.DrawBones(World);   // AN3 : ShowBones の骨を線で (行列ができた後)
            // v1.4 : ゲームの LateUpdate (Update / アニメーション / 物理の後)。変えた Transform の行列を計算し直して、このフレームの描画に間に合わせる
            if (IsPlaying && _lateSystems.Count > 0)
            {
                Profiler.BeginSample("LateUpdate (game systems)");
                try { updateLateSystems(); }
                catch (Exception ex) when (GameCodeException != null) { GameCodeException(ex); }   // v1.7
                // v2.1 : Changed を下ろさずに計算し直す (UpdateAgain)。
                //   以前は Update を呼んでいて、Update / 物理で動いた物の Changed を下ろしてしまい、RenderSyncSystem が何も送らなかった
                //   (Behaviour<T> は全部 ILateSystem なので、Behaviour を 1 つでも使うと動いた物が描画で止まって見えた)
                _transformSystem.UpdateAgain(World);
                Profiler.EndSample();
            }
            // v1.7 : UI (シーンの UIWidget の反映 / 並べる / クリック / 描く)。エディターの GUI より前 (シーンビューの絵の上に描くため)
            //   クリックなどのイベントはゲームのコードを呼ぶので、例外は上と同じく受け取る
            Profiler.BeginSample("UI");
            try { GameEngine.UI.Manager!.Update(World, IsPlaying, Time.DeltaTime); }
            catch (Exception ex) when (GameCodeException != null) { GameCodeException(ex); }
            Profiler.EndSample();
            Scenes.InGameCode = false;   // v1.14 : エディターの GUI からの読み込みはすぐ行う
            Profiler.BeginSample("Editor GUI (LateUpdate hook)");
            LateUpdate?.Invoke();   // エディターの GUI (ED3)
            Profiler.EndSample();
            Graphics.ScreenSize = Graphics.RenderSize is { Width: > 0 } size ? size : ClientSize;   // v1.5 : カメラの範囲の比 / 描く範囲のピクセル
            Profiler.BeginSample("Cameras + render settings");
            _cameraSystem.CutsceneCamera = _cutsceneSystem.ActiveCamera;   // v3.1 : CameraCut の区間はそのカメラで写す
            _cameraSystem.Update(World, Graphics.CameraOverride, Graphics.ScreenSize);   // v1.5 : 全部のカメラ (Depth の順)
            _renderSettingsSystem.Update(World, Graphics, _cameraSystem, Assets);   // カメラの描き方 / Project Settings + Volume (ED6 / v1.5)
            Profiler.EndSample();
            Profiler.BeginSample("Render sync");
            _spriteRenderSystem.Update(World, _cameraSystem.Forward, _cameraSystem.Up);   // v2.4 : 板 (Transform.Changed は下ろさない。RenderSync より前)
            _live2DSystem.Update(World, _cameraSystem.Forward, _cameraSystem.Up);         // v7.9 L2D2 : Live2D のモデルを動かす / 板
            _renderSyncSystem.Update(World);
            Profiler.EndSample();
            Profiler.BeginSample("Mesh LOD");
            _lodSystem.Update(World, Assets, _cameraSystem, ProjectSettings.Current.Rendering.LodBias);   // v7.6 ST2 : 描画オブジェクトができた後 / カメラの後
            Graphics.ClusterCulling = ProjectSettings.Current.Rendering.ClusterCulling;   // v7.8 ST5
            Profiler.EndSample();
            Profiler.BeginSample("Skinning + previews");
            _skinningSystem.Update(World, Assets);   // AN4 : 曲げる物の骨の行列を C++ へ (描画オブジェクトができた後)
            Graphics.UpdatePreviews(Time.DeltaTime);   // AN5 : プレビューの窓の世界 (骨 / 行列 / 描画オブジェクト / 曲げる)
            Profiler.EndSample();
            Profiler.BeginSample("Lights + particles + audio");
            _lightSystem.Update(World, Graphics, _cameraSystem.Position);   // v2.2 : 影はカメラに近いライトから
            _particleSystem.Update(World);   // GPU パーティクルのエミッター (出す数) を C++ へ
            _visualEffectSystem.GameRunning = IsPlaying;   // v5.7 VX7 : イベントの音 / OnVfxEvent はゲームの再生中だけ
            _visualEffectSystem.Update(World);   // v5.1 VX1 : VFX のエミッター (出す数 / LUT) を C++ へ
            try { if (IsPlaying) _visualEffectSystem.Dispatch(World, _systems); }   // v5.7 VX7 : 粒のイベント → Behaviour の OnVfxEvent
            catch (Exception ex) when (GameCodeException != null) { GameCodeException(ex); }
            if (IsPlaying) _audioSystem.Update(World, _cameraSystem.Position, _cameraSystem.Forward, _cameraSystem.Up);   // 編集中は鳴らさない (ED3)。聞く位置が無ければカメラ (ED6。v4.2 : 向きも)
            else           _audioSystem.UpdateStopped();   // v1.6 : 外された AudioSource のボイスは編集中も消す (以前は Stop 後も鳴り続けた)
                                                           // v4.1 : 一時停止中は鳴っている音 (カットシーンの音も) を一時停止する (以前は鳴り続けた)

            // 描画パイプラインが 1 フレーム分の命令を積む (以前は C++ が決まった描き方で描いていた)
            Profiler.EndSample();
            Profiler.BeginSample("Render pipeline (commands)");
            Graphics.ShadowLightIndex = _lightSystem.ShadowLightIndex;
            Graphics.LocalShadowSlices = _lightSystem.LocalShadowSlices;
            Graphics.BeginFrame();
            Profiler.EndSample();

            UpdateMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (Time.TotalTime >= 1.0) { _updateTotalMs += UpdateMilliseconds; _updateFrames++; }   // 起動直後は除く
            NativeMethods.Renderer_ReportProfilerValue("C# update (ms)", UpdateMilliseconds);
            NativeMethods.Renderer_ReportProfilerValue("C# transforms sent", _renderSyncSystem.TransformsSentLastFrame);
            if (_lodSystem.LodObjects > 0)   // v7.6 ST2
            {
                NativeMethods.Renderer_ReportProfilerValue("Mesh LOD objects", _lodSystem.LodObjects);
                NativeMethods.Renderer_ReportProfilerValue("Mesh LOD switches", _lodSystem.SwitchedLastFrame);
            }
            NativeMethods.Renderer_ReportProfilerValue("Lights", _lightSystem.LightCount);
            if (Live2DRuntime.InstanceCount > 0)   // v7.9 L2D2
            {
                NativeMethods.Renderer_ReportProfilerValue("Live2D models", Live2DRuntime.InstanceCount);
                NativeMethods.Renderer_ReportProfilerValue("Live2D drawn", Live2DRuntime.DrawnLastFrame);
                NativeMethods.Renderer_ReportProfilerValue("Live2D system (ms)", _live2DSystem.LastMilliseconds);
            }
            NativeMethods.Renderer_ReportProfilerValue("Shadowed local lights", _lightSystem.LocalShadowLights);   // v2.2
            NativeMethods.Renderer_ReportProfilerValue("Sounds playing", _audioSystem.PlayingCount);
            if (_bonePhysicsSystem.InstanceCount > 0 || _bonePhysicsSystem.Culled > 0 || _bonePhysicsSystem.Sleeping > 0)   // v6.3 BP1 / v6.5 BP3
            {
                NativeMethods.Renderer_ReportProfilerValue("Bone physics (ms)", _bonePhysicsSystem.LastMilliseconds);
                NativeMethods.Renderer_ReportProfilerValue("Bone physics particles", _bonePhysicsSystem.ParticleCount);
                NativeMethods.Renderer_ReportProfilerValue("Bone physics steps", _bonePhysicsSystem.Steps);
                NativeMethods.Renderer_ReportProfilerValue("Bone physics instances", _bonePhysicsSystem.InstanceCount);   // v6.5 BP3
                NativeMethods.Renderer_ReportProfilerValue("Bone physics culled", _bonePhysicsSystem.Culled + _bonePhysicsSystem.Sleeping);
            }
            if (GameEngine.UI.Manager!.Widgets.Count > 0)
            {
                NativeMethods.Renderer_ReportProfilerValue("UI widgets", GameEngine.UI.Manager.Widgets.Count);
                NativeMethods.Renderer_ReportProfilerValue("UI quads", GameEngine.UI.Manager.LastQuadCount);
                NativeMethods.Renderer_ReportProfilerValue("UI update (ms)", GameEngine.UI.Manager.LastMilliseconds);
            }
            if (_physicsLoaded)
            {
                NativeMethods.Renderer_ReportProfilerValue("Physics step (ms)", Physics.StepMs);
                NativeMethods.Renderer_ReportProfilerValue("Physics broadphase (ms)", Physics.BroadphaseMs);
                NativeMethods.Renderer_ReportProfilerValue("Physics narrowphase (ms)", Physics.NarrowphaseMs);
                NativeMethods.Renderer_ReportProfilerValue("Physics bodies", Physics.Bodies);
                NativeMethods.Renderer_ReportProfilerValue("Physics moved", Physics.MovedBodies);
                NativeMethods.Renderer_ReportProfilerValue("Physics candidates", Physics.Candidates);
                NativeMethods.Renderer_ReportProfilerValue("Physics overlaps", Physics.Overlaps);
                if (Physics.RigidBodies > 0 || Physics.Joints > 0)
                {
                    NativeMethods.Renderer_ReportProfilerValue("Physics solver (ms)", Physics.SolverMs);
                    NativeMethods.Renderer_ReportProfilerValue("Physics rigid bodies", Physics.RigidBodies);
                    NativeMethods.Renderer_ReportProfilerValue("Physics awake bodies", Physics.AwakeBodies);
                    NativeMethods.Renderer_ReportProfilerValue("Physics islands", Physics.Islands);
                    NativeMethods.Renderer_ReportProfilerValue("Physics contacts solved", Physics.ContactConstraints);
                    NativeMethods.Renderer_ReportProfilerValue("Physics joints", Physics.Joints);
                    NativeMethods.Renderer_ReportProfilerValue("Physics fixed steps", Physics.FixedSteps);
                }
            }
            DebugDraw.Flush();   // 確認用の線 (このフレームの描画の最後に描かれる)

            Profiler.BeginSample("Render (native : wait + record + present)");
            Graphics.RenderFrame(_commands);
            Profiler.EndSample();
            NativeMethods.Renderer_ReportProfilerValue("Render commands", _commands.Count);
            Input.EndFrame();
            Profiler.EndFrame();   // v1.10
            if (!_window.Visible && !_closed)
            {
                // v2.2 : 隠して作った窓は、最初のフレームを描き終えてから出す (白い窓を見せない)
                _window.Show();
                _window.Activate();
                WindowShown?.Invoke();
            }
        }
    }

    // ---------- シーンの保存 / 読み込み (JSON。ED1) ----------

    /// <summary>今の World の全部のエンティティを JSON のシーンに保存する</summary>
    public void SaveScene(string path) => SceneSerializer.SaveFile(World, path);

    /// <summary>
    /// シーンを読み込む。additive = false なら今のエンティティを全部消してから読む (v1.14 : 永続シーン (DontDestroyOnLoad) の物は残る)
    /// 読めなかった物 (知らない型 / 無いアセット) はコンソールに出して飛ばす。戻り値は作ったエンティティ
    /// v1.14 : 中身は Scenes (SceneManager) に任せた。すぐ読む (ゲームのコードの中からは Scenes.LoadScene を使う。次のフレームの頭で読む)
    /// </summary>
    public List<Entity> LoadScene(string path, bool additive = false) =>
        Scenes.LoadSceneNow(path, additive ? LoadSceneMode.Additive : LoadSceneMode.Single);

    // ウィンドウを閉じる (Run が終わる)
    public void Quit()
    {
        if (!_window.IsDisposed) _window.Close();
    }

    // GPU の処理 (描画 + 転送) が全て終わるまで待つ (読み込み時間の計測など)
    public void WaitForGpu() => NativeMethods.Renderer_WaitForGpu();

    // プロファイラー (F1) に任意の値を表示する (同じ名前なら上書き)
    public void ReportProfilerValue(string name, double value) => NativeMethods.Renderer_ReportProfilerValue(name, value);

    public void Dispose()
    {
        // 2 回呼ばれても C++ 側を 2 回解放しないようにする
        if (_disposed) return;
        _disposed = true;

        if (_updateFrames > 0)
        {
            Console.WriteLine($"[Engine] C# update average {_updateTotalMs / _updateFrames:F3} ms ({_updateFrames} frames, entities {World.EntityCount})");
        }
        Gamepad.Shutdown();                 // 振動を止めてから解放される
        if (_audioLoaded) _cutsceneSystem.StopAll(World);   // v3.1 : カットシーンの音のボイス
        if (_audioLoaded) AudioNativeMethods.Audio_Shutdown();   // ボイス → XAudio2 → PCM の順に解放される
        if (_physicsLoaded) _bonePhysicsSystem.Clear();   // v6.3 BP1
        if (_physicsLoaded) PhysicsNativeMethods.Physics_Shutdown();
        _live2DSystem.Shutdown();           // v7.9 L2D2 : 板 / マテリアル / 外されたモデル
        Live2DRuntime.Detach();             // v7.9 L2D2 : 外の描画の登録と描く先を返す (描画を止める前)
        Graphics.Shutdown();                // レンダーターゲットを先に返す
        Assets.StopPreparations();          // v8.5 : 別のスレッドの下ごしらえ (C++ を使うので、解放する前に終わらせる)
        VfxGraphAsset.WaitAll();            // v5.5 VX5 : 別のスレッドの VFX のグラフのコンパイル (C++ を解放する前に終わらせる)
        NativeMethods.Renderer_CleanUp();   // GPU の完了を待ってから解放される
        Live2DRuntime.Shutdown();           // v7.9 L2D2 : Live2D.dll のモデルと GPU の物 (GPU が終わった後)
        if (!_window.IsDisposed) _window.Dispose();
    }
}

// ==========================================================================
// 編集中のカットシーンの確認 (v3.3 CS3。engine.CutscenePreview。Cutscene Editor が使う)
//   Show(cutscene, 秒, player) : ゲームを再生していない時に、その時間の値を編集中のシーンに書く (イベント / 音は無し。CameraCut のカメラは Camera に)
//   End() : 書いた値を全部元に戻す。シーンを保存する / 再生する前に必ず呼ぶ (Engine.BeginPlay も呼ぶ)
//   player : 役の差し替え (CutscenePlayer.Bindings) を使う物 (無ければ Entity.Null)
// ==========================================================================
public sealed class CutscenePreview
{
    private readonly Engine _engine;
    private readonly CutsceneSystem _system;

    internal CutscenePreview(Engine engine, CutsceneSystem system)
    {
        _engine = engine;
        _system = system;
    }

    public bool IsActive => _system.IsPreviewing;
    public Cutscene? Cutscene => _system.PreviewCutscene;
    /// <summary>確認している時間の CameraCut のカメラ (無ければ Entity.Null)</summary>
    public Entity Camera => _system.PreviewCamera;

    /// <summary>その時間 (秒) の値を書く。ゲームの再生中は何もしない</summary>
    public void Show(Cutscene cutscene, float seconds, Entity player = default)
    {
        if (_engine.IsPlaying) return;
        _system.Preview(_engine.World, cutscene, seconds, player);
    }

    /// <summary>v4.6 : その時間の値を書き、音も鳴らす (確認再生 / スクラブ。audio.Enabled = false なら鳴らさない)</summary>
    public void Show(Cutscene cutscene, float seconds, Entity player, CutscenePreviewAudio audio)
    {
        if (_engine.IsPlaying) return;
        _system.Preview(_engine.World, cutscene, seconds, player, audio);
    }

    /// <summary>v4.6 : 確認で鳴っている区間の音の数 / 最初の音の位置 (秒。無ければ -1) / 鳴らした数 / ずれを直した回数 (確認 / テスト用)</summary>
    public int VoicesPlaying => _system.PreviewVoicesPlaying;
    public float VoiceTime => _system.PreviewVoiceTime;
    public int VoicesStarted => _system.VoicesStarted;
    public int DriftCorrections => _system.DriftCorrections;

    /// <summary>書いた値を元に戻して、確認を終える</summary>
    public void End() => _system.EndPreview(_engine.World);

    /// <summary>確認で役に結んだ物 (まだなら Entity.Null)</summary>
    public Entity BoundEntity(string binding) => _system.PreviewBoundEntity(binding);
}
