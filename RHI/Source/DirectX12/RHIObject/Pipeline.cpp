
/***********************************************************************************
* @file    CommandContext.cpp
* @brief   RHI CommandContext
* @details 
*
* @author  Keigo Onari
* @date    2026/4/27
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
*
* @note    
************************************************************************************/


/******************************************************************
* Include Headers
******************************************************************/
#include "Pipeline.h"

// 必要なクラスをインクルード
// ========================================
#include "Device.h"
#include "CommandContext.h"     // DEPTH_FORMAT
// ========================================

// DirectX12 APIのラッパーをインクルード
// ========================================
#include "../Object/dx12_device.h"
#include "../Object/dx12_pipelineState.h"
#include "../Object/dx12_rootSignature.h"
#include "../Object/dx12_swapChain.h"
#include "../../Shader/shaderCompiler.h"
#include "../dx12_pipelineCache.h"

// 2026/09/23 仮
#include "../Object/dx12_commandSignature.h"

// ========================================

// 外部クラスをインクルード
// ========================================
#include "../../Core/Source/Log/logger.h"
// ========================================

#include <wrl.h>
#include <cstring>
#include <algorithm>
#include <fstream>
#include <iterator>

/******************************************************************
* Macro Definitions
******************************************************************/


/******************************************************************
* Enumeration Definitions
******************************************************************/


/******************************************************************
* Structure Declarations
******************************************************************/



namespace RHI
{
	namespace ObjectInterface
	{
		namespace
		{
			// シェーダーのパス (実行ファイルからの相対パス)
			constexpr const wchar_t* DEFAULT_SHADER_PATH = L"../Shader/hlslTemplate.shader";
			constexpr const wchar_t* CULLING_SHADER_PATH = L"../Shader/gpuCulling.shader";
			constexpr const wchar_t* HIZ_SHADER_PATH     = L"../Shader/hiZ.shader";
			constexpr const wchar_t* ANTI_ALIASING_SHADER_PATH = L"../Shader/antiAliasing.shader";   // MSAA の深度の解決
			constexpr const wchar_t* DEBUG_SHADER_PATH         = L"../Shader/debug.shader";          // 確認用の線
			constexpr const wchar_t* UI_SHADER_PATH            = L"../Shader/ui.shader";             // UI (エディター。ED3)
			constexpr const wchar_t* PARTICLE_SIM_SHADER_PATH  = L"../Shader/particleSim.shader";    // GPU パーティクル (コンピュート)
			constexpr const wchar_t* PARTICLE_DRAW_SHADER_PATH = L"../Shader/particleDraw.shader";   // GPU パーティクル (描画)
			constexpr const wchar_t* VFX_SIM_SHADER_PATH       = L"../Shader/vfxSim.shader";         // v5.1 VX1 : VFX の粒 (コンピュート)
			constexpr const wchar_t* VFX_DRAW_SHADER_PATH      = L"../Shader/vfxDraw.shader";        // v5.1 VX1 : VFX の粒 (描画)
			constexpr const wchar_t* SKINNING_SHADER_PATH      = L"../Shader/skinning.shader";       // GPU スキニング (AN4)
			constexpr const wchar_t* PREVIEW_SHADER_PATH       = L"../Shader/preview.shader";        // プレビューの窓 (AN5)

			// PSO キャッシュのファイル (実行フォルダ)
			constexpr const wchar_t* PIPELINE_CACHE_PATH = L"pipeline.cache";

			// FNV-1a (64bit) : PSO キャッシュの名前用 (シェーダーが変わったら別の名前になる)
			uint64_t fnv1a(const void* data, size_t size, uint64_t hash = 14695981039346656037ull)
			{
				const uint8_t* p = static_cast<const uint8_t*>(data);
				for (size_t i = 0; i < size; ++i) { hash ^= p[i]; hash *= 1099511628211ull; }
				return hash;
			}
		}

        // シーンのシェーダー (hlslTemplate.shader)
        struct Pipeline::SceneShaders
        {
            Shader::CompiledShader Vs;               // VSMain
            Shader::CompiledShader PsForward;        // PSForward      : ライティングまで (不透明)
            Shader::CompiledShader PsForwardAlpha;   // PSForwardAlpha : ライティングまで (半透明。透明な所を捨てる)
            Shader::CompiledShader PsGBuffer;        // PSGBuffer      : ディファード用の G-Buffer
            Shader::CompiledShader PsForwardSplit;   // PSForwardSplit : ライトの光と環境光を分けて書く (Forward + SSAO)
            Shader::CompiledShader PsForwardAlphaSplit;   // PSForwardAlphaSplit : 半透明 (Forward + SSAO)。環境光を覆った分だけ減らす
            Shader::CompiledShader PsShadowAlpha;    // PSShadowAlpha : シャドーマップ (半透明をアルファテストで描く。不透明はピクセルシェーダー無し)
            Shader::CompiledShader PsOverdraw;       // v2.2 PSOverdraw : 重なりを数える (1 を加算。エディターの DrawMap)
            Shader::CompiledShader PsOutlineMask;    // v2.7 PSOutlineMask : アウトラインの印 (ScenePass::Mask)
            Shader::CompiledShader VsOutline;        // v7.3 VSOutline : 自分のシェーダーの輪郭線 (@outline)
            Shader::CompiledShader VsClusters;       // v7.8 ST5 VSClusters / PSClusters : 塊ごとの色 (ScenePass::Clusters)
            Shader::CompiledShader PsClusters;
        };

        // 自分のシェーダー (SH2)。PS だけ持つ (VS はシーンの VSMain)。Version は中身を替えるたびに増やす (PSO の鍵に入れる)
        struct Pipeline::CustomShader
        {
            std::string               Source;
            RHI::CustomShaderSettings Settings;
            Shader::CompiledShader    Ps;
            Shader::CompiledShader    PsOutline;   // v7.3 PSCustomOutline (@outline の時だけ。無ければ空)
            uint32_t                  Version = 0;
        };

        // 全画面のシェーダー (ファイルの VSFullscreen + entry)
        struct Pipeline::FullscreenShader
        {
            std::wstring           Path;
            std::string            Entry;
            Shader::CompiledShader Vs;
            Shader::CompiledShader Ps;
        };

        // GPU パーティクルを描くシェーダー (particleDraw.shader)
        struct Pipeline::ParticleDrawShaders
        {
            Shader::CompiledShader Vs;   // VSParticle
            Shader::CompiledShader Ps;   // PSParticle
        };

        // v5.4 VX4 : 自分のシェーダーの VFX の粒 (版ごと。失敗したら Failed)
        struct Pipeline::VfxCustomShaders
        {
            std::unique_ptr<ParticleDrawShaders> Shaders;
            bool                                 Failed = false;
        };

        // v8.5 : 別のスレッドで先に作った粒の PSO
        struct Pipeline::VfxPrewarm
        {
            std::unique_ptr<ParticleDrawShaders>        Shaders;
            Microsoft::WRL::ComPtr<ID3D12PipelineState> Pso;
        };

        Pipeline::Pipeline() = default;
        Pipeline::~Pipeline() = default;

		void Pipeline::Dispose()
		{
			// GPUの完了待ちは CommandContext::Dispose で済ませてある前提
			// 新しく作った PSO があればキャッシュをファイルに保存する
			_vfxPrewarm.clear();   // v8.5 : 別のスレッドの物が終わるのを待つ (シェーダーとデバイスを使っている)
			_vfxPrewarmed.clear();
			if (_pipelineCache) _pipelineCache->Release();
			_pipelineCache.reset();
			_shaderCompiler.reset();
			_indirectDrawSignature.reset();
			for (auto& pso : _particlePipelines) pso.reset();
			_particleRootSignature.reset();
			for (auto& pso : _vfxPipelines) pso.reset();   // v5.1 VX1
			_vfxRootSignature.reset();
			_vfxDrawShaders.reset();
			_vfxRibbonShaders.reset();   // v5.3 VX3
			_vfxMeshShaders.reset();
			_vfxLitShaders.reset();      // v5.4 VX4
			_vfxRibbonLitShaders.reset();
			_vfxDistortShaders.reset();
			_vfxRibbonDistortShaders.reset();
			_vfxCustomShaders.clear();
			_skinPipeline.reset();
			_skinRootSignature.reset();
			_particleDrawSignature.reset();
			_particleDispatchSignature.reset();
			_particleDrawShaders.reset();
			_hiZPipeline.reset();
			_hiZPipelineMs.reset();
			_hiZRootSignature.reset();
			_cullCompactPipeline.reset();
			_cullPipeline.reset();
			_cullClearPipeline.reset();
			_cullRootSignature.reset();
			_customPipeline.clear();
			_psoMap.clear();
			_fullscreenShaders.clear();
			_sceneShaders.reset();
			_pipelineState.reset();
			_rootSignature.reset();
		}

		RHI_RESULT Pipeline::Initialize(RHI::ObjectInterface::IDevice* iDevice)
		{
            if (!iDevice)
            {
				return RHI_FAILED_INVALID_ARGUMENT;
            }

            auto device = static_cast<RHI::ObjectInterface::Device*>(iDevice);
            ID3D12Device* dx12Device = device->GetDevice()->GetDevice();
            _device = device;

            // シェーダーのコンパイラ (DXC / 無ければ FXC) と PSO キャッシュ
            _shaderCompiler = std::make_unique<Shader::ShaderCompiler>();
            _shaderCompiler->Initialize(dx12Device);

            _pipelineCache = std::make_unique<DirectX12::PipelineCache>();
            _pipelineCache->Initialize(dx12Device, PIPELINE_CACHE_PATH);

            RHI_RESULT result = makeRootSignature(device);
            if (result != RHI_SUCCEEDED) return result;

            result = makePipeline(device);
            if (result != RHI_SUCCEEDED) return result;

            // ExecuteIndirect 用 (作れなくても通常の描画で続けられる)
            makeIndirectDrawSignature(device);

            // GPU カリング用 (ExecuteIndirect が前提。作れなくてもカリングせずに続けられる)
            if (_indirectDrawSignature) makeCullingPipeline(device);
            // オクルージョンカリング用の Hi-Z (GPU カリングが前提)
            if (IsGpuCullingAvailable()) makeHiZPipeline(device);
            // GPU パーティクル (作れなくても、パーティクルを描かずに続けられる)
            makeParticlePipeline(device);
            makeVfxPipeline(device);    // v5.1 VX1 : VFX の粒 (作れなくても、VFX を描かずに続けられる)
            makeSkinPipeline(device);   // AN4 (作れなければ曲げずに休みの姿勢で描く)
            return RHI_SUCCEEDED;
		}

        ID3D12PipelineState* Pipeline::GetPipelineState()const
        {
            return _pipelineState ? _pipelineState->Get() : nullptr;
        }

        ID3D12RootSignature* Pipeline::GetRootSignature()const
        {
            return _rootSignature ? _rootSignature->Get() : nullptr;
        }

        ID3D12CommandSignature* Pipeline::GetIndirectDrawSignature()const
        {
            return _indirectDrawSignature ? _indirectDrawSignature->Get() : nullptr;
        }

        bool Pipeline::IsGpuCullingAvailable()const
        {
            return _cullRootSignature && _cullClearPipeline && _cullPipeline && _cullCompactPipeline;
        }

        ID3D12RootSignature* Pipeline::GetCullRootSignature()const
        {
            return _cullRootSignature ? _cullRootSignature->Get() : nullptr;
        }

        ID3D12PipelineState* Pipeline::GetCullClearPipeline()const
        {
            return _cullClearPipeline ? _cullClearPipeline->Get() : nullptr;
        }

        ID3D12PipelineState* Pipeline::GetCullPipeline()const
        {
            return _cullPipeline ? _cullPipeline->Get() : nullptr;
        }

        ID3D12PipelineState* Pipeline::GetCullCompactPipeline()const
        {
            return _cullCompactPipeline ? _cullCompactPipeline->Get() : nullptr;
        }

        bool Pipeline::IsHiZAvailable()const
        {
            return _hiZRootSignature && _hiZPipeline;
        }

        ID3D12RootSignature* Pipeline::GetHiZRootSignature()const
        {
            return _hiZRootSignature ? _hiZRootSignature->Get() : nullptr;
        }

        ID3D12PipelineState* Pipeline::GetHiZPipeline()const
        {
            return _hiZPipeline ? _hiZPipeline->Get() : nullptr;
        }

        ID3D12PipelineState* Pipeline::GetHiZPipelineMs()const
        {
            return _hiZPipelineMs ? _hiZPipelineMs->Get() : nullptr;
        }

        bool Pipeline::IsParticleAvailable()const
        {
            if (!_particleRootSignature || !_particleDrawSignature || !_particleDispatchSignature) return false;
            for (uint32_t i = 0; i <= PARTICLE_KERNEL_FINISH; ++i)
            {
                if (!_particlePipelines[i]) return false;
            }
            return true;
        }

        ID3D12RootSignature* Pipeline::GetParticleRootSignature()const
        {
            return _particleRootSignature ? _particleRootSignature->Get() : nullptr;
        }

        ID3D12PipelineState* Pipeline::GetParticlePipeline(ParticleKernel kernel)const
        {
            return (kernel < PARTICLE_KERNEL_COUNT && _particlePipelines[kernel]) ? _particlePipelines[kernel]->Get() : nullptr;
        }

        ID3D12CommandSignature* Pipeline::GetParticleDrawSignature()const
        {
            return _particleDrawSignature ? _particleDrawSignature->Get() : nullptr;
        }

        ID3D12CommandSignature* Pipeline::GetParticleDispatchSignature()const
        {
            return _particleDispatchSignature ? _particleDispatchSignature->Get() : nullptr;
        }

        RHI_RESULT Pipeline::makeRootSignature(Device* device)
        {
            // ==============================================================
            // ルートシグネチャ (バージョン 1.1)
            //   1.1 では範囲ごとに「データ / ディスクリプタが変わるかどうか」を伝えられ、
            //   ドライバーが変わらないものを前提に最適化できる (レビュー 3-6)
            //   1.1 に対応していない環境では RootSignature::Create が 1.0 に変換する
            // ==============================================================

            // SRV(メガVB)用のディスクリプタレンジ (t0)
            // DATA_VOLATILE : 描画中に COPY キューが同じバッファの別の場所へ新しいモデルを書き込むことがあるため
            D3D12_DESCRIPTOR_RANGE1 srvRangeVB            = {};
            srvRangeVB.RangeType                          = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
            srvRangeVB.NumDescriptors                     = 1;
            srvRangeVB.BaseShaderRegister                 = 0; // t0
            srvRangeVB.RegisterSpace                      = 0;
            srvRangeVB.Flags                              = D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE;
            srvRangeVB.OffsetInDescriptorsFromTableStart  = D3D12_DESCRIPTOR_RANGE_OFFSET_APPEND;

            // テクスチャ配列用のディスクリプタレンジ (t1)
            // DESCRIPTORS_VOLATILE : 無制限の範囲の中にまだテクスチャを入れていない枠があるため (1.0 では既定でこの扱い)
            // DATA_STATIC_WHILE_SET_AT_EXECUTE : テクスチャの中身は描画中に変わらない
            D3D12_DESCRIPTOR_RANGE1 srvRangeTex           = {};
            srvRangeTex.RangeType                         = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
            srvRangeTex.NumDescriptors                    = UINT_MAX; // UINT_MAX(-1) で無制限(Unbounded)配列を指定
            srvRangeTex.BaseShaderRegister                = 0;  // t0, space1 (上限の無い範囲なので他の SRV と空間を分ける。以前は t1)
            srvRangeTex.RegisterSpace                     = 1;
            srvRangeTex.Flags                             = D3D12_DESCRIPTOR_RANGE_FLAG_DESCRIPTORS_VOLATILE |
                                                            D3D12_DESCRIPTOR_RANGE_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            srvRangeTex.OffsetInDescriptorsFromTableStart = D3D12_DESCRIPTOR_RANGE_OFFSET_APPEND;

            // 同じテクスチャ配列を MSAA のテクスチャ (Texture2DMS) としても読めるようにする (t0, space2)
            //   範囲は重ねてよい (OffsetInDescriptorsFromTableStart = 0 で同じ場所を指す)。
            //   MSAA の深度を 1 サンプルの深度へ解決するシェーダー (PSResolveDepth) が使う
            //   (Texture2D の配列から MSAA のテクスチャは読めない。種類の違う SRV を同じ添え字で読むため)
            //   t0, space3 : 同じ配列を Texture2DArray<float> として読む (カスケードのシャドーマップを比較サンプラー (SampleCmp) で読むため)
            //                (S1 は Texture2D<float> だった。シャドーマップの SRV を配列にした)
            //   t0, space4 : 同じ配列を Texture3D として読む (SH2 : 自分のシェーダーの 3D テクスチャ。雲のノイズなど)
            D3D12_DESCRIPTOR_RANGE1 texRanges[4]           = { srvRangeTex, srvRangeTex, srvRangeTex, srvRangeTex };
            texRanges[0].OffsetInDescriptorsFromTableStart = 0;
            texRanges[1].NumDescriptors                    = MSAA_TEXTURE_COUNT;
            texRanges[1].RegisterSpace                     = 2;
            texRanges[1].OffsetInDescriptorsFromTableStart = 0;
            texRanges[2].NumDescriptors                    = MSAA_TEXTURE_COUNT;
            texRanges[2].RegisterSpace                     = 3;
            texRanges[2].OffsetInDescriptorsFromTableStart = 0;
            texRanges[3].NumDescriptors                    = MSAA_TEXTURE_COUNT;
            texRanges[3].RegisterSpace                     = 4;
            texRanges[3].OffsetInDescriptorsFromTableStart = 0;

            // パラメータの設定 (番号は Pipeline.h の RootParameterIndex を参照)
            D3D12_ROOT_PARAMETER1 rootParams[ROOT_PARAM_COUNT] = {};

            // [0]: メガVBのSRV (t0) - Descriptor Table
            auto& vbTable = rootParams[ROOT_PARAM_VERTEX_BUFFER_TABLE];
            vbTable.ParameterType                          = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
            vbTable.DescriptorTable.NumDescriptorRanges    = 1;
            vbTable.DescriptorTable.pDescriptorRanges      = &srvRangeVB;
            vbTable.ShaderVisibility                       = D3D12_SHADER_VISIBILITY_VERTEX;

            // [1]: Global定数バッファ (b0) - Root CBV
            //      フレームごとの領域に描画前に書き込み、描画中は変えないので DATA_STATIC_WHILE_SET_AT_EXECUTE
            auto& globalCbv = rootParams[ROOT_PARAM_GLOBAL_CBV];
            globalCbv.ParameterType                        = D3D12_ROOT_PARAMETER_TYPE_CBV;
            globalCbv.Descriptor.ShaderRegister            = 0;
            globalCbv.Descriptor.RegisterSpace             = 0;
            globalCbv.Descriptor.Flags                     = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            globalCbv.ShaderVisibility                     = D3D12_SHADER_VISIBILITY_ALL;   // ライティング (ピクセル) もカメラの位置などを読む

            // [2]: 描画ごとのデータ (t1) - Root SRV (StructuredBuffer<DrawData>)
            //      描画リストが変わった時だけ描画前にコピーで書き換える
            //      (以前の [0] 頂点オフセットのルート定数の代わり)
            auto& drawData = rootParams[ROOT_PARAM_DRAW_DATA_SRV];
            drawData.ParameterType                         = D3D12_ROOT_PARAMETER_TYPE_SRV;
            drawData.Descriptor.ShaderRegister             = 1;
            drawData.Descriptor.RegisterSpace              = 0;
            drawData.Descriptor.Flags                      = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            drawData.ShaderVisibility                      = D3D12_SHADER_VISIBILITY_VERTEX;

            // [3]: オブジェクトごとのデータ (t2) - Root SRV (StructuredBuffer<ObjectData>)
            //      このフレームの領域の先頭を 1 回だけ設定し、DrawData.ObjectIndex で引く
            //      (以前は描画ごとに Root CBV でオブジェクトの位置を指していた)
            auto& objectData = rootParams[ROOT_PARAM_OBJECT_DATA_SRV];
            objectData.ParameterType                       = D3D12_ROOT_PARAMETER_TYPE_SRV;
            objectData.Descriptor.ShaderRegister           = 2;
            objectData.Descriptor.RegisterSpace            = 0;
            objectData.Descriptor.Flags                    = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            // (自分のシェーダー (SH2) はワールド行列を g_CustomData で受け取るので、ここは VERTEX のまま。
            //  ALL にすると、ここに付け替えるパーティクルのバッファも PIXEL_SHADER_RESOURCE の状態が要る)
            objectData.ShaderVisibility                    = D3D12_SHADER_VISIBILITY_VERTEX;

            // [4]: テクスチャ配列のSRV (t1) - Descriptor Table
            auto& texTable = rootParams[ROOT_PARAM_TEXTURE_TABLE];
            texTable.ParameterType                         = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
            texTable.DescriptorTable.NumDescriptorRanges   = _countof(texRanges);   // 以前は 1 (Texture2D の配列だけ)
            texTable.DescriptorTable.pDescriptorRanges     = texRanges;
            texTable.ShaderVisibility                      = D3D12_SHADER_VISIBILITY_PIXEL; // テクスチャはピクセルシェーダーで読む

            // [5]: マテリアル (t3) - Root SRV (StructuredBuffer<MaterialData>)
            //      テクスチャの番号・色・ブレンドの方法。DrawData.MaterialIndex で引く (以前はオブジェクトがテクスチャを持っていた)
            auto& materialData = rootParams[ROOT_PARAM_MATERIAL_SRV];
            materialData.ParameterType                     = D3D12_ROOT_PARAMETER_TYPE_SRV;
            materialData.Descriptor.ShaderRegister         = 3;
            materialData.Descriptor.RegisterSpace          = 0;
            materialData.Descriptor.Flags                  = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            materialData.ShaderVisibility                  = D3D12_SHADER_VISIBILITY_PIXEL;   // ピクセルシェーダーが引く (以前は頂点シェーダーが読んで値を渡していた)

            // [6]: ライト (t4) - Root SRV (StructuredBuffer<LightData>)。ピクセルシェーダーが全部のライトを回す
            auto& lightData = rootParams[ROOT_PARAM_LIGHT_SRV];
            lightData.ParameterType                        = D3D12_ROOT_PARAMETER_TYPE_SRV;
            lightData.Descriptor.ShaderRegister            = 4;
            lightData.Descriptor.RegisterSpace             = 0;
            lightData.Descriptor.Flags                     = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            lightData.ShaderVisibility                     = D3D12_SHADER_VISIBILITY_PIXEL;

            // [7]: パスごとの値 (b1) - ルート定数 16 個
            //      全画面のシェーダー : [0〜7] 読むテクスチャの番号 (g_Textures の添え字) / [8〜15] 値 (float)
            //      (レンダーターゲットもテクスチャと同じ配列に入れてあるので、番号だけで読める。ディスクリプタの並べ直しが要らない)
            auto& passConstants = rootParams[ROOT_PARAM_PASS_CONSTANTS];
            passConstants.ParameterType                    = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
            passConstants.Constants.ShaderRegister         = 1;
            passConstants.Constants.RegisterSpace          = 0;
            passConstants.Constants.Num32BitValues         = PASS_CONSTANT_COUNT;
            passConstants.ShaderVisibility                 = D3D12_SHADER_VISIBILITY_ALL;

            // [8]: 自分のシェーダーのパラメーター (t5) - Root SRV (StructuredBuffer<float4>。SH2)
            //      DrawCustom の前に、そのフレームの UPLOAD の領域に書いてから設定する。マテリアルの値の先頭はルート定数 (g_Inputs[0].x) で渡す
            auto& customData = rootParams[ROOT_PARAM_CUSTOM_DATA_SRV];
            customData.ParameterType                       = D3D12_ROOT_PARAMETER_TYPE_SRV;
            customData.Descriptor.ShaderRegister           = 5;
            customData.Descriptor.RegisterSpace            = 0;
            customData.Descriptor.Flags                    = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            customData.ShaderVisibility                    = D3D12_SHADER_VISIBILITY_PIXEL;

            // [9]: v2.2 クラスター (t6) - Root SRV (StructuredBuffer<uint>)。段ごとの (先頭 | 数 << 20) とライトの番号の並び
            //      ピクセルシェーダーが自分の段の一覧だけを回す (Buffer::WriteClusters がフレームの始めに VRAM へ写す)
            auto& clusterData = rootParams[ROOT_PARAM_CLUSTER_SRV];
            clusterData.ParameterType                      = D3D12_ROOT_PARAMETER_TYPE_SRV;
            clusterData.Descriptor.ShaderRegister          = 6;
            clusterData.Descriptor.RegisterSpace           = 0;
            clusterData.Descriptor.Flags                   = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            clusterData.ShaderVisibility                   = D3D12_SHADER_VISIBILITY_PIXEL;

            // 静的サンプラーの設定 (s0)
            D3D12_STATIC_SAMPLER_DESC samplerDesc = {};
            samplerDesc.Filter                    = D3D12_FILTER_MIN_MAG_MIP_LINEAR; // ミップマップ間も線形補間 (トライリニア)
            samplerDesc.AddressU                  = D3D12_TEXTURE_ADDRESS_MODE_WRAP;
            samplerDesc.AddressV                  = D3D12_TEXTURE_ADDRESS_MODE_WRAP;
            samplerDesc.AddressW                  = D3D12_TEXTURE_ADDRESS_MODE_WRAP;
            samplerDesc.MipLODBias                = 0;
            samplerDesc.MaxAnisotropy             = 0;
            samplerDesc.ComparisonFunc            = D3D12_COMPARISON_FUNC_NEVER;
            samplerDesc.BorderColor               = D3D12_STATIC_BORDER_COLOR_TRANSPARENT_BLACK;
            samplerDesc.MinLOD                    = 0.0f;
            samplerDesc.MaxLOD                    = D3D12_FLOAT32_MAX;
            samplerDesc.ShaderRegister            = 0; // s0
            samplerDesc.RegisterSpace             = 0;
            samplerDesc.ShaderVisibility          = D3D12_SHADER_VISIBILITY_PIXEL;

            // s1 : 点 (補間しない)・端で止める … G-Buffer / 深度 を 1 ピクセルずつ読む
            // s2 : 線形・端で止める           … 全画面の縮小 / 拡大 (ポストエフェクト)
            // s3 : 比較・線形・外は白 (影の PCF。深度を比べた結果を 2x2 で補間する。シャドーマップの外は「影なし」)
            D3D12_STATIC_SAMPLER_DESC samplers[4] = { samplerDesc, samplerDesc, samplerDesc, samplerDesc };
            samplers[1].Filter         = D3D12_FILTER_MIN_MAG_MIP_POINT;
            samplers[1].AddressU       = samplers[1].AddressV = samplers[1].AddressW = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
            samplers[1].ShaderRegister = 1;
            samplers[2].Filter         = D3D12_FILTER_MIN_MAG_MIP_LINEAR;
            samplers[2].AddressU       = samplers[2].AddressV = samplers[2].AddressW = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
            samplers[2].ShaderRegister = 2;
            samplers[3].Filter         = D3D12_FILTER_COMPARISON_MIN_MAG_LINEAR_MIP_POINT;
            samplers[3].AddressU       = samplers[3].AddressV = samplers[3].AddressW = D3D12_TEXTURE_ADDRESS_MODE_BORDER;
            samplers[3].BorderColor    = D3D12_STATIC_BORDER_COLOR_OPAQUE_WHITE;
            samplers[3].ComparisonFunc = D3D12_COMPARISON_FUNC_LESS_EQUAL;   // 自分の深度 <= シャドーマップ なら光が当たる
            samplers[3].ShaderRegister = 3;

            D3D12_VERSIONED_ROOT_SIGNATURE_DESC rootSigDesc = {};
            rootSigDesc.Version                       = D3D_ROOT_SIGNATURE_VERSION_1_1;
            rootSigDesc.Desc_1_1.NumParameters        = ROOT_PARAM_COUNT;
            rootSigDesc.Desc_1_1.pParameters          = rootParams;
            rootSigDesc.Desc_1_1.NumStaticSamplers    = _countof(samplers);
            rootSigDesc.Desc_1_1.pStaticSamplers      = samplers;
            // 使わないシェーダーステージからのアクセスを禁止すると、ドライバーが少し最適化できる
            // 入力レイアウトは DRAWID (描画番号) の 1 つだけ使うので ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT が必要
            rootSigDesc.Desc_1_1.Flags                = D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT |
                                                        D3D12_ROOT_SIGNATURE_FLAG_DENY_HULL_SHADER_ROOT_ACCESS |
                                                        D3D12_ROOT_SIGNATURE_FLAG_DENY_DOMAIN_SHADER_ROOT_ACCESS |
                                                        D3D12_ROOT_SIGNATURE_FLAG_DENY_GEOMETRY_SHADER_ROOT_ACCESS;

            _rootSignature = std::make_unique<DirectX12::RootSignature>();
            const HRESULT hr = _rootSignature->Create(device->GetDevice()->GetDevice(), rootSigDesc);
            if (FAILED(hr))
            {
                Core::Logger::Log("[Pipeline] Failed create root signature.");
                return RHI_FAILED_CREATE_ANY_OBJECT;
            }
            return RHI_SUCCEEDED;
        }

        RHI_RESULT Pipeline::makePipeline(Device* device)
        {
            // ==============================================================
            // シーンのシェーダーをコンパイルし (DXC / FXC。ShaderCache/ にあれば読むだけ)、既定の PSO を作る
            // PSO は描画先の形式ごとに要るので、C# の描画パスが使う組み合わせを初めて使う時に作る (GetScenePso)
            // 以前は「バックバッファに描く」PSO を不透明 / 半透明の 2 つだけ持っていた
            // ==============================================================
            _sceneShaders = std::make_unique<SceneShaders>();
            auto& shaders = *_sceneShaders;
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "VSMain",         Shader::Stage::Vertex, shaders.Vs))             return RHI_FAILED_COMPILED_SHADER;
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSForward",      Shader::Stage::Pixel,  shaders.PsForward))      return RHI_FAILED_COMPILED_SHADER;
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSForwardAlpha", Shader::Stage::Pixel,  shaders.PsForwardAlpha)) return RHI_FAILED_COMPILED_SHADER;
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSGBuffer",      Shader::Stage::Pixel,  shaders.PsGBuffer))      return RHI_FAILED_COMPILED_SHADER;
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSForwardSplit", Shader::Stage::Pixel,  shaders.PsForwardSplit)) return RHI_FAILED_COMPILED_SHADER;
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSForwardAlphaSplit", Shader::Stage::Pixel, shaders.PsForwardAlphaSplit)) return RHI_FAILED_COMPILED_SHADER;
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSShadowAlpha", Shader::Stage::Pixel, shaders.PsShadowAlpha)) return RHI_FAILED_COMPILED_SHADER;
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSOverdraw",    Shader::Stage::Pixel, shaders.PsOverdraw))    return RHI_FAILED_COMPILED_SHADER;   // v2.2
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSOutlineMask", Shader::Stage::Pixel, shaders.PsOutlineMask)) return RHI_FAILED_COMPILED_SHADER;   // v2.7
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "VSOutline",     Shader::Stage::Vertex, shaders.VsOutline))    return RHI_FAILED_COMPILED_SHADER;   // v7.3
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "VSClusters",    Shader::Stage::Vertex, shaders.VsClusters))   return RHI_FAILED_COMPILED_SHADER;   // v7.8 ST5
            if (!_shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSClusters",    Shader::Stage::Pixel,  shaders.PsClusters))   return RHI_FAILED_COMPILED_SHADER;

            // 既定の PSO (Forward / 不透明 / HDR + 深度)。コマンドリストのリセットに使い、PSO キャッシュも温める
            const DXGI_FORMAT hdr = HDR_FORMAT;
            ID3D12PipelineState* pso = GetScenePso(static_cast<uint32_t>(RHI::ScenePass::Forward), PIPELINE_OPAQUE, &hdr, 1, CommandContext::DEPTH_FORMAT, 1);
            if (!pso)
            {
                Core::Logger::Log("[Pipeline] Failed create pipeline state.");
                return RHI_FAILED_CREATE_ANY_OBJECT;
            }
            Microsoft::WRL::ComPtr<ID3D12PipelineState> defaultPso(pso);
            _pipelineState = std::make_unique<RHI::DirectX12::PipelineState>();
            _pipelineState->Attach(defaultPso);

            // プロファイラー / ログ用の説明
            const bool shaderCached = shaders.Vs.FromCache && shaders.PsForward.FromCache && shaders.PsGBuffer.FromCache;
            _description = std::string(_shaderCompiler->GetBackendName()) + " / SM " + _shaderCompiler->GetShaderModel() +
                           " / shader " + (shaderCached ? "from cache" : "compiled");
            Core::Logger::Log(("[Pipeline] " + _description).c_str());
            return RHI_SUCCEEDED;
        }

        namespace
        {
            // シーン / 全画面に共通の設定 (塗りつぶし・カリングなし・深度あり・ブレンドなし)
            D3D12_GRAPHICS_PIPELINE_STATE_DESC makeBaseDesc(ID3D12RootSignature* rootSignature)
            {
                D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = {};
                desc.pRootSignature = rootSignature;

                // 既定はカリングしない (全画面の三角形など)。シーンの不透明な物は GetScenePso で裏面カリングにする
                // (以前はここに「BACK にすると速くなる」の TODO があり、シーンも全部両面で描いていた)
                desc.RasterizerState.FillMode              = D3D12_FILL_MODE_SOLID;
                desc.RasterizerState.CullMode              = D3D12_CULL_MODE_NONE;
                desc.RasterizerState.FrontCounterClockwise = FALSE;   // 画面上で時計回りが表 (D3D の既定)。以前は TRUE (カリングしないので意味が無かった)
                desc.RasterizerState.DepthBias             = D3D12_DEFAULT_DEPTH_BIAS;
                desc.RasterizerState.DepthBiasClamp        = D3D12_DEFAULT_DEPTH_BIAS_CLAMP;
                desc.RasterizerState.SlopeScaledDepthBias  = D3D12_DEFAULT_SLOPE_SCALED_DEPTH_BIAS;
                desc.RasterizerState.DepthClipEnable       = TRUE;

                for (UINT i = 0; i < D3D12_SIMULTANEOUS_RENDER_TARGET_COUNT; ++i)
                {
                    desc.BlendState.RenderTarget[i] = {
                        FALSE, FALSE,
                        D3D12_BLEND_ONE, D3D12_BLEND_ZERO, D3D12_BLEND_OP_ADD,
                        D3D12_BLEND_ONE, D3D12_BLEND_ZERO, D3D12_BLEND_OP_ADD,
                        D3D12_LOGIC_OP_NOOP, D3D12_COLOR_WRITE_ENABLE_ALL };
                }

                // 深度 (以前は深度バッファが無く、奥の面が手前に描かれていた : 2-6)
                desc.DepthStencilState.DepthEnable    = TRUE;
                desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ALL;
                desc.DepthStencilState.DepthFunc      = D3D12_COMPARISON_FUNC_LESS;   // 手前 (値が小さい) ものが残る。クリア値は 1.0

                desc.SampleMask            = UINT_MAX;
                desc.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
                desc.SampleDesc.Count      = 1;
                return desc;
            }

            void setAlphaBlend(D3D12_RENDER_TARGET_BLEND_DESC& target)
            {
                // 色 = 自分 × α + 描いてある色 × (1 - α)
                target.BlendEnable    = TRUE;
                target.SrcBlend       = D3D12_BLEND_SRC_ALPHA;
                target.DestBlend      = D3D12_BLEND_INV_SRC_ALPHA;
                target.BlendOp        = D3D12_BLEND_OP_ADD;
                target.SrcBlendAlpha  = D3D12_BLEND_ONE;
                target.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
                target.BlendOpAlpha   = D3D12_BLEND_OP_ADD;
            }

            uint64_t hashFormats(uint64_t hash, const DXGI_FORMAT* formats, uint32_t count, DXGI_FORMAT dsv)
            {
                hash = fnv1a(&count, sizeof(count), hash);
                if (count > 0) hash = fnv1a(formats, sizeof(DXGI_FORMAT) * count, hash);
                return fnv1a(&dsv, sizeof(dsv), hash);
            }
        }

        bool Pipeline::ReloadShaders()
        {
            if (!_shaderCompiler) return false;
            bool ok = true;

            // シーン : 全部コンパイルできた時だけ差し替える
            auto scene = std::make_unique<SceneShaders>();
            const bool sceneOk =
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "VSMain",              Shader::Stage::Vertex, scene->Vs) &&
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSForward",           Shader::Stage::Pixel,  scene->PsForward) &&
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSForwardAlpha",      Shader::Stage::Pixel,  scene->PsForwardAlpha) &&
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSGBuffer",           Shader::Stage::Pixel,  scene->PsGBuffer) &&
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSForwardSplit",      Shader::Stage::Pixel,  scene->PsForwardSplit) &&
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSForwardAlphaSplit", Shader::Stage::Pixel,  scene->PsForwardAlphaSplit) &&
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSShadowAlpha",       Shader::Stage::Pixel,  scene->PsShadowAlpha) &&
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSOverdraw",          Shader::Stage::Pixel,  scene->PsOverdraw) &&   // v2.2
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSOutlineMask",       Shader::Stage::Pixel,  scene->PsOutlineMask) &&  // v2.7
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "VSOutline",           Shader::Stage::Vertex, scene->VsOutline) &&    // v7.3
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "VSClusters",          Shader::Stage::Vertex, scene->VsClusters) &&   // v7.8 ST5
                _shaderCompiler->Compile(DEFAULT_SHADER_PATH, "PSClusters",          Shader::Stage::Pixel,  scene->PsClusters);
            if (sceneOk) _sceneShaders = std::move(scene);
            else { Core::Logger::Log("[Pipeline] Scene shader has errors. Keep the previous one."); ok = false; }

            // 全画面 (番号は C# が持っているので、同じ場所で差し替える)
            for (auto& shader : _fullscreenShaders)
            {
                if (!shader) continue;
                Shader::CompiledShader vs, ps;
                if (_shaderCompiler->Compile(shader->Path, "VSFullscreen", Shader::Stage::Vertex, vs) &&
                    _shaderCompiler->Compile(shader->Path, shader->Entry, Shader::Stage::Pixel, ps))
                {
                    shader->Vs = std::move(vs);
                    shader->Ps = std::move(ps);
                }
                else
                {
                    Core::Logger::Log(L"[Pipeline] Fullscreen shader has errors. Keep the previous one.");
                    Core::Logger::Log(shader->Path.c_str());
                    ok = false;
                }
            }

            // 自分のシェーダー (SH2) : シーンのシェーダーを前に付けてコンパイルしているので、一緒にコンパイルし直す
            for (auto& custom : _customShaders)
            {
                if (!custom) continue;
                std::string error;
                CustomShader fresh;
                fresh.Version = custom->Version;
                if (compileCustomShader(custom->Source, fresh, error))
                {
                    custom->Ps        = std::move(fresh.Ps);
                    custom->PsOutline = std::move(fresh.PsOutline);   // v7.3
                    custom->Version   = fresh.Version;
                }
                else
                {
                    Core::Logger::Log("[Pipeline] Custom shader has errors after reload. Keep the previous one.");
                    ok = false;
                }
            }

            // 作った PSO を捨てる (次に使う時に新しいシェーダーで作る)。後から作る物も作り直させる
            _psoMap.clear();
            _debugLinePso.Reset();
            _debugLineFailed = false;
            _debugTriangleVs.clear();   // v2.2 : 次に使う時にコンパイルし直す
            _debugTrianglePs.clear();
            _debugWirePs.clear();
            _debugTriangleFailed = false;
            for (auto& pso : _previewPsos) pso.Reset();   // AN5
            _previewFailed = false;
            _uiPso.Reset();
            _uiFailed = false;
            _particleDrawShaders.reset();
            _particleDrawFailed = false;
            Core::Logger::Log(ok ? "[Pipeline] Shaders reloaded." : "[Pipeline] Shaders reloaded (with errors).");
            return ok;
        }

        ID3D12PipelineState* Pipeline::createPso(uint64_t key, const wchar_t* prefix, D3D12_GRAPHICS_PIPELINE_STATE_DESC& desc)
        {
            // PSO キャッシュの名前 : ルートシグネチャ・シェーダー・設定 (鍵) から作る (どれかが変われば別の PSO として作り直される)
            const uint64_t rootSignatureHash = _rootSignature->GetHash();
            uint64_t hash = fnv1a(&rootSignatureHash, sizeof(rootSignatureHash), key);
            hash = fnv1a(desc.VS.pShaderBytecode, desc.VS.BytecodeLength, hash);
            hash = fnv1a(desc.PS.pShaderBytecode, desc.PS.BytecodeLength, hash);
            hash = fnv1a(&desc.BlendState, sizeof(desc.BlendState), hash);
            hash = fnv1a(&desc.DepthStencilState, sizeof(desc.DepthStencilState), hash);
            // ラスタライザー (カリング) も名前に入れる。以前は入っておらず、裏面カリングを入れた時に
            // 前の両面の PSO と同じ名前になり、キャッシュの読み込みも保存も失敗していた (D3D12 の警告)
            hash = fnv1a(&desc.RasterizerState, sizeof(desc.RasterizerState), hash);
            wchar_t name[96] = {};
            swprintf_s(name, L"%s_%016llx", prefix, hash);

            Microsoft::WRL::ComPtr<ID3D12PipelineState> pso;
            if (FAILED(_pipelineCache->GetOrCreateGraphicsPipeline(name, desc, pso)))
            {
                Core::Logger::Log(L"[Pipeline] Failed create pipeline state.");
                Core::Logger::Log(name);
                return nullptr;
            }
            _psoMap[key] = pso;
            return pso.Get();
        }

        ID3D12PipelineState* Pipeline::GetScenePso(uint32_t scenePass, uint32_t group, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, DXGI_FORMAT dsvFormat, uint32_t sampleCount)
        {
            if (!_sceneShaders || rtvCount > RHI::MAX_PASS_COLOR_TARGETS) return nullptr;

            uint64_t key = fnv1a(&scenePass, sizeof(scenePass), 0x5CE7E0ull);
            key = fnv1a(&group, sizeof(group), key);
            key = fnv1a(&sampleCount, sizeof(sampleCount), key);
            key = hashFormats(key, rtvFormats, rtvCount, dsvFormat);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();

            const auto& shaders = *_sceneShaders;
            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = shaders.Vs.View();
            const bool gbuffer = scenePass == static_cast<uint32_t>(RHI::ScenePass::GBuffer);
            const bool split   = scenePass == static_cast<uint32_t>(RHI::ScenePass::ForwardSplitAmbient);
            const bool shadow  = scenePass == static_cast<uint32_t>(RHI::ScenePass::Shadow);
            const bool overdraw = scenePass == static_cast<uint32_t>(RHI::ScenePass::Overdraw);   // v2.2
            const bool mask     = scenePass == static_cast<uint32_t>(RHI::ScenePass::Mask);       // v2.7
            const bool clusters = scenePass == static_cast<uint32_t>(RHI::ScenePass::Clusters);   // v7.8 ST5
            // 裏面カリング : 片面の不透明な物だけ (ピクセルシェーダーの実行が減る。見本のシーンで GPU 時間 -16%)
            //   面の向き : ローダーの頂点の並びは、カメラから見て時計回りが表 (OBJ / PMX とも。確認済み)
            //   両面の物 / 半透明 (描く順番を崩せないので両面のまま) はカリングしない
            if (group == PIPELINE_OPAQUE) desc.RasterizerState.CullMode = D3D12_CULL_MODE_BACK;

            // 半透明は遮蔽を掛けない。環境光を分けて描く時 (split) は、環境光の RT を覆った分だけ減らす
            if (group == PIPELINE_ALPHA_BLEND) desc.PS = split ? shaders.PsForwardAlphaSplit.View() : shaders.PsForwardAlpha.View();
            else if (gbuffer)                  desc.PS = shaders.PsGBuffer.View();
            else if (split)                    desc.PS = shaders.PsForwardSplit.View();
            else                               desc.PS = shaders.PsForward.View();

            if (shadow)
            {
                // シャドーマップ : 深度だけ。不透明はピクセルシェーダー無し、半透明は透明な所を捨てる (アルファテスト)
                //   両面とも描く (薄い物 / 両面の材質も影を落とす。裏面カリングの向きに関係しない)
                //   傾いた面ほど深度をずらして、自分の影が縞になる (シャドーアクネ) のを抑える (残りは読む側の法線オフセット)
                desc.PS = group == PIPELINE_ALPHA_BLEND ? shaders.PsShadowAlpha.View() : D3D12_SHADER_BYTECODE{};
                desc.RasterizerState.CullMode             = D3D12_CULL_MODE_NONE;
                desc.RasterizerState.SlopeScaledDepthBias = SHADOW_SLOPE_BIAS;
                desc.RasterizerState.DepthBiasClamp       = 0.0f;
            }

            // 頂点はシェーダーがメガ頂点バッファから読む (Programmable Vertex Fetch) ので、頂点の入力は無い。
            // 入力アセンブラに読ませるのは、描画番号 (DRAWID) のインスタンス単位の入力 1 つだけ。
            //   中身は 0, 1, 2, ... を並べただけのバッファで、各描画の StartInstanceLocation = 描画番号 にしておくと
            //   その番号から読み始めるので、シェーダーが「自分が何番目の描画か」を知れる
            //   (SV_InstanceID には StartInstanceLocation が加算されないため、この方法を使う)
            static const D3D12_INPUT_ELEMENT_DESC inputElements[] = {
                { "DRAWID", 0, DXGI_FORMAT_R32_UINT, 0, 0, D3D12_INPUT_CLASSIFICATION_PER_INSTANCE_DATA, 1 },
            };
            desc.InputLayout = { inputElements, _countof(inputElements) };

            // 半透明 : アルファブレンド。深度は書く (MMD と同じ。完全に透明な所はピクセルシェーダーで捨てる)
            if (group == PIPELINE_ALPHA_BLEND && !shadow) setAlphaBlend(desc.BlendState.RenderTarget[0]);
            if (group == PIPELINE_ALPHA_BLEND && split)
            {
                // RT1 (環境光) : 0 × 自分 + 描いてある環境光 × (1 - α) = 半透明に覆われた分だけ減らす
                desc.BlendState.IndependentBlendEnable = TRUE;
                auto& ambient = desc.BlendState.RenderTarget[1];
                ambient.BlendEnable = TRUE;
                ambient.SrcBlend    = D3D12_BLEND_ZERO;
                ambient.DestBlend   = D3D12_BLEND_INV_SRC_ALPHA;
                ambient.BlendOp     = D3D12_BLEND_OP_ADD;
            }

            if (overdraw)
            {
                // v2.2 : 重なりを数える (エディターの DrawMap)。深度を見ず書かず、1 を加算する (隠れた面も数える)
                //   不透明の片面は裏面カリングのまま (実際の描画と同じく、裏面はピクセルシェーダーが走らない)
                desc.PS = shaders.PsOverdraw.View();
                auto& rt = desc.BlendState.RenderTarget[0];
                rt.BlendEnable = TRUE;
                rt.SrcBlend = rt.DestBlend = D3D12_BLEND_ONE;
                rt.BlendOp  = D3D12_BLEND_OP_ADD;
                rt.SrcBlendAlpha = rt.DestBlendAlpha = D3D12_BLEND_ONE;
                rt.BlendOpAlpha  = D3D12_BLEND_OP_ADD;
                desc.DepthStencilState.DepthEnable    = FALSE;
                desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
            }

            if (mask)
            {
                // v2.7 : アウトラインの印。ブレンドしない (半透明も印を上書き)。深度はシェーダーが比べる (描画先に深度を付けない)
                desc.PS = shaders.PsOutlineMask.View();
                desc.BlendState.RenderTarget[0].BlendEnable = FALSE;
                desc.DepthStencilState.DepthEnable    = FALSE;
                desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
            }

            if (clusters)
            {
                // v7.8 ST5 : 塊ごとの色。半透明も不透明として塗る (ブレンドしない)
                desc.VS = shaders.VsClusters.View();
                desc.PS = shaders.PsClusters.View();
                desc.BlendState.RenderTarget[0].BlendEnable = FALSE;
            }

            desc.NumRenderTargets = rtvCount;
            for (uint32_t i = 0; i < rtvCount; ++i) desc.RTVFormats[i] = rtvFormats[i];
            desc.DSVFormat = dsvFormat;
            if (dsvFormat == DXGI_FORMAT_UNKNOWN) desc.DepthStencilState.DepthEnable = FALSE;
            // MSAA : 描画先 (色と深度) と同じサンプル数。ピクセルシェーダーは 1 ピクセル 1 回のまま (縁のサンプルだけ増える)
            desc.SampleDesc.Count = (std::max)(1u, sampleCount);

            return createPso(key, shadow ? L"SceneShadow" : gbuffer ? L"SceneGBuffer" : overdraw ? L"SceneOverdraw" : mask ? L"SceneOutlineMask" : clusters ? L"SceneClusters" : L"SceneForward", desc);
        }

        // ==============================================================
        // 自分のシェーダー (SH2)
        // ==============================================================

        bool Pipeline::compileCustomShader(const std::string& source, CustomShader& shader, std::string& error)
        {
            if (!_shaderCompiler) { error = "Pipeline is not initialized"; return false; }
            // シーンのシェーダーのソースを前に付ける (構造体 / バインド / ライティングの関数を使えるように)
            // 毎回ファイルから読む (シーンのシェーダーを書き換えて読み直した時も合うように)
            std::ifstream file(DEFAULT_SHADER_PATH, std::ios::binary);
            if (!file) { error = "Scene shader (hlslTemplate.shader) not found"; return false; }
            std::string full((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
            full += "\n";
            full += source;
            Shader::CompiledShader ps;
            if (!_shaderCompiler->CompileSource(full, L"CustomShader", "PSCustom", Shader::Stage::Pixel, ps, &error)) return false;
            // v7.3 (TS4) : 輪郭線 (@outline) のピクセルシェーダー。C# が書いた時だけ入り口がある
            Shader::CompiledShader outline;
            if (source.find("PSCustomOutline(") != std::string::npos &&
                !_shaderCompiler->CompileSource(full, L"CustomShaderOutline", "PSCustomOutline", Shader::Stage::Pixel, outline, &error)) return false;
            shader.Ps = std::move(ps);
            shader.PsOutline = std::move(outline);
            shader.Source = source;
            shader.Version++;
            return true;
        }

        uint32_t Pipeline::CreateCustomShader(const std::string& source, const RHI::CustomShaderSettings& settings, std::string& error)
        {
            auto shader = std::make_unique<CustomShader>();
            shader->Settings = settings;
            if (!compileCustomShader(source, *shader, error)) return 0;
            for (size_t i = 0; i < _customShaders.size(); ++i)
            {
                if (_customShaders[i]) continue;
                _customShaders[i] = std::move(shader);
                return static_cast<uint32_t>(i + 1);
            }
            _customShaders.push_back(std::move(shader));
            return static_cast<uint32_t>(_customShaders.size());
        }

        bool Pipeline::UpdateCustomShader(uint32_t shader, const std::string& source, const RHI::CustomShaderSettings& settings, std::string& error)
        {
            if (shader == 0 || shader > _customShaders.size() || !_customShaders[shader - 1]) { error = "Unknown custom shader"; return false; }
            CustomShader& target = *_customShaders[shader - 1];
            CustomShader fresh;
            fresh.Version = target.Version;
            if (!compileCustomShader(source, fresh, error)) return false;   // 失敗したら前の物のまま
            target.Ps        = std::move(fresh.Ps);
            target.PsOutline = std::move(fresh.PsOutline);   // v7.3
            target.Source    = std::move(fresh.Source);
            target.Settings = settings;
            target.Version  = fresh.Version;
            return true;
        }

        void Pipeline::DestroyCustomShader(uint32_t shader)
        {
            if (shader == 0 || shader > _customShaders.size()) return;
            // PSO は _psoMap に残る (鍵に番号と版が入る。番号を使い回すと版が 1 から数え直すので、ここで古い PSO を消す)
            _customShaders[shader - 1].reset();
            _psoMap.clear();
        }

        // ==============================================================
        // v8.5 : 変換だけする (ディスクのキャッシュに置く)
        //   メンバーは _shaderCompiler しか触らないので、別のスレッドから呼んでよい (DXC は中で 1 つずつ)
        // ==============================================================
        bool Pipeline::PrecompileShader(uint32_t kind, const std::string& source, const std::string& name, const std::string& entry, std::string& files, std::string& error)
        {
            if (!_shaderCompiler) { error = "Pipeline is not initialized"; return false; }
            auto add = [&files](const Shader::CompiledShader& shader)
            {
                files.append(shader.CachePath.begin(), shader.CachePath.end());   // ASCII だけ
                files += '\n';
            };
            auto fromSource = [&](const std::string& text, const std::wstring& label, const char* function, Shader::Stage stage)
            {
                Shader::CompiledShader compiled;
                if (!_shaderCompiler->CompileSource(text, label, function, stage, compiled, &error)) return false;
                add(compiled);
                return true;
            };
            auto fromFile = [&](const wchar_t* path, const char* function, Shader::Stage stage)
            {
                Shader::CompiledShader compiled;
                if (!_shaderCompiler->Compile(path, function, stage, compiled)) { error = std::string("Failed to compile ") + function; return false; }
                add(compiled);
                return true;
            };
            switch (kind)
            {
            case RHI::SHADER_PRECOMPILE_CUSTOM:
            {
                // compileCustomShader と同じソース
                std::ifstream file(DEFAULT_SHADER_PATH, std::ios::binary);
                if (!file) { error = "Scene shader (hlslTemplate.shader) not found"; return false; }
                std::string full((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
                full += "\n";
                full += source;
                return fromSource(full, L"CustomShader", "PSCustom", Shader::Stage::Pixel) &&
                       (source.find("PSCustomOutline(") == std::string::npos || fromSource(full, L"CustomShaderOutline", "PSCustomOutline", Shader::Stage::Pixel));
            }
            case RHI::SHADER_PRECOMPILE_FULLSCREEN:
            {
                // CreateFullscreenShaderSource と同じ
                const std::wstring label = name.empty() ? L"PostEffect" : std::wstring(name.begin(), name.end());
                return fromSource(source, label, "VSFullscreen", Shader::Stage::Vertex) && fromSource(source, label, entry.c_str(), Shader::Stage::Pixel);
            }
            case RHI::SHADER_PRECOMPILE_VFX:
            {
                // 粒の描き方ごとのシェーダー (Get...Pso が初めて描く時に使う物)
                const std::string scene = vfxSceneSource(nullptr);
                if (scene.empty()) { error = "VFX shader (vfxDraw.shader) not found"; return false; }
                return fromSource(scene, L"VfxScene", "VSVfx",        Shader::Stage::Vertex) &&
                       fromSource(scene, L"VfxScene", "VSVfxRibbon",  Shader::Stage::Vertex) &&
                       fromSource(scene, L"VfxScene", "VSVfxMesh",    Shader::Stage::Vertex) &&
                       fromSource(scene, L"VfxScene", "PSVfxLit",     Shader::Stage::Pixel) &&
                       fromSource(scene, L"VfxScene", "PSVfxMeshLit", Shader::Stage::Pixel) &&
                       fromFile(VFX_DRAW_SHADER_PATH, "VSVfx",        Shader::Stage::Vertex) &&
                       fromFile(VFX_DRAW_SHADER_PATH, "VSVfxRibbon",  Shader::Stage::Vertex) &&
                       fromFile(VFX_DRAW_SHADER_PATH, "PSVfx",        Shader::Stage::Pixel) &&
                       fromFile(VFX_DRAW_SHADER_PATH, "PSVfxDistort", Shader::Stage::Pixel) &&
                       fromFile(PARTICLE_DRAW_SHADER_PATH, "VSParticle", Shader::Stage::Vertex) &&
                       fromFile(PARTICLE_DRAW_SHADER_PATH, "PSParticle", Shader::Stage::Pixel);
            }
            case RHI::SHADER_PRECOMPILE_VFX_CUSTOM:
            {
                // 自分のシェーダーの粒 (GetVfxCustomPso と同じソース)
                const std::string scene = vfxSceneSource(&source);
                if (scene.empty()) { error = "VFX shader (vfxDraw.shader) not found"; return false; }
                return fromSource(scene, L"VfxScene", "VSVfx",       Shader::Stage::Vertex) &&
                       fromSource(scene, L"VfxScene", "VSVfxRibbon", Shader::Stage::Vertex) &&
                       fromSource(scene, L"VfxScene", "PSVfxCustom", Shader::Stage::Pixel);
            }
            default:
                error = "Unknown kind";
                return false;
            }
        }

        const RHI::CustomShaderSettings* Pipeline::GetCustomShaderSettings(uint32_t shader)const
        {
            if (shader == 0 || shader > _customShaders.size() || !_customShaders[shader - 1]) return nullptr;
            return &_customShaders[shader - 1]->Settings;
        }

        ID3D12PipelineState* Pipeline::GetCustomPso(uint32_t shader, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, DXGI_FORMAT dsvFormat, uint32_t sampleCount)
        {
            if (!_sceneShaders || shader == 0 || shader > _customShaders.size() || !_customShaders[shader - 1] ||
                rtvCount == 0 || rtvCount > RHI::MAX_PASS_COLOR_TARGETS) return nullptr;
            const CustomShader& custom = *_customShaders[shader - 1];

            uint64_t key = fnv1a(&shader, sizeof(shader), 0xC057011ull);
            key = fnv1a(&custom.Version, sizeof(custom.Version), key);
            key = fnv1a(&custom.Settings, sizeof(custom.Settings), key);
            key = fnv1a(&sampleCount, sizeof(sampleCount), key);
            key = hashFormats(key, rtvFormats, rtvCount, dsvFormat);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();

            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = _sceneShaders->Vs.View();
            desc.PS = custom.Ps.View();
            static const D3D12_INPUT_ELEMENT_DESC inputElements[] = {
                { "DRAWID", 0, DXGI_FORMAT_R32_UINT, 0, 0, D3D12_INPUT_CLASSIFICATION_PER_INSTANCE_DATA, 1 },
            };
            desc.InputLayout = { inputElements, _countof(inputElements) };
            switch (custom.Settings.Cull)
            {
            case RHI::CustomCull::Back:  desc.RasterizerState.CullMode = D3D12_CULL_MODE_BACK;  break;
            case RHI::CustomCull::Front: desc.RasterizerState.CullMode = D3D12_CULL_MODE_FRONT; break;
            default:                     desc.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;  break;
            }
            auto& blend = desc.BlendState.RenderTarget[0];
            switch (custom.Settings.Blend)
            {
            case RHI::CustomBlend::Alpha:
                setAlphaBlend(blend);
                break;
            case RHI::CustomBlend::Additive:
                blend.BlendEnable = TRUE;
                blend.SrcBlend = D3D12_BLEND_SRC_ALPHA; blend.DestBlend = D3D12_BLEND_ONE; blend.BlendOp = D3D12_BLEND_OP_ADD;
                blend.SrcBlendAlpha = D3D12_BLEND_ZERO; blend.DestBlendAlpha = D3D12_BLEND_ONE; blend.BlendOpAlpha = D3D12_BLEND_OP_ADD;
                break;
            case RHI::CustomBlend::Premultiplied:
                blend.BlendEnable = TRUE;
                blend.SrcBlend = D3D12_BLEND_ONE; blend.DestBlend = D3D12_BLEND_INV_SRC_ALPHA; blend.BlendOp = D3D12_BLEND_OP_ADD;
                blend.SrcBlendAlpha = D3D12_BLEND_ONE; blend.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA; blend.BlendOpAlpha = D3D12_BLEND_OP_ADD;
                break;
            default:
                break;
            }
            // v8.3.1 : 2 枚目 (Forward + SSAO の環境光) は、覆った分だけ減らす。PSCustom が (0, 0, 0, α) を書く
            //   不透明 : 0 で上書き / アルファ・乗算済み : 描いてある環境光 × (1 - α) (シーンの半透明と同じ) / 加算 : 後ろを隠さないので触らない
            //   (以前は書かなかったので、隠した物の環境光が最後に足されて、手前の自分のシェーダーの物に透けて見えた)
            if (rtvCount > 1)
            {
                desc.BlendState.IndependentBlendEnable = TRUE;
                if (custom.Settings.Blend == RHI::CustomBlend::Additive) desc.BlendState.RenderTarget[1].RenderTargetWriteMask = 0;
                else if (custom.Settings.Blend != RHI::CustomBlend::Opaque)
                {
                    auto& ambient = desc.BlendState.RenderTarget[1];
                    ambient.BlendEnable = TRUE;
                    ambient.SrcBlend    = D3D12_BLEND_ZERO;
                    ambient.DestBlend   = D3D12_BLEND_INV_SRC_ALPHA;
                    ambient.BlendOp     = D3D12_BLEND_OP_ADD;
                }
            }
            for (uint32_t i = 2; i < rtvCount; ++i) desc.BlendState.RenderTarget[i].RenderTargetWriteMask = 0;
            if (!custom.Settings.DepthWrite) desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;

            desc.NumRenderTargets = rtvCount;
            for (uint32_t i = 0; i < rtvCount; ++i) desc.RTVFormats[i] = rtvFormats[i];
            desc.DSVFormat = dsvFormat;
            if (dsvFormat == DXGI_FORMAT_UNKNOWN) desc.DepthStencilState.DepthEnable = FALSE;
            desc.SampleDesc.Count = (std::max)(1u, sampleCount);
            return createPso(key, L"Custom", desc);
        }

        ID3D12PipelineState* Pipeline::GetCustomOutlinePso(uint32_t shader, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, DXGI_FORMAT dsvFormat, uint32_t sampleCount)
        {
            // ==============================================================
            // v7.3 (TS4) : 自分のシェーダーの輪郭線 (@outline)
            //   VSOutline (裏面を px で押し出す) + PSCustomOutline。表面を捨てる (cull front)、深度のテストをして書く、ブレンドしない
            //   2 枚目の描画先 (SSAO の環境光) は 0 で上書きする (自分のシェーダーの本体の不透明と同じ。v8.3.1)
            // ==============================================================
            if (!_sceneShaders || shader == 0 || shader > _customShaders.size() || !_customShaders[shader - 1] ||
                rtvCount == 0 || rtvCount > RHI::MAX_PASS_COLOR_TARGETS) return nullptr;
            const CustomShader& custom = *_customShaders[shader - 1];
            if (!custom.Settings.Outline || custom.PsOutline.Bytecode.empty() || _sceneShaders->VsOutline.Bytecode.empty()) return nullptr;

            uint64_t key = fnv1a(&shader, sizeof(shader), 0x0071114Eull);
            key = fnv1a(&custom.Version, sizeof(custom.Version), key);
            key = fnv1a(&sampleCount, sizeof(sampleCount), key);
            key = hashFormats(key, rtvFormats, rtvCount, dsvFormat);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();

            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = _sceneShaders->VsOutline.View();
            desc.PS = custom.PsOutline.View();
            static const D3D12_INPUT_ELEMENT_DESC inputElements[] = {
                { "DRAWID", 0, DXGI_FORMAT_R32_UINT, 0, 0, D3D12_INPUT_CLASSIFICATION_PER_INSTANCE_DATA, 1 },
            };
            desc.InputLayout = { inputElements, _countof(inputElements) };
            desc.RasterizerState.CullMode = D3D12_CULL_MODE_FRONT;
            for (uint32_t i = 2; i < rtvCount; ++i) desc.BlendState.RenderTarget[i].RenderTargetWriteMask = 0;
            if (rtvCount > 1) desc.BlendState.IndependentBlendEnable = TRUE;
            desc.NumRenderTargets = rtvCount;
            for (uint32_t i = 0; i < rtvCount; ++i) desc.RTVFormats[i] = rtvFormats[i];
            desc.DSVFormat = dsvFormat;
            if (dsvFormat == DXGI_FORMAT_UNKNOWN) desc.DepthStencilState.DepthEnable = FALSE;
            desc.SampleDesc.Count = (std::max)(1u, sampleCount);
            return createPso(key, L"CustomOutline", desc);
        }

        ID3D12PipelineState* Pipeline::GetFullscreenPso(uint32_t shader, uint32_t blend, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount)
        {
            if (shader >= _fullscreenShaders.size() || rtvCount > RHI::MAX_PASS_COLOR_TARGETS) return nullptr;

            blend &= RHI::FULLSCREEN_BLEND_MASK;   // v2.5 : 上の bit は値の塊の印 (PSO には関係ない)
            uint64_t key = fnv1a(&shader, sizeof(shader), 0xF0115C2Eull);
            key = fnv1a(&blend, sizeof(blend), key);
            key = fnv1a(&sampleCount, sizeof(sampleCount), key);
            key = hashFormats(key, rtvFormats, rtvCount, DXGI_FORMAT_UNKNOWN);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();

            // 全画面の三角形 1 枚 (頂点はシェーダーが SV_VertexID から作る)。深度は使わない
            const auto& fullscreen = *_fullscreenShaders[shader];
            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = fullscreen.Vs.View();
            desc.PS = fullscreen.Ps.View();
            desc.InputLayout = { nullptr, 0 };
            desc.DepthStencilState.DepthEnable    = FALSE;
            desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
            if (blend == 1)
            {
                // 加算 (光を足す)
                auto& target = desc.BlendState.RenderTarget[0];
                target.BlendEnable = TRUE;
                target.SrcBlend    = D3D12_BLEND_ONE;
                target.DestBlend   = D3D12_BLEND_ONE;
            }
            else if (blend == 2)
            {
                setAlphaBlend(desc.BlendState.RenderTarget[0]);
            }
            else if (blend == 3)
            {
                // 乗算済みアルファ (色 = 自分 + 描いてある色 × (1 - α))。縮小バッファに描いたパーティクルを重ねる
                auto& target = desc.BlendState.RenderTarget[0];
                target.BlendEnable    = TRUE;
                target.SrcBlend       = D3D12_BLEND_ONE;
                target.DestBlend      = D3D12_BLEND_INV_SRC_ALPHA;
                target.SrcBlendAlpha  = D3D12_BLEND_ONE;
                target.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
            }
            desc.NumRenderTargets = rtvCount;
            for (uint32_t i = 0; i < rtvCount; ++i) desc.RTVFormats[i] = rtvFormats[i];
            desc.DSVFormat = DXGI_FORMAT_UNKNOWN;
            desc.SampleDesc.Count = (std::max)(1u, sampleCount);   // MSAA の描画先に足す時 (Forward + SSAO の環境光)
            return createPso(key, L"Fullscreen", desc);
        }

        ID3D12PipelineState* Pipeline::GetDebugLinePso()
        {
            if (_debugLinePso) return _debugLinePso.Get();
            if (_debugLineFailed) return nullptr;
            Shader::CompiledShader vs, ps;
            if (!_shaderCompiler->Compile(DEBUG_SHADER_PATH, "VSDebugLine", Shader::Stage::Vertex, vs) ||
                !_shaderCompiler->Compile(DEBUG_SHADER_PATH, "PSDebugLine", Shader::Stage::Pixel, ps))
            {
                Core::Logger::Log("[Pipeline] Failed compile debug line shader.");
                _debugLineFailed = true;
                return nullptr;
            }
            static const D3D12_INPUT_ELEMENT_DESC inputElements[] = {
                { "POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 0,  D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
                { "COLOR",    0, DXGI_FORMAT_R8G8B8A8_UNORM,  0, 12, D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
            };
            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = vs.View();
            desc.PS = ps.View();
            desc.InputLayout = { inputElements, _countof(inputElements) };
            desc.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_LINE;
            desc.DepthStencilState.DepthEnable    = FALSE;
            desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
            setAlphaBlend(desc.BlendState.RenderTarget[0]);
            desc.NumRenderTargets = 1;
            desc.RTVFormats[0]    = DirectX12::SwapChain::FORMAT;
            desc.DSVFormat        = DXGI_FORMAT_UNKNOWN;
            ID3D12PipelineState* pso = createPso(fnv1a("DebugLine", 9, 0xDEB61Eull), L"DebugLine", desc);
            if (!pso) { _debugLineFailed = true; return nullptr; }
            _debugLinePso = pso;
            return pso;
        }

        // v2.2 : 確認用の塗りつぶしの三角形 (描画先の形式ごと)。深度があれば深度を見て書く。両面を描き、半透明はアルファブレンド
        //   wireframe : 辺だけ (FillMode = WIREFRAME)。陰を付けない PSDebugWire。塗りつぶしと重ねた時に埋もれないよう少し手前へずらす
        ID3D12PipelineState* Pipeline::GetDebugTrianglePso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, DXGI_FORMAT dsvFormat, uint32_t sampleCount, bool wireframe)
        {
            if (rtvCount == 0 || rtvCount > RHI::MAX_PASS_COLOR_TARGETS || _debugTriangleFailed) return nullptr;
            uint64_t key = fnv1a("DebugTriangle", 13, 0xDEB7A1ull);
            key = fnv1a(&sampleCount, sizeof(sampleCount), key);
            key = fnv1a(&wireframe, sizeof(wireframe), key);
            key = hashFormats(key, rtvFormats, rtvCount, dsvFormat);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();

            if (_debugTriangleVs.empty() || _debugTrianglePs.empty() || _debugWirePs.empty())
            {
                Shader::CompiledShader vs, ps, wire;
                if (!_shaderCompiler->Compile(DEBUG_SHADER_PATH, "VSDebugTriangle", Shader::Stage::Vertex, vs) ||
                    !_shaderCompiler->Compile(DEBUG_SHADER_PATH, "PSDebugTriangle", Shader::Stage::Pixel, ps) ||
                    !_shaderCompiler->Compile(DEBUG_SHADER_PATH, "PSDebugWire", Shader::Stage::Pixel, wire))
                {
                    Core::Logger::Log("[Pipeline] Failed compile debug triangle shader.");
                    _debugTriangleFailed = true;
                    return nullptr;
                }
                _debugTriangleVs = std::move(vs.Bytecode);
                _debugTrianglePs = std::move(ps.Bytecode);
                _debugWirePs     = std::move(wire.Bytecode);
            }
            static const D3D12_INPUT_ELEMENT_DESC inputElements[] = {
                { "POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 0,  D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
                { "COLOR",    0, DXGI_FORMAT_R8G8B8A8_UNORM,  0, 12, D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
            };
            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = { _debugTriangleVs.data(), _debugTriangleVs.size() };
            desc.PS = wireframe ? D3D12_SHADER_BYTECODE{ _debugWirePs.data(), _debugWirePs.size() } : D3D12_SHADER_BYTECODE{ _debugTrianglePs.data(), _debugTrianglePs.size() };
            desc.InputLayout = { inputElements, _countof(inputElements) };
            desc.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
            if (wireframe)
            {
                desc.RasterizerState.FillMode             = D3D12_FILL_MODE_WIREFRAME;
                desc.RasterizerState.DepthBias            = -200;      // 塗りつぶしと同じ深さの辺が埋もれないように少し手前へ (確認用の線の PSO と同じ)
                desc.RasterizerState.SlopeScaledDepthBias = -1.0f;
                desc.RasterizerState.DepthBiasClamp       = 0.0f;
                desc.DepthStencilState.DepthWriteMask     = D3D12_DEPTH_WRITE_MASK_ZERO;   // 辺は深度を書かない (塗りつぶしの深度で隠す)
            }
            setAlphaBlend(desc.BlendState.RenderTarget[0]);
            desc.NumRenderTargets = rtvCount;
            for (uint32_t i = 0; i < rtvCount; ++i) desc.RTVFormats[i] = rtvFormats[i];
            desc.DSVFormat = dsvFormat;
            if (dsvFormat == DXGI_FORMAT_UNKNOWN) desc.DepthStencilState.DepthEnable = FALSE;
            desc.SampleDesc.Count = (std::max)(1u, sampleCount);
            return createPso(key, wireframe ? L"DebugWire" : L"DebugTriangle", desc);
        }

        ID3D12PipelineState* Pipeline::GetPreviewPso(PreviewPso kind)
        {
            // ==============================================================
            // AN5 : プレビューの窓。シーンと同じルートシグネチャ (b0 は窓ごとの PreviewFrame に差し替える)
            // ==============================================================
            if (kind >= PREVIEW_PSO_COUNT) return nullptr;
            if (_previewPsos[kind]) return _previewPsos[kind].Get();
            if (_previewFailed) return nullptr;
            const bool line = kind == PREVIEW_PSO_LINE || kind == PREVIEW_PSO_LINE_OVERLAY;
            Shader::CompiledShader vs, ps;
            if (!_shaderCompiler->Compile(PREVIEW_SHADER_PATH, line ? "VSPreviewLine" : "VSPreview", Shader::Stage::Vertex, vs) ||
                !_shaderCompiler->Compile(PREVIEW_SHADER_PATH, line ? "PSPreviewLine" : kind == PREVIEW_PSO_WIRE ? "PSPreviewWire" : "PSPreview", Shader::Stage::Pixel, ps))
            {
                Core::Logger::Log("[Pipeline] Failed compile preview shader.");
                _previewFailed = true;
                return nullptr;
            }
            static const D3D12_INPUT_ELEMENT_DESC lineElements[] = {
                { "POSITION", 0, DXGI_FORMAT_R32G32B32_FLOAT, 0, 0,  D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
                { "COLOR",    0, DXGI_FORMAT_R8G8B8A8_UNORM,  0, 12, D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
            };
            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = vs.View();
            desc.PS = ps.View();
            desc.NumRenderTargets = 1;
            desc.RTVFormats[0]    = PREVIEW_COLOR_FORMAT;
            desc.DSVFormat        = PREVIEW_DEPTH_FORMAT;
            switch (kind)
            {
            case PREVIEW_PSO_SHADED:
                desc.RasterizerState.CullMode = D3D12_CULL_MODE_BACK;   // シーンの不透明と同じ (画面上で時計回りが表)
                break;
            case PREVIEW_PSO_WIRE:
                desc.RasterizerState.FillMode = D3D12_FILL_MODE_WIREFRAME;
                desc.RasterizerState.DepthBias            = -200;      // 面と同じ深さの線が面に埋もれないように少し手前へ
                desc.RasterizerState.SlopeScaledDepthBias = -1.0f;
                desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
                desc.DepthStencilState.DepthFunc      = D3D12_COMPARISON_FUNC_LESS_EQUAL;
                break;
            default:
                desc.InputLayout = { lineElements, _countof(lineElements) };
                desc.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_LINE;
                desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
                desc.DepthStencilState.DepthFunc      = D3D12_COMPARISON_FUNC_LESS_EQUAL;
                if (kind == PREVIEW_PSO_LINE_OVERLAY) desc.DepthStencilState.DepthEnable = FALSE;
                setAlphaBlend(desc.BlendState.RenderTarget[0]);
                break;
            }
            static const char* const names[PREVIEW_PSO_COUNT] = { "PreviewShaded", "PreviewWire", "PreviewLine", "PreviewLineOverlay" };
            const uint64_t key = fnv1a(names[kind], std::strlen(names[kind]), fnv1a(vs.View().pShaderBytecode, vs.View().BytecodeLength, 0xA5B5ull));
            ID3D12PipelineState* pso = createPso(fnv1a(ps.View().pShaderBytecode, ps.View().BytecodeLength, key), L"Preview", desc);
            if (!pso) { _previewFailed = true; return nullptr; }
            _previewPsos[kind] = pso;
            return pso;
        }

        ID3D12PipelineState* Pipeline::GetUIPso()
        {
            if (_uiPso) return _uiPso.Get();
            if (_uiFailed) return nullptr;
            Shader::CompiledShader vs, ps;
            if (!_shaderCompiler->Compile(UI_SHADER_PATH, "VSUI", Shader::Stage::Vertex, vs) ||
                !_shaderCompiler->Compile(UI_SHADER_PATH, "PSUI", Shader::Stage::Pixel, ps))
            {
                Core::Logger::Log("[Pipeline] Failed compile UI shader.");
                _uiFailed = true;
                return nullptr;
            }
            static const D3D12_INPUT_ELEMENT_DESC inputElements[] = {
                { "POSITION", 0, DXGI_FORMAT_R32G32_FLOAT,   0, 0,  D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
                { "TEXCOORD", 0, DXGI_FORMAT_R32G32_FLOAT,   0, 8,  D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
                { "COLOR",    0, DXGI_FORMAT_R8G8B8A8_UNORM, 0, 16, D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 },
            };
            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = vs.View();
            desc.PS = ps.View();
            desc.InputLayout = { inputElements, _countof(inputElements) };
            // 切り取りの四角 (シザー) は D3D12 ではいつも効く (命令ごとに RSSetScissorRects で変える)
            desc.DepthStencilState.DepthEnable    = FALSE;
            desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
            setAlphaBlend(desc.BlendState.RenderTarget[0]);
            desc.NumRenderTargets = 1;
            desc.RTVFormats[0]    = DirectX12::SwapChain::FORMAT;
            desc.DSVFormat        = DXGI_FORMAT_UNKNOWN;
            ID3D12PipelineState* pso = createPso(fnv1a("EditorUI", 8, 0x0E1D10Eull), L"UI", desc);
            if (!pso) { _uiFailed = true; return nullptr; }
            _uiPso = pso;
            return pso;
        }

        ID3D12PipelineState* Pipeline::GetDepthResolvePso()
        {
            // ==============================================================
            // MSAA の深度 → 1 サンプルの深度 (全画面で SV_Depth に書く。色の描画先は無し)
            //   深度はハードウェアの Resolve (ResolveSubresource) では解決できない (平均すると物の縁で
            //   どちらの物でもない深度になる) ので、シェーダーでサンプルの「一番奥」を選ぶ
            //   一番奥 : Hi-Z (オクルージョン) が、縁で見えている物を隠れたと判定しないように (控えめな側に倒す)
            // ==============================================================
            if (_depthResolveShader == 0xFFFFFFFFu)
            {
                _depthResolveShader = LoadFullscreenShader(ANTI_ALIASING_SHADER_PATH, "PSResolveDepth");
                if (_depthResolveShader == 0xFFFFFFFFu) return nullptr;
            }
            const uint64_t key = fnv1a(&_depthResolveShader, sizeof(_depthResolveShader), 0xDE97E5ull);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();

            const auto& fullscreen = *_fullscreenShaders[_depthResolveShader];
            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = fullscreen.Vs.View();
            desc.PS = fullscreen.Ps.View();
            desc.InputLayout = { nullptr, 0 };
            desc.DepthStencilState.DepthFunc = D3D12_COMPARISON_FUNC_ALWAYS;   // 前の値に関係なく書く
            desc.NumRenderTargets = 0;
            desc.DSVFormat        = CommandContext::DEPTH_FORMAT;
            return createPso(key, L"DepthResolve", desc);
        }

        uint32_t Pipeline::LoadFullscreenShader(const std::wstring& filePath, const std::string& entry)
        {
            for (uint32_t i = 0; i < _fullscreenShaders.size(); ++i)
            {
                if (_fullscreenShaders[i]->Path == filePath && _fullscreenShaders[i]->Entry == entry) return i;
            }

            auto shader = std::make_unique<FullscreenShader>();
            shader->Path  = filePath;
            shader->Entry = entry;
            if (!_shaderCompiler->Compile(filePath, "VSFullscreen", Shader::Stage::Vertex, shader->Vs) ||
                !_shaderCompiler->Compile(filePath, entry, Shader::Stage::Pixel, shader->Ps))
            {
                Core::Logger::Log(("[Pipeline] Failed compile fullscreen shader : " + entry).c_str());
                return 0xFFFFFFFFu;
            }
            _fullscreenShaders.push_back(std::move(shader));
            return static_cast<uint32_t>(_fullscreenShaders.size() - 1);
        }

        uint32_t Pipeline::CreateFullscreenShaderSource(const std::string& source, const std::string& name, const std::string& entry, std::string& error)
        {
            // v2.5 : プロジェクトのポストエフェクト (C# がテンプレートを前に付けたソース)。
            //   作り直す時も新しい番号にする (前の番号の PSO は、まだ GPU が使っているかもしれないので消さない。保存した時だけなので数は少ない)
            if (!_shaderCompiler) { error = "Pipeline is not initialized"; return 0xFFFFFFFFu; }
            auto shader = std::make_unique<FullscreenShader>();
            shader->Path  = std::wstring(name.begin(), name.end());   // 表示用 (ASCII の名前を想定)
            shader->Entry = entry;
            const std::wstring sourceName = shader->Path.empty() ? L"PostEffect" : shader->Path;
            if (!_shaderCompiler->CompileSource(source, sourceName, "VSFullscreen", Shader::Stage::Vertex, shader->Vs, &error) ||
                !_shaderCompiler->CompileSource(source, sourceName, entry, Shader::Stage::Pixel, shader->Ps, &error))
            {
                Core::Logger::Log(("[Pipeline] Failed compile fullscreen shader source : " + name + " : " + entry).c_str());
                return 0xFFFFFFFFu;
            }
            _fullscreenShaders.push_back(std::move(shader));
            return static_cast<uint32_t>(_fullscreenShaders.size() - 1);
        }

        void Pipeline::makeIndirectDrawSignature(Device* device)
        {
            // ==============================================================
            // ExecuteIndirect 用のコマンドシグネチャ
            //   描画 1 回ごとに GPU が引数バッファから読むのは DrawIndexedInstanced の引数だけ。
            //   描画ごとの情報は StartInstanceLocation = 描画番号 → シェーダーが DrawData を引く、で渡す
            //   以前は [ルート定数 b0 ×2][ルート CBV b2][描画] の 40byte で、GPU が描画ごとにルート引数を
            //   書き換えるのが遅かった (RTX 2070 / 20002 描画で GPU 0.85 ms。描画だけなら 0.43 ms)
            // ==============================================================
            D3D12_INDIRECT_ARGUMENT_DESC args[1] = {};
            args[0].Type = D3D12_INDIRECT_ARGUMENT_TYPE_DRAW_INDEXED;

            D3D12_COMMAND_SIGNATURE_DESC desc = {};
            desc.ByteStride       = sizeof(RHI::DirectX12::CommandSignature::IndirectDrawCommand);
            desc.NumArgumentDescs = _countof(args);
            desc.pArgumentDescs   = args;

            // ルート引数を書き換えないので、ルートシグネチャは渡さない (渡すと作成に失敗する決まり)
            _indirectDrawSignature = std::make_unique<RHI::DirectX12::CommandSignature>();
            const HRESULT hr = _indirectDrawSignature->Create(device->GetDevice()->GetDevice(), nullptr, desc);
            if (FAILED(hr))
            {
                Core::Logger::Log("[Pipeline] ExecuteIndirect is not available. Use direct draw only.");
                _indirectDrawSignature.reset();
            }
        }

        void Pipeline::makeCullingPipeline(Device* device)
        {
            // ==============================================================
            // GPU カリング (コンピュートシェーダー) のルートシグネチャと PSO
            //   描画用とは別のルートシグネチャ。どれも 1 フレームに 1 回設定するだけなので
            //   ディスクリプタヒープを使わず、ルート定数と Root SRV / UAV だけで組む
            // ==============================================================
            D3D12_ROOT_PARAMETER1 params[CULL_PARAM_COUNT] = {};

            params[CULL_PARAM_CONSTANTS].ParameterType            = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
            params[CULL_PARAM_CONSTANTS].Constants.ShaderRegister = 0;
            params[CULL_PARAM_CONSTANTS].Constants.Num32BitValues = CULL_CONSTANT_COUNT;

            // 読むだけのもの (t0〜t3)。カリングの間に中身は変わらない
            const CullRootParameterIndex srvs[] = { CULL_PARAM_OBJECTS, CULL_PARAM_IN_DRAWS, CULL_PARAM_CULL_DATA, CULL_PARAM_IN_ARGS, CULL_PARAM_HIZ };
            for (UINT i = 0; i < _countof(srvs); ++i)
            {
                auto& param = params[srvs[i]];
                param.ParameterType             = D3D12_ROOT_PARAMETER_TYPE_SRV;
                param.Descriptor.ShaderRegister = i;
                param.Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            }
            // 書き込むもの (u0〜u3)。atomic で書き換えるので DATA_VOLATILE
            const CullRootParameterIndex uavs[] = { CULL_PARAM_OUT_DRAWS, CULL_PARAM_OUT_ARGS, CULL_PARAM_OUT_COMPACT, CULL_PARAM_VISIBILITY };
            for (UINT i = 0; i < _countof(uavs); ++i)
            {
                auto& param = params[uavs[i]];
                param.ParameterType             = D3D12_ROOT_PARAMETER_TYPE_UAV;
                param.Descriptor.ShaderRegister = i;
                param.Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE;
            }
            // フレームの定数 (b1) : 描画用と同じ View / Projection。後段のオクルージョンカリングで投影に使う
            params[CULL_PARAM_FRAME].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_CBV;
            params[CULL_PARAM_FRAME].Descriptor.ShaderRegister = 1;
            params[CULL_PARAM_FRAME].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            for (auto& param : params) param.ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;   // コンピュートは ALL のみ

            D3D12_VERSIONED_ROOT_SIGNATURE_DESC desc = {};
            desc.Version                = D3D_ROOT_SIGNATURE_VERSION_1_1;
            desc.Desc_1_1.NumParameters = CULL_PARAM_COUNT;
            desc.Desc_1_1.pParameters   = params;

            auto rootSignature = std::make_unique<DirectX12::RootSignature>();
            if (FAILED(rootSignature->Create(device->GetDevice()->GetDevice(), desc)))
            {
                Core::Logger::Log("[Pipeline] Failed create culling root signature. GPU culling disabled.");
                return;
            }

            // シェーダー (ShaderCache/ にあれば読むだけ) と PSO (pipeline.cache にあれば読むだけ)
            auto makePso = [&](const char* entry, std::unique_ptr<DirectX12::PipelineState>& out) -> bool
            {
                Shader::CompiledShader cs;
                if (!_shaderCompiler->Compile(CULLING_SHADER_PATH, entry, Shader::Stage::Compute, cs)) return false;

                D3D12_COMPUTE_PIPELINE_STATE_DESC psoDesc = {};
                psoDesc.pRootSignature = rootSignature->Get();
                psoDesc.CS             = cs.View();

                const uint64_t rootSignatureHash = rootSignature->GetHash();
                uint64_t hash = fnv1a(&rootSignatureHash, sizeof(rootSignatureHash));
                hash = fnv1a(cs.Bytecode.data(), cs.Bytecode.size(), hash);
                wchar_t psoName[64] = {};
                swprintf_s(psoName, L"Cull_%016llx", hash);

                Microsoft::WRL::ComPtr<ID3D12PipelineState> pso;
                if (FAILED(_pipelineCache->GetOrCreateComputePipeline(psoName, psoDesc, pso))) return false;
                out = std::make_unique<DirectX12::PipelineState>();
                out->Attach(pso);
                return true;
            };

            std::unique_ptr<DirectX12::PipelineState> clearPso, cullPso, compactPso;
            if (!makePso("CSClear", clearPso) || !makePso("CSCull", cullPso) || !makePso("CSCompact", compactPso))
            {
                Core::Logger::Log("[Pipeline] Failed create culling pipeline. GPU culling disabled.");
                return;
            }
            _cullRootSignature = std::move(rootSignature);
            _cullClearPipeline = std::move(clearPso);
            _cullPipeline      = std::move(cullPso);
            _cullCompactPipeline = std::move(compactPso);
        }

        void Pipeline::makeHiZPipeline(Device* device)
        {
            // ==============================================================
            // Hi-Z (深度の縮小ピラミッド) を作るコンピュートのルートシグネチャと PSO
            //   深度バッファはテクスチャなので、ディスクリプタテーブル (1 個) で読む。Hi-Z はバッファなので Root UAV
            //   (以前は深度バッファをバッファに写してから Root SRV で読んでいた。写すのに 約 0.012 ms かかっていた)
            // ==============================================================
            D3D12_DESCRIPTOR_RANGE1 depthRange = {};
            depthRange.RangeType                         = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
            depthRange.NumDescriptors                    = 1;
            depthRange.BaseShaderRegister                = 0;   // t0
            depthRange.RegisterSpace                     = 0;
            depthRange.Flags                             = D3D12_DESCRIPTOR_RANGE_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            depthRange.OffsetInDescriptorsFromTableStart = 0;
            // 同じディスクリプタを MSAA の深度 (Texture2DMS) としても読む (t1。範囲を重ねる)
            D3D12_DESCRIPTOR_RANGE1 depthRanges[2] = { depthRange, depthRange };
            depthRanges[1].BaseShaderRegister = 1;

            D3D12_ROOT_PARAMETER1 params[HIZ_PARAM_COUNT] = {};
            params[HIZ_PARAM_CONSTANTS].ParameterType            = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
            params[HIZ_PARAM_CONSTANTS].Constants.ShaderRegister = 0;
            params[HIZ_PARAM_CONSTANTS].Constants.Num32BitValues = HIZ_CONSTANT_COUNT;
            params[HIZ_PARAM_DEPTH].ParameterType                       = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
            params[HIZ_PARAM_DEPTH].DescriptorTable.NumDescriptorRanges = _countof(depthRanges);   // 以前は 1 (t0 だけ)
            params[HIZ_PARAM_DEPTH].DescriptorTable.pDescriptorRanges   = depthRanges;
            params[HIZ_PARAM_HIZ].ParameterType               = D3D12_ROOT_PARAMETER_TYPE_UAV;
            params[HIZ_PARAM_HIZ].Descriptor.ShaderRegister   = 0;
            params[HIZ_PARAM_HIZ].Descriptor.Flags            = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE;
            for (auto& param : params) param.ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;

            D3D12_VERSIONED_ROOT_SIGNATURE_DESC desc = {};
            desc.Version                = D3D_ROOT_SIGNATURE_VERSION_1_1;
            desc.Desc_1_1.NumParameters = HIZ_PARAM_COUNT;
            desc.Desc_1_1.pParameters   = params;

            auto rootSignature = std::make_unique<DirectX12::RootSignature>();
            if (FAILED(rootSignature->Create(device->GetDevice()->GetDevice(), desc)))
            {
                Core::Logger::Log("[Pipeline] Failed create Hi-Z root signature. Occlusion culling disabled.");
                return;
            }

            Shader::CompiledShader cs;
            if (!_shaderCompiler->Compile(HIZ_SHADER_PATH, "CSDownsample", Shader::Stage::Compute, cs))
            {
                Core::Logger::Log("[Pipeline] Failed compile Hi-Z shader. Occlusion culling disabled.");
                return;
            }

            D3D12_COMPUTE_PIPELINE_STATE_DESC psoDesc = {};
            psoDesc.pRootSignature = rootSignature->Get();
            psoDesc.CS             = cs.View();

            const uint64_t rootSignatureHash = rootSignature->GetHash();
            uint64_t hash = fnv1a(&rootSignatureHash, sizeof(rootSignatureHash));
            hash = fnv1a(cs.Bytecode.data(), cs.Bytecode.size(), hash);
            wchar_t psoName[64] = {};
            swprintf_s(psoName, L"HiZ_%016llx", hash);

            Microsoft::WRL::ComPtr<ID3D12PipelineState> pso;
            if (FAILED(_pipelineCache->GetOrCreateComputePipeline(psoName, psoDesc, pso)))
            {
                Core::Logger::Log("[Pipeline] Failed create Hi-Z pipeline. Occlusion culling disabled.");
                return;
            }
            _hiZRootSignature = std::move(rootSignature);
            _hiZPipeline      = std::make_unique<DirectX12::PipelineState>();
            _hiZPipeline->Attach(pso);

            // MSAA の深度から作る版 (作れなくても、MSAA の時に先に深度を解決するだけ)
            Shader::CompiledShader csMs;
            if (_shaderCompiler->Compile(HIZ_SHADER_PATH, "CSDownsampleMS", Shader::Stage::Compute, csMs))
            {
                psoDesc.pRootSignature = _hiZRootSignature->Get();
                psoDesc.CS             = csMs.View();
                hash = fnv1a(&rootSignatureHash, sizeof(rootSignatureHash));
                hash = fnv1a(csMs.Bytecode.data(), csMs.Bytecode.size(), hash);
                swprintf_s(psoName, L"HiZMS_%016llx", hash);
                Microsoft::WRL::ComPtr<ID3D12PipelineState> psoMs;
                if (SUCCEEDED(_pipelineCache->GetOrCreateComputePipeline(psoName, psoDesc, psoMs)))
                {
                    _hiZPipelineMs = std::make_unique<DirectX12::PipelineState>();
                    _hiZPipelineMs->Attach(psoMs);
                }
            }
        }

        ID3D12RootSignature* Pipeline::GetSkinRootSignature()const { return _skinRootSignature ? _skinRootSignature->Get() : nullptr; }
        ID3D12PipelineState* Pipeline::GetSkinPipeline()const { return _skinPipeline ? _skinPipeline->Get() : nullptr; }

        void Pipeline::makeSkinPipeline(Device* device)
        {
            // ==============================================================
            // AN4 : GPU スキニングのコンピュート。ルート定数 5 + Root UAV / SRV / SRV (ディスクリプタは使わない)
            // ==============================================================
            ID3D12Device* dx12Device = device->GetDevice()->GetDevice();
            D3D12_ROOT_PARAMETER1 params[SKIN_PARAM_COUNT] = {};
            params[SKIN_PARAM_CONSTANTS].ParameterType            = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
            params[SKIN_PARAM_CONSTANTS].Constants.ShaderRegister = 0;
            params[SKIN_PARAM_CONSTANTS].Constants.Num32BitValues = SKIN_CONSTANT_COUNT;
            params[SKIN_PARAM_VERTICES].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_UAV;
            params[SKIN_PARAM_VERTICES].Descriptor.ShaderRegister = 0;
            params[SKIN_PARAM_VERTICES].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE;
            params[SKIN_PARAM_SKIN].ParameterType                 = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[SKIN_PARAM_SKIN].Descriptor.ShaderRegister     = 0;
            params[SKIN_PARAM_SKIN].Descriptor.Flags              = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            params[SKIN_PARAM_MATRICES].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[SKIN_PARAM_MATRICES].Descriptor.ShaderRegister = 1;
            params[SKIN_PARAM_MATRICES].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            for (auto& param : params) param.ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;

            D3D12_VERSIONED_ROOT_SIGNATURE_DESC desc = {};
            desc.Version                = D3D_ROOT_SIGNATURE_VERSION_1_1;
            desc.Desc_1_1.NumParameters = SKIN_PARAM_COUNT;
            desc.Desc_1_1.pParameters   = params;
            auto rootSignature = std::make_unique<DirectX12::RootSignature>();
            if (FAILED(rootSignature->Create(dx12Device, desc)))
            {
                Core::Logger::Log("[Pipeline] Failed create skinning root signature. GPU skinning disabled.");
                return;
            }
            Shader::CompiledShader cs;
            if (!_shaderCompiler->Compile(SKINNING_SHADER_PATH, "CSSkin", Shader::Stage::Compute, cs))
            {
                Core::Logger::Log("[Pipeline] Failed compile skinning shader. GPU skinning disabled.");
                return;
            }
            D3D12_COMPUTE_PIPELINE_STATE_DESC psoDesc = {};
            psoDesc.pRootSignature = rootSignature->Get();
            psoDesc.CS             = cs.View();
            const uint64_t rootSignatureHash = rootSignature->GetHash();
            uint64_t hash = fnv1a(&rootSignatureHash, sizeof(rootSignatureHash));
            hash = fnv1a(cs.Bytecode.data(), cs.Bytecode.size(), hash);
            wchar_t psoName[64] = {};
            swprintf_s(psoName, L"Skin_%016llx", hash);
            Microsoft::WRL::ComPtr<ID3D12PipelineState> pso;
            if (FAILED(_pipelineCache->GetOrCreateComputePipeline(psoName, psoDesc, pso)))
            {
                Core::Logger::Log("[Pipeline] Failed create skinning pipeline. GPU skinning disabled.");
                return;
            }
            _skinRootSignature = std::move(rootSignature);
            _skinPipeline      = std::make_unique<DirectX12::PipelineState>();
            _skinPipeline->Attach(pso);
        }

        void Pipeline::makeParticlePipeline(Device* device)
        {
            // ==============================================================
            // GPU パーティクルのコンピュートのルートシグネチャ / PSO と、ExecuteIndirect のコマンドシグネチャ
            //   どれも 1 フレームに 1 回設定するだけなので、ルート定数と Root CBV / SRV / UAV で組む
            //   (シーンの深度だけはテクスチャなので、ディスクリプタテーブル 1 個)
            //   ルートの大きさ : 定数 16 + ルート CBV / SRV / UAV 10 個 × 2 + テーブル 1 = 37 DWORD (上限 64)
            // ==============================================================
            ID3D12Device* dx12Device = device->GetDevice()->GetDevice();

            D3D12_DESCRIPTOR_RANGE1 depthRange = {};
            depthRange.RangeType                         = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
            depthRange.NumDescriptors                    = 1;
            depthRange.BaseShaderRegister                = 1;   // t1
            // DATA_VOLATILE : 更新の後、深度は描画先 (DEPTH_WRITE) に戻って書き換わるが、このルートシグネチャは
            // 次のコンピュートまで結ばれたまま残る。STATIC だと、その後の描画ごとにデバッグレイヤーのエラーになった
            // (「DATA_STATIC_WHILE_SET_AT_EXECUTE で結ばれたリソースが書ける状態に変わった。結び直すこと」)
            depthRange.Flags                             = D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE;
            depthRange.OffsetInDescriptorsFromTableStart = 0;

            D3D12_ROOT_PARAMETER1 params[PARTICLE_PARAM_COUNT] = {};
            params[PARTICLE_PARAM_FRAME].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_CBV;
            params[PARTICLE_PARAM_FRAME].Descriptor.ShaderRegister = 0;
            params[PARTICLE_PARAM_FRAME].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            params[PARTICLE_PARAM_CONSTANTS].ParameterType            = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
            params[PARTICLE_PARAM_CONSTANTS].Constants.ShaderRegister = 1;
            params[PARTICLE_PARAM_CONSTANTS].Constants.Num32BitValues = PARTICLE_CONSTANT_COUNT;
            params[PARTICLE_PARAM_EMITTERS].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[PARTICLE_PARAM_EMITTERS].Descriptor.ShaderRegister = 0;
            params[PARTICLE_PARAM_EMITTERS].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            // 書き込むもの (u0〜u7)。Atomic で数えるものもあるので DATA_VOLATILE
            const ParticleRootParameterIndex uavs[] = { PARTICLE_PARAM_PARTICLES_IN, PARTICLE_PARAM_PARTICLES_OUT, PARTICLE_PARAM_SORTED,
                                                        PARTICLE_PARAM_KEYS, PARTICLE_PARAM_COUNTERS, PARTICLE_PARAM_ARGS,
                                                        PARTICLE_PARAM_SORT_BINS, PARTICLE_PARAM_DRAW_DATA };
            for (UINT i = 0; i < _countof(uavs); ++i)
            {
                auto& param = params[uavs[i]];
                param.ParameterType             = D3D12_ROOT_PARAMETER_TYPE_UAV;
                param.Descriptor.ShaderRegister = i;
                param.Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE;
            }
            params[PARTICLE_PARAM_DEPTH].ParameterType                       = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
            params[PARTICLE_PARAM_DEPTH].DescriptorTable.NumDescriptorRanges = 1;
            params[PARTICLE_PARAM_DEPTH].DescriptorTable.pDescriptorRanges   = &depthRange;
            for (auto& param : params) param.ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;   // コンピュートは ALL のみ

            D3D12_VERSIONED_ROOT_SIGNATURE_DESC desc = {};
            desc.Version                = D3D_ROOT_SIGNATURE_VERSION_1_1;
            desc.Desc_1_1.NumParameters = PARTICLE_PARAM_COUNT;
            desc.Desc_1_1.pParameters   = params;

            auto rootSignature = std::make_unique<DirectX12::RootSignature>();
            if (FAILED(rootSignature->Create(dx12Device, desc)))
            {
                Core::Logger::Log("[Pipeline] Failed create particle root signature. GPU particles disabled.");
                return;
            }

            // シェーダー (ShaderCache/ にあれば読むだけ) と PSO (pipeline.cache にあれば読むだけ)
            // ソートの 3 つは無くても動く (ソートせずに描く)
            static const char* const ENTRIES[PARTICLE_KERNEL_COUNT] = {
                "CSParticleInit", "CSParticleBegin", "CSParticleEmit", "CSParticleSimulate", "CSParticleFinish",
                "CSParticleSortLocal", "CSParticleSortStep", "CSParticleSortMerge",
                "CSParticleBinClear", "CSParticleBinCount", "CSParticleBinScan", "CSParticleBinScatter" };
            for (uint32_t i = 0; i < PARTICLE_KERNEL_COUNT; ++i)
            {
                Shader::CompiledShader cs;
                if (!_shaderCompiler->Compile(PARTICLE_SIM_SHADER_PATH, ENTRIES[i], Shader::Stage::Compute, cs))
                {
                    Core::Logger::Log((std::string("[Pipeline] Failed compile particle shader : ") + ENTRIES[i]).c_str());
                    continue;
                }
                D3D12_COMPUTE_PIPELINE_STATE_DESC psoDesc = {};
                psoDesc.pRootSignature = rootSignature->Get();
                psoDesc.CS             = cs.View();
                const uint64_t rootSignatureHash = rootSignature->GetHash();
                uint64_t hash = fnv1a(&rootSignatureHash, sizeof(rootSignatureHash));
                hash = fnv1a(cs.Bytecode.data(), cs.Bytecode.size(), hash);
                wchar_t psoName[64] = {};
                swprintf_s(psoName, L"Particle%u_%016llx", i, hash);
                Microsoft::WRL::ComPtr<ID3D12PipelineState> pso;
                if (FAILED(_pipelineCache->GetOrCreateComputePipeline(psoName, psoDesc, pso))) continue;
                _particlePipelines[i] = std::make_unique<DirectX12::PipelineState>();
                _particlePipelines[i]->Attach(pso);
            }
            _particleRootSignature = std::move(rootSignature);

            // ExecuteIndirect : 描画は DrawIndexedInstanced 1 回 (インデックス 6 個 × 映る数)、更新は Dispatch 1 回
            // (以前の描画は DrawInstanced (頂点 6 個 × 生きている数))
            // どちらもルート引数を書き換えないので、ルートシグネチャは渡さない
            D3D12_INDIRECT_ARGUMENT_DESC drawArg = {};
            drawArg.Type = D3D12_INDIRECT_ARGUMENT_TYPE_DRAW_INDEXED;
            D3D12_COMMAND_SIGNATURE_DESC drawDesc = {};
            drawDesc.ByteStride       = sizeof(D3D12_DRAW_INDEXED_ARGUMENTS);
            drawDesc.NumArgumentDescs = 1;
            drawDesc.pArgumentDescs   = &drawArg;
            _particleDrawSignature = std::make_unique<DirectX12::CommandSignature>();
            if (FAILED(_particleDrawSignature->Create(dx12Device, nullptr, drawDesc))) _particleDrawSignature.reset();

            D3D12_INDIRECT_ARGUMENT_DESC dispatchArg = {};
            dispatchArg.Type = D3D12_INDIRECT_ARGUMENT_TYPE_DISPATCH;
            D3D12_COMMAND_SIGNATURE_DESC dispatchDesc = {};
            dispatchDesc.ByteStride       = sizeof(D3D12_DISPATCH_ARGUMENTS);
            dispatchDesc.NumArgumentDescs = 1;
            dispatchDesc.pArgumentDescs   = &dispatchArg;
            _particleDispatchSignature = std::make_unique<DirectX12::CommandSignature>();
            if (FAILED(_particleDispatchSignature->Create(dx12Device, nullptr, dispatchDesc))) _particleDispatchSignature.reset();

            if (!IsParticleAvailable()) Core::Logger::Log("[Pipeline] GPU particles are not available.");
        }

        ID3D12PipelineState* Pipeline::GetParticleDrawPso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount)
        {
            // ==============================================================
            // パーティクルを描く PSO
            //   ブレンド : 乗算済みアルファ (色 = 自分 + 描いてある色 × (1 - α))。
            //              半透明は (色 × α, α)、加算は (色 × α, 0) を出すので、1 つの PSO で両方を描ける
            //              (資料の MH:W はエミッターごとに描画を分けている。ここでは全パーティクルを 1 回で描く)
            //   深度 : 描画先に付けない。ピクセルシェーダーがシーンの深度を読んで比べる (ソフトパーティクル)
            // ==============================================================
            if (_particleDrawFailed || rtvCount == 0 || rtvCount > RHI::MAX_PASS_COLOR_TARGETS) return nullptr;
            uint64_t key = fnv1a(&sampleCount, sizeof(sampleCount), 0x9A271C1Eull);
            key = hashFormats(key, rtvFormats, rtvCount, DXGI_FORMAT_UNKNOWN);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();

            if (!_particleDrawShaders)
            {
                auto shaders = std::make_unique<ParticleDrawShaders>();
                if (!_shaderCompiler->Compile(PARTICLE_DRAW_SHADER_PATH, "VSParticle", Shader::Stage::Vertex, shaders->Vs) ||
                    !_shaderCompiler->Compile(PARTICLE_DRAW_SHADER_PATH, "PSParticle", Shader::Stage::Pixel, shaders->Ps))
                {
                    Core::Logger::Log("[Pipeline] Failed compile particle draw shader.");
                    _particleDrawFailed = true;
                    return nullptr;
                }
                _particleDrawShaders = std::move(shaders);
            }

            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = _particleDrawShaders->Vs.View();
            desc.PS = _particleDrawShaders->Ps.View();
            desc.InputLayout = { nullptr, 0 };   // 頂点はシェーダーが SV_VertexID / SV_InstanceID から作る
            desc.DepthStencilState.DepthEnable    = FALSE;
            desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
            auto& target = desc.BlendState.RenderTarget[0];
            target.BlendEnable    = TRUE;
            target.SrcBlend       = D3D12_BLEND_ONE;
            target.DestBlend      = D3D12_BLEND_INV_SRC_ALPHA;
            target.BlendOp        = D3D12_BLEND_OP_ADD;
            target.SrcBlendAlpha  = D3D12_BLEND_ONE;
            target.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
            target.BlendOpAlpha   = D3D12_BLEND_OP_ADD;
            desc.NumRenderTargets = rtvCount;
            for (uint32_t i = 0; i < rtvCount; ++i) desc.RTVFormats[i] = rtvFormats[i];
            desc.DSVFormat        = DXGI_FORMAT_UNKNOWN;
            desc.SampleDesc.Count = (std::max)(1u, sampleCount);
            return createPso(key, L"Particle", desc);
        }

        // ==============================================================
        // v5.1 VX1 : VFX の粒 (vfxSim.shader / vfxDraw.shader)
        //   ルートシグネチャは GPU パーティクルの物に 2 つ足した形 (t2 = LUT / u8 = エミッターごとの数)。
        //   0〜11 の番号を同じにしてあるので、ソートの段の定数の場所 (CommandContext のソート) も同じ
        //   ルートの大きさ : 定数 16 + ルート CBV / SRV / UAV 12 個 × 2 + テーブル 1 = 41 DWORD (上限 64)
        //   (v5.7 : CBV 1 + SRV 6 + UAV 14 = 21 個 × 2 + 定数 16 + テーブル 1 = 59 DWORD)
        // ==============================================================
        void Pipeline::makeVfxPipeline(Device* device)
        {
            ID3D12Device* dx12Device = device->GetDevice()->GetDevice();

            D3D12_DESCRIPTOR_RANGE1 depthRange = {};
            depthRange.RangeType                         = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
            depthRange.NumDescriptors                    = 1;
            depthRange.BaseShaderRegister                = 1;   // t1
            depthRange.Flags                             = D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE;   // GPU パーティクルと同じ理由
            depthRange.OffsetInDescriptorsFromTableStart = 0;

            D3D12_ROOT_PARAMETER1 params[VFX_PARAM_COUNT] = {};
            params[PARTICLE_PARAM_FRAME].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_CBV;
            params[PARTICLE_PARAM_FRAME].Descriptor.ShaderRegister = 0;
            params[PARTICLE_PARAM_FRAME].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            params[PARTICLE_PARAM_CONSTANTS].ParameterType            = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
            params[PARTICLE_PARAM_CONSTANTS].Constants.ShaderRegister = 1;
            params[PARTICLE_PARAM_CONSTANTS].Constants.Num32BitValues = PARTICLE_CONSTANT_COUNT;
            params[PARTICLE_PARAM_EMITTERS].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[PARTICLE_PARAM_EMITTERS].Descriptor.ShaderRegister = 0;
            params[PARTICLE_PARAM_EMITTERS].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            params[VFX_PARAM_LUT].ParameterType                       = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[VFX_PARAM_LUT].Descriptor.ShaderRegister           = 2;
            params[VFX_PARAM_LUT].Descriptor.Flags                    = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            const unsigned int uavs[] = { PARTICLE_PARAM_PARTICLES_IN, PARTICLE_PARAM_PARTICLES_OUT, PARTICLE_PARAM_SORTED,
                                          PARTICLE_PARAM_KEYS, PARTICLE_PARAM_COUNTERS, PARTICLE_PARAM_ARGS,
                                          PARTICLE_PARAM_SORT_BINS, PARTICLE_PARAM_DRAW_DATA, VFX_PARAM_ALIVE,
                                          VFX_PARAM_RIBBON, VFX_PARAM_MESH_LIST,     // v5.3 VX3 : u9 / u10
                                          VFX_PARAM_ATTR_IN, VFX_PARAM_ATTR_OUT,     // v5.5 VX5 : u11 / u12
                                          VFX_PARAM_EVENTS };                        // v5.7 VX7 : u13
            for (UINT i = 0; i < _countof(uavs); ++i)
            {
                auto& param = params[uavs[i]];
                param.ParameterType             = D3D12_ROOT_PARAMETER_TYPE_UAV;
                param.Descriptor.ShaderRegister = i;   // u0〜u13
                param.Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE;
            }
            // v5.5 VX5 : エミッターごとの値 (t3。毎フレーム UPLOAD に書く) / 点の表 (t4)
            params[VFX_PARAM_CUSTOM].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[VFX_PARAM_CUSTOM].Descriptor.ShaderRegister = 3;
            params[VFX_PARAM_CUSTOM].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            params[VFX_PARAM_POINTS].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[VFX_PARAM_POINTS].Descriptor.ShaderRegister = 4;
            params[VFX_PARAM_POINTS].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            // v5.6 VX6 : 当たりと力の世界 (t5。毎フレーム UPLOAD に書く) / 体積の中身 (t6)
            params[VFX_PARAM_WORLD].ParameterType               = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[VFX_PARAM_WORLD].Descriptor.ShaderRegister   = 5;
            params[VFX_PARAM_WORLD].Descriptor.Flags            = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            params[VFX_PARAM_VOLUMES].ParameterType             = D3D12_ROOT_PARAMETER_TYPE_SRV;
            params[VFX_PARAM_VOLUMES].Descriptor.ShaderRegister = 6;
            params[VFX_PARAM_VOLUMES].Descriptor.Flags          = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
            params[PARTICLE_PARAM_DEPTH].ParameterType                       = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
            params[PARTICLE_PARAM_DEPTH].DescriptorTable.NumDescriptorRanges = 1;
            params[PARTICLE_PARAM_DEPTH].DescriptorTable.pDescriptorRanges   = &depthRange;
            for (auto& param : params) param.ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;

            D3D12_VERSIONED_ROOT_SIGNATURE_DESC desc = {};
            desc.Version                = D3D_ROOT_SIGNATURE_VERSION_1_1;
            desc.Desc_1_1.NumParameters = VFX_PARAM_COUNT;
            desc.Desc_1_1.pParameters   = params;

            auto rootSignature = std::make_unique<DirectX12::RootSignature>();
            if (FAILED(rootSignature->Create(dx12Device, desc)))
            {
                Core::Logger::Log("[Pipeline] Failed create VFX root signature. VFX disabled.");
                return;
            }

            static const char* const ENTRIES[VFX_KERNEL_COUNT] = {
                "CSVfxInit", "CSVfxBegin", "CSVfxEmit", "CSVfxSimulate", "CSVfxFinish",
                "CSVfxSortLocal", "CSVfxSortStep", "CSVfxSortMerge",
                "CSVfxBinClear", "CSVfxBinCount", "CSVfxBinScan", "CSVfxBinScatter",
                "CSVfxClearCounts", "CSVfxEventEmit" };
            for (uint32_t i = 0; i < VFX_KERNEL_COUNT; ++i)
            {
                Shader::CompiledShader cs;
                if (!_shaderCompiler->Compile(VFX_SIM_SHADER_PATH, ENTRIES[i], Shader::Stage::Compute, cs))
                {
                    Core::Logger::Log((std::string("[Pipeline] Failed compile VFX shader : ") + ENTRIES[i]).c_str());
                    continue;
                }
                D3D12_COMPUTE_PIPELINE_STATE_DESC psoDesc = {};
                psoDesc.pRootSignature = rootSignature->Get();
                psoDesc.CS             = cs.View();
                const uint64_t rootSignatureHash = rootSignature->GetHash();
                uint64_t hash = fnv1a(&rootSignatureHash, sizeof(rootSignatureHash));
                hash = fnv1a(cs.Bytecode.data(), cs.Bytecode.size(), hash);
                wchar_t psoName[64] = {};
                swprintf_s(psoName, L"Vfx%u_%016llx", i, hash);
                Microsoft::WRL::ComPtr<ID3D12PipelineState> pso;
                if (FAILED(_pipelineCache->GetOrCreateComputePipeline(psoName, psoDesc, pso))) continue;
                _vfxPipelines[i] = std::make_unique<DirectX12::PipelineState>();
                _vfxPipelines[i]->Attach(pso);
            }
            _vfxRootSignature = std::move(rootSignature);
            if (!IsVfxAvailable()) Core::Logger::Log("[Pipeline] VFX particles are not available.");
        }

        // ==============================================================
        // v5.5 VX5 : 自分のモジュール (VFX Graph) のカーネル
        // ==============================================================

        // vfxSim.shader (構造体 / 乱数 / CSVfxCustom) + グラフの関数。毎回ファイルから読む (シェーダーを直して読み直した時も合うように)
        static bool composeVfxKernel(const std::string& source, std::string& full, std::string& error)
        {
            std::ifstream file(VFX_SIM_SHADER_PATH, std::ios::binary);
            if (!file) { error = "vfxSim.shader not found"; return false; }
            full = "#define VFX_CUSTOM 1\n";
            full.append((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
            full += "\n";
            full += source;
            return true;
        }

        uint32_t Pipeline::CreateVfxKernel(const std::string& source, std::string& error, std::vector<uint8_t>* bytecode)
        {
            if (!_shaderCompiler || !_device) { error = "Pipeline is not initialized"; return 0; }
            if (!GetVfxRootSignature()) { error = "VFX is not available"; return 0; }
            std::string full;
            if (!composeVfxKernel(source, full, error)) return 0;
            Shader::CompiledShader cs;
            if (!_shaderCompiler->CompileSource(full, L"VfxGraph", "CSVfxCustom", Shader::Stage::Compute, cs, &error)) return 0;
            if (bytecode) *bytecode = cs.Bytecode;   // v5.8 VX8 : C# が Library/VfxKernels に書く
            return CreateVfxKernelFromBytecode(cs.Bytecode.data(), cs.Bytecode.size(), error);
        }

        // v5.8 VX8 : キャッシュの鍵 (合わせたソース + 入り口 + Shader Model + 版の印)。vfxSim.shader が変わると鍵も変わる
        uint64_t Pipeline::GetVfxKernelKey(const std::string& source)
        {
            std::string full, error;
            if (!composeVfxKernel(source, full, error)) return 0;
            uint64_t hash = fnv1a(full.data(), full.size());
            static const char Entry[] = "CSVfxCustom";
            hash = fnv1a(Entry, sizeof(Entry) - 1, hash);
            if (_shaderCompiler)
            {
                const std::string& model = _shaderCompiler->GetShaderModel();
                hash = fnv1a(model.data(), model.size(), hash);
            }
#if defined(_DEBUG)
            static const char Tag[] = "debug";
#else
            static const char Tag[] = "release";
#endif
            hash = fnv1a(Tag, sizeof(Tag) - 1, hash);
            return hash == 0 ? 1 : hash;
        }

        uint32_t Pipeline::CreateVfxKernelFromBytecode(const uint8_t* bytecode, size_t size, std::string& error)
        {
            if (!_device) { error = "Pipeline is not initialized"; return 0; }
            ID3D12RootSignature* rootSignature = GetVfxRootSignature();
            if (!rootSignature) { error = "VFX is not available"; return 0; }
            if (!bytecode || size == 0) { error = "The VFX kernel bytecode is empty"; return 0; }

            D3D12_COMPUTE_PIPELINE_STATE_DESC psoDesc = {};
            psoDesc.pRootSignature = rootSignature;
            psoDesc.CS             = { bytecode, size };
            Microsoft::WRL::ComPtr<ID3D12PipelineState> pso;
            // PSO はデバイスから直接作る (PipelineCache は 1 つのスレッドから使う前提のため)。ID3D12Device はスレッドをまたいで使える
            if (FAILED(_device->GetDevice()->GetDevice()->CreateComputePipelineState(&psoDesc, IID_PPV_ARGS(&pso))))
            {
                error = "Failed to create the VFX kernel (PSO)";
                return 0;
            }
            pso->SetName(L"VfxCustomKernel");
            std::lock_guard<std::mutex> lock(_vfxKernelMutex);
            const uint32_t id = _nextVfxKernel++;
            _vfxKernels[id] = std::move(pso);
            return id;
        }

        void Pipeline::DestroyVfxKernel(uint32_t kernel)
        {
            std::lock_guard<std::mutex> lock(_vfxKernelMutex);
            auto found = _vfxKernels.find(kernel);
            if (found == _vfxKernels.end()) return;
            _vfxKernelsRetired.emplace_back(CommandContext::FRAME_COUNT + 1, std::move(found->second));
            _vfxKernels.erase(found);
        }

        ID3D12PipelineState* Pipeline::GetVfxKernel(uint32_t kernel)
        {
            if (kernel == 0) return nullptr;
            std::lock_guard<std::mutex> lock(_vfxKernelMutex);
            auto found = _vfxKernels.find(kernel);
            return found != _vfxKernels.end() ? found->second.Get() : nullptr;
        }

        void Pipeline::TickVfxKernels()
        {
            std::lock_guard<std::mutex> lock(_vfxKernelMutex);
            for (auto& retired : _vfxKernelsRetired) if (retired.first > 0) --retired.first;
            _vfxKernelsRetired.erase(std::remove_if(_vfxKernelsRetired.begin(), _vfxKernelsRetired.end(),
                [](const auto& retired) { return retired.first == 0; }), _vfxKernelsRetired.end());
        }

        bool Pipeline::IsVfxAvailable()const
        {
            // 描画 / Dispatch のコマンドシグネチャは GPU パーティクルの物を使う
            if (!_vfxRootSignature || !_particleDrawSignature || !_particleDispatchSignature) return false;
            for (uint32_t i = 0; i <= PARTICLE_KERNEL_FINISH; ++i)
            {
                if (!_vfxPipelines[i]) return false;
            }
            return _vfxPipelines[VFX_KERNEL_CLEAR_COUNTS] != nullptr;
        }

        ID3D12RootSignature* Pipeline::GetVfxRootSignature()const
        {
            return _vfxRootSignature ? _vfxRootSignature->Get() : nullptr;
        }

        ID3D12PipelineState* Pipeline::GetVfxPipeline(unsigned int kernel)const
        {
            return kernel < VFX_KERNEL_COUNT && _vfxPipelines[kernel] ? _vfxPipelines[kernel]->Get() : nullptr;
        }

        ID3D12PipelineState* Pipeline::GetVfxDrawPso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount)
        {
            // GetParticleDrawPso と同じ形 (乗算済みアルファ・深度なし)。シェーダーだけ vfxDraw.shader
            if (_vfxDrawFailed || rtvCount == 0 || rtvCount > RHI::MAX_PASS_COLOR_TARGETS) return nullptr;
            uint64_t key = fnv1a(&sampleCount, sizeof(sampleCount), 0x5F1C0D3Aull);
            key = hashFormats(key, rtvFormats, rtvCount, DXGI_FORMAT_UNKNOWN);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();

            if (!_vfxDrawShaders)
            {
                auto shaders = std::make_unique<ParticleDrawShaders>();
                if (!_shaderCompiler->Compile(VFX_DRAW_SHADER_PATH, "VSVfx", Shader::Stage::Vertex, shaders->Vs) ||
                    !_shaderCompiler->Compile(VFX_DRAW_SHADER_PATH, "PSVfx", Shader::Stage::Pixel, shaders->Ps))
                {
                    Core::Logger::Log("[Pipeline] Failed compile VFX draw shader.");
                    _vfxDrawFailed = true;
                    return nullptr;
                }
                _vfxDrawShaders = std::move(shaders);
            }

            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(_rootSignature->Get());
            desc.VS = _vfxDrawShaders->Vs.View();
            desc.PS = _vfxDrawShaders->Ps.View();
            desc.InputLayout = { nullptr, 0 };
            desc.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;   // 水平 / 縦の向きは裏から見えることがある
            desc.DepthStencilState.DepthEnable    = FALSE;
            desc.DepthStencilState.DepthWriteMask = D3D12_DEPTH_WRITE_MASK_ZERO;
            auto& target = desc.BlendState.RenderTarget[0];
            target.BlendEnable    = TRUE;
            target.SrcBlend       = D3D12_BLEND_ONE;
            target.DestBlend      = D3D12_BLEND_INV_SRC_ALPHA;
            target.BlendOp        = D3D12_BLEND_OP_ADD;
            target.SrcBlendAlpha  = D3D12_BLEND_ONE;
            target.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
            target.BlendOpAlpha   = D3D12_BLEND_OP_ADD;
            desc.NumRenderTargets = rtvCount;
            for (uint32_t i = 0; i < rtvCount; ++i) desc.RTVFormats[i] = rtvFormats[i];
            desc.DSVFormat        = DXGI_FORMAT_UNKNOWN;
            desc.SampleDesc.Count = (std::max)(1u, sampleCount);
            return createPso(key, L"Vfx", desc);
        }

        // 粒の PSO の設定 (乗算済みアルファ)。makeVfxExtraPso と、先に作る PrewarmVfx が使う
        static D3D12_GRAPHICS_PIPELINE_STATE_DESC makeVfxExtraDesc(ID3D12RootSignature* rootSignature, D3D12_SHADER_BYTECODE vs, D3D12_SHADER_BYTECODE ps,
                                                                   const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount, DXGI_FORMAT dsvFormat, bool cullBack)
        {
            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeBaseDesc(rootSignature);
            desc.VS = vs;
            desc.PS = ps;
            desc.InputLayout = { nullptr, 0 };
            desc.RasterizerState.CullMode = cullBack ? D3D12_CULL_MODE_BACK : D3D12_CULL_MODE_NONE;
            const bool depth = dsvFormat != DXGI_FORMAT_UNKNOWN;
            desc.DepthStencilState.DepthEnable    = depth ? TRUE : FALSE;
            desc.DepthStencilState.DepthWriteMask = depth ? D3D12_DEPTH_WRITE_MASK_ALL : D3D12_DEPTH_WRITE_MASK_ZERO;
            desc.DepthStencilState.DepthFunc      = D3D12_COMPARISON_FUNC_LESS_EQUAL;
            auto& target = desc.BlendState.RenderTarget[0];
            target.BlendEnable    = TRUE;
            target.SrcBlend       = D3D12_BLEND_ONE;
            target.DestBlend      = D3D12_BLEND_INV_SRC_ALPHA;
            target.BlendOp        = D3D12_BLEND_OP_ADD;
            target.SrcBlendAlpha  = D3D12_BLEND_ONE;
            target.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
            target.BlendOpAlpha   = D3D12_BLEND_OP_ADD;
            desc.NumRenderTargets = rtvCount;
            for (uint32_t i = 0; i < rtvCount; ++i) desc.RTVFormats[i] = rtvFormats[i];
            desc.DSVFormat        = dsvFormat;
            desc.SampleDesc.Count = (std::max)(1u, sampleCount);
            return desc;
        }

        // ==============================================================
        // v8.5 : 光を受ける粒 (PSVfxLit) / メッシュの粒 (PSVfxMeshLit) の PSO を、別のスレッドで先に作る
        //   シーンのシェーダーと続けた大きなシェーダーなので、グラフィックドライバーが初めて作る時に 200〜300 ms かかる。
        //   以前は初めて描く瞬間に作っていて、最初の魔法で 0.5 秒止まった。粒を描き始めた所 (CommandContext::drawVfx) で頼んでおき、
        //   makeVfxExtraPso が受け取る (まだ出来ていなければ、その時だけ待つ)
        //   PipelineCache は 1 つのスレッドから使う前提なので、デバイスから直接作る
        // ==============================================================
        void Pipeline::PrewarmVfx(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount, DXGI_FORMAT meshDepth)
        {
            if (!_shaderCompiler || rtvCount == 0 || rtvCount > RHI::MAX_PASS_COLOR_TARGETS) return;
            const uint64_t shape = hashFormats(fnv1a(&sampleCount, sizeof(sampleCount), 0x9E3779B9ull), rtvFormats, rtvCount, meshDepth);
            if (!_vfxPrewarmed.emplace(shape, true).second) return;

            const std::vector<DXGI_FORMAT> formats(rtvFormats, rtvFormats + rtvCount);
            auto start = [&](uint64_t seed, const char* vs, const char* ps, DXGI_FORMAT depth, bool cullBack)
            {
                const uint64_t key = hashFormats(fnv1a(&sampleCount, sizeof(sampleCount), seed), rtvFormats, rtvCount, depth);
                if (_psoMap.count(key) != 0 || _vfxPrewarm.count(key) != 0) return;
                _vfxPrewarm[key] = std::async(std::launch::async, [this, formats, sampleCount, vs, ps, depth, cullBack]()
                {
                    auto result = std::make_shared<VfxPrewarm>();
                    const std::string source = vfxSceneSource(nullptr);
                    auto shaders = std::make_unique<ParticleDrawShaders>();
                    if (source.empty() ||
                        !_shaderCompiler->CompileSource(source, L"VfxScene", vs, Shader::Stage::Vertex, shaders->Vs, nullptr) ||
                        !_shaderCompiler->CompileSource(source, L"VfxScene", ps, Shader::Stage::Pixel, shaders->Ps, nullptr)) return result;   // エラーは描く時に出す
                    const D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeVfxExtraDesc(_rootSignature->Get(), shaders->Vs.View(), shaders->Ps.View(),
                        formats.data(), static_cast<uint32_t>(formats.size()), sampleCount, depth, cullBack);
                    if (FAILED(_device->GetDevice()->GetDevice()->CreateGraphicsPipelineState(&desc, IID_PPV_ARGS(&result->Pso)))) return result;
                    result->Shaders = std::move(shaders);
                    return result;
                });
            };
            start(0x5F1C0D3Bull, "VSVfx",       "PSVfxLit",     DXGI_FORMAT_UNKNOWN, false);   // GetVfxLitPso(false)
            start(0x7B1B0A54ull, "VSVfxRibbon", "PSVfxLit",     DXGI_FORMAT_UNKNOWN, false);   // GetVfxLitPso(true)
            start(0x3E5D1C78ull, "VSVfxMesh",   "PSVfxMeshLit", meshDepth,           true);    // GetVfxMeshPso
        }

        // ==============================================================
        // v5.3 VX3 : Ribbon / Mesh の粒の PSO (vfxDraw.shader。乗算済みアルファ)
        //   Ribbon : 深度なし・両面 (GetVfxDrawPso と同じ)。Mesh : 裏を捨てる。dsvFormat があれば深度で比べて書く (不透明のメッシュ)
        // ==============================================================
        ID3D12PipelineState* Pipeline::makeVfxExtraPso(std::unique_ptr<ParticleDrawShaders>& shaders, bool& failed, const char* vs, const char* ps,
                                                       uint64_t seed, const wchar_t* name, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount,
                                                       uint32_t sampleCount, DXGI_FORMAT dsvFormat, bool cullBack, const std::string* source)
        {
            if (failed || rtvCount == 0 || rtvCount > RHI::MAX_PASS_COLOR_TARGETS) return nullptr;
            uint64_t key = fnv1a(&sampleCount, sizeof(sampleCount), seed);
            key = hashFormats(key, rtvFormats, rtvCount, dsvFormat);
            auto found = _psoMap.find(key);
            if (found != _psoMap.end()) return found->second.Get();
            // v8.5 : 先に作ってあれば受け取る
            auto warm = _vfxPrewarm.find(key);
            if (warm != _vfxPrewarm.end())
            {
                const std::shared_ptr<VfxPrewarm> ready = warm->second.get();
                _vfxPrewarm.erase(warm);
                if (ready && ready->Pso)
                {
                    if (!shaders) shaders = std::move(ready->Shaders);
                    _psoMap[key] = ready->Pso;
                    return ready->Pso.Get();
                }
            }

            if (!shaders)
            {
                auto compiled = std::make_unique<ParticleDrawShaders>();
                bool ok;
                std::string error;
                if (source)
                {
                    // v5.4 VX4 : シーンのシェーダーと続けたソース (ライト / 影 / 自分のシェーダー)
                    ok = !source->empty() &&
                         _shaderCompiler->CompileSource(*source, L"VfxScene", vs, Shader::Stage::Vertex, compiled->Vs, &error) &&
                         _shaderCompiler->CompileSource(*source, L"VfxScene", ps, Shader::Stage::Pixel, compiled->Ps, &error);
                }
                else
                {
                    ok = _shaderCompiler->Compile(VFX_DRAW_SHADER_PATH, vs, Shader::Stage::Vertex, compiled->Vs) &&
                         _shaderCompiler->Compile(VFX_DRAW_SHADER_PATH, ps, Shader::Stage::Pixel, compiled->Ps);
                }
                if (!ok)
                {
                    Core::Logger::Log((std::string("[Pipeline] Failed compile VFX draw shader : ") + vs + " / " + ps + (error.empty() ? "" : "\n" + error)).c_str());
                    failed = true;
                    return nullptr;
                }
                shaders = std::move(compiled);
            }

            D3D12_GRAPHICS_PIPELINE_STATE_DESC desc = makeVfxExtraDesc(_rootSignature->Get(), shaders->Vs.View(), shaders->Ps.View(), rtvFormats, rtvCount, sampleCount, dsvFormat, cullBack);
            return createPso(key, name, desc);
        }

        ID3D12PipelineState* Pipeline::GetVfxRibbonPso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount)
        {
            return makeVfxExtraPso(_vfxRibbonShaders, _vfxRibbonFailed, "VSVfxRibbon", "PSVfx", 0x7B1B0A53ull, L"VfxRibbon",
                                   rtvFormats, rtvCount, sampleCount, DXGI_FORMAT_UNKNOWN, false);
        }

        ID3D12PipelineState* Pipeline::GetVfxMeshPso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount, DXGI_FORMAT dsvFormat)
        {
            // v5.4 VX4 : シーンと続けたソース (Lighting = Lit の Mesh はシーンの光。それ以外は v5.3 と同じ上からの光)
            if (!_vfxMeshShaders && !_vfxMeshFailed)
            {
                const std::string source = vfxSceneSource(nullptr);
                return makeVfxExtraPso(_vfxMeshShaders, _vfxMeshFailed, "VSVfxMesh", "PSVfxMeshLit", 0x3E5D1C78ull, L"VfxMesh",
                                       rtvFormats, rtvCount, sampleCount, dsvFormat, true, &source);
            }
            return makeVfxExtraPso(_vfxMeshShaders, _vfxMeshFailed, "VSVfxMesh", "PSVfxMeshLit", 0x3E5D1C78ull, L"VfxMesh",
                                   rtvFormats, rtvCount, sampleCount, dsvFormat, true);
        }

        // ==============================================================
        // v5.4 VX4 : 光 / 歪み / 自分のシェーダーの VFX の粒 (乗算済みアルファ・深度なし)
        // ==============================================================
        std::string Pipeline::vfxSceneSource(const std::string* customSource)const
        {
            std::ifstream scene(DEFAULT_SHADER_PATH, std::ios::binary);
            std::ifstream vfx(VFX_DRAW_SHADER_PATH, std::ios::binary);
            if (!scene || !vfx) return std::string();
            std::string source((std::istreambuf_iterator<char>(scene)), std::istreambuf_iterator<char>());
            source += "\n";
            if (customSource) { source += *customSource; source += "\n#line 1 \"vfxDraw.shader\"\n#define VFX_CUSTOM_SURFACE 1\n"; }
            source += "#define VFX_WITH_SCENE 1\n";
            source.append((std::istreambuf_iterator<char>(vfx)), std::istreambuf_iterator<char>());
            return source;
        }

        ID3D12PipelineState* Pipeline::GetVfxLitPso(bool ribbon, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount)
        {
            auto& shaders = ribbon ? _vfxRibbonLitShaders : _vfxLitShaders;
            bool& failed  = ribbon ? _vfxRibbonLitFailed : _vfxLitFailed;
            const char* vs = ribbon ? "VSVfxRibbon" : "VSVfx";
            const uint64_t seed = ribbon ? 0x7B1B0A54ull : 0x5F1C0D3Bull;
            if (!shaders && !failed)
            {
                const std::string source = vfxSceneSource(nullptr);
                return makeVfxExtraPso(shaders, failed, vs, "PSVfxLit", seed, L"VfxLit", rtvFormats, rtvCount, sampleCount, DXGI_FORMAT_UNKNOWN, false, &source);
            }
            return makeVfxExtraPso(shaders, failed, vs, "PSVfxLit", seed, L"VfxLit", rtvFormats, rtvCount, sampleCount, DXGI_FORMAT_UNKNOWN, false);
        }

        ID3D12PipelineState* Pipeline::GetVfxDistortPso(bool ribbon, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount)
        {
            return ribbon
                ? makeVfxExtraPso(_vfxRibbonDistortShaders, _vfxRibbonDistortFailed, "VSVfxRibbon", "PSVfxDistort", 0x7B1B0A55ull, L"VfxDistort", rtvFormats, rtvCount, sampleCount, DXGI_FORMAT_UNKNOWN, false)
                : makeVfxExtraPso(_vfxDistortShaders, _vfxDistortFailed, "VSVfx", "PSVfxDistort", 0x5F1C0D3Cull, L"VfxDistort", rtvFormats, rtvCount, sampleCount, DXGI_FORMAT_UNKNOWN, false);
        }

        ID3D12PipelineState* Pipeline::GetVfxCustomPso(uint32_t customShader, bool ribbon, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount)
        {
            if (customShader == 0 || customShader > _customShaders.size() || !_customShaders[customShader - 1]) return nullptr;
            const CustomShader& custom = *_customShaders[customShader - 1];
            uint64_t id = (static_cast<uint64_t>(customShader) << 33) | (static_cast<uint64_t>(custom.Version) << 1) | (ribbon ? 1u : 0u);
            auto& entry = _vfxCustomShaders[id];
            if (!entry) entry = std::make_unique<VfxCustomShaders>();
            if (entry->Failed) return nullptr;
            const uint64_t seed = fnv1a(&id, sizeof(id), 0xC0570FFFull);
            if (!entry->Shaders)
            {
                const std::string source = vfxSceneSource(&custom.Source);
                return makeVfxExtraPso(entry->Shaders, entry->Failed, ribbon ? "VSVfxRibbon" : "VSVfx", "PSVfxCustom", seed, L"VfxCustom",
                                       rtvFormats, rtvCount, sampleCount, DXGI_FORMAT_UNKNOWN, false, &source);
            }
            return makeVfxExtraPso(entry->Shaders, entry->Failed, ribbon ? "VSVfxRibbon" : "VSVfx", "PSVfxCustom", seed, L"VfxCustom",
                                   rtvFormats, rtvCount, sampleCount, DXGI_FORMAT_UNKNOWN, false);
        }

        RHI_RESULT Pipeline::MakeCustomPipeline(const std::wstring& vsPath, const std::string& vsEntry, const std::wstring& psPath, const std::string& psEntry)
        {
            if (!_shaderCompiler) return RHI_FAILED_INITIALIZED;

            // シェーダーのコンパイルの確認まで (DXC / FXC、ディスクキャッシュあり)
            Shader::CompiledShader vs, ps;
            // 以前は FXC に vs_6_0 / ps_6_0 を渡していたため必ず失敗していた (1-14)。今は使えるコンパイラに合わせてターゲットを選ぶ
            if (!_shaderCompiler->Compile(vsPath, vsEntry, Shader::Stage::Vertex, vs)) return RHI_FAILED_COMPILED_SHADER;
            if (!_shaderCompiler->Compile(psPath, psEntry, Shader::Stage::Pixel,  ps)) return RHI_FAILED_COMPILED_SHADER;

            // TODO : PSO を作って _customPipeline に登録する (_pipelineCache->GetOrCreateGraphicsPipeline を使う)
            return RHI_SUCCEEDED;
        }
	}
}

/************************************
* End of file
************************************/
