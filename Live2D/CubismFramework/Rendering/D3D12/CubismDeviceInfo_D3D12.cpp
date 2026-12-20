/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismDeviceInfo_D3D11.cpp を元に作った
 */

#include "CubismDeviceInfo_D3D12.hpp"

#include <memory>
#include <unordered_map>
#include <algorithm>

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

namespace
{
    // デバイスに紐づいているデータ (D3D11 版は csmMap に値で持つが、中に std::vector を持つので unique_ptr にする)
    std::unordered_map<ID3D12Device*, std::unique_ptr<CubismDeviceInfo_D3D12>> s_deviceInfoList;

    csmUint32 s_frameCount = 2;   ///< 同時に GPU で動くフレームの数

    const csmUint32 UploadChunkMinSize   = 1024 * 1024;   ///< 書き込み用メモリの塊の最小の大きさ (1MB)
    const csmUint32 SrvHeapMinCapacity   = 1024;          ///< フレームごとの SRV ヒープの最初の大きさ (テーブル 3 個 x 約 340 回)
    const csmUint32 CpuHeapSize          = 64;            ///< CPU 側のディスクリプタのヒープ 1 個の大きさ
    const csmUint32 MaxAnisotropy        = 16;

    // サンプラーのテーブルの並び : 0 = 線形 / 1 = 点 / 2〜17 = 異方性 1〜16 (各 3 個 : s0 = それ / s1, s2 = 点)
    const csmUint32 SamplerTableCount    = 2 + MaxAnisotropy;
}

CubismDeviceInfo_D3D12* CubismDeviceInfo_D3D12::GetDeviceInfo(ID3D12Device* device)
{
    if (device == NULL)
    {
        return NULL;
    }
    auto found = s_deviceInfoList.find(device);
    if (found != s_deviceInfoList.end())
    {
        return found->second.get();
    }

    std::unique_ptr<CubismDeviceInfo_D3D12> info(new CubismDeviceInfo_D3D12());
    CubismDeviceInfo_D3D12* result = info.get();
    s_deviceInfoList[device] = std::move(info);
    if (!result->Initialize(device))
    {
        CubismLogError("CubismDeviceInfo_D3D12 : initialize failed");
    }
    return result;
}

void CubismDeviceInfo_D3D12::ReleaseDeviceInfo(ID3D12Device* device)
{
    s_deviceInfoList.erase(device);
}

void CubismDeviceInfo_D3D12::ReleaseAllDeviceInfo()
{
    s_deviceInfoList.clear();
}

void CubismDeviceInfo_D3D12::SetFrameCount(csmUint32 frameCount)
{
    // 既にデバイスの物が有る時は変えない (フレームの置き場の数が変わってしまう)
    if (frameCount == 0 || !s_deviceInfoList.empty())
    {
        return;
    }
    s_frameCount = frameCount;
}

csmUint32 CubismDeviceInfo_D3D12::GetFrameCount()
{
    return s_frameCount;
}

CubismDeviceInfo_D3D12::CubismDeviceInfo_D3D12()
    : _device(NULL)
    , _frameSerial(0)
    , _srvIncrement(0)
    , _samplerIncrement(0)
    , _nullSrv()
    , _currentRtv()
    , _currentFormat(DXGI_FORMAT_UNKNOWN)
{
}

CubismDeviceInfo_D3D12::~CubismDeviceInfo_D3D12()
{
    // オフスクリーンのレンダーターゲットは消える時にここへ捨てるのを頼むので、自分が消える前に片付ける
    _offscreenManager.ReleaseAllRenderTextures();
    _shader.Release();
    _pendingReleases.clear();
    _frameSlots.clear();
}

csmBool CubismDeviceInfo_D3D12::Initialize(ID3D12Device* device)
{
    _device = device;
    _srvIncrement = device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    _samplerIncrement = device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER);
    _rtvPool.Increment = device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    _srvPool.Increment = _srvIncrement;

    // フレームの置き場
    _frameSlots.resize(s_frameCount);
    for (FrameSlot& slot : _frameSlots)
    {
        slot.CurrentChunk = 0;
        slot.SrvCapacity = 0;
        slot.SrvUsed = 0;
    }

    // 空の SRV (マスク / ブレンドを使わない描画の t1, t2)
    _nullSrv = AllocateCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    {
        D3D12_SHADER_RESOURCE_VIEW_DESC desc = {};
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        desc.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        desc.Texture2D.MipLevels = 1;
        device->CreateShaderResourceView(NULL, &desc, _nullSrv);
    }

    // サンプラー (CubismRenderState_D3D11 と同じ設定)
    {
        D3D12_DESCRIPTOR_HEAP_DESC desc = {};
        desc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER;
        desc.NumDescriptors = SamplerTableCount * 3;
        desc.Flags = D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE;
        if (FAILED(device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&_samplerHeap))))
        {
            CubismLogError("CubismDeviceInfo_D3D12 : sampler heap create failed");
            return false;
        }

        D3D12_SAMPLER_DESC drawable = {};
        drawable.Filter = D3D12_FILTER_MIN_MAG_MIP_LINEAR;
        drawable.AddressU = D3D12_TEXTURE_ADDRESS_MODE_WRAP;
        drawable.AddressV = D3D12_TEXTURE_ADDRESS_MODE_WRAP;
        drawable.AddressW = D3D12_TEXTURE_ADDRESS_MODE_WRAP;
        drawable.MipLODBias = 0.0f;
        drawable.MaxAnisotropy = 1;
        drawable.ComparisonFunc = D3D12_COMPARISON_FUNC_NEVER;
        drawable.MinLOD = -D3D12_FLOAT32_MAX;
        drawable.MaxLOD = D3D12_FLOAT32_MAX;

        D3D12_SAMPLER_DESC other = drawable;
        other.Filter = D3D12_FILTER_MIN_MAG_MIP_POINT;

        D3D12_CPU_DESCRIPTOR_HANDLE cpu = _samplerHeap->GetCPUDescriptorHandleForHeapStart();
        for (csmUint32 table = 0; table < SamplerTableCount; ++table)
        {
            D3D12_SAMPLER_DESC first = other;
            if (table == 0)
            {
                first = drawable;
            }
            else if (table >= 2)
            {
                first = drawable;
                first.Filter = D3D12_FILTER_ANISOTROPIC;
                first.MaxAnisotropy = table - 1;
            }
            device->CreateSampler(&first, cpu);
            cpu.ptr += _samplerIncrement;
            device->CreateSampler(&other, cpu);
            cpu.ptr += _samplerIncrement;
            device->CreateSampler(&other, cpu);
            cpu.ptr += _samplerIncrement;
        }
    }

    // ルートシグネチャ (シェーダーは使う時にコンパイルする)
    if (!_shader.Setup(device))
    {
        return false;
    }
    return true;
}

CubismDeviceInfo_D3D12::FrameSlot& CubismDeviceInfo_D3D12::GetCurrentSlot()
{
    return _frameSlots[static_cast<size_t>(_frameSerial % _frameSlots.size())];
}

void CubismDeviceInfo_D3D12::BeginFrame()
{
    ++_frameSerial;
    _barriersThisFrame = 0;
    _copiesThisFrame = 0;

    // frameCount フレーム前までに捨てるよう頼まれた物は、もう GPU が使っていない
    const csmUint64 frameCount = _frameSlots.size();
    if (_frameSerial > frameCount)
    {
        const csmUint64 limit = _frameSerial - frameCount;
        _pendingReleases.erase(
            std::remove_if(_pendingReleases.begin(), _pendingReleases.end(),
                [limit](const PendingRelease& item) { return item.Serial <= limit; }),
            _pendingReleases.end());
    }

    // 今のフレームの置き場を最初から使う
    FrameSlot& slot = GetCurrentSlot();
    for (UploadChunk& chunk : slot.UploadChunks)
    {
        chunk.Offset = 0;
    }
    slot.CurrentChunk = 0;
    slot.SrvUsed = 0;

    _currentRtv.ptr = 0;
    _currentFormat = DXGI_FORMAT_UNKNOWN;

    _offscreenManager.BeginFrameProcess();
}

void CubismDeviceInfo_D3D12::EndFrame()
{
    _offscreenManager.EndFrameProcess();
    _offscreenManager.ReleaseStaleRenderTextures();
}

void* CubismDeviceInfo_D3D12::AllocateUpload(csmSizeInt size, csmSizeInt alignment, D3D12_GPU_VIRTUAL_ADDRESS* outGpu,
                                              ID3D12Resource** outResource, csmSizeInt* outOffset)
{
    if (_frameSlots.empty() || size == 0)
    {
        return NULL;
    }
    if (alignment == 0)
    {
        alignment = 4;
    }

    FrameSlot& slot = GetCurrentSlot();

    // 今の塊から順に、入る所を探す
    while (slot.CurrentChunk < slot.UploadChunks.size())
    {
        UploadChunk& chunk = slot.UploadChunks[slot.CurrentChunk];
        const csmSizeInt offset = (chunk.Offset + alignment - 1) / alignment * alignment;
        if (offset + size <= chunk.Size)
        {
            chunk.Offset = offset + size;
            if (outGpu != NULL)
            {
                *outGpu = chunk.Gpu + offset;
            }
            if (outResource != NULL)
            {
                *outResource = chunk.Resource.Get();
            }
            if (outOffset != NULL)
            {
                *outOffset = offset;
            }
            return chunk.Cpu + offset;
        }
        ++slot.CurrentChunk;
    }

    // 入らなければ塊を足す (次からは同じ数の塊で足りる)
    UploadChunk chunk = {};
    chunk.Size = UploadChunkMinSize;
    if (!slot.UploadChunks.empty())
    {
        chunk.Size = (std::max)(chunk.Size, slot.UploadChunks.back().Size * 2);
    }
    while (chunk.Size < size + alignment)
    {
        chunk.Size *= 2;
    }

    D3D12_HEAP_PROPERTIES heap = {};
    heap.Type = D3D12_HEAP_TYPE_UPLOAD;
    D3D12_RESOURCE_DESC desc = {};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    desc.Width = chunk.Size;
    desc.Height = 1;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.Format = DXGI_FORMAT_UNKNOWN;
    desc.SampleDesc.Count = 1;
    desc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    if (FAILED(_device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, D3D12_RESOURCE_STATE_GENERIC_READ, NULL, IID_PPV_ARGS(&chunk.Resource))))
    {
        CubismLogError("CubismDeviceInfo_D3D12 : upload buffer create failed (%u)", chunk.Size);
        return NULL;
    }
    chunk.Resource->SetName(L"CubismUpload_D3D12");
    D3D12_RANGE readRange = { 0, 0 };
    void* mapped = NULL;
    chunk.Resource->Map(0, &readRange, &mapped);
    chunk.Cpu = static_cast<csmUint8*>(mapped);
    chunk.Gpu = chunk.Resource->GetGPUVirtualAddress();
    chunk.Offset = size;   // 先頭は 256 の倍数なので、どの境界にも合う
    if (outGpu != NULL)
    {
        *outGpu = chunk.Gpu;
    }
    if (outResource != NULL)
    {
        *outResource = chunk.Resource.Get();
    }
    if (outOffset != NULL)
    {
        *outOffset = 0;
    }
    slot.UploadChunks.push_back(chunk);
    slot.CurrentChunk = static_cast<csmUint32>(slot.UploadChunks.size() - 1);
    return chunk.Cpu;
}

csmBool CubismDeviceInfo_D3D12::GrowSrvHeap(FrameSlot& slot, csmUint32 required)
{
    csmUint32 capacity = (std::max)(SrvHeapMinCapacity, slot.SrvCapacity * 2);
    while (capacity < required)
    {
        capacity *= 2;
    }

    D3D12_DESCRIPTOR_HEAP_DESC desc = {};
    desc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
    desc.NumDescriptors = capacity;
    desc.Flags = D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE;
    Microsoft::WRL::ComPtr<ID3D12DescriptorHeap> heap;
    if (FAILED(_device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&heap))))
    {
        CubismLogError("CubismDeviceInfo_D3D12 : SRV heap create failed (%u)", capacity);
        return false;
    }
    heap->SetName(L"CubismSrvRing_D3D12");

    // 古いヒープは、このフレームの前の描画がまだ使うので、GPU が使い終わってから捨てる
    if (slot.SrvHeap)
    {
        DeferRelease(slot.SrvHeap.Get());
    }
    slot.SrvHeap = heap;
    slot.SrvCapacity = capacity;
    slot.SrvUsed = 0;
    return true;
}

void CubismDeviceInfo_D3D12::BindDescriptorHeaps(ID3D12GraphicsCommandList* commandList)
{
    FrameSlot& slot = GetCurrentSlot();
    if (!slot.SrvHeap)
    {
        GrowSrvHeap(slot, SrvHeapMinCapacity);
    }
    ID3D12DescriptorHeap* heaps[2] = { slot.SrvHeap.Get(), _samplerHeap.Get() };
    commandList->SetDescriptorHeaps(2, heaps);
}

D3D12_GPU_DESCRIPTOR_HANDLE CubismDeviceInfo_D3D12::CopySrvTable(ID3D12GraphicsCommandList* commandList, const D3D12_CPU_DESCRIPTOR_HANDLE* views, csmUint32 count)
{
    FrameSlot& slot = GetCurrentSlot();
    if (!slot.SrvHeap || slot.SrvUsed + count > slot.SrvCapacity)
    {
        // 足りない : 大きいヒープに替えて付け直す (前の描画のテーブルは古いヒープを指したまま。GPU では問題ない)
        if (!GrowSrvHeap(slot, count))
        {
            D3D12_GPU_DESCRIPTOR_HANDLE none = {};
            return none;
        }
        BindDescriptorHeaps(commandList);
    }

    D3D12_CPU_DESCRIPTOR_HANDLE dst = slot.SrvHeap->GetCPUDescriptorHandleForHeapStart();
    dst.ptr += static_cast<SIZE_T>(slot.SrvUsed) * _srvIncrement;
    D3D12_GPU_DESCRIPTOR_HANDLE gpu = slot.SrvHeap->GetGPUDescriptorHandleForHeapStart();
    gpu.ptr += static_cast<UINT64>(slot.SrvUsed) * _srvIncrement;

    for (csmUint32 i = 0; i < count; ++i)
    {
        const D3D12_CPU_DESCRIPTOR_HANDLE src = (views[i].ptr != 0) ? views[i] : _nullSrv;
        _device->CopyDescriptorsSimple(1, dst, src, D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        dst.ptr += _srvIncrement;
    }
    slot.SrvUsed += count;
    return gpu;
}

D3D12_GPU_DESCRIPTOR_HANDLE CubismDeviceInfo_D3D12::GetSamplerTable(Sampler sampler, csmFloat32 anisotropy)
{
    csmUint32 table = 1;
    switch (sampler)
    {
    case Sampler_Drawable:
        table = 0;
        break;
    case Sampler_Other:
    default:
        table = 1;
        break;
    case Sampler_Anisotropy:
    {
        // D3D11 版は MaxAnisotropy = (UINT)anisotropy で作り直す。D3D12 版は 1〜16 を先に作ってある
        csmUint32 level = static_cast<csmUint32>(anisotropy);
        level = (std::max)(1u, (std::min)(MaxAnisotropy, level));
        table = 2 + level - 1;
        break;
    }
    }
    D3D12_GPU_DESCRIPTOR_HANDLE gpu = _samplerHeap->GetGPUDescriptorHandleForHeapStart();
    gpu.ptr += static_cast<UINT64>(table) * 3 * _samplerIncrement;
    return gpu;
}

CubismDeviceInfo_D3D12::CpuDescriptorPool& CubismDeviceInfo_D3D12::GetPool(D3D12_DESCRIPTOR_HEAP_TYPE type)
{
    return (type == D3D12_DESCRIPTOR_HEAP_TYPE_RTV) ? _rtvPool : _srvPool;
}

D3D12_CPU_DESCRIPTOR_HANDLE CubismDeviceInfo_D3D12::AllocateCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE type)
{
    CpuDescriptorPool& pool = GetPool(type);
    if (pool.FreeList.empty())
    {
        D3D12_DESCRIPTOR_HEAP_DESC desc = {};
        desc.Type = type;
        desc.NumDescriptors = CpuHeapSize;
        desc.Flags = D3D12_DESCRIPTOR_HEAP_FLAG_NONE;
        Microsoft::WRL::ComPtr<ID3D12DescriptorHeap> heap;
        if (FAILED(_device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&heap))))
        {
            CubismLogError("CubismDeviceInfo_D3D12 : CPU descriptor heap create failed");
            D3D12_CPU_DESCRIPTOR_HANDLE none = {};
            return none;
        }
        D3D12_CPU_DESCRIPTOR_HANDLE start = heap->GetCPUDescriptorHandleForHeapStart();
        // 後ろから積み、前から使う
        for (csmUint32 i = CpuHeapSize; i > 0; --i)
        {
            D3D12_CPU_DESCRIPTOR_HANDLE handle = start;
            handle.ptr += static_cast<SIZE_T>(i - 1) * pool.Increment;
            pool.FreeList.push_back(handle);
        }
        pool.Heaps.push_back(heap);
    }
    const D3D12_CPU_DESCRIPTOR_HANDLE handle = pool.FreeList.back();
    pool.FreeList.pop_back();
    return handle;
}

void CubismDeviceInfo_D3D12::FreeCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE type, D3D12_CPU_DESCRIPTOR_HANDLE handle)
{
    if (handle.ptr == 0)
    {
        return;
    }
    GetPool(type).FreeList.push_back(handle);
}

void CubismDeviceInfo_D3D12::DeferRelease(IUnknown* object)
{
    if (object == NULL)
    {
        return;
    }
    PendingRelease item;
    item.Serial = _frameSerial;
    item.Object = object;
    _pendingReleases.push_back(item);
}

void CubismDeviceInfo_D3D12::SetCurrentRenderTarget(D3D12_CPU_DESCRIPTOR_HANDLE rtv, DXGI_FORMAT format)
{
    _currentRtv = rtv;
    _currentFormat = format;
}

csmSizeInt CubismDeviceInfo_D3D12::GetUploadBytesThisFrame() const
{
    if (_frameSlots.empty())
    {
        return 0;
    }
    const FrameSlot& slot = _frameSlots[static_cast<size_t>(_frameSerial % _frameSlots.size())];
    csmSizeInt total = 0;
    for (const UploadChunk& chunk : slot.UploadChunks)
    {
        total += chunk.Offset;
    }
    return total;
}

csmUint32 CubismDeviceInfo_D3D12::GetSrvDescriptorsThisFrame() const
{
    if (_frameSlots.empty())
    {
        return 0;
    }
    return _frameSlots[static_cast<size_t>(_frameSerial % _frameSlots.size())].SrvUsed;
}

}}}}

//------------ LIVE2D NAMESPACE ------------
