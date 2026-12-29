#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include "game_sound.h"

#include <windows.h>

#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <mmdeviceapi.h>
#include <wrl/client.h>
#include <wrl/implements.h>

using Microsoft::WRL::ComPtr;

namespace godot {

static constexpr size_t kMostBytes = 48000 * 8 / 2; // half a second: nobody reads any more

class Activation : public Microsoft::WRL::RuntimeClass<Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::ClassicCom>,
						   Microsoft::WRL::FtmBase, IActivateAudioInterfaceCompletionHandler> {
public:
	HANDLE done = CreateEventW(nullptr, FALSE, FALSE, nullptr);
	~Activation() { CloseHandle(done); }
	STDMETHODIMP ActivateCompleted(IActivateAudioInterfaceAsyncOperation *) override {
		SetEvent(done);
		return S_OK;
	}
};

void GameSound::open(int process_id) {
	close();
	problem = "";
	running = true;
	thread = std::thread(&GameSound::run, this, process_id);
}

void GameSound::close() {
	running = false;
	if (thread.joinable())
		thread.join();
	recorded.clear();
}

PackedByteArray GameSound::read() {
	std::lock_guard lock(mutex);
	PackedByteArray out;
	if (!recorded.empty()) {
		out.resize(int64_t(recorded.size()));
		memcpy(out.ptrw(), recorded.data(), recorded.size());
		recorded.clear();
	}
	return out;
}

String GameSound::get_problem() {
	std::lock_guard lock(mutex);
	return problem;
}

void GameSound::fail(const char *step, long code) {
	std::lock_guard lock(mutex);
	problem = String(step) + " failed: 0x" + String::num_uint64(uint32_t(code), 16);
}

void GameSound::run(int process_id) {
	CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	[&] {
		AUDIOCLIENT_ACTIVATION_PARAMS params = {};
		params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
		params.ProcessLoopbackParams.TargetProcessId = DWORD(process_id);
		params.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
		PROPVARIANT blob = {};
		blob.vt = VT_BLOB;
		blob.blob.cbSize = sizeof(params);
		blob.blob.pBlobData = reinterpret_cast<BYTE *>(&params);

		auto activation = Microsoft::WRL::Make<Activation>();
		ComPtr<IActivateAudioInterfaceAsyncOperation> operation;
		HRESULT hr = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient), &blob,
				activation.Get(), &operation);
		if (FAILED(hr))
			return fail("asking for the sound", hr);
		if (WaitForSingleObject(activation->done, 5000) != WAIT_OBJECT_0)
			return fail("waiting for the sound", E_ABORT);
		HRESULT result = E_FAIL;
		ComPtr<IUnknown> unknown;
		ComPtr<IAudioClient> client;
		hr = operation->GetActivateResult(&result, &unknown);
		if (FAILED(hr) || FAILED(result) || FAILED(unknown.As(&client)))
			return fail("opening the sound", FAILED(hr) ? hr : result);

		WAVEFORMATEX format = {};
		format.wFormatTag = WAVE_FORMAT_IEEE_FLOAT;
		format.nChannels = 2;
		format.nSamplesPerSec = 48000;
		format.wBitsPerSample = 32;
		format.nBlockAlign = 8;
		format.nAvgBytesPerSec = 48000 * 8;
		hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED,
				AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM,
				200000, 0, &format, nullptr);
		if (FAILED(hr))
			return fail("setting up the sound", hr);
		HANDLE ready = CreateEventW(nullptr, FALSE, FALSE, nullptr);
		ComPtr<IAudioCaptureClient> capture;
		client->SetEventHandle(ready);
		hr = client->GetService(IID_PPV_ARGS(&capture));
		if (SUCCEEDED(hr))
			hr = client->Start();
		if (FAILED(hr))
			fail("starting the sound", hr);
		while (SUCCEEDED(hr) && running) {
			if (WaitForSingleObject(ready, 100) != WAIT_OBJECT_0)
				continue;
			UINT32 waiting = 0;
			while (SUCCEEDED(hr = capture->GetNextPacketSize(&waiting)) && waiting > 0) {
				BYTE *data = nullptr;
				UINT32 frames = 0;
				DWORD flags = 0;
				if (FAILED(hr = capture->GetBuffer(&data, &frames, &flags, nullptr, nullptr)))
					break;
				{
					std::lock_guard lock(mutex);
					if (recorded.size() > kMostBytes)
						recorded.clear();
					if (flags & AUDCLNT_BUFFERFLAGS_SILENT)
						recorded.insert(recorded.end(), size_t(frames) * 8, 0);
					else
						recorded.insert(recorded.end(), data, data + size_t(frames) * 8);
				}
				capture->ReleaseBuffer(frames);
			}
			if (FAILED(hr))
				fail("recording the sound", hr);
		}
		client->Stop();
		CloseHandle(ready);
	}();
	CoUninitialize();
}

void GameSound::_bind_methods() {
	ClassDB::bind_method(D_METHOD("open", "process_id"), &GameSound::open);
	ClassDB::bind_method(D_METHOD("close"), &GameSound::close);
	ClassDB::bind_method(D_METHOD("read"), &GameSound::read);
	ClassDB::bind_method(D_METHOD("get_problem"), &GameSound::get_problem);
}

} // namespace godot
