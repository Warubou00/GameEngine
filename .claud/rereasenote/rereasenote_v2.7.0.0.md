# Tsumugi Engine v2.7.0.0 リリースノート

- 前の版 : v2.6.0.0（develop `3692c92`）
- この版 : v2.7.0.0（ブランチ `feature/v27-post-effects-pe3`。develop へのマージ前）
- 日付 : 2026-11-29
- ポストエフェクトの段階 PE3（Depth Of Field / Motion Blur / Edge Outline / Object Outline）と、確かめるための見本

---

## 1. アップグレードできるか（結論）

**v2.6.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v2.7.0.0 で開けます。**
シーン・プレハブ・マテリアル・プロファイルの形式は変わっていません。`Outline` を付けなければ、見た目も重さも v2.6.0.0 と同じです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 下の **2-1** の型名（特に `Outline`）を自分で定義している | 名前があいまい（ビルドエラー） |
| 自分のシェーダー（`.hlsl`。`hlslTemplate.shader` が前に付く） | `PSOutlineMask` という関数を自分で書いている | 名前がぶつかる（コンパイルエラー） |
| C++ / RHI を自分で変えている | `RHI::ScenePass` に 5 番を足している / `ObjectConstants.Flags` の bit 8〜16 を使っている | 番号 / bit が重なる |

### 既存のプロジェクトの確認結果（2026-11-29）

| プロジェクト | EditorVersion | 2-1（型名） | PSOutlineMask | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 2.4.0.0 | 該当なし | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | 該当なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 2.6.0.0 | 該当なし | 該当なし | 上げてよい（見本を足した） |

---

## 2. 確認が必要な所

### 2-1. 足した公開の型 / メンバー（名前の重複の確認用）

- `GameEngine` : `Outline`（コンポーネント）、`OutlineSlots`、`GraphicsSettings.TryGetCameraMatrices / GetCameraPosition / ResetCameraHistory / CameraCutDistance / MotionBlurInSceneView`
- `GameEngine.Rendering` : `DepthOfFieldSettings`、`DepthOfFieldMode`、`MotionBlurSettings`、`EdgeOutlineSettings`、`ObjectOutlineSettings`（`DebugShowMask`）、
  `PostEffectAttribute.Implicit`、`PostEffectDefinition.Implicit`、`ScenePass.Mask`
- `GameEngine.Editor` : `PostEffectSamples`（Assets > Create Post Effect Samples）
- C++ : `RHI::ScenePass::Mask`、`RHI::OBJECT_FLAG_OUTLINE_SHIFT / OBJECT_FLAG_OUTLINE_THROUGH`
- シェーダー : `hlslTemplate.shader` に `PSOutlineMask`（**自分のシェーダーの前に付くファイル**）。`postEffects.shader` に DoF / Motion Blur / Outline の関数

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 | 戻し方 |
|---|---|---|---|
| プロファイルが 1 つも無いカメラ | ポストエフェクトの処理をしない | `Implicit` のエフェクト（Object Outline）だけは見る（`Outline` が無ければ描かない） | — |
| 物の印（C++ の `ObjectConstants.Flags`） | bit 0〜1（影） | bit 8〜15 = アウトラインの番号、bit 16 = 隠れても出す を足した | — |
| `MeshRenderer.AppliedObjectFlags` | 影の印 \| レイヤー << 8 | 同じ。アウトラインがある時だけ bit 16〜 に番号が足される | — |
| カメラの行列 | C++ だけが作る | C# も同じ作り方で作る（毎フレーム。前のフレームと比べるため） | — |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v2.7.0.0)` で開く（v2.6.0.0 以前も残っているので、版の選択で戻せます）
4. 見本が欲しい時は Assets > Create Post Effect Samples（`Assets/Samples/PostEffects` と `Assets/Scenes/posteffects.scene.json` を作る）
5. 書き出したゲームは File > Build Game で書き出し直す

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
$names = 'Outline|OutlineSlots|DepthOfFieldSettings|DepthOfFieldMode|MotionBlurSettings|EdgeOutlineSettings|ObjectOutlineSettings|PostEffectSamples'
Get-ChildItem Scripts, Assets -Recurse -Include *.cs -ErrorAction SilentlyContinue | Select-String -Pattern "\b(class|struct|record|enum|interface)\s+($names)\b" | ForEach-Object { "[code : name clash] $($_.Path):$($_.LineNumber)" }
Get-ChildItem Assets -Recurse -Include *.hlsl -ErrorAction SilentlyContinue | Select-String -Pattern '\bPSOutlineMask\b' | ForEach-Object { "[shader : name clash] $($_.Path):$($_.LineNumber)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **Depth Of Field** : Gaussian（ピントの幅と距離）/ Bokeh（焦点距離と F 値）、自動のピント（画面の中心）、手前のボケ
- **Motion Blur** : カメラの動き（前のフレームの行列）。瞬間移動では掛からない。エディターのカメラでは既定で掛けない
- **Edge Outline** : 深度（と Deferred なら法線）の差で画面全体に線（トゥーン）
- **Object Outline** : `Outline` コンポーネント（色 / 太さ / 壁の向こうでも見せる）。プロファイルが無くても効く
- **見本** : Assets > Create Post Effect Samples。リポジトリの Project と Package の SampleProject には入っている。
  `posteffects.scene.json` を開くと、カメラのプロファイル（Bloom / Lens Flare / God Ray / Vignette）、左右の箱の Volume（歩いて入る）、
  Hierarchy で有効にする Volume（Cinematic / Toon / Retro / Speed）、アウトラインを確かめられる
- 速さ（Release、RTX 2070、シーンビュー 968x598、シーン全体の GPU の差）: DoF Gaussian +0.10 ms / Bokeh 自動のピント +0.11 ms / Motion Blur +0.05 ms /
  Edge Outline +0.07 ms / Object Outline（物 1 つ）+0.13 ms

詳しくは `Docs/Reference/index.html`（「ポストエフェクト (v2.5)」）と `.claud/log/v2.7.0.0_post_effects_pe3_2026-11-29.txt`。

---

## 5. 変更したファイル（v2.6.0.0 → v2.7.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

| 状態 | ファイル | 内容 |
|---|---|---|
| 追加 | `CSharp_console/Project/Assets/Samples/PostEffects/*`（.postprocess.json 7 / .material.json 7 / Glow.hlsl / Underwater Wave.posteffect.hlsl と .meta） | 見本（Assets > Create Post Effect Samples で作り直せる） |
| 追加 | `CSharp_console/Project/Assets/Scenes/posteffects.scene.json` | 見本のシーン |

Package では `Editor/TsumugiEngine_v2.7.0.0/` が増え（前の版は残る）、`Project/SampleProject` に上の見本を足しました。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Runtime/Components/Outline.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/CameraEffects.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/PostEffect.cs` / `PostEffectRegistry.cs` / `PostProcessStack.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Rendering/RenderCommandBuffer.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/CameraSystems.cs` / `RenderSettingsSystem.cs` / `RenderSyncSystem.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs` |
| 変更 | `RHI/Source/Shader/hlslTemplate.shader` / `postEffects.shader` |
| 変更 | `RHI/Source/DirectX12/RHIObject/CommandContext.cpp` / `CommandContext.h` / `Pipeline.cpp` |
| 変更 | `RHI/Source/Public/rhiTypes.h` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/PostEffectSamples.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs` / `EditorTest.cs` / `EditorTest.PostFx.cs` |
| 変更 | `CSharp_console/Engine.props`（2.7.0.0）/ `Docs/Reference/template.html` / `Docs/Reference/index.html` |
| 追加 | `.claud/log/v2.7.0.0_post_effects_pe3_2026-11-29.txt` / `.claud/log/images/v2.7.0.0_samples_*.png` / `.claud/rereasenote/rereasenote_v2.7.0.0.md` |
