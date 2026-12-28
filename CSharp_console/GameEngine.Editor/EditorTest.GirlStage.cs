using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の toon_stage (地形を歩く Toon Girl。StageWalker) の確認
//   --editor-test --editor-test-section girl-stage --project <SampleProject>
//   キーを押しっぱなしにして 8 方向へ歩き / ダッシュさせ、足が地面から離れない / 落ちない / 壁に入らないことを、
//   StageWalker とは別に、毎フレーム当たり用の地形へのレイで見る
//   --editor-test-section girl-stage-pad : ゲームパッドの値を差し替えて、歩き / ダッシュ / カメラ / 戻る を見る
//     (Gamepad._loaded を false にすると、エンジンは本物のパッドを読まず、入れた値がそのまま残る)
//     環境変数 GIRL_STAGE_SAVE=フォルダ : 撮った絵を PNG で残す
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

    private sealed class PadInjector : ISystem
    {
        public required Array States;
        public object? State;
        public void Update(World world) { if (State != null) States.SetValue(State, 0); }
    }

    private IEnumerable<int> girlStagePad()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/toon_stage.scene.json");
        if (!File.Exists(full))
        {
            Console.WriteLine("[Test] (girl-stage-pad section skipped : no toon_stage in this project. Use --project <SampleProject>)");
            yield break;
        }
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var loadedField = typeof(Gamepad).GetField("_loaded", hidden)!;
        var states = (Array)typeof(Gamepad).GetField("_states", hidden)!.GetValue(null)!;
        var wasLoaded = loadedField.GetValue(null);
        // 他の System の前に入れる (このコードの所で直接入れると、次の Gamepad.Update が「前のフレームの値」にも写し、GetButtonDown が起きない)
        var injector = new PadInjector { States = states };
        var systems = (List<ISystem>)typeof(Engine).GetField("_systems", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_app.Engine)!;
        void pad(Vector2 left = default, Vector2 right = default, GamepadButton buttons = GamepadButton.None, bool connected = true)
        {
            var state = Activator.CreateInstance(states.GetType().GetElementType()!)!;
            void set(string name, object value) => state.GetType().GetField(name)!.SetValue(state, value);
            set("Connected", connected ? 1u : 0u);
            set("Type", connected ? 1u : 0u);
            set("Buttons", (uint)buttons);
            set("LeftX", left.X); set("LeftY", left.Y);
            set("RightX", right.X); set("RightY", right.Y);
            injector.State = state;
        }
        var save = Environment.GetEnvironmentVariable("GIRL_STAGE_SAVE");
        void shot(string name) { if (save != null) captureEditorWindow(Path.Combine(save, name + ".png")); }

        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        Time.CaptureDeltaTime = 1.0f / 60;
        loadedField.SetValue(null, false);
        for (int i = 1; i < states.Length; i++) states.SetValue(Activator.CreateInstance(states.GetType().GetElementType()!)!, i);
        pad();
        systems.Insert(0, injector);
        _app.TogglePlay();
        for (int i = 0; i < 60; i++) yield return 0;

        var world = World;
        var girl = world.Find("Toon Girl");
        var camera = world.Find("Main Camera");
        Vector3 feet() => world.Get<Transform>(girl).Position;
        Vector3 look() => world.Get<Transform>(camera).Forward;
        float yaw() => MathEx.SignedAngle(Vector3.UnitZ, look().Flat(), Vector3.UnitY);
        float distance() => (world.Get<Transform>(camera).Position - (feet() + Vector3.UnitY * 1.3f)).Length();
        var start = feet();
        check(world.Get<Camera>(camera).Ssao.Enabled, "[girl-stage-pad] SSAO is on");
        shot("start");
        check(profilerValue("Draws skipped") == 0, $"[girl-stage-pad] every object is drawn ({profilerValue("Draw slots used"):N0} draw slots, {profilerValue("Cluster draws"):N0} cluster draws, {profilerValue("Draws skipped"):N0} skipped)");

        // 左スティック : カメラから見た前へ。倒す量で速さが変わる。B でダッシュ
        var moved = new List<float>();
        foreach (var (stick, button) in new[] { (0.5f, GamepadButton.None), (1.0f, GamepadButton.None), (1.0f, GamepadButton.B) })
        {
            pad(buttons: GamepadButton.Y);
            for (int i = 0; i < 3; i++) yield return 0;
            pad();
            for (int i = 0; i < 20; i++) yield return 0;
            var from = feet();
            var forward = look().Flat().NormalizedOrZero();
            pad(left: new Vector2(0, stick), buttons: button);
            for (int i = 0; i < 90; i++) yield return 0;
            var step = (feet() - from).Flat();
            moved.Add(step.Length());
            check(Vector3.Dot(step.NormalizedOrZero(), forward) > 0.8f, $"[girl-stage-pad] left stick {stick:F1} + {button} : walks away from the camera ({step.Length():F2} units in 1.5 s)");
        }
        check(moved[0] < moved[1] * 0.7f && moved[2] > moved[1] * 1.8f, $"[girl-stage-pad] half tilt < full tilt < dash ({string.Join(" / ", moved.Select(m => m.ToString("F2")))})");
        shot("dash");
        pad();
        for (int i = 0; i < 90; i++) yield return 0;
        pad(buttons: GamepadButton.Y);
        for (int i = 0; i < 5; i++) yield return 0;
        check((feet() - start).Length() < 0.1f, "[girl-stage-pad] Y goes back to the start");
        pad();
        for (int i = 0; i < 60; i++) yield return 0;

        // 右スティック : 横は右へ、縦は上へ。R3 で背中側へ
        var oldYaw = yaw();
        pad(right: new Vector2(1, 0));
        for (int i = 0; i < 30; i++) yield return 0;
        var turned = MathEx.Repeat(yaw() - oldYaw + 180, 360) - 180;
        check(turned is > 60 and < 90, $"[girl-stage-pad] right stick turns the camera to the right ({turned:F1} degrees in 0.5 s)");
        pad();
        for (int i = 0; i < 30; i++) yield return 0;
        shot("right");
        var oldY = look().Y;
        pad(right: new Vector2(0, 1));
        for (int i = 0; i < 12; i++) yield return 0;
        check(look().Y > oldY + 0.15f, $"[girl-stage-pad] right stick up looks up ({oldY:F2} -> {look().Y:F2})");
        pad(right: new Vector2(0, -1));
        for (int i = 0; i < 12; i++) yield return 0;
        pad(buttons: GamepadButton.RightStick);
        for (int i = 0; i < 90; i++) yield return 0;
        var face = Vector3.Transform(-Vector3.UnitZ, world.Get<Transform>(girl).Rotation).Flat().NormalizedOrZero();
        check(Vector3.Dot(face, look().Flat().NormalizedOrZero()) > 0.99f, "[girl-stage-pad] right stick press : the camera goes behind the girl");

        // RB : 近づく (十字キーは魔法の選択)
        pad();
        for (int i = 0; i < 60; i++) yield return 0;
        var far = distance();
        pad(buttons: GamepadButton.RightShoulder);
        for (int i = 0; i < 30; i++) yield return 0;
        check(distance() < far - 1.0f, $"[girl-stage-pad] RB moves the camera closer ({far:F2} -> {distance():F2})");

        // パッドが抜けた時 : 止まる
        pad(connected: false);
        for (int i = 0; i < 60; i++) yield return 0;
        var rest = feet();
        for (int i = 0; i < 30; i++) yield return 0;
        check((feet() - rest).Flat().Length() < 0.01f, "[girl-stage-pad] unplugged : stands still");

        _app.TogglePlay();
        systems.Remove(injector);
        states.SetValue(Activator.CreateInstance(states.GetType().GetElementType()!)!, 0);
        loadedField.SetValue(null, wasLoaded);
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
