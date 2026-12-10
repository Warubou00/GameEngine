# Tsumugi Engine v6.4.0.0 リリースノート

- 前の版 : v6.3.0.0（develop `7e6fe50`）
- この版 : v6.4.0.0（ブランチ `feature/bp2-bone-physics`）
- 日付 : 2026-12-10
- **Bone Physics（BP2）: 揺れものに 当たり / 横の拘束 / 慣性 / テレポート を足した**。
  骨に付く 球 / カプセル / 平面 の当たり（内側、粒の間の線分、摩擦）、シーンの Collider を当たりにする `ExtraColliders`、角度の制限、
  スカートの横の拘束（輪）、移動 / 回転の慣性、テレポート（KeepShape / Reset、`Teleport()`）、再生の開始・停止とサブシーンの切り替えで Reset。
  マニュアルの節「当たり / 横の拘束 / 慣性 / テレポート (v6.4)」

---

## 1. アップグレードできるか（結論）

**v6.3.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.4.0.0 で開けます。**
`.bonephysics.json` は形の版（version 1）を変えずに名前を足しただけで、v6.3 のファイルはそのまま読めます（無い値は既定。慣性の既定は 1 = 今までと同じ揺れ）。
コードで作る見本 `BonePhysicsGroup.Hair()` / `Skirt()` の値だけは変えました（下の 2-2）。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード | そのまま。名前 `BonePhysicsCollider` / `BonePhysicsLink` / `BonePhysicsLateral` / `BonePhysicsColliderInfo` / `BonePhysicsTeleportMode` / `BonePhysicsColliderShape` の型を自分で作っていたら名前がぶつかる（`GameEngine` 名前空間） |
| シーン / Prefab | そのまま（BonePhysics に `ExtraColliders` を足した。無ければ空） |
| `.bonephysics.json` | そのまま読める。保存し直すと新しい名前（Colliders / LateralLinks / 慣性 など）が書かれる。v6.3 のエディターは知らない名前を飛ばすので、戻しても開ける |
| 揺れ方 | 当たり / 横 / 角度の制限を書かなければ v6.3 と同じ（慣性の既定 1 = 今までと同じ。再生の開始 / 停止で Reset するのだけ違う） |
| C++ の DLL | `Physics.dll` の BoneSim の構造体を広げ、関数を 3 つ足した。エディター / Player と一緒に入れ替わる（古い Runtime と新しい DLL は混ぜない） |
| マニュアル | 節「当たり / 横の拘束 / 慣性 / テレポート (v6.4)」、決まりとできない事 |

### 既存のプロジェクトの確認結果（2026-12-10）

| プロジェクト | 版 | `BonePhysics` / `BoneSim` / `ExtraColliders` の名前 | `.bonephysics.json` | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 無し | 無し | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 無し | 無し | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | — | — | — | そのまま |

確かめる PowerShell（プロジェクトのフォルダを `$p` に。何も出なければそのまま上げてよい）:

```powershell
$p = "D:\TumugiEngineProject\PazzleGame\PazzleGame"; Get-ChildItem $p -Recurse -File -Include *.cs,*.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } | Select-String -Pattern 'BonePhysics|BoneSim|ExtraColliders' -List | Select-Object Path; Get-ChildItem $p -Recurse -Filter *.bonephysics.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\Library\\' } | Select-Object FullName
```

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- `BonePhysicsAsset.Colliders`（`BonePhysicsCollider` : Id / Name / Bone / Shape / Position / Rotation（度）/ Radius / HalfHeight / Inside / Groups / Enabled）、`LateralLinks`（`BonePhysicsLink` : A / B）
- `BonePhysicsSettings.ReferenceBone` / `TeleportDistance` / `TeleportAngle` / `TeleportMode`（`BonePhysicsTeleportMode.KeepShape` / `Reset`）
- `BonePhysicsGroup.LinearInertia` / `AngularInertia` / `AngleLimit` / `Friction` / `SegmentCollision` / `Lateral`（`BonePhysicsLateral` : Enabled / Loop / Shear / MinRatio / MaxRatio / Stiffness）
- `BonePhysics.ExtraColliders`（Entity[]）/ `Teleport()`
- `BonePhysicsSystem.GetColliders(entity)` / `GetCounts(entity)` / `Contacts` / `Teleports`、`BonePhysicsColliderInfo`
- `Engine.GetBonePhysicsColliders(entity)`、`Engine.BonePhysicsStats` に Contacts / Teleports、`PreviewScene.GetBonePhysicsColliders`、`BonePhysicsRunner.GetColliders` / `GetCounts`
- `Physics.dll` : `Physics_BoneSimSetColliders` / `Physics_BoneSimSetLinks` / `Physics_BoneSimGetColliders`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 再生の開始 / 停止 | 揺れの状態をそのまま続けた | Reset（垂れた姿勢から） |
| 物が有効に戻った時（サブシーンの切り替え） | 前の状態から続けた | Reset |
| 1 フレームで基準が TeleportDistance（1 m）/ TeleportAngle（60 度）以上動いた時 | 揺れが引っ張られて暴れた | 揺れを形と速さのまま一緒に移す（KeepShape）。0 にすると見ない |
| `BonePhysicsGroup.Hair()` / `Skirt()` の見本の値 | 慣性 1 | Hair は慣性 0.8、Skirt は慣性 0.6 + 角度の制限 60 度 + 横の拘束（輪） |
| 値を変えた時 | — | 当たり / 横の組 / ExtraColliders の Collider の値は作り直さずに送る |

### 2-3. 決まり

- 当たりはアニメーションのフレームの間を補間して動く（速く振った脚のカプセルで 10 秒、粒の入り込みは 1 mm 以下をテストで確かめた）
- 当たりの Groups が空なら全部のグループに効く。名前は別のアセットのグループにも効く（体の当たりを 1 つのアセットにまとめられる）
- 横の拘束の並びは、基準の骨から見た鎖の根元の向きの角度の順（自動）。LateralLinks を書いたアセットはその組だけ
- ExtraColliders は Sphere / Capsule の Collider だけ（Box / Mesh は Warning を出して使わない）

### 2-4. できていない所（正直に）

- 粒どうしの当たり（髪と髪）、骨の Scale を見た当たりの大きさ、Box / Mesh の当たり
- 風 / LOD / 画面の外で止める / カットシーン / 並列（BP3）、編集の窓（BP4 / BP5）。`.bonephysics.json` はまだテキストで書く
- 本物のキャラクター（Girl など）で目で見る確認はしていない（合成の骨の鎖で数で確かめた）
- 速さ : 当たり 6 つ + 横の拘束 24 組 + 慣性 を入れたキャラクター 1 体で 0.06〜0.07 ms（BP1 の 0.025 ms から増えた。目標の 0.05 ms は BP3 の並列で）

---

## 3. アップグレードの手順

1. ランチャーで版 6.4.0.0 を選んでプロジェクトを開く（6.3.0.0 以前のエディターも Package に残してある）
2. 揺れものを使っていれば、再生して見た目を確かめる。脚 / 体に刺さる所があればマニュアルの通りに `Colliders` を足す

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

| ファイル | 変えた所 |
|---|---|
| `CSharp_console/Engine.props` | 版 6.4.0.0 と履歴 |
| `Physics/Source/boneSim.h` / `boneSim.cpp` | 当たり（点 / 線分 / 内側 / 平面 / 摩擦、大まかな判定）、角度の制限、横の拘束、慣性、テレポート、当たりの履歴の補間 |
| `Physics/Source/physicsDll.cpp` | SetColliders / SetLinks / GetColliders の口 |
| `CSharp_console/GameEngine.Runtime/Native/PhysicsNativeMethods.cs` | 構造体を C++ に合わせて広げた、P/Invoke 3 つ |
| `CSharp_console/GameEngine.Runtime/Assets/BonePhysicsAsset.cs` | Colliders / LateralLinks / 新しい値 / 見本の値 |
| `CSharp_console/GameEngine.Runtime/Components/BonePhysics.cs` | ExtraColliders / Teleport() |
| `CSharp_console/GameEngine.Runtime/Systems/BonePhysicsSystem.cs` | 基準の骨、当たりの骨を駆動に足す、横の組を作る、ExtraColliders、再生 / 有効で Reset、GetColliders / GetCounts |
| `CSharp_console/GameEngine.Runtime/Systems/BonePhysicsRunner.cs` | Stats / GetColliders / GetCounts |
| `CSharp_console/GameEngine.Runtime/Engine.cs` / `Rendering/PreviewScene.cs` | Stats と当たりを見る口 |
| `CSharp_console/GameEngine.Editor/EditorTest.cs` | 節 bonephysics2（bonephysics の節と全体にも入る） |
| `CSharp_console/GameEngine.Editor/EditorTest.BonePhysics.cs` | ベンチのキャラに当たり 6 つ / 横の拘束 / 基準の骨、目安を 0.1 ms に |
| `Docs/Manual/template.html` / `index.html`、`Docs/Reference/index.html` | 節「当たり / 横の拘束 / 慣性 / テレポート (v6.4)」（作り直し） |

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Editor/EditorTest.BonePhysics2.cs`
- `.claud/rereasenote/rereasenote_v6.4.0.0.md`（これ）
- `.claud/log/v6.4.0.0_bone_physics_bp2_2026-12-10.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v6.4.0.0/`（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- エディター（Release）: bonephysics2 9 / 0、bonephysics（BP1 + BP2）25 / 0、bonephysics-bench 5 / 0（当たり 6 つ + 横 24 組 : 1 体 0.067 ms / 10 体 0.685 ms / 100 体 6.09 ms / 300 体 17.1 ms）
- 全体 `--editor-test` : 1376 件中 1375 通過 / 1 失敗。落ちたのは前からの [sprites] a ray hits the sprite quad だけ (v6.3 の時の audio の時間の揺れは今回は出なかった)。テストが書き換えた見本のアセット / シーン / ProjectVersion.txt は git checkout で戻した
