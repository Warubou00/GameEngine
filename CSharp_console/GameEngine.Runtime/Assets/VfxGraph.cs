using System.Globalization;
using System.Numerics;
using System.Text;

namespace GameEngine;

// ==========================================================================
// v5.5 VX5 : VFX の自分のモジュール (式のグラフ)。Assets の「名前.vfxgraph.json」(形はシェーダーグラフと同じ JSON)
//   エミッターの Custom.Graph にこのファイルを入れると、そのエミッターの粒に毎フレーム グラフの計算をする (GPU)
//     Initialize の出力 : 生まれたフレームに 1 回 (位置 / 速度 / 色 / 大きさ / 寿命 / 回転を決める)
//     Update の出力     : 毎フレーム (いつもの Update (重力 / 空気抵抗 / ノイズ / 位置 += 速度 × 時間) の前)
//     Set Attribute     : 粒ごとの自分の値 (名前を付けた float1〜4。合計 8 個まで) を書く。Get Attribute で後のフレームに読む
//   計算 / ベクトル / ノイズ / 分解のノードはシェーダーグラフと同じ物 (ShaderGraph.Library)
//   値 (Parameter) は VisualEffect のパラメーター (同じ名前。SetFloat / SetVector / SetColor) か、ノードに書いた既定値
//   Point Cache : 画像の明るい所の点 (文字や形に粒を集める)。点は C# が画像から作り、GPU の点の表に入れる
//   HLSL : VfxGraphInit / VfxGraphUpdate の 2 つの関数。vfxSim.shader の後ろに付けて CSVfxCustom をコンパイルする (C++ の CreateVfxKernel)
//   エラーはシェーダーグラフと同じく「node_番号」でノードに戻す
// ==========================================================================
public static class VfxGraph
{
    public const string Extension = ".vfxgraph.json";
    /// <summary>粒ごとの自分の値の数 (float)</summary>
    public const int MaxAttributeFloats = 8;
    /// <summary>1 つのエミッターの値の数 (float4。点の表 1 つで 1 個使う)</summary>
    public const int MaxParamVectors = 8;   // NativeMethods.VfxCustomParamsPerEmitter

    public static bool IsGraph(string? path) => path != null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>VFX のグラフとして読む (ノードの表を VFX の物にする)</summary>
    public static ShaderGraph FromJson(string json)
    {
        var graph = ShaderGraph.FromJson(json);
        graph.Defs = Library;
        graph.DefCategories = Categories;
        return graph;
    }

    public static ShaderGraph Create()
    {
        return new ShaderGraph { Defs = Library, DefCategories = Categories };
    }

    /// <summary>新しいグラフ : Update の出力に「エミッターへ引く力」</summary>
    public static ShaderGraph CreateDefault()
    {
        var graph = Create();
        var particle = graph.Add("GetParticle", new Vector2(40, 60));
        var emitter  = graph.Add("Emitter", new Vector2(40, 300));
        var sub      = graph.Add("Subtract", new Vector2(300, 220));
        var strength = graph.Add("FloatParameter", new Vector2(300, 360));
        strength.Values["Name"] = "Pull";
        strength.Values["Default"] = "2";
        strength.Values["Max"] = "10";
        var mul      = graph.Add("Multiply", new Vector2(520, 260));
        var update   = graph.Add("Update", new Vector2(740, 120));
        graph.Connect(emitter.Id, "Position", sub.Id, "A");
        graph.Connect(particle.Id, "Position", sub.Id, "B");
        graph.Connect(sub.Id, "Out", mul.Id, "A");
        graph.Connect(strength.Id, "Value", mul.Id, "B");
        graph.Connect(mul.Id, "Out", update.Id, "Force");
        return graph;
    }

    // ---------------------------------------------------------------------
    // 値 / 自分の値 / 点の表の場所 (コードを作る前に決める。VisualEffectSystem が同じ並びで値を送る)
    // ---------------------------------------------------------------------
    public sealed class Layout
    {
        /// <summary>自分の値 : 名前 → (最初の float の場所, 数)</summary>
        public Dictionary<string, (int Offset, int Size)> Attributes = new(StringComparer.Ordinal);
        public int AttributeFloats;
        /// <summary>値 : 名前 → (float の場所 (float4 × 4 + 成分), 数 1 / 3 / 4, 既定値)</summary>
        public List<ParamSlot> Parameters = new();
        /// <summary>点の表 : ノード → (float4 の場所, 画像, 幅 m, しきい値)</summary>
        public List<PointCacheSlot> PointCaches = new();
        /// <summary>使う float4 の数 (0〜8)</summary>
        public int ParamVectors;
        internal Dictionary<int, int> ParamOfNode = new();        // ノード → float の場所
        internal Dictionary<int, int> PointsOfNode = new();       // ノード → float4 の場所
    }

    public sealed record ParamSlot(string Name, int Component, int Size, Vector4 Default);
    public sealed record PointCacheSlot(int Node, int Vector, string Texture, float Width, float Threshold, int MaxPoints);

    /// <summary>HLSL の関数 (VfxGraphInit / VfxGraphUpdate) を作る。result.Error が null ならコンパイルしてよい</summary>
    public static (ShaderGraphResult Result, Layout Layout) Generate(ShaderGraph graph)
    {
        var result = new ShaderGraphResult();
        var layout = new Layout();
        var defs = graph.Defs;

        // ---- 自分の値 (名前ごとに一番大きい型) ----
        foreach (var node in graph.Nodes.OrderBy(n => n.Id))
        {
            if (node.Type is not ("GetAttribute" or "SetAttribute")) continue;
            var name = attributeName(node);
            if (!isIdentifier(name)) { result.Errors[node.Id] = $"'{name}' cannot be an attribute name (letters, digits and _, starting with a letter)"; continue; }
            var size = attributeSize(node);
            layout.Attributes[name] = layout.Attributes.TryGetValue(name, out var before) ? (0, Math.Max(before.Size, size)) : (0, size);
        }
        var offset = 0;
        foreach (var name in layout.Attributes.Keys.ToList())
        {
            var size = layout.Attributes[name].Size;
            layout.Attributes[name] = (offset, size);
            offset += size;
        }
        layout.AttributeFloats = offset;
        if (offset > MaxAttributeFloats)
            foreach (var node in graph.Nodes.Where(n => n.Type is "GetAttribute" or "SetAttribute"))
            {
                var (o, s) = layout.Attributes.GetValueOrDefault(attributeName(node));
                if (o + s > MaxAttributeFloats) result.Errors[node.Id] = $"Too many attributes ({offset} floats; up to {MaxAttributeFloats})";
            }

        // ---- 点の表 (1 つで float4 を 1 個) → 値 (float は 4 個ずつ詰める、Vector3 / Color は float4 を 1 個) ----
        var vector = 0;
        foreach (var node in graph.Nodes.Where(n => n.Type == "PointCache").OrderBy(n => n.Id))
        {
            if (vector >= MaxParamVectors) { result.Errors[node.Id] = $"Too many parameters and point caches (up to {MaxParamVectors} vectors)"; continue; }
            layout.PointsOfNode[node.Id] = vector;
            layout.PointCaches.Add(new PointCacheSlot(node.Id, vector, prop(node, "Texture", "").Trim(),
                MathF.Max(0.001f, propFloat(node, "Width", 4.0f)), Math.Clamp(propFloat(node, "Threshold", 0.5f), 0.0f, 1.0f),
                Math.Clamp((int)propFloat(node, "MaxPoints", 16384), 16, 65536)));
            vector++;
        }
        var floatSlot = -1;   // 詰めている float4 の次の成分 (-1 = 無し)
        foreach (var node in graph.Nodes.Where(n => defs.TryGetValue(n.Type, out var d) && d.IsParameter).OrderBy(n => n.Id))
        {
            var name = prop(node, "Name", "").Trim();
            var isFloat = node.Type == "FloatParameter";
            int component;
            if (isFloat)
            {
                if (floatSlot < 0 || floatSlot % 4 == 0)
                {
                    if (vector >= MaxParamVectors) { result.Errors.TryAdd(node.Id, $"Too many parameters and point caches (up to {MaxParamVectors} vectors)"); continue; }
                    floatSlot = vector * 4;
                    vector++;
                }
                component = floatSlot++;
            }
            else
            {
                if (vector >= MaxParamVectors) { result.Errors.TryAdd(node.Id, $"Too many parameters and point caches (up to {MaxParamVectors} vectors)"); continue; }
                component = vector * 4;
                vector++;
            }
            var size = isFloat ? 1 : node.Type == "ColorParameter" ? 4 : 3;
            var fallback = isFloat ? new Vector4(propFloat(node, "Default", 1.0f), 0, 0, 0) : propVector(node, "Default");
            if (node.Type == "ColorParameter") fallback = new Vector4(toLinear(fallback.X), toLinear(fallback.Y), toLinear(fallback.Z), fallback.W);
            layout.ParamOfNode[node.Id] = component;
            layout.Parameters.Add(new ParamSlot(name, component, size, fallback));
        }
        layout.ParamVectors = vector;

        // ---- 出力 (Initialize / Update は 1 つずつ) ----
        var inits   = graph.Nodes.Where(n => n.Type == "Initialize").OrderBy(n => n.Id).ToList();
        var updates = graph.Nodes.Where(n => n.Type == "Update").OrderBy(n => n.Id).ToList();
        foreach (var extra in inits.Skip(1)) result.Errors[extra.Id] = "Only one Initialize node is used (this one is ignored)";
        foreach (var extra in updates.Skip(1)) result.Errors[extra.Id] = "Only one Update node is used (this one is ignored)";
        var initRoots = inits.Take(1).Concat(graph.Nodes.Where(n => n.Type == "SetAttribute" && prop(n, "Stage", "Update") == "Initialize").OrderBy(n => n.Id)).ToList();
        var updateRoots = updates.Take(1).Concat(graph.Nodes.Where(n => n.Type == "SetAttribute" && prop(n, "Stage", "Update") != "Initialize").OrderBy(n => n.Id)).ToList();

        var init   = graph.BuildCode(initRoots, result, special, layout);
        var update = graph.BuildCode(updateRoots, result, special, layout);

        var b = new StringBuilder();
        b.AppendLine("// Generated from a VFX graph (VX5). Edit the .vfxgraph.json in the VFX Graph window");
        b.Append(ShaderGraph.Helpers);
        void function(string name, ShaderGraph.BuiltCode code)
        {
            b.AppendLine($"void {name}(inout VfxGraphState s)");
            b.AppendLine("{");
            b.AppendLine("    const VfxGraphState IN = s;");
            foreach (var id in code.Order.Where(code.Used.Contains))
            {
                b.AppendLine($"#line 1 \"node_{id}\"");
                b.Append(code.Bodies[id]);
            }
            b.AppendLine("}");
        }
        function("VfxGraphInit", init);
        function("VfxGraphUpdate", update);
        result.Source = b.ToString();

        var used = new HashSet<int>(init.Used);
        used.UnionWith(update.Used);
        var blocking = result.Errors.Where(e => used.Contains(e.Key) || graph.Find(e.Key) is { } n && defs.TryGetValue(n.Type, out var d) && d.IsParameter).ToList();
        if (inits.Count == 0 && updates.Count == 0) result.Error = "graph:1:1: error: Add an Initialize or Update node";
        else if (blocking.Count > 0) result.Error = string.Join("\n", blocking.Select(e => $"node_{e.Key}:1:1: error: {e.Value}"));
        return (result, layout);
    }

    private static (string Expr, int Size)? special(string text) => text.Trim() switch
    {
        "@position" or "@worldpos" or "@localpos" => ("IN.Position", 3),
        "@posxy" or "@uv" or "@screenuv" => ("IN.Position.xy", 2),
        "@velocity" => ("IN.Velocity", 3),
        "@color"    => ("IN.Color", 4),
        "@size"     => ("IN.Size", 2),
        "@life"     => ("IN.Life", 1),
        "@rotation" => ("IN.Rotation", 1),
        "@random"   => ("IN.Random", 1),
        "@agenorm"  => ("saturate(IN.Age / IN.Life)", 1),
        "@time"     => ("IN.Time", 1),
        "@normal"   => ("float3(0.0f, 1.0f, 0.0f)", 3),
        "@view"     => ("float3(0.0f, 0.0f, 1.0f)", 3),
        _ => null,
    };

    private static string prop(ShaderGraphNode node, string name, string fallback) => node.Values.TryGetValue(name, out var v) ? v : fallback;
    private static float propFloat(ShaderGraphNode node, string name, float fallback) =>
        node.Values.TryGetValue(name, out var v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : fallback;
    private static Vector4 propVector(ShaderGraphNode node, string name) =>
        node.Values.TryGetValue(name, out var v) && ShaderAsset.TryParseVector(v, out var vec) ? vec : Library[node.Type].Properties.FirstOrDefault(p => p.Name == name) is { } p && ShaderAsset.TryParseVector(p.Default, out var d) ? d : Vector4.Zero;
    private static string attributeName(ShaderGraphNode node) => prop(node, "Name", "Value").Trim();
    private static int attributeSize(ShaderGraphNode node) => prop(node, "Type", "Float3") switch { "Float" => 1, "Float2" => 2, "Float4" => 4, _ => 3 };
    private static bool isIdentifier(string name) => name.Length > 0 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    private static float toLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    private static string f(float v)
    {
        if (!float.IsFinite(v)) v = 0;
        return v.ToString("0.0#######", CultureInfo.InvariantCulture) + "f";
    }

    // ---------------------------------------------------------------------
    // ノードの一覧 (計算 / ベクトル / ノイズ / 分解 / 定数はシェーダーグラフの物)
    // ---------------------------------------------------------------------
    public static readonly string[] Categories = { "Particle", "Attribute", "Parameter", "Constant", "Math", "Vector", "Noise", "Channel", "Output" };
    public static readonly IReadOnlyDictionary<string, NodeDef> Library = buildLibrary();

    private static PortDef P(string name, PortType type, string def = "0") => new(name, type, def);
    private const PortType F1 = PortType.Float, F2 = PortType.Float2, F3 = PortType.Float3, F4 = PortType.Float4, D = PortType.Dynamic;

    private static Layout layoutOf(NodeContext c) => c.UserData as Layout ?? new Layout();

    private static Dictionary<string, NodeDef> buildLibrary()
    {
        var list = new List<NodeDef>();
        void add(string type, string category, string title, PortDef[] ins, PortDef[] outs, Func<NodeContext, string[]> emit, string help, NodePropertyDef[]? props = null, bool isOutput = false, bool isParameter = false) =>
            list.Add(new NodeDef { Type = type, Category = category, Title = title, Inputs = ins, Outputs = outs, Emit = emit, Help = help, Properties = props ?? Array.Empty<NodePropertyDef>(), IsOutput = isOutput, IsParameter = isParameter });
        PortDef[] none = Array.Empty<PortDef>();

        // ---------- 粒 ----------
        add("GetParticle", "Particle", "Particle", none,
            new[] { P("Position", F3), P("Velocity", F3), P("Age", F1), P("Life", F1), P("AgeRatio", F1), P("Size", F2), P("Color", F4), P("Rotation", F1), P("Random", F1) },
            c => new[] { "IN.Position", "IN.Velocity", "IN.Age", "IN.Life", "saturate(IN.Age / IN.Life)", "IN.Size", "IN.Color", "IN.Rotation", "IN.Random" },
            "The particle at the start of this stage: position (world), velocity (m/s), age and life (s), age / life (0..1), size, color (linear), rotation (radians), random 0..1 (fixed per particle)");
        add("Emitter", "Particle", "Emitter", none, new[] { P("Position", F3), P("Up", F3), P("Forward", F3), P("Time", F1), P("DeltaTime", F1) },
            c => new[] { "IN.EmitterPosition", "rotateByQuaternion(IN.EmitterRotation, float3(0.0f, 1.0f, 0.0f))", "rotateByQuaternion(IN.EmitterRotation, float3(0.0f, 0.0f, 1.0f))", "IN.Time", "IN.DeltaTime" },
            "The emitter: world position, up (+Y) and forward (+Z) directions, effect time (s) and the step of this frame (s)");
        add("Random", "Particle", "Random", none, new[] { P("Value", F1), P("Signed", F1), P("Direction", F3), P("InSphere", F3) }, c =>
        {
            var v = c.Temp("float", "vfxRandom(s)");
            var d = c.Temp("float3", "vfxRandomUnit(s)");
            var r = c.Temp("float", "pow(vfxRandom(s), 1.0f / 3.0f)");
            return new[] { v, $"({v} * 2.0f - 1.0f)", d, $"({d} * {r})" };
        }, "New random numbers for each particle (a different value each frame in Update): 0..1, -1..1, a direction (length 1) and a point in a sphere of radius 1");
        add("Curl", "Noise", "Curl Noise", new[] { P("Position", F3, "@position"), P("Frequency", F1, "1") }, new[] { P("Out", F3) },
            c => new[] { $"curlNoise({c.In[0]} * {c.In[1]})" }, "Swirling flow (divergence free: particles do not bunch up). Use as a Force");
        add("RotateAround", "Vector", "Rotate Around Axis", new[] { P("Vector", F3, "(1, 0, 0)"), P("Axis", F3, "(0, 1, 0)"), P("Angle", F1, "0") }, new[] { P("Out", F3) }, c =>
        {
            var axis = c.Temp("float3", $"normalize({c.In[1]} + 1e-8f)");
            var half = c.Temp("float", $"{c.In[2]} * 0.5f");
            return new[] { $"rotateByQuaternion(float4({axis} * sin({half}), cos({half})), {c.In[0]})" };
        }, "Rotates Vector around Axis by Angle (radians)");

        // ---------- 点の表 ----------
        add("PointCache", "Particle", "Point Cache", new[] { P("T", F1, "@random") }, new[] { P("Position", F3), P("Local", F3), P("Count", F1) }, c =>
        {
            var layout = layoutOf(c);
            if (!layout.PointsOfNode.TryGetValue(c.Node.Id, out var vector)) { c.Fail("No room for this point cache"); return Array.Empty<string>(); }
            if (string.IsNullOrWhiteSpace(c.Prop("Texture"))) c.Fail("Set Texture (an image: the bright parts become points)");
            var info = c.Temp("float4", $"vfxPoint(s, {vector}u, {c.In[0]})");
            var local = c.PropBool("Jitter") ? c.Temp("float3", $"{info}.xyz + float3(vfxRandom(s) - 0.5f, vfxRandom(s) - 0.5f, 0.0f) * {info}.w") : $"{info}.xyz";
            return new[] { $"vfxToWorld(s, {local})", local, $"(float)asuint(vfxParam(s, {vector}u).y)" };
        }, "A point in the bright parts of an image (T = 0..1 picks the point; the particle's Random gives each particle its own point). " +
           "The image is Width meters wide on the emitter's XY plane, centered. Jitter fills the pixels",
            new[]
            {
                new NodePropertyDef("Texture", NodePropertyKind.Texture2D, ""),
                new NodePropertyDef("Width", NodePropertyKind.Float, "4"),
                new NodePropertyDef("Threshold", NodePropertyKind.Float, "0.5"),
                new NodePropertyDef("MaxPoints", NodePropertyKind.Float, "16384"),
                new NodePropertyDef("Jitter", NodePropertyKind.Bool, "true"),
            });

        // ---------- 自分の値 ----------
        var typeProp = new NodePropertyDef("Type", NodePropertyKind.Enum, "Float3", new[] { "Float", "Float2", "Float3", "Float4" });
        add("GetAttribute", "Attribute", "Get Attribute", none, new[] { P("Value", F4), P("X", F1), P("XY", F2), P("XYZ", F3) }, c =>
        {
            var name = c.Prop("Name").Trim();
            if (!layoutOf(c).Attributes.TryGetValue(name, out var a) || a.Offset + a.Size > MaxAttributeFloats) { c.Fail($"Attribute '{name}' has no room"); return Array.Empty<string>(); }
            string at(int i) => i < a.Size ? $"IN.Attr[{a.Offset + i}]" : "0.0f";
            var v = c.Temp("float4", $"float4({at(0)}, {at(1)}, {at(2)}, {at(3)})");
            return new[] { v, $"{v}.x", $"{v}.xy", $"{v}.xyz" };
        }, "Reads a value of this particle written by Set Attribute (the value at the start of this stage; 0 until it is set)",
            new[] { new NodePropertyDef("Name", NodePropertyKind.Text, "Target"), typeProp });
        add("SetAttribute", "Attribute", "Set Attribute", new[] { P("Value", D, "0") }, none, c =>
        {
            var name = c.Prop("Name").Trim();
            if (!layoutOf(c).Attributes.TryGetValue(name, out var a) || a.Offset + a.Size > MaxAttributeFloats) { c.Fail($"Attribute '{name}' has no room"); return Array.Empty<string>(); }
            var value = c.Temp("float4", ShaderGraph.Cast(c.In[0], c.Dynamic, 4));
            var size = attributeSize(c.Node);
            for (int i = 0; i < size; i++) c.Line($"s.Attr[{a.Offset + i}] = {value}.{"xyzw"[i]};");
            return Array.Empty<string>();
        }, "Writes a value of this particle (kept until the particle dies). Stage : Initialize (when born) or Update (every frame). Up to 8 floats in all",
            new[] { new NodePropertyDef("Name", NodePropertyKind.Text, "Target"), typeProp, new NodePropertyDef("Stage", NodePropertyKind.Enum, "Initialize", new[] { "Initialize", "Update" }) });

        // ---------- 値 (VisualEffect のパラメーター) ----------
        var nameProp = (string def) => new NodePropertyDef("Name", NodePropertyKind.Text, def);
        add("FloatParameter", "Parameter", "Float Parameter", none, new[] { P("Value", F1) }, c =>
        {
            if (!layoutOf(c).ParamOfNode.TryGetValue(c.Node.Id, out var k)) { c.Fail("No room for this parameter"); return Array.Empty<string>(); }
            return new[] { $"vfxParam(s, {k / 4}u).{"xyzw"[k % 4]}" };
        }, "A number: the Visual Effect's parameter with the same name (SetFloat), or Default",
            new[] { nameProp("Value"), new NodePropertyDef("Default", NodePropertyKind.Float, "1"), new NodePropertyDef("Min", NodePropertyKind.Float, "0"), new NodePropertyDef("Max", NodePropertyKind.Float, "1") }, isParameter: true);
        add("VectorParameter", "Parameter", "Vector3 Parameter", none, new[] { P("Value", F3) }, c =>
        {
            if (!layoutOf(c).ParamOfNode.TryGetValue(c.Node.Id, out var k)) { c.Fail("No room for this parameter"); return Array.Empty<string>(); }
            return new[] { $"vfxParam(s, {k / 4}u).xyz" };
        }, "Three numbers: the Visual Effect's Vector3 parameter with the same name (SetVector), or Default",
            new[] { nameProp("Vector"), new NodePropertyDef("Default", NodePropertyKind.Vector, "(0, 0, 0)") }, isParameter: true);
        add("ColorParameter", "Parameter", "Color Parameter", none, new[] { P("RGBA", F4), P("RGB", F3) }, c =>
        {
            if (!layoutOf(c).ParamOfNode.TryGetValue(c.Node.Id, out var k)) { c.Fail("No room for this parameter"); return Array.Empty<string>(); }
            var v = c.Temp("float4", $"vfxParam(s, {k / 4}u)");
            return new[] { v, $"{v}.rgb" };
        }, "A color (linear): the Visual Effect's Color parameter with the same name (SetColor), or Default (picked in sRGB)",
            new[] { nameProp("Color"), new NodePropertyDef("Default", NodePropertyKind.Color, "(1, 1, 1, 1)") }, isParameter: true);

        // ---------- シェーダーグラフと同じ物 (既定の "@uv" などは粒の位置にする) ----------
        foreach (var def in ShaderGraph.Library.Values)
        {
            if (def.Category is not ("Constant" or "Math" or "Vector" or "Noise" or "Channel")) continue;
            if (def.Type is "Fresnel" or "Noise3D") continue;   // 面 / 3D テクスチャが要る物
            var inputs = def.Inputs.Select(p => p.Default switch
            {
                "@uv" or "@screenuv" => p with { Default = "@posxy" },
                "@worldpos" or "@localpos" => p with { Default = "@position" },
                "@normal" => p with { Default = "(0, 1, 0)" },
                "@view" => p with { Default = "(0, 0, 1)" },
                _ => p,
            }).ToArray();
            list.Add(new NodeDef
            {
                Type = def.Type, Category = def.Category, Title = def.Title, Inputs = inputs, Outputs = def.Outputs, Properties = def.Properties,
                Help = def.Help, IsOutput = false, IsParameter = false, Emit = def.Emit,
            });
        }

        // ---------- 出力 ----------
        static bool set(NodeContext c, int i) => c.Connected[i] || c.Node.Values.ContainsKey(c.Def.Inputs[i].Name);
        add("Initialize", "Output", "Initialize", new[]
            {
                P("Position", F3, "@position"), P("Velocity", F3, "@velocity"), P("Color", F4, "@color"), P("Size", F2, "@size"), P("Life", F1, "@life"), P("Rotation", F1, "@rotation"),
            }, none, c =>
            {
                string[] fields = { "Position", "Velocity", "Color", "Size", "Life", "Rotation" };
                for (int i = 0; i < fields.Length; i++) if (set(c, i)) c.Line($"s.{fields[i]} = {c.In[i]};");
                return Array.Empty<string>();
            }, "When a particle is born (after the emitter's Initialize module). Only connected (or typed) inputs change the particle", isOutput: true);
        add("Update", "Output", "Update", new[]
            {
                P("Velocity", F3, "@velocity"), P("Force", F3, "(0, 0, 0)"), P("Position", F3, "@position"), P("Color", F4, "@color"), P("Size", F2, "@size"), P("Kill", F1, "0"),
            }, none, c =>
            {
                if (set(c, 0)) c.Line($"s.Velocity = {c.In[0]};");
                if (set(c, 1)) c.Line($"s.Velocity += {c.In[1]} * s.DeltaTime;");
                if (set(c, 2)) c.Line($"s.Position = {c.In[2]};");
                if (set(c, 3)) c.Line($"s.Color = {c.In[3]};");
                if (set(c, 4)) c.Line($"s.Size = {c.In[4]};");
                if (set(c, 5)) c.Line($"if ({c.In[5]} > 0.5f) s.Alive = false;");
                return Array.Empty<string>();
            }, "Every frame, before the emitter's Update module (gravity, drag, noise, then position += velocity × time). " +
               "Force is added to the velocity (× time). Kill > 0.5 removes the particle. Only connected (or typed) inputs change the particle", isOutput: true);

        return list.ToDictionary(d => d.Type, StringComparer.Ordinal);
    }
}
