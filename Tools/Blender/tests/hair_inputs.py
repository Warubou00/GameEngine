# ==========================================================================
# HB3 のテスト : 髪のボーンの元の色々 (hair_synthetic.make_scene のアーマチュア Rig / Head を使う)
#   blender -b --factory-startup -P hair_inputs.py
#   A. つながった髪 (頭頂の帯 + 帯から垂れる板 6 枚が 1 つの島) : 印が無いと 1 本、面に印を付けると 6 本。帯は Head に付く
#      印は属性で直接 / Edit モードの Mark Strand で。同じ印の離れた面は別の毛束。Clear / Select Unmarked
#   B. 板の UV : 頭に近い端が毛先の板。AUTO = 近い端、UV Top = V の大きい端、UV Bottom = V の小さい端、UV の無いメッシュは AUTO と同じ
#   C. ハードのカーブ (Curves) : 1 本 = 1 毛束、最初の点が根元 (頭から遠くても)。重み / モディファイアは付けない
#   D. カーブ (Curve) : スプライン 1 本 = 1 毛束、頭に近い端が根元。ベベル (筒) でも同じ
# ==========================================================================
import math
import os
import sys

import bpy
import bmesh
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.dirname(HERE))
import hair_synthetic as hs                 # noqa: E402
from hair_synthetic import check            # noqa: E402
from tsumugi_fbx_io import hair_build, hair_ops   # noqa: E402

CENTER = hs.CENTER
CAP_ANGLES = [0, 60, 120, 180, 240, 300]
ROWS = 11   # 帯の下の輪 (z 1.65) + 10 段 (z 1.62 〜 1.35)


def link(obj):
    bpy.context.scene.collection.objects.link(obj)
    bpy.context.view_layer.update()
    return obj


def setup(obj, arm, **kw):
    s = obj.tsumugi_hair
    s.armature = arm
    s.parent_bone = "Head"
    for k, v in kw.items():
        setattr(s, k, v)


def run(obj, **kw):
    return hs.run(obj, **kw)


def chain_roots_tips(arm, obj):
    out = []
    for ch in hair_ops.bone_chains(arm, obj.tsumugi_hair.hair_id):
        out.append((arm.matrix_world @ ch[0].head_local, arm.matrix_world @ ch[-1].tail_local, len(ch)))
    return out


def weights_ok(arm, obj):
    ws = hs.vertex_weights(arm, obj)
    bad = [i for i, w in enumerate(ws) if abs(sum(w.values()) - 1.0) > 1e-3 or len(w) > 2
           or len({k.rsplit("_", 1)[0] for k in w if k != "Head"}) > 1]
    return ws, bad


# ---------------------------------------------------------------------
# A. つながった髪
# ---------------------------------------------------------------------

def make_cap():
    """上の輪 (z 1.67、半径 9 cm、12 頂点) と下の輪 (z 1.65、半径 10 cm、12 頂点) の帯。下の輪の 2 頂点ずつから板が垂れる"""
    verts, faces, strip_faces = [], [], []
    ring = []
    for a in CAP_ANGLES:
        for d in (-6, 6):
            ring.append(math.radians(a + d))
    up = [Vector((math.sin(t) * 0.09, -math.cos(t) * 0.09, 1.67)) for t in ring]
    lo = [Vector((math.sin(t) * 0.1, -math.cos(t) * 0.1, 1.65)) for t in ring]
    verts = up + lo
    n = len(ring)
    for i in range(n):
        j = (i + 1) % n
        faces.append((i, j, n + j, n + i))
    for k in range(len(CAP_ANGLES)):
        a, b = n + 2 * k, n + 2 * k + 1
        prev = (a, b)
        mine = []
        for r in range(1, ROWS):
            pa = Vector((verts[a].x, verts[a].y, 1.65 - 0.03 * r))
            pb = Vector((verts[b].x, verts[b].y, 1.65 - 0.03 * r))
            verts += [pa, pb]
            cur = (len(verts) - 2, len(verts) - 1)
            mine.append(len(faces))
            faces.append((prev[0], prev[1], cur[1], cur[0]))
            prev = cur
        strip_faces.append(mine)
    me = bpy.data.meshes.new("Cap")
    me.from_pydata(verts, [], faces)
    me.update()
    return link(bpy.data.objects.new("Cap", me)), strip_faces, n


def set_marks(obj, marks_by_face):
    attr = obj.data.attributes.get(hair_build.STRAND_ATTR) or obj.data.attributes.new(hair_build.STRAND_ATTR, "INT", "FACE")
    vals = [0] * len(obj.data.polygons)
    for f, m in marks_by_face.items():
        vals[f] = m
    attr.data.foreach_set("value", vals)
    obj.data.update()


def edit_select(obj, faces):
    bm = bmesh.from_edit_mesh(obj.data)
    bm.faces.ensure_lookup_table()
    for f in bm.faces:
        f.select_set(False)
    for f in bm.faces:
        if f.index in faces:
            f.select_set(True)
    bm.select_flush_mode()
    bmesh.update_edit_mesh(obj.data)


def test_cap(ctx, arm):
    print("== A. connected hair + face marks")
    cap, strips, n = make_cap()
    setup(cap, arm, prefix="Cap")
    r = run(cap, prefix="Cap")
    check(r["strands"] == 1, f"cap without marks: {r['strands']} strands (one island)")
    # 板 0 〜 4 は属性で、板 5 は Edit モードの Mark Strand で
    set_marks(cap, {f: k + 1 for k in range(5) for f in strips[k]})
    check(hair_ops.marked_strands(cap) == 5, f"marked {hair_ops.marked_strands(cap)}")
    for o in ctx.view_layer.objects:
        o.select_set(False)
    cap.select_set(True)
    ctx.view_layer.objects.active = cap
    bpy.ops.object.mode_set(mode="EDIT")
    edit_select(cap, set(strips[5]))
    check(bpy.ops.tsumugi.hair_mark_strand() == {"FINISHED"}, "mark strand")
    edit_select(cap, set())
    try:
        res = bpy.ops.tsumugi.hair_mark_strand()
        check(res == {"CANCELLED"}, "mark with nothing selected")
    except RuntimeError:
        pass
    check(bpy.ops.tsumugi.hair_select_unmarked() == {"FINISHED"}, "select unmarked")
    bpy.ops.object.mode_set(mode="OBJECT")
    selected = sum(1 for p in cap.data.polygons if p.select)
    check(selected == n, f"unmarked faces {selected} (expected the band {n})")
    check(hair_ops.marked_strands(cap) == 6, f"marked after the operator {hair_ops.marked_strands(cap)}")
    # Generate (Edit モードのままでも)
    bpy.ops.object.mode_set(mode="EDIT")
    res = bpy.ops.tsumugi.hair_generate(prefix="Cap", bone_count=4)
    check(res == {"FINISHED"} and cap.mode == "EDIT", f"generate in edit mode {res} {cap.mode}")
    bpy.ops.object.mode_set(mode="OBJECT")
    found = chain_roots_tips(arm, cap)
    check(len(found) == 6, f"{len(found)} chains with marks")
    for k, a in enumerate(CAP_ANGLES):
        o = Vector((math.sin(math.radians(a)), -math.cos(math.radians(a)), 0.0))
        root = Vector((0, 0, 1.65)) + o * 0.1 * math.cos(math.radians(6))
        best = min(found, key=lambda t: (t[0] - root).length)
        check((best[0] - root).length < 0.006, f"cap strip {a}: root {best[0]} (expected {root})")
        check(abs(best[1].z - 1.35) < 0.006 and best[2] == 4, f"cap strip {a}: tip z {best[1].z:.4f}, {best[2]} bones")
    ws, bad = weights_ok(arm, cap)
    check(not bad, f"cap weights bad at {bad[:5]}")
    check(all(ws[i] == {"Head": 1.0} for i in range(n)), f"band (upper ring) weights {ws[:3]}")
    # 同じ印の離れた面 = 別の毛束
    set_marks(cap, {f: 1 for k in range(6) for f in strips[k]})
    r = run(cap, prefix="Cap")
    check(r["strands"] == 6, f"one mark on 6 separate strips: {r['strands']} strands")
    # Clear (板 5 の面だけ)
    bpy.ops.object.mode_set(mode="EDIT")
    edit_select(cap, set(strips[5]))
    check(bpy.ops.tsumugi.hair_clear_strand() == {"FINISHED"}, "clear")
    bpy.ops.object.mode_set(mode="OBJECT")
    r = run(cap, prefix="Cap")
    check(r["strands"] == 5, f"after clearing one strip: {r['strands']} strands")
    ws, bad = weights_ok(arm, cap)
    strip5 = {v for f in strips[5] for v in cap.data.polygons[f].vertices} - set(range(2 * n))
    check(all(ws[v] == {"Head": 1.0} for v in strip5), "unmarked strip follows Head")
    # 全部の印を外す (何も選ばない Clear) = 島に戻る
    bpy.ops.object.mode_set(mode="EDIT")
    edit_select(cap, set())
    bpy.ops.tsumugi.hair_clear_strand()
    bpy.ops.object.mode_set(mode="OBJECT")
    check(hair_ops.marked_strands(cap) == 0, "clear all")
    r = run(cap, prefix="Cap")
    check(r["strands"] == 1, f"no marks again: {r['strands']}")
    return cap


# ---------------------------------------------------------------------
# B. UV
# ---------------------------------------------------------------------

def make_card(name, with_uv=True, flip=False):
    """頭の前、z 1.30 (下、頭から遠い) 〜 1.60 (上、近い) の板。UV の V は 上 = 0、下 = 1 (flip で逆)"""
    verts, faces = [], []
    hs.strip(verts, faces, CENTER + Vector((0.3, -0.1, 0.0)), Vector((1, 0, 0)), [1.30 + 0.03 * k for k in range(11)])
    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    if with_uv:
        uv = me.uv_layers.new()
        for poly in me.polygons:
            for li in poly.loop_indices:
                v = me.loops[li].vertex_index
                row = v // 2                      # 0 = 下 (z 1.30)
                vv = 1.0 - row / 10.0             # 下 = 1、上 = 0
                uv.data[li].uv = (v % 2, 1.0 - vv if flip else vv)
    me.update()
    return link(bpy.data.objects.new(name, me))


def test_uv(ctx, arm):
    print("== B. UV root")
    for name, mode, uv, flip, root_z in (("CardAuto", "AUTO", True, False, 1.60),
                                          ("CardTop", "UV_TOP", True, False, 1.30),
                                          ("CardBottom", "UV_BOTTOM", True, False, 1.60),
                                          ("CardTopFlip", "UV_TOP", True, True, 1.60),
                                          ("CardNoUV", "UV_TOP", False, False, 1.60)):
        card = make_card(name, uv, flip)
        setup(card, arm, root_reference=mode)
        run(card, prefix=name)
        found = chain_roots_tips(arm, card)
        check(len(found) == 1 and abs(found[0][0].z - root_z) < 0.006,
              f"{name} ({mode}): root z {found[0][0].z if found else None} (expected {root_z})")


# ---------------------------------------------------------------------
# C / D. カーブ
# ---------------------------------------------------------------------

def test_curves(ctx, arm):
    print("== C. hair curves (Curves)")
    hc = bpy.data.hair_curves.new("HairCurves")
    hc.add_curves([5, 5, 5, 5])
    firsts = []
    for k, a in enumerate((0, 90, 180, 270)):
        o = Vector((math.sin(math.radians(a)), -math.cos(math.radians(a)), 0.0))
        pts = [CENTER + o * 0.1 + Vector((0, 0, 0.05 - 0.075 * i)) for i in range(5)]
        if k == 3:
            pts.reverse()   # 最初の点が下 (頭から遠い) : それでも最初の点が根元
        for i, p in enumerate(pts):
            hc.points[k * 5 + i].position = p - Vector((0, 0, 1.0))
        firsts.append(pts[0])
    obj = link(bpy.data.objects.new("HairCurves", hc))
    obj.location = (0, 0, 1.0)
    ctx.view_layer.update()
    setup(obj, arm)
    for o in ctx.view_layer.objects:
        o.select_set(False)
    obj.select_set(True)
    ctx.view_layer.objects.active = obj
    res = bpy.ops.tsumugi.hair_generate(prefix="Curves", bone_count=3)
    check(res == {"FINISHED"}, f"curves generate {res}")
    found = chain_roots_tips(arm, obj)
    check(len(found) == 4 and all(t[2] == 3 for t in found), f"curves chains {[(t[2]) for t in found]}")
    for p in firsts:
        check(min((t[0] - p).length for t in found) < 1e-4, f"curve root at its first point {p}")
    check(len(obj.modifiers) == 0 and obj.parent is None, "curves got a modifier / parent")
    check(not hair_ops.TSUMUGI_OT_hair_reweight.poll(ctx), "reweight is not for curves")
    check(hair_ops.TSUMUGI_OT_hair_remove.poll(ctx), "remove works for curves")
    check(bpy.ops.tsumugi.hair_remove() == {"FINISHED"} and not hair_ops.hair_bones(arm, obj.tsumugi_hair.hair_id), "curves remove")

    print("== D. curve (Curve, poly splines, then bevel)")
    cu = bpy.data.curves.new("CurveHair", "CURVE")
    cu.dimensions = "3D"
    for a in (30, 150, 270):
        o = Vector((math.sin(math.radians(a)), -math.cos(math.radians(a)), 0.0))
        sp = cu.splines.new("POLY")
        sp.points.add(10)
        for i, pt in enumerate(sp.points):
            p = CENTER + o * 0.1 + Vector((0, 0, -0.03 * i if i else 0.0)) + Vector((0, 0, 0.05))
            pt.co = (p.x, p.y, p.z, 1.0)
    co = link(bpy.data.objects.new("CurveHair", cu))
    setup(co, arm)
    for bevel in (0.0, 0.005):
        cu.bevel_depth = bevel
        ctx.view_layer.update()
        r = run(co, prefix="Curve")
        found = chain_roots_tips(arm, co)
        check(r["strands"] == 3 and len(found) == 3, f"curve (bevel {bevel}): {r['strands']} strands")
        check(all(abs(t[0].z - 1.65) < 0.006 and abs(t[1].z - 1.35) < 0.006 for t in found),
              f"curve (bevel {bevel}): roots / tips {[(round(t[0].z, 4), round(t[1].z, 4)) for t in found]}")
    check(len(co.modifiers) == 0, "curve got a modifier")
    return obj, co


def check_panel(ctx, objs):
    from tsumugi_fbx_io import ui
    labels = []

    class FakeLayout:
        def __getattr__(self, name):
            if name in ("column", "row", "box"):
                return lambda *a, **k: FakeLayout()
            if name == "label":
                return lambda text="", **k: labels.append(text)
            if name in ("prop", "prop_search"):
                def prop(data, attr, *a, **k):
                    check(hasattr(data, attr), f"panel: no property {attr}")
                return prop
            if name == "operator":
                def op(idname, **k):
                    mod, fn = idname.split(".")
                    check(hasattr(getattr(bpy.ops, mod), fn), f"panel: no operator {idname}")
                    return FakeLayout()
                return op
            raise AttributeError(name)

        def __setattr__(self, name, value):
            pass

    for obj in objs:
        class Ctx:
            active_object = obj
        check(ui.TSUMUGI_PT_hair.poll(Ctx()), f"panel poll {obj.type}")
        labels.clear()
        ui.TSUMUGI_PT_hair.draw(type("P", (), {"layout": FakeLayout(), "draw_marks": ui.TSUMUGI_PT_hair.draw_marks})(), Ctx())
        if obj.type == "MESH":
            check(any("pieces" in t or "marked" in t for t in labels), f"panel marks label {labels}")
        else:
            check(any("bones only" in t for t in labels), f"panel curve label {labels}")
    # 注意の文 : 親の骨が無い / 無い名前 / UV の無いメッシュで UV Top
    card = bpy.data.objects["CardNoUV"]

    class Ctx3:
        active_object = card
    for parent, text in (("", "No parent"), ("Nope", "No bone 'Nope'"), ("Head", "No UV map")):
        card.tsumugi_hair.parent_bone = parent
        labels.clear()
        ui.TSUMUGI_PT_hair.draw(type("P", (), {"layout": FakeLayout(), "draw_marks": ui.TSUMUGI_PT_hair.draw_marks})(), Ctx3())
        check(any(text in t for t in labels), f"panel says '{text}' ({labels})")
    # Edit モードの印のボタン
    cap = objs[0]
    ctx.view_layer.objects.active = cap
    bpy.ops.object.mode_set(mode="EDIT")

    class Ctx2:
        active_object = cap
    labels.clear()
    ui.TSUMUGI_PT_hair.draw(type("P", (), {"layout": FakeLayout(), "draw_marks": ui.TSUMUGI_PT_hair.draw_marks})(), Ctx2())
    check(any("selected faces" in t for t in labels), f"panel in edit mode {labels}")
    bpy.ops.object.mode_set(mode="OBJECT")


def main():
    arm, hair = hs.make_scene()
    ctx = bpy.context
    cap = test_cap(ctx, arm)
    test_uv(ctx, arm)
    curves, curve = test_curves(ctx, arm)
    print("== panel")
    check_panel(ctx, [cap, curves, curve])
    names = [b.name for b in arm.data.bones]
    check(len(names) == len(set(names)) and not any(n.endswith(".001") for n in names), "bone names")
    if hs.errors:
        print(f"BLENDER_TEST FAIL {len(hs.errors)} errors")
    else:
        print("BLENDER_TEST PASS")


try:
    main()
except Exception as e:
    import traceback
    traceback.print_exc()
    print("BLENDER_TEST FAIL", e)
