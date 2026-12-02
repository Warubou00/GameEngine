/***********************************************************************************
* @file    soundLoaderBase.h
* @brief   読み込んだサウンド (SoundData) と形式 / 読み方の定義
* @details v4.3 (SD3) : WAV (PCM / float / MS-ADPCM / xWMA) と OGG Vorbis、読み方 3 つ (Decompress / Compressed / Stream)
*          - メモリで鳴らす物 : bytes の dataOffset から dataSize バイトを 1 つの XAUDIO2_BUFFER で渡す (今まで通り)
*          - ストリーム       : ファイル (path) かメモリ (compressed。Compressed の OGG) から、ボイスごとに少しずつ読む (soundStream.h)
*          以前は SoundLoaderBase (Load を持つ親クラス) と WavLoader だけで、ファイル全体を bytes に読んでいた
*
* @author  Keigo Onari
* @date    2026/12/02
* @version v_1.2.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
*
* @note    その他
************************************************************************************/
#pragma once
#ifndef _SOUND_LOADER_H_
#define _SOUND_LOADER_H_

#include <cstdint>
#include <memory>
#include <string>
#include <vector>

namespace Audio { namespace Vorbis { class Setup; } }

namespace Library
{
	namespace Sound
	{
		namespace Loader
		{
			// ファイルの形 (C# の SoundFormat と同じ番号)
			enum class Codec : uint32_t
			{
				Pcm    = 0,
				Float  = 1,
				Adpcm  = 2,   // MS-ADPCM (XAudio2 が鳴らしながら解凍する)
				Xwma   = 3,   // xWMA (同上)
				Vorbis = 4,   // OGG Vorbis (自前の解凍)
			};

			// 読み方 (C# の SoundLoadType と同じ番号)
			enum LoadType : uint32_t
			{
				LOAD_AUTO       = 0,   // 10 秒より長いと Stream、それ以外は Decompress
				LOAD_DECOMPRESS = 1,   // 読み込み時に全部 PCM にする (ADPCM / OGG も)
				LOAD_COMPRESSED = 2,   // 圧縮のままメモリに持つ (ADPCM / xWMA は XAudio2 が、OGG は鳴らしながら自前で解凍)
				LOAD_STREAM     = 3,   // ファイルから少しずつ読む
			};

			/// <summary>
			/// 読み込んだサウンド (共有。ストリームのスレッドからも読むので、作った後は変えない)
			/// </summary>
			struct SoundData
			{
				std::vector<uint8_t> format;        // 鳴らす形 (WAVEFORMATEX + 拡張部分)。XAudio2 の CreateSourceVoice にそのまま渡す
				Codec    codec      = Codec::Pcm;   // ファイルの形
				Codec    playCodec  = Codec::Pcm;   // 鳴らす形 (OGG は PCM16 にして鳴らす)
				uint32_t loadType   = LOAD_DECOMPRESS;   // 実際の読み方
				uint32_t channels   = 0;
				uint32_t sampleRate = 0;
				uint32_t bitsPerSample = 0;         // ファイルの (OGG は 0)
				uint32_t blockAlign = 0;            // 鳴らす形の 1 ブロックのバイト
				uint32_t blockFrames = 1;           // 1 ブロックのフレーム (ADPCM は wSamplesPerBlock。位置はこの倍数に揃える)
				uint64_t playFrames   = 0;          // 鳴らせるフレーム
				uint64_t lengthFrames = 0;          // 本当の長さ (ADPCM の fact)
				uint64_t loopStart = 0, loopEnd = 0;   // ループ点 (フレーム。loopEnd 0 = 全体をループ)
				uint64_t fileBytes = 0;

				// メモリで鳴らす物 (stream = false) : bytes の dataOffset から dataSize バイト
				// ストリーム (stream = true)        : WAV はファイルの dataOffset から dataSize バイト
				bool     stream = false;
				std::shared_ptr<std::vector<uint8_t>> bytes;
				uint64_t dataOffset = 0;
				uint64_t dataSize   = 0;
				std::vector<uint32_t> dpds;         // xWMA

				std::wstring path;                                     // Stream の元のファイル
				std::shared_ptr<const std::vector<uint8_t>> compressed;   // Compressed の OGG (ファイル全体)
				std::shared_ptr<const Audio::Vorbis::Setup> vorbis;    // OGG

				const uint8_t* Pcm() const { return bytes ? bytes->data() + dataOffset : nullptr; }
				uint64_t MemoryBytes() const;
			};
		}
	}
}

#endif // _SOUND_LOADER_H_

// ==============================
// end of file
// ==============================
