/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismRenderer_D3D11 を元に作った
 *
 *  D3D11 版との違い :
 *   - ID3D11DeviceContext の代わりに ID3D12GraphicsCommandList に記録する (実行は呼び出し側)
 *   - 頂点 / 定数バッファは描画のたびにフレームごとの書き込み用メモリから取る (D3D11 版は Drawable ごとの動的バッファを Map していた)
 *   - インデックスはモデルごとに 1 本の GPU のバッファにまとめ、最初の描画の時にコピーする
 *   - ブレンド / カリング / 描画先の形式は PSO で切り替える (CubismShader_D3D12 が覚えておく)
 *   - テクスチャは SRV のハンドル (シェーダーから見えないヒープ) で渡す。描画のたびにフレームのヒープへ写す
 *   - マスクのバッファはフレーム数分は作らない (GPU は同じキューで順番に実行するので 1 組で足りる)
 *
 *  使い方 (CubismDeviceInfo_D3D12.hpp の流れも見ること) :
 *    CubismRenderer_D3D12::SetConstantSettings(frameCount, device);
 *    model->CreateRenderer(width, height);  renderer->BindTexture(i, srv);
 *    毎フレーム : info->BeginFrame(); renderer->StartFrame(commandList, target); renderer->DrawModel(); renderer->EndFrame(); info->EndFrame();
 */

#pragma once

#include "CubismNativeInclude_D3D12.hpp"

#include "Rendering/CubismRenderer.hpp"
#include "Rendering/CubismClippingManager.hpp"
#include "CubismFramework.hpp"
#include "CubismType_D3D12.hpp"
#include "Type/csmVector.hpp"
#include "Type/csmRectF.hpp"
#include "Math/CubismVector2.hpp"
#include "Type/csmMap.hpp"
#include "Rendering/D3D12/CubismRenderTarget_D3D12.hpp"
#include "Rendering/D3D12/CubismShader_D3D12.hpp"
#include "Rendering/D3D12/CubismDeviceInfo_D3D12.hpp"
#include "Rendering/D3D12/CubismOffscreenRenderTarget_D3D12.hpp"

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

//  前方宣言
class CubismRenderer_D3D12;
class CubismClippingContext_D3D12;

DirectX::XMMATRIX ConvertToD3DX_D3D12(CubismMatrix44& mtx);

/**
 * @brief   クリッピングマスクの処理を実行するクラス
 */
class CubismClippingManager_D3D12 : public CubismClippingManager<CubismClippingContext_D3D12, CubismRenderTarget_D3D12>
{
public:
    /**
     * @brief   クリッピングコンテキストを作成する。モデル描画時に実行する。
     */
    void SetupClippingContext(ID3D12GraphicsCommandList* commandList, CubismModel& model, CubismRenderer_D3D12* renderer, CubismRenderer::DrawableObjectType drawableObjectType);
};

/**
 * @brief   クリッピングマスクのコンテキスト
 */
class CubismClippingContext_D3D12 : public CubismClippingContext
{
    friend class CubismClippingManager_D3D12;
    friend class CubismRenderer_D3D12;

public:
    CubismClippingContext_D3D12(CubismClippingManager<CubismClippingContext_D3D12, CubismRenderTarget_D3D12>* manager, CubismModel& model, const csmInt32* clippingDrawableIndices, csmInt32 clipCount);

    virtual ~CubismClippingContext_D3D12();

    CubismClippingManager<CubismClippingContext_D3D12, CubismRenderTarget_D3D12>* GetClippingManager();

    CubismClippingManager<CubismClippingContext_D3D12, CubismRenderTarget_D3D12>* _owner;        ///< このマスクを管理しているマネージャのインスタンス
};

/**
 * @brief   DirectX 12 用の描画命令を実装したレンダラ
 */
class CubismRenderer_D3D12 : public CubismRenderer
{
    friend class CubismRenderer;
    friend class CubismClippingManager_D3D12;

public:
    /**
     * @brief   レンダラを作る前に呼ぶ。同時に GPU で動くフレームの数と、使うデバイス
     */
    static void SetConstantSettings(csmUint32 frameCount, ID3D12Device* device);

    /**
     * @brief   使うデバイスが変わった時に呼ぶ (SetConstantSettings の後)
     */
    csmBool OnDeviceChanged();

    /**
     * @brief   このモデルを描く前に呼ぶ。描画の命令を commandList に記録し、target に描く
     *          (CubismDeviceInfo_D3D12::BeginFrame をこのフレームで呼んでおくこと)
     */
    void StartFrame(ID3D12GraphicsCommandList* commandList, const CubismRenderTargetDesc_D3D12& target);

    /**
     * @brief   このモデルを描いた後に呼ぶ。コマンドリストのディスクリプタヒープ / ルートシグネチャ / PSO は
     *          この描画の物になったままなので、呼び出し側は自分の物を付け直すこと
     */
    void EndFrame();

    virtual void Initialize(Framework::CubismModel* model) override;
    virtual void Initialize(Framework::CubismModel* model, csmInt32 maskBufferCount) override;

    void SetupParentOffscreens(const CubismModel* model, csmInt32 offscreenCount);

    /**
     * @brief   テクスチャを結び付ける
     * @param[in]   modelTextureAssign  モデルのテクスチャの番号
     * @param[in]   textureView         SRV (シェーダーから見えないヒープのハンドル。モデルを描く間は有効にしておくこと。
     *                                  テクスチャはピクセルシェーダーから読める状態にしておくこと)
     */
    void BindTexture(csmUint32 modelTextureAssign, D3D12_CPU_DESCRIPTOR_HANDLE textureView);

    const csmMap<csmInt32, D3D12_CPU_DESCRIPTOR_HANDLE>& GetBindedTextures() const;

    void SetDrawableClippingMaskBufferSize(csmFloat32 width, csmFloat32 height);
    csmInt32 GetDrawableRenderTextureCount() const;
    CubismVector2 GetDrawableClippingMaskBufferSize() const;

    void SetOffscreenClippingMaskBufferSize(csmFloat32 width, csmFloat32 height);
    csmInt32 GetOffscreenRenderTextureCount() const;
    CubismVector2 GetOffscreenClippingMaskBufferSize() const;

    CubismRenderTarget_D3D12* GetDrawableMaskBuffer(csmInt32 index);
    CubismRenderTarget_D3D12* GetOffscreenMaskBuffer(csmInt32 index);
    CubismOffscreenRenderTarget_D3D12* GetCurrentOffscreen() const;

    /**
     * @brief   今の描画先 (モデル全体のオフスクリーン) を写した物の SRV を返す (5.3 のブレンドモード用)
     */
    D3D12_CPU_DESCRIPTOR_HANDLE CopyModelRenderTarget();
    D3D12_CPU_DESCRIPTOR_HANDLE CopyRenderTarget(CubismRenderTarget_D3D12& srcBuffer);

    /**
     * @brief   最後の DrawModel で記録した描画の数 (確かめる用)
     */
    csmUint32 GetLastDrawCallCount() const { return _drawCallCount; }

protected:
    CubismRenderer_D3D12(csmUint32 width, csmUint32 height);
    virtual ~CubismRenderer_D3D12() override;

    virtual void DoDrawModel() override;

    void DrawObjectLoop();
    void RenderObject(csmInt32 objectIndex, csmInt32 objectType);
    void DrawDrawable(csmInt32 drawableIndex);
    void FlushOffscreenChainForDrawable(csmInt32 drawableIndex);
    void AddOffscreen(csmInt32 offscreenIndex);
    void DrawOffscreen(CubismOffscreenRenderTarget_D3D12* offscreen);

    void DrawMeshDX12(const CubismModel& model, const csmInt32 index);
    void DrawOffscreenDX12(const CubismModel& model, CubismOffscreenRenderTarget_D3D12* offscreen);

private:
    void ExecuteDrawForMask(const CubismModel& model, const csmInt32 index);
    void ExecuteDrawForDrawable(const CubismModel& model, const csmInt32 index);
    void ExecuteDrawForOffscreen(const CubismModel& model, CubismOffscreenRenderTarget_D3D12* offscreen);
    void ExecuteDrawForRenderTarget();
    void DrawDrawableIndexed(const CubismModel& model, const csmInt32 index);
    void DrawQuad(const csmFloat32* vertices);

    // Prevention of copy Constructor
    CubismRenderer_D3D12(const CubismRenderer_D3D12&);
    CubismRenderer_D3D12& operator=(const CubismRenderer_D3D12&);

    void CreateIndexBuffer();
    void UploadIndexBuffer();
    void PreDraw();
    void PostDraw();

    virtual void SaveProfile() override;
    virtual void RestoreProfile() override;
    virtual void BeforeDrawModelRenderTarget() override;
    virtual void AfterDrawModelRenderTarget() override;

    void SetClippingContextBufferForMask(CubismClippingContext_D3D12* clip);
    CubismClippingContext_D3D12* GetClippingContextBufferForMask() const;
    void SetClippingContextBufferForDrawable(CubismClippingContext_D3D12* clip);
    CubismClippingContext_D3D12* GetClippingContextBufferForDrawable() const;
    void SetClippingContextBufferForOffscreen(CubismClippingContext_D3D12* clip);
    CubismClippingContext_D3D12* GetClippingContextBufferForOffscreen() const;

    D3D12_CPU_DESCRIPTOR_HANDLE GetTextureViewWithIndex(const CubismModel& model, const csmInt32 index);

    CubismShader_D3D12::Blend GetBlendState(csmBlendMode blendMode, csmBool& isBlendMode) const;
    csmUint32 GetShaderForDrawable(const CubismModel& model, const csmInt32 index, csmBlendMode blendMode) const;
    csmUint32 GetShaderForOffscreen(const CubismModel& model, const csmInt32 index, csmBlendMode blendMode) const;

    void SetPipeline(csmUint32 shaderName, CubismShader_D3D12::Blend blend);
    void SetTextureViewForDrawable(const CubismModel& model, const csmInt32 index, csmBool isBlendMode = false);
    void SetTextureViewForOffscreen(const CubismModel& model, const CubismOffscreenRenderTarget_D3D12* offscreen);
    void SetTextures(D3D12_CPU_DESCRIPTOR_HANDLE texture, D3D12_CPU_DESCRIPTOR_HANDLE mask, D3D12_CPU_DESCRIPTOR_HANDLE blend);
    void SetSamplerAccordingToAnisotropy(const csmBool useDrawable);
    void SetViewport(csmFloat32 width, csmFloat32 height);

    void SetColorConstantBuffer(CubismConstantBufferD3D12& cb, CubismTextureColor& baseColor, CubismTextureColor& multiplyColor, CubismTextureColor& screenColor);
    void SetColorChannel(CubismConstantBufferD3D12& cb, CubismClippingContext_D3D12* contextBuffer);
    void SetProjectionMatrix(CubismConstantBufferD3D12& cb, CubismMatrix44 matrix);
    void UpdateConstantBuffer(const CubismConstantBufferD3D12& cb);

    const csmBool IsGeneratingMask() const;

    ID3D12Device*                           _device;
    CubismDeviceInfo_D3D12*                 _deviceInfo;
    ID3D12GraphicsCommandList*              _commandList;      ///< StartFrame 〜 EndFrame の間だけ有効
    CubismRenderTargetDesc_D3D12            _target;           ///< 最終の描画先

    Microsoft::WRL::ComPtr<ID3D12Resource>  _indexBuffer;      ///< 全 Drawable のインデックス (GPU のメモリ)
    csmBool                                 _indexUploaded;    ///< インデックスを GPU へ写したか
    csmVector<csmUint32>                    _indexOffsets;     ///< Drawable ごとのインデックスの先頭 (個)
    csmUint32                               _indexTotal;

    csmInt32                                _drawableNum;
    csmUint32                               _drawCallCount;

    csmMap<csmInt32, D3D12_CPU_DESCRIPTOR_HANDLE> _textures;    ///< モデルが参照するテクスチャとレンダラでバインドしているテクスチャとのマップ

    csmVector<csmInt32>                     _sortedObjectsIndexList;   ///< 描画オブジェクトのインデックスを描画順に並べたリスト
    csmVector<csmInt32>                     _sortedObjectsTypeList;    ///< 描画オブジェクトの種別を描画順に並べたリスト

    CubismClippingManager_D3D12*            _drawableClippingManager;  ///< クリッピングマスク管理オブジェクト
    CubismClippingManager_D3D12*            _offscreenClippingManager;
    CubismClippingContext_D3D12*            _clippingContextBufferForMask;     ///< マスクテクスチャに描画するためのクリッピングコンテキスト
    CubismClippingContext_D3D12*            _clippingContextBufferForDrawable; ///< 画面上描画するためのクリッピングコンテキスト
    CubismClippingContext_D3D12*            _clippingContextBufferForOffscreen;

    csmVector<CubismRenderTarget_D3D12>     _drawableMasks;    ///< マスク描画用のフレームバッファ
    csmVector<CubismRenderTarget_D3D12>     _offscreenMasks;   ///< オフスクリーンのマスク描画用のフレームバッファ
    csmVector<CubismRenderTarget_D3D12>     _modelRenderTargets;  ///< モデル全体の描画先 (0) とブレンドモード用の写し (1)

    csmVector<CubismOffscreenRenderTarget_D3D12> _offscreenList;   ///< モデルのオフスクリーン
    CubismOffscreenRenderTarget_D3D12*      _currentOffscreen;

    // 今の状態 (同じなら付け直さない)
    ID3D12PipelineState*                    _currentPipeline;
    csmUint64                               _currentSamplerTable;
    csmBool                                 _currentCullCcw;
};

}}}}
//------------ LIVE2D NAMESPACE ------------
