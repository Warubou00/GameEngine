# ==========================================================================
# アーマチュアに付ける設定 (BA1)。キャラクター 1 体 = アーマチュア 1 つ = 書き出しの単位
#   .blend に保存される
#   BA2 : クリップの一覧 (clips)。1 クリップ = 1 ファイル <Base>_<Clip>.anm.fbx (エンジンは 1 ファイルの最初の 1 本しか読まない)
#         同じアクションから範囲を変えて何本も作れる (長いアクションから Idle / Walk を切り出す)
#   BA4 : チェックの結果 (check_results)。Check のボタン / 書き出しの時に作り直す (毎回の描画では数えない。頂点の多いメッシュで重いため)
# ==========================================================================
import bpy
from bpy.props import BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, PointerProperty, StringProperty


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
    texture_mode: EnumProperty(
        name="Textures",
        description="How the model's textures go with the .mod.fbx",
        items=(
            ("COPY", "Copy to <Base>_Textures", "Write the images into the folder <Base>_Textures next to the .mod.fbx "
                                               "and point the FBX at them with relative paths (images made or packed in Blender are written too)"),
            ("EMBED", "Embed in FBX", "Put the images inside the .mod.fbx (bigger file; the engine copies them next to the materials)"),
        ),
        default="COPY",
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


# ---------------------------------------------------------------------
# HB1 / HB2 (重み) : 髪のボーン。髪のメッシュに付ける設定 (Object.tsumugi_hair)。数の設定は Generate の F9 (最後の操作) とも同じ
# ---------------------------------------------------------------------

def hair_param_props():
    """髪のメッシュの設定と Generate の operator の両方に入れる値 (名前 → プロパティ)"""
    return {
        "bone_mode": EnumProperty(
            name="Bones",
            description="How many bones each strand gets",
            items=(("COUNT", "Count", "The same number of bones for every strand"),
                   ("LENGTH", "Length", "Bones of about this length (longer strands get more bones)")),
            default="COUNT"),
        "bone_count": IntProperty(name="Count", description="Bones per strand", default=4, min=1, max=64),
        "bone_length": FloatProperty(name="Bone Length", description="Length of one bone (Length mode)",
                                     default=0.05, min=0.001, soft_max=1.0, subtype="DISTANCE", unit="LENGTH"),
        "min_bones": IntProperty(name="Min", description="Fewest bones per strand (Length mode)", default=1, min=1, max=64),
        "max_bones": IntProperty(name="Max", description="Most bones per strand (Length mode)", default=16, min=1, max=64),
        "min_length": FloatProperty(name="Min Strand Length", description="Skip pieces shorter than this (small parts of the hair)",
                                    default=0.01, min=0.0, soft_max=0.5, subtype="DISTANCE", unit="LENGTH"),
        "merge_distance": FloatProperty(name="Merge Distance",
                                        description="Pieces closer than this become one strand (0 = every separate piece is a strand)",
                                        default=0.0, min=0.0, soft_max=0.05, subtype="DISTANCE", unit="LENGTH"),
        "root_tolerance": FloatProperty(name="Root Tolerance",
                                        description="Vertices this close to the root end (part of the strand's length) make the root of the chain",
                                        default=0.05, min=0.0, max=0.5, subtype="FACTOR"),
        "weights": BoolProperty(name="Weights", description="Also give the hair vertices weights for their own strand's bones (replaces their bone weights)",
                                default=True),
        "root_blend": FloatProperty(name="Root Blend",
                                    description="How much the parent bone holds the root (1 = the root stays on the head; fades out by the middle of the first bone)",
                                    default=1.0, min=0.0, max=1.0, subtype="FACTOR"),
        "prefix": StringProperty(name="Prefix", description="Bone names: <Prefix>_<F/B/L/R><number>_<index>", default="Hair"),
    }


def _is_armature(self, obj):
    return obj.type == "ARMATURE"


class TSUMUGI_HairSettings(bpy.types.PropertyGroup):
    __annotations__ = {
        "armature": PointerProperty(name="Armature", description="Armature to add the hair bones to (empty = make a new one)",
                                    type=bpy.types.Object, poll=_is_armature),
        "parent_bone": StringProperty(name="Parent Bone", description="Bone the hair chains hang from (for example Head)"),
        "root_reference": EnumProperty(
            name="Root From",
            description="Point used to tell the root from the tip (the end of each strand closer to it is the root)",
            items=(("AUTO", "Parent Bone", "Middle of the parent bone (without a parent bone: middle of the hair mesh)"),
                   ("CURSOR", "3D Cursor", "The 3D cursor"),
                   ("UV_TOP", "UV Top", "Hair cards: the end with the larger UV V is the root (meshes only; names still use the parent bone)"),
                   ("UV_BOTTOM", "UV Bottom", "Hair cards: the end with the smaller UV V is the root (meshes only)")),
            default="AUTO"),
        "hair_id": StringProperty(),   # 作ったボーンに付ける印 (名前を変えても作り直せる)
        **hair_param_props(),
    }


classes = (TSUMUGI_Clip, TSUMUGI_CheckItem, TSUMUGI_AssetSet, TSUMUGI_HairSettings)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.Object.tsumugi = PointerProperty(type=TSUMUGI_AssetSet)
    bpy.types.Object.tsumugi_hair = PointerProperty(type=TSUMUGI_HairSettings)


def unregister():
    del bpy.types.Object.tsumugi_hair
    del bpy.types.Object.tsumugi
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
