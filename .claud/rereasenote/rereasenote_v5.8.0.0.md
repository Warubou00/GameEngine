# Tsumugi Engine v5.8.0.0 リリースノート

- 前の版 : v5.7.0.0（develop `49b9e5b`）
- この版 : v5.8.0.0（ブランチ `feature/v58-vfx-vx8` にする予定。`feature/v57-vfx-vx7` の作業ツリーの上で作った）
- 日付 : 2026-12-07
- **v6.0 VFX の 8 段目（VX8）: 大きな数と書き出し**。エフェクトの **範囲**（Auto = GPU で測る / Fixed）、**画面の外で止める**（Pause / Keep Simulating / Kill）、
  **距離の段（LOD）**、**品質の段**（エミッターの Min Quality）、**予算**（粒 / エフェクトの数の上限と重要度）、`Vfx.PlayAt` の同じ VFX の上限、Project Settings の **VFX**。
  Build Game で VFX を **`.vfx.bin`** にし（VFX Strip Quality で上の品質のエミッターを外せる）、VFX のグラフのカーネルを **`Library/VfxKernels` の DXIL** で入れる（ゲームは DXC を使わない）
  （設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v5.7.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.8.0.0 で開けます。** `.vfx.json` の形の版は 1 のまま、`Culling` / `MinQuality` / `DisableAtLod` の無い物は書き出しも同じバイト列です。

**ただし動きが 1 つ変わります（承認済み）: カメラに映らない Visual Effect は止まります（Pause : 時間も粒も止めて描かない。映るとその続き）。**
映っていない間も動いていてほしいエフェクト（画面の外から入って来る煙など）は、VFX Editor の Culling / LOD で When Culled を Keep Simulating にするか、
`engine.Graphics.Vfx.Culling = false`（Project Settings の VFX の Culling）で v5.7 と同じにできます。カットシーンの VFX トラックの区間の中の物は止めません（描かないだけ）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| シーン / スクリプトの Visual Effect と `Vfx.PlayAt` | カメラの外 / 後ろにエフェクトがある | **映らない間は止まる**（映るとその続き）。止めたくなければ Keep Simulating / `Culling = false` |
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `VfxQuality` / `VfxBoundsMode` / `VfxCullAction` / `VfxLodLevel` / `VfxCulling` / `VfxCullState` / `VfxProjectValues` / `VfxBinary` | 名前がぶつかる（ビルドのエラー） |
| `Assets/**/*.vfx.json` | `"Culling"` / `"MinQuality"` / `"DisableAtLod"` という自分の値を書いている | 範囲 / 止め方 / 品質の段 / LOD として読む |
| `ProjectSettings.json` | `"Vfx"` という自分の値を書いている | VFX の設定として読む |
| `Assets/**/*.vfx.bin` | 自分の `.vfx.bin` がある | VFX のアセットとして扱う（同じ名前の `.vfx.json` が無い時に読む） |
| `.vfx.json` を v5.8 で保存した後に v5.7 以前で開く | Culling / MinQuality / DisableAtLod を使った | 読み飛ばされる（戻す時だけの注意） |
| C++ の DLL（RHI / Renderer）とシェーダー | — | 変わった（`g_EmitterAlive` が 7 倍、印 HIDDEN 256 / BOUNDS 512、`Renderer_GetVfxEmitterBounds` / `Renderer_CreateVfxKernelEx` / `Renderer_CreateVfxKernelBytecode` / `Renderer_GetVfxKernelKey`。古い DLL と混ぜない） |

### 既存のプロジェクトの確認結果（2026-12-07）

| プロジェクト | 名前の重複 / VFX の使用 / 読み方の変わるファイル | 判定 |
|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 該当なし（`check done` だけ） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 該当なし（`check done` だけ） | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `VisualEffectAsset.Culling`（`VfxCulling?` : `Bounds`（`VfxBoundsMode` Auto / Fixed）/ `Center` / `Size` / `WhenCulled`（`VfxCullAction` Pause / KeepSimulating / Kill）/ `CullDistance` / `Levels`（`VfxLodLevel` : `Distance` / `SpawnScale` / `Unlit`）/ `Priority` / `Normalize()` / `LodOf(distance, bias)`、`MaxLodLevels` 4）
- `VfxEmitter.MinQuality`（`VfxQuality` Low / Medium / High / Epic）/ `DisableAtLod`
- `Graphics.Vfx`（`VfxSettings`）: `Culling` / `Quality` / `LodBias` / `MaxParticles` / `MaxEffects` / `MaxPlayAtPerAsset`、`VisibleEffects` / `CulledEffects` / `BudgetCulled` / `PlayAtRecycled` / `BoundsMeasured` / `CullMilliseconds`
- `VfxEffectInfo.State`（`VfxCullState` Visible / Culled / Budget）/ `Lod` / `Distance` / `BoundsMin` / `BoundsMax` / `BoundsValid`
- `ProjectSettings.Vfx`（`VfxProjectValues`）
- `VfxBinary`（`Extension` / `IsBinary` / `BinaryPathOf` / `JsonPathOf` / `Encode(asset, strip)` / `Decode` / `FromBytes`）
- `VfxGraphAsset.LastFromCache` / `KernelKey` / `PrecompileKernel(json, folder)`
- エディター : `BuildSettings.VfxStripQuality`（`VfxStripQuality` None / Low / Medium / High）、`BuildResult.VfxCount` ほか
- C++ : `Renderer_GetVfxEmitterBounds(float*, count)` / `Renderer_CreateVfxKernelEx(source, bytecode, capacity, out size, error, errorCapacity)` /
  `Renderer_CreateVfxKernelBytecode(bytecode, size, error, errorCapacity)` / `Renderer_GetVfxKernelKey(source)`、`VFX_EMITTER_HIDDEN` 256 / `VFX_EMITTER_BOUNDS` 512

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| カメラに映らない Visual Effect / `Vfx.PlayAt` | 動かして描く（描く一覧で見えない粒を外すだけ） | **止める**（既定 Pause。VFX ごとに When Culled、全体は `Graphics.Vfx.Culling`）。カットシーンの VFX トラックの区間の中は描かないだけ |
| VFX の GPU の更新 | — | Simulate がエミッターの印を読み、HIDDEN なら描く一覧に入れない。Auto の範囲のエミッターは粒の範囲を測る（その時だけ範囲を読み戻す） |
| VFX のグラフのカーネル | 毎回 DXC でコンパイル | `Library/VfxKernels/<鍵>.bin` にあればそこから（DXC を使わない）、無ければコンパイルして書く。最初のカーネルで `[VFX] Graph kernel : ...` を出す |
| Build Game | `.vfx.json` をそのまま写す | `.vfx.bin` にする（VFX Strip Quality）。使うグラフのカーネルを `Data/Library/VfxKernels` に入れる。結果に `[Build] VFX : ...` |
| VFX Editor | — | 上に **Culling / LOD** の欄、Spawn Rate のモジュールに Min Quality / Disable at LOD |
| シーンビュー / VFX Profiler | — | 選んだエフェクトの範囲の箱（緑 / 灰）と (culled) / LOD。Profiler の上にカリングの数、表に State / LOD / Distance |
| Project Settings | — | **VFX**（Culling / Quality / LOD Bias / Max Particles / Max Effects / Max PlayAt per asset） |
| テスト（`--editor-test`） | — | 区画 `vfx-lod` / `vfx-build` を全体と `vfx-all` に入れた。`vfx-collision` / `vfx-events` は `Culling = false` で測る。`vfx-bench` の今までの行は `Culling = false`、最後にカリングの行 |

### 2-3. できていない所（正直に）

- 止めるかどうかはエフェクトごと（エミッターごとではない）。カメラは描くカメラ全部で、影を落とすだけの所（ライトから見える所）は見ない
- Auto の範囲は 2〜3 フレーム前の物（0.25 m の余白 + 出している間は出す所の箱を足す）。速く飛ぶ粒は画面の端で一瞬遅れて出ることがある（Fixed か Keep Simulating にする）
- Fixed の範囲を「シーンから」作る時は、エフェクトの回転を見ない（位置からのずれだけ）
- 予算で Kill の物は、粒が減ると次のフレームにまた出すので、上限の近くで出たり消えたりする（予算には Pause が向いている）。Keep Simulating は予算では Pause として止める
- 範囲を測るのは GPU で約 0.07 ms / 4000 エミッター（焚き火 1000 個）。Fixed にすると測らない
- カーネルのキャッシュは GPU の Shader Model ごと。書き出したゲームを違う Shader Model の GPU で動かすと、その場でコンパイルする（DXC は Player に入ったまま）
- VFX Strip Quality で外したエミッターは、ゲームの中で Quality を上げても戻らない

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.8.0.0)` で開く（v5.7.0.0 以前も残っているので、版の選択で戻せます）
4. カメラの外のエフェクトが止まって困る所があれば、その VFX の Culling / LOD で When Culled を Keep Simulating にする（または Project Settings > VFX > Culling を切る）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v5.8 で増えた型と同じ名前の自分の型 (GameEngine : VfxQuality / VfxBoundsMode / VfxCullAction / VfxLodLevel / VfxCulling / VfxCullState / VfxProjectValues / VfxBinary)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(VfxQuality|VfxBoundsMode|VfxCullAction|VfxLodLevel|VfxCulling|VfxCullState|VfxProjectValues|VfxBinary)\b' |
  ForEach-Object { "[script : same name as a v5.8 type] $($_.Path):$($_.LineNumber)" }
# VisualEffect / Vfx.PlayAt を使うスクリプト (v5.8 からカメラに映らないエフェクトは止まる : Graphics.Vfx.Culling / アセットの Culling.WhenCulled)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\bVfx\.PlayAt\b|\bVisualEffect\b' |
  ForEach-Object { "[script : uses VFX (off-screen effects now pause)] $($_.Path):$($_.LineNumber)" }
# シーンに Visual Effect がある物 (v5.8 からカメラに映らない間は止まる)
Get-ChildItem Assets -Recurse -Filter *.scene.json -ErrorAction SilentlyContinue |
  Select-String -Pattern '"(GameEngine\.)?VisualEffect"' -List |
  ForEach-Object { "[scene : has Visual Effects (off-screen effects now pause)] $($_.Path)" }
# .vfx.json に "Culling" / "MinQuality" / "DisableAtLod" がある物 (v5.8 から読む)
Get-ChildItem Assets -Recurse -Filter *.vfx.json -ErrorAction SilentlyContinue |
  Select-String -Pattern '"(Culling|MinQuality|DisableAtLod)"\s*:' |
  ForEach-Object { "[file : Culling / MinQuality / DisableAtLod are now read by the VFX] $($_.Path):$($_.LineNumber)" }
# ProjectSettings.json に "Vfx" がある (v5.8 から VFX の設定として読む)
if (Test-Path ProjectSettings.json) {
  Select-String -Path ProjectSettings.json -Pattern '"Vfx"\s*:' | ForEach-Object { "[file : Vfx is now read as the VFX settings] $($_.Path):$($_.LineNumber)" }
}
# Assets に自分の .vfx.bin がある (v5.8 から VFX として扱う。.vfx.json が無い時に読む)
Get-ChildItem Assets -Recurse -Filter *.vfx.bin -ErrorAction SilentlyContinue | ForEach-Object { "[file : .vfx.bin is now a VFX asset] $($_.FullName)" }
"check done"
```

`check done` だけが出れば、そのまま上げて問題ありません。VFX を使っている行が出たら、カメラの外で止まって困る物が無いか確かめてください。
（見本のプロジェクト `CSharp_console/Project` で走らせると、VfxDemo.cs と vfx_* のシーンが出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **範囲** : Auto（GPU が粒の位置から測る。Wave の中のエミッターごとにまとめて書く）/ Fixed（Center / Size の箱。Set Fixed from scene）。シーンビューに緑の箱
- **画面の外 / 遠い** : When Culled（Pause / Keep Simulating / Kill）、Cull Distance
- **距離の段（LOD）** : 4 つまで（Distance から先は Spawn Scale 倍だけ出す / Unlit）、エミッターの Disable at LOD、全体の LOD Bias
- **品質の段** : エミッターの Min Quality（Low〜Epic）と `Graphics.Vfx.Quality`（既定 High）
- **予算** : Max Particles / Max Effects を超えると重要度（Priority × 大きさ ÷ 距離）の低い物から止める。`Vfx.PlayAt` の同じ VFX の上限（古い物から片付ける）
- **書き出し** : `.vfx.bin`（約 1/4〜1/8 の大きさ、書き換えを検出）、VFX Strip Quality、グラフのカーネルの DXIL を入れる（ゲームは DXC を使わない。キャッシュから 3 ms）

### 計測（RTX 2070 の PC、Release、`vfx-bench`、同じプロジェクトの写し、v5.7.0.0 の Package（OLD）と交互に 3 回ずつ × 2）

値は中央値の範囲（ms）。今までの行は v5.7 と同じ仕事で比べるため `Culling = false` で測った。NEW の 1 回目は 2 回とも、PC を使っている人の操作で窓が最小化 → 閉じられたので数えていない。

| 見る物 | OLD CPU | NEW CPU | OLD GPU 更新 | NEW GPU 更新 | 描画（OLD / NEW） |
|---|---|---|---|---|---|
| 焚き火 100 個 | 0.13〜0.16 | 0.16 | 0.083〜0.087 | 0.077〜0.082 | 0.031〜0.032 / 0.032 |
| 焚き火 1000 個（カリング切り） | 1.34〜1.67 | 1.45〜1.76 | 0.331〜0.340 | 0.336〜0.345 | 0.102〜0.104 / 0.103〜0.104 |
| 20 万粒（ノイズ） | 0.007〜0.011 | 0.007〜0.024 | 0.186〜0.191 | 0.195〜0.203 | 0.147〜0.150 / 0.150〜0.151 |
| 20 万粒（並べ替え） | 0.007〜0.011 | 0.007〜0.016 | 0.359〜0.365 | 0.368〜0.380 | 0.154〜0.156 / 0.156 |
| 稲妻 200 個 | 0.25〜0.29 | 0.27〜0.33 | 0.053〜0.058 | 0.056〜0.058 | 0.045〜0.046 / 0.045〜0.046 |
| 光る煙 200 個 | 0.10〜0.11 | 0.11〜0.12 | 0.075〜0.078 | 0.078〜0.079 | 0.105〜0.125 / 0.124〜0.125 |
| 衝撃波 200 個 | 0.30〜0.34 | 0.31〜0.33 | 0.088〜0.100 | 0.085〜0.098 | 0.136〜0.143 / 0.138〜0.142 |
| 光の玉 200 個 | 0.14〜0.16 | 0.15〜0.17 | 0.082〜0.087 | 0.068〜0.089 | 0.031〜0.032 / 0.031〜0.032 |
| 字に集まる粒 20 個 | 0.027〜0.029 | 0.028〜0.030 | 0.330〜0.331 | 0.341〜0.344 | 0.131〜0.132 / 0.131〜0.133 |
| 屋根の雨 20 個 | 0.024〜0.026 | 0.026〜0.027 | 0.230〜0.254 | 0.242〜0.262 | 0.098 / 0.098 |
| 像の粒 10 個 | 0.019〜0.021 | 0.020〜0.028 | 0.502〜0.504 | 0.506〜0.509 | 0.102〜0.104 / 0.103〜0.104 |
| 花火 20 個 | 0.033〜0.037 | 0.039〜0.040 | 0.038 | 0.036〜0.038 | 0.027 / 0.027 |
| Seek 5 秒（150 刻み） | 0.23〜0.44 | 0.23〜0.32 | 3.06〜3.34 | 3.26〜3.39 | — |
| **新** 焚き火 1000 個 カリング（全部見える） | — | 1.45〜1.56 | — | 0.408〜0.409 | — / 0.103〜0.104 |
| **新** 焚き火 1000 個 半分がカメラの後ろ | — | 1.36〜1.42 | — | 0.287〜0.289 | — / 0.060〜0.061 |

- 今までの VFX（カリング切り）: GPU の更新は Simulate がエミッターの印を読む分で **+0〜6 %**（20 万粒 0.19 → 0.20 ms）。描画は同じ。CPU は焚き火 1000 個で **+0.1 ms** 前後（LOD / 品質の段の確かめ）。
- カリングを入れた時（既定）: 全部見えていても範囲を測る分 **GPU +0.07 ms / 4000 エミッター**、カリングを決める CPU は **0.09〜0.10 ms / 1000 個**。
  半分が後ろの時は、GPU 更新 0.34 → 0.29 ms、描画 0.10 → 0.06 ms と、止めた分だけ軽くなる。
- 最初の形（Wave の最初のエミッターだけまとめる）は範囲を測る分が +0.04〜0.11 ms とぶれたので、エミッターごとに回す形にした。
- `.vfx.bin` : 花火 8773 → 1135 バイト、字に集まる粒 3563 → 909 バイト。カーネル（14912 バイト）をキャッシュから作るのは 3 ms（コンパイルは 13〜119 ms）。
- 全体のテスト（`--editor-test`）: **pass 1331 / fail 1**（`[sprites] a ray hits the sprite quad` は前からの物）。vfx-lod 17 / vfx-build 8 は全体の中でも全部通った。
  1 回目の全体では vfx-cutscene の 3 つが落ちた（カットシーンの VFX トラックの物がカメラの外で Pause になり時間がずれた）→ 区間の中は止めない様にエンジンを直した。
- 撮影 : 今回は撮っていない（見た目は今までと同じ。範囲の箱はテストで線の数を確かめた）。

---

## 5. 変更したファイル（v5.7.0.0 → v5.8.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

見本のプロジェクト（`CSharp_console/Project`、Package の SampleProject）: 増えた見本は無い（今までの VFX の見本はカリングの既定 = Auto / Pause で動く）。
プロジェクトの `Library/VfxKernels/` にグラフのカーネルのキャッシュができる（消しても作り直す。git に入れなくてよい）。
Package では `Editor/TsumugiEngine_v5.8.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `RHI/Source/Shader/vfxSim.shader` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h`、`RHI/Source/RenderHardwareInterface.h/.cpp`、`RHI/Source/DirectX12/RHIObject/CommandContext.h` / `CommandContext_Vfx.cpp` / `Pipeline.h/.cpp` |
| 変更 | `Renderer/Source/rendererDll.cpp` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/VfxBinary.cs`、`Systems/VisualEffectSystem.Culling.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/VisualEffectAsset.cs` / `VfxGraphAsset.cs` / `AssetManager.Vfx.cs` / `AssetManager.VfxGraph.cs` / `AssetDatabase.cs` / `UserDataBinary.cs`、`Native/NativeMethods.cs` / `ProjectSettings.cs` / `Engine.cs` / `Systems/VisualEffectSystem.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.VfxLod.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/GameBuilder.cs` / `BuildWindow.cs` / `VfxEditor.Draw.cs` / `VfxProfiler.cs` / `EditorApp.VfxScene.cs` / `EditorTest.cs` / `EditorTest.Vfx.cs` / `EditorTest.VfxCollision.cs` / `EditorTest.VfxEvents.cs` |
| 変更 | `CSharp_console/Engine.props`（5.8.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v5.8.0.0_vfx_vx8_2026-12-07.txt` / `.claud/rereasenote/rereasenote_v5.8.0.0.md` |
