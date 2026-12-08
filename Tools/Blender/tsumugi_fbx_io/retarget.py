# ==========================================================================
# アニメーションの付け替え (BA3) : 読み込んだ .anm.fbx のアーマチュア (src) の動きを、今あるアーマチュア (dst) の新しいアクションに焼く
#   .anm.fbx にはバインドの姿勢が無いので、Blender で読むと「書き出した時の姿勢」が src の休みの姿勢になる。
#   src のアクションを dst にそのまま付けると骨の基準がずれる (Girl で 70 cm) → 骨の世界の姿勢を写す
#
#   毎フレーム src だけを計算して (frame_set)、骨ごとに
#     M_b (dst のアーマチュアの空間) = dst の世界⁻¹ × src の世界 × src の骨の姿勢 (アーマチュアの空間)
#     dst の骨の matrix_basis = 休みの相対⁻¹ × M_親⁻¹ × M_b   (休みの相対 = 親の matrix_local⁻¹ × 自分の matrix_local)
#   と数式で出す (dst を毎回計算し直さないので速い。骨 22 本 × 32 フレームで 0.1 秒ほど)
#   回転は dst の骨 / 物の回し方 (四元数 / オイラー) のまま書く (軸と角度だけは四元数に変える)
#   前提 : dst の骨は「親の回転 / 大きさを全部受け継ぐ」(Blender / FBX の既定)。src に無い骨は休みの姿勢のまま
#   src の物 (アーマチュア) 自体が動くなら、dst の物の 位置 / 回転 / 大きさ にも焼く (根の動き)
#   時間 : src は読んだファイルの fps のフレーム。dst はシーンの fps で、秒が同じになるように取り直す
#          dst のアクションはいつも 1 フレーム目から (Blender の書き出しはフレームの番号のままの時間を書くので、読むと 2 や 8 から始まる)
# ==========================================================================
import re

import bpy
from mathutils import Matrix, Quaternion

_BONE_PATH = re.compile(r'^pose\.bones\[')


def _fcurves(action):
    from .export_ops import action_fcurves
    return list(action_fcurves(action))


def has_object_motion(action):
    """骨ではない (物の) 位置 / 回転 / 大きさ の曲線があるか"""
    return any(not _BONE_PATH.match(fc.data_path) and fc.data_path in ("location", "rotation_euler", "rotation_quaternion", "scale")
               for fc in _fcurves(action))


def _new_layered_action(name, dst):
    """dst 用のスロットを持つ新しいアクション (4.4 からの形) と、その channelbag"""
    action = bpy.data.actions.new(name)
    slot = action.slots.new("OBJECT", dst.name)
    strip = action.layers.new("Layer").strips.new(type="KEYFRAME")
    return action, slot, strip.channelbag(slot, ensure=True)


def _write(bag, data_path, group, columns, frames):
    """columns[i] = 値の列 (フレームごと) → F カーブ (直線で補う)"""
    for index, values in enumerate(columns):
        fc = bag.fcurves.new(data_path, index=index, group_name=group)
        fc.keyframe_points.add(len(frames))
        co = [0.0] * (2 * len(frames))
        co[0::2] = frames
        co[1::2] = values
        fc.keyframe_points.foreach_set("co", co)
        fc.keyframe_points.foreach_set("interpolation", [bpy.types.Keyframe.bl_rna.properties["interpolation"].enum_items["LINEAR"].value] * len(frames))
        fc.update()


def _write_rotation(bag, prefix, mode, group, quats, frames):
    """回転 : 骨 / 物の回し方のまま書く (四元数ならそのまま、オイラーならその順番で、前のフレームに近い角度に)"""
    path = (prefix + "." if prefix else "")
    if mode == "QUATERNION":
        _write(bag, path + "rotation_quaternion", group, quats, frames)
        return
    eul, prev = ([], [], []), None
    for k in range(len(frames)):
        q = Quaternion([quats[i][k] for i in range(4)])
        e = q.to_euler(mode, prev) if prev is not None else q.to_euler(mode)
        prev = e
        for i in range(3):
            eul[i].append(e[i])
    _write(bag, path + "rotation_euler", group, eul, frames)


def retarget(context, src, dst, name, src_fps):
    """src の今のアクションを dst の新しいアクション name に焼く。戻り値 = (アクション, スロット, 始め, 終わり, 注意)"""
    scene = context.scene
    src_action = src.animation_data.action
    warnings = []
    src_start, src_end = src_action.frame_range
    scene_fps = scene.render.fps / scene.render.fps_base
    duration = (src_end - src_start) / src_fps
    count = max(1, int(round(duration * scene_fps))) + 1
    start = 1
    frames = [float(start + k) for k in range(count)]

    names = [b.name for b in dst.data.bones]   # 親から順
    matched = [n for n in names if n in src.pose.bones]
    missing = [n for n in names if n not in src.pose.bones]
    unused = [b.name for b in src.data.bones if b.name not in dst.data.bones]
    if not matched:
        raise ValueError(f"no bone of '{dst.name}' is in the file")
    if missing:
        warnings.append(f"{len(missing)} bones are not in the file (kept in the rest pose): {', '.join(missing[:5])}{' ...' if len(missing) > 5 else ''}")
    if unused:
        warnings.append(f"{len(unused)} bones of the file are not in '{dst.name}' (ignored): {', '.join(unused[:5])}{' ...' if len(unused) > 5 else ''}")

    bones = dst.data.bones
    rest_rel_inv = {}
    for b in bones:
        rel = b.parent.matrix_local.inverted() @ b.matrix_local if b.parent else b.matrix_local.copy()
        rest_rel_inv[b.name] = rel.inverted()
    object_motion = has_object_motion(src_action)
    parent_inv = Matrix.Identity(4)
    if dst.parent is not None:
        parent_inv = (dst.parent.matrix_world @ dst.matrix_parent_inverse).inverted()
    dst_world_inv = dst.matrix_world.inverted()

    loc = {n: ([], [], []) for n in names}
    rot = {n: ([], [], [], []) for n in names}
    scl = {n: ([], [], []) for n in names}
    obj_loc, obj_rot, obj_scl = ([], [], []), ([], [], [], []), ([], [], [])
    prev_q = {}
    prev_obj = None
    saved = (scene.frame_current, scene.frame_subframe)
    try:
        for k in range(count):
            t = k / scene_fps
            f = src_start + t * src_fps
            fi = int(f // 1)
            scene.frame_set(fi, subframe=f - fi)
            src_world = src.matrix_world.copy()
            to_dst = Matrix.Identity(4) if object_motion else dst_world_inv @ src_world
            if object_motion:
                l, q, s = (parent_inv @ src_world).decompose()
                if prev_obj is not None and prev_obj.dot(q) < 0:
                    q.negate()
                prev_obj = q
                for i in range(3):
                    obj_loc[i].append(l[i]); obj_scl[i].append(s[i])
                for i in range(4):
                    obj_rot[i].append(q[i])
            pose = {}
            for n in names:
                b = bones[n]
                if n in src.pose.bones:
                    m = to_dst @ src.pose.bones[n].matrix
                else:
                    rel = rest_rel_inv[n].inverted()
                    m = pose[b.parent.name] @ rel if b.parent else rel
                pose[n] = m
                basis = rest_rel_inv[n] @ (pose[b.parent.name].inverted() @ m if b.parent else m)
                l, q, s = basis.decompose()
                if n in prev_q and prev_q[n].dot(q) < 0:   # 四元数は前のフレームと同じ側 (補う時に遠回りしない)
                    q.negate()
                prev_q[n] = q
                for i in range(3):
                    loc[n][i].append(l[i]); scl[n][i].append(s[i])
                for i in range(4):
                    rot[n][i].append(q[i])
    finally:
        scene.frame_set(saved[0], subframe=saved[1])

    action, slot, bag = _new_layered_action(name, dst)
    for n in names:
        if n not in src.pose.bones:
            continue
        pb = dst.pose.bones[n]
        if pb.rotation_mode == "AXIS_ANGLE":   # 軸と角度は曲線にしにくいので四元数にする (ここだけ骨の設定を変える)
            pb.rotation_mode = "QUATERNION"
        p = f'pose.bones["{bpy.utils.escape_identifier(n)}"]'
        _write(bag, p + ".location", n, loc[n], frames)
        _write_rotation(bag, p, pb.rotation_mode, n, rot[n], frames)
        _write(bag, p + ".scale", n, scl[n], frames)
    if object_motion:
        if dst.rotation_mode == "AXIS_ANGLE":
            dst.rotation_mode = "QUATERNION"
        _write(bag, "location", "Object Transforms", obj_loc, frames)
        _write_rotation(bag, "", dst.rotation_mode, "Object Transforms", obj_rot, frames)
        _write(bag, "scale", "Object Transforms", obj_scl, frames)
    end = int(frames[-1])
    action.use_frame_range = True
    action.frame_start, action.frame_end = start, max(end, start + 1)
    if abs(src_fps - scene_fps) > 1e-3:
        warnings.append(f"the file is {src_fps:g} fps and the scene is {scene_fps:g} fps : resampled to {count} frames (same length in seconds)")
    return action, slot, start, max(end, start + 1), warnings
