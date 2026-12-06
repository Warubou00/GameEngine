using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v5.6 VX6 : VFX のベクトル場 (Update.Forces.VectorField)。エンジンが作る物だけ ("builtin:Flow" / "builtin:Curl")
//   32^3 のマス (half4 = uint2。xyz = 向きと強さ、一番強い所が 1 くらい)。端は繋がる (VectorFieldScale の長さで繰り返す)
//   Flow : ABC 流れ (Arnold-Beltrami-Childress。渦の管が絡む、湧き出しの無い流れ)
//   Curl : 正弦波を重ねたポテンシャルの回転 (curl。湧き出しの無い細かい渦)。乱数の種は固定 (いつも同じ)
// ==========================================================================
public static class VfxVectorFields
{
    public const string Prefix = "builtin:";
    public static readonly string[] Kinds = { "Flow", "Curl" };
    public const int Size = 32;

    /// <summary>"builtin:Flow" → "Flow" (知らない名前は null)</summary>
    public static string? KindOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var name = path[Prefix.Length..].Trim();
        return Kinds.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>ベクトルの格子 (x → y → z の順。Size^3)</summary>
    public static Vector3[] Generate(string kind)
    {
        var field = new Vector3[Size * Size * Size];
        const float TwoPi = MathF.PI * 2.0f;
        if (kind == "Flow")
        {
            const float A = 1.0f, B = 0.8f, C = 0.6f;
            for (int z = 0; z < Size; z++)
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                    {
                        float px = x * TwoPi / Size, py = y * TwoPi / Size, pz = z * TwoPi / Size;
                        field[x + Size * (y + Size * z)] = new Vector3(A * MathF.Sin(pz) + C * MathF.Cos(py), B * MathF.Sin(px) + A * MathF.Cos(pz), C * MathF.Sin(py) + B * MathF.Cos(px));
                    }
        }
        else
        {
            // ポテンシャル Ψ = Σ a_k sin(k・p + φ) (k は整数 = 繋がる)。回転 = Σ a_k cos(k・p + φ) (k × d_k) で解析的に求める
            var rng = new Random(20261206);
            var waves = new List<(Vector3 K, Vector3 D, float Phase)>();
            for (int i = 0; i < 24; i++)
            {
                var k = new Vector3(rng.Next(-3, 4), rng.Next(-3, 4), rng.Next(-3, 4));
                if (k == Vector3.Zero) { i--; continue; }
                var d = new Vector3(rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1) / k.Length();
                waves.Add((k, d, rng.NextSingle() * TwoPi));
            }
            for (int z = 0; z < Size; z++)
                for (int y = 0; y < Size; y++)
                    for (int x = 0; x < Size; x++)
                    {
                        var p = new Vector3(x, y, z) * (TwoPi / Size);
                        var v = Vector3.Zero;
                        foreach (var (k, d, phase) in waves) v += Vector3.Cross(k, d) * MathF.Cos(Vector3.Dot(k, p) + phase);
                        field[x + Size * (y + Size * z)] = v;
                    }
        }
        var max = 1e-6f;
        foreach (var v in field) max = MathF.Max(max, v.Length());
        for (int i = 0; i < field.Length; i++) field[i] /= max;
        return field;
    }

    /// <summary>GPU の体積の中身 (half4 = uint2 × Size^3)</summary>
    public static uint[] Pack(Vector3[] field)
    {
        var voxels = new uint[field.Length * 2];
        for (int i = 0; i < field.Length; i++)
        {
            var v = field[i];
            voxels[i * 2]     = BitConverter.HalfToUInt16Bits((Half)v.X) | ((uint)BitConverter.HalfToUInt16Bits((Half)v.Y) << 16);
            voxels[i * 2 + 1] = BitConverter.HalfToUInt16Bits((Half)v.Z);
        }
        return voxels;
    }

    /// <summary>世界の位置のベクトル (vfxSim.shader の sampleVectorField と同じ。テスト用)</summary>
    public static Vector3 Sample(Vector3[] field, Vector3 position, float scale)
    {
        var g = position / MathF.Max(scale, 1e-3f) * Size;
        var fl = new Vector3(MathF.Floor(g.X), MathF.Floor(g.Y), MathF.Floor(g.Z));
        var f = g - fl;
        int wrap(float v) => (((int)v % Size) + Size) % Size;
        int x0 = wrap(fl.X), y0 = wrap(fl.Y), z0 = wrap(fl.Z);
        int x1 = (x0 + 1) % Size, y1 = (y0 + 1) % Size, z1 = (z0 + 1) % Size;
        Vector3 at(int x, int y, int z) => field[x + Size * (y + Size * z)];
        var a = Vector3.Lerp(Vector3.Lerp(at(x0, y0, z0), at(x1, y0, z0), f.X), Vector3.Lerp(at(x0, y1, z0), at(x1, y1, z0), f.X), f.Y);
        var b = Vector3.Lerp(Vector3.Lerp(at(x0, y0, z1), at(x1, y0, z1), f.X), Vector3.Lerp(at(x0, y1, z1), at(x1, y1, z1), f.X), f.Y);
        return Vector3.Lerp(a, b, f.Z);
    }
}
