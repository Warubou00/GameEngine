using System.Numerics;
using GameEngine.Native;

namespace GameEngine.Rendering;

// ==========================================================================
// レンダーターゲットの形式 (C++ の RHI::RenderTargetFormat と同じ番号)
// ==========================================================================
public enum RenderTextureFormat : uint
{
    RGBA8      = 0,   // 色 (0〜1)
    RGBA8_SRGB = 1,   // 色 (書く時に sRGB へ、読む時に線形へハードウェアが変換。アルベドなど)
    RGBA16F    = 2,   // HDR の色 / 法線
    RG16F      = 3,
    R16F       = 4,
    R32F       = 5,
    R8         = 6,   // 1 成分 (遮蔽など)
    RGB10A2    = 7,
    R11G11B10F = 8,   // HDR の色 (アルファ無し。RGBA16F の半分の大きさ)
    Depth32    = 9,   // 深度だけ (シャドーマップ)。SetRenderTargets の depth に指定し、後で読む (MSAA は不可)
}

// ==========================================================================
// レンダーターゲット (描画パスの描き先 / 後のパスで読むテクスチャ)
//   Create(format, scale) : 画面の大きさ × scale。ウィンドウのサイズが変わると C++ が自動で作り直す
//   BackBuffer / SceneDepth : 画面と、シーンの深度 (GPU カリングのオクルージョンもこれを使う)。消せない
//   sampleCount > 1 (MSAA) : 描画先にした後、全画面のシェーダーで読む時に C++ が 1 サンプルへ自動で解決する。
//                            SceneDepth と一緒に描画先にすると、深度も同じサンプル数になる (C++ が別に持つ)
//   以前は描画先がバックバッファ 1 枚に決まっていて、C# からは作れなかった
// ==========================================================================
public sealed class RenderTexture : IDisposable
{
    public static RenderTexture BackBuffer { get; } = new(0xFFFFFFFEu, owned: false, RenderTextureFormat.RGBA8, 1.0f) { _name = "BackBuffer" };
    public static RenderTexture SceneDepth { get; } = new(0xFFFFFFFDu, owned: false, RenderTextureFormat.R32F, 1.0f) { _name = "SceneDepth" };

    /// <summary>
    /// 普通のテクスチャ (UI のテクスチャの番号) を、全画面シェーダーの入力として渡す (v1.4。Skybox の空の画像)
    /// 読むだけ (描画先にはできない)。テクスチャの持ち主は呼んだ側
    /// </summary>
    internal static RenderTexture WrapTexture(uint texture) => new(0x40000000u | texture, owned: false, RenderTextureFormat.RGBA8, 0.0f);

    /// <summary>v2.5 : 何も指さない (全画面シェーダーの入力に渡すと、既定のテクスチャ (白) を読む)</summary>
    internal static RenderTexture Invalid { get; } = new(NativeMethods.InvalidHandle, owned: false, RenderTextureFormat.RGBA8, 0.0f) { _name = "White (default)" };

    private readonly bool _owned;

    internal uint Handle { get; private set; }
    public RenderTextureFormat Format { get; }
    public float Scale { get; }   // 0 なら大きさ固定
    public Vector4 ClearColor { get; }
    public int SampleCount { get; }   // MSAA のサンプル数 (頼んだ数。GPU が対応していなければ C++ が下げる)
    public bool IsValid => Handle != NativeMethods.InvalidHandle;

    private string? _name;

    /// <summary>
    /// 名前 (v1.10 P2。プロファイラー / PIX / RenderDoc / D3D12 のデバッグレイヤーに出る。画面の大きさが変わって作り直しても残る)
    /// </summary>
    public string? Name
    {
        get => _name;
        set
        {
            _name = value;
            if (_owned && IsValid) NativeMethods.Renderer_SetRenderTargetName(Handle, value ?? "");
        }
    }

    private RenderTexture(uint handle, bool owned, RenderTextureFormat format, float scale, Vector4 clearColor = default, int sampleCount = 1)
    {
        Handle      = handle;
        _owned      = owned;
        Format      = format;
        Scale       = scale;
        ClearColor  = clearColor;
        SampleCount = sampleCount;
    }

    /// <summary>画面の大きさに合わせたレンダーターゲットを作る</summary>
    /// <param name="clearColor">最適化クリア値 (RenderCommandBuffer.ClearColor で同じ色を使うと速い)</param>
    /// <param name="sampleCount">MSAA のサンプル数 (1 なら MSAA なし)</param>
    /// <param name="name">名前 (v1.10 P2。プロファイラー / PIX などに出る。null なら付けない)</param>
    public static RenderTexture Create(RenderTextureFormat format, float scale = 1.0f, Vector4 clearColor = default, int sampleCount = 1, string? name = null)
    {
        var samples = Math.Max(1, sampleCount);
        var desc = new NativeMethods.RenderTargetDesc { Format = (uint)format, Scale = scale, ClearColor = clearColor, SampleCount = (uint)samples, ArraySize = 1 };
        var texture = CreateNative(ref desc, format, scale, clearColor, samples);
        if (name != null) texture.Name = name;
        return texture;
    }

    /// <summary>大きさ固定のレンダーターゲットを作る (リサイズしても変わらない)</summary>
    /// <param name="arraySize">配列の枚数 (Depth32 だけ。カスケードのシャドーマップ。SetRenderTargets の depthSlice で選ぶ)</param>
    public static RenderTexture CreateFixed(RenderTextureFormat format, uint width, uint height, Vector4 clearColor = default, int arraySize = 1, string? name = null)
    {
        var desc = new NativeMethods.RenderTargetDesc { Format = (uint)format, Scale = 0.0f, Width = width, Height = height, ClearColor = clearColor, SampleCount = 1,
                                                        ArraySize = (uint)Math.Max(1, arraySize) };
        var texture = CreateNative(ref desc, format, 0.0f, clearColor);
        if (name != null) texture.Name = name;   // v1.10 P2
        return texture;
    }

    private static RenderTexture CreateNative(ref NativeMethods.RenderTargetDesc desc, RenderTextureFormat format, float scale, Vector4 clearColor, int sampleCount = 1)
    {
        var handle = NativeMethods.Renderer_CreateRenderTarget(ref desc);
        if (handle == NativeMethods.InvalidHandle)
        {
            throw new InvalidOperationException($"Failed to create render texture ({format}). See the log above.");
        }
        return new RenderTexture(handle, owned: true, format, scale, clearColor, sampleCount);
    }

    // 消すと GPU の完了を待つ (描画パイプラインを切り替える時だけ使う想定)
    public void Dispose()
    {
        if (!_owned || !IsValid) return;
        NativeMethods.Renderer_DestroyRenderTarget(Handle);
        Handle = NativeMethods.InvalidHandle;
    }
}

// ==========================================================================
// 全画面に描くシェーダー (ライティング / ポストエフェクト)
//   ファイルの VSFullscreen と、entry のピクセルシェーダーを使う。同じものを 2 回読んでも同じハンドルになる
// ==========================================================================
public sealed class FullscreenShader
{
    internal uint Handle { get; }
    public string Path  { get; }
    public string Entry { get; }

    private FullscreenShader(uint handle, string path, string entry)
    {
        Handle = handle;
        Path   = path;
        Entry  = entry;
    }

    /// <param name="path">シェーダーのファイル (実行ファイルからの相対パス。例 : "../Shader/postProcess.shader")</param>
    public static FullscreenShader Load(string path, string entry)
    {
        var handle = NativeMethods.Renderer_LoadFullscreenShader(path, entry);
        if (handle == NativeMethods.InvalidHandle)
        {
            throw new InvalidOperationException($"Failed to load fullscreen shader {path} : {entry}. See the log above.");
        }
        var shader = new FullscreenShader(handle, path, entry);
        Loaded[handle] = shader;   // v1.13 P4 : Frame Debugger が番号から名前を出す
        return shader;
    }

    /// <summary>
    /// v2.5 : ソースから作る (プロジェクトのポストエフェクト)。source に VSFullscreen と entry が入っていること。
    /// name は Frame Debugger の表示 / エラーの名前。作り直す時は新しい番号になる (前の物もそのまま使える)。
    /// 失敗したら null (error にコンパイラーの文)
    /// </summary>
    public static unsafe FullscreenShader? FromSource(string source, string name, string entry, out string? error)
    {
        var sourceBytes = System.Text.Encoding.UTF8.GetBytes(source + "\0");
        var nameBytes   = System.Text.Encoding.UTF8.GetBytes(name + "\0");
        var entryBytes  = System.Text.Encoding.UTF8.GetBytes(entry + "\0");
        var errorBytes  = new byte[8192];
        uint handle;
        fixed (byte* s = sourceBytes)
        fixed (byte* n = nameBytes)
        fixed (byte* e = entryBytes)
        fixed (byte* err = errorBytes)
        {
            handle = NativeMethods.Renderer_CreateFullscreenShaderSource(s, n, e, err, (uint)errorBytes.Length);
        }
        if (handle == NativeMethods.InvalidHandle)
        {
            var length = Array.IndexOf(errorBytes, (byte)0);
            error = System.Text.Encoding.UTF8.GetString(errorBytes, 0, length < 0 ? errorBytes.Length : length);
            if (string.IsNullOrWhiteSpace(error)) error = "Failed to compile the shader. See the log above.";
            return null;
        }
        error = null;
        var shader = new FullscreenShader(handle, name, entry);
        Loaded[handle] = shader;
        return shader;
    }

    /// <summary>読んだ全画面シェーダー (番号 → シェーダー。v1.13 P4 : Frame Debugger の表示)</summary>
    public static IReadOnlyDictionary<uint, FullscreenShader> LoadedShaders => Loaded;
    internal static readonly Dictionary<uint, FullscreenShader> Loaded = new();
}
