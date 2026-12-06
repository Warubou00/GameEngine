# Tsumugi Engine v5.6.0.0 リリースノート

- 前の版 : v5.5.0.0（develop `9021713`）
- この版 : v5.6.0.0（ブランチ `feature/v56-vfx-vx6` にする予定。`feature/v55-vfx-vx5` の作業ツリーの上で作った）
- 日付 : 2026-12-06
- **v6.0 VFX の 6 段目（VX6）: 当たりと力**。VFX の粒が **シーンの Collider（球 / 箱 / カプセル）** と **SDF の形**（`.sdf.json`、モデルから別のスレッドで作る）に当たり、
  **力の場**（VFX Force Field : 風 / 引き寄せ / 渦）と **ベクトル場**（builtin:Flow / builtin:Curl）で流れ、**SDF の面に集まる**（Conform to SDF）。
  VFX Editor の Collision に Collide With / Friction / Particle Radius、新しいモジュール External Forces、見本の **屋根の雨** と **輪の像に集まる光** を足した
  （設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v5.5.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.6.0.0 で開けます。** `.vfx.json` の形の版は 1 のまま、`Collide` / `Forces` の無いエミッターは書き出しも同じバイト列で、
今までの粒は今までどおり深度だけに当たり、跳ね方（面に沿う速さ × 0.9）も同じです。シーンに力の場 / Collider / SDF が無ければ動き / 見た目は変わりません。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `SdfAsset` / `SdfData` / `SdfBaker` / `VfxCollide` / `VfxCollideWith` / `VfxForces` / `VfxForceField` / `VfxForceKind` / `VfxForceShape` / `VfxCollisionVolume` / `VfxVectorFields` | 名前がぶつかる（ビルドのエラー） |
| ゲームのコード | `AssetKind` を switch で全部並べている | `AssetKind.Sdf` が増えた（既定の分岐に入る） |
| `Assets/**/*.sdf.json` | 同じ拡張子の自分のファイルがある | SDF として読む（Project の "SDF" のタイル、読んだ時に別のスレッドで作る） |
| `Assets/**/*.vfx.json` | Update に `"Collide"` / `"Forces"` という自分の値を書いている | 当たり方 / 外からの力として読む |
| シーンの Collider（球 / 箱 / カプセル、トリガーでない物） | Collision の With に Colliders を入れた粒がある時だけ | 粒が当たる（今までの粒は Depth だけなので変わらない） |
| `Assets/Samples/Vfx/Rain.vfx.json` / `Statue.sdf.json` / `Cling.vfx.json`、`Assets/Scenes/vfx_collision_forces.scene.json` | 同じ名前の自分のファイルがある | **Assets > Create VFX Samples** を押すと見本で上書きされる（押さなければ何もしない） |
| `.vfx.json` を v5.6 で保存した後に v5.5 以前で開く | Collide / Forces を変えた | 読み飛ばされ、深度だけに当たる粒になる（戻す時だけの注意） |
| C++ の DLL（RHI / Renderer） | — | 変わった（VfxEmitterData 272 → 304 バイト、VFX のルートシグネチャに t5 / t6、`Renderer_SetVfxWorld` / `Renderer_SetVfxVolumes`。古い DLL と混ぜない） |
| `Library/Sdf/` | — | 新しいキャッシュのフォルダ（消しても次に読んだ時に作り直す。ゲームの書き出しで写す） |

### 既存のプロジェクトの確認結果（2026-12-06）

| プロジェクト | 名前の重複 / 読み方の変わるファイル / 上書きされるファイル | 判定 |
|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 該当なし（`check done` だけ） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 該当なし（`check done` だけ） | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `VfxUpdate.Collide`（`VfxCollide` : `With`（`VfxCollideWith` : None / Depth / Colliders / Sdf の Flags）/ `Friction` / `Radius`）
- `VfxUpdate.Forces`（`VfxForces` : `ForceFields` / `VectorField` / `VectorFieldStrength` / `VectorFieldScale` / `ConformToSdf`）
- `SdfAsset`（`Model` / `Resolution` / `Padding` / `Path` / `Data` / `Version` / `Error` / `IsBaking` / `BakeMilliseconds` / `FromCache` / `StartBake` / `Poll` / `WaitForBake` / `FromJson` / `ToJson` / `SetJson`）
- `SdfData`（`ResX` / `ResY` / `ResZ` / `Min` / `VoxelSize` / `Voxels` / `TriangleCount` / `Sample`）、`SdfBaker`（`LoadOrBake` / `Bake`）
- `AssetManager.SdfCacheFolder` / `LoadSdf` / `TryLoadSdf` / `ReloadSdf` / `SaveSdf` / `PollSdfs` / `LoadedSdfs` / `GetSdfGeometry`、`AssetKind.Sdf`
- コンポーネント `VfxForceField`（`Kind` / `Shape` / `Strength` / `Radius` / `Size` / `Falloff` / `Pull` / `AccelerationAt`）、`VfxCollisionVolume`（`Sdf`）、enum `VfxForceKind` / `VfxForceShape`
- `VfxVectorFields`（`Prefix` / `Kinds` / `Size` / `KindOf` / `Generate` / `Pack` / `Sample`）
- `Graphics.Vfx.WorldColliders` / `WorldForceFields` / `WorldVolumes` / `WorldVoxels`
- C++ : `Renderer_SetVfxWorld(data, count)` / `Renderer_SetVfxVolumes(voxels, count)`、`VfxEmitterData` の `Friction` / `CollideFlags` / `CollideRadius` / `ForceFieldScale` / `VectorField` /
  `VectorFieldStrength` / `VectorFieldScale` / `ConformStrength`（304 バイト）、`VFX_COLLIDE_DEPTH` 1 / `COLLIDERS` 2 / `SDF` 4、`MAX_VFX_COLLIDERS` 256 / `MAX_VFX_FORCE_FIELDS` 64 / `MAX_VFX_VOLUMES` 16 / `MAX_VFX_VOLUME_VOXELS` 4194304

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 粒の跳ね方 | 面に沿う速さ × 0.9 − 面の向き × Restitution | 面に沿う速さ × (1 − Friction) − 面の向き × Restitution。Friction の既定 0.1 なので**同じ** |
| 力の場 | — | どの粒も既定で × 1 受ける（External Forces の Force Fields で変える）。今までのシーンに力の場は無いので変わらない。VFX Editor のプレビューの粒は受けない |
| VFX の GPU の更新 | 力 → 抵抗 → 深度の当たり | 力の場 / ベクトル場 / 集まる → 抵抗 → 深度 → Collider → SDF。使う粒が無ければ飛ばす（力の場が無いフレームは数も読まない） |
| VisualEffectSystem | — | 使う粒がある時だけシーンの Collider / 力の場 / 体積を集めて送る（Collider は 256 個を越えたらエミッターに近い物から、体積の中身は変わった時だけ送る） |
| VFX Editor | Collision : Restitution / Lifetime Loss | + Collide With（Depth / Colliders / SDF）/ Friction / Particle Radius、新しいモジュール **External Forces**、赤（With が空 / 知らないベクトル場） |
| Project | — | Create > SDF (VFX Collision)（選んでいるモデルから）、"SDF" のタイル、ファイルが変わると作り直す |
| Inspector | — | `SdfAsset` の欄（VFX Collision Volume）、Add Component の Effects に VFX Force Field / VFX Collision Volume |
| ゲームの書き出し | — | `Library/Sdf/*.bin` を写す（書き出したゲームで作り直さない） |
| Assets > Create VFX Samples | 焚き火〜字に集まる粒 | + 屋根の雨 / 輪の像に集まる光と `vfx_collision_forces` のシーン |
| テスト（`--editor-test`） | — | 区画 `vfx-collision` を全体に入れた（撮影 `vfx-collision-view`、`vfx-all` にも）。`vfx-bench` に屋根の雨 20 個 / 像の粒 10 個 |

### 2-3. できていない所（正直に）

- 当たった時の印（イベント / 当たった所から別の粒を出す）は無い → VX7（イベントと GPU の生成）
- CompoundCollider の部品 / メッシュの Collider / トリガーには当たらない（球 / 箱 / カプセルだけ）
- ベクトル場はエンジンが作る 2 種類（builtin:Flow / builtin:Curl）だけ。3D テクスチャやファイルのベクトル場のアセットは無い
- SDF の拡大縮小は 3 つの軸の平均（形の違う拡大縮小では距離がずれる）。形が動く（スキンのメッシュ）物には使えない
- 体積は同時に 16 個（ベクトル場を含む）、中身の合計は 400 万マスまで。Collider は 256 個、力の場は 64 個
- SDF は読んだ時に別のスレッドで作る（64^3 で約 1 秒。出来るまでは当たらない / 集まらない。2 回目からは `Library/Sdf` のキャッシュ）
- 像の粒（SDF に集まる + 当たる）は粒ごとに体積を読むので、今の VFX より GPU が重い（下の計測）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.6.0.0)` で開く（v5.5.0.0 以前も残っているので、版の選択で戻せます）
4. 見本を見る時は Assets > Create VFX Samples の後、`Assets/Scenes/vfx_collision_forces.scene.json` を開いて再生

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v5.6 で増えた型と同じ名前の自分の型 (GameEngine : SdfAsset / SdfData / SdfBaker / VfxCollide / VfxCollideWith / VfxForces / VfxForceField / VfxForceKind / VfxForceShape / VfxCollisionVolume / VfxVectorFields)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(SdfAsset|SdfData|SdfBaker|VfxCollide|VfxCollideWith|VfxForces|VfxForceField|VfxForceKind|VfxForceShape|VfxCollisionVolume|VfxVectorFields)\b' |
  ForEach-Object { "[script : same name as a v5.6 type] $($_.Path):$($_.LineNumber)" }
# AssetKind を switch で全部並べているスクリプト (Sdf が増えた)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\bAssetKind\.VfxGraph\b' |
  ForEach-Object { "[script : AssetKind has a new member Sdf] $($_.Path):$($_.LineNumber)" }
# .sdf.json という名前のファイル (v5.6 から SDF として読む)
Get-ChildItem Assets -Recurse -Filter *.sdf.json -ErrorAction SilentlyContinue |
  ForEach-Object { "[file : now read as an SDF] $($_.FullName)" }
# .vfx.json の Update に "Collide" / "Forces" がある物 (v5.6 から当たり方 / 外からの力として読む)
Get-ChildItem Assets -Recurse -Filter *.vfx.json -ErrorAction SilentlyContinue |
  Select-String -Pattern '"(Collide|Forces)"\s*:' |
  ForEach-Object { "[file : Collide / Forces are now read by the VFX] $($_.Path):$($_.LineNumber)" }
# Assets > Create VFX Samples が書き直すファイル (v5.6 で増えた物。中身が違えば上書き)
foreach ($f in 'Assets/Samples/Vfx/Rain.vfx.json', 'Assets/Samples/Vfx/Statue.sdf.json', 'Assets/Samples/Vfx/Cling.vfx.json',
               'Assets/Scenes/vfx_collision_forces.scene.json') {
  if (Test-Path $f) { "[file : rewritten by Assets > Create VFX Samples] $f" }
}
"check done"
```

`check done` だけが出れば、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、見本のファイルが出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **Collider に当たる** : Collision の Collide With に Colliders を入れると、シーンの球 / 箱 / カプセルの Collider（トリガーでない物）で跳ねる。Friction（面に沿う速さを減らす）/ Particle Radius（粒の当たりの半径）
- **SDF に当たる** : Project の Create > SDF (VFX Collision) でモデルから `.sdf.json` を作り、VFX Collision Volume に入れて置く。Collide With に SDF を入れた粒が当たる
- **SDF の作り方** : 一番近い三角形を 4 マスの箱から周ごとに探し、符号は x / y / z の線の交わりの数の多数決（穴の開いたモデルでも裏返りにくい）。20164 三角形 64^3 で約 1.06 秒、2 回目から `Library/Sdf` のキャッシュで数 ms
- **力の場**（VFX Force Field）: 風（+Z へ）/ 引き寄せ（真ん中へ。負で押し出す）/ 渦（+Y の軸の周り、Pull で軸へ）、範囲は球 / 箱 / どこでも、Falloff で端を弱める
- **External Forces のモジュール** : Force Fields（力の場を受ける倍率）/ Vector Field（builtin:Flow / builtin:Curl、Strength / Scale で繰り返す）/ Conform to SDF（一番近い SDF の面に集まるばね）
- 見本 : 屋根の雨（家の屋根の箱 2 つの Collider と深度で跳ね、風で流れる。`Rain`）、輪の像に集まる光（トーラスの SDF に集まり Curl で面を流れる。`Statue` + `Cling`）、シーン `vfx_collision_forces`

### 計測（RTX 2070 の PC、Release、`vfx-bench`、同じプロジェクトの写し、温めの 1 回の後に交互に）

| 項目 | v5.5.0.0（Package） CPU / GPU 更新 / 描画 | v5.6.0.0 CPU / GPU 更新 / 描画 |
|---|---|---|
| 焚き火 100 個（エミッター 400） | 0.14〜0.16 / 0.078〜0.084 / 0.032 ms | 0.16〜0.17 / 0.082〜0.084 / 0.032 ms |
| 焚き火 1000 個（エミッター 4000） | 1.67〜1.75 / 0.293〜0.302 / 0.105 ms | 1.63〜1.90 / 0.313〜0.352 / 0.106〜0.119 ms |
| 20 万粒（ノイズ、加算） | 0.012 / 0.175〜0.177 / 0.150 ms | 0.013〜0.022 / 0.180〜0.183 / 0.149〜0.150 ms |
| 20 万粒（Alpha、並べ替え） | 0.012 / 0.346〜0.348 / 0.156 ms | 0.012〜0.019 / 0.354 / 0.154〜0.156 ms |
| 稲妻 200 個（リボン） | 0.27 / 0.053 / 0.046 ms | 0.30〜0.33 / 0.046〜0.050 / 0.045〜0.046 ms |
| メッシュの粒 4 万個 | 0.014 / 0.058 / 0.916 ms | 0.015〜0.017 / 0.061〜0.062 / 0.911〜0.915 ms |
| 光る煙 200 個 | 0.14 / 0.074 / 0.125 ms | 0.12〜0.13 / 0.076〜0.078 / 0.125 ms |
| 衝撃波 200 個 | 0.31 / 0.092 / 0.142 ms | 0.34〜0.38 / 0.083〜0.097 / 0.142 ms |
| 光の玉 200 個 | 0.14 / 0.075 / 0.032 ms | 0.22〜0.29 / 0.061〜0.063 / 0.031 ms |
| 字に集まる粒 20 個 | 0.037 / 0.305〜0.309 / 0.132 ms | 0.036〜0.041 / 0.313〜0.323 / 0.131〜0.133 ms |
| 屋根の雨 20 個（Collider 40 個 + 深度、約 10 万粒、新） | — | 0.03〜0.04 / 0.24〜0.27 / 0.10 ms |
| 輪の像の粒 10 個（SDF 10 個 + Curl + 集まる + 当たる、約 12.7 万粒、新） | — | 0.02〜0.04 / 0.50 / 0.10 ms（遠い体積を飛ばす前は 1.18 ms） |
| SDF を作る（20164 三角形、64x28x64、新） | — | 1.06 s（別のスレッド、目標 2 s 以下）、キャッシュから 1〜7 ms |
| エディターの全体のテスト（--editor-test） | — | pass 1288 / fail 2 → 下の注 |

今までの VFX の GPU の更新は 0〜4% 増えた（シェーダーの分岐が増えた分。力の場の無いフレームは数も読まない様にして 20 万粒で +0.005 ms）。
CPU は揺れの方が大きい（稲妻の生きている粒は両方の版で 5000〜8000 と揺れる。光の玉の CPU はどちらの版も 0.14〜0.29 ms で揺れる）。
全体のテストの fail 2 : `[sprites] a ray hits the sprite quad`（v5.0 から同じプロジェクトで落ちる前からの物。直していない）、
`[vfx-collision] LoadSdf を初めて読む時は別のスレッドで作る`（前の区画 vfx-bench が同じ SDF をキャッシュに書いた。テストをキャッシュでも良い形に直し、`vfx-collision` だけで pass 16 / fail 0 を 2 回）。

---

## 5. 変更したファイル（v5.5.0.0 → v5.6.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

見本のプロジェクト（`CSharp_console/Project`、Package の SampleProject）: 追加 `Assets/Samples/Vfx/Rain.vfx.json` / `Statue.sdf.json` / `Cling.vfx.json`（と .meta）、`Assets/Scenes/vfx_collision_forces.scene.json`（と .meta）。
`Library/Sdf/` は開いた時に作る（git / Package には入れない）。
Package では `Editor/TsumugiEngine_v5.6.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `RHI/Source/Shader/vfxSim.shader` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h`、`RHI/Source/RenderHardwareInterface.h/.cpp`、`RHI/Source/DirectX12/RHIObject/CommandContext.h` / `CommandContext_Vfx.cpp` / `Pipeline.h/.cpp` |
| 変更 | `Renderer/Source/rendererDll.cpp` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/SdfAsset.cs` / `SdfBaker.cs` / `AssetManager.Sdf.cs` / `VfxVectorFields.cs`、`Components/VfxForceField.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` / `Assets/AssetDatabase.cs` / `Assets/VisualEffectAsset.cs` / `Serialization/SceneSerializer.cs` / `Systems/VisualEffectSystem.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.VfxCollision.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/Inspector.AssetField.cs` / `ProjectPanel.cs` / `GameBuilder.cs` / `VfxEditor.cs` / `VfxEditor.Draw.cs` / `VfxSamples.cs` / `EditorTest.cs` / `EditorTest.Vfx.cs` |
| 変更 | `CSharp_console/Engine.props`（5.6.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v5.6.0.0_vfx_vx6_2026-12-06.txt` / `.claud/rereasenote/rereasenote_v5.6.0.0.md` |
