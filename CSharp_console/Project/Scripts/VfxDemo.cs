using System.Numerics;
using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// v5.3 VX3 : VFX の Ribbon / Beam の見本 (シーン : Assets/Scenes/vfx_trail_beam.scene.json。エディターの Assets > Create VFX Samples で作る)
//   VfxSwing     : 付けた物を Y 軸の周りに左右へ振る (剣の柄。子の Trail の VisualEffect が Ribbon の軌跡を描く)
//   VfxLightning : 付けた物の VisualEffect のパラメーター "Target" (ビームの終わりの点。World) を、地面の上で円を描くように動かす
//                  "Strike Point" という名前の物があれば、その位置も合わせる
//   v6.0 VX9 : VfxTour / VfxTourStop (vfx_demo の見学。下)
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

// ==========================================================================
// v6.0 VX9 : VFX の見本を見て回る (シーン : Assets/Scenes/vfx_demo.scene.json)
//   VfxTourStop : 見学で止まる所 (カメラの位置と向き。Index の順に回る、Label は見る物の名前)
//   VfxTour     : カメラに付ける。自動の見学 (止まる Hold 秒 → 次へ Move 秒、最後の次は最初) / 1〜9 でその所へ /
//                 W A S D (矢印) で歩く、Q / E で下 / 上 (歩くと見学は止まる) / T で見学に戻る
// ==========================================================================
public struct VfxTourStop : IComponent
{
    [Tooltip("Order in the tour (1, 2, 3 ...)")]
    public int Index;
    [Tooltip("What is seen here")]
    public string Label = "";

    public VfxTourStop()
    {
    }
}

public struct VfxTour : IComponent
{
    public bool AutoTour = true;
    [Tooltip("Seconds at each stop")]
    public float Hold = 5.5f;
    [Tooltip("Seconds to move to the next stop")]
    public float Move = 2.5f;
    [Tooltip("Walking speed (m/s)")]
    public float WalkSpeed = 6.0f;
    [HideInInspector] public float Elapsed;   // 今の所に着いてからの秒
    [HideInInspector] public int Current;      // 今の所 (並べた順の番号)
    [HideInInspector] public int Arrived;      // 着いた数 (確認用)

    public VfxTour()
    {
    }
}

[GameSystem]
public sealed class VfxTourSystem : Behaviour<VfxTour>
{
    private readonly List<(int Index, string Label, Vector3 Position, Quaternion Rotation)> _stops = new();

    protected override void Start(ref VfxTour tour)
    {
        collect();
        tour.Current = 0;
        tour.Elapsed = 0;
        if (_stops.Count > 0) arrive(ref tour, 0);
        Console.WriteLine($"[VfxTour] ready ({_stops.Count} stops. T : tour / 1-9 : go to a stop / WASD QE : walk)");
    }

    protected override void Update(ref VfxTour tour)
    {
        if (_stops.Count == 0) return;
        var dt = Time.DeltaTime;
        if (Input.GetKeyDown(Keys.T)) { tour.AutoTour = true; tour.Elapsed = 0; place(_stops[tour.Current].Position, _stops[tour.Current].Rotation); }
        for (int k = 0; k < 9 && k < _stops.Count; k++)
            if (Input.GetKeyDown(Keys.D1 + k)) { tour.Elapsed = 0; arrive(ref tour, k); }

        ref var t = ref World.Get<Transform>(Entity);
        var move = Vector3.Zero;
        if (Input.GetKey(Keys.W) || Input.GetKey(Keys.Up)) move.Z += 1;
        if (Input.GetKey(Keys.S) || Input.GetKey(Keys.Down)) move.Z -= 1;
        if (Input.GetKey(Keys.D) || Input.GetKey(Keys.Right)) move.X += 1;
        if (Input.GetKey(Keys.A) || Input.GetKey(Keys.Left)) move.X -= 1;
        if (Input.GetKey(Keys.E)) move.Y += 1;
        if (Input.GetKey(Keys.Q)) move.Y -= 1;
        if (move != Vector3.Zero)
        {
            tour.AutoTour = false;
            var forward = Vector3.Transform(Vector3.UnitZ, t.Rotation);
            forward = Vector3.Normalize(new Vector3(forward.X, 0, forward.Z) + new Vector3(0.0001f, 0, 0));
            var right = Vector3.Cross(Vector3.UnitY, forward);
            t.Position += (forward * move.Z + right * move.X + Vector3.UnitY * move.Y) * tour.WalkSpeed * dt;
            return;
        }
        if (!tour.AutoTour) return;

        tour.Elapsed += dt;
        if (tour.Elapsed <= tour.Hold) return;
        var next = (tour.Current + 1) % _stops.Count;
        var s = Math.Clamp((tour.Elapsed - tour.Hold) / Math.Max(tour.Move, 0.01f), 0.0f, 1.0f);
        if (s >= 1.0f)
        {
            tour.Elapsed = 0;
            arrive(ref tour, next);
            return;
        }
        var e = s * s * (3.0f - 2.0f * s);   // ゆっくり出て、ゆっくり着く
        var a = _stops[tour.Current];
        var b = _stops[next];
        // 遠い所へは少し上を通る (間の物の中を抜けないように)
        var lift = MathF.Sin(e * MathF.PI) * MathF.Min(Vector3.Distance(a.Position, b.Position) * 0.15f, 8.0f);
        place(Vector3.Lerp(a.Position, b.Position, e) + new Vector3(0, lift, 0), Quaternion.Slerp(a.Rotation, b.Rotation, e));
    }

    private void arrive(ref VfxTour tour, int index)
    {
        tour.Current = index;
        tour.Arrived++;
        var stop = _stops[index];
        place(stop.Position, stop.Rotation);
        Console.WriteLine($"[VfxTour] stop {stop.Index} : {stop.Label}");
    }

    private void place(Vector3 position, Quaternion rotation)
    {
        ref var t = ref World.Get<Transform>(Entity);
        t.Position = position;
        t.Rotation = rotation;
    }

    private void collect()
    {
        _stops.Clear();
        foreach (var stop in FindObjectsOfType<VfxTourStop>())
        {
            var data = stop.GetComponent<VfxTourStop>();
            _stops.Add((data.Index, data.Label, stop.Transform.WorldPosition, stop.Transform.Rotation));
        }
        _stops.Sort((x, y) => x.Index.CompareTo(y.Index));
    }
}
