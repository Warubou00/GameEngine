// =============================================================================
// Live2D D3D12 移植の確認用 (L2D1) : D3D11 版 / D3D12 版のテストで共通の部分
// =============================================================================
#include "CubismTestCommon.hpp"

#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <malloc.h>

#include <windows.h>
#include <wincodec.h>
#include <dxgi1_6.h>
#include <wrl/client.h>

#include "CubismModelSettingJson.hpp"
#include "CubismDefaultParameterId.hpp"
#include "Id/CubismIdManager.hpp"
#include "Effect/CubismBreath.hpp"
#include "Motion/CubismMotion.hpp"
#include "Motion/CubismMotionManager.hpp"
#include "Motion/CubismExpressionMotionManager.hpp"
#include "Motion/CubismBreathUpdater.hpp"
#include "Motion/CubismPhysicsUpdater.hpp"
#include "Motion/CubismPoseUpdater.hpp"
#include "Motion/CubismExpressionUpdater.hpp"
#include "Math/CubismModelMatrix.hpp"
#include "Model/CubismModel.hpp"

#pragma comment(lib, "windowscodecs.lib")
#pragma comment(lib, "dxgi.lib")

using namespace Live2D::Cubism::Framework;
using Microsoft::WRL::ComPtr;

namespace CubismTest
{
    namespace
    {
        // フレームワークのメモリ (SDK の見本の LAppAllocator と同じ)
        class Allocator : public ICubismAllocator
        {
        public:
            void* Allocate(const csmSizeType size) override { return malloc(size); }
            void Deallocate(void* memory) override { free(memory); }
            void* AllocateAligned(const csmSizeType size, const csmUint32 alignment) override { return _aligned_malloc(size, alignment); }
            void DeallocateAligned(void* alignedMemory) override { _aligned_free(alignedMemory); }
        };

        Allocator s_allocator;
        CubismFramework::Option s_option;
        std::string s_shaderDir;

        void CoreLog(const char* message)
        {
            fprintf(stderr, "%s\n", message);
        }

        // D3D11 版は "FrameworkShaders/xxx.fx" を読むので、SDK の Shaders に読み替える
        csmByte* LoadFile(const std::string filePath, csmSizeInt* outSize)
        {
            std::string path = filePath;
            const std::string prefix = "FrameworkShaders/";
            if (path.compare(0, prefix.size(), prefix) == 0)
            {
                path = s_shaderDir + path.substr(prefix.size());
            }
            std::vector<uint8_t> data;
            if (!ReadFile(path, data))
            {
                *outSize = 0;
                return NULL;
            }
            csmByte* buffer = static_cast<csmByte*>(malloc(data.size()));
            memcpy(buffer, data.data(), data.size());
            *outSize = static_cast<csmSizeInt>(data.size());
            return buffer;
        }

        void ReleaseBytes(csmByte* data)
        {
            free(data);
        }

        std::wstring ToWide(const std::string& text)
        {
            const int length = MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, NULL, 0);
            std::wstring result(length > 0 ? length - 1 : 0, L'\0');
            if (length > 0)
            {
                MultiByteToWideChar(CP_UTF8, 0, text.c_str(), -1, &result[0], length);
            }
            return result;
        }

        ComPtr<IWICImagingFactory> GetWicFactory()
        {
            static ComPtr<IWICImagingFactory> factory;
            if (!factory)
            {
                CoInitializeEx(NULL, COINIT_MULTITHREADED);
                CoCreateInstance(CLSID_WICImagingFactory, NULL, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory));
            }
            return factory;
        }
    }

    IDXGIAdapter1* PickAdapter(int adapterIndex, std::string& outName)
    {
        ComPtr<IDXGIFactory6> factory;
        if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))))
        {
            return NULL;
        }
        ComPtr<IDXGIAdapter1> adapter;
        if (adapterIndex >= 0)
        {
            factory->EnumAdapters1(static_cast<UINT>(adapterIndex), &adapter);
        }
        else
        {
            factory->EnumAdapterByGpuPreference(0, DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE, IID_PPV_ARGS(&adapter));
        }
        if (!adapter)
        {
            return NULL;
        }
        DXGI_ADAPTER_DESC1 desc = {};
        adapter->GetDesc1(&desc);
        char name[256] = {};
        WideCharToMultiByte(CP_UTF8, 0, desc.Description, -1, name, sizeof(name) - 1, NULL, NULL);
        outName = name;
        return adapter.Detach();
    }

    void Log(const char* format, ...)
    {
        va_list args;
        va_start(args, format);
        vprintf(format, args);
        va_end(args);
        printf("\n");
        fflush(stdout);
    }

    bool StartUpFramework(const std::string& shaderDir)
    {
        s_shaderDir = shaderDir;
        s_option.LogFunction = CoreLog;
        s_option.LoggingLevel = CubismFramework::Option::LogLevel_Warning;
        s_option.LoadFileFunction = LoadFile;
        s_option.ReleaseBytesFunction = ReleaseBytes;
        if (!CubismFramework::StartUp(&s_allocator, &s_option))
        {
            return false;
        }
        CubismFramework::Initialize();
        return true;
    }

    void ShutdownFramework()
    {
        CubismFramework::Dispose();
        CubismFramework::CleanUp();
    }

    std::vector<Scenario> BuildScenarios(const std::string& sdkDir, const std::string& userModelDir)
    {
        const std::string res = sdkDir + "Samples/Resources/";
        std::vector<Scenario> list;
        //          名前                    フォルダ                                       model3.json                       PMA    高精度  フレーム モーション 表情  不透明度
        list.push_back({ "hiyori_free",     userModelDir + "hiyori_free/runtime/",         "hiyori_free_t08.model3.json",    false, false, 45, 0, -1, 1.0f });
        list.push_back({ "hiyori_free_pma", userModelDir + "hiyori_free/runtime/",         "hiyori_free_t08.model3.json",    true,  false, 45, 0, -1, 1.0f });
        list.push_back({ "hiyori_free_hp",  userModelDir + "hiyori_free/runtime/",         "hiyori_free_t08.model3.json",    false, true,  45, 0, -1, 1.0f });
        list.push_back({ "hiyori_free_op",  userModelDir + "hiyori_free/runtime/",         "hiyori_free_t08.model3.json",    false, false, 45, 0, -1, 0.5f });
        list.push_back({ "hiyori_pro",      userModelDir + "hiyori_pro/runtime/",          "hiyori_pro_t11.model3.json",     false, false, 60, 0, -1, 1.0f });
        list.push_back({ "Haru",            res + "Haru/",                                 "Haru.model3.json",               false, false, 60, 0, 0,  1.0f });
        list.push_back({ "Hiyori",          res + "Hiyori/",                               "Hiyori.model3.json",             false, false, 60, 0, -1, 1.0f });
        list.push_back({ "Mao",             res + "Mao/",                                  "Mao.model3.json",                false, false, 60, 0, 0,  1.0f });
        list.push_back({ "Mark",            res + "Mark/",                                 "Mark.model3.json",               false, false, 60, 0, -1, 1.0f });
        list.push_back({ "Natori",          res + "Natori/",                               "Natori.model3.json",             false, false, 60, 0, 0,  1.0f });
        list.push_back({ "Ren",             res + "Ren/",                                  "Ren.model3.json",                false, false, 60, 0, 0,  1.0f });
        list.push_back({ "Ren_pma",         res + "Ren/",                                  "Ren.model3.json",                true,  false, 60, 0, 0,  1.0f });
        list.push_back({ "Ren_hp",          res + "Ren/",                                  "Ren.model3.json",                false, true,  60, 0, 0,  1.0f });
        list.push_back({ "Ren_op",          res + "Ren/",                                  "Ren.model3.json",                false, false, 60, 0, 0,  0.5f });
        list.push_back({ "Rice",            res + "Rice/",                                 "Rice.model3.json",               false, false, 60, 0, -1, 1.0f });
        list.push_back({ "Wanko",           res + "Wanko/",                                "Wanko.model3.json",              false, false, 60, 0, -1, 1.0f });
        return list;
    }

    bool ReadFile(const std::string& path, std::vector<uint8_t>& out)
    {
        FILE* file = NULL;
        if (_wfopen_s(&file, ToWide(path).c_str(), L"rb") != 0 || file == NULL)
        {
            return false;
        }
        fseek(file, 0, SEEK_END);
        const long size = ftell(file);
        fseek(file, 0, SEEK_SET);
        out.resize(size > 0 ? size : 0);
        const size_t read = size > 0 ? fread(out.data(), 1, size, file) : 0;
        fclose(file);
        return read == out.size();
    }

    bool LoadPng(const std::string& path, Image& out)
    {
        ComPtr<IWICImagingFactory> factory = GetWicFactory();
        if (!factory)
        {
            return false;
        }
        ComPtr<IWICBitmapDecoder> decoder;
        if (FAILED(factory->CreateDecoderFromFilename(ToWide(path).c_str(), NULL, GENERIC_READ, WICDecodeMetadataCacheOnDemand, &decoder)))
        {
            return false;
        }
        ComPtr<IWICBitmapFrameDecode> frame;
        if (FAILED(decoder->GetFrame(0, &frame)))
        {
            return false;
        }
        ComPtr<IWICFormatConverter> converter;
        factory->CreateFormatConverter(&converter);
        if (FAILED(converter->Initialize(frame.Get(), GUID_WICPixelFormat32bppRGBA, WICBitmapDitherTypeNone, NULL, 0.0, WICBitmapPaletteTypeCustom)))
        {
            return false;
        }
        UINT width = 0, height = 0;
        converter->GetSize(&width, &height);
        out.Width = width;
        out.Height = height;
        out.Rgba.resize(static_cast<size_t>(width) * height * 4);
        return SUCCEEDED(converter->CopyPixels(NULL, width * 4, static_cast<UINT>(out.Rgba.size()), out.Rgba.data()));
    }

    bool SavePng(const std::string& path, uint32_t width, uint32_t height, const uint8_t* rgba, uint32_t rowPitch)
    {
        ComPtr<IWICImagingFactory> factory = GetWicFactory();
        if (!factory)
        {
            return false;
        }
        ComPtr<IWICStream> stream;
        factory->CreateStream(&stream);
        if (FAILED(stream->InitializeFromFilename(ToWide(path).c_str(), GENERIC_WRITE)))
        {
            return false;
        }
        ComPtr<IWICBitmapEncoder> encoder;
        factory->CreateEncoder(GUID_ContainerFormatPng, NULL, &encoder);
        encoder->Initialize(stream.Get(), WICBitmapEncoderNoCache);
        ComPtr<IWICBitmapFrameEncode> frame;
        encoder->CreateNewFrame(&frame, NULL);
        frame->Initialize(NULL);
        frame->SetSize(width, height);
        // PNG の書き出しは BGRA しか受けない (RGBA を頼むと BGRA に変えられる) ので、並べ替えてから渡す
        WICPixelFormatGUID format = GUID_WICPixelFormat32bppBGRA;
        frame->SetPixelFormat(&format);
        if (format != GUID_WICPixelFormat32bppBGRA)
        {
            return false;
        }
        std::vector<uint8_t> bgra(static_cast<size_t>(width) * height * 4);
        for (uint32_t y = 0; y < height; ++y)
        {
            const uint8_t* src = rgba + static_cast<size_t>(rowPitch) * y;
            uint8_t* dst = bgra.data() + static_cast<size_t>(width) * 4 * y;
            for (uint32_t x = 0; x < width; ++x)
            {
                dst[x * 4 + 0] = src[x * 4 + 2];
                dst[x * 4 + 1] = src[x * 4 + 1];
                dst[x * 4 + 2] = src[x * 4 + 0];
                dst[x * 4 + 3] = src[x * 4 + 3];
            }
        }
        if (FAILED(frame->WritePixels(height, width * 4, static_cast<UINT>(bgra.size()), bgra.data())))
        {
            return false;
        }
        frame->Commit();
        encoder->Commit();
        return true;
    }

    std::vector<Image> BuildMipChain(const Image& base, bool premultiply)
    {
        std::vector<Image> chain;
        Image level0 = base;
        if (premultiply)
        {
            // SDK の見本 (LAppTextureManager_Common::Premultiply) と同じ式
            for (size_t i = 0; i + 3 < level0.Rgba.size(); i += 4)
            {
                const unsigned a = level0.Rgba[i + 3];
                level0.Rgba[i + 0] = static_cast<uint8_t>(level0.Rgba[i + 0] * (a + 1) >> 8);
                level0.Rgba[i + 1] = static_cast<uint8_t>(level0.Rgba[i + 1] * (a + 1) >> 8);
                level0.Rgba[i + 2] = static_cast<uint8_t>(level0.Rgba[i + 2] * (a + 1) >> 8);
            }
        }
        chain.push_back(level0);

        // 1x1 まで 2x2 の平均で縮める (両方の版で同じ物を使うので、GPU の自動のミップマップには頼らない)
        while (chain.back().Width > 1 || chain.back().Height > 1)
        {
            const Image& src = chain.back();
            Image dst;
            dst.Width = (src.Width > 1) ? src.Width / 2 : 1;
            dst.Height = (src.Height > 1) ? src.Height / 2 : 1;
            dst.Rgba.resize(static_cast<size_t>(dst.Width) * dst.Height * 4);
            for (uint32_t y = 0; y < dst.Height; ++y)
            {
                for (uint32_t x = 0; x < dst.Width; ++x)
                {
                    for (uint32_t c = 0; c < 4; ++c)
                    {
                        unsigned sum = 0;
                        for (uint32_t dy = 0; dy < 2; ++dy)
                        {
                            for (uint32_t dx = 0; dx < 2; ++dx)
                            {
                                const uint32_t sx = (std::min)(src.Width - 1, x * 2 + dx);
                                const uint32_t sy = (std::min)(src.Height - 1, y * 2 + dy);
                                sum += src.Rgba[(static_cast<size_t>(sy) * src.Width + sx) * 4 + c];
                            }
                        }
                        dst.Rgba[(static_cast<size_t>(y) * dst.Width + x) * 4 + c] = static_cast<uint8_t>((sum + 2) / 4);
                    }
                }
            }
            chain.push_back(std::move(dst));
        }
        return chain;
    }

    TestModel::TestModel()
        : _setting(NULL)
    {
    }

    TestModel::~TestModel()
    {
        for (ACubismMotion* expression : _expressionList)
        {
            ACubismMotion::Delete(expression);
        }
        _expressionList.clear();
        delete _setting;
    }

    bool TestModel::Load(const Scenario& scenario)
    {
        _dir = scenario.ModelDir;
        std::vector<uint8_t> data;
        if (!ReadFile(_dir + scenario.ModelFile, data))
        {
            Log("model3.json が読めない : %s%s", _dir.c_str(), scenario.ModelFile.c_str());
            return false;
        }
        _setting = new CubismModelSettingJson(data.data(), static_cast<csmSizeInt>(data.size()));

        // モデル
        if (!ReadFile(_dir + _setting->GetModelFileName(), data))
        {
            Log("moc3 が読めない : %s", _setting->GetModelFileName());
            return false;
        }
        LoadModel(data.data(), static_cast<csmSizeInt>(data.size()));
        if (_model == NULL)
        {
            return false;
        }

        // 表情
        if (_setting->GetExpressionCount() > 0)
        {
            for (csmInt32 i = 0; i < _setting->GetExpressionCount(); ++i)
            {
                if (ReadFile(_dir + _setting->GetExpressionFileName(i), data))
                {
                    _expressionList.push_back(LoadExpression(data.data(), static_cast<csmSizeInt>(data.size()), _setting->GetExpressionName(i)));
                }
            }
            _updateScheduler.AddUpdatableList(CSM_NEW CubismExpressionUpdater(*_expressionManager));
        }

        // 物理
        if (strcmp(_setting->GetPhysicsFileName(), "") != 0 && ReadFile(_dir + _setting->GetPhysicsFileName(), data))
        {
            LoadPhysics(data.data(), static_cast<csmSizeInt>(data.size()));
            if (_physics != NULL)
            {
                _updateScheduler.AddUpdatableList(CSM_NEW CubismPhysicsUpdater(*_physics));
            }
        }

        // ポーズ
        if (strcmp(_setting->GetPoseFileName(), "") != 0 && ReadFile(_dir + _setting->GetPoseFileName(), data))
        {
            LoadPose(data.data(), static_cast<csmSizeInt>(data.size()));
            if (_pose != NULL)
            {
                _updateScheduler.AddUpdatableList(CSM_NEW CubismPoseUpdater(*_pose));
            }
        }

        // 呼吸 (時間だけで決まる。見本と同じ値)
        {
            CubismIdManager* ids = CubismFramework::GetIdManager();
            _breath = CubismBreath::Create();
            csmVector<CubismBreath::BreathParameterData> breathParameters;
            breathParameters.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamAngleX), 0.0f, 15.0f, 6.5345f, 0.5f));
            breathParameters.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamAngleY), 0.0f, 8.0f, 3.5345f, 0.5f));
            breathParameters.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamAngleZ), 0.0f, 10.0f, 5.5345f, 0.5f));
            breathParameters.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamBodyAngleX), 0.0f, 4.0f, 15.5345f, 0.5f));
            breathParameters.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamBreath), 0.5f, 0.5f, 3.2345f, 0.5f));
            _breath->SetParameters(breathParameters);
            _updateScheduler.AddUpdatableList(CSM_NEW CubismBreathUpdater(*_breath));
        }

        _updateScheduler.SortUpdatableList();

        // 配置
        csmMap<csmString, csmFloat32> layout;
        _setting->GetLayoutMap(layout);
        _modelMatrix->SetupFromLayout(layout);
        _model->SaveParameters();

        // モーション (最初のグループの指定の番号)
        if (scenario.MotionIndex >= 0 && _setting->GetMotionGroupCount() > 0)
        {
            const csmChar* group = _setting->GetMotionGroupName(0);
            if (scenario.MotionIndex < _setting->GetMotionCount(group) &&
                ReadFile(_dir + _setting->GetMotionFileName(group, scenario.MotionIndex), data))
            {
                ACubismMotion* motion = LoadMotion(data.data(), static_cast<csmSizeInt>(data.size()), NULL, NULL, NULL, _setting, group, scenario.MotionIndex);
                if (motion != NULL)
                {
                    _motionManager->StartMotionPriority(motion, true, 3);
                }
            }
        }

        // 表情
        if (scenario.ExpressionIndex >= 0 && scenario.ExpressionIndex < static_cast<int>(_expressionList.size()))
        {
            _expressionManager->StartMotion(_expressionList[scenario.ExpressionIndex], false);
        }
        return true;
    }

    void TestModel::Step(float deltaTime)
    {
        _model->LoadParameters();
        _motionManager->UpdateMotion(_model, deltaTime);
        _model->SaveParameters();
        _updateScheduler.OnLateUpdate(_model, deltaTime);
        _model->Update();
    }

    CubismMatrix44 TestModel::MakeMvp(uint32_t width, uint32_t height)
    {
        // SDK の見本 (LAppLive2DManager::OnUpdate + LAppModel::Draw) と同じ
        CubismMatrix44 projection;
        if (_model->GetCanvasWidth() > 1.0f && width < height)
        {
            _modelMatrix->SetWidth(2.0f);
            projection.Scale(1.0f, static_cast<float>(width) / static_cast<float>(height));
        }
        else
        {
            projection.Scale(static_cast<float>(height) / static_cast<float>(width), 1.0f);
        }
        projection.MultiplyByMatrix(_modelMatrix);
        return projection;
    }

    int TestModel::GetTextureCount() const
    {
        return _setting->GetTextureCount();
    }

    std::string TestModel::GetTexturePath(int index) const
    {
        return _dir + _setting->GetTextureFileName(index);
    }
}
