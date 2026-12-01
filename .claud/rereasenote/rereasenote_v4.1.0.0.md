# Tsumugi Engine v4.1.0.0 リリースノート

- 前の版 : v4.0.0.0（develop `8888849`）
- この版 : v4.1.0.0（ブランチ `feature/v41-sound-sd1`。develop へのマージ前）
- 日付 : 2026-12-02
- **v5.0 サウンドシステムの 1 段目（SD1）**。AudioSource に一時停止 / 再生位置 / ピッチ / パン / フィルター / PlayOneShot を足し、
  C++（Audio.dll）の呼び出しを 1 フレーム 1 回にまとめた。v4.0 で約束した「カットシーンの音を区間の途中から鳴らす」もこの版
  （設計 : `.claud/log/v5.0.0.0_sound_design_2026-12-02.txt`）

---

## 1. アップグレードできるか（結論）

**v4.0.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v4.1.0.0 で開けます。**
シーン / プレハブの AudioSource は今までの項目（Clip / Volume / Loop / Play On Start / Spatial / Min Distance / Max Distance）をそのまま読み、同じに聞こえます（足した項目は既定値 : Pitch 1 / Stereo Pan 0 / Low Pass 0 / High Pass 0 / Mute off / Start Time 0）。

聞こえ方が変わるのは、下の 2-2 の 3 つ（エディターの Pause / カットシーンの音）だけです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | `using GameEngine;` のファイルで、自分の型 `AudioStats` を使っている | 名前がぶつかる（`GameEngine.AudioStats` を足した）。名前空間を付けて書く |
| ゲームのコード | `AudioSource` の `IsPlaying` で「止まったか」を見ている | `Pause()` した間も `IsPlaying` は false（Unity と同じ）。`Pause()` は新しい関数なので、今のコードには当てはまらない |
| カットシーン（`.cutscene.json`）の Audio トラック | 区間の途中から再生 / Seek する、一時停止する、Speed を 1 以外にする | 2-2 のとおり鳴り方が変わる |
| `Audio.dll` | 自分で古い `Audio.dll` を置いている | 新しい関数（`Audio_Update` など）が無いと音の更新で例外になる。エンジンと同じ版の `Audio.dll` を使う（Package / Build Game は同じ版を入れる） |

### 既存のプロジェクトの確認結果（2026-12-02）

| プロジェクト | EditorVersion | 名前の重複 / AudioSource / カットシーンの音 | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし（AudioSource もカットシーンの音も使っていない） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `AudioSource` : `Pitch` / `StereoPan` / `LowPass` / `HighPass` / `Mute` / `StartTime`（保存される項目）、`Time`（再生位置。書くと Seek）/ `IsPaused` / `Pause()` / `UnPause()` / `PlayOneShot(Sound, float)`
- `AudioStats`（構造体。`engine.Audio.Stats`）、`AudioSettings.Stats` / `AudioSettings.UpdateMilliseconds`
- `Engine.CutsceneAudioTime`（確認用）
- C++（Audio.dll）: `Audio_PlayAt` / `Audio_PauseVoice` / `Audio_ResumeVoice` / `Audio_Seek` / `Audio_GetTime` / `Audio_SetPitch` / `Audio_SetPan` / `Audio_SetFilter` / `Audio_Update` / `Audio_SetGamePaused` / `Audio_GetStats`（今までの関数は残した）
- エディター（internal）: `EditorTest` の区画 `audio` / `audio-bench`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| エディターの Pause | 鳴っている音は鳴り続けた | 全部の音（カットシーンの音も）を一時停止し、Pause を戻すと続きから鳴る |
| カットシーンの Audio トラック : 区間の途中から再生 / Seek / ループで戻った時 | 次に区間に入るまで鳴らなかった | 区間の中の位置（秒）から鳴る（音の長さより後なら鳴らさない） |
| カットシーンの Pause / Resume | 音を止めて捨て、Resume しても鳴らなかった | 音を一時停止し、Resume で続きから鳴る |
| カットシーンの Speed | 音の速さは変わらなかった | 音の速さ（高さ）にも掛かる（0 なら音も一時停止。最大 4） |
| AudioSystem の C++ の呼び出し | 変わった物ごとに SetVolume / SetLoop / Play / Stop、鳴り終わりは GetPlaying で別に | 1 フレームに 1 回（`Audio_Update`）。何も鳴っていない・変わっていない時は今まで通り 0 回 |
| ボイスの最大のピッチ | 2（XAudio2 の既定） | 4 |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v4.1.0.0)` で開く（v4.0.0.0 以前も残っているので、版の選択で戻せます）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 足した型と同じ名前の自分の型
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+AudioStats\b' |
  ForEach-Object { "[script : name added in v4.1] $($_.Path):$($_.LineNumber)" }
# 鳴り方が変わるカットシーンの音 (Audio トラックを使っているカットシーン)
Get-ChildItem Assets -Recurse -Include *.cutscene.json -ErrorAction SilentlyContinue |
  Select-String -Pattern '"Audio"' -List | ForEach-Object { "[cutscene : audio track plays from the middle / pauses in v4.1] $($_.Path)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **AudioSource** : `Pause()` / `UnPause()`、`Time`（読む / 書くと Seek。コピーから書いても届く）、`Pitch`（0.001〜4）、`StereoPan`、`LowPass` / `HighPass`（1 次のフィルター。初めて使う時だけボイスに付けて、同じ位置から続ける）、`Mute`、`StartTime`、`PlayOneShot`（同じ AudioSource で重ねて鳴らす。最大 256。超えたら古い物から止める）
- **1 フレーム 1 回の C++ の呼び出し** : 変わった値と頼み（Play / Stop / Pause / Resume / Seek）と「再生中か / 位置」を 1 つの配列で送って受け取る
- **エディターの Pause で音も一時停止**（`Audio_SetGamePaused`。Pause() した音は戻しても止まったまま）
- **カットシーンの音** : 途中から / Seek の後 / ループで戻った時は区間の中の位置から、Pause で一時停止、Speed が音の速さに掛かる（3D は SD2 で）
- **`engine.Audio.Stats`** : 読み込んだ音 / ボイス / XAudio2 の処理のスレッドの使用率 / 途切れた回数 / 遅延 / 最後の更新で送った数と時間

---

## 5. 変更したファイル（v4.0.0.0 → v4.1.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（見本のプロジェクト `CSharp_console/Project` のアセットは変えていない）。

Package では `Editor/TsumugiEngine_v4.1.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `Audio/Source/XAudio.h` / `XAudio.cpp` / `audioDll.cpp`（Audio.dll） |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/AudioNativeMethods.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Components/AudioSource.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/AudioSystem.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/CutsceneSystem.cs` / `Assets/Cutscene.cs`（コメント） |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs`（`AudioSettings.Stats` / `UpdateMilliseconds`、`CutsceneAudioTime`） |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/EditorTest.Audio.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs`（区画 `audio` / `audio-bench`、全体のテストに `audio`） |
| 変更 | `CSharp_console/Engine.props`（4.1.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/index.html`（生成） |
| 追加 | `.claud/log/v5.0.0.0_sound_design_2026-12-02.txt` / `.claud/log/v4.1.0.0_sound_sd1_2026-12-02.txt` / `.claud/rereasenote/rereasenote_v4.1.0.0.md` |
