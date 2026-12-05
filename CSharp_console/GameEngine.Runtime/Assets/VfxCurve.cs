using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine;

// ==========================================================================
// v5.1 VX1 : VFX の曲線 / グラデーション / 値 (.vfx.json の中で使う)
//   曲線 (VfxCurve)        : 寿命の 0〜1 → 値。GPU へは LUT (1 行 128 点) に焼いて送る (Bake)
//   グラデーション (VfxGradient) : 寿命の 0〜1 → 色 (線形の RGB + A。1 を超えると光る)
//   値 (VfxFloat)          : 数 / [最小, 最大] (生まれる時にこの間で選ぶ) / {"Param": "名前"} (パラメーターの値。Min / Max があれば × 値)
//   ベクトル (VfxVector3) / 色 (VfxColor) : [x, y, z] / [r, g, b, a] / {"Param": "名前"}
// ==========================================================================

public enum VfxCurveMode
{
    Smooth,     // 点の間をなめらかに (Catmull-Rom。行き過ぎは点の値の範囲で切る)
    Linear,     // 点の間を直線で
    Constant,   // 次の点まで前の点の値のまま
}

[JsonConverter(typeof(VfxCurveKeyConverter))]
public struct VfxCurveKey
{
    public float Time;    // 0〜1 (寿命の割合)
    public float Value;
    public VfxCurveKey(float time, float value) { Time = time; Value = value; }
}

public sealed class VfxCurve
{
    /// <summary>LUT の 1 行の点の数 (vfxSim.shader の LUT_SAMPLES)</summary>
    public const int BakeSamples = 128;

    public VfxCurveMode Mode = VfxCurveMode.Smooth;
    public List<VfxCurveKey> Keys = new();

    public VfxCurve() { }
    public VfxCurve(VfxCurveMode mode, params (float Time, float Value)[] keys)
    {
        Mode = mode;
        foreach (var (t, v) in keys) Keys.Add(new VfxCurveKey(t, v));
        Normalize();
    }

    public static VfxCurve Constant(float value) => new(VfxCurveMode.Linear, (0.0f, value), (1.0f, value));
    public static VfxCurve Linear(float from, float to) => new(VfxCurveMode.Linear, (0.0f, from), (1.0f, to));

    /// <summary>点を時間の順に並べ、0〜1 に収める (読んだ時 / 書き換えた後)</summary>
    public void Normalize()
    {
        Keys ??= new();
        for (int i = 0; i < Keys.Count; i++)
        {
            var k = Keys[i];
            k.Time  = float.IsFinite(k.Time) ? Math.Clamp(k.Time, 0.0f, 1.0f) : 0.0f;
            k.Value = float.IsFinite(k.Value) ? k.Value : 0.0f;
            Keys[i] = k;
        }
        Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
    }

    public float Evaluate(float t)
    {
        var count = Keys.Count;
        if (count == 0) return 1.0f;
        if (count == 1 || t <= Keys[0].Time) return Keys[0].Value;
        if (t >= Keys[count - 1].Time) return Keys[count - 1].Value;
        int i = 0;
        while (i < count - 2 && t >= Keys[i + 1].Time) i++;
        var a = Keys[i];
        var b = Keys[i + 1];
        var span = b.Time - a.Time;
        var f = span > 1e-6f ? (t - a.Time) / span : 1.0f;
        switch (Mode)
        {
            case VfxCurveMode.Constant: return a.Value;
            case VfxCurveMode.Linear:   return a.Value + (b.Value - a.Value) * f;
            default:
            {
                // Catmull-Rom (端は端の点を伸ばす)。前後の 2 点の間の範囲で切る (行き過ぎて 0 未満の大きさにしない)
                var p0 = i > 0 ? Keys[i - 1].Value : a.Value;
                var p3 = i + 2 < count ? Keys[i + 2].Value : b.Value;
                var f2 = f * f;
                var f3 = f2 * f;
                var v = 0.5f * (2.0f * a.Value + (-p0 + b.Value) * f + (2.0f * p0 - 5.0f * a.Value + 4.0f * b.Value - p3) * f2 + (-p0 + 3.0f * a.Value - 3.0f * b.Value + p3) * f3);
                return Math.Clamp(v, MathF.Min(a.Value, b.Value), MathF.Max(a.Value, b.Value));
            }
        }
    }

    /// <summary>LUT の 1 チャンネルに焼く (samples 点。dst[i × stride])</summary>
    public void Bake(Span<float> dst, int stride, int samples = BakeSamples)
    {
        for (int i = 0; i < samples; i++) dst[i * stride] = Evaluate(i / (float)(samples - 1));
    }

    public VfxCurve Clone() => new() { Mode = Mode, Keys = new List<VfxCurveKey>(Keys) };
}

[JsonConverter(typeof(VfxGradientKeyConverter))]
public struct VfxGradientKey
{
    public float   Time;    // 0〜1
    public Vector4 Color;   // 線形の RGB + A
    public VfxGradientKey(float time, Vector4 color) { Time = time; Color = color; }
}

public sealed class VfxGradient
{
    public List<VfxGradientKey> Keys = new();

    public VfxGradient() { }
    public VfxGradient(params (float Time, Vector4 Color)[] keys)
    {
        foreach (var (t, c) in keys) Keys.Add(new VfxGradientKey(t, c));
        Normalize();
    }

    /// <summary>白から透明へ (よく使う物)</summary>
    public static VfxGradient FadeOut() => new((0.0f, Vector4.One), (1.0f, new Vector4(1.0f, 1.0f, 1.0f, 0.0f)));

    public void Normalize()
    {
        Keys ??= new();
        for (int i = 0; i < Keys.Count; i++)
        {
            var k = Keys[i];
            k.Time = float.IsFinite(k.Time) ? Math.Clamp(k.Time, 0.0f, 1.0f) : 0.0f;
            Keys[i] = k;
        }
        Keys.Sort((a, b) => a.Time.CompareTo(b.Time));
    }

    public Vector4 Evaluate(float t)
    {
        var count = Keys.Count;
        if (count == 0) return Vector4.One;
        if (count == 1 || t <= Keys[0].Time) return Keys[0].Color;
        if (t >= Keys[count - 1].Time) return Keys[count - 1].Color;
        int i = 0;
        while (i < count - 2 && t >= Keys[i + 1].Time) i++;
        var span = Keys[i + 1].Time - Keys[i].Time;
        var f = span > 1e-6f ? (t - Keys[i].Time) / span : 1.0f;
        return Vector4.Lerp(Keys[i].Color, Keys[i + 1].Color, f);
    }

    /// <summary>LUT の 1 行 (RGBA × samples) に焼く</summary>
    public void Bake(Span<float> dst, int samples = VfxCurve.BakeSamples)
    {
        for (int i = 0; i < samples; i++)
        {
            var c = Evaluate(i / (float)(samples - 1));
            dst[i * 4] = c.X; dst[i * 4 + 1] = c.Y; dst[i * 4 + 2] = c.Z; dst[i * 4 + 3] = c.W;
        }
    }

    public VfxGradient Clone() => new() { Keys = new List<VfxGradientKey>(Keys) };
}

// ==========================================================================
// 値 : 数 / [最小, 最大] / {"Param": "名前", "Min": a, "Max": b}
//   パラメーターを使う時 : 範囲 = [Min × 値, Max × 値] (Min / Max を書かなければ 1 = 値そのまま)
// ==========================================================================
[JsonConverter(typeof(VfxFloatConverter))]
public struct VfxFloat
{
    public float   Min;
    public float   Max;
    public string? Param;

    public VfxFloat(float value) { Min = value; Max = value; Param = null; }
    public VfxFloat(float min, float max) { Min = min; Max = max; Param = null; }
    public static VfxFloat FromParam(string name, float min = 1.0f, float max = 1.0f) => new(min, max) { Param = name };
    public static implicit operator VfxFloat(float value) => new(value);

    public readonly bool IsConstant => Param == null && Min == Max;

    /// <summary>パラメーターを当てた範囲 (Min ≦ Max に並べる)</summary>
    public readonly (float Min, float Max) Resolve(VfxParameterValues? values)
    {
        float a = Min, b = Max;
        if (Param != null && values != null && values.TryGet(Param, out var v)) { a *= v.X; b *= v.X; }
        if (!float.IsFinite(a)) a = 0.0f;
        if (!float.IsFinite(b)) b = a;
        return a <= b ? (a, b) : (b, a);
    }

    public override readonly string ToString() => Param != null ? $"{{{Param}}}" : Min == Max ? Min.ToString("0.###") : $"[{Min:0.###}, {Max:0.###}]";
}

[JsonConverter(typeof(VfxVector3Converter))]
public struct VfxVector3
{
    public Vector3 Value;
    public string? Param;   // パラメーター (Vector3) があればその値
    public VfxVector3(Vector3 value) { Value = value; Param = null; }
    public static implicit operator VfxVector3(Vector3 value) => new(value);
    public readonly Vector3 Resolve(VfxParameterValues? values) =>
        Param != null && values != null && values.TryGet(Param, out var v) ? new Vector3(v.X, v.Y, v.Z) : Value;
}

[JsonConverter(typeof(VfxColorConverter))]
public struct VfxColor
{
    public Vector4 Value;   // 線形の RGB + A (1 を超えると光る)
    public string? Param;   // パラメーター (Color) があればその値
    public VfxColor(Vector4 value) { Value = value; Param = null; }
    public static implicit operator VfxColor(Vector4 value) => new(value);
    public readonly Vector4 Resolve(VfxParameterValues? values) =>
        Param != null && values != null && values.TryGet(Param, out var v) ? v : Value;
}

/// <summary>パラメーターの値を引く (アセットの既定値 + VisualEffect.SetFloat などで上書きした値)</summary>
public sealed class VfxParameterValues
{
    private readonly Dictionary<string, Vector4> _values = new(StringComparer.Ordinal);
    public int Version { get; private set; }
    /// <summary>無い名前はこのアセットの既定値 (VisualEffectSystem が入れる)</summary>
    internal VisualEffectAsset? Defaults;
    public bool TryGet(string name, out Vector4 value)
    {
        if (_values.Count > 0 && _values.TryGetValue(name, out value)) return true;
        if (Defaults != null)
            foreach (var p in Defaults.Parameters)
                if (p.Name == name) { value = p.Value; return true; }
        value = default;
        return false;
    }
    public void Set(string name, Vector4 value)
    {
        if (_values.TryGetValue(name, out var old) && old == value) return;
        _values[name] = value;
        Version++;
    }
    public void Clear() { _values.Clear(); Version++; }
    public IEnumerable<KeyValuePair<string, Vector4>> Entries => _values;
}

// ---------------------------------------------------------------------
// JSON の形
// ---------------------------------------------------------------------
internal static class VfxJson
{
    public static float[] ReadNumbers(ref Utf8JsonReader reader)
    {
        var list = new List<float>(4);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) list.Add(reader.GetSingle());
        return list.ToArray();
    }

    public static void WriteNumbers(Utf8JsonWriter writer, params float[] values)
    {
        writer.WriteStartArray();
        foreach (var v in values) writer.WriteNumberValue(MathF.Round(v, 5));
        writer.WriteEndArray();
    }
}

internal sealed class VfxCurveKeyConverter : JsonConverter<VfxCurveKey>
{
    public override VfxCurveKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A curve key must be [time, value].");
        var n = VfxJson.ReadNumbers(ref reader);
        return new VfxCurveKey(n.Length > 0 ? n[0] : 0.0f, n.Length > 1 ? n[1] : 0.0f);
    }
    public override void Write(Utf8JsonWriter writer, VfxCurveKey value, JsonSerializerOptions options) => VfxJson.WriteNumbers(writer, value.Time, value.Value);
}

internal sealed class VfxGradientKeyConverter : JsonConverter<VfxGradientKey>
{
    public override VfxGradientKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A gradient key must be [time, r, g, b, a].");
        var n = VfxJson.ReadNumbers(ref reader);
        float at(int i, float d) => n.Length > i ? n[i] : d;
        return new VfxGradientKey(at(0, 0.0f), new Vector4(at(1, 1.0f), at(2, 1.0f), at(3, 1.0f), at(4, 1.0f)));
    }
    public override void Write(Utf8JsonWriter writer, VfxGradientKey value, JsonSerializerOptions options) =>
        VfxJson.WriteNumbers(writer, value.Time, value.Color.X, value.Color.Y, value.Color.Z, value.Color.W);
}

internal sealed class VfxFloatConverter : JsonConverter<VfxFloat>
{
    public override VfxFloat Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number: return new VfxFloat(reader.GetSingle());
            case JsonTokenType.StartArray:
            {
                var n = VfxJson.ReadNumbers(ref reader);
                return n.Length switch { 0 => new VfxFloat(0.0f), 1 => new VfxFloat(n[0]), _ => new VfxFloat(n[0], n[1]) };
            }
            case JsonTokenType.StartObject:
            {
                var result = new VfxFloat(1.0f);
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    var name = reader.GetString();
                    reader.Read();
                    if (string.Equals(name, "Param", StringComparison.OrdinalIgnoreCase)) result.Param = reader.GetString();
                    else if (string.Equals(name, "Min", StringComparison.OrdinalIgnoreCase)) result.Min = reader.GetSingle();
                    else if (string.Equals(name, "Max", StringComparison.OrdinalIgnoreCase)) result.Max = reader.GetSingle();
                    else reader.Skip();
                }
                if (string.IsNullOrEmpty(result.Param)) result.Param = null;
                return result;
            }
            default: throw new JsonException("A VFX value must be a number, [min, max] or {\"Param\": name}.");
        }
    }

    public override void Write(Utf8JsonWriter writer, VfxFloat value, JsonSerializerOptions options)
    {
        if (value.Param != null)
        {
            writer.WriteStartObject();
            writer.WriteString("Param", value.Param);
            if (value.Min != 1.0f || value.Max != 1.0f)
            {
                writer.WriteNumber("Min", MathF.Round(value.Min, 5));
                writer.WriteNumber("Max", MathF.Round(value.Max, 5));
            }
            writer.WriteEndObject();
        }
        else if (value.Min == value.Max) writer.WriteNumberValue(MathF.Round(value.Min, 5));
        else VfxJson.WriteNumbers(writer, value.Min, value.Max);
    }
}

internal sealed class VfxVector3Converter : JsonConverter<VfxVector3>
{
    public override VfxVector3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartArray)
        {
            var n = VfxJson.ReadNumbers(ref reader);
            return new VfxVector3(new Vector3(n.Length > 0 ? n[0] : 0.0f, n.Length > 1 ? n[1] : 0.0f, n.Length > 2 ? n[2] : 0.0f));
        }
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("A VFX vector must be [x, y, z] or {\"Param\": name}.");
        var result = new VfxVector3();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString();
            reader.Read();
            if (string.Equals(name, "Param", StringComparison.OrdinalIgnoreCase)) result.Param = reader.GetString();
            else if (string.Equals(name, "Value", StringComparison.OrdinalIgnoreCase) && reader.TokenType == JsonTokenType.StartArray)
            {
                var n = VfxJson.ReadNumbers(ref reader);
                result.Value = new Vector3(n.Length > 0 ? n[0] : 0.0f, n.Length > 1 ? n[1] : 0.0f, n.Length > 2 ? n[2] : 0.0f);
            }
            else reader.Skip();
        }
        if (string.IsNullOrEmpty(result.Param)) result.Param = null;
        return result;
    }

    public override void Write(Utf8JsonWriter writer, VfxVector3 value, JsonSerializerOptions options)
    {
        if (value.Param == null) { VfxJson.WriteNumbers(writer, value.Value.X, value.Value.Y, value.Value.Z); return; }
        writer.WriteStartObject();
        writer.WriteString("Param", value.Param);
        writer.WritePropertyName("Value");
        VfxJson.WriteNumbers(writer, value.Value.X, value.Value.Y, value.Value.Z);
        writer.WriteEndObject();
    }
}

internal sealed class VfxColorConverter : JsonConverter<VfxColor>
{
    public override VfxColor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        static Vector4 toColor(float[] n) => new(n.Length > 0 ? n[0] : 1.0f, n.Length > 1 ? n[1] : 1.0f, n.Length > 2 ? n[2] : 1.0f, n.Length > 3 ? n[3] : 1.0f);
        if (reader.TokenType == JsonTokenType.StartArray) return new VfxColor(toColor(VfxJson.ReadNumbers(ref reader)));
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("A VFX color must be [r, g, b, a] or {\"Param\": name}.");
        var result = new VfxColor(Vector4.One);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString();
            reader.Read();
            if (string.Equals(name, "Param", StringComparison.OrdinalIgnoreCase)) result.Param = reader.GetString();
            else if (string.Equals(name, "Value", StringComparison.OrdinalIgnoreCase) && reader.TokenType == JsonTokenType.StartArray) result.Value = toColor(VfxJson.ReadNumbers(ref reader));
            else reader.Skip();
        }
        if (string.IsNullOrEmpty(result.Param)) result.Param = null;
        return result;
    }

    public override void Write(Utf8JsonWriter writer, VfxColor value, JsonSerializerOptions options)
    {
        if (value.Param == null) { VfxJson.WriteNumbers(writer, value.Value.X, value.Value.Y, value.Value.Z, value.Value.W); return; }
        writer.WriteStartObject();
        writer.WriteString("Param", value.Param);
        writer.WritePropertyName("Value");
        VfxJson.WriteNumbers(writer, value.Value.X, value.Value.Y, value.Value.Z, value.Value.W);
        writer.WriteEndObject();
    }
}

/// <summary>Vector3 / Vector4 を [x, y, z(, w)] で書く (VFX のアセットの中だけ)</summary>
internal sealed class VfxVector3ArrayConverter : JsonConverter<Vector3>
{
    public override Vector3 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A vector must be [x, y, z].");
        var n = VfxJson.ReadNumbers(ref reader);
        return new Vector3(n.Length > 0 ? n[0] : 0.0f, n.Length > 1 ? n[1] : 0.0f, n.Length > 2 ? n[2] : 0.0f);
    }
    public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options) => VfxJson.WriteNumbers(writer, value.X, value.Y, value.Z);
}

internal sealed class VfxVector4ArrayConverter : JsonConverter<Vector4>
{
    public override Vector4 Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("A vector must be [x, y, z, w].");
        var n = VfxJson.ReadNumbers(ref reader);
        return new Vector4(n.Length > 0 ? n[0] : 0.0f, n.Length > 1 ? n[1] : 0.0f, n.Length > 2 ? n[2] : 0.0f, n.Length > 3 ? n[3] : 0.0f);
    }
    public override void Write(Utf8JsonWriter writer, Vector4 value, JsonSerializerOptions options) => VfxJson.WriteNumbers(writer, value.X, value.Y, value.Z, value.W);
}
