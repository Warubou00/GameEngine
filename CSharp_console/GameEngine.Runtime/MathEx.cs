using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v8.2 : ゲーム用の数学の補助
//   MathEx   : 数 (Clamp01 / Lerp / MoveTowards / SmoothDamp / Damp ...)、角度 (度)、ベクトル、回転
//   RandomEx : 乱数 (Range / Chance / Pick / PickOther / Shuffle / 単位円 / 単位球 / 回転 / 色)
//   VectorEx : Vector3 / Vector2 の拡張メソッド (WithY / Flat / NormalizedOrZero / XZ ...)
//   以前は Deg2Rad / Rad2Deg / LookRotation だけで、ゲームのコードが毎回自分で書いていた
//   角度は度 (Deg2Rad / Rad2Deg で変える)。左手系 (+X 右 / +Y 上 / +Z 奥)。Yaw は +Z から +X へ回る向きが +
//   名前 : RandomEx は .NET の System.Random とぶつからないための名前 (Random にすると、ゲームのコードで Random と書くと CS0104)
// ==========================================================================
public static partial class MathEx
{
    // ---------------------------------------------------------------------
    // 数
    // ---------------------------------------------------------------------

    /// <summary>0〜1 に収める</summary>
    public static float Clamp01(float value) => value < 0.0f ? 0.0f : value > 1.0f ? 1.0f : value;

    /// <summary>a から b へ t (0〜1 に収める) の所</summary>
    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

    /// <summary>a から b へ t の所 (t を収めない。1 を超えると先へ行く)</summary>
    public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;

    /// <summary>value が a から b の間のどこか (0〜1)。a == b なら 0</summary>
    public static float InverseLerp(float a, float b, float value) => a == b ? 0.0f : Clamp01((value - a) / (b - a));

    /// <summary>value を [inMin, inMax] から [outMin, outMax] へ写す (clamp で範囲に収める)</summary>
    public static float Remap(float value, float inMin, float inMax, float outMin, float outMax, bool clamp = false)
    {
        var t = inMin == inMax ? 0.0f : (value - inMin) / (inMax - inMin);
        return LerpUnclamped(outMin, outMax, clamp ? Clamp01(t) : t);
    }

    /// <summary>current を target へ最大 maxDelta だけ近づける (越えない)</summary>
    public static float MoveTowards(float current, float target, float maxDelta)
    {
        var d = target - current;
        return MathF.Abs(d) <= maxDelta ? target : current + MathF.Sign(d) * maxDelta;
    }

    /// <summary>from から to へ、両端がなめらかな補間 (t は 0〜1 に収める)</summary>
    public static float SmoothStep(float from, float to, float t)
    {
        t = Clamp01(t);
        return from + (to - from) * (t * t * (3.0f - 2.0f * t));
    }

    /// <summary>t を 0〜length で繰り返す (負の t も 0〜length)</summary>
    public static float Repeat(float t, float length) => length <= 0.0f ? 0.0f : Math.Clamp(t - MathF.Floor(t / length) * length, 0.0f, length);

    /// <summary>t を 0〜length で行き来させる (0 → length → 0 ...)</summary>
    public static float PingPong(float t, float length)
    {
        t = Repeat(t, length * 2.0f);
        return length - MathF.Abs(t - length);
    }

    /// <summary>ほぼ同じか (値の大きさに合わせた誤差)</summary>
    public static bool Approximately(float a, float b) => MathF.Abs(b - a) <= MathF.Max(1e-6f * MathF.Max(MathF.Abs(a), MathF.Abs(b)), 1e-6f);

    // ---------------------------------------------------------------------
    // 角度 (度)
    // ---------------------------------------------------------------------

    /// <summary>current から target への一番近い回り方の角度 (-180〜180)。350 → 10 は +20</summary>
    public static float DeltaAngle(float current, float target)
    {
        var d = Repeat(target - current, 360.0f);
        return d > 180.0f ? d - 360.0f : d;
    }

    /// <summary>角度 current を target へ最大 maxDelta 度だけ近い回り方で近づける</summary>
    public static float MoveTowardsAngle(float current, float target, float maxDelta)
    {
        var d = DeltaAngle(current, target);
        return MathF.Abs(d) <= maxDelta ? current + d : current + MathF.Sign(d) * maxDelta;
    }

    /// <summary>角度 a から b へ近い回り方で t (0〜1) の所</summary>
    public static float LerpAngle(float a, float b, float t) => a + DeltaAngle(a, b) * Clamp01(t);

    // ---------------------------------------------------------------------
    // なめらかに追う
    // ---------------------------------------------------------------------

    /// <summary>
    /// current を target へバネのように追わせる (smoothTime 秒くらいで着く。越えない)。velocity は呼ぶ側が持つ (毎回同じ変数を渡す)。
    /// deltaTime を省くと Time.DeltaTime
    /// </summary>
    public static float SmoothDamp(float current, float target, ref float velocity, float smoothTime, float maxSpeed = float.PositiveInfinity, float deltaTime = -1.0f)
    {
        if (deltaTime < 0.0f) deltaTime = Time.DeltaTime;
        smoothTime = MathF.Max(1e-4f, smoothTime);
        var omega = 2.0f / smoothTime;
        var x = omega * deltaTime;
        var exp = 1.0f / (1.0f + x + 0.48f * x * x + 0.235f * x * x * x);
        var original = target;
        var maxChange = maxSpeed * smoothTime;
        var change = Math.Clamp(current - target, -maxChange, maxChange);
        target = current - change;
        var temp = (velocity + omega * change) * deltaTime;
        velocity = (velocity - omega * temp) * exp;
        var result = target + (change + temp) * exp;
        if (original - current > 0.0f == result > original) { result = original; velocity = deltaTime > 0.0f ? (result - original) / deltaTime : 0.0f; }   // 越えない
        return result;
    }

    /// <summary>Vector3 の SmoothDamp (越えない)</summary>
    public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 velocity, float smoothTime, float maxSpeed = float.PositiveInfinity, float deltaTime = -1.0f)
    {
        if (deltaTime < 0.0f) deltaTime = Time.DeltaTime;
        smoothTime = MathF.Max(1e-4f, smoothTime);
        var omega = 2.0f / smoothTime;
        var x = omega * deltaTime;
        var exp = 1.0f / (1.0f + x + 0.48f * x * x + 0.235f * x * x * x);
        var original = target;
        var change = ClampLength(current - target, maxSpeed * smoothTime);
        target = current - change;
        var temp = (velocity + omega * change) * deltaTime;
        velocity = (velocity - omega * temp) * exp;
        var result = target + (change + temp) * exp;
        if (Vector3.Dot(original - current, result - original) > 0.0f) { result = original; velocity = deltaTime > 0.0f ? (result - original) / deltaTime : Vector3.Zero; }
        return result;
    }

    /// <summary>
    /// フレームレートに左右されない近づき方 (毎秒 speed の割合で縮む指数の追従)。speed が大きいほど速い (10 で約 0.07 秒で半分)。
    /// deltaTime を省くと Time.DeltaTime
    /// </summary>
    public static float Damp(float current, float target, float speed, float deltaTime = -1.0f) =>
        LerpUnclamped(current, target, dampFactor(speed, deltaTime));

    /// <summary>Vector3 の Damp</summary>
    public static Vector3 Damp(Vector3 current, Vector3 target, float speed, float deltaTime = -1.0f) =>
        Vector3.Lerp(current, target, dampFactor(speed, deltaTime));

    /// <summary>回転の Damp (Slerp)</summary>
    public static Quaternion Damp(Quaternion current, Quaternion target, float speed, float deltaTime = -1.0f) =>
        Quaternion.Normalize(Quaternion.Slerp(current, target, dampFactor(speed, deltaTime)));

    private static float dampFactor(float speed, float deltaTime)
    {
        if (deltaTime < 0.0f) deltaTime = Time.DeltaTime;
        return 1.0f - MathF.Exp(-MathF.Max(0.0f, speed) * deltaTime);
    }

    // ---------------------------------------------------------------------
    // ベクトル
    // ---------------------------------------------------------------------

    /// <summary>current を target へ最大 maxDistance だけ近づける (越えない)</summary>
    public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistance)
    {
        var d = target - current;
        var length = d.Length();
        return length <= maxDistance || length < 1e-12f ? target : current + d / length * maxDistance;
    }

    /// <summary>長さを maxLength までにする (向きは変えない)</summary>
    public static Vector3 ClampLength(Vector3 v, float maxLength)
    {
        var sq = v.LengthSquared();
        return sq > maxLength * maxLength && sq > 0.0f ? v * (maxLength / MathF.Sqrt(sq)) : v;
    }

    /// <summary>v を normal の面に落とす (normal の向きの成分を除く)</summary>
    public static Vector3 ProjectOnPlane(Vector3 v, Vector3 normal)
    {
        var sq = normal.LengthSquared();
        return sq < 1e-12f ? v : v - normal * (Vector3.Dot(v, normal) / sq);
    }

    /// <summary>2 つの向きの間の角度 (0〜180 度)。どちらかが長さ 0 なら 0</summary>
    public static float Angle(Vector3 from, Vector3 to)
    {
        var denominator = MathF.Sqrt(from.LengthSquared() * to.LengthSquared());
        return denominator < 1e-15f ? 0.0f : MathF.Acos(Math.Clamp(Vector3.Dot(from, to) / denominator, -1.0f, 1.0f)) * Rad2Deg;
    }

    /// <summary>
    /// axis の周りに from から to へ回る角度 (-180〜180 度)。左手系 : axis の先から見て時計回りが +
    /// (axis = +Y なら、+Z から +X へ回る向きが +。Euler(0, 角度, 0) と同じ向き)
    /// </summary>
    public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
    {
        var angle = Angle(from, to);
        return Vector3.Dot(axis, Vector3.Cross(from, to)) < 0.0f ? -angle : angle;
    }

    // ---------------------------------------------------------------------
    // 回転
    // ---------------------------------------------------------------------

    /// <summary>度の回転 (Z → X → Y の順に回す。x = 上下 (Pitch)、y = 左右 (Yaw)、z = 傾き (Roll))</summary>
    public static Quaternion Euler(float x, float y, float z) => Quaternion.CreateFromYawPitchRoll(y * Deg2Rad, x * Deg2Rad, z * Deg2Rad);

    /// <summary>Euler の Vector3 版 (x, y, z は度)</summary>
    public static Quaternion Euler(Vector3 degrees) => Euler(degrees.X, degrees.Y, degrees.Z);

    /// <summary>from の向きを to の向きへ回す一番小さな回転</summary>
    public static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        if (from.LengthSquared() < 1e-12f || to.LengthSquared() < 1e-12f) return Quaternion.Identity;
        var f = Vector3.Normalize(from);
        var t = Vector3.Normalize(to);
        var dot = Vector3.Dot(f, t);
        if (dot > 0.999999f) return Quaternion.Identity;
        if (dot < -0.999999f)   // 真逆 : f に垂直な軸で 180 度
        {
            var axis = Vector3.Cross(Vector3.UnitX, f);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, f);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        // 軸 = f x t の周りに、2 つの間の角度だけ回す (Vector3.Transform(f, q) が t になる。+Z → +X なら +Y の周りに 90 度)
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(f, t)), MathF.Acos(dot));
    }

    /// <summary>2 つの回転の間の角度 (0〜180 度)</summary>
    public static float Angle(Quaternion a, Quaternion b)
    {
        var dot = MathF.Min(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 1.0f);
        return dot > 0.9999999f ? 0.0f : 2.0f * MathF.Acos(dot) * Rad2Deg;
    }

    /// <summary>from を to へ最大 maxDegrees 度だけ回す (越えない)</summary>
    public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxDegrees)
    {
        var angle = Angle(from, to);
        if (angle <= maxDegrees || angle < 1e-4f) return to;
        return Quaternion.Normalize(Quaternion.Slerp(from, to, maxDegrees / angle));
    }

    /// <summary>回転の左右の向き (度、-180〜180)。前 (+Z) を Y の周りにどれだけ回したか。Euler(0, YawOf(q), 0) で同じ左右の向き</summary>
    public static float YawOf(Quaternion rotation)
    {
        var f = Vector3.Transform(Vector3.UnitZ, rotation);
        return f.X * f.X + f.Z * f.Z < 1e-12f ? 0.0f : MathF.Atan2(f.X, f.Z) * Rad2Deg;
    }

    /// <summary>HSV (h, s, v は 0〜1) から RGB (0〜1)。エンジンの色 (Light.Color など) は Vector3</summary>
    public static Vector3 HsvToRgb(float h, float s, float v)
    {
        h = Repeat(h, 1.0f) * 6.0f;
        s = Clamp01(s);
        var i = (int)MathF.Floor(h) % 6;
        var f = h - MathF.Floor(h);
        var p = v * (1.0f - s);
        var q = v * (1.0f - s * f);
        var t = v * (1.0f - s * (1.0f - f));
        return i switch
        {
            0 => new Vector3(v, t, p),
            1 => new Vector3(q, v, p),
            2 => new Vector3(p, v, t),
            3 => new Vector3(p, q, v),
            4 => new Vector3(t, p, v),
            _ => new Vector3(v, p, q),
        };
    }
}

// ==========================================================================
// v8.2 : 乱数 (ゲーム用。メインスレッドで使う)
//   Seed(n) で同じ並びを作り直せる (確認 / リプレイ用)。何もしなければ起動ごとに違う並び
// ==========================================================================
public static class RandomEx
{
    private static Random _random = new();

    /// <summary>乱数の並びを決め直す (同じ seed なら同じ並び)</summary>
    public static void Seed(int seed) => _random = new Random(seed);

    /// <summary>0 以上 1 未満</summary>
    public static float Value => _random.NextSingle();

    /// <summary>min 以上 max 未満の小数</summary>
    public static float Range(float min, float max) => min + (max - min) * _random.NextSingle();

    /// <summary>min 以上 max 未満の整数 (max は入らない。max &lt;= min なら min)</summary>
    public static int Range(int min, int max) => max <= min ? min : _random.Next(min, max);

    /// <summary>probability (0〜1) の割合で true</summary>
    public static bool Chance(float probability) => _random.NextSingle() < probability;

    /// <summary>+1 か -1</summary>
    public static float Sign => _random.Next(2) == 0 ? -1.0f : 1.0f;

    /// <summary>list から 1 つ (空なら例外)</summary>
    public static T Pick<T>(IReadOnlyList<T> list)
    {
        if (list.Count == 0) throw new ArgumentException("The list is empty", nameof(list));
        return list[_random.Next(list.Count)];
    }

    /// <summary>0〜count-1 から previous と違う番号を 1 つ (count が 1 なら 0。previous が範囲外なら全部から)</summary>
    public static int PickOtherIndex(int count, int previous)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 1) return 0;
        if (previous < 0 || previous >= count) return _random.Next(count);
        var i = _random.Next(count - 1);   // previous を飛ばして選ぶ (選び直しの繰り返しが無い)
        return i >= previous ? i + 1 : i;
    }

    /// <summary>list から、前の番号 (index) と違う物を 1 つ選び、index をその番号にする (続けて同じ物を選ばない。最初は index = -1)</summary>
    public static T PickOther<T>(IReadOnlyList<T> list, ref int index)
    {
        index = PickOtherIndex(list.Count, index);
        return list[index];
    }

    /// <summary>list の順番を混ぜる (その場で並べ替える)</summary>
    public static void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    /// <summary>半径 1 の円の中の点 (面積で均一)</summary>
    public static Vector2 InsideUnitCircle
    {
        get
        {
            var angle = _random.NextSingle() * MathF.Tau;
            var r = MathF.Sqrt(_random.NextSingle());
            return new Vector2(MathF.Cos(angle) * r, MathF.Sin(angle) * r);
        }
    }

    /// <summary>半径 1 の球の表面の点 (長さ 1 の向き。均一)</summary>
    public static Vector3 OnUnitSphere
    {
        get
        {
            var z = _random.NextSingle() * 2.0f - 1.0f;
            var angle = _random.NextSingle() * MathF.Tau;
            var r = MathF.Sqrt(MathF.Max(0.0f, 1.0f - z * z));
            return new Vector3(MathF.Cos(angle) * r, MathF.Sin(angle) * r, z);
        }
    }

    /// <summary>半径 1 の球の中の点 (体積で均一)</summary>
    public static Vector3 InsideUnitSphere => OnUnitSphere * MathF.Cbrt(_random.NextSingle());

    /// <summary>どの向きも同じ割合の回転</summary>
    public static Quaternion Rotation
    {
        get
        {
            var u1 = _random.NextSingle();
            var u2 = _random.NextSingle() * MathF.Tau;
            var u3 = _random.NextSingle() * MathF.Tau;
            var a = MathF.Sqrt(1.0f - u1);
            var b = MathF.Sqrt(u1);
            return Quaternion.Normalize(new Quaternion(a * MathF.Sin(u2), a * MathF.Cos(u2), b * MathF.Sin(u3), b * MathF.Cos(u3)));
        }
    }

    /// <summary>HSV の範囲 (0〜1) から色 (RGB の Vector3)。既定は どの色も / 濃さ 0.6〜1 / 明るさ 0.8〜1</summary>
    public static Vector3 ColorHsv(float hueMin = 0.0f, float hueMax = 1.0f, float saturationMin = 0.6f, float saturationMax = 1.0f, float valueMin = 0.8f, float valueMax = 1.0f) =>
        MathEx.HsvToRgb(Range(hueMin, hueMax), Range(saturationMin, saturationMax), Range(valueMin, valueMax));
}

// ==========================================================================
// v8.2 : Vector3 / Vector2 の拡張メソッド (position.WithY(0) など)
// ==========================================================================
public static class VectorEx
{
    public static Vector3 WithX(this Vector3 v, float x) => new(x, v.Y, v.Z);
    public static Vector3 WithY(this Vector3 v, float y) => new(v.X, y, v.Z);
    public static Vector3 WithZ(this Vector3 v, float z) => new(v.X, v.Y, z);

    /// <summary>Y を 0 に (地面の上の向き / 位置)</summary>
    public static Vector3 Flat(this Vector3 v) => new(v.X, 0.0f, v.Z);

    /// <summary>長さ 1 に (長さがほぼ 0 なら Zero。Vector3.Normalize は NaN になる)</summary>
    public static Vector3 NormalizedOrZero(this Vector3 v)
    {
        var sq = v.LengthSquared();
        return sq < 1e-12f ? Vector3.Zero : v / MathF.Sqrt(sq);
    }

    /// <summary>長さ 1 に (長さがほぼ 0 なら Zero)</summary>
    public static Vector2 NormalizedOrZero(this Vector2 v)
    {
        var sq = v.LengthSquared();
        return sq < 1e-12f ? Vector2.Zero : v / MathF.Sqrt(sq);
    }

    /// <summary>(X, Z) を Vector2 に</summary>
    public static Vector2 XZ(this Vector3 v) => new(v.X, v.Z);

    /// <summary>Vector2 (x, y) を地面の上の Vector3 (x, height, y) に</summary>
    public static Vector3 ToXZ(this Vector2 v, float height = 0.0f) => new(v.X, height, v.Y);
}
