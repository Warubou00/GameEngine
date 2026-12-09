# ==========================================================================
# HB1 のテスト : 合成の髪のメッシュから髪のボーンを作り、鎖の形 / 名前 / 親子 / 作り直しを確かめる
#   blender -b --factory-startup -P hair_synthetic.py
#   髪 (メッシュは z を 1 m 上げて置く。アーマチュアも 0.5 m 上げる = ワールド ↔ それぞれの空間の変換も見る)
#     板 12 本 : 頭の中心 (0, 0, 1.6) から 10 cm 外、z 1.65 → 1.35 へ真っ直ぐ垂れる (幅 2 cm、11 段)
#     カール 1 本 : 半径 10 cm の半円に沿った筒 (後ろへ出て下へ回る)
#     2 つに分かれた板 1 本 : 前 14 cm、途中に 2 mm の隙間 (Merge Distance 4 mm で 1 本)
#     小さな三角 1 つ : 3 mm (Min Strand Length 1 cm で捨てる)
#   HB2 : 重み (自分の鎖と親の骨だけ / 2 本まで / 合計 1 / 根元は Head、毛先は最後の骨)、前の重みを消す、モディファイアと親子、
#         Blender で曲げた形、作り直しで古いグループが残らない、Reweight / Remove、Check の警告と直す
#   hair_export.py がこの make_scene を使う (import した時は main を動かさない)
# ==========================================================================
import math
import os
import sys

import bpy
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
import tsumugi_fbx_io                       # noqa: E402
from tsumugi_fbx_io import hair_ops         # noqa: E402

CENTER = Vector((0.0, 0.0, 1.6))
MESH_Z = 1.0
ARM_Z = 0.5
ANGLES = list(range(0, 360, 30))
EXPECT_GROUP = {0: "F", 30: "F", 330: "F", 60: "L", 90: "L", 120: "L",
                150: "B", 180: "B", 210: "B", 240: "R", 270: "R", 300: "R"}
CURL_R = 0.1
PARAMS = dict(bone_mode="COUNT", bone_count=4, bone_length=0.05, min_bones=1, max_bones=16,
              min_length=0.01, merge_distance=0.004, root_tolerance=0.05, prefix="Hair", weights=True, root_blend=1.0)

errors = []


def check(cond, msg):
    if not cond:
        errors.append(msg)
        print("  NG", msg)


def out_dir(a):
    r = math.radians(a)
    return Vector((math.sin(r), -math.cos(r), 0.0))   # 0° = 前 (-Y)、90° = +X


def strip(verts, faces, root, tangent, zs, width=0.02):
    base = len(verts)
    for z in zs:
        p = Vector((root.x, root.y, z))
        verts += [p - tangent * (width / 2), p + tangent * (width / 2)]
    for k in range(len(zs) - 1):
        i = base + k * 2
        faces.append((i, i + 1, i + 3, i + 2))


def curl_point(t):
    th = t * math.pi
    root = CENTER + Vector((0.0, 0.1, 0.06))
    return root + Vector((0.0, CURL_R * math.sin(th), CURL_R * (math.cos(th) - 1.0)))


def tube(verts, faces, path, radius=0.008, ring=8):
    base = len(verts)
    for k, p in enumerate(path):
        d = (path[min(k + 1, len(path) - 1)] - path[max(k - 1, 0)]).normalized()
        u = d.orthogonal().normalized()
        w = d.cross(u)
        for r in range(ring):
            a = 2 * math.pi * r / ring
            verts.append(p + (u * math.cos(a) + w * math.sin(a)) * radius)
    for k in range(len(path) - 1):
        for r in range(ring):
            a, b = base + k * ring + r, base + k * ring + (r + 1) % ring
            faces.append((a, b, b + ring, a + ring))


def make_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    tsumugi_fbx_io.register()
    scene = bpy.context.scene
    # アーマチュア
    data = bpy.data.armatures.new("Rig")
    arm = bpy.data.objects.new("Rig", data)
    scene.collection.objects.link(arm)
    arm.location = (0.0, 0.0, ARM_Z)
    bpy.context.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    root = data.edit_bones.new("Root")
    root.head, root.tail = (0, 0, 0.0 - ARM_Z), (0, 0, 1.4 - ARM_Z)
    head = data.edit_bones.new("Head")
    head.head, head.tail = (0, 0, 1.5 - ARM_Z), (0, 0, 1.7 - ARM_Z)
    head.parent = root
    custom = data.edit_bones.new("Hair_Custom")   # 手で足した骨 (作り直しで消えないこと)
    custom.head, custom.tail = (0, 0.05, 1.7 - ARM_Z), (0, 0.05, 1.75 - ARM_Z)
    custom.parent = head
    bpy.ops.object.mode_set(mode="OBJECT")
    # 髪
    verts, faces = [], []
    zs = [1.65 - 0.03 * k for k in range(11)]
    for a in ANGLES:
        o = out_dir(a)
        strip(verts, faces, CENTER + o * 0.1, Vector((-o.y, o.x, 0.0)), zs)
    tube(verts, faces, [curl_point(k / 40) for k in range(41)])
    front = CENTER + out_dir(0) * 0.14
    strip(verts, faces, front, Vector((1.0, 0.0, 0.0)), [1.65 - 0.03 * k for k in range(6)])
    strip(verts, faces, front, Vector((1.0, 0.0, 0.0)), [1.498 - 0.03 * k for k in range(6)])
    t = len(verts)
    verts += [Vector((0.3, 0.0, 1.6)), Vector((0.303, 0.0, 1.6)), Vector((0.3015, 0.0, 1.603))]
    faces.append((t, t + 1, t + 2))
    mesh = bpy.data.meshes.new("Hair")
    mesh.from_pydata([v - Vector((0, 0, MESH_Z)) for v in verts], [], faces)
    mesh.update()
    hair = bpy.data.objects.new("Hair", mesh)
    hair.location = (0.0, 0.0, MESH_Z)
    scene.collection.objects.link(hair)
    hair.tsumugi_hair.armature = arm
    hair.tsumugi_hair.parent_bone = "Head"
    bpy.context.view_layer.update()
    return arm, hair


def world(arm, p):
    return arm.matrix_world @ p


def chains(arm, ident):
    """印の骨を鎖ごとに : 最初の骨 (親が印の骨でない) から子をたどる"""
    ours = hair_ops.hair_bones(arm, ident)
    names = {b.name for b in ours}
    result = []
    for b in ours:
        if b.parent is not None and b.parent.name in names:
            continue
        chain = [b]
        while True:
            kids = [c for c in chain[-1].children if c.name in names]
            if not kids:
                break
            chain.append(kids[0])
        result.append(chain)
    return result


def joints(arm, chain):
    return [world(arm, chain[0].head_local)] + [world(arm, b.tail_local) for b in chain]


def nearest_chain(arm, all_chains, p):
    return min(all_chains, key=lambda ch: (world(arm, ch[0].head_local) - p).length)


def check_structure(arm, all_chains, n):
    for ch in all_chains:
        check(len(ch) == n, f"{ch[0].name}: {len(ch)} bones (expected {n})")
        check(ch[0].parent is not None and ch[0].parent.name == "Head", f"{ch[0].name}: parent {ch[0].parent}")
        check(not ch[0].use_connect, f"{ch[0].name}: first bone connected")
        stem = ch[0].name.rsplit("_", 1)[0]
        for j, b in enumerate(ch):
            check(b.name == f"{stem}_{j}", f"name {b.name} (expected {stem}_{j})")
            if j > 0:
                check(b.use_connect, f"{b.name}: not connected")
            check(b.use_deform, f"{b.name}: not deform")


def check_strips(arm, all_chains, n):
    for a in ANGLES:
        o = out_dir(a)
        root = CENTER + o * 0.1 + Vector((0, 0, 0.05))
        ch = nearest_chain(arm, all_chains, root)
        pts = joints(arm, ch)
        check((pts[0] - root).length < 0.005, f"strip {a}: root {pts[0]} (expected {root})")
        check(abs(pts[-1].z - 1.35) < 0.006, f"strip {a}: tip z {pts[-1].z:.4f}")
        axis = CENTER + o * 0.1
        for k, p in enumerate(pts):
            check(math.hypot(p.x - axis.x, p.y - axis.y) < 0.002, f"strip {a}: joint {k} off axis {p}")
            check(abs(p.z - (1.65 - 0.3 * k / n)) < 0.006, f"strip {a}: joint {k} z {p.z:.4f}")
        group = ch[0].name.split("_")[1][0]
        check(group == EXPECT_GROUP[a], f"strip {a}: group {group} (expected {EXPECT_GROUP[a]})")
        for b in ch:   # Z 軸が外向き
            z = (arm.matrix_world.to_3x3() @ b.matrix_local.to_3x3().col[2]).normalized()
            check(z.dot(o) > 0.9, f"strip {a}: {b.name} z axis {z}")


def check_curl(arm, all_chains):
    path = [curl_point(k / 400) for k in range(401)]
    ch = nearest_chain(arm, all_chains, path[0])
    pts = joints(arm, ch)
    check((pts[0] - path[0]).length < 0.006, f"curl root {pts[0]}")
    check((pts[-1] - path[-1]).length < 0.006, f"curl tip {pts[-1]}")
    for k, p in enumerate(pts):
        d = min((p - q).length for q in path)
        check(d < 0.012, f"curl joint {k} is {d * 1000:.1f} mm from the curve")


def check_split(arm, all_chains):
    root = CENTER + out_dir(0) * 0.14 + Vector((0, 0, 0.05))
    ch = nearest_chain(arm, all_chains, root)
    pts = joints(arm, ch)
    check((pts[0] - root).length < 0.005, f"split root {pts[0]}")
    check(abs(pts[-1].z - 1.348) < 0.006, f"split tip z {pts[-1].z:.4f} (one strand over the gap)")


def hair_vertices_in(obj, name):
    g = obj.vertex_groups.get(name)
    if g is None:
        return []
    return [v.index for v in obj.data.vertices if any(e.group == g.index and e.weight > 0 for e in v.groups)]


def vertex_weights(arm, obj):
    deform = {b.name for b in arm.data.bones if b.use_deform}
    names = {g.index: g.name for g in obj.vertex_groups}
    return [{names[e.group]: e.weight for e in v.groups if names[e.group] in deform and e.weight > 0} for v in obj.data.vertices]


def check_weights(arm, hair, ident, n):
    """合計 1 / 2 本まで / 自分の鎖と Head だけ / 板の根元の段は Head 1、毛先の段は最後の骨 1"""
    ws = vertex_weights(arm, hair)
    bad = 0
    for i, w in enumerate(ws):
        total = sum(w.values())
        chains_of = {k.rsplit("_", 1)[0] for k in w if k != "Head"}
        if abs(total - 1.0) > 1e-3 or len(w) > 2 or len(chains_of) > 1:
            bad += 1
            if bad <= 3:
                print("   vertex", i, w)
    check(bad == 0, f"{bad} vertices with bad weights")
    rows = 11
    for s_i, a in enumerate(ANGLES):   # 板は頂点 22 個ずつ (11 段 × 2)
        base = s_i * rows * 2
        root_w = ws[base]
        tip_w = ws[base + (rows - 1) * 2]
        check(root_w == {"Head": 1.0}, f"strip {a} root weights {root_w}")
        check(len(tip_w) == 1 and next(iter(tip_w)).endswith(f"_{n - 1}") and abs(next(iter(tip_w.values())) - 1) < 1e-6,
              f"strip {a} tip weights {tip_w}")
    tri = ws[len(ws) - 3:]
    check(all(w == {"Head": 1.0} for w in tri), f"short piece weights {tri}")


def check_deform(arm, hair, ident):
    """Blender で曲げる : Head を回すと根元は頭と一緒に、鎖を曲げると毛先が動く (根元は動かない)"""
    ctx = bpy.context
    rest = [hair.matrix_world @ v.co for v in hair.data.vertices]
    head = arm.pose.bones["Head"]
    head.rotation_mode = "XYZ"
    head.rotation_euler = (0.0, 0.0, math.radians(30))
    ctx.view_layer.update()
    ev = hair.evaluated_get(ctx.evaluated_depsgraph_get())
    m = arm.matrix_world @ head.matrix @ arm.data.bones["Head"].matrix_local.inverted() @ arm.matrix_world.inverted()
    root = rest[0]
    got = hair.matrix_world @ ev.data.vertices[0].co
    check((got - m @ root).length < 1e-4, f"root follows the head ({(got - m @ root).length})")
    head.rotation_euler = (0.0, 0.0, 0.0)
    ch = hair_ops.bone_chains(arm, ident)[0]
    pb = arm.pose.bones[ch[1].name]
    pb.rotation_mode = "XYZ"
    pb.rotation_euler = (math.radians(40), 0.0, 0.0)
    ctx.view_layer.update()
    ev = hair.evaluated_get(ctx.evaluated_depsgraph_get())
    moved = [(hair.matrix_world @ ev.data.vertices[i].co - rest[i]).length for i in range(len(rest))]
    check(max(moved) > 0.02, f"bending a hair bone moves the hair ({max(moved)})")
    pb.rotation_euler = (0.0, 0.0, 0.0)
    ctx.view_layer.update()


def check_hb2(ctx, arm, hair, ident):
    from tsumugi_fbx_io import check_ops, export_ops
    run(hair)
    # Reweight : 骨を手で動かしても、毛束と鎖が合う
    ctx.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    eb = arm.data.edit_bones["Hair_F01_3"]
    eb.tail = eb.tail + Vector((0.0, -0.02, 0.0))
    bpy.ops.object.mode_set(mode="OBJECT")
    for o in ctx.view_layer.objects:
        o.select_set(False)
    hair.select_set(True)
    ctx.view_layer.objects.active = hair
    before = vertex_weights(arm, hair)
    res = bpy.ops.tsumugi.hair_reweight()
    check(res == {"FINISHED"}, f"reweight {res}")
    after = vertex_weights(arm, hair)
    diff = sum(1 for a, b in zip(before, after) if set(a) != set(b))
    check(diff == 0, f"reweight changed the bones of {diff} vertices")
    check_weights(arm, hair, ident, 4)
    # 重みを消す → Check が注意して、直すと戻る
    for g in list(hair.vertex_groups):
        if g.name.startswith("Hair_"):
            hair.vertex_groups.remove(g)
    arm.tsumugi.base_name = "HairTest"
    items = check_ops.run_check(ctx, arm)
    hit = [t for lv, t, fx in items if fx == export_ops.FIX_HAIR_WEIGHTS]
    check(len(hit) == 1 and "Hair" in hit[0], f"check without hair weights {items}")
    ctx.view_layer.objects.active = arm
    res = bpy.ops.tsumugi.fix(fix=export_ops.FIX_HAIR_WEIGHTS)
    check(res == {"FINISHED"}, f"fix {res}")
    check_weights(arm, hair, ident, 4)
    check(not any(fx == export_ops.FIX_HAIR_WEIGHTS for _, _, fx in check_ops.run_check(ctx, arm)), "warning after the fix")
    # 骨が多い時の注意
    run(hair, bone_mode="LENGTH", bone_length=0.004, max_bones=64)
    items = check_ops.run_check(ctx, arm)
    check(any("many bones" in t for _, t, _ in items), f"many bones warning ({len(arm.data.bones)} bones)")
    run(hair)
    # Remove
    ctx.view_layer.objects.active = hair
    res = bpy.ops.tsumugi.hair_remove()
    check(res == {"FINISHED"}, f"remove {res}")
    check(not hair_ops.hair_bones(arm, ident), "hair bones left")
    check(not [g.name for g in hair.vertex_groups if g.name.startswith("Hair_F")], "hair groups left")
    check(sorted(hair_vertices_in(hair, "Head")) == list(range(len(hair.data.vertices) - 3, len(hair.data.vertices))),
          "Head weights after remove (only the short piece)")
    check(arm.data.bones["Ribbon"].parent.name == "Head", f"Ribbon after remove {arm.data.bones['Ribbon'].parent}")
    check(arm.data.bones["Hair_Custom"].parent.name == "Head", "Hair_Custom after remove")
    try:
        res = bpy.ops.tsumugi.hair_remove()
        check(res == {"CANCELLED"}, "remove twice")
    except RuntimeError:
        pass
    # 重み無し
    run(hair, weights=False)
    check(not [g.name for g in hair.vertex_groups if g.name.startswith("Hair_F")], "groups with weights off")
    check(any("no weights" in t for _, t, _ in check_ops.run_check(ctx, arm)), "check warns with weights off")
    run(hair)
    check_weights(arm, hair, ident, 4)
    # 骨の子のメッシュ : オブジェクトの子に直して、形は動かさない
    m3 = hair.data.copy()
    h3 = bpy.data.objects.new("Hair3", m3)
    ctx.scene.collection.objects.link(h3)
    h3.parent = arm
    h3.parent_type = "BONE"
    h3.parent_bone = "Head"
    ctx.view_layer.update()
    h3.matrix_world = hair.matrix_world.copy()
    ctx.view_layer.update()
    w3 = [h3.matrix_world @ v.co for v in m3.vertices]
    h3.tsumugi_hair.armature = arm
    h3.tsumugi_hair.parent_bone = "Head"
    run(h3, bone_count=1, prefix="Hair3")
    ctx.view_layer.update()
    check(h3.parent is arm and h3.parent_type == "OBJECT", f"Hair3 parent type {h3.parent_type}")
    moved = max((h3.matrix_world @ v.co - w).length for v, w in zip(m3.vertices, w3))
    check(moved < 1e-5, f"Hair3 moved {moved}")
    remove_ok = hair_ops.remove(ctx, h3)
    check(remove_ok == 14, f"Hair3 remove {remove_ok}")
    bpy.data.objects.remove(h3)


def check_panels(hair, h2):
    from tsumugi_fbx_io import ui
    labels = []

    class FakeLayout:
        def __getattr__(self, name):
            if name in ("column", "row", "box"):
                return lambda *a, **k: FakeLayout()
            if name == "label":
                return lambda text="", **k: labels.append(text)
            if name == "prop":
                def prop(data, attr, **k):
                    check(hasattr(data, attr), f"panel: no property {attr}")
                return prop
            if name == "prop_search":
                def ps(data, attr, search_data, search_attr, **k):
                    check(hasattr(data, attr) and hasattr(search_data, search_attr), f"panel: bad prop_search {attr} {search_attr}")
                return ps
            if name == "operator":
                def op(idname, **k):
                    mod, fn = idname.split(".")
                    check(hasattr(getattr(bpy.ops, mod), fn), f"panel: no operator {idname}")
                    return FakeLayout()
                return op
            raise AttributeError(name)

        def __setattr__(self, name, value):
            pass

    for obj, mode in ((hair, "COUNT"), (hair, "LENGTH"), (h2, "COUNT")):
        obj.tsumugi_hair.bone_mode = mode

        class Ctx:
            active_object = obj
        labels.clear()
        ui.TSUMUGI_PT_hair.draw(type("P", (), {"layout": FakeLayout(), "draw_marks": ui.TSUMUGI_PT_hair.draw_marks})(), Ctx())
        check(any("hair bones in" in t for t in labels), f"panel bone count label ({labels})")
    hair.tsumugi_hair.armature = None
    labels.clear()
    ui.TSUMUGI_PT_hair.draw(type("P", (), {"layout": FakeLayout(), "draw_marks": ui.TSUMUGI_PT_hair.draw_marks})(), Ctx())
    check(any("HairRig" in t for t in labels), f"panel without an armature ({labels})")
    for mode in ("COUNT", "LENGTH"):
        values = {k: getattr(h2.tsumugi_hair, k) for k in hair_ops.PARAMS}
        op = type("Op", (), dict(values, layout=FakeLayout(), bone_mode=mode))()
        hair_ops.TSUMUGI_OT_hair_generate.draw(op, bpy.context)


def run(hair, **kw):
    p = dict(PARAMS, **kw)
    return hair_ops.generate(bpy.context, hair, p)


def main():
    arm, hair = make_scene()
    ctx = bpy.context

    world_before = [hair.matrix_world @ v.co for v in hair.data.vertices]
    old = hair.vertex_groups.new(name="Root")     # 前の重み (髪の頂点から外れること)
    old.add(list(range(len(hair.data.vertices))), 1.0, "REPLACE")
    mask = hair.vertex_groups.new(name="Mask")    # 骨でないグループ (残ること)
    mask.add([0, 1, 2], 0.5, "REPLACE")

    print("== generate (count 4)")
    r = run(hair)
    print("  result", {k: v for k, v in r.items() if k != "armature"})
    ident = hair.tsumugi_hair.hair_id
    check(r["strands"] == 14 and r["bones"] == 56 and r["skipped"] == 1, f"result {r}")
    all_chains = chains(arm, ident)
    check(len(all_chains) == 14, f"{len(all_chains)} chains")
    check_structure(arm, all_chains, 4)
    check_strips(arm, all_chains, 4)
    check_curl(arm, all_chains)
    check_split(arm, all_chains)
    groups = sorted({ch[0].name.split("_")[1][0] for ch in all_chains})
    check(groups == ["B", "F", "L", "R"], f"groups {groups}")
    print("== weights")
    check_weights(arm, hair, ident, 4)
    check(hair.vertex_groups.get("Mask") is not None and len(hair_vertices_in(hair, "Mask")) == 3, "Mask group changed")
    check(len(hair_vertices_in(hair, "Root")) == 0, "old Root weights left on the hair")
    check(hair.modifiers[0].type == "ARMATURE" and hair.modifiers[0].object is arm, "Armature modifier")
    check(hair.parent is arm and hair.parent_type == "OBJECT", f"parent {hair.parent}")
    ctx.view_layer.update()
    moved = max((hair.matrix_world @ v.co - w).length for v, w in zip(hair.data.vertices, world_before))
    check(moved < 1e-5, f"parenting moved the mesh {moved}")
    check_deform(arm, hair, ident)

    print("== regenerate (same settings, a hand-made child bone on Hair_F01_1)")
    names_before = sorted(b.name for b in hair_ops.hair_bones(arm, ident))
    ctx.view_layer.objects.active = arm
    bpy.ops.object.mode_set(mode="EDIT")
    rib = arm.data.edit_bones.new("Ribbon")
    rib.head, rib.tail = arm.data.edit_bones["Hair_F01_1"].head, arm.data.edit_bones["Hair_F01_1"].head + Vector((0.02, 0, 0))
    rib.parent = arm.data.edit_bones["Hair_F01_1"]
    bpy.ops.object.mode_set(mode="OBJECT")
    r = run(hair)
    check(r["removed"] == 56 and r["bones"] == 56, f"regenerate {r}")
    check(sorted(b.name for b in hair_ops.hair_bones(arm, ident)) == names_before, "names changed on regenerate")
    check("Hair_Custom" in arm.data.bones and arm.data.bones["Hair_Custom"].parent.name == "Head", "Hair_Custom lost")
    check(arm.data.bones["Ribbon"].parent is not None and arm.data.bones["Ribbon"].parent.name == "Hair_F01_1",
          f"Ribbon parent {arm.data.bones['Ribbon'].parent}")
    check(len(arm.data.bones) == 2 + 1 + 1 + 56, f"{len(arm.data.bones)} bones in the armature")

    print("== count 2")
    r = run(hair, bone_count=2)
    all_chains = chains(arm, ident)
    check(r["bones"] == 28 and len(hair_ops.hair_bones(arm, ident)) == 28, f"count 2: {r}")
    check_structure(arm, all_chains, 2)
    check_strips(arm, all_chains, 2)
    check_weights(arm, hair, ident, 2)
    stale = [g.name for g in hair.vertex_groups if g.name.startswith("Hair_") and g.name not in arm.data.bones]
    check(not stale, f"stale groups {stale[:4]}")
    check(arm.data.bones["Ribbon"].parent.name == "Hair_F01_1", "Ribbon parent after count 2")

    print("== length mode (10 cm -> 3 bones)")
    r = run(hair, bone_mode="LENGTH", bone_length=0.1)
    all_chains = chains(arm, ident)
    check(r["bones"] == 42, f"length mode: {r}")
    check_structure(arm, all_chains, 3)
    check_strips(arm, all_chains, 3)
    check_curl(arm, all_chains)
    r = run(hair, bone_mode="LENGTH", bone_length=0.1, max_bones=2)
    check(r["bones"] == 28, f"length mode max 2: {r}")
    r = run(hair, bone_mode="LENGTH", bone_length=0.5, min_bones=3)
    check(r["bones"] == 42, f"length mode min 3: {r}")

    print("== rename the mesh, regenerate (same bones are replaced)")
    hair.name = "HairRenamed"
    r = run(hair)
    check(len(hair_ops.hair_bones(arm, ident)) == 56 and r["removed"] == 42, f"after rename: {r}")

    print("== duplicate the mesh (the copy gets its own bones)")
    dup = hair.copy()
    ctx.scene.collection.objects.link(dup)
    ctx.view_layer.update()
    r = run(dup, bone_count=1)
    check(dup.tsumugi_hair.hair_id != ident, "copy kept the same id")
    check(len(hair_ops.hair_bones(arm, ident)) == 56, "original bones removed by the copy")
    check(len(hair_ops.hair_bones(arm, dup.tsumugi_hair.hair_id)) == 14, "copy bones")
    check(r["removed"] == 0, f"copy removed {r['removed']}")
    names = {b.name for b in arm.data.bones}
    check(len(names) == len(arm.data.bones), "duplicate names")
    check(all(not n.endswith((".001", ".002")) for n in names), "auto-suffixed names")
    bpy.data.objects.remove(dup)

    print("== operator (F9 values / settings / edit mode)")
    for o in ctx.view_layer.objects:
        o.select_set(False)
    hair.select_set(True)
    ctx.view_layer.objects.active = hair
    bpy.ops.object.mode_set(mode="EDIT")
    res = bpy.ops.tsumugi.hair_generate(bone_count=5, merge_distance=0.004)
    check(res == {"FINISHED"}, f"operator {res}")
    check(hair.mode == "EDIT", f"mode after the operator: {hair.mode}")
    check(ctx.view_layer.objects.active is hair, "active object changed")
    check(hair.tsumugi_hair.bone_count == 5, "settings not written back")
    bpy.ops.object.mode_set(mode="OBJECT")
    check(len(hair_ops.hair_bones(arm, ident)) == 70, f"{len(hair_ops.hair_bones(arm, ident))} bones (expected 70)")
    res = bpy.ops.tsumugi.hair_generate()   # 値を渡さない = メッシュの設定 (5)
    check(len(hair_ops.hair_bones(arm, ident)) == 70, "operator without values")
    check(hair.select_get() and not arm.select_get(), "selection changed")

    print("== errors")
    hair.tsumugi_hair.parent_bone = "Nope"
    try:
        res = bpy.ops.tsumugi.hair_generate()
        check(res == {"CANCELLED"}, f"missing parent bone: {res}")
    except RuntimeError as e:
        check("Nope" in str(e), f"message {e}")
    check(len(hair_ops.hair_bones(arm, ident)) == 70, "bones changed by the failed run")
    hair.tsumugi_hair.parent_bone = "Head"

    print("== new armature (no armature set)")
    m2 = bpy.data.meshes.new("Hair2")
    v2, f2 = [], []
    strip(v2, f2, Vector((0.5, -0.1, 0)), Vector((1, 0, 0)), [1.65 - 0.03 * k for k in range(11)])
    m2.from_pydata(v2, [], f2)
    h2 = bpy.data.objects.new("Hair2", m2)
    ctx.scene.collection.objects.link(h2)
    ctx.view_layer.update()
    h2.tsumugi_hair.root_reference = "CURSOR"
    ctx.scene.cursor.location = (0.5, 0.0, 1.6)
    r = run(h2)
    rig = h2.tsumugi_hair.armature
    check(rig is not None and rig.name.startswith("HairRig"), f"new armature {rig}")
    check(h2.tsumugi_hair.parent_bone == "Hair_Root", f"parent bone {h2.tsumugi_hair.parent_bone}")
    check(r["bones"] == 4 and len(rig.data.bones) == 5, f"new armature bones {len(rig.data.bones)}")
    first = [b for b in rig.data.bones if b.parent is not None and b.parent.name == "Hair_Root"]
    check(len(first) == 1 and abs(world(rig, first[0].head_local).z - 1.65) < 0.005, "chain on the new armature")

    print("== HB2 : reweight / check / remove / no weights / bone parent")
    check_hb2(ctx, arm, hair, ident)

    print("== panel / redo panel (drawn with a stand-in layout: background mode cannot draw)")
    check_panels(hair, h2)

    tsumugi_fbx_io.unregister()
    if errors:
        print(f"BLENDER_TEST FAIL {len(errors)} errors")
    else:
        print("BLENDER_TEST PASS")


if __name__ == "__main__":
    try:
        main()
    except Exception as e:
        import traceback
        traceback.print_exc()
        print("BLENDER_TEST FAIL", e)
