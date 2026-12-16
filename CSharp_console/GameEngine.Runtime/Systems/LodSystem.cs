using System.Numerics;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v7.6 ST2 : メッシュの LOD を選ぶ (エンジン組み込み。RenderSyncSystem の後に動く)
//   LOD のあるモデルの MeshRenderer だけを見て、包み球の直径が画面の高さの何割か (どのカメラでも一番大きい値) から番号を決める
//   番号が変わった物だけを、まとめて C++ へ送る (C++ は描く形を差し替えて描画リストを作り直す)
//   LOD のあるモデルが無ければ何もしない。ForceLod (確認用) があればその番号
//   倍率 : Project Settings > Rendering > Lod Bias (大きいほど細かい形が遠くまで続く)
// ==========================================================================
internal sealed unsafe class LodSystem
{
    private uint[] _objects = new uint[256];
    private uint[] _levels  = new uint[256];

    /// <summary>LOD のあるモデルの描画オブジェクトの数 (前のフレーム)</summary>
    public int LodObjects { get; private set; }

    /// <summary>前のフレームに番号が変わった数</summary>
    public int SwitchedLastFrame { get; private set; }

    /// <summary>前のフレームに選ぶのにかかった時間 (ms)</summary>
    public double LastMilliseconds { get; private set; }

    public void Update(World world, AssetManager assets, CameraSystem cameras, float bias)
    {
        SwitchedLastFrame = 0;
        if (assets.LodModelCount == 0 && LodObjects == 0) { LastMilliseconds = 0.0; return; }
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var renderers  = world.GetPool<MeshRenderer>();
        var transforms = world.GetPool<Transform>();
        var entities   = renderers.Entities;
        var components = renderers.Components;
        var views = cameras.ViewCount;
        var count = 0;
        var objects = 0;
        for (int i = 0; i < components.Length; i++)
        {
            ref var renderer = ref components[i];
            if (!renderer.Created) continue;
            var info = assets.GetLods(renderer.Model.Handle);
            int wanted;
            if (info == null) wanted = 0;   // LOD が外れた (読み直し) 時は本体に戻す
            else
            {
                objects++;
                var levels = info.Levels.Length;
                if (renderer.ForceLodPlusOne > 0) wanted = Math.Min(renderer.ForceLodPlusOne - 1, levels);
                else if (views == 0) wanted = Math.Min(renderer.AppliedLod, levels);
                else
                {
                    ref var transform = ref transforms.TryGet(entities[i].Id, out var found);
                    if (!found || !transform.HasMatrix) continue;
                    var m = transform.LocalToWorld;
                    var center = Vector3.Transform(info.Center, m);
                    var scale = MathF.Sqrt(MathF.Max(MathF.Max(
                        m.M11 * m.M11 + m.M12 * m.M12 + m.M13 * m.M13,
                        m.M21 * m.M21 + m.M22 * m.M22 + m.M23 * m.M23),
                        m.M31 * m.M31 + m.M32 * m.M32 + m.M33 * m.M33));
                    var radius = info.Radius * scale;
                    var height = 0.0f;
                    for (int v = 0; v < views; v++)
                    {
                        var distance = Vector3.Distance(center, cameras.ViewPositions[v]);
                        height = MathF.Max(height, ModelLods.ScreenHeight(radius, distance, cameras.ProjectionScaleY[v], cameras.Orthographic[v]));
                    }
                    wanted = ModelLods.Select(info.ScreenHeights, levels, height, renderer.AppliedLod, bias);
                }
            }
            if (wanted == renderer.AppliedLod) continue;
            renderer.AppliedLod = wanted;
            if (count == _objects.Length)
            {
                Array.Resize(ref _objects, count * 2);
                Array.Resize(ref _levels, count * 2);
            }
            _objects[count] = renderer.Handle;
            _levels[count]  = (uint)wanted;
            count++;
        }
        if (count > 0)
        {
            fixed (uint* o = _objects)
            fixed (uint* l = _levels)
                NativeMethods.Renderer_SetRenderObjectLods(o, l, (uint)count);
        }
        LodObjects = objects;
        SwitchedLastFrame = count;
        LastMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
}
