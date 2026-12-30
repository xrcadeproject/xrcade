// XRCade sound hook: loaded into a running game by XRCade (Scripts/Sound/SoundHookService.cs).
// Copies the game's stereo downmix into shared memory before Windows plays it and replaces the
// buffer with silence while XRCade keeps asking for it. Every call still reaches Windows with the
// same sizes, flags and timing. A fault in the hook never reaches the game.
#include <initguid.h>

#include "sound_block.h"

#include <audioclient.h>
#include <audiopolicy.h>
#include <ksmedia.h>
#include <mmdeviceapi.h>
#include <MinHook.h>

#include <windows.h>

#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <cwchar>

namespace {

using namespace xrcade;

constexpr int kMaxRecords = 64;
constexpr float kHalf = 0.7071f;
constexpr float kRampSeconds = (float)kSilenceRampMs / 1000.0f;

enum SampleKind : uint8_t {
	kNone = 0,
	kPcm16,
	kPcm24,
	kPcm24In32,
	kPcm32,
	kFloat32,
};

struct StreamFormat {
	uint8_t kind;
	uint16_t channels;
	uint16_t block_align;
	uint16_t bytes_per_sample;
	uint32_t rate;
	uint32_t channel_mask;
	float gain_l[8];
	float gain_r[8];
};

struct StreamRecord {
	volatile LONG active;
	volatile LONG readers;
	volatile LONG version;
	volatile LONG slot;
	void *client;
	void *client_unk;
	void *render;
	StreamFormat fmt;
	uint32_t base_flags;
	uint64_t written;
	float silence_gain;
	BYTE *pending_data;
	uint32_t pending_frames;
	volatile LONG pending_valid;
	volatile LONG state;
};

struct RenderView {
	StreamRecord *rec;
	uint32_t version;
	StreamFormat fmt;
	LONG slot;
	uint32_t base_flags;
	uint64_t written;
	float silence_gain;
	void *client;
};

using InitializeFn = HRESULT(STDMETHODCALLTYPE *)(void *, AUDCLNT_SHAREMODE, DWORD, REFERENCE_TIME,
		REFERENCE_TIME, const WAVEFORMATEX *, LPCGUID);
using InitializeSharedFn = HRESULT(STDMETHODCALLTYPE *)(void *, DWORD, UINT32, const WAVEFORMATEX *, LPCGUID);
using StartFn = HRESULT(STDMETHODCALLTYPE *)(void *);
using StopFn = HRESULT(STDMETHODCALLTYPE *)(void *);
using ResetFn = HRESULT(STDMETHODCALLTYPE *)(void *);
using ReleaseFn = ULONG(STDMETHODCALLTYPE *)(void *);
using GetServiceFn = HRESULT(STDMETHODCALLTYPE *)(void *, REFIID, void **);
using GetMixFormatFn = HRESULT(STDMETHODCALLTYPE *)(void *, WAVEFORMATEX **);
using GetCurrentPaddingFn = HRESULT(STDMETHODCALLTYPE *)(void *, UINT32 *);
using GetBufferFn = HRESULT(STDMETHODCALLTYPE *)(void *, UINT32, BYTE **);
using ReleaseBufferFn = HRESULT(STDMETHODCALLTYPE *)(void *, UINT32, DWORD);

SoundBlock *g_block = nullptr;
HANDLE g_mapping = nullptr;
CRITICAL_SECTION g_table_lock;
CRITICAL_SECTION g_log_lock;
bool g_log_lock_ready = false;

StreamRecord g_records[kMaxRecords];
LONG g_next_serial = 0;
ptrdiff_t g_client_unk_delta = 0; // IUnknown - IAudioClient (negative on Windows)

StreamFormat g_probe_mix_format = {};
bool g_probe_mix_valid = false;
constexpr int kPrehookFormatMax = 8;
StreamFormat g_prehook_formats[kPrehookFormatMax];
int g_prehook_format_count = 0;

InitializeFn g_active_initialize = nullptr;
InitializeSharedFn g_active_initialize_shared = nullptr;
StartFn g_active_start = nullptr;
StopFn g_active_stop = nullptr;
ResetFn g_active_reset = nullptr;
ReleaseFn g_active_release_client = nullptr;
ReleaseFn g_active_release_unk = nullptr;
ReleaseFn g_active_release_render = nullptr;
GetServiceFn g_active_get_service = nullptr;
GetBufferFn g_active_get_buffer = nullptr;
ReleaseBufferFn g_active_release_buffer = nullptr;

GetMixFormatFn g_raw_get_mix_format = nullptr;
GetCurrentPaddingFn g_raw_get_current_padding = nullptr;

thread_local bool t_in_release = false;
thread_local void *t_init_shared_self = nullptr;
thread_local bool t_init_shared_nested_done = false;

void log_line(const char *format, ...) {
	wchar_t path[MAX_PATH];
	DWORD length = GetTempPathW(MAX_PATH, path);
	if (!length || length >= MAX_PATH) return;
	wcscat_s(path, MAX_PATH, L"xrcade_sound_hook.log");

	char message[768];
	SYSTEMTIME local;
	GetLocalTime(&local);
	int used = snprintf(message, sizeof(message), "%04u-%02u-%02u %02u:%02u:%02u.%03u ", local.wYear,
			local.wMonth, local.wDay, local.wHour, local.wMinute, local.wSecond, local.wMilliseconds);
	if (used < 0 || used >= (int)sizeof(message)) return;
	va_list args;
	va_start(args, format);
	int added = vsnprintf(message + used, sizeof(message) - (size_t)used, format, args);
	va_end(args);
	if (added < 0) return;
	size_t total = (size_t)used + (size_t)added;
	if (total > sizeof(message) - 3) total = sizeof(message) - 3;
	message[total++] = '\r';
	message[total++] = '\n';

	if (g_log_lock_ready) EnterCriticalSection(&g_log_lock);
	HANDLE file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS,
			FILE_ATTRIBUTE_NORMAL, nullptr);
	if (file != INVALID_HANDLE_VALUE) {
		DWORD written = 0;
		WriteFile(file, message, (DWORD)total, &written, nullptr);
		CloseHandle(file);
	}
	if (g_log_lock_ready) LeaveCriticalSection(&g_log_lock);
}

constexpr uint32_t default_channel_mask(uint16_t channels) {
	switch (channels) {
	case 1: return 0x4; // front centre
	case 2: return 0x3; // front left, front right
	case 3: return 0x7; // left, right, centre
	case 4: return 0x33; // left, right, back left, back right
	case 5: return 0x37; // left, right, centre, back left, back right
	case 6: return 0x3F; // 5.1
	case 7: return 0x13F; // 6.1
	case 8: return 0x63F; // 7.1
	default: return 0;
	}
}

void set_gain(StreamFormat &fmt, int channel, int bit) {
	float l = 0.0f, r = 0.0f;
	switch (bit) {
	case 0: l = 1.0f; break; // front left
	case 1: r = 1.0f; break; // front right
	case 2: l = r = kHalf; break; // front centre
	case 3: l = r = kHalf; break; // low frequency
	case 4: l = kHalf; break; // back left
	case 5: r = kHalf; break; // back right
	case 6: l = kHalf; break; // front left of centre
	case 7: r = kHalf; break; // front right of centre
	case 8: l = r = kHalf; break; // back centre
	case 9: l = kHalf; break; // side left
	case 10: r = kHalf; break; // side right
	default: l = r = kHalf; break;
	}
	fmt.gain_l[channel] = l;
	fmt.gain_r[channel] = r;
}

bool parse_format(const WAVEFORMATEX *wf, StreamFormat *out) {
	if (!wf || !out) return false;
	if (wf->nChannels < 1 || wf->nChannels > 8) return false;
	if (wf->nSamplesPerSec < 1000 || wf->nSamplesPerSec > 768000) return false;

	const WORD tag = wf->wFormatTag;
	const WORD bits = wf->wBitsPerSample;
	WORD valid = bits;
	uint32_t mask = 0;
	bool pcm = false, ieee = false;
	if (tag == WAVE_FORMAT_EXTENSIBLE) {
		if (wf->cbSize < 22) return false;
		const auto *ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE *>(wf);
		if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_IEEE_FLOAT))
			ieee = true;
		else if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_PCM))
			pcm = true;
		else
			return false;
		if (ext->Samples.wValidBitsPerSample) valid = ext->Samples.wValidBitsPerSample;
		mask = ext->dwChannelMask;
	} else if (tag == WAVE_FORMAT_IEEE_FLOAT) {
		ieee = true;
	} else if (tag == WAVE_FORMAT_PCM) {
		pcm = true;
	} else {
		return false;
	}

	SampleKind kind;
	if (ieee) {
		if (bits != 32) return false;
		kind = kFloat32;
	} else if (pcm) {
		if (bits == 16 && valid == 16)
			kind = kPcm16;
		else if (bits == 24 && valid == 24)
			kind = kPcm24;
		else if (bits == 32 && valid == 24)
			kind = kPcm24In32;
		else if (bits == 32 && valid == 32)
			kind = kPcm32;
		else
			return false;
	} else {
		return false;
	}
	const uint16_t bytes = (uint16_t)(bits / 8);
	if (bytes == 0 || wf->nBlockAlign != (WORD)(wf->nChannels * bytes)) return false;

	StreamFormat fmt = {};
	fmt.kind = (uint8_t)kind;
	fmt.channels = wf->nChannels;
	fmt.block_align = wf->nBlockAlign;
	fmt.bytes_per_sample = bytes;
	fmt.rate = wf->nSamplesPerSec;
	fmt.channel_mask = mask;

	uint32_t use_mask = mask;
	int bits_set = 0;
	for (int bit = 0; bit < 32; ++bit)
		if (use_mask & (1u << bit)) ++bits_set;
	if (bits_set != (int)fmt.channels) use_mask = default_channel_mask(fmt.channels);

	int channel = 0;
	for (int bit = 0; bit < 32 && channel < (int)fmt.channels; ++bit) {
		if (use_mask & (1u << bit)) {
			set_gain(fmt, channel, bit);
			++channel;
		}
	}
	for (; channel < (int)fmt.channels; ++channel) set_gain(fmt, channel, 31);
	*out = fmt;
	return true;
}

inline float decode_sample(const BYTE *p, uint8_t kind) {
	switch (kind) {
	case kPcm16: {
		int16_t v;
		memcpy(&v, p, sizeof(v));
		return (float)v * (1.0f / 32768.0f);
	}
	case kPcm24: {
		int32_t v = (int32_t)p[0] | ((int32_t)p[1] << 8) | ((int32_t)(int8_t)p[2] << 16);
		return (float)v * (1.0f / 8388608.0f);
	}
	case kPcm24In32: {
		int32_t v;
		memcpy(&v, p, sizeof(v));
		// Valid 24 bits are left-aligned in the 32-bit container.
		return (float)(v >> 8) * (1.0f / 8388608.0f);
	}
	case kPcm32: {
		int32_t v;
		memcpy(&v, p, sizeof(v));
		return (float)((double)v * (1.0 / 2147483648.0));
	}
	case kFloat32: {
		float v;
		memcpy(&v, p, sizeof(v));
		return v;
	}
	default: return 0.0f;
	}
}

template <typename T>
inline void store_sample(BYTE *p, T v) {
	memcpy(p, &v, sizeof(v));
}

inline int32_t clamp_i32(double v, int32_t lo, int32_t hi) {
	if (v <= (double)lo) return lo;
	if (v >= (double)hi) return hi;
	return (int32_t)(v >= 0 ? v + 0.5 : v - 0.5);
}

inline void encode_sample(BYTE *p, float v, uint8_t kind) {
	switch (kind) {
	case kPcm16: {
		int32_t s = clamp_i32((double)v * 32768.0, -32768, 32767);
		store_sample<int16_t>(p, (int16_t)s);
		break;
	}
	case kPcm24: {
		int32_t s = clamp_i32((double)v * 8388608.0, -8388608, 8388607);
		p[0] = (BYTE)(s & 0xFF);
		p[1] = (BYTE)((s >> 8) & 0xFF);
		p[2] = (BYTE)((s >> 16) & 0xFF);
		break;
	}
	case kPcm24In32: {
		int32_t s = clamp_i32((double)v * 8388608.0, -8388608, 8388607);
		store_sample<int32_t>(p, s << 8);
		break;
	}
	case kPcm32: {
		int32_t s = clamp_i32((double)v * 2147483648.0, INT32_MIN, INT32_MAX);
		store_sample<int32_t>(p, s);
		break;
	}
	case kFloat32:
		store_sample<float>(p, v);
		break;
	default: break;
	}
}

void scale_frame(BYTE *frame, const StreamFormat &fmt, float scale) {
	for (int ch = 0; ch < (int)fmt.channels; ++ch) {
		BYTE *p = frame + (size_t)ch * fmt.bytes_per_sample;
		encode_sample(p, decode_sample(p, fmt.kind) * scale, fmt.kind);
	}
}

void capture_frames(SoundStream *s, const StreamFormat &fmt, const BYTE *data, uint32_t frames,
		bool game_silent, uint64_t base) {
	for (uint32_t i = 0; i < frames; ++i) {
		float l = 0.0f, r = 0.0f;
		if (!game_silent && data) {
			const BYTE *frame = data + (size_t)i * fmt.block_align;
			for (int ch = 0; ch < (int)fmt.channels; ++ch) {
				float v = decode_sample(frame + (size_t)ch * fmt.bytes_per_sample, fmt.kind);
				l += v * fmt.gain_l[ch];
				r += v * fmt.gain_r[ch];
			}
		}
		uint32_t pos = (uint32_t)((base + i) & (kRingFrames - 1));
		s->ring[(size_t)pos * 2] = l;
		s->ring[(size_t)pos * 2 + 1] = r;
	}
}

float apply_silence(const StreamFormat &fmt, uint32_t base_flags, BYTE *data, uint32_t frames,
		bool want, bool game_silent, float gain) {
	if (base_flags & kStreamGuessed) return gain;
	if (fmt.kind == kNone || fmt.rate == 0) return gain;
	const float step = 1.0f / ((float)fmt.rate * kRampSeconds);
	if (game_silent || !data) {
		if (want) {
			gain += step * (float)frames;
			if (gain > 1.0f) gain = 1.0f;
		} else {
			gain -= step * (float)frames;
			if (gain < 0.0f) gain = 0.0f;
		}
		return gain;
	}
	if (want && gain >= 1.0f) {
		memset(data, 0, (size_t)frames * fmt.block_align);
		return 1.0f;
	}
	if (!want && gain <= 0.0f) return 0.0f;

	for (uint32_t i = 0; i < frames; ++i) {
		if (want) {
			gain += step;
			if (gain > 1.0f) gain = 1.0f;
		} else {
			gain -= step;
			if (gain < 0.0f) gain = 0.0f;
		}
		const float scale = 1.0f - gain;
		if (scale <= 0.0f) {
			memset(data + (size_t)i * fmt.block_align, 0, (size_t)(frames - i) * fmt.block_align);
			return 1.0f;
		}
		if (scale >= 1.0f) return 0.0f;
		scale_frame(data + (size_t)i * fmt.block_align, fmt, scale);
	}
	return gain;
}

bool format_from_client(void *client, StreamFormat *out) {
	if (!client || !g_raw_get_mix_format) return false;
	bool ok = false;
	__try {
		WAVEFORMATEX *mix = nullptr;
		if (SUCCEEDED(g_raw_get_mix_format(client, &mix)) && mix) {
			ok = parse_format(mix, out);
			CoTaskMemFree(mix);
		}
	} __except (EXCEPTION_EXECUTE_HANDLER) {
		ok = false;
	}
	return ok;
}

void remember_prehook_format(const StreamFormat &fmt) {
	if (fmt.kind == kNone || g_prehook_format_count >= kPrehookFormatMax) return;
	for (int i = 0; i < g_prehook_format_count; ++i) {
		const StreamFormat &existing = g_prehook_formats[i];
		if (existing.kind == fmt.kind && existing.channels == fmt.channels && existing.rate == fmt.rate
				&& existing.channel_mask == fmt.channel_mask && existing.block_align == fmt.block_align)
			return;
	}
	g_prehook_formats[g_prehook_format_count++] = fmt;
}

void discover_process_mix_formats() {
	__try {
		IMMDeviceEnumerator *enumerator = nullptr;
		if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
				__uuidof(IMMDeviceEnumerator), (void **)&enumerator)) || !enumerator)
			return;
		IMMDeviceCollection *collection = nullptr;
		if (SUCCEEDED(enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &collection))
				&& collection) {
			const DWORD process_id = GetCurrentProcessId();
			UINT count = 0;
			collection->GetCount(&count);
			for (UINT i = 0; i < count && g_prehook_format_count < kPrehookFormatMax; ++i) {
				IMMDevice *device = nullptr;
				if (FAILED(collection->Item(i, &device)) || !device) continue;
				bool used_by_process = false;
				IAudioSessionManager2 *manager = nullptr;
				if (SUCCEEDED(device->Activate(__uuidof(IAudioSessionManager2), CLSCTX_ALL, nullptr,
						(void **)&manager)) && manager) {
					IAudioSessionEnumerator *sessions = nullptr;
					if (SUCCEEDED(manager->GetSessionEnumerator(&sessions)) && sessions) {
						int session_count = 0;
						if (SUCCEEDED(sessions->GetCount(&session_count))) {
							for (int s = 0; s < session_count && !used_by_process; ++s) {
								IAudioSessionControl *control = nullptr;
								if (FAILED(sessions->GetSession(s, &control)) || !control) continue;
								IAudioSessionControl2 *control2 = nullptr;
								if (SUCCEEDED(control->QueryInterface(__uuidof(IAudioSessionControl2),
										(void **)&control2)) && control2) {
									DWORD session_pid = 0;
									if (SUCCEEDED(control2->GetProcessId(&session_pid))
											&& session_pid == process_id)
										used_by_process = true;
									control2->Release();
								}
								control->Release();
							}
						}
						sessions->Release();
					}
					manager->Release();
				}
				if (used_by_process) {
					IAudioClient *client = nullptr;
					if (SUCCEEDED(device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr,
							(void **)&client)) && client) {
						WAVEFORMATEX *mix = nullptr;
						if (SUCCEEDED(client->GetMixFormat(&mix)) && mix) {
							StreamFormat fmt = {};
							if (parse_format(mix, &fmt)) remember_prehook_format(fmt);
							CoTaskMemFree(mix);
						}
						client->Release();
					}
				}
				device->Release();
			}
			collection->Release();
		}
		enumerator->Release();
	} __except (EXCEPTION_EXECUTE_HANDLER) {
	}
}

bool resolve_guessed_format(void *client, StreamFormat *out) {
	if (client && format_from_client(client, out)) return true;
	if (g_prehook_format_count > 0) {
		*out = g_prehook_formats[0];
		return true;
	}
	if (g_probe_mix_valid) {
		*out = g_probe_mix_format;
		return true;
	}
	out->kind = kNone;
	return false;
}

bool pointer_is_client(const StreamRecord *rec, void *self) {
	if (rec->client == self || rec->client_unk == self) return true;
	const uintptr_t p = (uintptr_t)self;
	if (g_client_unk_delta != 0) {
		const uintptr_t alt = (uintptr_t)((intptr_t)p - g_client_unk_delta);
		if (rec->client == (void *)alt || rec->client_unk == (void *)alt) return true;
	}
	return false;
}

StreamRecord *lookup_by_client_locked(void *self) {
	for (int i = 0; i < kMaxRecords; ++i) {
		StreamRecord *rec = &g_records[i];
		if (!rec->active) continue;
		if (pointer_is_client(rec, self)) return rec;
	}
	return nullptr;
}

bool peek_client_active(void *self) {
	for (int i = 0; i < kMaxRecords; ++i) {
		StreamRecord *rec = &g_records[i];
		if (!InterlockedCompareExchange(&rec->active, 1, 1)) continue;
		if (pointer_is_client(rec, self)) return true;
	}
	return false;
}

StreamRecord *lookup_by_render_locked(void *render) {
	for (int i = 0; i < kMaxRecords; ++i) {
		StreamRecord *rec = &g_records[i];
		if (rec->active && rec->render == render) return rec;
	}
	return nullptr;
}

StreamRecord *allocate_record_locked() {
	for (int i = 0; i < kMaxRecords; ++i) {
		StreamRecord *rec = &g_records[i];
		if (InterlockedCompareExchange(&rec->active, 1, 1)) continue;
		if (rec->readers != 0) continue;
		InterlockedIncrement(&rec->version);
		MemoryBarrier();
		rec->slot = -1;
		rec->client = nullptr;
		rec->client_unk = nullptr;
		rec->render = nullptr;
		memset(&rec->fmt, 0, sizeof(rec->fmt));
		rec->base_flags = 0;
		rec->written = 0;
		rec->silence_gain = 0.0f;
		rec->pending_data = nullptr;
		rec->pending_frames = 0;
		rec->pending_valid = 0;
		rec->state = 0;
		return rec;
	}
	return nullptr;
}

void activate_record_locked(StreamRecord *rec) {
	MemoryBarrier();
	InterlockedExchange(&rec->active, 1);
	MemoryBarrier();
	InterlockedIncrement(&rec->version);
}

void begin_write(StreamRecord *rec) {
	InterlockedIncrement(&rec->version);
	MemoryBarrier();
}

void end_write(StreamRecord *rec) {
	MemoryBarrier();
	InterlockedIncrement(&rec->version);
}

int acquire_slot_locked() {
	for (uint32_t i = 0; i < kMaxSoundStreams; ++i)
		if (InterlockedCompareExchange((volatile LONG *)&g_block->streams[i].serial, 0, 0) == 0)
			return (int)i;
	return -1;
}

void clear_slot_locked(int slot) {
	if (slot < 0 || slot >= (int)kMaxSoundStreams) return;
	SoundStream &s = g_block->streams[slot];
	InterlockedExchange((volatile LONG *)&s.serial, 0);
	InterlockedExchange((volatile LONG *)&s.state, 0);
	s.flags = 0;
	s.padding_frames = 0;
	s.rate = 0;
	s.channels = 0;
	InterlockedExchange64((volatile LONG64 *)&s.written, 0);
	InterlockedExchange64((volatile LONG64 *)&s.last_write_qpc, 0);
	MemoryBarrier();
	InterlockedExchange((volatile LONG *)&s.serial, 0);
}

void publish_slot_locked(int slot, const StreamFormat &fmt, uint32_t flags, uint32_t state) {
	if (slot < 0 || slot >= (int)kMaxSoundStreams) return;
	SoundStream &s = g_block->streams[slot];
	InterlockedExchange((volatile LONG *)&s.serial, 0);
	InterlockedExchange((volatile LONG *)&s.state, (LONG)state);
	s.rate = fmt.rate;
	s.channels = fmt.channels;
	s.flags = flags;
	s.padding_frames = 0;
	InterlockedExchange64((volatile LONG64 *)&s.last_write_qpc, 0);
	InterlockedExchange64((volatile LONG64 *)&s.written, 0);
	LONG serial = InterlockedIncrement(&g_next_serial);
	if (serial == 0) serial = InterlockedIncrement(&g_next_serial);
	MemoryBarrier();
	InterlockedExchange((volatile LONG *)&s.serial, serial);
}

void apply_state_locked(StreamRecord *rec, LONG state, bool clear_padding) {
	begin_write(rec);
	rec->state = state;
	if (rec->slot >= 0) {
		SoundStream &s = g_block->streams[rec->slot];
		InterlockedExchange((volatile LONG *)&s.state, state);
		if (state != 2) s.flags = rec->base_flags;
		if (clear_padding) s.padding_frames = 0;
	}
	end_write(rec);
}

StreamRecord *create_known_stream_locked(void *self, const StreamFormat &fmt, bool exclusive, bool guessed) {
	const uint32_t flags = (exclusive ? kStreamExclusive : 0u) | (guessed ? kStreamGuessed : 0u);
	StreamRecord *rec = lookup_by_client_locked(self);
	if (rec) {
		begin_write(rec);
		rec->client = self;
		rec->client_unk = g_client_unk_delta
				? (void *)((uint8_t *)self + g_client_unk_delta)
				: nullptr;
		rec->fmt = fmt;
		rec->base_flags = flags;
		rec->state = 1;
		rec->written = 0;
		rec->silence_gain = 0.0f;
		rec->pending_valid = 0;
		rec->pending_data = nullptr;
		rec->pending_frames = 0;
		if (rec->slot >= 0) publish_slot_locked(rec->slot, fmt, flags, 1);
		end_write(rec);
		return rec;
	}
	rec = allocate_record_locked();
	if (!rec) return nullptr;
	rec->client = self;
	rec->client_unk = g_client_unk_delta ? (void *)((uint8_t *)self + g_client_unk_delta) : nullptr;
	rec->render = nullptr;
	rec->fmt = fmt;
	rec->base_flags = flags;
	rec->state = 1;
	rec->written = 0;
	rec->silence_gain = 0.0f;
	rec->slot = -1;
	activate_record_locked(rec);
	return rec;
}

StreamRecord *create_guessed_client_locked(void *self, const StreamFormat &fmt, LONG state) {
	StreamRecord *rec = allocate_record_locked();
	if (!rec) return nullptr;
	rec->client = self;
	rec->client_unk = g_client_unk_delta ? (void *)((uint8_t *)self + g_client_unk_delta) : nullptr;
	rec->render = nullptr;
	rec->fmt = fmt;
	rec->base_flags = kStreamGuessed;
	rec->state = state;
	rec->written = 0;
	rec->silence_gain = 0.0f;
	rec->slot = -1;
	activate_record_locked(rec);
	return rec;
}

void note_initialize(void *self, const StreamFormat &fmt, bool fmt_ok, bool exclusive) {
	StreamFormat use = fmt;
	bool guessed = false;
	if (!fmt_ok) {
		guessed = true;
		resolve_guessed_format(self, &use);
	}
	if (use.kind == kNone) return;
	EnterCriticalSection(&g_table_lock);
	create_known_stream_locked(self, use, exclusive, guessed);
	LeaveCriticalSection(&g_table_lock);
}

void note_client_state(void *self, LONG state, bool create_if_missing, bool clear_padding) {
	if (peek_client_active(self)) {
		EnterCriticalSection(&g_table_lock);
		StreamRecord *rec = lookup_by_client_locked(self);
		if (rec) apply_state_locked(rec, state, clear_padding);
		LeaveCriticalSection(&g_table_lock);
		return;
	}
	StreamFormat fmt = {};
	if (create_if_missing) resolve_guessed_format(self, &fmt);
	EnterCriticalSection(&g_table_lock);
	StreamRecord *rec = lookup_by_client_locked(self);
	if (rec)
		apply_state_locked(rec, state, clear_padding);
	else if (create_if_missing && fmt.kind != kNone)
		create_guessed_client_locked(self, fmt, state);
	LeaveCriticalSection(&g_table_lock);
}

void map_render_to_client(void *self, void *render) {
	if (peek_client_active(self)) {
		EnterCriticalSection(&g_table_lock);
		StreamRecord *rec = lookup_by_client_locked(self);
		if (rec) {
			begin_write(rec);
			rec->render = render;
			if (rec->slot < 0) {
				rec->slot = acquire_slot_locked();
				if (rec->slot >= 0)
					publish_slot_locked(rec->slot, rec->fmt, rec->base_flags, (uint32_t)rec->state);
			}
			end_write(rec);
		}
		LeaveCriticalSection(&g_table_lock);
		return;
	}
	StreamFormat fmt = {};
	const bool has_format = resolve_guessed_format(self, &fmt);
	EnterCriticalSection(&g_table_lock);
	StreamRecord *rec = lookup_by_client_locked(self);
	if (rec) {
		begin_write(rec);
		rec->render = render;
		if (rec->slot < 0) {
			rec->slot = acquire_slot_locked();
			if (rec->slot >= 0)
				publish_slot_locked(rec->slot, rec->fmt, rec->base_flags, (uint32_t)rec->state);
		}
		end_write(rec);
	} else if (has_format && fmt.kind != kNone) {
		rec = create_guessed_client_locked(self, fmt, 1);
		if (rec) {
			begin_write(rec);
			rec->render = render;
			end_write(rec);
		}
	}
	LeaveCriticalSection(&g_table_lock);
}

void note_get_buffer(void *render, BYTE *data, UINT32 frames) {
	RenderView view = {};
	bool found = false;
	for (int pass = 0; pass < 4 && !found; ++pass) {
		bool saw_odd = false;
		for (int i = 0; i < kMaxRecords; ++i) {
			StreamRecord *rec = &g_records[i];
			if (!InterlockedCompareExchange(&rec->active, 1, 1)) continue;
			if (rec->render != render) continue;
			const LONG v = rec->version;
			if (v & 1) {
				saw_odd = true;
				continue;
			}
			InterlockedIncrement(&rec->readers);
			if (!InterlockedCompareExchange(&rec->active, 1, 1) || rec->version != v) {
				InterlockedDecrement(&rec->readers);
				continue;
			}
			view.rec = rec;
			view.version = (uint32_t)v;
			view.fmt = rec->fmt;
			view.slot = rec->slot;
			view.base_flags = rec->base_flags;
			view.written = rec->written;
			view.silence_gain = rec->silence_gain;
			view.client = rec->client;
			MemoryBarrier();
			if (!InterlockedCompareExchange(&rec->active, 1, 1) || rec->version != v) {
				InterlockedDecrement(&rec->readers);
				continue;
			}
			found = true;
			break;
		}
		if (!saw_odd) break;
	}
	if (found) {
		view.rec->pending_data = data;
		view.rec->pending_frames = frames;
		InterlockedExchange(&view.rec->pending_valid, 1);
		if ((view.base_flags & kStreamGuessed) && view.rec->state != 2) {
			InterlockedExchange(&view.rec->state, 2);
			if (view.slot >= 0 && view.slot < (LONG)kMaxSoundStreams)
				InterlockedExchange((volatile LONG *)&g_block->streams[view.slot].state, 2);
		}
		InterlockedDecrement(&view.rec->readers);
		return;
	}

	void *client = nullptr;

	EnterCriticalSection(&g_table_lock);
	StreamRecord *rec = lookup_by_render_locked(render);
	if (!rec && client) rec = lookup_by_client_locked(client);
	if (!rec) {
		LeaveCriticalSection(&g_table_lock);
		StreamFormat fmt = {};
		if (!resolve_guessed_format(client, &fmt) || fmt.kind == kNone) return;
		EnterCriticalSection(&g_table_lock);
		rec = lookup_by_render_locked(render);
		if (!rec && client) rec = lookup_by_client_locked(client);
		if (!rec) {
			rec = allocate_record_locked();
			if (rec) {
				rec->client = client;
				rec->client_unk = (client && g_client_unk_delta)
						? (void *)((uint8_t *)client + g_client_unk_delta)
						: nullptr;
				rec->render = render;
				rec->fmt = fmt;
				rec->base_flags = kStreamGuessed;
				rec->state = 2;
				rec->slot = -1;
				activate_record_locked(rec);
			}
		}
	}
	if (rec) {
		begin_write(rec);
		if (!rec->render) rec->render = render;
		if (!rec->client && client) {
			rec->client = client;
			if (g_client_unk_delta)
				rec->client_unk = (void *)((uint8_t *)client + g_client_unk_delta);
		}
		rec->state = 2;
		if (rec->slot < 0) {
			rec->slot = acquire_slot_locked();
			if (rec->slot >= 0)
				publish_slot_locked(rec->slot, rec->fmt, rec->base_flags, 2);
		} else {
			InterlockedExchange((volatile LONG *)&g_block->streams[rec->slot].state, 2);
		}
		end_write(rec);
		rec->pending_data = data;
		rec->pending_frames = frames;
		InterlockedExchange(&rec->pending_valid, 1);
	}
	LeaveCriticalSection(&g_table_lock);
}

void publish_frames(const RenderView *view, uint32_t frames, uint64_t base, float new_gain) {
	StreamRecord *rec = view->rec;
	if (!rec || view->slot < 0 || view->slot >= (LONG)kMaxSoundStreams) return;
	if (!InterlockedCompareExchange(&rec->active, 1, 1)) return;
	const LONG version = rec->version;
	if ((version & 1) || (uint32_t)version != view->version) return;

	rec->silence_gain = new_gain;
	rec->written = base + frames;
	SoundStream &s = g_block->streams[view->slot];
	uint32_t padding = 0;
	if (view->client && g_raw_get_current_padding) {
		__try {
			UINT32 p = 0;
			if (SUCCEEDED(g_raw_get_current_padding(view->client, &p))) padding = p;
		} __except (EXCEPTION_EXECUTE_HANDLER) {
			padding = 0;
		}
	}
	LARGE_INTEGER qpc;
	QueryPerformanceCounter(&qpc);
	uint32_t flags = view->base_flags;
	if (!(flags & kStreamGuessed) && new_gain > 0.0f) flags |= kStreamSilencedNow;
	s.flags = flags;
	s.padding_frames = padding;
	InterlockedExchange64((volatile LONG64 *)&s.last_write_qpc, qpc.QuadPart);
	MemoryBarrier();
	InterlockedExchange64((volatile LONG64 *)&s.written, (LONG64)(base + frames));
}

void deactivate_matching_locked(void *self) {
	for (int i = 0; i < kMaxRecords; ++i) {
		StreamRecord *rec = &g_records[i];
		if (!rec->active) continue;
		if (!pointer_is_client(rec, self)) continue;
		InterlockedIncrement(&rec->version);
		MemoryBarrier();
		InterlockedExchange(&rec->active, 0);
		const int slot = rec->slot;
		rec->slot = -1;
		rec->client = nullptr;
		rec->client_unk = nullptr;
		rec->render = nullptr;
		rec->state = 0;
		if (slot >= 0) clear_slot_locked(slot);
		MemoryBarrier();
		InterlockedIncrement(&rec->version);
		return;
	}
}

void deactivate_matching_render_locked(void *render) {
	for (int i = 0; i < kMaxRecords; ++i) {
		StreamRecord *rec = &g_records[i];
		if (!rec->active || rec->render != render) continue;
		InterlockedIncrement(&rec->version);
		MemoryBarrier();
		InterlockedExchange(&rec->active, 0);
		const int slot = rec->slot;
		rec->slot = -1;
		rec->client = nullptr;
		rec->client_unk = nullptr;
		rec->render = nullptr;
		rec->state = 0;
		if (slot >= 0) clear_slot_locked(slot);
		MemoryBarrier();
		InterlockedIncrement(&rec->version);
		return;
	}
}

ULONG handle_release(void *self, ReleaseFn original) {
	if (!original) return 0;
	if (t_in_release) return original(self);
	t_in_release = true;
	EnterCriticalSection(&g_table_lock);
	bool known_client = false;
	bool known_render = false;
	for (int i = 0; i < kMaxRecords && !known_client && !known_render; ++i) {
		StreamRecord *rec = &g_records[i];
		if (!rec->active) continue;
		if (pointer_is_client(rec, self))
			known_client = true;
		else if (rec->render == self)
			known_render = true;
	}
	LeaveCriticalSection(&g_table_lock);
	const ULONG refs = original(self);
	if ((known_client || known_render) && refs == 0) {
		EnterCriticalSection(&g_table_lock);
		if (known_client) {
			deactivate_matching_locked(self);
		} else {
			StreamRecord *rec = lookup_by_render_locked(self);
			if (rec && rec->client) {
				begin_write(rec);
				rec->render = nullptr;
				rec->pending_valid = 0;
				rec->pending_data = nullptr;
				rec->pending_frames = 0;
				rec->state = 1;
				if (rec->slot >= 0) {
					SoundStream &slot = g_block->streams[rec->slot];
					InterlockedExchange((volatile LONG *)&slot.state, 1);
					slot.flags = rec->base_flags;
					slot.padding_frames = 0;
				}
				end_write(rec);
			} else if (rec) {
				deactivate_matching_render_locked(self);
			}
		}
		LeaveCriticalSection(&g_table_lock);
	}
	t_in_release = false;
	return refs;
}

HRESULT WINAPI hook_Initialize(void *self, AUDCLNT_SHAREMODE share_mode, DWORD stream_flags,
		REFERENCE_TIME buffer_duration, REFERENCE_TIME periodicity, const WAVEFORMATEX *format,
		LPCGUID session_guid) {
	if (!g_active_initialize) return E_FAIL;
	StreamFormat fmt = {};
	bool fmt_ok = false;
	__try {
		fmt_ok = parse_format(format, &fmt);
	} __except (EXCEPTION_EXECUTE_HANDLER) {
		fmt_ok = false;
	}
	const HRESULT hr = g_active_initialize(self, share_mode, stream_flags, buffer_duration, periodicity,
			format, session_guid);
	if (SUCCEEDED(hr) && g_block && !(stream_flags & AUDCLNT_STREAMFLAGS_LOOPBACK)) {
		__try {
			if (t_init_shared_self == self) t_init_shared_nested_done = true;
			note_initialize(self, fmt, fmt_ok, share_mode == AUDCLNT_SHAREMODE_EXCLUSIVE);
		} __except (EXCEPTION_EXECUTE_HANDLER) {
		}
	}
	return hr;
}

HRESULT WINAPI hook_InitializeShared(void *self, DWORD stream_flags, UINT32 period_frames,
		const WAVEFORMATEX *format, LPCGUID session_guid) {
	if (!g_active_initialize_shared) return E_FAIL;
	StreamFormat fmt = {};
	bool fmt_ok = false;
	__try {
		fmt_ok = parse_format(format, &fmt);
	} __except (EXCEPTION_EXECUTE_HANDLER) {
		fmt_ok = false;
	}
	t_init_shared_self = self;
	t_init_shared_nested_done = false;
	const HRESULT hr = g_active_initialize_shared(self, stream_flags, period_frames, format, session_guid);
	if (SUCCEEDED(hr) && g_block && !(stream_flags & AUDCLNT_STREAMFLAGS_LOOPBACK)
			&& !t_init_shared_nested_done) {
		__try {
			note_initialize(self, fmt, fmt_ok, false);
		} __except (EXCEPTION_EXECUTE_HANDLER) {
		}
	}
	t_init_shared_self = nullptr;
	t_init_shared_nested_done = false;
	return hr;
}

HRESULT WINAPI hook_Start(void *self) {
	if (!g_active_start) return E_FAIL;
	const HRESULT hr = g_active_start(self);
	if (SUCCEEDED(hr) && g_block) {
		__try {
			note_client_state(self, 2, true, false);
		} __except (EXCEPTION_EXECUTE_HANDLER) {
		}
	}
	return hr;
}

HRESULT WINAPI hook_Stop(void *self) {
	if (!g_active_stop) return E_FAIL;
	const HRESULT hr = g_active_stop(self);
	if (SUCCEEDED(hr) && g_block) {
		__try {
			note_client_state(self, 1, true, false);
		} __except (EXCEPTION_EXECUTE_HANDLER) {
		}
	}
	return hr;
}

HRESULT WINAPI hook_Reset(void *self) {
	if (!g_active_reset) return E_FAIL;
	const HRESULT hr = g_active_reset(self);
	if (SUCCEEDED(hr) && g_block) {
		__try {
			note_client_state(self, 1, true, true);
		} __except (EXCEPTION_EXECUTE_HANDLER) {
		}
	}
	return hr;
}

HRESULT WINAPI hook_GetService(void *self, REFIID riid, void **ppv) {
	if (!g_active_get_service) return E_FAIL;
	const HRESULT hr = g_active_get_service(self, riid, ppv);
	if (SUCCEEDED(hr) && ppv && *ppv && g_block && riid == __uuidof(IAudioRenderClient)) {
		__try {
			map_render_to_client(self, *ppv);
		} __except (EXCEPTION_EXECUTE_HANDLER) {
		}
	}
	return hr;
}

HRESULT WINAPI hook_GetBuffer(void *self, UINT32 frames, BYTE **ppData) {
	if (!g_active_get_buffer) return E_FAIL;
	const HRESULT hr = g_active_get_buffer(self, frames, ppData);
	if (SUCCEEDED(hr) && ppData && *ppData && g_block) {
		__try {
			note_get_buffer(self, *ppData, frames);
		} __except (EXCEPTION_EXECUTE_HANDLER) {
		}
	}
	return hr;
}

HRESULT WINAPI hook_ReleaseBuffer(void *self, UINT32 frames, DWORD flags) {
	if (!g_active_release_buffer) return E_FAIL;
	RenderView view = {};
	bool have = false;
	__try {
		for (int pass = 0; pass < 4 && !have; ++pass) {
			bool saw_odd = false;
			for (int i = 0; i < kMaxRecords && !have; ++i) {
				StreamRecord *rec = &g_records[i];
				if (!InterlockedCompareExchange(&rec->active, 1, 1)) continue;
				if (rec->render != self) continue;
				const LONG v = rec->version;
				if (v & 1) {
					saw_odd = true;
					continue;
				}
				InterlockedIncrement(&rec->readers);
				if (!InterlockedCompareExchange(&rec->active, 1, 1) || rec->version != v) {
					InterlockedDecrement(&rec->readers);
					continue;
				}
				view.rec = rec;
				view.version = (uint32_t)v;
				view.fmt = rec->fmt;
				view.slot = rec->slot;
				view.base_flags = rec->base_flags;
				view.written = rec->written;
				view.silence_gain = rec->silence_gain;
				view.client = rec->client;
				MemoryBarrier();
				if (!InterlockedCompareExchange(&rec->active, 1, 1) || rec->version != v) {
					InterlockedDecrement(&rec->readers);
					continue;
				}
				have = true;
			}
			if (!saw_odd) break;
		}
	} __except (EXCEPTION_EXECUTE_HANDLER) {
		have = false;
	}

	bool prepared = false;
	uint64_t base = 0;
	float new_gain = 0.0f;
	if (have) {
		__try {
			const LONG valid = InterlockedExchange(&view.rec->pending_valid, 0);
			BYTE *data = view.rec->pending_data;
			const uint32_t pending_frames = view.rec->pending_frames;
			if (valid && view.slot >= 0 && view.slot < (LONG)kMaxSoundStreams && frames > 0
					&& frames <= pending_frames && view.fmt.kind != kNone) {
				const uint32_t command = *(volatile uint32_t *)&g_block->command;
				const uint64_t heartbeat = *(volatile uint64_t *)&g_block->heartbeat_ms;
				const uint64_t now = GetTickCount64();
				const bool fresh = heartbeat != 0 && now >= heartbeat
						&& (now - heartbeat) < kHeartbeatFreshMs;
				const bool want = command == 1 && fresh && !(view.base_flags & kStreamGuessed);
				const bool game_silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
				base = view.written;
				capture_frames(&g_block->streams[view.slot], view.fmt, game_silent ? nullptr : data,
						frames, game_silent, base);
				new_gain = apply_silence(view.fmt, view.base_flags, data, frames, want, game_silent,
						view.silence_gain);
				prepared = true;
			}
		} __except (EXCEPTION_EXECUTE_HANDLER) {
			prepared = false;
		}
	}

	const HRESULT hr = g_active_release_buffer(self, frames, flags);
	if (have) {
		if (prepared && SUCCEEDED(hr)) {
			__try {
				publish_frames(&view, frames, base, new_gain);
			} __except (EXCEPTION_EXECUTE_HANDLER) {
			}
		}
		InterlockedDecrement(&view.rec->readers);
	}
	return hr;
}

ULONG WINAPI hook_ReleaseClient(void *self) {
	return handle_release(self, g_active_release_client);
}

ULONG WINAPI hook_ReleaseUnk(void *self) {
	return handle_release(self, g_active_release_unk);
}

ULONG WINAPI hook_ReleaseRender(void *self) {
	return handle_release(self, g_active_release_render);
}

struct Probe {
	void *initialize = nullptr;
	void *initialize_shared = nullptr;
	void *start = nullptr;
	void *stop = nullptr;
	void *reset = nullptr;
	void *release_client = nullptr;
	void *release_unk = nullptr;
	void *get_service = nullptr;
	void *get_buffer = nullptr;
	void *release_buffer = nullptr;
	GetMixFormatFn get_mix_format = nullptr;
	GetCurrentPaddingFn get_current_padding = nullptr;
	ReleaseFn raw_release_client = nullptr;
	ReleaseFn raw_release_unk = nullptr;
	ReleaseFn raw_release_render = nullptr;
	ptrdiff_t client_unk_delta = 0;
	StreamFormat mix_format = {};
	bool mix_valid = false;
};

bool probe_device(IMMDevice *device, Probe *out) {
	IAudioClient *client = nullptr;
	HRESULT hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void **)&client);
	if (FAILED(hr) || !client) return false;

	IAudioClient3 *client3 = nullptr;
	client->QueryInterface(__uuidof(IAudioClient3), (void **)&client3);
	IUnknown *unk = nullptr;
	client->QueryInterface(IID_IUnknown, (void **)&unk);
	if (unk) out->client_unk_delta = (uint8_t *)unk - (uint8_t *)client;

	void **vt = *(void ***)client;
	out->initialize = vt[3];
	out->release_client = vt[2];
	out->start = vt[10];
	out->stop = vt[11];
	out->reset = vt[12];
	out->get_service = vt[14];
	out->get_mix_format = (GetMixFormatFn)vt[8];
	out->get_current_padding = (GetCurrentPaddingFn)vt[6];
	out->raw_release_client = (ReleaseFn)vt[2];
	if (client3) {
		void **vt3 = *(void ***)client3;
		out->initialize_shared = vt3[20];
	}
	if (unk) {
		void **uvt = *(void ***)unk;
		out->release_unk = uvt[2];
		out->raw_release_unk = (ReleaseFn)uvt[2];
	} else {
		out->release_unk = out->release_client;
		out->raw_release_unk = out->raw_release_client;
	}

	WAVEFORMATEX *mix = nullptr;
	if (SUCCEEDED(out->get_mix_format(client, &mix)) && mix) {
		if (parse_format(mix, &out->mix_format)) out->mix_valid = true;
		CoTaskMemFree(mix);
	}

	WAVEFORMATEX pcm = {};
	pcm.wFormatTag = WAVE_FORMAT_PCM;
	pcm.nChannels = 2;
	pcm.nSamplesPerSec = 48000;
	pcm.wBitsPerSample = 16;
	pcm.nBlockAlign = 4;
	pcm.nAvgBytesPerSec = 48000 * 4;
	hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 100000, 0, &pcm,
			nullptr);
	if (FAILED(hr)) {
		WAVEFORMATEX *mix2 = nullptr;
		if (SUCCEEDED(out->get_mix_format(client, &mix2)) && mix2) {
			hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 100000, 0,
					mix2, nullptr);
			CoTaskMemFree(mix2);
		}
	}
	if (SUCCEEDED(hr)) {
		IAudioRenderClient *render = nullptr;
		hr = client->GetService(__uuidof(IAudioRenderClient), (void **)&render);
		if (SUCCEEDED(hr) && render) {
			void **rvt = *(void ***)render;
			out->get_buffer = rvt[3];
			out->release_buffer = rvt[4];
			out->raw_release_render = (ReleaseFn)rvt[2];
			((ReleaseFn)rvt[2])(render);
		}
		client->Stop();
		client->Reset();
	}

	if (unk) ((ReleaseFn)out->raw_release_unk)(unk);
	if (client3) client3->Release();
	((ReleaseFn)out->raw_release_client)(client);
	return out->initialize && out->start && out->stop && out->reset && out->release_client
			&& out->get_service && out->get_buffer && out->release_buffer && out->release_unk;
}

bool probe_com(Probe *out) {
	HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	if (FAILED(hr) && hr != RPC_E_CHANGED_MODE) return false;

	IMMDeviceEnumerator *enumerator = nullptr;
	hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
			__uuidof(IMMDeviceEnumerator), (void **)&enumerator);
	if (FAILED(hr) || !enumerator) return false;

	IMMDevice *default_device = nullptr;
	if (SUCCEEDED(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &default_device)) && default_device) {
		const bool ok = probe_device(default_device, out);
		default_device->Release();
		if (ok) {
			enumerator->Release();
			return true;
		}
	}

	IMMDeviceCollection *collection = nullptr;
	if (SUCCEEDED(enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &collection)) && collection) {
		UINT count = 0;
		collection->GetCount(&count);
		for (UINT i = 0; i < count; ++i) {
			IMMDevice *device = nullptr;
			if (FAILED(collection->Item(i, &device)) || !device) continue;
			const bool ok = probe_device(device, out);
			device->Release();
			if (ok) {
				collection->Release();
				enumerator->Release();
				return true;
			}
		}
		collection->Release();
	}
	enumerator->Release();
	return false;
}

bool add_hook(void *target, void *detour, void **original) {
	if (!target || !detour) return false;
	return MH_CreateHook(target, detour, original) == MH_OK;
}

bool install_hooks(const Probe &probe) {
	const MH_STATUS status = MH_Initialize();
	if (status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED) return false;

	bool all = true;
	all &= add_hook(probe.initialize, (void *)&hook_Initialize, (void **)&g_active_initialize);
	if (probe.initialize_shared)
		all &= add_hook(probe.initialize_shared, (void *)&hook_InitializeShared,
				(void **)&g_active_initialize_shared);
	all &= add_hook(probe.start, (void *)&hook_Start, (void **)&g_active_start);
	all &= add_hook(probe.stop, (void *)&hook_Stop, (void **)&g_active_stop);
	all &= add_hook(probe.reset, (void *)&hook_Reset, (void **)&g_active_reset);
	all &= add_hook(probe.get_service, (void *)&hook_GetService, (void **)&g_active_get_service);
	all &= add_hook(probe.get_buffer, (void *)&hook_GetBuffer, (void **)&g_active_get_buffer);
	all &= add_hook(probe.release_buffer, (void *)&hook_ReleaseBuffer, (void **)&g_active_release_buffer);
	all &= add_hook(probe.release_unk, (void *)&hook_ReleaseUnk, (void **)&g_active_release_unk);
	if (probe.release_client && probe.release_client != probe.release_unk) {
		if (!add_hook(probe.release_client, (void *)&hook_ReleaseClient, (void **)&g_active_release_client)) {
			g_active_release_client = g_active_release_unk;
			all = false;
		}
	} else {
		g_active_release_client = g_active_release_unk;
	}
	if (probe.raw_release_render) {
		if (probe.raw_release_render == probe.release_unk)
			g_active_release_render = g_active_release_unk;
		else if (probe.raw_release_render == probe.release_client)
			g_active_release_render = g_active_release_client;
		else
			add_hook(probe.raw_release_render, (void *)&hook_ReleaseRender,
					(void **)&g_active_release_render);
	}

	if (MH_EnableHook(MH_ALL_HOOKS) != MH_OK) all = false;
	return all;
}

DWORD WINAPI start_thread(void *) {
	Probe probe = {};
	const HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	const bool probed = probe_com(&probe);
	if (probed) {
		g_client_unk_delta = probe.client_unk_delta;
		g_raw_get_mix_format = probe.get_mix_format;
		g_raw_get_current_padding = probe.get_current_padding;
		g_probe_mix_format = probe.mix_format;
		g_probe_mix_valid = probe.mix_valid;
		discover_process_mix_formats();
		if (install_hooks(probe))
			log_line("sound hook ready");
		else
			log_line("sound hook: could not install every audio hook");
	} else {
		log_line("sound hook: no audio endpoint could be probed");
	}
	if (SUCCEEDED(com)) CoUninitialize();
	if (g_block) {
		MemoryBarrier();
		InterlockedExchange((volatile LONG *)&g_block->magic, (LONG)kSoundMagic);
	}
	return 0;
}

} // namespace

extern "C" __declspec(dllexport) const char *xrcade_sound_hook_version() {
	return XRCADE_SOUND_HOOK_VERSION;
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
	if (reason != DLL_PROCESS_ATTACH) return TRUE;
	DisableThreadLibraryCalls(module);
	HMODULE pinned;
	GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
			(LPCWSTR)&xrcade_sound_hook_version, &pinned);
	InitializeCriticalSection(&g_log_lock);
	g_log_lock_ready = true;
	InitializeCriticalSection(&g_table_lock);

	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-sound-%lu", GetCurrentProcessId());
	g_mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(SoundBlock),
			name);
	if (!g_mapping) return TRUE;
	g_block = (SoundBlock *)MapViewOfFile(g_mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(SoundBlock));
	if (!g_block) {
		CloseHandle(g_mapping);
		g_mapping = nullptr;
		return TRUE;
	}
	ZeroMemory(g_block, sizeof(SoundBlock));
	g_block->version = kSoundVersion;
	g_block->size = sizeof(SoundBlock);
	g_block->command = 0;
	g_block->heartbeat_ms = 0;
	MemoryBarrier();

	HANDLE thread = CreateThread(nullptr, 0, start_thread, nullptr, 0, nullptr);
	if (thread) CloseHandle(thread);
	return TRUE;
}
