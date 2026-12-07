# Tsumugi Engine v6.0.0.0 リリースノート

- 前の版 : v5.8.0.0（develop `8abf94a`）
- この版 : v6.0.0.0（ブランチ `feature/v60-vfx-vx9` にする予定。`feature/v58-vfx-vx8` の作業ツリーの上で作った）
- 日付 : 2026-12-07
- **v6.0 VFX の 9 段目（VX9）: 見本とドキュメント = v6.0 VFX の完成**。今までの見本を 1 つにまとめた **見て回る見本 `vfx_demo`**（9 つの所を自動で回る。1〜9 / WASD / T）、
  カットシーンの見本の Opening に **VFX トラック**（扉の砂ぼこり / 上がる光についていく光の粒）、マニュアルの **VFX の章**（最初のエフェクトを作る / 見本の表）
  （設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない。エンジン（ランタイム / C++ / シェーダー）は変えていない

---

## 1. アップグレードできるか（結論）

**v5.8.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v6.0.0.0 で開けます。** エンジンの型 / ファイルの形 / 動きは v5.8 と同じです。
変わるのは見本だけで、**Assets &gt; Create VFX Samples / Create Cutscene Samples を実行した時** に新しい見本が書かれます（実行しなければ何も変わりません）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `VfxTour` / `VfxTourStop` / `VfxTourSystem` で、Create VFX Samples を実行する | 見本の `Scripts/VfxDemo.cs` と名前がぶつかる（ビルドのエラー） |
| `Assets/Scenes/vfx_demo.scene.json`、`Assets/Samples/Cutscenes/DoorDust.vfx.json` / `LightMotes.vfx.json` | 同じ名前の自分のファイルがあり、見本を作る | 見本で上書きされる |
| `Assets/Samples/Cutscenes/Opening.cutscene.json` / `cutscene_demo.scene.json` | 見本を自分で変えていて、Create Cutscene Samples を実行する | 書き直される（役 Door Dust / Light Motes が足される。今までも見本は書き直していた） |
| C++ の DLL / シェーダー | — | 変わっていない（v5.8 と同じ） |

### 既存のプロジェクトの確認結果（2026-12-07）

| プロジェクト | 名前の重複 / 上書きされるファイル | 判定 |
|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 該当なし（`check done` だけ） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 該当なし（`check done` だけ） | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- エンジン（GameEngine）: なし
- 見本のスクリプト（`Scripts/VfxDemo.cs`、ゲームの型 `GameEngine_console`）: `VfxTourStop`（Index / Label）/ `VfxTour`（AutoTour / Hold / Move / WalkSpeed、Elapsed / Current / Arrived）/ `VfxTourSystem`
- エディター（internal）: `VfxSamples.DemoScenePath` / `DemoStops` / `DemoScenes` / `DemoStation(i)` / `DemoRadius`、`CutsceneSamples.DustPath` / `MotesPath` / `CreateDoorDust()` / `CreateLightMotes()`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Assets &gt; Create VFX Samples | 見本のシーン 6 つ | さらに `vfx_demo.scene.json`（6 つを半径 45 m の輪に置き、止まる所 9 つ）。`VfxDemo.cs` に見学の型 |
| Assets &gt; Create Cutscene Samples | Opening の役 6 | 役 8（Door Dust / Light Motes の VFX トラック）。`DoorDust.vfx.json` / `LightMotes.vfx.json`。Opening の bin は形 5（VFX トラックがあるため） |
| マニュアル | VFX は「エンジンの仕組み」の下の 1 項目 | 目次の見出し **VFX (エフェクト)** の章。「最初のエフェクトを作る」「見て回る見本」 |
| テスト（`--editor-test`） | — | 区画 `vfx-samples` を全体と `vfx-all` に。`cutscene-samples` に VFX トラックの確認 4 つ。撮影 `vfx-demo-view` |

### 2-3. できていない所（正直に）

- 見学の WASD で歩く所は自動のテストで確かめていない（テストでキーを押し続けられないため。1〜9 / T は確かめた）
- vfx_demo は元の見本のシーンを読んで作るので、元のシーン（Create VFX Samples が同時に書く）を自分で変えると vfx_demo にもそのまま入る
- 光る煙（所 4）の元のシーンの太陽は除くので、vfx_demo では月と点の光だけで少し暗い
- 稲妻（所 3）の当たる円はワールドの X / Z の楕円のまま（輪の上で回した向きには合わせていない。見た目はほぼ同じ）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v6.0.0.0)` で開く（v5.8.0.0 以前も残っているので、版の選択で戻せます）
4. 見本を見たい時は Assets &gt; Create VFX Samples で `Assets/Scenes/vfx_demo.scene.json` を開いて再生

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v6.0 の見本のスクリプト (Scripts/VfxDemo.cs。Create VFX Samples で書く) の型と同じ名前の自分の型 (VfxTour / VfxTourStop / VfxTourSystem)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Where-Object { $_.Name -ne 'VfxDemo.cs' } |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(VfxTour|VfxTourStop|VfxTourSystem)\b' |
  ForEach-Object { "[script : same name as a v6.0 sample type] $($_.Path):$($_.LineNumber)" }
# 見本を作り直すと上書きされる自分のファイル (Create VFX Samples / Create Cutscene Samples)
foreach ($f in 'Assets/Scenes/vfx_demo.scene.json', 'Assets/Samples/Cutscenes/DoorDust.vfx.json', 'Assets/Samples/Cutscenes/LightMotes.vfx.json') {
  if (Test-Path $f) { "[file : rewritten by Create VFX / Cutscene Samples] $f" }
}
# 自分で変えたカットシーンの見本 (Create Cutscene Samples で Opening に VFX の役が 2 つ足されて書き直される)
if (Test-Path 'Assets/Samples/Cutscenes/Opening.cutscene.json') { "[file : Create Cutscene Samples rewrites it with 2 VFX bindings] Assets/Samples/Cutscenes/Opening.cutscene.json" }
"check done"
```

`check done` だけが出れば、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、vfx_demo / DoorDust / LightMotes / Opening が出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **見て回る見本 vfx_demo** : 焚き火 / 剣の軌跡 / 稲妻と破片 / 光る煙 / 衝撃波と光の玉 / 字に集まる粒 / 屋根の雨 / 像に集まる光 / 花火としぶき の 9 つの所を、5.5 秒止まって 2.5 秒で次へ（約 72 秒で 1 周）。
  1〜9 でその所へ、WASD（矢印）QE で歩く、T で見学に戻る。画面の外のエフェクトは止まる（v5.8 のカリング）ので、全部置いても軽い
- **カットシーンの VFX** : Opening で扉が開くと砂ぼこり（光を受ける煙と跳ねる小石）、上がる光に光の粒がついていく（PerDistance で道に残る）
- **マニュアル** : VFX の章（あらまし → 最初のエフェクトを作る → 見本 → エフェクトを出す → 見た目 → 動き → たくさん出す → 道具）

### 計測（RTX 2070 の PC、Release、`vfx-bench`、同じプロジェクトの写し、v5.8.0.0 の Package（OLD）と交互に 3 回ずつ）

値は 3 回の中央値の範囲（ms、OLD / NEW）。エンジンは変えていないので同じ仕事。

| 見る物 | CPU | GPU 更新 | 描画 |
|---|---|---|---|
| 焚き火 100 個 | 0.13〜0.19 / 0.14〜0.19 | 0.082〜0.088 / 0.085〜0.088 | 0.032 / 0.032 |
| 焚き火 1000 個（カリング切り） | 1.42〜1.68 / 1.34〜1.59 | 0.335〜0.342 / 0.336〜0.342 | 0.103〜0.104 / 0.103〜0.104 |
| 20 万粒（ノイズ） | 0.007〜0.011 / 0.007〜0.016 | 0.198〜0.201 / 0.199〜0.201 | 0.150〜0.151 / 0.150 |
| 20 万粒（並べ替え） | 0.007〜0.010 / 0.007〜0.011 | 0.375〜0.378 / 0.371〜0.376 | 0.155〜0.156 / 0.156 |
| 稲妻 200 個 | 0.24〜0.29 / 0.23〜0.27 | 0.055〜0.068 / 0.054〜0.064 | 0.046 / 0.046 |
| メッシュの粒 4 万 | 0.008〜0.010 / 0.008〜0.013 | 0.062〜0.066 / 0.062〜0.063 | 0.915〜0.916 / 0.915〜0.916 |
| 光る煙 200 個 | 0.09〜0.12 / 0.11〜0.12 | 0.078〜0.081 / 0.078〜0.082 | 0.124〜0.125 / 0.123〜0.125 |
| 衝撃波 200 個 | 0.27〜0.36 / 0.26〜0.30 | 0.094〜0.116 / 0.090〜0.116 | 0.142〜0.143 / 0.138〜0.142 |
| 光の玉 200 個 | 0.12〜0.16 / 0.12〜0.15 | 0.069〜0.086 / 0.069〜0.106 | 0.031〜0.032 / 0.031〜0.032 |
| 字に集まる粒 20 個 | 0.022〜0.028 / 0.022〜0.028 | 0.342〜0.344 / 0.342〜0.344 | 0.131〜0.132 / 0.131〜0.132 |
| 屋根の雨 20 個 | 0.020〜0.032 / 0.020〜0.027 | 0.231〜0.244 / 0.253〜0.270 | 0.097〜0.098 / 0.097〜0.098 |
| 像の粒 10 個 | 0.015〜0.019 / 0.015〜0.021 | 0.505〜0.509 / 0.504〜0.509 | 0.104 / 0.102〜0.104 |
| 花火 20 個 | 0.026〜0.037 / 0.030〜0.039 | 0.037〜0.039 / 0.037〜0.039 | 0.027 / 0.027 |
| Seek 5 秒（150 刻み） | 0.27〜0.34 / 0.25〜0.43 | 3.21〜3.33 / 3.18〜3.37 | — |
| 焚き火 1000 個 カリング（全部見える） | 1.47〜2.07 / 1.48〜2.15 | 0.405〜0.418 / 0.409〜0.410 | 0.104 / 0.103〜0.104 |
| 焚き火 1000 個 半分が後ろ | 1.36〜1.69 / 1.56〜1.71 | 0.285〜0.293 / 0.291〜0.295 | 0.061 / 0.060〜0.061 |

- 全部の行が ±5 % の中（屋根の雨の GPU はもともと回ごとに 0.23〜0.26 でぶれる行）。エンジンを変えていないので、違いは測り方のぶれ。
- **測り方の注意（見つけた事）** : 1 回目は OLD と NEW で同じプロジェクトの写しを使ったので、版を替えるたびに見本のスクリプト `VfxDemo.cs`（v6.0 で見学の型を足した）が
  書き直され、ベンチの途中でスクリプトのビルドと読み直しが起き、NEW の全部の行が遅く出た（OLD でも同じ事が起きた回は遅かった）。
  版ごとに写しを分け、1 回ずつ温めてから測り直したのが上の表。
- その時、vfx-bench の「消した焚き火のスロットが戻る」の確認が落ちた（読み直しの後に 800 / 4096 が 10 秒たっても戻らない）。
  **（訂正 2026-12-07）最初は「エンジンが読み直しでスロットを残す」と書いたが、調べるとエンジンの不具合ではなく、テストの不具合だった** :
  vfx-bench が読み直しの前に覚えた古い Entity で焚き火を消していた（読み直しの後は物が作り直されるので、古い Entity では消えず、焚き火は動き続けていた）。
  エンジンのスロットの管理は正しい。テストは名前で消すように直し、確認の区画 vfx-reload を足した（別の作業。VX9 には入っていない）

- 全体のテスト（`--editor-test`）: **pass 1344 / fail 1**（`[sprites] a ray hits the sprite quad` は前からの物）。vfx-samples 10 / cutscene-samples 17 は全体の中でも全部通った。
  書き出したゲームと vfx_demo のエディターの再生は 120 フレームで同じ Transform（誤差 0）。
- 撮影 : vfx-demo-view で所 1（焚き火。元の vfx_campfire と同じ見た目）/ 6（字に集まる粒）/ 9（花火と雨のしぶき）を撮って確かめた

---

## 5. 変更したファイル（v5.8.0.0 → v6.0.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

見本のプロジェクト（`CSharp_console/Project`、Package の SampleProject）:

| 状態 | ファイル |
|---|---|
| 追加 | `Assets/Scenes/vfx_demo.scene.json`（+ .meta）、`Assets/Samples/Cutscenes/DoorDust.vfx.json` / `LightMotes.vfx.json`（+ .meta） |
| 変更 | `Scripts/VfxDemo.cs`（見学の型）、`Assets/Samples/Cutscenes/Opening.cutscene.json`、`Assets/Scenes/cutscene_demo.scene.json` |

Package では `Editor/TsumugiEngine_v6.0.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

変更なし。

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.VfxSamples.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/VfxSamples.cs` / `CutsceneSamples.cs` / `EditorTest.cs` / `EditorTest.CutsceneSamples.cs` |
| 変更 | `CSharp_console/Engine.props`（6.0.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v6.0.0.0_vfx_vx9_2026-12-07.txt` / `.claud/rereasenote/rereasenote_v6.0.0.0.md` |
