# ==========================================================================
# 読み込み (BA3) : xxx.mod.fbx / xxx.skl.fbx / xxx_<Clip>.anm.fbx
#   中身は Blender の FBX 読み込み (import_scene.fbx) を fbx_settings.import_args で呼ぶ
#   モデル / スケルトン : 読んだアーマチュアに 名前 (ファイル名) / 書き出し先 (ファイルのフォルダ) を入れる
#                         → そのまま Export All で同じ名前のファイルに書き戻せる
#   アニメーション : 今あるアーマチュア (dst) を選んでから読む (何ファイルでも)。ファイルごとに
#       1. 一時的に読む  2. 骨の世界の姿勢を dst の新しいアクションに焼く (retarget.py)  3. 一時的に読んだ物を消す
#       4. クリップの一覧に足す (同じ名前のクリップがあればアクションを入れ替える = 読み直し)
#       クリップ名 = ファイル名から (<Base>_<Clip>.anm.fbx の <Clip>。<Base> が違えば .anm.fbx の前の全部)
#   TX : モデルのテクスチャは texture_io.after_import が付け直す (FBX に入っていた画像は .blend に入れる / 無い画像は
#        <Base>_Textures や FBX の隣を探す / Base Color に画像が無ければ <Base>_Materials の .material.json の texture)
#   Blender の FBX 読み込みはシーンの fps をファイルの値に変えてしまう → 読んだ後で元に戻す (ファイルの fps は付け替えで秒を合わせる)
# ==========================================================================
import os
from contextlib import contextmanager

import bpy
from bpy.props import CollectionProperty, StringProperty
from bpy_extras.io_utils import ImportHelper

from . import clip_ops, export_ops, fbx_settings, retarget, texture_io

KIND_EXT = {"MODEL": export_ops.MODEL_EXT, "SKELETON": export_ops.SKELETON_EXT, "ANIMATION": export_ops.ANIMATION_EXT}


class ImportError_(Exception):
    pass


def stem_of(path):
    """ファイル名から種類の拡張子 (.mod.fbx など) を取った物"""
    name = os.path.basename(path)
    for ext in KIND_EXT.values():
        if name.lower().endswith(ext):
            return name[: -len(ext)]
    return os.path.splitext(name)[0]


def clip_name_from_file(arm, path):
    stem = stem_of(path)
    base = export_ops.base_name(arm)
    if base and stem.lower().startswith(base.lower() + "_") and len(stem) > len(base) + 1:
        return stem[len(base) + 1:]
    return stem


@contextmanager
def _import_state(context, keep_selection):
    """読み込みの間に変わる物を戻す : シーンの fps (いつも) / 今のフレーム / 選択とアクティブ (keep_selection の時)"""
    scene = context.scene
    view_layer = context.view_layer
    prev_fps = (scene.render.fps, scene.render.fps_base)
    prev_frame = scene.frame_current
    prev_active = view_layer.objects.active
    prev_mode = prev_active.mode if prev_active else "OBJECT"
    prev_selected = [o for o in view_layer.objects if o.select_get()]
    if prev_active and prev_mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    state = {"restore_fps": lambda: (setattr(scene.render, "fps", prev_fps[0]), setattr(scene.render, "fps_base", prev_fps[1]))}
    try:
        yield state
    finally:
        state["restore_fps"]()
        scene.frame_set(prev_frame)
        if keep_selection:
            for o in view_layer.objects:
                o.select_set(o in prev_selected)
            if prev_active is not None and prev_active.name in view_layer.objects:
                view_layer.objects.active = prev_active
                if prev_mode != "OBJECT":
                    try:
                        bpy.ops.object.mode_set(mode=prev_mode)
                    except RuntimeError:
                        pass


def _run_import(context, path, use_anim):
    """FBX を読む。戻り値 = (足された物, 足されたアクション, ファイルの fps)"""
    if not os.path.isfile(path):
        raise ImportError_(f"File not found: {path}")
    objects, actions = set(bpy.data.objects), set(bpy.data.actions)
    try:
        result = bpy.ops.import_scene.fbx(filepath=path, **fbx_settings.import_args(use_anim))
    except RuntimeError as e:
        # Blender の読み込みが途中で止まった (例 : エンジンの見本 FbxSamples.cs の Arm_Wave.anm.fbx は Blender の中の assert で止まる)。
        # 途中まで作った物を消して、分かる言葉で返す
        _remove([o for o in bpy.data.objects if o not in objects], [a for a in bpy.data.actions if a not in actions])
        # 理由の行 (Traceback の場所 / Location: の行は飛ばす)
        last = [line for line in str(e).splitlines()
                if line.strip() and not line.strip().startswith(("Location:", "File ", "~", "^", "Traceback"))][-1:] or ["?"]
        raise ImportError_(f"Blender's FBX importer could not read {os.path.basename(path)} ({last[0].strip()})")
    if "FINISHED" not in result:
        raise ImportError_(f"Blender could not read {os.path.basename(path)}")
    scene = context.scene
    fps = scene.render.fps / scene.render.fps_base   # 読み込みがファイルの fps にした
    return [o for o in bpy.data.objects if o not in objects], [a for a in bpy.data.actions if a not in actions], fps


def _remove(objects, actions=()):
    """一時的に読んだ物を消す (物の中身も、使う人がいなくなれば)"""
    datas = [o.data for o in objects if o.data is not None]
    for o in objects:
        bpy.data.objects.remove(o, do_unlink=True)
    for d in datas:
        if d.users == 0:
            _remove_id(d)
    for a in actions:   # 読み込みで増えたアクションは全部一時的な物 (付け替えた物は後で作る)。以前は users を見ていて残った
        bpy.data.actions.remove(a)


_ID_COLLECTIONS = {"ARMATURE": "armatures", "MESH": "meshes", "CURVE": "curves", "CAMERA": "cameras", "LIGHT": "lights"}


def _remove_id(d):
    name = _ID_COLLECTIONS.get(d.id_type)
    if name is not None:
        getattr(bpy.data, name).remove(d)


# ---------------------------------------------------------------------
# モデル / スケルトン
# ---------------------------------------------------------------------

def import_model(context, path, kind="MODEL"):
    """戻り値 = (読んだ物, アーマチュア (無ければ None), 注意)"""
    warnings = []
    tex_state = texture_io.before_import(path)
    try:
        with _import_state(context, keep_selection=False):
            objects, actions, _ = _run_import(context, path, use_anim=False)
    finally:
        texture_io.restore_names(tex_state)   # 読み込みが止まっても今あるマテリアルの名前を戻す
    if kind == "MODEL":
        warnings += texture_io.after_import(path, objects, tex_state)
    for a in actions:   # use_anim = False でも物によってはできる事がある (要らない)
        bpy.data.actions.remove(a)
    arms = [o for o in objects if o.type == "ARMATURE"]
    if kind == "MODEL" and not any(o.type == "MESH" for o in objects):
        warnings.append(f"{os.path.basename(path)} has no mesh")
    if not arms:
        warnings.append(f"{os.path.basename(path)} has no armature (the add-on exports from an armature)")
        return objects, None, warnings
    if len(arms) > 1:
        warnings.append(f"{len(arms)} armatures in the file : the settings were put on '{arms[0].name}'")
    arm = arms[0]
    arm.tsumugi.base_name = stem_of(path)
    arm.tsumugi.export_dir = os.path.dirname(os.path.abspath(path))
    context.view_layer.objects.active = arm
    return objects, arm, warnings


# ---------------------------------------------------------------------
# アニメーション
# ---------------------------------------------------------------------

def import_animation(context, dst, path):
    """path の .anm.fbx を dst のクリップにする。戻り値 = (クリップ, 注意)"""
    name = clip_name_from_file(dst, path)
    with _import_state(context, keep_selection=True) as state:
        objects, actions, file_fps = _run_import(context, path, use_anim=True)
        state["restore_fps"]()   # 付け替えはシーンの fps で (秒を合わせる)
        try:
            srcs = [o for o in objects if o.type == "ARMATURE"]
            if not srcs:
                raise ImportError_(f"{os.path.basename(path)} has no armature")
            src = srcs[0]
            if src.animation_data is None or src.animation_data.action is None:
                raise ImportError_(f"{os.path.basename(path)} has no animation")
            try:
                action, slot, start, end, warnings = retarget.retarget(context, src, dst, name, file_fps)
            except ValueError as e:
                raise ImportError_(f"{os.path.basename(path)} : {e}")
        finally:
            _remove(objects, actions)
    # 一覧 : 同じ名前があれば入れ替える (前のアクションは使う人がいなければ消す)
    clips = dst.tsumugi.clips
    clip = next((c for c in clips if c.name == name), None)
    if clip is None:
        clip = clip_ops.add_clip(dst, action, name)
    else:
        old = clip.action
        clip.action = action
        if old is not None and old != action and old.users == 0:
            bpy.data.actions.remove(old)
            if name not in bpy.data.actions:   # 前の物があったので Wave.001 になっていた → Wave に
                action.name = name
        dst.tsumugi.clip_index = list(clips).index(clip)
    clip.use_custom_range = False
    clip.frame_start, clip.frame_end = start, end
    if export_ops.current_action(dst) is None:   # アクションが無ければ付けて見えるように
        export_ops.assign_action(dst, action)
    return clip, warnings


# ---------------------------------------------------------------------
# operator
# ---------------------------------------------------------------------

class _ImportModelBase(ImportHelper):
    bl_options = {"REGISTER", "UNDO"}
    filename_ext = ".fbx"
    kind = "MODEL"

    def execute(self, context):
        try:
            objects, arm, warnings = import_model(context, self.filepath, self.kind)
        except ImportError_ as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        for w in warnings:
            self.report({"WARNING"}, w)
        self.report({"INFO"}, f"Imported {os.path.basename(self.filepath)} ({len(objects)} objects{', armature ' + arm.name if arm else ''})")
        return {"FINISHED"}


class TSUMUGI_OT_import_model(_ImportModelBase, bpy.types.Operator):
    """Import a Tsumugi model (.mod.fbx): meshes + armature. The armature gets the file's name and folder for export"""
    bl_idname = "tsumugi.import_model"
    bl_label = "Import Tsumugi Model (.mod.fbx)"
    filter_glob: StringProperty(default="*.mod.fbx", options={"HIDDEN"})
    kind = "MODEL"


class TSUMUGI_OT_import_skeleton(_ImportModelBase, bpy.types.Operator):
    """Import a Tsumugi skeleton (.skl.fbx): armature only"""
    bl_idname = "tsumugi.import_skeleton"
    bl_label = "Import Tsumugi Skeleton (.skl.fbx)"
    filter_glob: StringProperty(default="*.skl.fbx", options={"HIDDEN"})
    kind = "SKELETON"


class TSUMUGI_OT_import_animation(bpy.types.Operator, ImportHelper):
    """Import Tsumugi animations (.anm.fbx, several at once) onto the selected armature as clips.
The motion is copied bone by bone in world space, so the armature's rest pose stays as it is"""
    bl_idname = "tsumugi.import_animation"
    bl_label = "Import Tsumugi Animations (.anm.fbx)"
    bl_options = {"REGISTER", "UNDO"}
    filename_ext = ".fbx"
    filter_glob: StringProperty(default="*.anm.fbx", options={"HIDDEN"})
    files: CollectionProperty(type=bpy.types.OperatorFileListElement, options={"HIDDEN", "SKIP_SAVE"})
    directory: StringProperty(subtype="DIR_PATH", options={"HIDDEN", "SKIP_SAVE"})

    @classmethod
    def poll(cls, context):
        return export_ops.find_armature(context.active_object) is not None

    def execute(self, context):
        dst = export_ops.find_armature(context.active_object)
        paths = [os.path.join(self.directory, f.name) for f in self.files if f.name] or [self.filepath]
        done = []
        for path in paths:
            try:
                clip, warnings = import_animation(context, dst, path)
            except ImportError_ as e:
                self.report({"ERROR"}, str(e))
                continue
            for w in warnings:
                self.report({"WARNING"}, f"{clip.name} : {w}")
            done.append(clip.name)
        if not done:
            return {"CANCELLED"}
        self.report({"INFO"}, f"Imported {len(done)} clips onto {dst.name}: {', '.join(done)}")
        return {"FINISHED"}


def _menu_import(self, context):
    self.layout.operator(TSUMUGI_OT_import_model.bl_idname, text="Tsumugi Model (.mod.fbx)")
    self.layout.operator(TSUMUGI_OT_import_skeleton.bl_idname, text="Tsumugi Skeleton (.skl.fbx)")
    self.layout.operator(TSUMUGI_OT_import_animation.bl_idname, text="Tsumugi Animations (.anm.fbx)")


classes = (TSUMUGI_OT_import_model, TSUMUGI_OT_import_skeleton, TSUMUGI_OT_import_animation)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.TOPBAR_MT_file_import.append(_menu_import)


def unregister():
    bpy.types.TOPBAR_MT_file_import.remove(_menu_import)
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
