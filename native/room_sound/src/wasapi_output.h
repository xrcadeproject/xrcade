#pragma once

#include <windows.h>

#include <audioclient.h>
#include <mmdeviceapi.h>
#include <wrl/client.h>

#include <cstdint>
#include <string>
#include <vector>

namespace xrs {

struct WasapiFormat {
	uint32_t rate = 48000;
	uint32_t channels = 2;
	uint16_t bits = 32;
	uint16_t valid_bits = 32;
	uint16_t tag = 0;
	uint16_t block_align = 8;
	bool is_float = false;
};

struct WasapiOpenInfo {
	std::wstring friendly_name;
	std::wstring device_id;
	std::wstring signature;
	WasapiFormat format;
	uint32_t period_frames = 480;
	uint32_t buffer_frames = 0;
	REFERENCE_TIME stream_latency_hns = 0;
	bool using_client3 = false;
};

struct DeviceListEntry {
	std::wstring id;
	std::wstring name;
	uint32_t sample_rate = 0;
	uint32_t channels = 0;
	uint32_t period_frames = 0;
	bool default_device = false;
};

struct DeviceProbe {
	bool found = false;
	std::wstring id;
	std::wstring name;
	std::wstring signature;
};

std::string WideToUtf8(const std::wstring &text);
std::wstring Utf8ToWide(const char *text);
std::wstring HResultText(HRESULT hr);
bool IsDeviceLostHr(HRESULT hr);

DeviceProbe ProbeDevice(const std::wstring &selector);
int ListRenderDevices(std::vector<DeviceListEntry> &devices);
// Caller must have initialized COM on the calling thread.
Microsoft::WRL::ComPtr<IMMDevice> OpenRenderDevice(const std::wstring &selector,
		std::wstring &name, std::wstring &error);

class WasapiOutput {
public:
	WasapiOutput() = default;
	~WasapiOutput() { Close(); }
	WasapiOutput(const WasapiOutput &) = delete;
	WasapiOutput &operator=(const WasapiOutput &) = delete;

	bool Open(const std::wstring &selector, WasapiOpenInfo &info, std::wstring &error);
	void Close();

	HANDLE Event() const { return event_; }
	HRESULT StartClient() const { return client_ ? client_->Start() : E_FAIL; }
	HRESULT StopClient() const { return client_ ? client_->Stop() : S_OK; }
	HRESULT Padding(UINT32 &padding) const;
	HRESULT GetBuffer(UINT32 frames, BYTE **data) const;
	HRESULT ReleaseBuffer(UINT32 frames) const;

	const WasapiFormat &Format() const { return info_.format; }
	const WasapiOpenInfo &Info() const { return info_; }

private:
	Microsoft::WRL::ComPtr<IMMDeviceEnumerator> enumerator_;
	Microsoft::WRL::ComPtr<IMMDevice> device_;
	Microsoft::WRL::ComPtr<IAudioClient> client_;
	Microsoft::WRL::ComPtr<IAudioRenderClient> render_;
	WAVEFORMATEX *mix_format_ = nullptr;
	HANDLE event_ = nullptr;
	WasapiOpenInfo info_;
};

} // namespace xrs
