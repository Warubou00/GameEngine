using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// カットシーンの窓 (v3.3 CS3。UE の Sequencer / Unity の Timeline に近い形)。Project で .cutscene.json をダブルクリック
//   上   : 道具 (保存 / 元に戻す / 再生 / 時間 / 確認 / カメラで見る / 自動キー / キーを打つ)
//   左   : 役とトラックの木 (Hierarchy の物をドラッグすると役になる。右クリックでトラックを足す / 消す)
//   中央 : タイムライン (目盛りをドラッグで時間を動かす / キー・区間・イベントを選んでドラッグ / 右クリックで足す / Ctrl+ホイールで拡大)
//   右   : 選んだ物の設定 (キーの値と補い方 / 区間 / イベント / トラック / 役 / カットシーン)
//   アセットはシーン / ゲームと同じインスタンスを直に変える。少し後に自動で保存 (Ctrl+S ですぐ)。Ctrl+Z / Ctrl+Y (JSON を積む)
//   確認 (Preview in scene) : 編集中のシーンにその時間の値を書く (engine.CutscenePreview)。窓を閉じる / 切る / 保存 / 再生で元に戻す
//   このファイル : 状態と操作 (確認からも呼ぶ)。窓の絵は CutsceneEditor.Draw.cs
// ==========================================================================
public sealed partial class CutsceneEditor
{
    private const double SaveDelay = 0.5;
    private readonly Engine _engine;
    private readonly AssetDatabase _database;

    /// <summary>Hierarchy で選んでいる物 / ドラッグしている物 (EditorApp が入れる)</summary>
    public Func<Entity>? SelectedEntity;
    public Func<Entity>? DraggedEntity;

    public string? Path { get; private set; }
    public Cutscene? Asset { get; private set; }
    public bool IsOpen => Path != null;
    public bool HasFocus { get; private set; }
    public bool Dirty => _dirty;
    public int SaveCount { get; private set; }

    // 時間 (フレーム。途中も) / 再生
    public float Frame;
    public bool Playing;
    public float Speed = 1;
    public bool Loop = true;
    /// <summary>編集中のシーンにその時間の値を書いて見せる</summary>
    public bool PreviewInScene = true;
    /// <summary>シーンビューを CameraCut のカメラで見る (EditorApp がエディターのカメラの代わりに使う)</summary>
    public bool LookThroughCamera;
    /// <summary>確認中に、シーンビューで役の物を動かすと、今の時間に Transform のキーを打つ</summary>
    public bool AutoKey;

    // 選択
    public enum SelectionKind { None, Binding, Track, Key, Section, Event }
    public SelectionKind Selection { get; private set; }
    /// <summary>選んだ役 (-1 = 全体のトラック)</summary>
    public int SelectedBinding { get; private set; } = -1;
    public int SelectedTrack { get; private set; } = -1;
    /// <summary>選んだキーのフレーム (Key)</summary>
    public int SelectedFrame { get; private set; }
    /// <summary>選んだ区間 / イベントの番号</summary>
    public int SelectedIndex { get; private set; } = -1;

    private readonly List<string> _undo = new();
    private readonly List<string> _redo = new();
    private string _committed = "";
    private bool _dirty;
    private bool _uncommitted;   // Commit してから変えた (以前は毎フレーム JSON を作って比べていて、大きいカットシーンで 1 フレーム +25 ms だった)
    private double _changedAt;
    private bool _focusNext;
    // 自動キー : 前に確認で書いた Transform (役の名前ごと)。次のフレームで違っていれば、ユーザーが動かした
    private readonly Dictionary<string, (Entity Entity, Vector3 Position, Quaternion Rotation, Vector3 Scale)> _written = new();
    private float _shownFrame = float.NaN;

    public CutsceneEditor(Engine engine, AssetDatabase database)
    {
        _engine = engine;
        _database = database;
    }

    // ---------------------------------------------------------------------
    // 開く / 閉じる / 保存 / 元に戻す
    // ---------------------------------------------------------------------

    /// <summary>開く (アセットのパス)。読めなければ false (理由は Console)</summary>
    public bool Open(string path)
    {
        Close();
        try
        {
            var asset = _engine.Assets.LoadCutscene(path);
            if (string.IsNullOrEmpty(asset.Path) || asset.Path.EndsWith(CutsceneBinary.Extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Only .cutscene.json can be edited.");
            Path = asset.Path;
            Asset = asset;
            _committed = asset.ToJson();
            _undo.Clear(); _redo.Clear();
            _dirty = false;
            _uncommitted = false;
            Frame = 0;
            Playing = false;
            Select(SelectionKind.None);
            _focusNext = true;
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Cutscene] Failed to open {path} : {ex.Message}");
            return false;
        }
    }

    public void Close()
    {
        if (!IsOpen) return;
        EndPreview();
        Flush();
        Path = null;
        Asset = null;
        _written.Clear();
    }

    /// <summary>変えた物をすぐ書く</summary>
    public void Flush()
    {
        if (!_dirty || Asset == null) return;
        try
        {
            _engine.Assets.SaveCutscene(Asset);
            SaveCount++;
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Cutscene] Failed to save {Path} : {ex.Message}");
        }
    }

    /// <summary>変えた (元に戻す記録はマウスを離した時。structure = 役 / トラックの数が変わった)</summary>
    public void Changed(bool structure = false)
    {
        if (Asset == null) return;
        if (structure) Asset.MarkChanged();
        _dirty = true;
        _uncommitted = true;
        _changedAt = ImGui.GetTime();
    }

    /// <summary>今の中身を元に戻す記録に入れる (変わっていなければ何もしない)</summary>
    public void Commit()
    {
        if (Asset == null || !_uncommitted) return;
        _uncommitted = false;
        var json = Asset.ToJson();
        if (json == _committed) return;
        _undo.Add(_committed);
        if (_undo.Count > 200) _undo.RemoveAt(0);
        _redo.Clear();
        _committed = json;
    }

    public int UndoCount => _undo.Count;
    public void Undo() => restore(_undo, _redo);
    public void Redo() => restore(_redo, _undo);

    private void restore(List<string> from, List<string> to)
    {
        Commit();
        if (Asset == null || from.Count == 0) return;
        to.Add(_committed);
        _committed = from[^1];
        from.RemoveAt(from.Count - 1);
        Asset.SetJson(_committed);
        Select(SelectionKind.None);
        _dirty = true;
        _changedAt = ImGui.GetTime();
    }

    // ---------------------------------------------------------------------
    // 選択
    // ---------------------------------------------------------------------

    public void Select(SelectionKind kind, int binding = -1, int track = -1, int frame = 0, int index = -1)
    {
        Selection = kind;
        SelectedBinding = binding;
        SelectedTrack = track;
        SelectedFrame = frame;
        SelectedIndex = index;
    }

    /// <summary>役のトラックの一覧 (binding = -1 は全体のトラック)</summary>
    public List<CutsceneTrack> TracksOf(int binding) => binding < 0 ? Asset!.Tracks : Asset!.Bindings[binding].Tracks;

    public CutsceneTrack? TrackAt(int binding, int track)
    {
        if (Asset == null || binding >= Asset.Bindings.Count) return null;
        var list = TracksOf(binding);
        return track >= 0 && track < list.Count ? list[track] : null;
    }

    public CutsceneTrack? SelectedTrackObject => TrackAt(SelectedBinding, SelectedTrack);

    // ---------------------------------------------------------------------
    // 役 / トラック
    // ---------------------------------------------------------------------

    /// <summary>役を足す。sceneObject があればシーンの物 (Id / 名前)、無ければスクリプトで渡す物。戻り値 = 番号</summary>
    public int AddBinding(Entity sceneObject = default, string? name = null)
    {
        if (Asset == null) return -1;
        var world = _engine.World;
        var isScene = !sceneObject.IsNull && world.IsAlive(sceneObject) && world.Has<EntityInfo>(sceneObject);
        var baseName = name ?? (isScene ? world.Get<EntityInfo>(sceneObject).Name : null) ?? "Actor";
        var unique = baseName;
        for (int i = 2; Asset.FindBinding(unique) != null; i++) unique = $"{baseName} {i}";
        var binding = isScene ? Asset.AddBinding(unique, new GameObject(world, sceneObject)) : Asset.AddBinding(unique, CutsceneBindingKind.Runtime);
        var index = Asset.Bindings.IndexOf(binding);
        // カメラなら役になった時に何もしない / Transform のある物は Transform のトラックを最初から付ける
        if (isScene && world.Has<Transform>(sceneObject) && !world.Has<Camera>(sceneObject)) binding.AddTransformTrack();
        Select(SelectionKind.Binding, index);
        Changed(structure: true);
        Commit();
        return index;
    }

    /// <summary>v3.4 : 再生している間だけプレハブから出す役を足す。戻り値 = 番号</summary>
    public int AddSpawnBinding(string prefab, string? name = null)
    {
        if (Asset == null) return -1;
        var baseName = name ?? System.IO.Path.GetFileName(prefab).Replace(".prefab.json", "", StringComparison.OrdinalIgnoreCase);
        var unique = baseName;
        for (int i = 2; Asset.FindBinding(unique) != null; i++) unique = $"{baseName} {i}";
        var binding = Asset.AddSpawnBinding(unique, prefab);
        binding.AddTransformTrack();
        var index = Asset.Bindings.IndexOf(binding);
        Select(SelectionKind.Binding, index);
        Changed(structure: true);
        Commit();
        return index;
    }

    public void RemoveBinding(int binding)
    {
        if (Asset == null || binding < 0 || binding >= Asset.Bindings.Count) return;
        Asset.Bindings.RemoveAt(binding);
        Select(SelectionKind.None);
        Changed(structure: true);
        Commit();
    }

    public void RenameBinding(int binding, string name)
    {
        if (Asset == null || binding < 0 || binding >= Asset.Bindings.Count) return;
        name = name.Trim();
        var b = Asset.Bindings[binding];
        if (name.Length == 0 || name == b.Name || Asset.FindBinding(name) != null) return;
        // カメラの区間が名前で指しているので一緒に変える
        foreach (var cut in Asset.Tracks.OfType<CutsceneCameraCutTrack>())
            foreach (var s in cut.Sections) if (s.Camera == b.Name) s.Camera = name;
        b.Name = name;
        Changed(structure: true);
    }

    /// <summary>トラックを足す (binding = -1 は全体のトラック : Event / Audio / CameraCut だけ)。戻り値 = トラックの番号 (足せなければ -1)</summary>
    public int AddTrack(int binding, CutsceneTrackKind kind, string? component = null, string? field = null)
    {
        if (Asset == null) return -1;
        CutsceneTrack? track;
        if (binding < 0)
        {
            track = kind switch
            {
                CutsceneTrackKind.Event => Asset.AddEventTrack(),
                CutsceneTrackKind.Audio => Asset.AddAudioTrack(),
                CutsceneTrackKind.CameraCut => Asset.AddCameraCutTrack(),
                CutsceneTrackKind.SubCutscene => Asset.AddSubCutsceneTrack(),   // v3.4
                CutsceneTrackKind.Fade => Asset.AddFadeTrack(),
                CutsceneTrackKind.Subtitle => Asset.AddSubtitleTrack(),
                _ => null,
            };
        }
        else
        {
            if (binding >= Asset.Bindings.Count) return -1;
            var b = Asset.Bindings[binding];
            track = kind switch
            {
                CutsceneTrackKind.Transform => b.AddTransformTrack(),
                CutsceneTrackKind.Property when component != null && field != null => b.AddPropertyTrack(component, field),
                CutsceneTrackKind.Activation => b.AddActivationTrack(),
                CutsceneTrackKind.Event => b.AddEventTrack(),
                CutsceneTrackKind.Animation => b.AddAnimationTrack(),
                CutsceneTrackKind.Audio => b.AddAudioTrack(),
                CutsceneTrackKind.SpriteAnimation => b.AddSpriteAnimationTrack(),   // v3.4
                CutsceneTrackKind.Vfx => b.AddVfxTrack(),   // v5.7
                _ => null,
            };
        }
        if (track == null) return -1;
        var index = TracksOf(binding).IndexOf(track);
        Select(SelectionKind.Track, binding, index);
        Changed(structure: true);
        Commit();
        return index;
    }

    public void RemoveTrack(int binding, int track)
    {
        var list = Asset == null ? null : TracksOf(binding);
        if (list == null || track < 0 || track >= list.Count) return;
        list.RemoveAt(track);
        Select(SelectionKind.None);
        Changed(structure: true);
        Commit();
    }

    // ---------------------------------------------------------------------
    // キー
    // ---------------------------------------------------------------------

    /// <summary>トラックの曲線 (Transform は 9 本、Property はチャンネル。他は空)</summary>
    public static CutsceneCurve[] CurvesOf(CutsceneTrack? track) => track switch
    {
        CutsceneTransformTrack t => t.Position.Concat(t.Rotation).Concat(t.Scale).ToArray(),
        CutscenePropertyTrack p => p.Channels,
        CutsceneFadeTrack f => f.Color,   // v3.4
        _ => Array.Empty<CutsceneCurve>(),
    };

    /// <summary>トラックのキーのあるフレーム (全部の曲線を合わせた物。小さい順)</summary>
    public static SortedSet<int> KeyFramesOf(CutsceneTrack? track)
    {
        var frames = new SortedSet<int>();
        foreach (var c in CurvesOf(track)) foreach (var k in c.Keys) frames.Add(k.Frame);
        return frames;
    }

    /// <summary>役の物の今の値を、今の時間 (Frame) にキーとして打つ (Transform / Property)。戻り値 = 打ったか</summary>
    public bool KeyCurrent(int binding, int track)
    {
        if (Asset == null) return false;
        var t = TrackAt(binding, track);
        if (t is CutsceneFadeTrack fade)
        {
            // v3.4 : フェード : 今の時間の色をキーにする (キーが無ければ黒の不透明)
            var f = (int)MathF.Round(Frame);
            var empty = fade.Color.All(c => c.IsEmpty);
            var color = empty ? new Vector4(0, 0, 0, 1) : new Vector4(fade.Color[0].Evaluate(f), fade.Color[1].Evaluate(f), fade.Color[2].Evaluate(f), fade.Color[3].Evaluate(f));
            fade.AddKey(f, color);
            Select(SelectionKind.Key, binding, track, f);
            Asset.FitLength();
            Changed();
            Commit();
            return true;
        }
        if (binding < 0) return false;
        var e = EntityOf(binding);
        var world = _engine.World;
        if (t == null || e.IsNull || !world.IsAlive(e)) return false;
        var frame = (int)MathF.Round(Frame);
        switch (t)
        {
        case CutsceneTransformTrack tt when world.Has<Transform>(e):
        {
            var tr = world.Get<Transform>(e);
            var euler = nearEuler(tt, frame, tr.Rotation);
            tt.AddPositionKey(frame, tr.Position).AddRotationKey(frame, euler).AddScaleKey(frame, tr.Scale);
            break;
        }
        case CutscenePropertyTrack pt:
        {
            var type = ComponentRegistry.Find(pt.Component);
            var field = type?.Type.GetField(pt.Field);
            if (type == null || field == null || !world.GetPool(type.Type).Has(e.Id)) return false;
            var value = field.GetValue(world.GetPool(type.Type).GetBoxed(e.Id));
            var v = value switch
            {
                float f => new Vector4(f, 0, 0, 0), double d => new Vector4((float)d, 0, 0, 0), int i => new Vector4(i, 0, 0, 0), uint u => new Vector4(u, 0, 0, 0),
                bool b => new Vector4(b ? 1 : 0, 0, 0, 0), Enum en => new Vector4(Convert.ToInt64(en), 0, 0, 0),
                Vector2 v2 => new Vector4(v2, 0, 0), Vector3 v3 => new Vector4(v3, 0), Vector4 v4 => v4, _ => Vector4.Zero,
            };
            var mode = pt.ValueType is CutscenePropertyType.Bool or CutscenePropertyType.Int ? CutsceneInterpolation.Constant : CutsceneInterpolation.Auto;
            for (int c = 0; c < pt.Channels.Length; c++) pt.Channels[c].AddKey(frame, c switch { 0 => v.X, 1 => v.Y, 2 => v.Z, _ => v.W }, mode);
            break;
        }
        default:
            return false;
        }
        Select(SelectionKind.Key, binding, track, frame);
        Asset.FitLength();
        Changed();
        Commit();
        return true;
    }

    // 回転のキー : 前のキーに近いオイラー角を選ぶ (179 度 → -179 度で 1 周回らないように)
    private static Vector3 nearEuler(CutsceneTransformTrack tt, int frame, Quaternion rotation)
    {
        var euler = CutsceneMath.ToEulerDegrees(rotation);
        var reference = new Vector3(tt.Rotation[0].Evaluate(frame, euler.X), tt.Rotation[1].Evaluate(frame, euler.Y), tt.Rotation[2].Evaluate(frame, euler.Z));
        static float near(float value, float target) => value + MathF.Round((target - value) / 360f) * 360f;
        // 同じ回転のまま、参照に近い角度に (ピッチが ±90 を超える表し方は使わない)
        return new Vector3(near(euler.X, reference.X), near(euler.Y, reference.Y), near(euler.Z, reference.Z));
    }

    /// <summary>そのフレームのキー (全部の曲線) を別のフレームへ動かす。動かした先にキーがある曲線は動かさない。戻り値 = 動かしたか</summary>
    public bool MoveKeys(int binding, int track, int from, int to)
    {
        var t = TrackAt(binding, track);
        if (t == null || from == to) return false;
        var curves = CurvesOf(t);
        if (curves.Any(c => hasKey(c, to))) return false;
        foreach (var c in curves)
        {
            var i = indexOf(c, from);
            if (i < 0) continue;
            var k = c[i];
            k.Frame = to;
            c.SetKey(i, k);
        }
        if (Selection == SelectionKind.Key && SelectedFrame == from) SelectedFrame = to;
        Changed();
        return true;
    }

    public void DeleteKeys(int binding, int track, int frame)
    {
        var t = TrackAt(binding, track);
        if (t == null) return;
        foreach (var c in CurvesOf(t)) c.RemoveKey(frame);
        Select(SelectionKind.Track, binding, track);
        Changed();
        Commit();
    }

    /// <summary>キーの補い方を変える (そのフレームの全部の曲線)</summary>
    public void SetInterpolation(int binding, int track, int frame, CutsceneInterpolation interpolation)
    {
        foreach (var c in CurvesOf(TrackAt(binding, track)))
        {
            var i = indexOf(c, frame);
            if (i < 0) continue;
            var k = c[i];
            k.Interpolation = interpolation;
            c.SetKey(i, k);
        }
        Changed();
    }

    private static bool hasKey(CutsceneCurve c, int frame) => indexOf(c, frame) >= 0;

    private static int indexOf(CutsceneCurve c, int frame)
    {
        var keys = c.Keys;
        for (int i = 0; i < keys.Length; i++) if (keys[i].Frame == frame) return i;
        return -1;
    }

    // ---------------------------------------------------------------------
    // 区間 / イベント
    // ---------------------------------------------------------------------

    /// <summary>区間を足す (Activation / Animation / Audio / CameraCut)。戻り値 = 番号</summary>
    public int AddSection(int binding, int track, int start, int length = 30)
    {
        var t = TrackAt(binding, track);
        int index;
        switch (t)
        {
        case CutsceneActivationTrack a: a.AddSection(start, start + length); index = a.Sections.Count - 1; break;
        case CutsceneAnimationTrack an: an.AddSection(start, start + length, ""); index = an.Sections.Count - 1; break;
        case CutsceneAudioTrack au: au.AddSection(start, start + length, ""); index = au.Sections.Count - 1; break;
        case CutsceneCameraCutTrack c:
            c.AddSection(start, start + length, Asset!.Bindings.FirstOrDefault(b => isCamera(b))?.Name ?? "");
            index = c.Sections.Count - 1;
            break;
        // v3.4
        case CutsceneSubCutsceneTrack st: st.AddSection(start, start + length, ""); index = st.Sections.Count - 1; break;
        case CutsceneSpriteAnimationTrack sp: sp.AddSection(start, start + length, ""); index = sp.Sections.Count - 1; break;
        case CutsceneVfxTrack vt: vt.AddSection(start, start + length); index = vt.Sections.Count - 1; break;   // v5.7
        case CutsceneSubtitleTrack su: su.AddSection(start, start + length, "Subtitle"); index = su.Sections.Count - 1; break;
        default: return -1;
        }
        if (t is CutsceneAudioTrack or CutsceneAnimationTrack or CutsceneSubCutsceneTrack) Changed(structure: true);   // 音のボイスの数 / アニメの読み込みは結び直す
        else Changed();
        Asset!.FitLength();
        Select(SelectionKind.Section, binding, track, index: index);
        Commit();
        return index;
    }

    public static IList<CutsceneSection>? SectionsOf(CutsceneTrack? track) => track switch
    {
        CutsceneActivationTrack a => a.Sections,
        CutsceneAnimationTrack an => an.Sections.Cast<CutsceneSection>().ToList(),
        CutsceneAudioTrack au => au.Sections.Cast<CutsceneSection>().ToList(),
        CutsceneCameraCutTrack c => c.Sections.Cast<CutsceneSection>().ToList(),
        CutsceneSubCutsceneTrack st => st.Sections.Cast<CutsceneSection>().ToList(),        // v3.4
        CutsceneSpriteAnimationTrack sp => sp.Sections.Cast<CutsceneSection>().ToList(),
        CutsceneVfxTrack vt => vt.Sections.Cast<CutsceneSection>().ToList(),   // v5.7
        CutsceneSubtitleTrack su => su.Sections.Cast<CutsceneSection>().ToList(),
        _ => null,
    };

    /// <summary>区間を動かす / 伸ばす (start / end は新しい値。end は start より後)</summary>
    public void SetSection(int binding, int track, int index, int start, int end)
    {
        var sections = SectionsOf(TrackAt(binding, track));
        if (sections == null || index < 0 || index >= sections.Count) return;
        var s = sections[index];
        s.Start = start;
        s.End = Math.Max(start + 1, end);
        Changed();
    }

    public void RemoveSection(int binding, int track, int index)
    {
        var t = TrackAt(binding, track);
        switch (t)
        {
        case CutsceneActivationTrack a when index < a.Sections.Count: a.Sections.RemoveAt(index); break;
        case CutsceneAnimationTrack an when index < an.Sections.Count: an.Sections.RemoveAt(index); break;
        case CutsceneAudioTrack au when index < au.Sections.Count: au.Sections.RemoveAt(index); break;
        case CutsceneCameraCutTrack c when index < c.Sections.Count: c.Sections.RemoveAt(index); break;
        case CutsceneSubCutsceneTrack st when index < st.Sections.Count: st.Sections.RemoveAt(index); break;   // v3.4
        case CutsceneSpriteAnimationTrack sp when index < sp.Sections.Count: sp.Sections.RemoveAt(index); break;
        case CutsceneVfxTrack vt when index < vt.Sections.Count: vt.Sections.RemoveAt(index); break;   // v5.7
        case CutsceneSubtitleTrack su when index < su.Sections.Count: su.Sections.RemoveAt(index); break;
        default: return;
        }
        Select(SelectionKind.Track, binding, track);
        Changed(structure: true);
        Commit();
    }

    public int AddEvent(int binding, int track, int frame, string name = "Event")
    {
        if (TrackAt(binding, track) is not CutsceneEventTrack et) return -1;
        et.AddKey(frame, name);
        var index = et.Keys.FindLastIndex(k => k.Frame == frame);
        Select(SelectionKind.Event, binding, track, index: index);
        Asset!.FitLength();
        Changed();
        Commit();
        return index;
    }

    /// <summary>イベントのフレームを変える (並べ直す)。戻り値 = 新しい番号</summary>
    public int MoveEvent(int binding, int track, int index, int frame)
    {
        if (TrackAt(binding, track) is not CutsceneEventTrack et || index < 0 || index >= et.Keys.Count) return index;
        var key = et.Keys[index];
        et.Keys.RemoveAt(index);
        et.AddKey(frame, key.Name, key.Argument);
        var moved = et.Keys.FindLastIndex(k => k.Frame == frame && k.Name == key.Name);
        if (Selection == SelectionKind.Event && SelectedIndex == index) SelectedIndex = moved;
        Changed();
        return moved;
    }

    public void RemoveEvent(int binding, int track, int index)
    {
        if (TrackAt(binding, track) is not CutsceneEventTrack et || index < 0 || index >= et.Keys.Count) return;
        et.Keys.RemoveAt(index);
        Select(SelectionKind.Track, binding, track);
        Changed();
        Commit();
    }

    // ---------------------------------------------------------------------
    // 役の物 / 確認
    // ---------------------------------------------------------------------

    private bool isCamera(CutsceneBinding b)
    {
        var e = EntityOf(Asset!.Bindings.IndexOf(b));
        return !e.IsNull && _engine.World.IsAlive(e) && _engine.World.Has<Camera>(e);
    }

    /// <summary>確認に使う CutscenePlayer (このカットシーンを持つ物。役の差し替えを使う。無ければ Entity.Null)</summary>
    public Entity PreviewPlayer
    {
        get
        {
            if (Asset == null) return Entity.Null;
            var world = _engine.World;
            var selected = SelectedEntity?.Invoke() ?? Entity.Null;
            if (!selected.IsNull && world.IsAlive(selected) && world.Has<CutscenePlayer>(selected) && world.Get<CutscenePlayer>(selected).Cutscene == Asset) return selected;
            var pool = world.GetPool<CutscenePlayer>();
            for (int i = 0; i < pool.Count; i++) if (pool.Components[i].Cutscene == Asset) return pool.Entities[i];
            return Entity.Null;
        }
    }

    /// <summary>役に結ばれている物 (確認中は確認が結んだ物。無ければ、差し替え → Id → 名前の順に探す)</summary>
    public Entity EntityOf(int binding)
    {
        if (Asset == null || binding < 0 || binding >= Asset.Bindings.Count) return Entity.Null;
        var b = Asset.Bindings[binding];
        var preview = _engine.CutscenePreview;
        if (preview.IsActive && preview.Cutscene == Asset && preview.BoundEntity(b.Name) is { IsNull: false } bound) return bound;
        var world = _engine.World;
        var player = PreviewPlayer;
        if (!player.IsNull && world.Get<CutscenePlayer>(player).Bindings is { } overrides)
            foreach (var o in overrides) if (o.Name == b.Name && o.Target.IsValid && ReferenceEquals(o.Target.World, world)) return o.Target;
        if (b.Kind != CutsceneBindingKind.Scene) return Entity.Null;   // Spawn は確認 / 再生の間だけある (上の BoundEntity)
        var e = world.FindById(b.SceneObject);
        if (e.IsNull && !string.IsNullOrEmpty(b.ObjectName)) e = world.Find(b.ObjectName, includeInactive: true);
        return e;
    }

    /// <summary>確認を終えて、書いた値を元に戻す</summary>
    public void EndPreview()
    {
        var preview = _engine.CutscenePreview;
        if (preview.IsActive && (Asset == null || preview.Cutscene == Asset)) preview.End();
        _written.Clear();
        _shownFrame = float.NaN;
    }

    /// <summary>毎フレーム (窓が開いている間) : 再生を進め、自動キー、確認の値を書く</summary>
    internal void UpdatePreview(float deltaTime)
    {
        if (Asset == null) return;
        if (Playing && Asset.FrameRate > 0)
        {
            Frame += deltaTime * Asset.FrameRate * Speed;
            if (Frame > Asset.Length) { if (Loop && Asset.Length > 0) Frame %= Asset.Length; else { Frame = Asset.Length; Playing = false; } }
        }
        Frame = Math.Clamp(Frame, 0, Math.Max(0, Asset.Length));
        if (_engine.IsPlaying || !PreviewInScene) { EndPreview(); return; }
        if (AutoKey && !Playing && Frame == _shownFrame) autoKey();
        _engine.CutscenePreview.Show(Asset, Frame / Asset.FrameRate, PreviewPlayer, PreviewAudioSettings());   // v4.6 : 音も
        _shownFrame = Frame;
        rememberWritten();
    }

    // 確認が書いた Transform を覚える (次のフレームで違っていたら、ユーザーが動かした)
    private void rememberWritten()
    {
        _written.Clear();
        var world = _engine.World;
        for (int b = 0; b < Asset!.Bindings.Count; b++)
        {
            if (!Asset.Bindings[b].Tracks.Any(t => t is CutsceneTransformTrack)) continue;
            var e = EntityOf(b);
            if (e.IsNull || !world.IsAlive(e) || !world.Has<Transform>(e)) continue;
            var t = world.Get<Transform>(e);
            _written[Asset.Bindings[b].Name] = (e, t.Position, t.Rotation, t.Scale);
        }
    }

    // 自動キー : 確認が書いた後に Transform が変わった役 (シーンビューで動かした) に、今の時間のキーを打つ
    private void autoKey()
    {
        var world = _engine.World;
        for (int b = 0; b < Asset!.Bindings.Count; b++)
        {
            var binding = Asset.Bindings[b];
            if (!_written.TryGetValue(binding.Name, out var w) || !world.IsAlive(w.Entity) || !world.Has<Transform>(w.Entity)) continue;
            var t = world.Get<Transform>(w.Entity);
            bool moved = Vector3.DistanceSquared(t.Position, w.Position) > 1e-10f || MathF.Abs(Quaternion.Dot(t.Rotation, w.Rotation)) < 0.9999999f ||
                         Vector3.DistanceSquared(t.Scale, w.Scale) > 1e-10f;
            if (!moved) continue;
            var track = binding.Tracks.FindIndex(x => x is CutsceneTransformTrack);
            if (track >= 0) KeyCurrent(b, track);
        }
    }
}
