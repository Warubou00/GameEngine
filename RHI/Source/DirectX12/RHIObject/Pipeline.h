
/***********************************************************************************
* @file    Pipeline.h
* @brief   RHI Piepeline
* @details 
*
* @author  Keigo Onari
* @date    2026/09/16
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
*
* @note    
************************************************************************************/

#pragma once
#ifndef RHI_PIPELINE_H_
#define RHI_PIPELINE_H_

/******************************************************************
* Include Headers
******************************************************************/
#include <vector>
#include <string>
#include <memory>
#include <unordered_map>
#include <mutex>
#include <future>
#include <d3d12.h>
#include <wrl/client.h>

#include "../../RHIObject/IPipeline.h"
#include "../../Public/rhiTypes.h"   // CustomShaderSettings (SH2)

/******************************************************************
* Macro Definitions
******************************************************************/


/******************************************************************
* Enumeration Definitions
******************************************************************/


/******************************************************************
* Structure Declarations
******************************************************************/

// d3d12.h では struct として宣言されているので合わせる (class だと C4099 警告になる)
struct ID3D12PipelineState;
struct ID3D12RootSignature;
struct ID3D12CommandSignature;

namespace RHI
{
    namespace DirectX12
    {
        class PipelineState;
        class RootSignature;
        class CommandSignature;
        class PipelineCache;
    }

    namespace Shader
    {
        class ShaderCompiler;
    }

    namespace ObjectInterface
    {
        class IDevice;
        class Device;

        class Pipeline : public IPipeline
        {

            /******************************************************************
            * Internal Enumeration Declarations
            ******************************************************************/


            /******************************************************************
            * Internal Structure Declarations
            ******************************************************************/
            struct CustomPipeline
            {
                const char* PipelineName;
                std::unique_ptr<RHI::DirectX12::PipelineState> Pipeline;
            };

        public:          /*---定数---*/

            // ----------------------------------------------------------
            // ルートシグネチャのパラメータ番号 (シェーダーのレジスタと対応)
            // 以前は 0〜4 の数字が CommandContext に直書きされていた (2-8)
            // どれも 1 フレームに 1 回だけ設定する。描画ごとに変わるもの (頂点の開始位置 / オブジェクト) は
            // 入力 DRAWID で DrawData を引いて読む
            // (以前は描画ごとにルート定数 b0 とルート CBV b2 を切り替えていて、ExecuteIndirect の GPU 時間が増えていた)
            // ----------------------------------------------------------
            enum RootParameterIndex : unsigned int
            {
                ROOT_PARAM_VERTEX_BUFFER_TABLE = 0,  // t0        : メガ頂点バッファ (ディスクリプタテーブル)
                ROOT_PARAM_GLOBAL_CBV          = 1,  // b0        : View / Projection 行列 (Root CBV)
                ROOT_PARAM_DRAW_DATA_SRV       = 2,  // t1        : 描画ごとのデータ (Root SRV)
                ROOT_PARAM_OBJECT_DATA_SRV     = 3,  // t2        : オブジェクトごとのデータ (Root SRV)
                ROOT_PARAM_TEXTURE_TABLE       = 4,  // t0,space1 : テクスチャ配列 (ディスクリプタテーブル)
                ROOT_PARAM_MATERIAL_SRV        = 5,  // t3        : マテリアル (Root SRV)
                ROOT_PARAM_LIGHT_SRV           = 6,  // t4        : ライト (Root SRV)
                ROOT_PARAM_PASS_CONSTANTS      = 7,  // b1        : パスごとの値 (ルート定数 16 個 : 読むテクスチャの番号 8 + 値 8)
                ROOT_PARAM_CUSTOM_DATA_SRV     = 8,  // t5        : 自分のシェーダーのパラメーター (Root SRV。StructuredBuffer<float4>。SH2)
                ROOT_PARAM_CLUSTER_SRV         = 9,  // t6        : v2.2 クラスター (段ごとのライトの番号。Root SRV。StructuredBuffer<uint>)
                ROOT_PARAM_COUNT
            };
            static constexpr uint32_t PASS_CONSTANT_COUNT = 16;
            // テクスチャ配列を MSAA のテクスチャとして読む範囲 (t0, space2)。シェーダーの g_TexturesMS[] と同じ数
            static constexpr uint32_t MSAA_TEXTURE_COUNT  = 4096;
            // シャドーマップを描く時の傾斜バイアス (面が傾くほど深度を奥へずらす)
            static constexpr float    SHADOW_SLOPE_BIAS   = 2.0f;

            // HDR の色 (Forward / ディファードのライティングの描き先)。C# の RenderTextureFormat.RGBA16F と同じ
            static constexpr DXGI_FORMAT HDR_FORMAT = DXGI_FORMAT_R16G16B16A16_FLOAT;

            // ----------------------------------------------------------
            // 描き方のまとまり (PSO)。不透明 (片面 → 両面) → 半透明 の順に描く
            //   0 / 1 は RHI::BlendMode と同じ番号。両面の不透明は裏面カリングをしない PSO で描く
            //   (以前は不透明 / 半透明の 2 つで、全部両面で描いていた)
            //   引数の並びも 不透明 → 両面の不透明 → 半透明 (GPU カリングは「半透明の先頭より後ろ = 半透明」で見分ける)
            // ----------------------------------------------------------
            enum PipelineGroup : unsigned int
            {
                PIPELINE_OPAQUE              = 0,
                PIPELINE_ALPHA_BLEND         = 1,
                PIPELINE_OPAQUE_DOUBLE_SIDED = 2,
                PIPELINE_GROUP_COUNT
            };

            // ----------------------------------------------------------
            // GPU カリング (コンピュート) のルートシグネチャのパラメータ番号 (gpuCulling.shader と対応)
            // ----------------------------------------------------------
            enum CullRootParameterIndex : unsigned int
            {
                CULL_PARAM_CONSTANTS   = 0,  // b0 : 視錐台 / 数 (ルート定数)
                CULL_PARAM_OBJECTS     = 1,  // t0 : オブジェクトのデータ (Root SRV)
                CULL_PARAM_IN_DRAWS    = 2,  // t1 : CPU が並べた DrawData (Root SRV)
                CULL_PARAM_CULL_DATA   = 3,  // t2 : 境界球と描画の番号 (Root SRV)
                CULL_PARAM_IN_ARGS     = 4,  // t3 : CPU が並べた引数 (Root SRV)
                CULL_PARAM_OUT_DRAWS   = 5,  // u0 : 映ったものの DrawData (Root UAV)
                CULL_PARAM_OUT_ARGS    = 6,  // u1 : 映ったものの引数 + カウンター (Root UAV)
                CULL_PARAM_OUT_COMPACT = 7,  // u2 : 映った描画だけを詰めた引数 (Root UAV)
                CULL_PARAM_HIZ         = 8,  // t4 : Hi-Z (オクルージョンカリング。Root SRV)
                CULL_PARAM_VISIBILITY  = 9,  // u3 : オブジェクトごとの「前のフレームで見えていたか」(Root UAV)
                CULL_PARAM_FRAME       = 10, // b1 : フレームの定数 (View / Projection。Root CBV)
                CULL_PARAM_COUNT
            };
            // float4 ×6 + uint ×9
            // ルートシグネチャの上限は 64 DWORD : 33 + ルート CBV / SRV / UAV 10 個 × 2 = 53
            // (以前は Hi-Z のカメラの行列もルート定数で渡していて 63 だった。今はフレームの定数を Root CBV で読む)
            static constexpr uint32_t CULL_CONSTANT_COUNT = 6 * 4 + 17;   // v7.8 ST5 : + 17 (カメラの位置 / 背向きで省くか)   // ST3 (v7.7) : + 13 (影で外す小さな物の大きさ)   // v1.5 : + 12 (カメラのレイヤー / 影の視点か を足した。以前は + 10)
            static constexpr uint32_t CULL_THREAD_GROUP   = 64;          // numthreads(64, 1, 1)

            // ----------------------------------------------------------
            // Hi-Z (オクルージョンカリング用の深度の縮小ピラミッド) を作るコンピュートのルートパラメータ (hiZ.shader と対応)
            // ----------------------------------------------------------
            enum HiZRootParameterIndex : unsigned int
            {
                HIZ_PARAM_CONSTANTS = 0,  // b0 : 読む段 / 書く段の大きさと位置 (ルート定数)
                HIZ_PARAM_DEPTH     = 1,  // t0 : 深度バッファ (Texture2D。ディスクリプタテーブル)
                                          //      以前は深度バッファの写し (バッファ。Root SRV) だった
                HIZ_PARAM_HIZ       = 2,  // u0 : Hi-Z (Root UAV)
                HIZ_PARAM_COUNT
            };
            static constexpr uint32_t HIZ_LEVELS_PER_PASS = 5;           // 1 回の Dispatch で作る段の数 (16→8→4→2→1)
            static constexpr uint32_t HIZ_CONSTANT_COUNT  = 8 + 4 * HIZ_LEVELS_PER_PASS;   // uint ×8 + uint4 ×5
            static constexpr uint32_t HIZ_THREAD_GROUP    = 16;          // numthreads(16, 16, 1)

            // ----------------------------------------------------------
            // GPU パーティクル (コンピュート) のルートシグネチャのパラメータ番号 (particleSim.shader と対応)
            //   b0 / b1 は描画用と同じ並び (b0 = フレームの定数、b1 = ルート定数 16 個) にして、シェーダーを読みやすくする
            // ----------------------------------------------------------
            enum ParticleRootParameterIndex : unsigned int
            {
                PARTICLE_PARAM_FRAME     = 0,  // b0 : フレームの定数 (View / Projection。Root CBV)
                PARTICLE_PARAM_CONSTANTS = 1,  // b1 : 経過時間 / 数 / ソートの段 (ルート定数)
                PARTICLE_PARAM_EMITTERS  = 2,  // t0 : エミッター (Root SRV)
                PARTICLE_PARAM_PARTICLES_IN  = 3,  // u0 : 入力のパーティクル本体 (Root UAV)
                PARTICLE_PARAM_PARTICLES_OUT = 4,  // u1 : 出力のパーティクル本体 (生き残りを詰めて書く)
                PARTICLE_PARAM_SORTED    = 5,  // u2 : 並べた (キー, 位置) の列
                PARTICLE_PARAM_KEYS      = 6,  // u3 : 生き残った物の (キー, 位置) の列
                // (以前は u0 パーティクル / u1 空きリスト / u2・u3 入力・出力の (キー, 番号) の列)
                PARTICLE_PARAM_COUNTERS  = 7,  // u4 : 数
                PARTICLE_PARAM_ARGS      = 8,  // u5 : DispatchIndirect / 描画の引数
                PARTICLE_PARAM_DEPTH     = 9,  // t1 : シーンの深度 (衝突。ディスクリプタテーブル)
                PARTICLE_PARAM_SORT_BINS = 10, // u6 : ソートの区間ごとの数 / 書く位置 (計数ソート)
                PARTICLE_PARAM_DRAW_DATA = 11, // u7 : 描画用 32byte (更新が書き、頂点シェーダーが読む)
                PARTICLE_PARAM_COUNT
            };
            static constexpr uint32_t PARTICLE_CONSTANT_COUNT = 16;
            static constexpr uint32_t PARTICLE_THREAD_GROUP   = 256;   // CSParticleSimulate / CSParticleInit
            static constexpr uint32_t PARTICLE_EMIT_GROUP     = 64;    // CSParticleEmit
            static constexpr uint32_t PARTICLE_SORT_GROUP     = 2048;  // バイトニックソートで 1 グループの中 (共有メモリ) で並べる数 (1024 スレッド × 2。以前は 1024)
            static constexpr uint32_t PARTICLE_SORT_STEP_LEVELS = 4;   // CSParticleSortStep で 1 回にまとめる段の数 (1 スレッド 16 個)
            static constexpr uint32_t PARTICLE_SORT_BUCKETS   = 32768; // 計数ソートの奥行きの区間の数 (particleSim.shader の SORT_BUCKETS)
            // 並べる長さ (2 の累乗) がこれを超えたら計数ソート、以下ならバイトニックソート
            // (RTX 2070 : 2 万個 0.049 vs 0.093 ms / 6 万個 0.088 vs 0.103 ms / 10 万個 0.180 vs 0.111 ms (バイトニック vs 計数))
            static constexpr uint32_t PARTICLE_COUNTING_SORT_MIN = 65536;

            // GPU パーティクルのコンピュートシェーダー (作れなかった環境では nullptr = パーティクルを使わない)
            enum ParticleKernel : unsigned int
            {
                PARTICLE_KERNEL_INIT = 0,    // CSParticleInit     : 数を 0 に (作り直した時だけ)
                PARTICLE_KERNEL_BEGIN,       // CSParticleBegin    : 出す数を決める
                PARTICLE_KERNEL_EMIT,        // CSParticleEmit     : 出す
                PARTICLE_KERNEL_SIMULATE,    // CSParticleSimulate : 動かす / 生死を分ける
                PARTICLE_KERNEL_FINISH,      // CSParticleFinish   : 描画の引数
                PARTICLE_KERNEL_SORT_LOCAL,  // CSParticleSortLocal  : 1024 個ずつ共有メモリで並べる (最初の段)
                PARTICLE_KERNEL_SORT_STEP,   // CSParticleSortStep   : 離れた 2 個を比べて入れ替える (段の大きい比較)
                PARTICLE_KERNEL_SORT_MERGE,  // CSParticleSortMerge  : 段の残り (距離 512 以下) を共有メモリで
                PARTICLE_KERNEL_BIN_CLEAR,   // CSParticleBinClear   : 計数ソート : 区間の数を 0 に
                PARTICLE_KERNEL_BIN_COUNT,   // CSParticleBinCount   : 計数ソート : 区間ごとに数える
                PARTICLE_KERNEL_BIN_SCAN,    // CSParticleBinScan    : 計数ソート : 区間の先頭の位置 (1 グループ)
                PARTICLE_KERNEL_BIN_SCATTER, // CSParticleBinScatter : 計数ソート : 並べ先へ書く
                PARTICLE_KERNEL_COUNT
            };

            // v5.1 VX1 : VFX の粒のルートシグネチャ (vfxSim.shader)。0〜11 は GPU パーティクルと同じ番号 (ソートの段の定数の場所も同じ)
            enum VfxRootParameterIndex : unsigned int
            {
                VFX_PARAM_LUT    = PARTICLE_PARAM_COUNT,       // t2 : 曲線 / グラデーションの表 (Root SRV)
                VFX_PARAM_ALIVE  = PARTICLE_PARAM_COUNT + 1,   // u8 : エミッターごとの生きている数 (Root UAV)
                VFX_PARAM_RIBBON = PARTICLE_PARAM_COUNT + 2,   // u9 : v5.3 VX3 : Ribbon の点 (エミッターごとのリング。Root UAV)
                VFX_PARAM_MESH_LIST = PARTICLE_PARAM_COUNT + 3,// u10 : v5.3 VX3 : 描く Mesh の粒の一覧 (Root UAV)
                VFX_PARAM_ATTR_IN   = PARTICLE_PARAM_COUNT + 4,// u11 : v5.5 VX5 : 粒ごとの自分の値 (入力。Root UAV)
                VFX_PARAM_ATTR_OUT  = PARTICLE_PARAM_COUNT + 5,// u12 : v5.5 VX5 : 粒ごとの自分の値 (詰めた出力)
                VFX_PARAM_CUSTOM    = PARTICLE_PARAM_COUNT + 6,// t3  : v5.5 VX5 : エミッターごとの値 (Root SRV。UPLOAD のまま)
                VFX_PARAM_POINTS    = PARTICLE_PARAM_COUNT + 7,// t4  : v5.5 VX5 : 点の表 (Point Cache。Root SRV)
                VFX_PARAM_WORLD     = PARTICLE_PARAM_COUNT + 8,// t5  : v5.6 VX6 : Collider / 力の場 / 体積の見出し (Root SRV。UPLOAD のまま)
                VFX_PARAM_VOLUMES   = PARTICLE_PARAM_COUNT + 9,// t6  : v5.6 VX6 : 体積の中身 (SDF / ベクトル場。Root SRV)
                VFX_PARAM_EVENTS    = PARTICLE_PARAM_COUNT + 10,// u13 : v5.7 VX7 : イベント (子のエミッター / CPU へ。Root UAV)
                VFX_PARAM_COUNT
            };
            // VFX のカーネル : 0〜11 は ParticleKernel と同じ並び (CSVfx*)、その後ろに足した物
            enum VfxKernel : unsigned int
            {
                VFX_KERNEL_CLEAR_COUNTS = PARTICLE_KERNEL_COUNT,   // CSVfxClearCounts : エミッターごとの数を 0 に
                VFX_KERNEL_EVENT_EMIT,                             // v5.7 VX7 : CSVfxEventEmit : 子のエミッターの粒を出す
                VFX_KERNEL_COUNT
            };

        public:          /*---コンストラクタ・デストラクタ---*/
            Pipeline();
            ~Pipeline()override;


        public:          /*---クラスメソッド---*/

            RHI_RESULT Initialize(RHI::ObjectInterface::IDevice* iDevice)override;

            /***********************************************************************************
             * @brief 任意のシェーダーをコンパイルする (作成途中)
             * @details 現状はコンパイルの確認まで。PSOの作成と登録はまだ行わない
             ************************************************************************************/
            RHI_RESULT MakeCustomPipeline(
                const std::wstring& vsPath,
                const std::string& vsEntry,
                const std::wstring& psPath,
                const std::string& psEntry
            );

            void Dispose()override;

        public:          /*---アクセッサー関数群---*/

            ID3D12PipelineState* GetPipelineState()const;   // 既定 (Forward / 不透明 / HDR)。コマンドリストのリセット用

            /***********************************************************************************
             * @brief シーンを描く PSO (シェーダーの種類 × 描き方 × 描画先の形式 ごとに、初めて使う時に作る)
             * @param scenePass RHI::ScenePass (Forward / GBuffer)
             * @param group     PipelineGroup (不透明 / 半透明)
             * @details 作った PSO は覚えておき、PSO のディスクキャッシュにも入れる (2 回目の起動からは読むだけ)
             ************************************************************************************/
            //   sampleCount : MSAA のサンプル数 (描画先と同じ。1 なら MSAA なし)
            ID3D12PipelineState* GetScenePso(uint32_t scenePass, uint32_t group, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, DXGI_FORMAT dsvFormat, uint32_t sampleCount);

            // 全画面を描く PSO (blend : 0 なし / 1 加算 / 2 アルファ / 3 乗算済みアルファ)。シーンと同じく初めて使う時に作る
            ID3D12PipelineState* GetFullscreenPso(uint32_t shader, uint32_t blend, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount);

            // MSAA の深度を 1 サンプルの深度に解決する PSO (antiAliasing.shader の PSResolveDepth。初めて使う時に作る)
            ID3D12PipelineState* GetDepthResolvePso();

            // 確認用の線の PSO (debug.shader。バックバッファへ、深度なし、アルファブレンド。初めて使う時に作る)
            ID3D12PipelineState* GetDebugLinePso();
            // v2.2 : 確認用の塗りつぶしの三角形 (描画先の形式ごと)
            ID3D12PipelineState* GetDebugTrianglePso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, DXGI_FORMAT dsvFormat, uint32_t sampleCount, bool wireframe = false);
            ID3D12PipelineState* GetUIPso();   // UI (エディターの ImGui。ED3)

            // プレビューの窓 (AN5。preview.shader)。描画先は RGBA8 1 枚 + Depth32。初めて使う時に作る
            enum PreviewPso : uint32_t
            {
                PREVIEW_PSO_SHADED = 0,      // 物 (裏面カリング)
                PREVIEW_PSO_WIRE,            // ワイヤーフレーム (深度は比べるだけ。少し手前に寄せる)
                PREVIEW_PSO_LINE,            // 線 (深度で隠れる。床の格子 / 法線)
                PREVIEW_PSO_LINE_OVERLAY,    // 線 (一番上。骨)
                PREVIEW_PSO_COUNT
            };
            static constexpr DXGI_FORMAT PREVIEW_COLOR_FORMAT = DXGI_FORMAT_R8G8B8A8_UNORM;
            static constexpr DXGI_FORMAT PREVIEW_DEPTH_FORMAT = DXGI_FORMAT_D32_FLOAT;
            ID3D12PipelineState* GetPreviewPso(PreviewPso kind);

            /***********************************************************************************
             * @brief シェーダーを読み直す (ED5。エディターでシェーダーのファイルを書き換えた時)
             * @details シーン / 全画面 / 確認用の線 / UI / パーティクルを描くシェーダーをコンパイルし直し、作った PSO を捨てる
             *          (PSO は次に使う時に作る。キャッシュの名前はバイトコードから作るので、古い PSO は読まない)
             *          コンパイルに失敗したシェーダーは前の物を使い続ける (書きかけのファイルで画面が消えないように)
             *          コンピュート (GPU カリング / Hi-Z / パーティクルの計算) は読み直さない
             *          ※GPU が使い終わってから呼ぶこと
             * @return bool 全部コンパイルできたか
             ************************************************************************************/
            bool ReloadShaders();

            /***********************************************************************************
             * @brief 全画面のシェーダーを読み込む (ファイルの VSFullscreen と、entry のピクセルシェーダー)
             * @return uint32_t 番号 (失敗時 0xFFFFFFFF)。同じファイル・同じ entry は同じ番号を返す
             ************************************************************************************/
            uint32_t LoadFullscreenShader(const std::wstring& filePath, const std::string& entry);
            /***********************************************************************************
             * @brief v2.5 : 全画面のシェーダーをソースから作る (VSFullscreen と entry がソースに入っていること)
             * @return uint32_t 番号 (失敗時 0xFFFFFFFF。error にコンパイラーの文)。いつも新しい番号
             ************************************************************************************/
            uint32_t CreateFullscreenShaderSource(const std::string& source, const std::string& name, const std::string& entry, std::string& error);
            ID3D12RootSignature* GetRootSignature()const;

            // ExecuteIndirect 用のコマンドシグネチャ (作れなかった環境では nullptr = 通常の描画だけ)
            ID3D12CommandSignature* GetIndirectDrawSignature()const;

            // GPU カリング (作れなかった環境では nullptr = カリングしない)
            bool                 IsGpuCullingAvailable()const;
            ID3D12RootSignature* GetCullRootSignature()const;
            ID3D12PipelineState* GetCullClearPipeline()const;   // CSClear
            ID3D12PipelineState* GetCullPipeline()const;        // CSCull
            ID3D12PipelineState* GetCullCompactPipeline()const; // CSCompact

            // Hi-Z を作るコンピュート (作れなかった環境では nullptr = オクルージョンカリングしない)
            bool                 IsHiZAvailable()const;
            ID3D12RootSignature* GetHiZRootSignature()const;
            ID3D12PipelineState* GetHiZPipeline()const;          // CSDownsample
            ID3D12PipelineState* GetHiZPipelineMs()const;        // CSDownsampleMS (MSAA の深度から段 0 を作る。無ければ nullptr)

            // GPU パーティクル
            // AN4 : GPU スキニング (skinning.shader の CSSkin)。ルート : 0 = 定数 b0 (5 個) / 1 = UAV u0 (メガ頂点バッファ) /
            //       2 = SRV t0 (骨と重み) / 3 = SRV t1 (骨の行列)
            enum SkinRootParameterIndex : unsigned int { SKIN_PARAM_CONSTANTS = 0, SKIN_PARAM_VERTICES, SKIN_PARAM_SKIN, SKIN_PARAM_MATRICES, SKIN_PARAM_COUNT };
            static constexpr uint32_t SKIN_CONSTANT_COUNT = 6;   // (以前は 5。Full を足した)
            static constexpr uint32_t SKIN_THREAD_GROUP   = 64;
            bool                    IsSkinningAvailable()const { return _skinRootSignature && _skinPipeline; }
            ID3D12RootSignature*    GetSkinRootSignature()const;
            ID3D12PipelineState*    GetSkinPipeline()const;

            bool                    IsParticleAvailable()const;
            ID3D12RootSignature*    GetParticleRootSignature()const;
            ID3D12PipelineState*    GetParticlePipeline(ParticleKernel kernel)const;
            ID3D12CommandSignature* GetParticleDrawSignature()const;     // DrawIndexedInstanced 1 回 (ExecuteIndirect)
            ID3D12CommandSignature* GetParticleDispatchSignature()const; // Dispatch 1 回 (更新の DispatchIndirect)
            // 描く PSO (乗算済みアルファのブレンド・深度なし。描画先の形式ごとに初めて使う時に作る)
            ID3D12PipelineState*    GetParticleDrawPso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount);

            // v5.1 VX1 : VFX の粒 (vfxSim.shader / vfxDraw.shader)。描く / Dispatch のコマンドシグネチャは GPU パーティクルの物を使う
            bool                    IsVfxAvailable()const;
            ID3D12RootSignature*    GetVfxRootSignature()const;
            ID3D12PipelineState*    GetVfxPipeline(unsigned int kernel)const;   // ParticleKernel の番号 か VfxKernel
            ID3D12PipelineState*    GetVfxDrawPso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount);
            // v5.3 VX3 : Ribbon (帯。四角 × リングの点の数) / Mesh の粒 (シーンのメガ頂点バッファから。dsvFormat = UNKNOWN なら深度なし)
            ID3D12PipelineState*    GetVfxRibbonPso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount);
            ID3D12PipelineState*    GetVfxMeshPso(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount, DXGI_FORMAT dsvFormat);
            // v5.4 VX4 : 光を受ける粒 (vfxDraw.shader をシーンのシェーダーの後ろに付けてコンパイル。PSVfxLit) / 歪み (PSVfxDistort) /
            //            自分のシェーダーの粒 (customShader = CreateCustomShader の番号。PSVfxCustom。ribbon = 帯の頂点シェーダー)
            ID3D12PipelineState*    GetVfxLitPso(bool ribbon, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount);
            ID3D12PipelineState*    GetVfxDistortPso(bool ribbon, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount);
            // v8.5 : 光を受ける粒 / メッシュの粒の PSO を、別のスレッドで先に作る (描き先の形ごとに 1 回)。meshDepth = メッシュの粒を描く時の深度
            void                    PrewarmVfx(const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount, DXGI_FORMAT meshDepth);
            ID3D12PipelineState*    GetVfxCustomPso(uint32_t customShader, bool ribbon, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, uint32_t sampleCount);

            // ---------- v5.5 VX5 : 自分のモジュール (VFX Graph) のカーネル ----------
            // source = C# の VfxGraph が作った関数 (VfxGraphInit / VfxGraphUpdate)。vfxSim.shader の後ろに付け、VFX_CUSTOM で CSVfxCustom をコンパイルする
            // 別のスレッドから呼んでよい (シェーダーのコンパイラーは 1 つずつ。PSO は直接作る)。番号は 1〜 (0 = 失敗。error にコンパイラーの文)
            uint32_t             CreateVfxKernel(const std::string& source, std::string& error, std::vector<uint8_t>* bytecode = nullptr);
            uint32_t             CreateVfxKernelFromBytecode(const uint8_t* bytecode, size_t size, std::string& error);   // v5.8 VX8 : DXC を使わない
            uint64_t             GetVfxKernelKey(const std::string& source);                                              // v5.8 VX8 : キャッシュの鍵
            void                 DestroyVfxKernel(uint32_t kernel);   // GPU が使い終わるまで残す (TickVfxKernels を FRAME_COUNT 回より後に消す)
            ID3D12PipelineState* GetVfxKernel(uint32_t kernel);
            void                 TickVfxKernels();                     // 毎フレーム 1 回 (消すのを待っている物を進める)

            // ---------- 自分のシェーダー (SH2) ----------
            // ソースはシーンのシェーダー (hlslTemplate.shader) の後ろに付けてコンパイルする (エントリーは PSCustom)。番号は 1〜 (0 = 無し)
            // 失敗時は 0 / false で、error にコンパイラーの文
            uint32_t CreateCustomShader(const std::string& source, const RHI::CustomShaderSettings& settings, std::string& error);
            // 同じ番号のまま中身を替える (失敗したら前の物のまま)
            bool     UpdateCustomShader(uint32_t shader, const std::string& source, const RHI::CustomShaderSettings& settings, std::string& error);
            void     DestroyCustomShader(uint32_t shader);
            // v8.5 : 変換だけして、ディスクのキャッシュに置く (別のスレッドから呼んでよい。番号は作らない)
            //   後で Create... / 初めて描く時に、変換せずに読むだけになる。files = キャッシュのファイル (改行で区切る)
            //   kind : SHADER_PRECOMPILE_...。source / name / entry は種類ごとに使う物だけ
            bool     PrecompileShader(uint32_t kind, const std::string& source, const std::string& name, const std::string& entry, std::string& files, std::string& error);
            const RHI::CustomShaderSettings* GetCustomShaderSettings(uint32_t shader)const;   // 無ければ nullptr
            // 頂点シェーダーはシーンの VSMain。描画先の形式ごとに初めて使う時に作る
            ID3D12PipelineState* GetCustomPso(uint32_t shader, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, DXGI_FORMAT dsvFormat, uint32_t sampleCount);
            // v7.3 (TS4) : 輪郭線 (@outline) の PSO (VSOutline + PSCustomOutline / cull front)。輪郭線の無いシェーダーは nullptr
            ID3D12PipelineState* GetCustomOutlinePso(uint32_t shader, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount, DXGI_FORMAT dsvFormat, uint32_t sampleCount);

            // プロファイラー表示用 : 例 "DXC / SM 6_6 / PSO from cache"
            const std::string& GetDescription()const { return _description; }

        private:         /*---メンバ変数---*/
            std::unique_ptr<DirectX12::PipelineState>    _pipelineState;           // 既定 (Forward / 不透明 / HDR)

            // シーンのシェーダー (起動時に 1 回コンパイル) / 全画面のシェーダー (C# から読み込む)
            struct SceneShaders;
            struct FullscreenShader;
            std::unique_ptr<SceneShaders>                  _sceneShaders;
            std::vector<std::unique_ptr<FullscreenShader>> _fullscreenShaders;
            uint32_t                                       _depthResolveShader = 0xFFFFFFFFu;   // _fullscreenShaders の番号
            Microsoft::WRL::ComPtr<ID3D12PipelineState>    _debugLinePso;
            Microsoft::WRL::ComPtr<ID3D12PipelineState>    _previewPsos[PREVIEW_PSO_COUNT];   // AN5
            bool                                           _previewFailed = false;
            bool                                           _debugLineFailed = false;
            std::vector<uint8_t>                           _debugTriangleVs;       // v2.2 : シェーダーのバイトコード (初めて使う時にコンパイル)
            std::vector<uint8_t>                           _debugTrianglePs;
            std::vector<uint8_t>                           _debugWirePs;           // v2.2 : ワイヤーフレーム (陰なし)
            bool                                           _debugTriangleFailed = false;
            Microsoft::WRL::ComPtr<ID3D12PipelineState>    _uiPso;
            bool                                           _uiFailed = false;
            // 作った PSO (鍵 = シェーダー / 描き方 / 描画先の形式 のハッシュ)
            std::unordered_map<uint64_t, Microsoft::WRL::ComPtr<ID3D12PipelineState>> _psoMap;
            Device*                                        _device = nullptr;   // PSO を後から作るのに使う (所有しない)
            std::unique_ptr<DirectX12::RootSignature>    _rootSignature;
            std::unique_ptr<DirectX12::CommandSignature> _indirectDrawSignature;   // ExecuteIndirect 用
            std::unique_ptr<DirectX12::RootSignature>    _cullRootSignature;       // GPU カリング用
            std::unique_ptr<DirectX12::PipelineState>    _cullClearPipeline;
            std::unique_ptr<DirectX12::PipelineState>    _cullPipeline;
            std::unique_ptr<DirectX12::PipelineState>    _cullCompactPipeline;
            std::unique_ptr<DirectX12::RootSignature>    _hiZRootSignature;        // Hi-Z 用
            std::unique_ptr<DirectX12::PipelineState>    _hiZPipeline;
            std::unique_ptr<DirectX12::PipelineState>    _hiZPipelineMs;
            std::unique_ptr<DirectX12::RootSignature>    _skinRootSignature;       // AN4 : GPU スキニング
            std::unique_ptr<DirectX12::PipelineState>    _skinPipeline;
            std::unique_ptr<DirectX12::RootSignature>    _particleRootSignature;   // GPU パーティクル用
            std::unique_ptr<DirectX12::PipelineState>    _particlePipelines[PARTICLE_KERNEL_COUNT];
            std::unique_ptr<DirectX12::CommandSignature> _particleDrawSignature;
            std::unique_ptr<DirectX12::CommandSignature> _particleDispatchSignature;
            struct ParticleDrawShaders;
            std::unique_ptr<ParticleDrawShaders>         _particleDrawShaders;     // particleDraw.shader (初めて描く時にコンパイル)
            bool                                         _particleDrawFailed = false;
            std::unique_ptr<DirectX12::RootSignature>    _vfxRootSignature;        // v5.1 VX1
            // v5.5 VX5 : 自分のモジュールのカーネル (番号 → PSO)。別のスレッドが足すので _vfxKernelMutex で守る
            std::mutex                                                              _vfxKernelMutex;
            std::unordered_map<uint32_t, Microsoft::WRL::ComPtr<ID3D12PipelineState>> _vfxKernels;
            std::vector<std::pair<uint32_t, Microsoft::WRL::ComPtr<ID3D12PipelineState>>> _vfxKernelsRetired;   // (残りのフレーム, PSO)
            uint32_t                                                                _nextVfxKernel = 1;
            std::unique_ptr<DirectX12::PipelineState>    _vfxPipelines[VFX_KERNEL_COUNT];
            std::unique_ptr<ParticleDrawShaders>         _vfxDrawShaders;          // vfxDraw.shader (初めて描く時にコンパイル)
            bool                                         _vfxDrawFailed = false;
            std::unique_ptr<ParticleDrawShaders>         _vfxRibbonShaders;        // v5.3 VX3 : VSVfxRibbon + PSVfx
            std::unique_ptr<ParticleDrawShaders>         _vfxMeshShaders;          // v5.3 VX3 : VSVfxMesh + PSVfxMesh
            bool                                         _vfxRibbonFailed = false;
            bool                                         _vfxMeshFailed   = false;
            // v5.4 VX4
            std::unique_ptr<ParticleDrawShaders>         _vfxLitShaders;           // VSVfx + PSVfxLit (シーンと続けたソース)
            std::unique_ptr<ParticleDrawShaders>         _vfxRibbonLitShaders;     // VSVfxRibbon + PSVfxLit
            std::unique_ptr<ParticleDrawShaders>         _vfxDistortShaders;       // VSVfx + PSVfxDistort
            std::unique_ptr<ParticleDrawShaders>         _vfxRibbonDistortShaders; // VSVfxRibbon + PSVfxDistort
            bool                                         _vfxLitFailed = false, _vfxRibbonLitFailed = false, _vfxDistortFailed = false, _vfxRibbonDistortFailed = false;
            struct VfxCustomShaders;
            std::unordered_map<uint64_t, std::unique_ptr<VfxCustomShaders>> _vfxCustomShaders;   // (自分のシェーダーの番号, 版, 帯か) → シェーダー
            // source : nullptr なら vfxDraw.shader のファイル / それ以外はそのソース (vfxSceneSource)
            struct VfxPrewarm;                                                                   // v8.5 : 先に作った物 (シェーダーと PSO)
            std::unordered_map<uint64_t, std::future<std::shared_ptr<VfxPrewarm>>> _vfxPrewarm;  // PSO の鍵 → 作っている物 (使う時に受け取る)
            std::unordered_map<uint64_t, bool>                                     _vfxPrewarmed;   // もう頼んだ描き先の形
            ID3D12PipelineState*    makeVfxExtraPso(std::unique_ptr<ParticleDrawShaders>& shaders, bool& failed, const char* vs, const char* ps,
                                                    uint64_t seed, const wchar_t* name, const DXGI_FORMAT* rtvFormats, uint32_t rtvCount,
                                                    uint32_t sampleCount, DXGI_FORMAT dsvFormat, bool cullBack, const std::string* source = nullptr);
            // hlslTemplate.shader + (自分のシェーダーのソース) + "#define VFX_WITH_SCENE 1" (+ VFX_CUSTOM_SURFACE) + vfxDraw.shader。読めなければ空
            std::string             vfxSceneSource(const std::string* customSource)const;
            struct CustomShader;
            std::vector<std::unique_ptr<CustomShader>>   _customShaders;           // 番号 - 1 の場所 (消した所は nullptr)
            bool compileCustomShader(const std::string& source, CustomShader& shader, std::string& error);
            std::unique_ptr<Shader::ShaderCompiler>      _shaderCompiler;          // DXC (無ければ FXC) + ディスクキャッシュ
            std::unique_ptr<DirectX12::PipelineCache>    _pipelineCache;           // PSO のディスクキャッシュ
            std::vector<CustomPipeline>                  _customPipeline;
            std::string                                  _description;

            RHI_RESULT makeRootSignature(Device* device);
            RHI_RESULT makePipeline(Device* device);
            ID3D12PipelineState* createPso(uint64_t key, const wchar_t* prefix, D3D12_GRAPHICS_PIPELINE_STATE_DESC& desc);
            void       makeIndirectDrawSignature(Device* device);
            void       makeCullingPipeline(Device* device);
            void       makeHiZPipeline(Device* device);
            void       makeParticlePipeline(Device* device);
            void       makeVfxPipeline(Device* device);    // v5.1 VX1
            void       makeSkinPipeline(Device* device);   // AN4
        };

    }
}

#endif // RHI_PIPELINE_H_

/************************************
* End of file
************************************/
