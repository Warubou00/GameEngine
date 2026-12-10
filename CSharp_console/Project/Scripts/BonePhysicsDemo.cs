using System.Numerics;
using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// 揺れもの (Bone Physics、v7.0) の見本 (シーン : Assets/Scenes/bonephysics_demo.scene.json。エディターの Assets > Create Bone Physics Samples で作る)
//   人形 (骨の鎖 : 髪 5 / スカート 8 / リボン 2。体の骨にカプセルの当たり) を、この BonePhysicsDemo で動かす :
//     Circle       : 円を走る (慣性で髪とスカートが外へ流れる)
//     BackAndForth : 左右に往復して端で急に振り向く (振り子のように揺れて戻る)
//     Still        : 止まったまま (風の中に置くと Force Field の風で揺れる)
//     Teleport     : 往復しながら TeleportEvery 秒ごとに遠くへ飛ぶ (BonePhysics.Teleport で形を保って移す)
//   キー : Space 全部の人形を止める / 動かす、R 全部の揺れを Reset
// ==========================================================================
public enum DollMotion { Circle, BackAndForth, Still, Teleport }

public struct BonePhysicsDemo : IComponent
{
    public DollMotion Motion = DollMotion.Circle;
    [Tooltip("Speed (m/s) of the circle / back and forth")]
    public float Speed = 2.5f;
    [Tooltip("Radius of the circle / half the width of the back and forth (m)")]
    public float Size = 1.5f;
    [Tooltip("Teleport : seconds between jumps")]
    public float TeleportEvery = 3;
    [Tooltip("Teleport : how far it jumps along +Z (m)")]
    public float TeleportDistance = 4;

    // 確認用 (Inspector / テスト)
    public int Teleports;
    public int Turns;
    [HideInInspector] public float Time;
    [HideInInspector] public Vector3 Center;
    [HideInInspector] public bool Paused;
    [HideInInspector] public float LastDirection;
    [HideInInspector] public float Yaw;

    public BonePhysicsDemo()
    {
    }
}

[GameSystem]
public sealed class BonePhysicsDemoSystem : Behaviour<BonePhysicsDemo>
{
    private static int s_ready;

    protected override void Start(ref BonePhysicsDemo demo)
    {
        demo.Center = World.Get<Transform>(Entity).Position;
        demo.Time = 0;
        demo.Yaw = demo.Motion is DollMotion.BackAndForth or DollMotion.Teleport ? MathF.PI / 2 : 0;
        if (s_ready++ == 0) Console.WriteLine("[BonePhysicsDemo] ready (Space : stop / move the dolls, R : reset the sway)");
        var name = World.Has<EntityInfo>(Entity) ? World.Get<EntityInfo>(Entity).Name : Entity.ToString();
        var chains = World.Has<BonePhysics>(Entity) ? World.Get<BonePhysics>(Entity).Assets.Length : 0;
        Console.WriteLine($"[BonePhysicsDemo] {name} : {demo.Motion} ({chains} assets)");
    }

    protected override void Update(ref BonePhysicsDemo demo)
    {
        if (Input.GetKeyDown(Keys.Space)) demo.Paused = !demo.Paused;
        if (Input.GetKeyDown(Keys.R) && World.Has<BonePhysics>(Entity)) World.Get<BonePhysics>(Entity).Reset();
        if (demo.Paused) return;
        var dt = GameEngine.Time.DeltaTime;
        demo.Time += dt;
        var t = demo.Time;
        ref var transform = ref World.Get<Transform>(Entity);
        var position = transform.Position;
        var rotation = transform.Rotation;
        var size = MathF.Max(0.1f, demo.Size);
        switch (demo.Motion)
        {
        case DollMotion.Circle:
        {
            var w = demo.Speed / size;
            position = demo.Center + new Vector3(MathF.Sin(t * w), 0, MathF.Cos(t * w) - 1) * size;
            rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, t * w + MathF.PI / 2);   // 進む向きを向く
            break;
        }
        case DollMotion.BackAndForth:
        case DollMotion.Teleport:
        {
            // 一定の速さで往復 (端で急に向きを変える)
            var period = 4 * size / MathF.Max(0.1f, demo.Speed);
            var phase = (t % period) / period;
            var x = phase < 0.5f ? -size + phase * 4 * size : 3 * size - phase * 4 * size;
            var direction = phase < 0.5f ? 1f : -1f;
            if (direction != demo.LastDirection) { demo.Turns++; demo.LastDirection = direction; }
            var center = demo.Center;
            if (demo.Motion == DollMotion.Teleport)
            {
                var jumps = (int)(t / MathF.Max(0.5f, demo.TeleportEvery));
                if (jumps != demo.Teleports)
                {
                    demo.Teleports = jumps;
                    if (World.Has<BonePhysics>(Entity)) World.Get<BonePhysics>(Entity).Teleport();
                    Console.WriteLine($"[BonePhysicsDemo] teleport {jumps}");
                }
                center += new Vector3(0, 0, (jumps % 2) * demo.TeleportDistance);
            }
            position = center + new Vector3(x, 0, 0);
            // 端で振り向く (1 秒に 720 度まで。一度に 180 度回すと、揺れものはテレポートと見なして揺れを一緒に回してしまう)
            var target = direction * MathF.PI / 2;
            var step = 4 * MathF.PI * dt;
            demo.Yaw += Math.Clamp(target - demo.Yaw, -step, step);
            rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, demo.Yaw);
            break;
        }
        }
        if (position != transform.Position || rotation != transform.Rotation)
        {
            transform.Position = position;
            transform.Rotation = rotation;
            transform.MarkDirty();
        }
    }
}
