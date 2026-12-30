using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の battle_stage で、女の子の戦い方 (GirlCombat / BattleHealth / BattleHud) の確認
//   --editor-test --editor-test-section battle-player --project <SampleProject>
//     a 光の弾   : 3 連射。敵の方を向き、弾が当たって敵の体力が減る。3 発目は大きい
//     c ため     : 押し続けてから離すと、大きな弾が 1 つ出る。普通の弾より大きく減る
//     l ロックオン : 切 → 入で、カメラが敵を追う。もう一度で、追わなくなる / 魔法陣と 王の雫 の間は追わない
//     b ビームとロックオン : ビーム1 / ビーム2 で敵が遠くの空にいる間も、走り回っても、カメラが追い続ける (敵が画面に入っている)
//     d 回避     : 入力の向きへ動き、始めは当たらない。入力が無ければ後ろへ
//     j ジャスト : 弾が当たる直前に避けると、まわりが遅くなり、終わると元の速さに戻る。魔法がすぐに出る
//     s 特別な魔法 : ジャスト回避の後は、炎 = 大ダメージ / 氷 = スローが延びて、次の 1 回を防ぐ盾 / 雷 = 敵のそばへ飛び、光の弾につながる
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
        foreach (var (name, field, value) in new (string, string, object)[] { ("GirlCombat", "Active", false), ("BattleHealth", "Active", false), ("BattleIntro", "Active", false), ("EnemyBattle", "Pace", 1.0f), ("EnemyBattle", "Fixed", false) })   // Pace / Fixed : 秒を、クリップの秒と比べるため
        {
            if (World.Pools.FirstOrDefault(p => p.ComponentType.Name == name) is not { } pool) continue;
            foreach (var entity in World.GetPool<Transform>().Entities.ToArray().Where(e => pool.Has(e.Id)))
            {
                var data = pool.GetBoxed(entity.Id)!;
                data.GetType().GetField(field)?.SetValue(data, value);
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
        var keys = env("BATTLE_KEYS") ?? "aclbdjsmqhgvinkrt";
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

        if (keys.Contains('b') && has("EnemyTrinity"))
        {
            var lens_ = world.Find("Main Camera");
            // 画面の中の場所 (-1 ～ 1)。後ろなら 9
            Vector2 onScreen(Vector3 p)
            {
                var pose = world.Get<Transform>(lens_);
                var v = Vector3.Transform(p - pose.Position, Quaternion.Conjugate(pose.Rotation));
                var tall = MathF.Tan(world.Get<Camera>(lens_).FieldOfView * 0.5f * MathF.PI / 180);
                return v.Z < 0.5f ? new Vector2(9, 9) : new Vector2(v.X / (v.Z * tall * 16 / 9), v.Y / (v.Z * tall));
            }
            // 敵は舞台の中心の向こう側へ飛ぶ : 端で戦っていると、カメラの真横へ行く
            foreach (var (title, request, pitch, edge) in new[] { ("beam 1", 7, 14.0f, 0.0f), ("beam 1, looking down", 7, 45.0f, 0.0f), ("beam 1 from the edge", 7, 14.0f, 8.0f), ("beam 2 from the edge", 307, 14.0f, 8.0f) })
            {
                // ビーム2 (3 体に分身) は、覚醒の後だけ
                var second = request == 307;
                rest();
                world.Pools.First(p => p.ComponentType.Name == "EnemyRage").ComponentType.GetMethod("Set", any | System.Reflection.BindingFlags.Static)!.Invoke(null, [world, enemy, second]);
                if (second) set(enemy, "BattleHealth", "Left", (float)get(enemy, "BattleHealth", "Max")! * 0.45f);
                var twins_ = 0;
                if (edge > 0) { place(girl, new Vector3(edge, 0, -3)); place(enemy, new Vector3(edge, 0, 3)); }
                set(girl, "StageWalker", "Pitch", pitch);
                for (int i = 0; i < 40; i++) yield return 0;
                Input.SimulateKeyPress(Keys.V);
                for (int i = 0; i < 40; i++) yield return 0;
                set(enemy, "EnemyBattle", "Request", request);
                int seenFrames = 0, inPicture = 0, girlIn = 0, away = 0, ended_ = -1; float side_ = 0, highest_ = 0, farthest_ = 0; var held_ = Keys.D; var markOn = 0;
                var worst_ = ""; var settle = 0;
                for (int f = 0; f < 900 && (ended_ < 0 || f < ended_ + 50); f++)
                {
                    if (f % 80 == 0) { Input.SimulateKeyHold(held_, false); held_ = held_ == Keys.D ? Keys.A : Keys.D; Input.SimulateKeyHold(held_, true); }   // 左右に走る
                    set(girl, "BattleHealth", "Dodge", 1.0f);
                    yield return 0;
                    var up = at(enemy).Y > 3;
                    if ((bool)get(enemy, "EnemyTrinity", "Apart")! && !(bool)get(enemy, "EnemyTrinity", "Joined")!) twins_++;
                    if (up) { away = 1; highest_ = MathF.Max(highest_, at(enemy).Y); farthest_ = MathF.Max(farthest_, (at(enemy) - at(girl)).Flat().Length()); }
                    if (away > 0 && ended_ < 0 && !up && !(bool)get(enemy, "EnemyTrinity", "Active")! && get(enemy, "EnemyUltimate", "Phase")!.ToString() == "None") ended_ = f;
                    // 瞬間移動の後、カメラが向くまで 0.6 秒待つ
                    var blink = (bool)get(enemy, "EnemyBlink", "Active")! || world.Get<Transform>(enemy).Scale.X < 0.9f;
                    settle = blink ? 0 : settle + 1;
                    if (away > 0 && settle > 36)
                    {
                        seenFrames++;
                        var spot = onScreen(at(enemy) + Vector3.UnitY * 1.1f);
                        if (MathF.Abs(spot.X) < 0.95f && MathF.Abs(spot.Y) < 0.95f) inPicture++; else if (worst_ == "") worst_ = $" first lost at {f} {spot}";
                        side_ = MathF.Max(side_, MathF.Abs(spot.X));
                        var foot = onScreen(at(girl) + Vector3.UnitY * 0.8f);
                        if (MathF.Abs(foot.X) < 1 && MathF.Abs(foot.Y) < 1) girlIn++;
                        if (widget("LockMark")?.Visibility == UIVisibility.HitTestInvisible) markOn++;
                    }
                    shoot(title.Replace(" ", "").Replace(",", ""), f);
                }
                Input.SimulateKeyHold(held_, false);
                check(seenFrames > 200 && inPicture == seenFrames && girlIn == seenFrames && side_ < 0.5f && highest_ > 5 && twins_ > 0 == second, $"[battle-player] {title} : with lock-on the camera keeps following the enemy ({highest_:F0} up, {farthest_:F0} away) : in the picture {inPicture} of {seenFrames} frames, the girl {girlIn}, at most {side_:F2} from the middle, mark {markOn}{worst_}");
                check((bool)get(girl, "GirlCombat", "Locked")! && yawOff() < 12 && ended_ > 0, $"[battle-player] {title} : still locked on when it is back on the ground ({yawOff():F0} degrees off)");
                Input.SimulateKeyPress(Keys.V);
                for (int i = 0; i < 60; i++) yield return 0;
            }
            set(girl, "StageWalker", "Pitch", 14.0f);
            world.Pools.First(p => p.ComponentType.Name == "EnemyRage").ComponentType.GetMethod("Set", any | System.Reflection.BindingFlags.Static)!.Invoke(null, [world, enemy, false]);
            rest();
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
                if (cast >= 0 && column < 0 && (all("FirePillar").Count > 0 || all("CounterFire").Count > 0)) column = (f - cast - 28) / 60.0f;
                if (cast >= 0 && end < 0 && f > cast + 10 && Time.DeltaTime > 0.99f / 60) end = f;
                shoot("just", f);
                if (cast >= 0 && f > cast + 260) break;
            }
            check(justs == 1 && MathF.Abs(hurt - life(girl)) < 0.1f, $"[battle-player] dodging at the last moment is a perfect dodge ({justs}), nothing hits");
            check(slowest < 0.3f && end > 0 && MathF.Abs(Time.DeltaTime - 1 / 60.0f) < 1e-5f, $"[battle-player] everything slows down ({slowest:F2}x) and goes back to normal after {(end - cast) / 60.0f:F1} s");
            check(column >= 0 && column < (has("SpellCounter") ? 1.7f : 1.0f), $"[battle-player] the spell comes out right away ({column:F2} s)");
        }

        if (keys.Contains('s') && has("SpellCounter"))
        {
            // ジャスト回避 (避けたことにする) → X。普段の魔法は m で見る
            var healthType = world.Pools.First(p => p.ComponentType.Name == "BattleHealth").ComponentType;
            var hitMethod = healthType.GetMethod("Hit")!;
            var slotType = get(girl, "MagicCaster", "Selected")!.GetType();
            bool strikeGirl()   // 敵の弾が当たったことにする
            {
                set(girl, "BattleHealth", "Dodge", 0.0f); set(girl, "BattleHealth", "Safe", 0.0f);
                return (bool)hitMethod.Invoke(null, new object[] { new GameObject(world, girl), Enum.ToObject(hitMethod.GetParameters()[1].ParameterType, 0), at(enemy), 1.0f })!;
            }
            var strikes = new Dictionary<string, float>();
            foreach (var (slotName, strikeName) in new[] { ("Up", "CounterFire"), ("Left", "CounterIce"), ("Down", "CounterThunder") })
            {
                rest();
                place(girl, new Vector3(0, 0, -5)); place(enemy, new Vector3(0, 0, 5));
                set(girl, "MagicCaster", "Selected", Enum.Parse(slotType, slotName));
                for (int i = 0; i < 300 && (i < 40 || all(strikeName).Count > 0); i++) yield return 0;   // 前の確認で出した柱が消えるまで待つ
                var fullLife = life(enemy); var girlLife = life(girl); var count = (int)get(girl, "GirlCombat", "Justs")!;
                Input.SimulateKeyPress(Keys.ShiftKey);
                for (int i = 0; i < 4; i++) yield return 0;
                set(girl, "BattleHealth", "Evaded", true);
                int slowEnd = -1, castAt = -1, strikeAt = -1, shotAt = -1, nearAt = -1, hits = 0; float last_ = fullLife, afterSpell = fullLife, shieldLeft = 0;
                for (int f = 0; f < 330; f++)
                {
                    if (f == 28) Input.SimulateKeyPress(Keys.X);
                    if (slotName == "Down" && f == 40) Input.SimulateKeyPress(Keys.F);
                    yield return 0;
                    if (castAt < 0 && get(girl, "GirlAnmController", "State")!.ToString() == "Cast") castAt = f;
                    if (slowEnd < 0 && f > 6 && Time.DeltaTime > 0.99f / 60) slowEnd = f;
                    if (strikeAt < 0 && all(strikeName).Count > 0) strikeAt = f;
                    if (shotAt < 0 && all("GirlBullet").Count > 0) shotAt = f;
                    if (nearAt < 0 && (at(girl) - at(enemy)).Flat().Length() < 2.6f) nearAt = f;
                    if (life(enemy) < last_ - 1) { hits++; if (shotAt < 0) afterSpell = life(enemy); last_ = life(enemy); }
                    shieldLeft = MathF.Max(shieldLeft, (float)get(girl, "BattleHealth", "Shield")!);
                    if (slotName == "Left" && f == 200)
                    {
                        var shells = all("IceShield").Count;
                        strikeGirl();
                        for (int i = 0; i < 2; i++) yield return 0;
                        check(shells == 1 && life(girl) == girlLife && state() != "Hurt" && all("IceShieldBreak").Count == 1, $"[battle-player] ice : the shield takes the next hit ({girlLife - life(girl):F0} damage)");
                        strikeGirl();
                        yield return 0;
                        check(life(girl) < girlLife, $"[battle-player] ice : only one hit ({girlLife - life(girl):F0} damage from the second)");
                    }
                    shoot($"counter{slotName}", f);
                }
                strikes[slotName] = fullLife - afterSpell;
                var word = $"cast {(castAt - 28) / 60.0f:F2} s, strike {(strikeAt - 28) / 60.0f:F2} s, slow until {slowEnd / 60.0f:F2} s, {strikes[slotName]:F0} damage in {hits} hits";
                check((int)get(girl, "GirlCombat", "Justs")! == count + 1 && castAt >= 0 && strikeAt > 0, $"[battle-player] {strikeName} : {word}");
                if (slotName == "Up") check(hits == 1 && strikes["Up"] is > 470 and < 490 && slowEnd < 90, "[battle-player] fire : one heavy hit");
                if (slotName == "Left") check(slowEnd > 120 && shieldLeft > 7 && strikes["Left"] is > 40 and < 60, $"[battle-player] ice : the slow motion lasts longer and a shield appears ({shieldLeft:F1} s)");
                if (slotName == "Down") check(nearAt > 0 && nearAt - 28 < 24 && shotAt > strikeAt && shotAt - strikeAt < 60, $"[battle-player] thunder : next to the enemy after {(nearAt - 28) / 60.0f:F2} s, the shots go on {(shotAt - strikeAt) / 60.0f:F2} s after the strike");
                for (int i = 0; i < 60; i++) yield return 0;
            }
            // その後の魔法は、いつもの物
            rest();
            set(girl, "MagicCaster", "Selected", Enum.Parse(slotType, "Up"));
            for (int i = 0; i < 130; i++) yield return 0;
            Input.SimulateKeyPress(Keys.X);
            int normal = 0, special = 0;
            for (int f = 0; f < 240; f++) { yield return 0; normal = Math.Max(normal, all("FirePillar").Count); special = Math.Max(special, all("CounterFire").Count); }
            check(normal == 1 && special == 0, "[battle-player] without a perfect dodge the spell is the usual one");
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
            // 体力が半分より上 : 決まった 5 つの技だけを、決まった秒数で出す。実際に弾や刃が出た時を測る
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            string[] names = { "魔法1", "魔法2", "大魔法1", "", "", "ガラス1", "", "ビーム1", "" };
            var plans = new Dictionary<int, (float X, float Y, float Z)> { [0] = (2, 0.8f, 1), [1] = (2, 0, 1), [5] = (3, 1.5f, 1.5f), [2] = (3, 0, 1), [7] = (3, 3, 2) };
            int started() => (int)get(enemy, "EnemyCombo", "Started")!;
            var measured = plans.Keys.ToDictionary(k => k, _ => new List<(float X, float Y, float Z)>());
            var order_ = new List<int>(); var before = started(); int warps = 0, wrongWarps = 0, start = -1, open = -1, close = -1, doing = -1; bool was = false, blinked = false;
            int watch = -1; var from_ = Vector3.Zero; var waits = new List<float>(); var slides = new List<string>(); var sideways = true; var glassAt = new List<float>(); var glassWarps = 0; var last_ = Vector3.Zero; var recorded = false; var direct = 0;
            float timing(string name) => (float)get(enemy, "EnemyBattle", name)!;
            var bullets = new HashSet<Entity>();
            var shots = world.Pools.First(p => p.ComponentType.Name == "LightBullet");
            object? of(object o, string name) => o.GetType().GetField(name, any)?.GetValue(o) ?? o.GetType().GetProperty(name, any)?.GetValue(o);
            set(enemy, "EnemyBattle", "Manual", false);
            for (int f = 0; f < 9000 && !(order_.Count > 5 && measured.Values.All(v => v.Count >= 2)); f++)
            {
                yield return 0;
                set(girl, "BattleHealth", "Dodge", 1.0f);
                // 詰め寄って、続けて当てているつもり : それでも、やめないし、ワープもしない
                if (f % 30 == 0 && (bool)get(enemy, "EnemyBattle", "Attacking")! && get(enemy, "EnemyUltimate", "Phase")!.ToString() == "None" && !blinking() && !(bool)get(enemy, "EnemyBattle", "Warped")!) place(girl, at(enemy) - Vector3.Normalize(at(enemy).Flat() + new Vector3(0, 0, 0.01f)) * 1.8f);
                set(enemy, "EnemyBattle", "Hits", 20);
                // くじでなかなか出ない技は、次に出させる (大魔法1 と ビーム1 は続けない)
                if (f > 3000 && (bool)get(enemy, "EnemyBattle", "Picked")! && plans.Keys.FirstOrDefault(k => measured[k].Count < 2 && k != doing && (k, doing) is not ((2, 7) or (7, 2)), -1) is var rare and >= 0) { set(enemy, "EnemyBattle", "Chosen", rare); set(enemy, "EnemyBattle", "Last", rare); }
                var busy = (bool)get(enemy, "EnemyBattle", "Attacking")!;
                // 後隙の後 : 確率で、横へ歩いて様子を見る。しない時は、すぐに次の技
                var leaving = busy && !was || blinking() && !blinked && (bool)get(enemy, "EnemyBattle", "Warped")!;
                if (start >= 0 && !recorded && (leaving || !busy && timing("Gap") >= 0 && timing("Timer") >= timing("Gap"))) { recorded = true; if (leaving) direct++; else watch = f; from_ = at(enemy); measured[doing].Add(((open - start) / 60.0f, (close - open) / 60.0f, (f - close) / 60.0f)); }
                if (watch >= 0 && leaving)
                {
                    waits.Add((f - watch) / 60.0f);
                    var moved = blinking() ? last_ - from_ : at(enemy) - from_;
                    var toward = (at(girl) - from_).Flat().NormalizedOrZero();
                    slides.Add($"{moved.Flat().Length():F1}");
                    sideways &= moved.Flat().Length() > 0.6f && MathF.Abs(Vector3.Dot(Vector3.Normalize(moved.Flat()), toward)) < 0.6f;
                    watch = -1;
                }
                last_ = at(enemy);
                if (busy && !was)
                {
                    (doing, start, open, close) = ((int)get(enemy, "EnemyBattle", "Doing")!, f, -1, -1);
                    order_.Add(doing);
                    recorded = false;
                    if (doing == 5) glassAt.Add(apart());
                    if (!plans.ContainsKey(doing)) break;
                    foreach (var e in world.GetPool<Transform>().Entities.ToArray()) if (shots.Has(e.Id)) bullets.Add(e);
                }
                was = busy;
                if (blinking() && !blinked) { warps++; if ((bool)get(enemy, "EnemyBattle", "Warped")!) glassWarps++; else if (doing != 7) wrongWarps++; }
                blinked = blinking();
                if (start < 0) continue;
                var going = false;
                if (doing == 0) foreach (var e in world.GetPool<Transform>().Entities.ToArray()) if (shots.Has(e.Id) && bullets.Add(e) && at(e).Y > -50) going = true;
                if (doing == 1) going = (bool)get(enemy, "EnemyFunnelAttack", "Launched")! && open < 0;
                if (doing == 2) going = (bool)get(enemy, "EnemyOrbAttack", "Launched")! && open < 0;
                if (doing == 5 && get(enemy, "EnemyGlassAttack", "Field") is { } field) going = (float)of(field, "Burst")! is var burst && burst >= 0 && burst < (float)of(field, "BreakAt")!;
                if (doing == 7)
                {
                    var p = get(enemy, "EnemyUltimate", "Phase")!.ToString();
                    var radius = 6.5f * 0.55f + 13.0f * (float)get(enemy, "EnemyUltimate", "ShockAge")!;
                    going = p == "Laser" && (bool)get(enemy, "EnemyUltimate", "Fired")! || p == "Blast" && radius < 10.5f;
                }
                if (going) { if (open < 0) open = f; close = f; }
                shoot("fixed", f);
            }
            foreach (var (move, plan) in plans)
            {
                var all_ = measured[move];
                bool same(float a, float b) => MathF.Abs(a - b) < 0.07f;
                check(all_.Count >= 2 && all_.All(m => same(m.X, plan.X) && same(m.Y, plan.Y) && same(m.Z, plan.Z)), $"[battle-player] fixed : {names[move]} {plan.X:F1} / {plan.Y:F1} / {plan.Z:F1} s ({string.Join(", ", all_.Select(m => $"{m.X:F2} / {m.Y:F2} / {m.Z:F2}"))})");
            }
            check(wrongWarps == 0 && started() == before, $"[battle-player] fixed : no other warp than the beam and glass, and nothing overlaps, even when it is pressed ({warps} warps, {started() - before} overlapping)");
            check(waits.Count >= 3 && direct >= 1 && waits.All(w => w is > 0.95f and < 2.05f) && waits.Max() - waits.Min() > 0.2f && sideways, $"[battle-player] fixed : sometimes walks sideways before the next attack ({waits.Count} times, {direct} times it goes on at once : {string.Join(" ", waits.Select(w => $"{w:F2}"))} s, {string.Join(" ", slides)} m)");
            check(glassAt.Count >= 2 && glassWarps >= glassAt.Count && glassAt.All(d => d < 3.6f), $"[battle-player] fixed : warps next to the girl before ガラス1 ({glassWarps} warps, {string.Join(" ", glassAt.Select(d => $"{d:F1}"))} away)");

            // 様子見の間に攻撃されると、確率で次の技へ (1 = いつも / 0 = しない / 決まりの確率)
            var chance_ = (float)get(enemy, "EnemyBattle", "ReactChance")!;
            var waiting_ = (float)get(enemy, "EnemyBattle", "WaitChance")!; set(enemy, "EnemyBattle", "WaitChance", 1.0f);
            var casts_ = new List<int>();
            var reacted = new Dictionary<string, List<int>> { ["1"] = new(), ["0"] = new(), ["spell"] = new() };
            set(enemy, "EnemyBattle", "Magic1", new Vector3(0.6f, 0.2f, 0.3f)); set(enemy, "EnemyBattle", "Magic2", new Vector3(0.6f, 0, 0.3f));   // 早く回す
            foreach (var (name, chance2) in new[] { ("1", 1.0f), ("0", 0.0f), ("spell", 1.0f) })
            {
                set(enemy, "EnemyBattle", "ReactChance", chance2);
                for (int n = 0; n < 2; n++)
                {
                    // 魔法1 / 魔法2 だけにして、様子見を待つ
                    var pressed_ = -1; var done = -1;
                    set(enemy, "EnemyBattle", "Manual", true); attack(100);
                    var still = 0;   // 前の魔法の動きが終わるまで (終わらないうちは、次を撃てない)
                    for (int i = 0; i < 90 || (bool)get(girl, "MagicCaster", "Casting")! && i < 600; i++) { yield return 0; still = i; }
                    if (name == "spell") casts_.Add(still);
                    place(girl, new Vector3(0, 0, -4)); place(enemy, new Vector3(0, 0, 3.5f));
                    set(enemy, "EnemyBattle", "Last", -1); set(enemy, "EnemyBattle", "Picked", false); set(enemy, "EnemyBattle", "Manual", false);
                    for (int f = 0; f < 600 && done < 0; f++)
                    {
                        yield return 0;
                        set(girl, "BattleHealth", "Dodge", 1.0f);
                        var busy = (bool)get(enemy, "EnemyBattle", "Attacking")! || (bool)get(enemy, "EnemyBattle", "Warped")!;
                        if (pressed_ < 0 && !busy && timing("Gap") >= 0 && timing("Timer") >= timing("Gap") + 0.1f) { pressed_ = f; Input.SimulateKeyPress(name == "spell" ? Keys.X : Keys.F); }
                        else if (pressed_ >= 0 && busy) done = f - pressed_;
                    }
                    reacted[name].Add(done);
                }
            }
            set(enemy, "EnemyBattle", "WaitChance", waiting_); set(enemy, "EnemyBattle", "ReactChance", chance_); set(enemy, "EnemyBattle", "Magic1", new Vector3(2, 0.8f, 1)); set(enemy, "EnemyBattle", "Magic2", new Vector3(2, 0, 1));
            check(reacted["1"].All(v => v is >= 0 and < 12) && reacted["spell"].All(v => v is >= 0 and < 12) && reacted["0"].All(v => v > 45) && MathF.Abs(chance_ - 0.4f) < 0.01f, $"[battle-player] fixed : a shot or a spell while it waits brings the next attack at once ({string.Join(" / ", reacted.Select(p => $"{p.Key} : {string.Join(" ", p.Value)}"))} frames, chance {chance_:F1}, waited {string.Join(" ", casts_)} frames for the last spell)");
            set(enemy, "EnemyBattle", "Manual", true); attack(100);
            for (int i = 0; i < 300; i++) yield return 0;

            // つながり : 何度も選ばせて確かめる
            var pool_ = world.Pools.First(p => p.ComponentType.Name == "EnemyBattle");
            var system = pool_.ComponentType.Assembly.GetType("GameEngine_console.EnemyBattleSystem")!;
            var next = system.GetMethod("follow", any | System.Reflection.BindingFlags.Static)!;
            var pairs = new HashSet<(int, int)>(); var tally = new Dictionary<int, int>(); var one = -1;
            for (int i = 0; i < 20000; i++) { var then = (int)next.Invoke(null, [one])!; if (one >= 0) pairs.Add((one, then)); tally[then] = tally.GetValueOrDefault(then) + 1; one = then; }
            check(tally.Keys.All(plans.ContainsKey) && tally.Count == 5 && !pairs.Contains((2, 7)) && !pairs.Contains((7, 2)) && pairs.All(p => p.Item1 != p.Item2) && pairs.Count == 18, $"[battle-player] fixed : only the five moves, never 大魔法1 <> ビーム1, never the same twice ({pairs.Count} links, {string.Join(" ", tally.OrderBy(t => t.Key).Select(t => $"{names[t.Key]} {t.Value / 200.0f:F0}%"))})");
        }

        if (keys.Contains('n') && has("EnemyRage"))
        {
            // 詰め寄る / 続けて当てる : 瞬間移動で離れる
            rest();
            var calm = (float)get(enemy, "EnemyBattle", "RestTime")!;
            set(enemy, "EnemyBattle", "Fixed", false);   // 決まった秒数の間は、やめない (k で見る)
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
            set(enemy, "EnemyBattle", "Fixed", true);
            set(enemy, "EnemyBattle", "Manual", true); attack(100);
            for (int i = 0; i < 60; i++) yield return 0;
        }

        if (keys.Contains('t') && has("EnemyRage"))
        {
            // 体力が半分になる瞬間 : 技の途中 (大魔法1 の前隙 / ガラス1 のワープ / ビーム1 の空) でも、様子見でも
            //   無敵になり、技は出し切り、後隙 + 1 秒で覚醒 → 必殺技1 → 中央で 3 秒怯む
            string phase() => get(enemy, "EnemyUltimate", "Phase")!.ToString()!;
            bool rage(string name) => (bool)get(enemy, "EnemyRage", name)!;
            bool busy() => (bool)get(enemy, "EnemyBattle", "Attacking")!;
            float part(string name) => (float)get(enemy, "EnemyBattle", name)!;
            var max = (float)get(enemy, "BattleHealth", "Max")!;
            var system = world.Pools.First(p => p.ComponentType.Name == "EnemyRage").ComponentType.Assembly.GetType("GameEngine_console.EnemyRage")!;
            var reset = system.GetMethod("Reset", any | System.Reflection.BindingFlags.Static)!;
            foreach (var (name, move, total) in new[] { ("大魔法1", 2, 4.0f), ("ガラス1", 5, 6.0f), ("ビーム1", 7, 8.0f), ("様子見", 1, 3.0f) })
            {
                rest();
                attack(100);
                for (int i = 0; i < 60; i++) yield return 0;
                reset.Invoke(null, [world, enemy]);
                rest();
                set(enemy, "EnemyBattle", "WaitChance", name == "様子見" ? 1.0f : 0.0f);
                set(enemy, "EnemyBattle", "ReactChance", 0.0f);
                set(enemy, "EnemyBattle", "Chosen", move); set(enemy, "EnemyBattle", "Last", move); set(enemy, "EnemyBattle", "Picked", true);
                set(enemy, "EnemyBattle", "Timer", 0.0f); set(enemy, "EnemyBattle", "Gap", -1.0f);
                set(enemy, "EnemyBattle", "Manual", false);
                int hurt = -1, start = -1, end = -1, awake = -1, ultimate_ = -1, landed = -1, over = -1, hitAt = -1; var fired = false; var kept = true; float half = 0, off_ = 99, moved = 0, open = 0; var spot = Vector3.Zero; var doing = -1; var other = false;
                for (int f = 0; f < 3000 && over < 0; f++)
                {
                    yield return 0;
                    set(girl, "BattleHealth", "Dodge", 1.0f);
                    var p = phase();
                    if (start < 0 && busy()) { start = f; doing = (int)get(enemy, "EnemyBattle", "Doing")!; }
                    var when = name switch { "ガラス1" => (bool)get(enemy, "EnemyBattle", "Warped")!, "ビーム1" => p == "Laser", "様子見" => start >= 0 && !busy() && part("Timer") > part("Gap") + 0.4f, _ => start >= 0 && f > start + 60 };
                    if (hurt < 0 && when) { hurt = f; set(enemy, "BattleHealth", "Left", half = max * 0.49f); }
                    // 当て続ける : 減らない
                    if (hurt >= 0 && f > hurt + 1 && landed < 0) { if ((f - hurt) % 14 == 0 && ultimate_ < 0) Input.SimulateKeyPress(Keys.F); kept &= life(enemy) == half; }
                    if (hurt >= 0 && awake < 0)
                    {
                        fired |= move switch { 2 => (bool)get(enemy, "EnemyOrbAttack", "Launched")!, 5 => get(enemy, "EnemyGlassAttack", "Field") != null, 7 => (bool)get(enemy, "EnemyUltimate", "Fired")!, _ => true };
                        if (busy() && start >= 0 && (int)get(enemy, "EnemyBattle", "Doing")! != move) other = true;
                    }
                    if (awake < 0 && rage("Running")) awake = f;
                    if (awake >= 0 && ultimate_ < 0 && p == "Icicles") ultimate_ = f;
                    if (ultimate_ >= 0 && landed < 0 && p == "Recover" && !blinking()) { landed = f; spot = at(enemy); off_ = spot.Flat().Length(); }
                    if (landed >= 0)
                    {
                        moved = MathF.Max(moved, (at(enemy) - spot).Length());
                        if (f == landed + 20) { place(girl, spot + new Vector3(0, 0, -5)); world.Get<Transform>(girl).Rotation = MathEx.LookRotation(-Vector3.UnitZ, Vector3.UnitY); }
                        if (f > landed + 24 && (f - landed) % 14 == 0) Input.SimulateKeyPress(Keys.F);
                        open = MathF.Max(open, half - life(enemy));
                        if (p == "None") over = f;
                    }
                    shoot($"half{move}", f);
                }
                var wanted = name == "様子見" ? (hurt - start) / 60.0f + 1 : total + 1;
                check(doing == move && fired && !other && kept, $"[battle-player] half health : {name} is not cancelled ({fired}), nothing else is cast, and nothing hurts the enemy until the stagger ({kept})");
                check(MathF.Abs((awake - start) / 60.0f - wanted) < 0.1f, $"[battle-player] half health : {name} : awakens after the recovery + 1 s ({(awake - start) / 60.0f:F2} of {wanted:F2} s after the start)");
                check(ultimate_ > awake && off_ < 0.05f && moved < 0.2f && MathF.Abs((over - landed) / 60.0f - 3) < 0.07f && open > 0, $"[battle-player] half health : {name} : the ultimate, then it staggers in the middle ({off_:F2} off, {(over - landed) / 60.0f:F2} s, {open:F0} damage)");
            }
            set(enemy, "EnemyBattle", "WaitChance", 0.6f); set(enemy, "EnemyBattle", "ReactChance", 0.4f);
            set(enemy, "EnemyBattle", "Manual", true); attack(100);
            for (int i = 0; i < 60; i++) yield return 0;
            reset.Invoke(null, [world, enemy]);
        }

        if (keys.Contains('r') && has("EnemyRage"))
        {
            // 体力が半分 : 覚醒 → 必殺技 → 速い攻撃
            rest();
            for (int i = 0; i < 120; i++) yield return 0;   // 前の項目の、覚醒の色が消えるまで
            var max = (float)get(enemy, "BattleHealth", "Max")!;
            string phase() => get(enemy, "EnemyUltimate", "Phase")!.ToString()!;
            bool raging() => (bool)get(enemy, "EnemyRage", "Running")!;
            bool on() => (bool)get(enemy, "EnemyRage", "On")!;
            set(enemy, "EnemyBattle", "Manual", false);
            set(enemy, "EnemyBattle", "Timer", -30.0f);
            set(enemy, "BattleHealth", "Left", max * 0.5f + 5);
            Input.SimulateKeyPress(Keys.F);
            float level() => (float)world.Pools.First(p => p.ComponentType.Name == "EnemyUltimate").ComponentType.Assembly.GetType("GameEngine_console.BattleDusk")!.GetField("Level", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            int began = -1, burst = -1, ended = -1, flamesDuring = 0, flamesAfter = 0; float lowest = 99, near = 99; var eye = world.Find("Main Camera");
            // 体力の棒と、体の色 : 場面に合わせて変わるか
            Entity skin = Entity.Null;
            void dig(Entity e) { if (world.Has<SkinnedMesh>(e)) skin = e; foreach (var child in Hierarchy.GetChildren(world, e)) dig(child); }
            dig(enemy);
            var staff_ = ((GameObject)get(enemy, "EnemyTrinity", "Staff")!).Entity;
            float dyed(Entity e) => world.Get<MeshRenderer>(e).Materials[0] is { IsInstance: true } m && m.ShaderValues.TryGetValue("Rage", out var v) && v is float r ? r : -1;
            bool shown(string name) => widget(name) is { } w && w.Visibility != UIVisibility.Hidden && w.RenderOpacity > 0.5f;
            var panelAt = -1; var swept = -1; var sweepFrom = -1; var letters = new[] { -1, -1 }; var early = false; var others = 0.0f; var dyedAt = new[] { 0.0f, 0.0f, 0.0f }; var stayed = true;
            void look(int f)
            {
                if (began < 0) { early |= shown("EnemyAwaken0") || dyed(skin) > 0; return; }
                var t = f - began;
                if (raging() && t > 30)
                {
                    others = MathF.Max(others, widget("GirlPanel")!.RenderOpacity);
                    if (panelAt < 0 && shown("EnemyPanel")) panelAt = t;
                    if (panelAt < 0 || t < 200) early |= shown("EnemyAwaken0") || shown("EnemyAwaken");
                }
                if (sweepFrom < 0 && shown("EnemyAwaken")) sweepFrom = t;
                if (sweepFrom >= 0 && swept < 0 && !shown("EnemyAwaken")) swept = t;
                for (int i = 0; i < 2; i++) if (letters[i] < 0 && shown($"EnemyAwaken{i}")) letters[i] = t;
                if (t == 150) dyedAt[0] = MathF.Min(dyed(skin), dyed(staff_));
                if (t == 205) dyedAt[1] = MathF.Max(dyed(skin), dyed(staff_));
                if (t == 340) dyedAt[2] = MathF.Min(dyed(skin), dyed(staff_));
                if (letters[1] >= 0 && t > letters[1] && t % 20 == 0) stayed &= widget("EnemyAwaken0")!.Visibility != UIVisibility.Hidden && widget("EnemyAwaken1")!.Visibility != UIVisibility.Hidden;
            }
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
                look(f);
                shoot("rage", f);
                if (ages.ContainsKey("Recover") && p == "None") break;
            }
            float span(string name) => ages.GetValueOrDefault(name) / 60.0f;
            check(!early && panelAt is > 110 and < 160 && others < 0.01f && sweepFrom is > 205 and < 230 && swept - sweepFrom is > 30 and < 60 && letters[0] >= swept && letters[1] > letters[0] + 8 && letters[1] < 340 && stayed,
                $"[battle-player] awakening : only the enemy's bar is shown (after {panelAt} frames), purple runs through it ({sweepFrom} - {swept}), then the letters are stamped ({string.Join(", ", letters)}) and stay (early {early}, others {others:F3}, stayed {stayed})");
            check(dyedAt[0] > 0.1f && dyedAt[1] < 0.6f && dyedAt[2] > 0.99f, $"[battle-player] awakening : the body and the staff are dyed bit by bit, and completely after the burst ({string.Join(" > ", dyedAt.Select(d => d.ToString("F2")))})");
            check(began >= 0 && burst - began is > 200 and < 220 && ended - began is > 340 and < 370 && near < 4.6f && guarded, $"[battle-player] awakening : at half health it gathers power, bursts after {(burst - began) / 60.0f:F1} s, nothing reaches it, the camera is {near:F1} away");
            check(span("Icicles") is > 8 and < 9.2f && span("Royal") is > 4.8f and < 5.6f, $"[battle-player] awakening : the ultimate follows (icicles {span("Icicles"):F1} s, tear {span("Royal"):F1} s)");
            check(pillars.Count == 2 && flamesDuring + flamesAfter == 0, $"[battle-player] awakening : only {pillars.Count} big icicles, and the first ultimate leaves no flames ({flamesDuring + flamesAfter})");

            // 半分より下 : 詠唱が速い。重ね技は付かない (連続技の順番と秒数は battle-routes で見る)
            place(girl, new Vector3(0, 0, -6));
            check(level() == 1 && before_ == 0 && halfway is > 0.2f and < 0.95f, $"[battle-player] awakening : the sky gets dark while it gathers power ({before_:F1} > {halfway:F1} > {level():F1})");
            var speeds = new List<float>(); double spent = 0, longest = 0; var watch = new System.Diagnostics.Stopwatch(); var wildFor = 0;
            set(enemy, "EnemyBattle", "Manual", true);
            attack(100);
            for (int i = 0; i < 20; i++) { yield return 0; set(girl, "BattleHealth", "Dodge", 1.0f); }
            var overlaid = (int)get(enemy, "EnemyCombo", "Started")!;
            attack(200 + 11);   // 魔法1 → ワープ → 魔法2 → 大魔法2
            for (int f = 0; f < 1200; f++)
            {
                yield return 0;
                set(girl, "BattleHealth", "Dodge", 1.0f);
                if (get(enemy, "EnemyBattle", "Steps") is null && f > 5) break;
                if (world.Get<Animator>(enemy) is { Loop: false } a && a.Time > 0.3f && !blinking()) speeds.Add(a.Speed);
                wildFor++;
                if (watch.IsRunning) { spent += watch.Elapsed.TotalMilliseconds; longest = Math.Max(longest, watch.Elapsed.TotalMilliseconds); }
                watch.Restart();
                shoot("wild", f);
            }
            if (save == null) Console.WriteLine($"[Test] [battle-player] awakened : {spent / Math.Max(wildFor, 1):F1} ms per frame, slowest {longest:F0} ms");
            check((int)get(enemy, "EnemyCombo", "Started")! == overlaid, "[battle-player] awakened : nothing overlaps the attacks of a route any more");
            check(speeds.Count > 0 && speeds.All(v => MathF.Abs(v - 3.45f) < 0.01f) && aura == 1, $"[battle-player] awakened : 3.45 times as fast (2.3 x 1.5) ({(speeds.Count > 0 ? speeds.Min() : 0):F1} - {(speeds.Count > 0 ? speeds.Max() : 0):F1})");
            for (int i = 0; i < 200; i++) { yield return 0; set(girl, "BattleHealth", "Dodge", 1.0f); flamesDuring = Math.Max(flamesDuring, all("DarkFlame").Count); }

            // 途中でやめると、まだ出ていない技もやめる
            int left() => (get(enemy, "EnemyCombo", "Parts") as System.Collections.ICollection)?.Count ?? 0;
            attack(200 + 17);
            for (int i = 0; i < 30; i++) { yield return 0; set(girl, "BattleHealth", "Dodge", 1.0f); }
            var some = left();
            attack(100);
            for (int i = 0; i < 30; i++) yield return 0;
            check(some > 0 && left() == 0 && get(enemy, "EnemyBattle", "Steps") is null && !(bool)get(enemy, "EnemyBattle", "Attacking")!, $"[battle-player] awakened : stopping the attack stops the whole route ({some} -> {left()})");

            // 2 回目の必殺技 : 水面に炎が残る
            check(flamesDuring == 0, $"[battle-player] awakened : the other attacks leave no flames ({flamesDuring})");
            attack(200 + 30);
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
            set(enemy, "EnemyBattle", "Manual", false);
            check(flamesDuring >= 2 && flamesAfter >= 5, $"[battle-player] awakened : from the second ultimate on, flames stay on the water ({flamesDuring} while the icicles fall, {flamesAfter} after the light)");
            check(burned is > 5 and < 30, $"[battle-player] awakened : standing in the flames hurts ({burned:F0} in 1.5 s)");

            // 倒す → もう一度 : 覚醒の前に戻る
            rest();
            set(enemy, "BattleHealth", "Left", 5.0f);
            for (int f = 0; f < 520; f++) { if (f % 20 == 0 && life(enemy) > 0) Input.SimulateKeyPress(Keys.F); yield return 0; }
            var won = get(hud, "BattleHud", "Result")!.ToString() == "Won";
            Input.SimulateKeyPress(Keys.Enter);
            for (int i = 0; i < 150; i++) yield return 0;
            check(level() == 0, $"[battle-player] awakened : the sky is clear again ({level():F1})");
            check(dyed(skin) == 0 && dyed(staff_) == 0 && widget("EnemyAwaken0")!.Visibility == UIVisibility.Hidden && widget("EnemyAwaken1")!.Visibility == UIVisibility.Hidden, $"[battle-player] awakened : the body, the staff and the name are back to the first half ({dyed(skin):F2}, {dyed(staff_):F2})");
            check(won && !on() && !raging() && all("RageAura").Count == 0 && all("DarkFlame").Count == 0 && life(enemy) == max && !intro(), $"[battle-player] awakened : after winning ({won}), Enter starts again from the first half ({all("RageAura").Count + all("DarkFlame").Count} flames left)");
        }

        if (keys.Contains('v'))
        {
            rest();
            for (int i = 0; i < 20; i++) yield return 0;
            var scale = world.Get<Transform>(enemy).Scale.Y;
            set(enemy, "BattleHealth", "Left", 5.0f);
            Input.SimulateKeyPress(Keys.F);
            for (int f = 0; f < 520; f++) { yield return 0; shoot("won", f); }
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
