using System.Numerics;
using ImGuiNET;

namespace GameEngine.Editor;

// ==========================================================================
// v4.4 (SD4) : 音 (GameObject > Audio / 選んだ AudioReverbZone の範囲)
//   作る : Audio Source (3D) / Audio Reverb Zone (エディターのカメラの前 5 m)
//   範囲 : 球 = 半径の球 (3 つの輪) + BlendDistance の外側 (薄い線) / 箱 = 箱の 12 本の辺 (+ 外側の箱)
//   v4.5 (SD5) : .soundevent.json を Hierarchy / シーンビューへ落とすと、その音のイベントを鳴らす AudioSource の物を作る
// ==========================================================================
internal sealed partial class EditorApp
{
    public enum AudioObjectKind { AudioSource, ReverbZone }

    internal AudioMixerWindow AudioMixerWindow => _audioMixer;   // 確認用

    /// <summary>音の物を作る (v4.4。エディターのカメラの前 5 m)</summary>
    public Entity CreateAudioObject(AudioObjectKind kind)
    {
        var forward  = Vector3.Transform(Vector3.UnitZ, cameraRotation);
        var position = _cameraPosition + forward * 5.0f;
        Entity entity;
        if (kind == AudioObjectKind.ReverbZone)
        {
            entity = World.CreateEntity("Audio Reverb Zone");
            World.Add(entity, new Transform(position));
            World.Add(entity, new AudioReverbZone());
        }
        else
        {
            entity = World.CreateEntity("Audio Source");
            World.Add(entity, new Transform(position));
            World.Add(entity, new AudioSource { Spatial = true });
        }
        Selected = entity;
        _undo.Record(new EntitiesEdit($"Create {World.Get<EntityInfo>(entity).Name}", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }

    /// <summary>v4.5 : 音のイベントを鳴らす AudioSource の物を作る (.soundevent.json を落とした時)。元に戻せる</summary>
    public Entity CreateSoundEventSource(AssetEntry asset, Vector3 position, Entity parent)
    {
        var ev = Engine.Assets.TryLoadSoundEvent(asset.Path);
        if (ev == null) return Entity.Null;
        var name = System.IO.Path.GetFileName(asset.Path);
        if (name.EndsWith(SoundEvent.Extension, StringComparison.OrdinalIgnoreCase)) name = name[..^SoundEvent.Extension.Length];
        var entity = World.CreateEntity(string.IsNullOrEmpty(name) ? "Audio Source" : name);
        World.Add(entity, new Transform(position) { Parent = parent.IsNull || !World.IsAlive(parent) ? Entity.Null : parent });
        World.Add(entity, new AudioSource { Spatial = true, Event = ev, Loop = ev.Loop, MinDistance = ev.MinDistance, MaxDistance = ev.MaxDistance, Rolloff = ev.Rolloff });
        Selected = entity;
        _undo.Record(new EntitiesEdit($"Create {World.Get<EntityInfo>(entity).Name}", SceneSerializer.Save(World, new[] { entity }), new List<Guid> { EditorWorld.IdOf(World, entity) }, create: true));
        return entity;
    }

    // GameObject > Audio
    private void drawAudioMenu()
    {
        if (!ImGui.BeginMenu("Audio")) return;
        if (ImGui.MenuItem("Audio Source"))      CreateAudioObject(AudioObjectKind.AudioSource);
        if (ImGui.MenuItem("Audio Reverb Zone")) CreateAudioObject(AudioObjectKind.ReverbZone);
        ImGui.Separator();
        if (ImGui.MenuItem("Audio Mixer...")) _audioMixer.Open(null);
        ImGui.EndMenu();
    }

    // 選んだ AudioReverbZone の範囲 (drawLightRange から)
    private void drawReverbZoneRange(SceneCamera camera, ImDrawListPtr draw, Matrix4x4 matrix)
    {
        if (!World.Has<AudioReverbZone>(_selected)) return;
        var zone = World.Get<AudioReverbZone>(_selected);
        const uint color = 0xFFE080C0, dim = 0x80E080C0;   // 紫 / 薄い紫
        var position = matrix.Translation;
        Matrix4x4.Decompose(matrix, out _, out var rotation, out _);   // 箱は向きだけ使う (拡大縮小は使わない)

        void line(Vector3 a, Vector3 b, uint c)
        {
            if (camera.Project(a, out var pa) && camera.Project(b, out var pb)) draw.AddLine(pa, pb, c, 1.5f);
        }
        void circle(Vector3 axisA, Vector3 axisB, float radius, uint c)
        {
            Vector2 previous = default;
            var hasPrevious = false;
            for (int i = 0; i <= 48; i++)
            {
                var a = i * MathF.Tau / 48;
                var ok = camera.Project(position + (axisA * MathF.Cos(a) + axisB * MathF.Sin(a)) * radius, out var point);
                if (ok && hasPrevious) draw.AddLine(previous, point, c, 1.5f);
                previous = point;
                hasPrevious = ok;
            }
        }
        void box(Vector3 half, uint c)
        {
            Vector3 corner(int i) => position + Vector3.Transform(new Vector3((i & 1) != 0 ? half.X : -half.X, (i & 2) != 0 ? half.Y : -half.Y, (i & 4) != 0 ? half.Z : -half.Z), rotation);
            for (int i = 0; i < 8; i++)
                for (int bit = 1; bit < 8; bit <<= 1)
                    if ((i & bit) == 0) line(corner(i), corner(i | bit), c);
        }

        if (zone.Shape == ReverbZoneShape.Box)
        {
            var half = Vector3.Abs(zone.Size) * 0.5f;
            box(half, color);
            if (zone.BlendDistance > 0.0f) box(half + new Vector3(zone.BlendDistance), dim);
        }
        else
        {
            var radius = MathF.Max(zone.Radius, 0.01f);
            circle(Vector3.UnitY, Vector3.UnitZ, radius, color);
            circle(Vector3.UnitX, Vector3.UnitZ, radius, color);
            circle(Vector3.UnitX, Vector3.UnitY, radius, color);
            if (zone.BlendDistance > 0.0f) circle(Vector3.UnitX, Vector3.UnitZ, radius + zone.BlendDistance, dim);
        }
    }
}
