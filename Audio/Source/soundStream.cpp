// ==================================================
// file : soundStream.cpp
// name : Keigo Onari
// data : 2026/12/02
// ver  : v1.00 (v4.3 SD3)
//
// 音のファイルの読み込み (読み方 3 つ) と、ストリームのスレッド
//   Decompress : WAV の PCM はそのまま (data チャンクだけを読む。以前はファイル全体)、ADPCM / OGG は PCM16 に解凍してメモリに持つ
//   Compressed : ADPCM / xWMA は圧縮のまま (XAudio2 が鳴らしながら解凍)、OGG はファイル全体をメモリに持ち、鳴らしながら自前で解凍 (ストリームと同じ仕組み)
//   Stream     : ファイルを開いたまま少しずつ読む (ボイスごとに開く)。xWMA は Compressed にする (パケットの区切りで切るのが難しいため)
//   ストリーム : 250 ms のバッファ 3 つ。1 つ目は鳴らし始めに入れ、残りはストリームのスレッドが入れる (OnBufferEnd で起こす / 20 ms ごとにも見る)
//                ループ点 (smpl / OGG の LOOPSTART など) で戻る時は、同じバッファの中でつなぐ (切れ目が無い)
// ==================================================
#include "soundStream.h"
#include "wavSoundLoader.h"
#include "msAdpcm.h"
#include "oggVorbis.h"
#include "../../Core/Source/Log/logger.h"

#include <mmreg.h>
#include <algorithm>
#include <cmath>
#include <cstring>

namespace
{
	using namespace Audio;
	using Library::Sound::Loader::LoadType;
	using Library::Sound::Loader::LOAD_AUTO;
	using Library::Sound::Loader::LOAD_DECOMPRESS;
	using Library::Sound::Loader::LOAD_COMPRESSED;
	using Library::Sound::Loader::LOAD_STREAM;

	constexpr double AUTO_STREAM_SECONDS = 10.0;   // Auto : これより長いと Stream
	constexpr uint64_t MAX_MEMORY_PCM = 0x7FFFFFFFull;

	// Vorbis のチャンネルの並び → WAV (WAVEFORMATEXTENSIBLE の既定の並び)。3〜8 チャンネル
	//   Vorbis : 3 = L C R / 5 = FL C FR RL RR / 6 = + LFE / 7 = FL C FR SL SR RC LFE / 8 = FL C FR SL SR RL RR LFE
	const uint8_t* vorbisToWav(uint32_t channels, DWORD* mask)
	{
		static const uint8_t order3[] = { 0, 2, 1 };
		static const uint8_t order4[] = { 0, 1, 2, 3 };
		static const uint8_t order5[] = { 0, 2, 1, 3, 4 };
		static const uint8_t order6[] = { 0, 2, 1, 5, 3, 4 };
		static const uint8_t order7[] = { 0, 2, 1, 6, 5, 3, 4 };
		static const uint8_t order8[] = { 0, 2, 1, 7, 5, 6, 3, 4 };
		switch (channels)
		{
		case 3: *mask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_FRONT_CENTER; return order3;
		case 4: *mask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT; return order4;
		case 5: *mask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_FRONT_CENTER | SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT; return order5;
		case 6: *mask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_FRONT_CENTER | SPEAKER_LOW_FREQUENCY | SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT; return order6;
		case 7: *mask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_FRONT_CENTER | SPEAKER_LOW_FREQUENCY | SPEAKER_BACK_CENTER | SPEAKER_SIDE_LEFT | SPEAKER_SIDE_RIGHT; return order7;
		case 8: *mask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT | SPEAKER_FRONT_CENTER | SPEAKER_LOW_FREQUENCY | SPEAKER_BACK_LEFT | SPEAKER_BACK_RIGHT | SPEAKER_SIDE_LEFT | SPEAKER_SIDE_RIGHT; return order8;
		default: *mask = 0; return nullptr;
		}
	}

	// 16bit PCM の形 (3 チャンネル以上は WAVEFORMATEXTENSIBLE でスピーカーの並びを付ける)
	std::vector<uint8_t> pcm16Format(uint32_t channels, uint32_t sampleRate)
	{
		DWORD mask = 0;
		const bool extensible = channels > 2 && vorbisToWav(channels, &mask) != nullptr;
		std::vector<uint8_t> bytes(extensible ? sizeof(WAVEFORMATEXTENSIBLE) : sizeof(WAVEFORMATEX), 0);
		auto* f = reinterpret_cast<WAVEFORMATEX*>(bytes.data());
		f->wFormatTag      = extensible ? WAVE_FORMAT_EXTENSIBLE : WAVE_FORMAT_PCM;
		f->nChannels       = static_cast<WORD>(channels);
		f->nSamplesPerSec  = sampleRate;
		f->wBitsPerSample  = 16;
		f->nBlockAlign     = static_cast<WORD>(channels * 2);
		f->nAvgBytesPerSec = sampleRate * f->nBlockAlign;
		if (extensible)
		{
			auto* e = reinterpret_cast<WAVEFORMATEXTENSIBLE*>(bytes.data());
			f->cbSize = sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX);
			e->Samples.wValidBitsPerSample = 16;
			e->dwChannelMask = mask;
			// KSDATAFORMAT_SUBTYPE_PCM {00000001-0000-0010-8000-00AA00389B71} (ksmedia.h の GUID の定義を使わずに書く)
			e->SubFormat = GUID{ 0x00000001, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 } };
		}
		return bytes;
	}

	// ---------- WAV (PCM / float / ADPCM) を読む物 ----------
	class BlockReader final : public SoundReader
	{
	public:
		BlockReader(std::unique_ptr<ByteSource> owned, ByteSource* source, const SoundData& sound)
			: _owned(std::move(owned)), _source(source), _dataOffset(sound.dataOffset), _playFrames(sound.playFrames),
			  _blockAlign(sound.blockAlign), _blockFrames(sound.blockFrames), _channels(sound.channels), _codec(sound.playCodec)
		{
			const auto* f = reinterpret_cast<const WAVEFORMATEX*>(sound.format.data());
			_bits = f->wBitsPerSample;
		}

		uint64_t Seek(uint64_t frame) override
		{
			if (frame > _playFrames) frame = _playFrames;
			_position = frame / _blockFrames * _blockFrames;
			_skip = static_cast<uint32_t>(frame - _position);   // float で読む時は端数も合わせる
			return _position;
		}

		uint32_t ReadPlay(uint8_t* out, uint32_t maxFrames, uint32_t* outBytes) override
		{
			*outBytes = 0;
			_skip = 0;
			uint64_t frames = (std::min<uint64_t>)(maxFrames, _playFrames - _position);
			frames = frames / _blockFrames * _blockFrames;
			if (frames == 0) return 0;
			const uint64_t bytes = frames / _blockFrames * _blockAlign;
			if (!_source->Read(_dataOffset + _position / _blockFrames * _blockAlign, out, static_cast<size_t>(bytes))) return 0;
			_position += frames;
			*outBytes = static_cast<uint32_t>(bytes);
			return static_cast<uint32_t>(frames);
		}

		uint32_t ReadFloat(float* out, uint32_t maxFrames) override
		{
			uint32_t written = 0;
			if (_codec == Codec::Adpcm)
			{
				_block.resize(_blockAlign);
				_decoded.resize(static_cast<size_t>(_blockFrames) * _channels);
				while (written < maxFrames && _position < _playFrames)
				{
					if (!_source->Read(_dataOffset + _position / _blockFrames * _blockAlign, _block.data(), _blockAlign)) break;
					if (!MsAdpcm::DecodeBlock(_block.data(), _blockAlign, _channels, _blockFrames, _decoded.data()))
						std::fill(_decoded.begin(), _decoded.end(), static_cast<int16_t>(0));
					const uint32_t available = _blockFrames - _skip;
					const uint32_t n = (std::min)(available, maxFrames - written);
					for (uint32_t i = 0; i < n * _channels; i++) out[static_cast<size_t>(written) * _channels + i] = _decoded[static_cast<size_t>(_skip) * _channels + i] / 32768.0f;
					written += n;
					if (_skip + n >= _blockFrames) { _position += _blockFrames; _skip = 0; }
					else _skip += n;
				}
				return written;
			}
			// PCM / float : 4096 フレームずつ
			const uint32_t bytesPerSample = _bits / 8;
			while (written < maxFrames)
			{
				const uint64_t frame = _position + _skip;
				if (frame >= _playFrames) break;
				const uint32_t n = static_cast<uint32_t>((std::min<uint64_t>)((std::min)(4096u, maxFrames - written), _playFrames - frame));
				_block.resize(static_cast<size_t>(n) * _blockAlign);
				if (!_source->Read(_dataOffset + frame * _blockAlign, _block.data(), _block.size())) break;
				for (uint32_t i = 0; i < n; i++)
				{
					const uint8_t* p = _block.data() + static_cast<size_t>(i) * _blockAlign;
					for (uint32_t c = 0; c < _channels; c++, p += bytesPerSample)
					{
						float v = 0.0f;
						if (_codec == Codec::Float) std::memcpy(&v, p, 4);
						else if (bytesPerSample == 1) v = (static_cast<int>(*p) - 128) / 128.0f;
						else if (bytesPerSample == 2) { int16_t s; std::memcpy(&s, p, 2); v = s / 32768.0f; }
						else if (bytesPerSample == 3) { const int32_t s = static_cast<int32_t>((static_cast<uint32_t>(p[0]) << 8) | (static_cast<uint32_t>(p[1]) << 16) | (static_cast<uint32_t>(p[2]) << 24)) >> 8; v = s / 8388608.0f; }
						else if (bytesPerSample == 4) { int32_t s; std::memcpy(&s, p, 4); v = static_cast<float>(s / 2147483648.0); }
						out[static_cast<size_t>(written + i) * _channels + c] = v;
					}
				}
				written += n;
				_skip += n;
				if (_blockFrames == 1) { _position += _skip; _skip = 0; }
			}
			return written;
		}

	private:
		std::unique_ptr<ByteSource> _owned;
		ByteSource* _source;
		uint64_t _dataOffset, _playFrames;
		uint32_t _blockAlign, _blockFrames, _channels, _bits = 16;
		Codec    _codec;
		uint64_t _position = 0;
		uint32_t _skip = 0;
		std::vector<uint8_t> _block;
		std::vector<int16_t> _decoded;
	};

	// ---------- OGG Vorbis を読む物 (鳴らす形は PCM16。3 チャンネル以上は WAV の並びに直す) ----------
	class VorbisReader final : public SoundReader
	{
	public:
		VorbisReader(std::unique_ptr<ByteSource> source, std::shared_ptr<const Vorbis::Setup> setup)
			: _source(std::move(source)), _decoder(setup, _source.get()), _channels(setup->channels), _total(setup->totalFrames)
		{
			DWORD mask = 0;
			_order = vorbisToWav(_channels, &mask);
		}

		uint64_t Seek(uint64_t frame) override
		{
			if (frame > _total) frame = _total;
			_decoder.Seek(frame);
			return frame;
		}

		uint32_t ReadPlay(uint8_t* out, uint32_t maxFrames, uint32_t* outBytes) override
		{
			auto* samples = reinterpret_cast<int16_t*>(out);
			const uint32_t n = _decoder.ReadI16(samples, maxFrames);
			reorder(samples, n);
			*outBytes = n * _channels * 2;
			return n;
		}

		uint32_t ReadFloat(float* out, uint32_t maxFrames) override
		{
			const uint32_t n = _decoder.Read(out, maxFrames);
			reorder(out, n);
			return n;
		}

	private:
		template <typename T>
		void reorder(T* samples, uint32_t frames)
		{
			if (!_order) return;
			T temp[8];
			for (uint32_t i = 0; i < frames; i++)
			{
				T* frame = samples + static_cast<size_t>(i) * _channels;
				for (uint32_t c = 0; c < _channels; c++) temp[c] = frame[_order[c]];
				std::memcpy(frame, temp, sizeof(T) * _channels);
			}
		}

		std::unique_ptr<ByteSource> _source;
		Vorbis::Decoder _decoder;
		uint32_t _channels;
		uint64_t _total;
		const uint8_t* _order = nullptr;
	};

	std::unique_ptr<ByteSource> openSource(const SoundData& sound)
	{
		if (sound.stream)
		{
			if (sound.compressed) return std::make_unique<MemorySource>(sound.compressed);
			auto file = std::make_unique<FileSource>();
			if (!file->Open(sound.path)) return nullptr;
			return file;
		}
		if (sound.vorbis && sound.compressed) return std::make_unique<MemorySource>(sound.compressed);
		return std::make_unique<MemorySource>(sound.bytes);
	}
}

namespace Library { namespace Sound { namespace Loader {
	uint64_t SoundData::MemoryBytes() const
	{
		uint64_t total = format.size() + dpds.size() * 4;
		if (bytes) total += bytes->size();
		if (compressed) total += compressed->size();
		if (vorbis) total += vorbis->MemoryBytes();
		return total;
	}
} } }

namespace Audio
{
	// ==========================================================================
	// 読み込み
	// ==========================================================================

	bool LoadSoundFile(const std::wstring& path, uint32_t loadType, double loopStartSeconds, double loopEndSeconds,
		std::shared_ptr<SoundData>* out, std::string* error)
	{
		std::string dummy;
		if (!error) error = &dummy;
		FileSource file;
		if (!file.Open(path)) { *error = "cannot open the file"; return false; }
		uint8_t magic[4];
		if (file.Size() < 12 || !file.Read(0, magic, 4)) { *error = "the file is too small"; return false; }
		if (loadType > LOAD_STREAM) loadType = LOAD_AUTO;

		auto data = std::make_shared<SoundData>();
		data->fileBytes = file.Size();
		uint32_t type = loadType;

		if (std::memcmp(magic, "RIFF", 4) == 0)
		{
			Library::Sound::Loader::WavInfo w;
			if (!Library::Sound::Loader::WavLoader::Parse(file, &w, error)) return false;
			const auto* f = reinterpret_cast<const WAVEFORMATEX*>(w.format.data());
			data->codec        = w.codec;
			data->channels     = w.channels;
			data->sampleRate   = w.sampleRate;
			data->bitsPerSample = f->wBitsPerSample;
			data->playFrames   = w.playFrames;
			data->lengthFrames = w.lengthFrames;
			data->loopStart    = w.loopStart;
			data->loopEnd      = w.loopEnd;
			const double seconds = static_cast<double>(w.lengthFrames) / w.sampleRate;
			if (type == LOAD_AUTO) type = seconds > AUTO_STREAM_SECONDS ? LOAD_STREAM : LOAD_DECOMPRESS;
			if (w.codec == Codec::Xwma) type = LOAD_COMPRESSED;   // xWMA は XAudio2 に任せる (メモリ)
			if (type == LOAD_COMPRESSED && (w.codec == Codec::Pcm || w.codec == Codec::Float)) type = LOAD_DECOMPRESS;   // PCM は同じ物

			if (type == LOAD_STREAM)
			{
				data->stream     = true;
				data->path       = path;
				data->format     = w.format;
				data->playCodec  = w.codec;
				data->blockAlign = w.blockAlign;
				data->blockFrames = w.blockFrames;
				data->dataOffset = w.dataOffset;
				data->dataSize   = w.dataSize;
			}
			else
			{
				auto bytes = std::make_shared<std::vector<uint8_t>>(static_cast<size_t>(w.dataSize));
				if (!file.Read(w.dataOffset, bytes->data(), bytes->size())) { *error = "cannot read the data chunk"; return false; }
				if (w.codec == Codec::Adpcm && type == LOAD_DECOMPRESS)
				{
					// ADPCM → PCM16 (本当の長さ (fact) で切る)
					const uint64_t frames = w.lengthFrames;
					if (frames * w.channels * 2 > MAX_MEMORY_PCM) { *error = "too long to decompress (use Stream)"; return false; }
					auto pcm = std::make_shared<std::vector<uint8_t>>(static_cast<size_t>(frames * w.channels * 2));
					std::vector<int16_t> block(static_cast<size_t>(w.blockFrames) * w.channels);
					auto* dst = reinterpret_cast<int16_t*>(pcm->data());
					for (uint64_t b = 0, frame = 0; frame < frames; b++)
					{
						if (!MsAdpcm::DecodeBlock(bytes->data() + b * w.blockAlign, w.blockAlign, w.channels, w.blockFrames, block.data()))
							std::fill(block.begin(), block.end(), static_cast<int16_t>(0));
						const uint64_t n = (std::min<uint64_t>)(w.blockFrames, frames - frame);
						std::memcpy(dst + frame * w.channels, block.data(), static_cast<size_t>(n * w.channels * 2));
						frame += n;
					}
					data->bytes      = pcm;
					data->format     = pcm16Format(w.channels, w.sampleRate);
					data->playCodec  = Codec::Pcm;
					data->blockAlign = w.channels * 2;
					data->blockFrames = 1;
					data->playFrames = frames;
					data->dataOffset = 0;
					data->dataSize   = pcm->size();
				}
				else
				{
					data->bytes      = bytes;
					data->format     = w.format;
					data->playCodec  = w.codec;
					data->blockAlign = w.blockAlign;
					data->blockFrames = w.blockFrames;
					data->dataOffset = 0;
					data->dataSize   = bytes->size();
					data->dpds       = std::move(w.dpds);
				}
			}
		}
		else if (std::memcmp(magic, "OggS", 4) == 0)
		{
			auto setup = Vorbis::Setup::Open(file, error);
			if (!setup) return false;
			data->codec        = Codec::Vorbis;
			data->playCodec    = Codec::Pcm;
			data->vorbis       = setup;
			data->channels     = setup->channels;
			data->sampleRate   = setup->sampleRate;
			data->bitsPerSample = 0;
			data->playFrames   = data->lengthFrames = setup->totalFrames;
			data->loopStart    = setup->loopStart;
			data->loopEnd      = setup->loopEnd;
			data->format       = pcm16Format(setup->channels, setup->sampleRate);
			data->blockAlign   = setup->channels * 2;
			data->blockFrames  = 1;
			const double seconds = static_cast<double>(setup->totalFrames) / setup->sampleRate;
			if (type == LOAD_AUTO) type = seconds > AUTO_STREAM_SECONDS ? LOAD_STREAM : LOAD_DECOMPRESS;

			if (type == LOAD_STREAM)
			{
				data->stream = true;
				data->path   = path;
			}
			else
			{
				auto whole = std::make_shared<std::vector<uint8_t>>(static_cast<size_t>(file.Size()));
				if (!file.Read(0, whole->data(), whole->size())) { *error = "cannot read the file"; return false; }
				if (type == LOAD_COMPRESSED)
				{
					data->stream = true;
					data->compressed = whole;
				}
				else
				{
					const uint64_t frames = setup->totalFrames;
					if (frames * setup->channels * 2 > MAX_MEMORY_PCM) { *error = "too long to decompress (use Stream)"; return false; }
					auto pcm = std::make_shared<std::vector<uint8_t>>(static_cast<size_t>(frames * setup->channels * 2));
					VorbisReader reader(std::make_unique<MemorySource>(whole), setup);
					uint32_t bytes = 0;
					uint64_t done = 0;
					while (done < frames)
					{
						const uint32_t want = static_cast<uint32_t>((std::min<uint64_t>)(frames - done, 65536));
						const uint32_t got = reader.ReadPlay(pcm->data() + done * setup->channels * 2, want, &bytes);
						if (got == 0) break;
						done += got;
					}
					if (done == 0) { *error = "no audio could be decoded"; return false; }
					pcm->resize(static_cast<size_t>(done * setup->channels * 2));
					data->bytes = pcm;
					data->dataOffset = 0;
					data->dataSize = pcm->size();
					data->playFrames = data->lengthFrames = done;
				}
			}
		}
		else
		{
			*error = "unknown file format (WAV or OGG Vorbis)";
			return false;
		}
		data->loadType = type;

		// ループ点 : 設定 (秒) があればそれ、無ければファイルの物。ADPCM はブロックの境に揃える (XAudio2 の決まり)
		if (loopEndSeconds > 0.0)
		{
			data->loopStart = static_cast<uint64_t>(std::llround((std::max)(loopStartSeconds, 0.0) * data->sampleRate));
			data->loopEnd   = static_cast<uint64_t>(std::llround(loopEndSeconds * data->sampleRate));
		}
		if (data->blockFrames > 1)
		{
			data->loopStart = data->loopStart / data->blockFrames * data->blockFrames;
			data->loopEnd   = data->loopEnd / data->blockFrames * data->blockFrames;
		}
		if (data->loopEnd > data->playFrames) data->loopEnd = data->playFrames;
		if (data->loopStart >= data->loopEnd) data->loopStart = data->loopEnd = 0;
		*out = data;
		return true;
	}

	std::unique_ptr<SoundReader> CreateReader(const std::shared_ptr<const SoundData>& sound)
	{
		if (!sound || sound->playCodec == Codec::Xwma) return nullptr;
		auto source = openSource(*sound);
		if (!source) return nullptr;
		if (sound->vorbis && (sound->stream || !sound->bytes)) return std::make_unique<VorbisReader>(std::move(source), sound->vorbis);
		ByteSource* raw = source.get();
		return std::make_unique<BlockReader>(std::move(source), raw, *sound);
	}

	// ==========================================================================
	// 波形 / 解凍
	// ==========================================================================

	uint32_t BuildWaveform(const std::shared_ptr<const SoundData>& sound, uint32_t columns, float* outMinMax, uint64_t capacity)
	{
		if (!sound || columns == 0 || !outMinMax) return 0;
		const uint32_t channels = sound->channels;
		if (static_cast<uint64_t>(channels) * columns * 2 > capacity) return 0;
		auto reader = CreateReader(sound);
		if (!reader) return 0;
		for (uint64_t i = 0; i < static_cast<uint64_t>(channels) * columns; i++) { outMinMax[i * 2] = 1e9f; outMinMax[i * 2 + 1] = -1e9f; }
		const uint64_t total = sound->lengthFrames;
		std::vector<float> buffer(static_cast<size_t>(4096) * channels);
		uint64_t frame = 0;
		uint32_t column = 0;
		uint64_t nextColumn = total * (column + 1) / columns;
		while (frame < total)
		{
			const uint32_t n = reader->ReadFloat(buffer.data(), static_cast<uint32_t>((std::min<uint64_t>)(4096, total - frame)));
			if (n == 0) break;
			for (uint32_t i = 0; i < n; i++, frame++)
			{
				while (frame >= nextColumn && column + 1 < columns) { column++; nextColumn = total * (column + 1) / columns; }
				for (uint32_t c = 0; c < channels; c++)
				{
					const float v = buffer[static_cast<size_t>(i) * channels + c];
					float* mm = outMinMax + (static_cast<size_t>(c) * columns + column) * 2;
					if (v < mm[0]) mm[0] = v;
					if (v > mm[1]) mm[1] = v;
				}
			}
		}
		for (uint64_t i = 0; i < static_cast<uint64_t>(channels) * columns; i++)
		{
			if (outMinMax[i * 2] > outMinMax[i * 2 + 1]) outMinMax[i * 2] = outMinMax[i * 2 + 1] = 0.0f;
		}
		return channels;
	}

	uint64_t DecodeSound(const std::shared_ptr<const SoundData>& sound, float* out, uint64_t maxFrames)
	{
		if (!sound) return 0;
		if (!out) return sound->lengthFrames;
		auto reader = CreateReader(sound);
		if (!reader) return 0;
		const uint64_t total = (std::min)(sound->lengthFrames, maxFrames);
		uint64_t done = 0;
		while (done < total)
		{
			const uint32_t n = reader->ReadFloat(out + done * sound->channels, static_cast<uint32_t>((std::min<uint64_t>)(65536, total - done)));
			if (n == 0) break;
			done += n;
		}
		return done;
	}

	// ==========================================================================
	// ストリーム
	// ==========================================================================

	uint64_t Stream::MemoryBytes() const
	{
		uint64_t total = sizeof(Stream);
		for (const auto& b : buffers) total += b.capacity();
		if (sound && sound->stream && !sound->compressed) total += FileSource::CACHE_BYTES;   // ファイルの先読み
		if (sound && sound->vorbis)
		{
			const uint64_t n1 = sound->vorbis->blockSize[1];
			total += sound->channels * (n1 / 2 * 3 + n1) * 4 + (n1 / 4 * 2 + n1 / 2) * 4 + 8 * 1024;   // 解凍の作業領域 + ページ
		}
		return total;
	}

	void StreamThread::ensureThread()
	{
		if (_thread.joinable()) return;
		_wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
		_quit = false;
		_thread = std::thread([this] { run(); });
		SetThreadPriority(_thread.native_handle(), THREAD_PRIORITY_ABOVE_NORMAL);
	}

	void StreamThread::Stop()
	{
		if (_thread.joinable())
		{
			_quit = true;
			SetEvent(_wake);
			_thread.join();
		}
		if (_wake) { CloseHandle(_wake); _wake = nullptr; }
		std::lock_guard<std::mutex> lock(_listMutex);
		_streams.clear();
	}

	void StreamThread::Add(const std::shared_ptr<Stream>& stream)
	{
		std::lock_guard<std::mutex> lock(_listMutex);
		if (std::find(_streams.begin(), _streams.end(), stream) == _streams.end()) _streams.push_back(stream);
	}

	void StreamThread::Remove(const std::shared_ptr<Stream>& stream)
	{
		std::lock_guard<std::mutex> lock(_listMutex);
		_streams.erase(std::remove(_streams.begin(), _streams.end(), stream), _streams.end());
	}

	uint32_t StreamThread::ActiveStreams()
	{
		std::lock_guard<std::mutex> lock(_listMutex);
		uint32_t count = 0;
		for (const auto& s : _streams) if (!s->ended.load()) count++;
		return count;
	}

	uint64_t StreamThread::StreamMemoryBytes()
	{
		std::lock_guard<std::mutex> lock(_listMutex);
		uint64_t total = 0;
		for (const auto& s : _streams) total += s->MemoryBytes();
		return total;
	}

	bool StreamThread::Start(Stream& stream, IXAudio2SourceVoice* source, uint64_t startFrame, uint64_t samplesPlayed)
	{
		(void)samplesPlayed;
		ensureThread();
		{
			std::lock_guard<std::mutex> lock(stream.mutex);
			const SoundData& s = *stream.sound;
			if (!stream.reader) stream.reader = CreateReader(stream.sound);
			if (!stream.reader) return false;
			if (stream.bufferFrames == 0)
			{
				// 250 ms (ADPCM はブロックの倍数)
				uint64_t frames = (std::max<uint64_t>)(s.sampleRate / 4, 256);
				frames = (frames + s.blockFrames - 1) / s.blockFrames * s.blockFrames;
				stream.bufferFrames = static_cast<uint32_t>(frames);
				for (auto& b : stream.buffers) b.resize(static_cast<size_t>(PlayBytes(s, frames) + s.blockAlign));
			}
			stream.source   = source;
			stream.position = stream.reader->Seek(startFrame);
			stream.next     = 0;
			stream.ended    = false;
			{
				std::lock_guard<std::mutex> segments(stream.segmentMutex);
				stream.segments.clear();
				stream.submitted = 0;
			}
			stream.active = true;
			fillOne(stream);   // 1 つ目はすぐに (Play / Seek の直後に鳴らせるように)
		}
		Wake();
		return true;
	}

	uint64_t StreamThread::FrameAt(Stream& stream, uint64_t played)
	{
		std::lock_guard<std::mutex> lock(stream.segmentMutex);
		auto& segments = stream.segments;
		while (segments.size() > 1 && segments.front().played + segments.front().frames <= played) segments.pop_front();
		for (const auto& segment : segments)
		{
			if (played < segment.played + segment.frames) return segment.frame + (played > segment.played ? played - segment.played : 0);
		}
		if (!segments.empty()) return segments.back().frame + segments.back().frames;
		return 0;
	}

	bool StreamThread::fillOne(Stream& stream)
	{
		if (!stream.active || !stream.source || stream.ended) return false;
		const SoundData& s = *stream.sound;
		uint8_t* dst = stream.buffers[stream.next].data();
		uint32_t frames = 0, bytes = 0;
		bool eos = false;
		int wraps = 0;
		Stream::Segment local[8];
		int localCount = 0;
		while (frames < stream.bufferFrames)
		{
			const bool loop = stream.loop.load();
			const uint64_t limit = (loop && s.loopEnd > 0) ? s.loopEnd : s.playFrames;
			if (stream.position >= limit)
			{
				if (!loop || ++wraps > 2 || localCount >= 7) { eos = !loop; break; }
				stream.position = stream.reader->Seek(s.loopEnd > 0 ? s.loopStart : 0);
				continue;
			}
			uint64_t want = (std::min<uint64_t>)(stream.bufferFrames - frames, limit - stream.position);
			want = want / s.blockFrames * s.blockFrames;
			if (want == 0) { stream.position = limit; continue; }
			uint32_t gotBytes = 0;
			const uint32_t got = stream.reader->ReadPlay(dst + bytes, static_cast<uint32_t>(want), &gotBytes);
			if (got == 0) { stream.position = limit; continue; }   // 読めない (ファイルが短い / 壊れた) : 終わり (ループならループの頭)
			if (localCount > 0 && local[localCount - 1].frame + local[localCount - 1].frames == stream.position)
				local[localCount - 1].frames += got;
			else
				local[localCount++] = { frames, stream.position, got };   // played は後で submitted を足す
			stream.position += got;
			frames += got;
			bytes  += gotBytes;
			wraps = 0;
		}
		if (frames == 0)
		{
			stream.ended = true;
			return false;
		}
		XAUDIO2_BUFFER buffer{};
		buffer.AudioBytes = bytes;
		buffer.pAudioData = dst;
		buffer.Flags      = eos ? XAUDIO2_END_OF_STREAM : 0;
		if (FAILED(stream.source->SubmitSourceBuffer(&buffer)))
		{
			stream.ended = true;
			return false;
		}
		{
			std::lock_guard<std::mutex> lock(stream.segmentMutex);
			for (int i = 0; i < localCount; i++)
			{
				local[i].played += stream.submitted;
				stream.segments.push_back(local[i]);
			}
			stream.submitted += frames;
		}
		stream.next = (stream.next + 1) % Stream::BUFFER_COUNT;
		if (eos) stream.ended = true;
		return true;
	}

	void StreamThread::service(Stream& stream)
	{
		std::lock_guard<std::mutex> lock(stream.mutex);
		if (!stream.active || !stream.source || stream.ended) return;
		XAUDIO2_VOICE_STATE state{};
		stream.source->GetState(&state, XAUDIO2_VOICE_NOSAMPLESPLAYED);
		uint32_t queued = state.BuffersQueued;
		if (queued == 0) _starves++;   // 間に合わなかった (鳴る音が途切れた)
		while (queued < Stream::BUFFER_COUNT)
		{
			if (!fillOne(stream)) break;
			queued++;
		}
	}

	void StreamThread::run()
	{
		std::vector<std::shared_ptr<Stream>> list;
		while (!_quit)
		{
			WaitForSingleObject(_wake, 20);
			if (_quit) break;
			LARGE_INTEGER t0, t1;
			QueryPerformanceCounter(&t0);
			{
				std::lock_guard<std::mutex> lock(_listMutex);
				list = _streams;
			}
			for (auto& stream : list) service(*stream);
			list.clear();
			QueryPerformanceCounter(&t1);
			_busyTicks += static_cast<uint64_t>(t1.QuadPart - t0.QuadPart);
		}
	}
}
// ==============================
// end of file
// ==============================
