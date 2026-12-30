#pragma once

#include "room_sound.h"

#include <atomic>
#include <cstdint>

namespace xrs {

constexpr uint32_t kMaxGames = RS_MAX_GAMES;
constexpr uint32_t kMaxStreams = RS_MAX_STREAMS;
constexpr uint32_t kRingFrames = RS_RING_FRAMES;
constexpr uint32_t kPushFrames = 1u << 20;

struct Vec3 {
	float x = 0.0f;
	float y = 0.0f;
	float z = 0.0f;
};

struct Speaker {
	Vec3 position;
	Vec3 direction;
};

struct Room {
	float size_x = 14.0f;
	float size_y = 3.2f;
	float size_z = 10.0f;
	float wall_damping_x = 0.50f;
	float wall_damping_y = 0.60f;
	float wall_damping_z = 0.85f;
	float reverb_bass_seconds = 0.55f;
	float reverb_treble_seconds = 0.45f;
	float early_gain = 0.75f;
	float late_gain = 0.90f;
	float wet_gain = 0.12f;
	float bass_shelf_gain = 1.40f;
	float bass_shelf_hz = 160.0f;
	float predelay_ms = 6.0f;
};

struct Config {
	Room room;
	Vec3 listener_position{0.0f, 1.6f, 0.0f};
	Vec3 listener_forward{0.0f, 0.0f, -1.0f};
	Vec3 listener_up{0.0f, 1.0f, 0.0f};
	Speaker speakers[kMaxGames][2];
	float game_volume[kMaxGames];
	float master_volume = 1.0f;
	float reach[kMaxGames];
	uint32_t distance_delay = 0;
	uint32_t shared_pid[kMaxGames] = {};
	float delay_ms[kMaxGames];
};

void DefaultConfig(Config &config);
Room PresetRoom(rs_preset preset);
float ReachLevel(float distance, float reach);

struct PushRing {
	std::atomic<float *> data{nullptr};
	std::atomic<uint64_t> written{0};
	std::atomic<uint64_t> read{0};
	std::atomic<uint32_t> rate{48000};
};

struct EngineStatus {
	double wait_ms = 0.0;
	double target_wait_ms = 0.0;
	double output_period_ms = 0.0;
	uint64_t gaps = 0;
	uint64_t frames_rendered = 0;
	float peak = 0.0f;
	uint32_t sample_rate = 48000;
	uint32_t channels = 2;
	uint32_t period_frames = 480;
	uint32_t active_streams = 0;
	uint32_t playing_games = 0;
};

class Engine {
public:
	Engine();
	~Engine();

	void ConfigureOutput(uint32_t sample_rate, uint32_t channels, uint32_t period_frames);
	void Reset();
	void Render(const Config &config, PushRing *push, uint32_t frames, float *interleaved_out);
	EngineStatus Status() const { return status_; }

private:
	struct Impl;
	Impl *impl_;
	EngineStatus status_;
};

} // namespace xrs
