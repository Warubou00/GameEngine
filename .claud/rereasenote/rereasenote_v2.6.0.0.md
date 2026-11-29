# Tsumugi Engine v2.6.0.0 リリースノート

- 前の版 : v2.5.0.0（develop `29564d3`）
- この版 : v2.6.0.0（ブランチ `feature/v26-post-effects-pe2`。develop へのマージ前）
- 日付 : 2026-11-29
- ポストエフェクトの段階 PE2（Bloom / Lens Flare / God Ray）。PE3 / PE4 は次の版

---

## 1. アップグレードできるか（結論）

**v2.5.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v2.6.0.0 で開けます。**
プロファイルで Bloom / Lens Flare / God Ray を使わなければ、見た目も重さも v2.5.0.0 と同じです。
シーン・プレハブ・マテリアル・プロファイル（`.postprocess.json`）・自分のシェーダー（`hlslTemplate.shader`）の形式は変わっていません。C++ は変えていません（シェーダーと C# だけ）。
削除・名前変更したファイル / 公開 API はありません（足しただけです）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 下の **2-1** の型名を自分で定義していて、`using GameEngine.Rendering;` している | 名前があいまい（ビルドエラー） |
| 自分の `PostEffect<T>`（v2.5 で作った物） | `Graphics` という名前のメンバーを自分で書いている | 基底クラスの `PostEffect.Graphics` を隠す（警告） |

### 既存のプロジェクトの確認結果（2026-11-29）

| プロジェクト | EditorVersion | 2-1（型名） | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 2.4.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 2.5.0.0 | 該当なし | 上げてよい |

---

## 2. 確認が必要な所

### 2-1. 足した公開の型 / メンバー（名前の重複の確認用）

- `GameEngine.Rendering` : `BloomSettings`、`LensFlareSettings`、`GodRaySettings`、`PostEffect.Graphics`
- `GameEngine` : `GraphicsSettings.HasMainLight / MainLightDirection / MainLightColor`
- `GameEngine.Rendering` : `PostProcessStack.ProfileCount / CameraPostProcessing / ActiveEffectCount`（エディターの Post FX の横の表示用）
- シェーダー : `postEffects.shader` に `PSBloomPrefilter / PSBloomDownsample / PSBloomUpsample / PSLensFlare / PSGodRayMask / PSGodRayBlur / PSGodRayComposite`。
  `postProcess.shader` の `PSTonemapUber` が Bloom / レンズの汚れ / Lens Flare を足す（`g_Inputs[1]`、`PassData(4)`、`PassData(5)`）。`hlslTemplate.shader` は**変えていません**

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 | 戻し方 |
|---|---|---|---|
| シーンビューの `Post FX` の横 | 何も出ない（プロファイルが無いと押しても変わらず、理由が分からなかった） | `(no profile)` / `(no active effects)` / `(camera: Post Processing off)` / `(off)` / `(N effects)`。マウスを乗せると直し方 | — |
| Vignette / 色収差だけを使う時のトーンマップ | +0.015 ms | +0.028 ms（Uber が Bloom / Flare の値も読むため。エディターのシーンビュー 968x598） | — |
| Forward + SSAO で Bloom / Lens Flare だけを使う時 | — | 先に「光 + 環境光 × 遮蔽」を 1 枚にまとめる（Combine Ambient。v2.5 の HDR のエフェクトと同じ） | — |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v2.6.0.0)` で開く（v2.5.0.0 以前も残っているので、版の選択で戻せます）
4. 開いたら `ProjectVersion.txt` が `EditorVersion: 2.6.0.0` になる
5. 書き出したゲームは File > Build Game で書き出し直す（新しいシェーダーが入る）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
$names = 'BloomSettings|LensFlareSettings|GodRaySettings'
Get-ChildItem Scripts, Assets -Recurse -Include *.cs -ErrorAction SilentlyContinue | Select-String -Pattern "\b(class|struct|record|enum|interface)\s+($names)\b" | ForEach-Object { "[code : name clash] $($_.Path):$($_.LineNumber)" }
Get-ChildItem Scripts, Assets -Recurse -Include *.cs -ErrorAction SilentlyContinue | Select-String -Pattern ':\s*PostEffect<' -List | ForEach-Object { $f = $_.Path; if (Select-String -Path $f -Pattern '\bGraphics\s*[{;=]' -Quiet) { "[code : hides PostEffect.Graphics] $f" } }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **Bloom** : しきい値 + ひざ → 13 点で 1/2〜1/64 → テントで拡大しながら散らばり分を混ぜる（R11G11B10F）。色 / 明るさの上限 / 段の数 / レンズの汚れの画像
- **Lens Flare** : 画面の明るい所から、中心の反対側にゴーストとハロー（色収差つき）。Bloom の 1/4 の段を使う（Bloom を切っていても自分で作る）
- **God Ray** : メインの平行光源の画面の位置へ向かって、明るい空を放射状にぼかして足す。太陽が後ろ / 画面の外の時は弱める。平行光源が無ければ描かない
- Bloom / Lens Flare は縮小した絵だけを作り、トーンマップ（Uber）が足す（Render Graph では「Post Process (Uber)」の下）
- `Graphics.HasMainLight / MainLightDirection / MainLightColor`（影を落とす平行光源、無ければ最初の物）
- 速さ（Release、RTX 2070、エディターのシーンビュー 968x598、シーン全体の GPU の差。2 回の平均）: Bloom 6 段 +0.076 ms / Bloom + Lens Flare +0.092 ms / Lens Flare だけ +0.063 ms / God Ray 48 回・半分の解像度 +0.088 ms

詳しくは `Docs/Reference/index.html`（「ポストエフェクト (v2.5)」）と `.claud/log/v2.6.0.0_post_effects_pe2_2026-11-29.txt`。

---

## 5. 変更したファイル（v2.5.0.0 → v2.6.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし。Package では `Editor/TsumugiEngine_v2.6.0.0/` が増えます（前の版は残る）。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/LightEffects.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/PostEffect.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/PostProcessStack.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/RenderPipeline.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/LightSystem.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs` |
| 変更 | `RHI/Source/Shader/postEffects.shader` |
| 変更 | `RHI/Source/Shader/postProcess.shader` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.PostFx.cs` |
| 変更 | `CSharp_console/Engine.props`（2.6.0.0）/ `Docs/Reference/template.html` / `Docs/Reference/index.html` |
| 追加 | `.claud/log/v2.6.0.0_post_effects_pe2_2026-11-29.txt` / `.claud/log/images/v2.6.0.0_postfx_*.png` / `.claud/rereasenote/rereasenote_v2.6.0.0.md` |
