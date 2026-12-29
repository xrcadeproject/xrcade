#pragma once
// The part of GPU Capture's FastSender the depth hook needs: six shared R8G8B8A8 slots, two shared
// fences and the Local\GpuCapture1_ header. Runs on the render thread only.

#include "depth_hook.h"
#include "gpu_capture_protocol.h"

namespace xdh {

class DepthSender {
public:
	bool open(ID3D11Device *device, ID3D11DeviceContext *context, const char *sender_name);
	bool copy(ID3D11Texture2D *source, UINT width, UINT height);
	void publish();
	void release_slots();
	void close();
	bool ready() const { return hdr_ != nullptr; }

private:
	bool make_fence(ID3D11Device5 *device, ID3D11Fence **fence, HANDLE *handle);
	bool create_slots(UINT width, UINT height);

	HANDLE map_ = nullptr;
	gpucap::Header *hdr_ = nullptr;
	ID3D11Texture2D *textures_[gpucap::kSlots] = {};
	HANDLE slot_handles_[gpucap::kSlots] = {};
	UINT width_ = 0;
	UINT height_ = 0;
	ID3D11Device5 *device5_ = nullptr;
	ID3D11DeviceContext4 *context4_ = nullptr;
	ID3D11Fence *write_fence_ = nullptr;
	ID3D11Fence *read_fence_ = nullptr;
	HANDLE write_fence_handle_ = nullptr;
	HANDLE read_fence_handle_ = nullptr;
	uint64_t write_value_ = 0;
	int pending_slot_ = -1;
};

} // namespace xdh
