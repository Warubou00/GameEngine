
/***********************************************************************************
* @file    RenderHardwareInterface.h
* @brief   RHI構造
* @details 公開インターフェイス IRenderHardwareInterface (Public/rhi.h) の DirectX12 実装。
*          このクラス自体は RHI.dll の外には出さない (RHI_CreateRenderHardwareInterface で生成する)
*
* @author  Keigo Onari
* @date    2026/1/13
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
*
* @note    以前はモデルの読み込みやカメラ (Renderer の型) もここで扱っていたため、RHI が Renderer に依存していた。
*          それらは Renderer::SceneRenderer に移し、ここは GPU の仕事だけにした (Phase 3)
************************************************************************************/

#pragma once
#ifndef RENDER_HARDWARE_INTERFACE_H_
#define RENDER_HARDWARE_INTERFACE_H_

/******************************************************************
* Include Headers
******************************************************************/
#include <chrono>
#include <memory>
#include "Public/rhi.h"
#include "Profiler/debugUI.h"
#include "Profiler/profiler.h"

/******************************************************************
* Structure Declarations
******************************************************************/

namespace RHI
{

    namespace ObjectInterface
    {
        class Device;
        class CommandContext;
        class Buffer;
        class Pipeline;
    }

    class RenderHardwareInterface final : public IRenderHardwareInterface
    {
    public:          /*---コンストラクタ・デストラクタ---*/
        RenderHardwareInterface();
        ~RenderHardwareInterface()override;

        RenderHardwareInterface(const RenderHardwareInterface&) = delete;
        RenderHardwareInterface& operator=(const RenderHardwareInterface&) = delete;

    public:          /*---IRenderHardwareInterface---*/

        bool Initialize(const InitializeDesc& desc, InitializeResult* outResult)override;
        void Shutdown()override;
        bool IsInitialized()const override { return _isInitialized; }

        bool     Resize(uint32_t width, uint32_t height)override;
        uint32_t GetWidth()const override;
        uint32_t GetHeight()const override;
        bool     SetRenderSize(uint32_t width, uint32_t height)override;

        VertexRange  UploadVertices(const Vertex* vertices, uint32_t count)override;
        IndexRange   UploadIndices(const uint32_t* indices, uint32_t count)override;
        void         LoadTextures(const wchar_t* const* filePaths, uint32_t count, TextureHandle* outHandles)override;
        DecodedTextures* DecodeTextures(const wchar_t* const* filePaths, uint32_t count)override;   // v1.17 (S4)
        void         CreateDecodedTextures(DecodedTextures* decoded, TextureHandle* outHandles)override;
        void         ReleaseDecodedTextures(DecodedTextures* decoded)override;
        MaterialHandle CreateMaterial(const MaterialDesc& desc)override;
        void UpdateMaterial(MaterialHandle material, const MaterialDesc& desc)override;
        void ReleaseResources(const VertexRange* vertices, uint32_t vertexCount, const IndexRange* indices, uint32_t indexCount,
                              const MaterialHandle* materials, uint32_t materialCount, const TextureHandle* textures, uint32_t textureCount)override;
        bool ReloadShaders()override;
        uint64_t GetMeshBytesUsed()const override;
        // AN4 : GPU スキニング
        SkinRange   UploadSkin(const SkinVertex* vertices, uint32_t count)override;
        void        ReleaseSkin(SkinRange range)override;
        SkinHandle  CreateSkinInstance(VertexRange source, SkinRange skin, uint32_t boneCount)override;
        VertexRange GetSkinOutput(SkinHandle instance)const override;
        void        SetSkinPose(SkinHandle instance, const float* matrices, uint32_t boneCount)override;
        void        SetSkinBounds(SkinHandle instance, const float* sphere)override;
        void        DestroySkinInstance(SkinHandle instance)override;
        void        GetSkinStats(uint32_t* outInstances, uint32_t* outVertices, float* outGpuMs)const override;
        uint32_t    GetShadowCascadePlanes(float* outPlanes, uint32_t capacityPlanes)const override;
        void        SetPreviewItems(uint32_t view, const DrawItem* items, uint32_t count) override;
        void        SetPreviewFrame(uint32_t view, const PreviewFrame& frame, const DebugLineVertex* lines, uint32_t lineVertexCount,
                                    uint32_t depthLineVertexCount) override;
        uint32_t    GetRenderTargetTexture(RenderTargetHandle target)const override;
        void        RequestSkinReadback(SkinHandle instance)override;
        uint32_t    ReadSkinReadback(Vertex* outVertices, uint32_t maxCount)override;
        ObjectHandle CreateObject()override;
        void         DestroyObject(ObjectHandle object)override;
        void         UpdateObject(ObjectHandle object, const ObjectConstants& constants)override;
        void         SetViewProjection(const ::DirectX::XMFLOAT4X4& view, const ::DirectX::XMFLOAT4X4& projection)override;
        void         SetCameraViews(const CameraView* views, uint32_t count)override;

        bool Render(const DrawItem* items, uint32_t count, const RenderCommand* commands, uint32_t commandCount)override;

        RenderTargetHandle     CreateRenderTarget(const RenderTargetDesc& desc)override;
        void                   DestroyRenderTarget(RenderTargetHandle handle)override;
        uint32_t               GetMaxSampleCount() const override;
        FullscreenShaderHandle LoadFullscreenShader(const wchar_t* filePath, const char* entry)override;
        FullscreenShaderHandle CreateFullscreenShaderSource(const char* source, const char* name, const char* entry, char* error, uint32_t errorCapacity)override;   // v2.5
        void                   SetPassData(const float* data, uint32_t float4Count)override;   // v2.5
        void                   SetLights(const LightData* lights, uint32_t count)override;
        void                   SetLightingSettings(const LightingSettings& settings)override;
        void                   SetShadowSettings(const ShadowSettings& settings)override;
        void                   SetDebugLines(const DebugLineVertex* vertices, uint32_t count)override;
        void                   SetDebugTriangles(const DebugLineVertex* vertices, uint32_t count)override;   // v2.2
        void                   SetUIDrawData(const UIVertex* vertices, uint32_t vertexCount, const uint16_t* indices, uint32_t indexCount,
                                             const UIDrawCommand* commands, uint32_t commandCount)override;
        uint32_t               CreateUITexture(uint32_t width, uint32_t height, const uint8_t* rgba)override;
        bool                   ReleaseUITexture(uint32_t texture)override;   // v2.3
        uint32_t               CreateCustomShader(const char* source, const CustomShaderSettings& settings, char* error, uint32_t errorCapacity)override;
        bool                   PrecompileShader(uint32_t kind, const char* source, const char* name, const char* entry, char* files, uint32_t filesCapacity, char* error, uint32_t errorCapacity)override;   // v8.5
        bool                   UpdateCustomShader(uint32_t shader, const char* source, const CustomShaderSettings& settings, char* error, uint32_t errorCapacity)override;
        void                   DestroyCustomShader(uint32_t shader)override;
        void                   SetMaterialShader(MaterialHandle material, uint32_t shader, const float* params, uint32_t paramCount)override;
        TextureHandle          CreateTexture3D(uint32_t width, uint32_t height, uint32_t depth, uint32_t channels, const uint8_t* data)override;
        uint32_t               GetCustomDrawCount()const override;
        uint32_t               GetCustomOutlineCount()const override;   // v7.3
        void                   SetParticleCapacity(uint32_t capacity)override;
        void                   SetParticleEmitters(const ParticleEmitterData* emitters, uint32_t count, const ParticleFrameSettings& settings)override;
        ParticleStats          GetParticleStats()const override;
        void                   SetVfxCapacity(uint32_t capacity)override;
        void                   SetVfxLut(const float* rgba, uint32_t rows)override;
        void                   SetVfxEmitters(const VfxEmitterData* emitters, uint32_t count, const VfxFrameSettings& settings)override;
        VfxStats               GetVfxStats()const override;
        uint32_t               GetVfxEmitterAlive(uint32_t* outCounts, uint32_t count)const override;
        void                   SetVfxPreview(const VfxPreviewView& preview)override;
        void                   SetVfxMeshes(const VfxMeshRange* meshes, uint32_t count)override;   // v5.3 VX3
        void                   SetVfxShader(uint32_t slot, uint32_t customShader, const float* params, uint32_t paramCount)override;   // v5.4 VX4
        uint32_t               CreateVfxKernel(const char* source, char* error, uint32_t errorCapacity)override;   // v5.5 VX5
        void                   DestroyVfxKernel(uint32_t kernel)override;
        void                   SetVfxCustom(const uint32_t* kernels, uint32_t kernelCount, const float* params, uint32_t paramCount, uint32_t flags)override;
        void                   SetVfxPoints(const float* points, uint32_t count)override;
        void                   SetVfxWorld(const float* data, uint32_t count)override;          // v5.6 VX6
        void                   SetVfxVolumes(const uint32_t* data, uint32_t count)override;
        void                   SetVfxSeek(const uint32_t* slots, uint32_t slotCount, const VfxEmitterData* steps, uint32_t stepCount, float stepDeltaTime)override;   // v5.7 VX7
        uint32_t               GetVfxEvents(VfxEventRecord* outEvents, uint32_t capacity, VfxEventStats* outStats)const override;
        uint32_t               GetVfxEmitterBounds(float* outBounds, uint32_t count)const override;   // v5.8 VX8
        uint32_t               CreateVfxKernelEx(const char* source, uint8_t* bytecode, uint32_t capacity, uint32_t* bytecodeSize, char* error, uint32_t errorCapacity)override;
        uint32_t               CreateVfxKernelFromBytecode(const uint8_t* bytecode, uint32_t size, char* error, uint32_t errorCapacity)override;
        uint64_t               GetVfxKernelKey(const char* source)override;
        void WaitForGpu()override;

        void SetIndirectDrawEnabled(bool enabled)override;
        bool IsIndirectDrawEnabled()const override;
        void SetInstancingEnabled(bool enabled)override;
        bool IsInstancingEnabled()const override;
        void SetGpuCullingEnabled(bool enabled)override;
        bool IsGpuCullingEnabled()const override;
        void SetOcclusionCullingEnabled(bool enabled)override;
        bool IsOcclusionCullingEnabled()const override;
        void SetClusterCullingEnabled(bool enabled)override;
        bool IsClusterCullingEnabled()const override;
        bool SetIndexClusters(uint32_t firstIndex, uint32_t indexCount, const MeshClusterDesc* clusters, uint32_t count)override;
        void SetClusterViewEnabled(bool enabled)override;

        void SetProfilerVisible(bool visible)override { _debugUI.SetVisible(visible); }
        bool IsProfilerVisible()const override         { return _debugUI.IsVisible(); }
        void ReportProfilerValue(const char* name, double value)override { _profiler.SetValue(name, value); }
        void SetProfilerInfo(const char* name, const char* text)override { if (name && text) _profiler.SetInfo(name, text); }
        // v1.10 : 計測値を外 (エディターの窓) から読む
        void SetProfilerOverlayEnabled(bool enabled)override { _debugUI.SetOverlayEnabled(enabled); }
        bool GetProfilerFrame(ProfilerFrameData& out)const override { if (!_isInitialized) return false; _profiler.GetFrameData(out); return true; }
        uint32_t GetProfilerValues(double* values, uint32_t capacity)const override { return _profiler.GetValues(values, capacity); }
        const char* GetProfilerValueName(uint32_t index)const override { return _profiler.GetValueName(index); }
        uint32_t GetProfilerInfoCount()const override { return _profiler.GetInfoCount(); }
        bool GetProfilerInfo(uint32_t index, const char** name, const char** text)const override { return _profiler.GetInfo(index, name, text); }
        const char* GetGpuName()const override { return _profiler.GetGpuName(); }
        // v1.10 P2 : 描画パス (CommandContext_Passes.cpp)
        uint32_t RegisterPassName(const char* name)override;
        const char* GetPassName(uint32_t id)const override;
        void SetPassTimingEnabled(bool enabled)override;
        uint32_t GetPassTimings(PassTiming* out, uint32_t capacity)const override;
        void SetRenderTargetName(RenderTargetHandle handle, const char* name)override;
        // v7.9 L2D2 : 外の描画
        uint32_t RegisterExternalDraw(ExternalDrawCallback callback, void* user)override;
        void     UnregisterExternalDraw(uint32_t id)override;
        uint32_t GetExternalDrawCount()const override;
        // v1.12 P3 : Render Graph Viewer
        void SetRenderGraphCapture(bool enabled)override;
        bool GetRenderGraph(RenderGraphPass* passes, uint32_t passCapacity, uint32_t* passCount,
                            RenderGraphResource* resources, uint32_t resourceCapacity, uint32_t* resourceCount,
                            RenderGraphAccess* accesses, uint32_t accessCapacity, uint32_t* accessCount)const override;
        uint32_t GetRenderTargetName(RenderTargetHandle handle, char* out, uint32_t size)const override;
        void SetDebugReadTarget(RenderTargetHandle handle)override;
        // v1.13 P4 : Frame Debugger
        void SetFrameDebugger(const FrameDebugSettings& settings)override;
        bool GetFrameDebugEvents(FrameDebugEvent* events, uint32_t eventCapacity, uint32_t* eventCount,
                                 RenderGraphPass* passes, uint32_t passCapacity, uint32_t* passCount,
                                 FrameDebugResult* result)const override;

    private:         /*---メンバ変数---*/
        // 破棄は Shutdown で「GPU 完了待ち → Pipeline / Buffer / CommandContext → Device」の順に行う
        std::unique_ptr<ObjectInterface::Device>         _device;
        std::unique_ptr<ObjectInterface::CommandContext> _commandContext;
        std::unique_ptr<ObjectInterface::Buffer>         _buffer;
        std::unique_ptr<ObjectInterface::Pipeline>       _pipeline;

        // プロファイラー (ImGui)
        DebugUI  _debugUI;
        Profiler _profiler;
        std::chrono::steady_clock::time_point _lastFrameStart;
        bool     _hasLastFrame = false;

        bool _isInitialized = false;     // 初期化が最後まで成功したか
    };

}


#endif // RENDER_HARDWARE_INTERFACE_H_

/************************************
* End of file
************************************/
