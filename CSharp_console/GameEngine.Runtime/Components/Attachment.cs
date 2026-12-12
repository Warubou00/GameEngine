using System.Numerics;

namespace GameEngine;

/// <summary>v7.4 : Attachment の今の状態 (AttachmentSystem が書く)</summary>
public enum AttachmentStatus
{
    NoTarget     = 0,   // Target が空 / 消えた
    BoneNotFound = 1,   // Target の子孫に Bone の名前の物が無い
    NoTransform  = 2,   // 付ける先 / 自分に Transform が無い
    Attached     = 3,   // 付いている
}

// ==========================================================================
// v7.4 : 付ける (Attachment。Unity の ParentConstraint / UE のソケットに当たる物)
//   この物の位置 / 回転を、毎フレーム 付ける先 (Target、または Target の子孫の Bone の名前の物) に合わせる。
//   キャラクターの手の骨に武器を持たせる / 頭の骨に帽子を乗せる / 揺れる髪の骨に飾りを付ける など
//
//   - 付ける先の空間でのずれ : PositionOffset (付ける先の行列で動かす = 付ける先の大きさも掛かる) と RotationOffset
//   - Bone : 空でなければ、Target の子孫から この名前のエンティティを探す (幅優先。近い方)。
//     骨のエンティティが作り直されても (モデルの入れ直し / シーンの読み直し) 探し直す。Target 自身の名前でもよい
//   - FollowPosition / FollowRotation : 合わせる物 (切った方は自分の Transform の値のまま)。大きさは自分の Transform.Scale のまま
//   - 動く時 : アニメーション → 剛体 → 揺れもの (Bone Physics) の後、LateUpdate の前 (編集中も。エディターでも手に付いて見える)
//   - 自分の Transform の Position / Rotation を書く (親があれば親から見た値に直す)。手で動かしても次のフレームで戻る。
//     置き直す時は Follow を切って動かし、インスペクターの "Set Offset From Current" でずれにする
//   - 付ける先の行列は、このフレームの最後の値 (LateUpdate で付ける先を動かした時は、1 フレーム遅れる)
//   以前は (v7.3 まで) 骨の子にするか、Behaviour で骨の行列を毎フレーム写すしか無かった
// ==========================================================================
[ComponentInfo(Category = "Animation")]
public struct Attachment : IComponent
{
    [Tooltip("Object to follow (a character root, a bone or any object)")] public GameObject Target;
    [Tooltip("If set, follow the descendant of Target with this name (a bone like Hand.R)")] public string Bone = "";
    [Tooltip("Position in the space of the followed object (its scale applies)")] public Vector3 PositionOffset;
    [Tooltip("Rotation relative to the followed object")] public Quaternion RotationOffset = Quaternion.Identity;
    [Tooltip("Follow the position")] public bool FollowPosition = true;
    [Tooltip("Follow the rotation")] public bool FollowRotation = true;

    // ---------- 今の状態 (AttachmentSystem が書く。保存しない) ----------
    internal Entity           _bound;         // 付けている物 (Bone を探した結果)
    internal Entity           _boundTarget;   // 探した時の Target
    internal string?          _boundBone;     // 探した時の Bone
    internal AttachmentStatus _status;

    public Attachment()
    {
    }

    /// <summary>target (の子孫の bone) に付ける</summary>
    public Attachment(GameObject target, string bone = "") : this()
    {
        Target = target;
        Bone   = bone ?? "";
    }

    /// <summary>今付いている物 (付いていなければ Entity.Null)</summary>
    public readonly Entity AttachedTo => _status == AttachmentStatus.Attached ? _bound : Entity.Null;
    public readonly AttachmentStatus Status => _status;

    /// <summary>
    /// 今のワールドの位置 / 回転が保たれるずれを計算して PositionOffset / RotationOffset に入れる (付ける先が分かっている時だけ。戻り値 = できたか)。
    /// 付ける先 / 自分の行列は最後に計算した物 (前のフレーム) を使う
    /// </summary>
    public bool SetOffsetFromCurrent(World world, Entity self)
    {
        var target = AttachmentSystem.Resolve(world, ref this, null);
        if (target.IsNull || !world.Has<Transform>(self)) return false;
        ref readonly var t = ref world.Get<Transform>(target);
        ref readonly var me = ref world.Get<Transform>(self);
        var meMatrix = me.HasMatrix ? me.LocalToWorld : me.LocalMatrix;
        if (!Matrix4x4.Invert(t.LocalToWorld, out var inverse)) return false;
        PositionOffset = Vector3.Transform(meMatrix.Translation, inverse);
        RotationOffset = Quaternion.Normalize(Quaternion.Concatenate(AttachmentSystem.RotationOf(meMatrix), Quaternion.Inverse(AttachmentSystem.RotationOf(t.LocalToWorld))));
        return true;
    }
}
