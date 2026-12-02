/***********************************************************************************
* @file    XAudio.h
* @brief   XAudio2 の管理 (サウンドの読み込み / ボイスの作成・再生・破棄)
* @details Audio.dll の中身。C# からは audioDll.cpp の C ABI 経由で使う
*          - サウンド (読み込んだ PCM) とボイス (再生する物。AudioSource 1 つに 1 個) はハンドル (uint32) で扱う
*          - ハンドルは「番号 (下位 16bit) + 世代 (上位 16bit)」。破棄した後の古いハンドルは無視される
*          - 呼び出しは 1 つのスレッド (C# のメインスレッド) から行う。XAudio2 のコールバックは使わない
*          以前は Initialize / CreateSourceVoiceWAV / CreateAudioBuffers だけで、ボイスやバッファの寿命は
*          使う側 (Engine/main.cpp) が管理し、IXAudio2 / マスターボイスは解放されていなかった
*
* @author  Keigo Onari
* @date    2026/12/02
* @version v_1.5.0 (v4.4 SD4 : バス (サブミックスボイスの木) / エフェクト / メーター / ボイスの出力先とリバーブへの送り)
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
*
* @note
************************************************************************************/

#pragma once
#ifndef XAUDIO_H_
#define XAUDIO_H_

/******************************************************************
* Include Headers
******************************************************************/
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <xaudio2.h>
#include <x3daudio.h>
#include <vector>
#include <memory>
#include <string>
#include "common.h"
#include "soundLoaderBase.h"
#include "soundStream.h"
#include "audioEffects.h"
// 以前は winmm.lib もリンクしていたが、使っていないので外した
#pragma comment(lib, "xaudio2.lib")

namespace Audio
{
    // ==========================================================================
    // v4.1 (SD1) : 1 フレームに 1 回まとめて送る / 受け取る (C# の AudioNativeMethods と同じ並び)
    // ==========================================================================

    // VoiceUpdate::flags (変わった物 / 頼みだけ立てる。0 なら状態を調べるだけ)
    enum VoiceUpdateFlags : uint32_t
    {
        VOICE_SET_VOLUME = 1u << 0,
        VOICE_SET_PITCH  = 1u << 1,
        VOICE_SET_PAN    = 1u << 2,
        VOICE_SET_FILTER = 1u << 3,   // lowPassHz / highPassHz (0 = 切)
        VOICE_LOOP_ON    = 1u << 4,
        VOICE_LOOP_OFF   = 1u << 5,
        VOICE_STOP       = 1u << 6,
        VOICE_PLAY       = 1u << 7,   // time (秒) の位置から鳴らす
        VOICE_SEEK       = 1u << 8,   // time (秒) へ飛ぶ (鳴っていない時は何もしない)
        VOICE_PAUSE      = 1u << 9,
        VOICE_RESUME     = 1u << 10,
        // v4.2 (SD2)
        VOICE_SET_3D     = 1u << 11,  // Voice3D (同じ番号の要素) とリスナーから定位 / 距離の減衰 / コーン / ドップラーを計算する (3D の音は毎フレーム)
        VOICE_SET_2D     = 1u << 12,  // 3D を切る (パンだけの行列 / ドップラー 1 に戻す)
        VOICE_VIRTUALIZE = 1u << 13,  // 仮想ボイスにする (XAudio2 のボイスを止める。位置は C# が進める)
        VOICE_REALIZE    = 1u << 14,  // 実ボイスに戻す (SEEK と一緒に送って、C# の位置から続ける)
    };

    // v4.2 (SD2) : 3D の音 (VoiceUpdate と同じ並びの配列。VOICE_SET_3D の要素だけ読む)。64 バイト
    struct Voice3D
    {
        float    position[3];
        float    minDistance;      // ここまでは減衰しない (m)
        float    velocity[3];      // m/s (ドップラー)
        float    maxDistance;      // Linear はここで 0。Inverse / InverseSquare はここから先は同じ大きさ
        float    front[3];         // 向き (コーン / ステレオの音)
        float    spatialBlend;     // 0 = 2D (パンだけ) 〜 1 = 3D
        float    top[3];
        float    dopplerLevel;     // 0 = ドップラー無し
        float    coneInnerAngle;   // 度 (360 = コーン無し)
        float    coneOuterAngle;   // 度
        float    coneOuterVolume;  // 外側の音量 (0〜1)
        uint32_t rolloff;          // ROLLOFF_*
    };

    enum Rolloff : uint32_t
    {
        ROLLOFF_LINEAR        = 0,   // min まで 1、max で 0 (まっすぐ)
        ROLLOFF_INVERSE       = 1,   // min / 距離 (Unity の Logarithmic)
        ROLLOFF_INVERSE_SQUARE= 2,   // (min / 距離)^2
    };

    // リスナー (1 つ)。64 バイト
    struct ListenerParams
    {
        float position[3];
        float dopplerFactor;   // 全体のドップラーの強さ (1 = そのまま)
        float velocity[3];
        float reserved0;
        float front[3];
        float reserved1;
        float top[3];
        float reserved2;
    };

    // 確認用 (テスト / デバッグ表示)。今の出力の左右の大きさ・周波数の比
    struct VoiceDebug
    {
        float   left;            // 前の左への出力の大きさ (行列の和。音量は掛けない)
        float   right;
        float   total;           // 全部の出力の和 (距離の減衰 / コーンを含む)
        float   frequencyRatio;  // 今の周波数の比 (ピッチ × ドップラー)
        float   volume;
        uint8_t valid;
        uint8_t running;         // XAudio2 のボイスが鳴っている
        uint8_t virtualized;
        uint8_t spatial;
    };

    struct VoiceUpdate
    {
        uint32_t voice;
        uint32_t flags;
        float    volume;
        float    pitch;        // 周波数の比 (1 = そのまま。1/1024〜4)
        float    pan;          // -1 (左) 〜 1 (右)
        float    lowPassHz;    // 0 = 切
        float    highPassHz;   // 0 = 切
        float    time;         // PLAY / SEEK の位置 (秒)
    };

    struct VoiceStatus
    {
        uint8_t playing;   // 鳴らしている (一時停止中も 1。鳴り終わる / Stop で 0)
        uint8_t paused;    // Pause された (ゲーム全体の一時停止は含まない)
        uint8_t valid;     // ハンドルが生きている
        uint8_t reserved;
        float   time;      // 再生位置 (秒。ループ中は周の中の位置)
    };

    struct AudioStats
    {
        uint32_t sounds;            // 読み込んだサウンド
        uint32_t voices;            // 作ったボイス
        uint32_t voicesPlaying;     // 鳴らしている (一時停止中を含む)
        uint32_t activeSourceVoices;// XAudio2 が処理しているボイス (GetPerformanceData)
        uint64_t soundBytes;        // サウンドのメモリ (ファイル全体)
        uint64_t audioCycles;       // 前に調べてから XAudio2 の処理に使った CPU のサイクル
        uint64_t totalCycles;       // 前に調べてから経った時間 (audioCycles と同じ単位。audio / total = 処理のスレッドの使用率。スレッドが複数なら足した物)
        uint32_t glitches;          // 音が途切れた回数 (エンジンを作ってから)
        uint32_t latencySamples;    // 今の遅延 (サンプル)
        uint32_t sampleRate;        // マスターボイスの周波数
        uint32_t outputChannels;    // マスターボイスのチャンネル数
        uint8_t  gamePaused;
        uint8_t  reserved[7];
        // v4.3 (SD3)
        uint32_t streams;           // 鳴らしているストリーム
        uint32_t streamStarves;     // ストリームのバッファが間に合わなかった回数 (エンジンを作ってから)
        uint64_t streamMemoryBytes; // ストリームのバッファ / 解凍の作業領域
        uint64_t streamBusyTicks;   // 前に調べてからストリームのスレッドが働いた時間 (totalCycles と同じ単位)
        // v4.4 (SD4)
        uint32_t buses;             // 作ったバス
        uint32_t busEffects;        // バスに付けたエフェクト (メーターは数えない)
    };

    // v4.4 (SD4) : バスのメーター (前の XAudio2 の処理 (約 10 ms) の値。全チャンネルの最大)
    struct BusMeter
    {
        float peak;   // 0〜 (1 = 0 dBFS)
        float rms;
    };

    // v4.3 (SD3) : 読み込みの設定 (C# の AudioNativeMethods.SoundLoadDesc と同じ並び)。24 バイト
    struct SoundLoadDesc
    {
        uint32_t loadType;     // Library::Sound::Loader::LoadType (0 = Auto)
        uint32_t flags;        // 今は使わない (0)
        double   loopStart;    // 秒。loopEnd > 0 の時だけ使う (ファイルのループ点の代わり)
        double   loopEnd;
    };

    // v4.3 (SD3) : 読み込んだサウンドの情報。64 バイト
    struct SoundInfo
    {
        float    length;        // 秒
        uint32_t channels;
        uint32_t sampleRate;
        uint32_t loadType;      // 実際の読み方 (Decompress / Compressed / Stream)
        uint32_t codec;         // ファイルの形 (Codec)
        uint32_t bitsPerSample; // ファイルの (OGG は 0)
        uint64_t lengthFrames;
        uint64_t loopStart;     // フレーム (loopEnd 0 = ループ点無し)
        uint64_t loopEnd;
        uint64_t memoryBytes;   // メモリに持っている大きさ (ストリームのバッファは含まない)
        uint64_t fileBytes;
    };

    class XAudio
    {
    public:          /*---コンストラクタ・デストラクタ---*/
        XAudio() = default;
        ~XAudio() { Shutdown(); }   // 以前は空で、何も解放していなかった
        XAudio(const XAudio&) = delete;
        XAudio& operator=(const XAudio&) = delete;

    public:          /*---クラスメソッド---*/

        /***********************************************************************************
         * @brief 初期化 (XAudio2 とマスターボイス)
         * @details 失敗しても (音の出る機器が無い等) サウンドの読み込みはできる。再生だけができない
         * @return bool 再生できる状態になったか
         ************************************************************************************/
        bool Initialize();

        /***********************************************************************************
         * @brief 終了 (全てのボイス → マスターボイス → XAudio2 の順に解放)
         ************************************************************************************/
        void Shutdown();

        bool IsAvailable() const { return _pXAudio2 != nullptr && _pMasterVoice != nullptr; }
        void SetMasterVolume(float volume);

        /***********************************************************************************
         * @brief 音の処理を止める / 再開する (v1.8 : ウィンドウが後ろにある間、XAudio2 の処理のスレッドを止めて CPU を休ませる)
         * @details StopEngine / StartEngine。ボイスの再生位置はそのまま残り、再開するとその続きから鳴る
         ************************************************************************************/
        void Suspend();
        void Resume();

        /***********************************************************************************
         * @brief サウンド (wav) の読み込み
         * @return サウンドのハンドル (失敗時 INVALID_HANDLE)
         ************************************************************************************/
        uint32_t LoadSound(const wchar_t* filePath);

        // v4.3 (SD3) : 読み方 / ループ点を付けて読む (desc が null なら Auto)。info は null 可
        uint32_t LoadSoundEx(const wchar_t* filePath, const SoundLoadDesc* desc, SoundInfo* info);
        // 同じハンドルのまま読み直す (ファイルが変わった時。このサウンドのボイスは破棄する)。失敗時は前のまま
        bool ReloadSound(uint32_t sound, const wchar_t* filePath, const SoundLoadDesc* desc, SoundInfo* info);
        bool GetSoundInfo(uint32_t sound, SoundInfo* info) const;
        // 波形 (チャンネルごとに columns 個の最小 / 最大)。返り値 = チャンネル数
        uint32_t GetWaveform(uint32_t sound, uint32_t columns, float* outMinMax, uint64_t capacity) const;
        // 全部を float に解凍する (out が null なら長さ)
        uint64_t DecodeSound(uint32_t sound, float* out, uint64_t maxFrames) const;
        const std::string& LastError() const { return _lastError; }

        /***********************************************************************************
         * @brief サウンドの破棄 (このサウンドを使っているボイスも破棄する)
         ************************************************************************************/
        void DestroySound(uint32_t sound);

        // サウンドの長さ (秒。無効なハンドルなら 0)
        float GetSoundLength(uint32_t sound) const;

        /***********************************************************************************
         * @brief ボイスの作成 (サウンドの形式でソースボイスを作る。再生はしない)
         * @return ボイスのハンドル (失敗時 / 再生できない環境では INVALID_HANDLE)
         ************************************************************************************/
        uint32_t CreateVoice(uint32_t sound);
        void DestroyVoice(uint32_t voice);

        // 最初から再生する (再生中でも最初に戻る)
        bool Play(uint32_t voice);
        void Stop(uint32_t voice);
        void SetVolume(uint32_t voice, float volume);
        // 再生中にループを切ると、今の周の終わりで止まる。再生中にループを付けた時は次の Play から
        void SetLoop(uint32_t voice, bool loop);
        // v4.3 (SD3) : ゲームの一時停止 (SetGamePaused) の間も鳴らすか (エディターの試聴用。既定 false)
        void SetIgnoreGamePause(uint32_t voice, bool ignore);
        // 再生中か (最後まで鳴り終わったら false)。まとめて調べる (outPlaying は 0 / 1)
        void GetPlaying(const uint32_t* voices, uint32_t count, uint8_t* outPlaying);

        // ---------- v4.1 (SD1) ----------
        // 位置 (秒) から鳴らす。Play(voice) は PlayAt(voice, 0)
        bool PlayAt(uint32_t voice, float seconds);
        // 位置を残して止める / 続きから鳴らす (以前は Stop で位置を捨てるしかなかった)
        void Pause(uint32_t voice);
        void Resume(uint32_t voice);
        // 鳴らしている物の位置を変える (鳴っていない時は false)
        bool Seek(uint32_t voice, float seconds);
        float GetTime(uint32_t voice);
        void SetPitch(uint32_t voice, float ratio);
        void SetPan(uint32_t voice, float pan);
        void SetFilter(uint32_t voice, float lowPassHz, float highPassHz);
        // まとめて反映して、状態を返す (results は count 個。null なら返さない)
        void Update(const VoiceUpdate* updates, uint32_t count, VoiceStatus* results);
        // ゲーム全体の一時停止 (エディターの Pause)。Pause された物とは別に覚えるので、戻しても Pause された物は止まったまま
        void SetGamePaused(bool paused);
        void GetStats(AudioStats* out);

        // ---------- v4.2 (SD2) ----------
        // Update + 3D (spatial は updates と同じ数の配列。null なら 3D は無し)。listener が null なら前のリスナーのまま
        void UpdateEx(const VoiceUpdate* updates, const Voice3D* spatial, uint32_t count, const ListenerParams* listener, VoiceStatus* results);
        void SetListener(const ListenerParams& listener);
        void GetVoiceDebug(uint32_t voice, VoiceDebug* out);

        // ---------- v4.4 (SD4) : バス (サブミックスボイス) ----------
        // parent = INVALID_HANDLE ならマスター (出力) へ。channels 0 = 出力と同じ (Reverb を持つバスは 2 になる)
        uint32_t CreateBus(uint32_t parent, uint32_t channels);
        // 中のボイスはマスターへ、子のバスは親へつなぎ直す
        void DestroyBus(uint32_t bus);
        void SetBusVolume(uint32_t bus, float volume);
        // エフェクトを並べ直す (種類と数が同じなら値だけ。Reverb の有無が変わるとバスを作り直す (ハンドルは同じ))
        bool SetBusEffects(uint32_t bus, const EffectDesc* effects, uint32_t count);
        // そのバスへ直接出しているボイスを一時停止する (Audio.PauseAll(except) 用。子のバスには効かない)
        void SetBusPaused(uint32_t bus, bool paused);
        // メーターを動かす / 止める (止めている間は XAudio2 の処理が少し軽い)
        void SetBusMeter(uint32_t bus, bool enabled);
        void GetBusMeters(const uint32_t* buses, uint32_t count, BusMeter* out);
        uint32_t GetBusChannels(uint32_t bus);
        // ボイスの出力先 (INVALID_HANDLE = マスター) とリバーブへの送り (reverbBus = INVALID か level 0 で送らない)
        void SetVoiceOutput(uint32_t voice, uint32_t bus, uint32_t reverbBus, float reverbLevel);

    private:         /*---内部処理---*/
        struct SoundSlot
        {
            std::shared_ptr<Library::Sound::Loader::SoundData> data;   // v4.3 : 共有 (ストリームのスレッドも読む)
            uint16_t generation = 1;
            bool     alive      = false;
        };

        struct VoiceSlot
        {
            IXAudio2SourceVoice* source = nullptr;
            uint32_t sound      = INVALID_HANDLE;
            uint16_t generation = 1;
            bool     alive      = false;
            bool     loop       = false;
            bool     started    = false;   // Play してから Stop / 鳴り終わりまで
            // v4.1 (SD1)
            bool     userPaused = false;   // Pause された
            bool     running    = false;   // XAudio2 のボイスを Start している (started で、どちらの一時停止でもない)
            bool     ignoreGamePause = false;   // v4.3 (SD3) : ゲームの一時停止 (エディターの編集中) でも鳴らす (エディターの試聴)
            float    volume     = 1.0f;
            float    pitch      = 1.0f;
            float    pan        = 0.0f;
            float    lowPassHz  = 0.0f;
            float    highPassHz = 0.0f;
            uint32_t startFrame = 0;       // 入れたバッファの最初のフレーム (Seek / 途中から)
            uint64_t playedBase = 0;       // 入れた時の SamplesPlayed (再生位置 = startFrame + (SamplesPlayed - playedBase))
            uint8_t  filters    = 0;       // 付けたフィルター (FILTER_LOW / FILTER_HIGH。初めて使う時に作り直して付ける)
            std::vector<float> baseMatrix; // 作った時の出力の行列 (パン 0 = これ)
            // v4.2 (SD2)
            bool     spatial      = false;  // 3D (matrix3D と blend を使う)
            bool     virtualized  = false;  // 仮想ボイス (XAudio2 のボイスは止める)
            float    spatialBlend = 1.0f;
            float    doppler      = 1.0f;   // ドップラーの比 (周波数の比 = pitch × doppler)
            std::vector<float> matrix3D;    // X3DAudio が出した行列 (距離の減衰 / コーンを含む)
            // v4.3 (SD3)
            std::shared_ptr<Stream> stream; // ストリームで鳴らす物 (Stream / Compressed の OGG)
            // v4.4 (SD4)
            uint32_t bus         = INVALID_HANDLE;   // 出力先 (INVALID = マスター)
            uint32_t reverbBus   = INVALID_HANDLE;   // リバーブへの送り先
            float    reverbLevel = 0.0f;
            uint32_t outChannels = 0;                // 出力先のチャンネル数 (baseMatrix の行の数)
        };

        // v4.4 (SD4) : バス
        struct BusSlot
        {
            IXAudio2SubmixVoice* voice = nullptr;
            uint32_t parent     = INVALID_HANDLE;
            uint32_t requested  = 0;      // 作る時に頼まれたチャンネル数 (0 = 出力と同じ)
            uint32_t channels   = 0;      // 今のチャンネル数
            uint32_t depth      = 0;      // 親の数 (ProcessingStage を決める。子は親より小さい段)
            uint16_t generation = 1;
            bool     alive      = false;
            bool     paused     = false;
            bool     meter      = false;
            float    volume     = 1.0f;
            std::vector<EffectDesc> effects;
        };

        static uint32_t makeHandle(uint32_t index, uint16_t generation) { return (static_cast<uint32_t>(generation) << 16) | index; }
        static uint16_t nextGeneration(uint16_t generation) { return generation >= 0x7FFF ? 1 : static_cast<uint16_t>(generation + 1); }

        SoundSlot*       findSound(uint32_t handle);
        const SoundSlot* findSound(uint32_t handle) const;
        VoiceSlot*       findVoice(uint32_t handle);
        void destroyVoiceSlot(uint32_t index);
        bool submit(VoiceSlot& voice, uint32_t startFrame = 0);
        bool isQueued(const VoiceSlot& voice) const;
        // v4.3 (SD3) : 鳴り終わったか (ストリームは最後のバッファを入れていて、キューが空)
        bool isFinished(const VoiceSlot& voice) const;
        void stopStream(VoiceSlot& voice);   // ストリームのスレッドに入れるのをやめさせる (Stop / Flush / 作り直しの前)
        void fillInfo(const Library::Sound::Loader::SoundData& data, SoundInfo* info) const;
        // v4.1 (SD1)
        // existing = null : 作るだけ / existing あり : slot.source に入れた後の設定 (行列を覚える・音量・ピッチ・パン・フィルター)
        IXAudio2SourceVoice* createSource(const SoundSlot& sound, VoiceSlot& slot, IXAudio2SourceVoice* existing = nullptr);
        float timeFromState(const VoiceSlot& slot, uint64_t samplesPlayed) const;
        static constexpr float MAX_PITCH = 4.0f;   // CreateSourceVoice の MaxFrequencyRatio (以前は既定の 2)
        bool restart(uint32_t index, uint32_t startFrame);   // 止めて空にし、startFrame から入れ直す (鳴らすかは running)
        bool rebuild(uint32_t index, uint8_t filters);       // フィルターを付けて作り直す (鳴らしていれば同じ位置から続ける)
        static constexpr uint8_t FILTER_LOW = 1, FILTER_HIGH = 2;
        void applyRunning(VoiceSlot& slot);                  // started / 一時停止から Start / Stop を決める
        void applyPan(VoiceSlot& slot);   // 出力の行列 (パン。3D なら X3DAudio の行列と混ぜる)
        void applyFrequency(VoiceSlot& slot);
        void apply3D(VoiceSlot& slot, const Voice3D& spatial);
        void applyFilter(VoiceSlot& slot);
        uint32_t frameOf(const VoiceSlot& slot, float seconds) const;
        // v4.4 (SD4)
        BusSlot* findBus(uint32_t handle);
        IXAudio2Voice* outputVoice(const VoiceSlot& slot);       // 出力先 (バスかマスター)
        IXAudio2Voice* busVoiceOrMaster(uint32_t bus);
        uint32_t busChannelsFor(const std::vector<EffectDesc>& effects, uint32_t requested) const;
        IXAudio2SubmixVoice* createSubmix(BusSlot& bus, uint32_t channels);   // 作ってエフェクト / 音量 / メーターを入れる
        bool makeChain(const BusSlot& bus, const std::vector<EffectDesc>& effects, uint32_t channels,
                       std::vector<IUnknown*>& objects, std::vector<XAUDIO2_EFFECT_DESCRIPTOR>& descriptors);
        void applyBusEffects(BusSlot& bus);
        bool rebuildBus(uint32_t index, uint32_t channels);    // チャンネル数を変えて作り直す (つないでいる物をつなぎ直す)
        void refreshVoiceOutput(uint32_t index);               // 送り先を入れ直して行列 / フィルターを書き直す
        bool busPaused(const VoiceSlot& slot);
        void leftRightOf(uint32_t channels, int& left, int& right) const;
        void foldMatrix(const float* in, uint32_t sourceChannels, float* out, uint32_t outChannels) const;   // 出力の並び → 少ないチャンネル
        float timeOf(VoiceSlot& slot) const;

        bool _gamePaused = false;
        uint32_t _outputChannels = 0;
        uint32_t _outputSampleRate = 0;
        int _leftChannel = -1, _rightChannel = -1;   // マスターの出力で前の左 / 右のチャンネルの番号
        // v4.2 (SD2)
        X3DAUDIO_HANDLE   _x3d{};
        bool              _x3dReady = false;
        X3DAUDIO_LISTENER _listener{};
        float             _dopplerFactor = 1.0f;
        // v4.3 (SD3)
        StreamThread      _streamThread;
        std::string       _lastError;

    private:         /*---メンバ変数---*/
        IXAudio2* _pXAudio2 = nullptr;
        IXAudio2MasteringVoice* _pMasterVoice = nullptr;
        bool _comInitialized = false;   // CoInitializeEx が成功した時だけ CoUninitialize する

        // 空いた番号は使い回す。std::vector が伸びても、SoundData の中の配列 (PCM) の場所は変わらない
        std::vector<SoundSlot> _sounds;
        std::vector<VoiceSlot> _voices;
        std::vector<uint32_t>  _freeSounds;
        std::vector<uint32_t>  _freeVoices;
        std::vector<BusSlot>   _buses;    // v4.4
        std::vector<uint32_t>  _freeBuses;
        uint32_t _channelMask = 0;        // 出力のスピーカーの並び (fold 用)
    };
}

#endif // XAUDIO_H_

/************************************
* End of file
************************************/
