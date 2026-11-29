# Tsumugi Engine v2.8.0.0 リリースノート

- 前の版 : v2.7.0.0（develop `97dc671`）
- この版 : v2.8.0.0（ブランチ `feature/v28-post-effects-pe4`。develop へのマージ前）
- 日付 : 2026-11-29
- ポストエフェクトの段階 PE4（Screen Space Reflection / C# で作るエフェクトの見本 / Object Outline を軽く）。ポストエフェクトの段階はこれで全部

---

## 1. アップグレードできるか（結論）

**v2.7.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v2.8.0.0 で開けます。**
シーン・プレハブ・マテリアル・プロファイルの形式は変わっていません。SSR を使わなければ、描く順は v2.7.0.0 と同じです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 下の **2-1** の型名を自分で定義している | 名前があいまい（ビルドエラー） |
| `Scripts/NightVisionEffect.cs` | 同じ名前のファイルを自分で作っている | Assets > Create Post Effect Samples が中身を書き換える（見本を作る時だけ） |
| 自作の `PostEffect`（`Point = AfterOpaque`） | v2.5〜v2.7 で AfterOpaque に置いた | 描き方が変わった（**2-2**）。Source は HDR の写し、Destination は HDR そのもの |
| `*.posteffect.hlsl`（`@posteffect` を書いていない物） | シェーダーだけのエフェクトとして使っていた | Add Effect に出なくなる（`@posteffect` を書けば出る） |

### 既存のプロジェクトの確認結果（2026-11-29）

| プロジェクト | EditorVersion | 2-1（型名） | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 2.4.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 2.7.0.0 | 該当なし | 上げてよい（見本を足した） |

---

## 2. 確認が必要な所

### 2-1. 足した公開の型 / メンバー（名前の重複の確認用）

- `GameEngine.Rendering` : `ScreenSpaceReflectionSettings`、`PostEffectContext.Material`
- 見本（プロジェクトの `GameEngine_console` 名前空間。Create Post Effect Samples が書く）: `NightVisionSettings`、`NightVisionEffect`
- `GameEngine.Editor` : `PostEffectSamples.NightVisionScript / NightVisionScriptText / NightVisionShader / ReflectionProfile / NightVisionProfile`
- シェーダー : `postEffects.shader` に `PSSsrTrace` / `PSSsrComposite`（`hlslTemplate.shader` は変えていません）
- C++ : `CommandContext::drawOutlineMask`（中だけ。公開の API は変えていない）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 | 戻し方 |
|---|---|---|---|
| `PostEffectPoint.AfterOpaque` | 呼ばれていなかった（v2.5〜v2.7 は差し込む所だけ用意） | Forward は不透明の後、Deferred はライティングの後に呼ぶ。Source = HDR の写し、Destination = HDR | — |
| Object Outline の印 | カメラの視錐台で数え直して全部の物を描いた（物 1 つで +0.13 ms） | アウトラインの物を含む描画だけを描く（+0.07 ms） | — |
| `@posteffect` の無い `.posteffect.hlsl` | Add Effect に出た（使うと壊れていた） | 出ない（C# のエフェクトが `PostEffectShader.Load` で読む物） | — |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v2.8.0.0)` で開く（v2.7.0.0 以前も残っているので、版の選択で戻せます）
4. 見本が欲しい時は Assets > Create Post Effect Samples（`Scripts/NightVisionEffect.cs` も書く）
5. 書き出したゲームは File > Build Game で書き出し直す

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
$names = 'ScreenSpaceReflectionSettings|NightVisionSettings|NightVisionEffect'
Get-ChildItem Scripts, Assets -Recurse -Include *.cs -ErrorAction SilentlyContinue | Select-String -Pattern "\b(class|struct|record|enum|interface)\s+($names)\b" | ForEach-Object { "[code : name clash] $($_.Path):$($_.LineNumber)" }
Get-ChildItem Scripts, Assets -Recurse -Include *.cs -ErrorAction SilentlyContinue | Select-String -Pattern 'PostEffectPoint\.AfterOpaque' | ForEach-Object { "[code : AfterOpaque now draws on top of the HDR] $($_.Path):$($_.LineNumber)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **Screen Space Reflection** : 画面に写っている物の反射。Deferred は G-Buffer の法線と金属・粗さ、Forward は深度から作った法線と一定の粗さ（近似）。
  縮小バッファで求めてぼかし、HDR に重ねる（不透明の後、半透明の前）
- **C# で作るエフェクトの見本** : `Scripts/NightVisionEffect.cs`（2 つのパス、自分のシェーダーの入口、値は Volume で混ざる）
- **Object Outline が軽くなった** : +0.13 ms → +0.07 ms（物 1 つ）
- **見本** : `posteffects.scene.json` に「Volume: Reflections (SSR. Enable me)」「Volume: Night Vision (C# effect. Enable me)」を足した
- 速さ（Release、RTX 2070、シーンビュー 968x598、シーン全体の GPU の差）: SSR（1/2・48 歩）Forward +0.11 ms / Deferred +0.07 ms、Object Outline（物 1 つ）+0.07 ms

詳しくは `Docs/Reference/index.html`（「ポストエフェクト (v2.5)」）と `.claud/log/v2.8.0.0_post_effects_pe4_2026-11-29.txt`。

---

## 5. 変更したファイル（v2.7.0.0 → v2.8.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

| 状態 | ファイル | 内容 |
|---|---|---|
| 追加 | `CSharp_console/Project/Scripts/NightVisionEffect.cs` | C# で作るエフェクトの見本（Create Post Effect Samples が書く） |
| 追加 | `CSharp_console/Project/Assets/Samples/PostEffects/NightVision.posteffect.hlsl` / `Reflections.postprocess.json` / `Night Vision.postprocess.json`（と .meta） | 見本 |
| 変更 | `CSharp_console/Project/Assets/Scenes/posteffects.scene.json` | Volume を 2 つ足した |

Package では `Editor/TsumugiEngine_v2.8.0.0/` が増え（前の版は残る）、`Project/SampleProject` に上の見本を足しました。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/ReflectionEffects.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/PostProcessStack.cs` / `PostEffectContext.cs` / `PostEffectRegistry.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/RenderPipeline.cs` |
| 変更 | `RHI/Source/Shader/postEffects.shader` |
| 変更 | `RHI/Source/DirectX12/RHIObject/CommandContext.cpp` / `CommandContext.h` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 変更 | `CSharp_console/GameEngine.Editor/PostEffectSamples.cs` / `Inspector.PostProcess.cs` / `EditorTest.PostFx.cs` |
| 変更 | `CSharp_console/Engine.props`（2.8.0.0）/ `Docs/Reference/template.html` / `Docs/Reference/index.html` |
| 追加 | `.claud/log/v2.8.0.0_post_effects_pe4_2026-11-29.txt` / `.claud/log/images/v2.8.0.0_samples_*.png` / `.claud/rereasenote/rereasenote_v2.8.0.0.md` |
