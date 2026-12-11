using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v7.2 (TS1) 自分のシェーダーの汎用の機能の確認 (--editor-test-section customshader2)
//   1. ライトの口 (MainLightShadow / AdditionalLight* / AmbientColor / LightingModel / VertexNormal / FrontFacing) を使うシェーダーがコンパイルできる
//   2. @include : 中身が入る / 中の @param も使える / エラーは読んだファイルの行 / 読んだファイルを直すと使っているシェーダーがコンパイルし直す /
//      無いファイル・入れ子の輪 / Build Game の依存に入る
//   3. @group / toggle / @tooltip / @if : 読める / 間違った @if はエラー / toggle の値が保存される / 条件 / まとまりの値を写す・貼る
//   4. Material.CreateInstance : 値が別 / 元は変わらない / Version / シェーダーを読み直すと写しも送り直す / Dispose で数が戻る
//   5. DrawCustom の視錐台のカリング : 画面の外の物は描かない (カリングを切ると描く)
//   6. トーンマップ Neutral で描画が続く
// 撮る (--editor-test-section customshader2-view[-neutral]) : 影 / 点光源 / 段の色を自分のシェーダーで組み立てた絵 (外の PrintWindow で撮る)
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string CustomShader2Folder = "Assets/_CustomShader2Test";

    // 共通のファイル (まとまり / toggle / @if / 関数) と、それを読む本体
    private static string customShader2Common(string extraLine = "") => string.Join("\n",
        "// @group Shadow",
        "// @tooltip Use a second, darker step",
        "// @param toggle UseSecond 0",
        "// @if UseSecond",
        "// @param float SecondLevel 0.25 range(0, 1)",
        "// @endif",
        "// @param color ShadowTint (0.5, 0.4, 0.6)",
        "float3 commonShade(float3 base, float lit)",
        "{",
        extraLine,
        "    return lerp(base * ShadowTint.rgb * (UseSecond > 0.5f ? SecondLevel * 4.0f : 1.0f), base, lit);",
        "}");

    private static string customShader2Main() => string.Join("\n",
        "// @include \"Common.hlsl\"",
        "// @group",
        "// @param color Base (1, 1, 1, 1)",
        "float4 Surface(SurfaceInput IN)",
        "{",
        "    float3 dir, col;",
        "    if (!MainLight(dir, col)) col = 0.0f.xxx;",
        "    const float NoL    = saturate(dot(IN.Normal, -dir));",
        "    const float shadow = MainLightShadow(IN.WorldPosition, IN.Normal);",
        "    float3 extra = 0.0f.xxx;",
        "    const uint n = AdditionalLightCount(IN.WorldPosition);",
        "    for (uint i = 0; i < n; ++i)",
        "    {",
        "        float3 L, c; float a;",
        "        if (AdditionalLight(i, IN.WorldPosition, IN.Normal, L, c, a)) extra += c * a * step(0.3f, dot(IN.Normal, L));",
        "    }",
        "    const float3 base = ToLinear(Base.rgb);",
        "    float3 color = commonShade(base, step(0.5f, NoL * shadow)) * col + base * extra + base * AmbientColor(IN.Normal);",
        "    if (LightingModel() == 0) color = base;",
        "    color *= IN.FrontFacing ? 1.0f : 0.5f;",
        "    return float4(color + 0.0f * IN.VertexNormal, 1.0f);",
        "}");

    private IEnumerable<int> customShader2()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        Directory.CreateDirectory(database.FullPath(CustomShader2Folder));
        var commonPath = $"{CustomShader2Folder}/Common.hlsl";
        var mainPath   = $"{CustomShader2Folder}/Toonish.hlsl";
        File.WriteAllText(database.FullPath(commonPath), customShader2Common());
        File.WriteAllText(database.FullPath(mainPath), customShader2Main());
        database.Refresh();

        // ---------- 1 / 2 / 3. コンパイル、@include、まとまり ----------
        var shader = assets.LoadShader(mainPath);
        var p = shader.Parameters.ToDictionary(x => x.Name);
        check(shader.IsValid && shader.Error == null, $"a shader using the light functions compiles ({Inspector.firstErrors(shader.Error ?? "ok").Split('\n')[0]})");
        check(shader.Includes.Count == 1 && shader.Includes[0] == commonPath, $"@include is resolved next to the file ({string.Join(", ", shader.Includes)})");
        check(p.Count == 4 && p["UseSecond"].Toggle && p["UseSecond"].Type == ShaderParamType.Float && p["UseSecond"].DefaultValue.X == 0 &&
              p["UseSecond"].Group == "Shadow" && p["UseSecond"].Tooltip == "Use a second, darker step" &&
              p["SecondLevel"].Condition == "UseSecond" && p["SecondLevel"].Tooltip == null && p["ShadowTint"].Condition == null && p["ShadowTint"].Group == "Shadow" &&
              p["Base"].Group == null && p["Base"].Slot == 3,
              $"parameters from the include : toggle / @group / @tooltip / @if ({string.Join(", ", shader.Parameters.Select(x => $"{x.Name}:{x.Group}:{x.Condition}"))})");

        // 読んだファイルのエラー : そのファイルの行が出る / 直すと使っているシェーダーがコンパイルし直す
        var version = shader.Version;
        File.WriteAllText(database.FullPath(commonPath), customShader2Common("    float broken = notDefinedHere;"));
        var failed = !assets.ReloadShader(commonPath);
        var error = shader.Error ?? "";
        check(failed && shader.IsValid && error.Contains("Common.hlsl:10:") && error.Contains("notDefinedHere"),
              $"an error in the included file names that file and line ({Inspector.firstErrors(error).Split('\n')[0]})");
        File.WriteAllText(database.FullPath(commonPath), customShader2Common());
        check(assets.ReloadShader(commonPath) && shader.Error == null && shader.Version == version + 1, "fixing the included file recompiles the shader that includes it");

        // 無いファイル / 輪 / 間違った @if
        string write(string name, string text) { var path = $"{CustomShader2Folder}/{name}"; File.WriteAllText(database.FullPath(path), text); return path; }
        write("A.hlsl", "// @include \"B.hlsl\"\nfloat fromA() { return 1; }");
        write("B.hlsl", "// @include \"A.hlsl\"\nfloat fromB() { return 2; }");
        var missingShader = assets.LoadShader(write("Missing.hlsl", "// @include \"Nothing.hlsl\"\nfloat4 Surface(SurfaceInput IN) { return 1; }"));
        var loopShader    = assets.LoadShader(write("Loop.hlsl", "// @include \"A.hlsl\"\nfloat4 Surface(SurfaceInput IN) { return fromA() + fromB(); }"));
        var badIfShader   = assets.LoadShader(write("BadIf.hlsl", "// @if Missing\n// @param float X 1\nfloat4 Surface(SurfaceInput IN) { return X; }"));
        var notToggleShader = assets.LoadShader(write("NotToggle.hlsl", "// @param float Y 1\n// @if Y\n// @param float X 1\nfloat4 Surface(SurfaceInput IN) { return X; }"));
        var reservedShader  = assets.LoadShader(write("Reserved.hlsl", "// @param float MainLightShadow 1\nfloat4 Surface(SurfaceInput IN) { return 1; }"));
        var missing = !missingShader.IsValid && (missingShader.Error ?? "").Contains($"cannot read the @include file '{CustomShader2Folder}/Nothing.hlsl'");
        var loop = loopShader.IsValid && loopShader.Includes.Count == 2;
        var badIf = !badIfShader.IsValid && (badIfShader.Error ?? "").Contains("needs '// @param toggle Missing'");
        var notToggle = !notToggleShader.IsValid;
        var reserved = !reservedShader.IsValid;
        check(missing && loop && badIf && notToggle && reserved, $"missing include / include loop / @if without a toggle / reserved names (missing {missing}, loop {loop}, if {badIf}, notToggle {notToggle}, reserved {reserved})");

        // Build Game の依存 : マテリアル → シェーダー → 読んだファイル
        var material = assets.CreateMaterialAsset(CustomShader2Folder, "Toonish");
        material.Shader = mainPath;
        material.ShaderValues["UseSecond"] = 1.0f;
        material.ShaderValues["ShadowTint"] = new Vector4(0.2f, 0.3f, 0.9f, 1.0f);
        material.ShaderValues["Base"] = new Vector4(1.0f, 0.8f, 0.6f, 1.0f);
        material.Apply();
        material.Save();
        var dependencies = new AssetDependencies(database);
        dependencies.AddScene(material.Path);
        check(dependencies.Assets.Contains(mainPath) && dependencies.Assets.Contains(commonPath), $"Build Game includes the shader and its @include file ({dependencies.Assets.Count} assets)");

        // toggle の値の保存 / 条件 / まとまりの値を写す・貼る
        var reread = new Material();
        reread.FromJson(File.ReadAllText(database.FullPath(material.Path)));
        check(reread.ShaderValues["UseSecond"] is float on && on == 1.0f, "a toggle value is saved as 0 / 1");
        reread.Dispose();
        var showSecond = Inspector.ConditionMet(material, shader, "UseSecond");
        material.ShaderValues["UseSecond"] = 0.0f;
        var hideSecond = !Inspector.ConditionMet(material, shader, "UseSecond") && Inspector.ConditionMet(material, shader, "!UseSecond");
        material.ShaderValues["UseSecond"] = 1.0f;
        check(showSecond && hideSecond, "@if shows a parameter only while its toggle is on (\"!\" = off)");
        var other = assets.CreateMaterialAsset(CustomShader2Folder, "Other");
        other.Shader = mainPath;
        other.Apply();
        Inspector.CopyGroupValues(material, shader, "Shadow");
        var pasted = Inspector.PasteGroupValues(other, shader);
        check(pasted == 3 && other.ShaderValues["UseSecond"] is float u && u == 1.0f && other.ShaderValues["ShadowTint"] is Vector4 tint && tint.Z == 0.9f &&
              !other.ShaderValues.ContainsKey("SecondLevel") && !other.ShaderValues.ContainsKey("Base"),
              $"copy / paste group values (only that group; default values stay default) ({pasted})");
        other.Dispose();
        yield return 0;

        // ---------- 4. 実行時の写し ----------
        var live = Material.LiveCount;
        var instances = assets.MaterialInstanceCount;
        var instance = material.CreateInstance();
        var copyOfCopy = instance.CreateInstance();
        instance.ShaderValues["Base"] = new Vector4(0.1f, 0.2f, 0.3f, 1.0f);
        instance.Apply();
        var original = material.ShaderValues["Base"] is Vector4 b && b.X == 1.0f;
        check(instance.IsInstance && instance.InstanceOf == material && copyOfCopy.InstanceOf == material && instance.Path == "" && instance.ShaderAsset == shader &&
              instance.IsValid && original && Material.LiveCount == live + 2 && assets.MaterialInstanceCount == instances + 2,
              "CreateInstance makes a separate runtime copy (the file's material keeps its values)");
        var instanceVersion = instance.Version;
        File.WriteAllText(database.FullPath(commonPath), customShader2Common("    // touched"));
        assets.ReloadShader(commonPath);
        check(instance.Version > instanceVersion, "recompiling the shader re-applies runtime copies too");
        var materialVersion = material.Version;
        material.ShaderValues["Base"] = new Vector4(0.5f, 0.5f, 0.5f, 1.0f);
        material.Apply();
        if (material.Version > materialVersion) instance.CopyFrom(material);
        check(instance.ShaderValues["Base"] is Vector4 b2 && b2.X == 0.5f, "Version tells a copy that the original changed (CopyFrom)");
        instance.Dispose();
        copyOfCopy.Dispose();
        check(Material.LiveCount == live && assets.MaterialInstanceCount == instances, "disposing the copies returns the counts");
        yield return 0;

        // ---------- 5. 視錐台のカリング ----------
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        var cubes = new List<Entity>();
        for (int i = 0; i < 3; i++)
        {
            var cube = _app.CreatePrimitive(PrimitiveShape.Cube, Entity.Null);
            World.Get<Transform>(cube).Position = new Vector3(-1.5f + 1.5f * i, 0.5f, 0);
            World.Get<Transform>(cube).MarkDirty();
            _app.AssignMaterial(cube, database.Find(material.Path)!);
            cubes.Add(cube);
        }
        _app.SetEditorCamera(new Vector3(0, 1.5f, -6.0f), 0.0f, 10.0f);
        for (int i = 0; i < 4; i++) yield return 0;
        var allDrawn = _app.Engine.Graphics.CustomDrawCount;
        World.Get<Transform>(cubes[2]).Position = new Vector3(0, 0.5f, -200.0f);   // カメラの後ろ
        World.Get<Transform>(cubes[2]).MarkDirty();
        for (int i = 0; i < 4; i++) yield return 0;
        var culled = _app.Engine.Graphics.CustomDrawCount;
        var graphics = _app.Engine.Graphics;
        var culling = graphics.GpuCulling;
        graphics.GpuCulling = false;
        for (int i = 0; i < 4; i++) yield return 0;
        var noCulling = graphics.CustomDrawCount;
        graphics.GpuCulling = culling;
        check(allDrawn == 3 && culled == 2 && noCulling == 3, $"custom-shader objects outside the view are not drawn (in view {allDrawn}, one behind {culled}, culling off {noCulling})");

        // ---------- 6. Neutral ----------
        var tonemapper = graphics.Tonemapper;
        graphics.Tonemapper = Tonemapper.Neutral;
        var frame = Time.FrameCount;
        for (int i = 0; i < 4; i++) yield return 0;
        check(graphics.Tonemapper == Tonemapper.Neutral && Time.FrameCount >= frame + 3 && Enum.GetName(Tonemapper.Neutral) == "Neutral", "the Neutral tonemapper renders");
        graphics.Tonemapper = tonemapper;

        // 片付け
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 2; i++) yield return 0;
        Directory.Delete(database.FullPath(CustomShader2Folder), true);
        if (File.Exists(database.FullPath(CustomShader2Folder) + ".meta")) File.Delete(database.FullPath(CustomShader2Folder) + ".meta");
        database.Refresh();
    }

    // 撮る : 床 (自分のシェーダー) に箱の影、右に赤い点光源、Neutral / ACES。外から PrintWindow で撮り、終わるまで待つ (60 秒)
    private IEnumerable<int> customShader2View(bool neutral)
    {
        for (int i = 0; i < 3; i++) yield return 0;
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        Directory.CreateDirectory(database.FullPath(CustomShader2Folder));
        File.WriteAllText(database.FullPath($"{CustomShader2Folder}/Common.hlsl"), customShader2Common());
        File.WriteAllText(database.FullPath($"{CustomShader2Folder}/Toonish.hlsl"), customShader2Main());
        database.Refresh();
        var material = assets.CreateMaterialAsset(CustomShader2Folder, "ViewToonish");
        material.Shader = $"{CustomShader2Folder}/Toonish.hlsl";
        material.ShaderValues["Base"] = new Vector4(0.9f, 0.9f, 0.9f, 1.0f);
        material.ShaderValues["ShadowTint"] = new Vector4(0.35f, 0.3f, 0.6f, 1.0f);
        material.Apply();
        material.Save();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        var floor = _app.CreatePrimitive(PrimitiveShape.Cube, Entity.Null);
        World.Get<Transform>(floor).Position = new Vector3(0, -0.05f, 0);
        World.Get<Transform>(floor).Scale = new Vector3(12, 0.1f, 12);
        World.Get<Transform>(floor).MarkDirty();
        _app.AssignMaterial(floor, database.Find(material.Path)!);
        var sphere = _app.CreatePrimitive(PrimitiveShape.Sphere, Entity.Null);
        World.Get<Transform>(sphere).Position = new Vector3(-1.2f, 1.0f, 0);
        World.Get<Transform>(sphere).Scale = new Vector3(1.6f);
        World.Get<Transform>(sphere).MarkDirty();
        _app.AssignMaterial(sphere, database.Find(material.Path)!);
        var box = _app.CreatePrimitive(PrimitiveShape.Cube, Entity.Null);   // 普通のシェーダーの箱 (影を落とす)
        World.Get<Transform>(box).Position = new Vector3(1.5f, 0.75f, 0.5f);
        World.Get<Transform>(box).Scale = new Vector3(1.0f, 1.5f, 1.0f);
        World.Get<Transform>(box).MarkDirty();
        var point = _app.CreateLight(EditorApp.LightKind.Point);
        World.Get<Transform>(point).Position = new Vector3(3.5f, 1.0f, -1.5f);
        World.Get<Transform>(point).MarkDirty();
        ref var pl = ref World.Get<PointLight>(point);
        pl.Color = new Vector3(1.0f, 0.2f, 0.1f); pl.Intensity = 6.0f; pl.Range = 5.0f;
        foreach (var e in World.Entities.Where(e => World.Has<Camera>(e)).ToList()) World.Get<Camera>(e).Tonemapper = neutral ? Tonemapper.Neutral : Tonemapper.ACES;
        _app.Engine.Graphics.Tonemapper = neutral ? Tonemapper.Neutral : Tonemapper.ACES;
        _app.SetEditorCamera(new Vector3(0, 3.5f, -7.5f), 0.0f, 22.0f);
        Console.WriteLine($"[Test] customshader2-view ready ({(neutral ? "Neutral" : "ACES")})");
        var end = DateTime.Now.AddSeconds(60);
        while (DateTime.Now < end) yield return 0;
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        Directory.Delete(database.FullPath(CustomShader2Folder), true);
        if (File.Exists(database.FullPath(CustomShader2Folder) + ".meta")) File.Delete(database.FullPath(CustomShader2Folder) + ".meta");
        database.Refresh();
    }
}
