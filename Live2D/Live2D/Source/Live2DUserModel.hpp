// =============================================================================
// Live2D.dll (v7.9 L2D2) : モデル 1 体 (SDK の見本の LAppModel を、エンジン用に短くした物)
//   - 読み込み (model3.json / moc3 / 表情 / 物理 / ポーズ / モーション / テクスチャの画像) は CPU だけ
//   - GPU の物 (レンダラー / テクスチャ) は最初に描く時に作る (デバイスは描く関数が受け取る)
// =============================================================================
#pragma once

#include <cstdint>
#include <map>
#include <string>
#include <vector>

#include <d3d12.h>
#include <wrl/client.h>

#include "CubismFramework.hpp"
#include "Model/CubismUserModel.hpp"
#include "ICubismModelSetting.hpp"
#include "Id/CubismId.hpp"

#include "live2d.h"

namespace Live2DEngine
{
    // 画像 (RGBA8。ミップマップの 1 段)
    struct ImageLevel
    {
        uint32_t Width = 0;
        uint32_t Height = 0;
        std::vector<uint8_t> Rgba;
    };

    class UserModel : public Live2D::Cubism::Framework::CubismUserModel
    {
    public:
        UserModel();
        virtual ~UserModel();

        bool Load(const std::string& model3JsonPath, std::string& error);

        void Update(float deltaSeconds);
        // 今のコマンドリストへ描く (GPU の物が無ければ作る)
        void Draw(ID3D12Device* device, ID3D12GraphicsCommandList* commandList, D3D12_CPU_DESCRIPTOR_HANDLE rtv, DXGI_FORMAT format,
                  uint32_t width, uint32_t height);
        // GPU の物を返す (DeviceInfo が使い終わるまで持つ)
        void ReleaseGpu();

        void SetFeatures(uint32_t features) { _features = features; }
        void SetDrawSettings(const Live2DDrawSettings& settings) { _drawSettings = settings; }
        uint32_t GetLastDrawCalls() const { return _lastDrawCalls; }

        // モーション
        uint32_t GetMotionGroupCount() const;
        const char* GetMotionGroupName(uint32_t index) const;
        uint32_t GetMotionCount(const char* group) const;
        bool StartMotion(const char* group, uint32_t index, int32_t priority, bool loop);
        bool StartRandomMotion(const char* group, int32_t priority);
        bool IsMotionFinished() const;
        void StopAllMotions();

        // 表情
        uint32_t GetExpressionCount() const { return static_cast<uint32_t>(_expressionNames.size()); }
        const char* GetExpressionName(uint32_t index) const;
        bool SetExpression(const char* name);

        // 当たり (v7.10 L2D3) : UV (0,0 = 左上) は最後に描いた時の行列で戻す
        uint32_t GetHitAreaCount() const;
        const char* GetHitAreaName(uint32_t index) const;
        bool HitTest(const char* area, float u, float v);

        // パラメーター
        void SetParameterOverride(uint32_t index, float value, float weight);
        void ClearParameterOverride(int32_t index);
        void SetLipSync(float value) { _lipSync = value; }

    private:
        struct Override { float Value; float Weight; };

        std::string _dir;
        Live2D::Cubism::Framework::ICubismModelSetting* _setting = nullptr;
        std::map<std::string, Live2D::Cubism::Framework::ACubismMotion*> _motions;       // "グループ_番号" → モーション (読み込んだ時に全部)
        std::vector<std::string> _expressionNames;
        std::vector<Live2D::Cubism::Framework::ACubismMotion*> _expressions;
        Live2D::Cubism::Framework::csmVector<Live2D::Cubism::Framework::CubismIdHandle> _eyeBlinkIds;
        Live2D::Cubism::Framework::csmVector<Live2D::Cubism::Framework::CubismIdHandle> _lipSyncIds;
        std::map<uint32_t, Override> _overrides;
        float    _lipSync = 0.0f;
        uint32_t _features = LIVE2D_FEATURE_DEFAULT;
        Live2DDrawSettings _drawSettings;

        // テクスチャ : 読み込んだ時に CPU でミップマップまで作り、最初に描く時に GPU へ写す (写したら CPU の物は捨てる)
        std::vector<std::vector<ImageLevel>> _images;
        std::vector<Microsoft::WRL::ComPtr<ID3D12Resource>> _textures;
        std::vector<D3D12_CPU_DESCRIPTOR_HANDLE> _textureSrvs;
        bool     _gpuReady = false;
        uint32_t _rendererWidth = 0;
        uint32_t _rendererHeight = 0;
        uint32_t _lastDrawCalls = 0;
        // 最後に描いた時の、ビュー (モデル行列の後) → 描画先の -1〜1 : ndc = view × Scale + Offset (HitTest が戻す)
        bool  _drawn = false;
        float _viewToNdcScaleX = 1.0f, _viewToNdcScaleY = 1.0f, _viewToNdcOffsetX = 0.0f, _viewToNdcOffsetY = 0.0f;

        bool createGpu(ID3D12Device* device, ID3D12GraphicsCommandList* commandList, uint32_t width, uint32_t height);
        Live2D::Cubism::Framework::ACubismMotion* findMotion(const char* group, uint32_t index) const;
    };
}
