using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の toon_stage で、十字キーの魔法の枠と UI (MagicCaster / MagicHud) の確認
//   --editor-test --editor-test-section girl-spells --project <SampleProject>
//   始めの中身 (上 = 炎 / 左 = 氷 / 下 = 雷)、選ぶ、空の枠は選べない、セット中の入れかえ、カメラが動かないことを、UI に出ている物で見る
//   環境変数 GIRL_STAGE_SAVE=フォルダ : 撮った絵を PNG で残す
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> girlSpells()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/toon_stage.scene.json");
        if (!File.Exists(full) || !File.ReadAllText(full).Contains("MagicHud"))
        {
            Console.WriteLine("[Test] (girl-spells section skipped : no toon_stage with MagicHud in this project. Use --project <SampleProject>)");
            yield break;
        }
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var loadedField = typeof(Gamepad).GetField("_loaded", hidden)!;
        var states = (Array)typeof(Gamepad).GetField("_states", hidden)!.GetValue(null)!;
        var stateType = states.GetType().GetElementType()!;
        var wasLoaded = loadedField.GetValue(null);
        var injector = new PadInjector { States = states };
        var systems = (List<ISystem>)typeof(Engine).GetField("_systems", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_app.Engine)!;
        void pad(GamepadButton buttons = GamepadButton.None)
        {
            var state = Activator.CreateInstance(stateType)!;
            void set(string name, object value) => stateType.GetField(name)!.SetValue(state, value);
            set("Connected", 1u); set("Type", 1u); set("Buttons", (uint)buttons);
            injector.State = state;
        }
        var save = Environment.GetEnvironmentVariable("GIRL_STAGE_SAVE");
        void shot(string name) { if (save != null) captureEditorWindow(Path.Combine(save, $"spells_{name}.png")); }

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
        for (int i = 0; i < 60; i++) yield return 0;

        var world = World;
        var hud = UI.GetWidget(world.Find("Magic HUD"));
        check(hud != null, "[girl-spells] the HUD is on the screen");
        if (hud == null) yield break;
        string[] sides = { "Up", "Left", "Down", "Right" };
        // 枠の中身 : 上 / 左 / 下 / 右 (無ければ -)
        string slots() => string.Join(" ", sides.Select(s => hud.GetWidget<UImage>("Icon" + s) is { IsVisible: true } icon ? Path.GetFileNameWithoutExtension(icon.Brush.Image) : "-"));
        // 輪が一番濃い枠 = 選んでいる枠
        string chosen() => sides.MaxBy(s => hud.GetWidget<UImage>("Ring" + s)!.ColorAndOpacity.W)!;
        string title() => hud.GetWidget<UTextBlock>("SpellName")!.Text;
        float eye() => (world.Get<Transform>(world.Find("Main Camera")).WorldPosition - world.Get<Transform>(world.Find("Toon Girl")).WorldPosition).Length();
        IEnumerable<int> press(GamepadButton button) { pad(button); for (int i = 0; i < 3; i++) yield return 0; pad(); for (int i = 0; i < 24; i++) yield return 0; }

        check(slots() == "Fire Ice Thunder HealPotion" && chosen() == "Up" && title() == "炎", $"[girl-spells] start : {slots()}, selected {chosen()} ({title()})");
        shot("0_start");
        var before = eye();
        foreach (var _ in press(GamepadButton.DPadLeft)) yield return 0;
        check(chosen() == "Left" && title() == "氷", $"[girl-spells] D-pad left selects ice ({chosen()}, {title()})");
        shot("1_ice");
        foreach (var _ in press(GamepadButton.DPadDown)) yield return 0;
        check(chosen() == "Down" && title() == "雷", $"[girl-spells] D-pad down selects thunder ({chosen()}, {title()})");
        shot("2_thunder");
        foreach (var _ in press(GamepadButton.DPadRight)) yield return 0;
        check(chosen() == "Down" && title().Contains("満タン") && hud.GetWidget<UTextBlock>("ItemCount")!.Text == "×5", $"[girl-spells] D-pad right : the healing item, not used at full health, thunder stays selected ({chosen()}, {title()})");
        foreach (var _ in press(GamepadButton.DPadUp)) yield return 0;
        check(chosen() == "Up" && MathF.Abs(eye() - before) < 0.05f, $"[girl-spells] D-pad up selects fire, the camera does not move ({before:F2} -> {eye():F2})");

        // セット中 : 上を押すと 炎 → 氷 (左と入れかわる)
        foreach (var _ in press(GamepadButton.Back)) yield return 0;
        check(hud.GetWidget("SetPanel")!.IsVisible, "[girl-spells] View opens the set mode");
        shot("3_set");
        foreach (var _ in press(GamepadButton.DPadUp)) yield return 0;
        check(slots() == "Ice Fire Thunder HealPotion", $"[girl-spells] set mode : up changes to ice and swaps with left ({slots()})");
        foreach (var _ in press(GamepadButton.DPadRight)) yield return 0;
        check(slots() == "Ice Fire Thunder HealPotion", $"[girl-spells] set mode : right stays the healing item ({slots()})");
        shot("4_swapped");
        foreach (var _ in press(GamepadButton.Back)) yield return 0;
        check(!hud.GetWidget("SetPanel")!.IsVisible && chosen() == "Left" && title() == "炎", $"[girl-spells] the selection follows the spell ({chosen()}, {title()})");

        // キーボードと、枠のクリック
        Input.SimulateKeyPress(Keys.Up);
        for (int i = 0; i < 24; i++) yield return 0;
        check(chosen() == "Up" && title() == "氷", $"[girl-spells] arrow up selects the new spell ({chosen()}, {title()})");
        hud.GetWidget<UButton>("ButtonLeft")!.Click();
        for (int i = 0; i < 24; i++) yield return 0;
        check(chosen() == "Left", $"[girl-spells] clicking a slot selects it ({chosen()})");
        // 撃っている途中で選び直しても、撃ち始めた魔法が出る
        Input.SimulateKeyPress(Keys.X);
        for (int i = 0; i < 30; i++) yield return 0;
        Input.SimulateKeyPress(Keys.Up);
        for (int i = 0; i < 120; i++) yield return 0;
        check(!world.Find("FirePillar").IsNull && world.Find("IcePillar").IsNull, "[girl-spells] changing the selection while casting does not change the spell being cast");

        _app.TogglePlay();
        for (int i = 0; i < 5; i++) yield return 0;
        _app.TogglePlay();
        for (int i = 0; i < 60; i++) yield return 0;
        hud = UI.GetWidget(World.Find("Magic HUD"))!;
        check(slots() == "Fire Ice Thunder HealPotion", $"[girl-spells] playing again starts from the scene's slots ({slots()})");
        _app.TogglePlay();
        systems.Remove(injector);
        states.SetValue(Activator.CreateInstance(stateType)!, 0);
        loadedField.SetValue(null, wasLoaded);
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
