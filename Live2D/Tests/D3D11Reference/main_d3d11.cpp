// =============================================================================
// Live2D D3D12 移植の確認用 (L2D1) : D3D11 版 (SDK の CubismRenderer_D3D11 そのまま) で描いて PNG にする
//   使い方 : CubismD3D11Reference.exe --sdk <SDKのフォルダ/> --models <ひよりのフォルダ/> --out <出力/> [--only 名前] [--perf フレーム数] [--adapter 番号]
// =============================================================================
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>
#include <chrono>

#include <d3d11.h>
#include <dxgi1_6.h>
#include <wrl/client.h>

#include "../Common/CubismTestCommon.hpp"

#include "Rendering/D3D11/CubismRenderer_D3D11.hpp"
#include "Rendering/D3D11/CubismDeviceInfo_D3D11.hpp"
#include "Rendering/D3D11/CubismOffscreenManager_D3D11.hpp"
#include "Model/CubismModel.hpp"

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "d3dcompiler.lib")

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
            else return false;
        }
        return !args.Sdk.empty() && !args.Models.empty() && !args.Out.empty();
    }

    // テクスチャ (CPU で作ったミップマップごと)
    ComPtr<ID3D11ShaderResourceView> CreateTexture(ID3D11Device* device, const std::vector<Image>& chain)
    {
        D3D11_TEXTURE2D_DESC desc = {};
        desc.Width = chain[0].Width;
        desc.Height = chain[0].Height;
        desc.MipLevels = static_cast<UINT>(chain.size());
        desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_IMMUTABLE;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        std::vector<D3D11_SUBRESOURCE_DATA> data(chain.size());
        for (size_t i = 0; i < chain.size(); ++i)
        {
            data[i].pSysMem = chain[i].Rgba.data();
            data[i].SysMemPitch = chain[i].Width * 4;
        }
        ComPtr<ID3D11Texture2D> texture;
        if (FAILED(device->CreateTexture2D(&desc, data.data(), &texture)))
        {
            return NULL;
        }
        ComPtr<ID3D11ShaderResourceView> view;
        device->CreateShaderResourceView(texture.Get(), NULL, &view);
        return view;
    }
}

int main(int argc, char** argv)
{
    Args args;
    if (!ParseArgs(argc, argv, args))
    {
        printf("usage: CubismD3D11Reference.exe --sdk <dir> --models <dir> --out <dir> [--only name] [--perf frames] [--adapter index]\n");
        return 2;
    }

    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL_11_0;
    std::string adapterName;
    ComPtr<IDXGIAdapter1> adapter;
    adapter.Attach(PickAdapter(args.Adapter, adapterName));
    if (!adapter || FAILED(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, NULL, 0, &level, 1, D3D11_SDK_VERSION, &device, NULL, &context)))
    {
        Log("D3D11 のデバイスが作れない");
        return 1;
    }
    Log("ADAPTER %s", adapterName.c_str());

    // 最後の描画先 + 読み戻し
    D3D11_TEXTURE2D_DESC targetDesc = {};
    targetDesc.Width = RenderWidth;
    targetDesc.Height = RenderHeight;
    targetDesc.MipLevels = 1;
    targetDesc.ArraySize = 1;
    targetDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    targetDesc.SampleDesc.Count = 1;
    targetDesc.Usage = D3D11_USAGE_DEFAULT;
    targetDesc.BindFlags = D3D11_BIND_RENDER_TARGET;
    ComPtr<ID3D11Texture2D> target;
    device->CreateTexture2D(&targetDesc, NULL, &target);
    ComPtr<ID3D11RenderTargetView> targetView;
    device->CreateRenderTargetView(target.Get(), NULL, &targetView);
    targetDesc.Usage = D3D11_USAGE_STAGING;
    targetDesc.BindFlags = 0;
    targetDesc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> readback;
    device->CreateTexture2D(&targetDesc, NULL, &readback);

    // GPU の時間 (フレームごとのクエリ。測る時は GPU を待たずに続けて描き、最後にまとめて読む)
    const int maxPerf = 2048;
    std::vector<ComPtr<ID3D11Query>> disjoints(maxPerf), stampBegins(maxPerf), stampEnds(maxPerf);
    for (int i = 0; i < maxPerf; ++i)
    {
        D3D11_QUERY_DESC queryDesc = {};
        queryDesc.Query = D3D11_QUERY_TIMESTAMP_DISJOINT;
        device->CreateQuery(&queryDesc, &disjoints[i]);
        queryDesc.Query = D3D11_QUERY_TIMESTAMP;
        device->CreateQuery(&queryDesc, &stampBegins[i]);
        device->CreateQuery(&queryDesc, &stampEnds[i]);
    }

    if (!StartUpFramework(args.Sdk + "Framework/src/Rendering/D3D11/Shaders/"))
    {
        Log("フレームワークを始められない");
        return 1;
    }
    CubismRenderer_D3D11::SetConstantSettings(FrameCount, device.Get());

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
        CubismRenderer_D3D11* renderer = model->GetRenderer<CubismRenderer_D3D11>();
        renderer->IsPremultipliedAlpha(scenario.Premultiplied);
        renderer->UseHighPrecisionMask(scenario.HighPrecisionMask);
        renderer->SetModelColor(1.0f, 1.0f, 1.0f, scenario.ModelOpacity);

        std::vector<ComPtr<ID3D11ShaderResourceView>> textures;
        for (int i = 0; i < model->GetTextureCount(); ++i)
        {
            Image image;
            if (!LoadPng(model->GetTexturePath(i), image))
            {
                Log("テクスチャが読めない : %s", model->GetTexturePath(i).c_str());
                continue;
            }
            textures.push_back(CreateTexture(device.Get(), BuildMipChain(image, scenario.Premultiplied)));
            renderer->BindTexture(i, textures.back().Get());
        }

        for (int frame = 0; frame < scenario.Frames; ++frame)
        {
            model->Step(1.0f / 60.0f);
        }

        CubismDeviceInfo_D3D11* deviceInfo = CubismDeviceInfo_D3D11::GetDeviceInfo(device.Get());
        const int perfFrames = (std::min)(args.Perf, maxPerf);
        const int drawCount = RepeatDraw + perfFrames;
        double cpuTotalMs = 0.0;
        int measured = 0;
        std::chrono::high_resolution_clock::time_point wallBegin;
        for (int draw = 0; draw < drawCount; ++draw)
        {
            const bool measure = perfFrames > 0 && draw >= RepeatDraw;
            const int query = draw - RepeatDraw;
            if (draw == RepeatDraw)
            {
                wallBegin = std::chrono::high_resolution_clock::now();
            }
            if (measure)
            {
                context->Begin(disjoints[query].Get());
                context->End(stampBegins[query].Get());
            }
            const auto cpuBegin = std::chrono::high_resolution_clock::now();

            deviceInfo->GetOffscreenManager()->BeginFrameProcess();
            ID3D11RenderTargetView* rtv = targetView.Get();
            context->OMSetRenderTargets(1, &rtv, NULL);
            const float clear[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
            context->ClearRenderTargetView(rtv, clear);

            renderer->StartFrame(context.Get());
            CubismMatrix44 mvp = model->MakeMvp(RenderWidth, RenderHeight);
            renderer->SetMvpMatrix(&mvp);
            renderer->DrawModel();
            renderer->EndFrame();

            deviceInfo->GetOffscreenManager()->EndFrameProcess();
            deviceInfo->GetOffscreenManager()->ReleaseStaleRenderTextures();

            const auto cpuEnd = std::chrono::high_resolution_clock::now();
            if (measure)
            {
                context->End(stampEnds[query].Get());
                context->End(disjoints[query].Get());
                cpuTotalMs += std::chrono::duration<double, std::milli>(cpuEnd - cpuBegin).count();
                ++measured;
                // D3D11 は自分では 3 フレームより先に進みすぎない。念のため D3D12 版と同じく 2 フレーム前を待つ
                if (query >= static_cast<int>(FrameCount))
                {
                    while (context->GetData(stampEnds[query - FrameCount].Get(), NULL, 0, 0) != S_OK) {}
                }
            }

            if (draw == RepeatDraw - 1)
            {
                context->CopyResource(readback.Get(), target.Get());
                D3D11_MAPPED_SUBRESOURCE mapped = {};
                context->Map(readback.Get(), 0, D3D11_MAP_READ, 0, &mapped);
                const std::string path = args.Out + scenario.Name + ".png";
                if (!SavePng(path, RenderWidth, RenderHeight, static_cast<const uint8_t*>(mapped.pData), mapped.RowPitch))
                {
                    Log("PNG が書けない : %s", path.c_str());
                    ++failures;
                }
                context->Unmap(readback.Get(), 0);
            }
        }

        Log("OK %s : drawables=%d offscreens=%d blend=%d masks=%d",
            scenario.Name.c_str(), model->GetModel()->GetDrawableCount(), model->GetModel()->GetOffscreenCount(),
            model->GetModel()->IsBlendModeEnabled() ? 1 : 0, model->GetModel()->IsUsingMasking() ? 1 : 0);
        if (measured > 0)
        {
            double gpuTotalMs = 0.0;
            int gpuFrames = 0;
            for (int i = 0; i < measured; ++i)
            {
                D3D11_QUERY_DATA_TIMESTAMP_DISJOINT disjointData = {};
                while (context->GetData(disjoints[i].Get(), &disjointData, sizeof(disjointData), 0) != S_OK) {}
                UINT64 t0 = 0, t1 = 0;
                while (context->GetData(stampBegins[i].Get(), &t0, sizeof(t0), 0) != S_OK) {}
                while (context->GetData(stampEnds[i].Get(), &t1, sizeof(t1), 0) != S_OK) {}
                if (!disjointData.Disjoint && disjointData.Frequency > 0)
                {
                    gpuTotalMs += static_cast<double>(t1 - t0) * 1000.0 / static_cast<double>(disjointData.Frequency);
                    ++gpuFrames;
                }
            }
            const double wallMs = std::chrono::duration<double, std::milli>(std::chrono::high_resolution_clock::now() - wallBegin).count() / measured;
            Log("PERF %s : gpu=%.3f ms wall=%.3f ms/frame cpu=%.3f ms (%d frames)", scenario.Name.c_str(),
                gpuFrames > 0 ? gpuTotalMs / gpuFrames : 0.0, wallMs, cpuTotalMs / measured, measured);
        }

        context->Flush();
        delete model;
    }

    CubismDeviceInfo_D3D11::ReleaseAllDeviceInfo();
    ShutdownFramework();
    return failures == 0 ? 0 : 1;
}
