# Tsumugi Engine v8.3.2.0 リリースノート

- 前の版 : v8.3.1.0（develop `6a9d61a`）
- この版 : v8.3.2.0（ブランチ `fix/particle-ambient`）
- 日付 : 2026-12-28
- **不具合の修正 : Render Path = Forward で SSAO を付けると、粒（GPU パーティクル / VFX）の後ろにある普通のマテリアルの物が透けて見える**
  - 対象 : アルファで重ねる粒（煙など）、光を受ける粒、自分のシェーダーの粒、不透明のメッシュの粒。加算の光る粒は関係ない
  - 原因 : 粒が環境光の描画先に触らなかったので、隠した物の環境光が残り、粒の上に足されていた（v8.3.1.0 で直した自分のシェーダーの不具合と同じ仕組み）
  - 直し : 粒も、覆った分だけ環境光を消す（`1 - α` 倍）。半分の解像度で描く時も同じ

---

## 1. アップグレードできるか（結論）

**v8.3.1.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.3.2.0 で開けます。** ファイルの形は変わりません。`.vfx.json` もシェーダーも書き直しは要りません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / `.vfx.json` / `.hlsl` / `.meta` / ProjectSettings.json | 変わらない |
| Forward + SSAO のカメラ | 煙などの後ろが透けなくなる（その分、煙が濃く、暗く見える所がある。それが正しい絵） |
| Deferred / SSAO 無しの Forward | 変わらない |
| ゲームのコード | 変わらない。`RenderPipeline.DrawParticles` に省略できる引数 `ambient` を足した（自分のパイプラインで環境光を分けて描いている時だけ渡す） |
| 書き出したゲーム | 直すには v8.3.2.0 で Build Game し直す |
| Package | `Package/Editor/TsumugiEngine_v8.3.2.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- **Forward + SSAO で、煙などの濃さを見ながら調整したエフェクト** : 透けて足されていた光が無くなるので、濃さや色を見直してください。
- **歪みの粒（Blend = Distortion）** : 前の版と同じです。Forward + SSAO では、ライトの光だけがずれ、環境光はずれません。

確認の結果 : エディターの全テスト 1651 / 1（失敗は前からある sprites の 1 件）。Package のエディター + SampleProject で `particle-ambient` 7 / 0、`customshader-ambient` 6 / 0。

---

## 3. 確認用スクリプト（PowerShell）

```powershell
# プロジェクトのフォルダを入れて実行する。粒があり、SSAO が有効なシーンを出す (見つかった時だけ、見た目を確かめる)
$p = 'D:\TumugiEngineProject\PazzleGame\PazzleGame'
$scene = @(Get-ChildItem "$p\Assets" -Recurse -Filter *.scene.json -ErrorAction SilentlyContinue | Where-Object {
    $t = Get-Content $_.FullName -Raw
    $t -match '"GameEngine\.(VisualEffect|ParticleEmitter)"' -and $t -match '"Ssao"\s*:\s*\{[^}]*"Enabled"\s*:\s*true' })
"$p : 粒と SSAO のあるシーン $($scene.Count)  -> v8.3.2.0 にそのまま上げてよい"
if ($scene.Count) { '見た目を確かめるシーン :'; $scene.FullName }
```

コードから粒を出している時は、ここには出ません。

---

## 4. 変わったファイル（`git diff --name-status 6a9d61a fix/particle-ambient`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `RHI/Source/Shader/particleDraw.shader` | GPU パーティクルが環境光を消す値も書く |
| M | `RHI/Source/Shader/vfxDraw.shader` | VFX の粒（四角 / リボン / メッシュ / 光 / 自分のシェーダー）も同じ |
| M | `RHI/Source/Shader/postProcess.shader` | 半分の解像度の粒を重ねるパスも同じ |
| M | `CSharp_console/GameEngine.Runtime/Rendering/RenderPipeline.cs` | `DrawParticles` に `ambient`。Forward + SSAO が渡す |
| M | `CSharp_console/GameEngine.Editor/EditorTest.cs`、`EditorTest.CustomAmbient.cs` | テスト `particle-ambient` |
| M | `CSharp_console/Engine.props` | 版を 8.3.2.0 に（履歴に 1 行） |
| M | `Docs/Manual/template.html`、`Docs/Manual/index.html` | 「SSAO と粒」 |
| M | `Docs/Reference/template.html`、`Docs/Reference/index.html` | 粒と環境光の仕組み |
| A | `.claud/rereasenote/rereasenote_v8.3.2.0.md` | このファイル |
| A | `.claud/log/v8.3.2.0_particle_ambient_2026-12-28.txt` | 作業の記録 |

消したファイル : 無し
