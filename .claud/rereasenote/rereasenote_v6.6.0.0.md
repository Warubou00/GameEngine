# Tsumugi Engine v6.6.0.0 リリースノート

- 前の版 : v6.5.0.0（develop `5fa9a2e`）
- この版 : v6.6.0.0（ブランチ `feature/bp4-bone-physics`）
- 日付 : 2026-12-11
- **Bone Physics（BP4）: 揺れものの窓 Bone Physics Editor を足した**。
  - `.bonephysics.json` を開くと、窓の中の小さな世界でキャラクターを揺らしながら、鎖とグループの値を決められる。
  - プレビュー : 再生 / 止める / 1 刻み / Reset / スロー、キャラを動かす（往復 / 円 / 走る / テレポート / 急に止まる）、風、揺れなしと比べる。
  - 左 : キャラの選択（Skeleton / Model / Clip。無ければ見本の骨）、名前で鎖を足す（`Hair_*_0` → 5 本）、骨の木（右クリックで鎖を作る / 外す）、鎖 / グループ（プリセットから足す）。
  - 右 : Settings / グループ（根元 → 毛先の曲線）/ 鎖 の Details。
  - 同じアセットのインスタンスを直に変える（再生中のシーンのキャラにもすぐ効く）、Undo / Redo、自動の保存。
  - 開き方 : Project のダブルクリック、Create > Bone Physics、BonePhysics の Inspector の Open Bone Physics Editor、View > Bone Physics Editor、`--open-bonephysics <path>`。
- マニュアルに節「Bone Physics Editor の窓 (v6.6)」を足した。

---

## 1. アップグレードできるか（結論）

**v6.5.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.6.0.0 で開けます。**
エディターに窓を足しただけで、実行時（ゲームと Player）の動きは変えていません。`.bonephysics.json` の形も変えていません。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード | そのまま（足しただけ） |
| シーン / Prefab | そのまま |
| `.bonephysics.json` | そのまま。窓で開くと保存し直すことがある（中身は同じ形。v6.5 のエディターでも読める） |
| 揺れ方 | 変わらない |
| C++ の DLL | 変えていない |

### 既存のプロジェクトの確認結果（2026-12-11）

| プロジェクト | 版 | `BonePhysics` / `BoneSim` / `PreviewScene` の名前 | `.bonephysics.json` | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 無し | 無し | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 無し | 無し | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | — | — | — | そのまま |

確かめる PowerShell（プロジェクトのフォルダを `$p` に入れる）:

```powershell
$p = "D:\TumugiEngineProject\PazzleGame\PazzleGame"; Get-ChildItem $p -Recurse -File -Include *.cs,*.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } | Select-String -Pattern 'BonePhysics|BoneSim|PreviewScene' -List | Select-Object Path; Get-ChildItem $p -Recurse -Filter *.bonephysics.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\Library\\' } | Select-Object FullName
```

何も出なければ、そのまま上げてかまいません。

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- エディター : `BonePhysicsEditor`（窓）、`BonePhysicsSamples`（見本の骨 `BuildTestRig` と、それに合うアセット `TestRigAsset`）、`EditorApp.OpenBonePhysics` / `BonePhysicsEditor`、`ProjectPanel.CreateBonePhysicsAsset`
- 実行時 : `PreviewScene.TimeScale`（0 = 止める / スロー）、`PreviewScene.ExtraTime`（次の Update だけ足す時間 = 1 刻み）、`PreviewScene.BonePhysicsStats` / `GetBonePhysicsCounts`
- 起動の引数 : `--open-bonephysics <path>`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Project で `.bonephysics.json` をダブルクリック | 何もしない | Bone Physics Editor で開く |
| Project の右クリック > Create | — | Bone Physics（髪 / スカート / リボンのグループ、鎖は空） |
| BonePhysics の Inspector | 値だけ | 結べた鎖 / 骨 / 粒、注意、Open Bone Physics Editor のボタン |
| BonePhysics の Assets の欄のダブルクリック | — | 窓で開く |
| PreviewScene | — | TimeScale / ExtraTime（既定 1 / 0 なので、他の窓のプレビューは変わらない） |

### 2-3. 決まり

- 窓はゲームが読むのと同じ `BonePhysicsAsset` のインスタンスを直に変える。値だけの変更は MarkValuesChanged（作り直さない）、鎖 / グループの名前は MarkChanged（作り直す）。
- 0.5 秒後に自動で保存（Ctrl+S ですぐ）。元に戻す記録は JSON を積む（200 まで）。
- 外でファイルを書き換えて読み直された時（Version が自分の物と違う）は、そこを元に戻す記録の基準にし直す。
- Create > Bone Physics は、作った時のファイルの見張りで読み直さない（すぐ窓で変えた中身が消えないように。テストで見つけた）。
- Skeleton / Model / Clip はアセットの Skeleton / PreviewModel / PreviewClips[0] に覚える（実行時は使わない）。

### 2-4. できていない所（正直に）

- 設計にあった「粒を右ドラッグで引っ張る」は入れていない（右ドラッグはカメラの回転。C++ に粒を掴む口が要る）。BP5 以降。
- 横の拘束の線（どの粒どうしをつないだか）はプレビューに描いていない（粒の十字と骨の線だけ）。横の組の編集と一緒に BP5。
- 当たりの追加 / ギズモ / スキンの重みからの自動のカプセル / 自動の準備は BP5（v6.7）。今は当たりを描くだけ。
- **Girl で 歩き / ダッシュ の画像を撮って目で確かめる所はしていない**（Girl はリポジトリに無い）。見本の骨（線のキャラクター）で撮った（`bonephysics-view`）。Girl での確認は BP6 の見本と一緒に。
- 鎖の曲線のプリセット（直線 / ふくらむ …）は VFX の曲線の部品をそのまま使っている。

---

## 3. アップグレードの手順

1. ランチャーで版 6.6.0.0 を選んでプロジェクトを開く（6.5.0.0 以前のエディターも Package に残してある）
2. 揺れものを使っていれば、`.bonephysics.json` をダブルクリックして窓で確かめる

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

| ファイル | 変えた所 |
|---|---|
| `CSharp_console/Engine.props` | 版 6.6.0.0 と履歴 |
| `CSharp_console/GameEngine.Runtime/Rendering/PreviewScene.cs` | TimeScale / ExtraTime、揺れものの Stats / Counts |
| `CSharp_console/GameEngine.Editor/EditorApp.cs` | 窓を持つ / 描く / キーを渡さない、View > Bone Physics Editor |
| `CSharp_console/GameEngine.Editor/EditorApp.Edit.cs` | OpenBonePhysics、テストで閉じる |
| `CSharp_console/GameEngine.Editor/ProjectPanel.cs` | ダブルクリックで開く、Create > Bone Physics |
| `CSharp_console/GameEngine.Editor/Inspector.cs` | BonePhysics の情報とボタン |
| `CSharp_console/GameEngine.Editor/Inspector.AssetField.cs` | アセットの欄のダブルクリックで開く |
| `CSharp_console/GameEngine.Editor/Program.cs` | `--open-bonephysics` |
| `CSharp_console/GameEngine.Editor/EditorTest.cs` | 節 bonephysics-editor / bonephysics-view（bonephysics の節と全体にも入る） |
| `Docs/Manual/template.html` / `index.html`、`Docs/Reference/index.html` | 節「Bone Physics Editor の窓 (v6.6)」（作り直し） |

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Editor/BonePhysicsEditor.cs`（状態 / 編集 / プレビューの世界）
- `CSharp_console/GameEngine.Editor/BonePhysicsEditor.Draw.cs`（窓の絵）
- `CSharp_console/GameEngine.Editor/BonePhysicsSamples.cs`（見本の骨）
- `CSharp_console/GameEngine.Editor/EditorTest.BonePhysics4.cs`
- `.claud/rereasenote/rereasenote_v6.6.0.0.md`（これ）
- `.claud/log/v6.6.0.0_bone_physics_bp4_2026-12-11.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v6.6.0.0/`（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- エディター（Release）: bonephysics-editor 11 / 0（+ 古い Game.dll の確認）
- bonephysics-view : 窓を開いて PrintWindow で撮った（見本の骨に 15 本の鎖、円を回る + 風 4 m/s²）
- 全体 `--editor-test` : 1390 / 1（sprites の光線の当たり。揺れものと関係なく、前の版から出ていた物）
