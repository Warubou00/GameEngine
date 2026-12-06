using System.Numerics;

namespace GameEngine;

/// <summary>
/// v5.7 VX7 : VFX の粒のイベント (Behaviour&lt;T&gt;.OnVfxEvent に渡す)。
/// エミッターの Events に Notify を付けた物だけ、VisualEffect の持ち主 (付けた物) へ送られる (Vfx.PlayAt / プレビューの物は送らない)。
/// GPU から読み戻すので、起きてから 2〜3 フレーム後に届く。1 フレームに 1024 個まで (それより多い分は数えるだけ)
/// </summary>
public readonly struct VfxEvent
{
    public VfxEventKind Kind { get; }
    /// <summary>起きた所 (世界)</summary>
    public Vector3 Position { get; }
    /// <summary>粒の速さ (起きた時)</summary>
    public Vector3 Velocity { get; }
    /// <summary>VisualEffect を付けた物</summary>
    public Entity Effect { get; }
    public VisualEffectAsset? Asset { get; }
    /// <summary>イベントの起きたエミッターの名前</summary>
    public string Emitter { get; }

    internal VfxEvent(VfxEventKind kind, Vector3 position, Vector3 velocity, Entity effect, VisualEffectAsset? asset, string emitter)
    {
        Kind = kind; Position = position; Velocity = velocity; Effect = effect; Asset = asset; Emitter = emitter;
    }

    public override string ToString() => $"VfxEvent({Kind}, {Emitter}, {Position})";
}

/// <summary>v5.7 VX7 : VFX のイベントを受け取る物 (Behaviour&lt;T&gt;)</summary>
internal interface IVfxEventReceiver
{
    bool WantsVfxEvents { get; }
    void ReceiveVfx(World world, Entity entity, in VfxEvent e);
    void AfterVfxEvents(World world);
}
