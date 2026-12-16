# ==========================================================================
# ST2 のテスト : Mesh LOD (Make LODs / Check LODs) を合成の物で確かめ、書き出してエンジンの読み込み (FbxCheck lod) で見る
#   blender -b --factory-startup -P lod_synthetic.py -- <出力のフォルダ>
#   物 : Rock (球、マテリアル Stone) / Tree (円柱 Bark + 球 Leaf の 2 マテリアル) / Ground (板。LOD 無し)
#   見ること : Make LODs で Rock → Rock_LOD0 + Rock_LOD1 / Rock_LOD2 (三角形が割合どおりに減る、位置 / 親 / マテリアルが同じ) /
#              もう一度押すと作り直す (数が増えない) / Check LODs が何も言わない /
#              壊した物 (LOD1 の無い LOD2 / LOD0 に無いマテリアル / 動かした LOD / LOD0 の無い LOD1) を Check が見つける /
#              書き出し (メッシュだけ) → expected_lod.json (ノードごとの LOD の三角形の数) を FbxCheck が読む
# ==========================================================================
import json
import math
import os
import sys

import bmesh
import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                  # noqa: E402
from tsumugi_fbx_io import fbx_settings, lod_ops       # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(args[0]) if args else os.path.join(HERE, "_out_lod")
errors = []


def check(cond, msg):
    print(("  ok " if cond else "  NG ") + msg)
    if not cond:
        errors.append(msg)


def material(name, color):
    m = bpy.data.materials.new(name)
    m.diffuse_color = (*color, 1.0)
    return m


def mesh_object(name, build, materials):
    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()
    build(bm)
    bm.to_mesh(mesh)
    bm.free()
    for m in materials:
        mesh.materials.append(m)
    o = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(o)
    return o


def make_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    stone, bark, leaf, dirt = material("Stone", (0.5, 0.5, 0.5)), material("Bark", (0.4, 0.25, 0.1)), material("Leaf", (0.1, 0.6, 0.1)), material("Dirt", (0.4, 0.3, 0.2))
    rock = mesh_object("Rock", lambda bm: bmesh.ops.create_icosphere(bm, subdivisions=5, radius=1.0), [stone])
    rock.location = (3.0, 1.0, 1.0)
    rock.rotation_euler = (0.0, 0.0, math.radians(30))

    def tree(bm):
        bmesh.ops.create_cone(bm, cap_ends=True, segments=48, radius1=0.3, radius2=0.3, depth=3.0)
        trunk = set(bm.faces)
        ret = bmesh.ops.create_icosphere(bm, subdivisions=4, radius=1.5)
        bmesh.ops.translate(bm, verts=ret["verts"], vec=(0.0, 0.0, 2.5))
        for f in bm.faces:
            f.material_index = 0 if f in trunk else 1
    tree_obj = mesh_object("Tree", tree, [bark, leaf])
    tree_obj.location = (-3.0, 0.0, 1.5)
    ground = mesh_object("Ground", lambda bm: bmesh.ops.create_grid(bm, x_segments=4, y_segments=4, size=10.0), [dirt])
    return rock, tree_obj, ground


def select(objs):
    bpy.ops.object.select_all(action="DESELECT")
    for o in objs:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objs[0]


def main():
    rock, tree, ground = make_scene()
    tris_rock, tris_tree = lod_ops.triangle_count(rock), lod_ops.triangle_count(tree)
    s = bpy.context.scene.tsumugi_lod
    s.levels = 2
    s.ratios[0], s.ratios[1] = 0.25, 0.08

    # Make LODs
    select([rock, tree])
    check(bpy.ops.tsumugi.make_lods() == {"FINISHED"}, "Make LODs runs")
    names = sorted(o.name for o in bpy.context.scene.objects)
    check(names == ["Ground", "Rock_LOD0", "Rock_LOD1", "Rock_LOD2", "Tree_LOD0", "Tree_LOD1", "Tree_LOD2"], f"names : {names}")
    objs = bpy.context.scene.objects
    for base, tris in (("Rock", tris_rock), ("Tree", tris_tree)):
        lod0, lod1, lod2 = objs[f"{base}_LOD0"], objs[f"{base}_LOD1"], objs[f"{base}_LOD2"]
        t0, t1, t2 = (lod_ops.triangle_count(o) for o in (lod0, lod1, lod2))
        check(t0 == tris, f"{base}_LOD0 keeps its {tris} triangles ({t0})")
        check(abs(t1 / t0 - 0.25) < 0.03, f"{base}_LOD1 : {t1} triangles = {t1 / t0:.3f} of LOD0 (~0.25)")
        check(abs(t2 / t0 - 0.08) < 0.02, f"{base}_LOD2 : {t2} triangles = {t2 / t0:.3f} of LOD0 (~0.08)")
        for o in (lod1, lod2):
            check((o.matrix_world.translation - lod0.matrix_world.translation).length < 1e-6, f"{o.name} is at LOD0's place")
            check(lod_ops.materials_of(o) == lod_ops.materials_of(lod0), f"{o.name} has LOD0's materials {sorted(lod_ops.materials_of(o))}")
            check(len(o.modifiers) == 0, f"{o.name} has the decimate applied (no modifier)")
    check(lod_ops.check_items(objs) == [], f"Check LODs finds nothing : {lod_ops.check_items(objs)}")

    # もう一度 : 作り直す (増えない)
    s.ratios[0] = 0.5
    select([objs["Rock_LOD0"]])
    bpy.ops.tsumugi.make_lods()
    check(len([o for o in bpy.context.scene.objects if o.name.startswith("Rock")]) == 3, "Make LODs again remakes Rock (3 objects)")
    t0, t1 = lod_ops.triangle_count(objs["Rock_LOD0"]), lod_ops.triangle_count(objs["Rock_LOD1"])
    check(abs(t1 / t0 - 0.5) < 0.03, f"remade Rock_LOD1 : {t1 / t0:.3f} of LOD0 (~0.5)")
    check(not any(o.name.endswith(".001") for o in bpy.data.objects), "no .001 copies are left")

    # 壊した物を Check が見つける
    bad0 = mesh_object("Bad_LOD0", lambda bm: bmesh.ops.create_cube(bm, size=1.0), [bpy.data.materials["Stone"]])
    bad2 = mesh_object("Bad_LOD2", lambda bm: bmesh.ops.create_cube(bm, size=1.0), [bpy.data.materials["Leaf"]])
    bad2.location = (1.0, 0.0, 0.0)
    lone = mesh_object("Lone_LOD1", lambda bm: bmesh.ops.create_cube(bm, size=1.0), [])
    texts = [t for _, t, _ in lod_ops.check_items(bpy.context.scene.objects)]
    check(any("Bad" in t and "LOD1 is missing" in t for t in texts), "Check : LOD2 without LOD1")
    check(any("Lone" in t and "without Lone_LOD0" in t for t in texts), "Check : LOD1 without LOD0")
    check(not any("Bad_LOD2" in t and "material" in t for t in texts), "Check : a skipped LOD is not checked further")
    for o in (bad0, bad2, lone):
        bpy.data.objects.remove(o, do_unlink=True)
    leaf_on_rock = objs["Rock_LOD1"]
    leaf_on_rock.data.materials.append(bpy.data.materials["Leaf"])
    leaf_on_rock.location.x += 0.5
    bpy.context.view_layer.update()   # matrix_world を新しい位置に
    texts = [t for _, t, _ in lod_ops.check_items(bpy.context.scene.objects)]
    check(any("Rock_LOD1" in t and "Leaf" in t for t in texts), "Check : a material that LOD0 does not have")
    check(any("Rock_LOD1" in t and "differs from LOD0" in t for t in texts), "Check : a moved LOD")
    leaf_on_rock.data.materials.pop()
    leaf_on_rock.location.x -= 0.5
    bpy.context.view_layer.update()
    check(lod_ops.check_items(bpy.context.scene.objects) == [], "Check is clean again")

    # 書き出し (メッシュだけ。ステージと同じ)
    os.makedirs(OUT, exist_ok=True)
    path = os.path.join(OUT, "LodTest.mod.fbx")
    bpy.ops.object.select_all(action="SELECT")
    kwargs = fbx_settings.model(False)
    kwargs["path_mode"] = "AUTO"
    bpy.ops.export_scene.fbx(filepath=path, **kwargs)
    check(os.path.exists(path), "exported LodTest.mod.fbx")
    expected = {"nodes": {}, "whole": [], "placed": ["Ground", "Rock", "Tree"]}
    for base in ("Rock", "Tree"):
        expected["nodes"][base] = [lod_ops.triangle_count(objs[f"{base}_LOD{k}"]) for k in range(3)]
    ground_tris = lod_ops.triangle_count(objs["Ground"])
    expected["whole"] = [ground_tris + sum(expected["nodes"][b][k] for b in ("Rock", "Tree")) for k in range(3)]
    with open(os.path.join(OUT, "expected_lod.json"), "w", encoding="utf-8") as f:
        json.dump(expected, f, indent=1)

    print("BLENDER_TEST " + ("PASS" if not errors else f"FAIL {len(errors)} : {errors}"))


try:
    main()
except Exception as ex:   # noqa: BLE001
    import traceback
    traceback.print_exc()
    print(f"BLENDER_TEST FAIL exception {ex}")
