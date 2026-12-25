// Shared memory between XRCade and the camera hook in a game (Scripts/GameCamera/CameraBlock.cs, keep
// both in step).
//   Local\xrcade-camera-<pid>           CameraBlock: which cameras there are and what the game does with them
//   Local\xrcade-camera-<pid>-<index>   kFrameSlots pictures of kMaxFrameBytes each
// Either side may come first, so both create the mappings or open the existing ones.
#pragma once

#include <windows.h>

#include <cstddef>
#include <cstdint>

namespace xcam {

constexpr uint32_t kMagic = 0x4D434758; // "XGCM"
constexpr uint32_t kVersion = 1;
constexpr uint32_t kMaxCameras = 4;
constexpr uint32_t kFrameSlots = 3;
constexpr uint32_t kMaxWidth = 1920, kMaxHeight = 1080;
constexpr uint32_t kMaxFrameBytes = kMaxWidth * kMaxHeight * 4;
constexpr uint32_t kMaxExtraDevices = 3;

enum CameraFlags : uint32_t {
	kMirror = 1,
	kHideOthers = 2, // the game sees no other cameras of the PC
};
enum FrameFlags : uint32_t { kBottomUp = 1, kRgba = 2 }; // without kRgba: B, G, R, X

struct FrameInfo {
	volatile LONG64 sequence; // number of the frame, 0 while it is being written
	uint32_t width, height, stride, flags;
};

struct Camera {
	// Written by XRCade.
	volatile LONG enabled;
	uint32_t flags; // CameraFlags
	uint32_t width, height; // the only size offered; 0: the usual sizes
	uint32_t max_fps;
	uint32_t extra_devices; // cameras that show a plain dark picture
	volatile LONG64 heartbeat; // counts up several times a second while XRCade serves this camera
	wchar_t name[64];
	// Written by the DLL.
	volatile LONG listed; // how often the game was told about it
	volatile LONG open; // running streams; XRCade draws while this is not 0
	volatile LONG opened; // counts up with every start
	uint32_t wanted_width, wanted_height, wanted_interval_us;
	volatile LONG64 delivered; // pictures handed to the game
	uint32_t reserved2[8];
	// Written by XRCade.
	volatile LONG64 newest; // number of the newest complete frame, it is in frames[newest % kFrameSlots]
	FrameInfo frames[kFrameSlots];
	uint8_t reserved3[176];
};
static_assert(offsetof(Camera, heartbeat) == 24);
static_assert(offsetof(Camera, name) == 32);
static_assert(offsetof(Camera, listed) == 160);
static_assert(offsetof(Camera, delivered) == 184);
static_assert(offsetof(Camera, newest) == 224);
static_assert(offsetof(Camera, frames) == 232);
static_assert(sizeof(Camera) == 480);

struct CameraBlock {
	uint32_t magic; // written last by the DLL, once the hook works
	uint32_t version;
	uint32_t hooked; // number of functions hooked
	uint32_t came_late; // 1: the game had used DirectShow devices before the DLL was loaded
	uint32_t reserved[12];
	Camera cameras[kMaxCameras];
};
static_assert(offsetof(CameraBlock, cameras) == 64);

// Null until open_block() worked.
extern CameraBlock *g_block;

bool open_block();

// The pixels of one camera, mapped on first use; null when that fails.
const uint8_t *frame_pixels(uint32_t camera);

} // namespace xcam
