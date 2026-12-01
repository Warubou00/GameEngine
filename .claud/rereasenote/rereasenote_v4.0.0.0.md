# Tsumugi Engine v4.0.0.0 リリースノート

- 前の版 : v3.4.0.0（develop `4ab2a8a`）
- この版 : v4.0.0.0（ブランチ `feature/v40-cutscene-cs5`。develop へのマージ前）
- 日付 : 2026-12-02
- **v4.0 = カットシーン**。v3.1〜v3.4 で作ったカットシーンの仕組み（実行時 / bin / エディターの窓 / 大きな規模の機能）に、見本と文書を足して仕上げた版

---

## 1. アップグレードできるか（結論）

**v3.4.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v4.0.0.0 で開けます。**
v3.4.0.0 から変えたのは、エディターの見本（Assets > Create Cutscene Samples）と文書だけです。ランタイム（`GameEngine.Runtime`）/ C++ の DLL / シェーダーは v3.4.0.0 と同じで、書き出したゲームの動きは変わりません。

v3.0 以前から上げる時は、v3.1〜v3.4 のリリースノートの確認も見てください（カットシーンの型の名前 / `.cutscene.json` / ZOrder 100000 の UI など）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | `GameEngine_console` 名前空間に `CutsceneDemo` / `CutsceneDemoSystem` を自分で作っている | Create Cutscene Samples で `Scripts/CutsceneDemo.cs` を写すと名前がぶつかる（見本を作らなければ何も起きない） |
| `Assets/Samples/Cutscenes` / `Assets/Scenes/cutscene_demo.scene.json` | 同じパスに自分のファイルがある | Create Cutscene Samples が上書きする |
| `.gitignore`（プロジェクトを git で持っている時） | `Assets/**/*.*` を外している | `*.cutscene.json`（と見本の `.wav`）を入れる行を足す（このリポジトリの `.gitignore` を参照） |

### 既存のプロジェクトの確認結果（2026-12-02）

| プロジェクト | EditorVersion | 名前 / パスの重複 | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 3.4.0.0 | — | 見本を足した（下の 5-1） |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- エディター（internal）: `CutsceneSamples`、`EditorTest` の区画 `cutscene-samples` / `cutscene-samples-view`
- 見本のゲームのコード（`GameEngine_console` 名前空間。見本を作った時だけプロジェクトに入る）: `CutsceneDemo`（コンポーネント）、`CutsceneDemoSystem`
- ランタイム : 変更なし

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| エディターの Assets メニュー | — | Create Cutscene Samples（`Assets/Samples/Cutscenes`、`Assets/Scenes/cutscene_demo.scene.json`、`Scripts/CutsceneDemo.cs` を作る） |
| エディターの exe | — | 見本のスクリプト（`Project/Scripts/CutsceneDemo.cs`）を埋め込んでいる |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v4.0.0.0)` で開く（v3.4.0.0 以前も残っているので、版の選択で戻せます）
4. 見本を見たい時は Assets > Create Cutscene Samples → `Assets/Scenes/cutscene_demo.scene.json` を開いて再生

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 見本と同じ名前の型 / 同じパスのファイルが無いか (見本を作る時だけ関係する)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(CutsceneDemo|CutsceneDemoSystem)\b' |
  ForEach-Object { "[script : name used by the v4.0 sample] $($_.Path):$($_.LineNumber)" }
foreach ($p in 'Assets\Samples\Cutscenes', 'Assets\Scenes\cutscene_demo.scene.json') { if (Test-Path $p) { "[asset : overwritten by Create Cutscene Samples] $p" } }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **カットシーンの見本**（Assets > Create Cutscene Samples）: ロボットが古い扉へ歩き、アップのショット（歩き → 走りのクロスフェード）、扉が開いて光（Spawn の役）が上がる 12 秒のカットシーン。
  カメラの切り替え / ショット / フェード / 字幕 / イベント / 音（コードで作った音）/ Property（太陽の明るさ・画角）を使う。再生中は Space で飛ばす / R で最初から / P で一時停止
- Build Game の比較（書き出したゲームとエディターの再生が同じに動く）に見本のシーンを入れた
- 文書 : マニュアル（Cutscene Player / Assets のメニュー）とリファレンス（カットシーン v3.1 - v4.0）

v4.0 までのカットシーンの機能の全体は `Docs/Reference/index.html`（カットシーン）と `.claud/log/v4.0.0.0_cutscene_cs5_2026-12-02.txt`。

---

## 5. 変更したファイル（v3.4.0.0 → v4.0.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル（リポジトリの見本のプロジェクト `CSharp_console/Project`）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/Project/Scripts/CutsceneDemo.cs` |
| 追加 | `CSharp_console/Project/Assets/Samples/Cutscenes/`（Opening / Shot_Closeup の `.cutscene.json`、`Spark.prefab.json`、`Chime.wav` と `.meta`）、`Cutscenes.meta` |
| 追加 | `CSharp_console/Project/Assets/Scenes/cutscene_demo.scene.json`（と `.meta`） |

Package では `Editor/TsumugiEngine_v4.0.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。Package の SampleProject には見本を入れていません（Create Cutscene Samples で作れます）。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

変更なし。

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/CutsceneSamples.cs` / `EditorTest.CutsceneSamples.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs`（メニュー）/ `EditorTest.cs`（区画、Build Game の比較）/ `GameEngine.Editor.csproj`（見本のスクリプトを埋め込む） |
| 変更 | `CSharp_console/Engine.props`（4.0.0.0）/ `.gitignore`（`*.cutscene.json` / 見本の `.wav`） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v4.0.0.0_cutscene_cs5_2026-12-02.txt` / `.claud/rereasenote/rereasenote_v4.0.0.0.md` |
