# Tsumugi Engine v3.0.0.0 リリースノート

- 前の版 : v2.8.0.0（develop `a49b682`）
- この版 : v3.0.0.0（ブランチ `feature/v30-editor-manual`。develop へのマージ前）
- 日付 : 2026-11-30
- エディターのヘルプ : エディターのマニュアル（使い方 / 毎フレームの流れ / 組み込みのコンポーネント）と開発者向けリファレンスを、エディターの中の HTML の窓（WebView2）で見られるようにした

---

## 1. アップグレードできるか（結論）

**v2.8.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v3.0.0.0 で開けます。**
変えたのはエディターだけです。ランタイム（`GameEngine.Runtime` / C++ の DLL / シェーダー）は v2.8.0.0 と同じで、書き出したゲームの動きは変わりません。
シーン・プレハブ・マテリアル・プロファイルなど、ファイルの形式も変わっていません。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | — | 公開の型 / メンバーは増えていない（足した物は全部エディターの internal）。名前の重複は起きない |
| エディター拡張（`Scripts/Editor/**/*.cs`） | `Ctrl+F1` を自分のショートカットに使っている | エディターが先にマニュアルを開く（**2-2**） |
| エディターを使う PC | WebView2 Runtime が入っていない（古い Windows 10 など） | ヘルプはいつものブラウザで開く（エディターの他の機能は変わらない） |

### 既存のプロジェクトの確認結果（2026-11-30）

| プロジェクト | EditorVersion | 型名の重複 | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 2.8.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |
| `CSharp_console\Project`（リポジトリの見本） | 2.8.0.0 | 該当なし | 上げてよい（プロジェクトのファイルは変えていない） |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（名前の重複の確認用）

- `GameEngine.Editor`（すべて internal。ゲームのコード / エディター拡張からは見えない）: `HelpBrowser`、`EditorApp.Help` / `OpenHelp` / `OpenManual` / `ManualAnchor`、`Inspector.OpenManual`
- ランタイム / シェーダー / C++ : 変更なし
- NuGet : エディターに `Microsoft.Web.WebView2` 1.0.4370.26 を足した（WinForms と Core だけ。WPF の DLL は外した）。ゲームの csproj（`Game.csproj` / `GameEditor.csproj`）には入らない

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 | 戻し方 |
|---|---|---|---|
| `Ctrl+F1` | Profiler の窓を切り替えた（`F1` と同じ。Ctrl は見ていなかった） | エディターのマニュアルを開く（`F1` だけなら今まで通り Profiler） | — |
| Help メニュー | Script Reference だけ | Script Reference / Editor Manual / Frame Loop (Engine.Run) / Built-in Components / Developer Reference | — |
| インスペクターのコンポーネントの右クリック | Remove Component / Open Reference | Open Manual を足した（そのコンポーネントの説明へ飛ぶ） | — |
| エディターの起動オプション | — | `--open-help <場所|->`（マニュアルを開いて始める） | — |
| エディターのフォルダ | — | exe の横に `Docs/Manual/index.html` / `Docs/Reference/index.html`、`Microsoft.Web.WebView2.*.dll`、`runtimes/*/native/WebView2Loader.dll` | — |
| `%LOCALAPPDATA%\Tsumugi Engine\Editor\WebView2` | — | ヘルプの窓のキャッシュ（消しても次に開いた時に作り直す） | — |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、何も出ないことを確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v3.0.0.0)` で開く（v2.8.0.0 以前も残っているので、版の選択で戻せます）
4. Help > Editor Manual（`Ctrl+F1`）でマニュアルが開くことを確かめる
5. 書き出したゲームは書き出し直さなくてよい（ランタイムは同じ）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# エディター拡張が Ctrl+F1 を使っていないか
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue | Select-String -Pattern 'ImGuiKey\.F1\b' | ForEach-Object { "[editor : Ctrl+F1 now opens the manual] $($_.Path):$($_.LineNumber)" }
# この PC に WebView2 Runtime があるか (無い時はヘルプがブラウザで開く)
$wv = 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'HKCU:\Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
if (-not ($wv | Where-Object { (Get-ItemProperty $_ -ErrorAction SilentlyContinue).pv })) { "[pc : WebView2 Runtime not found - help opens in the default browser]" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **ヘルプの窓**（`HelpBrowser`）: WebView2 の別の窓。戻る / 進む / Editor Manual / Developer Reference / ブラウザで開く。外のリンクはいつものブラウザで開く
- **Editor Manual**（`Docs/Manual/index.html`）:
  - エディターの使い方 : 窓ごとの操作、再生と編集、道具の窓、メニューの一覧、ショートカット、プロジェクトのファイルと拡張子、スクリプトの書き方
  - 毎フレームの流れ : `Engine.Run()` の 15 の段の図と表、固定の時間刻み（物理）、Behaviour の呼ばれる順、再生中と編集中の違い、シーンの読み込みの時、描画パスの順（Forward / Deferred / ポストエフェクトの差し込む所）、どこに書けばよいか、例外 / バックグラウンド
  - 組み込みのコンポーネント 24 個 : 手で書いた使い方と、ソースから作った欄の表（型 / 既定の値 / 範囲 / ツールチップ / コメント。168 欄）。検索つき
- **Developer Reference** : 今までの `Docs/Reference/index.html` をエディターから開ける。「ヘルプの HTML / エディターのマニュアル (v3.0)」の節を足した
- **Script Reference** は変えていない

詳しくは `Docs/Reference/index.html`（「ヘルプの HTML / エディターのマニュアル (v3.0)」）と `.claud/log/v3.0.0.0_editor_manual_2026-11-30.txt`。

---

## 5. 変更したファイル（v2.8.0.0 → v3.0.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（`CSharp_console/Project` のファイルは変えていません）。
Package では `Editor/TsumugiEngine_v3.0.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

変更なし。

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/HelpBrowser.cs` |
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.Help.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs` / `EditorApp.Edit.cs` / `Inspector.cs` / `Program.cs` / `EditorTest.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/GameEngine.Editor.csproj`（WebView2 の NuGet、Docs のコピー） |
| 変更 | `CSharp_console/Engine.props`（3.0.0.0） |
| 追加 | `Docs/Manual/make_manual.py` / `Docs/Manual/template.html` / `Docs/Manual/index.html`（生成） |
| 変更 | `Docs/Reference/template.html` / `Docs/Reference/index.html`（生成） |
| 追加 | `.claud/log/v3.0.0.0_editor_manual_2026-11-30.txt` / `.claud/rereasenote/rereasenote_v3.0.0.0.md` |
