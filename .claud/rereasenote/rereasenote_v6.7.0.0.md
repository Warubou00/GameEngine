# Tsumugi Engine v6.7.0.0 リリースノート

- 前の版 : v6.6.0.0（develop `ba512f5`）
- この版 : v6.7.0.0（ブランチ `feature/bp5-bone-physics`）
- 日付 : 2026-12-11
- **Bone Physics（BP5）: Bone Physics Editor で 当たりを作る / 自動で準備する**。
  - 当たり : 左の Colliders で 球 / カプセル / 平面 を選んだ骨に足す、プレビューでクリックして選ぶ、ギズモ（W 動かす / E 回す / R 大きさ）、効くグループ（Affects Groups）、消す。値は骨から見た値で覚え、Undo / 自動の保存。
  - 前の刻みで粒を押し出した当たりは赤（一覧の行とプレビューの線）。
  - **Auto Setup** : 骨の名前から 髪 / スカート / リボン の鎖と、体の骨（腰 / 背骨 / 胸 / 首 / 頭 / 脚 / 腕）のカプセルを足す。Model を選んでいれば、スキンの重みでその骨が一番重い頂点を包む大きさにする（無ければ骨の長さの目安）。何度押しても増えない。
  - 横の組（Settings の Lateral Links）: 自動の組を書き出す / 組を変える / 足す / 消す / 自動に戻す。プレビューに横の拘束の線（紫）。
  - グループの Apply Preset（Hair / Skirt / Ribbon / Stiff に戻す。名前と鎖は残す）。
  - 粒を **Ctrl + 左ドラッグ** で引っ張る（離すと揺れる）。
  - シーンビュー : BonePhysics の **Show Debug**（と選んでいる物）で 粒 / 鎖 / 横の拘束 / 当たり（押し出した当たりは赤）を描く。
- C++（Physics.dll）: 粒をつかむ口（`Physics_BoneSimSetPin`）、当たりごとの「押し出した」印（GetColliders の形の値の 8 のビット）。
- マニュアルに節「当たりと自動の準備 (v6.7)」を足した。

---

## 1. アップグレードできるか（結論）

**v6.6.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.7.0.0 で開けます。**
揺れ方（解き方）は変えていません。`.bonephysics.json` の形も変えていません（当たり / 横の組は v6.4 からある欄）。
`BonePhysics` コンポーネントに欄 `ShowDebug`（既定 false）を足しました。古いシーンは false で読みます。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード | そのまま（足しただけ）。`BonePhysicsColliderInfo` に引数（Touched / ColliderId。既定値あり）を足した。位置で作る `new BonePhysicsColliderInfo(a, b, r, shape, inside)` はそのまま通る |
| シーン / Prefab | そのまま（BonePhysics の ShowDebug は false） |
| `.bonephysics.json` | そのまま |
| 揺れ方 | 変わらない（粒をつかむのはエディターで引っ張った時だけ） |
| C++ の DLL | Physics.dll を作り直した（口を足しただけ。前の口は同じ） |

### 既存のプロジェクトの確認結果（2026-12-11）

| プロジェクト | 版 | `BonePhysics` / `BoneSim` / `PreviewScene` / `BonePhysicsColliderInfo` の名前 | `.bonephysics.json` | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 無し | 無し | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 無し | 無し | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | — | — | — | そのまま |

確かめる PowerShell（プロジェクトのフォルダを `$p` に入れる）:

```powershell
$p = "D:\TumugiEngineProject\PazzleGame\PazzleGame"; Get-ChildItem $p -Recurse -File -Include *.cs,*.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } | Select-String -Pattern 'BonePhysics|BoneSim|PreviewScene|BonePhysicsColliderInfo' -List | Select-Object Path; Get-ChildItem $p -Recurse -Filter *.bonephysics.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\Library\\' } | Select-Object FullName
```

何も出なければ、そのまま上げてかまいません。

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- 実行時 :
  - `BonePhysics.ShowDebug`（エディターのシーンビューに描く）
  - `BonePhysicsColliderInfo.Touched`（前の Step で粒を押し出した）/ `ColliderId`（アセットの当たりの Id。0 = ExtraColliders）
  - `Engine.GetBonePhysicsParticleParents` / `GetBonePhysicsLinks`、`PreviewScene.GetBonePhysicsParticleParents` / `GetBonePhysicsLinks` / `GetBonePhysicsChains` / `SetBonePhysicsPin`
  - `BonePhysicsSystem.GetParticleParents` / `GetLinks` / `GetChains` / `SetPin`（`BonePhysicsRunner` も同じ）
  - C++ : `Physics_BoneSimSetPin(handle, particle, x, y, z)`（particle < 0 で離す）、`BoneSimInstance::SetPin`
- エディター :
  - `BonePhysicsAutoSetup`（`Run` / `FitCapsule` / `Containment` / `SegmentDistance` / `CollectSkin` / `EulerFromUp` / `EulerDegrees`）
  - `BonePhysicsEditor` : `AddCollider` / `RemoveCollider` / `MoveCollider` / `ColliderPose` / `PickCollider` / `SelectedCollider`、`RunAutoSetup` / `LastAutoSetup`、`ApplyPreset`、`AddLateralLink` / `RemoveLateralLink` / `CopyAutomaticLinks` / `ChainRoots`、`PullParticle` / `PulledParticle`、`ShowLinks` / `DrawnLinks` / `DrawnTouched`、`SelectionKind.Collider`
  - `EditorApp.BonePhysicsDebugLines` / `BonePhysicsDebugEntities`（確認用）
  - `CollisionEditor.raySphere` / `rayCapsule` を internal にした（窓で使い回す）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Bone Physics Editor の左 | Character / 名前で足す / 骨 / 鎖 / グループ | + Auto Setup、Colliders（+ Sphere / Capsule / Plane、ギズモの切り替え） |
| プレビューのクリック | 骨を選ぶ | 骨（8 ピクセル以内）→ 当たり（光線）の順に選ぶ。Ctrl + ドラッグは粒を引っ張る |
| プレビューの線 | 当たりは緑 / 水色 | 選んだ当たりは黄、押し出した当たりは赤、横の拘束は紫の線 |
| キー（窓） | Space / F / Ctrl+Z,Y,S | + W / E / R（ギズモ）、Delete（選んだ当たりを消す） |
| Settings / グループの Details | — | Lateral Links の編集 / Apply Preset |
| シーンビュー | 揺れものは描かない | 選んだ BonePhysics と Show Debug の物を描く |

### 2-3. 決まり

- 当たりの値は骨から見た値（Position / Rotation（度）/ Radius / HalfHeight）。ギズモは「骨の世界の行列 × ローカル」に置いた代わりのエンティティを動かし、骨の逆行列でローカルへ戻す。大きさのモードは 球 = 半径、カプセル = 半径（X / Z）と HalfHeight（Y）。
- ギズモを掴んでいる間は記録 / 保存しない（離した時に Undo の記録 1 つ）。
- Auto Setup の鎖 : 名前に Hair / Bang / Ponytail / Twintail / Braid / 髪（髪）、Skirt / スカート（スカート）、Ribbon / Tie / リボン（リボン）を含み、親が同じ言葉を含まない骨が根元。グループが無ければプリセットから足す。すでに同じ根元に合う鎖があれば足さない。
- Auto Setup の当たり : 鎖の骨を除いた Hips / Pelvis、Spine、Chest / UpperChest、Neck、Head、UpLeg / UpperLeg / Thigh、Leg / LowerLeg / Calf / Shin、Arm / UpperArm、ForeArm / LowerArm。子の骨へ向かうカプセル（頭は球、腰は左右の脚の付け根を結ぶカプセル）。その骨に当たりがあれば足さない。
- スキンからの大きさ : その骨が一番重い（0.5 以上）頂点を、休みの姿勢の逆行列で骨の空間へ。軸 = 子の骨の向き（無ければ点の広がりの向き）、長さ = 軸の向きの 5〜95 %、半径 = 線分からの距離の 92 % 目（ただし中央値の 1.3 倍まで）。8 点より少なければ骨の長さの目安。
- 粒を引っ張る : つかんだ粒は各サブステップの終わりに目標へ置く（速さは位置の差から出る = 離すと揺れる）。根元の粒はつかめない。
- 押し出した印は Step のたびに消して付け直す（描画の時刻の補間はしない）。

### 2-4. できていない所（正直に）

- **Girl（実物のキャラクター）で Auto Setup を試していない**（Girl はリポジトリに無い）。数を数える確認（髪 5 / スカート 8 / リボン 2 + 体の 13 本）は見本の骨、スキンからのカプセルは作った点の雲と `Arm.mod.fbx` のスキン（骨の名前が体の言葉に合わないので、Auto Setup からではなく直に合わせた）で確かめた。Girl での確認は BP6 の見本と一緒に。
- ギズモのドラッグそのもの（マウス）はテストで動かしていない。ギズモが呼ぶ `MoveCollider`（世界 → 骨のローカル、保存、Undo）を確かめた。大きさのモードは目で確かめていない。
- 横の組の「横の拘束の強さ / 比」は今まで通りグループの Lateral の値（組ごとには持たない）。
- Auto Setup の体の骨の言葉は英語の名前（Mixamo / VRoid / UE の形）向け。合わない名前の骨には足さない。
- 自動のカプセルの大きさは休みの姿勢で測る（アニメーションで太さは変わらない前提）。
- 手の / 足の先 / 指には当たりを付けない。

---

## 3. アップグレードの手順

1. ランチャーで版 6.7.0.0 を選んでプロジェクトを開く（6.6.0.0 以前のエディターも Package に残してある）
2. 揺れものを使っていれば、`.bonephysics.json` を窓で開き、Auto Setup / Colliders で当たりを整える

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

| ファイル | 変えた所 |
|---|---|
| `CSharp_console/Engine.props` | 版 6.7.0.0 と履歴 |
| `Physics/Source/boneSim.h` / `boneSim.cpp` | 粒をつかむ（SetPin）、当たりごとの押し出した印（GetColliders の 8 のビット） |
| `Physics/Source/physicsDll.cpp` | `Physics_BoneSimSetPin` |
| `CSharp_console/GameEngine.Runtime/Native/PhysicsNativeMethods.cs` | `Physics_BoneSimSetPin` |
| `CSharp_console/GameEngine.Runtime/Systems/BonePhysicsSystem.cs` | 粒の親 / 横の組 / 当たりの Id を覚える、GetParticleParents / GetLinks / GetChains / SetPin、ColliderInfo の Touched / ColliderId |
| `CSharp_console/GameEngine.Runtime/Systems/BonePhysicsRunner.cs` | 同じ口 |
| `CSharp_console/GameEngine.Runtime/Rendering/PreviewScene.cs` | 同じ口 |
| `CSharp_console/GameEngine.Runtime/Engine.cs` | GetBonePhysicsParticleParents / GetBonePhysicsLinks |
| `CSharp_console/GameEngine.Runtime/Components/BonePhysics.cs` | ShowDebug |
| `CSharp_console/GameEngine.Editor/BonePhysicsEditor.cs` | SelectionKind.Collider、作り直しでギズモ / 引っ張りを消す |
| `CSharp_console/GameEngine.Editor/BonePhysicsEditor.Draw.cs` | Auto Setup / Colliders / Lateral Links / プリセットを出す、ギズモ / 引っ張り / 当たりを選ぶ、線の色、キー |
| `CSharp_console/GameEngine.Editor/CollisionEditor.cs` | raySphere / rayCapsule を internal |
| `CSharp_console/GameEngine.Editor/EditorApp.cs` | シーンビューで揺れものを描く |
| `CSharp_console/GameEngine.Editor/EditorTest.cs` | 節 bonephysics5（bonephysics の節と全体にも入る） |
| `Docs/Manual/template.html` / `index.html`、`Docs/Reference/index.html` | 節「当たりと自動の準備 (v6.7)」（作り直し） |

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Editor/BonePhysicsAutoSetup.cs`（自動の準備 / スキンからのカプセル）
- `CSharp_console/GameEngine.Editor/BonePhysicsEditor.Colliders.cs`（当たり / 自動の準備 / 横の組 / プリセット / 引っ張る）
- `CSharp_console/GameEngine.Editor/EditorApp.BonePhysicsScene.cs`（シーンビューの ShowDebug）
- `CSharp_console/GameEngine.Editor/EditorTest.BonePhysics5.cs`
- `.claud/rereasenote/rereasenote_v6.7.0.0.md`（これ）
- `.claud/log/v6.7.0.0_bone_physics_bp5_2026-12-11.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v6.7.0.0/`（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- エディター（Release）: bonephysics5 9 / 0（+ 古い Game.dll の確認）
  - Auto Setup : 見本の骨で 髪 5 / スカート 8 / リボン 2 = 15 本 + 体の骨 13 本にカプセル、2 回目は 0 / 0
  - スキンからのカプセル : 作った点の雲 5 つ（円柱 4 つ、うち 2 つは外れた点入り、球 1 つ）と `Arm.mod.fbx` のスキンの 3 本の骨。全部 92〜100 % を包み、半径 / 中央値 = 1.03〜1.19（≤ 1.3）
  - 当たりを足す → MoveCollider（ギズモの値）→ 骨のローカル (0.05, 0.1, −0.2)、保存、解く方にもすぐ効く、Undo で 0 に戻る
  - 光線で当たりを選ぶ、効くグループ、消す
  - 押し出した当たりは赤（往復で 9〜10 個の当たりが印）
  - 横の組 : 線 24 本、自動の組 8 組の書き出し = 同じ 24 の拘束、消す / 足すで 21 / 25
  - 粒を引っ張る（目標から 0.0 mm）、離すと 161 mm 揺れる、根元はつかめない
  - Apply Preset（Drag 9 → 1、名前と鎖は残る）
  - シーンビューの ShowDebug 867 本、オフで 0、選ぶと 867
- 全体 `--editor-test` : 1398 / 2
  - sprites の光線の当たり : 揺れものと関係なく、前の版から出ていた物。
  - audio の LowPass / HighPass で声を作り直す時の位置 : 時間で揺れる物。BP3 の全体でも出た。audio の節だけを走らせ直すと 26 / 0。
