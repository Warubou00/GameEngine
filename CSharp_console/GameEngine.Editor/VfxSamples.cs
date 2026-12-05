using System.Numerics;
using System.Text;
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
// ==========================================================================
internal static class VfxSamples
{
    public const string Folder       = "Assets/Samples/Vfx";
    public const string FlamePath    = Folder + "/Flame.png";
    public const string CampfirePath = Folder + "/Campfire.vfx.json";
    public const string ScenePath    = "Assets/Scenes/vfx_campfire.scene.json";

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
        return written;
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
