using System.Diagnostics;
using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v6.0 の確認 (--editor-test-section vfx-reload。vfx-all と全体の確認にも入る) : ゲームのスクリプトの読み直しと VisualEffect のスロット
//   読み直し (ReloadScripts) はシーンを JSON にして World.Clear → 作り直す。前の物は pool.Removed でスロットを止め (寿命の後に返す)、
//   作り直した物は新しいスロットで出し直す。作り直した物は新しい Entity (世代が上がる) なので、前の Entity は IsAlive = false。
//   1. 焚き火 20 個を再生 → 読み直す : 数は 20 のまま (二重にならない)、前の Entity は古い、作り直した物が再生している
//   2. 前の Entity で消しても何も起きない (vfx-bench が前にこれで消していて、作り直された物のスロットが残っていた)
//   3. 止めた前のスロットは寿命の後に戻る : 新しく 20 個作ると、その戻ったスロットを使う (送る数が増えない)
//   4. 今の物を名前で消す → 全部のスロットが寿命の後に戻る
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> vfxReload()
    {
        var assets = _app.Engine.Assets;
        var settings = _app.Engine.Graphics.Vfx;
        const int count = 20;
        const string name = "_VfxReload";
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        // 前の節 (全体の確認では vfx-samples) の止めたスロットが戻るまで待つ (送る数を数で確かめるので)
        var settle = Stopwatch.StartNew();
        while (settings.EmitterCount > 0 && settle.Elapsed.TotalSeconds < 10) yield return 0;
        VfxSamples.Write(_app.Database, assets);
        yield return 0;
        var campfire = assets.LoadVisualEffect(VfxSamples.CampfirePath);
        var emitters = campfire.Emitters.Count;
        _app.SetEditorCamera(new Vector3(0, 12, -40), 0, 15);
        var oldCulling = settings.Culling;
        settings.Culling = false;   // カメラに関係なく全部動かす
        List<Entity> named() => World.Entities.Where(e => World.Has<EntityInfo>(e) && World.Get<EntityInfo>(e).Name == name).ToList();
        var effects = new List<VfxEffectInfo>();

        // ---------- 1. 再生中に読み直す ----------
        var before = new List<Entity>();
        for (int i = 0; i < count; i++)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(new Vector3(i % 10 * 3.0f - 15, 0, i / 10 * 3.0f)));
            World.Add(e, new VisualEffect(campfire) { Seed = i + 1 });
            before.Add(e);
        }
        var played = Stopwatch.StartNew();
        while (played.Elapsed.TotalSeconds < 1.5) yield return 0;
        var slotsBefore = settings.EmitterCount;
        check(settings.EffectCount == count && slotsBefore >= count * emitters,
              $"[vfx-reload] {count} campfires play before the reload ({settings.EffectCount} effects, {slotsBefore} emitter slots)");

        var loads = _app.Scripts.LoadCount;
        _app.ReloadScripts();
        yield return 0;
        var after = named();
        Vfx.GetEffects(effects);
        var owners = effects.Where(i => !i.Owner.IsNull).Select(i => i.Owner).ToList();
        check(_app.Scripts.LoadCount == loads + 1 && after.Count == count && before.All(e => !World.IsAlive(e)) && after.All(e => World.Has<VisualEffect>(e)),
              $"[vfx-reload] the reload re-creates the {after.Count} campfires as new entities (Game.dll #{_app.Scripts.LoadCount}, old handles alive : {before.Count(e => World.IsAlive(e))})");
        check(settings.EffectCount == count && owners.Count == count && owners.Distinct().Count() == count && owners.All(o => after.Contains(o)),
              $"[vfx-reload] no doubled effects after the reload ({settings.EffectCount} effects, {owners.Count} owners, all re-created : {owners.All(o => after.Contains(o))})");
        played.Restart();
        while (played.Elapsed.TotalSeconds < 1.0) yield return 0;
        var playing = named().Count(e => World.Get<VisualEffect>(e) is { IsPlaying: true, AliveCount: > 0 });
        check(playing == count, $"[vfx-reload] the re-created campfires play again ({playing} / {count}, {settings.EmitterCount} emitter slots incl. the retiring old ones)");

        // ---------- 2. 前の Entity で消す : 何も起きない ----------
        foreach (var e in before) World.DestroyEntity(e);
        yield return 0;
        check(named().Count == count && settings.EffectCount == count,
              $"[vfx-reload] destroying the old (stale) handles leaves the re-created campfires ({named().Count} left, {settings.EffectCount} effects)");

        // ---------- 3. 前のスロットが戻る ----------
        // 寿命の最大 (焚き火 4.2 秒) + 0.25 秒。実時間で待つ
        var maxLife = campfire.MaxLifetime(null);
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed.TotalSeconds < maxLife + 1.0) yield return 0;
        var slotsReloaded = settings.EmitterCount;
        for (int i = 0; i < count; i++)
        {
            var e = World.CreateEntity(name);
            World.Add(e, new Transform(new Vector3(i % 10 * 3.0f - 15, 0, 10 + i / 10 * 3.0f)));
            World.Add(e, new VisualEffect(campfire) { Seed = 100 + i });
        }
        for (int i = 0; i < 5; i++) yield return 0;
        check(settings.EffectCount == count * 2 && settings.EmitterCount == slotsReloaded && slotsReloaded <= count * emitters * 2,
              $"[vfx-reload] the old campfires' slots come back after their lifetime : {count} more reuse them ({settings.EmitterCount} slots, {slotsReloaded} before, {settings.EffectCount} effects)");

        // ---------- 4. 今の物を消す → 全部戻る ----------
        foreach (var e in named()) World.DestroyEntity(e);
        wait.Restart();
        while ((settings.EmitterCount > 0 || settings.EffectCount > 0) && wait.Elapsed.TotalSeconds < 10) yield return 0;
        check(settings.EmitterCount == 0 && settings.EffectCount == 0,
              $"[vfx-reload] destroying the re-created campfires returns every slot ({settings.EmitterCount} left after {wait.Elapsed.TotalSeconds:F1} s)");

        settings.Culling = oldCulling;
        _app.RequestNewScene();
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
    }
}
