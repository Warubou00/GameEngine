using System.Numerics;
using System.Text;

namespace GameEngine.Editor;

// ==========================================================================
// テスト用の小さい Ogg Vorbis のエンコーダー (v4.3 SD3。audio-formats / audio-stream / vorbis-bench の素材をテストの中で作る)
//   Windows には OGG を作る物が無く、外の音を入れずに済むように自分で作る。音質より「仕様どおりで、デコーダーの色々な所を通る」ことが目的
//   - ブロック 256 / 2048 (長いブロックの間に短いブロックの列を入れる。窓の切り替え (前 / 次の印) も通る)
//   - floor 1 (位置の多い点 + 予測からの差) / 残り (residue) 0・1・2 を選べる / 2 段のカスケード (8 刻み + 1 刻み) / 分類の本
//   - ステレオは square polar の結合 (coupling)
//   - 本 (codebook) は長さが 2 種類の完全な木 (Huffman) と、格子 (lookup 1) の VQ
//   - ページは PageBytes ごと (パケットがページをまたぐ事もある)。最後のページの granule で終わりを切る / LOOPSTART・LOOPLENGTH のコメント
//   ※エントロピーは詰めていないので大きい (PCM の 1/2〜1/3 程度)。本番の音を作る物ではない
// ==========================================================================
internal static class VorbisTestEncoder
{
    public sealed class Options
    {
        public int  ResidueType = -1;          // -1 = ステレオ 2 / モノラル 1
        public bool Coupling = true;            // ステレオの結合
        public bool ShortBlocks = true;         // 長いブロック 20 個ごとに短いブロック 8 個
        public long LoopStart = -1;             // >= 0 なら LOOPSTART / LOOPLENGTH のコメントを書く
        public long LoopLength = -1;
        public int  PageBytes = 4096;
        public float Scale = 24.0f;             // floor に対する残りの大きさ (大きいほど細かい)
    }

    private const int ShortSize = 256, LongSize = 2048;
    private const int ResidueLimit = 30;

    // ---------------------------------------------------------------------
    // ビットを書く (Vorbis は下位のビットから詰める)
    // ---------------------------------------------------------------------
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = new();
        private uint _current;
        private int _bits;

        public void Write(uint value, int bits)
        {
            for (int i = 0; i < bits; i++)
            {
                _current |= ((value >> i) & 1u) << _bits;
                if (++_bits == 8) { _bytes.Add((byte)_current); _current = 0; _bits = 0; }
            }
        }
        public void Write(int value, int bits) => Write((uint)value, bits);
        public void WriteBytes(ReadOnlySpan<byte> bytes) { foreach (var b in bytes) Write(b, 8); }
        // Huffman の符号 (先に読むビット = 上位のビット)
        public void WriteCode(uint code, int length)
        {
            for (int b = length - 1; b >= 0; b--) Write((code >> b) & 1u, 1);
        }
        public byte[] ToArray()
        {
            var result = new List<byte>(_bytes);
            if (_bits > 0) result.Add((byte)_current);
            return result.ToArray();
        }
    }

    // ---------------------------------------------------------------------
    // 本 (codebook)
    // ---------------------------------------------------------------------
    private sealed class Codebook
    {
        public int Dim, Entries;
        public int[] Lengths = Array.Empty<int>();
        public uint[] Codes = Array.Empty<uint>();
        public int Lookup;            // 0 / 1
        public float Min, Delta;
        public int ValueBits, Values; // lookup 1 : 値の数 (Values^Dim = Entries)

        public static Codebook Create(int dim, int entries, int lookup = 0, float min = 0, float delta = 0, int values = 0)
        {
            var book = new Codebook { Dim = dim, Entries = entries, Lookup = lookup, Min = min, Delta = delta, Values = values };
            // 完全な木 : 長さ k と k+1 の 2 種類 (短い物を先に)
            var k = 0;
            while ((1 << (k + 1)) <= entries) k++;
            book.Lengths = new int[entries];
            var shorter = (1 << k) == entries ? entries : (1 << (k + 1)) - entries;
            for (int i = 0; i < entries; i++) book.Lengths[i] = i < shorter ? k : k + 1;
            book.Codes = makeWords(book.Lengths);
            if (lookup == 1)
            {
                book.ValueBits = 1;
                while ((1 << book.ValueBits) < values) book.ValueBits++;
            }
            return book;
        }

        // 仕様 (libvorbis の _make_words) と同じ順番で符号を割り当てる
        private static uint[] makeWords(int[] lengths)
        {
            var marker = new uint[33];
            var codes = new uint[lengths.Length];
            for (int i = 0; i < lengths.Length; i++)
            {
                var length = lengths[i];
                var entry = marker[length];
                if (length < 32 && (entry >> length) != 0) throw new InvalidOperationException("over-populated codebook");
                codes[i] = entry;
                for (int j = length; j > 0; j--)
                {
                    if ((marker[j] & 1) != 0)
                    {
                        if (j == 1) marker[1]++;
                        else marker[j] = marker[j - 1] << 1;
                        break;
                    }
                    marker[j]++;
                }
                for (int j = length + 1; j < 33; j++)
                {
                    if ((marker[j] >> 1) == entry) { entry = marker[j]; marker[j] = marker[j - 1] << 1; }
                    else break;
                }
            }
            return codes;
        }

        public void Put(BitWriter w, int entry) => w.WriteCode(Codes[entry], Lengths[entry]);

        public void WriteHeader(BitWriter w)
        {
            w.Write(0x564342, 24);
            w.Write(Dim, 16);
            w.Write(Entries, 24);
            w.Write(0, 1);   // ordered
            w.Write(0, 1);   // sparse
            foreach (var length in Lengths) w.Write(length - 1, 5);
            w.Write(Lookup, 4);
            if (Lookup == 1)
            {
                w.Write(float32Pack(Min), 32);
                w.Write(float32Pack(Delta), 32);
                w.Write(ValueBits - 1, 4);
                w.Write(0, 1);   // sequence_p
                for (int i = 0; i < Values; i++) w.Write(i, ValueBits);
            }
        }

        // Vorbis の float (仮数 21 bit / 指数 10 bit)
        private static uint float32Pack(float value)
        {
            if (value == 0) return 0;
            uint sign = 0;
            double v = value;
            if (v < 0) { sign = 0x80000000u; v = -v; }
            var exp = (int)Math.Floor(Math.Log2(v) + 0.001);
            var mant = (uint)Math.Round(Math.ScaleB(v, 20 - exp));
            return sign | (uint)((exp + 768) << 21) | mant;
        }
    }

    // ---------------------------------------------------------------------
    // floor 1 の設定 (ブロックの大きさごと)
    // ---------------------------------------------------------------------
    private sealed class FloorConfig
    {
        public int RangeBits;
        public int[] X = Array.Empty<int>();       // 0, 2^RangeBits, 残り (増える順)
        public int[] Low = Array.Empty<int>(), High = Array.Empty<int>();
        public int[] Sorted = Array.Empty<int>();  // X の小さい順の番号

        public static FloorConfig Create(int rangeBits, int[] extra)
        {
            var f = new FloorConfig { RangeBits = rangeBits };
            f.X = new[] { 0, 1 << rangeBits }.Concat(extra).ToArray();
            var n = f.X.Length;
            f.Low = new int[n];
            f.High = new int[n];
            for (int i = 2; i < n; i++)
            {
                int low = 0, high = 1;
                for (int j = 0; j < i; j++)
                {
                    if (f.X[j] < f.X[i] && f.X[j] > f.X[low]) low = j;
                    if (f.X[j] > f.X[i] && f.X[j] < f.X[high]) high = j;
                }
                f.Low[i] = low;
                f.High[i] = high;
            }
            f.Sorted = Enumerable.Range(0, n).OrderBy(i => f.X[i]).ToArray();
            return f;
        }

        public void WriteHeader(BitWriter w, int yBook)
        {
            var partitions = X.Length - 2;
            w.Write(1, 16);            // floor type 1
            w.Write(partitions, 5);
            for (int i = 0; i < partitions; i++) w.Write(0, 4);   // 全部 class 0
            w.Write(0, 3);             // class 0 : dim 1
            w.Write(0, 2);             // subclasses 0
            w.Write(yBook + 1, 8);     // subclass book
            w.Write(0, 2);             // multiplier 1 (range 256)
            w.Write(RangeBits, 4);
            for (int i = 2; i < X.Length; i++) w.Write(X[i], RangeBits);
        }
    }

    private static readonly float[] FloorTable = makeFloorTable();
    private static float[] makeFloorTable()
    {
        var table = new float[256];
        const double first = 1.0649863e-07;
        for (int i = 0; i < 256; i++) table[i] = (float)(first * Math.Pow(1.0 / first, i / 255.0));
        table[255] = 1.0f;
        return table;
    }

    private static int renderPoint(int x0, int y0, int x1, int y1, int x)
    {
        var dy = y1 - y0;
        var adx = x1 - x0;
        var ady = Math.Abs(dy);
        var off = ady * (x - x0) / adx;
        return dy < 0 ? y0 - off : y0 + off;
    }

    private static void renderLine(int x0, int y0, int x1, int y1, int[] v, int n)
    {
        var dy = y1 - y0;
        var adx = x1 - x0;
        var ady = Math.Abs(dy);
        var b = dy / adx;
        var sy = dy < 0 ? b - 1 : b + 1;
        var x = x0;
        var y = y0;
        var err = 0;
        ady -= Math.Abs(b) * adx;
        if (x < n) v[x] = y;
        for (x = x0 + 1; x < x1; x++)
        {
            err += ady;
            if (err >= adx) { err -= adx; y += sy; }
            else y += b;
            if (x < n) v[x] = y;
        }
    }

    // 仕様の「値 → 最終の Y」(range 256)
    private static int decodeY(int predicted, int val)
    {
        const int range = 256;
        var highroom = range - predicted;
        var lowroom = predicted;
        var room = highroom < lowroom ? highroom * 2 : lowroom * 2;
        if (val == 0) return predicted;
        if (val >= room) return highroom > lowroom ? val - lowroom + predicted : predicted - val + highroom - 1;
        return (val & 1) != 0 ? predicted - (val + 1) / 2 : predicted + val / 2;
    }

    // ---------------------------------------------------------------------
    // MDCT (そのまま計算する。表を作って Vector で掛ける)
    // ---------------------------------------------------------------------
    private sealed class Transform
    {
        public readonly int N;
        public readonly float[] Cos;   // [k][j] (n/2 × n)
        public Transform(int n)
        {
            N = n;
            Cos = new float[n / 2 * n];
            for (int k = 0; k < n / 2; k++)
                for (int j = 0; j < n; j++)
                    Cos[k * n + j] = (float)(4.0 / n * Math.Cos(2.0 * Math.PI / n * (j + 0.5 + n / 4.0) * (k + 0.5)));
        }
        public void Forward(float[] input, float[] output)
        {
            var width = Vector<float>.Count;
            for (int k = 0; k < N / 2; k++)
            {
                var row = Cos.AsSpan(k * N, N);
                var sum = Vector<float>.Zero;
                int j = 0;
                for (; j + width <= N; j += width) sum += new Vector<float>(row.Slice(j, width)) * new Vector<float>(input, j);
                var total = Vector.Dot(sum, Vector<float>.One);
                for (; j < N; j++) total += row[j] * input[j];
                output[k] = total;
            }
        }
    }

    private static float slope(int i, int n) => (float)Math.Sin(Math.PI / 2 * Math.Pow(Math.Sin((i + 0.5) / n * Math.PI / 2), 2));

    // 仕様の窓 (長いブロックは前 / 次が短いと端を短くする)
    private static float[] window(int n, bool longBlock, bool prevLong, bool nextLong)
    {
        var w = new float[n];
        int leftStart, leftEnd, leftN, rightStart, rightEnd, rightN;
        if (longBlock && !prevLong) { leftStart = n / 4 - ShortSize / 4; leftEnd = n / 4 + ShortSize / 4; leftN = ShortSize / 2; }
        else { leftStart = 0; leftEnd = n / 2; leftN = n / 2; }
        if (longBlock && !nextLong) { rightStart = n * 3 / 4 - ShortSize / 4; rightEnd = n * 3 / 4 + ShortSize / 4; rightN = ShortSize / 2; }
        else { rightStart = n / 2; rightEnd = n; rightN = n / 2; }
        for (int i = 0; i < n; i++)
        {
            if (i < leftStart) w[i] = 0;
            else if (i < leftEnd) w[i] = slope(i - leftStart, leftN);
            else if (i < rightStart) w[i] = 1;
            else if (i < rightEnd) w[i] = slope(rightN - 1 - (i - rightStart), rightN);
            else w[i] = 0;
        }
        return w;
    }

    // ---------------------------------------------------------------------
    // 作る
    // ---------------------------------------------------------------------

    /// <summary>float (チャンネルを交互に。-1〜1) を Ogg Vorbis にする</summary>
    public static byte[] Encode(float[] interleaved, int channels, int sampleRate, Options? options = null)
    {
        options ??= new Options();
        if (channels is < 1 or > 2) throw new ArgumentException("1 or 2 channels");
        var residueType = options.ResidueType >= 0 ? options.ResidueType : channels == 2 ? 2 : 1;
        var coupling = channels == 2 && options.Coupling;
        long frames = interleaved.Length / channels;

        // 本 : 0 = floor の Y (256)、1 = 分類 (2 分類 × 2)、2 = 1 段目 (-56..56 の 8 刻み)、3 = 2 段目 (-4..4)
        var yBook = Codebook.Create(1, 256);
        var classBook = Codebook.Create(2, 4);
        var coarse = Codebook.Create(2, 225, 1, -56, 8, 15);
        var fine = Codebook.Create(2, 81, 1, -4, 1, 9);
        var books = new[] { yBook, classBook, coarse, fine };
        var floors = new[]
        {
            FloorConfig.Create(7, new[] { 1, 2, 4, 8, 12, 16, 24, 32, 48, 64, 80, 96, 112 }),
            FloorConfig.Create(10, new[] { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256, 320, 384, 448, 512, 640, 768, 896 }),
        };
        var partitionSize = new[] { 16, 32 };

        // ---------- ヘッダー 3 つ ----------
        var id = new BitWriter();
        id.Write(1, 8); id.WriteBytes("vorbis"u8);
        id.Write(0, 32); id.Write(channels, 8); id.Write((uint)sampleRate, 32);
        id.Write(0, 32); id.Write(0, 32); id.Write(0, 32);
        id.Write(8, 4); id.Write(11, 4); id.Write(1, 1);

        var comment = new BitWriter();
        comment.Write(3, 8); comment.WriteBytes("vorbis"u8);
        var vendor = Encoding.UTF8.GetBytes("Tsumugi Engine test encoder");
        comment.Write(vendor.Length, 32); comment.WriteBytes(vendor);
        var comments = new List<string> { "TITLE=test tone" };
        if (options.LoopStart >= 0 && options.LoopLength > 0) { comments.Add($"LOOPSTART={options.LoopStart}"); comments.Add($"LOOPLENGTH={options.LoopLength}"); }
        comment.Write(comments.Count, 32);
        foreach (var c in comments) { var b = Encoding.UTF8.GetBytes(c); comment.Write(b.Length, 32); comment.WriteBytes(b); }
        comment.Write(1, 1);

        var setup = new BitWriter();
        setup.Write(5, 8); setup.WriteBytes("vorbis"u8);
        setup.Write(books.Length - 1, 8);
        foreach (var book in books) book.WriteHeader(setup);
        setup.Write(0, 6); setup.Write(0, 16);                       // time
        setup.Write(floors.Length - 1, 6);
        foreach (var floor in floors) floor.WriteHeader(setup, 0);
        setup.Write(1, 6);                                           // residue 2 つ
        for (int r = 0; r < 2; r++)
        {
            var n = r == 0 ? ShortSize : LongSize;
            setup.Write(residueType, 16);
            setup.Write(0, 24);
            setup.Write((residueType == 2 ? channels : 1) * n / 2, 24);
            setup.Write(partitionSize[r] - 1, 24);
            setup.Write(1, 6);                                       // 分類 2 つ
            setup.Write(1, 8);                                       // 分類の本
            setup.Write(0, 3); setup.Write(0, 1);                    // class 0 : 何も無い
            setup.Write(3, 3); setup.Write(0, 1);                    // class 1 : 1 段目 + 2 段目
            setup.Write(2, 8); setup.Write(3, 8);
        }
        setup.Write(1, 6);                                           // mapping 2 つ
        for (int m = 0; m < 2; m++)
        {
            setup.Write(0, 16);
            setup.Write(0, 1);                                       // submap 1 つ
            if (coupling) { setup.Write(1, 1); setup.Write(0, 8); setup.Write(0, 1); setup.Write(1, 1); }
            else setup.Write(0, 1);
            setup.Write(0, 2);
            setup.Write(0, 8); setup.Write(m, 8); setup.Write(m, 8); // time / floor / residue
        }
        setup.Write(1, 6);                                           // mode 2 つ
        for (int m = 0; m < 2; m++) { setup.Write(m, 1); setup.Write(0, 16); setup.Write(0, 16); setup.Write(m, 8); }
        setup.Write(1, 1);

        // ---------- ブロックの並び ----------
        var sizes = new List<int>();
        var centers = new List<long>();
        long center = 0;
        var longRun = 0;
        while (true)
        {
            var size = LongSize;
            if (options.ShortBlocks && sizes.Count > 0 && longRun >= 20) { size = ShortSize; }
            if (size == ShortSize)
            {
                for (int s = 0; s < 8; s++)
                {
                    if (sizes.Count > 0) center += sizes[^1] / 4 + ShortSize / 4;
                    sizes.Add(ShortSize); centers.Add(center);
                }
                longRun = 0;
            }
            else
            {
                if (sizes.Count > 0) center += sizes[^1] / 4 + LongSize / 4;
                sizes.Add(LongSize); centers.Add(center);
                longRun++;
            }
            if (centers[^1] >= frames && sizes.Count >= 2) break;
        }
        // 終わりを越えた短いブロックの残りは捨てる (granule が終わりより先に frames にならないように)
        var end = centers.FindIndex(c => c >= frames);
        if (end >= 1 && end + 1 < sizes.Count) { sizes.RemoveRange(end + 1, sizes.Count - end - 1); centers.RemoveRange(end + 1, centers.Count - end - 1); }

        // ---------- 音のパケット ----------
        var transforms = new Dictionary<int, Transform> { [ShortSize] = new Transform(ShortSize), [LongSize] = new Transform(LongSize) };
        var packets = new List<(byte[] Data, long Granule)>
        {
            (id.ToArray(), 0), (comment.ToArray(), 0), (setup.ToArray(), 0),
        };
        var input = new float[LongSize];
        var spectrum = new float[channels][];
        var residues = new int[channels][];
        for (int c = 0; c < channels; c++) { spectrum[c] = new float[LongSize / 2]; residues[c] = new int[LongSize / 2]; }
        var floorCurve = new int[LongSize / 2];
        for (int b = 0; b < sizes.Count; b++)
        {
            var n = sizes[b];
            var isLong = n == LongSize;
            var prevLong = b == 0 ? isLong : sizes[b - 1] == LongSize;
            var nextLong = b == sizes.Count - 1 ? isLong : sizes[b + 1] == LongSize;
            var w = window(n, isLong, prevLong, nextLong);
            var floor = floors[isLong ? 1 : 0];
            var start = centers[b] - n / 2;
            var packet = new BitWriter();
            packet.Write(0, 1);
            packet.Write(isLong ? 1 : 0, 1);
            if (isLong) { packet.Write(prevLong ? 1 : 0, 1); packet.Write(nextLong ? 1 : 0, 1); }

            var used = new bool[channels];
            for (int c = 0; c < channels; c++)
            {
                for (int j = 0; j < n; j++)
                {
                    var t = start + j;
                    input[j] = t >= 0 && t < frames ? interleaved[t * channels + c] * w[j] : 0.0f;
                }
                var x = spectrum[c];
                transforms[n].Forward(input, x);
                var half = n / 2;
                var peak = 0.0f;
                for (int k = 0; k < half; k++) peak = MathF.Max(peak, MathF.Abs(x[k]));
                used[c] = peak > 1e-9f;
                Array.Clear(residues[c]);
                if (!used[c]) { packet.Write(0, 1); continue; }

                // floor : 点ごとに、隣の点までの最大 / Scale を下回らない一番小さい Y
                var count = floor.X.Length;
                var target = new int[count];
                for (int s = 0; s < count; s++)
                {
                    var i = floor.Sorted[s];
                    var from = s > 0 ? floor.X[floor.Sorted[s - 1]] : 0;
                    var to = s < count - 1 ? floor.X[floor.Sorted[s + 1]] : half;
                    var m = 0.0f;
                    for (int k = Math.Max(0, from); k < Math.Min(half, to + 1); k++) m = MathF.Max(m, MathF.Abs(x[k]));
                    var need = m / options.Scale;
                    var y = 0;
                    while (y < 255 && FloorTable[y] < need) y++;
                    target[i] = y;
                }
                var finalY = new int[count];
                var values = new int[count];
                var flag = new bool[count];
                finalY[0] = values[0] = target[0];
                finalY[1] = values[1] = target[1];
                flag[0] = flag[1] = true;
                for (int i = 2; i < count; i++)
                {
                    var predicted = renderPoint(floor.X[floor.Low[i]], finalY[floor.Low[i]], floor.X[floor.High[i]], finalY[floor.High[i]], floor.X[i]);
                    // 目標以上で一番近い Y になる値 (無ければ一番大きい Y)
                    int bestVal = 0, bestY = -1;
                    for (int v = 0; v < 256; v++)
                    {
                        var y = decodeY(predicted, v);
                        if (y < 0 || y > 255) continue;
                        var better = bestY < 0 || (y >= target[i] && (bestY < target[i] || y < bestY)) || (bestY < target[i] && y > bestY);
                        if (better) { bestVal = v; bestY = y; }
                    }
                    values[i] = bestVal;
                    finalY[i] = bestY;
                    if (bestVal != 0) { flag[floor.Low[i]] = flag[floor.High[i]] = flag[i] = true; }
                }
                packet.Write(1, 1);
                packet.Write(values[0], 8);
                packet.Write(values[1], 8);
                for (int i = 2; i < count; i++) yBook.Put(packet, values[i]);

                // 描く (デコーダーと同じ)
                int lx = 0, ly = finalY[0], hx = 0, hy = ly;
                for (int s = 1; s < count; s++)
                {
                    var i = floor.Sorted[s];
                    if (!flag[i]) continue;
                    hy = finalY[i];
                    hx = floor.X[i];
                    renderLine(lx, ly, hx, hy, floorCurve, half);
                    lx = hx; ly = hy;
                }
                if (hx < half) renderLine(hx, hy, half, hy, floorCurve, half);
                for (int k = 0; k < half; k++)
                    residues[c][k] = Math.Clamp((int)MathF.Round(x[k] / FloorTable[Math.Clamp(floorCurve[k], 0, 255)]), -ResidueLimit, ResidueLimit);
            }

            // 結合 (square polar) : 0 = 大きさ、1 = 角度
            var decode = (bool[])used.Clone();
            if (coupling)
            {
                if (used[0] || used[1]) decode[0] = decode[1] = true;
                var l = residues[0];
                var r = residues[1];
                for (int k = 0; k < n / 2; k++)
                {
                    int L = l[k], R = r[k], M, A;
                    if (Math.Abs(L) > Math.Abs(R)) { M = L; A = L > 0 ? L - R : R - L; }
                    else { M = R; A = R > 0 ? L - R : R - L; }
                    l[k] = M; r[k] = A;
                }
            }
            writeResidue(packet, residueType, n / 2, partitionSize[isLong ? 1 : 0], residues, decode, channels, classBook, coarse, fine);

            var granule = b == 0 ? 0 : centers[b];
            packets.Add((packet.ToArray(), granule));
        }
        return writeOgg(packets, options.PageBytes, frames);
    }

    private static void writeResidue(BitWriter w, int type, int half, int psize, int[][] residues, bool[] decode, int channels,
        Codebook classBook, Codebook coarse, Codebook fine)
    {
        // 書く物 (type 2 はチャンネルを交互に 1 本)
        int[][] vectors;
        bool[] active;
        if (type == 2)
        {
            if (!decode.Any(d => d)) return;
            var v = new int[half * channels];
            for (int k = 0; k < half; k++) for (int c = 0; c < channels; c++) v[k * channels + c] = residues[c][k];
            vectors = new[] { v };
            active = new[] { true };
        }
        else
        {
            vectors = residues.Select(r => r.AsSpan(0, half).ToArray()).ToArray();
            active = decode;
        }
        var length = vectors[0].Length;
        var partitions = length / psize;
        var classes = new int[vectors.Length][];
        for (int j = 0; j < vectors.Length; j++)
        {
            classes[j] = new int[partitions + 1];
            for (int p = 0; p < partitions; p++)
            {
                var any = false;
                for (int i = 0; i < psize && !any; i++) any = vectors[j][p * psize + i] != 0;
                classes[j][p] = any ? 1 : 0;
            }
        }
        static int coarsePart(int v) => Math.Clamp((int)Math.Round(v / 8.0, MidpointRounding.AwayFromZero), -7, 7);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int p = 0; p < partitions;)
            {
                if (pass == 0)
                {
                    for (int j = 0; j < vectors.Length; j++)
                    {
                        if (!active[j]) continue;
                        var second = p + 1 < partitions ? classes[j][p + 1] : 0;
                        classBook.Put(w, classes[j][p] * 2 + second);
                    }
                }
                for (int i = 0; i < 2 && p < partitions; i++, p++)
                {
                    for (int j = 0; j < vectors.Length; j++)
                    {
                        if (!active[j] || classes[j][p] == 0) continue;
                        var v = vectors[j];
                        var offset = p * psize;
                        void put(int a, int b)
                        {
                            if (pass == 0) coarse.Put(w, coarsePart(a) + 7 + 15 * (coarsePart(b) + 7));
                            else fine.Put(w, Math.Clamp(a - 8 * coarsePart(a), -4, 4) + 4 + 9 * (Math.Clamp(b - 8 * coarsePart(b), -4, 4) + 4));
                        }
                        if (type == 0)
                        {
                            var step = psize / 2;
                            for (int k = 0; k < step; k++) put(v[offset + k], v[offset + k + step]);
                        }
                        else
                        {
                            for (int k = 0; k < psize; k += 2) put(v[offset + k], v[offset + k + 1]);
                        }
                    }
                }
            }
        }
    }

    // ---------------------------------------------------------------------
    // Ogg のページ
    // ---------------------------------------------------------------------
    private static byte[] writeOgg(List<(byte[] Data, long Granule)> packets, int pageBytes, long frames)
    {
        using var output = new MemoryStream();
        var serial = 0x54534D47u;
        uint sequence = 0;
        var lacing = new List<byte>();
        var body = new MemoryStream();
        var continued = false;
        var pageGranule = -1L;
        var first = true;

        void flush(bool last)
        {
            if (lacing.Count == 0 && !last) return;
            var header = new byte[27 + lacing.Count];
            "OggS"u8.CopyTo(header);
            header[4] = 0;
            header[5] = (byte)((continued ? 1 : 0) | (first ? 2 : 0) | (last ? 4 : 0));
            BitConverter.TryWriteBytes(header.AsSpan(6), pageGranule);
            BitConverter.TryWriteBytes(header.AsSpan(14), serial);
            BitConverter.TryWriteBytes(header.AsSpan(18), sequence++);
            header[26] = (byte)lacing.Count;
            for (int i = 0; i < lacing.Count; i++) header[27 + i] = lacing[i];
            var page = header.Concat(body.ToArray()).ToArray();
            BitConverter.TryWriteBytes(page.AsSpan(22), oggCrc(page));
            output.Write(page);
            continued = false;   // パケットの途中で切った時は、呼んだ側が true にする
            lacing.Clear();
            body.SetLength(0);
            pageGranule = -1;
            first = false;
        }

        for (int p = 0; p < packets.Count; p++)
        {
            var (data, granule) = packets[p];
            var isLast = p == packets.Count - 1;
            var offset = 0;
            var remaining = data.Length;
            while (true)
            {
                var segment = Math.Min(255, remaining);
                lacing.Add((byte)segment);
                body.Write(data, offset, segment);
                offset += segment;
                remaining -= segment;
                if (segment < 255) break;   // 255 ちょうどの後は 0 の区切りが要る (次の周で 0 を入れる)
                if (lacing.Count == 255)
                {
                    flush(false);
                    continued = true;
                }
            }
            pageGranule = isLast ? frames : granule;   // 最後のパケットの granule で終わりを切る
            // ヘッダーのページ : 1 つ目 (識別) だけで 1 ページ、2・3 つ目で 1 ページ。音は pageBytes ごと
            if (p == 0 || p == 2 || isLast || body.Length >= pageBytes || lacing.Count > 200) flush(isLast);
        }
        return output.ToArray();
    }

    private static readonly uint[] CrcTable = makeCrcTable();
    private static uint[] makeCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var r = i << 24;
            for (int k = 0; k < 8; k++) r = (r & 0x80000000u) != 0 ? (r << 1) ^ 0x04C11DB7u : r << 1;
            table[i] = r;
        }
        return table;
    }
    private static uint oggCrc(byte[] page)
    {
        uint crc = 0;
        foreach (var b in page) crc = (crc << 8) ^ CrcTable[((crc >> 24) & 0xFF) ^ b];
        return crc;
    }
}
