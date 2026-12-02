/***********************************************************************************
* @file    audioEffects.h
* @brief   v4.4 (SD4) : バスのエフェクト (XAPO) を作る / 値を変える
* @details - Reverb   : XAudio2CreateReverb (I3DL2 の 30 種のプリセット)。入出力はモノラルかステレオ (このバスは 2 チャンネルで作る)
*          - EQ       : XAPOFX の FXEQ (4 帯)
*          - Echo     : XAPOFX の FXEcho
*          - Limiter  : XAPOFX の FXMasteringLimiter
*          - LowPass / HighPass : 自前の XAPO (2 次の biquad。Q を決められる)
*          - Compressor : 自前の XAPO (XAPOFX に無い。ピークのエンベロープ + dB のゲインの計算。全チャンネル共通のゲイン)
*          メーターは XAudio2CreateVolumeMeter (チェーンの最後。読む時だけ有効にする)
*
* @author  Keigo Onari
* @date    2026/12/03
* @version v_1.0.0 (v4.4 SD4)
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/

#pragma once
#ifndef AUDIO_EFFECTS_H_
#define AUDIO_EFFECTS_H_

#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <xaudio2.h>
#include <cstdint>

namespace Audio
{
    // エフェクトの種類 (C# の AudioEffectType と同じ番号)
    enum EffectType : uint32_t
    {
        EFFECT_NONE       = 0,
        EFFECT_REVERB     = 1,   // p0 = プリセット (REVERB_PRESET_COUNT 種), p1 = WetDryMix (0〜100 %)
        EFFECT_EQ         = 2,   // p0..p11 = 4 帯 × (中心の周波数 Hz, ゲイン dB (-18〜18), 幅 (0.1〜2))
        EFFECT_LOWPASS    = 3,   // p0 = 周波数 Hz, p1 = Q (0.1〜10。0.707 = 平ら)
        EFFECT_HIGHPASS   = 4,   // 同じ
        EFFECT_ECHO       = 5,   // p0 = WetDryMix (0〜1), p1 = Feedback (0〜1), p2 = Delay ms (1〜2000)
        EFFECT_LIMITER    = 6,   // p0 = Release (1〜20), p1 = Loudness (1〜1800)
        EFFECT_COMPRESSOR = 7,   // p0 = しきい値 dB, p1 = 比 (1〜50), p2 = Attack ms, p3 = Release ms, p4 = 持ち上げ dB
        EFFECT_TYPE_COUNT = 8,
    };

    // 1 つのエフェクト (C# の NativeEffectDesc と同じ並び)。64 バイト
    struct EffectDesc
    {
        uint32_t type;
        uint32_t enabled;     // 0 = 素通し
        float    params[14];
    };

    constexpr uint32_t REVERB_PRESET_COUNT = 30;

    // XAPO を作る (失敗時 null)。channels / sampleRate は入れる音の形 (Echo の初期化 / 確認のため)
    IUnknown* CreateEffect(const EffectDesc& desc);
    // 値を XAPO の形にして SetEffectParameters する (voice のチェーンの index 番目)
    void ApplyEffectParameters(IXAudio2Voice* voice, uint32_t index, const EffectDesc& desc, uint32_t sampleRate);
    // そのエフェクトが使えるチャンネル数 (0 = 何でもよい。Reverb は 2 (ステレオ) で作る)
    uint32_t EffectRequiredChannels(uint32_t type);
}

#endif // AUDIO_EFFECTS_H_
