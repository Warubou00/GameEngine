# ==========================================================================
# 髪のボーン (HB1) : 選んだ髪のメッシュから、毛束ごとに 根元 → 毛先 の鎖のボーンを作る
#   付ける先 = 設定のアーマチュア (無ければ新しい HairRig と Hair_Root の骨を作る)
#   鎖の最初の骨は親の骨 (Head など) の子 (つなげない)。2 本目からは前の骨につなげる
#   名前 = <Prefix>_<F/B/L/R><番号>_<鎖の中の番号>。向きは頭の中心から見た根元の向き (アーマチュアの空間、前 = -Y)
#   作った骨には印 (tsumugi_hair = メッシュの hair_id) を付ける。作り直しはその印の骨だけを消してから作る
#   (手で足した骨は残す。消した骨の子だった骨は、同じ名前の新しい骨か、残った親へ付け直す)
#   骨の Z 軸は頭の中心から外へ向ける (揺らす時の回転の向きを毛束ごとにそろえる)
#   HB2 : 重み (hair_weights)、Armature モディファイアと親子。Reweight (骨はそのまま重みだけ) / Remove (骨と重みを消す)
#   HB3 : カーブ (Curve / Curves) からは骨だけ (重みは付けない)。Edit モードで選んだ面に毛束の印を付ける / 外す / 印の無い面を選ぶ
# ==========================================================================
import uuid
from contextlib import contextmanager

import bpy
from mathutils import Vector

from . import hair_build, hair_weights, properties

TAG = "tsumugi_hair"
HAIR_TYPES = {"MESH", "CURVE", "CURVES"}   # 髪のボーンを作れる物 (重みはメッシュだけ)
NEW_ARMATURE = "HairRig"
NEW_ROOT_BONE = "Hair_Root"
PARAMS = tuple(properties.hair_param_props().keys())


class HairError(Exception):
    pass


# ---------------------------------------------------------------------
# 準備
# ---------------------------------------------------------------------

def hair_id(obj):
    """メッシュの印。無い時や、複製して別のメッシュと同じ印になっている時は新しく作る"""
    s = obj.tsumugi_hair
    if not s.hair_id or any(o is not obj and o.type in HAIR_TYPES and o.tsumugi_hair.hair_id == s.hair_id
                            for o in bpy.data.objects):
        s.hair_id = uuid.uuid4().hex[:12]
    return s.hair_id


def hair_bones(arm, ident):
    return [b for b in arm.data.bones if b.get(TAG) == ident]


def root_center(context, obj):
    s = obj.tsumugi_hair
    if s.root_reference == "CURSOR":
        return context.scene.cursor.location.copy()
    arm = s.armature
    if arm is not None and s.parent_bone in arm.data.bones:
        b = arm.data.bones[s.parent_bone]
        return arm.matrix_world @ ((b.head_local + b.tail_local) * 0.5)
    corners = [obj.matrix_world @ Vector(c) for c in obj.bound_box]   # 親の骨が無い時 : 髪の真ん中
    lo = Vector((min(c.x for c in corners), min(c.y for c in corners), min(c.z for c in corners)))
    hi = Vector((max(c.x for c in corners), max(c.y for c in corners), max(c.z for c in corners)))
    return (lo + hi) * 0.5


def _new_armature(context, obj, center):
    data = bpy.data.armatures.new(NEW_ARMATURE)
    arm = bpy.data.objects.new(NEW_ARMATURE, data)
    (obj.users_collection[0] if obj.users_collection else context.scene.collection).objects.link(arm)
    context.view_layer.update()
    with _edit_armature(context, arm) as bones:
        b = bones.new(NEW_ROOT_BONE)
        b.head = center
        b.tail = center + Vector((0.0, 0.0, 0.1))
    return arm


@contextmanager
def _object_mode(context):
    """メッシュを読む前に Object モードへ (Edit モードのままだとメッシュのデータが古い)。後で元のモードへ"""
    vl = context.view_layer
    active = vl.objects.active
    mode = active.mode if active is not None else "OBJECT"
    if mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    try:
        yield
    finally:
        if active is not None and mode != "OBJECT" and vl.objects.active is active:
            try:
                bpy.ops.object.mode_set(mode=mode)
            except RuntimeError:
                pass


@contextmanager
def _edit_armature(context, arm):
    """アーマチュアだけを選んで Edit モードにする。終わったら選び方と見え方を戻す"""
    vl = context.view_layer
    if arm.name not in vl.objects:
        raise HairError(f"The armature {arm.name} is not in the view layer")
    active = vl.objects.active
    selected = [o for o in vl.objects if o.select_get()]
    hidden, hide_viewport = arm.hide_get(), arm.hide_viewport
    arm.hide_set(False)
    arm.hide_viewport = False
    for o in selected:
        o.select_set(False)
    arm.select_set(True)
    vl.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    try:
        yield arm.data.edit_bones
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")
        arm.select_set(False)
        arm.hide_viewport = hide_viewport
        arm.hide_set(hidden)
        for o in selected:
            o.select_set(True)
        vl.objects.active = active


# ---------------------------------------------------------------------
# 作る
# ---------------------------------------------------------------------

def _chains(obj, arm, center, params):
    """毛束を見つけて、アーマチュアの空間の鎖の点と名前の元 (向き) にする。
    戻り値 = ([(向き, 並べる角度, 点の一覧, 毛束)], 捨てた島の一覧, アーマチュアの空間の頭の中心)"""
    p = params
    strands, skipped = hair_build.find_strands(obj, center, p["merge_distance"], p["root_tolerance"], p["min_length"],
                                               obj.tsumugi_hair.root_reference)
    to_arm = arm.matrix_world.inverted()
    c = to_arm @ center
    chains = []
    for s in strands:
        n = hair_build.bone_count(s.length, p["bone_mode"], p["bone_count"], p["bone_length"], p["min_bones"], p["max_bones"])
        points = [to_arm @ q for q in hair_build.resample(s.points, n)]
        group, angle = hair_build.direction_group(points[0], c)
        chains.append((group, angle, points, s))
    chains.sort(key=lambda ch: ("FLRB".index(ch[0]), ch[1]))
    return chains, skipped, c


def bone_chains(arm, ident):
    """印の骨を鎖ごとに (根元から)。最初の骨 = 親が印の骨でない物"""
    ours = hair_bones(arm, ident)
    names = {b.name for b in ours}
    result = []
    for b in ours:
        if b.parent is not None and b.parent.name in names:
            continue
        chain = [b]
        while True:
            kids = [k for k in chain[-1].children if k.name in names]
            if not kids:
                break
            chain.append(kids[0])
        result.append(chain)
    return result


def _remove_old(bones, ident):
    """前に作った骨を消す。戻り値 = (消した骨の子だった (手で足した) 骨 → (元の親の名前, 残る先祖の名前)、消した骨の名前)"""
    ours = sorted(b.name for b in bones if b.get(TAG) == ident)
    names = set(ours)
    keep = {}
    for b in bones:
        if b.name in names or b.parent is None or b.parent.name not in names:
            continue
        anc = b.parent
        while anc is not None and anc.name in names:
            anc = anc.parent
        keep[b.name] = (b.parent.name, anc.name if anc is not None else None)
    for name in ours:
        bones.remove(bones[name])
    return keep, ours


def _reattach(bones, keep):
    """手で足した子の骨を、同じ名前の新しい骨か、残った先祖へ付け直す"""
    for child, (old_parent, ancestor) in keep.items():
        b = bones[child]
        b.parent = bones.get(old_parent) or (bones.get(ancestor) if ancestor else None)
        b.use_connect = False


def _chain_names(existing, prefix, group, counters, n):
    k = counters.get(group, 0)
    while True:
        k += 1
        names = [f"{prefix}_{group}{k:02d}_{j}" for j in range(n)]
        if not any(nm in existing for nm in names):
            counters[group] = k
            return names


def _weigh(obj, arm, parent_name, pairs, skipped, root_blend, drop):
    """pairs = [(毛束, 骨の名前の一覧, 骨の長さの一覧)]。skipped = 毛束にならなかった島 (親の骨に 1)。
    drop = 前の髪の骨のグループ (丸ごと消してから書く)。戻り値 = モディファイア / 親子でしたことの説明"""
    if not parent_name:
        root_blend = 0.0
    assignments = {}
    for strand, names, lengths in pairs:
        for v, ws in hair_weights.strand_weights(strand, lengths, root_blend).items():
            assignments[v] = [(parent_name if b == hair_weights.PARENT else names[b], w) for b, w in ws]
    if parent_name:
        for verts in skipped:
            for v in verts:
                assignments[v] = [(parent_name, 1.0)]
    deform = {b.name for b in arm.data.bones if b.use_deform} | set(drop)
    hair_weights.apply(obj, deform, assignments, drop_groups=drop)
    return hair_weights.ensure_deform(obj, arm)


def generate(context, obj, params):
    """1 つのメッシュ / カーブの髪のボーンを作る (作り直す)。重みも (params["weights"]、メッシュだけ)。
    戻り値 = dict (armature, strands, bones, skipped, removed, notes)"""
    if obj.type not in HAIR_TYPES:
        raise HairError(f"{obj.name} is not a mesh or a curve")
    s = obj.tsumugi_hair
    for k in PARAMS:
        setattr(s, k, params[k])
    ident = hair_id(obj)
    notes = []
    with _object_mode(context):
        if obj.type == "MESH" and len(obj.data.vertices) == 0:
            raise HairError(f"{obj.name} has no vertices")
        center = root_center(context, obj)
        arm = s.armature
        if arm is None:
            arm = _new_armature(context, obj, center)
            s.armature = arm
            s.parent_bone = NEW_ROOT_BONE
        if s.parent_bone and s.parent_bone not in arm.data.bones:
            raise HairError(f"No bone '{s.parent_bone}' in {arm.name}")
        chains, skipped, c = _chains(obj, arm, center, params)
        prefix = hair_build_prefix(params["prefix"])
        made, pairs = 0, []
        with _edit_armature(context, arm) as bones:
            keep, removed = _remove_old(bones, ident)
            parent = bones.get(s.parent_bone) if s.parent_bone else None
            existing = {b.name for b in bones}
            counters = {}
            for group, _, points, strand in chains:
                names = _chain_names(existing, prefix, group, counters, len(points) - 1)
                prev = parent
                for j, nm in enumerate(names):
                    b = bones.new(nm)
                    b.head, b.tail = points[j], points[j + 1]
                    b.align_roll((points[j] + points[j + 1]) * 0.5 - c)   # Z 軸を頭の中心から外へ
                    b.parent = prev
                    b.use_connect = j > 0
                    b.use_deform = True
                    b[TAG] = ident
                    existing.add(nm)
                    prev = b
                    made += 1
                pairs.append((strand, names, [(points[j + 1] - points[j]).length for j in range(len(names))]))
            _reattach(bones, keep)
        if params["weights"] and obj.type == "MESH":
            notes = _weigh(obj, arm, s.parent_bone, pairs, skipped, params["root_blend"], removed)
    return {"armature": arm, "strands": len(chains), "bones": made, "skipped": len(skipped), "removed": len(removed),
            "notes": notes}


def reweight(context, obj):
    """骨はそのままで重みだけを付け直す (骨を手で動かした後など)。毛束を見つけ直し、根元が一番近い鎖に合わせる。
    戻り値 = dict (strands, unmatched, skipped, notes)"""
    s = obj.tsumugi_hair
    arm = s.armature
    if obj.type != "MESH" or arm is None or not s.hair_id:
        raise HairError(f"{obj.name} has no hair bones (Generate first)")
    with _object_mode(context):
        chains = bone_chains(arm, s.hair_id)
        if not chains:
            raise HairError(f"{obj.name} has no hair bones in {arm.name} (Generate first)")
        center = root_center(context, obj)
        strands, skipped = hair_build.find_strands(obj, center, s.merge_distance, s.root_tolerance, s.min_length,
                                                   s.root_reference)
        mw = arm.matrix_world
        heads = [mw @ ch[0].head_local for ch in chains]
        candidates = sorted(((strand.points[0] - h).length, si, ci)
                            for si, strand in enumerate(strands) for ci, h in enumerate(heads))
        used_s, used_c, pairs = set(), set(), []
        for _, si, ci in candidates:
            if si in used_s or ci in used_c:
                continue
            used_s.add(si)
            used_c.add(ci)
            ch = chains[ci]
            pairs.append((strands[si], [b.name for b in ch], [b.length for b in ch]))
        unmatched = [strands[i].verts for i in range(len(strands)) if i not in used_s]
        drop = [b.name for ch in chains for b in ch]
        notes = _weigh(obj, arm, s.parent_bone, pairs, skipped + unmatched, s.root_blend, drop)
    return {"strands": len(pairs), "unmatched": len(unmatched), "skipped": len(skipped), "notes": notes}


def remove(context, obj):
    """このメッシュの髪の骨と、その重みを消す (手で足した子の骨は残った先祖へ)。根元に混ぜた親の骨の重みも外す
    (短くて毛束にならなかった塊の親の骨の重みは残す)。戻り値 = 消した骨の数"""
    s = obj.tsumugi_hair
    arm = s.armature
    if arm is None or not s.hair_id or not hair_bones(arm, s.hair_id):
        raise HairError(f"{obj.name} has no hair bones")
    with _object_mode(context):
        names = {b.name for b in hair_bones(arm, s.hair_id)}
        verts = set(hair_weights.hair_vertices(obj, names)) if obj.type == "MESH" else set()
        if obj.type == "MESH" and len(obj.data.vertices) > 0:
            # 根元は親の骨だけの頂点もある (髪の骨の重みが無い) ので、毛束を見つけ直してその頂点も
            strands, _ = hair_build.find_strands(obj, root_center(context, obj), s.merge_distance, s.root_tolerance, s.min_length,
                                                 s.root_reference)
            for st in strands:
                verts.update(st.verts)
        verts = sorted(verts)
        with _edit_armature(context, arm) as bones:
            keep, removed = _remove_old(bones, s.hair_id)
            _reattach(bones, keep)
        for name in removed:
            g = obj.vertex_groups.get(name)
            if g is not None:
                obj.vertex_groups.remove(g)
        g = obj.vertex_groups.get(s.parent_bone) if s.parent_bone else None
        if g is not None and verts:
            g.remove(verts)   # 根元に混ぜた親の骨の重み
    return len(removed)


def hair_build_prefix(prefix):
    p = "".join(ch if ch.isalnum() or ch in "_-" else "_" for ch in (prefix or "").strip())
    return p or "Hair"


# ---------------------------------------------------------------------
# operator
# ---------------------------------------------------------------------

def _selected_hair(context, types=HAIR_TYPES):
    vl = context.view_layer
    found = [o for o in vl.objects if o.type in types and o.select_get()]
    active = vl.objects.active
    if active is not None and active.type in types and active not in found:
        found.insert(0, active)
    return found


class TSUMUGI_OT_hair_generate(bpy.types.Operator):
    """Make a chain of bones for every strand of the selected hair meshes / curves (again: the bones made before are replaced)"""
    bl_idname = "tsumugi.hair_generate"
    bl_label = "Generate Hair Bones"
    bl_options = {"REGISTER", "UNDO"}
    __annotations__ = properties.hair_param_props()

    @classmethod
    def poll(cls, context):
        o = context.view_layer.objects.active
        return o is not None and o.type in HAIR_TYPES

    def execute(self, context):
        meshes = _selected_hair(context)
        if not meshes:
            self.report({"ERROR"}, "Select a hair mesh or curve")
            return {"CANCELLED"}
        settings = (context.view_layer.objects.active or meshes[0]).tsumugi_hair
        for k in PARAMS:   # 指定されていない値はメッシュの設定から (F9 で変えた後はその値)
            if not self.properties.is_property_set(k):
                setattr(self, k, getattr(settings, k))
        params = {k: getattr(self, k) for k in PARAMS}
        total = {"strands": 0, "bones": 0, "skipped": 0}
        notes = []
        try:
            for o in meshes:
                r = generate(context, o, params)
                for k in total:
                    total[k] += r[k]
                notes += [f"{o.name}: {n}" for n in r["notes"]]
        except HairError as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        msg = f"Hair bones: {total['strands']} strands, {total['bones']} bones"
        if total["skipped"]:
            msg += f" ({total['skipped']} short pieces skipped)"
        if notes:
            msg += "; " + "; ".join(notes)
        self.report({"INFO"}, msg)
        return {"FINISHED"}

    def draw(self, context):
        layout = self.layout
        layout.use_property_split = True
        layout.prop(self, "bone_mode")
        if self.bone_mode == "COUNT":
            layout.prop(self, "bone_count")
        else:
            layout.prop(self, "bone_length")
            row = layout.row(align=True)
            row.prop(self, "min_bones")
            row.prop(self, "max_bones")
        layout.prop(self, "min_length")
        layout.prop(self, "merge_distance")
        layout.prop(self, "root_tolerance")
        layout.prop(self, "weights")
        sub = layout.row()
        sub.enabled = self.weights
        sub.prop(self, "root_blend")
        layout.prop(self, "prefix")


class _HairMeshOp:
    bl_options = {"REGISTER", "UNDO"}
    types = {"MESH"}

    @classmethod
    def poll(cls, context):
        o = context.view_layer.objects.active
        return o is not None and o.type in cls.types and o.tsumugi_hair.armature is not None and bool(o.tsumugi_hair.hair_id)


class TSUMUGI_OT_hair_reweight(_HairMeshOp, bpy.types.Operator):
    """Give the hair vertices weights again for the hair bones as they are now (after moving bones by hand)"""
    bl_idname = "tsumugi.hair_reweight"
    bl_label = "Reweight"

    def execute(self, context):
        total = {"strands": 0, "unmatched": 0}
        try:
            for o in _selected_hair(context, {"MESH"}):
                r = reweight(context, o)
                for k in total:
                    total[k] += r[k]
        except HairError as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        msg = f"Reweighted {total['strands']} strands"
        if total["unmatched"]:
            msg += f" ({total['unmatched']} strands without a chain follow the parent bone; Generate again)"
            self.report({"WARNING"}, msg)
        else:
            self.report({"INFO"}, msg)
        return {"FINISHED"}


class TSUMUGI_OT_hair_remove(_HairMeshOp, bpy.types.Operator):
    """Remove the hair bones made from the selected meshes and their weights"""
    bl_idname = "tsumugi.hair_remove"
    bl_label = "Remove Hair Bones"
    types = HAIR_TYPES

    def execute(self, context):
        n = 0
        try:
            for o in _selected_hair(context):
                n += remove(context, o)
        except HairError as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        self.report({"INFO"}, f"Removed {n} hair bones")
        return {"FINISHED"}


# ---------------------------------------------------------------------
# HB3 : 面の印 (Edit モード)。髪全体が 1 つにつながったメッシュで、毛束にする面を選んで印を付ける
# ---------------------------------------------------------------------

def _strand_layer(bm, create):
    layer = bm.faces.layers.int.get(hair_build.STRAND_ATTR)
    if layer is None and create:
        layer = bm.faces.layers.int.new(hair_build.STRAND_ATTR)
    return layer


class _EditMeshOp:
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        o = context.active_object
        return o is not None and o.type == "MESH" and o.mode == "EDIT"


class TSUMUGI_OT_hair_mark_strand(_EditMeshOp, bpy.types.Operator):
    """Make the selected faces one strand (with marks, only marked faces get bones; the rest follows the parent bone)"""
    bl_idname = "tsumugi.hair_mark_strand"
    bl_label = "Mark Strand"

    def execute(self, context):
        import bmesh
        obj = context.active_object
        bm = bmesh.from_edit_mesh(obj.data)
        faces = [f for f in bm.faces if f.select]
        if not faces:
            self.report({"ERROR"}, "Select the faces of one strand")
            return {"CANCELLED"}
        layer = _strand_layer(bm, True)
        mark = max((f[layer] for f in bm.faces), default=0) + 1
        for f in faces:
            f[layer] = mark
        bmesh.update_edit_mesh(obj.data, loop_triangles=False, destructive=False)
        self.report({"INFO"}, f"Strand {mark}: {len(faces)} faces")
        return {"FINISHED"}


class TSUMUGI_OT_hair_clear_strand(_EditMeshOp, bpy.types.Operator):
    """Remove the strand mark from the selected faces (no faces selected: from every face)"""
    bl_idname = "tsumugi.hair_clear_strand"
    bl_label = "Clear Mark"

    def execute(self, context):
        import bmesh
        obj = context.active_object
        bm = bmesh.from_edit_mesh(obj.data)
        layer = _strand_layer(bm, False)
        if layer is None:
            return {"FINISHED"}
        faces = [f for f in bm.faces if f.select] or list(bm.faces)
        for f in faces:
            f[layer] = 0
        bmesh.update_edit_mesh(obj.data, loop_triangles=False, destructive=False)
        self.report({"INFO"}, f"Cleared {len(faces)} faces")
        return {"FINISHED"}


class TSUMUGI_OT_hair_select_unmarked(_EditMeshOp, bpy.types.Operator):
    """Select the faces that are not part of a strand yet"""
    bl_idname = "tsumugi.hair_select_unmarked"
    bl_label = "Select Unmarked"

    def execute(self, context):
        import bmesh
        obj = context.active_object
        bm = bmesh.from_edit_mesh(obj.data)
        layer = _strand_layer(bm, False)
        for f in bm.faces:   # 先に全部を外す (外す時に隣の面と共有の頂点も外れるので、選ぶのは後)
            f.select_set(False)
        n = 0
        for f in bm.faces:
            if layer is None or f[layer] == 0:
                f.select_set(True)
                n += 1
        bm.select_flush_mode()
        bmesh.update_edit_mesh(obj.data, loop_triangles=False, destructive=False)
        self.report({"INFO"}, f"{n} unmarked faces")
        return {"FINISHED"}


def marked_strands(obj):
    """印の番号の数 (Object モードの時。Edit モードでは最後に Object モードにした時の物)"""
    if obj.type != "MESH":
        return 0
    marks = hair_build.strand_marks(obj.data)
    return len({m for m in marks if m}) if marks else 0


classes = (TSUMUGI_OT_hair_generate, TSUMUGI_OT_hair_reweight, TSUMUGI_OT_hair_remove,
           TSUMUGI_OT_hair_mark_strand, TSUMUGI_OT_hair_clear_strand, TSUMUGI_OT_hair_select_unmarked)


def register():
    for c in classes:
        bpy.utils.register_class(c)


def unregister():
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
