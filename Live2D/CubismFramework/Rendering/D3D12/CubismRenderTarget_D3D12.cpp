/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismRenderTarget_D3D11.cpp を元に作った
 */

#include "CubismRenderTarget_D3D12.hpp"
#include "CubismDeviceInfo_D3D12.hpp"

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

// 写した物どうしで共有する実体。最後の 1 個が消える時に、GPU が使い終わってから捨てるよう頼む
struct CubismRenderTarget_D3D12::Impl
{
    CubismDeviceInfo_D3D12*                 Info = NULL;
    Microsoft::WRL::ComPtr<ID3D12Resource>  Texture;
    D3D12_RESOURCE_STATES                   State = D3D12_RESOURCE_STATE_COMMON;
    D3D12_CPU_DESCRIPTOR_HANDLE             Rtv = {};
    D3D12_CPU_DESCRIPTOR_HANDLE             Srv = {};
    D3D12_CPU_DESCRIPTOR_HANDLE             BackupRtv = {};       ///< BeginDraw の前の描画先
    DXGI_FORMAT                             BackupFormat = DXGI_FORMAT_UNKNOWN;
    csmUint32                               Width = 0;
    csmUint32                               Height = 0;

    ~Impl()
    {
        if (Info == NULL)
        {
            return;
        }
        if (Texture)
        {
            Info->DeferRelease(Texture.Get());
            Texture.Reset();
        }
        // ディスクリプタは記録の時に読まれるので、すぐ返して良い
        if (Rtv.ptr != 0)
        {
            Info->FreeCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE_RTV, Rtv);
        }
        if (Srv.ptr != 0)
        {
            Info->FreeCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, Srv);
        }
    }
};

namespace
{
    D3D12_RESOURCE_BARRIER MakeTransition(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
    {
        D3D12_RESOURCE_BARRIER barrier = {};
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Transition.pResource = resource;
        barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        barrier.Transition.StateBefore = before;
        barrier.Transition.StateAfter = after;
        return barrier;
    }
}

void CubismRenderTarget_D3D12::CopyBuffer(ID3D12GraphicsCommandList* commandList, CubismRenderTarget_D3D12& src, CubismRenderTarget_D3D12& dst)
{
    if (!src.IsValid() || !dst.IsValid())
    {
        return;
    }

    // 写す元が今の描画先でも良い (写した後で元の状態に戻す)
    // バリアは 1 回ずつ出すと GPU がその度に止まるので、前と後で 1 回にまとめる
    // 写し先はシェーダーで読むために写すので、後は PIXEL_SHADER_RESOURCE にしておく
    const D3D12_RESOURCE_STATES srcState = src._impl->State;
    D3D12_RESOURCE_BARRIER barriers[2] = {};
    csmUint32 count = 0;
    if (srcState != D3D12_RESOURCE_STATE_COPY_SOURCE)
    {
        barriers[count++] = MakeTransition(src._impl->Texture.Get(), srcState, D3D12_RESOURCE_STATE_COPY_SOURCE);
    }
    if (dst._impl->State != D3D12_RESOURCE_STATE_COPY_DEST)
    {
        barriers[count++] = MakeTransition(dst._impl->Texture.Get(), dst._impl->State, D3D12_RESOURCE_STATE_COPY_DEST);
    }
    if (count > 0)
    {
        commandList->ResourceBarrier(count, barriers);
        src._impl->Info->CountBarriers(count);
    }

    commandList->CopyResource(dst._impl->Texture.Get(), src._impl->Texture.Get());
    src._impl->Info->CountCopy();

    count = 0;
    if (srcState != D3D12_RESOURCE_STATE_COPY_SOURCE)
    {
        barriers[count++] = MakeTransition(src._impl->Texture.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, srcState);
    }
    barriers[count++] = MakeTransition(dst._impl->Texture.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
    commandList->ResourceBarrier(count, barriers);
    src._impl->Info->CountBarriers(count);
    src._impl->State = srcState;
    dst._impl->State = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
}

CubismRenderTarget_D3D12::CubismRenderTarget_D3D12()
{
}

void CubismRenderTarget_D3D12::BeginDraw(ID3D12GraphicsCommandList* commandList)
{
    if (!IsValid())
    {
        return;
    }

    CubismDeviceInfo_D3D12* info = _impl->Info;

    // 今の描画先を覚えておく (D3D11 版の OMGetRenderTargets の代わり)
    _impl->BackupRtv = info->GetCurrentRenderTargetView();
    _impl->BackupFormat = info->GetCurrentRenderTargetFormat();

    Transition(commandList, D3D12_RESOURCE_STATE_RENDER_TARGET);
    commandList->OMSetRenderTargets(1, &_impl->Rtv, FALSE, NULL);
    info->SetCurrentRenderTarget(_impl->Rtv, Format);
}

void CubismRenderTarget_D3D12::EndDraw(ID3D12GraphicsCommandList* commandList)
{
    if (!IsValid())
    {
        return;
    }

    // 描画先を元に戻す
    if (_impl->BackupRtv.ptr != 0)
    {
        commandList->OMSetRenderTargets(1, &_impl->BackupRtv, FALSE, NULL);
    }
    _impl->Info->SetCurrentRenderTarget(_impl->BackupRtv, _impl->BackupFormat);
    _impl->BackupRtv.ptr = 0;
    _impl->BackupFormat = DXGI_FORMAT_UNKNOWN;
}

void CubismRenderTarget_D3D12::Clear(ID3D12GraphicsCommandList* commandList, float r, float g, float b, float a)
{
    if (!IsValid())
    {
        return;
    }
    const float clearColor[4] = { r, g, b, a };
    Transition(commandList, D3D12_RESOURCE_STATE_RENDER_TARGET);
    commandList->ClearRenderTargetView(_impl->Rtv, clearColor, 0, NULL);
}

csmBool CubismRenderTarget_D3D12::CreateRenderTarget(ID3D12Device* device, csmUint32 displayBufferWidth, csmUint32 displayBufferHeight, csmBool clearToWhite)
{
    // 一旦削除
    DestroyRenderTarget();

    if (device == NULL || displayBufferWidth == 0 || displayBufferHeight == 0)
    {
        return false;
    }

    std::shared_ptr<Impl> impl = std::make_shared<Impl>();
    impl->Info = CubismDeviceInfo_D3D12::GetDeviceInfo(device);

    D3D12_HEAP_PROPERTIES heap = {};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;

    D3D12_RESOURCE_DESC desc = {};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = displayBufferWidth;
    desc.Height = displayBufferHeight;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.Format = Format;
    desc.SampleDesc.Count = 1;
    desc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
    desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;

    // 消す色はマスク (1,1,1,1) とオフスクリーン (0,0,0,0) で違うので、使い道ごとに最適化の値を付ける
    // (以前は付けておらず、消すたびにデバッグレイヤーの警告が出ていた。v7.9 L2D2)
    // 作った直後はシェーダーのリソース (マスクは描く前に必ず消すので、どちらでも良い)
    D3D12_CLEAR_VALUE clearValue = {};
    clearValue.Format = Format;
    const float clearLevel = clearToWhite ? 1.0f : 0.0f;
    clearValue.Color[0] = clearLevel;
    clearValue.Color[1] = clearLevel;
    clearValue.Color[2] = clearLevel;
    clearValue.Color[3] = clearLevel;
    impl->State = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, impl->State, &clearValue, IID_PPV_ARGS(&impl->Texture))))
    {
        CubismLogError("Error : create offscreen texture");
        return false;
    }
    impl->Texture->SetName(L"CubismRenderTarget_D3D12");

    // レンダーターゲットビュー
    impl->Rtv = impl->Info->AllocateCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
    D3D12_RENDER_TARGET_VIEW_DESC rtvDesc = {};
    rtvDesc.Format = Format;
    rtvDesc.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2D;
    device->CreateRenderTargetView(impl->Texture.Get(), &rtvDesc, impl->Rtv);

    // シェーダーリソースビュー
    impl->Srv = impl->Info->AllocateCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    D3D12_SHADER_RESOURCE_VIEW_DESC srvDesc = {};
    srvDesc.Format = Format;
    srvDesc.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
    srvDesc.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
    srvDesc.Texture2D.MipLevels = 1;
    device->CreateShaderResourceView(impl->Texture.Get(), &srvDesc, impl->Srv);

    impl->Width = displayBufferWidth;
    impl->Height = displayBufferHeight;
    _impl = impl;
    return true;
}

void CubismRenderTarget_D3D12::DestroyRenderTarget()
{
    // 他に写した物が無ければ、ここで実体が消える (GPU が使い終わってから捨てる)
    _impl.reset();
}

void CubismRenderTarget_D3D12::TransitionToShaderResource(ID3D12GraphicsCommandList* commandList)
{
    Transition(commandList, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
}

void CubismRenderTarget_D3D12::Transition(ID3D12GraphicsCommandList* commandList, D3D12_RESOURCE_STATES state)
{
    if (!IsValid() || _impl->State == state)
    {
        return;
    }
    const D3D12_RESOURCE_BARRIER barrier = MakeTransition(_impl->Texture.Get(), _impl->State, state);
    commandList->ResourceBarrier(1, &barrier);
    _impl->Info->CountBarriers(1);
    _impl->State = state;
}

D3D12_CPU_DESCRIPTOR_HANDLE CubismRenderTarget_D3D12::GetTextureView() const
{
    D3D12_CPU_DESCRIPTOR_HANDLE handle = {};
    return _impl ? _impl->Srv : handle;
}

D3D12_CPU_DESCRIPTOR_HANDLE CubismRenderTarget_D3D12::GetRenderTargetView() const
{
    D3D12_CPU_DESCRIPTOR_HANDLE handle = {};
    return _impl ? _impl->Rtv : handle;
}

ID3D12Resource* CubismRenderTarget_D3D12::GetResource() const
{
    return _impl ? _impl->Texture.Get() : NULL;
}

csmUint32 CubismRenderTarget_D3D12::GetBufferWidth() const
{
    return _impl ? _impl->Width : 0;
}

csmUint32 CubismRenderTarget_D3D12::GetBufferHeight() const
{
    return _impl ? _impl->Height : 0;
}

csmBool CubismRenderTarget_D3D12::IsValid() const
{
    return _impl && _impl->Texture;
}

}}}}

//------------ LIVE2D NAMESPACE ------------
