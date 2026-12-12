using System.Numerics;
using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// 見本 : トゥーンの見本のシーン (Assets/Scenes/toon_demo.scene.json) の太陽 (TS6。SampleProject の見本のスクリプト)
//   太陽 (Directional Light) に付ける。再生中、太陽を Y の周りに回す (顔の影 / 段の影の動きを見る)
//   キー : L 回す / 止める、E 昼 ⇔ 夕方 (低い太陽 + 橙の色)
// ==========================================================================
public struct ToonSunDemo : IComponent
{
    [Tooltip("Degrees per second around the up axis (0 = still)")]
    public float TurnSpeed = 20;
    [Tooltip("Sun height in degrees (day)")]
    public float Height = 40;
    [Tooltip("Sun height in degrees (evening)")]
    public float EveningHeight = 12;
    public Vector3 DayColor = Vector3.One;
    public Vector3 EveningColor = new(1.0f, 0.62f, 0.38f);
    public bool Evening;

    // 確認用
    [HideInInspector] public float Yaw;
    [HideInInspector] public bool Stopped;

    public ToonSunDemo()
    {
    }
}

[GameSystem]
public sealed class ToonSunDemoSystem : Behaviour<ToonSunDemo>
{
    protected override void Start(ref ToonSunDemo demo)
    {
        var forward = Vector3.Transform(Vector3.UnitZ, World.Get<Transform>(Entity).Rotation);
        demo.Yaw = MathF.Atan2(forward.X, forward.Z) * 180 / MathF.PI;
        Console.WriteLine("[ToonSunDemo] ready (L : turn / stop the sun, E : day / evening)");
    }

    protected override void Update(ref ToonSunDemo demo)
    {
        if (Input.GetKeyDown(Keys.L)) demo.Stopped = !demo.Stopped;
        if (Input.GetKeyDown(Keys.E)) demo.Evening = !demo.Evening;
        if (!demo.Stopped) demo.Yaw = (demo.Yaw + demo.TurnSpeed * Time.DeltaTime) % 360;
        var height = demo.Evening ? demo.EveningHeight : demo.Height;
        ref var t = ref World.Get<Transform>(Entity);
        t.Rotation = Quaternion.CreateFromYawPitchRoll(demo.Yaw * MathF.PI / 180, height * MathF.PI / 180, 0);
        t.MarkDirty();
        if (World.Has<DirectionalLight>(Entity)) World.Get<DirectionalLight>(Entity).Color = demo.Evening ? demo.EveningColor : demo.DayColor;
    }
}
