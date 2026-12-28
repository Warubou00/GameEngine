using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の battle_stage (水面の上で敵と戦うシーン) の確認
//   --editor-test --editor-test-section battle --project <SampleProject>
//     - ファンネル : 10 発が、相手から見て反時計回りに 1 つずつ置かれる / 体は相手を向いたまま / 一斉に飛んで追いかける
//     - 大きな玉   : 体の中心でふくらむ / 杖を突き出した時に飛ぶ / 着弾すると爆発する / 飛び散る弾 10 発は等間隔で、円の外を向く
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
            for (int f = 0; f < 560; f++)
            {
                yield return 0;
                if (f == 30) Input.SimulateKeyPress(Keys.D9);   // くり返さない
                most = Math.Max(most, all("LightBullet").Count);
                shoot("barrage", f);
            }
            check(most > 10 && all("LightBullet").Count == 0, $"[battle] barrage : bullets fly and are gone at the end (at most {most} at once)");
        }

        if (keys.Contains('2'))
        {
            Input.SimulateKeyPress(Keys.D2);
            Input.SimulateKeyHold(Keys.D, true);   // 横へ歩きながら : 体が追うか / 弾が曲がるか
            var order = new List<Entity>();
            float worst = 0, launched = -1, turned = 0;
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
            check(turned is > 5 and < 115, $"[battle] funnel : the bullets turn after the player (up to {turned:F0} degrees)");
            check(all("FunnelBullet").Count == 0, $"[battle] funnel : the bullets are gone at the end ({all("FunnelBullet").Count} left)");
        }

        foreach (var (key, name, scatter) in new[] { ('3', "blast", false), ('4', "scatter", true) })
        {
            if (!keys.Contains(key)) continue;
            Input.SimulateKeyPress(key == '3' ? Keys.D3 : Keys.D4);
            float grownAt = -1, away = 0, flew = -1, boom = -1, slowest = 99, fastest = 0, biggest = 0;
            var target = at(girl);
            var previous = Vector3.Zero;
            var landed = Vector3.Zero;
            var most = 0;
            float spread = 0, offAxis = 0, scatterSpeed = 0;
            var old = new Dictionary<Entity, Vector3>();
            for (int f = 0; f < 640; f++)
            {
                yield return 0;
                if (f == 30) Input.SimulateKeyPress(Keys.D9);   // くり返さない
                var orb = all("LightOrb").FirstOrDefault();
                if (!orb.IsNull)
                {
                    var position = at(orb);
                    if (grownAt < 0) grownAt = f / 60.0f;
                    if (f < 215) away = MathF.Max(away, (position - at(enemy) - Vector3.UnitY * 1.15f).Length());
                    if (f < 255) biggest = MathF.Max(biggest, world.Get<PointLight>(orb).Intensity);
                    if (f > 274 && boom < 0 && previous != Vector3.Zero)
                    {
                        var speed = (position - previous).Length() * 60;
                        if (flew < 0) { flew = f / 60.0f; target = at(girl); }
                        if (speed > 0.5f) { slowest = MathF.Min(slowest, speed); fastest = MathF.Max(fastest, speed); }
                    }
                    previous = position;
                }
                var blast = all("LightBlast").FirstOrDefault();
                if (!blast.IsNull && boom < 0) { boom = f / 60.0f; landed = at(blast); }
                var bullets = all("ScatterBullet");
                if (bullets.Count > 0 && f / 60.0f > boom + 0.8f && scatterSpeed == 0 && bullets.All(old.ContainsKey))
                {
                    var angles = bullets.Select(b => MathF.Atan2(at(b).Z - landed.Z, at(b).X - landed.X) * MathEx.Rad2Deg).Order().ToArray();
                    spread = angles.Skip(1).Zip(angles, (a, b) => MathF.Abs(a - b - 36)).Max();
                    offAxis = bullets.Max(b => MathEx.Angle(at(b) - old[b], (at(b) - landed).Flat()));
                    scatterSpeed = bullets.Average(b => (at(b) - old[b]).Length() * 60);
                }
                most = Math.Max(most, bullets.Count);
                foreach (var b in bullets) old[b] = at(b);
                shoot(name, f);
            }
            check(grownAt is >= 0 and < 1.2f && away < 0.05f && biggest > 8, $"[battle] {name} : the orb grows in the middle of the body ({grownAt:F2} s, off by {away:F3})");
            check(flew > 0 && slowest > 3 && fastest < 4.2f, $"[battle] {name} : the orb flies slowly ({slowest:F1} - {fastest:F1} units per second)");
            check(boom > flew && (landed - target).Flat().Length() < 1.6f && MathF.Abs(landed.Y) < 0.05f, $"[battle] {name} : it explodes where the player stood ({boom:F2} s, {(landed - target).Flat().Length():F2} away, height {landed.Y:F2})");
            if (scatter) check(most == 10 && spread < 1 && offAxis < 1 && scatterSpeed is > 4 and < 6, $"[battle] {name} : 10 bullets leave the circle evenly, square to the tangent ({most}, uneven {spread:F2}, off {offAxis:F2} degrees, {scatterSpeed:F1} units per second)");
            else check(most == 0, $"[battle] {name} : no bullets after the explosion ({most})");
            check(all("LightOrb").Count == 0 && all("LightBlast").Count == 0 && all("ScatterBullet").Count == 0, $"[battle] {name} : everything is removed at the end");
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
