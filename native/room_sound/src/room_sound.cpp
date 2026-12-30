#include "room_sound.h"

#include "dsp.h"
#include "fill_control.h"
#include "sound_block.h"
#include "wasapi_output.h"

#include <windows.h>
#include <avrt.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>
#include <new>
#include <string>
#include <thread>
#include <vector>

namespace {

using xrs::Config;
using xrs::Engine;
using xrs::EngineStatus;
using xrs::PushRing;
using xrs::Room;
using xrs::Vec3;
using xrs::WasapiOpenInfo;
using xrs::WasapiOutput;

constexpr uint32_t kConfigSlots = 8;

float ClampFinite(float value, float low, float high, float fallback) {
	if (!std::isfinite(value))
		return fallback;
	return std::clamp(value, low, high);
}

bool FiniteVec(rs_vec3 value) {
	return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

Vec3 ToVec(rs_vec3 value) {
	return {value.x, value.y, value.z};
}

template <typename T>
class SnapshotStore {
public:
	explicit SnapshotStore(const T &initial) {
		for (T &slot : slots_)
			slot = initial;
	}

	template <typename Fn>
	void Update(Fn &&mutate) {
		std::lock_guard<std::mutex> lock(writer_);
		uint32_t old = live_.load(std::memory_order_acquire);
		uint32_t chosen = old;
		for (;;) {
			for (uint32_t attempt = 1; attempt < kConfigSlots; ++attempt) {
				uint32_t candidate = (old + attempt) % kConfigSlots;
				if (users_[candidate].load(std::memory_order_acquire) == 0) {
					chosen = candidate;
					break;
				}
			}
			if (chosen != old)
				break;
			std::this_thread::yield();
		}
		slots_[chosen] = slots_[old];
		mutate(slots_[chosen]);
		live_.store(chosen, std::memory_order_release);
	}

	void Read(T &out) const {
		for (;;) {
			uint32_t index = live_.load(std::memory_order_acquire);
			users_[index].fetch_add(1, std::memory_order_acq_rel);
			if (live_.load(std::memory_order_acquire) == index) {
				out = slots_[index];
				users_[index].fetch_sub(1, std::memory_order_release);
				return;
			}
			users_[index].fetch_sub(1, std::memory_order_release);
		}
	}

private:
	T slots_[kConfigSlots];
	mutable std::atomic<uint32_t> users_[kConfigSlots] = {};
	std::atomic<uint32_t> live_{0};
	std::mutex writer_;
};

void CopyCString(const std::string &text, char *buffer, uint32_t bytes) {
	if (!buffer || bytes == 0)
		return;
	size_t count = std::min<size_t>(text.size(), static_cast<size_t>(bytes - 1));
	if (count > 0)
		std::memcpy(buffer, text.data(), count);
	buffer[count] = '\0';
}

void WriteOutputFormat(const xrs::WasapiFormat &format, BYTE *destination, const float *source,
		uint32_t frames) {
	if (!destination || !source || frames == 0)
		return;
	std::memset(destination, 0, static_cast<size_t>(frames) * format.block_align);
	uint32_t source_channels = std::max(1u, static_cast<uint32_t>(format.channels));
	uint32_t valid_bits = std::min(format.valid_bits, static_cast<uint16_t>(format.bits));
	if (valid_bits == 0)
		valid_bits = format.bits;
	double pcm_scale = valid_bits >= 32u ? 2147483647.0
			: static_cast<double>((1ull << (valid_bits - 1u)) - 1ull);
	uint32_t pcm_shift = format.bits > valid_bits ? format.bits - valid_bits : 0u;
	uint32_t sample_bytes = format.bits / 8u;
	for (uint32_t i = 0; i < frames; ++i) {
		float left = source[i * source_channels];
		float right = source_channels >= 2u ? source[i * source_channels + 1u] : left;
		if (!std::isfinite(left))
			left = 0.0f;
		if (!std::isfinite(right))
			right = 0.0f;
		left = std::clamp(left, -1.0f, 1.0f);
		right = std::clamp(right, -1.0f, 1.0f);
		BYTE *frame = destination + static_cast<size_t>(i) * format.block_align;
		uint32_t written_channels = std::min<uint32_t>(2u, format.channels);
		float values[2] = {left, right};
		if (format.is_float) {
			for (uint32_t channel = 0; channel < written_channels; ++channel) {
				BYTE *target = frame + static_cast<size_t>(channel) * sample_bytes;
				std::memcpy(target, &values[channel], sizeof(float));
			}
		} else {
			for (uint32_t channel = 0; channel < written_channels; ++channel) {
				double scaled_value = static_cast<double>(values[channel]) * pcm_scale;
				int64_t rounded = static_cast<int64_t>(std::llround(scaled_value));
				rounded = std::clamp<int64_t>(rounded, -2147483647LL, 2147483647LL);
				uint32_t packed = static_cast<uint32_t>(static_cast<int32_t>(rounded)) << pcm_shift;
				BYTE *target = frame + static_cast<size_t>(channel) * sample_bytes;
				for (uint32_t byte = 0; byte < sample_bytes; ++byte)
					target[byte] = static_cast<BYTE>((packed >> (byte * 8u)) & 0xFFu);
			}
		}
	}
}

} // namespace

struct rs_handle {
	SnapshotStore<Config> config;
	Engine engine;
	PushRing push[RS_MAX_GAMES];
	std::mutex push_mutex[RS_MAX_GAMES];
	std::mutex render_mutex;
	std::mutex control_mutex;
	std::mutex open_mutex;
	std::condition_variable open_cv;
	std::mutex text_mutex;
	std::thread audio_thread;
	std::thread monitor_thread;

	std::string device_name;
	std::string problem;
	std::wstring device_selector;
	std::wstring active_signature;
	bool open_done = false;
	bool open_ok = false;

	std::atomic<bool> stop_requested{false};
	std::atomic<bool> reopen_requested{false};
	std::atomic<bool> running{false};
	std::atomic<bool> offline{false};

	std::atomic<double> wait_ms{0.0};
	std::atomic<double> target_wait_ms{0.0};
	std::atomic<double> output_period_ms{0.0};
	std::atomic<uint64_t> gaps{0};
	std::atomic<uint64_t> frames_rendered{0};
	std::atomic<float> peak{0.0f};
	std::atomic<uint32_t> sample_rate{48000};
	std::atomic<uint32_t> channels{2};
	std::atomic<uint32_t> period_frames{480};
	std::atomic<uint32_t> active_streams{0};
	std::atomic<uint32_t> reopens{0};
	std::atomic<uint32_t> using_client3{0};
	std::atomic<uint32_t> playing_games{0};

	explicit rs_handle(const Config &initial) : config(initial) {
		engine.ConfigureOutput(48000, 2, 480);
		EngineStatus status = engine.Status();
		PublishStatus(status);
	}

	~rs_handle() {
		for (PushRing &ring : push) {
			float *data = ring.data.exchange(nullptr, std::memory_order_acq_rel);
			delete[] data;
		}
	}

	void SetText(std::string &field, const std::string &value) {
		std::lock_guard<std::mutex> lock(text_mutex);
		field = value;
	}

	void SetProblem(const std::string &value) {
		SetText(problem, value);
	}

	void SetDeviceName(const std::string &value) {
		SetText(device_name, value);
	}

	void PublishStatus(const EngineStatus &status) {
		wait_ms.store(status.wait_ms, std::memory_order_relaxed);
		target_wait_ms.store(status.target_wait_ms, std::memory_order_relaxed);
		output_period_ms.store(status.output_period_ms, std::memory_order_relaxed);
		gaps.store(status.gaps, std::memory_order_relaxed);
		frames_rendered.store(status.frames_rendered, std::memory_order_relaxed);
		peak.store(status.peak, std::memory_order_relaxed);
		sample_rate.store(status.sample_rate, std::memory_order_relaxed);
		channels.store(status.channels, std::memory_order_relaxed);
		period_frames.store(status.period_frames, std::memory_order_relaxed);
		active_streams.store(status.active_streams, std::memory_order_relaxed);
		playing_games.store(status.playing_games, std::memory_order_relaxed);
	}

	void ResetSessionStatus() {
		wait_ms.store(0.0, std::memory_order_relaxed);
		target_wait_ms.store(0.0, std::memory_order_relaxed);
		output_period_ms.store(0.0, std::memory_order_relaxed);
		gaps.store(0, std::memory_order_relaxed);
		frames_rendered.store(0, std::memory_order_relaxed);
		peak.store(0.0f, std::memory_order_relaxed);
		active_streams.store(0, std::memory_order_relaxed);
		playing_games.store(0, std::memory_order_relaxed);
		reopens.store(0, std::memory_order_relaxed);
		using_client3.store(0, std::memory_order_relaxed);
	}

	void StopLocked() {
		stop_requested.store(true, std::memory_order_release);
		reopen_requested.store(false, std::memory_order_release);
		if (monitor_thread.joinable())
			monitor_thread.join();
		if (audio_thread.joinable())
			audio_thread.join();
		stop_requested.store(false, std::memory_order_release);
		running.store(false, std::memory_order_release);
		offline.store(false, std::memory_order_release);
	}

	void ResetPushRings() {
		for (uint32_t game = 0; game < RS_MAX_GAMES; ++game) {
			std::lock_guard<std::mutex> lock(push_mutex[game]);
			push[game].read.store(0, std::memory_order_release);
			push[game].written.store(0, std::memory_order_release);
			push[game].rate.store(48000, std::memory_order_release);
		}
	}

	void SignalOpen(bool ok) {
		std::lock_guard<std::mutex> lock(open_mutex);
		open_done = true;
		open_ok = ok;
		open_cv.notify_all();
	}

	bool WaitUntilStopped(int milliseconds) {
		for (int elapsed = 0; elapsed < milliseconds; elapsed += 10) {
			if (stop_requested.load(std::memory_order_acquire))
				return true;
			Sleep(10);
		}
		return stop_requested.load(std::memory_order_acquire);
	}

	void MonitorMain() {
		HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
		bool uninit = init == S_OK;
		std::wstring last_signature;
		{
			std::lock_guard<std::mutex> lock(text_mutex);
			last_signature = active_signature;
		}
		while (!stop_requested.load(std::memory_order_acquire)) {
			std::wstring selector;
			{
				std::lock_guard<std::mutex> lock(text_mutex);
				selector = device_selector;
			}
			xrs::DeviceProbe probe = xrs::ProbeDevice(selector);
			std::wstring opened_signature;
			{
				std::lock_guard<std::mutex> lock(text_mutex);
				opened_signature = active_signature;
			}
			if (opened_signature != last_signature) {
				last_signature = opened_signature;
			} else if (probe.signature != last_signature) {
				last_signature = probe.signature;
				reopen_requested.store(true, std::memory_order_release);
			}
			for (int i = 0; i < 15 && !stop_requested.load(std::memory_order_acquire); ++i)
				Sleep(10);
		}
		if (uninit)
			CoUninitialize();
	}

	void AudioMain() {
		HRESULT init = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
		bool uninit = init == S_OK;
		DWORD task_index = 0;
		HANDLE avrt = AvSetMmThreadCharacteristicsW(L"Pro Audio", &task_index);
		if (avrt)
			AvSetMmThreadPriority(avrt, AVRT_PRIORITY_CRITICAL);

		WasapiOutput output;
		WasapiOpenInfo open_info;
		std::wstring error;
		bool first_attempt = true;
		bool opened_once = false;

		while (!stop_requested.load(std::memory_order_acquire)) {
			std::wstring selector;
			{
				std::lock_guard<std::mutex> lock(text_mutex);
				selector = device_selector;
			}
			if (!output.Open(selector, open_info, error)) {
				std::string text = xrs::WideToUtf8(error);
				SetProblem(text.empty() ? "cannot open the playback device" : text);
				SetDeviceName("");
				if (first_attempt) {
					SignalOpen(false);
					break;
				}
				if (WaitUntilStopped(100))
					break;
				continue;
			}
			first_attempt = false;
			SetProblem("");
			SetDeviceName(xrs::WideToUtf8(open_info.friendly_name));
			{
				std::lock_guard<std::mutex> lock(text_mutex);
				active_signature = open_info.signature;
			}
			using_client3.store(open_info.using_client3 ? 1u : 0u, std::memory_order_relaxed);
			sample_rate.store(open_info.format.rate, std::memory_order_relaxed);
			channels.store(open_info.format.channels, std::memory_order_relaxed);
			period_frames.store(open_info.period_frames, std::memory_order_relaxed);
			output_period_ms.store(static_cast<double>(open_info.period_frames) /
					static_cast<double>(open_info.format.rate) * 1000.0, std::memory_order_relaxed);

			{
				std::lock_guard<std::mutex> lock(render_mutex);
				engine.ConfigureOutput(open_info.format.rate, open_info.format.channels,
						open_info.period_frames);
				PublishStatus(engine.Status());
			}

			uint32_t render_capacity = std::max(open_info.buffer_frames, open_info.period_frames);
			std::vector<float> render_buffer(
					static_cast<size_t>(render_capacity) * open_info.format.channels, 0.0f);

			// Prime one period of silence so the endpoint never starts with an underrun.
			UINT32 prefill = std::min(open_info.buffer_frames, open_info.period_frames);
			if (prefill > 0) {
				BYTE *destination = nullptr;
				HRESULT hr = output.GetBuffer(prefill, &destination);
				if (SUCCEEDED(hr)) {
					WriteOutputFormat(open_info.format, destination, render_buffer.data(), prefill);
					output.ReleaseBuffer(prefill);
				}
			}
			HRESULT hr = output.StartClient();
			if (FAILED(hr)) {
				SetProblem("cannot start the audio stream (" + xrs::WideToUtf8(xrs::HResultText(hr)) + ")");
				output.Close();
				if (!opened_once) {
					SignalOpen(false);
					break;
				}
				if (WaitUntilStopped(100))
					break;
				continue;
			}
			reopen_requested.store(false, std::memory_order_release);
			if (!opened_once) {
				opened_once = true;
				SignalOpen(true);
			} else {
				reopens.fetch_add(1, std::memory_order_relaxed);
			}

			xrs::FillControl fill(open_info.period_frames, open_info.format.rate);
			auto last_wake = std::chrono::steady_clock::now();
			double fill_clock_ms = 0.0;
			while (!stop_requested.load(std::memory_order_acquire) &&
					!reopen_requested.load(std::memory_order_acquire)) {
				DWORD wait = WaitForSingleObject(output.Event(), 50);
				if (wait == WAIT_FAILED) {
					SetProblem("waiting for the audio device failed");
					break;
				}
				auto wake = std::chrono::steady_clock::now();
				double since_last_ms = std::chrono::duration<double, std::milli>(wake - last_wake).count();
				last_wake = wake;
				fill_clock_ms += since_last_ms;
				UINT32 padding = 0;
				hr = output.Padding(padding);
				if (FAILED(hr)) {
					SetProblem("the audio device was lost (" + xrs::WideToUtf8(xrs::HResultText(hr)) + ")");
					break;
				}
				fill.Observe(fill_clock_ms, since_last_ms, padding);
				UINT32 target_fill = std::min(open_info.buffer_frames,
						open_info.period_frames * fill.TargetPeriods());
				if (padding >= target_fill)
					continue;
				UINT32 to_write = std::min(target_fill - padding,
						open_info.buffer_frames - padding);
				if (to_write == 0)
					continue;
				EngineStatus status;
				{
					std::lock_guard<std::mutex> lock(render_mutex);
					Config current;
					this->config.Read(current);
					engine.Render(current, push, to_write, render_buffer.data());
					status = engine.Status();
				}
				BYTE *destination = nullptr;
				hr = output.GetBuffer(to_write, &destination);
				if (FAILED(hr)) {
					SetProblem("the audio buffer is unavailable (" + xrs::WideToUtf8(xrs::HResultText(hr)) + ")");
					break;
				}
				WriteOutputFormat(open_info.format, destination, render_buffer.data(), to_write);
				hr = output.ReleaseBuffer(to_write);
				if (FAILED(hr)) {
					SetProblem("the audio buffer was rejected (" + xrs::WideToUtf8(xrs::HResultText(hr)) + ")");
					break;
				}
				PublishStatus(status);
			}
			output.Close();
			if (stop_requested.load(std::memory_order_acquire))
				break;
			reopen_requested.store(false, std::memory_order_release);
			SetProblem("the playback device changed, reconnecting");
			if (WaitUntilStopped(60))
				break;
		}

		output.Close();
		if (avrt)
			AvRevertMmThreadCharacteristics(avrt);
		if (uninit)
			CoUninitialize();
	}
};

namespace {

rs_handle *AsHandle(void *pointer) {
	return static_cast<rs_handle *>(pointer);
}

void PublishOfflineStatus(rs_handle *handle) {
	handle->PublishStatus(handle->engine.Status());
}

} // namespace

extern "C" {

RS_API const char *rs_version(void) {
#ifdef XRCADE_ROOM_SOUND_VERSION
	return XRCADE_ROOM_SOUND_VERSION;
#else
	return "1.0.0";
#endif
}

RS_API const char *rs_result_text(int result) {
	switch (result) {
	case RS_OK: return "ok";
	case RS_ERR_ARGUMENT: return "invalid argument";
	case RS_ERR_STATE: return "invalid state";
	case RS_ERR_DEVICE: return "audio device failed";
	case RS_ERR_NOT_FOUND: return "not found";
	case RS_ERR_FORMAT: return "unsupported format";
	case RS_ERR_MEMORY: return "out of memory";
	case RS_ERR_IO: return "I/O error";
	default: return "unknown error";
	}
}

RS_API rs_handle *rs_create(void) {
	Config config;
	xrs::DefaultConfig(config);
	auto *handle = new (std::nothrow) rs_handle(config);
	return handle;
}

RS_API void rs_destroy(rs_handle *handle) {
	if (!handle)
		return;
	{
		std::lock_guard<std::mutex> lock(handle->control_mutex);
		handle->StopLocked();
	}
	delete handle;
}

RS_API int rs_start(rs_handle *handle, const char *device_utf8) {
	if (!handle)
		return RS_ERR_ARGUMENT;
	std::lock_guard<std::mutex> lock(handle->control_mutex);
	handle->StopLocked();
	handle->ResetPushRings();
	{
		std::lock_guard<std::mutex> text_lock(handle->text_mutex);
		handle->device_selector = xrs::Utf8ToWide(device_utf8);
		handle->device_name.clear();
		handle->problem.clear();
		handle->active_signature.clear();
	}
	handle->ResetSessionStatus();
	handle->reopen_requested.store(false, std::memory_order_release);
	{
		std::lock_guard<std::mutex> render_lock(handle->render_mutex);
		handle->engine.Reset();
	}
	{
		std::lock_guard<std::mutex> open_lock(handle->open_mutex);
		handle->open_done = false;
		handle->open_ok = false;
	}
	handle->stop_requested.store(false, std::memory_order_release);
	handle->offline.store(false, std::memory_order_release);
	handle->running.store(true, std::memory_order_release);
	handle->audio_thread = std::thread(&rs_handle::AudioMain, handle);
	bool open_done = false;
	bool open_ok = false;
	{
		std::unique_lock<std::mutex> open_lock(handle->open_mutex);
		handle->open_cv.wait_for(open_lock, std::chrono::seconds(2),
				[&] { return handle->open_done; });
		open_done = handle->open_done;
		open_ok = handle->open_ok;
	}
	if (!open_done) {
		handle->SetProblem("timed out opening the playback device");
		handle->StopLocked();
		return RS_ERR_DEVICE;
	}
	if (!open_ok) {
		handle->StopLocked();
		std::string problem;
		{
			std::lock_guard<std::mutex> text_lock(handle->text_mutex);
			problem = handle->problem;
		}
		return problem.find("not found") != std::string::npos ? RS_ERR_NOT_FOUND : RS_ERR_DEVICE;
	}
	if (!handle->monitor_thread.joinable())
		handle->monitor_thread = std::thread(&rs_handle::MonitorMain, handle);
	return RS_OK;
}

RS_API int rs_start_offline(rs_handle *handle, uint32_t sample_rate, uint32_t channels,
		uint32_t period_frames) {
	if (!handle || sample_rate < RS_RATE_MIN || sample_rate > RS_RATE_MAX || channels == 0 ||
			channels > 64)
		return RS_ERR_ARGUMENT;
	std::lock_guard<std::mutex> lock(handle->control_mutex);
	handle->StopLocked();
	handle->ResetPushRings();
	if (period_frames == 0)
		period_frames = std::max(16u, sample_rate / 100u);
	period_frames = std::clamp(period_frames, 16u, sample_rate / 2u);
	handle->ResetSessionStatus();
	{
		std::lock_guard<std::mutex> render_lock(handle->render_mutex);
		handle->engine.ConfigureOutput(sample_rate, channels, period_frames);
		PublishOfflineStatus(handle);
	}
	handle->offline.store(true, std::memory_order_release);
	handle->running.store(true, std::memory_order_release);
	handle->SetDeviceName("offline");
	handle->SetProblem("");
	return RS_OK;
}

RS_API int rs_render_offline(rs_handle *handle, float *interleaved_out, uint32_t frames) {
	if (!handle || !interleaved_out || frames == 0)
		return RS_ERR_ARGUMENT;
	if (!handle->offline.load(std::memory_order_acquire) ||
			!handle->running.load(std::memory_order_acquire))
		return RS_ERR_STATE;
	std::lock_guard<std::mutex> lock(handle->render_mutex);
	Config config;
	handle->config.Read(config);
	handle->engine.Render(config, handle->push, frames, interleaved_out);
	PublishOfflineStatus(handle);
	return static_cast<int>(std::min<uint32_t>(frames, static_cast<uint32_t>(INT32_MAX)));
}

RS_API int rs_stop(rs_handle *handle) {
	if (!handle)
		return RS_ERR_ARGUMENT;
	std::lock_guard<std::mutex> lock(handle->control_mutex);
	handle->StopLocked();
	return RS_OK;
}

RS_API int rs_list_devices(rs_device_info *devices, uint32_t capacity) {
	std::vector<xrs::DeviceListEntry> listed;
	int count = xrs::ListRenderDevices(listed);
	if (count < 0)
		return RS_ERR_DEVICE;
	if (devices && capacity > 0) {
		uint32_t copy = std::min<uint32_t>(capacity, static_cast<uint32_t>(listed.size()));
		for (uint32_t i = 0; i < copy; ++i) {
			std::memset(&devices[i], 0, sizeof(devices[i]));
			devices[i].default_device = listed[i].default_device ? 1u : 0u;
			devices[i].sample_rate = listed[i].sample_rate;
			devices[i].channels = listed[i].channels;
			devices[i].period_frames = listed[i].period_frames;
			CopyCString(xrs::WideToUtf8(listed[i].id), devices[i].id,
					static_cast<uint32_t>(sizeof(devices[i].id)));
			CopyCString(xrs::WideToUtf8(listed[i].name), devices[i].name,
					static_cast<uint32_t>(sizeof(devices[i].name)));
		}
	}
	return static_cast<int>(listed.size());
}

RS_API int rs_set_preset(rs_handle *handle, rs_preset preset) {
	if (!handle || preset < RS_PRESET_OFF || preset > RS_PRESET_LARGE_HALL)
		return RS_ERR_ARGUMENT;
	handle->config.Update([&](Config &config) {
		config.room = xrs::PresetRoom(preset);
	});
	return RS_OK;
}

RS_API int rs_set_room(rs_handle *handle, const rs_room *room) {
	if (!handle || !room)
		return RS_ERR_ARGUMENT;
	Config sanitized;
	xrs::DefaultConfig(sanitized);
	Room &target = sanitized.room;
	target.size_x = ClampFinite(room->size_x, 0.5f, 200.0f, 14.0f);
	target.size_y = ClampFinite(room->size_y, 0.5f, 200.0f, 3.2f);
	target.size_z = ClampFinite(room->size_z, 0.5f, 200.0f, 10.0f);
	target.wall_damping_x = ClampFinite(room->wall_damping_x, 0.0f, 0.98f, 0.5f);
	target.wall_damping_y = ClampFinite(room->wall_damping_y, 0.0f, 0.98f, 0.6f);
	target.wall_damping_z = ClampFinite(room->wall_damping_z, 0.0f, 0.98f, 0.85f);
	target.reverb_bass_seconds = ClampFinite(room->reverb_bass_seconds, 0.05f, 10.0f, 0.55f);
	target.reverb_treble_seconds = ClampFinite(room->reverb_treble_seconds, 0.05f, 10.0f, 0.45f);
	target.early_gain = ClampFinite(room->early_gain, 0.0f, 2.0f, 0.7f);
	target.late_gain = ClampFinite(room->late_gain, 0.0f, 2.0f, 0.85f);
	target.wet_gain = ClampFinite(room->wet_gain, 0.0f, 2.0f, 0.105f);
	target.bass_shelf_gain = ClampFinite(room->bass_shelf_gain, 0.1f, 4.0f, 1.4f);
	target.bass_shelf_hz = ClampFinite(room->bass_shelf_hz, 30.0f, 4000.0f, 160.0f);
	target.predelay_ms = ClampFinite(room->predelay_ms, 0.0f, 80.0f, 6.0f);
	handle->config.Update([&](Config &config) {
		config.room = target;
	});
	return RS_OK;
}

RS_API int rs_set_listener(rs_handle *handle, rs_vec3 position, rs_vec3 forward, rs_vec3 up) {
	if (!handle || !FiniteVec(position) || !FiniteVec(forward) || !FiniteVec(up))
		return RS_ERR_ARGUMENT;
	handle->config.Update([&](Config &config) {
		config.listener_position = ToVec(position);
		config.listener_forward = ToVec(forward);
		config.listener_up = ToVec(up);
	});
	return RS_OK;
}

RS_API int rs_set_speakers(rs_handle *handle, uint32_t game, const rs_speaker *left,
		const rs_speaker *right) {
	if (!handle || game >= RS_MAX_GAMES || !left || !right ||
			!FiniteVec(left->position) || !FiniteVec(left->direction) ||
			!FiniteVec(right->position) || !FiniteVec(right->direction))
		return RS_ERR_ARGUMENT;
	handle->config.Update([&](Config &config) {
		config.speakers[game][0].position = ToVec(left->position);
		config.speakers[game][0].direction = ToVec(left->direction);
		config.speakers[game][1].position = ToVec(right->position);
		config.speakers[game][1].direction = ToVec(right->direction);
	});
	return RS_OK;
}

RS_API int rs_set_cabinet(rs_handle *handle, uint32_t game, rs_vec3 left_position,
		rs_vec3 right_position, rs_vec3 direction) {
	if (!handle || game >= RS_MAX_GAMES || !FiniteVec(left_position) ||
			!FiniteVec(right_position) || !FiniteVec(direction))
		return RS_ERR_ARGUMENT;
	handle->config.Update([&](Config &config) {
		config.speakers[game][0].position = ToVec(left_position);
		config.speakers[game][0].direction = ToVec(direction);
		config.speakers[game][1].position = ToVec(right_position);
		config.speakers[game][1].direction = ToVec(direction);
	});
	return RS_OK;
}

RS_API int rs_set_game_volume(rs_handle *handle, uint32_t game, float volume) {
	if (!handle || game >= RS_MAX_GAMES || !std::isfinite(volume))
		return RS_ERR_ARGUMENT;
	float clamped = std::clamp(volume, 0.0f, 1.0f);
	handle->config.Update([&](Config &config) {
		config.game_volume[game] = clamped;
	});
	return RS_OK;
}

RS_API int rs_set_master_volume(rs_handle *handle, float volume) {
	if (!handle || !std::isfinite(volume))
		return RS_ERR_ARGUMENT;
	float clamped = std::clamp(volume, 0.0f, 1.0f);
	handle->config.Update([&](Config &config) {
		config.master_volume = clamped;
	});
	return RS_OK;
}

RS_API int rs_set_reach(rs_handle *handle, uint32_t game, float reach) {
	if (!handle || game >= RS_MAX_GAMES || !std::isfinite(reach))
		return RS_ERR_ARGUMENT;
	float clamped = std::clamp(reach, RS_REACH_MIN, RS_REACH_MAX);
	handle->config.Update([&](Config &config) {
		config.reach[game] = clamped;
	});
	return RS_OK;
}

RS_API int rs_set_distance_delay(rs_handle *handle, uint32_t enabled) {
	if (!handle)
		return RS_ERR_ARGUMENT;
	handle->config.Update([&](Config &config) {
		config.distance_delay = enabled ? 1u : 0u;
	});
	return RS_OK;
}

RS_API int rs_set_delay(rs_handle *handle, uint32_t game, float delay_ms) {
	if (!handle || game >= RS_MAX_GAMES || !std::isfinite(delay_ms))
		return RS_ERR_ARGUMENT;
	float clamped = std::clamp(delay_ms, 0.0f, RS_DELAY_MAX_MS);
	handle->config.Update([&](Config &config) {
		config.delay_ms[game] = clamped;
	});
	return RS_OK;
}

RS_API int rs_set_shared_memory(rs_handle *handle, uint32_t game, uint32_t pid) {
	if (!handle || game >= RS_MAX_GAMES)
		return RS_ERR_ARGUMENT;
	handle->config.Update([&](Config &config) {
		config.shared_pid[game] = pid;
	});
	return RS_OK;
}

RS_API int rs_push_stereo(rs_handle *handle, uint32_t game, const float *interleaved,
		uint32_t frames, uint32_t rate) {
	if (!handle || game >= RS_MAX_GAMES || !interleaved || frames == 0 ||
			rate < RS_RATE_MIN || rate > RS_RATE_MAX)
		return RS_ERR_ARGUMENT;
	PushRing &ring = handle->push[game];
	std::lock_guard<std::mutex> lock(handle->push_mutex[game]);
	float *data = ring.data.load(std::memory_order_acquire);
	if (!data) {
		data = new (std::nothrow) float[static_cast<size_t>(xrs::kPushFrames) * 2u];
		if (!data)
			return RS_ERR_MEMORY;
		ring.data.store(data, std::memory_order_release);
	}
	ring.rate.store(rate, std::memory_order_release);
	uint64_t written = ring.written.load(std::memory_order_relaxed);
	uint64_t read = ring.read.load(std::memory_order_acquire);
	uint64_t used = written > read ? written - read : 0;
	if (used >= xrs::kPushFrames)
		return 0;
	uint32_t free_frames = static_cast<uint32_t>(xrs::kPushFrames - used);
	uint32_t accepted = std::min(frames, free_frames);
	uint64_t mask = xrs::kPushFrames - 1u;
	for (uint32_t i = 0; i < accepted; ++i) {
		uint64_t slot = ((written + i) & mask) * 2u;
		data[slot] = interleaved[static_cast<size_t>(i) * 2u];
		data[slot + 1] = interleaved[static_cast<size_t>(i) * 2u + 1u];
	}
	ring.written.store(written + accepted, std::memory_order_release);
	return static_cast<int>(accepted);
}

RS_API int rs_get_status(rs_handle *handle, rs_status *status) {
	if (!handle || !status)
		return RS_ERR_ARGUMENT;
	rs_status result = {};
	result.wait_ms = handle->wait_ms.load(std::memory_order_relaxed);
	result.target_wait_ms = handle->target_wait_ms.load(std::memory_order_relaxed);
	result.output_period_ms = handle->output_period_ms.load(std::memory_order_relaxed);
	result.gaps = handle->gaps.load(std::memory_order_relaxed);
	result.frames_rendered = handle->frames_rendered.load(std::memory_order_relaxed);
	result.peak = handle->peak.load(std::memory_order_relaxed);
	result.sample_rate = handle->sample_rate.load(std::memory_order_relaxed);
	result.channels = handle->channels.load(std::memory_order_relaxed);
	result.period_frames = handle->period_frames.load(std::memory_order_relaxed);
	result.active_streams = handle->active_streams.load(std::memory_order_relaxed);
	result.running = handle->running.load(std::memory_order_acquire) ? 1u : 0u;
	result.offline = handle->offline.load(std::memory_order_acquire) ? 1u : 0u;
	result.reopens = handle->reopens.load(std::memory_order_relaxed);
	result.using_client3 = handle->using_client3.load(std::memory_order_relaxed);
	result.playing_games = handle->playing_games.load(std::memory_order_relaxed);
	*status = result;
	return RS_OK;
}

RS_API int rs_copy_device_name(rs_handle *handle, char *buffer, uint32_t bytes) {
	if (!handle)
		return RS_ERR_ARGUMENT;
	std::lock_guard<std::mutex> lock(handle->text_mutex);
	if (!buffer || bytes == 0)
		return static_cast<int>(handle->device_name.size() + 1);
	CopyCString(handle->device_name, buffer, bytes);
	return static_cast<int>(std::strlen(buffer));
}

RS_API int rs_copy_problem(rs_handle *handle, char *buffer, uint32_t bytes) {
	if (!handle)
		return RS_ERR_ARGUMENT;
	std::lock_guard<std::mutex> lock(handle->text_mutex);
	if (!buffer || bytes == 0)
		return static_cast<int>(handle->problem.size() + 1);
	CopyCString(handle->problem, buffer, bytes);
	return static_cast<int>(std::strlen(buffer));
}

} // extern "C"
