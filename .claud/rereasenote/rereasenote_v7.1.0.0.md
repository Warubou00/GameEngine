# Tsumugi Engine v7.1.0.0 リリースノート

- 前の版 : v7.0.0.0（develop `aeb85ee`）
- この版 : v7.1.0.0（ブランチ `feature/tx-addon-textures`）
- 日付 : 2026-12-11
- **Blender アドオン Tsumugi FBX IO を 1.2.0 にして、モデルのテクスチャを書き出し / 読み込みの両方で正しく扱うようにした**。
  以前は FBX に画像のパスを書くだけ（`embed_textures=False, path_mode="AUTO"`）で、Blender の画像が消えたフォルダ（Meshy の FBX を読んだ時の
  `.fbm` など）を指していると、エンジンはテクスチャを見つけられず、色だけのマテリアルを作っていた。
  今は書き出しの前に画像を `<Base>_Textures/` に用意して相対パスで書く（または FBX に埋め込む）。チェックの画面に注意と直すボタン、
  読み込みでテクスチャを付け直す処理を足した。マニュアルに節。
  **エンジン（C# / C++ / シェーダー / ファイルの形）のコードは変えていない**。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v7.0.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.1.0.0 で開けます。**
エンジンのコードは v7.0.0.0 と同じです（変わったのは版の番号とマニュアルだけ）。アドオンは Blender の中で動く道具です。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード / シーン / アセット / C++ の DLL / シェーダー | 変わらない |
| `.mod.fbx` / `.skl.fbx` / `.anm.fbx` の読み方 | 変わらない（テクスチャの探し方も前と同じ : 埋め込み → 相対 → 絶対 → FBX の隣 → 名前） |
| アドオンで書いた `.mod.fbx` | 隣に `<Base>_Textures/` ができ、エンジンが画像をテクスチャのアセットとして取り込む（`.meta` と DDS のキャッシュができる） |
| マニュアル（Help > Editor Manual） | 「Blender アドオン」の章に節「テクスチャ」、チェックの表に 3 行 |
| Blender アドオン | 1.1.0 → 1.2.0（Package の zip を入れ直す） |

### 既存のプロジェクトの確認結果（2026-12-11）

エンジンのコードに違いが無い（`git diff aeb85ee` で `Engine.props` 以外のエンジンの差が無い）ので、次のプロジェクトはどれも **そのまま上げてよい**。

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | そのまま |

確かめる PowerShell（リポジトリで。エンジンのソースに違いが無ければ何も出ない）:

```powershell
git -C D:\GameEngine_git diff --name-only aeb85ee -- CSharp_console/GameEngine.Runtime CSharp_console/GameEngine.Editor CSharp_console/GameEngine.Player RHI Renderer Core Audio Physics
```

### 前の版で書き出したモデルを直すには

1. Blender で画像を正しいファイルに付け直す（チェックの **Find Textures** は書き出し先 / `<Base>_Textures` / `.blend` の隣を名前で探す。
   別の名前のファイルなら Image Editor で付け直す）
2. **Export All**（または Model）で書き出し直す → `<Base>_Textures/` に画像ができる
3. エンジンのマテリアル `<Base>_Materials/*.material.json` は一度できると書き換えられない。前にテクスチャ無しで作られていたら、
   エディターでマテリアルの Texture を付けるか、json を消して作り直させる

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- エンジン（GameEngine）: なし
- Blender アドオン（Python。`Tools/Blender/tsumugi_fbx_io`）:
  - `texture_io.py`（新しいモジュール。書き出しの準備 `staged` / チェック `check_items` / 直す `fix_find`・`fix_pack` / 読み込み `before_import`・`restore_names`・`after_import`）
  - `Object.tsumugi.texture_mode`（`COPY` = `<Base>_Textures` に写す（既定）/ `EMBED` = FBX に入れる）。パネルの **Textures**
  - チェックの直すボタン **Find Textures**（`FIND_TEXTURES`）/ **Pack into .blend**（`PACK_TEXTURES`）
  - `export_ops.export_model(context, arm, textures=None)`（`textures` に書いた / 用意した / 書けなかった画像が入る）
  - `fbx_settings.model(deform_only, texture_mode="COPY")`
- テスト : `FbxCheck textures <mod.fbx> <expected.json>`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| `.mod.fbx` の画像のパス | Blender の画像のパスそのまま（`path_mode AUTO`。書き出し先の外なら絶対パス） | `<Base>_Textures/xxx.png` の相対パス（`RELATIVE`）。EMBED なら FBX の中 |
| 画像の中身 | 書かない（パスだけ） | ディスクのファイルは写す。packed はバイト、作った / 保存していない / ファイルが消えた画像と、エンジンが読めない形式（tif など）は画素から PNG。中身が同じなら書き直さない |
| 書き出しの後の `.blend` の画像 | — | 変わらない（書き出しの間だけ `filepath_raw` を替えて戻す） |
| 書き出しの報告 | — | 中身が変わったテクスチャのファイルも「Exported」に並ぶ。書けなかった画像は注意 |
| チェック | — | 画像のファイルが無い / 読めない（Find Textures）、Blender の中にしか無い（Pack into .blend）、Base Color に画像が直接つながっていない |
| `Import Tsumugi Model` | Blender の FBX 読み込みのまま（無い画像は空の画像） | FBX に入っていた画像 / `.fbm` の画像は `.blend` に入れる。無い画像は FBX の隣 / `<Base>_Textures` / `<Base>_Materials` を名前で探す。Base Color に画像が無ければ `<Base>_Materials/<マテリアル名>.material.json` の texture。新しくできた `.fbm` は消す。見つからない画像は注意 |
| 読み込みの間のマテリアルの名前 | — | 今あるマテリアルの名前を読み込みの間だけよける（同じ名前があっても FBX での名前で json を探すため）。終わると前と同じ名前に戻る |
| Package | `Tools/Blender/tsumugi_fbx_io-1.1.0.zip` | `Tools/Blender/tsumugi_fbx_io-1.2.0.zip` |

### 2-3. 決まり

- エンジンが使うのは Base Color（FBX の DiffuseColor）の画像だけ。法線 / 粗さ / 金属の画像も `<Base>_Textures` に書くが、エンジンは読まない
- 書き出す画像 = Blender の FBX 書き出しが Principled BSDF から拾う物（Base Color などに画像ノードが直接つながっている物。法線は Normal Map ノード越し）
- ファイル名は元のファイル名（無ければ画像の名前）。同じ名前の別の画像は `_1` を付ける。古いファイルは消さない

### 2-4. できていない所（正直に）

- **Find Textures** は名前が同じファイルしか見つけない（Meshy の `.fbm` の `Image_0.jpg` と、元の `...texture.png` の様に名前が違うと手で付け直す）
- 書き出しは `.material.json` を書き換えない（エンジンの決まりどおり）。前にテクスチャ無しで作られた json は手で直す
- float の画像（exr / hdr）を PNG にする時は 8 bit に丸める（sRGB に直してから）
- Blender の画面でのボタンのクリックはしていない（operator を MCP から呼んで確かめた）

---

## 3. アップグレードの手順

1. ランチャーで版 7.1.0.0 を選んでプロジェクトを開く（7.0.0.0 以前のエディターも Package に残してある）
2. Blender のアドオンを入れ直す : `Package/Tools/Blender/tsumugi_fbx_io-1.2.0.zip` を Edit > Preferences > Get Extensions > Install from Disk で選ぶ
   （1.1.0 の上に入る。設定・クリップの一覧は .blend に残っている。Textures は既定の Copy になる）

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.1.0.0 と履歴
- `Docs/Manual/template.html` : 節「テクスチャ」、目次、書き出し / 読み込みの説明、チェックの表、テストの説明
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し（make_manual.py / make_reference.py）
- `Tools/Blender/tsumugi_fbx_io/` : `__init__.py`（1.2.0）/ `blender_manifest.toml`（1.2.0）/ `properties.py`（`texture_mode`）/ `ui.py`（Textures）/
  `fbx_settings.py`（`model` の path_mode / embed）/ `export_ops.py`（書き出しで準備、チェック）/ `check_ops.py`（Find Textures / Pack）/ `import_ops.py`（読み込みで付け直す）
- `Tools/Blender/tests/run_tests.ps1` : テクスチャのテスト（書き出したフォルダを動かしても見つかるか、EMBED）
- `Tools/Blender/tests/FbxCheck/Program.cs` : `textures` のコマンド

### 足したファイル（リポジトリ）

- `Tools/Blender/tsumugi_fbx_io/texture_io.py`
- `Tools/Blender/tests/texture_synthetic.py`
- `.claud/rereasenote/rereasenote_v7.1.0.0.md`（これ）
- `.claud/log/tx_addon_textures_2026-12-11.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.1.0.0/`（前の版のフォルダは残す）
- `Package/Tools/Blender/tsumugi_fbx_io-1.2.0.zip`

### 消したファイル

- なし（リポジトリ）

### テスト

- アドオン（`Tools/Blender/tests/run_tests.ps1`、Blender 5.3）: ALL PASS
  - 今までの書き出し / 読み込み / 髪 / Girl の往復（変わらず）
  - textures（`texture_synthetic.py`）: ディスクの png / packed の jpg / ファイルが消えた画像 / tif / 作った画像 / どこにも無い画像 / Mix 越し、
    `.blend` は保存しない。チェックの注意 4 つ、Find Textures と Pack、COPY と EMBED の書き出し、画素の色、書き出し後のパスが元のまま、
    同じ中身は書き直さない、読み込み（COPY / EMBED / `.material.json`。同じ名前のマテリアルが前からある時も）
  - FbxCheck textures : COPY の書き出しを別のフォルダへ動かしても全部見つかる（34 / 0）、EMBED（19 / 0）
- エディター（Release）: help 18 / 0（マニュアル v7.1.0.0）。エンジンのコードは aeb85ee から変えていないので全体の `--editor-test` は流していない
- 実物（Blender 5.3 を MCP で）: Girl（`Girl_reskininng/Girl.mod.fbx` を読み込んだシーン）
  - チェック : 消えた `.fbm` を指す 4 枚に注意が出た（前のセッションで起きた事がそのまま見える）
  - 画像を Meshy の png に付け直して書き出し（0.8 秒）→ `Girl_Textures/` に 4 枚、FbxCheck textures 10 / 0
  - Package のエディター v7.0.0.0 でそのモデルのシーンを開く → 色のテクスチャ付きで描かれた（ログ : `Girl_Textures\...texture.png` から DDS を作った）
  - Blender に読み込み直す → 4 枚とも `Girl_Textures` のファイルが付く。古い `Girl.mod.fbx`（パスが死んでいる）を読むと、
    Base Color に `Girl_Materials/Material.001.material.json` の `Girl_BaseColor.png` が付く（残り 3 枚は「見つからない」の注意）
  - 確認用のフォルダ（`Girl_tx_check`）は確かめた後で消した
