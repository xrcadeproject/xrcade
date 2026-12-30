#pragma once
// Shared memory "Local\xrcade-depth-<pid>" between the depth hook in a game and XRCade.
// The DLL creates it when it loads and keeps it until the game ends. Scripts/Depth/DepthBlock.cs has the same layout.
// The pictures go through the GPU Capture protocol (gpu_capture_protocol.h) under the sender name "XrcadeDepth_<pid>":
// R8G8B8A8_UNORM, R is the high, G the middle and B the low byte of a 24-bit nearness, A is always 255.
// The picture is the game's whole depth buffer, reduced by a whole number.
// With DepthRequest::Layers the picture is an atlas instead: layer k is the tile in column k % layer_columns and row
// k / layer_columns, R8G8B8A8 as the game stores it (sRGB values), premultiplied with alpha. Layer 0 is opaque.
// Nearness is 1 at the near plane and 0 at the far plane, whichever way round the game's depth buffer runs.

#include <cstddef>
#include <cstdint>

namespace xrcade {

constexpr uint32_t kDepthMagic = 0x50454458; // "XDEP"
constexpr uint32_t kDepthVersion = 3;
constexpr int kDepthCandidates = 16;
constexpr int kDepthLayers = 16;
constexpr int kDepthRules = 16;
constexpr int kDepthAwakeMs = 2000; // the DLL sleeps when XRCade's heartbeat is older

enum class DepthRequest : uint32_t {
	Depth = 0,            // the depth buffer
	Layers = 1,           // a flat game's picture, taken apart in the order it is drawn
	LayersTwoHalves = 2,  // the same, with each half of the area its own layer stack
};

enum class DepthStatus : uint32_t {
	Sleeping = 0,
	Looking = 1,     // awake, no depth buffer chosen yet
	Sending = 2,
	NotFound = 3,    // drew for two seconds without a usable depth buffer
	Unsupported = 4, // the best one is multisampled or has an unknown format
	Failed = 5,      // a Direct3D call failed, see the log
};

struct DepthCandidate {
	uint32_t width, height;
	uint32_t format; // DXGI_FORMAT
	uint32_t samples;
	float draws_per_frame;
	float clear_depth; // -1 when never cleared
	uint32_t chosen;
	uint32_t reserved;
};

// One rule for the draws of a flat game. Written by XRCade, read by the DLL.
struct DepthRule {
	uint32_t blend; // 0 any, 1 opaque, 2 source alpha 5/6, 3 premultiplied 1/6
	uint32_t min_width, max_width; // texture 0, 0 = no limit
	uint32_t min_height, max_height;
	uint32_t min_count, max_count; // vertex or index count, 0 = no limit
	float min_ratio; // width / height, 0 = none
	uint32_t when; // 0 always, 1 before the start, 2 after the start
	int32_t layer; // -1 = stay in the current layer
	uint32_t starts; // 1 = this draw is the start
};

struct DepthBlock {
	uint32_t magic;
	uint32_t version;
	volatile int64_t heartbeat_ms; // GetTickCount64 of XRCade, 0 = let the DLL sleep. Written by XRCade
	volatile uint32_t request;     // DepthRequest. Written by XRCade
	float area_x, area_y, area_width, area_height; // part of the window to take apart, 0..1. Written by XRCade
	uint32_t layer_limit;          // most layers wanted, 2..16. Written by XRCade
	volatile uint32_t status;      // DepthStatus. Everything from here on is written by the DLL
	uint32_t hook_ready;           // 1 when the functions are hooked
	uint32_t width, height;        // of the pictures sent
	uint32_t source_format;        // DXGI_FORMAT of the game's depth buffer
	uint32_t reversed;             // 1 when the game's own depth is 1 at the near plane
	volatile int64_t frames;       // pictures sent
	volatile uint32_t candidate_count;
	volatile uint32_t cost_ns;     // what the copy takes from the game's render thread per frame, average
	uint32_t layer_count;          // tiles in the picture, layer 0 is the background
	uint32_t layer_columns;
	uint32_t tile_width, tile_height;
	float layer_depth[kDepthLayers]; // 1 is the back, 0 the glass
	DepthCandidate candidates[kDepthCandidates];
	uint32_t rule_count; // rules below, at most kDepthRules
	volatile uint32_t sent_kind; // 0 depth, 1 layers. Written by the DLL
	volatile uint32_t plan_id;   // goes up when draws get other layers than before
	volatile uint32_t rules_active; // 1 while a start was seen in the last 500 ms
	DepthRule rules[kDepthRules]; // written by XRCade
};
static_assert(offsetof(DepthBlock, status) == 40 && offsetof(DepthBlock, frames) == 64 && offsetof(DepthBlock, candidates) == 160);
static_assert(offsetof(DepthBlock, rule_count) == 160 + 32 * kDepthCandidates);
static_assert(offsetof(DepthBlock, rules) == 688);
static_assert(sizeof(DepthRule) == 44);
static_assert(sizeof(DepthBlock) == 688 + sizeof(DepthRule) * kDepthRules);

} // namespace xrcade
