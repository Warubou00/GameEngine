namespace GameEngine.Rendering;

// ==========================================================================
// v2.5 : ポストエフェクト (エンジン共通のエフェクトも、プロジェクトのエフェクトも同じ作り方)
//
//   作り方 (C#。複数のパス / 自分のレンダーターゲットが要る時) :
//     public sealed class MySettings : PostEffectSettings
//     {
//         [Range(0, 1)] public float Intensity = 0.0f;   // public なフィールドが値 (プロファイルに保存され、Volume で混ざる)
//     }
//     [PostEffect("Project/My Effect", Point = PostEffectPoint.BeforeTonemap, Order = 500)]
//     public sealed class MyEffect : PostEffect<MySettings>
//     {
//         protected override bool IsActive(MySettings s) => s.Intensity > 0;   // 何もしない時は false (パスを積まない)
//         protected override void Render(PostEffectContext ctx, MySettings s)
//         {
//             // 毎回 Load してよい (読んだ物を覚えている。ファイルを保存すると作り直した物が返る)
//             var shader = PostEffectShader.Load("Assets/Shaders/My.hlsl", "PSMy");
//             ctx.DrawFullscreenConstants(shader, [ctx.Source, RenderTexture.SceneDepth], [new Vector4(s.Intensity, 0, 0, 0)], [], ctx.Destination);
//         }
//     }
//   シェーダーだけで作る時は Assets の「名前.posteffect.hlsl」(// @posteffect を書く。ShaderPostEffect)
//
//   効かせ方 : ポストプロセスのプロファイル (.postprocess.json) をカメラ (Camera.PostProcessProfile) か
//              Volume (Volume.Profile) に付ける。カメラの物 → Volume (Priority の順、入った深さ × Weight) の順に混ぜる
//   エフェクトはカメラ (のパイプライン) ごとに 1 つ作られる (レンダーターゲットを持てる)。使わなくなったら Dispose
//   以前はポストエフェクトがトーンマップ / FXAA / SSAO だけで、決まった物しか無かった
// ==========================================================================

/// <summary>ポストエフェクトを差し込む所 (描く順)</summary>
public enum PostEffectPoint
{
    /// <summary>不透明の後、半透明の前 (HDR。反射など。半透明は上に描かれる)</summary>
    AfterOpaque = 0,
    /// <summary>半透明 / パーティクルの後、トーンマップの前 (HDR。ぼかし / 被写界深度 / ブルームなど)</summary>
    BeforeTonemap = 1,
    /// <summary>トーンマップの後、FXAA の前 (画面の色。アウトラインなど)</summary>
    AfterTonemap = 2,
    /// <summary>一番最後 (画面の色。モザイクなど。FXAA の後)</summary>
    AfterAntiAliasing = 3,
}

/// <summary>ポストエフェクトのクラスに付ける (名前はプロファイルに保存される。"Project/名前" のように / で分けるとメニューが分かれる)</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PostEffectAttribute : Attribute
{
    public string Name { get; }
    public PostEffectPoint Point { get; set; } = PostEffectPoint.BeforeTonemap;
    /// <summary>同じ所の中で描く順 (小さい物から)。エンジン共通の物は 100〜900 を使う</summary>
    public int Order { get; set; } = 500;
    /// <summary>
    /// v2.7 : プロファイルに無くても既定の値で使う (描くかどうかは IsActive が決める)。
    /// Object Outline のように、コンポーネントを付けただけで効いてほしいエフェクト用。カメラの PostProcessing / Post FX は守る
    /// </summary>
    public bool Implicit { get; set; }
    public PostEffectAttribute(string name) => Name = name;
}

/// <summary>
/// ポストエフェクトの値 (public なフィールド : float / int / bool / enum / Vector2〜4 / string (テクスチャのパス))。
/// float / Vector は Volume の重みで線形に混ざり、それ以外は重みが 0.5 を超えた方の値になる。
/// フィールドの初期値がエフェクトの既定の値 (プロファイルで「上書き」にしていない項目の値)
/// </summary>
public abstract class PostEffectSettings
{
}

/// <summary>ポストエフェクトの描き方 (カメラごとに 1 つ作られる)。PostEffect&lt;TSettings&gt; から作る</summary>
public abstract class PostEffect : IDisposable
{
    internal PostEffectDefinition Definition { get; set; } = null!;

    /// <summary>このエフェクトの名前 ([PostEffect] の Name)</summary>
    public string Name => Definition.Name;

    /// <summary>v2.6 : 描画の設定 (メインの平行光源など。IsActive の中からも読める。初めて混ぜる前は null)</summary>
    public GraphicsSettings? Graphics { get; internal set; }

    internal abstract bool IsActiveInternal(PostEffectSettings settings);
    internal abstract void RenderInternal(PostEffectContext context, PostEffectSettings settings);

    /// <summary>作ったレンダーターゲットなどを消す (カメラが無くなった / パイプラインを替えた / スクリプトを読み直した時)</summary>
    public virtual void Dispose()
    {
    }
}

public abstract class PostEffect<TSettings> : PostEffect where TSettings : PostEffectSettings, new()
{
    /// <summary>このフレームで何かするか (false ならパスを積まない。強さ 0 など)</summary>
    protected virtual bool IsActive(TSettings settings) => true;

    /// <summary>context.Source を読み、context.Destination へ描く (一時的な絵は context.GetTemporary)</summary>
    protected abstract void Render(PostEffectContext context, TSettings settings);

    internal sealed override bool IsActiveInternal(PostEffectSettings settings) => IsActive((TSettings)settings);
    internal sealed override void RenderInternal(PostEffectContext context, PostEffectSettings settings) => Render(context, (TSettings)settings);
}

/// <summary>
/// トーンマップと 1 回の全画面パスで行うエンジン共通の軽いエフェクト (Vignette / Chromatic Aberration)。
/// パスを積まない (PostProcessStack が Uber の値を集める)
/// </summary>
internal interface IUberPostEffect
{
    void WriteUber(ref UberValues values, PostEffectSettings settings);
    // v2.6 : トーンマップの前に自分の絵を作るか (Bloom / Lens Flare)。作った絵は UberValues に入れ、トーンマップが足す
    bool HasUberPass { get; }
    void RenderUber(PostEffectContext context, ref UberValues values, PostEffectSettings settings);
}

internal abstract class UberPostEffect<TSettings> : PostEffect<TSettings>, IUberPostEffect where TSettings : PostEffectSettings, new()
{
    protected sealed override void Render(PostEffectContext context, TSettings settings)
    {
    }

    protected abstract void WriteUber(ref UberValues values, TSettings settings);
    void IUberPostEffect.WriteUber(ref UberValues values, PostEffectSettings settings) => WriteUber(ref values, (TSettings)settings);

    // v2.6 : トーンマップの前に描く (context.Source = 最後の HDR。借りた絵はカメラを描き終わるまで使える)
    protected virtual bool HasUberPass => false;
    protected virtual void RenderUber(PostEffectContext context, ref UberValues values, TSettings settings)
    {
    }
    bool IUberPostEffect.HasUberPass => HasUberPass;
    void IUberPostEffect.RenderUber(PostEffectContext context, ref UberValues values, PostEffectSettings settings) => RenderUber(context, ref values, (TSettings)settings);
}
