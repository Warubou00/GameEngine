# ==========================================================================
# Stage (ST4 / 1.6.0) : 大きな地形のメッシュをエンジン向けに整える
#   エンジンは描く / 画面の外で省く の単位がオブジェクト (包み球) なので、大きなステージは分けて置く (Place by Nodes)
#   Split into Chunks : 選んだメッシュを 横 (X) x 奥 (Y) のマスに分ける (面の中心がどのマスにあるか)。
#                       名前は <Base>_Chunk_X_Y、原点は各ブロックの箱の中心。元のメッシュは隠して残す。
#                       ブロックの境目の頂点に頂点グループ TsumugiSeam を付ける (スカートの場所)
#   Make LODs         : 全ブロックに Mesh LOD の Make LODs (割合は Mesh LOD の欄)
#   Add Skirts        : 隣のブロックが別の LOD の時の境目のすき間を隠す帯。境目の縁から面の裏 (法線の逆) へ垂らす。
#                       深さ = 境目の頂点ごとに (自分の LOD0 までの距離 + 向こうのブロックの LOD と LOD0 の差) x Depth Scale (Min Depth より浅くしない。崖だけ深い)。
#                       粗い LOD の縁は自分のブロックの側へ下がって細い隙間ができるので、LOD1 以降は外へも 深さ x Spread だけ斜めに出す
#                       (LOD0 はまっすぐ裏へ。外へ出すと近くの曲がった地面から帯がはみ出して見えた)。全部の LOD に付ける
#                       (面の属性 tsumugi_skirt = 1。作り直す時は消してから付ける。Make LODs は LOD0 の帯を写さない)
#   Make Collision    : 元のメッシュ (無ければ LOD0 のブロックをつないだ物) を間引いて <Base>_COL (UV / マテリアル無し)。
#                       元の形から一番離れた距離を出す
#   Check Stage       : ブロック / LOD / 帯 / 当たり / 境目の頂点が隣と合っているか
#   Export Stage      : ブロック (全 LOD) + <Base>_COL を <Base>.mod.fbx に書く (アーマチュアは要らない)
# ==========================================================================
import os
import re

import bmesh
import bpy
import numpy as np
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, PointerProperty, StringProperty
from bpy_extras.io_utils import ExportHelper
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree
from mathutils.kdtree import KDTree

from . import fbx_settings, lod_ops, texture_io

SEAM_GROUP = "TsumugiSeam"
SKIRT_ATTR = lod_ops.SKIRT_ATTR
_CELL_ATTR = "tsumugi_cell"
_MAT_ATTR = "tsumugi_material"
_CHUNK = re.compile(r"^(.+)_Chunk_(\d+)_(\d+)$")


def chunk_name(base, x, y):
    return f"{base}_Chunk_{x}_{y}"


def parse_chunk(name):
    """名前 → (Base, X, Y, LOD の番号 (_LODn が無ければ 0)) / ブロックでなければ None"""
    plain, level = lod_ops.split(name)
    m = _CHUNK.match(plain)
    if not m:
        return None
    return m.group(1), int(m.group(2)), int(m.group(3)), max(level, 0)


def collision_name(base):
    return f"{base}_COL"


def stage_base(obj):
    """選んだ物からステージの名前 (Base) を決める"""
    if obj is None:
        return ""
    c = parse_chunk(obj.name)
    if c:
        return c[0]
    if obj.name.endswith("_COL"):
        return obj.name[:-4]
    return lod_ops.split(obj.name)[0]


def chunks_of(objects, base):
    """{(X, Y): {LOD: obj}}"""
    found = {}
    for o in objects:
        if o.type != "MESH":
            continue
        c = parse_chunk(o.name)
        if c and c[0] == base:
            found.setdefault((c[1], c[2]), {})[c[3]] = o
    return found


def _world_coords(mesh, matrix):
    co = np.empty(len(mesh.vertices) * 3, dtype=np.float64)
    mesh.vertices.foreach_get("co", co)
    co = co.reshape(-1, 3)
    m = np.array(matrix, dtype=np.float64)
    return co @ m[:3, :3].T + m[:3, 3]


def _remove_object(o):
    data = o.data
    bpy.data.objects.remove(o, do_unlink=True)
    if data is not None and data.users == 0 and isinstance(data, bpy.types.Mesh):
        bpy.data.meshes.remove(data)


def _bmesh_world(obj, skip_skirts=True):
    """obj の形をワールドの座標の bmesh に (帯は除く)"""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    if skip_skirts:
        lod_ops.remove_skirt_faces(bm)
    bm.transform(obj.matrix_world)
    return bm


# ---------------------------------------------------------------------
# 分ける
# ---------------------------------------------------------------------

def split_chunks(context, obj, nx, ny, keep_source=True):
    """obj を nx x ny のブロックに分ける。戻り値 = 作ったブロック"""
    if obj.type != "MESH":
        raise ValueError(f"'{obj.name}' is not a mesh")
    if parse_chunk(obj.name):
        raise ValueError(f"'{obj.name}' is already a chunk (select the whole mesh)")
    base, level = lod_ops.split(obj.name)
    if level > 0:
        raise ValueError(f"'{obj.name}' is a lower LOD (select the whole mesh)")
    # 前のブロックを消す (作り直す)
    for cell in chunks_of(context.scene.objects, base).values():
        for o in cell.values():
            _remove_object(o)

    depsgraph = context.evaluated_depsgraph_get()
    mesh = bpy.data.meshes.new_from_object(obj.evaluated_get(depsgraph))   # モディファイアをかけた形
    mesh.name = base + "_split"
    matrix = obj.matrix_world.copy()
    if len(mesh.polygons) == 0:
        bpy.data.meshes.remove(mesh)
        raise ValueError(f"'{obj.name}' has no faces")

    # 面の中心 (ワールド) → マス
    centers = np.empty(len(mesh.polygons) * 3, dtype=np.float64)
    mesh.polygons.foreach_get("center", centers)
    m = np.array(matrix, dtype=np.float64)
    centers = centers.reshape(-1, 3) @ m[:3, :3].T + m[:3, 3]
    world = _world_coords(mesh, matrix)
    lo, hi = world.min(axis=0), world.max(axis=0)
    size = np.maximum(hi - lo, 1e-9)
    ix = np.clip(((centers[:, 0] - lo[0]) / size[0] * nx).astype(np.int64), 0, nx - 1)
    iy = np.clip(((centers[:, 1] - lo[1]) / size[1] * ny).astype(np.int64), 0, ny - 1)
    cell = (ix * ny + iy).astype(np.int32)

    # 境目の辺 (両側の面が別のマス) の頂点 → TsumugiSeam
    loop_count = len(mesh.loops)
    loop_edges = np.empty(loop_count, dtype=np.int64)
    mesh.loops.foreach_get("edge_index", loop_edges)
    totals = np.empty(len(mesh.polygons), dtype=np.int64)
    mesh.polygons.foreach_get("loop_total", totals)
    loop_cell = np.repeat(cell, totals)
    edge_min = np.full(len(mesh.edges), np.iinfo(np.int32).max, dtype=np.int64)
    edge_max = np.full(len(mesh.edges), -1, dtype=np.int64)
    np.minimum.at(edge_min, loop_edges, loop_cell)
    np.maximum.at(edge_max, loop_edges, loop_cell)
    seam_edges = np.nonzero((edge_max >= 0) & (edge_min != edge_max))[0]
    edge_verts = np.empty(len(mesh.edges) * 2, dtype=np.int64)
    mesh.edges.foreach_get("vertices", edge_verts)
    seam_verts = np.unique(edge_verts.reshape(-1, 2)[seam_edges].ravel())

    # マスを面の属性に、元のマテリアルの番号を別の属性に入れ、マテリアルの番号をマスにして 1 回で分ける
    materials = list(mesh.materials)
    original_index = np.empty(len(mesh.polygons), dtype=np.int32)
    mesh.polygons.foreach_get("material_index", original_index)
    mesh.attributes.new(_CELL_ATTR, "INT", "FACE").data.foreach_set("value", cell)
    mesh.attributes.new(_MAT_ATTR, "INT", "FACE").data.foreach_set("value", original_index)
    used = np.unique(cell)
    remap = np.zeros(nx * ny, dtype=np.int32)
    remap[used] = np.arange(len(used), dtype=np.int32)
    mesh.materials.clear()
    for _ in used:
        mesh.materials.append(None)
    mesh.polygons.foreach_set("material_index", remap[cell])
    mesh.update()

    work = bpy.data.objects.new(base + "_split", mesh)
    for c in obj.users_collection:
        c.objects.link(work)
    work.parent = obj.parent
    work.matrix_world = matrix
    if len(seam_verts):
        work.vertex_groups.new(name=SEAM_GROUP).add(seam_verts.tolist(), 1.0, "REPLACE")

    view_layer = context.view_layer
    for o in context.selected_objects:
        o.select_set(False)
    work.hide_set(False)
    work.select_set(True)
    view_layer.objects.active = work
    if len(used) > 1:
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.separate(type="MATERIAL")
        bpy.ops.object.mode_set(mode="OBJECT")
    pieces = [o for o in context.selected_objects if o.type == "MESH"]
    if work not in pieces:
        pieces.append(work)

    made = []
    for piece in pieces:
        pm = piece.data
        if len(pm.polygons) == 0:
            _remove_object(piece)
            continue
        cell_id = pm.attributes[_CELL_ATTR].data[0].value
        x, y = divmod(int(cell_id), ny)
        # マテリアルを元に戻す
        idx = np.empty(len(pm.polygons), dtype=np.int32)
        pm.attributes[_MAT_ATTR].data.foreach_get("value", idx)
        pm.materials.clear()
        for mat in materials:
            pm.materials.append(mat)
        pm.polygons.foreach_set("material_index", idx)
        pm.attributes.remove(pm.attributes[_CELL_ATTR])
        pm.attributes.remove(pm.attributes[_MAT_ATTR])
        # 原点 = ブロックの箱の中心 (モデルの空間)
        co = np.empty(len(pm.vertices) * 3, dtype=np.float64)
        pm.vertices.foreach_get("co", co)
        co = co.reshape(-1, 3)
        center = Vector(((co.min(axis=0) + co.max(axis=0)) * 0.5).tolist())
        pm.transform(Matrix.Translation(-center))
        pm.update()
        name = chunk_name(base, x, y)
        piece.name = name
        pm.name = name
        piece.matrix_world = matrix @ Matrix.Translation(center)
        made.append(piece)
    if not keep_source:
        _remove_object(obj)
    else:
        obj.hide_set(True)
    for o in made:
        o.select_set(True)
    if made:
        view_layer.objects.active = made[0]
    made.sort(key=lambda o: o.name)
    return made


# ---------------------------------------------------------------------
# LOD (全ブロック)
# ---------------------------------------------------------------------

def make_chunk_lods(context, base, ratios, hide):
    made = 0
    for (x, y), levels in sorted(chunks_of(context.scene.objects, base).items()):
        lod0 = levels.get(0)
        if lod0 is None:
            continue
        made += len(lod_ops.make_lods(context, lod0, ratios, hide))
    return made


# ---------------------------------------------------------------------
# 帯 (スカート)
# ---------------------------------------------------------------------

def _seam_weights(bm, obj):
    group = obj.vertex_groups.get(SEAM_GROUP)
    deform = bm.verts.layers.deform.active
    if group is None or deform is None:
        return None
    gi = group.index
    return {v: v[deform].get(gi, 0.0) >= 0.5 for v in bm.verts}


def _seam_boundary_edges(bm, seam):
    return [e for e in bm.edges if e.is_boundary and seam.get(e.verts[0]) and seam.get(e.verts[1])]


def _seam_points(obj):
    """obj の境目の縁の頂点 (ワールド。帯は除く)"""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    lod_ops.remove_skirt_faces(bm)
    seam = _seam_weights(bm, obj)
    mw = obj.matrix_world
    points = list({v: mw @ v.co for e in _seam_boundary_edges(bm, seam) for v in e.verts}.values()) if seam else []
    bm.free()
    return points


def lod_deviation(lod, lod0):
    """境目での lod と LOD0 のずれ (ワールド) : lod の境目の頂点から LOD0 の面までと、LOD0 の境目の頂点から lod の面まで
    (粗い LOD の縁は上下にずれるだけでなく、自分のブロックの側へ下がる) の一番大きな距離"""
    worst = 0.0
    for points_of, surface in ((lod, lod0), (lod0, lod)):
        bm = _bmesh_world(surface)
        tree = BVHTree.FromBMesh(bm)
        bm.free()
        for p in _seam_points(points_of):
            hit = tree.find_nearest(p)
            if hit[0] is not None:
                worst = max(worst, hit[3])
    return worst


def add_skirt(obj, depth, spread=1.0):
    """obj の境目の縁から面の裏へ depth (ワールドの長さ)、ブロックの外へ depth x spread の帯を付ける。戻り値 = 足した面の数
    depth は数か、頂点のワールドの位置 → 深さ の関数 (縁に沿って隣の頂点と大きい方にそろえる)"""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    lod_ops.remove_skirt_faces(bm)
    seam = _seam_weights(bm, obj)
    if not seam:
        bm.to_mesh(obj.data)
        bm.free()
        return 0
    bm.normal_update()
    scale = obj.matrix_world.to_scale()
    to_local = 1.0 / max((abs(scale.x) + abs(scale.y) + abs(scale.z)) / 3.0, 1e-9)
    layer = bm.faces.layers.int.get(SKIRT_ATTR) or bm.faces.layers.int.new(SKIRT_ATTR)
    # 角の属性 (UV / 色) は帯の上下に縁の値を写す (Blender 5.3 の BMFace.copy_from は面を壊すので使わない)
    corner_layers = list(bm.loops.layers.uv.values()) + list(bm.loops.layers.color.values()) + list(bm.loops.layers.float_color.values())
    edges = _seam_boundary_edges(bm, seam)
    # 縁の外向き (面の中で縁に直角、ブロックの外へ)。粗い LOD の縁は自分のブロックの側へ下がるので、帯を斜めに外へも出して隙間を覆う
    outward = {}
    for e in edges:
        f = e.link_faces[0]
        loop = next(l for l in f.loops if l.edge == e)
        d = (loop.link_loop_next.vert.co - loop.vert.co).cross(f.normal)
        if d.length > 1e-12:
            d.normalize()
            for v in e.verts:
                outward[v] = outward.get(v, Vector()) + d
    mw = obj.matrix_world
    raw = {v: (depth(mw @ v.co) if callable(depth) else depth) for v in outward.keys() | {v for e in edges for v in e.verts}}
    deep = dict(raw)
    for e in edges:   # 縁に沿って隣と大きい方に (帯の下の線をなめらかに)
        a, b = e.verts
        m = max(raw[a], raw[b])
        deep[a] = max(deep[a], m)
        deep[b] = max(deep[b], m)
    below = {}
    for e in edges:
        for v in e.verts:
            if v not in below:
                n = v.normal if v.normal.length > 1e-8 else Vector((0.0, 0.0, 1.0))
                o = outward.get(v, Vector())
                o = o.normalized() if o.length > 1e-8 else Vector()
                below[v] = bm.verts.new(v.co + (o * spread - n.normalized()) * (deep[v] * to_local))
    added = 0
    for e in edges:
        f = e.link_faces[0]
        loop = next(l for l in f.loops if l.edge == e)
        a, b = loop.vert, loop.link_loop_next.vert
        try:
            face = bm.faces.new((b, a, below[a], below[b]))
        except ValueError:   # 同じ面がもうある
            continue
        face.material_index = f.material_index
        face[layer] = 1
        face.smooth = False
        src = {a: loop, b: loop.link_loop_next}
        for new_loop, v in zip(face.loops, (b, a, a, b)):
            for cl in corner_layers:
                value = src[v][cl]
                if hasattr(value, "uv"):
                    new_loop[cl].uv = value.uv
                else:
                    new_loop[cl] = value
        e.smooth = False   # 元の面の法線に帯を混ぜない
        added += 1
    bm.to_mesh(obj.data)
    bm.free()
    obj.data.update()
    return added


def add_skirts(context, base, scale, min_depth, fixed_depth=0.0, spread=2.0):
    """全ブロック / 全 LOD に帯。深さは境目の頂点ごと : (自分の LOD0 の面まで + 向こうのブロックの LOD が向こうの LOD0 よりどれだけ遠いか) x scale
    (Min Depth より浅くしない。崖などずれの大きい所だけ深くなる)。fixed_depth > 0 なら全部その深さ。
    戻り値 = (一番深い帯, 帯の面の数, 一番大きなずれ, 帯の深さの平均)"""
    chunks = chunks_of(context.scene.objects, base)
    trees = {}
    for key, levels in chunks.items():
        for level, o in levels.items():
            bm = _bmesh_world(o)
            trees[(key, level)] = BVHTree.FromBMesh(bm)
            bm.free()
    owners = [(p, key) for key, levels in chunks.items() if 0 in levels for p in _seam_points(levels[0])]
    kd = KDTree(max(len(owners), 1))
    for i, (p, _) in enumerate(owners):
        kd.insert(p, i)
    kd.balance()
    stats = {"worst": 0.0, "deepest": 0.0, "sum": 0.0, "n": 0}

    def depth_of(own, p):
        if fixed_depth > 0.0:
            d = fixed_depth
        else:
            # 自分のずれ (自分の LOD0 の面まで) + 向こうのブロックの LOD が向こうの LOD0 よりどれだけ遠いか
            # (向こうの LOD0 までの距離を引く : 島の縁などで向こうのブロックがそもそも離れている所を深くしない)
            def dist(key, level):
                hit = trees[(key, level)].find_nearest(p) if (key, level) in trees else (None,)
                return hit[3] if hit[0] is not None else 0.0
            gap_other = 0.0
            for n in {owners[i][1] for _, i, _ in kd.find_n(p, 8)} - {own}:
                base0 = dist(n, 0)
                for level in chunks[n]:
                    if level > 0:
                        gap_other = max(gap_other, dist(n, level) - base0)
            gap = dist(own, 0) + gap_other
            stats["worst"] = max(stats["worst"], gap)
            d = max(min_depth, gap * scale)
        stats["deepest"] = max(stats["deepest"], d)
        stats["sum"] += d
        stats["n"] += 1
        return d

    faces = 0
    for key, levels in chunks.items():
        for level, o in levels.items():
            # LOD0 の縁は正しい境目の上にあるので外へは出さない (出すと曲がった地面から帯がはみ出して見える)。
            # 外へ出すのは、縁が自分の側へ下がる LOD1 以降だけ (遠くでしか描かれない)
            faces += add_skirt(o, (lambda p, key=key: depth_of(key, p)) if owners else max(min_depth, fixed_depth), spread if level > 0 else 0.0)
    mean = stats["sum"] / stats["n"] if stats["n"] else 0.0
    return stats["deepest"], faces, stats["worst"], mean


def skirt_face_count(obj):
    attr = obj.data.attributes.get(SKIRT_ATTR)
    if attr is None or attr.domain != "FACE":
        return 0
    values = np.empty(len(obj.data.polygons), dtype=np.int32)
    attr.data.foreach_get("value", values)
    return int((values != 0).sum())


# ---------------------------------------------------------------------
# 当たり
# ---------------------------------------------------------------------

def make_collision(context, base, ratio, samples=20000):
    """<Base>_COL を作る。戻り値 = (obj, 三角形の数, 一番離れた距離, 平均の距離)"""
    source = context.scene.objects.get(base)
    if source is not None and (source.type != "MESH" or parse_chunk(source.name)):
        source = None
    bm = bmesh.new()
    if source is not None:
        depsgraph = context.evaluated_depsgraph_get()
        tmp = bpy.data.meshes.new_from_object(source.evaluated_get(depsgraph))
        tmp.transform(source.matrix_world)
        bm.from_mesh(tmp)
        bpy.data.meshes.remove(tmp)
    else:
        chunks = chunks_of(context.scene.objects, base)
        if not chunks:
            bm.free()
            raise ValueError(f"No '{base}' mesh or '{base}_Chunk_X_Y' chunks")
        for levels in chunks.values():
            lod0 = levels.get(0)
            if lod0 is None:
                continue
            part = _bmesh_world(lod0)
            tmp = bpy.data.meshes.new("tsumugi_col_tmp")
            part.to_mesh(tmp)
            part.free()
            bm.from_mesh(tmp)   # 足していく
            bpy.data.meshes.remove(tmp)
        bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=1e-5)   # 境目をつなぎ直す
    reference = bm.copy()
    name = collision_name(base)
    old = bpy.data.objects.get(name)
    if old is not None:
        _remove_object(old)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    # UV / 色 / マテリアル / 頂点グループ / 帯の印は要らない
    for uv in list(mesh.uv_layers):
        mesh.uv_layers.remove(uv)
    for attr in list(mesh.color_attributes):
        mesh.color_attributes.remove(attr)
    if mesh.attributes.get(SKIRT_ATTR) is not None:
        mesh.attributes.remove(mesh.attributes[SKIRT_ATTR])
    mesh.materials.clear()
    col = bpy.data.objects.new(name, mesh)
    collections = (source.users_collection if source is not None else None) or [context.scene.collection]
    for c in collections:
        c.objects.link(col)
    mod = col.modifiers.new("COL", "DECIMATE")
    mod.decimate_type = "COLLAPSE"
    mod.ratio = max(0.0005, min(1.0, ratio))
    mod.use_collapse_triangulate = True
    depsgraph = context.evaluated_depsgraph_get()
    result = bpy.data.meshes.new_from_object(col.evaluated_get(depsgraph))
    col.modifiers.clear()
    col.data = result
    result.name = name
    if mesh.users == 0:
        bpy.data.meshes.remove(mesh)
    # 元の形からの距離 (元の頂点を間引いて調べる)
    tree = BVHTree.FromObject(col, context.evaluated_depsgraph_get())
    reference.verts.ensure_lookup_table()
    count = len(reference.verts)
    step = max(1, count // max(samples, 1))
    worst, total, n = 0.0, 0.0, 0
    for i in range(0, count, step):
        hit = tree.find_nearest(reference.verts[i].co)
        if hit[0] is not None:
            worst = max(worst, hit[3])
            total += hit[3]
            n += 1
    reference.free()
    return col, lod_ops.triangle_count(col), worst, (total / n if n else 0.0)


# ---------------------------------------------------------------------
# 確かめる (戻り値 = [(ERROR / WARNING / INFO, 文, "")])
# ---------------------------------------------------------------------

def check_items(objects, base):
    items = []
    objects = list(objects)
    chunks = chunks_of(objects, base)
    if not chunks:
        return [("ERROR", f"No chunks named {base}_Chunk_X_Y (Split into Chunks)", "")]
    level_sets = {tuple(sorted(levels)) for levels in chunks.values()}
    deepest = max(max(levels) for levels in chunks.values())
    tris = {}
    for (x, y), levels in chunks.items():
        if 0 not in levels:
            items.append(("ERROR", f"'{chunk_name(base, x, y)}' : no LOD0", ""))
        for level, o in levels.items():
            tris[level] = tris.get(level, 0) + lod_ops.triangle_count(o)
    if len(level_sets) > 1:
        items.append(("WARNING", f"The chunks have different LODs ({' / '.join(str(list(s)) for s in sorted(level_sets))}) : run Make LODs on all chunks", ""))
    items += [("WARNING", t, "") for level, t, _ in lod_ops.check_items(objects) if base + "_Chunk_" in t]
    if deepest > 0:
        no_skirt = sorted(o.name for levels in chunks.values() for o in levels.values() if skirt_face_count(o) == 0 and o.vertex_groups.get(SEAM_GROUP))
        if no_skirt:
            items.append(("WARNING", f"{len(no_skirt)} chunk meshes have no skirts (gaps can show between chunks of different LODs) : Add Skirts", ""))
    if not any(o.vertex_groups.get(SEAM_GROUP) for levels in chunks.values() for o in levels.values()) and len(chunks) > 1:
        items.append(("WARNING", f"The chunks have no '{SEAM_GROUP}' vertex group, so skirts cannot be made (split again with Split into Chunks)", ""))
    col = next((o for o in objects if o.name == collision_name(base)), None)
    if col is None:
        items.append(("WARNING", f"No {collision_name(base)} (collision mesh) : Make Collision", ""))
    elif col.type == "MESH" and (len(col.data.uv_layers) or len(col.data.materials)):
        items.append(("WARNING", f"'{col.name}' has UVs / materials (not needed for collision)", ""))
    # 境目の頂点が隣のブロックと合っているか (LOD0、帯は除く)
    points = []
    for (x, y), levels in chunks.items():
        lod0 = levels.get(0)
        if lod0 is None or lod0.vertex_groups.get(SEAM_GROUP) is None:
            continue
        bm = bmesh.new()
        bm.from_mesh(lod0.data)
        lod_ops.remove_skirt_faces(bm)
        seam = _seam_weights(bm, lod0)
        if seam:
            mw = lod0.matrix_world
            for e in _seam_boundary_edges(bm, seam):
                for v in e.verts:
                    points.append((mw @ v.co, (x, y)))
        bm.free()
    if points:
        kd = KDTree(len(points))
        for i, (co, _) in enumerate(points):
            kd.insert(co, i)
        kd.balance()
        lo = Vector((min(p[0].x for p in points), min(p[0].y for p in points), min(p[0].z for p in points)))
        hi = Vector((max(p[0].x for p in points), max(p[0].y for p in points), max(p[0].z for p in points)))
        tol = max((hi - lo).length * 1e-6, 1e-5)
        alone = 0
        seen = set()
        for co, owner in points:
            key = (round(co.x, 5), round(co.y, 5), round(co.z, 5), owner)
            if key in seen:
                continue
            seen.add(key)
            if not any(points[i][1] != owner for _, i, d in kd.find_range(co, tol)):
                alone += 1
        if alone:
            items.append(("WARNING", f"{alone} seam vertices of LOD0 have no matching vertex in the next chunk (a gap or a moved chunk)", ""))
    summary = ", ".join(f"LOD{k} {tris[k]:,}" for k in sorted(tris))
    items.append(("INFO", f"{len(chunks)} chunks, triangles : {summary}" + (f", COL {lod_ops.triangle_count(col):,}" if col is not None and col.type == "MESH" else ""), ""))
    return items


# ---------------------------------------------------------------------
# 書き出し
# ---------------------------------------------------------------------

def stage_objects(objects, base):
    out = [o for levels in chunks_of(objects, base).values() for o in levels.values()]
    out.sort(key=lambda o: o.name)
    col = next((o for o in objects if o.name == collision_name(base) and o.type == "MESH"), None)
    if col is not None:
        out.append(col)
    return out


def export_stage(context, base, path, texture_mode="COPY"):
    """ブロック (全 LOD) + <Base>_COL を path に書く。戻り値 = texture_io.staged の結果"""
    objs = stage_objects(context.scene.objects, base)
    if not objs:
        raise ValueError(f"No chunks named {base}_Chunk_X_Y")
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    view_layer = context.view_layer
    hidden = [o for o in objs if o.hide_get(view_layer=view_layer)]
    selected = list(context.selected_objects)
    active = view_layer.objects.active
    if context.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    try:
        for o in hidden:
            o.hide_set(False)
        for o in selected:
            o.select_set(False)
        for o in objs:
            o.select_set(True)
        view_layer.objects.active = objs[0]
        meshes = [o for o in objs if o.type == "MESH"]
        with texture_io.staged_for_export(meshes, os.path.dirname(os.path.abspath(path)), base, texture_mode) as tex:
            bpy.ops.export_scene.fbx(filepath=path, **fbx_settings.model(False, texture_mode))
        return tex
    finally:
        for o in objs:
            o.select_set(False)
        for o in hidden:
            o.hide_set(True)
        for o in selected:
            if o.name in view_layer.objects:
                o.select_set(True)
        view_layer.objects.active = active


# ---------------------------------------------------------------------
# 設定 / operator / パネル
# ---------------------------------------------------------------------

class TSUMUGI_StageResult(bpy.types.PropertyGroup):
    level: StringProperty()
    text: StringProperty()


class TSUMUGI_StageSettings(bpy.types.PropertyGroup):
    chunks_x: IntProperty(name="X", description="Chunks along X", default=4, min=1, max=64)
    chunks_y: IntProperty(name="Y", description="Chunks along Y", default=4, min=1, max=64)
    keep_source: BoolProperty(name="Keep Source", description="Keep the whole mesh (hidden). Make Collision uses it", default=True)
    skirt_scale: FloatProperty(name="Depth Scale", description="Skirt depth at each seam vertex = (its distance from its own LOD0 + how much farther the LODs across the seam are than their LOD0) x this", default=2.0, min=1.0, max=10.0)
    skirt_spread: FloatProperty(name="Spread", description="The skirts also reach out of the chunk by depth x this (a coarse LOD's edge pulls back into its own chunk, leaving a slit)", default=2.0, min=0.0, max=10.0)
    skirt_min: FloatProperty(name="Min Depth", description="The skirts are at least this deep (m)", default=0.05, min=0.0, max=100.0, unit="LENGTH")
    skirt_fixed: FloatProperty(name="Fixed Depth", description="0 = automatic (per seam vertex). Otherwise every skirt is this deep (m)", default=0.0, min=0.0, max=100.0, unit="LENGTH")
    collision_ratio: FloatProperty(name="Collision Ratio", description="Triangles of the collision mesh compared with the source", default=0.1, min=0.0005, max=1.0)
    texture_mode: EnumProperty(name="Textures", items=(("COPY", "Copy", "Copy the textures to <Base>_Textures next to the FBX"),
                                                       ("EMBED", "Embed", "Put the textures in the FBX")), default="COPY")
    results: CollectionProperty(type=TSUMUGI_StageResult)
    checked: BoolProperty(default=False)
    last: StringProperty()


def _store(context, items):
    s = context.scene.tsumugi_stage
    s.results.clear()
    for level, text, _ in items:
        r = s.results.add()
        r.level, r.text = level, text
    s.checked = True


def _base(context):
    return stage_base(context.active_object)


class TSUMUGI_OT_stage_split(bpy.types.Operator):
    """Split the selected mesh into <Name>_Chunk_X_Y chunks (by face centre). Run again to remake (removes the old chunks and their LODs)"""
    bl_idname = "tsumugi.stage_split"
    bl_label = "Split into Chunks"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        o = context.active_object
        return context.mode == "OBJECT" and o is not None and o.type == "MESH" and parse_chunk(o.name) is None

    def execute(self, context):
        s = context.scene.tsumugi_stage
        try:
            made = split_chunks(context, context.active_object, s.chunks_x, s.chunks_y, s.keep_source)
        except ValueError as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        _store(context, check_items(context.scene.objects, stage_base(made[0]) if made else ""))
        self.report({"INFO"}, f"Made {len(made)} chunks")
        return {"FINISHED"}


class TSUMUGI_OT_stage_lods(bpy.types.Operator):
    """Make LODs for every chunk of the stage (the ratios of the Mesh LOD panel), then add the skirts"""
    bl_idname = "tsumugi.stage_lods"
    bl_label = "Make LODs"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return context.mode == "OBJECT" and context.active_object is not None

    def execute(self, context):
        base = _base(context)
        lod = context.scene.tsumugi_lod
        made = make_chunk_lods(context, base, [lod.ratios[k] for k in range(lod.levels)], lod.hide)
        if made == 0:
            self.report({"ERROR"}, f"No chunks named {base}_Chunk_X_Y")
            return {"CANCELLED"}
        s = context.scene.tsumugi_stage
        depth, faces, worst, mean = add_skirts(context, base, s.skirt_scale, s.skirt_min, s.skirt_fixed, s.skirt_spread)
        s.last = f"Skirts : {mean:.3f} m deep on average, up to {depth:.3f} m"
        _store(context, check_items(context.scene.objects, base))
        self.report({"INFO"}, f"Made {made} LOD meshes. {s.last}")
        return {"FINISHED"}


class TSUMUGI_OT_stage_skirts(bpy.types.Operator):
    """Add skirts along the seams of every chunk and LOD (they hide the gaps between chunks drawn at different LODs). Run again to remake"""
    bl_idname = "tsumugi.stage_skirts"
    bl_label = "Add Skirts"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return context.mode == "OBJECT" and context.active_object is not None

    def execute(self, context):
        base = _base(context)
        s = context.scene.tsumugi_stage
        depth, faces, worst, mean = add_skirts(context, base, s.skirt_scale, s.skirt_min, s.skirt_fixed, s.skirt_spread)
        s.last = f"Skirts : {mean:.3f} m deep on average, up to {depth:.3f} m"
        _store(context, check_items(context.scene.objects, base))
        self.report({"INFO"}, f"{faces} skirt faces. {s.last}")
        return {"FINISHED"}


class TSUMUGI_OT_stage_collision(bpy.types.Operator):
    """Make <Name>_COL : the source mesh (or the LOD0 chunks joined) decimated, without UVs / materials. The engine makes it a static mesh collider"""
    bl_idname = "tsumugi.stage_collision"
    bl_label = "Make Collision"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return context.mode == "OBJECT" and context.active_object is not None

    def execute(self, context):
        base = _base(context)
        s = context.scene.tsumugi_stage
        try:
            col, tris, worst, mean = make_collision(context, base, s.collision_ratio)
        except ValueError as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        s.last = f"{col.name} : {tris:,} triangles, up to {worst:.3f} m from the source (mean {mean:.4f} m)"
        _store(context, check_items(context.scene.objects, base))
        self.report({"INFO"}, s.last)
        return {"FINISHED"}


class TSUMUGI_OT_stage_check(bpy.types.Operator):
    """Check the stage : chunks, LODs, skirts, collision and the seams"""
    bl_idname = "tsumugi.stage_check"
    bl_label = "Check Stage"

    @classmethod
    def poll(cls, context):
        return context.active_object is not None

    def execute(self, context):
        items = check_items(context.scene.objects, _base(context))
        _store(context, items)
        problems = [i for i in items if i[0] != "INFO"]
        self.report({"WARNING"} if problems else {"INFO"}, f"{len(problems)} problems")
        return {"FINISHED"}


class TSUMUGI_OT_stage_export(bpy.types.Operator, ExportHelper):
    """Write the chunks (all LODs) and <Name>_COL to <Name>.mod.fbx. Place it in the engine with Place by Nodes"""
    bl_idname = "tsumugi.stage_export"
    bl_label = "Export Stage"
    filename_ext = ".fbx"
    filter_glob: StringProperty(default="*.fbx", options={"HIDDEN"})

    @classmethod
    def poll(cls, context):
        return context.active_object is not None

    def invoke(self, context, event):
        self.filepath = bpy.path.ensure_ext(_base(context) or "Stage", ".mod.fbx")
        return super().invoke(context, event)

    def execute(self, context):
        base = _base(context)
        path = self.filepath if self.filepath.lower().endswith(".mod.fbx") else self.filepath[:-4] + ".mod.fbx"
        s = context.scene.tsumugi_stage
        try:
            tex = export_stage(context, base, path, s.texture_mode)
        except (ValueError, RuntimeError) as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        skipped = tex.get("skipped", [])
        self.report({"WARNING"} if skipped else {"INFO"}, f"Wrote {path}" + (f" ({len(skipped)} textures skipped)" if skipped else ""))
        return {"FINISHED"}


class TSUMUGI_PT_stage(bpy.types.Panel):
    bl_label = "Stage"
    bl_idname = "TSUMUGI_PT_stage"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Tsumugi"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        layout = self.layout
        s = context.scene.tsumugi_stage
        base = _base(context)
        layout.label(text=f"Stage : {base}" if base else "Select the stage mesh", icon="MESH_GRID")
        box = layout.box()
        box.label(text="1. Split")
        row = box.row(align=True)
        row.prop(s, "chunks_x")
        row.prop(s, "chunks_y")
        o = context.active_object
        if o is not None and o.type == "MESH" and parse_chunk(o.name) is None:
            d = o.dimensions
            box.label(text=f"about {d.x / max(s.chunks_x, 1):.1f} x {d.y / max(s.chunks_y, 1):.1f} m per chunk")
        box.prop(s, "keep_source")
        box.operator("tsumugi.stage_split", icon="MOD_EXPLODE")
        box = layout.box()
        box.label(text="2. LODs + skirts (ratios : Mesh LOD panel)")
        row = box.row(align=True)
        row.prop(s, "skirt_scale")
        row.prop(s, "skirt_min")
        row = box.row(align=True)
        row.prop(s, "skirt_spread")
        row.prop(s, "skirt_fixed")
        box.operator("tsumugi.stage_lods", icon="MOD_DECIM")
        box.operator("tsumugi.stage_skirts", icon="MOD_SOLIDIFY")
        box = layout.box()
        box.label(text="3. Collision")
        box.prop(s, "collision_ratio")
        box.operator("tsumugi.stage_collision", icon="MOD_PHYSICS")
        box = layout.box()
        box.label(text="4. Check / Export")
        box.operator("tsumugi.stage_check", icon="VIEWZOOM")
        box.prop(s, "texture_mode")
        box.operator("tsumugi.stage_export", icon="EXPORT")
        if s.last:
            layout.label(text=s.last)
        if s.checked:
            res = layout.box()
            if not any(r.level != "INFO" for r in s.results):
                res.label(text="No problems", icon="CHECKMARK")
            for r in s.results:
                res.label(text=r.text, icon="ERROR" if r.level == "ERROR" else ("INFO" if r.level == "INFO" else "QUESTION"))


classes = (TSUMUGI_StageResult, TSUMUGI_StageSettings, TSUMUGI_OT_stage_split, TSUMUGI_OT_stage_lods, TSUMUGI_OT_stage_skirts,
           TSUMUGI_OT_stage_collision, TSUMUGI_OT_stage_check, TSUMUGI_OT_stage_export, TSUMUGI_PT_stage)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.Scene.tsumugi_stage = PointerProperty(type=TSUMUGI_StageSettings)


def unregister():
    del bpy.types.Scene.tsumugi_stage
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
