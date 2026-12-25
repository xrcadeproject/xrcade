#include "picture.h"

#include <algorithm>
#include <cstring>

namespace xcam {

namespace {

constexpr uint32_t kNeutral = 0xFF2B2D30, kDark = 0xFF101010;
constexpr ULONGLONG kFirstPictureMs = 1000; // then a neutral picture, so the game never waits for XRCade
constexpr ULONGLONG kSilentMs = 1500; // no heartbeat for this long: XRCade is gone
constexpr float kFadeStep = 0.05f;

uint8_t clamp8(int v) { return (uint8_t)std::clamp(v, 0, 255); }
int red(uint32_t p) { return p >> 16 & 255; }
int green(uint32_t p) { return p >> 8 & 255; }
int blue(uint32_t p) { return p & 255; }
// BT.601, limited range, what cameras send.
uint8_t luma(uint32_t p) { return (uint8_t)(((66 * red(p) + 129 * green(p) + 25 * blue(p) + 128) >> 8) + 16); }
uint8_t chroma_u(int r, int g, int b) { return clamp8(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128); }
uint8_t chroma_v(int r, int g, int b) { return clamp8(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128); }

uint32_t mix(uint32_t from, uint32_t to, uint32_t amount) { // 0 to 256
	uint32_t rb = ((from & 0xFF00FF) * (256 - amount) + (to & 0xFF00FF) * amount) >> 8 & 0xFF00FF;
	uint32_t g = ((from & 0x00FF00) * (256 - amount) + (to & 0x00FF00) * amount) >> 8 & 0x00FF00;
	return 0xFF000000 | rb | g;
}

void convert(const PictureLayout &layout, const uint32_t *source, uint8_t *target) {
	const uint32_t width = layout.width, height = layout.height, stride = row_bytes(layout);
	for (uint32_t y = 0; y < height; ++y) {
		const uint32_t *in = source + (size_t)y * width;
		uint8_t *out = target + (size_t)(layout.top_down ? y : height - 1 - y) * stride;
		switch (layout.format) {
			case PixelFormat::Rgb32:
				memcpy(out, in, width * 4);
				break;
			case PixelFormat::Rgb24:
				for (uint32_t x = 0; x < width; ++x, out += 3) {
					out[0] = (uint8_t)in[x];
					out[1] = (uint8_t)(in[x] >> 8);
					out[2] = (uint8_t)(in[x] >> 16);
				}
				break;
			case PixelFormat::Yuy2:
				out = target + (size_t)y * stride;
				for (uint32_t x = 0; x + 1 < width; x += 2, out += 4) {
					uint32_t a = in[x], b = in[x + 1];
					int r = (red(a) + red(b)) / 2, g = (green(a) + green(b)) / 2, l = (blue(a) + blue(b)) / 2;
					out[0] = luma(a);
					out[1] = chroma_u(r, g, l);
					out[2] = luma(b);
					out[3] = chroma_v(r, g, l);
				}
				break;
			case PixelFormat::Nv12: {
				out = target + (size_t)y * width;
				for (uint32_t x = 0; x < width; ++x) out[x] = luma(in[x]);
				if (y % 2 || y + 1 >= height) break;
				const uint32_t *next = in + width;
				uint8_t *uv = target + (size_t)width * height + (size_t)y / 2 * width;
				for (uint32_t x = 0; x + 1 < width; x += 2) {
					uint32_t p[] = { in[x], in[x + 1], next[x], next[x + 1] };
					int r = 0, g = 0, b = 0;
					for (uint32_t c : p) r += red(c), g += green(c), b += blue(c);
					uv[x] = chroma_u(r / 4, g / 4, b / 4);
					uv[x + 1] = chroma_v(r / 4, g / 4, b / 4);
				}
				break;
			}
		}
	}
}

} // namespace

uint32_t row_bytes(const PictureLayout &layout) {
	switch (layout.format) {
		case PixelFormat::Rgb24: return (layout.width * 3 + 3) & ~3u;
		case PixelFormat::Yuy2: return layout.width * 2;
		case PixelFormat::Nv12: return layout.width;
		default: return layout.width * 4;
	}
}

uint32_t picture_bytes(const PictureLayout &layout) {
	uint32_t bytes = row_bytes(layout) * layout.height;
	return layout.format == PixelFormat::Nv12 ? bytes * 3 / 2 : bytes;
}

void PictureSource::restart() {
	stale_ = g_block->cameras[camera_].newest;
	shown_ = 0;
	started_ = heartbeat_at_ = GetTickCount64();
	heartbeat_ = g_block->cameras[camera_].heartbeat;
	fade_ = 0;
}

bool PictureSource::copy_newest(uint32_t width, uint32_t height) {
	Camera &camera = g_block->cameras[camera_];
	const uint8_t *all = frame_pixels(camera_);
	if (!all) return false;
	const bool mirror = camera.flags & kMirror;
	// A second try is only needed when XRCade overtook this thread by a whole ring.
	for (int attempt = 0; attempt < 3; ++attempt) {
		LONG64 number = camera.newest;
		if (number == 0 || number == stale_ || number == shown_) return false;
		const FrameInfo &slot = camera.frames[number % kFrameSlots];
		if (slot.sequence != number) continue;
		FrameInfo frame = { 0, slot.width, slot.height, slot.stride, slot.flags };
		if (!frame.width || !frame.height || frame.stride < frame.width * 4 || (uint64_t)frame.stride * frame.height > kMaxFrameBytes) return false;
		const uint8_t *pixels = all + (size_t)(number % kFrameSlots) * kMaxFrameBytes;
		pixels_.resize((size_t)width * height);
		const bool same = frame.width == width && frame.height == height;
		for (uint32_t y = 0; y < height; ++y) {
			uint32_t from = same ? y : (uint32_t)((uint64_t)y * frame.height / height);
			if (frame.flags & kBottomUp) from = frame.height - 1 - from;
			auto *in = (const uint32_t *)(pixels + (size_t)from * frame.stride);
			uint32_t *out = pixels_.data() + (size_t)y * width;
			for (uint32_t x = 0; x < width; ++x) {
				uint32_t column = same ? x : (uint32_t)((uint64_t)x * frame.width / width);
				uint32_t p = in[mirror ? frame.width - 1 - column : column];
				if (frame.flags & kRgba) p = (p & 0xFF00FF00) | (p & 0xFF) << 16 | (p >> 16 & 0xFF);
				out[x] = p | 0xFF000000;
			}
		}
		MemoryBarrier();
		if (slot.sequence != number) continue;
		shown_ = number;
		width_ = width;
		height_ = height;
		return true;
	}
	return false;
}

float PictureSource::fade() {
	ULONGLONG now = GetTickCount64();
	LONG64 beat = g_block->cameras[camera_].heartbeat;
	if (beat != heartbeat_) {
		heartbeat_ = beat;
		heartbeat_at_ = now;
	}
	bool gone = !g_block->cameras[camera_].enabled || now - heartbeat_at_ > kSilentMs;
	fade_ = std::clamp(fade_ + (gone ? kFadeStep : -kFadeStep), 0.f, 1.f);
	return fade_;
}

bool PictureSource::draw(const PictureLayout &layout, uint8_t *target) {
	const size_t count = (size_t)layout.width * layout.height;
	if (dark_) {
		pixels_.assign(count, kDark);
		convert(layout, pixels_.data(), target);
		return true;
	}
	copy_newest(layout.width, layout.height);
	if (!shown_ || width_ != layout.width || height_ != layout.height) {
		if (GetTickCount64() - started_ < kFirstPictureMs) return false;
		pixels_.assign(count, kNeutral);
		width_ = layout.width;
		height_ = layout.height;
	}
	auto amount = (uint32_t)(fade() * 256);
	if (!amount) {
		convert(layout, pixels_.data(), target);
		return true;
	}
	faded_.resize(count);
	for (size_t i = 0; i < count; ++i) faded_[i] = mix(pixels_[i], kNeutral, amount);
	convert(layout, faded_.data(), target);
	return true;
}

} // namespace xcam
