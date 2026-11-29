using System.Numerics;
using System.Reflection;

namespace GameEngine.Rendering;

// ==========================================================================
// v2.5 : ポストエフェクトの種類 (名前 → 作り方 / 値の型 / 差し込む所)
//   C# のエフェクト : 読み込み済みのアセンブリの [PostEffect] の付いたクラス (エンジン共通の物もゲームの物も)
//   シェーダーだけのエフェクト : .posteffect.hlsl (パスで探す。初めて使う時に読んでコンパイル)
//   ゲームの DLL を読み直す時 (エディター) は Forget(assembly) で古い型を捨て、次に探す時に新しい型を見つける
// ==========================================================================
public sealed class PostEffectDefinition
{
    public string Name { get; }
    public PostEffectPoint Point { get; internal set; }
    public int Order { get; internal set; }
    /// <summary>C# のエフェクトの型 (シェーダーだけの物は null)</summary>
    public Type? EffectType { get; }
    public Type SettingsType { get; }
    /// <summary>シェーダーだけのエフェクト (null なら C# のエフェクト)</summary>
    public ShaderPostEffect? Shader { get; }
    /// <summary>エンジン共通のエフェクトか</summary>
    public bool BuiltIn { get; }
    /// <summary>捨てた定義か (DLL を読み直した / シェーダーの @param が変わった)。使っている所は作り直す</summary>
    public bool Retired { get; internal set; }
    /// <summary>v2.7 : プロファイルに無くても既定の値で使う ([PostEffect(Implicit = true)])</summary>
    public bool Implicit { get; internal set; }

    internal SettingsLayout Layout { get; }

    internal PostEffectDefinition(string name, PostEffectPoint point, int order, Type? effectType, Type settingsType, SettingsLayout layout, ShaderPostEffect? shader, bool builtIn)
    {
        Name = name;
        Point = point;
        Order = order;
        EffectType = effectType;
        SettingsType = settingsType;
        Layout = layout;
        Shader = shader;
        BuiltIn = builtIn;
    }

    private PostEffectField[]? _fields;

    /// <summary>値の項目 (インスペクター用。並びは Settings のフィールド / @param の順)</summary>
    public IReadOnlyList<PostEffectField> Fields => _fields ??= buildFields();

    private PostEffectField[] buildFields()
    {
        var list = new PostEffectField[Layout.Fields.Length];
        for (int i = 0; i < list.Length; i++)
        {
            var f = Layout.Fields[i];
            RangeAttribute? range = null;
            string? tooltip = null, header = null;
            Type valueType;
            if (f.Field != null)
            {
                range   = f.Field.GetCustomAttributes(typeof(RangeAttribute), false).FirstOrDefault() as RangeAttribute;
                tooltip = (f.Field.GetCustomAttributes(typeof(TooltipAttribute), false).FirstOrDefault() as TooltipAttribute)?.Text;
                header  = (f.Field.GetCustomAttributes(typeof(HeaderAttribute), false).FirstOrDefault() as HeaderAttribute)?.Text;
                valueType = f.Field.FieldType;
            }
            else
            {
                var p = Shader!.Parameters.FirstOrDefault(p => p.Name == f.Name);
                if (p?.Range is { } r) range = new RangeAttribute(r.X, r.Y);
                valueType = f.Kind == SettingsSlotKind.String ? typeof(string) : f.Width == 1 ? typeof(float) : typeof(Vector4);
                if (p?.Type == ShaderParamType.Color) tooltip = "Color (linear)";
                if (p?.Type == ShaderParamType.Texture) tooltip = "Texture : white / black / an image path in Assets";
            }
            list[i] = new PostEffectField(f.Name, valueType, range, tooltip, header, SettingsLayout.ToObject(f, Layout.Defaults, Layout.DefaultStrings));
        }
        return list;
    }

    /// <summary>プロファイルの上書きの値 (無い / 読めなければ既定の値)</summary>
    public object? GetValue(PostProcessProfileEffect entry, string field)
    {
        var index = Layout.IndexOf(field);
        if (index < 0) return null;
        var f = Layout.Fields[index];
        if (!entry.Overrides.TryGetValue(field, out var node)) return Fields[index].Default;
        var values = (float[])Layout.Defaults.Clone();
        var strings = (string?[])Layout.DefaultStrings.Clone();
        return SettingsLayout.FromJson(f, node, values, strings) ? SettingsLayout.ToObject(f, values, strings) : Fields[index].Default;
    }

    /// <summary>エフェクトの既定の値 (新しいインスタンス)</summary>
    public PostEffectSettings CreateSettings()
    {
        if (Shader != null) return new ShaderPostEffectSettings(Layout.FloatCount, Layout.StringCount, Layout.Defaults, Layout.DefaultStrings);
        return (PostEffectSettings)Activator.CreateInstance(SettingsType)!;
    }

    internal PostEffect CreateEffect()
    {
        var effect = Shader != null ? new ShaderPostEffectRunner(Shader) : (PostEffect)Activator.CreateInstance(EffectType!)!;
        effect.Definition = this;
        return effect;
    }

    internal static string ShaderKey(string path) => "Shader:" + path.Replace('\\', '/');
}

/// <summary>ポストエフェクトの値の 1 項目 (インスペクター用)</summary>
public sealed record PostEffectField(string Name, Type ValueType, RangeAttribute? Range, string? Tooltip, string? Header, object? Default);

public static class PostEffectRegistry
{
    private static readonly object _lock = new();
    private static Dictionary<string, PostEffectDefinition>? _byName;
    private static readonly Dictionary<string, PostEffectDefinition> _shaders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<WeakReference<Assembly>> _retired = new();
    private static List<PostEffectDefinition>? _list;
    private static Dictionary<Type, PostEffectDefinition> _byType = new();   // 探し直しても同じ型は同じ定義のまま
    private static readonly HashSet<string> _missing = new(StringComparer.Ordinal);   // 探しても無かった名前 (毎フレーム探し直さない)

    /// <summary>シェーダーだけのエフェクトを読むアセット (Engine が入れる)</summary>
    internal static AssetManager? Assets { get; set; }

    /// <summary>定義が変わった回数 (使っている所が作り直すかを見る)</summary>
    public static int Version { get; private set; }

    /// <summary>C# のエフェクトの一覧 (名前の順。エディターの「Add Effect」)</summary>
    public static IReadOnlyList<PostEffectDefinition> Known
    {
        get
        {
            lock (_lock)
            {
                scan();
                return _list ??= _byName!.Values.OrderBy(d => d.BuiltIn ? 0 : 1).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
            }
        }
    }

    private static List<PostEffectDefinition>? _implicit;
    private static int _implicitVersion = -1;

    /// <summary>v2.7 : プロファイルに無くても使うエフェクト (Implicit)</summary>
    internal static List<PostEffectDefinition> Implicit
    {
        get
        {
            lock (_lock)
            {
                scan();
                if (_implicit == null || _implicitVersion != Version || _list == null)
                {
                    _implicit = _byName!.Values.Where(d => d.Implicit).OrderBy(d => d.Order).ToList();
                    _implicitVersion = Version;
                    _list ??= _byName!.Values.OrderBy(d => d.BuiltIn ? 0 : 1).ThenBy(d => d.Name, StringComparer.Ordinal).ToList();
                }
                return _implicit;
            }
        }
    }

    /// <summary>名前から探す (無ければ後から読み込んだアセンブリも探す)</summary>
    public static PostEffectDefinition? Find(string name)
    {
        lock (_lock)
        {
            scan();
            if (_byName!.TryGetValue(name, out var found)) return found;
            if (_missing.Contains(name)) return null;
            _byName = null;   // 後から読み込んだ DLL (ゲームの物) を探し直す (無かった名前は覚えて、次からは探さない)
            scan();
            if (_byName!.TryGetValue(name, out found)) return found;
            _missing.Add(name);
            return null;
        }
    }

    /// <summary>アセンブリを読んだ後 (ゲームの DLL) : 次に使う時に探し直す</summary>
    public static void Rescan()
    {
        lock (_lock)
        {
            _byName = null;
            _list = null;
            _missing.Clear();
        }
    }

    /// <summary>プロファイルの 1 つのエフェクトの定義 (シェーダーの物はパスで読む。読めなければ null)</summary>
    public static PostEffectDefinition? Resolve(PostProcessProfileEffect effect)
    {
        if (effect.Shader is { Length: > 0 } shader) return FindShader(shader);
        return Find(effect.Type);
    }

    /// <summary>シェーダーだけのエフェクト (.posteffect.hlsl) を読む (同じパスは同じ定義。@param が変わったら新しい定義)</summary>
    public static PostEffectDefinition? FindShader(string path)
    {
        lock (_lock)
        {
            if (_shaders.TryGetValue(path, out var found) && !found.Retired) return found;
            var asset = Assets?.LoadPostEffectShader(path);
            if (asset == null || !asset.Parsed || !asset.IsEffect) return null;   // v2.8 : @posteffect の無い物は C# のエフェクトが読むシェーダー
            var definition = new PostEffectDefinition(asset.DisplayName, asset.Point, asset.Order, null, typeof(ShaderPostEffectSettings),
                                                      SettingsLayout.ForShader(asset.Parameters), asset, builtIn: false);
            _shaders[path] = definition;
            return definition;
        }
    }

    /// <summary>シェーダーの @param / @point が変わった時 : 前の定義を捨てる (使っている所は次のフレームで作り直す)</summary>
    internal static void RetireShader(string path)
    {
        lock (_lock)
        {
            if (!_shaders.Remove(path, out var old)) return;
            old.Retired = true;
            Version++;
        }
    }

    /// <summary>ゲームの DLL を読み直す前 (エディター) : その DLL のエフェクトを捨てる</summary>
    public static void Forget(Assembly assembly)
    {
        lock (_lock)
        {
            if (_byName != null)
            {
                foreach (var d in _byName.Values) if (d.EffectType?.Assembly == assembly || d.SettingsType.Assembly == assembly) d.Retired = true;
            }
            _retired.Add(new WeakReference<Assembly>(assembly));
            _byName = null;
            _list = null;
            _missing.Clear();
            foreach (var type in _byType.Keys.Where(t => t.Assembly == assembly).ToList()) _byType.Remove(type);
            Version++;
        }
        SettingsLayout.Forget(assembly);
    }

    private static bool isRetired(Assembly assembly)
    {
        foreach (var weak in _retired) if (weak.TryGetTarget(out var a) && a == assembly) return true;
        return false;
    }

    private static void scan()
    {
        if (_byName != null) return;
        var map = new Dictionary<string, PostEffectDefinition>(StringComparer.Ordinal);
        var engine = typeof(PostEffect).Assembly;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || isRetired(assembly)) continue;
            if (assembly != engine && !assembly.GetReferencedAssemblies().Any(r => r.Name == engine.GetName().Name)) continue;
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray()!; }
            foreach (var type in types)
            {
                if (type.IsAbstract || !typeof(PostEffect).IsAssignableFrom(type)) continue;
                if (type.GetCustomAttribute<PostEffectAttribute>() is not { } attribute) continue;
                if (type.GetConstructor(Type.EmptyTypes) == null) continue;
                var settingsType = findSettingsType(type);
                if (settingsType == null) continue;
                if (!_byType.TryGetValue(type, out var definition))
                {
                    definition = new PostEffectDefinition(attribute.Name, attribute.Point, attribute.Order, type, settingsType, SettingsLayout.Of(settingsType),
                                                          null, builtIn: assembly == engine) { Implicit = attribute.Implicit };
                    _byType[type] = definition;
                }
                if (map.TryGetValue(attribute.Name, out var existing))
                {
                    Console.WriteLine($"[PostEffect] Two effects have the same name '{attribute.Name}' ({existing.EffectType} / {type}). The first one is used.");
                    continue;
                }
                map[attribute.Name] = definition;
            }
        }
        _byName = map;
        _list = null;
    }

    private static Type? findSettingsType(Type type)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(PostEffect<>)) return t.GetGenericArguments()[0];
        }
        return null;
    }
}
