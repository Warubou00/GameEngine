# Tsumugi Engine v8.5.0.0 リリースノート

- 前の版 : v8.4.0.0（develop `59cd9fb`）
- この版 : v8.5.0.0（ブランチ `fix/load-hitches`）
- 日付 : 2027-01-02
- **非同期の読み込み（`LoadSceneAsync`）の間の止まりを無くした**
  - 以前 : 別のスレッドで済ませていたのは、ファイルの先読みまで。FBX の解析、アニメーションの変換、シェーダーの変換、テクスチャのデコードは、物を作る時にメインのスレッドでしていた
  - 直し : 物を作る前に、別のスレッド（1〜4 本）で済ませる（`AssetPreparation`）。メインは GPU への登録だけをする
- **初めて描く瞬間の止まりを減らした**
  - 書き出したゲームに、変換済みの自分のシェーダー、ポストエフェクト、VFX の粒のシェーダーを入れる（`BuildPreparation`）。以前は入らず、起動のたびに、初めて描く瞬間に変換していた
  - 変換済みの物が無い画像と、FBX に入っている画像も、書き出しの時に変換して入れる
  - 光を受ける粒とメッシュの粒の PSO は、粒を描き始めた時に別のスレッドで作る

計った値（ActionGame の書き出したゲーム。RTX 2070）:

| 場面 | 前 | 後 |
|---|---|---|
| 初めて炎の魔法を使った時の、一番長いコマ | 860〜914 ms | 25 ms 以下 |
| 同じ（グラフィックドライバーの記憶が無い、初めての起動） | 計っていない（粒のシェーダーを入れただけの時 536 ms） | 29 ms |
| 門に入ってからロード画面まで（天使界 → 修練場） | 783 ms | 25 ms 以下 |
| 同じ（天使界 → battle_stage） | 1380 ms | 25 ms 以下 |

シーンが切り替わる 1 コマ（ロード画面や白い画面の裏）は、まだ止まる（0.3〜2 秒）。

確認の結果 : 最後の「4. 確認」に書く。エディターの全テストは動かしていない。

---

## 1. アップグレードできるか（結論）

**v8.4.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.5.0.0 で開けます。**

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / シェーダー / `.meta` / ProjectSettings.json / Library | 変わらない |
| ゲームのコード | 変わらない |
| 書き出したゲーム | 直すには v8.5.0.0 で Build Game し直す |
| Package | `Package/Editor/TsumugiEngine_v8.5.0.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- `LoadSceneAsync` の `Progress` の進み方が変わりました（下ごしらえの分を足したため。戻ることはありません）。
- 読み込みの間、CPU を前より多く使います（コア数の半分 - 1。1〜4 本）。
- Build Game で、変換できないシェーダーがあると Warnings に出ます。ほかのシェーダーから `@include` されるだけのファイルは出ません。

---

## 3. 変わったファイル（`git diff --name-status 59cd9fb`）

| 状態 | ファイル | 内容 |
|---|---|---|
| A | `CSharp_console/GameEngine.Runtime/Assets/AssetPreparation.cs` | 別のスレッドの下ごしらえ、`ShaderPrecompiler`、`BuildPreparation` |
| M | `CSharp_console/GameEngine.Runtime/Assets/Model.cs`、`SharedTexture.cs`、`ShaderAsset.cs` | 下ごしらえの結果を使う |
| M | `CSharp_console/GameEngine.Runtime/Scenes/SceneManager.cs`、`SceneManager.Async.cs`、`Serialization/SceneSerializer.cs`、`Engine.cs` | 下ごしらえを待ってから物を作る、参照を集める |
| M | `CSharp_console/GameEngine.Runtime/Rendering/PostProcessing/ShaderPostEffect.cs` | 書き出しの時に変換する |
| M | `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` | 下の入口 |
| M | `Renderer/Source/rendererDll.cpp`、`sceneRenderer.cpp`、`sceneRenderer.h` | `Renderer_PrecompileShader`、`Renderer_DecodeTexture`、`Renderer_CreateDecodedTexture`、`Renderer_ReleaseDecodedTexture` |
| M | `RHI/Source/Public/rhi.h`、`rhiTypes.h`、`RHI/Source/RenderHardwareInterface.cpp`、`.h` | 同じ |
| M | `RHI/Source/Shader/shaderCompiler.cpp`、`.h` | キャッシュを別の名前で書いてから改名する（同時に書いても壊れない） |
| M | `RHI/Source/DirectX12/RHIObject/Pipeline.cpp`、`.h`、`CommandContext_Vfx.cpp` | シェーダーを先に変換する、粒の PSO を先に作る |
| M | `CSharp_console/GameEngine.Editor/GameBuilder.cs` | 変換済みのシェーダーと画像を入れる |
| M | `CSharp_console/GameEngine.Editor/EditorTest.BuildAssets.cs` | テストを 2 つ足す |
| M | `CSharp_console/Engine.props` | 版を 8.5.0.0 に（履歴） |
| M | `Docs/Manual/template.html`、`Docs/Manual/index.html`、`Docs/Reference/index.html` | 説明、版の表示 |
| A | `.claud/rereasenote/rereasenote_v8.5.0.0.md` | このファイル |
| A | `.claud/log/v8.5.0.0_load_hitches_2027-01-02.txt` | 作業の記録 |

消したファイル : 無し

---

## 4. 確認

- エンジンのテスト : `build-assets` 8 / 0、`scenes` 82 / 0、`scenes-copies` 5 / 0、`scenes-animator` 2 / 0、`live-image` 6 / 0、`customshader2` 17 / 0、`spawn-material` 6 / 0（合格 / 不合格）
- ActionGame を書き出したゲームで、上の表の 3 か所を計った
