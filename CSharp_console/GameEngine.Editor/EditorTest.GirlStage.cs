using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の toon_stage (地形を歩く Toon Girl。StageWalker) の確認
//   --editor-test --editor-test-section girl-stage --project <SampleProject>
//   キーを押しっぱなしにして 8 方向へ歩き / ダッシュさせ、足が地面から離れない / 落ちない / 壁に入らないことを、
//   StageWalker とは別に、毎フレーム当たり用の地形へのレイで見る
//   環境変数 GIRL_STAGE_HOLD=秒 : 始めの場所と歩いた後で止める (画面を見る用)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> girlStage()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/toon_stage.scene.json");
        if (!File.Exists(full))
        {
            Console.WriteLine("[Test] (girl-stage section skipped : no toon_stage in this project. Use --project <SampleProject>)");
            yield break;
        }
        var hold = float.TryParse(Environment.GetEnvironmentVariable("GIRL_STAGE_HOLD"), out var h) ? h : 0;
        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 60; i++) yield return 0;

        var world = World;
        var physics = _app.Engine.Physics;
        var girl = world.Find("Toon Girl");
        Vector3 feet() => world.Get<Transform>(girl).Position;
        // 足元のずれ (地面が無ければ無限大)
        float gap()
        {
            var p = feet();
            return physics.Raycast(p + Vector3.UnitY * 0.8f, -Vector3.UnitY, out var hit, 3) ? p.Y - hit.Point.Y : float.PositiveInfinity;
        }

        var start = feet();
        check(MathF.Abs(gap()) < 0.02f, $"[girl-stage] stands on the ground at the start (gap {gap():F3}, at {start:F2})");
        for (var t = DateTime.Now; (DateTime.Now - t).TotalSeconds < hold;) yield return 0;

        var keys = new[] { new[] { Keys.W }, new[] { Keys.W, Keys.D }, new[] { Keys.D }, new[] { Keys.D, Keys.S }, new[] { Keys.S }, new[] { Keys.S, Keys.A }, new[] { Keys.A }, new[] { Keys.A, Keys.W } };
        foreach (var dash in new[] { false, true })
        {
            float worst = 0, climbed = 0, longest = 0;
            var text = new List<string>();
            foreach (var pressed in keys)
            {
                Input.SimulateKeyPress(Keys.R);
                for (int i = 0; i < 5; i++) yield return 0;
                foreach (var key in pressed) Input.SimulateKeyHold(key, true);
                if (dash) Input.SimulateKeyHold(Keys.ShiftKey, true);
                var from = feet();
                float path = 0;
                var last = from;
                for (int i = 0; i < (dash ? 600 : 300); i++)
                {
                    yield return 0;
                    var p = feet();
                    path += (p - last).Flat().Length();
                    last = p;
                    worst = MathF.Max(worst, MathF.Abs(gap()));
                    climbed = MathF.Max(climbed, MathF.Abs(p.Y - from.Y));
                }
                foreach (var key in pressed) Input.SimulateKeyHold(key, false);
                if (dash) Input.SimulateKeyHold(Keys.ShiftKey, false);
                for (int i = 0; i < 30; i++) yield return 0;
                longest = MathF.Max(longest, path);
                text.Add($"{string.Concat(pressed)} {path:F1}");
            }
            check(worst < 0.15f, $"[girl-stage] {(dash ? "dash" : "walk")} : the feet stay on the ground in 8 directions (worst gap {worst:F3}, height change up to {climbed:F1})");
            check(longest > (dash ? 25 : 5.5f), $"[girl-stage] {(dash ? "dash" : "walk")} : moves over the terrain ({string.Join(" / ", text)})");
        }

        // カメラと女の子の間に地形が無い
        var camera = world.Get<Transform>(world.Find("Main Camera")).Position;
        var head = feet() + Vector3.UnitY * 1.3f;
        var toCamera = camera - head;
        check(toCamera.Length() is > 0.4f and < 6 && !physics.Raycast(head, Vector3.Normalize(toCamera), out _, toCamera.Length()), $"[girl-stage] the camera sees the girl (distance {toCamera.Length():F2})");
        for (var t = DateTime.Now; (DateTime.Now - t).TotalSeconds < hold;) yield return 0;

        Input.SimulateKeyPress(Keys.R);
        for (int i = 0; i < 5; i++) yield return 0;
        check((feet() - start).Length() < 0.05f, "[girl-stage] R goes back to the start");
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
