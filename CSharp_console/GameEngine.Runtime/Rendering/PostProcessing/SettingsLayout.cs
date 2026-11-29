using System.Numerics;
using System.Reflection;
using System.Text.Json.Nodes;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.5 : ポストエフェクトの値の並び (PostEffectSettings のフィールド → float の配列 + 文字列の配列)
//   Volume で混ぜる時は配列のまま混ぜる (毎フレーム反射で読み書きしない)。値が変わった時だけ Settings のフィールドへ書く
//   シェーダーだけのエフェクト (@param) も同じ並びにする (Fields の Field が null。値は ShaderPostEffectSettings.Values)
// ==========================================================================
internal enum SettingsSlotKind { Float, Int, Bool, Enum, Vector, String }

internal sealed class SettingsField
{
    public required string Name { get; init; }
    public required SettingsSlotKind Kind { get; init; }
    public required int Offset { get; init; }   // Kind が String なら文字列の配列の番号、それ以外は float の配列の番号
    public required int Width  { get; init; }   // float の数 (Vector は 2〜4)
    public FieldInfo? Field { get; init; }
    public Type? ValueType { get; init; }        // フィールドの型 (enum / Vector の種類)
    public bool Lerp => Kind is SettingsSlotKind.Float or SettingsSlotKind.Vector;
}

internal sealed class SettingsLayout
{
    public Type SettingsType { get; }
    public SettingsField[] Fields { get; }
    public int FloatCount  { get; }
    public int StringCount { get; }
    public float[]   Defaults       { get; }
    public string?[] DefaultStrings { get; }
    private readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);

    private static readonly Dictionary<Type, SettingsLayout> _cache = new();
    private static readonly object _lock = new();

    private SettingsLayout(Type type, List<SettingsField> fields, int floats, int strings, PostEffectSettings? defaults)
    {
        SettingsType = type;
        Fields       = fields.ToArray();
        FloatCount   = floats;
        StringCount  = strings;
        Defaults       = new float[floats];
        DefaultStrings = new string?[strings];
        for (int i = 0; i < Fields.Length; i++) _byName[Fields[i].Name] = i;
        if (defaults != null) Read(defaults, Defaults, DefaultStrings);
    }

    public int IndexOf(string name) => _byName.TryGetValue(name, out var i) ? i : -1;

    /// <summary>Settings の型の並び (public なフィールド。初回だけ反射で作り、覚える)</summary>
    public static SettingsLayout Of(Type type)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(type, out var found)) return found;
            var fields = new List<SettingsField>();
            int floats = 0, strings = 0;
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (field.IsInitOnly || field.IsDefined(typeof(HideInInspectorAttribute))) continue;
                var t = field.FieldType;
                SettingsSlotKind kind;
                int width = 1;
                if (t == typeof(float) || t == typeof(double)) kind = SettingsSlotKind.Float;
                else if (t == typeof(int)) kind = SettingsSlotKind.Int;
                else if (t == typeof(bool)) kind = SettingsSlotKind.Bool;
                else if (t.IsEnum) kind = SettingsSlotKind.Enum;
                else if (t == typeof(Vector2)) { kind = SettingsSlotKind.Vector; width = 2; }
                else if (t == typeof(Vector3)) { kind = SettingsSlotKind.Vector; width = 3; }
                else if (t == typeof(Vector4)) { kind = SettingsSlotKind.Vector; width = 4; }
                else if (t == typeof(string)) kind = SettingsSlotKind.String;
                else continue;   // 混ぜられない型は値にしない
                var offset = kind == SettingsSlotKind.String ? strings++ : floats;
                if (kind != SettingsSlotKind.String) floats += width;
                fields.Add(new SettingsField { Name = field.Name, Kind = kind, Offset = offset, Width = width, Field = field, ValueType = t });
            }
            var layout = new SettingsLayout(type, fields, floats, strings, (PostEffectSettings)Activator.CreateInstance(type)!);
            _cache[type] = layout;
            return layout;
        }
    }

    /// <summary>シェーダーだけのエフェクトの並び (@param の順。値は float か float4)</summary>
    public static SettingsLayout ForShader(IReadOnlyList<ShaderPostEffectParam> parameters)
    {
        var fields = new List<SettingsField>();
        int floats = 0, strings = 0;
        foreach (var p in parameters)
        {
            if (p.Type == ShaderParamType.Texture)
            {
                fields.Add(new SettingsField { Name = p.Name, Kind = SettingsSlotKind.String, Offset = strings++, Width = 1 });
                continue;
            }
            var width = p.Type == ShaderParamType.Float ? 1 : 4;
            fields.Add(new SettingsField { Name = p.Name, Kind = width == 1 ? SettingsSlotKind.Float : SettingsSlotKind.Vector, Offset = floats, Width = width,
                                           ValueType = width == 1 ? typeof(float) : typeof(Vector4) });
            floats += width;
        }
        var layout = new SettingsLayout(typeof(ShaderPostEffectSettings), fields, floats, strings, null);
        foreach (var p in parameters)
        {
            var f = layout.Fields[layout.IndexOf(p.Name)];
            if (f.Kind == SettingsSlotKind.String) layout.DefaultStrings[f.Offset] = p.DefaultTexture;
            else if (f.Width == 1) layout.Defaults[f.Offset] = p.DefaultValue.X;
            else { layout.Defaults[f.Offset] = p.DefaultValue.X; layout.Defaults[f.Offset + 1] = p.DefaultValue.Y; layout.Defaults[f.Offset + 2] = p.DefaultValue.Z; layout.Defaults[f.Offset + 3] = p.DefaultValue.W; }
        }
        return layout;
    }

    /// <summary>ゲームの DLL を読み直す前 : その型の並びを忘れる (古い型を持ち続けない)</summary>
    public static void Forget(Assembly assembly)
    {
        lock (_lock)
        {
            foreach (var type in _cache.Keys.Where(t => t.Assembly == assembly).ToList()) _cache.Remove(type);
        }
    }

    // ---------------------------------------------------------------------
    // Settings ⇔ 配列
    // ---------------------------------------------------------------------

    public void Read(PostEffectSettings settings, float[] values, string?[] strings)
    {
        if (settings is ShaderPostEffectSettings shader)
        {
            Array.Copy(shader.Values, values, Math.Min(values.Length, shader.Values.Length));
            Array.Copy(shader.Textures, strings, Math.Min(strings.Length, shader.Textures.Length));
            return;
        }
        foreach (var f in Fields)
        {
            var value = f.Field!.GetValue(settings);
            Write(f, value, values, strings);
        }
    }

    /// <summary>配列 → Settings (前に書いた値 applied と違う時だけ。戻り値 = 書いたか)</summary>
    public bool Apply(float[] values, string?[] strings, float[] applied, string?[] appliedStrings, PostEffectSettings settings, bool force)
    {
        if (!force && values.AsSpan().SequenceEqual(applied) && strings.AsSpan().SequenceEqual(appliedStrings)) return false;
        if (settings is ShaderPostEffectSettings shader)
        {
            Array.Copy(values, shader.Values, Math.Min(values.Length, shader.Values.Length));
            Array.Copy(strings, shader.Textures, Math.Min(strings.Length, shader.Textures.Length));
        }
        else
        {
            foreach (var f in Fields) f.Field!.SetValue(settings, ToObject(f, values, strings));
        }
        Array.Copy(values, applied, values.Length);
        Array.Copy(strings, appliedStrings, strings.Length);
        return true;
    }

    public static void Write(SettingsField f, object? value, float[] values, string?[] strings)
    {
        switch (f.Kind)
        {
            case SettingsSlotKind.Float:  values[f.Offset] = Convert.ToSingle(value); break;
            case SettingsSlotKind.Int:    values[f.Offset] = Convert.ToInt32(value); break;
            case SettingsSlotKind.Bool:   values[f.Offset] = value is true ? 1.0f : 0.0f; break;
            case SettingsSlotKind.Enum:   values[f.Offset] = value == null ? 0 : Convert.ToInt32(value); break;
            case SettingsSlotKind.String: strings[f.Offset] = value as string; break;
            case SettingsSlotKind.Vector:
                var v = value switch { Vector2 v2 => new Vector4(v2, 0, 0), Vector3 v3 => new Vector4(v3, 0), Vector4 v4 => v4, _ => Vector4.Zero };
                values[f.Offset] = v.X;
                if (f.Width > 1) values[f.Offset + 1] = v.Y;
                if (f.Width > 2) values[f.Offset + 2] = v.Z;
                if (f.Width > 3) values[f.Offset + 3] = v.W;
                break;
        }
    }

    public static object? ToObject(SettingsField f, float[] values, string?[] strings)
    {
        switch (f.Kind)
        {
            case SettingsSlotKind.Float:  return f.ValueType == typeof(double) ? (object)(double)values[f.Offset] : (object)values[f.Offset];   // (object) が無いと float も double になる
            case SettingsSlotKind.Int:    return (int)MathF.Round(values[f.Offset]);
            case SettingsSlotKind.Bool:   return values[f.Offset] > 0.5f;
            case SettingsSlotKind.Enum:   return Enum.ToObject(f.ValueType!, (int)MathF.Round(values[f.Offset]));
            case SettingsSlotKind.String: return strings[f.Offset];
            default:
                var o = f.Offset;
                return f.Width switch
                {
                    2 => new Vector2(values[o], values[o + 1]),
                    3 => new Vector3(values[o], values[o + 1], values[o + 2]),
                    _ => (object)new Vector4(values[o], values[o + 1], values[o + 2], values[o + 3]),
                };
        }
    }

    /// <summary>上書きの値 (JSON) → 配列。読めない値は false (その項目は上書きしない)</summary>
    public static bool FromJson(SettingsField f, JsonNode node, float[] values, string?[] strings)
    {
        try
        {
            switch (f.Kind)
            {
                case SettingsSlotKind.String:
                    strings[f.Offset] = node.GetValue<string>();
                    return true;
                case SettingsSlotKind.Bool:
                    values[f.Offset] = node.GetValueKind() == System.Text.Json.JsonValueKind.True ? 1 : node.GetValueKind() == System.Text.Json.JsonValueKind.False ? 0 : node.GetValue<float>();
                    return true;
                case SettingsSlotKind.Enum:
                    if (node.GetValueKind() == System.Text.Json.JsonValueKind.String)
                    {
                        if (!Enum.TryParse(f.ValueType!, node.GetValue<string>(), true, out var parsed)) return false;
                        values[f.Offset] = Convert.ToInt32(parsed);
                        return true;
                    }
                    values[f.Offset] = node.GetValue<int>();
                    return true;
                case SettingsSlotKind.Vector:
                    if (node is not JsonArray array) return false;
                    for (int i = 0; i < f.Width; i++) values[f.Offset + i] = i < array.Count && array[i] != null ? array[i]!.GetValue<float>() : (i == 3 ? 1.0f : 0.0f);
                    return true;
                default:
                    values[f.Offset] = node.GetValue<float>();
                    return true;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    /// <summary>値 (C# の型) → JSON (プロファイルに保存する形)</summary>
    public static JsonNode ToJson(object value) => value switch
    {
        bool b    => JsonValue.Create(b),
        int i     => JsonValue.Create(i),
        float f   => JsonValue.Create(f),
        double d  => JsonValue.Create((float)d),
        string s  => JsonValue.Create(s),
        Enum e    => JsonValue.Create(e.ToString()),
        Vector2 v => new JsonArray(v.X, v.Y),
        Vector3 v => new JsonArray(v.X, v.Y, v.Z),
        Vector4 v => new JsonArray(v.X, v.Y, v.Z, v.W),
        _ => throw new ArgumentException($"Post effect values cannot be {value.GetType().Name}."),
    };

    /// <summary>from を to へ t (0〜1) だけ近づける (上書きの印 mask のフィールドだけ)</summary>
    public void Blend(float[] from, string?[] fromStrings, float[] to, string?[] toStrings, bool[] mask, float t)
    {
        for (int i = 0; i < Fields.Length; i++)
        {
            if (!mask[i]) continue;
            var f = Fields[i];
            if (f.Kind == SettingsSlotKind.String)
            {
                if (t >= 0.5f) fromStrings[f.Offset] = toStrings[f.Offset];
                continue;
            }
            if (f.Lerp)
            {
                for (int k = 0; k < f.Width; k++) from[f.Offset + k] += (to[f.Offset + k] - from[f.Offset + k]) * t;
            }
            else if (t >= 0.5f)
            {
                from[f.Offset] = to[f.Offset];
            }
        }
    }
}
