# Tsumugi Engine v7.7.0.0 リリースノート

- 前の版 : v7.6.0.0（develop `78edf4f`）
- この版 : v7.7.0.0（ブランチ `feature/shadow-lod-st3`）
- 日付 : 2026-12-17
- **影の LOD（ST3）** : 遠いカスケードと点光源 / スポットライトの影を、カメラより粗い LOD の形で描く。遠い段では小さすぎる物を影に描かない。
  地形のように自分に影を落とす大きな物は、FBX ごとに切れる。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v7.6.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.7.0.0 で開けます。** ファイルの形は変わっていません（足しただけ）。
ただし **影の描き方が 2 つ変わります**（下の 2-3）。気になる時は Project Settings で前と同じにできます。

| 確認する物 | 影響 |
|---|---|
| シーン | 変わらない |
| FBX の `.meta` | 影の LOD を切った時だけ `"lod"` に `"shadowLod": false` が増える（v7.6 のエディターは読まずに残す） |
| ProjectSettings.json | `Rendering.Shadows` に `LodOffset`（既定 1）/ `LodFromCascade`（既定 1）/ `MinCasterTexels`（既定 2）が増える。無ければ既定 |
| ゲームのコード | 型の名前は増えていない。`ShadowSettings`（Graphics.Shadows）にプロパティが 3 つ増えた |
| Package | `Package/Editor/TsumugiEngine_v7.7.0.0/`（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-17）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい（`_LODn` の FBX が無いので影の LOD は効かない。小さな物を省くのだけ効く） |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい（同上） |
| `CSharp_console/Project` | そのまま（同上） |
| `Package/Project/SampleProject` | そのまま（同上。`sampleStage` はまだ LOD の無い FBX。LOD 付きに差し替える時は、地形なので **Coarser LOD for shadows を外す**） |

---

## 2. 確認が必要な所

### 2-1. 決まり

- 影の LOD = カメラの LOD + `LodOffset`（一番粗い LOD まで）。LOD の無いモデル / 曲げるモデル / 自分のシェーダー（SH2）の物 / プレビューの窓は使わない
- 粗い形を使う視点 : カスケード `LodFromCascade` 以降と、点光源 / スポットライトの影。それより近い段はカメラと同じ形
- 小さな物を省く : `LodFromCascade` 以降のカスケードで、包み球の直径 < `MinCasterTexels` × その段の 1 テクセルの長さ。LOD の無い物にも効く。点光源 / スポットは省かない
- GPU カリングの時だけ効く。Frame Debugger の間 / GPU カリングを切った時は、影もカメラと同じ形（影だけの形を描画リストから捨てる）
- Union Culling（全カスケードを 1 回でカリング）でも、影の LOD か小さな物を省く設定がある時は、`LodFromCascade` 以降の段は段ごとにカリングする
- FBX ごとに切る : Project で FBX を選び、Inspector の LOD の欄の **Coarser LOD for shadows** を外す（`.meta` の `"lod"` に `"shadowLod": false`）。
  **地形など自分に影を落とす大きな物は切ること** : 粗い面が細かい面より上に出た所に、自分の影のしみ（角ばった暗い所）が出る（ステージで確かめた）

### 2-2. 足した型 / メンバー

- `ShadowSettings`（Graphics.Shadows）: `LodOffset` / `LodFromCascade` / `MinCasterTexels`
- `ShadowValues`（Project Settings > Rendering > Shadows）: 同じ 3 つ
- `ModelLods.ShadowLevel(cameraLevel, lodLevels, offset)` / `ModelLods.ReadShadowLodMeta` / `WriteMeta` に `shadowLod`（省略できる）
- `ModelLodInfo.ShadowLod`、`AssetManager.GetShadowLod(path)` / `SetShadowLod(path, enabled)`
- C++（Renderer.dll）: `Renderer_SetShadowLodOffset` / `Renderer_SetModelShadowLod`。`RHI::DrawItem.ShadowMode`（`DrawShadowMode`）、
  `RHI::ShadowSettings` の `MinCasterTexels` / `LodFromCascade`（以前の Padding）、`FrameStats` の影の数
- Profiler の値 : `Shadow triangles`（影で描いた三角形。全カスケードを 1 回でカリングした時は描いた段の数を掛ける）/ `Shadow small casters culled` / `Shadow cull views`
- エディター : MeshRenderer の Inspector の **Shadow LOD** の行、FBX の Inspector の **Coarser LOD for shadows**、View > LOD の右下に影の三角形の数と Shadow Lod Offset
- テスト : `--editor-test-section shadowlod`（全体にも入る）。`lod-bench` に影の LOD の比較と、`SHADOW_LOD_VIEW=<offset>` で地面の視点を 30 秒止める見る用

### 2-3. 動きが変わった所

| 変わった所 | 以前 | 今 | 前と同じにするには |
|---|---|---|---|
| 小さな物の影 | 全部の段に描いた | カスケード 1 以降で 2 テクセルより小さい物は描かない（遠くの小石の影が消える） | Min Caster Texels = 0 |
| Union Culling の時のカリング | 全部の段で 1 回 | カスケード 1 以降は段ごと（物が 2 万個で 0.05〜0.1 ms 増える見込み。v1.5 S2 の測定） | Min Caster Texels = 0 かつ Lod Offset = 0 |
| LOD のある物の遠い影 | カメラと同じ形 | 1 段粗い形 | Lod Offset = 0、または FBX ごとに切る |
| `--editor-test-section` の lod テスト | — | 影の LOD を 0 にして描画の項目の数を比べる | — |

### 2-4. 速さ（Release、RTX 2070、1280x720 のエディター）

| 場面 | 影の三角形 | GPU シーン |
|---|---|---|
| 岩 216 個（shadowlod。カメラの LOD は細かめ）影の LOD 無し → 有り | 116,064 → 54,816 | 0.425〜0.452 → 0.396 ms |
| ステージ（LOD 付き 24 ブロック）地面の中 : 自動の LOD → + 影の LOD | 1,208,139 → 561,824 | 0.784 → 0.655 ms |
| ステージ 端から | 715,233 → 300,036 | 0.506 → 0.479 ms |
| ステージ 全体を遠くから（影の距離 60 m の外） | 0 → 0 | 0.313 → 0.327 ms（揺れの中） |

  1 回ずつ測った値。ステージの数字は地形にも影の LOD を使った時なので、しみが出る（本当は切る）。地形を切ると、地形の分は減らない

### 2-5. できていない所（正直に）

- 粗い形と細かい形の差でできる自分の影のしみは、消していない（FBX ごとに切って避ける）。光から遠ざけてずらす方法は使っていない
- 影の絵の違いを画素で比べる自動テストは無い（エディターの画面を撮って目で確かめた）
- 自分のシェーダー（SH2）の物の影は、影の LOD も小さな物を省くのも使わない（今までどおり）
- 影の LOD の段の差は全体で 1 つ（モデルごとに段の差は変えられない。使う / 使わないだけ）

---

## 3. アップグレードの手順

1. ランチャーで版 7.7.0.0 を選んでプロジェクトを開く（7.6.0.0 以前のエディターも Package に残してある）
2. 遠くの小さな物の影が消えて困る時は、Project Settings > Rendering > Shadows > **Min Caster Texels** を 0 にする
3. LOD 付きの地形の FBX があれば、Project で選んで Inspector の **Coarser LOD for shadows** を外す

確かめるスクリプト（PowerShell。プロジェクトのフォルダで動かす）: LOD の付いた FBX（影の LOD が効く物）を並べる

```powershell
Get-ChildItem -Recurse -Filter *.fbx | Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } |
  Where-Object { [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($_.FullName)) -match '(?i)_LOD[1-7]\b' } |
  ForEach-Object { $meta = "$($_.FullName).meta"; $off = (Test-Path $meta) -and ((Get-Content $meta -Raw) -match '"shadowLod"\s*:\s*false');
                   "LOD FBX : $($_.FullName)  (shadow LOD : $(if ($off) { 'off' } else { 'on' }))" }
```

何も出なければ、影の LOD は効かない（小さな物を省くのだけ効く）。地形の FBX が `on` で出たら、手順 3 で切る。

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.7.0.0 と履歴
- `RHI/Source/Public/rhiTypes.h` : `DrawItem.ShadowMode` / `DrawShadowMode`、`ShadowSettings.MinCasterTexels` / `LodFromCascade`
- `RHI/Source/Shader/gpuCulling.shader` : 影の LOD の印、小さな物を省く、影の三角形 / 省いた数を数える
- `RHI/Source/DirectX12/RHIObject/CommandContext.h` / `.cpp` : 影だけの形の扱い（まとまり / 捨てる / アウトラインの印に入れない）、影の視点のカリングの設定、統計の読み戻し
- `RHI/Source/DirectX12/RHIObject/Buffer.h` / `.cpp` : `GetShadowLodCull`（遠い段の段ごとのカリング / 1 テクセルの長さ）
- `RHI/Source/DirectX12/RHIObject/Pipeline.h` : カリングの定数の数
- `RHI/Source/Profiler/frameStats.h` / `RHI/Source/RenderHardwareInterface.cpp` : 影の数と Profiler の値
- `Renderer/Source/sceneRenderer.h` / `.cpp` / `rendererDll.cpp` : 影だけの形を描画リストに入れる、`SetShadowLodOffset` / `SetModelShadowLod`
- `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` : 上の 2 つ、`ShadowSettings` の 2 つ
- `CSharp_console/GameEngine.Runtime/Rendering/ShadowPass.cs` : 設定 3 つ、C++ へ送る
- `CSharp_console/GameEngine.Runtime/Components/RenderSettings.cs` / `Systems/RenderSettingsSystem.cs` : Project Settings の 3 つ
- `CSharp_console/GameEngine.Runtime/Assets/ModelLod.cs` / `Model.cs` : `ShadowLevel`、`.meta` の `shadowLod`、`GetShadowLod` / `SetShadowLod`
- `CSharp_console/GameEngine.Editor/Inspector.cs` : Shadow LOD の行、Coarser LOD for shadows
- `CSharp_console/GameEngine.Editor/SceneViewModes.Lod.cs` : 影の三角形の数、Shadow Lod Offset
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 shadowlod（全体にも入る）
- `CSharp_console/GameEngine.Editor/EditorTest.MeshLod.cs` : 影の LOD を 0 にして項目の数を比べる
- `CSharp_console/GameEngine.Editor/EditorTest.MeshLodBench.cs` : 影の LOD の比較、`SHADOW_LOD_VIEW`
- `Docs/Manual/template.html` : 節「影の LOD (v7.7)」
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Editor/EditorTest.ShadowLod.cs`
- `.claud/rereasenote/rereasenote_v7.7.0.0.md`（これ）
- `.claud/log/v7.7.0.0_shadow_lod_st3_2026-12-17.txt`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.7.0.0/`（足した。前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- shadowlod 19 / 0（Lod Offset 1 で影の三角形が減る / カメラの三角形は同じ / 影だけの形が描画リストに入る / Union Culling でも遠い段は段ごと /
  FBX ごとに切る・読み直しても残る・戻すと消える / ShadowLevel / 一番粗い LOD なら影だけの形は無い / Lod From Cascade 0 / Union Culling 無しでも /
  小さな物を省く・0 では省かない / GPU カリングを切ると影だけの形を描かない）
- 全体の `--editor-test`（Release）: 1542 / 1。落ちた sprites「a ray hits the sprite quad」は前の版から（v7.5 / v7.6 でも同じ）
