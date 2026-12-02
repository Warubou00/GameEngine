using System.Numerics;

namespace GameEngine;

// ==========================================================================
// 聞く位置と全体の音量 (ED6)。シーンに 1 つ (普通はカメラと同じエンティティに付ける)
//   AudioSource.Spatial の音は、この位置 (無ければカメラの位置) からの距離で小さくなる
//   Volume は全部の音に掛かる (以前は engine.Audio.MasterVolume をコードで設定するだけだった)
//   v4.2 (SD2) : Transform の向き (前 +Z / 上 +Y) で左右 / 前後を決める (無ければカメラの向き)。動く速さはドップラーに使う
// ==========================================================================
[ComponentInfo(DisplayName = "Audio Listener", Category = "Audio")]
public struct AudioListener : IComponent
{
    [Range(0.0f, 2.0f)] public float Volume = 1.0f;
    // v4.2 : 全体のドップラーの強さ (各 AudioSource の DopplerLevel に掛かる。0 = 無し)
    [Range(0.0f, 5.0f)] public float DopplerFactor = 1.0f;

    public AudioListener()
    {
    }
}
