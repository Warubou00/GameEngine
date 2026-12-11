# ==========================================================================
# TS3 : 見本の Girl を Toon Parts で 5 つの部位に分けて書き出す (人が Blender でする手順を、同じ道具で順にする)
#   blender -b --factory-startup -P toon_girl.py -- <元の Girl.mod.fbx> <出力のフォルダ> [<絵の出力のフォルダ>]
#   1. Import Model → 2. Create Slots → 3. Auto Hair (髪の骨の面) + 候補 (後ろ / 上 / 前髪 / 横の髪) のうち首より上を Hair
#   4. Select Face → Face (前髪の下の顔)        5. Face のうち目のまわり (正面から見た箱) → Eye
#   6. Pick Skin Color (Face から) → Auto Skin のうち 首 / 手 / 脚 の骨の面 → Skin (白い服と白い肌は色が近いので、骨で絞る = 人が直す所)
#   7. Outline Width : 全部 1、Eye は 0 (目のまわりに線を出さない)
#   8. Check → Export Model (骨は全部。スケルトン / アニメーションは元の物をそのまま使う)
#   ログ : 部位ごとの面の数、髪の骨の重みが 0.5 を超える頂点 15,567 のうち Hair に入った数、Check の結果
#   絵 (3 つ目の引数) : 部位の色で前 / 後ろ / 顔 (Workbench)
# ==========================================================================
import json
import os
import sys

import bpy
import numpy as np
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                              # noqa: E402
from tsumugi_fbx_io import export_ops, import_ops, toon_parts      # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
SRC, OUT = os.path.abspath(args[0]), os.path.abspath(args[1])
PICS = os.path.abspath(args[2]) if len(args) > 2 else None
NECK_Z = 1.505                                          # 首より上 (襟のひだ (Head の重み) を髪の候補から外す)
EYE_X = (0.024, 0.090)                                  # 目のまわり (正面から見て。左右とも)
EYE_Z = (1.650, 1.698)
SKIN_BONES = ("Neck", "Hand.L", "Hand.R", "UpperLeg.L", "UpperLeg.R", "LowerLeg.L", "LowerLeg.R")
COLORS = {"Face": (1, .55, .55, 1), "Skin": (1, .85, .3, 1), "Hair": (.3, .5, 1, 1), "Eye": (.7, .2, .9, 1), "Cloth": (.85, .85, .85, 1)}


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    ctx = bpy.context
    objects, arm, warnings = import_ops.import_model(ctx, SRC)
    obj = next(o for o in objects if o.type == "MESH")
    ctx.view_layer.objects.active = obj
    s = obj.tsumugi_toon
    n = len(obj.data.polygons)
    print("girl", obj.name, len(obj.data.vertices), "vertices", n, "faces")

    bpy.ops.tsumugi.toon_create_slots()
    bpy.ops.tsumugi.toon_auto_hair()
    bpy.ops.object.mode_set(mode="OBJECT")
    weights, names = toon_parts.vertex_weights(obj)
    sure, cand = toon_parts.hair_faces(obj, s, weights, names)
    centers = toon_parts.face_centers(obj)
    hair_vertices = weights[:, [i for i, nm in enumerate(names) if nm.startswith(s.hair_prefix)]].sum(axis=1) > s.hair_threshold
    verts, start, total = toon_parts._corner_vertices(obj.data)
    owner = np.repeat(np.arange(n), total)
    covered = np.zeros(len(obj.data.vertices), bool)
    covered[verts[sure[owner]]] = True
    all_hair_faces = np.zeros(n, bool)   # 角が全部 0.5 を超える面
    corner_hair = hair_vertices[verts]
    all_hair_faces[:] = np.logical_and.reduceat(corner_hair, start)
    print(f"Auto Hair : {int(sure.sum())} faces (hair-bone vertices > 0.5 : {int(hair_vertices.sum())}, in Hair faces {int((hair_vertices & covered).sum())}; "
          f"faces whose corners are all > 0.5 : {int(all_hair_faces.sum())}, in Hair {int((all_hair_faces & sure).sum())}); candidates {int(cand.sum())}")
    hair = sure | (cand & (centers[:, 2] > NECK_Z))
    toon_parts.assign(obj, "Hair", hair)

    face = toon_parts.face_candidates(obj, s, weights, names) & ~hair
    toon_parts.assign(obj, "Face", face)
    eye = face & (np.abs(centers[:, 0]) > EYE_X[0]) & (np.abs(centers[:, 0]) < EYE_X[1]) & (centers[:, 2] > EYE_Z[0]) & (centers[:, 2] < EYE_Z[1])
    toon_parts.assign(obj, "Eye", eye)

    color = toon_parts.pick_color(obj, face & ~eye)
    s.skin_color = color.tolist()
    dom, _ = toon_parts._face_dominant(obj, weights)
    bones = np.isin(dom, [names.index(b) for b in SKIN_BONES if b in names])
    skin = toon_parts.skin_candidates(obj, s, weights, names) & bones & ~hair & ~face
    toon_parts.assign(obj, "Skin", skin)
    print(f"Face {int(face.sum())} (Eye {int(eye.sum())}), skin color {np.round(color, 3).tolist()}, Skin {int(skin.sum())}")

    toon_parts.set_outline_width(obj, np.ones(n, bool), 1.0)
    toon_parts.set_outline_width(obj, toon_parts.faces_of(obj, "Eye"), 0.0)
    counts = toon_parts.counts(obj)
    print("parts", counts, "Face/Hair border faces", toon_parts.face_hair_border(obj))

    for level, text, _ in export_ops.check_items(arm, {"MODEL"}, ctx.view_layer):
        print("check", level, text)
    props = arm.tsumugi
    props.base_name = os.path.basename(SRC).split(".")[0]
    props.export_dir = OUT
    props.deform_only = False   # 元のスケルトンと骨を揃える
    for o in ctx.view_layer.objects:
        o.select_set(False)
    written, warnings = export_ops.export_kinds(ctx, arm, {"MODEL"})
    print("written", [os.path.basename(p) for p in written], "warnings", warnings)
    # FbxCheck parts の期待値 (部位ごとの三角形の数、A)
    tris = {p: 0 for p in toon_parts.PARTS}
    for poly in obj.data.polygons:
        tris[toon_parts.part_of(obj.material_slots[poly.material_index].material)] += poly.loop_total - 2
    with open(os.path.join(OUT, "expected_parts.json"), "w", encoding="utf-8") as f:
        json.dump({"parts": {p: {"triangles": tris[p], "alpha": 0.0 if p == "Eye" else 1.0} for p in toon_parts.PARTS}}, f, indent=1)
    if PICS:
        pictures(obj)
    tsumugi_fbx_io.unregister()
    print("BLENDER_TEST PASS")


def pictures(obj):
    for slot in obj.material_slots:
        slot.material.diffuse_color = COLORS[toon_parts.part_of(slot.material)]
    sc = bpy.context.scene
    sc.render.engine = "BLENDER_WORKBENCH"
    sc.display.shading.color_type = "MATERIAL"
    sc.display.shading.light = "STUDIO"
    sc.render.resolution_x, sc.render.resolution_y = 600, 900
    cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam"))
    sc.collection.objects.link(cam)
    sc.camera = cam
    cam.data.type = "ORTHO"
    for name, direction, target, scale in (("front", (0, -1, 0.05), (0, 0, 0.9), 2.0), ("back", (0, 1, 0.05), (0, 0, 0.9), 2.0),
                                           ("head", (0.35, -1, 0.15), (0, -0.03, 1.55), 0.55)):
        d = Vector(direction).normalized()
        cam.location = Vector(target) + d * 5
        cam.rotation_euler = (-d).to_track_quat("-Z", "Y").to_euler()
        cam.data.ortho_scale = scale
        sc.render.filepath = os.path.join(PICS, f"girl_parts_{name}.png")
        bpy.ops.render.render(write_still=True)


try:
    main()
except Exception:
    import traceback
    traceback.print_exc()
    print("BLENDER_TEST FAIL (exception)")
