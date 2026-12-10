using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v6.6 BP4 : 揺れものの見本の骨 (モデルの無い合成のキャラ)
//   Bone Physics Editor で .skl.fbx を選んでいない時のプレビュー / テストに使う。メッシュは無く、骨を線で描く
//   Hips (高さ 1 m) - Spine - Chest - Neck - Head、脚 (LeftUpLeg / LeftLeg …)、腕 (LeftArm / LeftForeArm …)
//   Hair_A〜E_0〜3   : 頭の後ろから下へ 4 本 × 0.08 m (5 本)
//   Skirt_0〜7_0〜2  : 腰の周りの輪 (半径 0.16 m) から斜め下へ 3 本 × 0.12 m (8 本)
//   Ribbon_L / R_0〜3 : 頭の横から下へ 4 本 × 0.06 m (2 本)
// ==========================================================================
public static class BonePhysicsSamples
{
    /// <summary>見本の骨の名前の型と、その鎖のグループ (Hair_*_0 → Hair など)</summary>
    public static readonly (string Pattern, string Group)[] TestRigChains =
    {
        ("Hair_*_0", "Hair"), ("Skirt_*_0", "Skirt"), ("Ribbon_*_0", "Ribbon"),
    };

    /// <summary>root の子に見本の骨を作る。戻り値 = 作った骨 (親から順)</summary>
    public static List<Entity> BuildTestRig(World world, Entity root)
    {
        var created = new List<Entity>();
        Entity bone(string name, Entity parent, Vector3 local, Quaternion? rotation = null)
        {
            var e = world.CreateEntity(name);
            world.Add(e, new Transform { Position = local, Rotation = rotation ?? Quaternion.Identity, Scale = Vector3.One, Parent = parent });
            created.Add(e);
            return e;
        }
        void chain(string prefix, Entity parent, Vector3 start, Vector3 step, int count)
        {
            var p = bone($"{prefix}_0", parent, start);
            for (int k = 1; k < count; k++) p = bone($"{prefix}_{k}", p, step);
        }
        var hips = bone("Hips", root, new Vector3(0, 1.0f, 0));
        var spine = bone("Spine", hips, new Vector3(0, 0.12f, 0));
        var chest = bone("Chest", spine, new Vector3(0, 0.18f, 0));
        var neck = bone("Neck", chest, new Vector3(0, 0.2f, 0));
        var head = bone("Head", neck, new Vector3(0, 0.1f, 0));
        bone("HeadTop", head, new Vector3(0, 0.22f, 0));
        foreach (var (side, x) in new[] { ("Left", 0.1f), ("Right", -0.1f) })
        {
            var upLeg = bone($"{side}UpLeg", hips, new Vector3(x, -0.05f, 0));
            var leg = bone($"{side}Leg", upLeg, new Vector3(0, -0.45f, 0));
            var foot = bone($"{side}Foot", leg, new Vector3(0, -0.42f, 0));
            bone($"{side}Toe", foot, new Vector3(0, -0.05f, 0.12f));
            var arm = bone($"{side}Arm", chest, new Vector3(x * 1.8f, 0.15f, 0));
            var foreArm = bone($"{side}ForeArm", arm, new Vector3(0, -0.28f, 0));
            bone($"{side}Hand", foreArm, new Vector3(0, -0.25f, 0));
        }
        // 髪 : 頭の後ろの半円から下へ
        for (int i = 0; i < 5; i++)
        {
            var a = (i - 2) * 0.45f;
            var start = new Vector3(MathF.Sin(a) * 0.1f, 0.08f, -MathF.Cos(a) * 0.1f);
            chain($"Hair_{(char)('A' + i)}", head, start, new Vector3(0, -0.08f, -0.01f), 4);
        }
        // スカート : 腰の周りの輪から外へ広がって下へ
        for (int i = 0; i < 8; i++)
        {
            var a = i * MathF.Tau / 8;
            var outward = new Vector3(MathF.Sin(a), 0, MathF.Cos(a));
            chain($"Skirt_{i}", hips, outward * 0.16f + new Vector3(0, -0.02f, 0), outward * 0.035f + new Vector3(0, -0.115f, 0), 3);
        }
        // リボン : 頭の横から下へ
        chain("Ribbon_L", head, new Vector3(0.11f, 0.12f, -0.03f), new Vector3(0.005f, -0.06f, 0), 4);
        chain("Ribbon_R", head, new Vector3(-0.11f, 0.12f, -0.03f), new Vector3(-0.005f, -0.06f, 0), 4);
        return created;
    }

    /// <summary>見本の骨に合う アセット (髪 / スカート / リボンのグループと 15 本の鎖)</summary>
    public static BonePhysicsAsset TestRigAsset()
    {
        var asset = BonePhysicsAsset.FromJson(BonePhysicsAsset.DefaultJson());
        foreach (var (pattern, group) in TestRigChains) asset.Chains.Add(new BonePhysicsChain { Root = pattern, Group = group });
        return asset;
    }
}
