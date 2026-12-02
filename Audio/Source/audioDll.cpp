/***********************************************************************************
* @file    audioDll.cpp
* @brief   Audio.dll が C# のエンジン (GameEngine.Runtime) へ export する関数
* @details C# 側の宣言は GameEngine.Runtime/Native/AudioNativeMethods.cs
*          - サウンド / ボイスはハンドル (uint32) でやり取りする。ポインタは C# に渡さない
*          - 毎フレーム調べる「再生中か」は配列でまとめて渡す (P/Invoke の回数を増やさない)
*          - 呼び出しは C# のメインスレッドから (Initialize と Shutdown は同じスレッドで)
*          - ログは Core.dll の Logger に出す (Renderer_SetLogCallback で C# のコンソールに流れる)
*          以前の Audio は静的ライブラリ (Audio.lib) で、C++ の Engine/main.cpp からクラスを直接使っていた
*
* @author  Keigo Onari
* @date    2026/11/02
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/


/******************************************************************
* Include Headers
******************************************************************/
#include "common.h"
#include "XAudio.h"
#include <algorithm>
#include <cstring>

namespace
{
	Audio::XAudio* g_audio = nullptr;
}

extern "C"
{
	// ==============================================================
	// 初期化 / 終了
	// ==============================================================

	// 戻り値 : 再生できるか。false でもサウンドの読み込みはできる (再生の関数は何もしない)
	AUDIO_API bool Audio_Initialize()
	{
		if (g_audio == nullptr)
			g_audio = new Audio::XAudio();
		return g_audio->Initialize();
	}

	AUDIO_API void Audio_Shutdown()
	{
		if (g_audio == nullptr)
			return;

		g_audio->Shutdown();
		delete g_audio;
		g_audio = nullptr;
	}

	AUDIO_API bool Audio_IsAvailable()
	{
		return g_audio ? g_audio->IsAvailable() : false;
	}

	// v1.8 : 音の処理を止める / 再開する (ウィンドウが後ろにある間。再開すると続きから鳴る)
	AUDIO_API void Audio_Suspend()
	{
		if (g_audio) g_audio->Suspend();
	}

	AUDIO_API void Audio_Resume()
	{
		if (g_audio) g_audio->Resume();
	}

	// 全体の音量 (1 = そのまま)
	AUDIO_API void Audio_SetMasterVolume(float volume)
	{
		if (g_audio) g_audio->SetMasterVolume(volume);
	}

	// ==============================================================
	// サウンド (読み込んだ wav。同じサウンドを複数のボイスで鳴らせる)
	// ==============================================================

	// 戻り値はハンドル (失敗時 INVALID_HANDLE)。outLengthSeconds に長さ (秒) を返す
	AUDIO_API uint32_t Audio_LoadSound(const wchar_t* filePath, float* outLengthSeconds)
	{
		const uint32_t handle = g_audio ? g_audio->LoadSound(filePath) : Audio::INVALID_HANDLE;
		if (outLengthSeconds) *outLengthSeconds = g_audio ? g_audio->GetSoundLength(handle) : 0.0f;
		return handle;
	}

	// このサウンドを使っているボイスも破棄される
	AUDIO_API void Audio_DestroySound(uint32_t sound)
	{
		if (g_audio) g_audio->DestroySound(sound);
	}

	// ==============================================================
	// ボイス (AudioSource 1 つに 1 個)
	// ==============================================================

	// 戻り値はハンドル (失敗時 / 再生できない環境では INVALID_HANDLE)
	AUDIO_API uint32_t Audio_CreateVoice(uint32_t sound)
	{
		return g_audio ? g_audio->CreateVoice(sound) : Audio::INVALID_HANDLE;
	}

	AUDIO_API void Audio_DestroyVoice(uint32_t voice)
	{
		if (g_audio) g_audio->DestroyVoice(voice);
	}

	// 最初から再生する (再生中でも最初に戻る)
	AUDIO_API bool Audio_Play(uint32_t voice)
	{
		return g_audio ? g_audio->Play(voice) : false;
	}

	AUDIO_API void Audio_Stop(uint32_t voice)
	{
		if (g_audio) g_audio->Stop(voice);
	}

	// 音量 (1 = そのまま、0 = 無音)
	AUDIO_API void Audio_SetVolume(uint32_t voice, float volume)
	{
		if (g_audio) g_audio->SetVolume(voice, volume);
	}

	// ループ。再生中に切ると今の周の終わりで止まる。再生中に付けた時は次の Play から
	AUDIO_API void Audio_SetLoop(uint32_t voice, bool loop)
	{
		if (g_audio) g_audio->SetLoop(voice, loop);
	}

	// v4.3 (SD3) : ゲームの一時停止 (エディターの編集中) でも鳴らす (エディターの試聴)
	AUDIO_API void Audio_SetVoiceIgnoreGamePause(uint32_t voice, bool ignore)
	{
		if (g_audio) g_audio->SetIgnoreGamePause(voice, ignore);
	}

	// 再生中か (outPlaying[i] = 0 / 1)。まとめて調べる
	AUDIO_API void Audio_GetPlaying(const uint32_t* voices, uint32_t count, uint8_t* outPlaying)
	{
		if (g_audio) g_audio->GetPlaying(voices, count, outPlaying);
	}

	// ==============================================================
	// v4.1 (SD1) : 位置 / 一時停止 / ピッチ / パン / フィルター / まとめて更新 / 全体の一時停止 / 統計
	// ==============================================================

	// 位置 (秒) から鳴らす (再生中 / 一時停止中でも、その位置から鳴らし直す)。ループしない音の長さより後なら false
	AUDIO_API bool Audio_PlayAt(uint32_t voice, float seconds)
	{
		return g_audio ? g_audio->PlayAt(voice, seconds) : false;
	}

	// 位置を残して止める / 続きから
	AUDIO_API void Audio_PauseVoice(uint32_t voice)
	{
		if (g_audio) g_audio->Pause(voice);
	}

	AUDIO_API void Audio_ResumeVoice(uint32_t voice)
	{
		if (g_audio) g_audio->Resume(voice);
	}

	// 鳴らしている物の位置を変える (鳴っていない時は false)
	AUDIO_API bool Audio_Seek(uint32_t voice, float seconds)
	{
		return g_audio ? g_audio->Seek(voice, seconds) : false;
	}

	AUDIO_API float Audio_GetTime(uint32_t voice)
	{
		return g_audio ? g_audio->GetTime(voice) : 0.0f;
	}

	// 周波数の比 (1 = そのまま、2 = 1 オクターブ上で 2 倍速。1/1024〜4)
	AUDIO_API void Audio_SetPitch(uint32_t voice, float ratio)
	{
		if (g_audio) g_audio->SetPitch(voice, ratio);
	}

	// -1 (左) 〜 1 (右)
	AUDIO_API void Audio_SetPan(uint32_t voice, float pan)
	{
		if (g_audio) g_audio->SetPan(voice, pan);
	}

	// ローパス / ハイパス (Hz。0 = 切)
	AUDIO_API void Audio_SetFilter(uint32_t voice, float lowPassHz, float highPassHz)
	{
		if (g_audio) g_audio->SetFilter(voice, lowPassHz, highPassHz);
	}

	// 1 フレームの変更と頼みをまとめて反映し、状態 (再生中 / 一時停止 / 位置) を返す。results は count 個 (null 可)
	AUDIO_API void Audio_Update(const Audio::VoiceUpdate* updates, uint32_t count, Audio::VoiceStatus* results)
	{
		if (g_audio) g_audio->Update(updates, count, results);
	}

	// ゲーム全体の一時停止 (エディターの Pause)。Pause した物は戻しても止まったまま
	AUDIO_API void Audio_SetGamePaused(bool paused)
	{
		if (g_audio) g_audio->SetGamePaused(paused);
	}

	AUDIO_API void Audio_GetStats(Audio::AudioStats* out)
	{
		if (!out) return;
		if (g_audio) g_audio->GetStats(out);
		else *out = Audio::AudioStats{};
	}

	// ==============================================================
	// v4.2 (SD2) : 3D / 仮想ボイス
	// ==============================================================

	// Audio_Update + 3D。spatial は updates と同じ数 (VOICE_SET_3D の要素だけ読む。null 可)、listener は null なら前のまま
	AUDIO_API void Audio_UpdateEx(const Audio::VoiceUpdate* updates, const Audio::Voice3D* spatial, uint32_t count,
		const Audio::ListenerParams* listener, Audio::VoiceStatus* results)
	{
		if (g_audio) g_audio->UpdateEx(updates, spatial, count, listener, results);
	}

	// 確認用 : 今の出力の左右の大きさ / 周波数の比 / 仮想か
	AUDIO_API void Audio_GetVoiceDebug(uint32_t voice, Audio::VoiceDebug* out)
	{
		if (!out) return;
		if (g_audio) g_audio->GetVoiceDebug(voice, out);
		else *out = Audio::VoiceDebug{};
	}

	// ==============================================================
	// v4.3 (SD3) : 形式 (WAV PCM / float / MS-ADPCM / xWMA、OGG Vorbis) / 読み方 / 波形
	// ==============================================================

	// 読み方 (Auto / Decompress / Compressed / Stream) とループ点を付けて読む。desc / info は null 可。失敗時 INVALID_HANDLE (理由は Audio_GetLastError)
	AUDIO_API uint32_t Audio_LoadSoundEx(const wchar_t* filePath, const Audio::SoundLoadDesc* desc, Audio::SoundInfo* info)
	{
		if (!g_audio) { if (info) *info = Audio::SoundInfo{}; return Audio::INVALID_HANDLE; }
		return g_audio->LoadSoundEx(filePath, desc, info);
	}

	// 同じハンドルのまま読み直す (このサウンドのボイスは破棄される)。失敗時は前のまま
	AUDIO_API bool Audio_ReloadSound(uint32_t sound, const wchar_t* filePath, const Audio::SoundLoadDesc* desc, Audio::SoundInfo* info)
	{
		return g_audio ? g_audio->ReloadSound(sound, filePath, desc, info) : false;
	}

	AUDIO_API bool Audio_GetSoundInfo(uint32_t sound, Audio::SoundInfo* info)
	{
		if (!info) return false;
		if (g_audio) return g_audio->GetSoundInfo(sound, info);
		*info = Audio::SoundInfo{};
		return false;
	}

	// 波形 : チャンネルごとに columns 個の (最小, 最大)。out は channels × columns × 2 個 (capacity は out の float の数)。返り値 = チャンネル数 (0 = 作れない : xWMA など)
	AUDIO_API uint32_t Audio_GetSoundWaveform(uint32_t sound, uint32_t columns, float* outMinMax, uint64_t capacity)
	{
		return g_audio ? g_audio->GetWaveform(sound, columns, outMinMax, capacity) : 0;
	}

	// 全部を float (チャンネルを交互に) に解凍する。out が null なら長さ (フレーム) を返す
	AUDIO_API uint64_t Audio_DecodeSound(uint32_t sound, float* out, uint64_t maxFrames)
	{
		return g_audio ? g_audio->DecodeSound(sound, out, maxFrames) : 0;
	}

	// 最後に読めなかった理由 (UTF-8。読めた時は空)。返り値 = 文字数 (終わりの 0 を含まない)
	AUDIO_API int32_t Audio_GetLastError(char* buffer, int32_t capacity)
	{
		const std::string empty;
		const std::string& text = g_audio ? g_audio->LastError() : empty;
		if (buffer && capacity > 0)
		{
			const int32_t n = static_cast<int32_t>((std::min)(text.size(), static_cast<size_t>(capacity - 1)));
			std::memcpy(buffer, text.data(), static_cast<size_t>(n));
			buffer[n] = 0;
		}
		return static_cast<int32_t>(text.size());
	}

	// ==============================================================
	// v4.4 (SD4) : バス (サブミックスボイス) / エフェクト / メーター / ボイスの出力先
	// ==============================================================

	// バスを作る。parent = INVALID_HANDLE ならマスター (出力) へ。channels 0 = 出力と同じ。失敗時 INVALID_HANDLE
	AUDIO_API uint32_t Audio_CreateBus(uint32_t parent, uint32_t channels)
	{
		return g_audio ? g_audio->CreateBus(parent, channels) : Audio::INVALID_HANDLE;
	}

	// 中のボイスはマスターへ、子のバスは親へつなぎ直してから壊す
	AUDIO_API void Audio_DestroyBus(uint32_t bus)
	{
		if (g_audio) g_audio->DestroyBus(bus);
	}

	AUDIO_API void Audio_SetBusVolume(uint32_t bus, float volume)
	{
		if (g_audio) g_audio->SetBusVolume(bus, volume);
	}

	// エフェクトを並べる (種類が同じなら値だけ変える)。失敗時 false (理由は Audio_GetLastError / ログ)
	AUDIO_API bool Audio_SetBusEffects(uint32_t bus, const Audio::EffectDesc* effects, uint32_t count)
	{
		return g_audio ? g_audio->SetBusEffects(bus, effects, count) : false;
	}

	// そのバスへ直接出しているボイスを一時停止する
	AUDIO_API void Audio_SetBusPaused(uint32_t bus, bool paused)
	{
		if (g_audio) g_audio->SetBusPaused(bus, paused);
	}

	AUDIO_API void Audio_SetBusMeter(uint32_t bus, bool enabled)
	{
		if (g_audio) g_audio->SetBusMeter(bus, enabled);
	}

	// メーター (out は count 個。メーターを動かしていないバスは 0)
	AUDIO_API void Audio_GetBusMeters(const uint32_t* buses, uint32_t count, Audio::BusMeter* out)
	{
		if (g_audio) g_audio->GetBusMeters(buses, count, out);
		else if (out) for (uint32_t i = 0; i < count; i++) out[i] = Audio::BusMeter{};
	}

	AUDIO_API uint32_t Audio_GetBusChannels(uint32_t bus)
	{
		return g_audio ? g_audio->GetBusChannels(bus) : 0;
	}

	// ボイスの出力先 (INVALID_HANDLE = マスター) とリバーブへの送り (reverbBus = INVALID か level 0 で送らない)
	AUDIO_API void Audio_SetVoiceOutput(uint32_t voice, uint32_t bus, uint32_t reverbBus, float reverbLevel)
	{
		if (g_audio) g_audio->SetVoiceOutput(voice, bus, reverbBus, reverbLevel);
	}
}

/************************************
* End of file
************************************/
