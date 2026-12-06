using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v5.1 VX1 : VFX を出す (Transform と一緒に付ける。UE の Niagara Component / Unity の Visual Effect)
//   Asset (.vfx.json) のエミッターを、この物の位置と回転から出す。粒は GPU にしか無い (VisualEffectSystem が出す数を送るだけ)
//   PlayOnStart : 付けて最初の更新で Play (Asset を差し替えた時も)
//   Seed        : 乱数の種 (0 = 再生のたびに変わる)。同じ種・同じ経過時間なら、同じ粒が同じ所に出る
//   TimeScale   : エフェクトの時間の速さ (0 で止まって見える。粒の動きは止まらない)
//   Play / Stop (新しく出さない。出た物は寿命まで残る) / Pause (出すのを止めて時間も止める) / Resume / Restart
//   SetFloat / SetVector / SetColor / SetBool : アセットのパラメーターの値をこの物だけ変える
//   AudioSource と同じく、フィールドに取っておいたコピー (VisualEffect v = GetComponent<VisualEffect>()) から呼んでも本物に届く
//   外す / エンティティを削除すると新しく出さなくなり、出た物は寿命まで残る
// ==========================================================================
[ComponentInfo(DisplayName = "Visual Effect", Category = "Effects")]
public struct VisualEffect : IComponent
{
    public VisualEffectAsset? Asset;
    public bool  PlayOnStart;
    /// <summary>乱数の種 (0 = 再生のたびに変わる)</summary>
    public int   Seed;
    [Range(0.0f, 4.0f)] public float TimeScale;

    // 持ち主 (付けた時 / VisualEffectSystem の更新で入る。保存しない)
    internal Entity Owner;

    public VisualEffect()
    {
        PlayOnStart = true;
        TimeScale   = 1.0f;
    }

    public VisualEffect(VisualEffectAsset? asset) : this() => Asset = asset;

    /// <summary>最初から出す (出ている粒は残る)</summary>
    public readonly void Play()    => VisualEffectSystem.Post(Owner, VfxRequest.Play);
    /// <summary>新しく出すのを止める (出た物は寿命まで残る)</summary>
    public readonly void Stop()    => VisualEffectSystem.Post(Owner, VfxRequest.Stop);
    /// <summary>出すのを止めて、エフェクトの時間も止める (Resume で続きから)</summary>
    public readonly void Pause()   => VisualEffectSystem.Post(Owner, VfxRequest.Pause);
    public readonly void Resume()  => VisualEffectSystem.Post(Owner, VfxRequest.Resume);
    /// <summary>Stop してから最初から Play (同じ種なら同じ出方)</summary>
    public readonly void Restart() => VisualEffectSystem.Post(Owner, VfxRequest.Restart);

    public readonly void SetFloat(string name, float value)     => VisualEffectSystem.SetParameter(Owner, name, new Vector4(value, 0.0f, 0.0f, 0.0f));
    public readonly void SetVector(string name, Vector3 value)  => VisualEffectSystem.SetParameter(Owner, name, new Vector4(value, 0.0f));
    public readonly void SetColor(string name, Vector4 value)   => VisualEffectSystem.SetParameter(Owner, name, value);
    public readonly void SetBool(string name, bool value)       => VisualEffectSystem.SetParameter(Owner, name, new Vector4(value ? 1.0f : 0.0f, 0.0f, 0.0f, 0.0f));
    /// <summary>SetFloat などで変えた値を全部アセットの既定値に戻す</summary>
    public readonly void ResetParameters() => VisualEffectSystem.ResetParameters(Owner);
    /// <summary>今の値 (SetFloat の値、無ければアセットの既定値。無い名前は 0)</summary>
    public readonly float GetFloat(string name) => VisualEffectSystem.GetParameter(Owner, name, Asset).X;

    /// <summary>新しく出している (Play した後、Stop / Pause するか出し終えるまで)</summary>
    public readonly bool IsPlaying => VisualEffectSystem.IsPlayingOf(Owner);
    /// <summary>出している、または出た粒がまだ残っている</summary>
    public readonly bool IsAlive => VisualEffectSystem.IsAliveOf(Owner);
    /// <summary>生きている粒の数 (GPU の値。2〜3 フレーム前)</summary>
    public readonly int AliveCount => VisualEffectSystem.AliveCountOf(Owner);
    /// <summary>エフェクトの時間 (秒。Play からの経過 × TimeScale)</summary>
    public readonly float Time => VisualEffectSystem.TimeOf(Owner);

    /// <summary>
    /// v5.7 VX7 : 最初から time 秒まで進めた様子にする (出ている粒は消し、同じ種で決まった刻み (1/30 秒) で GPU が計算し直す)。
    /// Seed が 0 の時は今の再生の種のまま (初めてなら新しい種)。20 秒を越える分は刻みを粗くする。カットシーンのスクラブにも使う
    /// </summary>
    public readonly void Seek(float time) => VisualEffectSystem.Seek(Owner, time);
}

internal enum VfxRequest : byte { None, Play, Stop, Pause, Resume, Restart, Seek }   // v5.7 VX7 : Seek
