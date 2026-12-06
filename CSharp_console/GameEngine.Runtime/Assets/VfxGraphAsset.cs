using System.Collections.Concurrent;
using System.Numerics;
using System.Text;
using GameEngine.Imaging.Codecs;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v5.5 VX5 : 読んだ VFX のグラフ (.vfxgraph.json) と、その計算のカーネル (GPU)
//   中身が変わると (SetJson) HLSL を作り直し、別のスレッドでコンパイルする (C++ の Renderer_CreateVfxKernel。メインのスレッドは止めない)
//   出来たら Poll (メインのスレッド。VisualEffectSystem が毎フレーム呼ぶ) で今のカーネルと差し替える (動いている粒はそのまま新しい計算になる)
//   グラフやコンパイルのエラーの時は前のカーネルのまま (Error / NodeErrors に理由)
//   値の並び (RunningLayout) は今のカーネルの物 (新しいカーネルと一緒に差し替える)
// ==========================================================================
public sealed class VfxGraphAsset : IDisposable
{
    public string Path { get; internal set; }
    /// <summary>読んだ JSON (同じ中身なら作り直さない)</summary>
    public string SourceText { get; private set; } = "";
    public ShaderGraph Graph { get; private set; } = VfxGraph.Create();
    /// <summary>最後に作った HLSL とノードのエラー / ピンの型</summary>
    public ShaderGraphResult Result { get; private set; } = new();
    public VfxGraph.Layout Layout { get; private set; } = new();

    /// <summary>今のカーネル (0 = まだ無い)。KernelVersion は差し替えるたびに増える</summary>
    public uint Kernel { get; private set; }
    public int KernelVersion { get; private set; }
    /// <summary>今のカーネルの値の並び / 点の表 (点の表 1 つにつき float4 の配列。xyz = 点 / w = 点の間の長さ)</summary>
    public VfxGraph.Layout RunningLayout { get; private set; } = new();
    public IReadOnlyList<Vector4[]> Points { get; private set; } = Array.Empty<Vector4[]>();
    /// <summary>最後のグラフ / コンパイルのエラー (null = 今のグラフで動いている)</summary>
    public string? Error { get; private set; }
    /// <summary>ノード → エラー (グラフの物 + コンパイルの物)</summary>
    public IReadOnlyDictionary<int, string> NodeErrors { get; private set; } = new Dictionary<int, string>();
    public bool IsCompiling => _task != null || _queued != null;
    /// <summary>最後のコンパイルの時間 (別のスレッド。ms) / 回数</summary>
    public double LastCompileMs { get; private set; }
    public int CompileCount { get; private set; }

    private Task<(uint Kernel, string? Error, double Ms)>? _task;
    private (string Source, VfxGraph.Layout Layout, ShaderGraphResult Result)? _running;   // コンパイル中の物
    private (string Source, VfxGraph.Layout Layout, ShaderGraphResult Result)? _queued;    // コンパイル中に変わった物 (終わったら次に)
    private string _kernelSource = "";
    private bool _disposed;
    /// <summary>テスト用 : コンパイルする HLSL を変える (エラーがノードに戻るかを見る)</summary>
    public Func<string, string>? SourceFilter { get; set; }
    /// <summary>今のカーネルで動いている効果がある (VisualEffectSystem のスロットに入っている)</summary>
    public bool IsRunning => VisualEffectSystem.IsGraphRunning(this);

    // 動いているコンパイル (Engine を閉じる前に待つ。C++ を解放した後に終わらないように)
    private static readonly ConcurrentDictionary<Task, byte> s_tasks = new();

    internal VfxGraphAsset(string path) => Path = path;

    /// <summary>中身を差し替える (読んだ時 / ファイルが変わった時 / エディターが保存した時)。HLSL を作り、エラーが無ければコンパイルを始める</summary>
    public void SetJson(string json)
    {
        SourceText = json;
        Graph = VfxGraph.FromJson(json);
        Regenerate();
    }

    /// <summary>今の Graph から作り直す</summary>
    public void Regenerate()
    {
        var (result, layout) = VfxGraph.Generate(Graph);
        Result = result;
        Layout = layout;
        NodeErrors = new Dictionary<int, string>(result.Errors);
        if (result.Error != null) { Error = result.Error; return; }
        var source = SourceFilter?.Invoke(result.Source) ?? result.Source;
        if (_task == null && source == _kernelSource && Kernel != 0)
        {
            // 同じ HLSL が動いている (値の既定値だけ変わった時など) : コンパイルせず、値の並びだけ替える
            Error = null;
            RunningLayout = layout;
            return;
        }
        var request = (source, layout, result);
        if (_task != null) { _queued = request; return; }
        start(request);
    }

    private void start((string Source, VfxGraph.Layout Layout, ShaderGraphResult Result) request)
    {
        _running = request;
        var source = request.Source;
        var task = Task.Run(() => compile(source));
        _task = task;
        s_tasks[task] = 0;
        task.ContinueWith(t => s_tasks.TryRemove(t, out _), TaskScheduler.Default);
    }

    // 別のスレッド
    private static unsafe (uint Kernel, string? Error, double Ms) compile(string source)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var bytes = Encoding.UTF8.GetBytes(source + "\0");
        var error = new byte[8192];
        uint kernel;
        fixed (byte* s = bytes)
        fixed (byte* e = error)
            kernel = NativeMethods.Renderer_CreateVfxKernel(s, e, (uint)error.Length);
        var length = Array.IndexOf(error, (byte)0);
        var message = Encoding.UTF8.GetString(error, 0, length < 0 ? error.Length : length).Trim();
        return (kernel, kernel != 0 ? null : message.Length > 0 ? message : "The VFX kernel was not created", System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    /// <summary>終わったコンパイルを受け取る (メインのスレッド)。戻り値 = カーネルを差し替えた</summary>
    public bool Poll(AssetManager? assets = null)
    {
        if (_task == null || !_task.IsCompleted) return false;
        var (kernel, error, ms) = _task.Result;
        var request = _running!.Value;
        _task = null;
        _running = null;
        var swapped = false;
        CompileCount++;
        LastCompileMs = ms;
        if (_disposed)
        {
            if (kernel != 0) NativeMethods.Renderer_DestroyVfxKernel(kernel);
            return false;
        }
        if (kernel != 0)
        {
            if (Kernel != 0) NativeMethods.Renderer_DestroyVfxKernel(Kernel);
            Kernel = kernel;
            KernelVersion++;
            _kernelSource = request.Source;
            RunningLayout = request.Layout;
            Points = request.Layout.PointCaches.Select(p => loadPoints(assets, p)).ToArray();
            if (ReferenceEquals(Result, request.Result)) Error = null;
            swapped = true;
        }
        else if (ReferenceEquals(Result, request.Result))
        {
            // コンパイルのエラー → ノード
            Error = error;
            var nodes = new Dictionary<int, string>(Result.Errors);
            foreach (var (id, message) in ShaderGraph.ErrorsByNode(error)) nodes[id] = nodes.TryGetValue(id, out var before) ? $"{before}\n{message}" : message;
            NodeErrors = nodes;
            Console.WriteLine($"[VFX] Graph not compiled : {Path}\n{error}");
        }
        if (_queued is { } next)
        {
            _queued = null;
            start(next);
        }
        return swapped;
    }

    /// <summary>コンパイルが終わるまで待つ (テスト / 書き出したゲームの初めのフレーム)。timeout を過ぎたら false</summary>
    public bool WaitForCompile(int timeoutMs = 10000, AssetManager? assets = null)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (IsCompiling)
        {
            var task = _task;
            if (task != null && !task.Wait((int)Math.Max(0, end - Environment.TickCount64))) return false;
            Poll(assets);
            if (Environment.TickCount64 > end) return !IsCompiling;
        }
        return true;
    }

    /// <summary>動いている全部のコンパイルを待つ (Engine を閉じる前)</summary>
    public static void WaitAll(int timeoutMs = 10000)
    {
        var tasks = s_tasks.Keys.ToArray();
        if (tasks.Length > 0) Task.WaitAll(tasks, timeoutMs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queued = null;
        if (Kernel != 0) NativeMethods.Renderer_DestroyVfxKernel(Kernel);
        Kernel = 0;
    }

    // ---------------------------------------------------------------------
    // 点の表 : 画像の明るい所 (明るさ × アルファ がしきい値より上) の画素の真ん中。幅 Width m、エミッターの XY 面の真ん中に置く
    //   並びは決まった乱数で混ぜる (T = 粒の Random で選ぶと、どの点にも同じくらい行く)。多すぎる時は混ぜた前から MaxPoints 個
    // ---------------------------------------------------------------------
    private static Vector4[] loadPoints(AssetManager? assets, VfxGraph.PointCacheSlot slot)
    {
        if (string.IsNullOrWhiteSpace(slot.Texture)) return Array.Empty<Vector4>();
        try
        {
            var file = assets?.ResolveFile(slot.Texture) ?? slot.Texture;
            var image = ImageCodec.Load(file).Image;
            int w = image.Width, h = image.Height;
            var cell = slot.Width / Math.Max(1, w);
            var points = new List<Vector4>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var (r, g, b, a) = image.GetPixel(x, y);
                    var value = (0.2126f * r + 0.7152f * g + 0.0722f * b) * a;
                    if (value <= slot.Threshold) continue;
                    points.Add(new Vector4((x + 0.5f - w * 0.5f) * cell, (h * 0.5f - y - 0.5f) * cell, 0.0f, cell));
                }
            // 決まった乱数で混ぜる (Fisher-Yates。種 = 画像のパス)
            uint seed = 2166136261u;
            foreach (var c in slot.Texture) seed = (seed ^ c) * 16777619u;
            for (int i = points.Count - 1; i > 0; i--)
            {
                seed = seed * 1664525u + 1013904223u;
                var j = (int)((seed >> 8) % (uint)(i + 1));
                (points[i], points[j]) = (points[j], points[i]);
            }
            if (points.Count > slot.MaxPoints) points.RemoveRange(slot.MaxPoints, points.Count - slot.MaxPoints);
            return points.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ImageFormatException or NotSupportedException or ArgumentException)
        {
            Console.WriteLine($"[VFX] Point cache image not read : {slot.Texture} ({ex.Message})");
            return Array.Empty<Vector4>();
        }
    }

    public override string ToString() => Path;
}
