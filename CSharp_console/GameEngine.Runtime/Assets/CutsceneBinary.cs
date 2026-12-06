using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace GameEngine;

/// <summary>bin にする時の品質</summary>
public enum CutsceneQuality : byte
{
    /// <summary>キーをそのまま (float32)。JSON に戻すと元と同じ</summary>
    Lossless,
    /// <summary>許容値より小さい差しか生まないキーを間引く (値は float32)。Build Game の既定</summary>
    Default,
    /// <summary>間引き + 値を曲線ごとの最小 / 最大で 16 bit にする (一番小さい。わずかに誤差が出る)</summary>
    Compact,
}

/// <summary>Cutscene.Encode の設定</summary>
public sealed class CutsceneEncodeOptions
{
    public CutsceneQuality Quality = CutsceneQuality.Default;
    /// <summary>間引きの許容値 : 位置 (m)</summary>
    public float PositionTolerance = 0.0001f;
    /// <summary>間引きの許容値 : 回転 (度)</summary>
    public float RotationTolerance = 0.01f;
    /// <summary>間引きの許容値 : 大きさ</summary>
    public float ScaleTolerance = 0.0001f;
    /// <summary>間引きの許容値 : Property (曲線の値の幅に対する割合。幅が 1 より小さい時は 1 として)</summary>
    public float PropertyTolerance = 0.0001f;
    /// <summary>キーを時間で区切る長さ (秒)。将来、再生位置の近くだけを解凍するため</summary>
    public float ChunkSeconds = 10;
    /// <summary>Brotli の詰め方 (0〜11)</summary>
    public int BrotliQuality = 9;
}

/// <summary>Encode の結果の数 (確認 / ログ用)</summary>
public sealed class CutsceneEncodeStats
{
    public int Curves;
    public int KeysIn;
    public int KeysOut;
    public int Chunks;
    public int RawBytes;
    public int Bytes;
    /// <summary>元の曲線との差の最大 (曲線の単位。回転は度)。Lossless は 0</summary>
    public float MaxError;
}

// ==========================================================================
// カットシーンの bin (v3.2 CS2。.cutscene.bin)
//   Build Game が .cutscene.json をこの形にして書き出す。ゲームのコード / シーンは今まで通り "Assets/.../名前.cutscene.json" で読む
//   (AssetManager が隣の .bin を読む。UserData の bin と同じ流れ)。スクリプトからも Cutscene.Encode / Cutscene.Decode で使える
//
//   形 :
//     [見出し 68 byte] "TSMGCUT\0" / 版 (2) / 印 (2。1 = Brotli) / 塩 (16) / 元の大きさ (4) / 中身の大きさ (4) /
//                      HMAC-SHA256 (32。見出しの前の 36 byte + 中身)。UserDataBinary と同じ並び
//     [中身] (全体を鍵の流れで混ぜる。Pak と同じ混ぜ方)
//       作りの塊の大きさ (元 / 詰めた後) / 区切りのフレーム数 / 塊の数 / 塊ごとの大きさ (元 / 詰めた後) / 作りの塊 / キーの塊 …
//     作りの塊 : 文字の表 / FrameRate・Length・Wrap / 役 / トラック (区間・イベントはここ) / 曲線の見出し (キーの数・値の形・補い方)
//     キーの塊 (時間で区切った物。既定 10 秒) : 曲線ごとに、その時間のキー (フレームの差分の可変長 / 補い方 / 値 / Cubic の接線)
//     塊は別々に Brotli で詰める (小さくならなければそのまま)。v3.2 は読む時に全部解凍する。
//     形を変えずに「再生位置の近くの塊だけ解凍する」ストリーミングにできるよう、塊の表を最初から持たせている
//   値 : Lossless / Default は float32、Compact は曲線ごとの最小 / 最大で 16 bit。接線は float32
//   ※鍵は Player の中にある (Pak / UserData と同じ)。ファイルを開いて値を書き換えることはできない (HMAC で確かめて読まない)
// ==========================================================================
public static class CutsceneBinary
{
    public const string Extension = ".cutscene.bin";
    private static readonly byte[] Magic = "TSMGCUT\0"u8.ToArray();
    private const ushort FormatVersion = 5;   // v3.4 : 2 = 役にプレハブのパス (Spawn) / トラックの種類が増えた。1 (v3.2 / v3.3) も読む
                                              // v4.2 : 3 = Audio の区間に 3D (Spatial / MinDistance / MaxDistance)。1 / 2 も読む
                                              // v4.6 : 4 = Audio の区間に Offset / Fade / 音量の曲線 / Output / Event (フラグの bit 1)。1〜3 も読む
                                              // v5.7 : 5 = Vfx トラック (区間 + StartTime / Speed / Seed)。Vfx トラックが無ければ 4 で書く (前のエンジンでも読める)。1〜4 も読む
    // v4.6 : 書く形の番号 (テストが 3 にして、前の形のファイルを作って読めるか確かめる。区間に SD6 の値がある時は 4 のまま)
    private static ushort s_writeVersion = FormatVersion;
    private const ushort FlagBrotli = 1;
    private const int HeaderSize = 68;
    private const int MacOffset = 36;
    private const byte ModeFloat = 0, ModeQuantized = 1;
    private const byte MixedInterpolation = 0xFF;
    private const int MaxRawBytes = 512 * 1024 * 1024;

    public static bool IsBinary(ReadOnlySpan<byte> data) => data.Length >= HeaderSize && data[..Magic.Length].SequenceEqual(Magic);

    /// <summary>.cutscene.json のパス → .cutscene.bin のパス</summary>
    public static string BinaryPathOf(string jsonPath) =>
        jsonPath.EndsWith(Cutscene.Extension, StringComparison.OrdinalIgnoreCase) ? jsonPath[..^Cutscene.Extension.Length] + Extension : jsonPath + ".bin";

    /// <summary>.cutscene.bin のパス → .cutscene.json のパス (ゲームのコード / シーンが使う名前)</summary>
    public static string JsonPathOf(string binaryPath) =>
        binaryPath.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? binaryPath[..^Extension.Length] + Cutscene.Extension : binaryPath;

    // 曲線 1 本 (書く時)
    private sealed class CurveOut
    {
        public CutsceneCurveKey[] Keys = Array.Empty<CutsceneCurveKey>();
        public byte Mode;
        public float Min, Max;
        public byte Interpolation;   // 全部同じならその値、違えば MixedInterpolation
    }

    // ---------------------------------------------------------------------
    // 書く
    // ---------------------------------------------------------------------

    public static byte[] Encode(Cutscene cutscene, CutsceneEncodeOptions? options = null) => Encode(cutscene, options, out _);

    // v4.6 : SD6 の値 (Offset / Fade / 曲線 / Output / Event) を持つ Audio の区間があるか (あれば形 4 でしか書けない)
    // v5.7 : Vfx トラックがある時だけ 5 で書く
    private static bool hasVfx(Cutscene cutscene) =>
        cutscene.Tracks.Concat(cutscene.Bindings.SelectMany(b => b.Tracks)).OfType<CutsceneVfxTrack>().Any();

    private static ushort writeVersionOf(Cutscene cutscene) =>
        hasVfx(cutscene) ? FormatVersion : s_writeVersion < 4 && !hasSd6Audio(cutscene) ? s_writeVersion : (ushort)4;

    private static bool hasSd6Audio(Cutscene cutscene) =>
        cutscene.Tracks.Concat(cutscene.Bindings.SelectMany(b => b.Tracks)).OfType<CutsceneAudioTrack>().Any(t => t.Sections.Any(s => !s.IsBasic));

    public static byte[] Encode(Cutscene cutscene, CutsceneEncodeOptions? options, out CutsceneEncodeStats stats)
    {
        options ??= new CutsceneEncodeOptions();
        stats = new CutsceneEncodeStats();
        var strings = new List<string>();
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        var curves = new List<CurveOut>();
        var body = new MemoryStream();

        // 作りの塊 (文字の表は最後に前へ付ける)
        writeF32(body, cutscene.FrameRate);
        writeVarint(body, (ulong)Math.Max(0, cutscene.Length));
        body.WriteByte((byte)cutscene.Wrap);
        body.WriteByte((byte)options.Quality);
        writeVarint(body, (ulong)cutscene.Bindings.Count);
        foreach (var b in cutscene.Bindings)
        {
            writeString(body, b.Name, strings, indices);
            body.WriteByte((byte)b.Kind);
            body.Write(b.SceneObject.ToByteArray());
            writeString(body, b.ObjectName, strings, indices);
            writeString(body, b.Prefab, strings, indices);   // 版 2
            writeTracks(body, b.Tracks, options, curves, strings, indices, stats);
        }
        writeTracks(body, cutscene.Tracks, options, curves, strings, indices, stats);

        var structure = new MemoryStream();
        writeVarint(structure, (ulong)strings.Count);
        foreach (var s in strings)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            writeVarint(structure, (ulong)bytes.Length);
            structure.Write(bytes);
        }
        body.Position = 0;
        body.CopyTo(structure);

        // キーの塊 (時間で区切る)
        var chunkFrames = Math.Max(1, (int)MathF.Round(Math.Max(0.1f, options.ChunkSeconds) * Math.Max(1, cutscene.FrameRate)));
        var lastFrame = cutscene.Length;
        foreach (var c in curves) if (c.Keys.Length > 0) lastFrame = Math.Max(lastFrame, c.Keys[^1].Frame);
        var chunkCount = Math.Max(1, lastFrame / chunkFrames + 1);
        var chunks = new List<byte[]>();
        var cursors = new int[curves.Count];
        var two = new byte[2];
        for (int k = 0; k < chunkCount; k++)
        {
            var chunk = new MemoryStream();
            int start = k * chunkFrames, end = k == chunkCount - 1 ? int.MaxValue : start + chunkFrames;
            for (int i = 0; i < curves.Count; i++)
            {
                var c = curves[i];
                int from = cursors[i], to = from;
                while (to < c.Keys.Length && (c.Keys[to].Frame < end)) to++;
                cursors[i] = to;
                writeVarint(chunk, (ulong)(to - from));
                if (to == from) continue;
                // フレーム : 塊の始まりからの差 (最初) / 前のキーからの差 (後)
                writeZigZag(chunk, c.Keys[from].Frame - start);
                for (int j = from + 1; j < to; j++) writeVarint(chunk, (ulong)(c.Keys[j].Frame - c.Keys[j - 1].Frame));
                if (c.Interpolation == MixedInterpolation) for (int j = from; j < to; j++) chunk.WriteByte((byte)c.Keys[j].Interpolation);
                if (c.Mode == ModeQuantized)
                {
                    var range = c.Max - c.Min;
                    for (int j = from; j < to; j++)
                    {
                        var q = range > 0 ? (int)MathF.Round((c.Keys[j].Value - c.Min) / range * 65535f) : 0;
                        BinaryPrimitives.WriteUInt16LittleEndian(two, (ushort)Math.Clamp(q, 0, 65535));
                        chunk.Write(two);
                    }
                }
                else for (int j = from; j < to; j++) writeF32(chunk, c.Keys[j].Value);
                for (int j = from; j < to; j++)
                    if (c.Keys[j].Interpolation == CutsceneInterpolation.Cubic) { writeF32(chunk, c.Keys[j].InTangent); writeF32(chunk, c.Keys[j].OutTangent); }
            }
            chunks.Add(chunk.ToArray());
        }

        // 塊を詰める
        var payload = new MemoryStream();
        var structureRaw = structure.ToArray();
        var flags = (ushort)0;
        var structurePacked = pack(structureRaw, options.BrotliQuality, ref flags);
        var packedChunks = chunks.Select(c => pack(c, options.BrotliQuality, ref flags)).ToList();
        writeU32(payload, structureRaw.Length);
        writeU32(payload, structurePacked.Length);
        writeVarint(payload, (ulong)chunkFrames);
        writeVarint(payload, (ulong)chunkCount);
        for (int k = 0; k < chunkCount; k++) { writeU32(payload, chunks[k].Length); writeU32(payload, packedChunks[k].Length); }
        payload.Write(structurePacked);
        foreach (var c in packedChunks) payload.Write(c);
        var payloadBytes = payload.ToArray();
        var rawTotal = structureRaw.Length + chunks.Sum(c => c.Length);

        var salt = RandomNumberGenerator.GetBytes(16);
        var result = new byte[HeaderSize + payloadBytes.Length];
        Magic.CopyTo(result, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8), writeVersionOf(cutscene));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10), flags);
        salt.CopyTo(result, 12);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(28), rawTotal);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(32), payloadBytes.Length);
        payloadBytes.CopyTo(result, HeaderSize);
        Pak.scramble(result.AsSpan(HeaderSize), scrambleKeyOf(salt), 0);
        macOf(result, salt).CopyTo(result, MacOffset);

        stats.Curves = curves.Count;
        stats.Chunks = chunkCount;
        stats.RawBytes = rawTotal;
        stats.Bytes = result.Length;
        return result;
    }

    private static byte[] pack(byte[] raw, int quality, ref ushort flags)
    {
        if (raw.Length < 32) return raw;
        var packed = new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
        if (BrotliEncoder.TryCompress(raw, packed, out var length, Math.Clamp(quality, 0, 11), 22) && length < raw.Length)
        {
            flags |= FlagBrotli;
            return packed[..length];
        }
        return raw;
    }

    private static void writeTracks(Stream s, List<CutsceneTrack> tracks, CutsceneEncodeOptions options, List<CurveOut> curves,
                                    List<string> strings, Dictionary<string, int> indices, CutsceneEncodeStats stats)
    {
        writeVarint(s, (ulong)tracks.Count);
        foreach (var t in tracks)
        {
            s.WriteByte((byte)t.Kind);
            writeString(s, t.Name, strings, indices);
            s.WriteByte(t.Muted ? (byte)1 : (byte)0);
            switch (t)
            {
            case CutsceneTransformTrack tt:
                for (int i = 0; i < 3; i++) writeCurve(s, tt.Position[i], options.PositionTolerance, options, curves, stats);
                for (int i = 0; i < 3; i++) writeCurve(s, tt.Rotation[i], options.RotationTolerance, options, curves, stats);
                for (int i = 0; i < 3; i++) writeCurve(s, tt.Scale[i], options.ScaleTolerance, options, curves, stats);
                break;
            case CutscenePropertyTrack pt:
                writeString(s, pt.Component, strings, indices);
                writeString(s, pt.Field, strings, indices);
                s.WriteByte((byte)pt.ValueType);
                writeVarint(s, (ulong)pt.Channels.Length);
                foreach (var c in pt.Channels)
                {
                    float min = float.MaxValue, max = float.MinValue;
                    foreach (var k in c.Keys) { min = MathF.Min(min, k.Value); max = MathF.Max(max, k.Value); }
                    var tolerance = options.PropertyTolerance * MathF.Max(1, c.IsEmpty ? 1 : max - min);
                    if (pt.ValueType is CutscenePropertyType.Bool or CutscenePropertyType.Int) tolerance = 0;   // 段の値は間引かない
                    writeCurve(s, c, tolerance, options, curves, stats);
                }
                break;
            case CutsceneActivationTrack at:
                writeVarint(s, (ulong)at.Sections.Count);
                foreach (var sec in at.Sections) { writeZigZag(s, sec.Start); writeZigZag(s, sec.End - sec.Start); }
                break;
            case CutsceneEventTrack et:
                writeVarint(s, (ulong)et.Keys.Count);
                int prev = 0;
                foreach (var k in et.Keys)
                {
                    writeZigZag(s, k.Frame - prev);
                    prev = k.Frame;
                    writeString(s, k.Name, strings, indices);
                    writeString(s, k.Argument, strings, indices);
                }
                break;
            case CutsceneAnimationTrack an:
                writeVarint(s, (ulong)an.Sections.Count);
                foreach (var sec in an.Sections)
                {
                    writeZigZag(s, sec.Start); writeZigZag(s, sec.End - sec.Start);
                    writeString(s, sec.Clip, strings, indices);
                    writeF32(s, sec.ClipStart); writeF32(s, sec.Speed);
                    s.WriteByte(sec.Loop ? (byte)1 : (byte)0);
                }
                break;
            case CutsceneAudioTrack au:
                writeVarint(s, (ulong)au.Sections.Count);
                foreach (var sec in au.Sections)
                {
                    writeZigZag(s, sec.Start); writeZigZag(s, sec.End - sec.Start);
                    writeString(s, sec.Sound, strings, indices);
                    writeF32(s, sec.Volume);
                    // v4.2 (形 3) : bit 0 = Spatial / v4.6 (形 4) : bit 1 = SD6 の値がある
                    s.WriteByte((byte)((sec.Spatial ? 1 : 0) | (sec.IsBasic ? 0 : 2)));
                    if (sec.Spatial) { writeF32(s, sec.MinDistance); writeF32(s, sec.MaxDistance); }
                    if (!sec.IsBasic)
                    {
                        writeF32(s, sec.Offset); writeF32(s, sec.FadeIn); writeF32(s, sec.FadeOut);
                        writeString(s, sec.Output, strings, indices);
                        writeString(s, sec.Event, strings, indices);
                        writeCurve(s, sec.VolumeCurve, 0.002f, options, curves, stats);   // 音量の差 0.002 より小さいキーは間引く
                    }
                }
                break;
            case CutsceneCameraCutTrack ct:
                writeVarint(s, (ulong)ct.Sections.Count);
                foreach (var sec in ct.Sections)
                {
                    writeZigZag(s, sec.Start); writeZigZag(s, sec.End - sec.Start);
                    writeString(s, sec.Camera, strings, indices);
                }
                break;
            // v3.4 (版 2)
            case CutsceneSubCutsceneTrack st:
                writeVarint(s, (ulong)st.Sections.Count);
                foreach (var sec in st.Sections)
                {
                    writeZigZag(s, sec.Start); writeZigZag(s, sec.End - sec.Start);
                    writeString(s, sec.Cutscene, strings, indices);
                    writeF32(s, sec.StartTime); writeF32(s, sec.Speed);
                }
                break;
            case CutsceneSpriteAnimationTrack sp:
                writeVarint(s, (ulong)sp.Sections.Count);
                foreach (var sec in sp.Sections)
                {
                    writeZigZag(s, sec.Start); writeZigZag(s, sec.End - sec.Start);
                    writeString(s, sec.Animation, strings, indices);
                    writeF32(s, sec.StartTime); writeF32(s, sec.Speed);
                }
                break;
            case CutsceneVfxTrack vt:   // v5.7 (形 5)
                writeVarint(s, (ulong)vt.Sections.Count);
                foreach (var sec in vt.Sections)
                {
                    writeZigZag(s, sec.Start); writeZigZag(s, sec.End - sec.Start);
                    writeF32(s, sec.StartTime); writeF32(s, sec.Speed);
                    writeZigZag(s, sec.Seed);
                }
                break;
            case CutsceneFadeTrack ft:
                for (int i = 0; i < 4; i++) writeCurve(s, ft.Color[i], 0.002f, options, curves, stats);   // 色の差 0.002 (1/500) より小さいキーは間引く
                break;
            case CutsceneSubtitleTrack su:
                writeVarint(s, (ulong)su.Sections.Count);
                foreach (var sec in su.Sections)
                {
                    writeZigZag(s, sec.Start); writeZigZag(s, sec.End - sec.Start);
                    writeString(s, sec.Text, strings, indices);
                }
                break;
            default:
                throw new NotSupportedException($"Unknown cutscene track type {t.GetType().Name}");
            }
        }
    }

    // 曲線の見出し (作りの塊) を書き、キーは後でキーの塊に書く
    private static void writeCurve(Stream s, CutsceneCurve curve, float tolerance, CutsceneEncodeOptions options, List<CurveOut> curves, CutsceneEncodeStats stats)
    {
        var keys = curve.Keys.ToArray();
        stats.KeysIn += keys.Length;
        if (options.Quality != CutsceneQuality.Lossless && keys.Length > 1) keys = reduce(curve, keys, tolerance, stats);
        var c = new CurveOut { Keys = keys };
        if (keys.Length > 0)
        {
            c.Interpolation = (byte)keys[0].Interpolation;
            foreach (var k in keys) if ((byte)k.Interpolation != c.Interpolation) { c.Interpolation = MixedInterpolation; break; }
            c.Min = keys.Min(k => k.Value);
            c.Max = keys.Max(k => k.Value);
            if (options.Quality == CutsceneQuality.Compact && c.Max > c.Min)
            {
                c.Mode = ModeQuantized;
                // 量子化の誤差 (幅 / 65535 / 2) も数える
                stats.MaxError = MathF.Max(stats.MaxError, (c.Max - c.Min) / 65535f * 0.5f);
            }
        }
        stats.KeysOut += keys.Length;
        writeVarint(s, (ulong)keys.Length);
        if (keys.Length > 0)
        {
            s.WriteByte(c.Mode);
            if (c.Mode == ModeQuantized) { writeF32(s, c.Min); writeF32(s, c.Max); }
            s.WriteByte(c.Interpolation);
        }
        curves.Add(c);
    }

    // キーの間引き : 消しても元の曲線との差が許容値以下のキーを消す (前から 1 つずつ試す)。
    //   消したキーの前後 2 つまでの曲線が変わる (Auto の接線は隣のキーで決まる) ので、その範囲を半フレームごとに比べる
    private static CutsceneCurveKey[] reduce(CutsceneCurve original, CutsceneCurveKey[] keys, float tolerance, CutsceneEncodeStats stats)
    {
        if (tolerance <= 0) return keys;
        // 全部ほぼ同じ値 → 最初のキー 1 つ (どのフレームでもその値)
        var v0 = keys[0].Value;
        if (keys.All(k => MathF.Abs(k.Value - v0) <= tolerance))
        {
            var err = keys.Max(k => MathF.Abs(k.Value - v0));
            // 間の曲線 (Cubic の接線で膨らむ物) も確かめる
            var check = new CutsceneCurve().AddKey(keys[0]);
            if (maxError(original, check, keys[0].Frame, keys[^1].Frame) <= tolerance)
            {
                stats.MaxError = MathF.Max(stats.MaxError, err);
                return new[] { keys[0] };
            }
        }
        var list = new List<CutsceneCurveKey>(keys);
        var window = new CutsceneCurve();
        for (int i = 1; i < list.Count - 1;)
        {
            // i を消した物の、i の前後 3 つまでで小さい曲線を作る (接線を正しく作るため)
            window.Clear();
            for (int j = Math.Max(0, i - 3); j <= Math.Min(list.Count - 1, i + 3); j++) if (j != i) window.AddKey(list[j]);
            var from = list[Math.Max(0, i - 2)].Frame;
            var to = list[Math.Min(list.Count - 1, i + 2)].Frame;
            var e = maxError(original, window, from, to);
            if (e <= tolerance)
            {
                list.RemoveAt(i);
                stats.MaxError = MathF.Max(stats.MaxError, e);
            }
            else i++;
        }
        return list.ToArray();
    }

    private static float maxError(CutsceneCurve a, CutsceneCurve b, int from, int to)
    {
        float max = 0;
        int ca = -1, cb = -1;
        for (float f = from; f <= to; f += 0.5f) max = MathF.Max(max, MathF.Abs(a.Evaluate(f, ref ca) - b.Evaluate(f, ref cb)));
        return max;
    }

    // ---------------------------------------------------------------------
    // 読む
    // ---------------------------------------------------------------------

    /// <summary>bin からカットシーンを作る。形が違う / 書き換えられている / 壊れている時は InvalidDataException</summary>
    public static Cutscene Decode(ReadOnlySpan<byte> data, string path = "")
    {
        var cutscene = new Cutscene(path);
        DecodeInto(cutscene, data);
        return cutscene;
    }

    internal static void DecodeInto(Cutscene cutscene, ReadOnlySpan<byte> data)
    {
        if (!IsBinary(data)) throw new InvalidDataException("Not a cutscene binary file.");
        var version = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        if (version < 1 || version > FormatVersion) throw new InvalidDataException($"Unsupported cutscene binary version {version}.");
        var salt = data.Slice(12, 16).ToArray();
        var payloadLength = BinaryPrimitives.ReadInt32LittleEndian(data[32..]);
        if (payloadLength < 0 || HeaderSize + payloadLength != data.Length) throw new InvalidDataException("The cutscene binary file is broken (size).");
        var file = data.ToArray();
        if (!CryptographicOperations.FixedTimeEquals(macOf(file, salt), file.AsSpan(MacOffset, 32)))
            throw new InvalidDataException("The cutscene binary file was modified or is broken (check failed).");
        var payload = file.AsSpan(HeaderSize, payloadLength).ToArray();
        Pak.scramble(payload, scrambleKeyOf(salt), 0);

        var r = new Reader(payload);
        var structureRaw = r.U32();
        var structurePacked = r.U32();
        var chunkFrames = checked((int)r.Varint());
        var chunkCount = checked((int)r.Varint());
        if (chunkCount <= 0 || chunkCount > 1_000_000 || chunkFrames <= 0) throw new InvalidDataException("The cutscene binary file is broken (chunks).");
        var sizes = new (int Raw, int Packed)[chunkCount];
        for (int k = 0; k < chunkCount; k++) sizes[k] = (r.U32(), r.U32());
        var structure = unpack(r.Bytes(structurePacked), structureRaw);

        // 作り
        var s = new Reader(structure);
        var strings = new string[checked((int)s.Varint())];
        for (int i = 0; i < strings.Length; i++) strings[i] = Encoding.UTF8.GetString(s.Bytes(checked((int)s.Varint())));
        var target = new Cutscene(cutscene.Path)
        {
            FrameRate = s.F32(),
            Length = checked((int)s.Varint()),
            Wrap = (CutsceneWrapMode)s.Byte(),
        };
        s.Byte();   // 品質 (情報だけ)
        var curves = new List<(CutsceneCurve Curve, byte Mode, float Min, float Max, byte Interpolation, int Count)>();
        var bindingCount = checked((int)s.Varint());
        for (int i = 0; i < bindingCount; i++)
        {
            var b = target.AddBinding(stringAt(strings, s.Varint()), (CutsceneBindingKind)s.Byte());
            b.SceneObject = new Guid(s.Bytes(16));
            b.ObjectName = stringAt(strings, s.Varint());
            if (version >= 2) b.Prefab = stringAt(strings, s.Varint());
            readTracks(ref s, b.Tracks, strings, curves, version);
        }
        readTracks(ref s, target.Tracks, strings, curves, version);
        if (s.Position != structure.Length) throw new InvalidDataException("The cutscene binary file is broken (structure).");

        // キー
        for (int k = 0; k < chunkCount; k++)
        {
            var chunk = unpack(r.Bytes(sizes[k].Packed), sizes[k].Raw);
            var c = new Reader(chunk);
            int start = k * chunkFrames;
            foreach (var (curve, mode, min, max, interpolation, _) in curves)
            {
                var n = checked((int)c.Varint());
                if (n == 0) continue;
                var frames = new int[n];
                frames[0] = start + c.ZigZag();
                for (int j = 1; j < n; j++) frames[j] = frames[j - 1] + checked((int)c.Varint());
                var interps = new CutsceneInterpolation[n];
                for (int j = 0; j < n; j++) interps[j] = (CutsceneInterpolation)(interpolation == MixedInterpolation ? c.Byte() : interpolation);
                var values = new float[n];
                for (int j = 0; j < n; j++)
                    values[j] = mode == ModeQuantized ? min + (max - min) * (BinaryPrimitives.ReadUInt16LittleEndian(c.Bytes(2)) / 65535f) : c.F32();
                for (int j = 0; j < n; j++)
                {
                    var key = new CutsceneCurveKey(frames[j], values[j], interps[j]);
                    if (key.Interpolation == CutsceneInterpolation.Cubic) { key.InTangent = c.F32(); key.OutTangent = c.F32(); }
                    curve.AddKey(key);
                }
            }
            if (c.Position != chunk.Length) throw new InvalidDataException("The cutscene binary file is broken (chunk).");
        }
        foreach (var (curve, _, _, _, _, count) in curves)
            if (curve.Count != count) throw new InvalidDataException("The cutscene binary file is broken (key count).");
        if (r.Position != payload.Length) throw new InvalidDataException("The cutscene binary file is broken (trailing data).");
        cutscene.ReplaceWith(target);
    }

    private static byte[] unpack(ReadOnlySpan<byte> packed, int rawLength)
    {
        if (rawLength < 0 || rawLength > MaxRawBytes) throw new InvalidDataException("The cutscene binary file is broken (size).");
        if (packed.Length == rawLength) return packed.ToArray();
        var raw = new byte[rawLength];
        if (!BrotliDecoder.TryDecompress(packed, raw, out var written) || written != rawLength) throw new InvalidDataException("The cutscene binary file is broken (decompress).");
        return raw;
    }

    private static void readTracks(ref Reader s, List<CutsceneTrack> tracks, string[] strings, List<(CutsceneCurve, byte, float, float, byte, int)> curves, ushort version)
    {
        var count = checked((int)s.Varint());
        for (int i = 0; i < count; i++)
        {
            var kind = (CutsceneTrackKind)s.Byte();
            var name = stringAt(strings, s.Varint());
            var muted = s.Byte() != 0;
            CutsceneTrack track;
            switch (kind)
            {
            case CutsceneTrackKind.Transform:
            {
                var t = new CutsceneTransformTrack();
                foreach (var c in t.Position.Concat(t.Rotation).Concat(t.Scale)) readCurve(ref s, c, curves);
                track = t;
                break;
            }
            case CutsceneTrackKind.Property:
            {
                var t = new CutscenePropertyTrack { Component = stringAt(strings, s.Varint()), Field = stringAt(strings, s.Varint()), ValueType = (CutscenePropertyType)s.Byte() };
                var n = checked((int)s.Varint());
                if (n > 4) throw new InvalidDataException("The cutscene binary file is broken (channels).");
                t.Channels = new CutsceneCurve[n];
                for (int c = 0; c < n; c++) { t.Channels[c] = new CutsceneCurve(); readCurve(ref s, t.Channels[c], curves); }
                t.FitChannels();
                track = t;
                break;
            }
            case CutsceneTrackKind.Activation:
            {
                var t = new CutsceneActivationTrack();
                var n = checked((int)s.Varint());
                for (int j = 0; j < n; j++) { var start = s.ZigZag(); t.AddSection(start, start + s.ZigZag()); }
                track = t;
                break;
            }
            case CutsceneTrackKind.Event:
            {
                var t = new CutsceneEventTrack();
                var n = checked((int)s.Varint());
                int frame = 0;
                for (int j = 0; j < n; j++)
                {
                    frame += s.ZigZag();
                    t.Keys.Add(new CutsceneEventKey { Frame = frame, Name = stringAt(strings, s.Varint()), Argument = stringAt(strings, s.Varint()) });
                }
                track = t;
                break;
            }
            case CutsceneTrackKind.Animation:
            {
                var t = new CutsceneAnimationTrack();
                var n = checked((int)s.Varint());
                for (int j = 0; j < n; j++)
                {
                    var start = s.ZigZag();
                    var end = start + s.ZigZag();
                    t.AddSection(start, end, stringAt(strings, s.Varint()), s.F32(), s.F32(), s.Byte() != 0);
                }
                track = t;
                break;
            }
            case CutsceneTrackKind.Audio:
            {
                var t = new CutsceneAudioTrack();
                var n = checked((int)s.Varint());
                for (int j = 0; j < n; j++)
                {
                    var start = s.ZigZag();
                    var end = start + s.ZigZag();
                    var sound = stringAt(strings, s.Varint());
                    var volume = s.F32();
                    var flags = version >= 3 ? s.Byte() : (byte)0;
                    if ((flags & 1) != 0) t.AddSpatialSection(start, end, sound, volume, s.F32(), s.F32());   // v4.2
                    else t.AddSection(start, end, sound, volume);
                    if (version >= 4 && (flags & 2) != 0)   // v4.6
                    {
                        var sec = t.Sections[^1];
                        sec.Offset = s.F32(); sec.FadeIn = s.F32(); sec.FadeOut = s.F32();
                        sec.Output = stringAt(strings, s.Varint());
                        sec.Event = stringAt(strings, s.Varint());
                        readCurve(ref s, sec.VolumeCurve, curves);
                    }
                }
                track = t;
                break;
            }
            case CutsceneTrackKind.CameraCut:
            {
                var t = new CutsceneCameraCutTrack();
                var n = checked((int)s.Varint());
                for (int j = 0; j < n; j++)
                {
                    var start = s.ZigZag();
                    var end = start + s.ZigZag();
                    t.AddSection(start, end, stringAt(strings, s.Varint()));
                }
                track = t;
                break;
            }
            case CutsceneTrackKind.SubCutscene:
            {
                var t = new CutsceneSubCutsceneTrack();
                var n = checked((int)s.Varint());
                for (int j = 0; j < n; j++)
                {
                    var start = s.ZigZag();
                    var end = start + s.ZigZag();
                    t.AddSection(start, end, stringAt(strings, s.Varint()), s.F32(), s.F32());
                }
                track = t;
                break;
            }
            case CutsceneTrackKind.SpriteAnimation:
            {
                var t = new CutsceneSpriteAnimationTrack();
                var n = checked((int)s.Varint());
                for (int j = 0; j < n; j++)
                {
                    var start = s.ZigZag();
                    var end = start + s.ZigZag();
                    t.AddSection(start, end, stringAt(strings, s.Varint()), s.F32(), s.F32());
                }
                track = t;
                break;
            }
            case CutsceneTrackKind.Vfx:
            {
                var t = new CutsceneVfxTrack();
                var n = checked((int)s.Varint());
                for (int j = 0; j < n; j++)
                {
                    var start = s.ZigZag();
                    var end = start + s.ZigZag();
                    var startTime = s.F32();
                    var speed = s.F32();
                    t.AddSection(start, end, startTime, speed, s.ZigZag());
                }
                track = t;
                break;
            }
            case CutsceneTrackKind.Fade:
            {
                var t = new CutsceneFadeTrack();
                foreach (var c in t.Color) readCurve(ref s, c, curves);
                track = t;
                break;
            }
            case CutsceneTrackKind.Subtitle:
            {
                var t = new CutsceneSubtitleTrack();
                var n = checked((int)s.Varint());
                for (int j = 0; j < n; j++)
                {
                    var start = s.ZigZag();
                    var end = start + s.ZigZag();
                    t.AddSection(start, end, stringAt(strings, s.Varint()));
                }
                track = t;
                break;
            }
            default:
                throw new InvalidDataException($"The cutscene binary file is broken (track kind {(int)kind}).");
            }
            track.Name = name;
            track.Muted = muted;
            tracks.Add(track);
        }
    }

    private static void readCurve(ref Reader s, CutsceneCurve curve, List<(CutsceneCurve, byte, float, float, byte, int)> curves)
    {
        var count = checked((int)s.Varint());
        byte mode = 0, interpolation = 0;
        float min = 0, max = 0;
        if (count > 0)
        {
            mode = s.Byte();
            if (mode > ModeQuantized) throw new InvalidDataException("The cutscene binary file is broken (curve mode).");
            if (mode == ModeQuantized) { min = s.F32(); max = s.F32(); }
            interpolation = s.Byte();
            if (interpolation > (byte)CutsceneInterpolation.Auto && interpolation != MixedInterpolation) throw new InvalidDataException("The cutscene binary file is broken (interpolation).");
        }
        curves.Add((curve, mode, min, max, interpolation, count));
    }

    private static string stringAt(string[] strings, ulong index) =>
        index < (ulong)strings.Length ? strings[index] : throw new InvalidDataException("The cutscene binary file is broken (string index).");

    // ---------------------------------------------------------------------
    // 小さな道具
    // ---------------------------------------------------------------------

    private static void writeString(Stream s, string? value, List<string> strings, Dictionary<string, int> indices)
    {
        value ??= "";
        if (!indices.TryGetValue(value, out var index))
        {
            index = strings.Count;
            strings.Add(value);
            indices.Add(value, index);
        }
        writeVarint(s, (ulong)index);
    }

    private static void writeVarint(Stream s, ulong value)
    {
        while (value >= 0x80)
        {
            s.WriteByte((byte)(value | 0x80));
            value >>= 7;
        }
        s.WriteByte((byte)value);
    }

    private static void writeZigZag(Stream s, int value) => writeVarint(s, (ulong)(uint)((value << 1) ^ (value >> 31)));

    private static void writeF32(Stream s, float value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(b, value);
        s.Write(b);
    }

    private static void writeU32(Stream s, int value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(b, value);
        s.Write(b);
    }

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _data;
        public int Position;
        public Reader(ReadOnlySpan<byte> data) { _data = data; Position = 0; }

        public byte Byte()
        {
            if (Position >= _data.Length) throw new InvalidDataException("The cutscene binary file is broken (end of data).");
            return _data[Position++];
        }

        public ReadOnlySpan<byte> Bytes(int length)
        {
            if (length < 0 || Position + length > _data.Length) throw new InvalidDataException("The cutscene binary file is broken (end of data).");
            var span = _data.Slice(Position, length);
            Position += length;
            return span;
        }

        public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Bytes(4));
        public int U32() => BinaryPrimitives.ReadInt32LittleEndian(Bytes(4));

        public ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                var b = Byte();
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return value;
            }
            throw new InvalidDataException("The cutscene binary file is broken (varint).");
        }

        public int ZigZag()
        {
            var v = (uint)Varint();
            return (int)(v >> 1) ^ -(int)(v & 1);
        }
    }

    private static ulong scrambleKeyOf(byte[] salt)
    {
        var hash = SHA256.HashData([.. salt, .. "Tsumugi Engine cutscene scramble v1"u8]);
        return BinaryPrimitives.ReadUInt64LittleEndian(hash);
    }

    private static byte[] macOf(byte[] file, byte[] salt)
    {
        var key = SHA256.HashData([.. salt, .. "Tsumugi Engine cutscene check v1"u8]);
        using var hmac = new HMACSHA256(key);
        hmac.TransformBlock(file, 0, MacOffset, null, 0);
        hmac.TransformFinalBlock(file, HeaderSize, file.Length - HeaderSize);
        return hmac.Hash!;
    }
}

public sealed partial class Cutscene
{
    /// <summary>bin (.cutscene.bin の形) にする。options = null は Default (間引き)</summary>
    public byte[] Encode(CutsceneEncodeOptions? options = null) => CutsceneBinary.Encode(this, options);

    /// <summary>bin にする (結果の数も返す)</summary>
    public byte[] Encode(CutsceneEncodeOptions? options, out CutsceneEncodeStats stats) => CutsceneBinary.Encode(this, options, out stats);

    /// <summary>bin からカットシーンを作る (パス無し)。形が違う / 書き換えられている時は InvalidDataException</summary>
    public static Cutscene Decode(ReadOnlySpan<byte> data, string path = "") => CutsceneBinary.Decode(data, path);

    /// <summary>JSON か bin (先頭の印で見分ける) から作る</summary>
    public static Cutscene FromBytes(byte[] data, string path = "")
    {
        if (CutsceneBinary.IsBinary(data)) return CutsceneBinary.Decode(data, path);
        var start = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;   // BOM
        return FromJson(Encoding.UTF8.GetString(data, start, data.Length - start), path);
    }

    /// <summary>中身を other の物に入れ替える (同じインスタンス。Version が上がる)。読み直しの時</summary>
    internal void ReplaceWith(Cutscene other)
    {
        FrameRate = other.FrameRate;
        Length = other.Length;
        Wrap = other.Wrap;
        Bindings.Clear();
        foreach (var b in other.Bindings) { b.Owner = this; Bindings.Add(b); }
        Tracks.Clear();
        Tracks.AddRange(other.Tracks);
        MarkChanged();
    }
}
