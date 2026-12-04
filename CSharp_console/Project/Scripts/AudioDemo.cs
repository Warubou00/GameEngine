using System.Numerics;
using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// 音 (v5.0) の見本 (シーン : Assets/Scenes/audio_demo.scene.json。エディターの Assets > Create Audio Samples で作る)
//   Director (この AudioDemo) が、聞く人 (Main Camera。AudioListener) を連れて見本の中を歩く (自動の見学。32 秒で 1 周)
//     0 s  昼の BGM (Audio.PlayMusic)。歩くと足音 (Footsteps.soundevent.json : Random、続けて同じ音にしない、音量とピッチの揺らぎ)
//     6 s  噴水のそば (AudioSource の 3D の環境音。近づくと大きく、右 / 左に聞こえる)
//     10 s 夜の BGM へ 3 秒でクロスフェード
//     14 s 洞窟の中 (AudioReverbZone の Cave。足音と水の滴る音 (Drips) が響く)
//     16 s 無線の声 (Voice のバス。ミキサーのダッキングで BGM が下がる)
//     24 s 昼の BGM へ戻す
//     28.5 s 一時停止のメニュー (スナップショット "Paused" : BGM をこもらせて小さく。PauseAll で UI と Music 以外を止める)、30.5 s で戻す
//   ミキサーは Audio.UseMixer でこの再生の間だけ AudioDemo.mixer.json を使う (プロジェクトの設定は変えない)
//   キー : W A S D / 矢印 歩く (自動の見学を止める) / T 自動の見学に戻す / M BGM の昼 ⇔ 夜 / V 声 / P か Esc 一時停止のメニュー
// ==========================================================================
public struct AudioDemo : IComponent
{
    [Tooltip("Used only while this scene plays (Audio.UseMixer)")]
    public AudioMixer? Mixer;
    public SoundEvent? Footsteps;
    public SoundEvent? Drips;
    public SoundEvent? VoiceLine;
    public SoundEvent? Click;
    public Sound MusicDay;
    public Sound MusicNight;
    [Tooltip("Walk around by itself (any move key turns it off, T turns it on)")]
    public bool AutoTour = true;
    [Tooltip("Seconds between footsteps while walking")]
    public float StepInterval = 0.5f;
    [Tooltip("Walking speed with the keys (m/s)")]
    public float WalkSpeed = 4;

    // 確認用 (Inspector / テスト)
    public int Steps;
    public int DripsPlayed;
    public int MusicSwitches;
    public int VoicesPlayed;
    public int PauseToggles;
    public bool Night;
    public bool MenuOpen;
    [HideInInspector] public float TourTime;
    [HideInInspector] public float StepTimer;
    [HideInInspector] public float DripTimer;
    [HideInInspector] public uint Seed;
    [HideInInspector] public Vector3 LastPosition;

    public AudioDemo()
    {
    }
}

[GameSystem]
public sealed class AudioDemoSystem : Behaviour<AudioDemo>
{
    public const float TourLength = 32;
    // 見学の道 (時間 → 位置)。洞窟の中では少し止まる
    private static readonly (float Time, Vector3 Position)[] s_path =
    {
        (0,  new Vector3(0, 1.6f, -10)),
        (6,  new Vector3(2.5f, 1.6f, -4)),
        (11, new Vector3(12, 1.6f, 2)),
        (14, new Vector3(14, 1.6f, 9)),
        (20, new Vector3(14, 1.6f, 10)),
        (24, new Vector3(7, 1.6f, -1)),
        (28, new Vector3(0, 1.6f, -10)),
        (32, new Vector3(0, 1.6f, -10)),
    };
    private static readonly Vector3 CaveCenter = new(14, 1.0f, 10);

    protected override void Start(ref AudioDemo demo)
    {
        if (demo.Mixer != null) Audio.UseMixer(demo.Mixer);
        demo.Seed = 12345;
        demo.DripTimer = 0.5f;
        setMusic(ref demo, false, 0);
        var walker = Find("Main Camera");
        if (walker) demo.LastPosition = walker.Transform.Position;
        Console.WriteLine("[AudioDemo] ready (WASD : walk / T : tour / M : music / V : voice / P : pause menu)");
    }

    protected override void Update(ref AudioDemo demo)
    {
        var dt = Time.DeltaTime;
        // ---------- キー ----------
        if (Input.GetKeyDown(Keys.P) || Input.GetKeyDown(Keys.Escape)) setMenu(ref demo, !demo.MenuOpen);
        if (demo.MenuOpen) return;   // メニューの間は歩かない (音も UI と Music 以外は止まっている)
        if (Input.GetKeyDown(Keys.M)) setMusic(ref demo, !demo.Night, 2);
        if (Input.GetKeyDown(Keys.V)) voice(ref demo);
        if (Input.GetKeyDown(Keys.T)) { demo.AutoTour = true; demo.TourTime = 0; }

        var walker = Find("Main Camera");
        if (!walker) return;
        ref var t = ref walker.Transform;
        var move = Vector3.Zero;
        if (Input.GetKey(Keys.W) || Input.GetKey(Keys.Up)) move.Z += 1;
        if (Input.GetKey(Keys.S) || Input.GetKey(Keys.Down)) move.Z -= 1;
        if (Input.GetKey(Keys.D) || Input.GetKey(Keys.Right)) move.X += 1;
        if (Input.GetKey(Keys.A) || Input.GetKey(Keys.Left)) move.X -= 1;
        if (move != Vector3.Zero) demo.AutoTour = false;

        if (demo.AutoTour) tour(ref demo, ref t, dt);
        else if (move != Vector3.Zero)
        {
            var position = t.Position + Vector3.Normalize(move) * demo.WalkSpeed * dt;
            place(ref t, position, position + Vector3.Normalize(move));
        }

        // ---------- 足音 : 歩いている間、StepInterval ごとに足もとで ----------
        var moved = Vector3.Distance(t.Position, demo.LastPosition);
        demo.LastPosition = t.Position;
        if (dt > 0 && moved / dt > 0.5f)
        {
            demo.StepTimer -= dt;
            if (demo.StepTimer <= 0)
            {
                demo.StepTimer += demo.StepInterval;
                if (demo.Footsteps != null && Audio.PlayOneShot(demo.Footsteps, t.Position - new Vector3(0, 1.5f, 0)) != 0) demo.Steps++;
            }
        }
        else demo.StepTimer = 0.1f;

        // ---------- 洞窟の水の滴る音 : 0.6〜1.6 秒ごとに、洞窟の中のどこか (3D) ----------
        demo.DripTimer -= dt;
        if (demo.DripTimer <= 0)
        {
            demo.DripTimer = 0.6f + next(ref demo.Seed) * 1.0f;
            var at = CaveCenter + new Vector3((next(ref demo.Seed) - 0.5f) * 5, 1.5f + next(ref demo.Seed) * 1.5f, (next(ref demo.Seed) - 0.5f) * 6);
            if (demo.Drips != null && Audio.PlayOneShot(demo.Drips, at) != 0) demo.DripsPlayed++;
        }
    }

    // 自動の見学 : 道をたどり、決まった時間に BGM / 声 / メニュー
    private void tour(ref AudioDemo demo, ref Transform t, float dt)
    {
        var before = demo.TourTime;
        demo.TourTime += dt;
        var now = demo.TourTime;
        bool passed(float at) => before < at && now >= at;
        if (passed(10)) setMusic(ref demo, true, 3);
        if (passed(16)) voice(ref demo);
        if (passed(24)) setMusic(ref demo, false, 3);
        if (passed(28.5f)) setMenu(ref demo, true);
        if (demo.TourTime >= TourLength) { demo.TourTime -= TourLength; Console.WriteLine("[AudioDemo] tour loop"); }

        var (position, look) = pathAt(demo.TourTime);
        place(ref t, position, look);
    }

    // 位置と向きだけ変える (大きさ / 親はそのまま)
    private static void place(ref Transform t, Vector3 position, Vector3 target)
    {
        var looking = Transform.LookingAt(position, target);
        t.Position = looking.Position;
        t.Rotation = looking.Rotation;
        t.MarkDirty();
    }

    private static (Vector3 Position, Vector3 Look) pathAt(float time)
    {
        for (int i = 0; i < s_path.Length - 1; i++)
        {
            var (t0, p0) = s_path[i];
            var (t1, p1) = s_path[i + 1];
            if (time > t1) continue;
            var k = Math.Clamp((time - t0) / MathF.Max(t1 - t0, 1e-3f), 0, 1);
            k = k * k * (3 - 2 * k);
            var p = Vector3.Lerp(p0, p1, k);
            // 向き : 進む方へ。止まっている所 (洞窟の中) は奥を、最後はスタートで噴水を見る
            var dir = p1 - p0;
            if (dir.LengthSquared() < 4) dir = time < 22 ? new Vector3(MathF.Sin(time), 0, 1) : new Vector3(0, 0, 1);
            dir.Y = -0.15f * dir.Length();
            return (p, p + Vector3.Normalize(dir));
        }
        return (s_path[^1].Position, s_path[^1].Position + Vector3.UnitZ);
    }

    // 一時停止のメニュー (いつもは自動の見学が 30.5 s で閉じる)
    protected override void LateUpdate(ref AudioDemo demo)
    {
        if (!demo.MenuOpen || !demo.AutoTour) return;
        demo.TourTime += Time.DeltaTime;
        if (demo.TourTime >= 30.5f) setMenu(ref demo, false);
    }

    private static void setMenu(ref AudioDemo demo, bool open)
    {
        if (demo.MenuOpen == open) return;
        demo.MenuOpen = open;
        demo.PauseToggles++;
        if (open)
        {
            Audio.TransitionTo("Paused", 0.3f);   // BGM をこもらせて小さく
            Audio.PauseAll("UI", "Music");        // 足音 / 噴水 / 声は位置を残して止める
        }
        else
        {
            Audio.TransitionTo(null, 0.3f);       // ミキサーの値へ戻す
            Audio.ResumeAll();
        }
        if (demo.Click != null) Audio.PlayOneShot(demo.Click);
        Console.WriteLine($"[AudioDemo] pause menu {(open ? "on" : "off")}");
    }

    private static void setMusic(ref AudioDemo demo, bool night, float crossFade)
    {
        var sound = night ? demo.MusicNight : demo.MusicDay;
        if (!sound.IsValid) return;
        Audio.PlayMusic(sound, crossFade);
        demo.Night = night;
        demo.MusicSwitches++;
        Console.WriteLine($"[AudioDemo] music {(night ? "night" : "day")}");
    }

    private static void voice(ref AudioDemo demo)
    {
        if (demo.VoiceLine == null || Audio.PlayOneShot(demo.VoiceLine) == 0) return;
        demo.VoicesPlayed++;
        Console.WriteLine("[AudioDemo] voice (the music ducks)");
    }

    // 決まった並びの乱数 (0〜1)
    private static float next(ref uint seed)
    {
        seed = seed * 1664525u + 1013904223u;
        return (seed >> 8) / 16777216.0f;
    }
}
