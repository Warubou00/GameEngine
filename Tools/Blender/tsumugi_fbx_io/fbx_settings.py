# ==========================================================================
# 書き出しの設定 (BA1)。mod / skl / anm で必ず同じ値を使う (違うと骨の向きや大きさが合わず、形が崩れる)
#   ここ以外で export_scene.fbx の引数を決めない
#
#   単位 : FBX_SCALE_UNITS。FBX の UnitScaleFactor = 100 (1 単位 = 1 m) で、ノードの大きさは 1 のまま
#          (FBX_SCALE_NONE / CUSTOM はノードに大きさ 100 を乗せる。エンジンでの寸法は同じだが、骨の根が 100 倍の大きさを持つ)
#          エンジンは「FBX の値 × UnitScaleFactor × 0.01」で m にする → Blender の 1 m = エンジンの 1
#   軸   : 前 -Z / 上 Y (Blender の既定)。エンジンはファイルの軸を読んで変えるので、ここで固定すれば向きは揃う
#   先端の骨 (xxx_end) : 付けない (エンジンの骨 / エンティティが無駄に増える)
#   空間の焼き込み (bake_space_transform) : 使わない (Blender の注意書きどおり、アーマチュアと一緒だと壊れる事がある)
# ==========================================================================

AXIS_FORWARD = "-Z"
AXIS_UP = "Y"
PRIMARY_BONE_AXIS = "Y"
SECONDARY_BONE_AXIS = "X"


def common(deform_only: bool) -> dict:
    """3 種類で共通の引数"""
    return dict(
        check_existing=False,
        use_selection=True,
        use_visible=False,
        use_active_collection=False,
        global_scale=1.0,
        apply_unit_scale=True,
        apply_scale_options="FBX_SCALE_UNITS",
        use_space_transform=True,
        bake_space_transform=False,
        axis_forward=AXIS_FORWARD,
        axis_up=AXIS_UP,
        primary_bone_axis=PRIMARY_BONE_AXIS,
        secondary_bone_axis=SECONDARY_BONE_AXIS,
        add_leaf_bones=False,
        use_armature_deform_only=deform_only,
        armature_nodetype="NULL",
        use_custom_props=False,
        embed_textures=False,
        path_mode="AUTO",
        use_metadata=True,
    )


def model(deform_only: bool, texture_mode: str = "COPY") -> dict:
    """xxx.mod.fbx : メッシュ + アーマチュア (スキンの Cluster に骨が要る)。アニメーションは入れない
    TX : テクスチャは texture_io.staged が書き出しの前に用意したファイルを指す
         COPY  = 相対パス (<Base>_Textures/xxx.png)。以前は AUTO で、.blend の画像のパス (消えた .fbm の絶対パスなど) がそのまま書かれた
         EMBED = FBX に入れる (Blender は path_mode COPY の時だけ入れる。COPY でもファイルは写さない)"""
    args = common(deform_only)
    args.update(
        embed_textures=texture_mode == "EMBED",
        path_mode="COPY" if texture_mode == "EMBED" else "RELATIVE",
    )
    args.update(
        object_types={"ARMATURE", "MESH", "EMPTY"},
        use_mesh_modifiers=True,
        mesh_smooth_type="FACE",
        use_tspace=False,
        use_triangles=False,
        colors_type="SRGB",            # TS3 : 頂点の色 (Col) を書く。A = 輪郭線の太さ (無いメッシュは書かれず、エンジンは白 A = 1)
        prioritize_active_color=True,   # 色が何本もある時は、今の (Toon Parts が作る Col) を最初に
        bake_anim=False,
    )
    return args


def skeleton(deform_only: bool) -> dict:
    """xxx.skl.fbx : アーマチュアだけ。休みの姿勢"""
    args = common(deform_only)
    args.update(object_types={"ARMATURE"}, bake_anim=False)
    return args


def animation(deform_only: bool, simplify: float) -> dict:
    """xxx.anm.fbx : アーマチュア + 今のアクション 1 本 (シーンの範囲を毎フレーム焼き込む)"""
    args = common(deform_only)
    args.update(
        object_types={"ARMATURE"},
        bake_anim=True,
        bake_anim_use_all_bones=True,
        bake_anim_use_nla_strips=False,
        bake_anim_use_all_actions=False,   # 何本も入れるとエンジンは最初の 1 本しか読まない → 1 クリップ 1 ファイル
        bake_anim_force_startend_keying=True,
        bake_anim_step=1.0,
        bake_anim_simplify_factor=simplify,
    )
    return args


# ---------------------------------------------------------------------
# 読み込み (BA3)。軸 / 単位はファイルの GlobalSettings に任せる (エンジンと同じ。他のツールの FBX も読める)
#   骨の向き : 書き出しと同じ (主軸 Y / 副軸 X、自動で向きを決めない) → 書き出し → 読み込み → 書き出しで骨が変わらない
#   先端の骨 : ignore_leaf_bones は使わない (名前に関係なく、鎖の一番先の骨 (手の先など) を捨ててしまう。以前はそれで Arm が消えた)
# ---------------------------------------------------------------------

def import_args(use_anim: bool) -> dict:
    return dict(
        use_manual_orientation=False,
        global_scale=1.0,
        bake_space_transform=False,
        use_custom_normals=True,
        use_image_search=True,
        use_anim=use_anim,
        anim_offset=1.0,
        use_custom_props=False,
        ignore_leaf_bones=False,
        force_connect_children=False,
        automatic_bone_orientation=False,
        primary_bone_axis=PRIMARY_BONE_AXIS,
        secondary_bone_axis=SECONDARY_BONE_AXIS,
        use_prepost_rot=True,
    )
