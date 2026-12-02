/***********************************************************************************
* @file    wavSoundLaoder.h
* @brief   WAVファイル読み込み
* @details 対応形式 : リニア PCM (8 / 16 / 24 / 32bit)、IEEE float (32bit)、WAVE_FORMAT_EXTENSIBLE (中身が PCM / float)
*          v4.3 (SD3) : MS-ADPCM (WAVE_FORMAT_ADPCM) / xWMA ("RIFF" .. "XWMA"、WMAUDIO2 / WMAUDIO3 + dpds チャンク) /
*                       ループ点 (smpl チャンクの最初のループ) / fact チャンク (ADPCM の本当の長さ)
*                       ファイル全体を読まずに頭だけ読めるように、ByteSource (メモリ / ファイル) から解析する (ストリーム用)
*          以前は 16bit を前提に std::vector<short> へ読み込み、WAVE_FORMAT_EXTENSIBLE (24bit やマルチチャンネルの
*          wav で使われる) は読めなかった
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
#ifndef _WAV_SOUND_LOADER_H_
// 以前は #define _WAV_SOUND_LAODER_H_ と綴りが違い、インクルードガードが効いていなかった (#pragma once で助かっていた)
#define _WAV_SOUND_LOADER_H_

#include <string>
#include "soundLoaderBase.h"
#include "byteSource.h"

namespace Library
{
    namespace Sound
    {
        namespace Loader
        {
            /// <summary>
            /// WAV の頭を読んだ結果 (中身の PCM / ADPCM / xWMA は dataOffset から dataSize バイト)
            /// </summary>
            struct WavInfo
            {
                std::vector<uint8_t>  format;       // WAVEFORMATEX (+ 拡張部分)。XAudio2 にそのまま渡せる
                Codec    codec = Codec::Pcm;
                uint64_t dataOffset = 0;
                uint64_t dataSize   = 0;            // blockAlign の倍数に切り詰めた物
                uint32_t channels   = 0;
                uint32_t sampleRate = 0;
                uint32_t blockAlign = 0;
                uint32_t blockFrames = 1;           // 1 ブロックのフレーム (PCM 1 / ADPCM wSamplesPerBlock)
                uint64_t playFrames  = 0;           // 鳴らせるフレーム (ADPCM はブロック × wSamplesPerBlock)
                uint64_t lengthFrames = 0;          // 本当の長さ (ADPCM は fact があればその値)
                uint64_t loopStart = 0, loopEnd = 0;   // smpl の最初のループ (フレーム。end は含まない。無ければ 0 / 0)
                std::vector<uint32_t> dpds;         // xWMA : パケットごとの解凍後のバイト数の累計
            };

            /// <summary>
            /// wavファイルのローダー
            /// </summary>
            class WavLoader
            {
            public:
                /// <summary>
                /// WAV の頭を解析する (チャンクの頭だけを読む。PCM は読まない)
                /// </summary>
                /// <returns>対応している形式で、壊れていないか (理由は error)</returns>
                static bool Parse(Audio::ByteSource& source, WavInfo* info, std::string* error);
            };
        }
    }
}

#endif // _WAV_SOUND_LOADER_H_

// ==============================
// end of file
// ==============================
