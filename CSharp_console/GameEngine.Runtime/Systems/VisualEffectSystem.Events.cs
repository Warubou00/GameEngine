using System.Numerics;
using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v5.7 VX7 : VFX のイベント (子のエミッター / 音 / OnVfxEvent) と Seek (決まった刻みで計算し直す)
//   子のエミッター : エミッターのデータの EventLinks (子のスロット + 1 / 種類 / 数) を毎フレーム書く。粒は GPU の中で同じフレームに出る
//   CPU へ        : Sound / Notify のある種類を EventNotify に立てる。C++ が FRAME_COUNT フレーム後に読み戻した物を、
//                   EventId (エミッターごとの番号) → エフェクト / エミッターに戻して、音 (ゲームの再生中だけ) と OnVfxEvent に配る
//   Seek          : 出ている粒を消し (KILL の印のスロット)、新しいスロットで「0 → time」を 1/30 秒の刻みで回すデータを作る。
//                   C++ は次の更新の前に刻みの数だけ Begin → Emit → Simulate → 子 → Finish を回す (他の粒は止まる)
// ==========================================================================
internal sealed unsafe partial class VisualEffectSystem
{
    private const float SeekStep = 1.0f / 30.0f;
    private const int   MaxSoundsPerFrame = 16;

    private sealed class SeekJob
    {
        public int[] Slots = Array.Empty<int>();
        public NativeMethods.VfxEmitterData[] Data = Array.Empty<NativeMethods.VfxEmitterData>();   // [刻み][Slots]
        public int Steps;
    }

    private readonly Dictionary<uint, (Instance Instance, int Emitter)> _eventOwners = new();
    private readonly List<(uint Id, int Frame)> _eventRetired = new();
    private readonly NativeMethods.VfxEventRecord[] _eventBuffer = new NativeMethods.VfxEventRecord[NativeMethods.MaxVfxCpuEvents];
    private readonly List<(Entity Target, VfxEvent Event)> _pendingEvents = new();
    private readonly List<SeekJob> _seekJobs = new();
    private int  _seekEntries;
    private uint _nextEventId;
    private int  _eventFrame;

    /// <summary>ゲームの再生中か (音を鳴らす / OnVfxEvent を送る。Engine が毎フレーム入れる)</summary>
    internal bool GameRunning;

    // ---------------------------------------------------------------------
    // VisualEffect.Seek / カットシーン
    // ---------------------------------------------------------------------
    internal static void Seek(Entity owner, float time)
    {
        if (owner.IsNull || s_current is not { } system) return;
        var instance = system.instanceOf(owner);
        instance.SeekTime = float.IsFinite(time) ? Math.Clamp(time, 0.0f, 3600.0f) : 0.0f;
        instance.Requests.Add(VfxRequest.Seek);
    }

    /// <summary>粒と時間を止める (カットシーンの確認で一時停止 / スクラブ中)。Pause と違い、出た粒も止まる</summary>
    internal static void SetHold(Entity owner, bool hold)
    {
        if (owner.IsNull || s_current is not { } system) return;
        if (!hold && !system._byOwner.ContainsKey(owner)) return;
        system.instanceOf(owner).Hold = hold;
    }

    /// <summary>カットシーンの区間の乱数の種 (0 で外す = VisualEffect.Seed)</summary>
    internal static void SetSeedOverride(Entity owner, int seed)
    {
        if (owner.IsNull || s_current is not { } system) return;
        if (seed == 0 && !system._byOwner.ContainsKey(owner)) return;
        system.instanceOf(owner).SeedOverride = seed;
    }

    internal static bool IsHeld(Entity owner) => s_current is { } s && s._byOwner.TryGetValue(owner, out var i) && i.Hold;

    // ---------------------------------------------------------------------
    // Seek : 粒を消して、0 → time の刻みを作る (step の頼みの中から)
    // ---------------------------------------------------------------------
    private void beginSeek(Instance instance)
    {
        var asset = instance.Asset;
        if (asset == null) return;
        var time = instance.SeekTime;
        forgetEvents(instance);
        foreach (var e in instance.Emitters) killSlot(e);
        instance.Emitters = new EmitterState[asset.Emitters.Count];
        for (int i = 0; i < instance.Emitters.Length; i++) instance.Emitters[i] = new EmitterState();
        instance.AssetChange = asset.ChangeCount;
        instance.Playing  = true;
        instance.Paused   = false;
        instance.Time     = 0.0f;
        instance.IdleTime = 0.0f;
        instance.HasLastPosition = false;
        instance.PlaySeed = instance.SeedSetting != 0 ? (uint)instance.SeedSetting : instance.PlaySeed != 0 ? instance.PlaySeed : nextSeed();
        reseed(instance);
        if (time <= 0.0f || instance.Emitters.Length == 0) return;

        // スロットを先に取る (子のエミッターの番号をリンクに書くため)
        var slots = new List<int>();
        for (int i = 0; i < instance.Emitters.Length; i++)
        {
            var state = instance.Emitters[i];
            state.Slot = allocateSlot();
            if (state.Slot < 0) continue;
            _slotAssets[state.Slot] = asset;
            _slotEmitters[state.Slot] = i;
            slots.Add(i);
        }
        if (slots.Count == 0) return;
        var steps = Math.Clamp((int)MathF.Ceiling(time / SeekStep - 1e-3f), 1, NativeMethods.MaxVfxSeekSteps);
        steps = Math.Min(steps, (NativeMethods.MaxVfxSeekEntries - _seekEntries) / slots.Count);
        if (steps <= 0) { instance.Time = time; return; }   // このフレームはもう刻めない : 時間だけ進める (粒は今から出る)
        var stepDt = time / steps;
        var scale = (Half)(stepDt / SeekStep);
        var values = parameterValues(instance, asset);
        var job = new SeekJob { Slots = new int[slots.Count], Data = new NativeMethods.VfxEmitterData[steps * slots.Count], Steps = steps };
        for (int k = 0; k < slots.Count; k++) job.Slots[k] = instance.Emitters[slots[k]].Slot;
        for (int s = 0; s < steps; s++)
        {
            var t0 = s * stepDt;
            var t1 = s == steps - 1 ? time : (s + 1) * stepDt;
            for (int k = 0; k < slots.Count; k++)
            {
                var i = slots[k];
                var state = instance.Emitters[i];
                var emitter = asset.Emitters[i];
                uint spawn = 0;
                var enabled = emitter.Enabled && (emitter.EnabledParam.Length == 0 || !values.TryGet(emitter.EnabledParam, out var flag) || flag.X != 0.0f);
                if (emitter.Spawn.FromEvent) state.Finished = true;
                else if (enabled && !state.Finished) spawn = spawnCount(emitter, state, instance.PlaySeed, i, t0, t1, 0.0f, values);
                if (emitter.Initialize.Shape == VfxShape.Beam && spawn > 0)
                    spawn = (uint)Math.Min((ulong)spawn * (ulong)(emitter.Initialize.BeamSegments + 1), (ulong)NativeMethods.MaxVfxCapacity);
                state.Spawned += spawn;
                ref var data = ref job.Data[s * slots.Count + k];
                fillData(ref data, emitter, i, state, instance, values, spawn, instance.Position, Vector3.Zero, t1);
                fillEvents(ref data, asset, i, instance);
                // 刻みの時間 : 1/30 秒 × scale (粒の時間の速さの half)。プレビュー / 止めた時の速さは使わない
                data.Flags = (data.Flags & 0xFFFFu & ~NativeMethods.VfxEmitterTimeScale) | NativeMethods.VfxEmitterSeek;
                if ((float)scale != 1.0f) data.Flags |= NativeMethods.VfxEmitterTimeScale | ((uint)BitConverter.HalfToUInt16Bits(scale) << 16);
            }
        }
        instance.Time = time;
        var finished = true;
        foreach (var e in instance.Emitters) if (!e.Finished) finished = false;
        if (finished) instance.Playing = false;
        _seekJobs.Add(job);
        _seekEntries += steps * slots.Count;
    }

    /// <summary>出ている粒をすぐ消す (Seek)。スロットは少し後で返す</summary>
    private void killSlot(EmitterState state)
    {
        var slot = state.Slot;
        retireSlot(state, null);
        if (slot < 0 || slot >= _states.Length || _states[slot] != SlotState.Retiring) return;
        _data[slot].Flags |= NativeMethods.VfxEmitterKill;
        _retireTimers[slot] = RetireMargin;
    }

    // C++ へ (このフレームの刻みをまとめる。長さの違う物は終わりを揃え、前の刻みは止めておく)
    private void sendSeek()
    {
        if (_seekJobs.Count == 0) return;
        var steps = 0;
        var slotCount = 0;
        foreach (var job in _seekJobs) { steps = Math.Max(steps, job.Steps); slotCount += job.Slots.Length; }
        var slots = new uint[slotCount];
        var data = new NativeMethods.VfxEmitterData[steps * slotCount];
        var column = 0;
        foreach (var job in _seekJobs)
        {
            var n = job.Slots.Length;
            var offset = steps - job.Steps;
            for (int k = 0; k < n; k++)
            {
                slots[column + k] = (uint)job.Slots[k];
                for (int s = 0; s < steps; s++)
                {
                    ref var target = ref data[s * slotCount + column + k];
                    if (s >= offset) target = job.Data[(s - offset) * n + k];
                    else
                    {
                        target = job.Data[k];   // まだ始まっていない : 出さない / 動かない
                        target.SpawnCount = 0;
                        target.Flags &= ~NativeMethods.VfxEmitterSeek;
                    }
                }
            }
            column += n;
        }
        fixed (uint* s = slots)
        fixed (NativeMethods.VfxEmitterData* d = data)
        {
            NativeMethods.Renderer_SetVfxSeek(s, (uint)slotCount, d, (uint)steps, SeekStep);
        }
        _settings.SeekSteps = steps;
        _settings.SeekCount += _seekJobs.Count;
        _seekJobs.Clear();
        _seekEntries = 0;
    }

    // ---------------------------------------------------------------------
    // エミッターのデータのイベントの所 (子のエミッターのスロット / CPU へ送る種類 / 持ち主の番号)
    // ---------------------------------------------------------------------
    private void fillEvents(ref NativeMethods.VfxEmitterData data, VisualEffectAsset asset, int index, Instance instance)
    {
        // fillData がデータを new で作り直すので、イベントの欄は 0 から始まる (イベントの無いエミッターは何も書かない)
        var events = asset.Emitters[index].Events;
        if (events == null || events.Count == 0) return;
        var state = instance.Emitters[index];
        if (state.EventId == 0)
        {
            if (++_nextEventId == 0) _nextEventId = 1;
            state.EventId = _nextEventId;
            _eventOwners[state.EventId] = (instance, index);
        }
        data.EventId = state.EventId;
        var k = 0;
        foreach (var ev in events)
        {
            if (ev.IsCpu && instance.PreviewView == 0) data.EventNotify |= 1u << (int)ev.On;
            if (!ev.HasChild || k >= VfxEmitter.MaxChildLinks) continue;
            var child = asset.IndexOfEmitter(ev.Emitter);
            if (child < 0 || child == index || child >= instance.Emitters.Length) continue;
            var childEmitter = asset.Emitters[child];
            if (!childEmitter.Enabled || childEmitter.Render.Type == VfxRenderType.Ribbon) continue;
            var childSlot = instance.Emitters[child].Slot;
            if (childSlot < 0) continue;
            var link = (uint)(childSlot + 1) | ((uint)ev.On << 16) | ((uint)(Math.Clamp(ev.Count, 1, NativeMethods.MaxVfxEventSpawn) - 1) << 24);
            switch (k)
            {
                case 0: data.EventLink0 = link; data.EventInherit.X = ev.InheritVelocity; break;
                case 1: data.EventLink1 = link; data.EventInherit.Y = ev.InheritVelocity; break;
                case 2: data.EventLink2 = link; data.EventInherit.Z = ev.InheritVelocity; break;
                default: data.EventLink3 = link; data.EventInherit.W = ev.InheritVelocity; break;
            }
            k++;
        }
    }

    private void forgetEvents(Instance instance)
    {
        foreach (var e in instance.Emitters)
            if (e.EventId != 0) _eventRetired.Add((e.EventId, _eventFrame));
    }

    // ---------------------------------------------------------------------
    // 読み戻したイベント → 音 / OnVfxEvent (毎フレーム。Update の終わり)
    // ---------------------------------------------------------------------
    private void readEvents()
    {
        _eventFrame++;
        _pendingEvents.Clear();   // 送らなかった物 (ゲームが止まった) は捨てる
        // 消えたエフェクトの番号は、読み戻しが届くまで (10 フレーム) 残してから忘れる
        for (int i = _eventRetired.Count - 1; i >= 0; i--)
        {
            if (_eventFrame - _eventRetired[i].Frame < 10) continue;
            _eventOwners.Remove(_eventRetired[i].Id);
            _eventRetired.RemoveAt(i);
        }
        uint count;
        NativeMethods.VfxEventStats stats;
        fixed (NativeMethods.VfxEventRecord* records = _eventBuffer)
        {
            count = NativeMethods.Renderer_GetVfxEvents(records, (uint)_eventBuffer.Length, out stats);
        }
        _settings.EventsGpu    = (int)stats.Events;
        _settings.EventsDropped = (int)stats.Dropped;
        _settings.EventsCpu    = (int)stats.CpuEvents;
        _settings.ChildSpawned = (int)stats.ChildSpawned;
        var sounds = 0;
        var notified = 0;
        for (int r = 0; r < (int)count; r++)
        {
            ref readonly var record = ref _eventBuffer[r];
            if (!_eventOwners.TryGetValue(record.EventId, out var owner)) continue;
            var asset = owner.Instance.Asset;
            if (asset == null || owner.Emitter >= asset.Emitters.Count) continue;
            var emitter = asset.Emitters[owner.Emitter];
            if (emitter.Events == null) continue;
            var kind = (VfxEventKind)record.Kind;
            var notify = false;
            foreach (var ev in emitter.Events)
            {
                if (ev.On != kind) continue;
                if (ev.Sound.Length > 0 && GameRunning && sounds < MaxSoundsPerFrame && _assets.TryLoadSoundEvent(ev.Sound) is { } sound)
                {
                    if (Audio.PlayOneShot(sound, record.Position) != 0) sounds++;
                }
                if (ev.Notify) notify = true;
            }
            if (notify && GameRunning && !owner.Instance.Owner.IsNull)
            {
                _pendingEvents.Add((owner.Instance.Owner, new VfxEvent(kind, record.Position, record.Velocity, owner.Instance.Owner, asset, emitter.Name)));
                notified++;
            }
        }
        _settings.EventsReceived = (int)count;
        _settings.EventSounds    = sounds;
        _settings.EventsNotified = notified;
        _settings.EventSoundsTotal += sounds;
        _settings.EventsNotifiedTotal += notified;
    }

    /// <summary>OnVfxEvent を Behaviour へ (ゲームの再生中。Engine が VFX の更新の後に呼ぶ)</summary>
    public void Dispatch(World world, IReadOnlyList<ISystem> systems)
    {
        if (_pendingEvents.Count == 0) return;
        try
        {
            foreach (var system in systems)
            {
                if (system is not IVfxEventReceiver receiver || !receiver.WantsVfxEvents) continue;
                foreach (var (target, e) in _pendingEvents)
                    if (world.IsAlive(target)) receiver.ReceiveVfx(world, target, e);
                receiver.AfterVfxEvents(world);
            }
        }
        finally { _pendingEvents.Clear(); }
    }
}
