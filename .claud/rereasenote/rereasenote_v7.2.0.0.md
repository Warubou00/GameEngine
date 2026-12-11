# Tsumugi Engine v7.2.0.0 リリースノート

- 前の版 : v7.1.0.0（develop `2647787`）
- この版 : v7.2.0.0（ブランチ `feature/ts1-custom-shader-features`）
- 日付 : 2026-12-11
- **自分のシェーダー（`.hlsl`）の汎用の機能を足した（トゥーン TS1）**。トゥーンのシェーダー自体は TS2 以降で SampleProject の自分のシェーダーとして作る。
  この版はそのための土台で、どのプロジェクトの自分のシェーダーでも使える :
  - ライトを自分で使う関数 : `MainLightShadow` / `AdditionalLightCount` / `AdditionalLight` / `AmbientColor` / `LightingModel`、`IN.VertexNormal` / `IN.FrontFacing`
  - `// @include "file.hlsl"`（共通のファイル。直すと使っているシェーダーが全部コンパイルし直す。エラーはそのファイルの行）
  - Inspector の `// @group` / `// @param toggle` / `// @if` / `// @tooltip`、まとまりの値を写す / 貼る / 元に戻す
  - `Material.CreateInstance()` / `CopyFrom` / `Version`（ファイルを変えない実行時の写し）
  - 自分のシェーダーの物の視錐台 / 影のカリング（以前は画面の外でも全部描いていた）
  - カメラのトーンマップ `Neutral`（色合いを保つ）
  外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v7.1.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.2.0.0 で開けます。** ファイルの形は変わっていません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / アセットのファイル | 変わらない（toggle の値は今までの float と同じ形で入る） |
| 自分のシェーダー（`.hlsl`） | そのまま動く。ただし下の名前を `@param` や自分の関数の名前に使っていたらコンパイルのエラーになる |
| 自分のシェーダーの物の描画 | 画面の外 / 影の範囲の外の物を描かなくなった（見える物は同じ。GpuCulling をオフにすると前と同じに全部描く） |
| シェーダーグラフ | 変わらない（同じ名前のパラメーターは使えなくなった） |
| ゲームのコード | そのまま（足しただけ） |
| Package | `Package/Editor/TsumugiEngine_v7.2.0.0/`（前の版も残す） |

新しく予約した名前（`@param` / 関数の名前に使えない）:
`MainLightShadow` / `AdditionalLightCount` / `AdditionalLight` / `AmbientColor` / `LightingModel` / `VertexNormal` / `FrontFacing` /
`_mainLightIndex` / `_additionalFirst` / `clusterLightRange` / `Outline`（TS4 のために先に予約）

### 既存のプロジェクトの確認結果（2026-12-11）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい（`.hlsl` が無い） |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい（`.hlsl` が無い） |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | そのまま（自分のシェーダーに上の名前は無い） |

確かめる PowerShell（プロジェクトのフォルダで。何も出なければそのまま上げてよい）:

```powershell
Get-ChildItem -Recurse -Include *.hlsl,*.shadergraph.json | Select-String -Pattern 'MainLightShadow|AdditionalLight|AmbientColor|LightingModel|VertexNormal|FrontFacing|clusterLightRange|_mainLightIndex|_additionalFirst|\bOutline\b'
```

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- HLSL（自分のシェーダーで使える）: `MainLightShadow(position, normal)` / `AdditionalLightCount(position)` /
  `AdditionalLight(n, position, normal, out direction, out color, out attenuation)` / `AmbientColor(normal)` / `LightingModel()`、
  `SurfaceInput.VertexNormal` / `SurfaceInput.FrontFacing`
- シェーダーの指示 : `// @include "..."` / `// @group 名前`（名前無しで外へ）/ `// @param toggle 名前 0|1` / `// @if [!]名前` 〜 `// @endif` / `// @tooltip 文`
- `ShaderParam.Group` / `Tooltip` / `Condition` / `Toggle`、`ShaderAsset.Includes` / `Recompile()` / `ResolveIncludePath(from, name)`
- `Material.CreateInstance()` / `CopyFrom(Material)` / `Version` / `InstanceOf` / `IsInstance`
- `AssetManager.AddMaterialInstance` / `RemoveMaterialInstance` / `MaterialInstanceCount`
- `Tonemapper.Neutral`（= 3）
- エディター : `Inspector.CopyGroupValues` / `PasteGroupValues` / `ConditionMet`
- C++ : `DrawFrame::CustomDraw.Sphere`、`CommandContext::customVisible`。HLSL の `clusterLightRange`（`shadeLights` から切り出した）、`applyTonemap` / `neutralTonemap`
- テスト : `--editor-test-section customshader2`（全体にも入る）/ `customshader2-view` / `customshader2-view-neutral`（撮る用）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 自分のシェーダーの物の描画 | 画面の外でも 1 つずつ全部描いた（影も全部） | 頂点の境界球で画面 / 影の範囲の外を飛ばす（GPU カリングの設定に従う） |
| 自分のシェーダーのエラー | `ファイル:行` | `@include` したファイルのエラーはそのファイルの行 |
| `ReloadShader(path)` | そのシェーダーだけ | そのファイルを `@include` しているシェーダーもコンパイルし直す。実行時の写しのマテリアルも Apply し直す |
| `Material.Apply()` | — | `Version` が 1 増える |
| Inspector のシェーダーの値 | 平らに並ぶ | `@group` ごとの畳める見出し（右クリックで写す / 貼る / 元に戻す）、toggle はチェックボックス、`@if` で隠す、`@tooltip` |
| Inspector のシェーダー（`.hlsl` を選んだ時） | — | `Includes : ...` を出す。toggle の型は Toggle |
| Build Game | シェーダーまで | シェーダーが `@include` したファイルも書き出す |
| `PSCustom` | `(VSOutput)` | `(VSOutput, bool : SV_IsFrontFace)`（作られるコードの中だけ） |

### 2-3. 決まり

- `@include` は同じファイルを 1 回だけ入れる（輪になっても止まる）。深さは 8 まで。名前は入れる側のフォルダから、`Assets/` で始めればプロジェクトから
- `@if` は toggle の名前だけ（toggle でない / 無い名前はコンパイルのエラー）。隠すのは Inspector だけで、シェーダーの中ではいつも使える
- まとまりの値を貼るのは同じシェーダーを使うマテリアルへ。既定のままの値は既定のまま貼る
- `CreateInstance` の写しはファイルに保存しない（`Path` は空）。使い終わったら `Dispose()`
- `AdditionalLight` の `direction` は面からライトへ向く向き。`MainLight` の `direction` は光の進む向き（前と同じ）

### 2-4. できていない所（正直に）

- 自分のシェーダーの物は今も 1 つずつ描く（インスタンシングしない）。カリングだけ足した
- 影の範囲のカリングは影のビューの平面で見る（点光源の 6 面の影も同じ作り）。スキンの境界球は休みの姿勢の球を広げた物（BP と同じ）
- GPU 時間の比較 : 自分のシェーダーの無いシーンでは変えた所を通らない（カリングの判定は自分のシェーダーの物の数だけ回る）ので測っていない

---

## 3. アップグレードの手順

1. ランチャーで版 7.2.0.0 を選んでプロジェクトを開く（7.1.0.0 以前のエディターも Package に残してある）
2. 自分のシェーダーがあれば、上の PowerShell で予約した名前を使っていないか確かめる。使っていれば名前を替える

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.2.0.0 と履歴
- `CSharp_console/GameEngine.Runtime/Assets/ShaderAsset.cs` : ライトの関数、`@include`、`@group` / toggle / `@if` / `@tooltip`、`#line` でのエラーの行
- `CSharp_console/GameEngine.Runtime/Assets/ShaderGraph.cs` : 予約した名前
- `CSharp_console/GameEngine.Runtime/Assets/Material.cs` : `CreateInstance` / `CopyFrom` / `Version` / `InstanceOf`
- `CSharp_console/GameEngine.Runtime/Assets/Model.cs`（AssetManager）: `@include` の読み、読み直しの広がり、写しの一覧
- `CSharp_console/GameEngine.Runtime/Engine.cs` : `Tonemapper.Neutral`
- `CSharp_console/GameEngine.Editor/Inspector.cs` : まとまり / toggle / `@if` / `@tooltip` / 写す・貼る、Includes の表示
- `CSharp_console/GameEngine.Editor/AssetDependencies.cs` : `.hlsl` の `@include` をたどる
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 `customshader2` の登録と全体への追加
- `RHI/Source/DirectX12/RHIObject/CommandContext.h` / `.cpp` : 自分のシェーダーの物のカリング
- `RHI/Source/Shader/hlslTemplate.shader` : `clusterLightRange`（`shadeLights` から切り出し）
- `RHI/Source/Shader/postProcess.shader` : `neutralTonemap` / `applyTonemap`
- `RHI/Source/Shader/vfxDraw.shader` : `IN.VertexNormal` / `IN.FrontFacing` を埋める
- `Docs/Manual/template.html` : 章「シェーダー」（自分のシェーダー / ライト / @include・まとまり / 写し・カリング・Neutral）
- `Docs/Reference/template.html` : 「v7.2 (TS1) の口」
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Editor/EditorTest.CustomShader2.cs`
- `.claud/rereasenote/rereasenote_v7.2.0.0.md`（これ）
- `.claud/log/v7.2.0.0_toon_shader_design_2026-12-11.txt`（トゥーンの設計とロードマップ TS1〜TS6）
- `.claud/log/v7.2.0.0_ts1_custom_shader_features_2026-12-11.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.2.0.0/`（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- エディター（Release）: customshader2 17 / 0
  - ライトの関数を使うシェーダーがコンパイルできる、`@include` の場所 / 中の `@param` / エラーの行（`Common.hlsl:10:20`）/ 直すとコンパイルし直す /
    無いファイル・輪・toggle でない `@if`・予約した名前、Build Game の依存、toggle の保存、`@if`、まとまりの写す / 貼る、
    `CreateInstance`（元が変わらない / 読み直しで送り直す / Version / Dispose で数が戻る）、
    カメラの後ろの物を描かない（3 → 2、カリングを切ると 3）、Neutral
- 撮った絵（customshader2-view / -neutral）: 自分のシェーダーの床に箱と球の影（段の色 + 影の色）、赤い点光源の段の光、Neutral は ACES より赤が残る
- 全体の `--editor-test`（Release）: 1421 / 2
  - audio「the first LowPass / HighPass rebuilds the voice at the same position」: 時間で揺れる物。節だけで 2 回とも 26 / 0
  - sprites「a ray hits the sprite quad」: 前の版から（v7.0 でも同じ）。この版では触っていない
