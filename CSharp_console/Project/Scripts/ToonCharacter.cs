using System.Numerics;
using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// 見本 : トゥーンのキャラクター (TS5。SampleProject の見本のスクリプト。エンジンには入っていない)
//   キャラクターの根 (Animator の物) に付ける。再生中だけ動く :
//   - 子 (孫も) の MeshRenderer のマテリアルのうち、Toon の .hlsl (ToonCommon の HeadPosition を持つ物) を
//     実行時の写し (Material.CreateInstance。ファイルに書かない) に替える → 同じマテリアルの 2 体が別の頭の向きを持てる
//   - 毎フレーム、頭の骨 (HeadBone の名前の子) の行列から 頭の中心 / 右 / 上 / 顔の前 を写しに入れる
//     (天使の輪 / 目のハイライト / TS6 の顔の影が使う)。骨の向きはスケルトンの置いた姿勢 (bind) で直すので、骨の軸の向きに依らない
//   - LightOverride : キャラだけ別の向きの光 (FixedDirection = ワールドの向き / FollowCamera = カメラから見た向き)
//   - キャラ単位の値 : ShadowColorTint / RimTint / OutlineWidthScale / OutlineColorTint (元のマテリアルの値に掛ける)
//   - 元のマテリアルの値が変わったら (エディターで再生中に変えた時)、写しへ流し直す (Material.Version)
//   - コンポーネントを外す / 物を消す / 無効にすると、元のマテリアル (ファイルの物) に戻して写しを Dispose する。
//     再生を止めた時の写しは、次の再生の始め (System を作り直す時) に捨てる
// ==========================================================================
public enum ToonLightOverride { None, FixedDirection, FollowCamera }

public struct ToonCharacter : IComponent
{
    [Tooltip("Name of the head bone (a child entity with this name). Empty or not found : the character's root is used")]
    public string HeadBone = "Head";
    [Tooltip("Head center from the head bone (m, in the model's own axes)")]
    public Vector3 HeadCenterOffset = new(0, 0.08f, 0);
    [Tooltip("Which way the face looks, in the model's own axes (the Girl : -Z)")]
    public Vector3 FaceForward = new(0, 0, -1);

    [Header("Light")]
    [Tooltip("None : the scene's sun / FixedDirection : Light Direction in the world / FollowCamera : Light Direction in the camera's axes")]
    public ToonLightOverride LightOverride = ToonLightOverride.None;
    [Tooltip("The direction the light travels")]
    public Vector3 LightDirection = new(0.4f, -0.6f, 0.7f);
    [Tooltip("Light color (linear). Used with Light Override")]
    public Vector3 LightColor = Vector3.One;

    [Header("Per character")]
    [Tooltip("Multiplies the shadow colors (1, 1, 1 = as the material)")]
    public Vector3 ShadowColorTint = Vector3.One;
    public Vector3 RimTint = Vector3.One;
    public float OutlineWidthScale = 1;
    public Vector3 OutlineColorTint = Vector3.One;

    // 確認用 (Inspector / テスト)
    [Tooltip("Toon materials replaced by per-character copies")]
    public int Materials;
    [HideInInspector] public Vector3 HeadPosition;
    [HideInInspector] public Vector3 HeadUp;

    public ToonCharacter()
    {
    }
}

[GameSystem]
public sealed class ToonCharacterSystem : ISystem, ILateSystem
{
    private sealed class Slot
    {
        public Entity Renderer;
        public int Index;
        public Material Source = null!;
        public Material Instance = null!;
        public int SourceVersion;
        public Vector4 ShadowColor, Shadow2Color, RimColor, OutlineColor;
        public float OutlineWidth;
    }

    private sealed class State
    {
        public Entity Head;
        public Quaternion BindInverse = Quaternion.Identity;   // 頭の骨の置いた姿勢の回転の逆 (骨の軸 → モデルの軸)
        public readonly List<Slot> Slots = new();
        public bool Seen;
    }

    // 再生をまたいで覚える (再生を止めるとシーンが作り直され、写しが残る。次の System を作る時に捨てる)
    private static readonly Dictionary<Entity, State> s_states = new();
    private readonly World _world;

    public ToonCharacterSystem(Engine engine)
    {
        _world = engine.World;
        foreach (var (root, state) in s_states.ToList()) release(root, state);
        s_states.Clear();
    }

    public void Update(World world) { }

    public void LateUpdate(World world)
    {
        if (s_states.Count == 0 && world.FindObjectOfType<ToonCharacter>() == Entity.Null) return;
        foreach (var state in s_states.Values) state.Seen = false;
        Quaternion? cameraRotation = null;
        world.ForEach((Entity e, ref ToonCharacter c) =>
        {
            if (!world.IsActive(e)) return;
            if (!s_states.TryGetValue(e, out var state) || !valid(world, state))
            {
                if (state != null) release(e, state);
                state = create(world, e, c);
                s_states[e] = state;
            }
            state.Seen = true;
            c.Materials = state.Slots.Count;
            if (state.Slots.Count == 0) return;

            // 頭の空間
            var headMatrix = world.IsAlive(state.Head) && world.Has<Transform>(state.Head) ? world.Get<Transform>(state.Head).Matrix : world.Get<Transform>(e).Matrix;
            Matrix4x4.Decompose(headMatrix, out var scale, out var headRotation, out var headPosition);
            var frame = Quaternion.Normalize(Quaternion.Concatenate(state.BindInverse, headRotation));
            var up = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, frame));
            var forward = Vector3.Normalize(Vector3.Transform(c.FaceForward.LengthSquared() > 0 ? Vector3.Normalize(c.FaceForward) : -Vector3.UnitZ, frame));
            var right = Vector3.Normalize(Vector3.Cross(up, forward));
            var center = headPosition + Vector3.Transform(c.HeadCenterOffset * scale.X, frame);
            c.HeadPosition = center;
            c.HeadUp = up;

            // キャラだけの光
            var lightDirection = new Vector4(0, -1, 0, 0);
            if (c.LightOverride != ToonLightOverride.None && c.LightDirection.LengthSquared() > 0)
            {
                var d = Vector3.Normalize(c.LightDirection);
                if (c.LightOverride == ToonLightOverride.FollowCamera) d = Vector3.Transform(d, cameraRotation ??= mainCameraRotation(world));
                lightDirection = new Vector4(d, 1);
            }
            var lightColor = new Vector4(c.LightColor, c.LightOverride != ToonLightOverride.None ? 1 : 0);

            foreach (var slot in state.Slots)
            {
                var inst = slot.Instance;
                if (slot.SourceVersion != slot.Source.Version)
                {
                    inst.CopyFrom(slot.Source);
                    remember(slot);
                }
                var values = inst.ShaderValues;
                values["HeadPosition"] = new Vector4(center, 1);
                values["HeadRight"] = new Vector4(right, 0);
                values["HeadUp"] = new Vector4(up, 0);
                values["HeadForward"] = new Vector4(forward, 0);
                values["ToonLightDirection"] = lightDirection;
                values["ToonLightColor"] = lightColor;
                values["ShadowColor"] = tint(slot.ShadowColor, c.ShadowColorTint);
                values["Shadow2Color"] = tint(slot.Shadow2Color, c.ShadowColorTint);
                values["RimColor"] = tint(slot.RimColor, c.RimTint);
                values["OutlineColor"] = tint(slot.OutlineColor, c.OutlineColorTint);
                values["OutlineWidth"] = slot.OutlineWidth * MathF.Max(0, c.OutlineWidthScale);
                inst.Apply();
            }
        });
        // 外した / 消した / 無効にした物は元に戻す
        foreach (var (root, state) in s_states.Where(kv => !kv.Value.Seen).ToList())
        {
            release(root, state);
            s_states.Remove(root);
        }
    }

    private static Vector4 tint(Vector4 color, Vector3 t) => new(color.X * t.X, color.Y * t.Y, color.Z * t.Z, color.W);

    // 元の値 (キャラ単位の値を掛ける前)。マテリアルに無ければシェーダーの既定
    private static void remember(Slot slot)
    {
        var source = slot.Source;
        Vector4 vector(string name)
        {
            if (source.ShaderValues.TryGetValue(name, out var v) && v is Vector4 v4) return v4;
            return source.ShaderAsset?.Parameters.FirstOrDefault(p => p.Name == name)?.DefaultValue ?? Vector4.One;
        }
        float number(string name)
        {
            if (source.ShaderValues.TryGetValue(name, out var v) && v is float f) return f;
            return source.ShaderAsset?.Parameters.FirstOrDefault(p => p.Name == name)?.DefaultValue.X ?? 0;
        }
        slot.ShadowColor = vector("ShadowColor");
        slot.Shadow2Color = vector("Shadow2Color");
        slot.RimColor = vector("RimColor");
        slot.OutlineColor = vector("OutlineColor");
        slot.OutlineWidth = number("OutlineWidth");
        slot.SourceVersion = source.Version;
    }

    private static bool isToon(Material? m) => m?.ShaderAsset?.Parameters.Any(p => p.Name == "HeadPosition") == true;

    // 今も写しが付いたままか (他のコードがマテリアルを付け替えたら作り直す)
    private static bool valid(World world, State state)
    {
        foreach (var slot in state.Slots)
        {
            if (!world.IsAlive(slot.Renderer) || !world.Has<MeshRenderer>(slot.Renderer)) return false;
            var materials = world.Get<MeshRenderer>(slot.Renderer).Materials;
            if (slot.Index >= materials.Length || materials[slot.Index] != slot.Instance) return false;
        }
        return true;
    }

    private static State create(World world, Entity root, in ToonCharacter c)
    {
        var state = new State();
        var headBone = c.HeadBone;
        var all = new List<Entity>();
        void walk(Entity e)
        {
            all.Add(e);
            foreach (var child in Hierarchy.GetChildren(world, e)) walk(child);
        }
        walk(root);
        state.Head = string.IsNullOrEmpty(headBone) ? Entity.Null : all.FirstOrDefault(e => world.GetName(e) == headBone);
        if (world.Has<Animator>(root) && world.Get<Animator>(root).Skeleton is { } skeleton && skeleton.IndexOf(headBone ?? "") is var index and >= 0 &&
            Matrix4x4.Decompose(skeleton.Bones[index].BindGlobal, out _, out var bind, out _))
            state.BindInverse = Quaternion.Inverse(Quaternion.Normalize(bind));
        foreach (var e in all.Where(e => world.Has<MeshRenderer>(e)))
        {
            ref var renderer = ref world.Get<MeshRenderer>(e);
            Material?[]? replaced = null;
            for (int i = 0; i < renderer.Materials.Length; i++)
            {
                var m = renderer.Materials[i];
                if (m == null || m.IsInstance || !isToon(m)) continue;
                var slot = new Slot { Renderer = e, Index = i, Source = m, Instance = m.CreateInstance() };
                remember(slot);
                replaced ??= (Material?[])renderer.Materials.Clone();
                replaced[i] = slot.Instance;
                state.Slots.Add(slot);
            }
            if (replaced != null) renderer.Materials = replaced;
        }
        return state;
    }

    private void release(Entity root, State state)
    {
        foreach (var slot in state.Slots)
        {
            if (_world.IsAlive(slot.Renderer) && _world.Has<MeshRenderer>(slot.Renderer))
            {
                ref var renderer = ref _world.Get<MeshRenderer>(slot.Renderer);
                if (slot.Index < renderer.Materials.Length && renderer.Materials[slot.Index] == slot.Instance)
                {
                    var restored = (Material?[])renderer.Materials.Clone();
                    restored[slot.Index] = slot.Source;
                    renderer.Materials = restored;
                }
            }
            slot.Instance.Dispose();
        }
        state.Slots.Clear();
    }

    private static Quaternion mainCameraRotation(World world)
    {
        var camera = world.FindObjectOfType<Camera>();
        return camera != Entity.Null ? world.Get<Transform>(camera).WorldRotation : Quaternion.Identity;
    }
}
