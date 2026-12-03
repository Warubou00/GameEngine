# Tsumugi Engine v4.6.0.0 リリースノート

- 前の版 : v4.5.0.0（develop `1b74ed9`）
- この版 : v4.6.0.0（ブランチ `feature/v46-sound-sd6`。develop へのマージ前）
- 日付 : 2026-12-04
- **v5.0 サウンドシステムの 6 段目（SD6）: カットシーンとエディターの仕上げ**。カットシーンの Audio の区間に **Offset / Fade In / Fade Out / 音量の曲線 / Output（バス）/ Event（音のイベント）** を足し、
  音の位置がカットシーンの時間からずれたら **合わせ直す（ずれ直し）** ようにした。Cutscene Editor では **編集中の確認（窓の Play）でも音が鳴り**、**スクラブ** で少し鳴り、区間に **波形** が出る。
  エディターに **Audio Profiler** の窓、フォルダーの **Audio Import Settings...**（まとめて変える）、**AudioListener が無い時の警告** を足した
  （設計 : `.claud/log/v5.0.0.0_sound_design_2026-12-02.txt`。設計の「bin の形 3」は SD2 で使ったので **形 4**）。C++（Audio.dll）は変えていない

---

## 1. アップグレードできるか（結論）

**v4.5.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v4.6.0.0 で開けます。**
カットシーンの JSON / bin（形 1〜3）はそのまま読みます（足した値は既定 = 今まで通り）。**ゲームの中の聞こえ方は変わりません**（下の 2-2 の Console の警告と、エディターの確認で音が鳴ることを除く）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | `using GameEngine;` のファイルで、自分の型 `AudioVoiceInfo` / `AudioVoiceKind` / `CutscenePreviewAudio` を使っている | 名前がぶつかる。名前空間を付けて書く |
| `.cutscene.json` | 区間に新しい値を入れて保存した | v4.5 以前のエンジンでは新しい値を読まない（無視して今まで通り鳴る） |
| `.cutscene.bin`（Build Game で作る物） | v4.6 で Build Game した | ヘッダーは **形 4**（新しい値の無い区間の中身は形 3 と同じ）。v4.5 以前のエンジンでは読めないが、ゲームは同じ版のエンジンと一緒に書き出すので困らない。v4.5 以前に作った bin（形 1〜3）は v4.6 で読める |
| シーン | 再生中に有効な AudioListener が 0 / 2 つ以上で、3D の音を鳴らす | Console に 1 回警告が出る（動きは同じ。メインのカメラ / 最初の物で聞く） |
| `Audio.dll` | — | 変わらない（v4.5.0.0 と同じ v_1.5.0） |

### 既存のプロジェクトの確認結果（2026-12-04）

| プロジェクト | EditorVersion | 名前の重複 / カットシーン / AudioSource / AudioListener | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `CutsceneAudioSection` : `Offset` / `FadeIn` / `FadeOut` / `VolumeCurve`（`CutsceneCurve`。区間の始まりからのフレーム）/ `Output` / `Event` / `IsBasic` / `GainAt(frame, frameRate)`
- `CutscenePreviewAudio`（struct : `Enabled` / `Playing` / `Speed` / `ScrubSeconds`）、`engine.CutscenePreview.Show(cutscene, seconds, player, audio)` /
  `VoicesPlaying` / `VoiceTime` / `VoicesStarted` / `DriftCorrections`
- `engine.Audio`（`AudioSettings`）: `GetVoices(List<AudioVoiceInfo>)` / `ListenerCount` / `ListenerPosition` / `ListenerWarnings`
- `AudioVoiceInfo`（`Owner` / `Kind` / `Instance` / `Sound` / `Event` / `Volume` / `Pitch` / `Time` / `Length` / `Virtual` / `Paused` / `Spatial` / `Waiting` / `Fading` / `Bus`）、
  `AudioVoiceKind`（`Source` / `OneShot` / `Event` / `Music`）
- エディター（internal）: `CutsceneEditor.Audio.cs`（`PreviewAudio` / `ScrubAudio` / `WaveformOf`）、`AudioProfiler`、`AudioImportWindow`、`EditorTest` の区画 `cutscene-audio`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Cutscene Editor の確認（窓の Play / 時間を動かす） | **音は鳴らない** | **Audio の区間の音が鳴る**（ツールバーの **Audio** で切れる。止めて時間を動かすと **Scrub** で 0.12 秒鳴る）。3D の区間も確認では 2D。窓を閉じる / 保存 / ゲームの再生で止まる |
| カットシーンの音量 | 区間を始めた時に 1 回送る | フェード / 曲線がある時は変わったフレームごとに送る（無ければ今まで通り 1 回） |
| カットシーンの音の位置 | 鳴らし始め / Seek の時だけ合わせる | 6 フレームに 1 回と時間が飛んだ時に、カットシーンの時間と 0.06 秒より離れていたら Seek する（重いフレーム / Speed の後などで音が合う） |
| `.cutscene.bin` | 形 3 | 形 4（音の区間のフラグの bit 1 = 新しい値あり。無ければ区間の中身は形 3 と同じ） |
| Console | — | 再生中に有効な AudioListener が無い / 2 つ以上で 3D の音（または持ち主の無い音）がある時、再生ごとに 1 回警告 |
| View > Analysis | — | **Audio Profiler** が増えた（レイアウトにも保存） |
| Project のフォルダーの右クリック | — | **Audio Import Settings...** が増えた |
| Cutscene Editor の区間の欄 | 音 / 音量 / 3D | + Offset / Fade in / Fade out / Output / Sound Event / Volume curve。区間に波形と音量の線 |
| Build Game | — | 変えていない（区間の `event` の `.soundevent.json` は今までの JSON のたどり方で入る） |

### 2-3. できていない所（正直に）

- 確認（編集中）の音は **3D の区間も 2D**。ミキサーのバスとエフェクトは通る（編集中でも）
- **Event の区間は Layer でも最初の 1 つだけ**鳴らす。Delay は使わない。区間に入るたびに選び直す（Seek で入り直しても）
- 波形は **Sound の区間だけ**（Event の区間は "event" と出るだけ）。大きさは一番大きい所を高さいっぱいにした形（音量の線は別に出る）
- Audio Profiler の音の表に **カットシーンの音は出ない**（カットシーンの音は `engine.CutsceneStats.Voices` で数だけ）
- Audio / Scrub のチェックは窓を閉じても残るが、エディターを閉じると戻る（設定に保存しない）
- 一時停止中に Seek した時、その場の区間の音は Resume まで作らない（以前と同じ）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v4.6.0.0)` で開く（v4.5.0.0 以前も残っているので、版の選択で戻せます）
4. 区間に新しい値を入れたカットシーンを使うゲームは、Build Game し直す（`.cutscene.bin` が形 4 になる）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 足した型と同じ名前の自分の型
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(AudioVoiceInfo|AudioVoiceKind|CutscenePreviewAudio)\b' |
  ForEach-Object { "[script : name added in v4.6] $($_.Path):$($_.LineNumber)" }
# カットシーン (Audio の区間があれば、エディターの確認で音が鳴るようになる)
Get-ChildItem Assets -Recurse -Include *.cutscene.json -ErrorAction SilentlyContinue |
  Where-Object { (Get-Content $_.FullName -Raw) -match '"type"\s*:\s*"Audio"' } | ForEach-Object { "[cutscene : has audio] $($_.FullName)" }
# AudioListener の数 (シーンごと。1 でなく 3D の音があると警告が出る)
Get-ChildItem Assets -Recurse -Include *.scene.json -ErrorAction SilentlyContinue |
  ForEach-Object { $n = ([regex]::Matches((Get-Content $_.FullName -Raw), '"AudioListener"')).Count; if ($n -ne 1) { "[scene : $n AudioListener] $($_.FullName)" } }
```

何も出なければ、そのまま上げて問題ありません（AudioListener の行は、3D の音を使わないシーンなら気にしなくてよい）。

---

## 4. 新しい機能（概要）

- **区間の値** : `Offset`（音の頭を飛ばす秒）/ `FadeIn` / `FadeOut`（区間の始まり / 終わりの秒）/ 音量の曲線（区間の始まりからのフレームと倍率。Volume とフェードに掛かる）/
  `Output`（ミキサーのバス。空 = 既定）/ `Event`（音のイベント。選び方と音量・ピッチの揺らぎが効く）
- **ずれ直し** : 音の位置 = Offset + 区間の中の秒 × ピッチ と比べ、0.06 秒より離れたら Seek（鳴り終わっていたら作り直す）
- **編集中の確認の音** : Cutscene Editor の Play で鳴り、Pause で一時停止、時間を動かすとスクラブ。ゲームの一時停止を無視するボイスで鳴らす
- **波形** : 区間に Offset からの波形（2048 列。音を読み直したら作り直す）と音量の線
- **Audio Profiler** : 使用率 / ボイスのグラフ、聞く人、バスのメーター、鳴っている音の表（フィルター、クリックで持ち主を選ぶ）
- **Audio Import Settings** : フォルダー（と下）の音の Load Type / Build Format / Force Mono を、チェックした項目だけ、チェックした音に書く（ループ点は残す）
- **AudioListener の警告** : 再生ごとに 1 回

### 計測（RTX 2070 の PC、Release）

| 項目 | 結果 |
|---|---|
| 区間の途中から（区間 1 秒〜、Offset 2 秒、3 秒へ Seek） | 音の位置 4.000 秒 |
| Speed 2 | 周波数の比 2.000（Speed 1 で 1.000） |
| フェードと曲線の音量 | 0.488（期待 0.488）/ 0.685（期待 0.685） |
| ずれ直し（1 フレーム 0.1 秒で進め、実時間より速く） | 30 フレームで Seek 5 回、カットシーン 3.00 秒に対し音 2.81 秒 |
| エディターの確認 | 0.4 秒で音が 0.40 秒進む / Pause で止まる / スクラブ 5.000 → 5.050 で止まる |
| audio-bench（64 本 + 6 バス + リバーブ + EQ 2）、v4.5.0.0 と交互に 2 回 | v4.6 5.21 / 4.48 %、v4.5 4.76 / 4.38 %（PC の状態で揺れる範囲） |
| cutscene-bench（Package どうし、交互に 3 回） | 評価 5000 トラック v4.6 1.44 / 2.05 / 1.51 ms、v4.5 1.60 / 2.03 / 1.48 ms。JSON 14 MB の読み v4.6 139 / 169 / 142 ms、v4.5 139 / 187 / 148 ms（同じ） |
| エディターの全体のテスト（--editor-test） | pass 1187 / fail 0（cutscene-audio 20 / 0） |

※ 1 回目の全体のテストは cutscene-cs4 で FBX の見本を書き直す時に、`Box.mod.fbx` がほかのプロセス（ウイルス対策 / 索引と思われる）に開かれていて止まった（それまで 939 / 0）。
  コードには関係が無く、2 回目は通った。エディターの bin/Release と Package の v4.5 を比べると JSON の読みが遅く見えたが、ビルドの違い（Package は事前にコンパイル）で、Package どうしでは同じ。

---

## 5. 変更したファイル（v4.5.0.0 → v4.6.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（見本のプロジェクト `CSharp_console/Project` のアセットは変えていない）。

Package では `Editor/TsumugiEngine_v4.6.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/Cutscene.cs`（区間の値 / GainAt）/ `Assets/CutsceneJson.cs` / `Assets/CutsceneBinary.cs`（形 4） |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/CutsceneSystem.cs`（Offset / フェード / 曲線 / Output / Event / ずれ直し / 確認の音）/ `Systems/AudioSystem.cs`（聞く人の数と警告 / 音の一覧）/ `Engine.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/CutsceneEditor.Audio.cs` / `AudioProfiler.cs` / `AudioImportWindow.cs` / `EditorTest.CutsceneAudio.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/CutsceneEditor.cs` / `CutsceneEditor.Draw.cs` / `EditorApp.cs` / `EditorApp.Edit.cs` / `EditorApp.Layouts.cs` / `ProjectPanel.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs`（区画 `cutscene-audio`、全体のテストにも）/ `EditorTest.CutsceneEditor.cs`（cutscene-view に波形） |
| 変更 | `CSharp_console/Engine.props`（4.6.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/index.html`（生成） |
| 追加 | `.claud/log/v4.6.0.0_sound_sd6_2026-12-04.txt` / `.claud/rereasenote/rereasenote_v4.6.0.0.md` |
