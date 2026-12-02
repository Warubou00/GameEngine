/***********************************************************************************
* @file    soundStream.h
* @brief   音のファイルの読み込み (読み方 3 つ) / 少しずつ読む物 (SoundReader) / ストリームのスレッド
* @details v4.3 (SD3)
*          - LoadSoundFile : WAV / OGG を読み方 (Decompress / Compressed / Stream) に合わせて SoundData にする
*          - SoundReader   : 位置を持って少しずつ読む (ストリーム / 波形 / 解凍の比較)。鳴らす形 (PCM / ADPCM のまま / OGG は PCM16) と float の 2 通り
*          - Stream        : ストリームで鳴らす 1 本 (ボイスごと)。バッファ 3 つ × 250 ms を回す
*          - StreamThread  : 全部のストリームを 1 本のスレッドで受け持つ。XAudio2 のコールバック (OnBufferEnd) では SetEvent だけ
*            (以前の版は XAudio2 のコールバックの中で std::cout をして音が途切れた)
*
* @author  Keigo Onari
* @date    2026/12/02
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/
#pragma once
#ifndef AUDIO_SOUND_STREAM_H_
#define AUDIO_SOUND_STREAM_H_

#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <xaudio2.h>
#include <atomic>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>
#include "soundLoaderBase.h"
#include "byteSource.h"

namespace Audio
{
	using Library::Sound::Loader::SoundData;
	using Library::Sound::Loader::Codec;

	/// <summary>
	/// ファイルを読み方に合わせて読む。失敗時は false (error に理由)
	///   loopStartSeconds / loopEndSeconds : loopEnd > 0 ならファイルのループ点 (smpl / OGG のコメント) の代わりに使う
	/// </summary>
	bool LoadSoundFile(const std::wstring& path, uint32_t loadType, double loopStartSeconds, double loopEndSeconds,
		std::shared_ptr<SoundData>* out, std::string* error);

	/// <summary>
	/// 少しずつ読む物
	/// </summary>
	class SoundReader
	{
	public:
		virtual ~SoundReader() = default;
		// frame へ (ADPCM はブロックの頭に揃える)。返り値 = 実際の位置
		virtual uint64_t Seek(uint64_t frame) = 0;
		// 鳴らす形で最大 maxFrames (ADPCM は blockFrames の倍数で読む)。返り値 = 読んだフレーム (0 = 終わり)。outBytes に書いたバイト
		virtual uint32_t ReadPlay(uint8_t* out, uint32_t maxFrames, uint32_t* outBytes) = 0;
		// float (チャンネルを交互に) で最大 maxFrames
		virtual uint32_t ReadFloat(float* out, uint32_t maxFrames) = 0;
	};

	// サウンドを読む物を作る (ストリームはファイルを自分で開く)。xWMA は null (自前で解凍できない)
	std::unique_ptr<SoundReader> CreateReader(const std::shared_ptr<const SoundData>& sound);

	// 鳴らす形で frames フレームのバイト (ADPCM はブロック単位)
	inline uint64_t PlayBytes(const SoundData& sound, uint64_t frames)
	{
		return frames / sound.blockFrames * sound.blockAlign;
	}

	/// <summary>
	/// ストリームで鳴らす 1 本 (ボイスごと)
	/// </summary>
	struct Stream
	{
		static constexpr uint32_t BUFFER_COUNT = 3;

		std::mutex mutex;                         // reader / source / active / position / バッファ
		std::shared_ptr<const SoundData> sound;
		std::unique_ptr<SoundReader> reader;
		IXAudio2SourceVoice* source = nullptr;
		bool     active = false;                  // ストリームのスレッドがバッファを入れてよい
		std::atomic<bool> ended{ false };         // 最後のバッファ (END_OF_STREAM) を入れた
		std::atomic<bool> loop{ false };
		uint64_t position = 0;                    // 次に読むフレーム
		std::vector<uint8_t> buffers[BUFFER_COUNT];
		uint32_t next = 0;
		uint32_t bufferFrames = 0;

		// 再生位置 (SamplesPlayed - playedBase) → 元の音のフレーム。入れたバッファの区間を覚える (ループで戻る所で分ける)
		struct Segment { uint64_t played; uint64_t frame; uint64_t frames; };
		std::mutex segmentMutex;
		std::deque<Segment> segments;
		uint64_t submitted = 0;                   // 入れたフレームの合計 (segmentMutex)

		uint64_t MemoryBytes() const;
	};

	/// <summary>
	/// 全部のストリームを受け持つスレッド (最初のストリームを鳴らした時に作る)
	/// </summary>
	class StreamThread final : public IXAudio2VoiceCallback
	{
	public:
		StreamThread() = default;
		~StreamThread() { Stop(); }
		StreamThread(const StreamThread&) = delete;
		StreamThread& operator=(const StreamThread&) = delete;

		void Stop();
		// 鳴らし始める / 位置を変える : 止めて空にしたボイスに startFrame から 1 つ目のバッファを入れ (すぐ鳴らせるように)、残りはスレッドに頼む
		bool Start(Stream& stream, IXAudio2SourceVoice* source, uint64_t startFrame, uint64_t samplesPlayed);
		void Add(const std::shared_ptr<Stream>& stream);
		void Remove(const std::shared_ptr<Stream>& stream);
		void Wake() { if (_wake) SetEvent(_wake); }
		IXAudio2VoiceCallback* Callback() { return this; }

		// 統計 (GetStats で読むと 0 に戻す)
		uint32_t ActiveStreams();
		uint64_t StreamMemoryBytes();
		uint32_t Starves() const { return _starves.load(); }
		uint64_t TakeBusyTicks() { return _busyTicks.exchange(0); }

		// 位置 (SamplesPlayed - playedBase) → 元の音のフレーム
		static uint64_t FrameAt(Stream& stream, uint64_t played);

		// IXAudio2VoiceCallback : XAudio2 のスレッドから呼ばれる。SetEvent だけ
		void STDMETHODCALLTYPE OnVoiceProcessingPassStart(UINT32) noexcept override {}
		void STDMETHODCALLTYPE OnVoiceProcessingPassEnd() noexcept override {}
		void STDMETHODCALLTYPE OnStreamEnd() noexcept override {}
		void STDMETHODCALLTYPE OnBufferStart(void*) noexcept override {}
		void STDMETHODCALLTYPE OnBufferEnd(void*) noexcept override { if (_wake) SetEvent(_wake); }
		void STDMETHODCALLTYPE OnLoopEnd(void*) noexcept override {}
		void STDMETHODCALLTYPE OnVoiceError(void*, HRESULT) noexcept override {}

	private:
		void ensureThread();
		void run();
		void service(Stream& stream);
		static bool fillOne(Stream& stream);   // mutex を持って呼ぶ。バッファ 1 つを読んで入れる

		std::thread _thread;
		HANDLE _wake = nullptr;
		std::atomic<bool> _quit{ false };
		std::mutex _listMutex;
		std::vector<std::shared_ptr<Stream>> _streams;
		std::atomic<uint32_t> _starves{ 0 };
		std::atomic<uint64_t> _busyTicks{ 0 };
	};

	// 波形 (チャンネルごとに columns 個の最小 / 最大)。返り値 = チャンネル数 (0 = 作れない)
	uint32_t BuildWaveform(const std::shared_ptr<const SoundData>& sound, uint32_t columns, float* outMinMax, uint64_t capacity);
	// 全部を float に解凍する (チャンネルを交互に。out が null なら長さだけ)。返り値 = フレーム
	uint64_t DecodeSound(const std::shared_ptr<const SoundData>& sound, float* out, uint64_t maxFrames);
}

#endif // AUDIO_SOUND_STREAM_H_

/************************************
* End of file
************************************/
