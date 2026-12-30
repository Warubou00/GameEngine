using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の battle_stage で、覚醒の後の決まった連続技 (EnemyRoutes) と、3 体に分身するビーム2 (EnemyTrinity) の確認
//   --editor-test --editor-test-section battle-routes --project <SampleProject>
//     p / s / u 連続技 1 ～ 12 / 13 ～ 21 / 22 ～ 30 : 技の順番、技と技の間 (0.4 秒)、ワープ、最後の後隙。上から 1 つずつ出して測る
//     b ビーム2 : 前隙 4 秒、攻撃中 4 秒、後隙 3 秒。3 体が 45 度ずつ離れ、カメラに全部入る。1 点を狙い、相手を追い、爆発の後に弾が飛び散る
//     l 選び方  : 50% の組と 25% の組。前と同じ物は続かない。たまに短い様子見。攻撃されてもやめない
//   環境変数 BATTLE_KEYS / BATTLE_SAVE / BATTLE_STEP / BATTLE_FIRST / BATTLE_LAST は、battle と同じ
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> battleRoutes()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/battle_stage.scene.json");
        if (!File.Exists(full) || !File.ReadAllText(full).Contains("EnemyTrinity"))
        {
            Console.WriteLine("[Test] (battle-routes section skipped : no battle_stage with EnemyTrinity in this project. Use --project <SampleProject>)");
            yield break;
        }
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        string? env(string name) => Environment.GetEnvironmentVariable(name);
        int number(string name, int otherwise) => int.TryParse(env(name), out var n) ? n : otherwise;
        var save = env("BATTLE_SAVE");
        var keys = env("BATTLE_KEYS") ?? "psubl";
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
        Entity girl = world.Find("Toon Girl"), enemy = world.Find("enemy01"), eye = world.Find("Main Camera");
        var assembly = world.Pools.First(p => p.ComponentType.Name == "EnemyBattle").ComponentType.Assembly;
        object? get(Entity e, string type, string field) { var data = world.Pools.First(p => p.ComponentType.Name == type).GetBoxed(e.Id)!; return data.GetType().GetField(field, any)!.GetValue(data); }
        void set(Entity e, string type, string field, object value) { var pool = world.Pools.First(p => p.ComponentType.Name == type); var data = pool.GetBoxed(e.Id)!; data.GetType().GetField(field, any)!.SetValue(data, value); pool.SetBoxed(e, data); }
        Vector3 at(Entity e) => world.Get<Transform>(e).Position;
        void place(Entity e, Vector3 to) { world.Get<Transform>(e).Position = to; if (e == girl) set(girl, "StageWalker", "LastPosition", to); }
        void shoot(string name, int f) { if (save != null && f % step == 0 && f >= first && f <= last) captureEditorWindow(Path.Combine(save, $"{name}_{f:d3}.png")); }
        T battle<T>(string field) => (T)get(enemy, "EnemyBattle", field)!;
        bool blinking() => (bool)get(enemy, "EnemyBlink", "Active")!;
        float apart() => (at(enemy) - at(girl)).Flat().Length();
        string name(int code) => (string)assembly.GetType("GameEngine_console.EnemyRoutes")!.GetMethod("Name", any)!.Invoke(null, [code])!;
        float health = 1;
        void safe() { set(girl, "BattleHealth", "Dodge", 1.0f); set(girl, "BattleHealth", "Left", (float)get(girl, "BattleHealth", "Max")!); set(enemy, "BattleHealth", "Left", (float)get(enemy, "BattleHealth", "Max")! * health); }

        // 登場を飛ばして、覚醒の後にする
        for (int i = 0; i < 700 && (bool)get(world.Find("Battle HUD"), "BattleIntro", "Running")!; i++) { if (i % 30 == 10) Input.SimulateKeyPress(Keys.Enter); yield return 0; }
        set(enemy, "EnemyBattle", "Manual", true);
        for (int i = 0; i < 60; i++) yield return 0;
        health = 0.45f;
        var rage = assembly.GetType("GameEngine_console.EnemyRage")!.GetMethod("Set", any)!;
        rage.Invoke(null, [world, enemy, true]);
        for (int i = 0; i < 30; i++) { safe(); yield return 0; }
        void rest(float away)
        {
            place(girl, new Vector3(0, 0, -away / 2)); place(enemy, new Vector3(0, 0, away / 2));
            set(girl, "StageWalker", "Yaw", 0.0f);
        }

        // ご主人さまに決めてもらった表 (コードの表とは別に書いておく)。近 = 相手の近くへワープ / 等 = 距離を変えずにワープ
        var table = new (string Steps, float Tail)[]
        {
            ("魔法1 魔法2", 1), ("魔法1 魔法2 近 ガラス1", 2), ("魔法1 魔法2 近 ガラス2", 2), ("魔法1 魔法2 近 ガラス1の追撃", 2), ("魔法1 魔法2 大魔法2", 3),
            ("魔法1 等 魔法2", 1), ("魔法1 等 魔法2 近 ガラス1", 2), ("魔法1 等 魔法2 近 ガラス2", 2), ("魔法1 等 魔法2 近 ガラス1の追撃", 2), ("魔法1 魔法2 等 大魔法2", 3),
            ("魔法1 等 魔法2 大魔法2", 3), ("魔法1 等 魔法2 等 大魔法2", 3), ("ガラス3 ガラス3", 2), ("ガラス3 ガラス3 ガラス3", 2), ("ガラス3 ガラス3 魔法3", 1),
            ("ガラス3 ガラス3 魔法4", 1), ("ガラス3 ガラス3 魔法3 魔法4", 1), ("ガラス3 ガラス3 大魔法2", 3), ("ガラス3 ガラス3 ガラス3 大魔法2", 3), ("ガラス3 ガラス3 ビーム2", 3),
            ("ガラス3 ガラス3 ガラス3 ビーム2", 3), ("大魔法2 ガラス1", 2), ("大魔法2 近 ガラス2", 2), ("大魔法2 ガラス1の追撃", 2), ("大魔法2 ガラス3", 2),
            ("大魔法2 ガラス3 ガラス3", 2), ("大魔法2 ビーム2", 3), ("大魔法2", 3), ("ビーム2", 3), ("必殺技2", 5)
        };
        var glass = (System.Collections.IEnumerable)assembly.GetType("GameEngine_console.GlassField")!.GetField("All", any)!.GetValue(null)!;
        object? of(object o, string field) => o.GetType().GetField(field, any)!.GetValue(o);
        var ranges = new[] { ('p', 1, 12), ('s', 13, 21), ('u', 22, 30) };
        foreach (var (key, from, to) in ranges)
        {
            if (!keys.Contains(key)) continue;
            for (int route = from; route <= to; route++)
            {
                rest(7.5f);
                for (int i = 0; i < 40; i++) { safe(); yield return 0; }
                var (steps, tail) = table[route - 1];
                set(enemy, "EnemyBattle", "Request", 200 + route);
                var seen = new List<string>(); var links = new List<float>(); var stars = new List<float>(); var blades = new HashSet<object>(glass.Cast<object>()); var bladeAt = -1; var warps = new List<string>(); var casts = new List<string>();
                int before = -1, linked = -1, cast = -1, ended = -1, launched = 0, wrong = 0, royal = -1; float distance = 0; var phase = "";
                var made = (int)get(enemy, "EnemyCombo", "Started")!;
                for (int f = 0; f < 3600; f++)
                {
                    safe();
                    yield return 0;
                    if (get(enemy, "EnemyBattle", "Steps") is not int[] codes) { if (seen.Count > 0) { ended = f; break; } continue; }
                    // ガラス3 の刃が、本当に出た時
                    foreach (var field in glass) if (steps.Contains("ガラス3") && of(field, "Small") is true && (float)of(field, "Burst")! >= 0 && blades.Add(field)) { if (bladeAt >= 0 && f - bladeAt < 60) stars.Add((f - bladeAt) / 60.0f); bladeAt = f; }
                    var index = battle<int>("Step");
                    var now = battle<object>("Phase").ToString()!;
                    if (index != before)
                    {
                        if (linked >= 0) links.Add((f - linked) / 60.0f);
                        linked = -1;
                        before = index;
                        cast = f;
                        seen.Add(codes[index] switch { 40 => "近", 41 => "等", var c => name(c) });
                        if (codes[index] >= 40 && codes[index] <= 41) distance = apart();
                        launched = 0;
                    }
                    // 本当に撃ったか : 魔法2 と 大魔法2 は、撃った印を見る
                    if (codes[index] == 1 && (bool)get(enemy, "EnemyFunnelAttack", "Launched")! || codes[index] == 3 && (bool)get(enemy, "EnemyOrbAttack", "Launched")!) launched++;
                    if (codes[index] == 6 && royal < 0 && get(enemy, "EnemyUltimate", "Phase")!.ToString() == "Recover") royal = f;
                    if (now is "Link" or "Tail" && phase is "Cast")
                    {
                        linked = f;
                        casts.Add($"{name(codes[index])} {(f - cast) / 60.0f:F2}");
                        if (codes[index] is 1 or 3 && launched == 0) wrong++;
                        if (codes[index] < 9 && codes[index] is not (6 or 7) && world.Get<Animator>(enemy).Speed is var v && codes[index] != 8 && !world.Get<Animator>(enemy).Loop && MathF.Abs(v - 3.45f) > 0.01f) wrong++;
                    }
                    // ワープの終わり : 次の技へ移る前に、距離を見る
                    if (phase == "Warp" && now != "Warp") { warps.Add($"{distance:F1}>{apart():F1}"); var near = seen[^2] == "近"; if (near ? apart() > 4.6f : MathF.Abs(apart() - distance) > 0.6f) wrong++; }
                    phase = now;
                    shoot($"route{route}", f);
                }
                var left = battle<float>("Gap");
                var pairs = steps.Split(' ').Zip(steps.Split(' ').Skip(1)).Count(p => p is ("ガラス3", "ガラス3"));
                var after = seen.Count > 0 && seen[^1] is "ビーム2" ? 3 : seen.Count > 0 && seen[^1] is "必殺技2" ? (linked - royal) / 60.0f : (ended - linked) / 60.0f + left;
                check(string.Join(" ", seen) == steps && wrong == 0 && stars.Count == pairs && stars.All(t => MathF.Abs(t - 0.8f) < 0.02f) && links.All(l => MathF.Abs(l - 0.4f) < 0.035f) && MathF.Abs(after - tail) < 0.06f && ended > 0,
                    $"[battle-routes] {route} : {string.Join(" → ", seen)} (blades every {string.Join(" ", stars.Select(l => l.ToString("F2")))} s, between {string.Join(" ", links.Select(l => l.ToString("F2")))} s, warps {string.Join(" ", warps)}, rest {after:F2} s, wrong {wrong}; {string.Join(", ", casts)})");
                for (int i = 0; i < 400 && (world.Pools.FirstOrDefault(p => p.ComponentType.Name == "LightOrb")?.Count > 0 || blinking()); i++) { safe(); yield return 0; }
            }
        }

        if (keys.Contains('b'))
        {
            // ビーム2 : 歩いている相手を狙う
            rest(7.5f);
            for (int i = 0; i < 30; i++) { safe(); yield return 0; }
            var home = at(enemy);
            object trinity(string field) => get(enemy, "EnemyTrinity", field)!;
            var twins = new[] { ((GameObject)trinity("TwinA")).Entity, ((GameObject)trinity("TwinB")).Entity };
            var beams = world.Pools.First(p => p.ComponentType.Name == "LightBullet");
            bool hidden = twins.All(t => at(t).Y < -300);
            // 頭と足元が、カメラの中にあるか
            bool inside(Vector3 p)
            {
                var pose = world.Get<Transform>(eye); var lens = world.Get<Camera>(eye);
                var v = Vector3.Transform(p - pose.Position, Quaternion.Conjugate(pose.Rotation));
                var tall = MathF.Tan(lens.FieldOfView * 0.5f * MathF.PI / 180);
                var wide = tall * 16 / 9;
                return v.Z > 0.5f && MathF.Abs(v.X) < v.Z * wide * 0.97f && MathF.Abs(v.Y) < v.Z * tall * 0.97f;
            }
            float around(Entity e) { var to = (at(e) - at(girl)).Flat(); return MathF.Atan2(to.X, to.Z) * 180 / MathF.PI; }
            int start = -1, split = -1, merged = -1, fired = -1, burst = -1, stopped = -1, scattered = 0, framed = 0, frames = 0, twinsShown = 0, warped = -1; float narrow = 999, spread = 0, slowest = 0; double spent = 0; var chase = 0.0f; var aim = Vector3.Zero; var angles = new List<float>(); var most = 0; var walked = Vector3.Zero;
            var slow = new List<string>(); var watch = System.Diagnostics.Stopwatch.StartNew(); var plain = 0.0;
            for (int i = 0; i < 60; i++) { safe(); yield return 0; }
            plain = watch.Elapsed.TotalMilliseconds / 60;
            set(enemy, "EnemyBattle", "Request", 300 + 7);
            for (int f = 0; f < 1100; f++)
            {
                if (f == 60) Input.SimulateKeyHold(Keys.D, true);
                if (f == 130) Input.SimulateKeyHold(Keys.D, false);
                if (f == 300) Input.SimulateKeyHold(Keys.A, true);
                if (f == 380) Input.SimulateKeyHold(Keys.A, false);
                safe();
                watch.Restart();
                yield return 0;
                var cost = watch.Elapsed.TotalMilliseconds;
                var active = (bool)trinity("Active");
                if (start < 0 && (bool)trinity("Began")) start = f;
                if (start < 0) continue;
                var clock = (f - start) / 60.0f;
                if (split < 0 && (bool)trinity("Apart")) split = f;
                if (merged < 0 && split >= 0 && (bool)trinity("Joined")) merged = f;
                if (fired < 0 && (bool)trinity("Fired")) { fired = f; aim = (Vector3)trinity("Aim"); }
                if (burst < 0 && (bool)trinity("Burst")) { burst = f; chase = ((Vector3)trinity("Aim") - aim).Length(); }
                if (split >= 0 && merged < 0)
                {
                    spent += cost; slowest = MathF.Max(slowest, (float)cost); twinsShown++; if (save == null && cost > 40) slow.Add($"{clock:F2} s {cost:F0} ms");
                    if (f - split > 60 && clock < 7.9f)
                    {
                        frames++;
                        if (new[] { enemy, twins[0], twins[1] }.All(e => inside(at(e)) && inside(at(e) + Vector3.UnitY * 1.9f)) && inside(at(girl)) && inside(at(girl) + Vector3.UnitY * 1.6f)) framed++;
                        foreach (var t in twins) { var a = MathF.Abs(MathEx.DeltaAngle(around(t), around(enemy))); narrow = MathF.Min(narrow, a); spread = MathF.Max(spread, a); }
                    }
                }
                if (burst >= 0) most = Math.Max(most, beams.Count);
                if (stopped < 0 && !active) stopped = f;
                shoot("beam2", f);
                if (stopped >= 0 && f > stopped + 40) break;
            }
            foreach (var key in new[] { Keys.D, Keys.A }) Input.SimulateKeyHold(key, false);
            float time(int f) => (f - start) / 60.0f;
            // 分身の材質は、体も杖も、本体と違う (透けた影)
            Material? look(Entity e)
            {
                if (world.Has<MeshRenderer>(e)) return world.Get<MeshRenderer>(e).Materials[0];
                foreach (var child in Hierarchy.GetChildren(world, e)) if (look(child) is { } m) return m;
                return null;
            }
            string shader(Entity e) => look(e)?.ShaderAsset?.Path.Split('/')[^1] ?? "none";
            var real = new[] { shader(enemy), shader(((GameObject)trinity("Staff")).Entity) };
            var copies = twins.Concat(new[] { ((GameObject)trinity("StaffA")).Entity, ((GameObject)trinity("StaffB")).Entity }).Select(shader).ToArray();
            check(real.All(n => n == "EnemyAwaken.hlsl") && copies.All(n => n == "EnemyPhantom.hlsl"), $"[battle-routes] beam 2 : the copies are see-through shadows, the real one is not ({string.Join(" ", copies)} / {string.Join(" ", real)})");
            check(hidden && twins.All(t => at(t).Y < -300), "[battle-routes] beam 2 : the two copies are only there while it splits");
            check(MathF.Abs(time(fired) - 4) < 0.05f && MathF.Abs(time(stopped) - 11) < 0.05f && time(burst) is > 6.8f and < 7.6f && merged > 0 && time(merged) is > 8 and < 10, $"[battle-routes] beam 2 : splits at {time(split):F2} s, fires at {time(fired):F2} s, explodes at {time(burst):F2} s, merges at {time(merged):F2} s, over at {time(stopped):F2} s");
            check(narrow > 35 && spread < 56, $"[battle-routes] beam 2 : the three are {narrow:F0} - {spread:F0} degrees apart, seen from the girl");
            check(framed == frames && frames > 100, $"[battle-routes] beam 2 : all three and the girl are inside the picture ({framed} of {frames} frames)");
            check(chase > 1 && most >= 32, $"[battle-routes] beam 2 : the point follows the girl ({chase:F1}), {most} bullets fly out after the explosion");
            check((at(enemy) - home).Length() < 0.5f && world.Get<Transform>(enemy).Scale.X > 0.5f, $"[battle-routes] beam 2 : back on the ground ({(at(enemy) - home).Length():F1} from where it started)");
            if (save == null) Console.WriteLine($"[Test] [battle-routes] beam 2 : {spent / Math.Max(twinsShown, 1):F1} ms per frame with three bodies (slowest {slowest:F0}), {plain:F1} ms with one. {string.Join(", ", slow)}");

            // 当たる / 途中でやめると、何も残らない
            for (int i = 0; i < 200; i++) { safe(); yield return 0; }
            set(enemy, "EnemyBattle", "Request", 300 + 7);
            var again = 0.0;
            var hurt = new float[2]; var full_ = (float)get(girl, "BattleHealth", "Max")!;
            for (int f = 0; f < 700; f++)
            {
                // 1 回当たったら、爆発までは避けて、着弾点から少し離れて待つ (当たった後の 0.8 秒は、次が当たらない)
                var waits = hurt[0] > 0 && (float)trinity("Clock") < 6.8f;
                if (hurt[0] > 0 && !waits && !(bool)trinity("Burst")) place(girl, ((Vector3)trinity("Aim")).Flat() + new Vector3(0, 0, -4));
                set(girl, "BattleHealth", "Dodge", waits ? 1.0f : 0.0f); set(girl, "BattleHealth", "Left", full_);
                set(enemy, "BattleHealth", "Left", (float)get(enemy, "BattleHealth", "Max")! * health);
                watch.Restart();
                yield return 0;
                if ((float)trinity("Clock") is > 0.9f and < 1.2f) again = Math.Max(again, watch.Elapsed.TotalMilliseconds);
                if ((bool)trinity("Active")) hurt[(bool)trinity("Burst") ? 1 : 0] = MathF.Max(hurt[(bool)trinity("Burst") ? 1 : 0], full_ - (float)get(girl, "BattleHealth", "Left")!);
                if (f > 60 && !(bool)trinity("Active")) break;
            }
            if (save == null) Console.WriteLine($"[Test] [battle-routes] beam 2 : the second split takes {again:F0} ms");
            check(hurt.All(h => h > 0), $"[battle-routes] beam 2 : the beams and the explosion hurt ({hurt[0]:F0}, {hurt[1]:F0})");
            for (int i = 0; i < 100; i++) { safe(); yield return 0; }
            set(enemy, "EnemyBattle", "Request", 300 + 7);
            for (int i = 0; i < 280; i++) { safe(); yield return 0; }
            var there = twins.All(t => at(t).Y > 0);
            set(enemy, "EnemyBattle", "Request", 100);
            for (int i = 0; i < 150; i++) { safe(); yield return 0; }
            string[] parts = { "UltBeam", "UltCharge", "UltReticle", "UltWarning", "UltImpact" };
            var remains = world.GetPool<Transform>().Entities.ToArray().Count(e => parts.Contains(world.GetName(e)) && at(e).Y > -50);
            check(there && twins.All(t => at(t).Y < -300) && remains == 0 && at(enemy).Y < 0.6f && !battle<bool>("Attacking"), $"[battle-routes] beam 2 : stopping it takes the copies and the beams away ({remains} left) and brings it down ({at(enemy).Y:F1})");
        }

        if (keys.Contains('l'))
        {
            int[] half = [1, 2, 3, 5, 6, 7, 8, 10, 11, 13, 15, 16, 18, 20, 22, 23, 25, 27, 28, 29, 30], quarter = [1, 3, 4, 5, 6, 8, 9, 10, 12, 14, 17, 19, 21, 23, 24, 26, 27, 28, 29, 30];
            var next = assembly.GetType("GameEngine_console.EnemyRoutes")!.GetMethod("Next", any)!;
            foreach (var (low, want) in new[] { (false, half), (true, quarter) })
            {
                var counts = new int[31]; int was = 0, repeats = 0; const int Draws = 40000;
                for (int i = 0; i < Draws; i++) { var n = (int)next.Invoke(null, [low, was])!; if (n == was) repeats++; counts[n]++; was = n; }
                var used = Enumerable.Range(1, 30).Where(n => counts[n] > 0).ToArray();
                check(used.SequenceEqual(want) && repeats == 0 && want.All(n => MathF.Abs(counts[n] / (float)Draws * want.Length - 1) < 0.15f), $"[battle-routes] choice {(low ? "25%" : "50%")} : {used.Length} routes ({string.Join(" ", used)}), all as likely, never the same twice");
            }

            // 自動 : 45% → 50% の組、20% → 25% の組。様子見は、0.5 ～ 1 秒
            var looks = new List<float>(); var picks = new List<string>(); var wrongSet = 0; var idle = 0; var none = 0; var broken = 0;
            set(enemy, "EnemyBattle", "Manual", false);
            foreach (var (part, want) in new[] { (0.45f, half), (0.20f, quarter) })
            {
                health = part;
                var changed = false; var current = 0; var length = 0; var waiting = false; var taken = 0;
                for (int f = 0; f < 5400 && taken < 5; f++)
                {
                    safe();
                    set(enemy, "EnemyBattle", "Hits", 20);   // 続けて当てているつもり : それでも、やめない
                    yield return 0;
                    var on = get(enemy, "EnemyBattle", "Steps") is int[];
                    if (on && !changed) { current = battle<int>("Route"); length = 0; taken++; if (taken > 1 || part == 0.45f) { if (!want.Contains(current)) wrongSet++; picks.Add($"{current}"); } }
                    if (on) length = Math.Max(length, battle<int>("Step") + 1);
                    if (!on && changed) { if (length != table[current - 1].Steps.Split(' ').Length) broken++; var w = battle<float>("Watch"); if (w > 0) { looks.Add(w); idle++; } else none++; }
                    waiting = !on;
                    changed = on;
                    shoot($"auto{part * 100:F0}", f);
                }
            }
            check(wrongSet == 0 && picks.Count >= 8 && broken == 0, $"[battle-routes] by itself : routes {string.Join(" ", picks)}, every one to its end although it is hit all the time (wrong set {wrongSet}, broken off {broken})");
            check(looks.All(w => w is >= 0.5f and <= 1.0f) && none > 0, $"[battle-routes] by itself : it only watches now and then ({idle} of {idle + none}, {string.Join(" ", looks.Select(w => w.ToString("F1")))} s)");
        }
        Time.CaptureDeltaTime = 0;
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
    }
}
