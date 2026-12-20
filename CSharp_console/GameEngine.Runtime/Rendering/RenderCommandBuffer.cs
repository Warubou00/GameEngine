using System.Numerics;
using GameEngine.Native;

namespace GameEngine.Rendering;

// シーンを描く時のシェーダー (C++ の RHI::ScenePass と同じ番号)
public enum ScenePass : uint
{
    Forward = 0,   // ライティングまで 1 回で描く (HDR の色)
    GBuffer = 1,   // ディファード用 : アルベド / 法線 / 金属・粗さ (3 枚に描く)
    ForwardSplitAmbient = 2,   // Forward + SSAO 用 : 1 枚目にライトの光、2 枚目に環境光 (後で 環境光 × 遮蔽 を足す)
    Shadow  = 3,   // シャドーマップ : 深度だけ (DrawScene の view でライトの視点を選ぶ。半透明はアルファテスト)
    Overdraw = 4,  // v2.2 : 重なりを数える (深度を見ずに 1 を加算。描画先は R16F など 1 枚。エディターの DrawMap)
    Mask     = 5,  // v2.7 : アウトラインの印 (Outline の付いた物の番号を R8 へ。深度は描画先に付けない : シェーダーがシーンの深度を読む)
    Clusters = 6,  // v7.8 ST5 : 塊 (クラスター) ごとの色 (エディターの Clusters の表示。色 + 深度)
}

// シーンのどの物を描くか (C++ の RHI::RenderQueue と同じ番号)
public enum RenderQueue : uint
{
    Opaque      = 0,   // 不透明 (GPU カリング / オクルージョンはここで行う)
    Transparent = 1,   // 半透明 (Opaque の後に描くこと。G-Buffer には描けない)
}

// 全画面を描く時の重ね方
public enum FullscreenBlend : uint
{
    None     = 0,   // 上書き
    Additive = 1,   // 足す
    Alpha    = 2,   // アルファブレンド
    Premultiplied = 3,   // 乗算済みアルファ (色 + 描いてある色 × (1 - α))
}

// ==========================================================================
// 描画パスの命令の列 (Unity の CommandBuffer に当たる)
//   RenderPipeline.Render が毎フレーム積み、エンジンがまとめて 1 回の P/Invoke で C++ に渡す
//   (命令ごとに C++ を呼ぶと P/Invoke の分だけ遅いので、配列にためる。毎フレーム確保もしない)
// ==========================================================================
public sealed unsafe class RenderCommandBuffer
{
    private NativeMethods.RenderCommand[] _commands = new NativeMethods.RenderCommand[32];
    // v2.5 : 全画面のパスの値の塊 (DrawFullscreen の constants)。Submit で命令と一緒に C++ へ
    private Vector4[] _passData = new Vector4[256];
    private int _passDataCount;

    public int Count { get; private set; }

    /// <summary>このフレームの値の塊の数 (float4。確認用)</summary>
    public int PassDataCount => _passDataCount;

    /// <summary>1 回の DrawFullscreen に渡せる値の塊の数 (float4)</summary>
    public const int MaxPassConstants = 64;

    internal void Clear()
    {
        Count = 0;
        _passDataCount = 0;
    }

    private ref NativeMethods.RenderCommand Add(uint type)
    {
        if (Count == _commands.Length) Array.Resize(ref _commands, _commands.Length * 2);
        ref var command = ref _commands[Count++];
        command = default;
        command.Type  = type;
        command.Depth = NativeMethods.InvalidHandle;
        return ref command;
    }

    // ---------- 描画先 ----------

    /// <summary>描画先を 1 枚にする (depth : 深度。null なら深度なし)</summary>
    public void SetRenderTarget(RenderTexture color, RenderTexture? depth = null)
    {
        ref var command = ref Add(0);
        command.ColorCount = 1;
        command.Colors[0]  = color.Handle;
        command.Depth      = depth?.Handle ?? NativeMethods.InvalidHandle;
    }

    /// <summary>描画先を複数にする (最大 4 枚。G-Buffer など)</summary>
    /// <param name="depthSlice">depth が配列 (カスケードのシャドーマップ) の時、何枚目に描くか</param>
    public void SetRenderTargets(ReadOnlySpan<RenderTexture> colors, RenderTexture? depth = null, int depthSlice = 0)
    {
        if (colors.Length > NativeMethods.MaxPassColorTargets) throw new ArgumentException($"Up to {NativeMethods.MaxPassColorTargets} color targets.");
        ref var command = ref Add(0);
        command.ColorCount = (uint)colors.Length;
        for (int i = 0; i < colors.Length; i++) command.Colors[i] = colors[i].Handle;
        command.Depth = depth?.Handle ?? NativeMethods.InvalidHandle;
        command.Arg0  = (uint)Math.Max(0, depthSlice);
    }

    /// <summary>描画先の色を全部消す</summary>
    public void ClearColor(Vector4 color)
    {
        ref var command = ref Add(1);
        command.ClearColor = color;
    }

    /// <summary>描画先の深度を消す</summary>
    public void ClearDepth(float depth = 1.0f)
    {
        ref var command = ref Add(2);
        command.ClearDepth = depth;
    }

    /// <summary>
    /// v2.2 : DebugDraw の塗りつぶしの三角形 (Triangle / SolidBox など) を今の描画先へ描く (深度があれば深度を見て書く)
    /// wireframe : 辺だけを描く (陰なし。深度は見るが書かない。少し手前にずらすので、同じ三角形の塗りつぶしの上に重ねられる)
    /// brightness : 色の明るさの倍率 (塗りつぶしに重ねる辺を暗くする時など)
    /// </summary>
    public void DrawDebugTriangles(bool wireframe = false, float brightness = 1.0f)
    {
        ref var command = ref Add(13);
        command.Arg0 = wireframe ? 1u : 0u;
        command.Params[0] = MathF.Max(brightness, 0.0f);
    }

    // ---------- 描画 ----------

    /// <summary>シーン (MeshRenderer の付いた物) を今の描画先に描く</summary>
    /// <param name="view">視点 (0 = カメラ / 1〜 = 影のカスケード。C++ が行列を作る)</param>
    public void DrawScene(ScenePass pass, RenderQueue queue, int view = 0)
    {
        ref var command = ref Add(3);
        command.Arg0 = (uint)pass;
        command.Arg1 = (uint)queue;
        command.Inputs[0] = (uint)view;
    }

    /// <summary>全画面の三角形を描く</summary>
    /// <param name="inputs">シェーダーが読むテクスチャ (g_Inputs[0].x, .y, .z, .w, g_Inputs[1].x ... の順。最大 8)</param>
    /// <param name="parameters">シェーダーに渡す値 (g_Params[0].x ... の順。最大 8)</param>
    public void DrawFullscreen(FullscreenShader shader, ReadOnlySpan<RenderTexture> inputs, ReadOnlySpan<float> parameters,
                               FullscreenBlend blend = FullscreenBlend.None)
    {
        if (inputs.Length > NativeMethods.MaxPassInputs)     throw new ArgumentException($"Up to {NativeMethods.MaxPassInputs} inputs.");
        if (parameters.Length > NativeMethods.MaxPassParams) throw new ArgumentException($"Up to {NativeMethods.MaxPassParams} parameters.");
        ref var command = ref Add(4);
        command.Arg0 = shader.Handle;
        command.Arg1 = (uint)blend;
        for (int i = 0; i < NativeMethods.MaxPassInputs; i++) command.Inputs[i] = i < inputs.Length ? inputs[i].Handle : NativeMethods.InvalidHandle;
        for (int i = 0; i < parameters.Length; i++) command.Params[i] = parameters[i];
    }

    /// <summary>
    /// v2.5 : 全画面の三角形を描く (値を多く渡す形。ポストエフェクト)。constants はシェーダーが t5 の StructuredBuffer&lt;float4&gt; で読む
    /// (postProcess.shader / postEffectTemplate の PassData(i)。先頭の位置は g_Params[1].w)。parameters は g_Params[0].x〜g_Params[1].z (最大 7 個)
    /// </summary>
    public void DrawFullscreenConstants(FullscreenShader shader, ReadOnlySpan<RenderTexture> inputs, ReadOnlySpan<Vector4> constants,
                               ReadOnlySpan<float> parameters = default, FullscreenBlend blend = FullscreenBlend.None)
    {
        if (inputs.Length > NativeMethods.MaxPassInputs)         throw new ArgumentException($"Up to {NativeMethods.MaxPassInputs} inputs.");
        if (constants.Length > MaxPassConstants)                 throw new ArgumentException($"Up to {MaxPassConstants} constants.");
        if (parameters.Length > NativeMethods.MaxPassParams - 1) throw new ArgumentException($"Up to {NativeMethods.MaxPassParams - 1} parameters with constants.");
        var offset = _passDataCount;
        var count  = Math.Max(1, constants.Length);   // 0 個でも 1 個は読める所を指す
        if (_passDataCount + count > _passData.Length) Array.Resize(ref _passData, Math.Max(_passData.Length * 2, _passDataCount + count));
        if (constants.Length > 0) constants.CopyTo(_passData.AsSpan(_passDataCount));
        else _passData[_passDataCount] = Vector4.Zero;
        _passDataCount += count;

        ref var command = ref Add(4);
        command.Arg0 = shader.Handle;
        command.Arg1 = (uint)blend | NativeMethods.FullscreenPassData;
        for (int i = 0; i < NativeMethods.MaxPassInputs; i++) command.Inputs[i] = i < inputs.Length ? inputs[i].Handle : NativeMethods.InvalidHandle;
        for (int i = 0; i < parameters.Length; i++) command.Params[i] = parameters[i];
        command.Params[NativeMethods.MaxPassParams - 1] = offset;   // g_Params[1].w = 値の塊の先頭 (float4 の番号。2^24 までは float で正確)
    }

    // ---------- GPU パーティクル ----------

    /// <summary>GPU パーティクルの発生 / 更新 (/ ソート)。不透明を描いた後に置く (衝突でシーンの深度を読む)。1 フレームに 1 回</summary>
    public void UpdateParticles() => Add(5);

    /// <summary>GPU パーティクルを今の描画先へ描く (色の描画先だけを付けておく。深度はシェーダーがシーンの深度を読む)</summary>
    public void DrawParticles() => Add(6);

    // ---------- v5.1 VX1 : VFX (VisualEffect) ----------

    /// <summary>VFX の発生 / 更新 (/ ソート)。UpdateParticles と同じ所に置く。1 フレームに 1 回</summary>
    public void UpdateVfx() => Add(14);

    /// <summary>VFX を今の描画先へ描く (DrawParticles と同じ決まり)</summary>
    public void DrawVfx() => Add(15);

    /// <summary>
    /// v5.4 VX4 : VFX の歪みの粒 (Blend = Distortion) を今の描画先へ描く。source = 描く前の画面の写し (今の描画先とは別のテクスチャ)
    /// 粒の場所で source をずらして読み、描画先を置き換える (DrawVfx の後に置く)
    /// </summary>
    public void DrawVfxDistortion(RenderTexture source)
    {
        ref var command = ref Add(16);
        command.Inputs[0] = source.Handle;
        for (int i = 1; i < NativeMethods.MaxPassInputs; i++) command.Inputs[i] = NativeMethods.InvalidHandle;
    }

    /// <summary>
    /// v7.9 L2D2 : 外の描画 (Renderer_RegisterExternalDraw の番号 id の関数) を今の描画先 (1 サンプルの色) へ。arg は関数に渡す値。
    /// 描いた後、その描画先は読める状態になり描画先から外れる (この後に描くなら SetRenderTarget し直す)
    /// </summary>
    public void DrawExternal(uint id, uint arg)
    {
        ref var command = ref Add(17);
        command.Arg0 = id;
        command.Arg1 = arg;
    }

    // ---------- 自分のシェーダー (SH2) ----------

    /// <summary>
    /// 自分のシェーダーのマテリアルの物を、今の描画先へ描く (queue : 不透明 / 半透明。半透明は遠い順)
    /// DrawScene は描かない (まとめて描く道から外れている)。色の描画先 1 枚目に描く (2 枚目からは書かない)
    /// </summary>
    /// <param name="readDepth">
    /// true : シーンの深度を読むシェーダー (@depth read。雲など) だけを描く (SH3)。深度は描画先から外れ、シェーダーがテクスチャとして読む
    /// false : それ以外 (深度のテストをする)
    /// </param>
    public void DrawCustom(RenderQueue queue, bool readDepth = false)
    {
        ref var command = ref Add(7);
        command.Arg0 = readDepth ? 1u : 0u;
        command.Arg1 = (uint)queue;
        command.Params[0] = (float)Time.TotalTime;   // シェーダーの SurfaceInput.Time (エディターの編集中も進む。パーティクルと同じ)
    }

    // ---------- プレビューの窓 (AN5) ----------

    /// <summary>視点 view (1〜) の物と線を今の描画先へ描く (色 RGBA8 1 枚 + 深度 Depth32 を SetRenderTarget で付けておく)</summary>
    public void DrawPreview(int view)
    {
        ref var command = ref Add(8);
        command.Arg0 = (uint)view;
    }

    /// <summary>v1.5 : この後の描画をカメラ camera (Graphics の今のフレームのカメラの番号) で行う (影のカスケード / カリングも)</summary>
    public void SetCamera(int camera)
    {
        ref var command = ref Add(9);
        command.Arg0 = (uint)camera;
    }

    /// <summary>v1.5 : 次の SetRenderTarget までの描画を、今の描画先の一部 (ピクセル) だけにする</summary>
    public void SetViewport(float x, float y, float width, float height)
    {
        ref var command = ref Add(10);
        command.Params[0] = x;
        command.Params[1] = y;
        command.Params[2] = width;
        command.Params[3] = height;
    }

    // ---------- 描画パスの区切り (v1.10 P2) ----------
    //   描画の結果には影響しない。PIX / RenderDoc のイベントと、プロファイラーのパスごとの時間 (GPU / CPU) に使う
    //   using (cmd.BeginPass("Bloom")) { ... } のように囲む (入れ子にできる。閉じ忘れは C++ がフレームの終わりで閉じる)
    //   以前はシーン全体と UI の 2 区間しか GPU の時間が分からなかった

    private static readonly Dictionary<string, uint> _passIds = new();   // 名前 → C++ の番号 (同じ名前は同じ番号)

    /// <summary>描画パスを始める (EndPass と対。using で囲むと自動で EndPass)</summary>
    public PassScope BeginPass(string name)
    {
        if (!_passIds.TryGetValue(name, out var id))
        {
            id = NativeMethods.Renderer_RegisterPassName(name);
            _passIds[name] = id;
        }
        ref var command = ref Add(11);
        command.Arg0 = id;
        return new PassScope(this);
    }

    /// <summary>最後に始めた描画パスを終える</summary>
    public void EndPass() => Add(12);

    public readonly struct PassScope : IDisposable
    {
        private readonly RenderCommandBuffer? _buffer;
        internal PassScope(RenderCommandBuffer buffer) => _buffer = buffer;
        public void Dispose() => _buffer?.EndPass();
    }

    // 1 フレーム分を C++ へ渡して描く
    internal void Submit()
    {
        fixed (Vector4* data = _passData)
        {
            NativeMethods.Renderer_SetPassData(data, (uint)_passDataCount);   // v2.5 : 0 個でも呼ぶ (前のフレームの値を残さない)
        }
        fixed (NativeMethods.RenderCommand* commands = _commands)
        {
            NativeMethods.Renderer_Render(commands, (uint)Count);
        }
    }
}
