# Tsumugi Engine v7.2.1.0 リリースノート

- 前の版 : v7.2.0.0（develop `fcbb0e0`）
- この版 : v7.2.1.0（ブランチ `feature/ts2-toon-base`）
- 日付 : 2026-12-11
- **不具合の修正 : 自分のシェーダー（`.hlsl`）の物だけのシーンで影が出なかった**。
  普通のシェーダーの物が 1 つも無いと、C++ の `CommandContext::DrawScene` が最初の「描く物が無い」で影の視点も抜けていた（TS1 より前から）。
  今は影の視点で自分のシェーダーの物があれば続け、影を落とす。直したのはこの 1 か所
- **見本 : トゥーン（アニメ調）のシェーダー（TS2）** を SampleProject に足した（エンジンには入らない）:
  `Assets/Samples/Toon`（ToonCommon / ToonBase / ToonSkin / ToonCloth）、`Scripts/Editor/ToonTools.cs`
  （Toon > Make Toon Materials / Create Toon Demo / Toon Preview）、`Assets/Scenes/toon_demo.scene.json`。マニュアルに節。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v7.2.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.2.1.0 で開けます。** ファイルの形は変わっていません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / アセット / ゲームのコード | 変わらない |
| 自分のシェーダーの物だけのシーン | 影が出るようになる（前は出なかった）。普通の物があるシーンは前と同じ |
| 見本のトゥーン | SampleProject にだけ入る。他のプロジェクトでは Samples/Toon と ToonTools.cs を写すと使える |
| Package | `Package/Editor/TsumugiEngine_v7.2.1.0/`（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-11）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい（`.hlsl` が無い） |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい（`.hlsl` が無い） |
| `CSharp_console/Project` / `Package/Project/SampleProject` | そのまま（トゥーンの見本が増えた） |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- エンジン : なし（C++ の修正だけ）
- 見本（SampleProject の `Scripts/Editor/ToonTools.cs`）: `ToonTools`（`Guess` / `ShaderFor` / `PresetFor` / `MakeToon` / `MakeToonMaterialsFor` / `Swap` /
  `DemoMaterials` / `CreateToonDemo` / `ApplyLook` / `Sun` / `SunRotation`）、`ToonPreviewWindow`
- 見本のシェーダーの関数（`ToonCommon.hlsl`）: `ToonParts` / `ToonStep` / `ToonDefaults` / `ToonShade` / `ToonLighting` / `ToonClampLight`
- テスト : `--editor-test-section toon`（全体にも入る）/ `toon-view-<steps|steps3|forward|ssao|deferred|msaa>`（撮る）/ `toon-bench` / `toon-write-demo`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 自分のシェーダーの物だけのシーンの影 | 出ない | 出る（普通の物の影の描画だけを飛ばし、自分のシェーダーの物は描く） |

### 2-3. 決まり（見本）

- Make Toon Materials はマテリアルの名前で部位を当てる : Face / Skin・Body / Hair / Eye / Cloth・Dress・Shirt・Skirt、他は Base。
  隣に `名前_Toon.material.json` を作り、元のマテリアルは変えない。ファイルの無いマテリアル（モデルに入っている物）は飛ばす
- Face / Hair / Eye は今は ToonBase に部位の値（専用のシェーダーは TS5 / TS6）。輪郭線は TS4（v7.3.0.0）
- 色の値は sRGB で書く（シェーダーの中で線形にする）

### 2-4. できていない所（正直に）

- Toon Preview の太陽の向きは窓を閉じても戻らない（Restore the sun のボタンで戻す。Ctrl+Z でも戻る）
- Soft / Crisp / Evening はマテリアルのファイルに保存する（元に戻すボタンは無い）
- ベンチ（Girl、GPU）: 1 体 PBR 0.732 ms / Toon 0.406 ms、10 体 PBR 2.296 ms / Toon 2.251 ms。1 体の PBR は最初に測ったので温まる前の分を含むかもしれない

---

## 3. アップグレードの手順

1. ランチャーで版 7.2.1.0 を選んでプロジェクトを開く（7.2.0.0 以前のエディターも Package に残してある）

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.2.1.0 と履歴
- `RHI/Source/DirectX12/RHIObject/CommandContext.cpp` : 影の視点で自分のシェーダーの物だけでも描く
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 `toon` などの登録と全体への追加
- `Docs/Manual/template.html` : 節「見本 : トゥーン (TS2)」
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し

### 足したファイル（リポジトリ）

- `CSharp_console/Project/Assets/Samples/Toon/`（`ToonCommon.hlsl` / `ToonBase.hlsl` / `ToonSkin.hlsl` / `ToonCloth.hlsl`、
  `Materials/`（Toon_Base / Toon_Skin / Toon_Cloth / Toon_Ground / Pbr_Compare）、`.meta`）
- `CSharp_console/Project/Scripts/Editor/ToonTools.cs`
- `CSharp_console/Project/Assets/Scenes/toon_demo.scene.json`（+ `.meta`）
- `CSharp_console/GameEngine.Editor/EditorTest.Toon.cs`
- `.claud/rereasenote/rereasenote_v7.2.1.0.md`（これ）
- `.claud/log/ts2_toon_base_2026-12-11.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.2.1.0/`（前の版のフォルダは残す）
- `Package/Project/SampleProject` に同じ見本。`toon_demo.scene.json` は Girl が歩く版、`Girl_Materials/Material.001_Toon.material.json`

### 消したファイル

- なし

### テスト

- toon 12 / 0（見本のプロジェクト : Arm、Package の見本 : Girl）
- 撮った絵の画素（白の Toon、環境光 0、リム 0、トーンマップ無し、太陽 白 1）: 色は 光 / 影の色 / 2 段目の色 / 背景 だけ（他 0.03 %、輪郭の画素）。
  床に落ちた影も影の色 ± 2。Forward と SSAO / Deferred の差 0、MSAA 4x は輪郭だけ（0.23 %）
- 全体の `--editor-test`（Release）: 1433 / 1（sprites「a ray hits the sprite quad」は前の版から）
