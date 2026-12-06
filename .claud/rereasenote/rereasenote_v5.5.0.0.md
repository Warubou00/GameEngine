# Tsumugi Engine v5.5.0.0 リリースノート

- 前の版 : v5.4.0.0（develop `ffc33bc`）
- この版 : v5.5.0.0（ブランチ `feature/v55-vfx-vx5`。`feature/v54-vfx-vx4` の作業ツリーの上で作った）
- 日付 : 2026-12-06
- **v6.0 VFX の 5 段目（VX5）: 自分のモジュール（式のグラフ）**。ノードをつないだ **VFX のグラフ**（`.vfxgraph.json`）から HLSL を作り、**別のスレッドでコンパイル**した計算のカーネルで粒を動かす。
  粒ごとの**自分の値**（Set / Get Attribute、8 float まで）、画像の明るい所の点 **Point Cache**、VFX Editor の **Custom** のモジュール、**VFX Graph の窓**、見本の**字に集まる粒**を足した
  （設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v5.4.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.5.0.0 で開けます。** `.vfx.json` の形の版は 1 のまま、Custom のモジュールが無いエミッターは書き出しも同じバイト列で、今までの VFX の動き / 見た目は変わりません（グラフを使わない時は GPU の仕事も増えません）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `VfxGraph` / `VfxGraphAsset` / `VfxCustom` | 名前がぶつかる（ビルドのエラー） |
| ゲームのコード | `AssetKind` を switch で全部並べている | `AssetKind.VfxGraph` が増えた（既定の分岐に入る） |
| `Assets/**/*.vfxgraph.json` | 同じ拡張子の自分のファイルがある | VFX のグラフとして読む（Project の表示 / ダブルクリックで VFX Graph の窓） |
| `Assets/**/*.vfx.json` | エミッターに `"Custom"` という自分の値を書いている | Custom のモジュール（`{ "Enabled", "Graph" }`）として読む |
| `Assets/Samples/Vfx/Letters.png` / `GatherLetters.vfxgraph.json` / `GatherLetters.vfx.json`、`Assets/Scenes/vfx_gather_letters.scene.json` | 同じ名前の自分のファイルがある | **Assets > Create VFX Samples** を押すと見本で上書きされる（押さなければ何もしない） |
| `.vfx.json` を v5.5 で保存した後に v5.4 以前で開く | Custom のモジュールを付けた | Custom は読み飛ばされ、グラフの無い粒として動く（戻す時だけの注意） |
| C++ の DLL（RHI / Renderer） | — | 変わった（VFX のルートシグネチャに u11 / u12 / t3 / t4、`Renderer_CreateVfxKernel` など 4 つ。古い DLL と混ぜない） |

### 既存のプロジェクトの確認結果（2026-12-06）

| プロジェクト | 名前の重複 / 読み方の変わるファイル / 上書きされるファイル | 判定 |
|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 該当なし（`check done` だけ） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 該当なし（`check done` だけ） | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `VfxGraph`（static : `Extension` / `Library` / `Categories` / `Create` / `CreateDefault` / `FromJson` / `Generate` / `Layout` / `ParamSlot` / `PointCacheSlot` / `MaxAttributeFloats` 8 / `MaxParamVectors` 8）
- `VfxGraphAsset`（`Path` / `SourceText` / `Graph` / `Result` / `Layout` / `Kernel` / `KernelVersion` / `RunningLayout` / `Points` / `Error` / `NodeErrors` / `IsCompiling` / `LastCompileMs` / `CompileCount` / `IsRunning` / `SourceFilter` / `SetJson` / `Regenerate` / `Poll` / `WaitForCompile` / `WaitAll`）
- `AssetManager.LoadVfxGraph` / `TryLoadVfxGraph` / `ReloadVfxGraph` / `PollVfxGraphs` / `LoadedVfxGraphs` / `ResolveFile`、`AssetKind.VfxGraph`
- `VfxEmitter.Custom`（`VfxCustom` : `Enabled` / `Graph` / `IsUsed`）
- `Graphics.Vfx.GraphKernels` / `GraphPoints` / `GraphAttributes`
- `ShaderGraph.Defs` / `DefCategories` / `BuildCode` / `BuiltCode`、`NodeContext.UserData`
- C++ : `Renderer_CreateVfxKernel(source, error, cap)` / `Renderer_DestroyVfxKernel` / `Renderer_SetVfxCustom(kernels, count, params, paramCount, flags)` / `Renderer_SetVfxPoints(points, count)`、
  `MAX_VFX_KERNELS` 16 / `VFX_CUSTOM_PARAMS_PER_EMITTER` 8 / `MAX_VFX_CUSTOM_EMITTERS` 2048 / `MAX_VFX_POINTS` 262144 / `VFX_CUSTOM_ATTRIBUTES`、`VfxEmitterData.RenderExtra` の 16〜31 bit（v5.4 では予備）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| VFX の GPU の更新 | Emit → Simulate | グラフを使う粒がある時だけ、間に CSVfxCustom（グラフごとに 1 回）。自分の値を使うグラフがある時だけ 16 MB のバッファを作り、Simulate が一緒に詰める |
| ShaderCompiler（DXC） | メインのスレッドだけ | 別のスレッドからも呼ぶので mutex で 1 つずつ（シーンのシェーダーのコンパイル中にグラフを保存すると、少し待つ） |
| シェーダーグラフ | — | コードを作る所を `BuildCode` に切り出した（出す HLSL は同じ。テストで確認） |
| ShaderGraph の窓 | シェーダーグラフだけ | 同じ窓の作りで VFX Graph の窓も（View > VFX Graph） |
| VFX Editor | Custom のモジュールなし | + Module に Custom (VFX Graph)、赤（グラフが無い / プロジェクトに無い / エラー） |
| Project | — | Create > VFX Graph、`.vfxgraph.json` のタイル "VfxGr"、ダブルクリックで開く、ファイルが変わると読み直してコンパイル |
| Assets > Create VFX Samples | 焚き火〜光の玉 | + 字に集まる粒と `vfx_gather_letters` のシーン |
| Engine の終わり | — | 動いているグラフのコンパイルを待ってから C++ を閉じる（`VfxGraphAsset.WaitAll`、最大 10 秒） |
| テスト（`--editor-test`） | — | 区画 `vfx-graph` を全体に入れた（撮影 `vfx-graph-view`、`vfx-all` にも）。`vfx-bench` に字に集まる粒 20 個 |

### 2-3. できていない所（正直に）

- グラフは粒の Initialize / Update だけ（描画のグラフ / イベント / 粒の間の読み書きは無い）。Initialize はエミッターの Initialize のモジュールの後、Update は重力 / 抵抗 / ノイズの前に決まっている
- グラフで Life を延ばすとエミッターのスロットの片付け（Lifetime の最大で数える）が早すぎる事がある。Lifetime の中にする（マニュアルに書いた）
- 自分の値は 8 float まで、同時に使えるグラフは 16 種類、Custom の付いたエミッターは同時に 2048 個、点の表は全部で 262144 点
- 書き出したゲームでは初めの数フレームはグラフ無しで動く（別のスレッドのコンパイルが終わってから効く。ふつう 50 ms 以内）
- Point Cache は画像の XY 面だけ（メッシュの面 / 3D の点の表は無い）
- 粒ごとの小さい CPU の増え（エミッターごとに Custom を見る）: 焚き火 100 個で +0.02 ms ほど（下の計測）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.5.0.0)` で開く（v5.4.0.0 以前も残っているので、版の選択で戻せます）
4. 見本を見る時は Assets > Create VFX Samples の後、`Assets/Scenes/vfx_gather_letters.scene.json` を開いて再生

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v5.5 で増えた型と同じ名前の自分の型 (GameEngine : VfxGraph / VfxGraphAsset / VfxCustom)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(VfxGraph|VfxGraphAsset|VfxCustom)\b' |
  ForEach-Object { "[script : same name as a v5.5 type] $($_.Path):$($_.LineNumber)" }
# AssetKind を switch で全部並べているスクリプト (VfxGraph が増えた)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\bAssetKind\.VisualEffect\b' |
  ForEach-Object { "[script : AssetKind has a new member VfxGraph] $($_.Path):$($_.LineNumber)" }
# .vfxgraph.json という名前のファイル (v5.5 から VFX のグラフとして読む)
Get-ChildItem Assets -Recurse -Filter *.vfxgraph.json -ErrorAction SilentlyContinue |
  ForEach-Object { "[file : now read as a VFX graph] $($_.FullName)" }
# .vfx.json に "Custom" がある物 (v5.5 からエミッターの Custom のモジュールとして読む)
Get-ChildItem Assets -Recurse -Filter *.vfx.json -ErrorAction SilentlyContinue |
  Select-String -Pattern '"Custom"\s*:' |
  ForEach-Object { "[file : Custom is now the VFX graph module] $($_.Path):$($_.LineNumber)" }
# Assets > Create VFX Samples が書き直すファイル (v5.5 で増えた物。中身が違えば上書き)
foreach ($f in 'Assets/Samples/Vfx/Letters.png', 'Assets/Samples/Vfx/GatherLetters.vfxgraph.json', 'Assets/Samples/Vfx/GatherLetters.vfx.json',
               'Assets/Scenes/vfx_gather_letters.scene.json') {
  if (Test-Path $f) { "[file : rewritten by Assets > Create VFX Samples] $f" }
}
"check done"
```

`check done` だけが出れば、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、見本のファイルが出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **VFX のグラフ**（`.vfxgraph.json`）: Project の Create > VFX Graph で作り、VFX Graph の窓でノードをつなぐ。出力 **Initialize**（生まれた時）/ **Update**（毎フレーム。Force / Kill など）
- **ノード** : Particle / Emitter / Random / Curl Noise / Rotate Around Axis / Point Cache / Set・Get Attribute / Float・Vector3・Color Parameter と、シェーダーグラフと同じ Math / Vector / Noise / Channel / Constant
- **別のスレッドのコンパイル** : 保存すると HLSL を作ってコンパイル（冷えた時 33〜46 ms）し、出来たら動いている粒がそのまま新しい計算に替わる。エラーは前のグラフのまま動き、ノードが赤くなる
- **自分の値** : 粒ごとに名前の付いた値（8 float まで）を生まれた時 / 毎フレーム書いて読む
- **Point Cache** : 画像の明るい所の点（字や絵の形に粒を並べる / 集める）
- **Custom のモジュール** : VFX Editor でエミッターにグラフを付ける。グラフのパラメーターは Visual Effect の同じ名前のパラメーター（`SetFloat` など）
- 見本 : 字に集まる粒（球の中から渦を巻いて "TSUMUGI" に集まる。`GatherLetters` + `Letters.png`）、シーン `vfx_gather_letters`

### 計測（RTX 2070 の PC、Release、`vfx-bench`、同じプロジェクトの写し、温めの 1 回の後に交互に 2 回ずつ）

| 項目 | v5.4.0.0（Package） CPU / GPU 更新 / 描画 | v5.5.0.0 CPU / GPU 更新 / 描画 |
|---|---|---|
| 焚き火 100 個（エミッター 400） | 0.17〜0.18 / 0.074 / 0.032 ms | 0.19〜0.20 / 0.074〜0.075 / 0.032 ms |
| 焚き火 1000 個（エミッター 4000） | 1.77〜2.30 / 0.338〜0.377 / 0.102〜0.118 ms | 1.92〜2.14 / 0.352〜0.371 / 0.109〜0.115 ms |
| 20 万粒（ノイズ、加算） | 0.016〜0.018 / 0.174 / 0.150 ms | 0.020〜0.027 / 0.173〜0.174 / 0.149〜0.150 ms |
| 20 万粒（Alpha、並べ替え） | 0.013〜0.018 / 0.348〜0.350 / 0.155〜0.156 ms | 0.021 / 0.346〜0.348 / 0.155〜0.156 ms |
| 稲妻 200 個（リボン） | 0.30〜0.31 / 0.047 / 0.045 ms | 0.31〜0.33 / 0.048〜0.050 / 0.045〜0.046 ms |
| メッシュの粒 4 万個 | 0.013〜0.014 / 0.055 / 0.908〜0.916 ms | 0.015〜0.016 / 0.055〜0.056 / 0.915〜0.916 ms |
| 光る煙 200 個 | 0.14〜0.17 / 0.066〜0.076 / 0.099〜0.129 ms | 0.15〜0.18 / 0.074〜0.076 / 0.129 ms |
| 衝撃波 200 個 | 0.39〜0.41 / 0.084〜0.088 / 0.143〜0.150 ms | 0.38〜0.43 / 0.085〜0.087 / 0.149 ms |
| 光の玉 200 個 | 0.25 / 0.069〜0.071 / 0.031 ms | 0.23〜0.24 / 0.071 / 0.031〜0.032 ms |
| 字に集まる粒 20 個（グラフ + 自分の値 + 点の表 3708 点、約 16.8 万粒、新） | — | 0.06〜0.07 / 0.31 / 0.13 ms |
| 保存 → カーネルの差し替え（新） | — | 冷えたコンパイル 33〜46 ms（別のスレッド、メインのスレッドは 0.2 ms 以下）、ファイルの保存から差し替えまで 150 ms（目標 300 ms 以下） |
| エディターの全体のテスト（--editor-test） | — | pass 1273 / fail 2 → 下の注 |

GPU は今までの VFX で差が無い。CPU はエミッターごとに Custom を見る分、0.01〜0.02 ms ほど増える（焚き火 1000 個は揺れの方が大きい）。
字に集まる粒の GPU の更新 0.31 ms はグラフの無い 20 万粒（0.17 ms）より重い（グラフのカーネル 1 回 + 自分の値 64 バイト / 粒の読み書き）。
全体のテストの fail 2 : `[sprites] a ray hits the sprite quad`（v5.0 から同じプロジェクトで落ちる前からの物。直していない）、`[audio] the first LowPass / HighPass rebuilds the voice at the same position`（時間の揺れ。`audio` だけで pass 26 / fail 0）。

---

## 5. 変更したファイル（v5.4.0.0 → v5.5.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

見本のプロジェクト（`CSharp_console/Project`、Package の SampleProject）: 追加 `Assets/Samples/Vfx/Letters.png` / `GatherLetters.vfxgraph.json` / `GatherLetters.vfx.json`（と .meta）、`Assets/Scenes/vfx_gather_letters.scene.json`（と .meta）。
Package では `Editor/TsumugiEngine_v5.5.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `RHI/Source/Shader/vfxSim.shader`、`RHI/Source/Shader/shaderCompiler.h/.cpp` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h`、`RHI/Source/RenderHardwareInterface.h/.cpp`、`RHI/Source/DirectX12/RHIObject/CommandContext.h` / `CommandContext_Vfx.cpp` / `Pipeline.h/.cpp` |
| 変更 | `Renderer/Source/rendererDll.cpp` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/VfxGraph.cs` / `VfxGraphAsset.cs` / `AssetManager.VfxGraph.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` / `Assets/AssetDatabase.cs` / `Assets/Model.cs` / `Assets/ShaderGraph.cs` / `Assets/VisualEffectAsset.cs` / `Engine.cs` / `Systems/VisualEffectSystem.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.VfxGraph.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/ShaderGraphWindow.cs` / `EditorApp.cs` / `EditorApp.Edit.cs` / `ProjectPanel.cs` / `VfxEditor.cs` / `VfxEditor.Draw.cs` / `VfxSamples.cs` / `EditorTest.cs` / `EditorTest.Vfx.cs` |
| 変更 | `CSharp_console/Engine.props`（5.5.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v5.5.0.0_vfx_vx5_2026-12-06.txt` / `.claud/rereasenote/rereasenote_v5.5.0.0.md` |
