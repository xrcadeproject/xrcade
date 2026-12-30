#include "depth_hook.h"
#include "layer_capture.h"
#include "depth_sender.h"

#include <MinHook.h>

#include "depth_convert_cs.h"

#include <algorithm>
#include <climits>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace xdh {

bool start_depth_capture();

} // namespace xdh

namespace {

using namespace xdh;

constexpr int kMaxFrameDepths = 32;
constexpr int kMaxHistory = 64;
constexpr int kAverageFrames = 30;
constexpr int kMaxOutputSide = 1024;

struct FrameDepth {
	ID3D11Texture2D *texture = nullptr;
	D3D11_TEXTURE2D_DESC desc = {};
	uint32_t draws = 0;
	bool cleared = false;
	float clear_depth = 0.0f;
};

// One entry per kind of buffer: engines draw the same view into several equal textures in turn.
struct DepthHistory {
	D3D11_TEXTURE2D_DESC desc = {};
	uint32_t draws[kAverageFrames] = {};
	int next = 0;
	int filled = 0;
	bool cleared = false;
	float clear_depth = 0.0f;
	bool used = false;
	uint32_t age = 0;
};

using PresentFn = HRESULT(STDMETHODCALLTYPE *)(IDXGISwapChain *, UINT, UINT);
using DrawIndexedFn = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT, UINT, INT);
using DrawFn = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT, UINT);
using DrawIndexedInstancedFn = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT, UINT, UINT, INT, UINT);
using DrawInstancedFn = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT, UINT, UINT, UINT);
using OMSetRenderTargetsFn = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT, ID3D11RenderTargetView *const *,
		ID3D11DepthStencilView *);
using OMSetRenderTargetsAndUAVFn = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, UINT,
		ID3D11RenderTargetView *const *, ID3D11DepthStencilView *, UINT, UINT, ID3D11UnorderedAccessView *const *,
		const UINT *);
using ClearDepthStencilViewFn = void(STDMETHODCALLTYPE *)(ID3D11DeviceContext *, ID3D11DepthStencilView *, UINT,
		FLOAT, UINT8);

ID3D11Device *g_device = nullptr;
ID3D11DeviceContext *g_context = nullptr;

FrameDepth g_frame[kMaxFrameDepths];
int g_frame_count = 0;
FrameDepth *g_current = nullptr;
DepthHistory g_history[kMaxHistory];
int g_history_count = 0;
bool g_has_chosen = false;
D3D11_TEXTURE2D_DESC g_chosen_desc = {};
float g_chosen_clear = 0.0f;
bool g_chosen_cleared = false;

UINT g_back_width = 0;
UINT g_back_height = 0;
bool g_active = false;
uint64_t g_first_draw_ms = 0;
bool g_saw_draw = false;

ID3D11Texture2D *g_copy_texture = nullptr;
D3D11_TEXTURE2D_DESC g_copy_desc = {};
ID3D11ShaderResourceView *g_copy_srv = nullptr;
DXGI_FORMAT g_copy_srv_format = DXGI_FORMAT_UNKNOWN;
bool g_have_copy = false;
bool g_frame_failed = false;
uint32_t g_copied_draws = 0;
D3D11_TEXTURE2D_DESC g_copied_desc = {};

ID3D11ComputeShader *g_compute_shader = nullptr;
ID3D11Buffer *g_constants = nullptr;
ID3D11Texture2D *g_output = nullptr;
ID3D11UnorderedAccessView *g_output_uav = nullptr;
UINT g_output_width = 0;
UINT g_output_height = 0;

DepthSender g_sender;
char g_sender_name[64] = {};

uint32_t g_request = (uint32_t)xrcade::DepthRequest::Depth;
bool g_layer_on = false;
bool g_layer_two = false;
int64_t g_layer_draw_ticks = 0;

thread_local int t_inside = 0;

PresentFn g_present = nullptr;
DrawIndexedFn g_draw_indexed = nullptr;
DrawFn g_draw = nullptr;
DrawIndexedInstancedFn g_draw_indexed_instanced = nullptr;
DrawInstancedFn g_draw_instanced = nullptr;
OMSetRenderTargetsFn g_om_set = nullptr;
OMSetRenderTargetsAndUAVFn g_om_set_uav = nullptr;
ClearDepthStencilViewFn g_clear_depth = nullptr;

class Inside {
public:
	Inside() { ++t_inside; }
	~Inside() { --t_inside; }
};

bool supported_depth_format(DXGI_FORMAT format, DXGI_FORMAT *sampled) {
	switch (format) {
	case DXGI_FORMAT_R16_TYPELESS:
	case DXGI_FORMAT_R16_UNORM:
	case DXGI_FORMAT_D16_UNORM:
		*sampled = DXGI_FORMAT_R16_UNORM;
		return true;
	case DXGI_FORMAT_R24G8_TYPELESS:
	case DXGI_FORMAT_R24_UNORM_X8_TYPELESS:
	case DXGI_FORMAT_D24_UNORM_S8_UINT:
		*sampled = DXGI_FORMAT_R24_UNORM_X8_TYPELESS;
		return true;
	case DXGI_FORMAT_R32_TYPELESS:
	case DXGI_FORMAT_R32_FLOAT:
	case DXGI_FORMAT_D32_FLOAT:
		*sampled = DXGI_FORMAT_R32_FLOAT;
		return true;
	case DXGI_FORMAT_R32G8X24_TYPELESS:
	case DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS:
	case DXGI_FORMAT_D32_FLOAT_S8X24_UINT:
		*sampled = DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS;
		return true;
	default:
		return false;
	}
}

bool same_desc(const D3D11_TEXTURE2D_DESC &a, const D3D11_TEXTURE2D_DESC &b) {
	return a.Width == b.Width && a.Height == b.Height && a.Format == b.Format
			&& a.MipLevels == b.MipLevels && a.ArraySize == b.ArraySize
			&& a.SampleDesc.Count == b.SampleDesc.Count && a.SampleDesc.Quality == b.SampleDesc.Quality;
}

FrameDepth *find_frame(ID3D11Texture2D *texture) {
	for (int i = 0; i < g_frame_count; ++i)
		if (g_frame[i].texture == texture) return &g_frame[i];
	return nullptr;
}

FrameDepth *add_frame(ID3D11Texture2D *texture, const D3D11_TEXTURE2D_DESC &desc) {
	if (g_frame_count >= kMaxFrameDepths) return nullptr;
	FrameDepth &entry = g_frame[g_frame_count++];
	entry = {};
	entry.texture = texture;
	texture->AddRef();
	entry.desc = desc;
	return &entry;
}

bool is_chosen(const D3D11_TEXTURE2D_DESC &desc) {
	return g_has_chosen && same_desc(desc, g_chosen_desc);
}

DepthHistory *find_history(const D3D11_TEXTURE2D_DESC &desc) {
	for (int i = 0; i < g_history_count; ++i)
		if (same_desc(g_history[i].desc, desc)) return &g_history[i];
	return nullptr;
}

DepthHistory *history_of(const D3D11_TEXTURE2D_DESC &desc) {
	if (DepthHistory *known = find_history(desc)) return known;
	DepthHistory *entry = nullptr;
	if (g_history_count < kMaxHistory) {
		entry = &g_history[g_history_count++];
	} else {
		for (int i = 0; i < g_history_count; ++i) {
			if (is_chosen(g_history[i].desc)) continue;
			if (!entry || g_history[i].age >= entry->age) entry = &g_history[i];
		}
		if (!entry) return nullptr;
	}
	*entry = {};
	entry->desc = desc;
	return entry;
}

float history_average(const DepthHistory &entry) {
	if (!entry.filled) return 0.0f;
	float sum = 0.0f;
	for (int i = 0; i < entry.filled; ++i) sum += (float)entry.draws[i];
	return sum / (float)kAverageFrames;
}

void update_history() {
	for (int i = 0; i < g_history_count; ++i) {
		DepthHistory &entry = g_history[i];
		if (entry.age < UINT32_MAX) ++entry.age;
		entry.draws[entry.next] = 0;
		entry.next = (entry.next + 1) % kAverageFrames;
		if (entry.filled < kAverageFrames) ++entry.filled;
	}
	for (int i = 0; i < g_frame_count; ++i) {
		FrameDepth &frame = g_frame[i];
		DepthHistory *entry = history_of(frame.desc);
		if (!entry) continue;
		int index = (entry->next + kAverageFrames - 1) % kAverageFrames;
		entry->draws[index] += frame.draws;
		entry->used = true;
		entry->age = 0;
		if (frame.cleared) {
			entry->cleared = true;
			entry->clear_depth = frame.clear_depth;
		}
	}
}

bool eligible(const DepthHistory &entry) {
	if (g_back_width == 0 || g_back_height == 0) return false;
	if (entry.age > 2) return false;
	return entry.desc.Width * 2 >= g_back_width && entry.desc.Height * 2 >= g_back_height;
}

// A 3D view starts with a clear, the buffer of a flat HUD may never get one.
bool better(const DepthHistory &a, const DepthHistory &b, float lead) {
	if (a.cleared != b.cleared) return a.cleared;
	return history_average(a) > history_average(b) * lead;
}

void choose_buffer() {
	DepthHistory *best = nullptr;
	for (int i = 0; i < g_history_count; ++i) {
		DepthHistory &entry = g_history[i];
		if (!eligible(entry) || history_average(entry) <= 0.0f) continue;
		if (!best || better(entry, *best, 1.0f)) best = &entry;
	}
	DepthHistory *current = g_has_chosen ? find_history(g_chosen_desc) : nullptr;
	if (current && eligible(*current) && (!best || !better(*best, *current, 1.5f))) return;
	g_has_chosen = best != nullptr;
	if (best) g_chosen_desc = best->desc;
}

FrameDepth *chosen_in_frame() {
	FrameDepth *most = nullptr;
	for (int i = 0; i < g_frame_count; ++i) {
		FrameDepth &entry = g_frame[i];
		if (is_chosen(entry.desc) && entry.draws > 0 && (!most || entry.draws > most->draws)) most = &entry;
	}
	return most;
}

void publish_candidates() {
	if (!g_block) return;
	int order[kMaxHistory];
	int count = 0;
	for (int i = 0; i < g_history_count; ++i)
		if (g_history[i].used) order[count++] = i;
	std::sort(order, order + count, [](int a, int b) {
		return history_average(g_history[a]) > history_average(g_history[b]);
	});
	int listed = std::min(count, xrcade::kDepthCandidates);
	for (int i = 0; i < listed; ++i) {
		const DepthHistory &entry = g_history[order[i]];
		xrcade::DepthCandidate &candidate = g_block->candidates[i];
		candidate.width = entry.desc.Width;
		candidate.height = entry.desc.Height;
		candidate.format = (uint32_t)entry.desc.Format;
		candidate.samples = entry.desc.SampleDesc.Count;
		candidate.draws_per_frame = history_average(entry);
		candidate.clear_depth = entry.cleared ? entry.clear_depth : -1.0f;
		candidate.chosen = is_chosen(entry.desc) ? 1u : 0u;
		candidate.reserved = 0;
	}
	for (int i = listed; i < xrcade::kDepthCandidates; ++i) g_block->candidates[i] = {};
	InterlockedExchange((volatile LONG *)&g_block->candidate_count, listed);
}

void release_copy() {
	if (g_copy_srv) {
		g_copy_srv->Release();
		g_copy_srv = nullptr;
	}
	if (g_copy_texture) {
		g_copy_texture->Release();
		g_copy_texture = nullptr;
	}
	g_copy_desc = {};
	g_copy_srv_format = DXGI_FORMAT_UNKNOWN;
	g_have_copy = false;
	g_copied_draws = 0;
	g_copied_desc = {};
}

void release_output() {
	if (g_output_uav) {
		g_output_uav->Release();
		g_output_uav = nullptr;
	}
	if (g_output) {
		g_output->Release();
		g_output = nullptr;
	}
	g_output_width = g_output_height = 0;
}

void release_frame() {
	for (int i = 0; i < g_frame_count; ++i) {
		if (g_frame[i].texture) g_frame[i].texture->Release();
	}
	g_frame_count = 0;
	g_current = nullptr;
}

void reset_statistics() {
	release_frame();
	g_history_count = 0;
	g_has_chosen = false;
	g_chosen_cleared = false;
	g_chosen_clear = 0;
	g_first_draw_ms = 0;
	g_saw_draw = false;
	if (g_block) {
		InterlockedExchange((volatile LONG *)&g_block->candidate_count, 0);
	}
}

void release_gpu_objects() {
	release_copy();
	release_output();
	release_frame();
	g_sender.close();
	if (g_constants) {
		g_constants->Release();
		g_constants = nullptr;
	}
	if (g_compute_shader) {
		g_compute_shader->Release();
		g_compute_shader = nullptr;
	}
}

bool ensure_copy_texture(const D3D11_TEXTURE2D_DESC &source) {
	if (source.SampleDesc.Count > 1) {
		report_failure(xrcade::DepthStatus::Unsupported, "depth buffer %ux%u is multisampled (%u samples)",
				source.Width, source.Height, source.SampleDesc.Count);
		return false;
	}
	DXGI_FORMAT sampled = DXGI_FORMAT_UNKNOWN;
	if (!supported_depth_format(source.Format, &sampled)) {
		report_failure(xrcade::DepthStatus::Unsupported, "depth buffer format %u is not supported",
				(unsigned)source.Format);
		return false;
	}
	if (g_copy_texture && same_desc(g_copy_desc, source) && g_copy_srv) return true;
	release_copy();
	D3D11_TEXTURE2D_DESC desc = source;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	switch (source.Format) {
	case DXGI_FORMAT_R16_TYPELESS:
	case DXGI_FORMAT_R16_UNORM:
	case DXGI_FORMAT_D16_UNORM:
		desc.Format = DXGI_FORMAT_R16_TYPELESS;
		break;
	case DXGI_FORMAT_R24G8_TYPELESS:
	case DXGI_FORMAT_R24_UNORM_X8_TYPELESS:
	case DXGI_FORMAT_D24_UNORM_S8_UINT:
		desc.Format = DXGI_FORMAT_R24G8_TYPELESS;
		break;
	case DXGI_FORMAT_R32_TYPELESS:
	case DXGI_FORMAT_R32_FLOAT:
	case DXGI_FORMAT_D32_FLOAT:
		desc.Format = DXGI_FORMAT_R32_TYPELESS;
		break;
	case DXGI_FORMAT_R32G8X24_TYPELESS:
	case DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS:
	case DXGI_FORMAT_D32_FLOAT_S8X24_UINT:
		desc.Format = DXGI_FORMAT_R32G8X24_TYPELESS;
		break;
	default:
		break;
	}
	desc.Usage = D3D11_USAGE_DEFAULT;
	desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
	desc.CPUAccessFlags = 0;
	desc.MiscFlags = 0;
	HRESULT hr = g_device->CreateTexture2D(&desc, nullptr, &g_copy_texture);
	if (FAILED(hr)) {
		report_failure(xrcade::DepthStatus::Failed, "copy texture create failed hr=0x%08lx", (unsigned long)hr);
		return false;
	}
	DXGI_FORMAT view_format = sampled;
	D3D11_SHADER_RESOURCE_VIEW_DESC srv = {};
	srv.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
	srv.Texture2D.MostDetailedMip = 0;
	srv.Texture2D.MipLevels = 1;
	srv.Format = view_format;
	hr = g_device->CreateShaderResourceView(g_copy_texture, &srv, &g_copy_srv);
	if (FAILED(hr) && view_format == DXGI_FORMAT_R24_UNORM_X8_TYPELESS) {
		srv.Format = DXGI_FORMAT_D24_UNORM_S8_UINT;
		hr = g_device->CreateShaderResourceView(g_copy_texture, &srv, &g_copy_srv);
	}
	if (FAILED(hr) && view_format == DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS) {
		srv.Format = DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
		hr = g_device->CreateShaderResourceView(g_copy_texture, &srv, &g_copy_srv);
	}
	if (FAILED(hr)) {
		UINT support = 0;
		g_device->CheckFormatSupport(view_format, &support);
		report_failure(xrcade::DepthStatus::Failed,
				"depth resource view create failed hr=0x%08lx format %u support 0x%x tex %ux%u fmt %u",
				(unsigned long)hr, (unsigned)view_format, support, desc.Width, desc.Height, (unsigned)desc.Format);
		release_copy();
		return false;
	}
	g_copy_desc = source;
	g_copy_srv_format = view_format;
	return true;
}

bool copy_depth(FrameDepth &entry) {
	g_frame_failed = true;
	if (!ensure_copy_texture(entry.desc)) return false;
	g_context->CopySubresourceRegion(g_copy_texture, 0, 0, 0, 0, entry.texture, 0, nullptr);
	g_have_copy = true;
	g_frame_failed = false;
	g_copied_draws = entry.draws;
	g_copied_desc = entry.desc;
	return true;
}

bool ensure_conversion_objects() {
	if (g_compute_shader && g_constants) return true;
	if (g_device->GetFeatureLevel() < D3D_FEATURE_LEVEL_11_0) {
		report_failure(xrcade::DepthStatus::Unsupported, "Direct3D feature level 11.0 is needed");
		return false;
	}
	HRESULT hr = g_compute_shader ? S_OK
			: g_device->CreateComputeShader(g_depth_convert_cs, sizeof(g_depth_convert_cs), nullptr, &g_compute_shader);
	if (FAILED(hr)) {
		report_failure(xrcade::DepthStatus::Failed, "compute shader create failed hr=0x%08lx", (unsigned long)hr);
		return false;
	}
	D3D11_BUFFER_DESC buffer = {};
	buffer.ByteWidth = 16;
	buffer.Usage = D3D11_USAGE_DEFAULT;
	buffer.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
	hr = g_device->CreateBuffer(&buffer, nullptr, &g_constants);
	if (FAILED(hr)) {
		report_failure(xrcade::DepthStatus::Failed, "constant buffer create failed hr=0x%08lx", (unsigned long)hr);
		return false;
	}
	return true;
}

bool ensure_output(UINT width, UINT height) {
	if (g_output && g_output_uav && g_output_width == width && g_output_height == height) return true;
	release_output();
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = width;
	desc.Height = height;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
	desc.SampleDesc.Count = 1;
	desc.Usage = D3D11_USAGE_DEFAULT;
	desc.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
	HRESULT hr = g_device->CreateTexture2D(&desc, nullptr, &g_output);
	if (FAILED(hr)) {
		report_failure(xrcade::DepthStatus::Failed, "output texture create failed hr=0x%08lx", (unsigned long)hr);
		return false;
	}
	hr = g_device->CreateUnorderedAccessView(g_output, nullptr, &g_output_uav);
	if (FAILED(hr)) {
		report_failure(xrcade::DepthStatus::Failed, "output view create failed hr=0x%08lx", (unsigned long)hr);
		release_output();
		return false;
	}
	g_output_width = width;
	g_output_height = height;
	return true;
}

bool convert_picture() {
	if (!g_have_copy || !ensure_conversion_objects()) return false;
	const D3D11_TEXTURE2D_DESC &source = g_copied_desc;
	UINT longest = std::max(source.Width, source.Height);
	UINT divisor = (longest + kMaxOutputSide - 1) / kMaxOutputSide;
	if (divisor == 0) divisor = 1;
	UINT output_width = (source.Width + divisor - 1) / divisor;
	UINT output_height = (source.Height + divisor - 1) / divisor;
	if (!ensure_output(output_width, output_height)) return false;

	uint32_t parameters[4] = { source.Width, source.Height, divisor, g_chosen_cleared && g_chosen_clear < 0.5f ? 1u : 0u };
	g_context->UpdateSubresource(g_constants, 0, nullptr, parameters, 0, 0);

	// Only these four compute slots are touched, so only they are put back. Swapping the whole context state costs more.
	ID3D11ComputeShader *game_shader = nullptr;
	ID3D11ClassInstance *game_classes[256] = {};
	UINT game_class_count = 256;
	ID3D11Buffer *game_constants = nullptr;
	ID3D11ShaderResourceView *game_resource = nullptr;
	ID3D11UnorderedAccessView *game_output = nullptr;
	g_context->CSGetShader(&game_shader, game_classes, &game_class_count);
	g_context->CSGetConstantBuffers(0, 1, &game_constants);
	g_context->CSGetShaderResources(0, 1, &game_resource);
	g_context->CSGetUnorderedAccessViews(0, 1, &game_output);

	const UINT keep_count = (UINT)-1;
	g_context->CSSetShader(g_compute_shader, nullptr, 0);
	g_context->CSSetConstantBuffers(0, 1, &g_constants);
	g_context->CSSetShaderResources(0, 1, &g_copy_srv);
	g_context->CSSetUnorderedAccessViews(0, 1, &g_output_uav, &keep_count);
	g_context->Dispatch((output_width + 7) / 8, (output_height + 7) / 8, 1);

	g_context->CSSetUnorderedAccessViews(0, 1, &game_output, &keep_count);
	g_context->CSSetShaderResources(0, 1, &game_resource);
	g_context->CSSetConstantBuffers(0, 1, &game_constants);
	g_context->CSSetShader(game_shader, game_classes, game_class_count);
	if (game_output) game_output->Release();
	if (game_resource) game_resource->Release();
	if (game_constants) game_constants->Release();
	if (game_shader) game_shader->Release();
	for (UINT i = 0; i < game_class_count; ++i) {
		if (game_classes[i]) game_classes[i]->Release();
	}
	return true;
}

bool send_picture() {
	if (!convert_picture()) return false;
	if (!g_sender.ready() && !g_sender.open(g_device, g_context, g_sender_name)) {
		report_failure(xrcade::DepthStatus::Failed, "shared texture sender did not open");
		return false;
	}
	if (!g_sender.copy(g_output, g_output_width, g_output_height)) {
		report_failure(xrcade::DepthStatus::Failed, "depth picture could not be copied into a shared slot");
		return false;
	}
	if (g_block) {
		g_block->width = g_output_width;
		g_block->height = g_output_height;
		g_block->source_format = (uint32_t)g_copied_desc.Format;
		g_block->reversed = g_chosen_cleared && g_chosen_clear < 0.5f ? 1u : 0u;
		g_block->sent_kind = 0;
	}
	set_status(xrcade::DepthStatus::Sending);
	return true;
}

bool back_buffer_size(IDXGISwapChain *swap) {
	ID3D11Texture2D *buffer = nullptr;
	if (FAILED(swap->GetBuffer(0, __uuidof(ID3D11Texture2D), (void **)&buffer)) || !buffer) return false;
	D3D11_TEXTURE2D_DESC desc;
	buffer->GetDesc(&desc);
	buffer->Release();
	if (desc.Width != g_back_width || desc.Height != g_back_height) {
		g_back_width = desc.Width;
		g_back_height = desc.Height;
		return true; // caller resets when the size changed
	}
	return false;
}

// One device can present several windows. The first one counts until it stops presenting, otherwise
// two sizes in turn would start the capture again on every frame.
bool is_main_swap(IDXGISwapChain *swap) {
	constexpr uint64_t kSilentMs = 1000;
	static IDXGISwapChain *main_swap = nullptr; // compared only, never used
	static uint64_t last_present_ms = 0;
	uint64_t now = now_ms();
	if (swap != main_swap && main_swap && now - last_present_ms < kSilentMs) return false;
	main_swap = swap;
	last_present_ms = now;
	return true;
}

bool is_game_swap(IDXGISwapChain *swap) {
	ID3D11Device *device = nullptr;
	if (FAILED(swap->GetDevice(__uuidof(ID3D11Device), (void **)&device)) || !device) return false;
	if (!g_device) {
		g_device = device;
		device->GetImmediateContext(&g_context);
		snprintf(g_sender_name, sizeof(g_sender_name), "XrcadeDepth_%lu", GetCurrentProcessId());
		return g_context != nullptr;
	}
	bool same = device == g_device;
	device->Release();
	return same && is_main_swap(swap);
}

void note_clear(FrameDepth &entry, UINT flags, float depth) {
	if (!(flags & D3D11_CLEAR_DEPTH)) return;
	entry.cleared = true;
	entry.clear_depth = depth;
	DepthHistory *history = history_of(entry.desc);
	if (history) {
		history->cleared = true;
		history->clear_depth = depth;
	}
}

void finish_frame(IDXGISwapChain *swap) {
	if (!g_block) return;
	g_frame_failed = false;
	UINT width = g_back_width, height = g_back_height;
	if (back_buffer_size(swap) && (width != g_back_width || height != g_back_height)) {
		release_copy();
		g_history_count = 0;
		g_has_chosen = false;
		set_status(xrcade::DepthStatus::Looking);
	}
	update_history();
	choose_buffer();

	if (g_has_chosen) {
		g_first_draw_ms = 0;
	} else if (g_saw_draw && g_first_draw_ms == 0) {
		g_first_draw_ms = now_ms();
	}

	// At Present the chosen buffer is copied if a ClearDepthStencilView did not already do it.
	FrameDepth *chosen = chosen_in_frame();
	if (chosen && (!g_have_copy || chosen->draws > g_copied_draws)) copy_depth(*chosen);
	publish_candidates();

	if (DepthHistory *history = g_has_chosen ? find_history(g_chosen_desc) : nullptr) {
		g_chosen_cleared = history->cleared;
		g_chosen_clear = history->clear_depth;
	}

	if (g_have_copy) {
		send_picture();
	} else if (g_frame_failed) {
		// keep the status copy_depth or ensure_copy_texture reported
	} else if (g_has_chosen) {
		// A chosen buffer with no draws in this frame is not a picture; wait for the next one.
		set_status(xrcade::DepthStatus::Looking);
	} else if (g_first_draw_ms != 0 && now_ms() - g_first_draw_ms > 2000) {
		set_status(xrcade::DepthStatus::NotFound);
	} else {
		set_status(xrcade::DepthStatus::Looking);
	}
	release_copy();
	release_frame();
}

void note_cost(int64_t ticks) {
	static LARGE_INTEGER frequency = {};
	if (!frequency.QuadPart) QueryPerformanceFrequency(&frequency);
	uint32_t ns = (uint32_t)(ticks * 1000000000 / frequency.QuadPart);
	uint32_t average = g_block->cost_ns;
	g_block->cost_ns = average ? (uint32_t)(((uint64_t)average * 63 + ns) / 64) : ns;
}

void release_if_asleep() {
	if (awake()) return;
	if (g_active) {
		release_gpu_objects();
		layer_capture_release();
		g_layer_on = false;
		g_layer_two = false;
		reset_statistics();
		g_active = false;
	}
	set_status(xrcade::DepthStatus::Sleeping);
}

HRESULT STDMETHODCALLTYPE hook_present(IDXGISwapChain *swap, UINT sync, UINT flags) {
	if (t_inside) return g_present(swap, sync, flags);
	Inside inside;
	if (!is_game_swap(swap)) return g_present(swap, sync, flags);
	if (!awake()) {
		release_if_asleep();
		return g_present(swap, sync, flags);
	}
	if (!g_active) {
		g_active = true;
		reset_statistics();
		set_status(xrcade::DepthStatus::Looking);
	}
	if (flags & DXGI_PRESENT_TEST) return g_present(swap, sync, flags);
	uint32_t request = g_block->request;
	bool want_layers = request == (uint32_t)xrcade::DepthRequest::Layers
			|| request == (uint32_t)xrcade::DepthRequest::LayersTwoHalves;
	bool want_two = request == (uint32_t)xrcade::DepthRequest::LayersTwoHalves;
	if (want_layers != g_layer_on || (g_layer_on && want_two != g_layer_two) || request != g_request) {
		if (want_layers) {
			if (!g_layer_on || want_two != g_layer_two) {
				release_copy();
				release_output();
				reset_statistics();
				layer_capture_release();
				layer_capture_set_two_halves(want_two);
				g_layer_on = true;
				g_layer_two = want_two;
				set_status(xrcade::DepthStatus::Looking);
			}
		} else if (g_layer_on) {
			layer_capture_release();
			layer_capture_set_two_halves(false);
			g_layer_on = false;
			g_layer_two = false;
			reset_statistics();
			set_status(xrcade::DepthStatus::Looking);
		}
		g_request = request;
	}
	LARGE_INTEGER t0, t1, t2, t3;
	QueryPerformanceCounter(&t0);
	if (g_layer_on) {
		UINT width = g_back_width, height = g_back_height;
		if (back_buffer_size(swap) && (width != g_back_width || height != g_back_height))
			layer_capture_release();
		LayerFrame frame;
		layer_capture_frame(g_context, g_back_width, g_back_height, &frame);
		if (frame.valid) {
			if (!g_sender.ready() && !g_sender.open(g_device, g_context, g_sender_name)) {
				report_failure(xrcade::DepthStatus::Failed, "shared texture sender did not open");
			} else if (!g_sender.copy(frame.texture, frame.width, frame.height)) {
				report_failure(xrcade::DepthStatus::Failed, "layer atlas could not be copied into a shared slot");
			} else {
				g_block->width = frame.width;
				g_block->height = frame.height;
				g_block->layer_count = frame.layers;
				g_block->layer_columns = frame.columns;
				g_block->tile_width = frame.tile_width;
				g_block->tile_height = frame.tile_height;
				for (uint32_t k = 0; k < xrcade::kDepthLayers; ++k)
					g_block->layer_depth[k] = k < frame.layers ? frame.depth[k] : 0.0f;
				set_status(xrcade::DepthStatus::Sending);
			}
		} else {
			set_status(xrcade::DepthStatus::Looking);
		}
	} else {
		finish_frame(swap);
	}
	QueryPerformanceCounter(&t1);
	HRESULT result = g_present(swap, sync, flags);
	QueryPerformanceCounter(&t2);
	if (g_sender.ready()) g_sender.publish();
	QueryPerformanceCounter(&t3);
	int64_t draw_ticks = g_layer_draw_ticks;
	g_layer_draw_ticks = 0;
	note_cost(t1.QuadPart - t0.QuadPart + t3.QuadPart - t2.QuadPart + draw_ticks);
	return result;
}

// Runs a thousand times a frame: only what counting needs. g_active follows XRCade's heartbeat once a frame.
inline void count_draw(ID3D11DeviceContext *context) {
	if (!g_active || context != g_context || t_inside) return;
	g_saw_draw = true;
	if (g_current) ++g_current->draws;
}

inline void layer_draw(ID3D11DeviceContext *context, UINT count) {
	if (!g_layer_on || context != g_context || t_inside) return;
	LARGE_INTEGER start, end;
	QueryPerformanceCounter(&start);
	layer_capture_before_draw(context, count);
	QueryPerformanceCounter(&end);
	g_layer_draw_ticks += end.QuadPart - start.QuadPart;
}

void STDMETHODCALLTYPE hook_draw_indexed(ID3D11DeviceContext *context, UINT count, UINT start, INT base) {
	layer_draw(context, count);
	count_draw(context);
	g_draw_indexed(context, count, start, base);
}

void STDMETHODCALLTYPE hook_draw(ID3D11DeviceContext *context, UINT count, UINT start) {
	layer_draw(context, count);
	count_draw(context);
	g_draw(context, count, start);
}

void STDMETHODCALLTYPE hook_draw_indexed_instanced(ID3D11DeviceContext *context, UINT index_count,
		UINT instance_count, UINT start_index, INT base_vertex, UINT start_instance) {
	layer_draw(context, index_count);
	count_draw(context);
	g_draw_indexed_instanced(context, index_count, instance_count, start_index, base_vertex, start_instance);
}

void STDMETHODCALLTYPE hook_draw_instanced(ID3D11DeviceContext *context, UINT vertex_count, UINT instance_count,
		UINT start_vertex, UINT start_instance) {
	layer_draw(context, vertex_count);
	count_draw(context);
	g_draw_instanced(context, vertex_count, instance_count, start_vertex, start_instance);
}

void set_depth_view(ID3D11DepthStencilView *view) {
	if (!view) {
		g_current = nullptr;
		return;
	}
	ID3D11Resource *resource = nullptr;
	view->GetResource(&resource);
	ID3D11Texture2D *texture = nullptr;
	if (resource) {
		resource->QueryInterface(__uuidof(ID3D11Texture2D), (void **)&texture);
		resource->Release();
	}
	if (!texture) {
		g_current = nullptr;
		return;
	}
	D3D11_TEXTURE2D_DESC desc;
	texture->GetDesc(&desc);
	g_current = find_frame(texture);
	if (!g_current) g_current = add_frame(texture, desc);
	texture->Release();
}

void STDMETHODCALLTYPE hook_om_set(ID3D11DeviceContext *context, UINT count,
		ID3D11RenderTargetView *const *views, ID3D11DepthStencilView *depth) {
	g_om_set(context, count, views, depth);
	if (!g_active || context != g_context || t_inside) return;
	Inside inside;
	if (g_layer_on) layer_capture_note_targets(count, views);
	set_depth_view(depth);
}

void STDMETHODCALLTYPE hook_om_set_uav(ID3D11DeviceContext *context, UINT count,
		ID3D11RenderTargetView *const *views, ID3D11DepthStencilView *depth, UINT uav_start, UINT uav_count,
		ID3D11UnorderedAccessView *const *uavs, const UINT *initial) {
	g_om_set_uav(context, count, views, depth, uav_start, uav_count, uavs, initial);
	if (!g_active || context != g_context || t_inside) return;
	Inside inside;
	if (g_layer_on) layer_capture_note_targets(count, views);
	set_depth_view(depth);
}

void STDMETHODCALLTYPE hook_clear_depth(ID3D11DeviceContext *context, ID3D11DepthStencilView *view, UINT flags,
		FLOAT depth, UINT8 stencil) {
	if (g_active && context == g_context && !t_inside && view) {
		Inside inside;
		ID3D11Resource *resource = nullptr;
		view->GetResource(&resource);
		ID3D11Texture2D *texture = nullptr;
		if (resource) {
			resource->QueryInterface(__uuidof(ID3D11Texture2D), (void **)&texture);
			resource->Release();
		}
		FrameDepth *entry = texture ? find_frame(texture) : nullptr;
		if (entry) {
			// The game is about to erase what was drawn, so take the picture now.
			if (is_chosen(entry->desc) && entry->draws > 0
					&& (!g_have_copy || entry->draws > g_copied_draws)) {
				copy_depth(*entry);
			}
			note_clear(*entry, flags, depth);
		} else if (texture) {
			D3D11_TEXTURE2D_DESC desc;
			texture->GetDesc(&desc);
			DepthHistory *history = history_of(desc);
			if (history && (flags & D3D11_CLEAR_DEPTH)) {
				history->cleared = true;
				history->clear_depth = depth;
			}
		}
		if (texture) texture->Release();
	}
	g_clear_depth(context, view, flags, depth, stencil);
}

bool install_one(void *target, void *detour, void **original) {
	if (!target) return false;
	if (MH_CreateHook(target, detour, original) != MH_OK) return false;
	return MH_EnableHook(target) == MH_OK;
}

bool install_hooks() {
	MH_STATUS status = MH_Initialize();
	if (status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED) {
		log_line("MinHook initialize failed");
		return false;
	}
	WNDCLASSEXW window_class = { sizeof(window_class) };
	window_class.lpfnWndProc = DefWindowProcW;
	window_class.hInstance = g_module;
	window_class.lpszClassName = L"xrcade_depth_dummy";
	RegisterClassExW(&window_class);
	HWND window = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, window_class.lpszClassName, L"",
			WS_POPUP, 0, 0, 32, 32, nullptr, nullptr, g_module, nullptr);
	if (!window) {
		log_line("dummy window create failed");
		return false;
	}
	DXGI_SWAP_CHAIN_DESC swap_desc = {};
	swap_desc.BufferCount = 1;
	swap_desc.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
	swap_desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
	swap_desc.OutputWindow = window;
	swap_desc.SampleDesc.Count = 1;
	swap_desc.Windowed = TRUE;
	swap_desc.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
	D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0 };
	IDXGISwapChain *swap = nullptr;
	ID3D11Device *device = nullptr;
	ID3D11DeviceContext *context = nullptr;
	HRESULT hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, levels,
			sizeof(levels) / sizeof(levels[0]), D3D11_SDK_VERSION, &swap_desc, &swap, &device, nullptr, &context);
	if (FAILED(hr) || !swap || !context) {
		log_line("dummy Direct3D 11 device failed hr=0x%08lx", (unsigned long)hr);
		DestroyWindow(window);
		return false;
	}
	void **swap_table = *reinterpret_cast<void ***>(swap);
	void **context_table = *reinterpret_cast<void ***>(context);
	bool present = install_one(swap_table[8], (void *)&hook_present, (void **)&g_present);
	bool draw_indexed = install_one(context_table[12], (void *)&hook_draw_indexed, (void **)&g_draw_indexed);
	bool draw = install_one(context_table[13], (void *)&hook_draw, (void **)&g_draw);
	bool draw_indexed_instanced = install_one(context_table[20], (void *)&hook_draw_indexed_instanced,
			(void **)&g_draw_indexed_instanced);
	bool draw_instanced = install_one(context_table[21], (void *)&hook_draw_instanced,
			(void **)&g_draw_instanced);
	bool om_set = install_one(context_table[33], (void *)&hook_om_set, (void **)&g_om_set);
	bool om_set_uav = install_one(context_table[34], (void *)&hook_om_set_uav, (void **)&g_om_set_uav);
	bool clear_depth = install_one(context_table[53], (void *)&hook_clear_depth, (void **)&g_clear_depth);
	context->Release();
	device->Release();
	swap->Release();
	DestroyWindow(window);
	return present && draw_indexed && draw && draw_indexed_instanced && draw_instanced && om_set
			&& om_set_uav && clear_depth;
}

} // namespace

bool xdh::start_depth_capture() {
	return install_hooks();
}
