using System.Numerics;
using GameEngine.Rendering;

namespace GameEngine.Editor;

// ==========================================================================
// 置いたばかりの物が、最初の 1 コマからマテリアル付きで描かれるか (v8.3.4)
//   --editor-test --editor-test-section spawn-material
//   以前は 1 コマだけモデルのマテリアル (白) で描かれ、弾や魔法を出すたびに白い箱が光った
//   エディターの操作や UI のイベントで置いた物は、行列ができる前に描かれて、1 コマだけ原点に出ていた
//   描画オブジェクトができたフレームの窓を撮り、何フレームも後の絵と比べる。環境変数 SPAWN_MATERIAL_SAVE=フォルダ : 絵を PNG で残す
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> spawnMaterial()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        _app.CloseToolWindowsForTest();
        var assets = _app.Engine.Assets;
        var database = _app.Database;
        var save = Environment.GetEnvironmentVariable("SPAWN_MATERIAL_SAVE");
        Directory.CreateDirectory(database.FullPath(AmbientTestFolder));
        toonNewScene();
        for (int i = 0; i < 2; i++) yield return 0;

        // 白の反対の、暗い色 : 普通のマテリアル / 自分のシェーダー (不透明 / 半透明)
        var dark = assets.CreateMaterialAsset(AmbientTestFolder, "Dark");
        dark.Color = new Vector4(0.02f, 0.02f, 0.02f, 1.0f);
        dark.Apply();
        var materials = new List<Material> { dark };
        foreach (var (name, header) in new[] { ("SpawnOpaque", ""), ("SpawnAlpha", "// @queue transparent\n// @blend alpha\n") })
        {
            var path = $"{AmbientTestFolder}/{name}.hlsl";
            File.WriteAllText(database.FullPath(path), $"{header}float4 Surface(SurfaceInput IN) {{ return float4(0.02f, 0.02f, 0.02f, 0.9f); }}");
            database.Refresh();
            var material = assets.CreateMaterialAsset(AmbientTestFolder, name);
            material.Shader = path;
            material.Apply();
            materials.Add(material);
        }
        toonCameraAndSun(RenderPath.Forward, AntiAliasing.None, false, Tonemapper.None, 30.0f, 45.0f);
        _app.SetEditorCamera(new Vector3(0, 1.5f, -6.0f), 0.0f, 0.0f);
        _app.Selected = Entity.Null;

        // 1 回目は読み込み (シェーダーのコンパイルなど) を済ませる。2 回目で見る
        List<Entity> spawn()
        {
            var list = new List<Entity>();
            for (int i = 0; i < materials.Count; i++)
            {
                var entity = toonPrimitive(PrimitiveShape.Cube, materials[i], new Vector3((i - 1) * 2.0f, 1.5f, 0), new Vector3(1.6f), $"Spawn {i}");
                World.Get<MeshRenderer>(entity).CastShadows = false;
                list.Add(entity);
            }
            _app.Selected = Entity.Null;   // 選択の枠と矢印を絵に入れない
            return list;
        }
        void remove(List<Entity> list) { for (int i = list.Count - 1; i >= 0; i--) Hierarchy.DestroyWithChildren(World, list[i]); }
        var objects = spawn();
        for (int i = 0; i < 20; i++) yield return 0;
        remove(objects);
        for (int i = 0; i < 10; i++) yield return 0;

        // 窓を撮ると、Windows が最後に合成した絵が写る。合成 (約 16 ms おき) を待たないと、1 つ前のフレームが写ることがある
        (byte[] Pixels, int Width, int Height) shot(string name)
        {
            Thread.Sleep(60);
            return captureEditorWindow(save == null ? null : Path.Combine(save, $"spawn_{name}.png"));
        }
        string state() => string.Join(" ", objects.Select(e => World.Get<MeshRenderer>(e) is var r ? $"{r.IsCreated}/{r.IsMaterialApplied}/{r.AppliedObjectFlags}" : ""));
        bool ready() => objects.All(e => World.Get<MeshRenderer>(e) is { IsCreated: true, IsMaterialApplied: true, AppliedObjectFlags: 1 });

        var empty = shot("empty");
        // エディターの GUI の所 (行列の計算の後) で置くので、そのフレームはまだ出ない。以前は 1 フレームだけ原点に白く出た
        objects = spawn();
        yield return 0;
        var waiting = shot("waiting");
        var (_, _, waitTotal, _, early, _) = compareWindows(empty, waiting);
        check(waitTotal > 0 && early < waitTotal / 2000, $"[spawn-material] an object without a matrix is not drawn at the origin ({early} of {waitTotal} pixels differ from the empty scene; {state()})");
        yield return 0;
        var (firstReady, firstState) = (ready(), state());
        var first = shot("first");
        for (int i = 0; i < 12; i++) yield return 0;
        var later = shot("later");
        check(firstReady, $"[spawn-material] a new object has its materials and shadow flags in the frame it is created ({firstState})");
        report("a new object", first, later);

        // 無効 → 有効 も描画オブジェクトを作り直す
        foreach (var e in objects) World.SetActive(e, false);
        for (int i = 0; i < 6; i++) yield return 0;
        foreach (var e in objects) World.SetActive(e, true);
        yield return 0;
        (firstReady, firstState) = (ready(), state());
        first = shot("enabled");
        check(firstReady, $"[spawn-material] an object that is enabled again has them too ({firstState})");
        report("an object that is enabled again", first, later);

        void report(string what, (byte[] Pixels, int Width, int Height) a, (byte[] Pixels, int Width, int Height) b)
        {
            var (_, _, total, _, visible, _) = compareWindows(empty, b);
            var (_, _, _, _, different, worst) = compareWindows(a, b);
            check(total > 0 && visible > total / 50 && different < total / 2000, $"[spawn-material] {what} looks the same in its first frame ({different} of {total} pixels differ, worst {worst}; the objects cover {visible})");
        }

        ambientCleanup();
        for (int i = 0; i < 2; i++) yield return 0;
    }
}
