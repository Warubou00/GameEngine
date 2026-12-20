// =============================================================================
// Live2D.dll (v7.9 L2D2) : C の関数 (live2d.h) と、RHI の外の描画から呼ばれる関数
// =============================================================================
#include "live2d.h"

#include <chrono>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <malloc.h>
#include <map>
#include <memory>
#include <string>

#include "Live2DUserModel.hpp"
#include "Live2DFiles.hpp"

#include "Model/CubismModel.hpp"
#include "Id/CubismId.hpp"
#include "Rendering/D3D12/CubismRenderer_D3D12.hpp"
#include "Rendering/D3D12/CubismDeviceInfo_D3D12.hpp"

using namespace Live2D::Cubism::Framework;
using namespace Live2D::Cubism::Framework::Rendering;

namespace
{
    // フレームワークのメモリ (SDK の見本の LAppAllocator と同じ)
    class Allocator : public ICubismAllocator
    {
    public:
        void* Allocate(const csmSizeType size) override { return std::malloc(size); }
        void Deallocate(void* memory) override { std::free(memory); }
        void* AllocateAligned(const csmSizeType size, const csmUint32 alignment) override { return _aligned_malloc(size, alignment); }
        void DeallocateAligned(void* alignedMemory) override { _aligned_free(alignedMemory); }
    };

    Allocator               s_allocator;
    CubismFramework::Option s_option;
    bool                    s_started = false;
    std::string             s_lastError;
    std::map<uint32_t, std::unique_ptr<Live2DEngine::UserModel>> s_models;
    uint32_t                s_nextId = 1;

    // 描画 (最初の描画で決まる)
    ID3D12Device*           s_device = nullptr;
    CubismDeviceInfo_D3D12* s_deviceInfo = nullptr;
    uint64_t                s_frameSerial = 0;     // 最後に描いたエンジンのフレーム
    bool                    s_frameOpen = false;   // DeviceInfo の BeginFrame をした (EndFrame は次のフレームの初めに)
    Live2DStats             s_stats;               // 最後に描き終えたフレーム
    Live2DStats             s_current;             // 描いている途中のフレーム
    double                  s_updateMs = 0.0;      // このフレームの Live2D_Update の時間

    void coreLog(const char* message)
    {
        std::fprintf(stderr, "[Live2D] %s\n", message);
    }

    // フレームワークがファイルを読む時 (このライブラリでは使わないが、指定しないと読めない)
    csmByte* loadFile(const std::string filePath, csmSizeInt* outSize)
    {
        std::vector<uint8_t> data;
        if (!Live2DEngine::ReadAllBytes(filePath, data))
        {
            *outSize = 0;
            return nullptr;
        }
        csmByte* buffer = static_cast<csmByte*>(std::malloc(data.size()));
        std::memcpy(buffer, data.data(), data.size());
        *outSize = static_cast<csmSizeInt>(data.size());
        return buffer;
    }

    void releaseBytes(csmByte* data)
    {
        std::free(data);
    }

    Live2DEngine::UserModel* find(uint32_t id)
    {
        const auto found = s_models.find(id);
        return found == s_models.end() ? nullptr : found->second.get();
    }

    uint32_t copyString(const char* text, char* out, uint32_t capacity)
    {
        if (!text) text = "";
        const uint32_t length = static_cast<uint32_t>(std::strlen(text));
        if (out && capacity > 0)
        {
            const uint32_t n = length < capacity - 1 ? length : capacity - 1;
            std::memcpy(out, text, n);
            out[n] = '\0';
        }
        return length;
    }

    // フレームの区切り : 前のフレームの DeviceInfo を閉じて、このフレームを始める
    void beginFrame(uint64_t serial)
    {
        if (serial == s_frameSerial && s_frameOpen) return;
        if (s_frameOpen)
        {
            s_deviceInfo->EndFrame();
            s_current.Barriers       = s_deviceInfo->GetBarriersThisFrame();
            s_current.Copies         = s_deviceInfo->GetCopiesThisFrame();
            s_current.SrvDescriptors = s_deviceInfo->GetSrvDescriptorsThisFrame();
            s_current.UploadBytes    = s_deviceInfo->GetUploadBytesThisFrame();
            s_stats = s_current;
        }
        s_current = Live2DStats();
        s_current.UpdateCpuMs = static_cast<float>(s_updateMs);   // このフレームの前に動かした分
        s_updateMs = 0.0;
        s_deviceInfo->BeginFrame();
        s_frameSerial = serial;
        s_frameOpen = true;
    }

    // RHI の DrawExternal から呼ばれる (今の描画先へ、Arg のモデルを描く)
    void drawCallback(const Live2DDrawContext* context, void* /*user*/)
    {
        if (!s_started || !context || !context->Device || !context->CommandList) return;
        ID3D12Device* device = static_cast<ID3D12Device*>(context->Device);
        if (!s_device)
        {
            // 初めての描画 : エンジンのデバイスと、同時に作るフレームの数で D3D12 版のレンダラーを用意する
            CubismRenderer_D3D12::SetConstantSettings(context->FrameCount, device);
            s_deviceInfo = CubismDeviceInfo_D3D12::GetDeviceInfo(device);
            s_device = device;
        }
        else if (device != s_device)
        {
            static bool warned = false;
            if (!warned) { coreLog("the device was changed. Live2D draws only on the first device."); warned = true; }
            return;
        }
        if (!s_deviceInfo) return;
        const auto start = std::chrono::steady_clock::now();
        beginFrame(context->FrameSerial);

        Live2DEngine::UserModel* model = find(context->Arg);
        if (!model) return;
        D3D12_CPU_DESCRIPTOR_HANDLE rtv = {};
        rtv.ptr = static_cast<SIZE_T>(context->Rtv);
        model->Draw(device, static_cast<ID3D12GraphicsCommandList*>(context->CommandList), rtv, static_cast<DXGI_FORMAT>(context->Format),
                    context->Width, context->Height);
        s_current.DrawnModels++;
        s_current.DrawCalls += model->GetLastDrawCalls();
        s_current.DrawCpuMs += static_cast<float>(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count());
    }
}

// ---------- 開始 / 終了 ----------

LIVE2D_API int32_t Live2D_GetApiVersion()
{
    return LIVE2D_API_VERSION;
}

LIVE2D_API int32_t Live2D_Startup()
{
    if (s_started) return 1;
    s_option.LogFunction = coreLog;
    s_option.LoggingLevel = CubismFramework::Option::LogLevel_Warning;
    s_option.LoadFileFunction = loadFile;
    s_option.ReleaseBytesFunction = releaseBytes;
    if (!CubismFramework::StartUp(&s_allocator, &s_option))
    {
        s_lastError = "CubismFramework::StartUp failed";
        return 0;
    }
    CubismFramework::Initialize();
    s_started = true;
    return 1;
}

LIVE2D_API void Live2D_Shutdown()
{
    if (!s_started) return;
    // モデル (レンダラーの持ち物は DeviceInfo へ) → DeviceInfo (GPU は終わっている前提) → フレームワーク
    s_models.clear();
    CubismDeviceInfo_D3D12::ReleaseAllDeviceInfo();
    s_device = nullptr;
    s_deviceInfo = nullptr;
    s_frameOpen = false;
    s_frameSerial = 0;
    CubismFramework::Dispose();
    CubismFramework::CleanUp();
    s_started = false;
}

LIVE2D_API Live2DDrawCallback Live2D_GetDrawCallback()
{
    return drawCallback;
}

LIVE2D_API uint32_t Live2D_GetLastError(char* out, uint32_t capacity)
{
    return copyString(s_lastError.c_str(), out, capacity);
}

// ---------- モデル ----------

LIVE2D_API uint32_t Live2D_LoadModel(const char* model3JsonPath)
{
    if (!s_started && !Live2D_Startup()) return 0;
    if (!model3JsonPath || model3JsonPath[0] == '\0')
    {
        s_lastError = "path is empty";
        return 0;
    }
    auto model = std::make_unique<Live2DEngine::UserModel>();
    std::string error;
    if (!model->Load(model3JsonPath, error))
    {
        s_lastError = error;
        return 0;
    }
    const uint32_t id = s_nextId++;
    s_models[id] = std::move(model);
    return id;
}

LIVE2D_API void Live2D_ReleaseModel(uint32_t model)
{
    s_models.erase(model);   // GPU の物は DeviceInfo が使い終わってから捨てる
}

LIVE2D_API void Live2D_Update(uint32_t model, float deltaSeconds)
{
    if (auto* m = find(model))
    {
        const auto start = std::chrono::steady_clock::now();
        m->Update(deltaSeconds);
        s_updateMs += std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
    }
}

LIVE2D_API void Live2D_SetFeatures(uint32_t model, uint32_t features)
{
    if (auto* m = find(model)) m->SetFeatures(features);
}

LIVE2D_API void Live2D_SetDrawSettings(uint32_t model, const Live2DDrawSettings* settings)
{
    if (auto* m = find(model)) if (settings) m->SetDrawSettings(*settings);
}

LIVE2D_API int32_t Live2D_GetCanvasSize(uint32_t model, float* outWidth, float* outHeight)
{
    auto* m = find(model);
    if (!m || !m->GetModel()) return 0;
    if (outWidth) *outWidth = m->GetModel()->GetCanvasWidthPixel();
    if (outHeight) *outHeight = m->GetModel()->GetCanvasHeightPixel();
    return 1;
}

// ---------- モーション ----------

LIVE2D_API uint32_t Live2D_GetMotionGroupCount(uint32_t model)
{
    auto* m = find(model);
    return m ? m->GetMotionGroupCount() : 0;
}

LIVE2D_API uint32_t Live2D_GetMotionGroupName(uint32_t model, uint32_t index, char* out, uint32_t capacity)
{
    auto* m = find(model);
    return copyString(m ? m->GetMotionGroupName(index) : nullptr, out, capacity);
}

LIVE2D_API uint32_t Live2D_GetMotionCount(uint32_t model, const char* group)
{
    auto* m = find(model);
    return m ? m->GetMotionCount(group) : 0;
}

LIVE2D_API int32_t Live2D_StartMotion(uint32_t model, const char* group, uint32_t index, int32_t priority, int32_t loop)
{
    auto* m = find(model);
    return m && m->StartMotion(group, index, priority, loop != 0) ? 1 : 0;
}

LIVE2D_API int32_t Live2D_StartRandomMotion(uint32_t model, const char* group, int32_t priority)
{
    auto* m = find(model);
    return m && m->StartRandomMotion(group, priority) ? 1 : 0;
}

LIVE2D_API int32_t Live2D_IsMotionFinished(uint32_t model)
{
    auto* m = find(model);
    return !m || m->IsMotionFinished() ? 1 : 0;
}

LIVE2D_API void Live2D_StopAllMotions(uint32_t model)
{
    if (auto* m = find(model)) m->StopAllMotions();
}

// ---------- 表情 ----------

LIVE2D_API uint32_t Live2D_GetExpressionCount(uint32_t model)
{
    auto* m = find(model);
    return m ? m->GetExpressionCount() : 0;
}

LIVE2D_API uint32_t Live2D_GetExpressionName(uint32_t model, uint32_t index, char* out, uint32_t capacity)
{
    auto* m = find(model);
    return copyString(m ? m->GetExpressionName(index) : nullptr, out, capacity);
}

LIVE2D_API int32_t Live2D_SetExpression(uint32_t model, const char* name)
{
    auto* m = find(model);
    return m && m->SetExpression(name) ? 1 : 0;
}

// ---------- 当たり (v7.10 L2D3) ----------

LIVE2D_API uint32_t Live2D_GetHitAreaCount(uint32_t model)
{
    auto* m = find(model);
    return m ? m->GetHitAreaCount() : 0;
}

LIVE2D_API uint32_t Live2D_GetHitAreaName(uint32_t model, uint32_t index, char* out, uint32_t capacity)
{
    auto* m = find(model);
    return copyString(m ? m->GetHitAreaName(index) : nullptr, out, capacity);
}

LIVE2D_API int32_t Live2D_HitTest(uint32_t model, const char* area, float u, float v)
{
    auto* m = find(model);
    return m && area && m->HitTest(area, u, v) ? 1 : 0;
}

// ---------- パラメーター ----------

LIVE2D_API uint32_t Live2D_GetParameterCount(uint32_t model)
{
    auto* m = find(model);
    return m && m->GetModel() ? static_cast<uint32_t>(m->GetModel()->GetParameterCount()) : 0;
}

LIVE2D_API uint32_t Live2D_GetParameterName(uint32_t model, uint32_t index, char* out, uint32_t capacity)
{
    auto* m = find(model);
    const char* name = nullptr;
    if (m && m->GetModel() && index < Live2D_GetParameterCount(model)) name = m->GetModel()->GetParameterId(static_cast<csmUint32>(index))->GetString().GetRawString();
    return copyString(name, out, capacity);
}

LIVE2D_API int32_t Live2D_FindParameter(uint32_t model, const char* name)
{
    auto* m = find(model);
    if (!m || !m->GetModel() || !name) return -1;
    const uint32_t count = Live2D_GetParameterCount(model);
    for (uint32_t i = 0; i < count; ++i)
    {
        if (std::strcmp(m->GetModel()->GetParameterId(i)->GetString().GetRawString(), name) == 0) return static_cast<int32_t>(i);
    }
    return -1;
}

LIVE2D_API int32_t Live2D_GetParameterInfo(uint32_t model, uint32_t index, Live2DParameterInfo* out)
{
    auto* m = find(model);
    if (!m || !m->GetModel() || !out || index >= Live2D_GetParameterCount(model)) return 0;
    CubismModel* cubism = m->GetModel();
    const csmInt32 i = static_cast<csmInt32>(index);
    out->Value   = cubism->GetParameterValue(i);
    out->Minimum = cubism->GetParameterMinimumValue(static_cast<csmUint32>(i));
    out->Maximum = cubism->GetParameterMaximumValue(static_cast<csmUint32>(i));
    out->Default = cubism->GetParameterDefaultValue(static_cast<csmUint32>(i));
    return 1;
}

LIVE2D_API void Live2D_SetParameterOverride(uint32_t model, uint32_t index, float value, float weight)
{
    if (auto* m = find(model)) m->SetParameterOverride(index, value, weight);
}

LIVE2D_API void Live2D_ClearParameterOverride(uint32_t model, int32_t index)
{
    if (auto* m = find(model)) m->ClearParameterOverride(index);
}

LIVE2D_API void Live2D_SetLipSync(uint32_t model, float value)
{
    if (auto* m = find(model)) m->SetLipSync(value);
}

// ---------- パーツ ----------

LIVE2D_API uint32_t Live2D_GetPartCount(uint32_t model)
{
    auto* m = find(model);
    return m && m->GetModel() ? static_cast<uint32_t>(m->GetModel()->GetPartCount()) : 0;
}

LIVE2D_API uint32_t Live2D_GetPartName(uint32_t model, uint32_t index, char* out, uint32_t capacity)
{
    auto* m = find(model);
    const char* name = nullptr;
    if (m && m->GetModel() && index < Live2D_GetPartCount(model)) name = m->GetModel()->GetPartId(static_cast<csmUint32>(index))->GetString().GetRawString();
    return copyString(name, out, capacity);
}

LIVE2D_API float Live2D_GetPartOpacity(uint32_t model, uint32_t index)
{
    auto* m = find(model);
    if (!m || !m->GetModel() || index >= Live2D_GetPartCount(model)) return 0.0f;
    return m->GetModel()->GetPartOpacity(static_cast<csmInt32>(index));
}

// ---------- 確認 ----------

LIVE2D_API void Live2D_GetStats(Live2DStats* out)
{
    if (!out) return;
    *out = s_stats;
    out->Models = static_cast<uint32_t>(s_models.size());
}
