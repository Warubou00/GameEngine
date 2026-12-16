using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v7.6 ST2 : LOD の表示 (シーンビューの View のプルダウンの「LOD」)
//   LOD のあるモデルの MeshRenderer に、今描いている LOD の色の箱を描く (0 緑 / 1 黄 / 2 橙 / 3〜 赤)
//   右下に LOD ごとの数と三角形の数。描き方は普段のまま (線を足すだけ)
//   v7.7 ST3 : 影で描いた三角形の数 / 小さくて影に描かなかった数 (GPU カリングの結果。数フレーム前) と Shadow Lod Offset
// ==========================================================================
internal sealed class LodViewMode : SceneViewMode
{
    public const string ModeName = "LOD";
    public bool ShowBoxes = true;

    private readonly int[] _objects = new int[ModelLods.MaxLevels];
    private readonly long[] _triangles = new long[ModelLods.MaxLevels];

    public override void OnOptionsGUI()
    {
        ImGui.Checkbox("Boxes", ref ShowBoxes);
        var bias = ProjectSettings.Current.Rendering.LodBias;
        ImGui.SetNextItemWidth(140);
        if (ImGui.SliderFloat("Lod Bias (project)", ref bias, 0.1f, 10.0f, "%.2f", ImGuiSliderFlags.Logarithmic)) ProjectSettings.Current.Rendering.LodBias = bias;
        var offset = ProjectSettings.Current.Rendering.Shadows.LodOffset;
        ImGui.SetNextItemWidth(140);
        if (ImGui.SliderInt("Shadow Lod Offset (project)", ref offset, 0, 3)) ProjectSettings.Current.Rendering.Shadows.LodOffset = offset;
    }

    private readonly List<(string Name, double Value)> _values = new();

    public override void OnUpdate()
    {
        Array.Clear(_objects);
        Array.Clear(_triangles);
        var assets = Engine.Assets;
        var renderers = World.GetPool<MeshRenderer>();
        var transforms = World.GetPool<Transform>();
        var entities = renderers.Entities;
        var components = renderers.Components;
        for (int i = 0; i < components.Length; i++)
        {
            ref var renderer = ref components[i];
            if (!renderer.IsCreated || assets.GetLods(renderer.Model) is not { } info) continue;
            var level = Math.Clamp(renderer.CurrentLod, 0, ModelLods.MaxLevels - 1);
            _objects[level]++;
            _triangles[level] += level < info.Triangles.Length ? info.Triangles[level] : 0;
            if (!ShowBoxes) continue;
            ref var transform = ref transforms.TryGet(entities[i].Id, out var found);
            var matrix = found ? transform.Matrix : Matrix4x4.Identity;
            if (!found || !Matrix4x4.Decompose(matrix, out var scale, out var rotation, out _)) continue;
            var c = Inspector.LodColor(level);
            DebugDraw.WireBox(Vector3.Transform(info.Center, matrix), rotation, info.Extents * scale, DebugDraw.Color(c.X, c.Y, c.Z));
        }
    }

    public override void OnOverlayGUI(ImDrawListPtr draw, Vector2 min, Vector2 size)
    {
        var items = new List<(uint Color, string Label)>();
        for (int k = 0; k < ModelLods.MaxLevels; k++)
        {
            if (_objects[k] == 0 && k > 2) continue;
            items.Add((ImGui.ColorConvertFloat4ToU32(Inspector.LodColor(k)), $"LOD {k} : {_objects[k]} objects, {_triangles[k]:N0} tris"));
        }
        // v7.7 ST3 : 影 (C++ の計測値。GPU カリングで影を描いた時だけ)
        Profiler.ReadValues(_values);
        double shadowTriangles = -1, smallCasters = 0;
        foreach (var (name, value) in _values)
        {
            if (name == "Shadow triangles") shadowTriangles = value;
            else if (name == "Shadow small casters culled") smallCasters = value;
        }
        if (shadowTriangles >= 0)
            items.Add((ImGui.ColorConvertFloat4ToU32(new Vector4(0.6f, 0.7f, 1.0f, 1.0f)), $"Shadows : {shadowTriangles:N0} tris, {smallCasters:N0} small casters skipped"));
        DrawLegend(draw, min, size, "Mesh LOD", items.ToArray());
    }
}
