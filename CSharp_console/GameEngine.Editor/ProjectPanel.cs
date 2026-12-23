using System.Collections.Concurrent;
using GameEngine.Rendering;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// Project (アセットブラウザ。ED5)
//   左 : フォルダの木 / 右 : 今のフォルダの中身 (タイル)。検索すると全部のフォルダから探す
//   - テクスチャは縮小した画像 (サムネイル) を出す。読むのは別のスレッド、GPU へ送るのは 1 フレームに 4 枚まで
//   - ドラッグ : モデルはシーンビュー / Hierarchy へ落とすと置ける。インスペクターのアセットの欄へも落とせる。
//     シーンをシーンビューへ落とすと開く
//   - ダブルクリック : フォルダは入る / シーンは開く
//   - Assets のファイルが増えた / 消えた / 名前が変わったら (FileSystemWatcher)、一覧を作り直す (新しいファイルには .meta が付く)
//   - ファイルが書き換わったら読み直す (ED5 後半) : モデル → 同じ番号のまま読み直す / テクスチャ → 使っているモデルとマテリアル /
//     マテリアル → 値を読み直す。自分 (エディター) が書いたファイルは読み直さない
//   - Create Material : 今のフォルダにマテリアルを作る。マテリアルを選ぶとインスペクターで値を変えられる
//   - 右クリック > Create (v1.1) : Folder / Scripts > Behaviour / Material / Shader / Shader Graph を、そのフォルダに作る
//     スクリプトは作ってすぐ名前を書く欄になり、決めた名前が中の型の名前にもなる (Unity と同じ)
//     .cs をダブルクリック : Visual Studio で sln とその .cs を開く (ScriptEditor)
//     .hlsl をダブルクリック / 右クリック > Open (v8.3) : Visual Studio でそのファイルを開く (ScriptEditor.OpenFile)
//   - 右クリック > Delete / Delete キー (v1.1) : 確かめてから、ごみ箱へ (.meta も一緒)
//   - ドラッグで動かす (v1.3) : アセット / フォルダを、フォルダのタイル / 左の木 / 上のパンくずへ落とすと、そのフォルダへ動く
//     (.meta も一緒で Id は変わらないので、シーンやマテリアルからの参照はそのまま)。スクリプトは Inspector へ落とすと付く
//   - エクスプローラーからドラッグ & ドロップ (v1.6。Unity と同じ) : 画像 / モデル / 音などのファイルやフォルダを Project の窓へ落とすと、
//     マウスの下のフォルダ (無ければ今のフォルダ) へ写す。同じ名前があれば "名前 1"
// ==========================================================================
internal sealed class ProjectPanel : IDisposable
{
    // ドラッグ中のアセット (ImGui の荷物は ID だけ渡し、中身はここに置く)
    public static AssetEntry? Dragged { get; private set; }
    public const string Payload = "ASSET";

    private readonly Engine _engine;
    private readonly AssetDatabase _database;
    private readonly Action<string> _openScene;
    private readonly FileSystemWatcher? _watcher;
    private volatile bool _changed;
    private double _changedAt;
    private readonly ConcurrentDictionary<string, byte> _modified = new(StringComparer.OrdinalIgnoreCase);   // 書き換わったファイル (別スレッドから)

    // 選んだアセット (インスペクターがマテリアルを出すのに使う)。Version は選び直した回数
    public AssetEntry? Selected => _selected;
    // プレハブのファイルが外で変わった時 (エディターが置いた物を作り直す。戻り値 = 置いた物の数。ED8)
    public Func<Prefab, int>? PrefabChanged;
    // シェーダーグラフをダブルクリックした時 (グラフの窓で開く。SH4)
    public Action<string>? OpenShaderGraph;
    public Action<string>? OpenWidget;   // v1.7 : Widget Designer
    public Action<string>? OpenCollision;   // v1.9 : コリジョンアセット
    public Action<string>? OpenBonePhysics;   // v6.6 BP4 : 揺れもの
    public Action<string>? OpenImage;       // v2.3 : 画像エディター (.png / .jpg / .jpeg / .bmp / .tga)
    public Action<string>? OpenSpriteAnimation;   // v2.4 : スプライトのアニメーションの窓
    public Action<string>? OpenCutscene;          // v3.3 : カットシーンの窓
    public Action<string>? OpenAudioMixer;        // v4.4 : Audio Mixer の窓
    public Action<AssetEntry>? PlaceByNodes;      // v7.5 ST1 : FBX のモデルをノードごとに置く (右クリックの Place by Nodes)
    public Action<string>? OpenAudioImport;       // v4.6 : 音の取り込みの設定をまとめて変える窓 (フォルダー)
    public Action<string>? OpenVisualEffect;   // v5.2 VX2 : VFX Editor
    public Action<string>? OpenVfxGraph;       // v5.5 VX5 : VFX のグラフの窓
    public Action<string>? OpenPreview;   // AN5 : FBX をダブルクリック
    // Project の窓にフォーカスがあるか (前のフレーム。Delete キーをシーンの物ではなくアセットに使う。v1.1)
    public bool HasFocus { get; private set; }
    // 消すか聞いているアセット (v1.1。確かめる窓を出す)
    public string? PendingDelete { get; private set; }
    private bool _openDeletePopup;
    // 作ったばかりのスクリプト (名前を決めたら中の型の名前も変える。v1.1)
    private string? _newScript;
    public int SelectionVersion { get; private set; }

    private string  _folder = AssetDatabase.AssetsFolder;
    private string  _search = "";
    private AssetEntry? _selected;
    // 名前を書いているアセット (ED10。F2 / 右クリック > Rename)
    private string? _renaming;
    private bool    _renamingDisplay;   // 書いているのは表示名 (右クリック > Display Name...)。ファイルの名前は変えない
    private string  _renameText = "";
    private bool    _renameFocus;
    private float   _tileSize = 84.0f;

    // サムネイル
    private readonly Dictionary<Guid, uint> _thumbnails = new();
    private readonly HashSet<Guid> _requested = new();
    private readonly ConcurrentQueue<(Guid Guid, int Width, int Height, byte[]? Pixels)> _decoded = new();
    private const int ThumbnailSize = 96;

    // エクスプローラーからのドラッグ & ドロップ (v1.6。WinForms の窓で受け取り、次の Draw で写す)
    private string[]? _dropFiles;        // 落とされたファイル / フォルダ (フルパス)
    private Vector2   _dropPoint;        // 落とされた所 (窓の中の座標 = ImGui の座標)
    private double    _dropTime;
    private Vector2?  _dragOverPoint;    // ドラッグ中のマウスの位置 (落とす先のフォルダを光らせる)
    private Vector2?  _dropTestPoint;    // このフレームで落とす先を調べる位置
    private string?   _dropFolder;       // このフレームでその位置にあったフォルダ
    private bool      _dropInWindow;     // その位置が Project の窓の中か

    public ProjectPanel(Engine engine, AssetDatabase database, Action<string> openScene)
    {
        _engine    = engine;
        _database  = database;
        _openScene = openScene;
        setupFileDrop();
        try
        {
            _watcher = new FileSystemWatcher(database.AssetsRoot) { IncludeSubdirectories = true, EnableRaisingEvents = true };
            _watcher.Created += (_, e) => onChanged(e.FullPath);
            _watcher.Deleted += (_, e) => onChanged(e.FullPath);
            _watcher.Renamed += (_, e) => onChanged(e.FullPath);
            _watcher.Changed += (_, e) => onModified(e.FullPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Assets] File watching is not available : {ex.Message}");
        }
    }

    // 別のスレッドから呼ばれる。.meta と DDS キャッシュ (自分たちが作る物) は無視
    private void onChanged(string path)
    {
        if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)) return;
        if (File.Exists(path)) _modified[path] = 0;   // 新しいファイルも取り込みの対象 (ED7 : AssetImporter)
        _changed = true;
    }

    // 別のスレッドから呼ばれる : 書き換わったファイルを覚えて、0.3 秒後にメインのスレッドで読み直す
    private void onModified(string path)
    {
        if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || Directory.Exists(path)) return;
        _modified[path] = 0;
        _changed = true;
    }

    public void Dispose() => _watcher?.Dispose();

    // 書き換わったファイルを読み直す (メインのスレッド)
    private void reloadModified()
    {
        foreach (var file in _modified.Keys.ToList())
        {
            _modified.TryRemove(file, out _);
            if (_engine.Assets.IsOwnWrite(file)) continue;   // エディターが書いた (マテリアルの保存など)
            var path = _database.ToAssetPath(file);
            if (path == null || _database.Find(path) is not { } entry) continue;
            try
            {
                var reloaded = entry.Kind switch
                {
                    AssetKind.Model    => _engine.Assets.ReloadModel(path) ? 1 : 0,
                    AssetKind.Texture  => _engine.Assets.ReloadTexture(path),
                    AssetKind.Material => _engine.Assets.ReloadMaterial(path) ? 1 : 0,
                    AssetKind.Shader   => _engine.Assets.ReloadShader(path) ? 1 : 0,   // SH2 : コンパイルし直す (失敗したら前の物のまま。理由は Console)
                    AssetKind.ShaderGraph => _engine.Assets.ReloadShader(path) ? 1 : 0,   // SH4 : 外で書き換えた時 (グラフの窓の保存は同じ中身なので何もしない)
                    AssetKind.FbxModel or AssetKind.FbxSkeleton or AssetKind.FbxAnimation => _engine.Assets.ReloadFbx(path) ? 1 : 0,   // AN1
                    AssetKind.Prefab   => _engine.Assets.ReloadPrefab(path) is { } prefab ? PrefabChanged?.Invoke(prefab) ?? 1 : 0,   // ED8 : 置いた物を作り直す
                    AssetKind.Widget   => _engine.Assets.ReloadWidget(path) ? 1 : 0,   // v1.7
                    AssetKind.Collision => _engine.Assets.ReloadCollisionAsset(path) ? 1 : 0,   // v1.9 : 外で書き換えた時 (使っている CompoundCollider は作り直す)
                    AssetKind.UserData => _engine.Assets.ReloadUserData(path) ? 1 : 0,   // v2.0 : 同じインスタンスの中身を差し替える
                    AssetKind.SpriteAnimation => _engine.Assets.ReloadSpriteAnimation(path) ? 1 : 0,   // v2.4
                    AssetKind.PostProcessProfile => _engine.Assets.ReloadPostProcessProfile(path) ? 1 : 0,   // v2.5
                    AssetKind.AudioMixer => _engine.Assets.ReloadAudioMixer(path) ? 1 : 0,   // v4.4 : 同じインスタンスの中身を差し替える
                    AssetKind.SoundEvent => _engine.Assets.ReloadSoundEvent(path) ? 1 : 0,   // v4.5 : 同じインスタンスの中身を差し替える
                    AssetKind.VisualEffect => _engine.Assets.ReloadVisualEffect(path) ? 1 : 0,   // v5.1 : 同じインスタンスの中身を差し替える
                    AssetKind.VfxGraph => _engine.Assets.ReloadVfxGraph(path) ? 1 : 0,   // v5.5 : 同じインスタンス (別のスレッドでコンパイルし直す)
                    AssetKind.BonePhysics => _engine.Assets.ReloadBonePhysics(path) ? 1 : 0,   // v6.3 BP1 : 同じインスタンスの中身を差し替える (使っている物は作り直す)
                    AssetKind.Sdf => _engine.Assets.ReloadSdf(path) ? 1 : 0,             // v5.6 : 同じインスタンス (別のスレッドで作り直す)
                    AssetKind.Cutscene => _engine.Assets.ReloadCutscene(path) ? 1 : 0,   // v3.1 : 同じインスタンスの中身を差し替える (再生中の物は結び直す)
                    AssetKind.PostEffectShader => _engine.Assets.ReloadPostEffectShader(path) ? 1 : 0,       // v2.5 : コンパイルし直す (失敗したら前の物のまま)
                    AssetKind.Sound    => reloadSound(path),   // v4.3 (SD3) : 同じ Sound のまま読み直す (鳴っていた物は止まる)
                    _ => 0,
                };
                if (entry.Kind == AssetKind.Texture) { _thumbnails.Remove(entry.Guid); _requested.Remove(entry.Guid); UI.Manager?.Resources.Textures.Forget(path); }   // サムネイルも作り直す (v1.7 : UI の画像も)
                // 拡張の取り込み (ED7) : その拡張子の AssetImporter があれば呼ぶ
                if (EditorExtensions.ImporterFor(path) is { } importer)
                {
                    importer.OnImport(path, file);
                    Console.WriteLine($"[Assets] Imported {path} ({importer.GetType().Name})");
                }
                if (reloaded > 0) Console.WriteLine($"[Assets] Reloaded {path}{(entry.Kind == AssetKind.Texture ? $" ({reloaded} users)" : "")}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Assets] Failed to reload {path} : {ex.Message}");
            }
        }
    }

    public unsafe void Draw(ref bool open)
    {
        // ファイルの変化 : 書き込み中のファイルを読まないよう、最後の変化から 0.3 秒待ってから作り直す
        if (_changed) { _changed = false; _changedAt = Time.TotalTime; }
        if (_changedAt > 0 && Time.TotalTime - _changedAt > 0.3)
        {
            _changedAt = 0;
            var before = _database.Version;
            var created = _database.Refresh();
            if (_database.Version != before) Console.WriteLine($"[Assets] Refreshed : {_database.Entries.Count()} assets{(created > 0 ? $" ({created} new)" : "")}");
            reloadModified();
        }
        uploadThumbnails();
        if (Dragged != null && !ImGui.IsMouseDown(ImGuiMouseButton.Left) && ImGui.GetDragDropPayload().NativePtr == null) Dragged = null;

        // エクスプローラーから落とされた物 (v1.6)。窓を閉じていて古くなった物は捨てる
        var drop = _dropFiles;
        _dropFiles = null;
        if (drop != null && Time.TotalTime - _dropTime > 1.0) drop = null;
        _dropTestPoint = drop != null ? _dropPoint : _dragOverPoint;
        _dropFolder    = null;
        _dropInWindow  = false;

        HasFocus = false;
        if (ImGui.Begin("Project", ref open))
        {
            if (_dropTestPoint is { } dropPoint) _dropInWindow = inside(dropPoint, ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize());
            HasFocus = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
            // F2 : 選んでいるアセットの名前を書く (ED10。Project にフォーカスがある時)
            if (_renaming == null && _selected != null && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) &&
                !ImGui.GetIO().WantTextInput && ImGui.IsKeyPressed(ImGuiKey.F2, false))
                BeginRename(_selected);
            // Delete : 選んでいるアセットを消す (確かめてから。v1.1)
            if (_renaming == null && _selected != null && HasFocus && !ImGui.GetIO().WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
                RequestDelete(_selected);
            drawToolbar();
            ImGui.Separator();
            var height = ImGui.GetContentRegionAvail().Y - ImGui.GetTextLineHeightWithSpacing();
            if (ImGui.BeginTable("project", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV, new Vector2(0, height)))
            {
                ImGui.TableSetupColumn("folders", ImGuiTableColumnFlags.WidthFixed, 180.0f);
                ImGui.TableSetupColumn("items", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextColumn();
                ImGui.BeginChild("folders");
                drawFolder(AssetDatabase.AssetsFolder);
                ImGui.EndChild();
                ImGui.TableNextColumn();
                ImGui.BeginChild("items");
                drawItems();
                // 何も無い所の右クリック : 今のフォルダに作る (v1.1)
                if (ImGui.BeginPopupContextWindow("itemsMenu", ImGuiPopupFlags.MouseButtonRight | ImGuiPopupFlags.NoOpenOverItems))
                {
                    createMenu(_folder);
                    if (ImGui.MenuItem("Show in Explorer")) Process.Start("explorer.exe", $"\"{_database.FullPath(_folder)}\"");
                    ImGui.EndPopup();
                }
                ImGui.EndChild();
                ImGui.EndTable();
            }
            // 選んだアセットの情報
            if (_selected != null) ImGui.TextDisabled($"{_selected.Path}   ({_selected.Kind}, id {_selected.Guid})");
            else ImGui.TextDisabled($"{_database.Entries.Count()} assets");
            drawDeletePopup();
        }
        ImGui.End();

        if (drop != null)
        {
            if (_dropInWindow) ImportFiles(drop, _dropFolder ?? _folder);
            else Console.WriteLine("[Assets] Drop files on the Project window to import them");
        }
    }

    // ---------------------------------------------------------------------
    // エクスプローラーからのドラッグ & ドロップ (v1.6。Unity と同じ)
    //   Project の窓へ落とすと、マウスの下のフォルダ (左の木 / フォルダのタイル)、無ければ今のフォルダへ写す (元のファイルはそのまま)
    //   画像 / モデル / 音など、どのファイルでもよい。フォルダは中身ごと (PMX とテクスチャのフォルダなど)
    //   ※ エディターを管理者として動かしていると、Windows がエクスプローラーからのドロップを通さない
    // ---------------------------------------------------------------------

    private void setupFileDrop()
    {
        var window = _engine.Window;
        try { window.AllowDrop = true; }
        catch (InvalidOperationException ex) { Console.WriteLine($"[Assets] Drag and drop from Explorer is not available : {ex.Message}"); return; }
        window.DragEnter += onDragOver;
        window.DragOver  += onDragOver;
        window.DragLeave += (_, _) => _dragOverPoint = null;
        window.DragDrop  += (_, e) =>
        {
            _dragOverPoint = null;
            if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
            var point = _engine.Window.PointToClient(new System.Drawing.Point(e.X, e.Y));
            _dropFiles = files;
            _dropPoint = new Vector2(point.X, point.Y);
            _dropTime  = Time.TotalTime;
        };
    }

    private void onDragOver(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true) { e.Effect = DragDropEffects.None; return; }
        e.Effect = DragDropEffects.Copy;
        var point = _engine.Window.PointToClient(new System.Drawing.Point(e.X, e.Y));
        _dragOverPoint = new Vector2(point.X, point.Y);
    }

    private static bool inside(Vector2 point, Vector2 min, Vector2 max) => point.X >= min.X && point.Y >= min.Y && point.X < max.X && point.Y < max.Y;

    // 今の項目 (フォルダ) の上で落とされた / ドラッグしているか (見えている所だけ)。その時は枠で光らせる
    private void fileDropTarget(string folder)
    {
        if (_dropTestPoint is not { } point) return;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        if (!inside(point, min, max) || !inside(point, ImGui.GetWindowPos(), ImGui.GetWindowPos() + ImGui.GetWindowSize())) return;
        _dropFolder = folder;
        ImGui.GetWindowDrawList().AddRect(min, max, ImGui.GetColorU32(ImGuiCol.DragDropTarget), 2.0f, ImDrawFlags.None, 2.0f);
    }

    /// <summary>Assets の外のファイル / フォルダを folder へ写す (v1.6。ドロップ / 確認用)。戻り値 = 写したアセットのパス</summary>
    public List<string> ImportFiles(IEnumerable<string> sources, string folder)
    {
        var errors = new List<string>();
        var imported = _database.ImportMany(sources, folder, errors);
        foreach (var path in imported) Console.WriteLine($"[Assets] Imported {path}");
        foreach (var error in errors) Console.WriteLine($"[Assets] Failed to import {error}");
        if (imported.Count > 0) Select(_database.Find(imported[^1]));
        return imported;
    }

    private unsafe void drawToolbar()
    {
        if (ImGui.Button("Import...")) import();
        ImGui.SameLine();
        if (ImGui.Button("New Folder")) newFolder();
        ImGui.SameLine();
        if (ImGui.Button("Create Material")) CreateMaterial();
        ImGui.SameLine();
        if (ImGui.Button("Create Shader")) CreateShader();   // SH2
        ImGui.SameLine();
        if (ImGui.Button("Create Shader Graph") && CreateShaderGraph() is { } graphPath) OpenShaderGraph?.Invoke(graphPath);   // SH4
        ImGui.SameLine();
        if (ImGui.Button("Show in Explorer")) Process.Start("explorer.exe", $"\"{_database.FullPath(_selected?.Path ?? _folder)}\"");
        ImGui.SameLine();
        if (ImGui.Button("Refresh")) _changedAt = 1e-9;   // 次のフレームで作り直す
        ImGui.SameLine();
        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("##search", "Search", ref _search, 128);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(100);
        ImGui.SliderFloat("##size", ref _tileSize, 56.0f, 140.0f, "size %.0f");
        // 今のフォルダ (クリックでそこへ)
        var parts = _folder.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            ImGui.SameLine(0, i == 0 ? 16 : 2);
            if (i > 0) { ImGui.TextDisabled(">"); ImGui.SameLine(0, 2); }
            var crumb = string.Join('/', parts.Take(i + 1));
            if (ImGui.SmallButton($"{_database.Find(crumb)?.Label ?? parts[i]}##crumb{i}")) _folder = crumb;   // 表示名があれば表示名
            dropToMove(crumb);   // v1.3 : 上のフォルダへ動かす
        }
    }

    private void drawFolder(string path)
    {
        var children = _database.Entries.Where(e => e.Kind == AssetKind.Folder && parentOf(e.Path) == path).OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase).ToList();
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (children.Count == 0) flags |= ImGuiTreeNodeFlags.Leaf;
        if (path == AssetDatabase.AssetsFolder) flags |= ImGuiTreeNodeFlags.DefaultOpen;
        if (_folder.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)) ImGui.SetNextItemOpen(true, ImGuiCond.Once);   // 今のフォルダまで開く
        if (path == _folder) flags |= ImGuiTreeNodeFlags.Selected;
        var renaming = _renaming == path;
        var entry = _database.Find(path);
        var open = ImGui.TreeNodeEx(renaming ? $"##{path}" : $"{entry?.Label ?? Path.GetFileName(path)}##{path}", flags);
        if (entry?.DisplayName != null && ImGui.IsItemHovered()) ImGui.SetTooltip($"{entry.DisplayName}\n{entry.Path}");   // 表示名の時は本当の名前も
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) { _folder = path; _search = ""; Select(_database.Find(path)); }
        if (path != AssetDatabase.AssetsFolder && entry != null) dragSource(entry);   // v1.3 : フォルダもドラッグで動かせる
        dropToMove(path);
        fileDropTarget(path);   // v1.6 : エクスプローラーからのドロップ
        if (path == AssetDatabase.AssetsFolder && ImGui.BeginPopupContextItem($"folder{path}"))   // Assets : 作るだけ (v1.1)
        {
            createMenu(path);
            if (ImGui.MenuItem("Audio Import Settings...")) OpenAudioImport?.Invoke(path);   // v4.6
            ImGui.EndPopup();
        }
        if (path != AssetDatabase.AssetsFolder && ImGui.BeginPopupContextItem($"folder{path}"))
        {
            createMenu(path);
            ImGui.Separator();
            if (ImGui.MenuItem("Rename", "F2") && _database.Find(path) is { } folder) BeginRename(folder);
            displayNameMenu(entry);
            if (ImGui.MenuItem("Audio Import Settings...")) OpenAudioImport?.Invoke(path);   // v4.6 : このフォルダーの音をまとめて
            if (ImGui.MenuItem("Show in Explorer")) Process.Start("explorer.exe", $"\"{_database.FullPath(path)}\"");
            ImGui.Separator();
            if (ImGui.MenuItem("Delete", "Del") && entry != null) RequestDelete(entry);
            ImGui.EndPopup();
        }
        if (renaming)
        {
            ImGui.SameLine();
            drawRenameField(ImGui.GetContentRegionAvail().X);
        }
        if (open)
        {
            foreach (var child in children) drawFolder(child.Path);
            ImGui.TreePop();
        }
    }

    private static string parentOf(string path)
    {
        var index = path.LastIndexOf('/');
        return index < 0 ? "" : path[..index];
    }

    private void drawItems()
    {
        IEnumerable<AssetEntry> items = _search.Length > 0
            ? _database.Entries.Where(e => e.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
                                           (e.DisplayName?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false))   // 表示名でも探す
            : _database.Entries.Where(e => parentOf(e.Path) == _folder);
        var list = items.OrderBy(e => e.Kind != AssetKind.Folder).ThenBy(e => e.Label, StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) { ImGui.TextDisabled(_search.Length > 0 ? "No match" : "(empty folder : drop files into Assets, or Import...)"); return; }

        var columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + 8) / (_tileSize + 8)));
        for (int i = 0; i < list.Count; i++)
        {
            if (i % columns != 0) ImGui.SameLine(0, 8);
            drawTile(list[i]);
        }
    }

    private unsafe void drawTile(AssetEntry entry)
    {
        ImGui.PushID(entry.Guid.ToString());
        ImGui.BeginGroup();
        var start = ImGui.GetCursorScreenPos();
        var size = new Vector2(_tileSize, _tileSize);
        var clicked = ImGui.InvisibleButton("tile", size + new Vector2(0, ImGui.GetTextLineHeight()));
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();

        // 背景 / 選んだ印
        var background = entry == _selected ? ImGui.GetColorU32(ImGuiCol.HeaderActive) : hovered ? ImGui.GetColorU32(ImGuiCol.HeaderHovered) : 0x20FFFFFFu;
        draw.AddRectFilled(start, start + size + new Vector2(0, ImGui.GetTextLineHeight()), background, 4.0f);
        if (entry.Kind == AssetKind.Texture && thumbnail(entry) is { } texture)
        {
            draw.AddImage((IntPtr)texture, start + new Vector2(6), start + size - new Vector2(6));
        }
        else
        {
            var (label, color) = iconOf(entry);
            draw.AddRectFilled(start + new Vector2(10), start + size - new Vector2(10), color, 6.0f);
            var textSize = ImGui.CalcTextSize(label);
            draw.AddText(start + (size - textSize) * 0.5f, 0xFFFFFFFF, label);
            // FBX (AN1) : 読めない / 中身が名前と合わない物は赤い枠と「!」
            if (fbxError(entry) is { } error)
            {
                draw.AddRect(start + new Vector2(8), start + size - new Vector2(8), 0xFF3030FFu, 6.0f, ImDrawFlags.None, 3.0f);
                draw.AddText(start + new Vector2(14, 12), 0xFF4040FFu, "!");
            }
        }
        if (entry.Kind == AssetKind.Sound) soundPlayButton(entry, start, clicked, hovered);   // v4.3 (SD3)
        if (clicked) Select(entry);
        // 右クリック (ED10)
        if (ImGui.BeginPopupContextItem("tile"))
        {
            Select(entry);
            createMenu(entry.Kind == AssetKind.Folder ? entry.Path : parentOf(entry.Path));   // v1.1 : フォルダならその中に
            ImGui.Separator();
            if (entry.Kind == AssetKind.Script && ImGui.MenuItem("Open")) OpenScript(entry.Path);
            if (entry.Kind is AssetKind.Shader or AssetKind.PostEffectShader && ImGui.MenuItem("Open")) OpenShaderFile(entry.Path);   // v8.3 : Visual Studio で .hlsl を開く
            // v2.4 : この画像 (1 コマ) からスプライトのアニメーションを作る (窓でシートを切る)
            // v7.5 ST1 : FBX のモデルをノードごとのエンティティで原点に置く (シーンへ Shift を押して落としても同じ)
            if (entry.Kind == AssetKind.FbxModel && ImGui.MenuItem("Place by Nodes")) PlaceByNodes?.Invoke(entry);
            if (entry.Kind == AssetKind.Texture && ImGui.MenuItem("Create Sprite Animation")) { _folder = parentOf(entry.Path); if (CreateSpriteAnimation(System.IO.Path.GetFileNameWithoutExtension(entry.Path), entry.Path) is { } sprite) OpenSpriteAnimation?.Invoke(sprite); }
            if (ImGui.MenuItem("Rename", "F2")) BeginRename(entry);
            displayNameMenu(entry);
            if (ImGui.MenuItem("Show in Explorer")) Process.Start("explorer.exe", entry.Kind == AssetKind.Folder ? $"\"{_database.FullPath(entry.Path)}\"" : $"/select,\"{_database.FullPath(entry.Path)}\"");
            ImGui.Separator();
            if (ImGui.MenuItem("Delete", "Del")) RequestDelete(entry);
            ImGui.EndPopup();
        }
        // 名前 (長ければ切る)。名前を書いている時は入力の欄 (ED10)
        if (_renaming == entry.Path)
        {
            var after = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(start + new Vector2(0, _tileSize - 2));
            drawRenameField(_tileSize);
            ImGui.SetCursorScreenPos(after);
        }
        else
        {
            var name = entry.Label;   // 表示名があれば表示名 (色を少し変えて、ファイルの名前と違うと分かるように)
            while (name.Length > 3 && ImGui.CalcTextSize(name).X > _tileSize) name = name[..^2];
            if (name != entry.Label) name = name[..^2] + "...";   // 「…」はフォントの字の範囲に無い
            var nameColor = entry.DisplayName != null ? 0xFFFFD890u : ImGui.GetColorU32(ImGuiCol.Text);
            draw.AddText(start + new Vector2((_tileSize - ImGui.CalcTextSize(name).X) * 0.5f, _tileSize), nameColor, name);
        }
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if (entry.Kind == AssetKind.Folder) { _folder = entry.Path; _search = ""; }
            else if (entry.Kind == AssetKind.Scene) _openScene(_database.FullPath(entry.Path));
            else if (entry.Kind == AssetKind.ShaderGraph) OpenShaderGraph?.Invoke(entry.Path);   // SH4
            else if (entry.Kind == AssetKind.Widget) OpenWidget?.Invoke(entry.Path);   // v1.7 : Widget Designer
            else if (entry.Kind == AssetKind.Collision) OpenCollision?.Invoke(entry.Path);   // v1.9 : コリジョンの窓
            else if (entry.Kind == AssetKind.BonePhysics) OpenBonePhysics?.Invoke(entry.Path);   // v6.6 BP4 : 揺れものの窓
            else if (entry.Kind == AssetKind.SpriteAnimation) OpenSpriteAnimation?.Invoke(entry.Path);   // v2.4
            else if (entry.Kind == AssetKind.Cutscene && entry.Path.EndsWith(Cutscene.Extension, StringComparison.OrdinalIgnoreCase)) OpenCutscene?.Invoke(entry.Path);   // v3.3
            else if (entry.Kind == AssetKind.AudioMixer) OpenAudioMixer?.Invoke(entry.Path);   // v4.4
            else if (entry.Kind == AssetKind.VisualEffect) OpenVisualEffect?.Invoke(entry.Path);   // v5.2 VX2
            else if (entry.Kind == AssetKind.VfxGraph) OpenVfxGraph?.Invoke(entry.Path);   // v5.5 VX5
            else if (entry.Kind is AssetKind.FbxModel or AssetKind.FbxSkeleton or AssetKind.FbxAnimation) OpenPreview?.Invoke(entry.Path);   // AN5
            else if (entry.Kind == AssetKind.Script) OpenScript(entry.Path);   // v1.1 : Visual Studio で sln と .cs を開く
            else if (entry.Kind is AssetKind.Shader or AssetKind.PostEffectShader) OpenShaderFile(entry.Path);   // v8.3 : Visual Studio で .hlsl / .posteffect.hlsl を開く
            else if (entry.Kind == AssetKind.Texture && ImageEditorManager.CanOpen(entry.Path)) OpenImage?.Invoke(entry.Path);   // v2.3 : 画像エディター (.dds は開かない)
            else if (EditorExtensions.ImporterFor(entry.Path) is { } importer)
            {
                try { importer.OnOpen(entry.Path, _database.FullPath(entry.Path)); }
                catch (Exception ex) { Console.WriteLine($"[Assets] {importer.GetType().Name}.OnOpen : {ex.Message}"); }
            }
        }
        // FBX のエラーも出す (AN1。以前はパスだけで、先に出した FBX のエラーを上書きしていた)
        if (hovered)
        {
            var tip = entry.DisplayName != null ? $"{entry.DisplayName}\n{entry.Path}" : entry.Path;   // 表示名の時は本当のパスも
            ImGui.SetTooltip(fbxError(entry) is { } fbxProblem ? $"{tip}\n{fbxProblem}" : tip);
        }

        // ドラッグ (v1.3 : フォルダも。以前はフォルダ以外だけ)。フォルダのタイルへ落とすと、その中へ動かす
        dragSource(entry);
        if (entry.Kind == AssetKind.Folder) dropToMove(entry.Path);
        ImGui.EndGroup();
        if (entry.Kind == AssetKind.Folder) fileDropTarget(entry.Path);   // v1.6 : エクスプローラーからのドロップ (タイル全体 = グループ)
        ImGui.PopID();
    }

    // v4.3 (SD3) : 音のファイルが変わった。試聴中なら止めて読み直す (読めなければ前のまま。理由は Console)
    private int reloadSound(string path)
    {
        if (SoundPreview.Current.IsValid && SoundPreview.Current.Path == path) SoundPreview.Stop();
        if (_engine.Assets.ReloadSound(path, out var error)) return 1;
        if (error != null) Console.WriteLine($"[Assets] Failed to reload {path} : {error}");
        return 0;
    }

    // v4.3 (SD3) : 音のタイルの ▶ / ■ (左下)。押すと試聴 / 止める
    private void soundPlayButton(AssetEntry entry, Vector2 start, bool clicked, bool hovered)
    {
        Sound sound = default;
        var loaded = _engine.Assets.IsSoundLoaded(entry.Path);
        if (loaded) { try { sound = _engine.Assets.LoadSound(entry.Path); } catch (Exception) { } }
        var playing = loaded && SoundPreview.IsPlayingSound(sound);
        if (!hovered && !playing) return;
        var size = MathF.Min(22.0f, _tileSize * 0.3f);
        var min = start + new Vector2(12, _tileSize - 12 - size);
        var max = min + new Vector2(size);
        var mouse = ImGui.GetMousePos();
        var over = hovered && mouse.X >= min.X && mouse.X < max.X && mouse.Y >= min.Y && mouse.Y < max.Y;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, over ? 0xFF505050u : 0xC0202020u, 4.0f);
        var pad = size * 0.28f;
        if (playing) draw.AddRectFilled(min + new Vector2(pad), max - new Vector2(pad), 0xFFFFFFFFu);
        else draw.AddTriangleFilled(min + new Vector2(pad, pad * 0.8f), new Vector2(max.X - pad * 0.8f, (min.Y + max.Y) * 0.5f), new Vector2(min.X + pad, max.Y - pad * 0.8f), 0xFFFFFFFFu);
        if (over) ImGui.SetTooltip(playing ? "Stop" : "Play");
        if (!clicked || !over) return;
        if (playing) { SoundPreview.Stop(); return; }
        try
        {
            sound = _engine.Assets.LoadSound(entry.Path);
            if (!SoundPreview.Play(sound)) Console.WriteLine($"[Assets] Cannot play {entry.Path} (no audio device?)");
        }
        catch (Exception ex) { Console.WriteLine($"[Assets] {ex.Message}"); }
    }

    private static (string Label, uint Color) iconOf(AssetEntry entry) =>
        entry.Kind != AssetKind.Folder && EditorExtensions.ImporterFor(entry.Path) is { } importer ? (importer.Label, importer.Color) : builtInIcon(entry);

    private static (string Label, uint Color) builtInIcon(AssetEntry entry) => entry.Kind switch
    {
        AssetKind.Folder   => ("Folder", 0xFF3C8CC8u),
        AssetKind.Model    => (Path.GetExtension(entry.Path).TrimStart('.').ToUpperInvariant(), 0xFF8C5A3Cu),
        AssetKind.Texture  => ("IMG", 0xFF5A5A5Au),
        AssetKind.Sound    => (Path.GetExtension(entry.Path).TrimStart('.').ToUpperInvariant(), 0xFF3CA05Au),   // v4.3 : WAV / OGG
        AssetKind.Scene    => ("Scene", 0xFF8C3C8Cu),
        AssetKind.Material => ("Mat", 0xFF3CA0A0u),
        AssetKind.Prefab   => ("Prefab", 0xFFE0A050u),
        AssetKind.Shader   => ("HLSL", 0xFF6040B0u),   // SH2
        AssetKind.Script   => ("C#", 0xFF9A3C68u),     // v1.1
        AssetKind.ShaderGraph => ("Graph", 0xFF8040C0u),   // SH4
        AssetKind.Widget   => ("Widget", 0xFF2F9AD8u),   // v1.7 : UI
        AssetKind.Collision => ("Collide", 0xFF30A060u),  // v1.9 : コリジョンアセット
        AssetKind.SpriteAnimation => ("Sprite", 0xFFC07030u),   // v2.4
        AssetKind.PostProcessProfile => ("PostFX", 0xFF3070D0u),   // v2.5
        AssetKind.AudioMixer => ("Mixer", 0xFFC09030u),   // v4.4
        AssetKind.SoundEvent => ("SndEvt", 0xFF50A040u),   // v4.5
        AssetKind.VisualEffect => ("VFX", 0xFF2080E0u),   // v5.1
        AssetKind.VfxGraph => ("VfxGr", 0xFF2060C0u),     // v5.5
        AssetKind.Sdf => ("SDF", 0xFF208090u),            // v5.6
        AssetKind.BonePhysics => ("BonePhy", 0xFF6090D0u),   // v6.3 BP1
        AssetKind.Live2DModel => ("Live2D", 0xFFB060E0u),   // v7.10 L2D3
        AssetKind.PostEffectShader => ("FX HLSL", 0xFF5050C0u),    // v2.5
        AssetKind.Cutscene => ("Cutscene", 0xFF2060D0u),   // v3.1
        AssetKind.UserData => ("Data", 0xFF9060C0u),   // v2.0 : UserData
        AssetKind.FbxModel     => ("FBX Mod", 0xFF5A7A2Au),   // AN1
        AssetKind.FbxSkeleton  => ("FBX Skl", 0xFF7A5A2Au),
        AssetKind.FbxAnimation => ("FBX Anm", 0xFF2A5A9Au),
        AssetKind.Other when entry.Path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) => ("FBX ?", 0xFF3030A0u),   // 種類の分からない .fbx
        _                  => (Path.GetExtension(entry.Path).TrimStart('.').ToUpperInvariant(), 0xFF404040u),
    };

    private unsafe void dragSource(AssetEntry entry)
    {
        if (!ImGui.BeginDragDropSource()) return;
        Dragged = entry;
        int dummy = 0;
        ImGui.SetDragDropPayload(Payload, (IntPtr)(&dummy), sizeof(int));
        ImGui.Text($"{entry.Label} ({entry.Kind})");
        ImGui.EndDragDropSource();
    }

    // 今の項目 (フォルダ) へ落とされたら、そこへ動かす (v1.3)。自分の中 / 今と同じフォルダへは落とせない
    private unsafe void dropToMove(string folder)
    {
        if (Dragged is not { } dragged || !CanMove(dragged.Path, folder) || !ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload(Payload);
        if (payload.NativePtr != null) MoveAsset(dragged.Path, folder);
        ImGui.EndDragDropTarget();
    }

    /// <summary>assetPath を folder へ動かせるか (自分の中 / 今いるフォルダ / Assets そのものは不可)</summary>
    public bool CanMove(string assetPath, string folder) =>
        assetPath != AssetDatabase.AssetsFolder && !parentOf(assetPath).Equals(folder, StringComparison.OrdinalIgnoreCase) &&
        !folder.Equals(assetPath, StringComparison.OrdinalIgnoreCase) && !folder.StartsWith(assetPath + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>アセットを folder へ動かす (v1.3。.meta も一緒)。戻り値 = 新しいパス (できなければ null。理由は Console)</summary>
    public string? MoveAsset(string assetPath, string folder)
    {
        try
        {
            var newPath = _database.Move(assetPath, folder);
            if (_folder.Equals(assetPath, StringComparison.OrdinalIgnoreCase) || _folder.StartsWith(assetPath + "/", StringComparison.OrdinalIgnoreCase))
                _folder = newPath + _folder[assetPath.Length..];
            Select(_database.Find(newPath));
            Console.WriteLine($"[Assets] Moved {assetPath} -> {newPath}");
            return newPath;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Cannot move {assetPath} : {ex.Message}");
            return null;
        }
    }

    // ドラッグで落とせる所が呼ぶ : 落とされたアセット (kind が合わなければ null)
    public static unsafe AssetEntry? AcceptDrop(params AssetKind[] kinds)
    {
        if (Dragged == null || !kinds.Contains(Dragged.Kind)) return null;
        var payload = ImGui.AcceptDragDropPayload(Payload);
        return payload.NativePtr != null ? Dragged : null;
    }

    // ---------------------------------------------------------------------
    // サムネイル : 別のスレッドで画像を読んで縮め、メインのスレッドで GPU のテクスチャにする
    // ---------------------------------------------------------------------

    private uint? thumbnail(AssetEntry entry)
    {
        if (_thumbnails.TryGetValue(entry.Guid, out var id)) return id == uint.MaxValue ? null : id;
        if (_requested.Add(entry.Guid))
        {
            var file = _database.FullPath(entry.Path);
            var guid = entry.Guid;
            Task.Run(() => _decoded.Enqueue(decode(guid, file)));
        }
        return null;
    }

    private static (Guid, int, int, byte[]?) decode(Guid guid, string file)
    {
        try
        {
            using var source = new Bitmap(file);
            var scale = Math.Min((float)ThumbnailSize / source.Width, (float)ThumbnailSize / source.Height);
            int width = Math.Max(1, (int)(source.Width * scale)), height = Math.Max(1, (int)(source.Height * scale));
            using var small = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(source, 0, 0, width, height);
            }
            var data = small.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++) System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width * 4, width * 4);
            small.UnlockBits(data);
            for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);   // BGRA → RGBA
            return (guid, width, height, pixels);
        }
        catch (Exception)
        {
            return (guid, 0, 0, null);   // 読めない形式 (DDS / TGA など) はアイコンで出す
        }
    }

    private void uploadThumbnails()
    {
        for (int i = 0; i < 4 && _decoded.TryDequeue(out var item); i++)
        {
            _thumbnails[item.Guid] = item.Pixels == null ? uint.MaxValue : _engine.Graphics.CreateUITexture(item.Width, item.Height, item.Pixels);
        }
    }

    // ---------------------------------------------------------------------
    // 持ってくる / フォルダを作る
    // ---------------------------------------------------------------------

    private void import()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Import assets", Multiselect = true,
            Filter = "Assets (*.obj;*.pmx;*.png;*.jpg;*.jpeg;*.wav;*.ogg)|*.obj;*.pmx;*.png;*.jpg;*.jpeg;*.wav;*.ogg|All files|*.*",
        };
        if (dialog.ShowDialog(_engine.Window) != DialogResult.OK) return;
        foreach (var file in dialog.FileNames)
        {
            try
            {
                var path = _database.Import(file, _folder);
                Console.WriteLine($"[Assets] Imported {file} -> {path}");
                Select(_database.Find(path));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Assets] Failed to import {file} : {ex.Message}");
            }
        }
    }

    // ---------------------------------------------------------------------
    // 名前を変える (ED10)。書くのは拡張子を除いた名前 (拡張子はそのまま)
    // ---------------------------------------------------------------------

    public void BeginRename(AssetEntry entry)
    {
        if (entry.Path == AssetDatabase.AssetsFolder) return;
        Select(entry);
        // タイルが見えるように、そのアセットのフォルダを出す (今のフォルダの木の欄で書く時はそのまま)
        if (entry.Kind != AssetKind.Folder || _folder != entry.Path) { _folder = parentOf(entry.Path); _search = ""; }
        _renaming    = entry.Path;
        _renamingDisplay = false;
        _renameText  = AssetDatabase.SplitName(entry.Name, entry.Kind == AssetKind.Folder).Stem;
        _renameFocus = true;
    }

    // ---------------------------------------------------------------------
    // 表示名 : Project に出す名前だけを変える (ファイル / フォルダの名前はそのまま。.meta の displayName)
    // ---------------------------------------------------------------------

    private void displayNameMenu(AssetEntry? entry)
    {
        if (entry == null || entry.Path == AssetDatabase.AssetsFolder) return;
        if (ImGui.MenuItem("Display Name...")) BeginDisplayName(entry);
        if (entry.DisplayName != null && ImGui.MenuItem($"Clear Display Name ({entry.Name})")) SetDisplayName(entry.Path, null);
    }

    /// <summary>表示名を書く欄を出す (Enter で決める / Esc でやめる / 空にすると表示名を消す)</summary>
    public void BeginDisplayName(AssetEntry entry)
    {
        BeginRename(entry);
        if (_renaming == null) return;
        _renamingDisplay = true;
        _renameText = entry.DisplayName ?? "";
    }

    /// <summary>表示名を変える (null / 空 = 消す)。戻り値 = できたか (できなければ理由は Console)</summary>
    public bool SetDisplayName(string assetPath, string? displayName)
    {
        try
        {
            var label = _database.SetDisplayName(assetPath, displayName);
            Select(_database.Find(assetPath));
            Console.WriteLine(label != null ? $"[Assets] Display name of {assetPath} : {label}" : $"[Assets] Display name of {assetPath} cleared");
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Cannot set the display name of {assetPath} : {ex.Message}");
            return false;
        }
    }

    public bool IsRenaming => _renaming != null;

    private void drawRenameField(float width)
    {
        ImGui.SetNextItemWidth(Math.Max(60.0f, width));
        if (_renameFocus) { ImGui.SetKeyboardFocusHere(); _renameFocus = false; }
        if (_renamingDisplay) ImGui.InputTextWithHint("##rename", "display name (empty = file name)", ref _renameText, 256, ImGuiInputTextFlags.AutoSelectAll);
        else ImGui.InputText("##rename", ref _renameText, 256, ImGuiInputTextFlags.AutoSelectAll);
        if (!ImGui.IsItemDeactivated()) return;
        var path = _renaming!;
        _renaming = null;
        var newScript = _newScript == path;
        _newScript = null;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) return;   // Enter / 外をクリック = 決める
        if (_renamingDisplay) SetDisplayName(path, _renameText);
        else if (Rename(path, _renameText) is { } renamed && newScript && renamed != path)
        {
            // 作ったばかりのスクリプト : 中の型の名前もファイルの名前に (雛形から書き換えていなければ。v1.1)
            if (ScriptEditor.RenameTemplate(_database.FullPath(renamed), Path.GetFileNameWithoutExtension(path), Path.GetFileNameWithoutExtension(renamed)))
                Console.WriteLine($"[Assets] {Path.GetFileName(renamed)} : the type is {ScriptEditor.ToTypeName(Path.GetFileNameWithoutExtension(renamed))}");
        }
    }

    /// <summary>アセットの名前を変える (.meta も一緒。Id は変わらない)。戻り値 = 新しいパス (できなければ null。理由は Console)</summary>
    public string? Rename(string assetPath, string newName)
    {
        try
        {
            var newPath = _database.Rename(assetPath, newName);
            // 今のフォルダ / 選んでいる物を新しいパスに
            if (_folder.Equals(assetPath, StringComparison.OrdinalIgnoreCase) || _folder.StartsWith(assetPath + "/", StringComparison.OrdinalIgnoreCase))
                _folder = newPath + _folder[assetPath.Length..];
            Select(_database.Find(newPath));
            return newPath;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Cannot rename {assetPath} : {ex.Message}");
            return null;
        }
    }

    /// <summary>v2.5 : 今のフォルダ (Create の作る所) を変える (確認用)</summary>
    internal void SelectFolder(string folder) => _folder = folder;

    public void Select(AssetEntry? entry)
    {
        _selected = entry;
        SelectionVersion++;
    }

    // 今のフォルダにシェーダー (.hlsl) の雛形を作って選ぶ (SH2)。書き方の例が入っている
    //   v1.5 : template で Unlit / PBR の雛形も選べる (Create > Shader > Unlit / PBR。書き方のヘルプをコメントで入れてある)
    public string? CreateShader(string name = "New Shader", string? template = null)
    {
        try
        {
            var path = $"{_folder}/{name}.hlsl";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}.hlsl";
            File.WriteAllText(_database.FullPath(path), template ?? ShaderTemplate, new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a shader : {ex.Message}");
            return null;
        }
    }

    // FBX のエラー (AN1。読み込んだ時の結果。ただの .fbx は名前の付け方を教える)
    private string? fbxError(AssetEntry entry)
    {
        if (entry.Kind == AssetKind.Other && entry.Path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            return "Name FBX files xxx.mod.fbx (model) / xxx.skl.fbx (skeleton) / xxx.anm.fbx (animation)";
        if (entry.Kind is not (AssetKind.FbxModel or AssetKind.FbxSkeleton or AssetKind.FbxAnimation)) return null;
        try { return _engine.Assets.LoadFbx(entry.Path).Error; }
        catch (IOException ex) { return ex.Message; }
    }

    // 自作の FBX のサンプルを Assets/Samples/Fbx に書く (AN1。Assets > Create FBX Samples)
    public List<string> CreateFbxSamples()
    {
        var folder = _database.FullPath(FbxSamples.Folder);
        var written = FbxSamples.WriteAll(folder);
        _database.Refresh();
        foreach (var name in written) _engine.Assets.ReloadFbx($"{FbxSamples.Folder}/{name}");
        _folder = FbxSamples.Folder;
        Console.WriteLine($"[Assets] Wrote {written.Count} FBX samples to {FbxSamples.Folder}");
        return written;
    }

    // v5.6 VX6 : 今のフォルダに SDF (.sdf.json) を作って選ぶ。model が無ければトーラス (Inspector で Model を替える)
    public string? CreateSdf(string name = "New SDF", string? model = null, string? folder = null)
    {
        try
        {
            folder ??= _folder;
            var path = $"{folder}/{name}.sdf.json";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{folder}/{name} {i}.sdf.json";
            var asset = new SdfAsset { Model = model ?? "builtin:Torus" };
            File.WriteAllText(_database.FullPath(path), asset.ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create an SDF : {ex.Message}");
            return null;
        }
    }

    // v5.5 VX5 : 今のフォルダに VFX のグラフ (.vfxgraph.json) を作って選ぶ。Update の Force に「エミッターへ引く力」
    public string? CreateVfxGraph(string name = "New VFX Graph")
    {
        try
        {
            var path = $"{_folder}/{name}{VfxGraph.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{VfxGraph.Extension}";
            File.WriteAllText(_database.FullPath(path), VfxGraph.CreateDefault().ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a VFX graph : {ex.Message}");
            return null;
        }
    }

    // 今のフォルダにシェーダーグラフ (.shadergraph.json) を作って選ぶ (SH4)。出力と色 / 粗さのパラメーターが繋がった物
    public string? CreateShaderGraph(string name = "New Shader Graph")
    {
        try
        {
            var path = $"{_folder}/{name}{ShaderGraph.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{ShaderGraph.Extension}";
            File.WriteAllText(_database.FullPath(path), ShaderGraph.CreateDefault().ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a shader graph : {ex.Message}");
            return null;
        }
    }

    // 今のフォルダに揺れもののアセット (.bonephysics.json) を作って選ぶ (v6.6 BP4)。髪 / スカート / リボンのグループ、鎖は空
    public string? CreateBonePhysicsAsset(string name = "New Bone Physics")
    {
        try
        {
            var path = $"{_folder}/{name}{BonePhysicsAsset.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{BonePhysicsAsset.Extension}";
            _engine.Assets.NoteOwnWrite(_database.FullPath(path));   // すぐ窓で変えた中身を、作った時のファイルの見張りで読み直さない
            File.WriteAllText(_database.FullPath(path), BonePhysicsAsset.DefaultJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a bone physics asset : {ex.Message}");
            return null;
        }
    }

    // 今のフォルダにコリジョンアセット (.collision.json) を作って選ぶ (v1.9)。箱 1 つ (ID 1)
    public string? CreateCollisionAsset(string name = "New Collision")
    {
        try
        {
            var path = $"{_folder}/{name}{CollisionAsset.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{CollisionAsset.Extension}";
            File.WriteAllText(_database.FullPath(path), CollisionAsset.DefaultJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a collision asset : {ex.Message}");
            return null;
        }
    }

    /// <summary>今のフォルダにスプライトのアニメーション (.spriteanim.json) を作って選ぶ (v2.4)。image があればそれを 1 コマ目に</summary>
    /// <summary>v2.5 : 今のフォルダにポストプロセスのプロファイル (空) を作って選ぶ。戻り値 = パス</summary>
    public string? CreatePostProcessProfile(string name = "New Post Process Profile")
    {
        try
        {
            var path = $"{_folder}/{name}{PostProcessProfile.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{PostProcessProfile.Extension}";
            var profile = new PostProcessProfile { };
            _engine.Assets.NoteOwnWrite(_database.FullPath(path));
            File.WriteAllText(_database.FullPath(path), profile.ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a post process profile : {ex.Message}");
            return null;
        }
    }

    // v2.5 : ポストエフェクトのシェーダーの雛形 (色を変えて、画面の端を波打たせる)
    public const string PostEffectShaderTemplate =
        "// ポストエフェクト (v2.5)。プロファイルの Add Effect > Project に出る\n" +
        "// @posteffect \"Project/Wave Tint\"\n" +
        "// @point beforeTonemap\n" +
        "// @order 500\n" +
        "// @param float Strength 0.5 range(0, 1)\n" +
        "// @param color Tint (1, 0.85, 0.7, 1)\n" +
        "// @param float Wave 0 range(0, 1)\n" +
        "\n" +
        "float4 PostEffect(PostEffectInput IN)\n" +
        "{\n" +
        "    // 波 : 時間で横にずらして読む\n" +
        "    float2 uv = IN.UV + float2(sin(IN.UV.y * 40.0 + IN.Time * 3.0), 0.0) * Wave * 0.005;\n" +
        "    float4 color = SampleSource(uv);\n" +
        "    color.rgb = lerp(color.rgb, color.rgb * Tint.rgb, Strength);\n" +
        "    return color;\n" +
        "}\n";

    /// <summary>v2.5 : 今のフォルダにポストエフェクトのシェーダー (.posteffect.hlsl) の雛形を作って選ぶ。戻り値 = パス</summary>
    public string? CreatePostEffectShader(string name = "New Post Effect", string? text = null)
    {
        try
        {
            var path = $"{_folder}/{name}{ShaderPostEffect.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{ShaderPostEffect.Extension}";
            File.WriteAllText(_database.FullPath(path), text ?? PostEffectShaderTemplate, new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a post effect shader : {ex.Message}");
            return null;
        }
    }

    /// <summary>v3.3 : 空のカットシーン (10 秒 / 30 fps / 全体のトラックに Camera Cuts と Events) を今のフォルダに作る。戻り値 = パス</summary>
    /// <summary>フォルダを決めてカットシーンを作る (Inspector の Create a cutscene)</summary>
    public string? CreateCutsceneIn(string folder, string name)
    {
        _folder = folder;
        return CreateCutscene(name);
    }

    public string? CreateCutscene(string name = "New Cutscene")
    {
        try
        {
            var path = $"{_folder}/{name}{Cutscene.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{Cutscene.Extension}";
            var asset = new Cutscene(10, 30);
            asset.AddCameraCutTrack();
            asset.AddEventTrack();
            _engine.Assets.NoteOwnWrite(_database.FullPath(path));
            File.WriteAllText(_database.FullPath(path), asset.ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a cutscene : {ex.Message}");
            return null;
        }
    }

    /// <summary>v4.4 : ミキサーを作る (中身は既定のバス。source があればその写し)。戻り値 = パス</summary>
    public string? CreateAudioMixer(string name = "New Audio Mixer", AudioMixer? source = null, string? folder = null)
    {
        try
        {
            folder ??= _folder;   // 渡した時は、そのフォルダーに作るだけ (Project の今のフォルダーは変えない)
            var path = $"{folder}/{name}{AudioMixer.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{folder}/{name} {i}{AudioMixer.Extension}";
            var asset = source?.Clone() ?? AudioMixer.CreateDefault();
            _engine.Assets.NoteOwnWrite(_database.FullPath(path));
            File.WriteAllText(_database.FullPath(path), asset.ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create an audio mixer : {ex.Message}");
            return null;
        }
    }

    /// <summary>v4.5 : 音のイベントを作る (sounds があればそれを中の音に。Random)。戻り値 = パス</summary>
    public string? CreateSoundEvent(string name = "New Sound Event", IEnumerable<string>? sounds = null, string? folder = null)
    {
        try
        {
            folder ??= _folder;
            var path = $"{folder}/{name}{SoundEvent.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{folder}/{name} {i}{SoundEvent.Extension}";
            var asset = new SoundEvent();
            if (sounds != null) foreach (var sound in sounds) asset.Entries.Add(new SoundEventEntry { Sound = sound });
            if (asset.Entries.Count == 1) asset.Mode = SoundEventMode.Single;
            _engine.Assets.NoteOwnWrite(_database.FullPath(path));
            File.WriteAllText(_database.FullPath(path), asset.ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a sound event : {ex.Message}");
            return null;
        }
    }

    /// <summary>v5.1 VX1 : VFX のアセットを作る (既定の火花)。戻り値 = パス</summary>
    public string? CreateVisualEffect(string name = "New Visual Effect", string? folder = null)
    {
        try
        {
            folder ??= _folder;
            var path = $"{folder}/{name}{VisualEffectAsset.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{folder}/{name} {i}{VisualEffectAsset.Extension}";
            _engine.Assets.NoteOwnWrite(_database.FullPath(path));
            File.WriteAllText(_database.FullPath(path), VisualEffectAsset.CreateDefault().ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a visual effect : {ex.Message}");
            return null;
        }
    }

    public string? CreateSpriteAnimation(string name = "New Sprite Animation", string? image = null)
    {
        try
        {
            const string Extension = ".spriteanim.json";
            var path = $"{_folder}/{name}{Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{Extension}";
            var asset = new SpriteAnimation(path);
            if (!string.IsNullOrEmpty(image)) asset.Frames.Add(new SpriteFrame { Image = image });
            _engine.Assets.NoteOwnWrite(_database.FullPath(path));   // 開いてすぐ変えた物が、ファイルの見張りの読み直しで消えないように
            File.WriteAllText(_database.FullPath(path), asset.ToJson(), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a sprite animation : {ex.Message}");
            return null;
        }
    }

    // 今のフォルダに Widget (.widget.json) を作って選ぶ (v1.7)。一番上は CanvasPanel
    public string? CreateWidget(string name = "New Widget")
    {
        try
        {
            var path = $"{_folder}/{name}{WidgetAsset.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{WidgetAsset.Extension}";
            var root = new UCanvasPanel { Name = "Root" };
            File.WriteAllText(_database.FullPath(path), WidgetSerializer.Save(root, WidgetAsset.DefaultDesignSize), new System.Text.UTF8Encoding(false));
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a widget : {ex.Message}");
            return null;
        }
    }

    // v1.5 : Unlit の雛形 (ライトを使わず、色 × テクスチャをそのまま出す)
    public const string UnlitShaderTemplate = """
        // ==========================================================================
        // Unlit シェーダー (ライトも影も使わず、色 × テクスチャをそのまま出す。UI 風の物 / 光る物 / 背景など)
        //
        //   使い方 : マテリアルの Shader にこのファイルを入れる (インスペクターのマテリアル)。保存するとコンパイルし直す
        //            コンパイルのエラーは Console に「ファイル(行)」で出る (前にコンパイルできた物で描き続ける)
        //   影     : 影を落とす / 受けるかは、物の MeshRenderer の Cast Shadows / Receive Shadows で物ごとに選ぶ
        //            (シェーダーには何も書かなくてよい。Lit() は Receive Shadows を切った物では影を読まない)
        //
        //   ---- 書き方 (行の始めが // @ の行がエンジンへの指示。下の - @ の行は説明なので効かない) ----
        //   - @queue  opaque | transparent                         描く順番 (transparent は不透明の物の後に、遠い順)
        //   - @blend  opaque | alpha | additive | premultiplied    重ね方 (transparent の既定は alpha)
        //   - @cull   back | front | none                          消す面 (none = 両面を描く)
        //   - @zwrite on | off                                     深度を書くか (既定 : opaque は on / transparent は off)
        //   - @depth  test | read                                  read : SceneDepth(uv) / SceneWorldPosition(uv) でシーンの深度を読む (雲など)
        //   - @param  float | color | vector | texture | texture3d  名前  既定の値  range(最小, 最大)
        //           例 : // @param float Speed 1 range(0, 4)    // @param color Tint (1, 0.5, 0.2, 1)    // @param texture Noise white
        //           インスペクターのマテリアルに出る。シェーダーでは名前でそのまま使う (テクスチャは 名前.Sample(g_Sampler, uv))
        //
        //   ---- Surface(IN) : 1 ピクセルの色 (線形の HDR) と不透明度を返す ----
        //   IN.UV / IN.Color (頂点の色) / IN.WorldPosition / IN.LocalPosition / IN.Normal (カメラ側を向いたワールドの法線)
        //   IN.ViewDirection (カメラ → 点) / IN.CameraPosition / IN.ScreenUV / IN.Time (秒) / IN.LocalToWorld / IN.WorldToLocal
        //   ToLinear(c)  : sRGB → 線形 (色のパラメーターとテクスチャの色は sRGB なので、計算の前に線形にする)
        //   Lit(albedo, normal, position, metallic, roughness) : シーンと同じライティング (ライト / 環境光 / 影)
        //   MainLight(out direction, out color) : 一番目の平行光源 (光の進む向き / 色 × 強さ)。無ければ false
        //   g_Sampler (線形・繰り返し) / g_LinearClamp (線形・端で止める)
        // ==========================================================================
        // @queue opaque
        // @param color   BaseColor   (1, 1, 1, 1)
        // @param texture MainTexture white
        // @param float   Intensity   1 range(0, 8)
        float4 Surface(SurfaceInput IN)
        {
            float4 texel = MainTexture.Sample(g_Sampler, IN.UV);
            float3 color = ToLinear(BaseColor.rgb * texel.rgb) * Intensity;   // 明るさを 1 より上げると、トーンマップの前の HDR で光って見える
            return float4(color, BaseColor.a * texel.a);                      // 不透明度は @queue transparent の時に使われる
        }
        """;

    // v1.5 : PBR の雛形 (シーンと同じ物理ベースのライティング)
    public const string PbrShaderTemplate = """
        // ==========================================================================
        // PBR シェーダー (シーンと同じ物理ベースのライティング : 平行光源 / 点光源 / 環境光 / 影)
        //   金属らしさ (Metallic 0 = 非金属 / 1 = 金属) と粗さ (Roughness 0 = つるつる / 1 = ざらざら) で光り方を決める
        //
        //   使い方 : マテリアルの Shader にこのファイルを入れる (インスペクターのマテリアル)。保存するとコンパイルし直す
        //            コンパイルのエラーは Console に「ファイル(行)」で出る (前にコンパイルできた物で描き続ける)
        //   影     : 影を落とす / 受けるかは、物の MeshRenderer の Cast Shadows / Receive Shadows で物ごとに選ぶ
        //            (シェーダーには何も書かなくてよい。Lit() は Receive Shadows を切った物では影を読まない)
        //
        //   ---- 書き方 (行の始めが // @ の行がエンジンへの指示。下の - @ の行は説明なので効かない) ----
        //   - @queue  opaque | transparent                         描く順番 (transparent は不透明の物の後に、遠い順)
        //   - @blend  opaque | alpha | additive | premultiplied    重ね方 (transparent の既定は alpha)
        //   - @cull   back | front | none                          消す面 (none = 両面を描く)
        //   - @zwrite on | off                                     深度を書くか (既定 : opaque は on / transparent は off)
        //   - @depth  test | read                                  read : SceneDepth(uv) / SceneWorldPosition(uv) でシーンの深度を読む (雲など)
        //   - @param  float | color | vector | texture | texture3d  名前  既定の値  range(最小, 最大)
        //           例 : // @param float Speed 1 range(0, 4)    // @param color Tint (1, 0.5, 0.2, 1)    // @param texture Noise white
        //           インスペクターのマテリアルに出る。シェーダーでは名前でそのまま使う (テクスチャは 名前.Sample(g_Sampler, uv))
        //
        //   ---- Surface(IN) : 1 ピクセルの色 (線形の HDR) と不透明度を返す ----
        //   IN.UV / IN.Color (頂点の色) / IN.WorldPosition / IN.LocalPosition / IN.Normal (カメラ側を向いたワールドの法線)
        //   IN.ViewDirection (カメラ → 点) / IN.CameraPosition / IN.ScreenUV / IN.Time (秒) / IN.LocalToWorld / IN.WorldToLocal
        //   ToLinear(c)  : sRGB → 線形 (色のパラメーターとテクスチャの色は sRGB なので、計算の前に線形にする)
        //   Lit(albedo, normal, position, metallic, roughness) : シーンと同じライティング (ライト / 環境光 / 影)
        //   MainLight(out direction, out color) : 一番目の平行光源 (光の進む向き / 色 × 強さ)。無ければ false
        //   g_Sampler (線形・繰り返し) / g_LinearClamp (線形・端で止める)
        // ==========================================================================
        // @queue opaque
        // @param color   BaseColor         (1, 1, 1, 1)
        // @param texture MainTexture       white
        // @param float   Metallic          0   range(0, 1)
        // @param float   Roughness         0.5 range(0.02, 1)
        // @param color   EmissionColor     (0, 0, 0, 1)
        // @param float   EmissionIntensity 0   range(0, 8)
        float4 Surface(SurfaceInput IN)
        {
            float4 texel  = MainTexture.Sample(g_Sampler, IN.UV);
            float3 albedo = ToLinear(BaseColor.rgb * texel.rgb);
            // ライト / 環境光 / 影 (影は物の MeshRenderer の Receive Shadows を切ると読まない)
            float3 color  = Lit(albedo, IN.Normal, IN.WorldPosition, Metallic, Roughness);
            color += ToLinear(EmissionColor.rgb) * EmissionIntensity;   // 自分で光る分 (ライトに関係なく足す)
            return float4(color, 1.0f);
        }
        """;

    public const string ShaderTemplate = """
        // ==========================================================================
        // 自分のシェーダー (マテリアルの Shader に入れて使う。保存するとコンパイルし直す)
        //   - @queue opaque | transparent / @blend opaque | alpha | additive | premultiplied / @cull back | front | none / @zwrite on | off
        //   - @param float | color | vector | texture | texture3d  名前  既定の値  range(最小, 最大)
        //   IN : WorldPosition / LocalPosition / Normal / ViewDirection / CameraPosition / UV / Color / ScreenUV / Time / LocalToWorld / WorldToLocal
        //   Lit(albedo, normal, position, metallic, roughness) : シーンと同じライティング (戻り値は線形の色)
        // ==========================================================================
        // @queue opaque
        // @param color   BaseColor  (0.8, 0.5, 0.3, 1)
        // @param texture MainTexture white
        // @param float   Roughness  0.6 range(0.02, 1)
        // @param float   Pulse      0   range(0, 2)
        float4 Surface(SurfaceInput IN)
        {
            float4 texel  = MainTexture.Sample(g_Sampler, IN.UV);
            float3 albedo = ToLinear(BaseColor.rgb * texel.rgb);
            float3 color  = Lit(albedo, IN.Normal, IN.WorldPosition, 0.0f, Roughness);
            color += albedo * Pulse * (0.5f + 0.5f * sin(IN.Time * 3.0f));   // 光る (放射)
            return float4(color, 1.0f);
        }
        """;

    // 今のフォルダにマテリアルを作って選ぶ
    public Material? CreateMaterial()
    {
        try
        {
            var material = _engine.Assets.CreateMaterialAsset(_folder);
            Select(_database.Find(material.Path));
            Console.WriteLine($"[Assets] Created {material.Path}");
            return material;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Assets] Failed to create a material : {ex.Message}");
            return null;
        }
    }

    private void newFolder()
    {
        var name = "New Folder";
        for (int i = 1; Directory.Exists(_database.FullPath($"{_folder}/{name}")); i++) name = $"New Folder {i}";
        Directory.CreateDirectory(_database.FullPath($"{_folder}/{name}"));
        _database.Refresh();
        if (_database.Find($"{_folder}/{name}") is { } created) BeginRename(created);   // v1.1 : すぐ名前を書く
    }

    // ---------------------------------------------------------------------
    // 右クリック > Create (v1.1)。folder に作る (今のフォルダもそこにする)
    // ---------------------------------------------------------------------
    private void createMenu(string folder)
    {
        if (!ImGui.BeginMenu("Create")) return;
        if (ImGui.MenuItem("Folder")) { _folder = folder; newFolder(); }
        if (ImGui.BeginMenu("Scripts"))
        {
            if (ImGui.MenuItem("Behaviour")) { _folder = folder; CreateBehaviour(); }
            ImGui.EndMenu();
        }
        ImGui.Separator();
        if (ImGui.MenuItem("Material")) { _folder = folder; CreateMaterial(); }
        if (ImGui.BeginMenu("Shader"))   // v1.5 : 雛形を選ぶ (以前は例の 1 つだけ)
        {
            if (ImGui.MenuItem("Unlit Shader")) { _folder = folder; CreateShader("New Unlit Shader", UnlitShaderTemplate); }
            if (ImGui.MenuItem("PBR Shader"))   { _folder = folder; CreateShader("New PBR Shader", PbrShaderTemplate); }
            if (ImGui.MenuItem("Example (Pulse)")) { _folder = folder; CreateShader(); }
            ImGui.EndMenu();
        }
        if (ImGui.MenuItem("Shader Graph")) { _folder = folder; if (CreateShaderGraph() is { } graph) OpenShaderGraph?.Invoke(graph); }
        ImGui.Separator();
        if (ImGui.MenuItem("Widget")) { _folder = folder; if (CreateWidget() is { } widget) OpenWidget?.Invoke(widget); }   // v1.7 : UI
        if (ImGui.MenuItem("Collision Asset")) { _folder = folder; if (CreateCollisionAsset() is { } collision) OpenCollision?.Invoke(collision); }   // v1.9
        if (ImGui.MenuItem("Bone Physics")) { _folder = folder; if (CreateBonePhysicsAsset() is { } bonePhysics) OpenBonePhysics?.Invoke(bonePhysics); }   // v6.6 BP4
        if (ImGui.MenuItem("Sprite Animation")) { _folder = folder; if (CreateSpriteAnimation() is { } sprite) OpenSpriteAnimation?.Invoke(sprite); }   // v2.4
        if (ImGui.MenuItem("Cutscene")) { _folder = folder; if (CreateCutscene() is { } cutscene) OpenCutscene?.Invoke(cutscene); }   // v3.3
        if (ImGui.MenuItem("Audio Mixer")) { _folder = folder; if (CreateAudioMixer() is { } mixer) OpenAudioMixer?.Invoke(mixer); }   // v4.4
        if (ImGui.MenuItem("Sound Event"))   // v4.5 : 選んでいる音があれば、それを中の音に
        {
            _folder = folder;
            var selectedSound = Selected is { Kind: AssetKind.Sound } s ? new[] { s.Path } : null;
            CreateSoundEvent(selectedSound != null ? Path.GetFileNameWithoutExtension(selectedSound[0]) : "New Sound Event", selectedSound);
        }
        if (ImGui.MenuItem("Visual Effect")) { _folder = folder; CreateVisualEffect(); }   // v5.1 VX1
        if (ImGui.MenuItem("VFX Graph")) { _folder = folder; if (CreateVfxGraph() is { } vfxGraph) OpenVfxGraph?.Invoke(vfxGraph); }   // v5.5 VX5
        if (ImGui.MenuItem("SDF (VFX Collision)"))   // v5.6 VX6 : 選んでいるモデルがあれば、その形から
        {
            _folder = folder;
            var model = Selected is { Kind: AssetKind.Model or AssetKind.FbxModel } m ? m.Path : null;
            CreateSdf(model != null ? Path.GetFileNameWithoutExtension(model).Replace(".mod", "") : "New SDF", model);
        }
        ImGui.Separator();
        if (ImGui.MenuItem("Post Process Profile")) { _folder = folder; CreatePostProcessProfile(); }   // v2.5
        if (ImGui.MenuItem("Post Effect Shader"))   { _folder = folder; CreatePostEffectShader(); }     // v2.5
        // v2.0 UD2 : UserData (ゲームのコードの UserData の派生クラス。[UserData(Menu = "A/B")] の / で入れ子のメニュー)
        if (ImGui.BeginMenu("UserData"))
        {
            var types = UserDataTypes.Known();
            if (types.Count == 0) ImGui.TextDisabled("No UserData classes yet (write  public sealed class X : UserData  in Scripts)");
            else drawUserDataMenu(types.Select(t => (UserDataTypes.MenuOf(t).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), t)).ToList(), 0, folder);
            ImGui.EndMenu();
        }
        ImGui.EndMenu();
    }

    // UserData の作るメニュー (Menu の / ごとに入れ子)。depth = 今の段
    private void drawUserDataMenu(List<(string[] Parts, Type Type)> items, int depth, string folder)
    {
        foreach (var group in items.GroupBy(i => i.Parts.Length > depth + 1 ? i.Parts[depth] : null).OrderBy(g => g.Key == null).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            if (group.Key == null)
            {
                foreach (var (parts, type) in group.OrderBy(i => i.Parts.Length > depth ? i.Parts[depth] : i.Type.Name, StringComparer.Ordinal))
                {
                    var name = parts.Length > depth ? parts[depth] : type.Name;
                    if (ImGui.MenuItem($"{name}##{type.FullName}")) { _folder = folder; CreateUserData(type); }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(type.FullName);
                }
            }
            else if (ImGui.BeginMenu(group.Key))
            {
                drawUserDataMenu(group.ToList(), depth + 1, folder);
                ImGui.EndMenu();
            }
        }
    }

    /// <summary>今のフォルダに type の UserData (.userdata.json。フィールドは型の既定の値) を作って選ぶ (v2.0 UD2)。戻り値 = パス</summary>
    public string? CreateUserData(Type type, string? name = null)
    {
        try
        {
            name ??= UserDataTypes.FileNameOf(type);
            var path = $"{_folder}/{name}{UserDataFile.Extension}";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name} {i}{UserDataFile.Extension}";
            if (Activator.CreateInstance(type) is not UserData data) return null;
            _engine.Assets.SaveUserData(data, path);
            _database.Refresh();
            Select(_database.Find(path));
            Console.WriteLine($"[Assets] Created {path} ({type.Name})");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MissingMethodException or InvalidOperationException or System.Reflection.TargetInvocationException)
        {
            Console.WriteLine($"[Assets] Failed to create {type.Name} : {(ex is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner.Message : ex.Message)}");
            return null;
        }
    }

    /// <summary>
    /// 今のフォルダに Behaviour (コンポーネント + System) のスクリプトを作り、名前を書く欄にする (v1.1)。
    /// 名前を決めると中の型の名前も変わる。戻り値 = アセットのパス (できなければ null)
    /// </summary>
    public string? CreateBehaviour(string name = ScriptEditor.DefaultBehaviourName, bool rename = true)
    {
        try
        {
            var path = $"{_folder}/{name}.cs";
            for (int i = 1; File.Exists(_database.FullPath(path)); i++) path = $"{_folder}/{name}{i}.cs";
            ScriptEditor.WriteScript(_database.FullPath(path), ScriptEditor.BehaviourTemplate(ScriptEditor.ToTypeName(Path.GetFileNameWithoutExtension(path))));
            _database.Refresh();
            Console.WriteLine($"[Assets] Created {path}");
            if (_database.Find(path) is { } entry)
            {
                Select(entry);
                if (rename) { BeginRename(entry); _newScript = path; }
            }
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Assets] Failed to create a script : {ex.Message}");
            return null;
        }
    }

    /// <summary>確認用 : 今のフォルダを folder にする (右クリック > Create はそのフォルダに作る)</summary>
    public void CreateFolderForTest(string folder) { _folder = folder; _search = ""; }

    /// <summary>スクリプトを外のエディター (Visual Studio) で開く (sln も作る。v1.1)</summary>
    public void OpenScript(string assetPath)
    {
        var how = ScriptEditor.Open(_database.ProjectRoot, _database.FullPath(assetPath));
        Console.WriteLine($"[Scripts] {how}");
    }

    /// <summary>シェーダー (.hlsl / .posteffect.hlsl) を外のエディター (Visual Studio) で開く (v8.3)</summary>
    public void OpenShaderFile(string assetPath)
    {
        var how = ScriptEditor.OpenFile(_database.FullPath(assetPath));
        Console.WriteLine($"[Shaders] {how}");
    }

    /// <summary>消すか聞く窓を出す (v1.1。Assets は消せない)</summary>
    public void RequestDelete(AssetEntry entry)
    {
        if (entry.Path == AssetDatabase.AssetsFolder) return;
        PendingDelete = entry.Path;
        _openDeletePopup = true;
    }

    private void drawDeletePopup()
    {
        if (_openDeletePopup) { ImGui.OpenPopup("Delete Asset"); _openDeletePopup = false; }
        if (!ImGui.BeginPopupModal("Delete Asset", ImGuiWindowFlags.AlwaysAutoResize)) return;
        var path = PendingDelete ?? "";
        var entry = _database.Find(path);
        var inside = entry?.Kind == AssetKind.Folder ? _database.Entries.Count(e => e.Path.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)) : 0;
        ImGui.Text($"Delete {entry?.Label ?? path}?");
        ImGui.TextDisabled(path);
        if (inside > 0) ImGui.Text($"The folder and the {inside} assets in it are deleted.");
        ImGui.Text("The files go to the Recycle Bin (with their .meta).");
        ImGui.Spacing();
        if (ImGui.Button("Delete", new Vector2(110, 0)) || ImGui.IsKeyPressed(ImGuiKey.Enter))
        {
            DeleteAsset(path);
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(110, 0)) || ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            PendingDelete = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    /// <summary>アセットを消す (確かめない。ごみ箱へ。.meta も)。戻り値 = できたか (できなければ理由は Console)</summary>
    public bool DeleteAsset(string assetPath, bool toRecycleBin = true)
    {
        PendingDelete = null;
        try
        {
            var count = _database.Delete(assetPath, toRecycleBin);
            bool under(string? p) => p != null && (p.Equals(assetPath, StringComparison.OrdinalIgnoreCase) || p.StartsWith(assetPath + "/", StringComparison.OrdinalIgnoreCase));
            if (under(_selected?.Path)) Select(null);
            if (under(_folder)) _folder = parentOf(assetPath);
            if (under(_renaming)) _renaming = null;
            Console.WriteLine($"[Assets] Deleted {assetPath}{(count > 1 ? $" ({count} assets)" : "")}{(toRecycleBin ? " (Recycle Bin)" : "")}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            Console.WriteLine($"[Assets] Cannot delete {assetPath} : {ex.Message}");
            return false;
        }
    }
}
