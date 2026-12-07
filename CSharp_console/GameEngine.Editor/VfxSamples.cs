using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using GameEngine.Imaging;
using GameEngine.Imaging.Codecs;

namespace GameEngine.Editor;

// ==========================================================================
// v5.1 VX1 : VFX の見本 (Assets > Create VFX Samples)。画像はコードで描く (外部の素材を使わない。同じ物を何度書いても同じバイト列)
//   Assets/Samples/Vfx :
//     Flame.png (64x64 x 16 コマのシート 4x4。ゆらぐ炎の形)
//     Campfire.vfx.json : 焚き火
//       Flames (Flame.png のフリップブック / 縦向き / 加算 / カールノイズ / 大きさの曲線 / 色のグラデーション)
//       Embers (火の粉 : 速度の向き / 浮かぶ / カールノイズ)、Smoke (煙 : 半透明 / 広がる / 回る)
//       Sparks (はぜる : 4.6 秒のループの中の Bursts / 重力 / 深度で跳ねる)
//       パラメーター : Intensity (火の強さ。出す数に掛かる) / FlameColor (炎の色)
//   Assets/Scenes/vfx_campfire.scene.json : 地面 / 薪 / 石 / 暗い空 / 火の明かり (PointLight) / 焚き火 (VisualEffect)
//   v5.3 VX3 :
//     SwordTrail.vfx.json : 剣の軌跡 (Ribbon。動いた 1 m に 40 点、帯の横 = エミッターの Z 軸 (刃の向き)、色のグラデーション) + 火花
//     Lightning.vfx.json  : 電撃のビーム (Shape Beam + Ribbon。終わりの点 = パラメーター Target (World)、太い / 細い枝の 2 本 + 根元の光)
//     Debris.vfx.json     : 破片 (Mesh の粒 : builtin:Cube、不透明、回る、深度で跳ねる)
//     Assets/Scenes/vfx_trail_beam.scene.json : 振る剣 (VfxSwing) / テスラコイルの電撃 (VfxLightning) / 破片
//     Scripts/VfxDemo.cs (正本は Project/Scripts。エディターに埋め込んで写す)
//   v5.4 VX4 :
//     Smoke.png / SmokeNormal.png : 煙の 4 コマ (2x2) の形 (白 + a) と法線マップ (rg = 傾き、a = 形)
//     LitSmoke.vfx.json   : 光を受ける煙 (Lit + 法線マップ + 裏の光。日の光と影、点光源の色を受ける)
//     Shockwave.vfx.json  : 衝撃波 (Blend Distortion の輪が広がる) + 光 (Intensity で HDR) + 陽炎 (歪みの丸)
//     ParticleGlow.shadergraph.json + MagicOrbs.vfx.json : ShaderGraph の Particle ノード (色 / 乱数 / 四角の位置) で光る玉が脈打つ
//     Assets/Scenes/vfx_lit_distortion.scene.json : 柱の影を受ける煙 / 衝撃波 / 光の玉
//   v5.5 VX5 :
//     Letters.png (点の字 "TSUMUGI" を 6 倍にした白い字) / GatherLetters.vfxgraph.json (VFX のグラフ) / GatherLetters.vfx.json
//       生まれた時 : 字の明るい画素の点を 1 つ選んで自分の値 Target に入れる (Point Cache → Set Attribute)
//       毎フレーム : Target へ引く力 (Pull) + Target の周りを回る力 (Swirl。歳とともに弱まる) + 少しのカールノイズ → 渦を巻いて字に集まる
//     Assets/Scenes/vfx_gather_letters.scene.json
//   v5.6 VX6 :
//     Rain.vfx.json   : 雨 (速度の向きに伸ばす。屋根の Collider (箱) と地面 (深度) で跳ね、屋根を滑って軒から落ちる。風の力の場で斜めに)
//     Statue.sdf.json : 像の形 (builtin:Torus の SDF 64^3)
//     Cling.vfx.json  : 像の面に集まって流れる光の粒 (Conform to SDF + ベクトル場 builtin:Curl + SDF に当たる)
//     Assets/Scenes/vfx_collision_forces.scene.json : 家と屋根 / 雨 / 風 (VfxForceField) / 輪の像 (VfxCollisionVolume) と光の粒
//   v5.7 VX7 (イベント) :
//     Fireworks.vfx.json   : 上がる玉 (Shell) が消える時 (Death) に火花 (Sparks。Spawn from Event) を 150 個出し、破裂の音を鳴らす。
//                            火花が消える時にきらめき (Glitter) を 1 個ずつ (イベントの連鎖)
//     FireworkBoom.wav / FireworkBoom.soundevent.json : 破裂の音 (コードで作る)
//     RainSplash.vfx.json  : 雨 (地面に当たると消える) が当たった時 (Collision) にしぶき (Splash) を 4 個
//     FireworksShow.cutscene.json : VFX トラックの見本 (16 秒。花火を 0〜8 秒 / 9〜15 秒 (エフェクトの 1.5 秒から) で見せる。Seek で同じ見た目)
//     Assets/Scenes/vfx_events.scene.json : 夜の地面 / 花火 / 雨のしぶき / カットシーンで出す花火 (Show Fireworks + Director)
//   v6.0 VX9 (見て回る見本) :
//     Assets/Scenes/vfx_demo.scene.json : 上の 6 つのシーン (カメラ / 光 / 地面 / カットシーンを除く) を半径 45 m の輪に置き、
//                                         9 つの止まる所 (VfxTourStop) をカメラの VfxTour が順に回る (Scripts/VfxDemo.cs)
// ==========================================================================
internal static class VfxSamples
{
    public const string Folder       = "Assets/Samples/Vfx";
    public const string FlamePath    = Folder + "/Flame.png";
    public const string CampfirePath = Folder + "/Campfire.vfx.json";
    public const string ScenePath    = "Assets/Scenes/vfx_campfire.scene.json";
    // v5.3 VX3
    public const string SwordTrailPath = Folder + "/SwordTrail.vfx.json";
    public const string LightningPath  = Folder + "/Lightning.vfx.json";
    public const string DebrisPath     = Folder + "/Debris.vfx.json";
    public const string TrailScenePath = "Assets/Scenes/vfx_trail_beam.scene.json";
    public const string Script         = "Scripts/VfxDemo.cs";   // プロジェクトのフォルダから
    public const string SwingType      = "GameEngine_console.VfxSwing";
    public const string LightningType  = "GameEngine_console.VfxLightning";
    // v5.4 VX4
    public const string SmokePath       = Folder + "/Smoke.png";
    public const string SmokeNormalPath = Folder + "/SmokeNormal.png";
    public const string LitSmokePath    = Folder + "/LitSmoke.vfx.json";
    public const string ShockwavePath   = Folder + "/Shockwave.vfx.json";
    public const string GlowGraphPath   = Folder + "/ParticleGlow.shadergraph.json";
    public const string OrbsPath        = Folder + "/MagicOrbs.vfx.json";
    public const string LitScenePath    = "Assets/Scenes/vfx_lit_distortion.scene.json";
    // v5.5 VX5
    public const string LettersPath       = Folder + "/Letters.png";
    public const string LettersGraphPath  = Folder + "/GatherLetters.vfxgraph.json";
    public const string GatherLettersPath = Folder + "/GatherLetters.vfx.json";
    public const string LettersScenePath  = "Assets/Scenes/vfx_gather_letters.scene.json";
    // v5.6 VX6
    public const string RainPath       = Folder + "/Rain.vfx.json";
    public const string StatueSdfPath  = Folder + "/Statue.sdf.json";
    public const string ClingPath      = Folder + "/Cling.vfx.json";
    public const string ForcesScenePath = "Assets/Scenes/vfx_collision_forces.scene.json";
    // v5.7 VX7
    public const string FireworksPath    = Folder + "/Fireworks.vfx.json";
    public const string BoomSoundPath    = Folder + "/FireworkBoom.wav";
    public const string BoomEventPath    = Folder + "/FireworkBoom.soundevent.json";
    public const string RainSplashPath   = Folder + "/RainSplash.vfx.json";
    public const string ShowCutscenePath = Folder + "/FireworksShow.cutscene.json";
    public const string EventsScenePath  = "Assets/Scenes/vfx_events.scene.json";
    // v6.0 VX9 : 見て回る見本
    public const string DemoScenePath    = "Assets/Scenes/vfx_demo.scene.json";
    public const string TourType         = "GameEngine_console.VfxTour";
    public const string TourStopType     = "GameEngine_console.VfxTourStop";

    /// <summary>見本を書く (ある物も書き直す)。戻り値 = 書いたファイルのアセットのパス</summary>
    public static List<string> Write(AssetDatabase database, AssetManager assets)
    {
        var written = new List<string>();
        Directory.CreateDirectory(database.FullPath(Folder));
        void text(string assetPath, string content)
        {
            var file = database.FullPath(assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            assets.NoteOwnWrite(file);
            File.WriteAllText(file, content, new UTF8Encoding(false));
            written.Add(assetPath);
        }

        // ---------- 炎のシート ----------
        var flame = new ImageBuffer(256, 256);
        for (int i = 0; i < 16; i++) drawFlame(flame, (i % 4) * 64, (i / 4) * 64, i);
        var flameFile = database.FullPath(FlamePath);
        assets.NoteOwnWrite(flameFile);
        ImageCodec.Save(flameFile, flame);
        written.Add(FlamePath);

        // ---------- 焚き火 ----------
        var campfire = CreateCampfire();
        text(CampfirePath, campfire.ToJson());
        database.Refresh();
        assets.ReloadVisualEffect(CampfirePath);
        assets.ReloadTexture(FlamePath);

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
        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0, 1.4f, -4.2f), new Vector3(0, 0.8f, 0)));
        world.Add(camera, new Camera { FieldOfView = 55, ClearFlags = CameraClearFlags.SolidColor, BackgroundColor = new Vector3(0.02f, 0.03f, 0.07f), Exposure = 0.8f });   // 夜
        var moon = make("Moon", Transform.LookingAt(new Vector3(6, 10, 4), Vector3.Zero));
        world.Add(moon, new DirectionalLight { Color = new Vector3(0.45f, 0.55f, 0.85f), Intensity = 0.25f });
        var ground = make("Ground", new Transform(Vector3.Zero) { Scale = new Vector3(30, 1, 30) });
        world.Add(ground, new MeshRenderer(plane));
        // 薪 (横にした円柱を交差させる) と石の輪
        for (int i = 0; i < 4; i++)
        {
            var yaw = i * MathF.PI * 0.5f + 0.3f;
            var log = make($"Log {i + 1}", new Transform(new Vector3(MathF.Cos(yaw) * 0.18f, 0.09f, MathF.Sin(yaw) * 0.18f))
            {
                Rotation = Quaternion.CreateFromYawPitchRoll(-yaw, 0, MathF.PI * 0.5f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.25f),
                Scale = new Vector3(0.16f, 0.45f, 0.16f),
            });
            world.Add(log, new MeshRenderer(cylinder));
        }
        for (int i = 0; i < 10; i++)
        {
            var a = i / 10.0f * MathF.PI * 2.0f;
            var stone = make($"Stone {i + 1}", new Transform(new Vector3(MathF.Cos(a) * 0.65f, 0.06f, MathF.Sin(a) * 0.65f))
            {
                Scale = new Vector3(0.22f + (i % 3) * 0.04f, 0.14f, 0.18f + (i % 2) * 0.05f),
                Rotation = Quaternion.CreateFromYawPitchRoll(a * 1.7f, 0, 0),
            });
            world.Add(stone, new MeshRenderer(sphere));
        }
        var crate = make("Crate", new Transform(new Vector3(1.6f, 0.3f, 0.9f)) { Scale = new Vector3(0.6f), Rotation = Quaternion.CreateFromYawPitchRoll(0.5f, 0, 0) });
        world.Add(crate, new MeshRenderer(cube));
        var light = make("Fire Light", new Transform(new Vector3(0, 0.6f, 0)));
        world.Add(light, new PointLight { Color = new Vector3(1.0f, 0.55f, 0.2f), Intensity = 6.0f, Range = 7.0f });
        var fire = make("Campfire", new Transform(new Vector3(0, 0.12f, 0)));
        world.Add(fire, new VisualEffect(assets.LoadVisualEffect(CampfirePath)) { Seed = 7 });

        text(ScenePath, SceneSerializer.Save(world, entities));
        database.Refresh();

        writeTrailBeam(database, assets, text, written);
        writeLitDistortion(database, assets, text, written);
        writeGatherLetters(database, assets, text, written);
        writeCollisionForces(database, assets, text, written);
        writeEvents(database, assets, text, written);
        writeDemo(database, assets, text, written);   // v6.0 VX9 : 上の見本のシーンを全部使う (最後に)
        return written;
    }

    // ---------------------------------------------------------------------
    // v6.0 VX9 : 見て回る見本 vfx_demo。今までの見本のシーン 6 つを、半径 45 m の輪に外を向けて置き (カメラ / 光 / 地面 / カットシーンは除く)、
    //   見学で止まる所 (VfxTourStop) を 9 つ、カメラに VfxTour。物の Id は新しく作り直す (元のシーンと同じ Id にしない)
    // ---------------------------------------------------------------------
    public const float DemoRadius = 45.0f;
    private static readonly string[] s_demoSkip = { "Main Camera", "Moon", "Sun", "Ground", "Director", "Show Fireworks" };

    /// <summary>見学で止まる所 : 元のシーン (DemoScenes の番号) の中のカメラの位置と見る所</summary>
    public static readonly (int Scene, Vector3 Camera, Vector3 Look, string Label)[] DemoStops =
    {
        (0, new Vector3(0, 1.4f, -4.2f),  new Vector3(0, 0.8f, 0),     "Campfire : flipbook flames, embers and smoke"),
        (1, new Vector3(-1.6f, 1.7f, -2.4f), new Vector3(-1.4f, 1.1f, 0.4f), "Sword trail : Ribbon"),
        (1, new Vector3(1.6f, 2.0f, -2.6f),  new Vector3(1.1f, 1.0f, 1.2f),  "Lightning (Beam) and debris (Mesh)"),
        (2, new Vector3(-1.8f, 1.8f, -2.6f), new Vector3(-1.5f, 1.4f, 1.4f), "Lit smoke : lights and a normal map"),
        (2, new Vector3(1.5f, 1.9f, -3.0f),  new Vector3(1.5f, 0.8f, 1.1f),  "Shockwave (Distortion) and magic orbs (Shader Graph)"),
        (3, new Vector3(0, 1.7f, -5.2f),  new Vector3(0, 1.6f, 0),     "Gather letters : VFX Graph"),
        (4, new Vector3(-1.4f, 2.4f, -4.2f), new Vector3(-1.7f, 2.0f, 0.8f), "Rain on roofs : Colliders and wind"),
        (4, new Vector3(2.2f, 2.0f, -2.8f),  new Vector3(2.0f, 1.45f, 0.8f), "Particles cling to a statue : SDF"),
        (5, new Vector3(0, 2.2f, -13.0f), new Vector3(0, 5.0f, 0),     "Fireworks with sound (Events) and rain splashes"),
    };

    /// <summary>輪に置く元のシーン (この順に 60 度ずつ)</summary>
    public static string[] DemoScenes => new[] { ScenePath, TrailScenePath, LitScenePath, LettersScenePath, ForcesScenePath, EventsScenePath };

    /// <summary>n 番目のシーンの置き場所 (輪の上、外 (+Z) を向く)</summary>
    public static (Vector3 Position, Quaternion Rotation) DemoStation(int index)
    {
        var angle = index * MathF.Tau / 6.0f;
        return (new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * DemoRadius, Quaternion.CreateFromYawPitchRoll(angle, 0, 0));
    }

    private static void writeDemo(AssetDatabase database, AssetManager assets, Action<string, string> text, List<string> written)
    {
        // 輪の真ん中の物 : カメラ (見学) / 月 / 広い地面 / 止まる所
        var world = new World();
        var plane = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Plane));
        var entities = new List<Entity>();
        Entity make(string name, Transform transform)
        {
            var e = world.CreateEntity(name);
            world.Add(e, transform);
            entities.Add(e);
            return e;
        }
        var stops = DemoStops.Select(s =>
        {
            var (at, rotation) = DemoStation(s.Scene);
            return (Camera: at + Vector3.Transform(s.Camera, rotation), Look: at + Vector3.Transform(s.Look, rotation), s.Label);
        }).ToArray();
        var camera = make("Main Camera", Transform.LookingAt(stops[0].Camera, stops[0].Look));
        world.Add(camera, new Camera { FieldOfView = 55, FarClip = 1000, ClearFlags = CameraClearFlags.SolidColor, BackgroundColor = new Vector3(0.015f, 0.02f, 0.05f), Exposure = 0.9f });
        var moon = make("Moon", Transform.LookingAt(new Vector3(-30, 60, -20), Vector3.Zero));
        world.Add(moon, new DirectionalLight { Color = new Vector3(0.5f, 0.6f, 0.9f), Intensity = 0.3f });
        var ground = make("Ground", new Transform(Vector3.Zero) { Scale = new Vector3(130, 1, 130) });
        world.Add(ground, new MeshRenderer(plane));
        for (int i = 0; i < stops.Length; i++) make($"Tour Stop {i + 1}", Transform.LookingAt(stops[i].Camera, stops[i].Look));

        var scene = JsonNode.Parse(SceneSerializer.Save(world, entities))!;
        var list = scene["entities"]!.AsArray();
        foreach (var e in list)
        {
            var name = e?["name"]?.GetValue<string>() ?? "";
            if (name == "Main Camera") e!["components"]!.AsArray().Add(new JsonObject { ["type"] = TourType, ["AutoTour"] = true, ["Hold"] = 5.5f, ["Move"] = 2.5f, ["WalkSpeed"] = 6.0f });
            if (name.StartsWith("Tour Stop ", StringComparison.Ordinal))
            {
                var index = int.Parse(name["Tour Stop ".Length..]);
                e!["components"]!.AsArray().Add(new JsonObject { ["type"] = TourStopType, ["Index"] = index, ["Label"] = stops[index - 1].Label });
            }
        }

        // 今までの見本のシーンを置く (根の物は位置と向きを輪の上へ。子は親についていく)
        var scenes = DemoScenes;
        for (int s = 0; s < scenes.Length; s++)
        {
            var (at, rotation) = DemoStation(s);
            var source = JsonNode.Parse(File.ReadAllText(database.FullPath(scenes[s]), Encoding.UTF8))!["entities"]!.AsArray();
            var ids = new Dictionary<string, string>();
            foreach (var e in source) ids[e!["id"]!.GetValue<string>()] = Guid.NewGuid().ToString();
            foreach (var e in source)
            {
                var name = e!["name"]?.GetValue<string>() ?? "";
                if (s_demoSkip.Contains(name)) continue;
                var copy = e.DeepClone()!;
                copy["id"] = ids[e["id"]!.GetValue<string>()];
                foreach (var c in copy["components"]!.AsArray())
                {
                    var type = c!["type"]?.GetValue<string>();
                    if (type == "GameEngine.Transform")
                    {
                        var parent = c["Parent"]?.GetValue<string>();
                        if (parent != null) { c["Parent"] = ids.TryGetValue(parent, out var p) ? p : null; continue; }
                        var position = vector(c["Position"]!);
                        var r = c["Rotation"]!.AsArray();
                        var q = new Quaternion((float)r[0]!, (float)r[1]!, (float)r[2]!, (float)r[3]!);
                        c["Position"] = array(at + Vector3.Transform(position, rotation));
                        var turned = Quaternion.Normalize(rotation * q);
                        c["Rotation"] = new JsonArray(turned.X, turned.Y, turned.Z, turned.W);
                    }
                    else if (type == LightningType)   // 稲妻の落ちる円の真ん中はワールドの位置
                        c["Center"] = array(at + Vector3.Transform(vector(c["Center"]!), rotation));
                }
                list.Add(copy);
            }
        }
        text(DemoScenePath, scene.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        database.Refresh();

        static Vector3 vector(JsonNode node) { var a = node.AsArray(); return new Vector3((float)a[0]!, (float)a[1]!, (float)a[2]!); }
        static JsonArray array(Vector3 v) => new(v.X, v.Y, v.Z);
    }

    // ---------------------------------------------------------------------
    // v5.7 VX7 : イベント : 花火 (Death → 子の火花 + 音) / 雨のしぶき (Collision → 子) / カットシーンの VFX トラック
    // ---------------------------------------------------------------------
    private static void writeEvents(AssetDatabase database, AssetManager assets, Action<string, string> text, List<string> written)
    {
        var boomFile = database.FullPath(BoomSoundPath);
        assets.NoteOwnWrite(boomFile);
        File.WriteAllBytes(boomFile, SampleSounds.Wav(SampleSounds.Boom(), 1, SampleSounds.Rate));
        written.Add(BoomSoundPath);
        var boom = new SoundEvent { Mode = SoundEventMode.Single, VolumeMin = 0.7f, VolumeMax = 1.0f, PitchMin = 0.85f, PitchMax = 1.15f, MaxInstances = 6, MinDistance = 5, MaxDistance = 120 };
        boom.Entries.Add(new SoundEventEntry { Sound = BoomSoundPath });
        text(BoomEventPath, boom.ToJson());
        text(FireworksPath, CreateFireworks().ToJson());
        text(RainSplashPath, CreateRainSplash().ToJson());
        database.Refresh();
        foreach (var path in new[] { FireworksPath, RainSplashPath }) assets.ReloadVisualEffect(path);

        var world = new World();
        var plane = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Plane));
        var cube = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cube));
        var entities = new List<Entity>();
        Entity make(string name, Transform transform)
        {
            var e = world.CreateEntity(name);
            world.Add(e, transform);
            entities.Add(e);
            return e;
        }
        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0, 2.2f, -13.0f), new Vector3(0, 5.0f, 0)));
        world.Add(camera, new Camera { FieldOfView = 60, ClearFlags = CameraClearFlags.SolidColor, BackgroundColor = new Vector3(0.01f, 0.012f, 0.03f), Exposure = 1.0f });
        var moon = make("Moon", Transform.LookingAt(new Vector3(-4, 8, -5), Vector3.Zero));
        world.Add(moon, new DirectionalLight { Color = new Vector3(0.5f, 0.6f, 0.9f), Intensity = 0.1f });
        var ground = make("Ground", new Transform(Vector3.Zero) { Scale = new Vector3(40, 1, 40) });
        world.Add(ground, new MeshRenderer(plane));
        // 花火 (左) : いつも上がる
        var fireworks = make("Fireworks", new Transform(new Vector3(-3.5f, 0, 4)));
        world.Add(fireworks, new VisualEffect(assets.LoadVisualEffect(FireworksPath)) { Seed = 41 });
        // 雨のしぶき (手前の右) : 地面に当たった所から跳ねる
        var rain = make("Rain Splash", new Transform(new Vector3(2.5f, 4.0f, -6.0f)));
        world.Add(rain, new VisualEffect(assets.LoadVisualEffect(RainSplashPath)) { Seed = 43 });
        var bench = make("Bench", new Transform(new Vector3(2.5f, 0.25f, -6.0f)) { Scale = new Vector3(1.6f, 0.5f, 0.6f) });
        world.Add(bench, new MeshRenderer(cube));
        // カットシーンで出す花火 (右奥。Play On Start を切り、VFX トラックの区間の間だけ出す)
        var show = make("Show Fireworks", new Transform(new Vector3(4.0f, 0, 6)));
        world.Add(show, new VisualEffect(assets.LoadVisualEffect(FireworksPath)) { PlayOnStart = false, Seed = 47 });

        var cs = new Cutscene(ShowCutscenePath) { FrameRate = 30, Length = 480, Wrap = CutsceneWrapMode.Loop };
        // 役は名前で結ぶ (物の Id は書くたびに変わるので、書いたファイルを毎回同じバイト列にする)
        var showBinding = cs.AddBinding("Show", CutsceneBindingKind.Scene);
        showBinding.ObjectName = "Show Fireworks";
        showBinding.AddVfxTrack().AddSection(0, 240, seed: 5).AddSection(270, 450, startTime: 1.5f, seed: 6);
        text(ShowCutscenePath, cs.ToJson());
        var director = make("Director", new Transform(Vector3.Zero));
        world.Add(director, new CutscenePlayer(new Cutscene(ShowCutscenePath)));

        text(EventsScenePath, SceneSerializer.Save(world, entities));
        database.Refresh();
    }

    /// <summary>花火 : 玉が上がって消える時 (Death) に火花を 150 個 (子のエミッター) と破裂の音。火花が消える時にきらめきを 1 個ずつ</summary>
    public static VisualEffectAsset CreateFireworks()
    {
        var asset = new VisualEffectAsset();
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Shell",
            Spawn = new VfxSpawn { Rate = 0, Loop = true, Duration = 1.6f, Bursts = { new VfxBurst { Time = 0.05f, Count = new VfxFloat(1, 2) } } },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 0.4f, Direction = Vector3.UnitY, Spread = 10, Speed = new VfxFloat(12.0f, 15.0f),
                Lifetime = new VfxFloat(1.0f, 1.35f), Size = new VfxFloat(0.09f, 0.11f), Color = new Vector4(1.0f, 0.75f, 0.4f, 1.0f),
            },
            Update = new VfxUpdate { Gravity = new Vector3(0, -9.8f, 0), Drag = 0.3f },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive, Facing = VfxFacing.Velocity, StretchScale = 0.06f, Intensity = 2.0f },
            Events = new List<VfxEventTrigger>
            {
                new() { On = VfxEventKind.Death, Emitter = "Sparks", Count = 150, InheritVelocity = 0.25f, Sound = BoomEventPath },
            },
        });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Sparks",
            Spawn = new VfxSpawn { FromEvent = true },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 0.05f, VelocityMode = VfxVelocityMode.Outward, Speed = new VfxFloat(4.5f, 6.0f),
                Lifetime = new VfxFloat(1.1f, 1.7f), Size = new VfxFloat(0.04f, 0.06f),
                Color = new Vector4(1.0f, 0.35f, 0.25f, 1.0f), Color2 = new VfxColor(new Vector4(0.35f, 0.7f, 1.0f, 1.0f)),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, -3.0f, 0), Drag = 1.3f,
                ColorOverLife = new VfxGradient((0.0f, Vector4.One), (0.7f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive, Facing = VfxFacing.Velocity, StretchScale = 0.05f, Intensity = 3.0f },
            Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Death, Emitter = "Glitter", Count = 1 } },
        });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Glitter",
            Spawn = new VfxSpawn { FromEvent = true },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 0.0f, Speed = new VfxFloat(0.0f, 0.3f), Spread = 180,
                Lifetime = new VfxFloat(0.15f, 0.4f), Size = new VfxFloat(0.05f, 0.08f), Color = new Vector4(1.0f, 0.95f, 0.8f, 1.0f),
            },
            Update = new VfxUpdate { Gravity = new Vector3(0, -1.0f, 0), SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0, 1), (1, 0)) },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, Intensity = 2.5f },
        });
        asset.Changed();
        return asset;
    }

    /// <summary>雨のしぶき : 雨は地面 (深度) / Collider に当たると消え、当たった所 (Collision) からしぶきを 4 個</summary>
    public static VisualEffectAsset CreateRainSplash()
    {
        var asset = new VisualEffectAsset();
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Drops",
            Spawn = new VfxSpawn { Rate = 700.0f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Box, BoxSize = new Vector3(2.5f, 0.1f, 1.5f), Direction = -Vector3.UnitY, Spread = 2,
                Speed = new VfxFloat(5.0f, 6.0f), Lifetime = new VfxFloat(1.5f, 1.5f), Size = new VfxFloat(0.012f, 0.016f),
                Color = new Vector4(0.6f, 0.75f, 1.0f, 0.6f),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, -9.8f, 0),
                Collision = VfxCollisionMode.Kill,
                Collide = new VfxCollide { With = VfxCollideWith.Depth | VfxCollideWith.Colliders, Radius = 0.01f },
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive, Facing = VfxFacing.Velocity, StretchScale = 0.03f },
            Events = new List<VfxEventTrigger> { new() { On = VfxEventKind.Collision, Emitter = "Splash", Count = 4, InheritVelocity = -0.08f } },
        });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Splash",
            Spawn = new VfxSpawn { FromEvent = true },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 0.0f, Direction = Vector3.UnitY, Spread = 55, Speed = new VfxFloat(0.9f, 1.6f),
                Lifetime = new VfxFloat(0.25f, 0.4f), Size = new VfxFloat(0.008f, 0.014f), Color = new Vector4(0.7f, 0.85f, 1.0f, 0.8f),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, -9.8f, 0),
                ColorOverLife = new VfxGradient((0.0f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, Intensity = 1.5f },
        });
        asset.Changed();
        return asset;
    }

    // ---------------------------------------------------------------------
    // v5.6 VX6 : 当たりと力 : 屋根で跳ねる雨 / 像の形にまとわりつく粒
    // ---------------------------------------------------------------------
    private static void writeCollisionForces(AssetDatabase database, AssetManager assets, Action<string, string> text, List<string> written)
    {
        text(RainPath, CreateRain().ToJson());
        text(StatueSdfPath, new SdfAsset { Model = Primitives.PathOf(PrimitiveShape.Torus, 48), Resolution = 64, Padding = 0.15f }.ToJson());
        text(ClingPath, CreateCling().ToJson());
        database.Refresh();
        foreach (var path in new[] { RainPath, ClingPath }) assets.ReloadVisualEffect(path);
        assets.ReloadSdf(StatueSdfPath);

        var world = new World();
        var cube = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cube));
        var plane = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Plane));
        var torus = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Torus, 48));
        var cylinder = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cylinder));
        var entities = new List<Entity>();
        Entity make(string name, Transform transform)
        {
            var e = world.CreateEntity(name);
            world.Add(e, transform);
            entities.Add(e);
            return e;
        }
        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0.6f, 2.6f, -6.4f), new Vector3(0.6f, 1.4f, 0.6f)));
        world.Add(camera, new Camera { FieldOfView = 55, ClearFlags = CameraClearFlags.SolidColor, BackgroundColor = new Vector3(0.02f, 0.025f, 0.04f), Exposure = 1.0f });
        var moon = make("Moon", Transform.LookingAt(new Vector3(-4, 8, -5), Vector3.Zero));
        world.Add(moon, new DirectionalLight { Color = new Vector3(0.55f, 0.62f, 0.85f), Intensity = 0.12f });   // 暗い雨の夜 (明るいと加算の雨が見えない)
        var ground = make("Ground", new Transform(Vector3.Zero) { Scale = new Vector3(30, 1, 30) });
        world.Add(ground, new MeshRenderer(plane));

        // 家 (左) : 壁の箱と、Collider の付いた 2 枚の傾いた屋根。雨は屋根で跳ねて滑り、軒から地面へ落ちる
        var house = new Vector3(-1.6f, 0, 0.8f);
        var walls = make("House", new Transform(house + new Vector3(0, 0.75f, 0)) { Scale = new Vector3(2.0f, 1.5f, 2.2f) });
        world.Add(walls, new MeshRenderer(cube));
        foreach (var side in new[] { -1.0f, 1.0f })
        {
            var roof = make(side < 0 ? "Roof Left" : "Roof Right", new Transform(house + new Vector3(side * 0.62f, 1.86f, 0))
            {
                Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * -0.62f),
                Scale = new Vector3(1.5f, 0.08f, 2.6f),
            });
            world.Add(roof, new MeshRenderer(cube));
            world.Add(roof, Collider.Box(new Vector3(0.5f)));   // 大きさ 1 の箱 × Scale
        }
        var rain = make("Rain", new Transform(house + new Vector3(-0.3f, 5.0f, 0)));
        world.Add(rain, new VisualEffect(assets.LoadVisualEffect(RainPath)) { Seed = 31 });
        var wind = make("Wind", Transform.LookingAt(house + new Vector3(0, 3.0f, 0), house + new Vector3(1.0f, 3.0f, 0)));
        world.Add(wind, new VfxForceField { Kind = VfxForceKind.Wind, Shape = VfxForceShape.Box, Size = new Vector3(6, 6, 6), Strength = 3.0f });

        // 像 (右) : 立てた輪 (トーラス) と、その SDF。光の粒が面に集まって流れる
        var statuePos = new Vector3(2.0f, 1.45f, 0.8f);
        var pedestal = make("Pedestal", new Transform(new Vector3(2.0f, 0.2f, 0.8f)) { Scale = new Vector3(1.0f, 0.4f, 1.0f) });
        world.Add(pedestal, new MeshRenderer(cylinder));
        var statue = make("Statue", new Transform(statuePos) { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI * 0.5f), Scale = new Vector3(1.8f) });
        world.Add(statue, new MeshRenderer(torus));
        world.Add(statue, new VfxCollisionVolume(assets.LoadSdf(StatueSdfPath)));
        var cling = make("Cling Particles", new Transform(statuePos));
        world.Add(cling, new VisualEffect(assets.LoadVisualEffect(ClingPath)) { Seed = 37 });
        var glow = make("Statue Light", new Transform(statuePos + new Vector3(0, 0, -1.2f)));
        world.Add(glow, new PointLight { Color = new Vector3(0.3f, 0.7f, 1.0f), Intensity = 2.0f, Range = 3.0f });

        text(ForcesScenePath, SceneSerializer.Save(world, entities));
        database.Refresh();
    }

    /// <summary>雨 : 上の箱から落ち、屋根の Collider と地面 (深度) で跳ねる (摩擦 0.3。屋根を滑る)</summary>
    public static VisualEffectAsset CreateRain()
    {
        var asset = new VisualEffectAsset();
        asset.Parameters.Add(new VfxParameter { Name = "Rate", Type = VfxParameterType.Float, Value = new Vector4(2500.0f, 0, 0, 0) });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Drops",
            Spawn = new VfxSpawn { Rate = VfxFloat.FromParam("Rate") },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Box, BoxSize = new Vector3(2.2f, 0.1f, 2.0f), Direction = -Vector3.UnitY, Spread = 2,
                Speed = new VfxFloat(5.0f, 6.5f), Lifetime = new VfxFloat(1.8f, 2.2f), Size = new VfxFloat(0.012f, 0.018f),
                Color = new Vector4(0.6f, 0.75f, 1.0f, 0.55f),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, -9.8f, 0), Drag = 0.1f,
                ColorOverLife = new VfxGradient((0.0f, new Vector4(1, 1, 1, 0)), (0.08f, Vector4.One), (0.85f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))),
                Collision = VfxCollisionMode.Bounce, Restitution = 0.25f,
                Collide = new VfxCollide { With = VfxCollideWith.Depth | VfxCollideWith.Colliders, Friction = 0.3f, Radius = 0.02f },
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive, Facing = VfxFacing.Velocity, StretchScale = 0.03f },
        });
        asset.Changed();
        return asset;
    }

    /// <summary>像にまとわりつく粒 : 周りの球から出て SDF の面へ引かれ (Conform)、ベクトル場で面の上を流れ、SDF に当たって中へ入らない</summary>
    public static VisualEffectAsset CreateCling()
    {
        var asset = new VisualEffectAsset();
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Cling",
            Spawn = new VfxSpawn { Rate = 3000.0f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 2.4f, Direction = Vector3.UnitY, Spread = 180, Speed = new VfxFloat(0.0f, 0.3f),
                Lifetime = new VfxFloat(3.5f, 5.0f), Size = new VfxFloat(0.02f, 0.035f), Color = new Vector4(0.35f, 0.85f, 1.0f, 1.0f),
            },
            Update = new VfxUpdate
            {
                Drag = 1.2f,
                ColorOverLife = new VfxGradient((0.0f, new Vector4(1, 1, 1, 0)), (0.15f, Vector4.One), (0.8f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))),
                Collision = VfxCollisionMode.Bounce, Restitution = 0.0f,
                Collide = new VfxCollide { With = VfxCollideWith.Sdf, Friction = 0.0f, Radius = 0.015f },
                Forces = new VfxForces { ForceFields = 0.0f, VectorField = "builtin:Curl", VectorFieldStrength = 1.5f, VectorFieldScale = 2.5f, ConformToSdf = 25.0f },
            },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, Intensity = 1.3f },
        });
        asset.Changed();
        return asset;
    }

    // ---------------------------------------------------------------------
    // v5.4 VX4 : 光を受ける煙 / 衝撃波 (歪み) / ShaderGraph の粒 と、その見本のシーン
    // ---------------------------------------------------------------------
    private static void writeLitDistortion(AssetDatabase database, AssetManager assets, Action<string, string> text, List<string> written)
    {
        var (shape, normal) = drawSmoke();
        foreach (var (path, image) in new[] { (SmokePath, shape), (SmokeNormalPath, normal) })
        {
            var file = database.FullPath(path);
            assets.NoteOwnWrite(file);
            ImageCodec.Save(file, image);
            written.Add(path);
        }
        text(GlowGraphPath, CreateGlowGraph().ToJson());
        text(LitSmokePath, CreateLitSmoke().ToJson());
        text(ShockwavePath, CreateShockwave().ToJson());
        text(OrbsPath, CreateMagicOrbs().ToJson());
        database.Refresh();
        assets.ReloadTexture(SmokePath);
        assets.ReloadTexture(SmokeNormalPath);
        assets.ReloadShader(GlowGraphPath);
        foreach (var path in new[] { LitSmokePath, ShockwavePath, OrbsPath }) assets.ReloadVisualEffect(path);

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
        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0, 2.2f, -5.5f), new Vector3(0, 1.0f, 0.6f)));
        world.Add(camera, new Camera { FieldOfView = 55, ClearFlags = CameraClearFlags.SolidColor, BackgroundColor = new Vector3(0.10f, 0.12f, 0.20f), Exposure = 1.0f });   // 夕方
        // 夕方の日 (左上の奥から。柱の影が煙に落ちる)
        var sun = make("Sun", Transform.LookingAt(new Vector3(-6, 5, 5), Vector3.Zero));
        world.Add(sun, new DirectionalLight { Color = new Vector3(1.0f, 0.82f, 0.6f), Intensity = 0.9f, CastShadows = true });
        var ground = make("Ground", new Transform(Vector3.Zero) { Scale = new Vector3(30, 1, 30) });
        world.Add(ground, new MeshRenderer(plane));

        // 煙 (左) : 柱の影の中と外で明るさが変わる。根元の火の色 (点光源) を下から受ける
        var pillar = make("Pillar", new Transform(new Vector3(-2.3f, 1.5f, 2.3f)) { Scale = new Vector3(0.5f, 3.0f, 0.5f) });
        world.Add(pillar, new MeshRenderer(cylinder));
        var smoke = make("Lit Smoke", new Transform(new Vector3(-1.5f, 0.1f, 1.4f)));
        world.Add(smoke, new VisualEffect(assets.LoadVisualEffect(LitSmokePath)) { Seed = 11 });
        var ember = make("Ember Light", new Transform(new Vector3(-1.5f, 0.35f, 1.4f)));
        world.Add(ember, new PointLight { Color = new Vector3(1.0f, 0.45f, 0.15f), Intensity = 5.0f, Range = 3.0f });

        // 衝撃波 (真ん中) : 後ろの箱の列が輪でゆがむ
        var pad = make("Pad", new Transform(new Vector3(0.6f, 0.03f, 1.2f)) { Scale = new Vector3(1.2f, 0.06f, 1.2f) });
        world.Add(pad, new MeshRenderer(cylinder));
        var wave = make("Shockwave", new Transform(new Vector3(0.6f, 0.08f, 1.2f)));
        world.Add(wave, new VisualEffect(assets.LoadVisualEffect(ShockwavePath)) { Seed = 13 });
        for (int i = 0; i < 7; i++)
        {
            var box = make($"Block {i + 1}", new Transform(new Vector3(-1.2f + i * 0.6f, 0.4f + (i % 2) * 0.25f, 3.4f)) { Scale = new Vector3(0.4f, 0.8f + (i % 2) * 0.5f, 0.4f) });
            world.Add(box, new MeshRenderer(cube));
        }

        // 光の玉 (右) : ShaderGraph の Particle ノードで脈打つ
        var orbs = make("Magic Orbs", new Transform(new Vector3(2.4f, 1.2f, 1.0f)));
        world.Add(orbs, new VisualEffect(assets.LoadVisualEffect(OrbsPath)) { Seed = 17 });
        var orbBase = make("Orb Pedestal", new Transform(new Vector3(2.4f, 0.25f, 1.0f)) { Scale = new Vector3(0.6f, 0.5f, 0.6f) });
        world.Add(orbBase, new MeshRenderer(sphere));

        text(LitScenePath, SceneSerializer.Save(world, entities));
        database.Refresh();
    }

    // ---------------------------------------------------------------------
    // v5.5 VX5 : 自分のモジュール (VFX のグラフ) : 渦を巻いて字に集まる粒
    // ---------------------------------------------------------------------
    private static void writeGatherLetters(AssetDatabase database, AssetManager assets, Action<string, string> text, List<string> written)
    {
        var file = database.FullPath(LettersPath);
        assets.NoteOwnWrite(file);
        ImageCodec.Save(file, DrawLetters("TSUMUGI", 6));
        written.Add(LettersPath);
        text(LettersGraphPath, CreateLettersGraph().ToJson());
        text(GatherLettersPath, CreateGatherLetters().ToJson());
        database.Refresh();
        assets.ReloadTexture(LettersPath);
        assets.ReloadVfxGraph(LettersGraphPath);
        assets.ReloadVisualEffect(GatherLettersPath);

        var world = new World();
        var cube = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cube));
        var entities = new List<Entity>();
        Entity make(string name, Transform transform)
        {
            var e = world.CreateEntity(name);
            world.Add(e, transform);
            entities.Add(e);
            return e;
        }
        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0, 1.7f, -5.2f), new Vector3(0, 1.6f, 0)));
        world.Add(camera, new Camera { FieldOfView = 55, ClearFlags = CameraClearFlags.SolidColor, BackgroundColor = new Vector3(0.01f, 0.012f, 0.03f), Exposure = 1.0f });   // 夜空
        var moon = make("Moon", Transform.LookingAt(new Vector3(4, 8, -3), Vector3.Zero));
        world.Add(moon, new DirectionalLight { Color = new Vector3(0.35f, 0.45f, 0.75f), Intensity = 0.2f });
        var stage = make("Stage", new Transform(new Vector3(0, 0.1f, 0.4f)) { Scale = new Vector3(6.0f, 0.2f, 1.2f) });
        world.Add(stage, new MeshRenderer(cube));
        var letters = make("Gather Letters", new Transform(new Vector3(0, 1.6f, 0)));
        world.Add(letters, new VisualEffect(assets.LoadVisualEffect(GatherLettersPath)) { Seed = 23 });
        text(LettersScenePath, SceneSerializer.Save(world, entities));
        database.Refresh();
    }

    // 5x7 の点の字 (見本で使う字だけ)
    private static readonly Dictionary<char, string[]> s_glyphs = new()
    {
        ['T'] = new[] { "11111", "00100", "00100", "00100", "00100", "00100", "00100" },
        ['S'] = new[] { "01111", "10000", "10000", "01110", "00001", "00001", "11110" },
        ['U'] = new[] { "10001", "10001", "10001", "10001", "10001", "10001", "01110" },
        ['M'] = new[] { "10001", "11011", "10101", "10101", "10001", "10001", "10001" },
        ['G'] = new[] { "01110", "10001", "10000", "10111", "10001", "10001", "01111" },
        ['I'] = new[] { "01110", "00100", "00100", "00100", "00100", "00100", "01110" },
        ['V'] = new[] { "10001", "10001", "10001", "10001", "10001", "01010", "00100" },
        ['F'] = new[] { "11111", "10000", "10000", "11110", "10000", "10000", "10000" },
        ['X'] = new[] { "10001", "10001", "01010", "00100", "01010", "10001", "10001" },
    };

    /// <summary>点の字の画像 (白 / 透明。1 マス = scale 画素、周りに 1 マスの余白)</summary>
    public static ImageBuffer DrawLetters(string word, int scale)
    {
        var cols = word.Length * 6 + 1;
        var image = new ImageBuffer(cols * scale, 9 * scale);
        for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++) image.SetPixel(x, y, 0, 0, 0, 0);
        for (int i = 0; i < word.Length; i++)
        {
            if (!s_glyphs.TryGetValue(char.ToUpperInvariant(word[i]), out var rows)) continue;
            for (int r = 0; r < 7; r++)
                for (int c = 0; c < 5; c++)
                {
                    if (rows[r][c] != '1') continue;
                    for (int y = 0; y < scale; y++)
                        for (int x = 0; x < scale; x++) image.SetPixel((1 + i * 6 + c) * scale + x, (1 + r) * scale + y, 1, 1, 1, 1);
                }
        }
        return image;
    }

    /// <summary>
    /// 字に集まるグラフ : Initialize = 字の点を Target に、色 = Tint。Update の Force = (Target - 位置) × Pull + 前の軸 × (Target - 位置) × Swirl × (1 - 歳) + カールノイズ × 0.4 × (1 - 歳)
    /// </summary>
    public static ShaderGraph CreateLettersGraph()
    {
        var g = VfxGraph.Create();
        var particle = g.Add("GetParticle", new Vector2(40, 40));
        var emitter  = g.Add("Emitter", new Vector2(40, 330));
        var points   = g.Add("PointCache", new Vector2(40, 560));
        points.Values["Texture"] = LettersPath;
        points.Values["Width"] = "4.8";
        var target   = g.Add("SetAttribute", new Vector2(320, 560));
        target.Values["Name"] = "Target";
        target.Values["Type"] = "Float3";
        target.Values["Stage"] = "Initialize";
        var tint     = g.Add("ColorParameter", new Vector2(320, 700));
        tint.Values["Name"] = "Tint";
        tint.Values["Default"] = "(0.45, 0.8, 1, 1)";
        var init     = g.Add("Initialize", new Vector2(560, 680));
        var get      = g.Add("GetAttribute", new Vector2(320, 40));
        get.Values["Name"] = "Target";
        get.Values["Type"] = "Float3";
        var toTarget = g.Add("Subtract", new Vector2(560, 60));
        var pull     = g.Add("FloatParameter", new Vector2(560, 200));
        pull.Values["Name"] = "Pull";
        pull.Values["Default"] = "9";
        pull.Values["Max"] = "30";
        var pullForce = g.Add("Multiply", new Vector2(780, 80));
        var around   = g.Add("Cross", new Vector2(560, 320));
        var swirl    = g.Add("FloatParameter", new Vector2(560, 450));
        swirl.Values["Name"] = "Swirl";
        swirl.Values["Default"] = "5";
        swirl.Values["Max"] = "20";
        var settle   = g.Add("Smoothstep", new Vector2(320, 250));
        settle.Values["Edge0"] = "0.05";
        settle.Values["Edge1"] = "0.5";
        var fade     = g.Add("Subtract", new Vector2(560, 250));
        fade.Values["A"] = "1";
        var swirlK   = g.Add("Multiply", new Vector2(780, 400));
        var swirlForce = g.Add("Multiply", new Vector2(980, 330));
        var curl     = g.Add("Curl", new Vector2(780, 520));
        curl.Values["Frequency"] = "0.8";
        var curlK    = g.Add("Multiply", new Vector2(980, 500));
        curlK.Values["B"] = "0.4";
        var curlForce = g.Add("Multiply", new Vector2(1160, 470));
        var sum1     = g.Add("Add", new Vector2(1160, 200));
        var sum2     = g.Add("Add", new Vector2(1340, 260));
        var update   = g.Add("Update", new Vector2(1520, 120));

        g.Connect(points.Id, "Position", target.Id, "Value");
        g.Connect(tint.Id, "RGBA", init.Id, "Color");
        g.Connect(get.Id, "XYZ", toTarget.Id, "A");
        g.Connect(particle.Id, "Position", toTarget.Id, "B");
        g.Connect(toTarget.Id, "Out", pullForce.Id, "A");
        g.Connect(pull.Id, "Value", pullForce.Id, "B");
        g.Connect(emitter.Id, "Forward", around.Id, "A");
        g.Connect(toTarget.Id, "Out", around.Id, "B");
        g.Connect(particle.Id, "AgeRatio", settle.Id, "In");
        g.Connect(settle.Id, "Out", fade.Id, "B");
        g.Connect(swirl.Id, "Value", swirlK.Id, "A");
        g.Connect(fade.Id, "Out", swirlK.Id, "B");
        g.Connect(around.Id, "Out", swirlForce.Id, "A");
        g.Connect(swirlK.Id, "Out", swirlForce.Id, "B");
        g.Connect(fade.Id, "Out", curlK.Id, "A");
        g.Connect(curl.Id, "Out", curlForce.Id, "A");
        g.Connect(curlK.Id, "Out", curlForce.Id, "B");
        g.Connect(pullForce.Id, "Out", sum1.Id, "A");
        g.Connect(swirlForce.Id, "Out", sum1.Id, "B");
        g.Connect(sum1.Id, "Out", sum2.Id, "A");
        g.Connect(curlForce.Id, "Out", sum2.Id, "B");
        g.Connect(sum2.Id, "Out", update.Id, "Force");
        return g;
    }

    /// <summary>字に集まる粒 (球の中から生まれ、グラフの力で字へ。抵抗で止まる。加算の丸)</summary>
    public static VisualEffectAsset CreateGatherLetters()
    {
        var asset = new VisualEffectAsset();
        asset.Parameters.Add(new VfxParameter { Name = "Tint", Type = VfxParameterType.Color, Value = new Vector4(0.45f, 0.8f, 1.0f, 1.0f) });
        asset.Parameters.Add(new VfxParameter { Name = "Pull", Type = VfxParameterType.Float, Value = new Vector4(9.0f, 0, 0, 0) });
        asset.Parameters.Add(new VfxParameter { Name = "Swirl", Type = VfxParameterType.Float, Value = new Vector4(5.0f, 0, 0, 0) });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Gather",
            Spawn = new VfxSpawn { Rate = 1600.0f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 3.0f, Direction = Vector3.UnitY, Spread = 180, Speed = new VfxFloat(0.2f, 1.0f),
                Lifetime = new VfxFloat(4.5f, 6.0f), Size = new VfxFloat(0.025f, 0.045f),
            },
            Update = new VfxUpdate
            {
                Drag = 2.6f,
                ColorOverLife = new VfxGradient((0.0f, new Vector4(1, 1, 1, 0)), (0.1f, Vector4.One), (0.85f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, Intensity = 1.2f },
            Custom = new VfxCustom { Graph = LettersGraphPath },
        });
        asset.Changed();
        return asset;
    }

    /// <summary>光を受ける煙 (Lit + 法線マップ。半透明で奥から描く)</summary>
    public static VisualEffectAsset CreateLitSmoke()
    {
        var asset = new VisualEffectAsset();
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Smoke",
            Spawn = new VfxSpawn { Rate = 9.0f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Disc, Radius = 0.25f, Direction = Vector3.UnitY, Spread = 12,
                Speed = new VfxFloat(0.35f, 0.6f), Lifetime = new VfxFloat(4.5f, 6.0f), Size = new VfxFloat(0.32f, 0.48f),
                Color = new Vector4(0.82f, 0.82f, 0.85f, 0.85f), Rotation = new VfxFloat(0, 360), AngularVelocity = new VfxFloat(-15, 15),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0.12f, 0.12f, 0), Drag = 0.25f, NoiseStrength = 0.35f, NoiseFrequency = 0.6f, NoiseScroll = 0.25f,
                SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0.0f, 0.5f), (1.0f, 2.2f)),
                ColorOverLife = new VfxGradient((0.0f, new Vector4(1, 1, 1, 0)), (0.15f, Vector4.One), (0.7f, new Vector4(1, 1, 1, 0.7f)), (1.0f, new Vector4(1, 1, 1, 0))),
            },
            Render = new VfxRender
            {
                Texture = SmokePath, Columns = 2, Rows = 2, RandomStartFrame = true, Blend = VfxBlend.Alpha, Facing = VfxFacing.Camera, SoftDistance = 0.4f,
                Lighting = VfxLighting.Lit, NormalMap = SmokeNormalPath, LightWrap = 0.5f,
            },
        });
        asset.Changed();
        return asset;
    }

    /// <summary>衝撃波 : 2 秒ごとに歪みの輪が広がる + 光 + 陽炎</summary>
    public static VisualEffectAsset CreateShockwave()
    {
        var asset = new VisualEffectAsset();
        VfxSpawn pulse() => new() { Rate = 0, Duration = 2.0f, Loop = true, Bursts = { new VfxBurst { Time = 0.1f, Count = 1 } } };
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Wave",
            Spawn = pulse(),
            Initialize = new VfxInitialize { Shape = VfxShape.Point, Speed = 0.0f, Lifetime = 0.9f, Size = 3.2f, Color = new Vector4(1, 1, 1, 1) },
            Update = new VfxUpdate
            {
                SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0.0f, 0.05f), (1.0f, 1.0f)),
                ColorOverLife = new VfxGradient((0.0f, Vector4.One), (0.6f, new Vector4(1, 1, 1, 0.7f)), (1.0f, new Vector4(1, 1, 1, 0))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Ring, Blend = VfxBlend.Distortion, DistortionStrength = 0.45f, Facing = VfxFacing.Camera, SoftDistance = 0.0f },
        });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Ground Ring",
            Spawn = pulse(),
            Initialize = new VfxInitialize { Shape = VfxShape.Point, Speed = 0.0f, Lifetime = 0.9f, Size = 3.2f, Color = new Vector4(1.0f, 0.55f, 0.25f, 0.5f) },
            Update = new VfxUpdate
            {
                SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0.0f, 0.05f), (1.0f, 1.0f)),
                ColorOverLife = VfxGradient.FadeOut(),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Ring, Blend = VfxBlend.Additive, Facing = VfxFacing.Horizontal, SoftDistance = 0.0f, Intensity = 3.0f },
        });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Flash",
            Spawn = pulse(),
            Initialize = new VfxInitialize { Shape = VfxShape.Point, Speed = 0.0f, Lifetime = 0.3f, Size = 1.4f, Color = new Vector4(1.0f, 0.7f, 0.4f, 1.0f) },
            Update = new VfxUpdate { ColorOverLife = VfxGradient.FadeOut() },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, SoftDistance = 0.1f, Intensity = 4.0f },
        });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Heat Haze",
            Spawn = new VfxSpawn { Rate = 6.0f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Disc, Radius = 0.3f, Direction = Vector3.UnitY, Spread = 5, Speed = new VfxFloat(0.4f, 0.6f),
                Lifetime = new VfxFloat(1.2f, 1.6f), Size = new VfxFloat(0.6f, 0.8f), Color = new Vector4(1, 1, 1, 1),
            },
            Update = new VfxUpdate { ColorOverLife = new VfxGradient((0.0f, new Vector4(1, 1, 1, 0)), (0.3f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))) },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Distortion, DistortionStrength = 0.15f, Facing = VfxFacing.Camera, SoftDistance = 0.2f },
        });
        asset.Changed();
        return asset;
    }

    /// <summary>光の玉 (Render.Shader = ParticleGlow.shadergraph.json)</summary>
    public static VisualEffectAsset CreateMagicOrbs()
    {
        var asset = new VisualEffectAsset();
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Orbs",
            Spawn = new VfxSpawn { Rate = 14.0f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 0.5f, Direction = Vector3.UnitY, Spread = 180, Speed = new VfxFloat(0.05f, 0.25f),
                Lifetime = new VfxFloat(1.8f, 2.8f), Size = new VfxFloat(0.12f, 0.24f),
                Color = new Vector4(0.35f, 0.75f, 2.0f, 1.0f), Color2 = new VfxColor(new Vector4(1.8f, 0.45f, 1.4f, 1.0f)),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, 0.15f, 0), NoiseStrength = 0.6f, NoiseFrequency = 1.0f,
                ColorOverLife = new VfxGradient((0.0f, new Vector4(1, 1, 1, 0)), (0.2f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, SoftDistance = 0.1f, Shader = GlowGraphPath },
        });
        asset.Changed();
        return asset;
    }

    /// <summary>
    /// 粒の ShaderGraph : 光 = 粒の色 × (1 + 0.35 sin(時間 × 6 + 乱数 × 2π)) × (1 - 中心からの距離)^2 × Brightness、a = 形 × 粒の a
    /// </summary>
    public static ShaderGraph CreateGlowGraph()
    {
        var g = new ShaderGraph();
        var output = g.Add("Output", new Vector2(980, 120));
        output.Values["Lighting"] = "Unlit";
        output.Values["Queue"] = "Transparent";
        output.Values["Blend"] = "Additive";
        output.Values["BaseColor"] = "(0, 0, 0)";
        var particle = g.Add("Particle", new Vector2(40, 60));
        var time = g.Add("Time", new Vector2(40, 360));
        var brightness = g.Add("FloatParameter", new Vector2(520, 380));
        brightness.Values["Name"] = "Brightness";
        brightness.Values["Default"] = "3";
        ShaderGraphNode op(string type, Vector2 at, string? b = null)
        {
            var n = g.Add(type, at);
            if (b != null) n.Values["B"] = b;
            return n;
        }
        var length = g.Add("Length", new Vector2(260, 220));
        g.Connect(particle.Id, "Corner", length.Id, "In");
        var oneMinus = op("OneMinus", new Vector2(420, 220));
        g.Connect(length.Id, "Out", oneMinus.Id, "In");
        var saturate = op("Saturate", new Vector2(560, 220));
        g.Connect(oneMinus.Id, "Out", saturate.Id, "In");
        var shape = op("Power", new Vector2(700, 220), "2");
        g.Connect(saturate.Id, "Out", shape.Id, "A");
        var speed = op("Multiply", new Vector2(220, 360), "6");
        g.Connect(time.Id, "Time", speed.Id, "A");
        var phase = op("Multiply", new Vector2(220, 460), "6.2832");
        g.Connect(particle.Id, "Random", phase.Id, "A");
        var sum = op("Add", new Vector2(380, 400));
        g.Connect(speed.Id, "Out", sum.Id, "A");
        g.Connect(phase.Id, "Out", sum.Id, "B");
        var sine = op("Sine", new Vector2(500, 460));
        g.Connect(sum.Id, "Out", sine.Id, "In");
        var amp = op("Multiply", new Vector2(620, 460), "0.35");
        g.Connect(sine.Id, "Out", amp.Id, "A");
        var pulse = op("Add", new Vector2(740, 460), "1");
        g.Connect(amp.Id, "Out", pulse.Id, "A");
        var color = op("Multiply", new Vector2(380, 60));
        g.Connect(particle.Id, "RGB", color.Id, "A");
        g.Connect(pulse.Id, "Out", color.Id, "B");
        var shaped = op("Multiply", new Vector2(820, 60));
        g.Connect(color.Id, "Out", shaped.Id, "A");
        g.Connect(shape.Id, "Out", shaped.Id, "B");
        var bright = op("Multiply", new Vector2(860, 300));
        g.Connect(shaped.Id, "Out", bright.Id, "A");
        g.Connect(brightness.Id, "Value", bright.Id, "B");
        g.Connect(bright.Id, "Out", output.Id, "Emission");
        var alpha = op("Multiply", new Vector2(820, 220));
        g.Connect(shape.Id, "Out", alpha.Id, "A");
        g.Connect(particle.Id, "Alpha", alpha.Id, "B");
        g.Connect(alpha.Id, "Out", output.Id, "Alpha");
        return g;
    }

    // 煙の 4 コマ (64x64 x 2x2)。形 = いくつかの丸の高さの重なり (コマごとに違う)。法線 = 高さの傾き (rg)、a = 形
    private static (ImageBuffer Shape, ImageBuffer Normal) drawSmoke()
    {
        const int size = 64;
        var shape = new ImageBuffer(size * 2, size * 2);
        var normal = new ImageBuffer(size * 2, size * 2);
        for (int frame = 0; frame < 4; frame++)
        {
            var ox = (frame % 2) * size;
            var oy = (frame / 2) * size;
            var blobs = new (float X, float Y, float R)[7];
            var seed = (uint)(frame * 7919 + 17);
            float next() { seed = seed * 1664525u + 1013904223u; return (seed >> 8) * (1.0f / 16777216.0f); }
            for (int i = 0; i < blobs.Length; i++)
            {
                var a = next() * MathF.PI * 2.0f;
                var d = i == 0 ? 0.0f : 0.18f + next() * 0.22f;
                blobs[i] = (MathF.Cos(a) * d, MathF.Sin(a) * d, i == 0 ? 0.5f : 0.22f + next() * 0.16f);
            }
            float height(float u, float v)
            {
                var h = 0.0f;
                foreach (var b in blobs)
                {
                    var dx = (u - b.X) / b.R;
                    var dy = (v - b.Y) / b.R;
                    var q = 1.0f - (dx * dx + dy * dy);
                    if (q > 0.0f) h = MathF.Max(h, MathF.Sqrt(q) * b.R * 2.0f);
                }
                // 細かい凸凹
                h += 0.035f * MathF.Sin(u * 23.0f + frame) * MathF.Sin(v * 19.0f - frame * 1.3f) * MathF.Min(1.0f, h * 4.0f);
                // 四角の端で 0 にする
                var edge = Math.Clamp((1.0f - MathF.Max(MathF.Abs(u), MathF.Abs(v))) * 6.0f, 0.0f, 1.0f);
                return MathF.Max(0.0f, h) * edge;
            }
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    var u = (x + 0.5f) / size * 2.0f - 1.0f;
                    var v = 1.0f - (y + 0.5f) / size * 2.0f;   // 上 = +
                    var h = height(u, v);
                    var alpha = Math.Clamp(h * 3.2f, 0.0f, 1.0f);
                    alpha = alpha * alpha * (3.0f - 2.0f * alpha);
                    var e = 2.0f / size;
                    var dx = (height(u + e, v) - height(u - e, v)) / (2.0f * e);
                    var dy = (height(u, v + e) - height(u, v - e)) / (2.0f * e);
                    var n = Vector3.Normalize(new Vector3(-dx * 1.6f, -dy * 1.6f, 1.0f));
                    var shade = Math.Clamp(0.85f + h * 0.3f, 0.0f, 1.0f);
                    shape.SetPixel(ox + x, oy + y, shade, shade, shade, alpha);
                    normal.SetPixel(ox + x, oy + y, n.X * 0.5f + 0.5f, n.Y * 0.5f + 0.5f, n.Z * 0.5f + 0.5f, alpha);
                }
            }
        }
        return (shape, normal);
    }

    // ---------------------------------------------------------------------
    // v5.3 VX3 : 剣の軌跡 / 電撃のビーム / 破片 と、その見本のシーン
    // ---------------------------------------------------------------------
    private static void writeTrailBeam(AssetDatabase database, AssetManager assets, Action<string, string> text, List<string> written)
    {
        text(SwordTrailPath, CreateSwordTrail().ToJson());
        text(LightningPath, CreateLightning().ToJson());
        text(DebrisPath, CreateDebris().ToJson());
        database.Refresh();
        foreach (var path in new[] { SwordTrailPath, LightningPath, DebrisPath }) assets.ReloadVisualEffect(path);

        var world = new World();
        var cube = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cube));
        var cylinder = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cylinder));
        var plane = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Plane));
        var sphere = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Sphere));
        var entities = new List<Entity>();
        Entity make(string name, Transform transform, Entity parent = default)
        {
            var e = world.CreateEntity(name);
            if (!parent.IsNull) transform.Parent = parent;
            world.Add(e, transform);
            entities.Add(e);
            return e;
        }
        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0, 2.0f, -4.6f), new Vector3(0, 0.8f, 0.3f)));
        world.Add(camera, new Camera { FieldOfView = 55, ClearFlags = CameraClearFlags.SolidColor, BackgroundColor = new Vector3(0.015f, 0.02f, 0.05f), Exposure = 0.9f });
        var moon = make("Moon", Transform.LookingAt(new Vector3(-5, 9, -6), Vector3.Zero));
        world.Add(moon, new DirectionalLight { Color = new Vector3(0.5f, 0.6f, 0.9f), Intensity = 0.35f });
        var ground = make("Ground", new Transform(Vector3.Zero) { Scale = new Vector3(30, 1, 30) });
        world.Add(ground, new MeshRenderer(plane));

        // 剣 : 柄 (VfxSwing で振る) → 刃 (箱) と軌跡 (刃の真ん中。帯の横 = Z 軸 = 刃の向き、幅 = 刃の半分)
        var pivot = make("Sword Pivot", new Transform(new Vector3(-1.4f, 1.1f, 0.2f)));
        var hilt = make("Hilt", new Transform(new Vector3(0, 0, 0.05f)) { Scale = new Vector3(0.05f, 0.05f, 0.2f) }, pivot);
        world.Add(hilt, new MeshRenderer(cylinder));
        var blade = make("Blade", new Transform(new Vector3(0, 0, 0.62f)) { Scale = new Vector3(0.06f, 0.015f, 0.9f) }, pivot);
        world.Add(blade, new MeshRenderer(cube));
        var trail = make("Sword Trail", new Transform(new Vector3(0, 0, 0.67f)), pivot);
        world.Add(trail, new VisualEffect(assets.LoadVisualEffect(SwordTrailPath)) { Seed = 3 });

        // テスラコイル : 柱の上から地面の点へ電撃 (VfxLightning が Target を動かす)
        var coil = make("Tesla Coil", new Transform(new Vector3(1.6f, 0.9f, 1.4f)) { Scale = new Vector3(0.18f, 0.9f, 0.18f) });
        world.Add(coil, new MeshRenderer(cylinder));
        var top = make("Coil Top", new Transform(new Vector3(1.6f, 1.9f, 1.4f)) { Scale = new Vector3(0.32f) });
        world.Add(top, new MeshRenderer(sphere));
        var bolt = make("Lightning", new Transform(new Vector3(1.6f, 1.9f, 1.4f)));
        world.Add(bolt, new VisualEffect(assets.LoadVisualEffect(LightningPath)) { Seed = 5 });
        var strike = make("Strike Point", new Transform(new Vector3(1.6f, 0.02f, 0.4f)));
        world.Add(strike, new PointLight { Color = new Vector3(0.45f, 0.6f, 1.0f), Intensity = 3.0f, Range = 3.0f });

        // 破片 : 2 秒ごとに箱の破片が飛び散る (不透明の Mesh。地面 (深度) で跳ねる)
        var debris = make("Debris", new Transform(new Vector3(0.2f, 0.3f, 1.6f)));
        world.Add(debris, new VisualEffect(assets.LoadVisualEffect(DebrisPath)) { Seed = 9 });
        var pedestal = make("Pedestal", new Transform(new Vector3(0.2f, 0.1f, 1.6f)) { Scale = new Vector3(0.5f, 0.2f, 0.5f) });
        world.Add(pedestal, new MeshRenderer(cube));

        var scene = JsonNode.Parse(SceneSerializer.Save(world, entities))!;
        foreach (var e in scene["entities"]!.AsArray())
        {
            var name = e?["name"]?.GetValue<string>();
            if (name == "Sword Pivot") e!["components"]!.AsArray().Add(new JsonObject { ["type"] = SwingType, ["Speed"] = 0.45f, ["Angle"] = 100.0f, ["Tilt"] = 20.0f });
            if (name == "Lightning")
                e!["components"]!.AsArray().Add(new JsonObject
                {
                    ["type"] = LightningType, ["Center"] = new JsonArray(1.6f, 0.02f, 0.4f), ["Radius"] = 1.1f, ["Speed"] = 0.15f,
                });
        }
        text(TrailScenePath, scene.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

        // スクリプト : プロジェクトの Scripts へ (同じ中身なら書かない : 書くとスクリプトのビルドが走るので)
        var scriptFile = Path.Combine(database.ProjectRoot, Script);
        var scriptText = ScriptText;
        if (Directory.Exists(Path.GetDirectoryName(scriptFile)) && scriptText.Length > 0 && (!File.Exists(scriptFile) || File.ReadAllText(scriptFile) != scriptText))
        {
            File.WriteAllText(scriptFile, scriptText, new UTF8Encoding(false));
            written.Add(Script);
        }
        database.Refresh();
    }

    /// <summary>見本のスクリプトの中身 (エディターに埋め込んだ Project/Scripts/VfxDemo.cs)</summary>
    public static string ScriptText
    {
        get
        {
            using var stream = typeof(VfxSamples).Assembly.GetManifestResourceStream("Samples/VfxDemo.cs");
            if (stream == null) return "";
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }

    /// <summary>剣の軌跡 (Ribbon + 火花)</summary>
    public static VisualEffectAsset CreateSwordTrail()
    {
        var asset = new VisualEffectAsset();
        asset.Parameters.Add(new VfxParameter { Name = "TrailColor", Type = VfxParameterType.Color, Value = new Vector4(1.2f, 1.6f, 3.0f, 1.0f) });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Trail",
            Spawn = new VfxSpawn { Rate = 0.0f, PerDistance = 40.0f },
            Initialize = new VfxInitialize { Shape = VfxShape.Point, Speed = 0.0f, Lifetime = 0.28f, Size = 0.45f, Color = new VfxColor { Param = "TrailColor", Value = Vector4.One } },
            Update = new VfxUpdate
            {
                ColorOverLife = new VfxGradient((0, new Vector4(1.4f, 1.4f, 1.4f, 0.9f)), (0.35f, new Vector4(1, 1, 1, 0.55f)), (1, new Vector4(0.6f, 0.5f, 1.0f, 0))),
            },
            Render = new VfxRender { Type = VfxRenderType.Ribbon, RibbonFacing = VfxRibbonFacing.EmitterZ, Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, SoftDistance = 0.0f },
        });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Sparks",
            Spawn = new VfxSpawn { Rate = 0.0f, PerDistance = 5.0f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Box, BoxSize = new Vector3(0.01f, 0.01f, 0.45f), Direction = Vector3.UnitY, Spread = 60.0f, Speed = new VfxFloat(0.3f, 1.2f), Lifetime = new VfxFloat(0.3f, 0.6f),
                Size = new VfxFloat(0.008f, 0.016f), Color = new VfxColor(new Vector4(2.0f, 2.4f, 4.0f, 1.0f)),
            },
            Update = new VfxUpdate { Gravity = new VfxVector3(new Vector3(0, -3.0f, 0)), Drag = 1.0f, ColorOverLife = VfxGradient.FadeOut() },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive, Facing = VfxFacing.Velocity, StretchScale = 0.04f },
        });
        return asset;
    }

    /// <summary>電撃のビーム (太い Bolt + 細い Branch + 根元の Glow)。終わりの点 = パラメーター Target (World)</summary>
    public static VisualEffectAsset CreateLightning()
    {
        var asset = new VisualEffectAsset();
        asset.Parameters.Add(new VfxParameter { Name = "Target", Type = VfxParameterType.Vector3, Value = new Vector4(0.0f, 0.0f, 2.0f, 0.0f) });
        asset.Parameters.Add(new VfxParameter { Name = "BoltColor", Type = VfxParameterType.Color, Value = new Vector4(1.5f, 2.3f, 6.0f, 1.0f) });
        VfxEmitter beam(string name, float rate, int segments, float jitter, float size, float lifeMin, float lifeMax, float alpha) => new()
        {
            Name = name,
            Spawn = new VfxSpawn { Rate = rate },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Beam, BeamEnd = new VfxVector3 { Param = "Target", Value = new Vector3(0, 0, 2) }, BeamSpace = VfxBeamSpace.World,
                BeamSegments = segments, BeamJitter = jitter, Speed = 0.0f, Lifetime = new VfxFloat(lifeMin, lifeMax), Size = size,
                Color = new VfxColor { Param = "BoltColor", Value = Vector4.One },
            },
            Update = new VfxUpdate { ColorOverLife = new VfxGradient((0, new Vector4(1, 1, 1, alpha)), (1, new Vector4(0.6f, 0.7f, 1.0f, 0.0f))) },
            Render = new VfxRender { Type = VfxRenderType.Ribbon, Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, SoftDistance = 0.0f },
        };
        asset.Emitters.Add(beam("Bolt", 14.0f, 20, 0.22f, 0.035f, 0.07f, 0.12f, 1.0f));
        asset.Emitters.Add(beam("Branch", 9.0f, 12, 0.45f, 0.014f, 0.04f, 0.07f, 0.7f));
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Glow",
            Spawn = new VfxSpawn { Rate = 24.0f },
            Initialize = new VfxInitialize { Shape = VfxShape.Sphere, Radius = 0.05f, Speed = 0.0f, Lifetime = new VfxFloat(0.15f, 0.25f), Size = new VfxFloat(0.22f, 0.34f), Color = new VfxColor(new Vector4(0.5f, 0.8f, 2.0f, 0.6f)) },
            Update = new VfxUpdate { ColorOverLife = VfxGradient.FadeOut() },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Additive, SoftDistance = 0.1f },
        });
        return asset;
    }

    /// <summary>破片 (Mesh の粒 : builtin:Cube。2 秒ごとに 24 個)</summary>
    public static VisualEffectAsset CreateDebris()
    {
        var asset = new VisualEffectAsset();
        var debris = VfxEditor.CreateTemplate("Debris");
        debris.Initialize.Direction = Vector3.UnitY;
        debris.Initialize.VelocityMode = VfxVelocityMode.Direction;
        debris.Initialize.Spread = 50.0f;
        debris.Initialize.Speed = new VfxFloat(2.5f, 4.5f);
        asset.Emitters.Add(debris);
        return asset;
    }

    /// <summary>焚き火のアセット (エミッター 4 つ)</summary>
    public static VisualEffectAsset CreateCampfire()
    {
        var asset = new VisualEffectAsset();
        asset.Parameters.Add(new VfxParameter { Name = "Intensity", Type = VfxParameterType.Float, Value = new Vector4(1, 0, 0, 0) });
        asset.Parameters.Add(new VfxParameter { Name = "FlameColor", Type = VfxParameterType.Color, Value = new Vector4(2.6f, 1.25f, 0.45f, 1.0f) });

        // 炎 : シートの 16 コマを寿命の間に 1 回 (前後のコマを混ぜる)。縦のまま Y 軸の周りだけカメラを向く
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Flames",
            Spawn = new VfxSpawn { Rate = VfxFloat.FromParam("Intensity", 34, 34) },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Disc, Radius = 0.2f, Direction = Vector3.UnitY, Spread = 6,
                Speed = new VfxFloat(0.55f, 0.95f), Lifetime = new VfxFloat(0.55f, 0.85f),
                Size = new VfxFloat(0.2f, 0.32f), AspectRatio = 1.4f,
                Color = new VfxColor { Param = "FlameColor", Value = new Vector4(2.6f, 1.25f, 0.45f, 1.0f) },
                Rotation = new VfxFloat(-8, 8),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, 0.6f, 0), Drag = 0.8f,
                NoiseStrength = 1.4f, NoiseFrequency = 1.8f, NoiseScroll = 1.2f,
                SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0.0f, 0.55f), (0.3f, 1.0f), (1.0f, 0.25f)),
                ColorOverLife = new VfxGradient(
                    (0.0f, new Vector4(1.0f, 1.0f, 1.0f, 0.0f)), (0.12f, new Vector4(1.0f, 1.0f, 1.0f, 1.0f)),
                    (0.6f, new Vector4(1.0f, 0.7f, 0.45f, 0.85f)), (1.0f, new Vector4(0.7f, 0.25f, 0.12f, 0.0f))),
            },
            Render = new VfxRender
            {
                Texture = FlamePath, Columns = 4, Rows = 4, FlipbookMode = VfxFlipbookMode.OverLife, FlipbookRate = 1, RandomStartFrame = false, FrameBlend = true,
                Blend = VfxBlend.Additive, Facing = VfxFacing.Vertical, SoftDistance = 0.2f,
            },
        });

        // 火の粉 : 細い光の筋。上へ浮かんで渦に流れる
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Embers",
            Spawn = new VfxSpawn { Rate = VfxFloat.FromParam("Intensity", 9, 9) },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Disc, Radius = 0.25f, Direction = Vector3.UnitY, Spread = 22,
                Speed = new VfxFloat(0.9f, 2.0f), Lifetime = new VfxFloat(1.4f, 2.8f), Size = new VfxFloat(0.008f, 0.016f),
                Color = new Vector4(4.0f, 1.6f, 0.35f, 1.0f), Color2 = new VfxColor(new Vector4(3.0f, 0.9f, 0.2f, 1.0f)),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, 0.35f, 0), Drag = 0.7f, NoiseStrength = 3.0f, NoiseFrequency = 1.3f, NoiseScroll = 0.6f,
                ColorOverLife = new VfxGradient((0.0f, Vector4.One), (0.7f, new Vector4(1.0f, 0.8f, 0.6f, 1.0f)), (1.0f, new Vector4(0.6f, 0.2f, 0.1f, 0.0f))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive, Facing = VfxFacing.Velocity, StretchScale = 0.035f, SoftDistance = 0 },
        });

        // 煙 : 半透明 (奥から順に描く)。広がりながら回って薄くなる
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Smoke",
            Spawn = new VfxSpawn { Rate = VfxFloat.FromParam("Intensity", 5, 5), Delay = 0.4f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Disc, Radius = 0.15f, Direction = Vector3.UnitY, Spread = 10,
                Speed = new VfxFloat(0.45f, 0.7f), Lifetime = new VfxFloat(3.2f, 4.2f), Size = new VfxFloat(0.25f, 0.4f),
                Color = new Vector4(0.16f, 0.15f, 0.14f, 0.45f),
                Rotation = new VfxFloat(0, 360), AngularVelocity = new VfxFloat(-25, 25),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0.15f, 0.25f, 0), Drag = 0.35f, NoiseStrength = 0.5f, NoiseFrequency = 0.8f, NoiseScroll = 0.3f,
                SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0.0f, 0.6f), (1.0f, 2.6f)),
                ColorOverLife = new VfxGradient((0.0f, new Vector4(1, 1, 1, 0)), (0.2f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Alpha, Facing = VfxFacing.Camera, SoftDistance = 0.5f },
        });

        // はぜる : 4.6 秒のループの中で 2 回、火花を一度に出す (重力で落ちて地面で跳ねる)
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Sparks",
            Spawn = new VfxSpawn
            {
                Rate = 0, Duration = 4.6f, Loop = true,
                Bursts = { new VfxBurst { Time = 1.0f, Count = new VfxFloat(6, 12) }, new VfxBurst { Time = 3.2f, Count = new VfxFloat(4, 8), Cycles = 2, Interval = 0.25f } },
            },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 0.08f, Direction = Vector3.UnitY, Spread = 35,
                Speed = new VfxFloat(1.8f, 3.6f), Lifetime = new VfxFloat(0.6f, 1.1f), Size = new VfxFloat(0.01f, 0.018f),
                Color = new Vector4(5.0f, 2.4f, 0.6f, 1.0f),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, -5.0f, 0), Drag = 0.3f, Collision = VfxCollisionMode.Bounce, Restitution = 0.35f,
                ColorOverLife = new VfxGradient((0.0f, Vector4.One), (1.0f, new Vector4(0.8f, 0.3f, 0.1f, 0.0f))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive, Facing = VfxFacing.Velocity, StretchScale = 0.03f, SoftDistance = 0 },
        });
        asset.Changed();
        return asset;
    }

    // 1 コマの炎 (64x64)。下が太く上へ細くなる涙の形を、コマごとに違う揺れで歪める。色は白 (色は VFX の Color で付ける)、明るさ = 芯ほど強い
    private static void drawFlame(ImageBuffer image, int ox, int oy, int frame)
    {
        const int size = 64;
        var phase = frame / 16.0f * MathF.PI * 2.0f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                var u = (x + 0.5f) / size * 2.0f - 1.0f;          // -1〜1
                var v = 1.0f - (y + 0.5f) / size;                 // 0 (下) 〜 1 (上)
                // 揺れ : 上ほど大きく横へずれる (2 つの波)
                var sway = (MathF.Sin(v * 5.0f + phase) * 0.18f + MathF.Sin(v * 11.0f - phase * 2.0f) * 0.07f) * v;
                var uu = u - sway;
                // 涙の形の幅 (下は丸く、上は細い)
                var width = 0.62f * MathF.Pow(MathF.Max(0.0f, 1.0f - v), 0.75f) * MathF.Min(1.0f, v * 4.0f + 0.35f);
                var d = width > 1e-4f ? MathF.Abs(uu) / width : 2.0f;
                var body = Math.Clamp(1.0f - d, 0.0f, 1.0f);
                // 上の端で舌のように切れる
                var tongue = 0.5f + 0.5f * MathF.Sin(uu * 9.0f + phase * 1.5f + v * 6.0f);
                var top = Math.Clamp((0.92f - v) * 6.0f + tongue * 0.6f - 0.3f, 0.0f, 1.0f);
                var alpha = MathF.Pow(body, 0.7f) * top;
                var core = MathF.Pow(body, 2.0f) * Math.Clamp(1.2f - v * 1.4f, 0.0f, 1.0f);
                var c = Math.Clamp(0.55f + core * 0.45f, 0.0f, 1.0f);
                image.SetPixel(ox + x, oy + y, c, c, c, Math.Clamp(alpha, 0.0f, 1.0f));
            }
        }
    }
}
