using GameEngine.Native;

namespace GameEngine;

// ==========================================================================
// v4.4 (SD4) : 実行中のミキサー (AudioMixer のアセット → C++ のバス (サブミックスボイス))。AudioSystem が持つ
//   - バスの木を作る (親が先)。名前 / 親 / エフェクトの種類が変わったら作り直す (RouteVersion が増え、ボイスは出力先を入れ直す)
//   - 値だけ変わった時は、変わった音量 / エフェクトの値だけ送る
//   - 毎フレーム : スナップショットの移り / ダッキング (メーターは 1 回でまとめて読む。ダッキングが無ければ呼ばない) / リバーブのゾーン
//   - 最後の音量 = (Mute / Solo で外れた ? 0 : dB の音量) × SetBusVolume の倍率 × ダッキング × ゾーン (ReverbZoneBus だけ)
//   何も変わっていないフレームは C++ を呼ばない
// ==========================================================================
internal sealed unsafe class AudioMixerRuntime
{
    private sealed class Bus
    {
        public AudioBus Asset = null!;
        public uint   Handle = AudioNativeMethods.InvalidHandle;
        public int    Parent = -1;
        public float  Db;                  // 今の dB (スナップショットの移りの途中の値)
        public float[][] Params = Array.Empty<float[]>();   // 今のエフェクトの値
        public float  UserVolume = 1.0f;   // Audio.SetBusVolume
        public bool   UserMute;            // Audio.SetBusMute
        public float  DuckDb;              // ダッキングで下げている量 (dB。<= 0)
        public float  ZoneGain = 1.0f;     // リバーブのゾーンの強さ (ReverbZoneBus だけ)
        public bool   ZoneReverbOff;       // ゾーンの外 : リバーブを止める
        public int    ZonePreset = -1;     // ゾーンのプリセット (-1 = アセットのまま)
        public bool   SoloOut;             // Solo で外れた
        public float  SentVolume = 1.0f;   // C++ のバスは音量 1 で作られる
        public NativeEffectDesc[] Sent = Array.Empty<NativeEffectDesc>();
        public bool   EffectsDirty = true;
        public bool   Paused;
        public bool   MeterOn;
        // スナップショットの移り
        public float  FromDb, ToDb;
        public float[][] FromParams = Array.Empty<float[]>(), ToParams = Array.Empty<float[]>();
    }

    private readonly List<Bus> _buses = new();
    private readonly Dictionary<string, int> _byName = new(StringComparer.OrdinalIgnoreCase);
    private AudioMixer _mixer;
    private int _version = int.MinValue;
    private string _structure = "";
    private int _defaultBus = -1;
    private int _zoneBus = -1;
    private int _zoneEffect = -1;

    // スナップショット
    private string? _snapshot;
    private float _transitionTime, _transitionLength;
    private bool _transitioning;

    // ダッキング
    private float[] _duckDb = Array.Empty<float>();   // 規則ごとの今の dB
    private uint[] _meterHandles = Array.Empty<uint>();
    private NativeBusMeter[] _meters = Array.Empty<NativeBusMeter>();

    // エディターのメーター (窓が開いている間、毎フレーム頼まれる)
    private int _editorMeterFrames;
    private readonly HashSet<string> _codeMeters = new(StringComparer.OrdinalIgnoreCase);   // GetBusMeter で読んだバス (メーターをつけたままにする。作り直しても)

    // Audio.PauseAll の除外 (null = 一時停止していない)
    private HashSet<string>? _pauseExcept;

    /// <summary>バスを作り直した回数 (ボイスはこれが変わったら出力先を入れ直す)</summary>
    public int RouteVersion { get; private set; }
    public AudioMixer Mixer => _mixer;
    public string? CurrentSnapshot => _snapshot;
    public bool IsPaused => _pauseExcept != null;
    public int BusCount => _buses.Count;
    /// <summary>最後の更新で C++ を呼んだ回数 (確認用)</summary>
    public int NativeCalls { get; private set; }

    public AudioMixerRuntime(AudioMixer? mixer)
    {
        _mixer = mixer ?? AudioMixer.CreateDefault();
    }

    /// <summary>使うミキサーを替える (null = 既定)</summary>
    public void SetMixer(AudioMixer? mixer)
    {
        mixer ??= AudioMixer.CreateDefault();
        if (ReferenceEquals(mixer, _mixer)) return;
        _mixer = mixer;
        _version = int.MinValue;
        _structure = "";
        _snapshot = null;
        _transitioning = false;
    }

    // ---------------------------------------------------------------------
    // 名前 → ハンドル
    // ---------------------------------------------------------------------

    /// <summary>AudioSource.Output のバス (空 / 見つからない = DefaultBus、それも無ければ根)</summary>
    public uint Resolve(string? name)
    {
        if (!string.IsNullOrEmpty(name) && _byName.TryGetValue(name, out var index)) return _buses[index].Handle;
        if (_defaultBus >= 0) return _buses[_defaultBus].Handle;
        return _buses.Count > 0 ? _buses[0].Handle : AudioNativeMethods.InvalidHandle;
    }

    /// <summary>リバーブのゾーンの送り先 (無ければ InvalidHandle)</summary>
    public uint ReverbHandle => _zoneBus >= 0 && _zoneEffect >= 0 ? _buses[_zoneBus].Handle : AudioNativeMethods.InvalidHandle;

    public bool IsPausedHandle(uint handle)
    {
        if (_pauseExcept == null) return false;
        foreach (var bus in _buses) if (bus.Handle == handle) return bus.Paused;
        return false;
    }

    // ---------------------------------------------------------------------
    // 作る / 合わせる
    // ---------------------------------------------------------------------

    /// <summary>アセットが変わっていればバス / 値を合わせる (毎フレームの始め)</summary>
    public void Sync()
    {
        if (_mixer.Version == _version && _buses.Count > 0) return;
        _version = _mixer.Version;
        var structure = structureOf(_mixer);
        if (structure != _structure || _buses.Count == 0) rebuild(structure);
        else refreshValues();
    }

    // 名前 / 親 / エフェクトの種類 (変わったら作り直す)
    private static string structureOf(AudioMixer mixer)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var bus in mixer.InTreeOrder())
        {
            sb.Append(bus.Name).Append('>').Append(mixer.ParentOf(bus)?.Name).Append(':');
            foreach (var e in bus.Effects) sb.Append((int)e.Type).Append(',');
            sb.Append(';');
        }
        return sb.ToString();
    }

    private void rebuild(string structure)
    {
        destroyAll();
        _structure = structure;
        var order = _mixer.InTreeOrder();
        foreach (var asset in order)
        {
            var parentAsset = _mixer.ParentOf(asset);
            var parent = parentAsset != null && _byName.TryGetValue(parentAsset.Name, out var p) ? p : -1;
            var bus = new Bus
            {
                Asset = asset, Parent = parent,
                Handle = AudioNativeMethods.Audio_CreateBus(parent >= 0 ? _buses[parent].Handle : AudioNativeMethods.InvalidHandle, 0),
            };
            if (bus.Handle == AudioNativeMethods.InvalidHandle) Console.WriteLine($"[Audio] Could not create the bus '{asset.Name}'.");
            _buses.Add(bus);
            if (!string.IsNullOrEmpty(asset.Name) && !_byName.ContainsKey(asset.Name)) _byName.Add(asset.Name, _buses.Count - 1);
        }
        _defaultBus = _byName.TryGetValue(AudioMixer.DefaultBus, out var d) ? d : (_buses.Count > 0 ? 0 : -1);
        RouteVersion++;
        // 前のスナップショットは続けない (値はアセット / 今のスナップショット)
        refreshValues();
        // エフェクトはすぐ入れる (Reverb のバスはここでステレオに作り直される。ボイスをつなぐ前に)
        foreach (var bus in _buses)
        {
            if (bus.Handle == AudioNativeMethods.InvalidHandle) continue;
            bus.EffectsDirty = false;
            sendEffects(bus);
        }
        if (_pauseExcept != null) applyPause();
    }

    private void destroyAll()
    {
        for (int i = _buses.Count - 1; i >= 0; i--)
            if (_buses[i].Handle != AudioNativeMethods.InvalidHandle) AudioNativeMethods.Audio_DestroyBus(_buses[i].Handle);
        _buses.Clear();
        _byName.Clear();
        _defaultBus = _zoneBus = _zoneEffect = -1;
        _duckDb = Array.Empty<float>();
        _meterHandles = Array.Empty<uint>();
    }

    /// <summary>全部のバスを壊す (エンジンの終了 / Audio.dll を閉じる前)</summary>
    public void Dispose() => destroyAll();

    // アセットの値 (+ 今のスナップショット) を目標にする。移りの途中なら移りを終える
    private void refreshValues()
    {
        var snapshot = _mixer.FindSnapshot(_snapshot);
        foreach (var bus in _buses)
        {
            bus.Db = targetDb(bus, snapshot);
            bus.Params = targetParams(bus, snapshot);
            bus.EffectsDirty = true;
        }
        _transitioning = false;
        // Solo
        var anySolo = _mixer.Buses.Any(b => b.Solo);
        foreach (var bus in _buses)
        {
            if (!anySolo) { bus.SoloOut = false; continue; }
            var inPath = false;
            foreach (var other in _buses)
            {
                if (!other.Asset.Solo) continue;
                if (_mixer.IsAncestorOf(bus.Asset, other.Asset) || _mixer.IsAncestorOf(other.Asset, bus.Asset)) { inPath = true; break; }
            }
            bus.SoloOut = !inPath;
        }
        // ゾーンのバス
        _zoneBus = _byName.TryGetValue(_mixer.ReverbZoneBus ?? "", out var z) ? z : -1;
        _zoneEffect = _zoneBus >= 0 ? _buses[_zoneBus].Asset.Effects.FindIndex(e => e.Type == AudioEffectType.Reverb) : -1;
        // ダッキング : トリガーのバスのメーターを動かす
        if (_duckDb.Length != _mixer.Ducking.Count) _duckDb = new float[_mixer.Ducking.Count];
        var triggers = new List<uint>();
        foreach (var rule in _mixer.Ducking)
            if (_byName.TryGetValue(rule.Trigger ?? "", out var t) && _byName.ContainsKey(rule.Target ?? "") && !triggers.Contains(_buses[t].Handle)) triggers.Add(_buses[t].Handle);
        _meterHandles = triggers.ToArray();
        if (_meters.Length < _buses.Count) _meters = new NativeBusMeter[_buses.Count];
        updateMeterSwitches();
    }

    private static float targetDb(Bus bus, AudioSnapshot? snapshot) => snapshot?.Find(bus.Asset.Name) is { } s ? s.VolumeDb : bus.Asset.VolumeDb;

    private static float[][] targetParams(Bus bus, AudioSnapshot? snapshot)
    {
        var sb = snapshot?.Find(bus.Asset.Name);
        var result = new float[bus.Asset.Effects.Count][];
        for (int i = 0; i < result.Length; i++)
        {
            var asset = bus.Asset.Effects[i].Params;
            var values = (float[])asset.Clone();
            if (sb != null && i < sb.Effects.Count && sb.Effects[i] is { } snap)
                for (int k = 0; k < values.Length && k < snap.Length; k++) if (float.IsFinite(snap[k])) values[k] = snap[k];
            result[i] = values;
        }
        return result;
    }

    // ---------------------------------------------------------------------
    // 毎フレーム
    // ---------------------------------------------------------------------

    /// <summary>スナップショットの移り / ダッキング / 値を送る。dt は実際の時間 (秒)</summary>
    public void Update(float dt)
    {
        NativeCalls = 0;
        if (_buses.Count == 0) return;

        // スナップショットの移り
        if (_transitioning)
        {
            _transitionTime += dt;
            var t = _transitionLength > 0.0f ? Math.Clamp(_transitionTime / _transitionLength, 0.0f, 1.0f) : 1.0f;
            foreach (var bus in _buses)
            {
                bus.Db = bus.FromDb + (bus.ToDb - bus.FromDb) * t;
                for (int i = 0; i < bus.Params.Length; i++)
                {
                    var info = AudioEffect.ParamsOf(bus.Asset.Effects[i].Type);
                    for (int k = 0; k < bus.Params[i].Length; k++)
                    {
                        var from = bus.FromParams[i][k];
                        var to = bus.ToParams[i][k];
                        bus.Params[i][k] = k < info.Length && info[k].Integer && bus.Asset.Effects[i].Type == AudioEffectType.Reverb
                            ? (t < 0.5f ? from : to)   // プリセットは途中で切り替える
                            : from + (to - from) * t;
                    }
                    if (bus.Params[i].Length > 0) bus.EffectsDirty = true;
                }
            }
            if (t >= 1.0f) _transitioning = false;
        }

        // ダッキング (トリガーのバスのメーターを 1 回で読む)
        if (_mixer.Ducking.Count > 0 && _meterHandles.Length > 0 && dt > 0.0f)
        {
            if (_meters.Length < _meterHandles.Length) _meters = new NativeBusMeter[_meterHandles.Length];
            fixed (uint* handles = _meterHandles)
            fixed (NativeBusMeter* meters = _meters)
                AudioNativeMethods.Audio_GetBusMeters(handles, (uint)_meterHandles.Length, meters);
            NativeCalls++;
            foreach (var bus in _buses) bus.DuckDb = 0.0f;
            for (int r = 0; r < _mixer.Ducking.Count; r++)
            {
                var rule = _mixer.Ducking[r];
                if (!_byName.TryGetValue(rule.Trigger ?? "", out var trigger) || !_byName.TryGetValue(rule.Target ?? "", out var target)) continue;
                var level = meterOf(_buses[trigger].Handle).Rms;
                var levelDb = level > 1e-6f ? 20.0f * MathF.Log10(level) : -120.0f;
                var amount = MathF.Min(0.0f, rule.AmountDb);
                var goal = levelDb > rule.ThresholdDb ? amount : 0.0f;
                var current = _duckDb[r];
                if (goal < current)
                {
                    var step = rule.Attack > 0.0f ? -amount / rule.Attack * dt : float.MaxValue;
                    current = MathF.Max(goal, current - step);
                }
                else if (goal > current)
                {
                    var step = rule.Release > 0.0f ? -amount / rule.Release * dt : float.MaxValue;
                    current = MathF.Min(goal, current + step);
                }
                _duckDb[r] = current;
                _buses[target].DuckDb = MathF.Min(_buses[target].DuckDb, current);
            }
        }

        // エディターのメーター (頼まれなくなったら止める)
        if (_editorMeterFrames > 0 && --_editorMeterFrames == 0) updateMeterSwitches();

        // 値を送る (変わった物だけ)
        foreach (var bus in _buses)
        {
            if (bus.Handle == AudioNativeMethods.InvalidHandle) continue;
            var volume = finalVolume(bus);
            if (volume != bus.SentVolume)
            {
                AudioNativeMethods.Audio_SetBusVolume(bus.Handle, volume);
                bus.SentVolume = volume;
                NativeCalls++;
            }
            if (bus.EffectsDirty)
            {
                bus.EffectsDirty = false;
                if (sendEffects(bus)) NativeCalls++;
            }
        }
    }

    private NativeBusMeter meterOf(uint handle)
    {
        for (int i = 0; i < _meterHandles.Length; i++) if (_meterHandles[i] == handle) return _meters[i];
        return default;
    }

    private static float dbToLinear(float db) => db <= -80.0f ? 0.0f : MathF.Pow(10.0f, db / 20.0f);

    private float finalVolume(Bus bus)
    {
        if (bus.Asset.Mute || bus.UserMute || bus.SoloOut) return 0.0f;
        return dbToLinear(bus.Db + bus.DuckDb) * bus.UserVolume * bus.ZoneGain;
    }

    // エフェクトの値を C++ の形にして、前と違えば送る
    private bool sendEffects(Bus bus)
    {
        var effects = bus.Asset.Effects;
        var desc = new NativeEffectDesc[effects.Count];
        for (int i = 0; i < effects.Count; i++)
        {
            desc[i].Type = (uint)effects[i].Type;
            var enabled = effects[i].Enabled;
            var values = i < bus.Params.Length ? bus.Params[i] : effects[i].Params;
            for (int k = 0; k < AudioEffect.MaxParams; k++) desc[i].Params[k] = k < values.Length ? values[k] : 0.0f;
            if (ReferenceEquals(bus, zoneBusOrNull()) && i == _zoneEffect)
            {
                if (bus.ZoneReverbOff) enabled = false;
                if (bus.ZonePreset >= 0) desc[i].Params[0] = bus.ZonePreset;
            }
            desc[i].Enabled = enabled ? 1u : 0u;
        }
        if (desc.Length == bus.Sent.Length)
        {
            var same = true;
            for (int i = 0; i < desc.Length && same; i++) same = sameDesc(desc[i], bus.Sent[i]);
            if (same) return false;
        }
        fixed (NativeEffectDesc* p = desc)
        {
            if (!AudioNativeMethods.Audio_SetBusEffects(bus.Handle, p, (uint)desc.Length))
                Console.WriteLine($"[Audio] Could not set the effects of the bus '{bus.Asset.Name}' ({AudioNativeMethods.LastError()}).");
        }
        bus.Sent = desc;
        return true;
    }

    private static bool sameDesc(in NativeEffectDesc a, in NativeEffectDesc b)
    {
        if (a.Type != b.Type || a.Enabled != b.Enabled) return false;
        for (int k = 0; k < AudioEffect.MaxParams; k++) if (a.Params[k] != b.Params[k]) return false;
        return true;
    }

    private Bus? zoneBusOrNull() => _zoneBus >= 0 ? _buses[_zoneBus] : null;

    // ---------------------------------------------------------------------
    // リバーブのゾーン (AudioSystem が聞く位置から決める)
    // ---------------------------------------------------------------------

    /// <summary>ゾーンのバスがあるか (無ければゾーンは何もしない)</summary>
    public bool HasZoneBus => _zoneBus >= 0 && _zoneEffect >= 0;

    /// <summary>
    /// ゾーンの値 : present = シーンにゾーンがある (無ければバスはアセットのまま)、preset = 一番強いゾーンのプリセット、weight = 0〜1 (0 = ゾーンの外)
    /// </summary>
    public void SetZone(bool present, ReverbPreset preset, float weight)
    {
        if (!HasZoneBus) return;
        var bus = _buses[_zoneBus];
        var gain = present ? Math.Clamp(weight, 0.0f, 1.0f) : 1.0f;
        var off = present && gain <= 0.0f;
        var p = present && gain > 0.0f ? (int)preset : -1;
        if (bus.ZoneGain == gain && bus.ZoneReverbOff == off && bus.ZonePreset == p) return;
        if (bus.ZoneReverbOff != off || bus.ZonePreset != p) bus.EffectsDirty = true;
        bus.ZoneGain = gain;
        bus.ZoneReverbOff = off;
        bus.ZonePreset = p;
    }

    // ---------------------------------------------------------------------
    // Audio の静的 API から
    // ---------------------------------------------------------------------

    public bool SetBusVolume(string bus, float volume)
    {
        if (!_byName.TryGetValue(bus ?? "", out var i)) return false;
        _buses[i].UserVolume = float.IsFinite(volume) ? Math.Max(0.0f, volume) : 1.0f;
        return true;
    }

    public float GetBusVolume(string bus) => _byName.TryGetValue(bus ?? "", out var i) ? _buses[i].UserVolume : 0.0f;

    public bool SetBusMute(string bus, bool mute)
    {
        if (!_byName.TryGetValue(bus ?? "", out var i)) return false;
        _buses[i].UserMute = mute;
        return true;
    }

    public bool GetBusMute(string bus) => _byName.TryGetValue(bus ?? "", out var i) && _buses[i].UserMute;

    /// <summary>そのバスの今の最後の音量 (0〜。dB の音量 × 倍率 × ダッキング × ゾーン。Mute / Solo なら 0)</summary>
    public float GetBusOutputVolume(string bus) => _byName.TryGetValue(bus ?? "", out var i) ? finalVolume(_buses[i]) : 0.0f;

    /// <summary>ダッキングで下げている量 (dB)</summary>
    public float GetBusDuckDb(string bus) => _byName.TryGetValue(bus ?? "", out var i) ? _buses[i].DuckDb : 0.0f;

    /// <summary>今の dB (スナップショットの移りの途中の値)</summary>
    public float GetBusDb(string bus) => _byName.TryGetValue(bus ?? "", out var i) ? _buses[i].Db : 0.0f;

    /// <summary>今のエフェクトの値 (スナップショットの移りの途中の値。無ければ null)</summary>
    public float[]? GetEffectParams(string bus, int effect) =>
        _byName.TryGetValue(bus ?? "", out var i) && (uint)effect < (uint)_buses[i].Params.Length ? (float[])_buses[i].Params[effect].Clone() : null;

    /// <summary>スナップショットへ seconds 秒で移る (null / 空 = ミキサーの値へ戻る)。見つからなければ false</summary>
    public bool TransitionTo(string? snapshot, float seconds)
    {
        AudioSnapshot? target = null;
        if (!string.IsNullOrEmpty(snapshot))
        {
            target = _mixer.FindSnapshot(snapshot);
            if (target == null) return false;
        }
        _snapshot = target?.Name;
        foreach (var bus in _buses)
        {
            bus.FromDb = bus.Db;
            bus.ToDb = targetDb(bus, target);
            bus.FromParams = bus.Params.Select(p => (float[])p.Clone()).ToArray();
            bus.ToParams = targetParams(bus, target);
        }
        _transitionTime = 0.0f;
        _transitionLength = Math.Max(0.0f, float.IsFinite(seconds) ? seconds : 0.0f);
        _transitioning = true;
        if (_transitionLength <= 0.0f) Update(0.0f);
        return true;
    }

    /// <summary>except のバス (とその子) 以外の音を一時停止する</summary>
    public void PauseAll(IEnumerable<string>? except)
    {
        _pauseExcept = new HashSet<string>(except ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        applyPause();
    }

    public void ResumeAll()
    {
        if (_pauseExcept == null) return;
        _pauseExcept = null;
        applyPause();
    }

    private void applyPause()
    {
        foreach (var bus in _buses)
        {
            var paused = false;
            if (_pauseExcept != null)
            {
                paused = true;
                for (var b = bus; b != null; b = b.Parent >= 0 ? _buses[b.Parent] : null)
                    if (_pauseExcept.Contains(b.Asset.Name)) { paused = false; break; }
            }
            if (paused == bus.Paused) continue;
            bus.Paused = paused;
            if (bus.Handle != AudioNativeMethods.InvalidHandle) AudioNativeMethods.Audio_SetBusPaused(bus.Handle, paused);
        }
    }

    // ---------------------------------------------------------------------
    // メーター
    // ---------------------------------------------------------------------

    /// <summary>エディターのミキサーの窓 : 全部のバスのメーターを動かす (毎フレーム呼ぶ。呼ばれなくなると 30 フレームで止める)</summary>
    public void RequestEditorMeters()
    {
        var was = _editorMeterFrames > 0;
        _editorMeterFrames = 30;
        if (!was) updateMeterSwitches();
    }

    private void updateMeterSwitches()
    {
        var editor = _editorMeterFrames > 0;
        foreach (var bus in _buses)
        {
            var on = editor || Array.IndexOf(_meterHandles, bus.Handle) >= 0 || _codeMeters.Contains(bus.Asset.Name);
            if (on == bus.MeterOn || bus.Handle == AudioNativeMethods.InvalidHandle) continue;
            bus.MeterOn = on;
            AudioNativeMethods.Audio_SetBusMeter(bus.Handle, on);
        }
    }

    /// <summary>全部のバスのメーター (名前 / ピーク / RMS)。C++ を 1 回呼ぶ。メーターが止まっているバスは 0</summary>
    public AudioBusMeter[] ReadMeters()
    {
        var result = new AudioBusMeter[_buses.Count];
        if (_buses.Count == 0) return result;
        var handles = new uint[_buses.Count];
        var meters = new NativeBusMeter[_buses.Count];
        for (int i = 0; i < handles.Length; i++) handles[i] = _buses[i].Handle;
        fixed (uint* h = handles)
        fixed (NativeBusMeter* m = meters)
            AudioNativeMethods.Audio_GetBusMeters(h, (uint)handles.Length, m);
        for (int i = 0; i < result.Length; i++) result[i] = new AudioBusMeter(_buses[i].Asset.Name, meters[i].Peak, meters[i].Rms, finalVolume(_buses[i]));
        return result;
    }

    /// <summary>1 つのバスのメーター (動いていなければ動かして 0 を返す。次のフレームから値が出る)</summary>
    public AudioBusMeter ReadMeter(string bus)
    {
        if (!_byName.TryGetValue(bus ?? "", out var i)) return default;
        var b = _buses[i];
        _codeMeters.Add(b.Asset.Name);
        if (!b.MeterOn)
        {
            b.MeterOn = true;
            AudioNativeMethods.Audio_SetBusMeter(b.Handle, true);
            return new AudioBusMeter(b.Asset.Name, 0, 0, finalVolume(b));
        }
        var handle = b.Handle;
        NativeBusMeter meter;
        AudioNativeMethods.Audio_GetBusMeters(&handle, 1, &meter);
        return new AudioBusMeter(b.Asset.Name, meter.Peak, meter.Rms, finalVolume(b));
    }

    /// <summary>C++ のチャンネル数 (確認用。Reverb を持つバスは 2)</summary>
    public int ChannelsOf(string bus) => _byName.TryGetValue(bus ?? "", out var i) ? (int)AudioNativeMethods.Audio_GetBusChannels(_buses[i].Handle) : 0;
}

/// <summary>バスのメーター (Peak / Rms は 1 = 0 dBFS。Volume = 今の最後の音量)</summary>
public readonly record struct AudioBusMeter(string Bus, float Peak, float Rms, float Volume)
{
    public float PeakDb => Peak > 1e-6f ? 20.0f * MathF.Log10(Peak) : -120.0f;
    public float RmsDb => Rms > 1e-6f ? 20.0f * MathF.Log10(Rms) : -120.0f;
}
