/***********************************************************************************
* @file    boneSim.cpp
* @brief   揺れもの (骨の鎖) の XPBD (v6.3 BP1)。説明は boneSim.h
* @details 1 サブステップ (Small Steps : 拘束は 1 回ずつ。λ は毎回 0 から) :
*            1. 根元の粒 = アニメーションの位置 (前のフレーム → 今のフレームの間で補間)
*            2. 予測 : 速さ += 重力 × h、減衰、空気の抵抗、位置 += 速さ × h
*            3. 粒の順 (親が先) に : 姿勢へ戻す → 曲げ → 伸び (どれも子の粒だけ動かす = 親は動かない扱い。
*               鎖が根元から毛先へ一度で決まり、伸びない拘束が 1 回で正確に効く)
*            4. 速さ = (新しい位置 − 始めの位置) / h、上限で切る
*          0〜1 の値 → XPBD の柔らかさ (コンプライアンス c) : 1 = 0 (固い)、0 = 拘束なし、
*          その間は c = 基準 × (1/s − 1)。粒の質量は 1 kg として、姿勢 / 曲げの s = 0.5 で 約 2 Hz の揺れ
*
* @author  Keigo Onari
* @date    2026/12/10
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/

/******************************************************************
* Include Headers
******************************************************************/
#include <chrono>
#include <cmath>
#include "boneSim.h"

namespace Physics
{
	namespace
	{
		constexpr float PoseBase    = 6.0e-3f;   // 姿勢へ戻す力の基準の柔らかさ (m/N)
		constexpr float BendBase    = 6.0e-3f;   // 曲げ
		constexpr float StretchBase = 1.0e-5f;   // 伸び (ほとんど伸ばさない)
		constexpr uint32_t MaxPrerollSteps = 240;

		// 0〜1 → 柔らかさ c (−1 = 拘束なし)
		float complianceOf(float s, float base)
		{
			if (!(s > 0.0f)) return -1.0f;
			if (s >= 0.9999f) return 0.0f;
			return base * (1.0f / s - 1.0f);
		}

		Float3 lerp3(Float3 a, Float3 b, float t) { return a + (b - a) * t; }

		// 行列 (C# の Matrix4x4 の M11..M13, M21..M23, M31..M33, M41..M43 の 12 個。行 = ローカルの軸、4 行目 = 位置) の点
		Float3 transformPoint(const float* m, const Float3& p)
		{
			return { p.x * m[0] + p.y * m[3] + p.z * m[6] + m[9],
			         p.x * m[1] + p.y * m[4] + p.z * m[7] + m[10],
			         p.x * m[2] + p.y * m[5] + p.z * m[8] + m[11] };
		}

		// 行列の回転 (大きさを除く)。System.Numerics の Quaternion.CreateFromRotationMatrix と同じ式 (同じ向きの約束)
		Quat rotationOf(const float* m)
		{
			Float3 r0(m[0], m[1], m[2]), r1(m[3], m[4], m[5]), r2(m[6], m[7], m[8]);
			const float l0 = std::sqrt(lengthSq(r0)), l1 = std::sqrt(lengthSq(r1)), l2 = std::sqrt(lengthSq(r2));
			if (l0 > 1e-12f) r0 = r0 * (1.0f / l0);
			if (l1 > 1e-12f) r1 = r1 * (1.0f / l1);
			if (l2 > 1e-12f) r2 = r2 * (1.0f / l2);
			const float m11 = r0.x, m12 = r0.y, m13 = r0.z;
			const float m21 = r1.x, m22 = r1.y, m23 = r1.z;
			const float m31 = r2.x, m32 = r2.y, m33 = r2.z;
			Quat q;
			const float trace = m11 + m22 + m33;
			if (trace > 0.0f)
			{
				float s = std::sqrt(trace + 1.0f);
				q.w = s * 0.5f;
				s = 0.5f / s;
				q.x = (m23 - m32) * s; q.y = (m31 - m13) * s; q.z = (m12 - m21) * s;
			}
			else if (m11 >= m22 && m11 >= m33)
			{
				const float s = std::sqrt(1.0f + m11 - m22 - m33), inv = 0.5f / s;
				q.x = 0.5f * s; q.y = (m12 + m21) * inv; q.z = (m13 + m31) * inv; q.w = (m23 - m32) * inv;
			}
			else if (m22 > m33)
			{
				const float s = std::sqrt(1.0f + m22 - m11 - m33), inv = 0.5f / s;
				q.x = (m21 + m12) * inv; q.y = 0.5f * s; q.z = (m32 + m23) * inv; q.w = (m31 - m13) * inv;
			}
			else
			{
				const float s = std::sqrt(1.0f + m33 - m11 - m22), inv = 0.5f / s;
				q.x = (m31 + m13) * inv; q.y = (m32 + m23) * inv; q.z = 0.5f * s; q.w = (m12 - m21) * inv;
			}
			return normalize(q);
		}

		// from の向きを to の向きへ回す一番小さな回転 (どちらも長さ 1)
		Quat arc(Float3 from, Float3 to)
		{
			const float d = dot(from, to);
			if (d > 0.999999f) return Quat();
			if (d < -0.999999f)
			{
				// 反対向き : from に垂直な軸で 180 度
				Float3 axis = cross(Float3(1, 0, 0), from);
				if (lengthSq(axis) < 1e-6f) axis = cross(Float3(0, 1, 0), from);
				axis = axis * (1.0f / std::sqrt(lengthSq(axis)));
				return { axis.x, axis.y, axis.z, 0.0f };
			}
			const Float3 c = cross(from, to);
			return normalize(Quat(c.x, c.y, c.z, 1.0f + d));
		}

		bool unit(Float3 v, Float3& out)
		{
			const float l = lengthSq(v);
			if (l < 1e-16f) return false;
			out = v * (1.0f / std::sqrt(l));
			return true;
		}
	}

	// =====================================================================
	// BoneSimInstance
	// =====================================================================
	BoneSimInstance::BoneSimInstance(const BoneSimParticleDesc* particles, uint32_t particleCount,
	                                 const BoneSimBoneDesc* bones, uint32_t boneCount, uint32_t driverCount)
		: _driverCount(driverCount)
	{
		_parent.resize(particleCount);
		_grand.resize(particleCount);
		_driver.resize(particleCount);
		_offset.resize(particleCount);
		for (uint32_t i = 0; i < particleCount; i++)
		{
			_parent[i] = particles[i].Parent;
			_driver[i] = particles[i].Driver;
			_offset[i] = { particles[i].Offset[0], particles[i].Offset[1], particles[i].Offset[2] };
			_grand[i] = _parent[i] >= 0 ? _parent[_parent[i]] : -1;
		}
		_bones.assign(bones, bones + boneCount);
		const BoneSimParticleParams defaults{ 0.3f, 0.3f, 1.0f, 0.5f, 0.0f, 1.0f, 0.0f, 0.02f };
		_params.assign(particleCount, defaults);
		_x.resize(particleCount); _v.resize(particleCount); _xOld.resize(particleCount);
		_animCur.resize(particleCount);
		_xStepPrev.resize(particleCount); _aStepPrev.resize(particleCount); _aStep.resize(particleCount); _a.resize(particleCount);
		_boneWorld.resize(boneCount);
	}

	void BoneSimInstance::SetSettings(const BoneSimSettings& settings)
	{
		_settings = settings;
		if (!(_settings.Rate >= 1.0f)) _settings.Rate = 1.0f;
		if (_settings.Rate > 1000.0f) _settings.Rate = 1000.0f;
		if (_settings.Substeps < 1) _settings.Substeps = 1;
		if (_settings.Substeps > 16) _settings.Substeps = 16;
		if (_settings.MaxSteps < 1) _settings.MaxSteps = 1;
		if (!(_settings.PrerollTime >= 0.0f)) _settings.PrerollTime = 0.0f;
		_cachedH = -1.0f;
	}

	void BoneSimInstance::SetParticleParams(const BoneSimParticleParams* params, uint32_t count)
	{
		const uint32_t n = (std::min)(count, ParticleCount());
		for (uint32_t i = 0; i < n; i++) _params[i] = params[i];
		_cachedH = -1.0f;
	}

	// 柔らかさ c → α̃ = c / h² (−1 = なし)、減衰 → サブステップごとの倍率
	void BoneSimInstance::rebuildCompliance(float h)
	{
		const uint32_t n = ParticleCount();
		_stiffC.resize(n); _bendC.resize(n); _stretchC.resize(n); _damp.resize(n);
		const float invH2 = 1.0f / (h * h);
		for (uint32_t i = 0; i < n; i++)
		{
			const auto& p = _params[i];
			const float s = complianceOf(p.Stiffness, PoseBase);
			const float b = complianceOf(p.Bend, BendBase);
			const float t = complianceOf(p.Stretch, StretchBase);
			_stiffC[i]   = s < 0.0f ? -1.0f : s * invH2;
			_bendC[i]    = b < 0.0f ? -1.0f : b * invH2;
			_stretchC[i] = t < 0.0f ? -1.0f : t * invH2;
			const float keep = (std::max)(1.0e-4f, 1.0f - (std::min)((std::max)(p.Damping, 0.0f), 1.0f));
			_damp[i] = std::pow(keep, h);
		}
		_cachedH = h;
	}

	void BoneSimInstance::computeAnimated(const float* matrices)
	{
		const uint32_t n = ParticleCount();
		for (uint32_t i = 0; i < n; i++) _animCur[i] = transformPoint(matrices + static_cast<size_t>(_driver[i]) * 12, _offset[i]);
	}

	void BoneSimInstance::reset()
	{
		_x = _animCur;
		std::fill(_v.begin(), _v.end(), Float3());
		_xStepPrev = _animCur;
		_aStepPrev = _animCur;
		_aStep = _animCur;
		_clock = 0.0;
		_simTime = 0.0;
		_historyCount = 0;
		pushHistory(0.0);
		_initialized = true;
	}

	// アニメーションの位置の履歴に今のフレームを足す (古い物は上書き)
	void BoneSimInstance::pushHistory(double time)
	{
		if (_history.empty())
		{
			_history.resize(HistoryCapacity);
			for (auto& h : _history) h.Positions.resize(ParticleCount());
		}
		if (_historyCount == HistoryCapacity) { _historyStart = (_historyStart + 1) % HistoryCapacity; _historyCount--; }
		auto& entry = _history[(_historyStart + _historyCount) % HistoryCapacity];
		entry.Time = time;
		entry.Positions = _animCur;
		_historyCount++;
	}

	// 時刻 time のアニメーションの位置を _a に (履歴の前後の 2 つのフレームの間を直線で。範囲の外は端の値)
	void BoneSimInstance::sampleAnimated(double time)
	{
		const auto& first = _history[_historyStart];
		if (_historyCount == 1 || time <= first.Time) { _a = first.Positions; return; }
		for (uint32_t k = 1; k < _historyCount; k++)
		{
			const auto& b = _history[(_historyStart + k) % HistoryCapacity];
			if (time > b.Time && k + 1 < _historyCount) continue;
			const auto& a = _history[(_historyStart + k - 1) % HistoryCapacity];
			const double span = b.Time - a.Time;
			float t = span > 1e-12 ? static_cast<float>((time - a.Time) / span) : 1.0f;
			t = (std::min)((std::max)(t, 0.0f), 1.0f);
			const uint32_t n = ParticleCount();
			for (uint32_t i = 0; i < n; i++) _a[i] = lerp3(a.Positions[i], b.Positions[i], t);
			return;
		}
	}

	// 解いた時刻より前の履歴を捨てる (解いた時刻を含む区間の始まりの 1 つは残す)
	void BoneSimInstance::pruneHistory()
	{
		while (_historyCount >= 2 && _history[(_historyStart + 1) % HistoryCapacity].Time <= _simTime)
		{
			_historyStart = (_historyStart + 1) % HistoryCapacity;
			_historyCount--;
		}
	}

	// 1 サブステップ (_a = このサブステップの終わりの時刻のアニメーションの位置)
	// extraKeep : 速さに追加で掛ける倍率 (Reset の後の先に解く間だけ 1 未満 = 早く落ち着かせる)
	void BoneSimInstance::substep(float h, float extraKeep)
	{
		const uint32_t n = ParticleCount();
		const Float3 gravity(_settings.Gravity[0], _settings.Gravity[1], _settings.Gravity[2]);

		// 1-2. 根元を合わせる / 予測
		for (uint32_t i = 0; i < n; i++)
		{
			if (_parent[i] < 0) { _x[i] = _a[i]; _v[i] = Float3(); continue; }
			const auto& p = _params[i];
			Float3 v = _v[i] + gravity * (p.GravityScale * h);
			v = v * (_damp[i] * extraKeep);
			if (p.Drag > 0.0f) v = v - v * (std::min)(1.0f, p.Drag * h);
			_xOld[i] = _x[i];
			_x[i] = _x[i] + v * h;
		}

		// 3. 拘束 (親が先。子だけ動かす)
		for (uint32_t i = 0; i < n; i++)
		{
			const int32_t parent = _parent[i];
			if (parent < 0) continue;
			// 姿勢へ戻す : 親の (解いた) 位置 + アニメーションの親 → 自分
			if (_stiffC[i] >= 0.0f)
			{
				const Float3 target = _x[parent] + (_a[i] - _a[parent]);
				_x[i] = _x[i] + (target - _x[i]) * (1.0f / (1.0f + _stiffC[i]));
			}
			// 曲げ : 親の親との距離 = アニメーションの姿勢の距離
			const int32_t grand = _grand[i];
			if (grand >= 0 && _bendC[i] >= 0.0f)
			{
				const Float3 d = _x[i] - _x[grand];
				const float len = std::sqrt(lengthSq(d));
				if (len > 1e-9f)
				{
					const float rest = std::sqrt(lengthSq(_a[i] - _a[grand]));
					_x[i] = _x[i] - d * ((len - rest) / (len * (1.0f + _bendC[i])));
				}
			}
			// 伸び : 親との距離 = 骨の長さ (アニメーションの姿勢)
			if (_stretchC[i] >= 0.0f)
			{
				const Float3 d = _x[i] - _x[parent];
				const float len = std::sqrt(lengthSq(d));
				if (len > 1e-9f)
				{
					const float rest = std::sqrt(lengthSq(_a[i] - _a[parent]));
					_x[i] = _x[i] - d * ((len - rest) / (len * (1.0f + _stretchC[i])));
				}
			}
		}

		// 4. 速さ
		const float invH = 1.0f / h;
		for (uint32_t i = 0; i < n; i++)
		{
			if (_parent[i] < 0) continue;
			Float3 v = (_x[i] - _xOld[i]) * invH;
			const float maxV = _params[i].MaxVelocity;
			if (maxV > 0.0f)
			{
				const float l2 = lengthSq(v);
				if (l2 > maxV * maxV) v = v * (maxV / std::sqrt(l2));
			}
			_v[i] = v;
		}
	}

	uint32_t BoneSimInstance::Step(const float* matrices, uint32_t flags, float weight, float dt, float* outRotations)
	{
		computeAnimated(matrices);
		const float stepTime = 1.0f / _settings.Rate;
		const uint32_t substeps = _settings.Substeps;
		const float h = stepTime / static_cast<float>(substeps);
		if (h != _cachedH) rebuildCompliance(h);

		uint32_t steps = 0;
		if (!_initialized || (flags & BoneSimFlag_Reset) != 0)
		{
			// Reset : アニメーションの姿勢から、止まった姿勢のまま PrerollTime だけ解いて落ち着かせる
			//   (速さを強く減らしながら = 1 秒で 1/10000。垂れて止まった形から始まる)
			reset();
			const uint32_t preroll = (std::min)(MaxPrerollSteps, static_cast<uint32_t>(_settings.PrerollTime * _settings.Rate + 0.5f));
			const float settle = std::pow(1.0e-4f, h);
			_a = _animCur;
			for (uint32_t s = 0; s < preroll; s++)
				for (uint32_t j = 0; j < substeps; j++) substep(h, settle);
			std::fill(_v.begin(), _v.end(), Float3());
			_xStepPrev = _x;
		}
		else if (dt > 0.0f)
		{
			// 時計 : このフレームの終わり = _clock。解いた時刻 _simTime は (_clock − 1 刻み, _clock] に入るまで進める。
			// 刻みの中のアニメーションの位置は、その時刻を挟む前後のフレームの間で補間する (履歴)。
			// 以前は「このフレームの始め → 終わり」の間だけで補間していて、前のフレームの余りの時間の分は根元が止まり、
			// その後に追いつく動きになっていた (フレームの速さで揺れ方が変わった : 2 秒後の毛先が 30 fps と 60 fps で 30 mm 違った)
			_clock += dt;
			pushHistory(_clock);
			const double step = static_cast<double>(stepTime);
			while (_simTime + step <= _clock + 1e-9 && steps < _settings.MaxSteps)
			{
				_xStepPrev = _x;
				_aStepPrev = _aStep;
				for (uint32_t j = 1; j <= substeps; j++)
				{
					sampleAnimated(_simTime + static_cast<double>(h) * j);
					substep(h, 1.0f);
				}
				_aStep = _a;
				_simTime += step;
				steps++;
			}
			// 刻みの上限を超えた時間は捨てる (止まった後に何十刻みも解かない)
			if (_simTime + step <= _clock) _simTime = _clock - step * 0.999;
			pruneHistory();
		}
		// 描画の時刻 = _clock − 1 刻み (前の刻み → 今の刻み の間)
		_alpha = (std::min)((std::max)(static_cast<float>((_clock - _simTime) / static_cast<double>(stepTime)), 0.0f), 1.0f);

		// 骨の回転 : 遅れた時刻の アニメーションの向き → 解いた向き の回転を、今のアニメーションの世界の回転に掛ける
		const float w = (std::min)((std::max)(weight, 0.0f), 1.0f);
		const uint32_t boneCount = BoneCount();
		for (uint32_t b = 0; b < boneCount; b++)
		{
			const auto& bone = _bones[b];
			const Quat animWorld = rotationOf(matrices + static_cast<size_t>(bone.Driver) * 12);
			Quat delta;
			Float3 animDir, simDir;
			const Float3 aH = lerp3(_aStepPrev[bone.Head], _aStep[bone.Head], _alpha);
			const Float3 aT = lerp3(_aStepPrev[bone.Tail], _aStep[bone.Tail], _alpha);
			const Float3 sH = lerp3(_xStepPrev[bone.Head], _x[bone.Head], _alpha);
			const Float3 sT = lerp3(_xStepPrev[bone.Tail], _x[bone.Tail], _alpha);
			if (w > 0.0f && unit(aT - aH, animDir) && unit(sT - sH, simDir))
			{
				delta = arc(animDir, simDir);
				if (w < 1.0f) delta = normalize(Quat(delta.x * w, delta.y * w, delta.z * w, 1.0f - w + delta.w * w));
			}
			const Quat world = normalize(delta * animWorld);
			Quat parentWorld;
			if (bone.ParentBone >= 0) parentWorld = _boneWorld[bone.ParentBone];
			else if (bone.ParentDriver >= 0) parentWorld = rotationOf(matrices + static_cast<size_t>(bone.ParentDriver) * 12);
			const Quat local = normalize(conjugate(parentWorld) * world);
			_boneWorld[b] = world;
			float* o = outRotations + static_cast<size_t>(b) * 4;
			o[0] = local.x; o[1] = local.y; o[2] = local.z; o[3] = local.w;
		}
		return steps;
	}

	uint32_t BoneSimInstance::GetParticles(float* out, uint32_t capacity) const
	{
		const uint32_t n = (std::min)(capacity, ParticleCount());
		for (uint32_t i = 0; i < n; i++)
		{
			const Float3 s = lerp3(_xStepPrev[i], _x[i], _alpha);
			const Float3 a = lerp3(_aStepPrev[i], _aStep[i], _alpha);
			float* o = out + static_cast<size_t>(i) * 6;
			o[0] = s.x; o[1] = s.y; o[2] = s.z; o[3] = a.x; o[4] = a.y; o[5] = a.z;
		}
		return n;
	}

	// =====================================================================
	// BoneSimWorld
	// =====================================================================
	uint32_t BoneSimWorld::Create(const BoneSimParticleDesc* particles, uint32_t particleCount,
	                              const BoneSimBoneDesc* bones, uint32_t boneCount, uint32_t driverCount)
	{
		// 形の確かめ (親が先 / 番号が範囲の中)。おかしければ作らない
		if (particles == nullptr || particleCount == 0 || driverCount == 0 || (boneCount > 0 && bones == nullptr)) return 0;
		for (uint32_t i = 0; i < particleCount; i++)
		{
			const auto& p = particles[i];
			if (p.Parent >= static_cast<int32_t>(i) || p.Parent < -1) return 0;
			if (p.Driver < 0 || p.Driver >= static_cast<int32_t>(driverCount)) return 0;
		}
		for (uint32_t b = 0; b < boneCount; b++)
		{
			const auto& d = bones[b];
			if (d.Head < 0 || d.Head >= static_cast<int32_t>(particleCount) || d.Tail < 0 || d.Tail >= static_cast<int32_t>(particleCount)) return 0;
			if (d.Driver < 0 || d.Driver >= static_cast<int32_t>(driverCount)) return 0;
			if (d.ParentBone >= static_cast<int32_t>(b) || d.ParentBone < -1) return 0;
			if (d.ParentDriver >= static_cast<int32_t>(driverCount) || d.ParentDriver < -1) return 0;
		}
		auto instance = std::make_unique<BoneSimInstance>(particles, particleCount, bones, boneCount, driverCount);
		if (!_free.empty())
		{
			const uint32_t index = _free.back();
			_free.pop_back();
			_instances[index] = std::move(instance);
			return index + 1;
		}
		_instances.push_back(std::move(instance));
		return static_cast<uint32_t>(_instances.size());
	}

	void BoneSimWorld::Destroy(uint32_t handle)
	{
		if (Find(handle) == nullptr) return;
		_instances[handle - 1].reset();
		_free.push_back(handle - 1);
	}

	void BoneSimWorld::Clear()
	{
		_instances.clear();
		_free.clear();
	}

	BoneSimInstance* BoneSimWorld::Find(uint32_t handle) const
	{
		if (handle == 0 || handle > _instances.size()) return nullptr;
		return _instances[handle - 1].get();
	}

	uint32_t BoneSimWorld::Step(const BoneSimFrame* frames, uint32_t count, float dt,
	                            const float* matrices, uint32_t matrixCount, float* outRotations, uint32_t rotationCount)
	{
		const auto start = std::chrono::high_resolution_clock::now();
		uint32_t steps = 0;
		for (uint32_t f = 0; f < count; f++)
		{
			const auto& frame = frames[f];
			auto* instance = Find(frame.Handle);
			if (instance == nullptr) continue;
			if (static_cast<uint64_t>(frame.MatrixOffset) + instance->DriverCount() > matrixCount) continue;
			if (static_cast<uint64_t>(frame.RotationOffset) + instance->BoneCount() > rotationCount) continue;
			steps += instance->Step(matrices + static_cast<size_t>(frame.MatrixOffset) * 12, frame.Flags, frame.Weight, dt,
			                        outRotations + static_cast<size_t>(frame.RotationOffset) * 4);
		}
		_lastSteps = steps;
		_lastMs = std::chrono::duration<float, std::milli>(std::chrono::high_resolution_clock::now() - start).count();
		return steps;
	}

	void BoneSimWorld::GetStats(BoneSimStats* out) const
	{
		if (out == nullptr) return;
		*out = {};
		for (const auto& instance : _instances)
		{
			if (!instance) continue;
			out->Instances++;
			out->Particles += instance->ParticleCount();
			out->Bones += instance->BoneCount();
		}
		out->Steps = _lastSteps;
		out->Milliseconds = _lastMs;
	}
}

/************************************
* End of file
************************************/
