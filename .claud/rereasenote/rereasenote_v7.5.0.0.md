# Tsumugi Engine v7.5.0.0 リリースノート

- 前の版 : v7.4.0.0（develop `52232f6`。その後 Girl の見本のテストが develop `8b3e7f0`）
- この版 : v7.5.0.0（ブランチ `feature/fbx-node-place`）
- 日付 : 2026-12-17
- **FBX をノードごとに置く（ST1 Place by Nodes）** : `.mod.fbx` の中のメッシュのオブジェクト 1 つにつき 1 つのエンティティを作って置く。
  大きなステージを Blender でブロックに分けておくと、ブロックごとに画面の外 / 隠れた所で描くのを省ける
  （まるごと 1 つのモデルで置くと、描く単位が 1 つなので省けない）。名前が `_COL` で終わるオブジェクトは当たり（Mesh Collider）になる。
  外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v7.4.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.5.0.0 で開けます。** ファイルの形は変わっていません（足しただけ）。
今までの置き方（ふつうにドラッグ）は何も変わりません。ノードごとに置くのは、Place by Nodes を選んだ時 / Shift を押して落とした時だけです。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / アセット | 変わらない。ノードごとに置いた物は、前からある部品のパス `xxx.mod.fbx#ノード` と Collider (Mesh) で保存するので、v7.4 以前のエディターでも開ける |
| ゲームのコード | `GameEngine` の名前空間に `ModelNodes`（static クラス）が増えた。自分のコードに同じ名前の型があると、`using GameEngine;` の所で名前がぶつかる |
| エディターの操作 | `.mod.fbx` を **Shift を押しながら**シーンビュー / Hierarchy へ落とすと、ノードごとに置く（以前は Shift を見ていなかった） |
| Package | `Package/Editor/TsumugiEngine_v7.5.0.0/`（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-17）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい（`ModelNodes` という名前の型は無い） |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい（同上） |
| `CSharp_console/Project` | そのまま |
| `Package/Project/SampleProject` | そのまま（同上）。`sampleStage` のシーンは v7.4 の時に手で同じ形（ブロックごとの子 + `Stage_COL` の Collider）にしてある |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- `GameEngine.ModelNodes`（static）:
  - `Build(World world, AssetManager assets, Entity root, string modelPath)` : root の子に、メッシュのノードごとのエンティティを作る（戻り値 = 作った物）
  - `MeshNodeNames(AssetManager assets, string modelPath)` : メッシュのノードの名前（FBX の順）
  - `IsCollisionNode(string name)` / `CollisionSuffix`（`"_COL"`）
- エディター : Project の `.mod.fbx` の右クリック **Place by Nodes**（原点に置く）、Shift を押して落とす（落とした所に置く）
- テスト : `--editor-test-section modelnodes`（全体にも入る）

### 2-2. 決まり

- 根 = モデル名の物（Transform だけ）。子 = メッシュのノード 1 つにつき 1 つ（名前 = ノード名、FBX の順）。同じ名前のノードは 1 つ目だけ
- 子の位置 / 回転 / 大きさ = FBX のノードの世界の行列（根から見た値）。Blender の Tsumugi FBX IO / 標準の書き出しのどちらでも、Blender での置き方のとおりになる
- 見た目のノード : `MeshRenderer`（`xxx.mod.fbx#ノード`）。マテリアルはモデルの `<モデル名>_Materials/` を全部の子で共有（無ければ作る）
- `_COL` で終わる名前（大文字 / 小文字は見ない）: `Collider`（Shape = Mesh）+ `Static`。`MeshRenderer` は付けない（見えない）。
  Physics.dll が読めない時は Collider を付けずにメッセージを出す
- FBX のノードの親子（空のノードの下のメッシュなど）は平らにして根の直下に置く（世界の位置は合う）
- Ctrl+Z で根と子を全部まとめて戻せる
- `.obj` などノードの無いモデルは、今までどおり 1 つのモデルで置く

### 2-3. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| `.mod.fbx` を Shift を押して落とす | 1 つのモデル | ノードごと |
| それ以外の置き方 | — | 変わらない |

### 2-4. できていない所（正直に）

- 距離で粗いモデルに替える（LOD）/ 影に粗いモデルを使う は、まだ無い（次の ST2 / ST3 の予定）
- Shift を押して落とす操作そのものは自動テストしていない（中の `PlaceModelByNodes` はテスト済み）

---

## 3. アップグレードの手順

1. ランチャーで版 7.5.0.0 を選んでプロジェクトを開く（7.4.0.0 以前のエディターも Package に残してある）
2. 自分のコードに `ModelNodes` という型があれば名前を変える

確かめるスクリプト（PowerShell。プロジェクトのフォルダで動かす）:

```powershell
Get-ChildItem -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+ModelNodes\b' | ForEach-Object { "$($_.Path):$($_.LineNumber)" }
```

何も出なければそのまま上げてよい。

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.5.0.0 と履歴
- `CSharp_console/GameEngine.Editor/EditorApp.Edit.cs` : `PlaceModelByNodes`、Shift を見る `placeDroppedModel`
- `CSharp_console/GameEngine.Editor/EditorApp.cs` : 3 か所の落とし先を `placeDroppedModel` に、Project の Place by Nodes をつなぐ
- `CSharp_console/GameEngine.Editor/ProjectPanel.cs` : `.mod.fbx` の右クリックに Place by Nodes
- `CSharp_console/GameEngine.Editor/Fbx/FbxSamples.cs` : `Pieces`（Blender の書き出しと同じ形の確認用モデル）
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 modelnodes の登録と全体への追加
- `Docs/Manual/template.html` : 節「FBX をノードごとに置く (Place by Nodes, v7.5)」、Project からドラッグの行に Shift
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Runtime/Assets/ModelNodes.cs`
- `CSharp_console/GameEngine.Editor/EditorTest.ModelNodes.cs`
- `.claud/rereasenote/rereasenote_v7.5.0.0.md`（これ）
- `.claud/log/v7.5.0.0_fbx_node_place_st1_2026-12-17.txt`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.5.0.0/`（足した。前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- modelnodes 15 / 0（根と子の順 / MeshRenderer `#ノード` とマテリアル / `_COL` = Mesh collider + Static / 世界の範囲が Blender の置き方と 1 mm 以内 /
  全部合わせた範囲 = まるごと読んだ範囲 / Undo・Redo / `.obj` は 1 つのモデル）
- 全体の `--editor-test`（Release）: 1482 / 2。sprites「a ray hits the sprite quad」は前の版から。help「the manual was made for this version」はマニュアルを作り直す前にビルドしたエディターだったため（作り直してビルドし直した後の help は 18 / 0）
