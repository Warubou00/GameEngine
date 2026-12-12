# Tsumugi Engine v7.4.0.0 リリースノート

- 前の版 : v7.3.0.0（develop `9288e9c`。その後 TS5 / TS6 の見本とリファレンスが develop `5683051`）
- この版 : v7.4.0.0（ブランチ `feature/girl-weapon-attach`）
- 日付 : 2026-12-12
- **付ける（Attachment）** : 物の位置 / 回転を、毎フレーム ほかの物（キャラクターの骨など）に合わせるコンポーネント。
  Unity の Parent Constraint / UE のソケットに当たる。手の骨に武器、頭の骨に帽子、揺れる髪の骨に飾り など。
  見本の `toon_demo` で Girl が右手に杖を持って歩く。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v7.3.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.4.0.0 で開けます。** ファイルの形は変わっていません（足しただけ）。
`Attachment` を付けない限り、動きは前と同じです（付けた物が無いシーンでは何もしません）。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / アセット | 変わらない |
| ゲームのコード | `GameEngine` の名前空間に `Attachment` / `AttachmentStatus` が増えた。自分のコードに同じ名前の型があると、`using GameEngine;` の所で名前がぶつかる（その時は自分の型の名前を変えるか、`GameEngine.Attachment` と書く） |
| v7.4 で `Attachment` を付けて保存したシーン | v7.3 以前のエディターで開くと、知らないコンポーネントとして飛ばされる（杖などはその場に残る） |
| Package | `Package/Editor/TsumugiEngine_v7.4.0.0/`（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-12）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame` | そのまま上げてよい（`Attachment` という名前の型は無い） |
| `D:\TumugiEngineProject\AssetCheck` | そのまま上げてよい（同上） |
| `CSharp_console/Project` | そのまま |
| `Package/Project/SampleProject` | そのまま。`toon_demo` の weapon に `Attachment` を付けた（v7.4 のエディターで開く） |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- `GameEngine.Attachment`（コンポーネント。Category Animation）: `Target`（GameObject）/ `Bone`（string）/ `PositionOffset` / `RotationOffset` /
  `FollowPosition` / `FollowRotation`、`AttachedTo` / `Status`、`SetOffsetFromCurrent(World, Entity)`、コンストラクター `Attachment(GameObject target, string bone = "")`
- `GameEngine.AttachmentStatus`（NoTarget / BoneNotFound / NoTransform / Attached）
- `Engine.AttachmentStats`（全部の数 / 付いている数 / このフレームで書いた数 / 時間 ms）
- Profiler の CPU の区間「Attachments」（Bone physics の後）
- Inspector : Attachment の下に状態と **Set Offset From Current**
- テスト : `--editor-test-section attachment`（全体にも入る）/ `attachment-view`（撮る。`--project Package/Project/SampleProject`、
  環境変数 `AT_VIEW_ANGLE=front|side` / `AT_VIEW_SECONDS`）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| フレームの流れ | 揺れもの → LateUpdate | 揺れもの → **Attachment**（付けた物があれば Transform を書いて行列を計算し直す）→ LateUpdate |
| `Attachment` の無いシーン | — | 変わらない（時間も 0） |

### 2-3. 決まり

- 付けた物の Position / Rotation は毎フレーム上書きされる（手で動かしても戻る）。置き直す時は Follow を切って動かし、Set Offset From Current
- `PositionOffset` は付ける先の行列で動かす（付ける先の大きさも掛かる）。自分の大きさは自分の `Transform.Scale` のまま
- 編集中も動く（Animator の Time の姿勢に付く）。無効な物は動かさない
- 保存 : Target はシーンの中の Id、Bone は名前。状態（AttachedTo / Status）は保存しない

### 2-4. できていない所（正直に）

- 付けた物どうしを繋ぐ（A を B に、B を C に）と、並びによって 1 フレーム遅れることがある
- 付ける先の大きさに自分の大きさを合わせる（FollowScale）は無い
- LateUpdate で付ける先を動かした時は 1 フレーム遅れる

---

## 3. アップグレードの手順

1. ランチャーで版 7.4.0.0 を選んでプロジェクトを開く（7.3.0.0 以前のエディターも Package に残してある）
2. 自分のコードに `Attachment` という型があれば名前を変える（1-表を参照）

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.4.0.0 と履歴
- `CSharp_console/GameEngine.Runtime/Engine.cs` : `AttachmentSystem` を呼ぶ、`AttachmentStats`、Profiler の区間
- `CSharp_console/GameEngine.Editor/Inspector.cs` : Attachment の状態と Set Offset From Current
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 attachment / attachment-view の登録と全体への追加
- `CSharp_console/GameEngine.Editor/EditorTest.Toon.cs` : toon-write-demo が杖（weapon.mod.fbx があれば）を右手に付ける
- `Docs/Manual/template.html` : 節「Attachment : 骨や物に付けて動かす (v7.4)」、コンポーネントの説明、フレームの流れの表
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 作り直し

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Runtime/Components/Attachment.cs`
- `CSharp_console/GameEngine.Runtime/Systems/AttachmentSystem.cs`
- `CSharp_console/GameEngine.Editor/EditorTest.Attachment.cs`
- `.claud/rereasenote/rereasenote_v7.4.0.0.md`（これ）
- `.claud/log/v7.4.0.0_attachment_2026-12-12.txt`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Project/SampleProject/Assets/Scenes/toon_demo.scene.json` : weapon を親なし・Scale 0.6 にして `Attachment`（Toon Girl / Hand.R）を付けた
- `Package/Editor/TsumugiEngine_v7.4.0.0/`（足した。前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- attachment 13 / 0（骨に付く / 根を動かす・骨を回す・子も付く / 無い骨 / Bone 空 / FollowRotation を切る / 自分に親がある /
  骨を作り直す / SetOffsetFromCurrent / 保存 → 読み込み（新しい Id）/ 1001 個）
- attachment-view（Package の toon_demo、正面と横、歩きの 4 つの時間）: 杖は右手から離れない（骨から見たずれ 0.000 mm）
- 速さ : 1001 個を動く骨に付けて 0.24 ms / フレーム
- 全体の `--editor-test`（Release）: 1469 / 1（sprites「a ray hits the sprite quad」は前の版から）
