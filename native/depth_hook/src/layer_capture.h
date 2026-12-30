#pragma once
// Takes a flat game's picture apart while the block asks for DepthRequest::Layers. Every entry here
// runs on the render thread only. With DepthRequest::Depth nothing is called at all.

#include "depth_hook.h"

namespace xdh {

struct LayerFrame {
	bool valid = false;
	ID3D11Texture2D *texture = nullptr; // borrowed, valid until the next layer_capture_frame
	UINT width = 0;
	UINT height = 0;
	UINT tile_width = 0;
	UINT tile_height = 0;
	uint32_t layers = 0;
	uint32_t columns = 0;
	float depth[xrcade::kDepthLayers] = {};
};

// Render target 0 of the next draws. Called after OMSetRenderTargets went through.
void layer_capture_note_targets(UINT count, ID3D11RenderTargetView *const *views);

// Directly before a draw's original call: ends the previous run and takes a probe's "before".
// count is the vertex or index count of the draw, for the layer rules.
void layer_capture_before_draw(ID3D11DeviceContext *context, UINT count);

// At Present: ends the last run, advances the plan and hands out the atlas of this frame.
void layer_capture_frame(ID3D11DeviceContext *context, UINT back_width, UINT back_height, LayerFrame *out);

// Frees every texture and forgets the plan. On sleep, on a request change and on a resize.
void layer_capture_release();

// Two players side by side: each half of the area gets its own stack. Off by default.
void layer_capture_set_two_halves(bool on);

} // namespace xdh
