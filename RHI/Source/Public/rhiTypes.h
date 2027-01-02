
/***********************************************************************************
* @file    rhiTypes.h
* @brief   RHI の公開データ型 (RHI を使う側と共有する型)
* @details DirectX12 の型はここに出さない。RHI の外 (Renderer など) はこの型とハンドルだけでやり取りする
*
* @author  Keigo Onari
* @date    2026/11/01
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/

#pragma once
#ifndef RHI_PUBLIC_TYPES_H_
#define RHI_PUBLIC_TYPES_H_

/******************************************************************
* Include Headers
******************************************************************/
#include <cstddef>
#include <cstdint>
#include <DirectXMath.h>

#include "../../../Core/Source/Math/Vector/vector.h"

namespace RHI
{
	// ==========================================================================
	// 結果コード (C# 側の RHI_RESULT と同じ値)
	// ==========================================================================
	namespace Result
	{
		constexpr int Succeeded          = 1;
		constexpr int Failed             = -1;
		constexpr int FailedInitialized  = -2;
		constexpr int FailedInvalidArg   = -3;
		constexpr int FailedCreateObject = -4;
		constexpr int FailedCompileShader= -5;
		constexpr int NotInitialized     = -1;
	}

	// ==========================================================================
	// 頂点
	// RHI/Source/Shader/hlslTemplate.shader の struct Vertex と同じ並び・同じサイズ(56byte)にすること
	// (メガ頂点バッファを StructuredBuffer として読むため、1byteでもずれると全頂点が崩れる)
	// 以前は Renderer 側で定義していたが、シェーダーと対になる型なので RHI に移した
	// ==========================================================================
	struct Vertex
	{
		Core::Vector3 Position = Core::Vector3(0.0f);   // offset  0
		float padding1         = 0.0f;                  // offset 12
		Core::Vector3 Normal   = Core::Vector3(0.0f);   // offset 16
		float padding2         = 0.0f;                  // offset 28
		Core::Vector4 Color    = Core::Vector4(1.0f);   // offset 32 : 既定は白
		Core::Vector2 UV       = Core::Vector2(0.0f);   // offset 48
	};

	// シェーダー側とのサイズ・並びの食い違いをコンパイル時に検出する
	static_assert(sizeof(Vertex) == 56, "RHI::Vertex must be 56 bytes (same as HLSL struct Vertex)");
	static_assert(offsetof(Vertex, Normal) == 16, "Vertex::Normal offset must be 16");
	static_assert(offsetof(Vertex, Color)  == 32, "Vertex::Color offset must be 32");
	static_assert(offsetof(Vertex, UV)     == 48, "Vertex::UV offset must be 48");

	// ==========================================================================
	// オブジェクトごとの定数 (シェーダーの struct ObjectData と同じ並び)
	// 行列は DirectXMath の普通の行列のまま渡す (転置は RHI の中で行う)
	// 以前はテクスチャの番号も持っていたが、マテリアル (MaterialHandle) に移した。
	// オブジェクトは「置く場所」だけになり、1 つのモデルの全サブメッシュで 1 個を共有できる
	// ==========================================================================
	struct ObjectConstants
	{
		::DirectX::XMFLOAT4X4 World = {};   // ワールド行列
		// v1.5 : 物ごとの印 (OBJECT_FLAG_*) と、写すカメラを選ぶレイヤーのビット (1 << レイヤー)。以前は行列だけ (64byte)
		uint32_t Flags     = 0;
		uint32_t LayerMask = 1;
		uint32_t Padding[2] = {};
	};
	constexpr uint32_t OBJECT_FLAG_NO_CAST_SHADOWS    = 1u;   // 影を落とさない (影の視点のカリングで外す)
	constexpr uint32_t OBJECT_FLAG_NO_RECEIVE_SHADOWS = 2u;   // 影を受けない (シェーダーがシャドーマップを読まない)
	constexpr uint32_t OBJECT_FLAG_OUTLINE_SHIFT      = 8u;   // v2.7 : bit 8〜15 = アウトラインの番号 (0 = 無し。ScenePass::Mask が描く)
	constexpr uint32_t OBJECT_FLAG_OUTLINE_THROUGH    = 1u << 16;   // v2.7 : 隠れていてもアウトラインを出す

	// v1.5 : 複数のカメラ。SetCameraViews で全部を渡し、描画パスの SetCamera で切り替える
	constexpr uint32_t MAX_CAMERAS = 8;
	struct CameraView
	{
		::DirectX::XMFLOAT4X4 View       = {};   // 普通の行列 (転置は RHI の中で行う)
		::DirectX::XMFLOAT4X4 Projection = {};
		uint32_t CullingMask = 0xFFFFFFFFu;     // 写すレイヤー (ObjectConstants::LayerMask と & して 0 なら写さない)
	};

	// ==========================================================================
	// ハンドル (RHI 内部の資源を番号で指す。ポインタを外に出さない)
	// ==========================================================================
	constexpr uint32_t INVALID_HANDLE_INDEX = 0xFFFFFFFFu;

	// テクスチャ。0 は既定テクスチャ(白 1x1) で、読み込みに失敗した時もこれになる
	struct TextureHandle
	{
		static constexpr uint32_t DEFAULT = 0;
		uint32_t Index = DEFAULT;
	};

	// 描画するオブジェクト (オブジェクトごとの定数 = ワールド行列やテクスチャ を持つ)
	struct ObjectHandle
	{
		uint32_t Index = INVALID_HANDLE_INDEX;
		bool IsValid()const { return Index != INVALID_HANDLE_INDEX; }
	};

	// ==========================================================================
	// マテリアル (テクスチャ・色・ブレンドの方法)
	//   描き方 (ブレンド) ごとに PSO を分けて、まとめて描く : 不透明 → 半透明 の順
	// ==========================================================================
	enum class BlendMode : uint32_t
	{
		Opaque     = 0,   // 不透明 (先に描く。GPU カリング / オクルージョンの対象)
		AlphaBlend = 1,   // 半透明 (不透明の後に、DrawItem の順番で描く。深度は書く = MMD と同じ)
	};

	struct MaterialDesc
	{
		TextureHandle Texture;                          // 既定 (0) は白 1x1
		float         Color[4] = { 1.0f, 1.0f, 1.0f, 1.0f };   // テクスチャ × 頂点の色 × この色
		BlendMode     Blend    = BlendMode::Opaque;
		float         Metallic  = 0.0f;   // PBR : 金属らしさ (0 = 非金属)
		float         Roughness = 0.6f;   // PBR : 表面の粗さ (0 = つるつる / 1 = ざらざら)
		// 裏面も描く (葉や布など厚みの無い物)。false なら不透明な物は裏面を描かない (裏面カリング)
		// 半透明は描く順番を崩せないので、この値に関係なく両面を描く
		bool          DoubleSided = false;
		// ※自分のシェーダー (SH2) はここに入れない (色などを UpdateMaterial で送り直すたびに外れないよう、SetMaterialShader で別に持つ)
	};

	// ==========================================================================
	// 自分のシェーダー (SH2)。マテリアルに付けると、その物はまとめて描く道 (GPU カリング + ExecuteIndirect) から外れ、
	// DrawCustom でこのシェーダーで 1 個ずつ描く。頂点シェーダーはシーンと同じ (VSMain)、ピクセルシェーダーだけ自分の物
	//   ソースはシーンのシェーダー (hlslTemplate.shader) の後ろに付けてコンパイルする (同じ構造体 / 関数 / バインドが使える)
	//   エントリーは PSCustom。値 (パラメーター) は g_CustomData[] (float4) から読む (C# の生成するコードが読み方を書く)
	// ==========================================================================
	enum class CustomBlend : uint32_t
	{
		Opaque        = 0,   // 上書き
		Alpha         = 1,   // アルファブレンド (色 × α + 下 × (1 - α))
		Additive      = 2,   // 足す (色 × α + 下)
		Premultiplied = 3,   // 乗算済み (色 + 下 × (1 - α))
	};
	enum class CustomCull : uint32_t { Back = 0, Front = 1, None = 2 };

	// v8.5 : 変換だけする時の種類 (PrecompileShader)
	constexpr uint32_t SHADER_PRECOMPILE_CUSTOM     = 0;   // 自分のシェーダー (source = C# が作ったソース)
	constexpr uint32_t SHADER_PRECOMPILE_FULLSCREEN = 1;   // ポストエフェクト (source / name / entry)
	constexpr uint32_t SHADER_PRECOMPILE_VFX        = 2;   // エンジンの粒 (VFX / パーティクル) の描き方の全部 (source は使わない)
	constexpr uint32_t SHADER_PRECOMPILE_VFX_CUSTOM = 3;   // 自分のシェーダーの粒 (source = C# が作ったソース)

	struct CustomShaderSettings
	{
		CustomBlend Blend       = CustomBlend::Opaque;
		CustomCull  Cull        = CustomCull::Back;
		uint32_t    DepthWrite  = 1;   // 深度を書くか (半透明の雲などは 0)
		uint32_t    Transparent = 0;   // 1 : 半透明の列 (不透明の後に、遠い順に描く)
		uint32_t    ReadDepth   = 0;   // 1 : シーンの深度をテクスチャとして読む (SH3 : 雲が物に埋まる所)。深度のテストはしない (シェーダーが比べる)
		// v7.3 (TS4) : 輪郭線のパス (@outline)。1 = 不透明の後に裏面を押し出して描く (VSOutline + PSCustomOutline)
		uint32_t    Outline     = 0;
		// v7.3 (TS4) : 輪郭線の値のパラメーターの番号 (float4 の何個目か。.x を読む)。下から 8 bit ずつ 太さ (px) / ずらす量 / 薄くなる距離。
		//   0xFF = 無し (太さ 0 = 線なし / ずらさない / 薄くしない)。CUSTOM_OUTLINE_NO_PARAM
		uint32_t    OutlineParams = 0xFFFFFFu;
		uint32_t    Padding     = 0;
	};
	static_assert(sizeof(CustomShaderSettings) == 32, "CustomShaderSettings must be 32 bytes (same as C#)");

	constexpr uint32_t CUSTOM_OUTLINE_NO_PARAM = 0xFFu;   // v7.3 : OutlineParams の 8 bit が無い時

	constexpr uint32_t MAX_CUSTOM_PARAMS = 64;   // マテリアル 1 つのパラメーター (float4) の数の上限

	struct MaterialHandle
	{
		static constexpr uint32_t DEFAULT = 0;          // 既定のマテリアル (白・不透明)
		uint32_t Index = DEFAULT;
	};

	// メガ頂点バッファ内の範囲
	struct VertexRange
	{
		uint32_t BaseVertex = 0;
		uint32_t Count      = 0;
		bool IsValid()const { return Count != 0; }
	};

	// ==========================================================================
	// AN4 : GPU スキニング
	//   SkinVertex : 頂点ごとの骨 (番号 16bit × 4 / 重み 16bit (0〜1) × 4)。skinning.shader の SkinVertex と同じ並び (16 byte)
	//   SkinRange  : 骨と重みのバッファの中の範囲 (モデルごと)
	//   SkinHandle : 曲げる物 1 つ (その物専用の頂点の場所と、骨の行列)
	// ==========================================================================
	struct SkinVertex
	{
		uint32_t Bones01   = 0;
		uint32_t Bones23   = 0;
		uint32_t Weights01 = 0;
		uint32_t Weights23 = 0;
	};
	static_assert(sizeof(SkinVertex) == 16, "RHI::SkinVertex must be 16 bytes (same as HLSL)");

	struct SkinRange
	{
		uint32_t Base  = 0;
		uint32_t Count = 0;
		bool IsValid()const { return Count != 0; }
	};

	struct SkinHandle
	{
		uint32_t Index = UINT32_MAX;
		bool IsValid()const { return Index != UINT32_MAX; }
	};

	// メガインデックスバッファ内の範囲
	struct IndexRange
	{
		uint32_t FirstIndex = 0;
		uint32_t Count      = 0;
		bool IsValid()const { return Count != 0; }
	};

	// ==========================================================================
	// 描画 1 回分
	// ==========================================================================
	struct DrawItem
	{
		uint32_t     BaseVertex = 0;   // VertexRange::BaseVertex
		uint32_t     FirstIndex = 0;   // IndexRange::FirstIndex
		uint32_t       IndexCount = 0;   // IndexRange::Count
		ObjectHandle   Object;           // ワールド行列
		MaterialHandle Material;         // テクスチャ / 色 / ブレンドの方法 (以前はオブジェクトがテクスチャを持っていた)
		uint32_t       ShadowMode = 0;   // ST3 (v7.7) : DrawShadowMode。影の LOD で、影の視点によって描く形を替える
	};

	// v7.8 ST5 : メッシュの三角形の塊 (クラスター / メッシュレット)。サブメッシュ (インデックスの範囲) ごとに並べる
	//   GPU カリングで塊ごとに視錐台 / 背向き / Hi-Z で省く (大きな地形が少しでも映ると全部描いていたのを減らす)
	//   インデックスは塊ごとに続くように並べ替えてから渡す (C# の MeshClusters)
	struct MeshClusterDesc
	{
		uint32_t FirstIndex = 0;   // 範囲の先頭からの位置 (インデックスの数)
		uint32_t IndexCount = 0;
		uint32_t Padding[2] = {};
		float    Sphere[4]  = {};  // メッシュのローカルの包み球 (xyz 中心 / w 半径)
		float    Cone[4]    = {};  // 面の向きの範囲 : xyz 平均の向き / w = sin (広がり)。1 以上 = 背向きで省かない
	};
	static_assert(sizeof(MeshClusterDesc) == 48, "MeshClusterDesc must be 48 bytes (same as C#)");

	// ST3 (v7.7) : 影の LOD。同じ物の「カメラの形」と「影だけの粗い形」を両方リストに入れ、GPU カリングで視点ごとに片方だけ残す
	//   GPU カリングをしない時 (Frame Debugger / カリングを切った時) は RHI が影だけの形を捨てる (= 今までどおり同じ形)
	enum DrawShadowMode : uint32_t
	{
		DRAW_SHADOW_ALWAYS     = 0,   // どの視点でも描く (今まで)
		DRAW_SHADOW_NOT_IN_LOD = 1,   // カメラと、影の LOD を使わない影の視点 (近いカスケードなど) だけ。粗い形の代わりがある物
		DRAW_SHADOW_LOD_ONLY   = 2,   // 影の LOD を使う影の視点だけ (粗い形)
	};

	// ==========================================================================
	// 描画パス (C# が毎フレーム組み立てて、Render に渡す)
	//   C# のレンダーパイプライン (Forward / Deferred / ポストエフェクト) は、
	//   「描画先を決める → 消す → シーンを描く / 全画面を描く」を RenderCommand の列として並べる
	// ==========================================================================

	// レンダーターゲットの形式 (C# の RenderTextureFormat と同じ番号)
	enum class RenderTargetFormat : uint32_t
	{
		RGBA8      = 0,   // 色 (0〜1)
		RGBA8_SRGB = 1,   // 色 (書く時に sRGB に、読む時に線形に自動で変換。アルベドなど)
		RGBA16F    = 2,   // HDR の色 / 法線など
		RG16F      = 3,
		R16F       = 4,
		R32F       = 5,
		R8         = 6,   // 1 成分 (遮蔽など)
		RGB10A2    = 7,
		R11G11B10F = 8,   // HDR の色 (アルファ無し。RGBA16F の半分の大きさ。環境光など)
		Depth32    = 9,   // 深度だけ (シャドーマップ)。描画先の Depth に指定し、後で SRV として読む (MSAA は不可)
	};

	struct RenderTargetDesc
	{
		RenderTargetFormat Format = RenderTargetFormat::RGBA8;
		float    Scale  = 1.0f;   // 画面の大きさに対する倍率 (0 なら Width / Height で固定の大きさ)。リサイズで自動で作り直す
		uint32_t Width  = 0;
		uint32_t Height = 0;
		float    ClearColor[4] = { 0.0f, 0.0f, 0.0f, 0.0f };   // 最適化クリア値 (同じ色で消すと速い)
		// MSAA のサンプル数 (1 / 2 / 4 / 8)。2 以上なら、描画先にした後に全画面のシェーダーで読む時、
		// RHI が 1 サンプルの写しへ自動で解決 (Resolve) する。シーンの深度 (SCENE_DEPTH) も描画先と同じサンプル数になる
		// 対応していない数は、対応している一番近い数に下げる (GetMaxSampleCount)
		uint32_t SampleCount = 1;
		// 配列の枚数 (Depth32 だけ。1 〜 MAX_DEPTH_SLICES)。カスケードのシャドーマップを 1 枚の Texture2DArray にする
		// 描画先にする時は SetRenderTargets の Arg0 で枚目を選ぶ
		uint32_t ArraySize   = 1;
	};
	static constexpr uint32_t MAX_DEPTH_SLICES = 4;

	struct RenderTargetHandle
	{
		static constexpr uint32_t INVALID     = 0xFFFFFFFFu;
		static constexpr uint32_t BACK_BUFFER = 0xFFFFFFFEu;   // 画面 (スワップチェーン)
		static constexpr uint32_t SCENE_DEPTH = 0xFFFFFFFDu;   // シーンの深度 (GPU カリングのオクルージョンもこれを使う)
		// v1.4 : 全画面シェーダーの入力に、レンダーターゲットではない普通のテクスチャ (CreateUITexture などの番号) を渡す印。
		//        下の 30 bit がテクスチャの番号 (g_Textures の番号)。Skybox の空の画像に使う
		static constexpr uint32_t TEXTURE_INPUT = 0x40000000u;
		uint32_t Index = INVALID;
	};

	// 全画面に描くシェーダー (ライティング / ポストエフェクト)。LoadFullscreenShader で読み込む
	struct FullscreenShaderHandle
	{
		uint32_t Index = INVALID_HANDLE_INDEX;
		bool IsValid()const { return Index != INVALID_HANDLE_INDEX; }
	};

	// シーンを描く時のシェーダー
	enum class ScenePass : uint32_t
	{
		Forward = 0,   // ライティングまで 1 回で描く (HDR の色)
		GBuffer = 1,   // ディファード用 : アルベド / 法線 / 金属・粗さ を書く (半透明は描けないので Forward で)
		ForwardSplitAmbient = 2,   // Forward + SSAO 用 : RT0 にライトの光、RT1 に環境光を分けて書く (後で 環境光 × 遮蔽 を足す)
		Shadow  = 3,   // シャドーマップ : 深度だけ (ライトの視点。DrawScene の Inputs[0] で視点を選ぶ。半透明はアルファテスト)
		Overdraw = 4,  // v2.2 : 重なりを数える (深度を見ずに 1 を加算。エディターの DrawMap。描画先は R16F など 1 枚)
		Mask     = 5,  // v2.7 : アウトラインの印 (Flags の OBJECT_FLAG_OUTLINE_SHIFT の番号を R8 へ。深度は描画先に付けず、
		               //        シェーダーがシーンの深度を読んで隠れた所を捨てる (OBJECT_FLAG_OUTLINE_THROUGH なら捨てない))
		Clusters = 6,  // v7.8 ST5 : 塊 (クラスター) ごとの色 (エディターの Clusters の表示。色 + 深度。塊の描画はつなげない)
	};

	// シーンのどの物を描くか
	enum class RenderQueue : uint32_t
	{
		Opaque      = 0,   // 不透明 (GPU カリング / オクルージョンはここで行う)
		Transparent = 1,   // 半透明 (Opaque の後に描くこと)
	};

	enum class RenderCommandType : uint32_t
	{
		SetRenderTargets = 0,   // Colors[0..ColorCount) と Depth を描画先にする (Arg0 = 深度の配列の何枚目か)
		ClearColor       = 1,   // 描画先の色を ClearColor で消す
		ClearDepth       = 2,   // 描画先の深度を ClearDepth で消す
		DrawScene        = 3,   // Arg0 = ScenePass / Arg1 = RenderQueue / Inputs[0] = 視点 (0 カメラ / 1〜 影のカスケード)
		DrawFullscreen   = 4,   // Arg0 = シェーダー / Arg1 = ブレンド (0 なし / 1 加算 / 2 アルファ) / Inputs / Params
		                        //   v2.5 : Arg1 の FULLSCREEN_PASS_DATA が立っていれば、SetPassData の値の塊を t5 に付ける (先頭の位置は Params の中でシェーダーが決める)
		UpdateParticles  = 5,   // GPU パーティクルの発生 / 更新 (/ ソート)。不透明の後に置く (衝突でシーンの深度を読む)。1 フレームに 1 回
		DrawParticles    = 6,   // GPU パーティクルを今の描画先へ描く (深度はシェーダーがシーンの深度を読んで比べる。描画先に深度は付けない)
		DrawCustom       = 7,   // 自分のシェーダーのマテリアルの物を今の描画先へ描く (SH2)。Arg1 = RenderQueue / Params[0] = 時間 (秒)
		                        //   Arg0 bit0 = シーンの深度を読む物だけを描く (SH3。深度は描画先から外し、テクスチャとして渡す)
		DrawPreview      = 8,   // プレビューの窓 (AN5) : Arg0 = 視点の番号 (1〜) の物と線を今の描画先へ描く (色 RGBA8 1 枚 + 深度 Depth32)
		                        //   描いた色の描画先は、この後 UI が読めるようにする (UI の Texture に GetRenderTargetTexture の番号)
		SetCamera        = 9,   // v1.5 : Arg0 = カメラの番号 (SetCameraViews の何番目か)。この後の描画はそのカメラで (影のカスケード / カリングも)
		SetViewport      = 10,  // v1.5 : Params[0..3] = x / y / 幅 / 高さ (ピクセル)。次の SetRenderTargets までの描画を、その範囲だけにする
		BeginPass        = 11,  // v1.10 P2 : 描画パスの始め。Arg0 = 名前の番号 (RegisterPassName)。入れ子にできる。
		                        //   PIX / RenderDoc のイベント、プロファイラーのパスごとの時間 (GPU / CPU) に使う。描画には影響しない
		EndPass          = 12,  // v1.10 P2 : 最後に始めたパスの終わり (閉じ忘れはフレームの終わりで閉じる)
		DrawDebugTriangles = 13, // v2.2 : SetDebugTriangles の塗りつぶしの三角形を今の描画先へ描く (深度があれば深度を見て書く。エディターの CollisionMap)
		                         //   Arg0 bit0 = ワイヤーフレーム (辺だけ。陰なし。少し手前にずらす) / Params[0] = 色の明るさの倍率 (0 なら 1)
		UpdateVfx        = 14,  // v5.1 VX1 : VFX の粒の発生 / 更新 (/ ソート)。不透明の後に置く (深度で当たる)。1 フレームに 1 回
		DrawVfx          = 15,  // v5.1 VX1 : VFX の粒を今の描画先へ描く (DrawParticles と同じ。深度はシェーダーが読む)
		DrawVfxDistortion = 16, // v5.4 VX4 : VFX の歪みの粒 (Blend = Distortion) を今の描画先へ。Inputs[0] = 描く前の画面の写し (レンダーターゲット)
		DrawExternal     = 17,  // v7.9 L2D2 : 外の描画 (RegisterExternalDraw の関数) を呼ぶ。Arg0 = 登録の番号 / Arg1 = 関数に渡す値
		                        //   今の描画先 (色の 1 枚目。1 サンプルのレンダーターゲット) へ描かせる。呼んだ後はエンジンの状態を張り直し、
		                        //   その描画先を読める状態 (PIXEL_SHADER_RESOURCE) にして描画先から外す (同じフレームの UI / マテリアルが読める)
	};

	constexpr uint32_t MAX_PASS_COLOR_TARGETS = 4;
	constexpr uint32_t MAX_PASS_INPUTS        = 8;
	constexpr uint32_t MAX_PASS_PARAMS        = 8;
	// v2.5 : DrawFullscreen の Arg1 (下の 8 bit がブレンド)。値の塊 (SetPassData) を t5 で読む
	constexpr uint32_t FULLSCREEN_BLEND_MASK  = 0xFFu;
	constexpr uint32_t FULLSCREEN_PASS_DATA   = 0x100u;

	// 描画パスの命令 1 個 (C# の Native.RenderCommand と同じ並び : 120byte)
	struct RenderCommand
	{
		RenderCommandType Type = RenderCommandType::SetRenderTargets;
		uint32_t ColorCount = 0;
		uint32_t Colors[MAX_PASS_COLOR_TARGETS] = {};      // RenderTargetHandle::Index
		uint32_t Depth = RenderTargetHandle::INVALID;
		uint32_t Arg0  = 0;
		uint32_t Arg1  = 0;
		float    ClearColor[4] = {};
		float    ClearDepth    = 1.0f;
		uint32_t Inputs[MAX_PASS_INPUTS] = {};             // 全画面シェーダーが読むテクスチャ (RenderTargetHandle::Index)
		float    Params[MAX_PASS_PARAMS] = {};             // 全画面シェーダーに渡す値
	};
	static_assert(sizeof(RenderCommand) == 120, "RenderCommand must be 120 bytes (same as C#)");

	// ==========================================================================
	// v7.9 L2D2 : 外の描画 (DrawExternal)。Live2D.dll など、RHI を知らない DLL が自分のルートシグネチャ / PSO で描く
	//   関数はコマンドリストの記録中に呼ばれる (描画と同じスレッド)。ヒープ / ルートシグネチャ / PSO / 描画先などは自由に替えてよい
	//   (戻った後に RHI が張り直す)。コマンドリストを閉じたり実行したりしてはいけない
	//   FrameSerial はフレームごとに 1 増える。FrameCount フレーム前のフレームの GPU の処理は終わっている
	//   (その時に使った UPLOAD の領域などを使い回せる)
	// ==========================================================================
	struct ExternalDrawContext
	{
		void*    Device      = nullptr;   // ID3D12Device*
		void*    CommandList = nullptr;   // ID3D12GraphicsCommandList* (記録中)
		uint64_t Rtv         = 0;         // 描画先の D3D12_CPU_DESCRIPTOR_HANDLE.ptr
		uint32_t Format      = 0;         // 描画先の DXGI_FORMAT
		uint32_t Width       = 0;
		uint32_t Height      = 0;
		uint32_t FrameCount  = 0;         // 同時に作っているフレームの数 (RHI の FRAME_COUNT)
		uint64_t FrameSerial = 0;         // 1 から
		uint32_t Arg         = 0;         // RenderCommand.Arg1
		uint32_t Reserved    = 0;
	};
	using ExternalDrawCallback = void (*)(const ExternalDrawContext* context, void* user);

	// ==========================================================================
	// ライト / ライティング
	// ==========================================================================
	enum class LightType : uint32_t
	{
		Directional = 0,   // 太陽 (向きだけ)
		Point       = 1,   // 点光源 (位置と届く距離)
		Spot        = 2,   // v2.2 : スポットライト (位置 + 向き + 円錐の角度)
	};

	// LightData.ShadowIndex : 影を持たないライト
	static constexpr uint32_t LIGHT_NO_SHADOW = 0xFFFFFFFFu;

	// シェーダーの struct LightData と同じ並び (80byte。v2.2 で 48byte から増やした)
	//   v2.2 : スポットライト / UE と同じ項目 (光源の大きさ・減衰の指数) / 点光源・スポットライトの影
	struct LightData
	{
		float     Position[3] = {};
		float     Range       = 10.0f;                       // 届く距離 (UE の Attenuation Radius)
		float     Direction[3] = { 0.0f, -1.0f, 0.0f };      // 光が進む向き (Directional / Spot)
		LightType Type        = LightType::Directional;
		float     Color[3]    = { 1.0f, 1.0f, 1.0f };
		float     Intensity   = 1.0f;
		// ---------- v2.2 ----------
		float     SpotScale       = 0.0f;   // スポット : 1 / (cos(内側) - cos(外側))
		float     SpotOffset      = 0.0f;   // スポット : -cos(外側) × SpotScale  (円錐の減衰 = saturate(L・D × Scale + Offset)²)
		float     SourceRadius    = 0.0f;   // 光源の半径 (鏡面反射のハイライトが広がる。UE の Source Radius)
		float     FalloffExponent = 0.0f;   // 0 : 距離の 2 乗で弱くなる (物理的。UE の Inverse Squared Falloff) / それ以外 : (1 - (d/r)²)^指数
		uint32_t  ShadowIndex     = LIGHT_NO_SHADOW;   // 影 : シャドーマップの配列の何枚目から (点光源は 6 枚)。RHI は SetLights で受けたまま使う
		float     ShadowNear      = 0.05f;  // 影 : ライトの視点の手前の面
		float     ShadowBias      = 1.5f;   // 影 : 法線方向へずらす量 (シャドーマップの 1 texel の何倍か)
		float     ShadowTan       = 1.0f;   // 影 : 視野の半分の tan (スポット = tan(外側の角度) / 点光源 = 1 + 縁の余白)
	};
	static_assert(sizeof(LightData) == 80, "LightData must be 80 bytes (same as HLSL / C#)");

	enum class LightingModel : uint32_t
	{
		Unlit   = 0,   // ライト無し (テクスチャの色そのまま)
		Lambert = 1,   // 拡散反射だけ
		PBR     = 2,   // 物理ベース (GGX / 金属・粗さ)
	};

	// v2.2 : ライティングの印
	enum LightingFlags : uint32_t
	{
		LIGHTING_FLAG_CLUSTERED = 1,   // クラスター : 画面を区切り、そこに届く点光源 / スポットライトだけを回す (オフ = 全部のライトを回す)
	};

	struct LightingSettings
	{
		LightingModel Model      = LightingModel::PBR;
		float         Ambient[3] = { 0.25f, 0.27f, 0.30f };   // 環境光 (空の明るさ)
		uint32_t      Flags      = LIGHTING_FLAG_CLUSTERED;   // v2.2 : LightingFlags (以前は 16byte だった)
		uint32_t      Padding[3] = {};
	};
	static_assert(sizeof(LightingSettings) == 32, "LightingSettings must be 32 bytes (same as C#)");

	// ==========================================================================
	// 影 (平行光源 1 つのシャドーマップ)
	//   ライトの視点の行列は RHI がカメラに合わせて毎フレーム作る (C# は設定とシャドーマップを渡すだけ)
	//   視点の番号 : 1 〜 CascadeCount (DrawScene の Inputs[0])。0 はカメラ
	// ==========================================================================
	static constexpr uint32_t MAX_SHADOW_CASCADES = 4;

	// ==========================================================================
	// 確認用の線 (C# の DebugDraw。2 頂点で 1 本)。トーンマップの後に、物に隠れずに描く
	// ==========================================================================
	struct DebugLineVertex
	{
		float    Position[3];
		uint32_t Color;          // R8G8B8A8 (下位バイトが R)
	};
	static_assert(sizeof(DebugLineVertex) == 16, "DebugLineVertex must be 16 bytes (same as C#)");
	static constexpr uint32_t MAX_DEBUG_LINE_VERTICES = 256 * 1024;
	// v2.2 : 確認用の塗りつぶしの三角形 (3 頂点で 1 枚。頂点は DebugLineVertex と同じ)。RenderCommandType::DrawDebugTriangles で描く
	static constexpr uint32_t MAX_DEBUG_TRIANGLE_VERTICES = 3 * 1024 * 1024;

	// ==============================================================
	// UI (エディターの ImGui など。ED3)。全部描いた後に、画面 (スワップチェーン) へ一番上に描く
	//   頂点 / インデックス / 描画の命令は ImGui の ImDrawVert / ImDrawIdx / ImDrawCmd と同じ考え方 (C# がまとめて渡す)
	// ==============================================================
	struct UIVertex
	{
		float    Position[2];    // 画面のピクセル
		float    UV[2];
		uint32_t Color;          // R8G8B8A8 (下位バイトが R)
	};
	static_assert(sizeof(UIVertex) == 20, "UIVertex must be 20 bytes (same as ImDrawVert / C#)");

	struct UIDrawCommand
	{
		uint32_t IndexCount;
		uint32_t IndexOffset;    // インデックスの何個目から
		uint32_t VertexOffset;   // インデックスに足す頂点の番号
		uint32_t Texture;        // CreateUITexture の番号 / UI_TEXTURE_VIEW = シーンの描画の結果
		float    Clip[4];        // 切り取る四角 (左 / 上 / 右 / 下。ピクセル)
	};
	static_assert(sizeof(UIDrawCommand) == 32, "UIDrawCommand must be 32 bytes (same as C#)");

	// シーンを描いたテクスチャ (SetRenderSize で大きさを決めた時。エディターのシーンビュー)
	static constexpr uint32_t UI_TEXTURE_VIEW = 0xFFFFFFF0u;
	// v7.9 L2D2 : UIDrawCommand.Texture にこのビットを立てると、テクスチャを乗算済みアルファとして重ねる (Live2D の絵)。UI_TEXTURE_VIEW には付けない
	static constexpr uint32_t UI_TEXTURE_PREMULTIPLIED = 0x40000000u;

	// ==============================================================
	// プレビューの窓 (AN5)。描画オブジェクトに視点の番号 (0 = シーン / 1〜 = プレビュー) を付け、
	// シーンの描画には 0 の物だけ、DrawPreview には その番号の物だけを描く
	// ==============================================================
	static constexpr uint32_t MAX_PREVIEW_VIEWS = 16;   // 視点の番号は 1 〜 MAX_PREVIEW_VIEWS - 1

	// preview.shader の cbuffer PreviewFrame と同じ並び (112 byte)
	struct PreviewFrame
	{
		float    ViewProjection[16];          // 行ベクトル (v × M) の行列 (C# の Matrix4x4 のまま。RHI が転置する)
		float    LightDirection[3] = { -0.4f, -0.8f, 0.45f };   // 光が進む向き
		uint32_t Flags             = 0;       // PreviewFlags
		float    CameraPosition[3] = {};
		float    Padding0          = 0.0f;
		float    WireColor[4]      = { 0.1f, 0.1f, 0.1f, 1.0f };
	};
	static_assert(sizeof(PreviewFrame) == 112, "PreviewFrame must be 112 bytes (same as C# / preview.shader)");

	enum PreviewFlags : uint32_t
	{
		PREVIEW_SHADED    = 1u << 0,   // 面を描く
		PREVIEW_WIREFRAME = 1u << 1,   // 線 (ワイヤーフレーム) を重ねる
	};

	struct ShadowSettings
	{
		uint32_t Enabled      = 0;
		uint32_t LightIndex   = 0;                          // SetLights で渡したライトの番号 (平行光源であること)
		uint32_t ShadowMap    = RenderTargetHandle::INVALID;   // Depth32 のレンダーターゲット
		uint32_t CascadeCount = 1;                          // 1 〜 MAX_SHADOW_CASCADES
		float    Distance     = 30.0f;                      // 影を描く距離 (カメラからの奥行き)
		float    NormalBias   = 1.0f;                       // 法線方向へずらす量 (シャドーマップの 1 texel の何倍か)
		float    Softness     = 1.0f;                       // PCF で読む間隔 (texel)
		float    SplitLambda  = 0.75f;                      // カスケードの分け方 (0 = 均等 / 1 = 対数)
		float    CascadeBlend = 0.1f;                       // 段の境目をなめらかにつなぐ幅 (段の奥行きに対する割合。0 なら切り替えるだけ)
		uint32_t Flags        = 0;                          // ShadowFlags
		uint32_t FrozenMask   = 0;                          // このフレームは行列を作り直さない (描き直さない) カスケード (ビット)
		// ---------- v2.2 : 点光源 / スポットライトの影 (Enabled とは別。LocalShadowMap が INVALID なら無し) ----------
		//   以前はここが Padding (48byte) だった
		uint32_t LocalShadowMap  = RenderTargetHandle::INVALID;   // Depth32 の配列 (LightData.ShadowIndex 番目の枚から読む)
		float    LocalSoftness   = 1.0f;                          // PCF で読む間隔 (texel)
		uint32_t LocalSliceCount = 0;                             // 使う枚数 (視点の数。MAX_LOCAL_SHADOW_SLICES まで)
		// ---------- ST3 (v7.7) : 影の LOD (以前はここが Padding) ----------
		float    MinCasterTexels = 0.0f;   // 包み球の直径がカスケードのこの texel 数より小さい物は、その段に描かない (0 = 省かない)。LodFromCascade の段から
		uint32_t LodFromCascade  = 1;      // この番号のカスケードから、影だけの粗い形 (DRAW_SHADOW_LOD_ONLY) を使う。点光源 / スポットはいつも使う
	};
	static_assert(sizeof(ShadowSettings) == 64, "ShadowSettings must be 64 bytes (same as C#)");

	// v2.2 : 点光源 / スポットライトの影の枚数の上限 (スポット 1 枚 / 点光源 6 枚)。視点の番号は 1 + MAX_SHADOW_CASCADES + 枚の番号
	static constexpr uint32_t MAX_LOCAL_SHADOW_SLICES = 24;
	static constexpr uint32_t LOCAL_SHADOW_VIEW_BEGIN = 1 + MAX_SHADOW_CASCADES;

	enum ShadowFlags : uint32_t
	{
		SHADOW_FLAG_UNION_CULLING = 1,   // 全カスケードを囲む箱で 1 回だけカリングする (既定は段ごと)
		SHADOW_FLAG_SHOW_CASCADES = 2,   // 確認用 : 段ごとに色を付ける
	};

	// ==========================================================================
	// GPU パーティクル (発生 / 更新 / 生死の管理 / 描画を GPU だけで行う)
	//   CPU (C# の ParticleSystem) は毎フレーム、エミッターの置き場所と「このフレームに出す数」を送るだけ。
	//   パーティクル 1 個 1 個のデータは GPU の中にしか無い (CPU は読まない)
	//   参考 : CAPCOM「MH:W | GPU Particle」(GCC2018)。ClaudLog/Engine_GpuParticles_Design_2026-11-03.txt
	// ==========================================================================
	static constexpr uint32_t MAX_PARTICLE_EMITTERS = 1024;
	static constexpr uint32_t MAX_PARTICLE_CAPACITY = 1u << 21;   // 約 210 万個 (パーティクル 64byte × 容量 = 128MB)

	// 出す場所の形 (ParticleEmitterData::Shape の下位 8bit)
	enum class ParticleSpawnShape : uint32_t
	{
		Point  = 0,   // エミッターの位置から
		Sphere = 1,   // 半径 ShapeRadius の球の中
		Shell  = 2,   // 半径 ShapeRadius の球の表面
		Box    = 3,   // 半辺 ShapeRadius の立方体の中
		Disc   = 4,   // 半径 ShapeRadius の円 (エミッターの向きに垂直な面)
	};

	// 見た目の形 (ParticleEmitterData::Shape の 8〜15bit)
	enum class ParticleSprite : uint32_t
	{
		SoftCircle = 0,   // ふちがぼやけた丸 (煙 / 光)
		Spark      = 1,   // 芯の明るい点 (火花)
		Ring       = 2,   // 輪
	};

	enum ParticleEmitterFlags : uint32_t
	{
		PARTICLE_EMITTER_ADDITIVE = 1,   // 加算 (光る物。並び順に関係なく正しく重なる)。無ければ半透明 (アルファブレンド)
		PARTICLE_EMITTER_COLLIDE  = 2,   // シーンの深度で跳ね返る (ParticleFrameSettings の衝突が有効な時)
		PARTICLE_EMITTER_STRETCH  = 4,   // 速度の向きに伸ばす (StretchScale)。回転はしない
	};

	// エミッター 1 個分 (C# の ParticleSystem が毎フレーム送る。シェーダーの struct Emitter と同じ並び : 160byte)
	struct ParticleEmitterData
	{
		float    Position[3]     = {};
		uint32_t SpawnCount      = 0;      // このフレームに出す数
		float    PrevPosition[3] = {};     // 前のフレームの位置 (動いている時は、この間に散らして出す)
		uint32_t SpawnOffset     = 0;      // RHI が書く (前のエミッターまでの SpawnCount の合計)
		float    Direction[3]    = { 0.0f, 1.0f, 0.0f };   // 出す向き (正規化済み)
		float    ConeAngle       = 0.3f;   // 向きのばらつき (円錐の半角。ラジアン。π で全方向)
		float    SpeedMin        = 1.0f;
		float    SpeedMax        = 2.0f;
		float    LifeMin         = 1.0f;   // 寿命 (秒)
		float    LifeMax         = 2.0f;
		float    Gravity[3]      = { 0.0f, -9.8f, 0.0f };   // 加速度 (m/s^2)
		float    Drag            = 0.0f;   // 空気抵抗 (1 秒あたりに速度が e^-Drag 倍)
		float    ColorStart[4]   = { 1.0f, 1.0f, 1.0f, 1.0f };   // 線形の色 (HDR。1 を超えてよい) とアルファ
		float    ColorEnd[4]     = { 1.0f, 1.0f, 1.0f, 0.0f };
		float    SizeStart       = 0.1f;   // 大きさ (四角の半分の幅。ワールド)
		float    SizeEnd         = 0.1f;
		uint32_t Shape           = 0;      // 下位 8bit : ParticleSpawnShape / 8〜15bit : ParticleSprite
		float    ShapeRadius     = 0.0f;
		uint32_t Flags           = 0;      // ParticleEmitterFlags
		float    Restitution     = 0.5f;   // 跳ね返りの強さ (0〜1)
		float    AngularSpeed    = 0.0f;   // 回転の速さの最大 (ラジアン / 秒。向きはランダム)
		uint32_t Seed            = 0;      // 乱数の種 (エミッターごとに違う値)
		float    Turbulence      = 0.0f;   // 乱れ (ふらふら揺れる強さ。m/s^2)
		float    StretchScale    = 0.0f;   // 速度で伸ばす長さ (秒。速さ × これ だけ伸びる)
		float    Padding[2]      = {};
	};
	static_assert(sizeof(ParticleEmitterData) == 160, "ParticleEmitterData must be 160 bytes (same as HLSL / C#)");

	enum ParticleFrameFlags : uint32_t
	{
		PARTICLE_FRAME_COLLISION = 1,   // シーンの深度との衝突 (PARTICLE_EMITTER_COLLIDE のエミッターだけ)
		PARTICLE_FRAME_SORT      = 2,   // 奥から手前へ並べ替えて描く (半透明を正しく重ねる)
	};

	// フレームごとの設定 (C# の Native.ParticleFrameSettings と同じ並び : 32byte)
	struct ParticleFrameSettings
	{
		float    DeltaTime          = 0.0f;   // このフレームの経過時間 (秒)
		uint32_t Flags              = 0;      // ParticleFrameFlags
		float    CollisionThickness = 0.5f;   // 深度の面の後ろ、どこまでを「当たった」とみなすか (ワールド)
		float    SoftDistance       = 0.3f;   // 面に近づくと薄くする距離 (ソフトパーティクル。0 なら切る)
		float    Time               = 0.0f;   // 起動からの時間 (乱れの模様を動かす)
		uint32_t Padding[3]         = {};
	};
	static_assert(sizeof(ParticleFrameSettings) == 32, "ParticleFrameSettings must be 32 bytes (same as C#)");

	// 計測値 (C# の Native.ParticleStats と同じ並び : 36byte。以前は 32byte)。GPU の値は FRAME_COUNT フレーム前のもの
	struct ParticleStats
	{
		uint32_t Capacity  = 0;
		uint32_t Alive     = 0;      // 生きている数
		uint32_t Free      = 0;      // 空きの数 (Capacity - Alive)
		uint32_t Emitters  = 0;
		float    UpdateMs  = 0.0f;   // GPU : 発生 + 更新 (+ ソート)
		float    SortMs    = 0.0f;   // GPU : ソートだけ (UpdateMs に含む)
		float    DrawMs    = 0.0f;   // GPU : 描画
		uint32_t Valid     = 0;      // 1 : GPU の値が読めた
		uint32_t Visible   = 0;      // 生きている物のうち画面に映った数 (描いた数)
	};
	static_assert(sizeof(ParticleStats) == 36, "ParticleStats must be 36 bytes (same as C#)");

	// ==========================================================================
	// v5.1 VX1 : VFX (VisualEffect) の粒 (CommandContext_Vfx.cpp / vfxSim.shader / vfxDraw.shader)
	//   GPU パーティクル (上) と同じしくみの別の池。粒 80byte、エミッター 256byte、曲線 / グラデーションは LUT (1 行 128 点の float4)
	//   CPU (C# の VisualEffectSystem) は毎フレーム、エミッター (置き場所・出す数・モジュールの値) を送るだけ
	//   今の ParticleEmitter の道 (上の Particle*) は変えない。設計 : .claud/log/v6.0.0.0_vfx_design_2026-12-05.txt
	// ==========================================================================
	static constexpr uint32_t MAX_VFX_EMITTERS   = 4096;
	static constexpr uint32_t MAX_VFX_CAPACITY   = 1u << 21;
	static constexpr uint32_t VFX_LUT_SAMPLES    = 128;      // LUT の 1 行の点の数 (vfxSim.shader の LUT_SAMPLES)
	static constexpr uint32_t VFX_LUT_NONE       = 0xFFFFFFFFu;
	// v5.3 VX3 : Ribbon (帯) の点の置き場所 (エミッターごとのリング。合計の上限) / Mesh の粒のメッシュの種類 (1 フレームに同時に使える数)
	static constexpr uint32_t MAX_VFX_RIBBON_SLOTS = 1u << 16;
	static constexpr uint32_t MAX_VFX_MESHES       = 4;
	static constexpr uint32_t MAX_VFX_MESH_PARTICLES = 1u << 16;   // 1 フレームに描く Mesh の粒の上限

	// v5.3 VX3 : 描き方 (VfxEmitterData.RenderType)
	enum VfxRenderType : uint32_t
	{
		VFX_RENDER_SPRITE = 0,   // 四角 (今まで)
		VFX_RENDER_RIBBON = 1,   // 帯 (生まれた順につなぐ。Trail / Beam も)
		VFX_RENDER_MESH   = 2,   // メッシュ
	};

	enum VfxEmitterFlags : uint32_t
	{
		VFX_EMITTER_COLLIDE    = 1,   // シーンの深度で当たる (VfxFrameSettings の衝突が有効な時)
		VFX_EMITTER_NOISE      = 2,   // カールノイズ
		VFX_EMITTER_TURBULENCE = 4,   // 揺れ (ParticleEmitter の Turbulence と同じ式)
		VFX_EMITTER_ALPHA      = 8,   // 半透明 (並べ替えが要る)。無ければ加算だけ
		VFX_EMITTER_PREVIEW    = 16,  // v5.2 : VFX Editor のプレビューの粒 (VfxPreviewView の窓だけに描く。床で当たる)
		VFX_EMITTER_TIME_SCALE = 32,  // v5.2 : 粒の時間の速さ (Flags の上 16bit に half)
		VFX_EMITTER_SEEK       = 64,  // v5.7 VX7 : Seek の刻み (SetVfxSeek) で動かすエミッター (刻みの間、他のエミッターの粒は止まる)
		VFX_EMITTER_KILL       = 128, // v5.7 VX7 : 粒をすぐ消す (Seek の前の粒。イベントは起きない)
		VFX_EMITTER_HIDDEN     = 256, // v5.8 VX8 : 描かない (画面の外 / 遠い / 予算。動きはそのまま)
		VFX_EMITTER_BOUNDS     = 512, // v5.8 VX8 : 生きている粒の範囲を測る (GetVfxEmitterBounds)
	};

	// エミッター 1 個分 (C# の Native.VfxEmitterData / vfxSim.shader の struct Emitter と同じ並び : 256byte)
	struct VfxEmitterData
	{
		float    Position[3]    = {};
		uint32_t SpawnCount     = 0;
		float    PrevPosition[3] = {};
		uint32_t SpawnOffset    = 0;          // RHI が書く (前のエミッターまでの SpawnCount の合計)
		float    Rotation[4]    = { 0.0f, 0.0f, 0.0f, 1.0f };   // 四元数 (出す形の向き)
		float    Velocity[3]    = {};         // エミッターの速度 × 受け継ぐ割合
		uint32_t Seed           = 0;
		uint32_t SpawnBase      = 0;          // これまでに出した数 (決まった乱数)
		float    Time           = 0.0f;       // エフェクトの時間 (秒。ノイズを動かす)
		uint32_t Flags          = 0;          // VfxEmitterFlags
		uint32_t RenderBits     = 0;          // vfxDraw.shader の RenderBits
		uint32_t Shape          = 0;
		float    ShapeRadius    = 0.0f;
		float    ShapeAngle     = 0.0f;       // Cone のふちの開き (ラジアン)
		float    ShapeThickness = 1.0f;       // 0 = 面 (ふち) だけ / 1 = 中まで
		float    ShapeSize[3]   = {};         // Box の半分の大きさ / Line の長さ (x)
		float    LifeMin        = 1.0f;
		float    Direction[3]   = { 0.0f, 1.0f, 0.0f };
		float    LifeMax        = 1.0f;
		float    ConeAngle      = 0.0f;
		float    SpeedMin       = 0.0f;
		float    SpeedMax       = 0.0f;
		uint32_t VelocityMode   = 0;          // 0 = Direction / 1 = Outward
		float    SizeMin[2]     = { 0.1f, 0.1f };
		float    SizeMax[2]     = { 0.1f, 0.1f };
		uint32_t ColorA[2]      = {};         // half4 (線形)
		uint32_t ColorB[2]      = {};
		float    RotationMin    = 0.0f;
		float    RotationMax    = 0.0f;
		float    AngularMin     = 0.0f;
		float    AngularMax     = 0.0f;
		float    Gravity[3]     = {};
		float    Drag           = 0.0f;
		float    NoiseStrength  = 0.0f;
		float    NoiseFrequency = 1.0f;
		float    NoiseScroll    = 0.0f;
		float    Turbulence     = 0.0f;
		uint32_t SizeCurve      = VFX_LUT_NONE;   // LUT の行 × 4 + チャンネル
		uint32_t ColorGradient  = VFX_LUT_NONE;   // LUT の行
		uint32_t FlipbookFrames = 1;
		float    FlipbookRate   = 1.0f;
		uint32_t FlipbookMode   = 0;
		float    Restitution    = 0.5f;
		uint32_t CollisionMode  = 0;
		float    StretchScale   = 0.0f;
		// v5.3 VX3 : 描き方 (以前は 256byte で Sprite だけ)
		uint32_t RenderType     = 0;          // VfxRenderType
		uint32_t RibbonBase     = 0;          // Ribbon : リングの先頭 (容量の倍数。C# が決める)
		uint32_t RibbonShift    = 0;          // Ribbon : log2 (リングの容量)。0 = リング無し (描かない)
		uint32_t RenderExtra    = 0;          // v5.4 VX4 : 下 16bit = 粒の Extra (0〜1bit 0 光なし / 1 光 / 2 歪み / 3 自分のシェーダー。vfxDraw.shader の説明)
		                                      //   (v5.3 では使っていなかった。Ribbon / Mesh の設定は RenderBits)
		// v5.6 VX6 : 当たりと力 (以前は 272byte)
		float    Friction       = 0.1f;       // 当たった時に面に沿う速さを減らす割合 (v5.5 までは 0.1 固定)
		uint32_t CollideFlags   = 1;          // VfxCollideFlags (何と当たるか。v5.5 までは深度だけ)
		float    CollideRadius  = 0.01f;      // 粒の半径 (Collider / SDF との当たり。m)
		float    ForceFieldScale = 0.0f;      // VfxForceField (風 / 引き寄せ / 渦) の効き (0 = 受けない)
		uint32_t VectorField    = 0;          // ベクトル場の体積の番号 + 1 (0 = 無し)
		float    VectorFieldStrength = 0.0f;  // m/s^2
		float    VectorFieldScale = 1.0f;     // ベクトル場 1 つ分の大きさ (m。繰り返す)
		float    ConformStrength = 0.0f;      // SDF の面へ引き寄せる強さ (0 = 無し)
		// v5.7 VX7 : イベント (以前は 304byte)
		uint32_t EventLinks[4]  = {};         // 子のエミッター : 0〜15bit = 子のスロット + 1 (0 = 無し) / 16〜17bit = VfxEventKind / 24〜31bit = 出す数 - 1
		float    EventInherit[4] = {};        // 子の粒が受け継ぐ親の粒の速さの割合
		uint32_t EventNotify    = 0;          // CPU へ送るイベント (1 << VfxEventKind)
		uint32_t EventId        = 0;          // CPU のイベントの持ち主 (C# が決める番号。VfxEventRecord.EventId)
		uint32_t EventPadding[2] = {};
	};
	static_assert(sizeof(VfxEmitterData) == 352, "VfxEmitterData must be 352 bytes (same as HLSL / C#)");

	// v5.7 VX7 : 粒のイベント (生まれた / 死んだ / 当たった)
	//   子のエミッター : Simulate (と Emit) が GPU のイベントの表に書き、同じフレームの CSVfxEventEmit が子の粒を出す (CPU を通らない)
	//   CPU へ : 印の付いたイベントだけ別の表に書き、FRAME_COUNT フレーム後に GetVfxEvents で読む (音 / スクリプト)
	enum VfxEventKind : uint32_t
	{
		VFX_EVENT_BIRTH     = 0,
		VFX_EVENT_DEATH     = 1,
		VFX_EVENT_COLLISION = 2,
	};
	static constexpr uint32_t MAX_VFX_EVENTS     = 16384;   // 1 フレームの子のエミッターのイベント (溢れた分は数えて捨てる)
	static constexpr uint32_t MAX_VFX_CPU_EVENTS = 1024;    // 1 フレームの CPU へのイベント
	static constexpr uint32_t MAX_VFX_EVENT_SPAWN = 256;    // 1 つのイベントで出す子の粒の数の上限

	// CPU へのイベント (C# の Native.VfxEventRecord と同じ並び : 32byte)
	struct VfxEventRecord
	{
		float    Position[3] = {};
		uint32_t Kind        = 0;      // VfxEventKind
		float    Velocity[3] = {};
		uint32_t EventId     = 0;      // VfxEmitterData.EventId
	};
	static_assert(sizeof(VfxEventRecord) == 32, "VfxEventRecord must be 32 bytes (same as C#)");

	// イベントの数 (C# の Native.VfxEventStats と同じ並び : 32byte)。FRAME_COUNT フレーム前の物
	struct VfxEventStats
	{
		uint32_t Events      = 0;      // 子のエミッターのイベント (表に書けた数)
		uint32_t Dropped     = 0;      // 表が一杯で捨てた数
		uint32_t CpuEvents   = 0;      // CPU へのイベント (起きた数。MAX_VFX_CPU_EVENTS を越えた分は届かない)
		uint32_t ChildSpawned = 0;     // 子の粒を出した数
		uint32_t Frame       = 0;      // 読んだフレームの番号 (VfxStats.Frame と同じ数え方)
		uint32_t Valid       = 0;
		uint32_t SeekSteps   = 0;      // 最後の Seek の刻みの数 (このフレームに送った物)
		uint32_t Padding     = 0;
	};
	static_assert(sizeof(VfxEventStats) == 32, "VfxEventStats must be 32 bytes (same as C#)");

	// v5.7 VX7 : Seek (カットシーンのスクラブ / 途中からの再生)。決まった刻みで「始め → その時間」を GPU で計算し直す
	//   刻みごとに、SEEK の印の付いたエミッター (Slots) のデータを差し替えて Begin → Emit → Simulate → 子 → Finish を回す (他の粒は止まる)
	static constexpr uint32_t MAX_VFX_SEEK_STEPS   = 600;    // 1 フレームの刻みの数 (1/30 秒で 20 秒分)
	static constexpr uint32_t MAX_VFX_SEEK_ENTRIES = 9600;   // 刻み × エミッターの合計

	// v5.6 VX6 : 何と当たるか (VfxEmitterData.CollideFlags)
	enum VfxCollideFlags : uint32_t
	{
		VFX_COLLIDE_DEPTH     = 1,   // シーンの深度 (VfxFrameSettings の衝突が有効な時)
		VFX_COLLIDE_COLLIDERS = 2,   // Collider の形 (球 / 箱 / カプセル。SetVfxWorld)
		VFX_COLLIDE_SDF       = 4,   // SDF の体積 (VfxCollisionVolume)
	};
	// v5.6 VX6 : 当たりと力の世界 (SetVfxWorld の float4 の列)
	//   [0] = (Collider の数, 力の場の数, 体積の数, 0) (uint)。続けて Collider 4 個ずつ、力の場 4 個ずつ、体積 6 個ずつ (vfxSim.shader の説明)
	static constexpr uint32_t MAX_VFX_COLLIDERS     = 256;
	static constexpr uint32_t MAX_VFX_FORCE_FIELDS  = 64;
	static constexpr uint32_t MAX_VFX_VOLUMES       = 16;
	static constexpr uint32_t MAX_VFX_WORLD_VECTORS = 1 + MAX_VFX_COLLIDERS * 4 + MAX_VFX_FORCE_FIELDS * 4 + MAX_VFX_VOLUMES * 6;
	static constexpr uint32_t MAX_VFX_VOLUME_VOXELS = 1u << 22;   // 体積の中身の合計 (half4 = uint2。32MB)

	// v5.3 VX3 : Mesh の粒のメッシュ (シーンのメガ頂点バッファ / インデックスバッファの範囲。SceneRenderer がモデルから作る)
	struct VfxMeshRange
	{
		uint32_t BaseVertex = 0;
		uint32_t FirstIndex = 0;
		uint32_t IndexCount = 0;
		uint32_t Padding    = 0;
	};

	enum VfxFrameFlags : uint32_t
	{
		VFX_FRAME_COLLISION = 1,   // シーンの深度との衝突
		VFX_FRAME_SORT      = 2,   // 半透明を奥から順に描く
	};

	// v5.4 VX4 : 描き方の印 (VfxFrameSettings.DrawFlags)
	enum VfxDrawFlags : uint32_t
	{
		VFX_DRAW_LIT        = 1,   // 光を受ける四角 / 帯がある (光の PSO で描く。無ければ v5.3 と同じ PSO)
		VFX_DRAW_DISTORTION = 2,   // 歪みの粒がある (DrawVfxDistortion で描く)
	};
	static constexpr uint32_t MAX_VFX_SHADERS        = 16;   // v5.4 VX4 : 自分のシェーダーの粒の種類 (同じフレーム)
	static constexpr uint32_t MAX_VFX_SHADER_PARAMS  = 64;   // 1 つの自分のシェーダーのパラメーター (float4)
	// v5.5 VX5 : 自分のモジュール (VFX Graph)。グラフ 1 つ = 計算のカーネル 1 つ (CreateVfxKernel)
	//   エミッターの RenderExtra : 16〜20bit = カーネルのスロット + 1 / 21〜31bit = 値の場所 (VFX_CUSTOM_PARAMS_PER_EMITTER 個ずつ)
	static constexpr uint32_t MAX_VFX_KERNELS               = 16;        // 1 フレームに動かせるグラフの数 (スロット)
	static constexpr uint32_t VFX_CUSTOM_PARAMS_PER_EMITTER = 8;         // float4
	static constexpr uint32_t MAX_VFX_CUSTOM_EMITTERS       = 2048;      // 値を持てるエミッターの数
	static constexpr uint32_t MAX_VFX_POINTS                = 1u << 18;  // 点の表 (Point Cache) の合計 (float4)
	enum VfxCustomFlags : uint32_t
	{
		VFX_CUSTOM_ATTRIBUTES = 1,   // 粒ごとの自分の値を使う (バッファを作り、Simulate が一緒に詰める)
	};

	// フレームごとの設定 (C# の Native.VfxFrameSettings と同じ並び : 32byte)
	struct VfxFrameSettings
	{
		float    DeltaTime          = 0.0f;
		uint32_t Flags              = 0;      // VfxFrameFlags
		float    CollisionThickness = 0.5f;
		uint32_t RibbonSlots        = 0;      // v5.3 VX3 : Ribbon のリングの合計 (描く帯の区間の数。0 = 帯なし)
		uint32_t DrawFlags          = 0;      // v5.4 VX4 : VfxDrawFlags
		float    Time               = 0.0f;   // v5.4 VX4 : 自分のシェーダーの粒の時間 (秒)
		uint32_t Padding[2]         = {};
	};
	static_assert(sizeof(VfxFrameSettings) == 32, "VfxFrameSettings must be 32 bytes (same as C#)");

	// v5.2 VX2 : VFX Editor のプレビューの窓 (C# の Native.VfxPreviewView と同じ並び : 160byte)
	//   PreviewView の窓の DrawPreview で VFX_EMITTER_PREVIEW の粒を、このカメラで描く (シーンの描画には出さない)
	struct VfxPreviewView
	{
		float    View[16]          = {};      // 行ベクトル (v × M) の行列 (C# の Matrix4x4 のまま。RHI が転置する)
		float    Projection[16]    = {};
		float    CameraPosition[3] = {};
		uint32_t PreviewView       = 0;       // プレビューの視点の番号 (0 = 無し)
		float    FloorY            = 0.0f;    // 床の高さ (当たる)
		uint32_t DebugMode         = 0;       // 0 = ふつう / 1 = 重なりの熱の色
		uint32_t Width             = 1;       // 窓の大きさ (ピクセル)
		uint32_t Height            = 1;
	};
	static_assert(sizeof(VfxPreviewView) == 160, "VfxPreviewView must be 160 bytes (same as C#)");

	// 計測値 (C# の Native.VfxStats と同じ並び : 32byte)。GPU の値は FRAME_COUNT フレーム前のもの
	struct VfxStats
	{
		uint32_t Capacity  = 0;
		uint32_t Alive     = 0;
		uint32_t Visible   = 0;
		uint32_t Emitters  = 0;      // 送られたエミッターの数
		uint32_t LutRows   = 0;
		uint32_t Valid     = 0;      // 1 : GPU の値が読めた
		uint32_t Frame     = 0;      // 読み戻したフレームの番号 (SetVfxEmitters を呼んだ回数。エミッターごとの数と組)
		uint32_t Padding   = 0;
	};
	static_assert(sizeof(VfxStats) == 32, "VfxStats must be 32 bytes (same as C#)");

	// ==========================================================================
	// プロファイラーの計測値 (v1.10)
	//   エディターが自分の ImGui の窓 (Profiler / CPU / GPU / Rendering / Memory) に出すために読む
	//   以前は RHI.dll の ImGui の窓に描くだけで、外からは読めなかった
	//   C# の Native.ProfilerFrameData と同じ並び (184 byte)。GPU の値は FRAME_COUNT フレーム前のもの
	// ==========================================================================
	enum ProfilerFrameFlags : uint32_t
	{
		PROFILER_FLAG_GPU_VALID        = 1u << 0,   // GPU の時間が読めた
		PROFILER_FLAG_INSTANCING       = 1u << 1,
		PROFILER_FLAG_GPU_CULLING      = 1u << 2,
		PROFILER_FLAG_OCCLUSION        = 1u << 3,
		PROFILER_FLAG_VISIBLE_VALID    = 1u << 4,   // VisibleInstances / VisibleDraws が読めた
		PROFILER_FLAG_INDIRECT_DRAW    = 1u << 5,
		PROFILER_FLAG_INDIRECT_REUSED  = 1u << 6,   // ExecuteIndirect の引数を書き直さずに使えた
		PROFILER_FLAG_VSYNC            = 1u << 7,
		PROFILER_FLAG_TEARING          = 1u << 8,
		PROFILER_FLAG_VRAM_VALID       = 1u << 9,   // VramUsage / VramBudget が読めた
	};

	struct ProfilerFrameData
	{
		// ---------- CPU (ミリ秒。最新のフレーム) ----------
		double   FrameMs        = 0.0;
		double   WaitMs         = 0.0;
		double   SceneRecordMs  = 0.0;
		double   UiMs           = 0.0;
		double   PresentMs      = 0.0;
		// ---------- GPU (ミリ秒) ----------
		double   GpuSceneMs     = 0.0;
		double   GpuUiMs        = 0.0;
		double   GpuTotalMs     = 0.0;
		// ---------- 0.5 秒ごとの平均 ----------
		double   AverageFps     = 0.0;
		double   AverageFrameMs = 0.0;
		double   MinFrameMs     = 0.0;
		double   MaxFrameMs     = 0.0;
		// ---------- 量 (byte) ----------
		uint64_t Triangles      = 0;
		uint64_t UploadBytes    = 0;
		uint64_t UploadRingUsed = 0;
		uint64_t UploadRingSize = 0;
		uint64_t VramUsage      = 0;
		uint64_t VramBudget     = 0;
		// ---------- 数 ----------
		uint32_t DrawCalls        = 0;
		uint32_t Instances        = 0;
		uint32_t VisibleInstances = 0;
		uint32_t VisibleDraws     = 0;
		uint32_t Objects          = 0;
		uint32_t Width            = 0;
		uint32_t Height           = 0;
		uint32_t FramesInFlight   = 0;
		uint32_t Flags            = 0;   // ProfilerFrameFlags
		uint32_t Padding          = 0;
	};
	static_assert(sizeof(ProfilerFrameData) == 184, "ProfilerFrameData must be 184 bytes (same as C#)");

	// v1.10 P2 : 描画パス 1 つの時間 (C# の Native.PassTiming と同じ並び : 16 byte)。FRAME_COUNT フレーム前の値
	struct PassTiming
	{
		uint32_t NameId = 0;      // RegisterPassName の番号 (GetPassName で名前)
		uint32_t Depth  = 0;      // 入れ子の深さ (0 = 一番外)
		float    GpuMs  = -1.0f;  // GPU の時間 (計っていない / 読めない時は -1)
		float    CpuMs  = 0.0f;   // C++ が命令を積むのにかかった時間
	};
	static_assert(sizeof(PassTiming) == 16, "PassTiming must be 16 bytes (same as C#)");

	// ==========================================================================
	// v1.12 P3 : Render Graph Viewer 用の記録 (1 フレームの描画パス × リソースの読み書き / バリア)
	//   SetRenderGraphCapture(true) の間だけ記録する。C# の Native.RenderGraph* と同じ並び
	// ==========================================================================
	constexpr uint32_t RENDER_GRAPH_NO_PASS     = 0xFFFFFFFFu;   // パスの外
	constexpr uint32_t RENDER_GRAPH_MSAA_DEPTH  = 0xFFFFFFF0u;   // シーンの深度の MSAA 版 (C# からは SCENE_DEPTH に見える物)

	struct RenderGraphPass   // 16 byte
	{
		uint32_t NameId = 0;
		uint32_t Depth  = 0;
		uint32_t Parent = RENDER_GRAPH_NO_PASS;   // 親のパスの番号 (この配列の中)
		uint32_t Flags  = 0;
	};
	static_assert(sizeof(RenderGraphPass) == 16, "RenderGraphPass must be 16 bytes (same as C#)");

	enum RenderGraphResourceFlags : uint32_t
	{
		RENDER_GRAPH_RESOURCE_DEPTH    = 1u << 0,   // 深度
		RENDER_GRAPH_RESOURCE_IMPORTED = 1u << 1,   // 外から来た物 (画面 / シーンの深度 / エディターのシーンの絵 / 普通のテクスチャ)
		RENDER_GRAPH_RESOURCE_MSAA     = 1u << 2,
		RENDER_GRAPH_RESOURCE_USED     = 1u << 3,   // このフレームで使った
		RENDER_GRAPH_RESOURCE_TEXTURE  = 1u << 4,   // 普通のテクスチャ (全画面シェーダーの入力。Skybox の空など)
	};

	struct RenderGraphResource   // 48 byte
	{
		uint64_t Bytes      = 0;   // GPU のメモリ (GetResourceAllocationInfo。MSAA は写しも含む。分からない物は 0)
		uint32_t Id         = 0;   // レンダーターゲットの番号 / RenderTargetHandle::BACK_BUFFER / SCENE_DEPTH / RENDER_GRAPH_MSAA_DEPTH / TEXTURE_INPUT | n
		uint32_t DxgiFormat = 0;
		uint32_t Width      = 0;
		uint32_t Height     = 0;
		uint32_t Samples    = 1;
		uint32_t ArraySize  = 1;
		uint32_t Flags      = 0;   // RenderGraphResourceFlags
		uint32_t TextureId  = 0xFFFFFFFFu;   // UI で見られるテクスチャの番号 (色で配列でない物だけ。他は 0xFFFFFFFF)
		uint32_t Padding[2] = {};
	};
	static_assert(sizeof(RenderGraphResource) == 48, "RenderGraphResource must be 48 bytes (same as C#)");

	enum RenderGraphAccessKind : uint32_t
	{
		RENDER_GRAPH_READ        = 1u << 0,   // シェーダーが読む (SRV)
		RENDER_GRAPH_WRITE       = 1u << 1,   // 描画先 (色) に描く
		RENDER_GRAPH_CLEAR       = 1u << 2,   // 消す
		RENDER_GRAPH_DEPTH_WRITE = 1u << 3,   // 深度を書く
		RENDER_GRAPH_DEPTH_TEST  = 1u << 4,   // 深度を比べるだけ (半透明)
		RENDER_GRAPH_RESOLVE     = 1u << 5,   // MSAA → 1 サンプルの写し
		RENDER_GRAPH_BARRIER     = 1u << 6,   // 遷移バリア (StateBefore → StateAfter)
		RENDER_GRAPH_IMPLICIT    = 1u << 7,   // 命令には書いていないが読む (影のシャドーマップなど)
		RENDER_GRAPH_RESOLVED_COPY = 1u << 8, // バリアが MSAA の写しの方 (Resolved) に掛かった
	};

	struct RenderGraphAccess   // 20 byte
	{
		uint32_t Pass        = RENDER_GRAPH_NO_PASS;   // RenderGraphPass の番号
		uint32_t ResourceId  = 0;                      // RenderGraphResource::Id
		uint32_t Kind        = 0;                      // RenderGraphAccessKind
		uint32_t StateBefore = 0;                      // バリアの時 : D3D12_RESOURCE_STATES
		uint32_t StateAfter  = 0;
	};
	static_assert(sizeof(RenderGraphAccess) == 20, "RenderGraphAccess must be 20 bytes (same as C#)");

	// ==========================================================================
	// v1.13 P4 : Frame Debugger (描画をイベントごとに止めて、その時の描画先を見る)
	//   C# の Native.FrameDebug* と同じ並び
	// ==========================================================================
	constexpr uint32_t FRAME_DEBUG_NO_STOP = 0xFFFFFFFFu;   // 止めない (全部のイベントを数える)

	struct FrameDebugSettings   // 32 byte
	{
		uint32_t Enabled      = 0;
		uint32_t StopEvent    = FRAME_DEBUG_NO_STOP;   // このイベントまで描いて、残りは描かない
		uint32_t ViewShader   = 0xFFFFFFFFu;           // 止めた時の描画先を写す全画面シェーダー (PSFrameDebugView)。INVALID なら写さない
		uint32_t OutputTarget = 0xFFFFFFFFu;           // 写す先のレンダーターゲット (RGBA8)
		uint32_t Slot         = 0;                     // 0〜3 = 色の描画先の何枚目 / 4 = 深度
		uint32_t ChannelMask  = 0x7;                   // bit0 R, bit1 G, bit2 B, bit3 A
		float    LevelMin     = 0.0f;
		float    LevelMax     = 1.0f;
	};
	static_assert(sizeof(FrameDebugSettings) == 32, "FrameDebugSettings must be 32 bytes (same as C#)");

	enum class FrameDebugEventType : uint32_t
	{
		ClearColor      = 1,
		ClearDepth      = 2,
		SceneDraw       = 3,   // DrawScene の 1 回の描画 (メッシュ × マテリアル。インスタンシングならまとめた数)
		Fullscreen      = 4,
		UpdateParticles = 5,
		DrawParticles   = 6,
		CustomDraw      = 7,   // 自分のシェーダー (SH2) の 1 個
		Preview         = 8,   // プレビューの窓 (AN5)
		UpdateVfx       = 9,   // v5.1 VX1
		DrawVfx         = 10,  // v5.1 VX1
		CustomOutline   = 11,  // v7.3 TS4 : 自分のシェーダーの輪郭線 (@outline) の 1 個
	};

	struct FrameDebugEvent   // 144 byte
	{
		uint32_t Type          = 0;                      // FrameDebugEventType
		uint32_t Pass          = RENDER_GRAPH_NO_PASS;   // パスの番号 (GetFrameDebugEvents の passes の中)
		uint32_t ColorCount    = 0;
		uint32_t Colors[4]     = { 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu };   // レンダーターゲットの番号 (エディターはシーンの絵の番号)
		uint32_t Depth         = 0xFFFFFFFFu;            // SCENE_DEPTH / RENDER_GRAPH_MSAA_DEPTH / 深度のレンダーターゲット
		uint32_t Arg0          = 0;                      // SceneDraw : ScenePass / Fullscreen : シェーダー / CustomDraw : マテリアルのシェーダー
		uint32_t Arg1          = 0;                      // SceneDraw / CustomDraw : RenderQueue / Fullscreen : ブレンド
		uint32_t View          = 0;                      // SceneDraw : 視点 (0 カメラ / 1〜 影の段)
		uint32_t Group         = 0;                      // SceneDraw : 描き方 (0 不透明 / 1 半透明 / 2 両面の不透明)
		uint32_t IndexCount    = 0;
		uint32_t InstanceCount = 0;
		uint32_t Object        = 0xFFFFFFFFu;            // RHI の ObjectHandle (まとめた描画は最初の物)
		uint32_t Material      = 0xFFFFFFFFu;
		uint32_t Inputs[8]     = { 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu, 0xFFFFFFFFu };
		float    Params[8]     = {};
		float    Clear[4]      = {};                     // ClearColor の色 / ClearDepth の値 (Clear[0])
	};
	static_assert(sizeof(FrameDebugEvent) == 144, "FrameDebugEvent must be 144 bytes (same as C#)");

	struct FrameDebugResult   // 32 byte
	{
		uint32_t EventCount   = 0;   // このフレームで数えたイベント (止めた時は止めた所まで)
		uint32_t Stopped      = 0;   // 1 : StopEvent で止めた
		uint32_t Captured     = 0;   // 1 : 描画先を OutputTarget に写した
		uint32_t Source       = 0xFFFFFFFFu;   // 写した描画先 (レンダーターゲットの番号 / SCENE_DEPTH)
		uint32_t SourceWidth  = 0;
		uint32_t SourceHeight = 0;
		uint32_t SourceFormat = 0;   // DXGI_FORMAT
		uint32_t Status       = 0;   // 0 = 写した / 1 = 止めていない / 2 = その描画先が無い / 3 = 写せない (画面 / 深度の配列)
	};
	static_assert(sizeof(FrameDebugResult) == 32, "FrameDebugResult must be 32 bytes (same as C#)");

	// ==========================================================================
	// 初期化
	// ==========================================================================
	struct InitializeDesc
	{
		void*    WindowHandle = nullptr;   // HWND
		uint32_t Width        = 0;         // 描画領域の幅 (ウィンドウのクライアント領域)
		uint32_t Height       = 0;
		bool     EnableVSync  = true;
	};

	// 各段階の初期化結果 (Result の値)。失敗した段階より後は NotInitialized のまま
	struct InitializeResult
	{
		int Device         = Result::NotInitialized;
		int CommandContext = Result::NotInitialized;
		int Buffer         = Result::NotInitialized;
		int Texture        = Result::NotInitialized;
		int Pipeline       = Result::NotInitialized;
	};
}

#endif // RHI_PUBLIC_TYPES_H_
