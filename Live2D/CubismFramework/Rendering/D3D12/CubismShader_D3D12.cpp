/**
 * Copyright(c) Live2D Inc. All rights reserved.
 *
 * Use of this source code is governed by the Live2D Open Software license
 * that can be found at https://www.live2d.com/eula/live2d-open-software-license-agreement_en.html.
 *
 * D3D12 版 (GameEngine L2D1)。CubismShader_D3D11.cpp + CubismRenderState_D3D11.cpp を元に作った
 */

#include "CubismShader_D3D12.hpp"
#include "Utils/CubismDebug.hpp"

#include <d3dcompiler.h>
#include <cstring>

#pragma comment(lib, "d3dcompiler.lib")

// D3D11 版と同じシェーダーのソース (s_cubismShaderSource)
#include "CubismShaderSource_D3D12.inc"

//------------ LIVE2D NAMESPACE ------------
namespace Live2D { namespace Cubism { namespace Framework { namespace Rendering {

namespace
{
    // マスク有無 / プリマルチプライドの 6 種類 (シェーダーの番号の並びと同じ)
    //   0 : 通常 / 1 : マスク / 2 : 反転マスク / 3 : 通常 (PMA) / 4 : マスク (PMA) / 5 : 反転マスク (PMA)
    const char* const s_pixelPrefix[6] = {
        "PixelNormal", "PixelMasked", "PixelMaskedInverted",
        "PixelNormalPremult", "PixelMaskedPremult", "PixelMaskedInvertedPremult",
    };
    const bool s_masked[6] = { false, true, true, false, true, true };

    // 5.3 のブレンドモード (シェーダーの番号の並びと同じ)
    const char* const s_colorBlends[] = {
        "Add", "AddGlow", "Darken", "Multiply", "ColorBurn", "LinearBurn", "Lighten",
        "Screen", "ColorDodge", "Overlay", "SoftLight", "HardLight", "LinearLight", "Hue", "Color",
    };
    const char* const s_alphaBlends[] = { "Over", "Atop", "Out", "ConjointOver", "DisjointOver" };

    // PSO を探す鍵 : シェーダーの番号 (16bit) / ブレンド (4bit) / カリング (1bit) / 形式 (8bit)
    uint64_t MakePipelineKey(csmUint32 shaderName, csmUint32 blend, csmUint32 cull, DXGI_FORMAT format)
    {
        return static_cast<uint64_t>(shaderName)
            | (static_cast<uint64_t>(blend) << 16)
            | (static_cast<uint64_t>(cull) << 20)
            | (static_cast<uint64_t>(format) << 24);
    }

    // CubismRenderState_D3D11 のブレンドと同じ値
    D3D12_RENDER_TARGET_BLEND_DESC MakeBlend(CubismShader_D3D12::Blend blend)
    {
        D3D12_RENDER_TARGET_BLEND_DESC desc = {};
        desc.BlendEnable = TRUE;
        desc.LogicOpEnable = FALSE;
        desc.BlendOp = D3D12_BLEND_OP_ADD;
        desc.BlendOpAlpha = D3D12_BLEND_OP_ADD;
        desc.LogicOp = D3D12_LOGIC_OP_NOOP;
        desc.RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;

        switch (blend)
        {
        case CubismShader_D3D12::Blend_Zero:
        default:
            desc.SrcBlend = D3D12_BLEND_ZERO;
            desc.DestBlend = D3D12_BLEND_ZERO;
            desc.SrcBlendAlpha = D3D12_BLEND_ZERO;
            desc.DestBlendAlpha = D3D12_BLEND_ZERO;
            break;
        case CubismShader_D3D12::Blend_Normal:
        case CubismShader_D3D12::Blend_Copy:
            desc.SrcBlend = D3D12_BLEND_ONE;
            desc.DestBlend = D3D12_BLEND_INV_SRC_ALPHA;
            desc.SrcBlendAlpha = D3D12_BLEND_ONE;
            desc.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
            break;
        case CubismShader_D3D12::Blend_Add:
            desc.SrcBlend = D3D12_BLEND_ONE;
            desc.DestBlend = D3D12_BLEND_ONE;
            desc.SrcBlendAlpha = D3D12_BLEND_ZERO;
            desc.DestBlendAlpha = D3D12_BLEND_ONE;
            break;
        case CubismShader_D3D12::Blend_Mult:
            desc.SrcBlend = D3D12_BLEND_DEST_COLOR;
            desc.DestBlend = D3D12_BLEND_INV_SRC_ALPHA;
            desc.SrcBlendAlpha = D3D12_BLEND_ZERO;
            desc.DestBlendAlpha = D3D12_BLEND_ONE;
            break;
        case CubismShader_D3D12::Blend_ColorAlphaBlend:
            desc.SrcBlend = D3D12_BLEND_ONE;
            desc.DestBlend = D3D12_BLEND_ZERO;
            desc.SrcBlendAlpha = D3D12_BLEND_ONE;
            desc.DestBlendAlpha = D3D12_BLEND_ZERO;
            break;
        case CubismShader_D3D12::Blend_Mask:
            desc.SrcBlend = D3D12_BLEND_ZERO;
            desc.DestBlend = D3D12_BLEND_INV_SRC_COLOR;
            desc.SrcBlendAlpha = D3D12_BLEND_ZERO;
            desc.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
            break;
        }
        return desc;
    }
}

CubismShader_D3D12::CubismShader_D3D12()
    : _device(NULL)
{
    // シェーダーの番号ごとの関数名を決める (CubismShader_D3D11::GenerateShaders の対応と同じ)
    csmUint32 index = 0;

    _vertexEntry[index] = "VertCopy";      _pixelEntry[index] = "PixelCopy";      ++index;   // ShaderNames_Copy
    _vertexEntry[index] = "VertSetupMask"; _pixelEntry[index] = "PixelSetupMask"; ++index;   // ShaderNames_SetupMask

    // 5.2 以前 : Normal / Add / Mult (ピクセルシェーダーは 3 つで同じ。ブレンドだけが違う)
    for (csmInt32 type = 0; type < 3; ++type)
    {
        for (csmInt32 variant = 0; variant < 6; ++variant)
        {
            _vertexEntry[index] = s_masked[variant] ? "VertMasked" : "VertNormal";
            _pixelEntry[index] = s_pixelPrefix[variant];
            ++index;
        }
    }

    // 5.3 以降 : Normal (Over 以外の 4 つ) と、15 種類 x 5 種類
    const char* const normalAlpha[] = { "Atop", "Out", "ConjointOver", "DisjointOver" };
    for (csmInt32 alpha = 0; alpha < 4; ++alpha)
    {
        for (csmInt32 variant = 0; variant < 6; ++variant)
        {
            _vertexEntry[index] = s_masked[variant] ? "VertMaskedBlend" : "VertNormalBlend";
            _pixelEntry[index] = std::string(s_pixelPrefix[variant]) + "BlendNormal" + normalAlpha[alpha];
            ++index;
        }
    }
    for (const char* color : s_colorBlends)
    {
        for (const char* alpha : s_alphaBlends)
        {
            for (csmInt32 variant = 0; variant < 6; ++variant)
            {
                _vertexEntry[index] = s_masked[variant] ? "VertMaskedBlend" : "VertNormalBlend";
                _pixelEntry[index] = std::string(s_pixelPrefix[variant]) + "Blend" + color + alpha;
                ++index;
            }
        }
    }

    CSM_ASSERT(index == ShaderNames_Max);
}

CubismShader_D3D12::~CubismShader_D3D12()
{
    Release();
}

void CubismShader_D3D12::Release()
{
    _pipelines.clear();
    _blobs.clear();
    _rootSignature.Reset();
    _device = NULL;
}

csmBool CubismShader_D3D12::Setup(ID3D12Device* device)
{
    if (_rootSignature)
    {
        return true;
    }
    if (device == NULL)
    {
        return false;
    }
    _device = device;

    D3D12_DESCRIPTOR_RANGE srvRange = {};
    srvRange.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
    srvRange.NumDescriptors = 3;
    srvRange.BaseShaderRegister = 0;
    srvRange.RegisterSpace = 0;
    srvRange.OffsetInDescriptorsFromTableStart = 0;

    D3D12_DESCRIPTOR_RANGE samplerRange = {};
    samplerRange.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_SAMPLER;
    samplerRange.NumDescriptors = 3;
    samplerRange.BaseShaderRegister = 0;
    samplerRange.RegisterSpace = 0;
    samplerRange.OffsetInDescriptorsFromTableStart = 0;

    D3D12_ROOT_PARAMETER params[RootParameter_Max] = {};
    params[RootParameter_Constants].ParameterType = D3D12_ROOT_PARAMETER_TYPE_CBV;
    params[RootParameter_Constants].Descriptor.ShaderRegister = 0;
    params[RootParameter_Constants].Descriptor.RegisterSpace = 0;
    params[RootParameter_Constants].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;

    params[RootParameter_Textures].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
    params[RootParameter_Textures].DescriptorTable.NumDescriptorRanges = 1;
    params[RootParameter_Textures].DescriptorTable.pDescriptorRanges = &srvRange;
    params[RootParameter_Textures].ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;

    params[RootParameter_Samplers].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
    params[RootParameter_Samplers].DescriptorTable.NumDescriptorRanges = 1;
    params[RootParameter_Samplers].DescriptorTable.pDescriptorRanges = &samplerRange;
    params[RootParameter_Samplers].ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;

    D3D12_ROOT_SIGNATURE_DESC desc = {};
    desc.NumParameters = RootParameter_Max;
    desc.pParameters = params;
    desc.NumStaticSamplers = 0;
    desc.Flags = D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT
        | D3D12_ROOT_SIGNATURE_FLAG_DENY_HULL_SHADER_ROOT_ACCESS
        | D3D12_ROOT_SIGNATURE_FLAG_DENY_DOMAIN_SHADER_ROOT_ACCESS
        | D3D12_ROOT_SIGNATURE_FLAG_DENY_GEOMETRY_SHADER_ROOT_ACCESS;

    Microsoft::WRL::ComPtr<ID3DBlob> blob;
    Microsoft::WRL::ComPtr<ID3DBlob> error;
    HRESULT hr = D3D12SerializeRootSignature(&desc, D3D_ROOT_SIGNATURE_VERSION_1, &blob, &error);
    if (FAILED(hr))
    {
        CubismLogError("D3D12SerializeRootSignature failed : %s", error ? static_cast<const char*>(error->GetBufferPointer()) : "");
        return false;
    }
    hr = device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(), IID_PPV_ARGS(&_rootSignature));
    if (FAILED(hr))
    {
        CubismLogError("CreateRootSignature failed");
        return false;
    }
    return true;
}

ID3DBlob* CubismShader_D3D12::GetBlob(const std::string& entryPoint, csmBool isPs)
{
    const std::string key = (isPs ? "ps:" : "vs:") + entryPoint;
    auto found = _blobs.find(key);
    if (found != _blobs.end())
    {
        return found->second.Get();
    }

    // D3D11 版と同じ (既定の最適化)。同じ絵になるようにする
    UINT compileFlag = 0;
#ifdef CSM_DEBUG
    compileFlag = D3DCOMPILE_DEBUG;
#endif

    Microsoft::WRL::ComPtr<ID3DBlob> code;
    Microsoft::WRL::ComPtr<ID3DBlob> error;
    // D3D11 版は vs_4_0 / ps_4_0。D3D12 は SM5.0 以上が要るので 5_0 にする (ソースは同じ)
    const HRESULT hr = D3DCompile(
        s_cubismShaderSource, sizeof(s_cubismShaderSource) - 1,
        "CubismShader_D3D12", NULL, NULL,
        entryPoint.c_str(), isPs ? "ps_5_0" : "vs_5_0",
        compileFlag, 0, &code, &error);
    if (FAILED(hr))
    {
        CubismLogError("Fail Compile Shader : %s %s", entryPoint.c_str(), error ? static_cast<const char*>(error->GetBufferPointer()) : "");
        return NULL;
    }
    _blobs[key] = code;
    return code.Get();
}

ID3D12PipelineState* CubismShader_D3D12::GetPipelineState(csmUint32 shaderName, Blend blend, Cull cull, DXGI_FORMAT format)
{
    if (_device == NULL || !_rootSignature || shaderName >= ShaderNames_Max)
    {
        return NULL;
    }

    const uint64_t key = MakePipelineKey(shaderName, blend, cull, format);
    auto found = _pipelines.find(key);
    if (found != _pipelines.end())
    {
        return found->second.Get();
    }

    ID3DBlob* vs = GetBlob(_vertexEntry[shaderName], false);
    ID3DBlob* ps = GetBlob(_pixelEntry[shaderName], true);
    if (vs == NULL || ps == NULL)
    {
        // 失敗も覚えておく (毎フレームコンパイルし直さない)
        _pipelines[key] = nullptr;
        return NULL;
    }

    // 頂点の形式 (CubismShader_D3D11 と同じ)
    const D3D12_INPUT_ELEMENT_DESC elems[] = {
        { "POSITION", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 0, D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
        { "TEXCOORD", 0, DXGI_FORMAT_R32G32_FLOAT, 0, D3D12_APPEND_ALIGNED_ELEMENT, D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
    };

    D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = {};
    desc.pRootSignature = _rootSignature.Get();
    desc.VS = { vs->GetBufferPointer(), vs->GetBufferSize() };
    desc.PS = { ps->GetBufferPointer(), ps->GetBufferSize() };
    desc.BlendState.AlphaToCoverageEnable = FALSE;
    desc.BlendState.IndependentBlendEnable = FALSE;
    desc.BlendState.RenderTarget[0] = MakeBlend(blend);
    desc.SampleMask = 0xFFFFFFFFu;

    // ラスタライザー (CubismRenderState_D3D11 と同じ : CCW が表、深度のクリップ無し)
    desc.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
    desc.RasterizerState.CullMode = (cull == Cull_Ccw) ? D3D12_CULL_MODE_BACK : D3D12_CULL_MODE_NONE;
    desc.RasterizerState.FrontCounterClockwise = TRUE;
    desc.RasterizerState.DepthBias = 0;
    desc.RasterizerState.DepthBiasClamp = 0.0f;
    desc.RasterizerState.SlopeScaledDepthBias = 0.0f;
    desc.RasterizerState.DepthClipEnable = FALSE;
    desc.RasterizerState.MultisampleEnable = FALSE;
    desc.RasterizerState.AntialiasedLineEnable = FALSE;
    desc.RasterizerState.ForcedSampleCount = 0;
    desc.RasterizerState.ConservativeRaster = D3D12_CONSERVATIVE_RASTERIZATION_MODE_OFF;

    // 深度は使わない (描画の順番で重ねる)
    desc.DepthStencilState.DepthEnable = FALSE;
    desc.DepthStencilState.StencilEnable = FALSE;
    desc.DSVFormat = DXGI_FORMAT_UNKNOWN;

    desc.InputLayout = { elems, _countof(elems) };
    desc.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
    desc.NumRenderTargets = 1;
    desc.RTVFormats[0] = format;
    desc.SampleDesc.Count = 1;
    desc.SampleDesc.Quality = 0;

    Microsoft::WRL::ComPtr<ID3D12PipelineState> pipeline;
    if (FAILED(_device->CreateGraphicsPipelineState(&desc, IID_PPV_ARGS(&pipeline))))
    {
        CubismLogError("CreateGraphicsPipelineState failed : %s", _pixelEntry[shaderName].c_str());
    }
    _pipelines[key] = pipeline;
    return pipeline.Get();
}

}}}}

//------------ LIVE2D NAMESPACE ------------
