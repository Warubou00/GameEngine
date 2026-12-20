// =============================================================================
// Live2D.dll の確認用 (v7.9 L2D2) : Live2D.dll の C の関数だけで描いて PNG にする
//   - エンジン (RHI) の代わりに自分で D3D12 のデバイス / 描画先を作り、Live2D_GetDrawCallback の関数を呼ぶ
//   - L2D1 の D3D12 版のテスト (CubismD3D12Test) と同じ場面 (乗算済みアルファの物) を描き、compare.py で比べる
//     まばたきは乱数を使うので止める。他 (呼吸 / 物理 / ポーズ) は同じ順に動く
//   - --frames-in-flight で、フレームごとに GPU を待たずに続けて描く (DeviceInfo のフレームの使い回しを確かめる)
// =============================================================================
#include <algorithm>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>

#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wincodec.h>
#include <wrl/client.h>

#include "../../Live2D/Source/live2d.h"

#pragma comment(lib, "d3d12.lib")
#pragma comment(lib, "dxgi.lib")
#pragma comment(lib, "windowscodecs.lib")
#pragma comment(lib, "ole32.lib")

using Microsoft::WRL::ComPtr;

namespace
{
    const uint32_t Width = 1024;
    const uint32_t Height = 1024;
    const uint32_t FrameCount = 2;
    const int RepeatDraw = 3;

    struct Scenario
    {
        const char* Name;
        std::string Model;      // model3.json
        int Frames;             // 描く前に進めるフレーム (1/60 秒ずつ)
        int MotionIndex;        // 最初のグループの何番目 (-1 = 流さない)
        int ExpressionIndex;    // 表情 (-1 = 付けない)
    };

    void Log(const char* format, ...)
    {
        va_list args;
        va_start(args, format);
        vprintf(format, args);
        va_end(args);
        printf("\n");
        fflush(stdout);
    }

    std::wstring ToWide(const std::string& text)
    {
        const int length = MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, NULL, 0);
        std::wstring result(length > 0 ? length - 1 : 0, L'\0');
        if (length > 1) MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, &result[0], length);
        return result;
    }

    bool SavePng(const std::string& path, const uint8_t* rgba, uint32_t rowPitch)
    {
        ComPtr<IWICImagingFactory> factory;
        if (FAILED(CoCreateInstance(CLSID_WICImagingFactory, NULL, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory)))) return false;
        ComPtr<IWICStream> stream;
        factory->CreateStream(&stream);
        if (FAILED(stream->InitializeFromFilename(ToWide(path).c_str(), GENERIC_WRITE))) return false;
        ComPtr<IWICBitmapEncoder> encoder;
        factory->CreateEncoder(GUID_ContainerFormatPng, NULL, &encoder);
        encoder->Initialize(stream.Get(), WICBitmapEncoderNoCache);
        ComPtr<IWICBitmapFrameEncode> frame;
        encoder->CreateNewFrame(&frame, NULL);
        frame->Initialize(NULL);
        frame->SetSize(Width, Height);
        // PNG の書き出しは BGRA しか受けないので並べ替えて渡す (L2D1 と同じ)
        WICPixelFormatGUID format = GUID_WICPixelFormat32bppBGRA;
        frame->SetPixelFormat(&format);
        if (format != GUID_WICPixelFormat32bppBGRA) return false;
        std::vector<uint8_t> bgra(static_cast<size_t>(Width) * Height * 4);
        for (uint32_t y = 0; y < Height; ++y)
        {
            const uint8_t* src = rgba + static_cast<size_t>(rowPitch) * y;
            uint8_t* dst = bgra.data() + static_cast<size_t>(Width) * 4 * y;
            for (uint32_t x = 0; x < Width; ++x)
            {
                dst[x * 4 + 0] = src[x * 4 + 2];
                dst[x * 4 + 1] = src[x * 4 + 1];
                dst[x * 4 + 2] = src[x * 4 + 0];
                dst[x * 4 + 3] = src[x * 4 + 3];
            }
        }
        if (FAILED(frame->WritePixels(Height, Width * 4, static_cast<UINT>(bgra.size()), bgra.data()))) return false;
        frame->Commit();
        encoder->Commit();
        return true;
    }

    D3D12_RESOURCE_BARRIER Transition(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
    {
        D3D12_RESOURCE_BARRIER barrier = {};
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Transition.pResource = resource;
        barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        barrier.Transition.StateBefore = before;
        barrier.Transition.StateAfter = after;
        return barrier;
    }

    std::string WithSlash(std::string path)
    {
        if (!path.empty() && path.back() != '/' && path.back() != '\\') path += '/';
        return path;
    }
}

int main(int argc, char** argv)
{
    std::string sdk, models, out;
    bool debug = false;
    for (int i = 1; i < argc; ++i)
    {
        const std::string key = argv[i];
        if (key == "--sdk" && i + 1 < argc) sdk = WithSlash(argv[++i]);
        else if (key == "--models" && i + 1 < argc) models = WithSlash(argv[++i]);
        else if (key == "--out" && i + 1 < argc) out = WithSlash(argv[++i]);
        else if (key == "--debug") debug = true;
        else { sdk.clear(); break; }
    }
    if (sdk.empty() || models.empty() || out.empty())
    {
        printf("usage: Live2DDllTest.exe --sdk <dir> --models <dir> --out <dir> [--debug]\n");
        return 2;
    }
    CoInitializeEx(NULL, COINIT_MULTITHREADED);

    // デバイス (高性能な GPU)
    if (debug)
    {
        ComPtr<ID3D12Debug> debugController;
        if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debugController)))) debugController->EnableDebugLayer();
    }
    ComPtr<IDXGIFactory6> factory;
    CreateDXGIFactory1(IID_PPV_ARGS(&factory));
    ComPtr<IDXGIAdapter1> adapter;
    factory->EnumAdapterByGpuPreference(0, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE, IID_PPV_ARGS(&adapter));
    ComPtr<ID3D12Device> device;
    if (!adapter || FAILED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device))))
    {
        Log("D3D12 のデバイスが作れない");
        return 1;
    }
    DXGI_ADAPTER_DESC1 adapterDesc = {};
    adapter->GetDesc1(&adapterDesc);
    char adapterName[256] = {};
    WideCharToMultiByte(CP_UTF8, 0, adapterDesc.Description, -1, adapterName, sizeof(adapterName) - 1, NULL, NULL);
    Log("ADAPTER %s", adapterName);
    ComPtr<ID3D12InfoQueue> infoQueue;
    if (debug)
    {
        device.As(&infoQueue);   // 警告も全部数える (描画先には消す色を付けてある)
    }

    ComPtr<ID3D12CommandQueue> queue;
    D3D12_COMMAND_QUEUE_DESC queueDesc = {};
    queueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    device->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&queue));
    ComPtr<ID3D12CommandAllocator> allocators[FrameCount];
    for (auto& a : allocators) device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&a));
    ComPtr<ID3D12GraphicsCommandList> list;
    device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocators[0].Get(), NULL, IID_PPV_ARGS(&list));
    list->Close();
    ComPtr<ID3D12Fence> fence;
    device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence));
    HANDLE event = CreateEvent(NULL, FALSE, FALSE, NULL);
    UINT64 lastFence = 0;
    UINT64 slotFence[FrameCount] = {};
    auto waitFor = [&](UINT64 value)
    {
        if (value != 0 && fence->GetCompletedValue() < value)
        {
            fence->SetEventOnCompletion(value, event);
            WaitForSingleObject(event, INFINITE);
        }
    };

    // 描画先 (RGBA8) と読み戻し
    D3D12_HEAP_PROPERTIES defaultHeap = {};
    defaultHeap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC targetDesc = {};
    targetDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    targetDesc.Width = Width;
    targetDesc.Height = Height;
    targetDesc.DepthOrArraySize = 1;
    targetDesc.MipLevels = 1;
    targetDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    targetDesc.SampleDesc.Count = 1;
    targetDesc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    D3D12_CLEAR_VALUE clearValue = {};
    clearValue.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    ComPtr<ID3D12Resource> target;
    device->CreateCommittedResource(&defaultHeap, D3D12_HEAP_FLAG_NONE, &targetDesc, D3D12_RESOURCE_STATE_RENDER_TARGET, &clearValue, IID_PPV_ARGS(&target));
    D3D12_DESCRIPTOR_HEAP_DESC rtvHeapDesc = {};
    rtvHeapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    rtvHeapDesc.NumDescriptors = 1;
    ComPtr<ID3D12DescriptorHeap> rtvHeap;
    device->CreateDescriptorHeap(&rtvHeapDesc, IID_PPV_ARGS(&rtvHeap));
    const D3D12_CPU_DESCRIPTOR_HANDLE rtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
    device->CreateRenderTargetView(target.Get(), NULL, rtv);
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint = {};
    UINT64 targetBytes = 0;
    device->GetCopyableFootprints(&targetDesc, 0, 1, 0, &footprint, NULL, NULL, &targetBytes);
    D3D12_HEAP_PROPERTIES readbackHeap = {};
    readbackHeap.Type = D3D12_HEAP_TYPE_READBACK;
    D3D12_RESOURCE_DESC bufferDesc = {};
    bufferDesc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
    bufferDesc.Width = targetBytes;
    bufferDesc.Height = 1;
    bufferDesc.DepthOrArraySize = 1;
    bufferDesc.MipLevels = 1;
    bufferDesc.SampleDesc.Count = 1;
    bufferDesc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    ComPtr<ID3D12Resource> readback;
    device->CreateCommittedResource(&readbackHeap, D3D12_HEAP_FLAG_NONE, &bufferDesc, D3D12_RESOURCE_STATE_COPY_DEST, NULL, IID_PPV_ARGS(&readback));

    if (!Live2D_Startup())
    {
        Log("Live2D_Startup が失敗した");
        return 1;
    }
    const Live2DDrawCallback draw = Live2D_GetDrawCallback();

    const std::string res = sdk + "Samples/Resources/";
    const Scenario scenarios[] = {
        { "hiyori_free_pma", models + "hiyori_free/runtime/hiyori_free_t08.model3.json", 45, 0, -1 },
        { "Ren_pma",         res + "Ren/Ren.model3.json",                                60, 0, 0 },
    };

    int failures = 0;
    uint64_t serial = 0;
    uint32_t slot = 0;
    for (const Scenario& scenario : scenarios)
    {
        const uint32_t model = Live2D_LoadModel(scenario.Model.c_str());
        if (model == 0)
        {
            char error[512] = {};
            Live2D_GetLastError(error, sizeof(error));
            Log("SKIP %s : %s", scenario.Name, error);
            ++failures;
            continue;
        }
        // L2D1 のテストと同じ動かし方 (まばたき無し / 最初のグループのモーション / 表情)
        Live2D_SetFeatures(model, LIVE2D_FEATURE_BREATH | LIVE2D_FEATURE_PHYSICS | LIVE2D_FEATURE_POSE);
        if (scenario.MotionIndex >= 0 && Live2D_GetMotionGroupCount(model) > 0)
        {
            char group[128] = {};
            Live2D_GetMotionGroupName(model, 0, group, sizeof(group));
            Live2D_StartMotion(model, group, static_cast<uint32_t>(scenario.MotionIndex), 3, 0);
        }
        if (scenario.ExpressionIndex >= 0)
        {
            char name[128] = {};
            Live2D_GetExpressionName(model, static_cast<uint32_t>(scenario.ExpressionIndex), name, sizeof(name));
            Live2D_SetExpression(model, name);
        }
        for (int frame = 0; frame < scenario.Frames; ++frame) Live2D_Update(model, 1.0f / 60.0f);

        for (int repeat = 0; repeat < RepeatDraw; ++repeat)
        {
            waitFor(slotFence[slot]);
            allocators[slot]->Reset();
            list->Reset(allocators[slot].Get(), NULL);
            const float clear[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
            list->ClearRenderTargetView(rtv, clear, 0, NULL);

            Live2DDrawContext context = {};
            context.Device = device.Get();
            context.CommandList = list.Get();
            context.Rtv = rtv.ptr;
            context.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
            context.Width = Width;
            context.Height = Height;
            context.FrameCount = FrameCount;
            context.FrameSerial = ++serial;
            context.Arg = model;
            draw(&context, NULL);

            const bool save = repeat == RepeatDraw - 1;
            if (save)
            {
                D3D12_RESOURCE_BARRIER barrier = Transition(target.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_COPY_SOURCE);
                list->ResourceBarrier(1, &barrier);
                D3D12_TEXTURE_COPY_LOCATION dst = {};
                dst.pResource = readback.Get();
                dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
                dst.PlacedFootprint = footprint;
                D3D12_TEXTURE_COPY_LOCATION src = {};
                src.pResource = target.Get();
                src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
                list->CopyTextureRegion(&dst, 0, 0, 0, &src, NULL);
                barrier = Transition(target.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_RENDER_TARGET);
                list->ResourceBarrier(1, &barrier);
            }
            list->Close();
            ID3D12CommandList* lists[] = { list.Get() };
            queue->ExecuteCommandLists(1, lists);
            slotFence[slot] = ++lastFence;
            queue->Signal(fence.Get(), lastFence);
            slot = (slot + 1) % FrameCount;
            if (save)
            {
                waitFor(lastFence);
                uint8_t* mapped = NULL;
                const D3D12_RANGE range = { 0, static_cast<SIZE_T>(targetBytes) };
                readback->Map(0, &range, reinterpret_cast<void**>(&mapped));
                const std::string path = out + scenario.Name + ".png";
                if (!SavePng(path, mapped + footprint.Offset, footprint.Footprint.RowPitch))
                {
                    Log("PNG が書けない : %s", path.c_str());
                    ++failures;
                }
                const D3D12_RANGE written = { 0, 0 };
                readback->Unmap(0, &written);
            }
        }
        Live2DStats stats = {};
        Live2D_GetStats(&stats);
        // v7.10 L2D3 : 当たり。UV を 32 x 32 で調べ、当たる所があり、左上の角 (透明) は当たらないこと
        for (uint32_t area = 0; area < Live2D_GetHitAreaCount(model); ++area)
        {
            char name[128] = {};
            Live2D_GetHitAreaName(model, area, name, sizeof(name));
            int hits = 0;
            float minU = 1.0f, maxU = 0.0f, minV = 1.0f, maxV = 0.0f;
            for (int y = 0; y < 32; ++y)
            {
                for (int x = 0; x < 32; ++x)
                {
                    const float u = (x + 0.5f) / 32.0f, v = (y + 0.5f) / 32.0f;
                    if (!Live2D_HitTest(model, name, u, v)) continue;
                    ++hits;
                    minU = (std::min)(minU, u); maxU = (std::max)(maxU, u);
                    minV = (std::min)(minV, v); maxV = (std::max)(maxV, v);
                }
            }
            const bool corner = Live2D_HitTest(model, name, 0.01f, 0.01f) != 0;
            Log("%s HIT %s : %s %d / 1024 cells, u %.2f-%.2f v %.2f-%.2f, corner %s", hits > 0 && !corner ? "OK" : "NG", scenario.Name, name, hits,
                minU, maxU, minV, maxV, corner ? "HIT" : "miss");
            if (hits == 0 || corner) ++failures;
        }
        Log("OK %s : parameters=%u parts=%u motions(group0)=%u expressions=%u", scenario.Name, Live2D_GetParameterCount(model), Live2D_GetPartCount(model),
            Live2D_GetMotionGroupCount(model) > 0 ? 1u : 0u, Live2D_GetExpressionCount(model));
        // GPU を待たずに捨てる (DeviceInfo が使い終わるまで持つ)
        Live2D_ReleaseModel(model);
    }

    // 捨てた物が GPU の使い終わった後に解放されるか (フレームを進めて確かめる)
    for (int i = 0; i < 4; ++i)
    {
        waitFor(slotFence[slot]);
        allocators[slot]->Reset();
        list->Reset(allocators[slot].Get(), NULL);
        Live2DDrawContext context = {};
        context.Device = device.Get();
        context.CommandList = list.Get();
        context.Rtv = rtv.ptr;
        context.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        context.Width = Width;
        context.Height = Height;
        context.FrameCount = FrameCount;
        context.FrameSerial = ++serial;
        context.Arg = 0;   // 無いモデル (フレームを進めるだけ)
        draw(&context, NULL);
        list->Close();
        ID3D12CommandList* lists[] = { list.Get() };
        queue->ExecuteCommandLists(1, lists);
        slotFence[slot] = ++lastFence;
        queue->Signal(fence.Get(), lastFence);
        slot = (slot + 1) % FrameCount;
    }
    waitFor(lastFence);
    Live2D_Shutdown();

    if (infoQueue)
    {
        const UINT64 count = infoQueue->GetNumStoredMessages();
        for (UINT64 i = 0; i < count; ++i)
        {
            SIZE_T length = 0;
            infoQueue->GetMessage(i, NULL, &length);
            std::vector<char> buffer(length);
            D3D12_MESSAGE* message = reinterpret_cast<D3D12_MESSAGE*>(buffer.data());
            infoQueue->GetMessage(i, message, &length);
            if (message->Severity <= D3D12_MESSAGE_SEVERITY_WARNING)
            {
                Log("D3D12 %s : %s", message->Severity <= D3D12_MESSAGE_SEVERITY_ERROR ? "ERROR" : "WARNING", message->pDescription);
                if (message->Severity <= D3D12_MESSAGE_SEVERITY_ERROR) ++failures;
            }
        }
    }
    Log(failures == 0 ? "RESULT PASS" : "RESULT FAIL (%d)", failures);
    return failures == 0 ? 0 : 1;
}
