namespace GameEngine;

// ==========================================================================
// v5.8 VX8 : 書き出したゲームの VFX (.vfx.bin)。UserDataBinary と同じ形 (Brotli + 混ぜ + HMAC)、印だけ違う ("TSMGVFX\0")
//   Build Game が .vfx.json をこれにする。ゲームのコード / シーンは今まで通り .vfx.json の名前で読む (無ければ .vfx.bin を探す)
//   strip : その品質の段より上の MinQuality のエミッターを入れない (子のエミッターへのつながりも外す)
//   グラフのカーネル (DXIL) は入れない (Library/VfxKernels を別に写す)
// ==========================================================================
public static class VfxBinary
{
    public const string Extension = ".vfx.bin";
    internal static readonly byte[] Magic = "TSMGVFX\0"u8.ToArray();

    /// <summary>.vfx.bin の中身か (印を見る)</summary>
    public static bool IsBinary(ReadOnlySpan<byte> data) => UserDataBinary.IsBinary(data, Magic);

    /// <summary>.vfx.json のパス → .vfx.bin のパス</summary>
    public static string BinaryPathOf(string jsonPath) =>
        jsonPath.EndsWith(VisualEffectAsset.Extension, StringComparison.OrdinalIgnoreCase) ? jsonPath[..^VisualEffectAsset.Extension.Length] + Extension : jsonPath + ".bin";

    /// <summary>.vfx.bin のパス → .vfx.json のパス (ゲームのコード / シーンが使う名前)</summary>
    public static string JsonPathOf(string binaryPath) =>
        binaryPath.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? binaryPath[..^Extension.Length] + VisualEffectAsset.Extension : binaryPath;

    /// <summary>アセット → .vfx.bin の中身。strip を渡すと、それより上の品質の段のエミッターを外す (外した数は removed)</summary>
    public static byte[] Encode(VisualEffectAsset asset, VfxQuality? strip, out int removed)
    {
        var copy = VisualEffectAsset.FromJson(asset.ToJson(), asset.Path);
        removed = 0;
        if (strip is { } limit)
        {
            var gone = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in copy.Emitters) if (e.MinQuality > limit) gone.Add(e.Name);
            removed = copy.Emitters.RemoveAll(e => e.MinQuality > limit);
            if (gone.Count > 0)
                foreach (var e in copy.Emitters)
                    if (e.Events != null)
                        foreach (var trigger in e.Events)
                            if (gone.Contains(trigger.Emitter)) trigger.Emitter = "";
        }
        return UserDataBinary.Encode(copy.ToJson(), 11, Magic);
    }

    public static byte[] Encode(VisualEffectAsset asset, VfxQuality? strip = null) => Encode(asset, strip, out _);

    /// <summary>.vfx.bin の中身 → アセット (壊れていれば InvalidDataException)</summary>
    public static VisualEffectAsset Decode(byte[] data, string? path = null) => VisualEffectAsset.FromJson(UserDataBinary.Decode(data, Magic), path);

    /// <summary>.vfx.json / .vfx.bin のどちらの中身でも読む</summary>
    public static VisualEffectAsset FromBytes(byte[] data, string? path = null) =>
        IsBinary(data) ? Decode(data, path) : VisualEffectAsset.FromJson(System.Text.Encoding.UTF8.GetString(data).TrimStart('﻿'), path);
}
