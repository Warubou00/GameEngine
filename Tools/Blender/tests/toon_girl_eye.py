# ==========================================================================
# TS6 : 見本の Girl の Eye の部位を目の形に直す手順 (テストの全体には入れない。Package の Girl は git に無い)
#   blender -b --factory-startup -P toon_girl_eye.py -- <Girl.mod.fbx (部位分け済み)> <出力のフォルダ>
#   TS3 の Eye は目のまわりの箱 (大きな三角形。目はテクスチャに描いてある) で肌を含み、顔の影の中で四角く明るく見えた。
#   1. Eye の面だけを平らに細かく分ける (4 分割 = 25 倍。形は変わらない、UV / 重みは補間)
#   2. 細かい面ごとに UV の中のテクスチャを 28 点読み、肌の色 (Face の部位の真ん中の色) から 0.12 より離れた点が 4 割未満なら Face
#   3. 目の外 (|x| > 6.8 cm、横の髪の隙間の暗く塗った頬) も Face
#   4. 輪郭線の太さ (頂点の色 A) : Face 1 / Eye 0。書き出し (Girl.mod.fbx) と Bake Face Shadow (FaceShadowMap.png / .json)
#   結果 : Eye 169 面 → 274 面 (細かい面)、Face 1,691 → 5,786 面。Package の Girl は Blender の画面で同じ事をした物 (先に全部が肌の 53 面を Face にしてから分けた。Eye 277 / Face 4,727)
# ==========================================================================
import os
import sys

import bpy
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                                    # noqa: E402
from tsumugi_fbx_io import export_ops, face_shadow, import_ops, toon_parts   # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
SRC, OUT = os.path.abspath(args[0]), os.path.abspath(args[1])
CUTS = 4
SKIN_DISTANCE = 0.12
EYE_FRACTION = 0.4
EYE_MAX_X = 0.068


def eye_fraction(obj, faces, skin):
    """面ごとの、UV の中で肌の色でない点の割合"""
    me = obj.data
    image = toon_parts.base_image(obj)
    w, h = image.size
    px = np.empty(w * h * 4, np.float32)
    image.pixels.foreach_get(px)
    px = px.reshape(h, w, 4)[..., :3]
    uv = np.empty(len(me.loops) * 2, np.float32)
    me.uv_layers.active.data.foreach_get("uv", uv)
    uv = uv.reshape(-1, 2)
    grid = np.array([(i / 6, j / 6, 1 - i / 6 - j / 6) for i in range(7) for j in range(7 - i)])
    frac = np.zeros(len(me.polygons))
    for p in np.nonzero(faces)[0]:
        loops = list(me.polygons[p].loop_indices)
        bad = n = 0
        for k in range(1, len(loops) - 1):
            pts = grid @ uv[[loops[0], loops[k], loops[k + 1]]]
            x = np.clip((pts[:, 0] % 1) * w, 0, w - 1).astype(int)
            y = np.clip((pts[:, 1] % 1) * h, 0, h - 1).astype(int)
            d = np.linalg.norm(px[y, x] - skin, axis=1)
            bad += int((d > SKIN_DISTANCE).sum())
            n += len(d)
        frac[p] = bad / n
    return frac


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    ctx = bpy.context
    objects, arm, _ = import_ops.import_model(ctx, SRC)
    obj = next(o for o in objects if o.type == "MESH")
    for slot in obj.material_slots:
        m = slot.material
        name = m.name.split(".")[0] if m is not None else ""
        if name in toon_parts.PARTS:
            m[toon_parts.TAG] = name
    print("before", toon_parts.counts_text(obj))
    ctx.view_layer.objects.active = obj
    obj.select_set(True)
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_mode(type="FACE")
    bpy.ops.mesh.select_all(action="DESELECT")
    bpy.ops.tsumugi.toon_select_part(part="EYE")
    bpy.ops.mesh.subdivide(number_cuts=CUTS, smoothness=0.0, quadcorner="INNERVERT")
    bpy.ops.object.mode_set(mode="OBJECT")
    face = toon_parts.faces_of(obj, "Face")
    eye = toon_parts.faces_of(obj, "Eye")
    skin = np.median(toon_parts.face_colors(obj)[face], axis=0)
    frac = eye_fraction(obj, eye, skin)
    centers = toon_parts.face_centers(obj)
    toon_parts.assign(obj, "Face", eye & ((frac < EYE_FRACTION) | (np.abs(centers[:, 0]) > EYE_MAX_X)))
    toon_parts.set_outline_width(obj, toon_parts.faces_of(obj, "Face"), 1.0)
    toon_parts.set_outline_width(obj, toon_parts.faces_of(obj, "Eye"), 0.0)
    print("after", toon_parts.counts_text(obj), "skin", np.round(skin, 3).tolist())

    os.makedirs(OUT, exist_ok=True)
    props = arm.tsumugi
    props.base_name = os.path.basename(SRC).split(".")[0]
    props.export_dir = OUT
    props.deform_only = False
    for o in ctx.view_layer.objects:
        o.select_set(False)
    written, warnings = export_ops.export_kinds(ctx, arm, {"MODEL"})
    print("written", [os.path.basename(p) for p in written], "warnings", warnings)
    png, info = face_shadow.write(obj, obj.tsumugi_toon, OUT)
    print("face", png, info["pixels"], "pixels")
    print("BLENDER_TEST PASS")


main()
