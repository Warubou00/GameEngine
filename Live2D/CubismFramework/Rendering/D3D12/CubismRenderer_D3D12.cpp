/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismRenderer_D3D11.cpp を元に作った
 *  処理の流れ (マスク / オフスクリーン / ブレンドモード / 描画の順) は D3D11 版と同じにしてある。
 *  D3D11 版と同じ絵になることを、比べるテスト (Live2D/Tests) で確かめる
 */

#include "CubismRenderer_D3D12.hpp"

#include <cfloat> // FLT_MAX,MIN
#include <cstring>

#include "Math/CubismMatrix44.hpp"
#include "Type/csmVector.hpp"
#include "Type/csmVectorSort.hpp"
#include "Model/CubismModel.hpp"

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

namespace
{
    csmUint32 s_bufferSetNum = 0;           ///< 同時に GPU で動くフレームの数。モデルロード前に設定されている必要あり。
    ID3D12Device* s_device = NULL;          ///< 使用デバイス。モデルロード前に設定されている必要あり。

    // 全画面の四角 (三角形 2 枚。D3D11 版はインデックス 0,1,2 / 1,3,2 で描いていた物を、頂点に並べた)
    const csmFloat32 ModelRenderTargetVertices[] = {
        //  x,     y,     u,     v
        -1.0f,  1.0f,  0.0f,  0.0f,
         1.0f,  1.0f,  1.0f,  0.0f,
        -1.0f, -1.0f,  0.0f,  1.0f,
         1.0f,  1.0f,  1.0f,  0.0f,
         1.0f, -1.0f,  1.0f,  1.0f,
        -1.0f, -1.0f,  0.0f,  1.0f,
    };

    const csmFloat32 ModelRenderTargetReverseVertices[] = {
        //  x,     y,     u,     v
        -1.0f,  1.0f,  0.0f,  1.0f,
         1.0f,  1.0f,  1.0f,  1.0f,
        -1.0f, -1.0f,  0.0f,  0.0f,
         1.0f,  1.0f,  1.0f,  1.0f,
         1.0f, -1.0f,  1.0f,  0.0f,
        -1.0f, -1.0f,  0.0f,  0.0f,
    };

    const csmUint32 QuadVertexCount = 6;
    const csmUint32 ConstantBufferAlignment = D3D12_CONSTANT_BUFFER_DATA_PLACEMENT_ALIGNMENT;   // 256

    csmInt32 GetShaderNames(const csmBlendMode blendMode)
    {
    #define CSM_GET_SHADER_NAME(COLOR, ALPHA) ShaderNames_ ## COLOR ## ALPHA

    #define CSM_SWITCH_ALPHA_BLEND(COLOR) {\
        switch (blendMode.GetAlphaBlendType()) \
        { \
        case Core::csmAlphaBlendType_Over: \
        default: \
            shaderNames = CSM_GET_SHADER_NAME(COLOR, Over); \
            break; \
        case Core::csmAlphaBlendType_Atop: \
            shaderNames = CSM_GET_SHADER_NAME(COLOR, Atop); \
            break; \
        case Core::csmAlphaBlendType_Out: \
            shaderNames = CSM_GET_SHADER_NAME(COLOR, Out); \
            break; \
        case Core::csmAlphaBlendType_ConjointOver: \
            shaderNames = CSM_GET_SHADER_NAME(COLOR, ConjointOver); \
            break; \
        case Core::csmAlphaBlendType_DisjointOver: \
            shaderNames = CSM_GET_SHADER_NAME(COLOR, DisjointOver); \
            break; \
        } \
    }

        csmInt32 shaderNames;

        switch (blendMode.GetColorBlendType())
        {
        case Core::csmColorBlendType_Normal:
        default:
        {
            // Normal Over　のときは5.2以前の描画方法を利用する
            switch (blendMode.GetAlphaBlendType())
            {
            case Core::csmAlphaBlendType_Over:
            default:
                shaderNames = ShaderNames_Normal;
                break;
            case Core::csmAlphaBlendType_Atop:
                shaderNames = CSM_GET_SHADER_NAME(Normal, Atop);
                break;
            case Core::csmAlphaBlendType_Out:
                shaderNames = CSM_GET_SHADER_NAME(Normal, Out);
                break;
            case Core::csmAlphaBlendType_ConjointOver:
                shaderNames = CSM_GET_SHADER_NAME(Normal, ConjointOver);
                break;
            case Core::csmAlphaBlendType_DisjointOver:
                shaderNames = CSM_GET_SHADER_NAME(Normal, DisjointOver);
                break;
            }
        }
        break;
        case Core::csmColorBlendType_AddCompatible:
            // AddCompatible は5.2以前の描画方法を利用する
            shaderNames = ShaderNames_Add;
            break;
        case Core::csmColorBlendType_MultiplyCompatible:
            // MultCompatible は5.2以前の描画方法を利用する
            shaderNames = ShaderNames_Mult;
            break;
        case Core::csmColorBlendType_Add:
            CSM_SWITCH_ALPHA_BLEND(Add);
            break;
        case Core::csmColorBlendType_AddGlow:
            CSM_SWITCH_ALPHA_BLEND(AddGlow);
            break;
        case Core::csmColorBlendType_Darken:
            CSM_SWITCH_ALPHA_BLEND(Darken);
            break;
        case Core::csmColorBlendType_Multiply:
            CSM_SWITCH_ALPHA_BLEND(Multiply);
            break;
        case Core::csmColorBlendType_ColorBurn:
            CSM_SWITCH_ALPHA_BLEND(ColorBurn);
            break;
        case Core::csmColorBlendType_LinearBurn:
            CSM_SWITCH_ALPHA_BLEND(LinearBurn);
            break;
        case Core::csmColorBlendType_Lighten:
            CSM_SWITCH_ALPHA_BLEND(Lighten);
            break;
        case Core::csmColorBlendType_Screen:
            CSM_SWITCH_ALPHA_BLEND(Screen);
            break;
        case Core::csmColorBlendType_ColorDodge:
            CSM_SWITCH_ALPHA_BLEND(ColorDodge);
            break;
        case Core::csmColorBlendType_Overlay:
            CSM_SWITCH_ALPHA_BLEND(Overlay);
            break;
        case Core::csmColorBlendType_SoftLight:
            CSM_SWITCH_ALPHA_BLEND(SoftLight);
            break;
        case Core::csmColorBlendType_HardLight:
            CSM_SWITCH_ALPHA_BLEND(HardLight);
            break;
        case Core::csmColorBlendType_LinearLight:
            CSM_SWITCH_ALPHA_BLEND(LinearLight);
            break;
        case Core::csmColorBlendType_Hue:
            CSM_SWITCH_ALPHA_BLEND(Hue);
            break;
        case Core::csmColorBlendType_Color:
            CSM_SWITCH_ALPHA_BLEND(Color);
            break;
        }

        return shaderNames;

    #undef CSM_SWITCH_ALPHA_BLEND
    #undef CSM_GET_SHADER_NAME
    }
}

DirectX::XMMATRIX ConvertToD3DX_D3D12(CubismMatrix44& mtx)
{
    DirectX::XMMATRIX retMtx;
    retMtx.r[0].m128_f32[0] = mtx.GetArray()[ 0];
    retMtx.r[0].m128_f32[1] = mtx.GetArray()[ 4];
    retMtx.r[0].m128_f32[2] = mtx.GetArray()[ 8];
    retMtx.r[0].m128_f32[3] = mtx.GetArray()[12];

    retMtx.r[1].m128_f32[0] = mtx.GetArray()[ 1];
    retMtx.r[1].m128_f32[1] = mtx.GetArray()[ 5];
    retMtx.r[1].m128_f32[2] = mtx.GetArray()[ 9];
    retMtx.r[1].m128_f32[3] = mtx.GetArray()[13];

    retMtx.r[2].m128_f32[0] = mtx.GetArray()[ 2];
    retMtx.r[2].m128_f32[1] = mtx.GetArray()[ 6];
    retMtx.r[2].m128_f32[2] = mtx.GetArray()[10];
    retMtx.r[2].m128_f32[3] = mtx.GetArray()[14];

    retMtx.r[3].m128_f32[0] = mtx.GetArray()[ 3];
    retMtx.r[3].m128_f32[1] = mtx.GetArray()[ 7];
    retMtx.r[3].m128_f32[2] = mtx.GetArray()[11];
    retMtx.r[3].m128_f32[3] = mtx.GetArray()[15];

    return retMtx;
}

/*********************************************************************************************************************
*                                      CubismClippingManager_D3D12
********************************************************************************************************************/
void CubismClippingManager_D3D12::SetupClippingContext(ID3D12GraphicsCommandList* commandList, CubismModel& model, CubismRenderer_D3D12* renderer, CubismRenderer::DrawableObjectType drawableObjectType)
{
    // 全てのクリッピングを用意する
    // 同じクリップ（複数の場合はまとめて１つのクリップ）を使う場合は１度だけ設定する
    csmInt32 usingClipCount = 0;
    for (csmUint32 clipIndex = 0; clipIndex < _clippingContextListForMask.GetSize(); ++clipIndex)
    {
        // １つのクリッピングマスクに関して
        CubismClippingContext_D3D12* cc = _clippingContextListForMask[clipIndex];

        // このクリップを利用する描画オブジェクト群全体を囲む矩形を計算
        CalcClippedTotalBounds(model, cc, drawableObjectType);

        if (cc->_isUsing)
        {
            ++usingClipCount; //使用中としてカウント
        }
    }

    if (usingClipCount <= 0)
    {
        return;
    }

    // マスク作成処理
    // 生成したRenderTargetと同じサイズでビューポートを設定
    renderer->SetViewport(_clippingMaskBufferSize.X, _clippingMaskBufferSize.Y);

    // 後の計算のためにインデックスの最初をセット
    switch (drawableObjectType)
    {
    case CubismRenderer::DrawableObjectType_Drawable:
    default:
        _currentMaskBuffer = renderer->GetDrawableMaskBuffer(0);
        break;
    case CubismRenderer::DrawableObjectType_Offscreen:
        _currentMaskBuffer = renderer->GetOffscreenMaskBuffer(0);
        break;
    }

    // ----- マスク描画処理 -----
    // マスク用RenderTextureをactiveにセット
    _currentMaskBuffer->BeginDraw(commandList);

    // 各マスクのレイアウトを決定していく
    SetupLayoutBounds(usingClipCount);

    // サイズがレンダーテクスチャの枚数と合わない場合は合わせる
    if (_clearedMaskBufferFlags.GetSize() != _renderTextureCount)
    {
        _clearedMaskBufferFlags.Clear();

        for (csmInt32 i = 0; i < _renderTextureCount; ++i)
        {
            _clearedMaskBufferFlags.PushBack(false);
        }
    }
    else
    {
        // マスクのクリアフラグを毎フレーム開始時に初期化
        for (csmInt32 i = 0; i < _renderTextureCount; ++i)
        {
            _clearedMaskBufferFlags[i] = false;
        }
    }

    // 実際にマスクを生成する
    // 全てのマスクをどの様にレイアウトして描くかを決定し、ClipContext , ClippedDrawContext に記憶する
    for (csmUint32 clipIndex = 0; clipIndex < _clippingContextListForMask.GetSize(); ++clipIndex)
    {
        // --- 実際に１つのマスクを描く ---
        CubismClippingContext_D3D12* clipContext = _clippingContextListForMask[clipIndex];
        csmRectF* allClippedDrawRect = clipContext->_allClippedDrawRect; //このマスクを使う、全ての描画オブジェクトの論理座標上の囲み矩形
        csmRectF* layoutBoundsOnTex01 = clipContext->_layoutBounds; //この中にマスクを収める
        const csmFloat32 MARGIN = 0.05f;
        const csmBool isRightHanded = true;

        // clipContextに設定したレンダーターゲットをインデックスで取得
        CubismRenderTarget_D3D12* maskBuffer = NULL;
        switch (drawableObjectType)
        {
        case CubismRenderer::DrawableObjectType_Drawable:
        default:
            maskBuffer = renderer->GetDrawableMaskBuffer(clipContext->_bufferIndex);
            break;
        case CubismRenderer::DrawableObjectType_Offscreen:
            maskBuffer = renderer->GetOffscreenMaskBuffer(clipContext->_bufferIndex);
            break;
        }

        // 現在のレンダーテクスチャがclipContextのものと異なる場合
        if (_currentMaskBuffer != maskBuffer)
        {
            _currentMaskBuffer->EndDraw(commandList);
            _currentMaskBuffer = maskBuffer;

            // マスク用RenderTextureをactiveにセット
            _currentMaskBuffer->BeginDraw(commandList);
        }

        // モデル座標上の矩形を、適宜マージンを付けて使う
        _tmpBoundsOnModel.SetRect(allClippedDrawRect);
        _tmpBoundsOnModel.Expand(allClippedDrawRect->Width * MARGIN, allClippedDrawRect->Height * MARGIN);
        //########## 本来は割り当てられた領域の全体を使わず必要最低限のサイズがよい
        // シェーダ用の計算式を求める。回転を考慮しない場合は以下のとおり
        // movePeriod' = movePeriod * scaleX + offX [[ movePeriod' = (movePeriod - tmpBoundsOnModel.movePeriod)*scale + layoutBoundsOnTex01.movePeriod ]]
        csmFloat32 scaleX = layoutBoundsOnTex01->Width / _tmpBoundsOnModel.Width;
        csmFloat32 scaleY = layoutBoundsOnTex01->Height / _tmpBoundsOnModel.Height;

        // マスク生成時に使う行列を求める
        CreateMatrixForMask(isRightHanded, layoutBoundsOnTex01, scaleX, scaleY);

        clipContext->_matrixForMask.SetMatrix(_tmpMatrixForMask.GetArray());
        clipContext->_matrixForDraw.SetMatrix(_tmpMatrixForDraw.GetArray());

        if (drawableObjectType == CubismRenderer::DrawableObjectType_Offscreen)
        {
            // clipContext * mvp^-1
            CubismMatrix44 invertMvp = renderer->GetMvpMatrix().GetInvert();
            clipContext->_matrixForDraw.MultiplyByMatrix(&invertMvp);
        }

        const csmInt32 clipDrawCount = clipContext->_clippingIdCount;
        for (csmInt32 i = 0; i < clipDrawCount; ++i)
        {
            const csmInt32 clipDrawIndex = clipContext->_clippingIdList[i];

            // 頂点情報が更新されておらず、信頼性がない場合は描画をパスする
            if (!model.GetDrawableDynamicFlagVertexPositionsDidChange(clipDrawIndex))
            {
                continue;
            }

            renderer->IsCulling(model.GetDrawableCulling(clipDrawIndex) != 0);

            // マスクがクリアされていないなら処理する
            if (!_clearedMaskBufferFlags[clipContext->_bufferIndex])
            {
                // マスクをクリアする
                // (仮仕様) 1が無効（描かれない）領域、0が有効（描かれる）領域。（シェーダーCd*Csで0に近い値をかけてマスクを作る。1をかけると何も起こらない）
                maskBuffer->Clear(commandList, 1.0f, 1.0f, 1.0f, 1.0f);
                _clearedMaskBufferFlags[clipContext->_bufferIndex] = true;
            }

            // 今回専用の変換を適用して描く
            // チャンネルも切り替える必要がある(A,R,G,B)
            renderer->SetClippingContextBufferForMask(clipContext);
            renderer->DrawMeshDX12(model, clipDrawIndex);
        }
    }

    // --- 後処理 ---
    _currentMaskBuffer->EndDraw(commandList);
    renderer->SetClippingContextBufferForMask(NULL);
}

/*********************************************************************************************************************
*                                      CubismClippingContext_D3D12
********************************************************************************************************************/
CubismClippingContext_D3D12::CubismClippingContext_D3D12(CubismClippingManager<CubismClippingContext_D3D12, CubismRenderTarget_D3D12>* manager, CubismModel& model, const csmInt32* clippingDrawableIndices, csmInt32 clipCount)
    : CubismClippingContext(clippingDrawableIndices, clipCount)
{
    _isUsing = false;

    _owner = manager;
}

CubismClippingContext_D3D12::~CubismClippingContext_D3D12()
{
}

CubismClippingManager<CubismClippingContext_D3D12, CubismRenderTarget_D3D12>* CubismClippingContext_D3D12::GetClippingManager()
{
    return _owner;
}

/*********************************************************************************************************************
 *                                      CubismRenderer_D3D12
 ********************************************************************************************************************/
CubismRenderer* CubismRenderer::Create(csmUint32 width, csmUint32 height)
{
    return CSM_NEW CubismRenderer_D3D12(width, height);
}

void CubismRenderer::StaticRelease()
{
}

void CubismRenderer_D3D12::SetConstantSettings(csmUint32 bufferSetNum, ID3D12Device* device)
{
    if (bufferSetNum == 0 || device == NULL)
    {
        return;
    }

    s_bufferSetNum = bufferSetNum;
    s_device = device;
    CubismDeviceInfo_D3D12::SetFrameCount(bufferSetNum);
}

CubismRenderer_D3D12::CubismRenderer_D3D12(csmUint32 width, csmUint32 height)
    : CubismRenderer(width, height)
    , _device(NULL)
    , _deviceInfo(NULL)
    , _commandList(NULL)
    , _target()
    , _indexUploaded(false)
    , _indexTotal(0)
    , _drawableNum(0)
    , _drawCallCount(0)
    , _drawableClippingManager(NULL)
    , _offscreenClippingManager(NULL)
    , _clippingContextBufferForMask(NULL)
    , _clippingContextBufferForDrawable(NULL)
    , _clippingContextBufferForOffscreen(NULL)
    , _currentOffscreen(NULL)
    , _currentPipeline(NULL)
    , _currentSamplerTable(0)
    , _currentCullCcw(false)
{
    // テクスチャ対応マップの容量を確保しておく.
    _textures.PrepareCapacity(32, true);
}

CubismRenderer_D3D12::~CubismRenderer_D3D12()
{
    // レンダーターゲット / インデックスは GPU が使い終わってから捨てる (CubismDeviceInfo_D3D12 が待つ)
    for (csmUint32 i = 0; i < _modelRenderTargets.GetSize(); ++i)
    {
        _modelRenderTargets[i].DestroyRenderTarget();
    }
    _modelRenderTargets.Clear();

    for (csmUint32 i = 0; i < _drawableMasks.GetSize(); ++i)
    {
        _drawableMasks[i].DestroyRenderTarget();
    }
    _drawableMasks.Clear();

    for (csmUint32 i = 0; i < _offscreenMasks.GetSize(); ++i)
    {
        _offscreenMasks[i].DestroyRenderTarget();
    }
    _offscreenMasks.Clear();

    if (_indexBuffer && _deviceInfo != NULL)
    {
        _deviceInfo->DeferRelease(_indexBuffer.Get());
    }
    _indexBuffer.Reset();

    CSM_DELETE_SELF(CubismClippingManager_D3D12, _drawableClippingManager);
    CSM_DELETE_SELF(CubismClippingManager_D3D12, _offscreenClippingManager);
}

csmBool CubismRenderer_D3D12::OnDeviceChanged()
{
    // 0は許されず ここに来るまでに設定しなければならない
    if (s_bufferSetNum == 0)
    {
        CubismLogError("ContextNum has not been set.");
        CSM_ASSERT(0);
        return false;
    }
    if (s_device == NULL)
    {
        CubismLogError("Device has not been set.");
        CSM_ASSERT(0);
        return false;
    }

    const csmBool isInitialized = _device != NULL && _device != s_device;

    _device = s_device;
    _deviceInfo = CubismDeviceInfo_D3D12::GetDeviceInfo(s_device);
    if (isInitialized)
    {
        // 既に設定されている場合は設定を更新する
        Initialize(GetModel(), GetDrawableRenderTextureCount());
    }

    return true;
}

void CubismRenderer_D3D12::StartFrame(ID3D12GraphicsCommandList* commandList, const CubismRenderTargetDesc_D3D12& target)
{
    // フレームで使用するコマンドリストと描画先
    _commandList = commandList;
    _target = target;

    // 最終の描画先を今の描画先にする
    _deviceInfo->SetCurrentRenderTarget(target.Rtv, target.Format);

    // このレンダラが使うヒープ / ルートシグネチャ (呼び出し側の物は EndFrame の後で付け直してもらう)
    _deviceInfo->BindDescriptorHeaps(_commandList);
    _commandList->SetGraphicsRootSignature(_deviceInfo->GetShader()->GetRootSignature());
    _commandList->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    _commandList->OMSetRenderTargets(1, &target.Rtv, FALSE, NULL);

    _currentPipeline = NULL;
    _currentSamplerTable = 0;
    _currentCullCcw = false;
}

void CubismRenderer_D3D12::EndFrame()
{
    _commandList = NULL;
}

void CubismRenderer_D3D12::Initialize(CubismModel* model)
{
    Initialize(model, 1);
}

void CubismRenderer_D3D12::Initialize(CubismModel* model, csmInt32 maskBufferCount)
{
    // デバイスが設定されていない場合は設定する
    if (_device == NULL)
    {
        if (!OnDeviceChanged())
        {
            return;
        }
    }

    // 1未満は1に補正する
    if (maskBufferCount < 1)
    {
        maskBufferCount = 1;
        CubismLogWarning("The number of render textures must be an integer greater than or equal to 1. Set the number of render textures to 1.");
    }

    for (csmUint32 i = 0; i < _modelRenderTargets.GetSize(); ++i)
    {
        _modelRenderTargets[i].DestroyRenderTarget();
    }
    _modelRenderTargets.Clear();
    if (model->IsBlendModeEnabled())
    {
        // オフスクリーンの作成 (描画先と、ブレンドモードで読む写しの 2 枚)
        for (csmInt32 i = 0; i < 2; ++i)
        {
            CubismRenderTarget_D3D12 offscreenRenderTarget;
            offscreenRenderTarget.CreateRenderTarget(_device, _modelRenderTargetWidth, _modelRenderTargetHeight);
            _modelRenderTargets.PushBack(offscreenRenderTarget);
        }
    }

    if (model->IsUsingMasking())
    {
        CSM_DELETE_SELF(CubismClippingManager_D3D12, _drawableClippingManager);
        _drawableClippingManager = CSM_NEW CubismClippingManager_D3D12();  //クリッピングマスク・バッファ前処理方式を初期化
        _drawableClippingManager->Initialize(
            *model,
            maskBufferCount,
            DrawableObjectType_Drawable
        );

        const csmInt32 bufferWidth = static_cast<csmInt32>(_drawableClippingManager->GetClippingMaskBufferSize().X);
        const csmInt32 bufferHeight = static_cast<csmInt32>(_drawableClippingManager->GetClippingMaskBufferSize().Y);

        // D3D11 版はフレームの数 x 枚数を作るが、D3D12 では GPU が順番に実行するので 1 組で足りる
        for (csmUint32 i = 0; i < _drawableMasks.GetSize(); ++i)
        {
            _drawableMasks[i].DestroyRenderTarget();
        }
        _drawableMasks.Clear();
        for (csmInt32 j = 0; j < maskBufferCount; ++j)
        {
            CubismRenderTarget_D3D12 renderTarget;
            renderTarget.CreateRenderTarget(_device, bufferWidth, bufferHeight, true);
            _drawableMasks.PushBack(renderTarget);
        }
    }

    if (model->IsUsingMaskingForOffscreen())
    {
        CSM_DELETE_SELF(CubismClippingManager_D3D12, _offscreenClippingManager);
        _offscreenClippingManager = CSM_NEW CubismClippingManager_D3D12();  //クリッピングマスク・バッファ前処理方式を初期化
        _offscreenClippingManager->Initialize(
            *model,
            maskBufferCount,
            DrawableObjectType_Offscreen
        );

        const csmInt32 bufferWidth = static_cast<csmInt32>(_offscreenClippingManager->GetClippingMaskBufferSize().X);
        const csmInt32 bufferHeight = static_cast<csmInt32>(_offscreenClippingManager->GetClippingMaskBufferSize().Y);

        for (csmUint32 i = 0; i < _offscreenMasks.GetSize(); ++i)
        {
            _offscreenMasks[i].DestroyRenderTarget();
        }
        _offscreenMasks.Clear();
        for (csmInt32 j = 0; j < maskBufferCount; ++j)
        {
            CubismRenderTarget_D3D12 renderTarget;
            renderTarget.CreateRenderTarget(_device, bufferWidth, bufferHeight, true);
            _offscreenMasks.PushBack(renderTarget);
        }
    }

    const csmInt32 drawableCount = model->GetDrawableCount();
    const csmInt32 offscreenCount = model->GetOffscreenCount();

    _sortedObjectsIndexList.Resize(drawableCount + offscreenCount, 0);
    _sortedObjectsTypeList.Resize(drawableCount + offscreenCount, DrawableObjectType_Drawable);

    // オフスクリーンの数が0の場合は何もしない
    if (offscreenCount > 0)
    {
        _offscreenList = csmVector<CubismOffscreenRenderTarget_D3D12>(offscreenCount);
        for (csmInt32 offscreenIndex = 0; offscreenIndex < offscreenCount; ++offscreenIndex)
        {
            CubismOffscreenRenderTarget_D3D12 renderTarget;
            renderTarget.SetOffscreenIndex(offscreenIndex);
            _offscreenList.PushBack(renderTarget);
        }

        // 全てのオフスクリーンを登録し終わってから行う
        SetupParentOffscreens(model, offscreenCount);
    }

    CubismRenderer::Initialize(model, maskBufferCount);  //親クラスの処理を呼ぶ

    // モデルパーツごとに確保
    _drawableNum = model->GetDrawableCount();

    // インデックスのバッファ (GPU へは最初の描画の時に写す)
    CreateIndexBuffer();
}

void CubismRenderer_D3D12::SetupParentOffscreens(const CubismModel* model, csmInt32 offscreenCount)
{
    CubismOffscreenRenderTarget_D3D12* parentOffscreen;
    for (csmInt32 offscreenIndex = 0; offscreenIndex < offscreenCount; ++offscreenIndex)
    {
        parentOffscreen = NULL;
        const csmInt32 ownerIndex = model->GetOffscreenOwnerIndices()[offscreenIndex];
        csmInt32 parentIndex = model->GetPartParentPartIndex(ownerIndex);

        // 親のオフスクリーンを探す
        while (parentIndex != CubismModel::CubismNoIndex_Parent)
        {
            for (csmInt32 i = 0; i < offscreenCount; ++i)
            {
                if (model->GetOffscreenOwnerIndices()[_offscreenList[i].GetOffscreenIndex()] != parentIndex)
                {
                    continue;  //オフスクリーンのインデックスが親と一致しなければスキップ
                }

                parentOffscreen = &_offscreenList[i];
                break;
            }

            if (parentOffscreen != NULL)
            {
                break;  // 親のオフスクリーンが見つかった場合はループを抜ける
            }

            parentIndex = model->GetPartParentPartIndex(parentIndex);
        }

        // 親のオフスクリーンを設定
        _offscreenList[offscreenIndex].SetParentPartOffscreen(parentOffscreen);
    }
}

void CubismRenderer_D3D12::CreateIndexBuffer()
{
    if (_indexBuffer && _deviceInfo != NULL)
    {
        _deviceInfo->DeferRelease(_indexBuffer.Get());
    }
    _indexBuffer.Reset();
    _indexUploaded = false;

    // Drawable ごとのインデックスを 1 本に並べる (D3D11 版は Drawable ごとのバッファ)
    _indexOffsets.Clear();
    _indexTotal = 0;
    for (csmInt32 drawAssign = 0; drawAssign < _drawableNum; ++drawAssign)
    {
        _indexOffsets.PushBack(_indexTotal);
        _indexTotal += static_cast<csmUint32>(GetModel()->GetDrawableVertexIndexCount(drawAssign));
    }
    if (_indexTotal == 0)
    {
        _indexUploaded = true;
        return;
    }

    D3D12_HEAP_PROPERTIES heap = {};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc = {};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    desc.Width = (static_cast<UINT64>(_indexTotal) * sizeof(csmUint16) + 3) & ~3ull;
    desc.Height = 1;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.Format = DXGI_FORMAT_UNKNOWN;
    desc.SampleDesc.Count = 1;
    desc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    if (FAILED(_device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, D3D12_RESOURCE_STATE_COMMON, NULL, IID_PPV_ARGS(&_indexBuffer))))
    {
        CubismLogError("Indexbuffer create failed : %d", _indexTotal);
        _indexBuffer.Reset();
        return;
    }
    _indexBuffer->SetName(L"CubismIndexBuffer_D3D12");
}

void CubismRenderer_D3D12::UploadIndexBuffer()
{
    if (_indexUploaded || !_indexBuffer)
    {
        return;
    }

    // フレームの書き込み用メモリに並べて、GPU のバッファへ写す
    const csmSizeInt bytes = static_cast<csmSizeInt>(((static_cast<UINT64>(_indexTotal) * sizeof(csmUint16)) + 3) & ~3ull);
    D3D12_GPU_VIRTUAL_ADDRESS gpu = 0;
    ID3D12Resource* uploadResource = NULL;
    csmSizeInt uploadOffset = 0;
    csmUint8* cpu = static_cast<csmUint8*>(_deviceInfo->AllocateUpload(bytes, 4, &gpu, &uploadResource, &uploadOffset));
    if (cpu == NULL)
    {
        return;
    }
    for (csmInt32 drawAssign = 0; drawAssign < _drawableNum; ++drawAssign)
    {
        const csmInt32 icount = GetModel()->GetDrawableVertexIndexCount(drawAssign);
        if (icount > 0)
        {
            memcpy(cpu + _indexOffsets[drawAssign] * sizeof(csmUint16), GetModel()->GetDrawableVertexIndices(drawAssign), icount * sizeof(csmUint16));
        }
    }

    // バッファは COMMON で作られ、写す時に COPY_DEST へ自動で上がる
    _commandList->CopyBufferRegion(_indexBuffer.Get(), 0, uploadResource, uploadOffset, bytes);

    D3D12_RESOURCE_BARRIER barrier = {};
    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
    barrier.Transition.pResource = _indexBuffer.Get();
    barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
    barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_COPY_DEST;
    barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_INDEX_BUFFER;
    _commandList->ResourceBarrier(1, &barrier);

    _indexUploaded = true;
}

void CubismRenderer_D3D12::PreDraw()
{
    SetViewport(static_cast<csmFloat32>(_modelRenderTargetWidth), static_cast<csmFloat32>(_modelRenderTargetHeight));
}

void CubismRenderer_D3D12::PostDraw()
{
}

void CubismRenderer_D3D12::SetViewport(csmFloat32 width, csmFloat32 height)
{
    D3D12_VIEWPORT viewport = { 0.0f, 0.0f, width, height, 0.0f, 1.0f };
    D3D12_RECT scissor = { 0, 0, static_cast<LONG>(width), static_cast<LONG>(height) };
    _commandList->RSSetViewports(1, &viewport);
    _commandList->RSSetScissorRects(1, &scissor);
}

void CubismRenderer_D3D12::DoDrawModel()
{
    // NULLは許されず
    CSM_ASSERT(_device != NULL);
    CSM_ASSERT(_commandList != NULL);
    if (_commandList == NULL)
    {
        return;
    }

    _drawCallCount = 0;

    // インデックスを GPU へ (最初の 1 回)
    UploadIndexBuffer();

    BeforeDrawModelRenderTarget();

    PreDraw();

    //------------ クリッピングマスク・バッファ前処理方式の場合 ------------
    if (_drawableClippingManager != NULL)
    {
        // サイズが違う場合はここで作成しなおし
        for (csmInt32 i = 0; i < _drawableClippingManager->GetRenderTextureCount(); ++i)
        {
            if (_drawableMasks[i].GetBufferWidth() != static_cast<csmUint32>(_drawableClippingManager->GetClippingMaskBufferSize().X) ||
                _drawableMasks[i].GetBufferHeight() != static_cast<csmUint32>(_drawableClippingManager->GetClippingMaskBufferSize().Y))
            {
                _drawableMasks[i].CreateRenderTarget(_device,
                    static_cast<csmUint32>(_drawableClippingManager->GetClippingMaskBufferSize().X), static_cast<csmUint32>(_drawableClippingManager->GetClippingMaskBufferSize().Y), true);
            }
        }

        if (IsUsingHighPrecisionMask())
        {
            _drawableClippingManager->SetupMatrixForHighPrecision(*GetModel(), true, DrawableObjectType_Drawable);
        }
        else
        {
            _drawableClippingManager->SetupClippingContext(_commandList, *GetModel(), this, DrawableObjectType_Drawable);

            // ビューポートを元に戻す
            PreDraw();
        }
    }

    if (_offscreenClippingManager != NULL)
    {
        // サイズが違う場合はここで作成しなおし
        for (csmInt32 i = 0; i < _offscreenClippingManager->GetRenderTextureCount(); ++i)
        {
            if (_offscreenMasks[i].GetBufferWidth() != static_cast<csmUint32>(_offscreenClippingManager->GetClippingMaskBufferSize().X) ||
                _offscreenMasks[i].GetBufferHeight() != static_cast<csmUint32>(_offscreenClippingManager->GetClippingMaskBufferSize().Y))
            {
                _offscreenMasks[i].CreateRenderTarget(_device,
                    static_cast<csmUint32>(_offscreenClippingManager->GetClippingMaskBufferSize().X), static_cast<csmUint32>(_offscreenClippingManager->GetClippingMaskBufferSize().Y), true);
            }
        }

        if (IsUsingHighPrecisionMask())
        {
            _offscreenClippingManager->SetupMatrixForHighPrecision(*GetModel(), true, DrawableObjectType_Offscreen, GetMvpMatrix());
        }
        else
        {
            _offscreenClippingManager->SetupClippingContext(_commandList, *GetModel(), this, DrawableObjectType_Offscreen);

            // ビューポートを元に戻す
            PreDraw();
        }
    }

    // モデルの描画順に従って描画する
    DrawObjectLoop();

    PostDraw();

    AfterDrawModelRenderTarget();
}

void CubismRenderer_D3D12::DrawObjectLoop()
{
    const csmInt32 drawableCount = GetModel()->GetDrawableCount();
    const csmInt32 offscreenCount = GetModel()->GetOffscreenCount();
    const csmInt32 totalCount = drawableCount + offscreenCount;
    const csmInt32* renderOrder = GetModel()->GetRenderOrders();

    _currentOffscreen = NULL;

    // インデックスを描画順でソート
    for (csmInt32 i = 0; i < totalCount; ++i)
    {
        const csmInt32 order = renderOrder[i];

        if (i < drawableCount)
        {
            _sortedObjectsIndexList[order] = i;
            _sortedObjectsTypeList[order] = DrawableObjectType_Drawable;
        }
        else if (i < totalCount)
        {
            _sortedObjectsIndexList[order] = i - drawableCount;
            _sortedObjectsTypeList[order] = DrawableObjectType_Offscreen;
        }
    }

    // 描画
    for (csmInt32 i = 0; i < totalCount; ++i)
    {
        const csmInt32 objectIndex = _sortedObjectsIndexList[i];
        const csmInt32 objectType = _sortedObjectsTypeList[i];

        RenderObject(objectIndex, objectType);
    }

    // 残ったオフスクリーンを描画する
    while (_currentOffscreen != NULL)
    {
        _currentOffscreen->GetRenderTarget()->EndDraw(_commandList);
        DrawOffscreen(_currentOffscreen);
        _currentOffscreen = _currentOffscreen->GetParentPartOffscreen();
    }
}

void CubismRenderer_D3D12::RenderObject(const csmInt32 objectIndex, const csmInt32 objectType)
{
    switch (objectType)
    {
    case DrawableObjectType_Drawable:
        // Drawable
        DrawDrawable(objectIndex);
        break;
    case DrawableObjectType_Offscreen:
        // Offscreen
        AddOffscreen(objectIndex);
        break;
    default:
        // 不明なタイプはエラーログを出す
        CubismLogError("Unknown drawable type: %d", objectType);
        break;
    }
}

void CubismRenderer_D3D12::DrawDrawable(csmInt32 drawableIndex)
{
    // Drawableが表示状態でなければ処理をパスする
    if (!GetModel()->GetDrawableDynamicFlagIsVisible(drawableIndex))
    {
        return;
    }

    FlushOffscreenChainForDrawable(drawableIndex);

    // クリッピングマスクをセットする
    CubismClippingContext_D3D12* clipContext = (_drawableClippingManager != NULL)
        ? (*_drawableClippingManager->GetClippingContextListForDraw())[drawableIndex]
        : NULL;

    if (clipContext != NULL && IsUsingHighPrecisionMask()) // マスクを書く必要がある
    {
        if (clipContext->_isUsing) // 書くことになっていた
        {
            SetViewport(_drawableClippingManager->GetClippingMaskBufferSize().X, _drawableClippingManager->GetClippingMaskBufferSize().Y);

            // 正しいレンダーターゲットを持つオフスクリーンサーフェイスバッファを呼ぶ
            CubismRenderTarget_D3D12* currentHighPrecisionMaskColorBuffer = &_drawableMasks[clipContext->_bufferIndex];

            currentHighPrecisionMaskColorBuffer->BeginDraw(_commandList);
            currentHighPrecisionMaskColorBuffer->Clear(_commandList, 1.0f, 1.0f, 1.0f, 1.0f);

            const csmInt32 clipDrawCount = clipContext->_clippingIdCount;
            for (csmInt32 ctx = 0; ctx < clipDrawCount; ++ctx)
            {
                const csmInt32 clipDrawIndex = clipContext->_clippingIdList[ctx];

                // 頂点情報が更新されておらず、信頼性がない場合は描画をパスする
                if (!GetModel()->GetDrawableDynamicFlagVertexPositionsDidChange(clipDrawIndex))
                {
                    continue;
                }

                IsCulling(GetModel()->GetDrawableCulling(clipDrawIndex) != 0);

                // 今回専用の変換を適用して描く
                // チャンネルも切り替える必要がある(A,R,G,B)
                SetClippingContextBufferForMask(clipContext);
                DrawMeshDX12(*GetModel(), clipDrawIndex);
            }

            {
                // --- 後処理 ---
                currentHighPrecisionMaskColorBuffer->EndDraw(_commandList);
                SetClippingContextBufferForMask(NULL);

                // ビューポートを元に戻す
                PreDraw();
            }
        }
    }

    // クリッピングマスクをセットする
    SetClippingContextBufferForDrawable(clipContext);

    IsCulling(GetModel()->GetDrawableCulling(drawableIndex) != 0);

    DrawMeshDX12(*GetModel(), drawableIndex);
}

void CubismRenderer_D3D12::FlushOffscreenChainForDrawable(csmInt32 drawableIndex)
{
    // オフスクリーンごとにDrawableが含まれているか見ていき、含まれていなければオフスクリーンを描画する
    while (_currentOffscreen != NULL)
    {
        const csmInt32 ownerIndex = GetModel()->GetOffscreenOwnerIndices()[_currentOffscreen->GetOffscreenIndex()];
        csmInt32 parentIndex = GetModel()->GetDrawableParentPartIndex(drawableIndex);
        csmBool canDrawOffscreen = true;

        // オフスクリーンの子以降にDrawableが属していないか繰り返し見ていく
        while (parentIndex != CubismModel::CubismNoIndex_Parent)
        {
            if (ownerIndex != parentIndex)
            {
                parentIndex = GetModel()->GetPartParentPartIndex(parentIndex);
            }
            else
            {
                canDrawOffscreen = false;
                break;
            }
        }

        // オフスクリーンの子以降にDrawableが属していなければオフスクリーンを描画する
        if (canDrawOffscreen)
        {
            _currentOffscreen->GetRenderTarget()->EndDraw(_commandList);
            DrawOffscreen(_currentOffscreen);
            _currentOffscreen = _currentOffscreen->GetParentPartOffscreen();
        }
        else
        {
            break;
        }
    }
}

void CubismRenderer_D3D12::AddOffscreen(csmInt32 offscreenIndex)
{
    CubismOffscreenRenderTarget_D3D12* offscreen = &_offscreenList[offscreenIndex];

    // 切り替えたいオフスクリーンが現在の子じゃないなら描画する
    while (_currentOffscreen != NULL)
    {
        if (_currentOffscreen != offscreen && _currentOffscreen != offscreen->GetParentPartOffscreen())
        {
            _currentOffscreen->GetRenderTarget()->EndDraw(_commandList);
            DrawOffscreen(_currentOffscreen);
            _currentOffscreen = _currentOffscreen->GetParentPartOffscreen();
        }
        else
        {
            break;
        }
    }

    offscreen->SetOffscreenRenderTarget(_device, _deviceInfo->GetOffscreenManager(), _modelRenderTargetWidth, _modelRenderTargetHeight);

    // 別バッファに描画を開始
    offscreen->GetRenderTarget()->BeginDraw(_commandList);
    SetViewport(static_cast<csmFloat32>(_modelRenderTargetWidth), static_cast<csmFloat32>(_modelRenderTargetHeight));
    offscreen->GetRenderTarget()->Clear(_commandList, 0.0f, 0.0f, 0.0f, 0.0f);

    // 現在のオフスクリーンレンダリングターゲットを設定
    _currentOffscreen = offscreen;
}

void CubismRenderer_D3D12::DrawOffscreen(CubismOffscreenRenderTarget_D3D12* offscreen)
{
    csmInt32 offscreenIndex = offscreen->GetOffscreenIndex();
    // クリッピングマスクをセットする
    CubismClippingContext_D3D12* clipContext = (_offscreenClippingManager != NULL)
        ? (*_offscreenClippingManager->GetClippingContextListForOffscreen())[offscreenIndex]
        : NULL;

    if (clipContext != NULL && IsUsingHighPrecisionMask()) // マスクを書く必要がある
    {
        if (clipContext->_isUsing) // 書くことになっていた
        {
            SetViewport(_offscreenClippingManager->GetClippingMaskBufferSize().X, _offscreenClippingManager->GetClippingMaskBufferSize().Y);

            // 正しいレンダーターゲットを持つオフスクリーンサーフェイスバッファを呼ぶ
            CubismRenderTarget_D3D12* currentHighPrecisionMaskColorBuffer = &_offscreenMasks[clipContext->_bufferIndex];

            currentHighPrecisionMaskColorBuffer->BeginDraw(_commandList);
            currentHighPrecisionMaskColorBuffer->Clear(_commandList, 1.0f, 1.0f, 1.0f, 1.0f);

            const csmInt32 clipDrawCount = clipContext->_clippingIdCount;
            for (csmInt32 ctx = 0; ctx < clipDrawCount; ++ctx)
            {
                const csmInt32 clipDrawIndex = clipContext->_clippingIdList[ctx];

                // 頂点情報が更新されておらず、信頼性がない場合は描画をパスする
                if (!GetModel()->GetDrawableDynamicFlagVertexPositionsDidChange(clipDrawIndex))
                {
                    continue;
                }

                IsCulling(GetModel()->GetDrawableCulling(clipDrawIndex) != 0);

                // 今回専用の変換を適用して描く
                // チャンネルも切り替える必要がある(A,R,G,B)
                SetClippingContextBufferForMask(clipContext);
                DrawMeshDX12(*GetModel(), clipDrawIndex);
            }

            {
                // --- 後処理 ---
                currentHighPrecisionMaskColorBuffer->EndDraw(_commandList);
                SetClippingContextBufferForMask(NULL);

                // ビューポートを元に戻す
                PreDraw();
            }
        }
    }

    // クリッピングマスクをセットする
    SetClippingContextBufferForOffscreen(clipContext);

    IsCulling(GetModel()->GetOffscreenCulling(offscreenIndex) != 0);
    DrawOffscreenDX12(*GetModel(), offscreen);
}

void CubismRenderer_D3D12::ExecuteDrawForMask(const CubismModel& model, const csmInt32 index)
{
    // テクスチャ + サンプラーセット
    SetTextureViewForDrawable(model, index);
    SetSamplerAccordingToAnisotropy(true);

    // シェーダー + マスク用ブレンドステート
    SetPipeline(ShaderNames_SetupMask, CubismShader_D3D12::Blend_Mask);

    // 定数バッファ
    {
        CubismConstantBufferD3D12 cb;
        memset(&cb, 0, sizeof(cb));

        // 使用するカラーチャンネルを設定
        CubismClippingContext_D3D12* contextBuffer = GetClippingContextBufferForMask();
        SetColorChannel(cb, contextBuffer);

        // 色
        csmRectF* rect = GetClippingContextBufferForMask()->_layoutBounds;
        CubismTextureColor baseColor = { rect->X * 2.0f - 1.0f, rect->Y * 2.0f - 1.0f, rect->GetRight() * 2.0f - 1.0f, rect->GetBottom() * 2.0f - 1.0f };
        XMStoreFloat4(&cb.baseColor, DirectX::XMVectorSet(baseColor.R, baseColor.G, baseColor.B, baseColor.A));

        // プロジェクションMtx
        SetProjectionMatrix(cb, GetClippingContextBufferForMask()->_matrixForMask);

        // Update
        UpdateConstantBuffer(cb);
    }

    // 描画
    DrawDrawableIndexed(model, index);
}

void CubismRenderer_D3D12::ExecuteDrawForDrawable(const CubismModel& model, const csmInt32 index)
{
    // ブレンドステート
    csmBool isBlendMode;
    const csmBlendMode blendMode = model.GetDrawableBlendModeType(index);
    const CubismShader_D3D12::Blend blend = GetBlendState(blendMode, isBlendMode);

    // テクスチャ+サンプラーセット
    SetTextureViewForDrawable(model, index, isBlendMode);
    SetSamplerAccordingToAnisotropy(true);

    // シェーダーセット
    SetPipeline(GetShaderForDrawable(model, index, blendMode), blend);

    // 定数バッファ
    {
        CubismConstantBufferD3D12 cb;
        memset(&cb, 0, sizeof(cb));

        const csmBool masked = GetClippingContextBufferForDrawable() != NULL;
        if (masked)
        {
            // View座標をClippingContextの座標に変換するための行列を設定
            DirectX::XMMATRIX clip = ConvertToD3DX_D3D12(GetClippingContextBufferForDrawable()->_matrixForDraw);
            XMStoreFloat4x4(&cb.clipMatrix, clip);

            // 使用するカラーチャンネルを設定
            CubismClippingContext_D3D12* contextBuffer = GetClippingContextBufferForDrawable();
            SetColorChannel(cb, contextBuffer);
        }

        // 色
        CubismRenderer::CubismTextureColor baseColor;
        if (model.IsBlendModeEnabled())
        {
            // ブレンドモードではモデルカラーは最後に処理するため不透明度のみ対応させる
            csmFloat32 drawableOpacity = model.GetDrawableOpacity(index);
            baseColor.A = drawableOpacity;
            if (IsPremultipliedAlpha())
            {
                baseColor.R = drawableOpacity;
                baseColor.G = drawableOpacity;
                baseColor.B = drawableOpacity;
            }
        }
        else
        {
            // ブレンドモード使用しない場合はDrawable単位でモデルカラーを処理する
            baseColor = GetModelColorWithOpacity(model.GetDrawableOpacity(index));
        }
        const CubismModelMultiplyAndScreenColor& overrideMultiplyAndScreenColor = model.GetOverrideMultiplyAndScreenColor();
        CubismTextureColor multiplyColor = overrideMultiplyAndScreenColor.GetDrawableMultiplyColor(index);
        CubismTextureColor screenColor = overrideMultiplyAndScreenColor.GetDrawableScreenColor(index);
        SetColorConstantBuffer(cb, baseColor, multiplyColor, screenColor);

        // プロジェクションMtx
        SetProjectionMatrix(cb, GetMvpMatrix());

        // Update
        UpdateConstantBuffer(cb);
    }

    // 描画
    DrawDrawableIndexed(model, index);
}

void CubismRenderer_D3D12::ExecuteDrawForOffscreen(const CubismModel& model, CubismOffscreenRenderTarget_D3D12* offscreen)
{
    csmInt32 offscreenIndex = offscreen->GetOffscreenIndex();

    // ブレンドステート
    csmBool isBlendMode;
    const csmBlendMode blendMode = model.GetOffscreenBlendModeType(offscreenIndex);
    const CubismShader_D3D12::Blend blend = GetBlendState(blendMode, isBlendMode);

    // テクスチャ + サンプラーセット
    SetTextureViewForOffscreen(model, offscreen);
    SetSamplerAccordingToAnisotropy(false);

    // シェーダーセット
    SetPipeline(GetShaderForOffscreen(model, offscreenIndex, blendMode), blend);

    // 定数バッファ
    {
        CubismConstantBufferD3D12 cb;
        memset(&cb, 0, sizeof(cb));

        const csmBool masked = GetClippingContextBufferForOffscreen() != NULL;
        if (masked)
        {
            // View座標をClippingContextの座標に変換するための行列を設定
            DirectX::XMMATRIX clip = ConvertToD3DX_D3D12(GetClippingContextBufferForOffscreen()->_matrixForDraw);
            XMStoreFloat4x4(&cb.clipMatrix, clip);

            // 使用するカラーチャンネルを設定
            CubismClippingContext_D3D12* contextBuffer = GetClippingContextBufferForOffscreen();
            SetColorChannel(cb, contextBuffer);
        }

        // 色
        csmFloat32 offscreenOpacity = model.GetOffscreenOpacity(offscreenIndex);
        // PMAなのと不透明度だけを変更したいためすべてOpacityで初期化
        CubismTextureColor baseColor(offscreenOpacity, offscreenOpacity, offscreenOpacity, offscreenOpacity);
        const CubismModelMultiplyAndScreenColor& overrideMultiplyAndScreenColor = model.GetOverrideMultiplyAndScreenColor();
        CubismTextureColor multiplyColor = overrideMultiplyAndScreenColor.GetOffscreenMultiplyColor(offscreenIndex);
        CubismTextureColor screenColor = overrideMultiplyAndScreenColor.GetOffscreenScreenColor(offscreenIndex);
        SetColorConstantBuffer(cb, baseColor, multiplyColor, screenColor);

        // プロジェクション行列
        CubismMatrix44 mvpMatrix;
        mvpMatrix.LoadIdentity();
        SetProjectionMatrix(cb, mvpMatrix);

        // Update
        UpdateConstantBuffer(cb);
    }

    // 描画
    DrawQuad(ModelRenderTargetReverseVertices);
}

void CubismRenderer_D3D12::DrawDrawableIndexed(const CubismModel& model, const csmInt32 index)
{
    if (_currentPipeline == NULL)
    {
        return;   // シェーダーが作れなかった
    }

    // 頂点 (D3D11 版の CopyToBuffer。毎回フレームの書き込み用メモリに置く)
    const csmInt32 vertexCount = model.GetDrawableVertexCount(index);
    const csmFloat32* vertexArray = model.GetDrawableVertices(index);
    const csmFloat32* uvArray = reinterpret_cast<const csmFloat32*>(model.GetDrawableVertexUvs(index));
    const csmSizeInt bytes = static_cast<csmSizeInt>(sizeof(CubismVertexD3D12) * vertexCount);

    D3D12_GPU_VIRTUAL_ADDRESS gpu = 0;
    CubismVertexD3D12* vertices = static_cast<CubismVertexD3D12*>(_deviceInfo->AllocateUpload(bytes, 16, &gpu));
    if (vertices == NULL)
    {
        return;
    }
    for (csmInt32 ct = 0; ct < vertexCount; ++ct)
    {
        vertices[ct].x = vertexArray[ct * 2 + 0];
        vertices[ct].y = vertexArray[ct * 2 + 1];
        vertices[ct].u = uvArray[ct * 2 + 0];
        vertices[ct].v = uvArray[ct * 2 + 1];
    }

    D3D12_VERTEX_BUFFER_VIEW vbv = {};
    vbv.BufferLocation = gpu;
    vbv.SizeInBytes = bytes;
    vbv.StrideInBytes = sizeof(CubismVertexD3D12);
    _commandList->IASetVertexBuffers(0, 1, &vbv);

    D3D12_INDEX_BUFFER_VIEW ibv = {};
    ibv.BufferLocation = _indexBuffer->GetGPUVirtualAddress();
    ibv.SizeInBytes = static_cast<UINT>(_indexBuffer->GetDesc().Width);
    ibv.Format = DXGI_FORMAT_R16_UINT;
    _commandList->IASetIndexBuffer(&ibv);

    const csmInt32 indexCount = model.GetDrawableVertexIndexCount(index);
    _commandList->DrawIndexedInstanced(indexCount, 1, _indexOffsets[index], 0, 0);
    ++_drawCallCount;
}

void CubismRenderer_D3D12::DrawQuad(const csmFloat32* quadVertices)
{
    if (_currentPipeline == NULL)
    {
        return;
    }

    const csmSizeInt bytes = sizeof(csmFloat32) * 4 * QuadVertexCount;
    D3D12_GPU_VIRTUAL_ADDRESS gpu = 0;
    void* cpu = _deviceInfo->AllocateUpload(bytes, 16, &gpu);
    if (cpu == NULL)
    {
        return;
    }
    memcpy(cpu, quadVertices, bytes);

    D3D12_VERTEX_BUFFER_VIEW vbv = {};
    vbv.BufferLocation = gpu;
    vbv.SizeInBytes = bytes;
    vbv.StrideInBytes = sizeof(csmFloat32) * 4;
    _commandList->IASetVertexBuffers(0, 1, &vbv);
    _commandList->DrawInstanced(QuadVertexCount, 1, 0, 0);
    ++_drawCallCount;
}

void CubismRenderer_D3D12::ExecuteDrawForRenderTarget()
{
    // テクスチャ+サンプラーセット
    _modelRenderTargets[0].TransitionToShaderResource(_commandList);
    D3D12_CPU_DESCRIPTOR_HANDLE none = {};
    SetTextures(_modelRenderTargets[0].GetTextureView(), none, none);
    SetSamplerAccordingToAnisotropy(false);

    // シェーダー + コピー用ブレンドステート
    SetPipeline(ShaderNames_Copy, CubismShader_D3D12::Blend_Copy);

    // 定数バッファ
    {
        CubismConstantBufferD3D12 cb;
        memset(&cb, 0, sizeof(cb));

        // プロジェクション行列
        CubismMatrix44 matrix;
        matrix.LoadIdentity();
        SetProjectionMatrix(cb, matrix);

        // ベースカラーを適用
        CubismTextureColor baseColor = GetModelColor();
        baseColor.R *= baseColor.A;
        baseColor.G *= baseColor.A;
        baseColor.B *= baseColor.A;
        XMStoreFloat4(&cb.baseColor, DirectX::XMVectorSet(baseColor.R, baseColor.G, baseColor.B, baseColor.A));

        // Update
        UpdateConstantBuffer(cb);
    }

    // 描画
    DrawQuad(ModelRenderTargetVertices);
}

void CubismRenderer_D3D12::DrawMeshDX12(const CubismModel& model, const csmInt32 index)
{
    // デバイス未設定
    if (_device == NULL)
    {
        return;
    }

    // 描画物無し
    if (model.GetDrawableVertexIndexCount(index) == 0)
    {
        return;
    }

    // 描画不要なら描画処理をスキップする
    if (model.GetDrawableOpacity(index) <= 0.0f && !IsGeneratingMask())
    {
        return;
    }

    // モデルが参照するテクスチャがバインドされていない場合は描画をスキップする
    if (GetTextureViewWithIndex(model, index).ptr == 0)
    {
        return;
    }

    // 裏面描画の有効・無効 (PSO で切り替える)
    _currentCullCcw = IsCulling();

    // シェーダーセット・描画
    if (IsGeneratingMask())
    {
        ExecuteDrawForMask(model, index);
    }
    else
    {
        ExecuteDrawForDrawable(model, index);
    }

    SetClippingContextBufferForDrawable(NULL);
    SetClippingContextBufferForMask(NULL);
}

void CubismRenderer_D3D12::DrawOffscreenDX12(const CubismModel& model, CubismOffscreenRenderTarget_D3D12* offscreen)
{
    // デバイス未設定
    if (_device == NULL)
    {
        return;
    }

    // 裏面描画の有効・無効
    _currentCullCcw = IsCulling();

    ExecuteDrawForOffscreen(model, offscreen);

    offscreen->StopUsingRenderTexture(_deviceInfo->GetOffscreenManager());
    SetClippingContextBufferForOffscreen(NULL);
    SetClippingContextBufferForMask(NULL);
}

void CubismRenderer_D3D12::SaveProfile()
{
    // D3D12 には描画の状態を取り出す方法が無い。呼び出し側が EndFrame の後に自分の状態を付け直す
}

void CubismRenderer_D3D12::RestoreProfile()
{
}

void CubismRenderer_D3D12::BeforeDrawModelRenderTarget()
{
    if (_modelRenderTargets.GetSize() == 0)
    {
        return;
    }

    // オフスクリーンのバッファのサイズが違う場合は作り直し
    for (csmUint32 i = 0; i < _modelRenderTargets.GetSize(); ++i)
    {
        if (_modelRenderTargets[i].GetBufferWidth() != _modelRenderTargetWidth || _modelRenderTargets[i].GetBufferHeight() != _modelRenderTargetHeight)
        {
            _modelRenderTargets[i].CreateRenderTarget(_device, _modelRenderTargetWidth, _modelRenderTargetHeight);
        }
    }

    // 別バッファに描画を開始
    _modelRenderTargets[0].BeginDraw(_commandList);
    _modelRenderTargets[0].Clear(_commandList, 0.0f, 0.0f, 0.0f, 0.0f);
}

void CubismRenderer_D3D12::AfterDrawModelRenderTarget()
{
    if (_modelRenderTargets.GetSize() == 0)
    {
        return;
    }

    // 元のバッファに描画する
    _modelRenderTargets[0].EndDraw(_commandList);

    ExecuteDrawForRenderTarget();
}

void CubismRenderer_D3D12::BindTexture(csmUint32 modelTextureAssign, D3D12_CPU_DESCRIPTOR_HANDLE textureView)
{
    _textures[modelTextureAssign] = textureView;
}

const csmMap<csmInt32, D3D12_CPU_DESCRIPTOR_HANDLE>& CubismRenderer_D3D12::GetBindedTextures() const
{
    return _textures;
}

void CubismRenderer_D3D12::SetDrawableClippingMaskBufferSize(csmFloat32 width, csmFloat32 height)
{
    if (_drawableClippingManager == NULL)
    {
        return;
    }

    // インスタンス破棄前にレンダーテクスチャの数を保存
    const csmInt32 renderTextureCount = _drawableClippingManager->GetRenderTextureCount();

    // RenderTargetのサイズを変更するためにインスタンスを破棄・再作成する
    CSM_DELETE_SELF(CubismClippingManager_D3D12, _drawableClippingManager);

    _drawableClippingManager = CSM_NEW CubismClippingManager_D3D12();

    _drawableClippingManager->SetClippingMaskBufferSize(width, height);

    _drawableClippingManager->Initialize(
        *GetModel(),
        renderTextureCount,
        DrawableObjectType_Drawable
    );
}

csmInt32 CubismRenderer_D3D12::GetDrawableRenderTextureCount() const
{
    return (_drawableClippingManager != NULL) ? _drawableClippingManager->GetRenderTextureCount() : 1;
}

CubismVector2 CubismRenderer_D3D12::GetDrawableClippingMaskBufferSize() const
{
    return _drawableClippingManager->GetClippingMaskBufferSize();
}

void CubismRenderer_D3D12::SetOffscreenClippingMaskBufferSize(csmFloat32 width, csmFloat32 height)
{
    if (_offscreenClippingManager == NULL)
    {
        return;
    }

    // インスタンス破棄前にレンダーテクスチャの数を保存
    const csmInt32 renderTextureCount = _offscreenClippingManager->GetRenderTextureCount();

    // RenderTargetのサイズを変更するためにインスタンスを破棄・再作成する
    CSM_DELETE_SELF(CubismClippingManager_D3D12, _offscreenClippingManager);

    _offscreenClippingManager = CSM_NEW CubismClippingManager_D3D12();

    _offscreenClippingManager->SetClippingMaskBufferSize(width, height);

    _offscreenClippingManager->Initialize(
        *GetModel(),
        renderTextureCount,
        DrawableObjectType_Offscreen
    );
}

csmInt32 CubismRenderer_D3D12::GetOffscreenRenderTextureCount() const
{
    return (_offscreenClippingManager != NULL) ? _offscreenClippingManager->GetRenderTextureCount() : 1;
}

CubismVector2 CubismRenderer_D3D12::GetOffscreenClippingMaskBufferSize() const
{
    return _offscreenClippingManager->GetClippingMaskBufferSize();
}

CubismRenderTarget_D3D12* CubismRenderer_D3D12::GetDrawableMaskBuffer(csmInt32 index)
{
    return &_drawableMasks[index];
}

CubismRenderTarget_D3D12* CubismRenderer_D3D12::GetOffscreenMaskBuffer(csmInt32 index)
{
    return &_offscreenMasks[index];
}

CubismOffscreenRenderTarget_D3D12* CubismRenderer_D3D12::GetCurrentOffscreen() const
{
    return _currentOffscreen;
}

D3D12_CPU_DESCRIPTOR_HANDLE CubismRenderer_D3D12::CopyModelRenderTarget()
{
    D3D12_CPU_DESCRIPTOR_HANDLE none = {};
    if (_modelRenderTargets.GetSize() < 2)
    {
        return none;
    }
    return CopyRenderTarget(_modelRenderTargets[0]);
}

D3D12_CPU_DESCRIPTOR_HANDLE CubismRenderer_D3D12::CopyRenderTarget(CubismRenderTarget_D3D12& srcBuffer)
{
    D3D12_CPU_DESCRIPTOR_HANDLE none = {};
    if (_modelRenderTargets.GetSize() < 2)
    {
        // ブレンドモードを使わないモデル (写す先が無い)
        return none;
    }
    CubismRenderTarget_D3D12::CopyBuffer(_commandList, srcBuffer, _modelRenderTargets[1]);
    _modelRenderTargets[1].TransitionToShaderResource(_commandList);
    return _modelRenderTargets[1].GetTextureView();
}

void CubismRenderer_D3D12::SetClippingContextBufferForDrawable(CubismClippingContext_D3D12* clip)
{
    _clippingContextBufferForDrawable = clip;
}

CubismClippingContext_D3D12* CubismRenderer_D3D12::GetClippingContextBufferForDrawable() const
{
    return _clippingContextBufferForDrawable;
}

void CubismRenderer_D3D12::SetClippingContextBufferForOffscreen(CubismClippingContext_D3D12* clip)
{
    _clippingContextBufferForOffscreen = clip;
}

CubismClippingContext_D3D12* CubismRenderer_D3D12::GetClippingContextBufferForOffscreen() const
{
    return _clippingContextBufferForOffscreen;
}

void CubismRenderer_D3D12::SetClippingContextBufferForMask(CubismClippingContext_D3D12* clip)
{
    _clippingContextBufferForMask = clip;
}

CubismClippingContext_D3D12* CubismRenderer_D3D12::GetClippingContextBufferForMask() const
{
    return _clippingContextBufferForMask;
}

D3D12_CPU_DESCRIPTOR_HANDLE CubismRenderer_D3D12::GetTextureViewWithIndex(const CubismModel& model, const csmInt32 index)
{
    D3D12_CPU_DESCRIPTOR_HANDLE result = {};
    const csmInt32 textureIndex = model.GetDrawableTextureIndex(index);
    if (textureIndex >= 0 && _textures.IsExist(textureIndex))
    {
        result = _textures[textureIndex];
    }
    return result;
}

CubismShader_D3D12::Blend CubismRenderer_D3D12::GetBlendState(csmBlendMode blendMode, csmBool& isBlendMode) const
{
    isBlendMode = false;

    if (blendMode.GetColorBlendType() == Core::csmColorBlendType_Normal && blendMode.GetAlphaBlendType() == Core::csmAlphaBlendType_Over)
    {
        return CubismShader_D3D12::Blend_Normal;
    }
    else if (blendMode.GetColorBlendType() == Core::csmColorBlendType_AddCompatible)
    {
        return CubismShader_D3D12::Blend_Add;
    }
    else if (blendMode.GetColorBlendType() == Core::csmColorBlendType_MultiplyCompatible)
    {
        return CubismShader_D3D12::Blend_Mult;
    }

    isBlendMode = true;
    return CubismShader_D3D12::Blend_ColorAlphaBlend;
}

csmUint32 CubismRenderer_D3D12::GetShaderForDrawable(const CubismModel& model, const csmInt32 index, const csmBlendMode blendMode) const
{
    const csmBool masked = GetClippingContextBufferForDrawable() != NULL;
    const csmBool premult = IsPremultipliedAlpha();
    const csmBool invertedMask = model.GetDrawableInvertedMask(index);
    const csmInt32 offset = (masked ? (invertedMask ? 2 : 1) : 0) + (premult ? 3 : 0);

    return static_cast<csmUint32>(GetShaderNames(blendMode) + offset);
}

csmUint32 CubismRenderer_D3D12::GetShaderForOffscreen(const CubismModel& model, const csmInt32 index, csmBlendMode blendMode) const
{
    const csmBool masked = GetClippingContextBufferForOffscreen() != NULL;
    const csmBool invertedMask = model.GetOffscreenInvertedMask(index);
    // オフスクリーンはPMAを使うため 3 を足す
    const csmInt32 offset = (masked ? (invertedMask ? 2 : 1) : 0) + 3;

    return static_cast<csmUint32>(GetShaderNames(blendMode) + offset);
}

void CubismRenderer_D3D12::SetPipeline(csmUint32 shaderName, CubismShader_D3D12::Blend blend)
{
    ID3D12PipelineState* pipeline = _deviceInfo->GetShader()->GetPipelineState(
        shaderName, blend,
        _currentCullCcw ? CubismShader_D3D12::Cull_Ccw : CubismShader_D3D12::Cull_None,
        _deviceInfo->GetCurrentRenderTargetFormat());
    if (pipeline != NULL && pipeline != _currentPipeline)
    {
        _commandList->SetPipelineState(pipeline);
    }
    _currentPipeline = pipeline;
}

void CubismRenderer_D3D12::SetTextureViewForDrawable(const CubismModel& model, const csmInt32 index, csmBool isBlendMode)
{
    const csmBool masked = GetClippingContextBufferForDrawable() != NULL;
    const csmBool drawing = !IsGeneratingMask();

    const D3D12_CPU_DESCRIPTOR_HANDLE textureView = GetTextureViewWithIndex(model, index);
    D3D12_CPU_DESCRIPTOR_HANDLE maskView = {};
    if (masked && drawing)
    {
        CubismRenderTarget_D3D12& mask = _drawableMasks[GetClippingContextBufferForDrawable()->_bufferIndex];
        mask.TransitionToShaderResource(_commandList);
        maskView = mask.GetTextureView();
    }
    D3D12_CPU_DESCRIPTOR_HANDLE blendView = {};
    if (isBlendMode)
    {
        blendView = (_currentOffscreen != NULL) ? CopyRenderTarget(*_currentOffscreen->GetRenderTarget()) : CopyModelRenderTarget();
    }
    SetTextures(textureView, maskView, blendView);
}

void CubismRenderer_D3D12::SetTextureViewForOffscreen(const CubismModel& model, const CubismOffscreenRenderTarget_D3D12* offscreen)
{
    const csmBool masked = GetClippingContextBufferForOffscreen() != NULL;
    const csmBool drawing = !IsGeneratingMask();

    offscreen->GetRenderTarget()->TransitionToShaderResource(_commandList);
    const D3D12_CPU_DESCRIPTOR_HANDLE textureView = offscreen->GetRenderTarget()->GetTextureView();
    D3D12_CPU_DESCRIPTOR_HANDLE maskView = {};
    if (masked && drawing)
    {
        CubismRenderTarget_D3D12& mask = _offscreenMasks[GetClippingContextBufferForOffscreen()->_bufferIndex];
        mask.TransitionToShaderResource(_commandList);
        maskView = mask.GetTextureView();
    }
    const D3D12_CPU_DESCRIPTOR_HANDLE blendView = (offscreen->GetParentPartOffscreen() != NULL) ?
        CopyRenderTarget(*offscreen->GetParentPartOffscreen()->GetRenderTarget()) :
        CopyModelRenderTarget();
    SetTextures(textureView, maskView, blendView);
}

void CubismRenderer_D3D12::SetTextures(D3D12_CPU_DESCRIPTOR_HANDLE texture, D3D12_CPU_DESCRIPTOR_HANDLE mask, D3D12_CPU_DESCRIPTOR_HANDLE blend)
{
    const D3D12_CPU_DESCRIPTOR_HANDLE views[3] = { texture, mask, blend };
    const D3D12_GPU_DESCRIPTOR_HANDLE table = _deviceInfo->CopySrvTable(_commandList, views, 3);
    _commandList->SetGraphicsRootDescriptorTable(CubismShader_D3D12::RootParameter_Textures, table);
}

void CubismRenderer_D3D12::SetSamplerAccordingToAnisotropy(const csmBool useDrawable)
{
    D3D12_GPU_DESCRIPTOR_HANDLE table;
    if (useDrawable)
    {
        if (GetAnisotropy() >= 1.0f)
        {
            table = _deviceInfo->GetSamplerTable(CubismDeviceInfo_D3D12::Sampler_Anisotropy, GetAnisotropy());
        }
        else
        {
            table = _deviceInfo->GetSamplerTable(CubismDeviceInfo_D3D12::Sampler_Drawable, 0.0f);
        }
    }
    else
    {
        table = _deviceInfo->GetSamplerTable(CubismDeviceInfo_D3D12::Sampler_Other, 0.0f);
    }

    if (table.ptr != _currentSamplerTable)
    {
        _commandList->SetGraphicsRootDescriptorTable(CubismShader_D3D12::RootParameter_Samplers, table);
        _currentSamplerTable = table.ptr;
    }
}

void CubismRenderer_D3D12::SetColorConstantBuffer(CubismConstantBufferD3D12& cb, CubismTextureColor& baseColor, CubismTextureColor& multiplyColor, CubismTextureColor& screenColor)
{
    XMStoreFloat4(&cb.baseColor, DirectX::XMVectorSet(baseColor.R, baseColor.G, baseColor.B, baseColor.A));
    XMStoreFloat4(&cb.multiplyColor, DirectX::XMVectorSet(multiplyColor.R, multiplyColor.G, multiplyColor.B, multiplyColor.A));
    XMStoreFloat4(&cb.screenColor, DirectX::XMVectorSet(screenColor.R, screenColor.G, screenColor.B, screenColor.A));
}

void CubismRenderer_D3D12::SetColorChannel(CubismConstantBufferD3D12& cb, CubismClippingContext_D3D12* contextBuffer)
{
    const csmInt32 channelIndex = contextBuffer->_layoutChannelIndex;
    CubismRenderer::CubismTextureColor* colorChannel = contextBuffer->GetClippingManager()->GetChannelFlagAsColor(channelIndex);
    XMStoreFloat4(&cb.channelFlag, DirectX::XMVectorSet(colorChannel->R, colorChannel->G, colorChannel->B, colorChannel->A));
}

void CubismRenderer_D3D12::SetProjectionMatrix(CubismConstantBufferD3D12& cb, CubismMatrix44 matrix)
{
    DirectX::XMMATRIX proj = ConvertToD3DX_D3D12(matrix);
    XMStoreFloat4x4(&cb.projectMatrix, proj);
}

void CubismRenderer_D3D12::UpdateConstantBuffer(const CubismConstantBufferD3D12& cb)
{
    // 定数バッファは 256 byte 境界に置く (D3D11 版は Drawable ごとのバッファに UpdateSubresource していた)
    D3D12_GPU_VIRTUAL_ADDRESS gpu = 0;
    void* cpu = _deviceInfo->AllocateUpload(sizeof(cb), ConstantBufferAlignment, &gpu);
    if (cpu == NULL)
    {
        return;
    }
    memcpy(cpu, &cb, sizeof(cb));
    _commandList->SetGraphicsRootConstantBufferView(CubismShader_D3D12::RootParameter_Constants, gpu);
}

const csmBool inline CubismRenderer_D3D12::IsGeneratingMask() const
{
    return (GetClippingContextBufferForMask() != NULL);
}

}}}}

//------------ LIVE2D NAMESPACE ------------
