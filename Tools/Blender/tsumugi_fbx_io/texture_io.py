# ==========================================================================
# テクスチャ (TX) : モデル (.mod.fbx) のテクスチャを、エンジンでも Blender でも必ず見つかるようにする
#
# 書き出し (stage) :
#   FBX に書かれる画像 (Blender の FBX 書き出しが Principled BSDF から拾う物と同じ) を、書き出しの前に 1 つずつ用意する
#     COPY  (既定) : FBX の隣の <Base>_Textures/ に写し、FBX には相対パス (<Base>_Textures/xxx.png) を書く
#     EMBED        : 一時フォルダに用意して FBX の中に入れる (エンジンは Library/FbxTextures に出し、マテリアルの隣に写して使う)
#   画像の中身の取り方 :
#     ディスクのファイル (変更なし)              → そのまま写す
#     .blend に入れた画像 (packed)               → 入っているバイトを書く
#     作った画像 / 変えて保存していない画像 /
#     ファイルが消えたが Blender に画素がある    → 画素を PNG に書く
#     エンジンが読めない形式 (exr / tif / webp …) → 画素を PNG に書く
#     どこにも無い (ファイルも画素も無い)          → 書けない (チェックで注意。Find Textures で探せる)
#   書き出しの間だけ画像の filepath_raw を用意したファイルに替え、終わったら必ず元に戻す (.blend の画像は変えない)
#   .blend を保存していなくても動く (パスは全部 絶対パス で扱う)
#
# チェック (check_items) : ファイルが無い / 読めない / Blender の中にしか無い / Base Color が画像に直接つながっていない
# 直す : FIND (名前で探して付け直す) / PACK (.blend に入れる)
#
# 読み込み (after_import) : import_scene.fbx の後で
#   1. FBX に入っていた画像 (Blender が packed にする) / .fbm の一時フォルダの画像 → .blend に入れる (一時フォルダに頼らない)
#   2. 見つからない画像 → エンジンと同じ順で探す (相対 / 絶対 / FBX の隣 / <Base>_Textures / FBX のフォルダの下)
#   3. Base Color に画像が無いマテリアル → <Model>_Materials/<マテリアル名>.material.json の texture を付ける
#   4. 読み込みで新しくできた .fbm フォルダは消す (エンジンの Assets に一時ファイルを残さない)
# ==========================================================================
import json
import os
import re
import shutil
import tempfile
from contextlib import contextmanager

import bpy

TEXTURE_FOLDER_SUFFIX = "_Textures"
MATERIAL_FOLDER_SUFFIX = "_Materials"
ENGINE_EXTS = {".png", ".jpg", ".jpeg", ".bmp", ".tga", ".dds"}   # エンジン (AssetDatabase) がテクスチャとして読む形式

# FBX の書き出しが見る Principled BSDF のテクスチャ (io_scene_fbx の PRINCIPLED_TEXTURE_SOCKETS_TO_FBX と同じ)
try:
    from io_scene_fbx.export_fbx_bin import PRINCIPLED_TEXTURE_SOCKETS_TO_FBX as _SOCKETS
    TEXTURE_SOCKETS = tuple(dict.fromkeys(s for s, _ in _SOCKETS))
except Exception:   # noqa: BLE001  (FBX のアドオンが無い / 形が変わった時)
    TEXTURE_SOCKETS = ("base_color_texture", "alpha_texture", "emission_strength_texture", "emission_color_texture",
                       "normalmap_texture", "specular_texture", "roughness_texture", "metallic_texture")

# 画像の状態
FILE = "FILE"          # ディスクのファイルを写せる
PACKED = "PACKED"      # .blend に入っている
MEMORY = "MEMORY"      # Blender の中に画素だけある (作った / 保存していない / ファイルが消えた)
MISSING = "MISSING"    # どこにも無い
UNREADABLE = "UNREADABLE"   # ファイルはあるが読めない


# ---------------------------------------------------------------------
# 使っている画像
# ---------------------------------------------------------------------

def _wrapper(mat, readonly=True):
    from bpy_extras import node_shader_utils
    return node_shader_utils.PrincipledBSDFWrapper(mat, is_readonly=readonly)


def mesh_materials(meshes):
    found = []
    for o in meshes:
        if o.type != "MESH":
            continue
        for slot in o.material_slots:
            m = slot.material
            if m is not None and m not in found:
                found.append(m)
    return found


def material_images(mat):
    """FBX に書かれる (ソケット, 画像)。ノードを使わないマテリアルは無し"""
    if mat.node_tree is None:   # use_nodes は Blender 6.0 で無くなる (5.x では常にノード)
        return []
    try:
        w = _wrapper(mat)
    except Exception:   # noqa: BLE001
        return []
    result = []
    for sock in TEXTURE_SOCKETS:
        tex = getattr(w, sock, None)
        if tex is not None and tex.image is not None:
            result.append((sock, tex.image))
    return result


def used_images(meshes):
    """[(画像, [(マテリアル, ソケット)])] (重複なし、見つけた順)"""
    order, uses = [], {}
    for m in mesh_materials(meshes):
        for sock, img in material_images(m):
            if img not in uses:
                order.append(img)
                uses[img] = []
            uses[img].append((m, sock))
    return [(img, uses[img]) for img in order]


def abs_path(img):
    if not img.filepath:
        return ""
    try:
        return os.path.normpath(bpy.path.abspath(img.filepath, library=img.library))
    except Exception:   # noqa: BLE001
        return ""


def _has_pixels(img):
    """画素があるか (読めていなければ読んでみる。ファイルが無ければ 0 × 0)"""
    if img.has_data:
        return True
    try:
        return img.size[0] > 0 and img.size[1] > 0
    except Exception:   # noqa: BLE001
        return False


def image_state(img):
    if img.packed_file is not None:
        return PACKED
    if img.source == "FILE":
        path = abs_path(img)
        exists = bool(path) and os.path.isfile(path)
        if exists and not img.is_dirty:
            if os.path.splitext(path)[1].lower() in ENGINE_EXTS:
                return FILE   # 中身を開かずに写せる (大きな画像を読まないで済む)
            return MEMORY if _has_pixels(img) else UNREADABLE
        if _has_pixels(img):
            return MEMORY
        return UNREADABLE if exists else MISSING
    if img.source == "GENERATED":
        return MEMORY
    return MEMORY if _has_pixels(img) else MISSING   # 動画 / 連番 などは今の 1 枚を PNG に


def only_in_blender(img):
    """画素が Blender の中にしか無い (作った / 変えて保存していない / ファイルが消えた)。形式だけの MEMORY (tif など) は違う"""
    if image_state(img) != MEMORY:
        return False
    return img.is_dirty or not os.path.isfile(abs_path(img))


def describe(img):
    path = abs_path(img)
    return path if path else "(no file)"


# ---------------------------------------------------------------------
# ファイル名と中身
# ---------------------------------------------------------------------

_BAD = re.compile(r'[\\/:*?"<>|#]')


def _sniff_ext(data):
    head = bytes(data[:4])
    if head.startswith(b"\x89PNG"):
        return ".png"
    if head.startswith(b"\xff\xd8"):
        return ".jpg"
    if head.startswith(b"BM"):
        return ".bmp"
    if head.startswith(b"DDS "):
        return ".dds"
    return ""


def file_name(img, state):
    """<Base>_Textures の中の名前 (拡張子はエンジンが読める物)"""
    src = os.path.basename(img.filepath.replace("\\", "/")) if img.filepath else ""
    stem, ext = os.path.splitext(src or img.name)
    if not src:   # 画像の名前が "Image_0.jpg" の様に拡張子を持つ事がある
        ext = ext if ext.lower() in ENGINE_EXTS else ""
        stem = stem if ext else img.name
    stem = _BAD.sub("_", stem).strip().strip(".") or "Texture"
    ext = ext.lower()
    if state == PACKED:
        ext = _sniff_ext(img.packed_file.data) or ext
        if ext not in ENGINE_EXTS:
            ext = ".png"
    elif state == MEMORY or ext not in ENGINE_EXTS:
        ext = ".png"
    return stem + ext


def _write_if_changed(path, data):
    """同じ中身なら書かない (エンジンが見張っていて、書くと読み直しになる)"""
    if os.path.isfile(path) and os.path.getsize(path) == len(data):
        with open(path, "rb") as f:
            if f.read() == data:
                return False
    with open(path, "wb") as f:
        f.write(data)
    return True


def _pixels_png(img):
    """画素 → 8 bit PNG のバイト (色空間は元のまま。float の画像は sRGB に直してから)"""
    import numpy as np
    w, h = img.size
    px = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(px)
    if img.is_float and img.colorspace_settings.name not in {"Non-Color", "Raw", "Linear Rec.709", "Generic Data"}:
        rgb = px.reshape(-1, 4)[:, :3]
        rgb[:] = np.clip(rgb, 0.0, 1.0)
        rgb[:] = np.where(rgb <= 0.0031308, rgb * 12.92, 1.055 * np.power(rgb, 1.0 / 2.4) - 0.055)
    tmp = bpy.data.images.new("__tsumugi_texture_tmp", w, h, alpha=True, float_buffer=False)
    try:
        try:
            tmp.colorspace_settings.name = img.colorspace_settings.name
        except TypeError:
            pass
        tmp.pixels.foreach_set(px)
        fd, tmp_path = tempfile.mkstemp(suffix=".png")
        os.close(fd)
        try:
            tmp.filepath_raw = tmp_path
            tmp.file_format = "PNG"
            tmp.save()
            with open(tmp_path, "rb") as f:
                data = f.read()
        finally:
            os.remove(tmp_path)
    finally:
        bpy.data.images.remove(tmp)
    return data


def write_image(img, state, path):
    """img の中身を path に書く。戻り値 = 書いたか (同じ中身なら False)"""
    ext = os.path.splitext(path)[1].lower()
    if state == FILE and os.path.splitext(abs_path(img))[1].lower() == ext:
        with open(abs_path(img), "rb") as f:
            return _write_if_changed(path, f.read())
    if state == PACKED:
        data = bytes(img.packed_file.data)
        if (_sniff_ext(data) or os.path.splitext(img.filepath)[1].lower()) == ext:
            return _write_if_changed(path, data)
    if not _has_pixels(img):
        raise OSError(f"no pixels in '{img.name}'")
    return _write_if_changed(path, _pixels_png(img))


# ---------------------------------------------------------------------
# 書き出し
# ---------------------------------------------------------------------

def texture_dir(export_dir, base):
    return os.path.join(export_dir, base + TEXTURE_FOLDER_SUFFIX)


@contextmanager
def staged(meshes, folder):
    """書き出しの間だけ、使う画像を folder に用意して filepath_raw をそこに向ける。
    yield = {"written": [書いたファイル], "files": [用意したファイル], "skipped": [(画像の名前, 理由)]}"""
    info = {"written": [], "files": [], "skipped": []}
    changed = []   # (画像, 前の filepath_raw)
    names = {}     # 小文字の名前 → 画像 (同じ名前の別の画像は _1 を付ける)
    try:
        images = used_images(meshes)
        if images:
            os.makedirs(folder, exist_ok=True)
        for img, _ in images:
            state = image_state(img)
            if state in (MISSING, UNREADABLE):
                info["skipped"].append((img.name, f"{'not found' if state == MISSING else 'cannot be read'}: {describe(img)}"))
                continue
            name = file_name(img, state)
            stem, ext = os.path.splitext(name)
            i = 1
            while name.lower() in names and names[name.lower()] is not img:
                name = f"{stem}_{i}{ext}"
                i += 1
            names[name.lower()] = img
            path = os.path.join(folder, name)
            try:
                if write_image(img, state, path):
                    info["written"].append(path)
            except (OSError, RuntimeError) as e:
                info["skipped"].append((img.name, str(e)))
                continue
            info["files"].append(path)
            changed.append((img, img.filepath_raw))
            img.filepath_raw = path   # filepath (更新で読み直す) ではなく raw : 中身はそのまま
        yield info
    finally:
        for img, prev in changed:
            img.filepath_raw = prev


@contextmanager
def staged_for_export(meshes, export_dir, base, mode):
    """mode = COPY : <Base>_Textures / EMBED : 一時フォルダ (終わったら消す)"""
    if mode == "EMBED":
        tmp = tempfile.mkdtemp(prefix="tsumugi_tex_")
        try:
            with staged(meshes, tmp) as info:
                yield info
        finally:
            shutil.rmtree(tmp, ignore_errors=True)
    else:
        with staged(meshes, texture_dir(export_dir, base)) as info:
            yield info


# ---------------------------------------------------------------------
# チェック
# ---------------------------------------------------------------------

FIX_FIND = "FIND_TEXTURES"
FIX_PACK = "PACK_TEXTURES"


def check_items(meshes, base):
    """[(重さ, 文, 直し方)]"""
    items = []
    folder = base + TEXTURE_FOLDER_SUFFIX
    for img, uses in used_images(meshes):
        mats = ", ".join(sorted({m.name for m, _ in uses}))
        state = image_state(img)
        if state == MISSING:
            items.append(("WARNING", f"texture '{img.name}' ({mats}) : the file is missing ({describe(img)}) and Blender has no pixels, "
                                      f"so it is not exported (Find Textures, or relink it in the Image Editor)", FIX_FIND))
        elif state == UNREADABLE:
            items.append(("WARNING", f"texture '{img.name}' ({mats}) : the file cannot be read ({describe(img)}), so it is not exported", FIX_FIND))
        elif only_in_blender(img):
            why = ("was made in Blender" if img.source == "GENERATED" else
                   "has unsaved changes" if img.is_dirty else
                   "has no file any more")
            items.append(("WARNING", f"texture '{img.name}' ({mats}) {why} : it is exported from Blender's pixels into {folder}/, "
                                      f"but is lost when Blender closes (Pack it into the .blend, then save the .blend)", FIX_PACK))
    # Base Color : 画像ノードはあるのに Base Color に直接つながっていない → エンジンは色のテクスチャ無し
    for m in mesh_materials(meshes):
        if m.node_tree is None:
            continue
        if any(sock == "base_color_texture" for sock, _ in material_images(m)):
            continue
        if any(n.type == "TEX_IMAGE" and n.image is not None for n in m.node_tree.nodes):
            items.append(("WARNING", f"material '{m.name}' : no image is connected directly to Base Color "
                                      f"(the engine uses only the Base Color image; nodes in between are not exported)", ""))
    return items


def find_candidates(img, roots):
    """名前 (大文字小文字は見ない) で探す。roots = 探すフォルダ (順に、直下 → 下の階層 3 段まで)"""
    name = os.path.basename(img.filepath.replace("\\", "/")) if img.filepath else img.name
    want = {name.lower()}
    stem = os.path.splitext(name)[0].lower()
    for ext in ENGINE_EXTS:   # 書き出しで PNG にした物も (Image_0.jpg → Image_0.png)
        want.add(stem + ext)
    for root in roots:
        if not root or not os.path.isdir(root):
            continue
        base_depth = root.rstrip("\\/").count(os.sep)
        for cur, dirs, files in os.walk(root):
            if cur.count(os.sep) - base_depth >= 3:
                dirs[:] = []
            dirs[:] = [d for d in dirs if not d.startswith(".") and d.lower() not in {"library", "temp", "obj", "bin"}]
            hit = next((f for f in files if f.lower() == name.lower()), None) or next((f for f in files if f.lower() in want), None)
            if hit:
                return os.path.join(cur, hit)
    return None


def fix_find(meshes, roots):
    """見つからない / 読めない画像を名前で探して付け直す。戻り値 = 直した数"""
    n = 0
    for img, _ in used_images(meshes):
        if image_state(img) not in (MISSING, UNREADABLE):
            continue
        found = find_candidates(img, roots)
        if found is None:
            continue
        img.filepath = found
        img.reload()
        if _has_pixels(img):
            n += 1
    return n


def fix_pack(meshes):
    """Blender の中にしか無い画像を .blend に入れる。戻り値 = 入れた数"""
    n = 0
    for img, _ in used_images(meshes):
        if not only_in_blender(img):
            continue
        # img.pack() はディスクのファイルを読む (ファイルが消えた画像は失敗、作った画像は何もしない) → 画素を PNG にして入れる
        data = _pixels_png(img)
        img.pack(data=data, data_len=len(data))
        if img.source != "FILE":
            img.source = "FILE"   # 作った画像 : 入れた PNG を使う画像にする (そのままだと作り直されて packed が使われない)
        n += 1
    return n


# ---------------------------------------------------------------------
# 読み込み
# ---------------------------------------------------------------------

def _model_stem(path):
    name = os.path.basename(path)
    for ext in (".mod.fbx", ".skl.fbx", ".anm.fbx", ".fbx"):
        if name.lower().endswith(ext):
            return name[: -len(ext)]
    return os.path.splitext(name)[0]


def _project_file(fbx_path, asset_path):
    """"Assets/..." (エンジンのアセットのパス) → ファイル。FBX のパスの中の Assets フォルダの親をプロジェクトとする"""
    if os.path.isabs(asset_path):
        return asset_path if os.path.isfile(asset_path) else None
    parts = os.path.abspath(fbx_path).split(os.sep)
    for i in range(len(parts) - 1, -1, -1):
        if parts[i].lower() == "assets":
            cand = os.path.join(os.sep.join(parts[:i]) or os.sep, *asset_path.replace("\\", "/").split("/"))
            if os.path.isfile(cand):
                return cand
    return None


_SAFE = re.compile(r'[\\/:*?"<>|#]')


def material_json(fbx_path, mat_name):
    """<Model>_Materials/<名前>.material.json の texture → (ファイル, 色)。無ければ (None, None)"""
    folder = os.path.join(os.path.dirname(os.path.abspath(fbx_path)), _model_stem(fbx_path) + MATERIAL_FOLDER_SUFFIX)
    if not os.path.isdir(folder):
        return None, None
    for name in (mat_name, re.sub(r"\.\d{3}$", "", mat_name)):   # 同じ名前があって Material.001.001 になった時
        file = os.path.join(folder, _SAFE.sub("_", name).strip().rstrip(".") + ".material.json")
        if not os.path.isfile(file):
            continue
        try:
            with open(file, encoding="utf-8-sig") as f:
                data = json.load(f)
        except (OSError, ValueError):
            return None, None
        tex = data.get("texture")
        path = tex.get("path") if isinstance(tex, dict) else tex if isinstance(tex, str) else None
        return (_project_file(fbx_path, path) if path else None), data.get("color")
    return None, None


def search_roots(fbx_path):
    folder = os.path.dirname(os.path.abspath(fbx_path))
    stem = _model_stem(fbx_path)
    return [os.path.join(folder, stem + TEXTURE_FOLDER_SUFFIX), os.path.join(folder, stem + MATERIAL_FOLDER_SUFFIX), folder]


def _is_under(path, folder):
    try:
        return os.path.commonpath([os.path.abspath(path).lower(), os.path.abspath(folder).lower()]) == os.path.abspath(folder).lower()
    except ValueError:
        return False


def before_import(fbx_path):
    """読み込みの前に覚える物 (後で restore_names → after_import に渡す)。
    今あるマテリアルの名前を読み込みの間だけよける : 同じ名前があると読んだ物が Material.002 などになり、
    FBX での名前 (= .material.json のファイル名) が分からなくなる (以前はそれで json を見つけられなかった)"""
    fbm = os.path.splitext(os.path.abspath(fbx_path))[0] + ".fbm"
    kept = [(m, m.name) for m in bpy.data.materials if m.library is None]
    for i, (m, _) in enumerate(kept):
        m.name = f"__tsumugi_keep_{i}"
    return {"images": set(bpy.data.images), "fbm": fbm, "fbm_existed": os.path.exists(fbm), "kept": kept, "fbx_names": {}}


def restore_names(state):
    """よけた名前を戻す (読み込みが失敗しても必ず呼ぶ。2 回目以降は何もしない)。読んだマテリアルの FBX での名前を覚える"""
    kept = state.get("kept")
    if not kept:
        return
    state["kept"] = None
    old = {m for m, _ in kept}
    new = [m for m in bpy.data.materials if m not in old and m.library is None]
    for i, m in enumerate(new):
        state["fbx_names"][m] = m.name
        m.name = f"__tsumugi_new_{i}"
    for m, name in kept:
        m.name = name
    for m in new:
        m.name = state["fbx_names"][m]   # 同じ名前があれば Blender が .001 を付ける (前と同じ)


def after_import(fbx_path, objects, state):
    """戻り値 = 注意の文の並び"""
    warnings = []
    restore_names(state)
    fbm = state["fbm"]
    new_images = [i for i in bpy.data.images if i not in state["images"]]
    roots = search_roots(fbx_path)
    for img in new_images:
        path = abs_path(img)
        if img.packed_file is not None:
            continue   # FBX に入っていた (Blender 4.x / 5.x は packed にする)
        if path and _is_under(path, fbm) and os.path.isfile(path) and _has_pixels(img):
            img.pack()   # .fbm の一時フォルダ (古い Blender / 他のツール) → .blend に入れる
            continue
        if _has_pixels(img):
            continue
        found = find_candidates(img, roots)
        if found is not None:
            img.filepath = found
            img.reload()
    # Base Color に画像が無いマテリアル → .material.json
    for m in mesh_materials([o for o in objects if o.type == "MESH"]):
        if any(sock == "base_color_texture" and _has_pixels(img) for sock, img in material_images(m)):
            continue
        file, _ = material_json(fbx_path, state["fbx_names"].get(m, m.name))
        if file is None:
            continue
        img = bpy.data.images.load(file, check_existing=True)
        old = next((i for sock, i in material_images(m) if sock == "base_color_texture"), None)
        try:
            w = _wrapper(m, readonly=False)
            w.base_color_texture.image = img
            w.base_color = (1.0, 1.0, 1.0)
        except Exception as e:   # noqa: BLE001
            warnings.append(f"material '{m.name}' : could not connect {os.path.basename(file)} ({e})")
        if old is not None and old is not img and old.users == 0 and old in new_images:
            bpy.data.images.remove(old)   # 見つからなかった仮の画像 (読み込みが作った物) は残さない
    for m in mesh_materials([o for o in objects if o.type == "MESH"]):
        for sock, img in material_images(m):
            if not _has_pixels(img):
                warnings.append(f"material '{m.name}' : texture '{img.name}' was not found ({describe(img)})")
    if not state["fbm_existed"] and os.path.isdir(fbm):
        still_used = [i for i in bpy.data.images if i.packed_file is None and _is_under(abs_path(i), fbm)]
        if not still_used:
            shutil.rmtree(fbm, ignore_errors=True)
    return warnings
