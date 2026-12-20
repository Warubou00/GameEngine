/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismType_D3D11.hpp を元に作った
 */

#pragma once

#include "CubismNativeInclude_D3D12.hpp"

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework {

/**
 * @brief   D3D12 基本頂点 (D3D11 版と同じ並び)
 */
struct CubismVertexD3D12
{
    float x, y;     // Position
    float u, v;     // UVs
};

/**
 * @brief   シェーダーの定数バッファ (D3D11 版と同じ並び。192 byte、GPU 上では 256 byte 境界に置く)
 */
struct CubismConstantBufferD3D12
{
    DirectX::XMFLOAT4X4 projectMatrix;
    DirectX::XMFLOAT4X4 clipMatrix;
    DirectX::XMFLOAT4 baseColor;
    DirectX::XMFLOAT4 multiplyColor;
    DirectX::XMFLOAT4 screenColor;
    DirectX::XMFLOAT4 channelFlag;
};

/**
 * @brief   モデルを描く最終の描画先 (呼び出し側が用意する物)
 *
 *  - Resource は StartFrame の時点で D3D12_RESOURCE_STATE_RENDER_TARGET にしておくこと (レンダラーは状態を変えない)
 *  - Rtv は呼び出し側の RTV ヒープのハンドル (記録の時に読まれるので、記録の間だけ有効なら良い)
 *  - Format はパイプラインを選ぶのに使う
 */
struct CubismRenderTargetDesc_D3D12
{
    D3D12_CPU_DESCRIPTOR_HANDLE Rtv;
    DXGI_FORMAT                 Format;
};

}}}
//------------ LIVE2D NAMESPACE ------------
