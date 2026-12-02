# Tsumugi Engine v4.3.0.0 リリースノート

- 前の版 : v4.2.0.0（develop `5c83849`）
- この版 : v4.3.0.0（ブランチ `feature/v43-sound-sd3`。develop へのマージ前）
- 日付 : 2026-12-02
- **v5.0 サウンドシステムの 3 段目（SD3）: 形式とストリーミング**。MS-ADPCM / xWMA の WAV と **Ogg Vorbis（自前の解凍）** を読めるようにし、
  **読み方 3 つ（Decompress / Compressed / Stream）**・ストリームのスレッド・ループ点・音の Inspector（波形 / 試聴 / 取り込みの設定）・
  Build Game の WAV → MS-ADPCM（自前のエンコーダー）を足した（設計 : `.claud/log/v5.0.0.0_sound_design_2026-12-02.txt`）

---

## 1. アップグレードできるか（結論）

**v4.2.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v4.3.0.0 で開けます。**
今までの `.wav` / シーンの AudioSource / `.meta` はそのまま読みます。取り込みの設定が無い `.meta` は既定（Auto）です。

聞こえ方は変わりませんが、**10 秒より長い WAV の読み方** と **Build Game で書き出す長い WAV の形** が変わります（下の 2-2）。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| `Assets` の `.wav` | 10 秒より長い物がある | 読み方が Auto = **Stream**（鳴らしながらファイルから読む。メモリが小さい）になる。今まで通り全部メモリに持ちたい時は、音の Inspector で Load Type を Decompress にする |
| Build Game | 10 秒より長い WAV（Load Type Auto / Stream）がある | 書き出したゲームでは **MS-ADPCM の WAV**（約 1/4。拡張子は .wav のまま）になる。音質を変えたくない時は Build Format を Original にする |
| `Assets` の `.ogg` | 置いてある | 今までは「その他」のアセット。v4.3 からは **Sound** になり、AudioSource に入れて鳴らせる |
| ゲームのコード（`Scripts/**/*.cs`） | `using GameEngine;` のファイルで、自分の型 `SoundInfo` / `SoundLoadType` / `SoundCodec` / `SoundBuildFormat` / `SoundImportSettings` / `SoundPreview` / `AdpcmEncoder` を使っている | 名前がぶつかる。名前空間を付けて書く |
| ゲームのコード | `Sound.Length` を使っている | フィールドからプロパティになった（読み直した時の長さを返す）。書き方は同じ（コードの変更は要らない。Game.dll はエディターがビルドし直す） |
| `Audio.dll` | 自分で古い `Audio.dll` を置いている | 古い `Audio.dll` でも LoadSound は今まで通り（`Audio_LoadSoundEx` が無ければ前の関数で読む）。OGG / 波形 / 読み直し / 試聴は使えない。エンジンと同じ版の `Audio.dll` を使う |

### 既存のプロジェクトの確認結果（2026-12-02）

| プロジェクト | EditorVersion | 名前の重複 / 音のファイル / AudioSource | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし（`.wav` / `.ogg` も AudioSource も無い） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `Sound` : `Info`（`SoundInfo`）/ `Channels` / `SampleRate` / `LoadType` / `LoopStart` / `LoopEnd`。`Length` はフィールド → プロパティ（読み直した長さ）
- `SoundInfo`（構造体 : 長さ / チャンネル / 周波数 / 読み方 / 形式 / ビット / フレーム数 / ループ点 / メモリ / ファイルの大きさ）
- `SoundLoadType`（`Auto` / `Decompress` / `Compressed` / `Stream`）/ `SoundCodec`（`Pcm` / `Float` / `Adpcm` / `Xwma` / `Vorbis`）/ `SoundBuildFormat`（`Auto` / `Original` / `Adpcm`）
- `SoundImportSettings`（`.meta` の `"audio"` : `LoadType` / `BuildFormat` / `ForceMono` / `LoopStart` / `LoopEnd`、`ReadMeta` / `WriteMeta` / `ForFile`）
- `AssetManager` : `ReloadSound(path)` / `IsSoundLoaded` / `SoundReloadCount` / `GetSoundImportSettings` / `SetSoundImportSettings` / `GetSoundWaveform` / `DecodeSound`
- `SoundPreview`（静的 : エディターの試聴。`Play` / `Stop` / `Seek` / `Time` / `IsPlaying` / `Volume`。編集中（ゲームの一時停止）でも鳴る）
- `AdpcmEncoder`（静的 : WAV の読み書き / MS-ADPCM のエンコード / `ConvertForBuild`）
- `AudioStats` : `Streams` / `StreamStarves` / `StreamMemoryBytes` / `StreamThreadUsage`
- C++（Audio.dll）: `Audio_LoadSoundEx` / `Audio_ReloadSound` / `Audio_GetSoundInfo` / `Audio_GetSoundWaveform` / `Audio_DecodeSound` / `Audio_GetLastError` /
  `Audio_SetVoiceIgnoreGamePause`（今までの関数は残した。`Audio_LoadSound` は `Audio_LoadSoundEx` を Auto で呼ぶ）
- エディター（internal）: 音の Inspector（`Inspector.Sound.cs`）、Project の音のタイルの ▶、Build の結果の Sounds、テスト用の Vorbis エンコーダー（`VorbisTestEncoder`）、
  `EditorTest` の区画 `audio-formats` / `audio-stream` / `vorbis-bench`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 10 秒より長い WAV の読み方 | 全部メモリに読んだ | Auto = Stream（250 ms × 3 のバッファでファイルから読む。1 本 200 KB 以下）。位置 / Seek / ループ / Pause は同じに動く |
| Build Game の長い WAV（Auto / Stream） | そのまま入れた | MS-ADPCM の WAV にする（約 1/4。高い音が少しにごる）。短い WAV と OGG はそのまま。Build の結果に音ごとの前後の大きさ |
| `.ogg` | その他のアセット | Sound（Project のアイコン OGG、AudioSource / カットシーンの音に使える） |
| Project で音を選んだ時の Inspector | 選んでいた物のまま | 音の Inspector（波形 / 情報 / 取り込みの設定 / 試聴） |
| 音のファイルを外で書き換えた時 | 読み直さなかった | 同じ Sound のまま読み直す（鳴っていた AudioSource は止まり、PlayOnStart の物はまた鳴る）。中身（時刻 / 大きさ）が同じなら何もしない |
| `.meta` を書き直す時（表示名など） | guid / kind / displayName だけを書いた | 他の項目（`"audio"` など）も残す |
| `Audio.dll` が読めない WAV | 理由が分からなかった | 例外のメッセージに理由（`Audio_GetLastError`。例 : "MS-ADPCM block size mismatch"） |
| MS-ADPCM の Seek / ループ点 | （読めなかった） | 512 サンプル（ファイルの 1 ブロック）の頭に揃う（XAudio2 の決まり） |

### 2-3. できていない所（正直に）

- **xWMA** : 読み込み（`dpds`）と XAudio2 へ渡す所は書いたが、xWMA のファイルを作る物が手元に無く **鳴らして確かめていない**。xWMA は常に Compressed（メモリ）で、Stream にしても Compressed で読む / 波形と DecodeSound は出ない
- **3〜8 チャンネルの OGG**（5.1 など）: Vorbis の並びから WAV の並びに直す所は書いたが、そういうファイルが手元に無く **確かめていない**（確かめたのはモノラル / ステレオ）
- **3 チャンネル以上の MS-ADPCM** は無い（MS-ADPCM はモノラル / ステレオだけ。Build Game では PCM のまま入れて警告を出す）
- **Force Mono** : Build Game の時だけ（エディターでは元のまま鳴る）
- **Vorbis の floor 0**（古いエンコーダーの形。今の libvorbis は使わない）は読めない（読み込みのエラー）
- OGG のテストの素材は、テスト用の自前のエンコーダーで中で作る（リポジトリに OGG のファイルは入れていない）。デコーダーは Windows の FFmpeg の Vorbis のデコーダー（Media Foundation）と比べて差 3e-7 以下（市販のエンコーダー（libvorbis）の 4 ファイルとテスト用の 6 種）

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v4.3.0.0)` で開く（v4.2.0.0 以前も残っているので、版の選択で戻せます）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 足した型と同じ名前の自分の型
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(SoundInfo|SoundLoadType|SoundCodec|SoundBuildFormat|SoundImportSettings|SoundPreview|AdpcmEncoder)\b' |
  ForEach-Object { "[script : name added in v4.3] $($_.Path):$($_.LineNumber)" }
# 10 秒より長い WAV (Stream になる / Build Game で ADPCM になる)。16 bit ステレオ 44.1 kHz で約 1.7 MB より大きい物
Get-ChildItem Assets -Recurse -Include *.wav -ErrorAction SilentlyContinue | Where-Object { $_.Length -gt 1700000 } |
  ForEach-Object { "[wav : maybe longer than 10 s] $($_.FullName) ($([int]($_.Length / 1024)) KB)" }
# OGG (Sound になる)
Get-ChildItem Assets -Recurse -Include *.ogg -ErrorAction SilentlyContinue | ForEach-Object { "[ogg : now a Sound] $($_.FullName)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **形式** : WAV の MS-ADPCM（モノラル / ステレオ）/ xWMA、**Ogg Vorbis（Vorbis I を仕様から自前で書いた。外のライブラリ無し）**
  : 残り（residue）0 / 1 / 2、floor 1、結合（square polar）、ブロックの切り替え、3〜8 チャンネル（WAV の並びに直す）、ページの CRC、壊れたページから先は読まない
- **読み方 3 つ** : Decompress（全部 PCM）/ Compressed（ADPCM・xWMA は XAudio2 がそのまま鳴らす、OGG はメモリから鳴らしながら解凍）/ Stream（ファイルから）。Auto = 10 秒より長いと Stream
- **ストリームのスレッド** : 全部のストリームを 1 本のスレッドで（XAudio2 の OnBufferEnd は SetEvent だけ）。250 ms × 3 のバッファ。Seek はサンプル単位（ADPCM はブロック単位）
- **ループ点** : WAV の `smpl`、OGG の `LOOPSTART` / `LOOPLENGTH`（/ `LOOPEND`）、取り込みの設定の Loop Start / Loop End（秒）
- **音の Inspector** : 波形（チャンネルごと、ループ点の区間に色、試聴の位置の線、クリックでその位置から）/ 情報 / 取り込みの設定 / Play・Loop
- **Project の ▶** : 音のタイルの左下で試聴 / 止める（編集中でも鳴る）
- **Build Game** : 自前の MS-ADPCM のエンコーダー（ブロックごとに 7 つの係数 × 最初の delta を試す。512 サンプルのブロック）、Force Mono、音ごとの前後の大きさ
- **読み直し** : 音のファイルが変わると同じ Sound のまま読み直す（取り込みの設定を変えた時も）

### 計測（RTX 2070 の PC、Release）

| 項目 | 目標 | 結果 |
|---|---|---|
| ストリーム 16 本（OGG 8 / PCM 4 / ADPCM 4、3 秒） | 欠け 0 / スレッド < 3 % / 1 本 < 200 KB | 欠け 0・グリッチ 0 / 2.1 % / 平均 142 KB（OGG 193.5 KB・PCM 137.5 KB・ADPCM 43.6 KB） |
| ストリーム 16 本（全部 OGG、3 秒） | 欠け 0 | 欠け 0 / ストリームのスレッド 2.75 % / 1 本 193.5 KB |
| Vorbis の解凍（20 秒のステレオ 44.1 kHz、1 スレッド） | 100 倍速以上 | 597〜748 倍速（libvorbis の 4 ファイルでは 609〜900 倍速） |
| Seek（メモリ : PCM / ADPCM / OGG Decompress） | < 1 ms | 平均 0.015〜0.031 ms、最大 0.365 ms |
| Seek（ストリーム : OGG / PCM / ADPCM） | < 30 ms | 平均 0.08〜0.82 ms、最大 1.56 ms |
| 波形（20 秒の OGG、1024 列） | — | 31 ms |
| 解凍の差（同じ音の PCM と比べた相対の差） | 小さい | MS-ADPCM 0.033 / OGG（テスト用のエンコーダー）0.031 |
| エディターの全体のテスト（--editor-test） | 全部通る | pass 1116 / fail 0 |

---

## 5. 変更したファイル（v4.2.0.0 → v4.3.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**（`WavLoader::Load` は `WavLoader::Parse` に置き換えた。C++ の中だけ）

### 5-1. プロジェクト側で確認するファイル

なし（見本のプロジェクト `CSharp_console/Project` のアセットは変えていない）。

Package では `Editor/TsumugiEngine_v4.3.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 追加 | `Audio/Source/byteSource.h` / `msAdpcm.h` / `msAdpcm.cpp` / `oggVorbis.h` / `oggVorbis.cpp` / `soundStream.h` / `soundStream.cpp`（Audio.dll） |
| 変更 | `Audio/Source/XAudio.h` / `XAudio.cpp` / `audioDll.cpp` / `soundLoaderBase.h` / `wavSoundLoader.h` / `wavSoundLoader.cpp`、`Audio/Audio.vcxproj` |
| 追加 | `CSharp_console/GameEngine.Runtime/Assets/AssetManager.Sounds.cs`（LoadSound を Model.cs から移した）/ `SoundImportSettings.cs` / `AdpcmEncoder.cs` |
| 追加 | `CSharp_console/GameEngine.Runtime/Systems/SoundPreview.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/Sound.cs` / `Model.cs` / `AssetDatabase.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/AudioNativeMethods.cs` / `Systems/AudioSystem.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/Inspector.Sound.cs` / `VorbisTestEncoder.cs` / `EditorTest.AudioFormats.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorApp.cs`（音の Inspector）/ `ProjectPanel.cs`（OGG / ▶ / 読み直し）/ `GameBuilder.cs` / `BuildWindow.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs`（区画 `audio-formats` / `audio-stream` / `vorbis-bench`、全体のテストにも） |
| 変更 | `CSharp_console/Engine.props`（4.3.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/index.html`（生成） |
| 追加 | `.claud/log/v4.3.0.0_sound_sd3_2026-12-02.txt` / `.claud/rereasenote/rereasenote_v4.3.0.0.md` |
