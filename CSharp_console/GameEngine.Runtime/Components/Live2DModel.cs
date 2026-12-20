using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v7.9 L2D2 : Live2D Cubism のモデル (Live2D.dll。無い時は何も出ない)
//   Model の model3.json を読み、モーション / 表情 / まばたき / 呼吸 / 物理 / ポーズで動かして、自分のテクスチャ (TextureWidth × TextureHeight) に描く
//   Display = Billboard : そのテクスチャを Transform の位置の板に出す (半透明。大きさは Height (m) × テクスチャの縦横比)
//   Display = TextureOnly : 板に出さない。使う側が毎フレーム Instance.RequestDraw() を呼んだ時だけ描く
//                           (UI の ULive2DImage.Source = live2D.Instance なら ULive2DImage が呼ぶ)
//   IdleMotionGroup のモーションを、他のモーションが流れていない間に繰り返す (空なら流さない)
//
//   // スクリプトから
//   ref var live2D = ref GetComponent<Live2DModel>();
//   live2D.Instance?.StartMotion("Tap@Body", 0);          // グループの名前は model3.json の Motions
//   if (Input.GetMouseButtonDown(MouseButtons.Left) && Live2DPicking.RaycastMouse(World, out var hit) && hit.HitArea == "Body") ...   // v7.10 : クリック
//   live2D.Instance?.SetParameter("ParamAngleX", 30f);
//   live2D.Expression = "f01";
// ==========================================================================

/// <summary>Live2D のモデルの出し方</summary>
public enum Live2DDisplay
{
    /// <summary>Transform の位置の板に出す</summary>
    Billboard,
    /// <summary>板に出さない (UI などで使う。RequestDraw された時だけ描く)</summary>
    TextureOnly,
}

[ComponentInfo(DisplayName = "Live2D Model", Category = "Rendering")]
public struct Live2DModel : IComponent
{
    /// <summary>model3.json (アセットのパス)</summary>
    [AssetPath(AssetKind.Live2DModel)] public string Model;

    /// <summary>描くテクスチャの大きさ (ピクセル)</summary>
    public int TextureWidth;
    public int TextureHeight;

    public Live2DDisplay Display;

    /// <summary>板の高さ (m)。幅はテクスチャの縦横比で決まる</summary>
    public float Height;
    /// <summary>板の中心 (0,0 = 左下 / 1,1 = 右上)</summary>
    public Vector2 Pivot;
    public SpriteBillboard Billboard;

    /// <summary>モデルに掛ける色 (A = 不透明度)</summary>
    public Vector4 Color;
    /// <summary>テクスチャの中のモデルの大きさ (1 = キャンバスの高さ = テクスチャの高さ)</summary>
    public float ModelScale;
    /// <summary>テクスチャの中でずらす量 (-1〜1。上が +)</summary>
    public Vector2 ModelOffset;

    /// <summary>他のモーションが流れていない間に流すグループ (空 = 流さない)</summary>
    public string IdleMotionGroup;
    /// <summary>付ける表情 (空 = 付けない)</summary>
    public string Expression;
    /// <summary>時間の速さ (1 = そのまま)</summary>
    public float Speed;

    public bool EyeBlink;
    public bool Breath;
    public bool Physics;
    public bool Pose;
    public bool LipSync;
    /// <summary>マスクを描画ごとに作る (重いがきれい)</summary>
    public bool HighPrecisionMask;

    // ---------- エンジンが使う ----------
    internal Live2DInstance? LoadedInstance;
    internal string? LoadedPath;
    internal string? LoadErrorText;      // v7.10 : 読めなかった理由 (Inspector に出す)
    internal uint OwnerPlusOne;          // 読んだエンティティの番号 + 1 (写した物が同じモデルを使わないように)
    internal string? AppliedExpression;
    internal uint RenderObject;          // 板の C++ の描画オブジェクト (InvalidHandle = 無し)
    internal uint MaterialHandle;        // 板のマテリアル (InvalidHandle = 無し)
    internal uint AppliedTexture;        // マテリアルに付けたテクスチャの番号
    internal Vector4 AppliedColor;
    internal uint AppliedFlagsPlusOne;
    internal Matrix4x4 SentMatrix;
    internal bool HasSentMatrix;

    public Live2DModel()
    {
        Model = "";
        TextureWidth = 1024;
        TextureHeight = 1024;
        Display = Live2DDisplay.Billboard;
        Height = 2.0f;
        Pivot = new Vector2(0.5f, 0.5f);
        Billboard = SpriteBillboard.None;
        Color = Vector4.One;
        ModelScale = 1.0f;
        IdleMotionGroup = "Idle";
        Expression = "";
        Speed = 1.0f;
        EyeBlink = Breath = Physics = Pose = LipSync = true;
        RenderObject = Native.NativeMethods.InvalidHandle;
        MaterialHandle = Native.NativeMethods.InvalidHandle;
        AppliedTexture = Native.NativeMethods.InvalidHandle;
    }

    public Live2DModel(string model) : this() => Model = model;

    /// <summary>読み込んだモデル (読めていなければ null)。モーション / 表情 / パラメーターはこれで</summary>
    public readonly Live2DInstance? Instance => LoadedInstance;

    /// <summary>v7.10 : 読めなかった理由 (読めた / まだ読んでいない時は null)</summary>
    public readonly string? LoadError => LoadErrorText;
}
