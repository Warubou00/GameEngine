using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// シーンを変える操作と、再生 / 停止 (ED4)。変える操作はすべて UndoStack に積む
// ==========================================================================
internal sealed partial class EditorApp
{
    public UndoStack UndoHistory => _undo;
    public Engine Engine => _engine;
    internal ImGuiBackend ImGuiHost => _imgui;   // v2.1 : 確認 (窓の並びの ini)
    public string? PlaySnapshot => _playSnapshot;
    public bool IsPlaying => _playing;
    public bool IsPaused  => _paused;
    public AssetDatabase Database => _database;
    public bool IsDirty   => _undo.State != _savedState;   // 保存していない変更があるか

    public void Undo()
    {
        if (_playing) return;
        _undo.Undo(World, _engine.Assets);
        syncSubScenes();   // v1.14 S3 : 戻った持ち主のサブシーンを読む
        reselect();
    }

    public void Redo()
    {
        if (_playing) return;
        _undo.Redo(World, _engine.Assets);
        syncSubScenes();   // v1.14 S3
        reselect();
    }

    // 空のエンティティ (Transform だけ) を作る。parent があればその子に
    public Entity CreateEntity(Entity parent)
    {
        if (World.IsAlive(parent) && refuseReadOnly(parent, "add a child to")) parent = Entity.Null;   // v1.14 S3
        var entity = World.CreateEntity("Entity");
        World.Add(entity, new Transform { Parent = World.IsAlive(parent) && World.Has<Transform>(parent) ? parent : Entity.Null });
        Selected = entity;
        _undo.Record(new EntitiesEdit("Create Entity", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }

    /// <summary>
    /// プリミティブを置く (SH1。GameObject > 3D Object)。形に合うコライダーも付ける (円錐 / トーラスはメッシュ = 動かない物用)。元に戻せる
    /// parent があればその子に (親の位置)、無ければエディターのカメラの 5 m 前
    /// </summary>
    public Entity CreatePrimitive(PrimitiveShape shape, Entity parent)
    {
        Model model;
        try { model = _engine.Assets.LoadPrimitive(shape); }
        catch (Exception ex) { Console.WriteLine($"[Editor] {ex.Message}"); return Entity.Null; }
        var entity = World.CreateEntity(shape.ToString());
        var hasParent = World.IsAlive(parent) && World.Has<Transform>(parent);
        var transform = hasParent ? new Transform { Parent = parent } : new Transform(_cameraPosition + Vector3.Transform(Vector3.UnitZ, cameraRotation) * 5.0f);
        World.Add(entity, transform);
        World.Add(entity, new MeshRenderer(model));
        if (Primitives.ColliderFor(shape, _engine.Assets, model) is { } collider) World.Add(entity, collider);
        Selected = entity;
        _undo.Record(new EntitiesEdit($"Create {shape}", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }

    // モデルのアセットを置く (ED5)。position はワールドの位置。parent があればその子に
    public Entity PlaceModel(AssetEntry asset, Vector3 position, Entity parent)
    {
        Model model;
        try { model = _engine.Assets.LoadModel(asset.Path); }
        catch (Exception ex) { Console.WriteLine($"[Editor] {ex.Message}"); return Entity.Null; }
        var entity = World.CreateEntity(AssetDatabase.SplitName(asset.Name, false).Stem);   // AN2 : Arm.mod.fbx → Arm (以前は拡張子を 1 つだけ外していた)
        var transform = new Transform(position);
        if (World.IsAlive(parent) && World.Has<Transform>(parent) && Matrix4x4.Invert(Hierarchy.GetWorldMatrix(World, parent), out var inverse))
        {
            transform.Parent   = parent;
            transform.Position = Vector3.Transform(position, inverse);
        }
        World.Add(entity, transform);
        // v1.5 : 1 Mesh / 1 Material : サブメッシュごとのマテリアルのアセットを (無ければ作って) 入れる
        World.Add(entity, new MeshRenderer(model) { Materials = _engine.Assets.CreateModelMaterialAssets(model) });
        Selected = entity;
        _undo.Record(new EntitiesEdit($"Place {asset.Name}", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        Console.WriteLine($"[Editor] Placed {asset.Path} at {position:F2}");
        return entity;
    }

    // v7.5 ST1 : Project から落としたモデル。Shift を押していれば FBX のモデルはノードごと、でなければ 1 つのモデル (以前と同じ)
    private Entity placeDroppedModel(AssetEntry asset, Vector3 position, Entity parent) =>
        asset.Kind == AssetKind.FbxModel && ImGuiNET.ImGui.GetIO().KeyShift ? PlaceModelByNodes(asset, position, parent) : PlaceModel(asset, position, parent);

    /// <summary>
    /// v7.5 ST1 : FBX のモデルをノードごとに置く (Place by Nodes)。根 (Transform だけ。名前 = モデル名) の子に、
    /// メッシュのノード 1 つにつき 1 つのエンティティ (ModelNodes.Build。_COL で終わる名前は Collider (Mesh) + Static)。
    /// 根の位置 = position (ノードの位置は FBX のとおり、根から見た値)。元に戻せる (1 回で全部)
    ///   大きなステージをブロックに分けた FBX を、ブロックごとに画面の外で省けるように置く
    /// </summary>
    public Entity PlaceModelByNodes(AssetEntry asset, Vector3 position, Entity parent)
    {
        if (asset.Kind != AssetKind.FbxModel) return PlaceModel(asset, position, parent);
        var stem = AssetDatabase.SplitName(asset.Name, false).Stem;
        var root = World.CreateEntity(stem);
        var transform = new Transform(position);
        if (World.IsAlive(parent) && World.Has<Transform>(parent) && Matrix4x4.Invert(Hierarchy.GetWorldMatrix(World, parent), out var inverse))
        {
            transform.Parent   = parent;
            transform.Position = Vector3.Transform(position, inverse);
        }
        World.Add(root, transform);
        List<Entity> created;
        try { created = ModelNodes.Build(World, _engine.Assets, root, asset.Path); }
        catch (Exception ex) { Console.WriteLine($"[Editor] {ex.Message}"); created = new List<Entity>(); }
        if (created.Count == 0)
        {
            World.DestroyEntity(root);
            Console.WriteLine($"[Editor] {asset.Path} has no mesh node to place");
            return Entity.Null;
        }
        var all = new List<Entity> { root };
        all.AddRange(created);
        Selected = root;
        _undo.Record(new EntitiesEdit($"Place {asset.Name} by Nodes", SceneSerializer.Save(World, all), all.Select(e => EditorWorld.IdOf(World, e)).ToList(), create: true));
        var colliders = created.Count(e => World.Has<Collider>(e));
        Console.WriteLine($"[Editor] Placed {asset.Path} by nodes at {position:F2} : {created.Count - colliders} meshes, {colliders} colliders");
        return root;
    }

    // ---------------------------------------------------------------------
    // AN3 : アニメーション
    // ---------------------------------------------------------------------

    /// <summary>
    /// スケルトン (xxx.skl.fbx) から動く物を作る : 根 (Animator) + 骨のエンティティ + 同じ名前のモデル (xxx.mod.fbx) の部品。
    /// クリップは同じフォルダの xxx_*.anm.fbx / xxx.anm.fbx の最初の物。元に戻せる (1 回で全部)
    /// </summary>
    public Entity CreateAnimated(AssetEntry skeletonAsset, Vector3 position, Entity parent)
    {
        Skeleton skeleton;
        try { skeleton = _engine.Assets.LoadSkeleton(skeletonAsset.Path); }
        catch (Exception ex) { Console.WriteLine($"[Editor] {ex.Message}"); return Entity.Null; }
        var stem = AssetDatabase.SplitName(skeletonAsset.Name, false).Stem;
        var folder = skeletonAsset.Path[..skeletonAsset.Path.LastIndexOf('/')];
        var modelPath = $"{folder}/{stem}{GameEngine.Fbx.FbxAsset.ModelExtension}";
        var hasModel = _database.Find(modelPath) is { Kind: AssetKind.FbxModel };
        var clipEntry = _database.Entries
            .Where(e => e.Kind == AssetKind.FbxAnimation && e.Path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && e.Path.LastIndexOf('/') == folder.Length &&
                        (e.Name.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) || e.Name.Equals(stem + GameEngine.Fbx.FbxAsset.AnimationExtension, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        AnimationClip? clip = null;
        if (clipEntry != null)
        {
            try { clip = _engine.Assets.LoadAnimationClip(clipEntry.Path); }
            catch (Exception ex) { Console.WriteLine($"[Editor] {ex.Message}"); }
        }
        var root = World.CreateEntity(stem);
        var transform = new Transform(position);
        if (World.IsAlive(parent) && World.Has<Transform>(parent) && Matrix4x4.Invert(Hierarchy.GetWorldMatrix(World, parent), out var inverse))
        {
            transform.Parent = parent;
            transform.Position = Vector3.Transform(position, inverse);
        }
        World.Add(root, transform);
        World.Add(root, new Animator(skeleton, clip) { ShowBones = !hasModel });
        var created = AnimationRig.Build(World, _engine.Assets, root, skeleton, hasModel ? modelPath : null);
        var all = new List<Entity> { root };
        all.AddRange(created);
        Selected = root;
        _undo.Record(new EntitiesEdit($"Create {stem}", SceneSerializer.Save(World, all), all.Select(e => EditorWorld.IdOf(World, e)).ToList(), create: true));
        Console.WriteLine($"[Editor] Created {stem} : {skeleton.Bones.Count} bones, {created.Count - skeleton.Bones.Count} parts{(hasModel ? $" from {modelPath}" : "")}{(clip != null ? $", clip {clipEntry!.Name}" : "")}");
        return root;
    }

    /// <summary>Animator の骨のエンティティを (足りなければ) 作る。Skeleton と同じ名前のモデルがあれば部品も。戻り値 = 作った物</summary>
    public List<Entity> BuildBones(Entity entity)
    {
        if (!World.IsAlive(entity) || !World.Has<Animator>(entity) || World.Get<Animator>(entity).Skeleton is not { } skeleton) return new List<Entity>();
        var stem = AssetDatabase.SplitName(Path.GetFileName(skeleton.Path), false).Stem;
        var modelPath = $"{skeleton.Path[..skeleton.Path.LastIndexOf('/')]}/{stem}{GameEngine.Fbx.FbxAsset.ModelExtension}";
        var created = AnimationRig.Build(World, _engine.Assets, entity, skeleton, _database.Find(modelPath) is { Kind: AssetKind.FbxModel } ? modelPath : null);
        if (created.Count > 0) _undo.Record(new EntitiesEdit($"Build bones of {NameOf(World, entity)}", SceneSerializer.Save(World, created), created.Select(e => EditorWorld.IdOf(World, e)).ToList(), create: true));
        return created;
    }

    /// <summary>アニメーション (xxx.anm.fbx) を Animator に付ける (その物か、親の中で一番近い Animator。元に戻せる)</summary>
    public bool AssignClip(Entity entity, AssetEntry asset)
    {
        var target = entity;
        while (World.IsAlive(target) && !World.Has<Animator>(target)) target = World.Has<Transform>(target) ? World.Get<Transform>(target).Parent : Entity.Null;
        if (!World.IsAlive(target))
        {
            Console.WriteLine("[Editor] Drop an animation onto an object that has an Animator (or one of its children).");
            return false;
        }
        AnimationClip clip;
        try { clip = _engine.Assets.LoadAnimationClip(asset.Path); }
        catch (Exception ex) { Console.WriteLine($"[Editor] {ex.Message}"); return false; }
        var id = EditorWorld.IdOf(World, target);
        var before = SceneSerializer.SaveComponent(World, target, typeof(Animator));
        World.Get<Animator>(target).Clip = clip;
        World.Get<Animator>(target).Time = 0;
        var after = SceneSerializer.SaveComponent(World, target, typeof(Animator));
        _undo.Record(new ComponentEdit(id, typeof(Animator), before, after));
        Selected = target;
        Console.WriteLine($"[Editor] {NameOf(World, target)} plays {asset.Path}");
        return true;
    }

    // マテリアルのアセットを物に付ける (MeshRenderer.Materials の全部のサブメッシュ。元に戻せる)
    //   v1.5 : 以前は MeshRenderer.Material (1 つ) に入れた。サブメッシュごとに変えるのはインスペクターの Materials で
    public bool AssignMaterial(Entity entity, AssetEntry asset)
    {
        if (!World.IsAlive(entity) || !World.Has<MeshRenderer>(entity))
        {
            Console.WriteLine("[Editor] Drop a material onto an object that has a MeshRenderer.");
            return false;
        }
        Material material;
        try { material = _engine.Assets.LoadMaterial(asset.Path); }
        catch (Exception ex) { Console.WriteLine($"[Editor] {ex.Message}"); return false; }
        var id = EditorWorld.IdOf(World, entity);
        var before = SceneSerializer.SaveComponent(World, entity, typeof(MeshRenderer));
        ref var renderer = ref World.Get<MeshRenderer>(entity);
        renderer.Material  = null;
        renderer.Materials = Enumerable.Repeat<Material?>(material, Math.Max(1, renderer.Model.IsValid ? renderer.Model.SubMeshCount : 1)).ToArray();
        var after = SceneSerializer.SaveComponent(World, entity, typeof(MeshRenderer));
        _undo.Record(new ComponentEdit(id, typeof(MeshRenderer), before, after));
        MarkOverrides(entity, typeof(MeshRenderer), before, after);
        Selected = entity;
        Console.WriteLine($"[Editor] {NameOf(World, entity)} uses {asset.Path}");
        return true;
    }

    // どの物も使っていないモデル / マテリアルを解放する (Assets メニュー)
    public (int Models, int Materials) UnloadUnused()
    {
        var before = _engine.Graphics.MeshBytesUsed;
        var result = _engine.Assets.UnloadUnused(World);
        _picker.Clear();
        Console.WriteLine($"[Assets] Unloaded {result.Models} models / {result.Materials} materials. Mesh memory {before / 1048576.0:F2} -> {_engine.Graphics.MeshBytesUsed / 1048576.0:F2} MB");
        return result;
    }

    public void WatchShaders(string runtimeFolder, string? sourceFolder) => _shaders = new ShaderHotReload(_engine, runtimeFolder, sourceFolder);
    public ShaderHotReload? Shaders => _shaders;
    public ProjectPanel Project => _project;
    public Inspector Inspector => _inspector;   // v1.3 : スクリプトを付ける (確認用)
    public ImGuiBackend Backend => _imgui;        // v1.3 : IME (確認用)
    public string? ScenePath => _scenePath;   // 開いているシーンのファイル (ED10)

    // シーンビューの光線の先で物を置く所 : 当たった物の表面 / 無ければ高さ 0 の地面 / それも無ければ 10 m 先
    private Vector3 dropPoint(Vector3 direction)
    {
        if (!_picker.Pick(_cameraPosition, direction, out var distance).IsNull) return _cameraPosition + direction * distance;
        if (direction.Y < -1e-3f && _cameraPosition.Y > 0.0f) return _cameraPosition + direction * (-_cameraPosition.Y / direction.Y);
        return _cameraPosition + direction * 10.0f;
    }

    // カメラを作る (v1.5。エディターのカメラの位置と向きで)
    //   以前はここで「Render Settings」(シーンの描画の設定) を作った。描き方はカメラごと、全体の値は Project Settings の Rendering になった
    public Entity CreateCamera()
    {
        var entity = World.CreateEntity("Camera");
        World.Add(entity, new Transform(_cameraPosition) { Rotation = cameraRotation });
        World.Add(entity, new Camera());
        Selected = entity;
        _undo.Record(new EntitiesEdit("Create Camera", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }

    // Volume を作る (箱はエディターのカメラの前 10 m に)
    public Entity CreateVolume(VolumeShape shape)
    {
        var entity = World.CreateEntity(shape == VolumeShape.Global ? "Global Volume" : "Volume");
        var forward = Vector3.Transform(Vector3.UnitZ, cameraRotation);
        World.Add(entity, new Transform(shape == VolumeShape.Global ? Vector3.Zero : _cameraPosition + forward * 10.0f));
        World.Add(entity, new Volume { Shape = shape });
        Selected = entity;
        _undo.Record(new EntitiesEdit("Create Volume", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }

    public ProjectSettingsWindow ProjectSettingsWindow => _projectSettings;
    public BuildWindow BuildWindow => _build;   // ED8 後半
    public ScriptReference Reference => _reference;   // ED9
    public HelpBrowser Help => _help;                 // v3.0
    public ShaderGraphWindow Graph => _graph;   // SH4

    public WidgetDesigner WidgetDesigner => _widgetDesigner;   // v1.7

    /// <summary>Widget Designer で開く (v1.7)</summary>
    public bool OpenWidget(string path)
    {
        _showWidgetDesigner = true;
        return _widgetDesigner.Open(path);
    }

    public CollisionEditor CollisionEditor => _collisionEditor;   // v1.9
    public BonePhysicsEditor BonePhysicsEditor => _bonePhysicsEditor;   // v6.6 BP4
    internal ProfilerWindows ProfilerWindows => _profiler;          // v1.10
    internal AudioProfiler AudioProfiler => _audioProfiler;         // v4.6
    internal AudioImportWindow AudioImportWindow => _audioImport;   // v4.6
    internal RenderGraphViewer RenderGraphViewer => _renderGraph;   // v1.12 P3
    internal FrameDebuggerWindow FrameDebuggerWindow => _frameDebugger;   // v1.13 P4
    internal bool SceneHovered => _sceneHovered;                    // v1.10 (確認用 : シーンビューにマウスが乗っているか)
    internal (Vector2 Position, Vector2 Size) SceneImageRect { get; private set; }
    /// <summary>確認用 (v1.10) : シーンの上に浮いているかもしれない道具の窓を閉じる (前の確認が開いたままの物)</summary>
    internal void CloseToolWindowsForTest()
    {
        _showProjectSettings = _showBuild = _showReference = _showGraph = _showWidgetDesigner = _showVfxGraph = false;
        _renderGraph.Show = false;
        _frameDebugger.Show = false;
        if (_preview.IsOpen) _preview.Close();
        if (_collisionEditor.IsOpen) _collisionEditor.Close();
        if (_bonePhysicsEditor.IsOpen) _bonePhysicsEditor.Close();   // v6.6 BP4
        _images.CloseAll();   // v2.3
        if (_spriteEditor.IsOpen) _spriteEditor.Close();   // v2.4
        if (_cutsceneEditor.IsOpen) _cutsceneEditor.Close();   // v3.3
        if (_vfxEditor.IsOpen) _vfxEditor.Close();   // v5.2
        _vfxProfiler.Show = false;
    }   // v1.10 (確認用 : シーンビューの絵の位置と大きさ)

    /// <summary>画像エディターで開く (v2.3。アセットのパスかフルパス)。読めなければ null</summary>
    public ImageEditorWindow? OpenImage(string path) => _images.Open(path);

    /// <summary>画像エディターの窓の一覧 (v2.3)</summary>
    public ImageEditorManager ImageEditors => _images;

    /// <summary>コリジョンアセットの窓で開く (v1.9)</summary>
    public bool OpenCollision(string path) => _collisionEditor.Open(path);

    /// <summary>揺れもの (.bonephysics.json) の窓で開く (v6.6 BP4)</summary>
    public bool OpenBonePhysics(string path) => _bonePhysicsEditor.Open(path);

    /// <summary>シェーダーグラフの窓で開く (SH4)</summary>
    public bool OpenShaderGraph(string path)
    {
        _showGraph = true;
        return _graph.Open(path);
    }

    /// <summary>v5.5 VX5 : VFX のグラフの窓で開く</summary>
    public bool OpenVfxGraph(string path)
    {
        _showVfxGraph = true;
        return _vfxGraph.Open(path);
    }

    public ShaderGraphWindow VfxGraphWindow => _vfxGraph;   // v5.5 VX5

    /// <summary>FBX のプレビューの窓 (AN5)。null なら空の窓を開く。戻り値 = 作れたか</summary>
    public PreviewWindow Preview => _preview;

    public bool OpenPreview(string? path)
    {
        if (path == null) { _preview.OpenEmpty(); return false; }
        return _preview.Open(path);
    }

    /// <summary>スクリプトリファレンスを開いて、その型を出す (ED9)</summary>
    public bool OpenReference(Type type)
    {
        _showReference = true;
        return _reference.Show(type);
    }

    /// <summary>v3.0 : ヘルプの HTML (Docs/Manual または Docs/Reference) を別の窓で開く。anchor はページの中の場所 (#の後ろ)</summary>
    public void OpenHelp(string page, string? anchor = null) => _help.Open(page, anchor);

    /// <summary>v3.0 : マニュアルの、そのコンポーネントの説明を開く (ゲームのコンポーネントは説明が無いので、コンポーネントの一覧)</summary>
    public string OpenManual(Type type)
    {
        var anchor = type.Assembly == typeof(World).Assembly ? ManualAnchor(type) : "components";
        _help.Open(HelpBrowser.ManualPage, anchor);
        return anchor;
    }

    /// <summary>v3.0 : マニュアルの中のコンポーネントの場所 (comp-型の名前。入れ子の型は + を - に)</summary>
    public static string ManualAnchor(Type type) => "comp-" + type.Name.Replace('+', '-').Replace('`', '-');
    public ScriptHost Scripts => _scripts;

    // ---------------------------------------------------------------------
    // EditorApi (拡張から使う操作。ED7)
    // ---------------------------------------------------------------------
    public Vector3 EditorCameraPosition => _cameraPosition;
    public Vector3 EditorCameraForward  => Vector3.Transform(Vector3.UnitZ, cameraRotation);

    public Entity CreateEntityWith(string name, Vector3 position, Action<Entity>? setup)
    {
        var entity = World.CreateEntity(name);
        World.Add(entity, new Transform(position));
        setup?.Invoke(entity);
        Selected = entity;
        _undo.Record(new EntitiesEdit($"Create {name}", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }

    public void ModifyComponent<T>(Entity entity, Func<T, T> change) where T : struct
    {
        if (!World.Has<T>(entity) || refuseReadOnly(entity, "edit")) return;   // v1.14 S3
        var id = EditorWorld.IdOf(World, entity);
        var before = SceneSerializer.SaveComponent(World, entity, typeof(T));
        EditorWorld.WriteComponent(World, entity, typeof(T), change(World.Get<T>(entity)));
        var after = SceneSerializer.SaveComponent(World, entity, typeof(T));
        _undo.Record(new ComponentEdit(id, typeof(T), before, after));
        MarkOverrides(entity, typeof(T), before, after);
        if (typeof(T) == typeof(SubScene)) reloadSubSceneIfChanged(entity);   // v1.14 S3
    }

    // ---------------------------------------------------------------------
    // ゲームのコード (ED7)
    // ---------------------------------------------------------------------

    // 起動時 : ビルドして (要る時だけ) 読み込む
    public void LoadScripts()
    {
        try { _scripts.BuildAndLoadBlocking(); }
        catch (Exception ex) { Console.WriteLine($"[Scripts] Failed to load Game.dll : {ex.Message}"); }
    }

    /// <summary>
    /// ビルドし直した Game.dll に読み替える。シーンは JSON にして、読み替えた後に作り直す (値は型の名前とフィールドの名前で引き継ぐ)
    /// 再生中なら止めてから。元に戻すの記録は消す (古い型を持っているので)
    /// </summary>
    public void ReloadScripts()
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_playing) stop();
        _cutsceneEditor.EndPreview();   // v3.3
        _inspector.FlushUserData();   // v2.0 UD2 : 変えたままの UserData を先に書く (読み直すと古い型のインスタンスは捨てる)
        var dirty = _undo.State != _savedState;
        var json = SceneSerializer.Save(World);
        World.Clear();
        _scripts.Unload(World);
        try
        {
            _scripts.Load();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Scripts] Failed to load the new Game.dll : {ex.Message}");
        }
        var warnings = new List<string>();
        SceneSerializer.Load(World, json, _engine.Assets, warnings);
        foreach (var warning in warnings) Console.WriteLine($"[Scene] {warning}");
        _engine.Scenes.LoadStartSubScenes(_scenePath);   // v1.14 : JSON にはサブシーンの中の物が入らないので、読み直す
        reselect();
        _undo.Clear();
        _savedState = dirty ? (null, -1) : _undo.State;   // 保存していない変更があった時は * のまま
        _picker.Clear();
        Console.WriteLine($"[Scripts] Reloaded : {World.EntityCount} entities kept, {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms");
    }

    // エディターのカメラを動かす (自動の確認用)
    public void SetEditorCamera(Vector3 position, float yawDegrees = 0.0f, float pitchDegrees = 0.0f)
    {
        _cameraPosition = position;
        _yaw = yawDegrees;
        _pitch = pitchDegrees;
    }

    // 選んだ物を子ごと消す
    public void DeleteSelected()
    {
        if (!World.IsAlive(_selected) || refuseReadOnly(_selected, "delete")) return;   // v1.14 S3
        var entities = EditorWorld.WithDescendants(World, _selected);
        var json = SceneSerializer.Save(World, entities);
        var ids = entities.Select(e => EditorWorld.IdOf(World, e)).ToList();
        var references = findReferences(entities);
        Hierarchy.DestroyWithChildren(World, _selected);
        _undo.Record(new EntitiesEdit($"Delete {ids.Count} entities", json, ids, create: false, references));
        _selected = Entity.Null;   // Id は覚えたまま (元に戻すと、戻った物がまた選ばれる)
    }

    // 選んだ物を子ごと複製する (外の物への参照はそのまま、中の物どうしの参照は複製した物どうしに繋がる)
    public Entity Duplicate()
    {
        if (!World.IsAlive(_selected) || refuseReadOnly(_selected, "duplicate")) return Entity.Null;   // v1.14 S3
        var source = EditorWorld.WithDescendants(World, _selected);
        var created = SceneSerializer.Load(World, SceneSerializer.Save(World, source), _engine.Assets);
        if (created.Count == 0) return Entity.Null;
        World.SetName(created[0], $"{World.GetName(created[0])} (copy)");   // v1.18 : Find の索引も直す
        var ids = created.Select(e => EditorWorld.IdOf(World, e)).ToList();
        _undo.Record(new EntitiesEdit("Duplicate", SceneSerializer.Save(World, created), ids, create: true));
        syncSubScenes();   // v1.14 S3 : 複製した持ち主のサブシーンも読む
        Selected = created[0];
        return created[0];
    }

    // 親を変える (ワールドの位置は変えない)。Transform が無ければ付ける
    public bool SetParent(Entity child, Entity parent)
    {
        if (!World.IsAlive(child)) return false;
        if (refuseReadOnly(child, "move") || (World.IsAlive(parent) && refuseReadOnly(parent, "add a child to"))) return false;   // v1.14 S3
        if (World.IsAlive(parent) && (parent == child || Hierarchy.IsAncestor(World, child, parent)))
        {
            Console.WriteLine("[Editor] Cannot make a cycle in the hierarchy.");
            return false;
        }
        var edit = new CompoundEdit("Set Parent");
        ensureTransform(child, edit);
        if (World.IsAlive(parent)) ensureTransform(parent, edit);
        var id = EditorWorld.IdOf(World, child);
        var before = SceneSerializer.SaveComponent(World, child, typeof(Transform));
        if (!Hierarchy.SetParent(World, child, parent)) return false;
        World.Get<Transform>(child).MarkDirty();
        edit.Commands.Add(new ComponentEdit(id, typeof(Transform), before, SceneSerializer.SaveComponent(World, child, typeof(Transform))));
        _undo.Record(edit);
        return true;
    }

    private void ensureTransform(Entity entity, CompoundEdit edit)
    {
        if (World.Has<Transform>(entity)) return;
        World.Add(entity, new Transform());
        edit.Commands.Add(new ComponentEdit(EditorWorld.IdOf(World, entity), typeof(Transform), null, SceneSerializer.SaveComponent(World, entity, typeof(Transform))));
    }

    // 消す物を参照している、外のコンポーネント (Joint の相手など)。消す前の値を覚えておき、戻した時に繋ぎ直す
    private List<ComponentEdit> findReferences(List<Entity> removed)
    {
        var set = new HashSet<Entity>(removed);
        var result = new List<ComponentEdit>();
        foreach (var pool in World.Pools.ToList())
        {
            var fields = ComponentRegistry.Get(pool.ComponentType).Fields.Where(f => f.FieldType == typeof(Entity)).ToList();
            if (fields.Count == 0) continue;
            foreach (var entity in World.Entities)
            {
                if (set.Contains(entity) || !pool.Has(entity.Id)) continue;
                var boxed = pool.GetBoxed(entity.Id);
                if (!fields.Any(f => f.GetValue(boxed) is Entity target && set.Contains(target))) continue;
                result.Add(new ComponentEdit(EditorWorld.IdOf(World, entity), pool.ComponentType, SceneSerializer.SaveComponent(World, entity, pool.ComponentType), null));
            }
        }
        return result;
    }

    // ---------------------------------------------------------------------
    // 再生 / 停止
    //   再生 : 今のシーンを JSON で覚えて、ゲームの System / 物理 / 音を動かす (元に戻すの記録は止める)
    //   停止 : シーンを消して、覚えた JSON から作り直す (アセットは AssetManager が覚えているので読み直さない)
    // ---------------------------------------------------------------------

    public void TogglePlay()
    {
        if (_playing) stop(); else play();
    }

    /// <summary>再生中にゲームのコードが投げた例外の数 (確認用。v1.7)</summary>
    public int GameCodeExceptionCount { get; private set; }

    // v1.7 : ゲームのコード (System / Behaviour / UI のイベント) の例外。Console に出して再生を一時停止する (エディターは落とさない)
    //   以前は誰も受け取らず、例えば Start で無い Widget を UI.CreateWidget するとエディターごと落ちた
    //   続けるなら Pause をもう一度 (Start で起きた物は同じ物では呼ばれ直さない)、やめるなら Stop
    private void onGameCodeException(Exception ex)
    {
        GameCodeExceptionCount++;
        if (ex is System.Reflection.TargetInvocationException { InnerException: { } inner }) ex = inner;
        Console.WriteLine($"[Error] Exception in game code : {ex.GetType().Name} : {ex.Message}");
        foreach (var line in (ex.StackTrace ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(12)) Console.WriteLine($"    {line.Trim()}");
        if (_playing && !_paused)
        {
            _paused = true;
            _engine.IsPlaying = false;
            Console.WriteLine("[Editor] Paused because of the error above (Pause : continue / Stop : end)");
        }
    }

    public void TogglePause()
    {
        if (!_playing) return;
        _paused = !_paused;
        _engine.IsPlaying = !_paused;
    }

    public void Step()
    {
        if (!_playing) return;
        _paused = true;
        _engine.IsPlaying = false;
        _stepRequest = true;
    }

    private void play()
    {
        _cutsceneEditor.EndPreview();   // v3.3 : カットシーンの確認で書いた値を戻してから、シーンを写す
        _cutsceneEditor.Flush();
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _playSnapshot = SceneSerializer.Save(World);
        _playing  = true;
        _paused   = false;
        _gameView = true;
        _undo.Enabled = false;
        _scripts.RecreateSystems();   // System も新しく (ED8 後半)
        _engine.BeginPlay();   // 再生の時間を 0 から (ED8 後半。書き出したゲームと同じ)
        Console.WriteLine($"[Editor] Play (scene snapshot {_playSnapshot.Length / 1024} KB, {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms)");
    }

    private void stop()
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        _engine.EndPlay();   // v1.6 : 音も止める (以前は IsPlaying = false だけで、AudioSource の音が鳴り続けた)
        _playing  = false;
        _paused   = false;
        _stepRequest = false;
        _stepping = false;
        _gameView = false;
        // v2.0 UD2 : 再生中にゲームのコード (や Inspector) が変えた UserData の値を、ファイルの値に戻す (アセットに残さない)
        var revertedUserData = _engine.Assets.RevertUserData();
        _inspector.ResetUserDataEditing();
        if (revertedUserData > 0) Console.WriteLine($"[Editor] Reverted {revertedUserData} UserData changed while playing");
        var revertedProfiles = _engine.Assets.RevertPostProcessProfiles();   // v2.5 : ポストプロセスのプロファイルも
        _inspector.ResetPostProcessEditing();
        _inspector.ResetSoundEventEditing();   // v4.5
        if (revertedProfiles > 0) Console.WriteLine($"[Editor] Reverted {revertedProfiles} post process profiles changed while playing");
        _audioMixer.OnPlayStopped();   // v4.4 : 再生中にミキサーを変えていたら、残すか聞く (スナップショットは編集中の物に戻す)
        World.Clear();
        var warnings = new List<string>();
        SceneSerializer.Load(World, _playSnapshot!, _engine.Assets, warnings);
        foreach (var warning in warnings) Console.WriteLine($"[Scene] {warning}");
        _engine.Scenes.LoadStartSubScenes(_scenePath);   // v1.14 : 写しにはサブシーンの中の物が入らないので、読み直す
        _playSnapshot = null;
        _undo.Enabled = true;
        reselect();
        Console.WriteLine($"[Editor] Stop (scene restored, {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms)");
    }
}
