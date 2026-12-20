/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismOffscreenManager_D3D11.cpp を元に作った (中身は同じ)
 */

#include "CubismOffscreenManager_D3D12.hpp"

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

CubismOffscreenManager_D3D12::CubismOffscreenManager_D3D12()
{
}

CubismOffscreenManager_D3D12::~CubismOffscreenManager_D3D12()
{
}

CubismRenderTarget_D3D12* CubismOffscreenManager_D3D12::GetOffscreenRenderTarget(ID3D12Device* device, csmUint32 width, csmUint32 height)
{
    // 使用数を更新
    UpdateRenderTargetCount();

    // 使われていないリソースコンテナがあればそれを返す
    CubismRenderTarget_D3D12* offscreenRenderTarget = GetUnusedOffscreenRenderTarget();
    if (offscreenRenderTarget != nullptr)
    {
        // サイズが違う場合は再作成する
        if (offscreenRenderTarget->GetBufferWidth() != width || offscreenRenderTarget->GetBufferHeight() != height)
        {
            offscreenRenderTarget->CreateRenderTarget(device, width, height);
        }
        return offscreenRenderTarget;
    }

    // 新規にレンダーターゲットを作成して登録する
    offscreenRenderTarget = CreateOffscreenRenderTarget();
    offscreenRenderTarget->CreateRenderTarget(device, width, height);
    return offscreenRenderTarget;
}

}}}}

//------------ LIVE2D NAMESPACE ------------
