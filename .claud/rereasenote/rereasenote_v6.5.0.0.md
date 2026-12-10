# Tsumugi Engine v6.5.0.0 リリースノート

- 前の版 : v6.4.0.0（develop `d1f6194`）
- この版 : v6.5.0.0（ブランチ `feature/bp3-bone-physics`）
- 日付 : 2026-12-11
- **Bone Physics（BP3）: 揺れものに 風 / 距離の LOD / 画面の外で止める / カットシーンの Reset / 並列 を足した**。
  - 風 : シーンの VFX Force Field が髪 / スカートにも効く。
  - 距離の LOD : 遠いと刻みの数を半分にし、もっと遠いと重みを下げてから止める。
  - 画面の外 : どのカメラにも映らない間は解かない。
  - カットシーン : Seek / Skip と、確認のスクラブで Reset する。
  - 並列 : C++ がキャラクターごとに並列で解く。
- マニュアルに節「風 / 距離の LOD / 画面の外 / カットシーン / 並列 (v6.5)」を足した。

---

## 1. アップグレードできるか（結論）

**v6.4.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.5.0.0 で開けます。**
`.bonephysics.json` は形の版（version 1）を変えずに名前を足しただけです。v6.4 のファイルはそのまま読め、無い値は既定になります。

ただし **既定で動きが変わる所が 3 つあります**（下の 2-2）:
- カメラに映らない / 50 m より遠いキャラクターは揺れを解かない。
- シーンの VFX Force Field が揺れものにも効く。
- カットシーンの Seek で揺れが Reset される。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード | そのまま。`BonePhysicsRunner.Stats` / `Engine.BonePhysicsStats` のタプルの最後に値を足しました。名前で読んでいればそのまま、分解（`var (a, b, …) = …`）していたら数が合わなくなります |
| シーン / Prefab | そのまま（BonePhysics に `WindScale`、VfxForceField に `AffectsBonePhysics` を足した。無ければ既定 = 1 / オン） |
| `.bonephysics.json` | そのまま読める。保存し直すと `LodDistance` / `CullOffScreen` / `WindScale` / `WindTurbulence` が書かれる（v6.4 のエディターは知らない名前を飛ばす） |
| 揺れ方 | 風が無く、カメラに映っていて 20 m より近ければ v6.4 と同じ |
| C++ の DLL | `Physics.dll` の BoneSim の構造体の空きに値を入れ（大きさは同じ）、関数を 2 つ足した。エディター / Player と一緒に入れ替わる |

### 既存のプロジェクトの確認結果（2026-12-11）

| プロジェクト | 版 | `BonePhysics` / `BoneSim` / `VfxForceField` / `AffectsBonePhysics` の名前 | `.bonephysics.json` | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 無し | 無し | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 無し | 無し | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | — | — | — | そのまま（VFX の見本の Force Field は揺れものが無いので関係しない） |

確かめる PowerShell（プロジェクトのフォルダを `$p` に入れる）:

```powershell
$p = "D:\TumugiEngineProject\PazzleGame\PazzleGame"; Get-ChildItem $p -Recurse -File -Include *.cs,*.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } | Select-String -Pattern 'BonePhysics|BoneSim|VfxForceField|AffectsBonePhysics' -List | Select-Object Path; Get-ChildItem $p -Recurse -Filter *.bonephysics.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\Library\\' } | Select-Object FullName
```

- 何も出なければ、そのまま上げてかまいません。
- VfxForceField と BonePhysics の両方が出たら、風が揺れものに効くようになります。効かせたくない Force Field は Affects Bone Physics をオフにします。

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- `BonePhysicsSettings.LodDistance`（float[2]、既定 [20, 50]）/ `CullOffScreen`（既定 true）/ `LodOf(distance)`
- `BonePhysicsGroup.WindScale`（既定 1）/ `WindTurbulence`（既定 0.5）
- `BonePhysics.WindScale`（既定 1）/ `ResetPending`
- `VfxForceField.AffectsBonePhysics`（既定 true）
- `BonePhysicsRunner.SetViews(...)` / `GetLod(entity)` / `SetNativeWorkers(count)`、`Stats` に Culled / Sleeping / HalfRate / Winds / Workers
- `Engine.BonePhysicsStats` に Culled / Sleeping / HalfRate / Winds / Workers、`Engine.GetBonePhysicsLod(entity)`
- `Physics.dll` : `Physics_BoneSimSetWind` / `Physics_BoneSimSetWorkers`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| カメラに映らないキャラクター | 解いた | 解かない（骨はアニメーションの姿勢）。映った時に Reset。アセットの CullOffScreen = false で以前と同じ |
| カメラから 20 m より遠い | 同じ刻み | 刻みの数を半分 |
| カメラから 50 m より遠い | 解いた | 0.3 秒で Weight を 0 へ下げて止める。近づくと Reset して 0.3 秒で戻す。LodDistance = [0, 0] で以前と同じ |
| シーンの VFX Force Field | VFX の粒だけ | 揺れものにも効く（Affects Bone Physics をオフにすると以前と同じ） |
| カットシーンの Seek / Skip / 確認のスクラブ | 揺れは続いた（引っ張られて暴れた） | Animation トラックの役（とその親）の BonePhysics を Reset |
| 3 体以上 | 1 つのスレッド | C++ が体ごとに並列（論理コア − 1、7 本までの追加のスレッド） |
| プロファイラー | — | 値 "Bone physics instances" / "Bone physics culled" |

### 2-3. 決まり

- カメラは前のフレームの物を使う（編集中はシーンビューのカメラ、再生中はゲームのカメラ）。
  アセットのプレビューと BonePhysicsRunner はカメラが無いので止めない。
- 画面の外かは、骨の位置の箱 + 0.4 m で決める。影だけが映る物は止まるので、CullOffScreen をオフにする。
- 風は VFX と同じ加速度（m/s²）。粒の位置で刻みごとに測る。揺らぎは鎖ごとにずらした 2 つの正弦波（0.7 Hz / 1.9 Hz）。
- 当たりの候補を刻みの初めに粒ごとに絞るようにした。結果は同じで、速くなっただけ。
- 横の拘束は向きを毎回入れ替えて解くようにした。結果はわずかに変わる（となりの毛先の距離の上限の確認は 1.102 倍で、決めた 1.1 倍のほぼ中）。

### 2-4. できていない所（正直に）

- 1 体の速さの目標 0.05 ms に届いていない（当たり 6 つ + 横 24 組 + 慣性のベンチのキャラクターで 0.06〜0.08 ms。測るたびに 2 割ほどぶれる）。100 体の目標 1.5 ms は並列で 1.38 ms（届いた）。
- 本物のキャラクター（Girl など）で、風 / LOD を目で見る確認はしていない（合成の骨の鎖で数で確かめた）。
- カットシーンのテストは「Reset を頼む」所まで。Seek の後の揺れが落ち着くことは、BP1 / BP2 の Reset のテストで確かめている。
- 編集の窓（Bone Physics Editor）は BP4 / BP5。

---

## 3. アップグレードの手順

1. ランチャーで版 6.5.0.0 を選んでプロジェクトを開く（6.4.0.0 以前のエディターも Package に残してある）
2. 揺れものと VFX Force Field を両方使っていれば、再生して風の効き方を確かめる（効かせない物は Affects Bone Physics をオフ）
3. 鏡 / 影だけ映る揺れものがあれば、そのアセットの CullOffScreen をオフにする

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

| ファイル | 変えた所 |
|---|---|
| `CSharp_console/Engine.props` | 版 6.5.0.0 と履歴 |
| `Physics/Source/boneSim.h` / `boneSim.cpp` | 風、刻みの倍率（LOD）、並列（JobSystem）、当たりの候補を粒ごとに絞る、拘束の rsqrt、横の拘束の向きの入れ替え |
| `Physics/Source/physicsDll.cpp` | SetWind / SetWorkers の口 |
| `CSharp_console/GameEngine.Runtime/Native/PhysicsNativeMethods.cs` | 構造体の値（空きに）と BoneSimWind、P/Invoke 2 つ |
| `CSharp_console/GameEngine.Runtime/Assets/BonePhysicsAsset.cs` | LodDistance / CullOffScreen / WindScale / WindTurbulence |
| `CSharp_console/GameEngine.Runtime/Components/BonePhysics.cs` | WindScale / ResetPending |
| `CSharp_console/GameEngine.Runtime/Components/VfxForceField.cs` | AffectsBonePhysics |
| `CSharp_console/GameEngine.Runtime/Systems/BonePhysicsSystem.cs` | カメラ / 画面の外 / 距離の LOD / 風を集めて送る / Stats |
| `CSharp_console/GameEngine.Runtime/Systems/BonePhysicsRunner.cs` | SetViews / GetLod / SetNativeWorkers / Stats |
| `CSharp_console/GameEngine.Runtime/Systems/CutsceneSystem.cs` | Seek / Skip / 確認のスクラブで役の BonePhysics を Reset |
| `CSharp_console/GameEngine.Runtime/Systems/VisualEffectSystem.Culling.cs` | 錐台の関数を internal に（揺れものと共有） |
| `CSharp_console/GameEngine.Runtime/Engine.cs` | カメラを渡す、Stats、プロファイラーの値 |
| `CSharp_console/GameEngine.Editor/EditorTest.cs` | 節 bonephysics3（bonephysics の節と全体にも入る） |
| `CSharp_console/GameEngine.Editor/EditorTest.BonePhysics.cs` | エンジンのテストの物は画面の外 / LOD を切る、ベンチにスレッドの数と 100 体の確認 |
| `Docs/Manual/template.html` / `index.html`、`Docs/Reference/index.html` | 節「風 / 距離の LOD / 画面の外 / カットシーン / 並列 (v6.5)」（作り直し） |

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Editor/EditorTest.BonePhysics3.cs`
- `.claud/rereasenote/rereasenote_v6.5.0.0.md`（これ）
- `.claud/log/v6.5.0.0_bone_physics_bp3_2026-12-11.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v6.5.0.0/`（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- エディター（Release）: bonephysics3 4 / 0、bonephysics（BP1 + BP2 + BP3）29 / 0、cutscene 47 / 0、vfx-lod 17 / 0
- bonephysics-bench（並列、8 スレッドの PC）: 1 体 0.077 ms / 10 体 0.262 ms / 100 体 1.381 ms / 300 体 4.069 ms
- 全体 `--editor-test` : 1378 / 2（sprites の光線の当たりと audio の LowPass の作り直しの位置。どちらも揺れものと関係なく、前の版から出ていた物）
