using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v5.1 VX1 : VFX をコードから出す (エンティティを作らずに 1 回出す : 爆発 / ヒット / 足元の砂煙)
//   var h = Vfx.PlayAt(asset, position);  … 出し終えて粒が消えたら自分で消える (ループするアセットは h.Stop() まで続く)
//   再生を終える (エディターの Stop) / シーンを消すと、PlayAt の物は止まる (出た粒は寿命まで残る)
//   Vfx.Stats : 全体の数 (Graphics.Vfx と同じ物)
// ==========================================================================
public static class Vfx
{
    /// <summary>位置 (と回転) に 1 回出す。setup でパラメーターの値を決められる (v.Set("Rate", new Vector4(50, 0, 0, 0)) など)</summary>
    public static VfxHandle PlayAt(VisualEffectAsset asset, Vector3 position, Quaternion? rotation = null, int seed = 0, Action<VfxParameterValues>? setup = null) =>
        new(VisualEffectSystem.PlayAt(asset, position, rotation ?? Quaternion.Identity, seed, setup));

    /// <summary>PlayAt の物を全部止める (出た粒は寿命まで残る)</summary>
    public static void StopAll() => VisualEffectSystem.StopAllFree();

    /// <summary>動いている PlayAt の物の数</summary>
    public static int PlayingCount => VisualEffectSystem.FreeCount;
}

/// <summary>Vfx.PlayAt で出した物 (消えた後に呼んでも何もしない)</summary>
public readonly record struct VfxHandle(int Id)
{
    public bool IsValid => Id != 0;
    /// <summary>出している、または出た粒がまだ残っている</summary>
    public bool IsAlive => VisualEffectSystem.IsFreeAlive(Id);
    /// <summary>生きている粒の数 (GPU の値。2〜3 フレーム前)</summary>
    public int  AliveCount => VisualEffectSystem.FreeAliveCount(Id);
    /// <summary>新しく出すのを止める (出た粒は寿命まで残る)</summary>
    public void Stop() => VisualEffectSystem.PostFree(Id, VfxRequest.Stop);
    public void SetFloat(string name, float value) => VisualEffectSystem.SetFreeParameter(Id, name, new Vector4(value, 0.0f, 0.0f, 0.0f));
    public void SetVector(string name, Vector3 value) => VisualEffectSystem.SetFreeParameter(Id, name, new Vector4(value, 0.0f));
    public void SetColor(string name, Vector4 value) => VisualEffectSystem.SetFreeParameter(Id, name, value);
    /// <summary>動かす (次の更新から。動いた間にも散らして出す)</summary>
    public void Move(Vector3 position, Quaternion? rotation = null) => VisualEffectSystem.MoveFree(Id, position, rotation ?? Quaternion.Identity);
}
