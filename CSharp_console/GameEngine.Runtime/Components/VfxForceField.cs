using System.Numerics;

namespace GameEngine;

/// <summary>v5.6 VX6 : 力の場の種類</summary>
public enum VfxForceKind : uint
{
    Wind    = 0,   // 場の前 (+Z) へ押す
    Attract = 1,   // 真ん中へ引く (Strength が負なら押し出す)
    Vortex  = 2,   // 場の上 (+Y) の軸の周りを回す (Pull で軸へ引く)
}

/// <summary>v5.6 VX6 : 力の場の範囲</summary>
public enum VfxForceShape : uint
{
    Sphere     = 0,   // Radius の球
    Box        = 1,   // Size の箱 (Transform の向き)
    Everywhere = 2,   // どこでも (Falloff は効かない)
}

// ==========================================================================
// v5.6 VX6 : VFX の粒に掛かる力の場 (風 / 引き寄せ / 渦)。Transform の位置と向きに置く (Unity の VFX の Force Field / UE の Niagara の Wind / Vortex)
//   粒のエミッターの Forces.ForceFields (既定 1) を掛けて受ける。VFX Editor のプレビューの粒は受けない
//   シーンの中で 64 個まで (多い時はカメラに近い物から)。Transform の拡大縮小は使わない
// ==========================================================================
[ComponentInfo(DisplayName = "VFX Force Field", Category = "Effects")]
public struct VfxForceField : IComponent
{
    public VfxForceKind  Kind;
    public VfxForceShape Shape;
    /// <summary>強さ (m/s^2)</summary>
    [Range(-200.0f, 200.0f)] public float Strength;
    /// <summary>球の半径 (m)</summary>
    [Range(0.0f, 500.0f)] public float Radius;
    /// <summary>箱の大きさ (m)</summary>
    public Vector3 Size;
    /// <summary>端で弱める割合 (0 = どこでも同じ / 1 = 端で 0)</summary>
    [Range(0.0f, 1.0f)] public float Falloff;
    /// <summary>渦 : 軸へ引く強さ (m/s^2)</summary>
    [Range(0.0f, 200.0f)] public float Pull;
    /// <summary>v6.5 BP3 : 揺れもの (BonePhysics の髪 / スカート) にも効かせる</summary>
    [Tooltip("v6.5 : 揺れもの (Bone Physics) にも効かせる")]
    public bool AffectsBonePhysics;

    public VfxForceField()
    {
        Kind = VfxForceKind.Wind;
        Shape = VfxForceShape.Sphere;
        Strength = 5.0f;
        Radius = 5.0f;
        Size = new Vector3(10.0f, 10.0f, 10.0f);
        Falloff = 0.0f;
        Pull = 0.0f;
        AffectsBonePhysics = true;
    }

    /// <summary>その位置の加速度 (vfxSim.shader の forceFieldAcceleration と同じ計算。テスト / 確認用)</summary>
    public readonly Vector3 AccelerationAt(Vector3 point, Vector3 center, Quaternion rotation)
    {
        var offset = point - center;
        var local = Vector3.Transform(offset, Quaternion.Conjugate(rotation));
        var t = 0.0f;
        if (Shape == VfxForceShape.Sphere)
        {
            t = local.Length() / MathF.Max(Radius, 1e-4f);
            if (t > 1.0f) return Vector3.Zero;
        }
        else if (Shape == VfxForceShape.Box)
        {
            var q = Vector3.Abs(local) / Vector3.Max(Vector3.Abs(Size) * 0.5f, new Vector3(1e-4f));
            t = MathF.Max(q.X, MathF.Max(q.Y, q.Z));
            if (t > 1.0f) return Vector3.Zero;
        }
        var weight = Strength * (1.0f - Math.Clamp(Falloff, 0.0f, 1.0f) * Math.Clamp(t, 0.0f, 1.0f));
        switch (Kind)
        {
            case VfxForceKind.Wind:
                return Vector3.Transform(Vector3.UnitZ, rotation) * weight;
            case VfxForceKind.Attract:
                return offset.Length() > 1e-4f ? -Vector3.Normalize(offset) * weight : Vector3.Zero;
            default:
                var axis = Vector3.Transform(Vector3.UnitY, rotation);
                var radial = offset - axis * Vector3.Dot(offset, axis);
                var len = radial.Length();
                return len > 1e-4f ? Vector3.Normalize(Vector3.Cross(axis, radial)) * weight - radial / len * Pull : Vector3.Zero;
        }
    }
}

// ==========================================================================
// v5.6 VX6 : VFX の粒が当たる形 (SDF)。Transform の位置 / 向き / 大きさ (3 つの軸の平均) に SDF の形を置く
//   粒のエミッターの Collision の With に Sdf がある物が当たる。Forces.ConformToSdf の粒は一番近い形の面に集まる
//   シーンの中で 16 個まで (ベクトル場と合わせて。中身の合計は 400 万マスまで)。SDF は読んだ時に別のスレッドで作る (出来るまでは当たらない)
// ==========================================================================
[ComponentInfo(DisplayName = "VFX Collision Volume", Category = "Effects")]
public struct VfxCollisionVolume : IComponent
{
    public SdfAsset? Sdf;

    public VfxCollisionVolume() { }

    public VfxCollisionVolume(SdfAsset? sdf) => Sdf = sdf;
}
