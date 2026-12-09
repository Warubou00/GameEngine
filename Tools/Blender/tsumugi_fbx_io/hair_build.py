# ==========================================================================
# 髪のボーン (HB1) : 髪のメッシュから毛束と、その芯の線を求める (Blender の画面やモードには触らない計算だけ)
#   毛束 = つながった頂点の塊 (島)。merge_distance 以内に近い島どうしは 1 本にまとめる (間に見えない辺を足す)
#   根元 = 毛束の両端のうち頭の中心 (center) に近い方の端の頂点たち (strand の説明)
#   芯の線 = 根元からの面の上の最短距離 (Dijkstra) で頂点を輪切りにし、区間ごとの中心を並べる
#            面の上をたどるので曲がった毛束でも芯が外へ出ない。ならしてから長さを等間隔に取り直す
#   座標はすべてワールド
#   HB3 : 毛束の元を 3 通りに
#     - メッシュの面の印 (面の INT 属性 tsumugi_strand。0 以外の同じ番号のつながった面 = 1 本)。印が 1 つでもあれば印の面だけが毛束、
#       ほかの頂点は毛束にしない (親の骨に付く)。髪全体が 1 つにつながったメッシュ用
#     - カーブ (Curve) : 評価したメッシュ (ベベルなら筒) を同じ方法で。ハードのカーブ (Curves) : 1 本 = 1 毛束、最初の点が根元
#     - 根元の決め方 : 頭の中心に近い端 (AUTO / CURSOR)、または UV の V が大きい端 (UV_TOP) / 小さい端 (UV_BOTTOM) (板の髪)
# ==========================================================================
import heapq
import math
from collections import defaultdict, namedtuple

import bpy

from mathutils import Vector
from mathutils.kdtree import KDTree

STRAND_ATTR = "tsumugi_strand"   # 面の印 (INT、FACE)
BANDS = 32          # 芯の線を取る輪切りの数 (ボーンの数とは別。後で等間隔に取り直す)
SMOOTH_STEPS = 2

# points = 芯の線 (根元 → 毛先)、verts = 頂点の番号、length = 芯の線の長さ、dist = 頂点ごとの根元からの距離
Strand = namedtuple("Strand", "points verts length dist")


def world_coords(obj):
    mw = obj.matrix_world
    return [mw @ v.co for v in obj.data.vertices]


class _UnionFind:
    def __init__(self, n):
        self.parent = list(range(n))

    def find(self, a):
        p = self.parent
        while p[a] != a:
            p[a] = p[p[a]]
            a = p[a]
        return a

    def union(self, a, b):
        a, b = self.find(a), self.find(b)
        if a != b:
            self.parent[b] = a


def graph(mesh, coords, merge_distance=0.0):
    """戻り値 = (隣り合う頂点の一覧 [(相手, 距離)]、島の一覧 [[頂点の番号]])"""
    n = len(coords)
    adj = [[] for _ in range(n)]
    uf = _UnionFind(n)
    for e in mesh.edges:
        a, b = e.vertices
        w = (coords[a] - coords[b]).length
        adj[a].append((b, w))
        adj[b].append((a, w))
        uf.union(a, b)
    if merge_distance > 0.0 and n > 0:
        kd = KDTree(n)
        for i, co in enumerate(coords):
            kd.insert(co, i)
        kd.balance()
        for i, co in enumerate(coords):
            for _, j, d in kd.find_range(co, merge_distance):
                if j > i and uf.find(i) != uf.find(j):
                    adj[i].append((j, d))   # 島どうしの間に見えない辺 (根元からの距離がつながる)
                    adj[j].append((i, d))
                    uf.union(i, j)
    groups = {}
    for i in range(n):
        groups.setdefault(uf.find(i), []).append(i)
    return adj, list(groups.values())


def _dijkstra(adj, sources):
    dist = {s: 0.0 for s in sources}
    heap = [(0.0, s) for s in sources]
    heapq.heapify(heap)
    while heap:
        d, v = heapq.heappop(heap)
        if d > dist[v]:
            continue
        for u, w in adj[v]:
            nd = d + w
            if nd < dist.get(u, math.inf):
                dist[u] = nd
                heapq.heappush(heap, (nd, u))
    return dist


def _mean(points):
    s = Vector((0.0, 0.0, 0.0))
    for p in points:
        s += p
    return s / len(points)


def polyline_length(points):
    return sum((points[i + 1] - points[i]).length for i in range(len(points) - 1))


def smooth(points, steps=SMOOTH_STEPS):
    """両端は動かさずに、中の点を隣の点の中ほどへ寄せる"""
    pts = [p.copy() for p in points]
    for _ in range(steps):
        pts = [pts[0]] + [(pts[i] * 2.0 + pts[i - 1] + pts[i + 1]) / 4.0 for i in range(1, len(pts) - 1)] + [pts[-1]]
    return pts


def resample(points, segments):
    """線を長さが等しい segments 個に分けた segments + 1 個の点"""
    total = polyline_length(points)
    out = [points[0].copy()]
    if total <= 0.0:
        return out + [points[-1].copy() for _ in range(segments)]
    i, walked = 0, 0.0
    for k in range(1, segments):
        target = total * k / segments
        while i < len(points) - 2 and walked + (points[i + 1] - points[i]).length < target:
            walked += (points[i + 1] - points[i]).length
            i += 1
        seg = (points[i + 1] - points[i]).length
        t = 0.0 if seg <= 0.0 else min(max((target - walked) / seg, 0.0), 1.0)
        out.append(points[i].lerp(points[i + 1], t))
    out.append(points[-1].copy())
    return out


def _farthest(dist, verts):
    return max(verts, key=lambda v: dist.get(v, -1.0))


def _band_points(coords, verts, dist, far):
    sums = [Vector((0.0, 0.0, 0.0)) for _ in range(BANDS)]
    counts = [0] * BANDS
    for v in verts:
        b = min(int(dist.get(v, 0.0) / far * BANDS), BANDS - 1)
        sums[b] += coords[v]
        counts[b] += 1
    return [sums[b] / counts[b] for b in range(BANDS) if counts[b] > 0]


def _end_verts(coords, verts, dist, far, end, axis, tolerance):
    """端の頂点たち : 端 (end) から芯の向き (axis) に沿って tolerance × 長さ以内。巻いて戻ってきた先 (距離が長さの 1/4 より先) は入れない"""
    near = [v for v in verts if dist.get(v, 0.0) <= far * 0.25]
    proj = {v: (coords[v] - end).dot(axis) for v in near}
    lo = min(proj.values())
    return [v for v in near if proj[v] <= lo + tolerance * far + 1e-6]


def strand(coords, adj, verts, root_key, root_tolerance):
    """1 本の毛束の芯の線。短すぎて線にならない時は None
    1. 両端 : 適当な頂点から一番遠い頂点 A、A から一番遠い頂点 B (面の上の距離)。root_key の小さい方が根元 (頭の中心に近い / UV)
       (頭に一番近い頂点を根元にすると、頭の横を垂れる髪では途中の頂点が選ばれてしまう)
    2. 根元の端の頂点たち : 端の頂点からのおおまかな芯の向きに沿って、端から root_tolerance × 長さ以内
       (板の髪の根元の辺の両方の角を入れる。角 1 つだけからだと芯が斜めにずれる)
    3. その頂点たちからの距離で輪切りにして、区間ごとの中心を並べる"""
    d = _dijkstra(adj, [verts[0]])
    a = _farthest(d, verts)
    da = _dijkstra(adj, [a])
    b = _farthest(da, verts)
    far0 = da.get(b, 0.0)
    if far0 <= 1e-6:
        return None
    if root_key(b) < root_key(a):
        a, da = b, _dijkstra(adj, [b])
        far0 = max(da.get(v, 0.0) for v in verts)
    rough = [coords[a]] + _band_points(coords, verts, da, far0)
    ahead = rough[min(len(rough) - 1, max(1, len(rough) // 6))]
    axis = ahead - coords[a]
    if axis.length <= 1e-9:
        axis = rough[-1] - coords[a]
    axis.normalize()
    sources = _end_verts(coords, verts, da, far0, coords[a], axis, root_tolerance)
    dist = _dijkstra(adj, sources)
    far = max(dist.get(v, 0.0) for v in verts)
    if far <= 1e-6:
        return None
    bands = _band_points(coords, verts, dist, far)
    # 毛先も同じ形で : 最後の点から少し戻った点への向きで、端から root_tolerance × 長さ以内の頂点の中心
    #   (一番遠い頂点だけだと、筒の毛先では輪の片側に寄る)
    back = bands[max(0, len(bands) - 1 - max(1, len(bands) // 6))]
    t = _farthest(dist, verts)
    tip_axis = back - coords[t]
    if tip_axis.length <= 1e-9:
        tip_axis = bands[0] - coords[t]
    tip_axis.normalize()
    flipped = {v: far - dist.get(v, 0.0) for v in verts}
    tips = _end_verts(coords, verts, flipped, far, coords[t], tip_axis, root_tolerance)
    root = _mean([coords[v] for v in sources])
    tip = _mean([coords[v] for v in tips])
    points = smooth([root] + bands + [tip])
    return Strand(points, verts, polyline_length(points), dist)


def bone_count(length, mode, count, bone_length, min_bones, max_bones):
    if mode == "COUNT":
        return max(1, count)
    n = int(round(length / bone_length)) if bone_length > 0.0 else 1
    return max(max(1, min_bones), min(n, max(min_bones, max_bones)))


def strand_marks(mesh):
    """面の印の一覧 (面の数)。印の属性が無いか、すべて 0 なら None"""
    attr = mesh.attributes.get(STRAND_ATTR)
    if attr is None or attr.domain != "FACE" or attr.data_type != "INT" or len(mesh.polygons) == 0:
        return None
    marks = [0] * len(mesh.polygons)
    attr.data.foreach_get("value", marks)
    return marks if any(marks) else None


def _components(adj, verts):
    seen, out = set(), []
    for v in verts:
        if v in seen:
            continue
        comp, stack = [], [v]
        seen.add(v)
        while stack:
            x = stack.pop()
            comp.append(x)
            for y, _ in adj[x]:
                if y not in seen:
                    seen.add(y)
                    stack.append(y)
        out.append(comp)
    return out


def mesh_pieces(mesh, coords, merge_distance):
    """戻り値 = (毛束の元 [(頂点の一覧, 隣の一覧)], 毛束にしない頂点 [[頂点の番号]])
    印の無いメッシュ = 島 (と近い島をまとめた物)。印のあるメッシュ = 同じ印のつながった面 (印の無い頂点は毛束にしない)"""
    marks = strand_marks(mesh)
    if marks is None:
        adj, islands = graph(mesh, coords, merge_distance)
        return [(v, adj) for v in islands], []
    edges = defaultdict(set)
    marked = set()
    for poly, m in zip(mesh.polygons, marks):
        if m:
            edges[m].update(poly.edge_keys)
            marked.update(poly.vertices)
    pieces = []
    for m in sorted(edges):
        adj = defaultdict(list)
        for a, b in edges[m]:
            w = (coords[a] - coords[b]).length
            adj[a].append((b, w))
            adj[b].append((a, w))
        for comp in _components(adj, sorted(adj)):   # 同じ印でも離れた面は別の毛束
            pieces.append((comp, adj))
    rest = [i for i in range(len(coords)) if i not in marked]
    return pieces, ([rest] if rest else [])


def uv_v(mesh):
    """頂点ごとの UV の V (使っている面の角の平均)。UV が無ければ None"""
    uv = mesh.uv_layers.active
    if uv is None or len(mesh.loops) == 0:
        return None
    n = len(mesh.loops)
    vi = [0] * n
    mesh.loops.foreach_get("vertex_index", vi)
    co = [0.0] * (n * 2)
    uv.data.foreach_get("uv", co)
    sums = [0.0] * len(mesh.vertices)
    counts = [0] * len(mesh.vertices)
    for i, v in enumerate(vi):
        sums[v] += co[i * 2 + 1]
        counts[v] += 1
    return [sums[i] / counts[i] if counts[i] else 0.0 for i in range(len(sums))]


def root_key(mesh, coords, center, mode):
    """頂点 → 小さいほど根元らしい数"""
    if mode in ("UV_TOP", "UV_BOTTOM"):
        vv = uv_v(mesh)
        if vv is not None:
            sign = -1.0 if mode == "UV_TOP" else 1.0
            return lambda v: sign * vv[v]
    return lambda v: (coords[v] - center).length


def _mesh_strands(mesh, coords, center, merge_distance, root_tolerance, min_length, root_mode):
    pieces, rest = mesh_pieces(mesh, coords, merge_distance)
    key = root_key(mesh, coords, center, root_mode)
    strands, skipped = [], list(rest)
    for verts, adj in pieces:
        s = strand(coords, adj, verts, key, root_tolerance) if len(verts) >= 2 else None
        if s is None or s.length < min_length:
            skipped.append(verts)
            continue
        strands.append(s)
    return strands, skipped


def _curves_strands(obj, min_length):
    """ハードのカーブ (Curves) : 1 本 = 1 毛束、最初の点が根元 (頭に生えている側)"""
    mw = obj.matrix_world
    pos = obj.data.points
    strands, skipped = [], 0
    for c in obj.data.curves:
        pts = []
        for i in range(c.first_point_index, c.first_point_index + c.points_length):
            p = mw @ Vector(pos[i].position)
            if not pts or (p - pts[-1]).length > 1e-7:
                pts.append(p)
        length = polyline_length(pts) if len(pts) >= 2 else 0.0
        if length < max(min_length, 1e-6):
            skipped += 1
            continue
        strands.append(Strand(pts, [], length, {}))
    return strands, skipped


def find_strands(obj, center, merge_distance, root_tolerance, min_length, root_mode="AUTO"):
    """戻り値 = (毛束の一覧、毛束にしない頂点の一覧 [[頂点の番号]] (メッシュだけ。カーブは捨てた数の分の空の一覧))。
    毛束は根元から見た向きの順ではない (並べるのは呼ぶ側)"""
    if obj.type == "MESH":
        return _mesh_strands(obj.data, world_coords(obj), center, merge_distance, root_tolerance, min_length, root_mode)
    if obj.type == "CURVES":
        strands, n = _curves_strands(obj, min_length)
        return strands, [[] for _ in range(n)]
    if obj.type == "CURVE":
        ev = obj.evaluated_get(bpy.context.evaluated_depsgraph_get())
        mesh = ev.to_mesh()
        try:
            mw = ev.matrix_world
            coords = [mw @ v.co for v in mesh.vertices]
            strands, skipped = _mesh_strands(mesh, coords, center, merge_distance, root_tolerance, min_length, "AUTO")
        finally:
            ev.to_mesh_clear()
        return [Strand(s.points, [], s.length, {}) for s in strands], [[] for _ in skipped]
    return [], []


def direction_group(root, center):
    """アーマチュアの空間で頭の中心から見た根元の向き : F (前 = -Y) / B (後ろ) / L (+X) / R (-X)。並べる角度も返す"""
    v = root - center
    angle = math.atan2(v.x, -v.y)   # 0 = 前、+ = キャラの左 (+X)
    if abs(v.x) > abs(v.y):
        return ("L" if v.x > 0.0 else "R"), angle
    if v.y <= 0.0:
        return "F", angle
    return "B", angle % (2.0 * math.pi)   # 後ろは ±180° をまたがないように
