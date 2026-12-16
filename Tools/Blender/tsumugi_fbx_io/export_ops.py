# ==========================================================================
# 書き出し (BA1) : xxx.mod.fbx / xxx.skl.fbx / xxx_<Clip>.anm.fbx
#   中身は Blender の FBX 書き出し (export_scene.fbx) を fbx_settings の決まった設定で呼ぶだけ
#   書き出しの間だけ 選択 / モード / シーンの範囲 / 休みの姿勢 を変え、終わったら必ず元に戻す
#   operator から使う関数 (export_model など) は UI 無しでも呼べる (tests/ のバックグラウンドのテストが使う)
#   BA2 : クリップの一覧 (arm.tsumugi.clips) があれば、チェックしたクリップを 1 本ずつ別のファイルに書く
#         クリップごとに アクション (+ スロット) / 範囲 / シーンの名前 (= FBX のクリップ名) を付け替え、NLA は止めて焼き込む
#         一覧が空なら BA1 と同じく今のアクション 1 本
#   TX  : モデルのテクスチャは texture_io が書き出しの間だけ <Base>_Textures (または FBX の中) に用意する
# ==========================================================================
import os
import re
from collections import namedtuple
from contextlib import contextmanager

import bpy

from . import fbx_settings, lod_ops, texture_io, toon_parts

MODEL_EXT = ".mod.fbx"
SKELETON_EXT = ".skl.fbx"
ANIMATION_EXT = ".anm.fbx"
MAX_INFLUENCES = 4   # エンジンは 1 頂点に重い骨 4 本まで (それより多いと捨てて 1 に直す)

# 書き出す 1 本 (name = ファイル名に入る名前。index = 一覧の番号、一覧が空の時は -1)
ClipSpec = namedtuple("ClipSpec", "name action start end index")


class ExportError(Exception):
    pass


# ---------------------------------------------------------------------
# 対象を探す
# ---------------------------------------------------------------------

def find_armature(obj):
    """選んでいる物からアーマチュア (メッシュなら親 / Armature モディファイアの相手)"""
    if obj is None:
        return None
    if obj.type == "ARMATURE":
        return obj
    for cur in _ancestors(obj):   # 親をたどる
        if cur.type == "ARMATURE":
            return cur
    if obj.type == "MESH":
        for m in obj.modifiers:
            if m.type == "ARMATURE" and m.object is not None:
                return m.object
    return None


def collect_meshes(arm, view_layer):
    """mod に入れる物 : アーマチュアの子孫 (骨に付けた部品も) と、Armature モディファイアでこのアーマチュアを使うメッシュ。
    戻り値 = (入れる物, 隠れていて入れられない物の名前)"""
    found, hidden = [], []
    view_layer.update()   # 足したばかりの物はビューレイヤーの一覧にまだ無い (隠れていると間違える)
    in_layer = set(view_layer.objects)
    for o in bpy.data.objects:
        if o is arm or o.type not in {"MESH", "EMPTY"}:
            continue
        related = any(p is arm for p in _ancestors(o)) or (
            o.type == "MESH" and any(m.type == "ARMATURE" and m.object is arm for m in o.modifiers))
        if not related:
            continue
        if o not in in_layer or not o.visible_get(view_layer=view_layer):
            hidden.append(o.name)
            continue
        found.append(o)
    return found, hidden


def _ancestors(o):
    p = o.parent
    while p is not None:
        yield p
        p = p.parent


# ---------------------------------------------------------------------
# アクション (Blender 4.4 からはレイヤー / スロットの下に F カーブがある。5.x は Action.fcurves が無い)
# ---------------------------------------------------------------------

_BONE_PATH = re.compile(r'^pose\.bones\["((?:[^"\\]|\\.)*)"\]')


def action_fcurves(action):
    if action is None:
        return
    layers = getattr(action, "layers", None)
    if layers:
        for layer in layers:
            for strip in layer.strips:
                for bag in getattr(strip, "channelbags", ()):
                    yield from bag.fcurves
    elif hasattr(action, "fcurves"):   # 4.3 まで
        yield from action.fcurves


def action_bones(action):
    """アクションが動かす骨の名前"""
    names = set()
    for fc in action_fcurves(action):
        m = _BONE_PATH.match(fc.data_path)
        if m:
            names.add(m.group(1).replace('\\"', '"').replace("\\\\", "\\"))
    return names


def actions_for(arm):
    """このアーマチュアの骨を動かすアクション (名前の順)"""
    bones = {b.name for b in arm.data.bones}
    return sorted((a for a in bpy.data.actions if action_bones(a) & bones), key=lambda a: a.name)


def assign_action(arm, action):
    """アクションを付ける (スロットも。使えるスロットが 1 つも合っていなければ最初の物)"""
    ad = arm.animation_data_create()
    ad.action = action
    if action is not None and hasattr(ad, "action_slot") and ad.action_slot is None:
        suitable = list(getattr(ad, "action_suitable_slots", ()))
        if suitable:
            ad.action_slot = suitable[0]


def action_range(action):
    start, end = action.frame_range
    start, end = int(round(start)), int(round(end))
    return start, max(end, start + 1)


def current_action(arm):
    ad = arm.animation_data
    return ad.action if ad else None


# ---------------------------------------------------------------------
# 名前とパス
# ---------------------------------------------------------------------

_BAD = re.compile(r'[\\/:*?"<>|#]')


def safe_name(name):
    """ファイル名に使えない字 (と、部品の区切りの #) を _ に"""
    return _BAD.sub("_", name).strip().strip(".")


def base_name(arm):
    return safe_name(arm.tsumugi.base_name or arm.name)


def clip_name(arm, action):
    """一覧が空の時 (今のアクション) のクリップ名"""
    return safe_name(arm.tsumugi.clip_name or (action.name if action else ""))


def export_dir(arm):
    path = bpy.path.abspath(arm.tsumugi.export_dir or "//")
    if not path or path == "//":
        raise ExportError("Save the .blend first, or set the export folder")
    return os.path.normpath(path)


def model_path(arm):
    return os.path.join(export_dir(arm), base_name(arm) + MODEL_EXT)


def skeleton_path(arm):
    return os.path.join(export_dir(arm), base_name(arm) + SKELETON_EXT)


def clip_path(arm, name):
    return os.path.join(export_dir(arm), f"{base_name(arm)}_{name}{ANIMATION_EXT}" if name else base_name(arm) + ANIMATION_EXT)


def animation_path(arm, action):
    return clip_path(arm, clip_name(arm, action))


def clip_spec(arm, index):
    """一覧の index 番のクリップ"""
    clip = arm.tsumugi.clips[index]
    action = clip.action
    name = safe_name(clip.name or (action.name if action else ""))
    if action is None:
        return ClipSpec(name, None, 0, 0, index)
    start, end = (clip.frame_start, clip.frame_end) if clip.use_custom_range else action_range(action)
    return ClipSpec(name, action, start, max(end, start + 1), index)


def clip_specs(arm, only_checked=True):
    """書き出すクリップ。一覧が空なら今のアクション 1 本 (BA1 と同じ)"""
    clips = arm.tsumugi.clips
    if len(clips) == 0:
        action = current_action(arm)
        if action is None:
            return []
        start, end = action_range(action)
        return [ClipSpec(clip_name(arm, action), action, start, end, -1)]
    return [clip_spec(arm, i) for i, c in enumerate(clips) if c.export or not only_checked]


# ---------------------------------------------------------------------
# 書く前の確認 (エラー = 書かない / 注意 = 書くが知らせる)
#   BA4 : check_items が (重さ, 文, 直し方) の並びを返す。直し方 = check_ops の直すボタン ("" = 自分で直す)。
#         チェックの画面 (ui.py) と書き出し (check) が同じ物を使う
# ---------------------------------------------------------------------

def check(arm, kinds, view_layer, specs=None):
    """戻り値 = (エラーの文, 注意の文)"""
    items = check_items(arm, kinds, view_layer, specs)
    return [t for level, t, _ in items if level == "ERROR"], [t for level, t, _ in items if level == "WARNING"]


FIX_PART_NAME = "PART_NAME"     # 部品の名前の # を _ に
FIX_INFLUENCES = "INFLUENCES"   # 1 頂点の骨の重みを 4 本までにして足して 1 に
FIX_HAIR_WEIGHTS = "HAIR_WEIGHTS"   # HB2 : 髪の骨に重みが無いメッシュの重みを付け直す (Reweight)
MANY_BONES = 256   # これより多いと注意 (エンジンに上限は無いが、骨ごとに毎フレーム行列を作って送る)
HAIR_TAG = "tsumugi_hair"   # hair_ops.TAG と同じ (作った髪の骨の印)


def check_items(arm, kinds, view_layer, specs=None):
    items = []

    def error(text, fix=""):
        items.append(("ERROR", text, fix))

    def warning(text, fix=""):
        items.append(("WARNING", text, fix))

    if not base_name(arm):
        error("The base name is empty")
    meshes, hidden = collect_meshes(arm, view_layer)
    if "MODEL" in kinds:
        if not any(o.type == "MESH" for o in meshes):
            error(f"No mesh uses the armature '{arm.name}' (parent it to the armature or add an Armature modifier)")
        if hidden:
            warning(f"Hidden objects are not exported: {', '.join(hidden[:5])}{' ...' if len(hidden) > 5 else ''}")
        for o in meshes:
            if "#" in o.name:
                error(f"'{o.name}' : '#' cannot be used in a part name (the engine uses it as xxx.mod.fbx#Part)", FIX_PART_NAME)
        deform = {b.name for b in arm.data.bones if b.use_deform}
        for o in meshes:
            if o.type != "MESH":
                continue
            over = _count_over_influences(o, deform)
            if over:
                warning(f"'{o.name}' : {over} vertices have more than {MAX_INFLUENCES} bone weights (the engine keeps the {MAX_INFLUENCES} heaviest)", FIX_INFLUENCES)
        for o, reason in hair_without_weights(arm, meshes):
            warning(f"'{o.name}' : {reason}", FIX_HAIR_WEIGHTS)
        items.extend(texture_io.check_items(meshes, base_name(arm)))   # TX : テクスチャのファイル
        items.extend(toon_parts.check_items(meshes))
        items.extend(lod_ops.check_items(meshes))   # ST2 : LOD の番号の抜け / マテリアル / 位置   # TS3 : 部位の面の数 / どの部位でもない面 / 顔と髪の境目
        bones_n = sum(1 for b in arm.data.bones if b.use_deform or not arm.tsumugi.deform_only)
        if bones_n > MANY_BONES:
            hair_n = sum(1 for b in arm.data.bones if b.get(HAIR_TAG))
            warning(f"{bones_n} bones{f' ({hair_n} hair bones)' if hair_n else ''} : many bones make skinning slower "
                    f"(fewer hair bones per strand: Hair Bones > Count / Length)")
    if "ANIMATION" in kinds:
        if specs is None:
            specs = clip_specs(arm)
        if not specs:
            error(f"No clip to export (add a clip, or give the armature '{arm.name}' an action)" if len(arm.tsumugi.clips) == 0
                  else "No clip is checked for export")
        bones = {b.name for b in arm.data.bones}
        files = {}
        for s in specs:
            label = f"clip {s.index + 1}" if s.index >= 0 else "the current action"
            if s.action is None:
                error(f"{label} '{s.name}' has no action")
                continue
            if not s.name:
                error(f"{label} : the clip name is empty")
                continue
            key = s.name.lower()   # Windows のファイル名は大文字小文字を区別しない
            if key in files:
                error(f"clips '{files[key]}' and '{s.name}' write the same file ({base_name(arm)}_{s.name}{ANIMATION_EXT})")
            files[key] = s.name
            if not (action_bones(s.action) & bones):
                warning(f"'{s.name}' : the action '{s.action.name}' moves no bone of '{arm.name}'")
    s = arm.scale
    if abs(s.x - s.y) > 1e-4 or abs(s.y - s.z) > 1e-4:
        warning(f"The armature '{arm.name}' has a non-uniform scale (apply it with Ctrl+A > Scale)")
    return items


def hair_without_weights(arm, meshes):
    """髪の骨がこのアーマチュアにあるのに、重みが無い / 書き出しに入らないメッシュ。戻り値 = [(メッシュ, 説明)]"""
    found = []
    collected = set(meshes)
    for o in bpy.data.objects:
        if o.type != "MESH" or o.tsumugi_hair.armature is not arm or not o.tsumugi_hair.hair_id:
            continue
        names = {b.name for b in arm.data.bones if b.get(HAIR_TAG) == o.tsumugi_hair.hair_id}
        if not names:
            continue
        if not any(g.name in names for g in o.vertex_groups):
            found.append((o, "the hair bones have no weights on this mesh (Reweight)"))
        elif o not in collected:
            found.append((o, "has hair bones but does not use the armature, so it is not exported (Reweight)"))
    return found


def _count_over_influences(obj, deform_bones):
    names = {g.index: g.name for g in obj.vertex_groups if g.name in deform_bones}
    if not names:
        return 0
    return sum(1 for v in obj.data.vertices if sum(1 for g in v.groups if g.group in names and g.weight > 0) > MAX_INFLUENCES)


# ---------------------------------------------------------------------
# 書き出しの間だけ変える物 (必ず元に戻す)
# ---------------------------------------------------------------------

@contextmanager
def _export_state(context, arm, select, rest_pose, clip=None):
    view_layer = context.view_layer
    scene = context.scene
    prev_active = view_layer.objects.active
    prev_mode = prev_active.mode if prev_active else "OBJECT"
    prev_selected = [o for o in view_layer.objects if o.select_get()]
    prev_pose = arm.data.pose_position
    prev_range = (scene.frame_start, scene.frame_end, scene.frame_current)
    prev_scene_name = scene.name
    ad = arm.animation_data
    prev_anim = (ad.action, getattr(ad, "action_slot", None), ad.use_nla) if ad else None
    try:
        if prev_active and prev_mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        for o in prev_selected:
            o.select_set(False)
        for o in select:
            o.select_set(True)
        view_layer.objects.active = arm
        arm.data.pose_position = "REST" if rest_pose else "POSE"
        if clip is not None:
            assign_action(arm, clip.action)
            arm.animation_data.use_nla = False   # NLA の他のトラックを混ぜない
            scene.name = clip.name or prev_scene_name   # FBX のクリップ (AnimationStack) の名前はシーンの名前になる
            scene.frame_start, scene.frame_end = clip.start, clip.end
            scene.frame_set(clip.start)
        yield
    finally:
        if clip is not None:
            if prev_anim is None:
                arm.animation_data.action = None
            else:
                arm.animation_data.action = prev_anim[0]
                if prev_anim[1] is not None and hasattr(arm.animation_data, "action_slot"):
                    arm.animation_data.action_slot = prev_anim[1]
                arm.animation_data.use_nla = prev_anim[2]
            scene.name = prev_scene_name
        arm.data.pose_position = prev_pose
        scene.frame_start, scene.frame_end = prev_range[0], prev_range[1]
        scene.frame_set(prev_range[2])
        for o in view_layer.objects:
            o.select_set(o in prev_selected)
        view_layer.objects.active = prev_active
        if prev_active and prev_mode != "OBJECT":
            try:
                bpy.ops.object.mode_set(mode=prev_mode)
            except RuntimeError:
                pass


def _ensure_dir(path):
    os.makedirs(os.path.dirname(path), exist_ok=True)


# ---------------------------------------------------------------------
# 書き出し (戻り値 = 書いたファイル)
# ---------------------------------------------------------------------

def export_model(context, arm, textures=None):
    """textures (dict) を渡すと texture_io.staged の結果 (written / files / skipped) が入る"""
    meshes, _ = collect_meshes(arm, context.view_layer)
    path = model_path(arm)
    _ensure_dir(path)
    mode = arm.tsumugi.texture_mode
    with _export_state(context, arm, [arm] + meshes, rest_pose=True), \
            texture_io.staged_for_export(meshes, export_dir(arm), base_name(arm), mode) as tex:
        bpy.ops.export_scene.fbx(filepath=path, **fbx_settings.model(arm.tsumugi.deform_only, mode))
    if textures is not None:
        textures.update(tex)
    return path


def export_skeleton(context, arm):
    path = skeleton_path(arm)
    _ensure_dir(path)
    with _export_state(context, arm, [arm], rest_pose=True):
        bpy.ops.export_scene.fbx(filepath=path, **fbx_settings.skeleton(arm.tsumugi.deform_only))
    return path


def export_clip(context, arm, spec):
    """クリップ 1 本 → <Base>_<Clip>.anm.fbx"""
    if spec.action is None:
        raise ExportError(f"The clip '{spec.name}' has no action")
    path = clip_path(arm, spec.name)
    _ensure_dir(path)
    with _export_state(context, arm, [arm], rest_pose=False, clip=spec):
        bpy.ops.export_scene.fbx(filepath=path, **fbx_settings.animation(arm.tsumugi.deform_only, arm.tsumugi.simplify))
    return path


def export_animation(context, arm):
    """今のアクション 1 本 (BA1。一覧があっても今のアクションを書く)"""
    action = current_action(arm)
    if action is None:
        raise ExportError(f"The armature '{arm.name}' has no action")
    start, end = action_range(action)
    return export_clip(context, arm, ClipSpec(clip_name(arm, action), action, start, end, -1))


def export_kinds(context, arm, kinds, specs=None, on_check=None):
    """確認して書く。ANIMATION = specs (省略時はチェックしたクリップ / 一覧が空なら今のアクション)。
    戻り値 = (書いたファイル, 注意)。エラーがあれば ExportError (何も書かない)。on_check(確認の結果) は書く前に呼ぶ (BA4 : 画面に残す)"""
    if "ANIMATION" in kinds and specs is None:
        specs = clip_specs(arm)
    items = check_items(arm, kinds, context.view_layer, specs)
    if on_check is not None:
        on_check(items)
    errors = [t for level, t, _ in items if level == "ERROR"]
    warnings = [t for level, t, _ in items if level == "WARNING"]
    if errors:
        raise ExportError("\n".join(errors))
    written = []
    if "MODEL" in kinds:
        tex = {}
        written.append(export_model(context, arm, tex))
        written += tex.get("written", [])   # 中身が変わったテクスチャだけ
        warnings += [f"texture '{n}' was not exported ({why})" for n, why in tex.get("skipped", [])]
    if "SKELETON" in kinds:
        written.append(export_skeleton(context, arm))
    if "ANIMATION" in kinds:
        written += [export_clip(context, arm, s) for s in specs]
    return written, warnings


# ---------------------------------------------------------------------
# operator
# ---------------------------------------------------------------------

class _ExportBase:
    bl_options = {"REGISTER"}
    kinds = set()

    @classmethod
    def poll(cls, context):
        return find_armature(context.active_object) is not None

    def specs(self, arm):
        return None

    def execute(self, context):
        arm = find_armature(context.active_object)
        try:
            from . import check_ops
            written, warnings = export_kinds(context, arm, self.kinds, self.specs(arm), on_check=lambda items: check_ops.store(arm, items))
        except ExportError as e:
            for line in str(e).splitlines():
                self.report({"ERROR"}, line)
            return {"CANCELLED"}
        for w in warnings:
            self.report({"WARNING"}, w)
        self.report({"INFO"}, "Exported: " + ", ".join(os.path.basename(p) for p in written))
        return {"FINISHED"}


class TSUMUGI_OT_export_all(_ExportBase, bpy.types.Operator):
    """Write <Base>.mod.fbx, <Base>.skl.fbx and every checked clip as <Base>_<Clip>.anm.fbx
(with no clip in the list: the current action)"""
    bl_idname = "tsumugi.export_all"
    bl_label = "Export All"
    kinds = {"MODEL", "SKELETON", "ANIMATION"}

    def execute(self, context):
        arm = find_armature(context.active_object)
        if not clip_specs(arm):   # クリップもアクションも無ければ mod / skl だけ
            self.kinds = {"MODEL", "SKELETON"}
        return super().execute(context)


class TSUMUGI_OT_export_model(_ExportBase, bpy.types.Operator):
    """Write <Base>.mod.fbx (meshes + armature, rest pose, no animation)"""
    bl_idname = "tsumugi.export_model"
    bl_label = "Model (.mod.fbx)"
    kinds = {"MODEL"}


class TSUMUGI_OT_export_skeleton(_ExportBase, bpy.types.Operator):
    """Write <Base>.skl.fbx (armature only, rest pose)"""
    bl_idname = "tsumugi.export_skeleton"
    bl_label = "Skeleton (.skl.fbx)"
    kinds = {"SKELETON"}


class TSUMUGI_OT_export_animation(_ExportBase, bpy.types.Operator):
    """Write every checked clip as <Base>_<Clip>.anm.fbx (with no clip in the list: the current action)"""
    bl_idname = "tsumugi.export_animation"
    bl_label = "Animations (.anm.fbx)"
    kinds = {"ANIMATION"}


class TSUMUGI_OT_export_clip(_ExportBase, bpy.types.Operator):
    """Write only the selected clip as <Base>_<Clip>.anm.fbx (even when it is not checked)"""
    bl_idname = "tsumugi.export_clip"
    bl_label = "Export This Clip"
    kinds = {"ANIMATION"}

    @classmethod
    def poll(cls, context):
        arm = find_armature(context.active_object)
        return arm is not None and 0 <= arm.tsumugi.clip_index < len(arm.tsumugi.clips)

    def specs(self, arm):
        return [clip_spec(arm, arm.tsumugi.clip_index)]


classes = (TSUMUGI_OT_export_all, TSUMUGI_OT_export_model, TSUMUGI_OT_export_skeleton, TSUMUGI_OT_export_animation, TSUMUGI_OT_export_clip)


def register():
    for c in classes:
        bpy.utils.register_class(c)


def unregister():
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
