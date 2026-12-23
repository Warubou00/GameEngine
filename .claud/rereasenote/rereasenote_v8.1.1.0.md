# Tsumugi Engine v8.1.1.0 リリースノート

- 前の版 : v8.1.0.0（develop `0b87333`）
- この版 : v8.1.1.0（ブランチ `fix/meshclusters-hash`）
- 日付 : 2026-12-24
- **不具合の修正 : 大きなモデルのあるシーンが開けない（ランチャーから開くとスプラッシュ画面の「Texture load」で止まる）**
  - v7.8.0.0（ST5、塊のカリング）から。大きなモデル（曲げない物、2000 三角形から）を読む時の「塊（クラスター）作り」が、
    三角形の数の 2 乗に近い時間になっていた。SampleProject の `toon_demo` の武器（`weapon.mod.fbx`、48 万 5 千三角形）で終わらなかった
  - 原因 : 辺 → 三角形の辞書のキー `a << 32 | b`（ulong）の既定のハッシュは `上 32 bit ^ 下 32 bit = a ^ b`。
    番号の近い頂点の辺（ほとんどの辺）が小さな値に集まり、辞書がぶつかり続けていた
  - 直し : 値をよく混ぜるハッシュ（`MixedKey`）を使う。離れた小さな島を足す時に、使った三角形を飛ばす（Morton 順の次の空き）

| モデル | v8.1.0.0 | v8.1.1.0 |
|---|---|---|
| weapon.mod.fbx（485,462 三角形） | 400 秒待っても終わらない | 0.4〜0.8 秒 |
| Girl.mod.fbx（311,051 三角形） | 27.5 秒 | 0.24 秒 |
| Tomimi.mod.fbx（173,175 三角形） | 6.2 秒 | 0.16 秒 |
| toon_demo.scene.json を開く | 終わらない | 4.9〜5.6 秒 |

---

## 1. アップグレードできるか（結論）

**v8.1.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.1.1.0 で開けます。** ファイルの形、塊の結果、絵は変わりません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / FBX / `.meta` / ProjectSettings.json | 変わらない |
| `Library/Clusters/*.clusters` | 変わらない（同じ塊を作る。今のキャッシュはそのまま使える。消しても作り直す） |
| ゲームのコード | 変わらない（公開の型 / メンバーは同じ。`MeshClusters.Build` の結果も同じ） |
| 書き出したゲーム | Player の `GameEngine.Runtime.dll` が新しくなるだけ |
| Package | `Package/Editor/TsumugiEngine_v8.1.1.0/` を足した（前の版も残す） |

### 既存のプロジェクトの確認結果（2026-12-24、下のスクリプト）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | そのまま上げてよい（`.mod.fbx` 0、`Library/Clusters` 0） |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | そのまま上げてよい（`.mod.fbx` 0、`Library/Clusters` 0） |
| `CSharp_console/Project` | そのまま（`.mod.fbx` 5、`Library/Clusters` 200） |
| `Package/Project/SampleProject` | そのまま。`toon_demo` が開けるようになる（`.mod.fbx` 12、`Library/Clusters` 3） |

v8.1.0.0 以前で開けていたシーンは、そのまま開けます（大きなモデルがあれば、前より速く開きます）。
v8.1.0.0 で開けなかったシーン（大きなモデルのあるシーン）は、v8.1.1.0 で開けます。

---

## 2. 確認が必要な所

- 無し。動きの違いは塊作りの時間だけです。
- 確認 : エディターテスト `cluster` 18 / 0、`stageimport` 25 / 0。Package の v8.1.1.0 で SampleProject（前回のシーン = toon_demo）が開き、エディターの窓が出る。

---

## 3. 確認用スクリプト（PowerShell）

```powershell
# プロジェクトのフォルダを入れて実行する。大きなモデル (.mod.fbx) と塊のキャッシュの数を出す (どちらも上げてよい。参考)
$p = 'D:\TumugiEngineProject\PazzleGame\PazzleGame'
$fbx = @(Get-ChildItem "$p\Assets" -Recurse -Filter *.mod.fbx -ErrorAction SilentlyContinue).Count
$cl  = @(Get-ChildItem "$p\Library\Clusters" -Filter *.clusters -ErrorAction SilentlyContinue).Count
"$p : mod.fbx $fbx, Library/Clusters $cl  -> v8.1.1.0 にそのまま上げてよい"
```

---

## 4. 変わったファイル（`git diff --name-status 0b87333 fix/meshclusters-hash`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `CSharp_console/GameEngine.Runtime/Assets/MeshClusters.cs` | 辺の辞書のハッシュ（`MixedKey`）、島を探す時に使った三角形を飛ばす |
| M | `CSharp_console/Engine.props` | 版を 8.1.1.0 に（履歴に 1 行） |
| A | `.claud/rereasenote/rereasenote_v8.1.1.0.md` | このファイル |
| A | `.claud/log/v8.1.1.0_meshclusters_hash_2026-12-24.txt` | 作業の記録 |

消したファイル : 無し
