using GameEngine.Native;
namespace GameEngine;

// ==========================================================================
// v8.1 ST6 : ステージとして取り込む FBX の読み込み (StageImport の結果を塊のモデルにする)
//   GetStage : 覚えた物 → Library/Imported のキャッシュ → (無ければ) その場で処理 (重い。エディターは BeginStageImport で先に作る)
//   BeginStageImport / FinishStageImport : 別のスレッドで処理してキャッシュに書き、読んである塊を作り直す (エディターの Apply)
// ==========================================================================
public sealed class StageImportJob
{
    public string Path { get; }
    internal string File = "", Key = "", BaseName = "", EmbeddedFolder = "";
    internal StageImportSettings Settings = new();
    internal Fbx.FbxScene? Scene;
    internal Task<(StageData Data, string CacheName, long Length, DateTime Write)>? Task;
    internal readonly CancellationTokenSource Cancel = new();
    private volatile float _progress;
    private volatile string _message = "Starting";

    internal StageImportJob(string path) => Path = path;

    /// <summary>進み具合 (0〜1)</summary>
    public float Progress => _progress;
    /// <summary>今していること</summary>
    public string Message => _message;
    public bool IsDone => Task?.IsCompleted ?? true;
    /// <summary>失敗した理由 (FinishStageImport の後。成功なら null)</summary>
    public string? Error { get; internal set; }
    public StageData? Result { get; internal set; }

    internal void Report(float progress, string message) { _progress = progress; _message = message; }
    /// <summary>やめる (FinishStageImport で Error = "Canceled")</summary>
    public void RequestCancel() => Cancel.Cancel();
}

public sealed partial class AssetManager
{
    private sealed class StageEntry
    {
        public string CacheName = "";
        public long Length;
        public DateTime Write;
        public string SettingsKey = "";
        public StageData? Data;
        public List<Fbx.FbxMaterialData>? Materials;
    }

    private readonly Dictionary<string, StageEntry> _stages = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>ステージのキャッシュを置く所 (プロジェクトが無ければ一時フォルダ)</summary>
    internal string StageCacheFolder => _database != null ? Path.Combine(_database.ProjectRoot, "Library", "Imported") : Path.Combine(Path.GetTempPath(), "GameEngineStages");

    /// <summary>FBX のステージとして取り込む設定 (.meta の "stage"。無ければ null = 普通の FBX)</summary>
    public StageImportSettings? GetStageImport(string fbxPath) => StageImport.ReadMeta(resolve(fbxPath.Split('#')[0]).File + ".meta");

    /// <summary>
    /// ステージとして取り込む設定を .meta に書く (null なら消して普通の FBX に戻す)。処理はしない (BeginStageImport / GetStage で作る)。
    /// 戻り値 = 書けたか
    /// </summary>
    public bool SetStageImport(string fbxPath, StageImportSettings? settings)
    {
        var (key, file) = resolve(fbxPath.Split('#')[0]);
        if (!StageImport.WriteMeta(file + ".meta", settings)) return false;
        NoteOwnWrite(file + ".meta");
        _stages.Remove(key);
        return true;
    }

    // 今の設定のキャッシュのファイル (FBX のハッシュは、ファイルの大きさ / 時刻 / 設定が同じ間は覚えておく)
    private string stageCacheFile(string key, string file, StageImportSettings settings, out StageEntry entry)
    {
        var info = new FileInfo(file);
        if (!_stages.TryGetValue(key, out var found) || found.Length != info.Length || found.Write != info.LastWriteTimeUtc || found.SettingsKey != settings.Key)
        {
            found = new StageEntry { CacheName = StageImport.CacheName(file, settings, StageImport.BaseName(key)), Length = info.Length, Write = info.LastWriteTimeUtc, SettingsKey = settings.Key };
            _stages[key] = found;
        }
        entry = found;
        return Path.Combine(StageCacheFolder, entry.CacheName);
    }

    /// <summary>今の設定で処理した結果があるか (覚えている / キャッシュのファイルがある)</summary>
    public bool IsStageImportReady(string fbxPath)
    {
        var (key, file) = resolve(fbxPath.Split('#')[0]);
        var settings = StageImport.ReadMeta(file + ".meta");
        if (settings == null || !File.Exists(file)) return false;
        var cache = stageCacheFile(key, file, settings, out var entry);
        return entry.Data != null || File.Exists(cache);
    }

    /// <summary>
    /// ステージとして取り込んだ結果 (設定が無ければ null)。覚えた物 → キャッシュ → build なら その場で処理する (大きな FBX は数十秒)
    /// </summary>
    public StageData? GetStage(string fbxPath, bool build = true)
    {
        var (key, file) = resolve(fbxPath.Split('#')[0]);
        var settings = StageImport.ReadMeta(file + ".meta");
        if (settings == null || !File.Exists(file)) return null;
        var cache = stageCacheFile(key, file, settings, out var entry);
        if (entry.Data != null) return entry.Data;
        entry.Data = StageImport.Load(cache);
        if (entry.Data != null || !build) return entry.Data;
        Console.WriteLine($"[Stage] {key} : no processed data for the current settings, processing now (this can take a while)");
        var asset = LoadFbx(key);
        if (!asset.IsValid || asset.Scene == null) throw new InvalidDataException($"{key} : {asset.Error}");
        var source = importStageSource(asset.Scene, file, stageEmbeddedFolder);
        entry.Data = StageImport.Process(source, settings, StageImport.BaseName(key));
        try { StageImport.Save(entry.Data, cache); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"[Stage] {key} : could not write the cache ({ex.Message})"); }
        Console.WriteLine($"[Stage] {key} : {entry.Data.Chunks.Count} chunks in {entry.Data.ProcessMilliseconds:F0} ms");
        return entry.Data;
    }

    private string stageEmbeddedFolder => _database != null ? Path.Combine(_database.ProjectRoot, "Library", "FbxTextures") : Path.Combine(Path.GetTempPath(), "GameEngineFbxTextures");

    // 元の形 (モデル全体。_LOD1 以降と _COL のノードは入れない)
    private Fbx.FbxModelData importStageSource(Fbx.FbxScene scene, string file, string embedded)
    {
        var plan = ModelLods.MakePlan(scene, null);
        return Fbx.FbxModelImporter.Import(scene, file, findTextureByName, embedded, null,
            name => (plan.BaseFilter?.Invoke(name) ?? true) && !ModelNodes.IsCollisionNode(name ?? ""));
    }

    /// <summary>
    /// 別のスレッドでステージとして処理してキャッシュに書く (今の .meta の設定)。終わったら (IsDone) メインスレッドで FinishStageImport を呼ぶ。
    /// 設定が無い / FBX が読めない時は例外
    /// </summary>
    public StageImportJob BeginStageImport(string fbxPath)
    {
        var (key, file) = resolve(fbxPath.Split('#')[0]);
        var settings = StageImport.ReadMeta(file + ".meta") ?? throw new InvalidOperationException($"{key} : no stage import settings in the .meta");
        var asset = LoadFbx(key);
        if (!asset.IsValid || asset.Scene == null || asset.Type != Fbx.FbxAssetType.Model) throw new InvalidDataException($"{key} : {asset.Error ?? "not a model"}");
        var job = new StageImportJob(key) { File = file, Key = key, BaseName = StageImport.BaseName(key), Settings = settings, Scene = asset.Scene, EmbeddedFolder = stageEmbeddedFolder };
        var folder = StageCacheFolder;
        job.Task = Task.Run(() =>
        {
            job.Report(0.0f, "Reading the FBX");
            var info = new FileInfo(job.File);
            var source = importStageSource(job.Scene!, job.File, job.EmbeddedFolder);
            job.Cancel.Token.ThrowIfCancellationRequested();
            var data = StageImport.Process(source, job.Settings, job.BaseName, (p, m) => job.Report(0.1f + p * 0.85f, m), job.Cancel.Token);
            job.Report(0.97f, "Writing the cache");
            var cacheName = StageImport.CacheName(job.File, job.Settings, job.BaseName);
            StageImport.Save(data, Path.Combine(folder, cacheName));
            job.Report(1.0f, "Done");
            return (data, cacheName, info.Length, info.LastWriteTimeUtc);
        });
        return job;
    }

    /// <summary>BeginStageImport が終わった後 (メインスレッド) : 結果を覚え、読んである塊 / 当たり用を作り直す。戻り値 = 成功したか</summary>
    public bool FinishStageImport(StageImportJob job)
    {
        if (job.Task == null || !job.Task.IsCompleted) return false;
        if (job.Task.IsCanceled || job.Task.Exception?.InnerException is OperationCanceledException) { job.Error = "Canceled"; return false; }
        if (job.Task.Exception is { } failed) { job.Error = (failed.InnerException ?? failed).Message; Console.WriteLine($"[Stage] {job.Key} : {job.Error}"); return false; }
        var (data, cacheName, length, write) = job.Task.Result;
        job.Result = data;
        _stages[job.Key] = new StageEntry { CacheName = cacheName, Length = length, Write = write, SettingsKey = job.Settings.Key, Data = data };
        rebuildFbxParts(job.Key, job.File);
        Console.WriteLine($"[Stage] {job.Key} : {data.Chunks.Count} chunks, LOD0 {data.TriangleCount(0):N0} triangles in {data.ProcessMilliseconds:F0} ms");
        return true;
    }

    // 読んである部品 (xxx.mod.fbx#ノード) を作り直す (同じ番号のまま)
    private void rebuildFbxParts(string key, string file)
    {
        if (!_fbx.TryGetValue(key, out var asset) || !asset.IsValid) return;
        foreach (var model in _models.Keys.Where(k => k.StartsWith(key + "#", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            try { _models[model] = createFbxModel(model, file, asset, _models[model].Handle); }
            catch (InvalidDataException ex) { Console.WriteLine($"[FBX] {model} : {ex.Message} (the previous model is kept)"); }
        }
        ReloadCount++;
        AssetReloaded?.Invoke(key);
    }

    // #ノード がステージの塊 / 当たり用なら、その形 (LOD0, LOD1, ...)。ステージでなければ null
    private (StageData Data, List<StageMesh> Levels)? stageNodeFor(string path, string file, string node)
    {
        var key = path.Split('#')[0];
        var baseName = StageImport.BaseName(key);
        var collision = node.Equals(StageImport.CollisionName(baseName), StringComparison.Ordinal);
        if (!collision && !node.StartsWith(baseName + "_Chunk_", StringComparison.Ordinal)) return null;
        if (StageImport.ReadMeta(file + ".meta") == null) return null;
        var data = GetStage(key);
        if (data == null) return null;
        if (collision)
            return data.Collision != null ? (data, new List<StageMesh> { data.Collision }) : throw new InvalidDataException($"{path} : the stage import makes no collision (collision = 0)");
        var chunk = data.FindChunk(node) ?? throw new InvalidDataException($"{path} : no such chunk in the stage import (empty, or outside the grid)");
        return (data, chunk.Levels);
    }

    // ステージの塊 / 当たり用のモデル (LOD0 が本体、LOD1 以降は ST2 の LOD)
    private Model createStageModel(string path, string file, Fbx.FbxAsset asset, string? embedded, StageData data, List<StageMesh> levels, uint replace)
    {
        var key = path.Split('#')[0];
        var entry = _stages.TryGetValue(key, out var found) ? found : null;
        var materials = entry?.Materials ?? Fbx.FbxModelImporter.ReadMaterials(asset.Scene!, file, data.MaterialNames, findTextureByName, embedded);
        if (entry != null) entry.Materials = materials;
        var baseData = StageImport.ToModelData(levels[0], materials);
        if (baseData.SubMeshes.Count == 0) throw new InvalidDataException($"{path} : the stage chunk has no triangles");
        var handle = uploadFbxData(baseData, path, replace, null, out var subMeshCount);
        if (handle == NativeMethods.InvalidHandle) throw new InvalidDataException($"{path} : the renderer could not create the model");
        _subMeshNames[path] = baseData.SubMeshes.Select(sub => baseData.Materials[sub.Material].Name).ToArray();
        _modelSkins.Remove(path);
        setLods(path, file, levels.Skip(1).Select(level => StageImport.ToModelData(level, materials)).TakeWhile(d => d.SubMeshes.Count > 0).ToList(), baseData, handle);
        return new Model(handle, (int)subMeshCount, path);
    }
}
