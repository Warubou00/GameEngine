# Tsumugi Engine v6.0.1.0 リリースノート

- 前の版 : v6.0.0.0（develop `1548bff`）
- この版 : v6.0.1.0（ブランチ `feature/v601-fbx-blender-skin`）
- 日付 : 2026-12-08
- **Blender で書き出した FBX のスキンメッシュが崩れる不具合の修正**。Blender の FBX の書き出しは、スキンのクラスタの `Transform` に
  「メッシュ × 骨⁻¹」（逆バインド行列そのもの）を書く。エンジンは `Transform` を FBX SDK の定義どおり「メッシュの世界の行列」として
  `Transform × TransformLink⁻¹` を逆バインド行列にしていたので、骨の逆行列が 2 回掛かって形が崩れていた（腕が羽のように伸びる等）。
  外のライブラリは使っていない。C++ / シェーダー / ファイルの形は変えていない

---

## 1. アップグレードできるか（結論）

**v6.0.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.0.1.0 で開けます。**
変わるのは **Blender の形のスキン（`.mod.fbx`）を読んだ時の曲げ方だけ** です。FBX SDK の形（Maya などや、エンジンの見本 Arm）は今までと同じ計算です。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| スキンのある `.mod.fbx`（Blender で書き出した物） | 今まで崩れて見えていた | 正しく曲がるようになる（崩れた見た目に合わせて骨や位置を直していたら、直す前に戻す） |
| スキンのある `.mod.fbx`（Maya / FBX SDK / エンジンの見本） | — | 変わらない |
| スキンの無い `.mod.fbx` / `.skl.fbx` / `.anm.fbx` | — | 変わらない |
| ゲームのコード / シーン / C++ の DLL / シェーダー | — | 変わらない |

見分け方 : クラスタの `Transform` がメッシュのノードの世界の行列と違い、「メッシュの世界の行列 × TransformLink⁻¹」と同じ（誤差 1e-4 × 値の大きさ）なら Blender の形として `Transform` をそのまま逆バインド行列に使う。それ以外は今までどおり。

### 既存のプロジェクトの確認結果（2026-12-08。スキンのクラスタを 1 つずつ数えた）

| プロジェクト | スキンのある .mod.fbx | 判定 |
|---|---|---|
| `D:\TumugiEngineProject\PazzleGame` | なし（.mod.fbx が無い） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck` | なし（.mod.fbx が無い） | **そのまま上げてよい** |
| `CSharp_console/Project`（見本） | `Samples/Fbx/Arm.mod.fbx`（SDK の形 3 / Blender の形 0） | 変わらない |
| `Package/Project/SampleProject` | `Arm.mod.fbx`（SDK 3 / Blender 0）、`Models/fbx/sampleGirl/Girl.mod.fbx`（SDK 0 / **Blender 21**） | Girl だけ正しく曲がるようになる |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- エンジン（GameEngine）: なし（`FbxModelImporter` の private の関数 `nearlyEqual` を足しただけ）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Blender の形のスキンの逆バインド行列 | `C⁻¹ × Transform × TransformLink⁻¹ × C`（骨の逆行列が 2 回） | `C⁻¹ × Transform × C` |
| 見本 SampleProject（Package の中） | — | シーン `Assets/Scenes/fbx_girl.scene.json`（光 / カメラ / 地面 / Girl。Animator = Girl.skl.fbx + Girl.anm.fbx、骨 22、Mesh_0_Lite に SkinnedMesh。ゲームの再生で歩く） |

### 2-3. できていない所（正直に）

- Blender の形の見分けは数値で比べている。メッシュを骨と同じ所に置いた（TransformLink が単位行列でメッシュも原点）などで 2 つの形が同じ値になる時は、今までの計算を使う（その時はどちらでも同じ結果）
- Girl のマテリアルは書き出しに入っていた画像 1 枚（Image_0）だけ。metallic / roughness / normal の画像は使っていない（今までのマテリアルの仕組みのまま）

---

## 3. アップグレードの手順

1. ランチャーで版 6.0.1.0 を選んでプロジェクトを開く（6.0.0.0 のエディターも Package に残してある）
2. Blender で書き出したスキンの `.mod.fbx` があれば、シーンで形が正しいか見る

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

- `CSharp_console/GameEngine.Runtime/Assets/Fbx/FbxModelImporter.cs` : `importSkin` で Blender の形を見分ける、`nearlyEqual`
- `CSharp_console/Engine.props` : 版 6.0.1.0 と履歴
- `Docs/Manual/index.html` / `Docs/Reference/index.html` : 版の表示を作り直しただけ (make_manual.py / make_reference.py)

### テスト

- 全体 (`--editor-test`、Release) : 1351 / 1 (sprites は前から。v6.0.0.0 と同じ)

### 足したファイル（リポジトリ）

- `.claud/rereasenote/rereasenote_v6.0.1.0.md`（これ）
- `.claud/log/v6.0.1.0_fbx_blender_skin_2026-12-08.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v6.0.1.0/`（前の版のフォルダは残す）
- `Package/Project/SampleProject/Assets/Scenes/fbx_girl.scene.json`（と .meta）

### 消したファイル

- なし
