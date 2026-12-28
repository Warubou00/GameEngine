using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// SampleProject の toon_stage で、魔法 (X) のエフェクト (MagicCaster / SpellPart) の確認
//   --editor-test --editor-test-section girl-magic --project <SampleProject>
//   炎 (矢印の上) と氷 (左) と雷 (下) を続けて撃つ。詠唱の間に魔法陣が足元に出るか、火柱 / 氷柱 / 落雷が身長 × 3 の距離に約 2 秒立つか、終わったら全部消えるかを見る
//   環境変数 GIRL_STAGE_SAVE=フォルダ : 撮った絵を PNG で残す / GIRL_MAGIC_STEP=コマ : 撮る間隔 (既定 12) / GIRL_MAGIC_SPELL=撮る魔法 (Fire / Ice / Thunder。既定 Ice) / GIRL_MAGIC_SCENE=シーンの名前 (既定 toon_stage)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> girlMagic()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath($"Assets/Scenes/{Environment.GetEnvironmentVariable("GIRL_MAGIC_SCENE") ?? "toon_stage"}.scene.json");
        if (!File.Exists(full) || !File.ReadAllText(full).Contains("MagicCaster"))
        {
            Console.WriteLine("[Test] (girl-magic section skipped : no toon_stage with MagicCaster in this project. Use --project <SampleProject>)");
            yield break;
        }
        var save = Environment.GetEnvironmentVariable("GIRL_STAGE_SAVE");
        var step = int.TryParse(Environment.GetEnvironmentVariable("GIRL_MAGIC_STEP"), out var s) ? Math.Max(s, 1) : 12;
        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 90; i++) yield return 0;

        var world = World;
        var girl = world.Find("Toon Girl");
        var feet = world.Get<Transform>(girl).Position;
        int entities = world.EntityCount;
        var shot = Environment.GetEnvironmentVariable("GIRL_MAGIC_SPELL") ?? "Ice";
        foreach (var (spell, key) in new[] { ("Fire", Keys.Up), ("Ice", Keys.Left), ("Thunder", Keys.Down) })
        {
            Input.SimulateKeyPress(key);
            yield return 0; yield return 0;
            float circleFrom = -1, circleTo = -1, strikeFrom = -1, strikeTo = -1, brightest = 0, bright = 0;
            var circleAt = Vector3.Zero;
            var strikeAt = Vector3.Zero;
            Input.SimulateKeyPress(Keys.X);
            for (int f = 0; f < 480; f++)
            {
                yield return 0;
                var t = f / 60.0f;
                var circle = world.Find(spell + "Circle");
                var strike = world.Find(spell + "Pillar");
                if (!circle.IsNull) { if (circleFrom < 0) circleFrom = t; circleTo = t; circleAt = world.Get<Transform>(circle).Position; }
                if (!strike.IsNull)
                {
                    if (strikeFrom < 0) strikeFrom = t;
                    strikeTo = t;
                    strikeAt = world.Get<Transform>(strike).Position;
                    // 火柱の時間 : 柱と一緒に光る点光源の明るさで見る
                    var light = world.Find(spell + "Pillar/Light");
                    if (!light.IsNull) { var v = world.Get<PointLight>(light).Intensity; brightest = MathF.Max(brightest, v); if (v > 1.0f && t > strikeFrom + 0.3f) bright += 1 / 60.0f; }
                }
                if (save != null && spell == shot && f % step == 0 && f < 420) captureEditorWindow(Path.Combine(save, $"magic_{f:d3}.png"));
            }
            var distance = (strikeAt - feet).Flat().Length();
            var face = Vector3.Transform(-Vector3.UnitZ, world.Get<Transform>(girl).Rotation).Flat().NormalizedOrZero();
            check(circleFrom is >= 0 and < 0.4f && circleTo is > 3.2f and < 4.2f && (circleAt - feet).Length() < 0.1f, $"[girl-magic] {spell} : the circle is at the feet while casting ({circleFrom:F2} - {circleTo:F2} s)");
            check(MathF.Abs(distance - 1.9f * 3) < 0.05f && Vector3.Dot((strikeAt - feet).Flat().NormalizedOrZero(), face) > 0.999f, $"[girl-magic] {spell} : the strike is 3 body heights ahead ({distance:F2} units, height difference {strikeAt.Y - feet.Y:F2})");
            check(bright is > 1.7f and < 2.4f && brightest > 15, $"[girl-magic] {spell} : the pillar burns about 2 s ({bright:F2} s, light {brightest:F1}, prefab {strikeFrom:F2} - {strikeTo:F2} s)");
            check(world.Find(spell + "Circle").IsNull && world.Find(spell + "Pillar").IsNull && world.EntityCount == entities, $"[girl-magic] {spell} : everything is removed ({world.EntityCount} entities, before {entities})");
        }
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 0;
    }
}
