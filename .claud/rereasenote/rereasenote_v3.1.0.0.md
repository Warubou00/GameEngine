# Tsumugi Engine v3.1.0.0 リリースノート

- 前の版 : v3.0.0.0（develop `11629ed`）
- この版 : v3.1.0.0（ブランチ `feature/v31-cutscene-cs1`。develop へのマージ前）
- 日付 : 2026-12-01
- カットシーン CS1（実行時の土台）: カットシーンのアセット `.cutscene.json`、再生する `CutscenePlayer` コンポーネント、スクリプトから作る / 再生する API。
  v4.0.0.0 までの段階の 1 つ目（CS2 = bin のエンコード / デコード、CS3 = エディターの窓、CS4 = 大きな規模の機能、CS5 = 見本と文書）

---

## 1. アップグレードできるか（結論）

**v3.0.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v3.1.0.0 で開けます。**
足したのは新しい型とコンポーネントだけで、`CutscenePlayer` を使わないシーンの動きは変わりません。
シーン・プレハブ・マテリアルなど、今までのファイルの形式も変わっていません。C++ の DLL とシェーダーは v3.0.0.0 と同じです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | `GameEngine` 名前空間を using して、`Cutscene` で始まる名前の型を自分で作っている | 名前がぶつかる（**2-1**。確認スクリプトで分かる） |
| `Behaviour<T>` を継いだクラス | `OnCutsceneEvent` / `OnCutsceneFinished` という名前のメソッドを自分で作っている | 同じ名前の virtual を隠す警告（CS0114）。動きは変わらないが、名前を変えるか `override` にする |
| アセット | `.cutscene.json` で終わる自分のファイルがある | エディターがカットシーンのアセットとして扱う（形が違うと読み込みのエラーがログに出る） |
| 書き出したゲーム | — | 書き出し直さなくてよい（カットシーンを使う時だけ書き出し直す） |

### 既存のプロジェクトの確認結果（2026-12-01）

| プロジェクト | EditorVersion | 型名 / メソッド名の重複 | `.cutscene.json` | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 3.0.0.0 | 該当なし | なし | 上げてよい |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（名前の重複の確認用）

- 型（`GameEngine` 名前空間、public）: `Cutscene`、`CutsceneBinding`、`CutsceneBindingKind`、`CutsceneTrack`、`CutsceneTrackKind`、
  `CutsceneTransformTrack`、`CutscenePropertyTrack`、`CutscenePropertyType`、`CutsceneActivationTrack`、`CutsceneEventTrack`、`CutsceneAnimationTrack`、
  `CutsceneAudioTrack`、`CutsceneCameraCutTrack`、`CutsceneSection`、`CutsceneAnimationSection`、`CutsceneAudioSection`、`CutsceneCameraSection`、
  `CutsceneEventKey`、`CutsceneCurve`、`CutsceneCurveKey`、`CutsceneInterpolation`、`CutsceneWrapMode`、`CutsceneMath`、
  `CutscenePlayer`（コンポーネント）、`CutsceneWrapOverride`、`CutsceneBindingOverride`、`CutsceneEvent`
- メンバー : `Behaviour<T>.OnCutsceneEvent(ref T, in CutsceneEvent)` / `OnCutsceneFinished(ref T, Cutscene)`（protected virtual）、
  `AssetManager.LoadCutscene` / `ReloadCutscene` / `FindLoadedCutscene` / `LoadedCutscenes` / `SaveCutscene`、`Engine.CutsceneStats`、`AssetKind.Cutscene`（enum の最後）
- internal : `CutsceneSystem`、`CutscenePlayback`、`CameraSystem.CutsceneCamera` など（ゲームのコードからは見えない）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 毎フレームの順 | スプライトのアニメ → 骨のアニメ | スプライトのアニメ → **カットシーン**（`CutscenePlayer` が無ければ何もしない）→ 骨のアニメ |
| カメラ | — | カットシーンの CameraCut の区間は、そのカメラだけを画面全体に写す（区間の外 / カットシーンが無い時は今まで通り） |
| Profiler の CPU Usage | — | 区間 `Cutscenes` が増える |
| Project の窓 | — | `.cutscene.json` に「Cutscene」の印。外で書き換えると読み直す |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v3.1.0.0)` で開く（v3.0.0.0 以前も残っているので、版の選択で戻せます）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# Cutscene で始まる型 / Behaviour の同じ名前のメソッドを自分で作っていないか
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+Cutscene\w*', '\bOnCutscene(Event|Finished)\b' |
  ForEach-Object { "[script : name used by v3.1] $($_.Path):$($_.LineNumber)" }
# 自分の .cutscene.json が無いか (カットシーンのアセットとして扱われる)
Get-ChildItem Assets -Recurse -Filter *.cutscene.json -ErrorAction SilentlyContinue | ForEach-Object { "[asset : treated as a cutscene] $($_.FullName)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **Cutscene（`.cutscene.json`）** : 役（動かす物。シーンの物の Id / 名前、または再生時に渡す物）ごとのトラックと、全体のトラック
  - 役のトラック : Transform / Property（コンポーネントのフィールド）/ Activation / Event / Animation（Animator）/ Audio
  - 全体のトラック : CameraCut / Event / Audio
  - 曲線 : Constant / Linear / Cubic（接線つき）/ Auto
  - JSON の読み書き : `cutscene.ToJson()` / `Cutscene.FromJson(json)`。スクリプトから作れる（`new Cutscene(秒)` → `AddBinding` → `AddTransformTrack().AddPositionKey(...)`）
- **CutscenePlayer**（Animation のカテゴリ）: Play On Start / Speed / Wrap / Restore On Stop / Bindings。`Play` / `Stop` / `Pause` / `Resume` / `Seek` / `Skip` / `Bind`
- **イベント** : `Behaviour<T>.OnCutsceneEvent` / `OnCutsceneFinished`
- カットシーンを作る窓は v3.3.0.0（CS3）、bin の書き出し（小さく / 改ざんの検出）は v3.2.0.0（CS2）で入る予定

詳しくは `Docs/Reference/index.html`（「カットシーン (v3.1 -)」）、`Docs/Manual/index.html`（Cutscene Player）、`.claud/log/v3.1.0.0_cutscene_cs1_2026-12-01.txt`。

---

## 5. 変更したファイル（v3.0.0.0 → v3.1.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（`CSharp_console/Project` のファイルは変えていません）。
Package では `Editor/TsumugiEngine_v3.1.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/Cutscene.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/CutsceneJson.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/AssetManager.Cutscenes.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Components/CutscenePlayer.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Systems/CutsceneSystem.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs`（CutsceneSystem を毎フレームの順に入れた / CutsceneStats / BeginPlay・EndPlay で消す） |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/CameraSystems.cs`（カットシーンのカメラ） |
| 変更 | `CSharp_console/GameEngine.Runtime/Ecs/Behaviour.cs`（OnCutsceneEvent / OnCutsceneFinished） |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/AssetDatabase.cs`（AssetKind.Cutscene / `.cutscene.json`） |
| 変更 | `CSharp_console/GameEngine.Runtime/Serialization/SceneSerializer.cs`（Cutscene の欄の保存） |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.Cutscene.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs`（区画 cutscene / cutscene-bench） |
| 変更 | `CSharp_console/GameEngine.Editor/ProjectPanel.cs` / `Inspector.AssetField.cs` |
| 変更 | `CSharp_console/Engine.props`（3.1.0.0） |
| 変更 | `Docs/Reference/template.html` / `Docs/Reference/index.html`（生成）、`Docs/Manual/template.html` / `Docs/Manual/index.html`（生成） |
| 追加 | `.claud/log/v4.0.0.0_cutscene_design_2026-12-01.txt` / `.claud/log/v3.1.0.0_cutscene_cs1_2026-12-01.txt` / `.claud/rereasenote/rereasenote_v3.1.0.0.md` |
