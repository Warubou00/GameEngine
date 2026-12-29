using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v8.2 : SampleProject の GirlAnmController の確認 (--editor-test-section girl-controller。SampleProject を --project で開いた時だけ)
//   toon_demo を再生し、Input.SimulateKeyHold でキーを押しっぱなしにして、待機 / 歩き / ダッシュ / 向き / カメラの追従を見る
//   ゲームの型 (Game.dll) は使わない : 動き (Transform) と Animator のクリップだけで判定する
//   GirlAnmController の入ったシーンが無いプロジェクト (リポジトリの Project) では何もしない
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> girlController()
    {
        for (int i = 0; i < 3; i++) yield return 0;
        const string scenePath = "Assets/Scenes/toon_demo.scene.json";
        var full = _app.Database.FullPath(scenePath);
        if (!File.Exists(full) || !File.ReadAllText(full).Contains("GirlAnmController"))
        {
            Console.WriteLine("[Test] (girl-controller section skipped : no toon_demo with GirlAnmController in this project. Use --project <SampleProject>)");
            yield break;
        }
        _app.CloseToolWindowsForTest();
        _app.OpenScene(full);
        if (_app.PendingPrompt != null) _app.ResolvePrompt(UnsavedChoice.DontSave);
        for (int i = 0; i < 3; i++) yield return 0;
        Time.CaptureDeltaTime = 1.0f / 60;
        RandomEx.Seed(7);
        _app.TogglePlay();
        for (int i = 0; i < 10; i++) yield return 0;

        var world = World;
        var girl = world.Find("Toon Girl");
        var cameraEntity = world.Find("Main Camera");
        if (girl.IsNull || cameraEntity.IsNull || !world.Has<Animator>(girl))
        {
            check(false, "[girl] toon_demo has Toon Girl (Animator) and Main Camera");
            _app.TogglePlay();
            yield break;
        }
        string clipName() => Path.GetFileName(world.Get<Animator>(girl).Clip?.Path ?? "(none)");
        Vector3 girlPosition() => world.Get<Transform>(girl).Position;
        Vector3 cameraPosition() => world.Get<Transform>(cameraEntity).Position;
        float girlYaw() => MathEx.YawOf(world.Get<Transform>(girl).Rotation);
        static bool isIdle(string name) => name is "Girl_Idle2.anm.fbx" or "Girl_Look.anm.fbx" or "Girl_Idle3.anm.fbx";

        // ---------- 1. 始め : 待機のどれか、動かない ----------
        var start = girlPosition();
        var cameraStart = cameraPosition();
        var offset = cameraStart - start;
        for (int i = 0; i < 30; i++) yield return 0;
        check(isIdle(clipName()) && (girlPosition() - start).Length() < 1e-4f, $"[girl] starts standing ({clipName()}, not moving)");

        // ---------- 2. W : 走る (カメラの前 = +Z)、背中をカメラに向ける (モデルは -Z が前 → Yaw 180) ----------
        Input.SimulateKeyHold(Keys.W, true);
        for (int i = 0; i < 90; i++) yield return 0;
        var ran = girlPosition() - start;
        var runClip = clipName();
        var p0 = girlPosition();
        for (int i = 0; i < 30; i++) yield return 0;
        var runSpeed = (girlPosition() - p0).Length() / 0.5f;
        check(runClip == "Girl_Run.anm.fbx" && ran.Z > 2.0f && MathF.Abs(ran.X) < 1e-3f && MathF.Abs(MathEx.DeltaAngle(girlYaw(), 180)) < 1.0f,
              $"[girl] W runs forward ({runClip}, moved {ran.Z:F2} on Z, yaw {girlYaw():F1})");
        check(runSpeed is > 3.8f and < 4.4f, $"[girl] running speed is about DashSpeed 4.2 ({runSpeed:F2} / s)");

        // ---------- 3. W + Shift : 変わらない (Shift はもう使わない) ----------
        Input.SimulateKeyHold(Keys.ShiftKey, true);
        for (int i = 0; i < 60; i++) yield return 0;
        var dashClip = clipName();
        p0 = girlPosition();
        for (int i = 0; i < 30; i++) yield return 0;
        var dashSpeed = (girlPosition() - p0).Length() / 0.5f;
        check(dashClip == "Girl_Run.anm.fbx" && MathF.Abs(dashSpeed - runSpeed) < 0.1f, $"[girl] Shift changes nothing ({dashClip}, {dashSpeed:F2} / s)");

        // ---------- 4. カメラが追う (最初の位置関係に近い) ----------
        var lag = (cameraPosition() - (girlPosition() + offset)).Length();
        check((cameraPosition() - cameraStart).Z > 2.0f && lag < 1.5f, $"[girl] the camera follows (moved {(cameraPosition() - cameraStart).Z:F2}, lag {lag:F2})");

        // ---------- 5. D だけ : 右 (+X) へ走り、体が回る (前は Yaw 90 → モデルは 270 = -90) ----------
        Input.SimulateKeyHold(Keys.ShiftKey, false);
        Input.SimulateKeyHold(Keys.W, false);
        Input.SimulateKeyHold(Keys.D, true);
        yield return 0;
        var yawBefore = girlYaw();
        yield return 0;
        var yawStep = MathF.Abs(MathEx.DeltaAngle(yawBefore, girlYaw()));
        for (int i = 0; i < 60; i++) yield return 0;
        p0 = girlPosition();
        for (int i = 0; i < 10; i++) yield return 0;
        var sideways = girlPosition() - p0;
        check(clipName() == "Girl_Run.anm.fbx" && sideways.X > 0.1f && MathF.Abs(sideways.Z) < 0.02f && MathF.Abs(MathEx.DeltaAngle(girlYaw(), -90)) < 1.0f
              && yawStep <= 540.0f / 60 + 0.1f,
              $"[girl] D runs right and turns smoothly (yaw {girlYaw():F1}, at most {yawStep:F1} degrees a frame)");

        // ---------- 6. 離す : 止まり、待機へ ----------
        Input.SimulateKeyHold(Keys.D, false);
        for (int i = 0; i < 60; i++) yield return 0;
        p0 = girlPosition();
        for (int i = 0; i < 10; i++) yield return 0;
        check(isIdle(clipName()) && (girlPosition() - p0).Length() < 1e-3f, $"[girl] releasing the keys stops and stands ({clipName()})");

        // ---------- 7. 待機はランダムに切り替わり、続けて同じ物にならない ----------
        var order = new List<string> { clipName() };
        for (int i = 0; i < 60 * 40 && order.Count < 7; i++)
        {
            yield return 0;
            if (clipName() != order[^1]) order.Add(clipName());
        }
        var allIdle = order.All(isIdle);
        var kinds = order.Distinct().Count();
        check(allIdle && order.Count >= 4 && kinds >= 2, $"[girl] idles change at random, never the same twice ({string.Join(" → ", order.Select(n => n.Replace("Girl_", "").Replace(".anm.fbx", "")))})");

        _app.TogglePlay();
        for (int i = 0; i < 3; i++) yield return 0;
        var after = World.Find("Toon Girl");
        check(!after.IsNull && World.Get<Transform>(after).Position == start, "[girl] stopping play puts the girl back");
        Time.CaptureDeltaTime = 0;
        RandomEx.Seed(Environment.TickCount);
    }
}
