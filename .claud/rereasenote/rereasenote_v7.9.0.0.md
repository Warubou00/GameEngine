# Tsumugi Engine v7.9.0.0 リリースノート

- 前の版 : v7.8.0.0（develop `348a1e1`）。その後に L2D1（Cubism SDK の D3D12 版のライブラリ、develop `4c18d67`。エンジンの版は上げていない）
- この版 : v7.9.0.0（ブランチ `feature/live2d-l2d2`）
- 日付 : 2026-12-20
- **Live2D のモデル（L2D2）** : Live2D Cubism のモデル（`.model3.json`）をモデルごとのテクスチャに描き、世界の板か UI に出す。
  描くのは新しい `Live2D.dll`（L2D1 の D3D12 版のレンダラーを C の関数で出す物）。RHI に「外の描画の口」を足した
- `Live2D.dll` は **Cubism SDK for Native を置いてビルドした時だけ** できる。無ければ Live2D のモデルが出ないだけで、他は今までどおり動く

---

## 1. アップグレードできるか（結論）

**v7.8.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.9.0.0 で開けます。** ファイルの形は変わっていません（足しただけ）。
絵も変わりません（Live2D のモデルを置いた時だけ新しい物が描かれる）。

| 確認する物 | 影響 |
|---|---|
| シーン | 変わらない（`Live2DModel` コンポーネントを付けた時だけ保存に入る） |
| FBX / `.meta` / マテリアル | 変わらない |
| ProjectSettings.json | 変わらない |
| Library | 変わらない |
| ゲームのコード | 型が増えた（`Live2DModel` / `Live2DDisplay` / `Live2DInstance` / `Live2DMotionPriority` / `Live2DParameter` / `Live2DStats` / `ULive2DImage`）。同じ名前の自分の型があると名前がぶつかる（下の確かめるスクリプト） |
| UI | `UIPainter.TexturePremultiplied`、`UITextures.PremultipliedFlag`（0x40000000）が増えた。今までの UI の絵は同じ |
| Package | `Package/Editor/TsumugiEngine_v7.9.0.0/`（前の版も残す）。**`Live2D.dll` は入れていない**（下の 2-5） |

### 既存のプロジェクトの確認結果（2026-12-20、下のスクリプト）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | そのまま上げてよい（名前のぶつかり 0、Live2D のモデル 0） |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | そのまま上げてよい（同上） |
| `CSharp_console/Project` | そのまま（同上） |

---

## 2. 確認が必要な所

### 2-1. 決まり

- 描く順 : `RenderFrame` の始め（カメラより前）に、そのフレームに見せるモデルだけ、モデルごとのテクスチャ（RGBA8、透明で消す、既定 1024x1024）に描く
- 見せる物 : `Live2DModel` の `Display = Billboard` は毎フレーム。`TextureOnly` は使う側が `Instance.RequestDraw()` を呼んだフレームだけ。`ULive2DImage` は見えている時だけ
- 出力は **乗算済みアルファ**。板は `@blend premultiplied` の自分のシェーダー（半透明の列、影を落とさない、両面）、UI は `UIPainter.TexturePremultiplied`
- 自動の動き : まばたき / 呼吸 / 物理 / ポーズ / 口（Cubism SDK の見本と同じ順）。Idle のグループのモーションが終わったら次をランダムに流す
- パラメーターの上書き（`SetParameter`）は物理の前に入れる（物理が上書きに付いてくる）
- 外の描画の口（RHI）: 呼ぶ前の描画先は色 1 枚 / MSAA 無し。戻った後は RHI が全部の状態を付け直し、描画先をシェーダーで読める状態にして外す

### 2-2. 足した型 / メンバー

- `Live2DModel`（コンポーネント）: `Model` / `TextureWidth` / `TextureHeight` / `Display` / `Height` / `Pivot` / `Billboard` / `Color` / `ModelScale` / `ModelOffset` /
  `IdleMotionGroup` / `Expression` / `Speed` / `EyeBlink` / `Breath` / `Physics` / `Pose` / `LipSync` / `HighPrecisionMask`、`Instance`
- `Live2DDisplay`（`Billboard` / `TextureOnly`）、`Live2DMotionPriority`（`None` / `Idle` / `Normal` / `Force`）、`Live2DParameter`、`Live2DStats`
- `Live2DInstance` : `Load` / `IsAvailable` / `GetStats` / `RequestDraw` / `Update`、モーション（`MotionGroups` / `GetMotionCount` / `StartMotion` / `StartRandomMotion` / `IsMotionFinished` / `StopAllMotions`）、
  表情（`Expressions` / `SetExpression`）、パラメーター（`ParameterCount` / `FindParameter` / `GetParameter` / `SetParameter` / `ClearParameter`）、`SetLipSync`、パーツ（`PartCount` / `GetPartName` / `GetPartOpacity`）、`TextureIndex` / `CanvasSize`
- `ULive2DImage`（UI のウィジェット : `Source` / `ImageSize` / `ColorAndOpacity`）、`UIPainter.TexturePremultiplied`
- `RenderCommandBuffer.DrawExternal(id, arg)`
- C++ : `RenderCommandType::DrawExternal`、`RHI::ExternalDrawContext` / `ExternalDrawCallback` / `UI_TEXTURE_PREMULTIPLIED`、`IRHI::RegisterExternalDraw` / `UnregisterExternalDraw` / `GetExternalDrawCount`、
  `Renderer_RegisterExternalDraw` / `Renderer_UnregisterExternalDraw` / `Renderer_GetExternalDrawCount`
- `Live2D.dll`（`Live2D/Live2D/Source/live2d.h` の `Live2D_*`）
- Profiler の値 : `Live2D models` / `Live2D drawn` / `Live2D system (ms)`、描画パス `Live2D`
- 見本 : `GameEngine_console --scene live2d`（`--live2d-model` / `--live2d-count` / `--live2d-size` / `--live2d-ui`。1 : モーションのグループ / 2 : 表情）
- テスト : `python Live2D/Tests/run_tests.py`（`Live2DDllTest` を足した）

### 2-3. 動きが変わった所

| 変わった所 | 以前 | 今 | 前と同じにするには |
|---|---|---|---|
| UI のテクスチャの番号 | そのまま | 0x40000000 のビットを乗算済みの印にする（番号からは外す） | — （番号がそこまで大きくなることは無い） |
| L2D1 のレンダラーの描画先 | 消す色を付けない | マスク = 白 / オフスクリーン = 透明 を付ける（デバッグレイヤーの警告が出なくなった。絵は同じ） | — |
| Live2D のテスト | 消す色の警告を捨てていた | 警告も全部数える | — |

### 2-4. 速さ（Release、RTX 2070、1280x720、hiyori_pro、1024x1024、UI 無し）

| 体 | フレーム | Live2D パスの GPU | Live2D.dll の描く CPU | 動かす CPU | 描画の数 |
|---|---|---|---|---|---|
| 0 | 1.148 ms | — | — | — | 0 |
| 1 | 1.187 ms | 0.025 ms | 0.068 ms | 0.106 ms | 113 |
| 2 | 1.271 ms | 0.043 ms | 0.130 ms | 0.219 ms | 230 |
| 3 | 1.324 ms | 0.065 ms | 0.191 ms | 0.323 ms | 343 |
| 4 | 1.492 ms | 0.095 ms | 0.270 ms | 0.466 ms | 456 |
| 5 | 1.601 ms | 0.124 ms | 0.325 ms | 0.545 ms | 569 |

  1 体あたり GPU 約 0.025 ms、CPU 約 0.17 ms。L2D1 の単体のテスト（GPU 0.023 ms / CPU 0.062 ms）とほぼ同じで、外の描画の口の重さはほぼ無い。
  ブレンドモードを多く使うモデル（SDK の Ren）は、L2D1 で測ったとおり 1 体 1.67 ms（描画先の写しが多い）

### 2-5. できていない所（正直に）

- **パッケージに `Live2D.dll` を入れていない。** Live2D の SDK の許諾では、他の人が作品を作るための道具（拡張性アプリケーション）として配るには
  Live2D 社との別の契約が要る場合がある。どう配るかは L2D4 で決める。今は SDK を置いて `Live2D/Live2D/Live2D.vcxproj` をビルドした人だけが使える
- エディターの Inspector（モーション / 表情のボタン、パラメーター）、プレビュー、HitArea のクリック、見本のシーン、`--editor-test` の節は L2D3
- エンジンの描画先を読み戻して画素を比べるテストは無い（同じ描く関数を `Live2DDllTest` で L2D1 と画素で比べ、エンジンの中は目で確かめた）
- 口の動き（`SetLipSync`）は値を入れる口だけ。音から口を動かすのは無い
- 板のモデルはカメラの深度で他の物に隠れるが、影は落とさない

---

## 3. アップグレードの手順

1. ランチャーで版 7.9.0.0 を選んでプロジェクトを開く（7.8.0.0 以前のエディターも Package に残してある）
2. 何もしなくてよい。Live2D を使う時は、Cubism SDK for Native をリポジトリ直下に置いて `Live2D/Live2D/Live2D.vcxproj` をビルドし、C# をビルドし直す
3. ゲームのコードに `Live2DModel` などと同じ名前の型があれば、名前を変えるか名前空間を付ける

確かめるスクリプト（PowerShell。プロジェクトのフォルダで動かす）: 足した型の名前とぶつかる自分の型と、Live2D のモデルの数を出す

```powershell
param([string]$Project = (Get-Location).Path)
# v7.9.0.0 の確認 : 足した型の名前とぶつかる自分の型 / Live2D のモデル / 使っている UI のテクスチャの番号
$names = 'Live2DModel','Live2DDisplay','Live2DInstance','Live2DMotionPriority','Live2DParameter','Live2DStats','ULive2DImage','Live2DSystem'
$hits = 0
Get-ChildItem -Path $Project -Recurse -Include *.cs -File -ErrorAction SilentlyContinue |
  Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } | ForEach-Object {
    $text = [System.IO.File]::ReadAllText($_.FullName)
    foreach ($n in $names) {
      if ($text -match "(class|struct|enum|record|interface)\s+$n\b") { "NAME CLASH : $n in $($_.FullName)"; $hits++ }
    }
  }
$models = @(Get-ChildItem -Path (Join-Path $Project 'Assets') -Recurse -Filter *.model3.json -File -ErrorAction SilentlyContinue)
"Live2D models in Assets : $($models.Count)"
if ($hits -eq 0) { 'OK : no type name clashes with v7.9.0.0 (upgrade as is)' } else { "CHECK : $hits clash(es). Rename your type or qualify it with its namespace" }
```

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.9.0.0 と履歴
- `RHI/Source/Public/rhiTypes.h` : `DrawExternal`、`ExternalDrawContext` / `ExternalDrawCallback`、`UI_TEXTURE_PREMULTIPLIED`
- `RHI/Source/Public/rhi.h` / `RHI/Source/RenderHardwareInterface.h` / `.cpp` : `RegisterExternalDraw` / `UnregisterExternalDraw` / `GetExternalDrawCount`
- `RHI/Source/DirectX12/RHIObject/CommandContext.h` / `.cpp` : 外の描画（呼ぶ / 状態を付け直す / 描画先を戻す）、フレームの番号、UI の乗算済みの印
- `RHI/Source/Shader/ui.shader` : 乗算済みの絵を戻してから色を掛ける
- `Renderer/Source/rendererDll.cpp` : `Renderer_RegisterExternalDraw` / `Renderer_UnregisterExternalDraw` / `Renderer_GetExternalDrawCount`
- `CSharp_console/GameEngine.Runtime/Engine.cs` : Live2DSystem、Profiler の値、描く順、終わる順
- `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` : 上の 3 つ
- `CSharp_console/GameEngine.Runtime/Rendering/RenderCommandBuffer.cs` : `DrawExternal`
- `CSharp_console/GameEngine.Runtime/UI/UIDrawList.cs` / `UIResources.cs` : `TexturePremultiplied` / `PremultipliedFlag`
- `CSharp_console/GameEngine_console/Program.cs` : `--scene live2d`
- `CSharp_console/NativeEngine.targets` : `Live2D.dll` があれば写す
- `Live2D/CubismFramework/Rendering/D3D12/CubismRenderTarget_D3D12.cpp` / `.hpp` / `CubismRenderer_D3D12.cpp` : 描画先に消す色
- `Live2D/Tests/D3D12/main_d3d12.cpp` : 警告を捨てない、描画先に消す色
- `Live2D/Tests/run_tests.py` : `Live2DDllTest` も流して比べる
- `GameEngine.sln` : `Live2D` / `Live2DDllTest`（ActiveCfg だけ。SDK が無くてもソリューションのビルドが通る）
- `Tools/make_package.py` : `Live2D.dll` を入れない
- `Docs/Reference/make_reference.py` / `template.html` / `index.html` : Live2D のモジュール、節「Live2D のモデル (v7.9)」、DLL の表
- `Docs/Manual/template.html` / `index.html` : コンポーネント `Live2DModel` の節、版 7.9.0.0

### 足したファイル（リポジトリ）

- `Live2D/Live2D/Live2D.vcxproj`、`Live2D/Live2D/Source/live2d.h` / `live2dDll.cpp` / `Live2DUserModel.hpp` / `.cpp` / `Live2DFiles.hpp` / `.cpp`
- `Live2D/Tests/DllTest/Live2DDllTest.vcxproj` / `main_dll.cpp`
- `CSharp_console/GameEngine.Runtime/Native/Live2DNativeMethods.cs`
- `CSharp_console/GameEngine.Runtime/Rendering/Live2DInstance.cs`
- `CSharp_console/GameEngine.Runtime/Components/Live2DModel.cs`
- `CSharp_console/GameEngine.Runtime/Systems/Live2DSystem.cs`
- `CSharp_console/GameEngine.Runtime/UI/Live2DImage.cs`
- `CSharp_console/GameEngine_console/Samples/Live2DSamples.cs`
- `.claud/rereasenote/rereasenote_v7.9.0.0.md`（これ）
- `.claud/log/v7.9.0.0_live2d_l2d2_2026-12-20.txt`

### L2D1（develop `4c18d67`、版は上げていない）で足したファイル

- `Live2D/Cubism.props`、`Live2D/CubismFramework/`（D3D12 のレンダラー `Rendering/D3D12/*`）、`Live2D/Tests/`（`Common` / `D3D11Reference` / `D3D12` / `compare.py` / `run_tests.py`）、
  `GameEngine.sln` の 3 つ、`.claud/log/L2D1_cubism_d3d12_2026-12-20.txt`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.9.0.0/`（足した。前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- `run_tests.py`（Debug / Release）: D3D11 版と D3D12 版の 16 場面が画素で同じ。`Live2DDllTest` の 2 場面も D3D12 版と画素で同じ。デバッグレイヤーのエラー / 警告 0
- エンジン（Debug、デバッグレイヤー付き）: `--scene live2d`（1 体 + UI / 4 体）で絵が正しく、エラー / 警告 0。モーションのキーで動く
- 全体の `--editor-test`（Release）: 1561 / 4。sprites「a ray hits the sprite quad」は前の版から（v7.5〜v7.8 でも同じ）。
  残りの 3 つは help（マニュアルに `Live2DModel` の節が無い / 版が古い）で、節を足して作り直した後、`--editor-test-section help` で 18 / 0
