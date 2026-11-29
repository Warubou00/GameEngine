using System.Numerics;
using GameEngine;
using GameEngine.Rendering;

namespace GameEngine_console;

// ==========================================================================
// C# で作るポストエフェクトの見本 (v2.8。Assets > Create Post Effect Samples が書く)
//   2 つのパス : 1/2 の解像度で明るさを持ち上げる → 元の大きさで緑の視界 (ノイズ / 走査線 / 丸い縁) に混ぜる
//   シェーダーは Assets/Samples/PostEffects/NightVision.posteffect.hlsl (@posteffect を書かず、入口を自分で決める)
//   プロファイルの Add Effect > Project に "Samples/Night Vision" として出る。値は Volume で混ざる
// ==========================================================================
public sealed class NightVisionSettings : PostEffectSettings
{
    [Range(0.0f, 1.0f), Tooltip("0 = off")] public float Intensity = 0.0f;
    [Range(1.0f, 8.0f), Tooltip("Brightness amplification")] public float Gain = 3.0f;
    [Range(0.0f, 1.0f)] public float Noise = 0.25f;
    [Range(0.0f, 1.0f)] public float Scanlines = 0.3f;
    [Tooltip("Linear color of the vision")] public Vector3 Tint = new(0.3f, 1.0f, 0.35f);
}

[PostEffect("Samples/Night Vision", Point = PostEffectPoint.BeforeTonemap, Order = 950)]
public sealed class NightVisionEffect : PostEffect<NightVisionSettings>
{
    private const string Shader = "Assets/Samples/PostEffects/NightVision.posteffect.hlsl";

    protected override bool IsActive(NightVisionSettings s) => s.Intensity > 0.0f;

    protected override void Render(PostEffectContext ctx, NightVisionSettings s)
    {
        // 毎回 Load してよい (読んだ物を覚えている。ファイルを保存すると作り直した物が返る)
        var bright    = PostEffectShader.Load(Shader, "PSNightVisionBright");
        var composite = PostEffectShader.Load(Shader, "PSNightVisionComposite");
        var half = ctx.GetTemporary(0.5f);   // 描き終わると返る
        using (ctx.BeginPass("Night Vision Bright"))
            ctx.DrawFullscreenConstants(bright, [ctx.Source], [new Vector4(s.Gain, 0, 0, 0)], [], half);
        using (ctx.BeginPass("Night Vision Composite"))
            ctx.DrawFullscreenConstants(composite, [ctx.Source, RenderTexture.SceneDepth, PostEffectTextures.White, half],
                [new Vector4(s.Tint, s.Intensity), new Vector4(s.Noise, s.Scanlines, (float)Time.TotalTime, 0)], [], ctx.Destination);
    }
}
