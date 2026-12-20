// =============================================================================
// Live2D D3D12 移植の確認用 (L2D1) : D3D12 版 (Live2D/CubismFramework の CubismRenderer_D3D12) で描いて PNG にする
//   使い方 : CubismD3D12Test.exe --sdk <SDKのフォルダ/> --models <ひよりのフォルダ/> --out <出力/> [--only 名前] [--perf フレーム数] [--adapter 番号] [--debug]
//   D3D11 版 (CubismD3D11Reference.exe) と同じ場面を同じ大きさで描く。差は compare.py で測る
// =============================================================================
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>
#include <chrono>

#include <d3d12.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

#include "../Common/CubismTestCommon.hpp"

#include "Rendering/D3D12/CubismRenderer_D3D12.hpp"
#include "Rendering/D3D12/CubismDeviceInfo_D3D12.hpp"
#include "Model/CubismModel.hpp"

#pragma comment(lib, "d3d12.lib")
#pragma comment(lib, "dxgi.lib")

using namespace Live2D::Cubism::Framework;
using namespace Live2D::Cubism::Framework::Rendering;
using Microsoft::WRL::ComPtr;
using namespace CubismTest;

namespace
{
    struct Args
    {
        std::string Sdk;
        std::string Models;
        std::string Out;
        std::string Only;
        int Perf = 0;
        int Adapter = -1;
        bool Debug = false;
    };

    std::string WithSlash(std::string path)
    {
        if (!path.empty() && path.back() != '/' && path.back() != '\\')
        {
            path += '/';
        }
        return path;
    }

    bool ParseArgs(int argc, char** argv, Args& args)
    {
        for (int i = 1; i < argc; ++i)
        {
            const std::string key = argv[i];
            const bool hasValue = i + 1 < argc;
            if (key == "--sdk" && hasValue) args.Sdk = WithSlash(argv[++i]);
            else if (key == "--models" && hasValue) args.Models = WithSlash(argv[++i]);
            else if (key == "--out" && hasValue) args.Out = WithSlash(argv[++i]);
            else if (key == "--only" && hasValue) args.Only = argv[++i];
            else if (key == "--perf" && hasValue) args.Perf = atoi(argv[++i]);
            else if (key == "--adapter" && hasValue) args.Adapter = atoi(argv[++i]);
            else if (key == "--debug") args.Debug = true;
            else return false;
        }
        return !args.Sdk.empty() && !args.Models.empty() && !args.Out.empty();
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

    ComPtr<ID3D12Resource> CreateBuffer(ID3D12Device* device, D3D12_HEAP_TYPE heapType, UINT64 size, D3D12_RESOURCE_STATES state)
    {
        D3D12_HEAP_PROPERTIES heap = {};
        heap.Type = heapType;
        D3D12_RESOURCE_DESC desc = {};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        desc.Width = size;
        desc.Height = 1;
        desc.DepthOrArraySize = 1;
        desc.MipLevels = 1;
        desc.SampleDesc.Count = 1;
        desc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        ComPtr<ID3D12Resource> buffer;
        device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, state, NULL, IID_PPV_ARGS(&buffer));
        return buffer;
    }

    // GPU とのやり取り (キュー 1 本、フレームごとのアロケーター)
    class Gpu
    {
    public:
        bool Initialize(bool debug, int adapterIndex)
        {
            if (debug)
            {
                ComPtr<ID3D12Debug> debugController;
                if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debugController))))
                {
                    debugController->EnableDebugLayer();
                }
            }
            ComPtr<IDXGIAdapter1> adapter;
            adapter.Attach(PickAdapter(adapterIndex, AdapterName));
            if (!adapter || FAILED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&Device))))
            {
                return false;
            }
            if (debug)
            {
                ComPtr<ID3D12InfoQueue> infoQueue;
                if (SUCCEEDED(Device.As(&infoQueue)))
                {
                    infoQueue->SetBreakOnSeverity(D3D12_MESSAGE_SEVERITY_ERROR, FALSE);
                    // レンダラーの描画先は 0 (オフスクリーン) と 1 (マスク) で消すので、作る時の消す色は決めていない (速さの警告だけ)
                    D3D12_MESSAGE_ID denied[] = { D3D12_MESSAGE_ID_CLEARRENDERTARGETVIEW_MISMATCHINGCLEARVALUE };
                    D3D12_INFO_QUEUE_FILTER filter = {};
                    filter.DenyList.NumIDs = _countof(denied);
                    filter.DenyList.pIDList = denied;
                    infoQueue->AddStorageFilterEntries(&filter);
                    InfoQueue = infoQueue;
                }
            }
            D3D12_COMMAND_QUEUE_DESC queueDesc = {};
            queueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
            Device->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&Queue));
            for (uint32_t i = 0; i < FrameCount; ++i)
            {
                Device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&Allocators[i]));
                FenceValues[i] = 0;
            }
            Device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, Allocators[0].Get(), NULL, IID_PPV_ARGS(&List));
            List->Close();
            Device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&Fence));
            Event = CreateEvent(NULL, FALSE, FALSE, NULL);

            D3D12_QUERY_HEAP_DESC queryDesc = {};
            queryDesc.Type = D3D12_QUERY_HEAP_TYPE_TIMESTAMP;
            queryDesc.Count = MaxQueries;
            Device->CreateQueryHeap(&queryDesc, IID_PPV_ARGS(&Queries));
            QueryReadback = CreateBuffer(Device.Get(), D3D12_HEAP_TYPE_READBACK, sizeof(UINT64) * MaxQueries, D3D12_RESOURCE_STATE_COMMON);
            Queue->GetTimestampFrequency(&TimestampFrequency);
            return true;
        }

        // 次のフレームを始める (同じ置き場の、前の仕事が終わるのを待つ)
        ID3D12GraphicsCommandList* Begin()
        {
            WaitFor(FenceValues[Slot]);
            Allocators[Slot]->Reset();
            List->Reset(Allocators[Slot].Get(), NULL);
            return List.Get();
        }

        void End()
        {
            List->Close();
            ID3D12CommandList* lists[] = { List.Get() };
            Queue->ExecuteCommandLists(1, lists);
            FenceValues[Slot] = ++LastFence;
            Queue->Signal(Fence.Get(), LastFence);
            Slot = (Slot + 1) % FrameCount;
        }

        void WaitIdle()
        {
            WaitFor(LastFence);
        }

        void WaitFor(UINT64 value)
        {
            if (value != 0 && Fence->GetCompletedValue() < value)
            {
                Fence->SetEventOnCompletion(value, Event);
                WaitForSingleObject(Event, INFINITE);
            }
        }

        // デバッグレイヤーのエラーの数 (出してから消す)
        int FlushMessages()
        {
            if (!InfoQueue)
            {
                return 0;
            }
            int errors = 0;
            const UINT64 count = InfoQueue->GetNumStoredMessages();
            for (UINT64 i = 0; i < count; ++i)
            {
                SIZE_T length = 0;
                InfoQueue->GetMessage(i, NULL, &length);
                std::vector<char> buffer(length);
                D3D12_MESSAGE* message = reinterpret_cast<D3D12_MESSAGE*>(buffer.data());
                InfoQueue->GetMessage(i, message, &length);
                if (message->Severity <= D3D12_MESSAGE_SEVERITY_WARNING)
                {
                    Log("D3D12 %s : %s", message->Severity <= D3D12_MESSAGE_SEVERITY_ERROR ? "ERROR" : "WARNING", message->pDescription);
                    if (message->Severity <= D3D12_MESSAGE_SEVERITY_ERROR)
                    {
                        ++errors;
                    }
                }
            }
            InfoQueue->ClearStoredMessages();
            return errors;
        }

        static const UINT MaxQueries = 4096;   // 時間を測るフレーム 1 個に 2 個

        std::string AdapterName;
        ComPtr<ID3D12Device> Device;
        ComPtr<ID3D12CommandQueue> Queue;
        ComPtr<ID3D12CommandAllocator> Allocators[FrameCount];
        ComPtr<ID3D12GraphicsCommandList> List;
        ComPtr<ID3D12Fence> Fence;
        ComPtr<ID3D12InfoQueue> InfoQueue;
        ComPtr<ID3D12QueryHeap> Queries;
        ComPtr<ID3D12Resource> QueryReadback;
        UINT64 TimestampFrequency = 1;
        HANDLE Event = NULL;
        UINT64 FenceValues[FrameCount] = {};
        UINT64 LastFence = 0;
        uint32_t Slot = 0;
    };

    // テクスチャ (CPU で作ったミップマップごと。すぐに写し終えるまで待つ)
    ComPtr<ID3D12Resource> CreateTexture(Gpu& gpu, const std::vector<Image>& chain)
    {
        ID3D12Device* device = gpu.Device.Get();
        D3D12_HEAP_PROPERTIES heap = {};
        heap.Type = D3D12_HEAP_TYPE_DEFAULT;
        D3D12_RESOURCE_DESC desc = {};
        desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        desc.Width = chain[0].Width;
        desc.Height = chain[0].Height;
        desc.DepthOrArraySize = 1;
        desc.MipLevels = static_cast<UINT16>(chain.size());
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count = 1;
        ComPtr<ID3D12Resource> texture;
        if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, D3D12_RESOURCE_STATE_COPY_DEST, NULL, IID_PPV_ARGS(&texture))))
        {
            return NULL;
        }

        std::vector<D3D12_PLACED_SUBRESOURCE_FOOTPRINT> footprints(chain.size());
        std::vector<UINT> rows(chain.size());
        std::vector<UINT64> rowBytes(chain.size());
        UINT64 total = 0;
        device->GetCopyableFootprints(&desc, 0, static_cast<UINT>(chain.size()), 0, footprints.data(), rows.data(), rowBytes.data(), &total);
        ComPtr<ID3D12Resource> upload = CreateBuffer(device, D3D12_HEAP_TYPE_UPLOAD, total, D3D12_RESOURCE_STATE_GENERIC_READ);
        uint8_t* mapped = NULL;
        D3D12_RANGE none = { 0, 0 };
        upload->Map(0, &none, reinterpret_cast<void**>(&mapped));
        for (size_t mip = 0; mip < chain.size(); ++mip)
        {
            for (UINT y = 0; y < rows[mip]; ++y)
            {
                memcpy(mapped + footprints[mip].Offset + static_cast<size_t>(footprints[mip].Footprint.RowPitch) * y,
                       chain[mip].Rgba.data() + static_cast<size_t>(chain[mip].Width) * 4 * y, chain[mip].Width * 4);
            }
        }
        upload->Unmap(0, NULL);

        ID3D12GraphicsCommandList* list = gpu.Begin();
        for (size_t mip = 0; mip < chain.size(); ++mip)
        {
            D3D12_TEXTURE_COPY_LOCATION dst = {};
            dst.pResource = texture.Get();
            dst.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            dst.SubresourceIndex = static_cast<UINT>(mip);
            D3D12_TEXTURE_COPY_LOCATION src = {};
            src.pResource = upload.Get();
            src.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            src.PlacedFootprint = footprints[mip];
            list->CopyTextureRegion(&dst, 0, 0, 0, &src, NULL);
        }
        D3D12_RESOURCE_BARRIER barrier = Transition(texture.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        list->ResourceBarrier(1, &barrier);
        gpu.End();
        gpu.WaitIdle();
        return texture;
    }
}

int main(int argc, char** argv)
{
    Args args;
    if (!ParseArgs(argc, argv, args))
    {
        printf("usage: CubismD3D12Test.exe --sdk <dir> --models <dir> --out <dir> [--only name] [--perf frames] [--adapter index] [--debug]\n");
        return 2;
    }

    Gpu gpu;
    if (!gpu.Initialize(args.Debug, args.Adapter))
    {
        Log("D3D12 のデバイスが作れない");
        return 1;
    }
    Log("ADAPTER %s", gpu.AdapterName.c_str());
    ID3D12Device* device = gpu.Device.Get();

    // 最後の描画先 + 読み戻し
    D3D12_HEAP_PROPERTIES defaultHeap = {};
    defaultHeap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC targetDesc = {};
    targetDesc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    targetDesc.Width = RenderWidth;
    targetDesc.Height = RenderHeight;
    targetDesc.DepthOrArraySize = 1;
    targetDesc.MipLevels = 1;
    targetDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    targetDesc.SampleDesc.Count = 1;
    targetDesc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    ComPtr<ID3D12Resource> target;
    device->CreateCommittedResource(&defaultHeap, D3D12_HEAP_FLAG_NONE, &targetDesc, D3D12_RESOURCE_STATE_RENDER_TARGET, NULL, IID_PPV_ARGS(&target));

    D3D12_DESCRIPTOR_HEAP_DESC rtvHeapDesc = {};
    rtvHeapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_RTV;
    rtvHeapDesc.NumDescriptors = 1;
    ComPtr<ID3D12DescriptorHeap> rtvHeap;
    device->CreateDescriptorHeap(&rtvHeapDesc, IID_PPV_ARGS(&rtvHeap));
    const D3D12_CPU_DESCRIPTOR_HANDLE rtv = rtvHeap->GetCPUDescriptorHandleForHeapStart();
    device->CreateRenderTargetView(target.Get(), NULL, rtv);

    D3D12_PLACED_SUBRESOURCE_FOOTPRINT targetFootprint = {};
    UINT64 targetBytes = 0;
    device->GetCopyableFootprints(&targetDesc, 0, 1, 0, &targetFootprint, NULL, NULL, &targetBytes);
    ComPtr<ID3D12Resource> readback = CreateBuffer(device, D3D12_HEAP_TYPE_READBACK, targetBytes, D3D12_RESOURCE_STATE_COPY_DEST);

    // テクスチャの SRV (シェーダーから見えないヒープ。描画のたびにレンダラーが写す)
    D3D12_DESCRIPTOR_HEAP_DESC srvHeapDesc = {};
    srvHeapDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
    srvHeapDesc.NumDescriptors = 64;
    ComPtr<ID3D12DescriptorHeap> srvHeap;
    device->CreateDescriptorHeap(&srvHeapDesc, IID_PPV_ARGS(&srvHeap));
    const UINT srvStride = device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);

    if (!StartUpFramework(""))
    {
        Log("フレームワークを始められない");
        return 1;
    }
    CubismRenderer_D3D12::SetConstantSettings(FrameCount, device);
    CubismDeviceInfo_D3D12* deviceInfo = CubismDeviceInfo_D3D12::GetDeviceInfo(device);

    int failures = 0;
    for (const Scenario& scenario : BuildScenarios(args.Sdk, args.Models))
    {
        if (!args.Only.empty() && args.Only != scenario.Name)
        {
            continue;
        }

        TestModel* model = new TestModel();
        if (!model->Load(scenario))
        {
            Log("SKIP %s : 読み込めない", scenario.Name.c_str());
            delete model;
            ++failures;
            continue;
        }
        model->CreateRenderer(RenderWidth, RenderHeight);
        CubismRenderer_D3D12* renderer = model->GetRenderer<CubismRenderer_D3D12>();
        renderer->IsPremultipliedAlpha(scenario.Premultiplied);
        renderer->UseHighPrecisionMask(scenario.HighPrecisionMask);
        renderer->SetModelColor(1.0f, 1.0f, 1.0f, scenario.ModelOpacity);

        std::vector<ComPtr<ID3D12Resource>> textures;
        for (int i = 0; i < model->GetTextureCount(); ++i)
        {
            Image image;
            if (!LoadPng(model->GetTexturePath(i), image))
            {
                Log("テクスチャが読めない : %s", model->GetTexturePath(i).c_str());
                continue;
            }
            textures.push_back(CreateTexture(gpu, BuildMipChain(image, scenario.Premultiplied)));
            D3D12_CPU_DESCRIPTOR_HANDLE srv = srvHeap->GetCPUDescriptorHandleForHeapStart();
            srv.ptr += static_cast<SIZE_T>(srvStride) * i;
            device->CreateShaderResourceView(textures.back().Get(), NULL, srv);
            renderer->BindTexture(i, srv);
        }

        for (int frame = 0; frame < scenario.Frames; ++frame)
        {
            model->Step(1.0f / 60.0f);
        }

        // 測る時は GPU を待たずに続けて描く (毎フレーム待つと GPU のクロックが下がって遅く出る)
        const int perfFrames = (std::min)(args.Perf, static_cast<int>(Gpu::MaxQueries / 2));
        const int drawCount = RepeatDraw + perfFrames;
        double cpuTotalMs = 0.0;
        int measured = 0;
        csmUint32 drawCalls = 0;
        std::chrono::high_resolution_clock::time_point wallBegin;
        for (int draw = 0; draw < drawCount; ++draw)
        {
            const bool measure = perfFrames > 0 && draw >= RepeatDraw;
            const UINT query = static_cast<UINT>(draw - RepeatDraw) * 2;
            if (draw == RepeatDraw)
            {
                wallBegin = std::chrono::high_resolution_clock::now();
            }
            ID3D12GraphicsCommandList* list = gpu.Begin();
            if (measure)
            {
                list->EndQuery(gpu.Queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, query);
            }
            const auto cpuBegin = std::chrono::high_resolution_clock::now();

            deviceInfo->BeginFrame();
            const float clear[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
            list->ClearRenderTargetView(rtv, clear, 0, NULL);

            CubismRenderTargetDesc_D3D12 targetInfo = {};
            targetInfo.Rtv = rtv;
            targetInfo.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
            renderer->StartFrame(list, targetInfo);
            CubismMatrix44 mvp = model->MakeMvp(RenderWidth, RenderHeight);
            renderer->SetMvpMatrix(&mvp);
            renderer->DrawModel();
            renderer->EndFrame();
            drawCalls = renderer->GetLastDrawCallCount();

            deviceInfo->EndFrame();
            const auto cpuEnd = std::chrono::high_resolution_clock::now();

            const bool save = draw == RepeatDraw - 1;
            if (save)
            {
                D3D12_RESOURCE_BARRIER barrier = Transition(target.Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_COPY_SOURCE);
                list->ResourceBarrier(1, &barrier);
                D3D12_TEXTURE_COPY_LOCATION dst = {};
                dst.pResource = readback.Get();
                dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
                dst.PlacedFootprint = targetFootprint;
                D3D12_TEXTURE_COPY_LOCATION src = {};
                src.pResource = target.Get();
                src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
                src.SubresourceIndex = 0;
                list->CopyTextureRegion(&dst, 0, 0, 0, &src, NULL);
                barrier = Transition(target.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_RENDER_TARGET);
                list->ResourceBarrier(1, &barrier);
            }
            if (measure)
            {
                list->EndQuery(gpu.Queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, query + 1);
                list->ResolveQueryData(gpu.Queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, query, 2, gpu.QueryReadback.Get(), sizeof(UINT64) * query);
                cpuTotalMs += std::chrono::duration<double, std::milli>(cpuEnd - cpuBegin).count();
                ++measured;
            }
            gpu.End();

            if (save)
            {
                gpu.WaitIdle();
            }
            if (save)
            {
                uint8_t* mapped = NULL;
                D3D12_RANGE range = { 0, static_cast<SIZE_T>(targetBytes) };
                readback->Map(0, &range, reinterpret_cast<void**>(&mapped));
                const std::string path = args.Out + scenario.Name + ".png";
                if (!SavePng(path, RenderWidth, RenderHeight, mapped + targetFootprint.Offset, targetFootprint.Footprint.RowPitch))
                {
                    Log("PNG が書けない : %s", path.c_str());
                    ++failures;
                }
                D3D12_RANGE written = { 0, 0 };
                readback->Unmap(0, &written);
            }
            failures += gpu.FlushMessages();
        }

        Log("OK %s : drawables=%d offscreens=%d blend=%d masks=%d drawcalls=%u pipelines=%u shaders=%u",
            scenario.Name.c_str(), model->GetModel()->GetDrawableCount(), model->GetModel()->GetOffscreenCount(),
            model->GetModel()->IsBlendModeEnabled() ? 1 : 0, model->GetModel()->IsUsingMasking() ? 1 : 0, drawCalls,
            deviceInfo->GetShader()->GetPipelineCount(), deviceInfo->GetShader()->GetCompiledShaderCount());
        double gpuTotalMs = 0.0;
        double wallMs = 0.0;
        if (measured > 0)
        {
            gpu.WaitIdle();
            wallMs = std::chrono::duration<double, std::milli>(std::chrono::high_resolution_clock::now() - wallBegin).count() / measured;
            UINT64* stamps = NULL;
            D3D12_RANGE range = { 0, sizeof(UINT64) * 2 * static_cast<SIZE_T>(measured) };
            gpu.QueryReadback->Map(0, &range, reinterpret_cast<void**>(&stamps));
            for (int i = 0; i < measured; ++i)
            {
                gpuTotalMs += static_cast<double>(stamps[i * 2 + 1] - stamps[i * 2]) * 1000.0 / static_cast<double>(gpu.TimestampFrequency);
            }
            D3D12_RANGE written = { 0, 0 };
            gpu.QueryReadback->Unmap(0, &written);
        }
        if (measured > 0)
        {
            Log("PERF %s : gpu=%.3f ms wall=%.3f ms/frame cpu=%.3f ms (%d frames) upload=%llu bytes srv=%u barriers=%u copies=%u",
                scenario.Name.c_str(), gpuTotalMs / measured, wallMs, cpuTotalMs / measured, measured,
                static_cast<unsigned long long>(deviceInfo->GetUploadBytesThisFrame()), deviceInfo->GetSrvDescriptorsThisFrame(),
                deviceInfo->GetBarriersThisFrame(), deviceInfo->GetCopiesThisFrame());
        }

        // モデルを捨てる前に GPU を待つ (レンダラーの持ち物は DeviceInfo が後で捨てる)
        gpu.WaitIdle();
        delete model;
        textures.clear();
    }

    gpu.WaitIdle();
    CubismDeviceInfo_D3D12::ReleaseAllDeviceInfo();
    failures += gpu.FlushMessages();
    ShutdownFramework();
    return failures == 0 ? 0 : 1;
}
