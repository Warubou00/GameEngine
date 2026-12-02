# Tsumugi Engine v4.4.0.0 リリースノート

- 前の版 : v4.3.0.0（develop `0010311`）
- この版 : v4.4.0.0（ブランチ `feature/v44-sound-sd4`。develop へのマージ前）
- 日付 : 2026-12-03
- **v5.0 サウンドシステムの 4 段目（SD4）: ミキサーとエフェクト**。音を **バスの木**（XAudio2 のサブミックスボイス）に通すようにし、
  バスごとの **音量 / Mute / Solo / エフェクト**（Reverb / EQ / Low Pass / High Pass / Echo / Limiter / Compressor）・**メーター**・
  **ダッキング**・**スナップショット**・**リバーブのゾーン（AudioReverbZone）**・ミキサーのアセット（`.mixer.json`）と **Audio Mixer の窓** を足した
  （設計 : `.claud/log/v5.0.0.0_sound_design_2026-12-02.txt`）

---

## 1. アップグレードできるか（結論）

**v4.3.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v4.4.0.0 で開けます。**
シーンの AudioSource はそのまま読みます（足した項目 `Output` は空 = SFX のバス、`ReverbSend` は 1）。`ProjectSettings.json` に `Mixer` が無ければ既定のミキサーです。

**聞こえ方は変わりません**（既定のバスは全部 0 dB・エフェクト無しで、Reverb のバスにはゾーンが無い限り何も送らない）。ただし音の通り道が変わります（下の 2-2）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | `using GameEngine;` のファイルで、自分の型 `Audio` / `AudioMixer` / `AudioBus` / `AudioEffect` / `AudioEffectType` / `AudioEffectParam` / `ReverbPreset` / `AudioDucking` / `AudioSnapshot` / `AudioSnapshotBus` / `AudioReverbZone` / `ReverbZoneShape` / `AudioBusMeter` / `AudioBusAttribute` を使っている | 名前がぶつかる。名前空間を付けて書く（特に **`Audio`**（静的クラス）は短い名前なのでぶつかりやすい） |
| ゲームのコード | 自分の `AudioSource` の使い方 | 変更は要らない。`Output`（バスの名前）/ `ReverbSend` が増えただけ |
| `Assets` に `.mixer.json` | 置いてある（v4.3 まではその他のアセット） | v4.4 からは **ミキサー（AudioMixer）**。ミキサーの形でない JSON なら読めない（警告） |
| `Audio.dll` | 自分で古い `Audio.dll` を置いている | **使えない**（v4.4 の C# は `Audio_CreateBus` などを呼ぶ）。エンジンと同じ版の `Audio.dll` を使う |
| 性能 | 音をたくさん鳴らしている（7.1ch など多チャンネルの出力） | XAudio2 の処理のスレッドが少し重くなる（バスを通る / 既定の Reverb のバスのリバーブが無音でも動く。64 本で約 +0.5 % / 1 コア。下の 4） |

### 既存のプロジェクトの確認結果（2026-12-03）

| プロジェクト | EditorVersion | 名前の重複 / `.mixer.json` / 音のファイル / AudioSource | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし（`Audio` などの型も、`.wav` / `.ogg` / `.mixer.json` も AudioSource も無い） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `Audio`（静的クラス。ゲームのコードから）: `Mixer` / `SetBusVolume(bus, volume)` / `GetBusVolume` / `SetBusMute` / `GetBusMute` / `TransitionTo(snapshot, seconds)` / `CurrentSnapshot` /
  `PauseAll(params string[] except)` / `ResumeAll()` / `IsPausedAll` / `GetBusMeter(bus)`
- `engine.Audio`（`AudioSettings`）: 上と同じ物 + `Mixer`（設定できる。null = 既定）/ `GetBusMeters(editorMeters)` / `GetBusDuckDb(bus)` / `MixerRunning` / `ReverbZone`
- `AudioMixer`（`.mixer.json`）: `Buses` / `Ducking` / `Snapshots` / `ReverbZoneBus` / `Path` / `Version` / `Changed()` / `Find` / `FindSnapshot` / `Root` / `ParentOf` / `IsAncestorOf` / `InTreeOrder` /
  `CreateDefault()` / `ToJson` / `FromJson` / `Clone`、定数 `Extension` / `DefaultBus`（"SFX"）
- `AudioBus`（`Name` / `Parent` / `VolumeDb` / `Mute` / `Solo` / `Effects`）、`AudioEffect`（`Type` / `Enabled` / `Params`、`Create` / `Get` / `Clone` / `ParamsOf(type)` / `Preset`）、
  `AudioEffectType`（`None` / `Reverb` / `EQ` / `LowPass` / `HighPass` / `Echo` / `Limiter` / `Compressor`）、`AudioEffectParam`、`ReverbPreset`（I3DL2 の 30 種）
- `AudioDucking`（`Trigger` / `Target` / `AmountDb` / `ThresholdDb` / `Attack` / `Release`）、`AudioSnapshot`（`Name` / `Buses` / `Find` / `Capture`）、`AudioSnapshotBus`
- `AudioBusMeter`（`Bus` / `Peak` / `Rms` / `Volume` / `PeakDb` / `RmsDb`）
- コンポーネント `AudioReverbZone`（`Shape` / `Radius` / `Size` / `BlendDistance` / `Preset` / `Strength` / `WeightAt`）と `ReverbZoneShape`
- `AudioSource` : `Output`（バスの名前。空 = SFX）/ `ReverbSend`（0〜1）
- `AudioStats` : `Buses` / `BusEffects` / `MixerCallsLastFrame` / `RouteCallsLastFrame`
- `ProjectSettings` : `Mixer`（Audio の欄。`.mixer.json` のパス）
- `AssetManager` : `LoadAudioMixer` / `TryLoadAudioMixer` / `ReloadAudioMixer` / `SaveAudioMixer` / `LoadedAudioMixers` / `IsAudioMixerModified` / `RevertAudioMixers`
- `AssetKind.AudioMixer`（最後に足した。今までの値は変わらない）、属性 `AudioBusAttribute`（Inspector でバスを選ぶ欄）
- C++（Audio.dll、v_1.5.0）: `Audio_CreateBus` / `Audio_DestroyBus` / `Audio_SetBusVolume` / `Audio_SetBusEffects` / `Audio_SetBusPaused` / `Audio_SetBusMeter` / `Audio_GetBusMeters` /
  `Audio_GetBusChannels` / `Audio_SetVoiceOutput`（今までの関数は残した。`AudioStats` の構造体に `buses` / `busEffects` を足した）
- エディター（internal）: `AudioMixerWindow`、`EditorApp.Audio.cs`（GameObject &gt; Audio / ゾーンの範囲）、`EditorTest` の区画 `audio-mixer`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 音の通り道 | ボイス → マスタリングボイス | ボイス → **バス**（既定 : Output が空なら SFX）→ Master のバス → マスタリングボイス。既定のバスは 0 dB なので大きさは同じ |
| カットシーンの音 | マスタリングボイスへ | ミキサーの既定のバス（SFX）へ（バスの音量 / Mute / PauseAll が効く。リバーブには送らない） |
| 試聴（SoundPreview。Inspector / Project の ▶） | マスタリングボイスへ | 変わらない（バスを通さない。ミキサーの値に左右されない） |
| 既定の Reverb のバス | （無かった） | リバーブ（Generic）が常に動く（無音でも XAudio2 の処理が約 0.5 % / 1 コア増える）。音を送るのはシーンに AudioReverbZone がある時の 3D の音だけ |
| `.mixer.json` | その他のアセット | ミキサー（Project のアイコン Mixer、ダブルクリックで Audio Mixer の窓） |
| Project Settings の Audio | Max Real Voices だけ | **Mixer** の欄が増えた（空 = 既定のバス） |
| Build Game | — | Project Settings の Mixer が指す `.mixer.json` も入れる（`AssetDependencies.AddProjectSettings`） |
| GameObject メニュー | — | **Audio**（Audio Source / Audio Reverb Zone / Audio Mixer...）が増えた |
| View メニュー / レイアウト | — | **Audio Mixer** が増えた（レイアウトの窓の一覧にも。既定の並びでは閉じている） |
| 再生を止めた時 | — | 再生中に Audio Mixer の窓でミキサーを変えていたら、**Keep / Revert** を聞く |
| 7.1ch などの出力でのボイスの 3D の行列 | マスタリングボイスのチャンネル数 | 出力先のバスのチャンネル数（既定のバスは出力と同じ数なので同じ。Reverb を持つバスは 2 チャンネルで、行列を左右に畳む） |

### 2-3. できていない所（正直に）

- **性能の目標（64 本 + 3D + 6 バス + リバーブ 1 + EQ 2 で 1 コアの 5 % 以下）はぎりぎり**。この PC（出力 7.1ch = バスが 8 チャンネル）で **4.7〜5.5 %**（2 秒の計測を 6 回、平均 約 5.1 %）。
  内訳 : バスだけ 2.5〜2.6 % / + EQ 2 つで 3.5〜3.7 % / + リバーブと 64 本の送りで 4.7〜5.5 %。ステレオの出力（バスが 2 チャンネル）では軽くなるはずだが、手元に無く測っていない。
  テストは 6 % を超えたら失敗にし、5 % を超えたかは表示だけにした
- 既定の Reverb のバスのリバーブは、ゾーンが無くて誰も送っていなくても動く（上の 2-2。約 0.5 %）。送る物が無い時に止める工夫は次の段に回した
- メーターは **音量の後**（フェーダーの後）を測る（XAudio2 のサブミックスボイスでは、エフェクトのチェーンが音量の後に掛かる）。音量 0 のバスのメーターは 0
- ミキサーの値の変更は Ctrl+Z で戻せない（窓で変えるとすぐファイルに書く。再生中だけは止めた時に Keep / Revert）
- バスの木の深さは 64 まで（C++。それより深いバスは作れない）。バスの数は 65535 まで
- エフェクトの値を移る（スナップショット）時、Reverb のプリセットは途中（半分の所）で切り替わる（混ぜられない）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v4.4.0.0)` で開く（v4.3.0.0 以前も残っているので、版の選択で戻せます）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 足した型と同じ名前の自分の型
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(Audio|AudioMixer|AudioBus|AudioEffect|AudioEffectType|AudioEffectParam|ReverbPreset|AudioDucking|AudioSnapshot|AudioSnapshotBus|AudioReverbZone|ReverbZoneShape|AudioBusMeter|AudioBusAttribute)\b' |
  ForEach-Object { "[script : name added in v4.4] $($_.Path):$($_.LineNumber)" }
# Audio という名前空間 (静的クラス Audio と紛らわしい)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern 'namespace\s+[\w.]*\bAudio\b' | ForEach-Object { "[script : namespace Audio] $($_.Path):$($_.LineNumber)" }
# .mixer.json (ミキサーとして読まれる)
Get-ChildItem Assets -Recurse -Include *.mixer.json -ErrorAction SilentlyContinue | ForEach-Object { "[mixer : now an AudioMixer] $($_.FullName)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **バス** : XAudio2 のサブミックスボイスの木（ProcessingStage を深さで分け、子が先に処理される）。名前 / 親 / エフェクトの種類が変わると作り直し、鳴っている音はつなぎ直す（途切れない）。
  値（音量 / エフェクトの値 / 有効）だけの変更は作り直さない。チャンネル数は出力と同じ（Reverb を持つバスは 2）
- **エフェクト** : Reverb（`XAudio2CreateReverb` + I3DL2 のプリセット 30 種 + Wet/Dry）/ EQ（FXEQ。4 バンド）/ Echo（FXEcho）/ Limiter（FXMasteringLimiter）/
  **Low Pass / High Pass（自前の XAPO。双 2 次）** / **Compressor（自前の XAPO。しきい値 / 比 / Attack / Release / Makeup）**。チェックで有効 / 無効
- **メーター** : バスごとのピーク / RMS（チェーンの最後の VolumeMeter。使う時だけ有効）。`Audio.GetBusMeter` / Audio Mixer の窓（ピークの線は 1.5 秒残る）
- **ダッキング** : Trigger のバスの RMS が Threshold を超えている間、Target のバスを Amount dB 下げる（Attack / Release 秒で）。トリガーのメーターは 1 回の呼び出しでまとめて読む
- **スナップショット** : バスの dB とエフェクトの値の組。`TransitionTo(name, 秒)` で直線で移る（Reverb のプリセットは半分で切り替え）。null でミキサーの値へ
- **Solo** : Solo のバスとその親 / 子だけ鳴る。**PauseAll(except)** : 残すバス（とその子）以外のバスを止める（位置は残る。仮想ボイスの時間も止まる）
- **リバーブのゾーン** : 聞く位置（AudioListener / カメラ）で一番強いゾーンのプリセットと強さを Reverb Zone Bus に入れる（境目は Blend Distance で混ぜる）。外ではリバーブを止める。
  ゾーンがある間、3D の音はチャンネルごとのエネルギーから求めた量 × Reverb Send でリバーブのバスへ送る
- **Audio Mixer の窓** / **Create &gt; Audio Mixer** / Project Settings の **Mixer** / Inspector の **Output** の欄（ミキサーのバスから選ぶ）/ シーンビューのゾーンの範囲
- **呼び出しの少なさ** : 値が変わったバスだけ C++ に送る（何も変わらなければミキサーは 0 回、ダッキングがあればメーターの 1 回）。ボイスの出力先は変わった時だけ（`Audio_SetVoiceOutput`）

### 計測（RTX 2070 の PC、出力 7.1ch、Release）

| 項目 | 目標 | 結果 |
|---|---|---|
| 64 本（3D）+ 6 バス + リバーブ 1（ゾーンの中で全部送る）+ EQ 2 の XAudio2 の処理のスレッド | 1 コアの 5 % 以下 | **4.7〜5.5 %**（平均 約 5.1 %。ぎりぎり / 時々超える。上の 2-3） |
| 同じ 64 本 + 6 バス（エフェクト無し） | — | 2.5〜2.6 % |
| 同じ 64 本 + 6 バス + EQ 2 | — | 3.5〜3.7 % |
| AudioSource 1000 個（64 個鳴らす。既定のミキサー = 無音のリバーブあり） | — | 3.0〜3.2 % / 更新 0.08 ms |
| 何も変わらないフレームのミキサーの C++ の呼び出し | 少ない | 0 回（ダッキングがあれば 1 回）/ つなぎ直し 0 回 |
| エディターの全体のテスト（--editor-test） | 全部通る | pass 1141 / fail 0（help はマニュアルを作り直してもう一度） |

---

## 5. 変更したファイル（v4.3.0.0 → v4.4.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（見本のプロジェクト `CSharp_console/Project` のアセットは変えていない）。

Package では `Editor/TsumugiEngine_v4.4.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `Audio/Source/audioEffects.h` / `audioEffects.cpp`（エフェクトを作る / 値 / 自前の XAPO）/ `audioMixer.cpp`（バス）（Audio.dll） |
| 変更 | `Audio/Source/XAudio.h` / `XAudio.cpp` / `audioDll.cpp`、`Audio/Audio.vcxproj` |
| 追加 | `CSharp_console/GameEngine.Runtime/Audio.cs` / `Assets/AudioMixer.cs` / `Assets/AssetManager.AudioMixer.cs` / `Components/AudioReverbZone.cs` / `Systems/AudioMixerRuntime.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs`（AudioSettings のミキサーの API）/ `ProjectSettings.cs` / `Components/AudioSource.cs` / `Systems/AudioSystem.cs` / `Systems/CutsceneSystem.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/AudioNativeMethods.cs` / `Assets/AssetDatabase.cs` / `Serialization/Attributes.cs` / `Serialization/ComponentRegistry.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/AudioMixerWindow.cs` / `EditorApp.Audio.cs` / `EditorTest.AudioMixer.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs` / `EditorApp.Edit.cs` / `EditorApp.Layouts.cs` / `EditorApp.Lights.cs` / `Inspector.cs` / `ProjectPanel.cs` / `ProjectSettingsWindow.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/GameBuilder.cs` / `AssetDependencies.cs`（Project Settings のミキサーを入れる） |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs`（区画 `audio-mixer`、全体のテストにも）/ `EditorTest.Audio.cs`（audio-bench にミキサーの重さ） |
| 変更 | `CSharp_console/Engine.props`（4.4.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/make_reference.py` / `index.html`（生成） |
| 追加 | `.claud/log/v4.4.0.0_sound_sd4_2026-12-03.txt` / `.claud/rereasenote/rereasenote_v4.4.0.0.md` |
