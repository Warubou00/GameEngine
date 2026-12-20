# -*- coding: utf-8 -*-
"""
Cubism の D3D11 用シェーダー (CubismEffect.fx + CubismBlendMode.fx) を、
D3D12 版のレンダラーに埋め込む C++ のヘッダー (CubismShaderSource_D3D12.inc) にする。

  python make_shader_source.py [SDK のフォルダ]

  - SDK のフォルダの既定は、リポジトリの直下の CubismSdkForNative-5-r.5
  - D3D11 版は実行時に FrameworkShaders/*.fx をファイルから読むが、D3D12 版はファイルを要らなくするため埋め込む
  - シェーダーの中身は D3D11 版と同じ (cbuffer は b0、テクスチャ t0-t2、サンプラー s0-s2)。SDK を更新したら作り直すこと
"""
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", "..", "..", ".."))
SDK = sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, "CubismSdkForNative-5-r.5")
SHADER_DIR = os.path.join(SDK, "Framework", "src", "Rendering", "D3D11", "Shaders")
FILES = ["CubismEffect.fx", "CubismBlendMode.fx"]
OUT = os.path.join(HERE, "CubismShaderSource_D3D12.inc")

# MSVC の文字列リテラルは 1 個 16KB 程度までなので、行の切れ目で分けて並べる (連結後は 64KB まで)
CHUNK = 12000


def main():
    text = ""
    for name in FILES:
        with open(os.path.join(SHADER_DIR, name), "r", encoding="utf-8-sig") as f:
            text += f.read().replace("\r\n", "\n") + "\n"
    if ")CSM\"" in text:
        raise SystemExit("区切りの文字列がシェーダーの中にある")

    chunks = []
    cur = ""
    for line in text.splitlines(keepends=True):
        if len(cur) + len(line) > CHUNK:
            chunks.append(cur)
            cur = ""
        cur += line
    if cur:
        chunks.append(cur)

    total = sum(len(c.encode("utf-8")) for c in chunks)
    if total >= 65000:
        raise SystemExit("シェーダーが大きすぎる (%d byte)。リテラルを分けた配列にすること" % total)

    out = []
    out.append("// このファイルは make_shader_source.py が作った物。手で直さないこと\r\n")
    out.append("// 元 : CubismSdkForNative/Framework/src/Rendering/D3D11/Shaders/" + " + ".join(FILES) + "\r\n")
    out.append("// Copyright(c) Live2D Inc. All rights reserved. (Live2D Open Software license)\r\n")
    out.append("static const char s_cubismShaderSource[] =\r\n")
    for c in chunks:
        out.append('R"CSM(' + c.replace("\n", "\r\n") + ')CSM"\r\n')
    out.append(";\r\n")
    with open(OUT, "w", encoding="utf-8-sig", newline="") as f:
        f.write("".join(out))
    print("wrote %s (%d byte, %d chunks)" % (OUT, total, len(chunks)))


if __name__ == "__main__":
    main()
