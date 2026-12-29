#include "depth_sender.h"

#include <cstdio>
#include <cstring>

namespace xdh {

namespace {

// Senders of this process share the counter, so a restarted hook looks like a new set of textures.
LONG g_generation = 0;

} // namespace

bool DepthSender::make_fence(ID3D11Device5 *device, ID3D11Fence **fence, HANDLE *handle) {
	HRESULT hr = device->CreateFence(0, D3D11_FENCE_FLAG_SHARED, __uuidof(ID3D11Fence), (void **)fence);
	if (SUCCEEDED(hr)) hr = (*fence)->CreateSharedHandle(nullptr, GENERIC_ALL, nullptr, handle);
	return SUCCEEDED(hr);
}

bool DepthSender::open(ID3D11Device *device, ID3D11DeviceContext *context, const char *sender_name) {
	if (hdr_) return true;
	if (FAILED(device->QueryInterface(__uuidof(ID3D11Device5), (void **)&device5_))
			|| FAILED(context->QueryInterface(__uuidof(ID3D11DeviceContext4), (void **)&context4_))) {
		log_line("shared textures need ID3D11Device5 and ID3D11DeviceContext4");
		close();
		return false;
	}
	if (!make_fence(device5_, &write_fence_, &write_fence_handle_)
			|| !make_fence(device5_, &read_fence_, &read_fence_handle_)) {
		log_line("shared fence creation failed");
		close();
		return false;
	}
	wchar_t name[256];
	gpucap::header_name(name, 256, sender_name);
	map_ = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(gpucap::Header), name);
	if (!map_) {
		log_line("shared header mapping failed for %s", sender_name);
		close();
		return false;
	}
	hdr_ = (gpucap::Header *)MapViewOfFile(map_, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(gpucap::Header));
	if (!hdr_) {
		log_line("shared header view failed for %s", sender_name);
		close();
		return false;
	}
	if (hdr_->magic == gpucap::kMagic && hdr_->generation > g_generation) g_generation = hdr_->generation;
	hdr_->generation = 0;
	hdr_->magic = gpucap::kMagic;
	hdr_->version = gpucap::kVersion;
	hdr_->slot_count = gpucap::kSlots;
	hdr_->sender_pid = GetCurrentProcessId();
	hdr_->write_fence_handle = (uint64_t)(uintptr_t)write_fence_handle_;
	hdr_->read_fence_handle = (uint64_t)(uintptr_t)read_fence_handle_;
	hdr_->latest_slot = -1;
	hdr_->complete_slot = -1;
	hdr_->reader_mask = 0;
	hdr_->frame = 0;
	// The depth receiver checks the write fence on the CPU, so the signal is submitted at once.
	hdr_->reader_cpu_sync = 1;

	IDXGIDevice *dxgi = nullptr;
	if (SUCCEEDED(device->QueryInterface(__uuidof(IDXGIDevice), (void **)&dxgi))) {
		IDXGIAdapter *adapter = nullptr;
		if (SUCCEEDED(dxgi->GetAdapter(&adapter))) {
			DXGI_ADAPTER_DESC desc;
			adapter->GetDesc(&desc);
			hdr_->adapter_luid = desc.AdapterLuid;
			adapter->Release();
		}
		dxgi->Release();
	}
	return true;
}

void DepthSender::release_slots() {
	if (hdr_) {
		InterlockedExchange(&hdr_->generation, 0);
		InterlockedExchange(&hdr_->latest_slot, -1);
		InterlockedExchange(&hdr_->complete_slot, -1);
	}
	for (int i = 0; i < gpucap::kSlots; ++i) {
		if (textures_[i]) {
			textures_[i]->Release();
			textures_[i] = nullptr;
		}
		if (slot_handles_[i]) {
			CloseHandle(slot_handles_[i]);
			slot_handles_[i] = nullptr;
		}
	}
	pending_slot_ = -1;
	width_ = height_ = 0;
}

void DepthSender::close() {
	release_slots();
	if (read_fence_) {
		read_fence_->Release();
		read_fence_ = nullptr;
	}
	if (write_fence_) {
		write_fence_->Release();
		write_fence_ = nullptr;
	}
	if (read_fence_handle_) {
		CloseHandle(read_fence_handle_);
		read_fence_handle_ = nullptr;
	}
	if (write_fence_handle_) {
		CloseHandle(write_fence_handle_);
		write_fence_handle_ = nullptr;
	}
	if (context4_) {
		context4_->Release();
		context4_ = nullptr;
	}
	if (device5_) {
		device5_->Release();
		device5_ = nullptr;
	}
	if (hdr_) {
		UnmapViewOfFile(hdr_);
		hdr_ = nullptr;
	}
	if (map_) {
		CloseHandle(map_);
		map_ = nullptr;
	}
	write_value_ = 0;
}

bool DepthSender::create_slots(UINT width, UINT height) {
	release_slots();
	++g_generation;
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = width;
	desc.Height = height;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
	desc.SampleDesc.Count = 1;
	desc.Usage = D3D11_USAGE_DEFAULT;
	// Shader resource only: no render-target compression, so every API reads the same bytes.
	desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
	desc.MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
	for (int i = 0; i < gpucap::kSlots; ++i) {
		HRESULT hr = device5_->CreateTexture2D(&desc, nullptr, &textures_[i]);
		HANDLE shared = nullptr;
		IDXGIResource1 *resource = nullptr;
		if (SUCCEEDED(hr)) hr = textures_[i]->QueryInterface(__uuidof(IDXGIResource1), (void **)&resource);
		if (SUCCEEDED(hr))
			hr = resource->CreateSharedHandle(nullptr, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, nullptr,
					&shared);
		if (resource) resource->Release();
		slot_handles_[i] = shared;
		if (FAILED(hr) || !shared) {
			report_failure(xrcade::DepthStatus::Failed, "shared depth slot %d create failed hr=0x%08lx", i,
					(unsigned long)hr);
			release_slots();
			return false;
		}
		hdr_->slot_handle[i] = (uint64_t)(uintptr_t)shared;
		hdr_->slot_write_value[i] = 0;
		hdr_->slot_read_value[i] = 0;
	}
	width_ = width;
	height_ = height;
	hdr_->width = width;
	hdr_->height = height;
	hdr_->dxgi_format = DXGI_FORMAT_R8G8B8A8_UNORM;
	hdr_->latest_slot = -1;
	hdr_->complete_slot = -1;
	MemoryBarrier();
	InterlockedExchange(&hdr_->generation, g_generation);
	return true;
}

bool DepthSender::copy(ID3D11Texture2D *source, UINT width, UINT height) {
	if (!hdr_) return false;
	if (!textures_[0] || width != width_ || height != height_) {
		if (!create_slots(width, height)) return false;
	}
	// A receiver that was killed without closing its fences makes every wait pass at once.
	if (write_fence_->GetCompletedValue() == UINT64_MAX || read_fence_->GetCompletedValue() == UINT64_MAX) {
		log_line("depth receiver ended without closing its fences, replacing them");
		close();
		write_value_ = 0;
		return false;
	}
	UINT64 done = write_fence_->GetCompletedValue();
	LONG complete = hdr_->complete_slot;
	int64_t best = complete >= 0 ? hdr_->slot_write_value[complete] : 0;
	for (int i = 0; i < gpucap::kSlots; ++i) {
		int64_t value = hdr_->slot_write_value[i];
		if (value > best && (UINT64)value <= done) {
			best = value;
			complete = i;
		}
	}
	if (complete != hdr_->complete_slot) InterlockedExchange(&hdr_->complete_slot, complete);

	int slot = -1;
	for (int attempt = 0; attempt < 2 && slot < 0; ++attempt) {
		LONG latest = hdr_->latest_slot, mask = hdr_->reader_mask;
		int64_t oldest = INT64_MAX;
		for (int i = 0; i < gpucap::kSlots; ++i) {
			if (i == latest || i == complete || (mask & (1 << i))) continue;
			// A killed receiver never signals its unread slots: skip those in place of a GPU wait.
			if ((UINT64)hdr_->slot_read_value[i] > read_fence_->GetCompletedValue()) continue;
			if (hdr_->slot_write_value[i] < oldest) {
				oldest = hdr_->slot_write_value[i];
				slot = i;
			}
		}
		if (slot < 0) break;
		int64_t previous = InterlockedExchange64(&hdr_->slot_write_value[slot], 0);
		if (hdr_->reader_mask & (1 << slot)) {
			InterlockedExchange64(&hdr_->slot_write_value[slot], previous);
			slot = -1;
		}
	}
	if (slot < 0) {
		InterlockedIncrement64(&hdr_->skipped_frames);
		return true;
	}
	int64_t read_value = hdr_->slot_read_value[slot];
	if (read_value > 0 && read_fence_->GetCompletedValue() < (UINT64)read_value)
		context4_->Wait(read_fence_, (UINT64)read_value);
	context4_->CopyResource(textures_[slot], source);
	pending_slot_ = slot;
	return true;
}

void DepthSender::publish() {
	if (pending_slot_ < 0 || !hdr_) return;
	int slot = pending_slot_;
	pending_slot_ = -1;
	context4_->Signal(write_fence_, ++write_value_);
	if (hdr_->reader_cpu_sync) context4_->Flush();
	hdr_->slot_write_value[slot] = (int64_t)write_value_;
	MemoryBarrier();
	InterlockedExchange(&hdr_->latest_slot, slot);
	LARGE_INTEGER now;
	QueryPerformanceCounter(&now);
	InterlockedExchange64(&hdr_->publish_qpc, now.QuadPart);
	InterlockedIncrement64(&hdr_->frame);
	if (g_block) InterlockedIncrement64(&g_block->frames);
}

} // namespace xdh
