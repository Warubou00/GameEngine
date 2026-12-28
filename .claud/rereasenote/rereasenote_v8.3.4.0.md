# Tsumugi Engine v8.3.4.0 リリースノート

- 前の版 : v8.3.3.0（develop `c6142dd`）
- この版 : v8.3.4.0（ブランチ `fix/spawn-material`）
- 日付 : 2026-12-29
- **不具合の修正 : 再生中に置いた物が、最初の 1 フレームだけ白く描かれた**（弾や魔法を出すたびに白い箱が光る）
  - 原因 : マテリアルと影の印を、描画オブジェクトを作る前に送っていたので、作ったばかりの物には次のフレームまで付かなかった
  - 直し : 作った後に送る。無効 → 有効にした物も同じ
- **不具合の修正 : UI のイベントやエディターの操作で置いた物が、1 フレームだけ原点に描かれた**
  - 原因 : その時はまだ行列が計算されていない。直し : 行列ができる次のフレームに描き始める

---

## 1. アップグレードできるか（結論）

**v8.3.3.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.3.4.0 で開けます。** ファイルの形は変わりません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / シェーダー / `.meta` / ProjectSettings.json / Library | 変わらない |
| `Update` / `LateUpdate` などで置いた物 | 置いたフレームから、正しいマテリアル / 影 / レイヤー / アウトラインで出る |
| UI のイベント（クリックなど）で置いた物 | 次のフレームから出る（以前は 1 フレームだけ原点に出てから、正しい場所へ移った） |
| ゲームのコード | 変わらない。白い箱を隠すために最初の 1 フレームを大きさ 0 にしているコードは、そのままでも動く（要らなくなる） |
| 書き出したゲーム | 直すには v8.3.4.0 で Build Game し直す |
| Package | `Package/Editor/TsumugiEngine_v8.3.4.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- UI のイベントの中で物を置き、次のフレームの頭で `MeshRenderer.IsCreated` が true だと決めているコードがあれば、もう 1 フレーム待ってください。

確認の結果 : エディターの全テスト 1653 / 5。失敗は、前からある sprites の 1 件、音の位置の 1 件（`audio` だけで 3 回やり直して全部 26 / 0。1 回目の全テストでも PASS）、書き出したゲームとの比べの 3 件（食い違ったのは自由カメラ（FreeCamera）だけで、テスト中のキー / マウスの入力が原因と見ている。物理やほかの物の誤差は 0。落ちるシーンは回ごとに変わる）。`spawn-material` は 6 / 0（直す前は 3 / 3）。SampleProject の写しの toon_demo で、1 コマの白い箱が 6 回 → 0 回（420 コマ、隠すための工夫を外した状態）。 Package のエディターで `spawn-material` 6 / 0、`help` 18 / 0。

---

## 3. 確認用スクリプト（PowerShell）

```powershell
# プロジェクトのフォルダを入れて実行する。IsCreated を見ているスクリプトを出す (上の 2 に当たるか見る所)
$p = 'D:\TumugiEngineProject\PazzleGame\PazzleGame'
Get-ChildItem "$p\Assets" -Recurse -Filter *.cs -ErrorAction SilentlyContinue |
    Select-String -Pattern '\.IsCreated\b' | ForEach-Object { "$($_.Path):$($_.LineNumber) : $($_.Line.Trim())" }
"$p -> v8.3.4.0 にそのまま上げてよい (上に行が出た時は、その所を見る)"
```

---

## 4. 変わったファイル（`git diff --name-status c6142dd fix/spawn-material`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `CSharp_console/GameEngine.Runtime/Systems/RenderSyncSystem.cs` | 作った後に設定を送る。行列の無い物は次のフレームに作る |
| M | `CSharp_console/GameEngine.Runtime/Components/MeshRenderer.cs` | コメントだけ |
| A | `CSharp_console/GameEngine.Editor/EditorTest.SpawnMaterial.cs` | テスト `spawn-material` |
| M | `CSharp_console/GameEngine.Editor/EditorTest.cs` | テストを足した |
| M | `CSharp_console/Engine.props` | 版を 8.3.4.0 に（履歴） |
| M | `Docs/Reference/template.html`、`Docs/Reference/index.html` | 描画オブジェクトを作る順番 |
| M | `Docs/Manual/index.html` | 版の表示 |
| A | `.claud/rereasenote/rereasenote_v8.3.4.0.md` | このファイル |
| A | `.claud/log/v8.3.4.0_spawn_material_2026-12-29.txt` | 作業の記録 |

消したファイル : 無し
