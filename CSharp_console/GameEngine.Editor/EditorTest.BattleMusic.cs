using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// 戦いの曲 (SampleProject の BattleMusic) の確認。音は本当の時間で進むので、ゲームも本当の時間で動かす (CaptureDeltaTime を使わない)
//   --editor-test --editor-test-section battle-music --project <SampleProject>
//     i = 登場の場面から First   r = 覚醒の場面から Second。必殺技の光で曲がかき消えて、戻ってくる
//     v = 勝ち : 消えてから終わりの部分が入り、敵が消える瞬間に最後の一撃 → もう一度で First
//     o = 2 つの曲が、.meta のループ点でくり返す
//     l = 負け : 消えてから Game Over。もう一度で First
//   環境変数 BATTLE_KEYS="irvlo" : 確かめる物を選ぶ。全体の音量は 0 (EditorTest の始め)
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> battleMusic()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var full = _app.Database.FullPath("Assets/Scenes/battle_stage.scene.json");
        if (!File.Exists(full) || !File.ReadAllText(full).Contains("GameEngine_console.BattleMusic"))
        {
            Console.WriteLine("[Test] (battle-music section skipped : no battle_stage with BattleMusic in this project. Use --project <SampleProject>)");
            yield break;
        }
        const System.Reflection.BindingFlags Inside = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var keys = Environment.GetEnvironmentVariable("BATTLE_KEYS") ?? "irvlo";
        var audio = _app.Engine.Audio;
        foreach (var key in keys)
        {
            _app.CloseToolWindowsForTest();
            _app.OpenScene(full);
            if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
            for (int i = 0; i < 3; i++) yield return 0;
            _app.Selected = Entity.Null;
            IComponentPool pool(string component) => World.Pools.First(p => p.ComponentType.Name == component);
            object? get(Entity e, string component, string field) { var data = pool(component).GetBoxed(e.Id)!; return data.GetType().GetField(field, Inside)!.GetValue(data); }
            void set(Entity e, string component, string field, object value) { var p = pool(component); var data = p.GetBoxed(e.Id)!; data.GetType().GetField(field, Inside)!.SetValue(data, value); p.SetBoxed(e, data); }
            Entity girl = World.Find("Toon Girl"), enemy = World.Find("enemy01"), hud = World.Find("Battle HUD");
            set(hud, "BattleIntro", "Active", key == 'i');
            Time.CaptureDeltaTime = 0;
            _app.TogglePlay();
            for (int i = 0; i < 3; i++) yield return 0;
            (girl, enemy, hud) = (World.Find("Toon Girl"), World.Find("enemy01"), World.Find("Battle HUD"));
            if (key != 'l') set(girl, "BattleHealth", "Active", false);   // 倒れない
            if (key != 'r') set(enemy, "EnemyBattle", "Manual", true);

            var clock = System.Diagnostics.Stopwatch.StartNew();
            float now() => (float)clock.Elapsed.TotalSeconds;
            ref AudioSource deck(string name) => ref World.Get<AudioSource>(World.Find("Music " + name));
            float level(string name) => deck(name).IsPlaying ? deck(name).Volume : 0;
            float full_ = (float)get(hud, "BattleMusic", "Volume")!;
            var peak = 0.0f;
            void hear() => peak = MathF.Max(peak, audio.GetBusMeter("Master").Peak);
            _ = audio.GetBusMeter("Master"); _ = audio.GetBusMeter("Music");
            float music = 0;

            if (key == 'i')
            {
                while (now() < 3) { yield return 0; music = MathF.Max(music, audio.GetBusMeter("Music").Peak); }
                var scene = (bool)get(hud, "BattleIntro", "Running")!;
                check(scene && MathF.Abs(level("First") - full_) < 0.01f && level("Second") == 0 && music > 0.05f && MathF.Abs(deck("First").Time - now()) < 0.8f, $"[battle-music] the first music starts with the arrival scene ({deck("First").Time:F2} s of the music after {now():F2} s, peak {music:F2})");
            }
            if (key == 'r')
            {
                while (now() < 1.5f) yield return 0;
                set(enemy, "BattleHealth", "Left", (float)get(enemy, "BattleHealth", "Max")! * 0.49f);
                while (now() < 25 && !(bool)get(enemy, "EnemyRage", "Running")!) yield return 0;
                var began = now();
                while (now() < began + 1.2f) yield return 0;
                check(level("First") == 0 && MathF.Abs(level("Second") - full_) < 0.01f && MathF.Abs(deck("Second").Time - 1.2f) < 0.3f, $"[battle-music] the second music starts with the awakening scene, and the first is gone ({deck("Second").Time:F2} s of the music after {now() - began:F2} s)");
                string phase() => get(enemy, "EnemyUltimate", "Phase")!.ToString()!;
                while (now() < began + 45 && phase() != "Radiance") { yield return 0; hear(); }
                var (burst, at) = (now(), deck("Second").Time);
                while (now() < burst + 0.25f) { yield return 0; hear(); }
                var gone = deck("Second").Volume;
                float sound = 0;
                while (now() < burst + 2.0f) { yield return 0; hear(); music = MathF.Max(music, audio.GetBusMeter("Music").Peak); sound = MathF.Max(sound, audio.GetBusMeter("Master").Rms); }
                var quiet = deck("Second").Volume;
                while (now() < burst + 6.5f) { yield return 0; hear(); }
                check(gone < 0.01f && quiet < 0.01f && music < 0.02f && sound > 0.08f && MathF.Abs(level("Second") - full_) < 0.01f && MathF.Abs(deck("Second").Time - at - 6.5f) < 0.4f && peak < 1, $"[battle-music] the burst of the ultimate drowns the music, which then comes back ({at:F2} s of the music at the burst, music {gone:F2} / {quiet:F2} > {level("Second"):F2}, loudness {sound:F2}, peak {peak:F2})");
            }
            if (key == 'v')
            {
                while (now() < 2) yield return 0;
                set(enemy, "BattleHealth", "Left", 0.0f);
                while (get(hud, "BattleHud", "Result")!.ToString() != "Won") yield return 0;
                var won = now();
                while (now() < won + 1.15f) yield return 0;
                var before = level("First");
                float start = -1, heard = 0;
                while (now() < won + 15 && !(bool)get(hud, "BattleHud", "Gone")!) { yield return 0; hear(); if (start < 0 && deck("Finale").IsPlaying) start = now() - won; if (now() < won + 3) heard = level("Finale"); }
                var (fell, hit, goal) = (now() - won, deck("Finale").Time, (float)get(hud, "BattleMusic", "FinaleHit")!);
                for (int i = 0; i < 2; i++) yield return 0;
                while (now() < won + fell + 2) { yield return 0; hear(); }
                check(before == 0 && start is > 0.3f and < 1.4f && MathF.Abs(heard - full_) < 0.01f && MathF.Abs(hit - goal) < 0.12f && peak < 1, $"[battle-music] victory : the music fades out, its ending fades in ({start:F2} s) and the last hit comes when the enemy vanishes ({fell:F2} s after the last blow, {hit:F2} of {goal:F2} s, peak {peak:F2})");
                while (now() < won + 25 && deck("Finale").IsPlaying) yield return 0;
                check(!deck("Finale").IsPlaying && level("First") == 0 && level("Second") == 0, $"[battle-music] victory : the music ends by itself ({now() - won:F1} s)");
            }
            if (key == 'l')
            {
                while (now() < 2) yield return 0;
                set(girl, "BattleHealth", "Left", 0.0f);
                while (get(hud, "BattleHud", "Result")!.ToString() != "Lost") yield return 0;
                var lost = now();
                while (now() < lost + 0.8f) yield return 0;
                var half = level("First");
                while (now() < lost + 2.5f) { yield return 0; music = MathF.Max(music, audio.GetBusMeter("Music").Peak); }
                check(half > 0.01f && half < full_ * 0.6f && level("First") == 0 && deck("Game Over").IsPlaying && !deck("Game Over").Loop, $"[battle-music] defeat : the battle music fades out, and Game Over plays ({half:F2} on the way, {deck("Game Over").Time:F2} s)");
                while (now() < lost + 4.5f) yield return 0;
            }
            if (key == 'o')
            {
                foreach (var name in new[] { "First", "Second" })
                {
                    if (name == "Second") set(enemy, "EnemyRage", "On", true);
                    var begin = now();
                    while (now() < begin + 1.5f) yield return 0;
                    var clip = _app.Database.FullPath(deck(name).Clip.Path!);
                    var loop = SoundImportSettings.ForFile(clip);
                    var from = (float)loop.LoopEnd - 1.5f;
                    deck(name).Time = from;
                    var jump = now();
                    float last = 0, gap = 1;
                    while (now() < jump + 1.0f) yield return 0;
                    last = deck(name).Time;
                    while (now() < jump + 3.5f) { yield return 0; if (now() > jump + 1.2f) gap = MathF.Min(gap, audio.GetBusMeter("Music").Rms); }
                    var time = deck(name).Time;
                    check(loop.LoopEnd > 0 && loop.LoopEnd < deck(name).Clip.Length && last > from && MathF.Abs(time - (float)loop.LoopStart - 2) < 0.4f && deck(name).IsPlaying && gap > 0.005f, $"[battle-music] {name} repeats at its loop points without a gap ({last:F2} > {time:F2} s, {loop.LoopStart:F2} - {loop.LoopEnd:F2} of {deck(name).Clip.Length:F1} s, never quieter than {gap:F3})");
                }
            }
            if (key is 'v' or 'l')
            {
                Input.SimulateKeyPress(Keys.Enter);
                var again = now();
                while (now() < again + 1.5f) yield return 0;
                check(level("Finale") == 0 && level("Game Over") == 0 && level("Second") == 0 && MathF.Abs(level("First") - full_) < 0.01f && deck("First").Time < 1.6f, $"[battle-music] once more : the first music from its beginning ({deck("First").Time:F2} s)");
            }
            _app.TogglePlay();
            for (int i = 0; i < 5; i++) yield return 0;
            check(audio.RealVoices == 0, "[battle-music] stopping the game stops the music");
        }
    }
}
