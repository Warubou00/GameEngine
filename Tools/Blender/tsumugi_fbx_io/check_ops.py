# ==========================================================================
# チェックと直すボタン (BA4)
#   Check : 書き出す前の確認 (export_ops.check_items) をまとめてして、結果をアーマチュアに残す (画面はそれを出すだけ)
#           mod / skl はいつも、anm はクリップか今のアクションがある時だけ見る
#   直す : 部品の名前の # → _ / 1 頂点の骨の重みを 4 本までにして足して 1 に (Blender の Limit Total + Normalize All と同じ)
#          HB2 : 髪の骨に重みが無いメッシュを Reweight
#          TX  : 見つからない画像を名前で探す (Find Textures) / Blender の中にしか無い画像を .blend に入れる (Pack)
#          どちらも元に戻せる (UNDO)。直した後はもう一度チェックする
#   書き出しの operator も、書く前の確認の結果をここに残す (エラーで止まった時に画面で見られる)
# ==========================================================================
import bpy

import os

from . import export_ops, hair_ops, texture_io


def check_kinds(arm):
    kinds = {"MODEL", "SKELETON"}
    if len(arm.tsumugi.clips) > 0 or export_ops.current_action(arm) is not None:
        kinds.add("ANIMATION")
    return kinds


def store(arm, items):
    results = arm.tsumugi.check_results
    results.clear()
    for level, text, fix in items:
        r = results.add()
        r.level, r.text, r.fix = level, text, fix
    arm.tsumugi.checked = True


def run_check(context, arm):
    items = export_ops.check_items(arm, check_kinds(arm), context.view_layer)
    store(arm, items)
    return items


# ---------------------------------------------------------------------
# 直す (戻り値 = 直した数)
# ---------------------------------------------------------------------

def fix_part_names(context, arm):
    meshes, _ = export_ops.collect_meshes(arm, context.view_layer)
    n = 0
    for o in meshes:
        if "#" in o.name:
            o.name = o.name.replace("#", "_")
            n += 1
    return n


def fix_influences(context, arm):
    """骨の重みが 5 本以上の頂点があるメッシュ : 変形する骨のグループを重い 4 本に絞り、足して 1 にする"""
    meshes, _ = export_ops.collect_meshes(arm, context.view_layer)
    deform = {b.name for b in arm.data.bones if b.use_deform}
    prev_active = context.view_layer.objects.active
    if prev_active is not None and prev_active.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    n = 0
    for o in meshes:
        if o.type != "MESH" or not export_ops._count_over_influences(o, deform):
            continue
        with context.temp_override(object=o, active_object=o, selected_objects=[o], selected_editable_objects=[o]):
            bpy.ops.object.vertex_group_limit_total(group_select_mode="BONE_DEFORM", limit=export_ops.MAX_INFLUENCES)
            bpy.ops.object.vertex_group_normalize_all(group_select_mode="BONE_DEFORM", lock_active=False)
        n += 1
    return n


def fix_hair_weights(context, arm):
    """HB2 : 髪の骨に重みが無いメッシュを Reweight (モディファイアと親子も付ける)"""
    meshes, _ = export_ops.collect_meshes(arm, context.view_layer)
    n = 0
    for o, _ in export_ops.hair_without_weights(arm, meshes):
        hair_ops.reweight(context, o)
        n += 1
    return n


def texture_search_roots(arm):
    """TX : 画像を名前で探すフォルダ (書き出し先の <Base>_Textures / <Base>_Materials / 書き出し先 / .blend の隣)"""
    roots = []
    try:
        folder = export_ops.export_dir(arm)
        base = export_ops.base_name(arm)
        roots += [os.path.join(folder, base + texture_io.TEXTURE_FOLDER_SUFFIX),
                  os.path.join(folder, base + texture_io.MATERIAL_FOLDER_SUFFIX), folder]
    except export_ops.ExportError:
        pass
    if bpy.data.filepath:
        roots.append(os.path.dirname(bpy.data.filepath))
    return roots


def fix_find_textures(context, arm):
    """TX : ファイルが無い / 読めない画像を名前で探して付け直す"""
    meshes, _ = export_ops.collect_meshes(arm, context.view_layer)
    return texture_io.fix_find(meshes, texture_search_roots(arm))


def fix_pack_textures(context, arm):
    """TX : Blender の中にしか無い画像を .blend に入れる"""
    meshes, _ = export_ops.collect_meshes(arm, context.view_layer)
    return texture_io.fix_pack(meshes)


FIXERS = {export_ops.FIX_PART_NAME: fix_part_names, export_ops.FIX_INFLUENCES: fix_influences,
          export_ops.FIX_HAIR_WEIGHTS: fix_hair_weights,
          texture_io.FIX_FIND: fix_find_textures, texture_io.FIX_PACK: fix_pack_textures}
FIX_LABELS = {export_ops.FIX_PART_NAME: "Replace # with _", export_ops.FIX_INFLUENCES: "Limit to 4 and normalize",
              export_ops.FIX_HAIR_WEIGHTS: "Reweight the hair",
              texture_io.FIX_FIND: "Find Textures", texture_io.FIX_PACK: "Pack into .blend"}


# ---------------------------------------------------------------------
# operator
# ---------------------------------------------------------------------

class TSUMUGI_OT_check(bpy.types.Operator):
    """Check the armature, its meshes and its clips before exporting (the results stay in the panel)"""
    bl_idname = "tsumugi.check"
    bl_label = "Check"
    bl_options = {"REGISTER"}

    @classmethod
    def poll(cls, context):
        return export_ops.find_armature(context.active_object) is not None

    def execute(self, context):
        items = run_check(context, export_ops.find_armature(context.active_object))
        errors = sum(1 for level, _, _ in items if level == "ERROR")
        warnings = sum(1 for level, _, _ in items if level == "WARNING")
        self.report({"INFO"}, f"Check: {errors} errors, {warnings} warnings")
        return {"FINISHED"}


class TSUMUGI_OT_fix(bpy.types.Operator):
    """Fix this problem (can be undone)"""
    bl_idname = "tsumugi.fix"
    bl_label = "Fix"
    bl_options = {"REGISTER", "UNDO"}
    fix: bpy.props.StringProperty()

    @classmethod
    def poll(cls, context):
        return export_ops.find_armature(context.active_object) is not None

    def execute(self, context):
        fixer = FIXERS.get(self.fix)
        if fixer is None:
            self.report({"ERROR"}, f"Unknown fix: {self.fix}")
            return {"CANCELLED"}
        arm = export_ops.find_armature(context.active_object)
        n = fixer(context, arm)
        run_check(context, arm)
        self.report({"INFO"}, f"{FIX_LABELS[self.fix]}: {n} fixed")
        return {"FINISHED"}


classes = (TSUMUGI_OT_check, TSUMUGI_OT_fix)


def register():
    for c in classes:
        bpy.utils.register_class(c)


def unregister():
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
