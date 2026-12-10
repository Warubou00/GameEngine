using System.Numerics;
using GameEngine;
using GameEngine.Rendering;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v6.6 BP4 : Bone Physics Editor の窓の絵 (道具の帯 / 左 = キャラ・名前で足す・骨の木・鎖・グループ / 真ん中 = プレビュー / 右 = Details)
// ==========================================================================
public sealed partial class BonePhysicsEditor
{
    // グループの色 (骨の木の字 / プレビューの線。グループの順)
    private static readonly Vector4[] GroupColors =
    {
        new(1.0f, 0.75f, 0.3f, 1), new(0.45f, 0.8f, 1.0f, 1), new(1.0f, 0.5f, 0.75f, 1), new(0.6f, 1.0f, 0.45f, 1), new(0.8f, 0.6f, 1.0f, 1), new(1.0f, 1.0f, 0.5f, 1),
    };
    private static readonly uint BoneColor = DebugDraw.Color(0.55f, 0.55f, 0.6f);
    private static readonly uint SelectedBoneColor = DebugDraw.Color(1.0f, 0.95f, 0.2f);
    private static readonly uint ParticleColor = DebugDraw.Color(1.0f, 1.0f, 1.0f);
    private static readonly uint AnimatedColor = DebugDraw.Color(0.5f, 0.5f, 0.5f, 0.7f);
    private static readonly uint ColliderColor = DebugDraw.Color(0.3f, 1.0f, 0.4f);
    private static readonly uint InsideColliderColor = DebugDraw.Color(0.3f, 0.85f, 1.0f);
    private static readonly uint WindColor = DebugDraw.Color(0.4f, 0.8f, 1.0f);

    private string _addPattern = "Hair_*_0";
    private int _addGroup;
    private bool _showAnimated;
    private int _curveKey = -1;
    private string? _openCurve;

    public static Vector4 GroupColor(int index) => GroupColors[((index % GroupColors.Length) + GroupColors.Length) % GroupColors.Length];

    private int groupIndexOf(string? name)
    {
        var asset = Asset!;
        for (int i = 0; i < asset.Groups.Count; i++) if (asset.Groups[i].Name == name) return i;
        return 0;
    }

    public void Draw()
    {
        HasFocus = false;
        if (!IsOpen || Asset == null) return;
        noticeReload();
        if (_loadedCharacter != characterKey()) rebuildCharacter();   // 外で書き換えて読み直された
        updateSimulation();
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowSize(new Vector2(Math.Min(1500, viewport.WorkSize.X * 0.85f), Math.Min(860, viewport.WorkSize.Y * 0.85f)), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new Vector2(0.5f, 0.5f));
        var open = true;
        var title = $"Bone Physics Editor - {System.IO.Path.GetFileName(Path)}{(_dirty ? " *" : "")}###BonePhysicsEditor";
        var visible = ImGui.Begin(title, ref open, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!open)
        {
            ImGui.End();
            Close();
            return;
        }
        if (!visible) { ImGui.End(); return; }
        HasFocus = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        drawToolbar();
        var avail = ImGui.GetContentRegionAvail();
        const float LeftWidth = 300, RightWidth = 360;
        ImGui.BeginChild("##left", new Vector2(LeftWidth, avail.Y), ImGuiChildFlags.Borders);
        drawLeft(avail.Y);
        ImGui.EndChild();
        ImGui.SameLine();
        var viewWidth = Math.Max(50, avail.X - LeftWidth - RightWidth - 16);
        ImGui.BeginChild("##view", new Vector2(viewWidth, avail.Y), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        drawView(ImGui.GetContentRegionAvail());
        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild("##details", new Vector2(RightWidth, avail.Y), ImGuiChildFlags.Borders);
        drawDetails();
        ImGui.EndChild();

        if (HasFocus) handleKeys();
        if (_pendingCommit && !ImGui.IsAnyItemActive() && !_gizmo.Dragging) commit();
        if (_dirty && ImGui.GetTime() - _changedAt > SaveDelay && !ImGui.IsAnyItemActive() && !_gizmo.Dragging) Flush();
        ImGui.End();
    }

    private void handleKeys()
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput) return;
        if (io.KeyCtrl)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Z)) { if (io.KeyShift) Redo(); else Undo(); }
            if (ImGui.IsKeyPressed(ImGuiKey.Y)) Redo();
            if (ImGui.IsKeyPressed(ImGuiKey.S)) Flush();
            return;
        }
        if (ImGui.IsKeyPressed(ImGuiKey.Space)) Playing = !Playing;
        if (ImGui.IsKeyPressed(ImGuiKey.F)) FrameAll();
        // v6.7 BP5 : ギズモ / 当たりを消す
        if (ImGui.IsKeyPressed(ImGuiKey.W)) _gizmo.Mode = GizmoMode.Translate;
        if (ImGui.IsKeyPressed(ImGuiKey.E)) _gizmo.Mode = GizmoMode.Rotate;
        if (ImGui.IsKeyPressed(ImGuiKey.R)) _gizmo.Mode = GizmoMode.Scale;
        if (ImGui.IsKeyPressed(ImGuiKey.Delete) && SelectedCollider != null) RemoveCollider(SelectedIndex);
    }

    // ---------------------------------------------------------------------
    // 道具の帯
    // ---------------------------------------------------------------------

    private void drawToolbar()
    {
        if (ImGui.Button("Save")) Flush();
        ImGui.SameLine();
        ImGui.BeginDisabled(_undo.Count == 0);
        if (ImGui.Button("Undo")) Undo();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(_redo.Count == 0);
        if (ImGui.Button("Redo")) Redo();
        ImGui.EndDisabled();
        separator();
        if (ImGui.Button(Playing ? "Pause" : "Play")) Playing = !Playing;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Space");
        ImGui.SameLine();
        if (ImGui.Button("Step")) StepOnce();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pause and advance one step (1 / Rate s)");
        ImGui.SameLine();
        if (ImGui.Button("Reset")) ResetSimulation();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(90);
        ImGui.SliderFloat("Speed", ref Speed, 0.05f, 1, "%.2f x");
        separator();
        ImGui.SetNextItemWidth(120);
        var motion = (int)Movement;
        var motions = Enum.GetNames<Motion>();
        if (ImGui.Combo("Move", ref motion, motions, motions.Length)) Movement = (Motion)motion;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Move the character : back and forth / in a circle / run forward");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(70);
        ImGui.DragFloat("m/s", ref MotionSpeed, 0.05f, 0.1f, 12, "%.1f");
        ImGui.SameLine();
        if (ImGui.Button("Teleport")) Teleport();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Jump 3 m forward (Settings : Teleport Distance / Mode)");
        ImGui.SameLine();
        if (ImGui.Button("Stop")) SuddenStop();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Stop moving at once");
        separator();
        ImGui.SetNextItemWidth(70);
        ImGui.DragFloat("Wind", ref WindStrength, 0.1f, 0, 50, "%.1f");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Wind (m/s²) of a VFX Force Field in the preview. Groups : Wind Scale / Wind Turbulence");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(70);
        ImGui.DragFloat("Dir", ref WindYaw, 1, -360, 360, "%.0f deg");
        separator();
        ImGui.Checkbox("Physics", ref PhysicsEnabled);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off : the animated pose without sway (compare)");

        // 2 行目 : 表示 / 性能
        ImGui.Checkbox("Model", ref ShowModel);
        ImGui.SameLine();
        ImGui.Checkbox("Bones", ref ShowBones);
        ImGui.SameLine();
        ImGui.Checkbox("Particles", ref ShowParticles);
        ImGui.SameLine();
        ImGui.Checkbox("Animated", ref _showAnimated);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Also draw the animated (target) positions of the particles in grey");
        ImGui.SameLine();
        ImGui.Checkbox("Colliders", ref ShowColliders);
        ImGui.SameLine();
        ImGui.Checkbox("X-Ray", ref XRay);
        ImGui.SameLine();
        ImGui.Checkbox("Grid", ref ShowGrid);
        ImGui.SameLine();
        ImGui.Checkbox("Follow", ref FollowCharacter);
        ImGui.SameLine();
        if (ImGui.Button("Frame (F)")) FrameAll();
        if (Preview != null && Preview.World.IsAlive(Root))
        {
            var s = Preview.BonePhysicsStats;
            var counts = Preview.GetBonePhysicsCounts(Root);
            var bp = Preview.World.Has<BonePhysics>(Root) ? Preview.World.Get<BonePhysics>(Root) : default;
            separator();
            ImGui.TextDisabled($"{s.Milliseconds:F3} ms  {s.Particles} particles  {bp.ChainCount} chains  {counts.Links} links  {counts.Colliders} colliders  {s.Steps} steps");
        }
    }

    private static void separator()
    {
        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();
    }

    // ---------------------------------------------------------------------
    // 左 : キャラ / 名前で足す / 骨の木 / 鎖 / グループ
    // ---------------------------------------------------------------------

    private void drawLeft(float height)
    {
        var asset = Asset!;
        ImGui.SeparatorText("Character");
        assetCombo("Skeleton", asset.Skeleton, AssetKind.FbxSkeleton, path => SetCharacter(path, asset.PreviewModel ?? modelBeside(path), asset.PreviewClips.FirstOrDefault()),
                   "(test rig)", "The .skl.fbx to preview with (not used at run time). None = a built-in test rig");
        ImGui.BeginDisabled(asset.Skeleton == null);
        assetCombo("Model", asset.PreviewModel, AssetKind.FbxModel, path => SetCharacter(asset.Skeleton, path, asset.PreviewClips.FirstOrDefault()), "(none)", "The mesh drawn in the preview");
        assetCombo("Clip", asset.PreviewClips.FirstOrDefault(), AssetKind.FbxAnimation, path => SetCharacter(asset.Skeleton, asset.PreviewModel, path), "(rest pose)", "Animation played in the preview");
        ImGui.EndDisabled();
        if (CharacterError != null) ImGui.TextColored(new Vector4(1, 0.4f, 0.3f, 1), CharacterError);
        if (UsingTestRig) ImGui.TextDisabled("Test rig : Hair_A..E / Skirt_0..7 / Ribbon_L,R");
        // v6.7 BP5 : 自動の準備
        if (ImGui.Button("Auto Setup")) RunAutoSetup();
        tip("Add chains from bone names (Hair / Skirt / Ribbon) and capsules on the body bones (fitted to the skin when a Model is set). Existing ones are kept");
        if (LastAutoSetup is { } auto) { ImGui.SameLine(); ImGui.TextDisabled($"+{auto.Chains} chains, +{auto.Colliders} colliders"); }

        // 名前で足す
        ImGui.SeparatorText("Add Chains by Name");
        ImGui.SetNextItemWidth(130);
        ImGui.InputText("##pattern", ref _addPattern, 128);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Root bone name. * and ? match any (Hair_*_0 = every hair strand)");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(80);
        var groupNames = asset.Groups.Select(g => g.Name).ToArray();
        if (groupNames.Length > 0)
        {
            _addGroup = Math.Clamp(_addGroup, 0, groupNames.Length - 1);
            ImGui.Combo("##group", ref _addGroup, groupNames, groupNames.Length);
            ImGui.SameLine();
        }
        if (ImGui.Button("Add")) AddChains(_addPattern, groupNames.Length > 0 ? groupNames[_addGroup] : "");
        ImGui.TextDisabled($"{MatchBones(_addPattern).Count} bones match");

        // 骨の木
        var chainOf = ChainOfBones();
        ImGui.SeparatorText("Bones");
        ImGui.BeginChild("##bones", new Vector2(0, Math.Max(120, height * 0.32f)), ImGuiChildFlags.Borders);
        if (Preview != null)
        {
            var world = Preview.World;
            foreach (var bone in _bones.Where(b => world.IsAlive(b) && !_bones.Contains(world.Get<Transform>(b).Parent)).ToList()) drawBoneTree(bone, chainOf);
        }
        ImGui.EndChild();

        // 鎖
        ImGui.SeparatorText("Chains");
        ImGui.BeginChild("##chains", new Vector2(0, Math.Max(80, height * 0.16f)), ImGuiChildFlags.Borders);
        for (int i = 0; i < asset.Chains.Count; i++)
        {
            var chain = asset.Chains[i];
            var matched = MatchBones(chain.Root).Count;
            ImGui.PushStyleColor(ImGuiCol.Text, chain.Enabled ? GroupColor(groupIndexOf(chain.Group)) : new Vector4(0.5f, 0.5f, 0.5f, 1));
            if (ImGui.Selectable($"{chain.Root}  [{chain.Group}]  x{matched}##chain{i}", Selection == SelectionKind.Chain && SelectedIndex == i)) { Selection = SelectionKind.Chain; SelectedIndex = i; }
            ImGui.PopStyleColor();
            if (ImGui.BeginPopupContextItem($"##chainctx{i}"))
            {
                if (ImGui.MenuItem("Remove Chain")) RemoveChain(i);
                ImGui.EndPopup();
            }
        }
        ImGui.EndChild();

        drawColliderList(height);   // v6.7 BP5

        // グループ
        ImGui.SeparatorText("Groups");
        if (ImGui.Selectable("Settings (whole asset)", Selection == SelectionKind.Settings)) Selection = SelectionKind.Settings;
        for (int i = 0; i < asset.Groups.Count; i++)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, GroupColor(i));
            var users = asset.Chains.Count(c => c.Group == asset.Groups[i].Name);
            if (ImGui.Selectable($"{asset.Groups[i].Name}  ({users} chains)##group{i}", Selection == SelectionKind.Group && SelectedIndex == i)) { Selection = SelectionKind.Group; SelectedIndex = i; }
            ImGui.PopStyleColor();
            if (ImGui.BeginPopupContextItem($"##groupctx{i}"))
            {
                if (ImGui.MenuItem("Remove Group")) RemoveGroup(i);
                ImGui.EndPopup();
            }
        }
        if (ImGui.Button("+ Group")) ImGui.OpenPopup("##addgroup");
        if (ImGui.BeginPopup("##addgroup"))
        {
            foreach (var preset in new[] { "Hair", "Skirt", "Ribbon", "Stiff" }) if (ImGui.MenuItem(preset)) AddGroup(preset);
            ImGui.EndPopup();
        }
    }

    // 同じフォルダの同じ名前の .mod.fbx (Girl.skl.fbx → Girl.mod.fbx)
    private string? modelBeside(string? skeleton)
    {
        if (skeleton == null) return null;
        var model = skeleton.Replace(GameEngine.Fbx.FbxAsset.SkeletonExtension, GameEngine.Fbx.FbxAsset.ModelExtension);
        return _database.Find(model) is { Kind: AssetKind.FbxModel } ? model : null;
    }

    private void assetCombo(string label, string? current, AssetKind kind, Action<string?> set, string none, string tooltip)
    {
        ImGui.SetNextItemWidth(210);
        if (ImGui.BeginCombo(label, current != null ? System.IO.Path.GetFileName(current) : none))
        {
            if (ImGui.Selectable(none, current == null)) set(null);
            foreach (var entry in _database.Entries.Where(e => e.Kind == kind).OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
                if (ImGui.Selectable(entry.Path, entry.Path == current)) set(entry.Path);
            ImGui.EndCombo();
        }
        if (ImGui.BeginDragDropTarget())
        {
            if (ProjectPanel.AcceptDrop(kind) is { } dropped) set(dropped.Path);
            ImGui.EndDragDropTarget();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
    }

    private void drawBoneTree(Entity bone, Dictionary<Entity, int> chainOf)
    {
        var world = Preview!.World;
        var asset = Asset!;
        var children = Hierarchy.GetChildren(world, bone).Where(c => _bones.Contains(c)).ToList();
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (children.Count == 0) flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
        if (bone == SelectedBone) flags |= ImGuiTreeNodeFlags.Selected;
        // 鎖に入っていない骨と、鎖の根元は開いておく (毛先の骨は閉じる)
        var inChain = chainOf.TryGetValue(bone, out var chainIndex);
        var isRoot = inChain && !chainOf.ContainsKey(world.Get<Transform>(bone).Parent);
        if (!inChain) flags |= ImGuiTreeNodeFlags.DefaultOpen;
        if (inChain) ImGui.PushStyleColor(ImGuiCol.Text, GroupColor(groupIndexOf(asset.Chains[chainIndex].Group)));
        var name = world.Get<EntityInfo>(bone).Name;
        var open = ImGui.TreeNodeEx($"{name}{(isRoot ? "  (chain)" : "")}##bone{bone.Id}", flags);
        if (inChain) ImGui.PopStyleColor();
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
        {
            SelectedBone = bone;
            if (inChain) { Selection = SelectionKind.Chain; SelectedIndex = chainIndex; }
        }
        if (ImGui.BeginPopupContextItem($"##bonectx{bone.Id}"))
        {
            SelectedBone = bone;
            foreach (var g in asset.Groups) if (ImGui.MenuItem($"Make Chain From Here ({g.Name})")) AddChainFrom(bone, g.Name);
            if (inChain && ImGui.MenuItem($"Remove Chain ({asset.Chains[chainIndex].Root})")) RemoveChain(chainIndex);
            ImGui.EndPopup();
        }
        if (children.Count == 0 || !open) return;
        foreach (var child in children) drawBoneTree(child, chainOf);
        ImGui.TreePop();
    }

    // ---------------------------------------------------------------------
    // 右 : Details
    // ---------------------------------------------------------------------

    private void drawDetails()
    {
        var asset = Asset!;
        clampSelection();
        switch (Selection)
        {
        case SelectionKind.Settings: drawSettings(asset.Settings); break;
        case SelectionKind.Group: drawGroup(asset.Groups[SelectedIndex]); break;
        case SelectionKind.Chain: drawChain(asset.Chains[SelectedIndex]); break;
        case SelectionKind.Collider: drawCollider(asset.Colliders[SelectedIndex]); break;
        }
        if (Preview != null && Preview.World.IsAlive(Root) && Preview.World.Has<BonePhysics>(Root) && Preview.World.Get<BonePhysics>(Root).Warning is { } warning)
        {
            ImGui.Separator();
            ImGui.TextColored(new Vector4(1, 0.75f, 0.3f, 1), warning);
        }
    }

    private void drawSettings(BonePhysicsSettings s)
    {
        ImGui.SeparatorText("Settings");
        var rate = s.Rate;
        if (ImGui.DragFloat("Rate", ref rate, 1, 10, 1000, "%.0f /s")) { s.Rate = Math.Clamp(rate, 10, 1000); editing(); }
        tip("Fixed steps per second");
        var substeps = s.Substeps;
        if (ImGui.SliderInt("Substeps", ref substeps, 1, 16)) { s.Substeps = substeps; editing(); }
        var maxSteps = s.MaxStepsPerFrame;
        if (ImGui.SliderInt("Max Steps / Frame", ref maxSteps, 1, 64)) { s.MaxStepsPerFrame = maxSteps; editing(); }
        var preroll = s.PrerollTime;
        if (ImGui.DragFloat("Preroll", ref preroll, 0.01f, 0, 2, "%.2f s")) { s.PrerollTime = Math.Clamp(preroll, 0, 2); editing(); }
        tip("After Reset, simulate this long in the rest pose first (starts hanging)");
        var gravity = s.Gravity;
        if (ImGui.DragFloat3("Gravity", ref gravity, 0.05f)) { s.Gravity = gravity; editing(); }
        ImGui.SeparatorText("Teleport");
        var reference = s.ReferenceBone;
        if (ImGui.InputText("Reference Bone", ref reference, 128)) { s.ReferenceBone = reference; editing(); }
        tip("Bone whose motion is used for inertia / teleport (empty = the BonePhysics object)");
        var distance = s.TeleportDistance;
        if (ImGui.DragFloat("Teleport Distance", ref distance, 0.05f, 0, 100, "%.2f m")) { s.TeleportDistance = Math.Max(0, distance); editing(); }
        var angle = s.TeleportAngle;
        if (ImGui.DragFloat("Teleport Angle", ref angle, 1, 0, 180, "%.0f deg")) { s.TeleportAngle = Math.Clamp(angle, 0, 180); editing(); }
        var mode = (int)s.TeleportMode;
        var modes = Enum.GetNames<BonePhysicsTeleportMode>();
        if (ImGui.Combo("Teleport Mode", ref mode, modes, modes.Length)) { s.TeleportMode = (BonePhysicsTeleportMode)mode; editing(); commit(); }
        ImGui.SeparatorText("LOD");
        var lod = s.LodDistance is { Length: 2 } l ? new Vector2(l[0], l[1]) : new Vector2(20, 50);
        if (ImGui.DragFloat2("LOD Distance", ref lod, 0.5f, 0, 1000, "%.0f m")) { s.LodDistance = new[] { Math.Max(0, lod.X), Math.Max(lod.X, lod.Y) }; editing(); }
        tip("Farther than [0] : half the steps. Farther than [1] : fade out and stop. 0 = off");
        var cull = s.CullOffScreen;
        if (ImGui.Checkbox("Cull Off Screen", ref cull)) { s.CullOffScreen = cull; editing(); commit(); }
        drawLateralLinks();   // v6.7 BP5
    }

    private void drawGroup(BonePhysicsGroup g)
    {
        ImGui.SeparatorText("Group");
        var name = g.Name;
        if (ImGui.InputText("Name", ref name, 64, ImGuiInputTextFlags.EnterReturnsTrue) && name.Length > 0 && name != g.Name && Asset!.Groups.All(x => x.Name != name))
        {
            foreach (var c in Asset.Chains) if (c.Group == g.Name) c.Group = name;   // 鎖の名前も一緒に
            g.Name = name;
            Changed();
        }
        tip("Press Enter to rename (chains of this group follow)");
        drawPresetCombo();   // v6.7 BP5
        ImGui.TextDisabled("Curves : root (0) -> tip (1)");
        curve("Stiffness", g.Stiffness, "Pull back to the animated pose (1 = rigid / 0 = free)");
        curve("Bend", g.Bend, "Bending stiffness (1 = straight)");
        curve("Damping", g.Damping, "Velocity lost per second (0..1)");
        curve("Radius", g.Radius, "Particle radius (m) for colliders", max: 1);
        floatField("Stretch", ref g.Stretch, 0.01f, 0, 1, "1 = does not stretch");
        floatField("Drag", ref g.Drag, 0.02f, 0, 20, "Air drag (1/s)");
        floatField("Gravity Scale", ref g.GravityScale, 0.02f, -5, 5);
        floatField("Max Velocity", ref g.MaxVelocity, 0.1f, 0, 200, "m/s (0 = no limit)");
        ImGui.SeparatorText("Inertia / Limits");
        floatField("Linear Inertia", ref g.LinearInertia, 0.01f, 0, 1, "How much of the character's movement the chain feels (1 = trails behind when running)");
        floatField("Angular Inertia", ref g.AngularInertia, 0.01f, 0, 1);
        floatField("Angle Limit", ref g.AngleLimit, 0.5f, 0, 180, "Max degrees away from the animated direction (0 = no limit)");
        floatField("Friction", ref g.Friction, 0.01f, 0, 1);
        var segment = g.SegmentCollision;
        if (ImGui.Checkbox("Segment Collision", ref segment)) { g.SegmentCollision = segment; editing(); commit(); }
        ImGui.SeparatorText("Wind");
        floatField("Wind Scale", ref g.WindScale, 0.02f, -10, 10);
        floatField("Wind Turbulence", ref g.WindTurbulence, 0.01f, 0, 1);
        ImGui.SeparatorText("Lateral (skirt ring)");
        var l = g.Lateral;
        var enabled = l.Enabled;
        if (ImGui.Checkbox("Enabled##lateral", ref enabled)) { l.Enabled = enabled; editing(); commit(); }
        ImGui.SameLine();
        var loop = l.Loop;
        if (ImGui.Checkbox("Loop", ref loop)) { l.Loop = loop; editing(); commit(); }
        ImGui.SameLine();
        var shear = l.Shear;
        if (ImGui.Checkbox("Shear", ref shear)) { l.Shear = shear; editing(); commit(); }
        floatField("Min Ratio", ref l.MinRatio, 0.01f, 0, 1);
        floatField("Max Ratio", ref l.MaxRatio, 0.01f, 1, 3);
        floatField("Stiffness##lateral", ref l.Stiffness, 0.01f, 0, 1);
    }

    private void drawChain(BonePhysicsChain c)
    {
        ImGui.SeparatorText("Chain");
        var root = c.Root;
        if (ImGui.InputText("Root", ref root, 128)) { c.Root = root; editing(shape: true); }
        tip("Root bone name (* ? patterns)");
        ImGui.TextDisabled($"{MatchBones(c.Root).Count} bones match");
        var end = c.End;
        if (ImGui.InputText("End", ref end, 128)) { c.End = end; editing(shape: true); }
        tip("Last bone (empty = follow while a bone has one child)");
        var asset = Asset!;
        if (ImGui.BeginCombo("Group", c.Group))
        {
            foreach (var g in asset.Groups) if (ImGui.Selectable(g.Name, g.Name == c.Group)) { c.Group = g.Name; Changed(); }
            ImGui.EndCombo();
        }
        var tipLength = c.TipLength;
        if (ImGui.DragFloat("Tip Length", ref tipLength, 0.005f, 0, 2, "%.3f m")) { c.TipLength = Math.Max(0, tipLength); editing(shape: true); }
        tip("Length past the last bone (0 = same as the bone before)");
        var on = c.Enabled;
        if (ImGui.Checkbox("Enabled", ref on)) { c.Enabled = on; Changed(); }
        if (ImGui.Button("Remove Chain")) RemoveChain(SelectedIndex);
    }

    private void floatField(string label, ref float value, float speed, float min, float max, string? tooltip = null)
    {
        var v = value;
        if (ImGui.DragFloat(label, ref v, speed, min, max, "%.3f")) { value = Math.Clamp(v, min, max); editing(); }
        if (tooltip != null) tip(tooltip);
    }

    // 曲線 : 根元 / 毛先 の 2 つの数 (2 つのキーの直線の時) と小さな絵。絵をクリックすると大きな編集
    private void curve(string label, VfxCurve curve, string tooltip, float max = 1)
    {
        ImGui.PushID(label);
        var simple = curve.Keys.Count == 2 && curve.Keys[0].Time == 0 && curve.Keys[1].Time == 1;
        if (simple)
        {
            var v = new Vector2(curve.Keys[0].Value, curve.Keys[1].Value);
            ImGui.SetNextItemWidth(150);
            if (ImGui.DragFloat2("##rt", ref v, 0.005f, 0, max, "%.3f"))
            {
                curve.Keys[0] = new VfxCurveKey(0, Math.Clamp(v.X, 0, max));
                curve.Keys[1] = new VfxCurveKey(1, Math.Clamp(v.Y, 0, max));
                editing();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{tooltip}\nRoot / Tip");
        }
        else ImGui.TextDisabled($"{curve.Keys.Count} keys");
        ImGui.SameLine();
        if (CurveEditorWidget.Thumbnail("##thumb", curve, new Vector2(60, ImGui.GetFrameHeight()))) _openCurve = _openCurve == label ? null : label;
        ImGui.SameLine();
        ImGui.TextUnformatted(label);
        if (_openCurve == label && CurveEditorWidget.Edit("##edit", curve, new Vector2(Math.Max(200, ImGui.GetContentRegionAvail().X - 8), 140), ref _curveKey)) editing();
        ImGui.PopID();
    }

    private static void tip(string text)
    {
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    // ---------------------------------------------------------------------
    // プレビュー
    // ---------------------------------------------------------------------

    private void drawView(Vector2 size)
    {
        if (Preview == null) { ImGui.TextDisabled("No free preview view (up to 15)."); return; }
        var preview = Preview;
        preview.SetSize((int)Math.Max(1, size.X), (int)Math.Max(1, size.Y));
        if (_frameRequested) { FrameAll(); _frameRequested = false; }
        preview.Grid = ShowGrid;
        foreach (var part in _parts)
            if (preview.World.IsAlive(part) && preview.World.IsActive(part) != ShowModel) preview.World.SetActive(part, ShowModel);
        if (preview.TextureId != 0xFFFFFFFFu) ImGui.Image((IntPtr)preview.TextureId, size);
        else ImGui.Dummy(size);
        var hovered = ImGui.IsItemHovered();
        var min = ImGui.GetItemRectMin();
        var io = ImGui.GetIO();
        var draw = ImGui.GetWindowDrawList();
        // v6.7 BP5 : 当たりのギズモ / 粒を引っ張る
        var camera = cameraOf(preview, min, size);
        var gizmoUsed = updateGizmo(camera, draw, hovered);
        var pulling = !gizmoUsed && updateParticleDrag(camera, hovered, min);
        if (hovered)
        {
            if (io.MouseWheel != 0) preview.Distance = Math.Clamp(preview.Distance * MathF.Pow(0.88f, io.MouseWheel), 0.05f, 1000);
            if (ImGui.IsMouseDown(ImGuiMouseButton.Right))
            {
                preview.Yaw += io.MouseDelta.X * 0.4f;
                preview.Pitch = Math.Clamp(preview.Pitch + io.MouseDelta.Y * 0.4f, -89, 89);
            }
            if (ImGui.IsMouseDown(ImGuiMouseButton.Middle))
            {
                var yaw = preview.Yaw * MathF.PI / 180;
                var right = new Vector3(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
                var scale = preview.Distance * 0.0025f;
                preview.Target += (-right * io.MouseDelta.X + Vector3.UnitY * io.MouseDelta.Y) * scale;
            }
            if (!gizmoUsed && !pulling && !io.KeyCtrl && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) pick(camera, io.MousePos - min, io.MousePos);
        }
        addLines(preview);
        if (!SelectedBone.IsNull && preview.World.IsAlive(SelectedBone) && preview.WorldToPixel(Hierarchy.GetWorldMatrix(preview.World, SelectedBone).Translation) is { } pixel)
            draw.AddText(min + pixel + new Vector2(8, -20), 0xFF40E0FFu, preview.World.Get<EntityInfo>(SelectedBone).Name);
        var state = Playing ? (Speed < 1 ? $"Playing {Speed:F2} x" : "Playing") : "Paused";
        draw.AddText(min + new Vector2(8, 6), 0xFFD0D0D0u, $"{state}  {Movement}{(WindStrength > 0 ? $"  wind {WindStrength:F1}" : "")}{(PhysicsEnabled ? "" : "  physics off")}");
        draw.AddText(min + new Vector2(8, size.Y - 22), 0xFFB0B0B0u, "RMB : orbit  MMB : pan  Wheel : zoom  F : frame  Space : play / pause  Click : select a bone / collider  Ctrl + drag : pull a particle  W E R : gizmo");
    }

    // クリック : 骨 (8 ピクセル以内) → 当たり (光線) の順に選ぶ
    private void pick(SceneCamera camera, Vector2 pixel, Vector2 mouse)
    {
        if (pickBone(pixel, 8)) return;
        var hit = PickCollider(camera.Position, camera.RayDirection(mouse));
        if (hit >= 0) { Selection = SelectionKind.Collider; SelectedIndex = hit; return; }
        pickBone(pixel, 12);
    }

    // クリックした所に一番近い骨 (radius ピクセル以内)
    private bool pickBone(Vector2 pixel, float radius)
    {
        var world = Preview!.World;
        var best = Entity.Null;
        var bestDistance = radius;
        foreach (var b in _bones)
        {
            if (!world.IsAlive(b) || Preview.WorldToPixel(Hierarchy.GetWorldMatrix(world, b).Translation) is not { } p) continue;
            var d = Vector2.Distance(p, pixel);
            if (d < bestDistance) { bestDistance = d; best = b; }
        }
        if (best.IsNull) return false;
        SelectedBone = best;
        if (ChainOfBones().TryGetValue(best, out var chain)) { Selection = SelectionKind.Chain; SelectedIndex = chain; }
        return true;
    }

    private void addLines(PreviewScene preview)
    {
        LineCount = 0;
        DrawnParticles = 0;
        DrawnLinks = 0;
        DrawnTouched = 0;
        var world = preview.World;
        if (!world.IsAlive(Root)) return;
        var chainOf = ShowBones ? ChainOfBones() : null;
        if (ShowBones)
        {
            foreach (var b in _bones)
            {
                if (!world.IsAlive(b)) continue;
                var parent = world.Get<Transform>(b).Parent;
                if (!_bones.Contains(parent)) continue;
                var color = b == SelectedBone ? SelectedBoneColor
                          : chainOf!.TryGetValue(b, out var c) ? DebugDraw.Color(GroupColor(groupIndexOf(Asset!.Chains[c].Group)).X, GroupColor(groupIndexOf(Asset.Chains[c].Group)).Y, GroupColor(groupIndexOf(Asset.Chains[c].Group)).Z)
                          : BoneColor;
                line(preview, Hierarchy.GetWorldMatrix(world, parent).Translation, Hierarchy.GetWorldMatrix(world, b).Translation, color);
            }
        }
        if (ShowParticles)
        {
            var particles = preview.GetBonePhysicsParticles(Root);
            addLinkLines(preview, particles);   // v6.7 BP5
            const float s = 0.012f;
            foreach (var (simulated, animated) in particles)
            {
                cross(preview, simulated, s, ParticleColor);
                if (_showAnimated) cross(preview, animated, s * 0.7f, AnimatedColor);
                DrawnParticles++;
            }
        }
        if (ShowColliders)
        {
            foreach (var c in preview.GetBonePhysicsColliders(Root))
            {
                var color = colliderColor(c);   // v6.7 BP5 : 選んだ = 黄 / 押し出した = 赤
                switch (c.Shape)
                {
                case BonePhysicsColliderShape.Sphere: wireCapsule(preview, c.A, c.A, c.Radius, color); break;
                case BonePhysicsColliderShape.Capsule: wireCapsule(preview, c.A, c.B, c.Radius, color); break;
                default: wirePlane(preview, c.A, c.B, color); break;
                }
            }
        }
        if (WindStrength > 0)
        {
            // 風の向きの矢印 (キャラの横)
            var dir = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, WindYaw * MathF.PI / 180));
            var from = world.Get<Transform>(Root).Position + new Vector3(0, 2.1f, 0) - dir * 0.4f;
            var to = from + dir * (0.3f + Math.Min(WindStrength, 20) * 0.03f);
            line(preview, from, to, WindColor);
            var side = Vector3.Cross(Vector3.UnitY, dir) * 0.06f;
            line(preview, to, to - dir * 0.1f + side, WindColor);
            line(preview, to, to - dir * 0.1f - side, WindColor);
        }
    }

    private void line(PreviewScene preview, Vector3 a, Vector3 b, uint color)
    {
        preview.Line(a, b, color, overlay: XRay);
        LineCount++;
    }

    private void cross(PreviewScene preview, Vector3 p, float s, uint color)
    {
        line(preview, p - new Vector3(s, 0, 0), p + new Vector3(s, 0, 0), color);
        line(preview, p - new Vector3(0, s, 0), p + new Vector3(0, s, 0), color);
        line(preview, p - new Vector3(0, 0, s), p + new Vector3(0, 0, s), color);
    }

    private void circle(PreviewScene preview, Vector3 c, Vector3 u, Vector3 v, float r, uint color, float from = 0, float to = MathF.Tau)
    {
        const int Segments = 20;
        var previous = c + (u * MathF.Cos(from) + v * MathF.Sin(from)) * r;
        var steps = Math.Max(2, (int)MathF.Ceiling(Segments * (to - from) / MathF.Tau));
        for (int i = 1; i <= steps; i++)
        {
            var angle = from + (to - from) * i / steps;
            var point = c + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * r;
            line(preview, previous, point, color);
            previous = point;
        }
    }

    private void wireCapsule(PreviewScene preview, Vector3 a, Vector3 b, float r, uint color)
    {
        var axis = b - a;
        var y = axis.LengthSquared() > 1e-10f ? Vector3.Normalize(axis) : Vector3.UnitY;
        var x = Vector3.Cross(y, MathF.Abs(y.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        x = Vector3.Normalize(x);
        var z = Vector3.Cross(x, y);
        circle(preview, a, x, z, r, color);
        circle(preview, b, x, z, r, color);
        line(preview, a + x * r, b + x * r, color);
        line(preview, a - x * r, b - x * r, color);
        line(preview, a + z * r, b + z * r, color);
        line(preview, a - z * r, b - z * r, color);
        circle(preview, b, x, y, r, color, 0, MathF.PI);
        circle(preview, b, z, y, r, color, 0, MathF.PI);
        circle(preview, a, x, y, r, color, MathF.PI, MathF.Tau);
        circle(preview, a, z, y, r, color, MathF.PI, MathF.Tau);
    }

    private void wirePlane(PreviewScene preview, Vector3 point, Vector3 normal, uint color)
    {
        var n = normal.LengthSquared() > 1e-10f ? Vector3.Normalize(normal) : Vector3.UnitY;
        var u = Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var v = Vector3.Cross(n, u);
        const float h = 0.4f;
        var c0 = point + (u + v) * h; var c1 = point + (u - v) * h; var c2 = point - (u + v) * h; var c3 = point - (u - v) * h;
        line(preview, c0, c1, color); line(preview, c1, c2, color); line(preview, c2, c3, color); line(preview, c3, c0, color);
        line(preview, point, point + n * 0.15f, color);
    }
}
