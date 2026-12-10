# Tsumugi Engine v6.3.0.0 リリースノート

- 前の版 : v6.2.0.0（develop `7859cca`）
- この版 : v6.3.0.0（ブランチ `feature/bp1-bone-physics`）
- 日付 : 2026-12-10
- **Bone Physics（BP1）: 髪 / スカート / リボンの骨の鎖を、アニメーションの上で物理（XPBD）で揺らす機能を足した**。
  設定はアセット `.bonephysics.json`、キャラクターに **BonePhysics** のコンポーネントを付けてアセットを選ぶ。解く所は C++ の `Physics.dll`（BoneSim）。
  外のライブラリは使っていない。マニュアルに章「Bone Physics」

---

## 1. アップグレードできるか（結論）

**v6.2.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.3.0.0 で開けます。**
足したのは新しい型・ファイルの種類・エンジンの順の 1 段だけで、今までの型の値の意味・ファイルの形は変えていません。
BonePhysics を付けていない物は今までと同じに動きます（BonePhysics が無いシーンでは揺れの処理は 0 ms）。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード | そのまま。名前 `BonePhysics` / `BonePhysicsAsset` / `BonePhysicsSystem` などの型を自分で作っていたら名前がぶつかる（`GameEngine` 名前空間） |
| シーン / Prefab | そのまま（BonePhysics を付けた時だけ、アセットのパスを書く） |
| アセット | `.bonephysics.json` という名前のファイルを別の用途で使っていたら、種類が BonePhysics になる |
| `AssetKind` | 最後に `BonePhysics` を足した（前の値の番号は同じ。`.meta` は名前で書く） |
| C++ の DLL | `Physics.dll` に関数を足した（前の関数は同じ）。エディター / Player と一緒に入れ替わる |
| マニュアル | 章「Bone Physics」、コンポーネントの説明 |

### 既存のプロジェクトの確認結果（2026-12-10）

| プロジェクト | 版 | `BonePhysics` / `BoneSim` の名前 | `.bonephysics.json` | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 無し | 無し | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 無し | 無し | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | — | — | — | そのまま |

確かめる PowerShell（プロジェクトのフォルダを `$p` に。何も出なければそのまま上げてよい）:

```powershell
$p = "D:\TumugiEngineProject\PazzleGame\PazzleGame"; Get-ChildItem $p -Recurse -File -Include *.cs,*.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } | Select-String -Pattern 'BonePhysics|BoneSim' -List | Select-Object Path; Get-ChildItem $p -Recurse -Filter *.bonephysics.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\Library\\' } | Select-Object FullName
```

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- `BonePhysics`（コンポーネント）: `Assets` / `Enabled` / `Weight` / `ResetOnEnable` / `SimulateInEditMode`、`Reset()`、`ChainCount` / `ParticleCount` / `BoneCount` / `Warning`
- `BonePhysicsAsset` / `BonePhysicsSettings` / `BonePhysicsGroup`（`Hair()` / `Skirt()` / `Ribbon()`）/ `BonePhysicsChain`
- `AssetManager.LoadBonePhysics` / `ReloadBonePhysics` / `FindLoadedBonePhysics` / `LoadedBonePhysics`
- `BonePhysicsSystem`（エンジンの中の段）、`BonePhysicsRunner`（自分の World を進める道具。テスト / 将来の窓のプレビュー）
- `Engine.BonePhysicsStats` / `Engine.GetBonePhysicsParticles(entity)`、`PreviewScene.GetBonePhysicsParticles` / `BonePhysicsInstances`
- `AssetKind.BonePhysics`
- `Physics.dll` : `Physics_BoneSimCreate` / `Destroy` / `SetParams` / `Step` / `GetParticles` / `GetStats`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 1 フレームの順 | Animation → Transform → 剛体 → LateUpdate … | アニメーションの前に揺れの回転を戻す → Animation → Transform → 剛体 → **Bone physics** → LateUpdate …（BonePhysics がある時だけ） |
| プロファイラー | — | サンプル "Bone physics"、値 "Bone physics (ms)" / "particles" / "steps" |
| Project | — | `.bonephysics.json` の印 "BonePhy"、保存で読み直す（使っている物は結び直す） |

### 2-3. 決まり

- 根元の骨はアニメーションのまま、子の骨だけが揺れる。Stiffness 1 ならアニメーションの姿勢と同じ
- 固定の刻み（既定 120 / 秒 × 2）で解くので、フレームの速さによらず揺れ方はほぼ同じ（2 秒後の毛先の差 : 30 fps / 144 fps と 60 fps で 2 mm 以下）
- 揺らす骨はキーが無くてもよい。ゲームのコードが骨の回転を書くと、それがアニメーションの姿勢として使われる
- 値だけを変えた時は作り直さない。鎖を変えた時は結び直す（揺れの状態は消える）

### 2-4. できていない所（正直に）

- 当たり（体のカプセル / 球）、スカートの横のつながり、慣性の倍率 / テレポート（BP2）、風 / LOD / カットシーン（BP3）、編集の窓 Bone Physics Editor（BP4 / BP5）。
  v6.3 では `.bonephysics.json` をテキストで書く
- 本物のキャラクター（Girl など）で目で見る確認はしていない（合成の骨の鎖で数で確かめた）
- Build Game（書き出したゲーム）で揺れるかはテストしていない（BP6 の見本で確かめる）
- 解くのは 1 つのスレッド（80 本の骨のキャラクター 100 体で 2.1 ms、300 体で 7.0 ms）

---

## 3. アップグレードの手順

1. ランチャーで版 6.3.0.0 を選んでプロジェクトを開く（6.2.0.0 以前のエディターも Package に残してある）
2. 揺らしたいキャラクターがあれば、マニュアルの「Bone Physics」の通りに `.bonephysics.json` を作り、BonePhysics を付ける

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

| ファイル | 変えた所 |
|---|---|
| `CSharp_console/Engine.props` | 版 6.3.0.0 と履歴 |
| `CSharp_console/GameEngine.Runtime/Engine.cs` | 揺れの段（戻す / 解く / UpdateAgain）、プロファイラー、Stats、Shutdown |
| `CSharp_console/GameEngine.Runtime/Native/PhysicsNativeMethods.cs` | BoneSim の構造体と P/Invoke |
| `CSharp_console/GameEngine.Runtime/Rendering/PreviewScene.cs` | プレビューでも揺らす |
| `CSharp_console/GameEngine.Runtime/Assets/AssetDatabase.cs` | `AssetKind.BonePhysics`、`.bonephysics.json` |
| `CSharp_console/GameEngine.Runtime/Serialization/SceneSerializer.cs` | `BonePhysicsAsset` をパスで書く |
| `CSharp_console/GameEngine.Editor/Inspector.AssetField.cs` | アセットの欄 |
| `CSharp_console/GameEngine.Editor/ProjectPanel.cs` | 読み直し / 印 |
| `CSharp_console/GameEngine.Editor/EditorTest.cs` | 節 bonephysics / bonephysics-bench |
| `Physics/Source/physicsDll.cpp` | BoneSim の口 |
| `Physics/Physics.vcxproj` / `Physics.vcxproj.filters` | boneSim の 2 ファイル |
| `Docs/Manual/template.html` / `index.html`、`Docs/Reference/index.html` | 章「Bone Physics」、コンポーネントの説明（作り直し） |

### 足したファイル（リポジトリ）

- `Physics/Source/boneSim.h` / `boneSim.cpp`
- `CSharp_console/GameEngine.Runtime/Assets/BonePhysicsAsset.cs` / `AssetManager.BonePhysics.cs`
- `CSharp_console/GameEngine.Runtime/Components/BonePhysics.cs`
- `CSharp_console/GameEngine.Runtime/Systems/BonePhysicsSystem.cs` / `BonePhysicsRunner.cs`
- `CSharp_console/GameEngine.Editor/EditorTest.BonePhysics.cs`
- `.claud/rereasenote/rereasenote_v6.3.0.0.md`（これ）
- `.claud/log/v6.3.0.0_bone_physics_design_2026-12-10.txt` / `v6.3.0.0_bone_physics_bp1_2026-12-10.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v6.3.0.0/`（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- エディター（Release）: bonephysics 16 / 0、bonephysics-bench 5 / 0（1 体 0.025 ms / 10 体 0.287 ms / 100 体 2.115 ms / 300 体 6.984 ms）
- 全体 `--editor-test` : 1365 / 2。落ちた 2 つは v6.2.0.0 と同じ物 : [sprites] a ray hits the sprite quad (前から) と [audio] the first LowPass / HighPass rebuilds the voice at the same position (5.010 → 5.010 s。時間の揺れ。audio の節だけを流し直すと 26 / 0)。テストが書き換えた見本のアセット / シーン / ProjectVersion.txt は git checkout で戻した
