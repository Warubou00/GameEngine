# ==========================================================================
# Tsumugi FBX IO : Tsumugi Engine の xxx.mod.fbx / xxx.skl.fbx / xxx.anm.fbx を Blender から書き出す / 読み込む
#   BA1 : 決まった設定での書き出し (モデル / スケルトン / 今のアクション 1 本)
#   BA2 : クリップの一覧 (1 クリップ = 1 ファイル。範囲で切り出し / まとめて書き出し)
#   BA3 : 読み込み (モデル / スケルトン / 何本ものアニメーションを今のアーマチュアのクリップに)。File > Import とサイドバー
#   BA4 : チェックの画面 (結果の一覧と直すボタン)
#   HB1 : 髪のボーン (髪のメッシュの毛束ごとに鎖のボーンを作る)
#   HB2 : 髪のボーンの重み / Reweight / Remove / Check の警告
#   HB3 : 面の印 (つながった髪) / UV で根元 / カーブから骨。HB4 : パネルの仕上げ、1.1.0
#   TX  : テクスチャ (書き出しで <Base>_Textures に写す / 埋め込む、チェックと直す、読み込みで付け直す)、1.2.0
#   TS3 : Toon Parts (Face / Skin / Hair / Eye / Cloth のマテリアル分け、髪の骨の重みで Auto Hair、輪郭線の太さを頂点の色の A に)、1.3.0
#   ST2 : Mesh LOD (Make LODs で Name_LOD1 ... を作る / Check LODs)、1.5.0
#   ST4 : Stage (大きな地形を Name_Chunk_X_Y に分ける / 全ブロックの LOD / 境目の帯 / 当たり Name_COL / Check / Export)、1.6.0
#   入れ方 : Blender 5.x は Edit > Preferences > Get Extensions > Install from Disk でこのフォルダの zip を選ぶ
#            (blender_manifest.toml があるので拡張機能として入る。bl_info は古い入れ方用)
# ==========================================================================

bl_info = {
    "name": "Tsumugi FBX IO",
    "author": "Tsumugi Engine",
    "version": (1, 6, 0),
    "blender": (4, 4, 0),
    "location": "View3D > Sidebar > Tsumugi, File > Import",
    "description": "Import / export .mod.fbx / .skl.fbx / .anm.fbx for Tsumugi Engine, and make hair bones",
    "category": "Import-Export",
}

if "bpy" in locals():   # Blender の「スクリプトの読み直し」
    import importlib
    importlib.reload(fbx_settings)
    importlib.reload(properties)
    importlib.reload(texture_io)
    importlib.reload(export_ops)
    importlib.reload(clip_ops)
    importlib.reload(check_ops)
    importlib.reload(retarget)
    importlib.reload(import_ops)
    importlib.reload(hair_build)
    importlib.reload(hair_weights)
    importlib.reload(hair_ops)
    importlib.reload(toon_parts)
    importlib.reload(face_shadow)
    importlib.reload(lod_ops)
    importlib.reload(stage_ops)
    importlib.reload(ui)

import bpy

from . import fbx_settings, properties, texture_io, export_ops, clip_ops, check_ops, retarget, import_ops, hair_build, hair_weights, hair_ops, toon_parts, face_shadow, lod_ops, stage_ops, ui

_modules = (properties, export_ops, clip_ops, check_ops, import_ops, hair_ops, toon_parts, face_shadow, lod_ops, stage_ops, ui)


def register():
    for m in _modules:
        m.register()


def unregister():
    for m in reversed(_modules):
        m.unregister()
