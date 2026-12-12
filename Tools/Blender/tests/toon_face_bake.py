# ==========================================================================
# TS6 のテスト : Bake Face Shadow (顔の影の閾値のテクスチャ) を合成の頭で確かめる
#   blender -b --factory-startup -P toon_face_bake.py -- <出力のフォルダ>
#   頭 : 球 (Head の骨の根元 (0, 0, 1.5) + 上へ 8 cm = 中心 (0, 0, 1.58)、半径 10 cm、なめらか)。前の半球の面を Face に
#   Head Radius = 10 cm (球と同じ)、Smooth 0、Blur 0 で焼くと、θ* = atan2(前, -右) の式と合うはず
#   見ること : PNG / JSON を書く、地図の中心 ≒ 0 / 大きさ ≒ 22 cm / 光の角度 0 / 45 / 90 / 135 度の影の面積が式の白黒と 5 % 以内 /
#              左右対称 (θ*(x) + θ*(-x) = 180) / 画素の値 = 閾値 / 255 (書いた PNG を読み直す) / Blur で値の段が減る
# ==========================================================================
import json
import math
import os
import struct
import sys
import zlib

import bmesh
import bpy
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                   # noqa: E402
from tsumugi_fbx_io import face_shadow, toon_parts      # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
OUT = os.path.abspath(args[0]) if args else os.path.join(HERE, "_out_face")
errors = []


def check(cond, msg):
    print(("  ok " if cond else "  NG ") + msg)
    if not cond:
        errors.append(msg)


def read_png_gray(path):
    data = open(path, "rb").read()
    pos, idat, w = 8, b"", 0
    while pos < len(data):
        n = struct.unpack(">I", data[pos:pos + 4])[0]
        kind = data[pos + 4:pos + 8]
        body = data[pos + 8:pos + 8 + n]
        if kind == b"IHDR":
            w, h = struct.unpack(">II", body[:8])
        elif kind == b"IDAT":
            idat += body
        pos += 12 + n
    raw = zlib.decompress(idat)
    rows = np.frombuffer(raw, np.uint8).reshape(h, w + 1)
    assert (rows[:, 0] == 0).all()
    return rows[:, 1:].copy()


def make_head():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    arm_data = bpy.data.armatures.new("FaceArm")
    arm = bpy.data.objects.new("FaceArm", arm_data)
    bpy.context.scene.collection.objects.link(arm)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    head = arm_data.edit_bones.new("Head")
    head.head, head.tail = (0, 0, 1.5), (0, 0, 1.7)
    bpy.ops.object.mode_set(mode="OBJECT")
    bm = bmesh.new()
    bmesh.ops.create_uvsphere(bm, u_segments=96, v_segments=64, radius=0.1)
    bmesh.ops.translate(bm, verts=bm.verts, vec=(0, 0, 1.58))
    for f in bm.faces:
        f.smooth = True
    mesh = bpy.data.meshes.new("FaceHead")
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new("FaceHead", mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.parent = arm
    mod = obj.modifiers.new("Armature", "ARMATURE")
    mod.object = arm
    obj.vertex_groups.new(name="Head").add(list(range(len(mesh.vertices))), 1.0, "REPLACE")
    mat = bpy.data.materials.new("Base")
    mesh.materials.append(mat)
    bpy.context.view_layer.objects.active = obj
    toon_parts.create_slots(obj)
    centers = toon_parts.face_centers(obj)
    toon_parts.assign(obj, "Face", centers[:, 1] < 0.0)   # 前 (-Y) の半球
    return obj


def main():
    obj = make_head()
    s = obj.tsumugi_toon
    s.head_radius = (0.1, 0.1, 0.1)
    s.face_bake_smooth = 0.0
    s.face_bake_blur = 0.0
    s.face_map_resolution = 256
    png, info = face_shadow.write(obj, s, OUT)
    check(os.path.exists(png) and os.path.exists(os.path.join(OUT, "FaceShadowMap.json")), f"writes {png} and FaceShadowMap.json")
    check(abs(info["center"][0]) < 0.005 and abs(info["center"][1]) < 0.005 and 0.2 < info["size"] < 0.24,
          f"the map is around the face : center {info['center'][0]:.4f} / {info['center'][1]:.4f} m, size {info['size'] * 100:.1f} cm")
    check(abs(info["headCenter"][0]) < 1e-5 and abs(info["headCenter"][1] - 1.58) < 1e-5 and abs(info["headCenter"][2]) < 1e-5,
          f"head center in the engine's model space (x, y = up, z) : {info['headCenter']}")

    angle, mid, size, covered, _ = face_shadow.bake(obj, s)
    res = angle.shape[0]
    xs = (np.arange(res) + 0.5) / res - 0.5
    X, Y = np.meshgrid(mid[0] + xs * size, mid[1] - xs * size)
    r2 = (X * X + Y * Y) / (0.1 * 0.1)
    disc = r2 < 0.9                                   # 縁は多角形の球と円がずれるので少し内側
    nz = np.sqrt(np.clip(1 - r2, 0, 1))
    nx = X / 0.1
    truth = np.degrees(np.arctan2(nz, -nx))
    for deg in (0, 45, 90, 135):
        baked = (angle[disc] > deg).mean()
        expect = (truth[disc] > deg).mean()
        check(abs(baked - expect) < 0.05, f"light at {deg:3d} deg : lit area {baked * 100:.1f} % (the formula {expect * 100:.1f} %)")
    mirror = angle[:, ::-1]
    sym = np.abs(angle + mirror - 180.0)[disc & disc[:, ::-1]]
    check(np.percentile(sym, 95) < 3.0, f"left-right symmetric : theta(x) + theta(-x) = 180 (95 % within {np.percentile(sym, 95):.2f} deg)")
    pixels = read_png_gray(png)
    check(pixels.shape == (256, 256) and np.abs(pixels.astype(np.float64) - np.round(angle / 180 * 255)).max() <= 1,
          f"the PNG holds the angle / 180 x 255 ({pixels.shape}, row 0 = top : right side of the head (+x) is lit longer : "
          f"{pixels[128, 200]} > {pixels[128, 56]})")
    check(pixels[128, 200] > pixels[128, 56], "the head's right (+x, image right) stays lit longer when the light comes from the right")
    s.face_bake_blur = 4.0
    blurred, *_ = face_shadow.bake(obj, s)
    check(np.abs(np.diff(blurred, axis=1)).max() < np.abs(np.diff(angle, axis=1)).max(), "Blur makes the steps smaller")
    s.face_bake_smooth = 1.0
    s.face_bake_blur = 0.0
    s.head_radius = (0.1, 0.1, 0.1)
    smooth, *_ = face_shadow.bake(obj, s)
    check(np.abs(smooth - truth)[disc].max() < 1.0, "Smooth 1 = the head ball's normals")

    # 操作 (パネルのボタン)
    s.face_map_folder = os.path.join(OUT, "op")
    bpy.context.view_layer.objects.active = obj
    result = bpy.ops.tsumugi.toon_bake_face_shadow()
    check(result == {"FINISHED"} and os.path.exists(os.path.join(OUT, "op", "FaceShadowMap.png")), f"the Bake Face Shadow button ({result})")
    print("BLENDER_TEST " + ("PASS" if not errors else "FAIL : " + " / ".join(errors)))


main()
