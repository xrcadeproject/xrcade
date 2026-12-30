// Draws a large depth buffer with a slanted plane and a small one with many draws, then a solid
// colour to the window. Commands on stdin:
//   depth normal|reversed    change the depth convention and clear value
//   format d24|d32           switch between D24_UNORM_S8_UINT and D32_FLOAT_S8X24_UINT
//   engine on|off            draw the plane into three equal buffers in turn, beside a HUD buffer that is never cleared
//   resize <w> <h>           resize the swap chain and the large depth buffer
//   second on|off           present a second, smaller window with the same device
//   scene layers|rules|overlap|late|halves|depth
//                            draw the flat layer scene, the rule scene, the scene with one
//                            signature drawn before and after a panel, the scene with a draw measured
//                            outside the area and then moved in, the two-player scene, or the depth buffers
//   late on|off              move the measured-outside quad into the area or out of it
//   color                    print the back buffer's centre pixel as R G B A
//   pixel <x> <y>            print that pixel of the back buffer as R G B A
//   vtable on|off            patch the swap chain's Present slot like another capture tool
//   other                    print how many calls that patch saw
//   quit                     end
// Answers every command with one line on stdout. The window never takes the focus.
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>

#include <algorithm>
#include <atomic>
#include <condition_variable>
#include <cstdio>
#include <cstring>
#include <deque>
#include <iostream>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "test_color_ps.h"
#include "test_color_vs.h"
#include "test_depth_vs.h"
#include "test_scene_add_ps.h"
#include "test_scene_bg_ps.h"
#include "test_scene_blit_ps.h"
#include "test_scene_mask_ps.h"
#include "test_scene_sprite_ps.h"
#include "test_scene_veil_ps.h"
#include "test_scene_vs.h"

namespace {

constexpr UINT kSmallDepth = 128;
constexpr uint8_t kColor[4] = { 200, 60, 30, 255 };
constexpr uint8_t kBackground[4] = { 40, 92, 158, 255 };
constexpr uint8_t kSpriteA[4] = { 230, 40, 40, 255 };
constexpr uint8_t kSpriteB[4] = { 40, 80, 220, 255 };
constexpr uint8_t kSpriteC[4] = { 20, 199, 61, 255 };

struct Command {
	std::string line;
	std::string response;
};

std::mutex g_queue_lock;
std::condition_variable g_queue_ready;
std::deque<std::shared_ptr<Command>> g_commands;
std::atomic<bool> g_done{ false };

ID3D11Device *g_device = nullptr;
ID3D11DeviceContext *g_context = nullptr;
IDXGISwapChain *g_swap = nullptr;
IDXGISwapChain *g_second_swap = nullptr;
bool g_second = false;
ID3D11RenderTargetView *g_back_rtv = nullptr;
ID3D11DepthStencilView *g_large_dsv = nullptr;
ID3D11Texture2D *g_large_depth = nullptr;
constexpr int kTurns = 3;
ID3D11DepthStencilView *g_turn_dsv[kTurns] = {};
ID3D11Texture2D *g_turn_depth[kTurns] = {};
ID3D11DepthStencilView *g_hud_dsv = nullptr;
ID3D11Texture2D *g_hud_depth = nullptr;
bool g_engine = false;
int g_turn = 0;
ID3D11DepthStencilView *g_small_dsv = nullptr;
ID3D11Texture2D *g_small_depth = nullptr;
ID3D11VertexShader *g_depth_vs = nullptr;
ID3D11VertexShader *g_color_vs = nullptr;
ID3D11PixelShader *g_color_ps = nullptr;
ID3D11Buffer *g_constants = nullptr;
ID3D11DepthStencilState *g_normal_state = nullptr;
ID3D11DepthStencilState *g_reversed_state = nullptr;
ID3D11RasterizerState *g_rasterizer = nullptr;
bool g_layer_scene = false;
bool g_rule_scene = false;
bool g_overlap_scene = false;
bool g_late_scene = false;
bool g_halves_scene = false;
bool g_late_visible = false;
bool g_late_background = false;
ID3D11Texture2D *g_scene_target = nullptr;
ID3D11RenderTargetView *g_scene_rtv = nullptr;
ID3D11ShaderResourceView *g_scene_srv = nullptr;
UINT g_scene_width = 0;
UINT g_scene_height = 0;
ID3D11Texture2D *g_sprite_texture[3] = {};
ID3D11ShaderResourceView *g_sprite_srv[3] = {};
ID3D11VertexShader *g_scene_vs = nullptr;
ID3D11PixelShader *g_scene_bg_ps = nullptr;
ID3D11PixelShader *g_scene_veil_ps = nullptr;
ID3D11PixelShader *g_scene_sprite_ps = nullptr;
ID3D11PixelShader *g_scene_add_ps = nullptr;
ID3D11PixelShader *g_scene_mask_ps = nullptr;
ID3D11PixelShader *g_scene_blit_ps = nullptr;
ID3D11SamplerState *g_sampler = nullptr;
ID3D11BlendState *g_blend_alpha = nullptr;
ID3D11BlendState *g_blend_add = nullptr;
ID3D11BlendState *g_blend_premult = nullptr;

UINT g_width = 800;
UINT g_height = 600;
DXGI_FORMAT g_format = DXGI_FORMAT_D24_UNORM_S8_UINT;
bool g_reversed = false;
bool g_resize_pending = false;

using PresentFn = HRESULT(STDMETHODCALLTYPE *)(IDXGISwapChain *, UINT, UINT);
PresentFn g_real_present = nullptr;
std::atomic<uint64_t> g_other_calls{ 0 };

HRESULT STDMETHODCALLTYPE other_present(IDXGISwapChain *swap, UINT sync, UINT flags) {
	++g_other_calls;
	return g_real_present(swap, sync, flags);
}

bool patch_present(bool on) {
	void **table = *reinterpret_cast<void ***>(g_swap);
	DWORD old = 0;
	if (!VirtualProtect(&table[8], sizeof(void *), PAGE_EXECUTE_READWRITE, &old)) return false;
	if (on) {
		if (table[8] != (void *)&other_present) g_real_present = (PresentFn)table[8];
		table[8] = (void *)&other_present;
	} else if (table[8] == (void *)&other_present) {
		table[8] = (void *)g_real_present;
	}
	VirtualProtect(&table[8], sizeof(void *), old, &old);
	FlushInstructionCache(GetCurrentProcess(), &table[8], sizeof(void *));
	return true;
}

void release_view(ID3D11Texture2D **texture, ID3D11DepthStencilView **view) {
	if (*view) (*view)->Release();
	if (*texture) (*texture)->Release();
	*view = nullptr;
	*texture = nullptr;
}

void release_depth() {
	for (int i = 0; i < kTurns; ++i) release_view(&g_turn_depth[i], &g_turn_dsv[i]);
	release_view(&g_hud_depth, &g_hud_dsv);
	if (g_large_dsv) {
		g_large_dsv->Release();
		g_large_dsv = nullptr;
	}
	if (g_large_depth) {
		g_large_depth->Release();
		g_large_depth = nullptr;
	}
	if (g_small_dsv) {
		g_small_dsv->Release();
		g_small_dsv = nullptr;
	}
	if (g_small_depth) {
		g_small_depth->Release();
		g_small_depth = nullptr;
	}
}

bool create_depth_texture(UINT width, UINT height, ID3D11Texture2D **texture, ID3D11DepthStencilView **view) {
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = width;
	desc.Height = height;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	desc.Format = g_format;
	desc.SampleDesc.Count = 1;
	desc.Usage = D3D11_USAGE_DEFAULT;
	desc.BindFlags = D3D11_BIND_DEPTH_STENCIL;
	HRESULT hr = g_device->CreateTexture2D(&desc, nullptr, texture);
	if (FAILED(hr)) return false;
	hr = g_device->CreateDepthStencilView(*texture, nullptr, view);
	if (FAILED(hr)) {
		(*texture)->Release();
		*texture = nullptr;
		return false;
	}
	return true;
}

bool create_depth() {
	release_depth();
	UINT large_width = std::max(1u, g_width * 3 / 4);
	UINT large_height = std::max(1u, g_height * 3 / 4);
	for (int i = 0; i < kTurns; ++i)
		if (!create_depth_texture(large_width, large_height, &g_turn_depth[i], &g_turn_dsv[i])) return false;
	return create_depth_texture(g_width, g_height, &g_hud_depth, &g_hud_dsv)
			&& create_depth_texture(large_width, large_height, &g_large_depth, &g_large_dsv)
			&& create_depth_texture(kSmallDepth, kSmallDepth, &g_small_depth, &g_small_dsv);
}

bool create_back_buffer() {
	if (g_back_rtv) {
		g_back_rtv->Release();
		g_back_rtv = nullptr;
	}
	ID3D11Texture2D *back = nullptr;
	HRESULT hr = g_swap->GetBuffer(0, __uuidof(ID3D11Texture2D), (void **)&back);
	if (FAILED(hr) || !back) return false;
	hr = g_device->CreateRenderTargetView(back, nullptr, &g_back_rtv);
	D3D11_TEXTURE2D_DESC desc;
	back->GetDesc(&desc);
	g_width = desc.Width;
	g_height = desc.Height;
	back->Release();
	return SUCCEEDED(hr);
}

void release_scene() {
	if (g_scene_srv) {
		g_scene_srv->Release();
		g_scene_srv = nullptr;
	}
	if (g_scene_rtv) {
		g_scene_rtv->Release();
		g_scene_rtv = nullptr;
	}
	if (g_scene_target) {
		g_scene_target->Release();
		g_scene_target = nullptr;
	}
	g_scene_width = g_scene_height = 0;
}

bool ensure_scene(UINT width, UINT height) {
	if (g_scene_target && g_scene_width == width && g_scene_height == height) return true;
	release_scene();
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = width;
	desc.Height = height;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
	desc.SampleDesc.Count = 1;
	desc.Usage = D3D11_USAGE_DEFAULT;
	desc.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
	HRESULT hr = g_device->CreateTexture2D(&desc, nullptr, &g_scene_target);
	if (FAILED(hr)) return false;
	hr = g_device->CreateRenderTargetView(g_scene_target, nullptr, &g_scene_rtv);
	if (FAILED(hr)) return false;
	hr = g_device->CreateShaderResourceView(g_scene_target, nullptr, &g_scene_srv);
	if (FAILED(hr)) return false;
	g_scene_width = width;
	g_scene_height = height;
	return true;
}

bool create_sprite(UINT index, UINT size, const uint8_t colour[4]) {
	std::vector<uint8_t> pixels((size_t)size * size * 4);
	for (size_t i = 0; i < (size_t)size * size; ++i) {
		pixels[i * 4 + 0] = colour[0];
		pixels[i * 4 + 1] = colour[1];
		pixels[i * 4 + 2] = colour[2];
		pixels[i * 4 + 3] = colour[3];
	}
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = size;
	desc.Height = size;
	desc.MipLevels = 1;
	desc.ArraySize = 1;
	desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
	desc.SampleDesc.Count = 1;
	desc.Usage = D3D11_USAGE_DEFAULT;
	desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
	D3D11_SUBRESOURCE_DATA data = {};
	data.pSysMem = pixels.data();
	data.SysMemPitch = size * 4;
	HRESULT hr = g_device->CreateTexture2D(&desc, &data, &g_sprite_texture[index]);
	if (FAILED(hr)) return false;
	return SUCCEEDED(g_device->CreateShaderResourceView(g_sprite_texture[index], nullptr, &g_sprite_srv[index]));
}

void set_scene_constants(float x0, float y0, float x1, float y1, const float tint[4]) {
	float data[16] = {};
	data[8] = x0 * 2.0f - 1.0f;
	data[9] = 1.0f - y1 * 2.0f;
	data[10] = x1 * 2.0f - 1.0f;
	data[11] = 1.0f - y0 * 2.0f;
	data[12] = tint[0];
	data[13] = tint[1];
	data[14] = tint[2];
	data[15] = tint[3];
	g_context->UpdateSubresource(g_constants, 0, nullptr, data, 0, 0);
}

void draw_scene_quad(float x0, float y0, float x1, float y1, const float tint[4], ID3D11PixelShader *shader,
		ID3D11BlendState *blend, ID3D11ShaderResourceView *texture) {
	g_context->IASetInputLayout(nullptr);
	g_context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
	g_context->RSSetState(g_rasterizer);
	g_context->VSSetShader(g_scene_vs, nullptr, 0);
	g_context->PSSetShader(shader, nullptr, 0);
	ID3D11Buffer *constants = g_constants;
	g_context->VSSetConstantBuffers(0, 1, &constants);
	g_context->PSSetConstantBuffers(0, 1, &constants);
	set_scene_constants(x0, y0, x1, y1, tint);
	g_context->PSSetShaderResources(0, 1, &texture);
	ID3D11SamplerState *sampler = texture ? g_sampler : nullptr;
	g_context->PSSetSamplers(0, 1, &sampler);
	g_context->OMSetBlendState(blend, nullptr, 0xffffffff);
	g_context->Draw(4, 0);
}

void render_layer_scene() {
	if (!ensure_scene(g_width, g_height)) return;
	ID3D11RenderTargetView *target = g_scene_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	D3D11_VIEWPORT viewport = { 0.0f, 0.0f, (float)g_width, (float)g_height, 0.0f, 1.0f };
	g_context->RSSetViewports(1, &viewport);
	float background[4] = { kBackground[0] / 255.0f, kBackground[1] / 255.0f, kBackground[2] / 255.0f, 1.0f };
	float veil[4] = { 0.0f, 0.0f, 0.0f, 0.5f };
	float additive[4] = { 0.10f, 0.25f, 0.06f, 1.0f };
	float edge[4] = { 0.08f, 0.78f, 0.24f, 1.0f };
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, background, g_scene_bg_ps, nullptr, nullptr);
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, veil, g_scene_veil_ps, g_blend_alpha, nullptr);
	draw_scene_quad(0.4125f, 0.40f, 0.5875f, 0.60f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[0]);
	draw_scene_quad(0.60f, 0.4333f, 0.75f, 0.6333f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[1]);
	draw_scene_quad(0.325f, 0.30f, 0.45f, 0.40f, additive, g_scene_add_ps, g_blend_add, nullptr);
	draw_scene_quad(0.0f, 0.0f, 0.2375f, 0.75f, edge, g_scene_mask_ps, nullptr, nullptr);
	draw_scene_quad(0.0f, 0.0f, 1.0f, 0.2375f, edge, g_scene_mask_ps, nullptr, nullptr);
	draw_scene_quad(0.7625f, 0.0f, 1.0f, 1.0f, edge, g_scene_mask_ps, nullptr, nullptr);
	draw_scene_quad(0.0f, 0.7625f, 1.0f, 1.0f, edge, g_scene_mask_ps, nullptr, nullptr);
	target = g_back_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	g_context->RSSetViewports(1, &viewport);
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, edge, g_scene_blit_ps, nullptr, g_scene_srv);
}

// The rule scene: an opaque backdrop, a premultiplied start, a veil, an opaque sprite that stays,
// an additive draw and a small premultiplied sprite after the start. The harness writes the rules.
void render_rule_scene() {
	if (!ensure_scene(g_width, g_height)) return;
	ID3D11RenderTargetView *target = g_scene_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	D3D11_VIEWPORT viewport = { 0.0f, 0.0f, (float)g_width, (float)g_height, 0.0f, 1.0f };
	g_context->RSSetViewports(1, &viewport);
	float background[4] = { kBackground[0] / 255.0f, kBackground[1] / 255.0f, kBackground[2] / 255.0f, 1.0f };
	float veil[4] = { 0.0f, 0.0f, 0.0f, 0.5f };
	float additive[4] = { 0.10f, 0.25f, 0.06f, 1.0f };
	float edge[4] = { 0.08f, 0.78f, 0.24f, 1.0f };
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, background, g_scene_bg_ps, nullptr, nullptr);
	draw_scene_quad(0.45f, 0.45f, 0.55f, 0.55f, background, g_scene_sprite_ps, g_blend_premult,
			g_sprite_srv[0]);
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, veil, g_scene_veil_ps, g_blend_alpha, nullptr);
	draw_scene_quad(0.60f, 0.60f, 0.70f, 0.70f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[0]);
	draw_scene_quad(0.30f, 0.30f, 0.40f, 0.40f, additive, g_scene_add_ps, g_blend_add, g_sprite_srv[0]);
	draw_scene_quad(0.30f, 0.60f, 0.40f, 0.70f, background, g_scene_sprite_ps, g_blend_premult,
			g_sprite_srv[1]);
	target = g_back_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	g_context->RSSetViewports(1, &viewport);
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, edge, g_scene_blit_ps, nullptr, g_scene_srv);
}

// Two draws share one signature: a sprite quad before an opaque panel and the same quad on top of it. The
// background and the shared quad use a signature the layer scene does not, so the old split is replaced.
// The layer plan without rules must raise the later one, or the panel hides the shared quad.
void render_overlap_scene() {
	if (!ensure_scene(g_width, g_height)) return;
	ID3D11RenderTargetView *target = g_scene_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	D3D11_VIEWPORT viewport = { 0.0f, 0.0f, (float)g_width, (float)g_height, 0.0f, 1.0f };
	g_context->RSSetViewports(1, &viewport);
	float background[4] = { kBackground[0] / 255.0f, kBackground[1] / 255.0f, kBackground[2] / 255.0f, 1.0f };
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, background, g_scene_add_ps, nullptr, nullptr);
	draw_scene_quad(0.26f, 0.26f, 0.40f, 0.38f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[2]);
	draw_scene_quad(0.35f, 0.35f, 0.65f, 0.65f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[0]);
	draw_scene_quad(0.45f, 0.45f, 0.58f, 0.55f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[2]);
	target = g_back_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	g_context->RSSetViewports(1, &viewport);
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, background, g_scene_blit_ps, nullptr, g_scene_srv);
}

// A quad whose signature measured no change in the area: it draws outside the area until it is moved in
// over the sprite. Because the plan measured nothing, it has no layer of the split, and the run must still
// stay at or above the highest layer of the frame, or the atlas no longer composes to the flat picture.
void render_late_scene() {
	if (!ensure_scene(g_width, g_height)) return;
	ID3D11RenderTargetView *target = g_scene_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	D3D11_VIEWPORT viewport = { 0.0f, 0.0f, (float)g_width, (float)g_height, 0.0f, 1.0f };
	g_context->RSSetViewports(1, &viewport);
	float background[4] = { kBackground[0] / 255.0f, kBackground[1] / 255.0f, kBackground[2] / 255.0f, 1.0f };
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, background, g_late_background ? g_scene_add_ps : g_scene_bg_ps,
			nullptr, nullptr);
	draw_scene_quad(0.30f, 0.30f, 0.70f, 0.70f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[0]);
	if (g_late_visible)
		draw_scene_quad(0.35f, 0.35f, 0.55f, 0.55f, background, g_scene_sprite_ps, g_blend_premult,
				g_sprite_srv[1]);
	else
		draw_scene_quad(0.02f, 0.02f, 0.12f, 0.12f, background, g_scene_sprite_ps, g_blend_premult,
				g_sprite_srv[1]);
	target = g_back_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	g_context->RSSetViewports(1, &viewport);
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, background, g_scene_blit_ps, nullptr, g_scene_srv);
}

// Two players side by side: the left half draws its parts, then the right half draws the same parts in the
// same order. A full-width draw after both counts for both halves.
void render_halves_scene() {
	if (!ensure_scene(g_width, g_height)) return;
	ID3D11RenderTargetView *target = g_scene_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	D3D11_VIEWPORT viewport = { 0.0f, 0.0f, (float)g_width, (float)g_height, 0.0f, 1.0f };
	g_context->RSSetViewports(1, &viewport);
	float clear[4] = { 0.0f, 0.0f, 0.0f, 1.0f };
	g_context->ClearRenderTargetView(g_scene_rtv, clear);
	float background[4] = { kBackground[0] / 255.0f, kBackground[1] / 255.0f, kBackground[2] / 255.0f, 1.0f };
	float additive[4] = { 0.10f, 0.25f, 0.06f, 1.0f };
	float edge[4] = { 0.08f, 0.78f, 0.24f, 1.0f };
	draw_scene_quad(0.25f, 0.25f, 0.50f, 0.75f, background, g_scene_bg_ps, nullptr, nullptr);
	draw_scene_quad(0.28f, 0.30f, 0.38f, 0.40f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[0]);
	draw_scene_quad(0.40f, 0.38f, 0.48f, 0.48f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[1]);
	draw_scene_quad(0.50f, 0.25f, 0.75f, 0.75f, background, g_scene_bg_ps, nullptr, nullptr);
	draw_scene_quad(0.53f, 0.30f, 0.63f, 0.40f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[0]);
	draw_scene_quad(0.65f, 0.38f, 0.73f, 0.48f, background, g_scene_sprite_ps, nullptr, g_sprite_srv[1]);
	draw_scene_quad(0.30f, 0.56f, 0.70f, 0.62f, additive, g_scene_add_ps, g_blend_add, nullptr);
	target = g_back_rtv;
	g_context->OMSetRenderTargets(1, &target, nullptr);
	g_context->RSSetViewports(1, &viewport);
	draw_scene_quad(0.0f, 0.0f, 1.0f, 1.0f, edge, g_scene_blit_ps, nullptr, g_scene_srv);
}

bool init_d3d(HWND window) {
	DXGI_SWAP_CHAIN_DESC swap_desc = {};
	swap_desc.BufferCount = 1;
	swap_desc.BufferDesc.Width = g_width;
	swap_desc.BufferDesc.Height = g_height;
	swap_desc.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
	swap_desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
	swap_desc.OutputWindow = window;
	swap_desc.SampleDesc.Count = 1;
	swap_desc.Windowed = TRUE;
	swap_desc.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
	D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_1 };
	HRESULT hr = D3D11CreateDeviceAndSwapChain(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0, levels, 2,
			D3D11_SDK_VERSION, &swap_desc, &g_swap, &g_device, nullptr, &g_context);
	if (FAILED(hr)) {
		printf("device failed 0x%08lx\n", (unsigned long)hr);
		return false;
	}
	if (!create_back_buffer() || !create_depth()) return false;
	if (FAILED(g_device->CreateVertexShader(g_test_depth_vs, sizeof(g_test_depth_vs), nullptr, &g_depth_vs))
			|| FAILED(g_device->CreateVertexShader(g_test_color_vs, sizeof(g_test_color_vs), nullptr,
					&g_color_vs))
			|| FAILED(g_device->CreatePixelShader(g_test_color_ps, sizeof(g_test_color_ps), nullptr, &g_color_ps))
			|| FAILED(g_device->CreateVertexShader(g_test_scene_vs, sizeof(g_test_scene_vs), nullptr,
					&g_scene_vs))
			|| FAILED(g_device->CreatePixelShader(g_test_scene_bg_ps, sizeof(g_test_scene_bg_ps), nullptr,
					&g_scene_bg_ps))
			|| FAILED(g_device->CreatePixelShader(g_test_scene_veil_ps, sizeof(g_test_scene_veil_ps), nullptr,
					&g_scene_veil_ps))
			|| FAILED(g_device->CreatePixelShader(g_test_scene_sprite_ps, sizeof(g_test_scene_sprite_ps), nullptr,
					&g_scene_sprite_ps))
			|| FAILED(g_device->CreatePixelShader(g_test_scene_add_ps, sizeof(g_test_scene_add_ps), nullptr,
					&g_scene_add_ps))
			|| FAILED(g_device->CreatePixelShader(g_test_scene_mask_ps, sizeof(g_test_scene_mask_ps), nullptr,
					&g_scene_mask_ps))
			|| FAILED(g_device->CreatePixelShader(g_test_scene_blit_ps, sizeof(g_test_scene_blit_ps), nullptr,
					&g_scene_blit_ps)))
		return false;
	D3D11_BUFFER_DESC buffer = {};
	buffer.ByteWidth = 64;
	buffer.Usage = D3D11_USAGE_DEFAULT;
	buffer.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
	if (FAILED(g_device->CreateBuffer(&buffer, nullptr, &g_constants))) return false;
	if (!create_sprite(0, 64, kSpriteA) || !create_sprite(1, 48, kSpriteB)
			|| !create_sprite(2, 80, kSpriteC))
		return false;
	D3D11_SAMPLER_DESC sampler = {};
	sampler.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
	sampler.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
	sampler.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
	sampler.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
	sampler.ComparisonFunc = D3D11_COMPARISON_ALWAYS;
	sampler.MaxLOD = D3D11_FLOAT32_MAX;
	if (FAILED(g_device->CreateSamplerState(&sampler, &g_sampler))) return false;
	D3D11_BLEND_DESC blend = {};
	blend.RenderTarget[0].BlendEnable = TRUE;
	blend.RenderTarget[0].SrcBlend = D3D11_BLEND_SRC_ALPHA;
	blend.RenderTarget[0].DestBlend = D3D11_BLEND_INV_SRC_ALPHA;
	blend.RenderTarget[0].BlendOp = D3D11_BLEND_OP_ADD;
	blend.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ONE;
	blend.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_ZERO;
	blend.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP_ADD;
	blend.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
	if (FAILED(g_device->CreateBlendState(&blend, &g_blend_alpha))) return false;
	blend.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE;
	blend.RenderTarget[0].DestBlend = D3D11_BLEND_ONE;
	if (FAILED(g_device->CreateBlendState(&blend, &g_blend_add))) return false;
	blend.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE;
	blend.RenderTarget[0].DestBlend = D3D11_BLEND_INV_SRC_ALPHA;
	if (FAILED(g_device->CreateBlendState(&blend, &g_blend_premult))) return false;
	D3D11_DEPTH_STENCIL_DESC depth = {};
	depth.DepthEnable = TRUE;
	depth.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ALL;
	depth.DepthFunc = D3D11_COMPARISON_LESS_EQUAL;
	if (FAILED(g_device->CreateDepthStencilState(&depth, &g_normal_state))) return false;
	depth.DepthFunc = D3D11_COMPARISON_GREATER_EQUAL;
	if (FAILED(g_device->CreateDepthStencilState(&depth, &g_reversed_state))) return false;
	D3D11_RASTERIZER_DESC rasterizer = {};
	rasterizer.FillMode = D3D11_FILL_SOLID;
	rasterizer.CullMode = D3D11_CULL_NONE;
	rasterizer.DepthClipEnable = TRUE;
	return SUCCEEDED(g_device->CreateRasterizerState(&rasterizer, &g_rasterizer));
}

void set_constants(float base, float slope, const uint8_t *color) {
	float data[8] = { base, slope, color ? color[0] / 255.0f : 0.0f, color ? color[1] / 255.0f : 0.0f,
		color ? color[2] / 255.0f : 0.0f, color ? color[3] / 255.0f : 0.0f, 0.0f, 0.0f };
	g_context->UpdateSubresource(g_constants, 0, nullptr, data, 0, 0);
}

void draw_depth_plane(ID3D11DepthStencilView *view, UINT width, UINT height, bool clear_first = true) {
	g_context->OMSetRenderTargets(0, nullptr, view);
	float clear = g_reversed ? 0.0f : 1.0f;
	if (clear_first) g_context->ClearDepthStencilView(view, D3D11_CLEAR_DEPTH | D3D11_CLEAR_STENCIL, clear, 0);
	D3D11_VIEWPORT viewport = { 0.0f, 0.0f, (float)width, (float)height, 0.0f, 1.0f };
	g_context->RSSetViewports(1, &viewport);
	g_context->OMSetDepthStencilState(g_reversed ? g_reversed_state : g_normal_state, 0);
	g_context->IASetInputLayout(nullptr);
	g_context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
	g_context->RSSetState(g_rasterizer);
	g_context->VSSetShader(g_depth_vs, nullptr, 0);
	g_context->PSSetShader(nullptr, nullptr, 0);
	ID3D11Buffer *constants = g_constants;
	g_context->VSSetConstantBuffers(0, 1, &constants);
	set_constants(g_reversed ? 0.8f : 0.2f, g_reversed ? -0.6f : 0.6f, nullptr);
}

void render(bool present = true) {
	if (g_resize_pending) {
		g_resize_pending = false;
		release_depth();
		if (g_back_rtv) {
			g_back_rtv->Release();
			g_back_rtv = nullptr;
		}
		if (FAILED(g_swap->ResizeBuffers(1, g_width, g_height, DXGI_FORMAT_R8G8B8A8_UNORM, 0))) return;
		if (!create_back_buffer() || !create_depth()) return;
	}
	if (g_rule_scene) {
		render_rule_scene();
		if (present) g_swap->Present(0, 0);
		return;
	}
	if (g_overlap_scene) {
		render_overlap_scene();
		if (present) g_swap->Present(0, 0);
		return;
	}
	if (g_late_scene) {
		render_late_scene();
		if (present) g_swap->Present(0, 0);
		return;
	}
	if (g_halves_scene) {
		render_halves_scene();
		if (present) g_swap->Present(0, 0);
		return;
	}
	if (g_layer_scene) {
		render_layer_scene();
		if (present) g_swap->Present(0, 0);
		return;
	}

	// Large depth buffer: one slanted plane.
	if (g_engine) g_turn = (g_turn + 1) % kTurns;
	draw_depth_plane(g_engine ? g_turn_dsv[g_turn] : g_large_dsv, g_width * 3 / 4, g_height * 3 / 4);
	g_context->Draw(4, 0);
	if (g_engine) {
		draw_depth_plane(g_hud_dsv, g_width, g_height, false);
		for (int i = 0; i < 3; ++i) g_context->Draw(4, 0);
	}

	// Small depth buffer: more draws, but too small to be the game's main depth buffer.
	draw_depth_plane(g_small_dsv, kSmallDepth, kSmallDepth);
	for (int i = 0; i < 20; ++i) g_context->Draw(4, 0);

	// The window's own colour, to prove the hook left the game's rendering alone.
	g_context->OMSetRenderTargets(1, &g_back_rtv, nullptr);
	D3D11_VIEWPORT viewport = { 0.0f, 0.0f, (float)g_width, (float)g_height, 0.0f, 1.0f };
	g_context->RSSetViewports(1, &viewport);
	g_context->RSSetState(g_rasterizer);
	g_context->VSSetShader(g_color_vs, nullptr, 0);
	g_context->PSSetShader(g_color_ps, nullptr, 0);
	ID3D11Buffer *constants = g_constants;
	g_context->PSSetConstantBuffers(0, 1, &constants);
	set_constants(0.0f, 0.0f, kColor);
	g_context->Draw(4, 0);
	if (present) g_swap->Present(0, 0);
}

std::string read_colour(int px, int py) {
	ID3D11Texture2D *back = nullptr;
	if (FAILED(g_swap->GetBuffer(0, __uuidof(ID3D11Texture2D), (void **)&back)) || !back) return "error";
	D3D11_TEXTURE2D_DESC desc;
	back->GetDesc(&desc);
	D3D11_TEXTURE2D_DESC staging = desc;
	staging.Usage = D3D11_USAGE_STAGING;
	staging.BindFlags = 0;
	staging.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
	staging.MiscFlags = 0;
	ID3D11Texture2D *copy = nullptr;
	if (FAILED(g_device->CreateTexture2D(&staging, nullptr, &copy))) {
		back->Release();
		return "error";
	}
	g_context->CopyResource(copy, back);
	D3D11_MAPPED_SUBRESOURCE mapped = {};
	std::string result = "error";
	if (SUCCEEDED(g_context->Map(copy, 0, D3D11_MAP_READ, 0, &mapped))) {
		px = std::max(0, std::min(px, (int)desc.Width - 1));
		py = std::max(0, std::min(py, (int)desc.Height - 1));
		const uint8_t *pixel = (const uint8_t *)mapped.pData
				+ (size_t)py * mapped.RowPitch + (size_t)px * 4;
		char text[64];
		snprintf(text, sizeof(text), "%u %u %u %u", pixel[0], pixel[1], pixel[2], pixel[3]);
		result = text;
		g_context->Unmap(copy, 0);
	}
	copy->Release();
	back->Release();
	return result;
}

void recreate_depth_format() {
	release_depth();
	create_depth();
}

bool create_second_swap() {
	if (g_second_swap) return true;
	HWND window = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, L"xrcade_depth_test", L"second", WS_POPUP,
			900, 40, 160, 120, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
	if (!window) return false;
	ShowWindow(window, SW_SHOWNOACTIVATE);
	DXGI_SWAP_CHAIN_DESC desc = {};
	g_swap->GetDesc(&desc);
	desc.BufferDesc.Width = 160;
	desc.BufferDesc.Height = 120;
	desc.OutputWindow = window;
	IDXGIFactory *factory = nullptr;
	if (FAILED(g_swap->GetParent(__uuidof(IDXGIFactory), (void **)&factory))) return false;
	HRESULT hr = factory->CreateSwapChain(g_device, &desc, &g_second_swap);
	factory->Release();
	return SUCCEEDED(hr);
}

void handle(std::shared_ptr<Command> command) {
	const std::string &line = command->line;
	if (line == "color") {
		render(false);
		command->response = read_colour(g_width / 2, g_height / 2);
		g_swap->Present(0, 0);
	} else if (line.rfind("pixel ", 0) == 0) {
		int x = 0, y = 0;
		sscanf_s(line.c_str() + 6, "%d %d", &x, &y);
		render(false);
		command->response = read_colour(x, y);
		g_swap->Present(0, 0);
	} else if (line == "second on") {
		g_second = create_second_swap();
		command->response = g_second ? "ok" : "error";
	} else if (line == "second off") {
		g_second = false;
		command->response = "ok";
	} else if (line == "scene layers") {
		g_layer_scene = true;
		g_rule_scene = false;
		g_overlap_scene = false;
		g_late_scene = false;
		g_halves_scene = false;
		command->response = "ok";
	} else if (line == "scene rules") {
		g_layer_scene = false;
		g_rule_scene = true;
		g_overlap_scene = false;
		g_late_scene = false;
		g_halves_scene = false;
		command->response = "ok";
	} else if (line == "scene overlap") {
		g_layer_scene = false;
		g_rule_scene = false;
		g_overlap_scene = true;
		g_late_scene = false;
		g_halves_scene = false;
		command->response = "ok";
	} else if (line == "scene late") {
		g_layer_scene = false;
		g_rule_scene = false;
		g_overlap_scene = false;
		g_late_scene = true;
		g_halves_scene = false;
		command->response = "ok";
	} else if (line == "scene halves") {
		g_layer_scene = false;
		g_rule_scene = false;
		g_overlap_scene = false;
		g_late_scene = false;
		g_halves_scene = true;
		command->response = "ok";
	} else if (line == "late on") {
		g_late_visible = true;
		command->response = "ok";
	} else if (line == "late off") {
		g_late_visible = false;
		command->response = "ok";
	} else if (line == "late split") {
		g_late_background = true;
		command->response = "ok";
	} else if (line == "scene depth") {
		g_layer_scene = false;
		g_rule_scene = false;
		g_overlap_scene = false;
		g_late_scene = false;
		g_halves_scene = false;
		command->response = "ok";
	} else if (line == "pixels") {
		render(false);
		command->response = read_colour(0, 0) + " | " + read_colour(1, 0) + " | " + read_colour(0, 1)
				+ " | " + read_colour(g_width / 2, g_height / 2);
		g_swap->Present(0, 0);
	} else if (line == "clearcolor") {
		float colour[4] = { 200.0f / 255.0f, 60.0f / 255.0f, 30.0f / 255.0f, 1.0f };
		g_context->ClearRenderTargetView(g_back_rtv, colour);
		command->response = read_colour(g_width / 2, g_height / 2);
	} else if (line == "other") {
		command->response = std::to_string(g_other_calls.load());
	} else if (line == "depth normal") {
		g_reversed = false;
		command->response = "ok";
	} else if (line == "depth reversed") {
		g_reversed = true;
		command->response = "ok";
	} else if (line == "engine on" || line == "engine off") {
		g_engine = line == "engine on";
		command->response = "ok";
	} else if (line == "format d24") {
		g_format = DXGI_FORMAT_D24_UNORM_S8_UINT;
		recreate_depth_format();
		command->response = "ok";
	} else if (line == "format d32") {
		g_format = DXGI_FORMAT_D32_FLOAT_S8X24_UINT;
		recreate_depth_format();
		command->response = "ok";
	} else if (line.rfind("resize ", 0) == 0) {
		unsigned width = 0, height = 0;
		sscanf_s(line.c_str() + 7, "%u %u", &width, &height);
		if (width < 64 || height < 64) {
			command->response = "bad";
		} else {
			g_width = width;
			g_height = height;
			g_resize_pending = true;
			command->response = "ok";
		}
	} else if (line.rfind("vtable ", 0) == 0) {
		command->response = patch_present(line == "vtable on") ? "ok" : "failed";
	} else if (line == "quit") {
		command->response = "bye";
		g_done = true;
	} else {
		command->response = "?";
	}
}

} // namespace

int main() {
	SetProcessDPIAware();
	WNDCLASSEXW window_class = { sizeof(window_class) };
	window_class.lpfnWndProc = DefWindowProcW;
	window_class.hInstance = GetModuleHandleW(nullptr);
	window_class.lpszClassName = L"xrcade_depth_test";
	window_class.hCursor = LoadCursorW(nullptr, IDC_ARROW);
	RegisterClassExW(&window_class);
	HWND window = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, window_class.lpszClassName,
			L"xrcade depth test", WS_POPUP, 40, 40, g_width, g_height, nullptr, nullptr,
			window_class.hInstance, nullptr);
	if (!window) return 1;
	ShowWindow(window, SW_SHOWNOACTIVATE);
	if (!init_d3d(window)) return 2;

	std::thread reader([] {
		std::string line;
		while (std::getline(std::cin, line)) {
			auto command = std::make_shared<Command>();
			command->line = line;
			{
				std::lock_guard<std::mutex> lock(g_queue_lock);
				g_commands.push_back(command);
			}
			g_queue_ready.notify_one();
		}
		g_done = true;
	});

	printf("ready\n");
	fflush(stdout);
	LARGE_INTEGER frequency, next;
	QueryPerformanceFrequency(&frequency);
	QueryPerformanceCounter(&next);
	while (!g_done.load()) {
		MSG message;
		while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE)) {
			if (message.message == WM_QUIT) g_done = true;
			TranslateMessage(&message);
			DispatchMessageW(&message);
		}
		std::shared_ptr<Command> command;
		{
			std::lock_guard<std::mutex> lock(g_queue_lock);
			if (!g_commands.empty()) {
				command = g_commands.front();
				g_commands.pop_front();
			}
		}
		if (command) {
			handle(command);
			printf("%s\n", command->response.c_str());
			fflush(stdout);
			if (g_done.load()) break;
		}
		render();
		if (g_second) g_second_swap->Present(0, 0);
		next.QuadPart += frequency.QuadPart / 60;
		LARGE_INTEGER now;
		QueryPerformanceCounter(&now);
		if (now.QuadPart < next.QuadPart) Sleep((DWORD)((next.QuadPart - now.QuadPart) * 1000 / frequency.QuadPart));
	}
	if (reader.joinable()) reader.detach();
	return 0;
}
