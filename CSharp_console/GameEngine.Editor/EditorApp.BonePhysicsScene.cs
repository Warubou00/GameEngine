using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v6.7 BP5 : シーンビューの揺れもの (BonePhysics の ShowDebug、または選んでいる物)
//   粒 (白の十字) / 鎖の線 (水色) / 横の拘束 (紫) / 当たり (緑。前の刻みで押し出した当たりは赤)
// ==========================================================================
internal sealed partial class EditorApp
{
    /// <summary>確認用 : 最後のフレームにシーンビューへ描いた揺れものの線の数 / 描いた BonePhysics の数</summary>
    internal int BonePhysicsDebugLines { get; private set; }
    internal int BonePhysicsDebugEntities { get; private set; }
    private readonly List<Entity> _bonePhysicsDebugList = new();

    private void drawBonePhysicsDebug(SceneCamera camera, ImDrawListPtr draw)
    {
        BonePhysicsDebugLines = 0;
        BonePhysicsDebugEntities = 0;
        _bonePhysicsDebugList.Clear();
        var selected = _selected;
        World.ForEach((Entity e, ref BonePhysics bp) => { if (bp.ShowDebug || e == selected) _bonePhysicsDebugList.Add(e); });
        foreach (var e in _bonePhysicsDebugList)
        {
            var particles = _engine.GetBonePhysicsParticles(e);
            if (particles.Length == 0) continue;
            BonePhysicsDebugEntities++;
            void line(Vector3 a, Vector3 b, uint color, float thickness = 1.5f)
            {
                if (camera.Project(a, out var pa) && camera.Project(b, out var pb)) { draw.AddLine(pa, pb, color, thickness); BonePhysicsDebugLines++; }
            }
            var parents = _engine.GetBonePhysicsParticleParents(e);
            for (int i = 0; i < particles.Length; i++)
            {
                var p = particles[i].Simulated;
                if (i < parents.Length && parents[i] >= 0 && parents[i] < particles.Length) line(particles[parents[i]].Simulated, p, 0xFFFFD060u);
                const float s = 0.01f;
                line(p - new Vector3(s, 0, 0), p + new Vector3(s, 0, 0), 0xFFFFFFFFu, 1);
                line(p - new Vector3(0, s, 0), p + new Vector3(0, s, 0), 0xFFFFFFFFu, 1);
            }
            foreach (var (a, b) in _engine.GetBonePhysicsLinks(e))
                if (a >= 0 && b >= 0 && a < particles.Length && b < particles.Length) line(particles[a].Simulated, particles[b].Simulated, 0xCCFF8CF0u, 1);
            foreach (var c in _engine.GetBonePhysicsColliders(e))
            {
                var color = c.Touched ? 0xFF4040FFu : c.Inside ? 0xFFFFD84Cu : 0xFF66FF4Cu;
                if (c.Shape == BonePhysicsColliderShape.Plane)
                {
                    var n = c.B.LengthSquared() > 1e-10f ? Vector3.Normalize(c.B) : Vector3.UnitY;
                    var u = Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
                    var v = Vector3.Cross(n, u);
                    const float h = 0.4f;
                    line(c.A + (u + v) * h, c.A + (u - v) * h, color); line(c.A + (u - v) * h, c.A - (u + v) * h, color);
                    line(c.A - (u + v) * h, c.A - (u - v) * h, color); line(c.A - (u - v) * h, c.A + (u + v) * h, color);
                    continue;
                }
                var axis = c.B - c.A;
                var y = axis.LengthSquared() > 1e-10f ? Vector3.Normalize(axis) : Vector3.UnitY;
                var x = Vector3.Normalize(Vector3.Cross(y, MathF.Abs(y.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
                var z = Vector3.Cross(x, y);
                const int Segments = 16;
                for (int k = 0; k < Segments; k++)
                {
                    float a0 = MathF.Tau * k / Segments, a1 = MathF.Tau * (k + 1) / Segments;
                    var d0 = (x * MathF.Cos(a0) + z * MathF.Sin(a0)) * c.Radius;
                    var d1 = (x * MathF.Cos(a1) + z * MathF.Sin(a1)) * c.Radius;
                    line(c.A + d0, c.A + d1, color, 1);
                    if (c.B != c.A) line(c.B + d0, c.B + d1, color, 1);
                    var e0 = (x * MathF.Cos(a0) + y * MathF.Sin(a0)) * c.Radius;
                    var e1 = (x * MathF.Cos(a1) + y * MathF.Sin(a1)) * c.Radius;
                    line((a0 < MathF.PI ? c.B : c.A) + e0, (a0 < MathF.PI ? c.B : c.A) + e1, color, 1);
                }
                if (c.B != c.A) { line(c.A + x * c.Radius, c.B + x * c.Radius, color, 1); line(c.A - x * c.Radius, c.B - x * c.Radius, color, 1); line(c.A + z * c.Radius, c.B + z * c.Radius, color, 1); line(c.A - z * c.Radius, c.B - z * c.Radius, color, 1); }
            }
        }
    }
}
