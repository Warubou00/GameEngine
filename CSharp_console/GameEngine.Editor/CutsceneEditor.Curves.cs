using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// 曲線エディター (v3.4 CS4)。道具の「Curves」で、タイムラインの下に選んだトラックの曲線を出す
//   横はタイムラインと同じ (フレーム)。縦は見えている曲線の値に合わせる
//   左 : 曲線の一覧 (チェックで出す / 隠す)。右 : 曲線とキー (四角)。選んだ Cubic のキーは接線のつまみ (丸) を出す
//   キーをドラッグ = フレーム (整数) と値を動かす (Shift : 値だけ) / つまみをドラッグ = 接線 (Alt で入る側と出る側を別々に)。Auto / Linear のキーは Cubic になる
//   右クリック : 補い方 / 消す。ダブルクリック (何も無い所) : 一番上の見える曲線に、その所のキーを足す
// ==========================================================================
public sealed partial class CutsceneEditor
{
    /// <summary>タイムラインの下に曲線エディターを出す</summary>
    public bool ShowCurves;
    private const float CurvesHeight = 230f;
    private readonly HashSet<string> _hiddenCurves = new();
    private int _curveChannel = -1, _curveKey = -1;
    private enum CurveDrag { None, Key, InHandle, OutHandle }
    private CurveDrag _curveDrag;
    private (float Min, float Max) _curveRange = (0, 1);

    private static readonly uint[] ChannelColors = { 0xFF5050F0u, 0xFF50D050u, 0xFFF08040u, 0xFFE0E0E0u };

    /// <summary>曲線の名前 (トラックの中の番号)</summary>
    public static string ChannelName(CutsceneTrack track, int channel) => track switch
    {
        CutsceneTransformTrack => $"{(channel / 3) switch { 0 => "Position", 1 => "Rotation", _ => "Scale" }} {"XYZ"[channel % 3]}",
        CutscenePropertyTrack p => p.Channels.Length == 1 ? p.Field : $"{p.Field} {"XYZW"[channel]}",
        CutsceneFadeTrack => $"Color {"RGBA"[channel]}",
        _ => channel.ToString(),
    };

    private void drawCurves(float x, float left, float width, float y, float height)
    {
        var track = SelectedTrackObject;
        var curves = CurvesOf(track);
        var draw = ImGui.GetWindowDrawList();
        var min = new Vector2(left, y);
        var max = new Vector2(left + width, y + height);
        draw.AddRectFilled(new Vector2(x, y), max, 0xFF1C1C1Cu);
        ImGui.SetCursorScreenPos(new Vector2(x + 4, y + 4));
        if (track == null || curves.Length == 0)
        {
            ImGui.TextDisabled("Select a Transform / Property / Fade track (or one of its keys) to edit its curves.");
            return;
        }
        // 左 : 曲線の一覧
        ImGui.BeginChild("##curveList", new Vector2(TreeWidth - 8, height - 8));
        ImGui.TextDisabled(track.Name);
        for (int c = 0; c < curves.Length; c++)
        {
            var name = ChannelName(track, c);
            var key = $"{track.GetHashCode()}:{c}";
            var shown = !_hiddenCurves.Contains(key);
            var color = ImGui.ColorConvertU32ToFloat4(channelColor(track, c));
            ImGui.PushStyleColor(ImGuiCol.Text, curves[c].IsEmpty ? new Vector4(0.5f, 0.5f, 0.5f, 1) : color);
            if (ImGui.Checkbox($"{name} ({curves[c].Count})##c{c}", ref shown)) { if (shown) _hiddenCurves.Remove(key); else _hiddenCurves.Add(key); }
            ImGui.PopStyleColor();
        }
        ImGui.EndChild();

        // 縦の範囲 : 見える曲線のキーの値 (と曲線の山) に合わせる
        float lo = float.MaxValue, hi = float.MinValue;
        for (int c = 0; c < curves.Length; c++)
        {
            if (!visible(track, c) || curves[c].IsEmpty) continue;
            foreach (var k in curves[c].Keys) { lo = MathF.Min(lo, k.Value); hi = MathF.Max(hi, k.Value); }
            for (float f = _viewStart; f < _viewStart + width / _pixelsPerFrame; f += 4 / _pixelsPerFrame)
            {
                var v = curves[c].Evaluate(f);
                lo = MathF.Min(lo, v); hi = MathF.Max(hi, v);
            }
        }
        if (lo > hi) { lo = 0; hi = 1; }
        if (hi - lo < 0.001f) { lo -= 0.5f; hi += 0.5f; }
        var pad = (hi - lo) * 0.12f;
        // ドラッグ中は範囲を変えない (つかんだ物が逃げないように)
        if (_curveDrag == CurveDrag.None) _curveRange = (lo - pad, hi + pad);
        var (rangeMin, rangeMax) = _curveRange;
        float yOf(float value) => max.Y - 6 - (value - rangeMin) / (rangeMax - rangeMin) * (height - 12);
        float valueAt(float py) => rangeMin + (max.Y - 6 - py) / (height - 12) * (rangeMax - rangeMin);

        draw.PushClipRect(min, max, true);
        draw.AddRectFilled(min, max, 0xFF202020u);
        // 横の線 (値の目盛り) と 0 の線
        for (int i = 0; i <= 4; i++)
        {
            var v = rangeMin + (rangeMax - rangeMin) * i / 4;
            var py = yOf(v);
            draw.AddLine(new Vector2(left, py), new Vector2(max.X, py), 0xFF2E2E2Eu);
            draw.AddText(new Vector2(left + 2, py - 14), 0xFF707070u, $"{v:G4}");
        }
        if (rangeMin < 0 && rangeMax > 0) draw.AddLine(new Vector2(left, yOf(0)), new Vector2(max.X, yOf(0)), 0xFF505050u);
        var px = xOf(Frame, left);
        draw.AddLine(new Vector2(px, y), new Vector2(px, max.Y), 0xFF3080FFu, 1.5f);

        // 曲線 (1 ピクセルごと) とキー
        for (int c = 0; c < curves.Length; c++)
        {
            if (!visible(track, c) || curves[c].IsEmpty) continue;
            var color = channelColor(track, c);
            int cursor = -1;
            var prevPoint = Vector2.Zero;
            for (float sx = left; sx <= max.X; sx += 2)
            {
                var point = new Vector2(sx, yOf(curves[c].Evaluate(frameAt(sx, left), ref cursor)));
                if (sx > left) draw.AddLine(prevPoint, point, color, 1.5f);
                prevPoint = point;
            }
            var keys = curves[c].Keys;
            for (int k = 0; k < keys.Length; k++)
            {
                var kp = new Vector2(xOf(keys[k].Frame, left), yOf(keys[k].Value));
                var selected = _curveChannel == c && _curveKey == k;
                draw.AddRectFilled(kp - new Vector2(4), kp + new Vector2(4), selected ? 0xFF40D0FFu : color);
                draw.AddRect(kp - new Vector2(4), kp + new Vector2(4), 0xFF101010u);
                if (selected && keys[k].Interpolation == CutsceneInterpolation.Cubic)
                {
                    var (inPoint, outPoint) = handles(keys[k], kp, yOf);
                    draw.AddLine(kp, inPoint, 0xFFA0A0A0u);
                    draw.AddLine(kp, outPoint, 0xFFA0A0A0u);
                    draw.AddCircleFilled(inPoint, 4, 0xFFC0C0C0u);
                    draw.AddCircleFilled(outPoint, 4, 0xFFC0C0C0u);
                }
            }
        }
        draw.PopClipRect();

        // 操作
        ImGui.SetCursorScreenPos(min);
        ImGui.InvisibleButton("##curves", max - min, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        if (ImGui.IsItemActivated() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            _curveDrag = CurveDrag.None;
            // 選んだキーの接線のつまみ → キー
            if (_curveChannel >= 0 && _curveChannel < curves.Length && _curveKey >= 0 && _curveKey < curves[_curveChannel].Count)
            {
                var k = curves[_curveChannel][_curveKey];
                if (k.Interpolation == CutsceneInterpolation.Cubic)
                {
                    var (inPoint, outPoint) = handles(k, new Vector2(xOf(k.Frame, left), yOf(k.Value)), yOf);
                    if (Vector2.Distance(mouse, inPoint) <= 6) _curveDrag = CurveDrag.InHandle;
                    else if (Vector2.Distance(mouse, outPoint) <= 6) _curveDrag = CurveDrag.OutHandle;
                }
            }
            if (_curveDrag == CurveDrag.None)
            {
                var hit = hitKey(track, curves, mouse, left, yOf);
                if (hit is { } h) { _curveChannel = h.Channel; _curveKey = h.Key; _curveDrag = CurveDrag.Key; Select(SelectionKind.Key, SelectedBinding, SelectedTrack, curves[h.Channel][h.Key].Frame); }
                else { _curveChannel = _curveKey = -1; Frame = Math.Clamp(MathF.Round(frameAt(mouse.X, left)), 0, Asset!.Length); Playing = false; }
            }
        }
        if (ImGui.IsItemActive() && _curveDrag != CurveDrag.None && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1) &&
            _curveChannel >= 0 && _curveChannel < curves.Length && _curveKey >= 0 && _curveKey < curves[_curveChannel].Count)
        {
            var curve = curves[_curveChannel];
            var k = curve[_curveKey];
            switch (_curveDrag)
            {
            case CurveDrag.Key:
            {
                var newFrame = io.KeyShift ? k.Frame : (int)MathF.Round(frameAt(mouse.X, left));
                var keys = curve.Keys;
                bool taken = false;
                for (int i = 0; i < keys.Length; i++) if (i != _curveKey && keys[i].Frame == newFrame) taken = true;
                if (taken) newFrame = k.Frame;
                k.Value = valueAt(mouse.Y);
                k.Frame = newFrame;
                curve.SetKey(_curveKey, k);
                _curveKey = indexOfFrame(curve, newFrame);
                if (Selection == SelectionKind.Key) SelectedFrame = newFrame;
                Changed();
                break;
            }
            case CurveDrag.InHandle:
            case CurveDrag.OutHandle:
            {
                var df = frameAt(mouse.X, left) - k.Frame;
                if (_curveDrag == CurveDrag.InHandle) df = MathF.Min(df, -0.01f); else df = MathF.Max(df, 0.01f);
                var slope = (valueAt(mouse.Y) - k.Value) / df;
                k.Interpolation = CutsceneInterpolation.Cubic;
                if (_curveDrag == CurveDrag.OutHandle) { k.OutTangent = slope; if (!io.KeyAlt) k.InTangent = slope; }
                else { k.InTangent = slope; if (!io.KeyAlt) k.OutTangent = slope; }
                curve.SetKey(_curveKey, k);
                Changed();
                break;
            }
            }
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _curveDrag = CurveDrag.None;
        // ダブルクリック : キーを足す
        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && hitKey(track, curves, mouse, left, yOf) == null)
        {
            var channel = Enumerable.Range(0, curves.Length).FirstOrDefault(c => visible(track, c), -1);
            if (channel >= 0)
            {
                var f = (int)MathF.Round(frameAt(mouse.X, left));
                curves[channel].AddKey(f, valueAt(mouse.Y));
                _curveChannel = channel;
                _curveKey = indexOfFrame(curves[channel], f);
                Changed();
                Commit();
            }
        }
        // 右クリック : 補い方 / 消す
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && hitKey(track, curves, mouse, left, yOf) is { } rh)
        {
            _curveChannel = rh.Channel;
            _curveKey = rh.Key;
            ImGui.OpenPopup("##curveKey");
        }
        if (ImGui.BeginPopup("##curveKey"))
        {
            if (_curveChannel >= 0 && _curveChannel < curves.Length && _curveKey >= 0 && _curveKey < curves[_curveChannel].Count)
            {
                var curve = curves[_curveChannel];
                var k = curve[_curveKey];
                ImGui.TextDisabled($"{ChannelName(track, _curveChannel)} : frame {k.Frame}, {k.Value:G5}");
                foreach (var mode in Enum.GetValues<CutsceneInterpolation>())
                    if (ImGui.MenuItem(mode.ToString(), "", k.Interpolation == mode)) { k.Interpolation = mode; curve.SetKey(_curveKey, k); Changed(); Commit(); }
                if (ImGui.MenuItem("Flat tangents")) { k.Interpolation = CutsceneInterpolation.Cubic; k.InTangent = k.OutTangent = 0; curve.SetKey(_curveKey, k); Changed(); Commit(); }
                if (ImGui.MenuItem("Delete key")) { curve.RemoveKey(k.Frame); _curveKey = -1; Changed(); Commit(); }
            }
            ImGui.EndPopup();
        }
    }

    private bool visible(CutsceneTrack track, int channel) => !_hiddenCurves.Contains($"{track.GetHashCode()}:{channel}");

    private static uint channelColor(CutsceneTrack track, int channel) =>
        track is CutsceneTransformTrack ? ChannelColors[channel % 3] : ChannelColors[Math.Min(channel, 3)];

    // 接線のつまみの位置 (画面で 40 ピクセルの所)
    private (Vector2 In, Vector2 Out) handles(CutsceneCurveKey k, Vector2 kp, Func<float, float> yOf)
    {
        var d = 40f / _pixelsPerFrame;
        var inPoint = new Vector2(kp.X - 40f, yOf(k.Value - k.InTangent * d));
        var outPoint = new Vector2(kp.X + 40f, yOf(k.Value + k.OutTangent * d));
        return (inPoint, outPoint);
    }

    private (int Channel, int Key)? hitKey(CutsceneTrack track, CutsceneCurve[] curves, Vector2 mouse, float left, Func<float, float> yOf)
    {
        for (int c = curves.Length - 1; c >= 0; c--)
        {
            if (!visible(track, c)) continue;
            var keys = curves[c].Keys;
            for (int k = 0; k < keys.Length; k++)
                if (MathF.Abs(xOf(keys[k].Frame, left) - mouse.X) <= 6 && MathF.Abs(yOf(keys[k].Value) - mouse.Y) <= 6) return (c, k);
        }
        return null;
    }

    private static int indexOfFrame(CutsceneCurve c, int frame)
    {
        var keys = c.Keys;
        for (int i = 0; i < keys.Length; i++) if (keys[i].Frame == frame) return i;
        return -1;
    }

    /// <summary>確認用 : 曲線のキーを、値を変えて動かす (曲線エディターのドラッグと同じ道)</summary>
    public void SetCurveKey(int binding, int track, int channel, int keyIndex, int frame, float value)
    {
        var curves = CurvesOf(TrackAt(binding, track));
        if (channel < 0 || channel >= curves.Length || keyIndex < 0 || keyIndex >= curves[channel].Count) return;
        var k = curves[channel][keyIndex];
        k.Frame = frame;
        k.Value = value;
        curves[channel].SetKey(keyIndex, k);
        Changed();
    }

    /// <summary>確認用 : 接線を決める (Cubic になる)</summary>
    public void SetCurveTangents(int binding, int track, int channel, int keyIndex, float inTangent, float outTangent)
    {
        var curves = CurvesOf(TrackAt(binding, track));
        if (channel < 0 || channel >= curves.Length || keyIndex < 0 || keyIndex >= curves[channel].Count) return;
        var k = curves[channel][keyIndex];
        k.Interpolation = CutsceneInterpolation.Cubic;
        k.InTangent = inTangent;
        k.OutTangent = outTangent;
        curves[channel].SetKey(keyIndex, k);
        Changed();
    }
}
