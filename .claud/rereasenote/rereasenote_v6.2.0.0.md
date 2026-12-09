# Tsumugi Engine v6.2.0.0 リリースノート

- 前の版 : v6.1.0.0（develop `e136475`）
- この版 : v6.2.0.0（ブランチ `feature/hb1-hair-bones`）
- 日付 : 2026-12-10
- **Blender アドオン Tsumugi FBX IO を 1.1.0 にして、髪のボーンを自動で作る機能を足した**。髪のメッシュ（かカーブ）を選んで
  **Generate Hair Bones** を押すと、毛束ごとに 根元 → 毛先 の鎖のボーンを作り、重みも付ける。作ったボーンはキャラクターのアーマチュアに入るので、
  今までどおり Export All でエンジンへ書き出せる。マニュアルに節。
  **エンジン（C# / C++ / シェーダー / ファイルの形）のコードは変えていない**。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v6.1.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.2.0.0 で開けます。**
エンジンのコードは v6.1.0.0 と同じです（変わったのは版の番号とマニュアルだけ）。アドオンは Blender の中で動く道具で、プロジェクトには何も足しません。
アドオンで作った髪のボーンは普通のボーンと重みなので、エンジンは今までどおりスキンとして読みます。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード / シーン / アセット / C++ の DLL / シェーダー | 変わらない |
| `.mod.fbx` / `.skl.fbx` / `.anm.fbx` の読み方 | 変わらない |
| マニュアル（Help > Editor Manual） | 「Blender アドオン」の章に「髪のボーン」の節、チェックの表に 2 行 |
| Blender アドオン | 1.0.0 → 1.1.0（Package の zip を入れ直す） |

### 既存のプロジェクトの確認結果（2026-12-10）

エンジンのコードに違いが無い（`git diff e136475` で `Engine.props` 以外の差が無い）ので、次のプロジェクトはどれも **そのまま上げてよい**。

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | そのまま |

確かめる PowerShell（リポジトリで。エンジンのソースに違いが無ければ何も出ない）:

```powershell
git -C D:\GameEngine_git diff --name-only e136475 -- CSharp_console/GameEngine.Runtime CSharp_console/GameEngine.Editor CSharp_console/GameEngine.Player RHI Renderer Core Audio Physics
```

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- エンジン（GameEngine）: なし
- Blender アドオン（Python。`Tools/Blender/tsumugi_fbx_io`）:
  - `Object.tsumugi_hair`（付けるアーマチュア / 親の骨 / 根元の決め方 / 本数 / 長さ / 重み / 名前の頭 / 作った骨の印）
  - operator `tsumugi.hair_generate` / `hair_reweight` / `hair_remove` / `hair_mark_strand` / `hair_clear_strand` / `hair_select_unmarked`
  - パネル「Hair Bones」（サイドバー Tsumugi）、チェックの直すボタン「Reweight the hair」
  - 作った骨のカスタムプロパティ `tsumugi_hair`（どのメッシュから作ったかの印）、面の属性 `tsumugi_strand`（毛束の印。FBX には書かれない）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| アドオンのチェック | — | 髪のボーンがあるのに重みが無い / 書き出しに入らないメッシュ → 注意と「Reweight the hair」。骨が 256 本より多い → 注意 |
| Package | `Tools/Blender/tsumugi_fbx_io-1.0.0.zip` | `Tools/Blender/tsumugi_fbx_io-1.1.0.zip`（一番新しい zip だけ置く） |
| マニュアル | — | 節「髪のボーン (v6.2)」 |

### 2-3. 髪のボーンの決まり

- 毛束 = つながった塊（近い塊は Merge Distance でまとめる）。Edit モードで面に印を付けると、印の面だけが毛束（つながった髪用）。カーブは 1 本 = 1 毛束
- 根元 = 毛束の両端のうち親の骨の真ん中 / 3D カーソルに近い端、または UV の V が大きい / 小さい端。ヘアーカーブは最初の点
- 骨の名前 `<Prefix>_<F/B/L/R><番号>_<鎖の番号>`（頭から見た根元の向き。前 = -Y）。鎖の最初の骨は親の骨の子（つながない）、2 本目からつながる。Z 軸は頭の外向き
- 重みは自分の毛束の骨だけに 2 本まで（合計 1）。根元は Root Blend の割合で親の骨。メッシュに Armature モディファイアを足し、アーマチュアの子にする（形は動かさない）
- 作り直しは前にそのメッシュから作った骨だけを置き換える（手で足した骨は残る）

### 2-4. できていない所（正直に）

- エンジンに髪を自動で揺らす機能（スプリングボーン）は無い。揺れはアニメーションで付ける
- カーブには重みを付けない（骨だけ）
- 枝分かれした塊（Y の字）も 1 本の鎖になる（枝ごとに面の印で分ける）
- 本物の Blender の画面での操作（パネルのクリック / F9 の画面）と、書き出した物をエディターに置いて目で見る確認はしていない
  （Blender のバックグラウンドで operator と描画の関数を動かし、エンジンの FBX の読み込みで頂点を比べた）

---

## 3. アップグレードの手順

1. ランチャーで版 6.2.0.0 を選んでプロジェクトを開く（6.1.0.0 以前のエディターも Package に残してある）
2. Blender のアドオンを入れ直す : `Package/Tools/Blender/tsumugi_fbx_io-1.1.0.zip` を Edit > Preferences > Get Extensions > Install from Disk で選ぶ
   （1.0.0 の上に入る。設定・クリップの一覧は .blend に残っているので、そのまま使える）

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 6.2.0.0 と履歴
- `Docs/Manual/template.html` : 節「髪のボーン」、目次、チェックの表、決まり
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し（make_manual.py / make_reference.py）
- `Tools/Blender/tsumugi_fbx_io/` : `__init__.py`（1.1.0）/ `blender_manifest.toml`（1.1.0）/ `properties.py`（`TSUMUGI_HairSettings`）/ `ui.py`（パネル「Hair Bones」）/
  `export_ops.py`（髪のチェック）/ `check_ops.py`（Reweight the hair）
- `Tools/Blender/tests/run_tests.ps1` : 髪のテスト 3 つ

### 足したファイル（リポジトリ）

- `Tools/Blender/tsumugi_fbx_io/hair_build.py`（毛束と芯の線）/ `hair_weights.py`（重み）/ `hair_ops.py`（operator）
- `Tools/Blender/tests/hair_synthetic.py` / `hair_inputs.py` / `hair_export.py`
- `.claud/rereasenote/rereasenote_v6.2.0.0.md`（これ）
- `.claud/log/hb1_hair_bones_2026-12-09.txt` / `hb2_hair_weights_2026-12-10.txt` / `hb3_hair_inputs_2026-12-10.txt` / `hb4_hair_package_2026-12-10.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v6.2.0.0/`（前の版のフォルダは残す）
- `Package/Tools/Blender/tsumugi_fbx_io-1.1.0.zip`（1.0.0 の zip は作り直しで消える）

### 消したファイル

- なし（リポジトリ）

### テスト

- アドオン（`Tools/Blender/tests/run_tests.ps1`、Blender 5.3）: ALL PASS
  - 今までの書き出し / 読み込み / Girl の往復（変わらず）
  - hair synthetic（毛束・鎖・名前・作り直し・重み・Reweight / Remove / チェック）、hair inputs（面の印・UV・カーブ）
  - hair export : 髪を曲げるアニメーションを書き出し、エンジンのスキンと Blender の形の差 0.001 mm（15 / 0）
- エディター（Release）: help 18 / 0（マニュアル v6.2.0.0）、全体 `--editor-test` 1350 / 2。sprites の 1 つは前から (v6.1.0.0 と同じ)。もう 1 つは [audio] the first LowPass / HighPass rebuilds the voice at the same position (5.010 → 5.010 s。差がわずかに負になった本当の時間の揺れ)。audio の節だけを 3 回流し直すとどれも 26 / 0。エンジンのコードは e136475 から変えていない
