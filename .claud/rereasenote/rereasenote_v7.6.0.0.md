# Tsumugi Engine v7.6.0.0 リリースノート

- 前の版 : v7.5.0.0（develop `ec30f47`）
- この版 : v7.6.0.0（ブランチ `feature/mesh-lod-st2`）
- 日付 : 2026-12-17
- **メッシュの LOD（ST2）** : 遠くの物を粗い形で描いて、三角形の数を減らす。FBX のノードの名前 `Name_LOD0` / `Name_LOD1` / ... で LOD を見つけ、
  物の包み球が画面の高さに占める割合で形を差し替える。Blender アドオン Tsumugi FBX IO 1.5.0 に Mesh LOD（Make LODs / Check LODs）を足した。
  外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v7.5.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.6.0.0 で開けます。** ファイルの形は変わっていません（足しただけ）。
名前が `_LOD1`〜`_LOD7` で終わるノードの無い FBX は、今までとまったく同じに読まれます。

| 確認する物 | 影響 |
|---|---|
| シーン | 変わらない。`ForceLod` / `CurrentLod` はシーンに保存しないので、v7.5 以前のエディターでも開ける |
| FBX | ノードの名前が `xxx_LOD1`〜`xxx_LOD7` で終わる物があると、**v7.6 では LOD として扱われる**（ファイルまるごと置いた時は本体から外れ、遠くでだけ描かれる。Place by Nodes では置かれない） |
| FBX の `.meta` | 切り替えの値を変えた時だけ `"lod"` が増える（v7.5 以前のエディターは読まずに残す） |
| ProjectSettings.json | `Rendering.LodBias`（既定 1）が増える。無ければ既定 |
| ゲームのコード | `GameEngine` の名前空間に `ModelLods`（static）/ `ModelLodInfo` が増えた。同じ名前の型があるとぶつかる |
| Blender アドオン | 1.5.0（1.4.0 の .blend はそのまま使える。サイドバー Tsumugi に Mesh LOD のパネルが増えた） |
| Package | `Package/Editor/TsumugiEngine_v7.6.0.0/`（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-17）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい（`ModelLods` / `ModelLodInfo` という型は無い、`_LODn` の名前の FBX も無い） |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい（同上） |
| `CSharp_console/Project` | そのまま（同上） |
| `Package/Project/SampleProject` | そのまま（同上）。`sampleStage` のステージはまだ LOD の無い FBX（LOD 付きは書き出しただけで、差し替えていない） |

---

## 2. 確認が必要な所

### 2-1. 決まり

- FBX のノードの名前 : `Name_LOD0`（本体）/ `Name_LOD1` / `Name_LOD2` ...（0〜7、大文字 / 小文字は見ない）
- `xxx.mod.fbx#Name` / `#Name_LOD0` : `Name_LOD0` を本体にして、`Name_LOD1` から番号が続く所までが LOD。`#Name_LOD1` を直に置くとその形だけ（LOD 無し）
- `xxx.mod.fbx`（まるごと）: `_LOD1` 以降を除いた物が本体。LOD k = 各ノードの k 以下で一番細かい物（`_LOD` の無いノードはどの LOD にも入る）
- LOD の形は本体のノードと同じ置き方で描く（Blender で LOD0 と同じ位置 / 回転 / 大きさにする。アドオンの Make LODs はそうなる）
- マテリアルは名前で本体の並びに直す。本体に無いマテリアルの面は描かない / LOD に無いマテリアルの所は空
- 曲げるモデル（スキンのある部品）には LOD を使わない（メッセージを出して本体だけ）
- 切り替え : 割合 = 包み球の半径 × 投影の M22 / 距離（平行投影は 半径 × M22）。全部のカメラで一番大きい値（エディターではシーンビューのカメラ）
  - 既定 : LOD1 は 0.4 より小さい時、LOD2 は 0.15、その先は 0.4 倍ずつ
  - 細かい方へ戻るのは 1.1 倍になってから（行ったり来たり防ぎ）
  - Project Settings > Rendering > **Lod Bias**（割合に掛ける。大きいほど遠くまで細かい形）
- 影も同じ LOD で描く（影だけ粗くするのは ST3 の予定）

### 2-2. 足した型 / メンバー

- `ModelLods`（static）: `Split` / `IsLowerLod` / `DefaultScreenHeight` / `MakePlan` / `MeshNodes` / `LevelCount` / `ScreenHeight` / `Select` / `ReadMeta` / `WriteMeta` / `MaxLevels` / `Hysteresis`
- `ModelLodInfo` : `Levels` / `ScreenHeights` / `Center` / `Radius` / `Extents` / `Triangles`
- `AssetManager` : `GetLods(Model)` / `GetLodCount(Model)` / `LodModelCount` / `GetLodScreenHeights(path, count)` / `SetLodScreenHeights(path, values)`
- `MeshRenderer` : `CurrentLod`（読むだけ）/ `ForceLod`（-1 = 自動。保存しない）
- `Engine` : `MeshLodObjects` / `MeshLodSwitches` / `MeshLodMilliseconds`
- `RenderingProjectValues.LodBias`
- `FbxModelImporter.Import` に `includeNode`（省略できる。今までの呼び方はそのまま）
- C++（Renderer.dll）: `Renderer_SetModelLods` / `Renderer_SetRenderObjectLods`。`ModelSubMeshDesc.Flags` の bit2 = 空でも場所を残す
- エディター : MeshRenderer の Inspector の LOD の行と Force LOD / Project の FBX の Inspector の LOD の欄（切り替えの値、`.meta` に保存）/
  シーンビューの View > **LOD**（LOD ごとの色の箱と数、Lod Bias）/ Profiler の値 `Mesh LOD objects` / `Mesh LOD switches` と区間 `Mesh LOD`
- Place by Nodes : `_LOD1` 以降のノードは置かない。`Name_LOD0` は `Name` という名前で `#Name` を置く
- Blender アドオン 1.5.0 : サイドバー Tsumugi > **Mesh LOD**（LOD の数 / 割合 / Make LODs / Check LODs）。アーマチュアの書き出しのチェックにも LOD の確認が入る

### 2-3. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| `_LOD1`〜`_LOD7` で終わるノードのある FBX をまるごと置く | 全部のノードを重ねて描いた | 本体だけ描き、遠くで LOD に替える |
| 同じ FBX を Place by Nodes | `_LOD` のノードも 1 つずつ置いた | `_LOD1` 以降は置かない |

### 2-4. 速さ（Release、RTX 2070、1280x720 のエディター）

- 選ぶ時間 : LOD の物 1000 個で 0.048 ms / フレーム（最大 0.097 ms）。LOD のあるモデルが無いシーンでは何もしない
- ステージ（24 ブロック、LOD0 409,930 / LOD1 102,465 / LOD2 32,777 三角形。Make LODs 0.25 / 0.08）を `lod-bench` で測った値 :

| 視点 | 全部 LOD0 | 自動 |
|---|---|---|
| 地面（中） | 409,930 三角形 / GPU 0.896 ms | 403,136 / 0.753 ms（L0 21 / L1 2 / L2 1） |
| 端から | 409,930 / 0.556 ms | 260,033 / 0.499 ms（L0 11 / L1 11 / L2 2） |
| 全体を遠くから | 409,930 / 0.362 ms | 99,924 / 0.308 ms（L1 20 / L2 4） |

  三角形の数は GPU のカリングの前（送った数）。このステージは 41 万三角形でもともと軽いので、GPU の時間の差は小さい（±0.02 ms の揺れがある）。
  ブロックが大きい（1 辺 約 38 m）ので、中に立つと近くのブロックは LOD0 のまま

### 2-5. できていない所（正直に）

- LOD の切り替えは一瞬で替わる（混ぜて替えるのは無い）
- 影だけ粗い LOD にする / 遠いカスケードで小さい物を省く は ST3
- `sampleStage` の見本の FBX はまだ差し替えていない（LOD 付きの `Stage.mod.fbx` は作って確かめただけ）
- プレビューの窓（アニメーションなど）は LOD を選ばない（いつも本体）

---

## 3. アップグレードの手順

1. ランチャーで版 7.6.0.0 を選んでプロジェクトを開く（7.5.0.0 以前のエディターも Package に残してある）
2. 自分のコードに `ModelLods` / `ModelLodInfo` という型があれば名前を変える
3. FBX のノードの名前が `_LOD1`〜`_LOD7` で終わる物があれば、LOD として扱われてよいか確かめる
4. Blender アドオンを使っているなら、`Tools/Blender/tsumugi_fbx_io` の 1.5.0 を入れ直す

確かめるスクリプト（PowerShell。プロジェクトのフォルダで動かす）:

```powershell
Get-ChildItem -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(ModelLods|ModelLodInfo)\b' | ForEach-Object { "type : $($_.Path):$($_.LineNumber)" }
Get-ChildItem -Recurse -Filter *.fbx | Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } |
  Where-Object { [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($_.FullName)) -match '(?i)_LOD[1-7]\b' } | ForEach-Object { "LOD nodes : $($_.FullName)" }
```

何も出なければそのまま上げてよい。

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.6.0.0 と履歴
- `Renderer/Source/sceneRenderer.h` / `sceneRenderer.cpp` : モデルの `Lods`、描画オブジェクトの `Lod`、`SetModelLods` / `SetRenderObjectLods`、空のサブメッシュ（bit2）、
  描画リストで LOD の形を使う、LOD に使われているモデルは解放しない
- `Renderer/Source/rendererDll.cpp` : `Renderer_SetModelLods` / `Renderer_SetRenderObjectLods`
- `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` : 上の 2 つ
- `CSharp_console/GameEngine.Runtime/Assets/Model.cs` : LOD の読み込み（`createFbxLods` / `uploadFbxData`）、`GetLods` など、読み直し / 解放
- `CSharp_console/GameEngine.Runtime/Assets/Fbx/FbxModelImporter.cs` : `includeNode`
- `CSharp_console/GameEngine.Runtime/Assets/ModelNodes.cs` : `_LOD1` 以降を飛ばす / `_LOD0` の名前
- `CSharp_console/GameEngine.Runtime/Components/MeshRenderer.cs` : `CurrentLod` / `ForceLod`
- `CSharp_console/GameEngine.Runtime/Components/RenderSettings.cs` : `LodBias`
- `CSharp_console/GameEngine.Runtime/Systems/CameraSystems.cs` : 投影の M22 / 平行投影か
- `CSharp_console/GameEngine.Runtime/Systems/RenderSyncSystem.cs` : 作り直した描画オブジェクトの LOD を 0 に
- `CSharp_console/GameEngine.Runtime/Engine.cs` : `LodSystem` を動かす、統計、Profiler
- `CSharp_console/GameEngine.Editor/Inspector.cs` : MeshRenderer の LOD / FBX の LOD の欄 / `LodColor`
- `CSharp_console/GameEngine.Editor/SceneViewModes.cs` / `EditorExtensions.cs` : View > LOD（組み込みの名前）
- `CSharp_console/GameEngine.Editor/Fbx/FbxSamples.cs` : `LodRock`
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 lod（全体にも入る）/ lod-bench
- `Docs/Manual/template.html` : 節「メッシュの LOD (v7.6)」
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し
- `Tools/Blender/tsumugi_fbx_io/__init__.py` / `blender_manifest.toml` : 1.5.0、lod_ops
- `Tools/Blender/tsumugi_fbx_io/export_ops.py` : 書き出しのチェックに LOD
- `Tools/Blender/tests/FbxCheck/Program.cs` : `FbxCheck lod`
- `Tools/Blender/tests/run_tests.ps1` : mesh lod の節

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Runtime/Assets/ModelLod.cs`
- `CSharp_console/GameEngine.Runtime/Systems/LodSystem.cs`
- `CSharp_console/GameEngine.Editor/SceneViewModes.Lod.cs`
- `CSharp_console/GameEngine.Editor/EditorTest.MeshLod.cs`
- `CSharp_console/GameEngine.Editor/EditorTest.MeshLodBench.cs`
- `Tools/Blender/tsumugi_fbx_io/lod_ops.py`
- `Tools/Blender/tests/lod_synthetic.py`
- `.claud/rereasenote/rereasenote_v7.6.0.0.md`（これ）
- `.claud/log/v7.6.0.0_mesh_lod_st2_2026-12-17.txt`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.6.0.0/`（足した。前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- lod 42 / 0（読み込みと LOD の三角形 / マテリアルの並べ直し / `#Name_LOD0` と `#Name_LOD1` / まるごと / 選び方の計算 / Place by Nodes /
  距離で 0 → 1 → 2 と戻り（余裕の中では戻らない）/ C++ の描く項目が LOD2 で 1 つ減る / Lod Bias / Force LOD（保存しない）/ `.meta` の値 / 読み直し / 1000 個 / 解放）
- Blender : lod_synthetic（Make LODs の割合 / 作り直し / Check の 4 種類）PASS、`FbxCheck lod` 28 / 0
- 全体の `--editor-test`（Release）: 1524 / 1。落ちた sprites「a ray hits the sprite quad」は前の版から（v7.5 でも同じ）
