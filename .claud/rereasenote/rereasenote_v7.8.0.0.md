# Tsumugi Engine v7.8.0.0 リリースノート

- 前の版 : v7.7.0.0（develop `2d6733c`）。その後に Blender アドオン 1.6.0（ST4、develop `9402afc`。エンジンの版は上げていない）
- この版 : v7.8.0.0（ブランチ `feature/meshlet-st5`）
- 日付 : 2026-12-19
- **塊のカリング（ST5、メッシュレット）** : 大きなモデルを読む時に三角形を小さな塊に分け、GPU カリングが塊ごとに
  画面の外 / 隠れた所 / カメラに背を向けた所を省く。影はカスケードごとに、その段に写る塊だけを描く。外のライブラリは使っていない
- **Blender アドオン 1.6.0 ステージの道具（ST4）** もこの版のパッケージから入る（下の 2-6）

---

## 1. アップグレードできるか（結論）

**v7.7.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.8.0.0 で開けます。** ファイルの形は変わっていません（足しただけ）。
絵は変わりません（塊を省くのは見えない所だけ）。大きなモデルを初めて読む時だけ、塊を作る時間（見本の地形で 3〜5 秒）がかかり、
結果は `Library/Clusters` に残ります。

| 確認する物 | 影響 |
|---|---|
| シーン | 変わらない |
| FBX / `.meta` | 変わらない |
| ProjectSettings.json | `Rendering` に `ClusterCulling`（既定 true）が増える。無ければ既定 |
| Library | `Library/Clusters/<形のハッシュ>.clusters` が増える（消しても次に読む時に作り直す。Library ごと消してよい） |
| ゲームのコード | 型が 2 つ増えた（`MeshCluster` / `MeshClusters`）。`GraphicsSettings` にプロパティが増えた。`ScenePass.Clusters` が増えた |
| Package | `Package/Editor/TsumugiEngine_v7.8.0.0/`（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-19）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい（2000 三角形を超えるモデルがあれば、初めて開く時に塊を作る） |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい（同上） |
| `CSharp_console/Project` | そのまま（同上） |
| `Package/Project/SampleProject` | そのまま。`sampleStage` の地形（24 ブロック、55 万三角形）で一番効く |

---

## 2. 確認が必要な所

### 2-1. 決まり

- 塊にするモデル : 三角形が 2000 個以上、ボーンで曲げない物。その中の 256 三角形以上のサブメッシュ。半透明のマテリアルのサブメッシュは分けない
- 塊 : 三角形 124 個まで。辺でつながった、近くて向きの似た三角形を集める（重心の Morton 順で始め、つながりが切れた所は近くの島で埋める）。
  包み球と、面の向きの円錐（平均の向き + 広がり）を持つ。サブメッシュの中の三角形の並びを塊の順に並べ替えるだけで、形と数は変わらない
- 保存 : `Library/Clusters/<頂点 + インデックス + サブメッシュの範囲 + 版 の SHA-256>.clusters`。同じ形なら読むだけ
- カメラ : 錐台 / Hi-Z（2 段のオクルージョン）/ 背向き（片面の不透明の物、拡大が均一で鏡でない時だけ）
- 影 : 塊のある物がある時は、全カスケードを 1 回でカリングする設定（Union Culling）を使わず、段ごとにカリングする。小さな物を省く（Min Caster Texels）のは塊には使わない
- 描画 : 塊ごとに描画の引数を作り、GPU で続いた塊（同じ物、続いたインデックス）を 64 個の組の中でつなげる
- GPU カリングの時だけ効く。Frame Debugger の間 / GPU カリングを切った時は、塊に分けない
- Project Settings > Rendering > **Cluster Culling** で切れる（毎フレーム `Graphics.ClusterCulling` に送る）

### 2-2. 足した型 / メンバー

- `MeshCluster`（塊 1 つ : `FirstTriangle` / `TriangleCount` / 包み球 / 円錐 / `IsBackFacing(eye)`）
- `MeshClusters` : `Build(positions, indices, maxTriangles)`、`MaxTriangles` / `MinModelTriangles` / `MinSubMeshTriangles`、`FrustumPlanes` / `SphereInFrustum`
- `GraphicsSettings.ClusterCulling` / `ClusterView` / `GetShadowCascadePlanes(Span<Vector4>)`（今のカスケードの錐台。確かめる用）
- `RenderingProjectValues.ClusterCulling`
- `ScenePass.Clusters`（塊ごとの色。エディターの View > Clusters）
- C++（Renderer.dll）: `Renderer_SetModelClusters` / `Renderer_SetClusterCulling` / `Renderer_SetClusterView` / `Renderer_GetShadowCascadePlanes`。
  `RHI::MeshClusterDesc`、`IRHI::SetIndexClusters` / `SetClusterCullingEnabled` / `SetClusterViewEnabled` / `GetShadowCascadePlanes`、`FrameStats` の数
- Profiler の値 : `Camera triangles drawn`（カリングの後にカメラで描いた三角形）/ `Camera draws` / `Cluster draws` / `Cluster triangles`
- エディター : シーンビューの **View > Clusters**（塊ごとの色 + 右下に数。Cluster Culling の切り替え）
- テスト : `--editor-test-section cluster`（全体にも入る）。`lod-bench` に塊の有る / 無しの比較、CPU の時間、
  `CLUSTER_VIEW=0/1` / `LOD_BENCH_VIEW_MODE=Clusters` / `LOD_BENCH_HOLD_VIEW` / `LOD_BENCH_HOLD_ONLY=1` / `LOD_BENCH_PASSES=1`

### 2-3. 動きが変わった所

| 変わった所 | 以前 | 今 | 前と同じにするには |
|---|---|---|---|
| 大きなモデルの三角形の並び | ファイルの順 | サブメッシュの中で塊の順（形は同じ） | — |
| 大きなモデルを初めて読む時 | — | 塊を作る（55 万三角形で 3〜5 秒。2 回目からは Library から読む） | Cluster Culling を切っても作る（切り替えをすぐ効かせるため） |
| 塊のある物がある時の影のカリング | Union Culling なら 1 回 | 段ごと | Cluster Culling を切る |
| GPU カリングの読み戻し | — | カメラで描いた三角形 / 描画の数も読む | — |

### 2-4. 速さ（Release、RTX 2070、1280x720 のエディター。ステージ = LOD 付き 24 ブロック、自動の LOD）

| 視点 | 塊 | カメラで描いた三角形（描画の数） | 影の三角形 | GPU シーン |
|---|---|---|---|---|
| 地面の中 | 無し | 358,855（19） | 1,272,261 | 0.80〜0.92 ms |
| 地面の中 | 有り | 163,874（531） | 376,390 | 0.69〜0.77 ms |
| 地面の中 | 有り + 影の LOD | 163,874（533） | 119,056 | 0.66 ms（読んだ直後は 2.6〜3.7 ms になることがある。下の 2-5） |
| 端から | 無し | 280,893（24） | 764,430 | 0.57〜0.67 ms |
| 端から | 有り | 255,530（626） | 171,553 | 0.49〜0.51 ms |
| 全体を遠くから | 無し | 119,695（24） | 0 | 0.33 ms |
| 全体を遠くから | 有り | 110,989（299） | 0 | 0.35 ms |

  CPU のフレームの時間（約 1.7 ms）と記録の時間（約 0.1 ms）は、塊の有る / 無しで変わらない（描画の引数は毎フレーム作り直していない）。
  塊を 252 三角形までにすると描画の数は 2/3 になるが、省ける三角形が減って速さはほぼ同じだったので 124 のまま

### 2-5. できていない所（正直に）

- 遠くから全体を見る視点では省ける塊が少なく、わずかに遅い（0.33 → 0.35 ms）。その時だけ塊を使わない切り替えは無い
- ステージを読んだ直後の数秒、ある組み合わせ（塊 + 影の LOD）で GPU の時間が数倍に測れることがある（全部のパスが一様に遅い = GPU のクロックが落ちている様子）。
  同じ設定をあとで測ると 0.66 ms。原因は突き止めていない
- 曲げるモデル（スキン）は塊にしない。半透明のサブメッシュも分けない
- 塊を作るのは C#（メインスレッド）。初めて読む大きなモデルは待たされる（その後は Library から）
- 塊を省いた絵の違いを画素で比べる自動テストは無い（塊の有る / 無しでエディターの画面を撮って、同じ絵なのを目で確かめた）
- メッシュシェーダーは使っていない（今の ExecuteIndirect のまま、塊ごとに描画の引数を作る）

### 2-6. Blender アドオン 1.6.0 ステージの道具（ST4。v7.7.0.0 の後に入った）

- サイドバー > Tsumugi > **Stage** : Split into Chunks / Make LODs / Add Skirts（隣の LOD の境目の隙間を隠す帯）/ Make Collision / Check Stage / Export Stage
- エンジンの版は上げていない（アドオンだけ）。エンジン側はテストの `EditorTest.ModelNodes.cs` に、帯の付いた FBX を Place by Nodes で置く確認を足した
- マニュアルの「大きな地形を整える (Blender アドオン 1.6.0)」

---

## 3. アップグレードの手順

1. ランチャーで版 7.8.0.0 を選んでプロジェクトを開く（7.7.0.0 以前のエディターも Package に残してある）
2. 大きなモデルのあるシーンを初めて開く時は、塊を作る分だけ待つ（コンソールに `[Clusters]` と時間が出る）
3. Library をバージョン管理に入れていなければ、何もしなくてよい（`Library/Clusters` は作り直せる）

確かめるスクリプト（PowerShell。プロジェクトのフォルダで動かす）: 塊ができた形の数と大きさを出す

```powershell
$folder = Join-Path (Get-Location) 'Library\Clusters'
if (Test-Path $folder) {
  Get-ChildItem $folder -Filter *.clusters | ForEach-Object {
    $r = [System.IO.BinaryReader]::new([System.IO.File]::OpenRead($_.FullName))
    try { $magic = $r.ReadUInt32(); $indices = $r.ReadInt32(); $clusters = $r.ReadInt32()
          "{0} : {1:N0} triangles, {2:N0} clusters ({3:N1} each)" -f $_.Name.Substring(0, 12), ($indices / 3), $clusters, ($indices / 3 / [Math]::Max(1, $clusters)) }
    finally { $r.Dispose() } }
} else { 'No Library\Clusters yet (open the project in v7.8.0.0 first, or no model has 2000+ triangles)' }
```

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.8.0.0 と履歴
- `RHI/Source/Public/rhiTypes.h` : `MeshClusterDesc`、`ScenePass::Clusters`
- `RHI/Source/Public/rhi.h` / `RHI/Source/RenderHardwareInterface.h` / `.cpp` : `SetIndexClusters` / `SetClusterCullingEnabled` / `SetClusterViewEnabled` / `GetShadowCascadePlanes`、Profiler の値
- `RHI/Source/DirectX12/RHIObject/Buffer.h` / `.cpp` : インデックスの範囲ごとの塊、切り替え、カスケードの錐台を写す、塊がある時は Union Culling を使わない
- `RHI/Source/DirectX12/RHIObject/CommandContext.h` / `.cpp` : 塊ごとの描画の引数とカリングの物、目の位置 / 円錐の定数、統計（カメラで描いた三角形 / 描画の数 / 塊）
- `RHI/Source/DirectX12/RHIObject/Pipeline.h` / `.cpp` : カリングの定数の数、`VSClusters` / `PSClusters` の PSO
- `RHI/Source/Profiler/frameStats.h` : カメラ / 塊の数
- `RHI/Source/Shader/gpuCulling.shader` : 円錐の背向きの判定、塊は小さな物を省かない、続いた描画を組の中でつなげる
- `RHI/Source/Shader/hlslTemplate.shader` : `VSClusters` / `PSClusters`
- `Renderer/Source/sceneRenderer.h` / `.cpp` / `rendererDll.cpp` : `SetModelClusters` / `SetClusterCullingEnabled` / `SetClusterViewEnabled` / `GetShadowCascadePlanes`
- `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` : 上の 4 つ、`MeshClusterDesc`
- `CSharp_console/GameEngine.Runtime/Engine.cs` : `GraphicsSettings.ClusterCulling` / `ClusterView` / `GetShadowCascadePlanes`、毎フレーム設定を送る
- `CSharp_console/GameEngine.Runtime/Components/RenderSettings.cs` : `ClusterCulling`
- `CSharp_console/GameEngine.Runtime/Assets/Model.cs` : 読む時に塊を作る / Library から読む、C++ へ渡す
- `CSharp_console/GameEngine.Runtime/Rendering/RenderCommandBuffer.cs` : `ScenePass.Clusters`
- `CSharp_console/GameEngine.Editor/SceneViewModes.cs` / `EditorExtensions.cs` : View > Clusters を組み込みに足す
- `CSharp_console/GameEngine.Editor/Fbx/FbxSamples.cs` : `ClusterShapes`（テスト用の地面と円柱）
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 cluster（全体にも入る）
- `CSharp_console/GameEngine.Editor/EditorTest.MeshLodBench.cs` : 塊の有る / 無しの比較、CPU の時間、見る用の設定
- `Docs/Manual/template.html` : 節「塊のカリング (v7.8)」
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Runtime/Assets/MeshClusters.cs`
- `CSharp_console/GameEngine.Editor/SceneViewModes.Clusters.cs`
- `CSharp_console/GameEngine.Editor/EditorTest.Clusters.cs`
- `.claud/rereasenote/rereasenote_v7.8.0.0.md`（これ）
- `.claud/log/v7.8.0.0_cluster_culling_st5_2026-12-19.txt`

### ST4（アドオン 1.6.0、develop `9402afc`）で変わったファイル

- 足した : `Tools/Blender/tsumugi_fbx_io/stage_ops.py`、`Tools/Blender/tests/stage_synthetic.py`、`.claud/log/addon1.6.0_stage_tools_st4_2026-12-17.txt`
- 変えた : `Tools/Blender/tsumugi_fbx_io/__init__.py` / `blender_manifest.toml` / `lod_ops.py`、`Tools/Blender/tests/run_tests.ps1` / `FbxCheck/Program.cs`、
  `CSharp_console/GameEngine.Editor/EditorTest.ModelNodes.cs`、`Docs/Manual/template.html` / `index.html`、`Docs/Reference/index.html`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.8.0.0/`（足した。前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- cluster 17 / 0（全部の三角形を 1 回ずつ / 塊が続く / 124 個まで / 包み球 / 円錐 / 背向きの判定が正しい / 同じ形なら同じ結果 /
  Library/Clusters に保存・作り直すと同じ中身 / 切ると地面を全部描く / 入れるとカメラの後ろの塊を省く（8,192 → 3,009）/
  影の三角形が減る（24,576 → 8,355）/ GPU カリングを切ると分けない / View > Clusters で描画をつなげない・戻すとつなげる / 円柱の裏側を省く（4,220 → 2,862））
- 全体の `--editor-test`（Release）: 1564 / 1。落ちた sprites「a ray hits the sprite quad」は前の版から（v7.5〜v7.7 でも同じ）
