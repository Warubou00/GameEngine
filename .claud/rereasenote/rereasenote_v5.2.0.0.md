# Tsumugi Engine v5.2.0.0 リリースノート

- 前の版 : v5.1.0.0（develop `bcde5b4`）
- この版 : v5.2.0.0（ブランチ `feature/v51-vfx-vx1` の作業ツリーの上で作った。develop へのマージ前）
- 日付 : 2026-12-06
- **v6.0 VFX の 2 段目（VX2）: VFX Editor**。VFX（`.vfx.json`）を窓で作る **VFX Editor**（エミッターの列 / モジュールのスタック / 値 / パラメーター / 自動保存 / 窓の中の元に戻す）、
  曲線とグラデーションの部品、この窓だけに出す**プレビュー**（止める / 1 フレーム / 速さ / ループ / 種 / 熱の色 / 形の線）、シーンビューの形の線と ▶ / ■ / ↺、**VFX Profiler** を足した
  （設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v5.1.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.2.0.0 で開けます。** `.vfx.json` の形は v5.1 と同じ（版 1）で、VFX の無いシーンの描画も変わりません。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `VfxEffectInfo`、またはエディター拡張で `VfxEditor` / `VfxModule` | `using GameEngine;` / `using GameEngine.Editor;` のコードで名前がぶつかる（ビルドのエラー） |
| `Assets/**/*.vfx.json` | VFX Editor で開いて値を変えた | 0.75 秒後に自動で保存される（JSON は v5.1 と同じ書き方で書き直される） |
| ゲームのコードの `Profiler.PassTimingEnabled` | 自分で切り替えている | VFX Profiler を開いている間はエディターが毎フレーム true にする（GPU Usage の窓と同じ） |
| C++ の DLL（RHI / Renderer） | — | 変わった（`Renderer_SetVfxPreview` と、エミッターの値の Flags の 2 つの印を足した。古い DLL と混ぜない） |

### 既存のプロジェクトの確認結果（2026-12-06）

| プロジェクト | EditorVersion | 名前の重複 / .vfx.json / PassTimingEnabled | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `Vfx.PlayPreview(asset, view, position, seed)`（PreviewScene の窓だけに描く。`Vfx.PlayingCount` / `StopAll` / 再生の始まり・終わりの対象外。使い終わったら `handle.RemovePreview()`）、`Vfx.GetEffects(list)` と `VfxEffectInfo`
- `VfxHandle` : `Restart` / `Time` / `IsPlaying` / `GetEmitterAliveCounts` / `SetPreviewTime(speed, paused)` / `StepPreview(frames)` / `RemovePreview`
- `PreviewScene` : `ViewMatrix` / `ProjectionMatrix`、`ShowVfx` / `VfxDebugMode` / `VfxFloorY`
- エディター（`GameEngine.Editor`）: `VfxEditor`（状態と操作）/ `VfxModule`
- C++ : `Renderer_SetVfxPreview(VfxPreviewView*)`（160 バイト）、エミッターの Flags `VFX_EMITTER_PREVIEW`（16）/ `VFX_EMITTER_TIME_SCALE`（32、上 16 bit に half の倍率）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Project で `.vfx.json` をダブルクリック | 何もしない | VFX Editor で開く |
| メニュー | — | View > **VFX Editor**、View > Analysis > **VFX Profiler** |
| Inspector（VFX のアセット / Visual Effect） | — | **Open in VFX Editor** / **Edit** のボタン |
| シーンビュー | — | Visual Effect の物を選ぶと、出す形の線と左下の ▶ / ■ / ↺ / Edit と状態 |
| `vfxSim.shader` / `vfxDraw.shader` | 全体の dt / 全部の粒を描く | エミッターごとの dt（プレビューだけ倍率あり）、プレビューの粒はシーンに描かない（シーンの見た目と数は同じ） |
| CommandContext の DrawPreview | 定数 [0,256) / 線 256〜 | 定数 [0,256) / VFX のフレーム [256,512) / 線 512〜 |
| `ProfilerWindows` | GPU Usage の窓の時だけパスの GPU の時間を計る | VFX Profiler を開いている時も計る（`ExtraPassTiming`） |
| テスト（`--editor-test`） | — | 区画 `vfx-editor` を全体に入れた。区画 `vfx` の「焚き火が動く」は例外の数を区画の始めから数える（前の区画のわざと出す例外で全体のテストだけ落ちていた） |

### 2-3. できていない所（正直に）

- 設計にあった「粒の読み戻しの表」と範囲の箱（bounds）は作っていない（数 / 時間 / エミッターごとの数 / 熱の色 / Profiler の表で見る）
- 曲線の部品は VFX だけ（カットシーンの曲線の窓は今までのまま）。グラデーションは色と透明を同じ点で持つ（別々の点にはできない）
- プレビューは床の面とだけ当たる（シーンの物とは当たらない）。プレビューの窓は同時に 1 つ。光の向きの操作は無い（VFX の粒は光を受けない）
- 再生中にゲームを一時停止している間は、プレビューも止まる（GPU の dt が 0 になるため）
- 再生中の変更は保存しない（止めるとファイルの値に戻る。v5.1 の Inspector と同じ）
- Mesh / Ribbon（VX3）、光 / 歪み（VX4）、自分のモジュール（VX5）… はまだ

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.2.0.0)` で開く（v5.1.0.0 以前も残っているので、版の選択で戻せます）
4. VFX を作る時は Project で `.vfx.json` をダブルクリック（見本は Assets > Create VFX Samples の Campfire.vfx.json）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v5.2 で増えた型と同じ名前の自分の型 (GameEngine : VfxEffectInfo / GameEngine.Editor : VfxEditor / VfxModule)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(VfxEffectInfo|VfxEditor|VfxModule)\b' |
  ForEach-Object { "[script : same name as a v5.2 type] $($_.Path):$($_.LineNumber)" }
# .vfx.json (VFX Editor が開くと 0.75 秒後に自動で保存する = 書き直される)
Get-ChildItem Assets -Recurse -Filter *.vfx.json -ErrorAction SilentlyContinue |
  ForEach-Object { "[asset : rewritten by VFX Editor's auto-save when edited] $($_.FullName)" }
# ゲームのコードが Profiler.PassTimingEnabled を自分で切り替えている (VFX Profiler を開いている間はエディターが毎フレーム true にする)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern 'PassTimingEnabled' |
  ForEach-Object { "[script : PassTimingEnabled is set by the editor while VFX Profiler is open] $($_.Path):$($_.LineNumber)" }
"check done"
```

`check done` だけが出れば、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、見本の Campfire.vfx.json が出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **VFX Editor** : 上にパラメーター、左にエミッターの列とモジュールのスタック（Spawn 青 / Initialize 緑 / Update 黄 / Render 桃、切れるモジュールはチェックと + Module、問題は赤）、右に値（▼ でパラメーターに結ぶ、曲線とグラデーションの部品）、下にプレビュー
- 元に戻す / やり直す（Ctrl+Z / Ctrl+Y、窓の中だけ）、自動保存（0.75 秒、Ctrl+S ですぐ）、エミッターの見本の形（Empty / Fire / Smoke / Sparks）
- **プレビュー** : シーンと別の窓。‖ / ▶ / 1 フレーム / ↺ / 速さ 0.1〜4 / ループ / 種（同じ種なら同じ動き）/ **Heat**（重なりの熱の色）/ 形の線 / 格子、床で跳ねる
- **シーンビュー** : 選んだ Visual Effect の形の線と ▶ / ■ / ↺ / Edit
- **VFX Profiler** : 粒 / 容量 / 映った数 / エミッター / CPU / GPU 更新・描画とグラフ、エフェクトの表（行で持ち主を選ぶ）

### 計測（RTX 2070 の PC、Release、`vfx-bench`、同じプロジェクトの写し、交互に 2 回ずつ）

| 項目 | v5.1.0.0（Package） CPU / GPU 更新 / 描画 | v5.2.0.0 CPU / GPU 更新 / 描画 |
|---|---|---|
| 焚き火 100 個（エミッター 400） | 0.12 / 0.072〜0.074 / 0.030 ms | 0.12〜0.14 / 0.075〜0.076 / 0.030 ms |
| 焚き火 1000 個（エミッター 4000） | 1.31〜1.38 / 0.272〜0.274 / 0.088 ms | 1.40〜1.45 / 0.282〜0.288 / 0.089 ms |
| 20 万粒（ノイズ、加算） | 0.01 / 0.170〜0.171 / 0.148 ms | 0.01 / 0.170〜0.172 / 0.148 ms |
| 20 万粒（Alpha、並べ替え） | 0.01 / 0.342〜0.343 / 0.153 ms | 0.01 / 0.340〜0.342 / 0.153 ms |
| エディターの全体のテスト（--editor-test） | — | pass 1237 / fail 1（`[sprites] a ray hits the sprite quad` : v5.0 の Package でも同じプロジェクトで落ちる前からの物。直していない） |

エミッターの多い時の GPU 更新が約 +0.01 ms（4 %。エミッターごとの dt とプレビューの判定）。CPU の差は揺れの中（交互の 2 回で 1.31〜1.45 ms）。

---

## 5. 変更したファイル（v5.1.0.0 → v5.2.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（`.vfx.json` の形は同じ。見本も変わらない）。Package では `Editor/TsumugiEngine_v5.2.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `RHI/Source/Shader/vfxSim.shader` / `vfxDraw.shader` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h`、`RHI/Source/RenderHardwareInterface.h/.cpp`、`RHI/Source/DirectX12/RHIObject/CommandContext.h/.cpp` / `CommandContext_Vfx.cpp` |
| 変更 | `Renderer/Source/rendererDll.cpp` / `sceneRenderer.h/.cpp` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` / `Rendering/PreviewScene.cs` / `Systems/VisualEffectSystem.cs` / `Vfx.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/VfxEditor.cs` / `VfxEditor.Draw.cs` / `VfxEditor.Preview.cs` / `VfxWidgets.cs` / `VfxProfiler.cs` / `EditorApp.VfxScene.cs` / `EditorTest.VfxEditor.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs` / `EditorApp.Edit.cs` / `Inspector.Vfx.cs` / `ProjectPanel.cs` / `ProfilerWindows.cs` / `EditorTest.cs` / `EditorTest.Vfx.cs` |
| 変更 | `CSharp_console/Engine.props`（5.2.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v5.2.0.0_vfx_vx2_2026-12-06.txt` / `.claud/rereasenote/rereasenote_v5.2.0.0.md` |
