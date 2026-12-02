using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine;

// ==========================================================================
// v4.4 (SD4) : オーディオミキサー (.mixer.json。Unity の AudioMixer / UE の Submix)
//   - Buses     : バスの木 (名前 / 親 / 音量 dB / Mute / Solo / エフェクト)。最初の物が根 (Master)。親の名前が空 = 根の子
//   - Ducking   : 「Trigger のバスが鳴っている間 Target のバスを AmountDb 下げる」(メーターを毎フレーム見る。Attack / Release 秒)
//   - Snapshots : バスごとの音量 / エフェクトの値の組。Audio.TransitionTo("Pause", 0.5f) で時間をかけて移る
//   - ReverbZoneBus : AudioReverbZone が操るバス (その中の最初の Reverb のプリセット / 強さを、聞く位置のゾーンで変える)
//   AudioSource.Output (バスの名前。空 = DefaultBus) の音がそのバスへ出る
//   ProjectSettings の Audio > Audio Mixer で使う物を選ぶ。選んでいない時は CreateDefault (Master > Music / SFX / Voice / UI / Reverb)
//   同じパスは同じインスタンス (AssetManager.LoadAudioMixer)。値を変えたら Changed() を呼ぶ (鳴っている音にすぐ効く)
// ==========================================================================
public sealed class AudioMixer
{
    public const string Extension = ".mixer.json";
    /// <summary>AudioSource.Output が空の時のバス (無ければ根)</summary>
    public const string DefaultBus = "SFX";

    /// <summary>バス (最初の物が根)</summary>
    public List<AudioBus> Buses = new();
    public List<AudioDucking> Ducking = new();
    public List<AudioSnapshot> Snapshots = new();
    /// <summary>AudioReverbZone が操るバスの名前 (その中の最初の Reverb のエフェクト)</summary>
    public string ReverbZoneBus = "Reverb";

    /// <summary>アセットのパス (読んだ物 / 保存した物。作っただけの物は null)</summary>
    [JsonIgnore] public string? Path { get; internal set; }
    /// <summary>変わった回数 (Changed / 読み直しで増える。実行中のミキサーがバスを作り直す / 値を送り直す)</summary>
    [JsonIgnore] public int Version { get; private set; }

    /// <summary>値を変えた後に呼ぶ (鳴っている音にすぐ効く)</summary>
    public void Changed() => Version++;

    public AudioBus? Find(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var bus in Buses) if (string.Equals(bus.Name, name, StringComparison.OrdinalIgnoreCase)) return bus;
        return null;
    }

    public AudioSnapshot? FindSnapshot(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var s in Snapshots) if (string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }

    /// <summary>根 (Buses[0])</summary>
    [JsonIgnore] public AudioBus? Root => Buses.Count > 0 ? Buses[0] : null;

    /// <summary>バスの親 (根は null。名前の無い親 / 見つからない親は根)</summary>
    public AudioBus? ParentOf(AudioBus bus)
    {
        if (Buses.Count == 0 || ReferenceEquals(bus, Buses[0])) return null;
        var parent = Find(bus.Parent);
        return parent == null || ReferenceEquals(parent, bus) ? Buses[0] : parent;
    }

    /// <summary>a が b の祖先か (a == b も true)</summary>
    public bool IsAncestorOf(AudioBus a, AudioBus b)
    {
        var guard = Buses.Count + 1;
        for (var bus = b; bus != null && guard-- > 0; bus = ParentOf(bus))
        {
            if (ReferenceEquals(bus, a)) return true;
        }
        return false;
    }

    /// <summary>親が先に来る順 (作る順)。循環や見つからない親は根の子にする</summary>
    public List<AudioBus> InTreeOrder()
    {
        var order = new List<AudioBus>();
        if (Buses.Count == 0) return order;
        var placed = new HashSet<AudioBus>(ReferenceEqualityComparer.Instance) { Buses[0] };
        order.Add(Buses[0]);
        for (int pass = 0; pass < Buses.Count && order.Count < Buses.Count; pass++)
        {
            foreach (var bus in Buses)
            {
                if (placed.Contains(bus)) continue;
                var parent = ParentOf(bus)!;
                if (!placed.Contains(parent)) continue;
                placed.Add(bus);
                order.Add(bus);
            }
        }
        foreach (var bus in Buses) if (placed.Add(bus)) order.Add(bus);   // 循環 : 根の子として
        return order;
    }

    /// <summary>既定のミキサー (Master > Music / SFX / Voice / UI / Reverb (Generic のリバーブ))</summary>
    public static AudioMixer CreateDefault()
    {
        var mixer = new AudioMixer();
        mixer.Buses.Add(new AudioBus { Name = "Master" });
        mixer.Buses.Add(new AudioBus { Name = "Music", Parent = "Master" });
        mixer.Buses.Add(new AudioBus { Name = "SFX",   Parent = "Master" });
        mixer.Buses.Add(new AudioBus { Name = "Voice", Parent = "Master" });
        mixer.Buses.Add(new AudioBus { Name = "UI",    Parent = "Master" });
        var reverb = new AudioBus { Name = "Reverb", Parent = "Master" };
        reverb.Effects.Add(AudioEffect.Create(AudioEffectType.Reverb));
        mixer.Buses.Add(reverb);
        return mixer;
    }

    // ---------------------------------------------------------------------
    // JSON
    // ---------------------------------------------------------------------
    internal static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json).Replace("\n", "\r\n").Replace("\r\r\n", "\r\n") + "\r\n";

    /// <summary>JSON から作る (読めなければ JsonException)</summary>
    public static AudioMixer FromJson(string json, string? path = null)
    {
        var mixer = JsonSerializer.Deserialize<AudioMixer>(json, Json) ?? throw new JsonException("The mixer is empty.");
        mixer.normalize();
        mixer.Path = path;
        return mixer;
    }

    /// <summary>同じインスタンスの中身を差し替える (ファイルが変わった / 再生を止めて戻す)</summary>
    public void SetJson(string json)
    {
        var other = FromJson(json);
        Buses = other.Buses;
        Ducking = other.Ducking;
        Snapshots = other.Snapshots;
        ReverbZoneBus = other.ReverbZoneBus;
        Changed();
    }

    public AudioMixer Clone()
    {
        var copy = FromJson(ToJson(), Path);
        return copy;
    }

    // 足りない物を埋める (古い / 手で書いたファイル)
    private void normalize()
    {
        Buses ??= new();
        Ducking ??= new();
        Snapshots ??= new();
        ReverbZoneBus ??= "";
        if (Buses.Count == 0) Buses.Add(new AudioBus { Name = "Master" });
        foreach (var bus in Buses)
        {
            bus.Name ??= "";
            bus.Parent ??= "";
            bus.Effects ??= new();
            foreach (var e in bus.Effects) e.Normalize();
        }
        foreach (var d in Ducking) { d.Trigger ??= ""; d.Target ??= ""; }
        foreach (var s in Snapshots)
        {
            s.Name ??= "";
            s.Buses ??= new();
            foreach (var b in s.Buses) { b.Bus ??= ""; b.Effects ??= new(); }
        }
    }
}

// ==========================================================================
// バス
// ==========================================================================
public sealed class AudioBus
{
    public string Name = "";
    /// <summary>親のバスの名前 (根は空。空 / 見つからない = 根の子)</summary>
    public string Parent = "";
    /// <summary>音量 (dB。0 = そのまま、-80 以下 = 無音)</summary>
    public float VolumeDb;
    public bool Mute;
    /// <summary>Solo のバス (とその親 / 子) だけ鳴らす (どれかが Solo の時)</summary>
    public bool Solo;
    public List<AudioEffect> Effects = new();

    public override string ToString() => Name;
}

/// <summary>エフェクトの種類 (C++ の Audio::EffectType と同じ番号)</summary>
public enum AudioEffectType : uint
{
    None = 0,
    /// <summary>リバーブ (XAudio2。I3DL2 のプリセット)。このバスはステレオになる</summary>
    Reverb = 1,
    /// <summary>4 帯のイコライザー (XAPOFX FXEQ)</summary>
    EQ = 2,
    /// <summary>2 次のローパス (自前)</summary>
    LowPass = 3,
    /// <summary>2 次のハイパス (自前)</summary>
    HighPass = 4,
    /// <summary>エコー (XAPOFX FXEcho)</summary>
    Echo = 5,
    /// <summary>リミッター (XAPOFX FXMasteringLimiter)</summary>
    Limiter = 6,
    /// <summary>コンプレッサー (自前)</summary>
    Compressor = 7,
}

/// <summary>リバーブのプリセット (I3DL2。C++ の並びと同じ)</summary>
public enum ReverbPreset
{
    Default, Generic, PaddedCell, Room, Bathroom, LivingRoom, StoneRoom, Auditorium, ConcertHall, Cave, Arena, Hangar,
    CarpetedHallway, Hallway, StoneCorridor, Alley, Forest, City, Mountains, Quarry, Plain, ParkingLot, SewerPipe, Underwater,
    SmallRoom, MediumRoom, LargeRoom, MediumHall, LargeHall, Plate,
}

/// <summary>エフェクトの値の説明 (エディターの表示 / 範囲)</summary>
public readonly record struct AudioEffectParam(string Name, float Min, float Max, float Default, string Format = "%.2f", bool Integer = false);

// ==========================================================================
// エフェクト (値は種類ごとに決まった並び。AudioEffect.ParamsOf を見る)
// ==========================================================================
public sealed class AudioEffect
{
    public const int MaxParams = 14;

    public AudioEffectType Type;
    public bool Enabled = true;
    public float[] Params = Array.Empty<float>();

    public static AudioEffect Create(AudioEffectType type)
    {
        var info = ParamsOf(type);
        var e = new AudioEffect { Type = type, Params = new float[info.Length] };
        for (int i = 0; i < info.Length; i++) e.Params[i] = info[i].Default;
        return e;
    }

    public float Get(int index) => (uint)index < (uint)Params.Length ? Params[index] : ParamsOf(Type) is var p && (uint)index < (uint)p.Length ? p[index].Default : 0.0f;

    public AudioEffect Clone() => new() { Type = Type, Enabled = Enabled, Params = (float[])Params.Clone() };

    // 数が足りない / 多い物を直す
    internal void Normalize()
    {
        var info = ParamsOf(Type);
        Params ??= Array.Empty<float>();
        if (Params.Length == info.Length) return;
        var fixedParams = new float[info.Length];
        for (int i = 0; i < info.Length; i++) fixedParams[i] = i < Params.Length && float.IsFinite(Params[i]) ? Params[i] : info[i].Default;
        Params = fixedParams;
    }

    /// <summary>リバーブのプリセット (Reverb の時)</summary>
    public ReverbPreset Preset
    {
        get => (ReverbPreset)Math.Clamp((int)Get(0), 0, (int)ReverbPreset.Plate);
        set { if (Type == AudioEffectType.Reverb && Params.Length > 0) Params[0] = (int)value; }
    }

    private static readonly AudioEffectParam[] s_reverb =
    {
        new("Preset", 0, (int)ReverbPreset.Plate, (int)ReverbPreset.Generic, "%.0f", true),
        new("Wet/Dry (%)", 0, 100, 100, "%.0f"),
    };
    private static readonly AudioEffectParam[] s_eq =
    {
        new("Band 1 Hz", 20, 20000, 100, "%.0f"),   new("Band 1 dB", -18, 18, 0, "%.1f"), new("Band 1 Width", 0.1f, 2, 1),
        new("Band 2 Hz", 20, 20000, 800, "%.0f"),   new("Band 2 dB", -18, 18, 0, "%.1f"), new("Band 2 Width", 0.1f, 2, 1),
        new("Band 3 Hz", 20, 20000, 2000, "%.0f"),  new("Band 3 dB", -18, 18, 0, "%.1f"), new("Band 3 Width", 0.1f, 2, 1),
        new("Band 4 Hz", 20, 20000, 10000, "%.0f"), new("Band 4 dB", -18, 18, 0, "%.1f"), new("Band 4 Width", 0.1f, 2, 1),
    };
    private static readonly AudioEffectParam[] s_lowPass  = { new("Frequency (Hz)", 20, 20000, 5000, "%.0f"), new("Q", 0.1f, 10, 0.7071f) };
    private static readonly AudioEffectParam[] s_highPass = { new("Frequency (Hz)", 20, 20000, 200, "%.0f"),  new("Q", 0.1f, 10, 0.7071f) };
    private static readonly AudioEffectParam[] s_echo =
    {
        new("Wet/Dry", 0, 1, 0.5f), new("Feedback", 0, 1, 0.5f), new("Delay (ms)", 1, 2000, 500, "%.0f"),
    };
    private static readonly AudioEffectParam[] s_limiter = { new("Release", 1, 20, 6, "%.0f", true), new("Loudness", 1, 1800, 1000, "%.0f", true) };
    private static readonly AudioEffectParam[] s_compressor =
    {
        new("Threshold (dB)", -60, 0, -20, "%.1f"), new("Ratio", 1, 50, 4, "%.1f"), new("Attack (ms)", 0.1f, 1000, 10, "%.1f"),
        new("Release (ms)", 1, 5000, 100, "%.0f"), new("Makeup (dB)", -24, 24, 0, "%.1f"),
    };

    /// <summary>種類ごとの値の並び</summary>
    public static AudioEffectParam[] ParamsOf(AudioEffectType type) => type switch
    {
        AudioEffectType.Reverb     => s_reverb,
        AudioEffectType.EQ         => s_eq,
        AudioEffectType.LowPass    => s_lowPass,
        AudioEffectType.HighPass   => s_highPass,
        AudioEffectType.Echo       => s_echo,
        AudioEffectType.Limiter    => s_limiter,
        AudioEffectType.Compressor => s_compressor,
        _ => Array.Empty<AudioEffectParam>(),
    };

    public override string ToString() => Type == AudioEffectType.Reverb ? $"Reverb ({Preset})" : Type.ToString();
}

// ==========================================================================
// ダッキング (Trigger のバスのメーターが ThresholdDb を超えている間、Target のバスを AmountDb 下げる)
// ==========================================================================
public sealed class AudioDucking
{
    public string Trigger = "Voice";
    public string Target = "Music";
    /// <summary>下げる量 (dB。負の値)</summary>
    public float AmountDb = -8.0f;
    /// <summary>Trigger のバスがこれより大きい (RMS の dB) 時に下げる</summary>
    public float ThresholdDb = -40.0f;
    /// <summary>下げきるまでの秒</summary>
    public float Attack = 0.05f;
    /// <summary>戻るまでの秒</summary>
    public float Release = 0.5f;
}

// ==========================================================================
// スナップショット (バスごとの音量 / エフェクトの値。載っていないバスはミキサーの値のまま)
// ==========================================================================
public sealed class AudioSnapshot
{
    public string Name = "";
    public List<AudioSnapshotBus> Buses = new();

    public AudioSnapshotBus? Find(string bus)
    {
        foreach (var b in Buses) if (string.Equals(b.Bus, bus, StringComparison.OrdinalIgnoreCase)) return b;
        return null;
    }

    /// <summary>ミキサーの今の値 (Buses の音量 / エフェクト) から作る</summary>
    public static AudioSnapshot Capture(AudioMixer mixer, string name)
    {
        var s = new AudioSnapshot { Name = name };
        foreach (var bus in mixer.Buses)
            s.Buses.Add(new AudioSnapshotBus { Bus = bus.Name, VolumeDb = bus.VolumeDb, Effects = bus.Effects.Select(e => (float[])e.Params.Clone()).ToList() });
        return s;
    }
}

public sealed class AudioSnapshotBus
{
    public string Bus = "";
    public float VolumeDb;
    /// <summary>エフェクトの値 (バスの Effects と同じ順。足りない所はミキサーの値)</summary>
    public List<float[]> Effects = new();
}
