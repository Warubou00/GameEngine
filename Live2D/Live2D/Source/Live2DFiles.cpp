// =============================================================================
// Live2D.dll (v7.9 L2D2) : ファイルの読み込み
// =============================================================================
#include "Live2DFiles.hpp"

#include <cstdio>

#include <windows.h>
#include <wincodec.h>
#include <wrl/client.h>

#pragma comment(lib, "windowscodecs.lib")
#pragma comment(lib, "ole32.lib")

using Microsoft::WRL::ComPtr;

namespace Live2DEngine
{
    std::wstring ToWide(const std::string& utf8)
    {
        const int length = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), -1, nullptr, 0);
        std::wstring result(length > 0 ? length - 1 : 0, L'\0');
        if (length > 1) MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), -1, &result[0], length);
        return result;
    }

    bool ReadAllBytes(const std::string& path, std::vector<uint8_t>& out)
    {
        FILE* file = nullptr;
        if (_wfopen_s(&file, ToWide(path).c_str(), L"rb") != 0 || file == nullptr) return false;
        std::fseek(file, 0, SEEK_END);
        const long size = std::ftell(file);
        std::fseek(file, 0, SEEK_SET);
        out.resize(size > 0 ? static_cast<size_t>(size) : 0);
        const size_t read = size > 0 ? std::fread(out.data(), 1, static_cast<size_t>(size), file) : 0;
        std::fclose(file);
        return size > 0 && read == out.size();
    }

    bool LoadPngRgba(const std::string& path, uint32_t& width, uint32_t& height, std::vector<uint8_t>& rgba)
    {
        // COM はこのスレッドで初めてなら始める (エンジンが既に始めていれば S_FALSE / RPC_E_CHANGED_MODE。どちらでも WIC は使える)
        const HRESULT co = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        bool ok = false;
        {
            ComPtr<IWICImagingFactory> factory;
            ComPtr<IWICBitmapDecoder> decoder;
            ComPtr<IWICBitmapFrameDecode> frame;
            ComPtr<IWICFormatConverter> converter;
            if (SUCCEEDED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory))) &&
                SUCCEEDED(factory->CreateDecoderFromFilename(ToWide(path).c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnDemand, &decoder)) &&
                SUCCEEDED(decoder->GetFrame(0, &frame)) &&
                SUCCEEDED(factory->CreateFormatConverter(&converter)) &&
                SUCCEEDED(converter->Initialize(frame.Get(), GUID_WICPixelFormat32bppRGBA, WICBitmapDitherTypeNone, nullptr, 0.0, WICBitmapPaletteTypeCustom)))
            {
                UINT w = 0, h = 0;
                converter->GetSize(&w, &h);
                width = w;
                height = h;
                rgba.resize(static_cast<size_t>(w) * h * 4);
                ok = w > 0 && h > 0 && SUCCEEDED(converter->CopyPixels(nullptr, w * 4, static_cast<UINT>(rgba.size()), rgba.data()));
            }
        }
        if (SUCCEEDED(co)) CoUninitialize();
        return ok;
    }
}
