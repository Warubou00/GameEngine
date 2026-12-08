# ==========================================================================
# クリップの一覧の操作 (BA2) : 足す / 全部のアクションから足す / 消す / 並べ替え / 範囲をアクションから / 見る
#   一覧は arm.tsumugi.clips。消してもアクションは消さない (Blender のデータはそのまま)
# ==========================================================================
import bpy
from bpy.props import EnumProperty

from . import export_ops


def _arm(context):
    return export_ops.find_armature(context.active_object)


class _ClipBase:
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return _arm(context) is not None


class _ActiveClipBase(_ClipBase):
    @classmethod
    def poll(cls, context):
        arm = _arm(context)
        return arm is not None and 0 <= arm.tsumugi.clip_index < len(arm.tsumugi.clips)


def add_clip(arm, action, name=None):
    clip = arm.tsumugi.clips.add()
    clip.action = action
    clip.name = name if name is not None else (action.name if action else "Clip")
    if action is not None:
        clip.frame_start, clip.frame_end = export_ops.action_range(action)
    arm.tsumugi.clip_index = len(arm.tsumugi.clips) - 1
    return clip


class TSUMUGI_OT_clip_add(_ClipBase, bpy.types.Operator):
    """Add a clip for the armature's current action (or an empty clip)"""
    bl_idname = "tsumugi.clip_add"
    bl_label = "Add Clip"

    def execute(self, context):
        arm = _arm(context)
        add_clip(arm, export_ops.current_action(arm))
        return {"FINISHED"}


class TSUMUGI_OT_clip_add_all(_ClipBase, bpy.types.Operator):
    """Add a clip for every action that moves this armature's bones and is not in the list yet"""
    bl_idname = "tsumugi.clip_add_all"
    bl_label = "Add All Actions"

    def execute(self, context):
        arm = _arm(context)
        listed = {c.action for c in arm.tsumugi.clips if c.action is not None}
        added = [a.name for a in export_ops.actions_for(arm) if a not in listed and add_clip(arm, a)]
        self.report({"INFO"}, f"Added {len(added)} clips" + (f": {', '.join(added)}" if added else ""))
        return {"FINISHED"}


class TSUMUGI_OT_clip_remove(_ActiveClipBase, bpy.types.Operator):
    """Remove the selected clip from the list (the action itself is kept)"""
    bl_idname = "tsumugi.clip_remove"
    bl_label = "Remove Clip"

    def execute(self, context):
        props = _arm(context).tsumugi
        props.clips.remove(props.clip_index)
        props.clip_index = min(props.clip_index, len(props.clips) - 1)
        return {"FINISHED"}


class TSUMUGI_OT_clip_move(_ActiveClipBase, bpy.types.Operator):
    """Move the selected clip up or down"""
    bl_idname = "tsumugi.clip_move"
    bl_label = "Move Clip"
    direction: EnumProperty(items=(("UP", "Up", ""), ("DOWN", "Down", "")))

    def execute(self, context):
        props = _arm(context).tsumugi
        i = props.clip_index
        j = i - 1 if self.direction == "UP" else i + 1
        if 0 <= j < len(props.clips):
            props.clips.move(i, j)
            props.clip_index = j
        return {"FINISHED"}


class TSUMUGI_OT_clip_range_from_action(_ActiveClipBase, bpy.types.Operator):
    """Set the clip's custom range to the action's whole frame range"""
    bl_idname = "tsumugi.clip_range_from_action"
    bl_label = "Range From Action"

    def execute(self, context):
        props = _arm(context).tsumugi
        clip = props.clips[props.clip_index]
        if clip.action is None:
            self.report({"ERROR"}, "The clip has no action")
            return {"CANCELLED"}
        clip.frame_start, clip.frame_end = export_ops.action_range(clip.action)
        return {"FINISHED"}


class TSUMUGI_OT_clip_preview(_ActiveClipBase, bpy.types.Operator):
    """Put the clip's action on the armature and set the scene's frame range to the clip (to check it in the viewport)"""
    bl_idname = "tsumugi.clip_preview"
    bl_label = "Preview Clip"

    def execute(self, context):
        arm = _arm(context)
        spec = export_ops.clip_spec(arm, arm.tsumugi.clip_index)
        if spec.action is None:
            self.report({"ERROR"}, "The clip has no action")
            return {"CANCELLED"}
        export_ops.assign_action(arm, spec.action)
        scene = context.scene
        scene.frame_start, scene.frame_end = spec.start, spec.end
        scene.frame_set(spec.start)
        return {"FINISHED"}


classes = (TSUMUGI_OT_clip_add, TSUMUGI_OT_clip_add_all, TSUMUGI_OT_clip_remove, TSUMUGI_OT_clip_move,
           TSUMUGI_OT_clip_range_from_action, TSUMUGI_OT_clip_preview)


def register():
    for c in classes:
        bpy.utils.register_class(c)


def unregister():
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
