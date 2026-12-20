// =============================================================================
// Live2D D3D12 移植の確認用 (L2D1) : D3D11 版 / D3D12 版のテストで共通の部分
//   - 描画の API に関係しない物だけ (フレームワークの初期化 / モデルの読み込みと更新 / 画像の読み書き / 場面の一覧)
//   - 同じソースを D3D11 版 (SDK の CubismRenderer_D3D11) と D3D12 版 (Live2D/CubismFramework) の両方でコンパイルする
//   - 毎回同じ絵になるように、乱数を使う物 (まばたき / ランダムなモーション) は使わない。時間は 1/60 秒ずつ進める
// =============================================================================
#pragma once

#include <cstdint>
#include <string>
#include <vector>

#include "CubismFramework.hpp"
#include "Model/CubismUserModel.hpp"
#include "Math/CubismMatrix44.hpp"
#include "ICubismModelSetting.hpp"

struct IDXGIAdapter1;

namespace CubismTest
{
    // 描き比べる場面 1 個
    struct Scenario
    {
        std::string Name;             // 出力の名前 (<Name>.png)
        std::string ModelDir;         // model3.json のあるフォルダ (最後に / を付ける)
        std::string ModelFile;        // model3.json の名前
        bool        Premultiplied;    // テクスチャを乗算済みアルファにする (IsPremultipliedAlpha)
        bool        HighPrecisionMask;// マスクを描画ごとに作る (UseHighPrecisionMask)
        int         Frames;           // 描く前に進めるフレームの数 (1/60 秒ずつ)
        int         MotionIndex;      // 最初のモーショングループの何番目を流すか (-1 = 流さない)
        int         ExpressionIndex;  // 表情 (-1 = 付けない)
        float       ModelOpacity;     // モデルの色の不透明度 (1 = そのまま)
    };

    // 画像 (RGBA8)
    struct Image
    {
        uint32_t Width = 0;
        uint32_t Height = 0;
        std::vector<uint8_t> Rgba;
    };

    // 描画先の大きさ
    const uint32_t RenderWidth = 1024;
    const uint32_t RenderHeight = 1024;
    // 同時に GPU で動くフレームの数 (D3D12 版は 3 回描いてリングを回す)
    const uint32_t FrameCount = 2;
    // 同じ場面を何回続けて描くか (最後の絵を保存する。D3D12 版のフレームの使い回しも確かめる)
    const int RepeatDraw = 3;

    // フレームワークの開始 / 終了 (shaderDir : D3D11 版が読む FrameworkShaders の場所。D3D12 版は使わない)
    bool StartUpFramework(const std::string& shaderDir);
    void ShutdownFramework();

    // 場面の一覧 (SDK の見本のモデル + ユーザーが置いたひより)
    std::vector<Scenario> BuildScenarios(const std::string& sdkDir, const std::string& userModelDir);

    // ファイルを読む
    bool ReadFile(const std::string& path, std::vector<uint8_t>& out);

    // PNG を読む (WIC。RGBA8、乗算済みでない)
    bool LoadPng(const std::string& path, Image& out);
    // PNG を書く (RGBA8)
    bool SavePng(const std::string& path, uint32_t width, uint32_t height, const uint8_t* rgba, uint32_t rowPitch);

    // ミップマップを CPU で作る (2x2 の平均。premultiply なら SDK の見本と同じ式で先に乗算する)
    std::vector<Image> BuildMipChain(const Image& base, bool premultiply);

    // 確かめる用のモデル (SDK の LAppModel を短くした物)
    class TestModel : public Live2D::Cubism::Framework::CubismUserModel
    {
    public:
        TestModel();
        virtual ~TestModel();

        bool Load(const Scenario& scenario);

        // 1 フレーム進める (モーション / 表情 / 物理 / ポーズ / 呼吸)
        void Step(float deltaTime);

        // 描画の行列 (SDK の見本の LAppLive2DManager::OnUpdate と同じ)
        Live2D::Cubism::Framework::CubismMatrix44 MakeMvp(uint32_t width, uint32_t height);

        int GetTextureCount() const;
        std::string GetTexturePath(int index) const;

    private:
        Live2D::Cubism::Framework::ICubismModelSetting* _setting;
        std::string _dir;
        std::vector<Live2D::Cubism::Framework::ACubismMotion*> _expressionList;
    };

    // 使う GPU (ノート PC では内蔵 GPU が既定になることがあるので、高性能な方を選ぶ。adapterIndex を渡すとその番号)
    //   戻り値は IDXGIAdapter1* (呼び出し側で Release)。名前は outName に入る
    ::IDXGIAdapter1* PickAdapter(int adapterIndex, std::string& outName);

    // 結果の 1 行 (標準出力に出す)
    void Log(const char* format, ...);
}
