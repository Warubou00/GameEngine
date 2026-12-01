# Tsumugi Engine v3.4.0.0 リリースノート

- 前の版 : v3.3.0.0（develop `910cf9e`）
- この版 : v3.4.0.0（ブランチ `feature/v34-cutscene-cs4`。develop へのマージ前）
- 日付 : 2026-12-01
- カットシーン CS4 : ショット（SubCutscene）/ Spawn の役 / Animation のクロスフェード（`Animator.CrossFade`）/ SpriteAnimation・Fade・Subtitle のトラック / 曲線エディター / `LoadCutsceneAsync` / bin の形 2

---

## 1. アップグレードできるか（結論）

**v3.3.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v3.4.0.0 で開けます。**
シーン / プレハブなどのファイルの形式は変わっていません。`.cutscene.json` は新しい種類のトラック / 役が増えただけで、前の物はそのまま読めます。
`.cutscene.bin` は形 2 になりました（前の形 1 も読めます）。C++ の DLL とシェーダーは v3.3.0.0 と同じです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード | `GameEngine` 名前空間を using して、足した型（**2-1**）と同じ名前の型を自分で作っている | 名前がぶつかる（確認スクリプトで分かる） |
| ゲームのコード | `Animator` を使っている | `CrossFade` / `IsCrossFading` / `CrossFadeWeight` が増えた。`CrossFade` を呼ばない限り、動きは前と同じ |
| ゲームのコード | `SpriteAnimator` を使っている | カットシーンの SpriteAnimation トラックが動かしている間は、その SpriteAnimator の時間をカットシーンが決める（イベントは送らない） |
| 新しく作るカットシーン | v3.4 で新しい種類（ショット / Spawn / Sprite / Fade / Subtitle）を使った `.cutscene.json` / `.cutscene.bin` | v3.3 以前のエンジンでは読めない（知らない種類は飛ばす / bin は読まない） |
| UI | 自分の Widget を ZOrder 100000 以上に出している | カットシーンのフェード / 字幕の Widget（ZOrder 100000）と重なる順が変わることがある |

### 既存のプロジェクトの確認結果（2026-12-01）

| プロジェクト | EditorVersion | 型名の重複 | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 3.3.0.0 | 該当なし | 上げてよい |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（名前の重複の確認用）

- 型（`GameEngine` 名前空間、public）: `CutsceneSubCutsceneTrack`、`CutsceneSubSection`、`CutsceneSpriteAnimationTrack`、`CutsceneSpriteSection`、
  `CutsceneFadeTrack`、`CutsceneSubtitleTrack`、`CutsceneSubtitleSection`、`CutsceneLoad`
- enum の値 : `CutsceneBindingKind.Spawn`、`CutsceneTrackKind.SubCutscene` / `SpriteAnimation` / `Fade` / `Subtitle`（どれも最後に足した）
- メンバー : `CutsceneBinding.Prefab`、`Cutscene.AddSpawnBinding` / `AddSubCutsceneTrack` / `AddFadeTrack` / `AddSubtitleTrack`、`CutsceneBinding.AddSpriteAnimationTrack`、
  `Animator.CrossFade` / `IsCrossFading` / `CrossFadeWeight`、`AssetManager.LoadCutsceneAsync`、`Engine.CutsceneOverlayStats`
- エディター : `CutsceneEditor.ShowCurves` / `AddSpawnBinding` / `SetCurveKey` / `SetCurveTangents` / `ChannelName`
- internal : `CutsceneOverlay`、`Animator` / `SpriteAnimator` の内部の欄

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| `AnimationSystem` | Clip 1 つの姿勢 | `BlendClip` がある時は前の Clip の姿勢と混ぜる（無い時は今まで通り） |
| `SpriteAnimationSystem` | 自分で時間を進める | カットシーンが時間を書いた物（このフレーム / 前のフレーム）は、その時間のコマを出すだけ |
| 画面の UI | — | カットシーンにフェード / 字幕がある間だけ、Widget が 1 つ増える（ZOrder 100000、マウスは当たらない） |
| エディターのシーンビュー | 編集中はゲームの UI を描かない | カットシーンの確認中だけ、フェード / 字幕を描く |
| `.cutscene.bin` | 形 1 | 形 2 で書く（形 1 も読む） |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v3.4.0.0)` で開く（v3.3.0.0 以前も残っているので、版の選択で戻せます）
4. カットシーンを使ったゲームは Build Game で書き出し直す（前に書き出した `.cutscene.bin` もそのまま読めます）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(CutsceneSubCutsceneTrack|CutsceneSubSection|CutsceneSpriteAnimationTrack|CutsceneSpriteSection|CutsceneFadeTrack|CutsceneSubtitleTrack|CutsceneSubtitleSection|CutsceneLoad)\b' |
  ForEach-Object { "[script : name used by v3.4] $($_.Path):$($_.LineNumber)" }
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern 'AddToViewport\(\s*(1\d{5,}|[2-9]\d{5,})' |
  ForEach-Object { "[ui : ZOrder near the cutscene overlay (100000)] $($_.Path):$($_.LineNumber)" }
```

何も出なければ、そのまま上げて問題ありません（v3.0 以前から上げる時は v3.1〜v3.3 の確認スクリプトも実行してください）。

---

## 4. 新しい機能（概要）

- **ショット** : Shots トラックに別のカットシーンを区間として並べる。大きいカットシーンを分けて、人ごとに編集できる（ショットのカメラは親より強い）
- **Spawn の役** : プレハブから再生の間だけ物を出す（Project のプレハブを Cutscene Editor の木へドラッグ）
- **クロスフェード** : Animation の区間を重ねると滑らかに移る。ゲームのコードからは `animator.CrossFade(clip, 0.3f)`
- **Sprite Animation / Fade / Subtitles** のトラック（フェード / 字幕は UI の一番手前に出る）
- **曲線エディター** : Cutscene Editor の Curves。キーと接線をドラッグで直す
- **`Assets.LoadCutsceneAsync(path)`** : 別のスレッドで読む（ロード画面など）
- ポストエフェクトは、Volume の Weight を Property トラックで動かす

詳しくは `Docs/Reference/index.html`（カットシーン > 大きな規模のための機能）、`Docs/Manual/index.html`、`.claud/log/v3.4.0.0_cutscene_cs4_2026-12-01.txt`。

---

## 5. 変更したファイル（v3.3.0.0 → v3.4.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（`CSharp_console/Project` のファイルは変えていません）。
Package では `Editor/TsumugiEngine_v3.4.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Runtime/Systems/CutsceneOverlay.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/Cutscene.cs` / `CutsceneJson.cs` / `CutsceneBinary.cs` / `AssetManager.Cutscenes.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/CutsceneSystem.cs` / `AnimationSystem.cs` / `SpriteSystems.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Components/Animator.cs` / `Sprite.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs`（フェード / 字幕の UI、CutsceneOverlayStats） |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/CutsceneEditor.Curves.cs` / `EditorTest.CutsceneCs4.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/CutsceneEditor.cs` / `CutsceneEditor.Draw.cs` / `EditorApp.cs`（確認のフェード / 字幕をシーンビューに） |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs` / `EditorTest.CutsceneEditor.cs` |
| 変更 | `CSharp_console/Engine.props`（3.4.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v3.4.0.0_cutscene_cs4_2026-12-01.txt` / `.claud/rereasenote/rereasenote_v3.4.0.0.md` |
