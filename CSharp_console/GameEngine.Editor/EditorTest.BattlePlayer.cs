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
//   環境変数 BATTLE_KEYS=出す項目 / BATTLE_SAVE / BATTLE_STEP / BATTLE_FIRST / BATTLE_LAST は、battle と同じ
// ==========================================================================
internal sealed partial class EditorTest
{
    // 前からある確認 (敵の攻撃だけを見る物) では、女の子の戦いと体力を切っておく
    private void quietBattle()
    {
        foreach (var (name, field) in new[] { ("GirlCombat", "Active"), ("BattleHealth", "Active") })
        {
            if (World.Pools.FirstOrDefault(p => p.ComponentType.Name == name) is not { } pool) continue;
            foreach (var entity in World.GetPool<Transform>().Entities.ToArray().Where(e => pool.Has(e.Id)))
            {
                var data = pool.GetBoxed(entity.Id)!;
                data.GetType().GetField(field)!.SetValue(data, false);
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
        var keys = env("BATTLE_KEYS") ?? "acldjmhgv";
        int step = Math.Max(number("BATTLE_STEP", 6), 1), first = number("BATTLE_FIRST", 0), last = number("BATTLE_LAST", 99999);
        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 40; i++) yield return 0;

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
