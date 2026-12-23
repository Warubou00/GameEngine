using System.Numerics;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v7.8 ST5 : メッシュの三角形を小さな塊 (クラスター / メッシュレット) にまとめる
//   GPU カリングは物ごと (包み球 1 つ) なので、大きな物は少しでも映ると全部の三角形を描く。
//   塊ごとに包み球と「面の向きの範囲 (円錐)」を持たせ、画面の外 / 全部カメラに背を向けている塊を省けるようにする
//   作り方 : 三角形のつながり (辺を共有する隣) をたどって、近くて向きの似た三角形から 1 つの塊に足していく (最大 MaxTriangles)。
//            塊の始めは重心の Morton 順で選ぶ (残った三角形が散らばらないように)
//   Build は三角形の並べ替え (塊ごとに続く) を返す。形と三角形の数は変えない
// ==========================================================================
public readonly record struct MeshCluster(
    int FirstTriangle,   // 並べ替えた後の三角形の番号
    int TriangleCount,
    Vector3 Center,      // 包み球 (モデルの空間)
    float Radius,
    Vector3 ConeAxis,    // 面の向きの平均 (正規化)
    float ConeCutoff)    // 向きの広がり : sin (広がりの角)。1 以上 = 背向きで省けない
{
    /// <summary>カメラの位置 eye から見て、全部の三角形が背を向けているか (包み球で控えめに判定。モデルの空間)</summary>
    public bool IsBackFacing(Vector3 eye)
    {
        if (ConeCutoff >= 1.0f) return false;
        var d = Center - eye;
        return Vector3.Dot(d, ConeAxis) >= ConeCutoff * d.Length() + Radius;
    }
}

public static class MeshClusters
{
    public const int MaxTriangles = 124;
    /// <summary>これより三角形の少ないモデルは塊にしない (物ごとのカリングで十分)</summary>
    public const int MinModelTriangles = 2000;
    /// <summary>これより三角形の少ないサブメッシュは塊にしない</summary>
    public const int MinSubMeshTriangles = 256;
    private const uint CacheMagic = 0x31544C43;   // "CLT1"
    private const int CacheVersion = 1;

    /// <summary>
    /// v7.8 ST5 : モデルのサブメッシュ (インデックスの範囲) ごとに塊を作り、indices をその範囲の中で塊の順に並べ替える。
    /// ranges[s] = サブメッシュ s の (先頭, 数)。null = 空の場所。戻り値は C++ へ渡す塊 (サブメッシュの順)。塊にしない時は空
    /// cacheFolder があれば、同じ形 (頂点 / インデックス / 範囲) の結果を読み書きする
    /// </summary>
    internal static NativeMethods.MeshClusterDesc[] BuildModel(ReadOnlySpan<float> positions, uint[] indices, IReadOnlyList<(int First, int Count)?> ranges, string? cacheFolder)
    {
        if (indices.Length / 3 < MinModelTriangles) return Array.Empty<NativeMethods.MeshClusterDesc>();
        string? cachePath = null;
        if (cacheFolder != null)
        {
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(positions));
            hash.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(indices.AsSpan()));
            foreach (var r in ranges) hash.AppendData(BitConverter.GetBytes(r is { } v ? (long)v.First << 32 | (uint)v.Count : -1L));
            hash.AppendData(BitConverter.GetBytes(MaxTriangles * 1000 + CacheVersion));
            cachePath = Path.Combine(cacheFolder, Convert.ToHexString(hash.GetHashAndReset()) + ".clusters");
            if (tryReadCache(cachePath, indices, out var cached)) return cached;
        }
        var result = new List<NativeMethods.MeshClusterDesc>();
        for (int s = 0; s < ranges.Count; s++)
        {
            if (ranges[s] is not { } range || range.Count / 3 < MinSubMeshTriangles) continue;
            var span = indices.AsSpan(range.First, range.Count);
            var (clusters, order) = Build(positions, span);
            var reordered = new uint[span.Length];
            for (int t = 0; t < order.Length; t++)
            {
                reordered[t * 3]     = span[order[t] * 3];
                reordered[t * 3 + 1] = span[order[t] * 3 + 1];
                reordered[t * 3 + 2] = span[order[t] * 3 + 2];
            }
            reordered.CopyTo(span);
            foreach (var c in clusters)
            {
                result.Add(new NativeMethods.MeshClusterDesc
                {
                    FirstIndex = (uint)c.FirstTriangle * 3, IndexCount = (uint)c.TriangleCount * 3, SubMesh = (uint)s,
                    Sphere = new Vector4(c.Center, c.Radius), Cone = new Vector4(c.ConeAxis, c.ConeCutoff),
                });
            }
        }
        var array = result.ToArray();
        if (cachePath != null) writeCache(cachePath, indices, array);
        return array;
    }

    private static unsafe bool tryReadCache(string path, uint[] indices, out NativeMethods.MeshClusterDesc[] clusters)
    {
        clusters = Array.Empty<NativeMethods.MeshClusterDesc>();
        try
        {
            if (!File.Exists(path)) return false;
            using var reader = new BinaryReader(File.OpenRead(path));
            if (reader.ReadUInt32() != CacheMagic || reader.ReadInt32() != indices.Length) return false;
            var count = reader.ReadInt32();
            if (count < 0 || count > indices.Length / 3) return false;
            var bytes = reader.ReadBytes(indices.Length * sizeof(uint));
            var clusterBytes = reader.ReadBytes(count * sizeof(NativeMethods.MeshClusterDesc));
            if (bytes.Length != indices.Length * sizeof(uint) || clusterBytes.Length != count * sizeof(NativeMethods.MeshClusterDesc)) return false;
            Buffer.BlockCopy(bytes, 0, indices, 0, bytes.Length);
            clusters = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, NativeMethods.MeshClusterDesc>(clusterBytes).ToArray();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException) { return false; }
    }

    private static void writeCache(string path, uint[] indices, NativeMethods.MeshClusterDesc[] clusters)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            using (var writer = new BinaryWriter(File.Create(temp)))
            {
                writer.Write(CacheMagic);
                writer.Write(indices.Length);
                writer.Write(clusters.Length);
                writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(indices.AsSpan()));
                writer.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(clusters.AsSpan()));
            }
            File.Move(temp, path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"[Clusters] could not write the cache : {e.Message}"); }
    }

    /// <summary>
    /// 三角形を塊にまとめる。positions = xyz の並び、indices = 三角形 3 個ずつ。
    /// 戻り値 = 塊の一覧と、並べ替えた後の三角形 k が元の何番目の三角形か (order)
    /// </summary>
    public static (MeshCluster[] Clusters, int[] Order) Build(ReadOnlySpan<float> positions, ReadOnlySpan<uint> indices, int maxTriangles = MaxTriangles)
    {
        var triCount = indices.Length / 3;
        if (triCount == 0) return (Array.Empty<MeshCluster>(), Array.Empty<int>());
        maxTriangles = Math.Max(1, maxTriangles);
        var p = positions;

        // 三角形ごとの重心 / 面の向き / 面積
        var centroid = new Vector3[triCount];
        var normal = new Vector3[triCount];
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        for (int t = 0; t < triCount; t++)
        {
            var a = vertexAt(p, indices[t * 3]);
            var b = vertexAt(p, indices[t * 3 + 1]);
            var c = vertexAt(p, indices[t * 3 + 2]);
            centroid[t] = (a + b + c) / 3.0f;
            var n = Vector3.Cross(b - a, c - a);   // 左手系 (時計回りが表)。向きの範囲は向きの揃い方だけ見るので符号はどちらでも一貫していればよい
            var len = n.Length();
            normal[t] = len > 1e-20f ? n / len : Vector3.Zero;
            lo = Vector3.Min(lo, centroid[t]);
            hi = Vector3.Max(hi, centroid[t]);
        }

        // 辺 → 三角形 (隣をたどる)。UV / 法線の継ぎ目で頂点が分かれているので、同じ位置の頂点を 1 つとみなす
        var adjacency = buildAdjacency(weld(p, indices, hi - lo), triCount);

        // 始めの順 : 重心の Morton 順
        var size = Vector3.Max(hi - lo, new Vector3(1e-6f));
        var morton = new ulong[triCount];
        var seeds = new int[triCount];
        for (int t = 0; t < triCount; t++)
        {
            var q = (centroid[t] - lo) / size * 1023.0f;
            morton[t] = interleave((uint)q.X) | interleave((uint)q.Y) << 1 | interleave((uint)q.Z) << 2;
            seeds[t] = t;
        }
        Array.Sort(morton, seeds);
        // Morton 順の場所 → 次のまだ使っていない三角形の場所 (使った所を飛ばす。経路を縮める)
        //   以前は島を足す度に Morton 順の残りを 1 つずつ見ていたので、小さな島の多い大きな形 (48 万三角形の武器など) で
        //   三角形の数 x 塊の数 の時間がかかり、シーンの読み込みが終わらなかった
        var seedAt = new int[triCount];
        for (int i = 0; i < triCount; i++) seedAt[seeds[i]] = i;
        var nextFree = new int[triCount + 1];
        for (int i = 0; i <= triCount; i++) nextFree[i] = i;
        int findFree(int i)
        {
            while (nextFree[i] != i) { nextFree[i] = nextFree[nextFree[i]]; i = nextFree[i]; }
            return i;
        }

        var used = new bool[triCount];
        var order = new int[triCount];
        var clusters = new List<MeshCluster>();
        var members = new List<int>(maxTriangles);
        var frontier = new List<int>();
        var written = 0;
        for (int s = 0; s < seeds.Length; s++)
        {
            var seed = seeds[s];
            if (used[seed]) continue;
            members.Clear();
            frontier.Clear();
            var sum = Vector3.Zero;
            var axis = Vector3.Zero;
            add(seed);
            while (members.Count < maxTriangles && frontier.Count > 0)
            {
                // 一番よい隣 : 塊の中心に近く、向きが似ている
                var center = sum / members.Count;
                var axisN = axis.LengthSquared() > 1e-20f ? Vector3.Normalize(axis) : Vector3.Zero;
                var best = -1;
                var bestScore = float.MaxValue;
                for (int i = frontier.Count - 1; i >= 0; i--)
                {
                    var t = frontier[i];
                    if (used[t]) { frontier.RemoveAt(i); continue; }
                    var score = Vector3.DistanceSquared(centroid[t], center) * (2.0f - Vector3.Dot(normal[t], axisN));
                    if (score < bestScore) { bestScore = score; best = t; }
                }
                if (best < 0) break;
                add(best);
            }
            // 隣が尽きた (離れた小さな島) : Morton 順で次の近い三角形を足す (塊の広がりの 2 倍まで)
            for (int s2 = findFree(s + 1); members.Count < maxTriangles && s2 < seeds.Length; s2 = findFree(s2 + 1))
            {
                var t = seeds[s2];
                var center = sum / members.Count;
                var reach = 0.0f;
                foreach (var m in members) reach = MathF.Max(reach, Vector3.DistanceSquared(centroid[m], center));
                if (Vector3.DistanceSquared(centroid[t], center) > MathF.Max(reach * 4.0f, 1e-12f)) break;
                add(t);
                while (members.Count < maxTriangles && frontier.Count > 0)   // その島の隣もたどる
                {
                    var next = -1;
                    for (int i = frontier.Count - 1; i >= 0 && next < 0; i--)
                    {
                        if (used[frontier[i]]) { frontier.RemoveAt(i); continue; }
                        next = frontier[i];
                    }
                    if (next < 0) break;
                    add(next);
                }
            }
            // 書き出す
            var first = written;
            foreach (var t in members) order[written++] = t;
            clusters.Add(bounds(first, members, indices, p, normal));

            void add(int t)
            {
                used[t] = true;
                nextFree[seedAt[t]] = seedAt[t] + 1;
                members.Add(t);
                sum += centroid[t];
                axis += normal[t];
                for (int k = adjacency.Start[t]; k < adjacency.Start[t + 1]; k++)
                {
                    var n = adjacency.Neighbors[k];
                    if (!used[n]) frontier.Add(n);
                }
            }
        }
        return (clusters.ToArray(), order);
    }

    private static Vector3 vertexAt(ReadOnlySpan<float> p, uint i) => new(p[(int)i * 3], p[(int)i * 3 + 1], p[(int)i * 3 + 2]);

    // 塊の包み球 (重心から一番遠い頂点) と向きの範囲
    private static MeshCluster bounds(int first, List<int> members, ReadOnlySpan<uint> indices, ReadOnlySpan<float> p, Vector3[] normal)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        var axis = Vector3.Zero;
        foreach (var t in members)
        {
            for (int k = 0; k < 3; k++)
            {
                var i = (int)indices[t * 3 + k];
                var v = new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
                lo = Vector3.Min(lo, v);
                hi = Vector3.Max(hi, v);
            }
            axis += normal[t];
        }
        var center = (lo + hi) * 0.5f;
        var radius = 0.0f;
        foreach (var t in members)
            for (int k = 0; k < 3; k++)
            {
                var i = (int)indices[t * 3 + k];
                radius = MathF.Max(radius, Vector3.Distance(center, new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2])));
            }
        var cutoff = 2.0f;
        if (axis.LengthSquared() > 1e-20f)
        {
            axis = Vector3.Normalize(axis);
            var minDot = 1.0f;
            foreach (var t in members) minDot = MathF.Min(minDot, normal[t] == Vector3.Zero ? -1.0f : Vector3.Dot(normal[t], axis));
            if (minDot > 0.0f) cutoff = MathF.Sqrt(1.0f - minDot * minDot);   // 広がりが 90 度より狭い時だけ背向きで省ける
        }
        return new MeshCluster(first, members.Count, center, radius, axis, cutoff);
    }

    // 同じ位置 (範囲の 1e-6 まで) の頂点を 1 つの番号に
    private static uint[] weld(ReadOnlySpan<float> p, ReadOnlySpan<uint> indices, Vector3 extent)
    {
        var step = MathF.Max(MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) * 1e-6f, 1e-9f);
        var ids = new Dictionary<(long, long, long), uint>();
        var map = new Dictionary<uint, uint>();
        var welded = new uint[indices.Length];
        for (int i = 0; i < indices.Length; i++)
        {
            var v = indices[i];
            if (!map.TryGetValue(v, out var id))
            {
                var key = ((long)MathF.Round(p[(int)v * 3] / step), (long)MathF.Round(p[(int)v * 3 + 1] / step), (long)MathF.Round(p[(int)v * 3 + 2] / step));
                if (!ids.TryGetValue(key, out id)) { id = (uint)ids.Count; ids[key] = id; }
                map[v] = id;
            }
            welded[i] = id;
        }
        return welded;
    }

    private static (int[] Start, int[] Neighbors) buildAdjacency(ReadOnlySpan<uint> indices, int triCount)
    {
        var edges = new Dictionary<ulong, int>(triCount * 2, MixedKey.Instance);
        var lists = new List<int>[triCount];
        for (int t = 0; t < triCount; t++) lists[t] = new List<int>(3);
        for (int t = 0; t < triCount; t++)
        {
            for (int k = 0; k < 3; k++)
            {
                var a = indices[t * 3 + k];
                var b = indices[t * 3 + (k + 1) % 3];
                var key = a < b ? (ulong)a << 32 | b : (ulong)b << 32 | a;
                if (edges.TryGetValue(key, out var other))
                {
                    if (other >= 0 && other != t) { lists[t].Add(other); lists[other].Add(t); }
                    edges[key] = -1;   // 3 枚以上の辺は最初の 2 枚だけ
                }
                else edges[key] = t;
            }
        }
        var start = new int[triCount + 1];
        for (int t = 0; t < triCount; t++) start[t + 1] = start[t] + lists[t].Count;
        var neighbors = new int[start[triCount]];
        for (int t = 0; t < triCount; t++) lists[t].CopyTo(neighbors, start[t]);
        return (start, neighbors);
    }

    // 辺のキー (a << 32 | b) のハッシュ。ulong の既定のハッシュは 上 32 bit ^ 下 32 bit = a ^ b で、
    // 番号の近い頂点の辺 (ほとんどの辺) が小さな値に集まって辞書がぶつかり続け、大きな形 (48 万三角形) で読み込みが終わらなかった
    private sealed class MixedKey : IEqualityComparer<ulong>
    {
        public static readonly MixedKey Instance = new();
        public bool Equals(ulong x, ulong y) => x == y;
        public int GetHashCode(ulong v) => (int)((v * 0x9E3779B97F4A7C15UL) >> 32);
    }

    private static ulong interleave(uint v)
    {
        ulong x = Math.Min(v, 1023u);
        x = (x | x << 16) & 0x030000FF;
        x = (x | x << 8) & 0x0300F00F;
        x = (x | x << 4) & 0x030C30C3;
        x = (x | x << 2) & 0x09249249;
        return x;
    }

    /// <summary>
    /// ビュー x 投影 (左手系、行ベクトル、z = 0..1) から錐台の 6 面 (内側が正 : dot(n, p) + d &gt;= 0)
    /// </summary>
    public static void FrustumPlanes(Matrix4x4 m, Span<Vector4> planes)
    {
        var c0 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var c1 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var c2 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var c3 = new Vector4(m.M14, m.M24, m.M34, m.M44);
        planes[0] = c3 + c0;
        planes[1] = c3 - c0;
        planes[2] = c3 + c1;
        planes[3] = c3 - c1;
        planes[4] = c2;
        planes[5] = c3 - c2;
        for (int i = 0; i < 6; i++)
        {
            var len = new Vector3(planes[i].X, planes[i].Y, planes[i].Z).Length();
            if (len > 0.0f) planes[i] /= len;
        }
    }

    /// <summary>球が錐台に (一部でも) 入っているか</summary>
    public static bool SphereInFrustum(ReadOnlySpan<Vector4> planes, Vector3 center, float radius)
    {
        foreach (var pl in planes)
            if (pl.X * center.X + pl.Y * center.Y + pl.Z * center.Z + pl.W < -radius) return false;
        return true;
    }
}
