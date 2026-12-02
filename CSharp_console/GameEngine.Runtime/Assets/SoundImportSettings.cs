using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// 音の取り込みの設定 (v4.3 SD3)。音のファイルの .meta の "audio" に書く (無ければ既定)
//   "audio": { "loadType": "Auto", "buildFormat": "Auto", "forceMono": false, "loopStart": 0, "loopEnd": 0 }
//   - loadType    : 読み方 (Auto = 10 秒より長いと Stream、それ以外は Decompress)
//   - buildFormat : 書き出したゲームでの形 (Auto = Stream で読む WAV だけ MS-ADPCM)
//   - forceMono   : 書き出す時に WAV をモノラルにする (エディターでは元のまま鳴る)
//   - loopStart / loopEnd : ループ点 (秒)。loopEnd > 0 の時、ファイルのループ点 (smpl / OGG の LOOPSTART) の代わりに使う
//   既定のままなら "audio" は書かない (今までの .meta と同じ形)
// ==========================================================================
public sealed class SoundImportSettings
{
    public SoundLoadType    LoadType    = SoundLoadType.Auto;
    public SoundBuildFormat BuildFormat = SoundBuildFormat.Auto;
    public bool   ForceMono;
    public double LoopStart;
    public double LoopEnd;

    /// <summary>Auto の時、この長さ (秒) より長い音は Stream で読む (C++ と同じ値)</summary>
    public const double AutoStreamSeconds = 10.0;

    public bool IsDefault => LoadType == SoundLoadType.Auto && BuildFormat == SoundBuildFormat.Auto && !ForceMono && LoopStart == 0.0 && LoopEnd == 0.0;

    public SoundImportSettings Clone() => (SoundImportSettings)MemberwiseClone();

    public bool SameAs(SoundImportSettings other) =>
        LoadType == other.LoadType && BuildFormat == other.BuildFormat && ForceMono == other.ForceMono && LoopStart == other.LoopStart && LoopEnd == other.LoopEnd;

    internal NativeSoundLoadDesc ToNative() => new()
    {
        LoadType  = (uint)LoadType,
        LoopStart = LoopEnd > 0.0 ? Math.Max(0.0, LoopStart) : 0.0,
        LoopEnd   = Math.Max(0.0, LoopEnd),
    };

    /// <summary>音のファイルの設定 (file + ".meta" を読む。無い / 読めない時は既定)</summary>
    public static SoundImportSettings ForFile(string file) => ReadMeta(file + ".meta");

    /// <summary>.meta の "audio" を読む (無い / 読めない時は既定)</summary>
    public static SoundImportSettings ReadMeta(string metaPath)
    {
        var settings = new SoundImportSettings();
        try
        {
            if (!File.Exists(metaPath)) return settings;
            using var document = JsonDocument.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("audio", out var audio)) Read(audio, settings);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return settings;
    }

    private static void Read(JsonElement audio, SoundImportSettings settings)
    {
        if (audio.ValueKind != JsonValueKind.Object) return;
        if (audio.TryGetProperty("loadType", out var l) && l.ValueKind == JsonValueKind.String && Enum.TryParse<SoundLoadType>(l.GetString(), true, out var loadType) && Enum.IsDefined(loadType)) settings.LoadType = loadType;
        if (audio.TryGetProperty("buildFormat", out var b) && b.ValueKind == JsonValueKind.String && Enum.TryParse<SoundBuildFormat>(b.GetString(), true, out var format) && Enum.IsDefined(format)) settings.BuildFormat = format;
        if (audio.TryGetProperty("forceMono", out var m) && m.ValueKind is JsonValueKind.True or JsonValueKind.False) settings.ForceMono = m.GetBoolean();
        if (audio.TryGetProperty("loopStart", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetDouble(out var start) && double.IsFinite(start)) settings.LoopStart = Math.Max(0.0, start);
        if (audio.TryGetProperty("loopEnd", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var end) && double.IsFinite(end)) settings.LoopEnd = Math.Max(0.0, end);
    }

    /// <summary>"audio" の JSON (1 行。AssetDatabase が .meta を書き直す時にも使う)</summary>
    public string ToJson()
    {
        static string number(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        return $"{{ \"loadType\": \"{LoadType}\", \"buildFormat\": \"{BuildFormat}\", \"forceMono\": {(ForceMono ? "true" : "false")}, " +
               $"\"loopStart\": {number(LoopStart)}, \"loopEnd\": {number(LoopEnd)} }}";
    }

    /// <summary>
    /// .meta の "audio" を書く (guid / kind / displayName など他の項目はそのまま)。既定なら "audio" を消す
    /// .meta が無い時は書かない (false。AssetDatabase が先に作る)
    /// </summary>
    public static bool WriteMeta(string metaPath, SoundImportSettings settings)
    {
        if (!File.Exists(metaPath)) return false;
        using var document = JsonDocument.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
        if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
        var lines = new List<string>();
        var wrote = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.NameEquals("audio"))
            {
                if (!settings.IsDefault) lines.Add($"  \"audio\": {settings.ToJson()}");
                wrote = true;
                continue;
            }
            lines.Add($"  {JsonSerializer.Serialize(property.Name, MetaJson)}: {raw(property.Value)}");
        }
        if (!wrote && !settings.IsDefault) lines.Add($"  \"audio\": {settings.ToJson()}");
        File.WriteAllText(metaPath, "{\r\n" + string.Join(",\r\n", lines) + "\r\n}\r\n", new UTF8Encoding(false));
        return true;
    }

    internal static readonly JsonSerializerOptions MetaJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // 値をそのまま (文字列は日本語を \u にしない)
    private static string raw(JsonElement value) => value.ValueKind == JsonValueKind.String ? JsonSerializer.Serialize(value.GetString(), MetaJson) : value.GetRawText();

    public override string ToString() => ToJson();
}
