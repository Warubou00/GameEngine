using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine;

// ==========================================================================
// v5.6 VX6 : SDF (符号付き距離場) のアセット (.sdf.json)。モデルの形から作る「面までの距離」の格子
//   VfxCollisionVolume に付けると、VFX の粒が形に当たる (Collision の With = Sdf) / 形の面に集まる (Forces の ConformToSdf)
//   .sdf.json に書くのは作り方だけ (Model / Resolution / Padding)。中身は読んだ時に別のスレッドで作り (SdfBaker)、
//   プロジェクトの Library/Sdf にキャッシュする (2 回目からは読むだけ。キャッシュの名前は三角形と設定のハッシュ)
//   格子のマスは立方体 (一番長い辺が Resolution マス)。1 マス = half4 (面の向き xyz (モデルの空間) / 距離 (マスの数。中は負))
// ==========================================================================
public sealed class SdfAsset
{
    /// <summary>形のモデル ("builtin:Torus" などのプリミティブ / プロジェクトのモデル)</summary>
    public string Model = "builtin:Torus";
    /// <summary>一番長い辺のマスの数 (8〜128)</summary>
    public int Resolution = 64;
    /// <summary>形の周りの余白 (一番長い辺に対する割合。0〜1)</summary>
    public float Padding = 0.1f;

    [JsonIgnore] public string Path { get; internal set; } = "";
    /// <summary>出来た中身 (作っている間は前の物 / 無ければ null)</summary>
    [JsonIgnore] public SdfData? Data { get; private set; }
    /// <summary>中身が替わるたびに増える (VisualEffectSystem が送り直す)</summary>
    [JsonIgnore] public int Version { get; private set; }
    [JsonIgnore] public string? Error { get; private set; }
    [JsonIgnore] public bool IsBaking => _task is { IsCompleted: false } || _pending;
    /// <summary>最後に作った時間 (ms。キャッシュから読んだ時は読む時間)</summary>
    [JsonIgnore] public double BakeMilliseconds { get; private set; }
    [JsonIgnore] public bool FromCache { get; private set; }

    private Task<(SdfData? Data, string? Error, double Ms, bool Cached)>? _task;
    private bool _pending;

    internal static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };

    public static SdfAsset FromJson(string json, string path = "")
    {
        var asset = JsonSerializer.Deserialize<SdfAsset>(json, Json) ?? new SdfAsset();
        asset.Path = path;
        asset.normalize();
        return asset;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    internal void SetJson(string json)
    {
        var other = JsonSerializer.Deserialize<SdfAsset>(json, Json) ?? new SdfAsset();
        Model = other.Model;
        Resolution = other.Resolution;
        Padding = other.Padding;
        normalize();
    }

    private void normalize()
    {
        Model = (Model ?? "").Trim();
        Resolution = Math.Clamp(Resolution, 8, 128);
        Padding = float.IsFinite(Padding) ? Math.Clamp(Padding, 0.0f, 1.0f) : 0.1f;
    }

    /// <summary>作り直す (形はメインのスレッドで読み、格子は別のスレッドで作る)</summary>
    internal void StartBake(AssetManager assets)
    {
        normalize();
        Error = null;
        (Vector3[] Positions, uint[] Indices) geometry;
        try { geometry = assets.GetSdfGeometry(Model); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            Console.WriteLine($"[Assets] SDF not baked : {Path} ({ex.Message})");
            return;
        }
        var resolution = Resolution;
        var padding = Padding;
        var cacheFolder = assets.SdfCacheFolder;
        if (_task is { IsCompleted: false })
        {
            // 作っている途中 : 終わってから作り直す (同じ配列を 2 つのスレッドで使わない)
            _pending = true;
            return;
        }
        _pending = false;
        _task = Task.Run(() => SdfBaker.LoadOrBake(geometry.Positions, geometry.Indices, resolution, padding, cacheFolder));
    }

    /// <summary>出来た中身を受け取る (メインのスレッド)。替わったら true</summary>
    internal bool Poll(AssetManager assets)
    {
        if (_task == null || !_task.IsCompleted) return false;
        var task = _task;
        _task = null;
        var changed = false;
        if (task.IsFaulted)
        {
            Error = task.Exception?.GetBaseException().Message;
            Console.WriteLine($"[Assets] SDF bake failed : {Path} ({Error})");
        }
        else
        {
            var (data, error, ms, cached) = task.Result;
            Error = error;
            if (data != null)
            {
                Data = data;
                Version++;
                BakeMilliseconds = ms;
                FromCache = cached;
                changed = true;
                Console.WriteLine($"[Assets] SDF {Path} : {data.ResX}x{data.ResY}x{data.ResZ}, {data.TriangleCount} triangles, {(cached ? "from cache" : "baked")} ({ms:F0} ms)");
            }
        }
        if (_pending) StartBake(assets);
        return changed;
    }

    /// <summary>作り終わるまで待つ (テスト / エディター)。戻り値 = 中身がある</summary>
    public bool WaitForBake(AssetManager assets, int timeoutMs = 30000)
    {
        var start = Environment.TickCount64;
        while (true)
        {
            var task = _task;
            if (task != null)
            {
                var left = (int)Math.Max(0, timeoutMs - (Environment.TickCount64 - start));
                if (!task.Wait(left)) return false;
                Poll(assets);
                if (_task != null) continue;   // 作り直しが入った
            }
            return Data != null;
        }
    }
}

/// <summary>v5.6 VX6 : SDF の格子 (SdfAsset.Data)</summary>
public sealed class SdfData
{
    public int ResX { get; init; }
    public int ResY { get; init; }
    public int ResZ { get; init; }
    /// <summary>マス (0, 0, 0) の中心 (モデルの空間)</summary>
    public Vector3 Min { get; init; }
    /// <summary>マス 1 つの長さ (モデルの空間)</summary>
    public float VoxelSize { get; init; }
    /// <summary>half4 (uint2) × マスの数。x → y → z の順</summary>
    public uint[] Voxels { get; init; } = Array.Empty<uint>();
    public int TriangleCount { get; init; }
    public int VoxelCount => ResX * ResY * ResZ;
    public Vector3 Max => Min + new Vector3(ResX - 1, ResY - 1, ResZ - 1) * VoxelSize;

    private Vector4 voxel(int x, int y, int z)
    {
        var i = (x + ResX * (y + ResY * z)) * 2;
        var a = Voxels[i];
        var b = Voxels[i + 1];
        return new Vector4((float)BitConverter.UInt16BitsToHalf((ushort)a), (float)BitConverter.UInt16BitsToHalf((ushort)(a >> 16)),
                           (float)BitConverter.UInt16BitsToHalf((ushort)b), (float)BitConverter.UInt16BitsToHalf((ushort)(b >> 16)));
    }

    /// <summary>モデルの空間の点の距離 (モデルの空間の長さ。中は負) と面の向き。vfxSim.shader の sdfQuery と同じ計算</summary>
    public (float Distance, Vector3 Normal) Sample(Vector3 point)
    {
        var grid = (point - Min) / VoxelSize;
        var top = new Vector3(ResX - 1, ResY - 1, ResZ - 1);
        var clamped = Vector3.Clamp(grid, Vector3.Zero, top);
        var outside = grid - clamped;
        var away = outside.Length();
        var fl = new Vector3(MathF.Floor(clamped.X), MathF.Floor(clamped.Y), MathF.Floor(clamped.Z));
        var f = clamped - fl;
        int x0 = (int)fl.X, y0 = (int)fl.Y, z0 = (int)fl.Z;
        int x1 = Math.Min(x0 + 1, ResX - 1), y1 = Math.Min(y0 + 1, ResY - 1), z1 = Math.Min(z0 + 1, ResZ - 1);
        Vector4 lerp(Vector4 a, Vector4 b, float t) => a + (b - a) * t;
        var s = lerp(lerp(lerp(voxel(x0, y0, z0), voxel(x1, y0, z0), f.X), lerp(voxel(x0, y1, z0), voxel(x1, y1, z0), f.X), f.Y),
                     lerp(lerp(voxel(x0, y0, z1), voxel(x1, y0, z1), f.X), lerp(voxel(x0, y1, z1), voxel(x1, y1, z1), f.X), f.Y), f.Z);
        var n = away > 0.5f ? outside / away : new Vector3(s.X, s.Y, s.Z);
        n = n.LengthSquared() > 1e-10f ? Vector3.Normalize(n) : Vector3.UnitY;
        return ((s.W + away) * VoxelSize, n);
    }
}
