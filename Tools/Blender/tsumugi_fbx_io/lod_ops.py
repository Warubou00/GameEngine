# ==========================================================================
# Mesh LOD (ST2 / 1.5.0) : エンジンのメッシュの LOD (Name_LOD0 / Name_LOD1 / ...) を作る / 確かめる
#   エンジンは FBX のノードの名前の終わりで LOD を見つける :
#     xxx.mod.fbx#Rock で Rock_LOD0 を本体として読み、Rock_LOD1 / Rock_LOD2 ... (番号が続く所まで) を遠くで使う
#   Make LODs : 選んだメッシュ (Rock) を Rock_LOD0 に変え、複製を Decimate (Collapse) で減らして Rock_LOD1 ... を作る
#               割合は LOD0 からの三角形の割合 (既定 LOD1 = 25% / LOD2 = 8%)。もう一度押すと作り直す
#               LOD は LOD0 と同じ親 / 位置 / マテリアル (エンジンはマテリアルの名前で並べ直す)
#   Check LODs : 番号の抜け / LOD0 が無い / LOD0 に無いマテリアル / 位置が LOD0 と違う / 三角形が減っていない
#   アーマチュアの書き出しのチェック (check_items) にも同じ確認が入る
# ==========================================================================
import re

import bmesh
import bpy
from bpy.props import BoolProperty, CollectionProperty, FloatVectorProperty, IntProperty, PointerProperty, StringProperty

MAX_LEVELS = 4                  # ここで作る LOD (LOD1〜LOD4)。エンジンは LOD7 まで読む
SKIRT_ATTR = "tsumugi_skirt"    # ST4 : ステージのブロックの境目の帯の面 (面の INT 属性 = 1)。LOD を作る時は写さない
_LOD = re.compile(r"^(.+)_LOD(\d+)$", re.IGNORECASE)


def split(name):
    """名前 → (LOD の無い名前, 番号)。_LODn で終わらなければ (名前, -1)"""
    m = _LOD.match(name)
    if not m or int(m.group(2)) >= 8:
        return name, -1
    return m.group(1), int(m.group(2))


def lod_name(base, level):
    return f"{base}_LOD{level}"


def triangle_count(obj):
    mesh = obj.data
    mesh.calc_loop_triangles()
    return len(mesh.loop_triangles)


def remove_skirt_faces(bm):
    """ST4 : bmesh から帯の面 (tsumugi_skirt = 1) と、それで浮いた頂点を消す。戻り値 = 消した面の数"""
    layer = bm.faces.layers.int.get(SKIRT_ATTR)
    if layer is None:
        return 0
    faces = [f for f in bm.faces if f[layer] != 0]
    if faces:
        bmesh.ops.delete(bm, geom=faces, context="FACES")
    return len(faces)


def materials_of(obj):
    return {s.material.name for s in obj.material_slots if s.material is not None}


# ---------------------------------------------------------------------
# 作る
# ---------------------------------------------------------------------

def make_lods(context, obj, ratios, hide):
    """obj (LOD の無い名前か _LOD0) から LOD1〜 を作る。戻り値 = 作った物"""
    base, level = split(obj.name)
    if level > 0:
        raise ValueError(f"'{obj.name}' is already a lower LOD (select the LOD0 mesh)")
    if level < 0:
        obj.name = lod_name(base, 0)
    made = []
    for k, ratio in enumerate(ratios, start=1):
        name = lod_name(base, k)
        old = bpy.data.objects.get(name)
        if old is not None:   # 作り直す
            data = old.data
            bpy.data.objects.remove(old, do_unlink=True)
            if data is not None and data.users == 0:
                bpy.data.meshes.remove(data)
        lod = obj.copy()
        lod.data = obj.data.copy()
        lod.name = name
        lod.data.name = name
        lod.modifiers.clear()
        bm = bmesh.new()   # ST4 : LOD0 の帯は写さない (LOD ごとに Add Skirts で付け直す)
        bm.from_mesh(lod.data)
        if remove_skirt_faces(bm):
            bm.to_mesh(lod.data)
        bm.free()
        for c in obj.users_collection:
            c.objects.link(lod)
        lod.parent = obj.parent
        lod.matrix_world = obj.matrix_world.copy()
        mod = lod.modifiers.new("LOD", "DECIMATE")
        mod.decimate_type = "COLLAPSE"
        mod.ratio = max(0.001, min(1.0, ratio))
        mod.use_collapse_triangulate = True
        depsgraph = context.evaluated_depsgraph_get()
        evaluated = lod.evaluated_get(depsgraph)
        mesh = bpy.data.meshes.new_from_object(evaluated)
        old_mesh = lod.data
        lod.modifiers.clear()
        lod.data = mesh
        mesh.name = name
        if old_mesh.users == 0:
            bpy.data.meshes.remove(old_mesh)
        if hide:
            lod.hide_set(True)
        made.append(lod)
    return made


# ---------------------------------------------------------------------
# 確かめる (戻り値 = [(ERROR / WARNING, 文, 直し方)])
# ---------------------------------------------------------------------

def check_items(objects):
    items = []
    groups = {}
    for o in objects:
        if o.type != "MESH":
            continue
        base, level = split(o.name)
        if level >= 0:
            groups.setdefault(base, {})[level] = o
    for base, levels in sorted(groups.items()):
        if 0 not in levels:
            items.append(("ERROR", f"'{base}' : LOD{min(levels)} without {lod_name(base, 0)} (the engine needs LOD0)", ""))
            continue
        lod0 = levels[0]
        k = 1
        while k in levels:
            k += 1
        missing = sorted(l for l in levels if l > k)
        if missing:
            items.append(("WARNING", f"'{base}' : LOD{k} is missing, so LOD{', LOD'.join(map(str, missing))} are not used", ""))
        names0 = materials_of(lod0)
        tris0 = triangle_count(lod0)
        previous = tris0
        for level in range(1, k):   # 続いている所だけ (抜けの後ろはエンジンが使わない)
            o = levels[level]
            extra = materials_of(o) - names0
            if extra:
                items.append(("WARNING", f"'{o.name}' : material {', '.join(sorted(extra))} is not on LOD0 (not drawn)", ""))
            if (o.matrix_world.translation - lod0.matrix_world.translation).length > 1e-4 or \
               max(abs(a - b) for ra, rb in zip(o.matrix_world, lod0.matrix_world) for a, b in zip(ra, rb)) > 1e-4:
                items.append(("WARNING", f"'{o.name}' : the position / rotation / scale differs from LOD0 (the engine draws it in LOD0's place)", ""))
            if o.parent is not lod0.parent:
                items.append(("WARNING", f"'{o.name}' : the parent differs from LOD0", ""))
            tris = triangle_count(o)
            if tris >= previous:
                items.append(("WARNING", f"'{o.name}' : {tris:,} triangles, not fewer than the previous LOD ({previous:,})", ""))
            previous = tris
    return items


# ---------------------------------------------------------------------
# 設定 / operator / パネル
# ---------------------------------------------------------------------

class TSUMUGI_LodResult(bpy.types.PropertyGroup):
    level: StringProperty()
    text: StringProperty()


class TSUMUGI_LodSettings(bpy.types.PropertyGroup):
    levels: IntProperty(name="LODs", description="How many lower LODs to make (LOD1 ...)", default=2, min=1, max=MAX_LEVELS)
    ratios: FloatVectorProperty(
        name="Ratio", description="Triangles of each LOD compared with LOD0 (LOD1, LOD2, ...)",
        size=MAX_LEVELS, default=(0.25, 0.08, 0.03, 0.01), min=0.001, max=1.0, subtype="NONE")
    hide: BoolProperty(name="Hide Lower LODs", description="Hide the made LODs in the viewport (hidden objects are left out of Export Selected)", default=False)
    results: CollectionProperty(type=TSUMUGI_LodResult)
    checked: BoolProperty(default=False)


def _selected_meshes(context):
    return [o for o in context.selected_objects if o.type == "MESH"]


def _store(context, items):
    s = context.scene.tsumugi_lod
    s.results.clear()
    for level, text, _ in items:
        r = s.results.add()
        r.level, r.text = level, text
    s.checked = True


class TSUMUGI_OT_make_lods(bpy.types.Operator):
    """Make Name_LOD1, Name_LOD2 ... from the selected meshes (renames them to Name_LOD0). Run again to remake"""
    bl_idname = "tsumugi.make_lods"
    bl_label = "Make LODs"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return context.mode == "OBJECT" and any(o.type == "MESH" for o in context.selected_objects)

    def execute(self, context):
        s = context.scene.tsumugi_lod
        ratios = [s.ratios[k] for k in range(s.levels)]
        made = 0
        for o in _selected_meshes(context):
            if split(o.name)[1] > 0:
                continue   # LOD1 以降は飛ばす
            try:
                made += len(make_lods(context, o, ratios, s.hide))
            except ValueError as e:
                self.report({"WARNING"}, str(e))
        bases = {split(o.name)[0] for o in _selected_meshes(context)}
        _store(context, check_items([o for o in context.scene.objects if split(o.name)[0] in bases]))
        self.report({"INFO"}, f"Made {made} LOD meshes")
        return {"FINISHED"}


class TSUMUGI_OT_check_lods(bpy.types.Operator):
    """Check the LOD meshes (Name_LODn) of the scene"""
    bl_idname = "tsumugi.check_lods"
    bl_label = "Check LODs"

    def execute(self, context):
        items = check_items(context.scene.objects)
        _store(context, items)
        groups = {split(o.name)[0] for o in context.scene.objects if o.type == "MESH" and split(o.name)[1] >= 0}
        self.report({"WARNING"} if items else {"INFO"}, f"{len(groups)} LOD groups, {len(items)} problems")
        return {"FINISHED"}


class TSUMUGI_PT_lod(bpy.types.Panel):
    bl_label = "Mesh LOD"
    bl_idname = "TSUMUGI_PT_lod"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Tsumugi"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        layout = self.layout
        s = context.scene.tsumugi_lod
        layout.prop(s, "levels")
        col = layout.column(align=True)
        for k in range(s.levels):
            col.prop(s, "ratios", index=k, text=f"LOD{k + 1}")
        layout.prop(s, "hide")
        layout.operator("tsumugi.make_lods", icon="MOD_DECIM")
        layout.operator("tsumugi.check_lods", icon="VIEWZOOM")
        if s.checked:
            box = layout.box()
            if len(s.results) == 0:
                box.label(text="No problems", icon="CHECKMARK")
            for r in s.results:
                box.label(text=r.text, icon="ERROR" if r.level == "ERROR" else "INFO")


classes = (TSUMUGI_LodResult, TSUMUGI_LodSettings, TSUMUGI_OT_make_lods, TSUMUGI_OT_check_lods, TSUMUGI_PT_lod)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.Scene.tsumugi_lod = PointerProperty(type=TSUMUGI_LodSettings)


def unregister():
    del bpy.types.Scene.tsumugi_lod
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
