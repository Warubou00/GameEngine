/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismShader_D3D11 + CubismRenderState_D3D11 を元に作った
 *  - D3D11 版はシェーダーを最初に全部 (約 500 個) コンパイルするが、D3D12 版は使う時に 1 個ずつコンパイルする (起動を速くするため)
 *  - D3D12 ではブレンド / カリング / 描画先の形式がパイプライン (PSO) に入るので、その組み合わせごとに PSO を作って覚えておく
 *  - シェーダーのソースは D3D11 版と同じ物を埋め込んでいる (CubismShaderSource_D3D12.inc。make_shader_source.py が作る)
 */

#pragma once

#include "CubismNativeInclude_D3D12.hpp"
#include "CubismType_D3D12.hpp"
#include "CubismFramework.hpp"

#include <cstdint>
#include <string>
#include <unordered_map>

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework {

// シェーダーの番号 (D3D11 版の ShaderNames と同じ並び)
enum ShaderNames_D3D12
{
#define CSM_CREATE_SHADER_NAMES(NAME) \
    ShaderNames_ ## NAME, \
    ShaderNames_ ## NAME ## Masked, \
    ShaderNames_ ## NAME ## MaskedInverted, \
    ShaderNames_ ## NAME ## PremultipliedAlpha, \
    ShaderNames_ ## NAME ## MaskedPremultipliedAlpha, \
    ShaderNames_ ## NAME ## MaskedInvertedPremultipliedAlpha

#define CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(COLOR) \
    CSM_CREATE_SHADER_NAMES(COLOR ## Over), \
    CSM_CREATE_SHADER_NAMES(COLOR ## Atop), \
    CSM_CREATE_SHADER_NAMES(COLOR ## Out), \
    CSM_CREATE_SHADER_NAMES(COLOR ## ConjointOver), \
    CSM_CREATE_SHADER_NAMES(COLOR ## DisjointOver)

    // Copy
    ShaderNames_Copy,
    // SetupMask
    ShaderNames_SetupMask,

    // Normal
    CSM_CREATE_SHADER_NAMES(Normal),
    // Add
    CSM_CREATE_SHADER_NAMES(Add),
    // Mult
    CSM_CREATE_SHADER_NAMES(Mult),

    // 通常
    CSM_CREATE_SHADER_NAMES(NormalAtop),
    CSM_CREATE_SHADER_NAMES(NormalOut),
    CSM_CREATE_SHADER_NAMES(NormalConjointOver),
    CSM_CREATE_SHADER_NAMES(NormalDisjointOver),
    // 加算
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(Add),
    // 加算(発光)
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(AddGlow),
    // 比較(暗)
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(Darken),
    // 乗算
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(Multiply),
    // 焼き込みカラー
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(ColorBurn),
    // 焼き込み(リニア)
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(LinearBurn),
    // 比較(明)
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(Lighten),
    // スクリーン
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(Screen),
    // 覆い焼きカラー
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(ColorDodge),
    // オーバーレイ
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(Overlay),
    // ソフトライト
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(SoftLight),
    // ハードライト
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(HardLight),
    // リニアライト
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(LinearLight),
    // 色相
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(Hue),
    // カラー
    CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES(Color),

    ShaderNames_Max,

#undef CSM_CREATE_BLEND_OVERLAP_SHADER_NAMES
#undef CSM_CREATE_SHADER_NAMES
};

}}}

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

/**
 * @brief   D3D12 用のシェーダーとパイプラインの管理 (デバイスごとに 1 個。CubismDeviceInfo_D3D12 が持つ)
 *
 *  ルートシグネチャ (全部の描画で共通) :
 *   - 0 : ルートの CBV (b0。頂点 / ピクセル)
 *   - 1 : SRV のテーブル (t0 = 本体のテクスチャ / t1 = マスク / t2 = ブレンド用の写し)
 *   - 2 : サンプラーのテーブル (s0-s2)
 */
class CubismShader_D3D12
{
public:
    // ブレンド (CubismRenderState_D3D11::Blend と同じ意味。Origin は無い)
    enum Blend
    {
        Blend_Zero,
        Blend_Normal,          ///< 通常
        Blend_Add,             ///< 加算
        Blend_Mult,            ///< 乗算
        Blend_ColorAlphaBlend, ///< 5.3 のブレンドモード (シェーダーで混ぜるので上書き)
        Blend_Mask,            ///< マスク用
        Blend_Copy,            ///< レンダーターゲットを写す用
        Blend_Max,
    };

    // カリング
    enum Cull
    {
        Cull_None,  ///< カリング無し
        Cull_Ccw,   ///< CCW を表にして裏面を切る
        Cull_Max,
    };

    // ルートシグネチャの引数の番号
    enum RootParameter
    {
        RootParameter_Constants = 0,
        RootParameter_Textures  = 1,
        RootParameter_Samplers  = 2,
        RootParameter_Max,
    };

    CubismShader_D3D12();
    ~CubismShader_D3D12();

    /**
     * @brief   ルートシグネチャを作る (シェーダーはまだコンパイルしない)
     */
    csmBool Setup(ID3D12Device* device);

    /**
     * @brief   作った物を全部捨てる (GPU が使い終わってから呼ぶこと)
     */
    void Release();

    ID3D12RootSignature* GetRootSignature() const { return _rootSignature.Get(); }

    /**
     * @brief   シェーダー / ブレンド / カリング / 描画先の形式に合う PSO を返す (無ければコンパイルして作る)
     * @return  失敗したら NULL
     */
    ID3D12PipelineState* GetPipelineState(csmUint32 shaderName, Blend blend, Cull cull, DXGI_FORMAT format);

    /**
     * @brief   今までにコンパイルしたシェーダー / 作った PSO の数 (確かめる用)
     */
    csmUint32 GetCompiledShaderCount() const { return static_cast<csmUint32>(_blobs.size()); }
    csmUint32 GetPipelineCount() const { return static_cast<csmUint32>(_pipelines.size()); }

private:
    ID3DBlob* GetBlob(const std::string& entryPoint, csmBool isPs);

    ID3D12Device*                                       _device;
    Microsoft::WRL::ComPtr<ID3D12RootSignature>         _rootSignature;
    std::string                                         _vertexEntry[ShaderNames_Max];  ///< シェーダーの番号ごとの頂点シェーダーの関数名
    std::string                                         _pixelEntry[ShaderNames_Max];   ///< シェーダーの番号ごとのピクセルシェーダーの関数名
    std::unordered_map<std::string, Microsoft::WRL::ComPtr<ID3DBlob>> _blobs;            ///< 関数名 (+ 頂点 / ピクセル) → コンパイルした物
    std::unordered_map<uint64_t, Microsoft::WRL::ComPtr<ID3D12PipelineState>> _pipelines; ///< 組み合わせ → PSO
};

}}}}
//------------ LIVE2D NAMESPACE ------------
