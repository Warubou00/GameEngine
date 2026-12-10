# Tsumugi Engine v7.0.0.0 リリースノート

- 前の版 : v6.7.0.0（develop `bd4b2fb`）
- この版 : v7.0.0.0（ブランチ `feature/bp6-bone-physics`）
- 日付 : 2026-12-11
- **Bone Physics（BP6）: 見本と文書**。BP1〜BP6 で揺れもの（髪 / スカート / リボンの骨の揺れ）の道のりはここで終わり。
  - **Assets > Create Bone Physics Samples** : 人形 3 体のシーン `Assets/Scenes/bonephysics_demo.scene.json`（円を走る / 横から風 / 往復してテレポート）、`Assets/Samples/BonePhysics/Doll.bonephysics.json` とマテリアル 5 つ、スクリプト `Scripts/BonePhysicsDemo.cs`（Space で止める / 動かす、R で Reset）。
  - Package の SampleProject に Girl の見本 `Assets/Scenes/bonephysics_girl.scene.json`（Idle / Walk / Dash の 3 人）と `Girl.bonephysics.json`（Auto Setup にスキンを使って作った物）。
  - Auto Setup : 当たりが鎖の骨（根元を除く）を飲み込む時は半径を縮め、注意を出す（Girl の腰のカプセルがスカートを 11〜15 cm 飲み込み、骨が 3.5 倍に伸びていた）。
  - C++（Physics.dll）: 線分の当たりで子の粒を押した後、親からの長さを戻す（押した分は向きの変化になる）。横の拘束で引かれた骨を骨の長さの 1.1 倍までに抑える。
  - マニュアルに節「見本 (v7.0)」「値の選び方」「困った時 (刺さる / 暴れる / すき間)」。

---

## 1. アップグレードできるか（結論）

**v6.7.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v7.0.0.0 で開けます。**
型 / 欄 / ファイルの形は変えていません（足しただけ）。`.bonephysics.json` の形も同じです。
**揺れ方が少し変わります** : 当たりに押された骨や、スカートの横の拘束で引かれた骨が伸びなくなりました（骨の長さの 1.1 倍まで）。伸びて見えていたスカート / 髪は、少し短く・まとまって見えます。値を変える必要はありません。

| 確認する物 | 影響 |
|---|---|
| ゲームのコード | そのまま（足しただけ : `Engine.GetBonePhysicsChains`） |
| シーン / Prefab | そのまま |
| `.bonephysics.json` | そのまま。Auto Setup をもう一度押しても、ある当たりは直さない（新しく足す当たりだけ縮める） |
| 揺れ方 | 伸びが減る（上のとおり）。伸びの無いキャラクターは同じ |
| C++ の DLL | Physics.dll を作り直した（口は同じ） |

### 既存のプロジェクトの確認結果（2026-12-11）

| プロジェクト | 版 | `BonePhysics` / `BoneSim` の名前 | `.bonephysics.json` | 判定 |
|---|---|---|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | 3.0.0.0 | 無し | 無し | そのまま上げてよい |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | 2.1.0.0 | 無し | 無し | そのまま上げてよい |
| `CSharp_console/Project`（見本） / `Package/Project/SampleProject` | — | — | — | そのまま（見本が増えただけ） |

確かめる PowerShell（プロジェクトのフォルダを `$p` に入れる）:

```powershell
$p = "D:\TumugiEngineProject\PazzleGame\PazzleGame"; Get-ChildItem $p -Recurse -File -Include *.cs,*.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj|Library)\\' } | Select-String -Pattern 'BonePhysics|BoneSim' -List | Select-Object Path; Get-ChildItem $p -Recurse -Filter *.bonephysics.json -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\Library\\' } | Select-Object FullName
```

何も出なければ、そのまま上げてかまいません。揺れものを使っているプロジェクトは、再生してスカート / 髪の形を目で確かめてください。

---

## 2. 確認が必要な所

### 2-1. 足した型 / メンバー

- 実行時 : `Engine.GetBonePhysicsChains(entity)`（結べた鎖 : 根元の名前 / グループ / 粒の番号）
- エディター :
  - `BonePhysicsSamples.Write(database, assets)` / `Folder` / `ScenePath` / `AssetPath` / `Script` / `Dolls` / `ScriptText`
  - メニュー Assets > Create Bone Physics Samples
- 見本のスクリプト（プロジェクト）: `BonePhysicsDemo`（コンポーネント）/ `DollMotion` / `BonePhysicsDemoSystem`

### 2-2. 動きが変わった所

| 変わった所 | 以前 | 今 |
|---|---|---|
| 線分の当たり（Segment Collision）で子の粒を押す | 押しただけ（根元の近くが当たると骨が最大 1.6 倍に伸びた） | 押した後に親からの長さを戻す（向きが変わる） |
| 横の拘束（Lateral）の後 | もう一度 点の当たりだけ | 骨が 1.1 倍より伸びていれば親の方へ戻してから、点の当たり |
| Auto Setup の体の当たり | スキンから測った大きさのまま | 根元以外の鎖の骨が中に入るなら、粒の太さ + 1 cm 空けて半径を縮め、Console に注意 |

### 2-3. 決まり

- 見本の人形の部品は骨の子の MeshRenderer（BonePhysics は MeshRenderer の付いた子を骨と見ない）。
- 見本は何度書いても同じバイト列（シーンは除く : 物の Id が変わる）。スクリプトは中身が同じなら書き直さない（スクリプトのビルドを起こさない）。
- 往復の人形は端で 1 秒に 720 度まで振り向く（一度に 180 度回すと、揺れものはテレポートと見なして揺れも一緒に回す）。

### 2-4. できていない所（正直に）

- **Girl の Walk / Dash で、スカートの根元の次の骨（4 cm）が太ももに押されて最大 1.5〜1.9 倍に伸びる**（数 cm）。根元は動かないので、太ももがスカートの中へ入ると、押し出しと長さの両方は守れない。Idle は 1.03 倍。目で見て大きな破れは無いが、すき間の判定はユーザーの目で（メッシュの布の段に進むかを決める）。
- Package の SampleProject の `fbx_girl.scene.json` の Girl は 1 つのメッシュで SkinnedMesh が無く、骨で曲がらない（前から）。見本の `bonephysics_girl` は `CreateAnimated` で作り直したので曲がる。fbx_girl は直していない。
- 粒どうしの当たり（髪と髪）、メッシュの布はない。

---

## 3. アップグレードの手順

1. ランチャーで版 7.0.0.0 を選んでプロジェクトを開く（6.7.0.0 以前のエディターも Package に残してある）
2. 揺れものの見本を見る時は Assets > Create Bone Physics Samples → `Assets/Scenes/bonephysics_demo.scene.json` を開いて再生

---

## 4. 変えたファイル / 足したファイル / 消したファイル

### 変えたファイル（リポジトリ）

| ファイル | 変えた所 |
|---|---|
| `CSharp_console/Engine.props` | 版 7.0.0.0 と履歴 |
| `Physics/Source/boneSim.cpp` | 線分の当たりの後に長さを戻す、横の拘束の後に伸びを 1.1 倍まで |
| `CSharp_console/GameEngine.Runtime/Engine.cs` | GetBonePhysicsChains |
| `CSharp_console/GameEngine.Editor/BonePhysicsSamples.cs` | 見本を書く（Write / 人形の部品 / マテリアル） |
| `CSharp_console/GameEngine.Editor/BonePhysicsAutoSetup.cs` | 鎖の骨を飲み込む当たりを縮める |
| `CSharp_console/GameEngine.Editor/EditorApp.cs` | メニュー Create Bone Physics Samples |
| `CSharp_console/GameEngine.Editor/GameEngine.Editor.csproj` | 見本のスクリプトを埋め込む |
| `CSharp_console/GameEngine.Editor/EditorTest.cs` | 節 bonephysics6（bonephysics の節と全体にも入る）/ bonephysics-girl / bonephysics6-view |
| `.gitignore` | `*.bonephysics.json` を入れる |
| `Docs/Manual/template.html` / `index.html`、`Docs/Reference/index.html` | 見本 / 値の選び方 / 困った時（作り直し） |

### 足したファイル（リポジトリ）

- `CSharp_console/GameEngine.Editor/EditorTest.BonePhysics6.cs`
- `CSharp_console/Project/Scripts/BonePhysicsDemo.cs`（見本のスクリプトの正本）
- `CSharp_console/Project/Assets/Samples/BonePhysics/`（Doll.bonephysics.json、マテリアル 5 つ、.meta）と `.meta`
- `CSharp_console/Project/Assets/Scenes/bonephysics_demo.scene.json`（と .meta）
- `.claud/rereasenote/rereasenote_v7.0.0.0.md`（これ）
- `.claud/log/v7.0.0.0_bone_physics_bp6_2026-12-11.txt`

### 足したファイル（Package。リポジトリには入らない）

- `Package/Editor/TsumugiEngine_v7.0.0.0/`（前の版のフォルダは残す）
- `Package/Project/SampleProject/Assets/Models/fbx/sampleGirl/Girl_reskininng/Girl.bonephysics.json`
- `Package/Project/SampleProject/Assets/Scenes/bonephysics_girl.scene.json`

### 消したファイル

- なし

### テスト

- エディター（Release）: bonephysics6 7 / 0（+ 古い Game.dll の確認）
  - 見本を書く : 7 ファイル（マテリアル 5 / Doll.bonephysics.json（鎖 3 行 = 15 本、当たり 13）/ シーン、スクリプトは Scripts へ）、2 回目も同じバイト列
  - シーン : 人形 3 体に BonePhysics + BonePhysicsDemo、横の風、部品 217
  - 3 体とも 15 本の鎖、注意なし
  - 再生 5 秒 : 走る人形の髪が横へ 41 mm 振れる、風の人形の髪が風下（+X）へ 65 mm、テレポート 1 回（解く方も 1 回見た）、骨の伸びは最大 1.07〜1.12 倍（直す前は 1.6 倍）
  - Build Game : 書き出し 5〜9 秒、.bonephysics.json が Data に入る、ゲームで BonePhysicsDemo が動く、150 フレームでエディターと差 0（439 の物、誤差 0）
- bonephysics（BP1〜BP6 をまとめた節）: 56 / 0（lateral は 1.102 倍 ≤ 1.1 の境目で通る。C++ の伸びの抑えの後）
- bonephysics-girl（`--project Package/Project/SampleProject`）: 2 / 0
  - Girl の Auto Setup : 鎖 15 本（髪 5 / スカート 8 / リボン 2）、当たり 13（全部スキンから）。腰 18.1 → 2.4 cm、頭 14.3 → 8.2 cm、背骨 11.6 → 10.0 cm に縮めた
  - Idle / Walk / Dash の 3 人 : SkinnedMesh 3 つ、15 / 15 / 15 本、骨の伸び 1.03 / 1.46 / 1.92 倍
- 目で見た（PrintWindow）: 人形 3 体の揺れ、Girl 3 人のスカート（大きな破れは見えない。すき間の最後の判定はユーザー）
- 全体 `--editor-test` : 1404 / 3
  - help の「この版のマニュアル」: 版を上げた後にマニュアルを作り直してエディターをビルドし直していなかった（テストの前の手順の抜け）。直して help の節 18 / 0
  - audio-stream の音の糸の CPU 3.173 %（< 3 %）: 時間で揺れる物。節だけで 24 / 0
  - sprites の光線の当たり : 前の版から出ていた物
