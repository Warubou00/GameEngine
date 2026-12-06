using System.Numerics;

namespace GameEngine;

// ==========================================================================
// カットシーン (v3.1 CS1。.cutscene.json。Unity の Timeline / UE の Sequencer に当たる)
//   シーンの物 (役 = Binding) を、時間に沿ってトラックで動かす。再生は CutscenePlayer + CutsceneSystem
//
//   Cutscene
//     FrameRate (キーを置く刻み) / Length (長さ。フレームの数) / Wrap (Once / Loop)
//     Bindings[] : 役 = 「誰を動かすか」。名前 + 種類 (Scene = シーンの物 (Guid / 名前) / Runtime = 再生する時にスクリプトで Bind する物)
//                  役の下に Tracks (Transform / Property / Activation / Event / Animation / Audio)
//     Tracks[]   : 全体のトラック (役の無い物 : Event / Audio / CameraCut)
//   時間はフレームの番号 (int) で持つ (秒で持つと誤差でキーがずれる)。評価はフレームの途中 (float) でもできる
//   キーの間 : Constant (次のキーまで同じ値) / Linear (直線) / Cubic (接線つきの 3 次 = Hermite) / Auto (前後のキーから接線を作る。端は平ら)
//   同じパスは同じインスタンス (AssetManager)。読み直すと中身を差し替えて Version が上がる (再生中の物は結び直す)
//   アセットのパス (アニメ / 音) は文字のまま持つ (JSON / 将来の bin が AssetManager 無しで読めるように。使う時に CutsceneSystem が読む)
// ==========================================================================

/// <summary>キーから次のキーまでの補い方</summary>
public enum CutsceneInterpolation : byte
{
    /// <summary>次のキーまで同じ値</summary>
    Constant,
    /// <summary>直線</summary>
    Linear,
    /// <summary>接線 (InTangent / OutTangent) つきの 3 次の曲線</summary>
    Cubic,
    /// <summary>前後のキーから接線を作る 3 次の曲線 (端のキーは平ら)</summary>
    Auto,
}

/// <summary>終わりまで行った時の動き</summary>
public enum CutsceneWrapMode : byte
{
    /// <summary>最後で止まる (OnCutsceneFinished。値は最後のまま。RestoreOnStop なら元に戻す)</summary>
    Once,
    /// <summary>最初に戻って繰り返す</summary>
    Loop,
}

/// <summary>役の結び方</summary>
public enum CutsceneBindingKind : byte
{
    /// <summary>シーンの物 (SceneObject の Guid、無ければ ObjectName で探す)。CutscenePlayer の Bindings で差し替えられる</summary>
    Scene,
    /// <summary>再生する時にスクリプトで渡す物 (CutscenePlayer.Bind / Inspector の Bindings)</summary>
    Runtime,
    /// <summary>v3.4 : 再生している間だけプレハブ (Prefab) から出す物 (止める / 終わると消す)。CutscenePlayer の Bindings で差し替えると、出さずにその物を使う</summary>
    Spawn,
}

public enum CutsceneTrackKind : byte { Transform, Property, Activation, Event, Animation, Audio, CameraCut, SubCutscene, SpriteAnimation, Fade, Subtitle, Vfx }   // v3.4 : 後ろに足す / v5.7 : Vfx

/// <summary>Property トラックの値の型</summary>
public enum CutscenePropertyType : byte { Float, Int, Bool, Vector2, Vector3, Vector4 }

/// <summary>曲線のキー (Frame は整数のフレーム。接線は 1 フレームあたりの値の変わり方)</summary>
public struct CutsceneCurveKey
{
    public int Frame;
    public float Value;
    public CutsceneInterpolation Interpolation;
    public float InTangent;
    public float OutTangent;

    public CutsceneCurveKey(int frame, float value, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto, float inTangent = 0, float outTangent = 0)
    {
        Frame = frame; Value = value; Interpolation = interpolation; InTangent = inTangent; OutTangent = outTangent;
    }

    public override readonly string ToString() => $"[{Frame}] {Value} {Interpolation}";
}

/// <summary>
/// 数 1 つの曲線 (キーはフレームの順)。Vector3 などはチャンネル (曲線) を並べて作る (Unity / UE と同じ)
/// 評価 : 前の評価のキーの番号を覚えておくと (cursor)、普通に進む時は探さずに済む (Seek の時だけ二分探索)
/// </summary>
public sealed class CutsceneCurve
{
    private CutsceneCurveKey[] _keys = Array.Empty<CutsceneCurveKey>();
    private int _count;
    // 評価用に並べ直した物 (キーが変わった時に作り直す)。Auto の接線も入れておき、評価は 1 つの配列だけを読む
    //   以前はキー / Auto の入る接線 / 出る接線の 3 つの配列を読んでいて、エディターの中 (毎フレームのキャッシュが冷えている) で 1000 本が 0.6 ms かかった
    private struct Segment
    {
        public float Frame, Value, In, Out;
        public CutsceneInterpolation Interpolation;
    }
    private Segment[] _segments = Array.Empty<Segment>();
    private bool _dirty = true;

    public int Count => _count;
    public bool IsEmpty => _count == 0;
    public ReadOnlySpan<CutsceneCurveKey> Keys => new(_keys, 0, _count);
    public CutsceneCurveKey this[int index] => (uint)index < (uint)_count ? _keys[index] : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>キーを置く (同じフレームのキーは置き換える)</summary>
    public CutsceneCurve AddKey(int frame, float value, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto) =>
        AddKey(new CutsceneCurveKey(frame, value, interpolation));

    public CutsceneCurve AddKey(CutsceneCurveKey key)
    {
        int i = find(key.Frame);
        if (i < _count && _keys[i].Frame == key.Frame) { _keys[i] = key; _dirty = true; return this; }
        if (_count == _keys.Length) Array.Resize(ref _keys, Math.Max(4, _count * 2));
        Array.Copy(_keys, i, _keys, i + 1, _count - i);
        _keys[i] = key;
        _count++;
        _dirty = true;
        return this;
    }

    /// <summary>そのフレームのキーを消す (無ければ false)</summary>
    public bool RemoveKey(int frame)
    {
        int i = find(frame);
        if (i >= _count || _keys[i].Frame != frame) return false;
        Array.Copy(_keys, i + 1, _keys, i, _count - i - 1);
        _count--;
        _dirty = true;
        return true;
    }

    /// <summary>i 番のキーを書き換える (フレームを変えた時は並べ直す)</summary>
    public void SetKey(int index, CutsceneCurveKey key)
    {
        if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
        if (_keys[index].Frame == key.Frame) { _keys[index] = key; _dirty = true; return; }
        Array.Copy(_keys, index + 1, _keys, index, _count - index - 1);
        _count--;
        AddKey(key);
    }

    public void Clear() { _count = 0; _dirty = true; }

    /// <summary>最後のキーのフレーム (キーが無ければ -1)</summary>
    public int LastFrame => _count > 0 ? _keys[_count - 1].Frame : -1;

    /// <summary>フレーム (途中でもよい) の値。キーが無ければ fallback</summary>
    public float Evaluate(float frame, float fallback = 0)
    {
        int cursor = -1;
        return Evaluate(frame, ref cursor, fallback);
    }

    /// <summary>cursor (前に使ったキーの番号。最初は -1) を使って評価する (普通に進む / 戻る時は探さない)</summary>
    // AggressiveOptimization : 最初から最適化して JIT する。エディターは新しいメソッドの JIT が絶えず起きるので、
    //   ループの無い小さなメソッドが軽い JIT のまま残り、1000 本で数倍遅かった (回転の計算 21 ns → 293 ns)
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    public float Evaluate(float frame, ref int cursor, float fallback = 0)
    {
        int n = _count;
        if (n == 0) return fallback;
        if (_dirty) rebuild();
        var keys = _segments;
        if (n == 1 || frame <= keys[0].Frame) { cursor = 0; return keys[0].Value; }
        if (frame >= keys[n - 1].Frame) { cursor = n - 1; return keys[n - 1].Value; }
        // keys[i].Frame <= frame < keys[i + 1].Frame の i
        int i = cursor;
        if ((uint)i >= (uint)(n - 1) || frame < keys[i].Frame || frame >= keys[i + 1].Frame)
        {
            if ((uint)(i + 1) < (uint)(n - 1) && frame >= keys[i + 1].Frame && frame < keys[i + 2].Frame) i++;
            else
            {
                int lo = 0, hi = n - 2;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) >> 1;
                    if (keys[mid].Frame <= frame) lo = mid; else hi = mid - 1;
                }
                i = lo;
            }
        }
        cursor = i;
        ref readonly var a = ref keys[i];
        ref readonly var b = ref keys[i + 1];
        switch (a.Interpolation)
        {
        case CutsceneInterpolation.Constant: return a.Value;
        case CutsceneInterpolation.Linear:
        {
            var t = (frame - a.Frame) / (b.Frame - a.Frame);
            return a.Value + (b.Value - a.Value) * t;
        }
        default:
        {
            float span = b.Frame - a.Frame;
            var t = (frame - a.Frame) / span;
            var m0 = a.Out * span;
            var m1 = b.In * span;
            float t2 = t * t, t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * a.Value + (t3 - 2 * t2 + t) * m0 + (-2 * t3 + 3 * t2) * b.Value + (t3 - t2) * m1;
        }
        }
    }

    // 評価用の配列を作る。Auto の接線 : 前後のキーを結ぶ傾き (Catmull-Rom)。端のキー / 山 / 谷になる所は平ら (行き過ぎないように)
    private void rebuild()
    {
        if (_segments.Length < _count) _segments = new Segment[_keys.Length];
        for (int i = 0; i < _count; i++)
        {
            ref readonly var k = ref _keys[i];
            float inT = k.InTangent, outT = k.OutTangent;
            if (k.Interpolation == CutsceneInterpolation.Auto)
            {
                float slope = 0;
                if (i > 0 && i < _count - 1)
                {
                    var prev = _keys[i - 1];
                    var next = _keys[i + 1];
                    if ((k.Value - prev.Value) * (next.Value - k.Value) > 0) slope = (next.Value - prev.Value) / (next.Frame - prev.Frame);
                }
                inT = outT = slope;
            }
            _segments[i] = new Segment { Frame = k.Frame, Value = k.Value, In = inT, Out = outT, Interpolation = k.Interpolation };
        }
        _dirty = false;
    }

    // frame 以上の最初のキーの番号
    private int find(int frame)
    {
        int lo = 0, hi = _count;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_keys[mid].Frame < frame) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    public CutsceneCurve Clone()
    {
        var c = new CutsceneCurve();
        for (int i = 0; i < _count; i++) c.AddKey(_keys[i]);
        return c;
    }
}

/// <summary>区間 (Start 以上 End 未満のフレーム)</summary>
public class CutsceneSection
{
    public int Start;
    public int End;

    public bool Contains(float frame) => frame >= Start && frame < End;
    public int Length => End - Start;
}

/// <summary>Animation トラックの区間 : AnimationClip (.anm.fbx) を Animator で見せる</summary>
public sealed class CutsceneAnimationSection : CutsceneSection
{
    /// <summary>アニメーションのパス (Assets/...anm.fbx)</summary>
    public string Clip = "";
    /// <summary>区間の始まりで見せる Clip の時間 (秒)</summary>
    public float ClipStart;
    public float Speed = 1;
    /// <summary>Clip の終わりで最初に戻る (false なら最後の姿勢のまま)</summary>
    public bool Loop = true;
}

/// <summary>Audio トラックの区間 : 区間の中にいる間、区間の中の位置から音を鳴らす (出た時に止める)</summary>
public sealed class CutsceneAudioSection : CutsceneSection
{
    /// <summary>音のパス (Assets/...wav)</summary>
    public string Sound = "";
    public float Volume = 1;
    /// <summary>v4.2 : 役 (トラックの結び付いた物) の位置で 3D に鳴らす (全体のトラック / Transform の無い役では 2D)。ドップラーは無し</summary>
    public bool Spatial;
    /// <summary>v4.2 : 3D の時、ここまでは減衰しない / ここで 0 (Linear)</summary>
    public float MinDistance = 2;
    public float MaxDistance = 30;
    /// <summary>v4.6 : 区間の始まりで鳴らす、音の中の位置 (秒。音の頭を飛ばす)</summary>
    public float Offset;
    /// <summary>v4.6 : 区間の始まり / 終わりで大きく / 小さくする時間 (秒)</summary>
    public float FadeIn, FadeOut;
    /// <summary>v4.6 : 音量の曲線 (区間の始まりからのフレーム。空なら 1)。Volume / フェードに掛かる</summary>
    public readonly CutsceneCurve VolumeCurve = new();
    /// <summary>v4.6 : 出力のバス (空 = ミキサーの既定 (SFX))</summary>
    public string Output = "";
    /// <summary>v4.6 : 音のイベント (Assets/...soundevent.json)。入れると Sound の代わりに、区間に入るたびにイベントで選んだ音 (と揺らぎ) を鳴らす (Layer は最初の 1 つ)</summary>
    public string Event = "";

    /// <summary>v4.6 : SD5 までの値だけか (Offset / Fade / 曲線 / Output / Event が既定)</summary>
    public bool IsBasic => Offset == 0 && FadeIn == 0 && FadeOut == 0 && VolumeCurve.IsEmpty && string.IsNullOrEmpty(Output) && string.IsNullOrEmpty(Event);

    /// <summary>v4.6 : 区間の中のフレームでの音量の倍率 (Volume × フェード × 曲線)</summary>
    public float GainAt(float frame, float frameRate)
    {
        var gain = Volume;
        var rate = Math.Max(frameRate, 0.001f);
        if (FadeIn > 0) gain *= Math.Clamp((frame - Start) / rate / FadeIn, 0, 1);
        if (FadeOut > 0) gain *= Math.Clamp((End - frame) / rate / FadeOut, 0, 1);
        if (!VolumeCurve.IsEmpty) gain *= Math.Max(0, VolumeCurve.Evaluate(frame - Start, 1));
        return Math.Max(0, gain);
    }
}

/// <summary>CameraCut トラックの区間 : この間はその役のカメラで写す</summary>
public sealed class CutsceneCameraSection : CutsceneSection
{
    /// <summary>カメラ (Camera を持つ物) の役の名前</summary>
    public string Camera = "";
}

/// <summary>v3.4 : SubCutscene トラックの区間 : 別のカットシーン (ショット) をこの時間に流す</summary>
public sealed class CutsceneSubSection : CutsceneSection
{
    /// <summary>カットシーンのパス (Assets/...cutscene.json)</summary>
    public string Cutscene = "";
    /// <summary>区間の始まりで見せる、そのカットシーンの時間 (秒)</summary>
    public float StartTime;
    public float Speed = 1;
}

/// <summary>v3.4 : SpriteAnimation トラックの区間 : 役の SpriteAnimator でスプライトのアニメーションを見せる</summary>
public sealed class CutsceneSpriteSection : CutsceneSection
{
    /// <summary>スプライトのアニメーションのパス (Assets/...spriteanim.json)</summary>
    public string Animation = "";
    public float StartTime;
    public float Speed = 1;
}

/// <summary>v5.7 VX7 : Vfx トラックの区間 : 役の VisualEffect を区間の間だけ出す。区間の中の時間 (StartTime + 経過 × Speed) に Seek するので、
/// 途中から始めても / 時間を戻しても同じ見た目になる (Seek は 1/30 秒ごとに GPU で進め直す。20 秒まで)</summary>
public sealed class CutsceneVfxSection : CutsceneSection
{
    /// <summary>区間の始まりでのエフェクトの時間 (秒)</summary>
    public float StartTime;
    public float Speed = 1;
    /// <summary>乱数の種 (0 なら VisualEffect の Seed、それも 0 なら区間の始まりのフレームから決める)</summary>
    public int Seed;
}

/// <summary>v3.4 : Subtitle トラックの区間 : 字幕 (画面の下に出す文字)</summary>
public sealed class CutsceneSubtitleSection : CutsceneSection
{
    public string Text = "";
}

/// <summary>Event トラックのキー</summary>
public sealed class CutsceneEventKey
{
    public int Frame;
    public string Name = "";
    public string Argument = "";
}

/// <summary>トラック (役の下 / 全体)</summary>
public abstract class CutsceneTrack
{
    public string Name = "";
    /// <summary>鳴らさない / 動かさない</summary>
    public bool Muted;
    public abstract CutsceneTrackKind Kind { get; }
    /// <summary>使っている最後のフレーム (長さを決める時に使う)</summary>
    public abstract int LastFrame { get; }
    internal static int lastOf(IEnumerable<CutsceneSection> sections) => sections.Select(s => s.End).DefaultIfEmpty(-1).Max();
}

/// <summary>位置 / 回転 (オイラー角。度。X = ピッチ / Y = ヨー / Z = ロール) / 大きさ。空の曲線は動かさない (元の値)</summary>
public sealed class CutsceneTransformTrack : CutsceneTrack
{
    public readonly CutsceneCurve[] Position = { new(), new(), new() };
    public readonly CutsceneCurve[] Rotation = { new(), new(), new() };
    public readonly CutsceneCurve[] Scale = { new(), new(), new() };
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Transform;
    public override int LastFrame => Position.Concat(Rotation).Concat(Scale).Max(c => c.LastFrame);

    public CutsceneTransformTrack AddPositionKey(int frame, Vector3 value, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto)
    {
        Position[0].AddKey(frame, value.X, interpolation); Position[1].AddKey(frame, value.Y, interpolation); Position[2].AddKey(frame, value.Z, interpolation);
        return this;
    }

    /// <summary>回転のキー (オイラー角。度)。360 度を超えて回す時はこちら</summary>
    public CutsceneTransformTrack AddRotationKey(int frame, Vector3 eulerDegrees, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto)
    {
        Rotation[0].AddKey(frame, eulerDegrees.X, interpolation); Rotation[1].AddKey(frame, eulerDegrees.Y, interpolation); Rotation[2].AddKey(frame, eulerDegrees.Z, interpolation);
        return this;
    }

    public CutsceneTransformTrack AddRotationKey(int frame, Quaternion rotation, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto) =>
        AddRotationKey(frame, CutsceneMath.ToEulerDegrees(rotation), interpolation);

    public CutsceneTransformTrack AddScaleKey(int frame, Vector3 value, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto)
    {
        Scale[0].AddKey(frame, value.X, interpolation); Scale[1].AddKey(frame, value.Y, interpolation); Scale[2].AddKey(frame, value.Z, interpolation);
        return this;
    }

    public bool HasPosition => !Position[0].IsEmpty || !Position[1].IsEmpty || !Position[2].IsEmpty;
    public bool HasRotation => !Rotation[0].IsEmpty || !Rotation[1].IsEmpty || !Rotation[2].IsEmpty;
    public bool HasScale => !Scale[0].IsEmpty || !Scale[1].IsEmpty || !Scale[2].IsEmpty;
}

/// <summary>
/// コンポーネントのフィールドを動かす ("GameEngine.Light" の "Intensity" など)。チャンネルの数は値の型で決まる (Vector3 = 3)。
/// Bool / Int は Constant で補う (Bool は 0.5 以上で true)
/// </summary>
public sealed class CutscenePropertyTrack : CutsceneTrack
{
    /// <summary>コンポーネントの型の名前 (FullName。保存に使う名前と同じ)</summary>
    public string Component = "";
    /// <summary>フィールドの名前 (public なフィールド)</summary>
    public string Field = "";
    public CutscenePropertyType ValueType;
    public CutsceneCurve[] Channels = { new() };
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Property;
    public override int LastFrame => Channels.Max(c => c.LastFrame);

    public static int ChannelCount(CutscenePropertyType type) => type switch
    {
        CutscenePropertyType.Vector2 => 2,
        CutscenePropertyType.Vector3 => 3,
        CutscenePropertyType.Vector4 => 4,
        _ => 1,
    };

    /// <summary>フィールドの型 → 値の型 (動かせない型は null)</summary>
    public static CutscenePropertyType? TypeOf(Type type) =>
        type == typeof(float) || type == typeof(double) ? CutscenePropertyType.Float :
        type == typeof(int) || type == typeof(uint) || type.IsEnum ? CutscenePropertyType.Int :
        type == typeof(bool) ? CutscenePropertyType.Bool :
        type == typeof(Vector2) ? CutscenePropertyType.Vector2 :
        type == typeof(Vector3) ? CutscenePropertyType.Vector3 :
        type == typeof(Vector4) ? CutscenePropertyType.Vector4 : null;

    /// <summary>チャンネルの数を値の型に合わせる (足りない分は空の曲線)</summary>
    internal void FitChannels()
    {
        var n = ChannelCount(ValueType);
        if (Channels.Length == n) return;
        var channels = new CutsceneCurve[n];
        for (int i = 0; i < n; i++) channels[i] = i < Channels.Length ? Channels[i] : new CutsceneCurve();
        Channels = channels;
    }

    public CutscenePropertyTrack AddKey(int frame, float value, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto)
    {
        Channels[0].AddKey(frame, value, defaultInterpolation(interpolation));
        return this;
    }

    public CutscenePropertyTrack AddKey(int frame, bool value) => AddKey(frame, value ? 1 : 0, CutsceneInterpolation.Constant);

    public CutscenePropertyTrack AddKey(int frame, Vector2 value, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto) => addKey(frame, interpolation, value.X, value.Y);
    public CutscenePropertyTrack AddKey(int frame, Vector3 value, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto) => addKey(frame, interpolation, value.X, value.Y, value.Z);
    public CutscenePropertyTrack AddKey(int frame, Vector4 value, CutsceneInterpolation interpolation = CutsceneInterpolation.Auto) => addKey(frame, interpolation, value.X, value.Y, value.Z, value.W);

    private CutscenePropertyTrack addKey(int frame, CutsceneInterpolation interpolation, params float[] values)
    {
        for (int i = 0; i < Math.Min(values.Length, Channels.Length); i++) Channels[i].AddKey(frame, values[i], defaultInterpolation(interpolation));
        return this;
    }

    private CutsceneInterpolation defaultInterpolation(CutsceneInterpolation interpolation) =>
        ValueType is CutscenePropertyType.Bool or CutscenePropertyType.Int ? CutsceneInterpolation.Constant : interpolation;
}

/// <summary>区間の間だけ物を有効にする (区間の外は無効)</summary>
public sealed class CutsceneActivationTrack : CutsceneTrack
{
    public readonly List<CutsceneSection> Sections = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Activation;
    public override int LastFrame => lastOf(Sections);
    public CutsceneActivationTrack AddSection(int start, int end) { Sections.Add(new CutsceneSection { Start = start, End = end }); return this; }
}

/// <summary>時間に名前を置く (役のトラックは役の物へ、全体のトラックは CutscenePlayer の物へ OnCutsceneEvent)</summary>
public sealed class CutsceneEventTrack : CutsceneTrack
{
    public readonly List<CutsceneEventKey> Keys = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Event;
    public override int LastFrame => Keys.Select(k => k.Frame).DefaultIfEmpty(-1).Max();
    public CutsceneEventTrack AddKey(int frame, string name, string argument = "")
    {
        // フレームの順に入れる (同じフレームは足した順。List.Sort は安定でないので使わない)
        int i = Keys.Count;
        while (i > 0 && Keys[i - 1].Frame > frame) i--;
        Keys.Insert(i, new CutsceneEventKey { Frame = frame, Name = name, Argument = argument ?? "" });
        return this;
    }
}

/// <summary>役の Animator に AnimationClip を見せる (区間の外は最後の姿勢のまま)</summary>
public sealed class CutsceneAnimationTrack : CutsceneTrack
{
    public readonly List<CutsceneAnimationSection> Sections = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Animation;
    public override int LastFrame => lastOf(Sections);
    public CutsceneAnimationTrack AddSection(int start, int end, string clip, float clipStart = 0, float speed = 1, bool loop = true)
    {
        Sections.Add(new CutsceneAnimationSection { Start = start, End = end, Clip = clip, ClipStart = clipStart, Speed = speed, Loop = loop });
        return this;
    }
}

/// <summary>音を鳴らす (2D。v4.1 : 区間の途中から始めた時 / Seek の後も、区間の中の位置から鳴らす。一時停止で音も一時停止し、Speed が音の速さに掛かる)</summary>
public sealed class CutsceneAudioTrack : CutsceneTrack
{
    public readonly List<CutsceneAudioSection> Sections = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Audio;
    public override int LastFrame => lastOf(Sections);
    public CutsceneAudioTrack AddSection(int start, int end, string sound, float volume = 1)
    {
        Sections.Add(new CutsceneAudioSection { Start = start, End = end, Sound = sound, Volume = volume });
        return this;
    }

    /// <summary>v4.2 : 役の位置で 3D に鳴らす区間</summary>
    public CutsceneAudioTrack AddSpatialSection(int start, int end, string sound, float volume, float minDistance, float maxDistance)
    {
        Sections.Add(new CutsceneAudioSection { Start = start, End = end, Sound = sound, Volume = volume, Spatial = true, MinDistance = minDistance, MaxDistance = maxDistance });
        return this;
    }
}

/// <summary>(全体) どの役のカメラで写すか。区間の無い時間はゲームのカメラ</summary>
public sealed class CutsceneCameraCutTrack : CutsceneTrack
{
    public readonly List<CutsceneCameraSection> Sections = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.CameraCut;
    public override int LastFrame => lastOf(Sections);
    public CutsceneCameraCutTrack AddSection(int start, int end, string camera)
    {
        Sections.Add(new CutsceneCameraSection { Start = start, End = end, Camera = camera });
        return this;
    }
}

/// <summary>v3.4 : (全体) 別のカットシーン (ショット) を区間の時間に流す。大きいカットシーンをショットに分けて、人ごとに編集できる。
/// ショットの役は、同じ CutscenePlayer の差し替え (名前) / シーンの物で結ぶ。ショットのカメラの区間は、親のカメラより強い</summary>
public sealed class CutsceneSubCutsceneTrack : CutsceneTrack
{
    public readonly List<CutsceneSubSection> Sections = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.SubCutscene;
    public override int LastFrame => lastOf(Sections);
    public CutsceneSubCutsceneTrack AddSection(int start, int end, string cutscene, float startTime = 0, float speed = 1)
    {
        Sections.Add(new CutsceneSubSection { Start = start, End = end, Cutscene = cutscene, StartTime = startTime, Speed = speed });
        return this;
    }
}

/// <summary>v3.4 : 役の SpriteAnimator にスプライトのアニメーション (.spriteanim.json) の時間を書く (区間の外は最後のコマのまま)</summary>
public sealed class CutsceneSpriteAnimationTrack : CutsceneTrack
{
    public readonly List<CutsceneSpriteSection> Sections = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.SpriteAnimation;
    public override int LastFrame => lastOf(Sections);
    public CutsceneSpriteAnimationTrack AddSection(int start, int end, string animation, float startTime = 0, float speed = 1)
    {
        Sections.Add(new CutsceneSpriteSection { Start = start, End = end, Animation = animation, StartTime = startTime, Speed = speed });
        return this;
    }
}

/// <summary>v5.7 VX7 : 役の VisualEffect を区間の間だけ出す (区間の外は止める。確認の時は止めた時間の見た目のまま)</summary>
public sealed class CutsceneVfxTrack : CutsceneTrack
{
    public readonly List<CutsceneVfxSection> Sections = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Vfx;
    public override int LastFrame => lastOf(Sections);
    public CutsceneVfxTrack AddSection(int start, int end, float startTime = 0, float speed = 1, int seed = 0)
    {
        Sections.Add(new CutsceneVfxSection { Start = start, End = end, StartTime = startTime, Speed = speed, Seed = seed });
        return this;
    }
}

/// <summary>v3.4 : (全体) 画面の色のフェード (R / G / B / A の曲線。A = 0 で見えない)。UI の一番手前に全画面の色を出す</summary>
public sealed class CutsceneFadeTrack : CutsceneTrack
{
    public readonly CutsceneCurve[] Color = { new(), new(), new(), new() };
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Fade;
    public override int LastFrame => Color.Max(c => c.LastFrame);
    /// <summary>色のキー (R, G, B, A。0〜1)</summary>
    public CutsceneFadeTrack AddKey(int frame, Vector4 color, CutsceneInterpolation interpolation = CutsceneInterpolation.Linear)
    {
        Color[0].AddKey(frame, color.X, interpolation); Color[1].AddKey(frame, color.Y, interpolation);
        Color[2].AddKey(frame, color.Z, interpolation); Color[3].AddKey(frame, color.W, interpolation);
        return this;
    }
    /// <summary>黒のフェード : 不透明度だけのキー (色は黒)</summary>
    public CutsceneFadeTrack AddKey(int frame, float alpha, CutsceneInterpolation interpolation = CutsceneInterpolation.Linear) => AddKey(frame, new Vector4(0, 0, 0, alpha), interpolation);
}

/// <summary>v3.4 : (全体) 字幕。区間の間、画面の下に文字を出す</summary>
public sealed class CutsceneSubtitleTrack : CutsceneTrack
{
    public readonly List<CutsceneSubtitleSection> Sections = new();
    public override CutsceneTrackKind Kind => CutsceneTrackKind.Subtitle;
    public override int LastFrame => lastOf(Sections);
    public CutsceneSubtitleTrack AddSection(int start, int end, string text)
    {
        Sections.Add(new CutsceneSubtitleSection { Start = start, End = end, Text = text });
        return this;
    }
}

/// <summary>役 (誰を動かすか) と、その下のトラック</summary>
public sealed class CutsceneBinding
{
    public string Name = "";
    public CutsceneBindingKind Kind;
    /// <summary>Scene の時 : シーンの物の Id (EntityInfo.Id)</summary>
    public Guid SceneObject;
    /// <summary>Scene の時 : Id で見つからない時に探す名前 / パス (World.Find)</summary>
    public string ObjectName = "";
    /// <summary>v3.4 : Spawn の時 : 出すプレハブのパス (Assets/...prefab.json)</summary>
    public string Prefab = "";
    public readonly List<CutsceneTrack> Tracks = new();

    internal Cutscene? Owner;

    public CutsceneTransformTrack AddTransformTrack(string name = "Transform") => add(new CutsceneTransformTrack { Name = name });

    /// <summary>コンポーネントのフィールドのトラック (型はフィールドから決める。見つからなければ Float)</summary>
    public CutscenePropertyTrack AddPropertyTrack(string component, string field, CutscenePropertyType? valueType = null)
    {
        var type = valueType ?? (ComponentRegistry.Find(component)?.Fields.FirstOrDefault(f => f.Name == field) is { } info ? CutscenePropertyTrack.TypeOf(info.FieldType) : null) ?? CutscenePropertyType.Float;
        var track = new CutscenePropertyTrack { Name = $"{component.Split('.').Last()}.{field}", Component = component, Field = field, ValueType = type };
        track.FitChannels();
        return add(track);
    }

    public CutscenePropertyTrack AddPropertyTrack<T>(string field) where T : struct, IComponent => AddPropertyTrack(ComponentRegistry.Get<T>().TypeName, field);

    public CutsceneActivationTrack AddActivationTrack(string name = "Activation") => add(new CutsceneActivationTrack { Name = name });
    public CutsceneEventTrack AddEventTrack(string name = "Events") => add(new CutsceneEventTrack { Name = name });
    public CutsceneAnimationTrack AddAnimationTrack(string name = "Animation") => add(new CutsceneAnimationTrack { Name = name });
    public CutsceneAudioTrack AddAudioTrack(string name = "Audio") => add(new CutsceneAudioTrack { Name = name });
    public CutsceneSpriteAnimationTrack AddSpriteAnimationTrack(string name = "Sprite Animation") => add(new CutsceneSpriteAnimationTrack { Name = name });   // v3.4
    public CutsceneVfxTrack AddVfxTrack(string name = "VFX") => add(new CutsceneVfxTrack { Name = name });   // v5.7

    public T FindTrack<T>(string? name = null) where T : CutsceneTrack => (T)Tracks.FirstOrDefault(t => t is T && (name == null || t.Name == name))!;

    private T add<T>(T track) where T : CutsceneTrack
    {
        Tracks.Add(track);
        Owner?.MarkChanged();
        return track;
    }
}

public sealed partial class Cutscene
{
    public const string Format = "GameEngineCutscene";
    public const int FormatVersion = 1;
    public const string Extension = ".cutscene.json";

    /// <summary>アセットのパス ("Assets/...")。コードで作った物は ""</summary>
    public string Path { get; internal set; }

    /// <summary>キーの刻み (1 秒のフレームの数)</summary>
    public float FrameRate = 30;
    /// <summary>長さ (フレームの数)</summary>
    public int Length;
    public CutsceneWrapMode Wrap = CutsceneWrapMode.Once;
    public readonly List<CutsceneBinding> Bindings = new();
    /// <summary>全体のトラック (役の無い物 : Event / Audio / CameraCut)</summary>
    public readonly List<CutsceneTrack> Tracks = new();

    /// <summary>中身が変わった回数 (読み直し / SetJson / 役やトラックを足した)。再生中の物はこれで結び直す</summary>
    public int Version { get; private set; }

    public Cutscene() : this("") { }
    public Cutscene(string path) => Path = path;

    /// <summary>長さ (秒) と刻みを決めて作る (コードで作る時)</summary>
    public Cutscene(float durationSeconds, float frameRate = 30) : this("")
    {
        FrameRate = frameRate > 0 ? frameRate : 30;
        Length = Math.Max(0, (int)MathF.Round(durationSeconds * FrameRate));
    }

    /// <summary>長さ (秒)</summary>
    public float Duration => FrameRate > 0 ? Length / FrameRate : 0;

    /// <summary>秒 → フレーム (途中も)</summary>
    public float FrameAt(float seconds) => seconds * FrameRate;
    /// <summary>秒 → 一番近いフレーム</summary>
    public int FrameOf(float seconds) => (int)MathF.Round(seconds * FrameRate);
    public float TimeOf(int frame) => FrameRate > 0 ? frame / FrameRate : 0;

    /// <summary>中身を変えた (コードで曲線 / 区間を直接変えた時に呼ぶ。再生中の物が結び直す)</summary>
    public void MarkChanged() => Version++;

    /// <summary>役を足す (同じ名前があればそれを返す)</summary>
    public CutsceneBinding AddBinding(string name, CutsceneBindingKind kind = CutsceneBindingKind.Runtime)
    {
        if (FindBinding(name) is { } found) return found;
        var binding = new CutsceneBinding { Name = name, Kind = kind, Owner = this };
        Bindings.Add(binding);
        MarkChanged();
        return binding;
    }

    /// <summary>シーンの物の役を足す (Id で結ぶ。見つからない時は名前で探す)</summary>
    public CutsceneBinding AddBinding(string name, GameObject sceneObject)
    {
        var binding = AddBinding(name, CutsceneBindingKind.Scene);
        if (sceneObject.IsValid && sceneObject.World!.Has<EntityInfo>(sceneObject))
        {
            var info = sceneObject.World.Get<EntityInfo>(sceneObject);
            binding.SceneObject = info.Id;
            binding.ObjectName = info.Name ?? "";
        }
        return binding;
    }

    /// <summary>v3.4 : 再生している間だけプレハブから出す役を足す</summary>
    public CutsceneBinding AddSpawnBinding(string name, string prefab)
    {
        var binding = AddBinding(name, CutsceneBindingKind.Spawn);
        binding.Prefab = prefab ?? "";
        return binding;
    }

    public CutsceneBinding? FindBinding(string name)
    {
        foreach (var b in Bindings) if (b.Name == name) return b;
        return null;
    }

    public bool RemoveBinding(string name)
    {
        var removed = Bindings.RemoveAll(b => b.Name == name) > 0;
        if (removed) MarkChanged();
        return removed;
    }

    public CutsceneEventTrack AddEventTrack(string name = "Events") => addMaster(new CutsceneEventTrack { Name = name });
    public CutsceneAudioTrack AddAudioTrack(string name = "Audio") => addMaster(new CutsceneAudioTrack { Name = name });
    public CutsceneSubCutsceneTrack AddSubCutsceneTrack(string name = "Shots") => addMaster(new CutsceneSubCutsceneTrack { Name = name });   // v3.4
    public CutsceneFadeTrack AddFadeTrack(string name = "Fade") => addMaster(new CutsceneFadeTrack { Name = name });                       // v3.4
    public CutsceneSubtitleTrack AddSubtitleTrack(string name = "Subtitles") => addMaster(new CutsceneSubtitleTrack { Name = name });     // v3.4
    public CutsceneCameraCutTrack AddCameraCutTrack(string name = "Camera Cuts") => addMaster(new CutsceneCameraCutTrack { Name = name });

    private T addMaster<T>(T track) where T : CutsceneTrack
    {
        Tracks.Add(track);
        MarkChanged();
        return track;
    }

    /// <summary>トラックの最後のフレームまでを長さにする (短くはしない)</summary>
    public void FitLength()
    {
        var last = Bindings.SelectMany(b => b.Tracks).Concat(Tracks).Select(t => t.LastFrame).DefaultIfEmpty(0).Max();
        if (last > Length) Length = last;
    }

    /// <summary>全部の役 / トラックの数 (再生中の物が作りを確かめる)</summary>
    internal int ShapeStamp()
    {
        int n = Bindings.Count * 7919 + Tracks.Count;
        foreach (var b in Bindings) n = n * 31 + b.Tracks.Count;
        return n;
    }

    public override string ToString() => $"Cutscene({Path}, {Duration:F2} s, {Bindings.Count} bindings)";
}

/// <summary>カットシーンの計算 (オイラー角 ⇔ 回転)</summary>
public static class CutsceneMath
{
    /// <summary>オイラー角 (度。X = ピッチ / Y = ヨー / Z = ロール) → 回転 (Quaternion.CreateFromYawPitchRoll と同じ順)</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    //   Quaternion.CreateFromYawPitchRoll と同じ式。sin / cos を SinCos で 3 回にまとめた (以前は CreateFromYawPitchRoll で 6 回)
    public static Quaternion FromEulerDegrees(Vector3 degrees)
    {
        const float half = MathEx.Deg2Rad * 0.5f;
        var (sp, cp) = MathF.SinCos(degrees.X * half);
        var (sy, cy) = MathF.SinCos(degrees.Y * half);
        var (sr, cr) = MathF.SinCos(degrees.Z * half);
        return new Quaternion(cy * sp * cr + sy * cp * sr, sy * cp * cr - cy * sp * sr, cy * cp * sr - sy * sp * cr, cy * cp * cr + sy * sp * sr);
    }

    /// <summary>回転 → オイラー角 (度。FromEulerDegrees の逆。ピッチは -90〜90)</summary>
    public static Vector3 ToEulerDegrees(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        var sinPitch = Math.Clamp(2 * (q.W * q.X - q.Y * q.Z), -1f, 1f);
        var pitch = MathF.Asin(sinPitch);
        var yaw = MathF.Atan2(2 * (q.W * q.Y + q.X * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y));
        var roll = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch, yaw, roll) * MathEx.Rad2Deg;
    }
}
