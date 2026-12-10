namespace GameEngine;

// ==========================================================================
// v6.3 BP1 : 揺れもの (髪 / スカート / リボンの骨の鎖を XPBD で動かす)。キャラの一番上 (Animator の物) に付ける
//   Assets の全部のアセットの鎖を、この物の子孫の骨 (名前で探す) で解く (髪と服を別のアセットにして着せ替えられる)
//   毎フレーム : アニメーション → 行列 → 剛体の物理 → ★ここ (骨のローカルの回転を書く) → LateUpdate → … → スキン
//   動かすのは骨の回転だけ (骨の長さ / 位置はアニメーションのまま)。メッシュ / スキン / シェーダーは今のまま
//   編集中は解かない (SimulateInEditMode で解ける)。止めるとアニメーションの姿勢に戻る
//   スクリプトから : ref var bp = ref world.Get<BonePhysics>(entity); bp.Reset();   (構造体なので ref で取ること)
//   v6.4 BP2 : ExtraColliders (シーンの物の 球 / カプセルの Collider も当たりにする)、Teleport() (形を保って移す)。
//              再生を始めた / 止めた時、物が有効に戻った時 (サブシーンの切り替え) は Reset する (ResetOnEnable)
//   v6.5 BP3 : 風 (VFX Force Field の AffectsBonePhysics)、距離の LOD (アセットの LodDistance)、画面の外で止める (CullOffScreen)、
//              カットシーンの Seek / 確認のスクラブで Reset
//   v6.7 BP5 : ShowDebug (エディターのシーンビューに粒 / 鎖 / 横の拘束 / 当たりを描く)
// ==========================================================================
[ComponentInfo(DisplayName = "Bone Physics", Category = "Animation")]
public struct BonePhysics : IComponent
{
    public BonePhysicsAsset?[] Assets;
    [Tooltip("false にすると解かない (アニメーションの姿勢に戻る)")]
    public bool Enabled = true;
    [Range(0, 1), Tooltip("結果とアニメーションを混ぜる (0 = アニメーションのまま)")]
    public float Weight = 1;
    [Tooltip("有効に戻った時に、アニメーションの姿勢から解き直す")]
    public bool ResetOnEnable = true;
    [Tooltip("編集中 (再生していない間) も解く")]
    public bool SimulateInEditMode;
    [Tooltip("v6.4 : シーンの物の Collider (球 / カプセル) も当たりにする (手に持った物、椅子 …)")]
    public Entity[] ExtraColliders;
    [Range(0, 5), Tooltip("v6.5 : 風 (VFX Force Field) の倍率 (0 = 受けない)")]
    public float WindScale = 1;
    [Tooltip("v6.7 : エディターのシーンビューに 粒 / 鎖 / 横の拘束 / 当たり (押し出した当たりは赤) を描く (選んでいる間はいつも描く)")]
    public bool ShowDebug;

    // BonePhysicsSystem が書く物 (保存しない)
    internal bool   ResetRequested;
    internal bool   TeleportRequested;
    internal int    BoundChains;
    internal int    BoundParticles;
    internal int    BoundBones;
    internal string? BindWarning;

    public BonePhysics()
    {
        Assets = Array.Empty<BonePhysicsAsset?>();
        ExtraColliders = Array.Empty<Entity>();
    }

    public BonePhysics(params BonePhysicsAsset[] assets) : this()
    {
        Assets = assets.Cast<BonePhysicsAsset?>().ToArray();
    }

    /// <summary>次のフレームで、アニメーションの姿勢から解き直す (PrerollTime だけ先に解いて落ち着かせる)。ワープ / シーンの切り替えの後に</summary>
    public void Reset() => ResetRequested = true;

    /// <summary>v6.4 BP2 : 次のフレームで、基準の骨 (アセットの ReferenceBone。無ければこの物) が動いた分だけ揺れを一緒に移す (形と速さを保つ)。
    /// 距離 / 角度がアセットの TeleportDistance / TeleportAngle を超えた時は自動でする</summary>
    public void Teleport() => TeleportRequested = true;
    /// <summary>v6.5 BP3 : Reset を頼んだまま、まだ解いていない (次に解く時に Reset する)</summary>
    public readonly bool ResetPending => ResetRequested;

    /// <summary>見つけた鎖 / 粒 / 回す骨の数 (BonePhysicsSystem が結んだ後)</summary>
    public readonly int ChainCount => BoundChains;
    public readonly int ParticleCount => BoundParticles;
    public readonly int BoneCount => BoundBones;
    /// <summary>結ぶ時の注意 (見つからない骨 / 2 つの鎖が同じ骨 …。無ければ null)</summary>
    public readonly string? Warning => BindWarning;
}
