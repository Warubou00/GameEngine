// ==================================================
// file : oggVorbis.cpp
// name : Keigo Onari
// data : 2026/12/02
// ver  : v1.00 (v4.3 SD3)
//
// 自前の OGG Vorbis の解凍 (Vorbis I specification から)
//   1. Ogg のページ : "OggS" / 版 0 / 印 / granule (64bit) / 通し番号 / ページ番号 / CRC / セグメントの数 / lacing の表 / 中身
//      CRC は 0x04C11DB7 (反転しない)、CRC の欄を 0 にして計算する。読み込み時に全部のページを確かめ、壊れたページから後ろは使わない
//   2. パケット : lacing の値が 255 なら続く、255 未満で終わる (ページをまたげる)
//   3. ヘッダー 3 つ (識別 / コメント / セットアップ) → 音のパケット
//   4. 音のパケット : モード → 床 1 (チャンネルごと) → 残り (サブマップごと) → 結合を戻す → 床を掛ける → 逆 MDCT → 窓 → 前のブロックと重ねる
//      出す範囲 = 前のブロックの中心から今のブロックの中心まで (前の大きさ / 4 + 今の大きさ / 4)。最初のパケットは何も出さない
//   ビットはパケットの中で「バイトの下の桁から」読む (ハフマンの符号は上の桁から並ぶので、反転した値で表を引く)
// ==================================================
#include "oggVorbis.h"

#include <algorithm>
#include <cmath>
#include <cstring>

namespace
{
	using namespace Audio::Vorbis;
	constexpr double PI = 3.14159265358979323846;

	// ---------- 小さな道具 ----------
	uint32_t crcTable[256];
	bool     crcReady = false;

	void initCrc()
	{
		if (crcReady) return;
		for (uint32_t i = 0; i < 256; i++)
		{
			uint32_t r = i << 24;
			for (int j = 0; j < 8; j++) r = (r & 0x80000000u) ? (r << 1) ^ 0x04C11DB7u : (r << 1);
			crcTable[i] = r;
		}
		crcReady = true;
	}

	uint32_t oggCrc(const uint8_t* data, size_t size, uint32_t crc)
	{
		for (size_t i = 0; i < size; i++) crc = (crc << 8) ^ crcTable[((crc >> 24) & 0xFF) ^ data[i]];
		return crc;
	}

	uint32_t readU32(const uint8_t* p) { uint32_t v; std::memcpy(&v, p, 4); return v; }
	int64_t  readI64(const uint8_t* p) { int64_t v; std::memcpy(&v, p, 8); return v; }

	int ilog(uint32_t v)
	{
		int r = 0;
		while (v) { r++; v >>= 1; }
		return r;
	}

	float float32Unpack(uint32_t x)
	{
		const uint32_t mantissa = x & 0x1FFFFF;
		const int exponent = static_cast<int>((x & 0x7FE00000u) >> 21);
		const double m = (x & 0x80000000u) ? -static_cast<double>(mantissa) : static_cast<double>(mantissa);
		return static_cast<float>(std::ldexp(m, exponent - 788));
	}

	// r^dims <= entries となる一番大きい r
	uint32_t lookup1Values(uint32_t entries, uint32_t dims)
	{
		auto power = [&](uint64_t base) -> uint64_t
		{
			uint64_t v = 1;
			for (uint32_t i = 0; i < dims; i++) { v *= base; if (v > entries) return static_cast<uint64_t>(entries) + 1; }
			return v;
		};
		uint32_t r = static_cast<uint32_t>(std::floor(std::exp(std::log(static_cast<double>(entries)) / dims)));
		while (power(r + 1) <= entries) r++;
		while (r > 0 && power(r) > entries) r--;
		return r;
	}

	uint32_t reverseBits(uint32_t v, int length)
	{
		uint32_t r = 0;
		for (int i = 0; i < length; i++) { r = (r << 1) | (v & 1); v >>= 1; }
		return r;
	}

	// パケットのビットを下の桁から読む。終わりを越えたら eop を立てて 0 を返す
	struct BitReader
	{
		const uint8_t* data;
		size_t   size;
		size_t   pos  = 0;
		uint64_t acc  = 0;
		int      bits = 0;
		bool     eop  = false;

		BitReader(const uint8_t* d, size_t s) : data(d), size(s) {}

		void fill()
		{
			while (bits <= 56 && pos < size) { acc |= static_cast<uint64_t>(data[pos++]) << bits; bits += 8; }
		}

		uint32_t read(int n)
		{
			if (n == 0) return 0;
			if (bits < n)
			{
				fill();
				if (bits < n) { eop = true; acc = 0; bits = 0; return 0; }
			}
			const uint32_t v = static_cast<uint32_t>(acc & (n >= 32 ? 0xFFFFFFFFull : ((1ull << n) - 1)));
			acc >>= n;
			bits -= n;
			return v;
		}

		bool flag() { return read(1) != 0; }
	};

	// ---------- コードブック ----------
	bool buildHuffman(Codebook& c)
	{
		uint32_t marker[33]{};
		std::vector<uint32_t> codes(c.entries, 0);
		c.usedEntries = 0;
		int maxLength = 0;
		for (uint32_t i = 0; i < c.entries; i++)
		{
			const uint32_t length = c.lengths[i];
			if (length == 0) continue;
			c.usedEntries++;
			c.singleEntry = static_cast<int32_t>(i);
			maxLength = (std::max)(maxLength, static_cast<int>(length));
			uint32_t entry = marker[length];
			if (length < 32 && (entry >> length)) return false;   // 符号が足りない (壊れた表)
			codes[i] = entry;
			for (uint32_t j = length; j > 0; j--)
			{
				if (marker[j] & 1)
				{
					if (j == 1) marker[1]++;
					else marker[j] = marker[j - 1] << 1;
					break;
				}
				marker[j]++;
			}
			for (uint32_t j = length + 1; j < 33; j++)
			{
				if ((marker[j] >> 1) == entry) { entry = marker[j]; marker[j] = marker[j - 1] << 1; }
				else break;
			}
		}
		if (c.usedEntries != 1) c.singleEntry = -1;
		if (c.usedEntries <= 1) return true;

		const int fastBits = (std::min)(Codebook::FAST_BITS, maxLength);
		c.fastEntry.assign(static_cast<size_t>(1) << fastBits, -1);
		c.fastLength.assign(static_cast<size_t>(1) << fastBits, 0);
		for (uint32_t i = 0; i < c.entries; i++)
		{
			const int length = c.lengths[i];
			if (length == 0) continue;
			const uint32_t reversed = reverseBits(codes[i], length);
			if (length <= fastBits)
			{
				for (uint32_t k = reversed; k < (1u << fastBits); k += (1u << length))
				{
					c.fastEntry[k]  = static_cast<int16_t>(i);
					c.fastLength[k] = static_cast<uint8_t>(length);
				}
			}
			else c.longCodes.push_back({ reversed, static_cast<uint8_t>(length), i });
		}
		// 短い物から調べる (よく出る)
		std::sort(c.longCodes.begin(), c.longCodes.end(), [](const Codebook::LongCode& a, const Codebook::LongCode& b) { return a.length < b.length; });
		return true;
	}

	inline int decodeScalar(const Codebook& c, BitReader& br)
	{
		if (c.usedEntries <= 1)
		{
			if (c.singleEntry < 0) { br.eop = true; return -1; }
			br.read(c.lengths[c.singleEntry]);
			return br.eop ? -1 : c.singleEntry;
		}
		if (br.bits < 32) br.fill();
		const uint32_t peek = static_cast<uint32_t>(br.acc);
		const uint32_t index = peek & static_cast<uint32_t>(c.fastEntry.size() - 1);
		const int entry = c.fastEntry[index];
		if (entry >= 0)
		{
			const int length = c.fastLength[index];
			if (length > br.bits) { br.eop = true; return -1; }
			br.acc >>= length;
			br.bits -= length;
			return entry;
		}
		for (const auto& code : c.longCodes)
		{
			const uint32_t mask = code.length >= 32 ? 0xFFFFFFFFu : ((1u << code.length) - 1);
			if ((peek & mask) == code.code)
			{
				if (code.length > br.bits) { br.eop = true; return -1; }
				br.acc >>= code.length;
				br.bits -= code.length;
				return static_cast<int>(code.entry);
			}
		}
		br.eop = true;
		return -1;
	}

	bool readCodebook(BitReader& br, Codebook& c, std::string* error)
	{
		if (br.read(24) != 0x564342) { *error = "codebook sync pattern"; return false; }
		c.dimensions = br.read(16);
		c.entries    = br.read(24);
		if (c.dimensions == 0 || c.entries == 0) { *error = "empty codebook"; return false; }
		c.lengths.assign(c.entries, 0);
		if (!br.flag())
		{
			const bool sparse = br.flag();
			for (uint32_t i = 0; i < c.entries; i++)
			{
				if (sparse && !br.flag()) continue;
				c.lengths[i] = static_cast<uint8_t>(br.read(5) + 1);
			}
		}
		else
		{
			uint32_t current = 0;
			uint32_t length  = br.read(5) + 1;
			while (current < c.entries)
			{
				const uint32_t number = br.read(ilog(c.entries - current));
				if (current + number > c.entries || length > 32) { *error = "ordered codebook lengths"; return false; }
				for (uint32_t i = 0; i < number; i++) c.lengths[current + i] = static_cast<uint8_t>(length);
				current += number;
				length++;
				if (br.eop) break;
			}
		}
		if (br.eop) { *error = "setup header ended in a codebook"; return false; }

		c.lookupType = br.read(4);
		if (c.lookupType == 1 || c.lookupType == 2)
		{
			const float minimum = float32Unpack(br.read(32));
			const float delta   = float32Unpack(br.read(32));
			const int   valueBits = static_cast<int>(br.read(4)) + 1;
			const bool  sequenceP = br.flag();
			const uint64_t lookupValues = c.lookupType == 1 ? lookup1Values(c.entries, c.dimensions) : static_cast<uint64_t>(c.entries) * c.dimensions;
			if (lookupValues == 0 || lookupValues > (1u << 24) || static_cast<uint64_t>(c.entries) * c.dimensions > (1u << 24))
			{
				*error = "codebook lookup table too large";
				return false;
			}
			std::vector<uint32_t> multiplicands(static_cast<size_t>(lookupValues));
			for (auto& m : multiplicands) m = br.read(valueBits);
			if (br.eop) { *error = "setup header ended in a lookup table"; return false; }
			c.values.assign(static_cast<size_t>(c.entries) * c.dimensions, 0.0f);
			for (uint32_t e = 0; e < c.entries; e++)
			{
				float last = 0.0f;
				uint64_t divisor = 1;
				for (uint32_t d = 0; d < c.dimensions; d++)
				{
					const uint64_t offset = c.lookupType == 1 ? (e / divisor) % lookupValues : static_cast<uint64_t>(e) * c.dimensions + d;
					const float value = static_cast<float>(multiplicands[static_cast<size_t>(offset)]) * delta + minimum + last;
					if (sequenceP) last = value;
					c.values[static_cast<size_t>(e) * c.dimensions + d] = value;
					if (c.lookupType == 1) divisor *= lookupValues;
				}
			}
		}
		else if (c.lookupType != 0) { *error = "codebook lookup type"; return false; }

		if (!buildHuffman(c)) { *error = "overpopulated huffman tree"; return false; }
		return true;
	}

	// ---------- 床 1 ----------
	const int FLOOR1_RANGE[4] = { 256, 128, 86, 64 };

	float floorTable[256];
	bool  floorTableReady = false;

	void initFloorTable()
	{
		if (floorTableReady) return;
		// 仕様の floor1_inverse_dB_table (1.0649863e-07 から 1 までの等比。0.5 dB ほどの刻み)
		const double first = 1.0649863e-07;
		for (int i = 0; i < 256; i++) floorTable[i] = static_cast<float>(first * std::pow(1.0 / first, i / 255.0));
		floorTable[255] = 1.0f;
		floorTableReady = true;
	}

	bool readFloor1(BitReader& br, Floor1& f, uint32_t bookCount, std::string* error)
	{
		f.partitions = br.read(5);
		int maxClass = -1;
		for (uint32_t i = 0; i < f.partitions; i++)
		{
			f.partitionClass[i] = static_cast<uint8_t>(br.read(4));
			maxClass = (std::max)(maxClass, static_cast<int>(f.partitionClass[i]));
		}
		for (int c = 0; c <= maxClass; c++)
		{
			f.classDimensions[c] = static_cast<uint8_t>(br.read(3) + 1);
			f.classSubclasses[c] = static_cast<uint8_t>(br.read(2));
			f.classMasterbook[c] = -1;
			if (f.classSubclasses[c])
			{
				f.classMasterbook[c] = static_cast<int16_t>(br.read(8));
				if (static_cast<uint32_t>(f.classMasterbook[c]) >= bookCount) { *error = "floor1 masterbook"; return false; }
			}
			for (int k = 0; k < (1 << f.classSubclasses[c]); k++)
			{
				f.subclassBooks[c][k] = static_cast<int16_t>(static_cast<int>(br.read(8)) - 1);
				if (f.subclassBooks[c][k] >= static_cast<int>(bookCount)) { *error = "floor1 subclass book"; return false; }
			}
		}
		f.multiplier = br.read(2) + 1;
		f.rangeBits  = br.read(4);
		f.x[0] = 0;
		f.x[1] = static_cast<uint16_t>(1u << f.rangeBits);
		f.values = 2;
		for (uint32_t i = 0; i < f.partitions; i++)
		{
			const uint32_t c = f.partitionClass[i];
			for (uint32_t j = 0; j < f.classDimensions[c]; j++)
			{
				if (f.values >= 65) { *error = "floor1 has too many points"; return false; }
				f.x[f.values++] = static_cast<uint16_t>(br.read(static_cast<int>(f.rangeBits)));
			}
		}
		if (br.eop) { *error = "setup header ended in a floor"; return false; }

		// x の順 / 隣の点 (同じ x があると線が引けないので弾く)
		for (uint32_t i = 0; i < f.values; i++) f.sorted[i] = static_cast<uint8_t>(i);
		std::sort(f.sorted, f.sorted + f.values, [&](uint8_t a, uint8_t b) { return f.x[a] < f.x[b]; });
		for (uint32_t i = 1; i < f.values; i++)
		{
			if (f.x[f.sorted[i]] == f.x[f.sorted[i - 1]]) { *error = "floor1 has duplicate points"; return false; }
		}
		for (uint32_t i = 2; i < f.values; i++)
		{
			int low = -1, high = -1;
			for (uint32_t j = 0; j < i; j++)
			{
				if (f.x[j] < f.x[i] && (low < 0 || f.x[j] > f.x[low]))  low  = static_cast<int>(j);
				if (f.x[j] > f.x[i] && (high < 0 || f.x[j] < f.x[high])) high = static_cast<int>(j);
			}
			f.lowNeighbor[i]  = static_cast<uint8_t>(low < 0 ? 0 : low);
			f.highNeighbor[i] = static_cast<uint8_t>(high < 0 ? 1 : high);
		}
		return true;
	}

	bool decodeFloor1(const Setup& s, const Floor1& f, BitReader& br, int32_t* y)
	{
		if (!br.flag()) return false;
		const int range = FLOOR1_RANGE[f.multiplier - 1];
		const int bits = ilog(static_cast<uint32_t>(range - 1));
		y[0] = static_cast<int32_t>(br.read(bits));
		y[1] = static_cast<int32_t>(br.read(bits));
		uint32_t offset = 2;
		for (uint32_t p = 0; p < f.partitions; p++)
		{
			const uint32_t c = f.partitionClass[p];
			const uint32_t dims = f.classDimensions[c];
			const uint32_t cbits = f.classSubclasses[c];
			const uint32_t csub = (1u << cbits) - 1;
			uint32_t cval = 0;
			if (cbits)
			{
				const int v = decodeScalar(s.codebooks[f.classMasterbook[c]], br);
				if (v < 0) return false;
				cval = static_cast<uint32_t>(v);
			}
			for (uint32_t j = 0; j < dims; j++)
			{
				const int book = f.subclassBooks[c][cval & csub];
				cval >>= cbits;
				if (book >= 0)
				{
					const int v = decodeScalar(s.codebooks[book], br);
					if (v < 0) return false;
					y[offset++] = v;
				}
				else y[offset++] = 0;
			}
		}
		return !br.eop;
	}

	inline int renderPoint(int x0, int y0, int x1, int y1, int x)
	{
		const int dy = y1 - y0;
		const int adx = x1 - x0;
		const int ady = dy < 0 ? -dy : dy;
		const int off = ady * (x - x0) / adx;
		return dy < 0 ? y0 - off : y0 + off;
	}

	inline float floorValue(int y) { return floorTable[y < 0 ? 0 : (y > 255 ? 255 : y)]; }

	void renderLine(int x0, int y0, int x1, int y1, float* v, int n)
	{
		const int dy = y1 - y0;
		const int adx = x1 - x0;
		if (adx <= 0) return;
		int ady = dy < 0 ? -dy : dy;
		const int base = dy / adx;
		const int sy = dy < 0 ? base - 1 : base + 1;
		ady -= (base < 0 ? -base : base) * adx;
		int y = y0, err = 0;
		if (x0 < n) v[x0] *= floorValue(y);
		const int end = x1 < n ? x1 : n;
		for (int x = x0 + 1; x < end; x++)
		{
			err += ady;
			if (err >= adx) { err -= adx; y += sy; }
			else y += base;
			v[x] *= floorValue(y);
		}
	}

	// 床の曲線を作って v (n2 個。残りの値) に掛ける
	void applyFloor1(const Floor1& f, const int32_t* y, float* v, int n2)
	{
		const int range = FLOOR1_RANGE[f.multiplier - 1];
		int  finalY[65];
		bool step2[65];
		step2[0] = step2[1] = true;
		finalY[0] = y[0];
		finalY[1] = y[1];
		for (uint32_t i = 2; i < f.values; i++)
		{
			const int low = f.lowNeighbor[i], high = f.highNeighbor[i];
			const int predicted = renderPoint(f.x[low], finalY[low], f.x[high], finalY[high], f.x[i]);
			const int val = y[i];
			const int highroom = range - predicted;
			const int lowroom  = predicted;
			const int room = (highroom < lowroom ? highroom : lowroom) * 2;
			if (val != 0)
			{
				step2[low] = step2[high] = step2[i] = true;
				if (val >= room) finalY[i] = highroom > lowroom ? val - lowroom + predicted : predicted - val + highroom - 1;
				else finalY[i] = (val & 1) ? predicted - (val + 1) / 2 : predicted + val / 2;
			}
			else
			{
				step2[i] = false;
				finalY[i] = predicted;
			}
		}
		const int multiplier = static_cast<int>(f.multiplier);
		int lx = 0, ly = finalY[0] * multiplier;
		for (uint32_t k = 1; k < f.values; k++)
		{
			const int i = f.sorted[k];
			if (!step2[i]) continue;
			const int hy = finalY[i] * multiplier;
			const int hx = f.x[i];
			renderLine(lx, ly, hx, hy, v, n2);
			lx = hx;
			ly = hy;
		}
		if (lx < n2)
		{
			const float value = floorValue(ly);
			for (int x = lx; x < n2; x++) v[x] *= value;
		}
	}

	// ---------- 残り ----------
	bool readResidue(BitReader& br, Residue& r, const std::vector<Codebook>& books, std::string* error)
	{
		r.type = br.read(16);
		if (r.type > 2) { *error = "residue type"; return false; }
		r.begin = br.read(24);
		r.end   = br.read(24);
		r.partitionSize   = br.read(24) + 1;
		r.classifications = br.read(6) + 1;
		r.classbook       = br.read(8);
		if (r.classbook >= books.size() || books[r.classbook].dimensions == 0) { *error = "residue classbook"; return false; }
		uint32_t cascade[64]{};
		for (uint32_t c = 0; c < r.classifications; c++)
		{
			uint32_t high = 0;
			const uint32_t low = br.read(3);
			if (br.flag()) high = br.read(5);
			cascade[c] = high * 8 + low;
		}
		for (uint32_t c = 0; c < r.classifications; c++)
		{
			for (int k = 0; k < 8; k++)
			{
				r.books[c][k] = -1;
				if (!(cascade[c] & (1u << k))) continue;
				const uint32_t book = br.read(8);
				if (book >= books.size() || books[book].values.empty()) { *error = "residue book"; return false; }
				r.books[c][k] = static_cast<int16_t>(book);
			}
		}
		return !br.eop;
	}

	// 1 区画を足す (type 0 / 1 は channel の v、type 2 は全部のチャンネルを交互に並べた番号)
	bool decodePartition(const Setup& s, const Residue& r, const Codebook& book, BitReader& br, float* const* v,
		uint32_t channel, uint32_t channels, uint32_t offset, uint32_t n2)
	{
		const uint32_t dims = book.dimensions;
		const uint32_t size = r.partitionSize;
		if (r.type == 0)
		{
			const uint32_t step = size / dims;
			float* out = v[channel];
			for (uint32_t i = 0; i < step; i++)
			{
				const int entry = decodeScalar(book, br);
				if (entry < 0) return false;
				const float* values = &book.values[static_cast<size_t>(entry) * dims];
				for (uint32_t d = 0; d < dims; d++)
				{
					const uint32_t index = offset + i + d * step;
					if (index < n2) out[index] += values[d];
				}
			}
			return true;
		}
		if (r.type == 1)
		{
			float* out = v[channel];
			for (uint32_t i = 0; i < size;)
			{
				const int entry = decodeScalar(book, br);
				if (entry < 0) return false;
				const float* values = &book.values[static_cast<size_t>(entry) * dims];
				for (uint32_t d = 0; d < dims && i < size; d++, i++)
				{
					const uint32_t index = offset + i;
					if (index < n2) out[index] += values[d];
				}
			}
			return true;
		}
		// type 2 : 交互に並べた 1 本 (index / channels 番目のサンプルの、index % channels のチャンネル)
		const uint32_t total = n2 * channels;
		for (uint32_t i = 0; i < size;)
		{
			const int entry = decodeScalar(book, br);
			if (entry < 0) return false;
			const float* values = &book.values[static_cast<size_t>(entry) * dims];
			for (uint32_t d = 0; d < dims && i < size; d++, i++)
			{
				const uint32_t index = offset + i;
				if (index >= total) continue;
				if (channels == 2) v[index & 1][index >> 1] += values[d];
				else v[index % channels][index / channels] += values[d];
			}
		}
		(void)s;
		return true;
	}

	void decodeResidue(const Setup& s, const Residue& r, BitReader& br, float* const* v, const bool* doNotDecode,
		uint32_t channels, uint32_t n2, std::vector<uint8_t>& classifications)
	{
		uint32_t vectors = channels;
		uint32_t actual  = n2;
		if (r.type == 2)
		{
			bool any = false;
			for (uint32_t c = 0; c < channels; c++) if (!doNotDecode[c]) any = true;
			if (!any) return;
			vectors = 1;
			actual  = n2 * channels;
		}
		const uint32_t begin = (std::min)(r.begin, actual);
		const uint32_t end   = (std::min)(r.end, actual);
		if (end <= begin) return;
		const uint32_t partitionsToRead = (end - begin) / r.partitionSize;
		if (partitionsToRead == 0) return;
		const Codebook& classbook = s.codebooks[r.classbook];
		const uint32_t classwords = classbook.dimensions;
		const uint32_t stride = partitionsToRead + classwords;
		classifications.assign(static_cast<size_t>(vectors) * stride, 0);
		auto skip = [&](uint32_t j) { return r.type != 2 && doNotDecode[j]; };

		for (int pass = 0; pass < 8; pass++)
		{
			uint32_t partition = 0;
			while (partition < partitionsToRead)
			{
				if (pass == 0)
				{
					for (uint32_t j = 0; j < vectors; j++)
					{
						if (skip(j)) continue;
						int temp = decodeScalar(classbook, br);
						if (temp < 0) return;
						for (int i = static_cast<int>(classwords) - 1; i >= 0; i--)
						{
							classifications[static_cast<size_t>(j) * stride + partition + i] = static_cast<uint8_t>(temp % static_cast<int>(r.classifications));
							temp /= static_cast<int>(r.classifications);
						}
					}
				}
				for (uint32_t i = 0; i < classwords && partition < partitionsToRead; i++, partition++)
				{
					for (uint32_t j = 0; j < vectors; j++)
					{
						if (skip(j)) continue;
						const int vqClass = classifications[static_cast<size_t>(j) * stride + partition];
						const int book = r.books[vqClass][pass];
						if (book < 0) continue;
						const uint32_t offset = begin + partition * r.partitionSize;
						if (!decodePartition(s, r, s.codebooks[book], br, v, r.type == 2 ? 0 : j, channels, offset, n2)) return;
					}
				}
			}
		}
	}

	// ---------- 逆 MDCT ----------
	void buildMdct(Mdct& t, uint32_t n)
	{
		t.n = n;
		const uint32_t M = n / 2, Q = n / 4;
		t.preCos.resize(Q); t.preSin.resize(Q); t.postCos.resize(Q); t.postSin.resize(Q);
		for (uint32_t k = 0; k < Q; k++)
		{
			const double a = -PI * k / M;
			t.preCos[k] = static_cast<float>(std::cos(a));
			t.preSin[k] = static_cast<float>(std::sin(a));
			const double b = -PI * (4.0 * k + 1.0) / (4.0 * M);
			t.postCos[k] = static_cast<float>(std::cos(b));
			t.postSin[k] = static_cast<float>(std::sin(b));
		}
		t.fftCos.resize(Q / 2); t.fftSin.resize(Q / 2);
		for (uint32_t j = 0; j < Q / 2; j++)
		{
			const double a = -2.0 * PI * j / Q;
			t.fftCos[j] = static_cast<float>(std::cos(a));
			t.fftSin[j] = static_cast<float>(std::sin(a));
		}
		t.bitReverse.resize(Q);
		const int bits = ilog(Q) - 1;
		for (uint32_t i = 0; i < Q; i++) t.bitReverse[i] = static_cast<uint16_t>(reverseBits(i, bits));
	}

	void fft(const Mdct& t, float* re, float* im, uint32_t Q)
	{
		for (uint32_t i = 0; i < Q; i++)
		{
			const uint32_t j = t.bitReverse[i];
			if (j > i) { std::swap(re[i], re[j]); std::swap(im[i], im[j]); }
		}
		for (uint32_t size = 2; size <= Q; size <<= 1)
		{
			const uint32_t half = size / 2;
			const uint32_t step = Q / size;
			for (uint32_t start = 0; start < Q; start += size)
			{
				for (uint32_t k = 0; k < half; k++)
				{
					const float wr = t.fftCos[k * step], wi = t.fftSin[k * step];
					const uint32_t a = start + k, b = a + half;
					const float tr = re[b] * wr - im[b] * wi;
					const float ti = re[b] * wi + im[b] * wr;
					re[b] = re[a] - tr; im[b] = im[a] - ti;
					re[a] += tr;        im[a] += ti;
				}
			}
		}
	}

	// y[n] = Σ_k X[k] cos(2π/N (n + 1/2 + N/4)(k + 1/2))  (N = t.n、X は N/2 個、y は N 個。仕様と同じく係数は掛けない)
	//   N/2 点の DCT-IV を N/4 点の複素 FFT で計算して (前後に回転を掛ける)、DCT-IV の対称性で N 個に広げる
	void imdct(const Mdct& t, const float* X, float* y, float* work)
	{
		const uint32_t n = t.n, M = n / 2, Q = n / 4;
		float* re = work;
		float* im = work + Q;
		float* u  = work + 2 * Q;
		for (uint32_t k = 0; k < Q; k++)
		{
			const float a = X[2 * k], b = X[M - 1 - 2 * k];
			re[k] = a * t.preCos[k] - b * t.preSin[k];
			im[k] = a * t.preSin[k] + b * t.preCos[k];
		}
		fft(t, re, im, Q);
		for (uint32_t k = 0; k < Q; k++)
		{
			const float cr = re[k] * t.postCos[k] - im[k] * t.postSin[k];
			const float ci = re[k] * t.postSin[k] + im[k] * t.postCos[k];
			u[2 * k] = cr;
			u[M - 1 - 2 * k] = -ci;
		}
		const uint32_t h = M / 2;
		for (uint32_t i = 0; i < h; i++)          y[i] = u[i + h];
		for (uint32_t i = h; i < 3 * h; i++)      y[i] = -u[3 * h - 1 - i];
		for (uint32_t i = 3 * h; i < 2 * M; i++)  y[i] = -u[i - 3 * h];
	}
}

namespace Audio
{
	namespace Vorbis
	{
		// ==========================================================================
		// PacketReader
		// ==========================================================================

		bool PacketReader::Load(uint32_t page)
		{
			if (!_pages || page >= _pages->size()) return false;
			const Page& p = (*_pages)[page];
			_segmentCount = p.headerSize - 27;
			_data.resize(static_cast<size_t>(_segmentCount) + p.bodySize);
			if (!_source->Read(p.offset + 27, _data.data(), _data.size())) return false;
			_page = page;
			_loaded = true;
			return true;
		}

		bool PacketReader::Start(uint32_t page, uint32_t segment, bool skipContinued)
		{
			_ended = false;
			_packet.clear();
			_skip = skipContinued;
			if (!Load(page)) { _loaded = false; _ended = true; return false; }
			_segment = (std::min)(segment, _segmentCount);
			_bodyPos = _segmentCount;
			for (uint32_t i = 0; i < _segment; i++) _bodyPos += _data[i];
			return true;
		}

		bool PacketReader::Next()
		{
			constexpr size_t MAX_PACKET = 4 * 1024 * 1024;
			if (_ended) return false;
			_packet.clear();
			for (;;)
			{
				if (!_loaded)
				{
					if (!_pages || _page >= _pages->size() || !Load(_page)) { _ended = true; return false; }
					_segment = 0;
					_bodyPos = _segmentCount;
					// 続きのはずのパケットがあるのに、このページが続きでない (間のページが壊れていた) : 途中の物は捨てる
					if (!_packet.empty() && !((*_pages)[_page].flags & 1)) _packet.clear();
				}
				while (_segment < _segmentCount)
				{
					const uint32_t lacing = _data[_segment++];
					if (_bodyPos + lacing > _data.size()) { _ended = true; return false; }
					if (!_skip && _packet.size() + lacing <= MAX_PACKET)
						_packet.insert(_packet.end(), _data.begin() + _bodyPos, _data.begin() + _bodyPos + lacing);
					_bodyPos += lacing;
					if (lacing < 255)
					{
						_endPage = _page;
						if (_skip) { _skip = false; _packet.clear(); continue; }
						return true;
					}
				}
				_page++;
				_loaded = false;
			}
		}

		// ==========================================================================
		// Setup
		// ==========================================================================

		uint32_t Setup::PacketBlockSize(const uint8_t* packet, size_t size) const
		{
			if (size == 0 || (packet[0] & 1)) return 0;
			BitReader br(packet, size);
			br.read(1);
			const uint32_t mode = br.read(static_cast<int>(modeBits));
			if (br.eop || mode >= modes.size()) return 0;
			return blockSize[modes[mode].blockFlag];
		}

		uint64_t Setup::MemoryBytes() const
		{
			uint64_t bytes = sizeof(Setup) + pages.size() * sizeof(Page) + granulePages.size() * 4;
			for (const auto& c : codebooks)
				bytes += sizeof(Codebook) + c.lengths.size() + c.fastEntry.size() * 3 + c.longCodes.size() * sizeof(Codebook::LongCode) + c.values.size() * 4;
			bytes += floors.size() * sizeof(Floor1) + residues.size() * sizeof(Residue) + mappings.size() * sizeof(Mapping);
			for (int i = 0; i < 2; i++) bytes += (mdct[i].preCos.size() * 4 + mdct[i].fftCos.size() * 2) * 4 + slope[i].size() * 4;
			return bytes;
		}

		std::shared_ptr<Setup> Setup::Open(ByteSource& source, std::string* error)
		{
			std::string dummy;
			if (!error) error = &dummy;
			initCrc();
			initFloorTable();
			auto setup = std::make_shared<Setup>();
			Setup& s = *setup;

			// ---------- 1. ページを全部確かめる ----------
			const uint64_t size = source.Size();
			uint64_t offset = 0;
			bool haveSerial = false;
			uint32_t serial = 0;
			std::vector<uint8_t> buffer;
			while (offset + 27 <= size)
			{
				uint8_t header[27];
				if (!source.Read(offset, header, 27) || std::memcmp(header, "OggS", 4) != 0 || header[4] != 0) break;
				const uint32_t segments = header[26];
				buffer.resize(27 + segments);
				std::memcpy(buffer.data(), header, 27);
				if (!source.Read(offset + 27, buffer.data() + 27, segments)) break;
				uint32_t body = 0;
				for (uint32_t i = 0; i < segments; i++) body += buffer[27 + i];
				const uint64_t pageSize = 27ull + segments + body;
				if (offset + pageSize > size) break;   // 途中で切れたページ
				buffer.resize(static_cast<size_t>(pageSize));
				if (!source.Read(offset + 27 + segments, buffer.data() + 27 + segments, body)) break;
				const uint32_t storedCrc = readU32(buffer.data() + 22);
				std::memset(buffer.data() + 22, 0, 4);
				if (oggCrc(buffer.data(), buffer.size(), 0) != storedCrc) break;   // 壊れたページ : ここまで
				const uint32_t pageSerial = readU32(header + 14);
				if (!haveSerial) { serial = pageSerial; haveSerial = true; }
				if (pageSerial == serial)
				{
					Page page;
					page.offset     = offset;
					page.granule    = readI64(header + 6);
					page.headerSize = 27 + segments;
					page.bodySize   = body;
					page.flags      = header[5];
					s.pages.push_back(page);
					if (page.flags & 4) break;   // 最後のページ (後ろに連結された 2 本目は読まない)
				}
				offset += pageSize;
			}
			if (s.pages.empty()) { *error = "not an Ogg file (or the first page is broken)"; return nullptr; }

			// ---------- 2. ヘッダー ----------
			PacketReader reader;
			reader.Reset(&s.pages, &source);
			if (!reader.Start(0, 0, false)) { *error = "cannot read the first page"; return nullptr; }
			// 識別
			if (!reader.Next()) { *error = "no identification header"; return nullptr; }
			{
				const auto& p = reader.Packet();
				if (p.size() < 30 || p[0] != 1 || std::memcmp(p.data() + 1, "vorbis", 6) != 0) { *error = "not a Vorbis stream"; return nullptr; }
				if (readU32(p.data() + 7) != 0) { *error = "unsupported Vorbis version"; return nullptr; }
				s.channels   = p[11];
				s.sampleRate = readU32(p.data() + 12);
				s.blockSize[0] = 1u << (p[28] & 0x0F);
				s.blockSize[1] = 1u << (p[28] >> 4);
				if (s.channels == 0 || s.sampleRate == 0 || s.blockSize[0] < 64 || s.blockSize[1] > 8192 || s.blockSize[0] > s.blockSize[1] || !(p[29] & 1))
				{
					*error = "invalid identification header";
					return nullptr;
				}
			}
			// コメント (ループ点だけ使う)
			if (!reader.Next()) { *error = "no comment header"; return nullptr; }
			{
				const auto& p = reader.Packet();
				if (p.size() < 7 || p[0] != 3 || std::memcmp(p.data() + 1, "vorbis", 6) != 0) { *error = "invalid comment header"; return nullptr; }
				size_t pos = 7;
				auto readString = [&](std::string& out) -> bool
				{
					if (pos + 4 > p.size()) return false;
					const uint32_t length = readU32(p.data() + pos);
					pos += 4;
					if (length > p.size() - pos) return false;
					out.assign(reinterpret_cast<const char*>(p.data() + pos), length);
					pos += length;
					return true;
				};
				if (readString(s.vendor) && pos + 4 <= p.size())
				{
					const uint32_t count = readU32(p.data() + pos);
					pos += 4;
					uint64_t loopLength = 0, loopEnd = 0;
					bool haveStart = false;
					for (uint32_t i = 0; i < count; i++)
					{
						std::string comment;
						if (!readString(comment)) break;
						const size_t eq = comment.find('=');
						if (eq == std::string::npos) continue;
						std::string key = comment.substr(0, eq);
						for (auto& ch : key) ch = static_cast<char>(toupper(static_cast<unsigned char>(ch)));
						const uint64_t value = std::strtoull(comment.c_str() + eq + 1, nullptr, 10);
						if (key == "LOOPSTART") { s.loopStart = value; haveStart = true; }
						else if (key == "LOOPLENGTH") loopLength = value;
						else if (key == "LOOPEND") loopEnd = value;
					}
					if (haveStart || loopLength || loopEnd)
					{
						if (loopLength) s.loopEnd = s.loopStart + loopLength;
						else if (loopEnd) s.loopEnd = loopEnd;
					}
				}
			}
			// セットアップ
			if (!reader.Next()) { *error = "no setup header"; return nullptr; }
			{
				const auto& p = reader.Packet();
				if (p.size() < 7 || p[0] != 5 || std::memcmp(p.data() + 1, "vorbis", 6) != 0) { *error = "invalid setup header"; return nullptr; }
				BitReader br(p.data() + 7, p.size() - 7);
				const uint32_t bookCount = br.read(8) + 1;
				s.codebooks.resize(bookCount);
				for (auto& c : s.codebooks) if (!readCodebook(br, c, error)) return nullptr;
				const uint32_t timeCount = br.read(6) + 1;
				for (uint32_t i = 0; i < timeCount; i++) if (br.read(16) != 0) { *error = "time domain transform"; return nullptr; }
				const uint32_t floorCount = br.read(6) + 1;
				s.floors.resize(floorCount);
				for (auto& f : s.floors)
				{
					const uint32_t type = br.read(16);
					if (type == 0) { *error = "floor type 0 is not supported (very old encoder)"; return nullptr; }
					if (type != 1) { *error = "floor type"; return nullptr; }
					if (!readFloor1(br, f, bookCount, error)) return nullptr;
				}
				const uint32_t residueCount = br.read(6) + 1;
				s.residues.resize(residueCount);
				for (auto& r : s.residues) if (!readResidue(br, r, s.codebooks, error)) return nullptr;
				const uint32_t mappingCount = br.read(6) + 1;
				s.mappings.resize(mappingCount);
				const int channelBits = ilog(s.channels - 1);
				for (auto& m : s.mappings)
				{
					if (br.read(16) != 0) { *error = "mapping type"; return nullptr; }
					m.submaps = br.flag() ? br.read(4) + 1 : 1;
					if (br.flag())
					{
						m.couplingSteps = br.read(8) + 1;
						for (uint32_t i = 0; i < m.couplingSteps; i++)
						{
							m.magnitude[i] = static_cast<uint8_t>(br.read(channelBits));
							m.angle[i]     = static_cast<uint8_t>(br.read(channelBits));
							if (m.magnitude[i] == m.angle[i] || m.magnitude[i] >= s.channels || m.angle[i] >= s.channels) { *error = "channel coupling"; return nullptr; }
						}
					}
					if (br.read(2) != 0) { *error = "mapping reserved field"; return nullptr; }
					if (m.submaps > 1)
					{
						for (uint32_t c = 0; c < s.channels; c++)
						{
							m.mux[c] = static_cast<uint8_t>(br.read(4));
							if (m.mux[c] >= m.submaps) { *error = "mapping mux"; return nullptr; }
						}
					}
					for (uint32_t i = 0; i < m.submaps; i++)
					{
						br.read(8);
						m.submapFloor[i]   = static_cast<uint8_t>(br.read(8));
						m.submapResidue[i] = static_cast<uint8_t>(br.read(8));
						if (m.submapFloor[i] >= floorCount || m.submapResidue[i] >= residueCount) { *error = "mapping submap"; return nullptr; }
					}
				}
				const uint32_t modeCount = br.read(6) + 1;
				s.modes.resize(modeCount);
				for (auto& m : s.modes)
				{
					m.blockFlag = static_cast<uint8_t>(br.read(1));
					const uint32_t windowType = br.read(16);
					const uint32_t transformType = br.read(16);
					m.mapping = static_cast<uint8_t>(br.read(8));
					if (windowType != 0 || transformType != 0 || m.mapping >= mappingCount) { *error = "mode"; return nullptr; }
				}
				if (!br.flag() || br.eop) { *error = "setup header framing"; return nullptr; }
				s.modeBits = static_cast<uint32_t>(ilog(modeCount - 1));
			}
			// 音のパケットの始まり (仕様では次のページの頭。そうでない物も読めるように、読んだ所の続きにする)
			if (reader.SegmentsLeft()) { s.audioPage = reader.CurrentPage(); s.audioSegment = reader.Segment(); }
			else { s.audioPage = reader.CurrentPage() + 1; s.audioSegment = 0; }

			// ---------- 3. 窓 / MDCT ----------
			for (int b = 0; b < 2; b++)
			{
				buildMdct(s.mdct[b], s.blockSize[b]);
				const uint32_t length = s.blockSize[b] / 2;
				s.slope[b].resize(length);
				for (uint32_t i = 0; i < length; i++)
				{
					const double x = std::sin((i + 0.5) / length * PI / 2.0);
					s.slope[b][i] = static_cast<float>(std::sin(PI / 2.0 * x * x));
				}
			}

			// ---------- 4. 長さ (最後の granule) と、最初のページで捨てる分 ----------
			for (uint32_t i = s.audioPage; i < s.pages.size(); i++)
			{
				if (s.pages[i].granule >= 0) s.granulePages.push_back(i);
			}
			// granule が戻る (壊れた) ページは使わない
			{
				std::vector<uint32_t> ordered;
				int64_t last = -1;
				for (uint32_t i : s.granulePages) if (s.pages[i].granule >= last) { ordered.push_back(i); last = s.pages[i].granule; }
				s.granulePages.swap(ordered);
			}
			if (s.granulePages.empty()) { *error = "no audio pages"; return nullptr; }
			s.totalFrames = static_cast<uint64_t>(s.pages[s.granulePages.back()].granule);
			{
				const uint32_t firstGranulePage = s.granulePages.front();
				if (reader.Start(s.audioPage, s.audioSegment, false))
				{
					uint64_t produced = 0;
					uint32_t previous = 0;
					while (reader.Next())
					{
						const auto& p = reader.Packet();
						const uint32_t block = s.PacketBlockSize(p.data(), p.size());
						if (block)
						{
							if (previous) produced += previous / 4 + block / 4;
							previous = block;
						}
						if (reader.PacketEndPage() >= firstGranulePage) break;
					}
					const Page& first = s.pages[firstGranulePage];
					if (!(first.flags & 4) && static_cast<uint64_t>(first.granule) < produced) s.startTrim = produced - static_cast<uint64_t>(first.granule);
				}
			}
			if (s.totalFrames == 0) { *error = "no samples"; return nullptr; }
			if (s.loopEnd > s.totalFrames) s.loopEnd = s.totalFrames;
			if (s.loopStart >= s.loopEnd) s.loopStart = s.loopEnd = 0;
			return setup;
		}

		// ==========================================================================
		// Decoder
		// ==========================================================================

		Decoder::Decoder(std::shared_ptr<const Setup> setup, ByteSource* source) : _setup(std::move(setup)), _source(source)
		{
			const Setup& s = *_setup;
			const uint32_t n1 = s.blockSize[1];
			_previous.assign(s.channels, std::vector<float>(n1 / 2, 0.0f));
			_current.assign(s.channels, std::vector<float>(n1, 0.0f));
			_residue.assign(s.channels, std::vector<float>(n1 / 2, 0.0f));
			_out.assign(s.channels, std::vector<float>(n1 / 2, 0.0f));
			_work.assign(n1 / 4 * 2 + n1 / 2, 0.0f);
			_floorY.assign(static_cast<size_t>(s.channels) * 65, 0);
			_reader.Reset(&s.pages, _source);
			startAtBeginning(0);
		}

		bool Decoder::startAtBeginning(uint64_t target)
		{
			const Setup& s = *_setup;
			_havePrevious = false;
			_outCount = _outPos = 0;
			_ended = false;
			_center = -static_cast<int64_t>(s.startTrim);
			_discardUntil = static_cast<int64_t>(target);
			_position = static_cast<int64_t>(target);
			if (!_reader.Start(s.audioPage, s.audioSegment, false)) { _ended = true; return false; }
			return true;
		}

		// page から読み直す。最初の完全なパケット f の中心の位置 = page の granule - (f の後ろ〜page で終わる最後のパケットの出す数の和)
		bool Decoder::startAtPage(uint32_t page, uint64_t target)
		{
			const Setup& s = *_setup;
			if (!_reader.Load(page)) return false;
			const Page& p = s.pages[page];
			std::vector<uint32_t> blocks;
			{
				const uint8_t* lacing = _reader.Lacing();
				const uint8_t* body   = _reader.Body();
				const uint32_t segments = _reader.SegmentCount();
				bool continued = (p.flags & 1) != 0;
				uint32_t start = 0, length = 0;
				for (uint32_t i = 0; i < segments; i++)
				{
					length += lacing[i];
					if (lacing[i] < 255)
					{
						if (!continued)
						{
							const uint32_t block = s.PacketBlockSize(body + start, length);
							if (block) blocks.push_back(block);
						}
						continued = false;
						start += length;
						length = 0;
					}
				}
			}
			if (blocks.empty()) return false;
			int64_t center = p.granule;
			for (size_t j = blocks.size() - 1; j > 0; j--) center -= blocks[j - 1] / 4 + blocks[j] / 4;
			_havePrevious = false;
			_outCount = _outPos = 0;
			_ended = false;
			_center = center;
			_discardUntil = static_cast<int64_t>(target);
			_position = static_cast<int64_t>(target);
			return _reader.Start(page, 0, (p.flags & 1) != 0);
		}

		bool Decoder::Seek(uint64_t frame)
		{
			const Setup& s = *_setup;
			if (frame >= s.totalFrames)
			{
				_ended = true;
				_outCount = _outPos = 0;
				_position = static_cast<int64_t>(s.totalFrames);
				return true;
			}
			// granule <= frame の一番後ろのページ (二分探索)。そこに完全なパケットが無ければ 1 つ前へ
			const auto& gp = s.granulePages;
			size_t lo = 0, hi = gp.size();
			while (lo < hi)
			{
				const size_t mid = (lo + hi) / 2;
				if (static_cast<uint64_t>(s.pages[gp[mid]].granule) <= frame) lo = mid + 1;
				else hi = mid;
			}
			for (size_t i = lo; i > 0; i--)
			{
				if (startAtPage(gp[i - 1], frame)) return true;
			}
			return startAtBeginning(frame);
		}

		uint32_t Decoder::Read(float* interleaved, uint32_t maxFrames)
		{
			const uint32_t channels = _setup->channels;
			uint32_t written = 0;
			while (written < maxFrames)
			{
				if (_outPos >= _outCount)
				{
					if (!fillOutput()) break;
					continue;
				}
				const uint32_t n = (std::min)(maxFrames - written, _outCount - _outPos);
				for (uint32_t c = 0; c < channels; c++)
				{
					const float* src = _out[c].data() + _outPos;
					float* dst = interleaved + static_cast<size_t>(written) * channels + c;
					for (uint32_t i = 0; i < n; i++) dst[static_cast<size_t>(i) * channels] = src[i];
				}
				written += n;
				_outPos += n;
				_position += n;
			}
			return written;
		}

		uint32_t Decoder::ReadI16(int16_t* interleaved, uint32_t maxFrames)
		{
			const uint32_t channels = _setup->channels;
			constexpr uint32_t CHUNK = 1024;
			_convert.resize(static_cast<size_t>(CHUNK) * channels);
			uint32_t written = 0;
			while (written < maxFrames)
			{
				const uint32_t got = Read(_convert.data(), (std::min)(CHUNK, maxFrames - written));
				if (got == 0) break;
				int16_t* out = interleaved + static_cast<size_t>(written) * channels;
				for (size_t i = 0, count = static_cast<size_t>(got) * channels; i < count; i++)
				{
					int v = static_cast<int>(std::floor(_convert[i] * 32768.0f + 0.5f));
					out[i] = static_cast<int16_t>(v > 32767 ? 32767 : (v < -32768 ? -32768 : v));
				}
				written += got;
			}
			return written;
		}

		bool Decoder::fillOutput()
		{
			// 壊れたパケットが続いても止まるように、1 回に調べるパケットの数を限る
			for (int guard = 0; guard < 4096; guard++)
			{
				if (_ended || _failed) return false;
				if (!_reader.Next()) { _ended = true; return false; }
				decodePacket();
				if (_outPos < _outCount) return true;
			}
			return false;
		}

		bool Decoder::decodePacket()
		{
			const Setup& s = *_setup;
			const auto& packet = _reader.Packet();
			if (packet.empty()) return false;
			BitReader br(packet.data(), packet.size());
			if (br.read(1) != 0) return false;   // 音のパケットでない
			const uint32_t modeNumber = br.read(static_cast<int>(s.modeBits));
			if (br.eop || modeNumber >= s.modes.size()) return false;
			const Mode& mode = s.modes[modeNumber];
			const uint32_t flag = mode.blockFlag;
			const uint32_t n = s.blockSize[flag];
			const uint32_t n2 = n / 2;
			bool previousLong = flag != 0, nextLong = flag != 0;
			if (flag)
			{
				previousLong = br.flag();
				nextLong     = br.flag();
			}
			if (br.eop) return false;
			const Mapping& mapping = s.mappings[mode.mapping];
			const uint32_t channels = s.channels;

			// 1. 床
			bool floorUnused[256];
			bool doNotDecode[256];
			for (uint32_t c = 0; c < channels; c++)
			{
				const Floor1& floor = s.floors[mapping.submapFloor[mapping.mux[c]]];
				floorUnused[c] = !decodeFloor1(s, floor, br, &_floorY[static_cast<size_t>(c) * 65]);
				doNotDecode[c] = floorUnused[c];
			}
			// 2. 結合している片方が使われていれば両方の残りを読む
			for (uint32_t i = 0; i < mapping.couplingSteps; i++)
			{
				if (!doNotDecode[mapping.magnitude[i]] || !doNotDecode[mapping.angle[i]])
					doNotDecode[mapping.magnitude[i]] = doNotDecode[mapping.angle[i]] = false;
			}
			// 3. 残り (サブマップごと)
			for (uint32_t c = 0; c < channels; c++) std::fill(_residue[c].begin(), _residue[c].begin() + n2, 0.0f);
			float* vectors[256];
			bool   skip[256];
			for (uint32_t submap = 0; submap < mapping.submaps; submap++)
			{
				uint32_t count = 0;
				for (uint32_t c = 0; c < channels; c++)
				{
					if (mapping.mux[c] != submap) continue;
					vectors[count] = _residue[c].data();
					skip[count] = doNotDecode[c];
					count++;
				}
				if (count) decodeResidue(s, s.residues[mapping.submapResidue[submap]], br, vectors, skip, count, n2, _classifications);
			}
			// 4. 結合を戻す (後ろの段から)
			for (int i = static_cast<int>(mapping.couplingSteps) - 1; i >= 0; i--)
			{
				float* magnitude = _residue[mapping.magnitude[i]].data();
				float* angle     = _residue[mapping.angle[i]].data();
				for (uint32_t j = 0; j < n2; j++)
				{
					const float m = magnitude[j], a = angle[j];
					if (m > 0.0f)
					{
						if (a > 0.0f) { angle[j] = m - a; }
						else          { angle[j] = m; magnitude[j] = m + a; }
					}
					else
					{
						if (a > 0.0f) { angle[j] = m + a; }
						else          { angle[j] = m; magnitude[j] = m - a; }
					}
				}
			}
			// 5. 床を掛けて逆 MDCT、6. 窓
			const uint32_t n0 = s.blockSize[0];
			uint32_t leftN, rightN, leftStart, rightStart;
			if (flag)
			{
				leftN  = previousLong ? n / 2 : n0 / 2;
				rightN = nextLong ? n / 2 : n0 / 2;
				leftStart  = n / 4 - leftN / 2;
				rightStart = 3 * n / 4 - rightN / 2;
			}
			else
			{
				leftN = rightN = n / 2;
				leftStart  = 0;
				rightStart = n / 2;
			}
			const float* leftSlope  = s.slope[leftN == s.blockSize[1] / 2 ? 1 : 0].data();
			const float* rightSlope = s.slope[rightN == s.blockSize[1] / 2 ? 1 : 0].data();
			for (uint32_t c = 0; c < channels; c++)
			{
				float* y = _current[c].data();
				if (floorUnused[c])
				{
					std::fill(y, y + n, 0.0f);
					continue;
				}
				const Floor1& floor = s.floors[mapping.submapFloor[mapping.mux[c]]];
				applyFloor1(floor, &_floorY[static_cast<size_t>(c) * 65], _residue[c].data(), static_cast<int>(n2));
				imdct(s.mdct[flag], _residue[c].data(), y, _work.data());
				std::fill(y, y + leftStart, 0.0f);
				for (uint32_t i = 0; i < leftN; i++) y[leftStart + i] *= leftSlope[i];
				for (uint32_t i = 0; i < rightN; i++) y[rightStart + i] *= rightSlope[rightN - 1 - i];
				std::fill(y + rightStart + rightN, y + n, 0.0f);
			}

			// 7. 前のブロックと重ねて、前の中心から今の中心までを出す
			if (!_havePrevious)
			{
				for (uint32_t c = 0; c < channels; c++) std::copy(_current[c].begin() + n2, _current[c].begin() + n, _previous[c].begin());
				_previousSize = n;
				_havePrevious = true;
				_outCount = _outPos = 0;
				return true;
			}
			const uint32_t pn = _previousSize;
			const uint32_t count = pn / 4 + n / 4;
			const int32_t currentStart = static_cast<int32_t>(pn / 4) - static_cast<int32_t>(n / 4);   // 前の中心から見た今のブロックの頭
			for (uint32_t c = 0; c < channels; c++)
			{
				float* out = _out[c].data();
				const float* prev = _previous[c].data();
				const float* cur  = _current[c].data();
				for (uint32_t t = 0; t < count; t++)
				{
					float v = t < pn / 2 ? prev[t] : 0.0f;
					const int32_t index = static_cast<int32_t>(t) - currentStart;
					if (index >= 0 && index < static_cast<int32_t>(n)) v += cur[index];
					out[t] = v;
				}
				std::copy(_current[c].begin() + n2, _current[c].begin() + n, _previous[c].begin());
			}
			_previousSize = n;

			const int64_t start = _center;
			_center += count;
			const int64_t total = static_cast<int64_t>(s.totalFrames);
			const int64_t from = (std::max)(start, _discardUntil);
			const int64_t to   = (std::min)(start + static_cast<int64_t>(count), total);
			if (start >= total) _ended = true;
			if (to <= from)
			{
				_outCount = _outPos = 0;
				return true;
			}
			_outPos   = static_cast<uint32_t>(from - start);
			_outCount = static_cast<uint32_t>(to - start);
			_position = from;
			return true;
		}
	}
}
// ==============================
// end of file
// ==============================
