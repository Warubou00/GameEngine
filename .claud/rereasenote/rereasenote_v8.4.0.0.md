# Tsumugi Engine v8.4.0.0 リリースノート

- 前の版 : v8.3.7.0（develop `463e588`）
- この版 : v8.4.0.0（ブランチ `fix/material-instance-memory`、`feature/live-image`）
- 日付 : 2027-01-02
- **不具合の修正 : シーンをくり返し読むと GPU のメモリーが増え続け、使い切ると描画が止まった**
  - 原因 : `Material.CreateInstance` の写しが、作るたびにテクスチャを読み直し、シーンを外しても残っていた
  - 直し : 同じファイルのテクスチャは 1 枚を共有する。シーンを外す時（切り替え、`UnloadScene`、`World.Clear`）に、その物だけが使っていた写しを返す
  - 計った値（ActionGame の天使界。8 GB の GPU）: 専用メモリー 5.4 GB → 1.7 GB。読み直し 3 回で止まっていた物が、5 回くり返しても増えない
- **新しい部品 : `LiveImage`（`ULiveImage`）**
  - 1 枚の画像に並べたコマをくり返す。別のスレッドが、ゲームの窓の上に重ねた透明な窓に描くので、メインのスレッドが止まっていても動く（ロード画面のため）

確認の結果 : 新しいテスト `scenes-copies`、`live-image` と、`scenes`、`customshader2`、`spawn-material` は合格。エディターの全テストは動かしていない。

---

## 1. アップグレードできるか（結論）

**v8.3.7.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.4.0.0 で開けます。** `LiveImage` を使った `.widget.json` は、前の版では読めません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / シェーダー / `.meta` / ProjectSettings.json / Library | 変わらない |
| ゲームのコード | 変わらない（下の 2 を見る） |
| 書き出したゲーム | 直すには v8.4.0.0 で Build Game し直す |
| Package | `Package/Editor/TsumugiEngine_v8.4.0.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- シーンを外した後も、前のシーンの物から取った写しをスクリプトが持ち続けて使う時は、`Apply()` を呼ぶと作り直されます。永続シーンの物が `MeshRenderer` で使っている写しは返しません。
- `LiveImage` は、窓の絵だけを写す録画や画面写真（ゲームキャプチャー）には写りません。画面全体の録画には写ります。

---

## 3. 変わったファイル（`git diff --name-status 463e588`）

| 状態 | ファイル | 内容 |
|---|---|---|
| A | `CSharp_console/GameEngine.Runtime/Assets/SharedTexture.cs` | テクスチャの共有 |
| M | `CSharp_console/GameEngine.Runtime/Assets/Material.cs`、`Model.cs` | 共有を使う |
| M | `CSharp_console/GameEngine.Runtime/Scenes/SceneManager.cs`、`Ecs/World.cs` | 写しを返す |
| A | `CSharp_console/GameEngine.Runtime/UI/LiveImage.cs` | `ULiveImage` と重ねる窓 |
| M | `CSharp_console/GameEngine.Runtime/UI/UIManager.cs`、`UIDrawList.cs`、`Assets/AssetManager.Sprites.cs` | `ULiveImage` を集めて渡す |
| M | `CSharp_console/GameEngine.Editor/EditorApp.cs`、`WidgetDesigner.cs` | ゲームの絵を出している時だけ見せる、Palette |
| M | `CSharp_console/GameEngine.Editor/EditorTest.Scenes.cs`、`EditorTest.cs` | テスト `scenes-copies`、`live-image` |
| M | `CSharp_console/Engine.props` | 版を 8.4.0.0 に（履歴） |
| M | `Docs/Manual/template.html`、`Docs/Manual/index.html`、`Docs/Reference/index.html` | 説明、版の表示 |
| A | `.claud/rereasenote/rereasenote_v8.4.0.0.md` | このファイル |
| A | `.claud/log/v8.4.0.0_live_image_2027-01-02.txt` | 作業の記録 |

消したファイル : 無し
