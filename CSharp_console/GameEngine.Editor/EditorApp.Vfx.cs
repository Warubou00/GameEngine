using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v5.1 VX1 : VFX の物を作る (.vfx.json を Hierarchy / シーンビューへ落とした時 / GameObject > Effects > Visual Effect)
// ==========================================================================
internal sealed partial class EditorApp
{
    /// <summary>VFX のアセットを出す VisualEffect の物を作る。元に戻せる</summary>
    public Entity CreateVisualEffectObject(AssetEntry? asset, Vector3 position, Entity parent)
    {
        VisualEffectAsset? vfx = null;
        if (asset != null)
        {
            vfx = Engine.Assets.TryLoadVisualEffect(asset.Path);
            if (vfx == null) return Entity.Null;
        }
        var name = asset != null ? System.IO.Path.GetFileName(asset.Path) : "Visual Effect";
        if (name.EndsWith(VisualEffectAsset.Extension, StringComparison.OrdinalIgnoreCase)) name = name[..^VisualEffectAsset.Extension.Length];
        var entity = World.CreateEntity(string.IsNullOrEmpty(name) ? "Visual Effect" : name);
        World.Add(entity, new Transform(position) { Parent = parent.IsNull || !World.IsAlive(parent) ? Entity.Null : parent });
        World.Add(entity, new VisualEffect(vfx));
        Selected = entity;
        _undo.Record(new EntitiesEdit($"Create {World.Get<EntityInfo>(entity).Name}", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }
}
