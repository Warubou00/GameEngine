using System.Numerics;

namespace GameEngine.Editor;

// ==========================================================================
// v8.2 : ゲーム用の数学の補助の確認 (--editor-test-section math。全体のテストにも入る)
//   MathEx : 境目 (0 / 1 / 範囲の外)、角度が 0 / 360 をまたぐ時、SmoothDamp / Damp が越えない、回転
//   RandomEx : Seed で同じ並び、Range の上限は入らない、PickOther は前と違う、単位円 / 単位球 / 回転の長さ
//   VectorEx : WithY / Flat / NormalizedOrZero / XZ
// ==========================================================================
internal sealed partial class EditorTest
{
    private IEnumerable<int> mathUtilities()
    {
        yield return 0;
        static bool near(float a, float b, float e = 1e-4f) => MathF.Abs(a - b) <= e;
        static bool nearV(Vector3 a, Vector3 b, float e = 1e-4f) => (a - b).Length() <= e;

        // ---------- 数 ----------
        check(MathEx.Clamp01(-0.5f) == 0 && MathEx.Clamp01(0.25f) == 0.25f && MathEx.Clamp01(3) == 1, "[math] Clamp01 (-0.5 → 0, 0.25, 3 → 1)");
        check(MathEx.Lerp(10, 20, 0.5f) == 15 && MathEx.Lerp(10, 20, 2) == 20 && MathEx.Lerp(10, 20, -1) == 10 && MathEx.LerpUnclamped(10, 20, 2) == 30,
              "[math] Lerp keeps t in 0..1, LerpUnclamped does not");
        check(MathEx.InverseLerp(10, 20, 15) == 0.5f && MathEx.InverseLerp(10, 20, 30) == 1 && MathEx.InverseLerp(5, 5, 5) == 0, "[math] InverseLerp (a == b gives 0)");
        check(MathEx.Remap(5, 0, 10, 100, 200) == 150 && MathEx.Remap(20, 0, 10, 100, 200) == 300 && MathEx.Remap(20, 0, 10, 100, 200, clamp: true) == 200, "[math] Remap (clamp)");
        check(MathEx.MoveTowards(0, 10, 3) == 3 && MathEx.MoveTowards(9, 10, 3) == 10 && MathEx.MoveTowards(0, -10, 4) == -4, "[math] MoveTowards does not pass the target");
        check(MathEx.SmoothStep(0, 10, 0) == 0 && MathEx.SmoothStep(0, 10, 1) == 10 && near(MathEx.SmoothStep(0, 10, 0.5f), 5) && MathEx.SmoothStep(0, 10, 0.1f) < 1,
              "[math] SmoothStep (ends 0 / 10, middle 5, slow start)");
        check(near(MathEx.Repeat(7, 5), 2) && near(MathEx.Repeat(-1, 5), 4) && near(MathEx.PingPong(3, 2), 1) && near(MathEx.PingPong(5, 2), 1) && near(MathEx.PingPong(4, 2), 0),
              "[math] Repeat (7 → 2, -1 → 4) / PingPong");
        check(MathEx.Approximately(1.0f, 1.0f + 1e-7f) && !MathEx.Approximately(1.0f, 1.001f) && MathEx.Approximately(1e6f, 1e6f + 0.5f), "[math] Approximately (scaled tolerance)");

        // ---------- 角度 ----------
        check(near(MathEx.DeltaAngle(350, 10), 20) && near(MathEx.DeltaAngle(10, 350), -20) && near(MathEx.DeltaAngle(0, 180), 180) && near(MathEx.DeltaAngle(-720, 30), 30),
              "[math] DeltaAngle crosses 0 / 360 the short way (350 → 10 = +20)");
        check(near(MathEx.MoveTowardsAngle(350, 10, 5), 355) && near(MathEx.MoveTowardsAngle(350, 10, 50), 370) && near(MathEx.LerpAngle(350, 10, 0.5f), 360),
              "[math] MoveTowardsAngle / LerpAngle go the short way");

        // ---------- なめらかに追う ----------
        {
            float x = 0, v = 0, maxSeen = 0;
            for (int i = 0; i < 600; i++) { x = MathEx.SmoothDamp(x, 10, ref v, 0.3f, float.PositiveInfinity, 1.0f / 60); maxSeen = MathF.Max(maxSeen, x); }
            var y = 0.0f; var vy = 0.0f;
            for (int i = 0; i < 60; i++) y = MathEx.SmoothDamp(y, 10, ref vy, 1.0f, 2.0f, 1.0f / 60);   // 1 秒で最大 2 進む
            var p = Vector3.Zero; var pv = Vector3.Zero; var pMax = 0.0f;
            for (int i = 0; i < 600; i++) { p = MathEx.SmoothDamp(p, new Vector3(3, 0, 4), ref pv, 0.2f, float.PositiveInfinity, 1.0f / 60); pMax = MathF.Max(pMax, p.Length()); }
            check(near(x, 10, 1e-3f) && maxSeen <= 10.0001f && y <= 2.05f && nearV(p, new Vector3(3, 0, 4), 1e-3f) && pMax <= 5.0001f,
                  $"[math] SmoothDamp reaches without passing (float {x:F4} max {maxSeen:F4}, maxSpeed 2 → {y:F3} in 1 s, Vector3 max length {pMax:F4})");
        }
        {
            // Damp : 30 fps と 120 fps で 1 秒後がほぼ同じ (フレームレートに左右されない)
            float a = 0, b = 0;
            for (int i = 0; i < 30; i++) a = MathEx.Damp(a, 10, 5, 1.0f / 30);
            for (int i = 0; i < 120; i++) b = MathEx.Damp(b, 10, 5, 1.0f / 120);
            check(near(a, b, 1e-3f) && near(a, 10 * (1 - MathF.Exp(-5)), 1e-3f) && a < 10, $"[math] Damp does not depend on the frame rate (30 fps {a:F4} / 120 fps {b:F4})");
        }

        // ---------- ベクトル ----------
        check(nearV(MathEx.MoveTowards(Vector3.Zero, new Vector3(10, 0, 0), 3), new Vector3(3, 0, 0)) && MathEx.MoveTowards(Vector3.Zero, Vector3.UnitY, 5) == Vector3.UnitY,
              "[math] MoveTowards (Vector3)");
        check(nearV(MathEx.ClampLength(new Vector3(3, 0, 4), 2.5f), new Vector3(1.5f, 0, 2)) && MathEx.ClampLength(Vector3.UnitX, 5) == Vector3.UnitX, "[math] ClampLength");
        check(nearV(MathEx.ProjectOnPlane(new Vector3(1, 2, 3), Vector3.UnitY * 5), new Vector3(1, 0, 3)), "[math] ProjectOnPlane");
        check(near(MathEx.Angle(Vector3.UnitX, Vector3.UnitZ), 90) && near(MathEx.Angle(Vector3.UnitX, -Vector3.UnitX), 180) && MathEx.Angle(Vector3.Zero, Vector3.UnitX) == 0,
              "[math] Angle (90 / 180 / zero length → 0)");
        check(near(MathEx.SignedAngle(Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), 90) && near(MathEx.SignedAngle(Vector3.UnitZ, -Vector3.UnitX, Vector3.UnitY), -90),
              "[math] SignedAngle (+Z → +X around +Y = +90)");

        // ---------- 回転 ----------
        {
            var yaw90 = MathEx.Euler(0, 90, 0);
            var pitch = MathEx.Euler(30, 0, 0);
            var ft = MathEx.FromToRotation(Vector3.UnitZ, new Vector3(1, 1, 0));
            var back = MathEx.FromToRotation(Vector3.UnitZ, -Vector3.UnitZ);
            check(nearV(Vector3.Transform(Vector3.UnitZ, yaw90), Vector3.UnitX) && near(MathEx.YawOf(yaw90), 90) && near(MathEx.YawOf(MathEx.Euler(0, -135, 0)), -135)
                  && near(MathEx.YawOf(pitch), 0) && Vector3.Transform(Vector3.UnitZ, pitch).Y < 0,
                  "[math] Euler (yaw 90 turns +Z to +X, YawOf gives it back, pitch keeps yaw 0)");
            check(nearV(Vector3.Transform(Vector3.UnitZ, ft), Vector3.Normalize(new Vector3(1, 1, 0))) && nearV(Vector3.Transform(Vector3.UnitZ, back), -Vector3.UnitZ)
                  && MathEx.FromToRotation(Vector3.UnitX, Vector3.UnitX) == Quaternion.Identity,
                  "[math] FromToRotation (also the opposite direction)");
            var step = MathEx.RotateTowards(Quaternion.Identity, yaw90, 30);
            var done = MathEx.RotateTowards(Quaternion.Identity, yaw90, 120);
            check(near(MathEx.Angle(Quaternion.Identity, step), 30, 1e-2f) && near(MathEx.YawOf(step), 30, 1e-2f) && done == yaw90 && near(MathEx.Angle(yaw90, yaw90), 0),
                  "[math] RotateTowards turns at most 30 degrees, Angle (Quaternion)");
            check(nearV(MathEx.HsvToRgb(0, 1, 1), new Vector3(1, 0, 0)) && nearV(MathEx.HsvToRgb(1.0f / 3, 1, 1), new Vector3(0, 1, 0)) && nearV(MathEx.HsvToRgb(0.5f, 0, 0.5f), new Vector3(0.5f)),
                  "[math] HsvToRgb (red / green / gray)");
        }

        // ---------- 乱数 ----------
        {
            RandomEx.Seed(1234);
            var first = Enumerable.Range(0, 8).Select(_ => RandomEx.Range(0, 1000)).ToArray();
            RandomEx.Seed(1234);
            var second = Enumerable.Range(0, 8).Select(_ => RandomEx.Range(0, 1000)).ToArray();
            check(first.SequenceEqual(second), $"[math] RandomEx.Seed repeats the same numbers ({string.Join(", ", first.Take(4))} ...)");

            bool intRange = true, floatRange = true, sawMax = false, sawMin = false;
            int heads = 0;
            for (int i = 0; i < 20000; i++)
            {
                var n = RandomEx.Range(3, 6);
                intRange &= n is >= 3 and < 6;
                sawMin |= n == 3; sawMax |= n == 5;
                var f = RandomEx.Range(-2.0f, 2.0f);
                floatRange &= f >= -2.0f && f < 2.0f;
                if (RandomEx.Chance(0.25f)) heads++;
            }
            check(intRange && sawMin && sawMax && RandomEx.Range(5, 5) == 5 && floatRange && RandomEx.Value is >= 0 and < 1,
                  "[math] Range (int : 3..5, max 6 not included / float in [min, max))");
            check(heads is > 4500 and < 5500, $"[math] Chance(0.25) about a quarter ({heads} of 20000)");

            var items = new[] { "Idle2", "Look", "Idle3" };
            var index = -1;
            var previous = -1;
            bool differs = true;
            var counts = new int[3];
            for (int i = 0; i < 3000; i++)
            {
                var item = RandomEx.PickOther(items, ref index);
                differs &= index != previous && items[index] == item;
                previous = index;
                counts[index]++;
            }
            check(differs && counts.All(c => c > 800) && RandomEx.PickOtherIndex(1, 0) == 0, $"[math] PickOther never repeats the previous one ({string.Join(" / ", counts)})");

            var list = Enumerable.Range(0, 50).ToList();
            RandomEx.Shuffle(list);
            check(list.Order().SequenceEqual(Enumerable.Range(0, 50)) && !list.SequenceEqual(Enumerable.Range(0, 50)), "[math] Shuffle keeps every item and changes the order");

            bool circle = true, sphere = true, onSphere = true, rotation = true;
            for (int i = 0; i < 2000; i++)
            {
                circle &= RandomEx.InsideUnitCircle.Length() <= 1.0001f;
                sphere &= RandomEx.InsideUnitSphere.Length() <= 1.0001f;
                onSphere &= near(RandomEx.OnUnitSphere.Length(), 1, 1e-3f);
                rotation &= near(RandomEx.Rotation.Length(), 1, 1e-3f);
            }
            var color = RandomEx.ColorHsv();
            check(circle && sphere && onSphere && rotation && color.X is >= 0 and <= 1 && color.Y is >= 0 and <= 1 && color.Z is >= 0 and <= 1,
                  "[math] InsideUnitCircle / InsideUnitSphere / OnUnitSphere / Rotation / ColorHsv are in range");
            RandomEx.Seed(Environment.TickCount);   // 後のテストに決まった並びを残さない
        }

        // ---------- VectorEx ----------
        var v3 = new Vector3(1, 2, 3);
        check(v3.WithX(9) == new Vector3(9, 2, 3) && v3.WithY(0) == new Vector3(1, 0, 3) && v3.WithZ(-1) == new Vector3(1, 2, -1) && v3.Flat() == new Vector3(1, 0, 3)
              && Vector3.Zero.NormalizedOrZero() == Vector3.Zero && near(v3.NormalizedOrZero().Length(), 1) && Vector2.Zero.NormalizedOrZero() == Vector2.Zero
              && v3.XZ() == new Vector2(1, 3) && new Vector2(1, 3).ToXZ(5) == new Vector3(1, 5, 3),
              "[math] VectorEx (WithX/Y/Z, Flat, NormalizedOrZero, XZ, ToXZ)");
    }
}
