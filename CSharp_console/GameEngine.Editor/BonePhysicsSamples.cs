using System.Numerics;
using System.Text.Json.Nodes;

namespace GameEngine.Editor;

// ==========================================================================
// v6.6 BP4 : 揺れものの見本の骨 (モデルの無い合成のキャラ)
//   Bone Physics Editor で .skl.fbx を選んでいない時のプレビュー / テストに使う。メッシュは無く、骨を線で描く
//   Hips (高さ 1 m) - Spine - Chest - Neck - Head、脚 (LeftUpLeg / LeftLeg …)、腕 (LeftArm / LeftForeArm …)
//   Hair_A〜E_0〜3   : 頭の後ろから下へ 4 本 × 0.08 m (5 本)
//   Skirt_0〜7_0〜2  : 腰の周りの輪 (半径 0.16 m) から斜め下へ 3 本 × 0.12 m (8 本)
//   Ribbon_L / R_0〜3 : 頭の横から下へ 4 本 × 0.06 m (2 本)
// ==========================================================================
public static class BonePhysicsSamples
{
    /// <summary>見本の骨の名前の型と、その鎖のグループ (Hair_*_0 → Hair など)</summary>
    public static readonly (string Pattern, string Group)[] TestRigChains =
    {
        ("Hair_*_0", "Hair"), ("Skirt_*_0", "Skirt"), ("Ribbon_*_0", "Ribbon"),
    };

    /// <summary>root の子に見本の骨を作る。戻り値 = 作った骨 (親から順)</summary>
    public static List<Entity> BuildTestRig(World world, Entity root)
    {
        var created = new List<Entity>();
        Entity bone(string name, Entity parent, Vector3 local, Quaternion? rotation = null)
        {
            var e = world.CreateEntity(name);
            world.Add(e, new Transform { Position = local, Rotation = rotation ?? Quaternion.Identity, Scale = Vector3.One, Parent = parent });
            created.Add(e);
            return e;
        }
        void chain(string prefix, Entity parent, Vector3 start, Vector3 step, int count)
        {
            var p = bone($"{prefix}_0", parent, start);
            for (int k = 1; k < count; k++) p = bone($"{prefix}_{k}", p, step);
        }
        var hips = bone("Hips", root, new Vector3(0, 1.0f, 0));
        var spine = bone("Spine", hips, new Vector3(0, 0.12f, 0));
        var chest = bone("Chest", spine, new Vector3(0, 0.18f, 0));
        var neck = bone("Neck", chest, new Vector3(0, 0.2f, 0));
        var head = bone("Head", neck, new Vector3(0, 0.1f, 0));
        bone("HeadTop", head, new Vector3(0, 0.22f, 0));
        foreach (var (side, x) in new[] { ("Left", 0.1f), ("Right", -0.1f) })
        {
            var upLeg = bone($"{side}UpLeg", hips, new Vector3(x, -0.05f, 0));
            var leg = bone($"{side}Leg", upLeg, new Vector3(0, -0.45f, 0));
            var foot = bone($"{side}Foot", leg, new Vector3(0, -0.42f, 0));
            bone($"{side}Toe", foot, new Vector3(0, -0.05f, 0.12f));
            var arm = bone($"{side}Arm", chest, new Vector3(x * 1.8f, 0.15f, 0));
            var foreArm = bone($"{side}ForeArm", arm, new Vector3(0, -0.28f, 0));
            bone($"{side}Hand", foreArm, new Vector3(0, -0.25f, 0));
        }
        // 髪 : 頭の後ろの半円から下へ
        for (int i = 0; i < 5; i++)
        {
            var a = (i - 2) * 0.45f;
            var start = new Vector3(MathF.Sin(a) * 0.1f, 0.08f, -MathF.Cos(a) * 0.1f);
            chain($"Hair_{(char)('A' + i)}", head, start, new Vector3(0, -0.08f, -0.01f), 4);
        }
        // スカート : 腰の周りの輪から外へ広がって下へ
        for (int i = 0; i < 8; i++)
        {
            var a = i * MathF.Tau / 8;
            var outward = new Vector3(MathF.Sin(a), 0, MathF.Cos(a));
            chain($"Skirt_{i}", hips, outward * 0.16f + new Vector3(0, -0.02f, 0), outward * 0.035f + new Vector3(0, -0.115f, 0), 3);
        }
        // リボン : 頭の横から下へ
        chain("Ribbon_L", head, new Vector3(0.11f, 0.12f, -0.03f), new Vector3(0.005f, -0.06f, 0), 4);
        chain("Ribbon_R", head, new Vector3(-0.11f, 0.12f, -0.03f), new Vector3(-0.005f, -0.06f, 0), 4);
        return created;
    }

    /// <summary>見本の骨に合う アセット (髪 / スカート / リボンのグループと 15 本の鎖)</summary>
    public static BonePhysicsAsset TestRigAsset()
    {
        var asset = BonePhysicsAsset.FromJson(BonePhysicsAsset.DefaultJson());
        foreach (var (pattern, group) in TestRigChains) asset.Chains.Add(new BonePhysicsChain { Root = pattern, Group = group });
        return asset;
    }

    // ======================================================================
    // v7.0 BP6 : 見本 (Assets > Create Bone Physics Samples)
    //   Assets/Samples/BonePhysics :
    //     Doll.bonephysics.json : 見本の骨の 15 本の鎖 (髪 5 / スカート 8 / リボン 2) + Auto Setup の体のカプセル
    //     Doll_Body / Doll_Hair / Doll_Skirt / Doll_Ribbon / Ground .material.json
    //   Assets/Scenes/bonephysics_demo.scene.json : 人形 3 体 (見本の骨 + 骨に付けた円柱 / 板の部品)、地面 / 太陽 / カメラ
    //     Doll Runner   : 円を走る (BonePhysicsDemo Circle)
    //     Doll Wind     : 止まったまま、横から風 (VFX Force Field の箱。AffectsBonePhysics)
    //     Doll Teleport : 左右に往復し、3 秒ごとに奥へ飛ぶ (BonePhysics.Teleport)
    //   Scripts/BonePhysicsDemo.cs (正本は Project/Scripts。エディターに埋め込んで写す)
    // ======================================================================
    public const string Folder = "Assets/Samples/BonePhysics";
    public const string ScenePath = "Assets/Scenes/bonephysics_demo.scene.json";
    public const string AssetPath = Folder + "/Doll.bonephysics.json";
    public const string Script = "Scripts/BonePhysicsDemo.cs";   // プロジェクトのフォルダから
    public const string DemoType = "GameEngine_console.BonePhysicsDemo";
    public static readonly (string Name, Vector3 Position, int Motion)[] Dolls =
    {
        ("Doll Runner", new Vector3(-3.2f, 0, 1.5f), 0), ("Doll Wind", new Vector3(0, 0, 1.0f), 2), ("Doll Teleport", new Vector3(3.2f, 0, 0), 3),
    };

    /// <summary>見本を書く (ある物も書き直す。スクリプトは同じ中身なら書かない)。戻り値 = 書いたファイルのパス</summary>
    public static List<string> Write(AssetDatabase database, AssetManager assets)
    {
        var written = new List<string>();
        Directory.CreateDirectory(database.FullPath(Folder));
        void text(string assetPath, string content)
        {
            assets.NoteOwnWrite(database.FullPath(assetPath));
            File.WriteAllText(database.FullPath(assetPath), content, new System.Text.UTF8Encoding(false));
            written.Add(assetPath);
        }

        // ---------- マテリアル ----------
        var colors = new (string Name, Vector4 Color, float Roughness)[]
        {
            ("Doll_Body", new(0.86f, 0.80f, 0.74f, 1), 0.6f), ("Doll_Hair", new(0.32f, 0.20f, 0.14f, 1), 0.45f),
            ("Doll_Skirt", new(0.78f, 0.16f, 0.22f, 1), 0.7f), ("Doll_Ribbon", new(1.0f, 0.82f, 0.2f, 1), 0.4f), ("Ground", new(0.34f, 0.38f, 0.36f, 1), 0.9f),
        };
        foreach (var (name, color, roughness) in colors) text($"{Folder}/{name}.material.json", materialJson(color, roughness));

        // ---------- 揺れもののアセット (見本の骨の鎖 + 体のカプセル) ----------
        {
            var scratch = new World();
            var root = scratch.CreateEntity("Doll");
            scratch.Add(root, new Transform(Vector3.Zero));
            var bones = BuildTestRig(scratch, root);
            var asset = TestRigAsset();
            BonePhysicsAutoSetup.Run(asset, scratch, bones);
            // 見本の人形は細いので、当たりの半径を部品の太さに合わせる (Auto Setup の目安のままだと、髪 / スカートの根元が当たりの中に入る)
            foreach (var c in asset.Colliders)
            {
                c.Radius = c.Bone switch
                {
                    "Head" => 0.095f, "Neck" => 0.04f, "Chest" or "Spine" => 0.1f, "Hips" => 0.05f,
                    _ when c.Bone.Contains("UpLeg") => 0.06f, _ when c.Bone.Contains("Leg") => 0.05f, _ => 0.04f,
                };
                if (c.Shape == BonePhysicsColliderShape.Capsule) c.HalfHeight = Math.Max(0, c.HalfHeight);
            }
            text(AssetPath, asset.ToJson());
        }
        database.Refresh();
        foreach (var (name, _, _) in colors) assets.ReloadMaterial($"{Folder}/{name}.material.json");
        assets.ReloadBonePhysics(AssetPath);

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
        Material material(string name) => assets.LoadMaterial($"{Folder}/{name}.material.json");
        var cylinder = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cylinder));
        var cube = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Cube));
        var sphere = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Sphere));
        var plane = assets.LoadModel(Primitives.PathOf(PrimitiveShape.Plane));

        var camera = make("Main Camera", Transform.LookingAt(new Vector3(0, 1.45f, -5.0f), new Vector3(0, 1.0f, 1.2f)));
        world.Add(camera, new Camera { FieldOfView = 55 });
        var sun = make("Sun", Transform.LookingAt(new Vector3(-4, 9, -6), Vector3.Zero));
        world.Add(sun, new DirectionalLight { Color = new Vector3(1f, 0.97f, 0.92f), Intensity = 1.2f });
        var ground = make("Ground", new Transform(new Vector3(0, 0, 2)) { Scale = new Vector3(30, 1, 30) });
        world.Add(ground, new MeshRenderer(plane) { Materials = new Material?[] { material("Ground") } });
        var wind = make("Side Wind", new Transform(new Vector3(0, 1.2f, 1.0f)) { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2) });
        world.Add(wind, new VfxForceField { Kind = VfxForceKind.Wind, Shape = VfxForceShape.Box, Size = new Vector3(2.4f, 2.6f, 2.4f), Strength = 9, AffectsBonePhysics = true });

        var dollAsset = assets.LoadBonePhysics(AssetPath);
        foreach (var (name, position, _) in Dolls)
        {
            var root = make(name, new Transform(position));
            var bones = BuildTestRig(world, root);
            entities.AddRange(bones);
            entities.AddRange(addDollParts(world, bones, cylinder, cube, sphere, material("Doll_Body"), material("Doll_Hair"), material("Doll_Skirt"), material("Doll_Ribbon")));
            world.Add(root, new BonePhysics(dollAsset));
        }

        // 人形に BonePhysicsDemo を足す (ゲームの型なので JSON に書く)
        var scene = JsonNode.Parse(SceneSerializer.Save(world, entities))!;
        foreach (var e in scene["entities"]!.AsArray())
        {
            var name = e?["name"]?.GetValue<string>();
            var doll = Array.FindIndex(Dolls, d => d.Name == name);
            if (doll < 0) continue;
            e!["components"]!.AsArray().Add(new JsonObject
            {
                ["type"] = DemoType, ["Motion"] = Dolls[doll].Motion, ["Speed"] = doll == 0 ? 2.6f : 2.0f, ["Size"] = doll == 0 ? 1.4f : 1.1f,
                ["TeleportEvery"] = 3.0f, ["TeleportDistance"] = 3.0f,
            });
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
        return written;
    }

    /// <summary>見本のスクリプトの中身 (エディターに埋め込んだ Project/Scripts/BonePhysicsDemo.cs)</summary>
    public static string ScriptText
    {
        get
        {
            using var stream = typeof(BonePhysicsSamples).Assembly.GetManifestResourceStream("Samples/BonePhysicsDemo.cs");
            if (stream == null) return "";
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }

    // 見本の骨に、骨から子の骨へ向かう部品 (MeshRenderer の子。BonePhysics は骨と見ない) を付ける。戻り値 = 作った部品
    private static List<Entity> addDollParts(World world, List<Entity> bones, Model cylinder, Model cube, Model sphere,
                                             Material body, Material hair, Material skirt, Material ribbon)
    {
        var parts = new List<Entity>();
        var boneSet = bones.ToHashSet();
        string nameOf(Entity e) => world.Get<EntityInfo>(e).Name;
        Vector3 rigPosition(Entity e)
        {
            var p = Vector3.Zero;
            for (var cur = e; boneSet.Contains(cur); cur = world.Get<Transform>(cur).Parent) p += world.Get<Transform>(cur).Position;   // 見本の骨は回っていない
            return p;
        }
        void part(Entity parent, string name, Model model, Material material, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            var e = world.CreateEntity(name);
            world.Add(e, new Transform { Position = position, Rotation = rotation, Scale = scale, Parent = parent });
            world.Add(e, new MeshRenderer(model) { Materials = new Material?[] { material } });
            parts.Add(e);
        }
        // y = 骨の向き、z = 外 (腰 / 頭から離れる向き) の回転
        static Quaternion basis(Vector3 y, Vector3 outward)
        {
            y = Vector3.Normalize(y);
            var x = Vector3.Cross(y, outward);
            if (x.LengthSquared() < 1e-6f) x = Vector3.Cross(y, MathF.Abs(y.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            x = Vector3.Normalize(x);
            var z = Vector3.Cross(x, y);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
        }
        foreach (var bone in bones)
        {
            var name = nameOf(bone);
            var parent = world.Get<Transform>(bone).Parent;
            var offset = world.Get<Transform>(bone).Position;
            var isChain = name.StartsWith("Hair") || name.StartsWith("Skirt") || name.StartsWith("Ribbon");
            // 鎖の骨 : 自分 → 次の骨 (毛先の骨は 1 つ前と同じ長さ)
            if (isChain)
            {
                var next = bones.FirstOrDefault(b => world.Get<Transform>(b).Parent == bone);
                var step = next.IsNull ? offset : world.Get<Transform>(next).Position;   // 毛先の骨 : 1 つ前と同じ長さ
                var outward = rigPosition(bone) - (name.StartsWith("Skirt") ? new Vector3(0, 1.0f, 0) : new Vector3(0, 1.6f, 0));
                outward.Y = 0;
                var length = step.Length();
                if (name.StartsWith("Hair")) part(bone, $"{name} Part", cylinder, hair, step * 0.5f, basis(step, outward), new Vector3(0.035f, length * 0.5f + 0.01f, 0.035f));
                else if (name.StartsWith("Skirt")) part(bone, $"{name} Part", cube, skirt, step * 0.5f, basis(step, outward), new Vector3(0.13f + length * 0.25f, length + 0.01f, 0.014f));
                else part(bone, $"{name} Part", cube, ribbon, step * 0.5f, basis(step, outward), new Vector3(0.045f, length + 0.005f, 0.008f));
                continue;
            }
            // 体 : 親 → 自分 (短い横の骨は飛ばす)
            if (!boneSet.Contains(parent) || name == "HeadTop" || offset.Length() < 0.1f) continue;
            var thick = name switch { "Spine" or "Chest" => 0.24f, "Neck" or "Head" => 0.08f, _ when name.Contains("Leg") => 0.11f, _ => 0.08f };
            if (nameOf(parent) == "Chest" && name.EndsWith("Arm")) thick = 0.06f;   // 肩 (胸 → 腕の付け根)
            part(parent, $"{name} Part", cylinder, body, offset * 0.5f, basis(offset, Vector3.UnitZ), new Vector3(thick, offset.Length() * 0.5f, thick * (name is "Spine" or "Chest" ? 0.7f : 1)));
        }
        var head = bones.First(b => nameOf(b) == "Head");
        part(head, "Head Part", sphere, body, new Vector3(0, 0.11f, 0), Quaternion.Identity, new Vector3(0.2f, 0.23f, 0.21f));
        var hips = bones.First(b => nameOf(b) == "Hips");
        part(hips, "Hips Part", sphere, skirt, new Vector3(0, -0.01f, 0), Quaternion.Identity, new Vector3(0.3f, 0.16f, 0.24f));
        return parts;
    }

    private static string materialJson(Vector4 color, float roughness)
    {
        static string f(float v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "{\n  \"format\": \"GameEngineMaterial\",\n  \"version\": 1,\n" +
               $"  \"color\": [{f(color.X)}, {f(color.Y)}, {f(color.Z)}, {f(color.W)}],\n" +
               $"  \"texture\": null,\n  \"metallic\": 0,\n  \"roughness\": {f(roughness)},\n  \"transparent\": false,\n  \"doubleSided\": true\n}}\n";
    }
}
