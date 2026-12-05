# Tsumugi Engine v5.1.0.0 リリースノート

- 前の版 : v5.0.0.0（develop `9aad21a`）
- この版 : v5.1.0.0（ブランチ `feature/v50-sound-sd7` の作業ツリーの上で作った。develop へのマージ前）
- 日付 : 2026-12-05
- **v6.0 VFX の 1 段目（VX1）: 土台 : アセットと標準の池**。物に付ける **Visual Effect** と、アセットの **VFX（`.vfx.json`）**、粒を GPU の上だけで出して動かす共有の池、
  `Vfx.PlayAt`、パラメーター、決まった種、エディターの作る / 置く / ▶ で確かめる / ParticleEmitter からの変換、見本の焚き火を足した
  （設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v5.0.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.1.0.0 で開けます。** 今までの ParticleEmitter と描画は変わりません（VFX を置いた時だけパスが増える）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `Vfx…` / `VisualEffect…`（`Vfx` / `VfxCurve` / `VisualEffect` など） | `using GameEngine;` のコードで名前がぶつかる（ビルドのエラー）。名前を変えるか、名前空間を付けて書く |
| `Assets/**/*.vfx.json` | 自分で置いた同じ拡張子のファイル | v5.1 から VFX のアセットとして読まれる（形が違うと読めないと出る） |
| `Assets/Samples/Vfx` / `Assets/Scenes/vfx_campfire.scene.json` / `Assets/VFX` | 同じ場所に自分の物を置いた | Create VFX Samples / Convert to Visual Effect で上書きされる |
| C++ の DLL（RHI / Renderer） | — | 変わった（新しい命令と関数を足した。古い DLL と混ぜない） |

### 既存のプロジェクトの確認結果（2026-12-05）

| プロジェクト | EditorVersion | 名前の重複 / .vfx.json / 見本の場所 | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- コンポーネント `VisualEffect`（Asset / PlayOnStart / Seed / TimeScale、Play / Stop / Pause / Resume / Restart、SetFloat / SetVector / SetColor / SetBool / ResetParameters / GetFloat、IsPlaying / IsAlive / AliveCount / Time）
- アセット `VisualEffectAsset`（`.vfx.json`）と値の型 : `VfxEmitter` / `VfxSpawn` / `VfxBurst` / `VfxInitialize` / `VfxUpdate` / `VfxRender` / `VfxParameter`、
  `VfxCurve` / `VfxGradient` / `VfxFloat` / `VfxVector3` / `VfxColor` / `VfxParameterValues`、列挙 `VfxShape` / `VfxVelocityMode` / `VfxCollisionMode` / `VfxSpriteShape` / `VfxBlend` / `VfxFacing` / `VfxFlipbookMode` / `VfxCurveMode` / `VfxParameterType`
- 静的クラス `Vfx`（`PlayAt` / `StopAll` / `PlayingCount`）と `VfxHandle`、`VisualEffectSystem`、`engine.Graphics.Vfx`（`VfxSettings` : Enabled / Capacity / Sorting / Collision と数）
- `AssetKind.VisualEffect`、`AssetManager.LoadVisualEffect` / `TryLoadVisualEffect` / `ReloadVisualEffect` / `SaveVisualEffect`、`AssetManager.SpriteTextureGeneration`
- C++ : `Renderer_SetVfxCapacity` / `SetVfxLut` / `SetVfxEmitters` / `GetVfxStats` / `GetVfxEmitterAlive`、描画の命令 14 / 15、FrameDebugger の `UpdateVfx` / `DrawVfx`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 描画のパス | — | Visual Effect / `Vfx.PlayAt` がある時だけ "VFX Update" が増え、VFX をパーティクルと同じ描き先に続けて描く（パーティクルが無ければパスの名前は "VFX"）。無い時は前と同じ |
| GPU パーティクルの並べ替え | 中に書いていた | 同じ処理を関数（`recordParticleSort`）に分けて VFX と共有（結果は同じ） |
| メニュー | — | Project の Create > **Visual Effect**、GameObject > Effects > **Visual Effect**、Assets > **Create VFX Samples** |
| ParticleEmitter の Inspector | — | **Convert to Visual Effect** のボタン |
| エディターの下の行 | — | VFX がある時 `VFX ...`（粒 / エミッター / エフェクト） |
| `.gitignore`（このリポジトリ） | — | `Project/Assets/**/*.vfx.json` / `Samples/Vfx/*.png` を入れる |
| テスト（`--editor-test`） | — | 区画 `vfx` を全体に入れた |

### 2-3. できていない所（正直に）

- 1 段目なので、VFX Editor の窓（VX2）、Mesh / Ribbon（VX3）、光 / 歪み（VX4）、自分のモジュール（VX5）、当たりの形 / 力場（VX6）、子エミッター / カットシーン / Prewarm / シーク（VX7）、LOD / Build Game の bin（VX8）はまだ。編集は Inspector の JSON
- 粒は世界の座標だけ（物を動かしても出た粒はついて来ない）、Transform の Scale は使わない
- VFX は ParticleEmitter の粒の後に描き、混ぜて並べない（半透明同士が重なると VFX が手前）
- 粒は全部で 26 万個（Capacity）、エミッターは 4096 まで。数（AliveCount）は 2〜3 フレーム遅れ
- 焚き火 1000 個（エミッター 4000）で CPU 1.7 ms。エミッターの数が多い時は CPU が先に重くなる
- **Package v5.0.0.0 と交互の重さの比べはしていない**（VFX の無いシーンの描画は同じパスのままなので変わらない想定。GPU パーティクルの並べ替えは関数に分けただけ）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.1.0.0)` で開く（v5.0.0.0 以前も残っているので、版の選択で戻せます）
4. 見本が欲しければ Assets > **Create VFX Samples** を押し、`Assets/Scenes/vfx_campfire.scene.json` を開いて再生する

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v5.1 で GameEngine の名前空間に増えた型と同じ名前の自分の型 (using GameEngine; のコードで名前がぶつかる)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(Vfx\w*|VisualEffect\w*)\b' |
  ForEach-Object { "[script : same name as a v5.1 VFX type] $($_.Path):$($_.LineNumber)" }
# 自分で置いた .vfx.json (v5.1 から VFX のアセットとして読まれる)
Get-ChildItem Assets -Recurse -Filter *.vfx.json -ErrorAction SilentlyContinue |
  ForEach-Object { "[asset : now read as a Visual Effect] $($_.FullName)" }
# 見本 / 変換で書かれる所
foreach ($p in 'Assets/Samples/Vfx', 'Assets/Scenes/vfx_campfire.scene.json', 'Assets/VFX') {
  if (Test-Path $p) { "[samples : rewritten by Create VFX Samples / Convert to Visual Effect] $p" } }
```

何も出なければ、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、見本の Campfire.vfx.json と見本の 2 か所が出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **Visual Effect / VFX（`.vfx.json`）** : エミッター（Spawn : Rate / PerDistance / Duration・Loop / Delay / Bursts、Initialize : 形 8 種 / 速さ / 向き / 寿命 / 大きさ / 色 / 回転 / 速度の受け継ぎ、
  Update : 重力 / Drag / Turbulence / カールノイズ / 大きさと色の寿命の曲線 / 深度の当たり、Render : コマ送り / 形 / Additive・Alpha / 向き 4 種 / ソフト）
- 値は「数」「[最小, 最大]」「パラメーター」のどれでも書け、`SetFloat` などでその物だけ変えられる。`EnabledParam` でエミッターの入 / 切
- **決まった種**（Seed）: 同じ種・同じ時間なら同じ粒が同じ所に出る
- **`Vfx.PlayAt`** : 物を作らずに 1 回出す（出し終えたら片付く）
- エディター : 作る / 落とす / ▶ で確かめる（再生中でなくても）/ JSON の編集（Undo）/ ParticleEmitter から変換
- **見本** : 焚き火（炎の 4×4 コマ送り / 火の粉 / 煙 / はぜる火花）の夜のシーン

### 計測（RTX 2070 の PC、Release、`vfx-bench`）

| 項目 | CPU | GPU 更新 | GPU 描画 |
|---|---|---|---|
| 焚き火 100 個（エミッター 400、粒 約 6000） | 0.15〜0.37 ms | 0.07〜0.09 ms | 0.03 ms |
| 焚き火 1000 個（エミッター 4000、粒 約 6 万） | 1.7 ms | 0.23〜0.34 ms | 0.04〜0.09 ms |
| 20 万粒（ノイズ、加算） | 0.02 ms | 0.17 ms | 0.15 ms |
| 20 万粒（Alpha、並べ替え） | 0.02 ms | 0.34 ms | 0.15 ms |
| エディターの全体のテスト（--editor-test） | pass 1221 / fail 2（下の ※） | | |

※ `[vfx] the campfire plays` はテストの待ち方（フレームの数）の問題で、実時間で待つように直して区画 `vfx` は 22 / 0。
※ `[sprites] a ray hits the sprite quad` は Package v5.0.0.0 でも同じプロジェクトで落ちる（VX1 の前から。光線がシーンの別の物に当たる）。直していない。

---

## 5. 変更したファイル（v5.0.0.0 → v5.1.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル（見本のプロジェクト `CSharp_console/Project`）

| 状態 | ファイル |
|---|---|
| 追加 | `Assets/Samples/Vfx/`（Flame.png / Campfire.vfx.json と .meta）、`Assets/Samples/Vfx.meta` |
| 追加 | `Assets/Scenes/vfx_campfire.scene.json`（+ .meta） |

Package では `Editor/TsumugiEngine_v5.1.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `RHI/Source/Shader/vfxSim.shader` / `vfxDraw.shader`、`RHI/Source/DirectX12/RHIObject/CommandContext_Vfx.cpp` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h`、`RHI/Source/RenderHardwareInterface.h/.cpp`、`RHI/Source/DirectX12/RHIObject/CommandContext.h/.cpp` / `CommandContext_Particles.cpp` / `Pipeline.h/.cpp`、`RHI/RHI.vcxproj(.filters)` |
| 変更 | `Renderer/Source/rendererDll.cpp` / `sceneRenderer.h/.cpp` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/VisualEffectAsset.cs` / `VfxCurve.cs` / `AssetManager.Vfx.cs`、`Components/VisualEffect.cs`、`Systems/VisualEffectSystem.cs`、`Vfx.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs` / `FrameDebugger.cs` / `Native/NativeMethods.cs` / `Rendering/RenderCommandBuffer.cs` / `Rendering/RenderPipeline.cs` / `Serialization/SceneSerializer.cs` / `Assets/AssetDatabase.cs` / `Assets/AssetManager.Sprites.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorApp.Vfx.cs` / `Inspector.Vfx.cs` / `VfxSamples.cs` / `EditorTest.Vfx.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs` / `Inspector.cs` / `Inspector.AssetField.cs` / `ProjectPanel.cs` / `FrameDebuggerWindow.cs` / `EditorTest.cs` |
| 変更 | `CSharp_console/Engine.props`（5.1.0.0）、`.gitignore` |
| 変更 | `Docs/Manual/template.html` / `make_manual.py` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt` / `.claud/log/v5.1.0.0_vfx_vx1_2026-12-05.txt` / `.claud/rereasenote/rereasenote_v5.1.0.0.md` |
