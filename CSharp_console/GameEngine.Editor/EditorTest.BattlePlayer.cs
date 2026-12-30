using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の battle_stage で、女の子の戦い方 (GirlCombat / BattleHealth / BattleHud) の確認
//   --editor-test --editor-test-section battle-player --project <SampleProject>
//     a 光の弾   : 3 連射。敵の方を向き、弾が当たって敵の体力が減る。3 発目は大きい
//     c ため     : 押し続けてから離すと、大きな弾が 1 つ出る。普通の弾より大きく減る
//     l ロックオン : 切 → 入で、カメラが敵を追う。もう一度で、追わなくなる / 魔法陣と 王の雫 の間は追わない
//     d 回避     : 入力の向きへ動き、始めは当たらない。入力が無ければ後ろへ
//     j ジャスト : 弾が当たる直前に避けると、まわりが遅くなり、終わると元の速さに戻る。魔法がすぐに出る
//     m 魔法     : 敵の足元に出て、体力が減る
//     h 被弾     : 体力が減り、強い攻撃でのけぞる → 無くなると負け → もう一度で、始めに戻る
//     v 勝ち     : 敵が消えて勝ち → もう一度で、始めに戻る
//     i 登場     : カメラが敵へ近づき、名前が出て、戦いが始まる。Enter で飛ばせる
//     n 瞬間移動 : 詰め寄る / 続けて当てる と離れる。詠唱の途中なら、離れてからやり直す
//     r 覚醒     : 体力が半分で覚醒 → 速い必殺技 (炎が残る) → 速い攻撃 → 勝って、もう一度で元に戻る
//   環境変数 BATTLE_KEYS=出す項目 / BATTLE_SAVE / BATTLE_STEP / BATTLE_FIRST / BATTLE_LAST は、battle と同じ
// ==========================================================================
internal sealed partial class EditorTest
{
    // 前からある確認 (敵の攻撃だけを見る物) では、女の子の戦いと体力を切っておく
    private void quietBattle()
    {
        foreach (var (name, field, value) in new (string, string, object)[] { ("GirlCombat", "Active", false), ("BattleHealth", "Active", false), ("BattleIntro", "Active", false), ("EnemyBattle", "Pace", 1.0f) })   // Pace : 秒を、クリップの秒と比べるため
        {
            if (World.Pools.FirstOrDefault(p => p.ComponentType.Name == name) is not { } pool) continue;
            foreach (var entity in World.GetPool<Transform>().Entities.ToArray().Where(e => pool.Has(e.Id)))
            {
                var data = pool.GetBoxed(entity.Id)!;
                data.GetType().GetField(field)!.SetValue(data, value);
                pool.SetBoxed(entity, data);
            }
        }
    }

    private IEnumerable<int> battlePlayer()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/battle_stage.scene.json");
        if (!File.Exists(full) || !File.ReadAllText(full).Contains("GirlCombat"))
        {
            Console.WriteLine("[Test] (battle-player section skipped : no battle_stage with GirlCombat in this project. Use --project <SampleProject>)");
            yield break;
        }
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        string? env(string name) => Environment.GetEnvironmentVariable(name);
        int number(string name, int otherwise) => int.TryParse(env(name), out var n) ? n : otherwise;
        var save = env("BATTLE_SAVE");
        var keys = env("BATTLE_KEYS") ?? "acldjmqhgvinkr";
        int step = Math.Max(number("BATTLE_STEP", 6), 1), first = number("BATTLE_FIRST", 0), last = number("BATTLE_LAST", 99999);
        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 2; i++) yield return 0;

        var world = World;
        var girl = world.Find("Toon Girl");
        var enemy = world.Find("enemy01");
        var hud = world.Find("Battle HUD");
        object? get(Entity e, string type, string field) { var data = world.Pools.First(p => p.ComponentType.Name == type).GetBoxed(e.Id)!; return data.GetType().GetField(field, any)!.GetValue(data); }
        void set(Entity e, string type, string field, object value) { var pool = world.Pools.First(p => p.ComponentType.Name == type); var data = pool.GetBoxed(e.Id)!; data.GetType().GetField(field, any)!.SetValue(data, value); pool.SetBoxed(e, data); }
        Vector3 at(Entity e) => world.Get<Transform>(e).Position;
        List<Entity> all(string name) => world.GetPool<Transform>().Entities.ToArray().Where(e => world.GetName(e) == name && at(e).Y > -50).ToList();
        float life(Entity e) => (float)get(e, "BattleHealth", "Left")!;
        string state() => get(girl, "GirlCombat", "State")!.ToString()!;
        string clip() => Path.GetFileName(world.Get<Animator>(girl).Clip?.Path ?? "").Replace("Girl_", "").Replace(".anm.fbx", "");
        float off(Entity from, Entity to) => MathEx.Angle(Vector3.Transform(-Vector3.UnitZ, world.Get<Transform>(from).Rotation).Flat(), (at(to) - at(from)).Flat());
        float yaw() => (float)get(girl, "StageWalker", "Yaw")!;
        float yawOff() => MathF.Abs(MathEx.DeltaAngle(yaw(), MathEx.SignedAngle(Vector3.UnitZ, (at(enemy) - at(girl)).Flat(), Vector3.UnitY)));
        void shoot(string name, int f) { if (save != null && f % step == 0 && f >= first && f <= last) captureEditorWindow(Path.Combine(save, $"{name}_{f:d3}.png")); }
        void place(Entity e, Vector3 to) { world.Get<Transform>(e).Position = to; if (e == girl) set(girl, "StageWalker", "LastPosition", to); }
        void rest()   // 敵は立っているだけ。女の子は離れて、敵の方を向く
        {
            set(enemy, "EnemyBattle", "Manual", true);
            place(girl, new Vector3(0, 0, -4)); place(enemy, new Vector3(0, 0, 3.5f));
            world.Get<Transform>(girl).Rotation = MathEx.Euler(0, 180, 0);
            foreach (var e in new[] { girl, enemy }) set(e, "BattleHealth", "Left", (float)get(e, "BattleHealth", "Max")!);
            set(girl, "StageWalker", "Yaw", 0.0f);
        }
        bool has(string type) => world.Pools.Any(p => p.ComponentType.Name == type);
        UWidget? widget(string name) => UI.GetWidget(hud)?.GetWidget(name);
        bool intro() => (bool)get(hud, "BattleIntro", "Running")!;
        if (keys.Contains('i') && has("BattleIntro"))
        {
            // 登場 : カメラが近づき、名前が出て、戦いが始まる。その間は動けない
            // (門から歩いてくる場面は stage-travel で見る。ここでは、敵の紹介が始まる所から数える)
            var eye = world.Find("Main Camera");
            for (int f = 0; f < 700 && (bool)get(hud, "BattleIntro", "Arriving")!; f++) { yield return 0; shoot("arrive", f); }
            float start = -1, closest = 99, name = 0, bars = 1, panels = 1; var length = 0; var from = at(girl); var opened = -1; var played = false;
            Input.SimulateKeyHold(Keys.W, true);
            for (int f = 0; f < 520; f++)
            {
                if (f == 300) Input.SimulateKeyHold(Keys.W, false);
                yield return 0;
                var away = (at(eye) - at(enemy)).Length();
                if (f == 10) start = away;
                if (intro())
                {
                    length = f;
                    closest = MathF.Min(closest, away);
                    if (widget("NamePanel") is { Visibility: not UIVisibility.Hidden }) { name = MathF.Max(name, widget("NameLetter4")!.RenderOpacity); if (opened < 0) opened = f; }
                    if (f == 200) panels = MathF.Max(widget("EnemyPanel")!.RenderOpacity, widget("GirlPanel")!.RenderOpacity);
                    if (f == 200) bars = MathF.Abs(widget("BarTop")!.RenderTransform.Translation.Y);
                    played |= Path.GetFileName(world.Get<Animator>(enemy).Clip?.Path ?? "").Contains("Intro");
                    if (f == 299) check((at(girl) - from).Length() < 0.01f && !(bool)get(enemy, "EnemyBattle", "Attacking")!, "[battle-player] intro : the girl cannot move and the enemy does not attack");
                }
                shoot("intro", f);
            }
            check(start > 8 && closest < 2.6f && played, $"[battle-player] intro : the camera goes to the enemy ({start:F1} -> {closest:F1} away)");
            check(name > 0.99f && panels < 0.01f && bars < 0.01f && opened is > 200 and < 260, $"[battle-player] intro : the name appears ({opened / 60.0f:F1} s), the health bars are hidden");
            check(length is > 400 and < 460 && widget("EnemyPanel")!.RenderOpacity > 0.99f && widget("NamePanel")!.Visibility == UIVisibility.Hidden && (at(eye) - at(girl)).Length() < 7.5f, $"[battle-player] intro : then the battle starts ({length / 60.0f:F1} s)");
            _app.TogglePlay();
            for (int i = 0; i < 3; i++) yield return 0;
            _app.TogglePlay();
            for (int i = 0; i < 60; i++) yield return 0;
            world = World; girl = world.Find("Toon Girl"); enemy = world.Find("enemy01"); hud = world.Find("Battle HUD");
            Input.SimulateKeyPress(Keys.Enter);
            var skipped = -1;
            for (int f = 0; f < 120 && skipped < 0; f++) { yield return 0; if (!intro()) skipped = f; shoot("skip", f); }
            check(skipped is > 5 and < 60, $"[battle-player] intro : Enter skips it ({skipped / 60.0f:F1} s)");
        }
        else if (has("BattleIntro")) set(hud, "BattleIntro", "Active", false);
        for (int i = 0; i < 40; i++) yield return 0;
        void attack(int pattern) => set(enemy, "EnemyBattle", "Request", pattern);
        rest();
        for (int i = 0; i < 30; i++) yield return 0;

        if (keys.Contains('a'))
        {
            rest();
            world.Get<Transform>(girl).Rotation = MathEx.Euler(0, 150, 0);
            var before = life(enemy);
            var seen = new HashSet<Entity>(); var big = new HashSet<Entity>(); var clips = new HashSet<string>();
            for (int f = 0; f < 130; f++)
            {
                if (f is 0 or 12 or 26) Input.SimulateKeyPress(Keys.F);
                yield return 0;
                foreach (var b in all("GirlBullet")) seen.Add(b);
                foreach (var b in all("GirlBigBullet")) big.Add(b);
                clips.Add(clip());
                shoot("shot", f);
            }
            check(seen.Count == 4 && big.Count == 1 && clips.IsSupersetOf(["Shot1", "Shot2", "Shot3"]), $"[battle-player] three shots : 2 small ones, then a big one with 2 small ones ({seen.Count} small, {big.Count} big ; {string.Join(" ", clips)})");
            check(before - life(enemy) > 55, $"[battle-player] the shots hit the enemy ({before - life(enemy):F0} damage)");
            check(state() == "None" && off(girl, enemy) < 8, $"[battle-player] the girl turned to the enemy and is free again ({state()}, {off(girl, enemy):F0} degrees off)");
        }

        if (keys.Contains('c'))
        {
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            var before = life(enemy);
            var count = 0; var charging = false; var known = new HashSet<Entity>();
            Input.SimulateKeyHold(Keys.F, true);
            for (int f = 0; f < 230; f++)
            {
                if (f == 110) { before = life(enemy); Input.SimulateKeyHold(Keys.F, false); }
                yield return 0;
                charging |= state() == "Charge" && all("GirlCharge").Count > 0;
                foreach (var b in all("GirlChargedBullet")) if (known.Add(b)) count++;
                shoot("charge", f);
            }
            check(charging && count == 1, $"[battle-player] holding the button gathers light, letting go shoots one big ball ({count})");
            check(before - life(enemy) is > 70 and < 90 && all("GirlCharge").Count == 0, $"[battle-player] the charged shot hits hard ({before - life(enemy):F0} damage)");
        }

        if (keys.Contains('l'))
        {
            rest();
            set(girl, "StageWalker", "Yaw", 60.0f);
            for (int i = 0; i < 30; i++) yield return 0;
            var free = yaw();
            Input.SimulateKeyPress(Keys.V);
            Input.SimulateKeyHold(Keys.D, true);
            float worst = 0; var mark = false;
            for (int f = 0; f < 150; f++)
            {
                yield return 0;
                if (f > 60) worst = MathF.Max(worst, yawOff());
                mark |= UI.GetWidget(hud)?.GetWidget("LockMark")?.Visibility == UIVisibility.HitTestInvisible;
                shoot("lock", f);
            }
            Input.SimulateKeyHold(Keys.D, false);
            check(MathF.Abs(free - 60) < 0.1f, "[battle-player] without lock-on the camera stays where the player put it");
            check(worst < 12 && mark, $"[battle-player] lock-on : the camera follows the enemy while walking around it (at most {worst:F0} degrees off), the mark is shown");
            Input.SimulateKeyPress(Keys.V);
            yield return 0; yield return 0;
            set(girl, "StageWalker", "Yaw", -100.0f);
            for (int i = 0; i < 40; i++) yield return 0;
            check(MathF.Abs(yaw() + 100) < 0.1f, "[battle-player] pressing again turns lock-on off");
        }

        if (keys.Contains('d'))
        {
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            var from = at(girl);
            Input.SimulateKeyHold(Keys.D, true);
            yield return 0;
            Input.SimulateKeyPress(Keys.ShiftKey);
            float safe = 0;
            for (int f = 0; f < 30; f++) { yield return 0; if ((float)get(girl, "BattleHealth", "Dodge")! > 0) safe += 1 / 60.0f; shoot("dodge", f); }
            Input.SimulateKeyHold(Keys.D, false);
            for (int f = 30; f < 70; f++) { yield return 0; shoot("dodge", f); }
            var moved = at(girl) - from;
            check(moved.X is > 3.0f and < 4.6f && MathF.Abs(moved.Z) < 0.6f, $"[battle-player] the dodge goes where the stick points ({moved.X:F1}, {moved.Z:F1})");
            check(safe is > 0.28f and < 0.45f, $"[battle-player] the dodge is safe for a moment ({safe:F2} s)");
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            from = at(girl);
            Input.SimulateKeyPress(Keys.ShiftKey);
            for (int f = 0; f < 60; f++) { yield return 0; shoot("back", f); }
            moved = at(girl) - from;
            check(moved.Z < -2.5f && off(girl, enemy) < 5 && state() == "None", $"[battle-player] without a direction she hops back and keeps facing the enemy ({moved.Z:F1})");
        }

        if (keys.Contains('j'))
        {
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            attack(0);
            var justs = 0; float slowest = 1, column = -1; var pressed = false; int cast = -1, end = -1;
            var hurt = life(girl);
            for (int f = 0; f < 620; f++)
            {
                yield return 0;
                // 弾が、あと少しで届く時に避ける
                if (!pressed && all("LightBullet").Any(b => (at(b) - at(girl)).Flat().Length() < 1.7f)) { pressed = true; Input.SimulateKeyPress(Keys.ShiftKey); hurt = life(girl); attack(100); }
                justs = (int)get(girl, "GirlCombat", "Justs")!;
                if (justs > 0) slowest = MathF.Min(slowest, Time.DeltaTime * 60);
                if (justs > 0 && cast < 0) { cast = f; }
                if (cast >= 0 && f == cast + 28) Input.SimulateKeyPress(Keys.X);
                if (cast >= 0 && column < 0 && all("FirePillar").Count > 0) column = (f - cast - 28) / 60.0f;
                if (cast >= 0 && end < 0 && f > cast + 10 && Time.DeltaTime > 0.99f / 60) end = f;
                shoot("just", f);
                if (cast >= 0 && f > cast + 260) break;
            }
            check(justs == 1 && MathF.Abs(hurt - life(girl)) < 0.1f, $"[battle-player] dodging at the last moment is a perfect dodge ({justs}), nothing hits");
            check(slowest < 0.3f && end > 0 && MathF.Abs(Time.DeltaTime - 1 / 60.0f) < 1e-5f, $"[battle-player] everything slows down ({slowest:F2}x) and goes back to normal after {(end - cast) / 60.0f:F1} s");
            check(column is >= 0 and < 1.0f, $"[battle-player] the spell comes out right away ({column:F2} s)");
        }

        if (keys.Contains('m'))
        {
            rest();
            place(enemy, new Vector3(3, 0, 1));
            world.Get<Transform>(girl).Rotation = MathEx.Euler(0, 200, 0);
            for (int i = 0; i < 20; i++) yield return 0;
            var before = life(enemy);
            Input.SimulateKeyPress(Keys.X);
            float distance = 99;
            for (int f = 0; f < 290; f++)
            {
                yield return 0;
                foreach (var p in all("FirePillar")) distance = MathF.Min(distance, (at(p) - at(enemy)).Flat().Length());
                shoot("magic", f);
            }
            check(distance < 0.5f && before - life(enemy) is > 100 and < 115, $"[battle-player] the spell appears at the enemy ({distance:F1} away) and hurts it ({before - life(enemy):F0} damage)");
        }

        if (keys.Contains('q') && has("HealItem"))
        {
            // 回復アイテム : 十字キーの右。50 % ずつ、5 個。満タン / 無い時は減らない。やり直すと戻る
            rest();
            var magic = world.Find("Magic HUD");
            int left() => (int)get(girl, "HealItem", "Left")!;
            string text(string name) => UI.GetWidget(magic)!.GetWidget<UTextBlock>(name)!.Text;
            void hp(float value) => set(girl, "BattleHealth", "Left", value);
            for (int i = 0; i < 20; i++) yield return 0;
            Input.SimulateKeyPress(Keys.Right);
            for (int i = 0; i < 60; i++) { yield return 0; if (i == 5) check(left() == 5 && text("SpellName").Contains("満タン"), $"[battle-player] heal : at full health nothing is used ({left()}, {text("SpellName")})"); }
            hp(20);
            Input.SimulateKeyHold(Keys.D, true);
            Input.SimulateKeyPress(Keys.Right);
            var from = at(girl); var early = 0.0f; var effect = false;
            for (int f = 0; f < 60; f++) { yield return 0; if (f == 10) early = life(girl); effect |= all("GirlHeal").Count > 0; shoot("heal", f); }
            Input.SimulateKeyHold(Keys.D, false);
            check(MathF.Abs(life(girl) - 70) < 0.01f && early is > 25 and < 60 && effect && (at(girl) - from).Length() > 2 && left() == 4 && text("ItemCount") == "×4", $"[battle-player] heal : half of the health comes back little by little while running (20 > {early:F0} > {life(girl):F0}, {text("ItemCount")})");
            Input.SimulateKeyPress(Keys.Right);
            for (int i = 0; i < 60; i++) yield return 0;
            check(life(girl) == 100 && left() == 3, $"[battle-player] heal : never more than full ({life(girl):F0}, {left()} left)");
            for (int n = 0; n < 3; n++)
            {
                hp(10);
                Input.SimulateKeyPress(Keys.Right);
                for (int i = 0; i < 60; i++) yield return 0;
            }
            hp(10);
            Input.SimulateKeyPress(Keys.Right);
            for (int i = 0; i < 20; i++) { yield return 0; shoot("empty", i); }
            check(left() == 0 && life(girl) == 10 && text("SpellName").Contains("ありません") && text("ItemCount") == "×0", $"[battle-player] heal : 5 items, then nothing ({life(girl):F0}, {text("SpellName")}, {text("ItemCount")})");
            check(get(girl, "MagicCaster", "Selected")!.ToString() == "Up", "[battle-player] heal : the selected spell stays");
            hp(1);
            attack(5);
            for (int f = 0; f < 560; f++) { yield return 0; if (f == 400) Input.SimulateKeyPress(Keys.Right); }
            check(get(hud, "BattleHud", "Result")!.ToString() == "Lost" && life(girl) == 0, "[battle-player] heal : it cannot be used after the defeat");
            Input.SimulateKeyPress(Keys.Enter);
            for (int i = 0; i < 40; i++) yield return 0;
            check(left() == 5 && life(girl) == 100, $"[battle-player] heal : trying again gives {left()} items");
        }

        if (keys.Contains('h'))
        {
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            attack(5);   // ガラスの刃
            var hurt = false; var down = false; float least = 100, shift = 0; var from = at(girl);
            place(enemy, new Vector3(0, 0, -1.5f));
            for (int f = 0; f < 420; f++)
            {
                yield return 0;
                hurt |= clip() == "Hurt";
                if (hurt) shift = MathF.Max(shift, (at(girl) - from).Length());
                least = MathF.Min(least, life(girl));
                shoot("hurt", f);
            }
            check(hurt && least is > 40 and < 95 && shift > 0.5f, $"[battle-player] a strong attack hurts and pushes the girl back ({least:F0} left, {shift:F1} m)");
            set(girl, "BattleHealth", "Left", 1.0f);
            attack(5);
            for (int f = 0; f < 560; f++)
            {
                yield return 0;
                down |= clip() == "Down";
                shoot("lost", f);
            }
            check(down && get(hud, "BattleHud", "Result")!.ToString() == "Lost" && UI.GetWidget(hud)?.GetWidget("ResultPanel")?.Visibility != UIVisibility.Hidden, "[battle-player] without health she goes down and the battle is lost");
            Input.SimulateKeyPress(Keys.Enter);
            for (int i = 0; i < 40; i++) { yield return 0; shoot("again", i); }
            check(life(girl) == 100 && state() == "None" && clip() != "Down" && get(hud, "BattleHud", "Result")!.ToString() == "Fighting", $"[battle-player] Enter starts again ({life(girl):F0}, {clip()})");
        }

        if (keys.Contains('g'))
        {
            // 必殺技の間は、弾も魔法も届かない。終わった後の後隙は、当たる
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            attack(6);
            string phase() => get(enemy, "EnemyUltimate", "Phase")!.ToString()!;
            void aim(float distance)
            {
                var way = Vector3.Normalize(at(enemy).Flat());
                place(girl, (at(enemy) - way * distance).Flat());
                world.Get<Transform>(girl).Rotation = MathEx.LookRotation(-way, Vector3.UnitY);
            }
            var before = life(enemy);
            var ages = new Dictionary<string, int>();
            var bullets = new Dictionary<string, HashSet<Entity>>();
            float lost = 0, open = 0, closest = 99;
            var columns = 0;
            for (int f = 0; f < 1800 && !(ages.ContainsKey("Recover") && phase() == "None"); f++)
            {
                yield return 0;
                set(girl, "BattleHealth", "Dodge", 1.0f);   // 女の子は、当たらない
                var p = phase();
                var age = ages[p] = ages.GetValueOrDefault(p) + 1;
                if (p is "Icicles" or "Radiance" && age == 30 || p == "Recover" && age == 90) aim(5);
                if (p is "Icicles" or "Radiance" && age is 32 or 44 or 58 || p == "Recover" && age is 92 or 104 or 118) Input.SimulateKeyPress(Keys.F);
                if (p == "Icicles" && age == 150) { aim(5); Input.SimulateKeyPress(Keys.X); }
                foreach (var b in all("GirlBullet").Concat(all("GirlBigBullet")))
                {
                    if (!bullets.TryGetValue(p, out var set_)) bullets[p] = set_ = [];
                    set_.Add(b);
                    if (p is "Icicles" or "Radiance") closest = MathF.Min(closest, (at(b) - at(enemy)).Flat().Length());
                }
                if (world.Pools.FirstOrDefault(q => q.ComponentType.Name == "SpellDamage") is { Count: > 0 }) columns++;
                if (p is "Rise" or "Icicles" or "Royal" or "Radiance") lost = MathF.Max(lost, before - life(enemy));
                if (p == "Recover") open = MathF.Max(open, before - life(enemy));
                shoot("guard", f);
            }
            check(lost == 0 && columns > 0 && bullets.GetValueOrDefault("Icicles")?.Count >= 4 && bullets.GetValueOrDefault("Radiance")?.Count >= 4, $"[battle-player] during the ultimate nothing reaches the enemy ({lost:F0} damage, {string.Join(" / ", bullets.Select(b => $"{b.Key} {b.Value.Count} bullets"))}, never closer than {closest:F1}, spell {columns > 0})");
            check(open > 20, $"[battle-player] afterwards the worn out enemy can be hit ({open:F0} damage)");
        }

        bool blinking() => (bool)get(enemy, "EnemyBlink", "Active")!;
        float apart() => (at(enemy) - at(girl)).Flat().Length();
        if (keys.Contains('k') && has("EnemyCombo"))
        {
            // 体力が半分より上 : 重ね技は出ない。短い間で、次々に攻撃する
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            int started() => (int)get(enemy, "EnemyCombo", "Started")!;
            int waiting() => (get(enemy, "EnemyCombo", "Parts") as System.Collections.ICollection)?.Count ?? 0;
            var (before, count, both, was, fastest, slow) = (started(), 0, 0, false, 0.0f, 0.0f);
            var starts = new List<int>(); var used = new HashSet<string>(); double total = 0, worst = 0; int frames = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            set(enemy, "EnemyBattle", "Manual", false);
            for (int f = 0; f < 3600 && count < 9; f++)
            {
                yield return 0;
                var ms = clock.Elapsed.TotalMilliseconds; clock.Restart();
                if (f > 0) { total += ms; frames++; worst = Math.Max(worst, ms); }
                set(girl, "BattleHealth", "Dodge", 1.0f);
                set(enemy, "EnemyBattle", "Hits", 0);
                var busy = (bool)get(enemy, "EnemyBattle", "Attacking")!;
                if (busy && !was) { count++; slow = 0; starts.Add(f); used.Add(get(enemy, "EnemyBattle", "Chosen")!.ToString()!); }
                if (waiting() > 0) both++;
                if (!busy) slow += 1 / 60.0f;
                if (busy && world.Get<Animator>(enemy) is { Loop: false } a && a.Time > 0.3f) fastest = MathF.Max(fastest, a.Speed);
                was = busy;
                shoot("combo", f);
            }
            if (save == null) Console.WriteLine($"[Test] [battle-player] tempo : {total / frames:F1} ms per frame, slowest {worst:F0} ms");
            var every = starts.Skip(1).Zip(starts, (a, b) => (a - b) / 60.0f).ToArray();
            check(count == 9 && both == 0 && started() == before, $"[battle-player] tempo : above half health the attacks come one at a time ({started() - before} overlapping in {count} attacks)");
            check(used.Contains("2") && !used.Contains("3"), $"[battle-player] tempo : above half health the big orb does not scatter ({string.Join(" ", used.Order())})");
            check(every.Average() < 5.2f, $"[battle-player] tempo : an attack every {every.Average():F1} s ({string.Join(" ", every.Select(v => v.ToString("F1")))})");
            check(MathF.Abs(fastest - 1.5f) < 0.01f, $"[battle-player] tempo : 1.5 times as fast before the awakening ({fastest:F2})");
            set(enemy, "EnemyBattle", "Manual", true); attack(100);
            for (int i = 0; i < 30; i++) yield return 0;
            for (int i = 0; i < 300; i++) yield return 0;
        }

        if (keys.Contains('n') && has("EnemyRage"))
        {
            // 詰め寄る / 続けて当てる : 瞬間移動で離れる
            rest();
            var calm = (float)get(enemy, "EnemyBattle", "RestTime")!;
            set(enemy, "EnemyBattle", "RestTime", 60.0f);   // 攻撃の前の瞬間移動と、間違えないように
            set(enemy, "EnemyBattle", "Manual", false);
            set(enemy, "EnemyBattle", "Timer", 0.0f);
            set(enemy, "EnemyBattle", "Escape", 99.0f);
            for (int i = 0; i < 20; i++) yield return 0;
            var early = blinking();
            place(girl, at(enemy) - Vector3.Normalize((at(enemy) - at(girl)).Flat()) * 1.6f);
            var jumped = -1;
            for (int f = 0; f < 90; f++) { yield return 0; if (jumped < 0 && blinking()) jumped = f; }
            check(!early && jumped is >= 0 and < 10 && apart() > 6, $"[battle-player] pressed : the enemy blinks away when the girl comes too close ({jumped} frames, {apart():F1} away)");

            rest();
            set(enemy, "EnemyBattle", "Manual", false);
            set(enemy, "EnemyBattle", "Timer", 0.0f);
            set(enemy, "EnemyBattle", "Hits", 0);
            set(enemy, "EnemyBattle", "Escape", 0.0f);
            var before = (int)get(enemy, "BattleHealth", "Hits")!; var taken = -1;
            for (int f = 0; f < 900 && taken < 0; f++)
            {
                if (f % 14 == 0) Input.SimulateKeyPress(Keys.F);
                yield return 0;
                if (blinking()) taken = (int)get(enemy, "BattleHealth", "Hits")! - before;
                if (f > 0 && f % 150 == 0) place(girl, at(enemy) - Vector3.Normalize(at(enemy).Flat()) * 5);
                shoot("pressed", f);
            }
            for (int i = 0; i < 70; i++) yield return 0;
            check(taken is >= 8 and < 20, $"[battle-player] pressed : it blinks away after several hits ({taken})");

            // 詠唱の途中 : やめて跳び、同じ攻撃をやり直す
            rest();
            set(enemy, "EnemyBattle", "RestTime", calm);
            set(enemy, "EnemyBattle", "Next", 2);
            set(enemy, "EnemyBattle", "Picked", false);
            set(enemy, "EnemyBattle", "Manual", false);
            set(enemy, "EnemyBattle", "Timer", 0.0f);
            string casting() => (bool)get(enemy, "EnemyBattle", "Attacking")! ? Path.GetFileName(world.Get<Animator>(enemy).Clip?.Path ?? "") : "";
            var first_ = ""; var again = ""; jumped = -1;
            for (int f = 0; f < 700 && again == ""; f++)
            {
                yield return 0;
                set(girl, "BattleHealth", "Dodge", 1.0f);
                if (first_ == "" && casting() != "") { first_ = casting(); set(enemy, "EnemyBattle", "Escape", 99.0f); place(girl, at(enemy) - Vector3.Normalize((at(enemy) - at(girl)).Flat()) * 1.6f); }
                else if (first_ != "" && jumped < 0 && blinking()) jumped = f;
                else if (jumped >= 0 && !blinking() && casting() != "") again = casting();
            }
            check(first_.Contains("Funnel") && jumped > 0 && again == first_ && apart() > 5, $"[battle-player] pressed : while chanting it gives up, blinks and casts the same attack again ({first_}, {again}, {apart():F1} away)");
            set(enemy, "EnemyBattle", "Manual", true); attack(100);
            for (int i = 0; i < 60; i++) yield return 0;
        }

        if (keys.Contains('r') && has("EnemyRage"))
        {
            // 体力が半分 : 覚醒 → 必殺技 → 速い攻撃
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            var max = (float)get(enemy, "BattleHealth", "Max")!;
            string phase() => get(enemy, "EnemyUltimate", "Phase")!.ToString()!;
            bool raging() => (bool)get(enemy, "EnemyRage", "Running")!;
            bool on() => (bool)get(enemy, "EnemyRage", "On")!;
            set(enemy, "EnemyBattle", "Manual", false);
            set(enemy, "EnemyBattle", "Timer", -30.0f);
            set(enemy, "BattleHealth", "Left", max * 0.505f);
            Input.SimulateKeyPress(Keys.F);
            float level() => (float)world.Pools.First(p => p.ComponentType.Name == "EnemyUltimate").ComponentType.Assembly.GetType("GameEngine_console.BattleDusk")!.GetField("Level", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            int began = -1, burst = -1, ended = -1, flamesDuring = 0, flamesAfter = 0; float lowest = 99, near = 99; var eye = world.Find("Main Camera");
            var ages = new Dictionary<string, int>(); var pillars = new HashSet<Entity>(); var half = 0.0f; var guarded = true; float before_ = -1, halfway = -1; float burned = 0, aura = 0; var burning = -1;
            for (int f = 0; f < 2600; f++)
            {
                yield return 0;
                var p = phase();
                if (began < 0 && raging()) { began = f; half = life(enemy); }
                if (began >= 0 && burst < 0 && on()) burst = f;
                if (burst >= 0 && ended < 0 && !raging()) ended = f;
                if (before_ < 0) before_ = level();
                if (raging() && f - began == 90) halfway = level();
                if (raging())
                {
                    if ((f - began) % 14 == 0) Input.SimulateKeyPress(Keys.F);
                    if (f - began is > 60 and < 200) near = MathF.Min(near, (at(eye) - at(enemy)).Length());
                    guarded &= life(enemy) == half;
                }
                if (p != "None" || ended < 0) ages[p] = ages.GetValueOrDefault(p) + 1;
                foreach (var e in all("UltPillar")) pillars.Add(e);
                var flames = all("DarkFlame");
                if (p == "Icicles") flamesDuring = Math.Max(flamesDuring, flames.Count);
                if (p == "Recover") flamesAfter = Math.Max(flamesAfter, flames.Count);
                if (p != "Recover") set(girl, "BattleHealth", "Dodge", 1.0f);
                if (on()) aura = all("RageAura").Count;
                shoot("rage", f);
                if (ages.ContainsKey("Recover") && p == "None") break;
            }
            float span(string name) => ages.GetValueOrDefault(name) / 60.0f;
            check(began >= 0 && burst - began is > 200 and < 220 && ended - began is > 340 and < 370 && near < 4.6f && guarded, $"[battle-player] awakening : at half health it gathers power, bursts after {(burst - began) / 60.0f:F1} s, nothing reaches it, the camera is {near:F1} away");
            check(span("Icicles") is > 8 and < 9.2f && span("Royal") is > 4.8f and < 5.6f, $"[battle-player] awakening : the ultimate follows (icicles {span("Icicles"):F1} s, tear {span("Royal"):F1} s)");
            check(pillars.Count == 2 && flamesDuring + flamesAfter == 0, $"[battle-player] awakening : only {pillars.Count} big icicles, and the first ultimate leaves no flames ({flamesDuring + flamesAfter})");

            // 半分より下 : 速い詠唱、短い休み、ばらばらの順番
            place(girl, new Vector3(0, 0, -6));
            var overlaid = (int)get(enemy, "EnemyCombo", "Started")!;
            check(level() == 1 && before_ == 0 && halfway is > 0.2f and < 0.95f, $"[battle-player] awakening : the sky gets dark while it gathers power ({before_:F1} > {halfway:F1} > {level():F1})");
            int kinds() => (get(enemy, "EnemyCombo", "Parts") as System.Collections.IEnumerable)?.Cast<object>().Select(p => p.GetType().GetField("Kind", any)!.GetValue(p)!.ToString() == "Follow" ? "Glass" : p.GetType().GetField("Kind", any)!.GetValue(p)!.ToString()).Distinct().Count() ?? 0;
            var most = 0; double spent = 0, longest = 0; var watch = new System.Diagnostics.Stopwatch();
            var casts = new List<string>(); var rests = new List<float>(); var speeds = new List<float>(); float idleFor = 0; var was = false; int wildFor = 0;
            for (int f = 0; f < 3000 && casts.Count < 6; f++)
            {
                yield return 0;
                set(girl, "BattleHealth", "Dodge", 1.0f);
                set(enemy, "EnemyBattle", "Since", -99);   // ここでは必殺技を出させない (長いので)
                var busy = (bool)get(enemy, "EnemyBattle", "Attacking")!;
                if (busy && !was) { casts.Add(get(enemy, "EnemyBattle", "Last")!.ToString()!); if (casts.Count > 1) rests.Add(idleFor); idleFor = 0; }
                if (busy && casts.Count > 0 && phase() == "None" && world.Get<Animator>(enemy) is { Loop: false } a && a.Time > 0.3f) speeds.Add(a.Speed);
                if (!busy) idleFor += 1 / 60.0f;
                was = busy;
                if (casts.Count > 0) wildFor++;
                most = Math.Max(most, kinds());
                if (watch.IsRunning) { spent += watch.Elapsed.TotalMilliseconds; longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds); }
                watch.Restart();
                shoot("wild", f);
            }
            if (save == null) Console.WriteLine($"[Test] [battle-player] awakened : {spent / Math.Max(wildFor, 1):F1} ms per frame, slowest {longest:F0} ms");
            check((int)get(enemy, "EnemyCombo", "Started")! - overlaid >= casts.Count && most <= 2, $"[battle-player] awakened : other attacks overlap every attack, at most {most} other kinds ({(int)get(enemy, "EnemyCombo", "Started")! - overlaid} in {casts.Count} attacks)");
            check(casts.Count == 6 && casts.Zip(casts.Skip(1)).All(c => c.First != c.Second) && casts.Distinct().Count() >= 4 && !casts.Contains("2"), $"[battle-player] awakened : attacks in any order ({string.Join(" ", casts)})");
            check(speeds.Count > 0 && speeds.All(v => MathF.Abs(v - 2.3f) < 0.01f) && rests.Max() < 2.2f && aura == 1, $"[battle-player] awakened : 2.3 times as fast, only {rests.Min():F1} - {rests.Max():F1} s between attacks, an attack every {wildFor / 60.0f / 5:F1} s");
            for (int i = 0; i < 700; i++) { yield return 0; set(girl, "BattleHealth", "Dodge", 1.0f); flamesDuring = Math.Max(flamesDuring, all("DarkFlame").Count); if (!(bool)get(enemy, "EnemyBattle", "Attacking")!) break; }

            // 途中でやめると、まだ出ていない重ね技もやめる
            int left() => (get(enemy, "EnemyCombo", "Parts") as System.Collections.ICollection)?.Count ?? 0;
            for (int i = 0; i < 600 && left() == 0; i++) { yield return 0; set(girl, "BattleHealth", "Dodge", 1.0f); set(enemy, "EnemyBattle", "Since", -99); }
            var some = left();
            set(enemy, "EnemyBattle", "Manual", true); attack(100);
            for (int i = 0; i < 30; i++) yield return 0;
            check(some > 0 && left() == 0, $"[battle-player] awakened : stopping the attack stops the others ({some} -> {left()})");
            set(enemy, "EnemyBattle", "Manual", false);

            // 2 回目の必殺技 : 水面に炎が残る
            check(flamesDuring == 0, $"[battle-player] awakened : the other attacks leave no flames ({flamesDuring})");
            var chance = get(enemy, "EnemyRage", "UltimateChance")!;
            set(enemy, "EnemyRage", "UltimateChance", 1.0f); set(enemy, "EnemyBattle", "Since", 99); set(enemy, "EnemyBattle", "Picked", false);
            flamesAfter = 0; var seen_ = 0;
            for (int f = 0; f < 2400; f++)
            {
                yield return 0;
                var p = phase(); var flames = all("DarkFlame");
                if (p == "Icicles") flamesDuring = Math.Max(flamesDuring, flames.Count);
                if (p == "Recover") { seen_++; flamesAfter = Math.Max(flamesAfter, flames.Count); }
                else set(girl, "BattleHealth", "Dodge", 1.0f);
                if (seen_ == 90 && burning < 0 && flames.Count > 0) { set(girl, "BattleHealth", "Dodge", 0.0f); burning = f; burned = life(girl); place(girl, at(flames[0]).Flat()); }
                if (burning >= 0 && f == burning + 90) burned -= life(girl);
                shoot("again", f);
                if (seen_ > 0 && p == "None") break;
            }
            set(enemy, "EnemyRage", "UltimateChance", chance);
            check(flamesDuring >= 2 && flamesAfter >= 5, $"[battle-player] awakened : from the second ultimate on, flames stay on the water ({flamesDuring} while the icicles fall, {flamesAfter} after the light)");
            check(burned is > 5 and < 30, $"[battle-player] awakened : standing in the flames hurts ({burned:F0} in 1.5 s)");

            // 倒す → もう一度 : 覚醒の前に戻る
            rest();
            set(enemy, "BattleHealth", "Left", 5.0f);
            for (int f = 0; f < 420; f++) { if (f % 20 == 0 && life(enemy) > 0) Input.SimulateKeyPress(Keys.F); yield return 0; }
            var won = get(hud, "BattleHud", "Result")!.ToString() == "Won";
            Input.SimulateKeyPress(Keys.Enter);
            for (int i = 0; i < 150; i++) yield return 0;
            check(level() == 0, $"[battle-player] awakened : the sky is clear again ({level():F1})");
            check(won && !on() && !raging() && all("RageAura").Count == 0 && all("DarkFlame").Count == 0 && life(enemy) == max && !intro(), $"[battle-player] awakened : after winning ({won}), Enter starts again from the first half ({all("RageAura").Count + all("DarkFlame").Count} flames left)");
        }

        if (keys.Contains('v'))
        {
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            var scale = world.Get<Transform>(enemy).Scale.Y;
            set(enemy, "BattleHealth", "Left", 5.0f);
            Input.SimulateKeyPress(Keys.F);
            for (int f = 0; f < 420; f++) { yield return 0; shoot("won", f); }
            check(get(hud, "BattleHud", "Result")!.ToString() == "Won" && world.Get<Transform>(enemy).Scale.Y < scale * 0.01f, "[battle-player] the enemy falls and vanishes, the battle is won");
            Input.SimulateKeyPress(Keys.Enter);
            for (int i = 0; i < 60; i++) yield return 0;
            check(MathF.Abs(world.Get<Transform>(enemy).Scale.Y - scale) < 1e-3f && life(enemy) == (float)get(enemy, "BattleHealth", "Max")! && MathF.Abs(Time.DeltaTime - 1 / 60.0f) < 1e-5f, "[battle-player] Enter brings the enemy back");
        }

        _app.TogglePlay();
        Time.CaptureDeltaTime = 0;
        for (int i = 0; i < 3; i++) yield return 0;
    }
}
