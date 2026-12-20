using System.Numerics;
using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// v7.9 L2D2 : Live2D のモデルの見本と計測 (--scene live2d。Live2D.dll が無ければモデルは出ない)
//   --live2d-model <model3.json> : 出すモデル (既定 : リポジトリの CubismSample_hiyori_ja/hiyori_pro)
//   --live2d-count N             : N 体を並べる (板。既定 1)
//   --live2d-size W              : 描くテクスチャの大きさ (既定 1024)
//   --live2d-ui on|off           : 1 体目を UI (右下) にも出す (既定 on)
//   1 / 2 : Idle 以外のモーションのグループ / 表情を順に替える
//   [Live2D] に 起動 3 秒以降の平均 (Live2D の描画パスの GPU / CPU の時間、Live2D.dll の描く / 動かす CPU の時間) を 120 フレームごとに出す
// ==========================================================================
internal static class Live2DBenchmark
{
    public static string DefaultModel()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GameEngine.sln"))) root = root.Parent;
        return root == null ? "" : Path.Combine(root.FullName, "CubismSample_hiyori_ja", "hiyori_pro", "runtime", "hiyori_pro_t11.model3.json");
    }

    public static void Spawn(Engine engine, Model box, string model, int count, int textureSize, bool ui)
    {
        var world = engine.World;
        LightDemo.AddBox(world, box, new Vector3(0, -0.5f, 0), new Vector3(10, 0.25f, 10));
        count = Math.Max(1, count);
        var columns = (int)Math.Ceiling(Math.Sqrt(count));
        var spacing = 1.4f;
        for (int i = 0; i < count; i++)
        {
            var x = (i % columns - (columns - 1) * 0.5f) * spacing;
            var z = (i / columns) * spacing;
            var entity = world.CreateEntity($"Live2D {i}");
            world.Add(entity, new Transform(new Vector3(x, -0.25f, z)));
            world.Add(entity, new Live2DModel(model)
            {
                TextureWidth = textureSize,
                TextureHeight = textureSize,
                Height = 2.0f,
                Pivot = new Vector2(0.5f, 0.0f),
                Billboard = SpriteBillboard.Vertical,
            });
        }
        var image = ui ? new ULive2DImage { ImageSize = new Vector2(320, 320) } : null;
        if (image != null)
        {
            var canvas = new UCanvasPanel();
            var slot = canvas.AddChildToCanvas(image, new Vector2(1280 - 330, 720 - 330), new Vector2(320, 320));
            UI.CreateWidget(canvas, new Vector2(1280, 720)).AddToViewport(10);
        }
        engine.AddSystem(new Live2DBenchmarkSystem(world, image, count, textureSize));
        Profiler.PassTimingEnabled = true;
        Console.WriteLine($"[Live2D] {count} x {Path.GetFileName(model)} ({textureSize}px). 1 : next motion group / 2 : next expression");
    }
}

internal sealed class Live2DBenchmarkSystem : ISystem
{
    private readonly World _world;
    private readonly ULive2DImage? _image;
    private readonly int _count;
    private readonly int _size;
    private readonly List<PassTimingSample> _passes = new();
    private int _frames, _expression, _motion;
    private double _gpu, _cpu, _draw, _update, _frameMs;

    public Live2DBenchmarkSystem(World world, ULive2DImage? image, int count, int size)
    {
        _world = world;
        _image = image;
        _count = count;
        _size = size;
    }

    public void Update(World world)
    {
        // 1 体目を UI にも出す
        Live2DInstance? first = null;
        foreach (ref var m in world.GetPool<Live2DModel>().Components) { first = m.Instance; break; }
        if (_image != null && _image.Source != first) _image.Source = first;

        if (Input.GetKeyDown(Keys.D1) && first != null)
        {
            var groups = first.MotionGroups.Where(g => g != "Idle").ToArray();
            if (groups.Length > 0)
            {
                var group = groups[_motion++ % groups.Length];
                foreach (ref var m in world.GetPool<Live2DModel>().Components) m.Instance?.StartRandomMotion(group, Live2DMotionPriority.Normal);
                Console.WriteLine($"[Live2D] motion {group}");
            }
        }
        if (Input.GetKeyDown(Keys.D2) && first != null && first.Expressions.Count > 0)
        {
            var name = first.Expressions[_expression++ % first.Expressions.Count];
            foreach (ref var m in world.GetPool<Live2DModel>().Components) m.Expression = name;
            Console.WriteLine($"[Live2D] expression {name}");
        }

        if (Time.TotalTime < 3.0) return;
        _passes.Clear();
        Profiler.ReadPassTimings(_passes);
        foreach (var pass in _passes)
        {
            if (pass.Name != "Live2D" || !pass.HasGpu) continue;
            _gpu += pass.GpuMilliseconds;
            _cpu += pass.CpuMilliseconds;
        }
        var stats = Live2DInstance.GetStats();
        _draw += stats.DrawCpuMilliseconds;
        _update += stats.UpdateCpuMilliseconds;
        _frameMs += Time.DeltaTime * 1000.0;
        _frames++;
        if (_frames % 120 == 0)
        {
            Console.WriteLine($"[Live2D] {_count} models {_size}px : {_frames} frames, frame {_frameMs / _frames:F3} ms, Live2D pass GPU {_gpu / _frames:F3} ms / " +
                              $"dll draw CPU {_draw / _frames:F3} ms / update CPU {_update / _frames:F3} ms, drawcalls {stats.DrawCalls}, upload {stats.UploadBytes} B");
        }
    }
}
