# Tsumugi Engine v8.3.6.0 リリースノート

- 前の版 : v8.3.5.0（develop `c45aa2b`）
- この版 : v8.3.6.0（ブランチ `fix/player-texture-cache`）
- 日付 : 2027-01-02
- **不具合の修正 : 書き出したゲームが、起動のたびにテクスチャを変換し直していた**
  - 原因 : `Data.pak` を並べて展開するので、ファイルの日時の順番がばらばらになり、変換済みのテクスチャ（`名前.v1.dds`）が元の画像より古く見えることがあった
  - 直し : 展開したファイルの全部に、同じ日時を付ける
- **元の画像より古い変換済みのテクスチャは、書き出しに入れない**（日時をそろえると、古いことが分からなくなるため）
- **不具合の修正 : アセットのパスが長いと、書き出したゲームで読めないことがあった**
  - 原因 : 展開先の一時フォルダの名前が長く（番号 + 32 桁）、Windows の上限（260 文字）を超えた。ユーザー名の長い PC ほど起きやすい
  - 直し : フォルダの名前を 24 文字短くした

確認の結果 : 新しい版のエディターで `build-assets` 7 / 0（ActionGame の書き出しも）。ActionGame の起動で変換し直すテクスチャは 8 枚（約 6.2 秒）から 1 枚（約 0.15 秒。モデルに埋め込まれた画像）になった。エディターの全テストは動かしていない。

---

## 1. アップグレードできるか（結論）

**v8.3.5.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.3.6.0 で開けます。** ファイルの形は変わりません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / シェーダー / `.meta` / ProjectSettings.json / Library | 変わらない |
| ゲームのコード | 変わらない |
| 書き出したゲーム | 直すには v8.3.6.0 で Build Game し直す |
| Package | `Package/Editor/TsumugiEngine_v8.3.6.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- 最初のシーンが重いと、読み終わるまで窓が白いままです（前から）。ロード画面だけの小さなシーンを最初にして、`LoadSceneAsync` で次を読んでください。`Scenes.AsyncBudgetMs` を大きくすると早く終わります。

---

## 3. 確認用スクリプト（PowerShell）

```powershell
# 元の画像より古い変換済みのテクスチャを出す (出た物は書き出しに入らない。エディターで一度読むと作り直される)
$p = 'D:\TumugiEngineProject\ActionGame'
Get-ChildItem "$p\Assets" -Recurse -Filter *.v1.dds | Where-Object {
    $s = $_.FullName -replace '\.v1\.dds$', ''; (Test-Path -LiteralPath $s) -and $_.LastWriteTimeUtc -lt (Get-Item -LiteralPath $s).LastWriteTimeUtc } | ForEach-Object FullName
"$p -> v8.3.6.0 にそのまま上げてよい"
```

---

## 4. 変わったファイル（`git diff --name-status c45aa2b fix/player-texture-cache`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `CSharp_console/GameEngine.Runtime/Assets/Pak.cs` | 展開したファイルに同じ日時を付ける |
| M | `CSharp_console/GameEngine.Player/UnpackedData.cs` | 展開先のフォルダの名前を短く |
| M | `CSharp_console/GameEngine.Editor/GameBuilder.cs` | 古い変換済みのテクスチャを入れない |
| M | `CSharp_console/GameEngine.Editor/EditorTest.BuildAssets.cs` | テストを 2 つ足した |
| M | `CSharp_console/Engine.props` | 版を 8.3.6.0 に（履歴） |
| M | `Docs/Manual/template.html`、`Docs/Manual/index.html`、`Docs/Reference/index.html` | Build Game の説明、版の表示 |
| A | `.claud/rereasenote/rereasenote_v8.3.6.0.md` | このファイル |
| A | `.claud/log/v8.3.6.0_player_texture_cache_2027-01-02.txt` | 作業の記録 |

消したファイル : 無し
