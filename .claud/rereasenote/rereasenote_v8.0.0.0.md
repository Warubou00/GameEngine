# Tsumugi Engine v8.0.0.0 リリースノート

- 前の版 : v7.10.0.0（develop `9b76b78`）
- この版 : v8.0.0.0（ブランチ `feature/live2d-l2d4`）
- 日付 : 2026-12-21
- **Live2D の仕上げ（L2D4）。L2D1〜L2D4 の Live2D 対応はこの版でそろう**
  - `Live2D.dll` は今までどおり**パッケージに入れない**（Live2D の許諾）。
  - 代わりに、自分でビルドした `Live2D.dll` を置く場所を決めた。パッケージのエディターでも使える。
  - Build Game は、Live2D を使うゲームにだけ `Live2D.dll` を入れ、許諾の注意を出す。
  - マニュアルに使い方と許諾の要点を書いた

---

## 1. アップグレードできるか（結論）

**v7.10.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.0.0.0 で開けます。** ファイルの形は変わっていません。絵も変わりません。
版の 1 つ目の数字を上げたのは、Live2D 対応（L2D1〜L2D4）がそろった区切りのためです。今までの物を壊す変更はありません。

| 確認する物 | 影響 |
|---|---|
| シーン / FBX / `.meta` / マテリアル / ProjectSettings.json / Library | 変わらない |
| ゲームのコード | 型の名前は増えていない（`Live2DInstance` に静的なメンバーが増えただけ） |
| Live2D のモデルを使うプロジェクト | パッケージのエディターには `Live2D.dll` が無い。自分でビルドした物を `Plugins/Live2D/` に置く（下の 2-1）。**v7.9 で作った古い `Live2D.dll` は使われない**（作り直す） |
| 書き出したゲーム | Live2D を使わないゲームには `Live2D.dll` が入らなくなった（以前は Player の出力にあれば入っていた） |
| Package | `Package/Editor/TsumugiEngine_v8.0.0.0/` を足した（前の版も残す）。`Live2D.dll` は入れていない |

### 既存のプロジェクトの確認結果（2026-12-21、下のスクリプト）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | そのまま上げてよい（Live2D のモデル 0） |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | そのまま上げてよい（Live2D のモデル 0） |
| `CSharp_console/Project` | Live2D の見本のモデル 1。リポジトリからビルドしたエディターは exe の隣の `Live2D.dll` を使うので、そのまま |

---

## 2. 確認が必要な所

### 2-1. Live2D.dll の置き場所（決まり）

エンジン（エディター / 書き出したゲーム）は、次の順に `Live2D.dll` を探し、最初に見つけた物を使う :

1. exe の隣（リポジトリから C# をビルドした時は自動で写る。書き出したゲームもここ）
2. プロジェクトの `Plugins/Live2D/Live2D.dll`（そのプロジェクトだけ）
3. `%LOCALAPPDATA%\TsumugiEngine\Plugins\Live2D\Live2D.dll`（この PC のどの版のエディターでも）

- `Live2D_GetApiVersion`（`live2d.h` の `LIVE2D_API_VERSION` = 2）が `RequiredApiVersion` より古い、または関数が無い DLL は使わない。
  - このときモデルは出ず、Inspector に理由を出す。
  - 古い DLL を一度読んだプロセスでは、DLL を外せない。エディターを開き直す。
- 見つからなかった時は、Inspector の **Look Again** で探し直せる（再起動は要らない）

### 2-2. Build Game

- Live2D のモデル（`.model3.json`）を入れるゲームにだけ、`Live2D.dll` を exe の隣に入れる。
  - 入れる物の順 : エディターが読んだ物 → Player の出力 → 2-1 の場所
- 入れた時は、許諾の注意を Warnings に出す。注意の中身は次の 2 つ :
  - Cubism SDK リリースライセンス（出版許諾、申請）
  - モデルの利用条件のクレジット
- Live2D を使うのに `Live2D.dll` が見つからない時は、「モデルがゲームで出ない」と Warnings に出す。書き出しは止めない。
- Build Game の窓の「Included Assets」にも、書き出す前に同じ知らせを出す

### 2-3. 許諾の要点（Live2D の公式のページを読んだまとめ。法律の判断ではない）

- **エンジン（他の人が作品を作る道具）に `Live2D.dll` を入れて配るのは難しい。**
  - ユーザーがモデルを読み込める物は「拡張性アプリケーション」に当たる可能性が高い。
  - 当たる場合は、売上に関係なく Live2D 社の審査と契約が要る。
  - そのためパッケージには入れず、使う人が Cubism SDK for Native を自分で取ってビルドする。
- **作品（ゲーム）を出すには出版許諾契約が要る。**
  - 直近の売上が 1000 万円未満の個人 / 小規模の事業者は、契約料が無料。
  - 出す前の申請が要る場合がある。
- Live2D の見本のモデル（ひよりなど）は、改変の禁止とクレジットの表示などが条件
- 公式 : https://www.live2d.com/ja/download/cubism-sdk/release-license/ 、問い合わせ https://www.live2d.jp/contact/

### 2-4. 足した型 / メンバー

- `Live2DInstance.LibraryPath` / `UnavailableReason` / `LibrarySearchPaths(projectRoot)` / `SharedLibraryFolder` / `RetryLoad()`
- `Live2D.dll` : `Live2D_GetApiVersion`
- エディター :
  - Inspector の案内（**Open Project Plugins Folder** / **Look Again** / **How To**）
  - Build Game の Live2D の知らせ
- テスト : `--editor-test --editor-test-section live2d-build`（`live2d` と全体のテストにも入る）

### 2-5. 動きが変わった所

| 変わった所 | 以前 | 今 | 前と同じにするには |
|---|---|---|---|
| Live2D.dll を探す場所 | exe の隣だけ | exe の隣 → プロジェクトの Plugins/Live2D → LOCALAPPDATA | — |
| 古い Live2D.dll（v7.9） | 読んで、HitArea の関数で落ちる | 使わず、理由を出す | Live2D/Live2D をビルドし直す |
| Build Game の Live2D.dll | Player の出力にあればいつも入る | Live2D を使うゲームだけ。許諾の注意 | — |

### 2-6. できていない所（正直に）

- `Live2D.dll` をパッケージで配るには Live2D 社との契約が要る（決めるのはご主人さま）。今は、使う人が自分でビルドして置く
- **GitHub のリポジトリが公開で、L2D1 の D3D12 版のレンダラーのソース（Live2D Open Software License のコードを元にした物）が入っている。**
  - 許諾では、全部のソースを誰でも取れる所に置くのは認められない可能性がある。
  - 非公開にするか、Live2D 社に問い合わせるか、外すかは、ご主人さまが決める
- 古い `Live2D.dll` を作り直さずに使う方法は無い（作り直すのが前提）

---

## 3. アップグレードの手順

1. ランチャーで版 8.0.0.0 を選んでプロジェクトを開く（7.10.0.0 以前のエディターも Package に残してある）
2. Live2D を使わないなら何もしなくてよい
3. Live2D を使う時は、次のとおりにする（マニュアルの Live2D Model の「Live2D を使うには」に同じ手順がある）:
   1. Cubism SDK for Native をリポジトリ直下に置き、`Live2D/Tests/DllTest/Live2DDllTest.vcxproj` を Release / x64 でビルドする。
   2. できた `Live2D/x64/Release/Live2D.dll` を、プロジェクトの `Plugins/Live2D/` か `%LOCALAPPDATA%\TsumugiEngine\Plugins\Live2D\` に置く。
   3. Inspector の **Look Again** を押す
4. ゲームを出す前に、2-3 の許諾を確かめる

### 確かめるスクリプト

PowerShell で、プロジェクトのフォルダで動かす。次の 2 つを出す :
- Live2D のモデルの数
- 置き場所にある `Live2D.dll` が新しいか

```powershell
param([string]$Project = (Get-Location).Path)
# v8.0.0.0 の確認 : Live2D のモデルを使っているか / Live2D.dll を探す場所にある物 (古い v7.9 の DLL は使われない)
$models = @(Get-ChildItem -Path (Join-Path $Project 'Assets') -Recurse -Filter *.model3.json -File -ErrorAction SilentlyContinue)
"Live2D models in Assets : $($models.Count)"
$places = @((Join-Path $Project 'Plugins\Live2D\Live2D.dll'), (Join-Path $env:LOCALAPPDATA 'TsumugiEngine\Plugins\Live2D\Live2D.dll'))
$old = 0
foreach ($p in $places) {
  if (-not (Test-Path $p)) { "not found : $p"; continue }
  $text = [System.Text.Encoding]::ASCII.GetString([System.IO.File]::ReadAllBytes($p))
  if ($text.Contains('Live2D_GetApiVersion')) { "OK    : $p" } else { "OLD   : $p (made before v7.10 : build Live2D/Live2D again)"; $old++ }
}
if ($models.Count -gt 0 -and $old -gt 0) { 'CHECK : rebuild the old Live2D.dll, or the Live2D models are not shown' }
elseif ($models.Count -gt 0) { 'OK : uses Live2D. The editor package has no Live2D.dll : put your own build in Plugins/Live2D (see the manual)' }
else { 'OK : no Live2D models (upgrade as is)' }
```

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/Engine.props` : 版 8.0.0.0 と履歴
- `Live2D/Live2D/Source/live2d.h` / `live2dDll.cpp` : `Live2D_GetApiVersion`
- `CSharp_console/GameEngine.Runtime/Native/Live2DNativeMethods.cs` : `Live2D_GetApiVersion`
- `CSharp_console/GameEngine.Runtime/Rendering/Live2DInstance.cs` : DLL を探す場所 / 版を確かめる / 探し直す
- `CSharp_console/GameEngine.Editor/GameBuilder.cs` : Live2D を使うゲームにだけ Live2D.dll、注意
- `CSharp_console/GameEngine.Editor/BuildWindow.cs` : Live2D の知らせ
- `CSharp_console/GameEngine.Editor/Inspector.Live2D.cs` : Live2D.dll が無い時の案内
- `CSharp_console/GameEngine.Editor/EditorTest.Live2D.cs` / `EditorTest.cs` : 節 `live2d-build`
- `.gitignore` : `CSharp_console/Project/Plugins/`
- `Docs/Manual/template.html` / `index.html` : 「Live2D を使うには (v8.0)」、版
- `Docs/Reference/template.html` / `index.html` : Live2D の記事に DLL の探し方

### 足したファイル（リポジトリ）

- `.claud/rereasenote/rereasenote_v8.0.0.0.md`（これ）
- `.claud/log/v8.0.0.0_live2d_l2d4_2026-12-21.txt`

### 変えたファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v8.0.0.0/` を足した（前の版のフォルダは残す。`Live2D.dll` は入っていない）

### 消したファイル

- なし

### テスト

- `--editor-test --editor-test-section live2d`（Release）: 18 / 0（L2D3 の 13 と `live2d-build` の 5）
  - 書き出したゲーム（Data.pak）が自分のフォルダの `Live2D.dll` を読み、モデルを読む
- 全体の `--editor-test`（Release）: 1581 / 1。落ちた 1 つは sprites「a ray hits the sprite quad」で、前の版から（v7.5〜v7.10 でも同じ）
- `python Live2D/Tests/run_tests.py --config Release` : RESULT PASS（DLL に関数を足しても絵は同じ）
- パッケージのエディター（`TsumugiEngine_v8.0.0.0`。`Live2D.dll` 無し）で `live2d` の節を確かめた :
  - `Live2D.dll` が無い時 : 理由を出して飛ばし、落ちない（6 / 0）
  - プロジェクトの `Plugins/Live2D` に置いた時 : そこから読み、書き出しまで全部 18 / 0
