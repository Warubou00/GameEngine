using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v8.1 ST6 : 面を減らす (二次誤差 QEM の辺のつぶし。片側へ寄せる = 残る点は元の位置のまま)
//   点 = 位置でまとめた点 (溶接済み)。三角形の角ごとに「ウェッジ」(元の頂点の番号) を持ち、法線 / UV / 色はウェッジのまま残す
//     UV の継ぎ目 (1 つの点に違うウェッジがある) は、継ぎ目に沿った時だけつぶせる (両側のウェッジが 1 対 1 に対応する時)
//   点の決まり (Control)
//     Free   : 自由につぶせる
//     Locked : 動かさない (塊の境目の残す点 / 角)
//     Chain  : 線 (塊の境目 / 縁 / 材質の境目) の上の点。線の隣 (ChainA / ChainB) へだけつぶせる。
//              目標の数に届いた後も残っていれば、必ずつぶす (境目が隣の塊と同じ点だけになるように)
//   BoundaryPlanes : 縁 (三角形が 1 つの辺) に、面に垂直な面の誤差を足す (当たり用。縁の形を残す)
// ==========================================================================
internal sealed class SimplifierInput
{
    public Vector3[] Positions = Array.Empty<Vector3>();   // 点の位置
    public int[] Triangles = Array.Empty<int>();           // 三角形ごとに 3 つの点
    public int[] Wedges = Array.Empty<int>();              // 三角形の角ごとのウェッジ (同じ値 = 同じ頂点)
    public int[] Materials = Array.Empty<int>();           // 三角形ごとの材質 (つぶしても変わらない)
    public byte[]? Control;                                // 点ごと (null = 全部 Free)
    public int[]? ChainA, ChainB;                          // Chain の点の線の隣 (点の番号)
    public bool BoundaryPlanes;
}

internal sealed class SimplifierResult
{
    public int[] Triangles = Array.Empty<int>();
    public int[] Wedges = Array.Empty<int>();
    public int[] Materials = Array.Empty<int>();
    public int Collapses;         // つぶした数
    public int ForcedCollapses;   // 形の確かめを飛ばして線の点をつぶした数
    public int RemainingChain;    // つぶせずに残った線の点 (0 でないと境目がずれる)
}

internal static class MeshSimplifier
{
    public const byte Free = 0, Locked = 1, Chain = 2;
    private const int MaxValence = 24;

    private struct Quadric
    {
        public double A, B, C, D, E, F, G, H, I, J;   // [A B C D; B E F G; C F H I; D G I J]

        public static Quadric Plane(double a, double b, double c, double d, double w) => new()
        {
            A = a * a * w, B = a * b * w, C = a * c * w, D = a * d * w,
            E = b * b * w, F = b * c * w, G = b * d * w,
            H = c * c * w, I = c * d * w, J = d * d * w,
        };

        public void Add(in Quadric q)
        {
            A += q.A; B += q.B; C += q.C; D += q.D; E += q.E; F += q.F; G += q.G; H += q.H; I += q.I; J += q.J;
        }

        public readonly double Eval(Vector3 p)
        {
            double x = p.X, y = p.Y, z = p.Z;
            return A * x * x + 2 * B * x * y + 2 * C * x * z + 2 * D * x + E * y * y + 2 * F * y * z + 2 * G * y + H * z * z + 2 * I * z + J;
        }
    }

    private readonly record struct Candidate(int U, int V, int StampU, int StampV);

    public static SimplifierResult Run(SimplifierInput input, int targetTriangles)
    {
        var positions = input.Positions;
        int vertexCount = positions.Length, triangleCount = input.Triangles.Length / 3;
        var tri = (int[])input.Triangles.Clone();
        var wedge = (int[])input.Wedges.Clone();
        var alive = new bool[triangleCount];
        var control = input.Control ?? new byte[vertexCount];
        var chainA = input.ChainA != null ? (int[])input.ChainA.Clone() : null;
        var chainB = input.ChainB != null ? (int[])input.ChainB.Clone() : null;
        var removed = new bool[vertexCount];
        var stamp = new int[vertexCount];
        var quadrics = new Quadric[vertexCount];
        var result = new SimplifierResult();

        // 点 → 三角形
        var counts = new int[vertexCount];
        foreach (var v in tri) counts[v]++;
        var around = new List<int>[vertexCount];
        for (int v = 0; v < vertexCount; v++) around[v] = new List<int>(counts[v]);
        var live = 0;
        for (int t = 0; t < triangleCount; t++)
        {
            int a = tri[t * 3], b = tri[t * 3 + 1], c = tri[t * 3 + 2];
            if (a == b || b == c || a == c) continue;   // つぶれた三角形は最初から捨てる
            alive[t] = true;
            live++;
            around[a].Add(t); around[b].Add(t); around[c].Add(t);
            var n = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            var length = n.Length();
            if (length <= 0) continue;
            var normal = n / length;
            var q = Quadric.Plane(normal.X, normal.Y, normal.Z, -Vector3.Dot(normal, positions[a]), length * 0.5);
            quadrics[a].Add(q); quadrics[b].Add(q); quadrics[c].Add(q);
        }

        // 縁 (三角形が 1 つの辺)
        var boundary = new bool[vertexCount];
        {
            // 辺を並べて数える (long のキーの Dictionary は、近い番号どうしだとハッシュが偏って遅い)
            var keys = new long[live * 3];
            var owners = new int[live * 3];
            var n = 0;
            for (int t = 0; t < triangleCount; t++)
            {
                if (!alive[t]) continue;
                for (int e = 0; e < 3; e++) { keys[n] = edgeKey(tri[t * 3 + e], tri[t * 3 + (e + 1) % 3]); owners[n++] = t; }
            }
            Array.Sort(keys, owners);
            for (int i = 0; i < n;)
            {
                int j = i + 1;
                while (j < n && keys[j] == keys[i]) j++;
                var count = j - i; var key = keys[i]; var t = owners[i];
                i = j;
                if (count != 1) continue;
                int a = (int)(key >> 32), b = (int)(key & 0xffffffff);
                boundary[a] = boundary[b] = true;
                if (!input.BoundaryPlanes) continue;
                var pa = positions[tri[t * 3]]; var pb = positions[tri[t * 3 + 1]]; var pc = positions[tri[t * 3 + 2]];
                var face = Vector3.Cross(pb - pa, pc - pa);
                var edge = positions[b] - positions[a];
                var side = Vector3.Cross(edge, face);
                var length = side.Length();
                if (length <= 0) continue;
                side /= length;
                var q = Quadric.Plane(side.X, side.Y, side.Z, -Vector3.Dot(side, positions[a]), edge.LengthSquared() * 10.0);
                quadrics[a].Add(q); quadrics[b].Add(q);
            }
        }

        var heap = new PriorityQueue<Candidate, double>();
        var mark = new int[vertexCount];
        var markValue = 0;

        bool canLeave(int u, int v)
        {
            if (control[u] == Locked) return false;
            if (control[u] == Chain) return chainA != null && chainB != null && (chainA[u] == v || chainB[u] == v);
            return true;   // 縁どうしの弦は collapse の形の確かめで弾く
        }

        // 誤差 + 辺の長さの 4 乗の少し (平らな所で誤差が 0 の時も短い辺から = 1 つの点に三角形が集まらない)
        double costOf(int u, int v)
        {
            var q = quadrics[u];
            q.Add(quadrics[v]);
            var length = (double)Vector3.DistanceSquared(positions[u], positions[v]);
            return Math.Max(0.0, q.Eval(positions[v])) + length * length * 1e-3;
        }

        void push(int u, int v)
        {
            if (removed[u] || removed[v] || !canLeave(u, v)) return;
            heap.Enqueue(new Candidate(u, v, stamp[u], stamp[v]), costOf(u, v));
        }

        void pushAround(int v)
        {
            markValue++;
            mark[v] = markValue;
            foreach (var t in around[v])
            {
                if (!alive[t]) continue;
                for (int k = 0; k < 3; k++)
                {
                    var w = tri[t * 3 + k];
                    if (mark[w] == markValue) continue;
                    mark[w] = markValue;
                    push(v, w);
                    push(w, v);
                }
            }
        }

        for (int v = 0; v < vertexCount; v++) if (around[v].Count > 0) pushAround(v);

        var shared = new List<int>();
        var others = new List<int>();
        var mapFrom = new List<int>();
        var mapTo = new List<int>();

        // u を v へつぶす。force = 形の確かめ (つながり / ウェッジ / 裏返り) を飛ばす
        bool collapse(int u, int v, bool force)
        {
            if (removed[u] || removed[v] || u == v) return false;
            shared.Clear(); others.Clear();
            foreach (var t in around[u])
            {
                if (!alive[t]) continue;
                if (tri[t * 3] == v || tri[t * 3 + 1] == v || tri[t * 3 + 2] == v) shared.Add(t); else others.Add(t);
            }
            if (shared.Count == 0) return false;   // もう辺ではない
            if (!force)
            {
                // 1 つの点に三角形を集めすぎない (細い三角形の扇になり、つぶすほど遅くなる)
                if (others.Count + around[v].Count - shared.Count > MaxValence) return false;
                // 縁どうしは縁の辺に沿う時だけ (縁の上の点を内側の辺でつぶすと、縁がくびれる)
                if (boundary[u] && boundary[v] && shared.Count != 1) return false;
                // つながり : u と v の共通の隣は、消える三角形の向かいの点だけ
                markValue++;
                foreach (var t in around[v])
                {
                    if (!alive[t]) continue;
                    for (int k = 0; k < 3; k++) mark[tri[t * 3 + k]] = markValue;
                }
                var opposite = markValue + 1;
                markValue++;
                foreach (var t in shared)
                    for (int k = 0; k < 3; k++) { var w = tri[t * 3 + k]; if (w != u && w != v) mark[w] = opposite; }
                foreach (var t in others)
                    for (int k = 0; k < 3; k++)
                    {
                        var w = tri[t * 3 + k];
                        if (w != u && mark[w] == opposite - 1) return false;
                    }
            }
            // ウェッジ : 消える三角形で u のウェッジ → v のウェッジ
            mapFrom.Clear(); mapTo.Clear();
            foreach (var t in shared)
            {
                int wu = -1, wv = -1;
                for (int k = 0; k < 3; k++)
                {
                    if (tri[t * 3 + k] == u) wu = wedge[t * 3 + k];
                    else if (tri[t * 3 + k] == v) wv = wedge[t * 3 + k];
                }
                var i = mapFrom.IndexOf(wu);
                if (i < 0) { mapFrom.Add(wu); mapTo.Add(wv); }
                else if (mapTo[i] != wv && !force) return false;   // 継ぎ目の端 (片側の 1 つが両側の 2 つになる)
            }
            foreach (var t in others)
            {
                for (int k = 0; k < 3; k++)
                    if (tri[t * 3 + k] == u && mapFrom.IndexOf(wedge[t * 3 + k]) < 0)
                    {
                        if (!force) return false;   // 継ぎ目を横切る
                        mapFrom.Add(wedge[t * 3 + k]); mapTo.Add(mapTo[0]);
                    }
            }
            // 裏返り / つぶれ
            if (!force)
            {
                foreach (var t in others)
                {
                    var p0 = positions[tri[t * 3]]; var p1 = positions[tri[t * 3 + 1]]; var p2 = positions[tri[t * 3 + 2]];
                    var before = Vector3.Cross(p1 - p0, p2 - p0);
                    var q0 = tri[t * 3] == u ? positions[v] : p0;
                    var q1 = tri[t * 3 + 1] == u ? positions[v] : p1;
                    var q2 = tri[t * 3 + 2] == u ? positions[v] : p2;
                    var after = Vector3.Cross(q1 - q0, q2 - q0);
                    var lb = before.Length(); var la = after.Length();
                    if (la <= lb * 1e-4f || la <= 0) return false;
                    if (lb > 0 && Vector3.Dot(before, after) < 0.2f * lb * la) return false;
                }
            }
            // つぶす
            foreach (var t in shared) alive[t] = false;
            live -= shared.Count;
            foreach (var t in others)
            {
                for (int k = 0; k < 3; k++)
                {
                    if (tri[t * 3 + k] != u) continue;
                    tri[t * 3 + k] = v;
                    wedge[t * 3 + k] = mapTo[mapFrom.IndexOf(wedge[t * 3 + k])];
                }
                var a = tri[t * 3]; var b = tri[t * 3 + 1]; var c = tri[t * 3 + 2];
                if (a == b || b == c || a == c) { alive[t] = false; live--; continue; }   // force の時だけ起きる
                around[v].Add(t);
            }
            around[v].RemoveAll(t => !alive[t]);
            around[u].Clear();
            removed[u] = true;
            quadrics[v].Add(quadrics[u]);
            stamp[u]++; stamp[v]++;
            if (control[u] == Chain && chainA != null && chainB != null)
            {
                var other = chainA[u] == v ? chainB[u] : chainA[u];
                if (control[v] == Chain) { if (chainA[v] == u) chainA[v] = other; else if (chainB[v] == u) chainB[v] = other; }
                if (other >= 0 && control[other] == Chain) { if (chainA[other] == u) chainA[other] = v; else if (chainB[other] == u) chainB[other] = v; }
            }
            result.Collapses++;
            if (force) result.ForcedCollapses++;
            pushAround(v);
            return true;
        }

        while (live > targetTriangles && heap.TryDequeue(out var c, out _))
        {
            if (removed[c.U] || removed[c.V] || stamp[c.U] != c.StampU || stamp[c.V] != c.StampV) continue;
            collapse(c.U, c.V, false);
        }

        // 線の点は全部つぶす (境目を隣の塊と同じ点だけにする)
        if (chainA != null && chainB != null)
        {
            for (int pass = 0; pass < 3; pass++)
            {
                var left = 0;
                for (int u = 0; u < vertexCount; u++)
                {
                    if (control[u] != Chain || removed[u] || around[u].Count == 0) continue;
                    var a = chainA[u]; var b = chainB[u];
                    double cost(int v) => v < 0 || removed[v] ? double.MaxValue : costOf(u, v);
                    var first = cost(a) <= cost(b) ? a : b;
                    var second = first == a ? b : a;
                    if (first >= 0 && collapse(u, first, false)) continue;
                    if (second >= 0 && collapse(u, second, false)) continue;
                    if (pass < 2) { left++; continue; }
                    if (first >= 0 && collapse(u, first, true)) continue;
                    if (second >= 0 && collapse(u, second, true)) continue;
                    left++;
                }
                if (left == 0) break;
            }
            for (int u = 0; u < vertexCount; u++)
                if (control[u] == Chain && !removed[u] && around[u].Any(t => alive[t])) result.RemainingChain++;
        }

        // 残った三角形
        var outTriangles = new List<int>(live * 3);
        var outWedges = new List<int>(live * 3);
        var outMaterials = new List<int>(live);
        for (int t = 0; t < triangleCount; t++)
        {
            if (!alive[t]) continue;
            for (int k = 0; k < 3; k++) { outTriangles.Add(tri[t * 3 + k]); outWedges.Add(wedge[t * 3 + k]); }
            outMaterials.Add(input.Materials.Length > t ? input.Materials[t] : 0);
        }
        result.Triangles = outTriangles.ToArray();
        result.Wedges = outWedges.ToArray();
        result.Materials = outMaterials.ToArray();
        return result;
    }

    private static long edgeKey(int a, int b) => a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a;
}
