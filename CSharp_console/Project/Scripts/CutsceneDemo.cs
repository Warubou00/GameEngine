using GameEngine;

namespace GameEngine_console;

// ==========================================================================
// カットシーン (v4.0) の見本 (シーン : Assets/Scenes/cutscene_demo.scene.json。エディターの Assets > Create Cutscene Samples で作る)
//   Director (CutscenePlayer + この CutsceneDemo) : 始まると Opening.cutscene.json を再生する (Play On Start)
//   OnCutsceneEvent   : カットシーンの Event トラックのキー (全体のトラックの物は Director に届く) を数えてログに出す
//   OnCutsceneFinished: 最後まで行った / Skip した
//   キー : Space 飛ばす (Skip) / R 最初から (Play) / P 一時停止・続ける
// ==========================================================================
public struct CutsceneDemo : IComponent
{
    public int Events;
    public int Finished;
}

[GameSystem]
public sealed class CutsceneDemoSystem : Behaviour<CutsceneDemo>
{
    protected override void Start(ref CutsceneDemo demo)
    {
        Console.WriteLine("[CutsceneDemo] ready (Space : skip / R : replay / P : pause)");
    }

    protected override void Update(ref CutsceneDemo demo)
    {
        if (!HasComponent<CutscenePlayer>()) return;
        ref var player = ref GetComponent<CutscenePlayer>();
        if (Input.GetKeyDown(Keys.Space) && player.IsPlaying) player.Skip();
        if (Input.GetKeyDown(Keys.R)) player.Play();
        if (Input.GetKeyDown(Keys.P)) { if (player.IsPaused) player.Resume(); else player.Pause(); }
    }

    protected override void OnCutsceneEvent(ref CutsceneDemo demo, in CutsceneEvent e)
    {
        demo.Events++;
        Console.WriteLine($"[CutsceneDemo] event '{e.Name}'{(e.Argument.Length > 0 ? $" ({e.Argument})" : "")} at {e.Time:F2} s");
    }

    protected override void OnCutsceneFinished(ref CutsceneDemo demo, Cutscene cutscene)
    {
        demo.Finished++;
        Console.WriteLine($"[CutsceneDemo] finished ({demo.Events} events)");
    }
}
