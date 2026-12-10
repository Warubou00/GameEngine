/***********************************************************************************
* @file    boneSim.h
* @brief   揺れもの (髪 / スカート / リボンの骨の鎖) を XPBD で解く (v6.3 BP1。Bone Physics)
* @details - 剛体の世界 (PhysicsWorld) とは別。ハンドルで作る「インスタンス」(キャラ 1 体分) ごとに独立して解く
*            (エディターのプレビューの世界の物も、同じ道で解ける)
*          - 形は「粒 + 拘束の表」(鎖の専用にしない)。粒 = 鎖の骨の根元の点 + 最後の骨の先の仮の点。
*            親の無い粒 (根元) は動かない (アニメーションの姿勢のまま)
*          - 毎フレーム、C# がアニメーションの姿勢の骨の世界の行列 (Driver) を送り、解いた骨のローカルの回転を受け取る
*          - 固定の刻み (Rate) × サブステップ (Substeps)。刻みの中では Driver を前のフレーム → 今のフレームの間で補間する
*          - 結果は「遅れた時刻の アニメーション → 解いた形 の回転の差」を、今のフレームのアニメーションの回転に掛ける
*            (固定の刻みの遅れで、骨がアニメーションから遅れて見えない。戻す力 最大なら アニメーションと同じ)
*          - 呼び出しは C# のメインスレッドから
*
* @author  Keigo Onari
* @date    2026/12/10
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/
#pragma once
#ifndef PHYSICS_BONE_SIM_H_
#define PHYSICS_BONE_SIM_H_

/******************************************************************
* Include Headers
******************************************************************/
#include <cstdint>
#include <memory>
#include <vector>
#include "mathTypes.h"
#include "dynamics.h"

namespace Physics
{
	// ---- C# と同じ並び (GameEngine.Runtime/Native/PhysicsNativeMethods.cs) ----

	// 粒 (作る時)。粒は親が先に並ぶこと (Parent < 自分の番号)
	struct BoneSimParticleDesc
	{
		int32_t Parent;     // 親の粒 (-1 = 根元 = 動かない)
		int32_t Driver;     // アニメーションの位置を決める行列の番号
		float   Offset[3];  // その行列のローカルの点 (骨の根元は 0。毛先の仮の粒は骨の先)
	};                      // 20 B

	// 回転を返す骨 (作る時)。親の骨が先に並ぶこと (ParentBone < 自分の番号)
	struct BoneSimBoneDesc
	{
		int32_t Head;          // 骨の根元の粒
		int32_t Tail;          // 骨の先の粒 (子の骨の根元 / 毛先の仮の粒)
		int32_t Driver;        // この骨の行列の番号
		int32_t ParentBone;    // 親の骨 (このインスタンスの骨。-1 = 解かない骨が親)
		int32_t ParentDriver;  // ParentBone が -1 の時、親の骨の行列の番号 (-1 = 親なし = 世界)
	};                         // 20 B

	// インスタンス全体の設定
	struct BoneSimSettings
	{
		float    Rate;          // 1 秒の刻みの数 (既定 120)
		uint32_t Substeps;      // 1 刻みのサブステップ (既定 2)
		uint32_t MaxSteps;      // 1 フレームの刻みの上限 (超えた時間は捨てる。既定 8)
		float    PrerollTime;   // Reset の後に止まった姿勢で先に解く時間 (秒。既定 0.25)
		float    Gravity[3];    // 重力 (m/s²。世界)
		float    Pad;
	};                          // 32 B

	// 粒ごとの値 (C# がグループの値と 根元 → 毛先 の曲線から作る)。0〜1 の値の意味は boneSim.cpp の complianceOf
	struct BoneSimParticleParams
	{
		float Stiffness;     // 姿勢へ戻す (1 = アニメーションの形のまま / 0 = 戻さない)
		float Bend;          // 曲げの硬さ (1 = 曲がらない / 0 = 曲げの拘束なし)
		float Stretch;       // 伸びの硬さ (1 = 伸びない)
		float Damping;       // 1 秒で速さを減らす割合 (0〜1)
		float Drag;          // 空気の抵抗 (1/秒)
		float GravityScale;  // 重力の倍率
		float MaxVelocity;   // 速さの上限 (m/s。0 = なし)
		float Radius;        // 粒の半径 (m。当たりは BP2)
	};                       // 32 B

	// 1 フレーム分の入力 (インスタンスごと)
	struct BoneSimFrame
	{
		uint32_t Handle;
		uint32_t Flags;           // BoneSimFlag
		float    Weight;          // 0〜1 (0 = アニメーションのまま)
		uint32_t MatrixOffset;    // matrices の中の、このインスタンスの最初の行列の番号
		uint32_t RotationOffset;  // 出力の中の、このインスタンスの最初の骨の番号
		uint32_t Pad[3];
	};                            // 32 B

	enum BoneSimFlag : uint32_t
	{
		BoneSimFlag_Reset = 1u,   // アニメーションの姿勢に戻して PrerollTime だけ先に解く
	};

	struct BoneSimStats
	{
		uint32_t Instances;
		uint32_t Particles;
		uint32_t Bones;
		uint32_t Steps;          // 前の Step で解いた刻みの数 (全部のインスタンスの合計)
		float    Milliseconds;   // 前の Step の時間
		uint32_t Pad[3];
	};                           // 32 B

	// ---- インスタンス (キャラ 1 体分) ----
	class BoneSimInstance
	{
	public:
		BoneSimInstance(const BoneSimParticleDesc* particles, uint32_t particleCount,
		                const BoneSimBoneDesc* bones, uint32_t boneCount, uint32_t driverCount);

		void     SetSettings(const BoneSimSettings& settings);
		void     SetParticleParams(const BoneSimParticleParams* params, uint32_t count);
		// 1 フレーム進めて、骨のローカルの回転 (x, y, z, w) を outRotations に書く。戻り値 = 解いた刻みの数
		uint32_t Step(const float* matrices, uint32_t flags, float weight, float dt, float* outRotations);
		// 確かめ / 表示用 : 粒ごとに 解いた位置 (3) + アニメーションの位置 (3)。描画の時刻 (補間した値)
		uint32_t GetParticles(float* out, uint32_t capacity) const;

		uint32_t ParticleCount() const { return static_cast<uint32_t>(_parent.size()); }
		uint32_t BoneCount() const { return static_cast<uint32_t>(_bones.size()); }
		uint32_t DriverCount() const { return _driverCount; }

	private:
		void computeAnimated(const float* matrices);
		void reset();
		void substep(float h, float extraKeep);
		void pushHistory(double time);
		void sampleAnimated(double time);
		void pruneHistory();

		// 形
		std::vector<int32_t> _parent;      // 粒の親 (-1 = 根元)
		std::vector<int32_t> _grand;       // 親の親 (-1 = 無い / 根元の上)
		std::vector<int32_t> _driver;
		std::vector<Float3>  _offset;
		std::vector<BoneSimBoneDesc> _bones;
		uint32_t _driverCount = 0;

		// 値
		BoneSimSettings _settings{ 120.0f, 2u, 8u, 0.25f, { 0.0f, -9.8f, 0.0f }, 0.0f };
		std::vector<BoneSimParticleParams> _params;
		std::vector<float> _stiffC, _bendC, _stretchC, _damp;   // 刻みごとの値 (SetParticleParams / 刻みの長さで作り直す)
		float _cachedH = -1.0f;

		// 状態
		std::vector<Float3> _x, _v, _xOld;            // 位置 / 速さ / サブステップの始めの位置
		std::vector<Float3> _animCur;                 // アニメーションの位置 (今のフレーム)
		std::vector<Float3> _xStepPrev, _aStepPrev;   // 前の刻みの終わりの 解いた位置 / アニメーションの位置
		std::vector<Float3> _aStep;                   // 今の刻みの終わりのアニメーションの位置
		std::vector<Float3> _a;                       // サブステップの時刻のアニメーションの位置 (作業用)
		std::vector<Quat>   _boneWorld;               // 作業用 : 骨の新しい世界の回転
		// 時計 (Reset で 0。double = 長く動かしても刻みの細かさが落ちない)
		double _clock = 0.0;                          // 今のフレームの終わりの時刻
		double _simTime = 0.0;                        // 解いた時刻 (_x の時刻)
		float  _alpha = 0.0f;                         // 描画の時刻 (前の刻み → 今の刻み の割合)
		// アニメーションの位置の履歴 (解く刻みの時刻を挟むフレームを残す。輪の形)
		struct HistoryEntry { double Time = 0.0; std::vector<Float3> Positions; };
		static constexpr uint32_t HistoryCapacity = 16;
		std::vector<HistoryEntry> _history;
		uint32_t _historyStart = 0;
		uint32_t _historyCount = 0;
		bool  _initialized = false;

		void rebuildCompliance(float h);
	};

	// ---- インスタンスの入れ物 (Physics.dll に 1 つ) ----
	class BoneSimWorld
	{
	public:
		uint32_t Create(const BoneSimParticleDesc* particles, uint32_t particleCount,
		                const BoneSimBoneDesc* bones, uint32_t boneCount, uint32_t driverCount);
		void     Destroy(uint32_t handle);
		void     Clear();
		BoneSimInstance* Find(uint32_t handle) const;
		uint32_t Step(const BoneSimFrame* frames, uint32_t count, float dt,
		              const float* matrices, uint32_t matrixCount, float* outRotations, uint32_t rotationCount);
		void     GetStats(BoneSimStats* out) const;

	private:
		std::vector<std::unique_ptr<BoneSimInstance>> _instances;   // ハンドル = 番号 + 1 (0 = 無効)
		std::vector<uint32_t> _free;
		uint32_t _lastSteps = 0;
		float    _lastMs = 0.0f;
	};
}

#endif // PHYSICS_BONE_SIM_H_

/************************************
* End of file
************************************/
