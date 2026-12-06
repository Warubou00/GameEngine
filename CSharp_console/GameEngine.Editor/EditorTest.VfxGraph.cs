using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace GameEngine.Editor;

// ==========================================================================
// v5.5 VX5 の確認 (--editor-test-section vfx-graph / vfx-graph-view) : 自分のモジュール (VFX のグラフ)
//   1. グラフ → HLSL : 既定のグラフ / 値の並び / シェーダーグラフの表に VFX のノードが混ざらない
//   2. エラー : グラフのエラーと HLSL のコンパイルのエラーがノードに戻る (前のカーネルのまま動く)
//   3. 別のスレッドのコンパイル : 読む時にメインのスレッドを止めない / 2 回目からのコンパイルが 300 ms 以下
//   4. 自分の値 : 生まれた時に書いた値を毎フレーム読める (半分の粒に印 → Update で印の粒を消す → 生きている数が半分くらい)
//   5. 値 : VisualEffect の SetFloat がグラフの Float Parameter に届く
//   6. 保存すると動いている効果のカーネルが替わる (粒はそのまま)
//   7. 見本 : 字に集まる粒 (Letters.png / GatherLetters) とシーン。書き直しても同じバイト列
//   8. エディター : VFX Graph の窓で開ける、VFX Editor の Custom のモジュール
//   画は vfx-graph-view で撮って見る
// ==========================================================================
internal sealed partial class EditorTest
{
    private const string VfxGraphTestFolder = "Assets/_VfxGraphTest";

    private IEnumerable<int> vfxGraph()
    {
        var database = _app.Database;
        var assets = _app.Engine.Assets;
        var settings = _app.Engine.Graphics.Vfx;
        _app.CloseToolWindowsForTest();
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        var settle = Stopwatch.StartNew();
        while ((settings.AliveCount > 0 || settings.EmitterCount > 0 || !settings.StatsValid) && settle.Elapsed.TotalSeconds < 10) yield return 0;
        Console.WriteLine($"[vfx-graph] start : alive {settings.AliveCount}, emitters {settings.EmitterCount} after {settle.Elapsed.TotalSeconds:F1} s");
        Directory.CreateDirectory(database.FullPath(VfxGraphTestFolder));

        // ---------- 1. グラフ → HLSL ----------
        var (defaultResult, defaultLayout) = VfxGraph.Generate(VfxGraph.CreateDefault());
        check(defaultResult.Error == null && defaultResult.Source.Contains("void VfxGraphInit(inout VfxGraphState s)") && defaultResult.Source.Contains("void VfxGraphUpdate(inout VfxGraphState s)") &&
              defaultResult.Source.Contains("s.Velocity +=") && defaultLayout.Parameters.Count == 1 && defaultLayout.Parameters[0] is { Name: "Pull", Size: 1, Component: 0 } && defaultLayout.ParamVectors == 1,
              $"[vfx-graph] the default graph makes VfxGraphInit / VfxGraphUpdate and one parameter Pull ({defaultResult.Error ?? "ok"})");
        check(!ShaderGraph.Library.ContainsKey("GetParticle") && !ShaderGraph.Library.ContainsKey("SetAttribute") && VfxGraph.Library.ContainsKey("Add") && VfxGraph.Library.ContainsKey("GradientNoise") &&
              !VfxGraph.Library.ContainsKey("SampleTexture2D") && !VfxGraph.Library.ContainsKey("Fresnel") && VfxGraph.Library["Add"].Emit == ShaderGraph.Library["Add"].Emit,
              "[vfx-graph] the VFX graph shares the math / noise nodes with ShaderGraph; ShaderGraph's own list has no VFX nodes");
        var glowA = VfxSamples.CreateGlowGraph().Generate();
        var glowB = ShaderGraph.FromJson(VfxSamples.CreateGlowGraph().ToJson()).Generate();
        check(glowA.Error == null && glowA.Source == glowB.Source && !glowA.Source.Contains("VfxGraphState"), "[vfx-graph] a shader graph makes the same code as before (no VFX code in it)");

        // 自分の値の並び : 名前ごとに 1 つ (一番大きい型)、8 個を越えるとエラー
        var many = VfxGraph.Create();
        var update0 = many.Add("Update", new Vector2(600, 0));
        ShaderGraphNode attr(ShaderGraph g, string type, string name, string size, string stage = "Initialize")
        {
            var n = g.Add(type, Vector2.Zero);
            n.Values["Name"] = name;
            n.Values["Type"] = size;
            if (type == "SetAttribute") n.Values["Stage"] = stage;
            return n;
        }
        attr(many, "SetAttribute", "A", "Float3");
        attr(many, "GetAttribute", "A", "Float");
        attr(many, "SetAttribute", "B", "Float4");
        var over = attr(many, "SetAttribute", "C", "Float2");
        var (manyResult, manyLayout) = VfxGraph.Generate(many);
        check(manyLayout.Attributes["A"] == (0, 3) && manyLayout.Attributes["B"] == (3, 4) && manyLayout.AttributeFloats == 9 && manyResult.Errors.ContainsKey(over.Id) && manyResult.Error != null,
              $"[vfx-graph] attributes get places by name (A 0..2, B 3..6); more than 8 floats is an error on the node ({manyResult.Error?.Split('\n')[0]})");

        // ---------- 2. エラー → ノード ----------
        var bad = VfxGraph.CreateDefault();
        var badName = attr(bad, "GetAttribute", "1st", "Float");
        bad.Connect(badName.Id, "X", bad.Nodes.First(n => n.Type == "Multiply").Id, "B");
        var badResult = VfxGraph.Generate(bad).Result;
        check(badResult.Error != null && badResult.Errors.ContainsKey(badName.Id) && badResult.Error.Contains($"node_{badName.Id}:"),
              $"[vfx-graph] a graph error is on its node (#{badName.Id} : {badResult.Errors.GetValueOrDefault(badName.Id)})");

        // HLSL のエラー : 掛け算のノードのコードに壊れた行を入れる → コンパイルのエラーがそのノードに戻る。前のカーネルは動いたまま
        string write(string name, ShaderGraph graph)
        {
            var path = $"{VfxGraphTestFolder}/{name}{VfxGraph.Extension}";
            var file = database.FullPath(path);
            assets.NoteOwnWrite(file);
            File.WriteAllText(file, graph.ToJson(), new UTF8Encoding(false));
            return path;
        }
        var errorPath = write("Broken", VfxGraph.CreateDefault());
        database.Refresh();
        var errorGraph = assets.LoadVfxGraph(errorPath);
        var compiled = errorGraph.WaitForCompile(15000, assets) && errorGraph.Kernel != 0;
        var firstMs = errorGraph.LastCompileMs;
        var goodKernel = errorGraph.Kernel;
        var multiply = errorGraph.Graph.Nodes.First(n => n.Type == "Multiply").Id;
        errorGraph.SourceFilter = source => source.Replace($"#line 1 \"node_{multiply}\"", $"#line 1 \"node_{multiply}\"\n    float broken = undefinedThing;");
        var changedGraph = VfxGraph.CreateDefault();
        changedGraph.Nodes.First(n => n.Type == "FloatParameter").Values["Default"] = "3";
        errorGraph.SetJson(changedGraph.ToJson());
        errorGraph.WaitForCompile(15000, assets);
        check(compiled && errorGraph.Error != null && errorGraph.NodeErrors.ContainsKey(multiply) && errorGraph.Kernel == goodKernel && goodKernel != 0,
              $"[vfx-graph] an HLSL error goes back to node #{multiply} ({errorGraph.NodeErrors.GetValueOrDefault(multiply)?.Split('\n')[0]}); the last good kernel keeps running");
        errorGraph.SourceFilter = null;

        // 値の既定値だけ変えた時 : HLSL は同じなのでコンパイルしない。値の並び (既定値) は替わる
        var defaultOnly = VfxGraph.CreateDefault();
        defaultOnly.Nodes.First(n => n.Type == "FloatParameter").Values["Default"] = "7";
        errorGraph.SetJson(defaultOnly.ToJson());
        var noCompile = !errorGraph.IsCompiling;
        errorGraph.WaitForCompile(15000, assets);
        check(noCompile && errorGraph.Error == null && errorGraph.RunningLayout.Parameters[0].Default.X == 7.0f,
              $"[vfx-graph] changing only a default value needs no compile; the running layout gets the new default ({errorGraph.RunningLayout.Parameters[0].Default.X})");

        // ---------- 3. 別のスレッドのコンパイル ----------
        var timed = new List<double>();
        var mainMs = new List<double>();
        var nonce = Guid.NewGuid().ToString("N");
        errorGraph.SourceFilter = source => source + $"\n// {nonce}\n";   // シェーダーのキャッシュに当たらない (毎回コンパイルする時間を見る)
        for (int i = 0; i < 3; i++)
        {
            var g = VfxGraph.CreateDefault();
            g.Nodes.First(n => n.Type == "Update").Values["Size"] = $"(0.{i + 1}, 0.{i + 1})";   // HLSL が変わる (既定値だけでは変わらない)
            var sw = Stopwatch.StartNew();
            errorGraph.SetJson(g.ToJson());
            mainMs.Add(sw.Elapsed.TotalMilliseconds);
            var compiling = errorGraph.IsCompiling;
            errorGraph.WaitForCompile(15000, assets);
            if (compiling) timed.Add(errorGraph.LastCompileMs);
        }
        errorGraph.SourceFilter = null;
        check(timed.Count == 3 && timed.Max() <= 300.0 && mainMs.Max() < 50.0 && errorGraph.Error == null && errorGraph.Kernel != goodKernel,
              $"[vfx-graph] saving compiles on another thread : compile {string.Join(" / ", timed.Select(t => t.ToString("F0")))} ms (first {firstMs:F0} ms), the main thread waits {mainMs.Max():F1} ms at most");

        // ---------- 4. 自分の値 ----------
        Time.CaptureDeltaTime = 1.0f / 60.0f;
        _app.SetEditorCamera(new Vector3(0, 1.0f, -6.0f), 0, 0);
        ShaderGraph markGraph(bool kill)
        {
            // Initialize : Mark = (乱数 ≥ 0.5) / Update : Kill = Mark
            var g = VfxGraph.Create();
            var random = g.Add("Random", Vector2.Zero);
            var step = g.Add("Step", new Vector2(200, 0));
            var set = attr(g, "SetAttribute", "Mark", "Float");
            g.Connect(random.Id, "Value", step.Id, "In");
            g.Connect(step.Id, "Out", set.Id, "Value");
            var get = attr(g, "GetAttribute", "Mark", "Float");
            var update = g.Add("Update", new Vector2(400, 0));
            if (kill) g.Connect(get.Id, "X", update.Id, "Kill");
            else update.Values["Size"] = "(0.1, 0.1)";
            return g;
        }
        VisualEffectAsset effect(string graph, float rate = 2000.0f)
        {
            var asset = VisualEffectAsset.CreateDefault();
            var e = asset.Emitters[0];
            e.Spawn.Rate = rate;
            e.Initialize.Lifetime = new VfxFloat(2.0f, 2.0f);
            e.Custom = new VfxCustom { Graph = graph };
            asset.Changed();
            return asset;
        }
        Entity spawn(string name, VisualEffectAsset asset, Vector3 at)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(at));
            World.Add(e, new VisualEffect(asset) { Seed = 31 });
            return e;
        }
        var killPath = write("MarkKill", markGraph(true));
        var keepPath = write("MarkKeep", markGraph(false));
        database.Refresh();
        var killGraph = assets.LoadVfxGraph(killPath);
        var keepGraph = assets.LoadVfxGraph(keepPath);
        killGraph.WaitForCompile(15000, assets);
        keepGraph.WaitForCompile(15000, assets);
        var killer = spawn("_VfxGraphKill", effect(killPath), new Vector3(-1, 1, 0));
        var keeper = spawn("_VfxGraphKeep", effect(keepPath), new Vector3(1, 1, 0));
        for (int i = 0; i < 90; i++) yield return 0;
        var killAlive = World.Get<VisualEffect>(killer).AliveCount;
        var keepAlive = World.Get<VisualEffect>(keeper).AliveCount;
        var ratio = keepAlive > 0 ? (double)killAlive / keepAlive : 0.0;
        check(killGraph.Error == null && keepGraph.Error == null && settings.GraphKernels == 2 && settings.GraphAttributes && keepAlive > 1000 && ratio > 0.3 && ratio < 0.7 &&
              killGraph.IsRunning && keepGraph.IsRunning,
              $"[vfx-graph] an attribute set when born is read every frame : kill the marked half -> {killAlive} / {keepAlive} alive ({ratio:P0}), {settings.GraphKernels} kernels");
        World.DestroyEntity(killer);

        // ---------- 5. 値 (SetFloat → Float Parameter) ----------
        var cutGraph = VfxGraph.Create();
        var cut = cutGraph.Add("FloatParameter", Vector2.Zero);
        cut.Values["Name"] = "Cut";
        cut.Values["Default"] = "0";
        var cutUpdate = cutGraph.Add("Update", new Vector2(300, 0));
        cutGraph.Connect(cut.Id, "Value", cutUpdate.Id, "Kill");
        var cutPath = write("Cut", cutGraph);
        database.Refresh();
        assets.LoadVfxGraph(cutPath).WaitForCompile(15000, assets);
        var cutEffect = effect(cutPath);
        cutEffect.Parameters.Add(new VfxParameter { Name = "Cut", Type = VfxParameterType.Float, Value = Vector4.Zero });
        cutEffect.Changed();
        var cutter = spawn("_VfxGraphCut", cutEffect, new Vector3(0, 2, 0));
        for (int i = 0; i < 40; i++) yield return 0;
        var beforeCut = World.Get<VisualEffect>(cutter).AliveCount;
        World.Get<VisualEffect>(cutter).SetFloat("Cut", 1.0f);
        for (int i = 0; i < 20; i++) yield return 0;
        var afterCut = World.Get<VisualEffect>(cutter).AliveCount;
        check(beforeCut > 500 && afterCut < beforeCut / 10, $"[vfx-graph] SetFloat reaches the graph's Float Parameter : Cut 0 -> {beforeCut} alive, Cut 1 -> {afterCut}");
        World.DestroyEntity(cutter);

        // ---------- 6. 保存すると替わる ----------
        var version = keepGraph.KernelVersion;
        var oldKernel = keepGraph.Kernel;
        var edited = markGraph(false);
        edited.Nodes.First(n => n.Type == "Update").Values["Size"] = "(0.2, 0.2)";
        var keepFile = database.FullPath(keepPath);
        assets.NoteOwnWrite(keepFile);
        File.WriteAllText(keepFile, edited.ToJson(), new UTF8Encoding(false));
        var swap = Stopwatch.StartNew();
        var reloaded = assets.ReloadVfxGraph(keepPath);
        while (keepGraph.KernelVersion == version && swap.Elapsed.TotalSeconds < 15) yield return 0;
        var swapMs = swap.Elapsed.TotalMilliseconds;
        for (int i = 0; i < 5; i++) yield return 0;
        var swapAlive = World.Get<VisualEffect>(keeper).AliveCount;
        check(reloaded && keepGraph.KernelVersion == version + 1 && keepGraph.Kernel != oldKernel && keepGraph.IsRunning && swapAlive > 1000 && swapMs < 1000,
              $"[vfx-graph] saving the file swaps the running effect's kernel in {swapMs:F0} ms (compile {keepGraph.LastCompileMs:F0} ms); the particles stay ({swapAlive} alive)");
        World.DestroyEntity(keeper);
        var gone = Stopwatch.StartNew();
        while ((settings.GraphKernels > 0 || settings.AliveCount > 0) && gone.Elapsed.TotalSeconds < 8) yield return 0;
        check(settings.GraphKernels == 0 && !settings.GraphAttributes, $"[vfx-graph] the kernels are not used when the effects are gone ({gone.Elapsed.TotalSeconds:F1} s)");

        // ---------- 7. 見本 ----------
        var written = VfxSamples.Write(database, assets);
        string hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(database.FullPath(path))));
        var newFiles = new[] { VfxSamples.LettersPath, VfxSamples.LettersGraphPath, VfxSamples.GatherLettersPath };
        var hashes = newFiles.ToDictionary(p => p, hash);
        VfxSamples.Write(database, assets);
        var changed = hashes.Where(kv => hash(kv.Key) != kv.Value).Select(kv => Path.GetFileName(kv.Key)).ToList();
        var letters = assets.LoadVfxGraph(VfxSamples.LettersGraphPath);
        letters.WaitForCompile(15000, assets);
        var pointCount = letters.Points.Count > 0 ? letters.Points[0].Length : 0;
        check(changed.Count == 0 && newFiles.All(written.Contains) && written.Contains(VfxSamples.LettersScenePath) && database.Find(VfxSamples.LettersGraphPath)?.Kind == AssetKind.VfxGraph &&
              letters.Error == null && letters.Kernel != 0 && pointCount > 2000 && letters.RunningLayout.Attributes.ContainsKey("Target"),
              $"[vfx-graph] samples : Letters.png ({pointCount} points), GatherLetters graph / effect and the scene; the same bytes when written again ({(changed.Count == 0 ? "yes" : string.Join(", ", changed))})");
        _app.OpenScene(database.FullPath(VfxSamples.LettersScenePath));
        for (int i = 0; i < 3; i++) yield return 0;
        _app.TogglePlay();
        var play = Stopwatch.StartNew();
        var lettersAlive = 0;
        var points = 0;
        while (play.Elapsed.TotalSeconds < 4.0)
        {
            yield return 0;
            lettersAlive = Math.Max(lettersAlive, settings.AliveCount);
            points = Math.Max(points, settings.GraphPoints);
        }
        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        check(lettersAlive > 3000 && points == pointCount, $"[vfx-graph] the letters scene plays ({lettersAlive} alive, {points} points on the GPU)");

        // ---------- 8. エディター ----------
        var opened = _app.OpenVfxGraph(VfxSamples.LettersGraphPath);
        for (int i = 0; i < 10; i++) yield return 0;
        var window = _app.VfxGraphWindow;
        check(opened && window.IsVfx && window.VfxGraph == letters && window.Graph?.Nodes.Count == letters.Graph.Nodes.Count && window.LastCompileMs > 0,
              $"[vfx-graph] the VFX Graph window opens the letters graph ({window.Graph?.Nodes.Count} nodes, compile {window.LastCompileMs:F0} ms)");
        _app.CloseToolWindowsForTest();
        var gather = assets.LoadVisualEffect(VfxSamples.GatherLettersPath);
        var copy = VisualEffectAsset.FromJson(gather.ToJson());
        var noGraph = VisualEffectAsset.FromJson("""{ "Emitters": [ { "Name": "E", "Custom": { "Graph": "" } } ] }""");
        check(copy.Emitters[0].Custom?.Graph == VfxSamples.LettersGraphPath && copy.ToJson() == gather.ToJson() && noGraph.Emitters[0].Custom is { Graph: "", IsUsed: false } &&
              !VisualEffectAsset.CreateDefault().ToJson().Contains("Custom"),
              "[vfx-graph] the Custom module is written and read again; an empty one is kept but not used; an effect without it writes no Custom");

        // 片付け
        foreach (var path in new[] { errorPath, killPath, keepPath, cutPath }) assets.TryLoadVfxGraph(path)?.WaitForCompile(15000, assets);
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        yield return 0;
        try { Directory.Delete(database.FullPath(VfxGraphTestFolder), true); } catch (IOException) { }
        var meta = database.FullPath(VfxGraphTestFolder) + ".meta";
        if (File.Exists(meta)) File.Delete(meta);
        database.Refresh();
        Time.CaptureDeltaTime = 0.0f;
    }

    // 撮影用 (--editor-test-section vfx-graph-view) : 字に集まる粒のシーンを再生したまま 30 秒
    private IEnumerable<int> vfxGraphView()
    {
        VfxSamples.Write(_app.Database, _app.Engine.Assets);
        _app.OpenScene(_app.Database.FullPath(VfxSamples.LettersScenePath));
        yield return 0;
        _app.SetEditorCamera(new Vector3(0, 1.7f, -5.2f), 0, 0);
        _app.TogglePlay();
        var start = DateTime.Now;
        while ((DateTime.Now - start).TotalSeconds < 30) yield return 0;
        _app.TogglePlay();
    }
}
