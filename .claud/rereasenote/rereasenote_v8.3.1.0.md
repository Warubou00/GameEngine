# Tsumugi Engine v8.3.1.0 リリースノート

- 前の版 : v8.3.0.0（develop `1ae1957`）
- この版 : v8.3.1.0（ブランチ `fix/custom-ambient`）
- 日付 : 2026-12-28
- **不具合の修正 : Render Path = Forward で SSAO を付けると、自分のシェーダー（`.hlsl`）の物の後ろにある普通のマテリアルの物が透けて見える**
  - 原因 : Forward + SSAO は環境光を別の描画先に描き、最後に「環境光 × 遮蔽」を足す。自分のシェーダーはその描画先に触らなかったので、
    隠した物の環境光が残り、手前の物の上に足されていた
  - 直し : 自分のシェーダーと輪郭線（`@outline`）も、覆った分だけ環境光を消す（不透明 = 0 / アルファ・乗算済み = `1 - α` 倍 / 加算 = そのまま）

---

## 1. アップグレードできるか（結論）

**v8.3.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.3.1.0 で開けます。** ファイルの形は変わりません。`.hlsl` もマテリアルも書き直しは要りません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / FBX / `.meta` / ProjectSettings.json | 変わらない |
| `.hlsl`（自分のシェーダー） | 書き直し不要。`Surface()` / `Outline()` の書き方は同じ |
| Forward + SSAO のカメラ | 自分のシェーダーの物の後ろが透けなくなる（その分、前より暗く見える所がある。それが正しい絵） |
| Deferred / SSAO 無しの Forward | 変わらない |
| ゲームのコード | 変わらない（公開の型 / メンバーは同じ） |
| 書き出したゲーム | 直すには v8.3.1.0 で Build Game し直す |
| Package | `Package/Editor/TsumugiEngine_v8.3.1.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- **Forward + SSAO で、自分のシェーダーの色を見ながら調整した物** : 透けて足されていた環境光が無くなるので、暗く見えることがあります。色を見直してください。
- **透けるのを避けるために SSAO を切っていたカメラ** : 付け直せます。
- **半透明の自分のシェーダー** : `Surface()` が返す A の分だけ、後ろの環境光を隠します。A に色の透け具合と違う値を返している物は見直してください。
- **まだ残っている所** : アルファで重ねる粒（煙などの VFX）は環境光を隠しません。Forward + SSAO では後ろの物が少し明るく透けます（前の版と同じ）。

確認の結果 : エディターの全テスト 1645 / 1（失敗は前からある sprites の 1 件）。Package のエディター + SampleProject で `customshader-ambient` 6 / 0、`girl-stage` 8 / 0。

---

## 3. 確認用スクリプト（PowerShell）

```powershell
# プロジェクトのフォルダを入れて実行する。自分のシェーダーと、SSAO が有効なシーンを出す (どちらもある時だけ、見た目を確かめる)
$p = 'D:\TumugiEngineProject\PazzleGame\PazzleGame'
$hlsl  = @(Get-ChildItem "$p\Assets" -Recurse -Filter *.hlsl -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '*.posteffect.hlsl' })
$scene = @(Get-ChildItem "$p\Assets" -Recurse -Filter *.scene.json -ErrorAction SilentlyContinue | Where-Object { (Get-Content $_.FullName -Raw) -match '"Ssao(\.Enabled)?"\s*:\s*(\{[^}]*"Enabled"\s*:\s*)?true' })
"$p : hlsl $($hlsl.Count), SSAO のシーン $($scene.Count)  -> v8.3.1.0 にそのまま上げてよい"
if ($hlsl.Count -and $scene.Count) { '見た目を確かめるシーン :'; $scene.FullName }
```

---

## 4. 変わったファイル（`git diff --name-status 1ae1957 fix/custom-ambient`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `CSharp_console/GameEngine.Runtime/Assets/ShaderAsset.cs` | `PSCustom` / `PSCustomOutline` が環境光を消す値も返す |
| M | `RHI/Source/DirectX12/RHIObject/Pipeline.cpp` | 自分のシェーダー / 輪郭線の PSO の 2 枚目のブレンド |
| M | `CSharp_console/GameEngine.Runtime/Rendering/RenderPipeline.cs` | コメントだけ |
| M | `CSharp_console/GameEngine.Editor/EditorTest.cs` | テストの入口 |
| A | `CSharp_console/GameEngine.Editor/EditorTest.CustomAmbient.cs` | テスト `customshader-ambient` / 撮影 `customshader-ambient-view` |
| M | `CSharp_console/Engine.props` | 版を 8.3.1.0 に（履歴に 1 行） |
| M | `Docs/Manual/template.html`、`Docs/Manual/index.html` | 「SSAO と自分のシェーダー」 |
| M | `Docs/Reference/template.html`、`Docs/Reference/index.html` | Forward + SSAO の環境光の仕組み |
| A | `.claud/rereasenote/rereasenote_v8.3.1.0.md` | このファイル |
| A | `.claud/log/v8.3.1.0_custom_ambient_2026-12-28.txt` | 作業の記録 |

消したファイル : 無し
