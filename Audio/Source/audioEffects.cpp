/***********************************************************************************
* @file    audioEffects.cpp
* @brief   v4.4 (SD4) : バスのエフェクト (XAPO)。自前の XAPO (biquad のフィルター / コンプレッサー) もここ
*
* @author  Keigo Onari
* @date    2026/12/03
* @version v_1.0.0 (v4.4 SD4)
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/

#include "audioEffects.h"
#include <xaudio2fx.h>
#include <xapofx.h>
#include <xapobase.h>
#include <algorithm>
#include <cmath>
#include <new>
#include <vector>
#pragma comment(lib, "xapobase.lib")

namespace
{
    constexpr float PI = 3.14159265358979f;

    float clampf(float v, float lo, float hi) { return (std::min)((std::max)(v, lo), hi); }
    float finiteOr(float v, float fallback) { return std::isfinite(v) ? v : fallback; }

    // I3DL2 のプリセット (C# の ReverbPreset と同じ並び)
    const XAUDIO2FX_REVERB_I3DL2_PARAMETERS g_reverbPresets[Audio::REVERB_PRESET_COUNT] =
    {
        XAUDIO2FX_I3DL2_PRESET_DEFAULT,        XAUDIO2FX_I3DL2_PRESET_GENERIC,        XAUDIO2FX_I3DL2_PRESET_PADDEDCELL,
        XAUDIO2FX_I3DL2_PRESET_ROOM,           XAUDIO2FX_I3DL2_PRESET_BATHROOM,       XAUDIO2FX_I3DL2_PRESET_LIVINGROOM,
        XAUDIO2FX_I3DL2_PRESET_STONEROOM,      XAUDIO2FX_I3DL2_PRESET_AUDITORIUM,     XAUDIO2FX_I3DL2_PRESET_CONCERTHALL,
        XAUDIO2FX_I3DL2_PRESET_CAVE,           XAUDIO2FX_I3DL2_PRESET_ARENA,          XAUDIO2FX_I3DL2_PRESET_HANGAR,
        XAUDIO2FX_I3DL2_PRESET_CARPETEDHALLWAY,XAUDIO2FX_I3DL2_PRESET_HALLWAY,        XAUDIO2FX_I3DL2_PRESET_STONECORRIDOR,
        XAUDIO2FX_I3DL2_PRESET_ALLEY,          XAUDIO2FX_I3DL2_PRESET_FOREST,         XAUDIO2FX_I3DL2_PRESET_CITY,
        XAUDIO2FX_I3DL2_PRESET_MOUNTAINS,      XAUDIO2FX_I3DL2_PRESET_QUARRY,         XAUDIO2FX_I3DL2_PRESET_PLAIN,
        XAUDIO2FX_I3DL2_PRESET_PARKINGLOT,     XAUDIO2FX_I3DL2_PRESET_SEWERPIPE,      XAUDIO2FX_I3DL2_PRESET_UNDERWATER,
        XAUDIO2FX_I3DL2_PRESET_SMALLROOM,      XAUDIO2FX_I3DL2_PRESET_MEDIUMROOM,     XAUDIO2FX_I3DL2_PRESET_LARGEROOM,
        XAUDIO2FX_I3DL2_PRESET_MEDIUMHALL,     XAUDIO2FX_I3DL2_PRESET_LARGEHALL,      XAUDIO2FX_I3DL2_PRESET_PLATE,
    };

    constexpr UINT32 OWN_XAPO_FLAGS = XAPO_FLAG_CHANNELS_MUST_MATCH | XAPO_FLAG_FRAMERATE_MUST_MATCH | XAPO_FLAG_BITSPERSAMPLE_MUST_MATCH |
                                      XAPO_FLAG_BUFFERCOUNT_MUST_MATCH | XAPO_FLAG_INPLACE_SUPPORTED | XAPO_FLAG_INPLACE_REQUIRED;

    // ==========================================================================
    // 自前の XAPO : 2 次のローパス / ハイパス (RBJ の biquad。転置した直接形 II)
    // ==========================================================================
    struct FilterParams
    {
        uint32_t highPass;   // 0 = ローパス、1 = ハイパス
        float    frequency;  // Hz
        float    q;
        float    reserved;
    };

    class __declspec(uuid("7B0E2F51-5C2A-4D7E-9C11-3A6F0D2E8B41")) FilterXapo : public CXAPOParametersBase
    {
    public:
        static const XAPO_REGISTRATION_PROPERTIES Properties;

        FilterXapo() : CXAPOParametersBase(&Properties, reinterpret_cast<BYTE*>(_blocks), sizeof(FilterParams), FALSE) {}

        STDMETHOD(LockForProcess)(UINT32 inCount, const XAPO_LOCKFORPROCESS_BUFFER_PARAMETERS* in, UINT32 outCount, const XAPO_LOCKFORPROCESS_BUFFER_PARAMETERS* out) override
        {
            const HRESULT hr = CXAPOParametersBase::LockForProcess(inCount, in, outCount, out);
            if (FAILED(hr)) return hr;
            _channels   = in[0].pFormat->nChannels;
            _sampleRate = static_cast<float>(in[0].pFormat->nSamplesPerSec);
            _state.assign(static_cast<size_t>(_channels) * 2, 0.0f);
            _last = FilterParams{ 2, -1.0f, -1.0f, 0.0f };
            return S_OK;
        }

        STDMETHOD_(void, Process)(UINT32, const XAPO_PROCESS_BUFFER_PARAMETERS* in, UINT32, XAPO_PROCESS_BUFFER_PARAMETERS* out, BOOL enabled) override
        {
            const auto* params = reinterpret_cast<const FilterParams*>(BeginProcess());
            out[0].BufferFlags     = in[0].BufferFlags;
            out[0].ValidFrameCount = in[0].ValidFrameCount;
            if (enabled && in[0].BufferFlags == XAPO_BUFFER_VALID)
            {
                updateCoefficients(*params);
                float* data = static_cast<float*>(in[0].pBuffer);   // その場で書き換える (INPLACE_REQUIRED)
                const UINT32 frames = in[0].ValidFrameCount;
                for (UINT32 c = 0; c < _channels; c++)
                {
                    float z1 = _state[c * 2], z2 = _state[c * 2 + 1];
                    for (UINT32 f = 0; f < frames; f++)
                    {
                        float& s = data[f * _channels + c];
                        const float x = s;
                        const float y = _b0 * x + z1;
                        z1 = _b1 * x - _a1 * y + z2;
                        z2 = _b2 * x - _a2 * y;
                        s = y;
                    }
                    // 小さすぎる値 (デノーマル) を 0 に
                    _state[c * 2]     = std::fabs(z1) < 1e-20f ? 0.0f : z1;
                    _state[c * 2 + 1] = std::fabs(z2) < 1e-20f ? 0.0f : z2;
                }
            }
            else if (in[0].BufferFlags == XAPO_BUFFER_SILENT) std::fill(_state.begin(), _state.end(), 0.0f);
            EndProcess();
        }

    private:
        void updateCoefficients(const FilterParams& p)
        {
            if (p.highPass == _last.highPass && p.frequency == _last.frequency && p.q == _last.q) return;
            _last = p;
            const float nyquist = _sampleRate * 0.5f;
            const float f = clampf(finiteOr(p.frequency, 1000.0f), 10.0f, nyquist * 0.98f);
            const float q = clampf(finiteOr(p.q, 0.7071f), 0.1f, 10.0f);
            const float w = 2.0f * PI * f / _sampleRate;
            const float cw = std::cos(w), alpha = std::sin(w) / (2.0f * q);
            const float a0 = 1.0f + alpha;
            float b0, b1;
            if (p.highPass) { b0 = (1.0f + cw) * 0.5f; b1 = -(1.0f + cw); }
            else            { b0 = (1.0f - cw) * 0.5f; b1 = 1.0f - cw; }
            _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b0 / a0;
            _a1 = -2.0f * cw / a0; _a2 = (1.0f - alpha) / a0;
        }

        FilterParams _blocks[3]{};
        FilterParams _last{ 2, -1.0f, -1.0f, 0.0f };
        UINT32 _channels = 0;
        float  _sampleRate = 48000.0f;
        float  _b0 = 1, _b1 = 0, _b2 = 0, _a1 = 0, _a2 = 0;
        std::vector<float> _state;   // チャンネルごとに z1, z2
    };

    const XAPO_REGISTRATION_PROPERTIES FilterXapo::Properties =
    {
        __uuidof(FilterXapo), L"Tsumugi Biquad Filter", L"Copyright (c) Keigo Onari", 1, 0, OWN_XAPO_FLAGS, 1, 1, 1, 1
    };

    // ==========================================================================
    // 自前の XAPO : コンプレッサー (全チャンネルの最大でゲインを決める。ソフトニー無し)
    // ==========================================================================
    struct CompressorParams
    {
        float thresholdDb;   // これより大きい所を縮める
        float ratio;         // 4 = 超えた分を 1/4 に
        float attackMs;
        float releaseMs;
        float makeupDb;      // 後で持ち上げる
        float reserved[3];
    };

    class __declspec(uuid("2E9D6A13-81B4-4F0C-A7D5-6C3B90E1F724")) CompressorXapo : public CXAPOParametersBase
    {
    public:
        static const XAPO_REGISTRATION_PROPERTIES Properties;

        CompressorXapo() : CXAPOParametersBase(&Properties, reinterpret_cast<BYTE*>(_blocks), sizeof(CompressorParams), FALSE) {}

        STDMETHOD(LockForProcess)(UINT32 inCount, const XAPO_LOCKFORPROCESS_BUFFER_PARAMETERS* in, UINT32 outCount, const XAPO_LOCKFORPROCESS_BUFFER_PARAMETERS* out) override
        {
            const HRESULT hr = CXAPOParametersBase::LockForProcess(inCount, in, outCount, out);
            if (FAILED(hr)) return hr;
            _channels   = in[0].pFormat->nChannels;
            _sampleRate = static_cast<float>(in[0].pFormat->nSamplesPerSec);
            _envelope   = 0.0f;
            return S_OK;
        }

        STDMETHOD_(void, Process)(UINT32, const XAPO_PROCESS_BUFFER_PARAMETERS* in, UINT32, XAPO_PROCESS_BUFFER_PARAMETERS* out, BOOL enabled) override
        {
            const auto* p = reinterpret_cast<const CompressorParams*>(BeginProcess());
            out[0].BufferFlags     = in[0].BufferFlags;
            out[0].ValidFrameCount = in[0].ValidFrameCount;
            if (enabled && in[0].BufferFlags == XAPO_BUFFER_VALID)
            {
                const float threshold = clampf(finiteOr(p->thresholdDb, -20.0f), -60.0f, 0.0f);
                const float slope     = 1.0f - 1.0f / clampf(finiteOr(p->ratio, 4.0f), 1.0f, 50.0f);
                const float attack    = std::exp(-1.0f / (clampf(finiteOr(p->attackMs, 10.0f), 0.1f, 1000.0f) * 0.001f * _sampleRate));
                const float release   = std::exp(-1.0f / (clampf(finiteOr(p->releaseMs, 100.0f), 1.0f, 5000.0f) * 0.001f * _sampleRate));
                const float makeup    = clampf(finiteOr(p->makeupDb, 0.0f), -24.0f, 24.0f);
                float* data = static_cast<float*>(in[0].pBuffer);
                const UINT32 frames = in[0].ValidFrameCount;
                float envelope = _envelope;
                for (UINT32 f = 0; f < frames; f++)
                {
                    float* frame = data + static_cast<size_t>(f) * _channels;
                    float peak = 0.0f;
                    for (UINT32 c = 0; c < _channels; c++) peak = (std::max)(peak, std::fabs(frame[c]));
                    const float coef = peak > envelope ? attack : release;
                    envelope = coef * envelope + (1.0f - coef) * peak;
                    const float levelDb = 20.0f * std::log10(envelope + 1e-9f);
                    const float reduction = levelDb > threshold ? (levelDb - threshold) * slope : 0.0f;
                    const float gain = std::pow(10.0f, (makeup - reduction) * 0.05f);
                    for (UINT32 c = 0; c < _channels; c++) frame[c] *= gain;
                }
                _envelope = envelope < 1e-12f ? 0.0f : envelope;
            }
            else if (in[0].BufferFlags == XAPO_BUFFER_SILENT) _envelope = 0.0f;
            EndProcess();
        }

    private:
        CompressorParams _blocks[3]{};
        UINT32 _channels = 0;
        float  _sampleRate = 48000.0f;
        float  _envelope = 0.0f;
    };

    const XAPO_REGISTRATION_PROPERTIES CompressorXapo::Properties =
    {
        __uuidof(CompressorXapo), L"Tsumugi Compressor", L"Copyright (c) Keigo Onari", 1, 0, OWN_XAPO_FLAGS, 1, 1, 1, 1
    };

    // XAPO を作って IUnknown で返す (参照は 1。SetEffectChain の後で Release する)
    template <class T> IUnknown* createOwn()
    {
        T* xapo = new (std::nothrow) T();
        if (!xapo) return nullptr;
        return static_cast<IXAPO*>(xapo);
    }
}

namespace Audio
{
    uint32_t EffectRequiredChannels(uint32_t type)
    {
        return type == EFFECT_REVERB ? 2u : 0u;
    }

    IUnknown* CreateEffect(const EffectDesc& desc)
    {
        IUnknown* effect = nullptr;
        HRESULT hr = E_FAIL;
        switch (desc.type)
        {
        case EFFECT_REVERB:
            hr = XAudio2CreateReverb(&effect, 0);
            break;
        case EFFECT_EQ:
            hr = CreateFX(__uuidof(FXEQ), &effect);
            break;
        case EFFECT_ECHO:
        {
            FXECHO_INITDATA init{ FXECHO_MAX_DELAY };
            hr = CreateFX(__uuidof(FXEcho), &effect, &init, sizeof(init));
            break;
        }
        case EFFECT_LIMITER:
            hr = CreateFX(__uuidof(FXMasteringLimiter), &effect);
            break;
        case EFFECT_LOWPASS:
        case EFFECT_HIGHPASS:
            effect = createOwn<FilterXapo>();
            hr = effect ? S_OK : E_OUTOFMEMORY;
            break;
        case EFFECT_COMPRESSOR:
            effect = createOwn<CompressorXapo>();
            hr = effect ? S_OK : E_OUTOFMEMORY;
            break;
        default:
            break;
        }
        return SUCCEEDED(hr) ? effect : nullptr;
    }

    void ApplyEffectParameters(IXAudio2Voice* voice, uint32_t index, const EffectDesc& d, uint32_t sampleRate)
    {
        if (!voice) return;
        const float* p = d.params;
        switch (d.type)
        {
        case EFFECT_REVERB:
        {
            const uint32_t preset = static_cast<uint32_t>(clampf(finiteOr(p[0], 1.0f), 0.0f, static_cast<float>(REVERB_PRESET_COUNT - 1)));
            XAUDIO2FX_REVERB_PARAMETERS native{};
            ReverbConvertI3DL2ToNative(&g_reverbPresets[preset], &native, FALSE);
            native.WetDryMix = clampf(finiteOr(p[1], 100.0f), 0.0f, 100.0f);
            voice->SetEffectParameters(index, &native, sizeof(native));
            break;
        }
        case EFFECT_EQ:
        {
            float v[12];
            for (int band = 0; band < 4; band++)
            {
                const float nyquistLimit = (std::min)(FXEQ_MAX_FREQUENCY_CENTER, sampleRate * 0.45f);
                v[band * 3 + 0] = clampf(finiteOr(p[band * 3 + 0], 1000.0f), FXEQ_MIN_FREQUENCY_CENTER, nyquistLimit);
                v[band * 3 + 1] = clampf(std::pow(10.0f, finiteOr(p[band * 3 + 1], 0.0f) * 0.05f), FXEQ_MIN_GAIN, FXEQ_MAX_GAIN);
                v[band * 3 + 2] = clampf(finiteOr(p[band * 3 + 2], 1.0f), FXEQ_MIN_BANDWIDTH, FXEQ_MAX_BANDWIDTH);
            }
            FXEQ_PARAMETERS eq{ v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11] };
            voice->SetEffectParameters(index, &eq, sizeof(eq));
            break;
        }
        case EFFECT_ECHO:
        {
            FXECHO_PARAMETERS echo{ clampf(finiteOr(p[0], 0.5f), 0.0f, 1.0f), clampf(finiteOr(p[1], 0.5f), 0.0f, 1.0f),
                                    clampf(finiteOr(p[2], 500.0f), FXECHO_MIN_DELAY, FXECHO_MAX_DELAY) };
            voice->SetEffectParameters(index, &echo, sizeof(echo));
            break;
        }
        case EFFECT_LIMITER:
        {
            FXMASTERINGLIMITER_PARAMETERS limiter{
                static_cast<UINT32>(clampf(finiteOr(p[0], 6.0f), FXMASTERINGLIMITER_MIN_RELEASE, FXMASTERINGLIMITER_MAX_RELEASE)),
                static_cast<UINT32>(clampf(finiteOr(p[1], 1000.0f), FXMASTERINGLIMITER_MIN_LOUDNESS, FXMASTERINGLIMITER_MAX_LOUDNESS)) };
            voice->SetEffectParameters(index, &limiter, sizeof(limiter));
            break;
        }
        case EFFECT_LOWPASS:
        case EFFECT_HIGHPASS:
        {
            FilterParams filter{ d.type == EFFECT_HIGHPASS ? 1u : 0u, p[0], p[1] > 0.0f ? p[1] : 0.7071f, 0.0f };
            voice->SetEffectParameters(index, &filter, sizeof(filter));
            break;
        }
        case EFFECT_COMPRESSOR:
        {
            CompressorParams c{ p[0], p[1], p[2], p[3], p[4], { 0.0f, 0.0f, 0.0f } };
            voice->SetEffectParameters(index, &c, sizeof(c));
            break;
        }
        default:
            break;
        }
    }
}

/************************************
* End of file
************************************/
