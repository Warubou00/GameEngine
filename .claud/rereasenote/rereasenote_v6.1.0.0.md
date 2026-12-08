# Tsumugi Engine v6.1.0.0 リリースノート

- 前の版 : v6.0.1.0（develop `8942f00`）
- この版 : v6.1.0.0（ブランチ `feature/ba1-blender-addon`）
- 日付 : 2026-12-08
- **Blender アドオン Tsumugi FBX IO（1.0.0）を足した**。Blender（4.4 以上。5.3 で確認）から `.mod.fbx` / `.skl.fbx` / `.anm.fbx` を
  決まった設定で書き出し / 読み込みする。アニメーションは「クリップの一覧」で何本も持ち、1 クリップ = 1 ファイル（`<名前>_<クリップ>.anm.fbx`）。
  書き出す前のチェックと直すボタン。Package の `Tools/Blender` に zip、マニュアルに章。
  **エンジン（C# / C++ / シェーダー / ファイルの形）のコードは変えていない**。外のライブラリは使っていない（Blender 付属の FBX 書き出し / 読み込みを使う）

---

## 1. アップグレードできるか（結論）

**v6.0.1.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.1.0.0 で開けます。**
エンジンのコードは v6.0.1.0 と同じです（変わったのは版の番号とマニュアルだけ）。アドオンは Blender の中で動く道具で、プロジェクトには何も足しません。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード / シーン / アセット / C++ の DLL / シェーダー | 変わらない |
| `.mod.fbx` / `.skl.fbx` / `.anm.fbx` の読み方 | 変わらない（アドオンはエンジンの今の読み方に合わせて書く） |
| マニュアル（Help > Editor Manual） | 「ツール > Blender アドオン (FBX)」の章が増えた |

### 既存のプロジェクトの確認結果（2026-12-08）

エンジンのコードに違いが無い（`git diff 8942f00 -- CSharp_console/GameEngine.* RHI Renderer Core Audio Physics` で `Engine.props` 以外の差が無い）ので、
次のプロジェクトはどれも **そのまま上げてよい**。

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | そのまま |

確かめる PowerShell（リポジトリで。エンジンのソースに違いが無ければ何も出ない）:

```powershell
git -C D:\GameEngine_git diff --name-only 8942f00 -- CSharp_console/GameEngine.Runtime CSharp_console/GameEngine.Editor CSharp_console/GameEngine.Player RHI Renderer Core Audio Physics
```

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- エンジン（GameEngine）: なし
- Blender アドオン（Python。`Tools/Blender/tsumugi_fbx_io`）: `Object.tsumugi`（名前 / 書き出し先 / 変形の骨だけ / クリップの一覧 / チェックの結果）、
  operator `tsumugi.*`（export_all / export_model / export_skeleton / export_animation / export_clip / clip_add / clip_add_all / clip_remove / clip_move /
  clip_range_from_action / clip_preview / import_model / import_skeleton / import_animation / check / fix）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Package | Luncher / Editor / Project | `Tools/Blender/tsumugi_fbx_io-1.0.0.zip` が増えた（エディターの版と関係なく、一番新しい zip だけ置く） |
| マニュアル | — | 章「Blender アドオン : Tsumugi FBX IO」（入れ方 / 書き出す / クリップ / 読み込む / チェック / 決まりとできない事） |

### 2-3. アドオンの決まり（書き出しの設定）

- 単位 `FBX_SCALE_UNITS`（UnitScaleFactor 100、ノードの大きさ 1。Blender の 1 m = エンジンの 1）、前 -Z / 上 Y（Blender の -Y を向く物はエンジンで -Z を向く）
- 先端の骨（`_end`）は書かない。`.mod` / `.skl` は休みの姿勢。`.anm` はクリップの範囲を毎フレーム焼き込み、NLA は混ぜない
- 読み込みの `.anm.fbx` は骨の世界の姿勢を写して今のアーマチュアに焼く（`.anm.fbx` には休みの姿勢が無いため。そのまま付けると Girl で 70 cm ずれた）

### 2-4. できていない所（正直に）

- エンジンの見本（Create FBX Samples）の `Arm_Wave.anm.fbx` / `Robot_Walk.anm.fbx` は Blender 付属の FBX 読み込みの中で止まる（AssertionError）。アドオンでは直せない。
  「読めなかった」と出して何も残さない。モデルは読める。Blender で書いた FBX は往復できる
- クリップごとの fps は持たない（シーンの fps）
- 読み込みの付け替えは骨の世界の姿勢を写すので、骨の長さが違うアーマチュアでは子の骨が元の位置へ動く
- 本物の Blender の画面での操作（パネルのクリック / ファイルの選択画面）と、書き出した物をエディターに置いて目で見る確認はしていない
  （Blender のバックグラウンドで operator と描画の関数を動かし、エンジンの FBX の読み込みで数値を比べた）

---

## 3. アップグレードの手順

1. ランチャーで版 6.1.0.0 を選んでプロジェクトを開く（6.0.1.0 以前のエディターも Package に残してある）
2. Blender で使う時は `Package/Tools/Blender/tsumugi_fbx_io-1.0.0.zip` を Blender の Edit > Preferences > Get Extensions > Install from Disk で入れる

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 6.1.0.0 と履歴
- `Docs/Manual/template.html` : 章「Blender アドオン」と目次
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し（make_manual.py / make_reference.py）
- `Tools/make_package.py` : Package に `Tools/Blender` の zip を作る、README の行

### 足したファイル（リポジトリ）

- `Tools/Blender/tsumugi_fbx_io/` : `__init__.py` / `blender_manifest.toml` / `fbx_settings.py` / `properties.py` / `export_ops.py` / `clip_ops.py` /
  `check_ops.py` / `retarget.py` / `import_ops.py` / `ui.py`
- `Tools/Blender/make_addon_zip.py`、`Tools/Blender/.gitignore`（dist / __pycache__）
- `Tools/Blender/tests/` : `run_tests.ps1` / `export_synthetic.py` / `import_synthetic.py` / `roundtrip.py` / `FbxCheck/FbxCheck.csproj` / `FbxCheck/Program.cs`
- `.claud/rereasenote/rereasenote_v6.1.0.0.md`（これ）
- `.claud/log/ba1_blender_addon_export_2026-12-08.txt` / `ba2_blender_addon_clips_2026-12-08.txt` / `ba3_blender_addon_import_2026-12-08.txt` / `ba4_blender_addon_package_2026-12-08.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v6.1.0.0/`（前の版のフォルダは残す）
- `Package/Tools/Blender/tsumugi_fbx_io-1.0.0.zip`

### 消したファイル

- なし

### テスト

- アドオン（`Tools/Blender/tests/run_tests.ps1`、Blender 5.3）: ALL PASS（合成の書き出し 3 クリップ 各 15 / 0、読み込み → 書き出し直し 3 クリップ 各 22 / 0 と 30 fps 18 / 0、Girl の往復 22 / 0）
- エディター（Release）: help 18 / 0（マニュアル v6.1.0.0）、全体 `--editor-test` 1351 / 1（sprites は前から。v6.0.1.0 と同じ）
