#include "device_list.h"
#include "camera_block.h"
#include "capture_filter.h"

#include <atomic>
#include <cstdio>
#include <new>
#include <vector>

namespace xcam {

namespace {

// {0B8A3F1C-52D7-4E0B-8C5D-2F6B1C9E7A54}: only our own list answers to it, so a second hook on the way
// does not add the cameras twice.
constexpr GUID kExtendedList = { 0x0b8a3f1c, 0x52d7, 0x4e0b, { 0x8c, 0x5d, 0x2f, 0x6b, 0x1c, 0x9e, 0x7a, 0x54 } };
// {A4D0F6C2-7E3B-49F1-9D28-6B5C8E1F3A70}
constexpr GUID kMonikerId = { 0xa4d0f6c2, 0x7e3b, 0x49f1, { 0x9d, 0x28, 0x6b, 0x5c, 0x8e, 0x1f, 0x3a, 0x70 } };

struct Names {
	wchar_t friendly[80];
	wchar_t path[64];
};

Names names_of(const Device &device) {
	Names names;
	const wchar_t *given = g_block->cameras[device.camera].name;
	// Games tell cameras apart by name.
	if (device.extra) swprintf_s(names.friendly, L"%.63s (%u)", given, device.extra + 1);
	else swprintf_s(names.friendly, L"%.63s", given);
	swprintf_s(names.path, L"\\\\?\\xrcade#camera#%u-%u", device.camera, device.extra);
	return names;
}

std::vector<Device> present_devices() {
	std::vector<Device> devices;
	for (uint32_t i = 0; i < kMaxCameras; ++i)
		if (g_block->cameras[i].enabled) devices.push_back({ i, 0 });
	// The dark ones come last: a game that takes the first camera gets a picture.
	for (uint32_t i = 0; i < kMaxCameras; ++i) {
		const Camera &camera = g_block->cameras[i];
		for (uint32_t extra = 1; camera.enabled && extra <= camera.extra_devices && extra <= kMaxExtraDevices; ++extra) devices.push_back({ i, extra });
	}
	return devices;
}

bool others_hidden() {
	for (const Camera &camera : g_block->cameras)
		if (camera.enabled && (camera.flags & kHideOthers)) return true;
	return false;
}

class Properties final : public IPropertyBag {
public:
	explicit Properties(const Device &device) : names_(names_of(device)) {}
	STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		*out = iid == IID_IUnknown || iid == IID_IPropertyBag ? this : nullptr;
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
	STDMETHODIMP Read(LPCOLESTR name, VARIANT *value, IErrorLog *) override {
		if (!name || !value) return E_POINTER;
		const wchar_t *text = !_wcsicmp(name, L"FriendlyName") || !_wcsicmp(name, L"Description") ? names_.friendly
				: !_wcsicmp(name, L"DevicePath")												  ? names_.path
																								  : nullptr;
		if (!text) return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
		if (value->vt != VT_EMPTY && value->vt != VT_BSTR) return E_INVALIDARG;
		value->bstrVal = SysAllocString(text);
		value->vt = (VARTYPE)(value->bstrVal ? VT_BSTR : VT_EMPTY);
		return value->bstrVal ? S_OK : E_OUTOFMEMORY;
	}
	STDMETHODIMP Write(LPCOLESTR, VARIANT *) override { return E_ACCESSDENIED; }

private:
	std::atomic<ULONG> references_{ 1 };
	Names names_;
};

class CameraMoniker final : public IMoniker {
public:
	explicit CameraMoniker(const Device &device) : device_(device) {}
	STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		bool known = iid == IID_IUnknown || iid == IID_IPersist || iid == IID_IPersistStream || iid == IID_IMoniker;
		*out = known ? static_cast<IMoniker *>(this) : nullptr;
		if (!known) return E_NOINTERFACE;
		AddRef();
		return S_OK;
	}
	STDMETHODIMP_(ULONG) AddRef() override { return ++references_; }
	STDMETHODIMP_(ULONG) Release() override {
		ULONG left = --references_;
		if (!left) delete this;
		return left;
	}

	STDMETHODIMP BindToObject(IBindCtx *, IMoniker *, REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		*out = nullptr;
		IBaseFilter *filter = create_capture_filter(device_);
		if (!filter) return E_OUTOFMEMORY;
		HRESULT result = filter->QueryInterface(iid, out);
		filter->Release();
		return result;
	}
	STDMETHODIMP BindToStorage(IBindCtx *, IMoniker *, REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		*out = nullptr;
		auto *properties = new (std::nothrow) Properties(device_);
		if (!properties) return E_OUTOFMEMORY;
		HRESULT result = properties->QueryInterface(iid, out);
		properties->Release();
		return result;
	}
	STDMETHODIMP GetDisplayName(IBindCtx *, IMoniker *, LPOLESTR *out) override {
		if (!out) return E_POINTER;
		const Names names = names_of(device_);
		wchar_t text[96];
		int length = swprintf_s(text, L"@device:pnp:%s", names.path);
		*out = (LPOLESTR)CoTaskMemAlloc((length + 1) * sizeof(wchar_t));
		if (!*out) return E_OUTOFMEMORY;
		memcpy(*out, text, (length + 1) * sizeof(wchar_t));
		return S_OK;
	}
	STDMETHODIMP IsEqual(IMoniker *other) override {
		if (!other) return E_POINTER;
		LPOLESTR mine = nullptr, theirs = nullptr;
		bool equal = SUCCEEDED(GetDisplayName(nullptr, nullptr, &mine)) && SUCCEEDED(other->GetDisplayName(nullptr, nullptr, &theirs)) && !wcscmp(mine, theirs);
		CoTaskMemFree(mine);
		CoTaskMemFree(theirs);
		return equal ? S_OK : S_FALSE;
	}
	STDMETHODIMP Hash(DWORD *hash) override {
		if (!hash) return E_POINTER;
		*hash = 0x5843 << 8 | device_.camera << 4 | device_.extra;
		return S_OK;
	}
	STDMETHODIMP GetClassID(CLSID *id) override {
		if (!id) return E_POINTER;
		*id = kMonikerId;
		return S_OK;
	}
	STDMETHODIMP IsDirty() override { return S_FALSE; }
	STDMETHODIMP IsSystemMoniker(DWORD *kind) override {
		if (!kind) return E_POINTER;
		*kind = MKSYS_NONE;
		return S_FALSE;
	}
	STDMETHODIMP Load(IStream *) override { return E_NOTIMPL; }
	STDMETHODIMP Save(IStream *, BOOL) override { return E_NOTIMPL; }
	STDMETHODIMP GetSizeMax(ULARGE_INTEGER *) override { return E_NOTIMPL; }
	STDMETHODIMP Reduce(IBindCtx *, DWORD, IMoniker **, IMoniker **out) override {
		if (!out) return E_POINTER;
		*out = this;
		AddRef();
		return MK_S_REDUCED_TO_SELF;
	}
	STDMETHODIMP ComposeWith(IMoniker *, BOOL, IMoniker **) override { return E_NOTIMPL; }
	STDMETHODIMP Enum(BOOL, IEnumMoniker **out) override {
		if (!out) return E_POINTER;
		*out = nullptr;
		return S_OK;
	}
	STDMETHODIMP IsRunning(IBindCtx *, IMoniker *, IMoniker *) override { return S_FALSE; }
	STDMETHODIMP GetTimeOfLastChange(IBindCtx *, IMoniker *, FILETIME *) override { return MK_E_UNAVAILABLE; }
	STDMETHODIMP Inverse(IMoniker **) override { return MK_E_NOINVERSE; }
	STDMETHODIMP CommonPrefixWith(IMoniker *, IMoniker **) override { return MK_E_NOPREFIX; }
	STDMETHODIMP RelativePathTo(IMoniker *, IMoniker **) override { return E_NOTIMPL; }
	STDMETHODIMP ParseDisplayName(IBindCtx *, IMoniker *, LPOLESTR, ULONG *, IMoniker **) override { return MK_E_SYNTAX; }

private:
	std::atomic<ULONG> references_{ 1 };
	const Device device_;
};

class CameraList final : public IEnumMoniker {
public:
	// Takes over the reference to system, which may be null.
	CameraList(IEnumMoniker *system, std::vector<Device> devices, size_t next) : system_(system), devices_(std::move(devices)), next_(next) {}
	STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		*out = iid == IID_IUnknown || iid == IID_IEnumMoniker ? this : nullptr;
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
	STDMETHODIMP Next(ULONG count, IMoniker **out, ULONG *fetched) override {
		if (!out || (count != 1 && !fetched)) return E_POINTER;
		ULONG given = 0;
		while (given < count) {
			ULONG one = 0;
			if (system_ && system_->Next(1, &out[given], &one) == S_OK) {
				++given;
				continue;
			}
			if (next_ >= devices_.size()) break;
			const Device &device = devices_[next_];
			out[given] = new (std::nothrow) CameraMoniker(device);
			if (!out[given]) break;
			if (!device.extra) InterlockedIncrement(&g_block->cameras[device.camera].listed);
			++next_;
			++given;
		}
		if (fetched) *fetched = given;
		return given == count ? S_OK : S_FALSE;
	}
	STDMETHODIMP Skip(ULONG count) override {
		for (; count; --count) {
			if (system_ && system_->Skip(1) == S_OK) continue;
			if (next_ >= devices_.size()) return S_FALSE;
			++next_;
		}
		return S_OK;
	}
	STDMETHODIMP Reset() override {
		next_ = 0;
		return system_ ? system_->Reset() : S_OK;
	}
	STDMETHODIMP Clone(IEnumMoniker **out) override {
		if (!out) return E_POINTER;
		*out = nullptr;
		IEnumMoniker *system = nullptr;
		if (system_) {
			HRESULT result = system_->Clone(&system);
			if (FAILED(result)) return result;
		}
		*out = new (std::nothrow) CameraList(system, devices_, next_);
		if (*out) return S_OK;
		if (system) system->Release();
		return E_OUTOFMEMORY;
	}

private:
	~CameraList() {
		if (system_) system_->Release();
	}
	std::atomic<ULONG> references_{ 1 };
	IEnumMoniker *system_;
	std::vector<Device> devices_;
	size_t next_;
};

class DeviceList final : public ICreateDevEnum {
public:
	explicit DeviceList(ICreateDevEnum *system) : system_(system) {}
	STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
		if (!out) return E_POINTER;
		*out = nullptr;
		if (iid == IID_IUnknown || iid == IID_ICreateDevEnum || iid == kExtendedList) {
			*out = this;
			AddRef();
			return S_OK;
		}
		return system_->QueryInterface(iid, out);
	}
	STDMETHODIMP_(ULONG) AddRef() override { return ++references_; }
	STDMETHODIMP_(ULONG) Release() override {
		ULONG left = --references_;
		if (!left) delete this;
		return left;
	}
	STDMETHODIMP CreateClassEnumerator(REFCLSID category, IEnumMoniker **out, DWORD flags) override {
		HRESULT result = system_->CreateClassEnumerator(category, out, flags);
		if (!out || category != CLSID_VideoInputDeviceCategory) return result;
		std::vector<Device> devices = present_devices();
		if (devices.empty()) return result;
		// S_FALSE without a list: the PC has no camera.
		IEnumMoniker *system = result == S_OK ? *out : nullptr;
		if (system && others_hidden()) {
			system->Release();
			system = nullptr;
		}
		IEnumMoniker *extended = new (std::nothrow) CameraList(system, std::move(devices), 0);
		if (!extended) {
			*out = system;
			return system ? S_OK : E_OUTOFMEMORY;
		}
		*out = extended;
		return S_OK;
	}

private:
	~DeviceList() { system_->Release(); }
	std::atomic<ULONG> references_{ 1 };
	ICreateDevEnum *system_;
};

} // namespace

ICreateDevEnum *extend_device_list(ICreateDevEnum *system) {
	IUnknown *known = nullptr;
	if (SUCCEEDED(system->QueryInterface(kExtendedList, (void **)&known))) {
		known->Release();
		return system;
	}
	auto *list = new (std::nothrow) DeviceList(system);
	return list ? list : system;
}

} // namespace xcam
