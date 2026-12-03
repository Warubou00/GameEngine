using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine;

// ==========================================================================
// v4.5 (SD5) : 音のイベント (.soundevent.json。UE の Sound Cue / FMOD・Wwise のイベントの小さい版)
//   「どの音を・どう鳴らすか」をまとめたアセット。AudioSource.Event に入れる / Audio.PlayOneShot(ev) / Audio.PlayMusic(ev) で鳴らす
//   - Mode    : Single (最初の 1 つ) / Random (重みで選ぶ。直前の AvoidRepeat 個は選ばない) / Sequence (順番) /
//               Layer (全部同時) / Switch (全体のパラメーター Parameter の値に一番近い SwitchValue の物。Audio.SetParameter)
//   - Entries : 音 (Assets/... のパス) / 重み / 音量 / ピッチ / 遅らせる秒 / Switch の値
//   - 鳴らすたびの揺らぎ : 音量 VolumeMin〜VolumeMax 倍 / ピッチ PitchMin〜PitchMax 倍
//   - Output (バス。空 = AudioSource の Output、それも空なら SFX) / Loop / Priority (-1 = AudioSource の物)
//   - MaxInstances (同時に鳴らす数。0 = 制限なし) + Steal (超えた時 : Oldest = 一番古い物を止める / Quietest = 一番小さい物 / None = 鳴らさない)
//   - Cooldown (前に鳴らしてからこの秒の間は鳴らさない) / FadeIn / FadeOut (Stop の時)
//   - 3D (Audio.PlayOneShot(ev, 位置) の時。AudioSource から鳴らす時は AudioSource の 3D の設定) : MinDistance / MaxDistance / Rolloff
//   同じパスは同じインスタンス (AssetManager.LoadSoundEvent)。値を変えたら Changed() を呼ぶ
//   選び方の状態 (Sequence の位置 / 直前に選んだ物) はインスタンスが持つ (Choose)
// ==========================================================================
public sealed class SoundEvent
{
    public const string Extension = ".soundevent.json";

    public SoundEventMode Mode = SoundEventMode.Random;
    public List<SoundEventEntry> Entries = new();
    /// <summary>Random : 直前に選んだこの数の物は選ばない (選べる物が足りなければ減らす)</summary>
    public int AvoidRepeat = 1;
    /// <summary>Switch : 使う全体のパラメーターの名前 (Audio.SetParameter)</summary>
    public string Parameter = "";
    /// <summary>鳴らすたびの音量の倍率の幅 (Min〜Max の一様な乱数)</summary>
    public float VolumeMin = 1.0f, VolumeMax = 1.0f;
    /// <summary>鳴らすたびのピッチの倍率の幅</summary>
    public float PitchMin = 1.0f, PitchMax = 1.0f;
    /// <summary>出すバス (空 = AudioSource の Output / Audio.PlayOneShot は SFX、PlayMusic は Music)</summary>
    public string Output = "";
    /// <summary>ループする (Stop するまで鳴る。PlayMusic はいつもループ)</summary>
    public bool Loop;
    /// <summary>優先度 (0 が一番高い 〜 256。-1 = AudioSource の Priority / Audio.PlayOneShot は 128)</summary>
    public int Priority = -1;
    /// <summary>同時に鳴らす数 (0 = 制限なし。Layer の音は 1 回で 1 つと数える)</summary>
    public int MaxInstances;
    public SoundEventSteal Steal = SoundEventSteal.Oldest;
    /// <summary>前に鳴らしてからこの秒の間は鳴らさない (0 = いつでも)</summary>
    public float Cooldown;
    /// <summary>鳴らし始めに 0 から大きくする秒 / Stop した時に小さくして止める秒</summary>
    public float FadeIn, FadeOut;
    /// <summary>位置を付けて鳴らす時 (Audio.PlayOneShot(ev, position)) の 3D</summary>
    public float MinDistance = 1.0f, MaxDistance = 50.0f;
    public AudioRolloff Rolloff = AudioRolloff.Inverse;

    /// <summary>アセットのパス (読んだ物 / 保存した物。作っただけの物は null)</summary>
    [JsonIgnore] public string? Path { get; internal set; }
    /// <summary>変わった回数 (Changed / 読み直しで増える)</summary>
    [JsonIgnore] public int Version { get; private set; }

    /// <summary>値を変えた後に呼ぶ (音を読み直す / 選び方の状態を戻す)</summary>
    public void Changed()
    {
        Version++;
        _recent.Clear();
        _sequence = 0;
    }

    // ---------------------------------------------------------------------
    // 選ぶ
    // ---------------------------------------------------------------------
    private readonly List<int> _recent = new();   // Random : 直前に選んだ物 (新しい物が後ろ)
    private int _sequence;
    private static readonly Random s_random = new();
    private Random _random = s_random;

    /// <summary>乱数の種を決める (確認用。同じ種なら同じ順番で選ぶ)</summary>
    public void SetRandomSeed(int seed) => _random = new Random(seed);

    /// <summary>
    /// 鳴らす時と同じ選び方で、次に鳴らす Entry の番号を選ぶ (Sequence の位置 / 直前に選んだ物も進む)。
    /// parameter は Switch の時の値 (Audio.SetParameter の値)。鳴らす物が無ければ空
    /// </summary>
    public int[] Choose(float parameter = 0.0f)
    {
        var count = Entries.Count;
        if (count == 0) return Array.Empty<int>();
        switch (Mode)
        {
            case SoundEventMode.Single:
                return new[] { 0 };
            case SoundEventMode.Layer:
            {
                var all = new int[count];
                for (int i = 0; i < count; i++) all[i] = i;
                return all;
            }
            case SoundEventMode.Sequence:
            {
                var index = _sequence % count;
                _sequence = (index + 1) % count;
                return new[] { index };
            }
            case SoundEventMode.Switch:
            {
                var best = 0;
                var bestDistance = float.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    var d = MathF.Abs(Entries[i].SwitchValue - parameter);
                    if (d < bestDistance) { bestDistance = d; best = i; }
                }
                return new[] { best };
            }
            default:
                return new[] { chooseRandom(count) };
        }
    }

    private int chooseRandom(int count)
    {
        // 直前の物を除く (選べる物が 1 つも残らないなら除く数を減らす)
        var avoid = Math.Clamp(AvoidRepeat, 0, count - 1);
        while (_recent.Count > avoid) _recent.RemoveAt(0);
        var total = 0.0;
        for (int i = 0; i < count; i++) if (!isRecent(i, avoid)) total += Math.Max(0.0f, Entries[i].Weight);
        int chosen = -1;
        if (total > 0.0)
        {
            var r = _random.NextDouble() * total;
            for (int i = 0; i < count; i++)
            {
                if (isRecent(i, avoid)) continue;
                var w = Math.Max(0.0f, Entries[i].Weight);
                if (w <= 0.0f) continue;
                chosen = i;
                if (r < w) break;
                r -= w;
            }
        }
        if (chosen < 0)
        {
            // 重みが全部 0 : 除いた物以外から同じ確率で
            var candidates = Enumerable.Range(0, count).Where(i => !isRecent(i, avoid)).ToList();
            chosen = candidates.Count > 0 ? candidates[_random.Next(candidates.Count)] : _random.Next(count);
        }
        if (avoid > 0)
        {
            _recent.Add(chosen);
            while (_recent.Count > avoid) _recent.RemoveAt(0);
        }
        return chosen;
    }

    private bool isRecent(int index, int avoid)
    {
        if (avoid <= 0) return false;
        for (int k = Math.Max(0, _recent.Count - avoid); k < _recent.Count; k++) if (_recent[k] == index) return true;
        return false;
    }

    /// <summary>鳴らすたびの揺らぎ (音量の倍率 / ピッチの倍率) を 1 回振る</summary>
    public (float Volume, float Pitch) RollVariation()
    {
        static float between(Random random, float a, float b) => a == b ? a : MathF.Min(a, b) + (float)random.NextDouble() * MathF.Abs(b - a);
        return (MathF.Max(0.0f, between(_random, VolumeMin, VolumeMax)), Math.Clamp(between(_random, PitchMin, PitchMax), 0.001f, 4.0f));
    }

    // ---------------------------------------------------------------------
    // 音 (Entries のパス → Sound。AssetManager が読み方を渡す。値が変わったら読み直す)
    // ---------------------------------------------------------------------
    [JsonIgnore] internal Func<string, Sound>? Loader;
    private Sound[] _clips = Array.Empty<Sound>();
    private string[] _clipPaths = Array.Empty<string>();
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Entry の音 (読めない / パスが無ければ無効な Sound)</summary>
    public Sound ClipOf(int entry)
    {
        if ((uint)entry >= (uint)Entries.Count) return default;
        if (_clips.Length != Entries.Count)
        {
            Array.Resize(ref _clips, Entries.Count);
            Array.Resize(ref _clipPaths, Entries.Count);
        }
        var path = Entries[entry].Sound ?? "";
        if (_clipPaths[entry] == path && (_clips[entry].IsValid || path.Length == 0)) return _clips[entry];
        _clipPaths[entry] = path;
        _clips[entry] = default;
        if (path.Length == 0 || Loader == null) return default;
        try { _clips[entry] = Loader(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or DllNotFoundException)
        {
            if (_warned.Add(path)) Console.WriteLine($"[Audio] Sound event {Path ?? "(unsaved)"} : sound not loaded {path} ({ex.Message})");
        }
        return _clips[entry];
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
    public static SoundEvent FromJson(string json, string? path = null)
    {
        var ev = JsonSerializer.Deserialize<SoundEvent>(json, Json) ?? throw new JsonException("The sound event is empty.");
        ev.normalize();
        ev.Path = path;
        return ev;
    }

    /// <summary>同じインスタンスの中身を差し替える (ファイルが変わった時)</summary>
    public void SetJson(string json)
    {
        var o = FromJson(json);
        Mode = o.Mode; Entries = o.Entries; AvoidRepeat = o.AvoidRepeat; Parameter = o.Parameter;
        VolumeMin = o.VolumeMin; VolumeMax = o.VolumeMax; PitchMin = o.PitchMin; PitchMax = o.PitchMax;
        Output = o.Output; Loop = o.Loop; Priority = o.Priority; MaxInstances = o.MaxInstances; Steal = o.Steal;
        Cooldown = o.Cooldown; FadeIn = o.FadeIn; FadeOut = o.FadeOut;
        MinDistance = o.MinDistance; MaxDistance = o.MaxDistance; Rolloff = o.Rolloff;
        Changed();
    }

    /// <summary>写し (パスと音の読み方も)</summary>
    public SoundEvent Clone()
    {
        var copy = FromJson(ToJson(), Path);
        copy.Loader = Loader;
        return copy;
    }

    private void normalize()
    {
        Entries ??= new();
        foreach (var e in Entries) e.Sound ??= "";
        Parameter ??= "";
        Output ??= "";
        if (!float.IsFinite(VolumeMin)) VolumeMin = 1.0f;
        if (!float.IsFinite(VolumeMax)) VolumeMax = 1.0f;
        if (!float.IsFinite(PitchMin)) PitchMin = 1.0f;
        if (!float.IsFinite(PitchMax)) PitchMax = 1.0f;
        MaxInstances = Math.Max(0, MaxInstances);
        AvoidRepeat = Math.Max(0, AvoidRepeat);
        Cooldown = MathF.Max(0.0f, float.IsFinite(Cooldown) ? Cooldown : 0.0f);
        FadeIn = MathF.Max(0.0f, float.IsFinite(FadeIn) ? FadeIn : 0.0f);
        FadeOut = MathF.Max(0.0f, float.IsFinite(FadeOut) ? FadeOut : 0.0f);
    }

    public override string ToString() => Path ?? "(sound event)";
}

/// <summary>音のイベントの 1 つの音</summary>
public sealed class SoundEventEntry
{
    /// <summary>音のパス (Assets/...)</summary>
    public string Sound = "";
    /// <summary>Random の重み (大きいほど選ばれやすい)</summary>
    public float Weight = 1.0f;
    public float Volume = 1.0f;
    public float Pitch = 1.0f;
    /// <summary>鳴らし始めを遅らせる秒 (Layer で少しずらす時など)</summary>
    public float Delay;
    /// <summary>Switch : この値に一番近いパラメーターの時に選ぶ</summary>
    public float SwitchValue;
}

public enum SoundEventMode
{
    Single,     // 最初の 1 つ
    Random,     // 重みで選ぶ (直前の AvoidRepeat 個は選ばない)
    Sequence,   // 順番に
    Layer,      // 全部を同時に
    Switch,     // パラメーターの値で選ぶ
}

public enum SoundEventSteal
{
    Oldest,     // 一番古い物を止めて鳴らす
    Quietest,   // 一番小さい物を止めて鳴らす
    None,       // 鳴らさない
}
