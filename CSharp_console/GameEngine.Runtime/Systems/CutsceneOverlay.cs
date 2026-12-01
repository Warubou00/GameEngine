using System.Numerics;

namespace GameEngine;

// ==========================================================================
// カットシーンのフェード / 字幕を画面に出す (v3.4 CS4。Engine が毎フレーム、CutsceneSystem の Fade / Subtitle を渡す)
//   コードで作った UserWidget を 1 つ、一番手前 (ZOrder 100000) に出す : 全画面の色 (UImage) + 画面の下の字幕 (UTextBlock)
//   どちらも無い時は画面から外す (UI の描く数を増やさない)。マウスは当たらない (HitTestInvisible)
//   UI が全部外された時 (再生の終わり / シーンの切り替え) は、次に要る時に出し直す
// ==========================================================================
internal sealed class CutsceneOverlay
{
    private const int ZOrder = 100000;
    private UUserWidget? _widget;
    private UImage _fade = null!;
    private UTextBlock _text = null!;

    /// <summary>今出しているか (確認用)</summary>
    public bool Visible => _widget?.IsInViewport ?? false;
    public string SubtitleText => _text?.Text ?? "";
    public Vector4 FadeColor => _fade?.ColorAndOpacity ?? Vector4.Zero;

    public void Apply(Vector4 fade, string? subtitle)
    {
        var hasFade = fade.W > 0.001f;
        var hasText = !string.IsNullOrEmpty(subtitle);
        if (!hasFade && !hasText)
        {
            if (_widget?.IsInViewport == true) _widget.RemoveFromParent();
            return;
        }
        if (UI.Manager == null) return;
        _widget ??= build();
        if (!_widget.IsInViewport)
        {
            _widget.KeepOnSceneChange = true;
            _widget.AddToViewport(ZOrder);
        }
        _fade.ColorAndOpacity = fade;
        _fade.Visibility = hasFade ? UIVisibility.HitTestInvisible : UIVisibility.Hidden;
        _text.Text = subtitle ?? "";
        _text.Visibility = hasText ? UIVisibility.HitTestInvisible : UIVisibility.Hidden;
    }

    private UUserWidget build()
    {
        var root = new UCanvasPanel { Name = "CutsceneOverlay", Visibility = UIVisibility.HitTestInvisible };
        _fade = new UImage { Name = "Fade", ColorAndOpacity = Vector4.Zero };
        var fadeSlot = root.AddChild(_fade)!;
        fadeSlot.Anchors = UIAnchors.Fill;
        fadeSlot.Offsets = new UIMargin(0);
        _text = new UTextBlock
        {
            Name = "Subtitle",
            Text = "",
            Justification = UITextJustify.Center,
            WrapTextAt = 1100,
            ShadowOffset = new Vector2(2, 2),
            ShadowColorAndOpacity = new Vector4(0, 0, 0, 0.85f),
        };
        _text.Font.Size = 30;
        var textSlot = root.AddChild(_text)!;
        textSlot.Anchors = new UIAnchors(0.5f, 1f);
        textSlot.Alignment = new Vector2(0.5f, 1f);
        textSlot.Offsets = new UIMargin(0, -48, 1100, 120);
        textSlot.AutoSize = true;
        textSlot.ZOrder = 1;
        return UI.CreateWidget(root, new Vector2(1280, 720));
    }
}
