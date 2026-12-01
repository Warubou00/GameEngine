namespace GameEngine;

/// <summary>カットシーンの終わりの動き (Asset = カットシーンの Wrap のまま)</summary>
public enum CutsceneWrapOverride : byte { Asset, Once, Loop }

/// <summary>役の差し替え (役の名前 → シーンの物)</summary>
public struct CutsceneBindingOverride
{
    public string Name;
    public GameObject Target;

    public CutsceneBindingOverride(string name, GameObject target) { Name = name; Target = target; }
}

/// <summary>
/// カットシーンのイベント (Behaviour&lt;T&gt;.OnCutsceneEvent に渡す)。
/// 役のトラックのイベントは役の物へ、全体のトラックのイベントは CutscenePlayer の物へ送られる
/// </summary>
public readonly struct CutsceneEvent
{
    public string Name { get; }
    public string Argument { get; }
    public Cutscene Cutscene { get; }
    /// <summary>再生している CutscenePlayer の物</summary>
    public Entity Player { get; }
    /// <summary>イベントのフレーム</summary>
    public int Frame { get; }
    public float Time => Cutscene.TimeOf(Frame);

    internal CutsceneEvent(string name, string argument, Cutscene cutscene, Entity player, int frame)
    {
        Name = name; Argument = argument; Cutscene = cutscene; Player = player; Frame = frame;
    }

    public override string ToString() => $"CutsceneEvent({Name}, {Argument}, frame {Frame})";
}

// ==========================================================================
// カットシーンを再生する (v3.1 CS1。Unity の PlayableDirector / UE の Level Sequence Actor)
//   再生 (ゲームの再生中) に、ゲームの Update の後・アニメーション / Transform の前で評価する (書いた値はこのフレームの描画に間に合う)
//   PlayOnStart : 再生を始めた時 (/ 再生中に物ができた時) に最初から再生する
//   Bindings : 役の名前 → シーンの物。カットシーンの役 (Scene の物も) をこの物に差し替える。Runtime の役はここか Bind で渡す
//   RestoreOnStop : 止めた時 / 最後まで行った時に、動かした値 (Transform / Property / 有効 / Animator) を再生の前に戻す
//   Play / Stop などはコンポーネントのコピーから呼んでも効く (Owner に宛てて積み、CutsceneSystem が本物に書く。AudioSource と同じ)
// ==========================================================================
[ComponentInfo(DisplayName = "Cutscene Player", Category = "Animation")]
public struct CutscenePlayer : IComponent
{
    public Cutscene? Cutscene;
    [Tooltip("Play from the start when the game starts (or when this object is created while playing)")]
    public bool PlayOnStart;
    [Range(0, 4), Tooltip("Playback speed (1 = normal)")]
    public float Speed;
    [Tooltip("What happens at the end (Asset = the cutscene's own setting)")]
    public CutsceneWrapOverride Wrap;
    [Tooltip("Put the changed values back when the cutscene stops or finishes")]
    public bool RestoreOnStop;
    [Tooltip("Replace the objects of the cutscene's bindings (binding name -> scene object)")]
    public List<CutsceneBindingOverride> Bindings;

    // ---------- エンジンが使う ----------
    internal Entity Owner;
    internal CutscenePlayback? Playback;   // class なので、コピーも同じ物を見る
    // まだ CutsceneSystem が見ていない (Owner の無い) 物への頼み (ゲームの Start で Play した時など。最初のフレームで CutsceneSystem が読む)
    internal CutsceneRequest PendingRequest;
    internal Cutscene? PendingCutscene;
    internal float PendingTime;

    public CutscenePlayer()
    {
        PlayOnStart = true;
        Speed = 1;
        Bindings = new List<CutsceneBindingOverride>();
    }

    public CutscenePlayer(Cutscene? cutscene) : this() => Cutscene = cutscene;

    /// <summary>再生中か (一時停止中も true。最後まで行って止まったら false)</summary>
    public readonly bool IsPlaying => Playback?.Playing ?? false;
    public readonly bool IsPaused => Playback?.Paused ?? false;
    /// <summary>再生の時間 (秒)</summary>
    public readonly float Time => Playback?.Time ?? 0;
    /// <summary>今のフレーム (途中も)</summary>
    public readonly float Frame => Playback?.Frame ?? 0;
    /// <summary>再生しているカットシーン (Play で別の物を渡した時はそれ)</summary>
    public readonly Cutscene? Current => Playback?.Cutscene ?? Cutscene;
    public readonly float Duration => Current?.Duration ?? 0;

    /// <summary>最初から再生する (cutscene = null は Cutscene)</summary>
    public void Play(Cutscene? cutscene = null)
    {
        if (cutscene != null) Cutscene = cutscene;
        request(CutsceneRequest.Play, Cutscene);
    }

    /// <summary>止める (RestoreOnStop なら値を戻す)。時間は 0 に戻る</summary>
    public void Stop() => request(CutsceneRequest.Stop);
    public void Pause() => request(CutsceneRequest.Pause);
    public void Resume() => request(CutsceneRequest.Resume);

    /// <summary>時間へ飛ぶ (秒。飛ばした間のイベントは送らない / 途中の音は鳴らさない)</summary>
    public void Seek(float seconds) => request(CutsceneRequest.Seek, null, seconds);

    /// <summary>最後へ飛ぶ (最後の値にして終わる。飛ばしたイベントは送らない。OnCutsceneFinished は呼ばれる)</summary>
    public void Skip() => request(CutsceneRequest.Skip);

    /// <summary>役にシーンの物を結ぶ (再生中でも次のフレームから。target = None で外す)</summary>
    public void Bind(string binding, GameObject target)
    {
        Bindings ??= new List<CutsceneBindingOverride>();
        var i = Bindings.FindIndex(b => b.Name == binding);
        if (!target.IsValid) { if (i >= 0) Bindings.RemoveAt(i); }
        else if (i >= 0) Bindings[i] = new CutsceneBindingOverride(binding, target);
        else Bindings.Add(new CutsceneBindingOverride(binding, target));
        CutsceneSystem.BindingsChanged();
    }

    private void request(CutsceneRequest request, Cutscene? cutscene = null, float time = 0)
    {
        if (Owner.IsNull) { PendingRequest = request; PendingCutscene = cutscene; PendingTime = time; }
        else CutsceneSystem.Post(Owner, request, cutscene, time);
    }

    /// <summary>役に結ばれている物 (再生中に結んだ物。まだなら Entity.Null)</summary>
    public readonly Entity BoundEntity(string binding) => Playback?.BoundEntity(binding) ?? Entity.Null;
}
