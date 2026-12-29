using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の battle_stage (水面の上で敵と戦うシーン) の確認
//   --editor-test --editor-test-section battle --project <SampleProject>
//     - 弾幕       : 速く飛ぶ
//     - ファンネル : 10 発が、相手から見て反時計回りに 1 つずつ置かれる / 体は相手を向いたまま / 一斉に飛び、大きく弧を描いて相手へ集まる
//     - 大きな玉   : 頭の 5.2 m 上でふくらみ、画面に収まる / 杖を突き出した時に飛ぶ / 着弾すると吸い込んでから爆発する
//                    歩く相手には当たり、ダッシュの相手も少し追う。逃げられても 3 秒以内に着弾する
//                    飛び散る大玉 10 発は等間隔で、円の外を向く。間は、ぎりぎり通れる広さ
//     - 瞬間移動   : 消えてから別の所に現れる / 相手に詰める・離れるの両方 / 現れた時は相手を向き、大きさが元に戻る
//     - ガラスの刃 : 追尾弾の動きで詠唱し、突き出した時に爆発 + 8 本の長方形 (等間隔、接線に垂直) から刃が出る。追尾弾は出ない
//     - 順番       : 攻撃の前に、詰める / 離れる の瞬間移動をする
//     - 円柱の壁   : どの向きへ動かしても、半径 12 の外へは出られない
//   環境変数 BATTLE_SAVE=フォルダ : 撮った絵を PNG で残す / BATTLE_KEYS=出す攻撃 (既定 23456tw。t = 大きな玉の追尾 / w = 壁 / p = 順番) / BATTLE_STEP=撮る間隔 (コマ。既定 12)
//            BATTLE_FIRST / BATTLE_LAST=撮る範囲 (コマ) / BATTLE_VIEW="yaw pitch distance" : カメラ
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> battleStage()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/battle_stage.scene.json");
        if (!File.Exists(full))
        {
            Console.WriteLine("[Test] (battle section skipped : no battle_stage in this project. Use --project <SampleProject>)");
            yield break;
        }
        string? env(string name) => Environment.GetEnvironmentVariable(name);
        int number(string name, int otherwise) => int.TryParse(env(name), out var n) ? n : otherwise;
        var save = env("BATTLE_SAVE");
        var keys = env("BATTLE_KEYS") ?? "23456tw";
        int step = Math.Max(number("BATTLE_STEP", 12), 1), first = number("BATTLE_FIRST", 0), last = number("BATTLE_LAST", 99999);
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
        var walkers = world.Pools.First(p => p.ComponentType.Name == "StageWalker");
        if (env("BATTLE_VIEW")?.Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray() is { Length: 3 } view)
        {
            var w = walkers.GetBoxed(girl.Id);
            w.GetType().GetField("Yaw")!.SetValue(w, view[0]);
            w.GetType().GetField("Pitch")!.SetValue(w, view[1]);
            w.GetType().GetField("Distance")!.SetValue(w, view[2]);
            walkers.SetBoxed(girl, w);
        }
        Vector3 at(Entity e) => world.Get<Transform>(e).Position;
        List<Entity> all(string name) => world.GetPool<Transform>().Entities.ToArray().Where(e => world.GetName(e) == name && at(e).Y > -50).ToList();
        bool under(Entity e, Entity root) { while (world.IsAlive(e)) { if (e == root) return true; e = world.Get<Transform>(e).Parent; } return false; }
        int misplaced = 0;
        void check2(bool fine) { if (!fine) misplaced++; }
        float facing()
        {
            var ahead = Vector3.Transform(-Vector3.UnitZ, world.Get<Transform>(enemy).Rotation);
            return MathEx.Angle(ahead, (at(girl) - at(enemy)).Flat());
        }
        void shoot(string name, int f) { if (save != null && f % step == 0 && f >= first && f <= last) captureEditorWindow(Path.Combine(save, $"{name}_{f:d3}.png")); }

        if (keys.Contains('0'))   // 何もしない時
            for (int f = 0; f < 120; f++) { yield return 0; shoot("idle", f); }

        if (keys.Contains('1'))
        {
            Input.SimulateKeyPress(Keys.D1);
            var most = 0;
            float quickest = 0;
            var was = new Dictionary<Entity, Vector3>();
            for (int f = 0; f < 560; f++)
            {
                yield return 0;
                if (f == 30) Input.SimulateKeyPress(Keys.D9);   // くり返さない
                var bullets = all("LightBullet");
                most = Math.Max(most, bullets.Count);
                foreach (var b in bullets)
                {
                    if (was.TryGetValue(b, out var old)) quickest = MathF.Max(quickest, (at(b) - old).Length() * 60);
                    was[b] = at(b);
                }
                shoot("barrage", f);
            }
            check(quickest > 11.5f, $"[battle] barrage : the bullets are fast ({quickest:F1} units per second)");
            check(most > 10 && all("LightBullet").Count == 0, $"[battle] barrage : bullets fly and are gone at the end (at most {most} at once)");
        }

        if (keys.Contains('2'))
        {
            Input.SimulateKeyPress(Keys.D2);
            Input.SimulateKeyHold(Keys.D, true);   // 横へ歩きながら : 体が追うか / 弾が曲がるか
            var order = new List<Entity>();
            float worst = 0, launched = -1, turned = 0, swing = 0, near = 99, flight = 0;
            var starts = new Dictionary<Entity, Vector3>();
            var seats = new List<float>();
            var firstWay = new Dictionary<Entity, Vector3>();
            var before = new Dictionary<Entity, Vector3>();
            for (int f = 0; f < 400; f++)
            {
                yield return 0;
                if (f == 100) Input.SimulateKeyHold(Keys.D, false);
                if (f == 110) Input.SimulateKeyPress(Keys.D9);   // くり返さない
                var bullets = all("FunnelBullet");
                foreach (var b in bullets)
                {
                    if (!order.Contains(b))
                    {
                        order.Add(b);
                        // 相手から見た角度 (右 = 体の +X)
                        var local = Vector3.Transform(at(b) - at(enemy), Quaternion.Conjugate(world.Get<Transform>(enemy).Rotation));
                        seats.Add(MathF.Atan2(local.Y - 1.45f, local.X) * MathEx.Rad2Deg);
                    }
                    if (before.TryGetValue(b, out var old) && (at(b) - old).Length() > 0.06f)
                    {
                        if (launched < 0) launched = f / 60.0f;
                        var way = Vector3.Normalize(at(b) - old);
                        starts.TryAdd(b, old);
                        // 弧の大きさ : 置いた所と相手を結ぶ線からの離れ
                        var line = Vector3.Normalize(at(girl) + Vector3.UnitY - starts[b]);
                        var away = at(b) - starts[b];
                        swing = MathF.Max(swing, (away - line * Vector3.Dot(away, line)).Length());
                        near = MathF.Min(near, (at(b) - at(girl) - Vector3.UnitY).Length());
                        flight = f / 60.0f - launched;
                        if (!firstWay.TryAdd(b, way)) turned = MathF.Max(turned, MathEx.Angle(firstWay[b], way));
                    }
                    before[b] = at(b);
                }
                if (order.Count is > 0 and < 10) worst = MathF.Max(worst, facing());
                shoot("funnel", f);
            }
            var steps = seats.Skip(1).Zip(seats, (a, b) => MathEx.Repeat(a - b, 360)).ToArray();
            check(order.Count == 10 && steps.All(s => MathF.Abs(s - 36) < 4), $"[battle] funnel : 10 bullets, counter clockwise ({order.Count}, steps {string.Join(" ", steps.Select(s => s.ToString("F0")))} degrees)");
            check(worst < 12, $"[battle] funnel : the enemy keeps facing the player while the bullets appear (worst {worst:F1} degrees)");
            check(launched is > 2.9f and < 3.3f && firstWay.Count == 10, $"[battle] funnel : all bullets leave together at the thrust ({launched:F2} s, {firstWay.Count} flying)");
            check(swing is > 2 and < 6 && turned > 45, $"[battle] funnel : the bullets swing out in a big arc ({swing:F1} units off the straight line, turn {turned:F0} degrees)");
            check(near < 0.8f && flight < 2.5f, $"[battle] funnel : the bullets reach the player quickly (nearest {near:F2}, last one after {flight:F2} s)");
            check(all("FunnelBullet").Count == 0 && all("FunnelTrail").Count == 0, $"[battle] funnel : the bullets are gone at the end ({all("FunnelBullet").Count} left)");
        }

        foreach (var (key, name, scatter) in new[] { ('3', "blast", false), ('4', "scatter", true) })
        {
            if (!keys.Contains(key)) continue;
            Input.SimulateKeyPress(key == '3' ? Keys.D3 : Keys.D4);
            var head = world.Entities.First(e => world.GetName(e) == "Head" && under(e, enemy));
            float inside = 99, wide = 0, lane = 0, grownAt = -1, low = 99, high = 0, away = 0, collapsing = -1, flew = -1, boom = -1, slowest = 99, fastest = 0, biggest = 0;
            var target = at(girl);
            var previous = Vector3.Zero;
            var landed = Vector3.Zero;
            var most = 0;
            float spread = 0, offAxis = 0, scatterSpeed = 0;
            var old = new Dictionary<Entity, Vector3>();
            for (int f = 0; f < 860; f++)
            {
                yield return 0;
                if (f == 30) Input.SimulateKeyPress(Keys.D9);   // くり返さない
                var orb = all(scatter ? "StarOrb" : "LightOrb").FirstOrDefault();
                if (!orb.IsNull)
                {
                    var position = at(orb);
                    if (grownAt < 0) grownAt = f / 60.0f;
                    if (f < 215) {
                        away = MathF.Max(away, (position - at(enemy)).Flat().Length());
                        var gap = position.Y - world.Get<Transform>(head).WorldPosition.Y;
                        low = MathF.Min(low, gap);
                        high = MathF.Max(high, gap);
                    }
                    if (f is > 100 and < 380)   // 玉の上の端が、画面の上の端からどれだけ下にあるか (度)
                    {
                        var eye = world.Get<Transform>(world.Find("Main Camera"));
                        var ahead = Vector3.Transform(Vector3.UnitZ, eye.Rotation);
                        var to = position - eye.Position;
                        inside = MathF.Min(inside, (MathF.Asin(ahead.Y) - MathF.Atan2(to.Y + 2.4f * MathF.Min(f / 220.0f, 1), to.Flat().Length())) * MathEx.Rad2Deg + 28.65f);
                    }
                    if (f < 255) biggest = MathF.Max(biggest, world.Get<PointLight>(orb).Intensity);
                    if (f > 274 && boom < 0 && previous != Vector3.Zero)
                    {
                        var speed = (position - previous).Length() * 60;
                        if (flew < 0) { flew = f / 60.0f; target = at(girl); }
                        if (flew > 0 && collapsing < 0 && MathF.Abs(speed - 4.5f) > 0.3f) collapsing = f / 60.0f;
                        if (speed > 0.5f && collapsing < 0) { slowest = MathF.Min(slowest, speed); fastest = MathF.Max(fastest, speed); }
                    }
                    previous = position;
                }
                var blast = all(scatter ? "StarBlast" : "LightBlast").FirstOrDefault();
                if (!blast.IsNull && boom < 0) { boom = f / 60.0f; landed = at(blast); }
                var bullets = all("StarBullet");
                if (bullets.Count > 0 && f / 60.0f > boom + 0.85f && scatterSpeed == 0 && bullets.All(old.ContainsKey))
                {
                    var angles = bullets.Select(b => MathF.Atan2(at(b).Z - landed.Z, at(b).X - landed.X) * MathEx.Rad2Deg).Order().ToArray();
                    spread = angles.Skip(1).Zip(angles, (a, b) => MathF.Abs(a - b - 36)).Max();
                    // 相手が 4 m 離れた時の、隣の弾とのすき間 (見た目の大きさで)
                    wide = bullets.Average(b => world.Get<Transform>(b).Scale.X) * 0.225f;
                    lane = 8 * MathF.Sin(MathF.PI / bullets.Count) - 2 * wide;
                    offAxis = bullets.Max(b => MathEx.Angle(at(b) - old[b], (at(b) - landed).Flat()));
                    scatterSpeed = bullets.Average(b => (at(b) - old[b]).Length() * 60);
                }
                most = Math.Max(most, bullets.Count);
                foreach (var b in bullets) old[b] = at(b);
                shoot(name, f);
            }
            check(grownAt is >= 0 and < 1.2f && away < 0.05f && low > 5 && high < 5.4f && biggest > 22, $"[battle] {name} : the orb grows high above the head ({grownAt:F2} s, {low:F2} - {high:F2} up, off by {away:F3}, light {biggest:F1})");
            check(inside > 0, $"[battle] {name} : the whole orb stays on the screen ({inside:F1} degrees below the top edge)");
            check(flew > 0 && slowest > 4 && fastest < 5, $"[battle] {name} : the orb flies slowly ({slowest:F1} - {fastest:F1} units per second)");
            check(boom > flew && (landed - target).Flat().Length() < 2.0f && MathF.Abs(landed.Y) < 0.05f, $"[battle] {name} : it explodes where the player stood ({boom:F2} s, {(landed - target).Flat().Length():F2} away, height {landed.Y:F2})");
            check(boom - collapsing > (scatter ? 1.0f : 0.25f) && collapsing > 0, $"[battle] {name} : it pulls everything in before the explosion ({boom - collapsing:F2} s)");
            if (scatter) check(most == 10 && spread < 1 && offAxis < 1 && scatterSpeed is > 6 and < 8, $"[battle] {name} : 10 bullets leave the circle evenly, square to the tangent ({most}, uneven {spread:F2}, off {offAxis:F2} degrees, {scatterSpeed:F1} units per second)");
            if (scatter) check(wide is > 0.65f and < 0.8f && lane is > 0.6f and < 1.4f, $"[battle] {name} : the bullets are big and can only just be avoided (radius {wide:F2}, {lane:F2} between them 4 units away)");
            else check(most == 0, $"[battle] {name} : no bullets after the explosion ({most})");
            check(new[] { "LightOrb", "StarOrb", "LightBlast", "StarBlast", "StarBullet", "StarTrail", "StarHit", "LightGather", "StarGather", "LightCollapse", "StarCollapse" }.All(n => all(n).Count == 0), $"[battle] {name} : everything is removed at the end");
        }

        if (keys.Contains('t'))   // 玉が飛んでいる間、横へ歩く / ダッシュする
            foreach (var dash in new[] { false, true })
            {
                var name = dash ? "dash" : "walk";
                Input.SimulateKeyPress(Keys.R);
                for (int f = 0; f < 60; f++) yield return 0;
                Input.SimulateKeyPress(Keys.D3);
                float bend = 0, turn = 0, miss = -1, left = 0, hit = 0;
                var landed = false;
                Vector3 start = default, aim = default, was = default, way = default;
                for (int f = 0; f < 760; f++)
                {
                    yield return 0;
                    if (f == 30) Input.SimulateKeyPress(Keys.D9);   // くり返さない
                    var orb = all("LightOrb").FirstOrDefault();
                    if (f > 274 && miss < 0 && !orb.IsNull && was != default)
                    {
                        var moved = at(orb) - was;
                        if (start == default && moved.Length() > 0.03f)
                        {
                            (start, aim) = (was, at(girl));
                            left = f / 60.0f;
                            Input.SimulateKeyHold(Keys.D, true);
                            Input.SimulateKeyHold(Keys.ShiftKey, dash);
                        }
                        if (all("LightCollapse").Count > 0) landed = true;   // 着弾して縮み始めた
                        if (start != default && !landed)
                        {
                            var line = (aim - start).Flat().NormalizedOrZero();
                            var off = (at(orb) - start).Flat();
                            bend = MathF.Max(bend, (off - line * Vector3.Dot(off, line)).Length());
                            if (way != default) turn = MathF.Max(turn, MathEx.Angle(way, moved) * 60);
                            way = moved;
                        }
                    }
                    was = orb.IsNull ? default : at(orb);
                    var blast = all("LightBlast").FirstOrDefault();
                    if (!blast.IsNull && miss < 0)
                    {
                        miss = (at(blast) - at(girl)).Flat().Length();
                        hit = f / 60.0f - left;
                        Input.SimulateKeyHold(Keys.D, false);
                        Input.SimulateKeyHold(Keys.ShiftKey, false);
                    }
                    shoot("track_" + name, f);
                }
                check(bend > 1 && turn < 90 && hit < 3 && (dash ? miss is > 3 and < 6 : miss is >= 0 and < 2.5f), $"[battle] track : the orb follows a player who {(dash ? "dashes, but falls soon and can be avoided" : "walks, and hits")} ({bend:F1} units to the side, {turn:F0} degrees per second at most, explodes {miss:F1} away after {hit:F1} s)");
            }

        if (keys.Contains('5'))
        {
            foreach (var approach in new[] { true, false })
            {
                Input.SimulateKeyPress(Keys.D5);
                var from = at(enemy);
                float thinnest = 1, jumped = -1, back = -1, walked = 0;
                int rings = 0, arrive = 0;
                var place = from;
                for (int f = 0; f < 110; f++)
                {
                    yield return 0;
                    if (f == 2) Input.SimulateKeyPress(Keys.D9);
                    var wide = world.Get<Transform>(enemy).Scale.X;
                    var step_ = (at(enemy) - place).Length();
                    place = at(enemy);
                    if (step_ > 1) { jumped = f / 60.0f; check(wide < 0.01f, $"[battle] blink : the body cannot be seen while it jumps (width {wide:F4})"); }
                    else walked = MathF.Max(walked, step_);
                    thinnest = MathF.Min(thinnest, wide);
                    if (jumped > 0 && back < 0 && wide > 0.999f) { back = f / 60.0f; check(facing() < 3, $"[battle] blink : it faces the player when it appears ({facing():F1} degrees)"); }
                    rings = Math.Max(rings, all("BlinkOut").Count);
                    arrive = Math.Max(arrive, all("BlinkIn").Count);
                    if (jumped > 0 && all("BlinkIn") is [var ring, ..] && back < 0) check2((at(ring) - at(enemy)).Flat().Length() < 0.05f);
                    shoot(approach ? "blinknear" : "blinkfar", f);
                }
                var distance = (at(enemy) - at(girl)).Flat().Length();
                check(jumped is > 0.2f and < 0.5f && back is > 0.6f and < 1.1f && thinnest < 0.01f && walked < 0.1f, $"[battle] blink : gone after {jumped:F2} s, back after {back:F2} s");
                check(rings == 1 && arrive == 1 && misplaced == 0, $"[battle] blink : a ring where it leaves and a ring where it appears ({rings}, {arrive})");
                check(approach ? distance is > 2 and < 4.6f : distance > 6.5f, $"[battle] blink : {(approach ? "closes in" : "gets away")} ({(from - at(girl)).Flat().Length():F1} -> {distance:F1})");
                check(at(enemy).Flat().Length() < 9.6f, $"[battle] blink : stays inside the stage ({at(enemy).Flat().Length():F1})");
            }
            for (int f = 0; f < 60; f++) yield return 0;
            check(all("BlinkOut").Count + all("BlinkIn").Count == 0, "[battle] blink : the rings are gone at the end");
        }

        if (keys.Contains('6'))
        {
            Input.SimulateKeyPress(Keys.D6);
            var fields = world.Pools.First(p => p.ComponentType.Name == "EnemyGlassAttack");
            object? field = null;
            T of<T>(string name) => (T)field!.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(field)!;
            float chant = -1, burst = -1, lockedFor = 0, square = 0, even = 0, wrongLane = 0, end = -1;
            int bullets = 0, blasts = 0, pieces = 0, hits = 0, lanes = 0;
            float angle = 0;
            double slowest = 0, total = 0;
            var slowestAt = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Input.SimulateKeyHold(Keys.D, true);   // 歩いて、長方形が追うこと / 止まることを見る
            for (int f = 0; f < 420; f++)
            {
                yield return 0;
                if (f == 30) Input.SimulateKeyPress(Keys.D9);
                var ms = clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                total += ms;
                if (f > 0 && ms > slowest) { slowest = ms; slowestAt = f; }
                if (f == 134) Input.SimulateKeyHold(Keys.D, false);
                var data = fields.GetBoxed(enemy.Id);
                field ??= data.GetType().GetField("Field", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(data);
                bullets = Math.Max(bullets, all("FunnelBullet").Count);
                blasts = Math.Max(blasts, all("GlassBlast").Count);
                pieces = Math.Max(pieces, all("GlassShatter").Count);
                hits = Math.Max(hits, all("GlassHit").Count);
                if (field != null)
                {
                    if (chant < 0) { chant = f / 60.0f; lanes = of<int>("Lanes"); }
                    if (of<float>("Angle") != angle) { angle = of<float>("Angle"); lockedFor = 0; } else if (burst < 0) lockedFor += 1 / 60.0f;
                    if (burst < 0 && of<float>("Burst") >= 0)
                    {
                        burst = f / 60.0f;
                        var way = field.GetType().GetMethod("Way")!;
                        var ways = Enumerable.Range(0, lanes).Select(i => (Vector3)way.Invoke(field, [i])!).ToArray();
                        even = Enumerable.Range(0, lanes).Max(i => MathF.Abs(MathEx.Angle(ways[i], ways[(i + 1) % lanes]) - 360.0f / lanes));
                        wrongLane = ways.Min(w => MathEx.Angle(w, (at(girl) - at(enemy)).Flat()));
                    }
                    // 長方形 : 中心線は接線に垂直。発動の少し後に、線の上は刃の中 / 線と線の間は外
                    if (burst > 0 && MathF.Abs(f / 60.0f - burst - 0.7f) < 0.009f)
                    {
                        var inside = field.GetType().GetMethod("Contains")!;
                        for (int i = 0; i < lanes; i++)
                            foreach (var r in new[] { 5.0f, 7.0f, 10.0f })
                            {
                                Vector3 point(float a, float side) => at(enemy) + new Vector3(MathF.Cos(a), 0, MathF.Sin(a)) * r + new Vector3(-MathF.Sin(a), 0, MathF.Cos(a)) * side;
                                var a = angle + MathF.Tau * i / lanes;
                                bool inLane(float a, float side) => (bool)inside.Invoke(field, [point(a, side), 0.0f])!;
                                if (!inLane(a, 0) || !inLane(a, 1.25f) || !inLane(a, -1.25f) || inLane(a, 1.35f) || inLane(a, -1.35f) || inLane(a + MathF.PI / lanes, 0)) square++;
                            }
                    }
                    if (burst > 0 && end < 0 && f / 60.0f - burst > 0.1f && of<float>("Burst") >= of<float>("Stand") + 1.4f) end = f / 60.0f;
                }
                shoot("glass", f);
            }
            check(chant is > 0.3f and < 0.6f && burst is > 2.9f and < 3.2f, $"[battle] glass : chants from {chant:F2} s, goes off at the thrust ({burst:F2} s)");
            if (save == null) Console.WriteLine($"[Test] [battle] glass : {total / 420:F1} ms per frame, slowest {slowest:F0} ms (frame {slowestAt})");
            check(lockedFor is > 0.7f and < 1, $"[battle] glass : the rectangles stop moving before they go off ({lockedFor:F2} s to get away)");
            check(lanes == 8 && even < 0.1f && square == 0, $"[battle] glass : {lanes} rectangles, 2.6 wide, evenly spaced and square to the tangent (uneven {even:F2} degrees, {square} wrong)");
            check(wrongLane < 8 && hits >= 1, $"[battle] glass : one of them points at the player and hits (off by {wrongLane:F1} degrees, {hits} hit effects)");
            check(blasts == 1 && pieces == lanes * 4, $"[battle] glass : one big explosion, and the glass breaks at the end ({blasts}, {pieces} pieces)");
            check(bullets == 0, $"[battle] glass : no funnel bullets with the same clip ({bullets})");
            check(new[] { "GlassChant", "GlassBlast", "GlassShatter", "GlassHit" }.All(n => all(n).Count == 0), "[battle] glass : everything is removed at the end");
        }

        if (keys.Contains('p'))   // 順番 : 攻撃の前に跳ぶ。攻撃を始めた時の距離を見る
        {
            Input.SimulateKeyPress(Keys.D0);
            var seen = new List<string>();
            var close = new List<float>();
            var jumps = 0;
            var place = at(enemy);
            bool wasChant = false, wasOther = false;
            for (int f = 0; f < 60 * 44; f++)
            {
                yield return 0;
                if ((at(enemy) - place).Length() > 1) jumps++;
                place = at(enemy);
                bool chant = all("GlassChant").Count > 0, other = all("LightCircle").Count > 0;
                var distance = (at(enemy) - at(girl)).Flat().Length();
                if (chant && !wasChant) { seen.Add($"glass {distance:F1}"); close.Add(distance); }
                if (other && !wasOther) seen.Add($"other {distance:F1}");
                (wasChant, wasOther) = (chant, other);
                shoot("order", f);
            }
            Input.SimulateKeyPress(Keys.D9);
            check(jumps >= 3 && close.Count >= 2 && close.All(d => d < 4.8f), $"[battle] order : blinks before the attacks ({jumps} times : {string.Join(" / ", seen)})");
            for (int f = 0; f < 420; f++) yield return 0;
        }

        if (keys.Contains('w'))
        {
            Input.SimulateKeyPress(Keys.D9);   // 攻撃しない
            Input.SimulateKeyHold(Keys.ShiftKey, true);
            float farthest = 0, nearest = 99, height = 0;
            foreach (var key in new[] { Keys.W, Keys.D, Keys.S, Keys.A })
            {
                Input.SimulateKeyHold(key, true);
                var reach = 0.0f;
                for (int f = 0; f < 420; f++)
                {
                    yield return 0;
                    reach = MathF.Max(reach, at(girl).Flat().Length());
                    height = MathF.Max(height, MathF.Abs(at(girl).Y));
                    if (f % 60 == 0) shoot($"wall_{key}", f);
                }
                farthest = MathF.Max(farthest, reach);
                nearest = MathF.Min(nearest, reach);
                Input.SimulateKeyHold(key, false);
            }
            Input.SimulateKeyHold(Keys.ShiftKey, false);
            for (int f = 0; f < 5; f++) yield return 0;
            check(nearest > 11 && farthest < 12, $"[battle] the cylinder wall stops the player in every direction (reached {nearest:F2} - {farthest:F2} of 12)");
            check(height < 0.05f, $"[battle] the player stays on the water (height up to {height:F3})");
        }
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
