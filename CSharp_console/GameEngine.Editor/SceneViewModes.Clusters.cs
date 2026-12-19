using System.Numerics;
using GameEngine.Rendering;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v7.8 ST5 : 塊 (クラスター) の表示 (シーンビューの View のプルダウンの「Clusters」)
//   物を塊ごとの色で塗る (ScenePass.Clusters)。塊の無い物 (小さい / 曲げる物) は物ごとに 1 色
//   GPU カリングで省いた塊は描かれないので、視点を動かすと画面の外 / 背向き / 隠れた塊が消えるのが分かる
//   (シーンビューのカメラで見ている間は、省いた所は見えない : 塊の分かれ方と、残った数を見る)
//   右下に カメラで描いた三角形 (カリングの後) / 描画の数 / 塊の数 / 影の三角形
// ==========================================================================
internal sealed class ClusterViewMode : SceneViewMode
{
    public const string ModeName = "Clusters";
    private readonly List<(string Name, double Value)> _values = new();

    public override RenderPipeline? CreatePipeline() => new ClusterPipeline();

    public override void OnEnable() => Engine.Graphics.ClusterView = true;
    public override void OnDisable() => Engine.Graphics.ClusterView = false;

    public override void OnOptionsGUI()
    {
        var enabled = ProjectSettings.Current.Rendering.ClusterCulling;
        if (ImGui.Checkbox("Cluster Culling (project)", ref enabled)) ProjectSettings.Current.Rendering.ClusterCulling = enabled;
        if (!Engine.Graphics.GpuCulling) { ImGui.SameLine(); ImGui.TextDisabled("(needs GPU culling)"); }
    }

    public override void OnOverlayGUI(ImDrawListPtr draw, Vector2 min, Vector2 size)
    {
        Profiler.ReadValues(_values);
        double drawn = -1, draws = -1, clusterDraws = 0, clusterTriangles = 0, shadow = -1;
        foreach (var (name, value) in _values)
        {
            switch (name)
            {
            case "Camera triangles drawn": drawn = value; break;
            case "Camera draws": draws = value; break;
            case "Cluster draws": clusterDraws = value; break;
            case "Cluster triangles": clusterTriangles = value; break;
            case "Shadow triangles": shadow = value; break;
            }
        }
        var total = Profiler.GetFrame(out var frame) ? (double)frame.Triangles : -1;
        var white = ImGui.ColorConvertFloat4ToU32(new Vector4(0.85f, 0.85f, 0.85f, 1.0f));
        var blue = ImGui.ColorConvertFloat4ToU32(new Vector4(0.6f, 0.7f, 1.0f, 1.0f));
        var items = new List<(uint Color, string Label)>
        {
            (white, total >= 0 && drawn >= 0 ? $"Camera : {drawn:N0} of {total:N0} tris drawn ({draws:N0} draws)" : "Camera : (needs GPU culling)"),
            (white, $"Clusters : {clusterDraws:N0} ({clusterTriangles:N0} tris before culling)"),
        };
        if (shadow >= 0) items.Add((blue, $"Shadows : {shadow:N0} tris"));
        if (!ProjectSettings.Current.Rendering.ClusterCulling) items.Add((white, "Cluster Culling is off (Project Settings > Rendering)"));
        DrawLegend(draw, min, size, "Clusters", items.ToArray());
    }

    private sealed class ClusterPipeline : RenderPipeline
    {
        private static readonly Vector4 Background = new(0.09f, 0.09f, 0.11f, 1.0f);
        private RenderTexture? _color;
        private FullscreenShader? _copy;
        public override string Name => "Clusters";
        protected override void Initialize(GraphicsSettings settings) { }

        protected override void Render(RenderCommandBuffer cmd, GraphicsSettings settings)
        {
            _color ??= RenderTexture.Create(RenderTextureFormat.RGBA8, 1.0f, Background, name: "Clusters");
            _copy  ??= FullscreenShader.Load("../Shader/postProcess.shader", "PSComposite");
            using (cmd.BeginPass("Clusters"))
            {
                cmd.SetRenderTarget(_color, RenderTexture.SceneDepth);
                cmd.ClearColor(Background);
                cmd.ClearDepth();
                cmd.DrawScene(ScenePass.Clusters, RenderQueue.Opaque);
                cmd.DrawScene(ScenePass.Clusters, RenderQueue.Transparent);
            }
            cmd.SetRenderTarget(settings.CameraTarget);
            cmd.DrawFullscreen(_copy, [_color], []);
        }

        public override void Dispose()
        {
            _color?.Dispose();
            _color = null;
            base.Dispose();
        }
    }
}
