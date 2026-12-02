# Tsumugi Engine v4.2.0.0 リリースノート

- 前の版 : v4.1.0.0（develop `96db15a`）
- この版 : v4.2.0.0（ブランチ `feature/v42-sound-sd2`。develop へのマージ前）
- 日付 : 2026-12-02
- **v5.0 サウンドシステムの 2 段目（SD2）**。AudioSource の Spatial を本当の 3D（X3DAudio : 左右 / 前後の定位・ドップラー・コーン・減衰の曲線）にし、
  鳴っている音が多い時の **実ボイスの上限と仮想ボイス（Priority）** を足した。カットシーンの Audio の区間も役の位置で 3D に鳴らせる
  （設計 : `.claud/log/v5.0.0.0_sound_design_2026-12-02.txt`）

---

## 1. アップグレードできるか（結論）

**v4.1.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v4.2.0.0 で開けます。**
シーン / プレハブの AudioSource は今までの項目をそのまま読みます。足した項目は既定値（Spatial Blend 1 / Rolloff Linear / Doppler Level 1 / Cone 360・360・0 / Priority 128）で、
**Spatial を付けていない AudioSource は今まで通りに聞こえます**。

聞こえ方が変わるのは **Spatial を付けた AudioSource**（下の 2-2）だけです。

| 確認する物 | 当てはまる時 | 影響 |
|---|---|---|
| シーン / プレハブの AudioSource | `"Spatial": true` の物がある | 左右 / 前後に定位し、動くとドップラーで高さが変わる（2-2）。今まで通りにしたい時は Spatial Blend を 0 にして、距離の音量は自分で付ける / Doppler Level を 0 にする |
| シーン / プレハブ / コード | 65 個以上の音を同時に鳴らしている | 64 個を超えた分は Priority の低い物 → 聞こえにくい物から仮想ボイス（音が出ない。位置は進む）。Project Settings > Audio > Max Real Voices（最大 512）で上げられる |
| ゲームのコード（`Scripts/**/*.cs`） | `using GameEngine;` のファイルで、自分の型 `AudioRolloff` / `AudioVoiceDebug` を使っている | 名前がぶつかる（`GameEngine.AudioRolloff` / `AudioVoiceDebug` を足した）。名前空間を付けて書く |
| カットシーン（`.cutscene.bin`） | v4.2 で書き出した `.bin` を古いエンジンで読む | 読めない（bin の形 3）。v4.2 は形 1 / 2 / 3 を読むので、今までの `.bin` はそのまま使える |
| `Audio.dll` | 自分で古い `Audio.dll` を置いている | `Audio_UpdateEx` が無いと音の更新で例外になる。エンジンと同じ版の `Audio.dll` を使う（Package / Build Game は同じ版を入れる） |

### 既存のプロジェクトの確認結果（2026-12-02）

| プロジェクト | EditorVersion | 名前の重複 / AudioSource / カットシーン | 判定 |
|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 該当なし（AudioSource もカットシーンも使っていない） | **そのまま上げてよい** |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 該当なし | **そのまま上げてよい** |

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー（public）

- `AudioSource` : `SpatialBlend` / `Rolloff` / `DopplerLevel` / `ConeInnerAngle` / `ConeOuterAngle` / `ConeOuterVolume` / `Priority`（保存される項目）、`IsVirtual`、`Attenuation(distance)`
- `AudioRolloff`（列挙 : `Linear` / `Inverse` / `InverseSquare`）
- `AudioListener.DopplerFactor`
- `AudioSettings` : `MaxRealVoices` / `DefaultMaxRealVoices`（64）/ `RealVoices` / `VirtualVoices` / `DebugVoice(Entity)`
- `AudioStats` : `RealVoices` / `VirtualVoices` / `SourcesProcessedLastFrame`
- `AudioVoiceDebug`（構造体。確認 / テスト用 : 左右 / 全体の出力、周波数の比、仮想か、3D か）
- `ProjectSettings.MaxRealVoices`（Project Settings > Audio）
- `CutsceneAudioSection` : `Spatial` / `MinDistance` / `MaxDistance`、`CutsceneAudioTrack.AddSpatialSection(...)`
- `Engine.CutsceneAudioDebug`（確認用）
- C++（Audio.dll）: `Audio_UpdateEx` / `Audio_GetVoiceDebug`（今までの関数は残した。`Audio_Update` は `Audio_UpdateEx` を 3D 無しで呼ぶ）
- エディター（internal）: `EditorTest` の区画 `audio-3d` / `audio-voices`、Inspector の AudioSource の減衰のグラフ、シーンビューの AudioSource のギズモ

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| Spatial の AudioSource : 左右 / 前後 | 変わらなかった（距離で音量だけ） | 聞く人の向き（AudioListener の Transform、無ければカメラ）から見た方向で定位する（X3DAudio） |
| Spatial の AudioSource : 距離の音量 | C# で Min〜Max をまっすぐ下げた | 同じ形（Linear）を C++ の曲線で掛ける。Rolloff で Inverse / InverseSquare も選べる |
| Spatial の AudioSource : 動いた時 | 高さは変わらなかった | ドップラーで変わる（Doppler Level 1。340 m/s より速い動きは瞬間移動として無視） |
| Spatial の AudioSource : Max Distance より遠い（Linear） | 音量 0 で鳴らし続けた | 仮想ボイス（XAudio2 のボイスを止める。位置は進み、近づくと続きから鳴る。`IsPlaying` は true） |
| 同時に鳴る音が 64 を超えた時 | 全部鳴らした | 超えた分は仮想ボイス（Priority → 聞こえる大きさの順） |
| 1 フレームに調べる AudioSource | 全部 | 鳴っている物 / 頼みの来た物 / 付けた・置き換えた物 / PlayOneShot の持ち主 + 一覧の一部（1 フレーム最大 1024 個） |
| ref で Clip だけ差し替えた PlayOnStart の AudioSource（1025 個以上ある時） | 次のフレームで鳴った | 一覧を回る間（数フレーム）遅れることがある。`Play()` を呼べば次のフレームで鳴る（1024 個以下なら今まで通り） |
| カットシーンの bin | 形 2 | 形 3（Audio の区間に 3D の項目）。形 1 / 2 も読む |

---

## 3. アップグレードの手順

1. （念のため）プロジェクトのフォルダをコピーしておく / git にコミットしておく
2. 下の **確認スクリプト** をプロジェクトのフォルダで実行し、出た物を 1 / 2-2 の表で確かめる
3. ランチャーでプロジェクトを選び、`Package (TsumugiEngine_v4.2.0.0)` で開く（v4.1.0.0 以前も残っているので、版の選択で戻せます）

### 確認スクリプト（PowerShell。プロジェクトのフォルダで実行）

```powershell
# 足した型と同じ名前の自分の型
Get-ChildItem Scripts -Recurse -Include *.cs -ErrorAction SilentlyContinue |
  Select-String -Pattern '\b(class|struct|enum|interface|record)\s+(AudioRolloff|AudioVoiceDebug)\b' |
  ForEach-Object { "[script : name added in v4.2] $($_.Path):$($_.LineNumber)" }
# 聞こえ方が変わる AudioSource (Spatial を付けた物)
Get-ChildItem Assets -Recurse -Include *.scene.json,*.prefab.json -ErrorAction SilentlyContinue |
  Select-String -Pattern '"Spatial"\s*:\s*true' -List | ForEach-Object { "[AudioSource : 3D / doppler in v4.2] $($_.Path)" }
```

何も出なければ、そのまま上げて問題ありません。

---

## 4. 新しい機能（概要）

- **3D の音（X3DAudio）** : 方向（左右 / 前後）、距離の減衰の曲線（Linear / Inverse / InverseSquare）、Spatial Blend（2D と 3D を混ぜる）、
  ドップラー（Doppler Level × AudioListener の Doppler Factor）、コーン（Inner / Outer / Outer Volume。ステレオの音にも効く）
- **ボイスの管理** : 実ボイスの上限（Max Real Voices。既定 64）、Priority（0〜256）、仮想ボイス（位置は C# が実際の時間 × ピッチで進め、戻ると Seek して続ける）
- **鳴っている物だけを処理** : 止まった AudioSource が 5000 個でも 0.014 ms（v4.1 は 0.052 ms）
- **エディター** : Inspector に減衰のグラフ（再生中は聞く位置までの距離 / 仮想か / 位置）、シーンビューで選んだ AudioSource の Min / Max の球とコーン、
  Cutscene Editor の Audio の区間に Spatial / Min Distance / Max Distance
- **カットシーン** : 役の下の Audio トラックの区間で Spatial を付けると、その役の位置で 3D に鳴る（ドップラーは無し）

---

## 5. 変更したファイル（v4.1.0.0 → v4.2.0.0）

**削除したファイル : なし / 名前を変えたファイル : なし**

### 5-1. プロジェクト側で確認するファイル

なし（見本のプロジェクト `CSharp_console/Project` のアセットは変えていない）。

Package では `Editor/TsumugiEngine_v4.2.0.0/` が増え（前の版は残る）、ランチャーは新しい版を選びます。

### 5-2. エンジン（ランタイム。書き出したゲームにも入る）

| 状態 | ファイル |
|---|---|
| 変更 | `Audio/Source/XAudio.h` / `XAudio.cpp` / `audioDll.cpp`（Audio.dll） |
| 変更 | `CSharp_console/GameEngine.Runtime/Native/AudioNativeMethods.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Components/AudioSource.cs` / `AudioListener.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/AudioSystem.cs`（ほぼ書き直し） |
| 変更 | `CSharp_console/GameEngine.Runtime/Systems/CutsceneSystem.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Assets/Cutscene.cs` / `CutsceneJson.cs` / `CutsceneBinary.cs` |
| 変更 | `CSharp_console/GameEngine.Runtime/Ecs/ComponentPool.cs`（internal の `IndexOf`） |
| 変更 | `CSharp_console/GameEngine.Runtime/Engine.cs` / `ProjectSettings.cs` |

### 5-3. エディター / その他

| 状態 | ファイル |
|---|---|
| 追加 | `CSharp_console/GameEngine.Editor/Inspector.Audio.cs` / `EditorTest.Audio3D.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/Inspector.cs` / `EditorApp.Lights.cs` / `CutsceneEditor.Draw.cs` |
| 変更 | `CSharp_console/GameEngine.Editor/EditorTest.cs`（区画 `audio-3d` / `audio-voices`、全体のテストにも）/ `EditorTest.Audio.cs`（ベンチの表示） |
| 変更 | `CSharp_console/Engine.props`（4.2.0.0） |
| 変更 | `Docs/Manual/template.html` / `index.html`（生成）、`Docs/Reference/index.html`（生成） |
| 追加 | `.claud/log/v4.2.0.0_sound_sd2_2026-12-02.txt` / `.claud/rereasenote/rereasenote_v4.2.0.0.md` |
