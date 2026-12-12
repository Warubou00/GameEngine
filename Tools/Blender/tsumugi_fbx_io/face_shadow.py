# ==========================================================================
# TS6 : Bake Face Shadow (顔の影の閾値のテクスチャ)。1.4.0
#   見本のトゥーンの ToonFace (Use Face Shadow Map) が読む FaceShadowMap.png と FaceShadowMap.json を作る
#   - Face の部位の面を「頭の正面から」見た 2D (頭の空間の 右 / 上、m) に描く。頭の空間はエンジンの ToonCharacter と同じ :
#     中心 = 頭の骨の根元 (置いた姿勢) + 上へ Head Center Up、上 = +Z、前 = -Y (アーマチュアの向き)、右 = 前 × 上 (キャラの右)
#   - 画素ごとに、面の法線 (Smooth で頭の楕円体の向きと混ぜる) から「水平に回した光 (正面 0 度 → 右 180 度) で影になる角度」θ* を出し、
#     θ* / 180 を 8 bit の白黒で書く (光が右から来る時。エンジンは左からの光で左右を反転して読む)。Blur でぼかす (ぼかした閾値 = 影の境目が滑らか)
#   - 顔の外は頭の楕円体の法線の値で埋める (端で読んでも跳ねない)
#   - FaceShadowMap.json : 地図の中心 / 大きさ / 頭の中心 (エンジンのモデルの空間)。見本の Toon > Make Toon Materials が ToonFace の値に入れる
#   画像は Blender の画像を使わず、PNG を直に書く (行の順 / 色空間の変換が入らない)
# ==========================================================================
import json
import math
import os
import struct
import zlib

import bpy
import numpy as np
from mathutils import Vector

from . import toon_parts

FORMAT = "TsumugiFaceShadowMap"


def head_space(obj, s):
    """(中心, 右, 上, 前) をワールドで。頭の骨が無ければ Face の面の真ん中の後ろ"""
    arm = toon_parts._armature_of(obj)
    up, forward = Vector((0.0, 0.0, 1.0)), Vector((0.0, -1.0, 0.0))
    center = None
    if arm is not None:
        rot = arm.matrix_world.to_3x3()
        up, forward = (rot @ up).normalized(), (rot @ forward).normalized()
        bone = arm.data.bones.get(s.head_bone)
        if bone is not None:
            center = arm.matrix_world @ bone.head_local
    right = forward.cross(up).normalized()
    if center is None:
        faces = toon_parts.faces_of(obj, "Face")
        centers = toon_parts.face_centers(obj)
        pts = centers[faces] if faces.any() else centers
        mid = Vector(pts.mean(axis=0))
        center = mid - forward * float(s.head_radius[2]) - up * s.face_center_up
    center = center + up * s.face_center_up
    return center, right, up, forward


def _png_gray(path, rows):
    """8 bit の白黒の PNG (rows : (h, w) uint8、0 行目 = 上)"""
    h, w = rows.shape
    raw = b"".join(b"\x00" + rows[y].tobytes() for y in range(h))
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 0, 0, 0, 0)) +
                chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def _blur(a, sigma):
    if sigma <= 0.0:
        return a
    r = max(1, int(math.ceil(sigma * 3)))
    k = np.exp(-0.5 * (np.arange(-r, r + 1) / sigma) ** 2)
    k /= k.sum()
    pad = np.pad(a, r, mode="edge")
    tmp = np.zeros_like(pad)
    for i in range(2 * r + 1):
        tmp[:, r:-r] += k[i] * pad[:, i:i + a.shape[1]]
    out = np.zeros_like(a)
    for i in range(2 * r + 1):
        out += k[i] * tmp[i:i + a.shape[0], r:-r]
    return out


def threshold_of(nx, nz):
    """法線 (右, 前) から、水平の光 (sin θ, cos θ) で影になる角度 (度、0〜180)。θ < θ* なら光"""
    return np.degrees(np.arctan2(nz, -nx))


def bake(obj, s):
    """焼く。(閾値の画像 (h, w) 0〜180 度, 中心 (x, y), 大きさ m, 顔の画素の数, 頭の空間)"""
    center, right, up, forward = head_space(obj, s)
    mesh = obj.data
    mesh.calc_loop_triangles()
    faces = toon_parts.faces_of(obj, "Face")
    if not faces.any():
        raise RuntimeError("No Face part (Create Slots and Assign Face first)")
    mw = obj.matrix_world
    nrm = mw.to_3x3().inverted_safe().transposed()
    co = np.empty(len(mesh.vertices) * 3, np.float32)
    mesh.vertices.foreach_get("co", co)
    co = co.reshape(-1, 3)
    world = co @ np.array(mw.to_3x3(), np.float32).T + np.array(mw.translation, np.float32)
    corner_n = np.empty(len(mesh.loops) * 3, np.float32)
    mesh.corner_normals.foreach_get("vector", corner_n) if hasattr(mesh, "corner_normals") else mesh.loops.foreach_get("normal", corner_n)
    corner_n = corner_n.reshape(-1, 3) @ np.array(nrm, np.float32).T
    tris = np.empty(len(mesh.loop_triangles) * 3, np.int32)
    mesh.loop_triangles.foreach_get("loops", tris)
    tris = tris.reshape(-1, 3)
    tri_poly = np.empty(len(mesh.loop_triangles), np.int32)
    mesh.loop_triangles.foreach_get("polygon_index", tri_poly)
    tris = tris[faces[tri_poly]]
    loop_v = np.empty(len(mesh.loops), np.int32)
    mesh.loops.foreach_get("vertex_index", loop_v)

    basis = np.array([right, up, forward], np.float32)            # (3, 3) 行 = 右 / 上 / 前
    rel = (world - np.array(center, np.float32)) @ basis.T          # 頭の空間の位置
    nh = corner_n @ basis.T
    radius = np.maximum(np.array(s.head_radius, np.float32), 1e-3)
    p = rel[loop_v[tris]]                                           # (t, 3, 3)
    n = nh[tris]
    # 正面から見える面だけ
    front = (n[:, :, 2].mean(axis=1) > 0.0)
    p, n = p[front], n[front]
    lo, hi = p[:, :, :2].reshape(-1, 2).min(axis=0), p[:, :, :2].reshape(-1, 2).max(axis=0)
    mid = (lo + hi) * 0.5
    size = float((hi - lo).max() * 1.1)
    res = int(s.face_map_resolution)
    # 画素の真ん中の頭の空間の位置
    xs = (np.arange(res) + 0.5) / res - 0.5
    gx = mid[0] + xs * size                       # 列 → 右
    gy = mid[1] - xs * size                       # 行 (0 = 上) → 上
    depth = np.full((res, res), -1e9, np.float32)
    normal = np.zeros((res, res, 3), np.float32)
    for t in range(len(p)):
        a, b, c = p[t]
        x0 = int(max(0, math.floor(((min(a[0], b[0], c[0]) - mid[0]) / size + 0.5) * res - 0.5)))
        x1 = int(min(res - 1, math.ceil(((max(a[0], b[0], c[0]) - mid[0]) / size + 0.5) * res - 0.5)))
        y0 = int(max(0, math.floor((0.5 - (max(a[1], b[1], c[1]) - mid[1]) / size) * res - 0.5)))
        y1 = int(min(res - 1, math.ceil((0.5 - (min(a[1], b[1], c[1]) - mid[1]) / size) * res - 0.5)))
        if x1 < x0 or y1 < y0:
            continue
        X, Y = np.meshgrid(gx[x0:x1 + 1], gy[y0:y1 + 1])
        d = (b[1] - c[1]) * (a[0] - c[0]) + (c[0] - b[0]) * (a[1] - c[1])
        if abs(d) < 1e-12:
            continue
        w0 = ((b[1] - c[1]) * (X - c[0]) + (c[0] - b[0]) * (Y - c[1])) / d
        w1 = ((c[1] - a[1]) * (X - c[0]) + (a[0] - c[0]) * (Y - c[1])) / d
        w2 = 1.0 - w0 - w1
        inside = (w0 >= -1e-4) & (w1 >= -1e-4) & (w2 >= -1e-4)
        if not inside.any():
            continue
        z = w0 * a[2] + w1 * b[2] + w2 * c[2]
        sub = depth[y0:y1 + 1, x0:x1 + 1]
        better = inside & (z > sub)
        if not better.any():
            continue
        sub[better] = z[better]
        nn = w0[..., None] * n[t, 0] + w1[..., None] * n[t, 1] + w2[..., None] * n[t, 2]
        normal[y0:y1 + 1, x0:x1 + 1][better] = nn[better]
    covered = depth > -1e8
    # 頭の楕円体の法線 (顔の外の埋め / Smooth で混ぜる)
    X, Y = np.meshgrid(gx, gy)
    qx, qy = X / radius[0], Y / radius[1]
    qz = np.sqrt(np.clip(1.0 - qx * qx - qy * qy, 0.0, 1.0))
    sphere = np.stack([qx / radius[0], qy / radius[1], qz / radius[2]], axis=-1)
    sphere /= np.maximum(np.linalg.norm(sphere, axis=-1, keepdims=True), 1e-8)
    normal /= np.maximum(np.linalg.norm(normal, axis=-1, keepdims=True), 1e-8)
    blended = normal * (1.0 - s.face_bake_smooth) + sphere * s.face_bake_smooth
    final = np.where(covered[..., None], blended, sphere)
    angle = threshold_of(final[..., 0], final[..., 2])
    angle = np.clip(_blur(angle.astype(np.float64), s.face_bake_blur), 0.0, 180.0)
    return angle, (float(mid[0]), float(mid[1])), size, int(covered.sum()), (center, right, up, forward)


def write(obj, s, folder):
    angle, mid, size, covered, (center, right, up, forward) = bake(obj, s)
    os.makedirs(folder, exist_ok=True)
    png = os.path.join(folder, "FaceShadowMap.png")
    _png_gray(png, np.clip(np.round(angle / 180.0 * 255.0), 0, 255).astype(np.uint8))
    # エンジンのモデルの空間 (左手系 / +Y 上) : Blender (x, y, z) → (x, z, y)
    info = {"format": FORMAT, "version": 1, "center": [mid[0], mid[1]], "size": size,
            "headCenterUp": s.face_center_up, "headRadius": list(s.head_radius),
            "headCenter": [center.x, center.z, center.y], "resolution": int(s.face_map_resolution), "pixels": covered}
    with open(os.path.join(folder, "FaceShadowMap.json"), "w", encoding="utf-8") as f:
        json.dump(info, f, indent=2)
    return png, info


def default_folder(obj):
    """モデルのテクスチャのフォルダ (無ければ .blend の隣)"""
    image = toon_parts.base_image(obj)
    if image is not None and image.filepath and not image.packed_file:
        return os.path.dirname(bpy.path.abspath(image.filepath))
    return bpy.path.abspath("//") or os.getcwd()


class TSUMUGI_OT_toon_bake_face_shadow(toon_parts._MeshOp, bpy.types.Operator):
    """Bake FaceShadowMap.png (+ .json) from the Face part: the light angle at which each point of the face goes into shadow.
The sample ToonFace shader reads it (Use Face Shadow Map)"""
    bl_idname = "tsumugi.toon_bake_face_shadow"
    bl_label = "Bake Face Shadow"

    def execute(self, context):
        obj = context.active_object
        if obj.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        s = obj.tsumugi_toon
        folder = bpy.path.abspath(s.face_map_folder) if s.face_map_folder else default_folder(obj)
        try:
            png, info = write(obj, s, folder)
        except RuntimeError as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        self.report({"INFO"}, f"Face shadow: {png} ({info['pixels']} face pixels, {info['size'] * 100:.1f} cm)")
        return {"FINISHED"}


classes = (TSUMUGI_OT_toon_bake_face_shadow,)


def register():
    for c in classes:
        bpy.utils.register_class(c)


def unregister():
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
