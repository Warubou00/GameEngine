using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v7.10 L2D3 : Live2D Model の Inspector (コンポーネントの欄の下)
//   状態 (読めたか / Live2D.dll / キャンバス / 数)、プレビュー (描いたテクスチャ)、
//   モーション (グループごとのボタン)、表情 (ボタンで Expression の欄を変える。元に戻せる)、
//   パラメーター (スライダー。確認用でシーンに保存しない)、HitArea (名前と、シーンビューで最後にクリックした所)
// ==========================================================================
internal sealed partial class Inspector
{
    private const float Live2DPreviewSize = 200.0f;

    /// <summary>シーンビューで最後にクリックした Live2D の板 (SceneTools が入れる。Inspector に出す)</summary>
    internal static Live2DHit? LastLive2DHit { get; set; }

    // パラメーターのプレビュー (エンティティの番号 → 上書きした番号と値)。シーンに保存しない
    private readonly Dictionary<int, Dictionary<int, float>> _live2DPreviewParameters = new();

    private void drawLive2DModelInfo(Entity entity)
    {
        var m = World.Get<Live2DModel>(entity);
        if (!Live2DInstance.IsAvailable)
        {
            drawLive2DLibraryHelp();
            return;
        }
        if (string.IsNullOrEmpty(m.Model))
        {
            ImGui.TextDisabled("Put a .model3.json in Model (drag it from Project).");
            return;
        }
        var instance = m.Instance;
        if (instance == null || !instance.IsValid)
        {
            if (m.LoadError != null) ImGui.TextColored(new Vector4(1.0f, 0.5f, 0.4f, 1.0f), $"Could not load : {m.LoadError}");
            else ImGui.TextDisabled("Loading...");
            return;
        }

        ImGui.TextDisabled($"Canvas {instance.CanvasSize.X:0.##} x {instance.CanvasSize.Y:0.##}  |  parameters {instance.ParameterCount}  |  parts {instance.PartCount}  |  texture {m.TextureWidth} x {m.TextureHeight}");

        // プレビュー (描いたテクスチャ。乗算済みアルファの印を付けて UI のシェーダーで戻す)
        if (ImGui.TreeNodeEx("Preview", ImGuiTreeNodeFlags.DefaultOpen))
        {
            instance.RequestDraw();   // TextureOnly の物も、Inspector で見ている間は描く
            if (instance.TextureIndex != NativeMethodsInvalid)
            {
                var aspect = (float)Math.Max(1, m.TextureWidth) / Math.Max(1, m.TextureHeight);
                var size = aspect >= 1.0f ? new Vector2(Live2DPreviewSize, Live2DPreviewSize / aspect) : new Vector2(Live2DPreviewSize * aspect, Live2DPreviewSize);
                var start = ImGui.GetCursorScreenPos();
                ImGui.GetWindowDrawList().AddRectFilled(start, start + size, 0xFF303030u);
                ImGui.Image((IntPtr)(instance.TextureIndex | UITextures.PremultipliedFlag), size);
            }
            ImGui.TreePop();
        }

        // モーション
        var groups = instance.MotionGroups;
        if (groups.Count > 0 && ImGui.TreeNodeEx($"Motions ({groups.Count} groups)", ImGuiTreeNodeFlags.DefaultOpen))
        {
            foreach (var group in groups)
            {
                ImGui.PushID(group);
                ImGui.TextUnformatted(group);
                var count = instance.GetMotionCount(group);
                for (int i = 0; i < count; i++)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton($"▶ {i}")) instance.StartMotion(group, i, Live2DMotionPriority.Force);
                }
                ImGui.PopID();
            }
            if (ImGui.SmallButton("Stop All")) instance.StopAllMotions();
            ImGui.SameLine();
            ImGui.TextDisabled(instance.IsMotionFinished ? "(no motion playing)" : "(playing)");
            ImGui.TreePop();
        }

        // 表情 (Expression の欄を変える = シーンに保存する。元に戻せる)
        var expressions = instance.Expressions;
        if (expressions.Count > 0 && ImGui.TreeNodeEx($"Expressions ({expressions.Count})", ImGuiTreeNodeFlags.DefaultOpen))
        {
            for (int i = 0; i < expressions.Count; i++)
            {
                if (i > 0 && i % 6 != 0) ImGui.SameLine();
                var selected = expressions[i] == m.Expression;
                if (selected) ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.25f, 0.5f, 0.85f, 1.0f));
                if (ImGui.SmallButton(expressions[i])) setLive2DExpression(entity, selected ? "" : expressions[i]);
                if (selected) ImGui.PopStyleColor();
            }
            if (!string.IsNullOrEmpty(m.Expression) && ImGui.SmallButton("None")) setLive2DExpression(entity, "");
            ImGui.TreePop();
        }

        // パラメーター (確認用。保存しない)
        if (ImGui.TreeNode($"Parameters ({instance.ParameterCount}, preview, not saved)"))
        {
            var preview = live2DPreviewOf(entity);
            if (ImGui.SmallButton("Reset All")) { instance.ClearParameter(); preview.Clear(); }
            for (int i = 0; i < instance.ParameterCount; i++)
            {
                var p = instance.GetParameter(i);
                ImGui.PushID(i);
                var overridden = preview.TryGetValue(i, out var value);
                if (!overridden) value = p.Value;
                if (overridden) ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1.0f, 0.85f, 0.4f, 1.0f));
                if (ImGui.SliderFloat(p.Name, ref value, p.Minimum, p.Maximum))
                {
                    preview[i] = value;
                    instance.SetParameter(i, value);
                }
                if (overridden) ImGui.PopStyleColor();
                if (overridden)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("x")) { instance.ClearParameter(i); preview.Remove(i); }
                }
                ImGui.PopID();
            }
            ImGui.TreePop();
        }

        // 当たり
        var areas = instance.HitAreas;
        if (areas.Count > 0)
        {
            ImGui.TextDisabled($"Hit areas : {string.Join(", ", areas)}");
            if (LastLive2DHit is { } hit && hit.Entity == entity)
                ImGui.TextDisabled($"Last click in the scene view : {hit.HitArea ?? "(none)"} at uv ({hit.Uv.X:0.00}, {hit.Uv.Y:0.00})");
        }
    }

    private const uint NativeMethodsInvalid = 0xFFFFFFFFu;

    // v8.0 L2D4 : Live2D.dll が無い / 古い時 : 理由、探した場所、置く場所を開く / 探し直す / マニュアル
    private void drawLive2DLibraryHelp()
    {
        ImGui.TextColored(new Vector4(1.0f, 0.75f, 0.3f, 1.0f), "Live2D models are not shown");
        ImGui.TextWrapped(Live2DInstance.UnavailableReason ?? "Live2D.dll is not loaded");
        ImGui.TextDisabled("Live2D.dll is not in the engine package (Live2D license). Build it from the Cubism SDK for Native and put it in one of :");
        foreach (var path in Live2DInstance.LibrarySearchPaths()) ImGui.BulletText(path);
        var projectFolder = Path.Combine(_engine.Assets.Database?.ProjectRoot ?? "", "Plugins", "Live2D");
        if (ImGui.Button("Open Project Plugins Folder"))
        {
            Directory.CreateDirectory(projectFolder);
            System.Diagnostics.Process.Start("explorer.exe", $"\"{projectFolder}\"");
        }
        ImGui.SameLine();
        if (ImGui.Button("Look Again") && Live2DInstance.RetryLoad()) Console.WriteLine($"[Live2D] loaded {Live2DInstance.LibraryPath}");
        ImGui.SameLine();
        if (ImGui.Button("How To")) OpenManual?.Invoke(typeof(Live2DModel));
    }

    private Dictionary<int, float> live2DPreviewOf(Entity entity)
    {
        if (!_live2DPreviewParameters.TryGetValue(entity.Id, out var map)) _live2DPreviewParameters[entity.Id] = map = new();
        return map;
    }

    /// <summary>確認用 : パラメーターのプレビューの数 (テスト)</summary>
    internal int Live2DPreviewParameterCount(Entity entity) => _live2DPreviewParameters.TryGetValue(entity.Id, out var map) ? map.Count : 0;

    /// <summary>表情を変える (Expression の欄。元に戻せる)</summary>
    internal void setLive2DExpression(Entity entity, string name)
    {
        var before = SceneSerializer.SaveComponent(World, entity, typeof(Live2DModel));
        var m = World.Get<Live2DModel>(entity);
        m.Expression = name;
        write(entity, typeof(Live2DModel), m, before);
    }
}
