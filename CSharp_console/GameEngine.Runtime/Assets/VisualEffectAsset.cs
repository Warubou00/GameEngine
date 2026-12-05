using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine;

// ==========================================================================
// v5.1 VX1 : VFX のアセット (.vfx.json。UE の Niagara System / Unity の VFX Graph の小さい版)
//   1 つのアセット = エミッター (Emitters) の集まり + パラメーター (Parameters。VisualEffect.SetFloat などで外から変える値)
//   エミッター = 決まったモジュールの組
//     Spawn      : 1 秒に出す数 (Rate) / 動いた 1 m に出す数 (PerDistance) / 一度に出す (Bursts) / 長さ (Duration。0 = ずっと) / ループ / 遅らせる秒
//     Initialize : 出す形 (Point / Sphere / Shell / Box / Disc / Cone / Line / Ring) / 向き / 速さ / 寿命 / 大きさ / 色 / 回転 / 受け継ぐ速度
//     Update     : 重力 / 空気抵抗 / 揺れ / カールノイズ / 大きさの曲線 / 色のグラデーション (寿命の間) / 深度の衝突
//     Render     : テクスチャ (無ければ形をシェーダーで描く) / フリップブック / 向き (カメラ / 速度 / 水平 / 縦) / 加算・半透明 / ソフト
//   粒の発生 / 動き / 描画はすべて GPU (vfxSim.shader / vfxDraw.shader)。CPU は毎フレーム、エミッターの位置と出す数を送るだけ
//   値の書き方 (VfxFloat) : 数 / [最小, 最大] (粒ごとにこの間で選ぶ) / {"Param": "名前"} (パラメーターの値)
//   色は線形 (1 を超えると光る)。角度は度
//   同じパスは同じインスタンス (AssetManager.LoadVisualEffect)。値を変えたら Changed() を呼ぶ
//   設計 : .claud/log/v6.0.0.0_vfx_design_2026-12-05.txt
// ==========================================================================
public sealed class VisualEffectAsset
{
    public const string Extension = ".vfx.json";
    /// <summary>今の形の番号 (ファイルの "Version")</summary>
    public const int FormatVersion = 1;

    public int Version = FormatVersion;
    public List<VfxParameter> Parameters = new();
    public List<VfxEmitter> Emitters = new();

    /// <summary>アセットのパス (読んだ物 / 保存した物。作っただけの物は null)</summary>
    [JsonIgnore] public string? Path { get; internal set; }
    /// <summary>変わった回数 (Changed / 読み直しで増える。VisualEffectSystem が見て送り直す)</summary>
    [JsonIgnore] public int ChangeCount { get; private set; }

    /// <summary>値を変えた後に呼ぶ</summary>
    public void Changed()
    {
        normalize();
        ChangeCount++;
    }

    public VfxParameter? FindParameter(string name) => Parameters.FirstOrDefault(p => p.Name == name);

    /// <summary>エミッターの寿命の最大 (出した物が全部消えるまでの秒)</summary>
    public float MaxLifetime(VfxParameterValues? values = null)
    {
        var max = 0.0f;
        foreach (var e in Emitters) max = MathF.Max(max, e.Initialize.Lifetime.Resolve(values).Max);
        return max;
    }

    // ---------------------------------------------------------------------
    // 既定の物 (Create > Visual Effect)
    // ---------------------------------------------------------------------
    public static VisualEffectAsset CreateDefault()
    {
        var asset = new VisualEffectAsset();
        asset.Parameters.Add(new VfxParameter { Name = "Rate", Type = VfxParameterType.Float, Value = new Vector4(40.0f, 0, 0, 0) });
        asset.Parameters.Add(new VfxParameter { Name = "Tint", Type = VfxParameterType.Color, Value = new Vector4(1.0f, 0.6f, 0.2f, 1.0f) });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Sparks",
            Spawn = new VfxSpawn { Rate = VfxFloat.FromParam("Rate") },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Cone, Radius = 0.1f, Angle = 20.0f,
                Speed = new VfxFloat(1.5f, 3.0f), Lifetime = new VfxFloat(0.8f, 1.4f), Size = new VfxFloat(0.03f, 0.06f),
                Color = new VfxColor { Param = "Tint", Value = Vector4.One },
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0.0f, -4.0f, 0.0f), Drag = 0.5f,
                SizeOverLife = VfxCurve.Linear(1.0f, 0.2f),
                ColorOverLife = VfxGradient.FadeOut(),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive },
        });
        asset.normalize();
        return asset;
    }

    // ---------------------------------------------------------------------
    // ParticleEmitter から (エディターの "Convert to Visual Effect")
    //   同じ式の物 : 出す形 (Box は半辺 = ShapeRadius) / 向き / 速さ / 寿命 / 重力 / 空気抵抗 / 揺れ / 回転 / 速度で伸ばす / 衝突
    //   大きさ : SizeStart → SizeEnd を大きさの曲線に / 色 : ColorStart → ColorEnd をグラデーションに
    //   Burst (一度に出す) はコードから書く値なので写さない (VisualEffect では Spawn.Bursts)
    // ---------------------------------------------------------------------
    public static VisualEffectAsset FromParticleEmitter(in ParticleEmitter p, string name = "Emitter", float softDistance = 0.3f)
    {
        var sizeStart = MathF.Max(0.0f, p.SizeStart);
        var sizeEnd   = MathF.Max(0.0f, p.SizeEnd);
        var baseSize  = MathF.Max(sizeStart, sizeEnd);
        var emitter = new VfxEmitter
        {
            Name = name,
            Spawn = new VfxSpawn { Rate = MathF.Max(0.0f, p.Rate) },
            Initialize = new VfxInitialize
            {
                Shape     = p.Shape switch { ParticleShape.Sphere => VfxShape.Sphere, ParticleShape.Shell => VfxShape.Shell, ParticleShape.Box => VfxShape.Box, ParticleShape.Disc => VfxShape.Disc, _ => VfxShape.Point },
                Radius    = p.ShapeRadius,
                BoxSize   = new Vector3(p.ShapeRadius),
                Direction = p.Direction,
                Spread    = p.ConeAngle,
                Speed     = new VfxFloat(p.SpeedMin, MathF.Max(p.SpeedMin, p.SpeedMax)),
                Lifetime  = new VfxFloat(p.LifeMin, MathF.Max(p.LifeMin, p.LifeMax)),
                Size      = baseSize,
                Color     = new VfxColor(Vector4.One),
                Rotation  = p.StretchScale > 0.0f ? 0.0f : new VfxFloat(0.0f, 360.0f),
                AngularVelocity = p.StretchScale > 0.0f || p.AngularSpeed == 0.0f ? 0.0f : new VfxFloat(-MathF.Abs(p.AngularSpeed), MathF.Abs(p.AngularSpeed)),
            },
            Update = new VfxUpdate
            {
                Gravity    = p.Gravity,
                Drag       = MathF.Max(0.0f, p.Drag),
                Turbulence = MathF.Max(0.0f, p.Turbulence),
                SizeOverLife  = baseSize > 0.0f && sizeStart != sizeEnd ? VfxCurve.Linear(sizeStart / baseSize, sizeEnd / baseSize) : null,
                ColorOverLife = p.ColorStart == Vector4.One && p.ColorEnd == Vector4.One ? null : new VfxGradient((0.0f, p.ColorStart), (1.0f, p.ColorEnd)),
                Collision   = p.Collide ? VfxCollisionMode.Bounce : VfxCollisionMode.None,
                Restitution = Math.Clamp(p.Restitution, 0.0f, 1.0f),
            },
            Render = new VfxRender
            {
                Shape  = p.Sprite switch { ParticleSprite.Spark => VfxSpriteShape.Spark, ParticleSprite.Ring => VfxSpriteShape.Ring, _ => VfxSpriteShape.SoftCircle },
                Blend  = p.Blend == ParticleBlend.Additive ? VfxBlend.Additive : VfxBlend.Alpha,
                Facing = p.StretchScale > 0.0f ? VfxFacing.Velocity : VfxFacing.Camera,
                StretchScale = MathF.Max(0.0f, p.StretchScale),
                SoftDistance = softDistance,
            },
        };
        var asset = new VisualEffectAsset();
        asset.Emitters.Add(emitter);
        asset.normalize();
        return asset;
    }

    // ---------------------------------------------------------------------
    // JSON
    // ---------------------------------------------------------------------
    internal static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(), new VfxVector3ArrayConverter(), new VfxVector4ArrayConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json).Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n";

    /// <summary>JSON から作る (読めなければ JsonException)</summary>
    public static VisualEffectAsset FromJson(string json, string? path = null)
    {
        var asset = JsonSerializer.Deserialize<VisualEffectAsset>(json, Json) ?? throw new JsonException("The visual effect is empty.");
        if (asset.Version > FormatVersion) throw new JsonException($"The visual effect format {asset.Version} is newer than this engine ({FormatVersion}).");
        asset.normalize();
        asset.Path = path;
        return asset;
    }

    /// <summary>同じインスタンスの中身を差し替える (ファイルが変わった時)</summary>
    public void SetJson(string json)
    {
        var o = FromJson(json);
        Version = o.Version; Parameters = o.Parameters; Emitters = o.Emitters;
        Changed();
    }

    /// <summary>写し (パスも)</summary>
    public VisualEffectAsset Clone() => FromJson(ToJson(), Path);

    private void normalize()
    {
        Version = FormatVersion;
        Parameters ??= new();
        Emitters ??= new();
        Parameters.RemoveAll(p => p == null);
        Emitters.RemoveAll(e => e == null);
        foreach (var p in Parameters) p.Name ??= "";
        foreach (var e in Emitters) e.Normalize();
    }

    public override string ToString() => Path ?? "(visual effect)";
}

// ==========================================================================
// パラメーター (外から変える値。VisualEffect.SetFloat / SetVector / SetColor / SetBool)
// ==========================================================================
public enum VfxParameterType { Float, Vector3, Color, Bool }

public sealed class VfxParameter
{
    public string Name = "";
    public VfxParameterType Type = VfxParameterType.Float;
    /// <summary>既定値 (Float = x / Vector3 = xyz / Color = 線形の rgba / Bool = x が 0 以外で true)</summary>
    public Vector4 Value;
}

// ==========================================================================
// エミッター
// ==========================================================================
public sealed class VfxEmitter
{
    public string Name = "Emitter";
    public bool Enabled = true;
    /// <summary>Bool のパラメーターの名前 (空 = 使わない)。false の間は新しく出さない</summary>
    public string EnabledParam = "";
    public VfxSpawn      Spawn      = new();
    public VfxInitialize Initialize = new();
    public VfxUpdate     Update     = new();
    public VfxRender     Render     = new();

    internal void Normalize()
    {
        Name ??= "Emitter";
        EnabledParam ??= "";
        Spawn ??= new();
        Initialize ??= new();
        Update ??= new();
        Render ??= new();
        Spawn.Bursts ??= new();
        Spawn.Bursts.RemoveAll(b => b == null);
        Spawn.Duration = MathF.Max(0.0f, finite(Spawn.Duration));
        Spawn.Delay    = MathF.Max(0.0f, finite(Spawn.Delay));
        foreach (var b in Spawn.Bursts)
        {
            b.Time     = MathF.Max(0.0f, finite(b.Time));
            b.Cycles   = Math.Max(1, b.Cycles);
            b.Interval = MathF.Max(0.01f, finite(b.Interval, 1.0f));
        }
        Initialize.Direction = Initialize.Direction.LengthSquared() > 1e-12f ? Vector3.Normalize(Initialize.Direction) : Vector3.UnitY;
        Initialize.Thickness = Math.Clamp(finite(Initialize.Thickness, 1.0f), 0.0f, 1.0f);
        Initialize.AspectRatio = MathF.Max(0.001f, finite(Initialize.AspectRatio, 1.0f));
        Update.SizeOverLife?.Normalize();
        Update.ColorOverLife?.Normalize();
        Render.Texture ??= "";
        Render.Columns = Math.Clamp(Render.Columns, 1, 32);
        Render.Rows    = Math.Clamp(Render.Rows, 1, 32);
        Render.Frames  = Math.Clamp(Render.Frames, 0, Render.Columns * Render.Rows);
        Render.SoftDistance = Math.Clamp(finite(Render.SoftDistance), 0.0f, 1.5f);
    }

    private static float finite(float v, float fallback = 0.0f) => float.IsFinite(v) ? v : fallback;

    /// <summary>フリップブックのコマの数 (Frames が 0 なら 列 × 行)</summary>
    public int FrameCount => Render.Frames > 0 ? Render.Frames : Render.Columns * Render.Rows;
}

public sealed class VfxSpawn
{
    /// <summary>1 秒に出す数</summary>
    public VfxFloat Rate = 10.0f;
    /// <summary>動いた 1 m に出す数 (軌跡)</summary>
    public VfxFloat PerDistance = 0.0f;
    /// <summary>出す長さ (秒。0 = ずっと。Rate も PerDistance も 0 なら Bursts を出し終えたら終わる)</summary>
    public float Duration;
    /// <summary>Duration を過ぎたら最初から (Bursts も繰り返す)</summary>
    public bool Loop = true;
    /// <summary>出し始めを遅らせる秒</summary>
    public float Delay;
    public List<VfxBurst> Bursts = new();
}

/// <summary>一度に出す (Time 秒に Count 個。Cycles 回、Interval 秒ごと)</summary>
public sealed class VfxBurst
{
    public float    Time;
    public VfxFloat Count = 10.0f;
    public int      Cycles = 1;
    public float    Interval = 1.0f;
}

public enum VfxShape : uint
{
    Point  = 0,
    Sphere = 1,   // 半径 Radius の球の中 (Thickness = 1。0 で表面だけ)
    Shell  = 2,   // 球の表面
    Box    = 3,   // 半分の大きさ BoxSize の箱の中
    Disc   = 4,   // 半径 Radius の円 (エミッターの XZ 面)
    Cone   = 5,   // 円から上 (+Y) へ、ふちで Angle 度開いて出る
    Line   = 6,   // X の向きの長さ Length の線
    Ring   = 7,   // 円のふち (Thickness で内側へ)
}

public enum VfxVelocityMode : uint
{
    Direction = 0,   // Direction の向き (Spread 度のばらつき)
    Outward   = 1,   // 形の中心から外へ
}

public sealed class VfxInitialize
{
    public VfxShape Shape = VfxShape.Point;
    public float    Radius = 0.1f;
    /// <summary>Cone のふちの開き (度)</summary>
    public float    Angle = 25.0f;
    /// <summary>0 = 面 (ふち) だけ / 1 = 中まで</summary>
    public float    Thickness = 1.0f;
    public Vector3  BoxSize = new(0.5f, 0.5f, 0.5f);
    public float    Length = 1.0f;
    /// <summary>出す向き (エミッターの回転で回す。Cone では使わない)</summary>
    public Vector3  Direction = Vector3.UnitY;
    /// <summary>向きのばらつき (度。円錐の半角。180 で全方向)</summary>
    public float    Spread;
    public VfxVelocityMode VelocityMode = VfxVelocityMode.Direction;
    public VfxFloat Speed = new(1.0f, 2.0f);
    public VfxFloat Lifetime = new(1.0f, 1.5f);
    /// <summary>大きさ (四角の半分の幅。m)</summary>
    public VfxFloat Size = 0.1f;
    /// <summary>縦 ÷ 横 (1 = 正方形)</summary>
    public float    AspectRatio = 1.0f;
    /// <summary>色 (線形)。Color2 があれば粒ごとにこの 2 つの間で選ぶ</summary>
    public VfxColor Color = new(Vector4.One);
    public VfxColor? Color2;
    /// <summary>回転 (度) / 回る速さ (度 / 秒)</summary>
    public VfxFloat Rotation = 0.0f;
    public VfxFloat AngularVelocity = 0.0f;
    /// <summary>エミッターの動く速度を受け継ぐ割合</summary>
    public float    InheritVelocity;
}

public enum VfxCollisionMode : uint
{
    None   = 0,
    Bounce = 1,   // 跳ね返る (Restitution)
    Kill   = 2,   // 当たったら消える
    Stick  = 3,   // 当たったら止まる
}

public sealed class VfxUpdate
{
    /// <summary>加速度 (m/s^2)</summary>
    public VfxVector3 Gravity = new(Vector3.Zero);
    /// <summary>空気抵抗 (1 秒あたりに速度が e^-Drag 倍)</summary>
    public float Drag;
    /// <summary>揺れ (ParticleEmitter の Turbulence と同じ式。m/s^2)</summary>
    public float Turbulence;
    /// <summary>カールノイズ (渦。煙 / 炎)。強さ (m/s^2) / 細かさ (1/m) / 上へ流れる速さ</summary>
    public float NoiseStrength;
    public float NoiseFrequency = 1.0f;
    public float NoiseScroll;
    /// <summary>寿命の間の大きさの倍率 (無ければ 1)</summary>
    public VfxCurve? SizeOverLife;
    /// <summary>寿命の間の色の倍率 (無ければ白)</summary>
    public VfxGradient? ColorOverLife;
    public VfxCollisionMode Collision = VfxCollisionMode.None;
    public float Restitution = 0.4f;
}

public enum VfxSpriteShape : uint
{
    SoftCircle = 0,   // ふちがぼやけた丸
    Spark      = 1,   // 芯の明るい点
    Ring       = 2,
    Square     = 3,
}

public enum VfxBlend : uint
{
    Additive = 0,   // 加算 (光る物)
    Alpha    = 1,   // 半透明 (煙。Graphics.Vfx.Sorting で前後が正しくなる)
}

public enum VfxFacing : uint
{
    Camera     = 0,   // カメラを向く
    Velocity   = 1,   // 速度の向きに伸ばす (火花 / 雨。StretchScale)
    Horizontal = 2,   // 地面と平行 (波紋)
    Vertical   = 3,   // 立ったまま Y 軸の周りだけカメラを向く (炎 / 草)
}

public enum VfxFlipbookMode : uint
{
    None     = 0,   // 最初のコマ (RandomStartFrame なら乱数のコマ) のまま
    OverLife = 1,   // 寿命の間に FlipbookRate 回まわす (1 = 1 回)
    Fps      = 2,   // 1 秒に FlipbookRate コマ
}

public sealed class VfxRender
{
    /// <summary>画像 (Assets/...png。空 = Shape をシェーダーで描く)</summary>
    public string Texture = "";
    public VfxSpriteShape Shape = VfxSpriteShape.SoftCircle;
    public VfxBlend  Blend  = VfxBlend.Additive;
    public VfxFacing Facing = VfxFacing.Camera;
    /// <summary>フリップブック : 列 / 行 / コマの数 (0 = 列 × 行)</summary>
    public int Columns = 1;
    public int Rows = 1;
    public int Frames;
    public VfxFlipbookMode FlipbookMode = VfxFlipbookMode.None;
    public float FlipbookRate = 1.0f;
    public bool RandomStartFrame;
    /// <summary>コマの間を混ぜる (少ないコマでもなめらか)</summary>
    public bool FrameBlend;
    /// <summary>面に近づくと薄くする距離 (m。0 で切る。0.1 刻み、最大 1.5)</summary>
    public float SoftDistance = 0.3f;
    /// <summary>Facing = Velocity の時、速さ × これ 秒分 伸ばす</summary>
    public float StretchScale = 0.05f;
}
