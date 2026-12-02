/***********************************************************************************
* @file    byteSource.h
* @brief   音のファイルの読み元 (メモリ / ファイル)
* @details v4.3 (SD3) : WAV / OGG の解析とストリームの読み込みを、メモリ (読み込んだファイル全体) と
*          ファイル (開いたまま少しずつ読む) のどちらからでも同じに書けるようにする
*          - ファイルの物は 1 つのスレッドで使う (ストリームはボイスごとに自分の FileSource を開く)
*
* @author  Keigo Onari
* @date    2026/12/02
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/
#pragma once
#ifndef AUDIO_BYTE_SOURCE_H_
#define AUDIO_BYTE_SOURCE_H_

#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdint>
#include <cstring>
#include <memory>
#include <string>
#include <vector>

namespace Audio
{
	class ByteSource
	{
	public:
		virtual ~ByteSource() = default;
		virtual uint64_t Size() const = 0;
		// offset から size バイト。足りない (ファイルの終わりを越える / 読めない) 時は false
		virtual bool Read(uint64_t offset, void* destination, size_t size) = 0;
		// メモリの物は中身を直接指す (ファイルの物は null)
		virtual const uint8_t* Data() const { return nullptr; }
	};

	// 共有したメモリ (読み込んだファイル全体)。同じ物を何本のストリームで読んでもよい
	class MemorySource final : public ByteSource
	{
	public:
		explicit MemorySource(std::shared_ptr<const std::vector<uint8_t>> bytes) : _bytes(std::move(bytes)) {}
		uint64_t Size() const override { return _bytes ? _bytes->size() : 0; }
		bool Read(uint64_t offset, void* destination, size_t size) override
		{
			if (!_bytes || offset > _bytes->size() || size > _bytes->size() - offset) return false;
			std::memcpy(destination, _bytes->data() + offset, size);
			return true;
		}
		const uint8_t* Data() const override { return _bytes ? _bytes->data() : nullptr; }

	private:
		std::shared_ptr<const std::vector<uint8_t>> _bytes;
	};

	// 開いたままのファイル。64 KB の先読みを持つ (OGG のページの頭 (27 バイト) を 1 つずつ読んでも ReadFile が増えない)
	class FileSource final : public ByteSource
	{
	public:
		~FileSource() override { Close(); }

		bool Open(const std::wstring& path)
		{
			Close();
			_file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
				OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
			if (_file == INVALID_HANDLE_VALUE) return false;
			LARGE_INTEGER size{};
			if (!GetFileSizeEx(_file, &size)) { Close(); return false; }
			_size = static_cast<uint64_t>(size.QuadPart);
			_cache.resize(CACHE_BYTES);
			_cacheOffset = 0;
			_cacheSize   = 0;
			return true;
		}

		void Close()
		{
			if (_file != INVALID_HANDLE_VALUE) CloseHandle(_file);
			_file = INVALID_HANDLE_VALUE;
			_size = 0;
			_cacheSize = 0;
		}

		uint64_t Size() const override { return _size; }

		bool Read(uint64_t offset, void* destination, size_t size) override
		{
			if (_file == INVALID_HANDLE_VALUE || offset > _size || size > _size - offset) return false;
			auto* out = static_cast<uint8_t*>(destination);
			while (size > 0)
			{
				if (offset >= _cacheOffset && offset < _cacheOffset + _cacheSize)
				{
					const size_t inCache = static_cast<size_t>(_cacheOffset + _cacheSize - offset);
					const size_t n = inCache < size ? inCache : size;
					std::memcpy(out, _cache.data() + (offset - _cacheOffset), n);
					out += n; offset += n; size -= n;
					continue;
				}
				// 大きい読み込みは先読みを通さずに直接
				if (size >= CACHE_BYTES) return readDirect(offset, out, size);
				if (!fill(offset)) return false;
			}
			return true;
		}

		// 先読みの大きさ。小さい読み込み (OGG のページ。4 KB ほど) 用。大きい読み込み (PCM / ADPCM のバッファ) は先読みを通さない
		static constexpr size_t CACHE_BYTES = 8 * 1024;

	private:

		bool seek(uint64_t offset)
		{
			LARGE_INTEGER position{};
			position.QuadPart = static_cast<LONGLONG>(offset);
			return SetFilePointerEx(_file, position, nullptr, FILE_BEGIN) != 0;
		}

		bool fill(uint64_t offset)
		{
			if (!seek(offset)) return false;
			const uint64_t left = _size - offset;
			const DWORD want = static_cast<DWORD>(left < CACHE_BYTES ? left : CACHE_BYTES);
			DWORD read = 0;
			if (!ReadFile(_file, _cache.data(), want, &read, nullptr) || read == 0) { _cacheSize = 0; return false; }
			_cacheOffset = offset;
			_cacheSize   = read;
			return true;
		}

		bool readDirect(uint64_t offset, uint8_t* out, size_t size)
		{
			if (!seek(offset)) return false;
			while (size > 0)
			{
				const DWORD want = static_cast<DWORD>(size < 0x40000000 ? size : 0x40000000);
				DWORD read = 0;
				if (!ReadFile(_file, out, want, &read, nullptr) || read == 0) return false;
				out += read; size -= read;
			}
			return true;
		}

		HANDLE _file = INVALID_HANDLE_VALUE;
		uint64_t _size = 0;
		std::vector<uint8_t> _cache;
		uint64_t _cacheOffset = 0;
		size_t   _cacheSize   = 0;
	};
}

#endif // AUDIO_BYTE_SOURCE_H_

/************************************
* End of file
************************************/
