// =============================================================================
// Live2D.dll (v7.9 L2D2) : モデル 1 体
// =============================================================================
#include "Live2DUserModel.hpp"

#include <algorithm>
#include <cstdlib>
#include <cmath>
#include <cstring>

#include "Live2DFiles.hpp"

#include "CubismModelSettingJson.hpp"
#include "CubismDefaultParameterId.hpp"
#include "Id/CubismIdManager.hpp"
#include "Effect/CubismBreath.hpp"
#include "Effect/CubismEyeBlink.hpp"
#include "Effect/CubismPose.hpp"
#include "Physics/CubismPhysics.hpp"
#include "Motion/CubismMotion.hpp"
#include "Motion/CubismMotionManager.hpp"
#include "Motion/CubismExpressionMotionManager.hpp"
#include "Math/CubismModelMatrix.hpp"
#include "Math/CubismMatrix44.hpp"
#include "Model/CubismModel.hpp"
#include "Rendering/D3D12/CubismRenderer_D3D12.hpp"
#include "Rendering/D3D12/CubismDeviceInfo_D3D12.hpp"

using namespace Live2D::Cubism::Framework;
using namespace Live2D::Cubism::Framework::Rendering;
using Microsoft::WRL::ComPtr;

namespace Live2DEngine
{
    namespace
    {
        // モーションの優先度 (SDK の見本と同じ)
        const int32_t PriorityForce = 3;

        std::string motionKey(const char* group, uint32_t index)
        {
            return std::string(group) + "_" + std::to_string(index);
        }

        // ミップマップを 1x1 まで 2x2 の平均で作る (画像は乗算済みアルファにしてから。にじみの色が黒くならない)
        std::vector<ImageLevel> buildMipChain(ImageLevel base)
        {
            for (size_t i = 0; i + 3 < base.Rgba.size(); i += 4)
            {
                // SDK の見本 (LAppTextureManager_Common::Premultiply) と同じ式
                const unsigned a = base.Rgba[i + 3];
                base.Rgba[i + 0] = static_cast<uint8_t>(base.Rgba[i + 0] * (a + 1) >> 8);
                base.Rgba[i + 1] = static_cast<uint8_t>(base.Rgba[i + 1] * (a + 1) >> 8);
                base.Rgba[i + 2] = static_cast<uint8_t>(base.Rgba[i + 2] * (a + 1) >> 8);
            }
            std::vector<ImageLevel> chain;
            chain.push_back(std::move(base));
            while (chain.back().Width > 1 || chain.back().Height > 1)
            {
                const ImageLevel& src = chain.back();
                ImageLevel dst;
                dst.Width = src.Width > 1 ? src.Width / 2 : 1;
                dst.Height = src.Height > 1 ? src.Height / 2 : 1;
                dst.Rgba.resize(static_cast<size_t>(dst.Width) * dst.Height * 4);
                for (uint32_t y = 0; y < dst.Height; ++y)
                {
                    const uint32_t y0 = (std::min)(src.Height - 1, y * 2);
                    const uint32_t y1 = (std::min)(src.Height - 1, y * 2 + 1);
                    for (uint32_t x = 0; x < dst.Width; ++x)
                    {
                        const uint32_t x0 = (std::min)(src.Width - 1, x * 2);
                        const uint32_t x1 = (std::min)(src.Width - 1, x * 2 + 1);
                        const uint8_t* p00 = &src.Rgba[(static_cast<size_t>(y0) * src.Width + x0) * 4];
                        const uint8_t* p01 = &src.Rgba[(static_cast<size_t>(y0) * src.Width + x1) * 4];
                        const uint8_t* p10 = &src.Rgba[(static_cast<size_t>(y1) * src.Width + x0) * 4];
                        const uint8_t* p11 = &src.Rgba[(static_cast<size_t>(y1) * src.Width + x1) * 4];
                        uint8_t* d = &dst.Rgba[(static_cast<size_t>(y) * dst.Width + x) * 4];
                        for (int c = 0; c < 4; ++c)
                        {
                            d[c] = static_cast<uint8_t>((p00[c] + p01[c] + p10[c] + p11[c] + 2) / 4);
                        }
                    }
                }
                chain.push_back(std::move(dst));
            }
            return chain;
        }

        D3D12_RESOURCE_BARRIER transition(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
        {
            D3D12_RESOURCE_BARRIER barrier = {};
            barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
            barrier.Transition.pResource = resource;
            barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
            barrier.Transition.StateBefore = before;
            barrier.Transition.StateAfter = after;
            return barrier;
        }
    }

    UserModel::UserModel()
    {
    }

    UserModel::~UserModel()
    {
        ReleaseGpu();
        // 流しているモーション / 表情を止めてから捨てる (キューは自分で捨てない物 (autoDelete = false) として持っている)
        if (_motionManager) _motionManager->StopAllMotions();
        if (_expressionManager) _expressionManager->StopAllMotions();
        for (auto& motion : _motions)
        {
            ACubismMotion::Delete(motion.second);
        }
        _motions.clear();
        for (ACubismMotion* expression : _expressions)
        {
            ACubismMotion::Delete(expression);
        }
        _expressions.clear();
        delete _setting;
        _setting = nullptr;
    }

    bool UserModel::Load(const std::string& model3JsonPath, std::string& error)
    {
        std::string path = model3JsonPath;
        std::replace(path.begin(), path.end(), '\\', '/');
        const size_t slash = path.find_last_of('/');
        _dir = slash == std::string::npos ? std::string() : path.substr(0, slash + 1);

        std::vector<uint8_t> data;
        if (!ReadAllBytes(path, data))
        {
            error = "model3.json not found : " + model3JsonPath;
            return false;
        }
        _setting = new CubismModelSettingJson(data.data(), static_cast<csmSizeInt>(data.size()));

        // モデル (moc3)
        if (std::strcmp(_setting->GetModelFileName(), "") == 0 || !ReadAllBytes(_dir + _setting->GetModelFileName(), data))
        {
            error = std::string("moc3 not found : ") + _dir + _setting->GetModelFileName();
            return false;
        }
        LoadModel(data.data(), static_cast<csmSizeInt>(data.size()), true);
        if (_model == nullptr)
        {
            error = "moc3 could not be loaded (unsupported version or broken file) : " + _dir + _setting->GetModelFileName();
            return false;
        }

        // 表情
        for (csmInt32 i = 0; i < _setting->GetExpressionCount(); ++i)
        {
            if (!ReadAllBytes(_dir + _setting->GetExpressionFileName(i), data)) continue;
            ACubismMotion* expression = LoadExpression(data.data(), static_cast<csmSizeInt>(data.size()), _setting->GetExpressionName(i));
            if (!expression) continue;
            _expressionNames.push_back(_setting->GetExpressionName(i));
            _expressions.push_back(expression);
        }

        // 物理 / ポーズ
        if (std::strcmp(_setting->GetPhysicsFileName(), "") != 0 && ReadAllBytes(_dir + _setting->GetPhysicsFileName(), data))
        {
            LoadPhysics(data.data(), static_cast<csmSizeInt>(data.size()));
        }
        if (std::strcmp(_setting->GetPoseFileName(), "") != 0 && ReadAllBytes(_dir + _setting->GetPoseFileName(), data))
        {
            LoadPose(data.data(), static_cast<csmSizeInt>(data.size()));
        }

        // まばたき / 呼吸 (SDK の見本と同じ値)
        if (_setting->GetEyeBlinkParameterCount() > 0)
        {
            _eyeBlink = CubismEyeBlink::Create(_setting);
        }
        {
            CubismIdManager* ids = CubismFramework::GetIdManager();
            _breath = CubismBreath::Create();
            csmVector<CubismBreath::BreathParameterData> breath;
            breath.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamAngleX), 0.0f, 15.0f, 6.5345f, 0.5f));
            breath.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamAngleY), 0.0f, 8.0f, 3.5345f, 0.5f));
            breath.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamAngleZ), 0.0f, 10.0f, 5.5345f, 0.5f));
            breath.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamBodyAngleX), 0.0f, 4.0f, 15.5345f, 0.5f));
            breath.PushBack(CubismBreath::BreathParameterData(ids->GetId(DefaultParameterId::ParamBreath), 0.5f, 0.5f, 3.2345f, 0.5f));
            _breath->SetParameters(breath);
        }
        for (csmInt32 i = 0; i < _setting->GetEyeBlinkParameterCount(); ++i) _eyeBlinkIds.PushBack(_setting->GetEyeBlinkParameterId(i));
        for (csmInt32 i = 0; i < _setting->GetLipSyncParameterCount(); ++i) _lipSyncIds.PushBack(_setting->GetLipSyncParameterId(i));

        // 配置
        csmMap<csmString, csmFloat32> layout;
        _setting->GetLayoutMap(layout);
        _modelMatrix->SetupFromLayout(layout);
        _model->SaveParameters();

        // モーション (全部先に読む。始める時にファイルを読まない)
        for (csmInt32 g = 0; g < _setting->GetMotionGroupCount(); ++g)
        {
            const csmChar* group = _setting->GetMotionGroupName(g);
            for (csmInt32 i = 0; i < _setting->GetMotionCount(group); ++i)
            {
                if (!ReadAllBytes(_dir + _setting->GetMotionFileName(group, i), data)) continue;
                ACubismMotion* motion = LoadMotion(data.data(), static_cast<csmSizeInt>(data.size()), nullptr, nullptr, nullptr, _setting, group, i);
                if (!motion) continue;
                static_cast<CubismMotion*>(motion)->SetEffectIds(_eyeBlinkIds, _lipSyncIds);
                _motions[motionKey(group, static_cast<uint32_t>(i))] = motion;
            }
        }
        _motionManager->StopAllMotions();

        // テクスチャの画像 (GPU へは最初に描く時に写す)
        for (csmInt32 i = 0; i < _setting->GetTextureCount(); ++i)
        {
            ImageLevel image;
            const std::string texturePath = _dir + _setting->GetTextureFileName(i);
            if (!LoadPngRgba(texturePath, image.Width, image.Height, image.Rgba))
            {
                error = "texture could not be loaded : " + texturePath;
                return false;
            }
            _images.push_back(buildMipChain(std::move(image)));
        }
        _model->Update();
        return true;
    }

    void UserModel::Update(float deltaSeconds)
    {
        if (_model == nullptr) return;
        deltaSeconds = (std::max)(0.0f, deltaSeconds);

        // SDK の見本 (LAppModel::Update + 更新の順番 CubismUpdateOrder) と同じ順に動かす
        _model->LoadParameters();
        bool motionUpdated = false;
        if (!_motionManager->IsFinished()) motionUpdated = _motionManager->UpdateMotion(_model, deltaSeconds);
        _model->SaveParameters();

        if ((_features & LIVE2D_FEATURE_EYE_BLINK) && _eyeBlink && !motionUpdated) _eyeBlink->UpdateParameters(_model, deltaSeconds);
        _expressionManager->UpdateMotion(_model, deltaSeconds);
        if ((_features & LIVE2D_FEATURE_BREATH) && _breath) _breath->UpdateParameters(_model, deltaSeconds);
        // ユーザーの値 (見本の視線 (Look) と同じ所。物理はこの値で揺れる)
        for (const auto& item : _overrides)
        {
            if (item.first < static_cast<uint32_t>(_model->GetParameterCount()))
            {
                _model->SetParameterValue(static_cast<csmInt32>(item.first), item.second.Value, item.second.Weight);
            }
        }
        if ((_features & LIVE2D_FEATURE_PHYSICS) && _physics) _physics->Evaluate(_model, deltaSeconds);
        if ((_features & LIVE2D_FEATURE_LIP_SYNC) && _lipSync != 0.0f)
        {
            for (csmUint32 i = 0; i < _lipSyncIds.GetSize(); ++i) _model->AddParameterValue(_lipSyncIds[i], _lipSync, 0.8f);
        }
        if ((_features & LIVE2D_FEATURE_POSE) && _pose) _pose->UpdateParameters(_model, deltaSeconds);
        _model->Update();
    }

    bool UserModel::createGpu(ID3D12Device* device, ID3D12GraphicsCommandList* commandList, uint32_t width, uint32_t height)
    {
        CubismDeviceInfo_D3D12* info = CubismDeviceInfo_D3D12::GetDeviceInfo(device);
        if (!info) return false;

        // テクスチャ (初めての時だけ) : UPLOAD のバッファからミップマップの段ごとに写す。UPLOAD は GPU が使い終わってから捨てる
        if (_textures.empty() && !_images.empty())
        {
            for (const std::vector<ImageLevel>& chain : _images)
            {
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
                if (FAILED(device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc, D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&texture))))
                {
                    return false;
                }
                texture->SetName(L"Live2D Texture");

                std::vector<D3D12_PLACED_SUBRESOURCE_FOOTPRINT> footprints(chain.size());
                std::vector<UINT> rows(chain.size());
                std::vector<UINT64> rowBytes(chain.size());
                UINT64 total = 0;
                device->GetCopyableFootprints(&desc, 0, static_cast<UINT>(chain.size()), 0, footprints.data(), rows.data(), rowBytes.data(), &total);
                D3D12_HEAP_PROPERTIES uploadHeap = {};
                uploadHeap.Type = D3D12_HEAP_TYPE_UPLOAD;
                D3D12_RESOURCE_DESC bufferDesc = {};
                bufferDesc.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
                bufferDesc.Width = total;
                bufferDesc.Height = 1;
                bufferDesc.DepthOrArraySize = 1;
                bufferDesc.MipLevels = 1;
                bufferDesc.SampleDesc.Count = 1;
                bufferDesc.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
                ComPtr<ID3D12Resource> upload;
                if (FAILED(device->CreateCommittedResource(&uploadHeap, D3D12_HEAP_FLAG_NONE, &bufferDesc, D3D12_RESOURCE_STATE_GENERIC_READ, nullptr, IID_PPV_ARGS(&upload))))
                {
                    return false;
                }
                uint8_t* mapped = nullptr;
                const D3D12_RANGE none = { 0, 0 };
                if (FAILED(upload->Map(0, &none, reinterpret_cast<void**>(&mapped)))) return false;
                for (size_t mip = 0; mip < chain.size(); ++mip)
                {
                    for (UINT y = 0; y < rows[mip]; ++y)
                    {
                        std::memcpy(mapped + footprints[mip].Offset + static_cast<size_t>(footprints[mip].Footprint.RowPitch) * y,
                                    chain[mip].Rgba.data() + static_cast<size_t>(chain[mip].Width) * 4 * y, static_cast<size_t>(chain[mip].Width) * 4);
                    }
                }
                upload->Unmap(0, nullptr);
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
                    commandList->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
                }
                const D3D12_RESOURCE_BARRIER barrier = transition(texture.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
                commandList->ResourceBarrier(1, &barrier);
                info->DeferRelease(upload.Get());

                const D3D12_CPU_DESCRIPTOR_HANDLE srv = info->AllocateCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
                device->CreateShaderResourceView(texture.Get(), nullptr, srv);
                _textures.push_back(texture);
                _textureSrvs.push_back(srv);
            }
            _images.clear();
            _images.shrink_to_fit();
        }

        // レンダラー (描画先の大きさが変わったら作り直す。オフスクリーンの大きさが決まるため)
        CreateRenderer(width, height);
        CubismRenderer_D3D12* renderer = GetRenderer<CubismRenderer_D3D12>();
        if (!renderer) return false;
        for (size_t i = 0; i < _textureSrvs.size(); ++i)
        {
            renderer->BindTexture(static_cast<csmUint32>(i), _textureSrvs[i]);
        }
        _rendererWidth = width;
        _rendererHeight = height;
        _gpuReady = true;
        return true;
    }

    void UserModel::Draw(ID3D12Device* device, ID3D12GraphicsCommandList* commandList, D3D12_CPU_DESCRIPTOR_HANDLE rtv, DXGI_FORMAT format,
                         uint32_t width, uint32_t height)
    {
        _lastDrawCalls = 0;
        if (_model == nullptr) return;
        if (!_gpuReady || width != _rendererWidth || height != _rendererHeight)
        {
            if (!createGpu(device, commandList, width, height)) return;
        }
        CubismRenderer_D3D12* renderer = GetRenderer<CubismRenderer_D3D12>();
        renderer->IsPremultipliedAlpha(true);   // テクスチャは乗算済み (buildMipChain)
        renderer->UseHighPrecisionMask((_drawSettings.Flags & LIVE2D_DRAW_HIGH_PRECISION_MASK) != 0);
        renderer->SetModelColor(_drawSettings.Color[0], _drawSettings.Color[1], _drawSettings.Color[2], _drawSettings.Color[3]);

        // 行列 : SDK の見本 (LAppLive2DManager::OnUpdate) と同じ形 → 大きさ / ずらす量 (描画先の -1〜1)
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
        // HitTest 用 : ビュー → 描画先 (投影は拡大だけ。その後に Scale / Offset を掛ける)
        _viewToNdcScaleX = projection.GetScaleX() * _drawSettings.Scale;
        _viewToNdcScaleY = projection.GetScaleY() * _drawSettings.Scale;
        _viewToNdcOffsetX = _drawSettings.OffsetX;
        _viewToNdcOffsetY = _drawSettings.OffsetY;
        _drawn = true;
        projection.MultiplyByMatrix(_modelMatrix);
        float m[16];
        std::memcpy(m, projection.GetArray(), sizeof(m));
        const float scale = _drawSettings.Scale;
        for (int column = 0; column < 4; ++column)
        {
            // 行列の要素 (行 r, 列 c) = m[c * 4 + r]。x' = scale × x + OffsetX × w
            m[column * 4 + 0] = scale * m[column * 4 + 0] + _drawSettings.OffsetX * m[column * 4 + 3];
            m[column * 4 + 1] = scale * m[column * 4 + 1] + _drawSettings.OffsetY * m[column * 4 + 3];
        }
        CubismMatrix44 mvp;
        mvp.SetMatrix(m);

        CubismRenderTargetDesc_D3D12 target = {};
        target.Rtv = rtv;
        target.Format = format;
        renderer->StartFrame(commandList, target);
        renderer->SetMvpMatrix(&mvp);
        renderer->DrawModel();
        renderer->EndFrame();
        _lastDrawCalls = renderer->GetLastDrawCallCount();
    }

    void UserModel::ReleaseGpu()
    {
        // レンダラーの持ち物 / テクスチャは DeviceInfo が GPU の使い終わった後に捨てる
        DeleteRenderer();
        if (!_textures.empty())
        {
            CubismDeviceInfo_D3D12* info = nullptr;
            ComPtr<ID3D12Device> device;
            if (SUCCEEDED(_textures[0]->GetDevice(IID_PPV_ARGS(&device)))) info = CubismDeviceInfo_D3D12::GetDeviceInfo(device.Get());
            for (size_t i = 0; i < _textures.size(); ++i)
            {
                if (!info) break;
                info->DeferRelease(_textures[i].Get());
                info->FreeCpuDescriptor(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, _textureSrvs[i]);
            }
        }
        _textures.clear();
        _textureSrvs.clear();
        _gpuReady = false;
        _rendererWidth = 0;
        _rendererHeight = 0;
    }

    // ---------- モーション ----------

    uint32_t UserModel::GetMotionGroupCount() const
    {
        return _setting ? static_cast<uint32_t>(_setting->GetMotionGroupCount()) : 0;
    }

    const char* UserModel::GetMotionGroupName(uint32_t index) const
    {
        if (!_setting || index >= GetMotionGroupCount()) return nullptr;
        return _setting->GetMotionGroupName(static_cast<csmInt32>(index));
    }

    uint32_t UserModel::GetMotionCount(const char* group) const
    {
        if (!_setting || !group) return 0;
        return static_cast<uint32_t>((std::max)(0, _setting->GetMotionCount(group)));
    }

    ACubismMotion* UserModel::findMotion(const char* group, uint32_t index) const
    {
        if (!group) return nullptr;
        const auto found = _motions.find(motionKey(group, index));
        return found == _motions.end() ? nullptr : found->second;
    }

    bool UserModel::StartMotion(const char* group, uint32_t index, int32_t priority, bool loop)
    {
        ACubismMotion* motion = findMotion(group, index);
        if (!motion) return false;
        if (priority >= PriorityForce) _motionManager->SetReservePriority(priority);
        else if (!_motionManager->ReserveMotion(priority)) return false;   // もっと強いモーションを流している
        motion->SetLoop(loop);
        _motionManager->StartMotionPriority(motion, false, priority);
        return true;
    }

    bool UserModel::StartRandomMotion(const char* group, int32_t priority)
    {
        const uint32_t count = GetMotionCount(group);
        if (count == 0) return false;
        return StartMotion(group, static_cast<uint32_t>(std::rand()) % count, priority, false);
    }

    bool UserModel::IsMotionFinished() const
    {
        return _motionManager->IsFinished();
    }

    void UserModel::StopAllMotions()
    {
        _motionManager->StopAllMotions();
    }

    // ---------- 表情 ----------

    uint32_t UserModel::GetHitAreaCount() const
    {
        return _setting ? static_cast<uint32_t>(_setting->GetHitAreasCount()) : 0;
    }

    const char* UserModel::GetHitAreaName(uint32_t index) const
    {
        return _setting && index < GetHitAreaCount() ? _setting->GetHitAreaName(static_cast<csmInt32>(index)) : nullptr;
    }

    bool UserModel::HitTest(const char* area, float u, float v)
    {
        if (!_setting || !_model || !_drawn) return false;
        const float scaleX = _viewToNdcScaleX, scaleY = _viewToNdcScaleY;
        if (std::fabs(scaleX) < 1e-8f || std::fabs(scaleY) < 1e-8f) return false;
        // UV → 描画先の -1〜1 (上が +) → ビュー
        const float ndcX = u * 2.0f - 1.0f;
        const float ndcY = 1.0f - v * 2.0f;
        const float viewX = (ndcX - _viewToNdcOffsetX) / scaleX;
        const float viewY = (ndcY - _viewToNdcOffsetY) / scaleY;
        for (csmInt32 i = 0; i < _setting->GetHitAreasCount(); ++i)
        {
            if (std::strcmp(_setting->GetHitAreaName(i), area) == 0)
            {
                return IsHit(_setting->GetHitAreaId(i), viewX, viewY);
            }
        }
        return false;
    }

    const char* UserModel::GetExpressionName(uint32_t index) const
    {
        return index < _expressionNames.size() ? _expressionNames[index].c_str() : nullptr;
    }

    bool UserModel::SetExpression(const char* name)
    {
        if (!name || name[0] == '\0')
        {
            _expressionManager->StopAllMotions();
            return true;
        }
        for (size_t i = 0; i < _expressionNames.size(); ++i)
        {
            if (_expressionNames[i] != name) continue;
            _expressionManager->StartMotion(_expressions[i], false);
            return true;
        }
        return false;
    }

    // ---------- パラメーター ----------

    void UserModel::SetParameterOverride(uint32_t index, float value, float weight)
    {
        _overrides[index] = { value, (std::min)(1.0f, (std::max)(0.0f, weight)) };
    }

    void UserModel::ClearParameterOverride(int32_t index)
    {
        if (index < 0) _overrides.clear();
        else _overrides.erase(static_cast<uint32_t>(index));
    }
}
