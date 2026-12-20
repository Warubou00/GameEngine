using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v7.10 L2D3 : Live2D のモデルの板に光線を当てる (クリックで HitArea を調べる)
//   板 (Display = Billboard で、いま出ている物) の四角に当たった一番近い物と、テクスチャの UV、当たった HitArea を返す。
//   UV が当たっても透明な所かもしれないので、HitArea が null なら「板には当たったが、決めた場所ではない」
//
//   // ゲームのコードから (マウスでクリックした所)
//   if (Input.GetMouseButtonDown(MouseButtons.Left) && Live2DPicking.RaycastMouse(World, out var hit) && hit.HitArea == "Body")
//       World.Get<Live2DModel>(hit.Entity).Instance?.StartRandomMotion("Tap@Body");
//   (光線を自分で作る時は GraphicsSettings.ScreenPointToRay / MouseRay → Raycast)
// ==========================================================================

/// <summary>Live2D の板に当たった所</summary>
public readonly record struct Live2DHit(Entity Entity, float Distance, Vector2 Uv, string? HitArea);

public static class Live2DPicking
{
    /// <summary>
    /// 光線 (direction は長さ 1 でなくてよい。距離は direction の長さが単位) が当たった一番近い Live2D の板。無ければ false。
    /// 板の表でも裏でも当たる。HitArea はモデルの HitAreas の中で最初に当たった名前 (無ければ null)
    /// </summary>
    /// <summary>
    /// マウスの下の Live2D の板 (GraphicsSettings.Current.MouseRay の光線で Raycast)。スクリプトのクリックの判定に :
    ///   if (Input.GetMouseButtonDown(MouseButtons.Left) &amp;&amp; Live2DPicking.RaycastMouse(World, out var hit) &amp;&amp; hit.HitArea == "Body") ...
    /// </summary>
    public static bool RaycastMouse(World world, out Live2DHit hit, int camera = 0)
    {
        hit = default;
        return GraphicsSettings.Current is { } graphics && graphics.MouseRay(out var origin, out var direction, camera) && Raycast(world, origin, direction, out hit);
    }

    public static bool Raycast(World world, Vector3 origin, Vector3 direction, out Live2DHit hit, float maxDistance = float.MaxValue)
    {
        hit = default;
        var pool = world.GetPool<Live2DModel>();
        var entities = pool.Entities;
        var components = pool.Components;
        var best = maxDistance;
        var found = false;
        for (int i = 0; i < components.Length; i++)
        {
            ref var m = ref components[i];
            if (!TryHitQuad(ref m, world, entities[i], origin, direction, out var t, out var uv) || t >= best) continue;
            best = t;
            hit = new Live2DHit(entities[i], t, uv, null);
            found = true;
        }
        if (!found) return false;
        var instance = pool.Get(hit.Entity.Id).Instance;
        hit = hit with { HitArea = instance?.HitTestAny(hit.Uv) };
        return true;
    }

    /// <summary>この板に光線が当たるか (t = 光線の上の距離、uv = テクスチャの UV。0,0 = 左上)</summary>
    internal static bool TryHitQuad(ref Live2DModel m, World world, Entity entity, Vector3 origin, Vector3 direction, out float t, out Vector2 uv)
    {
        t = 0;
        uv = default;
        if (!m.HasSentMatrix || m.LoadedInstance == null || !world.IsActive(entity)) return false;
        if (!Matrix4x4.Invert(m.SentMatrix, out var inverse)) return false;
        var o = Vector3.Transform(origin, inverse);
        var d = Vector3.TransformNormal(direction, inverse);
        if (MathF.Abs(d.Z) < 1e-8f) return false;
        t = -o.Z / d.Z;   // 板 (z = 0) に当たる所
        if (t < 0) return false;
        var p = o + d * t;
        if (MathF.Abs(p.X) > 0.5f || MathF.Abs(p.Y) > 0.5f) return false;
        uv = new Vector2(p.X + 0.5f, 0.5f - p.Y);   // Quad の UV (左上 0,0)
        return true;
    }
}
