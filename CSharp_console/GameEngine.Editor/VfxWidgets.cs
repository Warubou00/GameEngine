using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v5.2 VX2 : VFX の値の部品 (VFX Editor / Inspector から使う)
//   CurveEditorWidget    : 寿命 0〜1 の曲線 (VfxCurve)。欄の中の小さな絵 (Thumbnail) と、大きな編集 (Edit)
//                          キー (四角) のドラッグ / 何も無い所のダブルクリックで足す / 右クリックで消す / 見本の形 (直線 / ふくらむ / しぼむ / 山)
//   GradientEditorWidget : 寿命 0〜1 の色 (VfxGradient)。帯の下にキー (三角)。選んだキーの色 (線形) と強さ (1 を超えると光る)
//   VfxFields            : VfxFloat (数 / 範囲 / パラメーター) / VfxVector3 / VfxColor の欄 (右の ▼ でパラメーターに結ぶ)
//   VfxShapeGizmo        : 出す形の線 (シーンビュー / プレビュー)
//   カットシーンの曲線エディター (CutsceneEditor.Curves。フレームと接線のある別の曲線) はそのまま (設計では共通にする予定だった)
// ==========================================================================
internal static class CurveEditorWidget
{
    private static string? s_dragId;
    private static int s_dragKey = -1;
    private static (float Min, float Max) s_dragRange;

    /// <summary>欄の中の小さな絵。クリックされたら true</summary>
    public static bool Thumbnail(string id, VfxCurve? curve, Vector2 size)
    {
        var draw = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        var max = min + size;
        draw.AddRectFilled(min, max, ImGui.IsItemHovered() ? 0xFF303030u : 0xFF242424u, 3.0f);
        if (curve == null || curve.Keys.Count == 0)
        {
            draw.AddText(min + new Vector2(6, (size.Y - ImGui.GetTextLineHeight()) * 0.5f), 0xFF808080u, "(none)");
            return clicked;
        }
        var (lo, hi) = rangeOf(curve);
        Vector2 point(float t, float v) => new(min.X + 2 + t * (size.X - 4), max.Y - 2 - (v - lo) / (hi - lo) * (size.Y - 4));
        var prev = point(0, curve.Evaluate(0));
        for (int i = 1; i <= 32; i++)
        {
            var t = i / 32.0f;
            var p = point(t, curve.Evaluate(t));
            draw.AddLine(prev, p, 0xFF50D0F0u, 1.5f);
            prev = p;
        }
        return clicked;
    }

    /// <summary>大きな編集。変えたら true (selected = 選んだキー)</summary>
    public static bool Edit(string id, VfxCurve curve, Vector2 size, ref int selected)
    {
        var changed = false;
        ImGui.PushID(id);
        // 補い方と見本の形
        var mode = (int)curve.Mode;
        ImGui.SetNextItemWidth(110);
        if (ImGui.Combo("##mode", ref mode, "Smooth\0Linear\0Constant\0")) { curve.Mode = (VfxCurveMode)mode; changed = true; }
        foreach (var preset in Presets)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton(preset)) { ApplyPreset(curve, preset); selected = -1; changed = true; }
        }

        var draw = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var max = min + size;
        var dragging = s_dragId == id && s_dragKey >= 0;
        var (lo, hi) = dragging ? s_dragRange : rangeOf(curve);
        float xOf(float t) => min.X + 8 + t * (size.X - 16);
        float yOf(float v) => max.Y - 8 - (v - lo) / (hi - lo) * (size.Y - 16);
        float tAt(float x) => Math.Clamp((x - min.X - 8) / (size.X - 16), 0.0f, 1.0f);
        float vAt(float y) => lo + (max.Y - 8 - y) / (size.Y - 16) * (hi - lo);

        draw.AddRectFilled(min, max, 0xFF202020u, 3.0f);
        for (int i = 0; i <= 4; i++)
        {
            var v = lo + (hi - lo) * i / 4;
            draw.AddLine(new Vector2(min.X, yOf(v)), new Vector2(max.X, yOf(v)), 0xFF2E2E2Eu);
            draw.AddText(new Vector2(min.X + 2, yOf(v) - 14), 0xFF707070u, $"{v:G3}");
            var t = i / 4.0f;
            draw.AddLine(new Vector2(xOf(t), min.Y), new Vector2(xOf(t), max.Y), 0xFF2A2A2Au);
        }
        if (lo < 0 && hi > 0) draw.AddLine(new Vector2(min.X, yOf(0)), new Vector2(max.X, yOf(0)), 0xFF505050u);
        var prev = new Vector2(xOf(0), yOf(curve.Evaluate(0)));
        for (float x = min.X + 8; x <= max.X - 8; x += 2)
        {
            var p = new Vector2(x, yOf(curve.Evaluate(tAt(x))));
            draw.AddLine(prev, p, 0xFF50D0F0u, 1.5f);
            prev = p;
        }
        for (int k = 0; k < curve.Keys.Count; k++)
        {
            var kp = new Vector2(xOf(curve.Keys[k].Time), yOf(curve.Keys[k].Value));
            draw.AddRectFilled(kp - new Vector2(4), kp + new Vector2(4), k == selected ? 0xFF40D0FFu : 0xFFE0E0E0u);
            draw.AddRect(kp - new Vector2(4), kp + new Vector2(4), 0xFF101010u);
        }

        ImGui.InvisibleButton("##area", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var mouse = ImGui.GetIO().MousePos;
        int hit = -1;
        for (int k = curve.Keys.Count - 1; k >= 0 && hit < 0; k--)
            if (MathF.Abs(xOf(curve.Keys[k].Time) - mouse.X) <= 6 && MathF.Abs(yOf(curve.Keys[k].Value) - mouse.Y) <= 6) hit = k;
        if (ImGui.IsItemActivated() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            selected = hit;
            if (hit >= 0) { s_dragId = id; s_dragKey = hit; s_dragRange = (lo, hi); }
        }
        if (ImGui.IsItemActive() && s_dragId == id && s_dragKey >= 0 && s_dragKey < curve.Keys.Count && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1))
        {
            var k = curve.Keys[s_dragKey];
            // 隣のキーを越えない (順はそのまま)。端のキーの時間は 0 / 1 のまま
            var left  = s_dragKey > 0 ? curve.Keys[s_dragKey - 1].Time + 0.001f : 0.0f;
            var right = s_dragKey < curve.Keys.Count - 1 ? curve.Keys[s_dragKey + 1].Time - 0.001f : 1.0f;
            if (s_dragKey == 0) right = left = 0.0f;
            else if (s_dragKey == curve.Keys.Count - 1 && curve.Keys.Count > 1) left = right = 1.0f;
            k.Time  = Math.Clamp(tAt(mouse.X), left, MathF.Max(left, right));
            k.Value = MathF.Round(vAt(mouse.Y), 3);
            curve.Keys[s_dragKey] = k;
            changed = true;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && s_dragId == id) { s_dragId = null; s_dragKey = -1; }
        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && hit < 0)
        {
            var t = tAt(mouse.X);
            curve.Keys.Add(new VfxCurveKey(t, MathF.Round(vAt(mouse.Y), 3)));
            curve.Normalize();
            selected = curve.Keys.FindIndex(k => k.Time == t);
            changed = true;
        }
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && hit >= 0 && curve.Keys.Count > 1)
        {
            curve.Keys.RemoveAt(hit);
            selected = -1;
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Drag a key / double-click to add / right-click to delete");

        // 選んだキーの値
        if (selected >= 0 && selected < curve.Keys.Count)
        {
            var k = curve.Keys[selected];
            ImGui.SetNextItemWidth(110);
            if (ImGui.DragFloat("Time##key", ref k.Time, 0.005f, 0.0f, 1.0f, "%.3f")) { curve.Keys[selected] = k; curve.Normalize(); selected = curve.Keys.FindIndex(x => x.Time == k.Time); changed = true; }
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110);
            if (ImGui.DragFloat("Value##key", ref k.Value, 0.01f)) { curve.Keys[selected] = k; changed = true; }
        }
        ImGui.PopID();
        return changed;
    }

    public static readonly string[] Presets = { "Linear", "Grow", "Shrink", "Hill" };

    /// <summary>見本の形 (Linear 0→1 / Grow 0→1 ゆっくり / Shrink 1→0 / Hill 0→1→0)</summary>
    public static void ApplyPreset(VfxCurve curve, string preset)
    {
        curve.Keys.Clear();
        switch (preset)
        {
            case "Grow":   curve.Mode = VfxCurveMode.Smooth; curve.Keys.AddRange(new[] { new VfxCurveKey(0, 0.2f), new VfxCurveKey(0.3f, 0.8f), new VfxCurveKey(1, 1) }); break;
            case "Shrink": curve.Mode = VfxCurveMode.Smooth; curve.Keys.AddRange(new[] { new VfxCurveKey(0, 1), new VfxCurveKey(0.7f, 0.6f), new VfxCurveKey(1, 0) }); break;
            case "Hill":   curve.Mode = VfxCurveMode.Smooth; curve.Keys.AddRange(new[] { new VfxCurveKey(0, 0), new VfxCurveKey(0.5f, 1), new VfxCurveKey(1, 0) }); break;
            default:       curve.Mode = VfxCurveMode.Linear; curve.Keys.AddRange(new[] { new VfxCurveKey(0, 0), new VfxCurveKey(1, 1) }); break;
        }
    }

    private static (float, float) rangeOf(VfxCurve curve)
    {
        float lo = 0.0f, hi = 1.0f;
        foreach (var k in curve.Keys) { lo = MathF.Min(lo, k.Value); hi = MathF.Max(hi, k.Value); }
        for (int i = 0; i <= 16; i++) { var v = curve.Evaluate(i / 16.0f); lo = MathF.Min(lo, v); hi = MathF.Max(hi, v); }
        var pad = (hi - lo) * 0.08f;
        return (lo - pad, hi + pad);
    }
}

internal static class GradientEditorWidget
{
    private static string? s_dragId;
    private static int s_dragKey = -1;

    /// <summary>欄の中の帯。クリックされたら true</summary>
    public static bool Thumbnail(string id, VfxGradient? gradient, Vector2 size)
    {
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, size);
        drawBar(ImGui.GetWindowDrawList(), gradient, min, min + size);
        if (ImGui.IsItemHovered()) ImGui.GetWindowDrawList().AddRect(min, min + size, 0xFFA0A0A0u, 2.0f);
        return clicked;
    }

    /// <summary>大きな編集。変えたら true</summary>
    public static bool Edit(string id, VfxGradient gradient, float width, ref int selected)
    {
        var changed = false;
        ImGui.PushID(id);
        var draw = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var barHeight = 26.0f;
        var markerHeight = 14.0f;
        var size = new Vector2(width, barHeight + markerHeight);
        float xOf(float t) => min.X + 6 + t * (width - 12);
        float tAt(float x) => Math.Clamp((x - min.X - 6) / (width - 12), 0.0f, 1.0f);
        drawBar(draw, gradient, new Vector2(min.X + 6, min.Y), new Vector2(min.X + width - 6, min.Y + barHeight));
        for (int k = 0; k < gradient.Keys.Count; k++)
        {
            var x = xOf(gradient.Keys[k].Time);
            var top = min.Y + barHeight + 1;
            var c = gradient.Keys[k].Color;
            var fill = ImGui.ColorConvertFloat4ToU32(new Vector4(Vector3.Clamp(new Vector3(c.X, c.Y, c.Z), Vector3.Zero, Vector3.One), 1.0f));
            draw.AddTriangleFilled(new Vector2(x, top), new Vector2(x - 6, top + markerHeight - 2), new Vector2(x + 6, top + markerHeight - 2), fill);
            draw.AddTriangle(new Vector2(x, top), new Vector2(x - 6, top + markerHeight - 2), new Vector2(x + 6, top + markerHeight - 2), k == selected ? 0xFF40D0FFu : 0xFF101010u, 2.0f);
        }
        ImGui.InvisibleButton("##bar", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var mouse = ImGui.GetIO().MousePos;
        int hit = -1;
        for (int k = gradient.Keys.Count - 1; k >= 0 && hit < 0; k--)
            if (MathF.Abs(xOf(gradient.Keys[k].Time) - mouse.X) <= 7 && mouse.Y >= min.Y + barHeight - 2) hit = k;
        if (ImGui.IsItemActivated() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            selected = hit;
            if (hit >= 0) { s_dragId = id; s_dragKey = hit; }
        }
        if (ImGui.IsItemActive() && s_dragId == id && s_dragKey >= 0 && s_dragKey < gradient.Keys.Count && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1))
        {
            var k = gradient.Keys[s_dragKey];
            var left  = s_dragKey > 0 ? gradient.Keys[s_dragKey - 1].Time + 0.001f : 0.0f;
            var right = s_dragKey < gradient.Keys.Count - 1 ? gradient.Keys[s_dragKey + 1].Time - 0.001f : 1.0f;
            k.Time = Math.Clamp(tAt(mouse.X), left, MathF.Max(left, right));
            gradient.Keys[s_dragKey] = k;
            changed = true;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && s_dragId == id) { s_dragId = null; s_dragKey = -1; }
        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && hit < 0)
        {
            var t = tAt(mouse.X);
            gradient.Keys.Add(new VfxGradientKey(t, gradient.Evaluate(t)));
            gradient.Normalize();
            selected = gradient.Keys.FindIndex(k => k.Time == t);
            changed = true;
        }
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && hit >= 0 && gradient.Keys.Count > 1)
        {
            gradient.Keys.RemoveAt(hit);
            selected = -1;
            changed = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Click a key to edit / drag it / double-click the bar to add / right-click to delete");

        if (selected >= 0 && selected < gradient.Keys.Count)
        {
            var k = gradient.Keys[selected];
            if (ColorWithIntensity("Color##key", ref k.Color)) { gradient.Keys[selected] = k; changed = true; }
            ImGui.SetNextItemWidth(110);
            if (ImGui.DragFloat("Time##key", ref k.Time, 0.005f, 0.0f, 1.0f, "%.3f")) { gradient.Keys[selected] = k; gradient.Normalize(); selected = gradient.Keys.FindIndex(x => x.Time == k.Time); changed = true; }
        }
        ImGui.PopID();
        return changed;
    }

    /// <summary>色 (0〜1 の色と、1 を超える強さに分けて見せる。HDR)</summary>
    public static bool ColorWithIntensity(string label, ref Vector4 color)
    {
        var intensity = MathF.Max(1.0f, MathF.Max(color.X, MathF.Max(color.Y, color.Z)));
        var baseColor = new Vector4(color.X / intensity, color.Y / intensity, color.Z / intensity, color.W);
        var changed = false;
        ImGui.SetNextItemWidth(200);
        if (ImGui.ColorEdit4(label, ref baseColor, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.AlphaBar)) changed = true;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(70);
        if (ImGui.DragFloat($"Intensity##{label}", ref intensity, 0.02f, 1.0f, 64.0f, "x%.2f")) changed = true;
        if (changed) color = new Vector4(baseColor.X * intensity, baseColor.Y * intensity, baseColor.Z * intensity, baseColor.W);
        return changed;
    }

    private static void drawBar(ImDrawListPtr draw, VfxGradient? gradient, Vector2 min, Vector2 max)
    {
        // 市松 (α が分かるように)
        var cell = 6.0f;
        for (float y = min.Y; y < max.Y; y += cell)
            for (float x = min.X; x < max.X; x += cell)
            {
                var dark = ((int)((x - min.X) / cell) + (int)((y - min.Y) / cell)) % 2 == 0;
                draw.AddRectFilled(new Vector2(x, y), Vector2.Min(new Vector2(x + cell, y + cell), max), dark ? 0xFF505050u : 0xFF808080u);
            }
        if (gradient == null || gradient.Keys.Count == 0) { draw.AddText(min + new Vector2(6, 2), 0xFFFFFFFFu, "(white)"); return; }
        var steps = 48;
        for (int i = 0; i < steps; i++)
        {
            var c = gradient.Evaluate((i + 0.5f) / steps);
            var rgb = Vector3.Clamp(new Vector3(c.X, c.Y, c.Z), Vector3.Zero, Vector3.One);
            var color = ImGui.ColorConvertFloat4ToU32(new Vector4(rgb, Math.Clamp(c.W, 0.0f, 1.0f)));
            var x0 = min.X + (max.X - min.X) * i / steps;
            var x1 = min.X + (max.X - min.X) * (i + 1) / steps;
            draw.AddRectFilled(new Vector2(x0, min.Y), new Vector2(x1 + 0.5f, max.Y), color);
        }
    }
}

internal static class VfxFields
{
    /// <summary>VfxFloat : Constant / Random [min, max] / Param (パラメーター × [min, max])</summary>
    public static bool Float(string label, ref VfxFloat value, VisualEffectAsset asset, float speed = 0.05f, float min = float.MinValue)
    {
        var changed = false;
        ImGui.PushID(label);
        var mode = value.Param != null ? 2 : value.Min == value.Max ? 0 : 1;
        ImGui.SetNextItemWidth(220);
        if (mode == 0)
        {
            var v = value.Min;
            if (ImGui.DragFloat("##v", ref v, speed, min, float.MaxValue, "%.3f")) { value = new VfxFloat(v); changed = true; }
        }
        else if (mode == 1)
        {
            var v = new Vector2(value.Min, value.Max);
            if (ImGui.DragFloat2("##v", ref v, speed, min, float.MaxValue, "%.3f")) { value = new VfxFloat(v.X, MathF.Max(v.X, v.Y)); changed = true; }
        }
        else
        {
            var v = new Vector2(value.Min, value.Max);
            if (ImGui.DragFloat2("##v", ref v, speed, float.MinValue, float.MaxValue, "x%.3f")) { value = VfxFloat.FromParam(value.Param!, v.X, v.Y); changed = true; }
        }
        ImGui.SameLine();
        var modeLabel = mode switch { 0 => "Constant", 1 => "Random", _ => $"{{{value.Param}}}" };
        if (ImGui.Button($"{modeLabel} ▼")) ImGui.OpenPopup("##mode");
        if (ImGui.BeginPopup("##mode"))
        {
            if (ImGui.MenuItem("Constant", "", mode == 0)) { value = new VfxFloat(value.Param != null ? 1.0f : value.Min); changed = true; }
            if (ImGui.MenuItem("Random (min, max)", "", mode == 1)) { value = new VfxFloat(value.Param != null ? 0.0f : value.Min, value.Param != null ? 1.0f : MathF.Max(value.Max, value.Min + 1.0f)); changed = true; }
            var floats = asset.Parameters.Where(p => p.Type == VfxParameterType.Float && p.Name.Length > 0).ToList();
            if (floats.Count > 0) ImGui.Separator();
            foreach (var p in floats)
                if (ImGui.MenuItem($"Param : {p.Name}  (value × min..max)", "", value.Param == p.Name)) { value = VfxFloat.FromParam(p.Name, 1.0f, 1.0f); changed = true; }
            if (floats.Count == 0) ImGui.TextDisabled("(add a Float parameter to bind one)");
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        ImGui.TextUnformatted(label);
        ImGui.PopID();
        return changed;
    }

    public static bool Vector3(string label, ref VfxVector3 value, VisualEffectAsset asset, float speed = 0.05f)
    {
        var changed = false;
        ImGui.PushID(label);
        var v = value.Value;
        ImGui.SetNextItemWidth(220);
        if (value.Param == null)
        {
            if (ImGui.DragFloat3("##v", ref v, speed)) { value = new VfxVector3(v) { Param = null }; changed = true; }
        }
        else ImGui.TextDisabled($"{{{value.Param}}}");
        ImGui.SameLine();
        changed |= bindMenu(ref value.Param, asset, VfxParameterType.Vector3);
        ImGui.SameLine();
        ImGui.TextUnformatted(label);
        ImGui.PopID();
        return changed;
    }

    public static bool Color(string label, ref VfxColor value, VisualEffectAsset asset)
    {
        var changed = false;
        ImGui.PushID(label);
        if (value.Param == null)
        {
            var c = value.Value;
            if (GradientEditorWidget.ColorWithIntensity("##c", ref c)) { value = new VfxColor(c); changed = true; }
        }
        else { ImGui.SetNextItemWidth(220); ImGui.TextDisabled($"{{{value.Param}}}"); }
        ImGui.SameLine();
        changed |= bindMenu(ref value.Param, asset, VfxParameterType.Color);
        ImGui.SameLine();
        ImGui.TextUnformatted(label);
        ImGui.PopID();
        return changed;
    }

    private static bool bindMenu(ref string? param, VisualEffectAsset asset, VfxParameterType type)
    {
        var changed = false;
        if (ImGui.Button("▼")) ImGui.OpenPopup("##bind");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Bind to a parameter");
        if (ImGui.BeginPopup("##bind"))
        {
            if (ImGui.MenuItem("Value", "", param == null)) { param = null; changed = true; }
            foreach (var p in asset.Parameters.Where(p => p.Type == type && p.Name.Length > 0))
                if (ImGui.MenuItem($"Param : {p.Name}", "", param == p.Name)) { param = p.Name; changed = true; }
            ImGui.EndPopup();
        }
        return changed;
    }
}

/// <summary>出す形の線 (シーンビュー : DebugDraw.Line / プレビュー : PreviewScene.Line)</summary>
internal static class VfxShapeGizmo
{
    public static void Draw(VfxInitialize init, Vector3 position, Quaternion rotation, uint color, Action<Vector3, Vector3, uint> line)
    {
        Vector3 at(Vector3 local) => position + System.Numerics.Vector3.Transform(local, rotation);
        void circle(float radius, float y, int segments = 32)
        {
            var prev = at(new Vector3(radius, y, 0));
            for (int i = 1; i <= segments; i++)
            {
                var a = i * MathF.Tau / segments;
                var p = at(new Vector3(MathF.Cos(a) * radius, y, MathF.Sin(a) * radius));
                line(prev, p, color);
                prev = p;
            }
        }
        void ring(float radius, Func<float, Vector3> point, int segments = 32)
        {
            var prev = at(point(0) * radius);
            for (int i = 1; i <= segments; i++) { var p = at(point(i * MathF.Tau / segments) * radius); line(prev, p, color); prev = p; }
        }
        var r = MathF.Max(0.0f, init.Radius);
        switch (init.Shape)
        {
            case VfxShape.Sphere:
            case VfxShape.Shell:
                ring(r, a => new Vector3(MathF.Cos(a), 0, MathF.Sin(a)));
                ring(r, a => new Vector3(MathF.Cos(a), MathF.Sin(a), 0));
                ring(r, a => new Vector3(0, MathF.Cos(a), MathF.Sin(a)));
                break;
            case VfxShape.Box:
            {
                var h = init.BoxSize;
                Vector3 c(int i) => new((i & 1) != 0 ? h.X : -h.X, (i & 2) != 0 ? h.Y : -h.Y, (i & 4) != 0 ? h.Z : -h.Z);
                for (int i = 0; i < 8; i++)
                    for (int b = 1; b < 8; b <<= 1)
                        if ((i & b) == 0) line(at(c(i)), at(c(i | b)), color);
                break;
            }
            case VfxShape.Disc:
            case VfxShape.Ring:
                circle(r, 0);
                if (init.Shape == VfxShape.Ring && init.Thickness > 0) circle(r * (1 - Math.Clamp(init.Thickness, 0, 1)), 0);
                break;
            case VfxShape.Cone:
            {
                circle(r, 0);
                var top = r + MathF.Tan(Math.Clamp(init.Angle, 0, 89) * MathF.PI / 180.0f) * 1.0f;
                circle(top, 1.0f);
                for (int i = 0; i < 4; i++)
                {
                    var a = i * MathF.PI * 0.5f;
                    line(at(new Vector3(MathF.Cos(a) * r, 0, MathF.Sin(a) * r)), at(new Vector3(MathF.Cos(a) * top, 1.0f, MathF.Sin(a) * top)), color);
                }
                break;
            }
            case VfxShape.Line:
                line(at(new Vector3(-init.Length * 0.5f, 0, 0)), at(new Vector3(init.Length * 0.5f, 0, 0)), color);
                break;
            case VfxShape.Beam:
            {
                // v5.3 VX3 : ビーム : 始まり → 終わり (World なら終わりはワールドの位置。パラメーターに結んだ時は既定値)
                var end = init.BeamSpace == VfxBeamSpace.World ? init.BeamEnd.Value : at(init.BeamEnd.Value);
                line(position, end, color);
                var s = 0.05f;
                line(end - new Vector3(s, 0, 0), end + new Vector3(s, 0, 0), color);
                line(end - new Vector3(0, s, 0), end + new Vector3(0, s, 0), color);
                return;
            }
            default:
            {
                var s = 0.1f;
                line(at(new Vector3(-s, 0, 0)), at(new Vector3(s, 0, 0)), color);
                line(at(new Vector3(0, -s, 0)), at(new Vector3(0, s, 0)), color);
                line(at(new Vector3(0, 0, -s)), at(new Vector3(0, 0, s)), color);
                break;
            }
        }
        // 出す向き
        if (init.Shape != VfxShape.Cone && init.VelocityMode == VfxVelocityMode.Direction)
        {
            var dir = System.Numerics.Vector3.Transform(init.Direction, rotation);
            if (dir.LengthSquared() > 1e-8f) line(position, position + System.Numerics.Vector3.Normalize(dir) * MathF.Max(0.3f, r + 0.3f), color);
        }
    }
}
