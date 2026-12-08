# ==========================================================================
# アーマチュアに付ける設定 (BA1)。キャラクター 1 体 = アーマチュア 1 つ = 書き出しの単位
#   .blend に保存される
#   BA2 : クリップの一覧 (clips)。1 クリップ = 1 ファイル <Base>_<Clip>.anm.fbx (エンジンは 1 ファイルの最初の 1 本しか読まない)
#         同じアクションから範囲を変えて何本も作れる (長いアクションから Idle / Walk を切り出す)
#   BA4 : チェックの結果 (check_results)。Check のボタン / 書き出しの時に作り直す (毎回の描画では数えない。頂点の多いメッシュで重いため)
# ==========================================================================
import bpy
from bpy.props import BoolProperty, CollectionProperty, FloatProperty, IntProperty, PointerProperty, StringProperty


def _clip_range_update(self, context):
    # 終わりが始まりより前にならないように
    if self.frame_end <= self.frame_start:
        self.frame_end = self.frame_start + 1


class TSUMUGI_Clip(bpy.types.PropertyGroup):
    # name (PropertyGroup の名前) = クリップ名。空ならアクションの名前
    action: PointerProperty(
        name="Action",
        description="Action to bake into this clip",
        type=bpy.types.Action,
    )
    export: BoolProperty(
        name="Export",
        description="Write this clip with Export All",
        default=True,
    )
    use_custom_range: BoolProperty(
        name="Custom Range",
        description="Use only part of the action (otherwise the action's whole frame range)",
        default=False,
    )
    frame_start: IntProperty(name="Start", default=1, update=_clip_range_update)
    frame_end: IntProperty(name="End", default=250, update=_clip_range_update)


class TSUMUGI_CheckItem(bpy.types.PropertyGroup):
    level: StringProperty()   # ERROR / WARNING
    text: StringProperty()
    fix: StringProperty()     # export_ops.FIX_* ("" = 自分で直す)


class TSUMUGI_AssetSet(bpy.types.PropertyGroup):
    base_name: StringProperty(
        name="Base Name",
        description="File name without extension (empty = the armature's name). Writes <Base>.mod.fbx / <Base>.skl.fbx / <Base>_<Clip>.anm.fbx",
        default="",
    )
    export_dir: StringProperty(
        name="Folder",
        description="Folder to write to (for example <Project>/Assets/Models/Hero). '//' = next to the .blend",
        default="//",
        subtype="DIR_PATH",
    )
    deform_only: BoolProperty(
        name="Deform Bones Only",
        description="Leave out bones that do not deform the mesh (IK / control bones). The animation is baked, so their effect stays",
        default=True,
    )
    clip_name: StringProperty(
        name="Clip Name",
        description="When the clip list is empty: name of the animation file part <Base>_<Clip>.anm.fbx for the current action (empty = the action's name)",
        default="",
    )
    simplify: FloatProperty(
        name="Simplify",
        description="Remove keys that are close to a straight line (0 = keep every frame; the engine samples every frame anyway)",
        default=0.0, min=0.0, max=10.0,
    )
    # BA2
    clips: CollectionProperty(type=TSUMUGI_Clip)
    clip_index: IntProperty(name="Active Clip", default=0)
    # BA4
    check_results: CollectionProperty(type=TSUMUGI_CheckItem)
    checked: BoolProperty(default=False)   # 一度でもチェックしたか (「問題なし」と「まだ見ていない」を分ける)


classes = (TSUMUGI_Clip, TSUMUGI_CheckItem, TSUMUGI_AssetSet)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.Object.tsumugi = PointerProperty(type=TSUMUGI_AssetSet)


def unregister():
    del bpy.types.Object.tsumugi
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
