#include "layer_capture.h"

#include "layer_plan.h"
#include "layers_composite_cs.h"
#include "layers_count_cs.h"
#include "layers_fill_cs.h"

#include <algorithm>
#include <cmath>
#include <cstring>
#include <utility>

namespace {

using namespace xdh;

// LayerPlan decides the signature type; 0 means "no probe".
using Signature = decltype(std::declval<xdh::LayerPlan &>().next_probe());

constexpr int kMaxFrameTargets = 16;
constexpr int kMaxRuns = 24;
constexpr int kMaxProbes = 2;
constexpr int kMaxProbeResults = 8;
constexpr int kProbeReadbackFrames = 2;
constexpr int kMaxOccurrences = xdh::LayerPlan::kMaxOccurrences;
constexpr UINT kAtlasMaxSide = 8192;

enum AreaSlot {
	kAreaBefore = 0, // the run's picture before its draws
	kAreaAfter = 1,  // the run's picture after its draws
	kProbeBefore = 2,
	kProbeAfter = 3,
	kAreaSlots = 4,
};

struct FrameTarget {
	bool used = false;
	ID3D11Texture2D *texture = nullptr;
	D3D11_TEXTURE2D_DESC desc = {};
	uint32_t draws = 0;
};

struct ProbeResult {
	bool used = false;
	Signature signature = 0;
	int age = 0;
	int occurrence_count = 0;
	ID3D11Texture2D *gpu = nullptr;
	ID3D11UnorderedAccessView *uav = nullptr;
	ID3D11Texture2D *staging = nullptr;
};

FrameTarget g_targets[kMaxFrameTargets];
ID3D11Texture2D *g_current_target = nullptr;
ID3D11Texture2D *g_chosen_target = nullptr;
D3D11_TEXTURE2D_DESC g_chosen_desc = {};

xdh::LayerPlan g_plan;

bool g_frame_open = false;
bool g_plan_open = false;
bool g_run_open = false;
int g_run_layer = -1;
Signature g_run_first = 0;
uint32_t g_runs = 0;

Signature g_probes[kMaxProbes] = {};
int g_probe_count = 0;
int g_probe_state[kMaxProbes] = {}; // 0 new, 1 running, 2 done this frame
int g_probe_result[kMaxProbes] = { -1, -1 };
int g_probe_occ[kMaxProbes] = {};

ProbeResult g_results[kMaxProbeResults];

ID3D11Texture2D *g_area[kAreaSlots] = {};
ID3D11ShaderResourceView *g_area_srv[kAreaSlots] = {};
UINT g_area_left = 0;
UINT g_area_top = 0;
UINT g_area_width = 0;
UINT g_area_height = 0;
DXGI_FORMAT g_area_texture_format = DXGI_FORMAT_UNKNOWN;
DXGI_FORMAT g_area_view_format = DXGI_FORMAT_UNKNOWN;

bool g_two_halves = false;
bool g_two_active = false;
UINT g_half_x[2] = {};
UINT g_half_width[2] = {};
ID3D11Texture2D *g_half_area[2][2] = {};
ID3D11ShaderResourceView *g_half_srv[2][2] = {};

struct HalfRun {
	bool open = false;
	int layer = -1;
	Signature first = 0;
	uint32_t runs = 0;
};
HalfRun g_half_runs[2];

ID3D11Texture2D *g_atlas = nullptr;
ID3D11UnorderedAccessView *g_atlas_uav = nullptr;
UINT g_atlas_width = 0;
UINT g_atlas_height = 0;
UINT g_tile_width = 0;
UINT g_tile_height = 0;
uint32_t g_layer_count = 0;
uint32_t g_layer_columns = 0;

ID3D11ComputeShader *g_composite_cs = nullptr;
ID3D11ComputeShader *g_count_cs = nullptr;
ID3D11ComputeShader *g_fill_cs = nullptr;
ID3D11Buffer *g_params = nullptr;

UINT g_back_width = 0;
UINT g_back_height = 0;

void apply_rules() {
	LayerRule rules[xrcade::kDepthRules];
	int count = g_block ? (int)g_block->rule_count : 0;
	if (count < 0) count = 0;
	if (count > xrcade::kDepthRules) count = xrcade::kDepthRules;
	for (int i = 0; i < count; ++i) {
		const xrcade::DepthRule &source = g_block->rules[i];
		rules[i].blend = source.blend;
		rules[i].min_width = source.min_width;
		rules[i].max_width = source.max_width;
		rules[i].min_height = source.min_height;
		rules[i].max_height = source.max_height;
		rules[i].min_count = source.min_count;
		rules[i].max_count = source.max_count;
		rules[i].min_ratio = source.min_ratio;
		rules[i].when = source.when;
		rules[i].layer = source.layer;
		rules[i].starts = source.starts;
	}
	g_plan.set_rules(rules, count);
}

bool layer_format(DXGI_FORMAT format) {
	switch (format) {
	case DXGI_FORMAT_R8G8B8A8_TYPELESS:
	case DXGI_FORMAT_R8G8B8A8_UNORM:
	case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
	case DXGI_FORMAT_B8G8R8A8_TYPELESS:
	case DXGI_FORMAT_B8G8R8A8_UNORM:
	case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
		return true;
	default:
		return false;
	}
}

bool eligible(const D3D11_TEXTURE2D_DESC &desc, UINT back_width, UINT back_height) {
	if (back_width == 0 || back_height == 0) return false;
	if (desc.Width != back_width || desc.Height != back_height) return false;
	if (desc.SampleDesc.Count != 1) return false;
	return layer_format(desc.Format);
}

bool copy_format(DXGI_FORMAT format, DXGI_FORMAT *texture_format, DXGI_FORMAT *view_format) {
	switch (format) {
	case DXGI_FORMAT_R8G8B8A8_TYPELESS:
	case DXGI_FORMAT_R8G8B8A8_UNORM:
	case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
		*texture_format = DXGI_FORMAT_R8G8B8A8_TYPELESS;
		*view_format = DXGI_FORMAT_R8G8B8A8_UNORM;
		return true;
	case DXGI_FORMAT_B8G8R8A8_TYPELESS:
	case DXGI_FORMAT_B8G8R8A8_UNORM:
	case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
		*texture_format = DXGI_FORMAT_B8G8R8A8_TYPELESS;
		*view_format = DXGI_FORMAT_B8G8R8A8_UNORM;
		return true;
	default:
		return false;
	}
}

FrameTarget *find_target(ID3D11Texture2D *texture) {
	for (int i = 0; i < kMaxFrameTargets; ++i)
		if (g_targets[i].used && g_targets[i].texture == texture) return &g_targets[i];
	return nullptr;
}

void forget_targets() {
	for (int i = 0; i < kMaxFrameTargets; ++i) {
		if (g_targets[i].texture) g_targets[i].texture->Release();
		g_targets[i] = {};
	}
}

void add_target(ID3D11Texture2D *texture) {
	if (find_target(texture)) return;
	for (FrameTarget &entry : g_targets) {
		if (entry.used) continue;
		entry.used = true;
		entry.texture = texture;
		texture->AddRef();
		texture->GetDesc(&entry.desc);
		entry.draws = 0;
		return;
	}
}

void release_current_target() {
	if (!g_current_target) return;
	g_current_target->Release();
	g_current_target = nullptr;
}

uint64_t mix(uint64_t hash, uint64_t value) {
	hash ^= value + 0x9e3779b97f4a7c15ull + (hash << 6) + (hash >> 2);
	return hash;
}

Signature signature_of(ID3D11DeviceContext *context, UINT count, DrawFacts *facts) {
	uint64_t hash = 0xcbf29ce484222325ull;
	ID3D11PixelShader *shader = nullptr;
	context->PSGetShader(&shader, nullptr, nullptr);
	hash = mix(hash, (uint64_t)(uintptr_t)shader);
	if (shader) shader->Release();

	ID3D11BlendState *blend = nullptr;
	context->OMGetBlendState(&blend, nullptr, nullptr);
	uint32_t enabled = 0;
	uint32_t source = (uint32_t)D3D11_BLEND_ONE;
	uint32_t destination = (uint32_t)D3D11_BLEND_ZERO;
	if (blend) {
		D3D11_BLEND_DESC desc = {};
		blend->GetDesc(&desc);
		enabled = desc.RenderTarget[0].BlendEnable ? 1u : 0u;
		source = (uint32_t)desc.RenderTarget[0].SrcBlend;
		destination = (uint32_t)desc.RenderTarget[0].DestBlend;
		blend->Release();
	}
	hash = mix(hash, ((uint64_t)destination << 16) | ((uint64_t)source << 8) | enabled);
	uint32_t blend_class = 1; // no blend state and a disabled blend are opaque
	if (enabled) {
		if (source == (uint32_t)D3D11_BLEND_SRC_ALPHA && destination == (uint32_t)D3D11_BLEND_INV_SRC_ALPHA)
			blend_class = 2;
		else if (source == (uint32_t)D3D11_BLEND_ONE && destination == (uint32_t)D3D11_BLEND_INV_SRC_ALPHA)
			blend_class = 3;
		else
			blend_class = 0; // a blend the rules do not know
	}

	ID3D11ShaderResourceView *view = nullptr;
	context->PSGetShaderResources(0, 1, &view);
	uint32_t width = 0, height = 0, format = 0;
	if (view) {
		ID3D11Resource *resource = nullptr;
		view->GetResource(&resource);
		ID3D11Texture2D *texture = nullptr;
		if (resource) {
			resource->QueryInterface(__uuidof(ID3D11Texture2D), (void **)&texture);
			resource->Release();
		}
		if (texture) {
			D3D11_TEXTURE2D_DESC desc = {};
			texture->GetDesc(&desc);
			width = desc.Width;
			height = desc.Height;
			format = (uint32_t)desc.Format;
			texture->Release();
		}
		view->Release();
	}
	hash = mix(hash, ((uint64_t)format << 32) | ((uint64_t)height << 16) | width);
	if (facts) {
		facts->blend = blend_class;
		facts->width = width;
		facts->height = height;
		facts->count = count;
	}
	return (Signature)hash;
}

// A draw whose viewport or enabled scissor does not meet the area cannot change it.
bool draw_in_area(ID3D11DeviceContext *context) {
	if (g_area_width == 0 || g_area_height == 0) return true;
	D3D11_VIEWPORT viewport = {};
	UINT count = 1;
	context->RSGetViewports(&count, &viewport);
	if (count == 0) return false;
	float left = (float)g_area_left;
	float top = (float)g_area_top;
	float right = left + (float)g_area_width;
	float bottom = top + (float)g_area_height;
	float view_right = viewport.TopLeftX + viewport.Width;
	float view_bottom = viewport.TopLeftY + viewport.Height;
	if (view_right <= left || viewport.TopLeftX >= right || view_bottom <= top
			|| viewport.TopLeftY >= bottom)
		return false;
	ID3D11RasterizerState *state = nullptr;
	context->RSGetState(&state);
	bool scissor = false;
	if (state) {
		D3D11_RASTERIZER_DESC desc = {};
		state->GetDesc(&desc);
		scissor = desc.ScissorEnable != 0;
		state->Release();
	}
	if (scissor) {
		RECT rect = {};
		UINT rects = 1;
		context->RSGetScissorRects(&rects, &rect);
		if (rects == 0) return false;
		if (rect.right <= (LONG)g_area_left || rect.left >= (LONG)(g_area_left + g_area_width)
				|| rect.bottom <= (LONG)g_area_top || rect.top >= (LONG)(g_area_top + g_area_height))
			return false;
	}
	return true;
}

void update_params(ID3D11DeviceContext *context, UINT tile_x, UINT tile_y, uint32_t layer, uint32_t veil) {
	uint32_t values[8] = { g_area_width, g_area_height, tile_x, tile_y, layer, veil, 0, 0 };
	context->UpdateSubresource(g_params, 0, nullptr, values, 0, 0);
}

// Saves the compute slots the passes touch, and puts them back afterwards.
class ComputeState {
public:
	explicit ComputeState(ID3D11DeviceContext *context) : context_(context) {
		context_->CSGetShader(&shader_, classes_, &class_count_);
		context_->CSGetConstantBuffers(0, 1, &constants_);
		context_->CSGetShaderResources(0, 2, resources_);
		context_->CSGetUnorderedAccessViews(0, 1, &output_);
	}
	~ComputeState() {
		const UINT keep = (UINT)-1;
		context_->CSSetUnorderedAccessViews(0, 1, &output_, &keep);
		context_->CSSetShaderResources(0, 2, resources_);
		context_->CSSetConstantBuffers(0, 1, &constants_);
		if (shader_)
			context_->CSSetShader(shader_, classes_, class_count_);
		else
			context_->CSSetShader(nullptr, nullptr, 0);
		if (output_) output_->Release();
		for (int i = 0; i < 2; ++i)
			if (resources_[i]) resources_[i]->Release();
		if (constants_) constants_->Release();
		if (shader_) shader_->Release();
		for (UINT i = 0; i < class_count_; ++i)
			if (classes_[i]) classes_[i]->Release();
	}

	ComputeState(const ComputeState &) = delete;
	ComputeState &operator=(const ComputeState &) = delete;

private:
	ID3D11DeviceContext *context_ = nullptr;
	ID3D11ComputeShader *shader_ = nullptr;
	ID3D11ClassInstance *classes_[256] = {};
	UINT class_count_ = 256;
	ID3D11Buffer *constants_ = nullptr;
	ID3D11ShaderResourceView *resources_[2] = {};
	ID3D11UnorderedAccessView *output_ = nullptr;
};

bool ensure_compute(ID3D11Device *device) {
	if (g_composite_cs && g_count_cs && g_fill_cs && g_params) return true;
	HRESULT hr = g_composite_cs ? S_OK
			: device->CreateComputeShader(g_layers_composite_cs, sizeof(g_layers_composite_cs), nullptr,
					&g_composite_cs);
	if (SUCCEEDED(hr))
		hr = g_count_cs ? S_OK
				: device->CreateComputeShader(g_layers_count_cs, sizeof(g_layers_count_cs), nullptr, &g_count_cs);
	if (SUCCEEDED(hr))
		hr = g_fill_cs ? S_OK
				: device->CreateComputeShader(g_layers_fill_cs, sizeof(g_layers_fill_cs), nullptr, &g_fill_cs);
	if (SUCCEEDED(hr) && !g_params) {
		D3D11_BUFFER_DESC buffer = {};
		buffer.ByteWidth = 32;
		buffer.Usage = D3D11_USAGE_DEFAULT;
		buffer.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
		hr = device->CreateBuffer(&buffer, nullptr, &g_params);
	}
	if (FAILED(hr)) {
		report_failure(xrcade::DepthStatus::Failed, "layer shaders could not be created hr=0x%08lx",
				(unsigned long)hr);
		return false;
	}
	return true;
}

void release_area() {
	for (int i = 0; i < kAreaSlots; ++i) {
		if (g_area_srv[i]) {
			g_area_srv[i]->Release();
			g_area_srv[i] = nullptr;
		}
		if (g_area[i]) {
			g_area[i]->Release();
			g_area[i] = nullptr;
		}
	}
	for (int h = 0; h < 2; ++h) {
		for (int i = 0; i < 2; ++i) {
			if (g_half_srv[h][i]) {
				g_half_srv[h][i]->Release();
				g_half_srv[h][i] = nullptr;
			}
			if (g_half_area[h][i]) {
				g_half_area[h][i]->Release();
				g_half_area[h][i] = nullptr;
			}
		}
		g_half_x[h] = 0;
		g_half_width[h] = 0;
	}
	g_area_left = g_area_top = g_area_width = g_area_height = 0;
	g_area_texture_format = DXGI_FORMAT_UNKNOWN;
	g_area_view_format = DXGI_FORMAT_UNKNOWN;
}

void release_atlas() {
	if (g_atlas_uav) {
		g_atlas_uav->Release();
		g_atlas_uav = nullptr;
	}
	if (g_atlas) {
		g_atlas->Release();
		g_atlas = nullptr;
	}
	g_atlas_width = g_atlas_height = 0;
	g_tile_width = g_tile_height = 0;
	g_layer_count = 0;
	g_layer_columns = 0;
}

void release_result(ProbeResult &result) {
	if (result.uav) result.uav->Release();
	if (result.gpu) result.gpu->Release();
	if (result.staging) result.staging->Release();
	result = {};
}

void release_result_at(int index) {
	release_result(g_results[index]);
	for (int i = 0; i < kMaxProbes; ++i)
		if (g_probe_result[i] == index) g_probe_result[i] = -1;
}

void release_results() {
	for (int i = 0; i < kMaxProbeResults; ++i) release_result_at(i);
}

bool create_result_textures(ID3D11Device *device, ProbeResult &result) {
	if (result.gpu) return true;
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = 2;
	desc.Height = kMaxOccurrences;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	desc.Format = DXGI_FORMAT_R32_UINT;
	desc.SampleDesc.Count = 1;
	desc.Usage = D3D11_USAGE_DEFAULT;
	desc.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
	HRESULT hr = device->CreateTexture2D(&desc, nullptr, &result.gpu);
	if (FAILED(hr)) return false;
	hr = device->CreateUnorderedAccessView(result.gpu, nullptr, &result.uav);
	if (FAILED(hr)) {
		release_result(result);
		return false;
	}
	desc.BindFlags = 0;
	desc.Usage = D3D11_USAGE_STAGING;
	desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
	hr = device->CreateTexture2D(&desc, nullptr, &result.staging);
	if (FAILED(hr)) {
		release_result(result);
		return false;
	}
	return true;
}

bool ensure_area(ID3D11Device *device, const D3D11_TEXTURE2D_DESC &source, UINT left, UINT top, UINT width,
		UINT height) {
	DXGI_FORMAT texture_format = DXGI_FORMAT_UNKNOWN;
	DXGI_FORMAT view_format = DXGI_FORMAT_UNKNOWN;
	if (!copy_format(source.Format, &texture_format, &view_format)) {
		report_failure(xrcade::DepthStatus::Unsupported, "main target format %u is not supported",
				(unsigned)source.Format);
		return false;
	}
	bool halves_ready = !g_two_halves || g_half_area[0][0] != nullptr;
	if (g_area[kAreaBefore] && g_area_width == width && g_area_height == height
			&& g_area_texture_format == texture_format && g_area_left == left && g_area_top == top
			&& halves_ready)
		return true;
	release_area();
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = width;
	desc.Height = height;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	desc.Format = texture_format;
	desc.SampleDesc.Count = 1;
	desc.Usage = D3D11_USAGE_DEFAULT;
	desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
	for (int i = 0; i < kAreaSlots; ++i) {
		HRESULT hr = device->CreateTexture2D(&desc, nullptr, &g_area[i]);
		if (FAILED(hr)) {
			report_failure(xrcade::DepthStatus::Failed, "layer area texture create failed hr=0x%08lx",
					(unsigned long)hr);
			release_area();
			return false;
		}
		D3D11_SHADER_RESOURCE_VIEW_DESC view = {};
		view.Format = view_format;
		view.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
		view.Texture2D.MipLevels = 1;
		hr = device->CreateShaderResourceView(g_area[i], &view, &g_area_srv[i]);
		if (FAILED(hr)) {
			report_failure(xrcade::DepthStatus::Failed, "layer area view create failed hr=0x%08lx",
					(unsigned long)hr);
			release_area();
			return false;
		}
	}
	g_area_left = left;
	g_area_top = top;
	g_area_width = width;
	g_area_height = height;
	g_area_texture_format = texture_format;
	g_area_view_format = view_format;
	if (g_two_halves && width >= 2) {
		g_half_x[0] = 0;
		g_half_width[0] = width / 2;
		g_half_x[1] = width / 2;
		g_half_width[1] = width - width / 2;
		D3D11_TEXTURE2D_DESC half_desc = desc;
		for (int h = 0; h < 2; ++h) {
			half_desc.Width = g_half_width[h];
			for (int i = 0; i < 2; ++i) {
				HRESULT hr = device->CreateTexture2D(&half_desc, nullptr, &g_half_area[h][i]);
				if (FAILED(hr)) {
					report_failure(xrcade::DepthStatus::Failed,
							"layer half texture create failed hr=0x%08lx", (unsigned long)hr);
					release_area();
					return false;
				}
				D3D11_SHADER_RESOURCE_VIEW_DESC half_view = {};
				half_view.Format = view_format;
				half_view.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
				half_view.Texture2D.MipLevels = 1;
				hr = device->CreateShaderResourceView(g_half_area[h][i], &half_view, &g_half_srv[h][i]);
				if (FAILED(hr)) {
					report_failure(xrcade::DepthStatus::Failed,
							"layer half view create failed hr=0x%08lx", (unsigned long)hr);
					release_area();
					return false;
				}
			}
		}
	}
	return true;
}

UINT columns_for(uint32_t layers, UINT tile_width, UINT tile_height) {
	double value = std::sqrt((double)layers * (double)tile_height / (double)tile_width);
	UINT columns = (UINT)std::ceil(value);
	return std::max(1u, columns);
}

bool ensure_atlas(ID3D11Device *device, uint32_t layers) {
	UINT tile_width = g_area_width;
	UINT tile_height = g_area_height;
	UINT columns = 1;
	UINT width = 0, height = 0;
	for (;;) {
		columns = columns_for(layers, tile_width, tile_height);
		UINT rows = (layers + columns - 1) / columns;
		width = columns * tile_width;
		height = rows * tile_height;
		if (width <= kAtlasMaxSide && height <= kAtlasMaxSide) break;
		if (tile_width == 1 && tile_height == 1) {
			report_failure(xrcade::DepthStatus::Failed, "layer atlas does not fit");
			return false;
		}
		tile_width = std::max(1u, tile_width / 2);
		tile_height = std::max(1u, tile_height / 2);
	}
	if (g_atlas && g_atlas_width == width && g_atlas_height == height) {
		g_tile_width = tile_width;
		g_tile_height = tile_height;
		g_layer_count = layers;
		g_layer_columns = columns;
		return true;
	}
	release_atlas();
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = width;
	desc.Height = height;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
	desc.SampleDesc.Count = 1;
	desc.Usage = D3D11_USAGE_DEFAULT;
	desc.BindFlags = D3D11_BIND_UNORDERED_ACCESS;
	HRESULT hr = device->CreateTexture2D(&desc, nullptr, &g_atlas);
	if (FAILED(hr)) {
		report_failure(xrcade::DepthStatus::Failed, "layer atlas create failed hr=0x%08lx", (unsigned long)hr);
		release_atlas();
		return false;
	}
	hr = device->CreateUnorderedAccessView(g_atlas, nullptr, &g_atlas_uav);
	if (FAILED(hr)) {
		report_failure(xrcade::DepthStatus::Failed, "layer atlas view create failed hr=0x%08lx",
				(unsigned long)hr);
		release_atlas();
		return false;
	}
	g_atlas_width = width;
	g_atlas_height = height;
	g_tile_width = tile_width;
	g_tile_height = tile_height;
	g_layer_count = layers;
	g_layer_columns = columns;
	return true;
}

void copy_area(ID3D11DeviceContext *context, int slot) {
	if (!g_chosen_target || !g_area[slot]) return;
	D3D11_BOX box = { g_area_left, g_area_top, 0, g_area_left + g_area_width, g_area_top + g_area_height, 1 };
	context->CopySubresourceRegion(g_area[slot], 0, 0, 0, 0, g_chosen_target, 0, &box);
}

void copy_half_area(ID3D11DeviceContext *context, int half, int slot) {
	if (!g_chosen_target || !g_half_area[half][slot]) return;
	UINT left = g_area_left + g_half_x[half];
	UINT width = g_half_width[half];
	D3D11_BOX box = { left, g_area_top, 0, left + width, g_area_top + g_area_height, 1 };
	context->CopySubresourceRegion(g_half_area[half][slot], 0, 0, 0, 0, g_chosen_target, 0, &box);
}

void dispatch_composite_rect(ID3D11DeviceContext *context, ID3D11ShaderResourceView *before,
		ID3D11ShaderResourceView *after, UINT width, UINT height, UINT tile_x, UINT tile_y, uint32_t layer,
		uint32_t veil) {
	if (!g_atlas_uav) return;
	ComputeState state(context);
	uint32_t values[8] = { width, height, tile_x, tile_y, layer, veil, 0, 0 };
	context->UpdateSubresource(g_params, 0, nullptr, values, 0, 0);
	const UINT keep = (UINT)-1;
	ID3D11UnorderedAccessView *output = g_atlas_uav;
	ID3D11ShaderResourceView *views[2] = { before, after };
	context->CSSetShader(g_composite_cs, nullptr, 0);
	context->CSSetConstantBuffers(0, 1, &g_params);
	context->CSSetShaderResources(0, 2, views);
	context->CSSetUnorderedAccessViews(0, 1, &output, &keep);
	context->Dispatch((width + 7) / 8, (height + 7) / 8, 1);
}

void dispatch_fill_rect(ID3D11DeviceContext *context, ID3D11ShaderResourceView *before, UINT width, UINT height,
		UINT tile_x, UINT tile_y) {
	if (!g_atlas_uav) return;
	ComputeState state(context);
	uint32_t values[8] = { width, height, tile_x, tile_y, 0, 0, 0, 0 };
	context->UpdateSubresource(g_params, 0, nullptr, values, 0, 0);
	const UINT keep = (UINT)-1;
	ID3D11UnorderedAccessView *output = g_atlas_uav;
	ID3D11ShaderResourceView *views[2] = { before, nullptr };
	context->CSSetShader(g_fill_cs, nullptr, 0);
	context->CSSetConstantBuffers(0, 1, &g_params);
	context->CSSetShaderResources(0, 2, views);
	context->CSSetUnorderedAccessViews(0, 1, &output, &keep);
	context->Dispatch((width + 7) / 8, (height + 7) / 8, 1);
}

void dispatch_composite(ID3D11DeviceContext *context, int before_slot, int after_slot, UINT tile_x, UINT tile_y,
		uint32_t layer, uint32_t veil) {
	if (!g_atlas_uav) return;
	ComputeState state(context);
	update_params(context, tile_x, tile_y, layer, veil);
	const UINT keep = (UINT)-1;
	ID3D11UnorderedAccessView *output = g_atlas_uav;
	ID3D11ShaderResourceView *views[2] = { g_area_srv[before_slot], g_area_srv[after_slot] };
	context->CSSetShader(g_composite_cs, nullptr, 0);
	context->CSSetConstantBuffers(0, 1, &g_params);
	context->CSSetShaderResources(0, 2, views);
	context->CSSetUnorderedAccessViews(0, 1, &output, &keep);
	context->Dispatch((g_area_width + 7) / 8, (g_area_height + 7) / 8, 1);
}

void dispatch_fill(ID3D11DeviceContext *context, int before_slot) {
	if (!g_atlas_uav) return;
	ComputeState state(context);
	update_params(context, 0, 0, 0, 0);
	const UINT keep = (UINT)-1;
	ID3D11UnorderedAccessView *output = g_atlas_uav;
	ID3D11ShaderResourceView *views[2] = { g_area_srv[before_slot], nullptr };
	context->CSSetShader(g_fill_cs, nullptr, 0);
	context->CSSetConstantBuffers(0, 1, &g_params);
	context->CSSetShaderResources(0, 2, views);
	context->CSSetUnorderedAccessViews(0, 1, &output, &keep);
	context->Dispatch((g_area_width + 7) / 8, (g_area_height + 7) / 8, 1);
}

void dispatch_count(ID3D11DeviceContext *context, int before_slot, int after_slot, ProbeResult &result,
		int occurrence, bool clear) {
	ComputeState state(context);
	update_params(context, 0, 0, (uint32_t)occurrence, 0);
	const UINT keep = (UINT)-1;
	ID3D11ShaderResourceView *views[2] = { g_area_srv[before_slot], g_area_srv[after_slot] };
	if (clear) {
		UINT zeros[4] = {};
		context->ClearUnorderedAccessViewUint(result.uav, zeros);
	}
	context->CSSetShader(g_count_cs, nullptr, 0);
	context->CSSetConstantBuffers(0, 1, &g_params);
	context->CSSetShaderResources(0, 2, views);
	context->CSSetUnorderedAccessViews(0, 1, &result.uav, &keep);
	context->Dispatch((g_area_width + 7) / 8, (g_area_height + 7) / 8, 1);
	context->CopyResource(result.staging, result.gpu);
}

int probe_index(Signature signature) {
	for (int i = 0; i < g_probe_count; ++i)
		if (g_probes[i] == signature) return i;
	return -1;
}

void finish_probe(ID3D11DeviceContext *context, int index) {
	if (index < 0 || index >= g_probe_count || g_probe_state[index] != 1) return;
	copy_area(context, kProbeAfter);
	g_probe_state[index] = 2;
	ProbeResult *target = g_probe_result[index] >= 0 ? &g_results[g_probe_result[index]] : nullptr;
	bool clear = false;
	if (!target) {
		for (int r = 0; r < kMaxProbeResults; ++r) {
			if (!g_results[r].used) {
				target = &g_results[r];
				break;
			}
		}
		clear = true;
	}
	if (!target) {
		g_plan.drop_probe(g_probes[index]);
		g_probe_result[index] = -2;
		return;
	}
	if (clear) {
		ID3D11Device *device = nullptr;
		context->GetDevice(&device);
		bool ready = device && create_result_textures(device, *target);
		if (device) device->Release();
		if (!ready) {
			report_failure(xrcade::DepthStatus::Failed, "layer coverage texture could not be created");
			g_plan.drop_probe(g_probes[index]);
			g_probe_result[index] = -2;
			return;
		}
		target->used = true;
		target->signature = g_probes[index];
		target->age = 0;
		target->occurrence_count = 0;
		g_probe_result[index] = (int)(target - g_results);
	}
	if (g_probe_occ[index] + 1 > target->occurrence_count)
		target->occurrence_count = g_probe_occ[index] + 1;
	dispatch_count(context, kProbeBefore, kProbeAfter, *target, g_probe_occ[index], clear);
}

void start_probe(ID3D11DeviceContext *context, int index) {
	if (index < 0 || index >= g_probe_count) return;
	if (g_probe_state[index] == 0) {
		copy_area(context, kProbeBefore);
		g_probe_state[index] = 1;
		g_probe_occ[index] = 0;
		g_probe_result[index] = -1;
		return;
	}
	// Each draw of one signature in a two-player frame is its own occurrence with its own half mask.
	if (!g_two_active) return;
	if (g_probe_state[index] == 1) finish_probe(context, index);
	if (g_probe_state[index] != 2 || g_probe_result[index] < 0) return;
	if (g_probe_occ[index] + 1 >= kMaxOccurrences) return;
	++g_probe_occ[index];
	copy_area(context, kProbeBefore);
	g_probe_state[index] = 1;
}

void end_probes(ID3D11DeviceContext *context, Signature next) {
	for (int i = 0; i < g_probe_count; ++i) {
		if (g_probe_state[i] != 1 || g_probes[i] == next) continue;
		finish_probe(context, i);
	}
}

void end_run(ID3D11DeviceContext *context) {
	if (!g_run_open) return;
	uint32_t layer = g_run_layer >= 0 ? (uint32_t)g_run_layer : 0u;
	if (g_atlas_uav && g_layer_count > 0) {
		if (layer >= g_layer_count) layer = g_layer_count - 1;
		copy_area(context, kAreaAfter);
		uint32_t column = layer % g_layer_columns;
		uint32_t row = layer / g_layer_columns;
		uint32_t veil = g_plan.is_veil(g_run_first) ? 1u : 0u;
		dispatch_composite(context, kAreaBefore, kAreaAfter, column * g_tile_width, row * g_tile_height, layer,
				veil);
	}
	g_run_open = false;
	g_run_layer = -1;
	g_run_first = 0;
}

void begin_run(int layer, Signature signature) {
	g_run_open = true;
	g_run_layer = layer;
	g_run_first = signature;
}

void begin_half_run(int half, int layer, Signature signature) {
	HalfRun &run = g_half_runs[half];
	run.open = true;
	run.layer = layer;
	run.first = signature;
}

void end_half_run(ID3D11DeviceContext *context, int half) {
	HalfRun &run = g_half_runs[half];
	if (!run.open) return;
	uint32_t layer = run.layer >= 0 ? (uint32_t)run.layer : 0u;
	if (g_atlas_uav && g_layer_count > 0) {
		if (layer >= g_layer_count) layer = g_layer_count - 1;
		copy_half_area(context, half, kAreaAfter);
		uint32_t column = layer % g_layer_columns;
		uint32_t row = layer / g_layer_columns;
		uint32_t veil = g_plan.is_veil(run.first, half) ? 1u : 0u;
		UINT tile_x = column * g_tile_width + g_half_x[half];
		UINT tile_y = row * g_tile_height;
		dispatch_composite_rect(context, g_half_srv[half][kAreaBefore], g_half_srv[half][kAreaAfter],
				g_half_width[half], g_area_height, tile_x, tile_y, layer, veil);
	}
	run.open = false;
	run.layer = -1;
	run.first = 0;
}

void swap_area() {
	std::swap(g_area[kAreaBefore], g_area[kAreaAfter]);
	std::swap(g_area_srv[kAreaBefore], g_area_srv[kAreaAfter]);
}

void swap_half_area(int half) {
	std::swap(g_half_area[half][kAreaBefore], g_half_area[half][kAreaAfter]);
	std::swap(g_half_srv[half][kAreaBefore], g_half_srv[half][kAreaAfter]);
}

void begin_frame(ID3D11DeviceContext *context) {
	if (g_plan_open) return;
	g_plan_open = true;
	g_frame_open = true;
	g_runs = 0;
	for (int h = 0; h < 2; ++h) g_half_runs[h] = HalfRun();
	g_probe_count = 0;
	int limit = g_block ? (int)g_block->layer_limit : 0;
	if (limit < 2) limit = xrcade::kDepthLayers;
	if (limit > xrcade::kDepthLayers) limit = xrcade::kDepthLayers;
	uint64_t now = now_ms();
	apply_rules();
	g_plan.begin_frame(now, limit);
	g_two_active = false;
	g_layer_count = (uint32_t)std::max(0, (int)g_plan.count());
	for (int i = 0; i < kMaxProbes; ++i) {
		g_probe_state[i] = 0;
		g_probes[i] = 0;
		g_probe_result[i] = -1;
		g_probe_occ[i] = 0;
	}
	for (int i = 0; i < kMaxProbes; ++i) {
		Signature signature = (Signature)g_plan.next_probe();
		if (signature == 0) break;
		g_probes[g_probe_count++] = signature;
	}
	if (!g_chosen_target || !eligible(g_chosen_desc, g_back_width, g_back_height)) return;
	UINT left = 0, top = 0, width = g_chosen_desc.Width, height = g_chosen_desc.Height;
	float ax = g_block ? g_block->area_x : 0.0f;
	float ay = g_block ? g_block->area_y : 0.0f;
	float aw = g_block ? g_block->area_width : 0.0f;
	float ah = g_block ? g_block->area_height : 0.0f;
	if (aw > 0.0f && ah > 0.0f) {
		left = (UINT)(std::max(0.0f, std::min(1.0f, ax)) * (float)g_chosen_desc.Width);
		top = (UINT)(std::max(0.0f, std::min(1.0f, ay)) * (float)g_chosen_desc.Height);
		UINT right = (UINT)(std::max(0.0f, std::min(1.0f, ax + aw)) * (float)g_chosen_desc.Width);
		UINT bottom = (UINT)(std::max(0.0f, std::min(1.0f, ay + ah)) * (float)g_chosen_desc.Height);
		width = right > left ? right - left : 1;
		height = bottom > top ? bottom - top : 1;
	}
	if (left + width > g_chosen_desc.Width) width = g_chosen_desc.Width - left;
	if (top + height > g_chosen_desc.Height) height = g_chosen_desc.Height - top;
	ID3D11Device *device = nullptr;
	context->GetDevice(&device);
	if (!device) return;
	bool ready = ensure_compute(device)
			&& ensure_area(device, g_chosen_desc, left, top, width, height)
			&& (g_layer_count == 0 || ensure_atlas(device, std::max(1u, g_layer_count)));
	device->Release();
	if (!ready) return;
	g_two_active = g_two_halves && !g_plan.rules_active()
			&& g_half_area[0][kAreaBefore] != nullptr && g_half_area[1][kAreaBefore] != nullptr;
	if (g_atlas_uav) {
		UINT zeros[4] = {};
		context->ClearUnorderedAccessViewUint(g_atlas_uav, zeros);
	}
	if (g_two_active && g_half_area[0][kAreaBefore] && g_half_area[1][kAreaBefore]) {
		for (int h = 0; h < 2; ++h) {
			copy_half_area(context, h, kAreaBefore);
			if (g_atlas_uav)
				dispatch_fill_rect(context, g_half_srv[h][kAreaBefore], g_half_width[h], g_area_height,
						g_half_x[h], 0);
		}
	} else {
		copy_area(context, kAreaBefore);
		if (g_atlas_uav) dispatch_fill(context, kAreaBefore);
	}
}

void choose_target(UINT back_width, UINT back_height) {
	FrameTarget *best = nullptr;
	FrameTarget *kept = g_chosen_target ? find_target(g_chosen_target) : nullptr;
	for (int i = 0; i < kMaxFrameTargets; ++i) {
		FrameTarget &entry = g_targets[i];
		if (!entry.used || entry.draws == 0 || !eligible(entry.desc, back_width, back_height)) continue;
		if (!best || entry.draws > best->draws) best = &entry;
	}
	if (kept && kept->draws > 0 && eligible(kept->desc, back_width, back_height)
			&& (!best || best->draws <= kept->draws * 2)) {
		best = kept;
	}
	if (!best) {
		if (g_chosen_target) {
			g_chosen_target->Release();
			g_chosen_target = nullptr;
		}
		g_chosen_desc = {};
		return;
	}
	if (g_chosen_target != best->texture) {
		if (g_chosen_target) g_chosen_target->Release();
		g_chosen_target = best->texture;
		g_chosen_target->AddRef();
	}
	g_chosen_desc = best->desc;
}

void read_probe_results(ID3D11DeviceContext *context) {
	uint64_t now = now_ms();
	double pixels = (double)g_area_width * (double)g_area_height;
	bool halves = g_two_halves && g_half_width[0] > 0 && g_half_width[0] + g_half_width[1] == g_area_width;
	double left_pixels = halves ? (double)g_half_width[0] * (double)g_area_height : 0.0;
	double right_pixels = halves ? (double)g_half_width[1] * (double)g_area_height : 0.0;
	for (int i = 0; i < kMaxProbeResults; ++i) {
		ProbeResult &result = g_results[i];
		if (!result.used) continue;
		++result.age;
		if (result.age < kProbeReadbackFrames) continue;
		D3D11_MAPPED_SUBRESOURCE mapped = {};
		HRESULT hr = context->Map(result.staging, 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &mapped);
		if (hr == DXGI_ERROR_WAS_STILL_DRAWING) {
			if (result.age > 120) {
				g_plan.drop_probe(result.signature);
				release_result_at(i);
			}
			continue;
		}
		if (FAILED(hr) || !mapped.pData) {
			static bool logged = false;
			if (!logged) {
				logged = true;
				log_line("layer coverage readback failed hr=0x%08lx", (unsigned long)hr);
			}
			release_result_at(i);
			continue;
		}
		if (halves) {
			int occurrences = result.occurrence_count;
			if (occurrences < 1) occurrences = 1;
			if (occurrences > kMaxOccurrences) occurrences = kMaxOccurrences;
			const uint8_t *base = (const uint8_t *)mapped.pData;
			for (int occurrence = 0; occurrence < occurrences; ++occurrence) {
				const uint32_t *row = (const uint32_t *)(base + (size_t)occurrence * (size_t)mapped.RowPitch);
				uint32_t left_count = row[0];
				uint32_t right_count = row[1];
				float left_share = left_pixels > 0.0 ? (float)((double)left_count / left_pixels) : 0.0f;
				float right_share = right_pixels > 0.0 ? (float)((double)right_count / right_pixels) : 0.0f;
				g_plan.set_coverage_occurrence(result.signature, occurrence, occurrences, left_share,
						right_share, now);
			}
		} else {
			const uint32_t *counters = (const uint32_t *)mapped.pData;
			uint32_t count = counters[0] + counters[1];
			float share = pixels > 0.0 ? (float)((double)count / pixels) : 0.0f;
			g_plan.set_coverage(result.signature, share, now);
		}
		context->Unmap(result.staging, 0);
		release_result_at(i);
	}
}

} // namespace

namespace xdh {

void layer_capture_note_targets(UINT count, ID3D11RenderTargetView *const *views) {
	release_current_target();
	if (!count || !views || !views[0]) return;
	ID3D11Resource *resource = nullptr;
	views[0]->GetResource(&resource);
	ID3D11Texture2D *texture = nullptr;
	if (resource) {
		resource->QueryInterface(__uuidof(ID3D11Texture2D), (void **)&texture);
		resource->Release();
	}
	if (!texture) return;
	g_current_target = texture;
	add_target(texture);
}

void layer_capture_before_draw(ID3D11DeviceContext *context, UINT count) {
	if (!g_current_target) return;
	FrameTarget *target = find_target(g_current_target);
	if (target) ++target->draws;
	if (g_current_target != g_chosen_target) return;
	if (!g_frame_open) begin_frame(context);
	DrawFacts facts;
	Signature signature = signature_of(context, count, &facts);
	bool in_area = draw_in_area(context);
	if (g_two_active) {
		int layers[2] = { -1, -1 };
		g_plan.use_two(signature, facts, layers);
		if (in_area) {
			for (int h = 0; h < 2; ++h) {
				HalfRun &run = g_half_runs[h];
				int wanted = layers[h];
				if (wanted < 0) continue;
				if (!run.open) {
					begin_half_run(h, wanted, signature);
				} else if (wanted != run.layer && run.runs + 1 < kMaxRuns) {
					end_half_run(context, h);
					swap_half_area(h);
					++run.runs;
					begin_half_run(h, wanted, signature);
				}
			}
		}
	} else {
		int layer = g_plan.use(signature, facts);
		if (layer < 0) layer = 0;
		if (g_layer_count > 0 && (uint32_t)layer >= g_layer_count) layer = (int)g_layer_count - 1;
		if (in_area) {
			if (!g_run_open) {
				begin_run(layer, signature);
			} else if (layer != g_run_layer && g_runs + 1 < kMaxRuns) {
				end_run(context);
				swap_area();
				++g_runs;
				begin_run(layer, signature);
			}
		}
	}
	end_probes(context, signature);
	start_probe(context, probe_index(signature));
}

void layer_capture_frame(ID3D11DeviceContext *context, UINT back_width, UINT back_height, LayerFrame *out) {
	if (out) *out = {};
	if (!g_block) return;
	g_back_width = back_width;
	g_back_height = back_height;
	if (!g_plan_open) {
		int limit = g_block ? (int)g_block->layer_limit : 0;
		if (limit < 2) limit = xrcade::kDepthLayers;
		if (limit > xrcade::kDepthLayers) limit = xrcade::kDepthLayers;
		apply_rules();
		g_plan.begin_frame(now_ms(), limit);
		g_two_active = g_two_halves && !g_plan.rules_active()
				&& g_half_area[0][kAreaBefore] != nullptr && g_half_area[1][kAreaBefore] != nullptr;
		g_plan_open = true;
	}
	end_probes(context, 0);
	if (g_two_active) {
		for (int h = 0; h < 2; ++h) {
			end_half_run(context, h);
			swap_half_area(h);
		}
	} else {
		end_run(context);
		swap_area();
	}
	for (int i = 0; i < g_probe_count; ++i)
		if (g_probe_state[i] == 0 && g_probes[i] != 0) g_plan.drop_probe(g_probes[i]);
	float frame_depth[xrcade::kDepthLayers] = {};
	for (uint32_t k = 0; k < g_layer_count && k < xrcade::kDepthLayers; ++k)
		frame_depth[k] = g_plan.depth(k);
	bool usable = !g_two_halves || g_plan.rules_active() || g_plan.two_halves_usable();
	g_plan.end_frame();
	if (g_block) {
		g_block->plan_id = g_plan.plan_id();
		g_block->rules_active = g_plan.rules_active() ? 1u : 0u;
	}
	g_plan_open = false;
	g_frame_open = false;
	g_runs = 0;
	for (int h = 0; h < 2; ++h) g_half_runs[h].runs = 0;
	read_probe_results(context);
	choose_target(back_width, back_height);
	forget_targets();
	// A game may bind its target once and draw into it for many frames.
	if (g_current_target) add_target(g_current_target);
	if (out && g_atlas && g_layer_count > 0 && usable) {
		out->valid = true;
		out->texture = g_atlas;
		out->width = g_atlas_width;
		out->height = g_atlas_height;
		out->tile_width = g_tile_width;
		out->tile_height = g_tile_height;
		out->layers = g_layer_count;
		out->columns = g_layer_columns;
		for (uint32_t k = 0; k < g_layer_count && k < xrcade::kDepthLayers; ++k)
			out->depth[k] = frame_depth[k];
		if (g_block) g_block->sent_kind = 1;
	}
}

void layer_capture_release() {
	release_atlas();
	release_area();
	release_results();
	forget_targets();
	release_current_target();
	if (g_chosen_target) {
		g_chosen_target->Release();
		g_chosen_target = nullptr;
	}
	g_chosen_desc = {};
	g_plan.clear();
	g_layer_count = 0;
	g_frame_open = false;
	g_plan_open = false;
	g_run_open = false;
	g_run_layer = -1;
	g_run_first = 0;
	g_runs = 0;
	g_two_active = false;
	for (int h = 0; h < 2; ++h) g_half_runs[h] = HalfRun();
	g_probe_count = 0;
	for (int i = 0; i < kMaxProbes; ++i) {
		g_probe_state[i] = 0;
		g_probes[i] = 0;
		g_probe_result[i] = -1;
		g_probe_occ[i] = 0;
	}
	if (g_block) {
		g_block->sent_kind = 0;
		g_block->plan_id = 0;
		g_block->rules_active = 0;
	}
}

void layer_capture_set_two_halves(bool on) {
	g_two_halves = on;
	g_two_active = false;
	for (int h = 0; h < 2; ++h) g_half_runs[h] = HalfRun();
	for (int i = 0; i < kMaxProbes; ++i) {
		g_probe_state[i] = 0;
		g_probe_result[i] = -1;
		g_probe_occ[i] = 0;
	}
	g_plan.set_two_halves(on);
}

} // namespace xdh


