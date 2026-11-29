using System.Numerics;
using GameEngine.Rendering;

namespace GameEngine;

// ==========================================================================
// v2.7 : 物のアウトライン (MeshRenderer と一緒に付ける)
//   付けた物の形の周りを Color で Width ピクセル塗る (ポストエフェクトの Object Outline。プロファイルが無くても効く)
//   ThroughWalls : 他の物に隠れている所もアウトラインを出す (壁の向こうの味方 / 選んだ物の強調など)
//   色 / 太さ / ThroughWalls の組ごとに番号 (1〜63) を振って、C++ の物の印 (Flags の bit 8〜) に入れる。組は 63 まで
// ==========================================================================
[ComponentInfo(Category = "Rendering")]
public struct Outline : IComponent
{
    [Tooltip("Linear color. Alpha = opacity")] public Vector4 Color = new(1.0f, 0.6f, 0.1f, 1.0f);
    [Range(1.0f, 16.0f), Tooltip("Width in pixels at 720p (scaled with the screen height)")] public float Width = 3.0f;
    [Tooltip("Also draw the outline where other objects hide this one")] public bool ThroughWalls = false;

    public Outline()
    {
    }
}

/// <summary>v2.7 : アウトラインの組 (色 / 太さ / ThroughWalls) と番号 (1〜63)。RenderSyncSystem が振り、Object Outline が読む</summary>
public static class OutlineSlots
{
    public const int MaxSlots = 63;

    private static readonly Dictionary<(Vector4 Color, float Width), int> _slots = new();
    private static readonly Vector4[] _table = new Vector4[MaxSlots + 1];   // 番号 → (色 rgb × α, 太さ)。0 は使わない
    private static int _activeFrameCount;
    private static int _counting;

    /// <summary>今あるアウトラインの物の数 (前のフレームで数えた物。0 なら Object Outline は描かない)</summary>
    public static int ActiveCount => _activeFrameCount;

    /// <summary>番号の数 (使った組の数)</summary>
    public static int SlotCount => _slots.Count;

    /// <summary>番号 → 色 (rgb は線形、a = 不透明度) と太さ (Object Outline が値の塊に入れる)</summary>
    internal static ReadOnlySpan<Vector4> Table => _table.AsSpan(0, _slots.Count + 1);
    internal static float MaxWidth { get; private set; } = 1.0f;

    /// <summary>番号を返す (無ければ足す。63 を超えたら 63 番を使い回す)</summary>
    internal static int SlotOf(in Outline outline)
    {
        var key = (outline.Color, MathF.Round(Math.Clamp(outline.Width, 1.0f, 16.0f), 2));
        if (_slots.TryGetValue(key, out var slot)) return slot;
        if (_slots.Count >= MaxSlots) return MaxSlots;
        slot = _slots.Count + 1;
        _slots[key] = slot;
        _table[slot] = new Vector4(outline.Color.X, outline.Color.Y, outline.Color.Z, key.Item2);
        _alphas[slot] = Math.Clamp(outline.Color.W, 0.0f, 1.0f);
        MaxWidth = MathF.Max(MaxWidth, key.Item2);
        return slot;
    }

    private static readonly float[] _alphas = new float[MaxSlots + 1];
    internal static float AlphaOf(int slot) => slot >= 0 && slot < _alphas.Length ? _alphas[slot] : 1.0f;

    // RenderSyncSystem : フレームごとに数える
    internal static void BeginCount() => _counting = 0;
    internal static void Count() => _counting++;
    internal static void EndCount()
    {
        _activeFrameCount = _counting;
    }
}
