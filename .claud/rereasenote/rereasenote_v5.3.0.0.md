# Tsumugi Engine v5.3.0.0 リリースノート

- 前の版 : v5.2.0.0（develop `01bbf6e`）
- この版 : v5.3.0.0（ブランチ `feature/v53-vfx-vx3`。`feature/v52-vfx-vx2` の作業ツリーの上で作った）
- 日付 : 2026-12-06
- **v6.0 VFX の 3 段目（VX3）: Mesh / Ribbon / Trail / Beam**。粒の描き方 **Type**（Sprite / **Ribbon** / **Mesh**）、動いた跡に残る**軌跡**（PerDistance + Ribbon）、
  端の点まで並べる形 **Beam**（区切り / 揺れ）、描き方ごとの並べ方、見本の**剣の軌跡と稲妻**を足した（設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v5.2.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.3.0.0 で開けます。** `.vfx.json` の形の版は 1 のまま（無い値は既定 = 今までどおり Sprite）で、今までの VFX の見た目は変わりません。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `VfxRenderType` / `VfxRibbonFacing` / `VfxRibbonUV` / `VfxMeshOrientation` / `VfxBeamSpace`、または `VfxSwing` / `VfxLightning`（とその System） | 名前がぶつかる（ビルドのエラー）。後の 2 つは見本の `Scripts/VfxDemo.cs` を書いた時だけ |
| `Scripts/VfxDemo.cs`、`Assets/Scenes/vfx_trail_beam.scene.json`、`Assets/Samples/Vfx/SwordTrail・Lightning・Debris.vfx.json` | 同じ名前の自分のファイルがある | **Assets > Create VFX Samples** を押すと見本で上書きされる（押さなければ何もしない） |
| ゲームのコードの `Graphics.Vfx.VisibleCount` | 読んでいる | v5.3 からスプライトの粒の数だけ（リボン / メッシュの粒は入らない。今までの VFX は全部スプライトなので同じ値） |
| `.vfx.json` を v5.3 で保存した後に v5.2 以前で開く | — | 新しい値（Type など）は読み飛ばされ、リボン / メッシュ / ビームは普通の粒に見える（戻す時だけの注意） |
| C++ の DLL（RHI / Renderer） | — | 変わった（`VfxEmitterData` が 256 → 272 バイト、`Renderer_SetVfxMeshes`。古い DLL と混ぜない） |

### 既存のプロジェクトの確認結果（2026-12-06）

| プロジェクト | 名前の重複 / 上書きされるファイル / VisibleCount | 判定 |
|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `VfxRender` : `Type`（`VfxRenderType` Sprite / Ribbon / Mesh）、`RibbonFacing`（`VfxRibbonFacing` Camera / EmitterX / EmitterY / EmitterZ）、`RibbonUV`（`VfxRibbonUV` Stretch / Repeat）、`RibbonTilePoints`、`RibbonMaxPoints`、`Mesh`、`SubMesh`、`MeshOrientation`（`VfxMeshOrientation` Random / Velocity / Up）、`Unlit`
- `VfxBlend.Opaque`（メッシュだけ）、`VfxShape.Beam` と `VfxInitialize` の `BeamEnd` / `BeamSpace`（`VfxBeamSpace` Local / World）/ `BeamSegments`（1〜255）/ `BeamJitter`
- `Graphics.Vfx.RibbonSlots` / `MeshTypes`
- C++ : `VfxEmitterData` の `RenderType` / `RibbonBase` / `RibbonShift` / `RenderExtra`（272 バイト）、`VfxMeshRange`、`VfxFrameSettings.RibbonSlots`、`Renderer_SetVfxMeshes(models, subMeshes, count)`、シェーダーの `g_Ribbon`（u9）/ `g_MeshList`（u10）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| `Graphics.Vfx.VisibleCount` | 映った粒の数 | 映った**スプライト**の粒の数（リボン / メッシュは別） |
| VFX の描く順 | スプライトだけ | メッシュ（深度に書く）→ スプライト → リボン。メッシュが無ければ今までと同じ |
| VFX Editor | Render のモジュール名 "Render"、+ Emitter は 4 種 | "Renderer"（Type / Mesh / リボンの値）、+ Emitter に Trail / Beam / Debris、Shape に Beam の値、問題の赤（無いメッシュ / Beam のパラメーター / メッシュでない Opaque） |
| VFX Profiler | — | リボンの点の枠 / メッシュの種類 |
| Assets > Create VFX Samples | 焚き火 | 焚き火 + 剣の軌跡 / 稲妻 / 破片と `vfx_trail_beam` のシーン、`Scripts/VfxDemo.cs`。`Campfire.vfx.json` は新しい値（既定）を含めて書き直す（見た目は同じ） |
| テスト（`--editor-test`） | — | 区画 `vfx-render` を全体に入れた（撮影 `vfx-render-view`、3 つ続けて `vfx-all`）。`vfx-editor` の片付けで「保存しますか」を答えるようにした（置いた物が次の区画に残っていた） |

### 2-3. できていない所（正直に）

- リボンは 1 つのエミッターの中だけでつながる。ねじれ（向きの回転）は無し。点は全部で 65536 個まで
- メッシュの粒は種類が同時に 4 つまで、粒は 65536 個まで。半透明のメッシュ同士は並べない。光は簡単な上からの光だけ（本当の光は VX4）
- ビームの端の点は 1 つ（枝は別のエミッターで作る。見本の Lightning は Bolt と Branch の 2 つ）
- 光を受ける粒 / 歪み（VX4）、自分のモジュール（VX5）… はまだ

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.3.0.0)` で開く（v5.2.0.0 以前も残っているので、版の選択で戻せます）
4. 見本を見る時は Assets > Create VFX Samples の後、`Assets/Scenes/vfx_trail_beam.scene.json` を開いて再生

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v5.3 で増えた型と同じ名前の自分の型 (GameEngine : VfxRenderType / VfxRibbonFacing / VfxRibbonUV / VfxMeshOrientation / VfxBeamSpace、見本の Scripts/VfxDemo.cs : VfxSwing / VfxLightning とその System)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Where-Object { $_.Name -ne 'VfxDemo.cs' } |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(VfxRenderType|VfxRibbonFacing|VfxRibbonUV|VfxMeshOrientation|VfxBeamSpace|VfxSwing|VfxSwingSystem|VfxLightning|VfxLightningSystem)\b' |
  ForEach-Object { "[script : same name as a v5.3 type] $($_.Path):$($_.LineNumber)" }
# Assets > Create VFX Samples が書き直すファイル (中身が違えば上書き)
foreach ($f in 'Scripts/VfxDemo.cs', 'Assets/Scenes/vfx_trail_beam.scene.json', 'Assets/Samples/Vfx/SwordTrail.vfx.json', 'Assets/Samples/Vfx/Lightning.vfx.json', 'Assets/Samples/Vfx/Debris.vfx.json') {
  if (Test-Path $f) { "[file : rewritten by Assets > Create VFX Samples] $f" }
}
# Graphics.Vfx.VisibleCount を読むコード (v5.3 からスプライトの数だけ。リボン / メッシュの粒は入らない)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern 'Vfx\.VisibleCount' |
  ForEach-Object { "[script : VisibleCount now counts sprites only] $($_.Path):$($_.LineNumber)" }
"check done"
```

`check done` だけが出れば、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、見本のファイルが出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **Ribbon** : 同じエミッターの粒を生まれた順に帯でつなぐ。向き（カメラ / エミッターの軸）、UV（帯全体 / 点ごとの繰り返し）、幅 = Size、色 = 粒の色
- **Trail** : Spawn の PerDistance + Ribbon で動いた跡の帯（止まっている間は出ない）
- **Beam** : 始めから BeamEnd までの粒の列（区切り / 揺れ、Local / World、Vector3 のパラメーターで的を動かせる）
- **Mesh** : 粒ごとにモデル（builtin とプロジェクトのモデル、SubMesh）、向き（Random / Velocity / Up）、Unlit、Opaque（シーンの深度と前後が正しい）
- 見本 : 剣の軌跡（SwordTrail）、コイルの稲妻（Lightning）、破片（Debris）、シーン `vfx_trail_beam`

### 計測（RTX 2070 の PC、Release、`vfx-bench`、同じプロジェクトの写し、交互に 2 回ずつ）

| 項目 | v5.2.0.0（Package） CPU / GPU 更新 / 描画 | v5.3.0.0 CPU / GPU 更新 / 描画 |
|---|---|---|
| 焚き火 100 個（エミッター 400） | 0.12〜0.13 / 0.072〜0.076 / 0.030〜0.031 ms | 0.13 / 0.076〜0.077 / 0.031〜0.032 ms |
| 焚き火 1000 個（エミッター 4000） | 1.06〜1.33 / 0.280〜0.302 / 0.089〜0.090 ms | 1.33〜1.37 / 0.282〜0.286 / **0.102** ms |
| 20 万粒（ノイズ、加算） | 0.01 / 0.170〜0.172 / 0.149〜0.150 ms | 0.01 / 0.175〜0.176 / 0.150 ms |
| 20 万粒（Alpha、並べ替え） | 0.01 / 0.342〜0.344 / 0.153〜0.154 ms | 0.01 / 0.346〜0.347 / 0.154〜0.155 ms |
| 稲妻 200 個（リボン 2 本 + 光、エミッター 600、新） | — | 0.23〜0.25 / 0.047〜0.051 / 0.045 ms |
| メッシュの粒 4 万個（Cube、Opaque、新） | — | 0.01 / 0.055〜0.056 / 0.913〜0.915 ms |
| エディターの全体のテスト（--editor-test） | — | pass 1248 / fail 1（`[sprites] a ray hits the sprite quad` : v5.0 から同じプロジェクトで落ちる前からの物。直していない） |

v5.3 の 1 回目は写しのプロジェクトを初めて開いた時の物が残っていた（エミッター 800）ので外し、3 回目を足した（v5.2 は 3 回、v5.3 は 2 回）。
エミッターの多い時の描画が +0.012 ms（4000 エミッターで 13 %）。20 万粒 1 エミッターでは差が無いので、エミッターの値が 256 → 272 バイトになった（並びが 256 の倍数でなくなった）読みの分と見ている。今までの VFX の見た目 / 数は同じ。

---

## 5. 変更したファイル（v5.2.0.0 → v5.3.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

見本のプロジェクト（`CSharp_console/Project`、Package の SampleProject）: 追加 `Assets/Samples/Vfx/SwordTrail.vfx.json` / `Lightning.vfx.json` / `Debris.vfx.json`（と .meta）、`Assets/Scenes/vfx_trail_beam.scene.json`（と .meta）、`Scripts/VfxDemo.cs`。変更 `Assets/Samples/Vfx/Campfire.vfx.json`（新しい値の既定を書いただけ）。
Package では `Editor/TsumugiEngine_v5.3.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `RHI/Source/Shader/vfxSim.shader` / `vfxDraw.shader` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h`、`RHI/Source/RenderHardwareInterface.h/.cpp`、`RHI/Source/DirectX12/RHIObject/CommandContext.h` / `CommandContext_Vfx.cpp` / `Pipeline.h/.cpp` |
| 変更 | `Renderer/Source/rendererDll.cpp` / `sceneRenderer.h/.cpp` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` / `Assets/VisualEffectAsset.cs` / `Systems/VisualEffectSystem.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.VfxRender.cs`、`CSharp_console/Project/Scripts/VfxDemo.cs`（エディターに埋め込み） |
| 変更 | `CSharp_console/GameEngine.Editor/VfxEditor.cs` / `VfxEditor.Draw.cs` / `VfxWidgets.cs` / `VfxProfiler.cs` / `VfxSamples.cs` / `EditorApp.cs` / `EditorTest.cs` / `EditorTest.Vfx.cs` / `EditorTest.VfxEditor.cs` / `GameEngine.Editor.csproj` |
| 変更 | `CSharp_console/Engine.props`（5.3.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v5.3.0.0_vfx_vx3_2026-12-06.txt` / `.claud/rereasenote/rereasenote_v5.3.0.0.md` |
