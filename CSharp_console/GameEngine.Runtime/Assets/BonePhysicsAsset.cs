using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine;

// ==========================================================================
// v6.3 BP1 : 揺れもの (髪 / スカート / リボンの骨の鎖) の設定のアセット (.bonephysics.json)
//   骨とは名前だけでつながる (同じ骨の名前の別のキャラにも使える)。BonePhysics コンポーネントが持つ
//   Chains : 鎖。Root = 根元の骨の名前 (* ? の型も書ける : "Hair_*_0" で全部の毛束)。End が空なら子が 1 つの間たどる
//   Groups : 鎖の値のまとまり (髪 / スカート …)。0〜1 の値は 根元 (0) → 毛先 (1) の曲線 (VfxCurve。数 1 つでもよい)
//   Settings : 刻み (Rate × Substeps) / 1 フレームの刻みの上限 / Reset の後に先に解く時間 / 重力
//   中身を変えたら : 鎖 / グループの名前など形が変わる → MarkChanged (作り直す)、値だけ → MarkValuesChanged (作り直さない)
//   BP2 以降 : 当たり (Colliders) / 横の拘束 / 慣性 / テレポート / 風 / LOD (読めない名前は今は無視する)
// ==========================================================================
public sealed class BonePhysicsAsset
{
    public const string Extension = ".bonephysics.json";
    public const string FormatName = "TsumugiBonePhysics";
    public const int    CurrentFormatVersion = 1;

    [JsonPropertyName("format")]  public string Format = FormatName;
    [JsonPropertyName("version")] public int FormatVersion = CurrentFormatVersion;
    /// <summary>窓で骨の木を出す / 名前を確かめる .skl.fbx (実行時は使わない)</summary>
    public string? Skeleton;
    /// <summary>窓のプレビューのモデル / アニメーション (BP4)</summary>
    public string? PreviewModel;
    public List<string> PreviewClips = new();
    public BonePhysicsSettings Settings = new();
    public List<BonePhysicsGroup> Groups = new();
    public List<BonePhysicsChain> Chains = new();

    [JsonIgnore] public string? Path { get; internal set; }
    /// <summary>形が変わった回数 (使っている BonePhysics はインスタンスを作り直す)</summary>
    [JsonIgnore] public int Version { get; private set; } = 1;
    /// <summary>値だけ変わった回数 (作り直さずに値を送る)</summary>
    [JsonIgnore] public int ValuesVersion { get; private set; } = 1;

    public BonePhysicsAsset() { }

    public void MarkChanged() { Version++; ValuesVersion++; }
    public void MarkValuesChanged() => ValuesVersion++;

    /// <summary>名前のグループ (無ければ最初のグループ、それも無ければ既定の値)</summary>
    public BonePhysicsGroup GroupOf(string? name)
    {
        foreach (var g in Groups) if (string.Equals(g.Name, name, StringComparison.Ordinal)) return g;
        return Groups.Count > 0 ? Groups[0] : BonePhysicsGroup.Default;
    }

    // ---------------------------------------------------------------------
    // JSON
    // ---------------------------------------------------------------------
    internal static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(), new VfxVector3ArrayConverter(), new BonePhysicsCurveConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json).Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n";

    /// <summary>JSON から作る (読めなければ JsonException)</summary>
    public static BonePhysicsAsset FromJson(string json, string? path = null)
    {
        var asset = JsonSerializer.Deserialize<BonePhysicsAsset>(json, Json) ?? throw new JsonException("The bone physics asset is empty.");
        if (asset.FormatVersion > CurrentFormatVersion)
            throw new JsonException($"The bone physics format {asset.FormatVersion} is newer than this engine ({CurrentFormatVersion}).");
        asset.normalize();
        asset.Path = path;
        return asset;
    }

    /// <summary>同じインスタンスの中身を差し替える (ファイルが変わった時 / Undo)。形も変わった扱い</summary>
    public void SetJson(string json)
    {
        var o = FromJson(json);
        Skeleton = o.Skeleton; PreviewModel = o.PreviewModel; PreviewClips = o.PreviewClips;
        Settings = o.Settings; Groups = o.Groups; Chains = o.Chains;
        MarkChanged();
    }

    /// <summary>新しいアセットの中身 (髪 / スカート / リボンのグループだけ。鎖は空)</summary>
    public static string DefaultJson()
    {
        var asset = new BonePhysicsAsset();
        asset.Groups.Add(BonePhysicsGroup.Hair());
        asset.Groups.Add(BonePhysicsGroup.Skirt());
        asset.Groups.Add(BonePhysicsGroup.Ribbon());
        return asset.ToJson();
    }

    private void normalize()
    {
        Format = FormatName;
        FormatVersion = CurrentFormatVersion;
        PreviewClips ??= new();
        PreviewClips.RemoveAll(c => c == null);
        Settings ??= new();
        Settings.Normalize();
        Groups ??= new();
        Groups.RemoveAll(g => g == null);
        foreach (var g in Groups) g.Normalize();
        Chains ??= new();
        Chains.RemoveAll(c => c == null);
        foreach (var c in Chains) { c.Root ??= ""; c.End ??= ""; c.Group ??= ""; if (!float.IsFinite(c.TipLength) || c.TipLength < 0) c.TipLength = 0; }
    }

    public override string ToString() => $"BonePhysicsAsset({Path}, {Chains.Count} chains)";
}

/// <summary>アセット全体の設定</summary>
public sealed class BonePhysicsSettings
{
    /// <summary>1 秒の刻みの数 (固定の刻み)</summary>
    public float Rate = 120;
    /// <summary>1 刻みのサブステップ (Rate × Substeps = 拘束を解く回数 / 秒)</summary>
    public int Substeps = 2;
    /// <summary>1 フレームの刻みの上限 (超えた時間は捨てる)</summary>
    public int MaxStepsPerFrame = 8;
    /// <summary>Reset の後に、止まった姿勢で先に解く時間 (秒。垂れた形から始まる)</summary>
    public float PrerollTime = 0.25f;
    public Vector3 Gravity = new(0, -9.8f, 0);

    internal void Normalize()
    {
        Rate = float.IsFinite(Rate) ? Math.Clamp(Rate, 10, 1000) : 120;
        Substeps = Math.Clamp(Substeps, 1, 16);
        MaxStepsPerFrame = Math.Clamp(MaxStepsPerFrame, 1, 64);
        PrerollTime = float.IsFinite(PrerollTime) ? Math.Clamp(PrerollTime, 0, 2) : 0.25f;
        if (!float.IsFinite(Gravity.X) || !float.IsFinite(Gravity.Y) || !float.IsFinite(Gravity.Z)) Gravity = new Vector3(0, -9.8f, 0);
    }
}

/// <summary>鎖の値のまとまり。曲線は 根元 (0) → 毛先 (1)</summary>
public sealed class BonePhysicsGroup
{
    public string Name = "Default";
    /// <summary>姿勢 (アニメーションの形) へ戻す (1 = そのまま / 0 = 戻さない)</summary>
    public VfxCurve Stiffness = VfxCurve.Linear(0.5f, 0.2f);
    /// <summary>曲げの硬さ (1 = 曲がらない / 0 = 曲げの拘束なし)</summary>
    public VfxCurve Bend = VfxCurve.Constant(0.3f);
    /// <summary>伸びの硬さ (1 = 伸びない)</summary>
    public float Stretch = 1;
    /// <summary>1 秒で速さを減らす割合 (0〜1)</summary>
    public VfxCurve Damping = VfxCurve.Constant(0.5f);
    /// <summary>空気の抵抗 (1/秒)</summary>
    public float Drag = 0.5f;
    public float GravityScale = 1;
    /// <summary>速さの上限 (m/s。0 = なし)</summary>
    public float MaxVelocity = 30;
    /// <summary>粒の半径 (m。当たりは BP2)</summary>
    public VfxCurve Radius = VfxCurve.Constant(0.02f);

    internal static readonly BonePhysicsGroup Default = new();

    public static BonePhysicsGroup Hair() => new() { Name = "Hair", Stiffness = VfxCurve.Linear(0.6f, 0.15f), Bend = VfxCurve.Constant(0.3f), Damping = VfxCurve.Constant(0.6f), Drag = 0.5f };
    public static BonePhysicsGroup Skirt() => new() { Name = "Skirt", Stiffness = VfxCurve.Linear(0.7f, 0.3f), Bend = VfxCurve.Constant(0.5f), Damping = VfxCurve.Constant(0.7f), Drag = 1.0f, Radius = VfxCurve.Constant(0.03f) };
    public static BonePhysicsGroup Ribbon() => new() { Name = "Ribbon", Stiffness = VfxCurve.Linear(0.4f, 0.05f), Bend = VfxCurve.Constant(0.15f), Damping = VfxCurve.Constant(0.4f), Drag = 1.5f, Radius = VfxCurve.Constant(0.015f) };

    public BonePhysicsGroup Clone() => new()
    {
        Name = Name, Stiffness = Stiffness.Clone(), Bend = Bend.Clone(), Stretch = Stretch, Damping = Damping.Clone(),
        Drag = Drag, GravityScale = GravityScale, MaxVelocity = MaxVelocity, Radius = Radius.Clone(),
    };

    internal void Normalize()
    {
        Name ??= "";
        Stiffness ??= VfxCurve.Constant(0.3f); Stiffness.Normalize();
        Bend ??= VfxCurve.Constant(0.3f); Bend.Normalize();
        Damping ??= VfxCurve.Constant(0.5f); Damping.Normalize();
        Radius ??= VfxCurve.Constant(0.02f); Radius.Normalize();
        Stretch = float.IsFinite(Stretch) ? Math.Clamp(Stretch, 0, 1) : 1;
        Drag = float.IsFinite(Drag) ? Math.Max(0, Drag) : 0;
        GravityScale = float.IsFinite(GravityScale) ? GravityScale : 1;
        MaxVelocity = float.IsFinite(MaxVelocity) ? Math.Max(0, MaxVelocity) : 0;
    }
}

/// <summary>骨の鎖 (根元の骨から子へたどる)</summary>
public sealed class BonePhysicsChain
{
    /// <summary>根元の骨の名前 (* ? の型も書ける)</summary>
    public string Root = "";
    /// <summary>最後の骨の名前 (空 = 子が 1 つの間たどる)</summary>
    public string End = "";
    public string Group = "";
    /// <summary>最後の骨の先の長さ (m。0 = 1 つ前の骨の長さ)</summary>
    public float TipLength;
    public bool Enabled = true;
}

// 曲線 : 数 1 つ (どこでも同じ値) か {"Mode": "Linear", "Keys": [[0, 0.5], [1, 0.2]]}
internal sealed class BonePhysicsCurveConverter : JsonConverter<VfxCurve>
{
    public override VfxCurve? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType == JsonTokenType.Number) return VfxCurve.Constant(reader.GetSingle());
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("A curve must be a number or {\"Mode\", \"Keys\"}.");
        var curve = new VfxCurve();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString();
            reader.Read();
            if (string.Equals(name, "Mode", StringComparison.OrdinalIgnoreCase) && reader.TokenType == JsonTokenType.String &&
                Enum.TryParse<VfxCurveMode>(reader.GetString(), true, out var mode)) curve.Mode = mode;
            else if (string.Equals(name, "Keys", StringComparison.OrdinalIgnoreCase) && reader.TokenType == JsonTokenType.StartArray)
            {
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A curve key must be [time, value].");
                    var n = VfxJson.ReadNumbers(ref reader);
                    curve.Keys.Add(new VfxCurveKey(n.Length > 0 ? n[0] : 0, n.Length > 1 ? n[1] : 0));
                }
            }
            else reader.Skip();
        }
        curve.Normalize();
        return curve;
    }

    public override void Write(Utf8JsonWriter writer, VfxCurve value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("Mode", value.Mode.ToString());
        writer.WritePropertyName("Keys");
        writer.WriteStartArray();
        foreach (var k in value.Keys) VfxJson.WriteNumbers(writer, k.Time, k.Value);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
