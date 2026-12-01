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
		_gamePaused = false;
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
		if (!filePath) return INVALID_HANDLE;

		Library::Sound::Loader::WavLoader loader;
		Library::Sound::Loader::SoundData data;
		if (!loader.Load(filePath, &data)) return INVALID_HANDLE;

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
		return makeHandle(index, slot.generation);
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
		if (!slot) return 0.0f;
		const auto* format = reinterpret_cast<const WAVEFORMATEX*>(slot->data.format.data());
		return format->nAvgBytesPerSec > 0
			? static_cast<float>(slot->data.dataSize) / static_cast<float>(format->nAvgBytesPerSec)
			: 0.0f;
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
		slot->source->SetFrequencyRatio(slot->pitch);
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
		// ループ中に切った時は、今の周の終わりで止まるようにする (付けた時は次の Play から)
		if (!loop && slot->started) slot->source->ExitLoop(0);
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
				playing = isQueued(*slot);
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
			if (flags & VOICE_SET_VOLUME) SetVolume(u.voice, u.volume);
			if (flags & VOICE_SET_PITCH)  SetPitch(u.voice, u.pitch);
			if (flags & VOICE_SET_PAN)    SetPan(u.voice, u.pan);
			if (flags & VOICE_SET_FILTER) SetFilter(u.voice, u.lowPassHz, u.highPassHz);
			if (flags & VOICE_LOOP_ON)    SetLoop(u.voice, true);
			if (flags & VOICE_LOOP_OFF)   SetLoop(u.voice, false);
			if (flags & VOICE_STOP)       Stop(u.voice);
			if (flags & VOICE_PLAY)       PlayAt(u.voice, u.time);
			if (flags & VOICE_SEEK)       Seek(u.voice, u.time);
			if (flags & VOICE_PAUSE)      Pause(u.voice);
			if (flags & VOICE_RESUME)     Resume(u.voice);
			if (!results) continue;

			slot = &_voices[u.voice & 0xFFFF];   // restart で作り直していても番号は同じ
			VoiceStatus status{};
			status.valid = 1;
			if (slot->started)
			{
				XAUDIO2_VOICE_STATE state{};
				slot->source->GetState(&state, 0);   // 位置も要るので 1 回で両方
				if (state.BuffersQueued == 0)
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
			stats.soundBytes += sound.data.bytes.size();
		}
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
		const auto* format = reinterpret_cast<const WAVEFORMATEX*>(sound.data.format.data());
		IXAudio2SourceVoice* source = existing;
		if (!source)
		{
			// フィルターは使う物だけ付ける (付けると XAudio2 の処理が増える。送りのフィルターは出力のチャンネル数 (7.1 なら 8) 分かかり、
			// 2 つとも付けると 64 ボイスで処理のスレッドが 1.0 % → 2.7 % になった)
			XAUDIO2_SEND_DESCRIPTOR send{ (slot.filters & FILTER_HIGH) ? XAUDIO2_SEND_USEFILTER : 0u, _pMasterVoice };
			XAUDIO2_VOICE_SENDS sends{ 1, &send };
			const UINT32 flags = (slot.filters & FILTER_LOW) ? XAUDIO2_VOICE_USEFILTER : 0u;
			const HRESULT hr = _pXAudio2->CreateSourceVoice(&source, format, flags, MAX_PITCH, nullptr, &sends, nullptr);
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
		if (_outputChannels > 0)
		{
			slot.baseMatrix.assign(static_cast<size_t>(format->nChannels) * _outputChannels, 0.0f);
			source->GetOutputMatrix(_pMasterVoice, format->nChannels, _outputChannels, slot.baseMatrix.data());
		}
		if (slot.volume != 1.0f) source->SetVolume(slot.volume);
		if (slot.pitch != 1.0f)  source->SetFrequencyRatio(slot.pitch);
		if (slot.pan != 0.0f)    applyPan(slot);
		if (slot.filters != 0)   applyFilter(slot);
		return source;
	}

	// 止めて空にし、startFrame から入れ直す。Start するかは applyRunning (呼ぶ側) で決める
	bool XAudio::restart(uint32_t index, uint32_t startFrame)
	{
		VoiceSlot& slot = _voices[index];
		const SoundSlot* sound = findSound(slot.sound);
		if (!sound) return false;
		const auto* format = reinterpret_cast<const WAVEFORMATEX*>(sound->data.format.data());
		const uint32_t totalFrames = format->nBlockAlign > 0 ? sound->data.dataSize / format->nBlockAlign : 0;
		if (startFrame >= totalFrames && !(slot.loop && totalFrames > 0)) return false;
		if (startFrame >= totalFrames) startFrame %= totalFrames;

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
		const bool run = slot.started && !slot.userPaused && !_gamePaused;
		if (run == slot.running) return;
		if (run) slot.source->Start(0);
		else     slot.source->Stop(0);   // Flush しないので位置は残る
		slot.running = run;
	}

	// パン : 作った時の行列 (パン 0) の、前の左 / 右の出力を弱める (右へ振ると左が 1 - pan)。モノラルもステレオも同じ
	void XAudio::applyPan(VoiceSlot& slot)
	{
		if (_leftChannel < 0 || _rightChannel < 0 || slot.baseMatrix.empty() || _outputChannels == 0) return;
		const uint32_t sourceChannels = static_cast<uint32_t>(slot.baseMatrix.size() / _outputChannels);
		float matrix[XAUDIO2_MAX_AUDIO_CHANNELS * 8];
		if (slot.baseMatrix.size() > std::size(matrix)) return;
		std::copy(slot.baseMatrix.begin(), slot.baseMatrix.end(), matrix);
		const float left  = slot.pan > 0.0f ? 1.0f - slot.pan : 1.0f;
		const float right = slot.pan < 0.0f ? 1.0f + slot.pan : 1.0f;
		for (uint32_t s = 0; s < sourceChannels; s++)
		{
			matrix[_leftChannel  * sourceChannels + s] *= left;
			matrix[_rightChannel * sourceChannels + s] *= right;
		}
		slot.source->SetOutputMatrix(_pMasterVoice, sourceChannels, _outputChannels, matrix);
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
			slot.source->SetOutputFilterParameters(_pMasterVoice, &highPass);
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
		const auto* format = reinterpret_cast<const WAVEFORMATEX*>(sound->data.format.data());
		const double frame = static_cast<double>(seconds) * format->nSamplesPerSec;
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
		const auto* format = reinterpret_cast<const WAVEFORMATEX*>(sound->data.format.data());
		const uint64_t totalFrames = format->nBlockAlign > 0 ? sound->data.dataSize / format->nBlockAlign : 0;
		if (totalFrames == 0 || format->nSamplesPerSec == 0) return 0.0f;
		const uint64_t played = samplesPlayed >= slot.playedBase ? samplesPlayed - slot.playedBase : samplesPlayed;
		uint64_t frame = slot.startFrame + played;
		if (slot.loop) frame %= totalFrames;
		else if (frame > totalFrames) frame = totalFrames;
		return static_cast<float>(static_cast<double>(frame) / format->nSamplesPerSec);
	}

	bool XAudio::submit(VoiceSlot& voice, uint32_t startFrame)
	{
		const SoundSlot* sound = findSound(voice.sound);
		if (!sound) return false;

		// PCM 全体を 1 つのバッファで渡す (以前は 1024 フレームごとに分けて 1 つずつ渡していた)
		// v4.1 : PlayBegin で途中から。ループは全体 (LoopBegin / LoopLength が 0) なので、2 周目からは最初から
		XAUDIO2_BUFFER buffer{};
		buffer.Flags      = XAUDIO2_END_OF_STREAM;
		buffer.AudioBytes = sound->data.dataSize;
		buffer.pAudioData = sound->data.Pcm();
		buffer.PlayBegin  = startFrame;
		buffer.LoopCount  = voice.loop ? XAUDIO2_LOOP_INFINITE : 0;

		HRESULT hr = voice.source->SubmitSourceBuffer(&buffer);
		if (FAILED(hr) && voice.loop && startFrame > 0)
		{
			// 途中から + ループを 1 つのバッファで受け付けない時 : 「途中から最後まで」+「全体のループ」の 2 つにする
			XAUDIO2_BUFFER first = buffer;
			first.Flags     = 0;
			first.LoopCount = 0;
			hr = voice.source->SubmitSourceBuffer(&first);
			if (SUCCEEDED(hr))
			{
				buffer.PlayBegin = 0;
				hr = voice.source->SubmitSourceBuffer(&buffer);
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
