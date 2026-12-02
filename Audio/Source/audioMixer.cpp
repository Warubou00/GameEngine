/***********************************************************************************
* @file    audioMixer.cpp
* @brief   v4.4 (SD4) : バス (サブミックスボイスの木) / エフェクトのチェーン / メーター / ボイスの出力先
* @details - バスは XAudio2 のサブミックスボイス。子は親より小さい ProcessingStage で作る (XAudio2 は段の小さい物から混ぜる)
*          - チャンネル数は出力 (マスター) と同じ。Reverb を持つバスだけ 2 (XAudio2 のリバーブはモノラル / ステレオしか受けない)。
*            エフェクトを変えて必要なチャンネル数が変わった時は、同じハンドルのまま作り直して、つないでいる物をつなぎ直す
*          - チェーンの最後はいつもメーター (VolumeMeter)。読む時だけ有効にする
*          - ボイスの出力先はバス 1 つ + リバーブへの送り (任意)。3D の行列 (出力の並び) はチャンネルの少ないバスへは畳んで使う
*
* @author  Keigo Onari
* @date    2026/12/03
* @version v_1.0.0 (v4.4 SD4)
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/

#include "XAudio.h"
#include "../../Core/Source/Log/logger.h"
#include <xaudio2fx.h>
#include <algorithm>
#include <cmath>

namespace
{
    constexpr uint32_t MAX_BUS_DEPTH = 64;
    constexpr uint32_t STAGE_BASE    = 1000;   // 子ほど小さい段 (親 = STAGE_BASE - depth)

    void logHr(const char* what, HRESULT hr)
    {
        char message[160];
        sprintf_s(message, "[Audio] %s failed (hr = 0x%08X).", what, static_cast<unsigned>(hr));
        Core::Logger::Log(message);
    }

    // 作った XAPO の参照を返す (SetEffectChain / CreateSubmixVoice の後。XAudio2 が自分の参照を持つ)
    void releaseAll(std::vector<IUnknown*>& objects)
    {
        for (auto* o : objects) if (o) o->Release();
        objects.clear();
    }
}

namespace Audio
{
    // ==========================================================================
    // 内部の小物
    // ==========================================================================

    XAudio::BusSlot* XAudio::findBus(uint32_t handle)
    {
        const uint32_t index = handle & 0xFFFF;
        if (handle == INVALID_HANDLE || index >= _buses.size()) return nullptr;
        BusSlot& slot = _buses[index];
        return (slot.alive && slot.generation == (handle >> 16)) ? &slot : nullptr;
    }

    IXAudio2Voice* XAudio::busVoiceOrMaster(uint32_t bus)
    {
        const BusSlot* slot = findBus(bus);
        return slot && slot->voice ? static_cast<IXAudio2Voice*>(slot->voice) : static_cast<IXAudio2Voice*>(_pMasterVoice);
    }

    IXAudio2Voice* XAudio::outputVoice(const VoiceSlot& slot)
    {
        return busVoiceOrMaster(slot.bus);
    }

    bool XAudio::busPaused(const VoiceSlot& slot)
    {
        const BusSlot* bus = findBus(slot.bus);
        return bus && bus->paused;
    }

    uint32_t XAudio::busChannelsFor(const std::vector<EffectDesc>& effects, uint32_t requested) const
    {
        uint32_t channels = requested > 0 ? (std::min)(requested, static_cast<uint32_t>(XAUDIO2_MAX_AUDIO_CHANNELS)) : _outputChannels;
        if (channels == 0) channels = 2;
        for (const auto& e : effects)
        {
            const uint32_t need = EffectRequiredChannels(e.type);
            if (need > 0) channels = (std::min)(channels, need);
        }
        return channels;
    }

    // そのチャンネル数の出力で、前の左 / 右は何番目か (出力と同じ数ならスピーカーの並び、他は 0 / 1)
    void XAudio::leftRightOf(uint32_t channels, int& left, int& right) const
    {
        if (channels == _outputChannels) { left = _leftChannel; right = _rightChannel; return; }
        if (channels >= 2) { left = 0; right = 1; return; }
        left = right = -1;
    }

    // 出力の並び (_outputChannels) の行列 → outChannels の行列 (左右へ畳む。後ろ / 横は 0.707、中央は両方へ 0.707、LFE は捨てる)
    void XAudio::foldMatrix(const float* in, uint32_t sourceChannels, float* out, uint32_t outChannels) const
    {
        float weightL[XAUDIO2_MAX_AUDIO_CHANNELS]{}, weightR[XAUDIO2_MAX_AUDIO_CHANNELS]{};
        uint32_t channel = 0;
        if (_channelMask != 0)
        {
            for (DWORD bit = 1; bit != 0 && channel < _outputChannels; bit <<= 1)
            {
                if (!(_channelMask & bit)) continue;
                float l = 0.0f, r = 0.0f;
                switch (bit)
                {
                case SPEAKER_FRONT_LEFT:  l = 1.0f; break;
                case SPEAKER_FRONT_RIGHT: r = 1.0f; break;
                case SPEAKER_LOW_FREQUENCY: break;
                case SPEAKER_BACK_LEFT: case SPEAKER_SIDE_LEFT: case SPEAKER_FRONT_LEFT_OF_CENTER: case SPEAKER_TOP_FRONT_LEFT: case SPEAKER_TOP_BACK_LEFT:
                    l = 0.7071f; break;
                case SPEAKER_BACK_RIGHT: case SPEAKER_SIDE_RIGHT: case SPEAKER_FRONT_RIGHT_OF_CENTER: case SPEAKER_TOP_FRONT_RIGHT: case SPEAKER_TOP_BACK_RIGHT:
                    r = 0.7071f; break;
                default: l = r = 0.7071f; break;   // 中央
                }
                weightL[channel] = l;
                weightR[channel] = r;
                channel++;
            }
        }
        else
        {
            if (_outputChannels >= 1) weightL[0] = 1.0f;
            if (_outputChannels >= 2) weightR[1] = 1.0f;
            if (_outputChannels == 1) weightR[0] = 1.0f;
        }
        for (uint32_t s = 0; s < sourceChannels; s++)
        {
            float l = 0.0f, r = 0.0f;
            for (uint32_t d = 0; d < _outputChannels; d++)
            {
                const float v = in[d * sourceChannels + s];
                l += v * weightL[d];
                r += v * weightR[d];
            }
            if (outChannels == 1) out[s] = (l + r) * 0.5f;
            else
            {
                for (uint32_t d = 0; d < outChannels; d++) out[d * sourceChannels + s] = 0.0f;
                out[0 * sourceChannels + s] = l;
                out[1 * sourceChannels + s] = r;
            }
        }
    }

    // エフェクトの XAPO を作って並べる (最後にメーター)。失敗したら作った物を返して false
    bool XAudio::makeChain(const BusSlot& bus, const std::vector<EffectDesc>& effects, uint32_t channels,
                           std::vector<IUnknown*>& objects, std::vector<XAUDIO2_EFFECT_DESCRIPTOR>& descriptors)
    {
        objects.clear();
        descriptors.clear();
        for (const auto& e : effects)
        {
            IUnknown* effect = CreateEffect(e);
            if (!effect)
            {
                char message[96];
                sprintf_s(message, "[Audio] Could not create the bus effect (type %u).", e.type);
                Core::Logger::Log(message);
                _lastError = message;
                releaseAll(objects);
                descriptors.clear();
                return false;
            }
            objects.push_back(effect);
            descriptors.push_back({ effect, e.enabled != 0, channels });
        }
        IUnknown* meter = nullptr;
        if (SUCCEEDED(XAudio2CreateVolumeMeter(&meter, 0)))
        {
            objects.push_back(meter);
            descriptors.push_back({ meter, bus.meter, channels });
        }
        return true;
    }

    // 値を全部入れる (作った直後 / チェーンを入れ替えた直後)
    void XAudio::applyBusEffects(BusSlot& bus)
    {
        for (uint32_t i = 0; i < bus.effects.size(); i++) ApplyEffectParameters(bus.voice, i, bus.effects[i], _outputSampleRate);
    }

    IXAudio2SubmixVoice* XAudio::createSubmix(BusSlot& bus, uint32_t channels)
    {
        std::vector<IUnknown*> objects;
        std::vector<XAUDIO2_EFFECT_DESCRIPTOR> descriptors;
        std::vector<EffectDesc> effects = bus.effects;
        if (!makeChain(bus, effects, channels, objects, descriptors))
        {
            effects.clear();   // エフェクト無しで作る (音は通す)
            makeChain(bus, effects, channels, objects, descriptors);
        }
        XAUDIO2_EFFECT_CHAIN chain{ static_cast<UINT32>(descriptors.size()), descriptors.data() };
        XAUDIO2_SEND_DESCRIPTOR send{ 0, busVoiceOrMaster(bus.parent) };
        XAUDIO2_VOICE_SENDS sends{ 1, &send };
        const UINT32 stage = STAGE_BASE - (std::min)(bus.depth, MAX_BUS_DEPTH);
        IXAudio2SubmixVoice* voice = nullptr;
        HRESULT hr = _pXAudio2->CreateSubmixVoice(&voice, channels, _outputSampleRate, 0, stage, &sends, descriptors.empty() ? nullptr : &chain);
        if (FAILED(hr) && !effects.empty())
        {
            // エフェクトがそのチャンネル数を受け付けない時など : エフェクト無しで作る
            logHr("CreateSubmixVoice (with effects)", hr);
            releaseAll(objects);
            effects.clear();
            makeChain(bus, effects, channels, objects, descriptors);
            chain = { static_cast<UINT32>(descriptors.size()), descriptors.data() };
            hr = _pXAudio2->CreateSubmixVoice(&voice, channels, _outputSampleRate, 0, stage, &sends, descriptors.empty() ? nullptr : &chain);
        }
        releaseAll(objects);
        if (FAILED(hr))
        {
            logHr("CreateSubmixVoice", hr);
            return nullptr;
        }
        bus.effects = effects;
        bus.channels = channels;
        IXAudio2SubmixVoice* previous = bus.voice;
        bus.voice = voice;
        applyBusEffects(bus);
        bus.voice = previous;   // 入れ替えは呼ぶ側で
        voice->SetVolume(bus.volume);
        return voice;
    }

    // 送り先を入れ直し、行列 / フィルターを書き直す (出力先のバスが変わった / 作り直された)
    void XAudio::refreshVoiceOutput(uint32_t index)
    {
        VoiceSlot& slot = _voices[index];
        if (!slot.source) return;
        XAUDIO2_SEND_DESCRIPTOR send[2]{ { (slot.filters & FILTER_HIGH) ? XAUDIO2_SEND_USEFILTER : 0u, outputVoice(slot) } };
        XAUDIO2_VOICE_SENDS sends{ 1, send };
        if (BusSlot* reverb = findBus(slot.reverbBus); reverb && slot.reverbLevel > 0.0f && slot.reverbBus != slot.bus)
        {
            send[1] = { 0u, reverb->voice };
            sends.SendCount = 2;
        }
        const HRESULT hr = slot.source->SetOutputVoices(&sends);
        if (FAILED(hr)) { logHr("SetOutputVoices", hr); return; }
        const BusSlot* bus = findBus(slot.bus);
        const uint32_t outChannels = bus ? bus->channels : _outputChannels;
        const uint32_t sourceChannels = outChannels > 0 && slot.outChannels > 0 ? static_cast<uint32_t>(slot.baseMatrix.size() / slot.outChannels) : 0;
        slot.outChannels = outChannels;
        if (sourceChannels > 0)
        {
            // 新しい送り先の既定の行列 (SetOutputVoices の直後は既定)
            slot.baseMatrix.assign(static_cast<size_t>(sourceChannels) * outChannels, 0.0f);
            slot.source->GetOutputMatrix(outputVoice(slot), sourceChannels, outChannels, slot.baseMatrix.data());
        }
        applyPan(slot);
        if (slot.filters != 0) applyFilter(slot);
    }

    // チャンネル数を変えて作り直す (ハンドルは同じ)。子のバスとボイスをつなぎ直してから前の物を壊す
    bool XAudio::rebuildBus(uint32_t index, uint32_t channels)
    {
        BusSlot& bus = _buses[index];
        IXAudio2SubmixVoice* fresh = createSubmix(bus, channels);
        if (!fresh) return false;
        IXAudio2SubmixVoice* old = bus.voice;
        bus.voice = fresh;
        const uint32_t handle = makeHandle(index, bus.generation);
        for (auto& child : _buses)
        {
            if (!child.alive || child.parent != handle || !child.voice) continue;
            XAUDIO2_SEND_DESCRIPTOR send{ 0, fresh };
            XAUDIO2_VOICE_SENDS sends{ 1, &send };
            child.voice->SetOutputVoices(&sends);
        }
        for (uint32_t i = 0; i < _voices.size(); i++)
        {
            const VoiceSlot& v = _voices[i];
            if (v.alive && (v.bus == handle || v.reverbBus == handle)) refreshVoiceOutput(i);
        }
        if (old) old->DestroyVoice();
        return true;
    }

    // ==========================================================================
    // 公開
    // ==========================================================================

    uint32_t XAudio::CreateBus(uint32_t parent, uint32_t channels)
    {
        if (!IsAvailable()) return INVALID_HANDLE;
        const BusSlot* parentSlot = findBus(parent);
        if (parent != INVALID_HANDLE && !parentSlot) parent = INVALID_HANDLE;
        const uint32_t depth = parentSlot ? parentSlot->depth + 1 : 0;
        if (depth >= MAX_BUS_DEPTH)
        {
            Core::Logger::Log("[Audio] Bus tree is too deep (64).");
            return INVALID_HANDLE;
        }
        uint32_t index;
        if (!_freeBuses.empty()) { index = _freeBuses.back(); _freeBuses.pop_back(); }
        else
        {
            if (_buses.size() >= 0xFFFF) return INVALID_HANDLE;
            index = static_cast<uint32_t>(_buses.size());
            _buses.emplace_back();
        }
        BusSlot& slot = _buses[index];
        const uint16_t generation = slot.generation;
        slot = BusSlot{};
        slot.generation = generation;
        slot.parent     = parent;
        slot.requested  = channels;
        slot.depth      = depth;
        IXAudio2SubmixVoice* voice = createSubmix(slot, busChannelsFor(slot.effects, channels));
        if (!voice)
        {
            _freeBuses.push_back(index);
            return INVALID_HANDLE;
        }
        slot.voice = voice;
        slot.alive = true;
        return makeHandle(index, slot.generation);
    }

    void XAudio::DestroyBus(uint32_t bus)
    {
        BusSlot* slot = findBus(bus);
        if (!slot) return;
        const uint32_t index = bus & 0xFFFF;
        const uint32_t parent = slot->parent;
        // 子のバスは親へ (段は親より小さいままなので、そのままつなげる)
        for (auto& child : _buses)
        {
            if (!child.alive || child.parent != bus || !child.voice) continue;
            child.parent = parent;
            XAUDIO2_SEND_DESCRIPTOR send{ 0, busVoiceOrMaster(parent) };
            XAUDIO2_VOICE_SENDS sends{ 1, &send };
            child.voice->SetOutputVoices(&sends);
        }
        // 中のボイスはマスターへ / リバーブへの送りはやめる
        IXAudio2SubmixVoice* voice = slot->voice;
        slot->alive = false;   // findBus で見えなくしてからつなぎ直す
        for (uint32_t i = 0; i < _voices.size(); i++)
        {
            VoiceSlot& v = _voices[i];
            if (!v.alive || (v.bus != bus && v.reverbBus != bus)) continue;
            if (v.bus == bus) v.bus = INVALID_HANDLE;
            if (v.reverbBus == bus) v.reverbBus = INVALID_HANDLE;
            refreshVoiceOutput(i);
            applyRunning(v);
        }
        if (voice) voice->DestroyVoice();
        BusSlot& s = _buses[index];
        const uint16_t generation = nextGeneration(s.generation);
        s = BusSlot{};
        s.generation = generation;
        _freeBuses.push_back(index);
    }

    void XAudio::SetBusVolume(uint32_t bus, float volume)
    {
        BusSlot* slot = findBus(bus);
        if (!slot) return;
        const float v = std::isfinite(volume) ? (std::max)(volume, 0.0f) : 1.0f;
        if (v == slot->volume) return;
        slot->volume = v;
        slot->voice->SetVolume(v);
    }

    bool XAudio::SetBusEffects(uint32_t bus, const EffectDesc* effects, uint32_t count)
    {
        BusSlot* slot = findBus(bus);
        if (!slot) return false;
        const uint32_t index = bus & 0xFFFF;
        std::vector<EffectDesc> list;
        for (uint32_t i = 0; effects && i < count; i++)
        {
            if (effects[i].type == EFFECT_NONE || effects[i].type >= EFFECT_TYPE_COUNT) continue;
            list.push_back(effects[i]);
        }
        const uint32_t channels = busChannelsFor(list, slot->requested);
        if (channels != slot->channels)
        {
            auto previous = slot->effects;
            slot->effects = list;
            if (!rebuildBus(index, channels))
            {
                _buses[index].effects = previous;
                return false;
            }
            return _buses[index].effects.size() == list.size();
        }

        bool sameTypes = list.size() == slot->effects.size();
        for (size_t i = 0; sameTypes && i < list.size(); i++) sameTypes = list[i].type == slot->effects[i].type;
        if (!sameTypes)
        {
            std::vector<IUnknown*> objects;
            std::vector<XAUDIO2_EFFECT_DESCRIPTOR> descriptors;
            if (!makeChain(*slot, list, slot->channels, objects, descriptors)) return false;
            XAUDIO2_EFFECT_CHAIN chain{ static_cast<UINT32>(descriptors.size()), descriptors.data() };
            const HRESULT hr = slot->voice->SetEffectChain(&chain);
            releaseAll(objects);
            if (FAILED(hr))
            {
                logHr("SetEffectChain", hr);
                return false;
            }
            slot->effects = list;
            applyBusEffects(*slot);
            return true;
        }

        // 種類が同じ : 変わった値 / 有効だけ
        for (uint32_t i = 0; i < list.size(); i++)
        {
            EffectDesc& current = slot->effects[i];
            const EffectDesc& next = list[i];
            if (std::memcmp(current.params, next.params, sizeof(next.params)) != 0) ApplyEffectParameters(slot->voice, i, next, _outputSampleRate);
            if ((current.enabled != 0) != (next.enabled != 0))
            {
                if (next.enabled) slot->voice->EnableEffect(i);
                else              slot->voice->DisableEffect(i);
            }
            current = next;
        }
        return true;
    }

    void XAudio::SetBusPaused(uint32_t bus, bool paused)
    {
        BusSlot* slot = findBus(bus);
        if (!slot || slot->paused == paused) return;
        slot->paused = paused;
        for (auto& v : _voices)
        {
            if (v.alive && v.bus == bus) applyRunning(v);
        }
    }

    void XAudio::SetBusMeter(uint32_t bus, bool enabled)
    {
        BusSlot* slot = findBus(bus);
        if (!slot || slot->meter == enabled) return;
        slot->meter = enabled;
        const UINT32 meterIndex = static_cast<UINT32>(slot->effects.size());
        if (enabled) slot->voice->EnableEffect(meterIndex);
        else         slot->voice->DisableEffect(meterIndex);
    }

    void XAudio::GetBusMeters(const uint32_t* buses, uint32_t count, BusMeter* out)
    {
        if (!buses || !out) return;
        for (uint32_t i = 0; i < count; i++)
        {
            out[i] = BusMeter{};
            BusSlot* slot = findBus(buses[i]);
            if (!slot || !slot->meter || slot->channels == 0) continue;
            float peaks[XAUDIO2_MAX_AUDIO_CHANNELS]{}, rms[XAUDIO2_MAX_AUDIO_CHANNELS]{};
            XAUDIO2FX_VOLUMEMETER_LEVELS levels{ peaks, rms, slot->channels };
            if (FAILED(slot->voice->GetEffectParameters(static_cast<UINT32>(slot->effects.size()), &levels, sizeof(levels)))) continue;
            for (uint32_t c = 0; c < slot->channels; c++)
            {
                out[i].peak = (std::max)(out[i].peak, peaks[c]);
                out[i].rms  = (std::max)(out[i].rms, rms[c]);
            }
        }
    }

    uint32_t XAudio::GetBusChannels(uint32_t bus)
    {
        const BusSlot* slot = findBus(bus);
        return slot ? slot->channels : 0;
    }

    void XAudio::SetVoiceOutput(uint32_t voice, uint32_t bus, uint32_t reverbBus, float reverbLevel)
    {
        VoiceSlot* slot = findVoice(voice);
        if (!slot) return;
        const uint32_t index = voice & 0xFFFF;
        if (!findBus(bus)) bus = INVALID_HANDLE;
        if (!findBus(reverbBus)) reverbBus = INVALID_HANDLE;
        const float level = std::isfinite(reverbLevel) ? (std::max)(reverbLevel, 0.0f) : 0.0f;
        const bool sendReverbBefore = slot->reverbBus != INVALID_HANDLE && slot->reverbLevel > 0.0f;
        const bool sendReverbAfter  = reverbBus != INVALID_HANDLE && level > 0.0f;
        const bool changeSends = bus != slot->bus || sendReverbBefore != sendReverbAfter || (sendReverbAfter && reverbBus != slot->reverbBus);
        if (!changeSends && level == slot->reverbLevel) return;
        slot->bus         = bus;
        slot->reverbBus   = reverbBus;
        slot->reverbLevel = level;
        if (changeSends) refreshVoiceOutput(index);
        else applyPan(_voices[index]);
        applyRunning(_voices[index]);
    }
}

/************************************
* End of file
************************************/
