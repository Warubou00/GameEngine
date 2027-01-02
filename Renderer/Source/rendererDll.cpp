
/***********************************************************************************
* @file    rendererDll.cpp
* @brief   Renderer.dll が C# のエンジン (GameEngine.Runtime) へ export する関数
* @details C# から呼ぶ入口はこの DLL だけ。C# 側の宣言は GameEngine.Runtime/Native/NativeMethods.cs
*          - モデル・描画オブジェクトはハンドル (uint32) でやり取りする。ポインタは C# に渡さない
*          - 1 フレームに何度も使う操作は「まとめて」渡す (P/Invoke の回数を増やさない)
*          - 構造体の並びは C# 側と一致させること
*          以前は Renderer_TestLoadModel / Renderer_TestSpawnGrid / Renderer_TestGroundView などの
*          テスト専用の関数で、配置やカメラを C++ に直書きしていた (エンジン化 E1 で削除)
*
* @author  Keigo Onari
* @date    2026/11/01
* @version v_1.1.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/


/******************************************************************
* Include Headers
******************************************************************/
#include "common.h"
#include "sceneRenderer.h"

#include "../../Core/Source/Log/logger.h"

#include <algorithm>   // v1.10 : std::min (copyText)
#include <cstring>     // v1.10 : strlen / memcpy

namespace
{
	// C# の Native.WindowDesc と同じ並び (IntPtr / uint / uint / uint)
	struct WindowInfo
	{
		void*    HWnd;
		uint32_t Width;
		uint32_t Height;
		uint32_t EnableVSync;
	};

	// C# の Native.InitializeResult と同じ並び (int × 5)。RHI::InitializeResult もこの並び
	static_assert(sizeof(RHI::InitializeResult) == sizeof(int) * 5, "InitializeResult must match C# Native.InitializeResult");
	static_assert(sizeof(Renderer::CameraDesc) == sizeof(float) * 13 + sizeof(uint32_t) * 2, "CameraDesc must match C# Native.CameraDesc");   // v1.5 : Aspect / CullingMask を足した

	Renderer::SceneRenderer* g_renderer = nullptr;
}

extern "C"
{
	// ==============================================================
	// 初期化 / 終了 / 画面
	// ==============================================================

	RENDERER_API void Renderer_SetLogCallback(LogCallback callback, WLogCallback wcallback)
	{
		// Logger は Core.dll にあるので、RHI.dll と Renderer.dll の両方のログがここに流れる
		Core::Logger::Initialize(callback, wcallback);
	}

	RENDERER_API void Renderer_Initialize(RHI::InitializeResult* outResult, const WindowInfo* windowInfo)
	{
		if (!windowInfo) return;

		if (g_renderer == nullptr)
			g_renderer = new Renderer::SceneRenderer();

		RHI::InitializeDesc desc;
		desc.WindowHandle = windowInfo->HWnd;
		desc.Width        = windowInfo->Width;
		desc.Height       = windowInfo->Height;
		desc.EnableVSync  = windowInfo->EnableVSync != 0;

		RHI::InitializeResult result;
		g_renderer->Initialize(desc, &result);
		if (outResult) *outResult = result;
	}

	RENDERER_API void Renderer_CleanUp()
	{
		if (g_renderer == nullptr)
			return;

		g_renderer->Shutdown();
		delete g_renderer;
		g_renderer = nullptr;
	}

	// ウィンドウのクライアント領域のサイズが変わった時に呼ぶ (最小化中の 0 は無視される)
	RENDERER_API bool Renderer_Resize(uint32_t width, uint32_t height)
	{
		return g_renderer ? g_renderer->Resize(width, height) : false;
	}

	// 1 フレーム描画する (描画オブジェクトの位置やカメラは、先に設定しておく)
	// commands : C# の描画パス (RenderPipeline) が組み立てた命令の列 (RHI::RenderCommand × commandCount)
	// 以前は引数が無く、シーンをバックバッファに描くだけだった
	RENDERER_API void Renderer_Render(const RHI::RenderCommand* commands, uint32_t commandCount)
	{
		if (g_renderer) g_renderer->Render(commands, commandCount);
	}

	// ==========================================================================
	// 描画パス (レンダーターゲット / 全画面のシェーダー) とライト
	// ==========================================================================

	// レンダーターゲットを作る。戻り値はハンドル (失敗時 INVALID_HANDLE)
	RENDERER_API uint32_t Renderer_CreateRenderTarget(const RHI::RenderTargetDesc* desc)
	{
		return (g_renderer && desc) ? g_renderer->CreateRenderTarget(*desc).Index : Renderer::INVALID_HANDLE;
	}

	RENDERER_API void Renderer_DestroyRenderTarget(uint32_t handle)
	{
		RHI::RenderTargetHandle target;
		target.Index = handle;
		if (g_renderer) g_renderer->DestroyRenderTarget(target);
	}

	// ---------- エディター (ED3) ----------

	// シーンを描く大きさ (0 x 0 = 画面と同じ)。決めると、シーンはテクスチャ (UI の番号 0xFFFFFFF0) に描かれ、画面には UI だけ
	RENDERER_API bool Renderer_SetRenderSize(uint32_t width, uint32_t height)
	{
		return g_renderer && g_renderer->SetRenderSize(width, height);
	}

	// UI (ImGui などの頂点 / インデックス (16bit) / 描画の命令)。毎フレーム呼ぶ (0 個で消える)
	RENDERER_API void Renderer_SetUIDrawData(const RHI::UIVertex* vertices, uint32_t vertexCount, const uint16_t* indices, uint32_t indexCount,
	                                         const RHI::UIDrawCommand* commands, uint32_t commandCount)
	{
		if (g_renderer) g_renderer->SetUIDrawData(vertices, vertexCount, indices, indexCount, commands, commandCount);
	}

	// UI のテクスチャ (RGBA8)。戻り値は UI の描画の命令で使う番号 (失敗時 0xFFFFFFFF)
	RENDERER_API uint32_t Renderer_CreateUITexture(uint32_t width, uint32_t height, const uint8_t* rgba)
	{
		return g_renderer ? g_renderer->CreateUITexture(width, height, rgba) : 0xFFFFFFFFu;
	}

	// v2.3 : UI のテクスチャを返す (実体は GPU が使い終わってから解放。GPU を待たない)。戻り値 = 知っている番号だったか
	RENDERER_API bool Renderer_ReleaseUITexture(uint32_t texture)
	{
		return g_renderer && g_renderer->ReleaseUITexture(texture);
	}

	// ==============================================================
	// ED5 : アセットの読み直し / 解放 / マテリアル (エディター用。GPU を待つ物があるので毎フレームは呼ばない)
	// ==============================================================

	// C# の MaterialDesc と同じ並び (32 byte)
	struct RendererMaterialDesc
	{
		float    Color[4];
		float    Metallic;
		float    Roughness;
		uint32_t Texture;   // Renderer_LoadTexture の番号 (0 = 白)
		uint32_t Flags;     // bit0 : 半透明 / bit1 : 両面
	};
	static_assert(sizeof(RendererMaterialDesc) == 32, "RendererMaterialDesc must be 32 bytes (same as C#)");

	static RHI::MaterialDesc toMaterialDesc(const RendererMaterialDesc& d)
	{
		RHI::MaterialDesc desc;
		for (int i = 0; i < 4; ++i) desc.Color[i] = d.Color[i];
		desc.Metallic      = d.Metallic;
		desc.Roughness     = d.Roughness;
		desc.Texture.Index = d.Texture;
		desc.Blend         = (d.Flags & 1u) ? RHI::BlendMode::AlphaBlend : RHI::BlendMode::Opaque;
		desc.DoubleSided   = (d.Flags & 2u) != 0;
		return desc;
	}

	// 頂点 (RHI::Vertex : 56byte) とインデックスの配列からモデルを作る (SH1 : プリミティブ)。サブメッシュは 1 つ
	RENDERER_API uint32_t Renderer_CreateMesh(const RHI::Vertex* vertices, uint32_t vertexCount, const uint32_t* indices, uint32_t indexCount, const wchar_t* name)
	{
		if (!g_renderer || !name) return Renderer::INVALID_HANDLE;
		return g_renderer->CreateMesh(vertices, vertexCount, indices, indexCount, name);
	}

	// AN2 : 頂点 / インデックス / サブメッシュ (マテリアル付き) からモデルを作る (C# が FBX から作った形)
	//   texturePaths : サブメッシュごとのテクスチャのパス (空なら無し)。replace : 有効な番号なら入れ替える (読み直し)
	static_assert(sizeof(Renderer::SceneRenderer::ModelSubMeshDesc) == 40, "ModelSubMeshDesc must be 40 bytes (same as C#)");
	RENDERER_API uint32_t Renderer_CreateModel(const RHI::Vertex* vertices, uint32_t vertexCount, const uint32_t* indices, uint32_t indexCount,
	                                           const Renderer::SceneRenderer::ModelSubMeshDesc* subMeshes, uint32_t subMeshCount,
	                                           const wchar_t* const* texturePaths, const wchar_t* name, uint32_t replace, uint32_t* outSubMeshCount)
	{
		if (outSubMeshCount) *outSubMeshCount = 0;
		if (!g_renderer || !name) return Renderer::INVALID_HANDLE;
		return g_renderer->CreateModel(vertices, vertexCount, indices, indexCount, subMeshes, subMeshCount, texturePaths, name, replace, outSubMeshCount);
	}

	// ---------- AN4 : GPU スキニング ----------
	// モデルに骨と重みを付ける (頂点ごと 16 byte。頂点の数と同じ数)
	static_assert(sizeof(RHI::SkinVertex) == 16, "RHI::SkinVertex must be 16 bytes (same as C#)");
	RENDERER_API bool Renderer_SetModelSkin(uint32_t model, const RHI::SkinVertex* vertices, uint32_t count, uint32_t boneCount)
	{
		return g_renderer && g_renderer->SetModelSkin(model, vertices, count, boneCount);
	}

	// 描画オブジェクトを曲げる / 曲げない
	RENDERER_API void Renderer_SetObjectsSkinned(const uint32_t* objects, uint32_t count, bool skinned)
	{
		if (g_renderer) g_renderer->SetObjectsSkinned(objects, count, skinned);
	}

	// ---------- プレビューの窓 (AN5) ----------
	// 描画オブジェクトを視点 view (0 = シーン / 1〜 = プレビューの窓) に出す。窓の物はシーンに描かれない
	RENDERER_API void Renderer_SetObjectsView(const uint32_t* objects, uint32_t count, uint32_t view)
	{
		if (g_renderer) g_renderer->SetObjectsView(objects, count, view);
	}

	// 窓のカメラ / 光 / 線 (毎フレーム)。描くのは RenderCommand の DrawPreview (Arg0 = view)
	RENDERER_API void Renderer_SetPreviewFrame(uint32_t view, const RHI::PreviewFrame* frame, const RHI::DebugLineVertex* lines, uint32_t lineVertexCount,
	                                           uint32_t depthLineVertexCount)
	{
		if (g_renderer && frame) g_renderer->SetPreviewFrame(view, *frame, lines, lines ? lineVertexCount : 0, depthLineVertexCount);
	}

	// 確認用 : 描画リストの数 (view 0 = シーン / 1〜 = 窓) / 生きている描画オブジェクトの数
	RENDERER_API uint32_t Renderer_GetDrawItemCount(uint32_t view)
	{
		return g_renderer ? g_renderer->GetDrawItemCount(view) : 0;
	}

	RENDERER_API uint32_t Renderer_GetRenderObjectCount()
	{
		return g_renderer ? g_renderer->GetRenderObjectCount() : 0;
	}

	// レンダーターゲットを UI のテクスチャとして使う時の番号 (無ければ 0xFFFFFFFF)
	RENDERER_API uint32_t Renderer_GetRenderTargetTexture(uint32_t target)
	{
		return g_renderer ? g_renderer->GetRenderTargetTexture(target) : 0xFFFFFFFFu;
	}

	// 姿勢 (毎フレーム 1 回でまとめて) : 骨の行列 (1 本 12 個) を boneCounts[i] 本ずつ、境界球 (4 個) を 1 個ずつ
	RENDERER_API void Renderer_SetSkinPoses(const uint32_t* objects, uint32_t count, const float* matrices, const uint32_t* boneCounts, const float* spheres)
	{
		if (g_renderer) g_renderer->SetSkinPoses(objects, count, matrices, boneCounts, spheres);
	}

	// 確認用 : 曲げた頂点を読み戻す (Request の数フレーム後に Read。戻り値 = 読めた数)
	RENDERER_API void Renderer_RequestSkinReadback(uint32_t object)
	{
		if (g_renderer) g_renderer->RequestSkinReadback(object);
	}

	RENDERER_API uint32_t Renderer_ReadSkinReadback(RHI::Vertex* outVertices, uint32_t maxCount)
	{
		return g_renderer ? g_renderer->ReadSkinReadback(outVertices, maxCount) : 0;
	}

	// v7.8 ST5 (確認用) : 影のカスケードの錐台 (段ごとに 6 面 xyzw、そのあと囲む箱の 6 面)。戻り値 = 段の数
	RENDERER_API uint32_t Renderer_GetShadowCascadePlanes(float* outPlanes, uint32_t capacityPlanes)
	{
		return g_renderer ? g_renderer->GetShadowCascadePlanes(outPlanes, capacityPlanes) : 0;
	}

	RENDERER_API void Renderer_GetSkinStats(uint32_t* outInstances, uint32_t* outVertices, float* outGpuMs)
	{
		if (outInstances) *outInstances = 0;
		if (outVertices) *outVertices = 0;
		if (outGpuMs) *outGpuMs = 0.0f;
		if (g_renderer) g_renderer->GetSkinStats(outInstances, outVertices, outGpuMs);
	}

	// 同じファイルを読み直す (番号は同じまま)。読めなければ前の物のまま (false)
	RENDERER_API bool Renderer_ReloadModel(uint32_t model, uint32_t* outSubMeshCount)
	{
		if (outSubMeshCount) *outSubMeshCount = 0;
		return g_renderer && g_renderer->ReloadModel(model, outSubMeshCount);
	}

	// モデルを解放する。置いてある物があれば解放しない (false)
	RENDERER_API bool Renderer_UnloadModel(uint32_t model)
	{
		return g_renderer && g_renderer->UnloadModel(model);
	}

	// そのテクスチャを使っているモデルを読み直す。戻り値 = 読み直したモデルの数
	RENDERER_API uint32_t Renderer_ReloadModelsUsingTexture(const wchar_t* filePath)
	{
		return g_renderer && filePath ? g_renderer->ReloadModelsUsingTexture(filePath) : 0;
	}

	// シェーダーを読み直す (失敗したシェーダーは前の物のまま)。戻り値 = 全部コンパイルできたか
	RENDERER_API bool Renderer_ReloadShaders()
	{
		return g_renderer && g_renderer->ReloadShaders();
	}

	RENDERER_API uint32_t Renderer_LoadTexture(const wchar_t* filePath)
	{
		return g_renderer && filePath ? g_renderer->LoadTexture(filePath) : 0;
	}

	// v8.5 : LoadTexture を 2 つに分けた物 (シーンの非同期の読み込みが使う)
	//   Decode : 別のスレッドから呼んでよい (ファイル → 画像)。戻り値は必ず Create か Release に 1 回だけ渡す
	//   Create : メインスレッド (画像 → GPU。decoded は解放される)。戻り値は LoadTexture と同じ番号 (失敗時 0)
	RENDERER_API void* Renderer_DecodeTexture(const wchar_t* filePath)
	{
		return g_renderer && filePath ? g_renderer->DecodeTexture(filePath) : nullptr;
	}

	RENDERER_API uint32_t Renderer_CreateDecodedTexture(void* decoded)
	{
		return g_renderer && decoded ? g_renderer->CreateDecodedTexture(static_cast<RHI::DecodedTextures*>(decoded)) : 0;
	}

	RENDERER_API void Renderer_ReleaseDecodedTexture(void* decoded)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (rhi && decoded) rhi->ReleaseDecodedTextures(static_cast<RHI::DecodedTextures*>(decoded));
	}

	// v8.5.1 : モデル (Renderer_CreateModel) が使う画像を、先に登録して持っておく。戻り値は Renderer_ReleaseModelTexture で返す (失敗時 0)
	RENDERER_API uint32_t Renderer_HoldModelTexture(const wchar_t* filePath, void* decoded)
	{
		return g_renderer && filePath && decoded ? g_renderer->HoldModelTexture(filePath, static_cast<RHI::DecodedTextures*>(decoded)) : 0;
	}

	RENDERER_API void Renderer_ReleaseModelTexture(uint32_t texture)
	{
		if (g_renderer) g_renderer->ReleaseModelTexture(texture);
	}

	RENDERER_API void Renderer_ReleaseTexture(uint32_t texture)
	{
		if (g_renderer) g_renderer->ReleaseTexture(texture);
	}

	// ==============================================================
	// SH2 : 自分のシェーダー / 3D テクスチャ (C# の ShaderAsset / Material / NoiseTextures が使う)
	// ==============================================================

	// 自分のシェーダーを作る。戻り値 = 番号 (失敗時 0。error にコンパイラーの文)
	RENDERER_API uint32_t Renderer_CreateCustomShader(const char* source, const RHI::CustomShaderSettings* settings, char* error, uint32_t errorCapacity)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi || !source || !settings) return 0;
		return rhi->CreateCustomShader(source, *settings, error, errorCapacity);
	}

	// 同じ番号のまま中身を替える (失敗したら前の物のまま)
	RENDERER_API bool Renderer_UpdateCustomShader(uint32_t shader, const char* source, const RHI::CustomShaderSettings* settings, char* error, uint32_t errorCapacity)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi && source && settings && rhi->UpdateCustomShader(shader, source, *settings, error, errorCapacity);
	}

	// v8.5 : 変換だけして、ディスクのキャッシュに置く (別のスレッドから呼んでよい)
	RENDERER_API bool Renderer_PrecompileShader(uint32_t kind, const char* source, const char* name, const char* entry, char* files, uint32_t filesCapacity, char* error, uint32_t errorCapacity)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi && rhi->PrecompileShader(kind, source, name, entry, files, filesCapacity, error, errorCapacity);
	}

	RENDERER_API void Renderer_DestroyCustomShader(uint32_t shader)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->DestroyCustomShader(shader);
	}

	// マテリアルに自分のシェーダーとパラメーター (float4 × count) を付ける (shader = 0 で外す)
	RENDERER_API void Renderer_SetMaterialShader(uint32_t material, uint32_t shader, const float* params, uint32_t paramCount)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr)
		{
			RHI::MaterialHandle handle;
			handle.Index = material;
			rhi->SetMaterialShader(handle, shader, params, paramCount);
		}
	}

	// 3D テクスチャ (channels 1 = R8 / 4 = RGBA8)。戻り値 = テクスチャの番号 (失敗時 0)。返すのは Renderer_ReleaseTexture
	RENDERER_API uint32_t Renderer_CreateTexture3D(uint32_t width, uint32_t height, uint32_t depth, uint32_t channels, const uint8_t* data)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi && data ? rhi->CreateTexture3D(width, height, depth, channels, data).Index : 0;
	}

	// 最後のフレームで自分のシェーダーで描いた数 (確認用)
	RENDERER_API uint32_t Renderer_GetCustomDrawCount()
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->GetCustomDrawCount() : 0;
	}

	// v7.3 (TS4) : 最後のフレームで描いた輪郭線 (@outline) の数 (確認用)
	RENDERER_API uint32_t Renderer_GetCustomOutlineCount()
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->GetCustomOutlineCount() : 0;
	}

	RENDERER_API uint32_t Renderer_CreateMaterial(const RendererMaterialDesc* desc)
	{
		return g_renderer && desc ? g_renderer->CreateMaterial(toMaterialDesc(*desc)) : 0;
	}

	RENDERER_API void Renderer_UpdateMaterial(uint32_t material, const RendererMaterialDesc* desc)
	{
		if (g_renderer && desc) g_renderer->UpdateMaterial(material, toMaterialDesc(*desc));
	}

	RENDERER_API void Renderer_DestroyMaterial(uint32_t material)
	{
		if (g_renderer) g_renderer->DestroyMaterial(material);
	}

	// 描画オブジェクトのマテリアル (0xFFFFFFFF = モデルのマテリアルに戻す)
	RENDERER_API void Renderer_SetRenderObjectMaterial(uint32_t object, uint32_t material)
	{
		if (g_renderer) g_renderer->SetRenderObjectMaterial(object, material);
	}

	// v1.5 : サブメッシュごとのマテリアル (materials[s]。0xFFFFFFFF = モデルのマテリアル)
	RENDERER_API void Renderer_SetRenderObjectMaterials(uint32_t object, const uint32_t* materials, uint32_t count)
	{
		if (g_renderer) g_renderer->SetRenderObjectMaterials(object, materials, count);
	}

	// ST2 (v7.6) : モデルの LOD (lods[k] = LOD k+1 のモデル。count = 0 で外す)
	RENDERER_API void Renderer_SetModelLods(uint32_t model, const uint32_t* lods, uint32_t count)
	{
		if (g_renderer) g_renderer->SetModelLods(model, lods, count);
	}

	// ST2 (v7.6) : 描画オブジェクトごとの LOD の番号 (まとめて。0 = モデルそのもの)
	RENDERER_API void Renderer_SetRenderObjectLods(const uint32_t* objects, const uint32_t* levels, uint32_t count)
	{
		if (g_renderer) g_renderer->SetRenderObjectLods(objects, levels, count);
	}

	// ST3 (v7.7) : 影は「カメラの LOD + offset」の形で描く (0 = カメラと同じ)。変わった時だけ描画リストを作り直す
	RENDERER_API void Renderer_SetShadowLodOffset(uint32_t offset)
	{
		if (g_renderer) g_renderer->SetShadowLodOffset(offset);
	}

	// ST3 (v7.7) : このモデルの影を粗い LOD で描いてよいか (1 / 0。既定 1)
	RENDERER_API void Renderer_SetModelShadowLod(uint32_t model, uint32_t enabled)
	{
		if (g_renderer) g_renderer->SetModelShadowLod(model, enabled != 0);
	}

	// v1.5 : 物ごとの印 (1 影を落とさない / 2 影を受けない) とレイヤーのビット
	RENDERER_API void Renderer_SetRenderObjectFlags(uint32_t object, uint32_t flags, uint32_t layerMask)
	{
		if (g_renderer) g_renderer->SetRenderObjectFlags(object, flags, layerMask);
	}

	RENDERER_API uint64_t Renderer_GetMeshBytesUsed()
	{
		return g_renderer ? g_renderer->GetMeshBytesUsed() : 0;
	}

	RENDERER_API uint32_t Renderer_GetLoadedModelCount()
	{
		return g_renderer ? g_renderer->GetLoadedModelCount() : 0;
	}

	// 確認用の線 (2 頂点で 1 本)。毎フレーム呼ぶ (0 本で消える)
	RENDERER_API void Renderer_SetDebugLines(const RHI::DebugLineVertex* vertices, uint32_t count)
	{
		if (g_renderer) g_renderer->SetDebugLines(vertices, vertices ? count : 0);
	}

	// v2.2 : 確認用の塗りつぶしの三角形 (3 頂点で 1 枚)。描画パスの DrawDebugTriangles で描く。毎フレーム呼ぶ (0 で消える)
	RENDERER_API void Renderer_SetDebugTriangles(const RHI::DebugLineVertex* vertices, uint32_t count)
	{
		if (g_renderer) g_renderer->SetDebugTriangles(vertices, vertices ? count : 0);
	}

	// 影 (平行光源 1 つのシャドーマップ)。変わった時だけ呼べばよい
	RENDERER_API void Renderer_SetShadowSettings(const RHI::ShadowSettings* settings)
	{
		if (g_renderer && settings) g_renderer->SetShadowSettings(*settings);
	}

	// ==========================================================================
	// GPU パーティクル (C# の ParticleSystem が使う)
	// ==========================================================================

	// パーティクルの最大数 (2 の累乗に切り上げ。0 で使わない)。GPU の完了を待ってから作り直す (生きている物は消える)
	RENDERER_API void Renderer_SetParticleCapacity(uint32_t capacity)
	{
		if (g_renderer) g_renderer->SetParticleCapacity(capacity);
	}

	// エミッター (毎フレーム。このフレームに出す数を含む) とフレームの設定。描くのは描画パスの UpdateParticles / DrawParticles
	RENDERER_API void Renderer_SetParticleEmitters(const RHI::ParticleEmitterData* emitters, uint32_t count, const RHI::ParticleFrameSettings* settings)
	{
		if (g_renderer && settings) g_renderer->SetParticleEmitters(emitters, emitters ? count : 0, *settings);
	}

	// 計測値 (生存数 / GPU の時間。GPU の値は 2 フレーム前)
	RENDERER_API void Renderer_GetParticleStats(RHI::ParticleStats* outStats)
	{
		if (outStats) *outStats = g_renderer ? g_renderer->GetParticleStats() : RHI::ParticleStats();
	}

	// ======================================================================
	// v5.1 VX1 : VFX (VisualEffect) の粒 (C# の VisualEffectSystem が使う。GPU パーティクルとは別の池)
	// ======================================================================
	RENDERER_API void Renderer_SetVfxCapacity(uint32_t capacity)
	{
		if (g_renderer) g_renderer->SetVfxCapacity(capacity);
	}

	// 曲線 / グラデーションの表 (rows 行 × 128 点 × float4)。変わった時だけ
	RENDERER_API void Renderer_SetVfxLut(const float* rgba, uint32_t rows)
	{
		if (g_renderer) g_renderer->SetVfxLut(rgba, rgba ? rows : 0);
	}

	RENDERER_API void Renderer_SetVfxEmitters(const RHI::VfxEmitterData* emitters, uint32_t count, const RHI::VfxFrameSettings* settings)
	{
		if (g_renderer && settings) g_renderer->SetVfxEmitters(emitters, emitters ? count : 0, *settings);
	}

	RENDERER_API void Renderer_GetVfxStats(RHI::VfxStats* outStats)
	{
		if (outStats) *outStats = g_renderer ? g_renderer->GetVfxStats() : RHI::VfxStats();
	}

	RENDERER_API uint32_t Renderer_GetVfxEmitterAlive(uint32_t* outCounts, uint32_t count)
	{
		return g_renderer ? g_renderer->GetVfxEmitterAlive(outCounts, count) : 0u;
	}

	// v5.2 VX2 : VFX Editor のプレビューの窓のカメラ (毎フレーム。null / PreviewView = 0 で無し)
	// v5.3 VX3 : Mesh の粒のメッシュ (models[i] のサブメッシュ subMeshes[i]。RenderBits のメッシュの番号 = i)
	RENDERER_API void Renderer_SetVfxMeshes(const uint32_t* models, const uint32_t* subMeshes, uint32_t count)
	{
		if (g_renderer) g_renderer->SetVfxMeshes(models, subMeshes, count);
	}

	// v5.4 VX4 : 自分のシェーダーの粒 (slot 0〜15。customShader = Renderer_CreateCustomShader の番号、0 = 外す。params = float4 × paramCount)
	RENDERER_API void Renderer_SetVfxShader(uint32_t slot, uint32_t customShader, const float* params, uint32_t paramCount)
	{
		if (g_renderer) g_renderer->SetVfxShader(slot, customShader, params, paramCount);
	}

	// v5.5 VX5 : 自分のモジュール (VFX Graph) のカーネルを作る。別のスレッドから呼んでよい。戻り値 = 番号 (0 = 失敗。error にコンパイラーの文)
	RENDERER_API uint32_t Renderer_CreateVfxKernel(const char* source, char* error, uint32_t errorCapacity)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi || !source) return 0;
		return rhi->CreateVfxKernel(source, error, errorCapacity);
	}

	RENDERER_API void Renderer_DestroyVfxKernel(uint32_t kernel)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->DestroyVfxKernel(kernel);
	}

	// 毎フレーム : kernels = スロット (0〜15) ごとのカーネルの番号 (0 = 無し)、params = エミッターごとの値 (float4 × paramCount)、flags = 1 : 粒ごとの自分の値
	RENDERER_API void Renderer_SetVfxCustom(const uint32_t* kernels, uint32_t kernelCount, const float* params, uint32_t paramCount, uint32_t flags)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetVfxCustom(kernels, kernelCount, params, paramCount, flags);
	}

	// 点の表 (Point Cache。float4 × count。変わった時だけ)
	RENDERER_API void Renderer_SetVfxPoints(const float* points, uint32_t count)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetVfxPoints(points, count);
	}

	// v5.6 VX6 : 当たりと力の世界 (毎フレーム。float4 × count。Collider / 力の場 / 体積の見出し。並びは vfxSim.shader の g_World)
	RENDERER_API void Renderer_SetVfxWorld(const float* data, uint32_t count)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetVfxWorld(data, count);
	}

	// v5.6 VX6 : 体積の中身 (SDF / ベクトル場。half4 = uint2 × count。変わった時だけ)
	RENDERER_API void Renderer_SetVfxVolumes(const uint32_t* data, uint32_t count)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetVfxVolumes(data, count);
	}

	// v5.7 VX7 : Seek の刻み (次のフレームの VFX の更新の前に回す。steps = [刻み][slotCount] のエミッター、SEEK の印の物だけ動く)
	RENDERER_API void Renderer_SetVfxSeek(const uint32_t* slots, uint32_t slotCount, const RHI::VfxEmitterData* steps, uint32_t stepCount, float stepDeltaTime)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetVfxSeek(slots, slotCount, steps, stepCount, stepDeltaTime);
	}

	// v5.7 VX7 : CPU へのイベント (FRAME_COUNT フレーム前の物)。写した数を返す。stats は無くてよい
	RENDERER_API uint32_t Renderer_GetVfxEvents(RHI::VfxEventRecord* outEvents, uint32_t capacity, RHI::VfxEventStats* outStats)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi)
		{
			if (outStats) *outStats = RHI::VfxEventStats();
			return 0;
		}
		return rhi->GetVfxEvents(outEvents, capacity, outStats);
	}

	// v5.8 VX8 : エミッターごとの粒の範囲 (FRAME_COUNT フレーム前。6 float ずつ)。写した数を返す
	RENDERER_API uint32_t Renderer_GetVfxEmitterBounds(float* outBounds, uint32_t count)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->GetVfxEmitterBounds(outBounds, count) : 0u;
	}

	// v5.8 VX8 : カーネルを作り、DXIL も返す (bytecode が null / capacity が足りない時は bytecodeSize に大きさだけ)
	RENDERER_API uint32_t Renderer_CreateVfxKernelEx(const char* source, uint8_t* bytecode, uint32_t capacity, uint32_t* bytecodeSize, char* error, uint32_t errorCapacity)
	{
		if (bytecodeSize) *bytecodeSize = 0;
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi || !source) return 0;
		return rhi->CreateVfxKernelEx(source, bytecode, capacity, bytecodeSize, error, errorCapacity);
	}

	// v5.8 VX8 : DXIL からカーネルを作る (書き出したゲーム。DXC を使わない)
	RENDERER_API uint32_t Renderer_CreateVfxKernelBytecode(const uint8_t* bytecode, uint32_t size, char* error, uint32_t errorCapacity)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi || !bytecode) return 0;
		return rhi->CreateVfxKernelFromBytecode(bytecode, size, error, errorCapacity);
	}

	// v5.8 VX8 : カーネルのキャッシュの鍵 (0 = 読めない)
	RENDERER_API uint64_t Renderer_GetVfxKernelKey(const char* source)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi && source ? rhi->GetVfxKernelKey(source) : 0ull;
	}

	RENDERER_API void Renderer_SetVfxPreview(const RHI::VfxPreviewView* preview)
	{
		if (g_renderer) g_renderer->SetVfxPreview(preview ? *preview : RHI::VfxPreviewView());
	}

	// MSAA で使えるサンプル数の上限 (1 なら MSAA は使えない)
	RENDERER_API uint32_t Renderer_GetMaxSampleCount()
	{
		return g_renderer ? g_renderer->GetMaxSampleCount() : 1;
	}

	// 全画面のシェーダー (filePath の VSFullscreen と entry)。戻り値はハンドル (失敗時 INVALID_HANDLE)
	RENDERER_API uint32_t Renderer_LoadFullscreenShader(const wchar_t* filePath, const char* entry)
	{
		return (g_renderer && filePath && entry) ? g_renderer->LoadFullscreenShader(filePath, entry).Index : Renderer::INVALID_HANDLE;
	}

	// v2.5 : 全画面のシェーダーをソースから作る (プロジェクトのポストエフェクト)。戻り値 = 番号 (失敗時 INVALID_HANDLE。error にコンパイラーの文)
	RENDERER_API uint32_t Renderer_CreateFullscreenShaderSource(const char* source, const char* name, const char* entry, char* error, uint32_t errorCapacity)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi || !source || !entry) return Renderer::INVALID_HANDLE;
		return rhi->CreateFullscreenShaderSource(source, name, entry, error, errorCapacity).Index;
	}

	// v2.5 : このフレームの全画面のパスが読む値の塊 (float4 × count)。Renderer_Render の直前に毎フレーム呼ぶ (0 個で空にする)
	RENDERER_API void Renderer_SetPassData(const float* data, uint32_t float4Count)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetPassData(data, float4Count);
	}

	// ライト (変わった時だけ呼べばよい)
	RENDERER_API void Renderer_SetLights(const RHI::LightData* lights, uint32_t count)
	{
		if (g_renderer) g_renderer->SetLights(lights, count);
	}

	RENDERER_API void Renderer_SetLightingSettings(const RHI::LightingSettings* settings)
	{
		if (g_renderer && settings) g_renderer->SetLightingSettings(*settings);
	}

	// GPU の処理 (描画 + 転送) が全て終わるまで待つ (読み込み時間の計測など)
	RENDERER_API void Renderer_WaitForGpu()
	{
		if (g_renderer) g_renderer->WaitForGpu();
	}

	// ==============================================================
	// モデル / 描画オブジェクト
	// ==============================================================

	// OBJ モデルを読み込む。戻り値 = モデルのハンドル (失敗時 0xFFFFFFFF)
	RENDERER_API uint32_t Renderer_LoadModel(const wchar_t* filePath, uint32_t* outSubMeshCount)
	{
		if (outSubMeshCount) *outSubMeshCount = 0;
		if (g_renderer == nullptr || filePath == nullptr) return Renderer::INVALID_HANDLE;
		return g_renderer->LoadModel(filePath, outSubMeshCount);
	}

	// v1.17 (S4) : モデルを別のスレッドで読み始める (解析 + テクスチャのデコード)。戻り値 = 読み込みの番号 (0 = 始められなかった)
	RENDERER_API uint32_t Renderer_BeginLoadModel(const wchar_t* filePath)
	{
		if (g_renderer == nullptr || filePath == nullptr) return 0;
		return g_renderer->BeginLoadModel(filePath);
	}

	// v1.17 (S4) : 読み込みを終える (メインスレッド。GPU への登録)。wait = 0 なら終わっていない時はすぐ戻る
	// 戻り値 = 0 まだ / 1 できた (outHandle) / 2 失敗 / 3 知らない番号
	RENDERER_API int32_t Renderer_FinishLoadModel(uint32_t job, int32_t wait, uint32_t* outHandle, uint32_t* outSubMeshCount)
	{
		if (outHandle) *outHandle = Renderer::INVALID_HANDLE;
		if (outSubMeshCount) *outSubMeshCount = 0;
		if (g_renderer == nullptr) return 3;
		return g_renderer->FinishLoadModel(job, wait != 0, outHandle, outSubMeshCount);
	}

	// モデルの形 (位置 xyz とインデックス) を写す (衝突判定のメッシュ用)。positions / indices が nullptr なら数だけ
	RENDERER_API bool Renderer_GetModelGeometry(uint32_t model, float* positions, uint32_t maxVertices, uint32_t* indices, uint32_t maxIndices,
	                                            uint32_t* outVertexCount, uint32_t* outIndexCount)
	{
		if (outVertexCount) *outVertexCount = 0;
		if (outIndexCount)  *outIndexCount  = 0;
		return g_renderer ? g_renderer->GetModelGeometry(model, positions, maxVertices, indices, maxIndices, outVertexCount, outIndexCount) : false;
	}

	// v1.5 : サブメッシュ s の読み込んだマテリアル。texture / name は書く先の文字数 (終わりの 0 を含む) まで。戻り値 = あったか
	RENDERER_API bool Renderer_GetModelMaterialInfo(uint32_t model, uint32_t subMesh, Renderer::ModelMaterialInfo* info,
	                                                wchar_t* texture, uint32_t textureCapacity, wchar_t* name, uint32_t nameCapacity)
	{
		std::wstring texturePath, materialName;
		if (!g_renderer || !g_renderer->GetModelMaterialInfo(model, subMesh, info, texturePath, materialName)) return false;
		auto copy = [](const std::wstring& source, wchar_t* destination, uint32_t capacity)
		{
			if (!destination || capacity == 0) return;
			const size_t count = (std::min)(source.size(), static_cast<size_t>(capacity - 1));
			std::wmemcpy(destination, source.c_str(), count);
			destination[count] = L'\0';
		};
		copy(texturePath, texture, textureCapacity);
		copy(materialName, name, nameCapacity);
		return true;
	}

	// モデルを置く描画オブジェクトを count 個まとめて作る (原点に置かれる)
	RENDERER_API void Renderer_CreateRenderObjects(uint32_t model, uint32_t count, uint32_t* outHandles)
	{
		if (g_renderer) g_renderer->CreateRenderObjects(model, count, outHandles);
	}

	// 描画オブジェクトをまとめて削除する
	RENDERER_API void Renderer_DestroyRenderObjects(const uint32_t* handles, uint32_t count)
	{
		if (g_renderer) g_renderer->DestroyRenderObjects(handles, count);
	}

	// 描画オブジェクトのワールド行列をまとめて設定する (動いたものだけ。matrices = 16 float × count)
	RENDERER_API void Renderer_SetRenderObjectTransforms(const uint32_t* handles, const float* matrices, uint32_t count)
	{
		if (g_renderer) g_renderer->SetRenderObjectTransforms(handles, matrices, count);
	}

	// ==============================================================
	// カメラ / 設定 / プロファイラー
	// ==============================================================

	RENDERER_API void Renderer_SetCamera(const Renderer::CameraDesc* camera)
	{
		if (g_renderer && camera) g_renderer->SetCamera(*camera);
	}

	// v1.5 : 複数のカメラ (描画パスの SetCamera(番号) で切り替える)
	RENDERER_API void Renderer_SetCameras(const Renderer::CameraDesc* cameras, uint32_t count)
	{
		if (g_renderer && cameras) g_renderer->SetCameras(cameras, count);
	}

	// ExecuteIndirect で描くか (false なら描画ごとに DrawIndexedInstanced)
	RENDERER_API void Renderer_SetIndirectDraw(bool enabled)
	{
		if (g_renderer) g_renderer->SetIndirectDrawEnabled(enabled);
	}

	// インスタンシングするか (同じメッシュを 1 回の描画にまとめる)
	RENDERER_API void Renderer_SetInstancing(bool enabled)
	{
		if (g_renderer) g_renderer->SetInstancingEnabled(enabled);
	}

	// GPU カリングするか (ExecuteIndirect の時だけ効く)
	RENDERER_API void Renderer_SetGpuCulling(bool enabled)
	{
		if (g_renderer) g_renderer->SetGpuCullingEnabled(enabled);
	}

	// オクルージョンカリングするか (GPU カリングの時だけ効く)
	RENDERER_API void Renderer_SetOcclusionCulling(bool enabled)
	{
		if (g_renderer) g_renderer->SetOcclusionCullingEnabled(enabled);
	}

	// v7.8 ST5 : 塊 (クラスター) ごとのカリングをするか (GPU カリングの時だけ効く)
	RENDERER_API void Renderer_SetClusterCulling(bool enabled)
	{
		if (g_renderer) g_renderer->SetClusterCullingEnabled(enabled);
	}

	// v7.8 ST5 : エディターの Clusters の表示中 (塊の描画をつなげない)
	RENDERER_API void Renderer_SetClusterView(bool enabled)
	{
		if (g_renderer) g_renderer->SetClusterViewEnabled(enabled);
	}

	// v7.8 ST5 : モデルの塊 (48byte ずつ。Padding[0] = サブメッシュの番号、FirstIndex はサブメッシュの先頭から)。count = 0 で消す
	RENDERER_API bool Renderer_SetModelClusters(uint32_t model, const RHI::MeshClusterDesc* clusters, uint32_t count)
	{
		return g_renderer ? g_renderer->SetModelClusters(model, clusters, count) : false;
	}

	// プロファイラー (F1) に任意の値を表示する。C# の処理時間などに使う
	RENDERER_API void Renderer_ReportProfilerValue(const char* name, double value)
	{
		if (g_renderer && name) g_renderer->ReportProfilerValue(name, value);
	}

	// プロファイラー (F1) を出す / 隠す (ED3。エディターは最初は隠す)
	RENDERER_API void Renderer_SetProfilerVisible(bool visible)
	{
		if (g_renderer) g_renderer->SetProfilerVisible(visible);
	}

	RENDERER_API bool Renderer_IsProfilerVisible()
	{
		return g_renderer && g_renderer->IsProfilerVisible();
	}

	// プロファイラー (F1) に任意の文字列を表示する (例 : 描画パイプラインの名前)
	RENDERER_API void Renderer_SetProfilerInfo(const char* name, const char* text)
	{
		if (g_renderer && name && text) g_renderer->SetProfilerInfo(name, text);
	}

	// ==============================================================
	// v1.10 : プロファイラーの計測値を読む (エディターが自分の ImGui の窓に出す)
	//   以前は RHI.dll の ImGui の窓 (F1) に描くだけで、C# からは読めなかった
	// ==============================================================
	namespace
	{
		// 文字列を C# の領域へ写す (終わりの 0 を含めて size 以内)。戻り値 = 元の長さ (0 終わりを除く)
		uint32_t copyText(const char* text, char* out, uint32_t size)
		{
			if (!text) { if (out && size > 0) out[0] = '\0'; return 0; }
			const size_t length = strlen(text);
			if (out && size > 0)
			{
				const size_t n = (std::min)(length, static_cast<size_t>(size - 1));
				memcpy(out, text, n);
				out[n] = '\0';
			}
			return static_cast<uint32_t>(length);
		}
	}

	// F1 の窓を使うか (エディターは false : 自分の窓で出す。F1 も入力の横取りもしなくなる)
	RENDERER_API void Renderer_SetProfilerOverlayEnabled(bool enabled)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetProfilerOverlayEnabled(enabled);
	}

	RENDERER_API bool Renderer_GetProfilerFrame(RHI::ProfilerFrameData* out)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi && out && rhi->GetProfilerFrame(*out);
	}

	// 値を足された順に values へ。戻り値 = 全部の数
	RENDERER_API uint32_t Renderer_GetProfilerValues(double* values, uint32_t capacity)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->GetProfilerValues(values, capacity) : 0;
	}

	RENDERER_API uint32_t Renderer_GetProfilerValueName(uint32_t index, char* out, uint32_t size)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return copyText(rhi ? rhi->GetProfilerValueName(index) : nullptr, out, size);
	}

	RENDERER_API uint32_t Renderer_GetProfilerInfoCount()
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->GetProfilerInfoCount() : 0;
	}

	RENDERER_API bool Renderer_GetProfilerInfo(uint32_t index, char* name, uint32_t nameSize, char* text, uint32_t textSize)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		const char* n = nullptr;
		const char* t = nullptr;
		if (!rhi || !rhi->GetProfilerInfo(index, &n, &t)) return false;
		copyText(n, name, nameSize);
		copyText(t, text, textSize);
		return true;
	}

	RENDERER_API uint32_t Renderer_GetGpuName(char* out, uint32_t size)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return copyText(rhi ? rhi->GetGpuName() : nullptr, out, size);
	}

	// ==============================================================
	// v1.10 P2 : 描画パス (BeginPass / EndPass) の名前と時間、レンダーターゲットの名前
	// ==============================================================

	// 名前を登録して番号をもらう (同じ名前なら同じ番号。C# の RenderCommandBuffer.BeginPass が使う)
	RENDERER_API uint32_t Renderer_RegisterPassName(const char* name)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->RegisterPassName(name) : 0;
	}

	RENDERER_API uint32_t Renderer_GetPassName(uint32_t id, char* out, uint32_t size)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return copyText(rhi ? rhi->GetPassName(id) : nullptr, out, size);
	}

	// パスごとに GPU の時間を計るか (エディターの GPU Usage の窓が開いている間だけ true)
	RENDERER_API void Renderer_SetPassTimingEnabled(bool enabled)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetPassTimingEnabled(enabled);
	}

	// 最後に読めたフレームのパスの時間 (始まった順)。戻り値 = 全部の数
	RENDERER_API uint32_t Renderer_GetPassTimings(RHI::PassTiming* out, uint32_t capacity)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->GetPassTimings(out, capacity) : 0;
	}

	// レンダーターゲットに名前を付ける (PIX / RenderDoc / デバッグレイヤーの表示)
	RENDERER_API void Renderer_SetRenderTargetName(uint32_t handle, const char* name)
	{
		RHI::RenderTargetHandle target;
		target.Index = handle;
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetRenderTargetName(target, name);
	}

	// v7.9 L2D2 : 外の描画 (RenderCommandType::DrawExternal)。callback は Live2D.dll などが返す関数。戻り値 = 番号 (失敗時 0)
	RENDERER_API uint32_t Renderer_RegisterExternalDraw(RHI::ExternalDrawCallback callback, void* user)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->RegisterExternalDraw(callback, user) : 0;
	}

	RENDERER_API void Renderer_UnregisterExternalDraw(uint32_t id)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->UnregisterExternalDraw(id);
	}

	RENDERER_API uint32_t Renderer_GetExternalDrawCount()
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		return rhi ? rhi->GetExternalDrawCount() : 0;
	}

	// ==============================================================
	// v1.12 P3 : Render Graph Viewer (パスごとのリソースの読み書き / バリア) と Memory の窓
	// ==============================================================

	// 記録するか (エディターの Render Graph Viewer / Memory の窓が開いている間だけ true)
	RENDERER_API void Renderer_SetRenderGraphCapture(bool enabled)
	{
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetRenderGraphCapture(enabled);
	}

	// 最後に記録したフレーム (各配列の数は out の数へ。capacity を超えた分は写さない)。戻り値 = 記録があるか
	RENDERER_API bool Renderer_GetRenderGraph(RHI::RenderGraphPass* passes, uint32_t passCapacity, uint32_t* passCount,
	                                          RHI::RenderGraphResource* resources, uint32_t resourceCapacity, uint32_t* resourceCount,
	                                          RHI::RenderGraphAccess* accesses, uint32_t accessCapacity, uint32_t* accessCount)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi)
		{
			if (passCount) *passCount = 0;
			if (resourceCount) *resourceCount = 0;
			if (accessCount) *accessCount = 0;
			return false;
		}
		return rhi->GetRenderGraph(passes, passCapacity, passCount, resources, resourceCapacity, resourceCount, accesses, accessCapacity, accessCount);
	}

	RENDERER_API uint32_t Renderer_GetRenderTargetName(uint32_t handle, char* out, uint32_t size)
	{
		RHI::RenderTargetHandle target;
		target.Index = handle;
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi) { if (out && size > 0) out[0] = 0; return 0; }
		return rhi->GetRenderTargetName(target, out, size);
	}

	// ==============================================================
	// v1.13 P4 : Frame Debugger
	// ==============================================================

	// 毎フレーム設定する (Enabled の間は 1 個ずつ描いてイベントを数え、StopEvent で止めて描画先を写す)
	RENDERER_API void Renderer_SetFrameDebugger(const RHI::FrameDebugSettings* settings)
	{
		if (!settings) return;
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetFrameDebugger(*settings);
	}

	RENDERER_API bool Renderer_GetFrameDebugEvents(RHI::FrameDebugEvent* events, uint32_t eventCapacity, uint32_t* eventCount,
	                                               RHI::RenderGraphPass* passes, uint32_t passCapacity, uint32_t* passCount,
	                                               RHI::FrameDebugResult* result)
	{
		auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr;
		if (!rhi)
		{
			if (eventCount) *eventCount = 0;
			if (passCount) *passCount = 0;
			return false;
		}
		return rhi->GetFrameDebugEvents(events, eventCapacity, eventCount, passes, passCapacity, passCount, result);
	}

	// RHI の物の番号 → 描画オブジェクトのハンドル (C# の MeshRenderer.Handle と同じ。無ければ 0xFFFFFFFF)
	RENDERER_API uint32_t Renderer_FindRenderObjectByRhiObject(uint32_t rhiObject)
	{
		return g_renderer ? g_renderer->FindRenderObjectByRhiObject(rhiObject) : 0xFFFFFFFFu;
	}

	// UI で中身を見るレンダーターゲット (毎フレーム UI の前に読める状態にする。0xFFFFFFFF で止める)
	RENDERER_API void Renderer_SetDebugReadTarget(uint32_t handle)
	{
		RHI::RenderTargetHandle target;
		target.Index = handle;
		if (auto* rhi = g_renderer ? g_renderer->GetRHI() : nullptr) rhi->SetDebugReadTarget(target);
	}
}

/************************************
* End of file
************************************/
