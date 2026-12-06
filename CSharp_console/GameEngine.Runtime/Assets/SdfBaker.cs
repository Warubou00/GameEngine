using System.Numerics;
using System.Security.Cryptography;

namespace GameEngine;

// ==========================================================================
// v5.6 VX6 : 三角形から SDF の格子を作る (別のスレッド / Parallel.For)
//   距離 : 一番近い三角形の点。三角形を 4 マスの箱に分け、マスの箱から外へ 1 周ずつ広げて探す
//          (見た周より外の三角形は「周 × 箱の大きさ」より遠いので、それより近い物が見つかれば止める)
//   符号 : x / y / z の 3 方向の線で三角形と交わる数を数え (奇数 = 中)、2 方向以上が中なら中 (少しの穴なら間違えにくい)
//   向き : 一番近い点から自分への向き (中なら逆)。面の上の格子でも正しい向きになる
// ==========================================================================
public static class SdfBaker
{
    private const int CacheVersion = 1;
    private const int Bucket = 4;   // 距離を探す箱 (マスの数)

    /// <summary>キャッシュがあれば読み、無ければ作って書く (cacheFolder が null なら作るだけ)</summary>
    public static (SdfData? Data, string? Error, double Ms, bool Cached) LoadOrBake(Vector3[] positions, uint[] indices, int resolution, float padding, string? cacheFolder)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        string? file = null;
        if (cacheFolder != null)
        {
            file = System.IO.Path.Combine(cacheFolder, $"{hashOf(positions, indices, resolution, padding)}.bin");
            if (tryRead(file) is { } cached) return (cached, null, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, true);
        }
        SdfData data;
        try { data = Bake(positions, indices, resolution, padding); }
        catch (ArgumentException ex) { return (null, ex.Message, 0.0, false); }
        var ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (file != null)
        {
            try
            {
                Directory.CreateDirectory(cacheFolder!);
                write(file, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[Assets] Cannot write the SDF cache {file} : {ex.Message}");
            }
        }
        return (data, null, ms, false);
    }

    /// <summary>三角形 (indices の 3 つずつ) から格子を作る。resolution = 一番長い辺のマスの数</summary>
    public static SdfData Bake(Vector3[] positions, uint[] indices, int resolution, float padding)
    {
        resolution = Math.Clamp(resolution, 8, 128);
        var triCount = indices.Length / 3;
        if (triCount == 0 || positions.Length == 0) throw new ArgumentException("The model has no triangles.");
        var ta = new Vector3[triCount];
        var tb = new Vector3[triCount];
        var tc = new Vector3[triCount];
        var bmin = new Vector3(float.MaxValue);
        var bmax = new Vector3(float.MinValue);
        for (int t = 0; t < triCount; t++)
        {
            uint ia = indices[t * 3], ib = indices[t * 3 + 1], ic = indices[t * 3 + 2];
            if (ia >= positions.Length || ib >= positions.Length || ic >= positions.Length) throw new ArgumentException("The model has a broken index.");
            ta[t] = positions[ia]; tb[t] = positions[ib]; tc[t] = positions[ic];
            bmin = Vector3.Min(bmin, Vector3.Min(ta[t], Vector3.Min(tb[t], tc[t])));
            bmax = Vector3.Max(bmax, Vector3.Max(ta[t], Vector3.Max(tb[t], tc[t])));
        }
        var size = bmax - bmin;
        var longest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        if (!(longest > 1e-6f) || !float.IsFinite(longest)) throw new ArgumentException("The model has no size.");
        var pad = longest * Math.Clamp(padding, 0.0f, 1.0f) + longest * 1e-3f;
        var extent = size + new Vector3(pad * 2.0f);
        var h = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) / (resolution - 1);
        int rx = Math.Clamp((int)MathF.Ceiling(extent.X / h) + 1, 2, resolution);
        int ry = Math.Clamp((int)MathF.Ceiling(extent.Y / h) + 1, 2, resolution);
        int rz = Math.Clamp((int)MathF.Ceiling(extent.Z / h) + 1, 2, resolution);
        var center = (bmin + bmax) * 0.5f;
        var min = center - new Vector3(rx - 1, ry - 1, rz - 1) * (h * 0.5f);

        // ---- 三角形を箱に分ける (CSR) ----
        int bx = (rx + Bucket - 1) / Bucket, by = (ry + Bucket - 1) / Bucket, bz = (rz + Bucket - 1) / Bucket;
        var bucketWorld = h * Bucket;
        int bucketOf(float v, int count) => Math.Clamp((int)MathF.Floor(v / bucketWorld), 0, count - 1);
        var ranges = new (int X0, int X1, int Y0, int Y1, int Z0, int Z1)[triCount];
        var counts = new int[bx * by * bz + 1];
        var margin = new Vector3(h * 0.5f);
        for (int t = 0; t < triCount; t++)
        {
            var lo = Vector3.Min(ta[t], Vector3.Min(tb[t], tc[t])) - min + margin;
            var hi = Vector3.Max(ta[t], Vector3.Max(tb[t], tc[t])) - min + margin;
            var r = (bucketOf(lo.X, bx), bucketOf(hi.X, bx), bucketOf(lo.Y, by), bucketOf(hi.Y, by), bucketOf(lo.Z, bz), bucketOf(hi.Z, bz));
            ranges[t] = r;
            for (int z = r.Item5; z <= r.Item6; z++)
                for (int y = r.Item3; y <= r.Item4; y++)
                    for (int x = r.Item1; x <= r.Item2; x++) counts[x + bx * (y + by * z) + 1]++;
        }
        for (int i = 1; i < counts.Length; i++) counts[i] += counts[i - 1];
        var bucketTris = new int[counts[^1]];
        var fill = new int[bx * by * bz];
        for (int t = 0; t < triCount; t++)
        {
            var r = ranges[t];
            for (int z = r.Z0; z <= r.Z1; z++)
                for (int y = r.Y0; y <= r.Y1; y++)
                    for (int x = r.X0; x <= r.X1; x++)
                    {
                        var b = x + bx * (y + by * z);
                        bucketTris[counts[b] + fill[b]++] = t;
                    }
        }

        // ---- 符号 (3 方向の線の交わりの数) ----
        var votes = new byte[rx * ry * rz];
        for (int axis = 0; axis < 3; axis++) castRows(axis, ta, tb, tc, min, h, rx, ry, rz, votes);

        // ---- 距離と向き ----
        var voxels = new uint[rx * ry * rz * 2];
        var maxRing = Math.Max(bx, Math.Max(by, bz));
        Parallel.For(0, rz, () => new int[triCount], (z, _, stamp) =>
        {
            var stampBase = z * rx * ry + 1;   // マスごとに違う番号 (同じ三角形を 2 度見ない)
            for (int y = 0; y < ry; y++)
                for (int x = 0; x < rx; x++)
                {
                    var p = min + new Vector3(x, y, z) * h;
                    var id = stampBase + x + rx * y;
                    int cx = Math.Min(x / Bucket, bx - 1), cy = Math.Min(y / Bucket, by - 1), cz = Math.Min(z / Bucket, bz - 1);
                    var best = float.MaxValue;
                    var bestPoint = p;
                    var bestTri = -1;
                    for (int ring = 0; ring <= maxRing; ring++)
                    {
                        for (int dz = -ring; dz <= ring; dz++)
                        {
                            var qz = cz + dz;
                            if (qz < 0 || qz >= bz) continue;
                            var edgeZ = dz == -ring || dz == ring;
                            for (int dy = -ring; dy <= ring; dy++)
                            {
                                var qy = cy + dy;
                                if (qy < 0 || qy >= by) continue;
                                var edgeY = edgeZ || dy == -ring || dy == ring;
                                var step = edgeY ? 1 : Math.Max(1, ring * 2);   // 周の外側だけ (中は前の周で見た)
                                for (int dx = -ring; dx <= ring; dx += step)
                                {
                                    var qx = cx + dx;
                                    if (qx < 0 || qx >= bx) continue;
                                    var b = qx + bx * (qy + by * qz);
                                    for (int k = counts[b]; k < counts[b + 1]; k++)
                                    {
                                        var t = bucketTris[k];
                                        if (stamp[t] == id) continue;
                                        stamp[t] = id;
                                        var q = closestOnTriangle(p, ta[t], tb[t], tc[t]);
                                        var d2 = Vector3.DistanceSquared(p, q);
                                        if (d2 < best) { best = d2; bestPoint = q; bestTri = t; }
                                    }
                                }
                            }
                        }
                        var reach = ring * bucketWorld;
                        if (best <= reach * reach) break;
                    }
                    var dist = MathF.Sqrt(best);
                    var index = x + rx * (y + ry * z);
                    var inside = votes[index] >= 2;
                    Vector3 n;
                    if (dist > h * 1e-3f) n = (p - bestPoint) / dist;
                    else
                    {
                        n = bestTri >= 0 ? Vector3.Cross(tb[bestTri] - ta[bestTri], tc[bestTri] - ta[bestTri]) : Vector3.UnitY;
                        n = n.LengthSquared() > 1e-20f ? Vector3.Normalize(n) : Vector3.UnitY;
                    }
                    if (inside) { n = -n; dist = -dist; }
                    voxels[index * 2]     = half(n.X) | ((uint)half(n.Y) << 16);
                    voxels[index * 2 + 1] = half(n.Z) | ((uint)half(dist / h) << 16);
                }
            return stamp;
        }, _ => { });

        return new SdfData { ResX = rx, ResY = ry, ResZ = rz, Min = min, VoxelSize = h, Voxels = voxels, TriangleCount = triCount };
    }

    private static ushort half(float v) => BitConverter.HalfToUInt16Bits((Half)v);

    // axis の向きの線 (他の 2 つの軸はマスの中心から少しずらす) と三角形の交わり → 各マスより手前の交わりの数が奇数なら votes++
    private static void castRows(int axis, Vector3[] ta, Vector3[] tb, Vector3[] tc, Vector3 min, float h, int rx, int ry, int rz, byte[] votes)
    {
        int ua = (axis + 1) % 3, va = (axis + 2) % 3;
        var res = new[] { rx, ry, rz };
        int ru = res[ua], rv = res[va], rw = res[axis];
        float c(Vector3 v, int a) => a == 0 ? v.X : a == 1 ? v.Y : v.Z;
        var minU = c(min, ua); var minV = c(min, va); var minW = c(min, axis);
        // 線 (u, v) ごとの三角形 (CSR)
        var triCount = ta.Length;
        var counts = new int[ru * rv + 1];
        var spans = new (int U0, int U1, int V0, int V1)[triCount];
        const float JitterU = 0.0137f, JitterV = 0.0291f;   // 辺 / 頂点の上を通らないように (マスの割合)
        for (int t = 0; t < triCount; t++)
        {
            var lu = MathF.Min(c(ta[t], ua), MathF.Min(c(tb[t], ua), c(tc[t], ua)));
            var hu = MathF.Max(c(ta[t], ua), MathF.Max(c(tb[t], ua), c(tc[t], ua)));
            var lv = MathF.Min(c(ta[t], va), MathF.Min(c(tb[t], va), c(tc[t], va)));
            var hv = MathF.Max(c(ta[t], va), MathF.Max(c(tb[t], va), c(tc[t], va)));
            var u0 = Math.Max(0, (int)MathF.Ceiling((lu - minU) / h - JitterU));
            var u1 = Math.Min(ru - 1, (int)MathF.Floor((hu - minU) / h - JitterU));
            var v0 = Math.Max(0, (int)MathF.Ceiling((lv - minV) / h - JitterV));
            var v1 = Math.Min(rv - 1, (int)MathF.Floor((hv - minV) / h - JitterV));
            spans[t] = (u0, u1, v0, v1);
            for (int v = v0; v <= v1; v++)
                for (int u = u0; u <= u1; u++) counts[u + ru * v + 1]++;
        }
        for (int i = 1; i < counts.Length; i++) counts[i] += counts[i - 1];
        var rowTris = new int[counts[^1]];
        var fill = new int[ru * rv];
        for (int t = 0; t < triCount; t++)
        {
            var s = spans[t];
            for (int v = s.V0; v <= s.V1; v++)
                for (int u = s.U0; u <= s.U1; u++) { var r = u + ru * v; rowTris[counts[r] + fill[r]++] = t; }
        }
        Parallel.For(0, rv, () => new List<float>(), (v, _, hits) =>
        {
            var pv = minV + (v + JitterV) * h;
            for (int u = 0; u < ru; u++)
            {
                var pu = minU + (u + JitterU) * h;
                hits.Clear();
                var r = u + ru * v;
                for (int k = counts[r]; k < counts[r + 1]; k++)
                {
                    var t = rowTris[k];
                    float au = c(ta[t], ua) - pu, av = c(ta[t], va) - pv;
                    float bu = c(tb[t], ua) - pu, bv = c(tb[t], va) - pv;
                    float cu = c(tc[t], ua) - pu, cv = c(tc[t], va) - pv;
                    var w0 = bu * cv - bv * cu;   // 点 (0, 0) から見た辺の向き
                    var w1 = cu * av - cv * au;
                    var w2 = au * bv - av * bu;
                    if (!((w0 >= 0 && w1 >= 0 && w2 >= 0) || (w0 <= 0 && w1 <= 0 && w2 <= 0))) continue;
                    var sum = w0 + w1 + w2;
                    if (MathF.Abs(sum) < 1e-20f) continue;   // 線と平行な三角形
                    hits.Add((w0 * c(ta[t], axis) + w1 * c(tb[t], axis) + w2 * c(tc[t], axis)) / sum);
                }
                if (hits.Count == 0) continue;
                hits.Sort();
                var next = 0;
                for (int w = 0; w < rw; w++)
                {
                    var pw = minW + w * h;
                    while (next < hits.Count && hits[next] < pw) next++;
                    if ((next & 1) == 0) continue;
                    int x, y, z;
                    if (axis == 0) { x = w; y = u; z = v; }
                    else if (axis == 1) { y = w; z = u; x = v; }
                    else { z = w; x = u; y = v; }
                    var index = x + rx * (y + ry * z);
                    votes[index]++;   // 同じ向きの線は別々のマスにしか書かない (向きごとに順に回す)
                }
            }
            return hits;
        }, _ => { });
    }

    // 三角形の一番近い点 (Ericson, Real-Time Collision Detection 5.1.5)
    private static Vector3 closestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a;
        var d1 = Vector3.Dot(ab, ap); var d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b;
        var d3 = Vector3.Dot(ab, bp); var d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        var d5 = Vector3.Dot(ab, cp); var d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
        var denom = 1.0f / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }

    // ---- キャッシュ ----
    private static string hashOf(Vector3[] positions, uint[] indices, int resolution, float padding)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(positions.AsSpan()));
        sha.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(indices.AsSpan()));
        Span<byte> tail = stackalloc byte[12];
        BitConverter.TryWriteBytes(tail, resolution);
        BitConverter.TryWriteBytes(tail[4..], padding);
        BitConverter.TryWriteBytes(tail[8..], CacheVersion);
        sha.AppendData(tail);
        return Convert.ToHexString(sha.GetHashAndReset(), 0, 12);
    }

    private const uint Magic = 0x31464453;   // "SDF1"

    private static void write(string file, SdfData data)
    {
        using var stream = File.Create(file);
        using var w = new BinaryWriter(stream);
        w.Write(Magic); w.Write(data.ResX); w.Write(data.ResY); w.Write(data.ResZ);
        w.Write(data.Min.X); w.Write(data.Min.Y); w.Write(data.Min.Z); w.Write(data.VoxelSize); w.Write(data.TriangleCount);
        w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(data.Voxels.AsSpan()));
    }

    private static SdfData? tryRead(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var stream = File.OpenRead(file);
            using var r = new BinaryReader(stream);
            if (r.ReadUInt32() != Magic) return null;
            int rx = r.ReadInt32(), ry = r.ReadInt32(), rz = r.ReadInt32();
            var min = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            var h = r.ReadSingle();
            var tris = r.ReadInt32();
            if (rx < 2 || ry < 2 || rz < 2 || rx > 128 || ry > 128 || rz > 128) return null;
            var voxels = new uint[rx * ry * rz * 2];
            var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(voxels.AsSpan());
            stream.ReadExactly(bytes);
            return new SdfData { ResX = rx, ResY = ry, ResZ = rz, Min = min, VoxelSize = h, Voxels = voxels, TriangleCount = tris };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }
}
