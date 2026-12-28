# Tsumugi Engine v8.3.3.0 リリースノート

- 前の版 : v8.3.2.0（develop `a23423c`）
- この版 : v8.3.3.0（ブランチ `fix/draw-slots`）
- 日付 : 2026-12-28
- **不具合の修正 : 草や木が多いシーンで、一部の物が描かれないことがあった**（Console に `Too many draws`）
  - 原因 : 塊のカリング（v7.8）が、1 フレームの描画の枠（65,536 個）を前から順に使い切り、後ろの物と自分のシェーダーの物が入らなかった
  - 直し : 先に全部の物の枠を 1 個ずつ取り、塊には余りだけを使う。足りない時は、塊の多い大きなメッシュ（地形など）から配り、残りは塊に分けずに描く（絵は同じ）
- **不具合の修正 : 枠をほぼ使い切った時、描画の引数が最大 126 個、隣の領域へはみ出すことがあった**
- 計測 : Profiler の値 `Draw slots used`（使った枠）と `Draws skipped`（描けなかった物の数）。Console の警告にも数を出す

---

## 1. アップグレードできるか（結論）

**v8.3.2.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.3.3.0 で開けます。** ファイルの形は変わりません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / シェーダー / `.meta` / ProjectSettings.json / `Library/Clusters` | 変わらない |
| 枠が足りていたシーン | 変わらない（塊の分け方も同じ） |
| 枠が足りなかったシーン | 描かれなかった物が出る。小さなメッシュが塊に分かれず、描く三角形が増えることがある |
| 物の数だけで 65,408 個を超えるシーン | 入らない物は、前の版と同じく描かれない（普通のマテリアルの物の上限は 65,536 → 65,408 個） |
| ゲームのコード | 変わらない |
| 書き出したゲーム | 直すには v8.3.3.0 で Build Game し直す |
| Package | `Package/Editor/TsumugiEngine_v8.3.3.0/` を足した（前の版も残す） |

---

## 2. 確認が必要な所

- ありません。Console に `Too many draws : N objects are not drawn` が出る時は、物の数そのものが上限を超えています。物を減らすか、まとめてください。

確認の結果 : エディターの全テスト 1652 / 1（失敗は前からある sprites の 1 件）。Package のエディター + SampleProject で `girl-stage-pad` 13 / 0、`cluster` 19 / 0、`customshader-ambient` 6 / 0。

---

## 3. 確認用スクリプト（PowerShell）

```powershell
# プロジェクトのフォルダを入れて実行する。1 つのシーンに MeshRenderer が 1000 個以上ある物を出す (前の版で描かれない物があったかもしれないシーン)
$p = 'D:\TumugiEngineProject\PazzleGame\PazzleGame'
Get-ChildItem "$p\Assets" -Recurse -Filter *.scene.json -ErrorAction SilentlyContinue | ForEach-Object {
    $n = [regex]::Matches((Get-Content $_.FullName -Raw), '"GameEngine\.MeshRenderer"').Count
    if ($n -ge 1000) { "$n 個 : $($_.FullName)" }
}
"$p -> v8.3.3.0 にそのまま上げてよい"
```

---

## 4. 変わったファイル（`git diff --name-status a23423c fix/draw-slots`）

| 状態 | ファイル | 内容 |
|---|---|---|
| M | `RHI/Source/DirectX12/RHIObject/CommandContext.cpp`、`CommandContext.h` | 枠の配り方（`reserveClusterSlots` / `MAX_BATCH_SLOTS`）、描けなかった数 |
| M | `RHI/Source/Profiler/frameStats.h`、`RHI/Source/RenderHardwareInterface.cpp` | `Draw slots used` / `Draws skipped` |
| M | `CSharp_console/GameEngine.Editor/EditorTest.Clusters.cs` | テスト `cluster` に、枠が足りない時 |
| M | `CSharp_console/GameEngine.Editor/EditorTest.cs`、`EditorTest.GirlStage.cs` | テスト `girl-stage-pad`（SampleProject の toon_stage をゲームパッドで動かす） |
| M | `CSharp_console/Engine.props` | 版を 8.3.3.0 に（履歴） |
| M | `Docs/Manual/template.html`、`Docs/Manual/index.html` | 「描画の枠」 |
| M | `Docs/Reference/template.html`、`Docs/Reference/index.html` | 枠の配り方 |
| A | `.claud/rereasenote/rereasenote_v8.3.3.0.md` | このファイル |
| A | `.claud/log/v8.3.3.0_draw_slots_2026-12-28.txt` | 作業の記録 |

消したファイル : 無し
