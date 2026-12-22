using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameEngine.Fbx;

namespace GameEngine;

// ==========================================================================
// v8.1 ST6 : ステージとして取り込む (大きな地形の FBX を、エンジンが塊 / LOD / 当たり用に分ける)
//   .meta の "stage" : { "grid": [4, 6], "detail": 0.13, "lods": [0.25, 0.08], "collision": 0.1 }
//     grid      : 横 (X) × 奥 (Z) の分け方 (面の中心が入るマス)
//     detail    : LOD0 の面の割合 (元の FBX に対して。1 = 減らさない)
//     lods      : LOD1 以降の面の割合 (1 つ前の LOD に対して)
//     collision : 当たり用の面の割合 (LOD0 に対して。0 = 作らない)
//   結果は Library/Imported/<ハッシュ>.stage (FBX の中身 + 設定 + 処理の版のハッシュ)。元の FBX には触らない
//   読み方 : xxx.mod.fbx#<名前>_Chunk_X_Z (塊。LOD 付き) / xxx.mod.fbx#<名前>_COL (当たり用)。<名前> = ファイル名から .mod.fbx を取った物
//     塊の形は塊の中心が原点 (中心はエンティティの位置。Place by Nodes が置く)
//   塊の境目 : 境目の点は全部の LOD で同じ (粗い LOD に合わせて間引いた点だけ) → 隣の塊が別の LOD でも隙間ができない
// ==========================================================================
public sealed class StageImportSettings
{
    public const int MaxGrid = 16, MaxLods = 6;

    public int GridX = 4;
    public int GridZ = 4;
    public float Detail = 1.0f;
    public float[] Lods = { 0.25f, 0.08f };
    public float Collision = 0.1f;

    public StageImportSettings Clone() => new() { GridX = GridX, GridZ = GridZ, Detail = Detail, Lods = (float[])Lods.Clone(), Collision = Collision };

    /// <summary>値を使える範囲に入れる</summary>
    public void Clamp()
    {
        GridX = Math.Clamp(GridX, 1, MaxGrid);
        GridZ = Math.Clamp(GridZ, 1, MaxGrid);
        Detail = float.IsFinite(Detail) ? Math.Clamp(Detail, 0.01f, 1.0f) : 1.0f;
        Lods = Lods.Where(float.IsFinite).Take(MaxLods).Select(v => Math.Clamp(v, 0.01f, 1.0f)).ToArray();
        Collision = float.IsFinite(Collision) ? Math.Clamp(Collision, 0.0f, 1.0f) : 0.0f;
    }

    /// <summary>キャッシュのハッシュに入れる文字 (値が同じなら同じ)</summary>
    public string Key => string.Create(CultureInfo.InvariantCulture,
        $"grid={GridX}x{GridZ};detail={Detail:R};lods={string.Join(",", Lods.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))};collision={Collision:R}");

    public string ToJson() => string.Create(CultureInfo.InvariantCulture,
        $"{{ \"grid\": [{GridX}, {GridZ}], \"detail\": {Detail:R}, \"lods\": [{string.Join(", ", Lods.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))}], \"collision\": {Collision:R} }}");
}

/// <summary>取り込んだ形 1 つ (塊の 1 つの LOD / 当たり用)</summary>
public sealed class StageMesh
{
    public Vector3[] Positions = Array.Empty<Vector3>();
    public Vector3[] Normals = Array.Empty<Vector3>();
    public Vector2[] UVs = Array.Empty<Vector2>();
    public Vector4[] Colors = Array.Empty<Vector4>();
    public int[] SourceVertices = Array.Empty<int>();   // 頂点ごとの元の点 (位置でまとめた番号。隙間の確かめ用)
    public uint[] Indices = Array.Empty<uint>();
    public (int Material, int FirstIndex, int IndexCount)[] SubMeshes = Array.Empty<(int, int, int)>();
    public int TriangleCount => Indices.Length / 3;
}

public sealed class StageChunk
{
    public string Name = "";
    public int X, Z;
    public Vector3 Center;                       // 塊の中心 (モデルの空間)。形はここが原点
    public List<StageMesh> Levels = new();       // LOD0, LOD1, ...
}

public sealed class StageData
{
    public string BaseName = "";
    public string SettingsKey = "";
    public int GridX, GridZ;
    public int SourceTriangles;
    public List<string> MaterialNames = new();
    public List<StageChunk> Chunks = new();
    public StageMesh? Collision;                 // モデルの空間 (エンティティは原点)
    public double ProcessMilliseconds;
    public int ForcedCollapses;
    public int RemainingChain;                   // つぶせなかった境目の点 (0 でないと隙間ができうる)

    public int LevelCount => Chunks.Count > 0 ? Chunks.Max(c => c.Levels.Count) : 0;
    public int TriangleCount(int level) => Chunks.Sum(c => c.Levels.Count > level ? c.Levels[level].TriangleCount : 0);
    public StageChunk? FindChunk(string name) => Chunks.FirstOrDefault(c => c.Name.Equals(name, StringComparison.Ordinal));
}

public static class StageImport
{
    /// <summary>処理の版 (変えるとキャッシュを作り直す)</summary>
    public const int Version = 1;
    private const uint Magic = 0x47545354;   // "TSTG"

    // ---------------------------------------------------------------------
    // 名前
    // ---------------------------------------------------------------------

    /// <summary>ノードの名前の頭 (Stage.mod.fbx → Stage)</summary>
    public static string BaseName(string fbxPath)
    {
        var name = Path.GetFileName(fbxPath.Split('#')[0]);
        foreach (var suffix in new[] { ".mod.fbx", ".fbx" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
        return name;
    }

    public static string ChunkName(string baseName, int x, int z) => $"{baseName}_Chunk_{x}_{z}";
    public static string CollisionName(string baseName) => baseName + ModelNodes.CollisionSuffix;

    // ---------------------------------------------------------------------
    // 設定 (.meta の "stage")
    // ---------------------------------------------------------------------

    /// <summary>.meta の "stage" (無い / 読めない時は null = 普通の FBX)</summary>
    public static StageImportSettings? ReadMeta(string metaPath)
    {
        try
        {
            if (!File.Exists(metaPath)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("stage", out var stage) || stage.ValueKind != JsonValueKind.Object) return null;
            var settings = new StageImportSettings();
            if (stage.TryGetProperty("grid", out var grid) && grid.ValueKind == JsonValueKind.Array && grid.GetArrayLength() == 2)
            {
                if (grid[0].TryGetInt32(out var x)) settings.GridX = x;
                if (grid[1].TryGetInt32(out var z)) settings.GridZ = z;
            }
            if (stage.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.Number) settings.Detail = detail.GetSingle();
            if (stage.TryGetProperty("lods", out var lods) && lods.ValueKind == JsonValueKind.Array)
                settings.Lods = lods.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number).Select(v => v.GetSingle()).ToArray();
            if (stage.TryGetProperty("collision", out var collision) && collision.ValueKind == JsonValueKind.Number) settings.Collision = collision.GetSingle();
            settings.Clamp();
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>.meta の "stage" を書く (null なら消す。他の項目はそのまま)。.meta が無ければ false</summary>
    public static bool WriteMeta(string metaPath, StageImportSettings? settings)
    {
        if (!File.Exists(metaPath)) return false;
        using var document = JsonDocument.Parse(File.ReadAllText(metaPath, Encoding.UTF8));
        if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
        string? json = null;
        if (settings != null) { var s = settings.Clone(); s.Clamp(); json = s.ToJson(); }
        var lines = new List<string>();
        var wrote = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.NameEquals("stage"))
            {
                if (json != null) lines.Add($"  \"stage\": {json}");
                wrote = true;
                continue;
            }
            var value = property.Value.ValueKind == JsonValueKind.String ? JsonSerializer.Serialize(property.Value.GetString(), SoundImportSettings.MetaJson) : property.Value.GetRawText();
            lines.Add($"  {JsonSerializer.Serialize(property.Name, SoundImportSettings.MetaJson)}: {value}");
        }
        if (!wrote && json != null) lines.Add($"  \"stage\": {json}");
        File.WriteAllText(metaPath, "{\r\n" + string.Join(",\r\n", lines) + "\r\n}\r\n", new UTF8Encoding(false));
        return true;
    }

    // ---------------------------------------------------------------------
    // キャッシュ
    // ---------------------------------------------------------------------

    /// <summary>キャッシュのファイルの名前 (FBX の中身 + 設定 + 名前 + 処理の版)</summary>
    public static string CacheName(string fbxFile, StageImportSettings settings, string baseName)
    {
        using var sha = SHA256.Create();
        using (var stream = File.OpenRead(fbxFile))
        {
            var buffer = new byte[1 << 20];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) sha.TransformBlock(buffer, 0, read, null, 0);
        }
        var tail = Encoding.UTF8.GetBytes($"|{settings.Key}|{baseName}|v{Version}");
        sha.TransformFinalBlock(tail, 0, tail.Length);
        return Convert.ToHexString(sha.Hash!)[..32].ToLowerInvariant() + ".stage";
    }

    public static void Save(StageData data, string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".tmp";
        using (var stream = File.Create(temp))
        using (var w = new BinaryWriter(stream, Encoding.UTF8))
        {
            w.Write(Magic); w.Write(Version);
            w.Write(data.BaseName); w.Write(data.SettingsKey);
            w.Write(data.GridX); w.Write(data.GridZ); w.Write(data.SourceTriangles);
            w.Write(data.ProcessMilliseconds); w.Write(data.ForcedCollapses); w.Write(data.RemainingChain);
            w.Write(data.MaterialNames.Count);
            foreach (var name in data.MaterialNames) w.Write(name);
            w.Write(data.Chunks.Count);
            foreach (var chunk in data.Chunks)
            {
                w.Write(chunk.Name); w.Write(chunk.X); w.Write(chunk.Z);
                w.Write(chunk.Center.X); w.Write(chunk.Center.Y); w.Write(chunk.Center.Z);
                w.Write(chunk.Levels.Count);
                foreach (var level in chunk.Levels) writeMesh(w, level);
            }
            w.Write(data.Collision != null);
            if (data.Collision != null) writeMesh(w, data.Collision);
        }
        File.Move(temp, file, true);
    }

    /// <summary>キャッシュを読む (無い / 版が違う / 壊れている時は null)</summary>
    public static StageData? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var stream = File.OpenRead(file);
            using var r = new BinaryReader(stream, Encoding.UTF8);
            if (r.ReadUInt32() != Magic || r.ReadInt32() != Version) return null;
            var data = new StageData { BaseName = r.ReadString(), SettingsKey = r.ReadString(), GridX = r.ReadInt32(), GridZ = r.ReadInt32(), SourceTriangles = r.ReadInt32(),
                                       ProcessMilliseconds = r.ReadDouble(), ForcedCollapses = r.ReadInt32(), RemainingChain = r.ReadInt32() };
            var materials = r.ReadInt32();
            for (int i = 0; i < materials; i++) data.MaterialNames.Add(r.ReadString());
            var chunks = r.ReadInt32();
            for (int i = 0; i < chunks; i++)
            {
                var chunk = new StageChunk { Name = r.ReadString(), X = r.ReadInt32(), Z = r.ReadInt32(), Center = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()) };
                var levels = r.ReadInt32();
                for (int k = 0; k < levels; k++) chunk.Levels.Add(readMesh(r));
                data.Chunks.Add(chunk);
            }
            if (r.ReadBoolean()) data.Collision = readMesh(r);
            return data;
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static void writeArray<T>(BinaryWriter w, T[] values) where T : unmanaged
    {
        w.Write(values.Length);
        w.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }

    private static T[] readArray<T>(BinaryReader r) where T : unmanaged
    {
        var count = r.ReadInt32();
        if (count < 0 || count > 1 << 28) throw new IOException("bad stage cache");
        var values = new T[count];
        var bytes = MemoryMarshal.AsBytes(values.AsSpan());
        if (r.Read(bytes) != bytes.Length) throw new EndOfStreamException();
        return values;
    }

    private static void writeMesh(BinaryWriter w, StageMesh mesh)
    {
        writeArray(w, mesh.Positions); writeArray(w, mesh.Normals); writeArray(w, mesh.UVs); writeArray(w, mesh.Colors);
        writeArray(w, mesh.SourceVertices); writeArray(w, mesh.Indices);
        w.Write(mesh.SubMeshes.Length);
        foreach (var (material, first, count) in mesh.SubMeshes) { w.Write(material); w.Write(first); w.Write(count); }
    }

    private static StageMesh readMesh(BinaryReader r)
    {
        var mesh = new StageMesh
        {
            Positions = readArray<Vector3>(r), Normals = readArray<Vector3>(r), UVs = readArray<Vector2>(r), Colors = readArray<Vector4>(r),
            SourceVertices = readArray<int>(r), Indices = readArray<uint>(r),
        };
        var subs = r.ReadInt32();
        mesh.SubMeshes = new (int, int, int)[subs];
        for (int i = 0; i < subs; i++) mesh.SubMeshes[i] = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        return mesh;
    }

    /// <summary>取り込んだ形を FBX から読んだ形と同じ入れ物にする (マテリアルは materials の番号)</summary>
    public static FbxModelData ToModelData(StageMesh mesh, List<FbxMaterialData> materials)
    {
        var data = new FbxModelData
        {
            Positions = mesh.Positions.ToList(), Normals = mesh.Normals.ToList(), UVs = mesh.UVs.ToList(), Colors = mesh.Colors.ToList(),
            Indices = mesh.Indices.ToList(), Materials = materials, MeshCount = 1,
        };
        foreach (var (material, first, count) in mesh.SubMeshes)
            if (count > 0) data.SubMeshes.Add(new FbxSubMeshData { Material = material, FirstIndex = first, IndexCount = count });
        foreach (var p in mesh.Positions) { data.BoundsMin = Vector3.Min(data.BoundsMin, p); data.BoundsMax = Vector3.Max(data.BoundsMax, p); }
        return data;
    }

    // ---------------------------------------------------------------------
    // 処理
    // ---------------------------------------------------------------------

    private sealed class ChainInfo
    {
        public int[] Vertices = Array.Empty<int>();   // 角 → … → 角 (輪は最初と最後が同じ角)
        public bool Border;                           // 塊の境目
    }

    /// <summary>
    /// FBX から読んだ形 (モデル全体。エンジンの空間) を塊 / LOD / 当たり用に分ける。
    /// progress = (0〜1, 今していること)。別のスレッドから呼んでよい
    /// </summary>
    public static StageData Process(FbxModelData source, StageImportSettings settings, string baseName, Action<float, string>? progress = null, CancellationToken cancel = default)
    {
        var watch = Stopwatch.StartNew();
        settings = settings.Clone();
        settings.Clamp();
        var data = new StageData { BaseName = baseName, SettingsKey = settings.Key, GridX = settings.GridX, GridZ = settings.GridZ, SourceTriangles = source.TriangleCount };
        data.MaterialNames.AddRange(source.Materials.Select(m => m.Name));
        progress?.Invoke(0.0f, "Welding");

        // 1. 位置で点をまとめる
        var wedgeCount = source.Positions.Count;
        var weldOf = new int[wedgeCount];
        var welded = new List<Vector3>(wedgeCount / 2);
        {
            var map = new Dictionary<Vector3, int>(wedgeCount / 2);
            for (int i = 0; i < wedgeCount; i++)
            {
                var p = source.Positions[i];
                if (!map.TryGetValue(p, out var id)) { id = welded.Count; map[p] = id; welded.Add(p); }
                weldOf[i] = id;
            }
        }
        var positions = welded.ToArray();
        var vertexCount = positions.Length;
        var indices = CollectionsMarshal.AsSpan(source.Indices).ToArray();
        var triangleCount = indices.Length / 3;
        var triangleMaterial = new int[triangleCount];
        foreach (var sub in source.SubMeshes)
            for (int t = sub.FirstIndex / 3; t < (sub.FirstIndex + sub.IndexCount) / 3 && t < triangleCount; t++) triangleMaterial[t] = sub.Material;

        // 2. 面の中心で塊に分ける (X と Z)
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var p in positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        var chunkCount = settings.GridX * settings.GridZ;
        var triangleChunk = new int[triangleCount];
        float spanX = Math.Max(max.X - min.X, 1e-6f), spanZ = Math.Max(max.Z - min.Z, 1e-6f);
        for (int t = 0; t < triangleCount; t++)
        {
            var c = (positions[weldOf[indices[t * 3]]] + positions[weldOf[indices[t * 3 + 1]]] + positions[weldOf[indices[t * 3 + 2]]]) / 3.0f;
            var x = Math.Clamp((int)((c.X - min.X) / spanX * settings.GridX), 0, settings.GridX - 1);
            var z = Math.Clamp((int)((c.Z - min.Z) / spanZ * settings.GridZ), 0, settings.GridZ - 1);
            triangleChunk[t] = z * settings.GridX + x;
        }
        cancel.ThrowIfCancellationRequested();
        progress?.Invoke(0.05f, "Finding borders");

        // 3. 線になる辺 (塊の境目 / 縁 / 材質の境目 / 3 枚以上の辺)
        var corner = new bool[vertexCount];
        var firstChunk = new int[vertexCount]; var secondChunk = new int[vertexCount];
        {
            Array.Fill(firstChunk, -1); Array.Fill(secondChunk, -1);
            for (int t = 0; t < triangleCount; t++)
                for (int k = 0; k < 3; k++)
                {
                    var v = weldOf[indices[t * 3 + k]]; var c = triangleChunk[t];
                    if (firstChunk[v] < 0 || firstChunk[v] == c) firstChunk[v] = c;
                    else if (secondChunk[v] < 0 || secondChunk[v] == c) secondChunk[v] = c;
                    else corner[v] = true;   // 3 つ以上の塊に触る
                }
        }
        var keys = new ulong[triangleCount * 3];
        var owners = new int[triangleCount * 3];
        for (int t = 0; t < triangleCount; t++)
            for (int k = 0; k < 3; k++)
            {
                int a = weldOf[indices[t * 3 + k]], b = weldOf[indices[t * 3 + (k + 1) % 3]];
                keys[t * 3 + k] = a < b ? (ulong)a << 32 | (uint)b : (ulong)b << 32 | (uint)a;
                owners[t * 3 + k] = t;
            }
        Array.Sort(keys, owners);
        cancel.ThrowIfCancellationRequested();
        var featureA = new List<int>(); var featureB = new List<int>(); var featureSet = new List<long>(); var featureBorder = new List<bool>();
        for (int i = 0; i < keys.Length;)
        {
            int j = i + 1;
            while (j < keys.Length && keys[j] == keys[i]) j++;
            int a = (int)(keys[i] >> 32), b = (int)(keys[i] & 0xffffffff);
            var count = j - i;
            if (a != b)
            {
                if (count >= 3) { corner[a] = corner[b] = true; featureA.Add(a); featureB.Add(b); featureSet.Add(-1); featureBorder.Add(false); }
                else
                {
                    var t0 = owners[i]; var t1 = count == 2 ? owners[i + 1] : -1;
                    if (count == 1 || triangleChunk[t0] != triangleChunk[t1] || triangleMaterial[t0] != triangleMaterial[t1])
                    {
                        var border = count == 2 && triangleChunk[t0] != triangleChunk[t1];
                        long set = border ? 1L << 40 | (long)Math.Min(triangleChunk[t0], triangleChunk[t1]) << 20 | (long)Math.Max(triangleChunk[t0], triangleChunk[t1]) : triangleChunk[t0];
                        featureA.Add(a); featureB.Add(b); featureSet.Add(set); featureBorder.Add(border);
                    }
                }
            }
            i = j;
        }
        keys = Array.Empty<ulong>(); owners = Array.Empty<int>();

        // 線の点のつながり (CSR)
        var featureCount = featureA.Count;
        var degree = new int[vertexCount + 1];
        for (int e = 0; e < featureCount; e++) { degree[featureA[e]]++; degree[featureB[e]]++; }
        var start = new int[vertexCount + 1];
        for (int v = 0; v < vertexCount; v++) start[v + 1] = start[v] + degree[v];
        var fill = (int[])start.Clone();
        var adjacentEdge = new int[featureCount * 2];
        for (int e = 0; e < featureCount; e++) { adjacentEdge[fill[featureA[e]]++] = e; adjacentEdge[fill[featureB[e]]++] = e; }
        // 1 つの塊の中で違うウェッジ (UV の継ぎ目) を持つ線の点は動かさない (線に沿ってつぶすと、片側の三角形の UV を付け替えられない)
        {
            var wedgeFirst = new int[vertexCount]; var wedgeSecond = new int[vertexCount];
            Array.Fill(wedgeFirst, -1); Array.Fill(wedgeSecond, -1);
            for (int t = 0; t < triangleCount; t++)
                for (int k = 0; k < 3; k++)
                {
                    var w = (int)indices[t * 3 + k]; var v = weldOf[w];
                    if (degree[v] == 0) continue;
                    ref var slot = ref (triangleChunk[t] == firstChunk[v] ? ref wedgeFirst[v] : ref wedgeSecond[v]);
                    if (slot < 0) slot = w;
                    else if (slot != w) corner[v] = true;
                }
        }
        for (int v = 0; v < vertexCount; v++)
        {
            var d = degree[v];
            if (d == 0) continue;
            if (d != 2) { corner[v] = true; continue; }
            var e0 = adjacentEdge[start[v]]; var e1 = adjacentEdge[start[v] + 1];
            if (featureSet[e0] != featureSet[e1] || featureSet[e0] < 0) corner[v] = true;
        }

        // 線 (角から角まで / 角の無い輪)
        var chains = new List<ChainInfo>();
        var used = new bool[featureCount];
        var chainOf = new int[vertexCount]; var chainPos = new int[vertexCount];
        Array.Fill(chainOf, -1);
        void walk(int from, int edge)
        {
            var list = new List<int> { from };
            var current = from;
            var border = featureBorder[edge];
            while (true)
            {
                used[edge] = true;
                var next = featureA[edge] == current ? featureB[edge] : featureA[edge];
                list.Add(next);
                if (corner[next]) break;
                var e0 = adjacentEdge[start[next]]; var e1 = adjacentEdge[start[next] + 1];
                var following = e0 == edge ? e1 : e0;
                if (used[following]) break;
                current = next; edge = following;
            }
            var chain = new ChainInfo { Vertices = list.ToArray(), Border = border };
            for (int i = 1; i < list.Count - 1; i++) { chainOf[list[i]] = chains.Count; chainPos[list[i]] = i; }
            chains.Add(chain);
        }
        for (int v = 0; v < vertexCount; v++)
        {
            if (!corner[v]) continue;
            for (int i = start[v]; i < start[v + 1]; i++) if (!used[adjacentEdge[i]]) walk(v, adjacentEdge[i]);
        }
        for (int v = 0; v < vertexCount; v++)   // 角の無い輪 : 一番小さい番号を角にする
        {
            if (degree[v] != 2 || corner[v] || used[adjacentEdge[start[v]]]) continue;
            corner[v] = true;
            chainOf[v] = -1;
            walk(v, adjacentEdge[start[v]]);
        }
        for (int v = 0; v < vertexCount; v++)   // 2 つの塊に触るのに塊の境目の線の上でない点 (点だけで触る) は動かさない
            if (secondChunk[v] >= 0 && !corner[v] && (chainOf[v] < 0 || !chains[chainOf[v]].Border)) corner[v] = true;

        // 4. 線の点を消す順番 (線からのずれが小さい順。塊の境目とそれ以外で別々)
        var rank = new int[vertexCount];
        int rankChains(bool border)
        {
            var prev = new Dictionary<int, int>(); var next = new Dictionary<int, int>();
            var heap = new PriorityQueue<int, (float, int)>();
            float deviation(int v)
            {
                var a = positions[prev[v]]; var b = positions[next[v]]; var p = positions[v];
                var ab = b - a; var length = ab.LengthSquared();
                var s = length > 0 ? Math.Clamp(Vector3.Dot(p - a, ab) / length, 0, 1) : 0;
                return Vector3.Distance(p, a + ab * s);
            }
            var count = 0;
            foreach (var chain in chains)
            {
                if (chain.Border != border) continue;
                var vs = chain.Vertices;
                for (int i = 1; i < vs.Length - 1; i++) { prev[vs[i]] = vs[i - 1]; next[vs[i]] = vs[i + 1]; count++; }
            }
            foreach (var v in prev.Keys) heap.Enqueue(v, (deviation(v), v));
            var done = new HashSet<int>();
            var order = 0;
            while (heap.TryDequeue(out var v, out var priority))
            {
                if (done.Contains(v)) continue;
                var current = deviation(v);
                if (current > priority.Item1 + 1e-7f) { heap.Enqueue(v, (current, v)); continue; }   // 隣が消えてずれが変わった
                done.Add(v);
                rank[v] = order++;
                var a = prev[v]; var b = next[v];
                if (next.ContainsKey(a) && !done.Contains(a)) next[a] = b;
                if (prev.ContainsKey(b) && !done.Contains(b)) prev[b] = a;
            }
            return count;
        }
        var borderCount = rankChains(true);
        var otherCount = rankChains(false);
        var levelCount = 1 + settings.Lods.Length;
        var ratio = new double[levelCount];
        for (int k = 0; k < levelCount; k++) ratio[k] = k == 0 ? settings.Detail : ratio[k - 1] * settings.Lods[k - 1];
        var keepBorder = (int)Math.Round(borderCount * Math.Min(1.0, Math.Sqrt(ratio[levelCount - 1])));
        var keepOther = ratio.Select(r => (int)Math.Round(otherCount * Math.Min(1.0, Math.Sqrt(r)))).ToArray();
        bool survives(int v, int level)
        {
            if (corner[v] || chainOf[v] < 0 || level < 0) return true;
            return chains[chainOf[v]].Border ? rank[v] >= borderCount - keepBorder : rank[v] >= otherCount - keepOther[level];
        }
        int neighbour(int v, int level, int direction)
        {
            var vs = chains[chainOf[v]].Vertices;
            var i = chainPos[v] + direction;
            while (i > 0 && i < vs.Length - 1 && !survives(vs[i], level)) i += direction;
            return vs[i];
        }
        cancel.ThrowIfCancellationRequested();
        progress?.Invoke(0.15f, "Simplifying chunks");

        // 5. 塊ごとに LOD を作る
        var chunkTriangles = new List<int>[chunkCount];
        for (int c = 0; c < chunkCount; c++) chunkTriangles[c] = new List<int>();
        for (int t = 0; t < triangleCount; t++) chunkTriangles[triangleChunk[t]].Add(t);
        var results = new StageChunk?[chunkCount];
        var lod0 = new (int[] Triangles, int[] Wedges)[chunkCount];
        var forced = 0; var remaining = 0; var finished = 0;
        Parallel.For(0, chunkCount, new ParallelOptions { CancellationToken = cancel }, c =>
        {
            var list = chunkTriangles[c];
            if (list.Count == 0) { Interlocked.Increment(ref finished); return; }
            var triangles = new int[list.Count * 3]; var wedges = new int[list.Count * 3]; var materials = new int[list.Count];
            var cmin = new Vector3(float.MaxValue); var cmax = new Vector3(float.MinValue);
            for (int i = 0; i < list.Count; i++)
            {
                var t = list[i];
                for (int k = 0; k < 3; k++)
                {
                    var w = (int)indices[t * 3 + k];
                    wedges[i * 3 + k] = w; triangles[i * 3 + k] = weldOf[w];
                    cmin = Vector3.Min(cmin, positions[weldOf[w]]); cmax = Vector3.Max(cmax, positions[weldOf[w]]);
                }
                materials[i] = triangleMaterial[t];
            }
            var chunk = new StageChunk { X = c % settings.GridX, Z = c / settings.GridX, Center = (cmin + cmax) * 0.5f };
            chunk.Name = ChunkName(baseName, chunk.X, chunk.Z);
            for (int level = 0; level < levelCount; level++)
            {
                cancel.ThrowIfCancellationRequested();
                var step = level == 0 ? settings.Detail : settings.Lods[level - 1];
                {   // detail = 1 でも LOD0 は通す (塊の境目の点を粗い LOD と同じにする)
                    // 塊の中の番号にする
                    var local = new Dictionary<int, int>();
                    var globals = new List<int>();
                    var localTriangles = new int[triangles.Length];
                    for (int i = 0; i < triangles.Length; i++)
                    {
                        if (!local.TryGetValue(triangles[i], out var id)) { id = globals.Count; local[triangles[i]] = id; globals.Add(triangles[i]); }
                        localTriangles[i] = id;
                    }
                    var n = globals.Count;
                    var input = new SimplifierInput
                    {
                        Positions = globals.Select(g => positions[g]).ToArray(), Triangles = localTriangles, Wedges = wedges, Materials = materials,
                        Control = new byte[n], ChainA = new int[n], ChainB = new int[n],
                    };
                    for (int i = 0; i < n; i++)
                    {
                        var g = globals[i];
                        input.ChainA[i] = input.ChainB[i] = -1;
                        if (chainOf[g] < 0 && !corner[g]) continue;
                        if (survives(g, level)) { input.Control[i] = MeshSimplifier.Locked; continue; }
                        var a = neighbour(g, level - 1, -1); var b = neighbour(g, level - 1, 1);
                        if (!local.TryGetValue(a, out var la) || !local.TryGetValue(b, out var lb)) { input.Control[i] = MeshSimplifier.Locked; continue; }
                        input.Control[i] = MeshSimplifier.Chain; input.ChainA[i] = la; input.ChainB[i] = lb;
                    }
                    var output = MeshSimplifier.Run(input, (int)Math.Round(materials.Length * step));
                    Interlocked.Add(ref forced, output.ForcedCollapses);
                    Interlocked.Add(ref remaining, output.RemainingChain);
                    triangles = output.Triangles.Select(i => globals[i]).ToArray();
                    wedges = output.Wedges; materials = output.Materials;
                }
                if (level == 0) lod0[c] = (triangles, wedges);
                chunk.Levels.Add(buildMesh(source, weldOf, wedges, materials, chunk.Center));
            }
            results[c] = chunk;
            var done = Interlocked.Increment(ref finished);
            progress?.Invoke(0.15f + 0.7f * done / chunkCount, $"Simplifying chunks ({done}/{chunkCount})");
        });
        data.Chunks.AddRange(results.Where(c => c != null).Select(c => c!));
        data.ForcedCollapses = forced;
        data.RemainingChain = remaining;

        // 6. 当たり用 (LOD0 をつないで減らす。縁の形を残す)
        if (settings.Collision > 0)
        {
            progress?.Invoke(0.85f, "Collision");
            var local = new Dictionary<int, int>();
            var globals = new List<int>();
            var all = new List<int>();
            foreach (var (triangles, _) in lod0)
            {
                if (triangles == null) continue;
                foreach (var g in triangles)
                {
                    if (!local.TryGetValue(g, out var id)) { id = globals.Count; local[g] = id; globals.Add(g); }
                    all.Add(id);
                }
            }
            var allTriangles = all.ToArray();
            var input = new SimplifierInput
            {
                Positions = globals.Select(g => positions[g]).ToArray(), Triangles = allTriangles, Wedges = allTriangles, Materials = new int[allTriangles.Length / 3],
                BoundaryPlanes = true,
            };
            var output = MeshSimplifier.Run(input, Math.Max(1, (int)Math.Round(allTriangles.Length / 3 * settings.Collision)));
            data.Collision = buildCollisionMesh(input.Positions, output.Triangles, globals);
        }
        data.ProcessMilliseconds = watch.Elapsed.TotalMilliseconds;
        progress?.Invoke(1.0f, "Done");
        return data;
    }

    // 残った三角形 (ウェッジ = 元の頂点) → 形 (材質の順にまとめる。位置は center が原点)
    private static StageMesh buildMesh(FbxModelData source, int[] weldOf, int[] wedges, int[] materials, Vector3 center)
    {
        var order = Enumerable.Range(0, materials.Length).OrderBy(t => materials[t]).ThenBy(t => t).ToArray();
        var vertexOf = new Dictionary<int, int>();
        var used = new List<int>();
        var indices = new uint[order.Length * 3];
        var subs = new List<(int, int, int)>();
        for (int i = 0; i < order.Length; i++)
        {
            var t = order[i];
            if (subs.Count == 0 || subs[^1].Item1 != materials[t]) subs.Add((materials[t], i * 3, 0));
            subs[^1] = (subs[^1].Item1, subs[^1].Item2, subs[^1].Item3 + 3);
            for (int k = 0; k < 3; k++)
            {
                var w = wedges[t * 3 + k];
                if (!vertexOf.TryGetValue(w, out var v)) { v = used.Count; vertexOf[w] = v; used.Add(w); }
                indices[i * 3 + k] = (uint)v;
            }
        }
        var normals = source.Normals; var uvs = source.UVs; var colors = source.Colors;
        return new StageMesh
        {
            Positions = used.Select(w => source.Positions[w] - center).ToArray(),
            Normals = used.Select(w => w < normals.Count ? normals[w] : Vector3.UnitY).ToArray(),
            UVs = used.Select(w => w < uvs.Count ? uvs[w] : Vector2.Zero).ToArray(),
            Colors = used.Select(w => w < colors.Count ? colors[w] : Vector4.One).ToArray(),
            SourceVertices = used.Select(w => weldOf[w]).ToArray(),
            Indices = indices, SubMeshes = subs.ToArray(),
        };
    }

    // 当たり用 : 位置だけ (法線は面から。UV なし。マテリアル 0)
    private static StageMesh buildCollisionMesh(Vector3[] positions, int[] triangles, List<int> globals)
    {
        var vertexOf = new Dictionary<int, int>();
        var used = new List<int>();
        var indices = new uint[triangles.Length];
        for (int i = 0; i < triangles.Length; i++)
        {
            if (!vertexOf.TryGetValue(triangles[i], out var v)) { v = used.Count; vertexOf[triangles[i]] = v; used.Add(triangles[i]); }
            indices[i] = (uint)v;
        }
        var normals = new Vector3[used.Count];
        for (int t = 0; t < triangles.Length / 3; t++)
        {
            var a = positions[triangles[t * 3]]; var b = positions[triangles[t * 3 + 1]]; var c = positions[triangles[t * 3 + 2]];
            var n = Vector3.Cross(b - a, c - a);
            for (int k = 0; k < 3; k++) normals[indices[t * 3 + k]] += n;
        }
        for (int i = 0; i < normals.Length; i++) normals[i] = normals[i].LengthSquared() > 0 ? Vector3.Normalize(normals[i]) : Vector3.UnitY;
        return new StageMesh
        {
            Positions = used.Select(v => positions[v]).ToArray(), Normals = normals, UVs = new Vector2[used.Count],
            Colors = Enumerable.Repeat(Vector4.One, used.Count).ToArray(), SourceVertices = used.Select(v => globals[v]).ToArray(),
            Indices = indices, SubMeshes = new[] { (0, 0, indices.Length) },
        };
    }
}
