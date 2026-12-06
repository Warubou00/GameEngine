# Tsumugi Engine v5.4.0.0 リリースノート

- 前の版 : v5.3.0.0（develop `d48de08`）
- この版 : v5.4.0.0（ブランチ `feature/v54-vfx-vx4`。`feature/v53-vfx-vx3` の作業ツリーの上で作った）
- 日付 : 2026-12-06
- **v6.0 VFX の 4 段目（VX4）: 光 / 歪み / ShaderGraph の粒**。粒が**シーンのライトと影を受ける**（Lighting = Lit、法線マップ、裏の光）、**明るさ Intensity**（HDR）、
  後ろの画面をずらす **Blend = Distortion**（陽炎 / 衝撃波）、ShaderGraph で粒を描く **Render.Shader** と **Particle ノード**、見本の**光る煙 / 衝撃波 / 光の玉**を足した
  （設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v5.3.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.4.0.0 で開けます。** `.vfx.json` の形の版は 1 のまま（無い値は既定 = Unlit / Intensity 1 / Shader なし）で、今までの VFX の見た目は変わりません。歪みの粒が無いフレームは描画のパスも今までと同じです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `VfxLighting` | 名前がぶつかる（ビルドのエラー） |
| 自分の描画パス（`RenderPipeline` を継いだ物） | `DrawVfxDistortion` という名前のメンバーがある | 基の物を隠す（警告）。基の `DrawParticles` は歪みの粒がある時だけ歪みのパスを足す |
| 自分のシェーダー（`Assets/**/*.hlsl`） | `_initShaderParams` / `ParticleColor` などの名前を自分で使っている | `SurfaceInput` に `ParticleColor` / `ParticleAge` / `ParticleRandom` / `ParticleSize` / `ParticleVelocity` / `ParticleCorner` が増え、生成コードに `_initShaderParams()` が増えた。マテリアルでは ParticleColor = 1、他は 0 |
| `Assets/Samples/Vfx/Smoke.png` / `SmokeNormal.png` / `LitSmoke.vfx.json` / `Shockwave.vfx.json` / `MagicOrbs.vfx.json` / `ParticleGlow.shadergraph.json`、`Assets/Scenes/vfx_lit_distortion.scene.json` | 同じ名前の自分のファイルがある | **Assets > Create VFX Samples** を押すと見本で上書きされる（押さなければ何もしない） |
| `.vfx.json` を v5.4 で保存した後に v5.3 以前で開く | — | 新しい値（Lighting など）は読み飛ばされ、光 / 歪み / 自分のシェーダーの粒は普通の粒に見える。`Blend: "Distortion"` は読めない（戻す時だけの注意） |
| C++ の DLL（RHI / Renderer） | — | 変わった（`VfxFrameSettings.DrawFlags` / `Time`、`Renderer_SetVfxShader`、命令 16 `DrawVfxDistortion`。古い DLL と混ぜない） |

### 既存のプロジェクトの確認結果（2026-12-06）

| プロジェクト | 名前の重複 / 上書きされるファイル / シェーダーの名前 | 判定 |
|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 該当なし（`check done` だけ） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 該当なし（`check done` だけ） | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `VfxRender` : `Lighting`（`VfxLighting` Unlit / Lit）、`NormalMap`、`LightWrap`（0〜1）、`Intensity`（0〜1000）、`DistortionStrength`（0〜16）、`Shader`（`.shadergraph.json` / `.hlsl`）
- `VfxBlend.Distortion`（Sprite / Ribbon だけ）
- `Graphics.Vfx.LitActive` / `DistortionActive` / `ShaderSlots`
- `RenderCommandBuffer.DrawVfxDistortion(source)`、`RenderPipeline.DrawVfxDistortion(cmd, hdr, settings)`（protected）
- ShaderGraph のノード **Particle**（Input : Color / RGB / Alpha / Age / Random / Size / Velocity / Corner）、`SurfaceInput.Particle*`
- C++ : `VfxFrameSettings.DrawFlags`（`VFX_DRAW_LIT` / `VFX_DRAW_DISTORTION`）/ `Time`、`RenderCommandType::DrawVfxDistortion`（16）、`MAX_VFX_SHADERS`（16）/ `MAX_VFX_SHADER_PARAMS`（64）、`Renderer_SetVfxShader(slot, customShader, params, count)`、`VfxEmitterData.RenderExtra` の下 16 bit（v5.3 では予備）

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 描画パス | 粒の後は何もしない | 歪みの粒がある時だけ、粒の後に "VFX Distortion"（HDR を写して、ずらした写しを描く。いつも元の解像度） |
| Lit の Mesh の粒（v5.3 は Lit の欄が無かった） | 上からの決まった光 | `Lighting = Lit` の時だけシーンのライト / 影。既定（Unlit）は今までと同じ上からの光 |
| VFX Editor の Renderer | Type / Texture / Blend / … | + Intensity / Lighting / Normal Map / Light Wrap / Shader / Distortion Strength、問題の赤（無い法線マップ / 無いシェーダー / Mesh の Distortion） |
| VFX Editor のプレビュー | 窓のフレームの定数は先頭 256 バイト | 全部（ライト 0 個、影なし）。光を受ける粒は窓の決まった光で描く |
| Assets > Create VFX Samples | 焚き火 / 剣の軌跡 / 稲妻 / 破片 | + 光る煙 / 衝撃波 / 光の玉と `vfx_lit_distortion` のシーン。今までの見本の `.vfx.json` は新しい値（既定）を含めて書き直す（見た目は同じ） |
| テスト（`--editor-test`） | — | 区画 `vfx-look` を全体に入れた（撮影 `vfx-look-view`、`vfx-all` にも）。`vfx-bench` に光る煙 / 衝撃波 / 光の玉 200 個ずつ（描画の時間に "VFX Distortion" も足す） |

### 2-3. できていない所（正直に）

- 光は**ピクセルごと**だけ（設計の「頂点ごと」の軽い光は作っていない）。影は主の平行光源だけ（点 / スポットの影は受けない）
- 歪みと自分のシェーダーは、描く粒の一覧をパスごとにもう一度描く（違う粒は頂点シェーダーで消す）。歪みのパス 1 回 + 使っているシェーダーの数だけ、映った粒の数に比例して重くなる
- 自分のシェーダーのパラメーターは既定の値だけ（エミッターごとに変える欄はまだ無い）。Mesh の粒には付けられない。同時に 16 種類まで
- 歪みは Mesh では描かない。プレビューの窓では歪みの粒は描かない（シーンだけ）
- 自分のモジュール（VX5）、衝突の深め（VX6）… はまだ

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.4.0.0)` で開く（v5.3.0.0 以前も残っているので、版の選択で戻せます）
4. 見本を見る時は Assets > Create VFX Samples の後、`Assets/Scenes/vfx_lit_distortion.scene.json` を開いて再生

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v5.4 で増えた型と同じ名前の自分の型 (GameEngine : VfxLighting)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(VfxLighting)\b' |
  ForEach-Object { "[script : same name as a v5.4 type] $($_.Path):$($_.LineNumber)" }
# 自分の描画パスの DrawVfxDistortion (RenderPipeline に同じ名前の物が増えた)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\bDrawVfxDistortion\b' |
  ForEach-Object { "[script : DrawVfxDistortion is now a RenderPipeline / RenderCommandBuffer member] $($_.Path):$($_.LineNumber)" }
# 自分のシェーダー (.hlsl) の中の、v5.4 で SurfaceInput / 生成コードに増えた名前
Get-ChildItem Assets -Recurse -Include *.hlsl -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(_initShaderParams|ParticleColor|ParticleAge|ParticleRandom|ParticleSize|ParticleVelocity|ParticleCorner)\b' |
  ForEach-Object { "[shader : name used by v5.4 SurfaceInput] $($_.Path):$($_.LineNumber)" }
# Assets > Create VFX Samples が書き直すファイル (v5.4 で増えた物。中身が違えば上書き)
foreach ($f in 'Assets/Samples/Vfx/Smoke.png', 'Assets/Samples/Vfx/SmokeNormal.png', 'Assets/Samples/Vfx/LitSmoke.vfx.json', 'Assets/Samples/Vfx/Shockwave.vfx.json',
               'Assets/Samples/Vfx/MagicOrbs.vfx.json', 'Assets/Samples/Vfx/ParticleGlow.shadergraph.json', 'Assets/Scenes/vfx_lit_distortion.scene.json') {
  if (Test-Path $f) { "[file : rewritten by Assets > Create VFX Samples] $f" }
}
"check done"
```

`check done` だけが出れば、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、見本のファイルが出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **Lit** : シーンの平行光源 / 点 / スポット（クラスター）と主の平行光源の影を受ける。法線マップ（コマ送り / FrameBlend も効く）、無い時は丸みのある形、裏の光（LightWrap）
- **Intensity** : 色に掛ける HDR の明るさ（ブルームで光る）
- **Distortion** : 後ろの画面をずらす（法線マップ / SoftCircle のレンズ / Ring の輪）。強さ × 色の a
- **Shader** : ShaderGraph / .hlsl の Surface で粒を描く。Particle ノードで粒の色 / 寿命 / 乱数 / 大きさ / 速度 / 四角の位置
- 見本 : 光る煙（LitSmoke。柱の影と根元の火の色を受ける）、衝撃波（Shockwave。歪みの輪 + 光 + 陽炎）、光の玉（MagicOrbs + ParticleGlow のグラフ）、シーン `vfx_lit_distortion`

### 計測（RTX 2070 の PC、Release、`vfx-bench`、同じプロジェクトの写し、温めの 1 回の後に交互に 2 回ずつ）

| 項目 | v5.3.0.0（Package） CPU / GPU 更新 / 描画 | v5.4.0.0 CPU / GPU 更新 / 描画 |
|---|---|---|
| 焚き火 100 個（エミッター 400） | 0.10 / 0.078〜0.079 / 0.031〜0.032 ms | 0.11 / 0.078〜0.080 / 0.032 ms |
| 焚き火 1000 個（エミッター 4000） | 1.17〜1.21 / 0.277 / 0.102 ms | 1.15〜1.63 / 0.280〜0.281 / 0.103〜0.104 ms |
| 20 万粒（ノイズ、加算） | 0.005 / 0.174 / 0.148〜0.150 ms | 0.005〜0.006 / 0.176 / 0.150 ms |
| 20 万粒（Alpha、並べ替え） | 0.005 / 0.350〜0.354 / 0.154〜0.156 ms | 0.005 / 0.348〜0.351 / 0.156 ms |
| 稲妻 200 個（リボン） | 0.20 / 0.053 / 0.045 ms | 0.20〜0.23 / 0.054〜0.055 / 0.045〜0.046 ms |
| メッシュの粒 4 万個 | 0.005 / 0.055 / 1.104〜1.113 ms | 0.005〜0.006 / 0.056 / 0.917〜1.114 ms |
| 光る煙 200 個（Lit + 法線マップ、約 8300 粒、新） | — | 0.08〜0.11 / 0.074 / 0.124〜0.125 ms |
| 衝撃波 200 個（歪み 2 + 加算 2、新。描画に写しと歪みのパスを含む） | — | 0.23〜0.28 / 0.083〜0.097 / 0.143 ms |
| 光の玉 200 個（ShaderGraph、約 6400 粒、新） | — | 0.12〜0.13 / 0.066〜0.079 / 0.031 ms |
| エディターの全体のテスト（--editor-test） | — | pass 1256 / fail 3 → 下の注 |

今までの VFX は差が無い（焚き火 1000 個の CPU 1.63 ms は 1 回だけの外れ。もう 1 回は 1.15 ms）。
全体のテストの fail 3 : `[sprites] a ray hits the sprite quad`（v5.0 から同じプロジェクトで落ちる前からの物。直していない）、`help : the manual was made for this version`（版を上げる前にマニュアルを作っていた。作り直して `help` だけで pass 18 / fail 0）、`[audio] the first LowPass / HighPass rebuilds the voice at the same position`（時間の揺れ。`audio` だけで pass 26 / fail 0）。

---

## 5. 変更したファイル（v5.3.0.0 → v5.4.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

見本のプロジェクト（`CSharp_console/Project`、Package の SampleProject）: 追加 `Assets/Samples/Vfx/Smoke.png` / `SmokeNormal.png` / `LitSmoke.vfx.json` / `Shockwave.vfx.json` / `MagicOrbs.vfx.json` / `ParticleGlow.shadergraph.json`（と .meta）、`Assets/Scenes/vfx_lit_distortion.scene.json`（と .meta）。変更 `Assets/Samples/Vfx/Campfire.vfx.json` / `SwordTrail.vfx.json` / `Lightning.vfx.json` / `Debris.vfx.json`（新しい値の既定を書いただけ）。
Package では `Editor/TsumugiEngine_v5.4.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `RHI/Source/Shader/vfxSim.shader` / `vfxDraw.shader` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h`、`RHI/Source/RenderHardwareInterface.h/.cpp`、`RHI/Source/DirectX12/RHIObject/CommandContext.h` / `CommandContext.cpp` / `CommandContext_Vfx.cpp` / `Pipeline.h/.cpp` |
| 変更 | `Renderer/Source/rendererDll.cpp` / `sceneRenderer.h/.cpp` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` / `Assets/VisualEffectAsset.cs` / `Assets/ShaderAsset.cs` / `Assets/ShaderGraph.cs` / `Systems/VisualEffectSystem.cs` / `Rendering/RenderPipeline.cs` / `Rendering/RenderCommandBuffer.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.VfxLook.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/VfxEditor.cs` / `VfxEditor.Draw.cs` / `VfxSamples.cs` / `EditorTest.cs` / `EditorTest.Vfx.cs` |
| 変更 | `CSharp_console/Engine.props`（5.4.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v5.4.0.0_vfx_vx4_2026-12-06.txt` / `.claud/rereasenote/rereasenote_v5.4.0.0.md` |
