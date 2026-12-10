# ==========================================================================
# TX のテスト (Blender のバックグラウンド) : モデルのテクスチャの書き出し / チェック / 直す / 読み込み
#   blender -b --factory-startup -P texture_synthetic.py -- <出力のフォルダ>
#   .blend は保存しない (保存していない時も動くこと)。マテリアルごとに画像の置き場所を変える :
#     MatFile    : ディスクの png (+ 法線に Blender で作った画像)
#     MatPacked  : .blend に入れた jpg (元のファイルは消す)
#     MatGone    : 読んだ後でファイルを消した png (画素だけ Blender にある)
#     MatTif     : エンジンが読めない tif (書き出しで png にする)
#     MatMissing : どこにも無い png (チェックで注意 → 書き出しに入らない → Find Textures で見つける)
#     MatMix     : 画像が Mix を通って Base Color に (チェックで注意)
#   書き出し COPY → <OUT>/copy/Synth_Textures、EMBED → <OUT>/embed (FBX の中)。expected_*.json は FbxCheck textures が使う
#   読み込み : COPY / EMBED の FBX と、テクスチャが無く <Model>_Materials/*.material.json だけある FBX
# ==========================================================================
import json
import os
import shutil
import sys

import bpy

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                                    # noqa: E402
from tsumugi_fbx_io import check_ops, export_ops, import_ops, texture_io   # noqa: E402

OUT = os.path.abspath(sys.argv[sys.argv.index("--") + 1])
SRC = os.path.join(OUT, "src")
os.makedirs(SRC, exist_ok=True)
failures = []

COLORS = {"red": (1, 0, 0), "green": (0, 1, 0), "yellow": (1, 1, 0), "purple": (0.5, 0, 1), "lost": (0, 1, 1), "gen": (0, 0, 1)}


def expect(ok, what):
    print(("ok   : " if ok else "FAIL : ") + what)
    if not ok:
        failures.append(what)


def make_file(name, color, fmt):
    img = bpy.data.images.new("tmp_" + name, 8, 8, alpha=False)
    img.pixels.foreach_set([c for _ in range(64) for c in (*color, 1.0)])
    path = os.path.join(SRC, name)
    img.filepath_raw = path
    img.file_format = fmt
    img.save()
    bpy.data.images.remove(img)
    return path


def center_color(path_or_img):
    img = bpy.data.images.load(path_or_img, check_existing=False) if isinstance(path_or_img, str) else path_or_img
    w, h = img.size
    px = list(img.pixels[((h // 2) * w + w // 2) * 4:((h // 2) * w + w // 2) * 4 + 3])
    if isinstance(path_or_img, str):
        bpy.data.images.remove(img)
    return px


def near(a, b, tol=0.06):
    return all(abs(x - y) <= tol for x, y in zip(a, b))


def material(name, img=None, normal=None, mix=False):
    m = bpy.data.materials.new(name)
    if m.node_tree is None:   # 5.x は最初からノード (use_nodes は 6.0 で無くなる)
        m.use_nodes = True
    nt = m.node_tree
    bsdf = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    if img is not None:
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = img
        if mix:
            mixn = nt.nodes.new("ShaderNodeMix")
            mixn.data_type = "RGBA"
            nt.links.new(tex.outputs["Color"], mixn.inputs[6])
            nt.links.new(mixn.outputs[2], bsdf.inputs["Base Color"])
        else:
            nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
    if normal is not None:
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = normal
        nm = nt.nodes.new("ShaderNodeNormalMap")
        nt.links.new(tex.outputs["Color"], nm.inputs["Color"])
        nt.links.new(nm.outputs["Normal"], bsdf.inputs["Normal"])
    return m


def build():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    red = bpy.data.images.load(make_file("red.png", COLORS["red"], "PNG"))
    green = bpy.data.images.load(make_file("green.jpg", COLORS["green"], "JPEG"))
    green.pack()
    os.remove(green.filepath)
    yellow = bpy.data.images.load(make_file("yellow.png", COLORS["yellow"], "PNG"))
    _ = yellow.pixels[0]   # 読んでおく
    os.remove(yellow.filepath)
    purple = bpy.data.images.load(make_file("purple.tif", COLORS["purple"], "TIFF"))
    lost = bpy.data.images.new("lost_tex.png", 4, 4)
    lost.source = "FILE"
    lost.filepath = os.path.join(SRC, "nowhere", "lost_tex.png")
    gen = bpy.data.images.new("NormalGen", 8, 8, alpha=False)
    gen.generated_color = (*COLORS["gen"], 1.0)
    mats = [material("MatFile", red, normal=gen), material("MatPacked", green), material("MatGone", yellow),
            material("MatTif", purple), material("MatMissing", lost), material("MatMix", red, mix=True)]

    arm = bpy.data.objects.new("Rig", bpy.data.armatures.new("RigData"))
    scene.collection.objects.link(arm)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    b = arm.data.edit_bones.new("Root")
    b.head, b.tail = (0, 0, 0), (0, 0, 1)
    bpy.ops.object.mode_set(mode="OBJECT")
    # 面 6 枚 (マテリアル 1 つに 1 枚)
    verts, faces = [], []
    for i in range(len(mats)):
        k = len(verts)
        verts += [(i, 0, 0), (i + 1, 0, 0), (i + 1, 0, 1), (i, 0, 1)]
        faces.append((k, k + 1, k + 2, k + 3))
    me = bpy.data.meshes.new("BodyMesh")
    me.from_pydata(verts, [], faces)
    me.uv_layers.new(name="UVMap")
    for m in mats:
        me.materials.append(m)
    for i, p in enumerate(me.polygons):
        p.material_index = i
    body = bpy.data.objects.new("Body", me)
    scene.collection.objects.link(body)
    body.parent = arm
    g = body.vertex_groups.new(name="Root")
    g.add(range(len(verts)), 1.0, "REPLACE")
    body.modifiers.new("Armature", "ARMATURE").object = arm
    arm.tsumugi.base_name = "Synth"
    return arm


def texture_items(items):
    return [(lvl, t, fix) for lvl, t, fix in items if "texture" in t or "Base Color" in t]


def main():
    tsumugi_fbx_io.register()
    arm = build()
    ctx = bpy.context
    expect(bpy.data.filepath == "", "the .blend is not saved")

    # ---- チェック
    items = texture_items(check_ops.run_check(ctx, arm))
    for it in items:
        print("       check :", it)
    fixes = sorted(f for _, _, f in items)
    expect(any("lost_tex" in t and f == texture_io.FIX_FIND for _, t, f in items), "missing file -> warning with Find Textures")
    expect(any("yellow" in t and f == texture_io.FIX_PACK for _, t, f in items), "file gone (pixels only) -> warning with Pack")
    expect(any("NormalGen" in t and f == texture_io.FIX_PACK for _, t, f in items), "generated image -> warning with Pack")
    expect(any("MatMix" in t for _, t, _ in items), "Base Color through a Mix node -> warning")
    expect(len(items) == 4, f"4 texture warnings (got {len(items)}: {fixes})")

    # ---- 書き出し 1 (COPY) : lost は入らない
    copy_dir = os.path.join(OUT, "copy")
    arm.tsumugi.export_dir = copy_dir
    before = {i.name: i.filepath_raw for i in bpy.data.images}
    written, warnings = export_ops.export_kinds(ctx, arm, {"MODEL", "SKELETON"})
    expect(any("lost_tex" in w for w in warnings), "export warns that lost_tex.png was not exported")
    expect({i.name: i.filepath_raw for i in bpy.data.images} == before, "image paths are restored after export")
    tex_dir = os.path.join(copy_dir, "Synth_Textures")
    files = sorted(os.listdir(tex_dir))
    expect(files == sorted(["red.png", "green.jpg", "yellow.png", "purple.png", "NormalGen.png"]), f"Synth_Textures = {files}")
    for name, key in (("red.png", "red"), ("green.jpg", "green"), ("yellow.png", "yellow"), ("purple.png", "purple"), ("NormalGen.png", "gen")):
        c = center_color(os.path.join(tex_dir, name))
        expect(near(c, COLORS[key]), f"{name} pixels {['%.2f' % v for v in c]} ~ {COLORS[key]}")
    mtime = os.path.getmtime(os.path.join(tex_dir, "red.png"))

    # ---- 直す : Find (書き出し先に置いた lost_tex.png を見つける) / Pack
    shutil.copy(make_file("lost_tex.png", COLORS["lost"], "PNG"), os.path.join(copy_dir, "lost_tex.png"))
    expect(check_ops.fix_find_textures(ctx, arm) == 1, "Find Textures relinks lost_tex.png")
    packed_n = check_ops.fix_pack_textures(ctx, arm)
    expect(packed_n == 2, f"Pack packs yellow + NormalGen ({packed_n})")
    items = texture_items(check_ops.run_check(ctx, arm))
    expect(len(items) == 1 and "MatMix" in items[0][1], f"after the fixes only the MatMix warning is left ({items})")

    # ---- 書き出し 2 (COPY) : 全部入る、同じ中身は書き直さない
    written, warnings = export_ops.export_kinds(ctx, arm, {"MODEL"})
    expect(not any("texture" in w for w in warnings), f"no texture warning ({warnings})")
    expect(os.path.isfile(os.path.join(tex_dir, "lost_tex.png")), "lost_tex.png is exported")
    expect(os.path.getmtime(os.path.join(tex_dir, "red.png")) == mtime, "unchanged textures are not rewritten")
    expect(not any(p.endswith("red.png") for p in written), "unchanged textures are not in the written list")
    with open(os.path.join(copy_dir, "expected_copy.json"), "w", encoding="utf-8") as f:
        json.dump({"MatFile": {"file": "red.png", "embedded": False}, "MatPacked": {"file": "green.jpg", "embedded": False},
                   "MatGone": {"file": "yellow.png", "embedded": False}, "MatTif": {"file": "purple.png", "embedded": False},
                   "MatMissing": {"file": "lost_tex.png", "embedded": False}, "MatMix": {"file": None}}, f, indent=1)

    # ---- 書き出し 3 (EMBED)
    embed_dir = os.path.join(OUT, "embed")
    arm.tsumugi.export_dir = embed_dir
    arm.tsumugi.texture_mode = "EMBED"
    export_ops.export_kinds(ctx, arm, {"MODEL"})
    expect(not os.path.exists(os.path.join(embed_dir, "Synth_Textures")), "EMBED writes no texture folder")
    expect(not os.path.exists(os.path.join(embed_dir, "Synth.mod.fbm")), "EMBED writes no .fbm folder")
    with open(os.path.join(embed_dir, "expected_embed.json"), "w", encoding="utf-8") as f:
        json.dump({"MatFile": {"file": "red.png", "embedded": True}, "MatTif": {"file": "purple.png", "embedded": True},
                   "MatPacked": {"file": "green.jpg", "embedded": True}}, f, indent=1)

    # ---- 読み込み
    def import_fresh(path, clash=False):
        bpy.ops.wm.read_factory_settings(use_empty=True)
        if clash:   # 同じ名前のマテリアルが前からある (読んだ物は MatFile.001 になる)
            bpy.data.materials.new("MatFile").use_fake_user = True
        objects, rig, warns = import_ops.import_model(bpy.context, path)
        mats = {m.name: m for o in objects if o.type == "MESH" for m in o.data.materials if m}
        return mats, warns

    def base_image(m):
        return next((img for sock, img in texture_io.material_images(m) if sock == "base_color_texture"), None)

    mats, warns = import_fresh(os.path.join(copy_dir, "Synth.mod.fbx"))
    for name, key in (("MatFile", "red"), ("MatPacked", "green"), ("MatGone", "yellow"), ("MatTif", "purple"), ("MatMissing", "lost")):
        img = base_image(mats[name]) if name in mats else None
        ok = img is not None and img.has_data or (img is not None and img.size[0] > 0)
        expect(ok and near(center_color(img), COLORS[key]), f"import COPY : {name} has its texture ({img.filepath if img else None})")
        expect(ok and os.path.normpath(texture_io.abs_path(img)).lower().startswith(os.path.normpath(tex_dir).lower()), f"import COPY : {name} points into Synth_Textures")
    expect(not warns, f"import COPY : no warning ({warns})")

    mats, warns = import_fresh(os.path.join(embed_dir, "Synth.mod.fbx"))
    for name, key in (("MatFile", "red"), ("MatTif", "purple")):
        img = base_image(mats[name]) if name in mats else None
        expect(img is not None and img.packed_file is not None and near(center_color(img), COLORS[key]), f"import EMBED : {name} texture is packed")
    expect(not os.path.exists(os.path.join(embed_dir, "Synth.mod.fbm")), "import EMBED : no .fbm folder left")

    # テクスチャが無く .material.json だけ (エンジンのプロジェクトの形)
    proj = os.path.join(OUT, "proj")
    hero = os.path.join(proj, "Assets", "Models", "Hero")
    os.makedirs(os.path.join(hero, "Synth_Materials"), exist_ok=True)
    os.makedirs(os.path.join(proj, "Assets", "Shared"), exist_ok=True)
    shutil.copy(os.path.join(copy_dir, "Synth.mod.fbx"), hero)
    shutil.copy(make_file("shared_red.png", COLORS["red"], "PNG"), os.path.join(proj, "Assets", "Shared", "shared_red.png"))
    with open(os.path.join(hero, "Synth_Materials", "MatFile.material.json"), "w", encoding="utf-8") as f:
        json.dump({"format": "GameEngineMaterial", "version": 1, "color": [1, 1, 1, 1],
                   "texture": {"path": "Assets/Shared/shared_red.png"}}, f)
    mats, warns = import_fresh(os.path.join(hero, "Synth.mod.fbx"), clash=True)
    expect("MatFile.001" in mats and bpy.data.materials["MatFile"] not in mats.values(),
           f"import JSON : the existing MatFile keeps its name, the imported one is MatFile.001 ({sorted(mats)})")
    img = base_image(mats.get("MatFile.001") or mats["MatFile"])
    expect(img is not None and os.path.basename(texture_io.abs_path(img)) == "shared_red.png" and near(center_color(img), COLORS["red"]),
           f"import JSON : MatFile uses the .material.json texture ({texture_io.abs_path(img) if img else None})")
    expect(any("MatPacked" in w for w in warns), f"import JSON : textures that are nowhere are reported ({len(warns)} warnings)")

    print("BLENDER_TEST " + ("PASS" if not failures else f"FAIL ({len(failures)})"))


try:
    main()
except Exception:   # noqa: BLE001
    import traceback
    traceback.print_exc()
    print("BLENDER_TEST FAIL (exception)")
