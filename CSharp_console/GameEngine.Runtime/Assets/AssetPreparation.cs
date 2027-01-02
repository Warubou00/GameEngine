using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using GameEngine.Native;
using GameEngine.Rendering;

namespace GameEngine;

// ==========================================================================
// 読み込みの下ごしらえ (v8.5)。シーンの非同期の読み込み (SceneManager.Async.cs) が使う
//   以前 : 別のスレッドはファイルの先読みだけで、FBX の解析 / 動きの変換 / テクスチャのデコード / シェーダーの変換は、
//          物を作る時にメインのスレッドでしていた (動きを 7 本使う物 1 つで 1 秒近く画面が止まった)
//   今   : 時間のかかる所を別のスレッドで済ませておき、LoadAnimationClip / LoadModel / LoadMaterial は、その結果を受け取るだけ
//     - 動き / スケルトン / モデル (FBX) : 解析と変換まで。GPU への登録はメインのスレッド
//     - テクスチャ (マテリアルが使う物)  : デコードまで。GPU への登録は、フレームごとの予算の中で 1 枚ずつ (FinishTextures)
//     - シェーダー                       : 変換してディスクのキャッシュに置く (作る時は読むだけになる)
//   結果が無い / ファイルが変わった時は、今まで通りその場で読む (速くなるだけで、読める物は変わらない)
//   シーンが使うマテリアルとプレハブは、中の参照もたどる
// ==========================================================================
internal sealed class AssetPreparation : IDisposable
{
    // 同時に動かす数 (前のシーンは動き続けているので、コアを使い切らない) / 登録を待つテクスチャの数の上限 (メモリーを使い過ぎない)
    private static readonly int Workers = Math.Clamp(Environment.ProcessorCount / 2 - 1, 1, 4);
    private const int MaxWaitingTextures = 24;
    // 登録したテクスチャを持っておくフレーム数 (シーンを有効にした後の数フレームで、プレハブが使い始めるまで)
    private const int HoldFrames = 120;

    internal sealed record PreparedFbx(Fbx.FbxAsset Asset, DateTime Stamp, Fbx.FbxAnimationData? Animation, Dictionary<string, PreparedModel> Models);
    internal sealed record PreparedModel(ModelLods.Plan Plan, Fbx.FbxModelData Data, AssetManager.ModelUpload Upload, List<(Fbx.FbxModelData Data, AssetManager.ModelUpload? Upload)> Lods);

    private readonly AssetDatabase? _database;
    private readonly CancellationTokenSource _cancel = new();
    private readonly SemaphoreSlim _textureSlots = new(MaxWaitingTextures);
    private readonly ConcurrentQueue<(string File, IntPtr Decoded, bool Model)> _textures = new();
    private readonly ConcurrentDictionary<string, PreparedFbx> _fbx = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SharedTexture> _held = new();
    private readonly List<uint> _heldModelTextures = new();   // v8.5.1 : モデル (FBX) が使う画像
    private readonly ConcurrentDictionary<string, bool> _modelTextures = new(StringComparer.OrdinalIgnoreCase);
    // 始める時に読んであった物 (別のスレッドから AssetManager の辞書を見ないように、メインのスレッドで写しておく)
    private readonly HashSet<string> _loaded;
    private readonly HashSet<string> _loadedTextures;
    private readonly (string Name, string File)[] _textureFiles;
    private readonly Func<string, string?> _readInclude;
    private readonly string? _embeddedFolder, _clusterFolder;
    private int _total, _done;
    private int _holdFrames = -1;
    private Task? _task;

    /// <summary>下ごしらえする数 / 済んだ数 (進み具合)</summary>
    public int Total => Volatile.Read(ref _total);
    public int Done => Volatile.Read(ref _done);
    public bool HasTextures => !_textures.IsEmpty;

    internal AssetPreparation(AssetManager assets, HashSet<string> loaded, string? embeddedFolder, string? clusterFolder, Func<string, string?> readInclude)
    {
        _database = assets.Database;
        _loaded = loaded;
        _loadedTextures = SharedTexture.LoadedFiles();
        _textureFiles = _database?.Entries.Where(e => e.Kind == AssetKind.Texture).Select(e => (e.Name, _database.FullPath(e.Path))).ToArray() ?? [];
        _embeddedFolder = embeddedFolder;
        _clusterFolder = clusterFolder;
        _readInclude = readInclude;
    }

    public void Attach(Task task) => _task = task;

    // ---------------------------------------------------------------------
    // 別のスレッド
    // ---------------------------------------------------------------------

    /// <summary>references = シーンが使うアセットのパス (モデルの部品は "xxx.mod.fbx#ノード")。終わるまで戻らない</summary>
    public void Run(IEnumerable<string> references)
    {
        var fbx = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);   // ファイル → 使う部品 ("" = 全体)
        var shaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var textures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        collect(references, fbx, shaders, textures);

        var work = new List<Action>();
        foreach (var (path, nodes) in fbx) work.Add(() => prepareFbx(path, nodes));
        foreach (var path in shaders) work.Add(() => prepareShader(path));
        foreach (var file in textures) work.Add(() => prepareTexture(file));
        Volatile.Write(ref _total, work.Count);
        if (work.Count == 0) return;
        try
        {
            // 大きさがばらばらなので、1 つずつ取りに行く
            Parallel.ForEach(Partitioner.Create(work, EnumerablePartitionerOptions.NoBuffering), new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = _cancel.Token }, action =>
            {
                try { action(); }
                // 読めない物は、メインのスレッドがもう一度読んで、いつもの場所で理由を出す
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { }
                finally { Interlocked.Increment(ref _done); }
            });
        }
        catch (OperationCanceledException) { }
    }

    // マテリアルとプレハブの中もたどって、種類ごとに分ける
    private void collect(IEnumerable<string> references, Dictionary<string, HashSet<string>> fbx, HashSet<string> shaders, HashSet<string> textures)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var waiting = new Stack<(string Path, bool FromMaterial)>(references.Select(r => (r, false)));
        while (waiting.Count > 0 && !_cancel.IsCancellationRequested)
        {
            var (reference, fromMaterial) = waiting.Pop();
            if (!seen.Add(reference)) continue;
            var hash = reference.IndexOf('#');
            var path = hash >= 0 ? reference[..hash] : reference;
            if (!path.StartsWith(AssetDatabase.AssetsFolder + "/", StringComparison.OrdinalIgnoreCase)) continue;
            switch (AssetDatabase.KindOf(path))
            {
            case AssetKind.FbxModel or AssetKind.FbxSkeleton or AssetKind.FbxAnimation when !_loaded.Contains(path):
                if (!fbx.TryGetValue(path, out var nodes)) fbx[path] = nodes = new HashSet<string>(StringComparer.Ordinal);
                nodes.Add(hash >= 0 ? reference[(hash + 1)..] : "");
                break;
            case AssetKind.Shader or AssetKind.ShaderGraph when !_loaded.Contains(path):
                shaders.Add(path);
                break;
            case AssetKind.Texture when fromMaterial:
                var file = Path.GetFullPath(fullPath(path));
                if (!_loadedTextures.Contains(file)) textures.Add(file);
                break;
            case AssetKind.Material when !_loaded.Contains(path):
            case AssetKind.Prefab:
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(fullPath(path), Encoding.UTF8),
                                                            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    var inside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    SceneSerializer.CollectReferences(document.RootElement, inside);
                    var isMaterial = AssetDatabase.KindOf(path) == AssetKind.Material;
                    foreach (var child in inside) waiting.Push((child, isMaterial));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
                break;
            }
        }
    }

    private string fullPath(string path) => _database?.FullPath(path) ?? path;

    private void prepareFbx(string path, HashSet<string> nodes)
    {
        var file = fullPath(path);
        if (!File.Exists(file)) return;
        var stamp = File.GetLastWriteTimeUtc(file);
        var asset = Fbx.FbxAsset.Load(path, file);
        Fbx.FbxAnimationData? animation = null;
        var models = new Dictionary<string, PreparedModel>(StringComparer.Ordinal);
        if (asset.IsValid && asset.Scene != null)
        {
            if (asset.Type == Fbx.FbxAssetType.Animation) animation = Fbx.FbxAnimationImporter.ImportAnimation(asset.Scene);
            // ステージとして取り込む FBX は、塊に分けた結果を別に持っているので、解析だけ
            if (asset.Type == Fbx.FbxAssetType.Model && StageImport.ReadMeta(file + ".meta") == null)
            {
                foreach (var node in nodes)
                {
                    if (_cancel.IsCancellationRequested) return;
                    var plan = ModelLods.MakePlan(asset.Scene, node.Length > 0 ? node : null);
                    var data = Fbx.FbxModelImporter.Import(asset.Scene, file, findTexture, _embeddedFolder, plan.BaseNode, plan.BaseFilter);
                    if (data.SubMeshes.Count == 0) continue;
                    var key = node.Length > 0 ? $"{path}#{node}" : path;
                    var upload = AssetManager.BuildUpload(data, key, null, _clusterFolder);
                    var lods = new List<(Fbx.FbxModelData, AssetManager.ModelUpload?)>();
                    if (!data.HasSkin && plan.Levels.Count > 0)
                    {
                        var names = data.SubMeshes.Select(sub => data.Materials[sub.Material].Name).ToArray();
                        for (int k = 0; k < plan.Levels.Count; k++)
                        {
                            var (lodNode, filter) = plan.Levels[k];
                            var level = Fbx.FbxModelImporter.Import(asset.Scene, file, findTexture, _embeddedFolder, lodNode, filter);
                            lods.Add((level, level.SubMeshes.Count > 0 ? AssetManager.BuildUpload(level, $"{key}|LOD{k + 1}", names, _clusterFolder) : null));
                        }
                    }
                    models[node] = new PreparedModel(plan, data, upload, lods);
                }
            }
        }
        // v8.5.1 : モデルが使う画像も、先にデコードする (同じ画像は 1 回だけ)
        foreach (var model in models.Values)
            foreach (var texture in model.Upload.Textures.Concat(model.Lods.SelectMany(l => l.Upload?.Textures ?? [])))
                if (!string.IsNullOrEmpty(texture) && _modelTextures.TryAdd(texture, true)) prepareTexture(texture, true);
        _fbx[path] = new PreparedFbx(asset, stamp, animation, models);
    }

    private string? findTexture(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var (entry, file) in _textureFiles) if (entry.Equals(name, StringComparison.OrdinalIgnoreCase)) return file;
        var stem = Path.GetFileNameWithoutExtension(name);
        foreach (var (entry, file) in _textureFiles) if (Path.GetFileNameWithoutExtension(entry).Equals(stem, StringComparison.OrdinalIgnoreCase)) return file;
        return null;
    }

    private void prepareShader(string path)
    {
        var file = fullPath(path);
        if (!File.Exists(file)) return;
        var source = new ShaderAsset(path) { ReadInclude = _readInclude }.GenerateOnly(File.ReadAllText(file, Encoding.UTF8));
        if (source != null) ShaderPrecompiler.Custom(source, out _);
    }

    private void prepareTexture(string file, bool model = false)
    {
        if (!File.Exists(file)) return;
        _textureSlots.Wait(_cancel.Token);
        var decoded = NativeMethods.Renderer_DecodeTexture(file);
        if (decoded == IntPtr.Zero) { _textureSlots.Release(); return; }
        _textures.Enqueue((file, decoded, model));
    }

    // ---------------------------------------------------------------------
    // メインのスレッド
    // ---------------------------------------------------------------------

    /// <summary>デコードの終わったテクスチャを GPU に登録する (deadline まで。少なくとも 1 枚)</summary>
    public void FinishTextures(long deadline)
    {
        while (_textures.TryDequeue(out var texture))
        {
            _textureSlots.Release();
            if (texture.Model)
            {
                if (NativeMethods.Renderer_HoldModelTexture(texture.File, texture.Decoded) is var handle and not 0) _heldModelTextures.Add(handle);
            }
            else if (SharedTexture.Adopt(texture.File, texture.Decoded) is { } shared) _held.Add(shared);
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) return;
        }
    }

    public bool TryGetFbx(string path, string file, out PreparedFbx prepared) =>
        _fbx.TryGetValue(path, out prepared!) && File.Exists(file) && File.GetLastWriteTimeUtc(file) == prepared.Stamp;

    /// <summary>シーンの読み込みが終わった : 少しの間だけ持っておいて、Tick が片付ける</summary>
    public void Finish() { if (_holdFrames < 0) _holdFrames = HoldFrames; }

    /// <summary>毎フレーム。戻り値 = もう要らない (片付けた)</summary>
    public bool Tick()
    {
        if (_holdFrames < 0 || _holdFrames-- > 0) return false;
        Dispose();
        return true;
    }

    /// <summary>やめさせて、終わるのを待ち、使わなかった物を返す (C++ を解放する前に必ず呼ぶ)</summary>
    public void Dispose()
    {
        _cancel.Cancel();
        try { _task?.Wait(); }
        catch (AggregateException) { }   // 理由は SceneOperation.Error に出る
        while (_textures.TryDequeue(out var texture)) NativeMethods.Renderer_ReleaseDecodedTexture(texture.Decoded);
        foreach (var shared in _held) shared.Release();
        _held.Clear();
        foreach (var handle in _heldModelTextures) NativeMethods.Renderer_ReleaseModelTexture(handle);
        _heldModelTextures.Clear();
        _fbx.Clear();
    }
}

// ==========================================================================
// シェーダーの変換だけをして、ディスクのキャッシュに置く (v8.5)。別のスレッドから呼んでよい
//   シーンの非同期の読み込みと、書き出し (変換済みの物をゲームに入れる) が使う。戻り値 = できたか / files = キャッシュのファイル
// ==========================================================================
public static class ShaderPrecompiler
{
    public static bool Custom(string source, out string[] files) => run(0, source, "", "", out files);
    public static bool Fullscreen(string source, string name, string entry, out string[] files) => run(1, source, name, entry, out files);
    /// <summary>エンジンの粒 (VFX / パーティクル) の描き方の全部</summary>
    public static bool Vfx(out string[] files) => run(2, "", "", "", out files);
    /// <summary>自分のシェーダーの粒 (VFX の Render の Shader)</summary>
    public static bool VfxCustom(string source, out string[] files) => run(3, source, "", "", out files);

    private static unsafe bool run(uint kind, string source, string name, string entry, out string[] files)
    {
        static byte[] text(string s) => Encoding.UTF8.GetBytes(s + "\0");
        var written = new byte[4096];
        var error = new byte[4096];
        bool ok;
        fixed (byte* s = text(source))
        fixed (byte* n = text(name))
        fixed (byte* e = text(entry))
        fixed (byte* w = written)
        fixed (byte* x = error)
            ok = NativeMethods.Renderer_PrecompileShader(kind, s, n, e, w, (uint)written.Length, x, (uint)error.Length);
        files = Encoding.UTF8.GetString(written, 0, Math.Max(0, Array.IndexOf(written, (byte)0))).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return ok;
    }
}

// ==========================================================================
// 書き出しの下ごしらえ (v8.5)。ゲームが動いている間に変換しないように、変換済みの物を先に作っておく
//   以前は、自分のシェーダー / ポストエフェクト / 粒のシェーダーの変換済みの物が入らず、起動のたびに、初めて描く瞬間に変換していた
//   (1 つ 40〜900 ms 止まる。書き出したゲームは毎回新しい一時フォルダに展開するので、変換した結果も残らない)
// ==========================================================================
public static class BuildPreparation
{
    /// <summary>使うシェーダーを全部変換する。戻り値 = ディスクのキャッシュのファイル / failed = 変換できなかった物</summary>
    public static List<string> Shaders(AssetDatabase database, IEnumerable<string> assets, out List<string> failed)
    {
        var files = new List<string>();
        failed = new List<string>();
        void add(bool ok, string[] written) { if (ok) files.AddRange(written); }
        string? include(string path) => File.Exists(database.FullPath(path)) ? File.ReadAllText(database.FullPath(path), Encoding.UTF8) : null;
        add(ShaderPrecompiler.Vfx(out var engine), engine);
        if (files.Count == 0) { failed.Add("the VFX shaders of the engine"); return files; }   // 描画を始めていない時など
        foreach (var asset in assets)
        {
            var kind = AssetDatabase.KindOf(asset);
            if (kind is not (AssetKind.Shader or AssetKind.ShaderGraph or AssetKind.PostEffectShader or AssetKind.VisualEffect)) continue;
            try
            {
                if (kind == AssetKind.PostEffectShader) { files.AddRange(ShaderPostEffect.Precompile(asset, File.ReadAllText(database.FullPath(asset), Encoding.UTF8))); continue; }
                if (kind == AssetKind.VisualEffect)
                {
                    foreach (var shader in VfxBinary.FromBytes(File.ReadAllBytes(database.FullPath(asset)), asset).Emitters.Select(e => e.Render?.Shader).Where(s => !string.IsNullOrEmpty(s)).Distinct())
                        if (generate(shader!) is { } particle) add(ShaderPrecompiler.VfxCustom(particle, out var written), written);
                    continue;
                }
                // @include される側のファイルは、それだけでは変換できない (使う側が取り込む) ので、できなくても普通
                if (generate(asset) is { } source) { if (ShaderPrecompiler.Custom(source, out var written)) files.AddRange(written); else failed.Add(asset); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or FormatException) { failed.Add($"{asset} ({ex.Message})"); }
        }
        return files;

        string? generate(string path) => include(path) is { } text ? new ShaderAsset(path) { ReadInclude = include }.GenerateOnly(text) : null;
    }

    /// <summary>マテリアルとモデルが使う画像のうち、変換済みの物 (名前.v1.dds) が無いか古い物を変換する。戻り値 = 変換した数</summary>
    public static int Textures(AssetDatabase database, IEnumerable<string> assets, IEnumerable<string> otherFiles)
    {
        var files = new HashSet<string>(otherFiles, StringComparer.OrdinalIgnoreCase);
        foreach (var asset in assets)
        {
            if (AssetDatabase.KindOf(asset) != AssetKind.Material) continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(database.FullPath(asset), Encoding.UTF8), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                SceneSerializer.CollectReferences(document.RootElement, references);
                foreach (var reference in references)
                    if (AssetDatabase.KindOf(reference) == AssetKind.Texture && File.Exists(database.FullPath(reference))) files.Add(database.FullPath(reference));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        var count = 0;
        foreach (var file in files)
        {
            if (file.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) continue;
            var cache = file + ".v1.dds";
            if (File.Exists(cache) && File.GetLastWriteTimeUtc(cache) >= File.GetLastWriteTimeUtc(file)) continue;
            NativeMethods.Renderer_ReleaseDecodedTexture(NativeMethods.Renderer_DecodeTexture(file));
            if (File.Exists(cache)) count++;
        }
        return count;
    }
}

public sealed partial class AssetManager
{
    private readonly List<AssetPreparation> _preparations = new();

    // 下ごしらえを始める準備 (メインのスレッド)。Run は別のスレッドで
    internal AssetPreparation BeginPreparation()
    {
        var loaded = new HashSet<string>(_fbx.Keys, StringComparer.OrdinalIgnoreCase);
        loaded.UnionWith(_clips.Keys);
        loaded.UnionWith(_skeletons.Keys);
        loaded.UnionWith(_materials.Keys);
        loaded.UnionWith(_shaders.Keys);
        var preparation = new AssetPreparation(this, loaded, _database != null ? Path.Combine(_database.ProjectRoot, "Library", "FbxTextures") : null, ClusterCacheFolder, readShaderInclude);
        _preparations.Add(preparation);
        return preparation;
    }

    internal bool HasPreparations => _preparations.Count > 0;

    // 毎フレーム : デコードの終わったテクスチャを登録し、終わった読み込みの物を片付ける
    internal void UpdatePreparations(long deadline)
    {
        foreach (var preparation in _preparations)
            if (preparation.HasTextures) { preparation.FinishTextures(deadline); break; }
        _preparations.RemoveAll(p => p.Tick());
    }

    /// <summary>全部やめさせて待つ (C++ を解放する前)</summary>
    internal void StopPreparations()
    {
        foreach (var preparation in _preparations) preparation.Dispose();
        _preparations.Clear();
    }

    private AssetPreparation.PreparedFbx? preparedFbx(string path, string file)
    {
        foreach (var preparation in _preparations)
            if (preparation.TryGetFbx(path, file, out var prepared)) return prepared;
        return null;
    }
}
