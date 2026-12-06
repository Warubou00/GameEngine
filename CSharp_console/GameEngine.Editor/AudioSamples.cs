using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace GameEngine.Editor;

// ==========================================================================
// 音の見本 (v5.0。Assets > Create Audio Samples)。音はすべてコードで作る (外部の素材 / C:\Windows\Media の音は使わない)
//   Assets/Samples/Audio :
//     Step_1..4.wav (足音) → Footsteps.soundevent.json (Random、AvoidRepeat 1、音量 / ピッチの揺らぎ、MaxInstances 4)
//     Drip.wav → Drips.soundevent.json (ピッチの揺らぎを大きく)
//     Fountain.wav (12 秒のループ。噴水の 3D の環境音。10 秒より長いので Stream、書き出すと ADPCM)
//     Music_Day.wav / Music_Night.wav (16 秒のループ、ステレオ。BGM。書き出すと ADPCM)
//     Voice.wav (無線の声のような音) → VoiceLine.soundevent.json (Output = Voice)
//     Click.wav → Click.soundevent.json (Output = UI)
//     AudioDemo.mixer.json : 既定のバス + Music に LowPass (普段は 20 kHz) + ダッキング (Voice → Music -10 dB) + スナップショット "Paused"
//   Assets/Scenes/audio_demo.scene.json : 地面 / 太陽 / 噴水 (AudioSource : Fountain、3D、ループ) / 洞窟 (壁 + AudioReverbZone : Cave) /
//     Main Camera (AudioListener) / Director (AudioDemo : 自動の見学)
//   Scripts/AudioDemo.cs (正本は Project/Scripts。エディターに埋め込んで写す)
// ==========================================================================
internal static class AudioSamples
{
    public const string Folder = "Assets/Samples/Audio";
    public const string ScenePath = "Assets/Scenes/audio_demo.scene.json";
    public const string FootstepsPath = Folder + "/Footsteps.soundevent.json";
    public const string DripsPath = Folder + "/Drips.soundevent.json";
    public const string VoicePath = Folder + "/VoiceLine.soundevent.json";
    public const string ClickPath = Folder + "/Click.soundevent.json";
    public const string FountainPath = Folder + "/Fountain.wav";
    public const string MusicDayPath = Folder + "/Music_Day.wav";
    public const string MusicNightPath = Folder + "/Music_Night.wav";
    public const string MixerPath = Folder + "/AudioDemo.mixer.json";
    public const string Script = "Scripts/AudioDemo.cs";   // プロジェクトのフォルダから
    public const string DemoType = "GameEngine_console.AudioDemo";

    /// <summary>見本を書く (ある物も書き直す。スクリプトは同じ中身なら書かない)。戻り値 = 書いたファイルのパス</summary>
    public static List<string> Write(AssetDatabase database, AssetManager assets)
    {
        var written = new List<string>();
        Directory.CreateDirectory(database.FullPath(Folder));
        void bytes(string assetPath, byte[] data)
        {
            assets.NoteOwnWrite(database.FullPath(assetPath));
            File.WriteAllBytes(database.FullPath(assetPath), data);
            written.Add(assetPath);
        }
        void text(string assetPath, string content)
        {
            assets.NoteOwnWrite(database.FullPath(assetPath));
            File.WriteAllText(database.FullPath(assetPath), content, new UTF8Encoding(false));
            written.Add(assetPath);
        }

        // ---------- 音 ----------
        var steps = new List<string>();
        for (int i = 0; i < 4; i++)
        {
            var path = $"{Folder}/Step_{i + 1}.wav";
            bytes(path, SampleSounds.Wav(SampleSounds.Footstep(i), 1, SampleSounds.Rate));
            steps.Add(path);
        }
        var dripPath = $"{Folder}/Drip.wav";
        bytes(dripPath, SampleSounds.Wav(SampleSounds.Drip(), 1, SampleSounds.Rate));
        bytes(FountainPath, SampleSounds.Wav(SampleSounds.Fountain(12), 1, SampleSounds.LowRate));
        bytes(MusicDayPath, SampleSounds.Wav(SampleSounds.Music(night: false), 2, SampleSounds.LowRate));
        bytes(MusicNightPath, SampleSounds.Wav(SampleSounds.Music(night: true), 2, SampleSounds.LowRate));
        var voiceSound = $"{Folder}/Voice.wav";
        bytes(voiceSound, SampleSounds.Wav(SampleSounds.Voice(), 1, SampleSounds.LowRate));
        var clickSound = $"{Folder}/Click.wav";
        bytes(clickSound, SampleSounds.Wav(SampleSounds.Click(), 1, SampleSounds.Rate));

        // ---------- 音のイベント ----------
        var footsteps = new SoundEvent
        {
            Mode = SoundEventMode.Random, AvoidRepeat = 1, VolumeMin = 0.7f, VolumeMax = 1.0f, PitchMin = 0.9f, PitchMax = 1.1f,
            MaxInstances = 4, Steal = SoundEventSteal.Oldest, MinDistance = 1, MaxDistance = 20,
        };
        foreach (var s in steps) footsteps.Entries.Add(new SoundEventEntry { Sound = s });
        text(FootstepsPath, footsteps.ToJson());
        var drips = new SoundEvent { Mode = SoundEventMode.Single, VolumeMin = 0.4f, VolumeMax = 0.9f, PitchMin = 0.75f, PitchMax = 1.35f, MaxInstances = 6, MinDistance = 1, MaxDistance = 18 };
        drips.Entries.Add(new SoundEventEntry { Sound = dripPath });
        text(DripsPath, drips.ToJson());
        var voice = new SoundEvent { Mode = SoundEventMode.Single, Output = "Voice", MaxInstances = 1, Steal = SoundEventSteal.Oldest };
        voice.Entries.Add(new SoundEventEntry { Sound = voiceSound });
        text(VoicePath, voice.ToJson());
        var click = new SoundEvent { Mode = SoundEventMode.Single, Output = "UI" };
        click.Entries.Add(new SoundEventEntry { Sound = clickSound, Volume = 0.6f });
        text(ClickPath, click.ToJson());

        // ---------- ミキサー ----------
        var mixer = AudioMixer.CreateDefault();
        var music = mixer.Find("Music")!;
        var lowPass = AudioEffect.Create(AudioEffectType.LowPass);
        lowPass.Params[0] = 20000;   // 普段は効かない (スナップショット "Paused" で 700 Hz)
        music.Effects.Add(lowPass);
        mixer.Ducking.Add(new AudioDucking { Trigger = "Voice", Target = "Music", AmountDb = -10, ThresholdDb = -45, Attack = 0.08f, Release = 0.6f });
        music.VolumeDb = -9;
        lowPass.Params[0] = 700;
        var sfx = mixer.Find("SFX")!;
        sfx.VolumeDb = -6;
        mixer.Snapshots.Add(AudioSnapshot.Capture(mixer, "Paused"));
        music.VolumeDb = 0;
        lowPass.Params[0] = 20000;
        sfx.VolumeDb = 0;
        text(MixerPath, mixer.ToJson());

        // ---------- シーン (作業用の World で作り、JSON にする) ----------
        var world = new World();
        var cube = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cube));
        var cylinder = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cylinder));
        var plane = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Plane));
        var sphere = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Sphere));
        var entities = new List<Entity>();
        Entity make(string name, Transform transform)
        {
            var e = world.CreateEntity(name);
            world.Add(e, transform);
            entities.Add(e);
            return e;
        }
        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0, 1.6f, -10), new Vector3(0, 1.2f, 0)));
        world.Add(camera, new Camera { FieldOfView = 60 });
        world.Add(camera, new AudioListener());
        var sun = make("Sun", Transform.LookingAt(new Vector3(-4, 9, -5), Vector3.Zero));
        world.Add(sun, new DirectionalLight { Color = new Vector3(1f, 0.96f, 0.9f), Intensity = 1.1f });
        var ground = make("Ground", new Transform(new Vector3(4, 0, 2)) { Scale = new Vector3(40, 1, 40) });
        world.Add(ground, new MeshRenderer(plane));

        // 噴水 : 3D の環境音 (ループ)
        var fountain = make("Fountain", new Transform(new Vector3(0, 0.3f, -2)) { Scale = new Vector3(2.4f, 0.6f, 2.4f) });
        world.Add(fountain, new MeshRenderer(cylinder));
        var water = make("Fountain Water", new Transform(new Vector3(0, 1.1f, -2)) { Scale = new Vector3(0.5f, 1.4f, 0.5f) });
        world.Add(water, new MeshRenderer(sphere));
        world.Add(water, new AudioSource(assets.LoadSound(FountainPath))
        {
            Loop = true, PlayOnStart = true, Spatial = true, Volume = 0.9f, MinDistance = 1.5f, MaxDistance = 25, Rolloff = AudioRolloff.Inverse, ReverbSend = 0.3f,
        });

        // 洞窟 : 壁と天井 + リバーブのゾーン
        void wall(string name, Vector3 position, Vector3 size)
        {
            var w = make(name, new Transform(position) { Scale = size });
            world.Add(w, new MeshRenderer(cube));
        }
        wall("Cave Wall L", new Vector3(10.5f, 2, 10), new Vector3(1, 4, 9));
        wall("Cave Wall R", new Vector3(17.5f, 2, 10), new Vector3(1, 4, 9));
        wall("Cave Wall Back", new Vector3(14, 2, 14.5f), new Vector3(8, 4, 1));
        wall("Cave Roof", new Vector3(14, 4.25f, 10), new Vector3(8, 0.5f, 10));
        var zone = make("Cave Reverb", new Transform(new Vector3(14, 2, 10)));
        world.Add(zone, new AudioReverbZone { Shape = ReverbZoneShape.Box, Size = new Vector3(6, 4, 8), BlendDistance = 1.5f, Preset = ReverbPreset.Cave, Strength = 1 });

        var director = make("Director", new Transform(Vector3.Zero));
        // シーン (Director に AudioDemo を足す : ゲームの型なので JSON に書く。アセットは Id とパス (シーンの他の欄と同じ形))
        database.Refresh();
        JsonObject asset(string path)
        {
            var o = new JsonObject();
            if (database.Find(path) is { } entry && entry.Guid != Guid.Empty) o["guid"] = entry.Guid.ToString();
            o["path"] = path;
            return o;
        }
        var scene = JsonNode.Parse(SceneSerializer.Save(world, entities))!;
        foreach (var e in scene["entities"]!.AsArray())
            if (e?["name"]?.GetValue<string>() == "Director")
                e["components"]!.AsArray().Add(new JsonObject
                {
                    ["type"] = DemoType, ["Mixer"] = asset(MixerPath), ["Footsteps"] = asset(FootstepsPath), ["Drips"] = asset(DripsPath), ["VoiceLine"] = asset(VoicePath),
                    ["Click"] = asset(ClickPath), ["MusicDay"] = asset(MusicDayPath), ["MusicNight"] = asset(MusicNightPath), ["AutoTour"] = true, ["StepInterval"] = 0.5f, ["WalkSpeed"] = 4.0f,
                });
        text(ScenePath, scene.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        _ = director;

        // スクリプト : プロジェクトの Scripts へ (同じ中身なら書かない : 書くとスクリプトのビルドが走るので)
        var scriptFile = Path.Combine(database.ProjectRoot, Script);
        var scriptText = ScriptText;
        if (Directory.Exists(Path.GetDirectoryName(scriptFile)) && scriptText.Length > 0 && (!File.Exists(scriptFile) || File.ReadAllText(scriptFile) != scriptText))
        {
            File.WriteAllText(scriptFile, scriptText, new UTF8Encoding(false));
            written.Add(Script);
        }
        // 読み込み済みの物は中身を差し替える
        foreach (var path in written.Where(p => p.EndsWith(".wav"))) assets.ReloadSound(path);
        foreach (var path in new[] { FootstepsPath, DripsPath, VoicePath, ClickPath }) assets.ReloadSoundEvent(path);
        assets.ReloadAudioMixer(MixerPath);
        database.Refresh();
        return written;
    }

    /// <summary>見本のスクリプトの中身 (エディターに埋め込んだ Project/Scripts/AudioDemo.cs)</summary>
    public static string ScriptText
    {
        get
        {
            using var stream = typeof(AudioSamples).Assembly.GetManifestResourceStream("Samples/AudioDemo.cs");
            if (stream == null) return "";
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}

// ==========================================================================
// 見本の音を作る (決まった乱数。何度作っても同じバイト列)
// ==========================================================================
internal static class SampleSounds
{
    public const int Rate = 44100;      // 短い効果音
    public const int LowRate = 22050;   // 長い音 (BGM / 環境音 / 声。リポジトリとパッケージを小さく)

    /// <summary>16 bit PCM の WAV (samples は -1〜1。ステレオは L R L R …)</summary>
    public static byte[] Wav(float[] samples, int channels, int rate)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
            w.Write("data"u8); w.Write(samples.Length * 2);
            foreach (var v in samples) w.Write((short)Math.Clamp(MathF.Round(v * 32000), short.MinValue, short.MaxValue));
        }
        return stream.ToArray();
    }

    private sealed class Noise(uint seed)
    {
        private uint _s = seed;
        public float Next() { _s = _s * 1664525u + 1013904223u; return (_s >> 8) / 8388608.0f - 1.0f; }
    }

    // 1 次のローパス
    private struct OnePole(float cutoff, int rate)
    {
        private readonly float _a = 1 - MathF.Exp(-MathF.Tau * cutoff / rate);
        private float _y;
        public float Process(float x) => _y += _a * (x - _y);
    }

    // 2 次の共振 (帯域)。声の形 (フォルマント) に使う
    private struct Resonator
    {
        private float _y1, _y2;
        public float Process(float x, float frequency, float bandwidth, int rate)
        {
            var r = MathF.Exp(-MathF.PI * bandwidth / rate);
            var a1 = -2 * r * MathF.Cos(MathF.Tau * frequency / rate);
            var a2 = r * r;
            var y = (1 - r) * x - a1 * _y1 - a2 * _y2;
            _y2 = _y1;
            _y1 = y;
            return y;
        }
    }

    private static void normalize(float[] s, float peak)
    {
        var max = 0.0f;
        foreach (var v in s) max = MathF.Max(max, MathF.Abs(v));
        if (max <= 1e-6f) return;
        var k = peak / max;
        for (int i = 0; i < s.Length; i++) s[i] *= k;
    }

    /// <summary>足音 (0.2 秒。土を踏む音 : 低い「ドッ」と砂のこすれ)。variant ごとに少し違う</summary>
    public static float[] Footstep(int variant)
    {
        var n = (int)(Rate * 0.2f);
        var s = new float[n];
        var noise = new Noise(1000u + (uint)variant * 77u);
        var lp = new OnePole(900 + variant * 260, Rate);
        var thumpHz = 70 + variant * 9;
        for (int i = 0; i < n; i++)
        {
            var t = i / (float)Rate;
            var attack = MathF.Min(1, t * 400);
            var grit = lp.Process(noise.Next()) * MathF.Exp(-t * (28 + variant * 4)) * attack;
            var thump = MathF.Sin(MathF.Tau * thumpHz * t * (1 - t * 1.5f)) * MathF.Exp(-t * 40) * attack;
            var scuff = t > 0.035f + variant * 0.006f ? lp.Process(noise.Next()) * 0.35f * MathF.Exp(-(t - 0.035f) * 45) : 0;
            s[i] = grit * 1.2f + thump * 0.9f + scuff;
        }
        normalize(s, 0.85f);
        return s;
    }

    /// <summary>v5.7 : 花火の破裂 (1.4 秒。低い「ドン」+ 広がる音 + 後のパチパチ)</summary>
    public static float[] Boom()
    {
        var n = (int)(Rate * 1.4f);
        var s = new float[n];
        var noise = new Noise(5757);
        var crackle = new Noise(9191);
        var lp = new OnePole(500, Rate);
        var hp = new OnePole(2500, Rate);
        for (int i = 0; i < n; i++)
        {
            var t = i / (float)Rate;
            var attack = MathF.Min(1, t * 800);
            var thump = MathF.Sin(MathF.Tau * 52 * t * (1 - t * 0.6f)) * MathF.Exp(-t * 7) * attack;
            var body = lp.Process(noise.Next()) * MathF.Exp(-t * 4.5f) * attack;
            var x = noise.Next();
            var crack = t > 0.3f && crackle.Next() > 0.9985f ? 1.0f : 0.0f;
            var sparkle = (x - hp.Process(x)) * crack * MathF.Exp(-(t - 0.3f) * 2.5f);
            s[i] = thump * 1.1f + body * 1.6f + sparkle * 0.8f;
        }
        normalize(s, 0.9f);
        return s;
    }

    /// <summary>水の滴る音 (0.5 秒。上がる短いさえずり + 小さな「ピチャ」)</summary>
    public static float[] Drip()
    {
        var n = (int)(Rate * 0.5f);
        var s = new float[n];
        var noise = new Noise(4242);
        var phase = 0.0f;
        for (int i = 0; i < n; i++)
        {
            var t = i / (float)Rate;
            var f = 700 + 1300 * MathF.Min(1, t / 0.03f);
            phase += MathF.Tau * f / Rate;
            var tone = MathF.Sin(phase) * MathF.Exp(-t * 26) * MathF.Min(1, t * 2000);
            var splash = t < 0.02f ? noise.Next() * (1 - t / 0.02f) * 0.3f : 0;
            s[i] = tone + splash;
        }
        normalize(s, 0.8f);
        return s;
    }

    /// <summary>噴水 (seconds 秒の切れ目の無いループ : ざわざわした水 + 泡のはじける音)</summary>
    public static float[] Fountain(float seconds)
    {
        var n = (int)(LowRate * seconds);
        var fade = LowRate / 2;   // 最後の 0.5 秒を頭に重ねてつなぐ
        var raw = new float[n + fade];
        var noise = new Noise(777);
        var lpA = new OnePole(2400, LowRate);
        var lpB = new OnePole(300, LowRate);
        var bubbles = new Noise(31337);
        var bubbleLeft = 0;
        float bubbleFreq = 0, bubblePhase = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            var x = noise.Next();
            var band = lpA.Process(x) - lpB.Process(x);   // 300〜2400 Hz の帯
            var wobble = 0.75f + 0.25f * MathF.Sin(i * 0.00031f) * MathF.Sin(i * 0.00017f + 1);
            var v = band * wobble * 1.6f;
            if (bubbleLeft <= 0 && bubbles.Next() > 0.9992f) { bubbleLeft = LowRate / 25; bubbleFreq = 500 + (bubbles.Next() + 1) * 600; }
            if (bubbleLeft > 0)
            {
                var k = 1 - bubbleLeft / (LowRate / 25.0f);
                bubblePhase += MathF.Tau * bubbleFreq * (1 + k * 0.8f) / LowRate;
                v += MathF.Sin(bubblePhase) * MathF.Exp(-k * 5) * 0.25f;
                bubbleLeft--;
            }
            raw[i] = v;
        }
        var s = new float[n];
        for (int i = 0; i < n; i++)
        {
            s[i] = raw[i];
            if (i < fade)
            {
                var k = i / (float)fade;
                s[i] = raw[i] * k + raw[n + i] * (1 - k);
            }
        }
        normalize(s, 0.7f);
        return s;
    }

    /// <summary>BGM (16 秒のループ、ステレオ)。昼 = ハ長調 C-G-Am-F の明るい分散和音、夜 = イ短調 Am-F-C-G の低いベルとパッド</summary>
    public static float[] Music(bool night)
    {
        const float Seconds = 16;
        var n = (int)(LowRate * Seconds);
        var s = new float[n * 2];
        // 和音 (MIDI の番号)。4 秒ずつ
        int[][] chords = night
            ? new[] { new[] { 57, 60, 64 }, new[] { 53, 57, 60 }, new[] { 48, 52, 55 }, new[] { 55, 59, 62 } }
            : new[] { new[] { 60, 64, 67 }, new[] { 55, 59, 62 }, new[] { 57, 60, 64 }, new[] { 53, 57, 60 } };
        static float hz(float midi) => 440 * MathF.Pow(2, (midi - 69) / 12);
        var beat = night ? 0.5f : 0.25f;   // 分散和音の 1 音の長さ (秒)
        for (int i = 0; i < n; i++)
        {
            var t = i / (float)LowRate;
            var chord = chords[(int)(t / 4) % 4];
            var inChord = t % 4;
            // パッド : 和音の 3 音 (少しずらした 2 本で厚く)、和音の変わり目は 0.3 秒でつなぐ
            var pad = 0.0f;
            var edge = MathF.Min(1, MathF.Min(inChord / 0.3f, (4 - inChord) / 0.3f));
            foreach (var note in chord)
            {
                var f = hz(note - (night ? 12 : 0));
                pad += (MathF.Sin(MathF.Tau * f * t) + 0.5f * MathF.Sin(MathF.Tau * f * 1.003f * t) + 0.2f * MathF.Sin(MathF.Tau * f * 2 * t)) / 1.7f;
            }
            pad *= (0.5f + 0.5f * edge) * (night ? 0.16f : 0.11f);
            // 分散和音 (撥弦 / ベル)
            var step = (int)(t / beat);
            var inStep = t - step * beat;
            var arpNote = chord[(step % 4) switch { 0 => 0, 1 => 1, 2 => 2, _ => 1 }] + (night ? 12 : 12);
            var fa = hz(arpNote);
            var decay = night ? 4.5f : 9f;
            var pluck = (MathF.Sin(MathF.Tau * fa * inStep) + (night ? 0.4f * MathF.Sin(MathF.Tau * fa * 2.76f * inStep) : 0.3f * MathF.Sin(MathF.Tau * fa * 2 * inStep)))
                        * MathF.Exp(-inStep * decay) * MathF.Min(1, inStep * 300) * 0.22f;
            // 低音 (和音の根音、拍ごと)
            var bassStep = t % (night ? 2.0f : 1.0f);
            var bass = MathF.Sin(MathF.Tau * hz(chord[0] - 24) * t) * MathF.Exp(-bassStep * 2.5f) * MathF.Min(1, bassStep * 100) * 0.25f;
            var pan = (step % 2 == 0 ? -0.5f : 0.5f);
            s[i * 2]     = pad + bass + pluck * (1 - pan) * 0.7f;
            s[i * 2 + 1] = pad + bass + pluck * (1 + pan) * 0.7f;
        }
        normalize(s, 0.8f);
        return s;
    }

    /// <summary>無線の声 (2.4 秒。声の高さの揺れ + 母音の形 (フォルマント 2 つ) が変わる「音節」の並び + 無線のザー)</summary>
    public static float[] Voice()
    {
        var n = (int)(LowRate * 2.4f);
        var s = new float[n];
        var noise = new Noise(2024);
        var f1 = new Resonator();
        var f2 = new Resonator();
        // 音節 : (始まり, 長さ, 第 1 / 第 2 フォルマント)
        (float Start, float Length, float F1, float F2)[] syllables =
        {
            (0.10f, 0.22f, 700, 1200), (0.36f, 0.18f, 400, 2000), (0.58f, 0.26f, 600, 1000), (0.92f, 0.20f, 300, 2300),
            (1.25f, 0.24f, 750, 1300), (1.52f, 0.16f, 450, 1800), (1.72f, 0.34f, 650, 1100),
        };
        var phase = 0.0f;
        for (int i = 0; i < n; i++)
        {
            var t = i / (float)LowRate;
            var pitch = 135 + 18 * MathF.Sin(t * 3.1f) - 12 * t;
            phase += pitch / LowRate;
            var pulse = phase % 1 < 0.08f ? 1.0f : 0.0f;   // 声帯のパルス列
            var gain = 0.0f;
            float fa = 500, fb = 1500;
            foreach (var (start, length, a, b) in syllables)
            {
                if (t < start || t > start + length) continue;
                var k = (t - start) / length;
                gain = MathF.Sin(MathF.PI * k);
                fa = a; fb = b;
            }
            var excitation = pulse * gain + noise.Next() * 0.02f * gain;
            var v = f1.Process(excitation, fa, 90, LowRate) * 1.0f + f2.Process(excitation, fb, 120, LowRate) * 0.6f;
            s[i] = v + noise.Next() * 0.004f;   // 無線のザー
        }
        normalize(s, 0.8f);
        return s;
    }

    /// <summary>UI のクリック (0.06 秒)</summary>
    public static float[] Click()
    {
        var n = (int)(Rate * 0.06f);
        var s = new float[n];
        for (int i = 0; i < n; i++)
        {
            var t = i / (float)Rate;
            s[i] = (MathF.Sin(MathF.Tau * 1500 * t) * 0.7f + MathF.Sin(MathF.Tau * 3000 * t) * 0.2f) * MathF.Exp(-t * 70) * MathF.Min(1, t * 3000);
        }
        normalize(s, 0.7f);
        return s;
    }

    /// <summary>ロボットの足音 (カットシーンの見本。seconds 秒の間 interval 秒ごとの金属的な「カシャン」)</summary>
    public static float[] RobotSteps(float seconds, float interval)
    {
        var n = (int)(LowRate * seconds);
        var s = new float[n];
        var noise = new Noise(99);
        var each = (int)(LowRate * interval);
        for (int i = 0; i < n; i++)
        {
            var local = (i % each) / (float)LowRate;
            var index = i / each;
            var clank = (MathF.Sin(MathF.Tau * (420 + (index % 2) * 60) * local) * 0.5f + MathF.Sin(MathF.Tau * 1130 * local) * 0.25f) * MathF.Exp(-local * 30);
            var thump = MathF.Sin(MathF.Tau * 65 * local) * MathF.Exp(-local * 35);
            s[i] = (clank + thump * 0.8f + noise.Next() * 0.15f * MathF.Exp(-local * 60)) * MathF.Min(1, local * 800);
        }
        normalize(s, 0.75f);
        return s;
    }

    /// <summary>光のうなり (カットシーンの見本。seconds 秒のループ : 低いうなり + ゆっくり揺れる高い音)</summary>
    public static float[] Hum(float seconds)
    {
        var n = (int)(LowRate * seconds);
        var s = new float[n];
        for (int i = 0; i < n; i++)
        {
            var t = i / (float)LowRate;
            var wobble = 0.5f + 0.5f * MathF.Sin(MathF.Tau * 0.5f * t);
            s[i] = MathF.Sin(MathF.Tau * 110 * t) * 0.4f + MathF.Sin(MathF.Tau * 220 * t) * 0.2f + MathF.Sin(MathF.Tau * 660 * t) * 0.15f * wobble;
        }
        normalize(s, 0.6f);
        return s;
    }
}
