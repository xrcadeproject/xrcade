#include "video.h"

#include <codecapi.h>
#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <wmcodecdsp.h>

#include <godot_cpp/classes/rendering_server.hpp>
#include <godot_cpp/core/class_db.hpp>

#include <algorithm>

using namespace godot;
using namespace xrstream;

namespace {
#pragma pack(push, 1)
struct PictureHeader { // little endian, in front of every coded picture
	uint8_t kind = 1; // H.264
	uint8_t key = 0;
	uint16_t width = 0, height = 0;
};
#pragma pack(pop)

constexpr LONGLONG kSecond = 10000000; // Media Foundation's unit

/// Media Foundation for the time of a thread.
struct Foundation {
	bool ok;
	Foundation() {
		CoInitializeEx(nullptr, COINIT_MULTITHREADED);
		ok = SUCCEEDED(MFStartup(MF_VERSION, MFSTARTUP_LITE));
	}
	~Foundation() {
		if (ok)
			MFShutdown();
		CoUninitialize();
	}
};

ComPtr<IMFDXGIDeviceManager> manage(ID3D11Device5 *device) {
	UINT token = 0;
	ComPtr<IMFDXGIDeviceManager> manager;
	if (FAILED(MFCreateDXGIDeviceManager(&token, &manager)) || FAILED(manager->ResetDevice(device, token)))
		return nullptr;
	return manager;
}

ComPtr<IMFMediaType> video_type(const GUID &format, int width, int height, int fps) {
	ComPtr<IMFMediaType> type;
	MFCreateMediaType(&type);
	type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
	type->SetGUID(MF_MT_SUBTYPE, format);
	type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
	if (width) {
		MFSetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, width, height);
		MFSetAttributeRatio(type.Get(), MF_MT_FRAME_RATE, fps, 1);
		MFSetAttributeRatio(type.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
	}
	return type;
}

void tell(IMFTransform *transform, const GUID &what, ULONG value, bool boolean = false) {
	ComPtr<ICodecAPI> codec;
	if (FAILED(transform->QueryInterface(IID_PPV_ARGS(&codec))))
		return;
	VARIANT v;
	VariantInit(&v);
	v.vt = boolean ? VT_BOOL : VT_UI4;
	if (boolean)
		v.boolVal = value ? VARIANT_TRUE : VARIANT_FALSE;
	else
		v.ulVal = value;
	codec->SetValue(&what, &v);
}

void wait_on_cpu(ID3D11Device5 *device, ID3D11DeviceContext *context, HANDLE event) {
	ComPtr<ID3D11Fence> done;
	ComPtr<ID3D11DeviceContext4> context4;
	context->QueryInterface(IID_PPV_ARGS(&context4));
	if (FAILED(device->CreateFence(0, D3D11_FENCE_FLAG_NONE, IID_PPV_ARGS(&done))))
		return;
	context4->Signal(done.Get(), 1);
	context->Flush();
	done->SetEventOnCompletion(1, event);
	WaitForSingleObject(event, 100);
}
} // namespace

// ---- colour conversion ---------------------------------------------------------

bool Converter::open(ID3D11Device5 *d) {
	ComPtr<ID3D11DeviceContext> immediate;
	d->GetImmediateContext(&immediate);
	kinds.Reset();
	processor.Reset();
	return SUCCEEDED(d->QueryInterface(IID_PPV_ARGS(&device))) && SUCCEEDED(immediate.As(&context));
}

bool Converter::convert(ID3D11Texture2D *from, UINT from_slice, int from_width, int from_height, ID3D11Texture2D *to, int to_width, int to_height, bool to_yuv) {
	if (!processor || from_width != width_in || from_height != height_in || to_width != width_out || to_height != height_out) {
		D3D11_VIDEO_PROCESSOR_CONTENT_DESC content = {};
		content.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
		content.InputWidth = width_in = from_width;
		content.InputHeight = height_in = from_height;
		content.OutputWidth = width_out = to_width;
		content.OutputHeight = height_out = to_height;
		content.InputFrameRate = content.OutputFrameRate = { 60, 1 };
		content.Usage = D3D11_VIDEO_USAGE_OPTIMAL_SPEED;
		processor.Reset();
		if (FAILED(device->CreateVideoProcessorEnumerator(&content, kinds.ReleaseAndGetAddressOf()))
				|| FAILED(device->CreateVideoProcessor(kinds.Get(), 0, &processor)))
			return false;
		const auto rgb = DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709, yuv = DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709;
		context->VideoProcessorSetStreamColorSpace1(processor.Get(), 0, to_yuv ? rgb : yuv);
		context->VideoProcessorSetOutputColorSpace1(processor.Get(), to_yuv ? yuv : rgb);
		context->VideoProcessorSetStreamAutoProcessingMode(processor.Get(), 0, FALSE);
		RECT in = { 0, 0, from_width, from_height }, out = { 0, 0, to_width, to_height };
		context->VideoProcessorSetStreamSourceRect(processor.Get(), 0, TRUE, &in);
		context->VideoProcessorSetStreamDestRect(processor.Get(), 0, TRUE, &out);
		context->VideoProcessorSetOutputTargetRect(processor.Get(), TRUE, &out);
	}
	D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC in = {};
	in.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
	in.Texture2D.ArraySlice = from_slice;
	D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC out = {};
	out.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
	ComPtr<ID3D11VideoProcessorInputView> source;
	ComPtr<ID3D11VideoProcessorOutputView> target;
	if (FAILED(device->CreateVideoProcessorInputView(from, kinds.Get(), &in, &source))
			|| FAILED(device->CreateVideoProcessorOutputView(to, kinds.Get(), &out, &target)))
		return false;
	D3D11_VIDEO_PROCESSOR_STREAM stream = {};
	stream.Enable = TRUE;
	stream.pInputSurface = source.Get();
	return SUCCEEDED(context->VideoProcessorBlt(processor.Get(), target.Get(), 0, 1, &stream));
}

// ---- sending -------------------------------------------------------------------

VideoSender::~VideoSender() { close(); }

void VideoSender::fail(const std::string &what) {
	std::lock_guard lock(mutex);
	problem = what;
}

String VideoSender::open(Vector2i size, int p_fps, double p_megabits) {
	close();
	width = std::clamp(size.x, 160, 4096) & ~1;
	height = std::clamp(size.y, 160, 4096) & ~1;
	fps = std::clamp(p_fps, 5, 120);
	megabits = p_megabits;
	gpu = std::make_unique<Gpu>();
	std::string wrong = gpu->open(true);
	if (wrong.empty() && (!gpu->make_fence(fence) || !gpu->import_gl(fence)))
		wrong = "a fence cannot be shared with OpenGL";
	for (auto &slot : slots)
		if (wrong.empty() && (!gpu->make_texture(slot, width, height, DXGI_FORMAT_R8G8B8A8_UNORM, false) || !gpu->import_gl(slot)))
			wrong = "a texture cannot be shared with OpenGL";
	if (!wrong.empty()) {
		close();
		return wrong.c_str();
	}
	problem.clear();
	key_wanted = false;
	running = true;
	thread = std::thread(&VideoSender::run, this);
	return "";
}

void VideoSender::close() {
	running = false;
	wake.notify_all();
	if (thread.joinable())
		thread.join();
	jobs.clear();
	coded.clear();
	for (int i = 0; i < kSlots; i++) {
		Gpu::release_gl(slots[i]);
		if (slots[i].for_vulkan)
			CloseHandle(slots[i].for_vulkan);
		slots[i].for_vulkan = nullptr;
		slots[i].d3d.Reset();
		busy[i] = false;
	}
	if (gpu)
		Gpu::release_gl(fence);
	fence = SharedFence();
	gpu.reset();
}

void VideoSender::set_megabits(double value) {
	if (std::abs(value - megabits) < 0.05 * megabits)
		return;
	megabits = value;
	rate_changed = true;
}

void VideoSender::push(const Ref<Texture2D> &texture, const RID &source) {
	if (!running || texture.is_null())
		return;
	int slot = 0;
	while (slot < kSlots && busy[slot])
		slot++;
	if (slot == kSlots) {
		skipped++;
		return;
	}
	GLuint from = GLuint(RenderingServer::get_singleton()->texture_get_native_handle(source.is_valid() ? source : texture->get_rid()));
	if (!from || !draw.begin())
		return;
	draw.copy(from, {}, slots[slot].gl, width, height);
	draw.end();
	fence.value++;
	gpu->gl_signal(fence, fence.value, &slots[slot].gl, 1);
	glFlush();
	busy[slot] = true;
	std::lock_guard lock(mutex);
	jobs.push_back({ slot, fence.value, now_us() });
	wake.notify_one();
}

Array VideoSender::read() {
	std::vector<std::vector<uint8_t>> ready;
	{
		std::lock_guard lock(mutex);
		ready.swap(coded);
	}
	Array out;
	for (auto &picture : ready) {
		PackedByteArray data;
		data.resize(int64_t(picture.size()));
		memcpy(data.ptrw(), picture.data(), picture.size());
		out.push_back(data);
	}
	return out;
}

std::string VideoSender::start_encoder() {
	auto *device = gpu->d3d();
	manager = manage(device);
	if (!manager || !converter.open(device))
		return "the graphics card cannot convert video";
	MFT_REGISTER_TYPE_INFO in = { MFMediaType_Video, MFVideoFormat_NV12 }, out = { MFMediaType_Video, MFVideoFormat_H264 };
	auto output = video_type(MFVideoFormat_H264, width, height, fps);
	output->SetUINT32(MF_MT_AVG_BITRATE, UINT32(megabits * 1e6));
	output->SetUINT32(MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_Main);
	for (UINT32 flags : { UINT32(MFT_ENUM_FLAG_HARDWARE), UINT32(MFT_ENUM_FLAG_SYNCMFT) }) {
		IMFActivate **found = nullptr;
		UINT32 count = 0;
		if (FAILED(MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, flags | MFT_ENUM_FLAG_SORTANDFILTER, &in, &out, &found, &count)))
			continue;
		for (UINT32 i = 0; i < count; i++) {
			ComPtr<IMFTransform> transform;
			ComPtr<IMFAttributes> attributes;
			UINT32 async = 0;
			// Encoders of another graphics card do not take our textures: the next one is tried.
			bool ok = !encoder && SUCCEEDED(found[i]->ActivateObject(IID_PPV_ARGS(&transform)));
			if (ok && SUCCEEDED(transform->GetAttributes(&attributes))) {
				attributes->GetUINT32(MF_TRANSFORM_ASYNC, &async);
				if (async)
					attributes->SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK, TRUE);
				attributes->SetUINT32(MF_LOW_LATENCY, TRUE);
			}
			if (ok && flags == MFT_ENUM_FLAG_HARDWARE)
				ok = SUCCEEDED(transform->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, ULONG_PTR(manager.Get())));
			if (ok) {
				tell(transform.Get(), CODECAPI_AVEncCommonRateControlMode, eAVEncCommonRateControlMode_CBR);
				tell(transform.Get(), CODECAPI_AVEncCommonMeanBitRate, ULONG(megabits * 1e6));
				tell(transform.Get(), CODECAPI_AVLowLatencyMode, TRUE, true);
				tell(transform.Get(), CODECAPI_AVEncMPVDefaultBPictureCount, 0);
				// Pictures arrive for certain, so new starts are only needed when somebody comes.
				tell(transform.Get(), CODECAPI_AVEncMPVGOPSize, ULONG(fps) * 60);
				ok = SUCCEEDED(transform->SetOutputType(0, output.Get(), 0))
						&& SUCCEEDED(transform->SetInputType(0, video_type(MFVideoFormat_NV12, width, height, fps).Get(), 0));
			}
			if (ok) {
				encoder = transform;
				if (async)
					transform.As(&events);
				LPWSTR name = nullptr;
				UINT32 length = 0;
				if (SUCCEEDED(found[i]->GetAllocatedString(MFT_FRIENDLY_NAME_Attribute, &name, &length))) {
					std::lock_guard lock(mutex);
					encoder_name.clear();
					for (UINT32 c = 0; c < length; c++)
						encoder_name += name[c] < 128 ? char(name[c]) : '?';
					CoTaskMemFree(name);
				}
			} else if (transform) {
				found[i]->ShutdownObject();
			}
			found[i]->Release();
		}
		CoTaskMemFree(found);
		if (encoder)
			break;
	}
	if (!encoder)
		return "Windows has no H.264 encoder";
	encoder->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
	encoder->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
	encoder->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);
	wanted_inputs = events ? 0 : 1;
	fed = 0;
	return "";
}

bool VideoSender::feed(const Job &job) {
	auto *device = gpu->d3d();
	ComPtr<ID3D11DeviceContext> context;
	ComPtr<ID3D11DeviceContext4> context4;
	device->GetImmediateContext(&context);
	context.As(&context4);
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = width;
	desc.Height = height;
	desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
	desc.Format = DXGI_FORMAT_NV12;
	desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
	// The encoder may keep it for longer than this call, so each picture has its own.
	ComPtr<ID3D11Texture2D> nv12;
	if (FAILED(device->CreateTexture2D(&desc, nullptr, &nv12)))
		return false;
	context4->Wait(fence.d3d.Get(), job.fence);
	static thread_local HANDLE event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
	if (!converter.convert(slots[job.slot].d3d.Get(), 0, width, height, nv12.Get(), width, height, true))
		return false;
	wait_on_cpu(device, context.Get(), event); // the slot is drawn to again after this
	if (key_wanted.exchange(false))
		tell(encoder.Get(), CODECAPI_AVEncVideoForceKeyFrame, 1);
	if (rate_changed.exchange(false))
		tell(encoder.Get(), CODECAPI_AVEncCommonMeanBitRate, ULONG(megabits * 1e6));
	ComPtr<IMFSample> sample;
	ComPtr<IMFMediaBuffer> buffer;
	ComPtr<IMF2DBuffer> flat;
	DWORD length = 0;
	if (FAILED(MFCreateSample(&sample)) || FAILED(MFCreateDXGISurfaceBuffer(__uuidof(ID3D11Texture2D), nv12.Get(), 0, FALSE, &buffer)))
		return false;
	if (SUCCEEDED(buffer.As(&flat)) && SUCCEEDED(flat->GetContiguousLength(&length)))
		buffer->SetCurrentLength(length);
	sample->AddBuffer(buffer.Get());
	sample->SetSampleTime(LONGLONG(job.captured_us) * 10);
	sample->SetSampleDuration(kSecond / fps);
	return SUCCEEDED(encoder->ProcessInput(0, sample.Get(), 0));
}

bool VideoSender::take() {
	MFT_OUTPUT_STREAM_INFO info = {};
	encoder->GetOutputStreamInfo(0, &info);
	MFT_OUTPUT_DATA_BUFFER out = {};
	ComPtr<IMFSample> own;
	if (!(info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES))) {
		ComPtr<IMFMediaBuffer> memory;
		MFCreateSample(&own);
		MFCreateMemoryBuffer(std::max<DWORD>(info.cbSize, DWORD(width * height * 2)), &memory);
		own->AddBuffer(memory.Get());
		out.pSample = own.Get();
	}
	DWORD status = 0;
	HRESULT hr = encoder->ProcessOutput(0, 1, &out, &status);
	if (out.pEvents)
		out.pEvents->Release();
	if (hr == MF_E_TRANSFORM_STREAM_CHANGE) {
		ComPtr<IMFMediaType> type;
		if (SUCCEEDED(encoder->GetOutputAvailableType(0, 0, &type)))
			encoder->SetOutputType(0, type.Get(), 0);
		return false;
	}
	if (FAILED(hr) || !out.pSample)
		return false;
	ComPtr<IMFSample> sample;
	own ? void(sample = own) : sample.Attach(out.pSample);
	if (parameters.empty()) {
		ComPtr<IMFMediaType> type;
		UINT32 size = 0;
		if (SUCCEEDED(encoder->GetOutputCurrentType(0, &type)) && SUCCEEDED(type->GetBlobSize(MF_MT_MPEG_SEQUENCE_HEADER, &size)) && size) {
			parameters.resize(size);
			type->GetBlob(MF_MT_MPEG_SEQUENCE_HEADER, parameters.data(), size, nullptr);
		}
	}
	ComPtr<IMFMediaBuffer> buffer;
	BYTE *data = nullptr;
	DWORD length = 0;
	if (FAILED(sample->ConvertToContiguousBuffer(&buffer)) || FAILED(buffer->Lock(&data, nullptr, &length)))
		return false;
	bool key = false, has_parameters = false;
	for (DWORD i = 0; i + 3 < length; i++) {
		if (data[i] || data[i + 1] || data[i + 2] != 1)
			continue;
		int unit = data[i + 3] & 31;
		has_parameters |= unit == 7;
		key |= unit == 5;
		if (unit == 5 || unit == 1)
			break;
	}
	PictureHeader header;
	header.key = key;
	header.width = uint16_t(width);
	header.height = uint16_t(height);
	auto *raw = reinterpret_cast<const uint8_t *>(&header);
	std::vector<uint8_t> picture(raw, raw + sizeof(header));
	if (key && !has_parameters)
		picture.insert(picture.end(), parameters.begin(), parameters.end());
	picture.insert(picture.end(), data, data + length);
	buffer->Unlock();
	LONGLONG captured = 0;
	if (SUCCEEDED(sample->GetSampleTime(&captured))) {
		uint64_t took = now_us() - uint64_t(captured / 10);
		encode_us = encode_us ? (encode_us * 15 + took) / 16 : took;
	}
	bytes += picture.size();
	frames++;
	std::lock_guard lock(mutex);
	coded.push_back(std::move(picture));
	return true;
}

void VideoSender::run() {
	Foundation foundation;
	std::string wrong = foundation.ok ? start_encoder() : "Media Foundation is missing in this Windows";
	if (!wrong.empty())
		fail(wrong);
	while (running && wrong.empty()) {
		if (events) {
			ComPtr<IMFMediaEvent> event;
			while (SUCCEEDED(events->GetEvent(MF_EVENT_FLAG_NO_WAIT, event.ReleaseAndGetAddressOf()))) {
				MediaEventType type = MEUnknown;
				event->GetType(&type);
				if (type == METransformNeedInput)
					wanted_inputs++;
				else if (type == METransformHaveOutput)
					take();
			}
		}
		Job job;
		{
			std::unique_lock lock(mutex);
			auto ready = [this] { return !running || (!jobs.empty() && wanted_inputs > 0); };
			// Finished pictures of a graphics card's encoder are only seen by asking.
			if (!wake.wait_for(lock, std::chrono::milliseconds(events ? 1 : 100), ready) || !running)
				continue;
			job = jobs.front();
			jobs.pop_front();
		}
		bool ok = feed(job);
		busy[job.slot] = false;
		if (!ok) {
			fail("a picture cannot be encoded");
			break;
		}
		fed++;
		if (events)
			wanted_inputs--;
		else
			while (take()) {}
	}
	if (encoder) {
		encoder->ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
		ComPtr<IMFShutdown> shutdown;
		if (SUCCEEDED(encoder.As(&shutdown)))
			shutdown->Shutdown();
	}
	events.Reset();
	encoder.Reset();
	manager.Reset();
	converter = Converter();
	parameters.clear();
}

Dictionary VideoSender::get_stats() {
	Dictionary stats;
	stats["frames"] = int64_t(frames);
	stats["bytes"] = int64_t(bytes);
	stats["skipped"] = int64_t(skipped);
	stats["encode_us"] = int64_t(encode_us);
	std::lock_guard lock(mutex);
	stats["encoder"] = encoder_name.c_str();
	stats["problem"] = problem.c_str();
	return stats;
}

void VideoSender::_bind_methods() {
	ClassDB::bind_method(D_METHOD("open", "size", "fps", "megabits"), &VideoSender::open);
	ClassDB::bind_method(D_METHOD("close"), &VideoSender::close);
	ClassDB::bind_method(D_METHOD("push", "texture", "source"), &VideoSender::push, DEFVAL(RID()));
	ClassDB::bind_method(D_METHOD("read"), &VideoSender::read);
	ClassDB::bind_method(D_METHOD("request_key"), &VideoSender::request_key);
	ClassDB::bind_method(D_METHOD("set_megabits", "megabits"), &VideoSender::set_megabits);
	ClassDB::bind_method(D_METHOD("get_stats"), &VideoSender::get_stats);
}

// ---- receiving -----------------------------------------------------------------

VideoReceiver::VideoReceiver() { texture.instantiate(); }
VideoReceiver::~VideoReceiver() { close(); }

void VideoReceiver::fail(const std::string &what) {
	std::lock_guard lock(mutex);
	problem = what;
}

String VideoReceiver::open() {
	close();
	gpu = std::make_unique<Gpu>();
	std::string wrong = gpu->open(true);
	if (wrong.empty() && !(gpu->make_fence(decoded) && gpu->make_fence(drawn) && gpu->import_gl(decoded) && gpu->import_gl(drawn)))
		wrong = "a fence cannot be shared with OpenGL";
	if (!wrong.empty()) {
		close();
		return wrong.c_str();
	}
	problem.clear();
	running = true;
	thread = std::thread(&VideoReceiver::run, this);
	return "";
}

void VideoReceiver::close() {
	running = false;
	wake.notify_all();
	if (thread.joinable())
		thread.join();
	if (pictures)
		retired.push_back(std::move(pictures));
	pictures.reset();
	for (auto &old : retired)
		for (auto &slot : old->slots)
			Gpu::release_gl(slot);
	retired.clear();
	waiting.clear();
	newest = drawing_from = -1;
	for (auto *fence : { &decoded, &drawn }) {
		if (gpu)
			Gpu::release_gl(*fence);
		*fence = SharedFence();
	}
	if (composite)
		texture->resize(16, 16);
	composite = 0;
	shown_size = Vector2i();
	gpu.reset();
}

void VideoReceiver::push(const PackedByteArray &picture) {
	if (!running || picture.size() <= int64_t(sizeof(PictureHeader)))
		return;
	std::lock_guard lock(mutex);
	waiting.emplace_back(picture.ptr(), picture.ptr() + picture.size());
	received++;
	wake.notify_one();
}

std::string VideoReceiver::start_decoder() {
	auto *device = gpu->d3d();
	manager = manage(device);
	if (!manager || !converter.open(device))
		return "the graphics card cannot convert video";
	if (FAILED(CoCreateInstance(CLSID_CMSH264DecoderMFT, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&decoder))))
		return "Windows has no H.264 decoder";
	ComPtr<IMFAttributes> attributes;
	if (SUCCEEDED(decoder->GetAttributes(&attributes)))
		attributes->SetUINT32(MF_LOW_LATENCY, TRUE);
	tell(decoder.Get(), CODECAPI_AVLowLatencyMode, TRUE, true);
	if (FAILED(decoder->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, ULONG_PTR(manager.Get()))))
		return "the graphics card cannot decode video";
	if (FAILED(decoder->SetInputType(0, video_type(MFVideoFormat_H264, 0, 0, 0).Get(), 0)))
		return "the H.264 decoder does not start";
	return "";
}

bool VideoReceiver::feed(const std::vector<uint8_t> &picture) {
	PictureHeader header;
	memcpy(&header, picture.data(), sizeof(header));
	if (header.kind != 1 || header.width < 16 || header.height < 16 || header.width > 8192 || header.height > 8192)
		return true; // not for us, or broken
	DWORD length = DWORD(picture.size() - sizeof(header));
	ComPtr<IMFSample> sample;
	ComPtr<IMFMediaBuffer> buffer;
	BYTE *data = nullptr;
	if (FAILED(MFCreateSample(&sample)) || FAILED(MFCreateMemoryBuffer(length, &buffer)) || FAILED(buffer->Lock(&data, nullptr, nullptr)))
		return false;
	memcpy(data, picture.data() + sizeof(header), length);
	buffer->Unlock();
	buffer->SetCurrentLength(length);
	sample->AddBuffer(buffer.Get());
	sample->SetSampleTime(LONGLONG(received) * kSecond / 60);
	HRESULT hr = decoder->ProcessInput(0, sample.Get(), 0);
	if (hr == MF_E_NOTACCEPTING) {
		while (take(header.width, header.height)) {}
		hr = decoder->ProcessInput(0, sample.Get(), 0);
	}
	if (FAILED(hr))
		return true; // a picture before the first start
	while (take(header.width, header.height)) {}
	return true;
}

bool VideoReceiver::take(int width, int height) {
	MFT_OUTPUT_DATA_BUFFER out = {};
	DWORD status = 0;
	DWORD flags = 0;
	ComPtr<IMFMediaType> type;
	if (FAILED(decoder->GetOutputCurrentType(0, &type)))
		flags = 1;
	HRESULT hr = flags ? MF_E_TRANSFORM_STREAM_CHANGE : decoder->ProcessOutput(0, 1, &out, &status);
	if (out.pEvents)
		out.pEvents->Release();
	if (hr == MF_E_TRANSFORM_STREAM_CHANGE) {
		for (DWORD i = 0; SUCCEEDED(decoder->GetOutputAvailableType(0, i, type.ReleaseAndGetAddressOf())); i++) {
			GUID format = {};
			type->GetGUID(MF_MT_SUBTYPE, &format);
			if (format == MFVideoFormat_NV12)
				return SUCCEEDED(decoder->SetOutputType(0, type.Get(), 0));
		}
		return false;
	}
	if (FAILED(hr) || !out.pSample)
		return false;
	ComPtr<IMFSample> sample;
	sample.Attach(out.pSample);
	ComPtr<IMFMediaBuffer> buffer;
	ComPtr<IMFDXGIBuffer> surface;
	ComPtr<ID3D11Texture2D> nv12;
	UINT slice = 0;
	if (FAILED(sample->GetBufferByIndex(0, &buffer)) || FAILED(buffer.As(&surface)) || FAILED(surface->GetResource(IID_PPV_ARGS(&nv12)))) {
		fail("the graphics card cannot decode video");
		return false;
	}
	surface->GetSubresourceIndex(&slice);

	auto *device = gpu->d3d();
	std::shared_ptr<Pictures> to;
	int slot = 0;
	{
		std::lock_guard lock(mutex);
		if (!pictures || pictures->width != width || pictures->height != height) {
			auto next = std::make_shared<Pictures>();
			next->width = width;
			next->height = height;
			for (auto &t : next->slots)
				if (!gpu->make_texture(t, width, height, DXGI_FORMAT_R8G8B8A8_UNORM, false)) {
					problem = "no memory for the picture";
					return false;
				}
			if (pictures)
				retired.push_back(std::move(pictures));
			pictures = std::move(next);
			newest = drawing_from = -1;
		}
		to = pictures;
		while (slot == newest || slot == drawing_from)
			slot++;
	}
	ComPtr<ID3D11DeviceContext> context;
	ComPtr<ID3D11DeviceContext4> context4;
	device->GetImmediateContext(&context);
	context.As(&context4);
	context4->Wait(drawn.d3d.Get(), drawn_value());
	if (!converter.convert(nv12.Get(), slice, width, height, to->slots[slot].d3d.Get(), width, height, false)) {
		fail("a picture cannot be converted");
		return false;
	}
	context4->Signal(decoded.d3d.Get(), ++decoded.value);
	context->Flush();
	std::lock_guard lock(mutex);
	if (pictures == to) {
		newest = slot;
		newest_value = decoded.value;
	}
	return true;
}

void VideoReceiver::run() {
	Foundation foundation;
	std::string wrong = foundation.ok ? start_decoder() : "Media Foundation is missing in this Windows";
	if (!wrong.empty())
		fail(wrong);
	while (running && wrong.empty()) {
		std::vector<uint8_t> picture;
		{
			std::unique_lock lock(mutex);
			wake.wait(lock, [this] { return !running || !waiting.empty(); });
			if (!running)
				break;
			picture = std::move(waiting.front());
			waiting.pop_front();
		}
		uint64_t start = now_us();
		if (!feed(picture)) {
			fail("a picture cannot be decoded");
			break;
		}
		uint64_t took = now_us() - start;
		decode_us = decode_us ? (decode_us * 15 + took) / 16 : took;
	}
	decoder.Reset();
	manager.Reset();
	converter = Converter();
}

uint64_t VideoReceiver::drawn_value() {
	std::lock_guard lock(mutex);
	return drawn.value;
}

bool VideoReceiver::update() {
	if (!running)
		return false;
	int slot = -1;
	uint64_t value = 0;
	std::shared_ptr<Pictures> from;
	{
		std::lock_guard lock(mutex);
		for (auto &old : retired)
			for (auto &t : old->slots)
				Gpu::release_gl(t);
		retired.clear();
		if (newest < 0 || !pictures)
			return false;
		slot = drawing_from = newest;
		newest = -1;
		value = newest_value;
		from = pictures;
	}
	if (!from->imported) {
		from->imported = true;
		for (auto &t : from->slots)
			if (!gpu->import_gl(t)) {
				fail("a texture cannot be shared with OpenGL");
				return false;
			}
	}
	if (shown_size != Vector2i(from->width, from->height)) {
		shown_size = Vector2i(from->width, from->height);
		composite = texture->resize(from->width, from->height);
	}
	if (!draw.begin()) {
		fail("the picture cannot be drawn");
		return false;
	}
	GLuint gl = from->slots[slot].gl;
	gpu->gl_wait(decoded, value, &gl, 1);
	draw.copy(gl, {}, composite, from->width, from->height);
	draw.end();
	{
		std::lock_guard lock(mutex);
		gpu->gl_signal(drawn, ++drawn.value, &gl, 1);
		glFlush();
		drawing_from = -1;
	}
	frames++;
	return true;
}

Dictionary VideoReceiver::get_stats() {
	Dictionary stats;
	stats["frames"] = int64_t(frames);
	stats["received"] = int64_t(received);
	stats["decode_us"] = int64_t(decode_us);
	std::lock_guard lock(mutex);
	stats["waiting"] = int64_t(waiting.size());
	stats["problem"] = problem.c_str();
	return stats;
}

void VideoReceiver::_bind_methods() {
	ClassDB::bind_method(D_METHOD("open"), &VideoReceiver::open);
	ClassDB::bind_method(D_METHOD("close"), &VideoReceiver::close);
	ClassDB::bind_method(D_METHOD("push", "picture"), &VideoReceiver::push);
	ClassDB::bind_method(D_METHOD("update"), &VideoReceiver::update);
	ClassDB::bind_method(D_METHOD("get_texture"), &VideoReceiver::get_texture);
	ClassDB::bind_method(D_METHOD("get_frame_size"), &VideoReceiver::get_frame_size);
	ClassDB::bind_method(D_METHOD("get_stats"), &VideoReceiver::get_stats);
}
