// Lists and opens video cameras the way games do: DirectShow's device list, a capture graph with a
// sample grabber, IAMStreamConfig for the size. Commands come in on stdin, one answer line each.
//   list | open <index> <width> <height> <fps> <rgb32|rgb24|yuy2|nv12> | run | pause | stop | close
//   grab | save <file.bmp> (rgb32 only) | rate <ms> | cycle <times> <index> | q
// --other-camera: the app's own hook adds a camera to the system's list too.
#include <dshow.h>

#include <MinHook.h>

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

#pragma comment(lib, "psapi.lib")
#include <psapi.h>

namespace {

// qedit.h is not part of the Windows SDK any more.
const CLSID kSampleGrabber = { 0xC1F400A0, 0x3F08, 0x11d3, { 0x9F, 0x0B, 0x00, 0x60, 0x08, 0x03, 0x9E, 0x37 } };
const CLSID kNullRenderer = { 0xC1F400A4, 0x3F08, 0x11d3, { 0x9F, 0x0B, 0x00, 0x60, 0x08, 0x03, 0x9E, 0x37 } };
MIDL_INTERFACE("0579154A-2B53-4994-B0D0-E773148EFF85") ISampleGrabberCB : public IUnknown {
	virtual STDMETHODIMP SampleCB(double time, IMediaSample *sample) = 0;
	virtual STDMETHODIMP BufferCB(double time, BYTE *buffer, long length) = 0;
};
MIDL_INTERFACE("6B652FFF-11FE-4fce-92AD-0266B5D7C78F") ISampleGrabber : public IUnknown {
	virtual STDMETHODIMP SetOneShot(BOOL) = 0;
	virtual STDMETHODIMP SetMediaType(const AM_MEDIA_TYPE *) = 0;
	virtual STDMETHODIMP GetConnectedMediaType(AM_MEDIA_TYPE *) = 0;
	virtual STDMETHODIMP SetBufferSamples(BOOL) = 0;
	virtual STDMETHODIMP GetCurrentBuffer(long *, long *) = 0;
	virtual STDMETHODIMP GetCurrentSample(IMediaSample **) = 0;
	virtual STDMETHODIMP SetCallback(ISampleGrabberCB *, long) = 0;
};

template <typename T>
void drop(T *&object) {
	if (object) object->Release();
	object = nullptr;
}

void free_type(AM_MEDIA_TYPE *type) {
	if (!type) return;
	CoTaskMemFree(type->pbFormat);
	CoTaskMemFree(type);
}

GUID subtype(const std::string &name) {
	if (name == "rgb24") return MEDIASUBTYPE_RGB24;
	if (name == "yuy2") return MEDIASUBTYPE_YUY2;
	if (name == "nv12") return { 0x3231564E, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 } };
	return MEDIASUBTYPE_RGB32;
}

double seconds() {
	LARGE_INTEGER t, f;
	QueryPerformanceCounter(&t);
	QueryPerformanceFrequency(&f);
	return (double)t.QuadPart / f.QuadPart;
}

struct Receiver final : ISampleGrabberCB {
	STDMETHODIMP QueryInterface(REFIID iid, void **out) override {
		*out = iid == IID_IUnknown || iid == __uuidof(ISampleGrabberCB) ? this : nullptr;
		return *out ? S_OK : E_NOINTERFACE;
	}
	STDMETHODIMP_(ULONG) AddRef() override { return 2; }
	STDMETHODIMP_(ULONG) Release() override { return 1; }
	STDMETHODIMP SampleCB(double, IMediaSample *) override { return S_OK; }
	STDMETHODIMP BufferCB(double time, BYTE *buffer, long length) override {
		std::lock_guard lock(mutex);
		picture.assign(buffer, buffer + length);
		if (count && time <= last_time) ++backwards;
		last_time = time;
		arrived.push_back(seconds());
		++count;
		return S_OK;
	}
	void clear() {
		std::lock_guard lock(mutex);
		picture.clear();
		arrived.clear();
		count = backwards = 0;
		last_time = 0;
	}
	std::mutex mutex;
	std::vector<BYTE> picture;
	std::vector<double> arrived;
	int count = 0, backwards = 0;
	double last_time = 0;
} g_receiver;

struct Capture {
	IGraphBuilder *graph = nullptr;
	ICaptureGraphBuilder2 *builder = nullptr;
	IBaseFilter *camera = nullptr, *grabber_filter = nullptr, *sink = nullptr;
	ISampleGrabber *grabber = nullptr;
	IMediaControl *control = nullptr;
	int width = 0, height = 0;
	std::string format;
} g_capture;

std::wstring property(IPropertyBag *bag, const wchar_t *name) {
	VARIANT value;
	VariantInit(&value);
	std::wstring text = SUCCEEDED(bag->Read(name, &value, nullptr)) && value.vt == VT_BSTR ? value.bstrVal : L"?";
	VariantClear(&value);
	return text;
}

// index -1: print every camera.
IMoniker *enumerate(int index) {
	ICreateDevEnum *devices = nullptr;
	if (FAILED(CoCreateInstance(CLSID_SystemDeviceEnum, nullptr, CLSCTX_INPROC_SERVER, IID_ICreateDevEnum, (void **)&devices))) return nullptr;
	IEnumMoniker *list = nullptr;
	IMoniker *found = nullptr;
	std::wstring line;
	if (devices->CreateClassEnumerator(CLSID_VideoInputDeviceCategory, &list, 0) == S_OK) {
		IMoniker *moniker = nullptr;
		for (int i = 0; !found && list->Next(1, &moniker, nullptr) == S_OK; ++i) {
			IPropertyBag *bag = nullptr;
			if (index == i) {
				found = moniker;
				break;
			}
			if (index < 0 && SUCCEEDED(moniker->BindToStorage(nullptr, nullptr, IID_IPropertyBag, (void **)&bag))) {
				line += property(bag, L"FriendlyName") + L"," + property(bag, L"DevicePath") + L"|";
				bag->Release();
			} else if (index < 0) {
				LPOLESTR name = nullptr;
				IBindCtx *context = nullptr;
				CreateBindCtx(0, &context);
				if (SUCCEEDED(moniker->GetDisplayName(context, nullptr, &name))) line += std::wstring(name) + L"|";
				CoTaskMemFree(name);
				drop(context);
			}
			moniker->Release();
		}
	}
	drop(list);
	drop(devices);
	if (index < 0) printf("%ls\n", line.empty() ? L"none" : line.c_str());
	return found;
}

void close_camera() {
	Capture &c = g_capture;
	if (c.control) c.control->Stop();
	if (c.grabber) c.grabber->SetCallback(nullptr, 1);
	drop(c.control);
	drop(c.grabber);
	drop(c.camera);
	drop(c.grabber_filter);
	drop(c.sink);
	drop(c.builder);
	drop(c.graph);
}

HRESULT open_camera(int index, int width, int height, int fps, const std::string &format) {
	close_camera();
	Capture &c = g_capture;
	IMoniker *moniker = enumerate(index);
	if (!moniker) return E_INVALIDARG;
	HRESULT hr = moniker->BindToObject(nullptr, nullptr, IID_IBaseFilter, (void **)&c.camera);
	moniker->Release();
	auto step = [&](HRESULT next) { hr = FAILED(hr) ? hr : next; return SUCCEEDED(hr); };
	auto make = [](REFCLSID id, REFIID iid, void **out) { return CoCreateInstance(id, nullptr, CLSCTX_INPROC_SERVER, iid, out); };
	step(make(CLSID_FilterGraph, IID_IGraphBuilder, (void **)&c.graph));
	step(make(CLSID_CaptureGraphBuilder2, IID_ICaptureGraphBuilder2, (void **)&c.builder));
	step(make(kSampleGrabber, IID_IBaseFilter, (void **)&c.grabber_filter));
	if (!step(make(kNullRenderer, IID_IBaseFilter, (void **)&c.sink))) return hr;
	c.grabber_filter->QueryInterface(__uuidof(ISampleGrabber), (void **)&c.grabber);
	step(c.builder->SetFiltergraph(c.graph));
	step(c.graph->AddFilter(c.camera, L"camera"));
	step(c.graph->AddFilter(c.grabber_filter, L"grabber"));
	step(c.graph->AddFilter(c.sink, L"sink"));
	IAMStreamConfig *config = nullptr;
	if (!step(c.builder->FindInterface(&PIN_CATEGORY_CAPTURE, &MEDIATYPE_Video, c.camera, IID_IAMStreamConfig, (void **)&config))) return hr;
	int count = 0, size = 0, best = -1;
	long best_distance = MAXLONG;
	config->GetNumberOfCapabilities(&count, &size);
	std::vector<BYTE> caps(size);
	for (int i = 0; i < count; ++i) {
		AM_MEDIA_TYPE *type = nullptr;
		if (config->GetStreamCaps(i, &type, caps.data()) != S_OK) continue;
		const auto *range = (const VIDEO_STREAM_CONFIG_CAPS *)caps.data();
		if (range->OutputGranularityX < 1 || range->OutputGranularityY < 1) {
			free_type(type);
			continue;
		}
		auto *info = (VIDEOINFOHEADER *)type->pbFormat;
		long distance = std::abs(info->bmiHeader.biWidth - width) + std::abs(info->bmiHeader.biHeight - height) + (type->subtype != subtype(format));
		if (distance < best_distance) best_distance = distance, best = i;
		free_type(type);
	}
	AM_MEDIA_TYPE *type = nullptr;
	if (step(config->GetStreamCaps(best, &type, caps.data()))) {
		auto *info = (VIDEOINFOHEADER *)type->pbFormat;
		info->AvgTimePerFrame = 10000000 / fps;
		step(config->SetFormat(type));
		c.width = info->bmiHeader.biWidth;
		c.height = info->bmiHeader.biHeight;
		free_type(type);
	}
	config->Release();
	AM_MEDIA_TYPE wanted = {};
	wanted.majortype = MEDIATYPE_Video;
	wanted.subtype = subtype(format);
	wanted.formattype = FORMAT_VideoInfo;
	step(c.grabber->SetMediaType(&wanted));
	step(c.builder->RenderStream(&PIN_CATEGORY_CAPTURE, &MEDIATYPE_Video, c.camera, c.grabber_filter, c.sink));
	c.grabber->SetBufferSamples(TRUE);
	g_receiver.clear();
	c.grabber->SetCallback(&g_receiver, 1);
	step(c.graph->QueryInterface(IID_IMediaControl, (void **)&c.control));
	c.format = format;
	return hr;
}

// Colour in the middle of a quarter of the picture, as a viewer sees it.
void colour_at(double fx, double fy, int out[3]) {
	const Capture &c = g_capture;
	const std::vector<BYTE> &p = g_receiver.picture;
	int x = (int)(c.width * fx) & ~1, y = (int)(c.height * fy) & ~1;
	auto yuv = [&](int l, int u, int v) {
		out[0] = (int)std::lround(1.164 * (l - 16) + 1.596 * (v - 128));
		out[1] = (int)std::lround(1.164 * (l - 16) - 0.392 * (u - 128) - 0.813 * (v - 128));
		out[2] = (int)std::lround(1.164 * (l - 16) + 2.017 * (u - 128));
	};
	if (c.format == "yuy2") {
		const BYTE *at = &p[(y * c.width + x) * 2];
		yuv(at[0], at[1], at[3]);
	} else if (c.format == "nv12") {
		const BYTE *uv = &p[c.width * c.height + y / 2 * c.width + x];
		yuv(p[y * c.width + x], uv[0], uv[1]);
	} else {
		int bytes = c.format == "rgb24" ? 3 : 4, stride = (c.width * bytes + 3) & ~3;
		const BYTE *at = &p[(c.height - 1 - y) * stride + x * bytes];
		out[0] = at[2], out[1] = at[1], out[2] = at[0];
	}
}

void grab() {
	std::lock_guard lock(g_receiver.mutex);
	if (g_receiver.picture.empty()) {
		puts("none");
		return;
	}
	printf("%d", g_receiver.count);
	for (double y : { .25, .75 })
		for (double x : { .25, .75 }) {
			int c[3];
			colour_at(x, y, c);
			printf(" %d,%d,%d", c[0], c[1], c[2]);
		}
	puts("");
}

void save(const char *path) {
	std::lock_guard lock(g_receiver.mutex);
	FILE *file = g_receiver.picture.empty() ? nullptr : fopen(path, "wb");
	if (!file) {
		puts("none");
		return;
	}
	BITMAPINFOHEADER info = { sizeof(info), g_capture.width, g_capture.height, 1, 32 };
	const DWORD offset = sizeof(BITMAPFILEHEADER) + sizeof(info);
	BITMAPFILEHEADER header = { 0x4D42, offset + (DWORD)g_receiver.picture.size(), 0, 0, offset };
	fwrite(&header, sizeof header, 1, file);
	fwrite(&info, sizeof info, 1, file);
	fwrite(g_receiver.picture.data(), 1, g_receiver.picture.size(), file);
	fclose(file);
	puts("ok");
}

void rate(int ms) {
	g_receiver.clear();
	Sleep(ms);
	std::lock_guard lock(g_receiver.mutex);
	const auto &t = g_receiver.arrived;
	double worst = 0;
	for (size_t i = 1; i < t.size(); ++i) worst = std::max(worst, t[i] - t[i - 1]);
	double fps = t.size() > 1 ? (t.size() - 1) / (t.back() - t.front()) : 0;
	printf("%.2f %.1f %d\n", fps, worst * 1000, g_receiver.backwards);
}

void cycle(int times, int index) {
	DWORD handles_before = 0, handles_after = 0;
	PROCESS_MEMORY_COUNTERS_EX before = { sizeof before }, after = { sizeof after };
	int pictures = 0;
	double slowest_stop = 0;
	for (int i = -3; i < times; ++i) {
		if (i == 0) {
			GetProcessHandleCount(GetCurrentProcess(), &handles_before);
			GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS *)&before, sizeof before);
		}
		if (FAILED(open_camera(index, 1280, 960, 30, "rgb32"))) break;
		g_capture.control->Run();
		for (int wait = 0; wait < 400 && !g_receiver.count; ++wait) Sleep(5);
		pictures += i >= 0 && g_receiver.count > 0;
		double start = seconds();
		close_camera();
		slowest_stop = std::max(slowest_stop, seconds() - start);
	}
	GetProcessHandleCount(GetCurrentProcess(), &handles_after);
	GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS *)&after, sizeof after);
	printf("%d %d %lld %.0f\n", pictures, (int)handles_after - (int)handles_before, ((long long)after.PrivateUsage - (long long)before.PrivateUsage) / 1024, slowest_stop * 1000);
}

// ---- another tool that extends the same list ------------------------------

struct OneMore final : IEnumMoniker {
	IEnumMoniker *rest = nullptr;
	bool done = false;
	STDMETHODIMP QueryInterface(REFIID, void **out) override { *out = nullptr; return E_NOINTERFACE; }
	STDMETHODIMP_(ULONG) AddRef() override { return 2; }
	STDMETHODIMP_(ULONG) Release() override { drop(rest); return 1; }
	STDMETHODIMP Next(ULONG, IMoniker **out, ULONG *fetched) override {
		if (done) return rest ? rest->Next(1, out, fetched) : S_FALSE;
		done = true;
		if (fetched) *fetched = 1;
		return CreateFileMoniker(L"C:\\other-camera", out);
	}
	STDMETHODIMP Skip(ULONG) override { return E_NOTIMPL; }
	STDMETHODIMP Reset() override { return E_NOTIMPL; }
	STDMETHODIMP Clone(IEnumMoniker **) override { return E_NOTIMPL; }
} g_one_more;

struct OtherList final : ICreateDevEnum {
	ICreateDevEnum *before = nullptr;
	STDMETHODIMP QueryInterface(REFIID, void **out) override { *out = nullptr; return E_NOINTERFACE; }
	STDMETHODIMP_(ULONG) AddRef() override { return 2; }
	STDMETHODIMP_(ULONG) Release() override { drop(before); return 1; }
	STDMETHODIMP CreateClassEnumerator(REFCLSID category, IEnumMoniker **out, DWORD flags) override {
		drop(g_one_more.rest);
		before->CreateClassEnumerator(category, &g_one_more.rest, flags);
		g_one_more.done = false;
		*out = &g_one_more;
		return S_OK;
	}
} g_other_list;

decltype(&::CoCreateInstance) g_create = nullptr;
HRESULT STDAPICALLTYPE other_create(REFCLSID clsid, LPUNKNOWN outer, DWORD context, REFIID iid, LPVOID *out) {
	HRESULT result = g_create(clsid, outer, context, iid, out);
	if (FAILED(result) || clsid != CLSID_SystemDeviceEnum) return result;
	g_other_list.before = (ICreateDevEnum *)*out;
	*out = &g_other_list;
	return S_OK;
}

} // namespace

int main(int argc, char **argv) {
	CoInitializeEx(nullptr, COINIT_MULTITHREADED);
	if (argc > 1 && !strcmp(argv[1], "--other-camera")) {
		void *target = (void *)GetProcAddress(GetModuleHandleW(L"ole32.dll"), "CoCreateInstance");
		MH_Initialize();
		MH_CreateHook(target, (void *)&other_create, (void **)&g_create);
		MH_EnableHook(target);
	}
	setvbuf(stdout, nullptr, _IONBF, 0);
	puts("ready");
	char line[256];
	while (fgets(line, sizeof line, stdin)) {
		int a = 0, b = 0, c = 0, d = 0;
		char word[32] = "", format[32] = "rgb32";
		if (sscanf(line, "%31s", word) != 1) continue;
		std::string command = word;
		auto answer = [](HRESULT hr) { printf(SUCCEEDED(hr) ? "ok\n" : "error %08lx\n", (unsigned long)hr); };
		IMediaControl *control = g_capture.control;
		if (command == "q") break;
		else if (command == "list") enumerate(-1);
		else if (command == "open") {
			sscanf(line, "%*s %d %d %d %d %31s", &a, &b, &c, &d, format);
			HRESULT hr = open_camera(a, b, c, d, format);
			if (SUCCEEDED(hr)) printf("%d %d\n", g_capture.width, g_capture.height);
			else answer(hr);
		} else if (command == "run") g_receiver.clear(), answer(control ? control->Run() : E_FAIL);
		else if (command == "pause") answer(control ? control->Pause() : E_FAIL);
		else if (command == "stop") answer(control ? control->Stop() : E_FAIL);
		else if (command == "close") close_camera(), answer(S_OK);
		else if (command == "grab") grab();
		else if (command == "save") {
			char path[200] = "";
			sscanf(line, "%*s %199s", path);
			save(path);
		} else if (command == "rate") sscanf(line, "%*s %d", &a), rate(a);
		else if (command == "cycle") sscanf(line, "%*s %d %d", &a, &b), cycle(a, b);
		else puts("?");
	}
	close_camera();
	return 0;
}
