# Tsumugi Engine v8.3.7.0 リリースノート

- 前の版 : v8.3.6.0（develop `1ffb999`）
- この版 : v8.3.7.0（ブランチ `fix/async-animator`）
- 日付 : 2027-01-02
- **不具合の修正 : `LoadSceneAsync` で読んだキャラクターが、T ポーズのまま動かないことがあった**
  - 原因 : 非同期の読み込みは、物を何フレームかに分けて作る。その途中で `Animator` が骨を探し、まだ作られていない骨を「無い」と覚えたままにした。後から `Clip` を替えると結び直すので、同じ動きのままの物だけが固まった
  - 直し : 無効なシーン（読み込みの途中を含む）の `Animator` は飛ばす。シーンが有効になってから骨を探す

確認の結果 : 新しいテスト `scenes-animator` は、直す前は不合格（骨 0 / 8）、直した後は合格（8 / 8、同期の読み込みと同じ姿勢）。エディターの全テストは動かしていない。

---

## 1. アップグレードできるか（結論）

**v8.3.6.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.3.7.0 で開けます。** ファイルの形は変わりません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / シェーダー / `.meta` / ProjectSettings.json / Library | 変わらない |
| ゲームのコード | 変わらない |
| 書き出したゲーム | 直すには v8.3.7.0 で Build Game し直す |
| Package | `Package/Editor/TsumugiEngine_v8.3.7.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- 足して読んだシーンを無効にしている間、その中の `Animator` の時間は進まなくなりました（以前は、見えないまま進んでいました）。

---

## 3. 変わったファイル（`git diff --name-status 1ffb999 fix/async-animator`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `CSharp_console/GameEngine.Runtime/Systems/AnimationSystem.cs` | 無効なシーンの物を飛ばす |
| M | `CSharp_console/GameEngine.Editor/EditorTest.Scenes.cs`、`EditorTest.cs` | テスト `scenes-animator` |
| M | `CSharp_console/Engine.props` | 版を 8.3.7.0 に（履歴） |
| M | `Docs/Manual/template.html`、`Docs/Manual/index.html`、`Docs/Reference/index.html` | 非同期の読み込みの説明、版の表示 |
| A | `.claud/rereasenote/rereasenote_v8.3.7.0.md` | このファイル |
| A | `.claud/log/v8.3.7.0_async_animator_2027-01-02.txt` | 作業の記録 |

消したファイル : 無し
