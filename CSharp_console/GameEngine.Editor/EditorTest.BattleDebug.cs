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
        check(words("Attacks").Contains("必殺技") && words("Attacks").Contains("極太レーザー") && words("Attacks").Contains("近づいて爆発") && words("Options").Contains("くり返す") && words("State").Contains("命中 0"), "[battle-debug] the panel shows the keys and the state");

        // 1 回押す = 1 回だけ。案山子に当たる
        foreach (var (key, name, kind, frames, look) in new[] { (Keys.D1, "barrage", "Bullets", 420, 130), (Keys.D2, "funnel", "Bullets", 420, 215), (Keys.D3, "blast", "Explosions", 620, 400), (Keys.D4, "scatter", "Explosions", 700, 330), (Keys.D6, "glass", "Glasses", 480, 215), (Keys.D7, "ultimate", "Glasses", 1810, 330), (Keys.D8, "laser", "Explosions", 960, 500), (Keys.D9, "rings", "Glasses", 300, 80) })
        {
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 5; f++) yield return 0;
            Input.SimulateKeyPress(key);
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
            }
            check(begun == 1 && !attacking() && count(kind) > 0 && lean > 1, $"[battle-debug] {name} : once for one key, and it hits the dummy ({begun} times, bullets {count("Bullets")} / explosions {count("Explosions")} / glass {count("Glasses")}, leans {lean:F0} degrees)");
        }

        // 瞬間移動 : 詰める → 離れる
        Input.SimulateKeyPress(Keys.R);
        for (int f = 0; f < 10; f++) yield return 0;
        check(hits() == 0 && MathF.Abs(apart() - 7.5f) < 0.01f, "[battle-debug] R clears the hits and puts everything back");
        Input.SimulateKeyPress(Keys.D5);
        for (int f = 0; f < 90; f++) yield return 0;
        var near = apart();
        Input.SimulateKeyPress(Keys.D5);
        for (int f = 0; f < 90; f++) yield return 0;
        check(near < 4.5f && apart() > 7, $"[battle-debug] 5 : closes in, then gets away ({near:F1}, {apart():F1})");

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

        // 自動
        Input.SimulateKeyPress(Keys.D0);
        var auto = 0;
        before = false;
        for (int f = 0; f < 700; f++) { yield return 0; if (attacking() && !before) auto++; before = attacking(); }
        Input.SimulateKeyPress(Keys.Back);
        for (int f = 0; f < 5; f++) yield return 0;
        check(auto >= 2 && !attacking(), $"[battle-debug] 0 plays the attacks in order, Backspace stops ({auto})");

        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
