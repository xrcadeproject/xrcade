// XRCade sound hook: shared memory Local\xrcade-sound-<pid> between the DLL in a game and XRCade.
// The DLL creates the block when it loads and keeps it until the game ends. Scripts/Sound/SoundBlock.cs
// has the same layout. Little endian, natural alignment.
#pragma once

#include <cstddef>
#include <cstdint>

namespace xrcade {

constexpr uint32_t kSoundMagic = 0x444E5358; // "XSND" in little-endian bytes
constexpr uint32_t kSoundVersion = 1;
constexpr uint32_t kMaxSoundStreams = 4;
constexpr uint32_t kRingFrames = 32768;
constexpr uint32_t kHeartbeatFreshMs = 500;
constexpr uint32_t kSilenceRampMs = 5;

constexpr uint32_t kStreamExclusive = 1;
constexpr uint32_t kStreamGuessed = 2;
constexpr uint32_t kStreamSilencedNow = 4;

struct SoundStream {
	uint32_t serial; // 0 free; goes up with each new stream in this place
	volatile uint32_t state; // 0 closed, 1 stopped, 2 running
	uint32_t rate;
	uint32_t channels; // of the game
	uint32_t flags; // kStreamExclusive, kStreamGuessed, kStreamSilencedNow
	uint32_t padding_frames; // frames of the game still waiting in Windows at the last write
	volatile uint64_t written; // frames ever written; published after the samples
	uint64_t last_write_qpc;
	float ring[kRingFrames * 2]; // stereo interleaved float at the stream's rate
};

struct SoundBlock {
	uint32_t magic; // kSoundMagic, written last
	uint32_t version;
	uint32_t size;
	uint32_t command; // 0 play as usual, 1 silent, written by XRCade
	volatile uint64_t heartbeat_ms; // GetTickCount64 written by XRCade
	SoundStream streams[kMaxSoundStreams];
};

static_assert(offsetof(SoundBlock, magic) == 0 && offsetof(SoundBlock, version) == 4
		&& offsetof(SoundBlock, size) == 8 && offsetof(SoundBlock, command) == 12
		&& offsetof(SoundBlock, heartbeat_ms) == 16 && offsetof(SoundBlock, streams) == 24);
static_assert(offsetof(SoundStream, serial) == 0 && offsetof(SoundStream, state) == 4
		&& offsetof(SoundStream, rate) == 8 && offsetof(SoundStream, channels) == 12
		&& offsetof(SoundStream, flags) == 16 && offsetof(SoundStream, padding_frames) == 20
		&& offsetof(SoundStream, written) == 24 && offsetof(SoundStream, last_write_qpc) == 32
		&& offsetof(SoundStream, ring) == 40);
static_assert(sizeof(SoundStream) == 40 + kRingFrames * 2 * sizeof(float));
static_assert(sizeof(SoundBlock) == 24 + kMaxSoundStreams * sizeof(SoundStream));

} // namespace xrcade
