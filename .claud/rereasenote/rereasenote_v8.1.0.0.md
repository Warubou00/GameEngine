# Tsumugi Engine v8.1.0.0 リリースノート

- 前の版 : v8.0.0.0（develop `0a74a58`）
- この版 : v8.1.0.0（ブランチ `feature/stage-import-st6`）
- 日付 : 2026-12-22
- **ステージとして取り込む（ST6）**
  - 大きな地形の FBX を、Blender を使わずにエンジンの中で次の 3 つに分ける :
    - 塊（チャンク）
    - 塊ごとの LOD
    - 当たり用の粗いメッシュ
  - FBX の Inspector で設定して **Apply** を押し、**Place by Nodes** で置くだけ。元の FBX は変えない。
  - 塊の境目の点を全部の LOD でそろえるので、隣の塊が別の LOD でも隙間ができない（ST4 の Blender アドオンの「帯」は要らない）

---

## 1. アップグレードできるか（結論）

**v8.0.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.1.0.0 で開けます。** ファイルの形は変わっていません。今の物の絵も変わりません。
新しい動きは、FBX の `.meta` に `"stage"` を書いた（Inspector の **Import as a stage** に印を付けた）FBX にだけ起きます。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / ProjectSettings.json | 変わらない |
| FBX / `.meta` | `"stage"` が無ければ今までどおり。`"stage"` を足した FBX だけ、`#名前_Chunk_X_Z` / `#名前_COL` がエンジンの作った形になる |
| Library | `Library/Imported/*.stage` が増える（ステージとして取り込んだ FBX だけ。消しても Apply で作り直せる） |
| ゲームのコード | 型が増えただけ（`StageImport` / `StageImportSettings` / `StageData` / `StageChunk` / `StageMesh` / `StageImportJob`、`AssetManager` のメンバー） |
| 書き出したゲーム | ステージとして取り込んだ FBX があれば、`Library/Imported` の結果も入る |
| Package | `Package/Editor/TsumugiEngine_v8.1.0.0/` を足した（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-22、下のスクリプト）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | そのまま上げてよい（`.mod.fbx` 0、`"stage"` 0） |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | そのまま上げてよい（`.mod.fbx` 0、`"stage"` 0） |
| `CSharp_console/Project` | そのまま（`.mod.fbx` 5、`"stage"` 0） |
| `Package/Project/SampleProject` | そのまま（`.mod.fbx` 12、`"stage"` 0。sampleStage は ST4 の Blender 版の FBX のまま） |

---

## 2. 確認が必要な所

### 2-1. 使い方

1. Project で FBX（`.mod.fbx`）を選び、Inspector の **Stage Import** の **Import as a stage** に印を付ける。
2. 次の値を決める（`.meta` の `"stage"` に保存）:
   - **Chunks (X, Z)** : 塊の数
   - **LOD0 (of the FBX)** : LOD0 の割合。印を付けた時、50 万三角形くらいになる値が入る
   - **LOD count** / **LODn** : LOD1 から先の数と割合（1 つ前の LOD に対して。既定 0.25 / 0.08）
   - **Collision (of LOD0)** : 当たり用の割合（0 で作らない）
3. **Apply** を押す。別のスレッドで処理し、`Library/Imported/<ハッシュ>.stage` に書く。
   - 進み具合と Cancel が出る。
   - 置いてある塊は、終わった時に作り直す
4. FBX を右クリック > **Place by Nodes** で置く。次の物ができる :
   - `名前_Chunk_X_Z` : 塊ごとの物。位置は塊の中心
   - `名前_COL` : Collider Mesh + Static
5. 地形なので、FBX の LOD の欄の **Coarser LOD for shadows** を外す（v7.7 の影の LOD）

`.meta` の例 :

```json
"stage": { "grid": [4, 6], "detail": 0.13, "lods": [0.25, 0.08], "collision": 0.1 }
```

### 2-2. 面の減らし方（中身）

- C# の自作。二次誤差（QEM）で辺をつぶす。残る点は元の位置のまま。
- 法線 / UV / 色は元の頂点のまま使う。
- UV の継ぎ目は、継ぎ目に沿った時だけつぶす。
- 守る線 :
  - 塊の境目
  - 縁（穴や島の外周）
  - 材質の境目
  - これらの上の点は、線に沿ってだけつぶす。
  - 線の点は、線からのずれが小さい順に間引く（全体で決めるので、隣の塊と同じ点が残る）
- **塊の境目の点は全部の LOD で同じ**（一番粗い LOD に合わせて間引いた点）。
  - そのため LOD0 の境目は、一番粗い LOD と同じ細かさ。
  - 見本の地形では、LOD0 の中の辺の長さと同じくらいで、目では分からない。
- 境目の線の上で UV の継ぎ目が交わる点は動かさない（動かすと UV が崩れて縞もようになった。直した）
- 1 つの点に三角形を集めすぎないようにしている（24 まで）。平らな所では、短い辺からつぶす。
- 当たり用 : LOD0 の塊をつないで減らす（縁の形を残す誤差を足す）。法線は面から作り、UV は無い
- 同じ FBX と同じ設定なら、同じ結果になる（キャッシュのバイトも同じ。処理の時間だけ違う）

### 2-3. 見本の地形（Meshy 315 万三角形、4 x 6、LOD0 0.13、LOD 0.25 / 0.08、当たり用 0.1）

- 処理 : 12.1 秒。FBX を読む所を足して 16 秒。キャッシュは 25 MB。
- 三角形 :
  - LOD0 404,930 / LOD1 101,220 / LOD2 12,282
  - 当たり用 40,492
- 境目でつぶせなかった点 : 0。
- 隙間 : LOD0 と LOD2 を混ぜても、開いた辺は 0。
- 形の確かめを飛ばしてつぶした点（裏返りなど）: 603
- 速さ（lod-bench。地面の中 / 端から / 遠くから。塊のカリングあり、自動の LOD）:

| | 地面の中 | 端から | 遠くから |
|---|---|---|---|
| ST6（エンジンで取り込み） | 0.766 ms | 0.481 ms | 0.337 ms |
| ST4（Blender アドオンで作った FBX、v7.8 の計測） | 0.69〜0.77 ms | 0.49〜0.51 ms | 0.35 ms |

- 見た目 : 同じ視点で ST4 の FBX と並べ、同じに見えることを画面で確かめた（地面の中 / 端から）

### 2-4. 足した型 / メンバー

- `StageImportSettings`（GridX / GridZ / Detail / Lods / Collision / Clamp / Key / ToJson）
- `StageImport` :
  - 名前 : BaseName / ChunkName / CollisionName
  - `.meta` : ReadMeta / WriteMeta
  - キャッシュ : CacheName / Save / Load
  - 処理 : ToModelData / Process / Version
- `StageData` / `StageChunk` / `StageMesh`
- `StageImportJob`（Progress / Message / IsDone / Error / Result / RequestCancel）
- `AssetManager` : GetStageImport / SetStageImport / IsStageImportReady / GetStage / BeginStageImport / FinishStageImport
- `FbxModelImporter.ReadMaterials`、`FbxAsset.TriangleCount`
- エディター :
  - Inspector の **Stage Import**
  - Build Game が `Library/Imported` を写す
- テスト :
  - `--editor-test --editor-test-section stageimport`（全体のテストにも入る）
  - `lod-bench` の環境変数 `LOD_BENCH_STAGE`（例 `4x6,0.13,0.25,0.08,0.1`）/ `LOD_BENCH_SCALE`（置いた物の大きさ）

### 2-5. 動きが変わった所

| 変わった所 | 以前 | 今 | 前と同じにするには |
|---|---|---|---|
| `"stage"` のある FBX の `#名前_Chunk_X_Z` / `#名前_COL` | FBX のノード | エンジンが作った塊 / 当たり用（FBX に同じ名前のノードがあってもこちら） | `"stage"` を消す（印を外す） |
| `"stage"` のある FBX の Place by Nodes | FBX のノードごと | 塊ごと + `名前_COL` | 同上 |
| FBX の Inspector の LOD の欄 | `_LOD` のノードがある時だけ | `"stage"` のある時は、塊の LOD の切り替えの値も出す | — |

### 2-6. できていない所（正直に）

- 塊は格子で分けるだけ（高さや形では分けない）。崖が塊の境目にかかると、境目の点が多くなる
- 処理は Apply を押した時だけ。設定を変えて Apply せずに読むと、読む時にその場で処理する（見本の地形で十数秒止まる）
- 法線は元の頂点のまま（LOD2 のように大きく減らすと、少し陰が違って見えることがある）
- 当たり用は 1 つのメッシュ（塊に分けない）
- v7.8 から残っている「読み込んだ直後だけ、影の LOD の計測が 2〜3 ms になる」件はそのまま（ST6 とは別）

---

## 3. アップグレードの手順

1. ランチャーで版 8.1.0.0 を選んでプロジェクトを開く（8.0.0.0 以前のエディターも Package に残してある）
2. 何もしなくてよい（`"stage"` を書かない限り、今までと同じ）
3. 大きな地形を使う時は、2-1 の手順で取り込む。ST4 の Blender アドオンで作った FBX は、今までどおり使える（`"stage"` を付けない）

### 確かめるスクリプト

PowerShell で、プロジェクトのフォルダで動かす。次の 3 つを出す :
- `.mod.fbx` の数
- `"stage"` のある `.meta`
- 処理した結果が要る FBX

```powershell
param([string]$Project = (Get-Location).Path)
# v8.1.0.0 の確認 : ステージとして取り込む設定 ("stage") のある FBX (無ければ何も変わらない)
$assets = Join-Path $Project 'Assets'
$fbx = @(Get-ChildItem -Path $assets -Recurse -Filter *.mod.fbx -File -ErrorAction SilentlyContinue)
$stage = @(Get-ChildItem -Path $assets -Recurse -Filter *.mod.fbx.meta -File -ErrorAction SilentlyContinue | Where-Object { (Get-Content $_.FullName -Raw) -match '"stage"' })
".mod.fbx : $($fbx.Count)"
".meta with stage : $($stage.Count)"
foreach ($m in $stage) { "  stage : $($m.FullName) (open it in the Inspector and press Apply once)" }
$cache = Join-Path $Project 'Library\Imported'
if (Test-Path $cache) { "Library/Imported : $(@(Get-ChildItem $cache -Filter *.stage).Count) files" }
if ($stage.Count -eq 0) { 'OK : no stage imports (upgrade as is)' } else { 'OK : upgrade as is (stage imports are processed on Apply or on the first load)' }
```

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 8.1.0.0 と履歴
- `CSharp_console/GameEngine.Runtime/Assets/Model.cs` :
  - `#ノード` がステージの塊 / 当たり用なら、キャッシュの形で作る
  - LOD を付ける所を `setLods` に分けた
- `CSharp_console/GameEngine.Runtime/Assets/ModelNodes.cs` : ステージの塊 + `名前_COL` を置く / 名前の一覧
- `CSharp_console/GameEngine.Runtime/Assets/Fbx/FbxModelImporter.cs` : `ReadMaterials`（名前でマテリアルを読む）
- `CSharp_console/GameEngine.Runtime/Assets/Fbx/FbxAsset.cs` : `TriangleCount`
- `CSharp_console/GameEngine.Editor/Inspector.cs` : Stage Import の欄、LOD の欄が塊の LOD も出す
- `CSharp_console/GameEngine.Editor/EditorApp.cs` : 処理の終わりを毎フレーム受け取る
- `CSharp_console/GameEngine.Editor/GameBuilder.cs` : `Library/Imported` の結果を写す
- `CSharp_console/GameEngine.Editor/Fbx/FbxSamples.cs` : `StageHill`（確認用の起伏、材質 2 つ）
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 `stageimport`、全体のテストに入れた
- `CSharp_console/GameEngine.Editor/EditorTest.MeshLodBench.cs` : `LOD_BENCH_STAGE` / `LOD_BENCH_SCALE`
- `Docs/Manual/template.html` / `index.html` : 「ステージとして取り込む (v8.1)」
- `Docs/Reference/index.html` : 作り直し

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Runtime/Assets/StageImport.cs`
- `CSharp_console/GameEngine.Runtime/Assets/MeshSimplifier.cs`
- `CSharp_console/GameEngine.Runtime/Assets/AssetManager.Stage.cs`
- `CSharp_console/GameEngine.Editor/EditorTest.StageImport.cs`
- `.claud/rereasenote/rereasenote_v8.1.0.0.md`（これ）
- `.claud/log/v8.1.0.0_stage_import_st6_2026-12-22.txt`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v8.1.0.0/` を足した（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- `--editor-test --editor-test-section stageimport`（Release）: 24 / 0
  - 塊 8 つ、LOD 3 つ。
  - 3^8 = 6561 通りの LOD の組み合わせで隙間 0。
  - 材質の境目はまっすぐ。
  - 起伏からのずれ : LOD0 3.7 cm / LOD2 13.6 cm / 当たり用 5.8 cm。
  - 同じキャッシュ、置いた塊の作り直し
- 全体の `--editor-test`（Release）: 1605 / 1。落ちた 1 つは sprites「a ray hits the sprite quad」で、前の版から（v7.5〜v8.0 でも同じ）
- `lod-bench`（見本の地形、エンジンで取り込み）: 2-3 の値。画面で見た目を確かめた
