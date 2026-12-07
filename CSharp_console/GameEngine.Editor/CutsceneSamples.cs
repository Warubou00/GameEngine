using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace GameEngine.Editor;

// ==========================================================================
// カットシーンの見本 (v4.0。Assets > Create Cutscene Samples)。素材はコードで作る (外部の素材を使わない)
//   Assets/Samples/Cutscenes :
//     Opening.cutscene.json (12 秒) : ロボット (Hero) が古い扉へ歩く → 途中でアップのショット → 扉が開き、光 (Spark。Spawn の役) が上がる
//       役 : Hero (Transform / Animation = 歩き → 走りへクロスフェード / Events) / Door (Transform) / Spark (Spawn : Spark.prefab.json) /
//            Sun (Property : DirectionalLight.Intensity) / Cam A / Cam B
//       全体 : Camera Cuts / Shots (Shot_Closeup) / Fade (黒から出て、黒へ) / Subtitles / Events / Audio (Chime.wav)
//     Shot_Closeup.cutscene.json (4 秒) : Cam Close が近づく (Transform + Property : Camera.FieldOfView) / 字幕 / イベント
//     Spark.prefab.json / Chime.wav (コードで作る音)
//     v5.0 : RobotWalk.wav / RobotRun.wav (Hero の役の Audio トラック。3D で、ロボットの位置から足音) / SparkHum.wav (Spark の役。3D、フェード)
//     v6.0 VX9 : DoorDust.vfx.json (扉が開く時の砂ぼこり) / LightMotes.vfx.json (上がる光についていく光の粒)。
//       Opening の役 Door Dust / Light Motes (シーンの物。名前でつなぐ) に VFX トラック。Light Motes は Transform トラックで Spark と同じ道を上がる
//   Assets/Scenes/cutscene_demo.scene.json : 地面 / 太陽 / ロボット (Robot.skl.fbx の骨と部品) / 扉 / カメラ 4 台 (ゲームのカメラ + カット用 3 台は無効) /
//     Director (CutscenePlayer : Opening、CutsceneDemo)
//   Scripts/CutsceneDemo.cs : イベントをログに出す / Space で飛ばす / R で最初から (正本は Project/Scripts。エディターに埋め込んで写す)
// ==========================================================================
internal static class CutsceneSamples
{
    public const string Folder = "Assets/Samples/Cutscenes";
    public const string ScenePath = "Assets/Scenes/cutscene_demo.scene.json";
    public const string OpeningPath = Folder + "/Opening.cutscene.json";
    public const string ShotPath = Folder + "/Shot_Closeup.cutscene.json";
    public const string PrefabPath = Folder + "/Spark.prefab.json";
    public const string ChimePath = Folder + "/Chime.wav";
    public const string WalkPath = Folder + "/RobotWalk.wav";   // v5.0
    public const string RunPath = Folder + "/RobotRun.wav";
    public const string HumPath = Folder + "/SparkHum.wav";
    public const string DustPath = Folder + "/DoorDust.vfx.json";      // v6.0 VX9
    public const string MotesPath = Folder + "/LightMotes.vfx.json";
    public const string Script = "Scripts/CutsceneDemo.cs";   // プロジェクトのフォルダから
    public const string DemoType = "GameEngine_console.CutsceneDemo";
    public const float FrameRate = 30;

    /// <summary>見本を書く (ある物も書き直す。スクリプトは同じ中身なら書かない)。戻り値 = 書いたファイルのパス</summary>
    public static List<string> Write(AssetDatabase database, AssetManager assets)
    {
        var written = new List<string>();
        Directory.CreateDirectory(database.FullPath(Folder));
        void text(string assetPath, string content)
        {
            assets.NoteOwnWrite(database.FullPath(assetPath));
            File.WriteAllText(database.FullPath(assetPath), content, new UTF8Encoding(false));
            written.Add(assetPath);
        }
        // 骨の見本 (Robot) が無ければ作る
        if (!File.Exists(database.FullPath($"{FbxSamples.Folder}/Robot.skl.fbx")))
        {
            FbxSamples.WriteAll(database.FullPath(FbxSamples.Folder));
            database.Refresh();
        }

        // 音 : 鐘のような音 (880 Hz + 倍音、0.9 秒で消える。16 bit / 44.1 kHz / モノ)
        File.WriteAllBytes(database.FullPath(ChimePath), chime());
        written.Add(ChimePath);
        // v5.0 : 3D の音 (ロボットの足音 : 歩き 0.5 秒ごと 5 秒 / 走り 0.3 秒ごと 4 秒、光のうなり 5 秒)
        foreach (var (path, data) in new[] { (WalkPath, SampleSounds.RobotSteps(5, 0.5f)), (RunPath, SampleSounds.RobotSteps(4, 0.3f)), (HumPath, SampleSounds.Hum(5)) })
        {
            assets.NoteOwnWrite(database.FullPath(path));
            File.WriteAllBytes(database.FullPath(path), SampleSounds.Wav(data, 1, SampleSounds.LowRate));
            written.Add(path);
        }

        // v6.0 VX9 : 扉の砂ぼこり / 光の粒
        text(DustPath, CreateDoorDust().ToJson());
        text(MotesPath, CreateLightMotes().ToJson());
        database.Refresh();
        assets.ReloadVisualEffect(DustPath);
        assets.ReloadVisualEffect(MotesPath);

        // 物は作業用の World で作り、シーン / プレハブの JSON にする (エンジンの World は触らない)
        var world = new World();
        var cube = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cube));
        var sphere = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Sphere));
        var plane = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Plane));

        // Spark のプレハブ
        var spark = world.CreateEntity("Spark");
        world.Add(spark, new Transform(Vector3.Zero) { Scale = new Vector3(0.35f) });
        world.Add(spark, new MeshRenderer(sphere));
        world.Add(spark, new PointLight { Color = new Vector3(1f, 0.8f, 0.4f), Intensity = 6, Range = 6 });
        text(PrefabPath, SceneSerializer.Save(world, new List<Entity> { spark }));
        world.DestroyEntity(spark);

        // シーン
        var entities = new List<Entity>();
        Entity make(string name, Transform transform)
        {
            var e = world.CreateEntity(name);
            world.Add(e, transform);
            entities.Add(e);
            return e;
        }
        var mainCam = make("Main Camera", Transform.LookingAt(new Vector3(0, 4, -11), new Vector3(0, 1, 2)));
        world.Add(mainCam, new Camera());
        var sun = make("Sun", Transform.LookingAt(new Vector3(4, 8, -3), Vector3.Zero));
        world.Add(sun, new DirectionalLight { Color = new Vector3(1f, 0.95f, 0.88f), Intensity = 1.2f });
        var ground = make("Ground", new Transform(Vector3.Zero) { Scale = new Vector3(20, 1, 20) });
        world.Add(ground, new MeshRenderer(plane));
        var door = make("Door", new Transform(new Vector3(0, 1.2f, 6)) { Scale = new Vector3(1.6f, 2.4f, 0.2f) });
        world.Add(door, new MeshRenderer(cube));
        var frameL = make("Door Frame L", new Transform(new Vector3(-1, 1.4f, 6)) { Scale = new Vector3(0.3f, 2.8f, 0.4f) });
        world.Add(frameL, new MeshRenderer(cube));
        var frameR = make("Door Frame R", new Transform(new Vector3(1, 1.4f, 6)) { Scale = new Vector3(0.3f, 2.8f, 0.4f) });
        world.Add(frameR, new MeshRenderer(cube));
        // ロボット (骨と部品)
        var skeleton = assets.LoadSkeleton($"{FbxSamples.Folder}/Robot.skl.fbx");
        var walk = assets.LoadAnimationClip($"{FbxSamples.Folder}/Robot_Walk.anm.fbx");
        var hero = make("Hero", new Transform(new Vector3(0, 0, -4)));
        world.Add(hero, new Animator(skeleton, walk) { Playing = false });
        foreach (var part in AnimationRig.Build(world, assets, hero, skeleton, $"{FbxSamples.Folder}/Robot.mod.fbx")) entities.Add(part);
        // カット用のカメラ (普段は無効。カットの間だけ写る)
        var camA = make("Cam A", Transform.LookingAt(new Vector3(6, 3, -7), new Vector3(0, 1, -1)));
        world.Add(camA, new Camera { FieldOfView = 45 });
        var camB = make("Cam B", Transform.LookingAt(new Vector3(3.8f, 2.0f, 1.2f), new Vector3(0, 2.4f, 6)));   // ロボットの斜め後ろから、開いた扉と上がる光を見る
        world.Add(camB, new Camera { FieldOfView = 50 });
        var camClose = make("Cam Close", Transform.LookingAt(new Vector3(2.5f, 1.6f, 0), new Vector3(0, 1.1f, 1)));
        world.Add(camClose, new Camera { FieldOfView = 50 });
        foreach (var c in new[] { camA, camB, camClose }) world.SetActive(c, false);
        // v6.0 VX9 : カットシーンの VFX トラックで出すエフェクト (自分では始めない)
        var dust = make("Door Dust", new Transform(new Vector3(0, 0.05f, 5.75f)));
        world.Add(dust, new VisualEffect(assets.LoadVisualEffect(DustPath)) { PlayOnStart = false, Seed = 61 });
        var motes = make("Light Motes", new Transform(new Vector3(0, 1.2f, 6.2f)));
        world.Add(motes, new VisualEffect(assets.LoadVisualEffect(MotesPath)) { PlayOnStart = false, Seed = 67 });

        // ショット : アップ (4 秒)
        var shot = new Cutscene(ShotPath) { FrameRate = FrameRate, Length = 120 };
        var close = shot.AddBinding("Cam Close", new GameObject(world, camClose));
        var dolly = close.AddTransformTrack();
        var from = Transform.LookingAt(new Vector3(2.5f, 1.6f, 0.5f), new Vector3(0, 1.1f, 1.5f));
        var to = Transform.LookingAt(new Vector3(1.4f, 1.3f, 3.6f), new Vector3(0, 1.0f, 3.2f));
        dolly.AddPositionKey(0, from.Position).AddPositionKey(120, to.Position).AddRotationKey(0, from.Rotation).AddRotationKey(120, to.Rotation);
        close.AddPropertyTrack<Camera>("FieldOfView").AddKey(0, 50f).AddKey(120, 32f);
        shot.AddCameraCutTrack().AddSection(0, 120, "Cam Close");
        shot.AddSubtitleTrack().AddSection(10, 105, "Closer... its steps grow faster.");
        shot.AddEventTrack().AddKey(0, "closeup");
        text(ShotPath, shot.ToJson());

        // 本編 (12 秒)
        var cs = new Cutscene(OpeningPath) { FrameRate = FrameRate, Length = 360 };
        var heroB = cs.AddBinding("Hero", new GameObject(world, hero));
        heroB.AddTransformTrack().AddPositionKey(0, new Vector3(0, 0, -4), CutsceneInterpolation.Linear).AddPositionKey(150, new Vector3(0, 0, 0.5f), CutsceneInterpolation.Linear)
             .AddPositionKey(260, new Vector3(0, 0, 4.4f), CutsceneInterpolation.Auto).AddPositionKey(300, new Vector3(0, 0, 4.6f));
        heroB.AddAnimationTrack().AddSection(0, 180, $"{FbxSamples.Folder}/Robot_Walk.anm.fbx").AddSection(150, 270, $"{FbxSamples.Folder}/Robot_Walk.anm.fbx", 0.3f, 1.8f);
        heroB.AddEventTrack().AddKey(150, "run");
        // v5.0 : ロボットの位置から 3D の足音 (歩き → 走り)
        var steps = heroB.AddAudioTrack("Steps").AddSpatialSection(0, 150, WalkPath, 0.9f, 2, 25).AddSpatialSection(150, 270, RunPath, 1.0f, 2, 25);
        ((CutsceneAudioSection)steps.Sections[^1]).FadeOut = 0.4f;
        var doorB = cs.AddBinding("Door", new GameObject(world, door));
        doorB.AddTransformTrack().AddPositionKey(200, new Vector3(0, 1.2f, 6)).AddPositionKey(240, new Vector3(0, 3.6f, 6))   // 200 より前は最初のキーの値のまま
             .AddScaleKey(200, new Vector3(1.6f, 2.4f, 0.2f)).AddScaleKey(240, new Vector3(1.6f, 0.2f, 0.2f));
        var sparkB = cs.AddSpawnBinding("Spark", PrefabPath);
        sparkB.AddActivationTrack().AddSection(205, 330);
        sparkB.AddTransformTrack().AddPositionKey(205, new Vector3(0, 1.2f, 6.2f)).AddPositionKey(330, new Vector3(0, 5.5f, 6.2f))
              .AddScaleKey(205, new Vector3(0.1f)).AddScaleKey(240, new Vector3(0.45f)).AddScaleKey(330, new Vector3(0.2f));
        // v5.0 : 光のうなり (3D。上がっていく光から。大きくなって消える)
        var hum = (CutsceneAudioSection)sparkB.AddAudioTrack("Hum").AddSpatialSection(205, 330, HumPath, 0.8f, 1.5f, 20).Sections[0];
        hum.FadeIn = 0.6f;
        hum.FadeOut = 1.0f;
        // v6.0 VX9 : 扉が開く時の砂ぼこり / 上がる光についていく光の粒 (役は名前でつなぐ)
        cs.AddBinding("Door Dust", new GameObject(world, dust)).AddVfxTrack().AddSection(200, 290);
        var motesB = cs.AddBinding("Light Motes", new GameObject(world, motes));
        motesB.AddTransformTrack().AddPositionKey(205, new Vector3(0, 1.2f, 6.2f)).AddPositionKey(330, new Vector3(0, 5.5f, 6.2f));
        motesB.AddVfxTrack().AddSection(205, 340);
        cs.AddBinding("Sun", new GameObject(world, sun)).AddPropertyTrack<DirectionalLight>("Intensity").AddKey(0, 1.2f).AddKey(270, 1.2f).AddKey(360, 0.4f);
        cs.AddBinding("Cam A", new GameObject(world, camA));
        cs.AddBinding("Cam B", new GameObject(world, camB));
        cs.AddCameraCutTrack().AddSection(0, 150, "Cam A").AddSection(270, 360, "Cam B");
        cs.AddSubCutsceneTrack().AddSection(150, 270, ShotPath);
        cs.AddFadeTrack().AddKey(0, 1f).AddKey(30, 0f).AddKey(330, 0f).AddKey(360, 1f);
        cs.AddSubtitleTrack().AddSection(40, 140, "A small robot walks toward the old door.").AddSection(275, 340, "The door opens, and a light rises.");
        cs.AddEventTrack().AddKey(0, "start").AddKey(200, "door", "open").AddKey(359, "end");
        cs.AddAudioTrack().AddSection(200, 260, ChimePath, 0.8f);
        text(OpeningPath, cs.ToJson());

        var director = make("Director", new Transform(Vector3.Zero));
        world.Add(director, new CutscenePlayer(new Cutscene(OpeningPath)));
        // シーン (Director に CutsceneDemo を足す : ゲームの型なので JSON に書く)
        var scene = JsonNode.Parse(SceneSerializer.Save(world, entities))!;
        foreach (var e in scene["entities"]!.AsArray())
            if (e?["name"]?.GetValue<string>() == "Director")
                e["components"]!.AsArray().Add(new JsonObject { ["type"] = DemoType, ["Events"] = 0, ["Finished"] = 0 });
        text(ScenePath, scene.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

        // スクリプト : プロジェクトの Scripts へ (同じ中身なら書かない : 書くとスクリプトのビルドが走るので)
        var scriptFile = Path.Combine(database.ProjectRoot, Script);
        var scriptText = ScriptText;
        if (Directory.Exists(Path.GetDirectoryName(scriptFile)) && scriptText.Length > 0 && (!File.Exists(scriptFile) || File.ReadAllText(scriptFile) != scriptText))
        {
            File.WriteAllText(scriptFile, scriptText, new UTF8Encoding(false));
            written.Add(Script);
        }
        // 読み込み済みのカットシーンは中身を差し替える (開いていた窓 / 再生中の物も新しい中身)
        foreach (var path in new[] { ShotPath, OpeningPath }) assets.ReloadCutscene(path);
        database.Refresh();
        return written;
    }

    /// <summary>v6.0 VX9 : 扉の砂ぼこり : 開く時に床から 1 回 (煙 70 + 小石 40)。光を受ける煙</summary>
    public static VisualEffectAsset CreateDoorDust()
    {
        var asset = new VisualEffectAsset();
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Dust",
            Spawn = new VfxSpawn { Rate = 30.0f, Loop = false, Duration = 0.8f, Bursts = { new VfxBurst { Time = 0.0f, Count = 45 } } },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Box, BoxSize = new Vector3(1.6f, 0.1f, 0.4f), Direction = new Vector3(0, 0.6f, -0.8f), Spread = 50,
                Speed = new VfxFloat(0.4f, 1.3f), Lifetime = new VfxFloat(1.6f, 2.6f), Size = new VfxFloat(0.25f, 0.45f),
                Color = new Vector4(0.62f, 0.56f, 0.47f, 0.45f),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, 0.15f, 0), Drag = 1.6f,
                SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0, 0.6f), (1, 2.2f)),
                ColorOverLife = new VfxGradient((0.0f, new Vector4(1, 1, 1, 0)), (0.15f, Vector4.One), (1.0f, new Vector4(1, 1, 1, 0))),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.SoftCircle, Blend = VfxBlend.Alpha, Facing = VfxFacing.Camera, SoftDistance = 0.4f, Lighting = VfxLighting.Lit },
        });
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Grit",
            Spawn = new VfxSpawn { Rate = 0, Loop = false, Duration = 0.5f, Bursts = { new VfxBurst { Time = 0.0f, Count = 40 } } },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Box, BoxSize = new Vector3(1.5f, 0.05f, 0.2f), Direction = new Vector3(0, 0.8f, -0.6f), Spread = 35,
                Speed = new VfxFloat(1.2f, 2.6f), Lifetime = new VfxFloat(0.6f, 1.0f), Size = new VfxFloat(0.02f, 0.04f),
                Color = new Vector4(0.4f, 0.36f, 0.3f, 1.0f),
            },
            Update = new VfxUpdate { Gravity = new Vector3(0, -9.8f, 0), Collision = VfxCollisionMode.Bounce, Collide = new VfxCollide { With = VfxCollideWith.Depth, Radius = 0.02f } },
            Render = new VfxRender { Shape = VfxSpriteShape.Square, Blend = VfxBlend.Alpha, Facing = VfxFacing.Camera, Lighting = VfxLighting.Lit },
        });
        asset.Changed();
        return asset;
    }

    /// <summary>v6.0 VX9 : 光の粒 : 動いた道に残る (PerDistance) 暖かい色の光る粒。ゆっくり上へ漂って消える</summary>
    public static VisualEffectAsset CreateLightMotes()
    {
        var asset = new VisualEffectAsset();
        asset.Emitters.Add(new VfxEmitter
        {
            Name = "Motes",
            Spawn = new VfxSpawn { Rate = 30.0f, PerDistance = 14.0f },
            Initialize = new VfxInitialize
            {
                Shape = VfxShape.Sphere, Radius = 0.3f, VelocityMode = VfxVelocityMode.Outward, Speed = new VfxFloat(0.1f, 0.5f),
                Lifetime = new VfxFloat(1.0f, 2.2f), Size = new VfxFloat(0.03f, 0.07f),
                Color = new Vector4(1.0f, 0.8f, 0.45f, 1.0f), Color2 = new VfxColor(new Vector4(1.0f, 0.95f, 0.75f, 1.0f)),
            },
            Update = new VfxUpdate
            {
                Gravity = new Vector3(0, 0.35f, 0), Drag = 0.8f,
                SizeOverLife = new VfxCurve(VfxCurveMode.Smooth, (0, 1), (1, 0)),
            },
            Render = new VfxRender { Shape = VfxSpriteShape.Spark, Blend = VfxBlend.Additive, Facing = VfxFacing.Camera, Intensity = 2.5f },
        });
        asset.Changed();
        return asset;
    }

    /// <summary>見本のスクリプトの中身 (エディターに埋め込んだ Project/Scripts/CutsceneDemo.cs)</summary>
    public static string ScriptText
    {
        get
        {
            using var stream = typeof(CutsceneSamples).Assembly.GetManifestResourceStream("Samples/CutsceneDemo.cs");
            if (stream == null) return "";
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }

    // 鐘のような音 (WAV。16 bit / 44.1 kHz / モノ)
    private static byte[] chime()
    {
        const int Rate = 44100;
        var samples = (int)(Rate * 0.9f);
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(36 + samples * 2); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(samples * 2);
            for (int i = 0; i < samples; i++)
            {
                var t = i / (float)Rate;
                var envelope = MathF.Exp(-t * 5f) * MathF.Min(1, t * 200);
                var v = (MathF.Sin(MathF.Tau * 880 * t) * 0.6f + MathF.Sin(MathF.Tau * 1320 * t) * 0.25f + MathF.Sin(MathF.Tau * 2640 * t) * 0.1f) * envelope;
                w.Write((short)Math.Clamp(v * 26000, short.MinValue, short.MaxValue));
            }
        }
        return stream.ToArray();
    }
}
