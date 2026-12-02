/***********************************************************************************
* @file    XAudio.cpp
* @brief   XAudio2 の管理 (サウンドの読み込み / ボイスの作成・再生・破棄)
* @details 再生のしかた : 読み込んだ PCM 全体を 1 つの XAUDIO2_BUFFER にして渡す (ループは LoopCount)
*          以前は 1024 フレームごとに細かいバッファに分け、OnBufferEnd (XAudio2 のスレッド) で次を 1 つずつ
*          渡していた。キューに 1 つしか無いので、コールバックが遅れると音が途切れる上、
*          コールバックの中で std::cout をしていた (オーディオのスレッドを止める)
*
* @author  Keigo Onari
* @date    2026/01/29
* @version v_1.1.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
*
* @note
************************************************************************************/


/******************************************************************
* Include Headers
******************************************************************/
#include "XAudio.h"
#include "wavSoundLoader.h"
#include "../../Core/Source/Log/logger.h"

#include <algorithm>
#include <cmath>
#include <string>

namespace
{
	// 1 次のフィルターの係数 (xaudio2.h の XAudio2CutoffFrequencyToOnePoleCoefficient と同じ式。あちらは XAUDIO2_HELPER_FUNCTIONS が要る)
	float onePoleCoefficient(float cutoffHz, UINT32 sampleRate)
	{
		if (cutoffHz * 2.0f >= static_cast<float>(sampleRate)) return XAUDIO2_MAX_FILTER_FREQUENCY;
		const float x = 1.0f - 2.0f * cutoffHz / static_cast<float>(sampleRate);
		return 1.0f - x * x;
	}

	// v4.2 (SD2) : 向きを正規直交にする (X3DAudio は front / top が直交した単位ベクトルでないと結果がおかしくなる。Debug 版は検査で止まる)
	void orthonormalize(const float inFront[3], const float inTop[3], X3DAUDIO_VECTOR& front, X3DAUDIO_VECTOR& top)
	{
		auto length = [](const X3DAUDIO_VECTOR& v) { return std::sqrt(v.x * v.x + v.y * v.y + v.z * v.z); };
		front = { inFront[0], inFront[1], inFront[2] };
		float l = length(front);
		if (!(l > 1e-6f)) { front = { 0.0f, 0.0f, 1.0f }; l = 1.0f; }
		front = { front.x / l, front.y / l, front.z / l };
		top = { inTop[0], inTop[1], inTop[2] };
		for (int attempt = 0; attempt < 3; attempt++)
		{
			const float d = top.x * front.x + top.y * front.y + top.z * front.z;
			top = { top.x - front.x * d, top.y - front.y * d, top.z - front.z * d };
			l = length(top);
			if (l > 1e-4f) break;
			top = attempt == 0 ? X3DAUDIO_VECTOR{ 0.0f, 1.0f, 0.0f } : X3DAUDIO_VECTOR{ 1.0f, 0.0f, 0.0f };   // 前と同じ向き / 0 の時
		}
		top = { top.x / l, top.y / l, top.z / l };
	}

	// 距離の減衰の曲線 (距離は max で割った 0〜1。X3DAudio は点の間をまっすぐつなぎ、1 より先は最後の値)
	uint32_t buildCurve(uint32_t rolloff, float minDistance, float maxDistance, X3DAUDIO_DISTANCE_CURVE_POINT* points)
	{
		const float r = (std::min)((std::max)(minDistance / maxDistance, 0.0f), 1.0f);
		uint32_t n = 0;
		if (r >= 0.999f)
		{
			// min と max がほぼ同じ : max まで 1 (Linear は max で 0)
			points[n++] = { 0.0f, 1.0f };
			if (rolloff == Audio::ROLLOFF_LINEAR)
			{
				points[n++] = { 0.999f, 1.0f };
				points[n++] = { 1.0f, 0.0f };
			}
			else points[n++] = { 1.0f, 1.0f };
			return n;
		}
		points[n++] = { 0.0f, 1.0f };
		if (rolloff == Audio::ROLLOFF_LINEAR)
		{
			if (r > 0.0f) points[n++] = { r, 1.0f };
			points[n++] = { 1.0f, 0.0f };
			return n;
		}
		// Inverse / InverseSquare : min から max まで等比に 16 点
		const float start = (std::max)(r, 0.001f);
		points[n++] = { start, 1.0f };
		constexpr int STEPS = 16;
		for (int i = 1; i <= STEPS; i++)
		{
			const float d = i == STEPS ? 1.0f : start * std::pow(1.0f / start, static_cast<float>(i) / STEPS);
			float gain = start / d;
			if (rolloff == Audio::ROLLOFF_INVERSE_SQUARE) gain *= gain;
			points[n++] = { d, gain };
		}
		return n;
	}

	X3DAUDIO_DISTANCE_CURVE_POINT g_noLfePoints[2] = { { 0.0f, 0.0f }, { 1.0f, 0.0f } };
	X3DAUDIO_DISTANCE_CURVE       g_noLfe{ g_noLfePoints, 2 };   // LFE (サブウーファー) へは送らない
}

namespace Audio
{
	bool XAudio::Initialize()
	{
		if (IsAvailable()) return true;

		// COMライブラリの初期化
		// C# のメインスレッドは [STAThread] なので RPC_E_CHANGED_MODE が返る (COM は初期化済み。XAudio2 はそのまま使える)
		// 以前は結果を見ずに、失敗時にも CoUninitialize していた (初期化していない COM を終了してしまう)
		const HRESULT comResult = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
		_comInitialized = SUCCEEDED(comResult);

		// XAudio2 初期化
		HRESULT hr = XAudio2Create(&_pXAudio2, 0, XAUDIO2_DEFAULT_PROCESSOR);
		if (FAILED(hr))
		{
			Core::Logger::Log("[Audio] XAudio2Create failed. Sound is disabled.");
			_pXAudio2 = nullptr;
			return false;
		}

		hr = _pXAudio2->CreateMasteringVoice(&_pMasterVoice);
		if (FAILED(hr))
		{
			// 音の出る機器が無い時など。以前は IXAudio2 を解放せずに残していた
			Core::Logger::Log("[Audio] CreateMasteringVoice failed (no audio device?). Sound is disabled.");
			_pMasterVoice = nullptr;
			_pXAudio2->Release();
			_pXAudio2 = nullptr;
			return false;
		}

		// v4.1 (SD1) : 出力のチャンネル数 / 周波数 と、前の左 / 右が何番目か (パン用。マスクの立っているビットの順に並ぶ)
		XAUDIO2_VOICE_DETAILS details{};
		_pMasterVoice->GetVoiceDetails(&details);
		_outputChannels   = details.InputChannels;
		_outputSampleRate = details.InputSampleRate;
		DWORD mask = 0;
		_leftChannel = _rightChannel = -1;
		if (SUCCEEDED(_pMasterVoice->GetChannelMask(&mask)))
		{
			int channel = 0;
			for (DWORD bit = 1; bit != 0 && channel < static_cast<int>(_outputChannels); bit <<= 1)
			{
				if (!(mask & bit)) continue;
				if (bit == SPEAKER_FRONT_LEFT)  _leftChannel  = channel;
				if (bit == SPEAKER_FRONT_RIGHT) _rightChannel = channel;
				channel++;
			}
		}
		if (_leftChannel < 0 && _outputChannels >= 2) { _leftChannel = 0; _rightChannel = 1; }   // マスクが無い時は 0 / 1
		_channelMask = mask;
		_gamePaused = false;

		// v4.2 (SD2) : X3DAudio (出力のスピーカーの並びで初期化。マスクが取れない時はステレオ)
		_x3dReady = SUCCEEDED(X3DAudioInitialize(mask != 0 ? mask : SPEAKER_STEREO, X3DAUDIO_SPEED_OF_SOUND, _x3d));
		if (!_x3dReady) Core::Logger::Log("[Audio] X3DAudioInitialize failed. 3D sound is disabled.");
		_listener = X3DAUDIO_LISTENER{};
		_listener.OrientFront = { 0.0f, 0.0f, 1.0f };
		_listener.OrientTop   = { 0.0f, 1.0f, 0.0f };
		_dopplerFactor = 1.0f;
		return true;
	}

	void XAudio::Shutdown()
	{
		// ボイスは PCM (_sounds) を指しているので、サウンドより先に壊す
		// DestroyVoice は XAudio2 のスレッドがそのボイスを使い終わるまで待つので、その後は PCM を解放してよい
		for (uint32_t i = 0; i < _voices.size(); i++)
		{
			if (_voices[i].alive) destroyVoiceSlot(i);
		}
		_voices.clear();
		_freeVoices.clear();
		_streamThread.Stop();   // v4.3 : ボイスを壊した後 (ボイスのコールバックがこのスレッドを起こすため)

		// v4.4 : バスは子から (親より先に壊す。送り先が無くなったボイスを残さない)
		for (uint32_t depth = 64; depth-- > 0;)
		{
			for (auto& bus : _buses)
			{
				if (!bus.alive || bus.depth != depth || !bus.voice) continue;
				bus.voice->DestroyVoice();
				bus.voice = nullptr;
			}
		}
		_buses.clear();
		_freeBuses.clear();

		if (_pMasterVoice)
		{
			_pMasterVoice->DestroyVoice();
			_pMasterVoice = nullptr;
		}
		// 以前は Release しておらず、XAudio2 のスレッドが残ったままだった
		if (_pXAudio2)
		{
			_pXAudio2->Release();
			_pXAudio2 = nullptr;
		}

		_sounds.clear();
		_freeSounds.clear();

		if (_comInitialized)
		{
			CoUninitialize();
			_comInitialized = false;
		}
	}

	void XAudio::SetMasterVolume(float volume)
	{
		if (_pMasterVoice) _pMasterVoice->SetVolume((std::max)(volume, 0.0f));
	}

	// v1.8 : 後ろにある間は XAudio2 の処理を止める (以前は止める手段が無く、ゲームを止めても音の処理は回り続けた)
	void XAudio::Suspend()
	{
		if (_pXAudio2) _pXAudio2->StopEngine();
	}

	void XAudio::Resume()
	{
		if (_pXAudio2) _pXAudio2->StartEngine();
	}

	// ==========================================================================
	// サウンド
	// ==========================================================================

	uint32_t XAudio::LoadSound(const wchar_t* filePath)
	{
		return LoadSoundEx(filePath, nullptr, nullptr);
	}

	// v4.3 (SD3) : WAV (PCM / float / ADPCM / xWMA) / OGG Vorbis を読み方に合わせて読む
	uint32_t XAudio::LoadSoundEx(const wchar_t* filePath, const SoundLoadDesc* desc, SoundInfo* info)
	{
		if (info) *info = SoundInfo{};
		if (!filePath) return INVALID_HANDLE;

		std::shared_ptr<Library::Sound::Loader::SoundData> data;
		std::string error;
		if (!LoadSoundFile(filePath, desc ? desc->loadType : 0u, desc ? desc->loopStart : 0.0, desc ? desc->loopEnd : 0.0, &data, &error))
		{
			_lastError = error;
			std::wstring text = L"[Audio] Cannot load sound (" + std::wstring(error.begin(), error.end()) + L") : " + filePath;
			Core::Logger::Log(text.c_str());
			return INVALID_HANDLE;
		}
		_lastError.clear();

		uint32_t index;
		if (!_freeSounds.empty())
		{
			index = _freeSounds.back();
			_freeSounds.pop_back();
		}
		else
		{
			if (_sounds.size() >= 0xFFFF)
			{
				Core::Logger::Log("[Audio] Too many sounds (65535).");
				return INVALID_HANDLE;
			}
			index = static_cast<uint32_t>(_sounds.size());
			_sounds.emplace_back();
		}

		SoundSlot& slot = _sounds[index];
		slot.data  = std::move(data);
		slot.alive = true;
		if (info) fillInfo(*slot.data, info);
		return makeHandle(index, slot.generation);
	}

	bool XAudio::ReloadSound(uint32_t sound, const wchar_t* filePath, const SoundLoadDesc* desc, SoundInfo* info)
	{
		if (info) *info = SoundInfo{};
		SoundSlot* slot = findSound(sound);
		if (!slot || !filePath) return false;
		std::shared_ptr<Library::Sound::Loader::SoundData> data;
		std::string error;
		if (!LoadSoundFile(filePath, desc ? desc->loadType : 0u, desc ? desc->loopStart : 0.0, desc ? desc->loopEnd : 0.0, &data, &error))
		{
			_lastError = error;
			std::wstring text = L"[Audio] Cannot reload sound (" + std::wstring(error.begin(), error.end()) + L") : " + filePath;
			Core::Logger::Log(text.c_str());
			if (info) fillInfo(*slot->data, info);
			return false;
		}
		_lastError.clear();
		// 前の PCM を指しているボイスを先に壊す (ハンドルはそのまま)
		for (uint32_t i = 0; i < _voices.size(); i++)
		{
			if (_voices[i].alive && _voices[i].sound == sound) destroyVoiceSlot(i);
		}
		slot = findSound(sound);
		slot->data = std::move(data);
		if (info) fillInfo(*slot->data, info);
		return true;
	}

	void XAudio::fillInfo(const Library::Sound::Loader::SoundData& data, SoundInfo* info) const
	{
		*info = SoundInfo{};
		info->length        = data.sampleRate ? static_cast<float>(static_cast<double>(data.lengthFrames) / data.sampleRate) : 0.0f;
		info->channels      = data.channels;
		info->sampleRate    = data.sampleRate;
		info->loadType      = data.loadType;
		info->codec         = static_cast<uint32_t>(data.codec);
		info->bitsPerSample = data.bitsPerSample;
		info->lengthFrames  = data.lengthFrames;
		info->loopStart     = data.loopStart;
		info->loopEnd       = data.loopEnd;
		info->memoryBytes   = data.MemoryBytes();
		info->fileBytes     = data.fileBytes;
	}

	bool XAudio::GetSoundInfo(uint32_t sound, SoundInfo* info) const
	{
		if (!info) return false;
		const SoundSlot* slot = findSound(sound);
		if (!slot) { *info = SoundInfo{}; return false; }
		fillInfo(*slot->data, info);
		return true;
	}

	uint32_t XAudio::GetWaveform(uint32_t sound, uint32_t columns, float* outMinMax, uint64_t capacity) const
	{
		const SoundSlot* slot = findSound(sound);
		return slot ? BuildWaveform(slot->data, columns, outMinMax, capacity) : 0;
	}

	uint64_t XAudio::DecodeSound(uint32_t sound, float* out, uint64_t maxFrames) const
	{
		const SoundSlot* slot = findSound(sound);
		return slot ? Audio::DecodeSound(slot->data, out, maxFrames) : 0;
	}

	void XAudio::DestroySound(uint32_t sound)
	{
		SoundSlot* slot = findSound(sound);
		if (!slot) return;

		// このサウンドの PCM を指しているボイスを先に壊す
		for (uint32_t i = 0; i < _voices.size(); i++)
		{
			if (_voices[i].alive && _voices[i].sound == sound) destroyVoiceSlot(i);
		}

		const uint32_t index = sound & 0xFFFF;
		slot->data       = {};
		slot->alive      = false;
		slot->generation = nextGeneration(slot->generation);
		_freeSounds.push_back(index);
	}

	float XAudio::GetSoundLength(uint32_t sound) const
	{
		const SoundSlot* slot = findSound(sound);
		if (!slot || slot->data->sampleRate == 0) return 0.0f;
		return static_cast<float>(static_cast<double>(slot->data->lengthFrames) / slot->data->sampleRate);
	}

	// ==========================================================================
	// ボイス
	// ==========================================================================

	uint32_t XAudio::CreateVoice(uint32_t sound)
	{
		const SoundSlot* soundSlot = findSound(sound);
		if (!soundSlot || !IsAvailable()) return INVALID_HANDLE;

		uint32_t index;
		if (!_freeVoices.empty())
		{
			index = _freeVoices.back();
			_freeVoices.pop_back();
		}
		else
		{
			if (_voices.size() >= 0xFFFF)
			{
				Core::Logger::Log("[Audio] Too many voices (65535).");
				return INVALID_HANDLE;
			}
			index = static_cast<uint32_t>(_voices.size());
			_voices.emplace_back();
		}

		VoiceSlot& slot = _voices[index];
		// コールバックは渡さない (再生の終わりは GetPlaying / Update で調べる)。以前は CallbackMethodsBase を渡し、
		// その中で std::cout をしていた
		IXAudio2SourceVoice* source = createSource(*soundSlot, slot);
		if (!source)
		{
			_freeVoices.push_back(index);
			return INVALID_HANDLE;
		}

		const uint16_t generation = slot.generation;
		slot = VoiceSlot{};
		slot.generation = generation;
		slot.source  = source;
		slot.sound   = sound;
		slot.alive   = true;
		if (soundSlot->data->stream)
		{
			slot.stream = std::make_shared<Stream>();
			slot.stream->sound = soundSlot->data;
		}
		createSource(*soundSlot, slot, source);   // 出力の行列 (パン 0) を覚えて、フィルターを素通しにする
		return makeHandle(index, slot.generation);
	}

	void XAudio::DestroyVoice(uint32_t voice)
	{
		if (findVoice(voice)) destroyVoiceSlot(voice & 0xFFFF);
	}

	bool XAudio::Play(uint32_t voice)
	{
		return PlayAt(voice, 0.0f);
	}

	// v4.1 (SD1) : 位置から鳴らす (再生中 / 一時停止中でも、その位置から鳴らし直す)
	bool XAudio::PlayAt(uint32_t voice, float seconds)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot) return false;
		const uint32_t index = voice & 0xFFFF;
		slot->userPaused = false;
		if (!restart(index, frameOf(*slot, seconds)))
		{
			Stop(voice);
			return false;
		}
		slot = &_voices[index];
		slot->started = true;
		applyRunning(*slot);
		return true;
	}

	void XAudio::Stop(uint32_t voice)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot) return;
		stopStream(*slot);
		slot->source->Stop(0);
		slot->source->FlushSourceBuffers();
		slot->started    = false;
		slot->running    = false;
		slot->userPaused = false;
	}

	// v4.1 (SD1) : XAudio2 は Stop(0) だけなら位置が残る (以前の Stop は Flush もして位置を捨てていた)
	void XAudio::Pause(uint32_t voice)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot || !slot->started || slot->userPaused) return;
		slot->userPaused = true;
		applyRunning(*slot);
	}

	void XAudio::Resume(uint32_t voice)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot || !slot->userPaused) return;
		slot->userPaused = false;
		applyRunning(*slot);
	}

	bool XAudio::Seek(uint32_t voice, float seconds)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot || !slot->started) return false;
		const uint32_t index = voice & 0xFFFF;
		if (!restart(index, frameOf(*slot, seconds)))
		{
			Stop(voice);   // ループしない音の終わりより後 : 鳴り終わったのと同じ
			return false;
		}
		applyRunning(_voices[index]);
		return true;
	}

	float XAudio::GetTime(uint32_t voice)
	{
		VoiceSlot* slot = findVoice(voice);
		return slot ? timeOf(*slot) : 0.0f;
	}

	void XAudio::SetVolume(uint32_t voice, float volume)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot) return;
		slot->volume = (std::max)(volume, 0.0f);
		slot->source->SetVolume(slot->volume);
	}

	void XAudio::SetPitch(uint32_t voice, float ratio)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot) return;
		slot->pitch = (std::min)((std::max)(ratio, XAUDIO2_MIN_FREQ_RATIO), MAX_PITCH);
		applyFrequency(*slot);
	}

	void XAudio::SetPan(uint32_t voice, float pan)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot) return;
		slot->pan = (std::min)((std::max)(pan, -1.0f), 1.0f);
		applyPan(*slot);
	}

	void XAudio::SetFilter(uint32_t voice, float lowPassHz, float highPassHz)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot) return;
		slot->lowPassHz  = (std::max)(lowPassHz, 0.0f);
		slot->highPassHz = (std::max)(highPassHz, 0.0f);
		// フィルターはボイスを作る時に付ける物なので、初めて使う時に付けて作り直す (鳴っていれば同じ位置から続ける)
		const uint8_t need = static_cast<uint8_t>(slot->filters | (slot->lowPassHz > 0.0f ? FILTER_LOW : 0) | (slot->highPassHz > 0.0f ? FILTER_HIGH : 0));
		if (need != slot->filters && !rebuild(voice & 0xFFFF, need)) return;
		applyFilter(_voices[voice & 0xFFFF]);
	}

	void XAudio::SetLoop(uint32_t voice, bool loop)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot || slot->loop == loop) return;
		slot->loop = loop;
		// v4.3 : ストリームは次に読むバッファから (付けた時もすぐ効く)
		if (slot->stream) { slot->stream->loop = loop; return; }
		// ループ中に切った時は、今の周の終わりで止まるようにする (付けた時は次の Play から)
		if (!loop && slot->started) slot->source->ExitLoop(0);
	}

	void XAudio::SetIgnoreGamePause(uint32_t voice, bool ignore)
	{
		VoiceSlot* slot = findVoice(voice);
		if (!slot || slot->ignoreGamePause == ignore) return;
		slot->ignoreGamePause = ignore;
		applyRunning(*slot);
	}

	void XAudio::GetPlaying(const uint32_t* voices, uint32_t count, uint8_t* outPlaying)
	{
		if (!voices || !outPlaying) return;
		for (uint32_t i = 0; i < count; i++)
		{
			VoiceSlot* slot = findVoice(voices[i]);
			bool playing = false;
			if (slot && slot->started)
			{
				playing = !isFinished(*slot);
				if (!playing)
				{
					// 鳴り終わった。ボイスは Start のままなので止めておく (次の Play で入れ直す)
					slot->source->Stop(0);
					slot->started = false;
					slot->running = false;
					slot->userPaused = false;
				}
			}
			outPlaying[i] = playing ? 1 : 0;
		}
	}

	// v4.1 (SD1) : 1 フレームの変更と頼みをまとめて反映し、状態を返す (C# の AudioSystem が 1 フレームに 1 回呼ぶ)
	void XAudio::Update(const VoiceUpdate* updates, uint32_t count, VoiceStatus* results)
	{
		UpdateEx(updates, nullptr, count, nullptr, results);
	}

	// v4.2 (SD2) : Update + 3D。リスナーを先に入れてから、各ボイスの 3D を計算する
	//   仮想ボイス : VIRTUALIZE / REALIZE で印を先に変えてから頼みを処理する (印のある間は Play / Seek / Resume しても XAudio2 のボイスは鳴らさない)
	void XAudio::UpdateEx(const VoiceUpdate* updates, const Voice3D* spatial, uint32_t count, const ListenerParams* listener, VoiceStatus* results)
	{
		if (listener) SetListener(*listener);
		if (!updates) return;
		for (uint32_t i = 0; i < count; i++)
		{
			const VoiceUpdate& u = updates[i];
			VoiceSlot* slot = findVoice(u.voice);
			if (!slot)
			{
				if (results) results[i] = VoiceStatus{};
				continue;
			}
			const uint32_t flags = u.flags;
			if (flags & VOICE_VIRTUALIZE) slot->virtualized = true;
			if (flags & VOICE_REALIZE)    slot->virtualized = false;
			if (flags & VOICE_SET_VOLUME) SetVolume(u.voice, u.volume);
			if (flags & VOICE_SET_PITCH)  SetPitch(u.voice, u.pitch);
			if (flags & VOICE_SET_PAN)    SetPan(u.voice, u.pan);
			if (flags & VOICE_SET_FILTER) SetFilter(u.voice, u.lowPassHz, u.highPassHz);
			if (flags & VOICE_LOOP_ON)    SetLoop(u.voice, true);
			if (flags & VOICE_LOOP_OFF)   SetLoop(u.voice, false);
			if ((flags & VOICE_SET_3D) && spatial) apply3D(_voices[u.voice & 0xFFFF], spatial[i]);
			if (flags & VOICE_SET_2D)
			{
				VoiceSlot& s = _voices[u.voice & 0xFFFF];
				if (s.spatial)
				{
					s.spatial = false;
					s.doppler = 1.0f;
					s.matrix3D.clear();
					applyPan(s);
					applyFrequency(s);
				}
			}
			if (flags & VOICE_STOP)       Stop(u.voice);
			if (flags & VOICE_PLAY)       PlayAt(u.voice, u.time);
			if (flags & VOICE_SEEK)       Seek(u.voice, u.time);
			if (flags & VOICE_PAUSE)      Pause(u.voice);
			if (flags & VOICE_RESUME)     Resume(u.voice);
			slot = &_voices[u.voice & 0xFFFF];   // restart で作り直していても番号は同じ
			if (flags & (VOICE_VIRTUALIZE | VOICE_REALIZE)) applyRunning(*slot);
			if (!results) continue;

			VoiceStatus status{};
			status.valid = 1;
			if (slot->started)
			{
				// ストリームは「最後のバッファを入れた」を先に読む (後に読むと、間に入れた最後のバッファを見落とす)
				const bool streamEnded = !slot->stream || slot->stream->ended.load();
				XAUDIO2_VOICE_STATE state{};
				slot->source->GetState(&state, 0);   // 位置も要るので 1 回で両方
				if (state.BuffersQueued == 0 && streamEnded)
				{
					slot->source->Stop(0);
					slot->started = false;
					slot->running = false;
					slot->userPaused = false;
				}
				else
				{
					status.playing = 1;
					status.paused  = slot->userPaused ? 1 : 0;
					status.time    = timeFromState(*slot, state.SamplesPlayed);
				}
			}
			results[i] = status;
		}
	}

	void XAudio::SetGamePaused(bool paused)
	{
		if (_gamePaused == paused) return;
		_gamePaused = paused;
		for (auto& slot : _voices)
		{
			if (slot.alive) applyRunning(slot);
		}
	}

	void XAudio::GetStats(AudioStats* out)
	{
		if (!out) return;
		AudioStats stats{};
		for (const auto& sound : _sounds)
		{
			if (!sound.alive) continue;
			stats.sounds++;
			stats.soundBytes += sound.data->MemoryBytes();
		}
		stats.streams           = _streamThread.ActiveStreams();
		stats.streamStarves     = _streamThread.Starves();
		stats.streamMemoryBytes = _streamThread.StreamMemoryBytes();
		stats.streamBusyTicks   = _streamThread.TakeBusyTicks();
		for (const auto& voice : _voices)
		{
			if (!voice.alive) continue;
			stats.voices++;
			if (voice.started) stats.voicesPlaying++;
		}
		if (_pXAudio2)
		{
			XAUDIO2_PERFORMANCE_DATA perf{};
			_pXAudio2->GetPerformanceData(&perf);
			stats.activeSourceVoices = perf.ActiveSourceVoiceCount;
			stats.audioCycles    = perf.AudioCyclesSinceLastQuery;
			stats.totalCycles    = perf.TotalCyclesSinceLastQuery;   // AudioCycles と同じ単位 (QueryPerformanceCounter の刻み)
			stats.glitches       = perf.GlitchesSinceEngineStarted;
			stats.latencySamples = perf.CurrentLatencyInSamples;
		}
		stats.sampleRate     = _outputSampleRate;
		stats.outputChannels = _outputChannels;
		stats.gamePaused     = _gamePaused ? 1 : 0;
		for (const auto& bus : _buses)
		{
			if (!bus.alive) continue;
			stats.buses++;
			stats.busEffects += static_cast<uint32_t>(bus.effects.size());
		}
		*out = stats;
	}

	// ==========================================================================
	// 内部処理
	// ==========================================================================

	XAudio::SoundSlot* XAudio::findSound(uint32_t handle)
	{
		const uint32_t index = handle & 0xFFFF;
		if (handle == INVALID_HANDLE || index >= _sounds.size()) return nullptr;
		SoundSlot& slot = _sounds[index];
		return (slot.alive && slot.generation == (handle >> 16)) ? &slot : nullptr;
	}

	const XAudio::SoundSlot* XAudio::findSound(uint32_t handle) const
	{
		return const_cast<XAudio*>(this)->findSound(handle);
	}

	XAudio::VoiceSlot* XAudio::findVoice(uint32_t handle)
	{
		const uint32_t index = handle & 0xFFFF;
		if (handle == INVALID_HANDLE || index >= _voices.size()) return nullptr;
		VoiceSlot& slot = _voices[index];
		return (slot.alive && slot.generation == (handle >> 16)) ? &slot : nullptr;
	}

	void XAudio::destroyVoiceSlot(uint32_t index)
	{
		VoiceSlot& slot = _voices[index];
		if (slot.stream)
		{
			stopStream(slot);
			_streamThread.Remove(slot.stream);
		}
		// DestroyVoice は XAudio2 のスレッドが使い終わるまで待つ (この後に PCM を解放しても安全)
		if (slot.source) slot.source->DestroyVoice();
		const uint16_t generation = nextGeneration(slot.generation);
		slot = VoiceSlot{};
		slot.generation = generation;
		slot.sound      = INVALID_HANDLE;
		_freeVoices.push_back(index);
	}

	// v4.1 (SD1) : ソースボイスを作る
	//   - 最大のピッチ 4 (以前は既定の 2)
	//   - フィルター 2 つ (使う物だけ。slot.filters) : ボイスのフィルター = ローパス、マスターへの送りのフィルター = ハイパス。どちらも 1 次 (one-pole)
	IXAudio2SourceVoice* XAudio::createSource(const SoundSlot& sound, VoiceSlot& slot, IXAudio2SourceVoice* existing)
	{
		const auto* format = reinterpret_cast<const WAVEFORMATEX*>(sound.data->format.data());
		IXAudio2SourceVoice* source = existing;
		if (!source)
		{
			// フィルターは使う物だけ付ける (付けると XAudio2 の処理が増える。送りのフィルターは出力のチャンネル数 (7.1 なら 8) 分かかり、
			// 2 つとも付けると 64 ボイスで処理のスレッドが 1.0 % → 2.7 % になった)
			// v4.4 : 出力先はバス (無ければマスター)。リバーブへの送りがあれば 2 つ目
			XAUDIO2_SEND_DESCRIPTOR send[2]{ { (slot.filters & FILTER_HIGH) ? XAUDIO2_SEND_USEFILTER : 0u, outputVoice(slot) } };
			XAUDIO2_VOICE_SENDS sends{ 1, send };
			if (BusSlot* reverb = findBus(slot.reverbBus); reverb && slot.reverbLevel > 0.0f && slot.reverbBus != slot.bus)
			{
				send[1] = { 0u, reverb->voice };
				sends.SendCount = 2;
			}
			const UINT32 flags = (slot.filters & FILTER_LOW) ? XAUDIO2_VOICE_USEFILTER : 0u;
			// v4.3 : ストリームはバッファが終わった時にストリームのスレッドを起こす (コールバックでは SetEvent だけ)
			IXAudio2VoiceCallback* callback = sound.data->stream ? _streamThread.Callback() : nullptr;
			const HRESULT hr = _pXAudio2->CreateSourceVoice(&source, format, flags, MAX_PITCH, callback, &sends, nullptr);
			if (FAILED(hr))
			{
				// 以前はここで CoUninitialize していた (XAudio2 を使っている途中で COM を終了してしまう)
				char message[128];
				sprintf_s(message, "[Audio] CreateSourceVoice failed (hr = 0x%08X).", static_cast<unsigned>(hr));
				Core::Logger::Log(message);
				return nullptr;
			}
			return source;   // 設定は slot に入れた後で (下の 2 回目の呼び出し)
		}

		// 作った直後の設定 (slot.source == source)
		const BusSlot* bus = findBus(slot.bus);
		slot.outChannels = bus ? bus->channels : _outputChannels;
		if (slot.outChannels > 0)
		{
			slot.baseMatrix.assign(static_cast<size_t>(format->nChannels) * slot.outChannels, 0.0f);
			source->GetOutputMatrix(outputVoice(slot), format->nChannels, slot.outChannels, slot.baseMatrix.data());
		}
		if (slot.volume != 1.0f) source->SetVolume(slot.volume);
		if (slot.pitch != 1.0f || slot.doppler != 1.0f) applyFrequency(slot);
		if (slot.pan != 0.0f || slot.spatial || slot.reverbLevel > 0.0f) applyPan(slot);
		if (slot.filters != 0)   applyFilter(slot);
		return source;
	}

	// 止めて空にし、startFrame から入れ直す。Start するかは applyRunning (呼ぶ側) で決める
	bool XAudio::restart(uint32_t index, uint32_t startFrame)
	{
		VoiceSlot& slot = _voices[index];
		const SoundSlot* sound = findSound(slot.sound);
		if (!sound) return false;
		const auto& data = *sound->data;
		const uint64_t totalFrames = data.playFrames;
		if (startFrame >= totalFrames && !(slot.loop && totalFrames > 0)) return false;
		// v4.3 : ループ点があれば、終わりより後はループの範囲の中へ
		if (slot.loop && data.loopEnd > 0 && startFrame >= data.loopEnd)
			startFrame = static_cast<uint32_t>(data.loopStart + (startFrame - data.loopStart) % (data.loopEnd - data.loopStart));
		else if (startFrame >= totalFrames) startFrame = static_cast<uint32_t>(startFrame % totalFrames);
		// ADPCM はブロックの頭から (XAudio2 の決まり)
		startFrame = startFrame / data.blockFrames * data.blockFrames;

		stopStream(slot);
		if (slot.started || slot.running || isQueued(slot))
		{
			slot.source->Stop(0);
			slot.source->FlushSourceBuffers();
			slot.running = false;
			// Stop / Flush は XAudio2 のスレッドで次の処理の時に反映されるので、今鳴っているバッファが
			// キューに残ることがある。その時はボイスを作り直す (残ったまま入れると、前の続きの後に鳴ってしまう)
			if (isQueued(slot))
			{
				IXAudio2SourceVoice* source = createSource(*sound, slot);
				if (!source) return false;
				slot.source->DestroyVoice();
				slot.source = source;
				createSource(*sound, slot, source);
			}
		}
		return submit(slot, startFrame);
	}

	void XAudio::applyRunning(VoiceSlot& slot)
	{
		const bool run = slot.started && !slot.userPaused && (!_gamePaused || slot.ignoreGamePause) && !slot.virtualized && !busPaused(slot);
		if (run == slot.running) return;
		if (run) slot.source->Start(0);
		else     slot.source->Stop(0);   // Flush しないので位置は残る
		slot.running = run;
	}

	// パン : 作った時の行列 (パン 0) の、前の左 / 右の出力を弱める (右へ振ると左が 1 - pan)。モノラルもステレオも同じ
	// v4.2 (SD2) : 3D の時は「パンの行列 (2D)」と「X3DAudio の行列 (3D)」を SpatialBlend で混ぜる (Unity と同じく 2D の側は距離で減衰しない)
	//   v4.4 (SD4) : 出力先 (バス) のチャンネル数で。X3DAudio の行列 (出力の並び) は少ないチャンネルのバスへは畳んで使う。
	//                リバーブへの送りは、出した行列のチャンネルごとの大きさ × reverbLevel (距離の減衰 / パンに付いてくる)
	void XAudio::applyPan(VoiceSlot& slot)
	{
		const uint32_t outChannels = slot.outChannels;
		if (slot.baseMatrix.empty() || outChannels == 0) return;
		const uint32_t sourceChannels = static_cast<uint32_t>(slot.baseMatrix.size() / outChannels);
		float matrix[XAUDIO2_MAX_AUDIO_CHANNELS * 8];
		if (slot.baseMatrix.size() > std::size(matrix)) return;
		std::copy(slot.baseMatrix.begin(), slot.baseMatrix.end(), matrix);
		int leftChannel, rightChannel;
		leftRightOf(outChannels, leftChannel, rightChannel);
		if (leftChannel >= 0 && rightChannel >= 0 && slot.pan != 0.0f)
		{
			const float left  = slot.pan > 0.0f ? 1.0f - slot.pan : 1.0f;
			const float right = slot.pan < 0.0f ? 1.0f + slot.pan : 1.0f;
			for (uint32_t s = 0; s < sourceChannels; s++)
			{
				matrix[leftChannel  * sourceChannels + s] *= left;
				matrix[rightChannel * sourceChannels + s] *= right;
			}
		}
		if (slot.spatial && !slot.matrix3D.empty())
		{
			const float blend = slot.spatialBlend;
			float folded[XAUDIO2_MAX_AUDIO_CHANNELS * 8];
			const float* m3 = slot.matrix3D.data();
			if (slot.matrix3D.size() != slot.baseMatrix.size())
			{
				foldMatrix(slot.matrix3D.data(), sourceChannels, folded, outChannels);
				m3 = folded;
			}
			for (size_t i = 0; i < slot.baseMatrix.size(); i++) matrix[i] = matrix[i] * (1.0f - blend) + m3[i] * blend;
		}
		slot.source->SetOutputMatrix(outputVoice(slot), sourceChannels, outChannels, matrix);

		// リバーブへの送り
		BusSlot* reverb = findBus(slot.reverbBus);
		if (!reverb || slot.reverbLevel <= 0.0f || slot.reverbBus == slot.bus || reverb->channels == 0) return;
		const uint32_t reverbChannels = reverb->channels;
		float send[8 * 8]{};
		if (static_cast<size_t>(sourceChannels) * reverbChannels > std::size(send)) return;
		for (uint32_t s = 0; s < sourceChannels; s++)
		{
			float energy = 0.0f;
			for (uint32_t d = 0; d < outChannels; d++) energy += matrix[d * sourceChannels + s] * matrix[d * sourceChannels + s];
			const float gain = std::sqrt(energy) * slot.reverbLevel;
			if (reverbChannels == 1) send[s] = gain / static_cast<float>(sourceChannels);
			else if (sourceChannels == 1) { send[0] = gain * 0.7071f; send[1] = gain * 0.7071f; }
			else send[(s & 1) * sourceChannels + s] = gain;   // 偶数 → 左、奇数 → 右
		}
		slot.source->SetOutputMatrix(reverb->voice, sourceChannels, reverbChannels, send);
	}

	// v4.2 (SD2) : 周波数の比 = ピッチ × ドップラー (XAUDIO2_MIN_FREQ_RATIO〜MAX_PITCH)
	void XAudio::applyFrequency(VoiceSlot& slot)
	{
		const float ratio = (std::min)((std::max)(slot.pitch * slot.doppler, XAUDIO2_MIN_FREQ_RATIO), MAX_PITCH);
		slot.source->SetFrequencyRatio(ratio);
	}

	void XAudio::SetListener(const ListenerParams& listener)
	{
		orthonormalize(listener.front, listener.top, _listener.OrientFront, _listener.OrientTop);
		_listener.Position = { listener.position[0], listener.position[1], listener.position[2] };
		_listener.Velocity = { listener.velocity[0], listener.velocity[1], listener.velocity[2] };
		_listener.pCone    = nullptr;
		_dopplerFactor     = (std::max)(listener.dopplerFactor, 0.0f);
	}

	// v4.2 (SD2) : X3DAudio で行列 (方向 + 距離の減衰 + コーン) とドップラーを計算する
	//   - 距離の減衰はボイスごとの曲線 (Linear / Inverse / InverseSquare)。CurveDistanceScaler = MaxDistance
	//   - ステレオの音は 2 つのチャンネルを同じ位置に置く (ChannelRadius 0)
	//   - 距離のローパス / 残響は計算しない (フィルターを全部のボイスに付けることになり重い。SD1 の測定)
	void XAudio::apply3D(VoiceSlot& slot, const Voice3D& s)
	{
		if (!_x3dReady || _outputChannels == 0 || slot.outChannels == 0 || slot.baseMatrix.empty()) return;
		const uint32_t sourceChannels = static_cast<uint32_t>(slot.baseMatrix.size() / slot.outChannels);
		if (sourceChannels == 0 || sourceChannels > 8) return;

		const float maxDistance = (std::max)(s.maxDistance, 0.01f);
		const float minDistance = (std::min)((std::max)(s.minDistance, 0.0f), maxDistance);
		X3DAUDIO_DISTANCE_CURVE_POINT points[24];
		X3DAUDIO_DISTANCE_CURVE curve{ points, buildCurve(s.rolloff, minDistance, maxDistance, points) };

		float azimuths[8]{};
		X3DAUDIO_EMITTER emitter{};
		// コーンは自分で計算して行列に掛ける (X3DAudio の pCone は 1 チャンネルの音にしか効かない。ステレオの音で効かなかった)
		emitter.pCone = nullptr;
		orthonormalize(s.front, s.top, emitter.OrientFront, emitter.OrientTop);
		float coneGain = 1.0f;
		if (s.coneOuterAngle < 359.9f || s.coneInnerAngle < 359.9f)
		{
			// 音の前と「音 → 聞く人」の間の角度 (X3DAudio の X3DAUDIO_CONE と同じ : Inner / Outer は全体の角度、間はまっすぐ)
			const float dx = _listener.Position.x - s.position[0], dy = _listener.Position.y - s.position[1], dz = _listener.Position.z - s.position[2];
			const float length = std::sqrt(dx * dx + dy * dy + dz * dz);
			if (length > 1e-5f)
			{
				const float c = (std::min)((std::max)((dx * emitter.OrientFront.x + dy * emitter.OrientFront.y + dz * emitter.OrientFront.z) / length, -1.0f), 1.0f);
				const float angle = std::acos(c) * 2.0f * (360.0f / X3DAUDIO_2PI);   // 全体の角度 (度) に直す
				const float outer = (std::min)((std::max)(s.coneOuterAngle, 0.0f), 360.0f);
				const float inner = (std::min)((std::max)(s.coneInnerAngle, 0.0f), outer);
				const float outerVolume = (std::min)((std::max)(s.coneOuterVolume, 0.0f), 1.0f);
				if (angle <= inner) coneGain = 1.0f;
				else if (angle >= outer) coneGain = outerVolume;
				else coneGain = 1.0f + (outerVolume - 1.0f) * (angle - inner) / (outer - inner);
			}
		}
		emitter.Position = { s.position[0], s.position[1], s.position[2] };
		emitter.Velocity = { s.velocity[0], s.velocity[1], s.velocity[2] };
		emitter.ChannelCount        = sourceChannels;
		emitter.ChannelRadius       = 0.0f;
		emitter.pChannelAzimuths    = azimuths;
		emitter.pVolumeCurve        = &curve;
		emitter.pLFECurve           = &g_noLfe;
		emitter.CurveDistanceScaler = maxDistance;
		emitter.DopplerScaler       = (std::max)(s.dopplerLevel, 0.0f) * _dopplerFactor;

		float matrix[8 * XAUDIO2_MAX_AUDIO_CHANNELS];
		if (static_cast<size_t>(sourceChannels) * _outputChannels > std::size(matrix)) return;
		X3DAUDIO_DSP_SETTINGS dsp{};
		dsp.SrcChannelCount     = sourceChannels;
		dsp.DstChannelCount     = _outputChannels;
		dsp.pMatrixCoefficients = matrix;
		UINT32 flags = X3DAUDIO_CALCULATE_MATRIX;
		if (emitter.DopplerScaler > 0.0f) flags |= X3DAUDIO_CALCULATE_DOPPLER;
		X3DAudioCalculate(_x3d, &_listener, &emitter, flags, &dsp);

		slot.matrix3D.assign(matrix, matrix + static_cast<size_t>(sourceChannels) * _outputChannels);
		if (coneGain != 1.0f) for (auto& m : slot.matrix3D) m *= coneGain;
		slot.spatial      = true;
		slot.spatialBlend = (std::min)((std::max)(s.spatialBlend, 0.0f), 1.0f);
		slot.doppler      = (flags & X3DAUDIO_CALCULATE_DOPPLER) ? dsp.DopplerFactor : 1.0f;
		if (!(slot.doppler > 0.0f)) slot.doppler = 1.0f;
		applyPan(slot);
		applyFrequency(slot);
	}

	void XAudio::GetVoiceDebug(uint32_t voice, VoiceDebug* out)
	{
		if (!out) return;
		*out = VoiceDebug{};
		VoiceSlot* slot = findVoice(voice);
		if (!slot) return;
		out->valid       = 1;
		out->running     = slot->running ? 1 : 0;
		out->virtualized = slot->virtualized ? 1 : 0;
		out->spatial     = slot->spatial ? 1 : 0;
		out->volume      = slot->volume;
		// 最後に決めた比 (GetFrequencyRatio は XAudio2 の次の処理まで前の値を返す)
		out->frequencyRatio = (std::min)((std::max)(slot->pitch * slot->doppler, XAUDIO2_MIN_FREQ_RATIO), MAX_PITCH);
		if (slot->outChannels == 0 || slot->baseMatrix.empty()) return;
		const uint32_t sourceChannels = static_cast<uint32_t>(slot->baseMatrix.size() / slot->outChannels);
		float matrix[XAUDIO2_MAX_AUDIO_CHANNELS * 8];
		if (slot->baseMatrix.size() > std::size(matrix)) return;
		slot->source->GetOutputMatrix(outputVoice(*slot), sourceChannels, slot->outChannels, matrix);   // 最後に SetOutputMatrix した物
		int leftChannel, rightChannel;
		leftRightOf(slot->outChannels, leftChannel, rightChannel);
		for (uint32_t s = 0; s < sourceChannels; s++)
		{
			if (leftChannel  >= 0) out->left  += matrix[leftChannel  * sourceChannels + s];
			if (rightChannel >= 0) out->right += matrix[rightChannel * sourceChannels + s];
		}
		for (size_t i = 0; i < slot->baseMatrix.size(); i++) out->total += matrix[i];
	}

	// 切 (0 Hz) の時は係数を素通し (ローパス 1 / ハイパス 0) にする。XAudio2 の既定のフィルター (状態変数の LowPassFilter, Frequency 1) は
	// 出力の周波数の 1/6 より上を削るので、付けた直後に必ず書く
	void XAudio::applyFilter(VoiceSlot& slot)
	{
		const UINT32 rate = _outputSampleRate > 0 ? _outputSampleRate : 48000;   // フィルターは周波数の変換の後 (出力の周波数) で掛かる
		if (slot.filters & FILTER_LOW)
		{
			XAUDIO2_FILTER_PARAMETERS lowPass{ LowPassOnePoleFilter,
				slot.lowPassHz > 0.0f ? onePoleCoefficient(slot.lowPassHz, rate) : XAUDIO2_MAX_FILTER_FREQUENCY, 1.0f };
			slot.source->SetFilterParameters(&lowPass);
		}
		if (slot.filters & FILTER_HIGH)
		{
			XAUDIO2_FILTER_PARAMETERS highPass{ HighPassOnePoleFilter,
				slot.highPassHz > 0.0f ? onePoleCoefficient(slot.highPassHz, rate) : 0.0f, 1.0f };
			slot.source->SetOutputFilterParameters(outputVoice(slot), &highPass);
		}
	}

	// フィルターを付けてボイスを作り直す。鳴らしていれば同じ位置から、一時停止していればそのまま続ける
	bool XAudio::rebuild(uint32_t index, uint8_t filters)
	{
		VoiceSlot& slot = _voices[index];
		const SoundSlot* sound = findSound(slot.sound);
		if (!sound) return false;
		const bool  started = slot.started;
		const float time    = started ? timeOf(slot) : 0.0f;
		const uint8_t oldFilters = slot.filters;
		slot.filters = filters;
		IXAudio2SourceVoice* source = createSource(*sound, slot);
		if (!source)
		{
			slot.filters = oldFilters;
			return false;
		}
		stopStream(slot);
		slot.source->DestroyVoice();
		slot.source  = source;
		slot.running = false;
		createSource(*sound, slot, source);
		if (started)
		{
			if (submit(slot, frameOf(slot, time))) applyRunning(slot);
			else
			{
				slot.started = false;
				slot.userPaused = false;
			}
		}
		return true;
	}

	uint32_t XAudio::frameOf(const VoiceSlot& slot, float seconds) const
	{
		const SoundSlot* sound = findSound(slot.sound);
		if (!sound || !(seconds > 0.0f)) return 0;
		const double frame = static_cast<double>(seconds) * sound->data->sampleRate;
		return frame >= 4294967295.0 ? 0xFFFFFFFFu : static_cast<uint32_t>(frame);
	}

	float XAudio::timeOf(VoiceSlot& slot) const
	{
		if (!slot.started) return 0.0f;
		XAUDIO2_VOICE_STATE state{};
		slot.source->GetState(&state, 0);
		return timeFromState(slot, state.SamplesPlayed);
	}

	// 再生位置 = 入れた時の位置 + (今の SamplesPlayed - 入れた時の SamplesPlayed)。SamplesPlayed は元の音のフレームで数える (ピッチを上げると速く進む)
	float XAudio::timeFromState(const VoiceSlot& slot, uint64_t samplesPlayed) const
	{
		const SoundSlot* sound = findSound(slot.sound);
		if (!sound) return 0.0f;
		const auto& data = *sound->data;
		const uint64_t totalFrames = data.playFrames;
		if (totalFrames == 0 || data.sampleRate == 0) return 0.0f;
		const uint64_t played = samplesPlayed >= slot.playedBase ? samplesPlayed - slot.playedBase : samplesPlayed;
		uint64_t frame;
		if (slot.stream) frame = StreamThread::FrameAt(*slot.stream, played);   // v4.3 : 入れたバッファの区間から (ループ点で戻る)
		else
		{
			frame = slot.startFrame + played;
			if (slot.loop && data.loopEnd > 0 && frame >= data.loopEnd) frame = data.loopStart + (frame - data.loopStart) % (data.loopEnd - data.loopStart);
			else if (slot.loop) frame %= totalFrames;
			else if (frame > totalFrames) frame = totalFrames;
		}
		if (frame > data.lengthFrames) frame = data.lengthFrames;
		return static_cast<float>(static_cast<double>(frame) / data.sampleRate);
	}

	bool XAudio::submit(VoiceSlot& voice, uint32_t startFrame)
	{
		const SoundSlot* sound = findSound(voice.sound);
		if (!sound) return false;
		const auto& data = *sound->data;

		// v4.3 : ストリーム (Stream / Compressed の OGG) は 1 つ目のバッファを入れ、残りはストリームのスレッドが入れる
		if (voice.stream)
		{
			XAUDIO2_VOICE_STATE state{};
			voice.source->GetState(&state, 0);
			voice.playedBase = state.SamplesPlayed;
			voice.startFrame = startFrame;
			voice.stream->loop = voice.loop;
			if (!_streamThread.Start(*voice.stream, voice.source, startFrame, state.SamplesPlayed)) return false;
			_streamThread.Add(voice.stream);
			return true;
		}

		// PCM 全体を 1 つのバッファで渡す (以前は 1024 フレームごとに分けて 1 つずつ渡していた)
		// v4.1 : PlayBegin で途中から。v4.3 : ループ点があれば LoopBegin / LoopLength (無ければ全体)
		XAUDIO2_BUFFER buffer{};
		buffer.Flags      = XAUDIO2_END_OF_STREAM;
		buffer.AudioBytes = static_cast<UINT32>(data.dataSize);
		buffer.pAudioData = data.Pcm();
		buffer.PlayBegin  = startFrame;
		buffer.LoopCount  = voice.loop ? XAUDIO2_LOOP_INFINITE : 0;
		const bool loopPoints = voice.loop && data.loopEnd > 0;
		if (loopPoints)
		{
			buffer.LoopBegin  = static_cast<UINT32>(data.loopStart);
			// 最後までなら 0 (= 再生の範囲の終わりまで)
			buffer.LoopLength = data.loopEnd >= data.playFrames ? 0 : static_cast<UINT32>(data.loopEnd - data.loopStart);
		}
		// xWMA はパケットの表を一緒に渡す。ループの範囲は付けられない
		XAUDIO2_BUFFER_WMA wma{ data.dpds.data(), static_cast<UINT32>(data.dpds.size()) };
		const bool xwma = data.playCodec == Library::Sound::Loader::Codec::Xwma;
		auto submitBuffer = [&](const XAUDIO2_BUFFER& b) { return voice.source->SubmitSourceBuffer(&b, xwma ? &wma : nullptr); };

		HRESULT hr = submitBuffer(buffer);
		if (FAILED(hr) && xwma && startFrame > 0)
		{
			buffer.PlayBegin = 0;   // xWMA の途中からを受け付けない時は最初から
			startFrame = 0;
			hr = submitBuffer(buffer);
		}
		if (FAILED(hr) && voice.loop && startFrame > 0)
		{
			// 途中から + ループを 1 つのバッファで受け付けない時 : 「途中からループの終わりまで」+「ループ」の 2 つにする
			XAUDIO2_BUFFER first = buffer;
			first.Flags      = 0;
			first.LoopCount  = 0;
			first.LoopBegin  = 0;
			first.LoopLength = 0;
			if (loopPoints && data.loopEnd < data.playFrames) first.PlayLength = static_cast<UINT32>(data.loopEnd - startFrame);
			hr = submitBuffer(first);
			if (SUCCEEDED(hr))
			{
				buffer.PlayBegin = loopPoints ? static_cast<UINT32>(data.loopStart) : 0;
				if (loopPoints)
				{
					buffer.PlayLength = data.loopEnd >= data.playFrames ? 0 : static_cast<UINT32>(data.loopEnd - data.loopStart);
					buffer.LoopBegin  = buffer.PlayBegin;
					buffer.LoopLength = 0;
				}
				hr = submitBuffer(buffer);
			}
		}
		if (FAILED(hr))
		{
			char message[128];
			sprintf_s(message, "[Audio] SubmitSourceBuffer failed (hr = 0x%08X).", static_cast<unsigned>(hr));
			Core::Logger::Log(message);
			voice.source->FlushSourceBuffers();
			return false;
		}

		// 止まっている間は SamplesPlayed が進まないので、ここで読んだ値が「入れた時」
		XAUDIO2_VOICE_STATE state{};
		voice.source->GetState(&state, 0);
		voice.playedBase = state.SamplesPlayed;
		voice.startFrame = startFrame;
		return true;
	}

	bool XAudio::isFinished(const VoiceSlot& voice) const
	{
		if (!voice.stream) return !isQueued(voice);
		const bool ended = voice.stream->ended.load();   // 先に読む (Update と同じ)
		return ended && !isQueued(voice);
	}

	void XAudio::stopStream(VoiceSlot& voice)
	{
		if (!voice.stream) return;
		std::lock_guard<std::mutex> lock(voice.stream->mutex);
		voice.stream->active = false;
		voice.stream->source = nullptr;
	}

	bool XAudio::isQueued(const VoiceSlot& voice) const
	{
		// XAUDIO2_VOICE_NOSAMPLESPLAYED : 再生位置を計算しない分だけ軽い
		XAUDIO2_VOICE_STATE state{};
		voice.source->GetState(&state, XAUDIO2_VOICE_NOSAMPLESPLAYED);
		return state.BuffersQueued > 0;
	}
}

/************************************
* End of file
************************************/
