
/***********************************************************************************
* @file    frameStats.h
* @brief   1 フレーム分の計測値 (プロファイラーに表示する)
* @details CommandContext (待ち時間 / Present / GPU / 描画数) と
*          RenderHardwareInterface (フレーム時間 / 記録時間) が書き込み、Profiler が表示する
*
* @author  Keigo Onari
* @date    2026/11/01
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/

#pragma once
#ifndef RHI_FRAME_STATS_H_
#define RHI_FRAME_STATS_H_

#include <cstdint>

namespace RHI
{
	struct FrameStats
	{
		// ---------- CPU (ミリ秒) ----------
		double   FrameMs       = 0.0;   // 前のフレームの開始からこのフレームの開始まで (= 1 / FPS)
		double   WaitMs        = 0.0;   // RenderStart での待ち (表示待ち + GPU が FrameContext を使い終わるまで)
		double   SceneRecordMs = 0.0;   // シーンの描画命令を積むのにかかった時間
		double   UiMs          = 0.0;   // ImGui (プロファイラー) の構築 + 描画命令
		double   PresentMs     = 0.0;   // Present の呼び出しにかかった時間

		// ---------- GPU (ミリ秒) : FRAME_COUNT フレーム前の値 ----------
		bool     GpuValid      = false;
		double   GpuSceneMs    = 0.0;   // シーンの描画 (クリア含む)
		double   GpuUiMs       = 0.0;   // ImGui の描画
		double   GpuTotalMs    = 0.0;

		// ---------- 数 ----------
		uint32_t DrawCalls     = 0;     // DrawIndexedInstanced の回数 (シーン)
		uint32_t Instances     = 0;     // 描いたオブジェクトの数 (インスタンシングでまとめる前の数)
		bool     Instancing    = false; // 同じメッシュを 1 回の描画にまとめたか
		bool     GpuCulling    = false; // GPU カリングをしたか
		bool     OcclusionCulling = false; // オクルージョンカリング (Hi-Z) もしたか
		uint32_t VisibleInstances = 0;  // GPU カリングで映った数 (FRAME_COUNT フレーム前の値)
		uint32_t VisibleDraws  = 0;     // GPU カリングで詰め直した後の描画数 (FRAME_COUNT フレーム前の値)
		bool     VisibleValid  = false;
		// ST3 (v7.7) : 影の視点の GPU カリングの結果 (FRAME_COUNT フレーム前の値。全部の影の視点を足す)
		bool     ShadowValid       = false;
		uint64_t ShadowTriangles   = 0;   // 影で描いた三角形
		uint64_t ShadowSmallCulled = 0;   // 小さくて影に描かなかった物の数 (視点ごとに数える)
		uint32_t ShadowCullViews   = 0;   // カリングした影の視点の数 (全カスケードを 1 回でカリングする時は 1)
		// v7.8 ST5 : カメラで GPU カリングの後に描いた三角形 (FRAME_COUNT フレーム前) / 塊にした物
		uint64_t CameraTriangles   = 0;
		uint32_t ClusterDraws      = 0;   // 塊の引数の数 (描画リストの中。カメラの形)
		uint64_t ClusterTriangles  = 0;   // 塊にした物の三角形 (カリングの前)
		uint32_t DrawSlots         = 0;   // v8.3.3 : 使った描画の枠 (DrawData の数。最大 MAX_DRAWS)
		uint32_t SkippedInstances  = 0;   // v8.3.3 : 枠に入りきらず描けなかった物の数
		uint64_t Triangles     = 0;
		uint32_t Objects       = 0;     // 登録されている描画オブジェクトの数
		bool     IndirectDraw  = false; // ExecuteIndirect で描いたか
		bool     IndirectArgsReused = false; // 引数バッファを書き直さずに使えたか (描画リストが前回と同じ)

		// ---------- 転送 ----------
		uint64_t UploadBytes    = 0;    // このフレームで COPY キューへ送った量
		uint64_t UploadRingUsed = 0;    // アップロード用リングバッファの使用中の量
		uint64_t UploadRingSize = 0;

		// ---------- 画面 ----------
		uint32_t Width         = 0;
		uint32_t Height        = 0;
		bool     VSync         = false;
		bool     Tearing       = false;
		uint32_t FramesInFlight = 0;
	};
}

#endif // RHI_FRAME_STATS_H_
