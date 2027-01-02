using System.Numerics;
using System.Text.Json;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// 読み込んだモデル (メッシュ + テクスチャ。C++ 側にある実体を指すハンドル)
//   MeshRenderer に入れて使う。同じ Model を何個置いても、頂点やテクスチャは共有される
// ==========================================================================
public readonly struct Model
{
    internal readonly uint Handle;
    public readonly int    SubMeshCount;
    public readonly string Path;

    internal Model(uint handle, int subMeshCount, string path)
    {
        Handle       = handle;
        SubMeshCount = subMeshCount;
        Path         = path;
    }

    public bool IsValid => Path != null && Handle != NativeMethods.InvalidHandle;
    public override string ToString() => $"Model({Path}, {SubMeshCount} sub meshes)";
}

// ==========================================================================
// アセットの読み込み (以前の Test_LoadModel に当たる)
//   同じパスは 1 回だけ読み込み、2 回目からは同じ Model / Sound を返す
// ==========================================================================
public sealed partial class AssetManager
{
    private readonly Dictionary<string, Model> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Sound> _sounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, CollisionMesh> _collisionMeshes = new();
    private readonly Dictionary<string, Material> _materials = new(StringComparer.OrdinalIgnoreCase);   // ED5
    private readonly Dictionary<string, Prefab>   _prefabs   = new(StringComparer.OrdinalIgnoreCase);   // ED8
    private readonly Dictionary<string, ShaderAsset> _shaders = new(StringComparer.OrdinalIgnoreCase);   // SH2
    private readonly Dictionary<string, uint>     _textures3D = new(StringComparer.OrdinalIgnoreCase);   // SH2 : builtin: の 3D テクスチャ
    private readonly Dictionary<string, Fbx.FbxAsset> _fbx = new(StringComparer.OrdinalIgnoreCase);   // AN1
    private readonly Dictionary<string, Skeleton> _skeletons = new(StringComparer.OrdinalIgnoreCase);    // AN3
    private readonly Dictionary<string, ModelSkin> _modelSkins = new(StringComparer.OrdinalIgnoreCase);  // AN4 : 曲げるモデル (部品) の骨
    private readonly Dictionary<string, AnimationClip> _clips = new(StringComparer.OrdinalIgnoreCase);   // AN3

    // Physics.dll を読み込めたか (Engine が設定する。無い時は LoadCollisionMesh が例外を出す)
    internal bool PhysicsLoaded { get; set; }

    // Audio.dll を読み込めたか (Engine が設定する。無い時は LoadSound が例外を出す)
    internal bool AudioLoaded { get; set; }

    internal AssetManager()
    {
    }

    // プロジェクトのアセットの一覧 (ED5。エディターが設定する)。あれば "Assets/..." のパスで読め、
    // 以前の見本のパス (../Model/...) も Assets の同じファイルに読み替える (シーンを保存し直すと新しいパスになる)
    public AssetDatabase? Database
    {
        get => _database;
        set
        {
            if (_database != null) _database.Renamed -= onRenamed;
            _database = value;
            AssetDatabase.Current = value;
            if (value != null) value.Renamed += onRenamed;
        }
    }
    private AssetDatabase? _database;

    // アセットの名前を変えた時 (ED10) : 読み込んだ物の覚え方を新しいパスに付け替える (同じ物をもう一度読まないように)
    //   Material / Prefab のパスも変える (保存する時に前のパスへ書かないように)。Model / Sound は struct なので、
    //   コンポーネントの中は前のパスのまま (AssetDatabase が前のパスを今のパスに読み替える)
    private void onRenamed(string oldPath, string newPath)
    {
        string? map(string key) =>
            key.Equals(oldPath, StringComparison.OrdinalIgnoreCase) ? newPath :
            key.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase) || key.StartsWith(oldPath + "#", StringComparison.Ordinal) ? newPath + key[oldPath.Length..] : null;   // AN3 : 部品 (xxx.mod.fbx#ノード) も
        void rekey<T>(Dictionary<string, T> cache, Action<T, string>? update = null)
        {
            foreach (var key in cache.Keys.ToList())
            {
                if (map(key) is not { } moved) continue;
                var value = cache[key];
                cache.Remove(key);
                cache[moved] = value;
                update?.Invoke(value, moved);
            }
        }
        rekey(_models);
        var movedSounds = new List<string>();
        rekey(_sounds, (sound, path) => movedSounds.Add(path));
        rekey(_soundStamps);
        // v4.3 : Stream の音は鳴らす時にファイルを開くので、新しいパスで読み直す (鳴っていた物は止まる)
        foreach (var path in movedSounds)
        {
            if (_sounds[path].Info.LoadType == SoundLoadType.Stream) reloadSound(path, true, out _);
        }
        rekey(_materials, (material, path) => material.Path = path);
        rekey(_prefabs, (prefab, path) => prefab.Path = path);
        rekey(_shaders, (shader, path) => shader.Path = path);   // SH2 (#line のファイル名は次のコンパイルから)
        rekey(_fbx, (fbx, path) => fbx.Path = path);   // AN1
        rekey(_skeletons, (skeleton, path) => skeleton.Path = path);   // AN3
        rekey(_modelSkins);   // AN4
        rekey(_clips, (clip, path) => clip.Path = path);
        rekey(_widgets, (widget, path) => widget.Path = path);   // v1.7
        rekey(_userData, (data, path) => data.Path = path);   // v2.0
        rekey(_vfxGraphs, (graph, path) => graph.Path = path);   // v5.5 VX5
    }

    // パス → (覚える名前, 読むファイル)
    private (string Key, string File) resolve(string path)
    {
        if (_database?.ToAssetPath(path) is { } assetPath) return (assetPath, _database.FullPath(assetPath));
        return (path, path);
    }

    // ---------------------------------------------------------------------
    // FBX (AN1) : xxx.mod.fbx / xxx.skl.fbx / xxx.anm.fbx。読めなくても FbxAsset は返す (Error に理由)
    // ---------------------------------------------------------------------

    public Fbx.FbxAsset LoadFbx(string path)
    {
        (path, var file) = resolve(path);
        if (_fbx.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load FBX: {path}", path);
        var asset = preparedFbx(path, file)?.Asset ?? Fbx.FbxAsset.Load(path, file);   // v8.5 : 別のスレッドで読んであれば、それを使う
        _fbx.Add(path, asset);
        return asset;
    }

    /// <summary>FBX のファイルが変わった時 : 読み直す (読んだ事が無ければ何もしない)。戻り値 = 読めたか</summary>
    public bool ReloadFbx(string path)
    {
        (path, var file) = resolve(path);
        if (!_fbx.TryGetValue(path, out var asset)) return false;
        asset.Reload(file);
        // AN2 : モデルとして置いてあれば、同じ番号のまま作り直す (置いた物も新しい形で描かれる)。読めなければ前の形のまま
        //   AN3 : 部品 (xxx.mod.fbx#ノード) も
        if (asset.IsValid && asset.Type == Fbx.FbxAssetType.Model)
        {
            foreach (var key in _models.Keys.Where(k => k.Equals(path, StringComparison.OrdinalIgnoreCase) || k.StartsWith(path + "#", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                try { _models[key] = createFbxModel(key, file, asset, _models[key].Handle); }
                catch (InvalidDataException ex) { Console.WriteLine($"[FBX] {key} : {ex.Message} (the previous model is kept)"); }
            }
        }
        // AN3 : スケルトン / アニメーションは中身を入れ替える (Animator が持っている物もそのまま新しくなる)
        if (asset.IsValid && asset.Scene != null && asset.Type == Fbx.FbxAssetType.Skeleton && _skeletons.TryGetValue(path, out var skeleton))
            skeleton.Set(Fbx.FbxAnimationImporter.ImportSkeleton(asset.Scene));
        if (asset.IsValid && asset.Scene != null && asset.Type == Fbx.FbxAssetType.Animation && _clips.TryGetValue(path, out var clip))
            clip.Set(Fbx.FbxAnimationImporter.ImportAnimation(asset.Scene));
        ReloadCount++;
        AssetReloaded?.Invoke(path);
        return asset.IsValid;
    }

    /// <summary>曲げるモデル (部品) の骨 (AN4。スキンが無ければ null)</summary>
    public ModelSkin? GetSkin(Model model) => model.IsValid && _modelSkins.TryGetValue(model.Path, out var skin) ? skin : null;

    // AN3 : スケルトン (xxx.skl.fbx)。読めない / 中身が足りない時は理由付きの例外
    public Skeleton LoadSkeleton(string path)
    {
        (path, var file) = resolve(path);
        if (_skeletons.TryGetValue(path, out var cached)) return cached;
        if (Fbx.FbxAsset.TypeOf(path) != Fbx.FbxAssetType.Skeleton) throw new InvalidDataException($"{path} : not a skeleton (name it xxx.skl.fbx)");
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load skeleton: {path}", path);
        var asset = LoadFbx(path);
        if (!asset.IsValid || asset.Scene == null) throw new InvalidDataException($"{path} : {asset.Error}");
        var skeleton = new Skeleton(path);
        skeleton.Set(Fbx.FbxAnimationImporter.ImportSkeleton(asset.Scene));
        _skeletons.Add(path, skeleton);
        return skeleton;
    }

    // AN3 : アニメーション (xxx.anm.fbx)
    public AnimationClip LoadAnimationClip(string path)
    {
        (path, var file) = resolve(path);
        if (_clips.TryGetValue(path, out var cached)) return cached;
        if (Fbx.FbxAsset.TypeOf(path) != Fbx.FbxAssetType.Animation) throw new InvalidDataException($"{path} : not an animation (name it xxx.anm.fbx)");
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load animation: {path}", path);
        var asset = LoadFbx(path);
        if (!asset.IsValid || asset.Scene == null) throw new InvalidDataException($"{path} : {asset.Error}");
        var data = preparedFbx(path, file) is { Animation: { } ready } prepared && prepared.Asset == asset ? ready : Fbx.FbxAnimationImporter.ImportAnimation(asset.Scene);   // v8.5
        foreach (var warning in data.Warnings) Console.WriteLine($"[FBX] {path} : warning : {warning}");
        var clip = new AnimationClip(path);
        clip.Set(data);
        _clips.Add(path, clip);
        return clip;
    }

    // AN2 : .mod.fbx → 頂点 / インデックス / マテリアル → C++ のモデル (replace が有効なら同じ番号で入れ替える)
    //   AN3 : path が xxx.mod.fbx#ノード なら、そのノードのメッシュだけをノードの空間で (部品)
    private unsafe Model createFbxModel(string path, string file, Fbx.FbxAsset asset, uint replace)
    {
        if (!asset.IsValid || asset.Scene == null) throw new InvalidDataException($"{path} : {asset.Error}");
        if (asset.Type != Fbx.FbxAssetType.Model) throw new InvalidDataException($"{path} : not a model (name it xxx.mod.fbx)");
        var embedded = _database != null ? Path.Combine(_database.ProjectRoot, "Library", "FbxTextures") : null;
        var hash = path.IndexOf('#');
        var node = hash >= 0 ? path[(hash + 1)..] : null;
        // v8.1 ST6 : ステージとして取り込んだ FBX の塊 / 当たり用 (キャッシュの形。FBX のノードではない)
        if (node != null && stageNodeFor(path, file, node) is { } stage)
            return createStageModel(path, file, asset, embedded, stage.Data, stage.Levels, replace);
        // v8.5 : 別のスレッドで形まで作ってあれば、それを使う (登録だけになる)
        var ready = replace == NativeMethods.InvalidHandle && preparedFbx(asset.Path, file) is { } prepared && prepared.Asset == asset
            ? prepared.Models.GetValueOrDefault(node ?? "") : null;
        var plan = ready?.Plan ?? ModelLods.MakePlan(asset.Scene, node);   // ST2 : #Rock → Rock_LOD0 を本体に / まるごとは _LOD1 以降を除く
        var data = ready?.Data ?? Fbx.FbxModelImporter.Import(asset.Scene, file, findTextureByName, embedded, plan.BaseNode, plan.BaseFilter);
        foreach (var warning in data.Warnings) Console.WriteLine($"[FBX] {path} : warning : {warning}");
        if (data.SubMeshes.Count == 0) throw new InvalidDataException(node != null ? $"{path} : no mesh in the node '{node}'" : $"{path} : no triangles");
        var handle = createUpload(ready?.Upload ?? BuildUpload(data, path, null, ClusterCacheFolder), path, replace, out var subMeshCount);
        if (handle == NativeMethods.InvalidHandle) throw new InvalidDataException($"{path} : the renderer could not create the model");
        if (node == null) asset.ModelData = data;   // Inspector に出すのはモデル全体の形
        _subMeshNames[path] = data.SubMeshes.Select(sub => data.Materials[sub.Material].Name).ToArray();   // v1.5 : マテリアルのアセットの名前
        // AN4 : スキン (部品の時だけ) → C++ に骨の番号と重み、こちらに骨の名前と休みの姿勢の逆行列
        if (data.HasSkin)
        {
            var skinVertices = new NativeMethods.SkinVertex[data.Positions.Count];
            for (int v = 0; v < skinVertices.Length; v++)
            {
                var (b0, b1, b2, b3) = data.SkinIndices[v];
                var w = data.SkinWeights[v];
                uint q(float x) => (uint)Math.Clamp(MathF.Round(x * 65535.0f), 0, 65535);
                skinVertices[v] = new NativeMethods.SkinVertex
                {
                    Bones01 = b0 | (uint)b1 << 16, Bones23 = b2 | (uint)b3 << 16,
                    Weights01 = q(w.X) | q(w.Y) << 16, Weights23 = q(w.Z) | q(w.W) << 16,
                };
            }
            bool ok;
            fixed (NativeMethods.SkinVertex* s = skinVertices)
                ok = NativeMethods.Renderer_SetModelSkin(handle, s, (uint)skinVertices.Length, (uint)data.SkinBones.Count + 1);
            if (!ok) Console.WriteLine($"[FBX] {path} : could not set the skin (drawn in the bind pose)");
            if (!_modelSkins.TryGetValue(path, out var skin)) _modelSkins[path] = skin = new ModelSkin();
            skin.BoneNames = data.SkinBones.ToList();
            skin.InverseBind = data.SkinInverseBind.ToList();
            skin.BoneRadius = data.SkinBoneRadius.ToList();
            skin.BindPositions = data.Positions.ToList();
            skin.BoneIndices = data.SkinIndices.ToList();
            skin.BoneWeights = data.SkinWeights.ToList();
            skin.Version++;
        }
        else _modelSkins.Remove(path);
        // ST2 : LOD (曲げる物には付けない)
        if (!data.HasSkin && plan.Levels.Count > 0) createFbxLods(path, file, asset.Scene, embedded, plan, data, handle, ready?.Lods);
        else if (data.HasSkin && plan.Levels.Count > 0) { Console.WriteLine($"[FBX] {path} : LOD is not used for skinned meshes"); removeLods(handle); }
        else removeLods(handle);
        return new Model(handle, (int)subMeshCount, path);
    }

    // FBX から読んだ形を C++ のモデルにする。order があれば、サブメッシュを baseNames (本体のマテリアルの名前) の並びにする
    //   (LOD の形 : 本体に無いマテリアルは描かない / LOD に無いマテリアルは空の場所)
    private uint uploadFbxData(Fbx.FbxModelData data, string name, uint replace, string[]? baseNames, out uint subMeshCount) =>
        createUpload(BuildUpload(data, name, baseNames, ClusterCacheFolder), name, replace, out subMeshCount);

    /// <summary>C++ に渡す形 (v8.5 : 作るのは別のスレッドでもよい。登録は createUpload)</summary>
    internal sealed record ModelUpload(Primitives.NativeVertex[] Vertices, uint[] Indices, NativeMethods.ModelSubMeshDesc[] SubMeshes, string?[] Textures, NativeMethods.MeshClusterDesc[] Clusters);

    internal static ModelUpload BuildUpload(Fbx.FbxModelData data, string name, string[]? baseNames, string? clusterFolder)
    {
        var vertices = new Primitives.NativeVertex[data.Positions.Count];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = new Primitives.NativeVertex { Position = data.Positions[i], Normal = data.Normals[i], Color = data.Colors[i], UV = data.UVs[i] };
        var indices = data.Indices.ToArray();
        var order = new List<Fbx.FbxSubMeshData?>();
        if (baseNames == null) order.AddRange(data.SubMeshes);
        else
        {
            foreach (var baseName in baseNames)
                order.Add(data.SubMeshes.FirstOrDefault(sub => data.Materials[sub.Material].Name == baseName));
            foreach (var sub in data.SubMeshes.Where(sub => !baseNames.Contains(data.Materials[sub.Material].Name)))
                Console.WriteLine($"[FBX] {name} : the material '{data.Materials[sub.Material].Name}' is not in LOD0 (not drawn)");
        }
        var subMeshes = new NativeMethods.ModelSubMeshDesc[order.Count];
        var textures = new string?[order.Count];
        for (int s = 0; s < subMeshes.Length; s++)
        {
            if (order[s] is not { } sub) { subMeshes[s] = new NativeMethods.ModelSubMeshDesc { Flags = 4u, Color = Vector4.One }; continue; }   // 空でも場所を残す
            var material = data.Materials[sub.Material];
            subMeshes[s] = new NativeMethods.ModelSubMeshDesc
            {
                FirstIndex = (uint)sub.FirstIndex, IndexCount = (uint)sub.IndexCount, Color = material.Color,
                Metallic = material.Metallic, Roughness = material.Roughness, Flags = material.Transparent ? 1u : 0u,
            };
            textures[s] = material.TexturePath;
        }
        // v7.8 ST5 : 大きな形 (曲げない物) は三角形を塊 (クラスター) に分けて並べ替える (GPU で塊ごとにカリングする)
        var clusters = Array.Empty<NativeMethods.MeshClusterDesc>();
        if (!data.HasSkin && indices.Length / 3 >= MeshClusters.MinModelTriangles)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var positions = System.Runtime.InteropServices.MemoryMarshal.Cast<Vector3, float>(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Positions));
            var ranges = order.Select(sub => sub is { } x ? ((int First, int Count)?)(x.FirstIndex, x.IndexCount) : null).ToList();
            clusters = MeshClusters.BuildModel(positions, indices, ranges, clusterFolder);
            if (watch.Elapsed.TotalMilliseconds > 200) Console.WriteLine($"[FBX] {name} : {clusters.Length} clusters in {watch.Elapsed.TotalMilliseconds:F0} ms");
        }
        return new ModelUpload(vertices, indices, subMeshes, textures, clusters);
    }

    private unsafe uint createUpload(ModelUpload upload, string name, uint replace, out uint subMeshCount)
    {
        var (vertices, indices, subMeshes, textures, clusters) = upload;
        uint handle;
        fixed (Primitives.NativeVertex* v = vertices)
        fixed (uint* i = indices)
        fixed (NativeMethods.ModelSubMeshDesc* s = subMeshes)
            handle = NativeMethods.Renderer_CreateModel(v, (uint)vertices.Length, i, (uint)indices.Length, s, (uint)subMeshes.Length, textures, name, replace, out subMeshCount);
        if (handle != NativeMethods.InvalidHandle && clusters.Length > 0)
        {
            fixed (NativeMethods.MeshClusterDesc* c = clusters)
                if (!NativeMethods.Renderer_SetModelClusters(handle, c, (uint)clusters.Length)) Console.WriteLine($"[FBX] {name} : the renderer did not accept the clusters (drawn without them)");
        }
        return handle;
    }

    // v7.8 ST5 : 塊 (クラスター) の結果を置く所 (プロジェクトが無ければ毎回作る)
    internal string? ClusterCacheFolder => _database != null ? Path.Combine(_database.ProjectRoot, "Library", "Clusters") : null;

    // ---------------------------------------------------------------------
    // ST2 (v7.6) : メッシュの LOD
    // ---------------------------------------------------------------------

    private readonly Dictionary<uint, ModelLodInfo> _lods = new();

    /// <summary>LOD のあるモデルの数 (0 なら LodSystem は何もしない)</summary>
    public int LodModelCount => _lods.Count;

    /// <summary>モデルの LOD (無ければ null)</summary>
    public ModelLodInfo? GetLods(Model model) => model.IsValid && _lods.TryGetValue(model.Handle, out var info) ? info : null;
    internal ModelLodInfo? GetLods(uint handle) => _lods.TryGetValue(handle, out var info) ? info : null;

    /// <summary>モデルの形の数 (本体 + LOD。LOD が無ければ 1)</summary>
    public int GetLodCount(Model model) => 1 + (GetLods(model)?.Levels.Length ?? 0);

    /// <summary>LOD が変わった回数 (読み直し / 設定の変更。LodSystem が選び直す)</summary>
    internal int LodVersion { get; private set; }

    private void createFbxLods(string path, string file, Fbx.FbxScene scene, string? embedded, ModelLods.Plan plan, Fbx.FbxModelData baseData, uint handle,
                               List<(Fbx.FbxModelData Data, ModelUpload? Upload)>? ready = null)
    {
        var datas = new List<Fbx.FbxModelData>();
        for (int k = 0; k < plan.Levels.Count; k++)
        {
            var (lodNode, filter) = plan.Levels[k];
            var data = ready?[k].Data ?? Fbx.FbxModelImporter.Import(scene, file, findTextureByName, embedded, lodNode, filter);
            if (data.SubMeshes.Count == 0) { Console.WriteLine($"[FBX] {path} : LOD{k + 1} has no triangles (LOD{k + 1} and later are not used)"); break; }
            datas.Add(data);
        }
        setLods(path, file, datas, baseData, handle, ready?.Select(r => r.Upload).ToList());
    }

    // LOD1 以降の形 (datas) を C++ のモデルにして本体 (handle) に付ける (v8.1 ST6 : ステージの塊も使う)
    private unsafe void setLods(string path, string file, List<Fbx.FbxModelData> datas, Fbx.FbxModelData baseData, uint handle, List<ModelUpload?>? ready = null)
    {
        var old = _lods.TryGetValue(handle, out var previous) ? previous.Levels : Array.Empty<Model>();
        var baseNames = baseData.SubMeshes.Select(sub => baseData.Materials[sub.Material].Name).ToArray();
        var levels = new List<Model>();
        var triangles = new List<int> { baseData.TriangleCount };
        for (int k = 0; k < datas.Count; k++)
        {
            var data = datas[k];
            var name = $"{path}|LOD{k + 1}";
            var replace = k < old.Length ? old[k].Handle : NativeMethods.InvalidHandle;
            var lod = createUpload(ready?[k] ?? BuildUpload(data, name, baseNames, ClusterCacheFolder), name, replace, out var count);
            if (lod == NativeMethods.InvalidHandle) { Console.WriteLine($"[FBX] {name} : the renderer could not create the LOD"); break; }
            levels.Add(new Model(lod, (int)count, name));
            triangles.Add(data.TriangleCount);
        }
        // 前より減った LOD を返す
        for (int k = levels.Count; k < old.Length; k++) NativeMethods.Renderer_UnloadModel(old[k].Handle);
        if (levels.Count == 0) { removeLods(handle); return; }
        var lods = levels.Select(m => m.Handle).ToArray();
        fixed (uint* p = lods) NativeMethods.Renderer_SetModelLods(handle, p, (uint)lods.Length);
        var heights = ModelLods.ReadMeta(file + ".meta");
        var info = new ModelLodInfo
        {
            Levels = levels.ToArray(),
            ScreenHeights = Enumerable.Range(0, levels.Count).Select(k => heights != null && k < heights.Length ? heights[k] : ModelLods.DefaultScreenHeight(k + 1)).ToArray(),
            Center = (baseData.BoundsMin + baseData.BoundsMax) * 0.5f,
            Radius = (baseData.BoundsMax - baseData.BoundsMin).Length() * 0.5f,
            Extents = (baseData.BoundsMax - baseData.BoundsMin) * 0.5f,
            Triangles = triangles.ToArray(),
            ShadowLod = ModelLods.ReadShadowLodMeta(file + ".meta"),   // v7.7 ST3
        };
        NativeMethods.Renderer_SetModelShadowLod(handle, info.ShadowLod ? 1u : 0u);
        _lods[handle] = info;
        LodVersion++;
    }

    private unsafe void removeLods(uint handle)
    {
        if (!_lods.Remove(handle, out var info)) return;
        NativeMethods.Renderer_SetModelLods(handle, null, 0);
        foreach (var level in info.Levels) NativeMethods.Renderer_UnloadModel(level.Handle);
        LodVersion++;
    }

    /// <summary>FBX のモデルの LOD の切り替えの値 (.meta の "lod"。無い所は既定)。count = 欲しい数</summary>
    public float[] GetLodScreenHeights(string fbxPath, int count)
    {
        var heights = ModelLods.ReadMeta(resolve(fbxPath.Split('#')[0]).File + ".meta");
        return Enumerable.Range(0, Math.Max(count, 0)).Select(k => heights != null && k < heights.Length ? heights[k] : ModelLods.DefaultScreenHeight(k + 1)).ToArray();
    }

    /// <summary>
    /// FBX のモデルの LOD の切り替えの値 (screenHeights[k] より小さいと LOD k+1) を .meta の "lod" に書き、読み込んだ物にも入れる
    /// (同じ FBX の部品は同じ設定。既定と同じなら "lod" を消す)。戻り値 = 書けたか
    /// </summary>
    public bool SetLodScreenHeights(string fbxPath, float[] screenHeights)
    {
        var basePath = resolve(fbxPath.Split('#')[0]).Key;
        var file = resolve(basePath).File;
        var values = screenHeights.Select(v => Math.Clamp(v, 0.0f, 1.0f)).ToArray();
        var defaults = Enumerable.Range(0, values.Length).All(k => values[k] == ModelLods.DefaultScreenHeight(k + 1));
        if (!ModelLods.WriteMeta(file + ".meta", defaults ? null : values, ModelLods.ReadShadowLodMeta(file + ".meta"))) return false;
        NoteOwnWrite(file + ".meta");
        foreach (var (key, other) in _models)
        {
            if (!key.Split('#')[0].Equals(basePath, StringComparison.OrdinalIgnoreCase) || GetLods(other) is not { } o) continue;
            for (int k = 0; k < o.ScreenHeights.Length; k++) o.ScreenHeights[k] = k < values.Length ? values[k] : ModelLods.DefaultScreenHeight(k + 1);
        }
        LodVersion++;
        return true;
    }

    /// <summary>v7.7 ST3 : FBX のモデルの影を粗い LOD で描いてよいか (.meta の "lod" の "shadowLod"。無ければ true)</summary>
    public bool GetShadowLod(string fbxPath) => ModelLods.ReadShadowLodMeta(resolve(fbxPath.Split('#')[0]).File + ".meta");

    /// <summary>
    /// v7.7 ST3 : FBX のモデルの影を粗い LOD で描いてよいかを .meta に書き、読み込んだ物 (同じ FBX の部品全部) にも入れる。
    /// 地形のように自分に影を落とす大きな物は false にする。戻り値 = 書けたか
    /// </summary>
    public unsafe bool SetShadowLod(string fbxPath, bool enabled)
    {
        var basePath = resolve(fbxPath.Split('#')[0]).Key;
        var file = resolve(basePath).File;
        var heights = ModelLods.ReadMeta(file + ".meta");
        if (!ModelLods.WriteMeta(file + ".meta", heights, enabled)) return false;
        NoteOwnWrite(file + ".meta");
        foreach (var (key, other) in _models)
        {
            if (!key.Split('#')[0].Equals(basePath, StringComparison.OrdinalIgnoreCase) || GetLods(other) is not { } o) continue;
            o.ShadowLod = enabled;
            NativeMethods.Renderer_SetModelShadowLod(other.Handle, enabled ? 1u : 0u);
        }
        LodVersion++;
        return true;
    }

    // FBX に書いてあるテクスチャの名前で Assets の中を探す (FBX の隣に無い時)
    private string? findTextureByName(string name)
    {
        if (_database == null || string.IsNullOrEmpty(name)) return null;
        var entry = _database.Entries.FirstOrDefault(e => e.Kind == AssetKind.Texture && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                 ?? _database.Entries.FirstOrDefault(e => e.Kind == AssetKind.Texture && Path.GetFileNameWithoutExtension(e.Name).Equals(Path.GetFileNameWithoutExtension(name), StringComparison.OrdinalIgnoreCase));
        return entry != null ? _database.FullPath(entry.Path) : null;
    }

    /// <summary>
    /// モデルの形 (位置 xyz の並びと三角形のインデックス) を写す (エディターのクリックで選ぶ時の当たり。ED4)
    /// 毎回 C++ から写すので、使う側で覚えておくこと。形が無ければ false
    /// </summary>
    public unsafe bool GetModelGeometry(Model model, out float[] positions, out uint[] indices)
    {
        positions = Array.Empty<float>();
        indices   = Array.Empty<uint>();
        if (!model.IsValid || !NativeMethods.Renderer_GetModelGeometry(model.Handle, null, 0, null, 0, out var vertexCount, out var indexCount) || indexCount < 3) return false;
        positions = new float[vertexCount * 3];
        indices   = new uint[indexCount];
        fixed (float* p = positions)
        fixed (uint* i = indices)
        {
            NativeMethods.Renderer_GetModelGeometry(model.Handle, p, vertexCount, i, indexCount, out _, out _);
        }
        return true;
    }

    /// <summary>
    /// モデルの形から衝突判定のメッシュを作る (地面や岩を形どおりに当てる。動かない物だけ)
    /// 同じモデルは 1 回だけ作る。三角形が多いモデル (キャラクターなど) は重いので、カプセルなどを使うこと
    /// </summary>
    public unsafe CollisionMesh LoadCollisionMesh(Model model)
    {
        if (_collisionMeshes.TryGetValue(model.Handle, out var cached)) return cached;
        if (!PhysicsLoaded) throw new InvalidOperationException("Physics.dll is not loaded. Build the Physics project (x64) first.");

        if (!NativeMethods.Renderer_GetModelGeometry(model.Handle, null, 0, null, 0, out var vertexCount, out var indexCount) || indexCount < 3)
        {
            throw new InvalidOperationException($"The model has no geometry: {model.Path}");
        }
        var positions = new float[vertexCount * 3];
        var indices   = new uint[indexCount];
        uint mesh;
        fixed (float* p = positions)
        fixed (uint* i = indices)
        {
            NativeMethods.Renderer_GetModelGeometry(model.Handle, p, vertexCount, i, indexCount, out _, out _);
            mesh = PhysicsNativeMethods.Physics_CreateMesh(p, vertexCount, i, indexCount);
        }
        if (mesh == PhysicsNativeMethods.InvalidHandle) throw new InvalidOperationException($"Failed to create a collision mesh: {model.Path}");

        var result = new CollisionMesh(mesh, (int)vertexCount, (int)(indexCount / 3), model.Path, positions, indices);   // v2.2 : 形も持つ (CollisionMap)
        _collisionMeshes.Add(model.Handle, result);
        return result;
    }

    // =====================================================================
    // ED5 : マテリアル / 読み直し / 解放
    // =====================================================================

    // アセットを読み直した時 (アセットのパス)。エディターがクリックの当たりの形などを捨てるのに使う
    public event Action<string>? AssetReloaded;
    public int ReloadCount { get; private set; }

    public IEnumerable<Model>    LoadedModels    => _models.Values;
    public IEnumerable<Material> LoadedMaterials => _materials.Values;

    /// <summary>マテリアルのアセット (.material.json) を読み込む。同じパスは同じ Material を返す</summary>
    public Material LoadMaterial(string path)
    {
        (path, var file) = resolve(path);
        if (_materials.TryGetValue(path, out var cached)) return cached;
        var material = new Material(path, this);
        try
        {
            material.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            material.Dispose();
            throw new FileNotFoundException($"Failed to load material: {path} ({ex.Message})", path, ex);
        }
        material.Apply();
        _materials.Add(path, material);
        return material;
    }

    /// <summary>プレハブ (.prefab.json) を読み込む (ED8)。同じパスは同じ Prefab を返す</summary>
    public Prefab LoadPrefab(string path)
    {
        (path, var file) = resolve(path);
        if (_prefabs.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load prefab: {path}", path);
        var prefab = new Prefab(path, _database?.Find(path)?.Guid ?? Guid.Empty, File.ReadAllText(file, System.Text.Encoding.UTF8), this);
        _prefabs.Add(path, prefab);
        return prefab;
    }

    /// <summary>Id からプレハブを探して読む (無ければ null)</summary>
    public Prefab? LoadPrefab(Guid assetId) =>
        _database?.Find(assetId) is { Kind: AssetKind.Prefab } entry ? LoadPrefab(entry.Path) : null;

    /// <summary>プレハブのファイルが (外で) 変わった時 : 読み直す (置いた物を作り直すのはエディター)</summary>
    public Prefab? ReloadPrefab(string path)
    {
        (path, var file) = resolve(path);
        if (!_prefabs.TryGetValue(path, out var prefab)) return null;
        prefab.SetJson(File.ReadAllText(file, System.Text.Encoding.UTF8));
        ReloadCount++;
        AssetReloaded?.Invoke(path);
        return prefab;
    }

    // =====================================================================
    // v1.5 : 1 Mesh / 1 Material (モデルを読み込んだ時に、サブメッシュごとのマテリアルのアセットを作る)
    // =====================================================================

    private readonly Dictionary<string, string[]> _subMeshNames = new(StringComparer.OrdinalIgnoreCase);   // FBX のサブメッシュのマテリアルの名前

    /// <summary>読み込んだモデルのサブメッシュ s のマテリアル (ファイルに書いてあった色 / テクスチャなど)</summary>
    public readonly record struct ModelMaterial(string Name, Vector4 Color, float Metallic, float Roughness, bool Transparent, bool DoubleSided, string? Texture);

    /// <summary>モデルのサブメッシュごとのマテリアル (読み込んだ時の値)。テクスチャはアセットのパス (Assets の外ならフルパス)</summary>
    public unsafe IReadOnlyList<ModelMaterial> GetModelMaterials(Model model)
    {
        var result = new List<ModelMaterial>();
        if (!model.IsValid) return result;
        _subMeshNames.TryGetValue(model.Path ?? "", out var names);
        var texture = stackalloc char[1024];
        var name    = stackalloc char[256];
        for (int s = 0; s < model.SubMeshCount; s++)
        {
            if (!NativeMethods.Renderer_GetModelMaterialInfo(model.Handle, (uint)s, out var info, texture, 1024, name, 256)) break;
            var texturePath = new string(texture);
            var materialName = names != null && s < names.Length && !string.IsNullOrWhiteSpace(names[s]) ? names[s] : new string(name);
            result.Add(new ModelMaterial(materialName, info.Color, info.Metallic, info.Roughness, (info.Flags & 1) != 0, (info.Flags & 2) != 0,
                                         texturePath.Length == 0 ? null : _database?.ToAssetPath(texturePath) ?? texturePath));
        }
        return result;
    }

    /// <summary>モデルのマテリアルのアセットのフォルダ ("Assets/Models/Robot.obj" → "Assets/Models/Robot_Materials")</summary>
    public static string ModelMaterialFolder(string modelPath)
    {
        var hash = modelPath.IndexOf('#');
        if (hash >= 0) modelPath = modelPath[..hash];
        var slash = modelPath.LastIndexOf('/');
        var folder = slash >= 0 ? modelPath[..slash] : "Assets";
        var stem = AssetDatabase.SplitName(slash >= 0 ? modelPath[(slash + 1)..] : modelPath, false).Stem;
        return $"{folder}/{stem}_Materials";
    }

    /// <summary>
    /// v1.5 : モデルのサブメッシュごとのマテリアルのアセットを作る (Unity のモデルの Materials の取り出しと同じ)
    ///   &lt;モデルのフォルダ&gt;/&lt;モデル名&gt;_Materials/&lt;マテリアル名&gt;.material.json に、読み込んだ色 / テクスチャ / 金属 / 粗さ / 半透明 / 両面を書く
    ///   もうあるファイルは書き換えない (エディターで変えた値を残す)。同じ名前の材質は 1 つのアセットを使う
    ///   戻り値 = サブメッシュごとの Material (MeshRenderer.Materials に入れる)。アセットのデータベースが無い / プリミティブなら空
    /// </summary>
    public Material?[] CreateModelMaterialAssets(Model model)
    {
        if (_database == null || !model.IsValid || string.IsNullOrEmpty(model.Path) || Primitives.IsPrimitive(model.Path) ||
            !model.Path.StartsWith(AssetDatabase.AssetsFolder + "/", StringComparison.OrdinalIgnoreCase)) return [];
        var sources = GetModelMaterials(model);
        if (sources.Count == 0) return [];
        var folder = ModelMaterialFolder(model.Path);
        var paths = new string[sources.Count];
        var wrote = false;
        for (int s = 0; s < sources.Count; s++)
        {
            var source = sources[s];
            var name = safeFileName(source.Name);
            if (name.Length == 0) name = $"Material {s}";
            paths[s] = $"{folder}/{name}.material.json";
            var file = _database.FullPath(paths[s]);
            if (File.Exists(file)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // Assets の外のテクスチャ (FBX に埋め込まれていて Library に出した物など) は、マテリアルの隣に写して使う
            // (Library は書き出したゲームに入らないので、そのままだとゲームでテクスチャが無くなる)
            var texture = source.Texture;
            if (texture != null && !texture.StartsWith(AssetDatabase.AssetsFolder + "/", StringComparison.OrdinalIgnoreCase))
            {
                var from = Path.IsPathRooted(texture) ? texture : _database.FullPath(texture);
                if (File.Exists(from))
                {
                    var copied = $"{folder}/{Path.GetFileName(from)}";
                    if (!File.Exists(_database.FullPath(copied))) { NoteOwnWrite(_database.FullPath(copied)); File.Copy(from, _database.FullPath(copied)); }
                    texture = copied;
                }
            }
            using var material = new Material(paths[s], null)
            {
                Color = source.Color, Texture = texture, Metallic = source.Metallic, Roughness = source.Roughness,
                Transparent = source.Transparent, DoubleSided = source.DoubleSided,
            };
            NoteOwnWrite(file);
            File.WriteAllText(file, material.ToJson(), new System.Text.UTF8Encoding(false));
            wrote = true;
        }
        if (wrote)
        {
            _database.Refresh();
            Console.WriteLine($"[Assets] Created materials for {model.Path} in {folder}");
        }
        var result = new Material?[paths.Length];
        for (int s = 0; s < paths.Length; s++)
        {
            try { result[s] = LoadMaterial(paths[s]); }
            catch (FileNotFoundException ex) { Console.WriteLine($"[Assets] {ex.Message}"); }
        }
        return result;
    }

    private static string safeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => invalid.Contains(c) || c == '#' ? '_' : c).ToArray();
        return new string(chars).Trim().TrimEnd('.');
    }

    /// <summary>新しいマテリアルのファイルを作る (folder はアセットのパス)。戻り値 = 読み込んだ Material</summary>
    public Material CreateMaterialAsset(string folder, string name = "New Material")
    {
        if (_database == null) throw new InvalidOperationException("No asset database.");
        var path = $"{folder}/{name}.material.json";
        for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{folder}/{name} {i}.material.json";
        var material = new Material(path, this);
        NoteOwnWrite(_database.FullPath(path));
        File.WriteAllText(_database.FullPath(path), material.ToJson(), new System.Text.UTF8Encoding(false));
        material.Dispose();   // 書くためだけに作った物 (読み込みは LoadMaterial で)
        _database.Refresh();
        return LoadMaterial(path);
    }

    /// <summary>モデルのファイルが変わった時 : 同じ番号のまま読み直す (置いてある物も新しい形で描かれる)。読めなければ前のまま</summary>
    public bool ReloadModel(string path)
    {
        (path, _) = resolve(path);
        if (!_models.TryGetValue(path, out var model)) return false;
        if (!NativeMethods.Renderer_ReloadModel(model.Handle, out var subMeshCount)) return false;
        _models[path] = new Model(model.Handle, (int)subMeshCount, path);
        ReloadCount++;
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>テクスチャのファイルが変わった時 : 使っているモデルとマテリアルを読み直す。戻り値 = 読み直した数</summary>
    public int ReloadTexture(string path)
    {
        (path, var file) = resolve(path);
        var count = (int)NativeMethods.Renderer_ReloadModelsUsingTexture(Path.GetFullPath(file));
        // AN2 : FBX のモデルは C++ がファイルから読み直せないので、テクスチャを使っている物を作り直す
        var full = Path.GetFullPath(file);
        SharedTexture.Forget(full);   // v8.4 : 次に読むマテリアルは、共有している古い絵ではなくファイルから読む
        foreach (var (fbxPath, fbx) in _fbx.ToList())
        {
            if (fbx.ModelData == null || !fbx.ModelData.Materials.Any(m => m.TexturePath != null && string.Equals(Path.GetFullPath(m.TexturePath), full, StringComparison.OrdinalIgnoreCase))) continue;
            if (ReloadFbx(fbxPath)) count++;
        }
        foreach (var material in _materials.Values)
        {
            if (material.Texture == null || !string.Equals(resolve(material.Texture).Key, path, StringComparison.OrdinalIgnoreCase)) continue;
            material.ReloadTexture();
            count++;
        }
        count += reloadSpriteImage(path);   // v2.4 : スプライト (SpriteRenderer / アニメーションのコマ / UI の画像)
        if (count > 0) { ReloadCount++; AssetReloaded?.Invoke(path); }
        return count;
    }

    /// <summary>マテリアルのファイルが (外で) 変わった時 : 値を読み直して送る</summary>
    public bool ReloadMaterial(string path)
    {
        (path, var file) = resolve(path);
        if (!_materials.TryGetValue(path, out var material)) return false;
        material.FromJson(File.ReadAllText(file, System.Text.Encoding.UTF8));
        material.Apply();
        ReloadCount++;
        AssetReloaded?.Invoke(path);
        return true;
    }

    /// <summary>
    /// どの MeshRenderer も使っていないモデル / マテリアルを解放する (GPU の頂点 / テクスチャ / マテリアルを返す)
    /// 次に LoadModel / LoadMaterial した時はファイルから読み直す。戻り値 = (モデルの数, マテリアルの数)
    /// </summary>
    public (int Models, int Materials) UnloadUnused(World world)
    {
        var usedModels = new HashSet<uint>();
        var usedMaterials = new HashSet<Material>();
        foreach (ref var renderer in world.GetPool<MeshRenderer>().Components)
        {
            if (renderer.Model.IsValid) usedModels.Add(renderer.Model.Handle);
            if (renderer.Material != null) usedMaterials.Add(renderer.Material);
            if (renderer.Materials != null) foreach (var m in renderer.Materials) if (m != null) usedMaterials.Add(m);   // v1.5 : サブメッシュごと
        }
        var models = 0;
        foreach (var (path, model) in _models.ToList())
        {
            if (usedModels.Contains(model.Handle) || !NativeMethods.Renderer_UnloadModel(model.Handle)) continue;
            _models.Remove(path);
            removeLods(model.Handle);   // ST2 : LOD の形も返す
            models++;
        }
        var materials = 0;
        foreach (var (path, material) in _materials.ToList())
        {
            if (usedMaterials.Contains(material)) continue;
            material.Dispose();
            _materials.Remove(path);
            materials++;
        }
        return (models, materials);
    }

    // 自分で書いたファイル (エディターの見張りが「外で変わった」と思って読み直さないように)
    private readonly Dictionary<string, DateTime> _ownWrites = new(StringComparer.OrdinalIgnoreCase);
    public void NoteOwnWrite(string file) => _ownWrites[Path.GetFullPath(file)] = DateTime.UtcNow;
    public bool IsOwnWrite(string file) =>
        _ownWrites.TryGetValue(Path.GetFullPath(file), out var time) && (DateTime.UtcNow - time).TotalSeconds < 2.0;

    /// <summary>
    /// モデル (今は OBJ) を読み込む。パスは実行ファイルのフォルダからの相対パスか絶対パス
    /// GPU への転送は次のフレームの描画の前にまとめて行われる (ここでは待たない)
    /// </summary>
    public Model LoadModel(string path)
    {
        // プリミティブ (SH1) : "builtin:Cube" など。ファイルを読まずにコードで作る
        if (Primitives.IsPrimitive(path)) return loadPrimitive(path);
        // AN3 : 部品 (xxx.mod.fbx#ノード)。# の前をアセットのパスとして探す
        var fragment = "";
        var hashIndex = path.IndexOf('#');
        if (hashIndex >= 0) { fragment = path[hashIndex..]; path = path[..hashIndex]; }
        (path, var file) = resolve(path);
        var key = path + fragment;
        if (_models.TryGetValue(key, out var cached)) return cached;
        // AN2 : FBX のモデル (C# で読んで形を渡す)。読めない / 中身が足りない時は理由付きの例外
        if (Fbx.FbxAsset.TypeOf(path) == Fbx.FbxAssetType.Model)
        {
            if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load model: {path}", path);
            var fbxModel = createFbxModel(key, file, LoadFbx(path), NativeMethods.InvalidHandle);
            _models.Add(key, fbxModel);
            return fbxModel;
        }
        if (fragment.Length > 0) throw new FileNotFoundException($"Failed to load model: {key} (# is only for FBX models)", key);

        // v1.17 (S4) : 別のスレッドで読み込み中なら、それが終わるのを待って使う (2 回読まない)
        if (_modelJobs.TryGetValue(path, out var job))
        {
            finishModelJob(path, job, wait: true);
            if (_models.TryGetValue(path, out var preloaded)) return preloaded;
            throw new FileNotFoundException($"Failed to load model: {path}", path);
        }

        var handle = NativeMethods.Renderer_LoadModel(file, out var subMeshCount);
        if (handle == NativeMethods.InvalidHandle)
        {
            throw new FileNotFoundException($"Failed to load model: {path}", path);
        }

        var model = new Model(handle, (int)subMeshCount, path);
        _models.Add(path, model);
        return model;
    }

    // ---------------------------------------------------------------------
    // v1.17 (S4) : モデルを別のスレッドで読む (非同期のシーンの読み込みが使う)
    //   BeginLoadModel   : C++ のワーカーで、ファイルの解析とテクスチャのデコードを始める (.obj / .pmx だけ。FBX は C# で読む)
    //   FinishModelLoads : 終わった物を GPU に登録して LoadModel の覚えに入れる (メインスレッド。毎フレーム SceneManager が呼ぶ)
    //   LoadModel        : 読み込み中の物を頼まれたら、終わるのを待って使う
    //   以前は LoadModel が全部をメインスレッドで行い、大きなモデル (PMX の解析 300 ms 以上) の間フレームが止まった
    // ---------------------------------------------------------------------

    private readonly Dictionary<string, uint> _modelJobs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>別のスレッドで読み込み中のモデルの数</summary>
    public int PendingModelLoads => _modelJobs.Count;

    /// <summary>
    /// モデルを別のスレッドで読み始める。戻り値 = 読み込み中か
    /// (もう読んである / 別のスレッドで読めない種類 (プリミティブ / FBX) / ファイルが無い 時は false。その時は LoadModel が今まで通り読む)
    /// </summary>
    public bool BeginLoadModel(string path)
    {
        if (Primitives.IsPrimitive(path) || path.Contains('#')) return false;
        (path, var file) = resolve(path);
        if (_models.ContainsKey(path)) return false;
        if (_modelJobs.ContainsKey(path)) return true;
        var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".obj" or ".pmx") || !File.Exists(file)) return false;
        var job = NativeMethods.Renderer_BeginLoadModel(file);
        if (job == 0) return false;
        _modelJobs[path] = job;
        return true;
    }

    /// <summary>このモデルを別のスレッドで読み込み中か</summary>
    public bool IsModelLoading(string path)
    {
        if (_modelJobs.Count == 0) return false;
        (path, _) = resolve(path);
        return _modelJobs.ContainsKey(path);
    }

    /// <summary>
    /// 別のスレッドで読み終わったモデルを GPU に登録する (メインスレッド)。budgetMs を使い切ったら次に回す (少なくとも 1 つは登録する)
    /// 戻り値 = まだ読み込み中の数
    /// </summary>
    public int FinishModelLoads(double budgetMs = double.MaxValue)
    {
        if (_modelJobs.Count == 0) return 0;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        foreach (var (path, job) in _modelJobs.ToArray())
        {
            if (finishModelJob(path, job, wait: false) && System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= budgetMs) break;
        }
        return _modelJobs.Count;
    }

    // 戻り値 = 終わったか (できた / 失敗)
    private bool finishModelJob(string path, uint job, bool wait)
    {
        var state = NativeMethods.Renderer_FinishLoadModel(job, wait ? 1 : 0, out var handle, out var subMeshCount);
        if (state == 0) return false;
        _modelJobs.Remove(path);
        if (state == 1) _models[path] = new Model(handle, (int)subMeshCount, path);
        else Console.WriteLine($"[Assets] Failed to load model in the background : {path}");
        return true;
    }

    // ---------------------------------------------------------------------
    // 自分のシェーダー / 3D テクスチャ (SH2)
    // ---------------------------------------------------------------------

    /// <summary>
    /// シェーダー (.hlsl) を読んでコンパイルする。同じパスは同じ ShaderAsset を返す
    /// コンパイルできなくても ShaderAsset は返す (Error に理由。IsValid = false。マテリアルは共通のシェーダーで描く)
    /// </summary>
    public ShaderAsset LoadShader(string path)
    {
        (path, var file) = resolve(path);
        if (_shaders.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(file)) throw new FileNotFoundException($"Failed to load shader: {path}", path);
        var shader = new ShaderAsset(path) { ReadInclude = readShaderInclude };   // v7.2 : @include のファイルを読む
        shader.CompileFile(File.ReadAllText(file, System.Text.Encoding.UTF8));   // .hlsl / .shadergraph.json (SH4)
        _shaders.Add(path, shader);
        return shader;
    }

    // v7.2 : @include のファイル (アセットのパス) の中身。無ければ null
    private string? readShaderInclude(string assetPath)
    {
        var file = _database != null ? _database.FullPath(assetPath) : assetPath;
        return File.Exists(file) ? File.ReadAllText(file, System.Text.Encoding.UTF8) : null;
    }

    /// <summary>シェーダーのファイルが変わった時 : コンパイルし直し、使っているマテリアルが値を送り直す。失敗したら前の物のまま</summary>
    public bool ReloadShader(string path)
    {
        (path, var file) = resolve(path);
        // v7.2 : @include されているファイルなら、それを読んでいるシェーダーを全部コンパイルし直す (そのファイル自体がシェーダーでなくても)
        var including = _shaders.Values.Where(s => s.Includes.Contains(path, StringComparer.OrdinalIgnoreCase)).ToList();
        var any = including.Count > 0;
        var ok = true;
        foreach (var dependent in including)
        {
            ok &= dependent.Recompile();
            applyMaterialsUsing(dependent);
            AssetReloaded?.Invoke(dependent.Path);
            if (dependent.Error == null) Console.WriteLine($"[Shader] Reloaded {dependent.Path} (included {path})");
        }
        if (_shaders.TryGetValue(path, out var shader))
        {
            any = true;
            var text = File.ReadAllText(file, System.Text.Encoding.UTF8);
            if (text == shader.SourceText) return ok && shader.Error == null;   // 中身が同じ (グラフの窓が保存してコンパイル済み : 2 回しない。SH4)
            var compiled = shader.CompileFile(text);
            ok &= compiled;
            applyMaterialsUsing(shader);
            AssetReloaded?.Invoke(path);
            if (compiled) Console.WriteLine($"[Shader] Reloaded {path}");
        }
        if (!any) return false;
        ReloadCount++;
        return ok;
    }

    // シェーダーを使っているマテリアル (ファイルの物と v7.2 の実行時の写し) が値を送り直す
    private void applyMaterialsUsing(ShaderAsset shader)
    {
        foreach (var material in _materials.Values.Where(m => m.ShaderAsset == shader)) material.Apply();
        foreach (var material in _materialInstances.Where(m => m.ShaderAsset == shader).ToList()) material.Apply();
    }

    // v7.2 : Material.CreateInstance で作った実行時の写し (Dispose で外れる)。シェーダーを読み直した時に送り直すため
    private readonly HashSet<Material> _materialInstances = new();
    internal void AddMaterialInstance(Material material) => _materialInstances.Add(material);
    internal void RemoveMaterialInstance(Material material) => _materialInstances.Remove(material);
    /// <summary>v7.2 : 生きている実行時の写しの数 (確認用)</summary>
    public int MaterialInstanceCount => _materialInstances.Count;

    /// <summary>3D テクスチャ (今は "builtin:ValueNoise3D[:大きさ]" だけ)。戻り値 = C++ のテクスチャの番号 (読めなければ 0 = 白)</summary>
    public unsafe uint LoadTexture3D(string? path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        if (_textures3D.TryGetValue(path, out var cached)) return cached;
        uint handle = 0;
        if (Noise3D.TryParse(path, out var kind, out var size))
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            // キャッシュ : プロジェクトの Library/Noise3D (SH3。書き出したゲームは Data/Library/Noise3D)
            var cacheFolder = _database != null ? System.IO.Path.Combine(_database.ProjectRoot, "Library", "Noise3D") : null;
            var (data, generated) = Noise3D.Load(kind, size, cacheFolder);
            var channels = (uint)Noise3D.ChannelsOf(kind);
            fixed (byte* d = data) handle = NativeMethods.Renderer_CreateTexture3D((uint)size, (uint)size, (uint)size, channels, d);
            Console.WriteLine($"[Texture3D] {path} : {size}^3 x{channels} {(generated ? "generated" : "from cache")} ({System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms)");
        }
        else Console.WriteLine($"[Texture3D] Unknown 3D texture : {path} (builtin:{string.Join(" / builtin:", Noise3D.Kinds)})");
        _textures3D[path] = handle;
        return handle;
    }

    /// <summary>プリミティブのモデル (SH1)。同じ形と分割数は同じ Model を返す</summary>
    public Model LoadPrimitive(PrimitiveShape shape, int segments = 0) => loadPrimitive(Primitives.PathOf(shape, segments));

    private unsafe Model loadPrimitive(string path)
    {
        if (_models.TryGetValue(path, out var cached)) return cached;
        if (!Primitives.TryParse(path, out var shape, out var segments)) throw new ArgumentException($"Unknown primitive : {path} (builtin:Cube / Sphere / Capsule / Cylinder / Cone / Torus / Plane / Quad[:segments])");
        var mesh = Primitives.Build(shape, segments);
        var vertices = new Primitives.NativeVertex[mesh.Positions.Count];
        for (int i = 0; i < vertices.Length; i++)
            vertices[i] = new Primitives.NativeVertex { Position = mesh.Positions[i], Normal = mesh.Normals[i], Color = Vector4.One, UV = mesh.UVs[i] };
        var indices = mesh.Indices.ToArray();
        uint handle;
        fixed (Primitives.NativeVertex* v = vertices)
        fixed (uint* i = indices)
            handle = NativeMethods.Renderer_CreateMesh(v, (uint)vertices.Length, i, (uint)indices.Length, path);
        if (handle == NativeMethods.InvalidHandle) throw new InvalidOperationException($"Failed to create the primitive : {path}");
        var model = new Model(handle, 1, path);
        _models.Add(path, model);
        return model;
    }
}
