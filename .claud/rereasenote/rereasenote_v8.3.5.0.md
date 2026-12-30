# Tsumugi Engine v8.3.5.0 リリースノート

- 前の版 : v8.3.4.0（develop `9d72f21`）
- この版 : v8.3.5.0（ブランチ `fix/build-dependencies`）
- 日付 : 2026-12-30
- **不具合の修正 : Build Game で書き出したゲームに、モデルの一部が入らないことがあった**
  - 原因 : シーンが `"Assets/….mod.fbx#ノード"` とだけ書いているモデル（guid の無い物）を、ファイルとして探していた
  - 直し : `#` の前のファイルを入れる。名前に `#` の付いたファイルは、今までどおりそのまま入る
- **不具合の修正 : `Assets` のスクリプトだけが使う物が、書き出したゲームに入らなかった**
  - 例 : `[PostEffect("Assets/….posteffect.hlsl")]` の自分のポストエフェクト、`LoadModel("Assets/…")`
  - 原因 : `Scripts` フォルダのコードしか見ていなかった。直し : `Assets` の `.cs` も見る（`Editor` フォルダは除く）

どちらもエディターでは見えるので、書き出すまで気付けない不具合でした。

---

## 1. アップグレードできるか（結論）

**v8.3.4.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.3.5.0 で開けます。** ファイルの形は変わりません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / シェーダー / `.meta` / ProjectSettings.json / Library | 変わらない |
| ゲームのコード | 変わらない |
| 書き出したゲーム | 直すには v8.3.5.0 で Build Game し直す。漏れていた物が入る分だけ大きくなる |
| Build の Warnings | `Assets` のコードに書いてある `"Assets/…"` のファイルが無い時も、注意が出るようになった |
| Package | `Package/Editor/TsumugiEngine_v8.3.5.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- `Assets` のコードに `"Assets/…"` と書いてあるだけで入ります。使っていないスクリプトが指す物も入るので、要らないスクリプトは消してください。
- コードで名前を組み立てて読む物は、今までどおり見つけられません。`Resources` フォルダに置いてください。

確認の結果 : エディターの全テスト 1660 / 1（失敗は、前からある sprites の 1 件）。`build-assets` は 3 / 0。ActionGame（草原の地形と、自分のポストエフェクト 5 つが漏れていた）を書き出し、書き出したゲームで地形と水面の映り込みが出るのを見た。Package のエディターでも `build-assets`（本当に書き出す）5 / 0、`help` 18 / 0。
3 の確認用スクリプトの結果 : ActionGame は地形とポストエフェクトが当たる。PazzleGame は `Assets` のコードが指す画面とデータが 9 個出る（シーンからも辿れる物は前の版でも入る。v8.3.5.0 で書き出し直せば、どれも入る）。AssetCheckProject は無し。

---

## 3. 確認用スクリプト（PowerShell）

```powershell
# プロジェクトのフォルダを入れて実行する。前の版の Build Game で漏れたかもしれない物を出す
$p = 'D:\TumugiEngineProject\ActionGame'
Get-ChildItem "$p\Assets" -Recurse -Include *.scene.json, *.prefab.json |
    Select-String -Pattern '"(Assets/[^"#]+)#[^"]*"' | ForEach-Object { "モデルの部品 : $($_.Matches[0].Groups[1].Value) ($($_.Filename))" } | Sort-Object -Unique
Get-ChildItem "$p\Assets" -Recurse -Filter *.cs | Where-Object FullName -notmatch '\\Editor\\' |
    Select-String -Pattern '"(Assets/[^"]+\.[^"]+)"' | ForEach-Object { "コードが使う物 : $($_.Matches[0].Groups[1].Value) ($($_.Filename))" } | Sort-Object -Unique
"$p -> v8.3.5.0 にそのまま上げてよい (上に行が出た時は、v8.3.5.0 で Build Game し直す)"
```

---

## 4. 変わったファイル（`git diff --name-status 9d72f21 fix/build-dependencies`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `CSharp_console/GameEngine.Editor/AssetDependencies.cs` | `#` の付いたパスはファイルを探す。コードを見るフォルダに `Assets` も使えるように |
| M | `CSharp_console/GameEngine.Editor/GameBuilder.cs` | `Assets` のコードも見る |
| A | `CSharp_console/GameEngine.Editor/EditorTest.BuildAssets.cs` | テスト `build-assets` |
| M | `CSharp_console/GameEngine.Editor/EditorTest.cs` | テストを足した |
| M | `CSharp_console/GameEngine.Editor/EditorTest.BattlePlayer.cs` | テストの待ち時間（覚醒の色が消えるまで待つ） |
| M | `CSharp_console/Engine.props` | 版を 8.3.5.0 に（履歴） |
| M | `Docs/Reference/template.html`、`Docs/Reference/index.html` | 書き出しが素材を辿る決まり |
| M | `Docs/Manual/template.html`、`Docs/Manual/index.html` | Build Game に入る物、版の表示 |
| A | `.claud/rereasenote/rereasenote_v8.3.5.0.md` | このファイル |
| A | `.claud/log/v8.3.5.0_build_dependencies_2026-12-30.txt` | 作業の記録 |

消したファイル : 無し
