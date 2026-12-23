using System.Collections;
using System.Numerics;
using System.Reflection;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// インスペクター (ED3)。選んだエンティティのコンポーネントを、ED1 の型の情報 (ComponentRegistry) から自動で並べる
//   - 値の種類ごとの部品 : 数 (Range ならスライダー) / 真偽 / 文字列 / 列挙 (Flags はチェックの並び) / ベクトル (名前に Color が
//     入っていれば色) / 回転 (オイラー角の度) / エンティティ (物の欄。v1.18 で Hierarchy から落とせる / Ping / 選ぶ窓) / アセット (パス。Enter で読み込む) / 入れ子の struct / 配列
//   - 変えた値はその場でコンポーネントに書き戻す (次のフレームから効く)
//   - コンポーネントを足す (IComponent の一覧) / 外す (見出しの右クリック)
//   - 変更はすべて元に戻せる (ED4。UndoStack に「前の値 → 後の値」を積む。ドラッグ中の変更は 1 つにまとめる)
//   ※ユーザーの独自のインスペクターは ED7
// ==========================================================================
internal sealed partial class Inspector
{
    private readonly Engine _engine;
    private readonly UndoStack _undo;
    // 値を書いた時 (entity, 型, 前の JSON, 後の JSON)。エディターがプレハブの変えた値の印に使う (ED8)
    public Action<Entity, Type, string?, string>? Written;
    // コンポーネントの右クリック > Open Reference (ED9。スクリプトリファレンスで型を出す)
    public Action<Type>? OpenReference;
    // v3.0 : コンポーネントの右クリック > Open Manual (ヘルプの窓でマニュアルのその説明を出す)
    public Action<Type>? OpenManual;
    /// <summary>
    /// v1.14 S3 : 編集できない理由 (サブシーンの中の物など。null なら編集できる)。理由があれば、上に出して全部の欄を触れなくする
    /// (サブシーンの中の物はメインシーンに保存されないので、ここで変えても残らないため)
    /// </summary>
    public Func<Entity, string?>? ReadOnlyReason;
    /// <summary>v1.14 S3 : 編集できない物の「元のシーンを開く」ボタン (null なら出さない)</summary>
    public Action<Entity>? OpenOwningScene;
    /// <summary>v1.14 S3 : SubScene の下に出す、読み込みの状態とボタン (EditorApp が描く)</summary>
    public Action<Entity>? DrawSubSceneInfo;
    /// <summary>v3.3 : CutscenePlayer の下に出すボタン (EditorApp が描く)</summary>
    public Action<Entity>? DrawCutscenePlayerInfo;
    // コリジョンアセットの欄をダブルクリック : コリジョンの窓で開く (v1.9)
    public Action<string>? OpenCollision;
    public Action<string>? OpenBonePhysics;   // v6.6 BP4 : Bone Physics Editor
    public Action<string>? OpenSpriteAnimation;   // v2.4 : アセットの欄をダブルクリック
    private World World => _engine.World;
    private string _addFilter = "";
    private readonly Dictionary<(int, string), Vector3> _eulerCache = new();   // 回転をオイラー角で触っている間の値 (行き来でぶれないように)

    public Inspector(Engine engine, UndoStack undo)
    {
        _engine = engine;
        _undo   = undo;
        // 拡張 (ComponentEditor.DrawDefaultInspector) から既定のインスペクターを描けるように (ED7)
        EditorExtensions.DrawDefault = (ref object component, Entity owner) => drawDefault(ref component, ComponentRegistry.Get(component.GetType()), owner);
        registerEngineAssetFields();   // v1.20 GO3 : アセットの欄の表 (Inspector.AssetField.cs)
    }

    // 既定のインスペクター : 全部のフィールド (以前は Draw の中に書いていた。拡張からも使うので分けた。ED7)
    private bool drawDefault(ref object boxed, ComponentType type, Entity entity)
    {
        var changed = false;
        foreach (var field in type.Fields)
        {
            if (field.HideInInspector) continue;
            if (field.Header != null) ImGui.SeparatorText(field.Header);
            var value = field.GetValue(boxed);
            if (drawValue(field.Name, field.FieldType, ref value, field.Range, entity, field))
            {
                field.SetValue(boxed, value);
                changed = true;
            }
            if (field.Tooltip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(field.Tooltip);
        }
        if (type.Fields.Count == 0) ImGui.TextDisabled("(no values)");
        return changed;
    }

    // コンポーネントの値を書いて、元に戻す記録を積む (before は書く前に取っておいた値)
    private void write(Entity entity, Type type, object boxed, string? before)
    {
        before ??= World.GetPool(type).Has(entity.Id) ? SceneSerializer.SaveComponent(World, entity, type) : null;
        EditorWorld.WriteComponent(World, entity, type, boxed);
        var id = EditorWorld.IdOf(World, entity);
        var after = SceneSerializer.SaveComponent(World, entity, type);
        _undo.Record(new ComponentEdit(id, type, before, after), (id, type));
        Written?.Invoke(entity, type, before, after);   // プレハブの置いた物なら、変えた値の印を付ける (ED8)
    }

    /// <summary>確認用 (v8.3) : 最後に Draw した物と、そのフレーム</summary>
    internal Entity LastDrawn { get; private set; }
    internal int LastDrawnFrame { get; private set; }

    public void Draw(Entity entity)
    {
        LastDrawn = entity;
        LastDrawnFrame = ImGui.GetFrameCount();
        if (!World.IsAlive(entity))
        {
            ImGui.TextDisabled("Nothing selected");
            return;
        }
        // v1.14 S3 : サブシーンの中の物は見るだけ (理由と、元のシーンを開くボタン)
        if (ReadOnlyReason?.Invoke(entity) is { } reason)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.78f, 0.68f, 1.0f, 1.0f));
            ImGui.TextWrapped(reason);
            ImGui.PopStyleColor();
            if (OpenOwningScene != null && ImGui.Button("Open Its Scene")) OpenOwningScene(entity);
            ImGui.Separator();
            ImGui.BeginDisabled();
            try { drawEntity(entity); }
            finally { ImGui.EndDisabled(); }
            return;
        }
        drawEntity(entity);
    }

    private void drawEntity(Entity entity)
    {

        // ---------- エンティティ (名前 / 有効) ----------
        if (!World.Has<EntityInfo>(entity)) World.Add(entity, new EntityInfo($"Entity {entity.Id}"));
        var info = World.Get<EntityInfo>(entity);
        var active = info.Active;
        if (ImGui.Checkbox("##active", ref active)) write(entity, typeof(EntityInfo), info with { Active = active }, null);
        ImGui.SameLine();
        var name = info.Name ?? "";
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##name", ref name, 256)) write(entity, typeof(EntityInfo), info with { Name = name }, null);
        // v1.5 : レイヤー (Unity の GameObject の Layer。カメラの Culling Mask で写すかが決まる)
        object? layerValue = info.Layer;
        ImGui.SetNextItemWidth(180.0f);
        if (drawLayer("Layer", ref layerValue, info.Layer) && layerValue is int newLayer) write(entity, typeof(EntityInfo), info with { Layer = newLayer }, null);
        // v1.18 : タグ (Unity の GameObject の Tag。FindWithTag で探せる)
        ImGui.SameLine();
        object? tagValue = info.Tag;
        ImGui.SetNextItemWidth(160.0f);
        if (drawTag("Tag", ref tagValue, info.Tag)) write(entity, typeof(EntityInfo), info with { Tag = tagValue as string }, null);
        ImGui.SameLine();
        ImGui.TextDisabled($"Id {info.Id}");
        ImGui.Separator();

        // ---------- コンポーネント ----------
        IComponentPool? remove = null;
        foreach (var pool in World.Pools.ToList())
        {
            if (!pool.Has(entity.Id) || pool.ComponentType == typeof(EntityInfo) || pool.ComponentType == typeof(PrefabLink)) continue;   // PrefabLink は上の見出しで (ED8)
            var type = ComponentRegistry.Get(pool.ComponentType);
            ImGui.PushID(type.TypeName);
            var open = ImGui.CollapsingHeader(type.DisplayName, ImGuiTreeNodeFlags.DefaultOpen);
            if (ImGui.BeginPopupContextItem("component"))
            {
                if (ImGui.MenuItem("Remove Component")) remove = pool;
                if (ImGui.MenuItem("Open Reference")) OpenReference?.Invoke(pool.ComponentType);   // ED9
                if (ImGui.MenuItem("Open Manual")) OpenManual?.Invoke(pool.ComponentType);   // v3.0
                ImGui.EndPopup();
            }
            if (open)
            {
                var boxed = pool.GetBoxed(entity.Id);
                bool changed;
                if (EditorExtensions.EditorFor(pool.ComponentType) is { } custom)
                {
                    // 独自のインスペクター (ED7)。例外はここで止めて、赤い字で出す (エディターは止めない)
                    custom.Entity = entity;
                    try { changed = custom.OnInspectorGUI(ref boxed); }
                    catch (Exception ex) { ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), $"{custom.GetType().Name} : {ex.Message}"); changed = false; }
                }
                else
                {
                    changed = drawDefault(ref boxed, type, entity);
                }
                if (changed) write(entity, pool.ComponentType, boxed, null);
                if (pool.ComponentType == typeof(SubScene)) DrawSubSceneInfo?.Invoke(entity);   // v1.14 S3 : 読み込みの状態とボタン
                if (pool.ComponentType == typeof(CutscenePlayer)) DrawCutscenePlayerInfo?.Invoke(entity);   // v3.3
                if (pool.ComponentType == typeof(AudioSource)) drawAudioSourceInfo(entity);   // v4.2 : 減衰のグラフ / 仮想ボイスか
                if (pool.ComponentType == typeof(VisualEffect)) drawVisualEffectInfo(entity);   // v5.1 VX1 : ▶ / 状態 / パラメーター
                if (pool.ComponentType == typeof(ParticleEmitter)) drawParticleEmitterInfo(entity);   // v5.1 VX1 : Convert to Visual Effect
                if (pool.ComponentType == typeof(BonePhysics)) drawBonePhysicsInfo(entity);   // v6.6 BP4 : 結べた鎖 / 注意 / Open Bone Physics Editor
                if (pool.ComponentType == typeof(Animator)) drawAnimatorInfo(entity);   // AN3   // 以前は pool.SetBoxed (元に戻せず、Static な物の行列も作り直されなかった)
                if (pool.ComponentType == typeof(MeshRenderer)) drawMeshRendererLod(entity);   // v7.6 ST2 : 今の LOD / 確認用に固定
                if (pool.ComponentType == typeof(Attachment)) drawAttachmentInfo(entity);   // v7.4 : 付いている物 / 状態 / Set Offset From Current
                if (pool.ComponentType == typeof(Live2DModel)) drawLive2DModelInfo(entity);   // v7.10 L2D3 : 状態 / プレビュー / モーション / 表情 / パラメーター / 当たり
            }
            ImGui.PopID();
        }
        if (remove != null)
        {
            var id = EditorWorld.IdOf(World, entity);
            var before = SceneSerializer.SaveComponent(World, entity, remove.ComponentType);
            remove.Remove(entity.Id);
            _undo.Record(new ComponentEdit(id, remove.ComponentType, before, null));
        }

        // ---------- コンポーネントを足す ----------
        ImGui.Spacing();
        if (ImGui.Button("Add Component", new Vector2(-1, 0))) ImGui.OpenPopup("add");
        if (ImGui.BeginPopup("add"))
        {
            ImGui.SetNextItemWidth(240);
            ImGui.InputTextWithHint("##filter", "Search", ref _addFilter, 64);
            foreach (var type in ComponentRegistry.KnownComponents())
            {
                if (type.Hidden || World.GetPool(type.Type).Has(entity.Id)) continue;
                var label = string.IsNullOrEmpty(type.Category) ? type.DisplayName : $"{type.Category}/{type.DisplayName}";
                if (_addFilter.Length > 0 && !label.Contains(_addFilter, StringComparison.OrdinalIgnoreCase)) continue;
                if (ImGui.Selectable(label))
                {
                    World.GetPool(type.Type).SetBoxed(entity, type.CreateDefault());
                    var id = EditorWorld.IdOf(World, entity);
                    _undo.Record(new ComponentEdit(id, type.Type, null, SceneSerializer.SaveComponent(World, entity, type.Type)));
                    ImGui.CloseCurrentPopup();
                }
            }
            ImGui.EndPopup();
        }
    }

    // ---------------------------------------------------------------------
    // スクリプトを付ける (v1.3。Project の .cs を Inspector へドラッグ。Unity と同じ)
    //   .cs の中の「struct 名前 : ... IComponent」を探し、ビルド済みの同じ型 (名前空間も同じ) を足す (元に戻せる)
    //   戻り値 = 足した型。持っている物は足さない。まだビルドされていない / コンポーネントが無い時は Console に出す
    // ---------------------------------------------------------------------
    public List<Type> AttachScript(Entity entity, string scriptFile)
    {
        var added = new List<Type>();
        var name = Path.GetFileName(scriptFile);
        if (!World.IsAlive(entity)) { Console.WriteLine($"[Inspector] Select an object to attach {name}"); return added; }
        string text;
        try { text = File.ReadAllText(scriptFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.WriteLine($"[Inspector] Cannot read {name} : {ex.Message}"); return added; }
        var ns = System.Text.RegularExpressions.Regex.Match(text, @"^\s*namespace\s+([\w.]+)", System.Text.RegularExpressions.RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : null;
        var names = System.Text.RegularExpressions.Regex.Matches(text, @"\bstruct\s+(\w+)\s*:[^{]*\bIComponent\b").Select(x => x.Groups[1].Value).Distinct().ToList();
        if (names.Count == 0) { Console.WriteLine($"[Inspector] {name} has no component (struct ... : IComponent)"); return added; }
        var known = ComponentRegistry.KnownComponents().ToList();
        foreach (var typeName in names)
        {
            var type = known.FirstOrDefault(t => t.Type.Name == typeName && (ns == null || t.Type.Namespace == ns));
            if (type == null) { Console.WriteLine($"[Inspector] {typeName} is not built yet (wait for the scripts to compile)"); continue; }
            if (World.GetPool(type.Type).Has(entity.Id)) continue;
            World.GetPool(type.Type).SetBoxed(entity, type.CreateDefault());
            var id = EditorWorld.IdOf(World, entity);
            _undo.Record(new ComponentEdit(id, type.Type, null, SceneSerializer.SaveComponent(World, entity, type.Type)));
            added.Add(type.Type);
            Console.WriteLine($"[Inspector] Added {type.DisplayName} from {name}");
        }
        return added;
    }

    // 値 1 つ分の部品。戻り値 : 変えたか
    private bool drawValue(string label, Type type, ref object? value, RangeAttribute? range, Entity owner, ComponentField? field = null)
    {
        // レイヤー (ED6) : 名前は ProjectSettings から
        if (field?.IsLayer == true && value is int layer) return drawLayer(label, ref value, layer);
        if (field?.IsLayerMask == true && value is uint mask) return drawLayerMask(label, ref value, mask);
        if (field?.IsTag == true && type == typeof(string)) return drawTag(label, ref value, value as string);   // v1.18
        if (field?.IsAudioBus == true && type == typeof(string)) return drawAudioBus(label, ref value, value as string);   // v4.4
        // v2.0 UD2 : UserData の中 (入れ子の struct / リストの中も) のシーンの物への参照は触れない (保存されないので)
        if (_drawingUserData && UserDataTypes.IsSceneReference(type))
        {
            ImGui.BeginDisabled();
            ImGui.LabelText(label, "(scene objects cannot be referenced)");
            ImGui.EndDisabled();
            return false;
        }
        // v1.20 GO3 : ComponentRef<T> (T を持つ物だけの物の欄)
        if (value is IEntityRef reference && EntityRefs.IsEntityRef(type))
            return drawObjectField(label, type, ref value, reference.World == null || ReferenceEquals(reference.World, World) ? reference.Entity : Entity.Null, owner, reference.ComponentType);
        // v2.0 UD2 : UserData (別のアセット)。派生クラス全部をここで扱う (型ごとに表に入れない。同じ型のファイルだけを選べる)
        if (typeof(UserData).IsAssignableFrom(type)) return drawUserDataField(label, type, ref value);
        // v1.20 GO3 : アセット (表から。以前は下の switch に型ごとに並べていた)
        if (FindAssetField(type) is { } assetField)
            return drawAssetField(label, assetField.Kinds, assetField.PathOf(value), ref value, assetField.Load, type, assetField.OnDoubleClick);

        switch (value)
        {
        case float f:
            if (range != null ? ImGui.SliderFloat(label, ref f, range.Min, range.Max) : ImGui.DragFloat(label, ref f, 0.01f)) { value = f; return true; }
            return false;
        case double d:
            var df = (float)d;
            if (ImGui.DragFloat(label, ref df, 0.01f)) { value = (double)df; return true; }
            return false;
        case int i:
            if (range != null ? ImGui.SliderInt(label, ref i, (int)range.Min, (int)range.Max) : ImGui.DragInt(label, ref i)) { value = i; return true; }
            return false;
        case uint u:
            var ui = (int)Math.Min(u, int.MaxValue);
            if (u > int.MaxValue) { ImGui.LabelText(label, $"0x{u:X8}"); return false; }   // ビットの値 (CollideWith の全部など)
            if (ImGui.DragInt(label, ref ui, 1.0f, 0, int.MaxValue)) { value = (uint)ui; return true; }
            return false;
        case bool b:
            if (ImGui.Checkbox(label, ref b)) { value = b; return true; }
            return false;
        case string s:
            if (ImGui.InputText(label, ref s, 512)) { value = s; return true; }
            // v1.4 : [AssetPath] の欄は Project からアセットを落とせる
            if (field?.AssetPathKind is { } kind && ImGui.BeginDragDropTarget())
            {
                var dropped = ProjectPanel.AcceptDrop(kind);
                ImGui.EndDragDropTarget();
                if (dropped != null) { value = dropped.Path; return true; }
            }
            if (field?.AssetPathKind != null && ImGui.IsItemHovered()) ImGui.SetTooltip($"Drop a {field.AssetPathKind} from Project (empty = default)");
            return false;
        case Enum e:
            return drawEnum(label, type, ref value, e);
        case Vector2 v2:
            if (ImGui.DragFloat2(label, ref v2, 0.01f)) { value = v2; return true; }
            return false;
        case Vector3 v3:
            if (label.Contains("Color") ? ImGui.ColorEdit3(label, ref v3, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR) : ImGui.DragFloat3(label, ref v3, 0.01f)) { value = v3; return true; }
            return false;
        case Vector4 v4:
            if (label.Contains("Color") ? ImGui.ColorEdit4(label, ref v4, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR) : ImGui.DragFloat4(label, ref v4, 0.01f)) { value = v4; return true; }
            return false;
        case Quaternion q:
            return drawRotation(label, ref value, q, owner);
        case Entity target:   // v1.18 GO2 : 物の欄 (Hierarchy から落とす / Ping / 選ぶ窓。Inspector.ObjectField.cs)。以前は一覧から選ぶだけだった
            return drawObjectField(label, type, ref value, target, owner);
        case GameObject gameObject:   // v1.18
            return drawObjectField(label, type, ref value, gameObject.World == null || ReferenceEquals(gameObject.World, World) ? gameObject.Entity : Entity.Null, owner);
        case Guid g:
            ImGui.LabelText(label, g.ToString());
            return false;
        case null when type.IsArray:   // v1.9 : まだ作っていない配列 (struct の既定値) は空の配列にして出す
        {
            var empty = Array.CreateInstance(type.GetElementType()!, 0);
            object? boxed = empty;
            if (drawList(label, empty, ref boxed, owner)) { value = boxed; return true; }
            return false;
        }
        case IList list:
            return drawList(label, list, ref value, owner);
        }
        if (value != null && type.IsValueType)
        {
            // 入れ子の struct
            var changed = false;
            if (ImGui.TreeNode(label))
            {
                foreach (var inner in ComponentType.SerializedFields(type))
                {
                    if (inner.HideInInspector) continue;
                    if (inner.Header != null) ImGui.SeparatorText(inner.Header);
                    var innerValue = inner.GetValue(value);
                    if (drawValue(inner.Name, inner.FieldType, ref innerValue, inner.Range, owner, inner))
                    {
                        inner.SetValue(value, innerValue);   // value は箱に入れたコピーなので、そのまま書ける
                        changed = true;
                    }
                    if (inner.Tooltip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(inner.Tooltip);
                }
                ImGui.TreePop();
            }
            return changed;
        }
        // v2.0 UD2 : UserData の中の [Serializable] なクラス (中身はその場で書き換える。シーンのコンポーネントでは保存されないので、UserData の時だけ)
        if (_drawingUserData && UserDataTypes.IsSerializableClass(type)) return drawSerializableClass(label, type, ref value, owner);
        ImGui.LabelText(label, value?.ToString() ?? "(null)");
        return false;
    }

    private static bool drawEnum(string label, Type type, ref object? value, Enum current)
    {
        var names  = Enum.GetNames(type);
        var values = Enum.GetValues(type);
        if (type.IsDefined(typeof(FlagsAttribute), false))
        {
            // ビットの並び : 1 ビットの値だけチェックにする
            var bits = Convert.ToUInt64(current);
            var changed = false;
            if (ImGui.TreeNode($"{label} ({current})"))
            {
                for (int i = 0; i < names.Length; i++)
                {
                    var bit = Convert.ToUInt64(values.GetValue(i));
                    if (bit == 0 || (bit & (bit - 1)) != 0) continue;
                    var on = (bits & bit) != 0;
                    if (ImGui.Checkbox(names[i], ref on))
                    {
                        bits = on ? bits | bit : bits & ~bit;
                        changed = true;
                    }
                }
                ImGui.TreePop();
            }
            if (changed) value = Enum.ToObject(type, bits);
            return changed;
        }
        var index = Array.IndexOf(values, current);
        if (ImGui.Combo(label, ref index, names, names.Length))
        {
            value = values.GetValue(index);
            return true;
        }
        return false;
    }

    // 回転 : オイラー角 (度。Y → X → Z の順に回す = Quaternion.CreateFromYawPitchRoll)
    private bool drawRotation(string label, ref object? value, Quaternion q, Entity owner)
    {
        var key = (owner.Id, label);
        if (!_eulerCache.TryGetValue(key, out var euler) || Quaternion.Dot(fromEuler(euler), q) is < 0.99999f and > -0.99999f) euler = toEuler(q);
        var edited = euler;
        if (ImGui.DragFloat3(label, ref edited, 0.5f))
        {
            _eulerCache[key] = edited;
            value = fromEuler(edited);
            return true;
        }
        _eulerCache[key] = euler;
        return false;
    }

    private static Quaternion fromEuler(Vector3 degrees) =>
        Quaternion.CreateFromYawPitchRoll(degrees.Y * MathEx.Deg2Rad, degrees.X * MathEx.Deg2Rad, degrees.Z * MathEx.Deg2Rad);

    private static Vector3 toEuler(Quaternion q)
    {
        // CreateFromYawPitchRoll の逆 (pitch = X, yaw = Y, roll = Z)
        var sinPitch = 2.0f * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Abs(sinPitch) >= 1.0f ? MathF.CopySign(MathF.PI / 2, sinPitch) : MathF.Asin(sinPitch);
        float yaw   = MathF.Atan2(2.0f * (q.W * q.Y + q.X * q.Z), 1.0f - 2.0f * (q.X * q.X + q.Y * q.Y));
        float roll  = MathF.Atan2(2.0f * (q.W * q.Z + q.X * q.Y), 1.0f - 2.0f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch, yaw, roll) * MathEx.Rad2Deg;
    }

    private bool drawList(string label, IList list, ref object? value, Entity owner)
    {
        var elementType = list.GetType().IsArray ? list.GetType().GetElementType()! : list.GetType().GetGenericArguments()[0];
        var changed = false;
        if (ImGui.TreeNode($"{label} ({list.Count})"))
        {
            var removeAt = -1;
            for (int i = 0; i < list.Count; i++)
            {
                ImGui.PushID(i);
                var item = list[i];
                if (drawValue($"[{i}]", elementType, ref item, null, owner))
                {
                    // 写しを書き換えて差し替える (以前はその場で書き換えていたので、元に戻す記録の「前の値」まで変わってしまった)
                    if (!changed) list = copyList(list);
                    list[i] = item;
                    changed = true;
                }
                // 消す (ED6)
                if (ImGui.BeginPopupContextItem("item"))
                {
                    if (ImGui.MenuItem("Remove")) removeAt = i;
                    ImGui.EndPopup();
                }
                ImGui.PopID();
            }
            // 足す / 消す (ED6) : 配列は 1 つ長い / 短い写しを作って差し替える
            if (ImGui.SmallButton("+ Add")) { list = resizeList(list, elementType, list.Count, insert: true, _drawingUserData); changed = true; }
            if (list.Count > 0)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("(right click an item to remove it)");
            }
            if (removeAt >= 0) { list = resizeList(list, elementType, removeAt, insert: false); changed = true; }
            ImGui.TreePop();
        }
        if (changed) value = list;
        return changed;
    }

    // 1 個足した (最後に既定の値) / 1 個消した写し
    // v2.0 UD2 : userData = UserData の中のリスト ([Serializable] なクラスは空の物を作って足す。以前は null だった)
    private static IList resizeList(IList list, Type elementType, int index, bool insert, bool userData = false)
    {
        var items = list.Cast<object?>().ToList();
        if (insert) items.Add(elementType == typeof(string) ? "" : elementType.IsValueType || (userData && UserDataTypes.IsSerializableClass(elementType)) ? Activator.CreateInstance(elementType) : null);
        else items.RemoveAt(index);
        if (list is Array)
        {
            var array = Array.CreateInstance(elementType, items.Count);
            for (int i = 0; i < items.Count; i++) array.SetValue(items[i], i);
            return array;
        }
        var result = (IList)Activator.CreateInstance(list.GetType())!;
        foreach (var item in items) result.Add(item);
        return result;
    }

    // ---------------------------------------------------------------------
    // マテリアルのアセット (ED5)。値を変えるとすぐ C++ へ送り (同じマテリアルの物が全部変わる)、触り終わったらファイルに書く
    // ※アセットの変更は元に戻せない (シーンの変更ではないので UndoStack に積まない)
    // ---------------------------------------------------------------------
    private bool _materialDirty;
    private Material? _editingMaterial;

    public void DrawMaterial(Material material)
    {
        if (_editingMaterial != material) { saveMaterial(); _editingMaterial = material; }
        ImGui.Text(Path.GetFileName(material.Path));
        ImGui.TextDisabled(material.Path);
        ImGui.Separator();
        var changed = false;

        // ---------- 自分のシェーダー (SH2) ----------
        var shaderPath = material.Shader ?? "";
        var shaderEntered = ImGui.InputText("Shader", ref shaderPath, 512, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.BeginDragDropTarget())
        {
            if (ProjectPanel.AcceptDrop(AssetKind.Shader, AssetKind.ShaderGraph) is { } asset) { shaderPath = asset.Path; shaderEntered = true; }   // SH4 : グラフも
            ImGui.EndDragDropTarget();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Drop a shader (.hlsl) or a shader graph (.shadergraph.json) from Project (empty = the standard lit shader)");
        if (!string.IsNullOrEmpty(material.Shader))
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("x##shader")) { shaderPath = ""; shaderEntered = true; }
        }
        if (shaderEntered) { material.Shader = string.IsNullOrWhiteSpace(shaderPath) ? null : shaderPath; changed = true; }
        if (material.ShaderAsset is { } shader)
        {
            if (shader.Error != null)
            {
                ImGui.PushTextWrapPos();
                ImGui.TextColored(new System.Numerics.Vector4(1.0f, 0.45f, 0.4f, 1.0f), shader.IsValid ? "Compile error (the previous version is used) :" : "Compile error :");
                ImGui.TextUnformatted(firstErrors(shader.Error));
                ImGui.PopTextWrapPos();
            }
            ImGui.TextDisabled($"{(shader.Transparent ? "transparent" : "opaque")} / blend {shader.Blend} / cull {shader.Cull} / zwrite {(shader.DepthWrite ? "on" : "off")}");
            changed |= drawShaderValues(material, shader);
            if (changed)
            {
                material.Apply();
                _materialDirty = true;
            }
            if (_materialDirty && !ImGui.IsAnyItemActive()) saveMaterial();
            return;   // シェーダーが色を決めるので、共通のシェーダーの値は出さない
        }
        ImGui.Separator();
        var color = material.Color;
        if (ImGui.ColorEdit4("Color", ref color, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.AlphaBar)) { material.Color = color; changed = true; }
        var texture = material.Texture ?? "";
        var entered = ImGui.InputText("Texture", ref texture, 512, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.BeginDragDropTarget())
        {
            if (ProjectPanel.AcceptDrop(AssetKind.Texture) is { } asset) { texture = asset.Path; entered = true; }
            ImGui.EndDragDropTarget();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Drop a texture from Project (empty = white)");
        if (entered) { material.Texture = string.IsNullOrWhiteSpace(texture) ? null : texture; changed = true; }
        var metallic = material.Metallic;
        if (ImGui.SliderFloat("Metallic", ref metallic, 0.0f, 1.0f)) { material.Metallic = metallic; changed = true; }
        var roughness = material.Roughness;
        if (ImGui.SliderFloat("Roughness", ref roughness, 0.02f, 1.0f)) { material.Roughness = roughness; changed = true; }
        var transparent = material.Transparent;
        if (ImGui.Checkbox("Transparent", ref transparent)) { material.Transparent = transparent; changed = true; }
        var doubleSided = material.DoubleSided;
        if (ImGui.Checkbox("Double Sided", ref doubleSided)) { material.DoubleSided = doubleSided; changed = true; }
        if (changed)
        {
            material.Apply();
            _materialDirty = true;
        }
        if (_materialDirty && !ImGui.IsAnyItemActive()) saveMaterial();
        ImGui.Spacing();
        ImGui.TextDisabled("Drag this material from Project onto an object (Scene / Hierarchy) to use it.");
    }

    // v7.2 (TS1) : @group の値を写す / 貼る (マテリアルをまたいで。名前で合わせる)
    private static Dictionary<string, object>? _groupClipboard;
    internal static IReadOnlyDictionary<string, object>? GroupClipboard => _groupClipboard;   // テスト用

    /// <summary>v7.2 : まとまり (group = null なら見出しの無い物) の値を写す。無い値 (既定のまま) は写さない</summary>
    internal static void CopyGroupValues(Material material, ShaderAsset shader, string? group)
    {
        _groupClipboard = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var p in shader.Parameters.Where(x => x.Group == group))
            if (material.ShaderValues.TryGetValue(p.Name, out var v)) _groupClipboard[p.Name] = v;
            else _groupClipboard[p.Name] = DefaultMarker;
    }

    /// <summary>v7.2 : 写した値を貼る (同じ名前のパラメーターだけ。既定の値だった物は既定に戻す)。戻り値 = 変えた数</summary>
    internal static int PasteGroupValues(Material material, ShaderAsset shader)
    {
        if (_groupClipboard == null) return 0;
        var n = 0;
        foreach (var (name, value) in _groupClipboard)
        {
            if (!shader.Parameters.Any(p => p.Name == name)) continue;
            if (ReferenceEquals(value, DefaultMarker)) material.ShaderValues.Remove(name);
            else material.ShaderValues[name] = value;
            n++;
        }
        return n;
    }
    private static readonly object DefaultMarker = new();

    // v7.2 : @if の条件 (toggle の値。"!名前" は OFF の時)
    internal static bool ConditionMet(Material material, ShaderAsset shader, string? condition)
    {
        if (condition == null) return true;
        var negate = condition.StartsWith('!');
        var name = negate ? condition[1..] : condition;
        var param = shader.Parameters.FirstOrDefault(p => p.Name == name);
        var on = material.ShaderValues.TryGetValue(name, out var v) ? v is float f && f > 0.5f : param != null && param.DefaultValue.X > 0.5f;
        return negate ? !on : on;
    }

    // シェーダーのパラメーター (SH2)。値を変えたら true。既定の値に戻すのは右クリック
    //   v7.2 : @group の見出し (折りたたみ、右クリックで写す / 貼る / 既定に戻す) / toggle はチェックボックス / @tooltip / @if で隠す
    private static bool drawShaderValues(Material material, ShaderAsset shader)
    {
        var changed = false;
        if (shader.Parameters.Count > 0) ImGui.SeparatorText("Parameters");
        string? currentGroup = null;
        var groupOpen = true;
        foreach (var p in shader.Parameters)
        {
            if (p.Group != currentGroup)
            {
                currentGroup = p.Group;
                groupOpen = true;
                if (currentGroup != null)
                {
                    ImGui.PushID("group:" + currentGroup);
                    groupOpen = ImGui.CollapsingHeader(currentGroup, ImGuiTreeNodeFlags.DefaultOpen);
                    if (ImGui.BeginPopupContextItem("group_menu"))
                    {
                        if (ImGui.MenuItem("Copy group values")) CopyGroupValues(material, shader, currentGroup);
                        if (ImGui.MenuItem("Paste group values", _groupClipboard != null)) changed |= PasteGroupValues(material, shader) > 0;
                        if (ImGui.MenuItem("Reset group to defaults"))
                        {
                            foreach (var g in shader.Parameters.Where(x => x.Group == currentGroup)) changed |= material.ShaderValues.Remove(g.Name);
                        }
                        ImGui.EndPopup();
                    }
                    ImGui.PopID();
                }
            }
            if (!groupOpen || !ConditionMet(material, shader, p.Condition)) continue;
            ImGui.PushID(p.Name);
            if (currentGroup != null) ImGui.Indent(8.0f);
            material.ShaderValues.TryGetValue(p.Name, out var value);
            switch (p.Type)
            {
            case ShaderParamType.Float when p.Toggle:
            {
                var on = (value is float v ? v : p.DefaultValue.X) > 0.5f;
                if (ImGui.Checkbox(p.Name, ref on)) { material.ShaderValues[p.Name] = on ? 1.0f : 0.0f; changed = true; }
                break;
            }
            case ShaderParamType.Float:
            {
                var f = value is float v ? v : p.DefaultValue.X;
                var edited = p.Range is { } r ? ImGui.SliderFloat(p.Name, ref f, r.X, r.Y) : ImGui.DragFloat(p.Name, ref f, 0.01f);
                if (edited) { material.ShaderValues[p.Name] = f; changed = true; }
                break;
            }
            case ShaderParamType.Color:
            {
                var c = value is System.Numerics.Vector4 v ? v : p.DefaultValue;
                if (ImGui.ColorEdit4(p.Name, ref c, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.HDR | ImGuiColorEditFlags.AlphaBar)) { material.ShaderValues[p.Name] = c; changed = true; }
                break;
            }
            case ShaderParamType.Vector:
            {
                var c = value is System.Numerics.Vector4 v ? v : p.DefaultValue;
                if (ImGui.DragFloat4(p.Name, ref c, 0.01f)) { material.ShaderValues[p.Name] = c; changed = true; }
                break;
            }
            default:
            {
                var path = value as string ?? p.DefaultTexture ?? "";
                var entered = ImGui.InputText(p.Name, ref path, 512, ImGuiInputTextFlags.EnterReturnsTrue);
                if (p.Type == ShaderParamType.Texture && ImGui.BeginDragDropTarget())
                {
                    if (ProjectPanel.AcceptDrop(AssetKind.Texture) is { } asset) { path = asset.Path; entered = true; }
                    ImGui.EndDragDropTarget();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip((p.Tooltip != null ? p.Tooltip + "\n" : "") +   // v7.2
                                     (p.Type == ShaderParamType.Texture ? "Drop a texture (white = none)" : $"3D texture : builtin:{string.Join(" / builtin:", Noise3D.Kinds)} [:size]"));
                if (entered) { material.ShaderValues[p.Name] = path; changed = true; }
                break;
            }
            }
            if (p.Tooltip != null && !p.IsTexture && ImGui.IsItemHovered()) ImGui.SetTooltip(p.Tooltip);   // v7.2
            if (ImGui.BeginPopupContextItem("reset"))
            {
                if (ImGui.MenuItem("Reset to default")) { material.ShaderValues.Remove(p.Name); changed = true; }
                ImGui.EndPopup();
            }
            if (currentGroup != null) ImGui.Unindent(8.0f);
            ImGui.PopID();
        }
        return changed;
    }

    // コンパイラーの文から、エラーの行を最大 6 行
    internal static string firstErrors(string error) =>
        string.Join("\n", error.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase) || l.Contains(".hlsl")).Take(6)) is { Length: > 0 } lines ? lines : error;

    /// <summary>シェーダーのアセット (SH2。Project で .hlsl を選んだ時) : 設定 / パラメーター / エラー</summary>
    // ---------------------------------------------------------------------
    // FBX のアセット (AN1) : 種類 / 読めたか / 中身の数 / 気を付ける事 / ノードの木 (中を見る)
    // ---------------------------------------------------------------------
    public void DrawFbx(GameEngine.Fbx.FbxAsset fbx)
    {
        ImGui.Text(Path.GetFileName(fbx.Path));
        ImGui.TextDisabled(fbx.Path);
        ImGui.Text($"{fbx.Type} ({GameEngine.Fbx.FbxAsset.ExtensionOf(fbx.Type)})   {fbx.FileBytes / 1024.0:F1} KB   read in {fbx.LoadMilliseconds:F1} ms");
        ImGui.Separator();
        if (fbx.Error != null)
        {
            ImGui.PushTextWrapPos();
            ImGui.TextColored(new System.Numerics.Vector4(1.0f, 0.45f, 0.4f, 1.0f), "Cannot use this file :");
            ImGui.TextUnformatted(fbx.Error);
            ImGui.PopTextWrapPos();
        }
        else ImGui.TextColored(new System.Numerics.Vector4(0.5f, 1.0f, 0.5f, 1.0f), $"OK : a {fbx.Type.ToString().ToLowerInvariant()}");
        if (fbx.Summary.Count > 0 && ImGui.BeginTable("##fbx", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 120);
            ImGui.TableSetupColumn("Value");
            foreach (var (label, value) in fbx.Summary)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(label);
                ImGui.TableNextColumn(); ImGui.TextWrapped(value);
            }
            ImGui.EndTable();
        }
        foreach (var warning in fbx.Warnings) ImGui.TextColored(new System.Numerics.Vector4(1.0f, 0.8f, 0.3f, 1.0f), "! " + warning);
        // AN2 : モデルとして作った形 (置いた / 読んだ後)
        if (fbx.Type == GameEngine.Fbx.FbxAssetType.Model && fbx.IsValid)
        {
            ImGui.SeparatorText("Model");
            if (fbx.ModelData is { } model)
            {
                ImGui.Text($"{model.Positions.Count:N0} vertices / {model.TriangleCount:N0} triangles / {model.SubMeshes.Count} sub meshes  (made in {model.ImportMilliseconds:F1} ms)");
                var size = model.BoundsMax - model.BoundsMin;
                ImGui.Text($"Size {size.X:F2} x {size.Y:F2} x {size.Z:F2} m");
                foreach (var sub in model.SubMeshes)
                {
                    var m = model.Materials[sub.Material];
                    ImGui.ColorButton($"##mat{sub.Material}", m.Color, ImGuiColorEditFlags.NoTooltip, new System.Numerics.Vector2(14, 14));
                    ImGui.SameLine();
                    var texture = m.TexturePath != null ? $"  texture {Path.GetFileName(m.TexturePath)}{(m.TextureEmbedded ? " (in the FBX)" : "")}" : m.TextureName != null ? $"  texture {m.TextureName} (not found)" : "";
                    ImGui.TextUnformatted($"{m.Name} : {sub.IndexCount / 3:N0} triangles{(m.Transparent ? "  transparent" : "")}  roughness {m.Roughness:F2}{texture}");
                }
                foreach (var warning in model.Warnings) ImGui.TextColored(new System.Numerics.Vector4(1.0f, 0.8f, 0.3f, 1.0f), "! " + warning);
            }
            else ImGui.TextDisabled("Drag it into the Scene or the Hierarchy to place it");
        }
        if (fbx.Type == GameEngine.Fbx.FbxAssetType.Model && fbx.IsValid && fbx.Scene is { } stageScene) drawFbxStage(fbx);   // v8.1 ST6
        if (fbx.Type == GameEngine.Fbx.FbxAssetType.Model && fbx.IsValid && fbx.Scene is { } lodScene) drawFbxLod(fbx, lodScene);   // v7.6 ST2
        if (fbx.Scene is { } scene && ImGui.CollapsingHeader($"Objects ({scene.Objects.Count})"))
        {
            foreach (var group in scene.Objects.Values.GroupBy(o => o.Kind).OrderBy(g => g.Key))
            {
                if (!ImGui.TreeNode($"{group.Key} ({group.Count()})##{group.Key}")) continue;
                foreach (var o in group.Take(200))
                    ImGui.BulletText($"{(o.Name.Length > 0 ? o.Name : "(no name)")}  {o.SubKind}  [{o.Children.Count} in / {o.Parents.Count} out]");
                ImGui.TreePop();
            }
        }
        if (fbx.Document is { } document && ImGui.CollapsingHeader("Raw nodes"))
            foreach (var node in document.Root.Children) drawFbxNode(node, 0);
    }

    private static void drawFbxNode(GameEngine.Fbx.FbxNode node, int depth)
    {
        string describe(object p) => p switch
        {
            string s => $"\"{(s.Length > 40 ? s[..40] + "..." : s).Replace("\0\x01", "::")}\"",
            Array a => $"{a.GetType().GetElementType()!.Name}[{a.Length}]",
            _ => Convert.ToString(p, System.Globalization.CultureInfo.InvariantCulture) ?? "",
        };
        var label = $"{node.Name}  {string.Join(", ", node.Properties.Take(4).Select(describe))}{(node.Properties.Count > 4 ? " ..." : "")}##{node.Offset}";
        if (node.Children.Count == 0) { ImGui.BulletText(label[..label.IndexOf("##", StringComparison.Ordinal)]); return; }
        if (depth > 12 || !ImGui.TreeNode(label)) return;
        foreach (var child in node.Children.Take(500)) drawFbxNode(child, depth + 1);
        ImGui.TreePop();
    }

    // ---------------------------------------------------------------------
    // Animator (AN3) : 見つけた骨の数 / クリップの長さ / 骨を作るボタン
    // ---------------------------------------------------------------------
    public Func<Entity, int>? BuildBones;   // EditorApp が入れる (元に戻せる)

    // v6.6 BP4 : BonePhysics の 結べた鎖 / 粒 / 注意 と、アセットを窓で開くボタン
    private void drawBonePhysicsInfo(Entity entity)
    {
        var bp = World.Get<BonePhysics>(entity);
        if (bp.ChainCount > 0) ImGui.TextDisabled($"{bp.ChainCount} chains / {bp.BoneCount} bones / {bp.ParticleCount} particles");
        if (bp.Warning is { } warning) ImGui.TextColored(new Vector4(1, 0.75f, 0.3f, 1), warning);
        var path = bp.Assets?.FirstOrDefault(a => a?.Path != null)?.Path;
        if (OpenBonePhysics != null && path != null && ImGui.Button("Open Bone Physics Editor")) OpenBonePhysics(path);
    }

    // v7.4 : 付ける (Attachment) の状態と、今の位置 / 回転からずれを決めるボタン
    private void drawAttachmentInfo(Entity entity)
    {
        var a = World.Get<Attachment>(entity);
        switch (a.Status)
        {
            case AttachmentStatus.Attached:
                ImGui.TextColored(new Vector4(0.5f, 1.0f, 0.5f, 1.0f), $"Attached to {World.GetName(a.AttachedTo)}");
                if (a.FollowPosition || a.FollowRotation) ImGui.TextDisabled("Position / Rotation are driven by this. To place by hand, turn Follow off, move it, then Set Offset From Current.");
                break;
            case AttachmentStatus.BoneNotFound: ImGui.TextColored(new Vector4(1.0f, 0.8f, 0.3f, 1.0f), $"No object named '{a.Bone}' under {World.GetName(a.Target.Entity)}"); break;
            case AttachmentStatus.NoTransform:  ImGui.TextColored(new Vector4(1.0f, 0.8f, 0.3f, 1.0f), "This object or the followed one has no Transform"); break;
            default: ImGui.TextDisabled("Set a Target (and a Bone name to follow a bone)"); break;
        }
        if (a.Status == AttachmentStatus.Attached && ImGui.Button("Set Offset From Current"))
        {
            // 今の位置 / 回転を保つずれにして、Follow を両方入れる (元に戻せる)
            var before = SceneSerializer.SaveComponent(World, entity, typeof(Attachment));
            if (a.SetOffsetFromCurrent(World, entity))
            {
                a.FollowPosition = true;
                a.FollowRotation = true;
                write(entity, typeof(Attachment), a, before);
            }
        }
    }

    // v7.6 ST2 : MeshRenderer の LOD (LOD のあるモデルだけ)。Force LOD はシーンに保存しない (確認用)
    private void drawMeshRendererLod(Entity entity)
    {
        ref var renderer = ref World.Get<MeshRenderer>(entity);
        if (_engine.Assets.GetLods(renderer.Model) is not { } info) return;
        var count = info.Levels.Length + 1;
        var triangles = renderer.CurrentLod < info.Triangles.Length ? info.Triangles[renderer.CurrentLod] : 0;
        ImGui.TextColored(LodColor(renderer.CurrentLod), $"LOD {renderer.CurrentLod} / {count - 1}  ({triangles:N0} triangles)");
        // v7.7 ST3 : 影の LOD (遠いカスケード / 点光源・スポットの影)
        var shadows = _engine.Graphics.Shadows;
        var shadowLod = info.ShadowLod ? ModelLods.ShadowLevel(renderer.CurrentLod, info.Levels.Length, shadows.LodOffset) : renderer.CurrentLod;
        var shadowTriangles = shadowLod < info.Triangles.Length ? info.Triangles[shadowLod] : 0;
        ImGui.TextColored(LodColor(shadowLod), $"Shadow LOD {shadowLod}  ({shadowTriangles:N0} triangles){(info.ShadowLod ? "" : "  - same as the camera (off for this model)")}");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Used from cascade {shadows.LodFromCascade} and in point / spot shadows (Project Settings > Rendering > Shadows > Lod Offset = {shadows.LodOffset}). Needs GPU culling");
        var labels = new[] { "Auto (screen size)" }.Concat(Enumerable.Range(0, count).Select(k => $"LOD {k}  ({(k < info.Triangles.Length ? info.Triangles[k] : 0):N0} tris)")).ToArray();
        var selected = renderer.ForceLod + 1;
        ImGui.SetNextItemWidth(220);
        if (ImGui.Combo("Force LOD (not saved)", ref selected, labels, labels.Length)) renderer.ForceLod = selected - 1;
    }

    /// <summary>v7.6 ST2 : LOD の色 (Inspector / シーンビューの LOD の表示。0 緑 / 1 黄 / 2 橙 / 3〜 赤)</summary>
    public static Vector4 LodColor(int level) => level switch
    {
        0 => new Vector4(0.45f, 1.0f, 0.45f, 1.0f),
        1 => new Vector4(1.0f, 0.95f, 0.35f, 1.0f),
        2 => new Vector4(1.0f, 0.6f, 0.25f, 1.0f),
        _ => new Vector4(1.0f, 0.35f, 0.35f, 1.0f),
    };

    // v7.6 ST2 : FBX の LOD (_LOD1 以降のノード) と切り替えの値 (.meta の "lod")
    private float[]? _lodEdit;
    private string? _lodEditPath;
    private bool _shadowLodEdit = true;
    private string? _shadowLodPath;
    private void drawFbxLod(GameEngine.Fbx.FbxAsset fbx, GameEngine.Fbx.FbxScene scene)
    {
        var stageSettings = _stageEditPath == fbx.Path ? _stageEdit : _engine.Assets.GetStageImport(fbx.Path);   // v8.1 ST6 : ステージの塊の LOD も同じ値
        var levels = stageSettings != null ? stageSettings.Lods.Length : ModelLods.LevelCount(scene);
        if (levels == 0) return;
        ImGui.SeparatorText("LOD");
        if (_lodEditPath != fbx.Path || _lodEdit == null || _lodEdit.Length != levels)
        {
            _lodEdit = _engine.Assets.GetLodScreenHeights(fbx.Path, levels);
            _lodEditPath = fbx.Path;
        }
        ImGui.TextDisabled("Switch to LOD k when the object's height on screen is below the value (1 = the whole screen)");
        var changed = false;
        for (int k = 0; k < levels; k++)
        {
            ImGui.SetNextItemWidth(200);
            ImGui.SliderFloat($"LOD {k + 1} below##lod{k}", ref _lodEdit[k], 0.001f, 1.0f, "%.3f", ImGuiSliderFlags.Logarithmic);
            if (ImGui.IsItemDeactivatedAfterEdit()) changed = true;
        }
        if (ImGui.Button("Reset to defaults"))
        {
            for (int k = 0; k < levels; k++) _lodEdit[k] = ModelLods.DefaultScreenHeight(k + 1);
            changed = true;
        }
        if (changed && !_engine.Assets.SetLodScreenHeights(fbx.Path, _lodEdit)) ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.4f, 1.0f), "Could not write the .meta");
        // v7.7 ST3 : 影を粗い LOD で描いてよいか (.meta の "lod" の "shadowLod")
        if (_shadowLodPath != fbx.Path) { _shadowLodEdit = _engine.Assets.GetShadowLod(fbx.Path); _shadowLodPath = fbx.Path; }
        if (ImGui.Checkbox("Coarser LOD for shadows##shadowlod", ref _shadowLodEdit) && !_engine.Assets.SetShadowLod(fbx.Path, _shadowLodEdit))
            ImGui.TextColored(new Vector4(1.0f, 0.45f, 0.4f, 1.0f), "Could not write the .meta");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Far cascades and point / spot shadows use a coarser LOD (Project Settings > Rendering > Shadows > Lod Offset).\nTurn it off for terrain and other large objects that shadow themselves:\nwhere the coarse mesh sticks out above the fine one, it leaves shadow patches on itself.");
        if (stageSettings != null) { ImGui.TextDisabled("The stage chunks use these values"); return; }
        var names = ModelLods.MeshNodes(scene);
        var groups = names.Select(ModelLods.Split).Where(s => s.Level >= 0).GroupBy(s => s.Base).ToList();
        ImGui.TextDisabled($"{groups.Count} objects with LOD nodes (Name_LOD0, Name_LOD1, ...)");
    }

    // ---------------------------------------------------------------------
    // v8.1 ST6 : ステージとして取り込む (.meta の "stage")。Apply で別のスレッドで処理し、Library/Imported に置く
    // ---------------------------------------------------------------------
    private StageImportSettings? _stageEdit;
    private string? _stageEditPath;
    private StageImportJob? _stageJob;
    private string? _stageMessage;
    private bool _stageMessageError;

    /// <summary>ステージの処理中か (テスト用)</summary>
    public bool StageImportBusy => _stageJob != null;

    /// <summary>処理が終わっていたら受け取る (読んである塊を作り直す)。毎フレーム呼ぶ</summary>
    public void PollStageImport()
    {
        if (_stageJob is not { IsDone: true } job) return;
        _stageJob = null;
        var ok = _engine.Assets.FinishStageImport(job);
        _stageMessage = ok ? $"Processed {job.Path} : {job.Result!.Chunks.Count} chunks in {job.Result.ProcessMilliseconds / 1000.0:F1} s" : $"Failed : {job.Error}";
        _stageMessageError = !ok;
    }

    /// <summary>テスト用 : Apply を押したのと同じ</summary>
    public void StartStageImport(string fbxPath) { _stageJob = _engine.Assets.BeginStageImport(fbxPath); _stageMessage = null; }
    public string? StageImportMessage => _stageMessage;

    private void drawFbxStage(GameEngine.Fbx.FbxAsset fbx)
    {
        var red = new Vector4(1.0f, 0.45f, 0.4f, 1.0f);
        if (_stageEditPath != fbx.Path) { _stageEdit = _engine.Assets.GetStageImport(fbx.Path); _stageEditPath = fbx.Path; _stageMessage = null; }
        ImGui.SeparatorText("Stage Import");
        var enabled = _stageEdit != null;
        if (ImGui.Checkbox("Import as a stage##stage", ref enabled))
        {
            StageImportSettings? next = null;
            if (enabled)
            {
                next = new StageImportSettings();
                var triangles = fbx.TriangleCount;
                if (triangles > 500_000) next.Detail = MathF.Round(500_000.0f / triangles, 3);   // LOD0 を 50 万三角形くらいに
            }
            if (_engine.Assets.SetStageImport(fbx.Path, next)) _stageEdit = next;
            else ImGui.TextColored(red, "Could not write the .meta");
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Splits a large terrain into chunks with LODs and a simplified collision mesh, inside the engine (the FBX is not changed).\nPlace it with right-click > Place by Nodes : one object per chunk + Name_COL (Collider Mesh + Static).");
        if (_stageEdit is not { } s) return;
        var edited = false;
        var grid = new[] { s.GridX, s.GridZ };
        ImGui.SetNextItemWidth(160);
        ImGui.InputInt2("Chunks (X, Z)##stagegrid", ref grid[0]);
        if (ImGui.IsItemDeactivatedAfterEdit()) { s.GridX = grid[0]; s.GridZ = grid[1]; edited = true; }
        var source = fbx.TriangleCount;
        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("LOD0 (of the FBX)##stagedetail", ref s.Detail, 0.01f, 1.0f, "%.3f", ImGuiSliderFlags.Logarithmic);
        if (ImGui.IsItemDeactivatedAfterEdit()) edited = true;
        ImGui.SameLine(); ImGui.TextDisabled($"{source * s.Detail:N0} triangles");
        var lodCount = s.Lods.Length;
        ImGui.SetNextItemWidth(100);
        if (ImGui.InputInt("LOD count##stagelods", ref lodCount))
        {
            lodCount = Math.Clamp(lodCount, 0, StageImportSettings.MaxLods);
            s.Lods = Enumerable.Range(0, lodCount).Select(k => k < s.Lods.Length ? s.Lods[k] : 0.25f).ToArray();
            edited = true;
        }
        var total = source * (double)s.Detail;
        for (int k = 0; k < s.Lods.Length; k++)
        {
            ImGui.SetNextItemWidth(200);
            ImGui.SliderFloat($"LOD{k + 1} (of LOD{k})##stagelod{k}", ref s.Lods[k], 0.01f, 1.0f, "%.3f", ImGuiSliderFlags.Logarithmic);
            if (ImGui.IsItemDeactivatedAfterEdit()) edited = true;
            total *= s.Lods[k];
            ImGui.SameLine(); ImGui.TextDisabled($"{total:N0} triangles");
        }
        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("Collision (of LOD0)##stagecol", ref s.Collision, 0.0f, 1.0f, "%.3f");
        if (ImGui.IsItemDeactivatedAfterEdit()) edited = true;
        ImGui.SameLine(); ImGui.TextDisabled(s.Collision > 0 ? $"{source * s.Detail * s.Collision:N0} triangles" : "none");
        if (edited)
        {
            s.Clamp();
            if (!_engine.Assets.SetStageImport(fbx.Path, s)) ImGui.TextColored(red, "Could not write the .meta");
            _stageMessage = null;
        }
        // 状態 / 処理
        if (_stageJob != null)
        {
            ImGui.ProgressBar(_stageJob.Progress, new Vector2(260, 0), _stageJob.Message);
            ImGui.SameLine();
            if (ImGui.Button("Cancel##stage")) _stageJob.RequestCancel();
            if (!string.Equals(_stageJob.Path, fbx.Path, StringComparison.OrdinalIgnoreCase)) ImGui.TextDisabled($"Processing {_stageJob.Path}");
        }
        else
        {
            var ready = _engine.Assets.IsStageImportReady(fbx.Path);
            if (ready && _engine.Assets.GetStage(fbx.Path, build: false) is { } stage)
            {
                ImGui.TextColored(new Vector4(0.5f, 1.0f, 0.5f, 1.0f), $"Ready : {stage.Chunks.Count} chunks, LOD0 {stage.TriangleCount(0):N0} triangles" +
                                  (stage.Collision != null ? $", collision {stage.Collision.TriangleCount:N0}" : ""));
                if (stage.RemainingChain > 0) ImGui.TextColored(red, $"! {stage.RemainingChain} border points could not be merged (small gaps between chunks may show)");
            }
            else ImGui.TextColored(new Vector4(1.0f, 0.8f, 0.3f, 1.0f), "Not processed for these settings (press Apply)");
            if (ImGui.Button(ready ? "Apply again##stage" : "Apply##stage"))
            {
                try { _stageJob = _engine.Assets.BeginStageImport(fbx.Path); _stageMessage = null; }
                catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException) { _stageMessage = ex.Message; _stageMessageError = true; }
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Processes in the background (a 3 M triangle terrain takes about 15 s) and writes Library/Imported.\nChunks already placed are rebuilt when it finishes.");
        }
        if (_stageMessage != null) ImGui.TextColored(_stageMessageError ? red : new Vector4(0.7f, 0.85f, 1.0f, 1.0f), _stageMessage);
    }

    private void drawAnimatorInfo(Entity entity)
    {
        var animator = World.Get<Animator>(entity);
        if (animator.Skeleton is { } skeleton)
        {
            var bound = animator.BoundBoneCount;
            var color = bound == skeleton.Bones.Count ? new Vector4(0.5f, 1.0f, 0.5f, 1.0f) : new Vector4(1.0f, 0.8f, 0.3f, 1.0f);
            ImGui.TextColored(color, $"Bones : {bound} / {skeleton.Bones.Count} found under this object");
            if (bound < skeleton.Bones.Count)
            {
                ImGui.TextDisabled("Bone objects are children named like the skeleton's bones.");
                if (BuildBones != null && ImGui.Button("Build bones (and parts from the model)")) BuildBones(entity);
            }
        }
        else ImGui.TextDisabled("Set a skeleton (drop an .skl.fbx)");
        if (animator.Clip is { } clip)
        {
            var used = animator.AnimatedBoneCount;
            ImGui.Text($"{clip.Name} : {clip.Duration:F2} s, {clip.FrameCount} frames at {clip.FrameRate:G4} fps, {used} / {clip.Tracks.Count} tracks used");
        }
    }

    // グラフの窓で開く (SH4。EditorApp が入れる)
    public Action<string>? OpenShaderGraph;

    public void DrawShader(ShaderAsset shader)
    {
        ImGui.Text(Path.GetFileName(shader.Path));
        ImGui.TextDisabled(shader.Path);
        if (shader.IsGraph && ImGui.Button("Open in Shader Graph")) OpenShaderGraph?.Invoke(shader.Path);   // SH4
        ImGui.Separator();
        if (shader.Error != null)
        {
            ImGui.PushTextWrapPos();
            ImGui.TextColored(new System.Numerics.Vector4(1.0f, 0.45f, 0.4f, 1.0f), shader.IsValid ? "Compile error (the previous version is used) :" : "Compile error :");
            ImGui.TextUnformatted(firstErrors(shader.Error));
            ImGui.PopTextWrapPos();
        }
        else ImGui.TextColored(new System.Numerics.Vector4(0.5f, 1.0f, 0.5f, 1.0f), $"Compiled (version {shader.Version})");
        ImGui.Text($"Queue : {(shader.Transparent ? "transparent" : "opaque")}   Blend : {shader.Blend}   Cull : {shader.Cull}   ZWrite : {(shader.DepthWrite ? "on" : "off")}");
        if (shader.Includes.Count > 0) ImGui.TextDisabled("Includes : " + string.Join(", ", shader.Includes));   // v7.2
        if (shader.Parameters.Count > 0 && ImGui.BeginTable("##params", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Name");
            ImGui.TableSetupColumn("Type");
            ImGui.TableSetupColumn("Default");
            ImGui.TableHeadersRow();
            foreach (var p in shader.Parameters)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(p.Toggle ? "Toggle" : p.Type.ToString());   // v7.2
                ImGui.TableNextColumn();
                ImGui.TextDisabled(p.IsTexture ? p.DefaultTexture ?? "" : p.Type == ShaderParamType.Float ? $"{p.DefaultValue.X:G4}" + (p.Range is { } r ? $"  [{r.X:G4} .. {r.Y:G4}]" : "")
                                   : $"({p.DefaultValue.X:G3}, {p.DefaultValue.Y:G3}, {p.DefaultValue.Z:G3}, {p.DefaultValue.W:G3})");
            }
            ImGui.EndTable();
        }
        ImGui.Spacing();
        ImGui.TextDisabled("Edit the file and save : it recompiles. Drop it onto a material's Shader slot to use it.");
        if (ImGui.Button("Open in Editor")) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(EditorApi.Assets.FullPath(shader.Path)) { UseShellExecute = true });
    }

    private void saveMaterial()
    {
        if (!_materialDirty || _editingMaterial == null) return;
        _editingMaterial.Save();
        _materialDirty = false;
    }

    // ---------------------------------------------------------------------
    // レイヤー (ED6)
    // ---------------------------------------------------------------------
    private static bool drawLayer(string label, ref object? value, int layer)
    {
        var settings = ProjectSettings.Current;
        var changed = false;
        if (ImGui.BeginCombo(label, $"{layer} : {settings.LayerName(layer)}"))
        {
            for (int i = 0; i < ProjectSettings.LayerCount; i++)
            {
                if (string.IsNullOrEmpty(settings.LayerNames[i]) && i != layer) continue;   // 名前の無いレイヤーは出さない
                if (ImGui.Selectable($"{i} : {settings.LayerName(i)}", i == layer)) { value = i; changed = true; }
            }
            ImGui.Separator();
            ImGui.TextDisabled("Name layers in Edit > Project Settings");
            ImGui.EndCombo();
        }
        return changed;
    }

    // v1.18 : タグ (ProjectSettings.TagNames から選ぶ。null = Untagged)
    private static bool drawTag(string label, ref object? value, string? tag)
    {
        var settings = ProjectSettings.Current;
        var changed = false;
        if (ImGui.BeginCombo(label, string.IsNullOrEmpty(tag) ? EntityTags.Untagged : tag))
        {
            if (ImGui.Selectable(EntityTags.Untagged, string.IsNullOrEmpty(tag))) { value = null; changed = true; }
            foreach (var name in settings.TagNames.Where(n => !string.IsNullOrEmpty(n) && n != EntityTags.Untagged).Distinct())
            {
                if (ImGui.Selectable(name, name == tag)) { value = name; changed = true; }
            }
            // 一覧に無いタグ (コードで付けた物 / 一覧から消した物) もそのまま出す
            if (!string.IsNullOrEmpty(tag) && !settings.TagNames.Contains(tag)) ImGui.Selectable($"{tag} (not in Project Settings)", true);
            ImGui.Separator();
            ImGui.TextDisabled("Add tags in Edit > Project Settings");
            ImGui.EndCombo();
        }
        return changed;
    }

    // v4.4 (SD4) : ミキサーのバス (今のミキサーのバスの名前から選ぶ。空 = 既定 (SFX))
    private bool drawAudioBus(string label, ref object? value, string? bus)
    {
        var mixer = _engine.Audio.Mixer;
        var changed = false;
        if (ImGui.BeginCombo(label, string.IsNullOrEmpty(bus) ? $"(default: {AudioMixer.DefaultBus})" : bus))
        {
            if (ImGui.Selectable($"(default: {AudioMixer.DefaultBus})", string.IsNullOrEmpty(bus))) { value = ""; changed = true; }
            foreach (var b in mixer.Buses.Where(b => !string.IsNullOrEmpty(b.Name)))
            {
                if (ImGui.Selectable(b.Name, string.Equals(b.Name, bus, StringComparison.OrdinalIgnoreCase))) { value = b.Name; changed = true; }
            }
            if (!string.IsNullOrEmpty(bus) && mixer.Find(bus) == null) ImGui.Selectable($"{bus} (not in the mixer)", true);
            ImGui.Separator();
            ImGui.TextDisabled("Edit buses in Window > Audio Mixer");
            ImGui.EndCombo();
        }
        return changed;
    }

    private static bool drawLayerMask(string label, ref object? value, uint mask)
    {
        var settings = ProjectSettings.Current;
        var preview = mask == 0xFFFFFFFFu ? "Everything" : mask == 0 ? "Nothing" : string.Join(", ",
            Enumerable.Range(0, ProjectSettings.LayerCount).Where(i => (mask & (1u << i)) != 0).Take(4).Select(settings.LayerName)) + (System.Numerics.BitOperations.PopCount(mask) > 4 ? ", ..." : "");
        var changed = false;
        if (ImGui.BeginCombo(label, preview))
        {
            if (ImGui.Selectable("Everything", mask == 0xFFFFFFFFu, ImGuiSelectableFlags.NoAutoClosePopups)) { mask = 0xFFFFFFFFu; changed = true; }
            if (ImGui.Selectable("Nothing", mask == 0, ImGuiSelectableFlags.NoAutoClosePopups)) { mask = 0; changed = true; }
            ImGui.Separator();
            for (int i = 0; i < ProjectSettings.LayerCount; i++)
            {
                var on = (mask & (1u << i)) != 0;
                if (string.IsNullOrEmpty(settings.LayerNames[i]) && !on) continue;
                if (ImGui.Checkbox($"{i} : {settings.LayerName(i)}", ref on)) { mask = on ? mask | (1u << i) : mask & ~(1u << i); changed = true; }
            }
            ImGui.EndCombo();
        }
        if (changed) value = mask;
        return changed;
    }

    // ---------------------------------------------------------------------
    // 普通のクラスの値 (ProjectSettings など。ED6)。戻り値 : 変えたか
    // ---------------------------------------------------------------------
    public bool DrawObject(object target)
    {
        var changed = false;
        foreach (var field in ComponentType.SerializedFields(target.GetType()))
        {
            if (field.HideInInspector) continue;
            if (field.Header != null) ImGui.SeparatorText(field.Header);
            var value = field.GetValue(target);
            if (drawValue(field.Name, field.FieldType, ref value, field.Range, Entity.Null, field))
            {
                field.SetValue(target, value);
                changed = true;
            }
            if (field.Tooltip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(field.Tooltip);
        }
        return changed;
    }

    private static IList copyList(IList list) =>
        list is Array array ? (IList)array.Clone() : (IList)Activator.CreateInstance(list.GetType(), list)!;
}
