using System.Numerics;
using System.Runtime.InteropServices;

namespace GameEngine.Native;

// ==========================================================================
// Physics.dll (衝突判定) の P/Invoke。C++ 側は Physics/Source/physicsDll.cpp
//   構造体の並びは Physics/Source/common.h と同じにすること
//   (NativeMethods.cs / AudioNativeMethods.cs と同じ書き方 : Cdecl、ハンドルは uint)
// ==========================================================================
internal static unsafe class PhysicsNativeMethods
{
    private const string Dll = "Physics.dll";

    public const uint InvalidHandle = 0xFFFFFFFFu;

    // 96byte
    [StructLayout(LayoutKind.Sequential)]
    public struct BodyDesc
    {
        public uint       Shape;         // ColliderShape
        public uint       Layer;
        public uint       CollideMask;
        public uint       IsStatic;
        public Vector3    Center;
        public uint       Mesh;          // CollisionMesh のハンドル (Shape = Mesh の時)
        public Vector3    Size;
        public float      Friction;      // 以前は詰め物 (P1)
        public Vector3    Position;
        public float      Restitution;   // 以前は詰め物 (P1)
        public Quaternion Rotation;
        public Vector3    Scale;
        public uint       Flags;         // 1 : トリガー (以前は詰め物。P1)
    }

    // 複合の体の部品 (v1.9 コリジョンアセット。112byte)
    //   Body.Center = 持ち主から見た部品の中心 / LocalRotation = 持ち主から見た部品の向き / Body.Position 以下は持ち主の Transform
    [StructLayout(LayoutKind.Sequential)]
    public struct PartDesc
    {
        public BodyDesc   Body;
        public Quaternion LocalRotation;
    }

    // ---------- 剛体 (P1。C++ の common.h と同じ並び) ----------

    // 32byte
    [StructLayout(LayoutKind.Sequential)]
    public struct BodyDynamics
    {
        public uint  Motion;          // 0 : 剛体なし / 1 : Dynamic / 2 : Kinematic
        public float Mass;
        public float LinearDamping;
        public float AngularDamping;
        public float GravityScale;
        public uint  Locks;           // RigidbodyConstraints
        public float InertiaScale;
        public uint  Flags;           // 1 : 眠らない (P2。以前は詰め物)

        public readonly bool Same(in BodyDynamics o) =>
            Motion == o.Motion && Mass == o.Mass && LinearDamping == o.LinearDamping && AngularDamping == o.AngularDamping &&
            GravityScale == o.GravityScale && Locks == o.Locks && InertiaScale == o.InertiaScale && Flags == o.Flags;
    }

    public const uint CommandForce           = 1u << 0;
    public const uint CommandImpulse         = 1u << 1;
    public const uint CommandSetVelocity     = 1u << 2;
    public const uint CommandSetAngular      = 1u << 3;
    public const uint CommandKinematicTarget = 1u << 4;
    public const uint CommandWake            = 1u << 5;   // P2
    public const uint CommandSleep           = 1u << 6;

    // 144byte
    [StructLayout(LayoutKind.Sequential)]
    public struct BodyCommand
    {
        public uint       Handle;
        public uint       Flags;
        public uint       Padding0;
        public uint       Padding1;
        public Vector3    Force;           public float Padding2;
        public Vector3    Torque;          public float Padding3;
        public Vector3    Impulse;         public float Padding4;
        public Vector3    AngularImpulse;  public float Padding5;
        public Vector3    Velocity;        public float Padding6;
        public Vector3    AngularVelocity; public float Padding7;
        public Vector3    TargetPosition;  public float Padding8;
        public Quaternion TargetRotation;
    }

    // 96byte
    [StructLayout(LayoutKind.Sequential)]
    public struct BodyState
    {
        public uint       Handle;
        public uint       Flags;           // 1 : 眠っている (P2)
        public uint       Padding0;
        public uint       Padding1;
        public Vector3    Position;        public float Padding2;
        public Quaternion Rotation;
        public Vector3    Velocity;        public float Padding3;
        public Vector3    AngularVelocity; public float Padding4;
        public Vector3    CenterOfMass;    public float Padding5;
    }

    // 80byte (以前は 64byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct SolverSettings
    {
        public Vector3 Gravity;
        public uint    SubSteps;
        public float   ContactHertz;
        public float   ContactDampingRatio;
        public float   ContactPushMaxVelocity;
        public float   RestitutionThreshold;
        public float   SpeculativeDistance;
        public float   JointHertz;
        public float   JointDampingRatio;
        public float   MaxLinearSpeed;
        public uint    Iterations;
        public uint    RelaxIterations;
        public uint    EnableSleep;            // P2
        public float   TimeToSleep;
        public float   SleepLinearVelocity;
        public float   SleepAngularVelocity;
        public uint    Padding0;
        public uint    Padding1;
    }

    // 64byte
    [StructLayout(LayoutKind.Sequential)]
    public struct JointDesc
    {
        public uint    Type;
        public uint    BodyA;
        public uint    BodyB;          // InvalidHandle ならワールド
        public uint    Flags;          // 1 : 繋いだ体どうしも押し戻す
        public Vector3 AnchorA;
        public float   Length;
        public Vector3 AnchorB;
        public float   MinLength;
        public float   MaxLength;
        public float   Hertz;
        public float   DampingRatio;
        public float   BreakForce;
    }

    // 16byte
    [StructLayout(LayoutKind.Sequential)]
    public struct JointInfo
    {
        public uint  Broken;
        public float Force;
        public float Length;
        public float Padding;
    }

    // 48byte
    [StructLayout(LayoutKind.Sequential)]
    public struct BodyTransform
    {
        public uint       Handle;
        public Vector3    Position;
        public Quaternion Rotation;
        public Vector3    Scale;
        public float      Padding;
    }

    // 16byte
    [StructLayout(LayoutKind.Sequential)]
    public struct CollisionEvent
    {
        public uint BodyA;
        public uint BodyB;
        public uint Type;   // 0 : Enter / 1 : Exit
        public uint Padding;
    }

    // 32byte
    [StructLayout(LayoutKind.Sequential)]
    public struct Ray
    {
        public Vector3 Origin;
        public float   MaxDistance;
        public Vector3 Direction;
        public uint    LayerMask;
    }

    // 48byte
    [StructLayout(LayoutKind.Sequential)]
    public struct RaycastHit
    {
        public uint    Body;
        public uint    Hit;
        public float   Distance;
        public float   Padding0;
        public Vector3 Point;
        public float   Padding1;
        public Vector3 Normal;
        public float   Padding2;
    }

    // 48byte。法線は BodyA → BodyB
    [StructLayout(LayoutKind.Sequential)]
    public struct ContactPoint
    {
        public uint    BodyA;
        public uint    BodyB;
        public float   Depth;
        public float   Padding0;
        public Vector3 Position;
        public float   Padding1;
        public Vector3 Normal;
        public float   Padding2;
    }

    // 80byte (以前は 64byte)
    [StructLayout(LayoutKind.Sequential)]
    public struct PhysicsStats
    {
        public uint  Bodies;
        public uint  MovedBodies;
        public uint  Candidates;
        public uint  Overlaps;
        public float BroadphaseMs;
        public float NarrowphaseMs;
        public float StepMs;
        public uint  Broadphase;
        public float SyncMs;
        public float EventsMs;
        public uint  Workers;
        public float TreeMs;
        public float SolverMs;
        public uint  RigidBodies;
        public uint  ContactConstraints;
        public uint  Joints;
        public uint  AwakeBodies;     // P2
        public uint  Islands;
        public float IslandMs;
        public uint  Padding;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Physics_Initialize();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_Shutdown();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_CreateBody(ref BodyDesc desc);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_DestroyBody(uint body);

    // 複合の体 (v1.9) : 部品をまとめて作る。1 つ目が代表 (位置 / 剛体 / 消す は代表のハンドルで)。同じ group (0 以外) どうしは調べない
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern unsafe uint Physics_CreateCompound(PartDesc* parts, uint count, uint group, uint* outHandles);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_SetBodyGroup(uint body, uint group);

    // 体 / ジョイントを全部消して、作った直後と同じにする (設定とメッシュは残す。Engine.BeginPlay)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_ResetBodies();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_SetTransforms(BodyTransform* items, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_SetBroadphase(uint mode);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_Step();

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_SetLayerCollision(uint a, uint b, [MarshalAs(UnmanagedType.I1)] bool collide);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_GetLayerCollisionMask(uint layer);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_SetOption(uint option, uint value);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_GetEvents(CollisionEvent* events, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_GetStats(out PhysicsStats stats);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_CreateMesh(float* positions, uint vertexCount, uint* indices, uint indexCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_DestroyMesh(uint mesh);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Physics_Raycast(ref Ray ray, out RaycastHit hit);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_RaycastBatch(Ray* rays, uint count, RaycastHit* hits);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_OverlapSphere(Vector3* center, float radius, uint layerMask, uint* bodies, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_OverlapBox(Vector3* center, Vector3* halfExtents, Quaternion* rotation, uint layerMask, uint* bodies, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_GetContacts(ContactPoint* contacts, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_SetBodyDynamics(uint body, ref BodyDynamics dynamics);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_ApplyCommands(BodyCommand* commands, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_Simulate(float dt);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_GetBodyStates(BodyState* states, uint capacity);

    // 起きている剛体 + 最後の刻みで眠った剛体だけ (P2)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_GetActiveBodyStates(BodyState* states, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_SetSolverSettings(ref SolverSettings settings);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_GetSolverSettings(out SolverSettings settings);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_CreateJoint(ref JointDesc desc);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_DestroyJoint(uint joint);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public static extern bool Physics_GetJointInfo(uint joint, out JointInfo info);

    // ---------------------------------------------------------------------
    // v6.3 BP1 : 揺れもの (骨の鎖の XPBD)。C++ 側は Physics/Source/boneSim.h (並びを同じにすること)
    // ---------------------------------------------------------------------

    // 粒 (20 B)
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimParticleDesc
    {
        public int     Parent;   // 親の粒 (-1 = 根元)
        public int     Driver;   // アニメーションの位置を決める行列の番号
        public Vector3 Offset;   // その行列のローカルの点
    }

    // 回転を返す骨 (20 B)
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimBoneDesc
    {
        public int Head;
        public int Tail;
        public int Driver;
        public int ParentBone;     // -1 = 解かない骨が親
        public int ParentDriver;   // ParentBone が -1 の時の親の行列 (-1 = 世界)
    }

    // 48 B (v6.4 BP2 : 基準 / テレポート)
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimSettings
    {
        public float   Rate;
        public uint    Substeps;
        public uint    MaxSteps;
        public float   PrerollTime;
        public Vector3 Gravity;
        public int     ReferenceDriver;    // -1 = 無し
        public float   TeleportDistance;   // m (0 = 見ない)
        public float   TeleportAngle;      // 度 (0 = 見ない)
        public uint    TeleportMode;       // 0 = KeepShape / 1 = Reset
        public float   Pad;
    }

    // 64 B (v6.4 BP2 : 慣性 / 角度の制限 / 摩擦 / 当たりの組 / 線分の当たり)
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimParticleParams
    {
        public float Stiffness;
        public float Bend;
        public float Stretch;
        public float Damping;
        public float Drag;
        public float GravityScale;
        public float MaxVelocity;
        public float Radius;
        public float LinearInertia;
        public float AngularInertia;
        public float AngleLimit;
        public float Friction;
        public uint  ColliderMask;
        public uint  Flags;          // 1 = 線分の当たり
        public float WindScale;      // v6.5 BP3
        public float WindTurbulence; // v6.5 BP3
    }

    // 64 B (v6.4 BP2) : 当たり (骨の行列のローカル)
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimColliderDesc
    {
        public int        Driver;
        public uint       Shape;       // 0 = 球 / 1 = カプセル (ローカルの Y) / 2 = 平面 (ローカルの +Y が表)
        public uint       Flags;       // 1 = 内側
        public uint       GroupMask;
        public Vector3    Position;
        public Quaternion Rotation;
        public float      Radius;
        public float      HalfHeight;
        public float      Pad0, Pad1, Pad2;
    }

    // 20 B (v6.4 BP2) : 横の拘束
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimLinkDesc
    {
        public int   A;
        public int   B;
        public float MinRatio;
        public float MaxRatio;
        public float Stiffness;
    }

    // 32 B
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimFrame
    {
        public uint  Handle;
        public uint  Flags;            // 1 = Reset / 2 = Teleport (KeepShape)
        public float Weight;
        public uint  MatrixOffset;
        public uint  RotationOffset;
        public uint  RateDivisor;     // v6.5 BP3 : 1 = Rate のまま / 2 = 刻みの数を半分 (遠くの LOD)
        public float WindScale;       // v6.5 BP3
        public uint  Pad0;
    }

    // v6.5 BP3 : 風 (VfxForceField)。64 B
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimWind
    {
        public uint    Kind;
        public uint    Shape;
        public float   Strength;
        public float   Radius;
        public Vector3 Position;
        public float   Falloff;
        public Quaternion Rotation;
        public Vector3 Size;
        public float   Pull;
    }

    // 32 B
    [StructLayout(LayoutKind.Sequential)]
    public struct BoneSimStats
    {
        public uint  Instances;
        public uint  Particles;
        public uint  Bones;
        public uint  Steps;
        public float Milliseconds;
        public uint  Contacts;    // v6.4 BP2
        public uint  Teleports;   // v6.4 BP2
        public uint  Workers;     // v6.5 BP3 : 並列の追加のスレッドの数
    }

    public const uint BoneSimFlagReset = 1;
    public const uint BoneSimFlagTeleport = 2;   // v6.4 BP2
    public const uint BoneSimParticleSegmentCollision = 1;   // v6.4 BP2

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_BoneSimCreate(BoneSimParticleDesc* particles, uint particleCount, BoneSimBoneDesc* bones, uint boneCount, uint driverCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_BoneSimDestroy(uint handle);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_BoneSimSetParams(uint handle, BoneSimSettings* settings, BoneSimParticleParams* parameters, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_BoneSimStep(BoneSimFrame* frames, uint count, float dt, float* matrices, uint matrixCount, float* outRotations, uint rotationCount);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_BoneSimGetParticles(uint handle, float* output, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_BoneSimGetStats(out BoneSimStats stats);

    // v6.4 BP2
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_BoneSimSetColliders(uint handle, BoneSimColliderDesc* colliders, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_BoneSimSetLinks(uint handle, BoneSimLinkDesc* links, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint Physics_BoneSimGetColliders(uint handle, float* output, uint capacity);

    // v6.5 BP3
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_BoneSimSetWind(BoneSimWind* winds, uint count);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_BoneSimSetWorkers(int count);

    // v6.7 BP5 : 粒をつかむ (particle < 0 で離す)
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern void Physics_BoneSimSetPin(uint handle, int particle, float x, float y, float z);
}
