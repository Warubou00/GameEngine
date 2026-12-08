# ==========================================================================
# BA1 / BA2 のテスト (Blender のバックグラウンドで動かす) : 骨 3 本 (+ 変形しない骨) + スキンのメッシュ + アクション 2 本を作り、
#   アドオンで書き出して、Blender で計算した頂点の世界の位置 (エンジンの空間) を expected_<クリップ>.json に書く。
#   FbxCheck expect がエンジンの読み込みで比べる
#   blender -b --factory-startup -P export_synthetic.py -- <出力のフォルダ>
#   Blender (右手系 Z 上) → エンジン (左手系 Y 上) : (x, y, z) → (x, z, y)   (前 -Z / 上 Y で書いた時)
#   BA2 : クリップの一覧 (全体 / 別のアクション / 範囲で切り出し / チェックを外した物)、NLA を混ぜない、名前の重複はエラー、
#         書き出しの後に 今のアクション / スロット / NLA / シーンの名前 が元に戻る
# ==========================================================================
import json
import math
import os
import sys

import bpy
from mathutils import Quaternion

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                    # noqa: E402
from tsumugi_fbx_io import export_ops                    # noqa: E402

OUT = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
os.makedirs(OUT, exist_ok=True)
failures = []


def expect(ok, what):
    print(("ok   : " if ok else "FAIL : ") + what)
    if not ok:
        failures.append(what)


def to_engine(v):
    return [v.x, v.z, v.y]


def key_action(arm, name, keys):
    """keys = [(フレーム, Spine の Y 回転 (度), Spine の上への移動, Arm の回転の軸, Arm の回転 (度))]"""
    action = bpy.data.actions.new(name)
    export_ops.assign_action(arm, action)
    pose = arm.pose.bones
    for frame, spine_deg, spine_up, arm_axis, arm_deg in keys:
        pose["Spine"].rotation_quaternion = Quaternion((0, 1, 0), math.radians(spine_deg))
        pose["Spine"].location = (0, spine_up, 0)
        pose["Arm"].rotation_quaternion = Quaternion(arm_axis, math.radians(arm_deg))
        for pb, path in ((pose["Spine"], "rotation_quaternion"), (pose["Spine"], "location"), (pose["Arm"], "rotation_quaternion")):
            pb.keyframe_insert(path, frame=frame)
    return action


def build():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.render.fps = 24
    # アーマチュア : Root (上へ) → Spine (上へ) → Arm (+X へ。向きが親と違う骨)。物にも位置と回転を付ける
    arm_data = bpy.data.armatures.new("RigData")
    arm = bpy.data.objects.new("Rig", arm_data)
    scene.collection.objects.link(arm)
    arm.location = (0.5, -0.25, 0.1)
    arm.rotation_euler = (0, 0, math.radians(30))
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    root = arm_data.edit_bones.new("Root"); root.head = (0, 0, 0); root.tail = (0, 0, 0.5)
    spine = arm_data.edit_bones.new("Spine"); spine.head = (0, 0, 0.5); spine.tail = (0, 0, 1.5); spine.parent = root; spine.use_connect = True
    armb = arm_data.edit_bones.new("Arm"); armb.head = (0, 0, 1.5); armb.tail = (1, 0, 1.5); armb.parent = spine; armb.roll = math.radians(20)
    ctrl = arm_data.edit_bones.new("Ctrl_IK"); ctrl.head = (1, 1, 0); ctrl.tail = (1, 1, 0.3); ctrl.use_deform = False
    bpy.ops.object.mode_set(mode="OBJECT")

    # メッシュ : 点ごとに重みが分かっている小さな形 (2 本 / 3 本に分けた点もある)
    verts = [(0, 0, 0.2), (0.2, 0, 1.0), (0.8, 0, 1.5), (0.5, 0.1, 1.5), (0.3, -0.2, 1.4), (-0.2, 0, 0.6)]
    faces = [(0, 1, 5), (1, 3, 4), (1, 2, 3), (2, 4, 3)]
    me = bpy.data.meshes.new("BodyMesh")
    me.from_pydata([(x + 0.5, y - 0.25, z + 0.1) for x, y, z in verts], [], faces)   # 世界でアーマチュアの近くに
    body = bpy.data.objects.new("Body", me)
    scene.collection.objects.link(body)
    body.parent = arm
    body.matrix_parent_inverse = arm.matrix_world.inverted()
    groups = {n: body.vertex_groups.new(name=n) for n in ("Root", "Spine", "Arm")}
    weights = [{"Root": 1}, {"Spine": 1}, {"Arm": 1}, {"Spine": 0.5, "Arm": 0.5}, {"Root": 0.2, "Spine": 0.3, "Arm": 0.5}, {"Root": 0.6, "Spine": 0.4}]
    for i, w in enumerate(weights):
        for n, value in w.items():
            groups[n].add([i], value, "REPLACE")
    mod = body.modifiers.new("Armature", "ARMATURE")
    mod.object = arm

    arm.animation_data_create()
    for pb in arm.pose.bones:
        pb.rotation_mode = "QUATERNION"
    # アクション 1 : Wave (1 〜 25 = 1 秒)。アクション 2 : Bend (1 〜 13)。最後に付けた Wave が今のアクション
    bend = key_action(arm, "Bend", [(1, 0, 0, (1, 0, 0), 0), (7, -40, 0.05, (1, 0, 0), 45), (13, -10, 0.2, (1, 0, 0), 80)])
    wave = key_action(arm, "Wave", [(1, 0, 0, (0, 0, 1), 0), (13, 25, 0.1, (0, 0, 1), 60), (25, 10, 0.0, (0, 0, 1), 120)])
    arm.tsumugi.base_name = "Synth"
    arm.tsumugi.export_dir = OUT
    return arm, body, wave, bend


def world_points(body, frame):
    scene = bpy.context.scene
    scene.frame_set(frame)
    dg = bpy.context.evaluated_depsgraph_get()
    ev = body.evaluated_get(dg)
    return [to_engine(ev.matrix_world @ v.co) for v in ev.data.vertices]


def write_expected(arm, body, clip, action, start, end):
    """クリップの期待値 : 休みの姿勢と、範囲の中のフレームの頂点 (アクションだけ、NLA 無し)"""
    ad = arm.animation_data
    prev = (ad.action, ad.action_slot, ad.use_nla)
    export_ops.assign_action(arm, action)
    ad.use_nla = False
    scene = bpy.context.scene
    fps = scene.render.fps / scene.render.fps_base
    arm.data.pose_position = "REST"
    meshes = {"Body": {"rest": world_points(body, start)}}
    arm.data.pose_position = "POSE"
    frames = []
    for frame in sorted({start, start + (end - start) // 4, (start + end) // 2, end - 1, end}):
        key = f"f{frame}"
        meshes["Body"][key] = world_points(body, frame)
        frames.append({"key": key, "seconds": (frame - start) / fps})
    expected = {"clip": clip, "fps": fps, "duration": (end - start) / fps, "bones": ["Rig", "Root", "Spine", "Arm"],
                "frames": frames, "meshes": meshes}
    with open(os.path.join(OUT, f"expected_{clip}.json"), "w", encoding="utf-8") as f:
        json.dump(expected, f, indent=1)
    ad.action = prev[0]
    if prev[1] is not None:
        ad.action_slot = prev[1]
    ad.use_nla = prev[2]


def state(ctx, arm):
    scene = ctx.scene
    ad = arm.animation_data
    return (scene.name, scene.frame_start, scene.frame_end, scene.frame_current, arm.data.pose_position,
            ctx.view_layer.objects.active.name, sorted(o.name for o in ctx.view_layer.objects if o.select_get()),
            ad.action.name if ad.action else None, ad.action_slot.identifier if ad.action_slot else None, ad.use_nla)


def main():
    tsumugi_fbx_io.register()
    arm, body, wave, bend = build()
    ctx = bpy.context
    scene = ctx.scene

    # ---- BA1 : 一覧が空 = 今のアクション (Wave) 1 本
    errors, warnings = export_ops.check(arm, {"MODEL", "SKELETON", "ANIMATION"}, ctx.view_layer)
    expect(not errors, f"no check errors ({errors})")
    scene.frame_start, scene.frame_end = 5, 100
    scene.frame_set(7)
    ctx.view_layer.objects.active = body
    body.select_set(True)
    before = state(ctx, arm)
    written, warnings = export_ops.export_kinds(ctx, arm, {"MODEL", "SKELETON", "ANIMATION"})
    names = [os.path.basename(p) for p in written]
    expect(names == ["Synth.mod.fbx", "Synth.skl.fbx", "Synth_Wave.anm.fbx"], f"BA1 file names {names}")
    expect(state(ctx, arm) == before, f"BA1 state restored {before} -> {state(ctx, arm)}")

    # ---- BA2 : クリップの一覧
    ctx.view_layer.objects.active = arm
    bpy.ops.tsumugi.clip_add_all()
    clips = arm.tsumugi.clips
    expect([c.name for c in clips] == ["Bend", "Wave"], f"add all actions -> {[c.name for c in clips]}")
    bpy.ops.tsumugi.clip_add_all()
    expect(len(clips) == 2, "add all actions twice does not duplicate")
    # 範囲で切り出し : Wave の 7 〜 19
    bpy.ops.tsumugi.clip_add()   # 今のアクション (Wave)
    mid = clips[-1]
    mid.name = "WaveMid"
    mid.use_custom_range = True
    mid.frame_start, mid.frame_end = 7, 19
    # チェックを外したクリップ (書かない)
    bpy.ops.tsumugi.clip_add()
    clips[-1].name = "Skip"
    clips[-1].action = bend
    clips[-1].export = False
    # 並べ替え : WaveMid を一番上へ
    arm.tsumugi.clip_index = 2
    bpy.ops.tsumugi.clip_move(direction="UP")
    bpy.ops.tsumugi.clip_move(direction="UP")
    expect([c.name for c in clips] == ["WaveMid", "Bend", "Wave", "Skip"], f"move -> {[c.name for c in clips]}")
    expect(arm.tsumugi.clip_index == 0, "active clip follows the move")

    # NLA に Bend を置く (混ざると Wave の値が変わる → 期待値と合わなくなる)。今のアクションは Bend にしておく
    track = arm.animation_data.nla_tracks.new()
    track.strips.new("BendStrip", 1, bend)
    export_ops.assign_action(arm, bend)
    arm.animation_data.use_nla = True

    specs = export_ops.clip_specs(arm)
    expect([(s.name, s.start, s.end) for s in specs] == [("WaveMid", 7, 19), ("Bend", 1, 13), ("Wave", 1, 25)],
           f"clip specs {[(s.name, s.start, s.end) for s in specs]}")
    before = state(ctx, arm)
    written, warnings = export_ops.export_kinds(ctx, arm, {"ANIMATION"})
    names = [os.path.basename(p) for p in written]
    expect(names == ["Synth_WaveMid.anm.fbx", "Synth_Bend.anm.fbx", "Synth_Wave.anm.fbx"], f"BA2 file names {names}")
    expect(not os.path.exists(os.path.join(OUT, "Synth_Skip.anm.fbx")), "unchecked clip is not written")
    expect(state(ctx, arm) == before, f"BA2 state restored {before} -> {state(ctx, arm)}")

    # 1 本だけ (チェックを外していても書く)
    arm.tsumugi.clip_index = 3
    bpy.ops.tsumugi.export_clip()
    expect(os.path.exists(os.path.join(OUT, "Synth_Skip.anm.fbx")), "export this clip writes an unchecked clip")
    os.remove(os.path.join(OUT, "Synth_Skip.anm.fbx"))

    # 期待値
    write_expected(arm, body, "WaveMid", wave, 7, 19)
    write_expected(arm, body, "Bend", bend, 1, 13)
    write_expected(arm, body, "Wave", wave, 1, 25)

    # ---- 確認 (エラー / 注意)
    clips[3].export = True
    clips[3].name = "wave"   # Wave とファイル名がぶつかる (大文字小文字は区別しない)
    errors, _ = export_ops.check(arm, {"ANIMATION"}, ctx.view_layer)
    expect(any("same file" in e for e in errors), f"duplicate clip names are an error ({errors})")
    try:
        export_ops.export_kinds(ctx, arm, {"ANIMATION"})
        expect(False, "export with errors raises")
    except export_ops.ExportError:
        expect(True, "export with errors raises (nothing written)")
    clips[3].name = "Skip"
    clips[3].action = None
    errors, _ = export_ops.check(arm, {"ANIMATION"}, ctx.view_layer)
    expect(any("has no action" in e for e in errors), f"a clip without an action is an error ({errors})")
    clips[3].export = False
    other = bpy.data.actions.new("Other")   # この骨を動かさないアクション
    clips[3].action = other
    clips[3].export = True
    _, warnings = export_ops.check(arm, {"ANIMATION"}, ctx.view_layer)
    expect(any("moves no bone" in w for w in warnings), f"an action without bone curves is a warning ({warnings})")
    clips[3].export = False
    for c in clips:
        c.export = False
    errors, _ = export_ops.check(arm, {"ANIMATION"}, ctx.view_layer)
    expect(any("No clip is checked" in e for e in errors), f"no checked clip is an error ({errors})")
    for c in clips:
        c.export = True
    clips[3].export = False
    # 消す
    arm.tsumugi.clip_index = 3
    bpy.ops.tsumugi.clip_remove()
    expect(len(clips) == 3 and arm.tsumugi.clip_index == 2 and "Other" in bpy.data.actions, "remove keeps the action")
    # 見る : アクションとシーンの範囲を付ける
    arm.tsumugi.clip_index = 0
    bpy.ops.tsumugi.clip_preview()
    expect(arm.animation_data.action == wave and (scene.frame_start, scene.frame_end) == (7, 19), "preview sets the action and range")

    # ---- 5 本以上の重みは注意 (点 4 は 3 本 → 骨を 2 本足して 5 本に)
    for extra in ("X1", "X2"):
        bpy.context.view_layer.objects.active = arm
        bpy.ops.object.mode_set(mode="EDIT")
        b = arm.data.edit_bones.new(extra); b.head = (0, 0, 0); b.tail = (0, 0.1, 0)
        bpy.ops.object.mode_set(mode="OBJECT")
        body.vertex_groups.new(name=extra).add([4], 0.1, "REPLACE")
    _, warnings = export_ops.check(arm, {"MODEL"}, ctx.view_layer)
    expect(any("more than 4" in w for w in warnings), f"warning for 5 influences ({warnings})")

    # ---- 画面 : バックグラウンドでは描けないので、layout の代わりの物で draw を通す (属性の書き間違いを見つける)
    from tsumugi_fbx_io import ui
    labels = []

    class FakeLayout:
        def __getattr__(self, name):
            if name in ("column", "row", "box"):
                return lambda *a, **k: FakeLayout()
            if name == "separator":
                return lambda *a, **k: None
            if name == "label":
                return lambda text="", **k: labels.append(text)
            if name == "prop":
                def prop(data, attr, **k):
                    if not hasattr(data, attr):
                        failures.append(f"panel: no property {attr}")
                return prop
            if name == "operator":
                def op(idname, **k):
                    mod, fn = idname.split(".")
                    if not hasattr(getattr(bpy.ops, mod), fn):
                        failures.append(f"panel: no operator {idname}")
                    return FakeLayout()
                return op
            if name == "template_list":
                def tl(list_type, list_id, data, prop, active_data, active_prop, **k):
                    if not hasattr(bpy.types, list_type) or not hasattr(data, prop) or not hasattr(active_data, active_prop):
                        failures.append(f"panel: bad template_list {list_type} {prop} {active_prop}")
                return tl
            raise AttributeError(name)

        def __setattr__(self, name, value):
            pass

    class FakeContext:
        active_object = body

    ui.TSUMUGI_PT_export.draw(type("P", (), {"layout": FakeLayout(), "draw_clips": ui.TSUMUGI_PT_export.draw_clips, "draw_import": ui.TSUMUGI_PT_export.draw_import})(), FakeContext())
    expect({"Synth_WaveMid.anm.fbx", "Synth_Bend.anm.fbx", "Synth_Wave.anm.fbx"} <= set(labels), f"panel lists the clip files ({labels})")
    for i, c in enumerate(clips):
        ui.TSUMUGI_UL_clips.draw_item(None, ctx, FakeLayout(), arm.tsumugi, c, 0, arm.tsumugi, "clip_index", i)
    expect("7-19" in labels, f"clip list shows the range ({labels})")

    # ---- BA4 : チェックの画面と直すボタン
    from tsumugi_fbx_io import check_ops
    ctx.view_layer.objects.active = arm
    props = arm.tsumugi
    expect(props.checked, "export stored the check results")   # 上の Export This Clip (operator) が結果を残した
    bpy.ops.tsumugi.check()
    expect(props.checked and any(r.fix == "INFLUENCES" for r in props.check_results),
           f"check lists the 5-influence warning with a fix ({[(r.level, r.text, r.fix) for r in props.check_results]})")
    bpy.ops.tsumugi.fix(fix="INFLUENCES")
    expect(not any(r.fix == "INFLUENCES" for r in props.check_results), "fix influences removes the warning")
    deform = {b.name for b in arm.data.bones if b.use_deform}
    idx = {g.index for g in body.vertex_groups if g.name in deform}
    w = [g.weight for g in body.data.vertices[4].groups if g.group in idx and g.weight > 0]
    expect(len(w) <= 4 and abs(sum(w) - 1) < 1e-4, f"vertex 4 : {len(w)} weights, sum {sum(w):.4f}")
    body.name = "Bo#dy"
    bpy.ops.tsumugi.check()
    expect(any(r.level == "ERROR" and r.fix == "PART_NAME" for r in props.check_results), "'#' in a part name is an error with a fix")
    try:   # エラーで止まり、結果を画面に残す (ERROR の report は Python からだと RuntimeError になる)
        result = bpy.ops.tsumugi.export_model()
    except RuntimeError:
        result = {"CANCELLED"}
    expect(result == {"CANCELLED"} and not os.path.exists(os.path.join(OUT, "Synth.mod.fbx.tmp")) and any(r.fix == "PART_NAME" for r in props.check_results), f"export stops on the error ({result})")
    bpy.ops.tsumugi.fix(fix="PART_NAME")
    expect(body.name == "Bo_dy" and not any(r.level == "ERROR" for r in props.check_results), f"fix part name -> {body.name}")
    # チェックの画面
    labels.clear()
    ui.TSUMUGI_PT_check.draw(type("P", (), {"layout": FakeLayout()})(), FakeContext())
    props.check_results.add().text = "x" * 100   # 長い文は折る (エラーにならない)
    labels.clear()
    ui.TSUMUGI_PT_check.draw(type("P", (), {"layout": FakeLayout()})(), FakeContext())
    expect(labels.count("x" * 42) >= 2, f"long check text is wrapped ({labels})")
    props.check_results.clear()
    labels.clear()
    ui.TSUMUGI_PT_check.draw(type("P", (), {"layout": FakeLayout()})(), FakeContext())
    expect("No problems" in labels, f"check panel says no problems ({labels})")
    props.checked = False
    labels.clear()
    ui.TSUMUGI_PT_check.draw(type("P", (), {"layout": FakeLayout()})(), FakeContext())
    expect("Not checked yet" in labels, "check panel says not checked yet")
    expect(check_ops.check_kinds(arm) == {"MODEL", "SKELETON", "ANIMATION"}, "check looks at the clips too")

    tsumugi_fbx_io.unregister()
    print("BLENDER_TEST", "FAIL" if failures else "PASS", failures)


try:
    main()
except Exception as e:   # バックグラウンドでも分かるように
    import traceback
    traceback.print_exc()
    print("BLENDER_TEST FAIL", e)
