using System.Numerics;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.5 : ポストエフェクトが描く時に使う物 (PostEffect.Render に渡る)
//   Source を読み、Destination へ描く。途中の絵は GetTemporary (エフェクトを描き終わると返る。同じフレームの後のエフェクトが使い回す)
//   描画パス (BeginPass) はエフェクトごとに自動で付く (Render Graph Viewer / Frame Debugger / プロファイラーに名前が出る)。
//   中で分けたい時は BeginPass("Bloom Downsample") のように囲む
// ==========================================================================
public sealed class PostEffectContext
{
    private readonly PostProcessStack _stack;
    private FullscreenShader? _copy;

    internal PostEffectContext(PostProcessStack stack) => _stack = stack;

    /// <summary>命令を積む先</summary>
    public RenderCommandBuffer Commands { get; private set; } = null!;
    /// <summary>読む絵 (前のエフェクトの結果。MSAA の絵も読める : C++ が解決した物を読む)</summary>
    public RenderTexture Source { get; private set; } = null!;
    /// <summary>描く先 (このエフェクトの結果)</summary>
    public RenderTexture Destination { get; private set; } = null!;
    public PostEffectPoint Point { get; private set; }
    /// <summary>HDR (線形) の絵か (トーンマップの前)。false なら画面の色 (RGBA8)</summary>
    public bool IsHdr { get; private set; }
    /// <summary>ワールドの法線 (Deferred の G-Buffer)。Forward は null (深度から作る)</summary>
    public RenderTexture? Normal { get; private set; }
    /// <summary>v2.8 : 金属 (x) / 粗さ (y) (Deferred の G-Buffer)。Forward は null</summary>
    public RenderTexture? Material => _stack.MaterialTexture;
    public GraphicsSettings Graphics { get; private set; } = null!;
    /// <summary>今描いているカメラの番号 (0 = メイン)</summary>
    public int Camera => Graphics.CurrentCamera;
    /// <summary>今の絵の形式 (一時的な絵を同じ形式で作る時)</summary>
    public RenderTextureFormat ColorFormat => IsHdr ? RenderTextureFormat.RGBA16F : RenderTextureFormat.RGBA8;
    /// <summary>画面の大きさ (ピクセル)</summary>
    public (int Width, int Height) ScreenSize => Graphics.ScreenSize;

    internal void Begin(RenderCommandBuffer cmd, PostEffectPoint point, RenderTexture source, RenderTexture destination, RenderTexture? normal, bool hdr, GraphicsSettings graphics)
    {
        Commands = cmd;
        Point = point;
        Source = source;
        Destination = destination;
        Normal = normal;
        IsHdr = hdr;
        Graphics = graphics;
    }

    /// <summary>一時的な絵を借りる (画面の大きさ × scale。このエフェクトを描き終わると返る)</summary>
    public RenderTexture GetTemporary(RenderTextureFormat format, float scale = 1.0f) => _stack.AcquireForEffect(format, scale);

    /// <summary>今の絵と同じ形式の一時的な絵を借りる</summary>
    public RenderTexture GetTemporary(float scale = 1.0f) => _stack.AcquireForEffect(ColorFormat, scale);

    /// <summary>target へ全画面のシェーダーを描く (parameters は g_Params。最大 8 個)</summary>
    public void DrawFullscreen(FullscreenShader shader, ReadOnlySpan<RenderTexture> inputs, ReadOnlySpan<float> parameters, RenderTexture target,
                               FullscreenBlend blend = FullscreenBlend.None)
    {
        Commands.SetRenderTarget(target);
        Commands.DrawFullscreen(shader, inputs, parameters, blend);
    }

    /// <summary>target へ全画面のシェーダーを描く (constants は PassData(i)。最大 64 個 / parameters は g_Params。最大 7 個)</summary>
    public void DrawFullscreenConstants(FullscreenShader shader, ReadOnlySpan<RenderTexture> inputs, ReadOnlySpan<Vector4> constants, ReadOnlySpan<float> parameters,
                                        RenderTexture target, FullscreenBlend blend = FullscreenBlend.None)
    {
        Commands.SetRenderTarget(target);
        Commands.DrawFullscreenConstants(shader, inputs, constants, parameters, blend);
    }

    /// <summary>source を target へ写す (大きさが違えば線形補間で縮小 / 拡大)</summary>
    public void Blit(RenderTexture source, RenderTexture target)
    {
        _copy ??= FullscreenShader.Load(ShaderPaths.PostProcess, "PSCopy");
        Commands.SetRenderTarget(target);
        Commands.DrawFullscreen(_copy, [source], []);
    }

    /// <summary>描画パスで囲む (エフェクトの中の区切り。using で閉じる)</summary>
    public RenderCommandBuffer.PassScope BeginPass(string name) => Commands.BeginPass(name);
}
