# -*- coding: utf-8 -*-
# ==========================================================================
# エディターのマニアル (Docs/Manual/index.html) を作る (v3.0)
#   python Docs/Manual/make_manual.py
#   手で書いた説明 (エディターの使い方 / 毎フレームの流れ / コンポーネントの使い方) は template.html にある
#   組み込みのコンポーネントの欄の表 (型 / 既定の値 / 範囲 / ツールチップ / ソースのコメント) は
#   GameEngine.Runtime のソースから作る (ソースを変えたら、これを動かし直せば表も新しくなる)
#   エディターはビルドの時に index.html を exe の横の Docs/Manual へコピーし、Help > Editor Manual で開く
#   エディターのテスト (--editor-test-section help) が、登録された全部のコンポーネントと、インスペクターに出る欄が
#   このページにあるかを確かめる (足したコンポーネントの説明を書き忘れると落ちる)
# ==========================================================================
import datetime
import html
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
RUNTIME = os.path.join(ROOT, "CSharp_console", "GameEngine.Runtime")
sys.path.insert(0, os.path.join(ROOT, "Docs", "Reference"))
import make_reference as mr   # C# の読み方 (コメントを消す / 宣言の上のコメント) を同じにする

# コンポーネントの分類の並び (ComponentInfo の Category。無い物は GROUP で決める)
CATEGORY_ORDER = ["Transform", "Camera", "Light", "Rendering", "Effects", "Animation", "Physics", "Audio", "UI", "Scene", ""]
CATEGORY_TITLE = {"": "その他", "Transform": "Transform (位置 / 親子)", "Light": "Light (ライト)", "Camera": "Camera (カメラ)",
                  "Rendering": "Rendering (描画)", "Effects": "Effects (VFX)", "Animation": "Animation (アニメーション)", "Physics": "Physics (物理 / 当たり判定)",
                  "Audio": "Audio (音)", "UI": "UI", "Scene": "Scene (サブシーン)"}
# Category を持たないコンポーネントのマニュアルでの分類 (Add Component のメニューでは分類なしのまま)
GROUP = {"Transform": "Transform", "Static": "Transform", "DirectionalLight": "Light", "PointLight": "Light", "SpotLight": "Light",
         "MeshRenderer": "Rendering", "ParticleEmitter": "Rendering", "Collider": "Physics", "Rigidbody": "Physics", "Joint": "Physics"}

COMPONENT_DECL = re.compile(r"^\s*public\s+(?:partial\s+)?struct\s+(\w+)\s*:\s*([^{]*\bIComponent\b[^{]*)")
FIELD_DECL = re.compile(r"^\s*public\s+(?!static|const|readonly|override|event|abstract|virtual)([\w<>\[\]?,. ]+?)\s+([A-Za-z_]\w*(?:\s*,\s*[A-Za-z_]\w*)*)\s*(=\s*[^;]+)?;")


def esc(s):
    return html.escape(s or "", quote=True)


def attributes_above(raw, i):
    """フィールドの上 (と同じ行の先頭) の属性をまとめる"""
    text = []
    j = i - 1
    while j >= 0 and re.match(r"^\s*\[.*\]\s*$", raw[j]):
        text.insert(0, raw[j].strip())
        j -= 1
    m = re.match(r"^\s*((?:\[[^\]]*\]\s*)+)", raw[i])
    if m:
        text.append(m.group(1))
    return " ".join(text)


def attr_value(attrs, name):
    m = re.search(r"\b" + name + r"\s*\(\s*\"((?:[^\"\\]|\\.)*)\"", attrs)
    return m.group(1).replace('\\"', '"') if m else None


def parse_components(path):
    raw = mr.read(path).split("\n")
    clean = mr.clean_code("\n".join(raw), "C#")
    rel = os.path.relpath(path, ROOT).replace("\\", "/")
    result = []
    i = 0
    while i < len(clean):
        m = COMPONENT_DECL.match(clean[i])
        if not m:
            i += 1
            continue
        name = m.group(1)
        attrs = attributes_above(raw, i)
        info = re.search(r"ComponentInfo\s*\(([^)]*)\)", attrs)
        display, category, hidden = name, "", False
        if info:
            dm = re.search(r"DisplayName\s*=\s*\"([^\"]*)\"", info.group(1))
            cm = re.search(r"Category\s*=\s*\"([^\"]*)\"", info.group(1))
            hidden = bool(re.search(r"Hidden\s*=\s*true", info.group(1)))
            display = dm.group(1) if dm else name
            category = cm.group(1) if cm else ""
        doc = mr.comment_above(raw, i)
        if not doc:   # 説明がすぐ上に無い (enum を挟む / ファイルの先頭にまとめて書いた) : 上の一番近い // ==== の囲み
            j = i - 1
            while j >= 0 and not raw[j].strip().startswith("// ===="):
                j -= 1
            if j > 0:
                k = j - 1
                while k >= 0 and raw[k].strip().startswith("//") and not raw[k].strip().startswith("// ===="):
                    k -= 1
                if k >= 0 and raw[k].strip().startswith("// ===="):
                    doc = mr.strip_doc(raw[k + 1:j])
        # 型の中 ({ } の深さが 1 の行) を集める
        depth, start, body = 0, None, []
        j = i
        while j < len(clean):
            for ch in clean[j]:
                if ch == "{":
                    depth += 1
                    if start is None:
                        start = j
                elif ch == "}":
                    depth -= 1
            if start is not None:
                body.append(j)
            if start is not None and depth == 0:
                break
            j += 1
        end = j
        # 1 段目の行だけ (メソッドの中は見ない)
        level, fields, defaults = 0, [], {}
        ctor_depth = None
        header = None
        for k in range(start, end + 1):
            line = clean[k]
            before = level
            for ch in line:
                if ch == "{":
                    level += 1
                elif ch == "}":
                    level -= 1
            if before == 1 and re.match(r"^\s*public\s+" + re.escape(name) + r"\s*\(\s*\)", line):
                ctor_depth = True
            if ctor_depth and before >= 2:
                for fm in re.finditer(r"\b([A-Za-z_]\w*)\s*=\s*([^;=][^;]*);", line):
                    defaults.setdefault(fm.group(1), fm.group(2).strip())
            if ctor_depth and before >= 2 and level == 1:
                ctor_depth = None
            if before != 1:
                continue
            s = re.sub(r"^\s*(?:\[[^\]]*\]\s*)+", "", line)
            fm = FIELD_DECL.match(s)
            if not fm or "(" in fm.group(1):
                continue
            # プロパティ (public int X { get; }) は欄ではない
            if re.search(r"\{|=>", s.split(";")[0]):
                continue
            a = attributes_above(raw, k)
            if "HideInInspector" in a or "NonSerialized" in a:
                continue
            h = attr_value(a, "Header")
            names = [x.strip() for x in fm.group(2).split(",")]
            # 説明 : 同じ行の後ろの // があればそれだけ (下の行の説明が混ざらない)。無ければ上のコメントから区切りの行 (---- v2.2 ----) を除く
            comment = mr.trailing_comment(raw[k]) or mr.comment_above(raw, k)
            comment = "\n".join(x for x in comment.split("\n") if not re.match(r"^\s*-{3,}", x)).strip()
            rng = re.search(r"\bRange\s*\(\s*([^,]+?)\s*,\s*([^)]+?)\s*\)", a)
            for n in names:
                fields.append({
                    "name": n, "type": fm.group(1).strip(),
                    "default": (fm.group(3) or "")[1:].strip() if fm.group(3) else None,
                    "range": f"{default_text(rng.group(1))} 〜 {default_text(rng.group(2))}" if rng else "",
                    "tooltip": attr_value(a, "Tooltip") or "", "header": h,
                    "doc": comment, "flags": [f for f in ("AssetPath", "Layer", "LayerMask", "Tag") if re.search(r"\b" + f + r"\b", a)],
                })
        for f in fields:
            if f["default"] is None:
                f["default"] = defaults.get(f["name"], "")
            if re.match(r"^[a-z_]\w*$", f["default"]) and f["default"] not in ("true", "false", "null", "default"):
                f["default"] = ""   # 主コンストラクターの引数 (UIWidget(widget, zOrder)) は既定の値ではない
        category = category or GROUP.get(name, "")
        result.append({"name": name, "display": display, "category": category, "hidden": hidden,
                       "doc": doc, "file": rel, "line": i + 1, "fields": fields})
        i = end + 1
    return result


def default_text(value):
    v = value.strip()
    v = re.sub(r"(\d)[fF]\b", r"\1", v)           # 1.0f → 1.0
    return v


def render_component(c, note):
    anchor = "comp-" + c["name"]
    out = [f'<section class="comp" id="{anchor}" data-search="{esc((c["name"] + " " + c["display"] + " " + c["category"]).lower())}">']
    out.append(f'<h3>{esc(c["display"])} <span class="tname">{esc(c["name"])}</span></h3>')
    out.append(f'<p class="meta">分類 : {esc(c["category"] or "(なし)")} ・ ソース : <code>{esc(c["file"])}</code> {c["line"]} 行目</p>')
    if note:
        out.append(f'<div class="note">{note}</div>')
    else:
        out.append('<div class="note missing">(説明はまだありません)</div>')
    if c["fields"]:
        out.append('<table class="fields"><thead><tr><th>欄 (インスペクター)</th><th>型</th><th>既定</th><th>範囲</th><th>説明</th></tr></thead><tbody>')
        for f in c["fields"]:
            if f["header"]:
                out.append(f'<tr class="hdr"><td colspan="5">{esc(f["header"])}</td></tr>')
            desc = []
            if f["tooltip"]:
                desc.append(esc(f["tooltip"]))
            if f["doc"]:
                desc.append(f'<span class="src">{esc(f["doc"])}</span>')
            if f["flags"]:
                desc.append('<span class="flag">' + " / ".join(esc("[" + x + "]") for x in f["flags"]) + "</span>")
            out.append(f'<tr data-field="{esc(f["name"])}"><td><b>{esc(f["name"])}</b></td><td><code>{esc(f["type"])}</code></td>'
                       f'<td><code>{esc(default_text(f["default"]))}</code></td><td>{esc(f["range"])}</td><td>{"<br>".join(desc)}</td></tr>')
        out.append("</tbody></table>")
    else:
        out.append('<p class="meta">欄はありません (付けるだけで働く印のコンポーネント)</p>')
    if c["doc"]:
        out.append(f'<details><summary>ソースのコメント</summary><pre class="srcdoc">{esc(c["doc"])}</pre></details>')
    out.append("</section>")
    return "\n".join(out)


def version():
    props = mr.read(os.path.join(ROOT, "CSharp_console", "Engine.props"))
    m = re.search(r"<EngineVersion>([^<]+)</EngineVersion>", props)
    return m.group(1) if m else "?"


def main():
    template = mr.read(os.path.join(HERE, "template.html"))
    comps = []
    for path in mr.walk(RUNTIME, {".cs"}):
        if "IComponent" in mr.read(path):
            comps.extend(parse_components(path))
    comps = [c for c in comps if not c["hidden"]]
    order = {c: i for i, c in enumerate(CATEGORY_ORDER)}
    comps.sort(key=lambda c: (order.get(c["category"], len(order)), c["display"].lower()))
    # 手で書いた説明 : <section data-comp="型の名前"> ... </section>
    notes = {m.group(1): m.group(2).strip() for m in re.finditer(r'<section data-comp="(\w+)">(.*?)</section>', template, re.S)}
    template = re.sub(r'<template id="comp-notes">.*?</template>', "", template, flags=re.S)
    unknown = sorted(set(notes) - {c["name"] for c in comps})
    missing = [c["name"] for c in comps if c["name"] not in notes]
    body, nav, current = [], [], None
    for c in comps:
        if c["category"] != current:
            current = c["category"]
            title = CATEGORY_TITLE.get(current, current)
            body.append(f'<h2 class="cat" id="cat-{esc(current or "other")}">{esc(title)}</h2>')
            nav.append(f'<li class="navcat">{esc(title)}</li>')
        nav.append(f'<li><a href="#comp-{esc(c["name"])}">{esc(c["display"])}</a></li>')
        body.append(render_component(c, notes.get(c["name"])))
    page = template.replace("<!--COMPONENTS-->", "\n".join(body)).replace("<!--COMPONENT_NAV-->", "\n".join(nav))
    page = page.replace("{{VERSION}}", version()).replace("{{DATE}}", datetime.date.today().isoformat()).replace("{{COMPONENT_COUNT}}", str(len(comps)))
    with open(os.path.join(HERE, "index.html"), "w", encoding="utf-8", newline="\n") as f:
        f.write(page)
    print(f"Docs/Manual/index.html : {len(comps)} components, {sum(len(c['fields']) for c in comps)} fields, {len(page) // 1024} KB")
    if missing:
        print("  no hand-written note : " + ", ".join(missing))
    if unknown:
        print("  notes for unknown components : " + ", ".join(unknown))


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1] == "--dump":   # 確認用 : 取り出したコンポーネントと欄
        for path in mr.walk(RUNTIME, {".cs"}):
            if "IComponent" in mr.read(path):
                for c in parse_components(path):
                    print(f"== {c['name']} [{c['display']} / {c['category']}{' / hidden' if c['hidden'] else ''}] {c['file']}")
                    print("   " + c["doc"].replace("\n", "\n   "))
                    for f in c["fields"]:
                        print(f"   - {f['name']} : {f['type']} = {f['default']} {f['range']} | {f['tooltip']} | {f['doc']}")
    else:
        main()
