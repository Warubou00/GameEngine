using System.Numerics;
using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// Live2D (v7.10) の見本 (シーン : Assets/Scenes/live2d_demo.scene.json。エディターの Assets > Create Live2D Samples で作る)
//   Live2D Model (板) に付けて使う :
//     クリック : 板の TapArea (既定 Body) の HitArea に当たったら TapMotion (既定 Tap@Body) を再生 (Live2DPicking.RaycastMouse)
//     1 : Idle 以外のモーションのグループを順に再生 / 2 : 表情を順に替える (表情の無いモデルなら何もしない)
//   ShowWindow なら、右下に同じモデルの UI の窓 (ULive2DImage) と、最後に当たった所を出す
// ==========================================================================
public struct Live2DDemo : IComponent
{
    [Tooltip("HitArea name that starts TapMotion when clicked")]
    public string TapArea = "Body";
    [Tooltip("Motion group played when TapArea is clicked")]
    public string TapMotion = "Tap@Body";
    [Tooltip("Show the same model in a UI window at the bottom right")]
    public bool ShowWindow = true;

    // 確認用 (Inspector / テスト)
    public int Taps;
    public string LastHitArea = "";

    public Live2DDemo()
    {
    }
}

[GameSystem]
public sealed class Live2DDemoSystem : Behaviour<Live2DDemo>
{
    private ULive2DImage? _image;
    private UTextBlock? _info;
    private int _motion, _expression;

    protected override void Start(ref Live2DDemo demo)
    {
        Console.WriteLine($"[Live2DDemo] ready (click {demo.TapArea} : {demo.TapMotion}, 1 : next motion group, 2 : next expression)");
        if (!Live2DInstance.IsAvailable) Console.WriteLine("[Live2DDemo] Live2D.dll is not found : the model is not shown");
        if (demo.ShowWindow && _image == null) createWindow();
    }

    protected override void Update(ref Live2DDemo demo)
    {
        if (!HasComponent<Live2DModel>()) return;
        ref var model = ref GetComponent<Live2DModel>();
        var instance = model.Instance;
        if (_image != null && _image.Source != instance) _image.Source = instance;
        if (instance == null) return;

        // クリック : 自分の板の、決めた HitArea に当たったらモーション
        if (Input.GetMouseButtonDown(MouseButtons.Left) && !UI.IsPointerOverUI && Live2DPicking.RaycastMouse(World, out var hit) && hit.Entity == Entity)
        {
            demo.LastHitArea = hit.HitArea ?? "";
            if (hit.HitArea == demo.TapArea && instance.GetMotionCount(demo.TapMotion) > 0)
            {
                instance.StartRandomMotion(demo.TapMotion, Live2DMotionPriority.Force);
                demo.Taps++;
                Console.WriteLine($"[Live2DDemo] tap {demo.TapArea} -> {demo.TapMotion} ({demo.Taps})");
            }
        }
        if (Input.GetKeyDown(Keys.D1))
        {
            var idle = model.IdleMotionGroup;
            var groups = instance.MotionGroups.Where(g => g != idle).ToArray();
            if (groups.Length > 0)
            {
                var group = groups[_motion++ % groups.Length];
                instance.StartRandomMotion(group, Live2DMotionPriority.Force);
                Console.WriteLine($"[Live2DDemo] motion {group}");
            }
        }
        if (Input.GetKeyDown(Keys.D2) && instance.Expressions.Count > 0)
        {
            model.Expression = instance.Expressions[_expression++ % instance.Expressions.Count];
            Console.WriteLine($"[Live2DDemo] expression {model.Expression}");
        }
        if (_info != null) _info.Text = $"taps {demo.Taps}  last hit {(demo.LastHitArea.Length > 0 ? demo.LastHitArea : "-")}\nclick {demo.TapArea} / 1 motion / 2 expression";
    }

    // 右下の窓 (1280 x 720 のデザインの大きさ)
    private void createWindow()
    {
        var canvas = new UCanvasPanel();
        canvas.AddChildToCanvas(new UBorder { Background = UIBrush.Rounded(new Vector4(0.05f, 0.06f, 0.1f, 0.6f), 8) }, new Vector2(1000, 380), new Vector2(270, 330));
        _image = new ULive2DImage { ImageSize = new Vector2(250, 250) };
        canvas.AddChildToCanvas(_image, new Vector2(1010, 390), new Vector2(250, 250));
        _info = new UTextBlock { Text = "", Font = new UIFont(16) };
        canvas.AddChildToCanvas(_info, new Vector2(1012, 648), new Vector2(250, 56));
        UI.CreateWidget(canvas, new Vector2(1280, 720)).AddToViewport(10);
    }
}
