# ==========================================================================
# TS6 : 見本の Girl の顔の影を焼く手順 (テストの全体には入れない。Package の Girl は git に無い)
#   blender -b --factory-startup -P toon_girl_face.py -- <Girl.mod.fbx> <出力のフォルダ (Girl_Textures)>
#   Import (TS3 で分けた Face / Skin / Hair / Eye / Cloth の枠) → 名前で部位の印を付ける → Bake Face Shadow (Smooth 0.6 / Blur 4 / 512)
# ==========================================================================
import os
import sys

import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                       # noqa: E402
from tsumugi_fbx_io import face_shadow, import_ops, toon_parts   # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
SRC, OUT = os.path.abspath(args[0]), os.path.abspath(args[1])


def main():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    ctx = bpy.context
    objects, arm, warnings = import_ops.import_model(ctx, SRC)
    obj = next(o for o in objects if o.type == "MESH")
    for slot in obj.material_slots:
        m = slot.material
        name = m.name.split(".")[0] if m is not None else ""
        if name in toon_parts.PARTS:
            m[toon_parts.TAG] = name
    print("parts", toon_parts.counts_text(obj))
    png, info = face_shadow.write(obj, obj.tsumugi_toon, OUT)
    print("face", png, info)
    print("BLENDER_TEST PASS")


main()
