# Tsumugi Engine v3.2.0.0 リリースノート

- 前の版 : v3.1.0.0（develop `9b369de`）
- この版 : v3.2.0.0（ブランチ `feature/v32-cutscene-cs2`。develop へのマージ前）
- 日付 : 2026-12-01
- カットシーン CS2 : カットシーンの bin（`.cutscene.bin`。小さく詰め、書き換えを検出する）、スクリプトからのエンコード / デコード、Build Game での書き出し、評価の高速化

---

## 1. アップグレードできるか（結論）

**v3.1.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v3.2.0.0 で開けます。**
今までのファイルの形式（`.cutscene.json` も）は変わっていません。C++ の DLL とシェーダーは v3.1.0.0 と同じです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| 書き出したゲーム | カットシーン（`.cutscene.json`）を使っている | 書き出し直すと `.cutscene.bin` になる（**2-2**）。v3.1 で書き出したゲームは `.cutscene.json` のまま動く |
| ゲームのコード | `GameEngine` 名前空間を using して、`CutsceneQuality` / `CutsceneEncodeOptions` / `CutsceneEncodeStats` / `CutsceneBinary` という型を自分で作っている | 名前がぶつかる（確認スクリプトで分かる） |
| アセット | `.cutscene.bin` で終わる自分のファイルがある | カットシーンのアセットとして扱われる |
| `BuildSettings.json` | — | `CutsceneQuality` が増える（無ければ Default。前の版のエディターで開いても無視される） |

### 既存のプロジェクトの確認結果（2026-12-01）

| プロジェクト | EditorVersion | 型名の重複 | `.cutscene.*` | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 3.1.0.0 | 該当なし | なし | 上げてよい |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（名前の重複の確認用）

- 型（`GameEngine` 名前空間、public）: `CutsceneBinary`、`CutsceneQuality`、`CutsceneEncodeOptions`、`CutsceneEncodeStats`
- メンバー : `Cutscene.Encode(options)` / `Encode(options, out stats)` / `Cutscene.Decode(bytes, path)` / `Cutscene.FromBytes(bytes, path)`、
  エディターの `BuildSettings.CutsceneQuality` / `BuildResult.CutsceneCount`・`CutsceneJsonBytes`・`CutsceneBinaryBytes`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Build Game のカットシーン | `.cutscene.json` をそのまま写した | `.cutscene.bin`（+ `.bin.meta`）に変えて書く（品質は窓の Cutscene Quality。既定 Default = 差が許容値より小さいキーを間引く）。`.cutscene.json` は入らない |
| `AssetManager.LoadCutscene` / `ReloadCutscene` | `.cutscene.json` だけ | `.json` が無ければ隣の `.cutscene.bin` を読む。`.bin` のパスを渡しても `.json` と同じインスタンス |
| Project の窓 | — | `.cutscene.bin` にも「Cutscene」の印 |
| カットシーンの評価 | — | 速くなった（エディターの中で Transform 1000 本 0.50 → 0.30〜0.36 ms）。値は同じ |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v3.2.0.0)` で開く（v3.1.0.0 以前も残っているので、版の選択で戻せます）
4. カットシーンを使っていれば、Build Game で書き出し直す（Cutscene Quality を選べる）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 足した型と同じ名前の型を自分で作っていないか
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(CutsceneBinary|CutsceneQuality|CutsceneEncodeOptions|CutsceneEncodeStats)\b' |
  ForEach-Object { "[script : name used by v3.2] $($_.Path):$($_.LineNumber)" }
# 自分の .cutscene.bin が無いか (カットシーンのアセットとして扱われる)
Get-ChildItem Assets -Recurse -Filter *.cutscene.bin -ErrorAction SilentlyContinue | ForEach-Object { "[asset : treated as a cutscene] $($_.FullName)" }
```

何も出なければ、そのまま上げて問題ありません（v3.1.0.0 の確認スクリプトも、v3.0 以前から上げる時は実行してください）。

---

## 4. 新しい機能（概要）

- **`.cutscene.bin`** : 見出し（印 / 版 / 塩 / HMAC-SHA256）+ 混ぜた中身。中身は「作りの塊」と「時間で区切ったキーの塊（既定 10 秒）」を別々に Brotli で詰めた物（将来、再生位置の近くだけを解凍するストリーミングにできる形）
- **品質** : Lossless（JSON に戻すと同じ）/ Default（位置 0.1 mm・回転 0.01 度などより小さい差しか生まないキーを間引く）/ Compact（+ 値を 16 bit）
- **スクリプト** : `byte[] bin = cutscene.Encode(new CutsceneEncodeOptions { Quality = CutsceneQuality.Compact });` / `Cutscene.Decode(bin)` / `Cutscene.FromBytes(bytes)`
- 例 : 7226 キーのカットシーン（JSON 717 KB）→ Lossless 10 KB / Default 4 KB / Compact 3 KB。18 万キー : JSON 14.2 MB（読む 178 ms）→ bin 0.43 MB（読む 17 ms）

詳しくは `Docs/Reference/index.html`（「カットシーン」の bin）と `.claud/log/v3.2.0.0_cutscene_cs2_2026-12-01.txt`。

---

## 5. 変更したファイル（v3.1.0.0 → v3.2.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（`CSharp_console/Project` のファイルは変えていません）。
Package では `Editor/TsumugiEngine_v3.2.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/CutsceneBinary.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/AssetManager.Cutscenes.cs`（隣の .bin を読む / 読み直し） |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/AssetDatabase.cs`（`.cutscene.bin` もカットシーン） |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/Cutscene.cs`（AggressiveOptimization / SinCos） |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/CutsceneSystem.cs`（AggressiveOptimization） |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 変更 | `CSharp_console/GameEngine.Editor/GameBuilder.cs`（.cutscene.bin を書く / CutsceneQuality） |
| 変更 | `CSharp_console/GameEngine.Editor/BuildWindow.cs`（Cutscene Quality） |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.Cutscene.cs` / `EditorTest.cs`（bin のテスト、区画 cutscene-build） |
| 変更 | `CSharp_console/Engine.props`（3.2.0.0） |
| 変更 | `Docs/Reference/template.html` / `index.html`（生成）、`Docs/Manual/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v3.2.0.0_cutscene_cs2_2026-12-01.txt` / `.claud/rereasenote/rereasenote_v3.2.0.0.md` |
