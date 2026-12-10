using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v6.3 BP1 : ゲームの外 (ツール / 確かめ / ベンチ) で、自分の World の揺れものを決まった時間で進める
//   エンジンの 1 フレームと同じ順 : 戻す (RestoreAnimatedPose) → animate (アニメーションの代わり) → 行列 → 揺れもの → 子の行列
//   描画はしない (描画オブジェクトを作らない)。使い終わったら Dispose (C++ のインスタンスを消す)
//   例 : using var runner = new BonePhysicsRunner(engine);
//        var root = runner.World.CreateEntity("Girl"); … runner.World.Add(root, new BonePhysics(asset));
//        for (int i = 0; i < 120; i++) runner.Step(1 / 60f, w => { /* 骨を動かす */ });
// ==========================================================================
public sealed class BonePhysicsRunner : IDisposable
{
    private readonly TransformSystem _transforms = new();
    private readonly BonePhysicsSystem _system;

    public World World { get; }

    /// <summary>前の Step の 解いたインスタンス / 粒 / 書いた骨 / 刻み / 結び直し / C# と C++ の時間 / C++ だけの時間 (ms)</summary>
    public (int Instances, int Particles, int BonesWritten, int Steps, int Rebinds, double Milliseconds, double NativeMilliseconds, int Contacts, int Teleports) Stats =>
        (_system.InstanceCount, _system.ParticleCount, _system.BonesWritten, _system.Steps, _system.Rebinds, _system.LastMilliseconds, _system.NativeMilliseconds,
         _system.Contacts, _system.Teleports);

    public BonePhysicsRunner(Engine engine, World? world = null)
    {
        World = world ?? new World();
        _system = new BonePhysicsSystem(engine.Assets.PhysicsLoaded);
    }

    /// <summary>1 フレーム進める (playing = 再生中と同じ扱い。false なら SimulateInEditMode の物だけ解く)</summary>
    public void Step(float deltaTime, Action<World>? animate = null, bool playing = true)
    {
        _system.RestoreAnimatedPose(World);
        animate?.Invoke(World);
        _transforms.Update(World);
        if (_system.Update(World, playing, deltaTime) > 0) _transforms.UpdateAgain(World);
    }

    /// <summary>entity の粒 (解いた位置, アニメーションの位置。描画の時刻)</summary>
    public (Vector3 Simulated, Vector3 Animated)[] GetParticles(Entity entity) => _system.GetParticles(entity);

    /// <summary>v6.4 BP2 : entity の当たり (描画の時刻の世界の形)</summary>
    public BonePhysicsColliderInfo[] GetColliders(Entity entity) => _system.GetColliders(entity);

    /// <summary>v6.4 BP2 : entity の 当たりの数 / 横の拘束の数</summary>
    public (int Colliders, int Links) GetCounts(Entity entity) => _system.GetCounts(entity);

    public void Dispose() => _system.Clear();
}
