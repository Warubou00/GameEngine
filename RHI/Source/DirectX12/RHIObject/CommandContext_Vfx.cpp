
/***********************************************************************************
* @file    CommandContext_Vfx.cpp
* @brief   RHI CommandContext : VFX (VisualEffect) の粒 (v5.1 VX1)
* @details GPU パーティクル (CommandContext_Particles.cpp) と同じしくみの別の池。
*          粒 80byte (16byte × 5 枚)、エミッター 256byte (曲線 / グラデーションは LUT の番号)、描画用 48byte
*          (テクスチャ / フリップブック / 向き / ソフトの距離はエミッターの RenderBits を描画用の記録に写す)
*          今の ParticleEmitter の道 (UpdateParticles / DrawParticles) は変えない。ソートの命令だけ共通 (recordParticleSort)
*
*          描画パスの命令 (C# の RenderPipeline が積む)
*            UpdateVfx : エミッター (+ 変わった LUT) を VRAM へ → ClearCounts → Begin → Emit → Simulate (DispatchIndirect)
*                        → Finish → (ソート) → 数の読み戻し
*            DrawVfx   : ExecuteIndirect (DrawIndexedInstanced 1 回 = 四角 × 映る数)
*          シェーダー : vfxSim.shader / vfxDraw.shader。設計 : .claud/log/v6.0.0.0_vfx_design_2026-12-05.txt
*
* @author  Keigo Onari
* @date    2026/12/05
* @version v_5.1.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/


/******************************************************************
* Include Headers
******************************************************************/
#include "CommandContext.h"

#include "Device.h"
#include "Pipeline.h"
#include "Buffer.h"

#include "../Object/dx12_device.h"
#include "../Object/dx12_graphicsCommandList.h"
#include "../Object/dx12_resourceBuffer.h"
#include "../Object/dx12_descriptorHeap.h"   // v5.3 VX3 : Mesh の粒で深度 (DSV) を付ける
#include "../dx12_descriptorHeapManager.h"

#include <algorithm>
#include <cstring>
#include <DirectXMath.h>

#include "../../Core/Source/Log/logger.h"

namespace RHI
{
	namespace ObjectInterface
	{
		namespace
		{
			D3D12_RESOURCE_BARRIER vfxTransition(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
			{
				D3D12_RESOURCE_BARRIER barrier = {};
				barrier.Type                   = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
				barrier.Transition.pResource   = resource;
				barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
				barrier.Transition.StateBefore = before;
				barrier.Transition.StateAfter  = after;
				return barrier;
			}

			void vfxUavBarrier(ID3D12GraphicsCommandList* cmdList)
			{
				D3D12_RESOURCE_BARRIER barrier = {};
				barrier.Type          = D3D12_RESOURCE_BARRIER_TYPE_UAV;
				barrier.UAV.pResource = nullptr;
				cmdList->ResourceBarrier(1, &barrier);
			}

			// vfxSim.shader の cbuffer VfxConstants と同じ並び (ルート定数 16 個。particleSim.shader の物と同じ場所)
			struct VfxConstants
			{
				float    DeltaTime;
				uint32_t EmitterCount;
				uint32_t SpawnRequested;
				uint32_t Capacity;
				uint32_t FrameSeed;
				uint32_t SimFlags;
				float    CollisionThickness;
				float    Time;
				uint32_t SortK;
				uint32_t SortJ;
				uint32_t SortLevels;
				uint32_t RibbonStamp;        // v5.3 VX3 : UpdateVfx の回数 (Ribbon の点に書く。以前は Padding0)
				float    PreviewCamera[3];   // v5.2 : プレビューのカメラ (半透明の並べ替えの鍵)
				float    PreviewFloorY;      // v5.2 : プレビューの床
			};
			static_assert(sizeof(VfxConstants) == Pipeline::PARTICLE_CONSTANT_COUNT * sizeof(uint32_t), "VfxConstants size mismatch");

			constexpr UINT64 VFX_PARTICLE_STRIDE = 80;     // 16byte × 5 枚 (vfxSim.shader の VFX_LOAD)
			constexpr UINT64 VFX_DRAW_STRIDE     = 48;     // 描画用 (vfxSim.shader の storeDrawData)
			constexpr UINT64 VFX_COUNTERS_SIZE   = 256;
			constexpr UINT64 VFX_ARGS_SIZE       = 256;
			constexpr UINT64 VFX_ARGS_DRAW       = 16;
			constexpr UINT64 VFX_ARGS_MESH       = 64;     // v5.3 VX3 : Mesh の粒の描画の引数 (20byte × MAX_VFX_MESHES。vfxSim.shader の ARGS_MESH)
			constexpr UINT64 VFX_ARGS_MESH_STRIDE = 20;
			constexpr UINT64 VFX_RIBBON_STRIDE   = 48;     // v5.3 VX3 : Ribbon の点 (vfxSim.shader の storeRibbon)
			constexpr UINT64 VFX_MESH_ARGS_UPLOAD = 128;   // 1 フレーム分の Mesh の引数の雛形
			constexpr UINT64 VFX_LUT_ROW_BYTES   = RHI::VFX_LUT_SAMPLES * sizeof(float) * 4;
			constexpr uint32_t VFX_LUT_MIN_ROWS  = 64;
			// v5.5 VX5 : 自分のモジュール
			constexpr UINT64 VFX_ATTR_STRIDE     = 32;     // 粒ごとの自分の値 (uint4 × 2 枚)
			constexpr UINT64 VFX_CUSTOM_BYTES    = static_cast<UINT64>(RHI::MAX_VFX_CUSTOM_EMITTERS) * RHI::VFX_CUSTOM_PARAMS_PER_EMITTER * 16;
			constexpr uint32_t VFX_POINTS_MIN    = 1024;
			// v5.6 VX6 : 当たりと力
			constexpr UINT64 VFX_WORLD_BYTES     = static_cast<UINT64>(RHI::MAX_VFX_WORLD_VECTORS) * 16;
			constexpr uint32_t VFX_VOLUMES_MIN   = 1024;
			constexpr uint32_t VFX_SORT_K_CONSTANT = 8;    // VfxConstants の SortK の場所 (CSVfxCustom ではカーネルのスロット)
			// v5.7 VX7 : イベント
			constexpr UINT64 VFX_EVENT_STRIDE      = 32;
			constexpr UINT64 VFX_EVENTS_BYTES      = static_cast<UINT64>(RHI::MAX_VFX_EVENTS + RHI::MAX_VFX_CPU_EVENTS) * VFX_EVENT_STRIDE;
			constexpr UINT64 VFX_CPU_EVENTS_OFFSET = static_cast<UINT64>(RHI::MAX_VFX_EVENTS) * VFX_EVENT_STRIDE;
			constexpr UINT64 VFX_CPU_EVENTS_BYTES  = static_cast<UINT64>(RHI::MAX_VFX_CPU_EVENTS) * VFX_EVENT_STRIDE;
			constexpr UINT64 VFX_SEEK_BYTES        = static_cast<UINT64>(RHI::MAX_VFX_SEEK_ENTRIES) * sizeof(RHI::VfxEmitterData);
			constexpr uint32_t VFX_SORT_LEVELS_CONSTANT = 10;   // VfxConstants の SortLevels の場所 (Seek の刻みの CSVfxEmit ではエミッター + 1)
			constexpr uint32_t VFX_SIM_STEP   = 4;   // vfxSim.shader の FRAME_STEP
			constexpr uint32_t VFX_SIM_EVENTS = 8;   // vfxSim.shader の FRAME_EVENTS
			// 読み戻し : 数 (v5.7 から 11 個 44byte。以前は 6 個 24byte) を先頭 64byte に、その後ろにエミッターごとの数
			constexpr UINT64 VFX_READBACK_COUNTERS = 44;
			constexpr UINT64 VFX_READBACK_ALIVE    = 64;
			// v5.8 VX8 : エミッターごとの範囲 (uint × 6。_vfxAlive の後ろ = vfxSim.shader の VFX_BOUNDS_BASE)
			constexpr UINT64 VFX_BOUNDS_OFFSET     = sizeof(uint32_t) * RHI::MAX_VFX_EMITTERS;
			constexpr UINT64 VFX_BOUNDS_STRIDE     = sizeof(uint32_t) * 6;
			constexpr UINT64 VFX_READBACK_BOUNDS   = VFX_READBACK_ALIVE + sizeof(uint32_t) * RHI::MAX_VFX_EMITTERS;
			constexpr UINT64 VFX_READBACK_STRIDE   = VFX_READBACK_BOUNDS + VFX_BOUNDS_STRIDE * RHI::MAX_VFX_EMITTERS;

			// 順序の付く uint → float (vfxSim.shader の orderedBits の逆)
			float vfxOrderedFloat(uint32_t u)
			{
				const uint32_t bits = (u & 0x80000000u) != 0 ? (u & 0x7FFFFFFFu) : ~u;
				float f;
				std::memcpy(&f, &bits, sizeof(f));
				return f;
			}

			uint32_t vfxNextPowerOfTwo(uint32_t value)
			{
				uint32_t result = 1;
				while (result < value && result < 0x80000000u) result <<= 1;
				return result;
			}
		}

		// ==============================================================
		// 作成 / 破棄
		// ==============================================================

		void CommandContext::SetVfxCapacity(uint32_t capacity)
		{
			if (capacity > 0)
			{
				capacity = (std::min)(capacity, RHI::MAX_VFX_CAPACITY);
				capacity = (std::max)(vfxNextPowerOfTwo(capacity), Pipeline::PARTICLE_SORT_GROUP);
			}
			if (capacity == _vfxCapacity) return;

			// 使用中のバッファを消さないよう、GPU の完了を待ってから作り直す (フレームの記録の外で呼ばれる)
			WaitForGpu();
			releaseVfxBuffers();
			if (capacity == 0) return;
			if (!createVfxBuffers(capacity))
			{
				Core::Logger::Log("[CommandContext] Failed create VFX buffers. VFX disabled.");
				releaseVfxBuffers();
			}
		}

		bool CommandContext::createVfxBuffers(uint32_t capacity)
		{
			ID3D12Device* device = _device->GetDevice()->GetDevice();
			auto make = [&](ParticleBuffer& target, UINT64 size, D3D12_RESOURCE_FLAGS flags, const wchar_t* name) -> bool
			{
				target.Resource = std::make_unique<DirectX12::ResourceBuffer>();
				target.State    = D3D12_RESOURCE_STATE_COMMON;
				if (FAILED(target.Resource->Create(device, size, D3D12_HEAP_TYPE_DEFAULT, flags))) return false;
				target.Resource->Get()->SetName(name);
				return true;
			};
			const auto uav = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
			if (!make(_vfxData[0],   capacity * VFX_PARTICLE_STRIDE, uav, L"VfxParticles0"))  return false;
			if (!make(_vfxData[1],   capacity * VFX_PARTICLE_STRIDE, uav, L"VfxParticles1"))  return false;
			if (!make(_vfxKeys,      capacity * sizeof(uint32_t) * 2, uav, L"VfxKeys"))       return false;
			if (!make(_vfxSorted,    capacity * sizeof(uint32_t) * 2, uav, L"VfxSorted"))     return false;
			if (!make(_vfxDrawData,  capacity * VFX_DRAW_STRIDE, uav, L"VfxDrawData"))        return false;
			if (!make(_vfxCounters,  VFX_COUNTERS_SIZE, uav, L"VfxCounters"))                 return false;
			if (!make(_vfxArgs,      VFX_ARGS_SIZE, uav, L"VfxArgs"))                         return false;
			if (!make(_vfxEmitters,  sizeof(RHI::VfxEmitterData) * RHI::MAX_VFX_EMITTERS, D3D12_RESOURCE_FLAG_NONE, L"VfxEmitters")) return false;
			if (!make(_vfxSortBins,  sizeof(uint32_t) * Pipeline::PARTICLE_SORT_BUCKETS, uav, L"VfxSortBins")) return false;
			if (!make(_vfxAlive,     sizeof(uint32_t) * RHI::MAX_VFX_EMITTERS * 7, uav, L"VfxEmitterAlive")) return false;   // v5.8 VX8 : 後ろに範囲 (× 6)
			if (!make(_vfxRibbon,    RHI::MAX_VFX_RIBBON_SLOTS * VFX_RIBBON_STRIDE, uav, L"VfxRibbon")) return false;        // v5.3 VX3
			if (!make(_vfxMeshList,  RHI::MAX_VFX_MESH_PARTICLES * sizeof(uint32_t) * 2, uav, L"VfxMeshList")) return false;
			if (!make(_vfxEvents,    VFX_EVENTS_BYTES, uav, L"VfxEvents")) return false;   // v5.7 VX7
			_vfxEventReadback = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxEventReadback->Create(device, VFX_CPU_EVENTS_BYTES * FRAME_COUNT, D3D12_HEAP_TYPE_READBACK))) return false;
			_vfxMeshArgsUpload = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxMeshArgsUpload->Create(device, VFX_MESH_ARGS_UPLOAD * FRAME_COUNT, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(_vfxMeshArgsUpload->Map())) return false;

			_vfxEmitterUpload = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxEmitterUpload->Create(device, sizeof(RHI::VfxEmitterData) * RHI::MAX_VFX_EMITTERS * FRAME_COUNT, D3D12_HEAP_TYPE_UPLOAD)) ||
				FAILED(_vfxEmitterUpload->Map()))
			{
				return false;
			}
			_vfxQuadIndices = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxQuadIndices->Create(device, 16, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(_vfxQuadIndices->Map())) return false;
			static const uint16_t QUAD_INDICES[6] = { 0, 1, 2, 0, 2, 3 };
			std::memcpy(_vfxQuadIndices->GetMappedData(), QUAD_INDICES, sizeof(QUAD_INDICES));
			_vfxQuadIndices->Unmap();

			_vfxReadback = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxReadback->Create(device, VFX_READBACK_STRIDE * FRAME_COUNT, D3D12_HEAP_TYPE_READBACK))) return false;

			// v5.5 VX5 : エミッターごとの値 (いつも作る : t3 に何か付けておく)
			_vfxCustomUpload = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxCustomUpload->Create(device, VFX_CUSTOM_BYTES * FRAME_COUNT, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(_vfxCustomUpload->Map())) return false;

			_vfxCapacity = capacity;
			_vfxLutCapacity = 0;
			if (!ensureVfxLutCapacity(_vfxLutRows)) return false;
			_vfxPointsCapacity = 0;
			if (!ensureVfxPointsCapacity(static_cast<uint32_t>(_vfxPointsData.size() / 4))) return false;
			_vfxPointsPending = 1;
			if ((_vfxCustomFlags & RHI::VFX_CUSTOM_ATTRIBUTES) != 0 && !ensureVfxAttributes()) return false;
			// v5.6 VX6 : 当たりと力の世界 (いつも作る : t5 に何か付けておく) / 体積
			_vfxWorldUpload = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxWorldUpload->Create(device, VFX_WORLD_BYTES * FRAME_COUNT, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(_vfxWorldUpload->Map())) return false;
			_vfxVolumesCapacity = 0;
			if (!ensureVfxVolumesCapacity(static_cast<uint32_t>(_vfxVolumesData.size() / 2))) return false;
			_vfxVolumesPending = 1;

			_vfxNeedInit        = true;
			_vfxInput           = 0;
			_vfxEverUpdated     = false;
			_vfxAliveCountRead  = 0xFFFFFFFFu;
			_vfxLutPending      = 1;   // 表を写し直す (作り直したので空)
			for (uint32_t i = 0; i < FRAME_COUNT; ++i)
			{
				_vfxReadbackRecorded[i] = false;
				_vfxReadbackBounds[i]   = false;   // v5.8 VX8
				_vfxSpawnHistory[i]     = 0;
				_vfxEventReadbackRecorded[i] = false;
			}
			_vfxEventStats     = RHI::VfxEventStats();
			_vfxEventsRead.clear();
			_vfxStats          = RHI::VfxStats();
			_vfxStats.Capacity = capacity;

			char message[128] = {};
			sprintf_s(message, "[CommandContext] VFX particles : capacity %u (%.1f MB)", capacity,
				static_cast<double>(capacity * (VFX_PARTICLE_STRIDE * 2 + VFX_DRAW_STRIDE + sizeof(uint32_t) * 4)) / (1024.0 * 1024.0));
			Core::Logger::Log(message);
			return true;
		}

		bool CommandContext::ensureVfxLutCapacity(uint32_t rows)
		{
			// 表は行が増えた時だけ作り直す (エディターでアセットを足した時など)。VFX のバッファが無い時は作らない (作る時に呼ぶ)
			if (_vfxCapacity == 0) return true;
			const uint32_t wanted = vfxNextPowerOfTwo((std::max)(rows, VFX_LUT_MIN_ROWS));
			if (wanted <= _vfxLutCapacity) return true;

			if (_vfxLutCapacity > 0) WaitForGpu();   // 使っている表を消す前に (フレームの記録の外で呼ばれる)
			ID3D12Device* device = _device->GetDevice()->GetDevice();
			_vfxLut.Resource = std::make_unique<DirectX12::ResourceBuffer>();
			_vfxLut.State    = D3D12_RESOURCE_STATE_COMMON;
			if (FAILED(_vfxLut.Resource->Create(device, wanted * VFX_LUT_ROW_BYTES, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_FLAG_NONE))) return false;
			_vfxLut.Resource->Get()->SetName(L"VfxLut");
			if (_vfxLutUpload) _vfxLutUpload->Unmap();
			_vfxLutUpload = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxLutUpload->Create(device, wanted * VFX_LUT_ROW_BYTES * FRAME_COUNT, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(_vfxLutUpload->Map())) return false;
			_vfxLutCapacity = wanted;
			_vfxLutPending  = 1;
			return true;
		}

		// v5.5 VX5 : 点の表 (増えた時だけ作り直す。VFX のバッファが無い時は作らない)
		bool CommandContext::ensureVfxPointsCapacity(uint32_t count)
		{
			if (_vfxCapacity == 0) return true;
			const uint32_t wanted = vfxNextPowerOfTwo((std::max)((std::min)(count, RHI::MAX_VFX_POINTS), VFX_POINTS_MIN));
			if (wanted <= _vfxPointsCapacity) return true;
			if (_vfxPointsCapacity > 0) WaitForGpu();   // フレームの記録の外で呼ばれる
			ID3D12Device* device = _device->GetDevice()->GetDevice();
			_vfxPoints.Resource = std::make_unique<DirectX12::ResourceBuffer>();
			_vfxPoints.State    = D3D12_RESOURCE_STATE_COMMON;
			if (FAILED(_vfxPoints.Resource->Create(device, static_cast<UINT64>(wanted) * 16, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_FLAG_NONE))) return false;
			_vfxPoints.Resource->Get()->SetName(L"VfxPoints");
			if (_vfxPointsUpload) _vfxPointsUpload->Unmap();
			_vfxPointsUpload = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxPointsUpload->Create(device, static_cast<UINT64>(wanted) * 16 * FRAME_COUNT, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(_vfxPointsUpload->Map())) return false;
			_vfxPointsCapacity = wanted;
			_vfxPointsPending  = 1;
			return true;
		}

		// v5.6 VX6 : 体積の中身 (増えた時だけ作り直す)
		bool CommandContext::ensureVfxVolumesCapacity(uint32_t count)
		{
			if (_vfxCapacity == 0) return true;
			const uint32_t wanted = vfxNextPowerOfTwo((std::max)((std::min)(count, RHI::MAX_VFX_VOLUME_VOXELS), VFX_VOLUMES_MIN));
			if (wanted <= _vfxVolumesCapacity) return true;
			if (_vfxVolumesCapacity > 0) WaitForGpu();
			ID3D12Device* device = _device->GetDevice()->GetDevice();
			_vfxVolumes.Resource = std::make_unique<DirectX12::ResourceBuffer>();
			_vfxVolumes.State    = D3D12_RESOURCE_STATE_COMMON;
			if (FAILED(_vfxVolumes.Resource->Create(device, static_cast<UINT64>(wanted) * 8, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_FLAG_NONE))) return false;
			_vfxVolumes.Resource->Get()->SetName(L"VfxVolumes");
			if (_vfxVolumesUpload) _vfxVolumesUpload->Unmap();
			_vfxVolumesUpload = std::make_unique<DirectX12::ResourceBuffer>();
			if (FAILED(_vfxVolumesUpload->Create(device, static_cast<UINT64>(wanted) * 8, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(_vfxVolumesUpload->Map())) return false;
			_vfxVolumesCapacity = wanted;
			_vfxVolumesPending  = 1;
			return true;
		}

		// v5.5 VX5 : 粒ごとの自分の値 (初めて使う時に作る。容量 × 32byte × 2)
		bool CommandContext::ensureVfxAttributes()
		{
			if (_vfxCapacity == 0 || _vfxAttr[0].Resource) return true;
			ID3D12Device* device = _device->GetDevice()->GetDevice();
			for (uint32_t i = 0; i < 2; ++i)
			{
				_vfxAttr[i].Resource = std::make_unique<DirectX12::ResourceBuffer>();
				_vfxAttr[i].State    = D3D12_RESOURCE_STATE_COMMON;
				if (FAILED(_vfxAttr[i].Resource->Create(device, _vfxCapacity * VFX_ATTR_STRIDE, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS)))
				{
					_vfxAttr[0].Resource.reset();
					_vfxAttr[1].Resource.reset();
					return false;
				}
				_vfxAttr[i].Resource->Get()->SetName(i == 0 ? L"VfxAttributes0" : L"VfxAttributes1");
			}
			char message[128] = {};
			sprintf_s(message, "[CommandContext] VFX custom attributes : %.1f MB", static_cast<double>(_vfxCapacity * VFX_ATTR_STRIDE * 2) / (1024.0 * 1024.0));
			Core::Logger::Log(message);
			return true;
		}

		void CommandContext::releaseVfxBuffers()
		{
			for (ParticleBuffer* target : { &_vfxData[0], &_vfxData[1], &_vfxKeys, &_vfxSorted, &_vfxDrawData, &_vfxCounters, &_vfxArgs,
			                                &_vfxEmitters, &_vfxSortBins, &_vfxAlive, &_vfxLut, &_vfxRibbon, &_vfxMeshList,
			                                &_vfxAttr[0], &_vfxAttr[1], &_vfxPoints, &_vfxVolumes, &_vfxEvents })
			{
				target->Resource.reset();
				target->State = D3D12_RESOURCE_STATE_COMMON;
			}
			_vfxEventReadback.reset();   // v5.7 VX7
			if (_vfxSeekUpload) _vfxSeekUpload->Unmap();
			_vfxSeekUpload.reset();
			if (_vfxPointsUpload) _vfxPointsUpload->Unmap();
			_vfxPointsUpload.reset();
			if (_vfxCustomUpload) _vfxCustomUpload->Unmap();
			_vfxCustomUpload.reset();
			if (_vfxWorldUpload) _vfxWorldUpload->Unmap();
			_vfxWorldUpload.reset();
			if (_vfxVolumesUpload) _vfxVolumesUpload->Unmap();
			_vfxVolumesUpload.reset();
			_vfxVolumesCapacity = 0;
			_vfxPointsCapacity = 0;
			if (_vfxMeshArgsUpload) _vfxMeshArgsUpload->Unmap();
			_vfxMeshArgsUpload.reset();
			if (_vfxEmitterUpload) _vfxEmitterUpload->Unmap();
			_vfxEmitterUpload.reset();
			if (_vfxLutUpload) _vfxLutUpload->Unmap();
			_vfxLutUpload.reset();
			_vfxReadback.reset();
			_vfxQuadIndices.reset();
			_vfxCapacity    = 0;
			_vfxLutCapacity = 0;
			_vfxEverUpdated = false;
			_vfxStats       = RHI::VfxStats();
			_vfxAliveRead.clear();
			_vfxBoundsRead.clear();   // v5.8 VX8
		}

		// ==============================================================
		// C# から (毎フレーム / 変わった時)
		// ==============================================================

		void CommandContext::SetVfxLut(const float* rgba, uint32_t rows)
		{
			if (!rgba) rows = 0;
			_vfxLutData.assign(rgba, rgba + static_cast<size_t>(rows) * RHI::VFX_LUT_SAMPLES * 4);
			_vfxLutRows = rows;
			if (!ensureVfxLutCapacity(rows))
			{
				Core::Logger::Log("[CommandContext] Failed create VFX LUT.");
				releaseVfxBuffers();
				return;
			}
			_vfxLutPending = 1;
		}

		void CommandContext::SetVfxEmitters(const RHI::VfxEmitterData* emitters, uint32_t count, const RHI::VfxFrameSettings& settings)
		{
			count = (std::min)(emitters ? count : 0u, RHI::MAX_VFX_EMITTERS);
			_vfxEmitterData.assign(emitters, emitters + count);
			_vfxSettings = settings;
			++_vfxFrameNumber;

			// 発生のスレッド → エミッター : 前のエミッターまでの出す数の合計 (CSVfxEmit が二分探索する)
			uint64_t total = 0;
			_vfxHasAlpha = false;
			_vfxHasMesh  = false;
			_vfxHasEvents = false;
			_vfxHasNotify = false;
			_vfxHasBounds = false;
			for (auto& emitter : _vfxEmitterData)
			{
				if ((emitter.Flags & RHI::VFX_EMITTER_BOUNDS) != 0) _vfxHasBounds = true;   // v5.8 VX8
				// v5.7 VX7 : イベント (子のエミッターのリンク / CPU へ)
				for (uint32_t link : emitter.EventLinks) if ((link & 0xFFFFu) != 0) _vfxHasEvents = true;
				if (emitter.EventNotify != 0) _vfxHasNotify = true;
				if ((emitter.Flags & RHI::VFX_EMITTER_ALPHA) != 0) _vfxHasAlpha = true;
				if (emitter.RenderType == RHI::VFX_RENDER_MESH) _vfxHasMesh = true;   // v5.3 VX3
				emitter.SpawnOffset = static_cast<uint32_t>((std::min)(total, static_cast<uint64_t>(0xFFFFFFFFu)));
				total += emitter.SpawnCount;
			}
			_vfxSpawnRequested = static_cast<uint32_t>((std::min)(total, static_cast<uint64_t>(_vfxCapacity)));
		}

		// v5.5 VX5 : 自分のモジュール (毎フレーム。C# の VisualEffectSystem)
		void CommandContext::SetVfxCustom(const uint32_t* kernels, uint32_t kernelCount, const float* params, uint32_t paramCount, uint32_t flags)
		{
			for (uint32_t i = 0; i < RHI::MAX_VFX_KERNELS; ++i) _vfxKernelIds[i] = kernels && i < kernelCount ? kernels[i] : 0u;
			paramCount = (std::min)(params ? paramCount : 0u, RHI::MAX_VFX_CUSTOM_EMITTERS * RHI::VFX_CUSTOM_PARAMS_PER_EMITTER);
			_vfxCustomParams.assign(params, params + static_cast<size_t>(paramCount) * 4);
			_vfxCustomParamCount = paramCount;
			_vfxCustomFlags = flags;
			if ((flags & RHI::VFX_CUSTOM_ATTRIBUTES) != 0 && !ensureVfxAttributes())
			{
				Core::Logger::Log("[CommandContext] Failed create VFX custom attributes.");
				_vfxCustomFlags &= ~static_cast<uint32_t>(RHI::VFX_CUSTOM_ATTRIBUTES);
			}
		}

		void CommandContext::SetVfxPoints(const float* points, uint32_t count)
		{
			count = (std::min)(points ? count : 0u, RHI::MAX_VFX_POINTS);
			_vfxPointsData.assign(points, points + static_cast<size_t>(count) * 4);
			if (!ensureVfxPointsCapacity(count))
			{
				Core::Logger::Log("[CommandContext] Failed create VFX points.");
				releaseVfxBuffers();
				return;
			}
			_vfxPointsPending = 1;
		}

		// v5.6 VX6 : 当たりと力の世界 (毎フレーム。C# の VisualEffectSystem)
		// v5.7 VX7 : Seek の刻み (steps = [刻み][slotCount]。SpawnOffset はここで刻みの中の場所にする)
		void CommandContext::SetVfxSeek(const uint32_t* slots, uint32_t slotCount, const RHI::VfxEmitterData* steps, uint32_t stepCount, float stepDeltaTime)
		{
			_vfxSeekSlots.clear();
			_vfxSeekData.clear();
			_vfxSeekSteps = 0;
			if (!slots || !steps || slotCount == 0 || stepCount == 0 || stepDeltaTime <= 0.0f) return;
			stepCount = (std::min)(stepCount, RHI::MAX_VFX_SEEK_STEPS);
			if (static_cast<uint64_t>(stepCount) * slotCount > RHI::MAX_VFX_SEEK_ENTRIES) stepCount = RHI::MAX_VFX_SEEK_ENTRIES / slotCount;
			if (stepCount == 0) return;
			_vfxSeekSlots.assign(slots, slots + slotCount);
			_vfxSeekData.assign(steps, steps + static_cast<size_t>(stepCount) * slotCount);
			for (uint32_t s = 0; s < stepCount; ++s)
			{
				uint32_t offset = 0;
				for (uint32_t k = 0; k < slotCount; ++k)
				{
					auto& data = _vfxSeekData[static_cast<size_t>(s) * slotCount + k];
					data.SpawnOffset = offset;
					offset += data.SpawnCount;
				}
			}
			_vfxSeekSteps     = stepCount;
			_vfxSeekDeltaTime = stepDeltaTime;
		}

		uint32_t CommandContext::GetVfxEvents(RHI::VfxEventRecord* outEvents, uint32_t capacity, RHI::VfxEventStats* outStats)const
		{
			if (outStats) *outStats = _vfxEventStats;
			if (!outEvents) return 0;
			const uint32_t n = (std::min)(capacity, static_cast<uint32_t>(_vfxEventsRead.size()));
			if (n > 0) std::memcpy(outEvents, _vfxEventsRead.data(), n * sizeof(RHI::VfxEventRecord));
			return n;
		}

		void CommandContext::SetVfxWorld(const float* data, uint32_t count)
		{
			count = (std::min)(data ? count : 0u, RHI::MAX_VFX_WORLD_VECTORS);
			_vfxWorldData.assign(data, data + static_cast<size_t>(count) * 4);
		}

		// v5.6 VX6 : 体積の中身 (変わった時だけ)
		void CommandContext::SetVfxVolumes(const uint32_t* data, uint32_t count)
		{
			count = (std::min)(data ? count : 0u, RHI::MAX_VFX_VOLUME_VOXELS);
			_vfxVolumesData.assign(data, data + static_cast<size_t>(count) * 2);
			if (!ensureVfxVolumesCapacity(count))
			{
				Core::Logger::Log("[CommandContext] Failed create VFX volumes.");
				releaseVfxBuffers();
				return;
			}
			_vfxVolumesPending = 1;
		}

		// v5.3 VX3 : Mesh の粒のメッシュ (SceneRenderer がモデルのサブメッシュから作る。毎フレーム)
		void CommandContext::SetVfxMeshes(const RHI::VfxMeshRange* meshes, uint32_t count)
		{
			_vfxMeshCount = (std::min)(meshes ? count : 0u, RHI::MAX_VFX_MESHES);
			for (uint32_t i = 0; i < RHI::MAX_VFX_MESHES; ++i) _vfxMeshes[i] = i < _vfxMeshCount ? meshes[i] : RHI::VfxMeshRange();
		}

		// v5.8 VX8 : エミッターごとの粒の範囲 (6 float。測っていない / 粒が無い時は 最小 > 最大)
		uint32_t CommandContext::GetVfxEmitterBounds(float* outBounds, uint32_t count)const
		{
			if (!outBounds) return 0;
			const uint32_t n = (std::min)(count, static_cast<uint32_t>(_vfxBoundsRead.size() / 6));
			if (n > 0) std::memcpy(outBounds, _vfxBoundsRead.data(), sizeof(float) * 6 * n);
			return n;
		}

		uint32_t CommandContext::GetVfxEmitterAlive(uint32_t* outCounts, uint32_t count)const
		{
			if (!outCounts) return 0;
			const uint32_t n = (std::min)(count, static_cast<uint32_t>(_vfxAliveRead.size()));
			if (n > 0) std::memcpy(outCounts, _vfxAliveRead.data(), n * sizeof(uint32_t));
			return n;
		}

		// ==============================================================
		// 読み戻し (RenderStart : このフレームの FrameContext を GPU が使い終わった後)
		// ==============================================================

		void CommandContext::readVfxResults()
		{
			for (ParticleBuffer* target : { &_vfxData[0], &_vfxData[1], &_vfxKeys, &_vfxSorted, &_vfxDrawData, &_vfxCounters, &_vfxArgs,
			                                &_vfxEmitters, &_vfxSortBins, &_vfxAlive, &_vfxLut, &_vfxRibbon, &_vfxMeshList,
			                                &_vfxAttr[0], &_vfxAttr[1], &_vfxPoints, &_vfxVolumes, &_vfxEvents })
			{
				target->State = D3D12_RESOURCE_STATE_COMMON;
			}
			if (_currentPipeline) _currentPipeline->TickVfxKernels();   // v5.5 VX5 : 外したカーネルは GPU が使い終わってから消す
			_vfxUpdated = false;
			if (_vfxCapacity == 0) return;

			if (_vfxReadbackRecorded[_frameIndex] && _vfxReadback)
			{
				const uint32_t emitters = _vfxReadbackEmitters[_frameIndex];
				void* mapped = nullptr;
				const bool bounds = _vfxReadbackBounds[_frameIndex];
				const D3D12_RANGE readRange = { VFX_READBACK_STRIDE * _frameIndex,
				                                VFX_READBACK_STRIDE * _frameIndex + (bounds ? VFX_READBACK_BOUNDS + VFX_BOUNDS_STRIDE * emitters : VFX_READBACK_ALIVE + sizeof(uint32_t) * emitters) };
				if (SUCCEEDED(_vfxReadback->Get()->Map(0, &readRange, &mapped)))
				{
					const uint8_t*  base     = static_cast<const uint8_t*>(mapped) + readRange.Begin;
					const uint32_t* counters = reinterpret_cast<const uint32_t*>(base);
					_vfxAliveCountRead = counters[0];
					_vfxStats.Alive    = counters[0];
					_vfxStats.Visible  = counters[5];
					_vfxStats.Valid    = 1;
					_vfxStats.Frame    = _vfxReadbackFrame[_frameIndex];
					_vfxAliveRead.resize(emitters);
					if (emitters > 0) std::memcpy(_vfxAliveRead.data(), base + VFX_READBACK_ALIVE, sizeof(uint32_t) * emitters);
					// v5.8 VX8 : 範囲 (測っていないフレームは空 = 全部 最小 > 最大)
					_vfxBoundsRead.assign(static_cast<size_t>(emitters) * 6, 0.0f);
					for (uint32_t e = 0; e < emitters; ++e)
					{
						float* out = &_vfxBoundsRead[static_cast<size_t>(e) * 6];
						const uint32_t* u = bounds ? reinterpret_cast<const uint32_t*>(base + VFX_READBACK_BOUNDS + VFX_BOUNDS_STRIDE * e) : nullptr;
						if (!u || u[0] == 0xFFFFFFFFu || u[3] == 0u)
						{
							out[0] = out[1] = out[2] = 1.0f;
							out[3] = out[4] = out[5] = -1.0f;
							continue;
						}
						for (int k = 0; k < 6; ++k) out[k] = vfxOrderedFloat(u[k]);
					}
					// v5.7 VX7 : イベントの数 (COUNTER_EVENTS 28 / DROPPED 32 / CPU_EVENTS 36 / EVENT_SPAWNED 40)
					_vfxEventStats.Events       = (std::min)(counters[7], RHI::MAX_VFX_EVENTS);
					_vfxEventStats.Dropped      = counters[8];
					_vfxEventStats.CpuEvents    = counters[9];
					_vfxEventStats.ChildSpawned = counters[10];
					_vfxEventStats.Frame        = _vfxReadbackFrame[_frameIndex];
					_vfxEventStats.Valid        = 1;
					const D3D12_RANGE noWrite = { 0, 0 };
					_vfxReadback->Get()->Unmap(0, &noWrite);
				}
			}
			_vfxReadbackRecorded[_frameIndex] = false;
			// v5.7 VX7 : CPU へのイベント (このフレームの FrameContext の物。読んだ数は上の CpuEvents)
			_vfxEventsRead.clear();
			if (_vfxEventReadbackRecorded[_frameIndex] && _vfxEventReadback)
			{
				const uint32_t count = (std::min)(_vfxEventStats.CpuEvents, RHI::MAX_VFX_CPU_EVENTS);
				void* mapped = nullptr;
				const D3D12_RANGE readRange = { VFX_CPU_EVENTS_BYTES * _frameIndex, VFX_CPU_EVENTS_BYTES * _frameIndex + VFX_EVENT_STRIDE * count };
				if (count > 0 && SUCCEEDED(_vfxEventReadback->Get()->Map(0, &readRange, &mapped)))
				{
					const auto* records = reinterpret_cast<const RHI::VfxEventRecord*>(static_cast<const uint8_t*>(mapped) + readRange.Begin);
					_vfxEventsRead.assign(records, records + count);
					const D3D12_RANGE noWrite = { 0, 0 };
					_vfxEventReadback->Get()->Unmap(0, &noWrite);
				}
			}
			_vfxEventReadbackRecorded[_frameIndex] = false;
			_vfxStats.Emitters = static_cast<uint32_t>(_vfxEmitterData.size());
			_vfxStats.LutRows  = _vfxLutRows;
		}

		// ==============================================================
		// 命令 UpdateVfx (CommandContext::updateParticles と同じ流れ)
		// ==============================================================

		void CommandContext::updateVfx(Buffer* buffer)
		{
			if (_vfxUpdated || _vfxCapacity == 0 || !_currentPipeline->IsVfxAvailable()) return;
			_vfxUpdated = true;

			auto cmdList     = _frameCommandList->GetCmdList();
			auto heapManager = buffer->GetDescHeapManager();
			const uint32_t emitterCount = static_cast<uint32_t>(_vfxEmitterData.size());
			const uint32_t spawn        = _vfxSpawnRequested;
			_vfxSpawnHistory[_frameIndex] = spawn;

			// 衝突 : シーンの深度を読む (GPU パーティクルと同じ。描画先から一度外し、終わったら付け直す)
			D3D12_GPU_DESCRIPTOR_HANDLE depthHandle = heapManager->GetSrvGpuHandle(Buffer::SRV_INDEX_TEXTURE_BEGIN);
			const bool collision = (_vfxSettings.Flags & RHI::VFX_FRAME_COLLISION) != 0 && _depthBuffer && ensureDepthSrv(buffer);
			const bool rebindDepth = collision && _boundDepth == RHI::RenderTargetHandle::SCENE_DEPTH && !_boundDepthMsaa;
			if (collision)
			{
				if (rebindDepth) cmdList->OMSetRenderTargets(_boundColorCount, _boundColorCount > 0 ? _boundRtvs : nullptr, FALSE, nullptr);
				if (_msaaDepthDirty) resolveSceneDepth(buffer);
				transitionDepth(D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
				_sceneDepthReadThisFrame = true;
				depthHandle = heapManager->GetSrvGpuHandle(_depthSrvIndex);
			}

			D3D12_RESOURCE_BARRIER barriers[16] = {};
			UINT barrierCount = 0;

			// 1. エミッター / 変わった表 を VRAM へ (このフレームの UPLOAD の領域 → DEFAULT)
			const UINT64 uploadOffset = static_cast<UINT64>(_frameIndex) * RHI::MAX_VFX_EMITTERS * sizeof(RHI::VfxEmitterData);
			if (emitterCount > 0) transitionParticle(_vfxEmitters, D3D12_RESOURCE_STATE_COPY_DEST, barriers, barrierCount);
			const bool copyLut = _vfxLutPending != 0 && _vfxLutRows > 0 && _vfxLutRows <= _vfxLutCapacity && _vfxLutUpload;
			if (copyLut) transitionParticle(_vfxLut, D3D12_RESOURCE_STATE_COPY_DEST, barriers, barrierCount);
			// v5.5 VX5 : 点の表 (変わった時だけ)
			const uint32_t pointCount = static_cast<uint32_t>(_vfxPointsData.size() / 4);
			const bool copyPoints = _vfxPointsPending != 0 && pointCount > 0 && pointCount <= _vfxPointsCapacity && _vfxPointsUpload;
			if (copyPoints) transitionParticle(_vfxPoints, D3D12_RESOURCE_STATE_COPY_DEST, barriers, barrierCount);
			// v5.6 VX6 : 体積の中身 (変わった時だけ)
			const uint32_t voxelCount = static_cast<uint32_t>(_vfxVolumesData.size() / 2);
			const bool copyVolumes = _vfxVolumesPending != 0 && voxelCount > 0 && voxelCount <= _vfxVolumesCapacity && _vfxVolumesUpload;
			if (copyVolumes) transitionParticle(_vfxVolumes, D3D12_RESOURCE_STATE_COPY_DEST, barriers, barrierCount);
			transitionParticle(_vfxArgs, D3D12_RESOURCE_STATE_COPY_DEST, barriers, barrierCount);   // v5.3 VX3 : Mesh の引数の雛形
			if (barrierCount > 0) cmdList->ResourceBarrier(barrierCount, barriers);
			barrierCount = 0;
			{
				// v5.3 VX3 : Mesh の粒の描画の引数 (IndexCount / FirstIndex は CPU が知っている。粒の数は CSVfxFinish が書く)
				uint32_t meshArgs[RHI::MAX_VFX_MESHES * 5] = {};
				for (uint32_t i = 0; i < _vfxMeshCount; ++i)
				{
					meshArgs[i * 5 + 0] = _vfxMeshes[i].IndexCount;
					meshArgs[i * 5 + 2] = _vfxMeshes[i].FirstIndex;
				}
				const UINT64 meshOffset = static_cast<UINT64>(_frameIndex) * VFX_MESH_ARGS_UPLOAD;
				std::memcpy(static_cast<uint8_t*>(_vfxMeshArgsUpload->GetMappedData()) + meshOffset, meshArgs, sizeof(meshArgs));
				cmdList->CopyBufferRegion(_vfxArgs.Resource->Get(), VFX_ARGS_MESH, _vfxMeshArgsUpload->Get(), meshOffset, sizeof(meshArgs));
			}
			if (emitterCount > 0)
			{
				std::memcpy(static_cast<uint8_t*>(_vfxEmitterUpload->GetMappedData()) + uploadOffset,
					_vfxEmitterData.data(), emitterCount * sizeof(RHI::VfxEmitterData));
				cmdList->CopyBufferRegion(_vfxEmitters.Resource->Get(), 0, _vfxEmitterUpload->Get(), uploadOffset,
					emitterCount * sizeof(RHI::VfxEmitterData));
			}
			if (copyLut)
			{
				const UINT64 lutBytes  = static_cast<UINT64>(_vfxLutRows) * VFX_LUT_ROW_BYTES;
				const UINT64 lutOffset = static_cast<UINT64>(_frameIndex) * _vfxLutCapacity * VFX_LUT_ROW_BYTES;
				std::memcpy(static_cast<uint8_t*>(_vfxLutUpload->GetMappedData()) + lutOffset, _vfxLutData.data(), static_cast<size_t>(lutBytes));
				cmdList->CopyBufferRegion(_vfxLut.Resource->Get(), 0, _vfxLutUpload->Get(), lutOffset, lutBytes);
				_vfxLutPending = 0;
			}
			if (copyPoints)
			{
				const UINT64 bytes  = static_cast<UINT64>(pointCount) * 16;
				const UINT64 offset = static_cast<UINT64>(_frameIndex) * _vfxPointsCapacity * 16;
				std::memcpy(static_cast<uint8_t*>(_vfxPointsUpload->GetMappedData()) + offset, _vfxPointsData.data(), static_cast<size_t>(bytes));
				cmdList->CopyBufferRegion(_vfxPoints.Resource->Get(), 0, _vfxPointsUpload->Get(), offset, bytes);
				_vfxPointsPending = 0;
			}
			if (copyVolumes)
			{
				// 体積はめったに変わらないので UPLOAD は 1 つ (前のフレームの写しが終わってから書く : 変わるのは SetVfxVolumes の時だけ)
				const UINT64 bytes = static_cast<UINT64>(voxelCount) * 8;
				std::memcpy(_vfxVolumesUpload->GetMappedData(), _vfxVolumesData.data(), static_cast<size_t>(bytes));
				cmdList->CopyBufferRegion(_vfxVolumes.Resource->Get(), 0, _vfxVolumesUpload->Get(), 0, bytes);
				_vfxVolumesPending = 0;
			}
			// v5.6 VX6 : 当たりと力の世界 (このフレームの UPLOAD の領域。数が無ければ 0 を書く)
			const UINT64 worldOffset = static_cast<UINT64>(_frameIndex) * VFX_WORLD_BYTES;
			{
				uint8_t* world = static_cast<uint8_t*>(_vfxWorldUpload->GetMappedData()) + worldOffset;
				if (_vfxWorldData.size() >= 4) std::memcpy(world, _vfxWorldData.data(), _vfxWorldData.size() * sizeof(float));
				else std::memset(world, 0, 16);
			}
			// v5.5 VX5 : エミッターごとの値 (このフレームの UPLOAD の領域。t3 に直接付ける)
			const UINT64 customOffset = static_cast<UINT64>(_frameIndex) * VFX_CUSTOM_BYTES;
			if (_vfxCustomParamCount > 0)
				std::memcpy(static_cast<uint8_t*>(_vfxCustomUpload->GetMappedData()) + customOffset, _vfxCustomParams.data(), static_cast<size_t>(_vfxCustomParamCount) * 16);
			const bool attributes = (_vfxCustomFlags & RHI::VFX_CUSTOM_ATTRIBUTES) != 0 && _vfxAttr[0].Resource && _vfxAttr[1].Resource;

			// 2. コンピュートが書く物を UAV へ、読む物を SRV へ
			ParticleBuffer& dataIn  = _vfxData[_vfxInput];
			ParticleBuffer& dataOut = _vfxData[_vfxInput ^ 1];
			const D3D12_RESOURCE_STATES uavState = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
			transitionParticle(_vfxEmitters, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
			transitionParticle(_vfxLut,      D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
			transitionParticle(dataIn,       uavState, barriers, barrierCount);
			transitionParticle(dataOut,      uavState, barriers, barrierCount);
			transitionParticle(_vfxKeys,     uavState, barriers, barrierCount);
			transitionParticle(_vfxSorted,   uavState, barriers, barrierCount);
			transitionParticle(_vfxDrawData, uavState, barriers, barrierCount);
			transitionParticle(_vfxCounters, uavState, barriers, barrierCount);
			transitionParticle(_vfxArgs,     uavState, barriers, barrierCount);
			transitionParticle(_vfxSortBins, uavState, barriers, barrierCount);
			transitionParticle(_vfxAlive,    uavState, barriers, barrierCount);
			transitionParticle(_vfxRibbon,   uavState, barriers, barrierCount);   // v5.3 VX3
			transitionParticle(_vfxMeshList, uavState, barriers, barrierCount);
			transitionParticle(_vfxPoints,   D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);   // v5.5 VX5
			transitionParticle(_vfxVolumes,  D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);   // v5.6 VX6
			transitionParticle(_vfxEvents,   uavState, barriers, barrierCount);   // v5.7 VX7
			if (barrierCount > 0) cmdList->ResourceBarrier(barrierCount, barriers);
			barrierCount = 0;
			if (attributes)
			{
				transitionParticle(_vfxAttr[_vfxInput],     uavState, barriers, barrierCount);
				transitionParticle(_vfxAttr[_vfxInput ^ 1], uavState, barriers, barrierCount);
				if (barrierCount > 0) cmdList->ResourceBarrier(barrierCount, barriers);
				barrierCount = 0;
			}

			// 3. ルート引数
			VfxConstants constants = {};
			constants.DeltaTime          = _vfxSettings.DeltaTime;
			constants.EmitterCount       = emitterCount;
			constants.SpawnRequested     = spawn;
			constants.Capacity           = _vfxCapacity;
			constants.SimFlags           = (collision ? RHI::VFX_FRAME_COLLISION : 0u) | (attributes ? 2u : 0u);   // 2 : v5.5 VX5 自分の値を詰める (vfxSim.shader の FRAME_ATTRIBUTES)
			constants.CollisionThickness = _vfxSettings.CollisionThickness;
			constants.RibbonStamp        = ++_vfxRibbonStamp;   // v5.3 VX3 : このフレームに書いた Ribbon の点の印
			for (int i = 0; i < 3; ++i) constants.PreviewCamera[i] = _vfxPreview.CameraPosition[i];
			constants.PreviewFloorY      = _vfxPreview.FloorY;

			cmdList->SetComputeRootSignature(_currentPipeline->GetVfxRootSignature());
			cmdList->SetComputeRootConstantBufferView(Pipeline::PARTICLE_PARAM_FRAME, buffer->GetViewConstants(_frameIndex, 0));
			cmdList->SetComputeRoot32BitConstants(Pipeline::PARTICLE_PARAM_CONSTANTS, Pipeline::PARTICLE_CONSTANT_COUNT, &constants, 0);
			cmdList->SetComputeRootShaderResourceView(Pipeline::PARTICLE_PARAM_EMITTERS,       _vfxEmitters.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_PARTICLES_IN,  dataIn.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_PARTICLES_OUT, dataOut.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_SORTED,        _vfxSorted.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_KEYS,          _vfxKeys.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_COUNTERS,      _vfxCounters.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_ARGS,          _vfxArgs.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootDescriptorTable(Pipeline::PARTICLE_PARAM_DEPTH, depthHandle);
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_SORT_BINS,     _vfxSortBins.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_DRAW_DATA,     _vfxDrawData.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootShaderResourceView(Pipeline::VFX_PARAM_LUT,                 _vfxLut.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::VFX_PARAM_ALIVE,              _vfxAlive.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::VFX_PARAM_RIBBON,             _vfxRibbon.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::VFX_PARAM_MESH_LIST,          _vfxMeshList.Resource->GetGPUVirtualAddress());
			// v5.5 VX5 : 自分の値が無い時は粒のバッファを付けておく (シェーダーは FRAME_ATTRIBUTES が無ければ触らない)
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::VFX_PARAM_ATTR_IN,
				(attributes ? _vfxAttr[_vfxInput] : dataIn).Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::VFX_PARAM_ATTR_OUT,
				(attributes ? _vfxAttr[_vfxInput ^ 1] : dataOut).Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootShaderResourceView(Pipeline::VFX_PARAM_CUSTOM, _vfxCustomUpload->GetGPUVirtualAddress() + customOffset);
			cmdList->SetComputeRootShaderResourceView(Pipeline::VFX_PARAM_POINTS, _vfxPoints.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootShaderResourceView(Pipeline::VFX_PARAM_WORLD, _vfxWorldUpload->GetGPUVirtualAddress() + worldOffset);   // v5.6 VX6
			cmdList->SetComputeRootShaderResourceView(Pipeline::VFX_PARAM_VOLUMES, _vfxVolumes.Resource->GetGPUVirtualAddress());
			cmdList->SetComputeRootUnorderedAccessView(Pipeline::VFX_PARAM_EVENTS, _vfxEvents.Resource->GetGPUVirtualAddress());   // v5.7 VX7

			// 4. 作り直した直後 : 数を 0 に
			if (_vfxNeedInit)
			{
				cmdList->SetPipelineState(_currentPipeline->GetVfxPipeline(Pipeline::PARTICLE_KERNEL_INIT));
				cmdList->Dispatch(1, 1, 1);
				vfxUavBarrier(cmdList);
				_vfxNeedInit = false;
			}

			// 5〜8. 1 回分の計算 (Seek の刻みでも同じ物を回す)
			//   ClearCounts → Begin → Emit → (グラフ) → Simulate → (v5.7 子のエミッター) → Finish。終わったら入力 / 出力を入れ替える
			ID3D12PipelineState* eventEmit = _currentPipeline->GetVfxPipeline(Pipeline::VFX_KERNEL_EVENT_EMIT);
			const bool events = (_vfxHasEvents || _vfxHasNotify) && eventEmit != nullptr;
			auto runPass = [&](const VfxConstants& passConstants, const uint32_t* seekSlots, uint32_t seekCount, const RHI::VfxEmitterData* seekData)
			{
				ParticleBuffer& passIn  = _vfxData[_vfxInput];
				ParticleBuffer& passOut = _vfxData[_vfxInput ^ 1];
				cmdList->SetComputeRoot32BitConstants(Pipeline::PARTICLE_PARAM_CONSTANTS, Pipeline::PARTICLE_CONSTANT_COUNT, &passConstants, 0);
				cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_PARTICLES_IN,  passIn.Resource->GetGPUVirtualAddress());
				cmdList->SetComputeRootUnorderedAccessView(Pipeline::PARTICLE_PARAM_PARTICLES_OUT, passOut.Resource->GetGPUVirtualAddress());
				cmdList->SetComputeRootUnorderedAccessView(Pipeline::VFX_PARAM_ATTR_IN,
					(attributes ? _vfxAttr[_vfxInput] : passIn).Resource->GetGPUVirtualAddress());
				cmdList->SetComputeRootUnorderedAccessView(Pipeline::VFX_PARAM_ATTR_OUT,
					(attributes ? _vfxAttr[_vfxInput ^ 1] : passOut).Resource->GetGPUVirtualAddress());

				// 5. エミッターごとの数を 0 に → Begin (出す数を決める)
				if (emitterCount > 0)
				{
					cmdList->SetPipelineState(_currentPipeline->GetVfxPipeline(Pipeline::VFX_KERNEL_CLEAR_COUNTS));
					cmdList->Dispatch((emitterCount + Pipeline::PARTICLE_THREAD_GROUP - 1) / Pipeline::PARTICLE_THREAD_GROUP, 1, 1);
				}
				cmdList->SetPipelineState(_currentPipeline->GetVfxPipeline(Pipeline::PARTICLE_KERNEL_BEGIN));
				cmdList->Dispatch(1, 1, 1);
				vfxUavBarrier(cmdList);

				// 6. Emit (Seek の刻みはエミッターごと : g_SortLevels = エミッター + 1)
				if (passConstants.SpawnRequested > 0 && emitterCount > 0)
				{
					cmdList->SetPipelineState(_currentPipeline->GetVfxPipeline(Pipeline::PARTICLE_KERNEL_EMIT));
					if (seekSlots)
					{
						for (uint32_t k = 0; k < seekCount; ++k)
						{
							if (seekData[k].SpawnCount == 0 || seekSlots[k] >= emitterCount) continue;
							cmdList->SetComputeRoot32BitConstant(Pipeline::PARTICLE_PARAM_CONSTANTS, seekSlots[k] + 1, VFX_SORT_LEVELS_CONSTANT);
							cmdList->Dispatch((seekData[k].SpawnCount + Pipeline::PARTICLE_EMIT_GROUP - 1) / Pipeline::PARTICLE_EMIT_GROUP, 1, 1);
						}
						cmdList->SetComputeRoot32BitConstant(Pipeline::PARTICLE_PARAM_CONSTANTS, 0, VFX_SORT_LEVELS_CONSTANT);
					}
					else cmdList->Dispatch((passConstants.SpawnRequested + Pipeline::PARTICLE_EMIT_GROUP - 1) / Pipeline::PARTICLE_EMIT_GROUP, 1, 1);
					vfxUavBarrier(cmdList);
				}

				// 7. Simulate (Begin が書いた引数で Dispatch)
				transitionParticle(_vfxArgs, D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT, barriers, barrierCount);
				cmdList->ResourceBarrier(barrierCount, barriers);
				barrierCount = 0;
				// v5.5 VX5 : 自分のモジュール : グラフごとに 1 回 (Simulate と同じ数。そのスロットのエミッターの粒だけ書く → 間の壁は要らない)
				bool customRan = false;
				for (uint32_t slot = 0; slot < RHI::MAX_VFX_KERNELS; ++slot)
				{
					ID3D12PipelineState* kernel = _vfxKernelIds[slot] != 0 ? _currentPipeline->GetVfxKernel(_vfxKernelIds[slot]) : nullptr;
					if (!kernel) continue;
					cmdList->SetComputeRoot32BitConstant(Pipeline::PARTICLE_PARAM_CONSTANTS, slot, VFX_SORT_K_CONSTANT);
					cmdList->SetPipelineState(kernel);
					cmdList->ExecuteIndirect(_currentPipeline->GetParticleDispatchSignature(), 1, _vfxArgs.Resource->Get(), 0, nullptr, 0);
					customRan = true;
				}
				if (customRan)
				{
					cmdList->SetComputeRoot32BitConstant(Pipeline::PARTICLE_PARAM_CONSTANTS, 0, VFX_SORT_K_CONSTANT);
					vfxUavBarrier(cmdList);
				}
				cmdList->SetPipelineState(_currentPipeline->GetVfxPipeline(Pipeline::PARTICLE_KERNEL_SIMULATE));
				cmdList->ExecuteIndirect(_currentPipeline->GetParticleDispatchSignature(), 1, _vfxArgs.Resource->Get(), 0, nullptr, 0);
				transitionParticle(_vfxArgs, uavState, barriers, barrierCount);
				cmdList->ResourceBarrier(barrierCount, barriers);
				barrierCount = 0;
				vfxUavBarrier(cmdList);

				// v5.7 VX7 : 子のエミッター (イベント 1 つ = 1 スレッド。数は GPU にしか無いので一番多い数で Dispatch し、シェーダーが外を返す)
				if (events && _vfxHasEvents)
				{
					cmdList->SetPipelineState(eventEmit);
					cmdList->Dispatch(RHI::MAX_VFX_EVENTS / 64, 1, 1);
					vfxUavBarrier(cmdList);
				}

				// 8. Finish
				cmdList->SetPipelineState(_currentPipeline->GetVfxPipeline(Pipeline::PARTICLE_KERNEL_FINISH));
				cmdList->Dispatch(1, 1, 1);
				vfxUavBarrier(cmdList);
			};

			// v5.7 VX7 : Seek の刻み (SEEK の印の付いたエミッターだけ動く。刻みごとにそのエミッターのデータを差し替える)
			const uint32_t seekSteps = _vfxSeekSteps;
			_vfxEventStats.SeekSteps = seekSteps;
			if (seekSteps > 0 && emitterCount > 0)
			{
				ID3D12Device* device = _device->GetDevice()->GetDevice();
				if (!_vfxSeekUpload)
				{
					_vfxSeekUpload = std::make_unique<DirectX12::ResourceBuffer>();
					if (FAILED(_vfxSeekUpload->Create(device, VFX_SEEK_BYTES * FRAME_COUNT, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(_vfxSeekUpload->Map()))
					{
						_vfxSeekUpload.reset();
						Core::Logger::Log("[CommandContext] Failed create VFX seek buffer.");
					}
				}
			}
			if (seekSteps > 0 && emitterCount > 0 && _vfxSeekUpload)
			{
				const uint32_t seekCount = static_cast<uint32_t>(_vfxSeekSlots.size());
				const UINT64 seekOffset = static_cast<UINT64>(_frameIndex) * VFX_SEEK_BYTES;
				std::memcpy(static_cast<uint8_t*>(_vfxSeekUpload->GetMappedData()) + seekOffset, _vfxSeekData.data(), _vfxSeekData.size() * sizeof(RHI::VfxEmitterData));
				VfxConstants stepConstants = constants;
				stepConstants.DeltaTime = _vfxSeekDeltaTime;
				stepConstants.SimFlags  = (constants.SimFlags & ~VFX_SIM_EVENTS) | VFX_SIM_STEP | (_vfxHasEvents ? VFX_SIM_EVENTS : 0u);
				for (uint32_t s = 0; s < seekSteps; ++s)
				{
					const RHI::VfxEmitterData* stepData = &_vfxSeekData[static_cast<size_t>(s) * seekCount];
					// 刻みのデータへ差し替える
					transitionParticle(_vfxEmitters, D3D12_RESOURCE_STATE_COPY_DEST, barriers, barrierCount);
					cmdList->ResourceBarrier(barrierCount, barriers);
					barrierCount = 0;
					uint64_t spawnTotal = 0;
					for (uint32_t k = 0; k < seekCount; ++k)
					{
						if (_vfxSeekSlots[k] >= emitterCount) continue;
						cmdList->CopyBufferRegion(_vfxEmitters.Resource->Get(), static_cast<UINT64>(_vfxSeekSlots[k]) * sizeof(RHI::VfxEmitterData), _vfxSeekUpload->Get(),
							seekOffset + (static_cast<UINT64>(s) * seekCount + k) * sizeof(RHI::VfxEmitterData), sizeof(RHI::VfxEmitterData));
						spawnTotal += stepData[k].SpawnCount;
					}
					transitionParticle(_vfxEmitters, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
					cmdList->ResourceBarrier(barrierCount, barriers);
					barrierCount = 0;
					stepConstants.SpawnRequested = static_cast<uint32_t>((std::min)(spawnTotal, static_cast<uint64_t>(_vfxCapacity)));
					stepConstants.RibbonStamp    = ++_vfxRibbonStamp;
					runPass(stepConstants, _vfxSeekSlots.data(), seekCount, stepData);
					_vfxInput ^= 1;
				}
				// このフレームのデータに戻す
				transitionParticle(_vfxEmitters, D3D12_RESOURCE_STATE_COPY_DEST, barriers, barrierCount);
				cmdList->ResourceBarrier(barrierCount, barriers);
				barrierCount = 0;
				cmdList->CopyBufferRegion(_vfxEmitters.Resource->Get(), 0, _vfxEmitterUpload->Get(), uploadOffset, emitterCount * sizeof(RHI::VfxEmitterData));
				transitionParticle(_vfxEmitters, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
				cmdList->ResourceBarrier(barrierCount, barriers);
				barrierCount = 0;
				constants.RibbonStamp = ++_vfxRibbonStamp;
			}
			_vfxSeekSteps = 0;
			_vfxSeekSlots.clear();
			_vfxSeekData.clear();

			// このフレームの分
			if (events) constants.SimFlags |= VFX_SIM_EVENTS;
			runPass(constants, nullptr, 0, nullptr);

			// 9. ソート (半透明のエミッターがある時だけ)
			const bool sortAvailable = _currentPipeline->GetVfxPipeline(Pipeline::PARTICLE_KERNEL_SORT_LOCAL) &&
			                           _currentPipeline->GetVfxPipeline(Pipeline::PARTICLE_KERNEL_SORT_STEP) &&
			                           _currentPipeline->GetVfxPipeline(Pipeline::PARTICLE_KERNEL_SORT_MERGE);
			const bool sort = (_vfxSettings.Flags & RHI::VFX_FRAME_SORT) != 0 && sortAvailable && _vfxHasAlpha;
			if (sort)
			{
				uint64_t bound = _vfxCapacity;
				if (_vfxAliveCountRead != 0xFFFFFFFFu)
				{
					bound = _vfxAliveCountRead;
					for (uint32_t i = 0; i < FRAME_COUNT; ++i) bound += _vfxSpawnHistory[i];
					// v5.7 VX7 : 子の粒 (GPU が出すので CPU は知らない。読んだ数 × フレーム + 余裕) / Seek の刻み (多く出る) は容量まで
					if (_vfxHasEvents) bound += static_cast<uint64_t>(_vfxEventStats.ChildSpawned) * (FRAME_COUNT + 1) + 4096;
					if (seekSteps > 0) bound = _vfxCapacity;
				}
				recordParticleSort(true, _vfxCapacity, static_cast<uint32_t>((std::min)(bound, static_cast<uint64_t>(_vfxCapacity))));
			}

			// 10. 数を読み戻す (全体の数 + エミッターごとの数。FRAME_COUNT フレーム後に RenderStart で読む)
			transitionParticle(_vfxCounters, D3D12_RESOURCE_STATE_COPY_SOURCE, barriers, barrierCount);
			transitionParticle(_vfxAlive,    D3D12_RESOURCE_STATE_COPY_SOURCE, barriers, barrierCount);
			cmdList->ResourceBarrier(barrierCount, barriers);
			barrierCount = 0;
			cmdList->CopyBufferRegion(_vfxReadback->Get(), VFX_READBACK_STRIDE * _frameIndex, _vfxCounters.Resource->Get(), 0, VFX_READBACK_COUNTERS);
			if (emitterCount > 0)
			{
				cmdList->CopyBufferRegion(_vfxReadback->Get(), VFX_READBACK_STRIDE * _frameIndex + VFX_READBACK_ALIVE, _vfxAlive.Resource->Get(), 0,
					sizeof(uint32_t) * emitterCount);
				// v5.8 VX8 : 範囲 (測るエミッターがある時だけ)
				if (_vfxHasBounds)
					cmdList->CopyBufferRegion(_vfxReadback->Get(), VFX_READBACK_STRIDE * _frameIndex + VFX_READBACK_BOUNDS, _vfxAlive.Resource->Get(), VFX_BOUNDS_OFFSET,
						VFX_BOUNDS_STRIDE * emitterCount);
			}
			_vfxReadbackBounds[_frameIndex] = emitterCount > 0 && _vfxHasBounds;
			// v5.7 VX7 : CPU へのイベント
			if (events && _vfxHasNotify && _vfxEventReadback)
			{
				transitionParticle(_vfxEvents, D3D12_RESOURCE_STATE_COPY_SOURCE, barriers, barrierCount);
				cmdList->ResourceBarrier(barrierCount, barriers);
				barrierCount = 0;
				cmdList->CopyBufferRegion(_vfxEventReadback->Get(), VFX_CPU_EVENTS_BYTES * _frameIndex, _vfxEvents.Resource->Get(), VFX_CPU_EVENTS_OFFSET, VFX_CPU_EVENTS_BYTES);
				_vfxEventReadbackRecorded[_frameIndex] = true;
			}
			_vfxReadbackRecorded[_frameIndex] = true;
			_vfxReadbackFrame[_frameIndex]    = _vfxFrameNumber;
			_vfxReadbackEmitters[_frameIndex] = emitterCount;

			// 11. 後片付け
			if (rebindDepth)
			{
				transitionDepth(D3D12_RESOURCE_STATE_DEPTH_WRITE);
				const D3D12_CPU_DESCRIPTOR_HANDLE dsv = boundDsv();
				cmdList->OMSetRenderTargets(_boundColorCount, _boundColorCount > 0 ? _boundRtvs : nullptr, FALSE, &dsv);
			}
			cmdList->SetPipelineState(_currentPipeline->GetPipelineState());
			_vfxDrawSorted  = sort;
			_vfxInput      ^= 1;
			_vfxEverUpdated = true;

			// 出す数は使い切り (C# が次のフレームも送り直す)
			for (auto& emitter : _vfxEmitterData) emitter.SpawnCount = 0;
			_vfxSpawnRequested = 0;
		}

		// ==============================================================
		// 命令 DrawVfx (CommandContext::drawParticles と同じ形)
		// ==============================================================

		void CommandContext::drawVfx(Buffer* buffer)
		{
			if (!_vfxEverUpdated || _vfxCapacity == 0 || !_currentPipeline->IsVfxAvailable() || _boundColorCount == 0) return;
			ID3D12PipelineState* pso = _currentPipeline->GetVfxDrawPso(_boundFormats, _boundColorCount, _boundSamples);
			if (!pso) return;

			// v8.5 : 光を受ける粒 / メッシュの粒の PSO を、使う前に別のスレッドで作っておく (初めて描く瞬間に止まらないように)
			_currentPipeline->PrewarmVfx(_boundFormats, _boundColorCount, _boundSamples,
				_depthBuffer && _boundWidth == _depthWidth && _boundHeight == _depthHeight ? DEPTH_FORMAT : DXGI_FORMAT_UNKNOWN);

			auto cmdList = _frameCommandList->GetCmdList();
			uint32_t constants[Pipeline::PASS_CONSTANT_COUNT] = {};
			constants[0] = 0xFFFFFFFFu;
			// v5.4 VX4 : 光を受ける粒 (四角 / 帯 / メッシュ) / 自分のシェーダーの粒はシーンの影を読む
			if ((_vfxSettings.DrawFlags & RHI::VFX_DRAW_LIT) != 0 || _vfxHasCustomShader()) ensureShadowReadable();

			// v5.3 VX3 : Mesh の粒は、描画先がシーンの深度と同じ大きさなら深度を付けて描く (比べて書く。不透明のメッシュの前後が正しい)
			//   縮小バッファ (Particles.HalfResolution) の時は付けられないので、下の drawVfxList でシェーダーが深度と比べる (書かない)
			bool meshesDrawn = false;
			if (_vfxHasMesh && _vfxMeshCount > 0 && _depthBuffer && _boundWidth == _depthWidth && _boundHeight == _depthHeight)
			{
				bool ready = false;
				D3D12_CPU_DESCRIPTOR_HANDLE dsv = {};
				if (_boundSamples > 1)
				{
					if (ensureMsaaDepth(_boundSamples))
					{
						transitionMsaaDepth(D3D12_RESOURCE_STATE_DEPTH_WRITE);
						dsv   = _dsvHeap->GetCpuHandle(1);
						ready = true;
					}
				}
				else
				{
					transitionDepth(D3D12_RESOURCE_STATE_DEPTH_WRITE);
					dsv   = _dsvHeap->GetCpuHandle(0);
					ready = true;
				}
				if (ready)
				{
					cmdList->OMSetRenderTargets(_boundColorCount, _boundRtvs, FALSE, &dsv);
					uint32_t meshConstants[Pipeline::PASS_CONSTANT_COUNT] = {};
					meshConstants[0] = 0xFFFFFFFFu;
					drawVfxMeshes(buffer, meshConstants, DEPTH_FORMAT);
					if (_boundSamples > 1) _msaaDepthDirty = true;   // 書いたので、読む時に解決し直す
					const D3D12_CPU_DESCRIPTOR_HANDLE bound = boundDsv();
					cmdList->OMSetRenderTargets(_boundColorCount, _boundRtvs, FALSE, _boundDepth != RHI::RenderTargetHandle::INVALID ? &bound : nullptr);
					meshesDrawn = true;
				}
			}

			constants[0] = vfxDepthForDraw(buffer);
			// g_Params[0].y : 描画先のピクセル → 深度のピクセルの倍率 (ソフトの距離はエミッターごとに RenderBits)
			drawVfxList(buffer, constants[0], _boundWidth > 0 && _depthWidth > 0 ? static_cast<float>(_depthWidth) / static_cast<float>(_boundWidth) : 1.0f,
			            false, 0u, !meshesDrawn);
		}

		uint32_t CommandContext::vfxDepthForDraw(Buffer* buffer)
		{
			if (!_depthBuffer || !ensureDepthSrv(buffer)) return 0xFFFFFFFFu;
			auto cmdList = _frameCommandList->GetCmdList();
			if (_boundDepth == RHI::RenderTargetHandle::SCENE_DEPTH)
			{
				cmdList->OMSetRenderTargets(_boundColorCount, _boundRtvs, FALSE, nullptr);
				_boundDepth     = RHI::RenderTargetHandle::INVALID;
				_boundDepthMsaa = false;
			}
			if (_msaaDepthDirty) resolveSceneDepth(buffer);
			transitionDepth(D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
			_sceneDepthReadThisFrame = true;
			return _depthSrvIndex - Buffer::SRV_INDEX_TEXTURE_BEGIN;
		}

		// ==============================================================
		// v5.4 VX4 : 命令 DrawVfxDistortion (歪みの粒。source = 描く前の画面の写しの g_Textures の番号)
		//   四角 / 帯の一覧を、歪みの粒だけ通す頂点シェーダーでもう一度描く (Mesh は無し)
		// ==============================================================
		void CommandContext::drawVfxDistortion(Buffer* buffer, uint32_t source)
		{
			if (!_vfxEverUpdated || _vfxCapacity == 0 || !_currentPipeline->IsVfxAvailable() || _boundColorCount == 0) return;
			if ((_vfxSettings.DrawFlags & RHI::VFX_DRAW_DISTORTION) == 0 || source == 0xFFFFFFFFu) return;
			const uint32_t depth = vfxDepthForDraw(buffer);
			drawVfxList(buffer, depth, _boundWidth > 0 && _depthWidth > 0 ? static_cast<float>(_depthWidth) / static_cast<float>(_boundWidth) : 1.0f,
			            false, 0u, false, source);
		}

		void CommandContext::SetVfxShader(uint32_t slot, uint32_t customShader, const float* params, uint32_t paramCount)
		{
			if (slot >= RHI::MAX_VFX_SHADERS) return;
			if (_vfxShaderParams.size() < RHI::MAX_VFX_SHADERS * RHI::MAX_VFX_SHADER_PARAMS * 4) _vfxShaderParams.assign(RHI::MAX_VFX_SHADERS * RHI::MAX_VFX_SHADER_PARAMS * 4, 0.0f);
			_vfxShaderIds[slot] = customShader;
			paramCount = params ? (std::min)(paramCount, RHI::MAX_VFX_SHADER_PARAMS) : 0u;
			_vfxShaderParamCount[slot] = paramCount;
			if (paramCount > 0) std::memcpy(&_vfxShaderParams[slot * RHI::MAX_VFX_SHADER_PARAMS * 4], params, paramCount * 4 * sizeof(float));
		}

		// v5.4 VX4 : 自分のシェーダーの粒 (スロットごとに四角 → 帯。g_Inputs[1].x = 2 + スロット / .y = パラメーターの先頭 / g_Params[0].x = 時間)
		void CommandContext::drawVfxCustom(Buffer* buffer, const uint32_t* constants, ParticleBuffer& drawList)
		{
			(void)buffer;
			if (!_vfxHasCustomShader()) return;
			constexpr UINT64 SLOT_BYTES  = RHI::MAX_VFX_SHADER_PARAMS * 16;
			constexpr UINT64 FRAME_BYTES = SLOT_BYTES * RHI::MAX_VFX_SHADERS;
			if (!_vfxShaderUpload)
			{
				auto upload = std::make_unique<RHI::DirectX12::ResourceBuffer>();
				if (FAILED(upload->Create(_device->GetDevice()->GetDevice(), FRAME_BYTES * FRAME_COUNT, D3D12_HEAP_TYPE_UPLOAD)) || FAILED(upload->Map())) return;
				_vfxShaderUpload = std::move(upload);
			}
			auto* mapped = static_cast<uint8_t*>(_vfxShaderUpload->GetMappedData()) + FRAME_BYTES * _frameIndex;
			const D3D12_GPU_VIRTUAL_ADDRESS address = _vfxShaderUpload->Get()->GetGPUVirtualAddress() + FRAME_BYTES * _frameIndex;
			auto cmdList = _frameCommandList->GetCmdList();
			cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_CUSTOM_DATA_SRV, address);
			const uint32_t ribbonSlots = (std::min)(_vfxSettings.RibbonSlots, RHI::MAX_VFX_RIBBON_SLOTS);
			for (uint32_t slot = 0; slot < RHI::MAX_VFX_SHADERS; ++slot)
			{
				if (_vfxShaderIds[slot] == 0) continue;
				ID3D12PipelineState* pso = _currentPipeline->GetVfxCustomPso(_vfxShaderIds[slot], false, _boundFormats, _boundColorCount, _boundSamples);
				if (!pso) continue;
				std::memset(mapped + SLOT_BYTES * slot, 0, static_cast<size_t>(SLOT_BYTES));
				if (_vfxShaderParamCount[slot] > 0)
					std::memcpy(mapped + SLOT_BYTES * slot, &_vfxShaderParams[slot * RHI::MAX_VFX_SHADER_PARAMS * 4], _vfxShaderParamCount[slot] * 16);
				uint32_t slotConstants[Pipeline::PASS_CONSTANT_COUNT] = {};
				std::memcpy(slotConstants, constants, sizeof(slotConstants));
				slotConstants[4] = 2u + slot;
				slotConstants[5] = static_cast<uint32_t>(RHI::MAX_VFX_SHADER_PARAMS * slot);
				std::memcpy(&slotConstants[RHI::MAX_PASS_INPUTS], &_vfxSettings.Time, sizeof(float));
				cmdList->SetPipelineState(pso);
				cmdList->SetGraphicsRoot32BitConstants(Pipeline::ROOT_PARAM_PASS_CONSTANTS, Pipeline::PASS_CONSTANT_COUNT, slotConstants, 0);
				cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_DRAW_DATA_SRV,   _vfxDrawData.Resource->GetGPUVirtualAddress());
				cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_OBJECT_DATA_SRV, drawList.Resource->GetGPUVirtualAddress());
				cmdList->ExecuteIndirect(_currentPipeline->GetParticleDrawSignature(), 1, _vfxArgs.Resource->Get(), VFX_ARGS_DRAW, nullptr, 0);
				if (ribbonSlots > 0)
				{
					ID3D12PipelineState* ribbon = _currentPipeline->GetVfxCustomPso(_vfxShaderIds[slot], true, _boundFormats, _boundColorCount, _boundSamples);
					if (ribbon) drawVfxRibbons(buffer, slotConstants, ribbon);
				}
			}
		}

		// v5.2 : 描く一覧を ExecuteIndirect (シーン = プレビューの粒を除く / プレビュー = プレビューの粒だけ。vfxDraw.shader の g_Inputs[0].y)
		void CommandContext::drawVfxList(Buffer* buffer, uint32_t depthTexture, float depthScale, bool preview, uint32_t debugMode, bool meshes,
		                                 uint32_t distortSource)
		{
			// v5.4 VX4 : 光を受ける粒がある時は光の PSO (シーンと続けたシェーダー)。歪みは別の命令 (DrawVfxDistortion)
			const bool distort = distortSource != 0xFFFFFFFFu;
			const bool lit = !distort && (_vfxSettings.DrawFlags & RHI::VFX_DRAW_LIT) != 0;
			ID3D12PipelineState* pso = distort ? _currentPipeline->GetVfxDistortPso(false, _boundFormats, _boundColorCount, _boundSamples)
			                         : lit     ? _currentPipeline->GetVfxLitPso(false, _boundFormats, _boundColorCount, _boundSamples)
			                                   : _currentPipeline->GetVfxDrawPso(_boundFormats, _boundColorCount, _boundSamples);
			if (!pso) return;
			if (distort) meshes = false;
			auto cmdList = _frameCommandList->GetCmdList();
			uint32_t constants[Pipeline::PASS_CONSTANT_COUNT] = {};
			constants[0] = depthTexture;
			constants[1] = preview ? 1u : 0u;
			constants[2] = debugMode;
			constants[3] = _vfxRibbonStamp;   // v5.3 VX3 : g_Inputs[0].w (今の Ribbon の点の印)
			constants[4] = distort ? 1u : 0u;                       // v5.4 VX4 : g_Inputs[1].x = パス (0 ふつう / 1 歪み / 2 + n 自分のシェーダー)
			constants[5] = distort ? distortSource : 0u;            //            g_Inputs[1].y = 歪みの読む画面の写し
			const float params[2] = { 0.0f, depthScale };
			std::memcpy(&constants[RHI::MAX_PASS_INPUTS], params, sizeof(params));

			// v5.3 VX3 : Mesh の粒 (深度を付けていない時。シェーダーがシーンの深度と比べる) → 四角 → 帯 の順
			if (meshes) drawVfxMeshes(buffer, constants, DXGI_FORMAT_UNKNOWN);

			ParticleBuffer& drawList = _vfxDrawSorted ? _vfxSorted : _vfxKeys;
			D3D12_RESOURCE_BARRIER barriers[3] = {};
			UINT barrierCount = 0;
			transitionParticle(_vfxArgs,     D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT, barriers, barrierCount);
			transitionParticle(_vfxDrawData, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
			transitionParticle(drawList,     D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
			if (barrierCount > 0) cmdList->ResourceBarrier(barrierCount, barriers);

			cmdList->SetPipelineState(pso);
			cmdList->SetGraphicsRoot32BitConstants(Pipeline::ROOT_PARAM_PASS_CONSTANTS, Pipeline::PASS_CONSTANT_COUNT, constants, 0);
			cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_DRAW_DATA_SRV,   _vfxDrawData.Resource->GetGPUVirtualAddress());
			cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_OBJECT_DATA_SRV, drawList.Resource->GetGPUVirtualAddress());
			D3D12_INDEX_BUFFER_VIEW quadView = {};
			quadView.BufferLocation = _vfxQuadIndices->GetGPUVirtualAddress();
			quadView.SizeInBytes    = sizeof(uint16_t) * 6;
			quadView.Format         = DXGI_FORMAT_R16_UINT;
			cmdList->IASetIndexBuffer(&quadView);
			cmdList->ExecuteIndirect(_currentPipeline->GetParticleDrawSignature(), 1, _vfxArgs.Resource->Get(), VFX_ARGS_DRAW, nullptr, 0);
			if (_vfxSettings.RibbonSlots > 0)   // v5.3 VX3
			{
				ID3D12PipelineState* ribbon = distort ? _currentPipeline->GetVfxDistortPso(true, _boundFormats, _boundColorCount, _boundSamples)
				                            : lit     ? _currentPipeline->GetVfxLitPso(true, _boundFormats, _boundColorCount, _boundSamples)
				                                      : _currentPipeline->GetVfxRibbonPso(_boundFormats, _boundColorCount, _boundSamples);
				if (ribbon) drawVfxRibbons(buffer, constants, ribbon);
			}
			if (!distort) drawVfxCustom(buffer, constants, drawList);   // v5.4 VX4
			D3D12_INDEX_BUFFER_VIEW sceneView = {};
			sceneView.BufferLocation = buffer->GetSceneIB()->GetGPUVirtualAddress();
			sceneView.SizeInBytes    = static_cast<UINT>(buffer->GetSceneIndexBufferSize());
			sceneView.Format         = DXGI_FORMAT_R32_UINT;
			cmdList->IASetIndexBuffer(&sceneView);

			if (_scene.ObjectData != 0) cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_OBJECT_DATA_SRV, _scene.ObjectData);
			if (_draws[_frameIndex].Gpu) cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_DRAW_DATA_SRV, _draws[_frameIndex].Gpu->GetGPUVirtualAddress());
		}

		// ==============================================================
		// v5.3 VX3 : Mesh の粒 (メッシュの種類ごとに ExecuteIndirect 1 回 = インデックス × 描く Mesh の粒の数。違う種類の粒は頂点シェーダーが消す)
		//   頂点はシーンのメガ頂点バッファ (t0) から引く。g_Inputs[1].x = BaseVertex / .y = メッシュの番号
		//   呼んだ側が SRV / インデックスバッファを戻す (drawVfxList の終わり)。drawVfx から直接呼ぶ時はここで戻す
		// ==============================================================
		void CommandContext::drawVfxMeshes(Buffer* buffer, const uint32_t* constants, DXGI_FORMAT depthFormat)
		{
			if (!_vfxHasMesh || _vfxMeshCount == 0) return;
			ID3D12PipelineState* pso = _currentPipeline->GetVfxMeshPso(_boundFormats, _boundColorCount, _boundSamples, depthFormat);
			if (!pso) return;
			auto cmdList = _frameCommandList->GetCmdList();
			D3D12_RESOURCE_BARRIER barriers[3] = {};
			UINT barrierCount = 0;
			transitionParticle(_vfxArgs,     D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT, barriers, barrierCount);
			transitionParticle(_vfxDrawData, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
			transitionParticle(_vfxMeshList, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
			if (barrierCount > 0) cmdList->ResourceBarrier(barrierCount, barriers);

			cmdList->SetPipelineState(pso);
			cmdList->SetGraphicsRootDescriptorTable(Pipeline::ROOT_PARAM_VERTEX_BUFFER_TABLE, buffer->GetDescHeapManager()->GetSrvGpuHandle(Buffer::SRV_INDEX_SCENE_VB));
			cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_DRAW_DATA_SRV,   _vfxDrawData.Resource->GetGPUVirtualAddress());
			cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_OBJECT_DATA_SRV, _vfxMeshList.Resource->GetGPUVirtualAddress());
			D3D12_INDEX_BUFFER_VIEW sceneView = {};
			sceneView.BufferLocation = buffer->GetSceneIB()->GetGPUVirtualAddress();
			sceneView.SizeInBytes    = static_cast<UINT>(buffer->GetSceneIndexBufferSize());
			sceneView.Format         = DXGI_FORMAT_R32_UINT;
			cmdList->IASetIndexBuffer(&sceneView);
			for (uint32_t i = 0; i < _vfxMeshCount; ++i)
			{
				if (_vfxMeshes[i].IndexCount == 0) continue;
				uint32_t meshConstants[Pipeline::PASS_CONSTANT_COUNT] = {};
				std::memcpy(meshConstants, constants, sizeof(meshConstants));
				meshConstants[4] = _vfxMeshes[i].BaseVertex;
				meshConstants[5] = i;
				cmdList->SetGraphicsRoot32BitConstants(Pipeline::ROOT_PARAM_PASS_CONSTANTS, Pipeline::PASS_CONSTANT_COUNT, meshConstants, 0);
				cmdList->ExecuteIndirect(_currentPipeline->GetParticleDrawSignature(), 1, _vfxArgs.Resource->Get(), VFX_ARGS_MESH + VFX_ARGS_MESH_STRIDE * i, nullptr, 0);
			}
			if (_scene.ObjectData != 0) cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_OBJECT_DATA_SRV, _scene.ObjectData);
			if (_draws[_frameIndex].Gpu) cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_DRAW_DATA_SRV, _draws[_frameIndex].Gpu->GetGPUVirtualAddress());
		}

		// v5.3 VX3 : Ribbon の帯 (四角 × リングの点の合計。続いていない所は頂点シェーダーが消す)。インデックスバッファは四角の物 (呼んだ側が付けている)
		void CommandContext::drawVfxRibbons(Buffer* buffer, const uint32_t* constants, ID3D12PipelineState* pso)
		{
			(void)buffer;
			const uint32_t slots = (std::min)(_vfxSettings.RibbonSlots, RHI::MAX_VFX_RIBBON_SLOTS);
			if (slots == 0 || !pso) return;
			auto cmdList = _frameCommandList->GetCmdList();
			D3D12_RESOURCE_BARRIER barriers[1] = {};
			UINT barrierCount = 0;
			transitionParticle(_vfxRibbon, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, barriers, barrierCount);
			if (barrierCount > 0) cmdList->ResourceBarrier(barrierCount, barriers);
			cmdList->SetPipelineState(pso);
			cmdList->SetGraphicsRoot32BitConstants(Pipeline::ROOT_PARAM_PASS_CONSTANTS, Pipeline::PASS_CONSTANT_COUNT, constants, 0);
			cmdList->SetGraphicsRootShaderResourceView(Pipeline::ROOT_PARAM_DRAW_DATA_SRV, _vfxRibbon.Resource->GetGPUVirtualAddress());
			cmdList->DrawIndexedInstanced(6, slots, 0, 0, 0);
		}

		// ==============================================================
		// v5.2 VX2 : VFX Editor のプレビューの窓 (drawPreview の中から。描画先は窓の RGBA8 + Depth32)
		//   vfxDraw.shader の cbuffer FrameData (先頭 240byte) を窓のカメラで作って b0 に付け、プレビューの粒だけを描く
		//   窓の深度は読まない (ソフト無し)。VFX の PSO は深度を使わないので、描く間だけ DSV を外す。b0 は呼んだ側が戻す
		// ==============================================================

		void CommandContext::drawVfxPreview(Buffer* buffer, uint32_t view, uint8_t* mapped, D3D12_GPU_VIRTUAL_ADDRESS address)
		{
			if (!_vfxEverUpdated || _vfxCapacity == 0 || !_currentPipeline->IsVfxAvailable() || _boundColorCount == 0) return;
			if (_vfxPreview.PreviewView == 0 || _vfxPreview.PreviewView != view) return;
			using namespace ::DirectX;

			// v5.4 VX4 : 全部の FrameConstants (光を受ける粒 / 自分のシェーダーがライト / 影 / クラスターの値を読む。ライトは 0 個、影なし)
			using PreviewFrameConstants = Buffer::FrameConstants;
			static_assert(sizeof(PreviewFrameConstants) <= Buffer::FRAME_SLOT_SIZE, "PreviewFrameConstants must fit in FRAME_SLOT_SIZE");

			const XMMATRIX viewMatrix = XMLoadFloat4x4(reinterpret_cast<const XMFLOAT4X4*>(_vfxPreview.View));
			const XMMATRIX projection = XMLoadFloat4x4(reinterpret_cast<const XMFLOAT4X4*>(_vfxPreview.Projection));
			XMVECTOR determinant;
			const XMMATRIX invViewProj = XMMatrixInverse(&determinant, XMMatrixMultiply(viewMatrix, projection));
			PreviewFrameConstants frame = {};
			XMStoreFloat4x4(&frame.View,        XMMatrixTranspose(viewMatrix));   // HLSL の cbuffer は列優先で読むので転置
			XMStoreFloat4x4(&frame.Projection,  XMMatrixTranspose(projection));
			XMStoreFloat4x4(&frame.InvViewProj, XMMatrixTranspose(invViewProj));
			for (int i = 0; i < 3; ++i) frame.CameraPosition[i] = _vfxPreview.CameraPosition[i];
			const float width  = static_cast<float>((std::max)(_vfxPreview.Width, 1u));
			const float height = static_cast<float>((std::max)(_vfxPreview.Height, 1u));
			frame.ScreenSize[0]    = width;
			frame.ScreenSize[1]    = height;
			frame.InvScreenSize[0] = 1.0f / width;
			frame.InvScreenSize[1] = 1.0f / height;
			frame.LightCount       = 0;
			frame.Ambient[0] = 0.35f; frame.Ambient[1] = 0.37f; frame.Ambient[2] = 0.42f;
			frame.LightingModel    = 1;   // Lambert (光を受ける粒は vfxDraw.shader がプレビューの決まった光にする)
			frame.ShadowLightIndex = 0xFFFFFFFFu;
			frame.ShadowCascadeCount = 0;
			frame.LocalShadowTexture = 0xFFFFFFFFu;
			frame.ClusterEnabled   = 0;
			frame.DirectionalCount = 0;
			std::memcpy(mapped, &frame, sizeof(frame));

			auto cmdList = _frameCommandList->GetCmdList();
			cmdList->SetGraphicsRootConstantBufferView(Pipeline::ROOT_PARAM_GLOBAL_CBV, address);
			{
				// v5.3 VX3 : Mesh の粒は窓の深度を付けたまま (比べて書く)
				uint32_t meshConstants[Pipeline::PASS_CONSTANT_COUNT] = {};
				meshConstants[0] = 0xFFFFFFFFu;
				meshConstants[1] = 1u;
				meshConstants[2] = _vfxPreview.DebugMode;
				drawVfxMeshes(buffer, meshConstants, Pipeline::PREVIEW_DEPTH_FORMAT);
			}
			cmdList->OMSetRenderTargets(_boundColorCount, _boundRtvs, FALSE, nullptr);
			drawVfxList(buffer, 0xFFFFFFFFu, 1.0f, true, _vfxPreview.DebugMode, false);
			const D3D12_CPU_DESCRIPTOR_HANDLE dsv = boundDsv();
			cmdList->OMSetRenderTargets(_boundColorCount, _boundRtvs, FALSE, &dsv);
			++_previewDrawCount;
		}
	}
}

/************************************
* End of file
************************************/
