# Tsumugi Engine v7.3.0.0 リリースノート

- 前の版 : v7.2.1.0（develop `70555be`。その後 TS3 のアドオン 1.3.0 が develop `11b1b8e`）
- この版 : v7.3.0.0（ブランチ `feature/ts4-outline`）
- 日付 : 2026-12-12
- **自分のシェーダー（`.hlsl`）の輪郭線のパス（TS4）** : `// @outline on` と `// @outline-width` を書いた不透明のシェーダーは、
  物の裏の面を法線の向きへ **画面の px で決めた太さ** だけ押し出してもう 1 回描く（Inverted Hull）。
  太さ = マテリアルの値 × 頂点の色の A（頂点の色の無いモデルは A = 1）。色はユーザーの `float4 Outline(SurfaceInput IN)`（無ければ黒）。
  影には入らない。Forward / Forward + SSAO / Deferred / MSAA で描ける。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v7.2.1.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.3.0.0 で開けます。** ファイルの形は変わっていません。
`@outline` を書かない限り、描き方は前と同じです（パスも増えません）。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / アセット / ゲームのコード | 変わらない |
| 自分のシェーダー（`.hlsl`） | `@outline` を書かなければ同じ。`Outline` はもともと使えない名前（パラメーター名）。関数名として `Outline(SurfaceInput)` を前から書いていた物は、`@outline on` の時だけ線の色として使われる |
| `// @...` の行 | 名前に `-` を含む物（`@outline-width` など）を読むようにした。前から無い名前の `@xxx-yyy` は今まで通り無視 |
| Package | `Package/Editor/TsumugiEngine_v7.3.0.0/`（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-12）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい（`.hlsl` が無い） |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい（`.hlsl` が無い） |
| `CSharp_console/Project` / `Package/Project/SampleProject` | そのまま（見本のトゥーンは `@outline` をまだ使わない。TS5 で足す） |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- シェーダーの書き方 : `// @outline on|off` / `// @outline-width <float の名前>` / `// @outline-offset <名前>` / `// @outline-fade <名前>` /
  `float4 Outline(SurfaceInput IN)`
- `ShaderAsset.Outline` / `OutlineWidthParam` / `OutlineOffsetParam` / `OutlineFadeParam`
- `GraphicsSettings.CustomOutlineCount`（`Engine.Graphics`。最後のフレームで描いた線の数。確認用）
- `FrameDebugEventType.CustomOutline`（= 11）
- C++ : `RHI::CustomShaderSettings.Outline` / `OutlineParams`（前の `Padding[3]` の所。大きさは 32 byte のまま）、`RHI::CUSTOM_OUTLINE_NO_PARAM`、
  `IRenderHardwareInterface::GetCustomOutlineCount`、`Renderer_GetCustomOutlineCount`、`Pipeline::GetCustomOutlinePso`、
  `CommandContext::drawCustomOutlines`、hlslTemplate の `VSOutline`、生成する `PSCustomOutline`
- テスト : `--editor-test-section customshader-outline`（全体にも入る）/ `customshader-outline-view-<forward|msaa|deferred|ssao>`（撮る）/
  `customshader-outline-bench`。`FbxSamples.OutlineSpheres`（頂点の色 A 1 / 0.5 / 0 の球）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| `@outline on` の不透明の自分のシェーダー | （無かった） | 不透明の自分のシェーダーを描いた直後に、線の物だけ「Outline (custom)」のパスで描く |
| `@outline` の無いシーン | — | 変わらない（パス / 描画 / 時間とも） |

### 2-3. 決まり

- 太さは画面の px（窓 / 解像度が変わっても同じ px）。`@outline-fade` を付けるとその距離より遠くで距離に合わせて細くなる
- 頂点の色の RGB は使わない（A だけ）。Blender のアドオン 1.3.0 の Outline Width で部位ごとに A を付けられる
- `@queue transparent` / `@depth read` とは一緒に使えない（コンパイルのエラー）
- 太さ 0 のマテリアル / 画面の外の物は描かない

### 2-4. できていない所（正直に）

- 法線が割れた所（硬い辺）では線が切れる（面ごとに押し出すため）。なめらかな法線のモデル向き。輪郭線用のなめらかな法線を頂点に持たせる案は後
- 見本のトゥーン（ToonCommon）に `@outline` と `Outline()` を入れるのは TS5（版なし）

---

## 3. アップグレードの手順

1. ランチャーで版 7.3.0.0 を選んでプロジェクトを開く（7.2.1.0 以前のエディターも Package に残してある）

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.3.0.0 と履歴
- `RHI/Source/Public/rhiTypes.h` : `CustomShaderSettings.Outline` / `OutlineParams`、`CUSTOM_OUTLINE_NO_PARAM`、`FrameDebugEventType::CustomOutline`
- `RHI/Source/Public/rhi.h`、`RHI/Source/RenderHardwareInterface.h/.cpp` : `GetCustomOutlineCount`
- `RHI/Source/DirectX12/RHIObject/Pipeline.h/.cpp` : `VsOutline` / `PsOutline` のコンパイル、`GetCustomOutlinePso`
- `RHI/Source/DirectX12/RHIObject/CommandContext.h/.cpp` : `drawCustomOutlines`、線の数、パスの名前
- `RHI/Source/Shader/hlslTemplate.shader` : `VSOutline`
- `Renderer/Source/rendererDll.cpp` : `Renderer_GetCustomOutlineCount`
- `CSharp_console/GameEngine.Runtime/Assets/ShaderAsset.cs` : `@outline*` を読む / `PSCustomOutline` を書く / `_surfaceInput()`
- `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` : `CustomShaderSettings` の 2 つ、`Renderer_GetCustomOutlineCount`
- `CSharp_console/GameEngine.Runtime/Engine.cs` : `CustomOutlineCount`
- `CSharp_console/GameEngine.Runtime/FrameDebugger.cs`、`CSharp_console/GameEngine.Editor/FrameDebuggerWindow.cs` : Draw custom outline
- `CSharp_console/GameEngine.Editor/Fbx/FbxSamples.cs` : `OutlineSpheres`、`GeometryOptions.ControlPointNormals`
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節の登録と全体への追加
- `Docs/Manual/template.html` : 節「輪郭線のパス @outline (v7.3)」
- `Docs/Reference/template.html` : 「v7.3 (TS4) 輪郭線のパス」
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Editor/EditorTest.CustomShaderOutline.cs`
- `.claud/rereasenote/rereasenote_v7.3.0.0.md`（これ）
- `.claud/log/ts4_outline_2026-12-12.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.3.0.0/`（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- customshader-outline 11 / 0 (書き方 / エラー / 線の数 / 太さ 0 / Render Graph のパス (線がある時だけ、Opaque の中) / 読み直し on↔off /
  Forward・Forward+SSAO・Deferred・MSAA 4x・Deferred+SSAO で 1 物 1 回 (影あり = 影のパスに入らない) / 画面の外は描かない)
- 撮った絵 (太さ 6 px、頂点の色 A 1 / 0.5 / 0 の球、赤道の行の左 / 右 と上の極の線の px):
  Forward 1280x720 窓 (シーン 630x378) : 6 / 3 / 0、1920x1080 窓 (シーン 1270x738) : 6 / 3 / 0、縦長 900x1032 窓 (シーン 250x690、真ん中の球だけ入る) : 3、
  Deferred / Forward+SSAO 720 : 6 / 3 / 0 (Forward と同じ画素数)、MSAA 4x 720 : 6〜7 / 4 / 0〜1、MSAA 4x 1080 : 6〜7 / 3〜4 / 0〜1 (縁の混ざった画素の分)
- ベンチ (Package の Girl、5 部位とも線のシェーダー、太さ 0 = 線なし / 3 px、Forward+SSAO+FXAA、GPU の合計 300 フレームの平均):
  10 体 1.960 → 2.870 ms (+0.91 ms = 1 体 約 0.09 ms。目標 0.15 ms 以下)。1 体は 0.943 → 0.447 ms (最初に測った方が温まる前で高い。差は測れていない)
- 全体の `--editor-test`（Release）: 1443 / 1（sprites「a ray hits the sprite quad」は前の版から）
