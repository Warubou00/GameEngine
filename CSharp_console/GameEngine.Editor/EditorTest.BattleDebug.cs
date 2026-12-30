using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の battle_debug (案山子へ敵の攻撃を出して確かめるシーン) の確認
//   --editor-test --editor-test-section battle-debug --project <SampleProject>
//     - 1 ～ 7 を 1 回押すと、その攻撃が 1 回だけ出て、案山子に当たる (女の子は狙わない)
//     - 9 : 途中でやめる / 0 : 自動 / L : くり返す / T : 案山子が動く / Q E : 距離 / R : 元に戻す / C : カメラ / H : 表示
//   環境変数 BATTLE_SAVE=フォルダ : 撮った絵を PNG で残す
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> battleDebug()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/battle_debug.scene.json");
        if (!File.Exists(full))
        {
            Console.WriteLine("[Test] (battle-debug section skipped : no battle_debug in this project. Use --project <SampleProject>)");
            yield break;
        }
        var save = Environment.GetEnvironmentVariable("BATTLE_SAVE");
        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 2; i++) yield return 0;
        quietBattle();   // 女の子の戦いと体力は battle-player で見る
        for (int i = 0; i < 38; i++) yield return 0;

        var world = World;
        Entity girl = world.Find("Toon Girl"), enemy = world.Find("enemy01"), dummy = world.Find("Training Dummy"), hud = world.Find("Enemy Debug"), camera = world.Find("Main Camera");
        object? of(Entity e, string component, string field)
        {
            var boxed = world.Pools.First(p => p.ComponentType.Name == component).GetBoxed(e.Id)!;
            return boxed.GetType().GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.GetValue(boxed);
        }
        int count(string kind) => (int)of(dummy, "TrainingDummy", kind)!;
        int hits() => count("Bullets") + count("Explosions") + count("Glasses");
        bool attacking() => (bool)of(enemy, "EnemyBattle", "Attacking")!;
        Vector3 at(Entity e) => world.Get<Transform>(e).Position;
        float apart() => (at(enemy) - at(dummy)).Flat().Length();
        string words(string name) => UI.GetWidget(hud)?.GetWidget<UTextBlock>(name)?.Text ?? "";
        void shoot(string name) { if (save != null) captureEditorWindow(Path.Combine(save, name + ".png")); }

        for (int f = 0; f < 200; f++) yield return 0;
        shoot("start");
        check(!attacking() && hits() == 0 && MathF.Abs(apart() - 7.5f) < 0.01f, $"[battle-debug] nothing happens until a key is pressed ({apart():F1} away)");
        check(new[] { "1  魔法1", "2  魔法2", "O  魔法3", "P  魔法4", "6  ガラス1", "G  ガラス1の追撃", "9  ガラス2", "I  ガラス3", "3  大魔法1", "4  大魔法2", "7  必殺技1", "U  必殺技2", "8  ビーム1", "Y  ビーム2", "5  ワープ" }.All(words("Attacks").Contains) && words("Options").Contains("くり返す") && words("State").Contains("命中 0"), "[battle-debug] the panel shows the keys and the state");

        // 1 回押す = 1 回だけ。案山子に当たる
        // 名前は State に出る。rage : 1 = 覚醒の後 / 0 = 前 (技が決める物は、押した時に変わる)
        var keys = Environment.GetEnvironmentVariable("BATTLE_KEYS") ?? "abc";   // a = 覚醒の前の技 / b = 覚醒の後の技 / c = 操作
        foreach (var (key, name, title, kind, rage, frames, look) in new[]
        {
            (Keys.D1, "magic1", "魔法1", "Bullets", 0, 420, 130), (Keys.D2, "magic2", "魔法2", "Bullets", 0, 420, 215), (Keys.D3, "bigmagic1", "大魔法1", "Explosions", 0, 620, 400), (Keys.D6, "glass1", "ガラス1", "Glasses", 0, 480, 215),
            (Keys.D8, "beam1", "ビーム1", "Explosions", 0, 960, 500), (Keys.D9, "glass2", "ガラス2", "Glasses", 0, 300, 80),
            (Keys.D4, "bigmagic2", "大魔法2", "Explosions", 1, 700, 250), (Keys.D7, "ultimate1", "必殺技1", "Glasses", 1, 1810, 330), (Keys.U, "ultimate2", "必殺技2", "Glasses", 1, 1810, 330), (Keys.Y, "beam2", "ビーム2", "Explosions", 1, 960, 330),
            (Keys.O, "magic3", "魔法3", "Bullets", 1, 300, 50), (Keys.P, "magic4", "魔法4", "Bullets", 1, 300, 70), (Keys.I, "glass3", "ガラス3", "Glasses", 1, 240, 45), (Keys.G, "glass1follow", "ガラス1 ＋ ガラス1の追撃", "Glasses", 1, 480, 100)
        })
        {
            if (!keys.Contains(rage == 0 ? 'a' : 'b')) continue;
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 5; f++) yield return 0;
            if (key == Keys.P)   // 渦は、離れるほど弾のすき間が広い (遠いと、止まっている案山子の横を抜ける)。近づけてから
            {
                Input.SimulateKeyHold(Keys.Q, true);
                for (int f = 0; f < 60; f++) yield return 0;
                Input.SimulateKeyHold(Keys.Q, false);
                for (int f = 0; f < 3; f++) yield return 0;
            }
            Input.SimulateKeyPress(key);
            var alone = kind is not null && key is Keys.O or Keys.P or Keys.I;   // 本体は立ったまま
            var shown = false; var flames = 0;
            var begun = 0;
            var was = false;
            var lean = 0.0f;
            for (int f = 0; f < frames; f++)
            {
                yield return 0;
                var now = attacking();
                if (now && !was) begun++;
                was = now;
                lean = MathF.Max(lean, MathEx.Angle(Vector3.Transform(Vector3.UnitY, world.Get<Transform>(dummy).Rotation), Vector3.UnitY));
                if (f == look) shoot(name);
                shown |= words("State").StartsWith(title + "  ");
                flames = Math.Max(flames, world.Pools.FirstOrDefault(p => p.ComponentType.Name == "DarkFlame")?.Count ?? 0);
            }
            check(begun == (alone ? 0 : 1) && !attacking() && shown && (bool)of(enemy, "EnemyRage", "On")! == (rage == 1) && (key != Keys.U || flames > 0) && (key != Keys.D7 || flames == 0) && count(kind) > 0 && lean > 1, $"[battle-debug] {name} : once for one key with its name ({shown}, {begun} times, {flames} flames left), and it hits the dummy ( bullets {count("Bullets")} / explosions {count("Explosions")} / glass {count("Glasses")}, leans {lean:F0} degrees)");
        }

        if (keys.Contains('c')) {
        // ワープ : 詰める → 離れる
        var yaw = (float)of(girl, "StageWalker", "Yaw")!;
        Input.SimulateKeyHold(Keys.A, true);   // 動いて、カメラの向きも変える
        for (int f = 0; f < 30; f++) yield return 0;
        Input.SimulateKeyHold(Keys.A, false);
        { var pool = world.Pools.First(p => p.ComponentType.Name == "StageWalker"); var eye = pool.GetBoxed(girl.Id)!; eye.GetType().GetField("Yaw")!.SetValue(eye, yaw + 60); eye.GetType().GetField("Pitch")!.SetValue(eye, -20.0f); pool.SetBoxed(girl, eye); }
        for (int f = 0; f < 10; f++) yield return 0;
        Input.SimulateKeyPress(Keys.R);
        for (int f = 0; f < 10; f++) yield return 0;
        check(MathF.Abs((float)of(girl, "StageWalker", "Yaw")! + 42) < 0.5f && MathF.Abs((float)of(girl, "StageWalker", "Pitch")! - 9) < 0.5f, "[battle-debug] R turns the camera back to the start");
        check(hits() == 0 && MathF.Abs(apart() - 7.5f) < 0.01f, "[battle-debug] R clears the hits and puts everything back");
        Input.SimulateKeyPress(Keys.D5);
        for (int f = 0; f < 90; f++) yield return 0;
        var near = apart();
        Input.SimulateKeyPress(Keys.D5);
        for (int f = 0; f < 90; f++) yield return 0;
        check(near < 4.5f && apart() > 7, $"[battle-debug] 5 : closes in, then gets away ({near:F1}, {apart():F1})");

        // 連続技 : PageDown で 4 番を選び、Enter で最後まで出す
        for (int i = 0; i < 3; i++) { Input.SimulateKeyPress(Keys.PageDown); for (int f = 0; f < 3; f++) yield return 0; }
        var chosen = words("Route");
        Input.SimulateKeyPress(Keys.Enter);
        var parts = new HashSet<string>(); var lasted = 0;
        for (int f = 0; f < 1200; f++)
        {
            yield return 0;
            var text = words("Route");
            if (text.IndexOf('[') is var open and >= 0) parts.Add(text[(open + 1)..text.IndexOf(']')]);
            if (of(enemy, "EnemyBattle", "Steps") is int[]) lasted = f; else if (f > 5) break;
            if (f == 330) shoot("route4");
        }
        check(chosen.Contains(" 4  後隙 2 秒") && parts.SetEquals(new[] { "魔法1", "魔法2", "ワープ(近く)", "ガラス1の追撃" }) && lasted > 300, $"[battle-debug] PageDown and Enter : plays route 4 ({parts.Count} steps, {lasted / 60.0f:F1} s)");
        Input.SimulateKeyPress(Keys.R);
        for (int f = 0; f < 60; f++) yield return 0;

        // 瞬間移動の途中で R : 終わってから戻る。体の大きさも元のまま
        Input.SimulateKeyPress(Keys.D5);
        for (int f = 0; f < 14; f++) yield return 0;
        Input.SimulateKeyPress(Keys.R);
        for (int f = 0; f < 90; f++) yield return 0;
        check(MathF.Abs(apart() - 7.5f) < 0.01f && world.Get<Transform>(enemy).Scale.X > 0.5f, $"[battle-debug] R during a blink puts the enemy back afterwards ({apart():F1})");

        // 距離
        Input.SimulateKeyHold(Keys.Q, true);
        for (int f = 0; f < 60; f++) yield return 0;
        Input.SimulateKeyHold(Keys.Q, false);
        for (int f = 0; f < 3; f++) yield return 0;
        near = apart();
        Input.SimulateKeyHold(Keys.E, true);
        for (int f = 0; f < 240; f++) yield return 0;
        Input.SimulateKeyHold(Keys.E, false);
        for (int f = 0; f < 3; f++) yield return 0;
        check(near is > 3 and < 4 && apart() > 9 && at(enemy).Flat().Length() < 9.6f, $"[battle-debug] Q / E change the distance, inside the stage ({near:F1}, {apart():F1})");
        Input.SimulateKeyPress(Keys.R);
        for (int f = 0; f < 3; f++) yield return 0;

        // 途中でやめる
        Input.SimulateKeyPress(Keys.D6);
        for (int f = 0; f < 80; f++) yield return 0;
        var on = attacking();
        Input.SimulateKeyPress(Keys.Back);
        for (int f = 0; f < 200; f++) yield return 0;
        check(on && !attacking() && hits() == 0, "[battle-debug] Backspace stops the attack before it goes off");

        // くり返す + 動く案山子
        Input.SimulateKeyPress(Keys.L);
        Input.SimulateKeyPress(Keys.T);
        for (int f = 0; f < 3; f++) yield return 0;
        Input.SimulateKeyPress(Keys.D2);
        int again = 0;
        float farthest = 0;
        bool before = false;
        for (int f = 0; f < 700; f++)
        {
            yield return 0;
            if (attacking() && !before) again++;
            before = attacking();
            farthest = MathF.Max(farthest, MathF.Abs(at(dummy).X));
        }
        check(again >= 2 && farthest > 2.5f && count("Bullets") > 0, $"[battle-debug] L repeats and T moves the dummy ({again} times, {farthest:F1} to the side, {count("Bullets")} hits)");
        Input.SimulateKeyPress(Keys.T);
        Input.SimulateKeyPress(Keys.R);
        for (int f = 0; f < 200; f++) yield return 0;
        check(!attacking() && at(dummy).X == 0, "[battle-debug] R stops repeating, and the dummy goes back");

        // カメラ : 4 つの向きで、敵と案山子が画面に入る (女の子の後ろは除く)
        var good = 0;
        foreach (var view in new[] { "side", "dummy", "top" })
        {
            Input.SimulateKeyPress(Keys.C);
            for (int f = 0; f < 5; f++) yield return 0;
            var eye = world.Get<Transform>(camera);
            bool seen(Entity e) => MathEx.Angle(Vector3.Transform(Vector3.UnitZ, eye.Rotation), at(e) + Vector3.UnitY - eye.Position) < 34;
            if (seen(enemy) && seen(dummy)) good++;
            Input.SimulateKeyPress(view == "top" ? Keys.D6 : Keys.D3);
            for (int f = 0; f < 225; f++) yield return 0;
            shoot("view_" + view);
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 420; f++) yield return 0;
        }
        check(good == 3, $"[battle-debug] C : both can be seen from the side, from behind the dummy and from above ({good})");
        Input.SimulateKeyPress(Keys.C);
        for (int f = 0; f < 60; f++) yield return 0;
        check((bool)of(girl, "StageWalker", "OrbitCamera")! && (at(camera) - at(girl)).Length() < 7, "[battle-debug] C : back to the girl");

        // 女の子は案山子をすり抜けない
        Input.SimulateKeyPress(Keys.H);
        for (int f = 0; f < 3; f++) yield return 0;
        check(UI.GetWidget(hud)?.GetWidget("Panel")?.Visibility == UIVisibility.Collapsed, "[battle-debug] H hides the panel");
        world.Get<Transform>(girl).Position = new Vector3(0, 0, -6);
        var walkers = world.Pools.First(p => p.ComponentType.Name == "StageWalker");
        var w = walkers.GetBoxed(girl.Id)!;
        w.GetType().GetField("Yaw")!.SetValue(w, 0.0f);
        walkers.SetBoxed(girl, w);
        for (int f = 0; f < 10; f++) yield return 0;
        Input.SimulateKeyHold(Keys.W, true);
        var closest = 99.0f;   // 直方体の中心から、縦か横の遠い方 (表面は 0.25)
        for (int f = 0; f < 240; f++)
        {
            yield return 0;
            var off = Vector3.Abs((at(girl) - at(dummy)).Flat());
            closest = MathF.Min(closest, MathF.Max(off.X, off.Z));
        }
        Input.SimulateKeyHold(Keys.W, false);
        for (int f = 0; f < 3; f++) yield return 0;
        check(closest is > 0.35f and < 1, $"[battle-debug] the girl cannot walk through the dummy (never closer than {closest:F2})");

        // 決まった秒数 : 前隙 → 攻撃中 → 後隙 が、残りの秒と一緒に出る
        void fix(bool value) { var pool = world.Pools.First(p => p.ComponentType.Name == "EnemyBattle"); var data = pool.GetBoxed(enemy.Id)!; data.GetType().GetField("Fixed")!.SetValue(data, value); pool.SetBoxed(enemy, data); }
        fix(true);
        Input.SimulateKeyPress(Keys.H);
        Input.SimulateKeyPress(Keys.R);
        for (int f = 0; f < 5; f++) yield return 0;
        Input.SimulateKeyPress(Keys.D6);
        var stages = new List<string>();
        for (int f = 0; f < 480; f++)
        {
            yield return 0;
            foreach (var stage in new[] { "前隙", "攻撃中", "後隙", "待機" }) if (words("State").Contains(stage) && stages.LastOrDefault() != stage) stages.Add(stage);
            if (f == 250) shoot("timing");
        }
        check(string.Join(" ", stages).EndsWith("前隙 攻撃中 後隙 待機"), $"[battle-debug] the state shows the stages of the attack ({string.Join(" > ", stages)})");
        fix(false);

        // 自動
        Input.SimulateKeyPress(Keys.D0);
        var auto = 0;
        before = false;
        for (int f = 0; f < 700; f++) { yield return 0; if (attacking() && !before) auto++; before = attacking(); }
        Input.SimulateKeyPress(Keys.Back);
        for (int f = 0; f < 5; f++) yield return 0;
        check(auto >= 2 && !attacking(), $"[battle-debug] 0 plays the attacks in order, Backspace stops ({auto})");
        }

        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
