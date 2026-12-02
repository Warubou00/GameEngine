/***********************************************************************************
* @file    oggVorbis.h
* @brief   自前の OGG Vorbis の解凍 (Vorbis I)
* @details v4.3 (SD3) : 外部のライブラリ (libvorbis / stb_vorbis) を使わずに、仕様 (Vorbis I specification) から書いた
*          - Ogg : ページ (CRC を確かめる) / パケット (lacing)。最初の論理ストリームだけ (連結した OGG の 2 本目以降は読まない)
*          - ヘッダー : 識別 / コメント (LOOPSTART / LOOPLENGTH / LOOPEND) / セットアップ (コードブック / 床 / 残り / マッピング / モード)
*          - 音のパケット : 床 1 (floor 1) / 残り (residue 0 / 1 / 2) / チャンネルの結合 (square polar) / 逆 MDCT (n/4 点の FFT) / 窓 / 重ね合わせ
*          - 床 0 (floor 0。2002 年頃からエンコーダーが使っていない古い形) は対応しない (読み込みで失敗する)
*          Setup は読み込んだ音ごとに 1 つ (共有。読むだけ)、Decoder は鳴らす 1 本ごとに 1 つ (ストリーム / Decompress)
*
* @author  Keigo Onari
* @date    2026/12/02
* @version v_1.0.0
*
* @copyright
* Copyright (c) 2024 Keigo Onari. All rights reserved.
************************************************************************************/
#pragma once
#ifndef AUDIO_OGG_VORBIS_H_
#define AUDIO_OGG_VORBIS_H_

#include <cstdint>
#include <memory>
#include <string>
#include <vector>
#include "byteSource.h"

namespace Audio
{
	namespace Vorbis
	{
		// ---------- Setup の中身 ----------
		struct Codebook
		{
			uint32_t dimensions = 0;
			uint32_t entries    = 0;
			uint32_t usedEntries = 0;
			int32_t  singleEntry = -1;           // 使う物が 1 つだけの時のその番号
			std::vector<uint8_t>  lengths;       // 0 = 使わない
			// 短い符号 (FAST_BITS 以下) は表で引く。ビットはパケットから下の桁から読むので、符号を反転した値で引く
			static constexpr int FAST_BITS = 10;
			std::vector<int16_t>  fastEntry;     // 1 << FAST_BITS 個。-1 = 表に無い (長い符号)
			std::vector<uint8_t>  fastLength;
			struct LongCode { uint32_t code; uint8_t length; uint32_t entry; };
			std::vector<LongCode> longCodes;
			uint32_t lookupType = 0;
			std::vector<float>    values;        // entries × dimensions (lookupType 1 / 2 の時)
		};

		struct Floor1
		{
			uint32_t partitions = 0;
			uint8_t  partitionClass[32]{};
			uint8_t  classDimensions[16]{};
			uint8_t  classSubclasses[16]{};
			int16_t  classMasterbook[16]{};
			int16_t  subclassBooks[16][8]{};
			uint32_t multiplier = 1;
			uint32_t rangeBits  = 0;
			uint32_t values     = 0;
			uint16_t x[65]{};
			uint8_t  sorted[65]{};     // x の小さい順の番号
			uint8_t  lowNeighbor[65]{};
			uint8_t  highNeighbor[65]{};
		};

		struct Residue
		{
			uint32_t type = 0;
			uint32_t begin = 0, end = 0, partitionSize = 1;
			uint32_t classifications = 1;
			uint32_t classbook = 0;
			int16_t  books[64][8]{};   // [分類][段] (-1 = 無し)
		};

		struct Mapping
		{
			uint32_t submaps = 1;
			uint32_t couplingSteps = 0;
			uint8_t  magnitude[256]{};
			uint8_t  angle[256]{};
			uint8_t  mux[256]{};
			uint8_t  submapFloor[16]{};
			uint8_t  submapResidue[16]{};
		};

		struct Mode
		{
			uint8_t blockFlag = 0;
			uint8_t mapping   = 0;
		};

		struct Mdct
		{
			uint32_t n = 0;
			std::vector<float> preCos, preSin;     // n/4 個 : e^{-iπk/M} (M = n/2)
			std::vector<float> postCos, postSin;   // n/4 個 : e^{-iπ(4k+1)/(4M)}
			std::vector<float> fftCos, fftSin;     // n/8 個 : e^{-2πij/Q} (Q = n/4)
			std::vector<uint16_t> bitReverse;      // n/4 個
		};

		struct Page
		{
			uint64_t offset = 0;
			int64_t  granule = -1;     // -1 = このページで終わるパケットが無い
			uint32_t headerSize = 0;   // 27 + セグメントの数
			uint32_t bodySize = 0;
			uint8_t  flags = 0;        // 1 = 前のページの続き / 2 = 最初 / 4 = 最後
		};

		/// <summary>
		/// 読み込んだ OGG Vorbis のヘッダーとページの一覧 (音ごとに 1 つ。読むだけなので複数の Decoder で共有してよい)
		/// </summary>
		class Setup
		{
		public:
			// ファイル全体のページを確かめ (CRC)、ヘッダーを読む。失敗時は null (error に理由)
			static std::shared_ptr<Setup> Open(ByteSource& source, std::string* error);

			uint32_t channels   = 0;
			uint32_t sampleRate = 0;
			uint32_t blockSize[2]{};
			uint64_t totalFrames = 0;     // 最後のページの granule
			uint64_t startTrim   = 0;     // 最初のページで捨てるサンプル (granule が足りない時)
			// コメントのループ点 (LOOPSTART / LOOPLENGTH or LOOPEND。フレーム。無ければ 0 / 0)
			uint64_t loopStart = 0, loopEnd = 0;
			std::string vendor;

			std::vector<Codebook> codebooks;
			std::vector<Floor1>   floors;
			std::vector<Residue>  residues;
			std::vector<Mapping>  mappings;
			std::vector<Mode>     modes;
			uint32_t modeBits = 0;
			Mdct     mdct[2];
			std::vector<float> slope[2];   // 窓の坂 (blockSize[i] / 2 個)

			std::vector<Page> pages;
			std::vector<uint32_t> granulePages;   // granule のあるページの番号 (granule の順。Seek の二分探索)
			uint32_t audioPage = 0;        // 最初の音のパケットが始まるページ
			uint32_t audioSegment = 0;     // そのページの何番目のセグメントから

			uint64_t MemoryBytes() const;
			// パケットの最初のバイトからブロックの大きさ (0 = 音のパケットでない)
			uint32_t PacketBlockSize(const uint8_t* packet, size_t size) const;
		};

		/// <summary>
		/// ページからパケットを順に取り出す (Setup::Open のヘッダーと Decoder で使う)
		/// </summary>
		class PacketReader
		{
		public:
			void Reset(const std::vector<Page>* pages, ByteSource* source) { _pages = pages; _source = source; _loaded = false; _page = 0; _ended = false; }
			// page の segment 番目のセグメントから読む。skipContinued : 最初の (前のページからの続きの) パケットを捨てる
			bool Start(uint32_t page, uint32_t segment, bool skipContinued);
			// 次のパケット (Packet())。無ければ false
			bool Next();
			const std::vector<uint8_t>& Packet() const { return _packet; }
			uint32_t PacketEndPage() const { return _endPage; }   // 今のパケットが終わったページ
			// 次に読む所 (ページ / セグメント)
			uint32_t CurrentPage() const { return _page; }
			uint32_t Segment() const { return _segment; }
			bool     SegmentsLeft() const { return _loaded && _segment < _segmentCount; }
			// ページの頭と中身を読む (lacing / 中身)。壊れていれば false
			bool Load(uint32_t page);
			const uint8_t* Lacing() const { return _data.data(); }
			const uint8_t* Body() const { return _data.data() + _segmentCount; }
			uint32_t SegmentCount() const { return _segmentCount; }

		private:
			const std::vector<Page>* _pages = nullptr;
			ByteSource* _source = nullptr;
			std::vector<uint8_t> _data;
			std::vector<uint8_t> _packet;
			uint32_t _page = 0, _segment = 0, _segmentCount = 0, _endPage = 0;
			size_t   _bodyPos = 0;
			bool     _loaded = false, _skip = false, _ended = false;
		};

		/// <summary>
		/// 1 本の解凍 (位置を持つ)。ByteSource は Decoder より長く生きていること
		/// </summary>
		class Decoder
		{
		public:
			Decoder(std::shared_ptr<const Setup> setup, ByteSource* source);

			// frame (0 = 最初) へ飛ぶ (サンプル単位で合わせる。ページの二分探索 + 解凍して捨てる)
			bool Seek(uint64_t frame);
			// float でチャンネルを交互に、最大 maxFrames。返り値 = 書いたフレーム (0 = 終わり)
			uint32_t Read(float* interleaved, uint32_t maxFrames);
			// int16 (切り詰める) で
			uint32_t ReadI16(int16_t* interleaved, uint32_t maxFrames);
			uint64_t Position() const { return _position > 0 ? static_cast<uint64_t>(_position) : 0; }
			bool     Failed() const { return _failed; }

		private:
			bool startAtBeginning(uint64_t target);
			bool startAtPage(uint32_t page, uint64_t target);
			bool decodePacket();               // 1 パケットを解凍して _out に出す (最初は出さない)
			bool fillOutput();                 // _out が空なら解凍する

			std::shared_ptr<const Setup> _setup;
			ByteSource* _source;
			PacketReader _reader;
			bool     _ended = false;
			bool     _failed = false;
			// 解凍
			bool     _havePrevious = false;
			uint32_t _previousSize = 0;
			std::vector<std::vector<float>> _previous;   // 前のブロックの中心から後ろ (窓を掛けた物)
			std::vector<std::vector<float>> _current;    // 今のブロック (n)
			std::vector<std::vector<float>> _residue;    // n/2 (残り → 床を掛けた周波数)
			std::vector<std::vector<float>> _out;        // 出せるサンプル
			std::vector<float> _work;
			std::vector<float> _convert;
			std::vector<int32_t> _floorY;                // ch × 65
			std::vector<uint8_t> _classifications;
			uint32_t _outCount = 0, _outPos = 0;
			int64_t  _center = 0;              // 最後に解凍したブロックの中心のフレームの位置
			int64_t  _position = 0;            // 次に Read で返すフレームの位置
			int64_t  _discardUntil = 0;        // これより前は捨てる (Seek)
		};
	}
}

#endif // AUDIO_OGG_VORBIS_H_

/************************************
* End of file
************************************/
