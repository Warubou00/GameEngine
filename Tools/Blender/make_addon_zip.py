# ==========================================================================
# Blender アドオン tsumugi_fbx_io を zip にする (BA1)
#   python Tools/Blender/make_addon_zip.py [--out <フォルダ>]  → <フォルダ (既定 Tools/Blender/dist)>/tsumugi_fbx_io-<版>.zip
#   (Tools/make_package.py が Package/Tools/Blender に作る。BA4)
#   Blender : Edit > Preferences > Get Extensions > (右上の v) Install from Disk... でこの zip を選ぶ
# ==========================================================================
import argparse
import os
import re
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(HERE, "tsumugi_fbx_io")
DIST = os.path.join(HERE, "dist")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", default=DIST)
    out_dir = os.path.abspath(parser.parse_args().out)
    with open(os.path.join(SRC, "blender_manifest.toml"), encoding="utf-8") as f:
        version = re.search(r'^version\s*=\s*"([^"]+)"', f.read(), re.M).group(1)
    os.makedirs(out_dir, exist_ok=True)
    out = os.path.join(out_dir, f"tsumugi_fbx_io-{version}.zip")
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        for root, dirs, files in os.walk(SRC):
            dirs[:] = [d for d in dirs if d != "__pycache__"]
            for name in sorted(files):
                if name.endswith((".pyc", ".pyo")):
                    continue
                path = os.path.join(root, name)
                z.write(path, os.path.relpath(path, SRC))   # manifest が zip の一番上に来るように
    print(out)


if __name__ == "__main__":
    main()
