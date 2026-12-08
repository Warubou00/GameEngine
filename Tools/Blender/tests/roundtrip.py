# ==========================================================================
# BA1 / BA3 のテスト : 今ある .mod.fbx / .anm.fbx をアドオンの読み込み (import_ops) で読み、アドオンで書き出し直す
#   FbxCheck compare が元の物と比べる
#   blender -b --factory-startup -P roundtrip.py -- <元の mod> <元の anm> <出力のフォルダ> <名前> <クリップ名>
#   (BA1 ではテストの中に付け替え (retarget) を書いていた。BA3 からはアドオンの物を使う)
# ==========================================================================
import os
import sys

import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                    # noqa: E402
from tsumugi_fbx_io import export_ops, import_ops        # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
MOD, ANM, OUT, BASE, CLIP = args[0], args[1], os.path.abspath(args[2]), args[3], args[4]


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    ctx = bpy.context
    objects, arm, warnings = import_ops.import_model(ctx, MOD)
    print("model", [o.name for o in objects], "warnings", warnings)
    clip, warnings = import_ops.import_animation(ctx, arm, ANM)
    print("clip", clip.name, clip.frame_start, clip.frame_end, "warnings", warnings)
    clip.name = CLIP
    arm.tsumugi.base_name = BASE
    arm.tsumugi.export_dir = OUT
    arm.tsumugi.deform_only = False   # 元のファイルと骨を揃える
    written, warnings = export_ops.export_kinds(ctx, arm, {"MODEL", "SKELETON", "ANIMATION"})
    print("written", [os.path.basename(p) for p in written], "warnings", warnings)
    tsumugi_fbx_io.unregister()
    print("BLENDER_TEST PASS")


try:
    main()
except Exception as e:
    import traceback
    traceback.print_exc()
    print("BLENDER_TEST FAIL", e)
