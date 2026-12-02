// ==================================================
// file : msAdpcm.cpp
// name : Keigo Onari
// data : 2026/12/02
// ver  : v1.00 (v4.3 SD3)
//
// MS-ADPCM の 1 ブロックの解凍
//   頭 (チャンネルごと、ステレオは交互) : 予測の番号 (1 バイト) / delta (int16) / サンプル 1 (int16) / サンプル 2 (int16)
//   出力の最初は サンプル 2、次に サンプル 1、その後は 4bit (上の 4bit が先。ステレオは左右交互) ずつ
//   予測 = (s1 × coef1 + s2 × coef2) >> 8、値 = 予測 + 差分 (-8〜7) × delta、delta = delta × 適応の表 >> 8 (16 より小さくしない)
// ==================================================
#include "msAdpcm.h"
#include <cstring>

namespace
{
	constexpr int ADAPTATION[16] = { 230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230 };

	int16_t readI16(const uint8_t* p)
	{
		int16_t value;
		std::memcpy(&value, p, sizeof(value));
		return value;
	}
}

namespace Audio
{
	namespace MsAdpcm
	{
		bool DecodeBlock(const uint8_t* block, uint32_t blockAlign, uint32_t channels, uint32_t samplesPerBlock, int16_t* out)
		{
			if (channels == 0 || channels > 2 || samplesPerBlock < 2 || blockAlign < 7 * channels) return false;
			int predictor[2]{}, delta[2]{}, s1[2]{}, s2[2]{};
			const uint8_t* p = block;
			for (uint32_t c = 0; c < channels; c++)
			{
				predictor[c] = *p++;
				if (predictor[c] >= 7) return false;
			}
			for (uint32_t c = 0; c < channels; c++) { delta[c] = readI16(p); p += 2; }
			for (uint32_t c = 0; c < channels; c++) { s1[c] = readI16(p); p += 2; }
			for (uint32_t c = 0; c < channels; c++) { s2[c] = readI16(p); p += 2; }
			for (uint32_t c = 0; c < channels; c++)
			{
				out[c]            = static_cast<int16_t>(s2[c]);
				out[channels + c] = static_cast<int16_t>(s1[c]);
			}

			const uint8_t* end = block + blockAlign;
			const uint32_t total = (samplesPerBlock - 2) * channels;   // 4bit の数
			int16_t* o = out + 2 * channels;
			for (uint32_t i = 0; i < total; i++)
			{
				const uint8_t* byte = p + i / 2;
				if (byte >= end) { *o++ = 0; continue; }
				const int nibble = (i & 1) ? (*byte & 0x0F) : (*byte >> 4);
				const uint32_t c = channels == 2 ? (i & 1) : 0;
				const int signedNibble = nibble >= 8 ? nibble - 16 : nibble;
				int predicted = (s1[c] * COEF1[predictor[c]] + s2[c] * COEF2[predictor[c]]) >> 8;
				predicted += signedNibble * delta[c];
				if (predicted > 32767) predicted = 32767;
				if (predicted < -32768) predicted = -32768;
				s2[c] = s1[c];
				s1[c] = predicted;
				delta[c] = (ADAPTATION[nibble] * delta[c]) >> 8;
				if (delta[c] < 16) delta[c] = 16;
				*o++ = static_cast<int16_t>(predicted);
			}
			return true;
		}
	}
}
// ==============================
// end of file
// ==============================
