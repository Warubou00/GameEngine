using System.Numerics;
using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// v5.3 VX3 : VFX の Ribbon / Beam の見本 (シーン : Assets/Scenes/vfx_trail_beam.scene.json。エディターの Assets > Create VFX Samples で作る)
//   VfxSwing     : 付けた物を Y 軸の周りに左右へ振る (剣の柄。子の Trail の VisualEffect が Ribbon の軌跡を描く)
//   VfxLightning : 付けた物の VisualEffect のパラメーター "Target" (ビームの終わりの点。World) を、地面の上で円を描くように動かす
//                  "Strike Point" という名前の物があれば、その位置も合わせる
// ==========================================================================
public struct VfxSwing : IComponent
{
    [Tooltip("Swings per second (left -> right -> left)")]
    public float Speed = 0.45f;
    [Tooltip("Half of the swing (degrees)")]
    public float Angle = 100;
    [Tooltip("Up and down (degrees)")]
    public float Tilt = 20;
    [HideInInspector] public float Elapsed;

    public VfxSwing()
    {
    }
}

[GameSystem]
public sealed class VfxSwingSystem : Behaviour<VfxSwing>
{
    protected override void Update(ref VfxSwing swing)
    {
        swing.Elapsed += Time.DeltaTime;
        var phase = swing.Elapsed * swing.Speed * MathF.Tau;
        var yaw   = MathF.Sin(phase) * swing.Angle * MathEx.Deg2Rad;
        var pitch = MathF.Sin(phase * 2.0f) * swing.Tilt * MathEx.Deg2Rad;
        ref var t = ref World.Get<Transform>(Entity);
        t.Rotation = Quaternion.CreateFromYawPitchRoll(yaw, pitch, 0);
    }
}

public struct VfxLightning : IComponent
{
    [Tooltip("Center of the circle on the ground (world)")]
    public Vector3 Center = new(1.6f, 0.02f, 0.4f);
    public float Radius = 1.1f;
    [Tooltip("Turns per second")]
    public float Speed = 0.15f;
    [HideInInspector] public float Elapsed;

    public VfxLightning()
    {
    }
}

[GameSystem]
public sealed class VfxLightningSystem : Behaviour<VfxLightning>
{
    protected override void Update(ref VfxLightning lightning)
    {
        lightning.Elapsed += Time.DeltaTime;
        var a = lightning.Elapsed * lightning.Speed * MathF.Tau;
        var target = lightning.Center + new Vector3(MathF.Cos(a) * lightning.Radius, 0.0f, MathF.Sin(a) * lightning.Radius * 0.7f);
        if (World.Has<VisualEffect>(Entity)) World.Get<VisualEffect>(Entity).SetVector("Target", target);
        var marker = Find("Strike Point");
        if (marker) marker.Transform.Position = target;
    }
}
