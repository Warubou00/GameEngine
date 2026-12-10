/***********************************************************************************
* @file    boneSim.cpp
* @brief   揺れもの (骨の鎖) の XPBD (v6.3 BP1 / v6.4 BP2)。説明は boneSim.h
* @details 1 サブステップ (Small Steps : 拘束は 1 回ずつ。λ は毎回 0 から) :
*            0. 慣性 (BP2) : 基準の骨のこのサブステップの動き × (1 − 慣性) だけ、粒を一緒に動かす (速さも回す)
*            1. 根元の粒 = アニメーションの位置 (履歴の前後のフレームの間で補間)
*            2. 予測 : 速さ += 重力 × h、減衰、空気の抵抗、位置 += 速さ × h
*            3. 粒の順 (親が先) に : 姿勢へ戻す → 曲げ → 伸び → 角度の制限 → 当たり (線分 → 点)
*               (どれも子の粒だけ動かす = 親は動かない扱い。鎖が根元から毛先へ一度で決まり、伸びない拘束が 1 回で正確に効く)
*            4. 横の拘束 (BP2。となりの鎖の粒どうし。両方動かす) → もう一度 点の当たり
*            5. 速さ = (新しい位置 − 始めの位置) / h、上限で切る
*          0〜1 の値 → XPBD の柔らかさ (コンプライアンス c) : 1 = 0 (固い)、0 = 拘束なし、
*          その間は c = 基準 × (1/s − 1)。粒の質量は 1 kg として、姿勢 / 曲げの s = 0.5 で 約 2 Hz の揺れ
*
* @author  Keigo Onari
* @date    2026/12/10
* @version v_1.1.0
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
#include <intrin.h>

namespace Physics
{
	namespace
	{
		constexpr float PoseBase    = 6.0e-3f;   // 姿勢へ戻す力の基準の柔らかさ (m/N)
		constexpr float BendBase    = 6.0e-3f;   // 曲げ
		constexpr float StretchBase = 1.0e-5f;   // 伸び (ほとんど伸ばさない)。横の拘束も同じ
		constexpr uint32_t MaxPrerollSteps = 240;
		constexpr uint32_t LinkIterations = 8;     // 横の拘束を 1 サブステップで解く回数
		constexpr float DegToRad = 3.14159265358979f / 180.0f;

		// 0〜1 → 柔らかさ c (−1 = 拘束なし)
		float complianceOf(float s, float base)
		{
			if (!(s > 0.0f)) return -1.0f;
			if (s >= 0.9999f) return 0.0f;
			return base * (1.0f / s - 1.0f);
		}

		float clamp01(float v) { return (std::min)((std::max)(v, 0.0f), 1.0f); }

		// 1 / sqrt(x) (SSE の近似 + ニュートン法 1 回。相対の誤差 1e-6 ほど)。x > 0
		inline float rsqrtFast(float x)
		{
			const float y = _mm_cvtss_f32(_mm_rsqrt_ss(_mm_set_ss(x)));
			return y * (1.5f - 0.5f * x * y * y);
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

		// 単位の回転 → q の割合 t (0 = 回さない / 1 = q)。短い方へ
		Quat partial(Quat q, float t)
		{
			if (q.w < 0.0f) q = Quat(-q.x, -q.y, -q.z, -q.w);
			if (t >= 1.0f) return q;
			if (t <= 0.0f) return Quat();
			return normalize(Quat(q.x * t, q.y * t, q.z * t, 1.0f - t + q.w * t));
		}

		Quat nlerp(Quat a, Quat b, float t)
		{
			if (a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0.0f) b = Quat(-b.x, -b.y, -b.z, -b.w);
			return normalize(Quat(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t));
		}

		// 点 p に一番近い 線分 a-b の割合 (0〜1)
		float closestOnSegment(Float3 p, Float3 a, Float3 b)
		{
			const Float3 ab = b - a;
			const float l2 = lengthSq(ab);
			if (l2 < 1e-16f) return 0.0f;
			return clamp01(dot(p - a, ab) / l2);
		}

		// 2 つの線分 p1-q1 / p2-q2 の一番近い所の割合 (s, t)。Ericson "Real-Time Collision Detection" 5.1.9
		void closestSegmentSegment(Float3 p1, Float3 q1, Float3 p2, Float3 q2, float& s, float& t)
		{
			const Float3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
			const float a = lengthSq(d1), e = lengthSq(d2), f = dot(d2, r);
			if (a <= 1e-16f && e <= 1e-16f) { s = t = 0.0f; return; }
			if (a <= 1e-16f) { s = 0.0f; t = clamp01(f / e); return; }
			const float c = dot(d1, r);
			if (e <= 1e-16f) { t = 0.0f; s = clamp01(-c / a); return; }
			const float b = dot(d1, d2), denom = a * e - b * b;
			s = denom > 1e-16f ? clamp01((b * f - c * e) / denom) : 0.0f;
			t = (b * s + f) / e;
			if (t < 0.0f) { t = 0.0f; s = clamp01(-c / a); }
			else if (t > 1.0f) { t = 1.0f; s = clamp01((b - c) / a); }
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
		BoneSimParticleParams defaults{};
		defaults.Stiffness = 0.3f; defaults.Bend = 0.3f; defaults.Stretch = 1.0f; defaults.Damping = 0.5f;
		defaults.GravityScale = 1.0f; defaults.Radius = 0.02f; defaults.LinearInertia = 1.0f; defaults.AngularInertia = 1.0f;
		defaults.ColliderMask = 0xFFFFFFFFu;
		_params.assign(particleCount, defaults);
		_x.resize(particleCount); _v.resize(particleCount); _xOld.resize(particleCount);
		_animCur.resize(particleCount);
		_xStepPrev.resize(particleCount); _aStepPrev.resize(particleCount); _aStep.resize(particleCount); _a.resize(particleCount);
		_boneWorld.resize(boneCount);
		// BP3 : 風の揺らぎの位相。鎖 (根元) ごとにずらし、根元 → 毛先 へ少しずつ遅らせる (波が毛先へ流れる)
		_windPhase.resize(particleCount);
		_windAcc.assign(particleCount, Float3());
		std::vector<uint32_t> depth(particleCount, 0);
		std::vector<int32_t> root(particleCount, 0);
		for (uint32_t i = 0; i < particleCount; i++)
		{
			const int32_t p = _parent[i];
			root[i] = p >= 0 ? root[p] : static_cast<int32_t>(i);
			depth[i] = p >= 0 ? depth[p] + 1 : 0;
			uint32_t hsh = static_cast<uint32_t>(root[i]) * 2654435761u;
			hsh ^= hsh >> 15; hsh *= 2246822519u; hsh ^= hsh >> 13;
			_windPhase[i] = static_cast<float>(hsh & 0xFFFFu) / 65536.0f * 6.2831853f + static_cast<float>(depth[i]) * 0.5f;
		}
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
		if (_settings.ReferenceDriver < -1 || _settings.ReferenceDriver >= static_cast<int32_t>(_driverCount)) _settings.ReferenceDriver = -1;
		if (!(_settings.TeleportDistance >= 0.0f)) _settings.TeleportDistance = 0.0f;
		if (!(_settings.TeleportAngle >= 0.0f)) _settings.TeleportAngle = 0.0f;
		_cachedH = -1.0f;
	}

	void BoneSimInstance::SetParticleParams(const BoneSimParticleParams* params, uint32_t count)
	{
		const uint32_t n = (std::min)(count, ParticleCount());
		for (uint32_t i = 0; i < n; i++) _params[i] = params[i];
		_cachedH = -1.0f;
	}

	uint32_t BoneSimInstance::SetColliders(const BoneSimColliderDesc* colliders, uint32_t count)
	{
		_colliders.clear();
		for (uint32_t c = 0; c < count && colliders != nullptr; c++)
		{
			const auto& d = colliders[c];
			if (d.Driver < 0 || d.Driver >= static_cast<int32_t>(_driverCount) || d.Shape > BoneSimCollider_Plane) continue;
			if (!(d.Radius >= 0.0f) || !(d.HalfHeight >= 0.0f)) continue;
			_colliders.push_back(d);
		}
		// 当たりの形の履歴は、次の Step で今のフレームの形にそろえる (動かした当たりは跳んで移る)
		const size_t n = _colliders.size();
		_colCur.assign(n, ColliderGeom{});
		_col = _colPrevSub = _colStep = _colStepPrev = _colCur;
		_colCenter.assign(n, Float3());
		_colBound.assign(n, 0.0f);
		_colTouched.assign(n, 0);
		for (auto& h : _history) h.Colliders.assign(n, ColliderGeom{});
		_collidersDirty = true;
		return static_cast<uint32_t>(n);
	}

	uint32_t BoneSimInstance::SetLinks(const BoneSimLinkDesc* links, uint32_t count)
	{
		_links.clear();
		const int32_t n = static_cast<int32_t>(ParticleCount());
		for (uint32_t k = 0; k < count && links != nullptr; k++)
		{
			const auto& l = links[k];
			if (l.A < 0 || l.A >= n || l.B < 0 || l.B >= n || l.A == l.B) continue;
			if (_parent[l.A] < 0 && _parent[l.B] < 0) continue;   // 両方とも根元なら動かせない
			_links.push_back(l);
		}
		_linkRest.assign(_links.size(), 0.0f);
		_linkedParticles.clear();
		{
			std::vector<char> mark(ParticleCount(), 0);
			for (const auto& l : _links) { mark[l.A] = 1; mark[l.B] = 1; }
			for (uint32_t i = 0; i < ParticleCount(); i++) if (mark[i] && _parent[i] >= 0) _linkedParticles.push_back(static_cast<int32_t>(i));
		}
		_cachedH = -1.0f;
		return static_cast<uint32_t>(_links.size());
	}

	// 柔らかさ c → α̃ = c / h² (−1 = なし)、減衰 → サブステップごとの倍率、角度の制限、慣性があるか
	void BoneSimInstance::rebuildCompliance(float h)
	{
		const uint32_t n = ParticleCount();
		_stiffC.resize(n); _bendC.resize(n); _stretchC.resize(n); _stiffK.resize(n); _bendK.resize(n); _stretchK.resize(n); _damp.resize(n); _cosLimit.resize(n); _sinLimit.resize(n);
		const float invH2 = 1.0f / (h * h);
		_anyInertia = false;
		for (uint32_t i = 0; i < n; i++)
		{
			const auto& p = _params[i];
			const float s = complianceOf(p.Stiffness, PoseBase);
			const float b = complianceOf(p.Bend, BendBase);
			const float t = complianceOf(p.Stretch, StretchBase);
			_stiffC[i]   = s < 0.0f ? -1.0f : s * invH2;
			_bendC[i]    = b < 0.0f ? -1.0f : b * invH2;
			_stretchC[i] = t < 0.0f ? -1.0f : t * invH2;
			_stiffK[i]   = _stiffC[i] < 0.0f ? 0.0f : 1.0f / (1.0f + _stiffC[i]);
			_bendK[i]    = _bendC[i] < 0.0f ? 0.0f : 1.0f / (1.0f + _bendC[i]);
			_stretchK[i] = _stretchC[i] < 0.0f ? 0.0f : 1.0f / (1.0f + _stretchC[i]);
			const float keep = (std::max)(1.0e-4f, 1.0f - clamp01(p.Damping));
			_damp[i] = std::pow(keep, h);
			if (p.AngleLimit > 0.0f && p.AngleLimit < 180.0f)
			{
				_cosLimit[i] = std::cos(p.AngleLimit * DegToRad);
				_sinLimit[i] = std::sin(p.AngleLimit * DegToRad);
			}
			else { _cosLimit[i] = -2.0f; _sinLimit[i] = 0.0f; }
			if (_parent[i] >= 0 && (clamp01(p.LinearInertia) < 1.0f || clamp01(p.AngularInertia) < 1.0f)) _anyInertia = true;
		}
		if (_settings.ReferenceDriver < 0) _anyInertia = false;
		_linkC.resize(_links.size());
		for (size_t k = 0; k < _links.size(); k++)
		{
			const float c = complianceOf(_links[k].Stiffness, StretchBase);
			_linkC[k] = c < 0.0f ? -1.0f : c * invH2;
		}
		_cachedH = h;
	}

	void BoneSimInstance::computeAnimated(const float* matrices)
	{
		const uint32_t n = ParticleCount();
		for (uint32_t i = 0; i < n; i++) _animCur[i] = transformPoint(matrices + static_cast<size_t>(_driver[i]) * 12, _offset[i]);
		for (size_t c = 0; c < _colliders.size(); c++)
		{
			const auto& d = _colliders[c];
			const float* m = matrices + static_cast<size_t>(d.Driver) * 12;
			const Float3 center = transformPoint(m, Float3(d.Position[0], d.Position[1], d.Position[2]));
			const Quat rot = normalize(rotationOf(m) * normalize(Quat(d.Rotation[0], d.Rotation[1], d.Rotation[2], d.Rotation[3])));
			const Float3 up = rotate(rot, Float3(0.0f, 1.0f, 0.0f));
			auto& g = _colCur[c];
			if (d.Shape == BoneSimCollider_Capsule) { g.a = center - up * d.HalfHeight; g.b = center + up * d.HalfHeight; }
			else if (d.Shape == BoneSimCollider_Plane) { g.a = center; g.b = up; }
			else { g.a = center; g.b = center; }
		}
		if (_settings.ReferenceDriver >= 0)
		{
			const float* m = matrices + static_cast<size_t>(_settings.ReferenceDriver) * 12;
			_refPosCur = Float3(m[9], m[10], m[11]);
			_refRotCur = rotationOf(m);
		}
		else { _refPosCur = Float3(); _refRotCur = Quat(); }
		if (_collidersDirty && _initialized)
		{
			// SetColliders の後 : 履歴 / 刻みの当たりを今の形にそろえる
			for (uint32_t k = 0; k < _historyCount; k++) _history[(_historyStart + k) % HistoryCapacity].Colliders = _colCur;
			_col = _colPrevSub = _colStep = _colStepPrev = _colCur;
		}
		_collidersDirty = false;
	}

	void BoneSimInstance::reset()
	{
		_x = _animCur;
		std::fill(_v.begin(), _v.end(), Float3());
		_xOld = _animCur;
		_xStepPrev = _animCur;
		_aStepPrev = _animCur;
		_aStep = _animCur;
		_a = _animCur;
		_col = _colPrevSub = _colStep = _colStepPrev = _colCur;
		_refPos = _refPosPrevSub = _refPosCur;
		_refRot = _refRotPrevSub = _refRotCur;
		_clock = 0.0;
		_simTime = 0.0;
		_historyCount = 0;
		pushHistory(0.0);
		_initialized = true;
	}

	// アニメーションの位置の履歴に今のフレームを足す (古い物は上書き)
	void BoneSimInstance::pushHistory(double time)
	{
		if (_history.empty()) _history.resize(HistoryCapacity);
		if (_historyCount == HistoryCapacity) { _historyStart = (_historyStart + 1) % HistoryCapacity; _historyCount--; }
		auto& entry = _history[(_historyStart + _historyCount) % HistoryCapacity];
		entry.Time = time;
		entry.Positions = _animCur;
		entry.Colliders = _colCur;
		entry.RefPos = _refPosCur;
		entry.RefRot = _refRotCur;
		_historyCount++;
	}

	// 時刻 time のアニメーションの位置 / 当たり / 基準を _a / _col / _ref に (履歴の前後の 2 つのフレームの間を直線で。範囲の外は端の値)
	void BoneSimInstance::sampleAnimated(double time)
	{
		const HistoryEntry* a = &_history[_historyStart];
		const HistoryEntry* b = a;
		float t = 0.0f;
		if (_historyCount > 1 && time > a->Time)
		{
			for (uint32_t k = 1; k < _historyCount; k++)
			{
				b = &_history[(_historyStart + k) % HistoryCapacity];
				if (time > b->Time && k + 1 < _historyCount) continue;
				a = &_history[(_historyStart + k - 1) % HistoryCapacity];
				const double span = b->Time - a->Time;
				t = clamp01(span > 1e-12 ? static_cast<float>((time - a->Time) / span) : 1.0f);
				break;
			}
		}
		const uint32_t n = ParticleCount();
		for (uint32_t i = 0; i < n; i++) _a[i] = lerp3(a->Positions[i], b->Positions[i], t);
		for (size_t c = 0; c < _colliders.size(); c++)
		{
			_col[c].a = lerp3(a->Colliders[c].a, b->Colliders[c].a, t);
			_col[c].b = lerp3(a->Colliders[c].b, b->Colliders[c].b, t);
			if (_colliders[c].Shape == BoneSimCollider_Plane) { Float3 nrm; if (unit(_col[c].b, nrm)) _col[c].b = nrm; }
		}
		_refPos = lerp3(a->RefPos, b->RefPos, t);
		_refRot = nlerp(a->RefRot, b->RefRot, t);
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

	// BP2 : 慣性。前のサブステップ → このサブステップ の基準の動きの (1 − 慣性) だけ粒を一緒に動かす
	//   (慣性 0 = キャラと一緒に動く = 一定の速さで動いても止まっている時と同じ形 / 1 = 世界の中で動く = 走り出すとなびく)
	void BoneSimInstance::applyInertia()
	{
		const Float3 p0 = _refPosPrevSub;
		const Float3 moved = _refPos - p0;
		const Quat dq = normalize(_refRot * conjugate(_refRotPrevSub));
		const bool turned = dq.x * dq.x + dq.y * dq.y + dq.z * dq.z > 1e-14f;
		const uint32_t n = ParticleCount();
		float cachedFa = -1.0f;
		Quat q;
		for (uint32_t i = 0; i < n; i++)
		{
			if (_parent[i] < 0) continue;
			const float fl = 1.0f - clamp01(_params[i].LinearInertia);
			const float fa = turned ? 1.0f - clamp01(_params[i].AngularInertia) : 0.0f;
			if (fl <= 0.0f && fa <= 0.0f) continue;
			Float3 rel = _x[i] - p0;
			if (fa > 0.0f)
			{
				if (fa != cachedFa) { q = partial(dq, fa); cachedFa = fa; }   // 同じグループの粒は同じ値 (並びが続く)
				rel = rotate(q, rel);
				_v[i] = rotate(q, _v[i]);
			}
			_x[i] = p0 + rel + moved * fl;
		}
	}

	// BP2 : テレポート (KeepShape)。基準が from → to へ動いたのと同じ動きで、状態と履歴の全部を移す (形と速さを保つ)
	void BoneSimInstance::teleport(Float3 fromPos, Quat fromRot, Float3 toPos, Quat toRot)
	{
		const Quat dq = normalize(toRot * conjugate(fromRot));
		auto point = [&](Float3 p) { return toPos + rotate(dq, p - fromPos); };
		auto points = [&](std::vector<Float3>& list) { for (auto& p : list) p = point(p); };
		auto geoms = [&](std::vector<ColliderGeom>& list)
		{
			for (size_t c = 0; c < list.size() && c < _colliders.size(); c++)
			{
				list[c].a = point(list[c].a);
				list[c].b = _colliders[c].Shape == BoneSimCollider_Plane ? rotate(dq, list[c].b) : point(list[c].b);
			}
		};
		points(_x); points(_xOld); points(_xStepPrev); points(_aStep); points(_aStepPrev); points(_a);
		for (auto& v : _v) v = rotate(dq, v);
		geoms(_col); geoms(_colPrevSub); geoms(_colStep); geoms(_colStepPrev);
		_refPos = point(_refPos); _refRot = normalize(dq * _refRot);
		_refPosPrevSub = point(_refPosPrevSub); _refRotPrevSub = normalize(dq * _refRotPrevSub);
		for (uint32_t k = 0; k < _historyCount; k++)
		{
			auto& h = _history[(_historyStart + k) % HistoryCapacity];
			points(h.Positions);
			geoms(h.Colliders);
			h.RefPos = point(h.RefPos);
			h.RefRot = normalize(dq * h.RefRot);
		}
	}

	// BP2 : 粒 i を当たりの外 (内側の当たりは中) へ出す。摩擦は当たりの動きに対する横の動きを減らす
	bool BoneSimInstance::collidePoint(uint32_t i, float radius)
	{
		const auto& prm = _params[i];
		bool any = false;
		const size_t count = _colliders.size();
		uint64_t mask = _pointMask[i];
		for (size_t c = 0; c < count; c++)
		{
			// 刻みの初めに選んだ近い当たりだけ (64 番より後は全部見る)
			if (c < 64)
			{
				if (mask == 0) { c = 63; continue; }
				unsigned long bit;
				_BitScanForward64(&bit, mask);
				c = bit;
				mask &= mask - 1;
				if (c >= count) break;
			}
			const auto& d = _colliders[c];
			if ((d.GroupMask & prm.ColliderMask) == 0) continue;
			// 大まかな判定 : 当たりを包む球より遠ければ飛ばす (内側 / 平面は除く)
			if (d.Shape != BoneSimCollider_Plane && (d.Flags & BoneSimCollider_Inside) == 0)
			{
				const float reach = _colBound[c] + radius;
				if (lengthSq(_x[i] - _colCenter[c]) > reach * reach) continue;
			}
			const auto& g = _col[c];
			Float3 p = _x[i], normal, contact, contactPrev;
			bool hit = false;
			if (d.Shape == BoneSimCollider_Plane)
			{
				const float dist = dot(p - g.a, g.b) - radius;
				if (dist < 0.0f) { p = p - g.b * dist; normal = g.b; contact = g.a; contactPrev = _colPrevSub[c].a; hit = true; }
			}
			else
			{
				const float s = closestOnSegment(p, g.a, g.b);
				const Float3 center = lerp3(g.a, g.b, s);
				const Float3 delta = p - center;
				const float len = std::sqrt(lengthSq(delta));
				const float R = d.Radius;
				Float3 n;
				if (len > 1e-9f) n = delta * (1.0f / len);
				else if (!unit(_xOld[i] - center, n)) n = Float3(0.0f, 1.0f, 0.0f);
				if ((d.Flags & BoneSimCollider_Inside) != 0)
				{
					const float limit = (std::max)(R - radius, 0.0f);
					if (len > limit) { p = center + n * limit; normal = -n; hit = true; }
				}
				else if (len < R + radius) { p = center + n * (R + radius); normal = n; hit = true; }
				if (hit) { contact = center; contactPrev = lerp3(_colPrevSub[c].a, _colPrevSub[c].b, s); }
			}
			if (!hit) continue;
			if (prm.Friction > 0.0f)
			{
				const Float3 rel = (p - _xOld[i]) - (contact - contactPrev);
				const Float3 tangent = rel - normal * dot(rel, normal);
				p = p - tangent * clamp01(prm.Friction);
			}
			_x[i] = p;
			_contacts++;
			_colTouched[c] = 1;
			any = true;
		}
		return any;
	}

	// BP2 : 親の粒 → 粒 i の線分を 球 / カプセルの外へ (線分の中ほどが当たった時。端は点の当たり)。動かすのは子の粒だけ
	bool BoneSimInstance::collideSegment(uint32_t i)
	{
		const int32_t parent = _parent[i];
		if (parent < 0) return false;
		const auto& prm = _params[i];
		const float rP = _params[parent].Radius, rX = prm.Radius;
		bool any = false;
		const size_t count = _colliders.size();
		uint64_t mask = _segmentMask[i];
		if (mask == 0 && count <= 64) return false;
		const Float3 P = _x[parent];
		float half = -1.0f;
		for (size_t c = 0; c < count; c++)
		{
			if (c < 64)
			{
				if (mask == 0) { c = 63; continue; }
				unsigned long bit;
				_BitScanForward64(&bit, mask);
				c = bit;
				mask &= mask - 1;
				if (c >= count) break;
			}
			const auto& d = _colliders[c];
			if ((d.GroupMask & prm.ColliderMask) == 0 || d.Shape == BoneSimCollider_Plane || (d.Flags & BoneSimCollider_Inside) != 0) continue;
			const auto& g = _col[c];
			const Float3 X = _x[i];
			// 大まかな判定 : 線分を包む球と、当たりを包む球。
			// 線分が 当たりの半径 + 粒の半径 より短ければ、両端の点の当たりで足りる (中ほどが入れる深さは半径の 13 % まで) ので飛ばす
			{
				if (half < 0.0f) half = std::sqrt(lengthSq(X - P)) * 0.5f;
				if (half * 2.0f <= d.Radius + (std::min)(rP, rX)) continue;
				const float reach = _colBound[c] + half + (std::max)(rP, rX);
				if (lengthSq((P + X) * 0.5f - _colCenter[c]) > reach * reach) continue;
			}
			float s, t;
			closestSegmentSegment(P, X, g.a, g.b, s, t);
			if (s <= 0.02f || s >= 0.98f) continue;
			const Float3 q = lerp3(P, X, s);
			const Float3 center = lerp3(g.a, g.b, t);
			const Float3 delta = q - center;
			const float len = std::sqrt(lengthSq(delta));
			const float need = d.Radius + rP + (rX - rP) * s;
			if (len >= need || len < 1e-9f) continue;
			const Float3 push = delta * ((need - len) / len);
			// 子を押して線分を回す (根元の近くが当たると 1 / s 倍に押す)。v7.0 BP6 : 押した後に親からの長さを元に戻す
			//   (戻さないと根元の近くの当たりで骨が 1.6 倍まで伸びた。長さを保てば押した分は向きの変化になる)
			const Float3 moved = X + push * (std::min)(1.0f / s, 4.0f);
			const float before2 = lengthSq(X - P), after2 = lengthSq(moved - P);
			_x[i] = after2 > 1e-18f ? P + (moved - P) * std::sqrt(before2 / after2) : moved;
			half = -1.0f;
			_contacts++;
			_colTouched[c] = 1;
			any = true;
		}
		return any;
	}

	// BP3 : 刻みの初めに、粒ごとに「この刻みの間に当たりうる当たり」を選ぶ (64 個までのビット)。
	//   当たり : 刻みの初め (_colPrevSub) と終わり (_col) の形を包む球。粒 : 今の位置から、刻みの終わりのアニメーションの位置 /
	//   姿勢の目標 (親の今の位置 + アニメーションの骨) までと、速さで動ける距離を包む球。線分は 親と自分の球を包む球
	//   呼ぶ前に sampleAnimated(刻みの終わり) で _a / _col を終わりの値にしておく
	void BoneSimInstance::buildCandidates(float stepTime)
	{
		const uint32_t n = ParticleCount();
		const size_t count = (std::min)(_colliders.size(), static_cast<size_t>(64));
		_pointMask.resize(n);
		_segmentMask.resize(n);
		_candidateReach.resize(n);
		if (count == 0) return;
		for (size_t c = 0; c < count; c++)
		{
			const auto& p0 = _colPrevSub[c];
			const auto& p1 = _col[c];
			const Float3 c0 = (p0.a + p0.b) * 0.5f, c1 = (p1.a + p1.b) * 0.5f;
			_colCenter[c] = (c0 + c1) * 0.5f;
			_colBound[c] = _colliders[c].Radius + (std::max)(std::sqrt(lengthSq(p0.b - p0.a)), std::sqrt(lengthSq(p1.b - p1.a))) * 0.5f +
			               std::sqrt(lengthSq(c1 - c0)) * 0.5f;
		}
		uint64_t always = 0;   // 平面 / 内側はいつも
		for (size_t c = 0; c < count; c++)
			if (_colliders[c].Shape == BoneSimCollider_Plane || (_colliders[c].Flags & BoneSimCollider_Inside) != 0) always |= 1ull << c;
		const float travel = stepTime * 1.5f;
		for (uint32_t i = 0; i < n; i++)
		{
			const int32_t parent = _parent[i];
			if (parent < 0) { _candidateReach[i] = 0.0f; _pointMask[i] = 0; _segmentMask[i] = 0; continue; }
			const Float3 xi = _x[i];
			const Float3 target = _x[parent] + (_a[i] - _a[parent]);
			const float reach = std::sqrt((std::max)(lengthSq(_a[i] - xi), lengthSq(target - xi))) + std::sqrt(lengthSq(_v[i])) * travel + 0.02f;
			_candidateReach[i] = reach;
			const float r = reach + _params[i].Radius;
			uint64_t m = always;
			for (size_t c = 0; c < count; c++)
			{
				const float lim = r + _colBound[c];
				if (lengthSq(xi - _colCenter[c]) <= lim * lim) m |= 1ull << c;
			}
			_pointMask[i] = m;
		}
		for (uint32_t i = 0; i < n; i++)
		{
			const int32_t parent = _parent[i];
			if (parent < 0 || (_params[i].Flags & BoneSimParticle_SegmentCollision) == 0) { _segmentMask[i] = 0; continue; }
			const Float3 mid = (_x[i] + _x[parent]) * 0.5f;
			const float r = std::sqrt(lengthSq(_x[i] - _x[parent])) * 0.5f + (std::max)(_candidateReach[i], _candidateReach[parent]) +
			                (std::max)(_params[i].Radius, _params[parent].Radius);
			uint64_t m = 0;
			for (size_t c = 0; c < count; c++)
			{
				if (((always >> c) & 1ull) != 0) continue;
				const float lim = r + _colBound[c];
				if (lengthSq(mid - _colCenter[c]) <= lim * lim) m |= 1ull << c;
			}
			_segmentMask[i] = m;
		}
	}

	// 1 サブステップ (_a / _col / _ref = このサブステップの終わりの時刻の値)
	// extraKeep : 速さに追加で掛ける倍率 (Reset の後の先に解く間だけ 1 未満 = 早く落ち着かせる)
	void BoneSimInstance::substep(float h, float extraKeep)
	{
		const uint32_t n = ParticleCount();
		const Float3 gravity(_settings.Gravity[0], _settings.Gravity[1], _settings.Gravity[2]);
		const bool colliders = !_colliders.empty();

		// 0. 慣性
		if (_anyInertia) applyInertia();
		// 当たりを包む球 (大まかな判定)
		for (size_t c = 0; c < _colliders.size(); c++)
		{
			_colCenter[c] = (_col[c].a + _col[c].b) * 0.5f;
			_colBound[c] = _colliders[c].Radius + std::sqrt(lengthSq(_col[c].b - _col[c].a)) * 0.5f;
		}

		// 1-2. 根元を合わせる / 予測
		for (uint32_t i = 0; i < n; i++)
		{
			if (_parent[i] < 0) { _x[i] = _a[i]; _xOld[i] = _a[i]; _v[i] = Float3(); continue; }
			const auto& p = _params[i];
			Float3 v = _v[i] + gravity * (p.GravityScale * h);
			if (_windOn) v = v + _windAcc[i] * h;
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
			if (_stiffK[i] > 0.0f)
			{
				const Float3 target = _x[parent] + (_a[i] - _a[parent]);
				_x[i] = _x[i] + (target - _x[i]) * _stiffK[i];
			}
			// 曲げ : 親の親との距離 = アニメーションの姿勢の距離。(len − rest) / (len (1 + c)) = (1 − rest / len) × k
			const int32_t grand = _grand[i];
			if (grand >= 0 && _bendK[i] > 0.0f)
			{
				const Float3 d = _x[i] - _x[grand];
				const float l2 = lengthSq(d);
				if (l2 > 1e-18f)
				{
					const float r2 = lengthSq(_a[i] - _a[grand]);
					const float rest = r2 > 0.0f ? r2 * rsqrtFast(r2) : 0.0f;
					_x[i] = _x[i] - d * ((1.0f - rest * rsqrtFast(l2)) * _bendK[i]);
				}
			}
			// 伸び : 親との距離 = 骨の長さ (アニメーションの姿勢)
			if (_stretchK[i] > 0.0f)
			{
				const Float3 d = _x[i] - _x[parent];
				const float l2 = lengthSq(d);
				if (l2 > 1e-18f)
				{
					const float r2 = lengthSq(_a[i] - _a[parent]);
					const float rest = r2 > 0.0f ? r2 * rsqrtFast(r2) : 0.0f;
					_x[i] = _x[i] - d * ((1.0f - rest * rsqrtFast(l2)) * _stretchK[i]);
				}
			}
			// 角度の制限 (BP2) : アニメーションの向き (親 → 自分) から AngleLimit の円錐の中へ (長さは保つ)
			if (_cosLimit[i] > -1.5f)
			{
				Float3 axis, dir;
				const Float3 d = _x[i] - _x[parent];
				const Float3 ad = _a[i] - _a[parent];
				// 先に sqrt 1 つで「円錐の中か」を見る (中なら何もしない)
				const float dd = dot(d, ad);
				const float lim = _cosLimit[i] * std::sqrt(lengthSq(d) * lengthSq(ad));
				if (dd < lim && unit(ad, axis) && unit(d, dir))
				{
					const float cosA = dot(dir, axis);
					if (cosA < _cosLimit[i])
					{
						Float3 perp;
						const Float3 limited = unit(dir - axis * cosA, perp) ? axis * _cosLimit[i] + perp * _sinLimit[i] : axis;
						_x[i] = _x[parent] + limited * std::sqrt(lengthSq(d));
					}
				}
			}
			// 当たり (BP2) : 線分 (中ほど) → 点
			if (colliders)
			{
				if ((_params[i].Flags & BoneSimParticle_SegmentCollision) != 0) collideSegment(i);
				collidePoint(i, _params[i].Radius);
			}
		}

		// 4. 横の拘束 (BP2) : 距離を アニメーションの距離 × [Min, Max] へ (根元の粒は動かさない)。
		//    輪になった組は 1 回では前の組を崩すので、LinkIterations 回まわす
		if (!_links.empty())
		{
			const size_t linkCount = _links.size();
			for (size_t k = 0; k < linkCount; k++) _linkRest[k] = std::sqrt(lengthSq(_a[_links[k].B] - _a[_links[k].A]));
			for (uint32_t iteration = 0; iteration < LinkIterations; iteration++)
			{
				bool moved = false;
				// 向きを毎回入れ替える (前 → 後 / 後 → 前。輪の組が早く落ち着く)
				const bool backward = (iteration & 1u) != 0;
				for (size_t q = 0; q < linkCount; q++)
				{
					const size_t k = backward ? linkCount - 1 - q : q;
					if (_linkC[k] < 0.0f) continue;
					const auto& l = _links[k];
					const Float3 d = _x[l.B] - _x[l.A];
					const float len2 = lengthSq(d);
					const float lo = _linkRest[k] * l.MinRatio, hi = _linkRest[k] * l.MaxRatio;
					if (len2 >= lo * lo && len2 <= hi * hi) continue;   // 範囲の中 (sqrt を使わずに)
					const float len = std::sqrt(len2);
					if (len < 1e-9f) continue;
					const float C = len < lo ? len - lo : len - hi;
					const float wA = _parent[l.A] < 0 ? 0.0f : 1.0f, wB = _parent[l.B] < 0 ? 0.0f : 1.0f;
					const float dl = C / (wA + wB + _linkC[k]);
					const Float3 nrm = d * (1.0f / len);
					_x[l.A] = _x[l.A] + nrm * (wA * dl);
					_x[l.B] = _x[l.B] - nrm * (wB * dl);
					moved = true;
				}
				if (!moved) break;   // 全部の組が範囲の中
			}
			// v7.0 BP6 : 横の拘束で動いた粒だけ、親との距離を骨の長さの 1.1 倍までに抑える (横に引かれて骨が 1.3 倍まで伸びていた。
			//   長さを元に戻し切ると、横の組の効きが落ちる) と、もう一度 点の当たり
			for (int32_t i : _linkedParticles)
			{
				const int32_t parent = _parent[i];
				if (parent < 0 || _stretchK[i] <= 0.0f) continue;
				const Float3 d = _x[i] - _x[parent];
				const float l2 = lengthSq(d);
				const float r2 = lengthSq(_a[i] - _a[parent]);
				const float maxLen2 = r2 * 1.21f;
				if (l2 <= maxLen2 || l2 <= 1e-18f) continue;
				_x[i] = _x[parent] + d * std::sqrt(maxLen2 / l2);
			}
			if (colliders)
				for (int32_t i : _linkedParticles) collidePoint(static_cast<uint32_t>(i), _params[i].Radius);
		}

		// BP5 : つかんだ粒 (エディターで引っ張る) は目標の位置へ (速さは下で位置の差から出る = 離すと飛ぶ)
		if (_pin >= 0 && _pin < static_cast<int32_t>(n) && _parent[_pin] >= 0) _x[_pin] = _pinTarget;

		// 5. 速さ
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
		_colPrevSub = _col;
		_refPosPrevSub = _refPos;
		_refRotPrevSub = _refRot;
	}

	// BP3 : このインスタンスに届く風を選ぶ (アニメーションの粒を包む球と、風の範囲の球が重なる物)
	void BoneSimInstance::selectWinds(const BoneSimWindField* winds, uint32_t windCount)
	{
		_winds = winds;
		_windIndex.clear();
		if (windCount == 0 || winds == nullptr || _animCur.empty()) { _windOn = false; return; }
		Float3 lo = _animCur[0], hi = _animCur[0];
		for (const auto& p : _animCur)
		{
			lo = Float3((std::min)(lo.x, p.x), (std::min)(lo.y, p.y), (std::min)(lo.z, p.z));
			hi = Float3((std::max)(hi.x, p.x), (std::max)(hi.y, p.y), (std::max)(hi.z, p.z));
		}
		const Float3 center = (lo + hi) * 0.5f;
		const float radius = std::sqrt(lengthSq(hi - lo)) * 0.5f + 0.5f;
		for (uint32_t w = 0; w < windCount; w++)
		{
			const auto& f = winds[w];
			if (f.Strength == 0.0f) continue;
			const float lim = f.Reach + radius;
			if (f.Reach >= 0.0f && lengthSq(center - f.Center) > lim * lim) continue;
			_windIndex.push_back(w);
		}
		bool any = false;
		for (const auto& p : _params) if (p.WindScale != 0.0f) { any = true; break; }
		_windOn = any && !_windIndex.empty();
	}

	// BP3 : 粒ごとの風の加速度 (刻みの初めの位置と時刻で。刻みの間は同じ)
	void BoneSimInstance::computeWind(double time, float frameScale)
	{
		const uint32_t n = ParticleCount();
		const float t = static_cast<float>(std::fmod(time, 1000.0));
		for (uint32_t i = 0; i < n; i++)
		{
			const auto& prm = _params[i];
			if (_parent[i] < 0 || prm.WindScale == 0.0f) { _windAcc[i] = Float3(); continue; }
			const Float3 p = _x[i];
			Float3 acc;
			for (uint32_t w : _windIndex)
			{
				const auto& f = _winds[w];
				const Float3 offset = p - f.Center;
				float u = 0.0f;
				if (f.Shape == 0u)
				{
					u = std::sqrt(lengthSq(offset)) / (std::max)(f.Radius, 1e-4f);
					if (u > 1.0f) continue;
				}
				else if (f.Shape == 1u)
				{
					const Float3 local = rotate(f.Inverse, offset);
					u = (std::max)((std::max)(std::fabs(local.x) / f.Size.x, std::fabs(local.y) / f.Size.y), std::fabs(local.z) / f.Size.z);
					if (u > 1.0f) continue;
				}
				const float weight = f.Strength * (1.0f - clamp01(f.Falloff) * clamp01(u));
				if (f.Kind == 0u) acc = acc + f.Forward * weight;
				else if (f.Kind == 1u)
				{
					Float3 dir;
					if (unit(offset, dir)) acc = acc - dir * weight;
				}
				else
				{
					const Float3 radial = offset - f.Up * dot(offset, f.Up);
					const float len = std::sqrt(lengthSq(radial));
					if (len > 1e-4f)
					{
						Float3 swirl;
						if (unit(cross(f.Up, radial), swirl)) acc = acc + swirl * weight;
						acc = acc - radial * (f.Pull / len);
					}
				}
			}
			// 揺らぎ : 2 つの正弦波 (0.7 Hz と 1.9 Hz) を鎖ごとの位相で。1 + Turbulence × (−1〜1)
			const float phase = _windPhase[i];
			const float noise = 0.6f * std::sin(t * 4.398f + phase) + 0.4f * std::sin(t * 11.94f + phase * 1.7f);
			_windAcc[i] = acc * (prm.WindScale * frameScale * (1.0f + prm.WindTurbulence * noise));
		}
	}

	uint32_t BoneSimInstance::Step(const float* matrices, uint32_t flags, float weight, float dt, float* outRotations,
	                               uint32_t rateDivisor, float windScale, const BoneSimWindField* winds, uint32_t windCount)
	{
		computeAnimated(matrices);
		selectWinds(winds, windCount);
		if (windScale == 0.0f) _windOn = false;
		const float stepTime = static_cast<float>((std::max)(rateDivisor, 1u)) / _settings.Rate;
		const uint32_t substeps = _settings.Substeps;
		const float h = stepTime / static_cast<float>(substeps);
		if (h != _cachedH) rebuildCompliance(h);
		_contacts = 0;
		std::fill(_colTouched.begin(), _colTouched.end(), static_cast<uint8_t>(0));
		_teleported = false;

		bool doReset = !_initialized || (flags & BoneSimFlag_Reset) != 0;
		// テレポート (BP2) : 基準が 1 フレームで遠く / 大きく動いた (か Teleport の印)
		if (!doReset && _settings.ReferenceDriver >= 0 && _historyCount > 0)
		{
			const auto& last = _history[(_historyStart + _historyCount - 1) % HistoryCapacity];
			const bool forced = (flags & BoneSimFlag_Teleport) != 0;
			const float dist = std::sqrt(lengthSq(_refPosCur - last.RefPos));
			const float qd = std::fabs(last.RefRot.x * _refRotCur.x + last.RefRot.y * _refRotCur.y + last.RefRot.z * _refRotCur.z + last.RefRot.w * _refRotCur.w);
			const float angle = 2.0f * std::acos((std::min)(qd, 1.0f)) / DegToRad;
			const bool far = (_settings.TeleportDistance > 0.0f && dist > _settings.TeleportDistance) ||
			                 (_settings.TeleportAngle > 0.0f && angle > _settings.TeleportAngle);
			if (forced || far)
			{
				if (!forced && _settings.TeleportMode == 1u) doReset = true;
				else teleport(last.RefPos, last.RefRot, _refPosCur, _refRotCur);
				_teleported = true;
			}
		}

		uint32_t steps = 0;
		if (doReset)
		{
			// Reset : アニメーションの姿勢から、止まった姿勢のまま PrerollTime だけ解いて落ち着かせる
			//   (速さを強く減らしながら = 1 秒で 1/10000。垂れて止まった形から始まる)
			reset();
			_pointMask.assign(ParticleCount(), ~0ull);
			_segmentMask.assign(ParticleCount(), ~0ull);
			if (_windOn) computeWind(0.0, windScale);
			const uint32_t preroll = (std::min)(MaxPrerollSteps, static_cast<uint32_t>(_settings.PrerollTime * _settings.Rate + 0.5f));
			const float settle = std::pow(1.0e-4f, h);
			for (uint32_t s = 0; s < preroll; s++)
				for (uint32_t j = 0; j < substeps; j++) substep(h, settle);
			std::fill(_v.begin(), _v.end(), Float3());
			_xStepPrev = _x;
		}
		else if (dt > 0.0f)
		{
			// 時計 : このフレームの終わり = _clock。解いた時刻 _simTime は (_clock − 1 刻み, _clock] に入るまで進める。
			// 刻みの中のアニメーションの位置 / 当たり / 基準は、その時刻を挟む前後のフレームの間で補間する (履歴)
			_clock += dt;
			pushHistory(_clock);
			const double step = static_cast<double>(stepTime);
			while (_simTime + step <= _clock + 1e-9 && steps < _settings.MaxSteps)
			{
				_xStepPrev = _x;
				_aStepPrev = _aStep;
				_colStepPrev = _colStep;
				if (!_colliders.empty())
				{
					sampleAnimated(_simTime + step);
					buildCandidates(stepTime);
				}
				if (_windOn) computeWind(_simTime, windScale);
				for (uint32_t j = 1; j <= substeps; j++)
				{
					sampleAnimated(_simTime + static_cast<double>(h) * j);
					substep(h, 1.0f);
				}
				_aStep = _a;
				_colStep = _col;
				_simTime += step;
				steps++;
			}
			// 刻みの上限を超えた時間は捨てる (止まった後に何十刻みも解かない)
			if (_simTime + step <= _clock) _simTime = _clock - step * 0.999;
			pruneHistory();
		}
		// 描画の時刻 = _clock − 1 刻み (前の刻み → 今の刻み の間)
		_alpha = clamp01(static_cast<float>((_clock - _simTime) / static_cast<double>(stepTime)));

		// 骨の回転 : 遅れた時刻の アニメーションの向き → 解いた向き の回転を、今のアニメーションの世界の回転に掛ける
		const float w = clamp01(weight);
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
		_lastSteps = steps;
		_winds = nullptr;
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

	uint32_t BoneSimInstance::GetColliders(float* out, uint32_t capacity) const
	{
		const uint32_t n = (std::min)(capacity, static_cast<uint32_t>(_colliders.size()));
		for (uint32_t c = 0; c < n; c++)
		{
			const auto& d = _colliders[c];
			Float3 a = lerp3(_colStepPrev[c].a, _colStep[c].a, _alpha);
			Float3 b = lerp3(_colStepPrev[c].b, _colStep[c].b, _alpha);
			if (d.Shape == BoneSimCollider_Plane) { Float3 nrm; if (unit(b, nrm)) b = nrm; }
			float* o = out + static_cast<size_t>(c) * 8;
			o[0] = a.x; o[1] = a.y; o[2] = a.z; o[3] = b.x; o[4] = b.y; o[5] = b.z; o[6] = d.Radius;
			o[7] = static_cast<float>(d.Shape + d.Flags * 4u + (c < _colTouched.size() && _colTouched[c] ? 8u : 0u));   // BP5 : 8 = 前の Step で押し出した
		}
		return n;
	}

	void BoneSimInstance::SetPin(int32_t particle, Float3 target)
	{
		_pin = particle;
		_pinTarget = target;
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
		_winds.clear();
		_jobs.reset();   // スレッドを止める (Physics_Shutdown)
	}

	// BP3 : 世界の風 (毎フレーム C# が送る。64 個まで)
	void BoneSimWorld::SetWind(const BoneSimWind* winds, uint32_t count)
	{
		_winds.clear();
		for (uint32_t w = 0; w < count && w < 64 && winds != nullptr; w++)
		{
			const auto& d = winds[w];
			BoneSimWindField f{};
			f.Kind = d.Kind; f.Shape = d.Shape; f.Strength = d.Strength; f.Radius = d.Radius; f.Falloff = d.Falloff; f.Pull = d.Pull;
			f.Center = Float3(d.Position[0], d.Position[1], d.Position[2]);
			f.Size = Float3((std::max)(std::fabs(d.Size[0]) * 0.5f, 1e-4f), (std::max)(std::fabs(d.Size[1]) * 0.5f, 1e-4f), (std::max)(std::fabs(d.Size[2]) * 0.5f, 1e-4f));
			Quat q(d.Rotation[0], d.Rotation[1], d.Rotation[2], d.Rotation[3]);
			if (q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w < 1e-12f) q = Quat();
			f.Rotation = normalize(q);
			f.Inverse = conjugate(f.Rotation);
			f.Forward = rotate(f.Rotation, Float3(0.0f, 0.0f, 1.0f));
			f.Up = rotate(f.Rotation, Float3(0.0f, 1.0f, 0.0f));
			f.Reach = f.Shape == 0u ? f.Radius : f.Shape == 1u ? std::sqrt(lengthSq(f.Size)) : -1.0f;
			_winds.push_back(f);
		}
	}

	// BP3 : 並列の追加のスレッドの数 (-1 = 自動 = 論理コア − 1、7 まで)。Step の外で呼ぶ
	void BoneSimWorld::SetWorkers(int32_t count)
	{
		_workers = count;
		if (_jobs) _jobs->SetWorkers(workerCount());
	}

	BoneSimInstance* BoneSimWorld::Find(uint32_t handle) const
	{
		if (handle == 0 || handle > _instances.size()) return nullptr;
		return _instances[handle - 1].get();
	}

	uint32_t BoneSimWorld::workerCount() const
	{
		if (_workers >= 0) return (std::min)(static_cast<uint32_t>(_workers), 63u);
		const uint32_t cores = std::thread::hardware_concurrency();
		return cores > 1 ? (std::min)(cores - 1, 7u) : 0u;
	}

	uint32_t BoneSimWorld::Step(const BoneSimFrame* frames, uint32_t count, float dt,
	                            const float* matrices, uint32_t matrixCount, float* outRotations, uint32_t rotationCount)
	{
		const auto start = std::chrono::high_resolution_clock::now();
		uint32_t steps = 0, contacts = 0, teleports = 0;
		// 確かめてから並べる (おかしい物は飛ばす)
		_stepInstances.assign(count, nullptr);
		for (uint32_t f = 0; f < count; f++)
		{
			const auto& frame = frames[f];
			auto* instance = Find(frame.Handle);
			if (instance == nullptr) continue;
			if (static_cast<uint64_t>(frame.MatrixOffset) + instance->DriverCount() > matrixCount) continue;
			if (static_cast<uint64_t>(frame.RotationOffset) + instance->BoneCount() > rotationCount) continue;
			_stepInstances[f] = instance;
		}
		// BP3 : インスタンスごとに並列 (インスタンスの中は 1 つのスレッド。書く所は別々)。2 つまでは呼んだスレッドだけ
		if (!_jobs && count > 2) { _jobs = std::make_unique<JobSystem>(); _jobs->SetWorkers(workerCount()); }
		const BoneSimWindField* winds = _winds.empty() ? nullptr : _winds.data();
		const uint32_t windCount = static_cast<uint32_t>(_winds.size());
		auto run = [&](uint32_t begin, uint32_t end)
		{
			for (uint32_t f = begin; f < end; f++)
			{
				auto* instance = _stepInstances[f];
				if (instance == nullptr) continue;
				const auto& frame = frames[f];
				instance->Step(matrices + static_cast<size_t>(frame.MatrixOffset) * 12, frame.Flags, frame.Weight, dt,
				               outRotations + static_cast<size_t>(frame.RotationOffset) * 4,
				               frame.RateDivisor, frame.WindScale, winds, windCount);
			}
		};
		if (_jobs && count > 2) _jobs->ParallelFor(count, 1, run);
		else run(0, count);
		for (uint32_t f = 0; f < count; f++)
		{
			auto* instance = _stepInstances[f];
			if (instance == nullptr) continue;
			steps += instance->LastSteps();
			contacts += instance->LastContacts();
			if (instance->LastTeleported()) teleports++;
		}
		_lastSteps = steps;
		_lastContacts = contacts;
		_lastTeleports = teleports;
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
		out->Contacts = _lastContacts;
		out->Teleports = _lastTeleports;
		out->Workers = _jobs ? _jobs->Workers() : 0u;
	}
}

/************************************
* End of file
************************************/
