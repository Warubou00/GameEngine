// ==================================================
// file : wavSoundLoader.cpp
// name : Keigo Onari
// data : 2026/12/02
// ver  : v1.20
//
// WAV (RIFF) の構造 : "RIFF" <全体サイズ> "WAVE" の後に、<ID 4byte> <サイズ 4byte> <中身> のチャンクが並ぶ
//   - チャンクのサイズが奇数の時は、後ろに 1 バイトの詰め物が入る (どのチャンクでも)
//   - 必要なのは "fmt " (形式) と "data" (PCM)。それ以外 (LIST / JUNK / bext など) は読み飛ばす
//   v4.3 (SD3) : "fact" (ADPCM のサンプル数) / "smpl" (ループ点) / "dpds" (xWMA のパケットの表) も読む。
//                xWMA は "RIFF" <サイズ> "XWMA"
//
// 以前の実装からの主な修正 (詳しくは ClaudLog/Audio_Review_2026-11-02.txt)
//   - 詰め物の処理が data チャンクだけで、奇数サイズの LIST などの後ろでチャンクの位置がずれていた
//   - fmt チャンクが 16 バイト (よくある PCM) の時、WAVEFORMATEX::cbSize が初期化されずに残っていた
//   - data のサイズを信じて確保していたので、壊れた / 途中で切れたファイルで巨大な確保をしていた
//   - PCM が nBlockAlign の倍数でないと XAudio2 が再生を拒否するのに、端数を切っていなかった
//   - std::string のパス (ANSI) で、日本語を含むパスを開けなかった
// ==================================================
#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mmreg.h>
#include <cstring>
#include <string>
#include "wavSoundLoader.h"
#include "msAdpcm.h"

namespace
{
	// XAudio2 の 1 バッファの上限 (XAUDIO2_MAX_BUFFER_BYTES = 0x80000000) より小さい物だけ
	constexpr uint64_t MAX_DATA_BYTES = 0x7FFFFFFFull;

	bool isChunk(const uint8_t* id, const char* name)
	{
		return std::memcmp(id, name, 4) == 0;
	}

	uint32_t readU32(const uint8_t* p)
	{
		uint32_t value;
		std::memcpy(&value, p, sizeof(value));
		return value;
	}

	// WAVE_FORMAT_EXTENSIBLE の SubFormat が PCM / IEEE float か
	// (KSDATAFORMAT_SUBTYPE_xxx は Data1 が形式の番号で、残りは共通の {xxxxxxxx-0000-0010-8000-00AA00389B71})
	bool isSupportedSubFormat(const GUID& guid, WORD* outTag)
	{
		static const uint8_t baseData4[8] = { 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 };
		if (guid.Data2 != 0x0000 || guid.Data3 != 0x0010 || std::memcmp(guid.Data4, baseData4, 8) != 0) return false;
		if (guid.Data1 != WAVE_FORMAT_PCM && guid.Data1 != WAVE_FORMAT_IEEE_FLOAT) return false;
		*outTag = static_cast<WORD>(guid.Data1);
		return true;
	}
}

namespace Library
{
	namespace Sound
	{
		namespace Loader
		{
			bool WavLoader::Parse(Audio::ByteSource& source, WavInfo* info, std::string* error)
			{
				std::string dummy;
				if (!error) error = &dummy;
				const uint64_t fileSize = source.Size();

				// 1. RIFF ヘッダー ("RIFF" <サイズ> "WAVE" / "XWMA")
				uint8_t riff[12];
				if (fileSize < 12 || !source.Read(0, riff, 12) || !isChunk(riff, "RIFF")) { *error = "not a RIFF file"; return false; }
				const bool xwma = isChunk(riff + 8, "XWMA");
				if (!xwma && !isChunk(riff + 8, "WAVE")) { *error = "not a WAVE file"; return false; }
				// RIFF のサイズがファイルより大きい (途中で切れた) 時はファイルの終わりまで
				const uint64_t end = (std::min)(fileSize, static_cast<uint64_t>(readU32(riff + 4)) + 8);

				// 2. チャンクを順に見る
				bool     hasFormat = false;
				bool     hasData   = false;
				uint64_t factFrames = 0;
				bool     hasFact = false;
				uint64_t pos       = 12;
				while (pos + 8 <= end)
				{
					uint8_t head[8];
					if (!source.Read(pos, head, 8)) break;
					const uint64_t chunkSize = readU32(head + 4);
					const uint64_t body      = pos + 8;
					const uint64_t available = end - body;

					if (isChunk(head, "fmt "))
					{
						// 16 : WAVEFORMAT + wBitsPerSample (PCM)、18 : + cbSize、40 : WAVEFORMATEXTENSIBLE、50 : ADPCMWAVEFORMAT
						if (chunkSize < 16 || chunkSize > available || chunkSize > 4096) { *error = "broken fmt chunk"; return false; }
						// 以前は sizeof(WAVEFORMATEX) = 18 バイトを読もうとして、16 バイトの時に cbSize が不定のままだった
						const size_t formatSize = static_cast<size_t>((std::max<uint64_t>)(chunkSize, sizeof(WAVEFORMATEX)));
						info->format.assign(formatSize, 0);
						if (!source.Read(body, info->format.data(), static_cast<size_t>(chunkSize))) { *error = "cannot read fmt chunk"; return false; }
						auto* format = reinterpret_cast<WAVEFORMATEX*>(info->format.data());
						// cbSize は「後ろに続く拡張部分のバイト数」。チャンクに入りきらない値なら切り詰める
						const size_t extraMax = formatSize - sizeof(WAVEFORMATEX);
						if (chunkSize < sizeof(WAVEFORMATEX)) format->cbSize = 0;
						else if (format->cbSize > extraMax)  format->cbSize = static_cast<WORD>(extraMax);
						hasFormat = true;
					}
					else if (isChunk(head, "data"))
					{
						if (!hasData)
						{
							// サイズがファイルの残りより大きい (途中で切れた / 0xFFFFFFFF で書かれた) 時は残りの分だけ使う
							info->dataOffset = body;
							info->dataSize   = (std::min)(chunkSize, available);
							hasData = true;
						}
						// data チャンクは 1 つの決まり。2 つ目以降は使わない (以前は後ろに足していた)
					}
					else if (isChunk(head, "fact") && chunkSize >= 4 && chunkSize <= available)
					{
						uint8_t value[4];
						if (source.Read(body, value, 4)) { factFrames = readU32(value); hasFact = true; }
					}
					else if (isChunk(head, "smpl") && chunkSize >= 36 + 24 && chunkSize <= available)
					{
						// 36 バイトの頭 (最後の 2 つが ループの数 / 追加のバイト数) + ループ 24 バイトずつ (ID / 種類 / 始め / 終わり (含む) / 端数 / 回数)
						uint8_t smpl[36 + 24];
						if (source.Read(body, smpl, sizeof(smpl)) && readU32(smpl + 28) > 0)
						{
							const uint64_t start = readU32(smpl + 36 + 8);
							const uint64_t last  = readU32(smpl + 36 + 12);
							if (last >= start) { info->loopStart = start; info->loopEnd = last + 1; }
						}
					}
					else if (isChunk(head, "dpds") && chunkSize <= available && chunkSize <= 64ull * 1024 * 1024)
					{
						info->dpds.resize(static_cast<size_t>(chunkSize / 4));
						if (!info->dpds.empty() && !source.Read(body, info->dpds.data(), info->dpds.size() * 4)) info->dpds.clear();
					}
					// それ以外のチャンクは読み飛ばす

					// 次のチャンクへ (奇数サイズの後ろには 1 バイトの詰め物がある。以前は data チャンクの時しか飛ばしていなかった)
					pos = body + chunkSize + (chunkSize & 1);
				}

				if (!hasFormat) { *error = "no fmt chunk"; return false; }
				if (!hasData) { *error = "no data chunk"; return false; }

				auto* format = reinterpret_cast<WAVEFORMATEX*>(info->format.data());
				if (format->nChannels == 0 || format->nSamplesPerSec == 0 || format->nBlockAlign == 0) { *error = "invalid format"; return false; }
				info->channels   = format->nChannels;
				info->sampleRate = format->nSamplesPerSec;
				info->blockAlign = format->nBlockAlign;
				if (info->dataSize > MAX_DATA_BYTES) info->dataSize = MAX_DATA_BYTES;
				// PCM を 1 ブロックの倍数に切り詰める (端数があると XAudio2 が SubmitSourceBuffer を拒否する)
				info->dataSize -= info->dataSize % format->nBlockAlign;
				if (info->dataSize == 0) { *error = "empty data chunk"; return false; }
				const uint64_t blocks = info->dataSize / format->nBlockAlign;

				WORD tag = format->wFormatTag;
				if (tag == WAVE_FORMAT_EXTENSIBLE)
				{
					// 以前は WAVE_FORMAT_PCM 以外を全部拒否していたので、24bit などの wav が読めなかった
					if (format->cbSize < sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX)) { *error = "broken WAVE_FORMAT_EXTENSIBLE"; return false; }
					const auto* extensible = reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(format);
					if (!isSupportedSubFormat(extensible->SubFormat, &tag)) { *error = "unsupported WAVE_FORMAT_EXTENSIBLE sub format"; return false; }
				}

				if (xwma)
				{
					// xWMA : XAudio2 が鳴らしながら解凍する。dpds (パケットごとの解凍後のバイト数の累計) が要る
					if (tag != WAVE_FORMAT_WMAUDIO2 && tag != WAVE_FORMAT_WMAUDIO3) { *error = "XWMA file is not WMA audio"; return false; }
					if (info->dpds.empty()) { *error = "XWMA file has no dpds chunk"; return false; }
					if (info->dpds.size() > blocks) info->dpds.resize(static_cast<size_t>(blocks));
					info->dataSize = static_cast<uint64_t>(info->dpds.size()) * format->nBlockAlign;
					info->codec = Codec::Xwma;
					info->blockFrames = 1;
					info->playFrames = info->lengthFrames = info->dpds.back() / (2ull * format->nChannels);   // 解凍後は 16bit
					info->loopStart = info->loopEnd = 0;   // xWMA はループの範囲を付けられない (全体のループだけ)
					return info->playFrames > 0;
				}

				if (tag == WAVE_FORMAT_ADPCM)
				{
					// ADPCMWAVEFORMAT : WAVEFORMATEX + wSamplesPerBlock + wNumCoef + 係数 (標準の 7 組だけ。XAudio2 も同じ)
					if (format->cbSize < 32 || format->nChannels > 2 || format->wBitsPerSample != 4) { *error = "unsupported MS-ADPCM format"; return false; }
					const auto* adpcm = reinterpret_cast<const ADPCMWAVEFORMAT*>(format);
					if (adpcm->wNumCoef != 7) { *error = "MS-ADPCM with non-standard coefficients"; return false; }
					for (int i = 0; i < 7; i++)
					{
						if (adpcm->aCoef[i].iCoef1 != Audio::MsAdpcm::COEF1[i] || adpcm->aCoef[i].iCoef2 != Audio::MsAdpcm::COEF2[i])
						{
							*error = "MS-ADPCM with non-standard coefficients";
							return false;
						}
					}
					const uint32_t samplesPerBlock = adpcm->wSamplesPerBlock;
					if (samplesPerBlock != Audio::MsAdpcm::SamplesPerBlock(format->nBlockAlign, format->nChannels)) { *error = "MS-ADPCM block size mismatch"; return false; }
					info->codec = Codec::Adpcm;
					info->blockFrames = samplesPerBlock;
					info->playFrames = blocks * samplesPerBlock;
					info->lengthFrames = hasFact && factFrames > 0 && factFrames <= info->playFrames ? factFrames : info->playFrames;
				}
				else if (tag == WAVE_FORMAT_PCM || tag == WAVE_FORMAT_IEEE_FLOAT)
				{
					if (tag == WAVE_FORMAT_IEEE_FLOAT && format->wBitsPerSample != 32) { *error = "unsupported float format"; return false; }
					if (tag == WAVE_FORMAT_PCM && (format->wBitsPerSample == 0 || format->wBitsPerSample > 32 || format->wBitsPerSample % 8 != 0)) { *error = "unsupported PCM bit depth"; return false; }
					if (format->nBlockAlign < format->nChannels * (format->wBitsPerSample / 8)) { *error = "PCM block align too small"; return false; }
					info->codec = tag == WAVE_FORMAT_PCM ? Codec::Pcm : Codec::Float;
					info->blockFrames = 1;
					info->playFrames = info->lengthFrames = blocks;
				}
				else
				{
					char message[64];
					sprintf_s(message, "unsupported WAV format (0x%04X)", static_cast<unsigned>(tag));
					*error = message;
					return false;
				}

				if (info->loopEnd > info->playFrames) info->loopEnd = info->playFrames;
				if (info->loopStart >= info->loopEnd) info->loopStart = info->loopEnd = 0;
				return true;
			}
		}
	}
}
// ==============================
// end of file
// ==============================
