using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v4.2 (SD2) : AudioSource の項目の下に出す物
//   - 距離の減衰のグラフ (Rolloff / MinDistance / MaxDistance。横 = 距離 0〜MaxDistance × 1.25、縦 = 大きさ 0〜1)
//   - 再生中は、聞く位置 (最初の AudioListener。無ければグラフに出さない) までの距離の印と、鳴っているか / 仮想ボイスか / 位置
// ==========================================================================
internal sealed partial class Inspector
{
    private void drawAudioSourceInfo(Entity entity)
    {
        var source = World.Get<AudioSource>(entity);
        if (!source.Spatial)
        {
            ImGui.TextDisabled("2D (turn on Spatial for 3D: position, rolloff, doppler, cone)");
        }
        else
        {
            var max = MathF.Max(source.MaxDistance, 0.01f);
            var range = max * 1.25f;
            var width = MathF.Max(ImGui.GetContentRegionAvail().X, 120.0f);
            var size = new Vector2(width, 70.0f);
            var min = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(min, min + size, 0xFF202020);
            draw.AddRect(min, min + size, 0xFF505050);
            Vector2 at(float distance, float gain) => min + new Vector2(distance / range * size.X, (1.0f - gain) * (size.Y - 4.0f) + 2.0f);
            // Min / Max の線
            var minX = at(Math.Clamp(source.MinDistance, 0.0f, max), 0).X;
            var maxX = at(max, 0).X;
            draw.AddLine(new Vector2(minX, min.Y), new Vector2(minX, min.Y + size.Y), 0xFF808040);
            draw.AddLine(new Vector2(maxX, min.Y), new Vector2(maxX, min.Y + size.Y), 0xFF4040A0);
            // 曲線
            const int Steps = 96;
            var previous = at(0, source.Attenuation(0));
            for (int i = 1; i <= Steps; i++)
            {
                var d = range * i / Steps;
                var point = at(d, source.Attenuation(d));
                draw.AddLine(previous, point, 0xFFFFC040, 1.5f);
                previous = point;
            }
            // 聞く位置までの距離 (再生中 / AudioListener と Transform がある時)
            var listenerDistance = listenerDistanceOf(entity);
            if (listenerDistance is { } ld)
            {
                var x = at(MathF.Min(ld, range), 0).X;
                draw.AddLine(new Vector2(x, min.Y), new Vector2(x, min.Y + size.Y), 0xFF40FF40, 1.5f);
            }
            ImGui.Dummy(size);
            ImGui.TextDisabled($"{source.Rolloff}: 1 until {source.MinDistance:0.##} m" +
                (source.Rolloff == AudioRolloff.Linear ? $", 0 at {max:0.##} m" : $", {source.Attenuation(max):0.###} at {max:0.##} m and beyond") +
                (listenerDistance is { } l ? $"  |  listener {l:0.#} m → {source.Attenuation(l):0.###}" : ""));
        }
        if (_engine.IsPlaying && source.IsPlaying)
        {
            var state = source.IsVirtual ? "virtual (not heard: over the voice limit or out of range)" : "playing";
            ImGui.TextDisabled($"{state}  {source.Time:0.00} s");
        }
        else if (_engine.IsPlaying && source.IsPaused) ImGui.TextDisabled($"paused  {source.Time:0.00} s");
    }

    // 最初の有効な AudioListener (Transform あり) までの距離
    private float? listenerDistanceOf(Entity entity)
    {
        if (!World.Has<Transform>(entity)) return null;
        var listeners = World.GetPool<AudioListener>();
        var transforms = World.GetPool<Transform>();
        for (int i = 0; i < listeners.Count; i++)
        {
            var e = listeners.Entities[i];
            if (!World.IsActive(e) || !transforms.Has(e.Id)) continue;
            return Vector3.Distance(Hierarchy.GetWorldMatrix(World, e).Translation, Hierarchy.GetWorldMatrix(World, entity).Translation);
        }
        return null;
    }
}
