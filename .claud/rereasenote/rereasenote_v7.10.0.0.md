# Tsumugi Engine v7.10.0.0 リリースノート

- 前の版 : v7.9.0.0（develop `c656f8e`）
- この版 : v7.10.0.0（ブランチ `feature/live2d-l2d3`）
- 日付 : 2026-12-20
- **Live2D のエディター対応（L2D3）** :
  - `.model3.json` がアセットの種類 `Live2DModel` になり、Build Game は model3.json が使うファイルを全部入れる
  - Inspector に状態 / プレビュー / モーション / 表情 / パラメーター（保存しない）/ HitArea を出す
  - HitArea の当たり（クリック）。シーンビューで板を選べる
  - 見本 **Assets > Create Live2D Samples**
- 足した API :
  - `GraphicsSettings.ScreenPointToRay` / `MouseRay` / `Current`
  - `Live2DPicking`
  - `Live2DInstance.HitTest`
- `Live2D.dll` は今までどおり、**Cubism SDK for Native を置いてビルドした時だけ** できる（パッケージには入れない）

---

## 1. アップグレードできるか（結論）

**v7.9.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.10.0.0 で開けます。** ファイルの形は変わっていません（足しただけ）。絵も変わりません。

| 確認する物 | 影響 |
|---|---|
| シーン | 変わらない（`Live2DModel` の欄は同じ。パラメーターのスライダーは保存しない） |
| `.meta` | `.model3.json` の種類が `Live2DModel` になる（`.meta` の種類は説明だけで、ファイルの名前から決め直す） |
| FBX / マテリアル / ProjectSettings.json / Library | 変わらない |
| ゲームのコード | 型が増えた : `Live2DHit` / `Live2DPicking`。同じ名前の自分の型があると名前がぶつかる（下の確かめるスクリプト）。<br>`AssetKind` の列挙は最後に `Live2DModel` を足しただけ（今までの番号は同じ） |
| Scripts | **Assets > Create Live2D Samples** は `Scripts/Live2DDemo.cs` を書く（同じ名前の自分のファイルがあれば書き直される） |
| Package | `Package/Editor/TsumugiEngine_v7.10.0.0/` を足した（前の版も残す）。**`Live2D.dll` は入れていない** |

### 既存のプロジェクトの確認結果（2026-12-20、下のスクリプト）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | そのまま上げてよい（名前のぶつかり 0、Live2D のモデル 0、`Scripts/Live2DDemo.cs` 無し） |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | そのまま上げてよい（同上） |
| `CSharp_console/Project` | そのまま。見本のモデル 1 つ（git には入れない）。`Scripts/Live2DDemo.cs` は見本の物 |

---

## 2. 確認が必要な所

### 2-1. 決まり

- **当たり（HitArea）**
  - model3.json の `HitAreas` の Drawable の頂点を包む四角で調べる（SDK の `IsHit` と同じ）。
  - モデルのテクスチャの UV（左上 0,0）で調べる。最後に描いた時の配置（Model Scale / Model Offset を含む）を使うので、**一度も描いていないモデルは外れ**。
  - 光線は板（Quad の ±0.5）に表からでも裏からでも当たる。透明な所でも板には当たる（その時 `HitArea` は null）
- **`ScreenPointToRay(pixel)`**
  - 描く範囲のピクセル（左上 0,0）を使う。前のフレームのカメラの行列から作り、origin は近い面の上、direction は長さ 1。正射影 / 逆 Z でもよい。
  - **エディターの Game ビュー**では `Input.MousePosition` は窓の座標なので、`MouseRay`（`UI.Manager.ViewportOffset` を引く）を使う
- **Inspector**
  - パラメーターのスライダーは確かめる用。シーンにも元に戻す記録にも入れない。
  - 表情のボタンは `Expression` の欄を変える（保存する。元に戻せる）。
  - モーションのボタンは `Force` で流す
- **Build Game**
  - `.model3.json` の `FileReferences` の文字（moc3 / テクスチャ / 物理 / ポーズ / 表示の情報 / 表情 / モーション / モーションの音）を、model3.json のフォルダからの相対で全部入れる。
  - Assets の外を指す物は入れない。無いファイルは注意に出す
- **見本**
  - リポジトリの `CubismSample_hiyori_ja/hiyori_pro/runtime` を `Assets/Samples/Live2D/hiyori_pro` に写す（同じ大きさのファイルは写さない）。
  - Live2D のモデルなので **git に入れない**（`.gitignore`）。見本のモデルが見つからなければ何も書かずに知らせるだけ

### 2-2. 足した型 / メンバー

- `Live2DHit`（`Entity` / `Distance` / `Uv` / `HitArea`）
- `Live2DPicking.Raycast(world, origin, direction, out hit, maxDistance)` / `RaycastMouse(world, out hit, camera)`
- `Live2DInstance.HitAreas` / `HitTest(area, uv)` / `HitTestAny(uv)`、`Live2DModel.LoadError`
- `GraphicsSettings.ScreenPointToRay(pixel, out origin, out direction, camera)` / `MouseRay(out origin, out direction, camera)` / `GraphicsSettings.Current`
- `AssetKind.Live2DModel`
- `Live2D.dll` : `Live2D_GetHitAreaCount` / `Live2D_GetHitAreaName` / `Live2D_HitTest`
- エディター :
  - Inspector の Live2D の欄
  - Project の「Live2D」のアイコン
  - シーンビューで Live2D の板を選ぶ
  - **Assets > Create Live2D Samples**（`Assets/Scenes/live2d_demo.scene.json`、`Scripts/Live2DDemo.cs`）
- テスト : `--editor-test --editor-test-section live2d`（全体のテストにも入る）

### 2-3. 動きが変わった所

| 変わった所 | 以前 | 今 | 前と同じにするには |
|---|---|---|---|
| `.model3.json` のアセットの種類 | ただの JSON | `Live2DModel`（Project で「Live2D」、Model の欄へドラッグできる） | — |
| Build Game | model3.json だけ（シーンの文字から） | model3.json の使うファイルも全部 | — |
| シーンビューのクリック | Live2D の板は選べない | 板の四角に当たると選ぶ（透明な所も） | — |
| `GameEngine_console` の Live2D の見本のクラス | `Live2DDemo` / `Live2DDemoSystem`（internal） | `Live2DBenchmark` / `Live2DBenchmarkSystem`（`--scene live2d` の動きは同じ） | — |

### 2-4. できていない所（正直に）

- **パッケージに `Live2D.dll` を入れていない**（Live2D の許諾。L2D4 で決める）
- 当たりは Drawable の頂点を包む四角なので、形に沿ってはいない（SDK の見本と同じ）
- パラメーターのスライダーは保存しない（決めた値を残したい時はスクリプトで `SetParameter`）
- UI（`ULive2DImage`）の上のクリックで HitArea を調べる関数は無い（板だけ）

---

## 3. アップグレードの手順

1. ランチャーで版 7.10.0.0 を選んでプロジェクトを開く（7.9.0.0 以前のエディターも Package に残してある）
2. 何もしなくてよい。見本を見る時は、Cubism SDK for Native と `CubismSample_hiyori_ja` をリポジトリ直下に置き、`Live2D/Live2D/Live2D.vcxproj` をビルドして、**Assets > Create Live2D Samples**
3. ゲームのコードに `Live2DHit` / `Live2DPicking` と同じ名前の型があれば、名前を変えるか名前空間を付ける

### 確かめるスクリプト

PowerShell で、プロジェクトのフォルダで動かす。次の 3 つを出す :
- 足した型の名前とぶつかる自分の型
- 見本が書き直す `Scripts/Live2DDemo.cs` があるか
- Live2D のモデルの数

```powershell
param([string]$Project = (Get-Location).Path)
# v7.10.0.0 の確認 : 足した型の名前とぶつかる自分の型 / Scripts/Live2DDemo.cs (見本を作ると書き直す) / Live2D のモデルの数
$names = 'Live2DHit','Live2DPicking','Live2DDemo','Live2DDemoSystem','Live2DModel','Live2DInstance','ULive2DImage'
$hits = 0
Get-ChildItem -Path $Project -Recurse -Include *.cs -File -ErrorAction SilentlyContinue |
  Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } | ForEach-Object {
    $text = [System.IO.File]::ReadAllText($_.FullName)
    foreach ($n in $names) {
      if ($text -match "(class|struct|enum|record|interface)\s+$n\b" -and $_.Name -ne 'Live2DDemo.cs') { "NAME CLASH : $n in $($_.FullName)"; $hits++ }
    }
  }
$demo = Join-Path $Project 'Scripts\Live2DDemo.cs'
if (Test-Path $demo) { "NOTE : $demo exists. Assets > Create Live2D Samples writes over it" }
$models = @(Get-ChildItem -Path (Join-Path $Project 'Assets') -Recurse -Filter *.model3.json -File -ErrorAction SilentlyContinue)
"Live2D models in Assets : $($models.Count) (they become the Live2D asset kind)"
if ($hits -eq 0) { 'OK : no type name clashes with v7.10.0.0 (upgrade as is)' } else { "CHECK : $hits clash(es). Rename your type or qualify it with its namespace" }
```

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 7.10.0.0 と履歴
- `Live2D/Live2D/Source/live2d.h` / `live2dDll.cpp` : HitArea の 3 つの関数
- `Live2D/Live2D/Source/Live2DUserModel.hpp` / `.cpp` : 描いた時の配置を覚える、`HitTest`
- `Live2D/Tests/DllTest/main_dll.cpp` : HitArea のテスト
- `CSharp_console/GameEngine.Runtime/Assets/AssetDatabase.cs` : `AssetKind.Live2DModel`
- `CSharp_console/GameEngine.Runtime/Components/Live2DModel.cs` : アセットの欄、`LoadError`
- `CSharp_console/GameEngine.Runtime/Systems/Live2DSystem.cs` : 読めなかった理由を残す
- `CSharp_console/GameEngine.Runtime/Native/Live2DNativeMethods.cs` : HitArea の 3 つ
- `CSharp_console/GameEngine.Runtime/Rendering/Live2DInstance.cs` : `HitAreas` / `HitTest` / `HitTestAny`
- `CSharp_console/GameEngine.Runtime/Engine.cs` : `ScreenPointToRay` / `MouseRay` / `GraphicsSettings.Current`
- `CSharp_console/GameEngine.Editor/Inspector.cs` : Live2D の欄を呼ぶ
- `CSharp_console/GameEngine.Editor/SceneTools.cs` : Live2D の板を選ぶ
- `CSharp_console/GameEngine.Editor/ProjectPanel.cs` : アイコン
- `CSharp_console/GameEngine.Editor/AssetDependencies.cs` : model3.json の依存
- `CSharp_console/GameEngine.Editor/EditorApp.cs` : メニュー「Create Live2D Samples」
- `CSharp_console/GameEngine.Editor/EditorTest.cs` : 節 `live2d`、全体のテストに入れる
- `CSharp_console/GameEngine.Editor/GameEngine.Editor.csproj` : 見本のスクリプトを埋め込む
- `CSharp_console/GameEngine_console/Samples/Live2DSamples.cs` / `Program.cs` : クラスの名前（`Live2DBenchmark`）
- `.gitignore` : 見本の Live2D のモデル
- `Docs/Manual/template.html` / `index.html` : `Live2DModel` の節（エディター / クリック / 見本）、版
- `Docs/Reference/template.html` / `index.html` : 節「Live2D のモデル (v7.9 / v7.10)」に当たりとエディター

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Runtime/Rendering/Live2DPicking.cs`
- `CSharp_console/GameEngine.Editor/Inspector.Live2D.cs`
- `CSharp_console/GameEngine.Editor/Live2DSamples.cs`
- `CSharp_console/GameEngine.Editor/EditorTest.Live2D.cs`
- `CSharp_console/Project/Scripts/Live2DDemo.cs`
- `CSharp_console/Project/Assets/Samples/Live2D.meta`
- `CSharp_console/Project/Assets/Samples/Live2D/Floor.material.json` / `.meta`
- `CSharp_console/Project/Assets/Scenes/live2d_demo.scene.json` / `.meta`
- `.claud/rereasenote/rereasenote_v7.10.0.0.md`（これ）
- `.claud/log/v7.10.0.0_live2d_l2d3_2026-12-20.txt`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.10.0.0/` を足した（前の版のフォルダは残す）

### 消したファイル

- なし

### テスト

- `Live2DDllTest`（Debug、デバッグレイヤー付き）: HitArea
  - hiyori_free の Body : 88 マス
  - Ren の Body : 70 マス
  - Ren の Head : 12 マス。頭が体の上にあり、向きが合う
  - 隅は外れ。RESULT PASS
- `--editor-test --editor-test-section live2d`（Release）: 13 / 0
- 全体の `--editor-test`（Release）: 1576 / 1。落ちた 1 つは sprites「a ray hits the sprite quad」で、前の版から（v7.5〜v7.9 でも同じ）
- Package : `TsumugiEngine_v7.10.0.0` に `Live2D.dll` と Live2D のモデルのファイルが入っていないのを確かめた
