#pragma once
// GPU Capture shared-texture protocol: one sender process (the hook, or any app that writes
// this header) hands frames to one receiver process through shared GPU textures.
// Shared memory "Local\GpuCapture1_<sender name>" holds a Header.
//
//  * The sender owns kSlots shared D3D11 textures and two shared D3D11 fences, all with NT
//    handles so D3D12, Vulkan and OpenGL receivers can open them:
//      write fence: signalled by the sender after the back buffer is copied into a slot;
//      read fence:  signalled by the receiver once GL has finished reading a slot.
//    Both waits are GPU-side; neither process ever blocks on the CPU.
//  * The sender never writes the latest slot or any slot in reader_mask (shown, or still read
//    by frames in flight). Receivers reserve at most kSlots - 2, so one slot is always free.
//  * Receiver fast path: GL_EXT_memory_object_win32 imports each slot as a GL texture and
//    GL_EXT_semaphore_win32 imports both fences, so GL waits/signals them directly - no D3D
//    device, no interop locks, no copies. Fallback: WGL_NV_DX_interop + a D3D11.4 device.
//  * D3D12 receiver: OpenSharedHandle on Godot's ID3D12Device, waits/signals on its queue.
//  * Vulkan receiver: VkImage import where the driver allows it, CPU-side fence checks.

#include <windows.h>
#include <cstddef>
#include <cstdint>

namespace gpucap {

constexpr uint32_t kMagic = 0x50435047; // "GPCP"
constexpr uint32_t kVersion = 1;
constexpr int kSlots = 6; // receivers that sync on the CPU keep a few slots reserved while frames are in flight

struct Header {
	uint32_t magic;
	uint32_t version;
	volatile LONG generation; // bumped when slot textures are recreated; 0 = no textures
	uint32_t width;
	uint32_t height;
	uint32_t dxgi_format;
	uint32_t slot_count;
	LUID adapter_luid;
	DWORD sender_pid;
	uint64_t slot_handle[kSlots]; // NT handles in the sender process (DuplicateHandle them)
	uint64_t write_fence_handle; // NT handle in the sender process (DuplicateHandle it)
	uint64_t read_fence_handle; // NT handle in the sender process (DuplicateHandle it)
	volatile LONG64 slot_write_value[kSlots]; // write-fence value marking the slot's last copy; 0 = being written
	volatile LONG64 slot_read_value[kSlots]; // read-fence value marking the receiver done with it
	volatile LONG64 read_fence_next; // last read-fence value the receiver used
	volatile LONG latest_slot; // -1 = nothing published yet
	volatile LONG complete_slot; // newest slot whose copy the GPU finished (for CPU-synced receivers)
	volatile LONG reader_mask; // bit i set = slot i reserved by the receiver (shown or still in flight)
	volatile LONG64 frame; // number of published frames
	volatile LONG64 publish_qpc; // QueryPerformanceCounter at publish
	volatile LONG64 sender_hook_ns_avg; // sender CPU cost per frame (EMA, ns)
	volatile LONG64 skipped_frames; // frames the sender could not publish (no free slot)
	volatile LONG reader_cpu_sync; // receiver checks the write fence on the CPU: sender flushes the signal at once
};

// The hook can be 32-bit while the receiver is 64-bit.
static_assert(sizeof(Header) == 264 && offsetof(Header, slot_handle) == 40, "the layout must not depend on the pointer size");

inline void header_name(wchar_t *out, size_t n, const char *sender) {
	swprintf_s(out, n, L"Local\\GpuCapture1_%hs", sender);
}

// Settings the injector hands to the hook DLL, in shared memory "Local\gpu_capture_cfg_<pid>"
// that exists while the DLL loads.
constexpr unsigned int kHookConfigMagic = 0x48435047; // "GPCH"
constexpr unsigned int kTransportSpout = 1;
constexpr unsigned int kTransportShared = 2;
struct HookConfig {
	unsigned int magic;
	char sender_name[256];
	char log_path[520]; // UTF-8; empty = gpu_capture_hook.log next to the DLL
	unsigned int transport; // kTransport* bit flags; 0 = default (shared textures)
	unsigned int fps_limit; // cap the target's frame rate while hooked; 0 = no cap
};
static_assert(sizeof(HookConfig) == 788, "the layout must not depend on the pointer size");

} // namespace gpucap
