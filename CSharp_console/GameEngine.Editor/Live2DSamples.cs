using System.Numerics;
using System.Text.Json.Nodes;

namespace GameEngine.Editor;

// ==========================================================================
// v7.10 L2D3 : Live2D の見本 (Assets > Create Live2D Samples)
//   Assets/Samples/Live2D/hiyori_pro/ : リポジトリの CubismSample_hiyori_ja/hiyori_pro/runtime を写す
//     (Live2D の物なので git に入れない。無ければ写さず、知らせるだけ)
//   Assets/Samples/Live2D/Floor.material.json
//   Assets/Scenes/live2d_demo.scene.json : ひより (板。縦のビルボード)、床、太陽、カメラ
//     ひよりに Live2DDemo (クリックで Body → Tap@Body、1 / 2 でモーション / 表情、右下に UI の窓)
//   Scripts/Live2DDemo.cs (正本は Project/Scripts。エディターに埋め込んで写す)
// ==========================================================================
public static class Live2DSamples
{
    public const string Folder = "Assets/Samples/Live2D";
    public const string ModelFolder = Folder + "/hiyori_pro";
    public const string ModelPath = ModelFolder + "/hiyori_pro_t11.model3.json";
    public const string ScenePath = "Assets/Scenes/live2d_demo.scene.json";
    public const string Script = "Scripts/Live2DDemo.cs";   // プロジェクトのフォルダから
    public const string DemoType = "GameEngine_console.Live2DDemo";
    public const string CharacterName = "Hiyori";

    /// <summary>写す元 (リポジトリの CubismSample_hiyori_ja/hiyori_pro/runtime)。プロジェクト / エディターのフォルダから上へ探す。無ければ null</summary>
    public static string? FindSource(AssetDatabase database)
    {
        foreach (var start in new[] { database.ProjectRoot, AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                var runtime = Path.Combine(dir.FullName, "CubismSample_hiyori_ja", "hiyori_pro", "runtime");
                if (File.Exists(Path.Combine(runtime, "hiyori_pro_t11.model3.json"))) return runtime;
            }
        }
        return null;
    }

    /// <summary>
    /// 見本を書く (ある物も書き直す。モデルは同じ大きさのファイルなら写さない。スクリプトは同じ中身なら書かない)。
    /// モデルが写した先にも元にも無ければ何も書かず、message に理由を入れる。戻り値 = 書いたファイルのパス
    /// </summary>
    public static List<string> Write(AssetDatabase database, AssetManager assets, out string message)
    {
        var written = new List<string>();
        var source = FindSource(database);
        var modelFile = database.FullPath(ModelPath);
        if (source == null && !File.Exists(modelFile))
        {
            message = "The sample model is not found. Put CubismSample_hiyori_ja (hiyori_pro) next to the repository, or copy a Live2D model into Assets.";
            return written;
        }

        // ---------- モデル (moc3 / テクスチャ / モーション ... をフォルダごと) ----------
        if (source != null)
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
                var assetPath = $"{ModelFolder}/{relative}";
                var target = database.FullPath(assetPath);
                if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(file).Length) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                assets.NoteOwnWrite(target);
                File.Copy(file, target, true);
                written.Add(assetPath);
            }
        }

        void text(string assetPath, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(database.FullPath(assetPath))!);
            assets.NoteOwnWrite(database.FullPath(assetPath));
            File.WriteAllText(database.FullPath(assetPath), content, new System.Text.UTF8Encoding(false));
            written.Add(assetPath);
        }
        text($"{Folder}/Floor.material.json", "{\n  \"format\": \"GameEngineMaterial\",\n  \"version\": 1,\n  \"color\": [0.42, 0.45, 0.52, 1],\n" +
                                              "  \"texture\": null,\n  \"metallic\": 0,\n  \"roughness\": 0.85,\n  \"transparent\": false,\n  \"doubleSided\": false\n}\n");
        database.Refresh();
        assets.ReloadMaterial($"{Folder}/Floor.material.json");

        // ---------- シーン (作業用の World で作り、JSON にする) ----------
        var world = new World();
        var entities = new List<Entity>();
        Entity make(string name, Transform transform)
        {
            var e = world.CreateEntity(name);
            world.Add(e, transform);
            entities.Add(e);
            return e;
        }
        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0, 1.05f, -2.9f), new Vector3(0, 0.85f, 0)));
        world.Add(camera, new Camera { FieldOfView = 45 });
        var sun = make("Sun", Transform.LookingAt(new Vector3(-3, 6, -4), Vector3.Zero));
        world.Add(sun, new DirectionalLight { Color = new Vector3(1f, 0.97f, 0.92f), Intensity = 1.1f });
        var floor = make("Floor", new Transform(new Vector3(0, 0, 1)) { Scale = new Vector3(12, 1, 12) });
        world.Add(floor, new MeshRenderer(assets.LoadModel(Primitives.PathOf(PrimitiveShape.Plane))) { Materials = new Material?[] { assets.LoadMaterial($"{Folder}/Floor.material.json") } });
        var hiyori = make(CharacterName, new Transform(Vector3.Zero));
        world.Add(hiyori, new Live2DModel(ModelPath)
        {
            TextureWidth = 1024,
            TextureHeight = 1024,
            Height = 1.8f,
            Pivot = new Vector2(0.5f, 0.0f),
            Billboard = SpriteBillboard.Vertical,
        });

        // ひよりに Live2DDemo を足す (ゲームの型なので JSON に書く)
        var scene = JsonNode.Parse(SceneSerializer.Save(world, entities))!;
        foreach (var e in scene["entities"]!.AsArray())
        {
            if (e?["name"]?.GetValue<string>() != CharacterName) continue;
            e!["components"]!.AsArray().Add(new JsonObject { ["type"] = DemoType, ["TapArea"] = "Body", ["TapMotion"] = "Tap@Body", ["ShowWindow"] = true });
        }
        text(ScenePath, scene.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

        // スクリプト : プロジェクトの Scripts へ (同じ中身なら書かない : 書くとスクリプトのビルドが走るので)
        var scriptFile = Path.Combine(database.ProjectRoot, Script);
        var scriptText = ScriptText;
        if (Directory.Exists(Path.GetDirectoryName(scriptFile)) && scriptText.Length > 0 && (!File.Exists(scriptFile) || File.ReadAllText(scriptFile) != scriptText))
        {
            File.WriteAllText(scriptFile, scriptText, new System.Text.UTF8Encoding(false));
            written.Add(Script);
        }
        database.Refresh();
        message = source == null ? $"{written.Count} files (the model in {ModelFolder} was kept)" : $"{written.Count} files ({ModelFolder}, {ScenePath})";
        if (!Live2DInstance.IsAvailable) message += ". Live2D.dll is not found : the model is not shown until it is built";
        return written;
    }

    /// <summary>見本のスクリプトの中身 (エディターに埋め込んだ Project/Scripts/Live2DDemo.cs)</summary>
    public static string ScriptText
    {
        get
        {
            using var stream = typeof(Live2DSamples).Assembly.GetManifestResourceStream("Samples/Live2DDemo.cs");
            if (stream == null) return "";
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
