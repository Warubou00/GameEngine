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
//                  v5.3 VX3 : 描き方 (Type) : Sprite (四角) / Ribbon (生まれた順につなぐ帯。軌跡 = PerDistance + Ribbon、ビーム = Shape Beam + Ribbon) /
//                  Mesh (メッシュの粒。不透明は深度で前後を決める)
//     v5.5 VX5 : Custom : 自分のモジュール (.vfxgraph.json。式のグラフ。Initialize の後 / Update の前に GPU で計算する)
//     v5.6 VX6 : Update.Collide : 当たりの相手 (深度 / Collider の形 / SDF) と摩擦・粒の半径。Update.Forces : 力の場 / ベクトル場 / SDF の面に集まる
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
    /// <summary>v5.8 VX8 : 範囲 / 画面の外 / 距離の段 (LOD) / 重要度。null = 既定 (範囲は GPU で測る、画面の外で止める、距離では切らない。JSON にも書かない)</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VfxCulling? Culling;

    /// <summary>v5.8 VX8 : 使う設定 (Culling が null なら既定の物)</summary>
    [JsonIgnore] public VfxCulling CullingOrDefault => Culling ?? VfxCulling.Default;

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
        // v5.7 VX7 : 子のエミッターは親の寿命の後に出る (親 → 子 → 孫の寿命の合計。8 段まで)
        for (int i = 0; i < Emitters.Count; i++) max = MathF.Max(max, chainLifetime(i, values, 0));
        return max;
    }

    private float chainLifetime(int index, VfxParameterValues? values, int depth)
    {
        var own = Emitters[index].Initialize.Lifetime.Resolve(values).Max;
        if (depth >= 8) return own;
        var parent = 0.0f;
        var name = Emitters[index].Name;
        for (int i = 0; i < Emitters.Count; i++)
        {
            if (i == index || Emitters[i].Events is not { } events) continue;
            foreach (var ev in events)
                if (ev != null && !string.IsNullOrEmpty(ev.Emitter) && ev.Emitter == name) { parent = MathF.Max(parent, chainLifetime(i, values, depth + 1)); break; }
        }
        return own + parent;
    }

    /// <summary>v5.7 VX7 : 名前のエミッターの番号 (無ければ -1)</summary>
    public int IndexOfEmitter(string name)
    {
        for (int i = 0; i < Emitters.Count; i++) if (Emitters[i].Name == name) return i;
        return -1;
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
        Version = o.Version; Parameters = o.Parameters; Emitters = o.Emitters; Culling = o.Culling;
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
        Culling?.Normalize();
    }

    /// <summary>v5.8 VX8 : エミッターの出す形の大きさの目安 (範囲を測る前 / 出している所の箱の半分。m)</summary>
    internal float SpawnExtent()
    {
        var extent = 0.0f;
        foreach (var e in Emitters)
        {
            var i = e.Initialize;
            var r = i.Shape switch
            {
                VfxShape.Box  => i.BoxSize.Length(),
                VfxShape.Line => MathF.Max(i.Radius, i.Length * 0.5f),
                VfxShape.Beam => i.BeamSpace == VfxBeamSpace.Local ? i.BeamEnd.Value.Length() : 0.0f,   // World の終わりは測った範囲で
                _ => i.Radius,
            };
            extent = MathF.Max(extent, MathF.Max(0.0f, r) + MathF.Max(0.0f, i.Size.Max));
        }
        return extent;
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
    /// <summary>v5.5 VX5 : 自分のモジュール (VFX のグラフ)。null = 使わない (JSON にも書かない。v5.4 までのファイルと同じ中身のまま)</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VfxCustom?    Custom;
    /// <summary>v5.7 VX7 : イベント (生まれた / 死んだ / 当たった → 子のエミッター / 音 / OnVfxEvent)。null = 無し (JSON にも書かない)</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<VfxEventTrigger>? Events;

    /// <summary>v5.7 VX7 : 子のエミッターへのイベントは 4 つまで (エミッターのデータの場所)</summary>
    public const int MaxChildLinks = 4;
    /// <summary>v5.8 VX8 : この品質の段より下 (Graphics.Vfx.Quality) では出さない (既定 Low = いつも出す。JSON は既定なら書かない)</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public VfxQuality MinQuality;
    /// <summary>v5.8 VX8 : 距離の段 (LOD) がこの番号以上で出さない (0 = いつも出す。1 = 一番近い段だけ出す)</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int DisableAtLod;

    internal void Normalize()
    {
        Name ??= "Emitter";
        EnabledParam ??= "";
        Spawn ??= new();
        Initialize ??= new();
        Update ??= new();
        Render ??= new();
        if (Custom != null) Custom.Graph = (Custom.Graph ?? "").Trim();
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
        // v5.3 VX3
        Render.Mesh ??= "";
        Render.SubMesh = Math.Max(0, Render.SubMesh);
        Render.RibbonTilePoints = Math.Clamp(Render.RibbonTilePoints, 1, 511);
        Render.RibbonMaxPoints  = Render.RibbonMaxPoints <= 0 ? 0 : Math.Clamp(Render.RibbonMaxPoints, 16, 4096);
        // v5.4 VX4
        Render.NormalMap ??= "";
        Render.Shader    ??= "";
        Render.LightWrap = Math.Clamp(finite(Render.LightWrap), 0.0f, 1.0f);
        Render.Intensity = Math.Clamp(finite(Render.Intensity, 1.0f), 0.0f, 1000.0f);
        Render.DistortionStrength = Math.Clamp(finite(Render.DistortionStrength), 0.0f, 16.0f);
        Initialize.BeamSegments = Math.Clamp(Initialize.BeamSegments, 1, 255);
        // v5.6 VX6
        if (Update.Collide != null)
        {
            Update.Collide.Friction = Math.Clamp(finite(Update.Collide.Friction, 0.1f), 0.0f, 1.0f);
            Update.Collide.Radius   = Math.Clamp(finite(Update.Collide.Radius, 0.02f), 0.0f, 10.0f);
            Update.Collide.With    &= VfxCollideWith.Depth | VfxCollideWith.Colliders | VfxCollideWith.Sdf;
        }
        if (Update.Forces != null)
        {
            Update.Forces.VectorField = (Update.Forces.VectorField ?? "").Trim();
            Update.Forces.ForceFields = Math.Clamp(finite(Update.Forces.ForceFields, 1.0f), -100.0f, 100.0f);
            Update.Forces.VectorFieldStrength = Math.Clamp(finite(Update.Forces.VectorFieldStrength), -1000.0f, 1000.0f);
            Update.Forces.VectorFieldScale = Math.Clamp(finite(Update.Forces.VectorFieldScale, 4.0f), 0.01f, 10000.0f);
            Update.Forces.ConformToSdf = Math.Clamp(finite(Update.Forces.ConformToSdf), 0.0f, 10000.0f);
        }
        Initialize.BeamJitter   = MathF.Max(0.0f, finite(Initialize.BeamJitter));
        // v5.8 VX8
        if (!Enum.IsDefined(MinQuality)) MinQuality = VfxQuality.Low;
        DisableAtLod = Math.Clamp(DisableAtLod, 0, VfxCulling.MaxLodLevels);
        // v5.7 VX7
        if (Events != null)
        {
            Events.RemoveAll(e => e == null);
            foreach (var e in Events)
            {
                e.Emitter = (e.Emitter ?? "").Trim();
                e.Sound   = (e.Sound ?? "").Trim();
                e.Count   = Math.Clamp(e.Count, 1, 256);
                e.InheritVelocity = Math.Clamp(finite(e.InheritVelocity), -4.0f, 4.0f);
            }
        }
    }

    private static float finite(float v, float fallback = 0.0f) => float.IsFinite(v) ? v : fallback;

    /// <summary>フリップブックのコマの数 (Frames が 0 なら 列 × 行)</summary>
    public int FrameCount => Render.Frames > 0 ? Render.Frames : Render.Columns * Render.Rows;
}

// v5.5 VX5 : 自分のモジュール。Graph = .vfxgraph.json (空 = 使わない)。グラフの値 (Parameter) はこのアセットのパラメーター (同じ名前) か、ノードの既定値
public sealed class VfxCustom
{
    public bool Enabled = true;
    public string Graph = "";
    [JsonIgnore] public bool IsUsed => Enabled && !string.IsNullOrWhiteSpace(Graph);
}

// ==========================================================================
// v5.7 VX7 : イベント (Niagara の Event Handler / Unity VFX Graph の GPU Event)
//   On の時に : Emitter (同じエフェクトの別のエミッター) から Count 個の粒をその場所に出す (GPU の中。同じフレーム)
//              Sound の音のイベントを鳴らす / Notify なら持ち主の Behaviour の OnVfxEvent (CPU。2〜3 フレーム遅れ)
// ==========================================================================
public enum VfxEventKind : uint
{
    Birth     = 0,   // 生まれた (Spawn の Rate / Burst で出た粒。イベントで出た子の粒は無し)
    Death     = 1,   // 死んだ (寿命 / 当たって消えた)
    Collision = 2,   // 当たった (Update の Collision が None 以外)
}

public sealed class VfxEventTrigger
{
    /// <summary>1 つのイベントで出す子の粒の数の上限 / 1 つのエミッターの子のエミッターの数の上限</summary>
    public const int MaxCount = 256, MaxChildEmitters = 4;
    public VfxEventKind On = VfxEventKind.Death;
    /// <summary>子のエミッターの名前 (同じエフェクトの中。空 = 出さない)。子は Spawn の FromEvent にしておくと自分では出さない</summary>
    public string Emitter = "";
    /// <summary>1 つのイベントで出す子の粒の数 (1〜256)</summary>
    public int Count = 8;
    /// <summary>子の粒が受け継ぐ親の粒の速さの割合</summary>
    public float InheritVelocity;
    /// <summary>鳴らす音のイベント (Assets/...soundevent.json。空 = 鳴らさない。ゲームの再生中だけ)</summary>
    public string Sound = "";
    /// <summary>持ち主の Behaviour の OnVfxEvent を呼ぶ</summary>
    public bool Notify;

    [JsonIgnore] public bool HasChild => !string.IsNullOrEmpty(Emitter);
    [JsonIgnore] public bool IsCpu => Notify || !string.IsNullOrEmpty(Sound);
}

public sealed class VfxSpawn
{
    /// <summary>v5.7 VX7 : 親のエミッターのイベントからだけ出す (Rate / PerDistance / Bursts は使わない)。false は JSON に書かない</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FromEvent;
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
    Beam   = 8,   // v5.3 VX3 : エミッターから BeamEnd までの線に BeamSegments + 1 個を並べる (1 本ずつ出す。Rate / Bursts = 本の数)。BeamJitter で横へ揺らす
}

/// <summary>v5.3 VX3 : ビームの終わりの点の座標の基準</summary>
public enum VfxBeamSpace : uint
{
    Local = 0,   // エミッターの回転と位置からのずれ
    World = 1,   // ワールドの位置 (パラメーターで的の位置を渡す時など)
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
    /// <summary>v5.3 VX3 : Shape = Beam の終わりの点 (BeamSpace の座標。Vector3 のパラメーターに結べる) / 分割の数 / 横の揺れ (m。真ん中で最大)</summary>
    public VfxVector3   BeamEnd = new(new Vector3(0.0f, 0.0f, 2.0f));
    public VfxBeamSpace BeamSpace = VfxBeamSpace.Local;
    public int          BeamSegments = 12;
    public float        BeamJitter = 0.1f;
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
    /// <summary>v5.6 VX6 : 当たりの相手 / 摩擦 / 粒の半径。null = 深度だけ・摩擦 0.1 (v5.5 までと同じ。JSON にも書かない)</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VfxCollide? Collide;
    /// <summary>v5.6 VX6 : 外からの力。null = 力の場 (VfxForceField) を 1 倍で受けるだけ (JSON にも書かない)</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VfxForces? Forces;
}

/// <summary>v5.6 VX6 : 粒が当たる相手 (組み合わせ)</summary>
[Flags]
public enum VfxCollideWith : uint
{
    None      = 0,
    Depth     = 1,   // 画面の深度 (Graphics.Vfx.Collision が有効な時。映っている所だけ)
    Colliders = 2,   // シーンの Collider (球 / 箱 / カプセル。トリガーとメッシュを除く。エミッターに近い 256 個まで)
    Sdf       = 4,   // VfxCollisionVolume の SDF の形
}

/// <summary>v5.6 VX6 : 当たり方 (Update.Collision が None 以外の時)</summary>
public sealed class VfxCollide
{
    public VfxCollideWith With = VfxCollideWith.Depth;
    /// <summary>当たった時に面に沿う速さを減らす割合 (0 = 滑る / 1 = 止まる)。今までは 0.1</summary>
    public float Friction = 0.1f;
    /// <summary>粒の半径 (m。Collider / SDF に当てる時。深度は今までどおり)</summary>
    public float Radius = 0.02f;
}

/// <summary>v5.6 VX6 : 外からの力 (VFX Editor の Forces のモジュール)</summary>
public sealed class VfxForces
{
    /// <summary>VfxForceField の強さの倍率 (0 = 受けない)</summary>
    public float ForceFields = 1.0f;
    /// <summary>ベクトル場 ("builtin:Flow" / "builtin:Curl"。空 = 使わない)</summary>
    public string VectorField = "";
    /// <summary>ベクトル場の強さ (m/s^2)</summary>
    public float VectorFieldStrength = 2.0f;
    /// <summary>ベクトル場の 1 つ分の大きさ (m。この長さで繰り返す)</summary>
    public float VectorFieldScale = 4.0f;
    /// <summary>VfxCollisionVolume の SDF の面へ引き寄せる強さ (1/s^2。0 = しない。像の形に集まる粒)</summary>
    public float ConformToSdf;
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
    Opaque   = 2,   // v5.3 VX3 : 不透明 (Mesh だけ。深度で前後を決める。Sprite / Ribbon では Alpha と同じ)
    Distortion = 3, // v5.4 VX4 : 後ろの画面をずらす (陽炎 / 衝撃波。Sprite / Ribbon だけ。色は使わず 形 × 色の a × DistortionStrength)
}

/// <summary>v5.4 VX4 : 光の受け方 (Sprite / Ribbon / Mesh)</summary>
public enum VfxLighting : uint
{
    Unlit = 0,   // 光を受けない (今まで。色のまま光る)
    Lit   = 1,   // シーンのライト (平行光源 / 点 / スポット) と影 (主の平行光源) を受ける。煙 / 雲 / 破片
}

/// <summary>v5.3 VX3 : 描き方</summary>
public enum VfxRenderType : uint
{
    Sprite = 0,   // 四角 (今まで)
    Ribbon = 1,   // 生まれた順につなぐ帯 (軌跡 / ビーム)
    Mesh   = 2,   // メッシュ (Render.Mesh)
}

/// <summary>v5.3 VX3 : 帯の横の向き</summary>
public enum VfxRibbonFacing : uint
{
    Camera   = 0,   // カメラを向く (光の筋 / ビーム)
    EmitterX = 1,   // 生まれた時のエミッターの X 軸 (剣の軌跡 : 刃の向き)
    EmitterY = 2,
    EmitterZ = 3,
}

/// <summary>v5.3 VX3 : 帯の UV (横 = u)</summary>
public enum VfxRibbonUV : uint
{
    Stretch = 0,   // 寿命の割合 (頭 0 → 尾 1)。帯の長さが変わっても画像は伸び縮みする
    Repeat  = 1,   // RibbonTilePoints 点ごとに 1 回繰り返す (鎖 / 模様)
}

/// <summary>v5.3 VX3 : Mesh の粒の向き</summary>
public enum VfxMeshOrientation : uint
{
    Random   = 0,   // 粒ごとの乱数の軸で Rotation (度) だけ回る (破片)
    Velocity = 1,   // Y を速度の向きへ (矢 / 雨粒)
    Up       = 2,   // Y 軸の周りだけ回る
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

    // ---------- v5.3 VX3 : 描き方 ----------
    /// <summary>Sprite (四角) / Ribbon (帯) / Mesh</summary>
    public VfxRenderType Type = VfxRenderType.Sprite;
    /// <summary>Ribbon : 横の向き / UV / 繰り返す点の数 / 覚える点の数 (0 = 出す数と寿命から決める。16〜4096)。幅 = Size (大きさの曲線も効く)</summary>
    public VfxRibbonFacing RibbonFacing = VfxRibbonFacing.Camera;
    public VfxRibbonUV RibbonUV = VfxRibbonUV.Stretch;
    public int RibbonTilePoints = 8;
    public int RibbonMaxPoints;
    /// <summary>Mesh : モデル (Assets/....obj / .fbx / builtin:Cube など) / サブメッシュ / 向き / 光を当てない。大きさ = メッシュ × Size</summary>
    public string Mesh = "builtin:Cube";
    public int SubMesh;
    public VfxMeshOrientation MeshOrientation = VfxMeshOrientation.Random;
    public bool Unlit;

    // ---------- v5.4 VX4 : 光 / 歪み / 明るさ / 自分のシェーダー ----------
    /// <summary>光を受けるか (Mesh は Unlit が優先。Lit でない Mesh は v5.3 と同じ上からの決まった光)</summary>
    public VfxLighting Lighting = VfxLighting.Unlit;
    /// <summary>Lit : 法線マップ (Assets/...png。フリップブックのコマは Texture と同じ並び。空 = 丸みを付けた形の向き)</summary>
    public string NormalMap = "";
    /// <summary>Lit : 裏から当たる光の割合 (0〜1。煙 : 光の向こうからも明るい)</summary>
    public float LightWrap = 0.33f;
    /// <summary>色に掛ける明るさ (HDR。1 を超えるとブルームで光る)</summary>
    public float Intensity = 1.0f;
    /// <summary>Blend = Distortion : ずらす強さ (画面の幅に対する割合 × 20。0〜16)</summary>
    public float DistortionStrength = 0.5f;
    /// <summary>自分のシェーダー (Assets/....shadergraph.json / .hlsl。空 = 使わない)。Sprite / Ribbon だけ。粒の色 / 寿命 / 乱数は Particle のノードで読む</summary>
    public string Shader = "";
}

// ==========================================================================
// v5.8 VX8 : 範囲 / 画面の外 / 距離の段 (LOD) / 重要度 (アセットごと)。品質の段は Graphics.Vfx.Quality とエミッターの MinQuality
// ==========================================================================
public enum VfxQuality : uint
{
    Low    = 0,
    Medium = 1,
    High   = 2,
    Epic   = 3,
}

/// <summary>範囲 (画面の外か / 距離 / 重要度に使う箱) の決め方</summary>
public enum VfxBoundsMode : uint
{
    Auto  = 0,   // GPU が粒の位置から測る (2〜3 フレーム遅れ)。出している間は出す所の箱も足す
    Fixed = 1,   // 書いた箱 (エフェクトの位置と回転から見た中心と大きさ)
}

/// <summary>画面の外 (どのカメラの錐台にも入らない) / 遠すぎる / 予算を超えた時</summary>
public enum VfxCullAction : uint
{
    Pause          = 0,   // 時間と粒を止めて描かない (戻ると続き)
    KeepSimulating = 1,   // 動かし続けて描かないだけ
    Kill           = 2,   // 粒を消し、出さない (時間は進む。戻るとその時間から出す)
}

public sealed class VfxLodLevel
{
    /// <summary>この距離 (m。カメラから範囲まで) から、この段</summary>
    public float Distance = 20.0f;
    /// <summary>出す数の倍率 (0〜1)</summary>
    public float SpawnScale = 0.5f;
    /// <summary>光を受けるエミッター (Lit) を Unlit で描く</summary>
    public bool  Unlit;
}

public sealed class VfxCulling
{
    public const int MaxLodLevels = 4;
    internal static readonly VfxCulling Default = new();

    public VfxBoundsMode Bounds = VfxBoundsMode.Auto;
    /// <summary>Fixed の箱 (エフェクトの位置と回転から見た中心 / 大きさ)</summary>
    public Vector3 Center = new(0.0f, 1.0f, 0.0f);
    public Vector3 Size   = new(2.0f, 2.0f, 2.0f);
    public VfxCullAction WhenCulled = VfxCullAction.Pause;
    /// <summary>この距離 (m) より遠いと止める (WhenCulled)。0 = 距離では止めない</summary>
    public float CullDistance;
    /// <summary>距離の段 (近い順。LOD 0 = 最初の Distance より近い所)。4 つまで</summary>
    public List<VfxLodLevel> Levels = new();
    /// <summary>予算を超えた時に残す順 (大きい物ほど残る。重要度 = 優先度 × 範囲の大きさ ÷ 距離)</summary>
    public float Priority = 1.0f;

    /// <summary>値を正しい範囲に直す (読んだ時 / エディターが変えた時)</summary>
    public void Normalize()
    {
        if (!Enum.IsDefined(Bounds)) Bounds = VfxBoundsMode.Auto;
        if (!Enum.IsDefined(WhenCulled)) WhenCulled = VfxCullAction.Pause;
        if (!isFinite(Center)) Center = Vector3.Zero;
        Size = isFinite(Size) ? Vector3.Max(Size, Vector3.Zero) : new Vector3(2.0f);
        CullDistance = float.IsFinite(CullDistance) ? MathF.Max(0.0f, CullDistance) : 0.0f;
        Priority = float.IsFinite(Priority) ? Math.Clamp(Priority, 0.0f, 1000.0f) : 1.0f;
        Levels ??= new();
        Levels.RemoveAll(l => l == null);
        if (Levels.Count > MaxLodLevels) Levels.RemoveRange(MaxLodLevels, Levels.Count - MaxLodLevels);
        foreach (var l in Levels)
        {
            l.Distance   = float.IsFinite(l.Distance) ? MathF.Max(0.0f, l.Distance) : 0.0f;
            l.SpawnScale = float.IsFinite(l.SpawnScale) ? Math.Clamp(l.SpawnScale, 0.0f, 1.0f) : 1.0f;
        }
        Levels.Sort((a, b) => a.Distance.CompareTo(b.Distance));
    }

    private static bool isFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>距離 (m) → 段の番号 (0 = 一番近い)。bias は Graphics.Vfx.LodBias (大きいほど遠くまで細かい)</summary>
    public int LodOf(float distance, float bias = 1.0f)
    {
        var lod = 0;
        for (int i = 0; i < Levels.Count; i++) if (distance >= Levels[i].Distance * bias) lod = i + 1;
        return lod;
    }
}
