using System.Numerics;

using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v7.9 L2D2 : Live2DModel を動かして、板 (Display = Billboard) を C++ の描画オブジェクトへ (エンジン組み込み。カメラの後 / RenderSyncSystem の前)
//   モデル : Model のパスが変わったら読み直す。毎フレーム Update (Time.DeltaTime × Speed) → 描く頼み (RequestDraw)
//   板 : Quad のモデル + モデルごとのマテリアル (組み込みのシェーダー : 乗算済みアルファの絵を貼る。半透明 / 両面 / 光は当てない)
//        行列は変わった時だけ送る。外された / 無効になった物は描画オブジェクトとマテリアルとモデルを消す
// ==========================================================================
internal sealed unsafe class Live2DSystem
{
    // 板のシェーダー : 描いた絵 (sRGB の色 × α) を線形の色 × α に直して、乗算済みのまま重ねる
    private const string BillboardShaderSource = """
        // Live2D の板 (v7.9 L2D2。エンジン組み込み)
        // @queue transparent
        // @blend premultiplied
        // @cull none
        // @zwrite off
        // @param texture Live2DTexture white
        // @param color Tint (1, 1, 1, 1)
        float4 Surface(SurfaceInput IN)
        {
            float4 c = Live2DTexture.Sample(g_LinearClamp, IN.UV);
            float3 straight = c.a > 0.0001f ? c.rgb / c.a : float3(0.0f, 0.0f, 0.0f);
            float a = saturate(c.a * Tint.a);
            return float4(ToLinear(straight) * Tint.rgb * a, a);
        }
        """;

    private readonly AssetManager _assets;
    private Model _quad;
    private ShaderAsset? _shader;
    private bool _shaderFailed;
    private int _textureSlot = -1, _tintSlot = -1, _paramCount;
    private readonly List<uint> _pendingObjects = new();
    private readonly List<uint> _pendingMaterials = new();
    private readonly List<Live2DInstance> _pendingInstances = new();
    private uint[] _handles = new uint[16];
    private Matrix4x4[] _matrices = new Matrix4x4[16];

    public int ModelCount { get; private set; }
    public double LastMilliseconds { get; private set; }

    public Live2DSystem(World world, AssetManager assets)
    {
        _assets = assets;
        world.GetPool<Live2DModel>().Removed += (_, m) => release(ref m);
    }

    public void Update(World world, Vector3 cameraForward, Vector3 cameraUp)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try { update(world, cameraForward, cameraUp); }
        finally { LastMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
    }

    private void update(World world, Vector3 cameraForward, Vector3 cameraUp)
    {
        flushReleased();
        var pool = world.GetPool<Live2DModel>();
        var components = pool.Components;
        var entities = pool.Entities;
        ModelCount = components.Length;
        if (components.Length == 0) return;
        var transforms = world.GetPool<Transform>();
        var infos = world.GetPool<EntityInfo>();
        var deltaTime = Time.DeltaTime;
        int count = 0;
        for (int i = 0; i < components.Length; i++)
        {
            ref var m = ref components[i];
            var entity = entities[i];
            if (m.OwnerPlusOne != (uint)entity.Id + 1)
            {
                // 写した物 (同じモデルの参照を持っている) : 自分の物を読み直す
                forget(ref m);
                m.OwnerPlusOne = (uint)entity.Id + 1;
            }
            if (!world.IsActive(entity)) { hideBillboard(ref m); continue; }

            // モデル (パスが変わったら読み直す)
            if (m.LoadedPath != m.Model)
            {
                release(ref m);
                m.LoadedPath = m.Model;
                m.LoadErrorText = null;
                if (!string.IsNullOrEmpty(m.Model) && Live2DRuntime.IsAvailable)
                {
                    var file = _assets.Database?.ToAssetPath(m.Model) is { } assetPath ? _assets.Database.FullPath(assetPath) : m.Model;
                    m.LoadedInstance = Live2DInstance.Load(file, out var error);
                    if (m.LoadedInstance == null) { m.LoadErrorText = error ?? "could not load"; Console.WriteLine($"[Live2D] {m.Model} : {error}"); }
                }
            }
            var instance = m.LoadedInstance;
            if (instance == null || !instance.IsValid) { hideBillboard(ref m); continue; }

            // 値を渡して動かす
            instance.Width = m.TextureWidth;
            instance.Height = m.TextureHeight;
            instance.Scale = m.ModelScale;
            instance.Offset = m.ModelOffset;
            instance.Color = m.Color;
            instance.HighPrecisionMask = m.HighPrecisionMask;
            instance.EyeBlink = m.EyeBlink;
            instance.Breath = m.Breath;
            instance.Physics = m.Physics;
            instance.Pose = m.Pose;
            instance.LipSync = m.LipSync;
            if (m.AppliedExpression != m.Expression)
            {
                instance.SetExpression(m.Expression);
                m.AppliedExpression = m.Expression;
            }
            if (!string.IsNullOrEmpty(m.IdleMotionGroup) && instance.IsMotionFinished) instance.StartRandomMotion(m.IdleMotionGroup, Live2DMotionPriority.Idle);
            instance.Update(deltaTime * Math.Max(0.0f, m.Speed));

            // 板
            ref var transform = ref transforms.TryGet(entity.Id, out var hasTransform);
            if (m.Display != Live2DDisplay.Billboard || !hasTransform || !transform.HasMatrix || m.Height <= 0.0f || m.Color.W <= 0.0f) { hideBillboard(ref m); continue; }
            instance.RequestDraw();   // 板に出す時だけ描く (TextureOnly は使う側が頼む。ULive2DImage は自分で頼む)
            if (!prepareBillboard(ref m, instance, infos, entity)) continue;
            var aspect = (float)Math.Max(16, m.TextureWidth) / Math.Max(16, m.TextureHeight);
            var size = new Vector2(m.Height * aspect, m.Height);
            var local = Matrix4x4.CreateTranslation(0.5f - m.Pivot.X, 0.5f - m.Pivot.Y, 0) * Matrix4x4.CreateScale(size.X, size.Y, 1);
            Matrix4x4 world4;
            if (m.Billboard == SpriteBillboard.None) world4 = local * transform.LocalToWorld;
            else
            {
                Matrix4x4.Decompose(transform.LocalToWorld, out var scale, out _, out var position);
                var forward = cameraForward;
                var up = cameraUp;
                if (m.Billboard == SpriteBillboard.Vertical) { forward = new Vector3(forward.X, 0, forward.Z); up = Vector3.UnitY; }
                if (forward.LengthSquared() < 1e-8f) forward = Vector3.UnitZ;
                var rotation = MathEx.LookRotation(Vector3.Normalize(forward), up);
                world4 = local * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
            }
            if (m.HasSentMatrix && m.SentMatrix == world4) continue;
            m.SentMatrix = world4;
            m.HasSentMatrix = true;
            if (count == _handles.Length) { Array.Resize(ref _handles, count * 2); Array.Resize(ref _matrices, count * 2); }
            _handles[count] = m.RenderObject;
            _matrices[count] = world4;
            count++;
        }
        if (count > 0)
        {
            fixed (uint* h = _handles)
            fixed (Matrix4x4* mat = _matrices)
                NativeMethods.Renderer_SetRenderObjectTransforms(h, mat, (uint)count);
        }
    }

    // 板の描画オブジェクト / マテリアルを用意して、テクスチャ (描いた絵) と色を付ける
    private bool prepareBillboard(ref Live2DModel m, Live2DInstance instance, ComponentPool<EntityInfo> infos, Entity entity)
    {
        if (!ensureShader()) return false;
        // 描く先は描画の初めに作られる。まだ無ければ (最初のフレーム) 板は次のフレームから
        if (instance.TextureIndex == NativeMethods.InvalidHandle) return false;
        if (!_quad.IsValid) _quad = _assets.LoadPrimitive(PrimitiveShape.Quad);
        if (m.MaterialHandle == NativeMethods.InvalidHandle)
        {
            var desc = new NativeMethods.MaterialDesc { Color = Vector4.One, Roughness = 1.0f, Flags = 1u | 2u };   // 半透明 + 両面
            m.MaterialHandle = NativeMethods.Renderer_CreateMaterial(desc);
            if (m.MaterialHandle == NativeMethods.InvalidHandle) return false;
            m.AppliedTexture = NativeMethods.InvalidHandle;
        }
        if (m.AppliedTexture != instance.TextureIndex || m.AppliedColor != m.Color)
        {
            var data = stackalloc float[_paramCount * 4];
            for (int i = 0; i < _paramCount * 4; i++) data[i] = 0.0f;
            data[_textureSlot * 4] = BitConverter.Int32BitsToSingle((int)instance.TextureIndex);
            data[_tintSlot * 4 + 0] = 1.0f; data[_tintSlot * 4 + 1] = 1.0f; data[_tintSlot * 4 + 2] = 1.0f; data[_tintSlot * 4 + 3] = 1.0f;   // 色はモデルに掛けてある
            NativeMethods.Renderer_SetMaterialShader(m.MaterialHandle, _shader!.Id, data, (uint)_paramCount);
            m.AppliedTexture = instance.TextureIndex;
            m.AppliedColor = m.Color;
        }
        if (m.RenderObject == NativeMethods.InvalidHandle)
        {
            uint handle;
            NativeMethods.Renderer_CreateRenderObjects(_quad.Handle, 1, &handle);
            if (handle == NativeMethods.InvalidHandle) return false;
            m.RenderObject = handle;
            m.AppliedFlagsPlusOne = 0;
            m.HasSentMatrix = false;
            NativeMethods.Renderer_SetRenderObjectMaterial(handle, m.MaterialHandle);
        }
        var layer = infos.Has(entity.Id) ? Math.Clamp(infos.Get(entity.Id).Layer, 0, 31) : 0;
        var wanted = (1u | ((uint)layer << 8)) + 1;   // 影は落とさない
        if (wanted != m.AppliedFlagsPlusOne)
        {
            NativeMethods.Renderer_SetRenderObjectFlags(m.RenderObject, 1u, 1u << layer);
            m.AppliedFlagsPlusOne = wanted;
        }
        return true;
    }

    private bool ensureShader()
    {
        if (_shader is { IsValid: true }) return true;
        if (_shaderFailed) return false;
        _shader = new ShaderAsset("(engine)/Live2DBillboard.hlsl");
        if (!_shader.Compile(BillboardShaderSource))
        {
            Console.WriteLine($"[Live2D] Billboard shader : {_shader.Error}");
            _shaderFailed = true;
            return false;
        }
        foreach (var p in _shader.Parameters)
        {
            if (p.Name == "Live2DTexture") _textureSlot = p.Slot;
            else if (p.Name == "Tint") _tintSlot = p.Slot;
            _paramCount = Math.Max(_paramCount, p.Slot + 1);
        }
        return _textureSlot >= 0 && _tintSlot >= 0;
    }

    // 板を消す (モデルは残す)
    private void hideBillboard(ref Live2DModel m)
    {
        if (m.RenderObject != NativeMethods.InvalidHandle) _pendingObjects.Add(m.RenderObject);
        m.RenderObject = NativeMethods.InvalidHandle;
        m.HasSentMatrix = false;
        m.AppliedFlagsPlusOne = 0;
    }

    // 全部消す (モデル / 板 / マテリアル)。C++ の物は次の Update の初めにまとめて消す
    private void release(ref Live2DModel m)
    {
        hideBillboard(ref m);
        if (m.MaterialHandle != NativeMethods.InvalidHandle) _pendingMaterials.Add(m.MaterialHandle);
        if (m.LoadedInstance != null) _pendingInstances.Add(m.LoadedInstance);
        forget(ref m);
    }

    // 参照だけ外す (写した物。元の持ち主が消す)
    private static void forget(ref Live2DModel m)
    {
        m.LoadedInstance = null;
        m.LoadedPath = null;
        m.AppliedExpression = null;
        m.RenderObject = NativeMethods.InvalidHandle;
        m.MaterialHandle = NativeMethods.InvalidHandle;
        m.AppliedTexture = NativeMethods.InvalidHandle;
        m.HasSentMatrix = false;
        m.AppliedFlagsPlusOne = 0;
    }

    private void flushReleased()
    {
        if (_pendingObjects.Count > 0)
        {
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_pendingObjects);
            fixed (uint* handles = span) NativeMethods.Renderer_DestroyRenderObjects(handles, (uint)span.Length);
            _pendingObjects.Clear();
        }
        foreach (var material in _pendingMaterials) NativeMethods.Renderer_DestroyMaterial(material);
        _pendingMaterials.Clear();
        foreach (var instance in _pendingInstances) instance.Dispose();
        _pendingInstances.Clear();
    }

    /// <summary>終わり (エンジンの Dispose)</summary>
    public void Shutdown()
    {
        flushReleased();
        _shader?.Dispose();
        _shader = null;
    }
}
