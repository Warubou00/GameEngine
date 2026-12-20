using System.Numerics;
using GameEngine.Native;
using GameEngine.Rendering;

namespace GameEngine;

// ==========================================================================
// v7.9 L2D2 : Live2D のモデル 1 体 (Live2D.dll のモデル + 描く先のレンダーターゲット)
//   Live2DModel コンポーネントが持つ (live2D.Instance)。UI に出す時は ULive2DImage.Source に渡す
//   毎フレーム : Update (モーション / 表情 / 物理 …) → 描画の初めに自分のレンダーターゲットへ描く (Live2DRuntime.Submit)
//   描いた絵は乗算済みアルファ (色 × α)。TextureIndex は UI / マテリアルのテクスチャの番号として読める
//
//   ref var live2D = ref GetComponent<Live2DModel>();
//   live2D.Instance?.StartMotion("Tap@Body", 0, Live2DMotionPriority.Normal);
//   live2D.Instance?.SetParameter("ParamAngleX", 30f);
// ==========================================================================

/// <summary>モーションの優先度 (強い物が流れている間、弱い物は始められない)</summary>
public enum Live2DMotionPriority
{
    None   = 0,
    Idle   = 1,
    Normal = 2,
    Force  = 3,
}

/// <summary>Live2D の最後に描いたフレームの数 / 時間 (確認 / 計測用。Live2DInstance.GetStats)</summary>
public readonly record struct Live2DStats(int Models, int DrawnModels, int DrawCalls, int Barriers, int Copies, long UploadBytes, float DrawCpuMilliseconds, float UpdateCpuMilliseconds);

/// <summary>パラメーターの値と範囲</summary>
public readonly record struct Live2DParameter(string Name, float Value, float Minimum, float Maximum, float Default);

public sealed class Live2DInstance : IDisposable
{
    /// <summary>読み込んだ model3.json (ファイルのパス)</summary>
    public string Path { get; }

    internal uint Id { get; private set; }
    public bool IsValid => Id != 0;

    /// <summary>描く先の大きさ (ピクセル)。変えると次の描画で作り直す</summary>
    public int Width  { get; set; } = 1024;
    public int Height { get; set; } = 1024;

    /// <summary>1 = キャンバスの高さを描く先の高さに合わせる (SDK の見本と同じ大きさ)</summary>
    public float Scale = 1.0f;
    /// <summary>ずらす量 (描く先の幅 / 高さの -1〜1。上が +)</summary>
    public Vector2 Offset;
    /// <summary>モデルに掛ける色 (A = 不透明度)</summary>
    public Vector4 Color = Vector4.One;
    /// <summary>マスクを描画ごとに作る (重いがきれい)</summary>
    public bool HighPrecisionMask;

    public bool EyeBlink = true;
    public bool Breath   = true;
    public bool Physics  = true;
    public bool Pose     = true;
    public bool LipSync  = true;

    /// <summary>描いた絵 (乗算済みアルファ)。まだ描いていなければ null</summary>
    public RenderTexture? Target { get; private set; }
    /// <summary>描いた絵のテクスチャの番号 (UI / マテリアル用。無ければ NativeMethods.InvalidHandle)</summary>
    public uint TextureIndex { get; private set; } = NativeMethods.InvalidHandle;
    /// <summary>キャンバスの大きさ (ピクセル。モデルの作者が決めた大きさ)</summary>
    public Vector2 CanvasSize { get; private set; }

    // このフレームに描くか (使う側が毎フレーム RequestDraw する。誰も見ていない物は描かない)
    internal long DrawRequestedFrame = -1;
    private int _targetWidth, _targetHeight;
    private bool _disposed;

    private Live2DInstance(string path, uint id)
    {
        Path = path;
        Id = id;
        if (Live2DNativeMethods.Live2D_GetCanvasSize(id, out var w, out var h) != 0) CanvasSize = new Vector2(w, h);
    }

    /// <summary>model3.json を読む (ファイルのパス)。読めなければ null (error に理由)</summary>
    public static Live2DInstance? Load(string model3JsonPath, out string? error)
    {
        error = null;
        if (!Live2DRuntime.IsAvailable) { error = "Live2D.dll is not loaded"; return null; }
        var id = Live2DNativeMethods.Live2D_LoadModel(model3JsonPath);
        if (id == 0)
        {
            error = Live2DRuntime.LastError();
            return null;
        }
        var instance = new Live2DInstance(model3JsonPath, id);
        Live2DRuntime.Add(instance);
        return instance;
    }

    /// <summary>Live2D.dll を読めたか (無ければモデルは読めない)</summary>
    public static bool IsAvailable => Live2DRuntime.IsAvailable;

    /// <summary>v8.0 : 読んだ Live2D.dll のパス (読めていなければ null)</summary>
    public static string? LibraryPath => Live2DRuntime.LibraryPath;

    /// <summary>v8.0 : 使えない理由 (見つからない / 古い。使える時は null)</summary>
    public static string? UnavailableReason => Live2DRuntime.UnavailableReason;

    /// <summary>
    /// v8.0 : Live2D.dll を探す場所 (この順) :
    ///   1. アプリ (エディター / 書き出したゲーム) の exe の隣
    ///   2. プロジェクトの Plugins/Live2D/Live2D.dll
    ///   3. この PC で共有する %LOCALAPPDATA%/TsumugiEngine/Plugins/Live2D/Live2D.dll (どの版のエディターでも使う)
    /// Live2D.dll はエンジンのパッケージに入っていない (Live2D の許諾)。Cubism SDK for Native を置いて Live2D/Live2D をビルドした物を置く
    /// </summary>
    public static IReadOnlyList<string> LibrarySearchPaths(string? projectRoot = null) => Live2DRuntime.SearchPaths(projectRoot ?? AssetDatabase.Current?.ProjectRoot);

    /// <summary>v8.0 : この PC で共有する置き場所 (%LOCALAPPDATA%/TsumugiEngine/Plugins/Live2D)</summary>
    public static string SharedLibraryFolder => Live2DRuntime.SharedFolder;

    /// <summary>v8.0 : 見つからなかった時に探し直す (置いた後に再起動しなくてよい)。戻り値 = 使えるか</summary>
    public static bool RetryLoad() => Live2DRuntime.Retry();

    /// <summary>最後に描いたフレームの数 / 時間 (Live2D.dll が無ければ全部 0)</summary>
    public static Live2DStats GetStats()
    {
        if (!Live2DRuntime.IsAvailable) return default;
        Live2DNativeMethods.Live2D_GetStats(out var s);
        return new Live2DStats((int)s.Models, (int)s.DrawnModels, (int)s.DrawCalls, (int)s.Barriers, (int)s.Copies, (long)s.UploadBytes, s.DrawCpuMs, s.UpdateCpuMs);
    }

    /// <summary>このフレームに描く (見せる物が毎フレーム呼ぶ。呼ばれなかった物は描かない)</summary>
    public void RequestDraw() => DrawRequestedFrame = Time.FrameCount;

    /// <summary>時間を進める (モーション / 表情 / まばたき / 呼吸 / 物理 / ポーズ)</summary>
    public void Update(float deltaSeconds)
    {
        if (!IsValid) return;
        var features = (EyeBlink ? Live2DNativeMethods.FeatureEyeBlink : 0u) | (Breath ? Live2DNativeMethods.FeatureBreath : 0u) |
                       (Physics ? Live2DNativeMethods.FeaturePhysics : 0u) | (Pose ? Live2DNativeMethods.FeaturePose : 0u) |
                       (LipSync ? Live2DNativeMethods.FeatureLipSync : 0u);
        Live2DNativeMethods.Live2D_SetFeatures(Id, features);
        Live2DNativeMethods.Live2D_Update(Id, deltaSeconds);
    }

    // ---------- モーション ----------

    /// <summary>モーションのグループの名前 (model3.json の Motions)</summary>
    public unsafe IReadOnlyList<string> MotionGroups
    {
        get
        {
            if (!IsValid) return Array.Empty<string>();
            var count = Live2DNativeMethods.Live2D_GetMotionGroupCount(Id);
            var list = new string[count];
            for (uint i = 0; i < count; i++) { var index = i; list[i] = Live2DNativeMethods.ReadString((o, c) => Live2DNativeMethods.Live2D_GetMotionGroupName(Id, index, o, c)); }
            return list;
        }
    }

    public int GetMotionCount(string group) => IsValid ? (int)Live2DNativeMethods.Live2D_GetMotionCount(Id, group) : 0;

    /// <summary>モーションを始める。戻り値 = 始めたか (もっと強いモーションが流れていると始めない)</summary>
    public bool StartMotion(string group, int index, Live2DMotionPriority priority = Live2DMotionPriority.Normal, bool loop = false) =>
        IsValid && index >= 0 && Live2DNativeMethods.Live2D_StartMotion(Id, group, (uint)index, (int)priority, loop ? 1 : 0) != 0;

    public bool StartRandomMotion(string group, Live2DMotionPriority priority = Live2DMotionPriority.Normal) =>
        IsValid && Live2DNativeMethods.Live2D_StartRandomMotion(Id, group, (int)priority) != 0;

    public bool IsMotionFinished => !IsValid || Live2DNativeMethods.Live2D_IsMotionFinished(Id) != 0;

    public void StopAllMotions() { if (IsValid) Live2DNativeMethods.Live2D_StopAllMotions(Id); }

    // ---------- 表情 ----------

    public unsafe IReadOnlyList<string> Expressions
    {
        get
        {
            if (!IsValid) return Array.Empty<string>();
            var count = Live2DNativeMethods.Live2D_GetExpressionCount(Id);
            var list = new string[count];
            for (uint i = 0; i < count; i++) { var index = i; list[i] = Live2DNativeMethods.ReadString((o, c) => Live2DNativeMethods.Live2D_GetExpressionName(Id, index, o, c)); }
            return list;
        }
    }

    /// <summary>表情を付ける (null / 空で外す)。戻り値 = 付けたか (無い名前なら false)</summary>
    public bool SetExpression(string? name) => IsValid && Live2DNativeMethods.Live2D_SetExpression(Id, string.IsNullOrEmpty(name) ? null : name) != 0;

    // ---------- 当たり (v7.10 L2D3) ----------

    /// <summary>model3.json の HitAreas の名前</summary>
    public unsafe IReadOnlyList<string> HitAreas
    {
        get
        {
            if (!IsValid) return Array.Empty<string>();
            var count = Live2DNativeMethods.Live2D_GetHitAreaCount(Id);
            var list = new string[count];
            for (uint i = 0; i < count; i++) { var index = i; list[i] = Live2DNativeMethods.ReadString((o, c) => Live2DNativeMethods.Live2D_GetHitAreaName(Id, index, o, c)); }
            return list;
        }
    }

    /// <summary>描いたテクスチャの uv (0,0 = 左上 / 1,1 = 右下) が area に当たるか (最後に描いた時の大きさ / 位置で。まだ描いていなければ false)</summary>
    public bool HitTest(string area, Vector2 uv) => IsValid && !string.IsNullOrEmpty(area) && Live2DNativeMethods.Live2D_HitTest(Id, area, uv.X, uv.Y) != 0;

    /// <summary>uv に当たった最初の HitArea の名前 (無ければ null)</summary>
    public string? HitTestAny(Vector2 uv)
    {
        foreach (var area in HitAreas) if (HitTest(area, uv)) return area;
        return null;
    }

    // ---------- パラメーター ----------

    public int ParameterCount => IsValid ? (int)Live2DNativeMethods.Live2D_GetParameterCount(Id) : 0;

    /// <summary>パラメーターの番号 (無ければ -1)</summary>
    public int FindParameter(string name) => IsValid ? Live2DNativeMethods.Live2D_FindParameter(Id, name) : -1;

    public unsafe Live2DParameter GetParameter(int index)
    {
        if (!IsValid || index < 0 || Live2DNativeMethods.Live2D_GetParameterInfo(Id, (uint)index, out var info) == 0) return default;
        var name = Live2DNativeMethods.ReadString((o, c) => Live2DNativeMethods.Live2D_GetParameterName(Id, (uint)index, o, c));
        return new Live2DParameter(name, info.Value, info.Minimum, info.Maximum, info.Default);
    }

    /// <summary>
    /// パラメーターの値を決める (weight で今の値と混ぜる)。ClearParameter まで毎回の Update で効く
    /// (モーション / 表情 / まばたき / 呼吸の後、物理の前。物理はこの値で揺れる)
    /// </summary>
    public bool SetParameter(int index, float value, float weight = 1.0f)
    {
        if (!IsValid || index < 0 || index >= ParameterCount) return false;
        Live2DNativeMethods.Live2D_SetParameterOverride(Id, (uint)index, value, weight);
        return true;
    }

    public bool SetParameter(string name, float value, float weight = 1.0f) => SetParameter(FindParameter(name), value, weight);

    /// <summary>SetParameter を止める (-1 = 全部)</summary>
    public void ClearParameter(int index = -1) { if (IsValid) Live2DNativeMethods.Live2D_ClearParameterOverride(Id, index); }
    public void ClearParameter(string name) { var index = FindParameter(name); if (index >= 0) ClearParameter(index); }

    /// <summary>口の開き (0〜1)。LipSync が ON の時、model3.json の LipSync のパラメーターに足す</summary>
    public void SetLipSync(float value) { if (IsValid) Live2DNativeMethods.Live2D_SetLipSync(Id, value); }

    // ---------- パーツ ----------

    public int PartCount => IsValid ? (int)Live2DNativeMethods.Live2D_GetPartCount(Id) : 0;

    public unsafe string GetPartName(int index) =>
        IsValid && index >= 0 ? Live2DNativeMethods.ReadString((o, c) => Live2DNativeMethods.Live2D_GetPartName(Id, (uint)index, o, c)) : "";

    public float GetPartOpacity(int index) => IsValid && index >= 0 ? Live2DNativeMethods.Live2D_GetPartOpacity(Id, (uint)index) : 0f;

    // ---------- 描画 (Live2DRuntime) ----------

    // 描く先を用意する (大きさが変わったら作り直す。古い物はこのフレームを描いた後で消す)
    internal bool PrepareTarget(GraphicsSettings graphics)
    {
        var width = Math.Clamp(Width, 16, 8192);
        var height = Math.Clamp(Height, 16, 8192);
        if (Target != null && _targetWidth == width && _targetHeight == height) return true;
        graphics.RetireTexture(Target);
        Target = null;
        TextureIndex = NativeMethods.InvalidHandle;
        try
        {
            Target = RenderTexture.CreateFixed(RenderTextureFormat.RGBA8, (uint)width, (uint)height, Vector4.Zero, name: "Live2D " + System.IO.Path.GetFileName(Path));
        }
        catch (InvalidOperationException ex)
        {
            Console.WriteLine($"[Live2D] {ex.Message}");
            return false;
        }
        _targetWidth = width;
        _targetHeight = height;
        TextureIndex = NativeMethods.Renderer_GetRenderTargetTexture(Target.Handle);
        return true;
    }

    internal void ApplyDrawSettings()
    {
        var settings = new Live2DNativeMethods.DrawSettings
        {
            Scale = Scale, OffsetX = Offset.X, OffsetY = Offset.Y, Color = Color,
            Flags = HighPrecisionMask ? Live2DNativeMethods.DrawHighPrecisionMask : 0u,
        };
        Live2DNativeMethods.Live2D_SetDrawSettings(Id, settings);
    }

    // 終わり (エンジンの Dispose) : 描く先をすぐに消す (描画を止める前。GPU を待つ)
    internal void ReleaseTarget()
    {
        Target?.Dispose();
        Target = null;
        TextureIndex = NativeMethods.InvalidHandle;
        _targetWidth = _targetHeight = 0;
    }

    /// <summary>モデルと描く先を返す (GPU の物は使い終わってから消える)</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Live2DRuntime.Remove(this);
        if (Id != 0 && Live2DRuntime.IsAvailable) Live2DNativeMethods.Live2D_ReleaseModel(Id);
        Id = 0;
        Live2DRuntime.RetireTarget(Target);
        Target = null;
        TextureIndex = NativeMethods.InvalidHandle;
    }
}

// ==========================================================================
// v7.9 L2D2 : Live2D.dll の開始 / 終了と、描画の命令 (エンジンが持つ)
//   描画 : フレームの初め (カメラより前) に、このフレームに描く物を自分のレンダーターゲットへ
//          SetRenderTarget → ClearColor (透明) → DrawExternal (Live2D.dll の関数がモデルを描く)
//          描いた後のレンダーターゲットは読める状態になる (同じフレームの板 / UI が読む)
// ==========================================================================
internal static class Live2DRuntime
{
    private static bool? s_available;
    private static uint s_callbackId;
    private static readonly List<Live2DInstance> s_instances = new();
    private static GraphicsSettings? s_graphics;

    public static int InstanceCount => s_instances.Count;
    public static int DrawnLastFrame { get; private set; }

    // v8.0 L2D4 : Live2D.dll の関数の組の版 (live2d.h の LIVE2D_API_VERSION。これより古い DLL は使わない)
    public const int RequiredApiVersion = 2;
    public const string LibraryName = "Live2D.dll";
    private static bool s_resolverSet, s_loadedOnce;
    private static string? s_libraryPath, s_unavailableReason;

    public static string? LibraryPath => s_libraryPath;
    public static string? UnavailableReason => s_unavailableReason;

    public static string SharedFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TsumugiEngine", "Plugins", "Live2D");

    public static IReadOnlyList<string> SearchPaths(string? projectRoot)
    {
        var list = new List<string> { Path.Combine(AppContext.BaseDirectory, LibraryName) };
        if (!string.IsNullOrEmpty(projectRoot)) list.Add(Path.Combine(projectRoot, "Plugins", "Live2D", LibraryName));
        list.Add(Path.Combine(SharedFolder, LibraryName));
        return list;
    }

    // DllImport の "Live2D.dll" を、探す場所の最初にある物にする (無ければ普通の探し方 : 戻り値 0)
    private static IntPtr resolve(string name, System.Reflection.Assembly assembly, System.Runtime.InteropServices.DllImportSearchPath? searchPath)
    {
        if (!name.Equals(LibraryName, StringComparison.OrdinalIgnoreCase) && !name.Equals("Live2D", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
        foreach (var path in SearchPaths(AssetDatabase.Current?.ProjectRoot))
        {
            if (!File.Exists(path) || !System.Runtime.InteropServices.NativeLibrary.TryLoad(path, out var handle)) continue;
            s_libraryPath = path;
            return handle;
        }
        return IntPtr.Zero;
    }

    /// <summary>Live2D.dll を読めたか (初めて聞かれた時に読む)</summary>
    public static bool IsAvailable
    {
        get
        {
            if (s_available is { } known) return known;
            if (!s_resolverSet)
            {
                s_resolverSet = true;
                try { System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(Live2DNativeMethods).Assembly, resolve); }
                catch (InvalidOperationException) { }   // 他で決めてあれば普通の探し方 (exe の隣) だけ
            }
            try
            {
                var version = Live2DNativeMethods.Live2D_GetApiVersion();
                s_loadedOnce = true;
                if (version < RequiredApiVersion)
                {
                    s_unavailableReason = $"Live2D.dll is too old (API {version}, needs {RequiredApiVersion}). Build Live2D/Live2D again : {s_libraryPath ?? LibraryName}";
                    s_available = false;
                }
                else
                {
                    s_available = Live2DNativeMethods.Live2D_Startup() != 0;
                    s_unavailableReason = s_available.Value ? null : $"Live2D.dll could not start : {LastError()}";
                }
            }
            catch (DllNotFoundException)
            {
                s_unavailableReason = "Live2D.dll was not found (it is not in the engine package : build it from the Cubism SDK for Native and put it in Plugins/Live2D)";
                s_available = false;
            }
            catch (EntryPointNotFoundException)
            {
                s_loadedOnce = true;
                s_unavailableReason = $"Live2D.dll is too old (made before v7.10). Build Live2D/Live2D again : {s_libraryPath ?? LibraryName}";
                s_available = false;
            }
            s_libraryPath ??= s_available.Value ? Path.Combine(AppContext.BaseDirectory, LibraryName) : null;
            if (s_available.Value) Console.WriteLine($"[Live2D] {s_libraryPath}");
            else Console.WriteLine($"[Live2D] {s_unavailableReason}. Live2D models are disabled.");
            return s_available.Value;
        }
    }

    // 見つからなかった時だけ探し直す (古い DLL を一度読んだら、そのプロセスでは外せないので探し直さない)
    public static bool Retry()
    {
        if (s_available == false && !s_loadedOnce) s_available = null;
        return IsAvailable;
    }

    public static unsafe string LastError() =>
        Live2DNativeMethods.ReadString((o, c) => Live2DNativeMethods.Live2D_GetLastError(o, c));

    internal static void Add(Live2DInstance instance) => s_instances.Add(instance);
    internal static void Remove(Live2DInstance instance) => s_instances.Remove(instance);

    internal static void RetireTarget(RenderTexture? target)
    {
        if (target == null) return;
        if (s_graphics != null) s_graphics.RetireTexture(target);
        else target.Dispose();
    }

    /// <summary>このフレームに描く物の命令を積む (カメラの描画より前)</summary>
    public static void Submit(RenderCommandBuffer cmd, GraphicsSettings graphics)
    {
        s_graphics = graphics;
        DrawnLastFrame = 0;
        if (s_instances.Count == 0 || s_available != true) return;
        var frame = Time.FrameCount;
        RenderCommandBuffer.PassScope? pass = null;
        foreach (var instance in s_instances)
        {
            if (!instance.IsValid || instance.DrawRequestedFrame != frame) continue;
            if (s_callbackId == 0)
            {
                s_callbackId = NativeMethods.Renderer_RegisterExternalDraw(Live2DNativeMethods.Live2D_GetDrawCallback(), IntPtr.Zero);
                if (s_callbackId == 0) return;
            }
            if (!instance.PrepareTarget(graphics)) continue;
            instance.ApplyDrawSettings();
            pass ??= cmd.BeginPass("Live2D");
            cmd.SetRenderTarget(instance.Target!);
            cmd.ClearColor(Vector4.Zero);
            cmd.DrawExternal(s_callbackId, instance.Id);
            DrawnLastFrame++;
        }
        pass?.Dispose();
    }

    /// <summary>終わり : 外の描画の登録と描く先を消す (描画を止める前 = Graphics.Shutdown の前)</summary>
    public static void Detach()
    {
        foreach (var instance in s_instances) instance.ReleaseTarget();
        if (s_callbackId != 0) NativeMethods.Renderer_UnregisterExternalDraw(s_callbackId);
        s_callbackId = 0;
        s_graphics = null;
    }

    /// <summary>終わり : 全部のモデルと Live2D.dll の GPU の物を捨てる (GPU の仕事が終わった後 = Renderer_CleanUp の後)</summary>
    public static void Shutdown()
    {
        if (s_available != true) return;
        foreach (var instance in s_instances.ToArray()) instance.Dispose();
        s_instances.Clear();
        Live2DNativeMethods.Live2D_Shutdown();
        s_available = null;
    }
}
