# ==========================================================================
# TS3 : Toon Parts (トゥーンの部位のマテリアル分け)。1.3.0 (TS6 1.4.0 : 顔の影の設定は face_shadow.py の Bake Face Shadow が使う)
#   1 つのメッシュの面を Face / Skin / Hair / Eye / Cloth の 5 つのマテリアル (どれも元のマテリアルの写し = 同じテクスチャ) に分ける
#   エンジンでは 1 つのスキンのメッシュのサブメッシュになり、見本の Toon > Make Toon Materials が名前で部位のシェーダーを当てる
#   - Create Slots : 5 つの枠を作る (元のマテリアルを写す)。最初は全部の面が Cloth。元の枠は外す
#   - Auto Hair    : 髪の骨 (Hair_ で始まる頂点のグループ) の重みの合計が Hair Threshold を超える面を Hair にする。
#                    さらに Head の重みが一番で頭の後ろ / 上の面と、前で顔の上に重なった層 (前髪) を「候補」として選ぶ (決めない。見て Assign)
#   - Auto Skin    : 体の骨の重みが一番で、テクスチャの色が Skin Color に近い面を候補として選ぶ
#                    (Pick Skin Color : 選んだ面 / Face の部位のテクスチャの色から取る)
#   - Select Face  : Head の重みが一番で頭の前 (Face Angle の中) の、一番内側の層の面を候補として選ぶ
#                    (頭の中心へ向けた線が Layer Depth 以内で別の面の表に当たる面 = 前髪 / 横の髪は外す)
#   - Assign <部位>: 選んだ面をその部位に。Select <部位> : その部位の面を選ぶ
#   - Outline Width: 選んだ面の頂点の色 (Col) の A に輪郭線の太さ (0〜1) を入れる (RGB は白のまま。TS4 の輪郭線が使う)
#   自動で全部は決めない (白い髪 / 肌 / 服は色で分けられない。候補を出して人が決める)
#   部位のマテリアルには印 (カスタムプロパティ tsumugi_toon_part) を付ける (名前が Hair.001 になっても分かる)
# ==========================================================================
import math

import bpy
import numpy as np
from bpy.props import EnumProperty, FloatProperty, FloatVectorProperty, StringProperty
from mathutils import Vector

PARTS = ("Face", "Skin", "Hair", "Eye", "Cloth")
PART_ITEMS = tuple((p.upper(), p, f"The {p} part") for p in PARTS)
TAG = "tsumugi_toon_part"
COLOR_NAME = "Col"


# ---------------------------------------------------------------------
# 設定 (メッシュに付ける。Object.tsumugi_toon)
# ---------------------------------------------------------------------

class TSUMUGI_ToonSettings(bpy.types.PropertyGroup):
    hair_prefix: StringProperty(name="Hair Bones", description="Vertex groups of the hair bones start with this", default="Hair")
    hair_threshold: FloatProperty(name="Hair Threshold", description="A face is hair when the hair bones' weight (average of its corners) is over this",
                                  default=0.5, min=0.0, max=1.0, subtype="FACTOR")
    head_bone: StringProperty(name="Head Bone", description="Vertex group of the head", default="Head")
    back_angle: FloatProperty(name="Back Angle", description="Head faces further than this from the front of the head are hair candidates",
                              default=math.radians(100.0), min=0.0, max=math.pi, subtype="ANGLE")
    top_angle: FloatProperty(name="Top Angle", description="Head faces higher than this above the head's middle are hair candidates",
                             default=math.radians(50.0), min=0.0, max=math.pi / 2, subtype="ANGLE")
    face_angle: FloatProperty(name="Face Angle", description="Select Face: head faces within this angle of the front of the head",
                              default=math.radians(60.0), min=0.0, max=math.pi, subtype="ANGLE")
    layer_depth: FloatProperty(name="Layer Depth", description="A head face with another surface this close above it, towards the head's middle, "
                               "is a layer on top of the face (bangs / side locks): a hair candidate, not the face",
                               default=0.04, min=0.0, soft_max=0.2, subtype="DISTANCE", unit="LENGTH")
    skin_color: FloatVectorProperty(name="Skin Color", description="Texture color of the skin (Pick Skin Color takes it from the selected faces)",
                                    subtype="COLOR_GAMMA", size=3, min=0.0, max=1.0, default=(0.98, 0.84, 0.76))   # sRGB (テクスチャの値)
    skin_tolerance: FloatProperty(name="Tolerance", description="Auto Skin: how far a face's texture color may be from the skin color",
                                  default=0.06, min=0.0, max=1.0)
    outline_width: FloatProperty(name="Width", description="Outline width written to the vertex color alpha (1 = the material's width, 0 = no line)",
                                 default=1.0, min=0.0, max=1.0, subtype="FACTOR")
    # TS6 : Bake Face Shadow (face_shadow.py)
    face_center_up: FloatProperty(name="Head Center Up", description="Head center above the head bone's root (the same as ToonCharacter's Head Center Offset)",
                                  default=0.08, soft_min=-0.2, soft_max=0.3, subtype="DISTANCE", unit="LENGTH")
    head_radius: FloatVectorProperty(name="Head Radius", description="Half size of the head ball: right / up / forward (the same as ToonFace's Head Radius)",
                                     size=3, default=(0.085, 0.1, 0.095), min=0.001, soft_max=0.5, subtype="XYZ_LENGTH", unit="LENGTH")
    face_bake_smooth: FloatProperty(name="Smooth", description="Mix the face normals with the head ball (1 = a ball, 0 = the model's normals: small shadows under the nose)",
                                    default=0.6, min=0.0, max=1.0, subtype="FACTOR")
    face_bake_blur: FloatProperty(name="Blur", description="Blur of the map in pixels (smooth shadow edges)", default=4.0, min=0.0, soft_max=20.0)
    face_map_resolution: bpy.props.IntProperty(name="Size", description="Width and height of FaceShadowMap.png", default=512, min=64, max=2048)
    face_map_folder: StringProperty(name="Folder", description="Where to write FaceShadowMap.png / .json (empty = the folder of the model's texture)",
                                    default="", subtype="DIR_PATH")
    counts: StringProperty(default="")   # 最後の操作の後の部位ごとの面の数 (画面に出す。毎回の描画で数えない)


# ---------------------------------------------------------------------
# 部位の枠
# ---------------------------------------------------------------------

def part_of(material):
    """部位のマテリアルならその名前 (Face など)、違えば None"""
    if material is None:
        return None
    p = material.get(TAG)
    return p if p in PARTS else None


def part_slots(obj):
    """部位 → 枠の番号"""
    out = {}
    for i, s in enumerate(obj.material_slots):
        p = part_of(s.material)
        if p and p not in out:
            out[p] = i
    return out


def _face_materials(mesh):
    idx = np.zeros(len(mesh.polygons), np.int32)
    mesh.polygons.foreach_get("material_index", idx)
    return idx


def create_slots(obj):
    """5 つの部位の枠を作る (もうある部位はそのまま)。部位でない枠の面は Cloth へ移し、その枠を外す。戻り値 = 作った部位"""
    mesh = obj.data
    have = part_slots(obj)
    base = None
    for s in obj.material_slots:
        if s.material is not None and part_of(s.material) is None:
            base = s.material
            break
    if base is None and have:
        base = obj.material_slots[next(iter(have.values()))].material
    made = []
    materials = {p: obj.material_slots[i].material for p, i in have.items()}
    for p in PARTS:
        if p in materials:
            continue
        m = base.copy() if base is not None else bpy.data.materials.new(p)
        m.name = p
        m[TAG] = p
        materials[p] = m
        made.append(p)
    # 面の部位 (今の枠 → 部位。部位でない枠は Cloth)
    old = _face_materials(mesh)
    old_part = [part_of(s.material) or "Cloth" for s in obj.material_slots] or ["Cloth"]
    new_index = {p: i for i, p in enumerate(PARTS)}
    remap = np.array([new_index[p] for p in old_part], np.int32)
    mesh.materials.clear()
    for p in PARTS:
        mesh.materials.append(materials[p])
    mesh.polygons.foreach_set("material_index", remap[np.clip(old, 0, len(remap) - 1)])
    mesh.update()
    return made


def counts(obj):
    """部位 → 面の数 (部位でない枠の面は "Other")"""
    idx = _face_materials(obj.data)
    names = [part_of(s.material) or "Other" for s in obj.material_slots]
    out = {p: 0 for p in PARTS}
    if not names:
        out["Other"] = len(idx)
        return out
    for i, n in enumerate(np.bincount(np.clip(idx, 0, len(names) - 1), minlength=len(names))):
        out[names[i]] = out.get(names[i], 0) + int(n)
    return out


def counts_text(obj):
    c = counts(obj)
    return "  ".join(f"{k} {v}" for k, v in c.items() if k in PARTS or v)


def assign(obj, part, faces):
    """faces (面の番号の配列 / bool の配列) を部位に"""
    slots = part_slots(obj)
    if part not in slots:
        raise ValueError(f"No '{part}' slot (Create Slots first)")
    idx = _face_materials(obj.data)
    idx[faces] = slots[part]
    obj.data.polygons.foreach_set("material_index", idx)
    obj.data.update()


def faces_of(obj, part):
    slots = part_slots(obj)
    if part not in slots:
        return np.zeros(len(obj.data.polygons), bool)
    return _face_materials(obj.data) == slots[part]


# ---------------------------------------------------------------------
# 重み / 形
# ---------------------------------------------------------------------

def _corner_vertices(mesh):
    """面ごとの頂点 : (全部の角の頂点, 面の始まり, 面の角の数)"""
    n = len(mesh.polygons)
    start = np.zeros(n, np.int32)
    total = np.zeros(n, np.int32)
    mesh.polygons.foreach_get("loop_start", start)
    mesh.polygons.foreach_get("loop_total", total)
    verts = np.zeros(len(mesh.loops), np.int32)
    mesh.loops.foreach_get("vertex_index", verts)
    return verts, start, total


def _face_mean(mesh, per_vertex):
    """頂点ごとの値 (n, k) / (n,) → 面ごとの平均"""
    verts, start, total = _corner_vertices(mesh)
    corner = per_vertex[verts]
    sums = np.add.reduceat(corner, start, axis=0)
    return sums / (total[:, None] if corner.ndim == 2 else total)


def vertex_weights(obj):
    """(頂点 × グループ) の重み。グループの名前の一覧も返す"""
    mesh = obj.data
    names = [g.name for g in obj.vertex_groups]
    w = np.zeros((len(mesh.vertices), len(names)), np.float32)
    for v in mesh.vertices:
        for g in v.groups:
            if g.group < len(names):
                w[v.index, g.group] = g.weight
    return w, names


def face_centers(obj):
    """面の中心 (ワールド)"""
    mesh = obj.data
    c = np.zeros(len(mesh.polygons) * 3, np.float32)
    mesh.polygons.foreach_get("center", c)
    c = c.reshape(-1, 3)
    m = np.array(obj.matrix_world, np.float32)
    return c @ m[:3, :3].T + m[:3, 3]


def _armature_of(obj):
    for mod in obj.modifiers:
        if mod.type == "ARMATURE" and mod.object is not None:
            return mod.object
    return obj.parent if obj.parent is not None and obj.parent.type == "ARMATURE" else None


def head_frame(obj, head_bone):
    """頭の真ん中 (ワールド) と前の向き (アーマチュアの -Y)。骨が無ければ Head のグループの頂点から"""
    arm = _armature_of(obj)
    forward = Vector((0.0, -1.0, 0.0))
    if arm is not None:
        forward = (arm.matrix_world.to_3x3() @ forward).normalized()
        bone = arm.data.bones.get(head_bone)
        if bone is not None:
            mid = arm.matrix_world @ ((bone.head_local + bone.tail_local) * 0.5)
            return np.array(mid, np.float32), np.array(forward, np.float32)
    return None, np.array(forward, np.float32)


def _dominant(weights):
    """頂点ごとの一番重いグループ (重みが無い頂点は -1)"""
    d = np.argmax(weights, axis=1)
    d[weights.max(axis=1) <= 0.0] = -1
    return d


def _face_dominant(obj, weights):
    """面ごとの一番重いグループ (角の重みの平均で)"""
    fw = _face_mean(obj.data, weights)
    d = np.argmax(fw, axis=1)
    d[fw.max(axis=1) <= 0.0] = -1
    return d, fw


def hair_faces(obj, s, weights=None, names=None):
    """(髪の骨の重みが Hair Threshold を超える面, 候補 = Head の後ろ / 上の面と、前で顔の上に重なった層 (前髪 / 横の髪))"""
    if weights is None:
        weights, names = vertex_weights(obj)
    hair_cols = [i for i, n in enumerate(names) if n.startswith(s.hair_prefix)]
    n = len(obj.data.polygons)
    if not hair_cols:
        sure = np.zeros(n, bool)
    else:
        sure = _face_mean(obj.data, weights[:, hair_cols].sum(axis=1)) > s.hair_threshold
    candidates = np.zeros(n, bool)
    if s.head_bone in names:
        dom, _ = _face_dominant(obj, weights)
        head = dom == names.index(s.head_bone)
        mid, forward = head_frame(obj, s.head_bone)
        if mid is not None:
            d = face_centers(obj) - mid
            length = np.linalg.norm(d, axis=1) + 1e-9
            angle = np.arccos(np.clip((d @ forward) / length, -1.0, 1.0))
            elevation = np.arcsin(np.clip(d[:, 2] / length, -1.0, 1.0))
            candidates = head & ~sure & ((angle > s.back_angle) | (elevation > s.top_angle))
            rest = head & ~sure & ~candidates
            candidates |= outer_layer(obj, rest, mid, s.layer_depth)   # 前髪 / 横の髪 (顔の上に重なった層)
    return sure, candidates


def world_bvh(obj):
    """面の番号そのままの BVH (ワールド)。モディファイアは掛けない (休みの姿勢の形)"""
    from mathutils.bvhtree import BVHTree
    mesh = obj.data
    co = np.zeros(len(mesh.vertices) * 3, np.float32)
    mesh.vertices.foreach_get("co", co)
    m = np.array(obj.matrix_world, np.float32)
    co = co.reshape(-1, 3) @ m[:3, :3].T + m[:3, 3]
    verts, start, total = _corner_vertices(mesh)
    return BVHTree.FromPolygons(co.tolist(), [verts[a:a + n].tolist() for a, n in zip(start, total)])


def outer_layer(obj, faces, center, depth):
    """faces のうち、頭の中心へ向けた線が depth 以内で別の面の表 (外向き) に当たる物 = 上に重なった層 (前髪 / 横の髪 / 襟)。
    顔の肌は中へ向けると頭の内側 (面の裏) にしか当たらない"""
    out = np.zeros(len(faces), bool)
    idx = np.flatnonzero(faces)
    if not len(idx):
        return out
    bvh = world_bvh(obj)
    centers = face_centers(obj)
    o = Vector(center)
    for f in idx:
        p = Vector(centers[f])
        d = o - p
        length = d.length
        if length < 1e-6:
            continue
        d /= length
        # 毛束は薄い板 : すぐ裏 (同じ毛束の裏面) に当たるので、裏の面は抜けて先を見る
        start, left = p + d * 0.0005, min(depth, length)
        for _ in range(16):
            loc, normal, hit, dist = bvh.ray_cast(start, d, left)
            if hit is None:
                break
            if normal.dot(d) < 0.0 and hit != f:
                out[f] = True
                break
            start, left = loc + d * 0.0005, left - dist - 0.0005
            if left <= 0.0:
                break
    return out


def face_candidates(obj, s, weights=None, names=None):
    """Head の重みが一番で頭の前の面のうち、一番内側の層 (前髪 / 横の髪 / 襟の下の肌)"""
    if weights is None:
        weights, names = vertex_weights(obj)
    n = len(obj.data.polygons)
    if s.head_bone not in names:
        return np.zeros(n, bool)
    dom, _ = _face_dominant(obj, weights)
    head = dom == names.index(s.head_bone)
    mid, forward = head_frame(obj, s.head_bone)
    if mid is None:
        return head
    d = face_centers(obj) - mid
    length = np.linalg.norm(d, axis=1) + 1e-9
    angle = np.arccos(np.clip((d @ forward) / length, -1.0, 1.0))
    elevation = np.arcsin(np.clip(d[:, 2] / length, -1.0, 1.0))
    front = head & (angle < s.face_angle) & (elevation < s.top_angle)
    return front & ~outer_layer(obj, front, mid, s.layer_depth)


def base_image(obj):
    """部位の (無ければ最初の) マテリアルの Base Color の画像"""
    for slot in obj.material_slots:
        m = slot.material
        if m is None or m.node_tree is None:   # use_nodes は Blender 6.0 で無くなる (5.x では常にノード)
            continue
        bsdf = next((n for n in m.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
        if bsdf is None:
            continue
        for link in bsdf.inputs["Base Color"].links:
            if link.from_node.type == "TEX_IMAGE" and link.from_node.image is not None:
                return link.from_node.image
    return None


def face_colors(obj, size=512):
    """面の中心の UV のテクスチャの色 (sRGB 0〜1、(面, 3))。画像が無ければ None"""
    image = base_image(obj)
    mesh = obj.data
    if image is None or mesh.uv_layers.active is None or image.size[0] == 0:
        return None
    small = image.copy()
    try:
        small.scale(size, size)
        px = np.zeros(size * size * 4, np.float32)
        small.pixels.foreach_get(px)
    finally:
        bpy.data.images.remove(small)
    px = px.reshape(size, size, 4)
    uv = np.zeros(len(mesh.loops) * 2, np.float32)
    mesh.uv_layers.active.data.foreach_get("uv", uv)
    uv = uv.reshape(-1, 2)
    _, start, _ = _corner_vertices(mesh)
    total = np.zeros(len(mesh.polygons), np.int32)
    mesh.polygons.foreach_get("loop_total", total)
    fuv = np.add.reduceat(uv, start, axis=0) / total[:, None]
    x = np.clip((np.mod(fuv[:, 0], 1.0) * size).astype(np.int32), 0, size - 1)
    y = np.clip((np.mod(fuv[:, 1], 1.0) * size).astype(np.int32), 0, size - 1)
    rgb = px[y, x, :3]
    if not image.is_float and image.colorspace_settings.name.lower().startswith("srgb"):
        rgb = np.where(rgb <= 0.0031308, rgb * 12.92, 1.055 * np.power(np.maximum(rgb, 0), 1 / 2.4) - 0.055)   # Blender は線形で持つ
    return np.clip(rgb, 0.0, 1.0)


def body_faces(obj, s, weights, names):
    """体の骨 (Head / 髪 / 揺れものの鎖でない) の重みが一番の面"""
    chain = ("Hair", "Skirt", "Ribbon", s.hair_prefix)
    body = np.array([not (nm == s.head_bone or any(nm.startswith(c) for c in chain)) for nm in names] + [False], bool)
    dom, _ = _face_dominant(obj, weights)
    return body[dom]   # -1 (重み無し) = 最後の False


def skin_candidates(obj, s, weights=None, names=None):
    """体の骨の重みが一番で、テクスチャの色が Skin Color に近い面 (顔の肌は Select Face で)"""
    if weights is None:
        weights, names = vertex_weights(obj)
    colors = face_colors(obj)
    if colors is None:
        return np.zeros(len(obj.data.polygons), bool)
    near = np.linalg.norm(colors - np.array(s.skin_color, np.float32), axis=1) <= s.skin_tolerance
    return body_faces(obj, s, weights, names) & near


def pick_color(obj, faces):
    """faces のテクスチャの色の真ん中の値 (sRGB)。画像が無い / 面が無ければ None"""
    colors = face_colors(obj)
    if colors is None or not faces.any():
        return None
    return np.median(colors[faces], axis=0)


# ---------------------------------------------------------------------
# 頂点の色 (輪郭線の太さ)
# ---------------------------------------------------------------------

def ensure_colors(obj):
    """Col (角ごと / 8 bit) が無ければ白 (A = 1) で作る。描画 / 書き出しに使う色にする"""
    mesh = obj.data
    attr = mesh.color_attributes.get(COLOR_NAME)
    if attr is None:
        attr = mesh.color_attributes.new(COLOR_NAME, "BYTE_COLOR", "CORNER")
        ones = np.ones(len(mesh.loops) * 4, np.float32)
        attr.data.foreach_set("color", ones)
    mesh.color_attributes.active_color = attr
    mesh.color_attributes.render_color_index = mesh.color_attributes.find(attr.name)
    return attr


def set_outline_width(obj, faces, width):
    """faces の角の A を width に (RGB はそのまま)。戻り値 = 変えた角の数"""
    mesh = obj.data
    attr = ensure_colors(obj)
    col = np.zeros(len(attr.data) * 4, np.float32)
    attr.data.foreach_get("color", col)
    col = col.reshape(-1, 4)
    _, start, total = _corner_vertices(mesh)
    sel = np.flatnonzero(faces)
    if attr.domain == "CORNER":
        corners = np.concatenate([np.arange(start[f], start[f] + total[f]) for f in sel]) if len(sel) else np.zeros(0, np.int32)
    else:
        verts, _, _ = _corner_vertices(mesh)
        corners = np.unique(np.concatenate([verts[start[f]:start[f] + total[f]] for f in sel])) if len(sel) else np.zeros(0, np.int32)
    col[corners, 3] = width
    attr.data.foreach_set("color", col.ravel())
    mesh.update()
    return len(corners)


# ---------------------------------------------------------------------
# 選ぶ (編集モードで見せる)
# ---------------------------------------------------------------------

def _selected_faces(obj):
    sel = np.zeros(len(obj.data.polygons), bool)
    obj.data.polygons.foreach_get("select", sel)
    return sel


def _select(context, obj, faces, extend=False):
    """faces を選んで編集モード (面の選択) にする"""
    if obj.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    mesh = obj.data
    sel = (_selected_faces(obj) | faces) if extend else faces
    mesh.polygons.foreach_set("select", sel)
    verts, start, total = _corner_vertices(mesh)
    vsel = np.zeros(len(mesh.vertices), bool)
    if sel.any():
        vsel[np.concatenate([verts[start[f]:start[f] + total[f]] for f in np.flatnonzero(sel)])] = True
    mesh.vertices.foreach_set("select", vsel)
    esel = np.zeros(len(mesh.edges), bool)
    ev = np.zeros(len(mesh.edges) * 2, np.int32)
    mesh.edges.foreach_get("vertices", ev)
    ev = ev.reshape(-1, 2)
    esel[:] = vsel[ev[:, 0]] & vsel[ev[:, 1]]
    mesh.edges.foreach_set("select", esel)
    mesh.update()
    bpy.ops.object.mode_set(mode="EDIT")
    context.tool_settings.mesh_select_mode = (False, False, True)
    return int(sel.sum())


class _MeshOp:
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        o = context.active_object
        return o is not None and o.type == "MESH"

    def done(self, obj):
        obj.tsumugi_toon.counts = counts_text(obj)


class TSUMUGI_OT_toon_create_slots(_MeshOp, bpy.types.Operator):
    """Make the Face / Skin / Hair / Eye / Cloth material slots (copies of the current material: the same texture). All faces start as Cloth"""
    bl_idname = "tsumugi.toon_create_slots"
    bl_label = "Create Slots"

    def execute(self, context):
        obj = context.active_object
        if obj.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        made = create_slots(obj)
        self.done(obj)
        self.report({"INFO"}, f"Toon parts: made {', '.join(made) if made else 'nothing (all slots exist)'}")
        return {"FINISHED"}


class TSUMUGI_OT_toon_auto_hair(_MeshOp, bpy.types.Operator):
    """Faces moved by the hair bones become Hair. Back / top head faces are selected as candidates (check them, then Assign Hair)"""
    bl_idname = "tsumugi.toon_auto_hair"
    bl_label = "Auto Hair"

    def execute(self, context):
        obj = context.active_object
        if obj.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        if "Hair" not in part_slots(obj):
            create_slots(obj)
        sure, candidates = hair_faces(obj, obj.tsumugi_toon)
        assign(obj, "Hair", sure)
        _select(context, obj, candidates)
        self.done(obj)
        self.report({"INFO"}, f"Hair: {int(sure.sum())} faces; {int(candidates.sum())} candidate faces selected")
        return {"FINISHED"}


class TSUMUGI_OT_toon_auto_skin(_MeshOp, bpy.types.Operator):
    """Select body faces whose texture color is near the skin color (candidates: check them, then Assign Skin)"""
    bl_idname = "tsumugi.toon_auto_skin"
    bl_label = "Auto Skin"

    def execute(self, context):
        obj = context.active_object
        if obj.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        faces = skin_candidates(obj, obj.tsumugi_toon)
        n = _select(context, obj, faces)
        self.report({"INFO"} if n else {"WARNING"}, f"Skin: {n} candidate faces selected" if n else "No skin candidates (no texture, or Pick Skin Color / Tolerance)")
        return {"FINISHED"}


class TSUMUGI_OT_toon_pick_skin(_MeshOp, bpy.types.Operator):
    """Take the skin color from the texture under the selected faces (nothing selected: the Face part)"""
    bl_idname = "tsumugi.toon_pick_skin"
    bl_label = "Pick Skin Color"

    def execute(self, context):
        obj = context.active_object
        was_edit = obj.mode == "EDIT"
        if was_edit:
            bpy.ops.object.mode_set(mode="OBJECT")
        faces = _selected_faces(obj)
        if not faces.any():
            faces = faces_of(obj, "Face")
        c = pick_color(obj, faces)
        if was_edit:
            bpy.ops.object.mode_set(mode="EDIT")
        if c is None:
            self.report({"WARNING"}, "No texture, or no faces selected (and no Face part)")
            return {"CANCELLED"}
        obj.tsumugi_toon.skin_color = c.tolist()
        self.report({"INFO"}, f"Skin color ({c[0]:.2f}, {c[1]:.2f}, {c[2]:.2f}) from {int(faces.sum())} faces")
        return {"FINISHED"}


class TSUMUGI_OT_toon_select_face(_MeshOp, bpy.types.Operator):
    """Select the front of the head (candidates for Face: check them, then Assign Face)"""
    bl_idname = "tsumugi.toon_select_face"
    bl_label = "Select Face"

    def execute(self, context):
        obj = context.active_object
        if obj.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        faces = face_candidates(obj, obj.tsumugi_toon) & ~faces_of(obj, "Hair")
        n = _select(context, obj, faces)
        self.report({"INFO"}, f"Face: {n} candidate faces selected")
        return {"FINISHED"}


class TSUMUGI_OT_toon_assign(_MeshOp, bpy.types.Operator):
    """Put the selected faces into this part"""
    bl_idname = "tsumugi.toon_assign"
    bl_label = "Assign"
    part: EnumProperty(name="Part", items=PART_ITEMS)

    def execute(self, context):
        obj = context.active_object
        was_edit = obj.mode == "EDIT"
        if was_edit:
            bpy.ops.object.mode_set(mode="OBJECT")
        part = self.part.capitalize()
        if part not in part_slots(obj):
            create_slots(obj)
        faces = _selected_faces(obj)
        assign(obj, part, faces)
        if was_edit:
            bpy.ops.object.mode_set(mode="EDIT")
        self.done(obj)
        self.report({"INFO"}, f"{part}: {int(faces.sum())} faces assigned")
        return {"FINISHED"}


class TSUMUGI_OT_toon_select_part(_MeshOp, bpy.types.Operator):
    """Select the faces of this part"""
    bl_idname = "tsumugi.toon_select_part"
    bl_label = "Select Part"
    part: EnumProperty(name="Part", items=PART_ITEMS)

    def execute(self, context):
        obj = context.active_object
        if obj.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        n = _select(context, obj, faces_of(obj, self.part.capitalize()))
        self.report({"INFO"}, f"{self.part.capitalize()}: {n} faces selected")
        return {"FINISHED"}


class TSUMUGI_OT_toon_outline_width(_MeshOp, bpy.types.Operator):
    """Write the outline width into the vertex color alpha of the selected faces (all faces when nothing is selected). RGB stays white"""
    bl_idname = "tsumugi.toon_outline_width"
    bl_label = "Set Outline Width"

    def execute(self, context):
        obj = context.active_object
        was_edit = obj.mode == "EDIT"
        if was_edit:
            bpy.ops.object.mode_set(mode="OBJECT")
        faces = _selected_faces(obj)
        if not faces.any():
            faces[:] = True
        n = set_outline_width(obj, faces, obj.tsumugi_toon.outline_width)
        if was_edit:
            bpy.ops.object.mode_set(mode="EDIT")
        self.report({"INFO"}, f"Outline width {obj.tsumugi_toon.outline_width:.2f} on {int(faces.sum())} faces ({n} corners)")
        return {"FINISHED"}


# ---------------------------------------------------------------------
# チェック (export_ops.check_items から)。部位の枠のあるメッシュだけ
# ---------------------------------------------------------------------

def check_items(meshes):
    items = []
    for o in meshes:
        if o.type != "MESH" or not part_slots(o):
            continue
        c = counts(o)
        if c.get("Other", 0):
            items.append(("WARNING", f"'{o.name}' : {c['Other']} faces are not in a Toon part (Toon Parts > Assign)", ""))
        empty = [p for p in PARTS if c.get(p, 0) == 0]
        if empty:
            items.append(("INFO", f"'{o.name}' : Toon parts with no faces: {', '.join(empty)}", ""))
        items.append(("INFO", f"'{o.name}' : " + "  ".join(f"{p} {c.get(p, 0)}" for p in PARTS), ""))
        border = face_hair_border(o)
        if border:
            items.append(("INFO", f"'{o.name}' : {border} Face faces touch Hair (check the hairline: Select Part)", ""))
    return items


def face_hair_border(obj):
    """Hair の面と辺を共有する Face の面の数"""
    face, hair = faces_of(obj, "Face"), faces_of(obj, "Hair")
    if not face.any() or not hair.any():
        return 0
    mesh = obj.data
    verts, start, total = _corner_vertices(mesh)
    owner = np.repeat(np.arange(len(start)), total)
    nxt = np.arange(len(verts)) + 1
    ends = start + total
    nxt[ends - 1] = start   # 面の最後の角の次は最初の角
    a, b = verts, verts[nxt]
    key = np.minimum(a, b).astype(np.int64) * (len(mesh.vertices) + 1) + np.maximum(a, b)
    hair_keys = np.unique(key[hair[owner]])
    touching = np.isin(key, hair_keys) & face[owner]
    return int(np.unique(owner[touching]).size)


classes = (TSUMUGI_ToonSettings, TSUMUGI_OT_toon_create_slots, TSUMUGI_OT_toon_auto_hair, TSUMUGI_OT_toon_auto_skin, TSUMUGI_OT_toon_pick_skin, TSUMUGI_OT_toon_select_face,
           TSUMUGI_OT_toon_assign, TSUMUGI_OT_toon_select_part, TSUMUGI_OT_toon_outline_width)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.Object.tsumugi_toon = bpy.props.PointerProperty(type=TSUMUGI_ToonSettings)


def unregister():
    del bpy.types.Object.tsumugi_toon
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
