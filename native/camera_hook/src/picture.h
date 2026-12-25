// Turns the newest frame of XRCade into the picture a camera delivers.
#pragma once

#include "camera_block.h"

#include <vector>

namespace xcam {

enum class PixelFormat { Rgb32, Rgb24, Yuy2, Nv12 };

struct PictureLayout {
	PixelFormat format;
	uint32_t width, height;
	bool top_down; // YUY2 and NV12 always are
};

uint32_t row_bytes(const PictureLayout &layout);
uint32_t picture_bytes(const PictureLayout &layout);

class PictureSource {
public:
	// camera: index in the block; dark: a device without a picture of its own.
	PictureSource(uint32_t camera, bool dark) : camera_(camera), dark_(dark) {}

	// The stream (re)starts: pictures from before are not shown.
	void restart();
	// False while a fresh picture may still come. Writes picture_bytes(layout) bytes.
	bool draw(const PictureLayout &layout, uint8_t *target);

private:
	bool copy_newest(uint32_t width, uint32_t height);
	float fade();

	uint32_t camera_;
	bool dark_;
	LONG64 shown_ = 0, stale_ = 0, heartbeat_ = 0;
	ULONGLONG started_ = 0, heartbeat_at_ = 0;
	float fade_ = 0;
	std::vector<uint32_t> pixels_; // top-down, 0xFFRRGGBB
	std::vector<uint32_t> faded_;
	uint32_t width_ = 0, height_ = 0;
};

} // namespace xcam
