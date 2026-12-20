using System.Numerics;
using System.Runtime.InteropServices;

namespace GameEngine.Native;

// ==========================================================================
// v7.9 L2D2 : Live2D.dll (Live2D Cubism のモデル) の P/Invoke。C++ 側は Live2D/Live2D/Source/live2d.h
//   Physics.dll と同じく無くても動く (Live2DRuntime.IsAvailable が false になり、モデルを読まない)
//   構造体の並びは live2d.h と同じにすること。文字列は UTF-8
// ==========================================================================
internal static unsafe class Live2DNativeMethods
{
    private const string Dll = "Live2D.dll";

    public const uint FeatureEyeBlink = 1u << 0;
    public const uint FeatureBreath   = 1u << 1;
    public const uint FeaturePhysics  = 1u << 2;
    public const uint FeaturePose     = 1u << 3;
    public const uint FeatureLipSync  = 1u << 4;
    public const uint DrawHighPrecisionMask = 1u << 0;

    // 32byte (Live2DDrawSettings)
    [StructLayout(LayoutKind.Sequential)]
    public struct DrawSettings
    {
        public float   Scale;
        public float   OffsetX;
        public float   OffsetY;
        public Vector4 Color;
        public uint    Flags;
        public uint    Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ParameterInfo
    {
        public float Value;
        public float Minimum;
        public float Maximum;
        public float Default;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Stats
    {
        public uint  Models;
        public uint  DrawnModels;
        public uint  DrawCalls;
        public uint  Barriers;
        public uint  Copies;
        public uint  SrvDescriptors;
        public ulong UploadBytes;
        public float DrawCpuMs;
        public float UpdateCpuMs;
    }

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_GetApiVersion();   // v8.0 L2D4
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_Startup();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_Shutdown();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern IntPtr Live2D_GetDrawCallback();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetLastError(byte* output, uint capacity);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_LoadModel([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_ReleaseModel(uint model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_Update(uint model, float deltaSeconds);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_SetFeatures(uint model, uint features);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_SetDrawSettings(uint model, in DrawSettings settings);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_GetCanvasSize(uint model, out float width, out float height);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetMotionGroupCount(uint model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetMotionGroupName(uint model, uint index, byte* output, uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetMotionCount(uint model, [MarshalAs(UnmanagedType.LPUTF8Str)] string group);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_StartMotion(uint model, [MarshalAs(UnmanagedType.LPUTF8Str)] string group, uint index, int priority, int loop);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_StartRandomMotion(uint model, [MarshalAs(UnmanagedType.LPUTF8Str)] string group, int priority);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_IsMotionFinished(uint model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_StopAllMotions(uint model);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetExpressionCount(uint model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetExpressionName(uint model, uint index, byte* output, uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_SetExpression(uint model, [MarshalAs(UnmanagedType.LPUTF8Str)] string? name);

    // v7.10 L2D3 : 当たり
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetHitAreaCount(uint model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetHitAreaName(uint model, uint index, byte* output, uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_HitTest(uint model, [MarshalAs(UnmanagedType.LPUTF8Str)] string area, float u, float v);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetParameterCount(uint model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetParameterName(uint model, uint index, byte* output, uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_FindParameter(uint model, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern int  Live2D_GetParameterInfo(uint model, uint index, out ParameterInfo info);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_SetParameterOverride(uint model, uint index, float value, float weight);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_ClearParameterOverride(uint model, int index);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_SetLipSync(uint model, float value);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetPartCount(uint model);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern uint Live2D_GetPartName(uint model, uint index, byte* output, uint capacity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern float Live2D_GetPartOpacity(uint model, uint index);

    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern void Live2D_GetStats(out Stats stats);

    // 名前を返す関数の共通 (長さを返す → 足りなければ大きくして読み直す)
    public delegate uint NameReader(byte* output, uint capacity);

    public static string ReadString(NameReader reader)
    {
        Span<byte> small = stackalloc byte[256];
        uint length;
        fixed (byte* p = small) length = reader(p, (uint)small.Length);
        if (length < small.Length) return System.Text.Encoding.UTF8.GetString(small[..(int)length]);
        var large = new byte[length + 1];
        fixed (byte* p = large) length = reader(p, (uint)large.Length);
        return System.Text.Encoding.UTF8.GetString(large, 0, (int)Math.Min(length, (uint)large.Length - 1));
    }
}
