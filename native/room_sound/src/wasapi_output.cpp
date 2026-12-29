#include "wasapi_output.h"

#include <functiondiscoverykeys_devpkey.h>
#include <ksmedia.h>
#include <objbase.h>

#include <algorithm>
#include <cmath>
#include <cwctype>
#include <cstring>
#include <cstdio>

namespace xrs {
namespace {

using Microsoft::WRL::ComPtr;

std::wstring Lower(std::wstring text) {
	for (wchar_t &ch : text)
		ch = static_cast<wchar_t>(std::towlower(ch));
	return text;
}

std::wstring FriendlyName(IMMDevice *device) {
	std::wstring result;
	ComPtr<IPropertyStore> store;
	if (SUCCEEDED(device->OpenPropertyStore(STGM_READ, &store))) {
		PROPVARIANT value;
		PropVariantInit(&value);
		if (SUCCEEDED(store->GetValue(PKEY_Device_FriendlyName, &value)) && value.vt == VT_LPWSTR && value.pwszVal)
			result = value.pwszVal;
		PropVariantClear(&value);
	}
	return result;
}

std::wstring DeviceId(IMMDevice *device) {
	LPWSTR id = nullptr;
	std::wstring result;
	if (SUCCEEDED(device->GetId(&id)) && id) {
		result = id;
		CoTaskMemFree(id);
	}
	return result;
}

bool DescribeMixFormat(const WAVEFORMATEX *format, WasapiFormat &out) {
	if (!format || format->nChannels == 0 || format->nChannels > 64 || format->nSamplesPerSec < 8000 ||
			format->nSamplesPerSec > 384000)
		return false;
	out.rate = format->nSamplesPerSec;
	out.channels = format->nChannels;
	out.bits = format->wBitsPerSample;
	out.valid_bits = format->wBitsPerSample;
	out.tag = format->wFormatTag;
	out.block_align = format->nBlockAlign;
	out.is_float = format->wFormatTag == WAVE_FORMAT_IEEE_FLOAT;
	if (format->wFormatTag == WAVE_FORMAT_EXTENSIBLE &&
			format->cbSize >= sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX)) {
		const auto *ext = reinterpret_cast<const WAVEFORMATEXTENSIBLE *>(format);
		out.valid_bits = ext->Samples.wValidBitsPerSample ? ext->Samples.wValidBitsPerSample : out.bits;
		bool ieee_float = ext->SubFormat.Data1 == 3 && ext->SubFormat.Data2 == 0 &&
				ext->SubFormat.Data3 == 0x0010 && ext->SubFormat.Data4[0] == 0x80 &&
				ext->SubFormat.Data4[1] == 0x00 && ext->SubFormat.Data4[2] == 0x00 &&
				ext->SubFormat.Data4[3] == 0xAA && ext->SubFormat.Data4[4] == 0x00 &&
				ext->SubFormat.Data4[5] == 0x38 && ext->SubFormat.Data4[6] == 0x9B &&
				ext->SubFormat.Data4[7] == 0x71;
		bool pcm = ext->SubFormat.Data1 == 1 && ext->SubFormat.Data2 == 0 &&
				ext->SubFormat.Data3 == 0x0010 && ext->SubFormat.Data4[0] == 0x80 &&
				ext->SubFormat.Data4[1] == 0x00 && ext->SubFormat.Data4[2] == 0x00 &&
				ext->SubFormat.Data4[3] == 0xAA && ext->SubFormat.Data4[4] == 0x00 &&
				ext->SubFormat.Data4[5] == 0x38 && ext->SubFormat.Data4[6] == 0x9B &&
				ext->SubFormat.Data4[7] == 0x71;
		if (ieee_float)
			out.is_float = true;
		else if (pcm)
			out.is_float = false;
		else
			return false;
	} else if (format->wFormatTag != WAVE_FORMAT_PCM && format->wFormatTag != WAVE_FORMAT_IEEE_FLOAT) {
		return false;
	}
	if (out.is_float && out.bits != 32)
		return false;
	if (!out.is_float && out.bits != 16 && out.bits != 24 && out.bits != 32)
		return false;
	if (out.valid_bits == 0 || out.valid_bits > out.bits)
		return false;
	if (out.block_align < out.channels * (out.bits / 8u))
		return false;
	return true;
}

std::wstring FormatSignature(const std::wstring &id, const WAVEFORMATEX *format, const WasapiFormat &parsed) {
	const auto *ext = format && format->wFormatTag == WAVE_FORMAT_EXTENSIBLE &&
			format->cbSize >= sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX)
			? reinterpret_cast<const WAVEFORMATEXTENSIBLE *>(format) : nullptr;
	unsigned long data1 = ext ? ext->SubFormat.Data1 : 0;
	unsigned long data2 = ext ? ext->SubFormat.Data2 : 0;
	unsigned long data3 = ext ? ext->SubFormat.Data3 : 0;
	unsigned data4_0 = ext ? ext->SubFormat.Data4[0] : 0;
	unsigned data4_1 = ext ? ext->SubFormat.Data4[1] : 0;
	unsigned data4_2 = ext ? ext->SubFormat.Data4[2] : 0;
	unsigned data4_3 = ext ? ext->SubFormat.Data4[3] : 0;
	unsigned data4_4 = ext ? ext->SubFormat.Data4[4] : 0;
	unsigned data4_5 = ext ? ext->SubFormat.Data4[5] : 0;
	unsigned data4_6 = ext ? ext->SubFormat.Data4[6] : 0;
	unsigned data4_7 = ext ? ext->SubFormat.Data4[7] : 0;
	wchar_t suffix[192];
	swprintf_s(suffix,
			L"|%u|%u|%u|%u|%u|%u|%u|%08lx-%04lx-%04lx-%02x%02x%02x%02x%02x%02x%02x%02x",
			parsed.rate, parsed.channels, parsed.bits, parsed.valid_bits,
			parsed.tag, parsed.block_align, parsed.is_float ? 1u : 0u,
			data1, data2, data3,
			data4_0, data4_1, data4_2, data4_3, data4_4, data4_5, data4_6, data4_7);
	return id + suffix;
}

bool ResolveDevice(IMMDeviceEnumerator *enumerator, const std::wstring &selector,
		ComPtr<IMMDevice> &out_device, std::wstring &out_name, std::wstring &out_id,
		std::wstring &error) {
	out_device.Reset();
	if (selector.empty()) {
		HRESULT hr = enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &out_device);
		if (FAILED(hr))
			hr = enumerator->GetDefaultAudioEndpoint(eRender, eMultimedia, &out_device);
		if (FAILED(hr) || !out_device) {
			error = L"no default playback device (" + HResultText(hr) + L")";
			return false;
		}
		out_id = DeviceId(out_device.Get());
		out_name = FriendlyName(out_device.Get());
		return true;
	}

	ComPtr<IMMDeviceCollection> collection;
	HRESULT hr = enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &collection);
	if (FAILED(hr) || !collection) {
		error = L"cannot list playback devices (" + HResultText(hr) + L")";
		return false;
	}
	UINT count = 0;
	collection->GetCount(&count);
	std::wstring wanted_lower = Lower(selector);
	ComPtr<IMMDevice> exact_id, exact_name, partial;
	std::wstring exact_id_name, exact_id_id, exact_name_name, exact_name_id,
			partial_name, partial_id;
	for (UINT i = 0; i < count; ++i) {
		ComPtr<IMMDevice> candidate;
		if (FAILED(collection->Item(i, &candidate)) || !candidate)
			continue;
		std::wstring id = DeviceId(candidate.Get());
		std::wstring name = FriendlyName(candidate.Get());
		std::wstring id_lower = Lower(id);
		std::wstring name_lower = Lower(name);
		if (!exact_id && id_lower == wanted_lower) {
			exact_id = candidate;
			exact_id_name = name;
			exact_id_id = id;
		}
		if (!exact_name && name_lower == wanted_lower) {
			exact_name = candidate;
			exact_name_name = name;
			exact_name_id = id;
		}
		if (!partial && (name_lower.find(wanted_lower) != std::wstring::npos ||
				id_lower.find(wanted_lower) != std::wstring::npos)) {
			partial = candidate;
			partial_name = name;
			partial_id = id;
		}
	}
	if (exact_id) {
		out_device = exact_id;
		out_name = exact_id_name;
		out_id = exact_id_id;
		return true;
	}
	if (exact_name) {
		out_device = exact_name;
		out_name = exact_name_name;
		out_id = exact_name_id;
		return true;
	}
	if (partial) {
		out_device = partial;
		out_name = partial_name;
		out_id = partial_id;
		return true;
	}
	error = L"playback device not found: " + selector;
	return false;
}

HRESULT ActivateClient(IMMDevice *device, ComPtr<IAudioClient> &client) {
	client.Reset();
	return device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr,
			reinterpret_cast<void **>(client.GetAddressOf()));
}

bool GetMix(IMMDevice *device, WAVEFORMATEX **mix, WasapiFormat &parsed, std::wstring &error) {
	*mix = nullptr;
	ComPtr<IAudioClient> client;
	HRESULT hr = ActivateClient(device, client);
	if (FAILED(hr) || !client) {
		error = L"cannot activate playback device (" + HResultText(hr) + L")";
		return false;
	}
	hr = client->GetMixFormat(mix);
	if (FAILED(hr) || !*mix) {
		error = L"cannot read the device format (" + HResultText(hr) + L")";
		return false;
	}
	if (!DescribeMixFormat(*mix, parsed)) {
		CoTaskMemFree(*mix);
		*mix = nullptr;
		error = L"the device format is not supported";
		return false;
	}
	return true;
}

uint32_t DefaultPeriodFrames(IAudioClient *client, const WAVEFORMATEX *format) {
	UINT32 def = 0, fund = 0, min = 0, max = 0;
	ComPtr<IAudioClient3> client3;
	if (SUCCEEDED(client->QueryInterface(IID_PPV_ARGS(&client3))) && client3 &&
			SUCCEEDED(client3->GetSharedModeEnginePeriod(format, &def, &fund, &min, &max)) && def > 0)
		return def;
	REFERENCE_TIME default_period = 0, minimum = 0;
	if (SUCCEEDED(client->GetDevicePeriod(&default_period, &minimum)) && default_period > 0) {
		double frames = static_cast<double>(default_period) * static_cast<double>(format->nSamplesPerSec) / 10000000.0;
		return static_cast<uint32_t>(std::max(1.0, std::round(frames)));
	}
	return std::max<uint32_t>(1u, static_cast<uint32_t>(format->nSamplesPerSec / 100u));
}

} // namespace

std::string WideToUtf8(const std::wstring &text) {
	if (text.empty())
		return {};
	int size = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0,
			nullptr, nullptr);
	if (size <= 0)
		return {};
	std::string result(static_cast<size_t>(size), '\0');
	WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), result.data(), size,
			nullptr, nullptr);
	return result;
}

std::wstring Utf8ToWide(const char *text) {
	if (!text || !*text)
		return {};
	int length = static_cast<int>(std::strlen(text));
	int size = MultiByteToWideChar(CP_UTF8, 0, text, length, nullptr, 0);
	if (size <= 0)
		return {};
	std::wstring result(static_cast<size_t>(size), L'\0');
	MultiByteToWideChar(CP_UTF8, 0, text, length, result.data(), size);
	return result;
}

std::wstring HResultText(HRESULT hr) {
	wchar_t buffer[32];
	swprintf_s(buffer, L"0x%08lX", static_cast<unsigned long>(hr));
	return buffer;
}

bool IsDeviceLostHr(HRESULT hr) {
	return hr == AUDCLNT_E_DEVICE_INVALIDATED || hr == AUDCLNT_E_RESOURCES_INVALIDATED ||
			hr == AUDCLNT_E_SERVICE_NOT_RUNNING || hr == AUDCLNT_E_ENDPOINT_CREATE_FAILED ||
			hr == AUDCLNT_E_NOT_STOPPED || hr == RPC_E_DISCONNECTED;
}

DeviceProbe ProbeDevice(const std::wstring &selector) {
	DeviceProbe probe;
	HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	bool uninit = init == S_OK;
	ComPtr<IMMDeviceEnumerator> enumerator;
	HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
			IID_PPV_ARGS(&enumerator));
	if (SUCCEEDED(hr) && enumerator) {
		ComPtr<IMMDevice> device;
		std::wstring name;
		std::wstring id;
		std::wstring error;
		if (ResolveDevice(enumerator.Get(), selector, device, name, id, error)) {
			WAVEFORMATEX *mix = nullptr;
			WasapiFormat parsed;
			if (GetMix(device.Get(), &mix, parsed, error)) {
				probe.found = true;
				probe.id = id;
				probe.name = name;
				probe.signature = FormatSignature(id, mix, parsed);
				CoTaskMemFree(mix);
			}
		}
	}
	if (uninit)
		CoUninitialize();
	return probe;
}

Microsoft::WRL::ComPtr<IMMDevice> OpenRenderDevice(const std::wstring &selector,
		std::wstring &name, std::wstring &error) {
	ComPtr<IMMDevice> result;
	ComPtr<IMMDeviceEnumerator> enumerator;
	HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
			IID_PPV_ARGS(&enumerator));
	if (SUCCEEDED(hr) && enumerator) {
		std::wstring id;
		if (!ResolveDevice(enumerator.Get(), selector, result, name, id, error)) {
			result.Reset();
		}
	}
	return result;
}

int ListRenderDevices(std::vector<DeviceListEntry> &devices) {
	devices.clear();
	HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	bool uninit = init == S_OK;
	ComPtr<IMMDeviceEnumerator> enumerator;
	HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
			IID_PPV_ARGS(&enumerator));
	if (FAILED(hr) || !enumerator) {
		if (uninit)
			CoUninitialize();
		return -1;
	}
	std::wstring default_id;
	ComPtr<IMMDevice> default_device;
	if (SUCCEEDED(enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &default_device)) && default_device)
		default_id = DeviceId(default_device.Get());
	ComPtr<IMMDeviceCollection> collection;
	hr = enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &collection);
	if (FAILED(hr) || !collection) {
		if (uninit)
			CoUninitialize();
		return -1;
	}
	UINT count = 0;
	collection->GetCount(&count);
	for (UINT i = 0; i < count; ++i) {
		ComPtr<IMMDevice> device;
		if (FAILED(collection->Item(i, &device)) || !device)
			continue;
		DeviceListEntry entry;
		entry.id = DeviceId(device.Get());
		entry.name = FriendlyName(device.Get());
		WAVEFORMATEX *mix = nullptr;
		WasapiFormat parsed;
		std::wstring error;
		if (GetMix(device.Get(), &mix, parsed, error)) {
			entry.sample_rate = parsed.rate;
			entry.channels = parsed.channels;
			ComPtr<IAudioClient> client;
			if (SUCCEEDED(ActivateClient(device.Get(), client)) && client) {
				ComPtr<IAudioClient3> client3;
				UINT32 def = 0, fund = 0, min = 0, max = 0;
				if (SUCCEEDED(client->QueryInterface(IID_PPV_ARGS(&client3))) && client3 &&
						SUCCEEDED(client3->GetSharedModeEnginePeriod(mix, &def, &fund, &min, &max)) && min > 0)
					entry.period_frames = min;
				else
					entry.period_frames = DefaultPeriodFrames(client.Get(), mix);
			}
			CoTaskMemFree(mix);
		}
		entry.default_device = !default_id.empty() && _wcsicmp(default_id.c_str(), entry.id.c_str()) == 0;
		devices.push_back(std::move(entry));
	}
	if (uninit)
		CoUninitialize();
	return static_cast<int>(devices.size());
}

bool WasapiOutput::Open(const std::wstring &selector, WasapiOpenInfo &info, std::wstring &error) {
	Close();
	info = WasapiOpenInfo();
	error.clear();
	HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL,
			IID_PPV_ARGS(&enumerator_));
	if (FAILED(hr) || !enumerator_) {
		error = L"cannot create the audio device enumerator (" + HResultText(hr) + L")";
		return false;
	}
	if (!ResolveDevice(enumerator_.Get(), selector, device_, info.friendly_name, info.device_id, error))
		return false;
	hr = ActivateClient(device_.Get(), client_);
	if (FAILED(hr) || !client_) {
		error = L"cannot activate playback device (" + HResultText(hr) + L")";
		Close();
		return false;
	}
	hr = client_->GetMixFormat(&mix_format_);
	if (FAILED(hr) || !mix_format_) {
		error = L"cannot read the device mix format (" + HResultText(hr) + L")";
		Close();
		return false;
	}
	if (!DescribeMixFormat(mix_format_, info.format)) {
		error = L"the device mix format is not supported";
		Close();
		return false;
	}
	info.signature = FormatSignature(info.device_id, mix_format_, info.format);

	bool initialized = false;
	ComPtr<IAudioClient3> client3;
	if (SUCCEEDED(client_->QueryInterface(IID_PPV_ARGS(&client3))) && client3) {
		UINT32 def = 0, fund = 0, min = 0, max = 0;
		if (SUCCEEDED(client3->GetSharedModeEnginePeriod(mix_format_, &def, &fund, &min, &max)) &&
				min >= fund && min % fund == 0 && min <= max && min > 0) {
			hr = client3->InitializeSharedAudioStream(AUDCLNT_STREAMFLAGS_EVENTCALLBACK, min, mix_format_, nullptr);
			if (SUCCEEDED(hr)) {
				info.period_frames = min;
				info.using_client3 = true;
				initialized = true;
			}
		}
	}

	if (!initialized) {
		// Initialize can poison a client (including the fallback after a failed small period), so start clean.
		client_.Reset();
		client3.Reset();
		render_.Reset();
		hr = ActivateClient(device_.Get(), client_);
		if (FAILED(hr) || !client_) {
			error = L"cannot reopen playback device for the normal period (" + HResultText(hr) + L")";
			Close();
			return false;
		}
		error.clear();
		hr = client_->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
				0, 0, mix_format_, nullptr);
		if (FAILED(hr)) {
			error = L"cannot open the shared audio stream (" + HResultText(hr) + L")";
			Close();
			return false;
		}
		info.period_frames = DefaultPeriodFrames(client_.Get(), mix_format_);
		info.using_client3 = false;
	}

	event_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
	if (!event_) {
		error = L"cannot create the audio event";
		Close();
		return false;
	}
	hr = client_->SetEventHandle(event_);
	if (FAILED(hr)) {
		error = L"cannot bind the audio event (" + HResultText(hr) + L")";
		Close();
		return false;
	}
	hr = client_->GetBufferSize(&info.buffer_frames);
	if (FAILED(hr)) {
		error = L"cannot read the audio buffer size (" + HResultText(hr) + L")";
		Close();
		return false;
	}
	hr = client_->GetStreamLatency(&info.stream_latency_hns);
	if (FAILED(hr))
		info.stream_latency_hns = 0;
	hr = client_->GetService(IID_PPV_ARGS(&render_));
	if (FAILED(hr) || !render_) {
		error = L"cannot get the audio render client (" + HResultText(hr) + L")";
		Close();
		return false;
	}
	info_ = info;
	return true;
}

void WasapiOutput::Close() {
	if (client_) {
		client_->Stop();
		client_->Reset();
	}
	render_.Reset();
	if (event_) {
		CloseHandle(event_);
		event_ = nullptr;
	}
	if (mix_format_) {
		CoTaskMemFree(mix_format_);
		mix_format_ = nullptr;
	}
	client_.Reset();
	device_.Reset();
	enumerator_.Reset();
	info_ = WasapiOpenInfo();
}

HRESULT WasapiOutput::Padding(UINT32 &padding) const {
	return client_ ? client_->GetCurrentPadding(&padding) : E_FAIL;
}

HRESULT WasapiOutput::GetBuffer(UINT32 frames, BYTE **data) const {
	return render_ ? render_->GetBuffer(frames, data) : E_FAIL;
}

HRESULT WasapiOutput::ReleaseBuffer(UINT32 frames) const {
	return render_ ? render_->ReleaseBuffer(frames, 0) : E_FAIL;
}

} // namespace xrs
