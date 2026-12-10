/***********************************************************************************
* @file    boneSim.h
* @brief   揺れもの (髪 / スカート / リボンの骨の鎖) を XPBD で解く (v6.3 BP1 / v6.4 BP2。Bone Physics)
* @details - 剛体の世界 (PhysicsWorld) とは別。ハンドルで作る「インスタンス」(キャラ 1 体分) ごとに独立して解く
*            (エディターのプレビューの世界の物も、同じ道で解ける)
*          - 形は「粒 + 拘束の表」(鎖の専用にしない。将来のストランドヘアーのガイドの毛 / 布も同じ解き方)。
*            粒 = 鎖の骨の根元の点 + 最後の骨の先の仮の点。親の無い粒 (根元) は動かない (アニメーションの姿勢のまま)
*          - 毎フレーム、C# がアニメーションの姿勢の骨の世界の行列 (Driver) を送り、解いた骨のローカルの回転を受け取る
*          - 固定の刻み (Rate) × サブステップ (Substeps)。刻みの中の根元 / 当たり / 基準の骨は、履歴の前後のフレームの間で補間する
*          - 結果は「遅れた時刻の アニメーション → 解いた形 の回転の差」を、今のフレームのアニメーションの回転に掛ける
*            (固定の刻みの遅れで、骨がアニメーションから遅れて見えない。戻す力 最大なら アニメーションと同じ)
*          - BP2 : 当たり (骨に付いた 球 / カプセル / 平面、内側、粒と粒の間の線分、摩擦)、角度の制限、横の拘束 (となりの鎖)、
*                  慣性 (基準の骨の動きの何割を受けるか)、テレポート (KeepShape = 形と速さを保って移す / Reset)
*          - 呼び出しは C# のメインスレッドから
*
* @author  Keigo Onari
* @date    2026/12/10
* @version v_1.1.0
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
#include "jobSystem.h"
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
		float    Rate;              // 1 秒の刻みの数 (既定 120)
		uint32_t Substeps;          // 1 刻みのサブステップ (既定 2)
		uint32_t MaxSteps;          // 1 フレームの刻みの上限 (超えた時間は捨てる。既定 8)
		float    PrerollTime;       // Reset の後に止まった姿勢で先に解く時間 (秒。既定 0.25)
		float    Gravity[3];        // 重力 (m/s²。世界)
		int32_t  ReferenceDriver;   // BP2 : 慣性 / テレポートの基準の行列の番号 (-1 = 無し)
		float    TeleportDistance;  // BP2 : 基準が 1 フレームでこれ以上動いたらテレポート (m。0 = 見ない)
		float    TeleportAngle;     // BP2 : 基準が 1 フレームでこれ以上回ったらテレポート (度。0 = 見ない)
		uint32_t TeleportMode;      // BP2 : 0 = KeepShape (形と速さを保って移す) / 1 = Reset
		float    Pad;
	};                              // 48 B

	// 粒ごとの値 (C# がグループの値と 根元 → 毛先 の曲線から作る)。0〜1 の値の意味は boneSim.cpp の complianceOf
	struct BoneSimParticleParams
	{
		float    Stiffness;      // 姿勢へ戻す (1 = アニメーションの形のまま / 0 = 戻さない)
		float    Bend;           // 曲げの硬さ (1 = 曲がらない / 0 = 曲げの拘束なし)
		float    Stretch;        // 伸びの硬さ (1 = 伸びない)
		float    Damping;        // 1 秒で速さを減らす割合 (0〜1)
		float    Drag;           // 空気の抵抗 (1/秒)
		float    GravityScale;   // 重力の倍率
		float    MaxVelocity;    // 速さの上限 (m/s。0 = なし)
		float    Radius;         // 粒の半径 (m。当たりに使う)
		float    LinearInertia;  // BP2 : 基準の移動の何割を受けるか (1 = 全部 = 世界の中で動く / 0 = キャラと一緒に動く)
		float    AngularInertia; // BP2 : 基準の回転の何割を受けるか
		float    AngleLimit;     // BP2 : アニメーションの向きから曲がってよい角度 (度。0 か 180 以上 = 無し)
		float    Friction;       // BP2 : 当たりの摩擦 (0〜1)
		uint32_t ColliderMask;   // BP2 : 当たる当たりの組 (当たりの GroupMask と & が 0 でなければ当たる)
		uint32_t Flags;          // BP2 : BoneSimParticleFlag
		float    WindScale;      // BP3 : 風の倍率
		float    WindTurbulence; // BP3 : 風の揺らぎ (0 = 一定 / 1 = 0〜2 倍に揺れる)
	};                           // 64 B

	enum BoneSimParticleFlag : uint32_t
	{
		BoneSimParticle_SegmentCollision = 1u,   // 親の粒との間の線分も 球 / カプセルに当てる (脚の間をすり抜けない)
	};

	// BP2 : 当たり (骨に付く。位置 / 回転はその骨の行列のローカル)
	struct BoneSimColliderDesc
	{
		int32_t  Driver;       // 付く行列の番号
		uint32_t Shape;        // 0 = 球 / 1 = カプセル (ローカルの Y の向き) / 2 = 平面 (ローカルの +Y が表。表の側に出す)
		uint32_t Flags;        // 1 = 内側 (球 / カプセルの中に閉じ込める)
		uint32_t GroupMask;    // どの粒に効くか (粒の ColliderMask と &)
		float    Position[3];
		float    Rotation[4];  // x, y, z, w
		float    Radius;
		float    HalfHeight;   // カプセルの円柱の半分の長さ (両端の半球は含まない)
		float    Pad[3];
	};                         // 64 B

	enum BoneSimColliderShape : uint32_t { BoneSimCollider_Sphere = 0u, BoneSimCollider_Capsule = 1u, BoneSimCollider_Plane = 2u };
	enum BoneSimColliderFlag : uint32_t { BoneSimCollider_Inside = 1u };

	// BP2 : 横の拘束 (となりの鎖の粒どうし)。距離を アニメーションの距離 × [MinRatio, MaxRatio] に入れる
	struct BoneSimLinkDesc
	{
		int32_t A;
		int32_t B;
		float   MinRatio;
		float   MaxRatio;
		float   Stiffness;   // 0〜1 (1 = 固い)
	};                       // 20 B

	// 1 フレーム分の入力 (インスタンスごと)
	struct BoneSimFrame
	{
		uint32_t Handle;
		uint32_t Flags;           // BoneSimFlag
		float    Weight;          // 0〜1 (0 = アニメーションのまま)
		uint32_t MatrixOffset;    // matrices の中の、このインスタンスの最初の行列の番号
		uint32_t RotationOffset;  // 出力の中の、このインスタンスの最初の骨の番号
		uint32_t RateDivisor;     // BP3 : 刻みの長さの倍率 (1 = Rate のまま / 2 = 半分の刻みの数。遠くの LOD)
		float    WindScale;       // BP3 : このインスタンスの風の倍率 (BonePhysics.WindScale)
		uint32_t Pad;
	};                            // 32 B

	// BP3 : 風 (VfxForceField と同じ計算。GameEngine.Runtime/Components/VfxForceField.cs の AccelerationAt)。世界に 64 個まで
	struct BoneSimWind
	{
		uint32_t Kind;         // 0 = Wind (+Z へ押す) / 1 = Attract (真ん中へ) / 2 = Vortex (+Y の軸の周り)
		uint32_t Shape;        // 0 = Sphere / 1 = Box / 2 = Everywhere
		float    Strength;     // m/s²
		float    Radius;
		float    Position[3];
		float    Falloff;
		float    Rotation[4];  // x, y, z, w
		float    Size[3];
		float    Pull;
	};                         // 64 B

	enum BoneSimFlag : uint32_t
	{
		BoneSimFlag_Reset    = 1u,   // アニメーションの姿勢に戻して PrerollTime だけ先に解く
		BoneSimFlag_Teleport = 2u,   // BP2 : 基準の動きで形と速さを保って移す (KeepShape。距離 / 角度を見ずに)
	};

	struct BoneSimStats
	{
		uint32_t Instances;
		uint32_t Particles;
		uint32_t Bones;
		uint32_t Steps;          // 前の Step で解いた刻みの数 (全部のインスタンスの合計)
		float    Milliseconds;   // 前の Step の時間
		uint32_t Contacts;       // BP2 : 前の Step で当たりが押し出した回数
		uint32_t Teleports;      // BP2 : 前の Step でテレポートした数
		uint32_t Workers;        // BP3 : 並列の追加のスレッドの数
	};                           // 32 B

	struct BoneSimWindField;

	// ---- インスタンス (キャラ 1 体分) ----
	class BoneSimInstance
	{
	public:
		BoneSimInstance(const BoneSimParticleDesc* particles, uint32_t particleCount,
		                const BoneSimBoneDesc* bones, uint32_t boneCount, uint32_t driverCount);

		void     SetSettings(const BoneSimSettings& settings);
		void     SetParticleParams(const BoneSimParticleParams* params, uint32_t count);
		uint32_t SetColliders(const BoneSimColliderDesc* colliders, uint32_t count);
		uint32_t SetLinks(const BoneSimLinkDesc* links, uint32_t count);
		// 1 フレーム進めて、骨のローカルの回転 (x, y, z, w) を outRotations に書く。戻り値 = 解いた刻みの数
		uint32_t Step(const float* matrices, uint32_t flags, float weight, float dt, float* outRotations,
		              uint32_t rateDivisor = 1u, float windScale = 1.0f, const BoneSimWindField* winds = nullptr, uint32_t windCount = 0);
		// 確かめ / 表示用 : 粒ごとに 解いた位置 (3) + アニメーションの位置 (3)。描画の時刻 (補間した値)
		uint32_t GetParticles(float* out, uint32_t capacity) const;
		// 確かめ / 表示用 : 当たりごとに A (3) + B (3) + 半径 + 形 (Shape + Flags × 4)。描画の時刻。
		//   球 : A = B = 中心 / カプセル : A, B = 両端の中心 / 平面 : A = 点、B = 表の向き
		uint32_t GetColliders(float* out, uint32_t capacity) const;
		// BP5 : 粒をつかむ (エディターで引っ張る)。particle < 0 で離す。つかんだ粒はサブステップの終わりに target へ置く (離すと速さが残る)
		void     SetPin(int32_t particle, Float3 target);

		uint32_t ParticleCount() const { return static_cast<uint32_t>(_parent.size()); }
		uint32_t BoneCount() const { return static_cast<uint32_t>(_bones.size()); }
		uint32_t DriverCount() const { return _driverCount; }
		uint32_t LastContacts() const { return _contacts; }
		bool     LastTeleported() const { return _teleported; }
		uint32_t LastSteps() const { return _lastSteps; }

	private:
		// 当たりの世界の形 (球 : a = b / カプセル : 両端 / 平面 : a = 点、b = 向き)
		struct ColliderGeom { Float3 a, b; };
		// 履歴の 1 フレーム
		struct HistoryEntry
		{
			double Time = 0.0;
			std::vector<Float3> Positions;
			std::vector<ColliderGeom> Colliders;
			Float3 RefPos;
			Quat   RefRot;
		};

		void computeAnimated(const float* matrices);
		void reset();
		void substep(float h, float extraKeep);
		void pushHistory(double time);
		void sampleAnimated(double time);
		void pruneHistory();
		void rebuildCompliance(float h);
		void applyInertia();
		void teleport(Float3 fromPos, Quat fromRot, Float3 toPos, Quat toRot);
		bool collidePoint(uint32_t i, float radius);
		bool collideSegment(uint32_t i);
		void buildCandidates(float stepTime);
		void selectWinds(const BoneSimWindField* winds, uint32_t windCount);
		void computeWind(double time, float frameScale);

		// 形
		std::vector<int32_t> _parent;      // 粒の親 (-1 = 根元)
		std::vector<int32_t> _grand;       // 親の親 (-1 = 無い / 根元の上)
		std::vector<int32_t> _driver;
		std::vector<Float3>  _offset;
		std::vector<BoneSimBoneDesc> _bones;
		std::vector<BoneSimColliderDesc> _colliders;
		std::vector<BoneSimLinkDesc> _links;
		uint32_t _driverCount = 0;

		// 値
		BoneSimSettings _settings{ 120.0f, 2u, 8u, 0.25f, { 0.0f, -9.8f, 0.0f }, -1, 0.0f, 0.0f, 0u, 0.0f };
		std::vector<BoneSimParticleParams> _params;
		std::vector<float> _stiffC, _bendC, _stretchC, _damp;   // 刻みごとの値 (SetParticleParams / 刻みの長さで作り直す)
		std::vector<float> _stiffK, _bendK, _stretchK;          // BP3 : 1 / (1 + α̃) (0 = 拘束なし)
		std::vector<float> _linkC;
		std::vector<float> _linkRest;                            // 作業用 : 組のアニメーションの距離 (サブステップごと)
		std::vector<int32_t> _linkedParticles;                   // 横の拘束がある粒 (根元を除く)
		std::vector<float> _cosLimit, _sinLimit;                 // 角度の制限 (cos < -1 = 無し)
		float _cachedH = -1.0f;
		bool  _anyInertia = false;

		// 状態
		std::vector<Float3> _x, _v, _xOld;            // 位置 / 速さ / サブステップの始めの位置
		std::vector<Float3> _animCur;                 // アニメーションの位置 (今のフレーム)
		std::vector<Float3> _xStepPrev, _aStepPrev;   // 前の刻みの終わりの 解いた位置 / アニメーションの位置
		std::vector<Float3> _aStep;                   // 今の刻みの終わりのアニメーションの位置
		std::vector<Float3> _a;                       // サブステップの時刻のアニメーションの位置 (作業用)
		std::vector<ColliderGeom> _colCur, _col, _colPrevSub, _colStep, _colStepPrev;   // 当たり (今のフレーム / サブステップ / 前のサブステップ / 刻み)
		std::vector<Float3> _colCenter;               // 作業用 : 当たりを包む球 (大まかな判定)
		std::vector<float>  _colBound;
		std::vector<uint64_t> _pointMask, _segmentMask;   // BP3 : 粒ごとの この刻みで近い当たり (ビット)
		std::vector<float>    _candidateReach;
		// BP3 : 風
		const BoneSimWindField* _winds = nullptr;   // このフレームの世界の風 (Step の間だけ)
		std::vector<uint32_t> _windIndex;                  // このインスタンスに届く風
		std::vector<Float3>   _windAcc;                    // 粒ごとの風の加速度 (刻みごと)
		std::vector<float>    _windPhase;                  // 粒ごとの揺らぎの位相
		bool                  _windOn = false;
		uint32_t              _lastSteps = 0;
		Float3 _refPosCur, _refPos, _refPosPrevSub;   // 基準 (今のフレーム / サブステップ / 前のサブステップ)
		Quat   _refRotCur, _refRot, _refRotPrevSub;
		std::vector<Quat>   _boneWorld;               // 作業用 : 骨の新しい世界の回転
		// 時計 (Reset で 0。double = 長く動かしても刻みの細かさが落ちない)
		double _clock = 0.0;                          // 今のフレームの終わりの時刻
		double _simTime = 0.0;                        // 解いた時刻 (_x の時刻)
		float  _alpha = 0.0f;                         // 描画の時刻 (前の刻み → 今の刻み の割合)
		// アニメーションの位置の履歴 (解く刻みの時刻を挟むフレームを残す。輪の形)
		static constexpr uint32_t HistoryCapacity = 16;
		std::vector<HistoryEntry> _history;
		uint32_t _historyStart = 0;
		uint32_t _historyCount = 0;
		uint32_t _contacts = 0;
		std::vector<uint8_t> _colTouched;             // BP5 : 前の Step で押し出した当たり (表示用)
		int32_t _pin = -1;                            // BP5 : つかんだ粒 (-1 = 無し)
		Float3  _pinTarget;
		bool  _teleported = false;
		bool  _collidersDirty = false;
		bool  _initialized = false;
	};

	// BP3 : 風の計算用 (BoneSimWind から作る)
	struct BoneSimWindField
	{
		uint32_t Kind, Shape;
		float    Strength, Radius, Falloff, Pull;
		Float3   Center, Size, Forward, Up;
		Quat     Rotation, Inverse;
		float    Reach;   // 包む球の半径 (Everywhere = 無限)
	};

	// ---- インスタンスの入れ物 (Physics.dll に 1 つ) ----
	class BoneSimWorld
	{
	public:
		~BoneSimWorld() { _jobs.release(); }   // 終わる時は Clear で止めた後 (DLL を外す時にスレッドを待たない)
		void     SetWind(const BoneSimWind* winds, uint32_t count);
		void     SetWorkers(int32_t count);   // BP3 : 並列の追加のスレッド (-1 = 自動)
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
		uint32_t _lastContacts = 0;
		uint32_t _lastTeleports = 0;
		float    _lastMs = 0.0f;
		std::vector<BoneSimWindField> _winds;
		std::unique_ptr<JobSystem> _jobs;   // BP3 : インスタンスごとに並列 (最初の Step で作る)
		int32_t  _workers = -1;
		std::vector<BoneSimInstance*> _stepInstances;
		uint32_t workerCount() const;
	};
}

#endif // PHYSICS_BONE_SIM_H_

/************************************
* End of file
************************************/
