namespace GameEngine;

// ==========================================================================
// 音を鳴らす (Transform は要らない。Spatial にすると、聞く位置 (AudioListener) からの距離で小さくなる。左右の変化は無い)
//   付けると、AudioSystem が C++ 側にボイスを作る (AudioSource 1 つに 1 個)。外す / エンティティを削除すると C++ 側も削除される
//   鳴らす / 止める : world.Get<AudioSource>(entity).Play() / .Stop() (次の AudioSystem の更新で反映される)
//     v1.6 : Behaviour のフィールドに取っておいたコピー (AudioSource a = GetComponent<AudioSource>()) の Play() / Stop() でも鳴る
//   Volume / Loop は書き換えると、変わった時だけ C++ へ送られる
//   Loop を再生中に false にすると今の周の終わりで止まる。再生中に true にした時は次の Play から
//   v4.1 (SD1) : 一時停止 (Pause / UnPause) / 再生位置 (Time。読む / 書くと Seek) / ピッチ / パン / ローパス・ハイパス / Mute /
//               StartTime (Play の位置) / PlayOneShot (同じ AudioSource で何個でも重ねて鳴らす)。
//               Pitch / StereoPan / LowPass / HighPass / Mute も、変わった時だけ C++ へ送られる
// ==========================================================================
[ComponentInfo(DisplayName = "Audio Source", Category = "Audio")]
public struct AudioSource : IComponent
{
    public Sound Clip;
    public float Volume;        // 1 = そのまま、0 = 無音
    public bool  Loop;
    public bool  PlayOnStart;   // 付けて最初の更新で鳴らす (Clip を差し替えた時も)

    // 距離による音量 (ED6)。MinDistance までは Volume のまま、MaxDistance で 0 (間はまっすぐ下がる)。Transform が要る
    public bool  Spatial;
    public float MinDistance;
    public float MaxDistance;

    // ---------- v4.1 (SD1) ----------
    // 速さと高さ (1 = そのまま、2 = 1 オクターブ上で 2 倍速。0.001〜4)。PlayOneShot の音にも掛かる
    [Range(0.1f, 3.0f)] public float Pitch;
    // 左右 (-1 = 左だけ、0 = そのまま、1 = 右だけ)。振った側と反対の出力を弱める (ステレオの音は左右のバランス)
    [Range(-1.0f, 1.0f)] public float StereoPan;
    // ローパス / ハイパス (Hz。0 = 切)。1 次のフィルター (なだらか)。こもった音 (壁の向こう) / 細い音 (無線) に
    [Range(0.0f, 22000.0f)] public float LowPass;
    [Range(0.0f, 22000.0f)] public float HighPass;
    // 音を出さない (鳴らしている扱いのまま、位置も進む)
    public bool  Mute;
    // Play() で鳴らし始める位置 (秒)
    public float StartTime;

    internal AudioRequest Request;
    internal bool         Playing;    // 鳴らしている (一時停止中は false)
    internal bool         Paused;     // v4.1 : Pause() された
    internal float        PlayTime;   // v4.1 : 最後の更新の時の再生位置 (秒)
    internal bool         SeekPending;   // v4.1 : Time に書いた (次の更新で Seek。止まっていれば次の Play の位置)
    internal float        SeekTime;
    // 持ち主のエンティティ (v1.6。付けた時 / AudioSystem の更新で入る。保存しない)
    //   struct なので「AudioSource a = GetComponent<AudioSource>();」はコピーになる。コピーの Play() / Stop() / IsPlaying も
    //   この持ち主を通して本物へ届くようにする (以前はコピーの Request が書き換わるだけで、鳴らなかった)
    internal Entity       Owner;

    public AudioSource() : this(default(Sound))
    {
    }

    public AudioSource(Sound clip)
    {
        Clip        = clip;
        Volume      = 1.0f;
        Loop        = false;
        PlayOnStart = true;
        MinDistance = 2.0f;
        MaxDistance = 30.0f;
        Pitch       = 1.0f;
    }

    // 再生中か (最後まで鳴り終わる / Stop すると false。AudioSystem の更新の時に決まる)
    //   v1.6 : コピーからでも本物の状態を返す
    //   v4.1 : 一時停止中は false (Unity と同じ。IsPaused が true)
    public readonly bool IsPlaying => AudioSystem.IsPlayingOf(Owner, Playing);

    // v4.1 : Pause() されて止まっているか
    public readonly bool IsPaused => AudioSystem.IsPausedOf(Owner, Paused);

    // v4.1 : 再生位置 (秒。ループ中は周の中の位置)。書くとその位置へ飛ぶ (止まっている時は次の Play() がその位置から)
    //   読む値は最後の AudioSystem の更新の時の物 (1 フレーム分古い)
    public float Time
    {
        readonly get => AudioSystem.TimeOf(Owner, PlayTime);
        set
        {
            SeekPending = true;
            SeekTime    = Math.Max(0.0f, value);
            AudioSystem.Post(Owner, AudioRequest.Seek, SeekTime);
        }
    }

    // 最初から鳴らす (鳴っている時も最初に戻る)。v4.1 : StartTime (か Time に書いた位置) から
    //   v1.6 : フィールドに取っておいたコピーから呼んでも鳴る (Unity と同じ書き方)。Volume / Loop の書き換えは ref で (コピーには届かない)
    public void Play() { Request = AudioRequest.Play; AudioSystem.Post(Owner, AudioRequest.Play); }
    // 止める (PlayOneShot の音も止まる)
    public void Stop() { Request = AudioRequest.Stop; AudioSystem.Post(Owner, AudioRequest.Stop); }
    // v4.1 : 位置を残して止める / 続きから (PlayOneShot の音も)
    public void Pause()   { Request = AudioRequest.Pause;   AudioSystem.Post(Owner, AudioRequest.Pause); }
    public void UnPause() { Request = AudioRequest.UnPause; AudioSystem.Post(Owner, AudioRequest.UnPause); }

    // v4.1 : 別のボイスで 1 回鳴らす (Clip の音を止めない。何個でも重なる。Unity と同じ)。
    //   Volume × volumeScale / Pitch / StereoPan / フィルター / Spatial はこの AudioSource の物を使う。ループはしない
    //   付ける前の AudioSource (持ち主が無い) では鳴らない
    public readonly void PlayOneShot(Sound clip, float volumeScale = 1.0f) => AudioSystem.PostOneShot(Owner, clip, volumeScale);
}

internal enum AudioRequest : byte
{
    None,
    Play,
    Stop,
    Pause,     // v4.1
    UnPause,   // v4.1
    Seek,      // v4.1 (Post だけ。本物には SeekPending を立てる)
}
