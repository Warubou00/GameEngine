/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismOffscreenManager_D3D11 を元に作った (中身は同じ)
 */

#pragma once

#include "Rendering/ICubismOffscreenManager.hpp"
#include "CubismRenderTarget_D3D12.hpp"

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

/**
 * @brief   オフスクリーン描画用のレンダーターゲットの使い回し (デバイスごと)
 */
class CubismOffscreenManager_D3D12 : public ICubismOffscreenManager<CubismRenderTarget_D3D12>
{
public:
    CubismOffscreenManager_D3D12();
    ~CubismOffscreenManager_D3D12();

    /**
     * @brief   使っていないレンダーターゲットを返す (無ければ作る。大きさが違えば作り直す)
     */
    CubismRenderTarget_D3D12* GetOffscreenRenderTarget(ID3D12Device* device, csmUint32 width, csmUint32 height);
};

}}}}

//------------ LIVE2D NAMESPACE ------------
