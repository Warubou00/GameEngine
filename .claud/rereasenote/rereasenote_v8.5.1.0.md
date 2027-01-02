# Tsumugi Engine v8.5.1.0 リリースノート

- 前の版 : v8.5.0.0（develop `e5a467e`）
- この版 : v8.5.1.0（ブランチ `fix/load-hitches-heaven`）
- 日付 : 2027-01-02
- **非同期の読み込みの間に残っていたカクつきを直した**
  - 原因 : FBX のモデルを作るたびに、使う画像を読み直していた。地形の塊（24 個）と LOD は全部同じ画像なので、同じ物を 100 回以上読み、GPU のメモリーにもその数だけ置いていた
  - 直し : `Renderer_CreateModel` のモデルは、同じファイルの画像を 1 枚だけ共有する。その 1 枚も、`LoadSceneAsync` の間に別のスレッドでデコードする

計った値（ActionGame の書き出したゲーム。RTX 2070。門に入ってから画面が白くなるまでの、一番長いコマ）:

| 場面 | 前 | 後 |
|---|---|---|
| 修練場 → 天使界 | 76 ms（40 ms 前後のコマが 24 回続く） | 25 ms 以下（物を作る分は 11 ms） |
| 草原 → 天使界 | 36 ms（1 回） | 25 ms 以下（18 ms） |

---

## 1. アップグレードできるか（結論）

**v8.5.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.5.1.0 で開けます。** シーン、マテリアル、ゲームのコード、Library への影響は無い。書き出したゲームは、v8.5.1.0 で Build Game し直すと直る。

## 2. 確認が必要な所

- 無し。画像のファイルが変わった時は、今までどおり新しい物を読みます。

## 3. 変わったファイル（`git diff --name-status e5a467e`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `Renderer/Source/sceneRenderer.cpp`、`.h`、`rendererDll.cpp` | モデルの画像の共有、`Renderer_HoldModelTexture`、`Renderer_ReleaseModelTexture` |
| M | `CSharp_console/GameEngine.Runtime/Assets/AssetPreparation.cs`、`Native/NativeMethods.cs` | モデルの画像も先にデコードする |
| M | `CSharp_console/GameEngine.Editor/EditorTest.Scenes.cs` | `scenes-copies` にテストを 1 つ足す |
| M | `CSharp_console/Engine.props` | 版を 8.5.1.0 に（履歴） |
| M | `Docs/Manual/index.html`、`Docs/Reference/index.html` | 版の表示 |
| A | `.claud/rereasenote/rereasenote_v8.5.1.0.md`、`.claud/log/v8.5.1.0_model_textures_2027-01-02.txt` | このファイルと作業の記録 |

消したファイル : 無し

## 4. 確認

エンジンのテスト : `scenes-copies` 6 / 0、`scenes-animator` 2 / 0、`scenes` 83 / 0、`build-assets` 8 / 0、`spawn-material` 6 / 0（合格 / 不合格）。エディターの全テストは動かしていない。
