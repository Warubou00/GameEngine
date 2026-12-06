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
        return written;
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
