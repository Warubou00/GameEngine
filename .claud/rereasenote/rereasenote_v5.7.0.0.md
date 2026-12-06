# Tsumugi Engine v5.7.0.0 リリースノート

- 前の版 : v5.6.0.0（develop `580a648`）
- この版 : v5.7.0.0（ブランチ `feature/v57-vfx-vx7` にする予定。`feature/v56-vfx-vx6` の作業ツリーの上で作った）
- 日付 : 2026-12-06
- **v6.0 VFX の 7 段目（VX7）: イベント**。粒が **生まれた / 死んだ / 当たった** 時に、**子のエミッター**（GPU の中で同じフレームに出す）、**音**（音のイベント）、
  **スクリプト**（Behaviour の `OnVfxEvent`。2〜3 フレーム後）へつなげられる。`VisualEffect.Seek`（1/30 秒の刻みで GPU で進め直す）と、
  カットシーンの **VFX トラック**（途中から / 戻しても同じ見た目、編集中の確認では止めた時間の見た目）を足した。見本は **花火**（弾けて火花 + 破裂の音）と **雨のしぶき**
  （設計 : `.claud/log/v6.0.0.0_vfx_design_2026-12-05.txt`）。外のライブラリは使っていない

---

## 1. アップグレードできるか（結論）

**v5.6.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.7.0.0 で開けます。** `.vfx.json` の形の版は 1 のまま、`Events` / `FromEvent` の無いエミッターは書き出しも同じバイト列で、
今までの粒の動き / 見た目は変わりません。カットシーンの bin（`.cutscene.bin`）は **VFX トラックがある時だけ形 5** で書き、無ければ今までどおり形 4（v5.6 以前でも読める）です。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型の名前が `VfxEvent` / `VfxEventKind` / `VfxEventTrigger` / `CutsceneVfxTrack` / `CutsceneVfxSection` | 名前がぶつかる（ビルドのエラー） |
| ゲームのコード | Behaviour に `OnVfxEvent(ref T, in VfxEvent)` と同じ形の自分のメソッドがある | `Behaviour<T>` の virtual と同じ名前（override を付けないと隠す警告） |
| ゲームのコード | `CutsceneTrackKind` を switch で全部並べている | `CutsceneTrackKind.Vfx` が増えた（既定の分岐に入る） |
| `Assets/**/*.vfx.json` | エミッターに `"Events"` / Spawn に `"FromEvent"` という自分の値を書いている | イベント / 親のイベントからだけ出す として読む |
| `Assets/**/*.cutscene.json` | `"type": "Vfx"` のトラックを書いている | v5.6 までは読み飛ばしていた。今は役の VisualEffect を区間の間だけ出す |
| `Assets/Samples/Vfx/Fireworks.vfx.json` / `RainSplash.vfx.json` / `FireworkBoom.wav` / `FireworkBoom.soundevent.json` / `FireworksShow.cutscene.json`、`Assets/Scenes/vfx_events.scene.json` | 同じ名前の自分のファイルがある | **Assets > Create VFX Samples** を押すと見本で上書きされる（押さなければ何もしない） |
| VFX トラックのあるカットシーンを v5.7 で書き出した bin を v5.6 以前で読む | — | 形 5 は読めない（JSON は VFX トラックを読み飛ばして読める。戻す時だけの注意） |
| `.vfx.json` を v5.7 で保存した後に v5.6 以前で開く | Events / FromEvent を使った | 読み飛ばされ、FromEvent の子は自分の Rate で出る（戻す時だけの注意） |
| C++ の DLL（RHI / Renderer） | — | 変わった（VfxEmitterData 304 → 352 バイト、VFX のルートシグネチャに u13、カーネル CSVfxEventEmit、`Renderer_SetVfxSeek` / `Renderer_GetVfxEvents`。古い DLL と混ぜない） |

### 既存のプロジェクトの確認結果（2026-12-06）

| プロジェクト | 名前の重複 / 読み方の変わるファイル / 上書きされるファイル | 判定 |
|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 該当なし（`check done` だけ） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 該当なし（`check done` だけ） | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `VfxEmitter.Events`（`List<VfxEventTrigger>?` : `On`（`VfxEventKind` Birth / Death / Collision）/ `Emitter` / `Count` / `InheritVelocity` / `Sound` / `Notify` / `HasChild` / `IsCpu`、定数 `MaxCount` 256 / `MaxChildEmitters` 4）
- `VfxSpawn.FromEvent`
- `VfxEvent`（`Kind` / `Position` / `Velocity` / `Effect` / `Asset` / `Emitter`）と `Behaviour<T>.OnVfxEvent(ref T data, in VfxEvent e)`（protected virtual）
- `VisualEffect.Seek(float time)`
- `Graphics.Vfx.EventsGpu` / `EventsDropped` / `EventsCpu` / `ChildSpawned` / `EventsReceived` / `EventSounds` / `EventsNotified` / `EventSoundsTotal` / `EventsNotifiedTotal` / `SeekSteps` / `SeekCount`
- カットシーン : `CutsceneTrackKind.Vfx`、`CutsceneVfxTrack`（`Sections` / `AddSection`）、`CutsceneVfxSection`（`StartTime` / `Speed` / `Seed`）、`CutsceneBinding.AddVfxTrack`
- エディター : `VfxModule.Events`
- C++ : `Renderer_SetVfxSeek(slots, slotCount, steps, stepCount, stepDt)` / `Renderer_GetVfxEvents(records, max, stats)`、`VfxEmitterData` の `EventLinks` / `EventInherit` / `EventNotify` / `EventId`（352 バイト）、
  `VFX_EMITTER_SEEK` 64 / `VFX_EMITTER_KILL` 128、`VfxEventKind` / `VfxEventRecord` / `VfxEventStats`、`MAX_VFX_EVENTS` 16384 / `MAX_VFX_CPU_EVENTS` 1024 / `MAX_VFX_EVENT_SPAWN` 256 / `MAX_VFX_SEEK_STEPS` 600 / `MAX_VFX_SEEK_ENTRIES` 9600

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| VFX の GPU の更新 | Begin → Emit → (グラフ) → Simulate → Finish | Simulate の後に **CSVfxEventEmit**（16384 / 64 グループ。イベントが無ければ何もしない）。Emit / Simulate はイベントのあるエミッターだけ表に積む。Finish は生きている数を枠で抑える |
| 読み戻し | 数 28 バイト | 数 44 バイト + CPU へのイベント（ある時だけ） |
| Seek | — | Seek のある時だけ、次の更新の前に刻みの数だけ回す（他の粒は止める） |
| カットシーン | VFX は動かさない | VFX トラックの区間の間だけ役の VisualEffect を出す。区間の外は Stop（確認では粒も消す）。確認で止めている時は粒と時間を止める（Hold） |
| VFX Editor | Spawn / Initialize / Update / Render | + 段 **Events**（Events のモジュール）、Spawn Rate のモジュールに Spawn from Event、赤（子が無い / Ribbon の子 / Collision のモジュールが無い / 5 つ以上 / 誰も出さない FromEvent） |
| Cutscene Editor | — | 役の Add Track に **VFX**、区間の帯（エフェクトの名前）と区間の欄（Start time / Speed / Seed） |
| Engine の更新 | — | VisualEffectSystem の更新の後に OnVfxEvent を配る（ゲームの再生中だけ） |
| Assets > Create VFX Samples | 焚き火〜屋根の雨 | + 花火 / 雨のしぶき / 花火のカットシーンと `vfx_events` のシーン |
| テスト（`--editor-test`） | — | 区画 `vfx-events` / `vfx-cutscene` を全体に入れた（撮影 `vfx-events-view`、`vfx-all` にも）。`vfx-bench` に子のイベント / 花火 20 個 / Seek 5 秒 |

### 2-3. できていない所（正直に）

- 子の粒は生まれたフレームには描かれない（次のフレームから）。子に VFX のグラフ（Custom）の Initialize は効かない。Ribbon の子は出せない
- 子のイベントは 1 フレームに全部で 16384 個まで（多い分は捨てて数える）、CPU へは 1024 個まで、音は 16 個まで
- 子のエミッターは 1 つのエミッターに 4 つまで。連鎖は何段でもできるが、1 段ごとに 1 フレーム遅れる
- OnVfxEvent は GPU からの読み戻しなので 2〜3 フレーム遅れる。`Vfx.PlayAt` / プレビューの物は送らない。編集中は送らない / 鳴らさない
- Seek は 20 秒（600 刻み）まで、1 フレームの刻み × スロットは 9600 まで（越えると時間だけ進めて、そこから出す）。刻みは 1/30 秒なので、速く動く物は 1/60 秒で進めた時と少しずれる
- VFX トラックの区間の速さ（Speed）は入った時の時間にだけ効く（ふつうに進む間はエフェクト自身の速さ）
- 1 回の Seek は GPU で数 ms 掛かる（下の計測）。毎フレーム Seek するのはスクラブの時だけにする

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.7.0.0)` で開く（v5.6.0.0 以前も残っているので、版の選択で戻せます）
4. 見本を見る時は Assets > Create VFX Samples の後、`Assets/Scenes/vfx_events.scene.json` を開いて再生

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# v5.7 で増えた型と同じ名前の自分の型 (GameEngine : VfxEvent / VfxEventKind / VfxEventTrigger / CutsceneVfxTrack / CutsceneVfxSection)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(VfxEvent|VfxEventKind|VfxEventTrigger|CutsceneVfxTrack|CutsceneVfxSection)\b' |
  ForEach-Object { "[script : same name as a v5.7 type] $($_.Path):$($_.LineNumber)" }
# Behaviour に OnVfxEvent という名前の自分のメソッド (v5.7 から Behaviour<T> の virtual と同じ名前)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\bOnVfxEvent\s*\(' |
  ForEach-Object { "[script : OnVfxEvent is now a Behaviour<T> method] $($_.Path):$($_.LineNumber)" }
# CutsceneTrackKind を switch で全部並べているスクリプト (Vfx が増えた)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\bCutsceneTrackKind\.Subtitle\b' |
  ForEach-Object { "[script : CutsceneTrackKind has a new member Vfx] $($_.Path):$($_.LineNumber)" }
# .vfx.json に "Events" / "FromEvent" がある物 (v5.7 からイベント / 親のイベントからだけ出す として読む)
Get-ChildItem Assets -Recurse -Filter *.vfx.json -ErrorAction SilentlyContinue |
  Select-String -Pattern '"(Events|FromEvent)"\s*:' |
  ForEach-Object { "[file : Events / FromEvent are now read by the VFX] $($_.Path):$($_.LineNumber)" }
# .cutscene.json に "type": "Vfx" のトラックがある物 (v5.6 までは読み飛ばしていた)
Get-ChildItem Assets -Recurse -Filter *.cutscene.json -ErrorAction SilentlyContinue |
  Select-String -Pattern '"type"\s*:\s*"Vfx"' |
  ForEach-Object { "[file : the Vfx track is now played] $($_.Path):$($_.LineNumber)" }
# Assets > Create VFX Samples が書き直すファイル (v5.7 で増えた物。中身が違えば上書き)
foreach ($f in 'Assets/Samples/Vfx/Fireworks.vfx.json', 'Assets/Samples/Vfx/RainSplash.vfx.json', 'Assets/Samples/Vfx/FireworkBoom.wav',
               'Assets/Samples/Vfx/FireworkBoom.soundevent.json', 'Assets/Samples/Vfx/FireworksShow.cutscene.json', 'Assets/Scenes/vfx_events.scene.json') {
  if (Test-Path $f) { "[file : rewritten by Assets > Create VFX Samples] $f" }
}
"check done"
```

`check done` だけが出れば、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、見本のファイルが出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **子のエミッター** : VFX Editor の + Module > Events で On（Birth / Death / Collision）/ Spawn Emitter / Count / Inherit Velocity。子は親の粒の位置から、子の Initialize の値で GPU の中で生まれる（CPU を通らない）。子の Spawn from Event で、自分では出さない
- **音** : Events の Sound に音のイベントを入れると、イベントの位置で 3D に鳴る（ゲームの再生中だけ）
- **スクリプト** : Events の Notify で、エフェクトを付けた物の Behaviour の `OnVfxEvent` が呼ばれる（位置 / 速さ / 種類 / エミッターの名前）
- **Seek** : `VisualEffect.Seek(t)` で 0 → t を 1/30 秒の刻みで GPU で進め直す（子のイベントも）。同じ種なら何度でも同じ見た目
- **カットシーンの VFX トラック** : 区間の中の時間（Start time + 経過 × Speed）のエフェクトを見せる。途中から再生 / Seek / 時間を戻しても同じ見た目。編集中の確認では止めている間は粒も止まり、スクラブで行き来できる
- 見本 : 花火（玉が消えると火花 150 個 + 破裂の音、火花が消えるときらめき。`Fireworks`）、雨のしぶき（地面に当たった雨からしぶき 4 個。`RainSplash`）、
  花火のカットシーン（`FireworksShow`。16 秒の繰り返し、2 つ目の区間はエフェクトの 1.5 秒から）、シーン `vfx_events`

### 計測（RTX 2070 の PC、Release、`vfx-bench`、同じプロジェクトの写し、温めの 1 回の後に交互に）

v5.6.0.0 の Package（OLD）と、この版（NEW）を交互に 4 回ずつ（1000 個の焚き火はさらに 2 回ずつ）。値は中央値の範囲（ms）。

| 見る物 | OLD CPU | NEW CPU | OLD GPU 更新 | NEW GPU 更新 | 描画（OLD / NEW） |
|---|---|---|---|---|---|
| 焚き火 100 個 | 0.13〜0.17 | 0.14〜0.20 | 0.074〜0.082 | 0.076〜0.088 | 0.031〜0.032 / 0.032 |
| 焚き火 1000 個（エミッター 3000） | 1.44〜1.59 | 1.63〜1.96（1 回目 2.19） | 0.30〜0.33 | 0.33〜0.35（1 回目 0.438） | 0.102〜0.110 / 0.103〜0.132 |
| 20 万粒（ノイズ） | 0.008〜0.017 | 0.008〜0.016 | 0.180〜0.183 | 0.186〜0.190 | 0.147〜0.151 / 0.147〜0.150 |
| 20 万粒（並べ替え） | 0.007〜0.015 | 0.008〜0.025 | 0.349〜0.356 | 0.356〜0.364 | 0.154〜0.156 / 0.154〜0.156 |
| 稲妻 200 個 | 0.22〜0.29 | 0.26〜0.28 | 0.053〜0.060 | 0.052〜0.059 | 0.045〜0.046 / 0.045〜0.046 |
| 光る煙 200 個 | 0.09〜0.11 | 0.10〜0.12 | 0.072〜0.079 | 0.076〜0.078 | 0.105〜0.125 / 0.123〜0.125 |
| 衝撃波 200 個 | 0.27〜0.31 | 0.28〜0.34 | 0.079〜0.094 | 0.098〜0.108 | 0.138〜0.142 / 0.138〜0.142 |
| 光の玉 200 個 | 0.12〜0.16 | 0.13〜0.16 | 0.071〜0.079 | 0.070〜0.095 | 0.031〜0.032 / 0.031〜0.032 |
| 字に集まる粒 20 個 | 0.022〜0.034 | 0.023〜0.039 | 0.311〜0.315 | 0.328〜0.332 | 0.130〜0.131 / 0.131〜0.132 |
| 屋根の雨 20 個 | 0.022〜0.028 | 0.024〜0.036 | 0.227〜0.245 | 0.239〜0.272 | 0.096〜0.097 / 0.097〜0.098 |
| 像の粒 10 個 | 0.015〜0.023 | 0.016〜0.027 | 0.487〜0.497 | 0.493〜0.503 | 0.101〜0.104 / 0.102〜0.104 |
| **新** 1 秒に 60 万個死ぬ（イベント無し） | — | 0.020〜0.051 | — | 0.085〜0.088 | — / 0.059 |
| **新** 同じ + 死んだ粒から子 1 個（1 フレーム 843〜1233 イベント、捨てた 0） | — | 0.019〜0.041 | — | 0.189〜0.194 | — / 0.134〜0.136 |
| **新** 花火 20 個（子 2 段 + 音） | — | 0.036〜0.039 | — | 0.036〜0.038 | — / 0.027 |
| **新** Seek 5 秒（150 刻み、花火 1 個。Seek したフレーム） | — | 0.24〜0.41 | — | 3.12〜3.26（一番大きい物 3.41） | — |

- 今までの VFX : GPU の更新はエミッターのデータが 304 → 352 バイトになった分と、シェーダーの分岐で **+2〜6 %**（20 万粒 0.18 → 0.19 ms、字に集まる粒 0.31 → 0.33 ms）。
  エミッターがとても多い時は少し大きく、**焚き火 1000 個（エミッター 3000）で GPU +0.03 ms（+10 %）、CPU +0.1〜0.4 ms**（毎フレーム送るデータが約 0.9 → 1.05 MB）。
  イベントの無いエミッターでは fillEvents が何も書かない様にした（1000 個の CPU 1.63〜1.96 ms はその後の値）。
- イベントの無いフレームは CSVfxEventEmit を回さない。子のイベントは 1 フレーム約 1000 個で GPU +0.10 ms。
- 全体のテスト（`--editor-test`）: pass 1306 / fail 2（`[sprites] a ray hits the sprite quad` は前からの物 / `[vfx] samples ... same bytes` は見本のカットシーンをエンティティの GUID で結んでいたため。
  名前で結ぶ様に直して、`vfx` 22 / 0、`vfx-events` 13 / 0 を確かめた）。vfx-events 13 / vfx-cutscene 7 は全体の中でも全部通った。
- 撮影（`vfx-events-view`）: 今回は PC がロック画面だったので撮れていない（区画は起動して見本のシーンを再生するところまで動いた）。

---

## 5. 変更したファイル（v5.6.0.0 → v5.7.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

見本のプロジェクト（`CSharp_console/Project`、Package の SampleProject）: 追加 `Assets/Samples/Vfx/Fireworks.vfx.json` / `RainSplash.vfx.json` / `FireworkBoom.wav` / `FireworkBoom.soundevent.json` /
`FireworksShow.cutscene.json`（と .meta）、`Assets/Scenes/vfx_events.scene.json`（と .meta）。
Package では `Editor/TsumugiEngine_v5.7.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `RHI/Source/Shader/vfxSim.shader` |
| 変更 | `RHI/Source/Public/rhi.h` / `rhiTypes.h`、`RHI/Source/RenderHardwareInterface.h/.cpp`、`RHI/Source/DirectX12/RHIObject/CommandContext.h` / `CommandContext_Vfx.cpp` / `Pipeline.h/.cpp` |
| 変更 | `Renderer/Source/rendererDll.cpp` |
| 追加 | `CSharp_console/GameEngine.Runtime/VfxEvents.cs`、`Systems/VisualEffectSystem.Events.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/NativeMethods.cs` / `Assets/VisualEffectAsset.cs` / `Assets/Cutscene.cs` / `Assets/CutsceneJson.cs` / `Assets/CutsceneBinary.cs` / `Components/VisualEffect.cs` / `Ecs/Behaviour.cs` / `Engine.cs` / `Systems/VisualEffectSystem.cs` / `Systems/CutsceneSystem.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.VfxEvents.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/VfxEditor.cs` / `VfxEditor.Draw.cs` / `VfxSamples.cs` / `AudioSamples.cs` / `CutsceneEditor.cs` / `CutsceneEditor.Draw.cs` / `EditorTest.cs` / `EditorTest.Vfx.cs` |
| 変更 | `CSharp_console/Engine.props`（5.7.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v5.7.0.0_vfx_vx7_2026-12-06.txt` / `.claud/rereasenote/rereasenote_v5.7.0.0.md` |
