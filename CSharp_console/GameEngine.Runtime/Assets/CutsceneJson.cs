using System.Text.Json;

namespace GameEngine;

// ==========================================================================
// カットシーンの JSON (v3.1 CS1。.cutscene.json = 編集用の形。git で差分が見えるように 1 キー = 1 行の配列)
//   {
//     "format": "GameEngineCutscene", "version": 1, "frameRate": 30, "length": 300, "wrap": "Once",
//     "bindings": [ { "name": "Hero", "kind": "Scene", "object": "<guid>", "objectName": "Hero",
//                     "tracks": [ { "type": "Transform", "name": "Transform", "position": [曲線, 曲線, 曲線], "rotation": [...], "scale": [...] } ] } ],
//     "tracks": [ { "type": "CameraCut", "sections": [ { "start": 0, "end": 90, "camera": "Cam A" } ] } ]
//   }
//   曲線 = null (空) か キーの配列。キー = [フレーム, 値] (Auto) / [フレーム, 値, "C" | "L" | "A"] / [フレーム, 値, "B", 入る接線, 出る接線] (Cubic)
//   ゲームのコードからも使える : cutscene.ToJson() / Cutscene.FromJson(json)
// ==========================================================================
public sealed partial class Cutscene
{
    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>JSON から作る (パス無し)。形が違えば InvalidDataException</summary>
    public static Cutscene FromJson(string json, string path = "")
    {
        var cutscene = new Cutscene(path);
        cutscene.SetJson(json);
        return cutscene;
    }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("format", Format);
            w.WriteNumber("version", FormatVersion);
            w.WriteNumber("frameRate", FrameRate);
            w.WriteNumber("length", Length);
            w.WriteString("wrap", Wrap.ToString());
            w.WriteStartArray("bindings");
            foreach (var b in Bindings)
            {
                w.WriteStartObject();
                w.WriteString("name", b.Name);
                w.WriteString("kind", b.Kind.ToString());
                if (b.SceneObject != Guid.Empty) w.WriteString("object", b.SceneObject.ToString());
                if (!string.IsNullOrEmpty(b.ObjectName)) w.WriteString("objectName", b.ObjectName);
                if (!string.IsNullOrEmpty(b.Prefab)) w.WriteString("prefab", b.Prefab);   // v3.4 : Spawn
                writeTracks(w, b.Tracks);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            writeTracks(w, Tracks);
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void writeTracks(Utf8JsonWriter w, List<CutsceneTrack> tracks)
    {
        w.WriteStartArray("tracks");
        foreach (var t in tracks)
        {
            w.WriteStartObject();
            w.WriteString("type", t.Kind.ToString());
            w.WriteString("name", t.Name);
            if (t.Muted) w.WriteBoolean("muted", true);
            switch (t)
            {
            case CutsceneTransformTrack tt:
                writeCurves(w, "position", tt.Position);
                writeCurves(w, "rotation", tt.Rotation);
                writeCurves(w, "scale", tt.Scale);
                break;
            case CutscenePropertyTrack pt:
                w.WriteString("component", pt.Component);
                w.WriteString("field", pt.Field);
                w.WriteString("valueType", pt.ValueType.ToString());
                writeCurves(w, "channels", pt.Channels);
                break;
            case CutsceneActivationTrack at:
                w.WriteStartArray("sections");
                foreach (var s in at.Sections) { w.WriteStartArray(); w.WriteNumberValue(s.Start); w.WriteNumberValue(s.End); w.WriteEndArray(); }
                w.WriteEndArray();
                break;
            case CutsceneEventTrack et:
                w.WriteStartArray("keys");
                foreach (var k in et.Keys)
                {
                    w.WriteStartObject();
                    w.WriteNumber("frame", k.Frame);
                    w.WriteString("name", k.Name);
                    if (!string.IsNullOrEmpty(k.Argument)) w.WriteString("argument", k.Argument);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            case CutsceneAnimationTrack an:
                w.WriteStartArray("sections");
                foreach (var s in an.Sections)
                {
                    w.WriteStartObject();
                    w.WriteNumber("start", s.Start); w.WriteNumber("end", s.End);
                    w.WriteString("clip", s.Clip);
                    if (s.ClipStart != 0) w.WriteNumber("clipStart", s.ClipStart);
                    if (s.Speed != 1) w.WriteNumber("speed", s.Speed);
                    if (!s.Loop) w.WriteBoolean("loop", false);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            case CutsceneAudioTrack au:
                w.WriteStartArray("sections");
                foreach (var s in au.Sections)
                {
                    w.WriteStartObject();
                    w.WriteNumber("start", s.Start); w.WriteNumber("end", s.End);
                    w.WriteString("sound", s.Sound);
                    if (s.Volume != 1) w.WriteNumber("volume", s.Volume);
                    if (s.Spatial)   // v4.2 : 3D の時だけ書く (今までのファイルと同じ形のまま)
                    {
                        w.WriteBoolean("spatial", true);
                        w.WriteNumber("minDistance", s.MinDistance);
                        w.WriteNumber("maxDistance", s.MaxDistance);
                    }
                    // v4.6 : 既定でない時だけ書く (今までのファイルと同じ形のまま)
                    if (s.Offset != 0) w.WriteNumber("offset", s.Offset);
                    if (s.FadeIn != 0) w.WriteNumber("fadeIn", s.FadeIn);
                    if (s.FadeOut != 0) w.WriteNumber("fadeOut", s.FadeOut);
                    if (!string.IsNullOrEmpty(s.Output)) w.WriteString("output", s.Output);
                    if (!string.IsNullOrEmpty(s.Event)) w.WriteString("event", s.Event);
                    writeCurves(w, "volumeCurve", new[] { s.VolumeCurve });
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            case CutsceneCameraCutTrack ct:
                w.WriteStartArray("sections");
                foreach (var s in ct.Sections)
                {
                    w.WriteStartObject();
                    w.WriteNumber("start", s.Start); w.WriteNumber("end", s.End);
                    w.WriteString("camera", s.Camera);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            // v3.4
            case CutsceneSubCutsceneTrack st:
                w.WriteStartArray("sections");
                foreach (var s in st.Sections)
                {
                    w.WriteStartObject();
                    w.WriteNumber("start", s.Start); w.WriteNumber("end", s.End);
                    w.WriteString("cutscene", s.Cutscene);
                    if (s.StartTime != 0) w.WriteNumber("startTime", s.StartTime);
                    if (s.Speed != 1) w.WriteNumber("speed", s.Speed);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            case CutsceneSpriteAnimationTrack sp:
                w.WriteStartArray("sections");
                foreach (var s in sp.Sections)
                {
                    w.WriteStartObject();
                    w.WriteNumber("start", s.Start); w.WriteNumber("end", s.End);
                    w.WriteString("animation", s.Animation);
                    if (s.StartTime != 0) w.WriteNumber("startTime", s.StartTime);
                    if (s.Speed != 1) w.WriteNumber("speed", s.Speed);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            case CutsceneVfxTrack vt:   // v5.7
                w.WriteStartArray("sections");
                foreach (var s in vt.Sections)
                {
                    w.WriteStartObject();
                    w.WriteNumber("start", s.Start); w.WriteNumber("end", s.End);
                    if (s.StartTime != 0) w.WriteNumber("startTime", s.StartTime);
                    if (s.Speed != 1) w.WriteNumber("speed", s.Speed);
                    if (s.Seed != 0) w.WriteNumber("seed", s.Seed);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            case CutsceneFadeTrack ft:
                writeCurves(w, "color", ft.Color);
                break;
            case CutsceneSubtitleTrack su:
                w.WriteStartArray("sections");
                foreach (var s in su.Sections)
                {
                    w.WriteStartObject();
                    w.WriteNumber("start", s.Start); w.WriteNumber("end", s.End);
                    w.WriteString("text", s.Text);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                break;
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void writeCurves(Utf8JsonWriter w, string name, CutsceneCurve[] curves)
    {
        if (curves.All(c => c.IsEmpty)) return;
        w.WriteStartArray(name);
        foreach (var c in curves)
        {
            if (c.IsEmpty) { w.WriteNullValue(); continue; }
            w.WriteStartArray();
            foreach (var k in c.Keys)
            {
                w.WriteStartArray();
                w.WriteNumberValue(k.Frame);
                w.WriteNumberValue(k.Value);
                switch (k.Interpolation)
                {
                case CutsceneInterpolation.Constant: w.WriteStringValue("C"); break;
                case CutsceneInterpolation.Linear: w.WriteStringValue("L"); break;
                case CutsceneInterpolation.Cubic: w.WriteStringValue("B"); w.WriteNumberValue(k.InTangent); w.WriteNumberValue(k.OutTangent); break;
                }
                w.WriteEndArray();
            }
            w.WriteEndArray();
        }
        w.WriteEndArray();
    }

    /// <summary>JSON から中身を入れ替える (同じインスタンス。Version が上がる)。形が違えば InvalidDataException</summary>
    public void SetJson(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || format.GetString() != Format)
            throw new InvalidDataException($"Not a cutscene : {Path}");
        if (root.TryGetProperty("version", out var version) && version.TryGetInt32(out var v) && v > FormatVersion)
            throw new InvalidDataException($"The cutscene was made by a newer engine (format {v}) : {Path}");
        try
        {
            FrameRate = root.TryGetProperty("frameRate", out var rate) && rate.TryGetSingle(out var r) && r > 0 ? r : 30;
            Length = root.TryGetProperty("length", out var length) && length.TryGetInt32(out var l) ? Math.Max(0, l) : 0;
            Wrap = root.TryGetProperty("wrap", out var wrap) && Enum.TryParse<CutsceneWrapMode>(wrap.GetString(), true, out var wm) ? wm : CutsceneWrapMode.Once;
            Bindings.Clear();
            Tracks.Clear();
            if (root.TryGetProperty("bindings", out var bindings) && bindings.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in bindings.EnumerateArray())
                {
                    var b = new CutsceneBinding
                    {
                        Name = str(e, "name"),
                        Kind = Enum.TryParse<CutsceneBindingKind>(str(e, "kind"), true, out var kind) ? kind : CutsceneBindingKind.Scene,
                        SceneObject = Guid.TryParse(str(e, "object"), out var guid) ? guid : Guid.Empty,
                        ObjectName = str(e, "objectName"),
                        Prefab = str(e, "prefab"),
                        Owner = this,
                    };
                    readTracks(e, b.Tracks);
                    Bindings.Add(b);
                }
            }
            readTracks(root, Tracks);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException)
        {
            throw new InvalidDataException($"Broken cutscene : {Path} ({ex.Message})", ex);
        }
        Version++;
    }

    private static string str(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
    private static int integer(JsonElement e, string name, int fallback = 0) => e.TryGetProperty(name, out var p) && p.TryGetInt32(out var v) ? v : fallback;
    private static float number(JsonElement e, string name, float fallback) => e.TryGetProperty(name, out var p) && p.TryGetSingle(out var v) ? v : fallback;
    private static bool boolean(JsonElement e, string name, bool fallback) => e.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : fallback;

    private static void readTracks(JsonElement owner, List<CutsceneTrack> tracks)
    {
        if (!owner.TryGetProperty("tracks", out var list) || list.ValueKind != JsonValueKind.Array) return;
        foreach (var e in list.EnumerateArray())
        {
            CutsceneTrack? track = Enum.TryParse<CutsceneTrackKind>(str(e, "type"), true, out var kind) ? kind switch
            {
                CutsceneTrackKind.Transform => readTransform(e),
                CutsceneTrackKind.Property => readProperty(e),
                CutsceneTrackKind.Activation => readActivation(e),
                CutsceneTrackKind.Event => readEvents(e),
                CutsceneTrackKind.Animation => readAnimation(e),
                CutsceneTrackKind.Audio => readAudio(e),
                CutsceneTrackKind.CameraCut => readCameraCut(e),
                CutsceneTrackKind.SubCutscene => readSubCutscene(e),
                CutsceneTrackKind.SpriteAnimation => readSpriteAnimation(e),
                CutsceneTrackKind.Fade => readFade(e),
                CutsceneTrackKind.Subtitle => readSubtitle(e),
                CutsceneTrackKind.Vfx => readVfx(e),
                _ => null,
            } : null;
            if (track == null) { Console.WriteLine($"[Cutscene] Unknown track type '{str(e, "type")}' was skipped"); continue; }
            track.Name = str(e, "name");
            track.Muted = boolean(e, "muted", false);
            tracks.Add(track);
        }
    }

    private static CutsceneTrack readTransform(JsonElement e)
    {
        var t = new CutsceneTransformTrack();
        readCurves(e, "position", t.Position);
        readCurves(e, "rotation", t.Rotation);
        readCurves(e, "scale", t.Scale);
        return t;
    }

    private static CutsceneTrack readProperty(JsonElement e)
    {
        var t = new CutscenePropertyTrack
        {
            Component = str(e, "component"),
            Field = str(e, "field"),
            ValueType = Enum.TryParse<CutscenePropertyType>(str(e, "valueType"), true, out var vt) ? vt : CutscenePropertyType.Float,
        };
        t.FitChannels();
        readCurves(e, "channels", t.Channels);
        return t;
    }

    private static CutsceneTrack readActivation(JsonElement e)
    {
        var t = new CutsceneActivationTrack();
        if (e.TryGetProperty("sections", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var s in list.EnumerateArray())
                if (s.ValueKind == JsonValueKind.Array && s.GetArrayLength() >= 2) t.AddSection(s[0].GetInt32(), s[1].GetInt32());
        return t;
    }

    private static CutsceneTrack readEvents(JsonElement e)
    {
        var t = new CutsceneEventTrack();
        if (e.TryGetProperty("keys", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var k in list.EnumerateArray()) t.AddKey(integer(k, "frame"), str(k, "name"), str(k, "argument"));
        return t;
    }

    private static CutsceneTrack readAnimation(JsonElement e)
    {
        var t = new CutsceneAnimationTrack();
        foreach (var s in sections(e))
            t.AddSection(integer(s, "start"), integer(s, "end"), str(s, "clip"), number(s, "clipStart", 0), number(s, "speed", 1), boolean(s, "loop", true));
        return t;
    }

    private static CutsceneTrack readAudio(JsonElement e)
    {
        var t = new CutsceneAudioTrack();
        foreach (var s in sections(e))
        {
            if (boolean(s, "spatial", false))
                t.AddSpatialSection(integer(s, "start"), integer(s, "end"), str(s, "sound"), number(s, "volume", 1), number(s, "minDistance", 2), number(s, "maxDistance", 30));
            else t.AddSection(integer(s, "start"), integer(s, "end"), str(s, "sound"), number(s, "volume", 1));
            // v4.6
            var sec = t.Sections[^1];
            sec.Offset = number(s, "offset", 0);
            sec.FadeIn = number(s, "fadeIn", 0);
            sec.FadeOut = number(s, "fadeOut", 0);
            sec.Output = str(s, "output");
            sec.Event = str(s, "event");
            readCurves(s, "volumeCurve", new[] { sec.VolumeCurve });
        }
        return t;
    }

    private static CutsceneTrack readCameraCut(JsonElement e)
    {
        var t = new CutsceneCameraCutTrack();
        foreach (var s in sections(e)) t.AddSection(integer(s, "start"), integer(s, "end"), str(s, "camera"));
        return t;
    }

    private static CutsceneTrack readSubCutscene(JsonElement e)
    {
        var t = new CutsceneSubCutsceneTrack();
        foreach (var s in sections(e)) t.AddSection(integer(s, "start"), integer(s, "end"), str(s, "cutscene"), number(s, "startTime", 0), number(s, "speed", 1));
        return t;
    }

    private static CutsceneTrack readSpriteAnimation(JsonElement e)
    {
        var t = new CutsceneSpriteAnimationTrack();
        foreach (var s in sections(e)) t.AddSection(integer(s, "start"), integer(s, "end"), str(s, "animation"), number(s, "startTime", 0), number(s, "speed", 1));
        return t;
    }

    private static CutsceneTrack readVfx(JsonElement e)
    {
        var t = new CutsceneVfxTrack();
        foreach (var s in sections(e)) t.AddSection(integer(s, "start"), integer(s, "end"), number(s, "startTime", 0), number(s, "speed", 1), integer(s, "seed", 0));
        return t;
    }

    private static CutsceneTrack readFade(JsonElement e)
    {
        var t = new CutsceneFadeTrack();
        readCurves(e, "color", t.Color);
        return t;
    }

    private static CutsceneTrack readSubtitle(JsonElement e)
    {
        var t = new CutsceneSubtitleTrack();
        foreach (var s in sections(e)) t.AddSection(integer(s, "start"), integer(s, "end"), str(s, "text"));
        return t;
    }

    private static IEnumerable<JsonElement> sections(JsonElement e) =>
        e.TryGetProperty("sections", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object) : Enumerable.Empty<JsonElement>();

    private static void readCurves(JsonElement e, string name, CutsceneCurve[] curves)
    {
        if (!e.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) return;
        int i = 0;
        foreach (var c in list.EnumerateArray())
        {
            if (i >= curves.Length) break;
            var curve = curves[i++];
            curve.Clear();
            if (c.ValueKind != JsonValueKind.Array) continue;
            foreach (var k in c.EnumerateArray())
            {
                if (k.ValueKind != JsonValueKind.Array || k.GetArrayLength() < 2) continue;
                var key = new CutsceneCurveKey(k[0].GetInt32(), k[1].GetSingle());
                if (k.GetArrayLength() >= 3)
                {
                    key.Interpolation = k[2].GetString() switch
                    {
                        "C" => CutsceneInterpolation.Constant,
                        "L" => CutsceneInterpolation.Linear,
                        "B" => CutsceneInterpolation.Cubic,
                        _ => CutsceneInterpolation.Auto,
                    };
                    if (key.Interpolation == CutsceneInterpolation.Cubic && k.GetArrayLength() >= 5) { key.InTangent = k[3].GetSingle(); key.OutTangent = k[4].GetSingle(); }
                }
                curve.AddKey(key);
            }
        }
    }
}
