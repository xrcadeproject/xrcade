// Test program for the XRCade sound hook. Plays a known multi-channel test signal on a virtual
// render endpoint, or captures process loopback, or opens streams quickly for stress tests.
// Commands on stdin while playing: q, silent on|off, reinit <format> <channels> <rate>.
#include <initguid.h>
#include <windows.h>

#define DIRECTSOUND_VERSION 0x0800
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <mmdeviceapi.h>
#include <functiondiscoverykeys_devpkey.h>
#include <propvarutil.h>
#include <ksmedia.h>
#include <mmreg.h>
#include <mmsystem.h>
#include <mmddk.h>
#include <mmreg.h>
#include <mmsystem.h>
#include <mmeapi.h>
#include <DSound.h>
#include <objbase.h>
#include <propkey.h>

#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <iostream>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

namespace {

constexpr double kPi = 3.14159265358979323846;
constexpr double kPeak = 0.02;

enum Kind : int {
	kPcm16 = 0,
	kPcm24 = 1,
	kPcm24In32 = 2,
	kPcm32 = 3,
	kFloat32 = 4,
};

struct Fmt {
	int kind = kPcm16;
	int channels = 2;
	int rate = 48000;
};

std::atomic<bool> g_quit{ false };
std::atomic<bool> g_silent{ false };
std::mutex g_command_lock;
bool g_reinit_pending = false;
Fmt g_reinit_format;

const char *kind_name(int kind) {
	switch (kind) {
	case kPcm16: return "pcm16";
	case kPcm24: return "pcm24";
	case kPcm24In32: return "pcm24in32";
	case kPcm32: return "pcm32";
	case kFloat32: return "float32";
	default: return "unknown";
	}
}

int kind_from_name(const char *name) {
	if (!_stricmp(name, "pcm16")) return kPcm16;
	if (!_stricmp(name, "pcm24")) return kPcm24;
	if (!_stricmp(name, "pcm24in32")) return kPcm24In32;
	if (!_stricmp(name, "pcm32")) return kPcm32;
	if (!_stricmp(name, "float32")) return kFloat32;
	return -1;
}

int bytes_per_sample(int kind) {
	switch (kind) {
	case kPcm16: return 2;
	case kPcm24: return 3;
	default: return 4;
	}
}

uint32_t channel_mask_for(int channels) {
	switch (channels) {
	case 1: return 0x4;
	case 2: return 0x3;
	case 3: return 0x7;
	case 4: return 0x33;
	case 5: return 0x37;
	case 6: return 0x3F;
	case 7: return 0x13F;
	case 8: return 0x63F;
	default: return 0x3;
	}
}

WAVEFORMATEXTENSIBLE make_wave_format(const Fmt &f) {
	WAVEFORMATEXTENSIBLE w = {};
	w.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
	w.Format.nChannels = (WORD)f.channels;
	w.Format.nSamplesPerSec = (DWORD)f.rate;
	w.Format.wBitsPerSample = (WORD)(bytes_per_sample(f.kind) * 8);
	w.Format.nBlockAlign = (WORD)(f.channels * bytes_per_sample(f.kind));
	w.Format.nAvgBytesPerSec = (DWORD)(f.rate * w.Format.nBlockAlign);
	w.Format.cbSize = (WORD)(sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX));
	w.Samples.wValidBitsPerSample = (WORD)(f.kind == kPcm24In32 ? 24 : w.Format.wBitsPerSample);
	w.dwChannelMask = channel_mask_for(f.channels);
	w.SubFormat = f.kind == kFloat32 ? KSDATAFORMAT_SUBTYPE_IEEE_FLOAT : KSDATAFORMAT_SUBTYPE_PCM;
	return w;
}

bool fmt_from_wave(const WAVEFORMATEX *wf, Fmt *out) {
	if (!wf || !out) return false;
	if (wf->nChannels < 1 || wf->nChannels > 8) return false;
	bool ieee = wf->wFormatTag == WAVE_FORMAT_IEEE_FLOAT;
	WORD valid = wf->wBitsPerSample;
	if (wf->wFormatTag == WAVE_FORMAT_EXTENSIBLE && wf->cbSize >= 22) {
		const auto *ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE *>(wf);
		ieee = IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
		if (!ieee && !IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_PCM)) return false;
		if (ext->Samples.wValidBitsPerSample) valid = ext->Samples.wValidBitsPerSample;
	} else if (wf->wFormatTag != WAVE_FORMAT_PCM && !ieee) {
		return false;
	}
	out->channels = wf->nChannels;
	out->rate = (int)wf->nSamplesPerSec;
	if (ieee && wf->wBitsPerSample == 32)
		out->kind = kFloat32;
	else if (!ieee && wf->wBitsPerSample == 16 && valid == 16)
		out->kind = kPcm16;
	else if (!ieee && wf->wBitsPerSample == 24 && valid == 24)
		out->kind = kPcm24;
	else if (!ieee && wf->wBitsPerSample == 32 && valid == 24)
		out->kind = kPcm24In32;
	else if (!ieee && wf->wBitsPerSample == 32 && valid == 32)
		out->kind = kPcm32;
	else
		return false;
	return true;
}

inline int32_t clamp_i32(double v, int32_t lo, int32_t hi) {
	if (v <= (double)lo) return lo;
	if (v >= (double)hi) return hi;
	return (int32_t)(v >= 0 ? v + 0.5 : v - 0.5);
}

inline void encode_sample(BYTE *p, float v, int kind) {
	switch (kind) {
	case kPcm16: {
		int16_t s = (int16_t)clamp_i32((double)v * 32768.0, -32768, 32767);
		memcpy(p, &s, sizeof(s));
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
		int32_t s = clamp_i32((double)v * 8388608.0, -8388608, 8388607) << 8;
		memcpy(p, &s, sizeof(s));
		break;
	}
	case kPcm32: {
		int32_t s = clamp_i32((double)v * 2147483648.0, INT32_MIN, INT32_MAX);
		memcpy(p, &s, sizeof(s));
		break;
	}
	case kFloat32:
		memcpy(p, &v, sizeof(v));
		break;
	default: break;
	}
}

float sample_value(uint64_t frame, int channel, int rate, double tone_base) {
	const double freq = tone_base + 100.0 * channel;
	const double phase = 2.0 * kPi * freq * (double)frame / (double)rate;
	return (float)(kPeak * sin(phase));
}

void write_signal(BYTE *buffer, const Fmt &f, uint64_t start_frame, uint32_t frames, double tone_base) {
	const int bytes = bytes_per_sample(f.kind);
	const int block = bytes * f.channels;
	for (uint32_t i = 0; i < frames; ++i) {
		BYTE *frame = buffer + (size_t)i * block;
		for (int ch = 0; ch < f.channels; ++ch)
			encode_sample(frame + (size_t)ch * bytes, sample_value(start_frame + i, ch, f.rate, tone_base),
					f.kind);
	}
}

std::string wide_to_utf8(const std::wstring &text) {
	if (text.empty()) return {};
	int size = WideCharToMultiByte(CP_UTF8, 0, text.data(), (int)text.size(), nullptr, 0, nullptr, nullptr);
	std::string out((size_t)size, '\0');
	WideCharToMultiByte(CP_UTF8, 0, text.data(), (int)text.size(), out.data(), size, nullptr, nullptr);
	return out;
}

bool is_virtual_name(const std::wstring &name) {
	return name.find(L"VB-Audio") != std::wstring::npos || name.find(L"CABLE") != std::wstring::npos
			|| name.find(L"Virtual") != std::wstring::npos || name.find(L"Hi-Fi Cable") != std::wstring::npos
			|| name.find(L"Voicemeeter") != std::wstring::npos;
}

struct DeviceEntry {
	int index = 0;
	bool virtual_device = false;
	bool is_default = false;
	std::wstring name;
	std::wstring id;
};

std::vector<DeviceEntry> list_render_devices(std::wstring *default_id) {
	std::vector<DeviceEntry> result;
	IMMDeviceEnumerator *enumerator = nullptr;
	HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
			__uuidof(IMMDeviceEnumerator), (void **)&enumerator);
	if (FAILED(hr) || !enumerator) return result;
	std::wstring def;
	IMMDevice *default_device = nullptr;
	if (SUCCEEDED(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &default_device)) && default_device) {
		LPWSTR id = nullptr;
		if (SUCCEEDED(default_device->GetId(&id)) && id) {
			def = id;
			CoTaskMemFree(id);
		}
		default_device->Release();
	}
	if (default_id) *default_id = def;
	IMMDeviceCollection *collection = nullptr;
	if (SUCCEEDED(enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &collection)) && collection) {
		UINT count = 0;
		collection->GetCount(&count);
		for (UINT i = 0; i < count; ++i) {
			IMMDevice *device = nullptr;
			if (FAILED(collection->Item(i, &device)) || !device) continue;
			DeviceEntry entry;
			IPropertyStore *store = nullptr;
			if (SUCCEEDED(device->OpenPropertyStore(STGM_READ, &store)) && store) {
				PROPVARIANT value;
				PropVariantInit(&value);
				if (SUCCEEDED(store->GetValue(PKEY_Device_FriendlyName, &value)) && value.vt == VT_LPWSTR
						&& value.pwszVal)
					entry.name = value.pwszVal;
				PropVariantClear(&value);
				store->Release();
			}
			LPWSTR id = nullptr;
			if (SUCCEEDED(device->GetId(&id)) && id) {
				entry.id = id;
				CoTaskMemFree(id);
			}
			entry.index = (int)result.size();
			entry.is_default = !def.empty() && entry.id == def;
			entry.virtual_device = is_virtual_name(entry.name);
			result.push_back(entry);
			device->Release();
		}
		collection->Release();
	}
	enumerator->Release();
	return result;
}

IMMDevice *open_device(const DeviceEntry &entry) {
	IMMDeviceEnumerator *enumerator = nullptr;
	HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
			__uuidof(IMMDeviceEnumerator), (void **)&enumerator);
	if (FAILED(hr) || !enumerator) return nullptr;
	IMMDevice *device = nullptr;
	if (SUCCEEDED(enumerator->GetDevice(entry.id.c_str(), &device)) && device) {
		enumerator->Release();
		return device;
	}
	enumerator->Release();
	return nullptr;
}

void start_stdin_thread(bool quit_on_eof = true) {
	std::thread([quit_on_eof] {
		std::string line;
		while (std::getline(std::cin, line)) {
			if (line == "q" || line == "quit") {
				g_quit = true;
				break;
			}
			if (line == "silent on") {
				g_silent = true;
				continue;
			}
			if (line == "silent off") {
				g_silent = false;
				continue;
			}
			if (line.rfind("reinit ", 0) == 0) {
				char format[32] = {};
				int ch = 0, rate = 0;
				if (sscanf_s(line.c_str() + 7, "%31s %d %d", format, (unsigned)sizeof(format), &ch, &rate) == 3) {
					const int kind = kind_from_name(format);
					if (kind >= 0 && ch >= 1 && ch <= 8 && rate >= 1000) {
						std::lock_guard lock(g_command_lock);
						g_reinit_format = { kind, ch, rate };
						g_reinit_pending = true;
					}
				}
				continue;
			}
		}
		if (quit_on_eof) g_quit = true;
	}).detach();
}

void print_ready(const Fmt &f, int mode) {
	const char *mode_name = mode == 0 ? "shared" : (mode == 1 ? "exclusive" : "client3");
	printf("ready mode=%s format=%s channels=%d rate=%d\n", mode_name, kind_name(f.kind), f.channels, f.rate);
	fflush(stdout);
}

struct Options {
	int device = -1;
	int mode = 0; // 0 shared, 1 exclusive, 2 client3
	int kind = kPcm16;
	int channels = 2;
	int rate = 48000;
	int duration_ms = 0;
	int open_count = 1000;
	double tone_base = 300.0;
	bool log_release = false;
	bool silent = false;
	bool allow_nonvirtual = false;
	bool mix_format = false;
	bool wait_go = false;
	std::string device_name;
	std::string out_path;
	int pid = 0;
};

bool parse_args(int argc, char **argv, Options *o) {
	for (int i = 2; i < argc; ++i) {
		std::string a = argv[i];
		auto next = [&]() -> const char * { return i + 1 < argc ? argv[++i] : ""; };
		if (a == "--device") o->device = atoi(next());
		else if (a == "--device-name") o->device_name = next();
		else if (a == "--mode") {
			std::string m = next();
			if (m == "shared") o->mode = 0;
			else if (m == "exclusive") o->mode = 1;
			else if (m == "client3") o->mode = 2;
			else return false;
		} else if (a == "--format") {
			std::string f = next();
			if (f == "mix") o->mix_format = true;
			else {
				o->kind = kind_from_name(f.c_str());
				if (o->kind < 0) return false;
			}
		} else if (a == "--channels") o->channels = atoi(next());
		else if (a == "--rate") o->rate = atoi(next());
		else if (a == "--duration-ms") o->duration_ms = atoi(next());
		else if (a == "--opens") o->open_count = atoi(next());
		else if (a == "--tone-base") o->tone_base = atof(next());
		else if (a == "--log-release") o->log_release = true;
		else if (a == "--silent") o->silent = true;
		else if (a == "--allow-nonvirtual") o->allow_nonvirtual = true;
		else if (a == "--wait-go") o->wait_go = true;
		else if (a == "--out") o->out_path = next();
		else if (a == "--pid") o->pid = atoi(next());
		else return false;
	}
	return true;
}

bool wait_for_go() {
	printf("waiting\n");
	fflush(stdout);
	std::string line;
	while (std::getline(std::cin, line)) {
		if (line == "q" || line == "quit") return false;
		if (line == "go") return true;
	}
	return false;
}

bool select_device(const Options &o, DeviceEntry *out) {
	auto devices = list_render_devices(nullptr);
	if (o.device < 0 || o.device >= (int)devices.size()) return false;
	*out = devices[(size_t)o.device];
	if (!o.allow_nonvirtual && (!out->virtual_device || out->is_default)) return false;
	return true;
}

HRESULT initialize_wasapi(IAudioClient *client, IAudioClient3 *client3, int mode, WAVEFORMATEX *format,
		DWORD shared_flags, REFERENCE_TIME buffer_duration) {
	if (mode == 2 && client3) {
		UINT32 default_period = 0, fundamental = 0, minimum = 0, maximum = 0;
		HRESULT hr = client3->GetSharedModeEnginePeriod(format, &default_period, &fundamental, &minimum,
				&maximum);
		if (FAILED(hr)) return hr;
		return client3->InitializeSharedAudioStream(0, default_period, format, nullptr);
	}
	if (mode == 1)
		return client->Initialize(AUDCLNT_SHAREMODE_EXCLUSIVE, 0, buffer_duration, 0, format, nullptr);
	return client->Initialize(AUDCLNT_SHAREMODE_SHARED, shared_flags, buffer_duration, 0, format, nullptr);
}

int run_play(const Options &o) {
	if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) {
		printf("error com\n");
		fflush(stdout);
		return 2;
	}
	DeviceEntry entry;
	if (!select_device(o, &entry)) {
		CoUninitialize();
		printf("error device\n");
		fflush(stdout);
		return 2;
	}
	if (o.wait_go && !wait_for_go()) {
		CoUninitialize();
		return 0;
	}
	IMMDevice *device = open_device(entry);
	if (!device) {
		printf("error open_device\n");
		CoUninitialize();
		return 2;
	}
	IAudioClient *client = nullptr;
	HRESULT hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void **)&client);
	IAudioClient3 *client3 = nullptr;
	if (SUCCEEDED(hr) && client) client->QueryInterface(__uuidof(IAudioClient3), (void **)&client3);
	if (FAILED(hr) || !client) {
		printf("error activate 0x%08lx\n", (unsigned long)hr);
		if (device) device->Release();
		CoUninitialize();
		return 2;
	}

	Fmt fmt{ o.kind, o.channels, o.rate };
	WAVEFORMATEXTENSIBLE wave = {};
	if (o.mode == 2 || o.mix_format) {
		WAVEFORMATEX *mix = nullptr;
		hr = client->GetMixFormat(&mix);
		if (FAILED(hr) || !mix) {
			printf("error mixformat 0x%08lx\n", (unsigned long)hr);
			if (client3) client3->Release();
			client->Release();
			device->Release();
			CoUninitialize();
			return 2;
		}
		memset(&wave, 0, sizeof(wave));
		memcpy(&wave, mix, sizeof(WAVEFORMATEX));
		if (mix->wFormatTag == WAVE_FORMAT_EXTENSIBLE && mix->cbSize >= 22)
			memcpy(&wave, mix, sizeof(WAVEFORMATEXTENSIBLE));
		if (!fmt_from_wave(mix, &fmt)) {
			CoTaskMemFree(mix);
			printf("error mixformat kind\n");
			if (client3) client3->Release();
			client->Release();
			device->Release();
			CoUninitialize();
			return 2;
		}
		CoTaskMemFree(mix);
	} else {
		wave = make_wave_format(fmt);
	}

	const DWORD shared_flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM;
	hr = initialize_wasapi(client, client3, o.mode, &wave.Format, shared_flags, 200000);
	if (FAILED(hr) && o.mode == 1)
		hr = initialize_wasapi(client, client3, o.mode, &wave.Format, shared_flags, 1000000);
	if (FAILED(hr)) {
		printf("error init 0x%08lx\n", (unsigned long)hr);
		if (client3) client3->Release();
		client->Release();
		device->Release();
		CoUninitialize();
		return 3;
	}
	UINT32 buffer_frames = 0;
	hr = client->GetBufferSize(&buffer_frames);
	IAudioRenderClient *render = nullptr;
	if (SUCCEEDED(hr)) hr = client->GetService(__uuidof(IAudioRenderClient), (void **)&render);
	if (FAILED(hr) || !render || buffer_frames == 0) {
		printf("error service 0x%08lx\n", (unsigned long)hr);
		if (render) render->Release();
		if (client3) client3->Release();
		client->Release();
		device->Release();
		CoUninitialize();
		return 3;
	}
	hr = client->Start();
	if (FAILED(hr)) {
		printf("error start 0x%08lx\n", (unsigned long)hr);
		render->Release();
		if (client3) client3->Release();
		client->Release();
		device->Release();
		CoUninitialize();
		return 3;
	}

	g_silent = o.silent;
	start_stdin_thread(o.duration_ms <= 0);
	print_ready(fmt, o.mode);

	uint64_t frame_index = 0;
	int exit_code = 0;
	const auto started = std::chrono::steady_clock::now();
	uint32_t block_frames = (uint32_t)(fmt.rate / 100);
	if (block_frames < 32) block_frames = 32;
	if (block_frames > buffer_frames) block_frames = buffer_frames;
	if (block_frames > 4096) block_frames = 4096;
	std::vector<BYTE> scratch;

	while (!g_quit) {
		bool reinit = false;
		Fmt new_fmt = fmt;
		{
			std::lock_guard lock(g_command_lock);
			if (g_reinit_pending) {
				reinit = true;
				new_fmt = g_reinit_format;
				g_reinit_pending = false;
			}
		}
		if (reinit) {
			client->Stop();
			client->Reset();
			render->Release();
			render = nullptr;
			if (client3) {
				client3->Release();
				client3 = nullptr;
			}
			client->Release();
			client = nullptr;
			fmt = new_fmt;
			wave = make_wave_format(fmt);
			hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void **)&client);
			if (SUCCEEDED(hr) && client)
				client->QueryInterface(__uuidof(IAudioClient3), (void **)&client3);
			if (FAILED(hr) || !client) {
				printf("error reinit 0x%08lx\n", (unsigned long)hr);
				fflush(stdout);
				exit_code = 4;
				break;
			}
			hr = initialize_wasapi(client, client3, o.mode, &wave.Format, shared_flags, 200000);
			if (FAILED(hr) && o.mode == 1)
				hr = initialize_wasapi(client, client3, o.mode, &wave.Format, shared_flags, 1000000);
			if (FAILED(hr)) {
				printf("error reinit 0x%08lx\n", (unsigned long)hr);
				fflush(stdout);
				exit_code = 4;
				break;
			}
			hr = client->GetBufferSize(&buffer_frames);
			if (SUCCEEDED(hr))
				hr = client->GetService(__uuidof(IAudioRenderClient), (void **)&render);
			if (FAILED(hr) || !render || buffer_frames == 0) {
				printf("error reinit service 0x%08lx\n", (unsigned long)hr);
				fflush(stdout);
				exit_code = 4;
				break;
			}
			frame_index = 0;
			block_frames = (uint32_t)(fmt.rate / 100);
			if (block_frames < 32) block_frames = 32;
			if (block_frames > buffer_frames) block_frames = buffer_frames;
			if (block_frames > 4096) block_frames = 4096;
			hr = client->Start();
			if (FAILED(hr)) {
				exit_code = 4;
				break;
			}
			printf("reinit format=%s channels=%d rate=%d\n", kind_name(fmt.kind), fmt.channels, fmt.rate);
			fflush(stdout);
			continue;
		}
		UINT32 padding = 0;
		hr = client->GetCurrentPadding(&padding);
		if (FAILED(hr)) {
			exit_code = 5;
			break;
		}
		const UINT32 available = padding < buffer_frames ? buffer_frames - padding : 0;
		if (available == 0) {
			Sleep(1);
			continue;
		}
		const UINT32 frames = available < block_frames ? available : block_frames;
		BYTE *data = nullptr;
		hr = render->GetBuffer(frames, &data);
		if (FAILED(hr) || !data) {
			if (hr == AUDCLNT_S_BUFFER_EMPTY) {
				Sleep(1);
				continue;
			}
			exit_code = 5;
			break;
		}
		const bool silent = g_silent.load();
		const size_t bytes = (size_t)frames * wave.Format.nBlockAlign;
		if (silent)
			memset(data, 0x55, bytes);
		else
			write_signal(data, fmt, frame_index, frames, o.tone_base);
		const DWORD flags = silent ? AUDCLNT_BUFFERFLAGS_SILENT : 0;
		hr = render->ReleaseBuffer(frames, flags);
		if (FAILED(hr)) {
			exit_code = 5;
			break;
		}
		frame_index += frames;
		if (o.log_release) {
			LARGE_INTEGER qpc;
			QueryPerformanceCounter(&qpc);
			printf("rb %llu %lld\n", (unsigned long long)frame_index, (long long)qpc.QuadPart);
			fflush(stdout);
		}
		if (o.duration_ms > 0) {
			const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
					std::chrono::steady_clock::now() - started).count();
			if (elapsed >= o.duration_ms) break;
		}
	}
	client->Stop();
	client->Reset();
	render->Release();
	if (client3) client3->Release();
	client->Release();
	device->Release();
	CoUninitialize();
	return exit_code;
}

int run_open_many(const Options &o) {
	if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) {
		printf("error com\n");
		fflush(stdout);
		return 2;
	}
	DeviceEntry entry;
	if (!select_device(o, &entry)) {
		CoUninitialize();
		printf("error device\n");
		fflush(stdout);
		return 2;
	}
	if (o.wait_go && !wait_for_go()) {
		CoUninitialize();
		return 0;
	}
	IMMDevice *device = open_device(entry);
	if (!device) {
		CoUninitialize();
		return 2;
	}
	const Fmt fmt{ kPcm16, 2, 48000 };
	WAVEFORMATEXTENSIBLE wave = make_wave_format(fmt);
	const auto started = std::chrono::steady_clock::now();
	const int count = o.open_count > 0 ? o.open_count : 1000;
	for (int i = 0; i < count; ++i) {
		IAudioClient *client = nullptr;
		HRESULT hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void **)&client);
		if (FAILED(hr) || !client) {
			printf("error activate %d 0x%08lx\n", i, (unsigned long)hr);
			device->Release();
			CoUninitialize();
			return 3;
		}
		hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 100000, 0,
				&wave.Format, nullptr);
		IAudioRenderClient *render = nullptr;
		if (SUCCEEDED(hr)) hr = client->GetService(__uuidof(IAudioRenderClient), (void **)&render);
		if (SUCCEEDED(hr)) hr = client->Start();
		if (FAILED(hr) || !render) {
			printf("error open %d 0x%08lx\n", i, (unsigned long)hr);
			if (render) render->Release();
			client->Release();
			device->Release();
			CoUninitialize();
			return 4;
		}
		UINT32 buffer_frames = 0;
		client->GetBufferSize(&buffer_frames);
		for (int b = 0; b < 2; ++b) {
			UINT32 padding = 0;
			client->GetCurrentPadding(&padding);
			UINT32 available = padding < buffer_frames ? buffer_frames - padding : 0;
			UINT32 frames = available < 256 ? available : 256;
			if (frames == 0) continue;
			BYTE *data = nullptr;
			if (SUCCEEDED(render->GetBuffer(frames, &data)) && data)
				render->ReleaseBuffer(frames, 0);
		}
		client->Stop();
		render->Release();
		client->Release();
	}
	const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
			std::chrono::steady_clock::now() - started).count();
	printf("openmany done=%d ms=%lld\n", count, (long long)elapsed);
	fflush(stdout);
	// Leave one final live stream so the harness can see the last serial and that only one slot is used.
	IAudioClient *client = nullptr;
	HRESULT hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void **)&client);
	IAudioRenderClient *render = nullptr;
	if (SUCCEEDED(hr) && client) {
		hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 100000, 0,
				&wave.Format, nullptr);
		if (SUCCEEDED(hr)) hr = client->GetService(__uuidof(IAudioRenderClient), (void **)&render);
		if (SUCCEEDED(hr)) hr = client->Start();
	}
	if (FAILED(hr) || !render || !client) {
		printf("error final 0x%08lx\n", (unsigned long)hr);
		if (render) render->Release();
		if (client) client->Release();
		device->Release();
		CoUninitialize();
		return 5;
	}
	UINT32 buffer_frames = 0;
	client->GetBufferSize(&buffer_frames);
	uint64_t frame_index = 0;
	start_stdin_thread();
	print_ready(fmt, 0);
	while (!g_quit) {
		UINT32 padding = 0;
		client->GetCurrentPadding(&padding);
		UINT32 available = padding < buffer_frames ? buffer_frames - padding : 0;
		if (available == 0) {
			Sleep(1);
			continue;
		}
		UINT32 frames = available < 480 ? available : 480;
		BYTE *data = nullptr;
		if (SUCCEEDED(render->GetBuffer(frames, &data)) && data) {
			write_signal(data, fmt, frame_index, frames, o.tone_base);
			render->ReleaseBuffer(frames, 0);
			frame_index += frames;
		} else {
			Sleep(1);
		}
	}
	client->Stop();
	render->Release();
	client->Release();
	device->Release();
	CoUninitialize();
	return 0;
}

struct PlayStream {
	IAudioClient *client = nullptr;
	IAudioRenderClient *render = nullptr;
	Fmt fmt;
	UINT32 buffer_frames = 0;
	UINT32 block_frames = 0;
	uint64_t frame_index = 0;
	double tone_base = 300.0;
};

bool open_play_stream(IMMDevice *device, int kind, int channels, int rate, double tone_base, PlayStream *out) {
	const Fmt fmt{ kind, channels, rate };
	WAVEFORMATEXTENSIBLE wave = make_wave_format(fmt);
	HRESULT hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void **)&out->client);
	if (FAILED(hr) || !out->client) return false;
	hr = out->client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 200000, 0,
			&wave.Format, nullptr);
	if (FAILED(hr)) return false;
	if (FAILED(out->client->GetBufferSize(&out->buffer_frames)) || out->buffer_frames == 0) return false;
	hr = out->client->GetService(__uuidof(IAudioRenderClient), (void **)&out->render);
	if (FAILED(hr) || !out->render) return false;
	hr = out->client->Start();
	if (FAILED(hr)) return false;
	out->fmt = fmt;
	out->block_frames = (UINT32)(rate / 100);
	if (out->block_frames < 32) out->block_frames = 32;
	if (out->block_frames > out->buffer_frames) out->block_frames = out->buffer_frames;
	if (out->block_frames > 4096) out->block_frames = 4096;
	out->tone_base = tone_base;
	return true;
}

int run_two(const Options &o) {
	if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) {
		printf("error com\n");
		fflush(stdout);
		return 2;
	}
	DeviceEntry entry;
	if (!select_device(o, &entry)) {
		CoUninitialize();
		printf("error device\n");
		fflush(stdout);
		return 2;
	}
	if (o.wait_go && !wait_for_go()) {
		CoUninitialize();
		return 0;
	}
	IMMDevice *device = open_device(entry);
	if (!device) {
		CoUninitialize();
		return 2;
	}
	PlayStream streams[2];
	if (!open_play_stream(device, kFloat32, 2, 48000, 300.0, &streams[0])
			|| !open_play_stream(device, kPcm16, 2, 44100, 800.0, &streams[1])) {
		printf("error two init\n");
		fflush(stdout);
		for (auto &s : streams) {
			if (s.client) s.client->Stop();
			if (s.render) s.render->Release();
			if (s.client) s.client->Release();
		}
		device->Release();
		CoUninitialize();
		return 3;
	}
	start_stdin_thread();
	printf("ready mode=two streams=2\n");
	fflush(stdout);
	while (!g_quit) {
		bool worked = false;
		for (auto &s : streams) {
			UINT32 padding = 0;
			if (FAILED(s.client->GetCurrentPadding(&padding))) continue;
			const UINT32 available = padding < s.buffer_frames ? s.buffer_frames - padding : 0;
			if (available == 0) continue;
			const UINT32 frames = available < s.block_frames ? available : s.block_frames;
			BYTE *data = nullptr;
			if (FAILED(s.render->GetBuffer(frames, &data)) || !data) continue;
			write_signal(data, s.fmt, s.frame_index, frames, s.tone_base);
			if (FAILED(s.render->ReleaseBuffer(frames, 0))) continue;
			s.frame_index += frames;
			worked = true;
		}
		if (!worked) Sleep(1);
	}
	for (auto &s : streams) {
		s.client->Stop();
		s.client->Reset();
		s.render->Release();
		s.client->Release();
	}
	device->Release();
	CoUninitialize();
	return 0;
}

bool find_waveout_device(const std::string &name, UINT *out_id) {
	const UINT count = waveOutGetNumDevs();
	std::string needle = name;
	for (int pass = 0; pass < 2; ++pass) {
		for (UINT i = 0; i < count; ++i) {
			WAVEOUTCAPSW caps = {};
			if (waveOutGetDevCapsW(i, &caps, sizeof(caps)) != MMSYSERR_NOERROR) continue;
			std::wstring wname = caps.szPname;
			const std::string utf8 = wide_to_utf8(wname);
			if (pass == 0) {
				if (!needle.empty() && utf8.find(needle) == std::string::npos) continue;
				if (needle.empty() && !is_virtual_name(wname)) continue;
			} else {
				if (!is_virtual_name(wname)) continue;
			}
			*out_id = i;
			return true;
		}
	}
	return false;
}

int run_waveout(const Options &o) {
	UINT device_id = 0;
	if (!find_waveout_device(o.device_name, &device_id)) {
		printf("error waveout_device\n");
		fflush(stdout);
		return 2;
	}
	if (o.wait_go && !wait_for_go()) return 0;
	Fmt fmt{ kPcm16, 2, 48000 };
	WAVEFORMATEX wf = {};
	wf.wFormatTag = WAVE_FORMAT_PCM;
	wf.nChannels = 2;
	wf.nSamplesPerSec = (DWORD)fmt.rate;
	wf.wBitsPerSample = 16;
	wf.nBlockAlign = 4;
	wf.nAvgBytesPerSec = wf.nSamplesPerSec * 4;
	HWAVEOUT hwo = nullptr;
	MMRESULT mr = waveOutOpen(&hwo, device_id, &wf, 0, 0, CALLBACK_NULL);
	if (mr != MMSYSERR_NOERROR) {
		fmt.rate = 44100;
		wf.nSamplesPerSec = 44100;
		wf.nAvgBytesPerSec = 44100 * 4;
		mr = waveOutOpen(&hwo, device_id, &wf, 0, 0, CALLBACK_NULL);
	}
	if (mr != MMSYSERR_NOERROR || !hwo) {
		printf("error waveout_open %u\n", (unsigned)mr);
		fflush(stdout);
		return 3;
	}
	const uint32_t second_frames = (uint32_t)fmt.rate;
	const uint32_t chunk_frames = second_frames / 4;
	std::vector<BYTE> signal((size_t)second_frames * 4);
	write_signal(signal.data(), fmt, 0, second_frames, o.tone_base);
	WAVEHDR headers[4] = {};
	for (int i = 0; i < 4; ++i) {
		headers[i].lpData = (LPSTR)(signal.data() + (size_t)i * chunk_frames * 4);
		headers[i].dwBufferLength = chunk_frames * 4;
		waveOutPrepareHeader(hwo, &headers[i], sizeof(WAVEHDR));
		waveOutWrite(hwo, &headers[i], sizeof(WAVEHDR));
	}
	start_stdin_thread();
	print_ready(fmt, 0);
	while (!g_quit) {
		for (int i = 0; i < 4; ++i) {
			if (headers[i].dwFlags & WHDR_DONE) {
				headers[i].dwFlags &= ~WHDR_DONE;
				waveOutWrite(hwo, &headers[i], sizeof(WAVEHDR));
			}
		}
		Sleep(5);
	}
	waveOutReset(hwo);
	for (int i = 0; i < 4; ++i) waveOutUnprepareHeader(hwo, &headers[i], sizeof(WAVEHDR));
	waveOutClose(hwo);
	return 0;
}

struct DsDevice {
	GUID guid;
	std::string name;
};

BOOL CALLBACK ds_enum_callback(LPGUID guid, LPCWSTR description, LPCWSTR, LPVOID context) {
	auto *list = static_cast<std::vector<DsDevice> *>(context);
	if (!guid || !description) return TRUE;
	DsDevice d;
	d.guid = *guid;
	d.name = wide_to_utf8(description);
	list->push_back(d);
	return TRUE;
}

int run_dsound(const Options &o) {
	if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) return 2;
	std::vector<DsDevice> devices;
	DirectSoundEnumerateW(&ds_enum_callback, &devices);
	for (size_t i = 0; i < devices.size(); ++i)
		printf("dsound_device %zu name=%s\n", i, devices[i].name.c_str());
	fflush(stdout);
	const DsDevice *chosen = nullptr;
	for (const auto &d : devices) {
		if (!o.device_name.empty()) {
			if (d.name.find(o.device_name) != std::string::npos) {
				chosen = &d;
				break;
			}
		} else if (d.name.find("CABLE") != std::string::npos || d.name.find("VB-Audio") != std::string::npos) {
			chosen = &d;
			break;
		}
	}
	if (!chosen) {
		printf("error dsound_device\n");
		CoUninitialize();
		return 2;
	}
	if (o.wait_go && !wait_for_go()) {
		CoUninitialize();
		return 0;
	}
	IDirectSound8 *ds = nullptr;
	HRESULT hr = DirectSoundCreate8(&chosen->guid, &ds, nullptr);
	if (FAILED(hr) || !ds) {
		printf("error dsound_create 0x%08lx\n", (unsigned long)hr);
		CoUninitialize();
		return 3;
	}
	WNDCLASSW window_class = {};
	window_class.lpfnWndProc = DefWindowProcW;
	window_class.hInstance = GetModuleHandleW(nullptr);
	window_class.lpszClassName = L"XrcadeSoundTestDirectSound";
	RegisterClassW(&window_class);
	HWND window = CreateWindowExW(0, window_class.lpszClassName, L"", WS_POPUP, 0, 0, 0, 0, nullptr,
			nullptr, window_class.hInstance, nullptr);
	if (!window) {
		printf("error dsound_window %lu\n", GetLastError());
		ds->Release();
		CoUninitialize();
		return 3;
	}
	hr = ds->SetCooperativeLevel(window, DSSCL_NORMAL);
	if (FAILED(hr)) {
		printf("error dsound_coop 0x%08lx\n", (unsigned long)hr);
		DestroyWindow(window);
		ds->Release();
		CoUninitialize();
		return 3;
	}
	Fmt fmt{ kPcm16, 2, 48000 };
	WAVEFORMATEX wf = {};
	wf.wFormatTag = WAVE_FORMAT_PCM;
	wf.nChannels = 2;
	wf.nSamplesPerSec = (DWORD)fmt.rate;
	wf.wBitsPerSample = 16;
	wf.nBlockAlign = 4;
	wf.nAvgBytesPerSec = wf.nSamplesPerSec * 4;
	const DWORD second_bytes = (DWORD)fmt.rate * 4;
	DSBUFFERDESC desc = {};
	desc.dwSize = sizeof(desc);
	desc.dwFlags = DSBCAPS_GLOBALFOCUS | DSBCAPS_GETCURRENTPOSITION2;
	desc.dwBufferBytes = second_bytes;
	desc.lpwfxFormat = &wf;
	IDirectSoundBuffer *buffer = nullptr;
	hr = ds->CreateSoundBuffer(&desc, &buffer, nullptr);
	if (FAILED(hr) || !buffer) {
		printf("error dsound_buffer 0x%08lx\n", (unsigned long)hr);
		DestroyWindow(window);
		ds->Release();
		CoUninitialize();
		return 4;
	}
	void *ptr1 = nullptr, *ptr2 = nullptr;
	DWORD bytes1 = 0, bytes2 = 0;
	hr = buffer->Lock(0, second_bytes, &ptr1, &bytes1, &ptr2, &bytes2, 0);
	if (FAILED(hr)) {
		printf("error dsound_lock 0x%08lx\n", (unsigned long)hr);
		buffer->Release();
		DestroyWindow(window);
		ds->Release();
		CoUninitialize();
		return 4;
	}
	write_signal((BYTE *)ptr1, fmt, 0, (uint32_t)(bytes1 / 4), o.tone_base);
	if (ptr2 && bytes2) write_signal((BYTE *)ptr2, fmt, (uint64_t)(bytes1 / 4), (uint32_t)(bytes2 / 4), o.tone_base);
	buffer->Unlock(ptr1, bytes1, ptr2, bytes2);
	hr = buffer->Play(0, 0, DSBPLAY_LOOPING);
	if (FAILED(hr)) {
		printf("error dsound_play 0x%08lx\n", (unsigned long)hr);
		buffer->Release();
		DestroyWindow(window);
		ds->Release();
		CoUninitialize();
		return 4;
	}
	start_stdin_thread();
	print_ready(fmt, 0);
	while (!g_quit) Sleep(10);
	buffer->Stop();
	buffer->Release();
	DestroyWindow(window);
	ds->Release();
	CoUninitialize();
	return 0;
}

class LoopbackActivation : public IActivateAudioInterfaceCompletionHandler {
public:
	HANDLE done = CreateEventW(nullptr, FALSE, FALSE, nullptr);
	~LoopbackActivation() { CloseHandle(done); }
	HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void **ppv) override {
		if (!ppv) return E_POINTER;
		if (riid == IID_IUnknown || riid == __uuidof(IAgileObject)
				|| riid == __uuidof(IActivateAudioInterfaceCompletionHandler)) {
			*ppv = static_cast<IActivateAudioInterfaceCompletionHandler *>(this);
			AddRef();
			return S_OK;
		}
		*ppv = nullptr;
		return E_NOINTERFACE;
	}
	ULONG STDMETHODCALLTYPE AddRef() override { return (ULONG)InterlockedIncrement(&refs_); }
	ULONG STDMETHODCALLTYPE Release() override {
		const LONG r = InterlockedDecrement(&refs_);
		if (r == 0) delete this;
		return (ULONG)r;
	}
	HRESULT STDMETHODCALLTYPE ActivateCompleted(IActivateAudioInterfaceAsyncOperation *) override {
		SetEvent(done);
		return S_OK;
	}

private:
	LONG refs_ = 1;
};

int run_capture(const Options &o) {
	if (o.pid <= 0) {
		printf("error pid\n");
		return 2;
	}
	CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	AUDIOCLIENT_ACTIVATION_PARAMS params = {};
	params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
	params.ProcessLoopbackParams.TargetProcessId = (DWORD)o.pid;
	params.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
	PROPVARIANT blob = {};
	blob.vt = VT_BLOB;
	blob.blob.cbSize = sizeof(params);
	blob.blob.pBlobData = reinterpret_cast<BYTE *>(&params);
	auto *activation = new LoopbackActivation();
	IActivateAudioInterfaceAsyncOperation *operation = nullptr;
	HRESULT hr = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient),
			&blob, activation, &operation);
	if (FAILED(hr) || !operation) {
		printf("error activate 0x%08lx\n", (unsigned long)hr);
		activation->Release();
		CoUninitialize();
		return 3;
	}
	if (WaitForSingleObject(activation->done, 5000) != WAIT_OBJECT_0) {
		printf("error activate_wait\n");
		operation->Release();
		activation->Release();
		CoUninitialize();
		return 3;
	}
	HRESULT result = E_FAIL;
	IUnknown *unknown = nullptr;
	hr = operation->GetActivateResult(&result, &unknown);
	operation->Release();
	activation->Release();
	IAudioClient *client = nullptr;
	if (FAILED(hr) || FAILED(result) || !unknown || FAILED(unknown->QueryInterface(__uuidof(IAudioClient), (void **)&client))) {
		printf("error activate_result 0x%08lx 0x%08lx\n", (unsigned long)hr, (unsigned long)result);
		if (unknown) unknown->Release();
		CoUninitialize();
		return 3;
	}
	unknown->Release();
	WAVEFORMATEX fmt = {};
	fmt.wFormatTag = WAVE_FORMAT_PCM;
	fmt.nChannels = 2;
	fmt.nSamplesPerSec = 48000;
	fmt.wBitsPerSample = 16;
	fmt.nBlockAlign = 4;
	fmt.nAvgBytesPerSec = 48000 * 4;
	hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED,
			AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM,
			200000, 0, &fmt, nullptr);
	if (FAILED(hr)) {
		printf("error capture_init 0x%08lx\n", (unsigned long)hr);
		client->Release();
		CoUninitialize();
		return 3;
	}
	HANDLE ready = CreateEventW(nullptr, FALSE, FALSE, nullptr);
	client->SetEventHandle(ready);
	IAudioCaptureClient *capture = nullptr;
	hr = client->GetService(__uuidof(IAudioCaptureClient), (void **)&capture);
	if (SUCCEEDED(hr)) hr = client->Start();
	if (FAILED(hr) || !capture) {
		printf("error capture_start 0x%08lx\n", (unsigned long)hr);
		CloseHandle(ready);
		client->Release();
		CoUninitialize();
		return 3;
	}
	printf("capture_ready\n");
	fflush(stdout);
	std::vector<int16_t> samples;
	const auto started = std::chrono::steady_clock::now();
	const int duration = o.duration_ms > 0 ? o.duration_ms : 1000;
	while (true) {
		const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
				std::chrono::steady_clock::now() - started).count();
		if (elapsed >= duration) break;
		if (WaitForSingleObject(ready, 50) != WAIT_OBJECT_0) continue;
		UINT32 packet = 0;
		while (SUCCEEDED(capture->GetNextPacketSize(&packet)) && packet > 0) {
			BYTE *data = nullptr;
			UINT32 frames = 0;
			DWORD flags = 0;
			if (FAILED(capture->GetBuffer(&data, &frames, &flags, nullptr, nullptr))) break;
			const size_t old = samples.size();
			samples.resize(old + (size_t)frames * 2);
			if (flags & AUDCLNT_BUFFERFLAGS_SILENT) {
				memset(samples.data() + old, 0, (size_t)frames * 4);
			} else if (data) {
				memcpy(samples.data() + old, data, (size_t)frames * 4);
			}
			capture->ReleaseBuffer(frames);
		}
	}
	client->Stop();
	capture->Release();
	CloseHandle(ready);
	client->Release();
	CoUninitialize();

	double peak = 0.0, sum = 0.0, max_delta = 0.0;
	int16_t previous = 0;
	for (int16_t s : samples) {
		const double v = s / 32768.0;
		if (fabs(v) > peak) peak = fabs(v);
		sum += v * v;
		const double d = fabs((double)s - (double)previous) / 32768.0;
		if (d > max_delta) max_delta = d;
		previous = s;
	}
	const double rms = samples.empty() ? 0.0 : sqrt(sum / (double)samples.size());
	const uint64_t frames = samples.size() / 2;
	if (!o.out_path.empty()) {
		FILE *file = nullptr;
		if (fopen_s(&file, o.out_path.c_str(), "wb") == 0 && file) {
			fwrite(samples.data(), sizeof(int16_t), samples.size(), file);
			fclose(file);
		}
	}
	printf("capture frames=%llu peak=%.6f rms=%.6f maxdelta=%.6f\n", (unsigned long long)frames, peak, rms,
			max_delta);
	fflush(stdout);
	return 0;
}

int run_idle(const Options &o) {
	start_stdin_thread();
	const auto started = std::chrono::steady_clock::now();
	while (!g_quit) {
		Sleep(10);
		if (o.duration_ms > 0) {
			const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
					std::chrono::steady_clock::now() - started).count();
			if (elapsed >= o.duration_ms) break;
		}
	}
	return 0;
}

} // namespace

int main(int argc, char **argv) {
	if (argc < 2) {
		printf("usage: sound_test_app devices|play|openmany|waveout|dsound|capture|idle [options]\n");
		return 1;
	}
	const std::string command = argv[1];
	Options o;
	if (!parse_args(argc, argv, &o)) {
		printf("error args\n");
		return 1;
	}
	if (command == "devices") {
		CoInitializeEx(nullptr, COINIT_MULTITHREADED);
		std::wstring default_id;
		auto devices = list_render_devices(&default_id);
		for (const auto &d : devices) {
			printf("device %d virtual=%d default=%d name=%s\n", d.index, d.virtual_device ? 1 : 0,
					d.is_default ? 1 : 0, wide_to_utf8(d.name).c_str());
		}
		fflush(stdout);
		CoUninitialize();
		return 0;
	}
	if (command == "play") return run_play(o);
	if (command == "openmany") return run_open_many(o);
	if (command == "two") return run_two(o);
	if (command == "waveout") return run_waveout(o);
	if (command == "dsound") return run_dsound(o);
	if (command == "capture") return run_capture(o);
	if (command == "idle") return run_idle(o);
	printf("error command\n");
	return 1;
}
