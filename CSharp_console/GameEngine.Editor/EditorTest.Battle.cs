using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の battle_stage (水面の上で敵と戦うシーン) の確認
//   --editor-test --editor-test-section battle --project <SampleProject>
//     - 弾幕       : 速く飛ぶ
//     - ファンネル : 10 発が、相手から見て反時計回りに 1 つずつ置かれる / 体は相手を向いたまま / 一斉に飛び、大きく弧を描いて相手へ集まる
//     - 大きな玉   : 頭の 3 m 上でふくらむ / 杖を突き出した時に飛ぶ / 着弾すると吸い込んでから爆発する
//                    飛び散る大玉 10 発は等間隔で、円の外を向く。間は、ぎりぎり通れる広さ
//     - 円柱の壁   : どの向きへ動かしても、半径 12 の外へは出られない
//   環境変数 BATTLE_SAVE=フォルダ : 撮った絵を PNG で残す / BATTLE_KEYS=出す攻撃 (既定 234w。w = 壁) / BATTLE_STEP=撮る間隔 (コマ。既定 12)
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
        var keys = env("BATTLE_KEYS") ?? "234w";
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
            float wide = 0, lane = 0, grownAt = -1, low = 99, high = 0, away = 0, collapsing = -1, flew = -1, boom = -1, slowest = 99, fastest = 0, biggest = 0;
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
            check(grownAt is >= 0 and < 1.2f && away < 0.05f && low > 2.8f && high < 3.2f && biggest > 12, $"[battle] {name} : the orb grows 3 units above the head ({grownAt:F2} s, {low:F2} - {high:F2} up, off by {away:F3})");
            check(flew > 0 && slowest > 4 && fastest < 5, $"[battle] {name} : the orb flies slowly ({slowest:F1} - {fastest:F1} units per second)");
            check(boom > flew && (landed - target).Flat().Length() < 2.0f && MathF.Abs(landed.Y) < 0.05f, $"[battle] {name} : it explodes where the player stood ({boom:F2} s, {(landed - target).Flat().Length():F2} away, height {landed.Y:F2})");
            check(boom - collapsing > (scatter ? 1.0f : 0.25f) && collapsing > 0, $"[battle] {name} : it pulls everything in before the explosion ({boom - collapsing:F2} s)");
            if (scatter) check(most == 10 && spread < 1 && offAxis < 1 && scatterSpeed is > 6 and < 8, $"[battle] {name} : 10 bullets leave the circle evenly, square to the tangent ({most}, uneven {spread:F2}, off {offAxis:F2} degrees, {scatterSpeed:F1} units per second)");
            if (scatter) check(wide is > 0.65f and < 0.8f && lane is > 0.6f and < 1.4f, $"[battle] {name} : the bullets are big and can only just be avoided (radius {wide:F2}, {lane:F2} between them 4 units away)");
            else check(most == 0, $"[battle] {name} : no bullets after the explosion ({most})");
            check(new[] { "LightOrb", "StarOrb", "LightBlast", "StarBlast", "StarBullet", "StarTrail", "StarHit", "LightGather", "StarGather", "LightCollapse", "StarCollapse" }.All(n => all(n).Count == 0), $"[battle] {name} : everything is removed at the end");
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
