# ==========================================================================
# HB2 のテスト : 髪のボーンと重みを付けた合成の髪をアドオンで書き出し、Blender で曲げた頂点の位置を expected_Sway.json に書く
#   FbxCheck expect がエンジンの読み込み (スキン) で比べる (1 mm 以内)
#   blender -b --factory-startup -P hair_export.py -- <出力のフォルダ>
#   アニメーション Sway : Head を回し、髪の骨を毛束ごとに違う向きに曲げる (1 〜 25 フレーム)
# ==========================================================================
import json
import math
import os
import sys

import bpy
from mathutils import Euler

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.dirname(HERE))
import hair_synthetic                               # noqa: E402
from tsumugi_fbx_io import export_ops, hair_ops    # noqa: E402

OUT = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
os.makedirs(OUT, exist_ok=True)


def to_engine(v):
    return [v.x, v.z, v.y]


def world_points(obj, frame):
    bpy.context.scene.frame_set(frame)
    dg = bpy.context.evaluated_depsgraph_get()
    ev = obj.evaluated_get(dg)
    return [to_engine(ev.matrix_world @ v.co) for v in ev.data.vertices]


def main():
    arm, hair = hair_synthetic.make_scene()
    ctx = bpy.context
    scene = ctx.scene
    scene.render.fps = 24
    r = hair_synthetic.run(hair)
    print("generate", {k: v for k, v in r.items() if k != "armature"})
    ident = hair.tsumugi_hair.hair_id
    chains = hair_ops.bone_chains(arm, ident)

    # Sway
    action = bpy.data.actions.new("Sway")
    arm.animation_data_create()
    export_ops.assign_action(arm, action)
    pose = arm.pose.bones
    keyed = [pose["Head"]] + [pose[b.name] for ch in chains for b in ch]
    for pb in keyed:
        pb.rotation_mode = "XYZ"
    for frame, k in ((1, 0.0), (13, 1.0), (25, -0.6)):
        pose["Head"].rotation_euler = Euler((0.0, math.radians(15) * k, math.radians(25) * k))
        for ci, ch in enumerate(chains):
            for j, b in enumerate(ch):
                pose[b.name].rotation_euler = Euler((math.radians(12 + ci) * k, 0.0, math.radians(5 * j) * k))
        for pb in keyed:
            pb.keyframe_insert("rotation_euler", frame=frame)

    props = arm.tsumugi
    props.base_name = "HairTest"
    props.export_dir = OUT
    props.clip_name = "Sway"
    written, warnings = export_ops.export_kinds(ctx, arm, {"MODEL", "SKELETON", "ANIMATION"})
    print("written", [os.path.basename(p) for p in written], "warnings", warnings)

    # 期待値 (export_synthetic.write_expected と同じ形)
    fps = scene.render.fps / scene.render.fps_base
    arm.data.pose_position = "REST"
    meshes = {"Hair": {"rest": world_points(hair, 1)}}
    arm.data.pose_position = "POSE"
    frames = []
    for frame in (1, 7, 13, 19, 25):
        key = f"f{frame}"
        meshes["Hair"][key] = world_points(hair, frame)
        frames.append({"key": key, "seconds": (frame - 1) / fps})
    bones = ["Rig", "Root", "Head"] + [chains[0][0].name, chains[-1][-1].name]
    expected = {"clip": "Sway", "fps": fps, "duration": 24 / fps, "bones": bones, "frames": frames, "meshes": meshes}
    with open(os.path.join(OUT, "expected_Sway.json"), "w", encoding="utf-8") as f:
        json.dump(expected, f, indent=1)
    print("BLENDER_TEST PASS" if len(written) == 3 else "BLENDER_TEST FAIL written")


try:
    main()
except Exception as e:
    import traceback
    traceback.print_exc()
    print("BLENDER_TEST FAIL", e)
