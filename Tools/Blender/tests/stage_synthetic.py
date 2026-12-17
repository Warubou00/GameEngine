# ==========================================================================
# ST4 のテスト : Stage (Split into Chunks / Make LODs + Add Skirts / Make Collision / Check Stage / Export Stage) を合成の地形で確かめ、
#               書き出した物をエンジンの読み込み (FbxCheck lod) で見る
#   blender -b --factory-startup -P stage_synthetic.py -- <出力のフォルダ>
#   物 : Terrain (波打つ板 38,400 三角形、マテリアル Dirt / Grass、UV、浮いた岩 1 つ)
#   見ること : 4 x 3 に分ける (名前 / 三角形の合計 / 原点 = 箱の中心 / マテリアル / UV / 元は隠して残る / 境目の頂点グループ) /
#              Check が境目のずれを言わない / 全ブロックの LOD と帯 / 隣が別の LOD でも境目を通る光線がほとんど抜けない /
#              帯を付け直しても増えない / LOD を作り直しても帯を写さない / 当たり (UV / マテリアル無し、割合、元からの距離) /
#              (LOD0 の帯はまっすぐ裏へなので、ごく一部 (1% 未満) は抜ける。帯が無い時よりずっと少ないこと) /
#              Check が何も言わない / 分け直すと古いブロックと LOD が消える / 書き出し → expected_stage.json を FbxCheck lod が読む
# ==========================================================================
import json
import math
import os
import random
import sys

import bmesh
import bpy
from mathutils import Vector
from mathutils.bvhtree import BVHTree

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                   # noqa: E402
from tsumugi_fbx_io import lod_ops, stage_ops           # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(args[0]) if args else os.path.join(HERE, "_out_stage")
errors = []
NX, NY = 4, 3


def check(cond, msg):
    print(("  ok " if cond else "  NG ") + msg)
    if not cond:
        errors.append(msg)


def make_terrain():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    mesh = bpy.data.meshes.new("Terrain")
    bm = bmesh.new()
    bm.loops.layers.uv.new("UVMap")   # create_grid の calc_uvs は UV の層が要る
    bmesh.ops.create_grid(bm, x_segments=160, y_segments=120, size=40.0, calc_uvs=True)
    for v in bm.verts:
        x, y = v.co.x, v.co.y
        v.co.z = 2.0 * math.sin(x * 0.15) * math.cos(y * 0.11) + 0.6 * math.sin(x * 0.9 + y * 0.7) + 0.25 * math.sin(x * 2.3 - y * 1.9)
    bmesh.ops.triangulate(bm, faces=bm.faces)
    for f in bm.faces:
        f.material_index = 1 if f.calc_center_median().x > 5.0 else 0
        f.smooth = True
    rock = bmesh.ops.create_icosphere(bm, subdivisions=2, radius=1.5)   # 浮いた岩 (つながっていない)
    bmesh.ops.translate(bm, verts=rock["verts"], vec=(-12.0, 8.0, 8.0))
    bm.to_mesh(mesh)
    bm.free()
    mesh.materials.append(bpy.data.materials.new("Dirt"))
    mesh.materials.append(bpy.data.materials.new("Grass"))
    obj = bpy.data.objects.new("Terrain", mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = (3.0, -2.0, 1.0)
    return obj


def activate(o):
    for x in bpy.context.selected_objects:
        x.select_set(False)
    o.hide_set(False)
    o.select_set(True)
    bpy.context.view_layer.objects.active = o


def chunks():
    return stage_ops.chunks_of(bpy.context.scene.objects, "Terrain")


def world_bounds(objs):
    pts = [o.matrix_world @ Vector(c) for o in objs for c in o.bound_box]
    return Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts))), Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))


def material_counts(objs):
    counts = {}
    for o in objs:
        for p in o.data.polygons:
            if p.material_index < len(o.material_slots) and o.material_slots[p.material_index].material:
                name = o.material_slots[p.material_index].material.name
                counts[name] = counts.get(name, 0) + 1
    return counts


def crack_rays(a, b, a0, b0):
    """a と b を一緒に描いた時、a0 / b0 (LOD0) の間の境目の近くを上から斜めに通る光線のうち、どちらにも当たらない数
    (境目の両端 1 m は除く : 3 つ目のブロックの所に落ちる)"""
    bm = bmesh.new()
    for o in (a, b):
        tmp = bpy.data.meshes.new("tmp")
        part = bmesh.new()
        part.from_mesh(o.data)
        part.transform(o.matrix_world)
        part.to_mesh(tmp)
        part.free()
        bm.from_mesh(tmp)
        bpy.data.meshes.remove(tmp)
    tree = BVHTree.FromBMesh(bm)
    bm.free()
    other = stage_ops._seam_points(b0)
    points = [p for p in stage_ops._seam_points(a0) if any((p - q).length < 1e-4 for q in other)]
    axis = 0 if (max(p.x for p in points) - min(p.x for p in points)) > (max(p.y for p in points) - min(p.y for p in points)) else 1
    lo, hi = min(p[axis] for p in points), max(p[axis] for p in points)
    points = [p for p in points if lo + 1.0 < p[axis] < hi - 1.0]
    rnd = random.Random(1)
    dirs = [Vector((0, 0, -1)), Vector((0.6, 0, -1)).normalized(), Vector((-0.6, 0, -1)).normalized(), Vector((0, 0.6, -1)).normalized(), Vector((0, -0.6, -1)).normalized()]
    miss = total = 0
    for p in points:
        for _ in range(6):
            o = p + Vector((rnd.uniform(-0.3, 0.3), rnd.uniform(-0.3, 0.3), 0.0))
            for d in dirs:
                total += 1
                if tree.ray_cast(o - d * 20.0, d, 60.0)[0] is None:
                    miss += 1
    return miss, total


def main():
    terrain = make_terrain()
    tris = lod_ops.triangle_count(terrain)
    mats = material_counts([terrain])
    bpy.context.view_layer.update()
    bounds = world_bounds([terrain])
    s = bpy.context.scene.tsumugi_stage
    s.chunks_x, s.chunks_y = NX, NY

    # ---------- 1. 分ける ----------
    activate(terrain)
    check(bpy.ops.tsumugi.stage_split() == {"FINISHED"}, "Split into Chunks runs")
    ch = chunks()
    names = sorted(o.name for levels in ch.values() for o in levels.values())
    check(names == sorted(stage_ops.chunk_name("Terrain", x, y) for x in range(NX) for y in range(NY)), f"{len(names)} chunks Terrain_Chunk_X_Y")
    pieces = [levels[0] for levels in ch.values()]
    check(sum(lod_ops.triangle_count(o) for o in pieces) == tris, f"the chunks have all {tris:,} triangles")
    check(material_counts(pieces) == mats, f"faces per material kept {material_counts(pieces)}")
    check(all(o.data.uv_layers and [m.name for m in o.data.materials] == ["Dirt", "Grass"] for o in pieces), "every chunk keeps the UVs and the material slots")
    bpy.context.view_layer.update()
    lo, hi = world_bounds(pieces)
    check((lo - bounds[0]).length < 1e-4 and (hi - bounds[1]).length < 1e-4, "the chunks cover the same place as the source")
    off = max(((o.matrix_world @ ((Vector(o.bound_box[0]) + Vector(o.bound_box[6])) * 0.5)) - o.matrix_world.translation).length for o in pieces)
    check(off < 1e-4, f"each origin is at the centre of its box (off {off:.2e})")
    check(terrain.name in bpy.context.scene.objects and terrain.hide_get(), "the source is kept, hidden")
    check(all(o.vertex_groups.get(stage_ops.SEAM_GROUP) for o in pieces), f"every chunk has the '{stage_ops.SEAM_GROUP}' group")
    lo, hi = bounds
    rx = min(int((-9.0 - lo.x) / (hi.x - lo.x) * NX), NX - 1)   # 岩の中心 (-12, 8) + (3, -2)
    ry = min(int((6.0 - lo.y) / (hi.y - lo.y) * NY), NY - 1)
    rock_chunk = ch[(rx, ry)][0]
    check(max((rock_chunk.matrix_world @ v.co).z for v in rock_chunk.data.vertices) > 9.0, f"the floating rock goes to its chunk ({rock_chunk.name})")
    items = stage_ops.check_items(bpy.context.scene.objects, "Terrain")
    texts = [t for _, t, _ in items]
    check(not any("seam vertices" in t for t in texts), "Check : the seams match")
    check(any("Terrain_COL" in t for t in texts), "Check : no collision yet")
    a, b = ch[(1, 1)][0], ch[(2, 1)][0]
    check(crack_rays(a, b, a, b)[0] == 0, "no gap between two LOD0 chunks")

    # ---------- 2. LOD と帯 ----------
    lod = bpy.context.scene.tsumugi_lod
    lod.levels = 2
    lod.ratios[0], lod.ratios[1] = 0.25, 0.08
    activate(ch[(0, 0)][0])
    check(bpy.ops.tsumugi.stage_lods() == {"FINISHED"}, f"Make LODs runs ({s.last})")
    ch = chunks()
    check(all(sorted(levels) == [0, 1, 2] for levels in ch.values()), "every chunk has LOD0 / LOD1 / LOD2")
    skirts = {o.name: stage_ops.skirt_face_count(o) for levels in ch.values() for o in levels.values()}
    check(all(v > 0 for v in skirts.values()), f"every chunk mesh has skirts ({min(skirts.values())} .. {max(skirts.values())} faces)")
    worst = max(stage_ops.lod_deviation(levels[k], levels[0]) for levels in ch.values() for k in (1, 2))
    print(f"  LODs are up to {worst:.3f} m from LOD0 at the seams ({s.last})")
    for la, lb in ((0, 2), (2, 0), (1, 2), (2, 1), (0, 1), (2, 2)):
        a, b = ch[(1, 1)][la], ch[(2, 1)][lb]
        # LOD0 の帯はまっすぐ裏へ (外へ出すと近くで見える) なので、ごく一部は抜ける : 1% 未満
        miss, total = crack_rays(a, b, ch[(1, 1)][0], ch[(2, 1)][0])
        check(miss <= total * 0.01, f"chunks at LOD{la} / LOD{lb} : {miss} of {total} rays go through the seam (< 1%)")
        a, b = ch[(1, 1)][la], ch[(1, 2)][lb]
        miss, total = crack_rays(a, b, ch[(1, 1)][0], ch[(1, 2)][0])
        check(miss <= total * 0.01, f"chunks at LOD{la} / LOD{lb} (along Y) : {miss} of {total} rays go through the seam (< 1%)")
    # 帯が無ければもっと抜ける (テストが意味を持つか)
    with_skirts = crack_rays(ch[(1, 1)][0], ch[(2, 1)][2], ch[(1, 1)][0], ch[(2, 1)][0])[0] + crack_rays(ch[(1, 1)][2], ch[(2, 1)][0], ch[(1, 1)][0], ch[(2, 1)][0])[0]
    bare = []
    for o in (ch[(1, 1)][0], ch[(2, 1)][2], ch[(1, 1)][2], ch[(2, 1)][0]):
        c = o.copy()
        c.data = o.data.copy()
        bpy.context.scene.collection.objects.link(c)
        bm = bmesh.new()
        bm.from_mesh(c.data)
        lod_ops.remove_skirt_faces(bm)
        bm.to_mesh(c.data)
        bm.free()
        bare.append(c)
    miss = crack_rays(bare[0], bare[1], ch[(1, 1)][0], ch[(2, 1)][0])[0] + crack_rays(bare[2], bare[3], ch[(1, 1)][0], ch[(2, 1)][0])[0]
    check(miss > with_skirts * 2, f"without skirts, {miss} rays go through the LOD0 / LOD2 seams ({with_skirts} with skirts)")
    for c in bare:
        stage_ops._remove_object(c)

    # 付け直しても増えない / LOD を作り直しても帯を写さない
    check(bpy.ops.tsumugi.stage_skirts() == {"FINISHED"}, "Add Skirts again")
    again = {o.name: stage_ops.skirt_face_count(o) for levels in chunks().values() for o in levels.values()}
    check(again == skirts, "the skirts are remade, not added twice")
    lod0 = chunks()[(1, 1)][0]
    lod_ops.make_lods(bpy.context, lod0, [0.25, 0.08], False)
    lod1 = chunks()[(1, 1)][1]
    check(stage_ops.skirt_face_count(lod1) == 0, "Make LODs does not copy LOD0's skirts")
    check(bpy.ops.tsumugi.stage_skirts() == {"FINISHED"} and stage_ops.skirt_face_count(chunks()[(1, 1)][1]) > 0, "Add Skirts puts them back")

    # ---------- 3. 当たり ----------
    check(bpy.ops.tsumugi.stage_collision() == {"FINISHED"}, f"Make Collision runs ({s.last})")
    col = bpy.context.scene.objects.get("Terrain_COL")
    check(col is not None and len(col.data.uv_layers) == 0 and len(col.data.materials) == 0, "Terrain_COL without UVs / materials")
    col_tris = lod_ops.triangle_count(col)
    check(abs(col_tris / tris - 0.1) < 0.02, f"Terrain_COL : {col_tris:,} triangles = {col_tris / tris:.3f} of the source (~0.1)")
    check(stage_ops.skirt_face_count(col) == 0, "Terrain_COL has no skirt faces")
    check(col.parent is None, "Terrain_COL has no parent")
    items = stage_ops.check_items(bpy.context.scene.objects, "Terrain")
    problems = [t for level, t, _ in items if level != "INFO"]
    check(problems == [], f"Check Stage finds nothing : {problems} / {[t for level, t, _ in items if level == 'INFO']}")

    # 帯や動かしたブロックを Check が見つける
    moved = chunks()[(2, 2)][0]
    moved.location.z += 0.5
    bpy.context.view_layer.update()
    texts = [t for _, t, _ in stage_ops.check_items(bpy.context.scene.objects, "Terrain")]
    check(any("seam vertices" in t for t in texts), "Check : a moved chunk")
    moved.location.z -= 0.5
    bpy.context.view_layer.update()

    # ---------- 4. 分け直す ----------
    activate(terrain)
    s.chunks_x, s.chunks_y = 2, 2
    check(bpy.ops.tsumugi.stage_split() == {"FINISHED"}, "Split again (2 x 2)")
    ch = chunks()
    check(len(ch) == 4 and all(sorted(levels) == [0] for levels in ch.values()), "the old chunks and their LODs are gone")
    check(not any(o.name.endswith(".001") for o in bpy.data.objects), "no .001 copies")
    activate(terrain)
    s.chunks_x, s.chunks_y = NX, NY
    bpy.ops.tsumugi.stage_split()
    activate(chunks()[(0, 0)][0])
    bpy.ops.tsumugi.stage_lods()

    # 元が無い時の当たり (LOD0 のブロックをつなぐ)
    bpy.data.objects.remove(terrain, do_unlink=True)
    activate(chunks()[(0, 0)][0])
    check(bpy.ops.tsumugi.stage_collision() == {"FINISHED"}, f"Make Collision from the chunks ({s.last})")
    col = bpy.context.scene.objects.get("Terrain_COL")
    col_tris = lod_ops.triangle_count(col)
    check(abs(col_tris / tris - 0.1) < 0.02, f"Terrain_COL from the chunks : {col_tris:,} triangles (~{tris // 10:,})")

    # ---------- 5. 書き出し ----------
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, "Terrain.mod.fbx")
    check(bpy.ops.tsumugi.stage_export(filepath=path) == {"FINISHED"} and os.path.exists(path), "Export Stage wrote Terrain.mod.fbx")
    ch = chunks()
    expected = {"levels": 2, "nodes": {}, "whole": [0, 0, 0], "placed": []}
    for (x, y), levels in sorted(ch.items()):
        name = stage_ops.chunk_name("Terrain", x, y)
        expected["nodes"][name] = [lod_ops.triangle_count(levels[k]) for k in range(3)]
        expected["placed"].append(name)
        for k in range(3):
            expected["whole"][k] += expected["nodes"][name][k]
    for k in range(3):
        expected["whole"][k] += col_tris
    expected["placed"].append("Terrain_COL")
    with open(os.path.join(OUT, "expected_stage.json"), "w", encoding="utf-8") as f:
        json.dump(expected, f, indent=1)

    print("BLENDER_TEST " + ("PASS" if not errors else f"FAIL {len(errors)} : {errors}"))


try:
    main()
except Exception as ex:   # noqa: BLE001
    import traceback
    traceback.print_exc()
    print(f"BLENDER_TEST FAIL exception {ex}")
