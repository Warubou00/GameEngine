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
//     - 必殺技     : 空へ跳んでカメラが向く → 天蓋の結晶が全部に降る → レーザーが 3 秒ねらい、0.5 秒止まり、5 秒撃って爆発 → 近づいて同心円のガラス
//                    7 = 立ったまま受ける (3 つとも当たる) / 8 = ダッシュの速さで逃げる (天蓋とレーザーには当たらない) / 9 = 途中でやめると地上に戻る
//     - 順番       : 攻撃の前に、詰める / 離れる の瞬間移動をする
//     - 円柱の壁   : どの向きへ動かしても、半径 12 の外へは出られない
//   環境変数 BATTLE_SAVE=フォルダ : 撮った絵を PNG で残す / BATTLE_KEYS=出す攻撃 (既定 23456789tw。t = 大きな玉の追尾 / w = 壁 / p = 順番) / BATTLE_STEP=撮る間隔 (コマ。既定 12)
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
        var keys = env("BATTLE_KEYS") ?? "234567d8e9stw";
        int step = Math.Max(number("BATTLE_STEP", 12), 1), first = number("BATTLE_FIRST", 0), last = number("BATTLE_LAST", 99999);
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
        void look()   // カメラを敵の方へ向ける
        {
            var w = walkers.GetBoxed(girl.Id)!;
            w.GetType().GetField("Yaw")!.SetValue(w, MathEx.SignedAngle(Vector3.UnitZ, (at(enemy) - at(girl)).Flat(), Vector3.UnitY));
            walkers.SetBoxed(girl, w);
        }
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
                if (f == 30) Input.SimulateKeyPress(Keys.Back);   // くり返さない
                var bullets = all("LightBullet");
                most = Math.Max(most, bullets.Count);
                foreach (var b in bullets)
                {
                    if (was.TryGetValue(b, out var old)) quickest = MathF.Max(quickest, (at(b) - old).Length() * 60);
                    was[b] = at(b);
                }
                shoot("barrage", f);
            }
            check(quickest > 18.5f, $"[battle] barrage : the bullets are fast ({quickest:F1} units per second)");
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
                if (f == 110) Input.SimulateKeyPress(Keys.Back);   // くり返さない
                var bullets = all("FunnelBullet");
                foreach (var b in bullets)
                {
                    if (!order.Contains(b))
                    {
                        order.Add(b);
                        // 相手から見た角度 (右 = 体の +X)
                        var local = Vector3.Transform(at(b) - at(enemy), Quaternion.Conjugate(world.Get<Transform>(enemy).Rotation));
                        seats.Add(MathF.Atan2(local.Y - 1.75f, local.X) * MathEx.Rad2Deg);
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
                if (order.Count is > 0 and < 16) worst = MathF.Max(worst, facing());
                shoot("funnel", f);
            }
            var steps = seats.Skip(1).Zip(seats, (a, b) => MathEx.Repeat(a - b, 360)).ToArray();
            check(order.Count == 16 && steps.All(s => MathF.Abs(s - 22.5f) < 4), $"[battle] funnel : 16 bullets, counter clockwise ({order.Count}, steps {string.Join(" ", steps.Select(s => s.ToString("F0")))} degrees)");
            check(worst < 12, $"[battle] funnel : the enemy keeps facing the player while the bullets appear (worst {worst:F1} degrees)");
            check(launched is > 2.9f and < 3.3f && firstWay.Count == 16, $"[battle] funnel : all bullets leave together at the thrust ({launched:F2} s, {firstWay.Count} flying)");
            check(swing is > 2 and < 6 && turned > 45, $"[battle] funnel : the bullets swing out in a big arc ({swing:F1} units off the straight line, turn {turned:F0} degrees)");
            check(near < 0.8f && flight < 2.5f, $"[battle] funnel : the bullets reach the player quickly (nearest {near:F2}, last one after {flight:F2} s)");
            check(all("FunnelBullet").Count == 0 && all("FunnelTrail").Count == 0, $"[battle] funnel : the bullets are gone at the end ({all("FunnelBullet").Count} left)");
        }

        foreach (var (key, name, scatter) in new[] { ('3', "blast", false), ('4', "scatter", true) })
        {
            if (!keys.Contains(key)) continue;
            // 前の攻撃で歩いた分を戻し、敵の方を見てから
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 30; f++) yield return 0;
            look();
            for (int f = 0; f < 5; f++) yield return 0;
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
                if (f == 30) Input.SimulateKeyPress(Keys.Back);   // くり返さない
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
                        if (flew > 0 && collapsing < 0 && MathF.Abs(speed - 8.0f) > 0.5f) collapsing = f / 60.0f;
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
                    spread = angles.Skip(1).Zip(angles, (a, b) => MathF.Abs(a - b - 30)).Max();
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
            check(flew > 0 && slowest > 7.4f && fastest < 8.6f, $"[battle] {name} : the orb flies at an even speed ({slowest:F1} - {fastest:F1} units per second)");
            check(boom > flew && (landed - target).Flat().Length() < 2.0f && MathF.Abs(landed.Y) < 0.05f, $"[battle] {name} : it explodes where the player stood ({boom:F2} s, {(landed - target).Flat().Length():F2} away, height {landed.Y:F2})");
            check(boom - collapsing > (scatter ? 1.0f : 0.25f) && collapsing > 0, $"[battle] {name} : it pulls everything in before the explosion ({boom - collapsing:F2} s)");
            if (scatter) check(most == 12 && spread < 1 && offAxis < 1 && scatterSpeed is > 11 and < 13, $"[battle] {name} : 12 bullets leave the circle evenly, square to the tangent ({most}, uneven {spread:F2}, off {offAxis:F2} degrees, {scatterSpeed:F1} units per second)");
            if (scatter) check(wide is > 0.65f and < 0.8f && lane is > 0.4f and < 1.4f, $"[battle] {name} : the bullets are big and can only just be avoided (radius {wide:F2}, {lane:F2} between them 4 units away)");
            else check(most == 0, $"[battle] {name} : no bullets after the explosion ({most})");
            check(new[] { "LightOrb", "StarOrb", "LightBlast", "StarBlast", "StarBullet", "StarTrail", "StarHit", "LightGather", "StarGather", "LightCollapse", "StarCollapse" }.All(n => all(n).Count == 0), $"[battle] {name} : everything is removed at the end");
        }

        if (keys.Contains('t'))   // 玉が飛んでいる間、横へ走る
            {
                Input.SimulateKeyPress(Keys.R);
                for (int f = 0; f < 60; f++) yield return 0;
                look();
                // 壁に当たって止まらないように、舞台の広い側へ
                var side = Vector3.Dot(Vector3.Cross(Vector3.UnitY, (at(enemy) - at(girl)).Flat()), -at(girl)) >= 0 ? Keys.D : Keys.A;
                Input.SimulateKeyPress(Keys.D3);
                float bend = 0, turn = 0, miss = -1, left = 0, hit = 0;
                var landed = false;
                Vector3 start = default, aim = default, was = default, way = default;
                for (int f = 0; f < 760; f++)
                {
                    yield return 0;
                    if (f == 30) Input.SimulateKeyPress(Keys.Back);   // くり返さない
                    var orb = all("LightOrb").FirstOrDefault();
                    if (f > 274 && miss < 0 && !orb.IsNull && was != default)
                    {
                        var moved = at(orb) - was;
                        if (start == default && moved.Length() > 0.03f)
                        {
                            (start, aim) = (was, at(girl));
                            left = f / 60.0f;
                            Input.SimulateKeyHold(side, true);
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
                        Input.SimulateKeyHold(side, false);
                    }
                    shoot("track", f);
                }
                check(bend > 1 && turn < 90 && hit < 3 && miss is > 3 and < 6, $"[battle] track : the orb follows a player who runs, but falls soon and can be avoided ({bend:F1} units to the side, {turn:F0} degrees per second at most, explodes {miss:F1} away after {hit:F1} s)");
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
                    if (f == 2) Input.SimulateKeyPress(Keys.Back);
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
                if (f == 30) Input.SimulateKeyPress(Keys.Back);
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
                                if (!inLane(a, 0) || !inLane(a, 1.35f) || !inLane(a, -1.35f) || inLane(a, 1.45f) || inLane(a, -1.45f) || inLane(a + MathF.PI / lanes, 0)) square++;
                            }
                    }
                    if (burst > 0 && end < 0 && f / 60.0f - burst > 0.1f && of<float>("Burst") >= of<float>("Stand") + 1.4f) end = f / 60.0f;
                }
                shoot("glass", f);
            }
            check(chant is > 0.3f and < 0.6f && burst is > 2.9f and < 3.2f, $"[battle] glass : chants from {chant:F2} s, goes off at the thrust ({burst:F2} s)");
            if (save == null) Console.WriteLine($"[Test] [battle] glass : {total / 420:F1} ms per frame, slowest {slowest:F0} ms (frame {slowestAt})");
            check(lockedFor is > 0.7f and < 1, $"[battle] glass : the rectangles stop moving before they go off ({lockedFor:F2} s to get away)");
            check(lanes == 8 && even < 0.1f && square == 0, $"[battle] glass : {lanes} rectangles, 2.8 wide, evenly spaced and square to the tangent (uneven {even:F2} degrees, {square} wrong)");
            check(wrongLane < 8 && hits >= 1, $"[battle] glass : one of them points at the player and hits (off by {wrongLane:F1} degrees, {hits} hit effects)");
            check(blasts == 1 && pieces == lanes * 4, $"[battle] glass : one big explosion, and the glass breaks at the end ({blasts}, {pieces} pieces)");
            check(bullets == 0, $"[battle] glass : no funnel bullets with the same clip ({bullets})");
            check(new[] { "GlassChant", "GlassBlast", "GlassShatter", "GlassHit" }.All(n => all(n).Count == 0), "[battle] glass : everything is removed at the end");
        }

        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        object? ultimate(string name)
        {
            var boxed = world.Pools.First(p => p.ComponentType.Name == "EnemyUltimate").GetBoxed(enemy.Id)!;
            return boxed.GetType().GetField(name, Any)!.GetValue(boxed);
        }
        var camera = world.Find("Main Camera");
        float seen(Vector3 p) => MathEx.Angle(Vector3.Transform(Vector3.UnitZ, world.Get<Transform>(camera).Rotation), p - world.Get<Transform>(camera).Position);
        void put(Vector3 p) { world.Get<Transform>(girl).Position = p; }
        int left_() => world.GetPool<Transform>().Entities.ToArray().Count(e => (world.GetName(e) ?? "").StartsWith("Ult") && at(e).Y > -50);
        bool home() => MathF.Abs(at(enemy).Y) < 0.05f && at(enemy).Flat().Length() < 9.7f && ultimate("Phase")!.ToString() == "None";
        const float Dash = 4.2f / 60;

        // ---------- 必殺技 : つらら → 魔法陣 → 涙 → 全体を焼く光 ----------
        foreach (var dodge in new[] { false, true })
        {
            if (!keys.Contains(dodge ? 'd' : '7')) continue;
            var title = dodge ? "ultimate, hiding" : "ultimate";
            Input.SimulateKeyPress(Keys.Back);
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 60; f++) yield return 0;
            Input.SimulateKeyPress(Keys.D7);
            var time = new Dictionary<string, float>();
            var hurt = new Dictionary<string, int>();
            var known = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var knownHits = new HashSet<Entity>();
            var landings = new List<float>();
            var big = new List<Vector3>();
            float outside = 99, height = 0, offScreen = 0, down = 99, circle = 0, tearAt = -1, white = 0, closest = 99, tearOff = 99;
            int pulses = 0;
            float turned = 0, glance = 0, pull = 0, near = 0, closer = 99, held = 99, moved = 0, kept = 99, faced = 0, waited = -1;
            int resting = 0; Vector3? spent = null;
            Quaternion? still = null;
            float early = 0, whole = -1;
            var once = false;
            double slowest = 0, total = 0; int slowestAt = 0, frames = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var radiance = world.Pools.First(p => p.ComponentType.Name == "EnemyUltimate").ComponentType.Assembly.GetType("GameEngine_console.BattleRadiance")!;
            for (int f = 0; f < 2040; f++)
            {
                yield return 0;
                var ms = clock.Elapsed.TotalMilliseconds; clock.Restart();
                if (f > 0) { total += ms; frames++; if (ms > slowest) { slowest = ms; slowestAt = f; } }
                var now = f / 60.0f;
                var phase = ultimate("Phase")!.ToString()!;
                if (phase == "None" && time.ContainsKey("Radiance") && !once) { once = true; Input.SimulateKeyPress(Keys.Back); }
                time.TryAdd(phase, now);
                var t = now - time[phase];
                foreach (var h in all("GlassHit")) if (knownHits.Add(h) && (at(h) - at(girl) - Vector3.UnitY).Length() < 1.0f) hurt[phase] = hurt.GetValueOrDefault(phase) + 1;
                // 降っているつらら
                var marks = new List<(Vector3 At, float Land, bool Big)>();
                if (ultimate("Ice") is { } field)
                {
                    object? of(object o, string n) => o.GetType().GetField(n, Any)!.GetValue(o);
                    var clockIce = (float)of(field, "Burst")!;
                    foreach (var drop in (System.Collections.IEnumerable)of(field, "Ice")!)
                    {
                        var (spot, isBig, landed) = ((Vector3)of(drop, "At")!, (bool)of(drop, "Big")!, (bool)of(drop, "Landed")!);
                        if (landed && known.Add(drop)) { if (isBig) big.Add(spot); else landings.Add(now); }
                        if (!landed) marks.Add((spot, (float)of(drop, "Land")! - clockIce, isBig));
                    }
                }
                if (phase is "Icicles" or "Royal" or "Radiance") { outside = MathF.Min(outside, at(enemy).Flat().Length()); height = MathF.Max(height, at(enemy).Y); }
                if (phase == "Icicles" && t > 4.2f) { offScreen = MathF.Max(offScreen, seen(at(enemy) + Vector3.UnitY)); down = MathF.Min(down, -MathF.Asin(Vector3.Transform(Vector3.UnitZ, world.Get<Transform>(camera).Rotation).Y) * MathEx.Rad2Deg); }
                if (phase == "Icicles")
                {
                    // 始めは敵を近くから見せる → 戻ってから、少し待って降り始める
                    if ((world.Get<Transform>(camera).Position - at(enemy)).Length() < 6.5f && seen(at(enemy) + Vector3.UnitY) < 25) faced = MathF.Max(faced, t);
                    if (waited < 0 && marks.Count > 0) waited = t;
                }
                if (all("UltCircle") is { Count: > 0 } circles) circle = at(circles[0]).Y;
                if (all("UltTear") is { Count: > 0 } tears) tearOff = at(tears[0]).Flat().Length();
                // 魔法陣が開く間は、軽く見上げる
                var apart = (world.Get<Transform>(camera).Position - at(girl)).Flat().Length();
                if (phase == "Royal" && t is > 1 and < 3.2f) pull = MathF.Max(pull, apart);
                if (phase == "Royal" && t is > 0.3f and < 3) closer = MathF.Min(closer, apart);
                if (phase == "Royal" && t > 3 || phase == "Radiance") held = MathF.Min(held, apart);   // 爆発が終わるまで、引いたまま
                // 後隙 : 敵は舞台の上で動かない。その間に、カメラが戻る
                if (phase == "Recover" && t > 1)
                {
                    resting++;
                    near = apart;
                    spent ??= at(enemy);
                    moved = MathF.Max(moved, (at(enemy) - spent.Value).Length());
                }
                if (phase == "Royal" && t is > 1 and < 2.9f) glance = MathF.Max(glance, MathF.Asin(Vector3.Transform(Vector3.UnitZ, world.Get<Transform>(camera).Rotation).Y) * MathEx.Rad2Deg);
                if (phase == "Royal" && t > 3 || phase == "Radiance" || phase == "Recover") kept = MathF.Min(kept, MathF.Asin(Vector3.Transform(Vector3.UnitZ, world.Get<Transform>(camera).Rotation).Y) * MathEx.Rad2Deg);
                if (phase == "Royal" && t > 5)
                {
                    // 魔法陣へ向けた後は、勝手に向きが変わらない
                    var cameraTurn = world.Get<Transform>(camera).Rotation;
                    still ??= cameraTurn;
                    turned = MathF.Max(turned, MathEx.Angle(Vector3.Transform(Vector3.UnitZ, still.Value), Vector3.Transform(Vector3.UnitZ, cameraTurn)));
                }
                if (tearAt < 0 && all("UltTearSplash").Count > 0) tearAt = t;
                if (phase == "Radiance")
                {
                    var bright = (float)radiance.GetField("White", Any | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
                    if (t is > 0.25f and < 0.7f) early = MathF.Max(early, bright);
                    if (whole < 0 && bright > 0.98f) whole = t;
                    pulses = Math.Max(pulses, all("UltPulse").Count);
                }
                white = MathF.Max(white, (float)radiance.GetField("White", Any | System.Reflection.BindingFlags.Static)!.GetValue(null)!);
                foreach (var p in big) if (phase == "Royal" && t > 0.3f) closest = MathF.Min(closest, (at(girl) - p).Flat().Length());
                if (dodge)
                {
                    var to = Vector3.Zero;
                    if (phase == "Icicles")
                    {
                        // 印を見て、いちばん危なくない向きへ走る
                        float danger(Vector3 way)
                        {
                            var sum = 0.0f;
                            foreach (var m in marks)
                            {
                                var p = at(girl) + way * 4.2f * MathF.Min(m.Land, 0.45f);
                                sum += MathF.Max((m.Big ? 2.2f : 1.25f) - (p - m.At).Flat().Length(), 0) / (m.Land + 0.12f);
                            }
                            return sum + MathF.Max((at(girl) + way).Flat().Length() - 9.0f, 0) * 2 + way.Length() * 0.02f;
                        }
                        to = Enumerable.Range(0, 25).Select(n => n == 24 ? Vector3.Zero : new Vector3(MathF.Cos(n * MathF.Tau / 24), 0, MathF.Sin(n * MathF.Tau / 24))).MinBy(danger);
                    }
                    else if (phase is "Royal" or "Radiance" && big.Count > 0)
                    {
                        // 始めは、つららを突き抜けようとしてみる → 裏へ回り込む
                        var ice = big.MinBy(p => (p - at(girl)).Flat().Length());
                        var goal = ice + Vector3.Normalize(ice.Flat()) * 2.3f;
                        to = (phase == "Royal" && t < 1.3f ? ice : goal) - at(girl);
                        var off = (at(girl) - ice).Flat();
                        if ((phase != "Royal" || t >= 1.3f) && off.Length() < 2.7f && Vector3.Dot(Vector3.Normalize(to.Flat() + Vector3.UnitX * 1e-4f), Vector3.Normalize(off)) < -0.2f)
                        {
                            var side = Vector3.Cross(Vector3.UnitY, Vector3.Normalize(off));
                            to = side * (Vector3.Dot(side, to) >= 0 ? 1 : -1) + Vector3.Normalize(off) * (off.Length() < 2.2f ? 0.6f : 0);
                        }
                        else if (to.Flat().Length() < 0.1f) to = Vector3.Zero;
                    }
                    if (to.Flat().Length() > 0.05f) put(at(girl) + Vector3.Normalize(to.Flat()) * Dash);
                }
                shoot(dodge ? "hide" : "royal", f);
            }
            var order = string.Join(" > ", time.Where(p => p.Key != "None").OrderBy(p => p.Value).Select(p => $"{p.Key} {p.Value:F1}"));
            check(new[] { "Rise", "Icicles", "Royal", "Radiance" }.All(time.ContainsKey) && time["Rise"] < time["Icicles"] && time["Icicles"] < time["Royal"] && time["Royal"] < time["Radiance"] && !time.ContainsKey("Laser") && !time.ContainsKey("Rings"), $"[battle] {title} : icicles, then the circle, then the light ({order})");
            check(outside > 12.5f && height is > 0.5f and < 3, $"[battle] {title} : stands outside the stage, not above it ({outside:F1} from the middle, {height:F1} high)");
            check(offScreen < 32 && down > 15, $"[battle] {title} : the camera looks down, and the enemy stays on the screen (down {down:F0} degrees, at most {offScreen:F0} from the middle)");
            check(faced is > 1.9f and < 2.8f && waited - faced > 1.1f && waited is > 3.6f and < 4, $"[battle] {title} : shows the enemy for {faced:F1} s, goes back, and the icicles start after {waited:F1} s");
            var most = landings.Select(a => landings.Count(b => b >= a && b < a + 0.2f)).DefaultIfEmpty(0).Max();
            check(landings.Count > 100 && most <= 16 && landings.Max() - landings.Min() > 5, $"[battle] {title} : many icicles, a few at a time ({landings.Count} in {landings.DefaultIfEmpty(0).Max() - landings.DefaultIfEmpty(0).Min():F1} s, at most {most} in 0.2 s)");
            check(big.Count == 3 && big.All(p => p.Flat().Length() is > 4.5f and < 7.5f), $"[battle] {title} : {big.Count} big icicles stay ({string.Join(" / ", big.Select(p => p.Flat().Length().ToString("F1")))} from the middle)");
            check(circle is > 15 and < 20 && tearOff < 0.01f && tearAt is > 7 and < 8.2f && still != null && turned < 6, $"[battle] {title} : the circle opens {circle:F1} up, one tear falls on the middle after {tearAt:F2} s and the camera does not turn by itself ({turned:F1} degrees, shake included)");
            check(glance is > 5 and < 25, $"[battle] {title} : the camera glances up at the circle while it opens (up to {glance:F0} degrees above the horizon)");
            check(kept > glance - 6, $"[battle] {title} : and stays turned to it until the end (at least {kept:F0} degrees)");
            {
                // プレイヤーがカメラを回し始めても、見えている向きから続く
                Vector3 ahead() => Vector3.Transform(Vector3.UnitZ, world.Get<Transform>(camera).Rotation);
                var (from, jump) = (ahead(), 0.0f);
                for (int f = 0; f < 90; f++)
                {
                    var w = walkers.GetBoxed(girl.Id)!;
                    w.GetType().GetField("LockRest", Any)!.SetValue(w, 0.7f);
                    walkers.SetBoxed(girl, w);
                    yield return 0;
                    jump = MathF.Max(jump, MathEx.Angle(from, ahead()));
                }
                check(jump < 1.5f, $"[battle] {title} : when the player takes the camera, it goes on from there ({jump:F1} degrees)");
            }
            check(pull - near is > 3.5f and < 8 && near > 3 && pull - closer > 1.2f && held > near + 3, $"[battle] {title} : the camera moves back while the circle opens, stays there until the burst is over, then returns ({closer:F1} > {pull:F1}, at least {held:F1} until the end, then {near:F1} units from the player)");
            check(resting > 150 && moved < 0.05f && spent is { } worn && worn.Flat().Length() < 12, $"[battle] {title} : afterwards the enemy is worn out on the stage ({resting / 60.0f:F1} s, moves {moved:F2})");
            check(white > 0.95f && early < 0.6f && whole is > 1.5f and < 2.6f && pulses >= 3, $"[battle] {title} : waves run out one after another, and the screen turns white little by little ({early:F2} at first, white after {whole:F2} s, {pulses} waves at once)");
            int harm(string p) => hurt.GetValueOrDefault(p);
            if (dodge)
            {
                check(hurt.Values.Sum() == 0, $"[battle] {title} : the icicles can be avoided, and behind the ice the light does not hit (ends {at(girl).Flat().Length():F1} from the middle, {string.Join(" / ", hurt.Select(p => $"{p.Key} {p.Value}"))})");
                check(closest > 0.95f, $"[battle] {title} : the girl cannot walk through the ice (never closer than {closest:F2})");
            }
            else check(harm("Icicles") > 2 && harm("Radiance") > 3, $"[battle] {title} : standing still, everything hits (icicles {harm("Icicles")}, light {harm("Radiance")})");
            check(home() && left_() == 0, $"[battle] {title} : back on the stage, and everything is removed at the end ({left_()} left)");
            if (save == null) Console.WriteLine($"[Test] [battle] {title} : {total / frames:F1} ms per frame, slowest {slowest:F0} ms (frame {slowestAt})");
        }

        foreach (var dodge in new[] { false, true })
        {
            if (!keys.Contains(dodge ? 'e' : '8')) continue;
            var title = dodge ? "laser, running" : "laser";
            Input.SimulateKeyPress(Keys.Back);
            for (int f = 0; f < 200; f++) yield return 0;
            Input.SimulateKeyPress(Keys.D8);
            var time = new Dictionary<string, float>();      // 段階ごとの始まり
            var hurt = new Dictionary<string, int>();
            var known = new HashSet<Entity>();
            float highest = 0, outside = 0, swung = 0, near = -1, far = 0, aimMoved = 0, locked = -1, fired = -1, burst = -1, apart_ = 0;
            Vector3 aim = default, lockedAim = default;
            var once = false;
            Vector3? held = null;
            var escape = Vector3.Zero;
            double slowest = 0, total = 0; int slowestAt = 0, frames = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int f = 0; f < 960; f++)
            {
                yield return 0;
                var ms = clock.Elapsed.TotalMilliseconds; clock.Restart();
                if (f > 0) { total += ms; frames++; if (ms > slowest) { slowest = ms; slowestAt = f; } }
                var now = f / 60.0f;
                var phase = ultimate("Phase")!.ToString()!;
                if (phase == "None" && time.ContainsKey("Blast") && !once) { once = true; Input.SimulateKeyPress(Keys.Back); }   // くり返さない
                time.TryAdd(phase, now);
                foreach (var h in all("GlassHit")) if (known.Add(h) && (at(h) - at(girl) - Vector3.UnitY).Length() < 1.0f) hurt[phase] = hurt.GetValueOrDefault(phase) + 1;
                if (phase == "Laser") { highest = MathF.Max(highest, at(enemy).Y); outside = MathF.Max(outside, at(enemy).Flat().Length()); }
                if (phase is "Rise" or "Laser" or "Blast")
                {
                    var gaze_ = Vector3.Transform(Vector3.UnitZ, world.Get<Transform>(camera).Rotation);
                    var apart = (world.Get<Transform>(camera).Position - at(girl)).Length();
                    held ??= gaze_;
                    if (near < 0) near = apart;
                    far = MathF.Max(far, apart);
                    swung = MathF.Max(swung, MathEx.Angle(held.Value, gaze_));
                }
                if (phase == "Laser")
                {
                    var t = now - time["Laser"]; var a = (Vector3)ultimate("Aim")!;
                    if (t < 2.4f) aim = a;
                    else if (!(bool)ultimate("Fired")!) { if (locked < 0) { locked = t; lockedAim = a; } aimMoved = MathF.Max(aimMoved, (a - lockedAim).Length()); }
                    if ((bool)ultimate("Fired")!) { if (fired < 0) fired = t; }
                }
                if (phase == "Blast" && burst < 0) { burst = now - time["Laser"]; apart_ = (at(girl) - (Vector3)ultimate("Aim")!).Flat().Length(); }
                // 逃げる : 天蓋は近い光の輪へ、レーザーはねらわれた所から離れる方へ、ダッシュの速さで走る
                if (dodge)
                {
                    var to = Vector3.Zero;
                    if ((phase == "Laser" && locked >= 0) || phase == "Blast")
                    {
                        // レーザーの下はくぐらず、横へ : 着弾点から 14.2 以上離れた (衝撃波 10.8 + 撃っている間に追ってくる 2.4 + 余裕 1)、舞台の中の場所のうち、レーザーに一番直角な所
                        var along = Vector3.Normalize((at(enemy) - lockedAim).Flat());
                        if (escape == Vector3.Zero)
                            escape = Enumerable.Range(0, 72).Select(n => new Vector3(MathF.Cos(n * MathF.Tau / 72), 0, MathF.Sin(n * MathF.Tau / 72)) * 10.8f)
                                .Where(p => (p - lockedAim).Flat().Length() > 14.2f).MinBy(p => MathF.Abs(Vector3.Dot(Vector3.Normalize((p - lockedAim).Flat()), along)));
                        var goal = escape;
                        to = goal - at(girl);
                        if ((goal - at(girl)).Flat().Length() < 0.2f) to = Vector3.Zero;
                    }
                    if (to.Flat().Length() > 0.05f) put(at(girl) + Vector3.Normalize(to.Flat()) * Dash);
                }
                shoot(dodge ? "laserrun" : "laser", f);
            }
            float span(string a, string b) => time.TryGetValue(b, out var y) && time.TryGetValue(a, out var x) ? y - x : -1;
            var order = string.Join(" > ", time.Where(p => p.Key != "None").OrderBy(p => p.Value).Select(p => $"{p.Key} {p.Value:F1}"));
            check(new[] { "Rise", "Laser", "Blast" }.All(time.ContainsKey) && span("Rise", "Laser") > 0 && span("Laser", "Blast") > 0 && !time.ContainsKey("Icicles"), $"[battle] {title} : only the laser ({order})");
            check(highest > 9 && outside > 13, $"[battle] {title} : flies out of reach ({highest:F1} high, {outside:F1} from the middle)");
            check(swung < 6 && far - near is > 4 and < 9, $"[battle] {title} : the camera does not turn to the beam ({swung:F1} degrees, shake included), it moves back to show everything ({near:F1} > {far:F1})");
            check(aimMoved < 0.01f && fired is > 2.8f and < 3.0f && burst is > 6.8f and < 7.05f, $"[battle] {title} : aims 2.4 s, stops, fires at {fired:F2} s, explodes at {burst:F2} s (moved {aimMoved:F2} after locking)");
            int harm(string p) => hurt.GetValueOrDefault(p);
            if (dodge) check(hurt.Values.Sum() == 0, $"[battle] {title} : dashing is enough to escape the beam and the shock wave ({apart_:F1} away at the explosion, {string.Join(" / ", hurt.Select(p => $"{p.Key} {p.Value}"))})");
            else check(harm("Laser") > 3 && harm("Blast") > 0, $"[battle] {title} : standing still, everything hits (beam {harm("Laser")}, explosion {harm("Blast")})");
            check(home() && left_() == 0, $"[battle] {title} : back on the stage, and everything is removed at the end ({left_()} left)");
            if (save == null) Console.WriteLine($"[Test] [battle] {title} : {total / frames:F1} ms per frame, slowest {slowest:F0} ms (frame {slowestAt})");
        }

        if (keys.Contains('9'))   // 近づいて爆発
        {
            Input.SimulateKeyPress(Keys.Back);
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 60; f++) yield return 0;
            Input.SimulateKeyPress(Keys.D9);
            float begun = -1, near = 99, ringAt = -1;
            bool other = false, stopped = false;
            var struck = 0;
            for (int f = 0; f < 300; f++)
            {
                yield return 0;
                if (begun >= 0 && f / 60.0f > begun + 0.7f && !stopped) { stopped = true; Input.SimulateKeyPress(Keys.Back); }   // くり返さない
                var phase = ultimate("Phase")!.ToString();
                other |= phase is "Icicles" or "Laser";
                if (begun < 0 && phase == "Rings") { begun = f / 60.0f; near = (at(enemy) - at(girl)).Flat().Length(); }
                struck = Math.Max(struck, all("GlassHit").Count(h => (at(h) - at(girl) - Vector3.UnitY).Length() < 1.0f));
                if (ringAt < 0 && all("UltRing").Count > 0) ringAt = f / 60.0f - begun;
                shoot("rings", f);
            }
            check(!other && near is > 1.8f and < 4.8f && ringAt is >= 0 and < 0.6f && struck > 0, $"[battle] rings : appears {near:F1} away from the player, the rings come out after {ringAt:F2} s, and hit when the player stands still ({struck} hits)");
            check(home() && left_() == 0, $"[battle] rings : nothing is left at the end ({left_()} left)");
        }

        if (keys.Contains('s'))   // 途中でやめる : 跳んでいる時 / つらら / 氷が残っている時 / 光の中 / レーザー
            foreach (var (key, name, stopAt) in new[] { (Keys.D7, "ultimate", 20), (Keys.D7, "ultimate", 300), (Keys.D7, "ultimate", 700), (Keys.D7, "ultimate", 1130), (Keys.D8, "laser", 420) })
            {
                Input.SimulateKeyPress(key);
                for (int f = 0; f < stopAt; f++) yield return 0;
                var was = ultimate("Phase");
                Input.SimulateKeyPress(Keys.Back);
                for (int f = 0; f < 240; f++) yield return 0;
                var stand = Vector3.Transform(Vector3.UnitY, world.Get<Transform>(enemy).Rotation).Y;
                check(home() && stand > 0.999f && left_() == 0 && ultimate("Ice") == null && world.Get<Transform>(enemy).Scale.X > 0.5f, $"[battle] {name} : stopped after {stopAt / 60.0f:F1} s ({was}), it comes back and nothing is left ({left_()} left)");
            }

        if (keys.Contains('p'))   // 順番 : 攻撃の前に跳ぶ。攻撃を始めた時の距離を見る
        {
            Input.SimulateKeyPress(Keys.D0);
            var order_ = new List<string>();
            var close = new List<float>();
            var jumps = 0;
            var place = at(enemy);
            bool wasChant = false, wasOther = false, special = false;
            for (int f = 0; f < 60 * 115; f++)
            {
                yield return 0;
                if ((at(enemy) - place).Length() > 1) jumps++;
                place = at(enemy);
                bool chant = all("GlassChant").Count > 0, other = all("LightCircle").Count > 0;
                var distance = (at(enemy) - at(girl)).Flat().Length();
                if (chant && !wasChant) { order_.Add($"glass {distance:F1}"); close.Add(distance); }
                if (other && !wasOther) order_.Add($"other {distance:F1}");
                if (!special && ultimate("Phase")!.ToString() == "Icicles") { special = true; order_.Add($"ultimate {f / 60} s"); }
                foreach (var (p, n) in new[] { ("Laser", "laser"), ("Rings", "rings") }) if (ultimate("Phase")!.ToString() == p && !order_.Contains(n)) order_.Add(n);
                (wasChant, wasOther) = (chant, other);
                shoot("order", f);
            }
            Input.SimulateKeyPress(Keys.Back);
            check(jumps >= 3 && close.Count >= 2 && close.All(d => d < 4.8f) && !special && order_.Contains("laser") && order_.Contains("rings"), $"[battle] order : blinks before the attacks, and there is no ultimate while the health is above half ({jumps} times : {string.Join(" / ", order_)})");
            for (int f = 0; f < 420; f++) yield return 0;
        }

        if (keys.Contains('w'))
        {
            Input.SimulateKeyPress(Keys.Back);   // 攻撃しない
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
            for (int f = 0; f < 5; f++) yield return 0;
            check(nearest > 11 && farthest < 12, $"[battle] the cylinder wall stops the player in every direction (reached {nearest:F2} - {farthest:F2} of 12)");
            check(height < 0.05f, $"[battle] the player stays on the water (height up to {height:F3})");
        }
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
