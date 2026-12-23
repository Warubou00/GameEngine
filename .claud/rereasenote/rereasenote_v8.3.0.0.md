# Tsumugi Engine v8.3.0.0 リリースノート

- 前の版 : v8.2.0.0（develop `75ecd70`）
- この版 : v8.3.0.0（ブランチ `feature/editor-nav-hlsl`）
- 日付 : 2026-12-24
- **Hierarchy の十字キーで選ぶ物が変わる**
  - 選ぶ物が変わると、Inspector とシーンビューの枠もその物になる
  - 以前は ImGui のキー操作の枠だけが動き、Inspector は前の物のままだった
- **`.hlsl` / `.posteffect.hlsl` をダブルクリックすると Visual Studio で開く**（右クリック > Open でも）

---

## 1. アップグレードできるか（結論）

**v8.2.0.0〜v2.1.0.0 で作ったプロジェクトは、そのまま v8.3.0.0 で開けます。**
- 変わったのはエディターの操作だけです。ファイルの形も、ゲームのコード（Runtime）の型・関数も変わっていません。
- 名前がぶつかる心配もありません。足した型・メンバーはすべてエディターの中の `internal` で、プロジェクトのコードからは見えません。

| 確認する物 | 影響 |
|---|---|
| シーン / マテリアル / FBX / `.meta` / ProjectSettings.json / Library | 変わらない |
| ゲームのコード / エディター拡張（`Assets/**/Editor`） | 変わらない（エディターに足した物は `internal`） |
| 書き出したゲーム | 変わらない（Player の DLL の版の番号だけ） |
| Package | `Package/Editor/TsumugiEngine_v8.3.0.0/` を足した（前の版も残す） |

### 操作が変わる所

| 場面 | v8.2 まで | v8.3 |
|---|---|---|
| Hierarchy にフォーカスがある時の ↑ / ↓ | ImGui の枠が動くだけ | 上 / 下の行の物を選ぶ |
| 同じく ← / → | ImGui の枠が動く・開閉する | ← : 開いていれば閉じる、閉じていれば親を選ぶ / → : 閉じていれば開く、開いていれば最初の子を選ぶ |
| Project の `.hlsl` / `.posteffect.hlsl` をダブルクリック | 何も起きない | Visual Studio で開く（無ければ Windows の関連付け） |

- 名前を書いている間（F2）は、十字キーで選ぶ物は変わりません。
- Hierarchy の木の中では ImGui のキー操作の枠は出なくなりました（キーで動くのは選んでいる物だけ）。

---

## 2. 使い方

**Hierarchy**
- 行を 1 つクリック（またはシーンビューで物を選ぶ）してから、Hierarchy の窓の上で ↑↓←→ を押します。
- 選んだ行が見えていなければ、その行までスクロールします。

**HLSL**
- Project で `.hlsl` をダブルクリックすると、`devenv /edit "<ファイル>"` で開きます。
  - Visual Studio はインストールされている中で一番新しい物を `vswhere -latest` で探すので、この PC では VS2022 になります。
  - Visual Studio が開いていればその窓に、開いていなければ新しく開きます。
- sln は作りません（シェーダーはどの csproj にも入らないため）。
- 保存すると、今までどおりエディターがシェーダーをコンパイルし直します。

---

## 3. 確認

| 確認 | 結果 |
|---|---|
| `--editor-test-section hierarchy-nav`（dev Release エディター） | 8 / 0 PASS |
| 回帰 `objects` / `scenes` | 94 / 0、72 / 0 PASS |
| 全体のテスト（dev Release） | 1640 / 1。失敗の `[sprites] a ray hits the sprite quad` は v8.2.0.0 のエディターでも同じように失敗する（今回の変更とは関係ない。前からある） |
| ビルド | GameEngine.Editor Release / Debug OK（前からある警告だけ） |
| Package のエディター（SampleProject）で `hierarchy-nav` | 8 / 0 PASS |

`hierarchy-nav` で確かめたこと :
- ↓↑ で次 / 前の行が選ばれ、Inspector も同じ物を描く
- ← : 子 → 親、開いている → 閉じる（↓ は閉じた子を飛ばす）
- → : 閉じている → 開く、開いている → 最初の子
- 別の所で選んだ物から続けて動ける。一番上で ↑ を押しても動かない
- 名前を書いている間、フォーカスが無い時は動かない
- `VolumetricCloud.hlsl` と `NightVision.posteffect.hlsl` が `devenv.exe /edit "<フルパス>"` で開く。テストではプロセスを差し替えているので、本当には起動していない

※ 本当に VS2022 の窓が開くところ（ダブルクリックしたとき）は、まだ人の目で見ていません。

---

## 4. 確認用スクリプト（PowerShell）

```powershell
$editor = "D:\GameEngine_git\Package\Editor\TsumugiEngine_v8.3.0.0\Editor\GameEngine.Editor.exe"
& $editor --editor-test --editor-test-section hierarchy-nav --project "D:\GameEngine_git\Package\Project\SampleProject" | Select-String "\[Test\]"
```

---

## 5. Package

- `python Tools/make_package.py` は OK でした（409 s）。`Package/Editor/TsumugiEngine_v8.3.0.0/` を足し、v8.2.0.0 以前の版も残っています。
- Package のエディターで SampleProject を開いて `hierarchy-nav` を流し、**8 / 0 PASS** でした（エディターの版は `8.3.0.0 (75ecd70)`）。
- SampleProject に入れておいた物（`GirlAnmController.cs`、`Plugins/Live2D/Live2D.dll`、Live2D のサンプル）は、作り直した後も残っています。

---

## 6. 変わったファイル（`git diff --name-status 75ecd70 feature/editor-nav-hlsl`）

| 状態 | ファイル | 内容 |
|---|---|---|
| A | `CSharp_console/GameEngine.Editor/EditorApp.HierarchyNav.cs` | Hierarchy の十字キー（行を覚える / ↑↓←→ / スクロール） |
| M | `CSharp_console/GameEngine.Editor/EditorApp.cs` | 木の子窓を `NoNavInputs` に。行の前後で十字キーの処理を呼ぶ |
| M | `CSharp_console/GameEngine.Editor/ScriptEditor.cs` | `OpenFile`（devenv /edit）、`StartProcess`（確認用） |
| M | `CSharp_console/GameEngine.Editor/ProjectPanel.cs` | `.hlsl` / `.posteffect.hlsl` のダブルクリックと右クリック > Open、`OpenShaderFile` |
| M | `CSharp_console/GameEngine.Editor/Inspector.cs` | `LastDrawn` / `LastDrawnFrame`（確認用） |
| A | `CSharp_console/GameEngine.Editor/EditorTest.HierarchyNav.cs` | テスト `hierarchy-nav` |
| M | `CSharp_console/GameEngine.Editor/EditorTest.cs` | セクションを足す。全体のテストにも入る |
| M | `CSharp_console/Engine.props` | 版を 8.3.0.0 に（履歴に 1 行） |
| M | `Docs/Manual/template.html` / `Docs/Manual/index.html` | Hierarchy / Project / キーの表 |
| A | `.claud/rereasenote/rereasenote_v8.3.0.0.md` / `.claud/log/v8.3.0.0_editor_nav_hlsl_2026-12-24.txt` | このファイル / 作業の記録 |

消したファイルはありません。
