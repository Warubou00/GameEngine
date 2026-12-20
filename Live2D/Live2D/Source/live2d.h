// =============================================================================
// Live2D.dll (v7.9 L2D2) : Live2D Cubism のモデルをエンジンから使うための C の関数
//   - フレームワークは Live2D/CubismFramework (D3D12 版のレンダラー) を静的にリンクする
//   - RHI を知らない。描くのは RHI の外の描画 (RenderCommandType::DrawExternal) から呼ばれる関数 (Live2D_GetDrawCallback)
//     C# が Renderer_RegisterExternalDraw に渡し、命令の Arg1 にモデルの番号を入れる
//   - 呼ぶのは全部同じスレッド (エンジンのメインのスレッド。描画もこのスレッドで記録される)
//   - 描いた絵は乗算済みアルファ (色 × α)。表示する側は ONE / INV_SRC_ALPHA で重ねる
//   - 文字列は UTF-8
// =============================================================================
#pragma once

#include <cstdint>

#ifdef LIVE2D_EXPORTS
#define LIVE2D_API extern "C" __declspec(dllexport)
#else
#define LIVE2D_API extern "C" __declspec(dllimport)
#endif

// 動かす物 (Live2D_SetFeatures のビット)
enum Live2DFeature : uint32_t
{
    LIVE2D_FEATURE_EYE_BLINK = 1u << 0,   // まばたき (model3.json の EyeBlink のパラメーター。モーションが目を動かしている間は止まる)
    LIVE2D_FEATURE_BREATH    = 1u << 1,   // 呼吸 (顔 / 体の角度を少し揺らす。SDK の見本と同じ値)
    LIVE2D_FEATURE_PHYSICS   = 1u << 2,   // 物理 (physics3.json)
    LIVE2D_FEATURE_POSE      = 1u << 3,   // ポーズ (pose3.json。腕の切り替えなど)
    LIVE2D_FEATURE_LIP_SYNC  = 1u << 4,   // 口パク (Live2D_SetLipSync の値を LipSync のパラメーターへ)
    LIVE2D_FEATURE_DEFAULT   = LIVE2D_FEATURE_EYE_BLINK | LIVE2D_FEATURE_BREATH | LIVE2D_FEATURE_PHYSICS | LIVE2D_FEATURE_POSE | LIVE2D_FEATURE_LIP_SYNC,
};

// 描き方 (Live2D_SetDrawSettings)
enum Live2DDrawFlag : uint32_t
{
    LIVE2D_DRAW_HIGH_PRECISION_MASK = 1u << 0,   // マスクを描画ごとに作る (重いがきれい)
};

struct Live2DDrawSettings
{
    float    Scale    = 1.0f;   // 1 = キャンバスの高さを描画先の高さに合わせる (SDK の見本と同じ)
    float    OffsetX  = 0.0f;   // ずらす量 (描画先の幅 / 高さの -1〜1。上が +)
    float    OffsetY  = 0.0f;
    float    Color[4] = { 1.0f, 1.0f, 1.0f, 1.0f };   // モデルに掛ける色 (A = 不透明度)
    uint32_t Flags    = 0;      // Live2DDrawFlag
    uint32_t Reserved = 0;
};

struct Live2DParameterInfo
{
    float Value   = 0.0f;   // 最後の Live2D_Update の後の値
    float Minimum = 0.0f;
    float Maximum = 0.0f;
    float Default = 0.0f;
};

// 確認 / 計測用 (最後に描いたフレーム)
struct Live2DStats
{
    uint32_t Models          = 0;   // 読み込んでいるモデル
    uint32_t DrawnModels     = 0;   // 描いたモデル
    uint32_t DrawCalls       = 0;   // 描画の命令 (マスク / オフスクリーンも含む)
    uint32_t Barriers        = 0;
    uint32_t Copies          = 0;
    uint32_t SrvDescriptors  = 0;
    uint64_t UploadBytes     = 0;   // 頂点などを写したバイト (テクスチャは含まない)
    float    DrawCpuMs       = 0.0f;   // 描く関数の CPU の時間 (全部のモデル)
    float    UpdateCpuMs     = 0.0f;   // Live2D_Update の CPU の時間 (全部のモデル)
};

// RHI の ExternalDrawContext と同じ並び (RHI のヘッダーは読まない)
struct Live2DDrawContext
{
    void*    Device;        // ID3D12Device*
    void*    CommandList;   // ID3D12GraphicsCommandList*
    uint64_t Rtv;           // D3D12_CPU_DESCRIPTOR_HANDLE.ptr
    uint32_t Format;        // DXGI_FORMAT
    uint32_t Width;
    uint32_t Height;
    uint32_t FrameCount;
    uint64_t FrameSerial;
    uint32_t Arg;           // モデルの番号
    uint32_t Reserved;
};
using Live2DDrawCallback = void (*)(const Live2DDrawContext* context, void* user);

// ---------- 開始 / 終了 ----------
// v8.0 L2D4 : 関数の組の版 (足したら上げる)。2 = HitArea (v7.10) まで。無い (v7.9 の) DLL は古い物として使わない
#define LIVE2D_API_VERSION 2
LIVE2D_API int32_t  Live2D_GetApiVersion();
LIVE2D_API int32_t  Live2D_Startup();    // 何回呼んでもよい。1 = 使える
LIVE2D_API void     Live2D_Shutdown();   // 全部のモデルと GPU の物を捨てる (GPU の仕事が全部終わってから呼ぶ)
LIVE2D_API Live2DDrawCallback Live2D_GetDrawCallback();
LIVE2D_API uint32_t Live2D_GetLastError(char* out, uint32_t capacity);   // 最後の失敗の文。戻り値 = 長さ

// ---------- モデル ----------
LIVE2D_API uint32_t Live2D_LoadModel(const char* model3JsonPath);   // 戻り値 = 番号 (失敗時 0。Live2D_GetLastError)
LIVE2D_API void     Live2D_ReleaseModel(uint32_t model);            // GPU の物は使い終わってから捨てる
LIVE2D_API void     Live2D_Update(uint32_t model, float deltaSeconds);
LIVE2D_API void     Live2D_SetFeatures(uint32_t model, uint32_t features);
LIVE2D_API void     Live2D_SetDrawSettings(uint32_t model, const Live2DDrawSettings* settings);
LIVE2D_API int32_t  Live2D_GetCanvasSize(uint32_t model, float* outWidth, float* outHeight);   // キャンバスのピクセル

// ---------- モーション (priority : 1 待機 / 2 普通 / 3 強制) ----------
LIVE2D_API uint32_t Live2D_GetMotionGroupCount(uint32_t model);
LIVE2D_API uint32_t Live2D_GetMotionGroupName(uint32_t model, uint32_t index, char* out, uint32_t capacity);
LIVE2D_API uint32_t Live2D_GetMotionCount(uint32_t model, const char* group);
LIVE2D_API int32_t  Live2D_StartMotion(uint32_t model, const char* group, uint32_t index, int32_t priority, int32_t loop);   // 1 = 始めた
LIVE2D_API int32_t  Live2D_StartRandomMotion(uint32_t model, const char* group, int32_t priority);
LIVE2D_API int32_t  Live2D_IsMotionFinished(uint32_t model);
LIVE2D_API void     Live2D_StopAllMotions(uint32_t model);

// ---------- 表情 ----------
LIVE2D_API uint32_t Live2D_GetExpressionCount(uint32_t model);
LIVE2D_API uint32_t Live2D_GetExpressionName(uint32_t model, uint32_t index, char* out, uint32_t capacity);
LIVE2D_API int32_t  Live2D_SetExpression(uint32_t model, const char* name);   // null / 空 = 表情を外す。1 = 付けた

// ---------- パラメーター ----------
LIVE2D_API uint32_t Live2D_GetParameterCount(uint32_t model);
LIVE2D_API uint32_t Live2D_GetParameterName(uint32_t model, uint32_t index, char* out, uint32_t capacity);
LIVE2D_API int32_t  Live2D_FindParameter(uint32_t model, const char* name);   // 番号 (無ければ -1)
LIVE2D_API int32_t  Live2D_GetParameterInfo(uint32_t model, uint32_t index, Live2DParameterInfo* out);
// 値を上書きする (毎回の Live2D_Update で、モーション / 表情 / まばたき / 呼吸の後、物理の前に weight で混ぜる)。消すまで続く
LIVE2D_API void     Live2D_SetParameterOverride(uint32_t model, uint32_t index, float value, float weight);
LIVE2D_API void     Live2D_ClearParameterOverride(uint32_t model, int32_t index);   // -1 = 全部
LIVE2D_API void     Live2D_SetLipSync(uint32_t model, float value);   // 0〜1 (口の開き)

// ---------- 当たり (v7.10 L2D3) ----------
// HitAreas (model3.json) の名前。当たりは、その形の頂点の囲み (SDK の IsHit と同じ)
LIVE2D_API uint32_t Live2D_GetHitAreaCount(uint32_t model);
LIVE2D_API uint32_t Live2D_GetHitAreaName(uint32_t model, uint32_t index, char* out, uint32_t capacity);
// 描いたテクスチャの UV (0,0 = 左上 / 1,1 = 右下) が area に当たるか。1 = 当たった。まだ描いていなければ 0
LIVE2D_API int32_t  Live2D_HitTest(uint32_t model, const char* area, float u, float v);

// ---------- パーツ ----------
LIVE2D_API uint32_t Live2D_GetPartCount(uint32_t model);
LIVE2D_API uint32_t Live2D_GetPartName(uint32_t model, uint32_t index, char* out, uint32_t capacity);
LIVE2D_API float    Live2D_GetPartOpacity(uint32_t model, uint32_t index);

// ---------- 確認 ----------
LIVE2D_API void     Live2D_GetStats(Live2DStats* out);
