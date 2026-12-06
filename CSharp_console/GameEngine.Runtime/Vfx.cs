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

    /// <summary>動いている PlayAt の物の数 (プレビューは数えない)</summary>
    public static int PlayingCount => VisualEffectSystem.FreeCount;

    /// <summary>v5.2 : エディターのプレビュー。粒は PreviewScene の窓 (view。ShowVfx = true) だけに描き、床 (VfxFloorY) で当たる。
    /// シーンの再生 / 停止 / StopAll では止まらない。使い終わったら handle.RemovePreview()</summary>
    public static VfxHandle PlayPreview(VisualEffectAsset asset, int view, Vector3 position, int seed = 0) =>
        new(VisualEffectSystem.PlayPreview(asset, view, position, seed));

    /// <summary>v5.2 : 動いているエフェクトの一覧 (VFX Profiler)</summary>
    public static void GetEffects(List<VfxEffectInfo> list) => VisualEffectSystem.CollectEffects(list);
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

    // ---------- v5.2 : 確かめる / プレビュー (Vfx.PlayPreview) ----------
    /// <summary>最初から出し直す (出ている粒は残る)</summary>
    public void Restart() => VisualEffectSystem.PostFree(Id, VfxRequest.Restart);
    /// <summary>エフェクトの時間 (秒)</summary>
    public float Time => VisualEffectSystem.FreeTime(Id);
    /// <summary>出している (Stop / 出し終えた後は false)</summary>
    public bool IsPlaying => VisualEffectSystem.IsFreePlaying(Id);
    /// <summary>エミッターごとの生きている数 (GPU の値。2〜3 フレーム前)。写した数を返す</summary>
    public int GetEmitterAliveCounts(Span<int> counts) => VisualEffectSystem.FreeEmitterAlive(Id, counts);
    /// <summary>プレビューの速さ (0〜16) と一時停止 (粒も止まる)</summary>
    public void SetPreviewTime(float speed, bool paused) => VisualEffectSystem.SetPreviewTime(Id, speed, paused);
    /// <summary>一時停止中に 1/60 秒ずつ進める</summary>
    public void StepPreview(int frames = 1) => VisualEffectSystem.StepPreview(Id, frames);
    /// <summary>プレビューを消す (出た粒も消える)</summary>
    public void RemovePreview() => VisualEffectSystem.RemovePreview(Id);
}
