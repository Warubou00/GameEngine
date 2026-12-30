using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// 技の効果音 (SampleProject の SpellSound) の確認
//   --editor-test --editor-test-section battle-sounds --project <SampleProject>
//     n / r = 覚醒の前 / 後の技 : 決まった音が鳴り、詠唱の最後の響きと発動が合い、同時に鳴る数が増えすぎない
//     c = 途中でやめると詠唱の音も止まる   p = 音の付いたプレハブを 1 つずつ置くと、その音が鳴る
//   環境変数 BATTLE_KEYS="nrcp" : 確かめる物を選ぶ。全体の音量は 0 (EditorTest の始め) : バスのメーターで、音が出ていることを見る
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> battleSounds()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/battle_debug.scene.json");
        if (!File.Exists(full) || !File.Exists(_app.Database.FullPath("Assets/Script/SpellSound.cs")))
        {
            Console.WriteLine("[Test] (battle-sounds section skipped : no SpellSound in this project. Use --project <SampleProject>)");
            yield break;
        }
        var keys = Environment.GetEnvironmentVariable("BATTLE_KEYS") ?? "nrcp";
        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        _app.Selected = Entity.Null;
        Time.CaptureDeltaTime = 1.0f / 60;
        _app.TogglePlay();
        for (int i = 0; i < 2; i++) yield return 0;
        quietBattle();
        const System.Reflection.BindingFlags Inside = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        void set(string component, string field, object value)
        {
            var pool = World.Pools.First(p => p.ComponentType.Name == component);
            foreach (var e in World.GetPool<Transform>().Entities.ToArray().Where(e => pool.Has(e.Id))) { var data = pool.GetBoxed(e.Id)!; data.GetType().GetField(field)!.SetValue(data, value); pool.SetBoxed(e, data); }
        }
        set("EnemyBattle", "Pace", 1.5f);   // 本番の速さで、詠唱の長さと比べる
        for (int i = 0; i < 238; i++) yield return 0;

        var audio = _app.Engine.Audio;
        var sounds = World.Pools.FirstOrDefault(p => p.ComponentType.Name == "SpellSound");
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var system = sounds?.ComponentType.Assembly.GetType("GameEngine_console.SpellSoundSystem");
        if (system == null) { check(false, "[battle-sounds] the effects have SpellSound"); yield break; }
        var played = (Dictionary<string, int>)system.GetField("Played", Any)!.GetValue(null)!;
        int stopped() => (int)system.GetField("Stopped", Any)!.GetValue(null)!;
        string list() => string.Join(", ", played.OrderBy(p => p.Key).Select(p => $"{p.Key} {p.Value}"));
        _ = audio.GetBusMeter("Master");
        for (int i = 0; i < 3; i++) yield return 0;
        check(played.Count == 0 && audio.RealVoices == 0, $"[battle-sounds] getting the effects ready makes no sound ({list()} / {audio.RealVoices} voices)");

        // 音の付いた物を見張る : 置いた時から消え始めるまでの秒 (音と合わせる)
        object? of(Entity e, string field) => sounds!.GetBoxed(e.Id) is { } boxed ? boxed.GetType().GetField(field)!.GetValue(boxed) : null;
        bool released(Entity root)
        {
            foreach (var pool in World.Pools) if (pool.ComponentType.Name == "SpellPart" && pool.Has(root.Id)) { var part = pool.GetBoxed(root.Id)!; if ((float)part.GetType().GetField("Life", Inside)!.GetValue(part)! <= 0 && (float)part.GetType().GetField("ReleasedAt", Inside)!.GetValue(part)! >= 0) return true; }
            return Hierarchy.GetChildren(World, root).ToArray().Any(released);
        }
        var watched = new Dictionary<Entity, (string Name, int At)>();
        var lengths = new Dictionary<string, List<float>>();
        int frame = 0, most = 0; float loud = 0;
        void watch()
        {
            frame++;
            foreach (var e in World.GetPool<Transform>().Entities.ToArray())
                if (sounds!.Has(e.Id) && !watched.ContainsKey(e) && of(e, "StopWithEffect") is true && of(e, "Sound") is SoundEvent ev && World.Get<Transform>(e).WorldPosition.Y > -100) watched[e] = (Path.GetFileName(ev.Path!).Split('.')[0], frame);
            foreach (var (e, one) in watched.ToArray())
                if (!World.IsAlive(e) || released(e)) { if (one.At >= 0) { if (!lengths.TryGetValue(one.Name, out var all)) lengths[one.Name] = all = new(); all.Add((frame - one.At) / 60.0f); watched[e] = (one.Name, -1); } if (!World.IsAlive(e)) watched.Remove(e); }
            most = Math.Max(most, audio.RealVoices);
            loud = MathF.Max(loud, audio.GetBusMeter("Master").Peak);
        }

        // ends = (音, 最後の響きが来る秒)。連続技の速さでない時 (1.5 / 2.3)
        foreach (var (key, title, rage, frames, wanted, ends) in new (Keys, string, bool, int, string, (string, float)[])[]
        {
            (Keys.D1, "魔法1", false, 330, "EnemyChant ChantEnd EnemyShot LightHit", []), (Keys.D2, "魔法2", false, 330, "EnemyChant ChantEnd EnemyShot LightHit", []), (Keys.D3, "大魔法1", false, 520, "EnemyChant ChantEnd Explosion", []),
            (Keys.D6, "ガラス1", false, 400, "GlassChant GlassBlast GlassShatter", [("GlassChant", 1.8f)]), (Keys.D9, "ガラス2", false, 300, "GlassShot GlassShatter", []), (Keys.D8, "ビーム1", false, 800, "BeamCharge BeamFire BigExplosion", [("BeamCharge", 2.0f)]), (Keys.D5, "ワープ", false, 120, "WarpOut WarpIn", []),
            (Keys.D4, "大魔法2", true, 600, "Explosion", []), (Keys.O, "魔法3", true, 300, "EnemyShot LightHit", []), (Keys.P, "魔法4", true, 300, "BulletStream LightHit", []), (Keys.I, "ガラス3", true, 240, "GlassShatter", []), (Keys.G, "ガラス1の追撃", true, 480, "GlassChant GlassBlast GlassShatter", [("GlassChant", 1.17f)]),
            (Keys.Y, "ビーム2", true, 900, "BeamCharge BeamFire BigExplosion WarpOut", [("BeamCharge", 2.10f)]), (Keys.U, "必殺技2", true, 1600, "MagicCircle TearSplash RoyalBurst LightWave IceDrop IcePillarDrop DarkFlame", [("MagicCircle", 0)])
        })
        {
            if (!keys.Contains(rage ? 'r' : 'n')) continue;
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 60; f++) yield return 0;
            played.Clear(); lengths.Clear(); watched.Clear(); most = 0; loud = 0;
            Input.SimulateKeyPress(key);
            for (int f = 0; f < frames; f++) { yield return 0; watch(); }
            var lacks = wanted.Split(' ').Where(w => !played.ContainsKey(w)).ToArray();
            var off = ends.Where(e => e.Item2 > 0 && (!lengths.TryGetValue(e.Item1, out var all) || all.Any(v => MathF.Abs(v - e.Item2) > 0.15f))).ToArray();
            var times = string.Join(" ", lengths.Select(l => $"{l.Key} {string.Join("/", l.Value.Select(v => v.ToString("F2")))}"));
            check(lacks.Length == 0 && off.Length == 0 && loud is > 0.05f and < 0.98f && most <= 24, $"[battle-sounds] {title} : its sounds play, and the chant ends when the attack begins ( {list()} | ends {times} | {most} voices at once, peak {loud:F2}{(lacks.Length > 0 ? " | missing " + string.Join(" ", lacks) : "")} )");
        }

        if (keys.Contains('c'))
        {
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 200; f++) yield return 0;
            played.Clear();
            var before = stopped();
            Input.SimulateKeyPress(Keys.D6);
            for (int f = 0; f < 200 && !played.ContainsKey("GlassChant"); f++) yield return 0;
            for (int f = 0; f < 30; f++) yield return 0;
            var voices = audio.RealVoices;
            Input.SimulateKeyPress(Keys.Back);
            for (int f = 0; f < 60; f++) yield return 0;
            check(voices > 0 && audio.RealVoices == 0 && stopped() > before && !played.ContainsKey("GlassBlast"), $"[battle-sounds] stopping an attack stops its chant ({voices} > {audio.RealVoices} voices)");
        }

        if (keys.Contains('p'))
        {
            Input.SimulateKeyPress(Keys.R);
            for (int f = 0; f < 200; f++) yield return 0;
            var bad = new List<string>(); var tried = 0;
            foreach (var file in Directory.GetFiles(_app.Database.FullPath("Assets/Magic"), "*.prefab.json", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                var at = text.IndexOf("GameEngine_console.SpellSound\"");
                if (at < 0) continue;
                var name = System.Text.RegularExpressions.Regex.Match(text[at..], "Battle/(\\w+)\\.soundevent").Groups[1].Value;
                played.Clear();
                var path = Path.GetRelativePath(_app.Database.FullPath(""), file).Replace('\\', '/');
                var put = _app.Engine.Assets.LoadPrefab(path)!.Instantiate(World, new Vector3(0, 1, 0));
                if (World.Pools.FirstOrDefault(p => p.ComponentType.Name == "LightBullet") is { } bullets && bullets.Has(put.Id)) { var b = bullets.GetBoxed(put.Id)!; b.GetType().GetField("Direction", Inside)?.SetValue(b, Vector3.UnitX); bullets.SetBoxed(put, b); }
                for (int f = 0; f < 4; f++) yield return 0;
                tried++;
                if (!played.ContainsKey(name)) bad.Add($"{Path.GetFileName(file).Split('.')[0]} > {name}");
                if (World.IsAlive(put)) Hierarchy.DestroyWithChildren(World, put);
                for (int f = 0; f < 35; f++) yield return 0;   // 続けて鳴らさない秒 (Cooldown) と、消える音を待つ
            }
            check(tried >= 52 && bad.Count == 0, $"[battle-sounds] every effect with a sound plays it when it is placed ({tried} effects{(bad.Count > 0 ? ", silent : " + string.Join(", ", bad) : "")})");
        }

        _app.TogglePlay();
        for (int i = 0; i < 5; i++) yield return 0;
        check(audio.RealVoices == 0, "[battle-sounds] stopping the game stops every sound");
        Time.CaptureDeltaTime = 0;
    }
}
