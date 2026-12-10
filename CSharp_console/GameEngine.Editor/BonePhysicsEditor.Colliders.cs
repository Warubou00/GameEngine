using System.Numerics;
using GameEngine;
using GameEngine.Rendering;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v6.7 BP5 : Bone Physics Editor の 当たり / 自動の準備 / 横の組 / プリセット / 粒を引っ張る
//   当たり : 左の Colliders (+ Sphere / Capsule / Plane は選んだ骨に付ける)。プレビューでクリックして選ぶ、ギズモ (W 動かす / E 回す / R 大きさ)。
//            値は骨から見た値で持つ (ギズモは骨の世界の姿勢 × ローカル に置いた代わりのエンティティで動かし、骨のローカルへ戻す)
//            前の刻みで粒を押し出した当たりは赤
//   Auto Setup : BonePhysicsAutoSetup (名前から鎖 + 体の骨にカプセル。Model があればスキンの頂点を包む大きさ)
//   横の組 : Settings の Lateral Links (空 = グループごとに角度の順で自動)。「Copy Automatic Pairs」で今の自動の組を書き出してから直せる
//   粒 : Ctrl + 左ドラッグで引っ張る (離すと揺れる)
// ==========================================================================
public sealed partial class BonePhysicsEditor
{
    private static readonly uint TouchedColliderColor = DebugDraw.Color(1.0f, 0.25f, 0.2f);
    private static readonly uint SelectedColliderColor = DebugDraw.Color(1.0f, 0.95f, 0.2f);
    private static readonly uint LinkLineColor = DebugDraw.Color(0.95f, 0.55f, 1.0f, 0.8f);
    private static readonly uint PulledColor = DebugDraw.Color(1.0f, 0.3f, 0.3f);

    private readonly Gizmo _gizmo = new();
    private Entity _proxy = Entity.Null;
    private bool _wasDragging;
    private float _dragStartRadius, _dragStartHalfHeight;
    private int _dragParticle = -1;
    private bool _dragByMouse;   // マウスで掴んだ (離したら放す。PullParticle から直に掴んだ物は放さない)
    private float _dragDepth;
    private Vector3 _dragTarget;
    private int _presetChoice;

    public bool ShowLinks = true;
    /// <summary>確認用 : 最後のフレームに描いた 横の拘束の線 / 赤い (押し出した) 当たり</summary>
    public int DrawnLinks { get; private set; }
    public int DrawnTouched { get; private set; }
    /// <summary>引っ張っている粒 (-1 = 無し)</summary>
    public int PulledParticle => _dragParticle;
    public bool GizmoDragging => _gizmo.Dragging;
    public BonePhysicsAutoSetup.Result? LastAutoSetup { get; private set; }

    public BonePhysicsCollider? SelectedCollider =>
        Selection == SelectionKind.Collider && Asset != null && SelectedIndex >= 0 && SelectedIndex < Asset.Colliders.Count ? Asset.Colliders[SelectedIndex] : null;

    // ---------------------------------------------------------------------
    // 当たり
    // ---------------------------------------------------------------------

    private Entity boneByName(string name)
    {
        if (Preview == null) return Entity.Null;
        var world = Preview.World;
        foreach (var b in _bones) if (world.IsAlive(b) && world.Get<EntityInfo>(b).Name == name) return b;
        return Entity.Null;
    }

    /// <summary>当たりを足す (選んだ骨。無ければ一番上の骨)。戻り値 = 足した当たり (選ぶ)</summary>
    public BonePhysicsCollider? AddCollider(BonePhysicsColliderShape shape, string? bone = null)
    {
        if (Asset == null || Preview == null) return null;
        var world = Preview.World;
        bone ??= !SelectedBone.IsNull && world.IsAlive(SelectedBone) ? world.Get<EntityInfo>(SelectedBone).Name
               : _bones.FirstOrDefault(b => world.IsAlive(b)) is { IsNull: false } first ? world.Get<EntityInfo>(first).Name : "";
        var collider = new BonePhysicsCollider
        {
            Id = Asset.Colliders.Count == 0 ? 1 : Asset.Colliders.Max(c => c.Id) + 1,
            Name = $"{bone} {shape}",
            Bone = bone,
            Shape = shape,
            Radius = shape == BonePhysicsColliderShape.Sphere ? 0.08f : 0.06f,
            HalfHeight = shape == BonePhysicsColliderShape.Capsule ? 0.1f : 0,
        };
        Asset.Colliders.Add(collider);
        Selection = SelectionKind.Collider;
        SelectedIndex = Asset.Colliders.Count - 1;
        Changed();
        return collider;
    }

    public void RemoveCollider(int index)
    {
        if (Asset == null || index < 0 || index >= Asset.Colliders.Count) return;
        Asset.Colliders.RemoveAt(index);
        if (Selection == SelectionKind.Collider) clampSelection();
        Changed();
    }

    /// <summary>当たりの世界の姿勢 (骨の世界の行列 × ローカル)。骨が無ければ null</summary>
    public (Vector3 Position, Quaternion Rotation)? ColliderPose(BonePhysicsCollider c)
    {
        var bone = boneByName(c.Bone);
        if (bone.IsNull) return null;
        var m = Hierarchy.GetWorldMatrix(Preview!.World, bone);
        Matrix4x4.Decompose(m, out _, out var boneRotation, out _);
        return (Vector3.Transform(c.Position, m), Quaternion.Normalize(Quaternion.Concatenate(c.RotationQuaternion(), boneRotation)));
    }

    /// <summary>当たりを世界の姿勢へ動かす (骨のローカルへ戻して書く)。commitNow = すぐ元に戻す記録を積む (ギズモは離した時)</summary>
    public void MoveCollider(int index, Vector3 worldPosition, Quaternion worldRotation, bool commitNow = true)
    {
        if (Asset == null || index < 0 || index >= Asset.Colliders.Count) return;
        var c = Asset.Colliders[index];
        var bone = boneByName(c.Bone);
        if (bone.IsNull) return;
        var m = Hierarchy.GetWorldMatrix(Preview!.World, bone);
        Matrix4x4.Decompose(m, out _, out var boneRotation, out _);
        if (!Matrix4x4.Invert(m, out var inverse)) return;
        c.Position = Vector3.Transform(worldPosition, inverse);
        c.Rotation = BonePhysicsAutoSetup.EulerDegrees(Quaternion.Normalize(Quaternion.Concatenate(worldRotation, Quaternion.Inverse(boneRotation))));
        if (commitNow) ValuesChanged();
        else editing();
    }

    /// <summary>光線に一番近く当たる当たりの番号 (無ければ -1)</summary>
    public int PickCollider(Vector3 origin, Vector3 direction)
    {
        if (Asset == null) return -1;
        var best = -1;
        var bestT = float.MaxValue;
        for (int i = 0; i < Asset.Colliders.Count; i++)
        {
            var c = Asset.Colliders[i];
            if (c.Shape == BonePhysicsColliderShape.Plane || ColliderPose(c) is not { } pose) continue;
            var t = c.Shape == BonePhysicsColliderShape.Sphere
                ? CollisionEditor.raySphere(origin, direction, pose.Position, c.Radius)
                : CollisionEditor.rayCapsule(origin, direction, pose.Position, pose.Rotation, c.Radius, c.HalfHeight);
            if (t is { } hit && hit < bestT) { bestT = hit; best = i; }
        }
        return best;
    }

    // ---------------------------------------------------------------------
    // 自動の準備 / プリセット / 横の組
    // ---------------------------------------------------------------------

    /// <summary>名前から鎖を、体の骨に当たりを足す (すでにある物は足さない)。Model があればスキンの頂点からカプセルの大きさを決める</summary>
    public BonePhysicsAutoSetup.Result RunAutoSetup()
    {
        var result = new BonePhysicsAutoSetup.Result();
        if (Asset == null || Preview == null) return result;
        Dictionary<string, List<Vector3>>? skin = null;
        if (!UsingTestRig && Asset.PreviewModel != null)
        {
            skin = BonePhysicsAutoSetup.CollectSkin(_engine.Assets, _database, Asset.PreviewModel);
            if (skin.Count == 0) skin = null;
        }
        result = BonePhysicsAutoSetup.Run(Asset, Preview.World, _bones.Where(b => Preview.World.IsAlive(b)).ToList(), skin);
        foreach (var note in result.Notes) Console.WriteLine($"[BonePhysics] {note}");
        Console.WriteLine($"[BonePhysics] Auto Setup : {result}");
        LastAutoSetup = result;
        Changed();
        return result;
    }

    /// <summary>グループの値をプリセット (Hair / Skirt / Ribbon / Stiff) に戻す (名前は残す)</summary>
    public void ApplyPreset(int groupIndex, string preset)
    {
        if (Asset == null || groupIndex < 0 || groupIndex >= Asset.Groups.Count) return;
        var name = Asset.Groups[groupIndex].Name;
        var group = preset switch
        {
            "Hair" => BonePhysicsGroup.Hair(),
            "Skirt" => BonePhysicsGroup.Skirt(),
            "Ribbon" => BonePhysicsGroup.Ribbon(),
            _ => new BonePhysicsGroup { Stiffness = VfxCurve.Linear(0.9f, 0.7f), Bend = VfxCurve.Constant(0.8f), Damping = VfxCurve.Constant(0.8f) },
        };
        group.Name = name;
        Asset.Groups[groupIndex] = group;
        Changed();
    }

    /// <summary>結べた鎖の根元の名前 (横の組の選び先)</summary>
    public List<string> ChainRoots() =>
        Preview != null && Preview.World.IsAlive(Root) ? Preview.GetBonePhysicsChains(Root).Select(c => c.Root).ToList() : new List<string>();

    public void AddLateralLink(string a, string b)
    {
        if (Asset == null || a == b || Asset.LateralLinks.Any(l => (l.A == a && l.B == b) || (l.A == b && l.B == a))) return;
        Asset.LateralLinks.Add(new BonePhysicsLink { A = a, B = b });
        ValuesChanged();
    }

    public void RemoveLateralLink(int index)
    {
        if (Asset == null || index < 0 || index >= Asset.LateralLinks.Count) return;
        Asset.LateralLinks.RemoveAt(index);
        ValuesChanged();
    }

    /// <summary>今の自動の組 (グループごとに角度の順、Loop なら輪) を Lateral Links に書き出す。戻り値 = 組の数</summary>
    public int CopyAutomaticLinks()
    {
        if (Asset == null || Preview == null || !Preview.World.IsAlive(Root)) return 0;
        var pairs = new List<BonePhysicsLink>();
        foreach (var set in Preview.GetBonePhysicsChains(Root).GroupBy(c => c.Group))
        {
            var group = Asset.Groups.FirstOrDefault(g => g.Name == set.Key);
            if (group == null || !group.Lateral.Enabled) continue;
            var ordered = set.ToList();
            for (int k = 0; k + 1 < ordered.Count; k++) pairs.Add(new BonePhysicsLink { A = ordered[k].Root, B = ordered[k + 1].Root });
            if (group.Lateral.Loop && ordered.Count >= 3) pairs.Add(new BonePhysicsLink { A = ordered[^1].Root, B = ordered[0].Root });
        }
        Asset.LateralLinks.Clear();
        Asset.LateralLinks.AddRange(pairs);
        ValuesChanged();
        return pairs.Count;
    }

    // ---------------------------------------------------------------------
    // 粒を引っ張る
    // ---------------------------------------------------------------------

    /// <summary>粒を target へ引っ張る (null で離す)。根元の粒は動かせない</summary>
    public void PullParticle(int particle, Vector3? target)
    {
        if (Preview == null || !Preview.World.IsAlive(Root)) return;
        if (target is { } t)
        {
            var parents = Preview.GetBonePhysicsParticleParents(Root);
            if (particle < 0 || particle >= parents.Length || parents[particle] < 0) return;
            _dragParticle = particle;
            _dragTarget = t;
            Preview.SetBonePhysicsPin(Root, particle, t);
        }
        else
        {
            _dragParticle = -1;
            Preview.SetBonePhysicsPin(Root, -1, null);
        }
    }

    // ---------------------------------------------------------------------
    // 絵
    // ---------------------------------------------------------------------

    private SceneCamera cameraOf(PreviewScene preview, Vector2 min, Vector2 size)
    {
        var eye = preview.CameraPosition;
        var z = Vector3.Normalize(preview.Target - eye);
        var x = Vector3.Cross(Vector3.UnitY, z);
        x = x.LengthSquared() < 1e-8f ? Vector3.UnitX : Vector3.Normalize(x);
        var y = Vector3.Cross(z, x);
        var rotation = Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
        return new SceneCamera(eye, rotation, preview.FieldOfView, min, size);
    }

    // 選んだ当たりのギズモ。戻り値 = ギズモを触っている
    private bool updateGizmo(SceneCamera camera, ImDrawListPtr draw, bool hovered)
    {
        var c = SelectedCollider;
        if (c == null || Preview == null || ColliderPose(c) is not { } pose) { _wasDragging = false; return false; }
        var world = Preview.World;
        if (_proxy.IsNull || !world.IsAlive(_proxy))
        {
            _proxy = world.CreateEntity("GizmoProxy");
            world.Add(_proxy, new Transform(Vector3.Zero));
        }
        ref var proxy = ref world.Get<Transform>(_proxy);
        if (!_gizmo.Dragging) { proxy.Position = pose.Position; proxy.Rotation = pose.Rotation; proxy.Scale = Vector3.One; proxy.MarkDirty(); }
        if (_gizmo.Dragging && !_wasDragging) { _dragStartRadius = c.Radius; _dragStartHalfHeight = c.HalfHeight; }
        if (_gizmo.Update(camera, draw, world, _proxy, hovered, out var result))
        {
            ref var t = ref world.Get<Transform>(_proxy);
            t.Position = result.Position;
            t.Rotation = result.Rotation;
            t.Scale = result.Scale;
            t.MarkDirty();
            if (_gizmo.Mode == GizmoMode.Scale)
            {
                var s = Vector3.Abs(result.Scale);
                if (c.Shape == BonePhysicsColliderShape.Capsule)
                {
                    c.Radius = Math.Max(0.001f, _dragStartRadius * MathF.Max(s.X, s.Z));
                    c.HalfHeight = Math.Max(0, _dragStartHalfHeight * s.Y);
                }
                else c.Radius = Math.Max(0.001f, _dragStartRadius * MathF.Max(MathF.Max(s.X, s.Y), s.Z));
                editing();
            }
            else MoveCollider(SelectedIndex, result.Position, result.Rotation, commitNow: false);
        }
        _wasDragging = _gizmo.Dragging;
        return _gizmo.Dragging || _gizmo.Hovered;
    }

    // Ctrl + 左ドラッグで粒を引っ張る。戻り値 = 引っ張っている
    private bool updateParticleDrag(SceneCamera camera, bool hovered, Vector2 min)
    {
        if (Preview == null || !Preview.World.IsAlive(Root)) return false;
        var io = ImGui.GetIO();
        if (_dragParticle >= 0 && _dragByMouse)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) { PullParticle(-1, null); _dragByMouse = false; return false; }
            PullParticle(_dragParticle, camera.Position + camera.RayDirection(io.MousePos) * _dragDepth);
            return true;
        }
        if (!hovered || !io.KeyCtrl || !ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return false;
        var particles = Preview.GetBonePhysicsParticles(Root);
        var parents = Preview.GetBonePhysicsParticleParents(Root);
        var best = -1;
        var bestDistance = 14.0f;
        for (int i = 0; i < particles.Length && i < parents.Length; i++)
        {
            if (parents[i] < 0 || Preview.WorldToPixel(particles[i].Simulated) is not { } p) continue;
            var d = Vector2.Distance(p, io.MousePos - min);
            if (d < bestDistance) { bestDistance = d; best = i; }
        }
        if (best < 0) return false;
        var depth = Vector3.Dot(particles[best].Simulated - camera.Position, camera.RayDirection(io.MousePos));
        _dragDepth = depth > 0.01f ? depth : Vector3.Distance(particles[best].Simulated, camera.Position);
        PullParticle(best, particles[best].Simulated);
        _dragByMouse = _dragParticle >= 0;
        return true;
    }

    // 左の Colliders
    private void drawColliderList(float height)
    {
        var asset = Asset!;
        ImGui.SeparatorText("Colliders");
        foreach (var shape in new[] { BonePhysicsColliderShape.Sphere, BonePhysicsColliderShape.Capsule, BonePhysicsColliderShape.Plane })
        {
            if (ImGui.SmallButton($"+ {shape}")) AddCollider(shape);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Add on the selected bone");
            ImGui.SameLine();
        }
        ImGui.NewLine();
        ImGui.BeginChild("##colliders", new Vector2(0, Math.Max(70, height * 0.13f)), ImGuiChildFlags.Borders);
        var touched = Preview != null && Preview.World.IsAlive(Root)
            ? Preview.GetBonePhysicsColliders(Root).Where(c => c.Touched).Select(c => c.ColliderId).ToHashSet()
            : new HashSet<int>();
        for (int i = 0; i < asset.Colliders.Count; i++)
        {
            var c = asset.Colliders[i];
            var color = !c.Enabled ? new Vector4(0.5f, 0.5f, 0.5f, 1) : touched.Contains(c.Id) ? new Vector4(1, 0.4f, 0.35f, 1) : new Vector4(0.6f, 1, 0.65f, 1);
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            if (ImGui.Selectable($"{c.Name}  [{c.Shape}]##col{i}", Selection == SelectionKind.Collider && SelectedIndex == i)) { Selection = SelectionKind.Collider; SelectedIndex = i; }
            ImGui.PopStyleColor();
            if (ImGui.BeginPopupContextItem($"##colctx{i}"))
            {
                if (ImGui.MenuItem("Remove Collider")) RemoveCollider(i);
                ImGui.EndPopup();
            }
        }
        ImGui.EndChild();
        if (ImGui.RadioButton("Move (W)", _gizmo.Mode == GizmoMode.Translate)) _gizmo.Mode = GizmoMode.Translate;
        ImGui.SameLine();
        if (ImGui.RadioButton("Rotate (E)", _gizmo.Mode == GizmoMode.Rotate)) _gizmo.Mode = GizmoMode.Rotate;
        ImGui.SameLine();
        if (ImGui.RadioButton("Size (R)", _gizmo.Mode == GizmoMode.Scale)) _gizmo.Mode = GizmoMode.Scale;
    }

    // 右 : 当たりの Details
    private void drawCollider(BonePhysicsCollider c)
    {
        ImGui.SeparatorText("Collider");
        var name = c.Name;
        if (ImGui.InputText("Name", ref name, 128)) { c.Name = name; editing(); }
        var world = Preview?.World;
        if (ImGui.BeginCombo("Bone", c.Bone))
        {
            if (world != null)
                foreach (var b in _bones.Where(b => world.IsAlive(b)))
                {
                    var boneName = world.Get<EntityInfo>(b).Name;
                    if (ImGui.Selectable(boneName, boneName == c.Bone)) { c.Bone = boneName; Changed(); }
                }
            ImGui.EndCombo();
        }
        if (boneByName(c.Bone).IsNull) ImGui.TextColored(new Vector4(1, 0.6f, 0.3f, 1), "The bone is not in the preview character");
        var shape = (int)c.Shape;
        var shapes = Enum.GetNames<BonePhysicsColliderShape>();
        if (ImGui.Combo("Shape", ref shape, shapes, shapes.Length)) { c.Shape = (BonePhysicsColliderShape)shape; ValuesChanged(); }
        var position = c.Position;
        if (ImGui.DragFloat3("Position", ref position, 0.002f, -10, 10, "%.3f")) { c.Position = position; editing(); }
        tip("In the bone's space (m)");
        var rotation = c.Rotation;
        if (ImGui.DragFloat3("Rotation", ref rotation, 0.5f, -360, 360, "%.1f")) { c.Rotation = rotation; editing(); }
        tip("Degrees. Capsule : local Y is the axis / Plane : local +Y is the front");
        if (c.Shape != BonePhysicsColliderShape.Plane)
        {
            floatField("Radius", ref c.Radius, 0.002f, 0.001f, 5, "m");
            if (c.Shape == BonePhysicsColliderShape.Capsule) floatField("Half Height", ref c.HalfHeight, 0.002f, 0, 5, "Half the length of the axis segment (m)");
            var inside = c.Inside;
            if (ImGui.Checkbox("Inside", ref inside)) { c.Inside = inside; ValuesChanged(); }
            tip("Keep the particles inside (instead of outside)");
        }
        var enabled = c.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled)) { c.Enabled = enabled; ValuesChanged(); }
        ImGui.SeparatorText("Affects Groups");
        ImGui.TextDisabled(c.Groups.Count == 0 ? "All groups (none ticked)" : $"{c.Groups.Count} groups");
        foreach (var g in Asset!.Groups)
        {
            var on = c.Groups.Contains(g.Name);
            if (ImGui.Checkbox($"{g.Name}##aff", ref on))
            {
                if (on) c.Groups.Add(g.Name); else c.Groups.Remove(g.Name);
                ValuesChanged();
            }
        }
        if (ColliderPose(c) is { } pose) ImGui.TextDisabled($"World : {pose.Position.X:F3}, {pose.Position.Y:F3}, {pose.Position.Z:F3}");
        if (ImGui.Button("Remove Collider")) RemoveCollider(SelectedIndex);
    }

    // Settings の横の組
    private void drawLateralLinks()
    {
        var asset = Asset!;
        ImGui.SeparatorText("Lateral Links");
        var roots = ChainRoots();
        if (asset.LateralLinks.Count == 0) ImGui.TextDisabled("Automatic : neighbours by angle in each group");
        for (int i = 0; i < asset.LateralLinks.Count; i++)
        {
            var l = asset.LateralLinks[i];
            ImGui.PushID(i);
            ImGui.SetNextItemWidth(130);
            if (ImGui.BeginCombo("##a", l.A))
            {
                foreach (var r in roots) if (ImGui.Selectable(r, r == l.A)) { l.A = r; ValuesChanged(); }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            ImGui.TextUnformatted("-");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(130);
            if (ImGui.BeginCombo("##b", l.B))
            {
                foreach (var r in roots) if (ImGui.Selectable(r, r == l.B)) { l.B = r; ValuesChanged(); }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("x")) { RemoveLateralLink(i); ImGui.PopID(); break; }
            ImGui.PopID();
        }
        if (ImGui.Button("+ Pair") && roots.Count >= 2)
        {
            // まだ無い組 (となりどうしを先に)
            for (int k = 0; k + 1 < roots.Count; k++)
                if (!asset.LateralLinks.Any(l => (l.A == roots[k] && l.B == roots[k + 1]) || (l.A == roots[k + 1] && l.B == roots[k]))) { AddLateralLink(roots[k], roots[k + 1]); break; }
        }
        ImGui.SameLine();
        if (ImGui.Button("Copy Automatic Pairs")) CopyAutomaticLinks();
        tip("Write the automatic pairs here, then edit them");
        ImGui.SameLine();
        ImGui.BeginDisabled(asset.LateralLinks.Count == 0);
        if (ImGui.Button("Clear")) { asset.LateralLinks.Clear(); ValuesChanged(); }
        ImGui.EndDisabled();
    }

    // グループの プリセット
    private void drawPresetCombo()
    {
        var presets = new[] { "Hair", "Skirt", "Ribbon", "Stiff" };
        ImGui.SetNextItemWidth(110);
        ImGui.Combo("##preset", ref _presetChoice, presets, presets.Length);
        ImGui.SameLine();
        if (ImGui.Button("Apply Preset")) ApplyPreset(SelectedIndex, presets[_presetChoice]);
        tip("Reset every value of this group to the preset (the name stays)");
    }

    // 線 : 横の拘束 / 引っ張っている粒
    private void addLinkLines(PreviewScene preview, (Vector3 Simulated, Vector3 Animated)[] particles)
    {
        DrawnLinks = 0;
        if (ShowLinks)
            foreach (var (a, b) in preview.GetBonePhysicsLinks(Root))
            {
                if (a < 0 || b < 0 || a >= particles.Length || b >= particles.Length) continue;
                line(preview, particles[a].Simulated, particles[b].Simulated, LinkLineColor);
                DrawnLinks++;
            }
        if (_dragParticle >= 0 && _dragParticle < particles.Length)
        {
            line(preview, particles[_dragParticle].Simulated, _dragTarget, PulledColor);
            cross(preview, _dragTarget, 0.02f, PulledColor);
        }
    }

    private uint colliderColor(BonePhysicsColliderInfo c)
    {
        var selected = SelectedCollider;
        if (selected != null && c.ColliderId == selected.Id && c.ColliderId != 0) return SelectedColliderColor;
        if (c.Touched) { DrawnTouched++; return TouchedColliderColor; }
        return c.Inside ? InsideColliderColor : ColliderColor;
    }
}
