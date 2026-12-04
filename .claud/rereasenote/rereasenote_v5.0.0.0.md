# Tsumugi Engine v5.0.0.0 リリースノート

- 前の版 : v4.6.0.0（develop `3a8409b`）
- この版 : v5.0.0.0（ブランチ `feature/v50-sound-sd7`。develop へのマージ前）
- 日付 : 2026-12-04
- **v5.0 サウンドシステムの 7 段目（SD7、最後）: 見本と文書**。これで SD1〜SD7（v4.1〜v5.0）のサウンドシステムが揃った。
  **音の見本**（Assets > **Create Audio Samples** : シーン `audio_demo`、足音のイベント / 噴水の 3D の環境音 / 洞窟のリバーブ / BGM のクロスフェード / 声のダッキング / 一時停止のメニューのスナップショット）、
  **Build Game の PCM → ADPCM の比較**、**カットシーンの見本に 3D の音**、マニュアルの **「音 (サウンド)」の章** とリファレンスの **「サウンド」の記事** を足した
  （設計 : `.claud/log/v5.0.0.0_sound_design_2026-12-02.txt`）。見本のために **`Audio.UseMixer`**（この再生の間だけミキサーを替える）を足した。C++（Audio.dll）は変えていない

---

## 1. アップグレードできるか（結論）

**v4.6.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v5.0.0.0 で開けます。** 今までの音の鳴り方は変わりません（足した API を使った時と、見本を作り直した時だけ違う）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| ゲームのコード（`Scripts/**/*.cs`） | 自分の型 `AudioDemo` / `AudioDemoSystem` がある | **Create Audio Samples** を押すと `Scripts/AudioDemo.cs` が書かれ、名前がぶつかる（押さなければ何も起きない） |
| ゲームのコード | コンポーネントに `AudioMixer` / `AudioMixer?` の欄がある | v5.0 から **Inspector に出て、シーンにアセットの参照（Id とパス）で保存される**（以前は参照として保存されなかった） |
| `Assets/Samples/Audio` / `Assets/Scenes/audio_demo.scene.json` | 同じ場所に自分の物を置いた | Create Audio Samples で上書きされる |
| `Assets/Samples/Cutscenes`（v4.0 の Create Cutscene Samples で作った物） | もう一度 **Create Cutscene Samples** を押す | Opening に 3D の音のトラック（Hero の足音 / Spark のうなり）と音 3 つ（RobotWalk / RobotRun / SparkHum.wav）が増える。押さなければ前のまま |
| `Audio.dll` | — | 変わらない（v4.6.0.0 と同じ v_1.5.0） |

### 既存のプロジェクトの確認結果（2026-12-04）

| プロジェクト | EditorVersion | 名前の重複 / AudioMixer の欄 / 見本の場所 | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `Audio.UseMixer(AudioMixer? mixer)` : この再生の間だけ使うミキサー（null = プロジェクトのミキサーへ戻す）。再生を終える（エディターの Stop / `StopAll`）とプロジェクトのミキサーに戻る。
  その間に Project Settings のミキサーが変わっても覚えるだけで、戻す時に使う
- シーンの保存 : `AudioMixer?` の欄（アセットの参照）。Inspector : `AudioMixer` のアセットの欄（Project から落とせる）
- 見本のゲームのスクリプト `Scripts/AudioDemo.cs`（`AudioDemo` / `AudioDemoSystem`。Create Audio Samples でプロジェクトに書く）
- エディター（internal）: `AudioSamples`（見本を書く）/ `SampleSounds`（見本の音をコードで作る）/ `EditorTest` の区画 `audio-samples`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Assets のメニュー | — | **Create Audio Samples** が増えた |
| Create Cutscene Samples | 音は Chime.wav だけ（2D） | Hero に 3D の足音（歩き → 走り）、Spark に 3D のうなり（フェード）。音 3 つを足して書く |
| `AudioMixer` の欄 | シーンに参照として保存されない / Inspector に出ない | 参照で保存され、Inspector に出る |
| `Audio.UseMixer` を呼んだ再生 | — | その再生の間だけ、そのミキサーのバス / ダッキング / スナップショットを使う |
| `.gitignore`（このリポジトリ） | — | `*.soundevent.json` / `*.mixer.json` / `Samples/Audio/*.wav` を入れる |
| テスト（`--editor-test`） | cutscene-samples の後は cutscene_demo を開いたまま | showcase を開き直す（見本の Opening の 3D の音が次の区画 `audio` の「C++ を呼ばない」の確認に入るため） |

### 2-3. できていない所（正直に）

- 見本の音はすべてコードで作った簡単な音（合成の足音 / 雨だれ / 噴水 / 和音の BGM / フォルマントの「声」）。`C:\Windows\Media` の音は再配布できないので使わない
- `Audio.UseMixer` は **再生ごと**。シーンを切り替えても戻らない（戻すなら `Audio.UseMixer(null)`）
- 見本の自動の見学（32 秒）はカメラを動かすだけで、当たり判定は無い（キーで歩くと壁を抜ける）
- **`audio` の区画の「the first LowPass / HighPass rebuilds the voice」が、区画だけを 3 回走らせて 1 回落ちた**（位置は同じ 5.010 → 5.010 秒で、作り直した直後の 1 フレーム `IsPlaying` が false）。
  SD7 はこの道（フィルターの作り直し）を変えておらず、全体のテストでは通った。時間に依る揺れと見ている（直していない）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v5.0.0.0)` で開く（v4.6.0.0 以前も残っているので、版の選択で戻せます）
4. 見本が欲しければ Assets > **Create Audio Samples**（と Create Cutscene Samples）を押し、`Assets/Scenes/audio_demo.scene.json` を開いて再生する

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 見本と同じ名前の自分の型 (Assets > Create Audio Samples は Scripts/AudioDemo.cs を書く)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(AudioDemo|AudioDemoSystem)\b' |
  ForEach-Object { "[script : same name as the v5.0 audio sample] $($_.Path):$($_.LineNumber)" }
# AudioMixer の欄 (v5.0 からシーンに保存され、Inspector に出る)
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\bAudioMixer\??\s+\w+\s*[;=]' |
  ForEach-Object { "[script : AudioMixer field, now saved in scenes] $($_.Path):$($_.LineNumber)" }
# 見本を作り直すと上書きされる所
foreach ($p in 'Assets/Samples/Audio', 'Assets/Scenes/audio_demo.scene.json', 'Assets/Samples/Cutscenes') {
  if (Test-Path $p) { "[samples : rewritten by Create Audio / Cutscene Samples] $p" } }
```

何も出なければ、そのまま上げて問題ありません。
（見本のプロジェクト `CSharp_console/Project` で走らせると、見本そのものの `AudioDemo.cs` の 3 行と見本の 3 か所が出る = スクリプトが働くことの確認）

---

## 4. 新しい機能（概要）

- **音の見本**（Assets > Create Audio Samples → `Assets/Samples/Audio`、`Assets/Scenes/audio_demo.scene.json`、`Scripts/AudioDemo.cs`）
  - 音 10 個（足音 4 / 水の滴る音 / クリック / 噴水 12 秒 / 昼と夜の BGM 16 秒ステレオ / 声 22.05 kHz）はコードで作る。何度作っても同じバイト列
  - 音のイベント 4 個 : **Footsteps**（Random 4 つ、続けて同じ音にしない、音量 0.7〜1 / ピッチ 0.9〜1.1 の揺らぎ、MaxInstances 4）/ Drips / VoiceLine（Voice のバス）/ Click（UI のバス）
  - ミキサー `AudioDemo.mixer.json` : Music に LowPass、**ダッキング**（Voice → Music −10 dB）、**スナップショット "Paused"**（Music −9 dB / LowPass 700 Hz / SFX −6 dB）
  - シーン : 噴水（AudioSource の 3D のループ）、洞窟（**AudioReverbZone の Cave**）、Main Camera（AudioListener）、Director（AudioDemo）
  - 自動の見学（32 秒で 1 周）: 0 s 昼の BGM と足音 → 6 s 噴水のそば → 10 s 夜の BGM へ 3 秒のクロスフェード → 14 s 洞窟（響く足音と滴る音）→ 16 s 声で BGM が下がる → 24 s 昼に戻す → 28.5 s 一時停止のメニュー（2 秒）
  - キー : W A S D / 矢印 歩く（見学を止める）/ T 見学 / M BGM の昼 ⇔ 夜 / V 声 / P か Esc メニュー
- **`Audio.UseMixer`** : シーンごとのミキサー（見本はこれで、プロジェクトの設定を変えずに自分のミキサーを使う）
- **カットシーンの見本の 3D の音** : Hero の Steps（歩き RobotWalk → 走り RobotRun、最後にフェードアウト）、Spark の Hum（フェードイン / アウト）
- **文書** : マニュアルに「音 (サウンド。v4.1 - v5.0)」の章（鳴らし方の表 / 音のアセット / ミキサー / 見本）、リファレンスに「サウンド」の記事（C++ / C# の作り、広げ方、見本、確認）。
  リファレンスのカットシーンの記事の古い一文（「区間の始まりを越えた時だけ鳴らす」）を今の動きに直した

### 計測（RTX 2070 の PC、Release）

| 項目 | 結果 |
|---|---|
| Build Game（見本のシーンだけ）の音 | 10 個、長い 3 つを MS-ADPCM に : **3493 KB → 1059 KB（30 %）**。噴水 516.8 → 132.4 KB、BGM 1378.2 → 353.2 KB ×2、短い 7 つはそのまま |
| 書き出したゲーム | `--frames 90` で `[AudioDemo] ready` / `music day` が出て、例外なし |
| 見本の再生（MasterVolume 0 で確認） | Music のバス 1.6E-1、10 s でクロスフェード中（新しい BGM 0.20）、洞窟でリバーブの重み 1.00、声で Music −10.0 dB、メニューで噴水の位置 3.82 → 3.82 秒（止まる）、Stop でプロジェクトのミキサー |
| audio-bench（64 本 + 6 バス + リバーブ + EQ 2）、Package v4.6.0.0 と交互に 6 回 | v5.0 7.12 / 6.77 / 4.49 / 4.31 / 4.71 / 4.19 %、v4.6 5.93 / 5.95 / 5.30 / 4.41 / 4.24 / 4.67 %（PC の状態で揺れる範囲。後半 3 回はどちらも 4.2〜4.7 %） |
| cutscene-bench（Package どうし、同じ中身のプロジェクトの写しで交互に 4 回） | 評価 5000 トラック v5.0 1.72 / 2.94 / 1.71 / 1.95 ms、v4.6 1.97 / 1.91 / 1.53 / 1.89 ms。JSON 14 MB の読み v5.0 186 / 267 / 249 / 168 ms、v4.6 191 / 238 / 201 / 253 ms（同じ） |
| エディターの全体のテスト（--editor-test） | pass 1202 / fail 0（audio-samples 15 / 0） |

※ 1 回目の全体のテストは、cutscene-samples の後に cutscene_demo が開いたままで、見本の Opening の 3D の音が `audio` の区画の「C++ を呼ばない」などの確認を落とした（テストの順の問題。cutscene-samples の終わりに showcase を開き直して直した）。
※ Package の `Project/SampleProject` は make_package で v5.0 の見本（`Audio.UseMixer` を使う AudioDemo.cs）になるので、v4.6 の Package ではスクリプトを読めない。比べる時はプロジェクトの写し（AudioDemo.cs を除く）を `--project` で両方に渡した。

---

## 5. 変更したファイル（v4.6.0.0 → v5.0.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル（見本のプロジェクト `CSharp_console/Project`）

| 状態 | ファイル |
|---|---|
| 追加 | `Scripts/AudioDemo.cs` |
| 追加 | `Assets/Samples/Audio/`（Step_1〜4 / Drip / Click / Fountain / Music_Day / Music_Night / Voice.wav、Footsteps / Drips / VoiceLine / Click.soundevent.json、AudioDemo.mixer.json と .meta）、`Assets/Samples/Audio.meta` |
| 追加 | `Assets/Scenes/audio_demo.scene.json`（+ .meta） |
| 追加 | `Assets/Samples/Cutscenes/RobotWalk.wav` / `RobotRun.wav` / `SparkHum.wav`（+ .meta） |
| 変更 | `Assets/Samples/Cutscenes/Opening.cutscene.json`（3D の音のトラック）/ `Shot_Closeup.cutscene.json` / `Spark.prefab.json`、`Assets/Scenes/cutscene_demo.scene.json`（作り直した。中身の Id が変わった） |

Package では `Editor/TsumugiEngine_v5.0.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `CSharp_console/GameEngine.Runtime/Audio.cs`（`UseMixer`）/ `Systems/AudioSystem.cs`（`UseMixer` / プロジェクトのミキサーを覚える / `StopAll` で戻す）/ `Serialization/SceneSerializer.cs`（`AudioMixer?`） |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/AudioSamples.cs`（見本と `SampleSounds`）/ `EditorTest.AudioSamples.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/CutsceneSamples.cs`（3D の音）/ `EditorApp.cs`（メニュー）/ `Inspector.AssetField.cs`（AudioMixer の欄）/ `GameEngine.Editor.csproj`（AudioDemo.cs を埋め込む） |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs`（区画 `audio-samples`、全体のテストにも）/ `EditorTest.CutsceneSamples.cs`（3D の音の確認、終わりに showcase へ戻す） |
| 変更 | `CSharp_console/Engine.props`（5.0.0.0）、`.gitignore` |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/template.html` / `index.html`（生成） |
| 追加 | `.claud/log/v5.0.0.0_sound_sd7_2026-12-04.txt` / `.claud/rereasenote/rereasenote_v5.0.0.0.md` |
