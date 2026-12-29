#pragma once

#include <cstddef>
#include <cstdint>

namespace xrcade {

// Shared memory "Local\xrcade-sound-<pid>" written by the game sound input and read directly
// by the audio thread. Keep the layout in step with Scripts/Sound/RoomSound.cs.
constexpr uint32_t kSoundMagic = 0x444E5358u; // "XSND" in little-endian bytes
constexpr uint32_t kSoundVersion = 1u;
constexpr uint32_t kSoundStreams = 4u;
constexpr uint32_t kSoundRingFrames = 32768u;
constexpr uint32_t kSoundRingChannels = 2u;
constexpr uint32_t kSoundHeaderSize = 24u;
constexpr uint32_t kSoundStreamHeaderSize = 40u;
constexpr uint32_t kSoundStreamSize =
		kSoundStreamHeaderSize + kSoundRingFrames * kSoundRingChannels * sizeof(float);
constexpr uint32_t kSoundBlockSize = kSoundHeaderSize + kSoundStreams * kSoundStreamSize;

enum class SoundStreamState : uint32_t {
	Closed = 0,
	Stopped = 1,
	Running = 2,
};

struct SoundStream {
	volatile uint32_t serial;         // goes up with each new stream in this slot, 0 free
	volatile uint32_t state;          // SoundStreamState
	volatile uint32_t rate;
	volatile uint32_t channels;       // of the game; the ring is always stereo
	volatile uint32_t flags;          // reserved, checked and ignored
	volatile uint32_t padding_frames; // reserved, checked and ignored
	volatile uint64_t written;         // frames ever written, published after the samples
	volatile uint64_t last_write_qpc;  // QueryPerformanceCounter at the last publish
	float ring[kSoundRingFrames * kSoundRingChannels];
};

struct SoundBlock {
	volatile uint32_t magic;
	volatile uint32_t version;
	volatile uint32_t size;
	volatile uint32_t command;
	volatile uint64_t heartbeat_ms;
	SoundStream streams[kSoundStreams];
};

static_assert(offsetof(SoundBlock, streams) == kSoundHeaderSize);
static_assert(offsetof(SoundStream, written) == 24u);
static_assert(offsetof(SoundStream, last_write_qpc) == 32u);
static_assert(offsetof(SoundStream, ring) == kSoundStreamHeaderSize);
static_assert(sizeof(SoundStream) == kSoundStreamSize);
static_assert(sizeof(SoundBlock) == kSoundBlockSize);

} // namespace xrcade
