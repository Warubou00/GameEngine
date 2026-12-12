# ==========================================================================
# 画面 (BA1) : 3D ビューのサイドバー (N) の「Tsumugi」タブ
#   アーマチュア (か、それを使うメッシュ) を選ぶと出る
#   BA2 : クリップの一覧 (チェック / 名前 / アクション / 範囲) と、選んだクリップの設定
#   BA4 : チェックの子のパネル (結果の一覧と直すボタン。結果は Check / 書き出しの時に作る)
#   HB1 : 髪のボーンのパネル (メッシュを選んだ時)
#   BA3 : 読み込みのボタン (アーマチュアを選んでいなくてもモデル / スケルトンは読める。アニメーションは選んだアーマチュアへ)
# ==========================================================================
import os

import bpy

import textwrap

from . import check_ops, export_ops, hair_ops, toon_parts, face_shadow


class TSUMUGI_UL_clips(bpy.types.UIList):
    def draw_item(self, context, layout, data, item, icon, active_data, active_propname, index):
        row = layout.row(align=True)
        row.prop(item, "export", text="")
        row.prop(item, "name", text="", emboss=False, icon="ACTION")
        if item.action is None:
            row.label(text="(no action)", icon="ERROR")
        else:
            spec = export_ops.clip_spec(data.id_data, index)
            row.label(text=f"{spec.start}-{spec.end}")


class TSUMUGI_PT_export(bpy.types.Panel):
    bl_label = "Tsumugi Export"
    bl_idname = "TSUMUGI_PT_export"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Tsumugi"

    def draw(self, context):
        layout = self.layout
        arm = export_ops.find_armature(context.active_object)
        self.draw_import(layout, arm)
        if arm is None:
            layout.label(text="Select an armature (or its mesh)", icon="INFO")
            return
        props = arm.tsumugi
        layout.label(text=arm.name, icon="ARMATURE_DATA")
        col = layout.column(align=True)
        col.prop(props, "base_name", text="Name")
        col.prop(props, "export_dir", text="")
        layout.prop(props, "deform_only")
        layout.prop(props, "texture_mode")   # TX

        self.draw_clips(layout, arm, props)

        # 書き出す先 (ファイル名だけ)
        files = layout.column(align=True)
        files.scale_y = 0.8
        try:
            names = [export_ops.model_path(arm), export_ops.skeleton_path(arm)]
            names += [export_ops.clip_path(arm, s.name) for s in export_ops.clip_specs(arm) if s.action is not None]
            for n in names:
                files.label(text=os.path.basename(n), icon="FILE")
        except export_ops.ExportError as e:
            files.label(text=str(e), icon="ERROR")

        layout.operator("tsumugi.export_all", icon="EXPORT")
        row = layout.row(align=True)
        row.operator("tsumugi.export_model", text="Model")
        row.operator("tsumugi.export_skeleton", text="Skeleton")
        row.operator("tsumugi.export_animation", text="Anims")

    def draw_import(self, layout, arm):
        row = layout.row(align=True)
        row.label(text="Import", icon="IMPORT")
        row.operator("tsumugi.import_model", text="Model")
        row.operator("tsumugi.import_skeleton", text="Skeleton")
        sub = row.row(align=True)
        sub.enabled = arm is not None
        sub.operator("tsumugi.import_animation", text="Anims")

    def draw_clips(self, layout, arm, props):
        box = layout.box()
        box.label(text="Clips", icon="ACTION")
        row = box.row()
        row.template_list("TSUMUGI_UL_clips", "", props, "clips", props, "clip_index", rows=4)
        side = row.column(align=True)
        side.operator("tsumugi.clip_add", text="", icon="ADD")
        side.operator("tsumugi.clip_remove", text="", icon="REMOVE")
        side.separator()
        side.operator("tsumugi.clip_add_all", text="", icon="IMPORT")
        side.separator()
        side.operator("tsumugi.clip_move", text="", icon="TRIA_UP").direction = "UP"
        side.operator("tsumugi.clip_move", text="", icon="TRIA_DOWN").direction = "DOWN"

        if len(props.clips) == 0:
            # 一覧が空 : BA1 と同じく今のアクション 1 本
            action = export_ops.current_action(arm)
            if action is None:
                box.label(text="No clip and no action on the armature")
            else:
                start, end = export_ops.action_range(action)
                box.label(text=f"Current action: {action.name} ({start}-{end})")
                box.prop(props, "clip_name", text="Clip")
        elif 0 <= props.clip_index < len(props.clips):
            clip = props.clips[props.clip_index]
            col = box.column()
            col.prop(clip, "action")
            col.prop(clip, "use_custom_range")
            sub = col.row(align=True)
            sub.enabled = clip.use_custom_range
            sub.prop(clip, "frame_start")
            sub.prop(clip, "frame_end")
            sub.operator("tsumugi.clip_range_from_action", text="", icon="FILE_REFRESH")
            row = col.row(align=True)
            row.operator("tsumugi.clip_preview", icon="PLAY")
            row.operator("tsumugi.export_clip", icon="EXPORT")
        box.prop(props, "simplify")


class TSUMUGI_PT_check(bpy.types.Panel):
    bl_label = "Check"
    bl_idname = "TSUMUGI_PT_check"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Tsumugi"
    bl_parent_id = "TSUMUGI_PT_export"

    @classmethod
    def poll(cls, context):
        return export_ops.find_armature(context.active_object) is not None

    def draw(self, context):
        layout = self.layout
        props = export_ops.find_armature(context.active_object).tsumugi
        layout.operator("tsumugi.check", icon="VIEWZOOM")
        if not props.checked:
            layout.label(text="Not checked yet")
            return
        if not any(r.level in ("ERROR", "WARNING") for r in props.check_results):
            layout.label(text="No problems", icon="CHECKMARK")   # INFO (TS3 の部位の数など) だけなら下に出す
        for r in props.check_results:
            box = layout.box()
            col = box.column(align=True)
            col.scale_y = 0.8
            for i, line in enumerate(textwrap.wrap(r.text, 42) or [""]):   # 長い文はサイドバーの幅で折る
                col.label(text=line, icon={"ERROR": "CANCEL", "WARNING": "ERROR"}.get(r.level, "INFO") if i == 0 else "BLANK1")
            if r.fix:
                box.operator("tsumugi.fix", text=check_ops.FIX_LABELS.get(r.fix, "Fix"), icon="TOOL_SETTINGS").fix = r.fix


class TSUMUGI_PT_hair(bpy.types.Panel):
    """HB1 : 髪のメッシュ / カーブ (HB3) を選ぶと出る。毛束ごとに鎖のボーンを作る"""
    bl_label = "Hair Bones"
    bl_idname = "TSUMUGI_PT_hair"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Tsumugi"
    bl_options = {"DEFAULT_CLOSED"}

    @classmethod
    def poll(cls, context):
        o = context.active_object
        return o is not None and o.type in hair_ops.HAIR_TYPES

    def draw(self, context):
        layout = self.layout
        obj = context.active_object
        s = obj.tsumugi_hair
        is_mesh = obj.type == "MESH"
        layout.label(text=obj.name, icon="MESH_DATA" if is_mesh else "CURVE_DATA")

        # 付ける先
        box = layout.box()
        box.label(text="Armature", icon="ARMATURE_DATA")
        col = box.column(align=True)
        col.prop(s, "armature", text="")
        if s.armature is None:
            col.label(text="A new armature HairRig is made", icon="INFO")
        else:
            col.prop_search(s, "parent_bone", s.armature.data, "bones", text="Parent")
            if s.parent_bone and s.parent_bone not in s.armature.data.bones:
                col.label(text=f"No bone '{s.parent_bone}'", icon="CANCEL")
            elif not s.parent_bone:
                col.label(text="No parent: the chains do not follow the head", icon="ERROR")
        box.prop(s, "root_reference", text="Root")
        if s.root_reference in {"UV_TOP", "UV_BOTTOM"}:
            if not is_mesh:
                box.label(text="UV is for meshes (curves: head distance)", icon="INFO")
            elif obj.data.uv_layers.active is None:
                box.label(text="No UV map: the end nearer the head is the root", icon="ERROR")

        # 毛束
        box = layout.box()
        box.label(text="Strands", icon="OUTLINER_OB_CURVES")
        if is_mesh:
            self.draw_marks(box, obj)
        else:
            box.label(text="One curve = one strand (bones only, no weights)", icon="INFO")
        col = box.column(align=True)
        col.prop(s, "min_length")
        if is_mesh:
            col.prop(s, "merge_distance")
        col.prop(s, "root_tolerance")

        # 骨
        box = layout.box()
        box.label(text="Bones", icon="BONE_DATA")
        col = box.column(align=True)
        col.row(align=True).prop(s, "bone_mode", expand=True)
        if s.bone_mode == "COUNT":
            col.prop(s, "bone_count")
        else:
            col.prop(s, "bone_length")
            row = col.row(align=True)
            row.prop(s, "min_bones")
            row.prop(s, "max_bones")
        box.prop(s, "prefix")

        # 重み
        if is_mesh:
            box = layout.box()
            row = box.row()
            row.prop(s, "weights")
            sub = row.row()
            sub.enabled = s.weights
            sub.prop(s, "root_blend", slider=True)

        layout.operator("tsumugi.hair_generate", icon="BONE_DATA")
        row = layout.row(align=True)
        if is_mesh:
            row.operator("tsumugi.hair_reweight", icon="MOD_VERTEX_WEIGHT")
        row.operator("tsumugi.hair_remove", icon="TRASH", text="Remove")
        if s.armature is not None and s.hair_id:
            n = len(hair_ops.hair_bones(s.armature, s.hair_id))
            if n:
                layout.label(text=f"{n} hair bones in {s.armature.name}", icon="CHECKMARK")

    def draw_marks(self, layout, obj):
        """HB3 : 面の印 (つながった髪のメッシュ用)"""
        box = layout.box()
        if obj.mode == "EDIT":
            box.label(text="Strands from selected faces", icon="FACESEL")
            row = box.row(align=True)
            row.operator("tsumugi.hair_mark_strand", text="Mark")
            row.operator("tsumugi.hair_clear_strand", text="Clear")
            box.operator("tsumugi.hair_select_unmarked")
        else:
            n = hair_ops.marked_strands(obj)
            if n:
                box.label(text=f"{n} marked strands (unmarked faces follow the parent)", icon="FACESEL")
            else:
                box.label(text="Strands = separate pieces (mark faces in Edit Mode)", icon="FACESEL")


class TSUMUGI_PT_toon(bpy.types.Panel):
    """TS3 : メッシュを選ぶと出る。面を Face / Skin / Hair / Eye / Cloth のマテリアルに分ける (見本の Toon > Make Toon Materials が名前で使う)"""
    bl_label = "Toon Parts"
    bl_idname = "TSUMUGI_PT_toon"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Tsumugi"
    bl_options = {"DEFAULT_CLOSED"}

    @classmethod
    def poll(cls, context):
        o = context.active_object
        return o is not None and o.type == "MESH"

    def draw(self, context):
        layout = self.layout
        obj = context.active_object
        s = obj.tsumugi_toon
        slots = toon_parts.part_slots(obj)
        layout.operator("tsumugi.toon_create_slots", icon="MATERIAL")
        if not slots:
            layout.label(text="Makes 5 copies of the material (same texture)", icon="INFO")
            return
        if s.counts:
            col = layout.column(align=True)
            col.scale_y = 0.8
            for line in textwrap.wrap(s.counts, 36):
                col.label(text=line)

        box = layout.box()
        box.label(text="Auto", icon="AUTO")
        col = box.column(align=True)
        col.prop(s, "hair_prefix")
        col.prop(s, "hair_threshold")
        col.prop(s, "head_bone")
        col.prop(s, "back_angle")
        col.prop(s, "top_angle")
        box.operator("tsumugi.toon_auto_hair", icon="OUTLINER_OB_CURVES")
        row = box.row(align=True)
        row.prop(s, "face_angle")
        row.prop(s, "layer_depth", text="Layer")
        box.operator("tsumugi.toon_select_face", icon="USER")
        row = box.row(align=True)
        row.prop(s, "skin_color", text="")
        row.prop(s, "skin_tolerance")
        row = box.row(align=True)
        row.operator("tsumugi.toon_pick_skin", text="Pick", icon="EYEDROPPER")
        row.operator("tsumugi.toon_auto_skin", icon="RESTRICT_SELECT_OFF")
        box.label(text="Face / Skin / back hair are selected only:", icon="INFO")
        box.label(text="check them, then Assign", icon="BLANK1")

        box = layout.box()
        box.label(text="Selected Faces", icon="FACESEL")
        grid = box.grid_flow(columns=2, align=True)
        for p in toon_parts.PARTS:
            grid.operator("tsumugi.toon_assign", text=f"Assign {p}").part = p.upper()
        row = box.row(align=True)
        for p in toon_parts.PARTS:
            row.operator("tsumugi.toon_select_part", text=p[:2]).part = p.upper()

        box = layout.box()
        box.label(text="Outline Width (vertex color A)", icon="MOD_SOLIDIFY")
        row = box.row(align=True)
        row.prop(s, "outline_width")
        row.operator("tsumugi.toon_outline_width", text="Set")

        box = layout.box()   # TS6
        box.label(text="Face Shadow (ToonFace)", icon="LIGHT_SUN")
        col = box.column(align=True)
        col.prop(s, "face_center_up")
        col.prop(s, "head_radius")
        row = col.row(align=True)
        row.prop(s, "face_bake_smooth")
        row.prop(s, "face_bake_blur")
        col.prop(s, "face_map_resolution")
        col.prop(s, "face_map_folder")
        box.operator("tsumugi.toon_bake_face_shadow", icon="RENDER_STILL")


classes = (TSUMUGI_UL_clips, TSUMUGI_PT_export, TSUMUGI_PT_check, TSUMUGI_PT_hair, TSUMUGI_PT_toon)


def register():
    for c in classes:
        bpy.utils.register_class(c)


def unregister():
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
