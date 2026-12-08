# ==========================================================================
# 画面 (BA1) : 3D ビューのサイドバー (N) の「Tsumugi」タブ
#   アーマチュア (か、それを使うメッシュ) を選ぶと出る
#   BA2 : クリップの一覧 (チェック / 名前 / アクション / 範囲) と、選んだクリップの設定
#   BA4 : チェックの子のパネル (結果の一覧と直すボタン。結果は Check / 書き出しの時に作る)
#   BA3 : 読み込みのボタン (アーマチュアを選んでいなくてもモデル / スケルトンは読める。アニメーションは選んだアーマチュアへ)
# ==========================================================================
import os

import bpy

import textwrap

from . import check_ops, export_ops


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
        if len(props.check_results) == 0:
            layout.label(text="No problems", icon="CHECKMARK")
            return
        for r in props.check_results:
            box = layout.box()
            col = box.column(align=True)
            col.scale_y = 0.8
            for i, line in enumerate(textwrap.wrap(r.text, 42) or [""]):   # 長い文はサイドバーの幅で折る
                col.label(text=line, icon=("CANCEL" if r.level == "ERROR" else "ERROR") if i == 0 else "BLANK1")
            if r.fix:
                box.operator("tsumugi.fix", text=check_ops.FIX_LABELS.get(r.fix, "Fix"), icon="TOOL_SETTINGS").fix = r.fix


classes = (TSUMUGI_UL_clips, TSUMUGI_PT_export, TSUMUGI_PT_check)


def register():
    for c in classes:
        bpy.utils.register_class(c)


def unregister():
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
