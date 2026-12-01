# Tsumugi Engine v3.3.0.0 リリースノート

- 前の版 : v3.2.0.0（develop `62f326c`）
- この版 : v3.3.0.0（ブランチ `feature/v33-cutscene-cs3`。develop へのマージ前）
- 日付 : 2026-12-01
- カットシーン CS3 : エディターの Cutscene Editor の窓（役とトラックの木 / タイムライン / キー・区間・イベントの編集 / 確認再生とスクラブ / カメラで見る / 自動キー / Undo / 自動保存）と、編集中の確認 `engine.CutscenePreview`

---

## 1. アップグレードできるか（結論）

**v3.2.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v3.3.0.0 で開けます。**
ファイルの形式は変わっていません。ランタイムは `engine.CutscenePreview`（編集中だけ使う物）を足しただけで、書き出したゲームの動きは変わりません。C++ の DLL とシェーダーも同じです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード / エディター拡張 | `GameEngine` 名前空間を using して `CutscenePreview` という型を、または `GameEngine.Editor` の `CutsceneEditor` を自分で作っている | 名前がぶつかる（確認スクリプトで分かる） |
| エディター拡張 | 自分の窓 / ショートカットで Space・S・← →・Delete を使っている | Cutscene Editor の窓にフォーカスがある間は、その窓が使う |
| シーンの保存 | Cutscene Editor の確認（Preview in scene）を出したまま保存する | 確認の値は保存されない（保存の前に元に戻し、次のフレームでまた出す） |

### 既存のプロジェクトの確認結果（2026-12-01）

| プロジェクト | EditorVersion | 型名の重複 | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 3.2.0.0 | 該当なし | 上げてよい |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（名前の重複の確認用）

- ランタイム（public）: `CutscenePreview`（`Show` / `End` / `IsActive` / `Cutscene` / `Camera` / `BoundEntity`）、`Engine.CutscenePreview`
- エディター（public）: `CutsceneEditor`（`GameEngine.Editor` 名前空間）、`ProjectPanel.OpenCutscene` / `CreateCutscene` / `CreateCutsceneIn`、`Inspector.DrawCutscenePlayerInfo`
- エディター（internal）: `EditorApp.OpenCutscene` / `CutsceneEditor` / `CreateCutscenePlayer`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Project の Create | — | Cutscene が増えた。`.cutscene.json` のダブルクリックで Cutscene Editor |
| Hierarchy / シーンビューへのドラッグ | `.cutscene.json` は落とせなかった | CutscenePlayer の物ができる |
| Inspector の Cutscene Player | 欄だけ | 長さ / 数 / Open Cutscene Editor / 結んでいない Runtime の役 / Create a cutscene |
| 保存 / 再生 / シーンを開く / スクリプトの読み直し | — | その前にカットシーンの確認の値を元に戻す |
| `Engine.BeginPlay` | — | カットシーンの確認を終える（値を戻す） |
| エディターの起動オプション | — | `--open-cutscene <パス>` |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v3.3.0.0)` で開く（v3.2.0.0 以前も残っているので、版の選択で戻せます）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(CutscenePreview|CutsceneEditor)\b' |
  ForEach-Object { "[script : name used by v3.3] $($_.Path):$($_.LineNumber)" }
```

何も出なければ、そのまま上げて問題ありません（v3.0 以前から上げる時は v3.1 / v3.2 の確認スクリプトも実行してください）。

---

## 4. 新しい機能（概要）

- **Cutscene Editor の窓** : 左に役とトラックの木、中央にタイムライン、右に選んだ物の設定
  - 役 : Hierarchy の物を木へドラッグ / + Binding（選んでいる物 / Runtime）
  - トラック : Transform / Property（役の物のコンポーネントの欄から選ぶ）/ Activation / Animation / Events / Audio、全体 : Camera Cuts / Events / Audio
  - タイムライン : 目盛りのドラッグで時間、キー・区間・イベントのドラッグ、右クリックで足す / 消す、Ctrl+ホイールで拡大
  - Key（S）: 役の物の今の値を今の時間にキーとして打つ。Auto Key : シーンビューで動かすとキー
  - Preview in scene : 編集中のシーンにその時間の値を出す（閉じる / 切る / 保存 / 再生で元に戻す）。Camera : カットのカメラで見る
  - Space で再生、← → で 1 フレーム、Delete で消す、Ctrl+Z / Ctrl+Y、自動で保存
- **engine.CutscenePreview** : 自分のエディター拡張から、カットシーンを好きな時間で編集中のシーンに出す / 戻す

詳しくは `Docs/Manual/index.html`（Cutscene Editor / Cutscene Player）、`Docs/Reference/index.html`（カットシーン > エディター）、`.claud/log/v3.3.0.0_cutscene_cs3_2026-12-01.txt`。

---

## 5. 変更したファイル（v3.2.0.0 → v3.3.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（`CSharp_console/Project` のファイルは変えていません）。
Package では `Editor/TsumugiEngine_v3.3.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs`（CutscenePreview / BeginPlay で確認を終える） |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/CutsceneSystem.cs`（Preview / EndPreview。確認ではイベントと音を出さない） |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/CutsceneEditor.cs` / `CutsceneEditor.Draw.cs` / `EditorApp.Cutscenes.cs` |
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.CutsceneEditor.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs` / `EditorApp.Edit.cs`（窓 / ショートカット / カメラ / 保存・再生の前に確認を終える / ドラッグ） |
| 変更 | `CSharp_console/GameEngine.Editor/ProjectPanel.cs`（Create > Cutscene / ダブルクリック）/ `Inspector.cs`（CutscenePlayer のボタン）/ `Program.cs`（--open-cutscene）/ `EditorTest.cs` |
| 変更 | `CSharp_console/Engine.props`（3.3.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v3.3.0.0_cutscene_cs3_2026-12-01.txt` / `.claud/rereasenote/rereasenote_v3.3.0.0.md` |
