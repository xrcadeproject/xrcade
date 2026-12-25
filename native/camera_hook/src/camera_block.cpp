#include "camera_block.h"

#include <cstdio>

namespace xcam {

CameraBlock *g_block = nullptr;

namespace {

const uint8_t *volatile g_pixels[kMaxCameras] = {};

// The handle stays open for the life of the game, so XRCade can restart and connect again.
void *map(const wchar_t *name, DWORD size, DWORD access) {
	HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, size, name);
	if (!mapping) return nullptr;
	void *view = MapViewOfFile(mapping, access, 0, 0, size);
	if (!view) CloseHandle(mapping);
	return view;
}

} // namespace

bool open_block() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-camera-%lu", GetCurrentProcessId());
	g_block = (CameraBlock *)map(name, sizeof(CameraBlock), FILE_MAP_ALL_ACCESS);
	return g_block != nullptr;
}

const uint8_t *frame_pixels(uint32_t camera) {
	if (camera >= kMaxCameras) return nullptr;
	if (!g_pixels[camera]) {
		wchar_t name[64];
		swprintf_s(name, L"Local\\xrcade-camera-%lu-%u", GetCurrentProcessId(), camera);
		void *view = map(name, kMaxFrameBytes * kFrameSlots, FILE_MAP_READ);
		if (view && InterlockedCompareExchangePointer((void *volatile *)&g_pixels[camera], view, nullptr)) UnmapViewOfFile(view);
	}
	return g_pixels[camera];
}

} // namespace xcam
