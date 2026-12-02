/***********************************************************************************
* @file    msAdpcm.h
* @brief   MS-ADPCM (WAVE_FORMAT_ADPCM) の解凍
* @details v4.3 (SD3) : XAudio2 は MS-ADPCM をそのまま鳴らせるが、Decompress (PCM にして持つ) / 波形 / テストの比較のために自分でも解凍する
*          ブロック = チャンネルごとの頭 (予測の番号 1 + delta 2 + サンプル 2 × 2 = 7 バイト) + 4bit の差分
*          (C# の Build Game の自前のエンコーダー (AdpcmEncoder.cs) と対になる)
*
* @author  Keigo Onari
* @date    2026/12/02
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/
#pragma once
#ifndef AUDIO_MS_ADPCM_H_
#define AUDIO_MS_ADPCM_H_

#include <cstdint>

namespace Audio
{
	namespace MsAdpcm
	{
		// 標準の 7 組の係数 (XAudio2 はこれ以外を受け付けない)
		constexpr int16_t COEF1[7] = { 256, 512, 0, 192, 240, 460, 392 };
		constexpr int16_t COEF2[7] = { 0, -256, 0, 64, 0, -208, -232 };

		// 1 ブロックのサンプル数 (nBlockAlign とチャンネル数から)
		inline uint32_t SamplesPerBlock(uint32_t blockAlign, uint32_t channels)
		{
			if (channels == 0 || blockAlign < 7 * channels) return 0;
			return (blockAlign - 7 * channels) * 2 / channels + 2;
		}

		// 1 ブロックを解凍する (out は samplesPerBlock × channels の int16、チャンネルを交互に並べる)。壊れた (予測の番号が 7 以上) 時は false
		bool DecodeBlock(const uint8_t* block, uint32_t blockAlign, uint32_t channels, uint32_t samplesPerBlock, int16_t* out);
	}
}

#endif // AUDIO_MS_ADPCM_H_

/************************************
* End of file
************************************/
