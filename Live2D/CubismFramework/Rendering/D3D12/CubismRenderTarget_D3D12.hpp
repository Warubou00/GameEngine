/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismRenderTarget_D3D11 を元に作った
 *  - D3D11 版は深度バッファも作るが、描画で深度を使わないので D3D12 版は作らない
 *  - D3D12 にはリソースの状態があるので、今の状態を覚えておき、必要な時だけバリアを張る
 *  - D3D11 版と同じく値で写される (csmVector に入る) ので、中身は共有の実体 (Impl) に持つ。写した物どうしで状態がずれない
 *  - 消す時は GPU が使い終わるまで待つ (CubismDeviceInfo_D3D12::DeferRelease)
 */

#pragma once

#include "CubismNativeInclude_D3D12.hpp"
#include "CubismFramework.hpp"

#include <memory>

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

class CubismDeviceInfo_D3D12;

/**
 * @brief   オフスクリーンの描画先 (RGBA8)
 */
class CubismRenderTarget_D3D12
{
public:
    // レンダーターゲットの形式 (D3D11 版と同じ)
    static const DXGI_FORMAT Format = DXGI_FORMAT_R8G8B8A8_UNORM;

    /**
     * @brief   src の中身を dst に写す (大きさは同じであること)
     */
    static void CopyBuffer(ID3D12GraphicsCommandList* commandList, CubismRenderTarget_D3D12& src, CubismRenderTarget_D3D12& dst);

    CubismRenderTarget_D3D12();

    /**
     * @brief   描画先をこれにする (前の描画先は EndDraw で戻す)
     */
    void BeginDraw(ID3D12GraphicsCommandList* commandList);

    /**
     * @brief   BeginDraw の前の描画先に戻す
     */
    void EndDraw(ID3D12GraphicsCommandList* commandList);

    /**
     * @brief   色を消す (BeginDraw の後に呼ぶ)
     */
    void Clear(ID3D12GraphicsCommandList* commandList, float r, float g, float b, float a);

    /**
     * @brief   作る (前の物は消す)
     * @param   clearToWhite   いつも白 (1,1,1,1) で消すか (マスク)。false はいつも (0,0,0,0) で消す物 (オフスクリーン)
     */
    csmBool CreateRenderTarget(ID3D12Device* device, csmUint32 displayBufferWidth, csmUint32 displayBufferHeight, csmBool clearToWhite = false);

    /**
     * @brief   消す (GPU が使い終わってから実体を捨てる)
     */
    void DestroyRenderTarget();

    /**
     * @brief   シェーダーで読めるようにする (状態をピクセルシェーダーのリソースにする)
     */
    void TransitionToShaderResource(ID3D12GraphicsCommandList* commandList);

    /**
     * @brief   状態を変える (今と同じなら何もしない)
     */
    void Transition(ID3D12GraphicsCommandList* commandList, D3D12_RESOURCE_STATES state);

    /**
     * @brief   SRV (シェーダーから見えないヒープのハンドル。描画の時にリングへ写して使う)
     */
    D3D12_CPU_DESCRIPTOR_HANDLE GetTextureView() const;

    /**
     * @brief   RTV
     */
    D3D12_CPU_DESCRIPTOR_HANDLE GetRenderTargetView() const;

    ID3D12Resource* GetResource() const;

    csmUint32 GetBufferWidth() const;
    csmUint32 GetBufferHeight() const;
    csmBool IsValid() const;

private:
    struct Impl;
    std::shared_ptr<Impl> _impl;   ///< 写した物どうしで共有する実体
};

}}}}

//------------ LIVE2D NAMESPACE ------------
