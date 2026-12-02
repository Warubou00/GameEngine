namespace GameEngine;

// ==========================================================================
// v4.4 (SD4) : 音の全体の操作 (Behaviour から。engine.Audio と同じ物)
//   Audio.SetBusVolume("Music", 0.5f)  : バスの音量の倍率 (ゲームの設定の音量に)
//   Audio.TransitionTo("Pause", 0.5f) : ミキサーのスナップショットへ 0.5 秒で移る (null でミキサーの値へ戻る)
//   Audio.PauseAll("UI") / ResumeAll() : UI のバス以外の音を一時停止する (ポーズのメニュー)
//   バスの名前はミキサー (ProjectSettings の Audio > Mixer。無ければ Master / Music / SFX / Voice / UI / Reverb)
// ==========================================================================
public static class Audio
{
    private static AudioMixerRuntime? mixer => AudioSystem.Current?.Mixer;

    /// <summary>使っているミキサー (値を変えたら Changed() を呼ぶ)。音が使えない時は null</summary>
    public static AudioMixer? Mixer => mixer?.Mixer;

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
