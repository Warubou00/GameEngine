using System.Numerics;
using System.Text.RegularExpressions;
using GameEngine;
using GameEngine.Rendering;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v6.6 BP4 : 揺れもの (.bonephysics.json) の窓 Bone Physics Editor
//   開き方 : Project で .bonephysics.json をダブルクリック / Create > Bone Physics / BonePhysics の Inspector の「Open Bone Physics Editor」/
//            View > Bone Physics Editor / --open-bonephysics <path>
//   上   : Save / Undo / Redo、▶ / ⏸ / 1 刻み / Reset、速さ (スロー)、キャラを動かす (止まる / 往復 / 円 / 走る / テレポート / 急に止まる)、
//          風 (強さ / 向き)、比べる (揺れなし)、表示 (モデル / 骨 / 粒 / 当たり / X 線)、性能
//   左   : キャラ (Skeleton / Model / Clip。無ければ見本の骨 BonePhysicsSamples) / 名前で足す (Hair_*_0 → 5 本) / 骨の木 (鎖の骨はグループの色。
//          右クリック : ここから鎖を作る / 鎖を外す) / 鎖 / グループ (プリセットから足す)
//   真ん中 : プレビュー (PreviewScene の中で同じアセットを解く)。右ドラッグ : 回す / 中ドラッグ : ずらす / ホイール : 近づく / F : 全体
//   右   : Details (Settings / グループ (根元 → 毛先の曲線) / 鎖)
//   編集は同じ BonePhysicsAsset のインスタンスを直に変える (再生中のシーンのキャラにもすぐ効く)。少し後に自動で保存 (Ctrl+S ですぐ)。
//   Ctrl+Z / Ctrl+Y : 元に戻す / やり直す (JSON を積む。選んでいる物は番号で持つ)。Space : ▶ / ⏸
//   v6.7 BP5 : 当たり (左の Colliders。足す / 選ぶ / ギズモ (W / E / R) / 効くグループ / 押し出した当たりは赤)、Auto Setup (名前から鎖 +
//              体の骨にカプセル。スキンのモデルがあれば頂点を包む大きさ)、横の組 (Settings の Lateral Links)、グループのプリセット、
//              粒を Ctrl + 左ドラッグで引っ張る、横の拘束の線
// ==========================================================================
public sealed partial class BonePhysicsEditor
{
    private readonly Engine _engine;
    private readonly AssetDatabase _database;

    public enum Motion { Still, BackAndForth, Circle, Run }
    public enum SelectionKind { Settings, Group, Chain, Collider }   // v6.7 BP5 : Collider

    public string? Path { get; private set; }
    public BonePhysicsAsset? Asset { get; private set; }
    public bool HasFocus { get; private set; }
    public bool Dirty => _dirty;
    public int SaveCount { get; private set; }
    public int UndoCount => _undo.Count;
    public PreviewScene? Preview { get; private set; }
    /// <summary>プレビューのキャラの根 (BonePhysics の付いた物)</summary>
    public Entity Root { get; private set; } = Entity.Null;
    /// <summary>プレビューの骨 (親から順)</summary>
    public IReadOnlyList<Entity> Bones => _bones;
    /// <summary>見本の骨 (Skeleton を選んでいない時)</summary>
    public bool UsingTestRig { get; private set; }
    public string? CharacterError { get; private set; }

    public SelectionKind Selection = SelectionKind.Settings;
    public int SelectedIndex;
    public Entity SelectedBone = Entity.Null;

    // シミュレーション
    public bool Playing = true;
    public float Speed = 1;
    public Motion Movement = Motion.Still;
    public float MotionSpeed = 2.5f;      // 走る (m/s) / 往復・円の速さの目安
    public float MotionSize = 0.6f;       // 往復の幅 / 円の半径 (m)
    public float WindStrength;            // m/s²
    public float WindYaw = 90;            // 度 (0 = +Z へ)
    public bool PhysicsEnabled = true;    // 比べる : オフで揺れなし (アニメーションの姿勢)
    public bool FollowCharacter = true;

    // 表示
    public bool ShowModel = true, ShowBones = true, ShowParticles = true, ShowColliders = true, XRay = true, ShowGrid = true;
    /// <summary>前のフレームで描いた線の数 / 粒の数 (確認用)</summary>
    public int LineCount { get; private set; }
    public int DrawnParticles { get; private set; }

    private bool _dirty;
    private double _changedAt;
    private const double SaveDelay = 0.5;
    private readonly List<string> _undo = new(), _redo = new();
    private string _committed = "";
    private bool _pendingCommit;
    private int _seenVersion;   // 自分で上げた Version (違えば外で読み直された)
    private bool _frameRequested;
    private readonly List<Entity> _bones = new();
    private readonly List<Entity> _parts = new();
    private string? _loadedCharacter;
    private Entity _wind = Entity.Null;
    private float _motionTime;
    private Vector3 _rootPosition;
    private Vector3 _lastFollow;

    public BonePhysicsEditor(Engine engine, AssetDatabase database)
    {
        _engine = engine;
        _database = database;
    }

    public bool IsOpen => Path != null;

    // ---------------------------------------------------------------------
    // 開く / 閉じる / 保存
    // ---------------------------------------------------------------------

    public bool Open(string path)
    {
        Flush();
        BonePhysicsAsset asset;
        try
        {
            asset = _engine.Assets.LoadBonePhysics(path);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException or FileNotFoundException)
        {
            Console.WriteLine($"[BonePhysics] Cannot open {path} : {ex.Message}");
            return false;
        }
        Path = asset.Path ?? path;
        Asset = asset;
        Selection = SelectionKind.Settings;
        SelectedIndex = 0;
        SelectedBone = Entity.Null;
        _undo.Clear();
        _redo.Clear();
        _committed = asset.ToJson();
        _seenVersion = asset.Version;
        _dirty = false;
        Preview ??= _engine.CreatePreview();
        _loadedCharacter = null;
        Movement = Motion.Still;
        _motionTime = 0;
        Playing = true;
        rebuildCharacter();
        _frameRequested = true;
        return true;
    }

    public void Close()
    {
        Flush();
        Path = null;
        Asset = null;
        Preview?.Dispose();
        Preview = null;
        Root = Entity.Null;
        _wind = Entity.Null;
        _bones.Clear();
        _parts.Clear();
        _loadedCharacter = null;
    }

    /// <summary>変えた物があればすぐ保存する</summary>
    public void Flush()
    {
        commit();
        if (!_dirty || Path == null || Asset == null) return;
        _dirty = false;
        var file = _database.FullPath(Path);
        try
        {
            _engine.Assets.NoteOwnWrite(file);   // ファイルの見張りで読み直さない (同じインスタンスを直に変えている)
            File.WriteAllText(file, Asset.ToJson(), new System.Text.UTF8Encoding(false));
            SaveCount++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[BonePhysics] Cannot save {Path} : {ex.Message}");
        }
    }

    // 変えた : 元に戻す記録を積み、少し後に保存する
    private void commit()
    {
        if (Asset == null) return;
        _pendingCommit = false;
        var json = Asset.ToJson();
        if (json == _committed) return;
        _undo.Add(_committed);
        if (_undo.Count > 200) _undo.RemoveAt(0);
        _redo.Clear();
        _committed = json;
        _dirty = true;
        _changedAt = ImGui.GetTime();
    }

    /// <summary>形が変わった (鎖 / グループの名前など。使っている物は作り直す)。すぐ記録する</summary>
    public void Changed()
    {
        Asset?.MarkChanged();
        _seenVersion = Asset?.Version ?? 0;
        commit();
    }

    /// <summary>値だけ変わった (作り直さない)。すぐ記録する</summary>
    public void ValuesChanged()
    {
        Asset?.MarkValuesChanged();
        commit();
    }

    // 値を変えている途中 (プレビューにはすぐ出し、記録は欄を離した時)
    private void editing(bool shape = false)
    {
        if (shape) { Asset?.MarkChanged(); _seenVersion = Asset?.Version ?? 0; }
        else Asset?.MarkValuesChanged();
        _pendingCommit = true;
    }

    public void Undo() => restore(_undo, _redo);
    public void Redo() => restore(_redo, _undo);

    private void restore(List<string> from, List<string> to)
    {
        commit();
        if (from.Count == 0 || Asset == null) return;
        to.Add(_committed);
        _committed = from[^1];
        from.RemoveAt(from.Count - 1);
        Asset.SetJson(_committed);   // Version も上がる (使っている BonePhysics は作り直す)
        _seenVersion = Asset.Version;
        clampSelection();
        _dirty = true;
        _changedAt = ImGui.GetTime();
        if (_loadedCharacter != characterKey()) rebuildCharacter();
    }

    // 外でファイルを書き換えて読み直された (同じインスタンスの中身が替わった) : 元に戻す記録の基準もそこからにする
    private void noticeReload()
    {
        if (Asset == null || Asset.Version == _seenVersion) return;
        _seenVersion = Asset.Version;
        _committed = Asset.ToJson();
        _pendingCommit = false;
        clampSelection();
    }

    private void clampSelection()
    {
        if (Asset == null) return;
        var count = Selection switch
        {
            SelectionKind.Group => Asset.Groups.Count,
            SelectionKind.Chain => Asset.Chains.Count,
            SelectionKind.Collider => Asset.Colliders.Count,
            _ => 1,
        };
        if (count == 0) { Selection = SelectionKind.Settings; SelectedIndex = 0; }
        else SelectedIndex = Math.Clamp(SelectedIndex, 0, count - 1);
    }

    // ---------------------------------------------------------------------
    // 編集 (確認用にも public)
    // ---------------------------------------------------------------------

    /// <summary>名前の型 (Hair_*_0 など) の鎖を足す。戻り値 = プレビューの骨で合った根元の数 (骨が無くても鎖は足す)</summary>
    public int AddChains(string pattern, string group)
    {
        if (Asset == null || string.IsNullOrWhiteSpace(pattern)) return 0;
        pattern = pattern.Trim();
        if (!Asset.Chains.Any(c => c.Root == pattern))
        {
            Asset.Chains.Add(new BonePhysicsChain { Root = pattern, Group = group });
            Selection = SelectionKind.Chain;
            SelectedIndex = Asset.Chains.Count - 1;
            Changed();
        }
        return MatchBones(pattern).Count;
    }

    /// <summary>この骨から鎖を作る (骨の名前を根元に)</summary>
    public void AddChainFrom(Entity bone, string group)
    {
        if (Preview == null || !Preview.World.IsAlive(bone)) return;
        AddChains(Preview.World.Get<EntityInfo>(bone).Name, group);
    }

    /// <summary>鎖を外す</summary>
    public void RemoveChain(int index)
    {
        if (Asset == null || index < 0 || index >= Asset.Chains.Count) return;
        Asset.Chains.RemoveAt(index);
        if (Selection == SelectionKind.Chain) clampSelection();
        Changed();
    }

    /// <summary>グループを足す (プリセット : Hair / Skirt / Ribbon / Stiff)。戻り値 = 足したグループ</summary>
    public BonePhysicsGroup AddGroup(string preset)
    {
        var group = preset switch
        {
            "Hair" => BonePhysicsGroup.Hair(),
            "Skirt" => BonePhysicsGroup.Skirt(),
            "Ribbon" => BonePhysicsGroup.Ribbon(),
            _ => new BonePhysicsGroup { Name = "Stiff", Stiffness = VfxCurve.Linear(0.9f, 0.7f), Bend = VfxCurve.Constant(0.8f), Damping = VfxCurve.Constant(0.8f) },
        };
        var names = Asset!.Groups.Select(g => g.Name).ToHashSet();
        var baseName = group.Name;
        for (int i = 1; names.Contains(group.Name); i++) group.Name = $"{baseName}_{i}";
        Asset.Groups.Add(group);
        Selection = SelectionKind.Group;
        SelectedIndex = Asset.Groups.Count - 1;
        Changed();
        return group;
    }

    public void RemoveGroup(int index)
    {
        if (Asset == null || index < 0 || index >= Asset.Groups.Count) return;
        Asset.Groups.RemoveAt(index);
        if (Selection == SelectionKind.Group) clampSelection();
        Changed();
    }

    /// <summary>名前の型に合うプレビューの骨 (名前の順)</summary>
    public List<Entity> MatchBones(string pattern)
    {
        var result = new List<Entity>();
        if (Preview == null || string.IsNullOrEmpty(pattern)) return result;
        var world = Preview.World;
        if (pattern.IndexOfAny(new[] { '*', '?' }) < 0)
        {
            foreach (var b in _bones) if (world.IsAlive(b) && world.Get<EntityInfo>(b).Name == pattern) result.Add(b);
            return result;
        }
        var regex = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.CultureInvariant);
        foreach (var b in _bones.Where(b => world.IsAlive(b)).OrderBy(b => world.Get<EntityInfo>(b).Name, StringComparer.Ordinal))
            if (regex.IsMatch(world.Get<EntityInfo>(b).Name)) result.Add(b);
        return result;
    }

    /// <summary>骨ごとの鎖の番号 (鎖に入っていない骨は無い)。根元から子が 1 つの間 (End まで)</summary>
    public Dictionary<Entity, int> ChainOfBones()
    {
        var map = new Dictionary<Entity, int>();
        if (Preview == null || Asset == null) return map;
        var world = Preview.World;
        var boneSet = _bones.ToHashSet();
        var children = new Dictionary<Entity, List<Entity>>();
        foreach (var b in _bones)
        {
            if (!world.IsAlive(b)) continue;
            var parent = world.Get<Transform>(b).Parent;
            if (!children.TryGetValue(parent, out var list)) children[parent] = list = new List<Entity>();
            list.Add(b);
        }
        for (int c = 0; c < Asset.Chains.Count; c++)
        {
            var chain = Asset.Chains[c];
            if (!chain.Enabled) continue;
            foreach (var root in MatchBones(chain.Root))
            {
                var cur = root;
                for (int guard = 0; guard < 256 && !cur.IsNull; guard++)
                {
                    map.TryAdd(cur, c);
                    if (!string.IsNullOrEmpty(chain.End) && world.Get<EntityInfo>(cur).Name == chain.End) break;
                    cur = children.TryGetValue(cur, out var kids) && kids.Count(boneSet.Contains) == 1 ? kids.First(boneSet.Contains) : Entity.Null;
                }
            }
        }
        return map;
    }

    /// <summary>キャラの元 (Skeleton / Model / Clip。null = 見本の骨)</summary>
    public void SetCharacter(string? skeleton, string? model, string? clip)
    {
        if (Asset == null) return;
        Asset.Skeleton = string.IsNullOrEmpty(skeleton) ? null : skeleton;
        Asset.PreviewModel = string.IsNullOrEmpty(model) ? null : model;
        Asset.PreviewClips.Remove(clip ?? "");
        if (!string.IsNullOrEmpty(clip)) Asset.PreviewClips.Insert(0, clip);
        commit();   // 形は変わらないので Version は上げない
        rebuildCharacter();
        _frameRequested = true;
    }

    // ---------------------------------------------------------------------
    // シミュレーション (確認用にも public)
    // ---------------------------------------------------------------------

    /// <summary>揺れを消して垂れた姿勢から</summary>
    public void ResetSimulation()
    {
        if (Preview == null || !Preview.World.IsAlive(Root) || !Preview.World.Has<BonePhysics>(Root)) return;
        Preview.World.Get<BonePhysics>(Root).Reset();
    }

    /// <summary>止めている間に 1 刻み (1 / Rate 秒) 進める</summary>
    public void StepOnce()
    {
        if (Preview == null || Asset == null) return;
        Playing = false;
        Preview.ExtraTime += 1 / Math.Max(1, Asset.Settings.Rate);
    }

    /// <summary>キャラを前へ 3 m 飛ばす (テレポートの扱いを確かめる)</summary>
    public void Teleport()
    {
        _rootPosition += new Vector3(0, 0, 3);
        if (Movement == Motion.Run) _motionTime += 3 / Math.Max(0.1f, MotionSpeed);
    }

    /// <summary>急に止まる (動きを止めて、その場に立つ)</summary>
    public void SuddenStop() => Movement = Motion.Still;

    private string characterKey() => $"{Asset?.Skeleton}|{Asset?.PreviewModel}|{Asset?.PreviewClips.FirstOrDefault()}";

    // プレビューの世界を作り直す (キャラ + 揺れもの + 風)
    private void rebuildCharacter()
    {
        if (Preview == null || Asset == null) return;
        var world = Preview.World;
        Preview.Clear();
        Root = Entity.Null;
        _wind = Entity.Null;
        _proxy = Entity.Null;
        _dragParticle = -1;
        _bones.Clear();
        _parts.Clear();
        SelectedBone = Entity.Null;
        CharacterError = null;
        UsingTestRig = false;
        _loadedCharacter = characterKey();
        _rootPosition = Vector3.Zero;
        Root = world.CreateEntity(Asset.Skeleton != null ? System.IO.Path.GetFileName(Asset.Skeleton) : "Test Rig");
        world.Add(Root, new Transform(Vector3.Zero));
        var built = false;
        if (Asset.Skeleton != null)
        {
            try
            {
                var assets = _engine.Assets;
                var skeleton = assets.LoadSkeleton(Asset.Skeleton);
                var clipPath = Asset.PreviewClips.FirstOrDefault();
                var clip = clipPath != null ? assets.LoadAnimationClip(clipPath) : null;
                world.Add(Root, new Animator(skeleton, clip) { Playing = clip != null, Loop = true });
                var model = Asset.PreviewModel != null && GameEngine.Fbx.FbxAsset.TypeOf(Asset.PreviewModel) == GameEngine.Fbx.FbxAssetType.Model ? Asset.PreviewModel : null;
                var created = AnimationRig.Build(world, assets, Root, skeleton, model);
                _bones.AddRange(created.Take(skeleton.Bones.Count));
                _parts.AddRange(created.Skip(skeleton.Bones.Count));
                built = true;
            }
            catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException or ArgumentException or InvalidOperationException)
            {
                CharacterError = ex.Message;
                Console.WriteLine($"[BonePhysics] {ex.Message}");
            }
        }
        if (!built)
        {
            if (world.Has<Animator>(Root)) world.Remove<Animator>(Root);
            _bones.AddRange(BonePhysicsSamples.BuildTestRig(world, Root));
            UsingTestRig = true;
        }
        world.Add(Root, new BonePhysics(Asset) { SimulateInEditMode = true, Enabled = PhysicsEnabled });
        _wind = world.CreateEntity("Wind");
        world.Add(_wind, new Transform(Vector3.Zero));
        world.Add(_wind, new VfxForceField { Kind = VfxForceKind.Wind, Shape = VfxForceShape.Everywhere, Strength = 0, AffectsBonePhysics = true });
        applyWind();
    }

    private void applyWind()
    {
        if (Preview == null || _wind.IsNull || !Preview.World.IsAlive(_wind)) return;
        var world = Preview.World;
        ref var t = ref world.Get<Transform>(_wind);
        t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, WindYaw * MathF.PI / 180);
        t.MarkDirty();
        world.Get<VfxForceField>(_wind).Strength = WindStrength;
    }

    // 毎フレーム (窓を描く前) : 時間 / 動き / 風 / 比べる
    private void updateSimulation()
    {
        if (Preview == null || Asset == null) return;
        var world = Preview.World;
        Preview.TimeScale = Playing ? Math.Clamp(Speed, 0.01f, 2) : 0;
        if (!world.IsAlive(Root)) return;
        var dt = Time.DeltaTime * Preview.TimeScale + Preview.ExtraTime;
        if (world.Has<BonePhysics>(Root))
        {
            ref var bp = ref world.Get<BonePhysics>(Root);
            if (bp.Enabled != PhysicsEnabled) bp.Enabled = PhysicsEnabled;
        }
        applyWind();
        // キャラを動かす
        var position = _rootPosition;
        var rotation = Quaternion.Identity;
        _motionTime += dt;
        var t = _motionTime;
        switch (Movement)
        {
        case Motion.BackAndForth:
        {
            var w = Math.Max(0.1f, MotionSpeed) / Math.Max(0.05f, MotionSize);
            position += new Vector3(MathF.Sin(t * w) * MotionSize, 0, 0);
            break;
        }
        case Motion.Circle:
        {
            var w = Math.Max(0.1f, MotionSpeed) / Math.Max(0.05f, MotionSize);
            position += new Vector3(MathF.Sin(t * w), 0, MathF.Cos(t * w) - 1) * MotionSize;
            rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, t * w + MathF.PI / 2);
            break;
        }
        case Motion.Run:
            _rootPosition += new Vector3(0, 0, MotionSpeed * dt);
            position = _rootPosition;
            break;
        }
        ref var rt = ref world.Get<Transform>(Root);
        if (rt.Position != position || rt.Rotation != rotation)
        {
            rt.Position = position;
            rt.Rotation = rotation;
            rt.MarkDirty();
        }
        // カメラもキャラに付いていく (走る / テレポートで見失わない)
        var follow = new Vector3(_rootPosition.X, 0, _rootPosition.Z);
        if (FollowCharacter && follow != _lastFollow) Preview.Target += follow - _lastFollow;
        _lastFollow = follow;
    }

    /// <summary>キャラ全体が見えるようにカメラを合わせる</summary>
    public void FrameAll()
    {
        if (Preview == null) return;
        var world = Preview.World;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var b in _bones)
        {
            if (!world.IsAlive(b)) continue;
            var p = Hierarchy.GetWorldMatrix(world, b).Translation;
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        if (min.X > max.X) { min = Vector3.Zero; max = new Vector3(0, 1.8f, 0); }
        var radius = Math.Max(0.3f, (max - min).Length() * 0.5f);
        Preview.Frame((min + max) * 0.5f, radius);
        Preview.GridSize = Math.Max(4, MathF.Ceiling(radius * 6));
    }
}
