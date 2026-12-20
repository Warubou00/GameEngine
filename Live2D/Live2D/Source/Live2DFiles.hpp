// =============================================================================
// Live2D.dll (v7.9 L2D2) : ファイルの読み込み (パスは UTF-8)
// =============================================================================
#pragma once

#include <cstdint>
#include <string>
#include <vector>

namespace Live2DEngine
{
    std::wstring ToWide(const std::string& utf8);
    bool ReadAllBytes(const std::string& path, std::vector<uint8_t>& out);
    // PNG などを RGBA8 (乗算済みでない) で読む (WIC)
    bool LoadPngRgba(const std::string& path, uint32_t& width, uint32_t& height, std::vector<uint8_t>& rgba);
}
