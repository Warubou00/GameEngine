using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v3.3 CS3 : カットシーン (窓を開く / Inspector の CutscenePlayer のボタン / .cutscene.json をシーンへ落とすと CutscenePlayer の物)
// ==========================================================================
internal sealed partial class EditorApp
{
    /// <summary>カットシーンの窓で開く。読めなければ false</summary>
    public bool OpenCutscene(string path) => _cutsceneEditor.Open(path);

    /// <summary>カットシーンの窓</summary>
    public CutsceneEditor CutsceneEditor => _cutsceneEditor;

    /// <summary>CutscenePlayer の物を作る (.cutscene.json を Hierarchy / シーンビューへ落とした時)。元に戻せる</summary>
    public Entity CreateCutscenePlayer(AssetEntry asset, Entity parent)
    {
        Cutscene cutscene;
        try { cutscene = Engine.Assets.LoadCutscene(asset.Path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.WriteLine($"[Cutscene] {ex.Message}");
            return Entity.Null;
        }
        var entity = World.CreateEntity(System.IO.Path.GetFileNameWithoutExtension(System.IO.Path.GetFileNameWithoutExtension(asset.Path)));
        World.Add(entity, new Transform(Vector3.Zero) { Parent = parent.IsNull || !World.IsAlive(parent) ? Entity.Null : parent });
        World.Add(entity, new CutscenePlayer(cutscene));
        Selected = entity;
        _undo.Record(new EntitiesEdit($"Create {World.Get<EntityInfo>(entity).Name}", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }

    // Inspector の CutscenePlayer の下 : 窓で開く / 作る
    private void drawCutscenePlayerInfo(Entity entity)
    {
        var player = World.Get<CutscenePlayer>(entity);
        if (player.Cutscene is { } cutscene && !string.IsNullOrEmpty(cutscene.Path))
        {
            ImGui.TextDisabled($"{cutscene.Duration:F2} s, {cutscene.Bindings.Count} bindings, {cutscene.Bindings.Sum(b => b.Tracks.Count) + cutscene.Tracks.Count} tracks");
            if (ImGui.Button("Open Cutscene Editor")) OpenCutscene(cutscene.Path);
            // 役の名前の一覧 (Bindings で差し替える時に使う名前)
            var runtime = cutscene.Bindings.Where(b => b.Kind == CutsceneBindingKind.Runtime).Select(b => b.Name).ToList();
            if (runtime.Count > 0)
            {
                var missing = runtime.Where(n => player.Bindings?.Any(o => o.Name == n && o.Target.IsValid) != true).ToList();
                if (missing.Count > 0) ImGui.TextColored(new Vector4(1f, 0.8f, 0.3f, 1f), $"Runtime bindings not set here : {string.Join(", ", missing)}");
            }
        }
        else if (ImGui.Button("Create a cutscene"))
        {
            var folder = _database.Find("Assets/Cutscenes") != null ? "Assets/Cutscenes" : "Assets";
            if (_project.CreateCutsceneIn(folder, NameOf(World, entity)) is { } path)
            {
                var created = Engine.Assets.LoadCutscene(path);
                ref var p = ref World.Get<CutscenePlayer>(entity);
                p.Cutscene = created;
                OpenCutscene(path);
            }
        }
    }
}
