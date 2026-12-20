/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismDeviceInfo_D3D11 を元に作った
 *
 *  デバイスごとに 1 個。D3D11 版の役目 (シェーダー / オフスクリーンの管理) に加え、D3D12 で要る物を持つ :
 *   - フレームごとの書き込み用メモリ (頂点 / 定数バッファ。アップロードヒープの使い捨てのリング)
 *   - フレームごとのシェーダーから見えるディスクリプタヒープ (SRV のテーブルを毎回ここへ写す) とサンプラーのヒープ
 *   - シェーダーから見えない CPU 側のディスクリプタ (レンダーターゲットの RTV / SRV)
 *   - GPU が使い終わるまで待ってから捨てる物の列
 *
 *  1 フレームの流れ (呼び出し側) :
 *    CubismRenderer_D3D12::SetConstantSettings(frameCount, device);   // 最初に 1 回
 *    info->BeginFrame();                    // フレームの始め (frameCount フレーム前の GPU の仕事が終わっていること)
 *      renderer->StartFrame(commandList, target); model->Draw...; renderer->EndFrame();   // モデルごと
 *    info->EndFrame();                      // フレームの終わり
 */

#pragma once

#include "CubismNativeInclude_D3D12.hpp"
#include "CubismShader_D3D12.hpp"
#include "CubismOffscreenManager_D3D12.hpp"

#include <vector>

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

class CubismDeviceInfo_D3D12
{
public:
    // サンプラー (CubismRenderState_D3D11::Sampler と同じ意味)
    enum Sampler
    {
        Sampler_Drawable,   ///< アートメッシュ用 (線形)
        Sampler_Other,      ///< アートメッシュ以外 (点)
        Sampler_Anisotropy, ///< 異方性
    };

    /**
     * @brief   デバイスに紐づいた物を返す (無ければ作る)
     */
    static CubismDeviceInfo_D3D12* GetDeviceInfo(ID3D12Device* device);

    /**
     * @brief   デバイスに紐づいた物を捨てる (GPU の仕事が全部終わってから呼ぶこと)
     */
    static void ReleaseDeviceInfo(ID3D12Device* device);
    static void ReleaseAllDeviceInfo();

    /**
     * @brief   同時に GPU で動くフレームの数 (CubismRenderer_D3D12::SetConstantSettings が設定する)
     */
    static void SetFrameCount(csmUint32 frameCount);
    static csmUint32 GetFrameCount();

    CubismDeviceInfo_D3D12();
    ~CubismDeviceInfo_D3D12();

    /**
     * @brief   フレームの始め。frameCount フレーム前の物を使い回す / 捨てる
     *          (呼び出し側は、frameCount フレーム前の GPU の仕事が終わっていることを保証する)
     */
    void BeginFrame();

    /**
     * @brief   フレームの終わり。使わなくなったオフスクリーンを片付ける
     */
    void EndFrame();

    ID3D12Device* GetDevice() const { return _device; }
    CubismShader_D3D12* GetShader() { return &_shader; }
    CubismOffscreenManager_D3D12* GetOffscreenManager() { return &_offscreenManager; }

    /**
     * @brief   今のフレームの書き込み用メモリを取る (フレームが終わるまで有効)
     * @param[out] outGpu       GPU のアドレス
     * @param[out] outResource  元のバッファ (CopyBufferRegion で写す元にする時。要らなければ NULL)
     * @param[out] outOffset    元のバッファの中の位置 (同上)
     * @return  CPU のアドレス (失敗したら NULL)
     */
    void* AllocateUpload(csmSizeInt size, csmSizeInt alignment, D3D12_GPU_VIRTUAL_ADDRESS* outGpu,
                         ID3D12Resource** outResource = NULL, csmSizeInt* outOffset = NULL);

    /**
     * @brief   今のフレームのディスクリプタヒープ (SRV とサンプラー) をコマンドリストに付ける
     */
    void BindDescriptorHeaps(ID3D12GraphicsCommandList* commandList);

    /**
     * @brief   SRV を今のフレームのシェーダーから見えるヒープへ写し、テーブルの先頭を返す
     *          (ptr が 0 のハンドルは空の SRV にする。ヒープが足りなければ大きくし、コマンドリストに付け直す)
     */
    D3D12_GPU_DESCRIPTOR_HANDLE CopySrvTable(ID3D12GraphicsCommandList* commandList, const D3D12_CPU_DESCRIPTOR_HANDLE* views, csmUint32 count);

    /**
     * @brief   サンプラーのテーブル (s0 = 指定の物 / s1, s2 = 点)
     */
    D3D12_GPU_DESCRIPTOR_HANDLE GetSamplerTable(Sampler sampler, csmFloat32 anisotropy);

    /**
     * @brief   シェーダーから見えない CPU 側のディスクリプタを 1 個取る / 返す (RTV か CBV_SRV_UAV)
     */
    D3D12_CPU_DESCRIPTOR_HANDLE AllocateCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE type);
    void FreeCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE type, D3D12_CPU_DESCRIPTOR_HANDLE handle);

    /**
     * @brief   GPU が使い終わるまで (frameCount フレーム) 待ってから捨てる
     */
    void DeferRelease(IUnknown* object);

    /**
     * @brief   今の描画先 (D3D12 には OMGetRenderTargets が無いので、ここで覚えておく)
     */
    void SetCurrentRenderTarget(D3D12_CPU_DESCRIPTOR_HANDLE rtv, DXGI_FORMAT format);
    D3D12_CPU_DESCRIPTOR_HANDLE GetCurrentRenderTargetView() const { return _currentRtv; }
    DXGI_FORMAT GetCurrentRenderTargetFormat() const { return _currentFormat; }

    /**
     * @brief   今のフレームの番号 (BeginFrame で 1 増える)
     */
    csmUint64 GetFrameSerial() const { return _frameSerial; }

    /**
     * @brief   今のフレームで使った書き込み用メモリ / ディスクリプタの量 (確かめる用)
     */
    csmSizeInt GetUploadBytesThisFrame() const;
    csmUint32 GetSrvDescriptorsThisFrame() const;

    /**
     * @brief   今のフレームのリソースバリア / 描画先の写しの数 (測る用。BeginFrame で 0 に戻る)
     */
    void CountBarriers(csmUint32 count) { _barriersThisFrame += count; }
    void CountCopy() { ++_copiesThisFrame; }
    csmUint32 GetBarriersThisFrame() const { return _barriersThisFrame; }
    csmUint32 GetCopiesThisFrame() const { return _copiesThisFrame; }

private:
    // 書き込み用メモリの塊 (アップロードヒープ。ずっと Map したまま)
    struct UploadChunk
    {
        Microsoft::WRL::ComPtr<ID3D12Resource> Resource;
        csmUint8* Cpu;
        D3D12_GPU_VIRTUAL_ADDRESS Gpu;
        csmSizeInt Size;
        csmSizeInt Offset;
    };

    // 1 フレーム分の使い捨ての物
    struct FrameSlot
    {
        std::vector<UploadChunk> UploadChunks;
        csmUint32 CurrentChunk;
        Microsoft::WRL::ComPtr<ID3D12DescriptorHeap> SrvHeap;   ///< シェーダーから見える SRV のヒープ
        csmUint32 SrvCapacity;
        csmUint32 SrvUsed;
    };

    // CPU 側のディスクリプタの置き場 (大きさ固定のヒープを足していく)
    struct CpuDescriptorPool
    {
        std::vector<Microsoft::WRL::ComPtr<ID3D12DescriptorHeap>> Heaps;
        std::vector<D3D12_CPU_DESCRIPTOR_HANDLE> FreeList;
        csmUint32 Increment;
    };

    // 捨てるのを待っている物
    struct PendingRelease
    {
        csmUint64 Serial;
        Microsoft::WRL::ComPtr<IUnknown> Object;
    };

    csmBool Initialize(ID3D12Device* device);
    FrameSlot& GetCurrentSlot();
    csmBool GrowSrvHeap(FrameSlot& slot, csmUint32 required);
    CpuDescriptorPool& GetPool(D3D12_DESCRIPTOR_HEAP_TYPE type);

    ID3D12Device*                                   _device;
    CubismShader_D3D12                              _shader;
    CubismOffscreenManager_D3D12                    _offscreenManager;

    std::vector<FrameSlot>                          _frameSlots;
    csmUint64                                       _frameSerial;
    csmUint32                                       _barriersThisFrame = 0;
    csmUint32                                       _copiesThisFrame = 0;
    csmUint32                                       _srvIncrement;

    Microsoft::WRL::ComPtr<ID3D12DescriptorHeap>    _samplerHeap;
    csmUint32                                       _samplerIncrement;

    CpuDescriptorPool                               _rtvPool;
    CpuDescriptorPool                               _srvPool;
    D3D12_CPU_DESCRIPTOR_HANDLE                     _nullSrv;

    std::vector<PendingRelease>                     _pendingReleases;

    D3D12_CPU_DESCRIPTOR_HANDLE                     _currentRtv;
    DXGI_FORMAT                                     _currentFormat;
};

}}}}

//------------ LIVE2D NAMESPACE ------------
