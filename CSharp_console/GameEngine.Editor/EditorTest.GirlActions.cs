using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の toon_stage で、GirlAnmController の 1 回だけの動き (ジャンプ / 魔法) の確認
//   --editor-test --editor-test-section girl-actions --project <SampleProject>
//   ゲームパッドの A / X と、キーボードの Space / X。パッドの値は girl-stage-pad と同じ方法で差し替える
//   足が上がるか、終わったら待機へ戻るか、途中でほかの操作を受け付けないか、歩き / ダッシュ中のジャンプの距離を見る
//   環境変数 GIRL_STAGE_SAVE=フォルダ : 撮った絵を PNG で残す
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> girlActions()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/toon_stage.scene.json");
        if (!File.Exists(full) || !File.ReadAllText(full).Contains("Girl_Jump.anm.fbx"))
        {
            Console.WriteLine("[Test] (girl-actions section skipped : no toon_stage with the jump clip in this project. Use --project <SampleProject>)");
            yield break;
        }
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var loadedField = typeof(Gamepad).GetField("_loaded", hidden)!;
        var states = (Array)typeof(Gamepad).GetField("_states", hidden)!.GetValue(null)!;
        var stateType = states.GetType().GetElementType()!;
        var wasLoaded = loadedField.GetValue(null);
        var injector = new PadInjector { States = states };
        var systems = (List<ISystem>)typeof(Engine).GetField("_systems", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_app.Engine)!;
        void pad(float forward = 0, GamepadButton buttons = GamepadButton.None)
        {
            var state = Activator.CreateInstance(stateType)!;
            void set(string name, object value) => stateType.GetField(name)!.SetValue(state, value);
            set("Connected", 1u); set("Type", 1u); set("Buttons", (uint)buttons); set("LeftY", forward);
            injector.State = state;
        }
        var save = Environment.GetEnvironmentVariable("GIRL_STAGE_SAVE");

        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        Time.CaptureDeltaTime = 1.0f / 60;
        loadedField.SetValue(null, false);
        for (int i = 0; i < states.Length; i++) states.SetValue(Activator.CreateInstance(stateType)!, i);
        pad();
        systems.Insert(0, injector);
        _app.TogglePlay();
        for (int i = 0; i < 90; i++) yield return 0;

        var world = World;
        var girl = world.Find("Toon Girl");
        var toes = new[] { world.Find("Toes.L"), world.Find("Toes.R") };
        Vector3 root() => world.Get<Transform>(girl).Position;
        float lift() => toes.Min(t => world.Get<Transform>(t).WorldPosition.Y) - root().Y;
        string clip() => Path.GetFileName(world.Get<Animator>(girl).Clip?.Path ?? "(none)").Replace("Girl_", "").Replace(".anm.fbx", "");
        bool idle() => clip() is "Idle2" or "Look" or "Idle3";
        var rest = lift();

        // 押してから元へ戻るまでを見る (during : 毎フレーム呼ぶ)
        string name = "";
        float seconds = 0, highest = 0, moved = 0;
        IEnumerable<int> play(string label, string expected, Action press, Action release, Action<int>? during = null, int[]? shots = null)
        {
            var from = root();
            press();
            yield return 0; yield return 0;
            name = clip();
            release();
            highest = 0;
            int frame = 2;
            for (; frame < 400 && clip() == expected; frame++)
            {
                highest = MathF.Max(highest, lift() - rest);
                during?.Invoke(frame);
                if (save != null && shots?.Contains(frame) == true) captureEditorWindow(Path.Combine(save, $"{label}_{frame:d3}.png"));
                yield return 0;
            }
            seconds = frame / 60.0f;
            moved = (root() - from).Flat().Length();
        }

        // ---------- ジャンプ : 立ったまま ----------
        foreach (var w in play("jump", "Jump", () => pad(buttons: GamepadButton.A), () => pad(), shots: new[] { 4, 14, 22, 30, 36, 42, 50, 58, 63, 68, 74, 90 })) yield return w;
        check(name == "Jump" && highest is > 0.3f and < 0.6f && moved < 0.02f && idle(),
              $"[girl-actions] A jumps ({name}, feet up {highest:F2}, moved {moved:F3}, {seconds:F2} s, then {clip()})");
        for (int i = 0; i < 60; i++) yield return 0;
        check(MathF.Abs(lift() - rest) < 0.03f, $"[girl-actions] the feet are back on the ground ({lift() - rest:F3})");

        // 途中の X は受け付けない
        foreach (var w in play("jumpx", "Jump", () => pad(buttons: GamepadButton.A), () => pad(), f => { if (f == 30) pad(buttons: GamepadButton.X); if (f == 32) pad(); })) yield return w;
        check(name == "Jump" && idle(), $"[girl-actions] X in the air is ignored (then {clip()})");
        for (int i = 0; i < 40; i++) yield return 0;

        // ---------- ジャンプ : 歩き / ダッシュ ----------
        var far = new List<float>();
        foreach (var button in new[] { GamepadButton.None, GamepadButton.B })
        {
            pad(buttons: GamepadButton.Y);
            for (int i = 0; i < 4; i++) yield return 0;
            pad(1, button);
            for (int i = 0; i < 50; i++) yield return 0;
            foreach (var w in play(button == GamepadButton.B ? "dashjump" : "walkjump", "Jump", () => pad(1, button | GamepadButton.A), () => pad(1, button), shots: new[] { 4, 10, 16, 22, 28, 34, 40, 43 })) yield return w;
            far.Add(moved);
            var expected = button == GamepadButton.B ? "Run" : "Walk2";
            check(name == "Jump" && highest > 0.3f && clip() == expected && seconds < 0.85f, $"[girl-actions] A while moving : jumps {moved:F2} units in {seconds:F2} s, feet up {highest:F2}, then {clip()}");
            pad();
            for (int i = 0; i < 60; i++) yield return 0;
        }
        check(far[0] is > 0.7f and < 1.3f && far[1] > far[0] * 2, $"[girl-actions] a dash jump goes farther ({far[0]:F2} < {far[1]:F2})");

        // ---------- 魔法 ----------
        foreach (var w in play("cast", "Cast", () => pad(buttons: GamepadButton.X), () => pad(), f => { if (f == 60) pad(1, GamepadButton.A); if (f == 64) pad(); }, new[] { 6, 60, 100, 115, 130, 150, 180, 190, 205, 212 })) yield return w;
        check(name == "Cast" && moved < 0.02f && idle() && seconds is > 3.4f and < 3.8f, $"[girl-actions] X casts the spell, A and the stick are ignored ({name}, moved {moved:F3}, {seconds:F2} s, then {clip()})");
        for (int i = 0; i < 40; i++) yield return 0;
        foreach (var w in play("castmove", "Cast", () => pad(buttons: GamepadButton.X), () => pad(), f => { if (f == 150) pad(1); })) yield return w;
        check(clip() == "Walk2" && seconds is > 3.3f and < 3.55f, $"[girl-actions] moving after CastCancelTime goes on walking ({seconds:F2} s, then {clip()})");
        pad();
        for (int i = 0; i < 60; i++) yield return 0;

        // ---------- キーボード ----------
        foreach (var w in play("space", "Jump", () => Input.SimulateKeyPress(Keys.Space), () => { })) yield return w;
        check(name == "Jump" && idle(), $"[girl-actions] Space jumps ({name}, then {clip()})");
        for (int i = 0; i < 40; i++) yield return 0;
        foreach (var w in play("xkey", "Cast", () => Input.SimulateKeyPress(Keys.X), () => { })) yield return w;
        check(name == "Cast" && idle(), $"[girl-actions] the X key casts ({name}, then {clip()})");

        _app.TogglePlay();
        systems.Remove(injector);
        states.SetValue(Activator.CreateInstance(stateType)!, 0);
        loadedField.SetValue(null, wasLoaded);
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
