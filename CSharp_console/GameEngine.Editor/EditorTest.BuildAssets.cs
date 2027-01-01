using System.Text;

namespace GameEngine.Editor;

// ==========================================================================
// Build Game が、使っているアセットを全部入れるか (v8.3.5)
//   --editor-test --editor-test-section build-assets
//   以前は次の 2 つが漏れて、書き出したゲームに出なかった (エディターでは見えるので気付きにくい)
//     シーンが "xxx.mod.fbx#ノード" とだけ書いているモデル (guid の無い物)
//     Assets のスクリプトだけが指す物 ([PostEffect("Assets/...")] のシェーダーなど)
//   環境変数 BUILD_ASSETS_OUT=フォルダ : 開いているプロジェクトを、BuildSettings.json のとおりに本当に書き出す
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> buildAssets()
    {
        var root = Path.Combine(Path.GetTempPath(), $"tsumugi_build_assets_{Environment.ProcessId}");
        void write(string path, string text)
        {
            var file = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text, new UTF8Encoding(false));
        }
        try
        {
            write("Assets/Scenes/A.scene.json", """{ "entities": [ { "Model": { "path": "Assets/Models/Stage.obj#Chunk_0" } }, { "Model": { "path": "Assets/Models/Stage.obj#Chunk_1" } }, "Assets/Models/Rock #1.obj", "Assets/Models/None.obj#Part" ] }""");
            foreach (var name in new[] { "Stage", "Rock #1", "Code", "Unused", "EditorOnly", "Old" }) write($"Assets/Models/{name}.obj", "# test");
            write("Assets/Look/Wave.posteffect.hlsl", "// test");
            write("Assets/Script/Wave.cs", """[PostEffect("Assets/Look/Wave.posteffect.hlsl")] class Wave { }""");
            write("Assets/Script/Editor/Tool.cs", """class Tool { string A = "Assets/Models/EditorOnly.obj"; }""");
            write("Scripts/Game.cs", """class Game { string A = "Assets/Models/Code.obj#Part"; string B = "Assets/Models/Missing.obj"; }""");
            write("Scripts/Editor/Tool.cs", """class Tool { string A = "Assets/Models/EditorOnly.obj"; }""");
            var small = new AssetDatabase(root);
            small.Refresh();
            var found = new GameBuilder(small).CollectAssets(new BuildSettings { Scenes = { "Assets/Scenes/A.scene.json" } });
            var names = found.Assets.OrderBy(a => a, StringComparer.Ordinal).ToList();
            check(names.Contains("Assets/Models/Stage.obj") && names.Contains("Assets/Models/Rock #1.obj") && names.Contains("Assets/Models/Code.obj"),
                  $"[build-assets] a part of a model (file#node) brings its file, from scenes and from code; a # in a file name is kept ({string.Join(", ", names)})");
            check(names.Contains("Assets/Look/Wave.posteffect.hlsl") && found.ReasonsFor("Assets/Look/Wave.posteffect.hlsl").Contains("Assets/Script/Wave.cs"),
                  "[build-assets] what only a script in Assets names is included");
            check(names.Count == 5 && found.Warnings.Count == 1 && found.Warnings[0].Contains("Missing.obj"),
                  $"[build-assets] nothing else : unused files and the code in Editor folders stay out, a missing file of the code is told ({names.Count} files, {string.Join(" / ", found.Warnings)})");

            // v8.3.6 : 展開すると、全部が同じ日時になる (変換済みのテクスチャが、元の画像より古く見えない)
            var files = new List<(string Name, string File)>();
            for (int i = 0; i < 60; i++)
            {
                write($"Pack/{i}.png.v1.dds", $"cache {i}");
                write($"Pack/{i}.png", new string('x', 20000 + i));
                files.Add(($"Data/{i}.png.v1.dds", Path.Combine(root, $"Pack/{i}.png.v1.dds")));
                files.Add(($"Data/{i}.png", Path.Combine(root, $"Pack/{i}.png")));
            }
            Pak.Write(Path.Combine(root, Pak.FileName), files);
            using (var pak = new Pak.Reader(Path.Combine(root, Pak.FileName))) pak.ExtractAll(Path.Combine(root, "Out"));
            var times = Directory.EnumerateFiles(Path.Combine(root, "Out"), "*", SearchOption.AllDirectories).Select(File.GetLastWriteTimeUtc).ToList();
            check(times.Count == 120 && times.Distinct().Count() == 1, $"[build-assets] unpacked files all get the same time, so a texture cache never looks older than its image ({times.Count} files, {times.Distinct().Count()} times)");
            var (image, cache) = (Path.Combine(root, "Pack/0.png"), Path.Combine(root, "Pack/0.png.v1.dds"));
            File.SetLastWriteTimeUtc(cache, File.GetLastWriteTimeUtc(image).AddSeconds(-5));
            var old = GameBuilder.IsStaleTextureCache(cache);
            File.SetLastWriteTimeUtc(cache, File.GetLastWriteTimeUtc(image).AddSeconds(5));
            check(old && !GameBuilder.IsStaleTextureCache(cache), "[build-assets] a texture cache older than its image is not put in the game");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        yield return 0;

        if (Environment.GetEnvironmentVariable("BUILD_ASSETS_OUT") is not { Length: > 0 } output) yield break;
        var settings = BuildSettings.Load(Path.Combine(_app.Database.ProjectRoot, BuildSettings.FileName));
        settings.OutputFolder = output;
        var builder = new GameBuilder(_app.Database);
        var dependencies = builder.CollectAssets(settings);
        var task = Task.Run(() => builder.Build(settings, dependencies));
        while (!task.IsCompleted) yield return 0;
        var result = task.Result;
        foreach (var warning in result.Warnings) Console.WriteLine($"[Build] warning : {warning}");
        check(result.Ok && File.Exists(result.ExePath), $"[build-assets] {settings.ProductName} is built ({result.AssetCount} assets, {result.Bytes / 1048576} MB, {result.TotalMs / 1000:F1} s) {result.Error}");
    }
}
