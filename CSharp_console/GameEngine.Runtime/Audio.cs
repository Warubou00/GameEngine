namespace GameEngine;

// ==========================================================================
// v4.4 (SD4) : 音の全体の操作 (Behaviour から。engine.Audio と同じ物)
//   Audio.SetBusVolume("Music", 0.5f)  : バスの音量の倍率 (ゲームの設定の音量に)
//   Audio.TransitionTo("Pause", 0.5f) : ミキサーのスナップショットへ 0.5 秒で移る (null でミキサーの値へ戻る)
//   Audio.PauseAll("UI") / ResumeAll() : UI のバス以外の音を一時停止する (ポーズのメニュー)
//   バスの名前はミキサー (ProjectSettings の Audio > Mixer。無ければ Master / Music / SFX / Voice / UI / Reverb)
//   v4.5 (SD5) :
//   Audio.PlayOneShot(sound / soundEvent [, position], volume) : AudioSource 無しで 1 回鳴らす (位置を付けると 3D)。戻り値 = インスタンスの番号 (0 = 鳴らさなかった)
//   Audio.PlayMusic(sound / soundEvent, crossFade) : BGM を替える (前の BGM と crossFade 秒で入れ替わる。ループする。Music のバス)
//   Audio.SetParameter("Surface", 2) : Switch の音のイベントが使う全体の値
// ==========================================================================
public static class Audio
{
    private static AudioMixerRuntime? mixer => AudioSystem.Current?.Mixer;
    private static AudioSystem? system => AudioSystem.Current;

    // ---------- v4.5 : 鳴らす ----------
    /// <summary>AudioSource 無しで 1 回鳴らす (2D。SFX のバス)。戻り値 = インスタンスの番号 (0 = 鳴らさなかった)</summary>
    public static int PlayOneShot(Sound sound, float volume = 1.0f) => system?.PlayGlobal(null, sound, null, volume) ?? 0;
    /// <summary>その位置で 1 回鳴らす (3D。MinDistance 1 / MaxDistance 50 / Inverse)</summary>
    public static int PlayOneShot(Sound sound, System.Numerics.Vector3 position, float volume = 1.0f) => system?.PlayGlobal(null, sound, position, volume) ?? 0;
    /// <summary>音のイベントを 1 回鳴らす (MaxInstances / Cooldown で鳴らさない時は 0)</summary>
    public static int PlayOneShot(SoundEvent soundEvent, float volume = 1.0f) => soundEvent == null ? 0 : system?.PlayGlobal(soundEvent, default, null, volume) ?? 0;
    /// <summary>音のイベントをその位置で 1 回鳴らす (3D はイベントの MinDistance / MaxDistance / Rolloff)</summary>
    public static int PlayOneShot(SoundEvent soundEvent, System.Numerics.Vector3 position, float volume = 1.0f) => soundEvent == null ? 0 : system?.PlayGlobal(soundEvent, default, position, volume) ?? 0;
    /// <summary>鳴らした物を止める (fade 秒で小さくしてから)</summary>
    public static void Stop(int instance, float fade = 0.0f) => system?.StopInstance(instance, fade);
    /// <summary>その番号の音が鳴っているか (遅らせて待っている / 止めている途中も true)</summary>
    public static bool IsPlaying(int instance) => system?.IsInstancePlaying(instance) ?? false;
    /// <summary>その番号の音の今の音量の倍率 (揺らぎ × フェード × volume。無ければ -1)</summary>
    public static float GetInstanceVolume(int instance) => system?.InstanceVolume(instance) ?? -1.0f;
    /// <summary>その音のイベントの鳴っているインスタンスの数</summary>
    public static int InstanceCount(SoundEvent soundEvent) => soundEvent == null ? 0 : system?.InstanceCount(soundEvent) ?? 0;

    // ---------- v4.5 : BGM ----------
    /// <summary>BGM を替える (前の BGM は crossFade 秒で小さくして止め、これを crossFade 秒で大きくする。同じ物が鳴っていれば何もしない)</summary>
    public static int PlayMusic(Sound sound, float crossFade = 1.0f) => system?.PlayMusic(null, sound, crossFade) ?? 0;
    public static int PlayMusic(SoundEvent soundEvent, float crossFade = 1.0f) => soundEvent == null ? 0 : system?.PlayMusic(soundEvent, default, crossFade) ?? 0;
    /// <summary>BGM を fade 秒で止める</summary>
    public static void StopMusic(float fade = 1.0f) => system?.StopMusic(fade);
    /// <summary>今の BGM のインスタンスの番号 (0 = 無し)</summary>
    public static int MusicInstance => system?.MusicInstance ?? 0;

    // ---------- v4.5 : パラメーター ----------
    /// <summary>Switch の音のイベントが使う全体の値 (次に鳴らす時から)</summary>
    public static void SetParameter(string name, float value) => system?.SetParameter(name, value);
    public static float GetParameter(string name) => system?.GetParameter(name) ?? 0.0f;

    /// <summary>使っているミキサー (値を変えたら Changed() を呼ぶ)。音が使えない時は null</summary>
    public static AudioMixer? Mixer => mixer?.Mixer;

    /// <summary>
    /// v5.0 : この再生の間だけ、プロジェクトの (ProjectSettings の Audio &gt; Mixer の) 代わりに使うミキサー。null で戻す。
    /// 再生を終える (エディターの Stop) とプロジェクトのミキサーに戻る。シーンに .mixer.json の欄 (AudioMixer?) を作って入れて使う
    /// </summary>
    public static void UseMixer(AudioMixer? mixer) => system?.UseMixer(mixer);

    /// <summary>バスの音量の倍率 (1 = そのまま)。無いバスなら false</summary>
    public static bool SetBusVolume(string bus, float volume) => mixer?.SetBusVolume(bus, volume) ?? false;
    public static float GetBusVolume(string bus) => mixer?.GetBusVolume(bus) ?? 0.0f;
    /// <summary>バスを消音する (ミキサーの Mute とは別)</summary>
    public static bool SetBusMute(string bus, bool mute) => mixer?.SetBusMute(bus, mute) ?? false;
    public static bool GetBusMute(string bus) => mixer?.GetBusMute(bus) ?? false;
    /// <summary>スナップショットへ seconds 秒で移る (null = ミキサーの値へ)。見つからなければ false</summary>
    public static bool TransitionTo(string? snapshot, float seconds = 0.0f) => mixer?.TransitionTo(snapshot, seconds) ?? false;
    public static string? CurrentSnapshot => mixer?.CurrentSnapshot;
    /// <summary>except のバス (とその子) 以外の音を一時停止する (位置は残る)</summary>
    public static void PauseAll(params string[] except) => mixer?.PauseAll(except);
    public static void ResumeAll() => mixer?.ResumeAll();
    public static bool IsPausedAll => mixer?.IsPaused ?? false;
    /// <summary>バスのメーター (初めて読んだバスは次のフレームから値が出る)</summary>
    public static AudioBusMeter GetBusMeter(string bus) => mixer?.ReadMeter(bus) ?? default;
}
