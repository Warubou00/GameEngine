/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismOffscreenRenderTarget_D3D11 を元に作った (中身は同じ)
 */

#pragma once

#include "Rendering/ICubismOffscreenRenderTarget.hpp"
#include "CubismOffscreenManager_D3D12.hpp"

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

/**
 * @brief   モデルのオフスクリーン 1 個 (5.3 のパーツのオフスクリーン)
 */
class CubismOffscreenRenderTarget_D3D12 : public ICubismOffscreenRenderTarget<CubismOffscreenRenderTarget_D3D12, CubismRenderTarget_D3D12>
{
public:
    CubismOffscreenRenderTarget_D3D12();
    ~CubismOffscreenRenderTarget_D3D12();

    /**
     * @brief   描画先を用意する (使っていなければマネージャーから借りる)
     */
    void SetOffscreenRenderTarget(ID3D12Device* device, CubismOffscreenManager_D3D12* offscreenManager, csmUint32 width, csmUint32 height);

    csmBool GetUsingRenderTextureState(CubismOffscreenManager_D3D12* offscreenManager) const;

    /**
     * @brief   借りた描画先を返す
     */
    void StopUsingRenderTexture(CubismOffscreenManager_D3D12* offscreenManager);
};

}}}}

//------------ LIVE2D NAMESPACE ------------
