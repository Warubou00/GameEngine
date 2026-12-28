
/***********************************************************************************
* @file    CommandContext.h
* @brief   RHI CommandContext
* @details コマンドの記録・送信・画面表示・GPU同期・描画先(RTV/DSV)をまとめて扱うクラス
*
* @author  Keigo Onari
* @date    2026/4/27
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
*
* @note    コマンドリストは用途ごとに 2 本ある
*
*          [フレーム用]   RenderStart → Render → RenderEnd で使う。
*                         FrameContext(フレームごとのアロケーター+フェンス値)を FRAME_COUNT 個持ち、
*                         GPU が前のフレームを処理している間に CPU が次のフレームを記録できる。
*                         (Phase 0 までは毎フレーム GPU の完了を待っていたため CPU と GPU が交互にしか動けなかった)
*
*            フレーム N  : CPU [記録 N  ] → GPU [実行 N  ]
*            フレーム N+1:                   CPU [記録 N+1] → GPU [実行 N+1]
*                                            ↑ GPU が N を実行中でも、N+1 の記録を始められる
*
*          [アップロード] UploadManager (COPY キュー) を使う。テクスチャ・頂点の転送用。
*                         積んだコピー命令は RenderEnd でまとめて送信し、描画キューは GPU 上で完了を待つ。
*                         (Phase 1 までは送信のたびに CPU で GPU の完了を待っていた)
************************************************************************************/

#pragma once
#ifndef RHI_COMMAND_CONTEXT_H_
#define RHI_COMMAND_CONTEXT_H_

/******************************************************************
* Include Headers
******************************************************************/
#include <DirectXMath.h>
#include <unordered_map>
#include <vector>
#include <memory>
#include <string>
#include <chrono>
#include <d3d12.h>
#include <wrl/client.h>


#include "../../RHIObject/ICommandContext.h"
#include "../../Public/rhiTypes.h"     // DrawItem
#include "../../Profiler/frameStats.h"

/******************************************************************
* Macro Definitions
******************************************************************/


/******************************************************************
* Enumeration Definitions
******************************************************************/


/******************************************************************
* Structure Declarations
******************************************************************/

namespace RHI
{
    namespace DirectX12
    {
        class GraphicsCommandList;
        class CommandQueue;
        class CommandAllocator;
        class SwapChain;
        class Fence;
        class DescriptorHeap;
        class DescriptorHeapManager;
        class ResourceBuffer;
        class UploadManager;
        class GpuTimer;
    }

    namespace ObjectInterface
    {
        class Device;
        class Pipeline;
        class Buffer;

        class CommandContext : public ICommandContext
        {

            /******************************************************************
            * Internal Enumeration Declarations
            ******************************************************************/


            /******************************************************************
            * Internal Structure Declarations
            ******************************************************************/

            // 1 フレーム分の記録に使うもの
            struct FrameContext
            {
                std::unique_ptr<RHI::DirectX12::CommandAllocator> Allocator;
                UINT64 FenceValue = 0;      // このフレームの送信後にシグナルした値 (0 = まだ送信していない)
            };

        public:          /*---定数---*/

            // 同時に処理中にできるフレーム数 (CPU が GPU より何フレーム先行できるか)
            // 増やすほど並列度は上がるが、入力遅延とメモリが増える。2 が一般的
            static constexpr uint32_t FRAME_COUNT = 2;

            // 深度バッファ
            static constexpr DXGI_FORMAT DEPTH_FORMAT      = DXGI_FORMAT_D32_FLOAT;
            static constexpr float       DEPTH_CLEAR_VALUE = 1.0f;   // 奥 (LESS 比較で手前のものが残る)

        public:          /*---コンストラクタ・デストラクタ---*/
            CommandContext();
            ~CommandContext()override;


        public:          /*---クラスメソッド---*/

            RHI_RESULT Initialize(RHI::ObjectInterface::IDevice* iDevice, ObjectInfo* info)override;

            // ==========================================================
            // フレーム描画
            // ==========================================================

            /***********************************************************************************
             * @brief 描画の開始
             * @details 1. スワップチェーンの待機ハンドルで、CPU が先行しすぎていれば待つ
             *          2. このフレームの FrameContext を GPU が使い終わるまで待つ (通常はすでに終わっている)
             *          3. アロケーターとコマンドリストをリセットし、描画先と共通リソースをセットする
             *
             * @return bool 成功の有無 (false の時は Render / RenderEnd を呼ばないこと)
             ************************************************************************************/
            bool RenderStart(Pipeline* pipeline, Buffer* buffer);

            /***********************************************************************************
             * @brief 描画の終了 (送信・画面表示・フェンス値の記録)
             * @details GPU の完了は待たない。次に同じ FrameContext を使う時 (FRAME_COUNT フレーム後) に待つ
             *
             * @return bool 成功の有無 (デバイスロスト時もfalse)
             ************************************************************************************/
            bool RenderEnd();

            /***********************************************************************************
             * @brief シーンの準備 (RenderStart と ExecuteRenderCommands の間で、1 フレームに 1 回呼ぶ)
             * @details オブジェクト / マテリアル / ライトを GPU へ送り、DrawData と描画の引数を用意する。
             *          描画ごとのルート引数は設定しない。各描画は StartInstanceLocation = DrawData の先頭の番号で描き、
             *          シェーダーが DrawData[DRAWID] (頂点の開始位置 / オブジェクトの番号) を読む。
             *          インスタンシングが有効なら、同じメッシュを最大 INSTANCE_BATCH_SIZE 個ずつ 1 回の描画にまとめる。
             *          描画リストが前回このフレームで描いたものと同じなら、DrawData と引数の書き込みも省く
             *          (以前は Render で、準備とバックバッファへの描画を一緒に行っていた)
             ************************************************************************************/
            void PrepareScene(Buffer* buffer, const RHI::DrawItem* items, uint32_t count);

            /***********************************************************************************
             * @brief 描画パスの命令 (C# が組み立てた RenderCommand の列) を順に実行する
             * @details DrawScene の不透明で GPU カリング (2 段階のオクルージョン) を行い、半透明はその結果を使う。
             *          オクルージョンはシーンの深度 (SCENE_DEPTH) に描く時だけ (Hi-Z をその深度から作るため)
             *          終わると深度は DEPTH_WRITE に、描画先はバックバッファに戻る (この後に ImGui を描く)
             ************************************************************************************/
            void ExecuteRenderCommands(Buffer* buffer, const RHI::RenderCommand* commands, uint32_t count);

            // レンダーターゲット (画面に合わせる物は Resize で作り直す)。SRV はテクスチャと同じ配列に入る
            RHI::RenderTargetHandle CreateRenderTarget(Buffer* buffer, const RHI::RenderTargetDesc& desc);
            void                    DestroyRenderTarget(RHI::RenderTargetHandle handle);
            // MSAA で使えるサンプル数の上限 (HDR / R11G11B10F / 深度 がどれも対応している数。Initialize で調べる)
            uint32_t                GetMaxSampleCount() const { return _maxSampleCount; }
            // 影 : シャドーマップのレンダーターゲットを番号に直して Buffer に渡す (シャドーマップが消されたら影を止める)
            void                    SetShadowSettings(Buffer* buffer, const RHI::ShadowSettings& settings);
            // 確認用の線 (このフレームの描画の最後に、バックバッファへ描く)
            void                    SetDebugLines(const RHI::DebugLineVertex* vertices, uint32_t count);
            void                    SetDebugTriangles(const RHI::DebugLineVertex* vertices, uint32_t count);   // v2.2
            // シーンを描く大きさ (ED3。0 x 0 = 画面と同じ)。決めるとシーンは「見る用のテクスチャ」に描き、画面には UI を描く
            bool                    SetRenderSize(Buffer* buffer, uint32_t width, uint32_t height);
            void                    SetUIDrawData(const RHI::UIVertex* vertices, uint32_t vertexCount, const uint16_t* indices, uint32_t indexCount,
                                                  const RHI::UIDrawCommand* commands, uint32_t commandCount);
            uint32_t                CreateUITexture(Buffer* buffer, uint32_t width, uint32_t height, const uint8_t* rgba);
            // v2.3 : UI のテクスチャを返す (番号はすぐ使えなくなる。実体と SRV は GPU が使い終わる FRAME_COUNT + 1 フレーム後に解放。GPU を待たない)
            bool                    ReleaseUITexture(Buffer* buffer, uint32_t texture);
            static constexpr uint32_t MAX_RENDER_TARGETS = 64;

            // ==========================================================
            // GPU パーティクル (CommandContext_Particles.cpp)
            //   発生 / 更新 / 生死の管理 / 描画の引数を全部 GPU で行う。CPU はエミッターと出す数を送るだけ
            //   描画パスの命令 UpdateParticles / DrawParticles で実行する
            // ==========================================================
            // 容量 (2 の累乗に切り上げ。0 で使わない)。GPU の完了を待ってから作り直す (生きている物は消える)
            void SetParticleCapacity(uint32_t capacity);
            // エミッター (毎フレーム。UpdateParticles の時に GPU へ送る)
            void SetParticleEmitters(const RHI::ParticleEmitterData* emitters, uint32_t count, const RHI::ParticleFrameSettings& settings);
            const RHI::ParticleStats& GetParticleStats()const { return _particleStats; }

            // ==========================================================
            // v5.1 VX1 : VFX (VisualEffect) の粒 (CommandContext_Vfx.cpp)。GPU パーティクルと同じしくみの別の池
            //   描画パスの命令 UpdateVfx / DrawVfx で実行する
            // ==========================================================
            void SetVfxCapacity(uint32_t capacity);
            void SetVfxLut(const float* rgba, uint32_t rows);
            void SetVfxEmitters(const RHI::VfxEmitterData* emitters, uint32_t count, const RHI::VfxFrameSettings& settings);
            const RHI::VfxStats& GetVfxStats()const { return _vfxStats; }
            uint32_t GetVfxEmitterAlive(uint32_t* outCounts, uint32_t count)const;
            uint32_t GetVfxEmitterBounds(float* outBounds, uint32_t count)const;   // v5.8 VX8
            void SetVfxPreview(const RHI::VfxPreviewView& preview) { _vfxPreview = preview; }   // v5.2 VX2
            void SetVfxMeshes(const RHI::VfxMeshRange* meshes, uint32_t count);                    // v5.3 VX3 : Mesh の粒のメッシュ (毎フレーム)
            void SetVfxShader(uint32_t slot, uint32_t customShader, const float* params, uint32_t paramCount);   // v5.4 VX4 : 自分のシェーダーの粒
            // v5.5 VX5 : 自分のモジュール (毎フレーム)。kernels = スロットごとの Pipeline::CreateVfxKernel の番号 (0 = 無し)、
            //            params = エミッターごとの値 (float4 × paramCount)、flags = VfxCustomFlags
            void SetVfxCustom(const uint32_t* kernels, uint32_t kernelCount, const float* params, uint32_t paramCount, uint32_t flags);
            void SetVfxPoints(const float* points, uint32_t count);   // v5.5 VX5 : 点の表 (float4 × count。変わった時だけ)
            // v5.6 VX6 : 当たりと力の世界 (毎フレーム。float4 × count。並びは vfxSim.shader の g_World) / 体積の中身 (uint2 × count。変わった時だけ)
            void SetVfxWorld(const float* data, uint32_t count);
            void SetVfxVolumes(const uint32_t* data, uint32_t count);
            // v5.7 VX7 : Seek の刻み (次の UpdateVfx の前に回す。steps = [刻み][slotCount] のエミッター) / CPU へのイベント (FRAME_COUNT フレーム前)
            void SetVfxSeek(const uint32_t* slots, uint32_t slotCount, const RHI::VfxEmitterData* steps, uint32_t stepCount, float stepDeltaTime);
            uint32_t GetVfxEvents(RHI::VfxEventRecord* outEvents, uint32_t capacity, RHI::VfxEventStats* outStats)const;

            /***********************************************************************************
             * @brief ExecuteIndirect で描くか (false なら 1 個ずつ DrawIndexedInstanced)
             * @details ExecuteIndirect : 描画の引数をバッファに並べ、1 回の命令で全部描く。
             *          描画ごとの API 呼び出し (Draw) が無くなるので、描画数が多いほど CPU が軽くなる。
             *          コマンドシグネチャが作れなかった環境では自動で通常の描画になる
             ************************************************************************************/
            void SetIndirectDrawEnabled(bool enabled) { _useIndirectDraw = enabled; }
            bool IsIndirectDrawEnabled()const         { return _useIndirectDraw; }

            /***********************************************************************************
             * @brief インスタンシングするか (既定 : true)
             * @details 同じメッシュ (頂点の開始位置 / インデックスの範囲が同じ) の DrawItem を
             *          1 回の描画 (InstanceCount = 個数) にまとめる。オブジェクトごとの行列やテクスチャは
             *          DrawData でインスタンスごとに引くので、違っていてよい。
             *          描画リストが変わった時だけまとめ直す (同じなら前回の結果を使う)
             ************************************************************************************/
            void SetInstancingEnabled(bool enabled) { _useInstancing = enabled; }
            bool IsInstancingEnabled()const         { return _useInstancing; }

            /***********************************************************************************
             * @brief GPU カリング (視錐台カリング) をするか (既定 : true)
             * @details 毎フレーム、描く前にコンピュートシェーダーでカメラに映らないオブジェクトを除き、
             *          残ったものだけの引数を GPU が作って ExecuteIndirect で描く (CPU は結果を待たない)。
             *          ExecuteIndirect が前提なので、ExecuteIndirect が OFF の時は行わない
             ************************************************************************************/
            void SetGpuCullingEnabled(bool enabled) { _useGpuCulling = enabled; }
            bool IsGpuCullingEnabled()const         { return _useGpuCulling; }

            /***********************************************************************************
             * @brief オクルージョンカリングをするか (既定 : true)
             * @details 2 段階で行う。
             *            前段 : 前のフレームで見えていた物を描く (視錐台だけで判定)
             *            その深度から Hi-Z (深度の縮小ピラミッド) を作る (このフレームのカメラ)
             *            後段 : 全部を視錐台と Hi-Z で判定し直し、見えている物を記録して、前段で描かなかった物を描く
             *          GPU カリングが前提 (GPU カリングが OFF の時は行わない)。
             *          (以前は前のフレームの深度とカメラで判定していて、カメラが動くと新しく見えた物が 1 フレーム遅れて出ていた)
             ************************************************************************************/
            void SetOcclusionCullingEnabled(bool enabled) { _useOcclusion = enabled; }
            bool IsOcclusionCullingEnabled()const         { return _useOcclusion; }

            // インスタンシングで 1 回の描画にまとめる最大数
            // 全部を 1 回にまとめると、メッシュ A を画面全体に描いてからメッシュ B を描く順番になり、
            // 同じモデルの部品を続けて描く元の順番より GPU が遅くなった (画面上の近い場所を続けて描かなくなるため。
            // RTX 2070 / 20002 描画 : 元の順番 0.28 ms → メッシュ順 0.35 ms)。
            // そこで「同じメッシュが続く K 個」ずつまとめ、まとまりは元の順番に近い順で描く
            static constexpr uint32_t INSTANCE_BATCH_SIZE = 16;

            // 1 フレームで描けるオブジェクト (インスタンス) の最大数 (DrawData / 引数バッファ / 描画番号バッファの大きさ)
            // 以前は ExecuteIndirect だけの上限 (32768) で、超えた分は 1 個ずつ描いていた
            static constexpr uint32_t MAX_DRAWS = 65536;

            // ==========================================================
            // プロファイラー / ImGui 用 (RenderStart と RenderEnd の間で使う)
            // ==========================================================

            // 記録中のフレーム用コマンドリスト (ImGui の描画命令を積むのに使う)
            ID3D12GraphicsCommandList* GetFrameCommandList()const;

            // 描画先をバックバッファだけにする (深度を外す。ImGui の PSO は深度無しで作られているため)
            void BindBackBufferWithoutDepth();

            // GPU のタイムスタンプ : シーンの描画がここまで (ここから先は UI)
            void MarkGpuSceneEnd();

            // このフレームまでの計測値 (CPU の待ち / Present / 描画数 / GPU 時間 など)
            const RHI::FrameStats& GetStats()const { return _stats; }

            /***********************************************************************************
             * @brief 積んであるアップロードを送信し、描画キューがその完了を GPU 上で待つようにする
             * @details RenderEnd で毎フレーム自動で呼ばれる。ロード直後に描画せず使う場合に明示的に呼ぶ
             ************************************************************************************/
            void SubmitUploads();

            // ==========================================================
            // その他
            // ==========================================================

            /***********************************************************************************
             * @brief 描画先のサイズ変更 (ウィンドウのリサイズ時に呼ぶ)
             * @details GPU の完了を待ってから、スワップチェーン・RTV・深度バッファを作り直す
             *          width / height が 0 (最小化中) なら何もしない
             *
             * @return bool 成功の有無
             ************************************************************************************/
            bool Resize(uint32_t width, uint32_t height);

            /***********************************************************************************
             * @brief GPUが今積まれている処理を全て終えるまで待つ (終了処理・リサイズ前に使う)
             * @details 描画キューとアップロード (COPY キュー) の両方を待つ
             ************************************************************************************/
            void WaitForGpu();

            /***********************************************************************************
             * @brief 終了処理。GPUの完了を待ってから内部オブジェクトを破棄する
             ************************************************************************************/
            void Dispose()override;

        public:          /*---アクセッサー関数群---*/

            // アップロード (Buffer / Texture が転送に使う)
            RHI::DirectX12::UploadManager*       GetUploadManager()const;
            RHI::DirectX12::CommandQueue*        GetCommandQueue()const;
            RHI::DirectX12::SwapChain*           GetSwapChain()const;

            // スワップチェーン(=描画先)のサイズ
            uint32_t GetWidth()const;
            uint32_t GetHeight()const;

            // 今記録中 (または次に記録する) フレームの番号 0 〜 FRAME_COUNT-1
            uint32_t GetFrameIndex()const { return _frameIndex; }

        private:         /*---メンバ変数---*/
            std::unique_ptr<RHI::DirectX12::CommandQueue>        _commandQueue;
            std::unique_ptr<RHI::DirectX12::SwapChain>           _swapChain;
            std::unique_ptr<RHI::DirectX12::Fence>               _fence;

            // フレーム用
            FrameContext                                         _frames[FRAME_COUNT];
            std::unique_ptr<RHI::DirectX12::GraphicsCommandList> _frameCommandList;
            uint32_t                                             _frameIndex = 0;

            // アップロード (COPY キュー)
            std::unique_ptr<RHI::DirectX12::UploadManager>       _uploadManager;
            UINT64                                               _uploadFenceWaited = 0;   // 描画キューに待たせたアップロードのフェンス値

            // 描画先
            std::unique_ptr<RHI::DirectX12::DescriptorHeap>      _rtvHeap;       // バックバッファの数だけ
            std::unique_ptr<RHI::DirectX12::DescriptorHeap>      _dsvHeap;       // 1 つ
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _depthBuffer;

            // ---------- 描画ごとのデータ ----------
            // シェーダーの struct DrawData と同じ並び (16byte)。描画番号 (DRAWID) で引かれる
            struct DrawData
            {
                uint32_t ObjectIndex;     // オブジェクトのデータ (StructuredBuffer<ObjectData>) の番号
                uint32_t BaseVertex;      // メガ頂点バッファ内の開始位置 (以前は描画ごとのルート定数 b0)
                uint32_t MaterialIndex;   // マテリアル (StructuredBuffer<MaterialData>) の番号
                uint32_t Padding;
            };
            static_assert(sizeof(DrawData) == 16, "DrawData must be 16 bytes (same as HLSL)");

            // 描き方 (PSO) のまとまりの数 (Pipeline::PIPELINE_GROUP_COUNT と同じ)。不透明 → 両面の不透明 → 半透明 の順に描く
            static constexpr uint32_t GROUP_COUNT = 3;
            // 2 つ目以降のまとまりの先頭を、この数の倍数にそろえる (カリングの詰め直しは 64 個ずつまとめて処理するため、
            // 64 個のまとまりの中に別の描き方が混ざらないようにする。間は空の描画で埋める)
            static constexpr uint32_t GROUP_ALIGNMENT = 64;
            // v8.3.3 : まとまりの物に使う枠の最大数。引数はまとまりごとに 1 個 + まとまりの間を埋める空の描画 (最大 63 × 2 個) なので、
            // その分を残して、引数が MAX_DRAWS を超えない (隣の領域に書かない) ようにする
            static constexpr uint32_t MAX_BATCH_SLOTS = MAX_DRAWS - GROUP_ALIGNMENT * 2;
            // DrawFrame のバッファ内で、ExecuteIndirect の引数が始まる位置 (DrawData × MAX_DRAWS の後ろ)
            static constexpr UINT64 DRAW_ARGS_OFFSET = static_cast<UINT64>(MAX_DRAWS) * sizeof(DrawData);
            static constexpr UINT64 DRAW_ARGS_SIZE   = static_cast<UINT64>(MAX_DRAWS) * sizeof(D3D12_DRAW_INDEXED_ARGUMENTS);

            // GPU カリングの入力 : オブジェクト 1 個分 (gpuCulling.shader の CullInstance と同じ並び : 36byte)
            //   v7.8 ST5 : 塊 (クラスター) のある物は、オブジェクト × 塊 の数だけ並ぶ (球は塊の物)
            struct CullInstance
            {
                float    Sphere[4];   // メッシュのローカル座標での境界球 (w < 0 なら常に描く)
                uint32_t Draw;        // 属する描画 (引数) の番号 (下位 16bit)。ST3 (v7.7) : 上位 2bit = RHI::DrawShadowMode
                float    Cone[4];     // v7.8 ST5 : 塊の面の向きの範囲 (xyz 向き / w = sin (広がり)。1 以上 = 背向きで省かない)
            };
            static constexpr uint32_t CULL_SHADOW_MODE_SHIFT = 30;   // ST3 : CullInstance::Draw の影の LOD の印の位置
            static constexpr uint32_t CULL_CLUSTER_BIT = 1u << 29;   // v7.8 ST5 : 塊 (物の一部。影の小さな物として外さない)
            static_assert(MAX_DRAWS <= 65536, "CullInstance::Draw keeps the draw index in 16 bits");
            static_assert(sizeof(CullInstance) == 36, "CullInstance must be 36 bytes (same as HLSL)");
            // Staging / Gpu の中で CullInstance が始まる位置 (引数の後ろ)
            static constexpr UINT64 CULL_DATA_OFFSET = DRAW_ARGS_OFFSET + DRAW_ARGS_SIZE;
            // Culled (カリングの結果) の中でカウンターを置く位置 (引数の後ろ。引数の先頭からの距離)
            //   +0 : 映ったオブジェクトの数 (プロファイラー用)
            //   +4 : 詰めた不透明の描画の数 / +8 : 詰めた半透明の描画の数 (ExecuteIndirect の Count バッファ)
            static constexpr UINT64 CULL_COUNTER_OFFSET = DRAW_ARGS_SIZE;
            // Culled の中で、映った描画だけを詰めた引数が始まる位置 (カウンターの後ろ。256byte 境界にそろえる)
            static constexpr UINT64 COMPACT_ARGS_OFFSET = DRAW_ARGS_OFFSET + DRAW_ARGS_SIZE + 256;

            // GPU カリングのルート定数 (gpuCulling.shader の cbuffer CullConstants と同じ並び)
            struct CullConstants
            {
                float    Planes[6][4];
                uint32_t InstanceCount;
                uint32_t DrawCount;
                uint32_t CounterOffset;
                uint32_t HiZWidth;
                uint32_t HiZHeight;
                uint32_t HiZLevels;
                uint32_t Phase;              // 0 : 視錐台だけ / 1 : 前段 / 2 : 後段
                uint32_t ResetVisibility;    // 1 : 可視の記録が使えない (描画リストが変わった / 前のフレームでオクルージョンしていない)
                uint32_t AlphaDrawStart;     // 半透明の描画の先頭 (無ければ 0xFFFFFFFF)
                uint32_t DoubleSidedDrawStart;   // 両面の不透明の描画の先頭 (無ければ 0xFFFFFFFF)
                uint32_t CullingMask;        // v1.5 : 写すレイヤー (カメラの視点だけ。物の LayerMask と & して 0 なら外す)
                uint32_t ShadowView;         // v1.5 : 1 = 影の視点 (影を落とさない物を外す。レイヤーは見ない)。ST3 : | 2 = 影の LOD を使う視点
                float    MinCasterSize;      // ST3 (v7.7) : 影の視点で、包み球の直径がこれより小さい物を外す (0 = 外さない)
                float    Eye[3];             // v7.8 ST5 : カメラの位置 (塊の背向きの判定)
                uint32_t ConeCulling;        // v7.8 ST5 : 1 = 塊の背向きで省く (カメラの視点だけ)
            };
            // ST3 : 影の視点のカリングの統計を読み戻す数 (1 フレームでこれより多い影の視点は数えない)
            static constexpr uint32_t MAX_SHADOW_CULL_STATS = 32;
            static constexpr UINT64   SHADOW_STATS_READBACK_OFFSET = 64;   // Readback の [0, 64) はカメラの映った数 (v7.8 ST5 : 1 回目 [0, 24) / 後段 [32, 56)。三角形の数も)

            // フレームごとの DrawData と ExecuteIndirect の引数 (GPU が前のフレームで読んでいる間に書き換えないよう分ける)
            //   Staging : UPLOAD ヒープ。CPU が書き込む
            //   Gpu     : DEFAULT ヒープ (VRAM)。GPU はこちらを読む
            //             描画リストが変わった時だけ Staging からコピーする。
            //             (UPLOAD ヒープを直接読ませると、GPU が毎フレーム PCIe 越しにメインメモリを読むので遅い)
            //   並び : [DrawData × MAX_DRAWS][IndirectDrawCommand × MAX_DRAWS][CullInstance × MAX_DRAWS]
            //   Culled   : DEFAULT ヒープ (UAV)。GPU カリングの結果
            //              [DrawData × MAX_DRAWS][描画ごとの引数 × MAX_DRAWS][カウンター][詰めた引数 × MAX_DRAWS]
            //   Readback : 映った数を CPU で読む (プロファイラー用。FRAME_COUNT フレーム後に読む)
            struct DrawFrame
            {
                std::unique_ptr<RHI::DirectX12::ResourceBuffer> Staging;
                std::unique_ptr<RHI::DirectX12::ResourceBuffer> Gpu;
                std::unique_ptr<RHI::DirectX12::ResourceBuffer> Culled;
                std::unique_ptr<RHI::DirectX12::ResourceBuffer> Readback;
                bool                       CullRecorded = false;    // このフレームでカリングを記録したか (読み戻しの有無)
                uint32_t                   CullPhases   = 0;        // カリングを何回したか (2 = オクルージョンの前段と後段。読み戻しは 2 回分を足す)
                uint32_t                   ShadowCulls  = 0;        // ST3 : このフレームで読み戻しに写した影の視点のカリングの数
                uint32_t                   ShadowCullUses[MAX_SHADOW_CULL_STATS] = {};   // ST3 : そのカリングの結果で描いた影の視点の数 (全カスケードの箱は段の数)
                uint8_t*                   Cpu       = nullptr;     // Staging を Map したままのアドレス
                // 前回このフレームに書いた内容。描画リストが同じなら書き込みを省く
                std::vector<RHI::DrawItem> LastItems;
                // 描画の引数の CPU 側の控え (1 個ずつ描く時に使う。UPLOAD ヒープは CPU から読むと非常に遅いため)
                std::vector<D3D12_DRAW_INDEXED_ARGUMENTS> Args;
                uint32_t                   Written   = 0;           // 引数の数 (まとまりの間を埋める空の描画を含む)
                uint32_t                   GroupStart[GROUP_COUNT] = {};   // 描き方 (PSO) ごとの引数の先頭
                uint32_t                   GroupCount[GROUP_COUNT] = {};   // 描き方ごとの描画の数 (空の描画は含まない)
                uint32_t                   Instances = 0;           // 描くオブジェクトの数 (DrawData の数)
                uint64_t                   Triangles = 0;           // カメラで描く三角形 (影だけの形は含まない)
                uint32_t                   ShadowOnlyInstances = 0; // ST3 : 影だけの粗い形の DrawData の数 (Instances に含まれる)
                uint32_t                   ClusterExtraSlots = 0;   // v7.8 ST5 : 塊にしたカメラの形で増えた DrawData の数 (物の数 × (塊の数 - 1))
                uint32_t                   ClusterDraws = 0;        // v7.8 ST5 : 塊の引数の数 (カメラの形)
                uint64_t                   ClusterTriangles = 0;    // v7.8 ST5 : 塊にした物の三角形 (カメラの形)
                uint32_t                   SlotsUsed = 0;           // v8.3.3 : 使った DrawData の数 (塊で増えた分と、自分のシェーダーの物も含む)
                uint32_t                   SkippedInstances = 0;    // v8.3.3 : MAX_DRAWS に入りきらず描けなかった物の数
                bool                       CullLayout = false;      // ST3 : 書いた時に GPU カリングを使う前提だったか (違えば影だけの形を入れる / 捨てるが変わる)
                bool                       Instanced = false;       // インスタンシングでまとめて書いたか
                uint64_t                   Layout    = 0;           // 書いた時の Buffer::GetDrawLayoutVersion (ED5)
                bool                       Valid     = false;
                // 自分のシェーダー (SH2) の物 : まとめて描く道 (カリング / ExecuteIndirect) から外し、DrawCustom で 1 個ずつ描く
                //   DrawData は Instances の後ろに置く (頂点シェーダーは同じ DRAWID の読み方で読める。カリングは Instances までしか見ない)
                struct CustomDraw
                {
                    uint32_t Slot;         // DrawData の番号 (= StartInstanceLocation)
                    uint32_t IndexCount;
                    uint32_t FirstIndex;
                    uint32_t Material;
                    uint32_t Object;
                    ::DirectX::XMFLOAT4 Sphere;   // v7.2 : メッシュのローカルの境界球 (w < 0 = 無し = いつも描く)。視錐台のカリング用
                };
                std::vector<CustomDraw>    Custom;
                // パラメーターを置く UPLOAD のバッファ (DrawCustom が毎回書く。足りなくなったら大きく作り直す)
                std::unique_ptr<RHI::DirectX12::ResourceBuffer> CustomUpload;
                UINT64                     CustomUploadSize = 0;
                UINT64                     CustomUploadUsed = 0;    // このフレームで使った所まで (DrawCustom を 2 回呼ぶので続きに書く)
            };
            DrawFrame                                            _draws[FRAME_COUNT];
            // 描画番号バッファ (0, 1, 2, ... MAX_DRAWS-1)。インスタンス単位の入力 DRAWID として 1 回だけ設定する
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _drawIdBuffer;
            bool                                                 _useIndirectDraw = true;
            bool                                                 _useInstancing   = true;
            bool                                                 _useGpuCulling   = true;
            bool                                                 _useOcclusion    = true;

            // ---------- オクルージョンカリング (Hi-Z) ----------
            //   _hiZ : 深度の縮小ピラミッド。段 0 = 画面の半分 (切り上げ)、最後の段 = 1x1 を 1 本に詰めて並べる
            //          1 個だけ持つ (同じキューで順番に実行されるので、前のフレームのカリングが読み終わってから作り直される)
            //   深度バッファは SRV で直接読む (以前はバッファに写していた : _depthCopy)
            //   SRV のディスクリプタは Buffer のヒープに 1 個だけ確保し、深度バッファを作り直した時に書き直す
            static constexpr uint32_t MAX_HIZ_LEVELS = 16;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _hiZ;
            uint32_t                                             _depthWidth   = 0;
            uint32_t                                             _depthHeight  = 0;
            uint32_t                                             _depthSrvIndex = 0xFFFFFFFFu;   // ヒープの番号 (未確保なら 0xFFFFFFFF)
            bool                                                 _depthSrvDirty = true;          // 深度バッファを作り直した (SRV を書き直す)
            uint32_t                                             _hiZLevels = 0;
            uint32_t                                             _hiZMipWidth[MAX_HIZ_LEVELS]  = {};
            uint32_t                                             _hiZMipHeight[MAX_HIZ_LEVELS] = {};
            uint32_t                                             _hiZMipOffset[MAX_HIZ_LEVELS] = {};   // 要素 (float) の位置
            D3D12_RESOURCE_STATES                                _hiZState    = D3D12_RESOURCE_STATE_COMMON;   // このフレームでの _hiZ の状態
            // オブジェクト (DrawData の番号) ごとに「前のフレームで見えていたか」。後段が書き、次のフレームの前段が読む
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _visibility;
            D3D12_RESOURCE_STATES                                _visibilityState = D3D12_RESOURCE_STATE_COMMON;
            bool                                                 _visibilityValid = false;  // 前のフレームで後段まで行ったか
            bool                                                 _warnedTooManyDraws = false;

            // インスタンシングでまとめる時の作業用 (毎回確保し直さないようメンバーに持つ)
            struct MeshKey
            {
                uint32_t BaseVertex;
                uint32_t FirstIndex;
                uint32_t IndexCount;
                uint32_t Group;          // 描き方 (PSO)。同じメッシュでも描き方が違えば別の描画にする
                bool operator==(const MeshKey& o)const
                {
                    return BaseVertex == o.BaseVertex && FirstIndex == o.FirstIndex && IndexCount == o.IndexCount && Group == o.Group;
                }
            };
            struct MeshKeyHash
            {
                size_t operator()(const MeshKey& k)const
                {
                    uint64_t h = 14695981039346656037ull;
                    h = (h ^ k.BaseVertex) * 1099511628211ull;
                    h = (h ^ k.FirstIndex) * 1099511628211ull;
                    h = (h ^ k.IndexCount) * 1099511628211ull;
                    h = (h ^ k.Group)      * 1099511628211ull;
                    return static_cast<size_t>(h);
                }
            };
            // 1 回の描画 (インスタンスのまとまり)。DrawData の Start から Count 個を使う
            struct InstanceBatch
            {
                MeshKey  Key;
                uint32_t Count;      // = InstanceCount
                uint32_t Start;      // = StartInstanceLocation
                uint32_t Cursor;     // 書き込み中の位置
                uint32_t Draw;       // 引数の番号 (GPU カリングで使う)。塊のある物は 1 つ目の塊の引数 (塊 k は Draw + k)
                ::DirectX::XMFLOAT4 Sphere;   // メッシュの境界球
                const std::vector<RHI::MeshClusterDesc>* Clusters = nullptr;   // v7.8 ST5 : 塊 (無ければ nullptr)。DrawData は塊ごとに Count 個ずつ並ぶ
                uint32_t Slots() const { return Count * (Clusters ? static_cast<uint32_t>(Clusters->size()) : 1u); }
            };
            std::unordered_map<MeshKey, uint32_t, MeshKeyHash>   _openBatch;        // メッシュ → 書き込み中の _batches の番号
            std::vector<InstanceBatch>                           _batches;
            std::vector<uint32_t>                                _clusterOrder;     // v8.3.3 : 塊の枠を配る順 (_batches の番号)
            std::vector<uint32_t>                                _itemBatch;        // DrawItem ごとの _batches の番号
            std::vector<uint8_t>                                 _maskDraws;        // v2.8 : 描画の引数ごとに、アウトラインの物を含むか
            Pipeline*                                            _currentPipeline = nullptr;   // RenderStart で受け取ったもの (所有しない)

            // ---------- レンダーターゲット (C# の RenderTexture) ----------
            struct RenderTarget
            {
                Microsoft::WRL::ComPtr<ID3D12Resource> Resource;
                DXGI_FORMAT           Format      = DXGI_FORMAT_UNKNOWN;
                float                 Scale       = 1.0f;     // 画面に対する倍率 (0 なら FixedWidth / FixedHeight)
                uint32_t              FixedWidth  = 0;
                uint32_t              FixedHeight = 0;
                uint32_t              Width       = 0;
                uint32_t              Height      = 0;
                float                 Clear[4]    = {};
                uint32_t              SrvIndex    = 0xFFFFFFFFu;   // ヒープの番号 (テクスチャの番号 = SrvIndex - SRV_INDEX_TEXTURE_BEGIN)
                D3D12_RESOURCE_STATES State       = D3D12_RESOURCE_STATE_RENDER_TARGET;   // フレームをまたいで持ち越す
                bool                  Alive       = false;

                // MSAA (SampleCount > 1) : Resource は MSAA (描画先)、Resolved は 1 サンプルの写し (SRV はこちらを指す)
                //   描画先にした後で全画面のシェーダーが読む時に、ResolveSubresource で写す (ResolveDirty)
                uint32_t              SampleCount = 1;
                bool                  IsDepth     = false;   // 深度だけ (Depth32。DSV + SRV。RTV は無い)
                uint32_t              ArraySize   = 1;       // 深度の配列の枚数 (DSV は 1 枚ずつ、SRV は Texture2DArray)
                Microsoft::WRL::ComPtr<ID3D12Resource> Resolved;
                D3D12_RESOURCE_STATES ResolvedState = D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
                bool                  ResolveDirty  = false;
                std::wstring          Name;   // v1.10 P2 : SetRenderTargetName の名前 (空なら既定の名前)
                uint64_t              Bytes = 0;   // v1.12 P3 : GPU のメモリ (GetResourceAllocationInfo。MSAA の写しも含む)
            };
            std::vector<RenderTarget>                            _renderTargets;
            std::vector<uint32_t>                                _freeRenderTargets;
            std::unique_ptr<RHI::DirectX12::DescriptorHeap>      _targetRtvHeap;   // レンダーターゲットの RTV (MAX_RENDER_TARGETS 個)
            std::unique_ptr<RHI::DirectX12::DescriptorHeap>      _targetDsvHeap;   // 深度のレンダーターゲットの DSV (MAX_RENDER_TARGETS × MAX_DEPTH_SLICES 個。初めて作る時に用意)
            uint32_t                                             _boundDepthSlice = 0;   // 深度のレンダーターゲットの何枚目に描いているか
            static constexpr uint32_t                            SHADOW_UNION_VIEW = 0xFFFFFFF0u;   // _culledView : 全カスケードを囲む箱で数えた
            std::vector<RHI::DebugLineVertex>                    _debugLines;      // 確認用の線 (CPU 側の写し)
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _debugLineBuffer[FRAME_COUNT];   // UPLOAD (フレームごと。初めて使う時に作る)
            void drawDebugLines();
            // v2.2 : 確認用の塗りつぶしの三角形 (DrawDebugTriangles の命令で、今の描画先へ)
            std::vector<RHI::DebugLineVertex>                    _debugTriangles;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _debugTriangleBuffer[FRAME_COUNT];
            uint64_t                                             _debugTriangleCapacity[FRAME_COUNT] = {};   // バイト (足りなくなったら作り直す)
            bool                                                 _debugTrianglesDrawn = false;              // このフレームで写したか (2 回目は写さない)
            void drawDebugTriangles(const RHI::RenderCommand& command);

            // ---------- エディター (ED3) ----------
            uint32_t _renderWidth  = 0;   // シーンを描く大きさ (0 = 画面と同じ)
            uint32_t _renderHeight = 0;
            uint32_t _viewTarget   = 0xFFFFFFFFu;   // シーンを描くテクスチャ (_renderTargets の番号。BACK_BUFFER の代わり)
            std::vector<RHI::UIVertex>      _uiVertices;
            std::vector<uint16_t>           _uiIndices;
            std::vector<RHI::UIDrawCommand> _uiCommands;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer> _uiBuffer[FRAME_COUNT];   // UPLOAD (頂点 + インデックス。足りなければ作り直す)
            UINT64 _uiBufferSize[FRAME_COUNT] = {};
            // テクスチャの番号 → 実体 (v2.3 : 返せるように番号で引く。以前は vector で、終了まで返せなかった)
            std::unordered_map<uint32_t, std::unique_ptr<RHI::DirectX12::ResourceBuffer>> _uiTextures;
            // v2.3 : 返した UI のテクスチャ (このフレームの UI がまだ読むかもしれないので、RenderStart を FramesLeft 回通ってから解放)
            struct RetiredUITexture
            {
                std::unique_ptr<RHI::DirectX12::ResourceBuffer> Texture;
                Buffer*  Owner      = nullptr;   // SRV の持ち主 (所有しない)
                uint32_t SrvIndex   = 0;
                uint32_t FramesLeft = 0;
            };
            std::vector<RetiredUITexture> _retiredUITextures;
            void releaseRetiredUITextures();
            void drawUI();
            bool recreateSceneTargets();   // 深度 / Hi-Z / 画面に合わせるレンダーターゲットを今の大きさで作り直す
            uint32_t                                             _shadowMapTarget = RHI::RenderTargetHandle::INVALID;   // 影を読むシャドーマップ
            Buffer*                                              _shadowBuffer    = nullptr;   // SetShadowSettings の Buffer (所有しない)
            uint32_t                                             _localShadowMapTarget = RHI::RenderTargetHandle::INVALID;   // v2.2 : 点光源 / スポットライトの影
            // GPU カリングの結果 (Culled) が今どの視点のものか (カメラ 0 / 影 1〜。フレームの初めは無し)
            uint32_t                                             _culledView      = 0xFFFFFFFFu;
            bool                                                 _cullShadowView  = false;   // v1.5 : 今のカリングは影の視点 (影を落とさない物を外す)
            bool                                                 _cullShadowLod   = false;   // ST3 : 今の影の視点は影の LOD を使う
            bool                                                 _drawCullLayout  = false;   // ST3 : このフレームの描画リストは GPU カリングで描く (影だけの形を入れる)
            int32_t                                              _shadowCullSlot  = -1;      // ST3 : 今の Culled の結果の読み戻しの場所 (-1 = 無い)
            float                                                _cullMinCaster   = 0.0f;    // ST3 : 今の影の視点で外す小さな物の直径
            D3D12_RESOURCE_STATES                                _culledState     = D3D12_RESOURCE_STATE_COMMON;
            RHI::DirectX12::DescriptorHeapManager*               _heapManager = nullptr;   // SRV の置き場 (Buffer が持つ。所有しない)

            // 今の描画先 (SetRenderTargets で決まる。PSO の形式もここから選ぶ)
            uint32_t                                             _boundColors[RHI::MAX_PASS_COLOR_TARGETS] = {};
            DXGI_FORMAT                                          _boundFormats[RHI::MAX_PASS_COLOR_TARGETS] = {};
            D3D12_CPU_DESCRIPTOR_HANDLE                          _boundRtvs[RHI::MAX_PASS_COLOR_TARGETS] = {};
            uint32_t                                             _boundColorCount = 0;
            uint32_t                                             _boundDepth      = RHI::RenderTargetHandle::INVALID;
            D3D12_RESOURCE_STATES                                _depthState      = D3D12_RESOURCE_STATE_DEPTH_WRITE;
            uint32_t                                             _boundSamples    = 1;       // 描画先の MSAA のサンプル数 (PSO の選択に使う)
            uint32_t                                             _boundWidth      = 0;       // 描画先の大きさ (ビューポートを戻す時に使う)
            uint32_t                                             _boundHeight     = 0;
            bool                                                 _boundDepthMsaa  = false;   // SCENE_DEPTH として MSAA の深度を付けている

            // ---------- MSAA の深度 (シーンの深度と同じ大きさ。MSAA の描画先に SCENE_DEPTH を付けた時に使う) ----------
            //   Hi-Z / SSAO / ディファードは 1 サンプルの深度 (_depthBuffer) を読むので、読む前に解決する
            //   (PSResolveDepth。サンプルの一番奥を _depthBuffer へ書く)
            Microsoft::WRL::ComPtr<ID3D12Resource>               _msaaDepth;
            uint32_t                                             _msaaDepthSamples  = 0;     // 0 = 未作成 (リサイズで作り直す)
            D3D12_RESOURCE_STATES                                _msaaDepthState    = D3D12_RESOURCE_STATE_DEPTH_WRITE;
            uint32_t                                             _msaaDepthSrvIndex = 0xFFFFFFFFu;
            bool                                                 _msaaDepthSrvDirty = true;
            bool                                                 _msaaDepthDirty    = false; // _depthBuffer より新しい (解決が要る)
            bool                                                 _sceneDepthReadThisFrame = false;   // 全画面のシェーダーが SCENE_DEPTH を読んだ
            bool                                                 _sceneDepthReadLastFrame = false;   // (Hi-Z を MSAA の深度から直接作るかの判断に使う)
            uint32_t                                             _maxSampleCount    = 1;

            // このフレームのシーン (PrepareScene で決まり、DrawScene が使う)
            struct SceneState
            {
                D3D12_GPU_VIRTUAL_ADDRESS ObjectData    = 0;
                bool                      Valid         = false;
                bool                      Reused        = false;   // DrawData を前回から使い回したか
                bool                      Indirect      = false;
                bool                      Culling       = false;
                bool                      Occlusion     = false;   // オクルージョンカリングできるか
                bool                      Culled        = false;   // このフレームでカリングを済ませたか (半透明はその結果を使う)
                bool                      OcclusionDone = false;   // 2 段階のオクルージョンを行ったか
            };
            SceneState                                           _scene;

            void setRenderTargets(const RHI::RenderCommand& command);
            void drawScene(Buffer* buffer, uint32_t scenePass, uint32_t queue, uint32_t view);
            void ensureShadowReadable();   // シャドーマップをピクセルシェーダーが読める状態へ (カメラの描画 / 全画面の前)
            void drawFullscreen(Buffer* buffer, const RHI::RenderCommand& command);
            void uploadPassData();   // v2.5 : SetPassData の値をこのフレームの UPLOAD へ (ExecuteRenderCommands の頭)
            template <class SetPso> void drawOutlineMask(DrawFrame& frame, Buffer* buffer, SetPso&& setPso);   // v2.8 : アウトラインの物を含む描画だけ
            bool createRenderTargetResource(RenderTarget& target, uint32_t index);
            bool ensureDepthSrv(Buffer* buffer);
            void transitionDepth(D3D12_RESOURCE_STATES after);

            // MSAA
            uint32_t supportedSampleCount(DXGI_FORMAT format, uint32_t requested) const;   // requested 以下で使える一番大きい数
            bool ensureMsaaDepth(uint32_t samples);
            void transitionMsaaDepth(D3D12_RESOURCE_STATES after);
            void resolveSceneDepth(Buffer* buffer);    // MSAA の深度 → _depthBuffer (描画先とビューポートは元に戻す)
            bool ensureMsaaDepthSrv(Buffer* buffer);   // MSAA の深度の SRV (解決 / Hi-Z が読む)
            bool hiZFromMsaa() const;                  // Hi-Z を MSAA の深度から直接作るか
            // Hi-Z を MSAA の深度から直接作るサンプル数の上限。8x では先に解決する方が速かった
            // (RTX 2070 / 1280x720 / SSAO なし : 2x 0.285 → 0.265 / 4x 0.309 → 0.294 / 8x 0.369 → 0.413 ms)
            static constexpr uint32_t HIZ_FROM_MSAA_MAX_SAMPLES = 4;
            void resolveTarget(RenderTarget& target);  // MSAA の色 → Resolved
            D3D12_CPU_DESCRIPTOR_HANDLE boundDsv() const;

            // DrawData と引数をこのフレームの領域に書いて VRAM へコピーする。戻り値 = 前回の内容を使い回したか
            bool updateDraws(DrawFrame& frame, Buffer* buffer, const RHI::DrawItem* items, uint32_t count);

            // DrawItem をまとまり (同じメッシュ・同じ描き方を最大 batchSize 個) に分けて、DrawData と引数を書く。戻り値 = 書いた DrawData の数
            // インスタンシングしない時は batchSize = 1 (以前は別の関数 writeDrawsDirect だった)
            void     reserveClusterSlots(uint32_t customCount);   // v8.3.3 : 塊に使える枠を配る (_batches を直す)
            uint32_t writeDraws(DrawFrame& frame, Buffer* buffer, const RHI::DrawItem* items, uint32_t count, uint32_t batchSize);

            // GPU カリングを記録する (Culled に映ったものだけの DrawData と引数ができる)
            //   phase : 0 = 視錐台だけ / 1 = オクルージョンの前段 / 2 = 後段 (Hi-Z を作った後)
            // planes : 視錐台 (視点ごと) / stats : 映った数をプロファイラー用に読み戻すか (カメラだけ)
            void recordCulling(DrawFrame& frame, Buffer* buffer, D3D12_GPU_VIRTUAL_ADDRESS objectData, uint32_t phase, bool resetVisibility,
                               const ::DirectX::XMFLOAT4* planes, bool stats);

            // オクルージョンカリング : 深度の写しと Hi-Z を作る (リサイズ時) / 前段の深度から Hi-Z を作る (毎フレーム)
            bool createHiZ(uint32_t width, uint32_t height);
            void buildHiZ(Buffer* buffer);
            void transitionHiZ(D3D12_RESOURCE_STATES after);
            void     warnTooManyDraws(uint32_t skipped);

            // ---------- GPU パーティクル (CommandContext_Particles.cpp) ----------
            //   _particleData    : パーティクル本体 [2][容量] (64byte。シェーダーの struct Particle)。毎フレーム 入力 / 出力 を入れ替え、
            //                      生き残りを出力の先頭から詰めて書く (以前は本体 1 本 + 空きの番号の列 + (キー, 番号) の列 2 本)
            //   _particleKeys    : 生き残った物の (奥行きのキー, 出力の位置) [容量]。ソートしない時は描画がこれを読む
            //   _particleSorted  : _particleKeys を奥から順に並べた物 [容量]。ソートした時は描画がこれを読む
            //   _particleCounters: 数 (生存数 / 空きの数 / 出した数 ...)。Atomic で数えるので UAV のまま
            //   _particleArgs    : 更新の DispatchIndirect と 描画の ExecuteIndirect の引数 (GPU が書く)
            //   _particleEmitters: エミッター (UPLOAD からフレームごとに写す)
            struct ParticleBuffer
            {
                std::unique_ptr<RHI::DirectX12::ResourceBuffer> Resource;
                D3D12_RESOURCE_STATES                           State = D3D12_RESOURCE_STATE_COMMON;
            };
            ParticleBuffer                                       _particleData[2];
            ParticleBuffer                                       _particleKeys;
            ParticleBuffer                                       _particleSorted;
            ParticleBuffer                                       _particleDrawData;        // 描画用 32byte [容量] (更新が書き、頂点シェーダーが読む)
            ParticleBuffer                                       _particleCounters;
            ParticleBuffer                                       _particleArgs;
            ParticleBuffer                                       _particleEmitters;
            ParticleBuffer                                       _particleSortBins;        // 計数ソートの区間 [PARTICLE_SORT_BUCKETS]
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _particleEmitterUpload;   // [FRAME_COUNT][MAX_PARTICLE_EMITTERS] (UPLOAD。Map したまま)
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _particleReadback;        // [FRAME_COUNT][数 16 個] (READBACK)
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _particleQuadIndices;     // 四角のインデックス 0,1,2,0,2,3 (uint16。UPLOAD。12byte だけなので写さない)
            std::vector<RHI::ParticleEmitterData>                _particleEmitterData;     // SetParticleEmitters の写し (UpdateParticles で送る)
            RHI::ParticleFrameSettings                           _particleSettings;
            RHI::ParticleStats                                   _particleStats;
            uint32_t                                             _particleCapacity      = 0;
            uint32_t                                             _particleSpawnRequested = 0;     // このフレームに出す数の合計 (CPU が頼んだ数)
            uint32_t                                             _particleSpawnHistory[FRAME_COUNT] = {};   // フレームごとの出す数 (ソートの数の上限を出すため)
            uint32_t                                             _particleAliveRead     = 0xFFFFFFFFu;    // 読み戻した生存数 (FRAME_COUNT フレーム前。不明なら 0xFFFFFFFF)
            uint32_t                                             _particleInput         = 0;      // 入力のパーティクル本体 (0 / 1)。最後の更新の出力 = 次の入力 = 描く物
            bool                                                 _particleDrawSorted    = false;  // 描く列 : true = _particleSorted / false = _particleKeys
            bool                                                 _particleHasAlpha      = false;  // 半透明のエミッターがある (ソートが要る)
            uint32_t                                             _particleFrameSeed     = 0;
            bool                                                 _particleNeedInit      = false;  // バッファを作った後 (空きリストを作る)
            bool                                                 _particleUpdated       = false;  // このフレームで UpdateParticles をしたか
            bool                                                 _particleDrawn         = false;  // このフレームで DrawParticles をしたか
            bool                                                 _particleEverUpdated   = false;  // 描く物がある (一度でも更新した)
            bool                                                 _particleReadbackRecorded[FRAME_COUNT] = {};
            bool                                                 _particleTimed[FRAME_COUNT] = {};   // このフレームでパーティクルのタイムスタンプを書いたか

            bool createParticleBuffers(uint32_t capacity);
            void releaseParticleBuffers();
            void transitionParticle(ParticleBuffer& buffer, D3D12_RESOURCE_STATES after, D3D12_RESOURCE_BARRIER* barriers, UINT& count);
            void readParticleResults();                 // RenderStart : FRAME_COUNT フレーム前の生存数 / GPU 時間を読む
            void updateParticles(Buffer* buffer);       // 命令 UpdateParticles
            void sortParticles(uint32_t upperBound);    // 出力の生存リストを、入力のリストへ写しながら奥行きで並べる (UpdateParticles の中)
            // v5.1 VX1 : 並べる命令を積む (GPU パーティクル / VFX の粒で共通。vfx = VFX のカーネルを使う)
            void recordParticleSort(bool vfx, uint32_t capacity, uint32_t upperBound);
            void drawParticles(Buffer* buffer);         // 命令 DrawParticles

            // ---------- v5.1 VX1 : VFX の粒 (CommandContext_Vfx.cpp) ----------
            //   バッファの役目は GPU パーティクルと同じ (粒 80byte = 16byte × 5 枚 / 描画用 48byte)
            //   _vfxLut     : 曲線 / グラデーションの表 [行 × 128 点] (float4)。変わった時だけ UPLOAD → DEFAULT へ写す
            //   _vfxAlive   : エミッターごとの生きている数 [MAX_VFX_EMITTERS] (読み戻して C# の VisualEffect.AliveCount)
            ParticleBuffer                                       _vfxData[2];
            ParticleBuffer                                       _vfxKeys;
            ParticleBuffer                                       _vfxSorted;
            ParticleBuffer                                       _vfxDrawData;
            ParticleBuffer                                       _vfxCounters;
            ParticleBuffer                                       _vfxArgs;
            ParticleBuffer                                       _vfxEmitters;
            ParticleBuffer                                       _vfxSortBins;
            ParticleBuffer                                       _vfxAlive;
            ParticleBuffer                                       _vfxLut;
            ParticleBuffer                                       _vfxRibbon;           // v5.3 VX3 : Ribbon の点 [MAX_VFX_RIBBON_SLOTS] (48byte。vfxSim.shader の storeRibbon)
            ParticleBuffer                                       _vfxMeshList;         // v5.3 VX3 : 描く Mesh の粒 [MAX_VFX_MESH_PARTICLES] (uint2)
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxMeshArgsUpload;   // v5.3 VX3 : [FRAME_COUNT][Mesh の描画の引数 20byte × MAX_VFX_MESHES] (UPLOAD)
            RHI::VfxMeshRange                                    _vfxMeshes[RHI::MAX_VFX_MESHES] = {};
            uint32_t                                             _vfxMeshCount       = 0;
            uint32_t                                             _vfxRibbonStamp     = 0;      // v5.3 VX3 : UpdateVfx の回数 (Ribbon の点の古さを見分ける)
            bool                                                 _vfxHasMesh         = false;  // Mesh の粒のエミッターがある
            // v5.4 VX4 : 自分のシェーダーの粒 (スロットごとの CreateCustomShader の番号とパラメーター)。パラメーターは [FRAME_COUNT][スロット][float4 × 64] (UPLOAD)
            uint32_t                                             _vfxShaderIds[RHI::MAX_VFX_SHADERS] = {};
            bool _vfxHasCustomShader() const { for (uint32_t id : _vfxShaderIds) if (id != 0) return true; return false; }
            uint32_t                                             _vfxShaderParamCount[RHI::MAX_VFX_SHADERS] = {};
            std::vector<float>                                   _vfxShaderParams;     // [スロット][float4 × 64]
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxShaderUpload;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxEmitterUpload;    // [FRAME_COUNT][MAX_VFX_EMITTERS] (UPLOAD。Map したまま)
            // v5.5 VX5 : 自分のモジュール
            //   _vfxAttr   : 粒ごとの自分の値 [容量 × 32byte] × 2 (粒と同じく入力 / 出力を入れ替える。初めて使う時に作る)
            //   _vfxPoints : 点の表 (float4。変わった時だけ UPLOAD → DEFAULT)
            //   _vfxCustomUpload : エミッターごとの値 [FRAME_COUNT][MAX_VFX_CUSTOM_EMITTERS × 8 × float4] (UPLOAD のまま t3 に付ける)
            ParticleBuffer                                       _vfxAttr[2];
            ParticleBuffer                                       _vfxPoints;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxPointsUpload;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxCustomUpload;
            std::vector<float>                                   _vfxPointsData;
            std::vector<float>                                   _vfxCustomParams;
            uint32_t                                             _vfxPointsCapacity  = 0;      // float4 の数
            uint32_t                                             _vfxPointsPending   = 0;
            uint32_t                                             _vfxKernelIds[RHI::MAX_VFX_KERNELS] = {};
            // v5.6 VX6 : 当たりと力
            //   _vfxWorldUpload : [FRAME_COUNT][MAX_VFX_WORLD_VECTORS × float4] (UPLOAD のまま t5 に付ける)
            //   _vfxVolumes     : 体積の中身 (uint2。変わった時だけ UPLOAD → DEFAULT)
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxWorldUpload;
            std::vector<float>                                   _vfxWorldData;
            ParticleBuffer                                       _vfxVolumes;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxVolumesUpload;
            std::vector<uint32_t>                                _vfxVolumesData;
            uint32_t                                             _vfxVolumesCapacity = 0;      // uint2 の数
            uint32_t                                             _vfxVolumesPending  = 0;
            // v5.7 VX7 : イベント
            //   _vfxEvents          : [MAX_VFX_EVENTS + MAX_VFX_CPU_EVENTS] × 32byte (u13)
            //   _vfxEventReadback   : [FRAME_COUNT][MAX_VFX_CPU_EVENTS × 32byte] (READBACK)
            //   _vfxSeekUpload      : [FRAME_COUNT][MAX_VFX_SEEK_ENTRIES] (UPLOAD。初めて Seek する時に作る)
            ParticleBuffer                                       _vfxEvents;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxEventReadback;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxSeekUpload;
            std::vector<RHI::VfxEventRecord>                     _vfxEventsRead;
            RHI::VfxEventStats                                   _vfxEventStats;
            std::vector<uint32_t>                                _vfxSeekSlots;
            std::vector<RHI::VfxEmitterData>                     _vfxSeekData;
            uint32_t                                             _vfxSeekSteps       = 0;
            float                                                _vfxSeekDeltaTime   = 0.0f;
            bool                                                 _vfxHasEvents       = false;  // 子のエミッターのリンクがある
            bool                                                 _vfxHasNotify       = false;  // CPU へ送るイベントがある
            bool                                                 _vfxHasBounds       = false;  // v5.8 VX8 : 範囲を測るエミッターがある
            bool                                                 _vfxReadbackBounds[FRAME_COUNT] = {};
            std::vector<float>                                   _vfxBoundsRead;       // v5.8 VX8 : 読み戻した範囲 (エミッター × 6)
            bool                                                 _vfxEventReadbackRecorded[FRAME_COUNT] = {};
            uint32_t                                             _vfxCustomFlags     = 0;
            uint32_t                                             _vfxCustomParamCount = 0;     // float4
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxLutUpload;        // [FRAME_COUNT][LUT の容量の行] (UPLOAD。Map したまま)
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxReadback;         // [FRAME_COUNT][数 + エミッターごとの数] (READBACK)
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>      _vfxQuadIndices;
            std::vector<RHI::VfxEmitterData>                     _vfxEmitterData;
            std::vector<float>                                   _vfxLutData;          // SetVfxLut の写し (行 × 128 × 4)
            std::vector<uint32_t>                                _vfxAliveRead;        // 読み戻したエミッターごとの数
            RHI::VfxFrameSettings                                _vfxSettings;
            RHI::VfxPreviewView                                  _vfxPreview;          // v5.2 : VFX Editor のプレビューの窓
            RHI::VfxStats                                        _vfxStats;
            uint32_t                                             _vfxCapacity        = 0;
            uint32_t                                             _vfxLutCapacity     = 0;      // 行
            uint32_t                                             _vfxLutRows         = 0;
            uint32_t                                             _vfxLutPending      = 0;      // まだ GPU へ写していない (1 = 写す)
            uint32_t                                             _vfxSpawnRequested  = 0;
            uint32_t                                             _vfxSpawnHistory[FRAME_COUNT] = {};
            uint32_t                                             _vfxAliveCountRead  = 0xFFFFFFFFu;
            uint32_t                                             _vfxInput           = 0;
            uint32_t                                             _vfxFrameNumber     = 0;      // SetVfxEmitters の回数
            uint32_t                                             _vfxReadbackFrame[FRAME_COUNT] = {};
            uint32_t                                             _vfxReadbackEmitters[FRAME_COUNT] = {};
            bool                                                 _vfxDrawSorted      = false;
            bool                                                 _vfxHasAlpha        = false;
            bool                                                 _vfxNeedInit        = false;
            bool                                                 _vfxUpdated         = false;
            bool                                                 _vfxEverUpdated     = false;
            bool                                                 _vfxReadbackRecorded[FRAME_COUNT] = {};

            bool createVfxBuffers(uint32_t capacity);
            void releaseVfxBuffers();
            bool ensureVfxLutCapacity(uint32_t rows);
            bool ensureVfxPointsCapacity(uint32_t count);   // v5.5 VX5
            bool ensureVfxAttributes();                     // v5.5 VX5
            bool ensureVfxVolumesCapacity(uint32_t count);  // v5.6 VX6
            void readVfxResults();                      // RenderStart : FRAME_COUNT フレーム前の数を読む
            void updateVfx(Buffer* buffer);             // 命令 UpdateVfx
            void drawVfx(Buffer* buffer);               // 命令 DrawVfx
            // v5.2 : 描く一覧を ExecuteIndirect (preview = プレビューの粒だけ / debugMode 1 = 重なりの熱の色)
            // v5.4 VX4 : distortSource != 0xFFFFFFFF なら歪みの粒だけ (その画面の写しを読む)
            void drawVfxList(Buffer* buffer, uint32_t depthTexture, float depthScale, bool preview, uint32_t debugMode, bool meshes = true,
                             uint32_t distortSource = 0xFFFFFFFFu);
            void drawVfxDistortion(Buffer* buffer, uint32_t source);   // v5.4 VX4 : 命令 DrawVfxDistortion
            uint32_t vfxDepthForDraw(Buffer* buffer);                   // シーンの深度を読める様にして番号を返す (無ければ 0xFFFFFFFF)
            void drawVfxCustom(Buffer* buffer, const uint32_t* constants, ParticleBuffer& drawList);   // v5.4 VX4 : 自分のシェーダーの粒
            // v5.3 VX3 : Mesh の粒 (depthFormat = 付けている深度の形式。UNKNOWN ならシェーダーで深度と比べる) / Ribbon の帯
            void drawVfxMeshes(Buffer* buffer, const uint32_t* constants, DXGI_FORMAT depthFormat);
            void drawVfxRibbons(Buffer* buffer, const uint32_t* constants, ID3D12PipelineState* pso);
            void drawVfxPreview(Buffer* buffer, uint32_t view, uint8_t* mapped, D3D12_GPU_VIRTUAL_ADDRESS address);   // DrawPreview の中
            void drawCustom(Buffer* buffer, uint32_t queue, float time, bool readDepth);   // 命令 DrawCustom (SH2。readDepth : SH3)
            void drawCustomOutlines(Buffer* buffer, float time, const std::vector<uint32_t>& worldBase, DXGI_FORMAT dsvFormat);   // v7.3 (TS4) : @outline
            bool customVisible(Buffer* buffer, const DrawFrame::CustomDraw& draw, const ::DirectX::XMFLOAT4* planes)const;   // v7.2 : 視錐台の中か
            std::vector<uint32_t>                                _customOrder;      // DrawCustom の作業用 (描く順)
            std::vector<int64_t>                                 _customParamBase;  // DrawCustom の作業用 (マテリアル → パラメーターの先頭)
            uint32_t                                             _customOutlineCount = 0;   // v7.3 (TS4)
            uint32_t                                             _customDrawCount = 0;   // このフレームで自分のシェーダーで描いた数 (確認用)
        public:
            uint32_t GetCustomDrawCount()const { return _customDrawCount; }
            uint32_t GetCustomOutlineCount()const { return _customOutlineCount; }   // v7.3 : このフレームで描いた輪郭線 (@outline) の数
            // AN4 : 前のフレームで曲げた物と頂点の数
            uint32_t GetSkinnedInstances()const { return _skinnedInstances; }
            uint32_t GetSkinnedVertices()const { return _skinnedVertices; }
            float    GetSkinGpuMs()const { return _skinGpuMs; }   // FRAME_COUNT フレーム前の GPU スキニングの時間 (曲げなかったフレームは 0)

            // ---------- v1.10 P2 : 描画パス (BeginPass / EndPass。CommandContext_Passes.cpp) ----------
            uint32_t    RegisterPassName(const char* name);
            const char* GetPassName(uint32_t id)const;
            void        SetPassTimingEnabled(bool enabled) { _passTimingEnabled = enabled; }
            uint32_t    GetPassTimings(RHI::PassTiming* out, uint32_t capacity)const;
            void        SetRenderTargetName(RHI::RenderTargetHandle handle, const char* name);
            // v2.5 : 全画面のパスが読む値の塊 (次の ExecuteRenderCommands でこのフレームの UPLOAD に写し、t5 で読ませる)
            void        SetPassData(const float* data, uint32_t float4Count);

            // ---------- v1.12 P3 : Render Graph Viewer (CommandContext_Passes.cpp) ----------
            void     SetRenderGraphCapture(bool enabled) { _graphCapture = enabled; }
            bool     GetRenderGraph(RHI::RenderGraphPass* passes, uint32_t passCapacity, uint32_t* passCount,
                                    RHI::RenderGraphResource* resources, uint32_t resourceCapacity, uint32_t* resourceCount,
                                    RHI::RenderGraphAccess* accesses, uint32_t accessCapacity, uint32_t* accessCount)const;
            uint32_t GetRenderTargetName(RHI::RenderTargetHandle handle, char* out, uint32_t size)const;
            void     SetDebugReadTarget(RHI::RenderTargetHandle handle) { _debugReadTarget = handle.Index; }
            // ---------- v7.9 L2D2 : 外の描画 (DrawExternal) ----------
            uint32_t RegisterExternalDraw(RHI::ExternalDrawCallback callback, void* user);
            void     UnregisterExternalDraw(uint32_t id);
            uint32_t GetExternalDrawCount()const { return _lastExternalDrawCount; }
            // 遷移バリアを作った時に呼ばれる (記録している時だけ。makeTransitionBarrier から)
            void     RecordGraphBarrier(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after);
            // 記録中の CommandContext (記録していない時は nullptr。描画は 1 つのスレッドだけで行う)
            static CommandContext* s_graphSink;

            // ---------- v1.13 P4 : Frame Debugger (CommandContext_FrameDebug.cpp) ----------
            void SetFrameDebugger(const RHI::FrameDebugSettings& settings) { _fdSettings = settings; }
            bool GetFrameDebugEvents(RHI::FrameDebugEvent* events, uint32_t eventCapacity, uint32_t* eventCount,
                                     RHI::RenderGraphPass* passes, uint32_t passCapacity, uint32_t* passCount,
                                     RHI::FrameDebugResult* result)const;
        private:
            void fdStartFrame(Buffer* buffer);            // ExecuteRenderCommands の頭
            bool fdSkipping()const { return _fdActive && (_fdStopHit || _fdStopped); }   // 止めたので残りは描かない
            // イベントを 1 つ数える。戻り値 = 実行してよいか (止めた後なら false)。止める番号ならこのイベントの後で写す
            bool fdEvent(RHI::FrameDebugEvent& e);
            void fdFillTargets(RHI::FrameDebugEvent& e)const;   // 今の描画先を入れる
            void fdAfterCommand(Buffer* buffer);          // 命令の後 : 止める番号を越えたら描画先を写す
            void fdCapture(Buffer* buffer);
            void fdFinishFrame();                         // ExecuteRenderCommands の終わり : 結果を C# が読めるように
            void fdBuildArgObjects(const DrawFrame& frame);   // 描画の引数の番号 → 最初の DrawItem (物 / マテリアル)

            RHI::FrameDebugSettings            _fdSettings;
            bool                               _fdActive  = false;   // このフレームで動かしている
            bool                               _fdStopHit = false;   // 止めるイベントを描いた (この命令の後で写す)
            bool                               _fdStopped = false;   // 写した。残りの命令は飛ばす
            std::vector<RHI::FrameDebugEvent>  _fdEvents;
            std::vector<std::pair<uint32_t, uint32_t>> _fdArgObjects;   // 引数の番号 → (Object, Material)
            std::vector<RHI::FrameDebugEvent>  _fdLastEvents;
            std::vector<RHI::RenderGraphPass>  _fdLastPasses;
            RHI::FrameDebugResult              _fdResult;
            RHI::FrameDebugResult              _fdLastResult;
            bool                               _fdHasLast = false;
        private:
            // 今のパスにリソースの使い方を足す (同じパス・同じリソースはまとめる)。記録していない時は何もしない
            void graphAccess(uint32_t resourceId, uint32_t kind);
            void graphBoundWrite(bool depthWrite);   // 今の描画先 (色 / 深度) に描いた
            void graphShadowRead();                  // 影のシャドーマップを読む (命令には書いていない)
            void finishGraphFrame();                 // ExecuteRenderCommands の終わり : 記録を写して C# が読めるようにする
            void prepareDebugReadTarget();           // UI の前 : 見るレンダーターゲットを読める状態に

            bool                               _graphCapture   = false;
            bool                               _graphRecording = false;   // このフレームを記録中
            std::vector<RHI::RenderGraphAccess> _graphAccesses;           // 記録中のフレーム
            std::vector<std::pair<ID3D12Resource*, uint32_t>> _graphResourceMap;   // リソース → Id (下位 31 bit) + 写しの印 (最上位 bit)
            std::vector<uint32_t>              _graphTextureInputs;        // このフレームで読んだ普通のテクスチャ (TEXTURE_INPUT | n)
            // 最後に記録したフレーム (C# が読む)
            std::vector<RHI::RenderGraphPass>     _graphLastPasses;
            std::vector<RHI::RenderGraphResource> _graphLastResources;
            std::vector<RHI::RenderGraphAccess>   _graphLastAccesses;
            bool                               _graphHasLast  = false;
            uint32_t                           _debugReadTarget = 0xFFFFFFFFu;
            uint32_t                           _debugLinesPassName = 0xFFFFFFFFu;
        private:
            void beginPass(uint32_t nameId);   // PIX のイベント + (計る時は) GPU のタイムスタンプ + CPU の時刻
            void endPass();
            void closeOpenPasses();            // 閉じ忘れを閉じる (ExecuteRenderCommands の終わり)
            void startPassFrame();             // ExecuteRenderCommands の頭 : このフレームの記録を始める
            void collectPassResults();         // RenderStart (GPU の完了待ちの後) : FRAME_COUNT フレーム前の時間を読む
            void resolvePassTimestamps();      // RenderEnd : このフレームのパスのタイムスタンプを読み戻し用バッファへ
            void applyRenderTargetName(uint32_t index);   // 名前を D3D12 のリソースに付ける (作り直した後も)

            struct PassRecord
            {
                uint32_t NameId    = 0;
                uint32_t Depth     = 0;
                uint32_t Parent    = 0xFFFFFFFFu;   // v1.12 P3 : 親のパス (_passRecords の番号)
                uint32_t Timestamp = 0xFFFFFFFFu;   // 始めのタイムスタンプの番号 (終わり = +1)。計らない時は 0xFFFFFFFF
                double   CpuMs     = 0.0;
                std::chrono::steady_clock::time_point Start;
            };
            std::vector<PassRecord>            _passRecords[FRAME_COUNT];   // フレームごと (GPU の値は FRAME_COUNT フレーム後に読む)
            uint32_t                           _passTimestampsUsed[FRAME_COUNT] = {};
            bool                               _passTimed[FRAME_COUNT] = {};
            std::vector<uint32_t>              _passStack;                  // 開いているパス (_passRecords の番号)
            bool                               _passTimingEnabled = false;
            std::vector<RHI::PassTiming>       _passResults;                // 最後に読めたフレームの結果
            std::vector<UINT64>                _passTicks;                  // 読む時の作業用
            std::vector<std::string>           _passNames;
            std::vector<std::wstring>          _passNamesWide;              // PIX のイベント用 (UTF-16)
            std::unordered_map<std::string, uint32_t> _passNameIds;
            uint32_t                           _uiPassName   = 0xFFFFFFFFu; // C++ の中のパス (UI / スキニング)
            uint32_t                           _skinPassName = 0xFFFFFFFFu;
            uint32_t                           _outlinePassName = 0xFFFFFFFFu;   // v7.3 : 「Outline (custom)」
        private:
            void recordSkinning(Buffer* buffer, ID3D12GraphicsCommandList* cmdList, D3D12_RESOURCE_STATES vertexState);   // 描画の前に、姿勢が変わった物を曲げる
            // 確認用の読み戻し (フレームの頭で写す)
            RHI::VertexRange                                _skinReadbackRequest;
            uint32_t                                        _skinReadbackCount = 0;   // 写した数 (読める数)
            std::unique_ptr<RHI::DirectX12::ResourceBuffer> _skinReadback;
            UINT64                                          _skinReadbackSize = 0;
        public:
            void     RequestSkinReadback(RHI::VertexRange range) { _skinReadbackRequest = range; }
            uint32_t ReadSkinReadback(RHI::Vertex* outVertices, uint32_t maxCount);
        private:
            uint32_t _skinnedInstances = 0;
            bool     _skinBarrierThisFrame = false;   // このフレームでメガ頂点バッファに明示的なバリアを張ったか
            UINT64   _skinBarrierFence     = 0;       // 明示的なバリアを張った最後のフレームのフェンス値 (COPY の送信前に待つ)
            uint32_t _skinnedVertices  = 0;
            bool     _skinTimed[FRAME_COUNT] = {};   // そのフレームで GPU スキニングの時間を計ったか
            float    _skinGpuMs        = 0.0f;
        public:
            // ---------- プレビューの窓 (AN5) ----------
            void     SetPreviewItems(uint32_t view, const RHI::DrawItem* items, uint32_t count);
            void     SetPreviewFrame(uint32_t view, const RHI::PreviewFrame& frame, const RHI::DebugLineVertex* lines, uint32_t lineVertexCount,
                                     uint32_t depthLineVertexCount);
            uint32_t GetRenderTargetTexture(uint32_t target)const;   // UI のテクスチャの番号 (無ければ 0xFFFFFFFF)
            uint32_t GetPreviewDrawCount()const { return _previewDrawCount; }   // 前のフレームでプレビューに描いた数 (確認用)
        private:
            struct PreviewView
            {
                std::vector<RHI::DrawItem>        Items;
                RHI::PreviewFrame                 Frame;
                std::vector<RHI::DebugLineVertex> Lines;
                uint32_t                          DepthLines = 0;   // Lines の先頭から何頂点が深度で隠れる線か
                bool                              HasFrame   = false;
            };
            PreviewView _previews[RHI::MAX_PREVIEW_VIEWS];
            // フレームごとの UPLOAD (窓ごとの定数 + 線)。足りなくなったら大きく作り直し、古い物はそのフレームの GPU が終わるまで残す
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>              _previewUpload[FRAME_COUNT];
            UINT64                                                       _previewUploadSize[FRAME_COUNT] = {};
            UINT64                                                       _previewUploadUsed = 0;
            // v2.5 : 全画面のパスの値の塊 (SetPassData)。CPU の控え → フレームの頭でこのフレームの UPLOAD へ写す
            std::vector<float>                                           _passData;
            std::unique_ptr<RHI::DirectX12::ResourceBuffer>              _passUpload[FRAME_COUNT];
            UINT64                                                       _passUploadSize[FRAME_COUNT] = {};
            bool                                                         _passDataReady = false;   // このフレームに値の塊があるか
            std::vector<std::unique_ptr<RHI::DirectX12::ResourceBuffer>> _previewRetired[FRAME_COUNT];
            std::vector<uint32_t>      _uiReadTargets;             // このフレームで描いて、UI が読む描画先 (最後に PIXEL_SHADER_RESOURCE へ)
            D3D12_GPU_VIRTUAL_ADDRESS  _frameConstantsAddress = 0; // カメラのフレームの定数 (プレビューの後に b0 を戻す)
            D3D12_GPU_VIRTUAL_ADDRESS  _materialAddress       = 0; // このフレームのマテリアル
            uint32_t                   _previewDrawCount      = 0;
            bool                       _previewWarned         = false;
            void drawPreview(Buffer* buffer, uint32_t view);
            // v7.9 L2D2 : 外の描画
            struct ExternalDraw { RHI::ExternalDrawCallback Callback = nullptr; void* User = nullptr; };
            std::vector<ExternalDraw>  _externalDraws;               // 番号 - 1 の位置 (消した所は Callback = nullptr)
            uint32_t                   _externalDrawCount     = 0;   // このフレームで呼んだ数
            uint32_t                   _lastExternalDrawCount = 0;   // 最後のフレームの数 (GetExternalDrawCount)
            uint64_t                   _frameSerial           = 0;   // RenderStart ごとに 1 増える
            D3D12_GPU_VIRTUAL_ADDRESS  _lightAddress          = 0;   // このフレームのライト (外の描画の後に張り直す)
            void drawExternal(Buffer* buffer, const RHI::RenderCommand& command);
            void rebindFrameState(Buffer* buffer);   // フレームの頭と同じルートシグネチャ / ヒープ / ルートの値を張り直す
        private:
            void finishParticleTimestamps();            // RenderEnd : タイムスタンプの欠けを埋める

            // GPU の時間の計測 (タイムスタンプ : 0 = 開始 / 1 = シーン終わり / 2 = フレーム終わり
            //                   3〜7 = パーティクル (更新の始め / ソートの始め / 更新の終わり / 描画の始め / 描画の終わり))
            static constexpr UINT TIMESTAMP_PARTICLE_BEGIN = 3;
            static constexpr UINT TIMESTAMP_PARTICLE_COUNT = 5;
            // 8〜9 = GPU スキニング (始め / 終わり。AN4)
            static constexpr UINT TIMESTAMP_SKIN_BEGIN     = 8;
            static constexpr UINT TIMESTAMP_SKIN_COUNT     = 2;
            std::unique_ptr<RHI::DirectX12::GpuTimer>            _gpuTimer;
            RHI::FrameStats                                      _stats;
            bool                                                 _allowTearing = false;

            Device*         _device            = nullptr;   // 所有しない (デバイスロストの原因取得・作り直しに使う)
            ID3D12Resource* _currentBackBuffer = nullptr;   // 所有しない (スワップチェーンが保持している)
            UINT            _syncInterval      = 1;         // Presentに渡す値 0:VSyncなし 1:VSyncあり

            // 描画先の作成 (初期化・リサイズ時)
            bool createRenderTargetViews();
            bool createDepthBuffer(uint32_t width, uint32_t height);

            // デバイスロスト時に原因をログへ出す
            void logDeviceRemovedReason(HRESULT presentResult);
        };

    }
}

#endif // RHI_COMMAND_CONTEXT_H_

/************************************
* End of file
************************************/
