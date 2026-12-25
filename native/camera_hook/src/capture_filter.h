// The camera as a DirectShow source filter with one output pin.
#pragma once

#include <dshow.h>

#include <cstdint>

namespace xcam {

// One entry of the device list: a camera of XRCade or one of its extra dark ones.
struct Device {
	uint32_t camera; // index in the block
	uint32_t extra; // 0: the camera itself
};

// A new filter with one reference, null when out of memory.
IBaseFilter *create_capture_filter(const Device &device);

} // namespace xcam
