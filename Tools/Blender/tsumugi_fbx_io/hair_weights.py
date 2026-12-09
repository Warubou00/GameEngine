# ==========================================================================
# 髪のボーン (HB2) : 毛束の頂点の重み
#   頂点ごとに自分の毛束の鎖の骨だけへ (Blender の自動ウェイトは隣の毛束へにじむので使わない)
#   位置 u = 根元からの面の上の距離 / 毛束の長さ (0 = 根元、1 = 毛先)。鎖の骨の真ん中どうしの間で隣り合う 2 本に分ける
#   根元 (u が最初の骨の真ん中より手前) は親の骨 (Head など) を root_blend の割合まで混ぜる (揺らしても根元が頭から浮かない)
#   最後の骨の真ん中より先は最後の骨だけ。1 頂点の骨は 2 本まで (エンジンは 4 本まで)、合計 1
#   短くて毛束にならなかった塊は親の骨に 1 (頭に付いて動く)
#   書く前に、その頂点を変形する骨のグループ (アーマチュアの変形する骨の名前のグループ) から外す (前の重みと混ざらないように)
# ==========================================================================
from collections import defaultdict

STEP = 1e-3   # 重みを丸める幅 (同じ重みの頂点をまとめて書く。1 本の重みを丸めて、もう 1 本は 1 から引くので合計は 1)

PARENT = -1   # 親の骨


def _q(w):
    return round(w / STEP) * STEP


def strand_weights(strand, lengths, root_blend):
    """戻り値 = {頂点: [(骨の番号 (PARENT = 親), 重み)]}。lengths = 鎖の骨の長さ (根元から)"""
    n = len(lengths)
    total = sum(lengths)
    centers, walked = [], 0.0
    for length in lengths:
        centers.append((walked + length * 0.5) / total if total > 0.0 else 0.0)
        walked += length
    far = max((strand.dist.get(v, 0.0) for v in strand.verts), default=0.0)
    out = {}
    for v in strand.verts:
        u = strand.dist.get(v, 0.0) / far if far > 0.0 else 0.0
        if u <= centers[0]:
            wp = _q(root_blend * (1.0 - u / centers[0])) if centers[0] > 0.0 else 0.0
            ws = [(PARENT, wp), (0, 1.0 - wp)]
        elif u >= centers[-1]:
            ws = [(n - 1, 1.0)]
        else:
            j = 0
            while j < n - 2 and u >= centers[j + 1]:
                j += 1
            t = _q((u - centers[j]) / (centers[j + 1] - centers[j]))
            ws = [(j, 1.0 - t), (j + 1, t)]
        out[v] = [(b, w) for b, w in ws if w > 0.0]
    return out


def apply(obj, deform_names, assignments, drop_groups=()):
    """assignments = {頂点: [(グループの名前, 重み)]}。drop_groups = 消した骨のグループ (丸ごと消す)"""
    for name in drop_groups:
        g = obj.vertex_groups.get(name)
        if g is not None:
            obj.vertex_groups.remove(g)
    verts = list(assignments)
    if verts:
        for g in obj.vertex_groups:
            if g.name in deform_names:
                g.remove(verts)
    batches = defaultdict(list)
    for v, ws in assignments.items():
        for name, w in ws:
            batches[(name, w)].append(v)
    groups = {}
    for (name, w), vs in batches.items():
        g = groups.get(name)
        if g is None:
            g = groups[name] = obj.vertex_groups.get(name) or obj.vertex_groups.new(name=name)
        g.add(vs, w, "REPLACE")


def ensure_deform(obj, arm):
    """メッシュがアーマチュアで曲がるように : Armature モディファイア (一番上) と親子 (形は動かさない)。戻り値 = したことの説明"""
    notes = []
    if not any(m.type == "ARMATURE" and m.object is arm for m in obj.modifiers):
        m = obj.modifiers.new("Armature", "ARMATURE")
        m.object = arm
        try:
            obj.modifiers.move(len(obj.modifiers) - 1, 0)
        except (AttributeError, RuntimeError):
            pass
        notes.append("added an Armature modifier")
    if obj.parent is arm and obj.parent_type != "OBJECT":
        # 骨の子 (BONE) / 古い形 (ARMATURE) のままだと、モディファイアと合わせて 2 回動く
        mw = obj.matrix_world.copy()
        obj.parent_type = "OBJECT"
        obj.parent_bone = ""
        obj.matrix_parent_inverse = arm.matrix_world.inverted()
        obj.matrix_basis = mw
        notes.append("parented to the armature object instead of a bone")
    elif obj.parent is None:
        mw = obj.matrix_world.copy()
        obj.parent = arm
        obj.matrix_parent_inverse = arm.matrix_world.inverted()
        obj.matrix_basis = mw
        notes.append("parented to the armature")
    return notes


def hair_vertices(obj, group_names):
    """このグループのどれかに重みがある頂点"""
    idx = {g.index for g in obj.vertex_groups if g.name in group_names}
    if not idx:
        return []
    return [v.index for v in obj.data.vertices if any(g.group in idx and g.weight > 0.0 for g in v.groups)]
