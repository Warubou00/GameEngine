using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v7.9 L2D2 : Live2D のモデルの絵を UI に出す
//   Source = 描く Live2DInstance (Live2DModel コンポーネントの live2D.Instance など)。持ち主ではない (消すのは Source の持ち主)
//   絵は乗算済みアルファのまま重ねる (縁が黒くならない)。大きさは ImageSize (0 なら Source の描く先の大きさ)
//   UI に出している間、Source は毎フレーム描かれる (Display = TextureOnly のモデルも描かれる)
//
//   var image = hud.GetWidget<ULive2DImage>("Character");
//   image.Source = GameObject.Find("Hiyori").GetComponent<Live2DModel>().Instance;
// ==========================================================================
public sealed class ULive2DImage : UWidget
{
    public Vector2 ImageSize = new(256, 256);
    public Vector4 ColorAndOpacity = Vector4.One;

    /// <summary>出す Live2D のモデル (null なら何も出さない)</summary>
    public Live2DInstance? Source { get; set; }

    protected override Vector2 ComputeDesiredSize(UIContext context)
    {
        if (ImageSize != Vector2.Zero) return ImageSize;
        return Source != null ? new Vector2(Source.Width, Source.Height) : Vector2.Zero;
    }

    protected internal override void Tick(float deltaTime)
    {
        // 見えている間は描いてもらう (コンポーネントの Display = TextureOnly でも描かれる)
        if (Source is { IsValid: true } source && IsVisible) source.RequestDraw();
    }

    protected override void OnPaint(UIPainter painter)
    {
        if (Source is not { IsValid: true } source) return;
        painter.TexturePremultiplied(source.TextureIndex, Vector2.Zero, Size, ColorAndOpacity);
    }
}
