#include "wasapi_output.h"

#include <audioclient.h>
#include <ksmedia.h>
#include <mmdeviceapi.h>
#include <objbase.h>
#include <windows.h>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

namespace {

struct ProbeFormat {
	uint32_t rate = 0;
	uint32_t channels = 0;
	uint32_t bits = 0;
	bool is_float = false;
};

bool ParseFormat(const WAVEFORMATEX *mix, ProbeFormat &out) {
	if (!mix || mix->nChannels == 0 || mix->nSamplesPerSec < 8000 || mix->nSamplesPerSec > 384000)
		return false;
	out.rate = mix->nSamplesPerSec;
	out.channels = mix->nChannels;
	out.bits = mix->wBitsPerSample;
	out.is_float = mix->wFormatTag == WAVE_FORMAT_IEEE_FLOAT;
	if (mix->wFormatTag == WAVE_FORMAT_EXTENSIBLE &&
			mix->cbSize >= sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX)) {
		const auto *ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE *>(mix);
		if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_IEEE_FLOAT))
			out.is_float = true;
		else if (IsEqualGUID(ext->SubFormat, KSDATAFORMAT_SUBTYPE_PCM))
			out.is_float = false;
		else
			return false;
	} else if (mix->wFormatTag != WAVE_FORMAT_PCM && mix->wFormatTag != WAVE_FORMAT_IEEE_FLOAT) {
		return false;
	}
	if (out.is_float)
		return out.bits == 32;
	return out.bits == 16 || out.bits == 24 || out.bits == 32;
}

double QpcToMs(int64_t ticks, int64_t frequency) {
	return static_cast<double>(ticks) * 1000.0 / static_cast<double>(frequency);
}

struct PacketScan {
	float peak = 0.0f;
	UINT32 first_loud = 0;
	bool loud = false;
};

void ScanPacket(const BYTE *data, UINT32 frames, const ProbeFormat &format, float threshold,
		PacketScan &scan) {
	scan = PacketScan();
	scan.first_loud = frames;
	if (!data || frames == 0)
		return;
	auto note = [&](float value, UINT32 frame) {
		if (!std::isfinite(value))
			return;
		float magnitude = std::fabs(value);
		if (magnitude > scan.peak)
			scan.peak = magnitude;
		if (!scan.loud && magnitude >= threshold) {
			scan.loud = true;
			scan.first_loud = frame;
		}
	};
	uint64_t samples = static_cast<uint64_t>(frames) * format.channels;
	if (format.is_float) {
		const auto *values = reinterpret_cast<const float *>(data);
		for (uint64_t i = 0; i < samples; ++i)
			note(values[i], static_cast<UINT32>(i / format.channels));
	} else if (format.bits == 16) {
		const auto *values = reinterpret_cast<const int16_t *>(data);
		for (uint64_t i = 0; i < samples; ++i)
			note(static_cast<float>(values[i]) / 32768.0f, static_cast<UINT32>(i / format.channels));
	} else {
		uint32_t bytes = format.bits / 8u;
		for (uint64_t i = 0; i < samples; ++i) {
			const BYTE *sample = data + i * bytes;
			int32_t value = 0;
			float normalized = 0.0f;
			if (format.bits == 24) {
				value = static_cast<int32_t>(sample[0]) |
						(static_cast<int32_t>(sample[1]) << 8) |
						(static_cast<int32_t>(sample[2]) << 16);
				if (value & 0x800000)
					value |= ~0xFFFFFF;
				normalized = static_cast<float>(value) / 8388608.0f;
			} else {
				std::memcpy(&value, sample, sizeof(value));
				normalized = static_cast<float>(value) / 2147483648.0f;
			}
			note(normalized, static_cast<UINT32>(i / format.channels));
		}
	}
}

struct Options {
	std::wstring device;
	int timeout_ms = 5000;
	int quiet_ms = 120;
	float threshold = 0.002f;
};

void PrintUsage() {
	std::printf("usage: room_sound_loopback_probe [--device <id-or-name>] [--timeout-ms N] "
			"[--quiet-ms N] [--threshold X]\n");
}

bool ParseOptions(int argc, char **argv, Options &options) {
	for (int i = 1; i < argc; ++i) {
		if (std::strcmp(argv[i], "--device") == 0 && i + 1 < argc) {
			options.device = xrs::Utf8ToWide(argv[++i]);
		} else if (std::strcmp(argv[i], "--timeout-ms") == 0 && i + 1 < argc) {
			options.timeout_ms = std::max(100, std::atoi(argv[++i]));
		} else if (std::strcmp(argv[i], "--quiet-ms") == 0 && i + 1 < argc) {
			options.quiet_ms = std::max(0, std::atoi(argv[++i]));
		} else if (std::strcmp(argv[i], "--threshold") == 0 && i + 1 < argc) {
			options.threshold = std::max(0.0f, static_cast<float>(std::atof(argv[++i])));
		} else if (std::strcmp(argv[i], "--help") == 0 || std::strcmp(argv[i], "-h") == 0) {
			PrintUsage();
			std::exit(0);
		} else {
			std::fprintf(stderr, "unknown argument: %s\n", argv[i]);
			return false;
		}
	}
	return true;
}

} // namespace

int main(int argc, char **argv) {
	Options options;
	if (!ParseOptions(argc, argv, options)) {
		PrintUsage();
		return 2;
	}

	HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	bool uninit = init == S_OK;

	int exit_code = 1;
	Microsoft::WRL::ComPtr<IMMDevice> device;
	Microsoft::WRL::ComPtr<IAudioClient> client;
	Microsoft::WRL::ComPtr<IAudioCaptureClient> capture;
	WAVEFORMATEX *mix = nullptr;

	auto cleanup = [&]() {
		if (client) {
			client->Stop();
			client->Reset();
		}
		capture.Reset();
		if (mix) {
			CoTaskMemFree(mix);
			mix = nullptr;
		}
		client.Reset();
		device.Reset();
		if (uninit)
			CoUninitialize();
	};

	LARGE_INTEGER frequency{};
	QueryPerformanceFrequency(&frequency);
	if (frequency.QuadPart <= 0) {
		std::fprintf(stderr, "ERROR no performance counter\n");
		cleanup();
		return 1;
	}

	std::wstring name;
	std::wstring error;
	device = xrs::OpenRenderDevice(options.device, name, error);
	if (!device) {
		std::fprintf(stderr, "ERROR %s\n", xrs::WideToUtf8(error).c_str());
		cleanup();
		return 1;
	}
	HRESULT hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr,
			reinterpret_cast<void **>(client.GetAddressOf()));
	if (FAILED(hr) || !client) {
		std::fprintf(stderr, "ERROR cannot activate capture endpoint (0x%08lX)\n",
				static_cast<unsigned long>(hr));
		cleanup();
		return 1;
	}
	hr = client->GetMixFormat(&mix);
	if (FAILED(hr) || !mix) {
		std::fprintf(stderr, "ERROR cannot read endpoint format (0x%08lX)\n",
				static_cast<unsigned long>(hr));
		cleanup();
		return 1;
	}
	ProbeFormat format;
	if (!ParseFormat(mix, format)) {
		std::fprintf(stderr, "ERROR unsupported endpoint format\n");
		cleanup();
		return 1;
	}
	hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK,
			2000000, 0, mix, nullptr);
	if (FAILED(hr)) {
		std::fprintf(stderr, "ERROR cannot open loopback capture (0x%08lX)\n",
				static_cast<unsigned long>(hr));
		cleanup();
		return 1;
	}
	hr = client->GetService(IID_PPV_ARGS(&capture));
	if (FAILED(hr) || !capture) {
		std::fprintf(stderr, "ERROR cannot get capture client (0x%08lX)\n",
				static_cast<unsigned long>(hr));
		cleanup();
		return 1;
	}
	hr = client->Start();
	if (FAILED(hr)) {
		std::fprintf(stderr, "ERROR cannot start loopback capture (0x%08lX)\n",
				static_cast<unsigned long>(hr));
		cleanup();
		return 1;
	}

	struct ProbePacket {
		bool had_packet = false;
		bool loud = false;
		float peak = 0.0f;
		float max_peak = 0.0f;
		UINT32 frames = 0;
		UINT32 first_loud = 0;
		UINT64 qpc_position = 0;
	};

	auto read_packets = [&](ProbePacket &out) {
		out = ProbePacket();
		for (;;) {
			UINT32 available = 0;
			hr = capture->GetNextPacketSize(&available);
			if (FAILED(hr) || available == 0)
				break;
			BYTE *data = nullptr;
			UINT32 frames = 0;
			DWORD flags = 0;
			UINT64 device_position = 0;
			UINT64 qpc = 0;
			hr = capture->GetBuffer(&data, &frames, &flags, &device_position, &qpc);
			if (FAILED(hr))
				break;
			if (frames > 0) {
				PacketScan scan;
				scan.first_loud = frames;
				if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) == 0)
					ScanPacket(data, frames, format, options.threshold, scan);
				if (!out.loud && scan.loud) {
					out.loud = true;
					out.peak = scan.peak;
					out.frames = frames;
					out.first_loud = scan.first_loud;
					out.qpc_position = qpc;
				}
				out.max_peak = std::max(out.max_peak, scan.peak);
				out.had_packet = true;
			}
			capture->ReleaseBuffer(frames);
		}
	};

	const double qpc_frequency = static_cast<double>(frequency.QuadPart);
	int64_t start_qpc = 0;
	QueryPerformanceCounter(reinterpret_cast<LARGE_INTEGER *>(&start_qpc));
	int64_t last_loud_qpc = start_qpc;
	while (true) {
		int64_t now = 0;
		QueryPerformanceCounter(reinterpret_cast<LARGE_INTEGER *>(&now));
		if (QpcToMs(now - start_qpc, frequency.QuadPart) >= static_cast<double>(options.timeout_ms)) {
			std::fprintf(stderr, "ERROR cannot arm a quiet loopback window\n");
			cleanup();
			return 1;
		}
		ProbePacket packet;
		read_packets(packet);
		if (packet.had_packet && packet.max_peak >= options.threshold)
			last_loud_qpc = now;
		if (QpcToMs(now - start_qpc, frequency.QuadPart) >= static_cast<double>(options.quiet_ms) &&
				QpcToMs(now - last_loud_qpc, frequency.QuadPart) >= static_cast<double>(options.quiet_ms)) {
			break;
		}
		Sleep(2);
	}
	std::printf("READY freq=%lld rate=%u channels=%u bits=%u float=%u name=%s\n",
			static_cast<long long>(frequency.QuadPart), format.rate, format.channels,
			format.bits, format.is_float ? 1u : 0u, xrs::WideToUtf8(name).c_str());
	std::fflush(stdout);

	int64_t detect_start = 0;
	QueryPerformanceCounter(reinterpret_cast<LARGE_INTEGER *>(&detect_start));
	while (true) {
		ProbePacket packet;
		read_packets(packet);
		if (packet.loud) {
			int64_t now = 0;
			QueryPerformanceCounter(reinterpret_cast<LARGE_INTEGER *>(&now));
			UINT64 first_qpc = 0;
			if (packet.qpc_position > 0) {
				double offset = static_cast<double>(packet.first_loud) * qpc_frequency /
						static_cast<double>(format.rate);
				first_qpc = packet.qpc_position +
						static_cast<UINT64>(std::llround(offset));
			}
			std::printf("CLICK now=%lld buffer_qpc=%llu first_qpc=%llu frames=%u "
					"first_frame=%u peak=%.9f max_peak=%.9f packet_ms=%.3f first_frame_ms=%.3f "
					"elapsed_ms=%.3f\n",
					static_cast<long long>(now), static_cast<unsigned long long>(packet.qpc_position),
					static_cast<unsigned long long>(first_qpc), packet.frames, packet.first_loud,
					static_cast<double>(packet.peak), static_cast<double>(packet.max_peak),
					packet.frames * 1000.0 / static_cast<double>(format.rate),
					packet.first_loud * 1000.0 / static_cast<double>(format.rate),
					QpcToMs(now - detect_start, frequency.QuadPart));
			std::fflush(stdout);
			exit_code = 0;
			break;
		}
		int64_t now = 0;
		QueryPerformanceCounter(reinterpret_cast<LARGE_INTEGER *>(&now));
		if (QpcToMs(now - detect_start, frequency.QuadPart) >= static_cast<double>(options.timeout_ms)) {
			std::printf("TIMEOUT\n");
			std::fflush(stdout);
			exit_code = 3;
			break;
		}
		Sleep(2);
	}

	cleanup();
	return exit_code;
}
