using System.Numerics;
using System.Text;
using System.Text.Json;
using GameEngine.Rendering;

namespace GameEngine.Editor;

// ==========================================================================
// ポストエフェクトの見本 (v2.7。Assets > Create Post Effect Samples)
//   Assets/Samples/PostEffects : プロファイル (エフェクトの組み合わせ) / 光る球のシェーダーとマテリアル / シェーダーだけのエフェクト
//   Assets/Scenes/posteffects.scene.json : 確かめるシーン
//     カメラ (Camera Default : Bloom / Lens Flare / God Ray / Vignette。FreeCamera で右ボタン + WASD)
//     左の箱 (Blur Zone) / 右の箱 (Underwater) : 歩いて入ると混ざる Volume
//     「Volume: ...」の付いた無効な物 : Hierarchy で有効にすると画面全体に効く (Cinematic / Toon / Retro / Speed)
//     Outline の付いた物 (オレンジ / 壁の向こうでも見える水色)
//   以前はプロファイルを自分で作らないと、何も確かめられなかった
// ==========================================================================
internal static class PostEffectSamples
{
    public const string Folder    = "Assets/Samples/PostEffects";
    public const string ScenePath = "Assets/Scenes/posteffects.scene.json";

    public static string CameraProfile    => $"{Folder}/Camera Default{PostProcessProfile.Extension}";
    public static string BlurProfile      => $"{Folder}/Blur Zone{PostProcessProfile.Extension}";
    public static string UnderwaterProfile=> $"{Folder}/Underwater{PostProcessProfile.Extension}";
    public static string CinematicProfile => $"{Folder}/Cinematic{PostProcessProfile.Extension}";
    public static string ToonProfile      => $"{Folder}/Toon{PostProcessProfile.Extension}";
    public static string RetroProfile     => $"{Folder}/Retro{PostProcessProfile.Extension}";
    public static string SpeedProfile     => $"{Folder}/Speed{PostProcessProfile.Extension}";
    public static string WaveShader       => $"{Folder}/Underwater Wave{ShaderPostEffect.Extension}";
    public static string ReflectionProfile  => $"{Folder}/Reflections{PostProcessProfile.Extension}";    // v2.8
    public static string NightVisionProfile => $"{Folder}/Night Vision{PostProcessProfile.Extension}";   // v2.8
    public static string NightVisionShader  => $"{Folder}/NightVision{ShaderPostEffect.Extension}";     // v2.8 : C# のエフェクトが読む (@posteffect なし)
    public const string NightVisionScript = "Scripts/NightVisionEffect.cs";                              // v2.8 : プロジェクトのフォルダから

    // v2.8 : C# で作るエフェクトの見本 (プロジェクトの Scripts に書く。ゲームのコードと一緒にビルドされる)
    public const string NightVisionScriptText = """
        using System.Numerics;
        using GameEngine;
        using GameEngine.Rendering;

        namespace GameEngine_console;

        // ==========================================================================
        // C# で作るポストエフェクトの見本 (v2.8。Assets > Create Post Effect Samples が書く)
        //   2 つのパス : 1/2 の解像度で明るさを持ち上げる → 元の大きさで緑の視界 (ノイズ / 走査線 / 丸い縁) に混ぜる
        //   シェーダーは Assets/Samples/PostEffects/NightVision.posteffect.hlsl (@posteffect を書かず、入口を自分で決める)
        //   プロファイルの Add Effect > Project に "Samples/Night Vision" として出る。値は Volume で混ざる
        // ==========================================================================
        public sealed class NightVisionSettings : PostEffectSettings
        {
            [Range(0.0f, 1.0f), Tooltip("0 = off")] public float Intensity = 0.0f;
            [Range(1.0f, 8.0f), Tooltip("Brightness amplification")] public float Gain = 3.0f;
            [Range(0.0f, 1.0f)] public float Noise = 0.25f;
            [Range(0.0f, 1.0f)] public float Scanlines = 0.3f;
            [Tooltip("Linear color of the vision")] public Vector3 Tint = new(0.3f, 1.0f, 0.35f);
        }

        [PostEffect("Samples/Night Vision", Point = PostEffectPoint.BeforeTonemap, Order = 950)]
        public sealed class NightVisionEffect : PostEffect<NightVisionSettings>
        {
            private const string Shader = "Assets/Samples/PostEffects/NightVision.posteffect.hlsl";

            protected override bool IsActive(NightVisionSettings s) => s.Intensity > 0.0f;

            protected override void Render(PostEffectContext ctx, NightVisionSettings s)
            {
                // 毎回 Load してよい (読んだ物を覚えている。ファイルを保存すると作り直した物が返る)
                var bright    = PostEffectShader.Load(Shader, "PSNightVisionBright");
                var composite = PostEffectShader.Load(Shader, "PSNightVisionComposite");
                var half = ctx.GetTemporary(0.5f);   // 描き終わると返る
                using (ctx.BeginPass("Night Vision Bright"))
                    ctx.DrawFullscreenConstants(bright, [ctx.Source], [new Vector4(s.Gain, 0, 0, 0)], [], half);
                using (ctx.BeginPass("Night Vision Composite"))
                    ctx.DrawFullscreenConstants(composite, [ctx.Source, RenderTexture.SceneDepth, PostEffectTextures.White, half],
                        [new Vector4(s.Tint, s.Intensity), new Vector4(s.Noise, s.Scanlines, (float)Time.TotalTime, 0)], [], ctx.Destination);
            }
        }

        """;

    /// <summary>見本を書く (ある物も書き直す)。戻り値 = 書いたファイルのアセットのパス</summary>
    public static List<string> Write(AssetDatabase database, AssetManager assets)
    {
        var written = new List<string>();
        Directory.CreateDirectory(database.FullPath(Folder));
        void text(string assetPath, string content)
        {
            File.WriteAllText(database.FullPath(assetPath), content, new UTF8Encoding(false));
            written.Add(assetPath);
        }
        void profile(string path, Action<PostProcessProfile> fill)
        {
            var p = new PostProcessProfile { Path = path };
            fill(p);
            assets.SavePostProcessProfile(p);
            assets.ReloadPostProcessProfile(path);   // 読み込み済みなら中身を差し替える
            written.Add(path);
        }
        static void set(PostProcessProfile p, string effect, params (string Field, object Value)[] values)
        {
            var e = p.Add(effect);
            foreach (var (field, value) in values) e.SetOverride(field, value);
        }

        // 光る球 (自分のシェーダー。1 を超える明るさの色をそのまま出す = Bloom / Lens Flare の光る所)
        var glow = $"{Folder}/Glow.hlsl";
        text(glow, "// 光る物 (v2.7 の見本)。Emission は線形の HDR の色 (1 を超えると Bloom でにじむ)\n" +
                   "// @queue opaque\n" +
                   "// @param color Emission (4, 2.4, 1.0, 1)\n" +
                   "float4 Surface(SurfaceInput IN)\n{\n    return float4(Emission.rgb, 1.0);\n}\n");
        text($"{Folder}/Glow Warm.material.json", material(new Vector4(1, 1, 1, 1), glow, "\"Emission\": [6, 3.2, 1.2, 1]"));
        text($"{Folder}/Glow Cyan.material.json", material(new Vector4(1, 1, 1, 1), glow, "\"Emission\": [0.8, 3.5, 6, 1]"));
        text($"{Folder}/Red.material.json",   material(new Vector4(0.8f, 0.15f, 0.12f, 1), null, null, 0.4f));
        text($"{Folder}/Blue.material.json",  material(new Vector4(0.15f, 0.3f, 0.85f, 1), null, null, 0.3f));
        text($"{Folder}/White.material.json", material(new Vector4(0.7f, 0.7f, 0.7f, 1), null, null, 0.7f));
        text($"{Folder}/Ground.material.json", material(new Vector4(0.32f, 0.34f, 0.36f, 1), null, null, 0.9f));
        text($"{Folder}/Gold.material.json",  material(new Vector4(1.0f, 0.78f, 0.34f, 1), null, null, 0.25f, 1.0f));

        // シェーダーだけのエフェクト (水の中のゆらぎ)
        text(WaveShader, "// ポストエフェクトの見本 (v2.7)。プロファイルの Add Effect > Project に出る\n" +
                         "// @posteffect \"Samples/Underwater Wave\"\n" +
                         "// @point beforeTonemap\n" +
                         "// @order 500\n" +
                         "// @param float Distortion 0.6 range(0, 1)\n" +
                         "// @param color Tint (0.45, 0.75, 1.0, 1)\n" +
                         "float4 PostEffect(PostEffectInput IN)\n{\n" +
                         "    float2 uv = IN.UV + float2(sin(IN.UV.y * 35.0 + IN.Time * 2.0), cos(IN.UV.x * 28.0 + IN.Time * 1.7)) * Distortion * 0.004;\n" +
                         "    float4 color = SampleSource(uv);\n" +
                         "    color.rgb *= Tint.rgb;\n" +
                         "    return color;\n}\n");
        // v2.8 : C# のエフェクトが読むシェーダー (@posteffect を書かないので、プロファイルの Add Effect には出ない)
        text(NightVisionShader, "// C# で作るエフェクト (Scripts/NightVisionEffect.cs) が読むシェーダー (v2.8 の見本)。@posteffect を書かない\n" +
                                "// postEffectTemplate.shader が前に付く (SampleSource / LoadSource / Luminance / PassData など)\n" +
                                "float4 PSNightVisionBright(FullscreenOutput input) : SV_TARGET\n{\n" +
                                "    const float l = Luminance(SampleSource(input.UV).rgb) * PassData(0).x;\n" +
                                "    return float4(l / (1.0 + l), 0.0, 0.0, 1.0);   // 明るさを持ち上げて 0〜1 に丸める\n}\n\n" +
                                "float4 PSNightVisionComposite(FullscreenOutput input) : SV_TARGET\n{\n" +
                                "    const float4 p0 = PassData(0);   // xyz = 色 / w = 強さ\n" +
                                "    const float4 p1 = PassData(1);   // x = ノイズ / y = 走査線 / z = 時間\n" +
                                "    const float4 source = LoadSource(int2(input.Position.xy));\n" +
                                "    float l = g_Textures[g_Inputs[0].w].SampleLevel(g_LinearClamp, input.UV, 0).r;\n" +
                                "    const float noise = frac(sin(dot(floor(input.Position.xy) + floor(p1.z * 30.0), float2(12.9898, 78.233))) * 43758.5453);\n" +
                                "    l *= 1.0 + (noise - 0.5) * p1.x;\n" +
                                "    l *= 1.0 - p1.y * (0.5 + 0.5 * sin(input.Position.y * 3.14159));   // 走査線\n" +
                                "    const float2 d = input.UV - 0.5;\n" +
                                "    l *= saturate(1.0 - dot(d, d) * 2.2);   // 丸い視界\n" +
                                "    return float4(lerp(source.rgb, l * p0.rgb * 2.0, p0.w), source.a);\n}\n");
        // C# のエフェクト : プロジェクトの Scripts へ (同じ中身なら書かない : 書くとスクリプトのビルドが走るので)
        var scriptFile = Path.Combine(database.ProjectRoot, NightVisionScript);
        if (Directory.Exists(Path.GetDirectoryName(scriptFile)) && (!File.Exists(scriptFile) || File.ReadAllText(scriptFile) != NightVisionScriptText))
        {
            File.WriteAllText(scriptFile, NightVisionScriptText, new UTF8Encoding(false));
            written.Add(NightVisionScript);
        }
        database.Refresh();

        // プロファイル
        profile(CameraProfile, p =>
        {
            // 光る球 (Emission が 1 を大きく超える所) だけがにじむように、しきい値を高めにする
            set(p, "Bloom", ("Intensity", 0.7f), ("Threshold", 1.6f));
            set(p, "Lens Flare", ("Intensity", 0.35f), ("Threshold", 2.0f));
            set(p, "God Ray", ("Intensity", 0.6f), ("Threshold", 0.8f));
            set(p, "Vignette", ("Intensity", 0.25f));
        });
        profile(BlurProfile, p => set(p, "Gaussian Blur", ("Radius", 10.0f)));
        profile(UnderwaterProfile, p =>
        {
            p.Add("Shader", WaveShader).SetOverride("Distortion", 0.6f);
            set(p, "Chromatic Aberration", ("Intensity", 0.6f));
            set(p, "Vignette", ("Intensity", 0.5f), ("Color", new Vector3(0.0f, 0.08f, 0.15f)));
        });
        profile(CinematicProfile, p =>
        {
            set(p, "Depth Of Field", ("MaxRadius", 10.0f), ("Mode", DepthOfFieldMode.Bokeh), ("AutoFocus", true), ("FocalLength", 85.0f), ("Aperture", 1.8f));
            set(p, "Motion Blur", ("Intensity", 1.0f));
        });
        profile(ToonProfile, p => set(p, "Edge Outline", ("Intensity", 1.0f), ("Thickness", 1.5f)));
        profile(RetroProfile, p =>
        {
            set(p, "Mosaic", ("CellSize", 6.0f));
            set(p, "Chromatic Aberration", ("Intensity", 1.0f));
        });
        profile(ReflectionProfile, p => set(p, "Screen Space Reflection", ("Intensity", 1.0f), ("ForwardRoughness", 0.1f)));   // v2.8
        // v2.8 : C# のエフェクト (スクリプトのビルドの前でも書ける : 名前で保存する)
        profile(NightVisionProfile, p => set(p, "Samples/Night Vision", ("Intensity", 1.0f)));
        profile(SpeedProfile, p =>
        {
            set(p, "Radial Blur", ("Strength", 0.12f), ("InnerRadius", 0.2f));
            set(p, "Directional Blur", ("Length", 0.01f));
        });

        text(ScenePath, sceneJson());
        database.Refresh();
        return written;
    }

    private static string material(Vector4 color, string? shader, string? values, float roughness = 0.6f, float metallic = 0.0f)
    {
        var sb = new StringBuilder();
        sb.Append("{\n  \"format\": \"GameEngineMaterial\",\n  \"version\": 1,\n");
        sb.Append($"  \"color\": [{f(color.X)}, {f(color.Y)}, {f(color.Z)}, {f(color.W)}],\n");
        sb.Append($"  \"texture\": null,\n  \"metallic\": {f(metallic)},\n  \"roughness\": {f(roughness)},\n  \"transparent\": false,\n  \"doubleSided\": false");
        if (shader != null) sb.Append($",\n  \"shader\": {{ \"path\": \"{shader}\" }},\n  \"values\": {{ {values} }}");
        sb.Append("\n}\n");
        return sb.ToString();
    }

    private static string f(float v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // 向き : +Z を dir へ回す回転
    private static Quaternion lookRotation(Vector3 dir)
    {
        dir = Vector3.Normalize(dir);
        var axis = Vector3.Cross(Vector3.UnitZ, dir);
        if (axis.LengthSquared() < 1e-6f) return dir.Z > 0 ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.UnitZ, dir), -1, 1)));
    }

    private static string sceneJson()
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            var serial = 0;
            w.WriteStartObject();
            w.WriteString("format", "GameEngineScene");
            w.WriteNumber("version", 1);
            w.WriteStartArray("entities");
            void vec(string name, params float[] v) { w.WriteStartArray(name); foreach (var x in v) w.WriteNumberValue(x); w.WriteEndArray(); }
            void transform(Vector3 p, Quaternion r, Vector3 s)
            {
                w.WriteStartObject();
                w.WriteString("type", "GameEngine.Transform");
                vec("Position", p.X, p.Y, p.Z); vec("Rotation", r.X, r.Y, r.Z, r.W); vec("Scale", s.X, s.Y, s.Z);
                w.WriteNull("Parent");
                w.WriteEndObject();
            }
            void entity(string name, Action components, bool active = true)
            {
                w.WriteStartObject();
                w.WriteString("id", $"5a1c0007-0000-4000-8000-{++serial:D12}");
                w.WriteString("name", name);
                w.WriteBoolean("active", active);
                w.WriteStartArray("components");
                components();
                w.WriteEndArray();
                w.WriteEndObject();
            }
            void mesh(string model, string material, bool isStatic = true)
            {
                w.WriteStartObject();
                w.WriteString("type", "GameEngine.MeshRenderer");
                w.WritePropertyName("Model"); w.WriteStartObject(); w.WriteString("path", model); w.WriteEndObject();
                w.WritePropertyName("Material"); w.WriteStartObject(); w.WriteString("path", material); w.WriteEndObject();
                w.WriteEndObject();
                if (isStatic) { w.WriteStartObject(); w.WriteString("type", "GameEngine.Static"); w.WriteEndObject(); }
            }
            void outline(Vector4 color, float width, bool through)
            {
                w.WriteStartObject();
                w.WriteString("type", "GameEngine.Outline");
                vec("Color", color.X, color.Y, color.Z, color.W);
                w.WriteNumber("Width", width);
                w.WriteBoolean("ThroughWalls", through);
                w.WriteEndObject();
            }
            void volume(string shape, Vector3 size, float blend, int priority, string profile)
            {
                w.WriteStartObject();
                w.WriteString("type", "GameEngine.Volume");
                w.WriteString("Shape", shape);
                vec("Size", size.X, size.Y, size.Z);
                w.WriteNumber("BlendDistance", blend);
                w.WriteNumber("Weight", 1);
                w.WriteNumber("Priority", priority);
                w.WriteString("Profile", profile);
                w.WriteEndObject();
            }

            entity("Sun", () =>
            {
                w.WriteStartObject(); w.WriteString("type", "GameEngine.DirectionalLight"); vec("Color", 1, 0.95f, 0.85f); w.WriteNumber("Intensity", 1.2f); w.WriteBoolean("CastShadows", true); w.WriteEndObject();
                // 光はカメラの前の上 (+Z の奥) から手前へ (God Ray / Lens Flare が見える向き)
                transform(new Vector3(0, 30, 0), lookRotation(new Vector3(0.2f, -0.28f, -1.0f)), Vector3.One);
            });
            entity("Main Camera", () =>
            {
                w.WriteStartObject(); w.WriteString("type", "GameEngine.Camera"); w.WriteNumber("FarClip", 2000); w.WriteNumber("NearClip", 0.3f);
                w.WriteString("PostProcessProfile", CameraProfile); w.WriteEndObject();
                w.WriteStartObject(); w.WriteString("type", "GameEngine.FreeCamera"); w.WriteNumber("MoveSpeed", 6); w.WriteEndObject();
                transform(new Vector3(0, 2.0f, -12), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -4 * MathF.PI / 180), Vector3.One);
            });
            entity("Ground", () =>
            {
                mesh("builtin:Plane", $"{Folder}/Ground.material.json");
                transform(new Vector3(0, 0, 10), Quaternion.Identity, new Vector3(8, 1, 8));
            });
            // 奥行きの違う柱 (DoF のピント / Edge Outline の線)
            var pillars = new (Vector3 P, string M)[] { (new(-3, 1, -4), "Red"), (new(3, 1, 2), "Blue"), (new(-2, 1, 10), "Gold"), (new(4, 1, 18), "Red"), (new(-5, 1, 26), "Blue") };
            for (int i = 0; i < pillars.Length; i++)
            {
                var (p, m) = pillars[i];
                entity($"Pillar {i + 1}", () =>
                {
                    mesh("builtin:Cube", $"{Folder}/{m}.material.json");
                    transform(p, Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * 0.4f), new Vector3(1, 2, 1));
                });
            }
            // 光る球 (Bloom / Lens Flare)
            var glows = new (Vector3 P, string M, float S)[] { (new(1.5f, 0.8f, -6), "Glow Warm", 0.6f), (new(-1.2f, 1.2f, 4), "Glow Cyan", 0.8f), (new(2.5f, 3.0f, 12), "Glow Warm", 1.2f), (new(-3.5f, 0.6f, 16), "Glow Cyan", 0.5f) };
            for (int i = 0; i < glows.Length; i++)
            {
                var (p, m, s) = glows[i];
                entity($"Glow {i + 1}", () =>
                {
                    mesh("builtin:Sphere", $"{Folder}/{m}.material.json");
                    transform(p, Quaternion.Identity, new Vector3(s));
                });
            }
            // Outline の付いた物
            entity("Outlined Cube (Orange)", () =>
            {
                mesh("builtin:Cube", $"{Folder}/White.material.json");
                outline(new Vector4(1.0f, 0.55f, 0.1f, 1.0f), 3, false);
                transform(new Vector3(-1.5f, 0.6f, -7), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f), new Vector3(1.2f));
            });
            entity("Wall", () =>
            {
                mesh("builtin:Cube", $"{Folder}/White.material.json");
                transform(new Vector3(1.5f, 1.25f, 6), Quaternion.Identity, new Vector3(3, 2.5f, 0.3f));
            });
            entity("Outlined Sphere Behind Wall (Through Walls)", () =>
            {
                mesh("builtin:Sphere", $"{Folder}/Gold.material.json");
                outline(new Vector4(0.2f, 0.85f, 1.0f, 1.0f), 2, true);
                transform(new Vector3(1.5f, 1.0f, 7.5f), Quaternion.Identity, new Vector3(1.4f));
            });
            // 歩いて入る Volume
            entity("Volume: Blur Zone (walk in, left)", () =>
            {
                volume("Box", new Vector3(6, 6, 6), 3, 0, BlurProfile);
                transform(new Vector3(-9, 2, -8), Quaternion.Identity, Vector3.One);
            });
            entity("Volume: Underwater (walk in, right)", () =>
            {
                volume("Box", new Vector3(6, 6, 6), 3, 0, UnderwaterProfile);
                transform(new Vector3(9, 2, -8), Quaternion.Identity, Vector3.One);
            });
            // Hierarchy で有効にすると画面全体に効く Volume
            entity("Volume: Cinematic (DoF + Motion Blur. Enable me)", () => { volume("Global", Vector3.One, 0, 10, CinematicProfile); }, active: false);
            entity("Volume: Toon (Edge Outline. Enable me)",          () => { volume("Global", Vector3.One, 0, 11, ToonProfile); }, active: false);
            entity("Volume: Retro (Mosaic. Enable me)",               () => { volume("Global", Vector3.One, 0, 12, RetroProfile); }, active: false);
            entity("Volume: Speed (Radial + Directional. Enable me)", () => { volume("Global", Vector3.One, 0, 13, SpeedProfile); }, active: false);
            entity("Volume: Reflections (SSR. Enable me)",            () => { volume("Global", Vector3.One, 0, 14, ReflectionProfile); }, active: false);   // v2.8
            entity("Volume: Night Vision (C# effect. Enable me)",     () => { volume("Global", Vector3.One, 0, 15, NightVisionProfile); }, active: false);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
