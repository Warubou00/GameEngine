# ==========================================================================
# BA3 のテスト (Blender のバックグラウンド) : export_synthetic.py が書いた Synth の FBX をアドオンで読み込み、書き出し直す
#   FbxCheck compare が 元 (synth) と 書き直し (out) を比べる
#   blender -b --factory-startup -P import_synthetic.py -- <synth のフォルダ> <出力のフォルダ>
#   確かめる事 : 名前 / 書き出し先 / シーンの fps が戻る / クリップ名と範囲 / 一時的に読んだ物が残らない / 読み直しで入れ替わる /
#               fps が違うシーンでは秒を合わせて取り直す / ファイルに無い骨は注意 / 選択が戻る
# ==========================================================================
import os
import shutil
import sys

import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                    # noqa: E402
from tsumugi_fbx_io import export_ops, import_ops        # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
SRC, OUT = os.path.abspath(args[0]), os.path.abspath(args[1])
os.makedirs(OUT, exist_ok=True)
failures = []


def expect(ok, what):
    print(("ok   : " if ok else "FAIL : ") + what)
    if not ok:
        failures.append(what)


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    ctx = bpy.context
    scene = ctx.scene
    scene.render.fps = 60   # ファイル (24) と違う値 : モデルを読んでも変わらない事

    # ---- モデル
    objects, arm, warnings = import_ops.import_model(ctx, os.path.join(SRC, "Synth.mod.fbx"))
    expect(arm is not None and arm.type == "ARMATURE", f"model import gives an armature ({arm})")
    expect(sorted(o.type for o in objects) == ["ARMATURE", "MESH"], f"model objects {sorted((o.type, o.name) for o in objects)}")
    expect(arm.tsumugi.base_name == "Synth" and os.path.normcase(arm.tsumugi.export_dir) == os.path.normcase(SRC),
           f"base name / folder from the file ({arm.tsumugi.base_name}, {arm.tsumugi.export_dir})")
    expect(scene.render.fps == 60, f"scene fps kept after model import ({scene.render.fps})")
    expect(ctx.view_layer.objects.active == arm, "the imported armature is active")
    expect(not warnings, f"no model warnings ({warnings})")
    expect(sorted(b.name for b in arm.data.bones) == ["Arm", "Root", "Spine"], f"bones {sorted(b.name for b in arm.data.bones)}")

    # ---- アニメーション (fps を合わせてから。違う fps は後で見る)
    scene.render.fps = 24
    n_objects, n_armatures = len(bpy.data.objects), len(bpy.data.armatures)
    mesh = next(o for o in objects if o.type == "MESH")
    for o in ctx.view_layer.objects:
        o.select_set(False)
    mesh.select_set(True)
    ctx.view_layer.objects.active = mesh   # メッシュを選んでいてもそのアーマチュアへ
    result = bpy.ops.tsumugi.import_animation(directory=SRC, files=[{"name": n} for n in ("Synth_WaveMid.anm.fbx", "Synth_Bend.anm.fbx", "Synth_Wave.anm.fbx")])
    expect(result == {"FINISHED"}, f"import 3 animations {result}")
    clips = arm.tsumugi.clips
    expect([(c.name, c.frame_start, c.frame_end, c.use_custom_range) for c in clips] ==
           [("WaveMid", 1, 13, False), ("Bend", 1, 13, False), ("Wave", 1, 25, False)],
           f"clips {[(c.name, c.frame_start, c.frame_end, c.use_custom_range) for c in clips]}")
    expect(len(bpy.data.objects) == n_objects and len(bpy.data.armatures) == n_armatures, "temporary objects / armatures removed")
    expect(sorted(a.name for a in bpy.data.actions) == ["Bend", "Wave", "WaveMid"], f"actions {sorted(a.name for a in bpy.data.actions)}")
    expect(ctx.view_layer.objects.active == mesh and [o.name for o in ctx.view_layer.objects if o.select_get()] == [mesh.name], "selection restored")
    expect(export_ops.current_action(arm) is not None, "the armature got an action to show")
    expect(all(export_ops.action_bones(c.action) == {"Root", "Spine", "Arm"} for c in clips), "each clip moves the 3 bones")

    # 読み直し : 同じ名前は入れ替え (クリップは増えない、前のアクションは消える)
    old = clips[2].action
    old_name = old.name
    export_ops.assign_action(arm, clips[0].action)   # 前の Wave は誰も使っていない
    clip, warnings = import_ops.import_animation(ctx, arm, os.path.join(SRC, "Synth_Wave.anm.fbx"))
    expect(len(clips) == 3 and clip.name == "Wave" and clip.action is not None and old_name not in [c.action.name for c in clips[:2]],
           "re-import replaces the clip")
    expect(old_name not in bpy.data.actions or bpy.data.actions[old_name] == clip.action, "the old action is removed")

    # ---- 書き出し直し (FbxCheck compare が比べる)
    arm.tsumugi.export_dir = OUT
    written, warnings = export_ops.export_kinds(ctx, arm, {"MODEL", "SKELETON", "ANIMATION"})
    names = [os.path.basename(p) for p in written]
    expect(names == ["Synth.mod.fbx", "Synth.skl.fbx", "Synth_WaveMid.anm.fbx", "Synth_Bend.anm.fbx", "Synth_Wave.anm.fbx"], f"re-export {names}")

    # ---- fps が違うシーン (30) : 1 秒の Wave → 31 フレーム、書き出しは 30 fps
    scene.render.fps = 30
    copy = os.path.join(OUT, "tmp", "Synth_Wave30.anm.fbx")
    os.makedirs(os.path.dirname(copy), exist_ok=True)
    shutil.copyfile(os.path.join(SRC, "Synth_Wave.anm.fbx"), copy)
    clip, warnings = import_ops.import_animation(ctx, arm, copy)
    expect(clip.name == "Wave30" and (clip.frame_start, clip.frame_end) == (1, 31), f"30 fps clip range ({clip.name} {clip.frame_start}-{clip.frame_end})")
    expect(any("resampled" in w for w in warnings), f"fps warning ({warnings})")
    expect(scene.render.fps == 30, "scene fps kept (30)")
    written, _ = export_ops.export_kinds(ctx, arm, {"ANIMATION"}, [export_ops.clip_spec(arm, len(clips) - 1)])
    shutil.rmtree(os.path.dirname(copy))

    # ---- ファイルに無い骨 (Extra) は注意、休みの姿勢のまま
    ctx.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    b = arm.data.edit_bones.new("Extra"); b.head = (0, 0, 0); b.tail = (0, 0.2, 0); b.parent = arm.data.edit_bones["Spine"]
    bpy.ops.object.mode_set(mode="OBJECT")
    scene.render.fps = 24
    clip, warnings = import_ops.import_animation(ctx, arm, os.path.join(SRC, "Synth_Bend.anm.fbx"))
    expect(any("not in the file" in w and "Extra" in w for w in warnings), f"missing bone warning ({warnings})")
    expect(not any(fc.data_path.startswith('pose.bones["Extra"]') for fc in export_ops.action_fcurves(clip.action)),
           "no curves for the missing bone")

    # ---- エラー : アーマチュアの無いファイル / 無いファイル
    broken = os.path.join(OUT, "Broken.anm.fbx")   # FBX ではないファイル : Blender の読み込みが止まる
    with open(broken, "wb") as f:
        f.write(b"Kaydara FBX Binary  \x00\x1a\x00" + b"\x00" * 40)
    n_objects, n_actions = len(bpy.data.objects), len(bpy.data.actions)
    for path, label in ((os.path.join(SRC, "nothing.anm.fbx"), "missing file"), (broken, "broken file")):
        try:
            import_ops.import_animation(ctx, arm, path)
            expect(False, f"{label} raises")
        except import_ops.ImportError_ as e:
            expect(True, f"{label} raises ({e})")
    expect((len(bpy.data.objects), len(bpy.data.actions)) == (n_objects, n_actions), "nothing is left after a failed import")
    os.remove(broken)

    # ---- スケルトン
    objects, sk, warnings = import_ops.import_model(ctx, os.path.join(SRC, "Synth.skl.fbx"), "SKELETON")
    expect(sk is not None and [o.type for o in objects] == ["ARMATURE"] and sk.tsumugi.base_name == "Synth", f"skeleton import ({[(o.type, o.name) for o in objects]})")

    # ---- 画面 (読み込みのボタン)
    from tsumugi_fbx_io import ui
    ops = []

    class FakeLayout:
        def __getattr__(self, name):
            if name in ("column", "row", "box"):
                return lambda *a, **k: FakeLayout()
            if name == "operator":
                def op(idname, **k):
                    ops.append(idname)
                    mod, fn = idname.split(".")
                    if not hasattr(getattr(bpy.ops, mod), fn):
                        failures.append(f"panel: no operator {idname}")
                    return FakeLayout()
                return op
            return lambda *a, **k: FakeLayout()

        def __setattr__(self, name, value):
            pass

    ui.TSUMUGI_PT_export.draw_import(None, FakeLayout(), None)
    expect(ops == ["tsumugi.import_model", "tsumugi.import_skeleton", "tsumugi.import_animation"], f"import buttons {ops}")
    menu = []
    import_ops._menu_import(type("M", (), {"layout": type("L", (), {"operator": lambda self, i, **k: menu.append(i)})()})(), ctx)
    expect(len(menu) == 3, f"File > Import entries {menu}")

    tsumugi_fbx_io.unregister()
    print("BLENDER_TEST", "FAIL" if failures else "PASS", failures)


try:
    main()
except Exception as e:
    import traceback
    traceback.print_exc()
    print("BLENDER_TEST FAIL", e)
