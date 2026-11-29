# Tsumugi Engine v2.5.0.0 リリースノート

- 前の版 : v2.4.0.0（develop `9227a82`）
- この版 : v2.5.0.0（ブランチ `feature/v25-post-effects`。develop へのマージ前）
- 日付 : 2026-11-29
- ポストエフェクトの段階 PE1（仕組み + 軽いエフェクト 6 つ）。PE2〜PE4 は次の版

---

## 1. アップグレードできるか（結論）

**v2.4.0.0 / v2.3.0.0 / v2.2.0.0 / v2.1.0.0 で作ったプロジェクトは、そのまま v2.5.0.0 で開けます。**
プロファイル（`.postprocess.json`）を付けなければ、見た目も重さも以前と同じです（トーンマップは以前と同じシェーダー・同じ描画先）。
シーン・プレハブ・マテリアル・Widget・ProjectSettings.json・自分のシェーダー（`hlslTemplate.shader`）の形式は変わっていません。
削除・名前変更したファイル / 公開 API はありません（足しただけです）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 下の **2-1** の型名を自分で定義していて、`using GameEngine.Rendering;` している | 名前があいまい（ビルドエラー） |
| Assets の `*.posteffect.hlsl` | その名前のファイルをマテリアルのシェーダーとして使っている | 種類が Shader から PostEffectShader に変わり、マテリアルのシェーダーの候補に出なくなる |
| C++ / RHI を自分で変えている | `IRenderHardwareInterface` を実装している | 純粋仮想関数が 2 つ増えた（**2-1**） |

### 既存のプロジェクトの確認結果（2026-11-29）

| プロジェクト | EditorVersion | 2-1（型名） | *.posteffect.hlsl | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 2.4.0.0 | 該当なし | なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 2.4.0.0 | 該当なし | なし | 上げてよい |

---

## 2. 確認が必要な所

### 2-1. 足した公開の型 / メンバー（名前の重複の確認用）

- `GameEngine.Rendering` : `PostEffect`、`PostEffect<TSettings>`、`PostEffectSettings`、`PostEffectAttribute`、`PostEffectPoint`、`PostEffectContext`、
  `PostEffectDefinition`、`PostEffectField`、`PostEffectRegistry`、`PostEffectShader`、`PostEffectTextures`、`PostProcessProfile`、`PostProcessProfileEffect`、
  `PostProcessStack`、`ShaderPostEffect`、`ShaderPostEffectParam`、`ShaderPostEffectSettings`、`BlurDownsample`、
  `VignetteSettings`、`ChromaticAberrationSettings`、`GaussianBlurSettings`、`RadialBlurSettings`、`DirectionalBlurSettings`、`MosaicSettings`、
  `RenderCommandBuffer.DrawFullscreenConstants / PassDataCount / MaxPassConstants`、`FullscreenShader.FromSource`、`RenderPipeline.PostEffects / RunPostEffects / PostEffectNormal`
- `GameEngine` : `Camera.PostProcessing / PostProcessProfile / VolumeMask`、`Volume.Profile`、`GraphicsSettings.PostEffectsEnabled`、
  `AssetKind.PostProcessProfile / PostEffectShader`（最後に足した。.meta は名前で書くので既存の値は変わらない）、
  `AssetManager.LoadPostProcessProfile / ReloadPostProcessProfile / SavePostProcessProfile / LoadedPostProcessProfiles / RevertPostProcessProfiles / LoadPostEffectShader / ReloadPostEffectShader / LoadedPostEffectShaders`
- `GameEngine.Editor` : `ProjectPanel.CreatePostProcessProfile / CreatePostEffectShader / PostEffectShaderTemplate`、`Inspector.DrawPostProcessProfile / FlushPostProcessProfile / ResetPostProcessEditing`
- C++ : `IRenderHardwareInterface::CreateFullscreenShaderSource / SetPassData`（純粋仮想）、`RHI::FULLSCREEN_BLEND_MASK / FULLSCREEN_PASS_DATA`、
  `Renderer_CreateFullscreenShaderSource` / `Renderer_SetPassData`（Renderer.dll の C の関数）
- シェーダー : `postEffects.shader`、`postEffectTemplate.shader`（新規）。`postProcess.shader` に `g_PassData`（t5）/ `PassData()` / `PSTonemapUber` / `PSCombineAmbient` / `PSCopy`。
  `hlslTemplate.shader`（自分のシェーダーの前に付く物）は**変えていません**

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 | 戻し方 |
|---|---|---|---|
| トーンマップ | いつも `PSTonemap` | プロファイルで Vignette / 色収差を使う時だけ `PSTonemapUber`。使わなければ以前と同じ | — |
| DrawFullscreen の `Arg1` | ブレンドだけ | 下の 8 bit がブレンド、`0x100` が値の塊の印（C++ は下の 8 bit で PSO を選ぶ） | — |
| `Renderer_Render` の前 | — | `RenderCommandBuffer.Submit` が毎フレーム `Renderer_SetPassData` を呼ぶ（0 個でも） | — |
| Project の `*.postprocess.json` / `*.posteffect.hlsl` | Text / Shader | PostProcessProfile / PostEffectShader（Inspector / 読み直し / アイコン） | — |
| シーンビューのツールバー | — | `Post FX`（ポストエフェクトの on / off。保存しない）が増えた | — |
| 再生を止めた時 | — | 再生中に変えたプロファイルをファイルの値に戻す（UserData と同じ） | — |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v2.5.0.0)` で開く（v2.4.0.0 以前も残っているので、版の選択で戻せます）
4. 開いたら `ProjectVersion.txt` が `EditorVersion: 2.5.0.0` になる
5. Console にスクリプトのエラーが無いこと、見た目が変わっていないことを確認する（プロファイルを付けるまでは変わりません）
6. 書き出したゲームは File > Build Game で書き出し直す（新しいシェーダー `postEffects.shader` / `postEffectTemplate.shader` が入る）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
$names = 'PostEffect|PostEffectSettings|PostEffectAttribute|PostEffectPoint|PostEffectContext|PostEffectDefinition|PostEffectField|PostEffectRegistry|PostEffectShader|PostEffectTextures|PostProcessProfile|PostProcessProfileEffect|PostProcessStack|ShaderPostEffect|ShaderPostEffectParam|ShaderPostEffectSettings|BlurDownsample|VignetteSettings|ChromaticAberrationSettings|GaussianBlurSettings|RadialBlurSettings|DirectionalBlurSettings|MosaicSettings'
Get-ChildItem Scripts, Assets -Recurse -Include *.cs -ErrorAction SilentlyContinue | Select-String -Pattern "\b(class|struct|record|enum|interface)\s+($names)\b" | ForEach-Object { "[code : name clash] $($_.Path):$($_.LineNumber)" }
Get-ChildItem Assets -Recurse -Filter *.posteffect.hlsl -ErrorAction SilentlyContinue | ForEach-Object { "[asset : now a post effect shader, not a material shader] $($_.FullName)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **ポストエフェクトの仕組み** : `PostEffect<TSettings>` + `[PostEffect]`（エンジン共通の物もゲームの物も同じ作り方）。差し込む所は AfterOpaque / BeforeTonemap / AfterTonemap / AfterAntiAliasing
- **プロファイル**（`.postprocess.json`）: カメラ（`Camera.PostProcessProfile`。Unity のカメラごと）と Volume（`Volume.Profile`。UE の Post Process Volume）で混ぜる。項目ごとの「上書き」、Priority、BlendDistance、Weight、`Camera.VolumeMask`
- **エンジン共通のエフェクト（PE1）** : Vignette / Chromatic Aberration（トーンマップと 1 回の Uber）/ Gaussian Blur / Radial Blur / Directional Blur / Mosaic
- **シェーダーだけのエフェクト**（`.posteffect.hlsl`）: `@posteffect` / `@point` / `@order` / `@param`、`float4 PostEffect(PostEffectInput IN)`。Create > Post Effect Shader
- **Render Graph Viewer / Frame Debugger** : 「Post Process (Before Tonemap)」などの下にエフェクトごとのパス、一時的な絵（`PostFX RGBA16F x1 #n`）、シェーダーの名前が出る
- **エディター** : プロファイルのインスペクター（Add Effect / 上書きのチェック / 自動保存 / Undo）、Create > Post Process Profile、シーンビューの Post FX
- 速さ（Release、RTX 2070、エディターのシーンビュー 968x598、シーン全体の GPU の差）: Vignette + 色収差 +0.015 ms / Gaussian 半径 8（縮小 1/2）+0.053 ms / 半径 32（1/4）+0.031 ms / Radial 16 回 +0.107 ms / Directional 16 回 +0.092 ms / Mosaic +0.013 ms

詳しくは `Docs/Reference/index.html`（「ポストエフェクト (v2.5)」）と `.claud/log/v2.5.0.0_post_effects_pe1_2026-11-29.txt`。

---

## 5. 変更したファイル（v2.4.0.0 → v2.5.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（見本は PE4 で足す予定）。Package では `Editor/TsumugiEngine_v2.5.0.0/` が増えます（前の版は残る）。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/PostEffect.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/PostEffectContext.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/PostEffectRegistry.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/PostProcessStack.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/SettingsLayout.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/ShaderPostEffect.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/BuiltinEffects.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/PostProcessProfile.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/AssetManager.PostProcess.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/AssetDatabase.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Components/Camera.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Components/RenderSettings.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/RenderCommandBuffer.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/RenderPipeline.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/RenderTexture.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/RenderSettingsSystem.cs` |
| 追加 | `RHI/Source/Shader/postEffects.shader` |
| 追加 | `RHI/Source/Shader/postEffectTemplate.shader` |
| 変更 | `RHI/Source/Shader/postProcess.shader` |
| 変更 | `RHI/Source/DirectX12/RHIObject/CommandContext.cpp` / `CommandContext.h` |
| 変更 | `RHI/Source/DirectX12/RHIObject/Pipeline.cpp` / `Pipeline.h` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h` |
| 変更 | `RHI/Source/RenderHardwareInterface.cpp` / `RenderHardwareInterface.h` |
| 変更 | `Renderer/Source/rendererDll.cpp` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/Inspector.PostProcess.cs` |
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.PostFx.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs` / `EditorApp.Edit.cs` / `ProjectPanel.cs` / `ScriptHost.cs` / `ScriptReference.cs` / `EditorTest.cs` |
| 変更 | `CSharp_console/Engine.props`（2.5.0.0）/ `.gitignore`（`*.postprocess.json`）/ `Docs/Reference/template.html` / `Docs/Reference/index.html` |
| 追加 | `.claud/log/v2.5.0.0_post_effects_design_2026-11-29.txt` / `.claud/log/v2.5.0.0_post_effects_pe1_2026-11-29.txt` / `.claud/log/images/v2.5.0.0_postfx_*.png` |
