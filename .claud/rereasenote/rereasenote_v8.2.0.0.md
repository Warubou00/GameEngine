# Tsumugi Engine v8.2.0.0 リリースノート

- 前の版 : v8.1.1.0（ブランチ `fix/meshclusters-hash` `097e092`。develop は v8.1.0.0 `0b87333`）
- この版 : v8.2.0.0（ブランチ `feature/math-utils`）
- 日付 : 2026-12-24
- **ゲーム用の数学の補助**
  - `MathEx` に、数 / 角度 / なめらかな追従 / ベクトル / 回転の関数を足した（以前は `Deg2Rad` / `Rad2Deg` / `LookRotation` だけ）
  - 乱数 `RandomEx`、Vector3 / Vector2 の拡張メソッド `VectorEx` を足した
  - 確認用に `Input.SimulateKeyHold`（キーを押しっぱなしにする）を足した
- **SampleProject の GirlAnmController**（見本。エンジンの外）
  - W A S D で歩き、Shift を押しながらでダッシュする
  - 待機は Idle2 / Look / Idle3 をランダムに切り替える
  - カメラが女の子を追う

---

## 1. アップグレードできるか（結論）

**v8.1.1.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.2.0.0 で開けます。** ファイルの形は変わっていません。今の物の動きと絵も変わりません。
足したのは、新しい型と関数だけです。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / FBX / `.meta` / ProjectSettings.json / Library | 変わらない |
| ゲームのコード | 型が増えただけ（`RandomEx` / `VectorEx`、`MathEx` のメンバー、`Input.SimulateKeyHold`）。`MathEx` は `partial` になった（使い方は同じ） |
| 書き出したゲーム | Player の `GameEngine.Runtime.dll` が新しくなるだけ |
| Package | `Package/Editor/TsumugiEngine_v8.2.0.0/` を足した（前の版も残す） |

### 名前がぶつかるかも知れない所

| 新しい名前 | ぶつかる場合 |
|---|---|
| `GameEngine.RandomEx` / `GameEngine.VectorEx` | ゲームのコードに同じ名前の型があり、`using GameEngine;` と一緒に使う時（CS0104） |
| `VectorEx` の拡張メソッド（`WithX` / `WithY` / `WithZ` / `Flat` / `NormalizedOrZero` / `XZ` / `ToXZ`） | ゲームのコードに、同じ名前の `this Vector3` / `this Vector2` の拡張メソッドがある時（CS0121） |
| `MathEx` の新しいメンバー | 無い（`MathEx` はエンジンの型。ゲームが自分の `MathEx` を持っていても前から同じ） |

※ 乱数を `Random` にしなかったのは、.NET の `System.Random` とぶつかるためです。`Random` にすると、ゲームのコードで `Random` と書くだけで CS0104 になります。

### 既存のプロジェクトの確認結果（2026-12-24、下のスクリプト）

| プロジェクト | 判定 |
|---|---|
| `D:\TumugiEngineProject\PazzleGame\PazzleGame` | そのまま上げてよい（ぶつかる名前 0、自分の Vector3 の拡張メソッド 0） |
| `D:\TumugiEngineProject\AssetCheck\AssetCheckProject` | そのまま上げてよい（0 / 0） |
| `CSharp_console/Project` | そのまま（0 / 0） |
| `Package/Project/SampleProject` | そのまま（1 件は新しい GirlAnmController 自身 / 0） |

---

## 2. 足した関数

角度は度です。左手系で、Yaw は +Z から +X へ回る向きが + です。`deltaTime` を省くと `Time.DeltaTime` を使います。

| 型 | 関数 |
|---|---|
| `MathEx`（数） | `Clamp01` / `Lerp`（t を 0〜1 に収める）/ `LerpUnclamped` / `InverseLerp` / `Remap(value, inMin, inMax, outMin, outMax, clamp)` / `MoveTowards` / `SmoothStep` / `Repeat` / `PingPong` / `Approximately` |
| `MathEx`（角度） | `DeltaAngle`（-180〜180。350 → 10 は +20）/ `MoveTowardsAngle` / `LerpAngle` |
| `MathEx`（追従） | `SmoothDamp(float / Vector3, ref velocity, smoothTime, maxSpeed, deltaTime)`（越えない）/ `Damp(float / Vector3 / Quaternion, target, speed, deltaTime)`（フレームレートに左右されない） |
| `MathEx`（ベクトル） | `MoveTowards(Vector3)` / `ClampLength` / `ProjectOnPlane` / `Angle(Vector3, Vector3)` / `SignedAngle(from, to, axis)` |
| `MathEx`（回転 / 色） | `Euler(x, y, z)` / `FromToRotation` / `Angle(Quaternion, Quaternion)` / `RotateTowards(from, to, maxDegrees)` / `YawOf` / `HsvToRgb` |
| `RandomEx` | `Seed` / `Value` / `Range(float, float)` / `Range(int, int)`（上限は入らない）/ `Chance` / `Sign` / `Pick` / `PickOtherIndex` / `PickOther(list, ref index)`（続けて同じ物を選ばない）/ `Shuffle` / `InsideUnitCircle` / `InsideUnitSphere` / `OnUnitSphere` / `Rotation` / `ColorHsv` |
| `VectorEx` | `WithX` / `WithY` / `WithZ` / `Flat` / `NormalizedOrZero` / `XZ` / `ToXZ` |
| `Input` | `SimulateKeyHold(key, down)`（確認用。次のフレームから `GetKey` が変わる） |

例 :

```csharp
transform.Position = MathEx.Damp(transform.Position, target, 8);                 // なめらかに追う
transform.Rotation = MathEx.RotateTowards(transform.Rotation, MathEx.Euler(0, yaw, 0), 540 * Time.DeltaTime);
var clip = RandomEx.PickOther(idles, ref data.IdleIndex);                         // 前と違う待機
var ground = velocity.Flat().NormalizedOrZero();
```

---

## 3. SampleProject の GirlAnmController（見本）

- 置き場所 : `Package/Project/SampleProject/Assets/Script/GirlAnmController.cs`。シーンは `toon_demo`。
- 操作 :
  - W / A / S / D : カメラから見た前後左右に歩く（斜めも）。進む向きへ、最大 `TurnSpeed` 度 / 秒で体を回す。
  - Shift : 押している間ダッシュ。
  - キーを離すと、減速して待機に戻る。
- 待機 : `idle1/2/3`（Idle2 / Look / Idle3）から、前と違う物をランダムに選ぶ。今の物が終わる `IdleFade` 秒前に切り替える。
- カメラ : `FollowCamera` なら、最初の位置関係のまま追う（向きは変えない）。`Camera` が空なら、シーンの最初のカメラを使う。
- 変えた値 : フィールド `work` を `walk` に直し、`toon_demo.scene.json` も合わせた。初期値は次のとおり。
  - `WalkSpeed` 1.4 / `DashSpeed` 4.2 / `Acceleration` 10 / `TurnSpeed` 540 / `ModelYawOffset` 180
  - `FadeToWalk` 0.25 / `FadeToDash` 0.2 / `FadeToIdle` 0.4 / `IdleFade` 0.5 / `CameraFollowSpeed` 5
- 歩き / ダッシュのクリップは、その場で足踏みする物が前提です。足が滑って見える時は `WalkSpeed` / `DashSpeed` を合わせてください。

---

## 4. 確認

- エディターテスト `math` : pass 29 / fail 0
- エディターテスト `girl-controller`（`--project <SampleProject>` の時だけ動く）: pass 10 / fail 0。開発版と Package の v8.2.0.0 の両方で確認した。
  - 待機で始まる
  - W で前へ 1.40 / 秒（Yaw 180）、Shift で 4.20 / 秒
  - カメラが追う
  - D で右へ（Yaw -90、1 フレーム最大 9 度で回る）
  - 離すと止まって待機
  - 待機がランダムに替わる（Idle3 → Look → Idle2 → Look → Idle3 → Idle2 → Idle3）
  - 再生をやめると元の位置
- ビルド : GameEngine.Editor Release / Debug、Package（同梱の SDK で SampleProject の Game.dll）

---

## 5. 確認用スクリプト（PowerShell）

```powershell
# プロジェクトのフォルダを入れて実行する。新しい名前とぶつかる型 / 拡張メソッドを探す (0 件ならそのまま上げてよい)
$p = 'D:\TumugiEngineProject\PazzleGame\PazzleGame'
$files = Get-ChildItem $p -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\(obj|bin|Library)\\' }
$types = $files | Select-String -Pattern '\b(class|struct|enum|record)\s+(RandomEx|VectorEx)\b'
$ext   = $files | Select-String -Pattern '\b(WithX|WithY|WithZ|Flat|NormalizedOrZero|XZ|ToXZ)\s*\(\s*this\s+(System\.Numerics\.)?Vector[23]\b'
"types : $(@($types).Count), extension methods : $(@($ext).Count)"
$types; $ext
```

---

## 6. 変わったファイル（`git diff --name-status 097e092 feature/math-utils`）

| 状態 | ファイル | 内容 |
|---|---|---|
| A | `CSharp_console/GameEngine.Runtime/MathEx.cs` | `MathEx` の関数、`RandomEx`、`VectorEx` |
| M | `CSharp_console/GameEngine.Runtime/Components/Transform.cs` | `MathEx` を `partial` に（中身は同じ） |
| M | `CSharp_console/GameEngine.Runtime/Input.cs` | `SimulateKeyHold`（確認用） |
| A | `CSharp_console/GameEngine.Editor/EditorTest.Math.cs` | テスト `math` |
| A | `CSharp_console/GameEngine.Editor/EditorTest.GirlController.cs` | テスト `girl-controller` |
| M | `CSharp_console/GameEngine.Editor/EditorTest.cs` | 2 つのセクションを足す。`math` は全体のテストにも入る |
| M | `CSharp_console/Engine.props` | 版を 8.2.0.0 に（履歴に 1 行） |
| M | `Docs/Reference/template.html` / `Docs/Reference/index.html` | 数学の補助の案内、作り直し |
| A | `.claud/rereasenote/rereasenote_v8.2.0.0.md` / `.claud/log/v8.2.0.0_math_utils_2026-12-24.txt` | このファイル / 作業の記録 |

リポジトリの外（Package、git の管理外）:
- `Package/Project/SampleProject/Assets/Script/GirlAnmController.cs`（書き直し）
- `Package/Project/SampleProject/Assets/Scenes/toon_demo.scene.json`（`work` を `walk` に）

消したファイル : 無し
