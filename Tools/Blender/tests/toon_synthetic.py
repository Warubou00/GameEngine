# ==========================================================================
# TS3 のテスト : Toon Parts (部位のマテリアル分け) を合成のキャラクターで確かめ、書き出してエンジンの読み込み (FbxCheck parts) で見る
#   blender -b --factory-startup -P toon_synthetic.py -- <出力のフォルダ>
#   キャラクター (Blender の空間。前 = -Y、上 = Z)
#     頭 : 球 (中心 (0, 0, 1.6)、半径 10 cm) = Head の重み
#     前髪 : 顔の前 0.8 cm に浮いた板 (Head の重み。骨の重みでは髪と分からない = 重なった層で候補に)
#     毛束 4 本 : 頭の左右 / 後ろから下へ垂れる筒 (Hair_ の骨。根元の輪だけ Head 0.6 / Hair 0.4)
#     胴 : 円柱 (Spine の重み)。前半分の UV はテクスチャの肌色、後ろ半分は青
#   見ること : Create Slots / Auto Hair (毛束の面は全部 Hair、頭と胴は入らない。後ろ / 上 / 前髪が候補) / Select Face (前髪の下の顔、前髪は入らない) /
#              Pick Skin Color + Auto Skin (胴の肌色の半分だけ) / Assign / Select Part / Outline Width (頂点の色 Col の A) / Check / 作り直しで面がそのまま /
#              書き出し (FBX の部位の名前 5 つ、頂点の色の A) → expected_parts.json を FbxCheck が読む
# ==========================================================================
import json
import math
import os
import sys

import bmesh
import bpy
import numpy as np
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                  # noqa: E402
from tsumugi_fbx_io import export_ops, toon_parts      # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(args[0]) if args else os.path.join(HERE, "_out_toon")
SKIN = (0.98, 0.80, 0.70)
BLUE = (0.10, 0.20, 0.80)
EYE_WIDTH = 0.25
errors = []


def check(cond, msg):
    print(("  ok " if cond else "  NG ") + msg)
    if not cond:
        errors.append(msg)


def add_part(bm, name, make, weights):
    """bmesh で作った物を足す。weights = 頂点 → {グループ: 重み} を返す関数。戻り値 = 足した面 (BMFace)"""
    deform = bm.verts.layers.deform.verify()   # make_scene が最初に作る (後で層を足すと BMVert が作り直され、順も変わる)
    old_verts, old_faces = set(bm.verts), set(bm.faces)
    make(bm)
    new_verts = [v for v in bm.verts if v not in old_verts]
    new_faces = [f for f in bm.faces if f not in old_faces]
    for v in new_verts:
        for g, w in weights(v).items():
            v[deform][GROUPS.index(g)] = w
    return name, new_faces


GROUPS = ["Spine", "Head", "Hair_L01_0", "Hair_L01_1", "Hair_R01_0", "Hair_R01_1", "Hair_B01_0", "Hair_B01_1", "Hair_B02_0", "Hair_B02_1"]


def make_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    # アーマチュア
    arm_data = bpy.data.armatures.new("ToonArm")
    arm = bpy.data.objects.new("ToonArm", arm_data)
    bpy.context.scene.collection.objects.link(arm)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm_data.edit_bones
    spine = eb.new("Spine"); spine.head, spine.tail = (0, 0, 0.8), (0, 0, 1.45)
    head = eb.new("Head"); head.head, head.tail = (0, 0, 1.5), (0, 0, 1.7); head.parent = spine
    for side, x, y in (("L01", 0.1, 0.0), ("R01", -0.1, 0.0), ("B01", 0.04, 0.1), ("B02", -0.04, 0.1)):
        prev = head
        for k in range(2):
            b = eb.new(f"Hair_{side}_{k}")
            b.head, b.tail = (x, y, 1.6 - 0.2 * k), (x, y, 1.4 - 0.2 * k)
            b.parent = prev
            prev = b
    bpy.ops.object.mode_set(mode="OBJECT")

    bm = bmesh.new()
    bm.verts.layers.deform.verify()
    parts = {}
    # 頭
    n, f = add_part(bm, "head", lambda b: bmesh.ops.create_uvsphere(b, u_segments=32, v_segments=16, radius=0.1,
                                                                   matrix=__import__("mathutils").Matrix.Translation((0, 0, 1.6))),
                    lambda v: {"Head": 1.0})
    parts[n] = f
    # 前髪 : 顔の前 (y = -0.108)、z 1.62〜1.68、幅 6 cm の板 (4 × 3)。頭の面からの距離は 0.8〜3.5 cm (Layer Depth 4 cm の中)
    def bang(b):
        rows = []
        for j in range(4):
            z = 1.62 + 0.06 * j / 3
            rows.append([b.verts.new((-0.03 + 0.06 * i / 4, -0.108, z)) for i in range(5)])
        for j in range(3):
            for i in range(4):
                b.faces.new((rows[j][i], rows[j][i + 1], rows[j + 1][i + 1], rows[j + 1][i]))
    n, f = add_part(bm, "bang", bang, lambda v: {"Head": 1.0})
    parts[n] = f
    # 毛束 : 8 角の筒、半径 1 cm、z 1.6 → 1.2 (9 段)
    for side, x, y in (("L01", 0.12, 0.0), ("R01", -0.12, 0.0), ("B01", 0.04, 0.12), ("B02", -0.04, 0.12)):
        def tube(b, x=x, y=y):
            rings = []
            for j in range(9):
                z = 1.6 - 0.4 * j / 8
                rings.append([b.verts.new((x + 0.01 * math.cos(a), y + 0.01 * math.sin(a), z))
                              for a in (2 * math.pi * i / 8 for i in range(8))])
            for j in range(8):
                for i in range(8):
                    i2 = (i + 1) % 8
                    b.faces.new((rings[j][i], rings[j][i2], rings[j + 1][i2], rings[j + 1][i]))

        def tube_w(v, side=side):
            if v.co.z > 1.599:
                return {"Head": 0.6, f"Hair_{side}_0": 0.4}   # 根元の輪
            k = 0 if v.co.z > 1.4 else 1
            return {f"Hair_{side}_{k}": 1.0}
        n, f = add_part(bm, "strand_" + side, tube, tube_w)
        parts[n] = f
    # 胴 : 16 角の円柱、半径 12 cm、z 0.8〜1.45
    n, f = add_part(bm, "body", lambda b: bmesh.ops.create_cone(b, cap_ends=False, segments=16, radius1=0.12, radius2=0.12, depth=0.65,
                                                                matrix=__import__("mathutils").Matrix.Translation((0, 0, 1.125))),
                    lambda v: {"Spine": 1.0})
    parts[n] = f
    bm.faces.index_update()
    parts = {k: [f.index for f in v] for k, v in parts.items()}
    # UV : 胴の前半分 (y < 0) を肌色 (u 0.25)、他は全部 青 (u 0.75)
    uv = bm.loops.layers.uv.verify()
    body = set(parts["body"])
    bm.faces.ensure_lookup_table()
    for face in bm.faces:
        u = 0.25 if face.index in body and face.calc_center_median().y < 0 else 0.75
        for loop in face.loops:
            loop[uv].uv = (u, 0.5)
    mesh = bpy.data.meshes.new("ToonBody")
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new("ToonBody", mesh)
    bpy.context.scene.collection.objects.link(obj)
    for g in GROUPS:
        obj.vertex_groups.new(name=g)
    # bmesh の deform の層の番号 = GROUPS の順 = ここで作るグループの番号
    obj.parent = arm
    mod = obj.modifiers.new("Armature", "ARMATURE")
    mod.object = arm
    # マテリアル (2 × 1 のテクスチャ : 左 = 肌色、右 = 青)
    img = bpy.data.images.new("ToonTex", 2, 1, alpha=False)
    img.pixels.foreach_set(np.array([*srgb_to_linear(SKIN), 1, *srgb_to_linear(BLUE), 1], np.float32))
    img.filepath_raw = os.path.join(OUT, "ToonTex.png")
    img.file_format = "PNG"
    os.makedirs(OUT, exist_ok=True)
    img.save()
    m = bpy.data.materials.new("Body")
    if m.node_tree is None:   # 5.x は最初からノード (use_nodes は 6.0 で無くなる)
        m.use_nodes = True
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = img
    tex.interpolation = "Closest"
    nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    mesh.materials.append(m)
    return arm, obj, parts


def srgb_to_linear(c):
    return [x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c]


def faces_mask(obj, idx):
    mask = np.zeros(len(obj.data.polygons), bool)
    mask[idx] = True
    return mask


def run():
    arm, obj, parts = make_scene()
    ctx = bpy.context
    for o in ctx.view_layer.objects:
        o.select_set(False)
    obj.select_set(True)
    ctx.view_layer.objects.active = obj
    n = len(obj.data.polygons)
    head, bang, body = (faces_mask(obj, parts[k]) for k in ("head", "bang", "body"))
    strands = faces_mask(obj, sum((parts[k] for k in parts if k.startswith("strand_")), []))
    print("faces", n, {k: len(v) for k, v in parts.items()})

    # Create Slots
    check(bpy.ops.tsumugi.toon_create_slots() == {"FINISHED"}, "Create Slots runs")
    names = [s.material.name for s in obj.material_slots]
    check(names == list(toon_parts.PARTS), f"5 part slots in order ({names})")
    check(all(toon_parts.part_of(s.material) == p for s, p in zip(obj.material_slots, toon_parts.PARTS)), "each slot is tagged with its part")
    check(all(toon_parts.base_image(obj) is not None and
              next(nd for nd in s.material.node_tree.nodes if nd.type == "TEX_IMAGE").image.name == "ToonTex" for s in obj.material_slots),
          "every part material keeps the same texture")
    check(toon_parts.counts(obj) == {"Face": 0, "Skin": 0, "Hair": 0, "Eye": 0, "Cloth": n}, f"all faces start as Cloth ({toon_parts.counts(obj)})")
    check("Body" in bpy.data.materials and not any(s.material.name == "Body" for s in obj.material_slots), "the original slot is replaced")
    # もう一度 : 何も変わらない
    bpy.ops.tsumugi.toon_create_slots()
    check([s.material.name for s in obj.material_slots] == list(toon_parts.PARTS) and toon_parts.counts(obj)["Cloth"] == n,
          "Create Slots again keeps the slots and faces")

    # Auto Hair
    check(bpy.ops.tsumugi.toon_auto_hair() == {"FINISHED"}, "Auto Hair runs")
    check(obj.mode == "EDIT", "Auto Hair leaves Edit Mode with the candidates selected")
    bpy.ops.object.mode_set(mode="OBJECT")
    hair = toon_parts.faces_of(obj, "Hair")
    check(np.array_equal(hair, strands), f"Hair = exactly the strand faces ({int(hair.sum())} / {int(strands.sum())}, body {int((hair & body).sum())}, head {int((hair & head).sum())})")
    sure, cand = toon_parts.hair_faces(obj, obj.tsumugi_toon)
    check(cand[bang].all(), f"the bangs are hair candidates ({int(cand[bang].sum())} / {int(bang.sum())})")
    check(not (cand & body).any() and not (cand & strands).any(), "no body / strand face is a candidate")
    centers = toon_parts.face_centers(obj)
    d = centers - np.array((0, 0, 1.6))
    back = head & (d[:, 1] > 0.05)
    front = head & (d[:, 1] < -0.06) & (np.abs(d[:, 2]) < 0.04)
    check(cand[back].all(), f"the back of the head is a hair candidate ({int(cand[back].sum())} / {int(back.sum())})")
    check(not cand[front].any(), "the front of the face is not a hair candidate")
    sel = toon_parts._selected_faces(obj)
    check(sel[cand].all() and not sel[hair].any(), "the candidates are what is selected")

    # Select Face
    check(bpy.ops.tsumugi.toon_select_face() == {"FINISHED"}, "Select Face runs")
    bpy.ops.object.mode_set(mode="OBJECT")
    face_sel = toon_parts._selected_faces(obj)
    under = head & (d[:, 1] < -0.07) & (d[:, 2] > 0.025) & (d[:, 2] < 0.085) & (np.abs(d[:, 0]) < 0.025)   # 前髪の真後ろの顔
    check(face_sel[front].all(), f"Select Face selects the front of the face ({int(face_sel[front].sum())} / {int(front.sum())})")
    check(face_sel[under].any() and face_sel[under].all(), f"... also the face under the bangs ({int(face_sel[under].sum())} / {int(under.sum())})")
    check(not face_sel[bang].any(), "... not the bangs")
    check(not face_sel[back].any() and not face_sel[strands].any() and not face_sel[body].any(), "... not the back / strands / body")
    check(bpy.ops.tsumugi.toon_assign(part="FACE") == {"FINISHED"}, "Assign Face")
    check(np.array_equal(toon_parts.faces_of(obj, "Face"), face_sel), "Face = the selected faces")

    # 前髪 / 後ろの候補を Hair に
    bpy.ops.object.mode_set(mode="OBJECT")
    obj.data.polygons.foreach_set("select", cand)
    bpy.ops.tsumugi.toon_assign(part="HAIR")
    check(toon_parts.faces_of(obj, "Hair")[bang].all(), "Assign Hair puts the bangs into Hair")

    # Skin
    obj.data.polygons.foreach_set("select", body & (d[:, 1] < -0.1))   # 胴の前の面をいくつか選んで色を取る
    check(bpy.ops.tsumugi.toon_pick_skin() == {"FINISHED"}, "Pick Skin Color")
    picked = tuple(obj.tsumugi_toon.skin_color)
    check(all(abs(a - b) < 0.02 for a, b in zip(picked, SKIN)), f"the picked color is the texture's skin color ({tuple(round(x, 3) for x in picked)} vs {SKIN})")
    check(bpy.ops.tsumugi.toon_auto_skin() == {"FINISHED"}, "Auto Skin runs")
    bpy.ops.object.mode_set(mode="OBJECT")
    skin_sel = toon_parts._selected_faces(obj)
    want = body & (d[:, 1] < 0)
    face_body = body & (centers[:, 1] < 0)
    check(np.array_equal(skin_sel, face_body), f"Auto Skin selects the skin half of the body ({int(skin_sel.sum())} / {int(face_body.sum())})")
    bpy.ops.tsumugi.toon_assign(part="SKIN")
    check(np.array_equal(toon_parts.faces_of(obj, "Skin"), want), "Assign Skin")

    # Eye : 前の顔の真ん中の帯 (目の高さ)
    eye = toon_parts.faces_of(obj, "Face") & (np.abs(d[:, 2]) < 0.02)
    obj.data.polygons.foreach_set("select", eye)
    bpy.ops.tsumugi.toon_assign(part="EYE")
    check(np.array_equal(toon_parts.faces_of(obj, "Eye"), eye) and eye.any(), f"Assign Eye ({int(eye.sum())})")
    # Select Part
    check(bpy.ops.tsumugi.toon_select_part(part="EYE") == {"FINISHED"}, "Select Part")
    bpy.ops.object.mode_set(mode="OBJECT")
    check(np.array_equal(toon_parts._selected_faces(obj), eye), "Select Part Eye selects the Eye faces")

    # Outline Width : 目は 0.25、他は 1 (Col が無い所から作る)
    check(obj.data.color_attributes.get("Col") is None, "no vertex colors yet")
    obj.tsumugi_toon.outline_width = EYE_WIDTH
    check(bpy.ops.tsumugi.toon_outline_width() == {"FINISHED"}, "Set Outline Width")
    attr = obj.data.color_attributes.get("Col")
    check(attr is not None and attr.domain == "CORNER" and attr.data_type == "BYTE_COLOR", "Col is made (corner, byte)")
    col = np.zeros(len(attr.data) * 4, np.float32)
    attr.data.foreach_get("color", col)
    col = col.reshape(-1, 4)
    owner = np.repeat(np.arange(n), [p.loop_total for p in obj.data.polygons])
    check(np.allclose(col[eye[owner], 3], EYE_WIDTH, atol=1 / 255), "A = width on the Eye corners")
    check(np.allclose(col[~eye[owner], 3], 1.0) and np.allclose(col[:, :3], 1.0), "A = 1 elsewhere, RGB stays white")

    # Check
    c = toon_parts.counts(obj)
    print("counts", c)
    items = export_ops.check_items(arm, {"MODEL"}, bpy.context.view_layer)
    print("check", items)
    check(any(lv == "INFO" and "Face" in t and "Hair" in t and "Cloth" in t for lv, t, _ in items), "Check lists the face count per part")
    check(any(lv == "INFO" and "touch Hair" in t for lv, t, _ in items), "Check lists Face faces next to Hair (bangs are apart, head top touches)")
    # どの部位でもない枠の面 → 警告。Create Slots をもう一度押すと Cloth へ移して枠を外す
    extra = bpy.data.materials.new("Extra")
    obj.data.materials.append(extra)
    obj.data.polygons[0].material_index = 5
    items = export_ops.check_items(arm, {"MODEL"}, bpy.context.view_layer)
    check(any(lv == "WARNING" and "not in a Toon part" in t for lv, t, _ in items), "Check warns about faces in no part")
    bpy.ops.tsumugi.toon_create_slots()
    check(len(obj.material_slots) == 5 and toon_parts.counts(obj).get("Other", 0) == 0 and obj.data.polygons[0].material_index == 4,
          "Create Slots again moves the extra slot's faces into Cloth and removes it")
    items = export_ops.check_items(arm, {"MODEL"}, bpy.context.view_layer)
    check(not any(lv in ("ERROR", "WARNING") for lv, t, _ in items), f"no errors / warnings after ({[t for lv, t, _ in items if lv != 'INFO']})")
    final = toon_parts.counts(obj)

    # 書き出し
    props = arm.tsumugi
    props.base_name = "ToonTest"
    props.export_dir = OUT
    written, warnings = export_ops.export_kinds(bpy.context, arm, {"MODEL", "SKELETON"})
    print("written", [os.path.basename(p) for p in written], "warnings", warnings)
    check(any(p.endswith("ToonTest.mod.fbx") for p in written), "exported ToonTest.mod.fbx")
    # 期待値 : 部位ごとの三角形の数 (四角 = 2、UV 球の上下は 3 角)、A
    tris = {p: 0 for p in toon_parts.PARTS}
    for poly in obj.data.polygons:
        tris[toon_parts.PARTS[poly.material_index]] += poly.loop_total - 2
    expected = {"parts": {p: {"triangles": tris[p], "alpha": EYE_WIDTH if p == "Eye" else 1.0} for p in toon_parts.PARTS if final[p]}}
    with open(os.path.join(OUT, "expected_parts.json"), "w", encoding="utf-8") as f:
        json.dump(expected, f, indent=1)
    print("expected", expected)


try:
    run()
    print("BLENDER_TEST", "PASS" if not errors else f"FAIL {len(errors)}: " + "; ".join(errors))
except Exception:
    import traceback
    traceback.print_exc()
    print("BLENDER_TEST FAIL (exception)")
