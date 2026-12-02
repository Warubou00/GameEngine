using System.Buffers.Binary;
using System.Text;

namespace GameEngine;

// ==========================================================================
// WAV の読み書きと MS-ADPCM のエンコーダー (v4.3 SD3。Build Game で長い WAV を小さくする)
//   - ReadWav    : RIFF/WAVE の PCM (8 / 16 / 24 / 32 bit)、float (32 / 64 bit)、WAVE_FORMAT_EXTENSIBLE → 16 bit の交互の並び。
//                  smpl チャンクの最初のループ (開始 / 終わり + 1) も読む
//   - EncodeAdpcm : MS-ADPCM (係数 7 組 + 4 bit の差分。モノラル / ステレオ) の wav にする。1 ブロック 512 サンプル (blockAlign = 262 × ch)
//                  ブロックごとに 7 つの係数と最初の delta の候補を全部試し、誤差の一番小さい物を選ぶ
//   - WritePcm16  : 16 bit PCM の wav (ForceMono の時)
//   ループ点 (smpl) は書き出す wav にも書く。拡張子は .wav のまま
// ==========================================================================
public static class AdpcmEncoder
{
    public const int SamplesPerBlock = 512;

    // MS-ADPCM の標準の係数 / 適応の表 (C++ の msAdpcm.cpp と同じ)
    private static readonly int[] Coef1 = { 256, 512, 0, 192, 240, 460, 392 };
    private static readonly int[] Coef2 = { 0, -256, 0, 64, 0, -208, -232 };
    private static readonly int[] Adaptation = { 230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230 };

    /// <summary>読んだ WAV (16 bit の交互の並び)</summary>
    public sealed class WavData
    {
        public short[] Samples = Array.Empty<short>();
        public int  Channels;
        public int  SampleRate;
        public int  BitsPerSample;   // 元の
        public bool Float;
        public long Frames => Channels > 0 ? Samples.Length / Channels : 0;
        public long LoopStart, LoopEnd;   // フレーム (LoopEnd 0 = 無し。終わりは含まない)
        public double Seconds => SampleRate > 0 ? (double)Frames / SampleRate : 0.0;
    }

    /// <summary>
    /// WAV を読む (PCM / float だけ。ADPCM / xWMA などは null で error に理由)
    /// </summary>
    public static WavData? ReadWav(byte[] file, out string? error)
    {
        error = null;
        var span = file.AsSpan();
        if (span.Length < 12 || !span[..4].SequenceEqual("RIFF"u8) || !span.Slice(8, 4).SequenceEqual("WAVE"u8)) { error = "not a RIFF/WAVE file"; return null; }
        int format = -1, channels = 0, rate = 0, bits = 0, blockAlign = 0;
        int dataOffset = -1, dataSize = 0;
        long loopStart = 0, loopEnd = 0;
        var at = 12;
        while (at + 8 <= span.Length)
        {
            var id = span.Slice(at, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(at + 4, 4));
            var body = at + 8;
            var available = (int)Math.Min(size, (uint)(span.Length - body));
            if (id.SequenceEqual("fmt "u8) && available >= 16)
            {
                format     = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(body, 2));
                channels   = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(body + 2, 2));
                rate       = (int)BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(body + 4, 4));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(body + 12, 2));
                bits       = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(body + 14, 2));
                // WAVE_FORMAT_EXTENSIBLE : SubFormat の最初の 2 バイトが形式
                if (format == 0xFFFE && available >= 40) format = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(body + 24, 2));
            }
            else if (id.SequenceEqual("data"u8))
            {
                dataOffset = body;
                dataSize = available;
            }
            else if (id.SequenceEqual("smpl"u8) && available >= 36)
            {
                var loops = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(body + 28, 4));
                if (loops > 0 && available >= 36 + 24)
                {
                    var start = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(body + 36 + 8, 4));
                    var end   = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(body + 36 + 12, 4));
                    if (end >= start) { loopStart = start; loopEnd = (long)end + 1; }
                }
            }
            at = body + (int)Math.Min(size, int.MaxValue - body - 1) + (int)(size & 1);
            if (size > (uint)(span.Length - body)) break;
        }
        if (format < 0) { error = "no fmt chunk"; return null; }
        if (dataOffset < 0) { error = "no data chunk"; return null; }
        var isFloat = format == 3;
        if (format != 1 && !isFloat) { error = format == 2 ? "already MS-ADPCM" : $"format 0x{format:X4} is not PCM"; return null; }
        if (channels <= 0 || rate <= 0) { error = "bad fmt"; return null; }
        var bytes = bits / 8;
        if (bits % 8 != 0 || bytes < 1 || bytes > 8 || (isFloat && bytes != 4 && bytes != 8) || (!isFloat && bytes > 4) || blockAlign < channels * bytes) { error = $"unsupported {bits} bit"; return null; }

        var frames = dataSize / blockAlign;
        var samples = new short[(long)frames * channels];
        var data = span.Slice(dataOffset, frames * blockAlign);
        var n = 0;
        for (int f = 0; f < frames; f++)
        {
            var frame = data.Slice(f * blockAlign);
            for (int c = 0; c < channels; c++)
            {
                var s = frame.Slice(c * bytes, bytes);
                samples[n++] = (isFloat, bytes) switch
                {
                    (true, 4)  => toShort(BinaryPrimitives.ReadSingleLittleEndian(s)),
                    (true, _)  => toShort((float)BinaryPrimitives.ReadDoubleLittleEndian(s)),
                    (_, 1)     => (short)((s[0] - 128) << 8),
                    (_, 2)     => BinaryPrimitives.ReadInt16LittleEndian(s),
                    (_, 3)     => (short)(s[2] << 8 | s[1]),
                    _          => (short)(BinaryPrimitives.ReadInt32LittleEndian(s) >> 16),
                };
            }
        }
        if (loopEnd > frames) loopEnd = frames;
        if (loopStart >= loopEnd) loopStart = loopEnd = 0;
        return new WavData { Samples = samples, Channels = channels, SampleRate = rate, BitsPerSample = bits, Float = isFloat, LoopStart = loopStart, LoopEnd = loopEnd };
    }

    private static short toShort(float v)
    {
        if (float.IsNaN(v)) return 0;
        return (short)Math.Clamp((int)MathF.Round(v * 32767.0f), short.MinValue, short.MaxValue);
    }

    /// <summary>モノラルにする (全部のチャンネルの平均)</summary>
    public static WavData ToMono(WavData wav)
    {
        if (wav.Channels <= 1) return wav;
        var frames = (int)wav.Frames;
        var mono = new short[frames];
        for (int f = 0; f < frames; f++)
        {
            var sum = 0;
            for (int c = 0; c < wav.Channels; c++) sum += wav.Samples[f * wav.Channels + c];
            mono[f] = (short)(sum / wav.Channels);
        }
        return new WavData { Samples = mono, Channels = 1, SampleRate = wav.SampleRate, BitsPerSample = 16, LoopStart = wav.LoopStart, LoopEnd = wav.LoopEnd };
    }

    /// <summary>16 bit PCM の wav</summary>
    public static byte[] WritePcm16(WavData wav)
    {
        var fmt = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(0), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(2), (ushort)wav.Channels);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(4), (uint)wav.SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(8), (uint)(wav.SampleRate * wav.Channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12), (ushort)(wav.Channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(14), 16);
        var data = new byte[wav.Samples.Length * 2];
        for (int i = 0; i < wav.Samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), wav.Samples[i]);
        return riff(fmt, null, data, wav);
    }

    /// <summary>MS-ADPCM の wav にする (モノラル / ステレオだけ。3 チャンネル以上は例外)</summary>
    public static byte[] EncodeAdpcm(WavData wav)
    {
        var channels = wav.Channels;
        if (channels is < 1 or > 2) throw new NotSupportedException($"MS-ADPCM supports 1 or 2 channels ({channels})");
        var blockAlign = (7 + (SamplesPerBlock - 2) / 2) * channels;   // 262 × ch
        var frames = wav.Frames;
        var blocks = (int)((frames + SamplesPerBlock - 1) / SamplesPerBlock);
        var data = new byte[(long)blocks * blockAlign];
        var input = new short[SamplesPerBlock * channels];
        var nibbles = new byte[channels][];
        for (int c = 0; c < channels; c++) nibbles[c] = new byte[SamplesPerBlock];
        var scratch = new byte[SamplesPerBlock];
        var header = new (int Predictor, int Delta, short Samp1, short Samp2)[channels];

        for (int b = 0; b < blocks; b++)
        {
            // 最後のブロックの足りない所は最後の値で埋める (fact のサンプル数で切られる)
            var first = (long)b * SamplesPerBlock;
            for (int i = 0; i < SamplesPerBlock; i++)
            {
                var f = Math.Min(first + i, frames - 1);
                for (int c = 0; c < channels; c++) input[i * channels + c] = frames > 0 ? wav.Samples[f * channels + c] : (short)0;
            }
            for (int c = 0; c < channels; c++) header[c] = encodeChannel(input, channels, c, nibbles[c], scratch);

            var block = data.AsSpan(b * blockAlign, blockAlign);
            var p = 0;
            for (int c = 0; c < channels; c++) block[p++] = (byte)header[c].Predictor;
            for (int c = 0; c < channels; c++) { BinaryPrimitives.WriteInt16LittleEndian(block[p..], (short)header[c].Delta); p += 2; }
            for (int c = 0; c < channels; c++) { BinaryPrimitives.WriteInt16LittleEndian(block[p..], header[c].Samp1); p += 2; }
            for (int c = 0; c < channels; c++) { BinaryPrimitives.WriteInt16LittleEndian(block[p..], header[c].Samp2); p += 2; }
            // サンプル 2 以降の 4 bit。ステレオは (ch0 = 上の 4 bit, ch1 = 下の 4 bit)、モノラルは 2 サンプルで 1 バイト (先が上)
            if (channels == 2)
            {
                for (int i = 2; i < SamplesPerBlock; i++) block[p++] = (byte)(nibbles[0][i] << 4 | nibbles[1][i]);
            }
            else
            {
                for (int i = 2; i < SamplesPerBlock; i += 2) block[p++] = (byte)(nibbles[0][i] << 4 | nibbles[0][i + 1]);
            }
        }

        // fmt : ADPCMWAVEFORMAT (WAVEFORMATEX 18 + 32)
        var fmt = new byte[50];
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(0), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(4), (uint)wav.SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(8), (uint)((long)wav.SampleRate * blockAlign / SamplesPerBlock));
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12), (ushort)blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(14), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(16), 32);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(18), SamplesPerBlock);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(20), 7);
        for (int i = 0; i < 7; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(fmt.AsSpan(22 + i * 4), (short)Coef1[i]);
            BinaryPrimitives.WriteInt16LittleEndian(fmt.AsSpan(24 + i * 4), (short)Coef2[i]);
        }
        var fact = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(fact, (uint)frames);
        return riff(fmt, fact, data, wav);
    }

    // 1 ブロックの 1 チャンネル : 係数 7 つ × 最初の delta の候補を試し、二乗誤差の一番小さい物
    private static (int, int, short, short) encodeChannel(short[] input, int channels, int channel, byte[] best, byte[] scratch)
    {
        int s(int i) => input[i * channels + channel];
        var bestError = long.MaxValue;
        (int, int, short, short) bestHeader = default;
        for (int predictor = 0; predictor < 7; predictor++)
        {
            // 最初の delta の目安 : 最初の数サンプルの予測の誤差の平均 / 2
            long sum = 0;
            for (int i = 2; i < 6; i++) sum += Math.Abs(s(i) - ((s(i - 1) * Coef1[predictor] + s(i - 2) * Coef2[predictor]) >> 8));
            var guess = (int)Math.Max(16, sum / 4 / 2);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var delta = Math.Clamp(attempt == 0 ? guess / 2 : attempt == 1 ? guess : guess * 2, 16, short.MaxValue);
                var error = encodeTry(input, channels, channel, predictor, delta, scratch, bestError);
                if (error >= bestError) continue;
                bestError = error;
                bestHeader = (predictor, delta, (short)s(1), (short)s(0));
                Array.Copy(scratch, best, SamplesPerBlock);
            }
        }
        return bestHeader;
    }

    // 試しに符号にする (C++ の解凍と同じ計算で戻して誤差を足す)。limit を超えたら止める
    private static long encodeTry(short[] input, int channels, int channel, int predictor, int delta, byte[] output, long limit)
    {
        int samp1 = input[1 * channels + channel], samp2 = input[channel];
        var c1 = Coef1[predictor];
        var c2 = Coef2[predictor];
        long error = 0;
        for (int i = 2; i < SamplesPerBlock; i++)
        {
            var target = input[i * channels + channel];
            var predicted = (samp1 * c1 + samp2 * c2) >> 8;
            var diff = target - predicted;
            // 四捨五入で 4 bit (-8..7)
            var code = diff >= 0 ? (diff + delta / 2) / delta : -((-diff + delta / 2) / delta);
            code = Math.Clamp(code, -8, 7);
            var value = Math.Clamp(predicted + code * delta, short.MinValue, short.MaxValue);
            var e = target - value;
            error += (long)e * e;
            if (error >= limit) return error;
            output[i] = (byte)(code & 0x0F);
            samp2 = samp1;
            samp1 = value;
            delta = Math.Max(16, Adaptation[code & 0x0F] * delta >> 8);
        }
        return error;
    }

    /// <summary>
    /// Build Game : 取り込みの設定 (buildFormat / forceMono) に合わせて WAV を変える。変えない時は null (OGG / 読めない形 / PCM のまま)
    ///   buildFormat Auto : Stream で読む WAV (読み方 Auto なら 10 秒より長い物) だけ MS-ADPCM。Adpcm : 全部の WAV。Original : 変えない
    ///   forceMono : モノラルにする (ADPCM にしない時は 16 bit PCM で書く)
    ///   description に結果 (例 "PCM 16 bit 2ch -> MS-ADPCM")、warning に変えられなかった理由
    /// </summary>
    public static byte[]? ConvertForBuild(string fileName, byte[] file, SoundImportSettings settings, out string description, out string? warning)
    {
        description = "as is";
        warning = null;
        if (!fileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) return null;
        var wav = ReadWav(file, out var error);
        if (wav == null) { description = $"as is ({error})"; return null; }
        var loadType = settings.LoadType == SoundLoadType.Auto
            ? (wav.Seconds > SoundImportSettings.AutoStreamSeconds ? SoundLoadType.Stream : SoundLoadType.Decompress)
            : settings.LoadType;
        var adpcm = settings.BuildFormat == SoundBuildFormat.Adpcm || (settings.BuildFormat == SoundBuildFormat.Auto && loadType == SoundLoadType.Stream);
        var mono = settings.ForceMono && wav.Channels > 1;
        var source = $"{(wav.Float ? "Float" : "PCM")} {wav.BitsPerSample} bit {wav.Channels}ch";
        if (mono) wav = ToMono(wav);
        if (adpcm && wav.Channels > 2)
        {
            warning = $"{fileName} : MS-ADPCM supports 1 or 2 channels ({wav.Channels}). Kept as PCM";
            adpcm = false;
        }
        if (!adpcm && !mono) return null;
        description = $"{source} -> {(adpcm ? "MS-ADPCM" : "PCM 16 bit")} {wav.Channels}ch";
        return adpcm ? EncodeAdpcm(wav) : WritePcm16(wav);
    }

    // RIFF/WAVE を組み立てる (fmt / fact / data / smpl)
    private static byte[] riff(byte[] fmt, byte[]? fact, byte[] data, WavData wav)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write("RIFF"u8);
        writer.Write(0u);
        writer.Write("WAVE"u8);
        void chunk(ReadOnlySpan<byte> id, byte[] body)
        {
            writer.Write(id);
            writer.Write((uint)body.Length);
            writer.Write(body);
            if ((body.Length & 1) != 0) writer.Write((byte)0);
        }
        chunk("fmt "u8, fmt);
        if (fact != null) chunk("fact"u8, fact);
        chunk("data"u8, data);
        if (wav.LoopEnd > wav.LoopStart)
        {
            var smpl = new byte[36 + 24];
            BinaryPrimitives.WriteUInt32LittleEndian(smpl.AsSpan(8), (uint)(1_000_000_000L / Math.Max(1, wav.SampleRate)));   // サンプルの間 (ns)
            BinaryPrimitives.WriteUInt32LittleEndian(smpl.AsSpan(12), 60);                                                    // MIDI の音 (C4)
            BinaryPrimitives.WriteUInt32LittleEndian(smpl.AsSpan(28), 1);                                                     // ループの数
            BinaryPrimitives.WriteUInt32LittleEndian(smpl.AsSpan(36 + 8), (uint)wav.LoopStart);
            BinaryPrimitives.WriteUInt32LittleEndian(smpl.AsSpan(36 + 12), (uint)(wav.LoopEnd - 1));   // 終わりを含む
            chunk("smpl"u8, smpl);
        }
        writer.Flush();
        var result = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }
}
