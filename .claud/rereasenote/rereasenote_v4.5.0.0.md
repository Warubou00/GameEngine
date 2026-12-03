# Tsumugi Engine v4.5.0.0 リリースノート

- 前の版 : v4.4.0.0（develop `a6408f3`）
- この版 : v4.5.0.0（ブランチ `feature/v45-sound-sd5`。develop へのマージ前）
- 日付 : 2026-12-03
- **v5.0 サウンドシステムの 5 段目（SD5）: 音のイベントと BGM**。複数の音から選んで鳴らす決まりのアセット **音のイベント（`.soundevent.json`）**
  （Random / Sequence / Layer / Switch、音量とピッチの揺らぎ、同時に鳴る数の上限と奪い方、Cooldown、Delay、フェード）と、
  AudioSource 無しで鳴らす **`Audio.PlayOneShot`**、BGM の **`Audio.PlayMusic`（クロスフェード）**、**`Audio.SetParameter`** を足した。
  エディターには **Sound Event の Inspector**、Create &gt; Sound Event、Hierarchy / シーンビューへ落とすと AudioSource の物ができる、を足した
  （設計 : `.claud/log/v5.0.0.0_sound_design_2026-12-02.txt`）。C++（Audio.dll）は変えていない

---

## 1. アップグレードできるか（結論）

**v4.4.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v4.5.0.0 で開けます。**
シーンの AudioSource はそのまま読みます（足した項目 `Event` は空 = 今まで通り Clip を鳴らす）。**聞こえ方は変わりません。**

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | `using GameEngine;` のファイルで、自分の型 `SoundEvent` / `SoundEventEntry` / `SoundEventMode` / `SoundEventSteal` / `SoundEventEdit` を使っている | 名前がぶつかる。名前空間を付けて書く |
| ゲームのコード | 自分で `Audio` という静的クラスに拡張メソッドなどを足していない限り | 変更は要らない（`Audio` に `PlayOneShot` / `PlayMusic` / `Stop` などが増えただけ） |
| `Assets` に `.soundevent.json` | 置いてある（v4.4 まではその他のアセット） | v4.5 からは **音のイベント（SoundEvent）**。その形でない JSON なら読めない（警告） |
| `Audio.dll` | — | 変わらない（v4.4.0.0 と同じ v_1.5.0） |

### 既存のプロジェクトの確認結果（2026-12-03）

| プロジェクト | EditorVersion | 名前の重複 / `Audio.*` の呼び出し / `.soundevent.json` / AudioSource | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `SoundEvent`（`.soundevent.json`）: `Mode` / `Entries` / `AvoidRepeat` / `Parameter` / `VolumeMin` / `VolumeMax` / `PitchMin` / `PitchMax` / `Output` / `Loop` / `Priority` /
  `MaxInstances` / `Steal` / `Cooldown` / `FadeIn` / `FadeOut` / `MinDistance` / `MaxDistance` / `Rolloff` / `Path` / `Version` / `Changed()` / `SetRandomSeed(seed)` /
  `Choose(parameter)` / `RollVariation()` / `ClipOf(entry)` / `ToJson` / `FromJson` / `SetJson` / `Clone`、定数 `Extension`
- `SoundEventEntry`（`Sound` / `Weight` / `Volume` / `Pitch` / `Delay` / `SwitchValue`）、`SoundEventMode`（`Single` / `Random` / `Sequence` / `Layer` / `Switch`）、
  `SoundEventSteal`（`Oldest` / `Quietest` / `None`）
- `Audio`（静的クラス）: `PlayOneShot(Sound [, Vector3], volume)` / `PlayOneShot(SoundEvent [, Vector3], volume)`（戻り値 = インスタンスの番号。0 = 鳴らさなかった）/
  `Stop(instance, fade)` / `IsPlaying(instance)` / `GetInstanceVolume(instance)` / `InstanceCount(soundEvent)` /
  `PlayMusic(Sound / SoundEvent, crossFade)` / `StopMusic(fade)` / `MusicInstance` / `SetParameter(name, value)` / `GetParameter(name)`
- `engine.Audio`（`AudioSettings`）: 上と同じ物 + `InstancesOf(soundEvent)`
- `AudioSource` : `Event`（SoundEvent）/ `PlayOneShot(SoundEvent, volumeScale)`
- `AssetManager` : `LoadSoundEvent` / `TryLoadSoundEvent` / `Bind(SoundEvent)`（コードで作ったイベントに音の読み方を渡す）/ `ReloadSoundEvent` / `SaveSoundEvent` / `LoadedSoundEvents`
- `AssetKind.SoundEvent`（最後に足した。今までの値は変わらない）
- エディター（internal）: `Inspector.SoundEvent.cs`（`DrawSoundEvent` / `FlushSoundEvent` / `PreviewSoundEvent`、元に戻す `SoundEventEdit`）、`EditorApp.CreateSoundEventSource`、
  `ProjectPanel.CreateSoundEvent`、`EditorTest` の区画 `audio-event`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| `.soundevent.json` | その他のアセット | 音のイベント（Project のアイコン SndEvt、選ぶと Inspector に出る、外で変えたら読み直す） |
| AudioSource の Inspector | — | **Event** の欄が増えた（空なら今まで通り） |
| Project の Create | — | **Sound Event** が増えた（選んでいた音を中に入れる） |
| Hierarchy / シーンビューへのドラッグ | `.soundevent.json` は落とせない | 落とすと、それを鳴らす AudioSource（Spatial、距離はイベントの値）の物ができる（元に戻せる） |
| `AudioSource.PlayOneShot(Sound)` の音 | — | 変わらない（中ではインスタンスの番号を持つようになった。上限 `MaxOneShots` を超えた時に一番古い物を止めるのも同じ。BGM は止めない） |
| 再生を止めた時（`StopAll`） | 鳴っている音を止める | 同じ + BGM / パラメーター / Cooldown の時計も消す |
| Build Game | — | 変えていない（`.soundevent.json` の中の `Assets/...` の音のパスは、今までの JSON のたどり方で入る） |

### 2-3. できていない所（正直に）

- **Inspector の試聴は 1 つの音だけ**（Layer は最初の物。ピッチと Delay は使わない。SoundPreview で鳴らすため）。本当の鳴り方は再生して確かめる
- クロスフェードは音量の直線（等パワーではないので、真ん中で少し小さく聞こえる）
- 位置を付けた `Audio.PlayOneShot` の音はその場に留まる（物について行かない。ついて行かせたい時は `AudioSource.PlayOneShot`）
- AudioSource.Event の音には `Time`（Seek）が効かない
- 鳴っている途中でイベントの値を変えても、鳴っている音には効かない（次に鳴らす時から）。`MaxInstances` はイベントのアセットごと（どの物の音も数える）
- **audio-bench（64 本 + 6 バス + リバーブ + EQ 2）は今日のこの PC で 5.2〜7.3 % と揺れた**（SD4 の時は 4.7〜5.5 %）。v4.4.0.0 のエディターと交互に測っても同じ値なので SD5 で重くなったのではない。
  テストのしきい値（6 % を超えたら失敗）は変えていないので、全体のテストで落ちることがある（下の 4）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v4.5.0.0)` で開く（v4.4.0.0 以前も残っているので、版の選択で戻せます）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 足した型と同じ名前の自分の型
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(SoundEvent|SoundEventEntry|SoundEventMode|SoundEventSteal|SoundEventEdit)\b' |
  ForEach-Object { "[script : name added in v4.5] $($_.Path):$($_.LineNumber)" }
# .soundevent.json (音のイベントとして読まれる)
Get-ChildItem Assets -Recurse -Include *.soundevent.json -ErrorAction SilentlyContinue | ForEach-Object { "[sound event : now a SoundEvent] $($_.FullName)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **音のイベント** : 選び方 Random（重み。**Avoid Repeat** で直前の N 個を選ばない。重みが偏っていても続けて同じ物にならない）/ Sequence（順に）/ Layer（全部いっしょ。1 つのインスタンス）/
  Switch（`Audio.SetParameter` の値に一番近い `SwitchValue`。名前は大文字小文字を区別しない）/ Single。鳴らすごとに音量 × ピッチを min〜max で揺らす、音ごとの音量 / ピッチ / **Delay**
- **数の上限** : `MaxInstances` に達したら `Steal` で一番古い物 / 一番小さい物を止めて鳴らす、または鳴らさない。**Cooldown** : 前に鳴らしてからその秒の間の要求は無視
- **フェード** : `FadeIn`（鳴らし始め）/ `FadeOut`（AudioSource の Stop の時）。`Audio.Stop(id, fade)` も
- **BGM** : `Audio.PlayMusic` は前の BGM と crossFade 秒で入れ替わる（前の物は 0 になったら消す）。ループし、Music のバスへ（イベントの Output があればそちら）。同じ物を頼んでも鳴らし直さない
- **持ち主の無い音** : `Audio.PlayOneShot(sound / soundEvent [, position])`。位置を付けると 3D（聞く人は AudioListener / カメラ）。仮想ボイス / Priority / バス / リバーブの送りは AudioSource の音と同じ
- 中のしくみ : 鳴らす物はすべて今までの「1 回鳴らす音（OneShot）」の一般化で持つので、ボイスの管理（実 / 仮想）・バス・**1 フレーム 1 回の C++ の呼び出し** はそのまま

### 計測（RTX 2070 の PC、Release）

| 項目 | 結果 |
|---|---|
| Random の重み 1 / 2 / 7（10000 回） | 1044 / 2006 / 6950 |
| AvoidRepeat 1（3 つ、3000 回） | 続けて同じ物 0 回（993 / 987 / 1020） |
| クロスフェード 0.6 秒 | 0.3 秒で 0.50 / 0.50、終わりで前の物は消え新しい物 1.00 |
| FadeIn 0.5 秒 / FadeOut 0.4 秒 | 0.25 秒で 0.50 / 0.2 秒で 0.50 |
| 位置を付けた PlayOneShot | SFX のバスで 1 m 2.4E-3、500 m 4.9E-5 |
| audio-bench（64 本 + 6 バス + リバーブ + EQ 2）、v4.4.0.0 と交互に 3 回 | v4.4 5.22 / 7.13 / 5.99 %、v4.5 5.15 / 7.26 / 5.96 %（同じ。PC の状態で揺れる） |
| エディターの全体のテスト（--editor-test） | pass 1167 / fail 0（audio-event 27 / 0。audio-bench は全体のテストに入らないので区画で 7 / 0） |

---

## 5. 変更したファイル（v4.4.0.0 → v4.5.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（見本のプロジェクト `CSharp_console/Project` のアセットは変えていない）。

Package では `Editor/TsumugiEngine_v4.5.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/SoundEvent.cs` / `Assets/AssetManager.SoundEvent.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/AudioSystem.cs`（イベント / 持ち主の無い音 / BGM / フェード / 遅らせる）/ `Components/AudioSource.cs`（Event / PlayOneShot(SoundEvent)）/ `Audio.cs` / `Engine.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/AssetDatabase.cs`（AssetKind.SoundEvent）/ `Serialization/SceneSerializer.cs`（SoundEvent をパスで書く） |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/Inspector.SoundEvent.cs` / `EditorTest.AudioEvent.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs`（Inspector に出す / ドラッグ）/ `EditorApp.Edit.cs` / `EditorApp.Audio.cs`（CreateSoundEventSource）/ `Inspector.AssetField.cs` / `ProjectPanel.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs`（区画 `audio-event`、全体のテストにも） |
| 変更 | `CSharp_console/Engine.props`（4.5.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/index.html`（生成） |
| 追加 | `.claud/log/v4.5.0.0_sound_sd5_2026-12-03.txt` / `.claud/rereasenote/rereasenote_v4.5.0.0.md` |
