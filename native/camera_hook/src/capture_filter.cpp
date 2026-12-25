#include "capture_filter.h"
#include "camera_block.h"
#include "picture.h"

#include <algorithm>
#include <atomic>
#include <mutex>
#include <new>
#include <vector>

namespace xcam {

namespace {

// {6E0DE7B5-3C0C-4A0C-9A2B-7C5E0F2A9D41}
constexpr GUID kFilterId = { 0x6e0de7b5, 0x3c0c, 0x4a0c, { 0x9a, 0x2b, 0x7c, 0x5e, 0x0f, 0x2a, 0x9d, 0x41 } };
constexpr wchar_t kPinName[] = L"Capture";
constexpr REFERENCE_TIME kSecond = 10000000;
constexpr REFERENCE_TIME kSlowest = kSecond; // 1 picture per second
constexpr DWORD kNoPictureYetMs = 5;

struct Size {
	uint32_t width, height;
};
constexpr Size kUsualSizes[] = { { 640, 480 }, { 320, 240 }, { 800, 600 }, { 1280, 720 }, { 1280, 960 }, { 1920, 1080 } };
constexpr Size kExtraSizes[] = { { 640, 480 }, { 320, 240 } };
constexpr PixelFormat kFormats[] = { PixelFormat::Rgb32, PixelFormat::Rgb24, PixelFormat::Yuy2, PixelFormat::Nv12 };

const GUID &subtype_of(PixelFormat format) {
	static const GUID nv12 = { 0x3231564E, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 } };
	switch (format) {
		case PixelFormat::Rgb24: return MEDIASUBTYPE_RGB24;
		case PixelFormat::Yuy2: return MEDIASUBTYPE_YUY2;
		case PixelFormat::Nv12: return nv12;
		default: return MEDIASUBTYPE_RGB32;
	}
}

struct Format {
	PictureLayout layout;
	REFERENCE_TIME interval;
};

void free_type(AM_MEDIA_TYPE &type) {
	if (type.cbFormat) CoTaskMemFree(type.pbFormat);
	if (type.pUnk) type.pUnk->Release();
	type = {};
}

HRESULT copy_type(AM_MEDIA_TYPE &to, const AM_MEDIA_TYPE &from) {
	to = from;
	if (from.cbFormat) {
		to.pbFormat = (BYTE *)CoTaskMemAlloc(from.cbFormat);
		if (!to.pbFormat) {
			to.cbFormat = 0;
			to.pUnk = nullptr;
			return E_OUTOFMEMORY;
		}
		memcpy(to.pbFormat, from.pbFormat, from.cbFormat);
	}
	if (to.pUnk) to.pUnk->AddRef();
	return S_OK;
}

HRESULT make_type(AM_MEDIA_TYPE &type, const Format &format) {
	type = {};
	auto *info = (VIDEOINFOHEADER *)CoTaskMemAlloc(sizeof(VIDEOINFOHEADER));
	if (!info) return E_OUTOFMEMORY;
	*info = {};
	const PictureLayout &layout = format.layout;
	const uint32_t bytes = picture_bytes(layout);
	const bool rgb = layout.format == PixelFormat::Rgb32 || layout.format == PixelFormat::Rgb24;
	BITMAPINFOHEADER &bitmap = info->bmiHeader;
	bitmap.biSize = sizeof(BITMAPINFOHEADER);
	bitmap.biWidth = (LONG)layout.width;
	bitmap.biHeight = rgb && layout.top_down ? -(LONG)layout.height : (LONG)layout.height;
	bitmap.biPlanes = 1;
	bitmap.biBitCount = layout.format == PixelFormat::Rgb32 ? 32 : layout.format == PixelFormat::Rgb24 ? 24 : layout.format == PixelFormat::Yuy2 ? 16 : 12;
	bitmap.biCompression = rgb ? BI_RGB : subtype_of(layout.format).Data1;
	bitmap.biSizeImage = bytes;
	info->AvgTimePerFrame = format.interval;
	info->dwBitRate = (DWORD)std::min<uint64_t>((uint64_t)bytes * 8 * kSecond / format.interval, MAXDWORD);
	type.majortype = MEDIATYPE_Video;
	type.subtype = subtype_of(layout.format);
	type.bFixedSizeSamples = TRUE;
	type.lSampleSize = bytes;
	type.formattype = FORMAT_VideoInfo;
	type.cbFormat = sizeof(VIDEOINFOHEADER);
	type.pbFormat = (BYTE *)info;
	return S_OK;
}

HRESULT copy_text(const wchar_t *text, LPWSTR *out) {
	if (!out) return E_POINTER;
	size_t bytes = (wcslen(text) + 1) * sizeof(wchar_t);
	*out = (LPWSTR)CoTaskMemAlloc(bytes);
	if (!*out) return E_OUTOFMEMORY;
	memcpy(*out, text, bytes);
	return S_OK;
}

class Filter;

class Pin final : public IPin, public IAMStreamConfig, public IKsPropertySet, public IQualityControl {
public:
	Pin(Filter &filter, const Device &device);
	~Pin() {
		release_peer();
		if (wake_) CloseHandle(wake_);
	}

	// IUnknown, shared with the filter.
	STDMETHODIMP QueryInterface(REFIID iid, void **out) override;
	STDMETHODIMP_(ULONG) AddRef() override;
	STDMETHODIMP_(ULONG) Release() override;

	// IPin
	STDMETHODIMP Connect(IPin *receiver, const AM_MEDIA_TYPE *type) override;
	STDMETHODIMP ReceiveConnection(IPin *, const AM_MEDIA_TYPE *) override { return E_UNEXPECTED; }
	STDMETHODIMP Disconnect() override;
	STDMETHODIMP ConnectedTo(IPin **out) override;
	STDMETHODIMP ConnectionMediaType(AM_MEDIA_TYPE *out) override;
	STDMETHODIMP QueryPinInfo(PIN_INFO *info) override;
	STDMETHODIMP QueryDirection(PIN_DIRECTION *direction) override {
		if (!direction) return E_POINTER;
		*direction = PINDIR_OUTPUT;
		return S_OK;
	}
	STDMETHODIMP QueryId(LPWSTR *id) override { return copy_text(kPinName, id); }
	STDMETHODIMP QueryAccept(const AM_MEDIA_TYPE *type) override;
	STDMETHODIMP EnumMediaTypes(IEnumMediaTypes **out) override;
	STDMETHODIMP QueryInternalConnections(IPin **, ULONG *) override { return E_NOTIMPL; }
	STDMETHODIMP EndOfStream() override { return E_UNEXPECTED; }
	STDMETHODIMP BeginFlush() override { return E_UNEXPECTED; }
	STDMETHODIMP EndFlush() override { return E_UNEXPECTED; }
	STDMETHODIMP NewSegment(REFERENCE_TIME, REFERENCE_TIME, double) override { return S_OK; }

	// IAMStreamConfig
	STDMETHODIMP SetFormat(AM_MEDIA_TYPE *type) override;
	STDMETHODIMP GetFormat(AM_MEDIA_TYPE **out) override;
	STDMETHODIMP GetNumberOfCapabilities(int *count, int *size) override;
	STDMETHODIMP GetStreamCaps(int index, AM_MEDIA_TYPE **out, BYTE *caps) override;

	// IKsPropertySet: tells the capture graph builder that this is the capture pin.
	STDMETHODIMP Set(REFGUID, ULONG, LPVOID, ULONG, LPVOID, ULONG) override { return E_NOTIMPL; }
	STDMETHODIMP Get(REFGUID set, ULONG id, LPVOID, ULONG, LPVOID data, ULONG size, ULONG *returned) override;
	STDMETHODIMP QuerySupported(REFGUID set, ULONG id, ULONG *support) override;

	// IQualityControl
	STDMETHODIMP Notify(IBaseFilter *, Quality) override { return S_OK; }
	STDMETHODIMP SetSink(IQualityControl *) override { return S_OK; }

	// The filter's state changes. stop() returns once no more pictures are sent.
	HRESULT pause();
	void run();
	void hold();
	void stop();

	// Every format it offers now; only the chosen one after SetFormat.
	std::vector<Format> formats();

private:
	bool parse(const AM_MEDIA_TYPE &type, Format &format) const;
	HRESULT try_connect(IPin *receiver, const Format &format);
	HRESULT agree_allocator();
	void release_peer();
	static DWORD WINAPI thread_entry(void *self);
	void stream();
	HRESULT send(PictureSource &source, Format &format, LONGLONG number, bool first, bool &sent);
	void note_open();
	void note_closed();
	Camera *shared() const { return device_.extra ? nullptr : &g_block->cameras[device_.camera]; }

	Filter &filter_;
	const Device device_;
	std::vector<Size> sizes_;
	REFERENCE_TIME fastest_;
	Format current_;
	bool chosen_ = false; // SetFormat was called

	IPin *peer_ = nullptr;
	IMemInputPin *input_ = nullptr;
	IMemAllocator *allocator_ = nullptr;

	HANDLE thread_ = nullptr;
	HANDLE wake_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
	std::atomic<bool> running_{ false }, leaving_{ false };
	std::atomic<uint32_t> runs_{ 0 };
};

class Filter final : public IBaseFilter, public IAMFilterMiscFlags {
public:
	explicit Filter(const Device &device) : pin_(*this, device) {}

	STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		*out = nullptr;
		if (iid == IID_IUnknown || iid == IID_IPersist || iid == IID_IMediaFilter || iid == IID_IBaseFilter) *out = static_cast<IBaseFilter *>(this);
		else if (iid == IID_IAMFilterMiscFlags) *out = static_cast<IAMFilterMiscFlags *>(this);
		// Some programs ask the filter instead of its pin.
		else if (iid == IID_IAMStreamConfig) *out = static_cast<IAMStreamConfig *>(&pin_);
		else return E_NOINTERFACE;
		AddRef();
		return S_OK;
	}
	STDMETHODIMP_(ULONG) AddRef() override { return ++references_; }
	STDMETHODIMP_(ULONG) Release() override {
		ULONG left = --references_;
		if (!left) {
			references_ = 1; // whatever stop() touches must not delete a second time
			pin_.stop();
			delete this;
		}
		return left;
	}

	STDMETHODIMP GetClassID(CLSID *id) override {
		if (!id) return E_POINTER;
		*id = kFilterId;
		return S_OK;
	}

	STDMETHODIMP Stop() override {
		std::lock_guard lock(state_lock_);
		state_ = State_Stopped;
		pin_.stop();
		return S_OK;
	}
	STDMETHODIMP Pause() override {
		std::lock_guard lock(state_lock_);
		if (state_ == State_Stopped) {
			HRESULT result = pin_.pause();
			if (FAILED(result)) return result;
		} else {
			pin_.hold();
		}
		state_ = State_Paused;
		return S_OK;
	}
	STDMETHODIMP Run(REFERENCE_TIME start) override {
		std::lock_guard lock(state_lock_);
		if (state_ == State_Stopped) {
			HRESULT result = pin_.pause();
			if (FAILED(result)) return result;
		}
		start_ = start;
		state_ = State_Running;
		pin_.run();
		return S_OK;
	}
	STDMETHODIMP GetState(DWORD, FILTER_STATE *state) override {
		if (!state) return E_POINTER;
		*state = state_;
		// A live source has nothing to show while paused, the graph must not wait for it.
		return *state == State_Paused ? VFW_S_CANT_CUE : S_OK;
	}
	STDMETHODIMP SetSyncSource(IReferenceClock *clock) override {
		if (clock) clock->AddRef();
		IReferenceClock *old;
		{
			std::lock_guard lock(clock_lock_);
			old = clock_;
			clock_ = clock;
		}
		if (old) old->Release();
		return S_OK;
	}
	STDMETHODIMP GetSyncSource(IReferenceClock **out) override {
		if (!out) return E_POINTER;
		*out = clock();
		return S_OK;
	}

	STDMETHODIMP EnumPins(IEnumPins **out) override;
	STDMETHODIMP FindPin(LPCWSTR id, IPin **out) override {
		if (!out) return E_POINTER;
		*out = nullptr;
		if (!id || wcscmp(id, kPinName)) return VFW_E_NOT_FOUND;
		*out = &pin_;
		AddRef();
		return S_OK;
	}
	STDMETHODIMP QueryFilterInfo(FILTER_INFO *info) override {
		if (!info) return E_POINTER;
		wcscpy_s(info->achName, name_);
		info->pGraph = graph_;
		if (graph_) graph_->AddRef();
		return S_OK;
	}
	STDMETHODIMP JoinFilterGraph(IFilterGraph *graph, LPCWSTR name) override {
		graph_ = graph; // no reference, the graph owns its filters
		wcsncpy_s(name_, graph && name ? name : L"", _TRUNCATE);
		return S_OK;
	}
	STDMETHODIMP QueryVendorInfo(LPWSTR *) override { return E_NOTIMPL; }
	STDMETHODIMP_(ULONG) GetMiscFlags() override { return AM_FILTER_MISC_FLAGS_IS_SOURCE; }

	bool stopped() const { return state_ == State_Stopped; }
	IFilterGraph *graph() const { return graph_; }
	IReferenceClock *clock() {
		std::lock_guard lock(clock_lock_);
		if (clock_) clock_->AddRef();
		return clock_;
	}
	// Time since the graph started, false without a clock.
	bool stream_time(REFERENCE_TIME &time) {
		IReferenceClock *source = clock();
		if (!source) return false;
		HRESULT result = source->GetTime(&time);
		source->Release();
		time -= start_;
		return SUCCEEDED(result);
	}
	Pin &pin() { return pin_; }

private:
	~Filter() {
		if (clock_) clock_->Release();
	}

	std::atomic<ULONG> references_{ 1 };
	std::mutex state_lock_, clock_lock_;
	std::atomic<FILTER_STATE> state_{ State_Stopped };
	std::atomic<REFERENCE_TIME> start_{ 0 };
	IReferenceClock *clock_ = nullptr;
	IFilterGraph *graph_ = nullptr;
	wchar_t name_[MAX_FILTER_NAME] = L"";
	Pin pin_;
};

class PinList final : public IEnumPins {
public:
	PinList(Filter &filter, bool done) : filter_(filter), done_(done) { filter_.AddRef(); }
	STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		*out = iid == IID_IUnknown || iid == IID_IEnumPins ? this : nullptr;
		if (!*out) return E_NOINTERFACE;
		AddRef();
		return S_OK;
	}
	STDMETHODIMP_(ULONG) AddRef() override { return ++references_; }
	STDMETHODIMP_(ULONG) Release() override {
		ULONG left = --references_;
		if (!left) delete this;
		return left;
	}
	STDMETHODIMP Next(ULONG count, IPin **pins, ULONG *fetched) override {
		if (!pins || (count != 1 && !fetched)) return E_POINTER;
		ULONG given = 0;
		if (count && !done_) {
			pins[0] = &filter_.pin();
			filter_.AddRef();
			done_ = true;
			given = 1;
		}
		if (fetched) *fetched = given;
		return given == count ? S_OK : S_FALSE;
	}
	STDMETHODIMP Skip(ULONG count) override {
		bool enough = count == 0 || (count == 1 && !done_);
		if (count) done_ = true;
		return enough ? S_OK : S_FALSE;
	}
	STDMETHODIMP Reset() override {
		done_ = false;
		return S_OK;
	}
	STDMETHODIMP Clone(IEnumPins **out) override {
		if (!out) return E_POINTER;
		*out = new (std::nothrow) PinList(filter_, done_);
		return *out ? S_OK : E_OUTOFMEMORY;
	}

private:
	~PinList() { filter_.Release(); }
	std::atomic<ULONG> references_{ 1 };
	Filter &filter_;
	bool done_;
};

class TypeList final : public IEnumMediaTypes {
public:
	TypeList(std::vector<Format> formats, size_t next) : formats_(std::move(formats)), next_(next) {}
	STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		*out = iid == IID_IUnknown || iid == IID_IEnumMediaTypes ? this : nullptr;
		if (!*out) return E_NOINTERFACE;
		AddRef();
		return S_OK;
	}
	STDMETHODIMP_(ULONG) AddRef() override { return ++references_; }
	STDMETHODIMP_(ULONG) Release() override {
		ULONG left = --references_;
		if (!left) delete this;
		return left;
	}
	STDMETHODIMP Next(ULONG count, AM_MEDIA_TYPE **types, ULONG *fetched) override {
		if (!types || (count != 1 && !fetched)) return E_POINTER;
		ULONG given = 0;
		while (given < count && next_ < formats_.size()) {
			auto *type = (AM_MEDIA_TYPE *)CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE));
			if (!type) break;
			if (FAILED(make_type(*type, formats_[next_]))) {
				CoTaskMemFree(type);
				break;
			}
			types[given++] = type;
			++next_;
		}
		if (fetched) *fetched = given;
		return given == count ? S_OK : S_FALSE;
	}
	STDMETHODIMP Skip(ULONG count) override {
		bool enough = count <= formats_.size() - next_;
		next_ = enough ? next_ + count : formats_.size();
		return enough ? S_OK : S_FALSE;
	}
	STDMETHODIMP Reset() override {
		next_ = 0;
		return S_OK;
	}
	STDMETHODIMP Clone(IEnumMediaTypes **out) override {
		if (!out) return E_POINTER;
		*out = new (std::nothrow) TypeList(formats_, next_);
		return *out ? S_OK : E_OUTOFMEMORY;
	}

private:
	std::atomic<ULONG> references_{ 1 };
	std::vector<Format> formats_;
	size_t next_;
};

HRESULT Filter::EnumPins(IEnumPins **out) {
	if (!out) return E_POINTER;
	*out = new (std::nothrow) PinList(*this, false);
	return *out ? S_OK : E_OUTOFMEMORY;
}

// ---- pin ------------------------------------------------------------------

Pin::Pin(Filter &filter, const Device &device) : filter_(filter), device_(device) {
	const Camera &camera = g_block->cameras[device.camera];
	uint32_t width = camera.width & ~1u, height = camera.height & ~1u;
	if (device.extra) sizes_.assign(std::begin(kExtraSizes), std::end(kExtraSizes));
	else if (width >= 16 && height >= 16 && width <= kMaxWidth && height <= kMaxHeight) sizes_.push_back({ width, height });
	else sizes_.assign(std::begin(kUsualSizes), std::end(kUsualSizes));
	fastest_ = kSecond / std::clamp<uint32_t>(camera.max_fps ? camera.max_fps : 30, 1, 60);
	current_ = { { kFormats[0], sizes_[0].width, sizes_[0].height, false }, fastest_ };
}

STDMETHODIMP Pin::QueryInterface(REFIID iid, void **out) {
	if (!out) return E_POINTER;
	*out = nullptr;
	if (iid == IID_IUnknown || iid == IID_IPin) *out = static_cast<IPin *>(this);
	else if (iid == IID_IAMStreamConfig) *out = static_cast<IAMStreamConfig *>(this);
	else if (iid == __uuidof(IKsPropertySet)) *out = static_cast<IKsPropertySet *>(this);
	else if (iid == IID_IQualityControl) *out = static_cast<IQualityControl *>(this);
	else return E_NOINTERFACE;
	AddRef();
	return S_OK;
}
STDMETHODIMP_(ULONG) Pin::AddRef() { return filter_.AddRef(); }
STDMETHODIMP_(ULONG) Pin::Release() { return filter_.Release(); }

std::vector<Format> Pin::formats() {
	if (chosen_) return { current_ };
	std::vector<Format> all;
	for (const Size &size : sizes_)
		for (PixelFormat format : kFormats) all.push_back({ { format, size.width, size.height, false }, fastest_ });
	return all;
}

bool Pin::parse(const AM_MEDIA_TYPE &type, Format &format) const {
	if (type.majortype != MEDIATYPE_Video || type.formattype != FORMAT_VideoInfo || type.cbFormat < sizeof(VIDEOINFOHEADER) || !type.pbFormat) return false;
	const auto *info = (const VIDEOINFOHEADER *)type.pbFormat;
	const BITMAPINFOHEADER &bitmap = info->bmiHeader;
	for (PixelFormat known : kFormats) {
		if (type.subtype != subtype_of(known)) continue;
		for (const Size &size : sizes_) {
			if (bitmap.biWidth != (LONG)size.width || (bitmap.biHeight != (LONG)size.height && bitmap.biHeight != -(LONG)size.height)) continue;
			const bool rgb = known == PixelFormat::Rgb32 || known == PixelFormat::Rgb24;
			format.layout = { known, size.width, size.height, rgb && bitmap.biHeight < 0 };
			format.interval = std::clamp(info->AvgTimePerFrame > 0 ? info->AvgTimePerFrame : fastest_, fastest_, kSlowest);
			return true;
		}
	}
	return false;
}

STDMETHODIMP Pin::QueryAccept(const AM_MEDIA_TYPE *type) {
	Format format;
	return type && parse(*type, format) ? S_OK : S_FALSE;
}

STDMETHODIMP Pin::EnumMediaTypes(IEnumMediaTypes **out) {
	if (!out) return E_POINTER;
	*out = new (std::nothrow) TypeList(formats(), 0);
	return *out ? S_OK : E_OUTOFMEMORY;
}

STDMETHODIMP Pin::Connect(IPin *receiver, const AM_MEDIA_TYPE *type) {
	if (!receiver) return E_POINTER;
	if (peer_) return VFW_E_ALREADY_CONNECTED;
	if (!filter_.stopped()) return VFW_E_NOT_STOPPED;
	const bool full = type && type->formattype != GUID_NULL && type->pbFormat;
	if (full) {
		Format format;
		return parse(*type, format) ? try_connect(receiver, format) : VFW_E_TYPE_NOT_ACCEPTED;
	}
	HRESULT result = VFW_E_NO_ACCEPTABLE_TYPES;
	for (const Format &format : formats()) {
		if (type && type->majortype != GUID_NULL && type->majortype != MEDIATYPE_Video) break;
		if (type && type->subtype != GUID_NULL && type->subtype != subtype_of(format.layout.format)) continue;
		result = try_connect(receiver, format);
		if (SUCCEEDED(result)) return result;
	}
	return FAILED(result) ? VFW_E_NO_ACCEPTABLE_TYPES : result;
}

HRESULT Pin::try_connect(IPin *receiver, const Format &format) {
	AM_MEDIA_TYPE type;
	HRESULT result = make_type(type, format);
	if (FAILED(result)) return result;
	const Format before = current_;
	peer_ = receiver;
	peer_->AddRef();
	current_ = format;
	result = receiver->QueryInterface(IID_IMemInputPin, (void **)&input_);
	if (SUCCEEDED(result)) result = receiver->ReceiveConnection(this, &type);
	if (SUCCEEDED(result)) {
		result = agree_allocator();
		if (FAILED(result)) receiver->Disconnect();
	}
	free_type(type);
	if (FAILED(result)) {
		current_ = before;
		release_peer();
	}
	return result;
}

HRESULT Pin::agree_allocator() {
	ALLOCATOR_PROPERTIES wanted = {}, actual = {};
	input_->GetAllocatorRequirements(&wanted);
	wanted.cBuffers = std::max(wanted.cBuffers, 3L);
	// Room for the biggest layout of this size, the receiver may ask for another one later.
	wanted.cbBuffer = std::max(wanted.cbBuffer, (long)(current_.layout.width * current_.layout.height * 4));
	wanted.cbAlign = std::max(wanted.cbAlign, 1L);
	for (int own = 0; own < 2; ++own) {
		IMemAllocator *allocator = nullptr;
		HRESULT result = own ? CoCreateInstance(CLSID_MemoryAllocator, nullptr, CLSCTX_INPROC_SERVER, IID_IMemAllocator, (void **)&allocator)
							 : input_->GetAllocator(&allocator);
		if (FAILED(result) || !allocator) continue;
		result = allocator->SetProperties(&wanted, &actual);
		if (SUCCEEDED(result) && actual.cbBuffer >= (long)picture_bytes(current_.layout)) result = input_->NotifyAllocator(allocator, FALSE);
		else result = E_FAIL;
		if (SUCCEEDED(result)) {
			allocator_ = allocator;
			return S_OK;
		}
		allocator->Release();
	}
	return VFW_E_NO_ALLOCATOR;
}

void Pin::release_peer() {
	if (allocator_) allocator_->Release();
	if (input_) input_->Release();
	if (peer_) peer_->Release();
	allocator_ = nullptr;
	input_ = nullptr;
	peer_ = nullptr;
}

STDMETHODIMP Pin::Disconnect() {
	if (!filter_.stopped()) return VFW_E_NOT_STOPPED;
	if (!peer_) return S_FALSE;
	release_peer();
	return S_OK;
}

STDMETHODIMP Pin::ConnectedTo(IPin **out) {
	if (!out) return E_POINTER;
	*out = peer_;
	if (!peer_) return VFW_E_NOT_CONNECTED;
	peer_->AddRef();
	return S_OK;
}

STDMETHODIMP Pin::ConnectionMediaType(AM_MEDIA_TYPE *out) {
	if (!out) return E_POINTER;
	*out = {};
	return peer_ ? make_type(*out, current_) : VFW_E_NOT_CONNECTED;
}

STDMETHODIMP Pin::QueryPinInfo(PIN_INFO *info) {
	if (!info) return E_POINTER;
	info->pFilter = &filter_;
	filter_.AddRef();
	info->dir = PINDIR_OUTPUT;
	wcscpy_s(info->achName, kPinName);
	return S_OK;
}

STDMETHODIMP Pin::SetFormat(AM_MEDIA_TYPE *type) {
	if (!type) return E_POINTER;
	if (!filter_.stopped()) return VFW_E_NOT_STOPPED;
	Format format;
	if (!parse(*type, format)) return VFW_E_INVALIDMEDIATYPE;
	if (peer_) {
		HRESULT result = peer_->QueryAccept(type);
		if (result != S_OK) return VFW_E_INVALIDMEDIATYPE;
	}
	current_ = format;
	chosen_ = true;
	if (!peer_) return S_OK;
	IFilterGraph *graph = filter_.graph();
	return graph ? graph->Reconnect(this) : S_OK;
}

STDMETHODIMP Pin::GetFormat(AM_MEDIA_TYPE **out) {
	if (!out) return E_POINTER;
	*out = (AM_MEDIA_TYPE *)CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE));
	if (!*out) return E_OUTOFMEMORY;
	HRESULT result = make_type(**out, current_);
	if (FAILED(result)) {
		CoTaskMemFree(*out);
		*out = nullptr;
	}
	return result;
}

STDMETHODIMP Pin::GetNumberOfCapabilities(int *count, int *size) {
	if (!count || !size) return E_POINTER;
	*count = (int)(sizes_.size() * std::size(kFormats));
	*size = sizeof(VIDEO_STREAM_CONFIG_CAPS);
	return S_OK;
}

STDMETHODIMP Pin::GetStreamCaps(int index, AM_MEDIA_TYPE **out, BYTE *caps) {
	if (!out || !caps) return E_POINTER;
	if (index < 0) return E_INVALIDARG;
	if (index >= (int)(sizes_.size() * std::size(kFormats))) return S_FALSE;
	const Size &size = sizes_[index / std::size(kFormats)];
	const Format format = { { kFormats[index % std::size(kFormats)], size.width, size.height, false }, fastest_ };
	*out = (AM_MEDIA_TYPE *)CoTaskMemAlloc(sizeof(AM_MEDIA_TYPE));
	if (!*out) return E_OUTOFMEMORY;
	HRESULT result = make_type(**out, format);
	if (FAILED(result)) {
		CoTaskMemFree(*out);
		*out = nullptr;
		return result;
	}
	const SIZE pixels = { (LONG)size.width, (LONG)size.height };
	VIDEO_STREAM_CONFIG_CAPS video = {};
	video.guid = FORMAT_VideoInfo;
	video.VideoStandard = AnalogVideo_None;
	video.InputSize = video.MinCroppingSize = video.MaxCroppingSize = video.MinOutputSize = video.MaxOutputSize = pixels;
	video.CropGranularityX = video.CropGranularityY = 1;
	video.CropAlignX = video.CropAlignY = 1;
	// Programs that walk from the smallest to the largest size skip an entry whose step is 0.
	video.OutputGranularityX = video.OutputGranularityY = 1;
	video.MinFrameInterval = fastest_;
	video.MaxFrameInterval = kSlowest;
	video.MinBitsPerSecond = (LONG)std::min<uint64_t>((uint64_t)picture_bytes(format.layout) * 8, MAXLONG);
	video.MaxBitsPerSecond = (LONG)std::min<uint64_t>((uint64_t)picture_bytes(format.layout) * 8 * kSecond / fastest_, MAXLONG);
	memcpy(caps, &video, sizeof(video));
	return S_OK;
}

STDMETHODIMP Pin::Get(REFGUID set, ULONG id, LPVOID, ULONG, LPVOID data, ULONG size, ULONG *returned) {
	if (set != AMPROPSETID_Pin) return E_PROP_SET_UNSUPPORTED;
	if (id != AMPROPERTY_PIN_CATEGORY) return E_PROP_ID_UNSUPPORTED;
	if (!data && !returned) return E_POINTER;
	if (returned) *returned = sizeof(GUID);
	if (!data) return S_OK;
	if (size < sizeof(GUID)) return E_UNEXPECTED;
	*(GUID *)data = PIN_CATEGORY_CAPTURE;
	return S_OK;
}

STDMETHODIMP Pin::QuerySupported(REFGUID set, ULONG id, ULONG *support) {
	if (set != AMPROPSETID_Pin) return E_PROP_SET_UNSUPPORTED;
	if (id != AMPROPERTY_PIN_CATEGORY) return E_PROP_ID_UNSUPPORTED;
	if (support) *support = KSPROPERTY_SUPPORT_GET;
	return S_OK;
}

// ---- streaming ------------------------------------------------------------

HRESULT Pin::pause() {
	if (!peer_) return S_OK; // an unconnected camera may sit in a running graph
	HRESULT result = allocator_->Commit();
	if (FAILED(result)) return result;
	leaving_ = false;
	running_ = false;
	thread_ = CreateThread(nullptr, 0, thread_entry, this, 0, nullptr);
	if (thread_) return S_OK;
	allocator_->Decommit();
	return E_FAIL;
}

void Pin::run() {
	if (!thread_) return;
	if (!running_.exchange(true)) {
		++runs_;
		note_open();
	}
	SetEvent(wake_);
}

void Pin::hold() {
	if (running_.exchange(false)) note_closed();
}

void Pin::stop() {
	hold();
	if (!thread_) return;
	leaving_ = true;
	SetEvent(wake_);
	allocator_->Decommit(); // ends a wait for a free buffer
	WaitForSingleObject(thread_, INFINITE);
	CloseHandle(thread_);
	thread_ = nullptr;
}

void Pin::note_open() {
	Camera *camera = shared();
	if (!camera) return;
	camera->wanted_width = current_.layout.width;
	camera->wanted_height = current_.layout.height;
	camera->wanted_interval_us = (uint32_t)(current_.interval / 10);
	MemoryBarrier();
	InterlockedIncrement(&camera->opened);
	InterlockedIncrement(&camera->open);
}

void Pin::note_closed() {
	if (Camera *camera = shared()) InterlockedDecrement(&camera->open);
}

DWORD WINAPI Pin::thread_entry(void *self) {
	((Pin *)self)->stream();
	return 0;
}

void Pin::stream() {
	// Normal timers are 15.6 ms coarse, too much for 30 pictures a second.
	HANDLE timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
	if (!timer) timer = CreateWaitableTimerExW(nullptr, nullptr, 0, TIMER_ALL_ACCESS);
	LARGE_INTEGER frequency, now;
	QueryPerformanceFrequency(&frequency);
	PictureSource source(device_.camera, device_.extra != 0);
	Format format = current_;
	LONGLONG number = 0, due = 0;
	uint32_t run = 0;
	bool first = true;
	while (!leaving_) {
		if (!running_) {
			WaitForSingleObject(wake_, INFINITE);
			continue;
		}
		QueryPerformanceCounter(&now);
		if (run != runs_) {
			run = runs_;
			source.restart();
			due = now.QuadPart;
			first = true;
		}
		bool sent = false;
		if (now.QuadPart >= due) {
			if (send(source, format, number, first, sent) == S_OK && sent) {
				++number;
				first = false;
				if (Camera *camera = shared()) InterlockedIncrement64(&camera->delivered);
			}
			const LONGLONG interval = format.interval * frequency.QuadPart / kSecond;
			due += interval;
			QueryPerformanceCounter(&now);
			if (first) due = now.QuadPart + kNoPictureYetMs * frequency.QuadPart / 1000;
			else if (due < now.QuadPart) due = now.QuadPart; // the game was busy: no burst to catch up
		}
		LARGE_INTEGER wait;
		wait.QuadPart = std::min(-(due - now.QuadPart) * kSecond / frequency.QuadPart, 0LL);
		if (!wait.QuadPart) continue;
		HANDLE events[] = { wake_, timer };
		if (timer && SetWaitableTimer(timer, &wait, 0, nullptr, nullptr, FALSE)) WaitForMultipleObjects(2, events, FALSE, INFINITE);
		else WaitForSingleObject(wake_, (DWORD)(-wait.QuadPart / 10000) + 1);
	}
	if (timer) CloseHandle(timer);
}

HRESULT Pin::send(PictureSource &source, Format &format, LONGLONG number, bool first, bool &sent) {
	IMediaSample *sample = nullptr;
	HRESULT result = allocator_->GetBuffer(&sample, nullptr, nullptr, 0);
	if (FAILED(result)) return result;
	// The receiver may switch to another layout with a buffer of its own.
	AM_MEDIA_TYPE *changed = nullptr;
	if (sample->GetMediaType(&changed) == S_OK && changed) {
		Format next;
		if (parse(*changed, next)) format.layout = next.layout;
		free_type(*changed);
		CoTaskMemFree(changed);
	}
	BYTE *pixels = nullptr;
	const uint32_t bytes = picture_bytes(format.layout);
	if (SUCCEEDED(sample->GetPointer(&pixels)) && sample->GetSize() >= (long)bytes && source.draw(format.layout, pixels)) {
		REFERENCE_TIME start, end;
		if (filter_.stream_time(start)) {
			end = start + format.interval;
			sample->SetTime(&start, &end);
		} else {
			sample->SetTime(nullptr, nullptr);
		}
		LONGLONG next = number + 1;
		sample->SetMediaTime(&number, &next);
		sample->SetActualDataLength((long)bytes);
		sample->SetSyncPoint(TRUE);
		sample->SetPreroll(FALSE);
		sample->SetDiscontinuity(first);
		result = input_->Receive(sample);
		sent = true;
	}
	sample->Release();
	return result;
}

} // namespace

IBaseFilter *create_capture_filter(const Device &device) {
	return new (std::nothrow) Filter(device);
}

} // namespace xcam
