using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の toon_stage → 天界の門 → battle_stage の流れの確認
//   --editor-test --editor-test-section stage-travel --project <SampleProject>
//     ガラスの道を上る (前に進むだけで、カメラが道なりに曲がる。足が離れない / 落ちない) → 山の頂上 → さらに上の空の門に入る → 真っ白 → ロード中の表示 → battle_stage に変わる
//     → 白が晴れて、女の子が門から歩いてくる (正面 → 右斜め前) → カメラが敵へ → 敵の紹介 → 戦いが始まる
//   環境変数 BATTLE_KEYS : s = 階段と門を、いろいろな所から撮るだけ / BATTLE_SAVE / BATTLE_STEP は、battle-player と同じ
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> stageTravel()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/toon_stage.scene.json");
        if (!File.Exists(full) || !File.ReadAllText(full).Contains("StageTravel"))
        {
            Console.WriteLine("[Test] (stage-travel section skipped : no toon_stage with StageTravel in this project. Use --project <SampleProject>)");
            yield break;
        }
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var save = Environment.GetEnvironmentVariable("BATTLE_SAVE");
        var step = int.TryParse(Environment.GetEnvironmentVariable("BATTLE_STEP"), out var n) ? Math.Max(n, 1) : 6;
        void shoot(string name, int f) { if (save != null && f % step == 0) captureEditorWindow(Path.Combine(save, $"{name}_{f:d3}.png")); }
        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 60; i++) yield return 0;

        var world = World;
        object? get(Entity e, string type, string field) { var data = world.Pools.First(p => p.ComponentType.Name == type).GetBoxed(e.Id)!; return data.GetType().GetField(field, any)!.GetValue(data); }
        void set(Entity e, string type, string field, object value) { var pool = world.Pools.First(p => p.ComponentType.Name == type); var data = pool.GetBoxed(e.Id)!; data.GetType().GetField(field, any)!.SetValue(data, value); pool.SetBoxed(e, data); }
        Vector3 at(Entity e) => world.Get<Transform>(e).Position;
        var girl = world.Find("Toon Girl");
        var eye = world.Find("Main Camera");
        var gate = world.Find("Celestial Gate");
        var door = at(gate);
        var bottom = at(world.Find("Glass Step 001"));
        void place(Vector3 to) { if (_app.Engine.Physics.Raycast(to + Vector3.UnitY * 0.8f, -Vector3.UnitY, out var under, 5)) to = under.Point; world.Get<Transform>(girl).Position = to; set(girl, "StageWalker", "LastPosition", to); set(girl, "StageWalker", "Yaw", 0.0f); set(girl, "StageWalker", "Pitch", 14.0f); }
        var road = Enumerable.Range(1, 400).Select(i => world.Find($"Glass Step {i:d3}")).TakeWhile(e => !e.IsNull).Select(at).ToArray();
        var summit = at(world.Find("Glass Platform Summit"));
        var highest = 0.0f;   // 地形の一番高い所
        for (float x = -30; x < 56; x += 1) for (float z = 40; z < 95; z += 1) if (_app.Engine.Physics.Raycast(new Vector3(x, 45, z), -Vector3.UnitY, out var top, 60) && world.GetName(top.Entity) == "Stage_COL") highest = MathF.Max(highest, top.Point.Y);
        check(road.Length > 100 && door.Y > highest + 8 && summit.Y > highest - 0.5f, $"[stage-travel] a road of {road.Length} glass steps to the summit ({summit.Y:F1}, the terrain is {highest:F1} high) and on to the gate in the sky ({door.Y:F1})");
        var gap = Enumerable.Range(1, road.Length - 1).First(i => (road[i] - road[i - 1]).Length() > 3);   // 台地の上を歩く所
        var stones = Enumerable.Range(1, 40).Select(i => world.Find($"Glass Stone {i:d2}")).TakeWhile(e => !e.IsNull).Select(at).Append(road[gap]).ToArray();

        // ---------- 上る ----------
        place(bottom + new Vector3(0, 0.6f, -3));
        for (int i = 0; i < 90; i++) yield return 0;
        if ((Environment.GetEnvironmentVariable("BATTLE_KEYS") ?? "").Contains('s'))
        {
            set(girl, "StageWalker", "OrbitCamera", false);
            var views = new (Vector3 From, Vector3 At)[]
            {
                (new Vector3(20, 0.5f, -42), door), (new Vector3(3, 11, 12), door - Vector3.UnitY * 12), (bottom + new Vector3(0.4f, 1.7f, -5), door - Vector3.UnitY * 8), (road[gap - 1] + new Vector3(0.6f, 1.6f, -1.5f), road[gap] + Vector3.UnitY),
                (road[gap] + new Vector3(0.3f, 1.8f, -3.5f), road[gap + 14] + Vector3.UnitY), (new Vector3(14, 34, 40), summit), (road[gap + 55] + new Vector3(0, 2, -1), road[gap + 70]), (summit + new Vector3(-4, 2.4f, 1), door), (door + new Vector3(-1.2f, 1.7f, -9), door + Vector3.UnitY * 3.2f), (new Vector3(-60, 58, 20), summit + new Vector3(8, 0, 0)), (new Vector3(30, 60, 110), summit + new Vector3(8, 2, 0)), (road[gap + 120] + new Vector3(0, 1.8f, 0), road[gap + 135] + Vector3.UnitY),
            };
            for (int v = 0; v < views.Length; v++)
            {
                if (v == 4) place(road[gap + 2]);
                for (int i = 0; i < 24; i++)
                {
                    ref var camera = ref world.Get<Transform>(eye);
                    (camera.Position, camera.Rotation) = (views[v].From, MathEx.LookRotation(Vector3.Normalize(views[v].At - views[v].From), Vector3.UnitY));
                    yield return 0;
                }
                if (save != null) captureEditorWindow(Path.Combine(save, $"view_{v:d3}.png"));
            }
            _app.TogglePlay();
            for (int i = 0; i < 3; i++) yield return 0;
            Time.CaptureDeltaTime = 0;
            yield break;
        }
        var physics = _app.Engine.Physics;
        var scenes = _app.Engine.Scenes;
        string scene() => scenes.ActiveScene?.Name ?? "";
        Entity travel() => world.Find("Stage Travel");
        string state() => travel().IsNull ? "" : get(travel(), "StageTravel", "State")!.ToString()!;
        float worst = 0, glow = 0, peak = 99; var stone = 0; var began = -1; var frames = 0; var last = at(girl); var still = 0;
        Input.SimulateKeyHold(Keys.W, true);
        for (int f = 0; f < 4200 && began < 0 && still < 60; f++)
        {
            yield return 0;
            frames = f;
            var p = at(girl);
            still = (p - last).Length() < 1e-4f ? still + 1 : 0;
            last = p;
            peak = MathF.Min(peak, (p - summit).Length());
            // 台地の上だけは、道しるべの板の方へ向く。ガラスの道では、前に進むだけ
            if ((p - road[gap - 1]).Flat().Length() < 0.8f) stone = Math.Max(stone, 1);
            if (stone > 0 && stone <= stones.Length)
            {
                var to = (stones[stone - 1] - p).Flat();
                if (to.Length() < 0.5f) stone++;
                set(girl, "StageWalker", "Yaw", MathEx.SignedAngle(Vector3.UnitZ, to, Vector3.UnitY));
            }
            worst = MathF.Max(worst, physics.Raycast(p + Vector3.UnitY * 0.8f, -Vector3.UnitY, out var hit, 3) ? MathF.Abs(p.Y - hit.Point.Y) : 9);
            glow = MathF.Max(glow, (float)get(gate, "StageGate", "Glow")!);
            if (state() == "Entering") began = f;
            shoot("climb", f);
        }
        check(began > 0 && worst < 0.15f && glow > 0.9f && peak < 3.5f, $"[stage-travel] climbs over the summit ({peak:F1} from the middle) and enters the gate ({frames / 60.0f:F1} s, worst gap {worst:F3}, the steps light up {glow:F2}, at {at(girl) - door:F2} from the gate)");
        if (began < 0) { Input.SimulateKeyHold(Keys.W, false); yield break; }

        // ---------- 白く光って、次のシーンへ ----------
        UUserWidget? screen() => _app.Engine.World.Pools.Any() ? UI.Manager?.Widgets.FirstOrDefault(w => w.Name == "StageTravel") : null;
        float white = 0, panel = 0, bar = 0; var seen = new List<string>(); var switched = -1; var whiteAt = 0.0f; var clock = System.Diagnostics.Stopwatch.StartNew(); var from = at(girl); var walked = 0.0f; double slow = 0;
        for (int f = 0; f < 6000 && clock.Elapsed.TotalSeconds < 60; f++)
        {
            var tick = clock.Elapsed.TotalMilliseconds;
            yield return 0;
            if (switched < 0) slow = Math.Max(slow, clock.Elapsed.TotalMilliseconds - tick);
            if (state() is { Length: > 0 } now && (seen.Count == 0 || seen[^1] != now)) seen.Add(now);
            if (screen() is { } hud)
            {
                white = hud.GetWidget("White")!.RenderOpacity;
                panel = MathF.Max(panel, hud.GetWidget("Loading")!.RenderOpacity);
                bar = MathF.Max(bar, hud.GetWidget<UProgressBar>("Bar")!.Percent);
            }
            if (switched < 0 && scene() != "battle_stage") walked = MathF.Max(walked, (at(girl) - from).Length());
            if (switched < 0 && scene() == "battle_stage") { switched = f; whiteAt = white; }
            if (state() != "Leaving" && (f < 80 || screen() is { } s && s.GetWidget("Loading")!.RenderOpacity > 0.5f)) shoot("travel", f);
            if (switched >= 0 && state() == "Leaving") break;
        }
        Input.SimulateKeyHold(Keys.W, false);
        check(walked > 0.8f && whiteAt > 0.99f && switched > 0, $"[stage-travel] the girl walks in ({walked:F1}), the screen turns white ({whiteAt:F2}) and only then the scene changes (after {clock.Elapsed.TotalSeconds:F1} s, slowest frame {slow:F0} ms)");
        check(seen.SequenceEqual(new[] { "Entering", "Loading", "Settling", "Leaving" }) && panel > 0.99f && bar > 0.99f, $"[stage-travel] {string.Join(" > ", seen)} (loading display {panel:F2}, progress {bar:F2})");
        if (switched < 0) yield break;

        // ---------- 門から出てくる → 敵の紹介 → 戦い ----------
        world = World; girl = world.Find("Toon Girl"); eye = world.Find("Main Camera");
        var enemy = world.Find("enemy01"); var battle = world.Find("Battle HUD");
        bool arriving() => (bool)get(battle, "BattleIntro", "Arriving")!;
        bool running() => (bool)get(battle, "BattleIntro", "Running")!;
        var home = (Vector3)get(battle, "BattleIntro", "Home")!;
        var way = (Vector3)get(battle, "BattleIntro", "Way")!;
        var exit = at(girl);
        Vector3 facing() => Vector3.Transform(Vector3.UnitZ, world.Get<Transform>(eye).Rotation);
        var (arrive, whole, frontal, diagonal, side, toEnemy, clip, gone, stuck) = (0, 0, 0.0f, 0.0f, 0.0f, 0.0f, "", false, 0.0f);
        for (int f = 0; f < 1100 && running(); f++)
        {
            yield return 0;
            var to = at(eye) - at(girl);
            if (arriving())
            {
                arrive = f;
                clip = Path.GetFileName(world.Get<Animator>(girl).Clip?.Path ?? "") is var name && name.Contains("Walk") ? name : clip;
                if (f == 120) frontal = MathEx.Angle(to.Flat(), way);                                                 // 正面にいる
                if (f == 220) (diagonal, side) = (MathEx.Angle(to.Flat(), way), Vector3.Dot(to, Vector3.Cross(Vector3.UnitY, way)));   // 右斜め前
                stuck = MathF.Max(stuck, MathF.Abs(at(girl).X));
            }
            else if (!gone) (gone, toEnemy) = (true, MathEx.Angle(facing().Flat(), (at(enemy) - at(eye)).Flat()));
            whole = f;
            shoot("arrive", f);
        }
        check((exit - home).Length() > 5 && (at(girl) - home).Length() < 0.02f && clip != "" && stuck < 0.05f, $"[stage-travel] the girl walks out of the gate ({(exit - home).Length():F1} away, {clip}) to her place");
        check(frontal < 15 && diagonal is > 25 and < 60 && side > 1, $"[stage-travel] first the camera is in front of her ({frontal:F0} deg), then diagonally on her right ({diagonal:F0} deg)");
        check(arrive is > 300 and < 560 && toEnemy < 12, $"[stage-travel] then it turns to the enemy ({toEnemy:F0} deg off, after {arrive / 60.0f:F1} s)");
        check(!running() && whole - arrive is > 400 and < 460 && !world.IsActive(world.Find("Arrival Gate")) && travel().IsNull && screen() == null, $"[stage-travel] the enemy is introduced and the battle starts ({whole / 60.0f:F1} s), the gate and the white screen are gone");
        for (int f = 0; f < 60; f++) { yield return 0; shoot("fight", f); }
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        check(!World.Find("Celestial Gate").IsNull, "[stage-travel] stopping goes back to toon_stage");
        Time.CaptureDeltaTime = 0;
    }
}
