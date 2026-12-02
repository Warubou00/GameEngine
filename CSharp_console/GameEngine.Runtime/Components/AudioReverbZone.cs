using System.Numerics;

namespace GameEngine;

// ==========================================================================
// v4.4 (SD4) : リバーブのゾーン (Unity の Audio Reverb Zone)。Transform の位置 (と向き) に置く
//   聞く位置 (AudioListener。無ければカメラ) が入っている一番強いゾーンのプリセットを、ミキサーの ReverbZoneBus (既定 "Reverb") の
//   最初の Reverb に入れ、そのバスの音量を強さにする。境目は BlendDistance (外側へ) で 0 になるまで混ぜる
//   シーンにゾーンがある間、3D (Spatial) の AudioSource は ReverbSend の大きさでリバーブのバスへも送る (2D の音は送らない)
//   ゾーンの外ではリバーブを止める (XAudio2 の処理が軽くなる)
// ==========================================================================
[ComponentInfo(DisplayName = "Audio Reverb Zone", Category = "Audio")]
public struct AudioReverbZone : IComponent
{
    public ReverbZoneShape Shape;
    /// <summary>球の半径 (m)</summary>
    [Range(0.0f, 500.0f)] public float Radius;
    /// <summary>箱の大きさ (m。Transform の向きに合わせる。拡大縮小は使わない)</summary>
    public Vector3 Size;
    /// <summary>外側へ混ぜる幅 (m。0 = 境目で切り替わる)</summary>
    [Range(0.0f, 100.0f)] public float BlendDistance;
    public ReverbPreset Preset;
    /// <summary>強さ (0〜1。リバーブのバスの音量に掛ける)</summary>
    [Range(0.0f, 1.0f)] public float Strength;

    public AudioReverbZone()
    {
        Shape = ReverbZoneShape.Sphere;
        Radius = 10.0f;
        Size = new Vector3(10.0f, 5.0f, 10.0f);
        BlendDistance = 2.0f;
        Preset = ReverbPreset.Generic;
        Strength = 1.0f;
    }

    /// <summary>その位置での重み (0〜1。中 = 1、BlendDistance の外 = 0)。center / rotation はゾーンの Transform</summary>
    public readonly float WeightAt(Vector3 point, Vector3 center, Quaternion rotation)
    {
        float outside;
        if (Shape == ReverbZoneShape.Box)
        {
            var local = Vector3.Transform(point - center, Quaternion.Inverse(rotation));
            var half = Vector3.Abs(Size) * 0.5f;
            var d = Vector3.Max(Vector3.Abs(local) - half, Vector3.Zero);
            outside = d.Length();
        }
        else outside = Vector3.Distance(point, center) - MathF.Max(0.0f, Radius);
        if (outside <= 0.0f) return 1.0f;
        if (BlendDistance <= 0.0f || outside >= BlendDistance) return 0.0f;
        return 1.0f - outside / BlendDistance;
    }
}

public enum ReverbZoneShape
{
    Sphere,
    Box,
}
