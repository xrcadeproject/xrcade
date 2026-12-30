#include "dsp.h"

#include "sound_block.h"

#include <windows.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>

namespace xrs {
namespace {

constexpr uint32_t kMaxBlock = 256;
constexpr uint32_t kSpeakerDelayCapacity = 131072; // power of two
constexpr uint32_t kFdnDelayCapacity = 32768;      // power of two
constexpr uint32_t kPredelayCapacity = 32768;      // power of two
constexpr uint32_t kEarlyTaps = 12;
constexpr uint32_t kFdnLines = 8;
constexpr float kSmoothSeconds = 0.03f;
constexpr float kRampSeconds = 0.005f;
constexpr float kBacklogSeconds = 0.100f;
constexpr float kMaxSpeedChange = 0.005f;
constexpr double kCursorMarginFrames = 4.0;
constexpr float kMaxItdSeconds = 0.00065f;
constexpr float kSoundSpeed = 343.0f;
constexpr float kLimiterThreshold = 0.891250938f; // -1 dBFS
constexpr double kPi = 3.14159265358979323846;

constexpr float kFdnDelaySeconds[kFdnLines] = {
	0.0233f, 0.0297f, 0.0371f, 0.0411f, 0.0437f, 0.0479f, 0.0533f, 0.0599f,
};

inline float ClampF(float value, float low, float high) {
	return value < low ? low : (value > high ? high : value);
}

inline float SanitizeF(float value) {
	return std::isfinite(value) ? ClampF(value, -16.0f, 16.0f) : 0.0f;
}

inline Vec3 Add(Vec3 a, Vec3 b) {
	return {a.x + b.x, a.y + b.y, a.z + b.z};
}

inline Vec3 Sub(Vec3 a, Vec3 b) {
	return {a.x - b.x, a.y - b.y, a.z - b.z};
}

inline Vec3 Mul(Vec3 a, float s) {
	return {a.x * s, a.y * s, a.z * s};
}

inline float Dot(Vec3 a, Vec3 b) {
	return a.x * b.x + a.y * b.y + a.z * b.z;
}

inline Vec3 Cross(Vec3 a, Vec3 b) {
	return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x};
}

inline float Length(Vec3 v) {
	return std::sqrt(Dot(v, v));
}

inline Vec3 Normalize(Vec3 v, Vec3 fallback) {
	float length = Length(v);
	if (!std::isfinite(length) || length < 1.0e-6f)
		return fallback;
	return Mul(v, 1.0f / length);
}

inline bool Finite(Vec3 v) {
	return std::isfinite(v.x) && std::isfinite(v.y) && std::isfinite(v.z);
}

inline uint64_t LoadAcquire64(const volatile uint64_t *value) {
	uint64_t result = *value;
	std::atomic_thread_fence(std::memory_order_acquire);
	return result;
}

inline float LoadVolatileFloat(const volatile float *value) {
	return *value;
}

inline uint32_t ScaleDelayFrames(float seconds, uint32_t rate, uint32_t capacity) {
	if (!std::isfinite(seconds) || seconds <= 0.0f)
		return 0;
	double frames = static_cast<double>(seconds) * static_cast<double>(rate);
	if (frames >= static_cast<double>(capacity - 4))
		return capacity - 4;
	return static_cast<uint32_t>(frames + 0.5);
}

class DelayLine {
public:
	void Init(uint32_t capacity) {
		capacity_ = capacity;
		if (capacity_ < 2)
			capacity_ = 2;
		mask_ = capacity_ - 1;
		data_.assign(capacity_, 0.0f);
		write_ = 0;
	}

	void Clear() {
		std::fill(data_.begin(), data_.end(), 0.0f);
		write_ = 0;
	}

	inline void Push(float sample) {
		data_[write_] = sample;
		write_ = (write_ + 1) & mask_;
	}

	inline float Read(float delay_samples) const {
		if (delay_samples <= 0.0f)
			return data_[(write_ - 1) & mask_];
		if (delay_samples > static_cast<float>(mask_ - 2))
			delay_samples = static_cast<float>(mask_ - 2);
		float position = static_cast<float>(write_) - 1.0f - delay_samples;
		float base = std::floor(position);
		float fraction = position - base;
		int64_t index = static_cast<int64_t>(base);
		float a = data_[static_cast<uint64_t>(index) & mask_];
		float b = data_[static_cast<uint64_t>(index + 1) & mask_];
		return a + (b - a) * fraction;
	}

private:
	std::vector<float> data_;
	uint32_t capacity_ = 0;
	uint32_t mask_ = 0;
	uint32_t write_ = 0;
};

struct Smoothed {
	float value = 0.0f;
	float target = 0.0f;
	bool initialized = false;

	void SetTarget(float next) {
		target = std::isfinite(next) ? next : 0.0f;
		if (!initialized) {
			value = target;
			initialized = true;
		}
	}

	void Snap(float next) {
		target = std::isfinite(next) ? next : 0.0f;
		value = target;
		initialized = true;
	}

	inline float Next(float alpha) {
		value += (target - value) * alpha;
		return value;
	}
};

struct SpeakerState {
	DelayLine delay;
	float lp_ear[2] = {0.0f, 0.0f};
	float cutoff_coef[2] = {0.0f, 0.0f};
	float cutoff_coef_step[2] = {0.0f, 0.0f};
	Smoothed ear_gain[2];
	Smoothed ear_delay[2];
	Smoothed wet_gain;

	float tap_delay[kEarlyTaps] = {};
	float tap_delay_step[kEarlyTaps] = {};
	float tap_gain_l[kEarlyTaps] = {};
	float tap_gain_l_step[kEarlyTaps] = {};
	float tap_gain_r[kEarlyTaps] = {};
	float tap_gain_r_step[kEarlyTaps] = {};

	void Clear() {
		delay.Clear();
		lp_ear[0] = lp_ear[1] = 0.0f;
		cutoff_coef[0] = cutoff_coef[1] = 0.0f;
		cutoff_coef_step[0] = cutoff_coef_step[1] = 0.0f;
		ear_gain[0] = Smoothed();
		ear_gain[1] = Smoothed();
		ear_delay[0] = Smoothed();
		ear_delay[1] = Smoothed();
		wet_gain = Smoothed();
		std::fill_n(tap_delay, kEarlyTaps, 0.0f);
		std::fill_n(tap_delay_step, kEarlyTaps, 0.0f);
		std::fill_n(tap_gain_l, kEarlyTaps, 0.0f);
		std::fill_n(tap_gain_l_step, kEarlyTaps, 0.0f);
		std::fill_n(tap_gain_r, kEarlyTaps, 0.0f);
		std::fill_n(tap_gain_r_step, kEarlyTaps, 0.0f);
	}
};

struct SourceState {
	uint32_t serial = 0;
	uint32_t rate = 0;
	double cursor = 0.0;
	double ratio = 1.0;
	double extra_target_frames = 0.0;
	double delay_output_frames = 0.0;
	uint64_t last_written = 0;
	double last_change_time = 0.0;
	double waiting_since = 0.0;
	bool started = false;
	bool waiting = false;
	bool paused = false;
	bool in_gap = false;
	bool hold_fresh = false;
	bool has_segment = false;
	uint64_t segment_start = 0;
	bool ramp_active = false;
	bool fade_active = false;
	double ramp_pos = 0.0;
	double ramp_len = 1.0;
	double fade_pos = 0.0;
	double fade_len = 1.0;
	float ramp_from_l = 0.0f;
	float ramp_from_r = 0.0f;
	float fade_from_l = 0.0f;
	float fade_from_r = 0.0f;
	float last_out_l = 0.0f;
	float last_out_r = 0.0f;

	void Clear() {
		*this = SourceState();
	}

	void ClearKeepOutput() {
		float l = last_out_l;
		float r = last_out_r;
		*this = SourceState();
		last_out_l = l;
		last_out_r = r;
	}
};

struct SharedMap {
	HANDLE handle = nullptr;
	const xrcade::SoundBlock *block = nullptr;
	uint32_t desired_pid = 0;
	uint32_t mapped_pid = 0;
	double next_try = 0.0;
};

struct GameState {
	SpeakerState speaker[2];
	Smoothed volume;
	SourceState shared[kMaxStreams];
	SourceState push;
	float early_lp[2] = {0.0f, 0.0f};
	float early_coef = 0.0f;
	float early_coef_step = 0.0f;
	bool room_active = false;
	bool room_target = false;
	double room_tail_seconds = 0.0;
	SharedMap map;
};

struct FdnState {
	DelayLine line[kFdnLines];
	DelayLine predelay;
	float line_delay_samples[kFdnLines] = {};
	float line_delay_seconds[kFdnLines] = {};
	float lp_state[kFdnLines] = {};
	float lp_coef = 0.0f;
	float g_bass[kFdnLines] = {};
	float g_bass_step[kFdnLines] = {};
	float g_treble[kFdnLines] = {};
	float g_treble_step[kFdnLines] = {};
	float predelay_samples = 0.0f;
	float predelay_step = 0.0f;
	float late_gain = 0.0f;
	float late_gain_step = 0.0f;
	float wet_gain = 0.0f;
	float wet_gain_step = 0.0f;
	float shelf_lp[2] = {0.0f, 0.0f};
	float shelf_coef = 0.0f;
	float shelf_gain = 1.0f;
	float shelf_gain_step = 0.0f;
	double tail_hold_seconds = 0.0;
	bool active = false;

	void Clear() {
		for (uint32_t i = 0; i < kFdnLines; ++i) {
			line[i].Clear();
			lp_state[i] = 0.0f;
			g_bass[i] = 0.0f;
			g_bass_step[i] = 0.0f;
			g_treble[i] = 0.0f;
			g_treble_step[i] = 0.0f;
		}
		predelay.Clear();
		lp_coef = 0.0f;
		predelay_samples = 0.0f;
		predelay_step = 0.0f;
		late_gain = 0.0f;
		late_gain_step = 0.0f;
		wet_gain = 0.0f;
		wet_gain_step = 0.0f;
		shelf_lp[0] = shelf_lp[1] = 0.0f;
		shelf_coef = 0.0f;
		shelf_gain = 1.0f;
		shelf_gain_step = 0.0f;
		tail_hold_seconds = 0.0;
		active = false;
	}
};

struct ListenerBasis {
	Vec3 position;
	Vec3 forward;
	Vec3 up;
	Vec3 right;
};

struct ImageCandidate {
	Vec3 position;
	float path = 0.0f;
	float coeff = 0.0f;
};

Vec3 ReflectPoint(Vec3 point, uint32_t wall, const Room &room) {
	float half_x = room.size_x * 0.5f;
	float half_z = room.size_z * 0.5f;
	switch (wall) {
	case 0: return {-2.0f * half_x - point.x, point.y, point.z};
	case 1: return {2.0f * half_x - point.x, point.y, point.z};
	case 2: return {point.x, -point.y, point.z};
	case 3: return {point.x, 2.0f * room.size_y - point.y, point.z};
	case 4: return {point.x, point.y, -2.0f * half_z - point.z};
	default: return {point.x, point.y, 2.0f * half_z - point.z};
	}
}

float WallReflect(uint32_t wall, const Room &room) {
	float damping = (wall == 0 || wall == 1) ? room.wall_damping_x
			: (wall == 2 || wall == 3 ? room.wall_damping_y : room.wall_damping_z);
	damping = ClampF(std::isfinite(damping) ? damping : 0.5f, 0.0f, 0.98f);
	return 1.0f - damping;
}

bool CandidateLess(const ImageCandidate &a, const ImageCandidate &b) {
	return a.path < b.path;
}

float DistanceGain(float distance, float reach) {
	return ReachLevel(distance, reach);
}

} // namespace

float ReachLevel(float distance, float reach) {
	if (!std::isfinite(distance))
		return distance > 0.0f ? 0.0f : 0.0f;
	if (distance <= 1.0f)
		return 1.0f;
	reach = ClampF(std::isfinite(reach) ? reach : RS_REACH_MAX, RS_REACH_MIN, RS_REACH_MAX);
	if (distance >= reach)
		return 0.0f;
	float value = (1.0f / distance - 1.0f / reach) / (1.0f - 1.0f / reach);
	return ClampF(value, 0.0f, 1.0f);
}

Room PresetRoom(rs_preset preset) {
	Room room;
	switch (preset) {
	case RS_PRESET_OFF:
		room.size_x = 14.0f;
		room.size_y = 3.2f;
		room.size_z = 10.0f;
		room.wall_damping_x = 0.60f;
		room.wall_damping_y = 0.70f;
		room.wall_damping_z = 0.90f;
		room.reverb_bass_seconds = 0.20f;
		room.reverb_treble_seconds = 0.20f;
		room.early_gain = 0.0f;
		room.late_gain = 0.0f;
		room.wet_gain = 0.0f;
		room.bass_shelf_gain = 1.0f;
		room.bass_shelf_hz = 160.0f;
		room.predelay_ms = 0.0f;
		break;
	case RS_PRESET_SMALL_ROOM:
		room.size_x = 5.5f;
		room.size_y = 2.5f;
		room.size_z = 4.0f;
		room.wall_damping_x = 0.42f;
		room.wall_damping_y = 0.55f;
		room.wall_damping_z = 0.74f;
		room.reverb_bass_seconds = 0.32f;
		room.reverb_treble_seconds = 0.25f;
		room.early_gain = 0.45f;
		room.late_gain = 0.65f;
		room.wet_gain = 0.22f;
		room.bass_shelf_gain = 1.12f;
		room.bass_shelf_hz = 180.0f;
		room.predelay_ms = 4.0f;
		break;
	case RS_PRESET_LARGE_HALL:
		room.size_x = 30.0f;
		room.size_y = 8.0f;
		room.size_z = 20.0f;
		room.wall_damping_x = 0.22f;
		room.wall_damping_y = 0.28f;
		room.wall_damping_z = 0.52f;
		room.reverb_bass_seconds = 1.50f;
		room.reverb_treble_seconds = 1.30f;
		room.early_gain = 0.55f;
		room.late_gain = 0.95f;
		room.wet_gain = 0.30f;
		room.bass_shelf_gain = 1.15f;
		room.bass_shelf_hz = 150.0f;
		room.predelay_ms = 18.0f;
		break;
	case RS_PRESET_ARCADE:
	default:
		// Arcade: 14 m wide, 3.2 m high, 10 m deep, carpeted, about 0.5 s, warm bass.
		room.size_x = 14.0f;
		room.size_y = 3.2f;
		room.size_z = 10.0f;
		room.wall_damping_x = 0.48f;
		room.wall_damping_y = 0.62f;
		room.wall_damping_z = 0.86f;
		room.reverb_bass_seconds = 0.55f;
		room.reverb_treble_seconds = 0.45f;
		room.early_gain = 0.72f;
		room.late_gain = 0.85f;
		room.wet_gain = 0.105f;
		room.bass_shelf_gain = 1.40f;
		room.bass_shelf_hz = 160.0f;
		room.predelay_ms = 6.0f;
		break;
	}
	return room;
}

void DefaultConfig(Config &config) {
	config = Config();
	config.room = PresetRoom(RS_PRESET_ARCADE);
	for (uint32_t game = 0; game < kMaxGames; ++game) {
		config.speakers[game][0].position = {-0.35f, 1.20f, -2.0f};
		config.speakers[game][0].direction = {0.0f, 0.0f, 1.0f};
		config.speakers[game][1].position = {0.35f, 1.20f, -2.0f};
		config.speakers[game][1].direction = {0.0f, 0.0f, 1.0f};
		config.game_volume[game] = 1.0f;
		config.reach[game] = RS_REACH_MAX;
		config.shared_pid[game] = 0;
		config.delay_ms[game] = 0.0f;
	}
	config.listener_position = {0.0f, 1.6f, 0.0f};
	config.listener_forward = {0.0f, 0.0f, -1.0f};
	config.listener_up = {0.0f, 1.0f, 0.0f};
	config.master_volume = 1.0f;
	config.distance_delay = 0;
}

struct Engine::Impl {
	uint32_t rate = 48000;
	uint32_t channels = 2;
	uint32_t period_frames = 480;
	double sample_alpha = 0.0;
	double clock = 0.0;
	bool params_initialized = false;
	float master_current = 1.0f;
	bool master_initialized = false;
	GameState games[kMaxGames];
	FdnState fdn;

	void Configure(uint32_t new_rate, uint32_t new_channels, uint32_t new_period) {
		rate = std::clamp(new_rate, RS_RATE_MIN, RS_RATE_MAX);
		channels = std::clamp(new_channels, 1u, 64u);
		period_frames = std::clamp(new_period, 16u, rate / 2u);
		sample_alpha = 1.0 - std::exp(-1.0 / (static_cast<double>(rate) * kSmoothSeconds));
		for (auto &game : games) {
			for (auto &speaker : game.speaker)
				speaker.delay.Init(kSpeakerDelayCapacity);
		}
		for (uint32_t i = 0; i < kFdnLines; ++i) {
			fdn.line[i].Init(kFdnDelayCapacity);
			double frames = static_cast<double>(kFdnDelaySeconds[i]) * static_cast<double>(rate);
			fdn.line_delay_samples[i] = static_cast<float>(std::round(frames));
			fdn.line_delay_seconds[i] = static_cast<float>(frames / static_cast<double>(rate));
		}
		fdn.predelay.Init(kPredelayCapacity);
		Reset();
		double crossover = 1.0 - std::exp(-2.0 * kPi * 700.0 / static_cast<double>(rate));
		fdn.lp_coef = static_cast<float>(std::clamp(crossover, 0.0001, 0.9));
	}

	void CloseMaps() {
		for (auto &game : games) {
			if (game.map.block) {
				UnmapViewOfFile(game.map.block);
				game.map.block = nullptr;
			}
			if (game.map.handle) {
				CloseHandle(game.map.handle);
				game.map.handle = nullptr;
			}
			game.map.desired_pid = 0;
			game.map.mapped_pid = 0;
			game.map.next_try = 0.0;
		}
	}

	void Reset() {
		CloseMaps();
		for (auto &game : games) {
			for (auto &speaker : game.speaker)
				speaker.Clear();
			game.volume = Smoothed();
			for (auto &source : game.shared)
				source.Clear();
			game.push.Clear();
			game.early_lp[0] = game.early_lp[1] = 0.0f;
			game.early_coef = game.early_coef_step = 0.0f;
			game.room_active = false;
			game.room_target = false;
			game.room_tail_seconds = 0.0;
		}
		fdn.Clear();
		clock = 0.0;
		params_initialized = false;
		master_current = 1.0f;
		master_initialized = false;
	}

	void SyncMap(uint32_t game_index, const Config &config) {
		SharedMap &map = games[game_index].map;
		uint32_t wanted = config.shared_pid[game_index];
		if (wanted != map.desired_pid) {
			if (map.block) {
				UnmapViewOfFile(map.block);
				map.block = nullptr;
			}
			if (map.handle) {
				CloseHandle(map.handle);
				map.handle = nullptr;
			}
			map.desired_pid = wanted;
			map.mapped_pid = 0;
			map.next_try = 0.0;
		}
		if (wanted == 0 || map.block != nullptr || clock < map.next_try)
			return;
		map.next_try = clock + 0.25;
		wchar_t name[64];
		swprintf_s(name, L"Local\\xrcade-sound-%u", wanted);
		HANDLE handle = OpenFileMappingW(FILE_MAP_READ, FALSE, name);
		if (!handle)
			return;
		const void *view = MapViewOfFile(handle, FILE_MAP_READ, 0, 0, xrcade::kSoundBlockSize);
		if (!view) {
			CloseHandle(handle);
			return;
		}
		map.handle = handle;
		map.block = static_cast<const xrcade::SoundBlock *>(view);
		map.mapped_pid = wanted;
	}

	bool SharedHeaderValid(const SharedMap &map) const {
		if (!map.block)
			return false;
		uint32_t magic = map.block->magic;
		if (magic != xrcade::kSoundMagic)
			return false;
		std::atomic_thread_fence(std::memory_order_acquire);
		uint32_t version = map.block->version;
		uint32_t size = map.block->size;
		return version == xrcade::kSoundVersion && size >= xrcade::kSoundBlockSize;
	}

	void StartFade(SourceState &state) {
		if (!state.fade_active) {
			state.fade_active = true;
			state.fade_pos = 0.0;
			state.fade_len = std::max(1.0, static_cast<double>(rate) * kRampSeconds);
			state.fade_from_l = state.last_out_l;
			state.fade_from_r = state.last_out_r;
		}
	}

	void StartRamp(SourceState &state, float from_l, float from_r) {
		state.ramp_active = true;
		state.ramp_pos = 0.0;
		state.ramp_len = std::max(1.0, static_cast<double>(rate) * kRampSeconds);
		state.ramp_from_l = from_l;
		state.ramp_from_r = from_r;
		state.fade_active = false;
	}

	void RenderInactive(SourceState &state, uint32_t frames, float *out_l, float *out_r) {
		if (!state.started && !state.fade_active)
			return;
		if (!state.fade_active)
			StartFade(state);
		for (uint32_t i = 0; i < frames; ++i) {
			if (state.fade_active) {
				state.fade_pos += 1.0;
				double remain = 1.0 - state.fade_pos / state.fade_len;
				if (remain <= 0.0) {
					state.fade_active = false;
					state.last_out_l = state.last_out_r = 0.0f;
				} else {
					float f = static_cast<float>(remain);
					out_l[i] += state.fade_from_l * f;
					out_r[i] += state.fade_from_r * f;
				}
			}
		}
		if (!state.fade_active) {
			state.started = false;
			state.waiting = false;
			state.paused = false;
			state.in_gap = false;
			state.hold_fresh = false;
			state.has_segment = false;
			state.ramp_active = false;
			state.last_out_l = state.last_out_r = 0.0f;
		}
	}

	uint64_t SharedWritten(const volatile uint64_t *written) const {
		return LoadAcquire64(written);
	}

	uint64_t PushWritten(const PushRing *push) const {
		return push ? push->written.load(std::memory_order_acquire) : 0;
	}

	void ReadRingFrame(bool is_push, const float *push_ring, const volatile float *shared_ring,
			uint32_t ring_frames, uint64_t index, float &left, float &right) const {
		uint64_t slot = (index & static_cast<uint64_t>(ring_frames - 1)) * 2u;
		if (is_push) {
			left = push_ring[slot];
			right = push_ring[slot + 1];
		} else {
			left = LoadVolatileFloat(shared_ring + slot);
			right = LoadVolatileFloat(shared_ring + slot + 1);
		}
	}

	void JumpNewest(SourceState &state, uint64_t written, uint32_t source_rate, uint32_t output_period,
			uint64_t minimum_cursor = 0) {
		double target = (2.0 * static_cast<double>(output_period) + state.extra_target_frames +
				state.delay_output_frames) *
				static_cast<double>(source_rate) / static_cast<double>(rate);
		double cursor = static_cast<double>(written) - target - kCursorMarginFrames;
		if (cursor < static_cast<double>(minimum_cursor))
			cursor = static_cast<double>(minimum_cursor);
		if (cursor < 0.0)
			state.cursor = 0.0;
		else
			state.cursor = cursor;
		state.ratio = static_cast<double>(source_rate) / static_cast<double>(rate);
		state.in_gap = false;
		state.paused = false;
		state.hold_fresh = false;
		state.has_segment = false;
		state.waiting = false;
		state.last_written = written;
		StartRamp(state, state.last_out_l, state.last_out_r);
	}

	void RenderSource(SourceState &state, bool is_push, PushRing *push, const float *push_ring,
			const volatile float *shared_ring, uint32_t ring_frames, uint32_t source_rate,
			const volatile uint64_t *shared_written, uint32_t frames, float *out_l, float *out_r,
			double now_start, double &max_wait_ms, double &max_target_ms, bool &active,
			uint64_t &gaps, double delay_output_frames) {
		if (source_rate < RS_RATE_MIN || source_rate > RS_RATE_MAX)
			return;
		const bool data_ring_ready = is_push ? (push_ring != nullptr) : (shared_ring != nullptr);
		if (!data_ring_ready)
			return;

		auto get_written = [&]() -> uint64_t {
			return is_push ? PushWritten(push) : SharedWritten(shared_written);
		};

		if (state.rate != source_rate) {
			uint32_t keep_serial = state.serial;
			uint64_t keep_written = state.started ? state.last_written : 0;
			state.ClearKeepOutput();
			state.serial = keep_serial;
			state.rate = source_rate;
			state.last_written = keep_written;
			state.ratio = static_cast<double>(source_rate) / static_cast<double>(rate);
		}

		const double base_ratio = static_cast<double>(source_rate) / static_cast<double>(rate);
		const double block_alpha = 1.0 - std::exp(-static_cast<double>(frames) /
				(static_cast<double>(rate) * kSmoothSeconds));
		const double sample_step_now = 1.0 / static_cast<double>(rate);
		uint64_t written = get_written();
		if (std::fabs(state.delay_output_frames - delay_output_frames) > 1.0e-6) {
			if (state.started) {
				double delta_source = (delay_output_frames - state.delay_output_frames) * base_ratio;
				double oldest = is_push
						? static_cast<double>(push->read.load(std::memory_order_acquire))
						: (written > ring_frames + 16u
								? static_cast<double>(written - ring_frames + 16u) : 0.0);
				double next = state.cursor - delta_source;
				if (next < oldest)
					next = oldest;
				if (next < 0.0)
					next = 0.0;
				if (written > 0u && next < static_cast<double>(written)) {
					state.cursor = next;
					StartRamp(state, state.last_out_l, state.last_out_r);
				}
			}
			state.delay_output_frames = delay_output_frames;
		}

		if (!state.started) {
			if (written == 0)
				return;
			state.hold_fresh = false;
			state.has_segment = false;
			if (is_push) {
				double start = static_cast<double>(push->read.load(std::memory_order_relaxed));
				if (start > static_cast<double>(written))
					start = static_cast<double>(written);
				double delay_source = state.delay_output_frames * base_ratio;
				if (static_cast<double>(written) - start < delay_source + kCursorMarginFrames)
					return;
				state.started = true;
				state.ratio = base_ratio;
				state.last_written = written;
				state.last_change_time = now_start;
				if (static_cast<double>(written) - start >
						static_cast<double>(source_rate) * kBacklogSeconds + delay_source) {
					JumpNewest(state, written, source_rate, period_frames);
				} else {
					state.cursor = start;
					StartRamp(state, state.last_out_l, state.last_out_r);
				}
			} else {
				double target = (2.0 * static_cast<double>(period_frames) + state.delay_output_frames) *
						base_ratio;
				if (static_cast<double>(written) >= target + kCursorMarginFrames) {
					state.cursor = static_cast<double>(written) - target - kCursorMarginFrames;
					state.started = true;
					state.waiting = false;
					state.ratio = base_ratio;
					state.last_written = written;
					state.last_change_time = now_start;
					StartRamp(state, state.last_out_l, state.last_out_r);
				} else {
					if (!state.waiting) {
						state.waiting = true;
						state.waiting_since = now_start;
					}
					state.last_written = written;
					state.last_change_time = now_start;
					double wait_limit = std::max(0.050,
							(2.0 * static_cast<double>(period_frames) +
								state.delay_output_frames) / static_cast<double>(rate) + 0.010);
					if (now_start - state.waiting_since < wait_limit || written < 3)
						return;
					state.cursor = 0.0;
					state.started = true;
					state.waiting = false;
					state.ratio = base_ratio;
					StartRamp(state, state.last_out_l, state.last_out_r);
				}
			}
		}

		if (!is_push) {
			state.extra_target_frames *= std::exp(-static_cast<double>(frames) /
					(static_cast<double>(rate) * 5.0));
			if (state.extra_target_frames < 0.001)
				state.extra_target_frames = 0.0;
			double target_out = 2.0 * static_cast<double>(period_frames) + state.extra_target_frames +
					state.delay_output_frames;
			double target_frames_source = target_out * base_ratio;
			double backlog = written > static_cast<uint64_t>(state.cursor)
					? static_cast<double>(written) - state.cursor : 0.0;
			double error = (backlog - target_frames_source) / std::max(target_frames_source, 1.0);
			double speed = 1.0 + std::clamp(0.05 * error,
					-static_cast<double>(kMaxSpeedChange), static_cast<double>(kMaxSpeedChange));
			double desired_ratio = base_ratio * speed;
			desired_ratio = std::clamp(desired_ratio, base_ratio * (1.0 - kMaxSpeedChange),
					base_ratio * (1.0 + kMaxSpeedChange));
			state.ratio += (desired_ratio - state.ratio) * block_alpha;
			state.ratio = std::clamp(state.ratio, base_ratio * (1.0 - kMaxSpeedChange),
					base_ratio * (1.0 + kMaxSpeedChange));
		} else {
			state.ratio = base_ratio;
		}

		for (uint32_t i = 0; i < frames; ++i) {
			double now = now_start + static_cast<double>(i) * sample_step_now;
			uint64_t latest = get_written();
			if (latest < state.last_written) {
				written = latest;
				state.started = false;
				state.waiting = false;
				state.last_written = latest;
				break;
			}
			if (latest != state.last_written) {
				uint64_t previous_written = state.last_written;
				written = latest;
				state.last_written = latest;
				state.last_change_time = now;
				double backlog = latest > static_cast<uint64_t>(state.cursor)
						? static_cast<double>(latest) - state.cursor : 0.0;
				bool paused_jump = state.paused;
				bool jump = paused_jump ||
						backlog > static_cast<double>(source_rate) * kBacklogSeconds +
							state.delay_output_frames * base_ratio ||
						backlog > static_cast<double>(ring_frames - 16u);
				if (jump) {
					if (paused_jump) {
						uint64_t fresh_start = state.has_segment ? state.segment_start : previous_written;
						state.extra_target_frames = 0.0;
						double target_source = (2.0 * static_cast<double>(period_frames) +
								state.delay_output_frames) * base_ratio + kCursorMarginFrames;
						if (static_cast<double>(latest) >= static_cast<double>(fresh_start) + target_source) {
							JumpNewest(state, latest, source_rate, period_frames, fresh_start);
						} else {
							state.segment_start = fresh_start;
							state.has_segment = true;
							state.paused = true;
							state.in_gap = true;
							state.hold_fresh = true;
							if (!state.fade_active &&
									(state.last_out_l != 0.0f || state.last_out_r != 0.0f))
								StartFade(state);
						}
					} else {
						JumpNewest(state, latest, source_rate, period_frames);
					}
				}
			}

			double current_backlog = written > static_cast<uint64_t>(state.cursor)
					? static_cast<double>(written) - state.cursor : 0.0;
			if (!state.paused && state.started && (now - state.last_change_time) > kBacklogSeconds &&
					current_backlog < static_cast<double>(source_rate) * kBacklogSeconds) {
				state.paused = true;
				state.segment_start = state.last_written;
				state.has_segment = true;
			}

			if (state.paused && is_push) {
				// A network push that paused is resumed by the next write; keep waiting.
			}

			if (state.hold_fresh) {
				if (state.fade_active) {
					state.fade_pos += 1.0;
					double remain = 1.0 - state.fade_pos / state.fade_len;
					if (remain <= 0.0) {
						state.fade_active = false;
						state.last_out_l = state.last_out_r = 0.0f;
					} else {
						float fade = static_cast<float>(remain);
						out_l[i] += state.fade_from_l * fade;
						out_r[i] += state.fade_from_r * fade;
					}
				}
				continue;
			}

			double floor_cursor = std::floor(state.cursor);
			uint64_t base_index = floor_cursor > 0.0 ? static_cast<uint64_t>(floor_cursor) : 0u;
			bool can_linear = static_cast<double>(written) >= static_cast<double>(base_index + 2u);
			bool can_cubic = base_index >= 1u &&
					static_cast<double>(written) >= static_cast<double>(base_index + 3u);

			if (!can_linear) {
				if (!state.in_gap && state.started) {
					state.in_gap = true;
					++gaps;
					if (!is_push)
						state.extra_target_frames = std::min(
								state.extra_target_frames + static_cast<double>(period_frames),
								8.0 * static_cast<double>(period_frames));
					StartFade(state);
				}
				if (state.fade_active) {
					state.fade_pos += 1.0;
					double remain = 1.0 - state.fade_pos / state.fade_len;
					if (remain <= 0.0) {
						state.fade_active = false;
						state.last_out_l = state.last_out_r = 0.0f;
					} else {
						float f = static_cast<float>(remain);
						out_l[i] += state.fade_from_l * f;
						out_r[i] += state.fade_from_r * f;
					}
				}
				continue;
			}

			float sample_l = 0.0f;
			float sample_r = 0.0f;
			if (can_cubic) {
				float p0l, p0r, p1l, p1r, p2l, p2r, p3l, p3r;
				ReadRingFrame(is_push, push_ring, shared_ring, ring_frames, base_index - 1u, p0l, p0r);
				ReadRingFrame(is_push, push_ring, shared_ring, ring_frames, base_index, p1l, p1r);
				ReadRingFrame(is_push, push_ring, shared_ring, ring_frames, base_index + 1u, p2l, p2r);
				ReadRingFrame(is_push, push_ring, shared_ring, ring_frames, base_index + 2u, p3l, p3r);
				float t = static_cast<float>(state.cursor - floor_cursor);
				float t2 = t * t;
				float t3 = t2 * t;
				float w0 = -0.5f * t + t2 - 0.5f * t3;
				float w1 = 1.0f - 2.5f * t2 + 1.5f * t3;
				float w2 = 0.5f * t + 2.0f * t2 - 1.5f * t3;
				float w3 = -0.5f * t2 + 0.5f * t3;
				sample_l = w0 * p0l + w1 * p1l + w2 * p2l + w3 * p3l;
				sample_r = w0 * p0r + w1 * p1r + w2 * p2r + w3 * p3r;
			} else {
				float p1l, p1r, p2l, p2r;
				ReadRingFrame(is_push, push_ring, shared_ring, ring_frames, base_index, p1l, p1r);
				ReadRingFrame(is_push, push_ring, shared_ring, ring_frames, base_index + 1u, p2l, p2r);
				float t = static_cast<float>(state.cursor - floor_cursor);
				sample_l = p1l + (p2l - p1l) * t;
				sample_r = p1r + (p2r - p1r) * t;
			}
			sample_l = SanitizeF(sample_l);
			sample_r = SanitizeF(sample_r);

			if (state.fade_active) {
				state.fade_pos += 1.0;
				double remain = 1.0 - state.fade_pos / state.fade_len;
				if (remain <= 0.0) {
					state.fade_active = false;
					state.ramp_from_l = 0.0f;
					state.ramp_from_r = 0.0f;
				} else {
					float f = static_cast<float>(remain);
					state.ramp_from_l = state.fade_from_l * f;
					state.ramp_from_r = state.fade_from_r * f;
				}
				StartRamp(state, state.ramp_from_l, state.ramp_from_r);
			} else if (state.in_gap) {
				state.in_gap = false;
				StartRamp(state, state.last_out_l, state.last_out_r);
			}

			float out_sample_l = sample_l;
			float out_sample_r = sample_r;
			if (state.ramp_active) {
				double progress = (state.ramp_pos + 1.0) / state.ramp_len;
				if (progress > 1.0)
					progress = 1.0;
				float p = static_cast<float>(progress);
				out_sample_l = state.ramp_from_l + (sample_l - state.ramp_from_l) * p;
				out_sample_r = state.ramp_from_r + (sample_r - state.ramp_from_r) * p;
				state.ramp_pos += 1.0;
				if (state.ramp_pos >= state.ramp_len)
					state.ramp_active = false;
			}
			out_l[i] += out_sample_l;
			out_r[i] += out_sample_r;
			state.last_out_l = out_sample_l;
			state.last_out_r = out_sample_r;
			state.cursor += state.ratio;
		}
		active = state.started && written > 0;

		if (is_push) {
			uint64_t consumed = state.cursor > 0.0 ? static_cast<uint64_t>(std::floor(state.cursor)) : 0u;
			push->read.store(consumed, std::memory_order_release);
		}

		if (state.started && !state.waiting) {
			uint64_t latest = get_written();
			double backlog = latest > static_cast<uint64_t>(state.cursor)
					? static_cast<double>(latest) - state.cursor : 0.0;
			double wait_ms = backlog / static_cast<double>(source_rate) * 1000.0;
			if (wait_ms > max_wait_ms)
				max_wait_ms = wait_ms;
			if (!is_push) {
				double target_ms = (2.0 * static_cast<double>(period_frames) + state.extra_target_frames +
						state.delay_output_frames) /
						static_cast<double>(rate) * 1000.0;
				if (target_ms > max_target_ms)
					max_target_ms = target_ms;
			}
		}
	}

	void UpdateSpatialTargets(uint32_t game_index, const Config &config, const ListenerBasis &basis,
			uint32_t frames, double block_alpha, bool snap) {
		GameState &game = games[game_index];
		const Room room = config.room;
		float damping_x = ClampF(std::isfinite(room.wall_damping_x) ? room.wall_damping_x : 0.5f, 0.0f, 0.98f);
		float damping_y = ClampF(std::isfinite(room.wall_damping_y) ? room.wall_damping_y : 0.5f, 0.0f, 0.98f);
		float damping_z = ClampF(std::isfinite(room.wall_damping_z) ? room.wall_damping_z : 0.5f, 0.0f, 0.98f);
		float damping_avg = (damping_x + damping_y + damping_z) / 3.0f;
		float early_cutoff = 18000.0f * std::exp(-3.0f * damping_avg);
		early_cutoff = std::clamp(early_cutoff, 500.0f, static_cast<float>(rate) * 0.45f);
		float early_target_coef = static_cast<float>(1.0 - std::exp(-2.0 * kPi *
				static_cast<double>(early_cutoff) / static_cast<double>(rate)));
		if (snap) {
			game.early_coef = early_target_coef;
			game.early_coef_step = 0.0f;
		} else {
			float end = game.early_coef + (early_target_coef - game.early_coef) *
					static_cast<float>(block_alpha);
			game.early_coef_step = frames > 0 ? (end - game.early_coef) / static_cast<float>(frames) : 0.0f;
		}

		bool room_target = room.wet_gain > 1.0e-7f &&
				(room.early_gain > 1.0e-7f || room.late_gain > 1.0e-7f);
		game.room_target = room_target;

		for (uint32_t sp = 0; sp < 2; ++sp) {
			SpeakerState &speaker = game.speaker[sp];
			Vec3 position = config.speakers[game_index][sp].position;
			if (!Finite(position))
				position = {0.0f, 0.0f, 0.0f};
			Vec3 diff = Sub(position, basis.position);
			float distance = Length(diff);
			Vec3 direction = Normalize(diff, basis.forward);
			float reach = ClampF(std::isfinite(config.reach[game_index]) ? config.reach[game_index]
					: RS_REACH_MAX, RS_REACH_MIN, RS_REACH_MAX);
			float level = DistanceGain(distance, reach);
			Vec3 speaker_facing = Normalize(config.speakers[game_index][sp].direction,
					{0.0f, 0.0f, 1.0f});
			float facing = ClampF(Dot(Mul(direction, -1.0f), speaker_facing), 0.0f, 1.0f);
			float directivity = 0.65f + 0.35f * facing;

			float frontness = ClampF(Dot(direction, basis.forward), -1.0f, 1.0f);
			float lateral = ClampF(Dot(direction, basis.right), -1.0f, 1.0f);
			float rear = ClampF(0.5f * (1.0f - frontness), 0.0f, 1.0f);
			float itd_seconds = lateral * kMaxItdSeconds;
			float base_delay_seconds = config.distance_delay ? distance / kSoundSpeed : 0.0f;
			float delay_l = static_cast<float>(ScaleDelayFrames(
					base_delay_seconds + std::max(itd_seconds, 0.0f), rate, kSpeakerDelayCapacity));
			float delay_r = static_cast<float>(ScaleDelayFrames(
					base_delay_seconds + std::max(-itd_seconds, 0.0f), rate, kSpeakerDelayCapacity));
			float air_cutoff = 18000.0f / (1.0f + 0.12f * distance);
			float max_cutoff = static_cast<float>(rate) * 0.45f;
			float rear_treble = 1.0f - 0.55f * rear;
			float speaker_treble = 0.72f + 0.28f * facing;
			float dry_base = level * directivity * (1.0f - 0.14f * rear);
			float sqrt_level = std::sqrt(std::max(level, 0.0f)) * directivity;
			speaker.wet_gain.SetTarget(room_target ? sqrt_level : 0.0f);
			for (uint32_t ear = 0; ear < 2; ++ear) {
				float sign = ear == 0 ? -1.0f : 1.0f;
				float contra = ClampF(-lateral * sign, 0.0f, 1.0f);
				float shadow_cutoff = 18000.0f * (1.0f - 0.72f * contra);
				float cutoff = std::min(air_cutoff, std::min(20000.0f * rear_treble * speaker_treble,
						shadow_cutoff));
				cutoff = ClampF(cutoff, 600.0f, max_cutoff);
				float gain = dry_base * (1.0f - 0.28f * contra);
				speaker.ear_gain[ear].SetTarget(gain);
				speaker.ear_delay[ear].SetTarget(ear == 0 ? delay_l : delay_r);
				float target_coef = static_cast<float>(1.0 - std::exp(-2.0 * kPi *
						static_cast<double>(cutoff) / static_cast<double>(rate)));
				if (snap) {
					speaker.cutoff_coef[ear] = target_coef;
					speaker.cutoff_coef_step[ear] = 0.0f;
				} else {
					float end = speaker.cutoff_coef[ear] +
							(target_coef - speaker.cutoff_coef[ear]) * static_cast<float>(block_alpha);
					speaker.cutoff_coef_step[ear] = frames > 0
							? (end - speaker.cutoff_coef[ear]) / static_cast<float>(frames) : 0.0f;
				}
			}

			float target_delay[kEarlyTaps] = {};
			float target_gain_l[kEarlyTaps] = {};
			float target_gain_r[kEarlyTaps] = {};
			if (room_target && level > 0.0f) {
				ImageCandidate first[6];
				ImageCandidate second[21];
				uint32_t first_count = 0;
				uint32_t second_count = 0;
				for (uint32_t wall = 0; wall < 6; ++wall) {
					ImageCandidate c;
					c.position = ReflectPoint(position, wall, room);
					c.path = Length(Sub(basis.position, c.position));
					c.coeff = WallReflect(wall, room);
					first[first_count++] = c;
				}
			for (uint32_t a = 0; a < 6; ++a) {
				for (uint32_t b = a + 1; b < 6; ++b) {
						ImageCandidate c;
						c.position = ReflectPoint(ReflectPoint(position, a, room), b, room);
						c.path = Length(Sub(basis.position, c.position));
						c.coeff = WallReflect(a, room) * WallReflect(b, room);
						if (second_count < 21)
							second[second_count++] = c;
					}
				}
				std::sort(first, first + first_count, CandidateLess);
				std::sort(second, second + second_count, CandidateLess);
				uint32_t tap_index = 0;
				auto add_tap = [&](const ImageCandidate &c) {
					if (tap_index >= kEarlyTaps)
						return;
					Vec3 image_direction = Normalize(Sub(c.position, basis.position), basis.forward);
					float image_lateral = ClampF(Dot(image_direction, basis.right), -1.0f, 1.0f);
					float image_front = ClampF(Dot(image_direction, basis.forward), -1.0f, 1.0f);
					float image_rear = ClampF(0.5f * (1.0f - image_front), 0.0f, 1.0f);
					float pan = ClampF(image_lateral, -0.9f, 0.9f);
					float pan_l = std::sqrt((1.0f - pan) * 0.5f);
					float pan_r = std::sqrt((1.0f + pan) * 0.5f);
					float path_gain = c.coeff / (1.0f + 0.05f * c.path);
					float gain = sqrt_level * room.early_gain * path_gain * (1.0f - 0.25f * image_rear);
					float relative = std::max(0.0f, c.path - distance) / kSoundSpeed;
					float delay_samples = (base_delay_seconds + relative) * static_cast<float>(rate);
					target_delay[tap_index] = ClampF(delay_samples, 0.0f,
							static_cast<float>(kSpeakerDelayCapacity - 8));
					target_gain_l[tap_index] = gain * pan_l;
					target_gain_r[tap_index] = gain * pan_r;
					++tap_index;
				};
				for (uint32_t i = 0; i < first_count; ++i)
					add_tap(first[i]);
				for (uint32_t i = 0; i < second_count && tap_index < kEarlyTaps; ++i)
					add_tap(second[i]);
			}

			for (uint32_t t = 0; t < kEarlyTaps; ++t) {
				if (snap) {
					speaker.tap_delay[t] = target_delay[t];
					speaker.tap_gain_l[t] = target_gain_l[t];
					speaker.tap_gain_r[t] = target_gain_r[t];
					speaker.tap_delay_step[t] = 0.0f;
					speaker.tap_gain_l_step[t] = 0.0f;
					speaker.tap_gain_r_step[t] = 0.0f;
				} else {
					float a = static_cast<float>(block_alpha);
					float end_delay = speaker.tap_delay[t] + (target_delay[t] - speaker.tap_delay[t]) * a;
					float end_l = speaker.tap_gain_l[t] + (target_gain_l[t] - speaker.tap_gain_l[t]) * a;
					float end_r = speaker.tap_gain_r[t] + (target_gain_r[t] - speaker.tap_gain_r[t]) * a;
					float inv = frames > 0 ? 1.0f / static_cast<float>(frames) : 0.0f;
					speaker.tap_delay_step[t] = (end_delay - speaker.tap_delay[t]) * inv;
					speaker.tap_gain_l_step[t] = (end_l - speaker.tap_gain_l[t]) * inv;
					speaker.tap_gain_r_step[t] = (end_r - speaker.tap_gain_r[t]) * inv;
				}
			}
		}
	}

	void UpdateFdnTargets(const Config &config, uint32_t frames, double block_alpha, bool snap) {
		const Room &room = config.room;
		float t60_bass = ClampF(std::isfinite(room.reverb_bass_seconds) ? room.reverb_bass_seconds : 0.5f,
				0.05f, 10.0f);
		float t60_treble = ClampF(std::isfinite(room.reverb_treble_seconds) ? room.reverb_treble_seconds : 0.5f,
				0.05f, 10.0f);
		float target_wet = ClampF(std::isfinite(room.wet_gain) ? room.wet_gain : 0.0f, 0.0f, 2.0f);
		float target_late = ClampF(std::isfinite(room.late_gain) ? room.late_gain : 0.0f, 0.0f, 2.0f);
		float predelay_ms = ClampF(std::isfinite(room.predelay_ms) ? room.predelay_ms : 0.0f, 0.0f, 80.0f);
		float target_predelay = predelay_ms * 0.001f * static_cast<float>(rate);
		target_predelay = ClampF(target_predelay, 0.0f, static_cast<float>(kPredelayCapacity - 8));
		float target_shelf_gain = ClampF(std::isfinite(room.bass_shelf_gain) ? room.bass_shelf_gain : 1.0f,
				0.1f, 4.0f);
		float target_shelf_hz = ClampF(std::isfinite(room.bass_shelf_hz) ? room.bass_shelf_hz : 160.0f,
				30.0f, 4000.0f);

		bool fdn_target = target_wet > 1.0e-7f && target_late > 1.0e-7f;
		float a = static_cast<float>(block_alpha);
		auto ramp_to = [&](float &current, float target, float &step) {
			if (snap) {
				current = target;
				step = 0.0f;
			} else {
				float end = current + (target - current) * a;
				step = frames > 0 ? (end - current) / static_cast<float>(frames) : 0.0f;
			}
		};
		ramp_to(fdn.wet_gain, target_wet, fdn.wet_gain_step);
		ramp_to(fdn.late_gain, target_late, fdn.late_gain_step);
		ramp_to(fdn.predelay_samples, target_predelay, fdn.predelay_step);
		ramp_to(fdn.shelf_gain, target_shelf_gain, fdn.shelf_gain_step);
		float shelf_hz;
		if (snap) {
			shelf_hz = target_shelf_hz;
			fdn.shelf_coef = static_cast<float>(1.0 - std::exp(-2.0 * kPi *
					static_cast<double>(target_shelf_hz) / static_cast<double>(rate)));
		} else {
			float current_hz = fdn.shelf_coef > 0.0f
					? static_cast<float>(-std::log(1.0 - static_cast<double>(fdn.shelf_coef)) *
							static_cast<double>(rate) / (2.0 * kPi)) : target_shelf_hz;
			shelf_hz = current_hz + (target_shelf_hz - current_hz) * a;
			fdn.shelf_coef = static_cast<float>(1.0 - std::exp(-2.0 * kPi *
					static_cast<double>(shelf_hz) / static_cast<double>(rate)));
		}
		fdn.shelf_coef = ClampF(fdn.shelf_coef, 0.0001f, 0.9f);

		for (uint32_t i = 0; i < kFdnLines; ++i) {
			float bass = static_cast<float>(std::pow(10.0, -3.0 * static_cast<double>(fdn.line_delay_seconds[i]) /
					static_cast<double>(t60_bass)));
			float treble = static_cast<float>(std::pow(10.0, -3.0 * static_cast<double>(fdn.line_delay_seconds[i]) /
					static_cast<double>(t60_treble)));
			bass = ClampF(bass, 0.0f, 0.995f);
			treble = ClampF(treble, 0.0f, 0.995f);
			ramp_to(fdn.g_bass[i], bass, fdn.g_bass_step[i]);
			ramp_to(fdn.g_treble[i], treble, fdn.g_treble_step[i]);
		}
		if (fdn_target) {
			fdn.active = true;
			fdn.tail_hold_seconds = 3.0;
		} else if (fdn.active) {
			fdn.tail_hold_seconds -= static_cast<double>(frames) / static_cast<double>(rate);
			if (fdn.tail_hold_seconds <= 0.0 && std::fabs(fdn.late_gain) < 1.0e-7f) {
				fdn.active = false;
				fdn.tail_hold_seconds = 0.0;
			}
		}
	}

	void ProcessFdnBlock(uint32_t frames, const float *input, float *mono_out) {
		if (!fdn.active) {
			std::fill_n(mono_out, frames, 0.0f);
			return;
		}
		for (uint32_t i = 0; i < frames; ++i) {
			float x = input[i];
			if (!std::isfinite(x))
				x = 0.0f;
			fdn.predelay.Push(x);
			float predelayed = fdn.predelay.Read(fdn.predelay_samples);
			float delayed[kFdnLines];
			for (uint32_t j = 0; j < kFdnLines; ++j) {
				delayed[j] = fdn.line[j].Read(std::max(0.0f, fdn.line_delay_samples[j] - 1.0f));
				if (!std::isfinite(delayed[j]))
					delayed[j] = 0.0f;
			}
			float sum = 0.0f;
			for (uint32_t j = 0; j < kFdnLines; ++j)
				sum += delayed[j];
			float mixed[kFdnLines];
			for (uint32_t j = 0; j < kFdnLines; ++j)
				mixed[j] = delayed[j];
			for (uint32_t step = 1; step < kFdnLines; step <<= 1) {
				for (uint32_t base = 0; base < kFdnLines; base += step << 1) {
					for (uint32_t j = 0; j < step; ++j) {
						float u = mixed[base + j];
						float v = mixed[base + j + step];
						mixed[base + j] = u + v;
						mixed[base + j + step] = u - v;
					}
				}
			}
			const float inv_sqrt8 = 0.3535533905932738f;
			for (uint32_t j = 0; j < kFdnLines; ++j) {
				float v = mixed[j] * inv_sqrt8;
				fdn.lp_state[j] += fdn.lp_coef * (v - fdn.lp_state[j]);
				float low = fdn.lp_state[j];
				float high = v - low;
				float fb = low * fdn.g_bass[j] + high * fdn.g_treble[j];
				fdn.line[j].Push(predelayed * inv_sqrt8 + fb);
				fdn.g_bass[j] += fdn.g_bass_step[j];
				fdn.g_treble[j] += fdn.g_treble_step[j];
			}
			fdn.predelay_samples += fdn.predelay_step;
			fdn.predelay_samples = ClampF(fdn.predelay_samples, 0.0f,
					static_cast<float>(kPredelayCapacity - 8));
			mono_out[i] = sum * inv_sqrt8;
		}
	}

	void ProcessChunk(const Config &config, PushRing *push, uint32_t frames, float *out,
			EngineStatus &status) {
		if (frames == 0)
			return;
		const double block_alpha = 1.0 - std::exp(-static_cast<double>(frames) /
				(static_cast<double>(rate) * kSmoothSeconds));
		const double now_start = clock;
		const float sample_smooth_alpha = static_cast<float>(sample_alpha);

		ListenerBasis basis;
		basis.position = Finite(config.listener_position) ? config.listener_position : Vec3{0.0f, 1.6f, 0.0f};
		basis.forward = Normalize(config.listener_forward, {0.0f, 0.0f, -1.0f});
		basis.up = Normalize(config.listener_up, {0.0f, 1.0f, 0.0f});
		if (std::fabs(Dot(basis.forward, basis.up)) > 0.98f)
			basis.up = {0.0f, 1.0f, 0.0f};
		basis.right = Normalize(Cross(basis.forward, basis.up), {1.0f, 0.0f, 0.0f});
		basis.up = Normalize(Cross(basis.right, basis.forward), {0.0f, 1.0f, 0.0f});

		if (!params_initialized) {
			for (uint32_t g = 0; g < kMaxGames; ++g) {
				float vol = ClampF(std::isfinite(config.game_volume[g]) ? config.game_volume[g] : 1.0f,
						0.0f, 1.0f);
				games[g].volume.Snap(vol);
				UpdateSpatialTargets(g, config, basis, frames, block_alpha, true);
			}
			UpdateFdnTargets(config, frames, block_alpha, true);
			params_initialized = true;
		} else {
			for (uint32_t g = 0; g < kMaxGames; ++g) {
				float vol = ClampF(std::isfinite(config.game_volume[g]) ? config.game_volume[g] : 1.0f,
						0.0f, 1.0f);
				games[g].volume.SetTarget(vol);
				UpdateSpatialTargets(g, config, basis, frames, block_alpha, false);
			}
			UpdateFdnTargets(config, frames, block_alpha, false);
		}

		float dry_l[kMaxBlock] = {};
		float dry_r[kMaxBlock] = {};
		float wet_l[kMaxBlock] = {};
		float wet_r[kMaxBlock] = {};
		float rev[kMaxBlock] = {};
		float game_l[kMaxBlock];
		float game_r[kMaxBlock];
		float late_mono[kMaxBlock];

		double max_wait_ms = 0.0;
		double max_target_ms = 0.0;
		uint32_t active_streams = 0;
		uint32_t playing_games = 0;
		const uint32_t valid_frames = std::min(frames, kMaxBlock);

		for (uint32_t g = 0; g < kMaxGames; ++g) {
			GameState &game = games[g];
			std::fill_n(game_l, valid_frames, 0.0f);
			std::fill_n(game_r, valid_frames, 0.0f);
			bool has_input = false;
			double delay_frames = 0.0;
			float delay_ms = std::isfinite(config.delay_ms[g]) ? config.delay_ms[g] : 0.0f;
			delay_ms = ClampF(delay_ms, 0.0f, RS_DELAY_MAX_MS);
			delay_frames = static_cast<double>(delay_ms) * 0.001 * static_cast<double>(rate);
			SyncMap(g, config);
			if (SharedHeaderValid(game.map)) {
				const xrcade::SoundBlock *block = game.map.block;
				for (uint32_t slot = 0; slot < kMaxStreams; ++slot) {
					const xrcade::SoundStream &stream = block->streams[slot];
					uint32_t serial = stream.serial;
					uint32_t state = stream.state;
					uint32_t source_rate = stream.rate;
					uint32_t source_channels = stream.channels;
					uint32_t flags = stream.flags;
					uint32_t padding = stream.padding_frames;
					(void)flags;
					(void)padding;
					bool running = state == static_cast<uint32_t>(xrcade::SoundStreamState::Running) &&
							serial != 0 && source_channels >= 1u && source_channels <= 8u &&
							source_rate >= RS_RATE_MIN && source_rate <= RS_RATE_MAX;
					SourceState &source = game.shared[slot];
					if (running) {
						if (source.serial != serial) {
							source.ClearKeepOutput();
							source.serial = serial;
						}
						bool active = false;
						RenderSource(source, false, nullptr, nullptr, stream.ring, kRingFrames,
								source_rate, &stream.written, valid_frames, game_l, game_r, now_start,
								max_wait_ms, max_target_ms, active, status.gaps, delay_frames);
						if (active) {
							++active_streams;
							has_input = true;
						}
					} else {
						bool was_active = source.started || source.fade_active;
						RenderInactive(source, valid_frames, game_l, game_r);
						if (was_active)
							has_input = true;
						if (source.serial != serial)
							source.serial = serial;
					}
				}
			} else {
				for (uint32_t slot = 0; slot < kMaxStreams; ++slot) {
					bool was_active = game.shared[slot].started || game.shared[slot].fade_active;
					RenderInactive(game.shared[slot], valid_frames, game_l, game_r);
					if (was_active)
						has_input = true;
					game.shared[slot].serial = 0;
				}
			}
			if (push && push[g].data.load(std::memory_order_acquire)) {
				const float *push_ring = push[g].data.load(std::memory_order_acquire);
				uint32_t push_rate = push[g].rate.load(std::memory_order_acquire);
				bool active = false;
				RenderSource(game.push, true, &push[g], push_ring, nullptr, kPushFrames, push_rate,
						nullptr, valid_frames, game_l, game_r, now_start, max_wait_ms, max_target_ms,
						active, status.gaps, delay_frames);
				if (active) {
					++active_streams;
					has_input = true;
				}
			} else {
				game.push.Clear();
			}
			if (has_input)
				playing_games |= 1u << g;

			if (game.room_target) {
				if (has_input) {
					game.room_active = true;
					game.room_tail_seconds = 3.5;
				} else if (game.room_active) {
					game.room_tail_seconds -= static_cast<double>(valid_frames) / static_cast<double>(rate);
					if (game.room_tail_seconds <= 0.0)
						game.room_active = false;
				}
			} else if (game.room_active) {
				bool any = false;
				for (uint32_t sp = 0; sp < 2; ++sp) {
					for (uint32_t t = 0; t < kEarlyTaps; ++t) {
						if (std::fabs(game.speaker[sp].tap_gain_l[t]) > 1.0e-7f ||
								std::fabs(game.speaker[sp].tap_gain_r[t]) > 1.0e-7f)
							any = true;
					}
					if (game.speaker[sp].wet_gain.value > 1.0e-7f)
						any = true;
				}
				if (!any)
					game.room_active = false;
			}
			if (!has_input && !game.room_active) {
				game.volume.Snap(game.volume.target);
				continue;
			}

			bool use_room = game.room_active || fdn.active;
			SpeakerState &left = game.speaker[0];
			SpeakerState &right = game.speaker[1];
			for (uint32_t i = 0; i < valid_frames; ++i) {
				float volume = game.volume.Next(sample_smooth_alpha);
				float left_in = SanitizeF(game_l[i] * volume);
				float right_in = SanitizeF(game_r[i] * volume);
				float early_l = 0.0f;
				float early_r = 0.0f;
				for (uint32_t sp = 0; sp < 2; ++sp) {
					SpeakerState &speaker = sp == 0 ? left : right;
					float input = sp == 0 ? left_in : right_in;
					speaker.delay.Push(input);
					float ear_l_gain = speaker.ear_gain[0].Next(sample_smooth_alpha);
					float ear_r_gain = speaker.ear_gain[1].Next(sample_smooth_alpha);
					float ear_l_delay = speaker.ear_delay[0].Next(sample_smooth_alpha);
					float ear_r_delay = speaker.ear_delay[1].Next(sample_smooth_alpha);
					float delayed_l = speaker.delay.Read(ear_l_delay);
					float delayed_r = speaker.delay.Read(ear_r_delay);
					speaker.lp_ear[0] += speaker.cutoff_coef[0] * (delayed_l - speaker.lp_ear[0]);
					speaker.lp_ear[1] += speaker.cutoff_coef[1] * (delayed_r - speaker.lp_ear[1]);
					if (std::fabs(speaker.lp_ear[0]) < 1.0e-20f)
						speaker.lp_ear[0] = 0.0f;
					if (std::fabs(speaker.lp_ear[1]) < 1.0e-20f)
						speaker.lp_ear[1] = 0.0f;
					for (uint32_t ear = 0; ear < 2; ++ear) {
						speaker.cutoff_coef[ear] += speaker.cutoff_coef_step[ear];
						speaker.cutoff_coef[ear] = ClampF(speaker.cutoff_coef[ear], 0.0001f, 0.9f);
					}
					dry_l[i] += speaker.lp_ear[0] * ear_l_gain;
					dry_r[i] += speaker.lp_ear[1] * ear_r_gain;

					float reverb_wet = speaker.wet_gain.Next(sample_smooth_alpha);
					if (use_room) {
						rev[i] += input * reverb_wet * 0.5f;
						for (uint32_t t = 0; t < kEarlyTaps; ++t) {
							float tap = speaker.delay.Read(speaker.tap_delay[t]);
							early_l += tap * speaker.tap_gain_l[t];
							early_r += tap * speaker.tap_gain_r[t];
							speaker.tap_delay[t] += speaker.tap_delay_step[t];
							speaker.tap_gain_l[t] += speaker.tap_gain_l_step[t];
							speaker.tap_gain_r[t] += speaker.tap_gain_r_step[t];
						}
					}
				}
				if (use_room) {
					game.early_lp[0] += game.early_coef * (early_l - game.early_lp[0]);
					game.early_lp[1] += game.early_coef * (early_r - game.early_lp[1]);
					if (std::fabs(game.early_lp[0]) < 1.0e-20f)
						game.early_lp[0] = 0.0f;
					if (std::fabs(game.early_lp[1]) < 1.0e-20f)
						game.early_lp[1] = 0.0f;
					wet_l[i] += game.early_lp[0];
					wet_r[i] += game.early_lp[1];
					game.early_coef += game.early_coef_step;
					game.early_coef = ClampF(game.early_coef, 0.0001f, 0.9f);
				}
			}
		}

		if (fdn.active) {
			ProcessFdnBlock(valid_frames, rev, late_mono);
			float late_gain = fdn.late_gain;
			for (uint32_t i = 0; i < valid_frames; ++i) {
				wet_l[i] += late_mono[i] * late_gain;
				wet_r[i] += late_mono[i] * late_gain;
				late_gain += fdn.late_gain_step;
			}
			fdn.late_gain = late_gain;
		} else {
			std::fill_n(late_mono, valid_frames, 0.0f);
		}

		float wet_gain = fdn.wet_gain;
		float wet_gain_step = fdn.wet_gain_step;
		float shelf_gain = fdn.shelf_gain;
		float shelf_gain_step = fdn.shelf_gain_step;
		float shelf_coef = fdn.shelf_coef;
		float master = ClampF(std::isfinite(config.master_volume) ? config.master_volume : 1.0f,
				0.0f, 1.0f);
		float master_alpha = sample_smooth_alpha;
		if (!master_initialized) {
			master_current = master;
			master_initialized = true;
		}

		for (uint32_t i = 0; i < valid_frames; ++i) {
			float wl = wet_l[i];
			float wr = wet_r[i];
			fdn.shelf_lp[0] += shelf_coef * (wl - fdn.shelf_lp[0]);
			fdn.shelf_lp[1] += shelf_coef * (wr - fdn.shelf_lp[1]);
			if (std::fabs(shelf_gain - 1.0f) > 1.0e-7f) {
				wl += (shelf_gain - 1.0f) * fdn.shelf_lp[0];
				wr += (shelf_gain - 1.0f) * fdn.shelf_lp[1];
			}
			float mix_l = dry_l[i] + wl * wet_gain;
			float mix_r = dry_r[i] + wr * wet_gain;
			wet_gain += wet_gain_step;
			shelf_gain += shelf_gain_step;
			master_current += (master - master_current) * master_alpha;
			mix_l *= master_current;
			mix_r *= master_current;
			if (!std::isfinite(mix_l))
				mix_l = 0.0f;
			if (!std::isfinite(mix_r))
				mix_r = 0.0f;
			float peak = std::max(std::fabs(mix_l), std::fabs(mix_r));
			if (peak > kLimiterThreshold) {
				float gain = kLimiterThreshold / peak;
				mix_l *= gain;
				mix_r *= gain;
				peak = kLimiterThreshold;
			}
			if (peak > status.peak)
				status.peak = peak;
			if (channels == 1) {
				out[i] = (mix_l + mix_r) * 0.5f;
			} else {
				uint32_t base = i * channels;
				out[base] = mix_l;
				out[base + 1] = mix_r;
				for (uint32_t c = 2; c < channels; ++c)
					out[base + c] = 0.0f;
			}
		}

		fdn.wet_gain = wet_gain;
		fdn.shelf_gain = shelf_gain;
		status.wait_ms = max_wait_ms;
		status.target_wait_ms = max_target_ms;
		status.active_streams = active_streams;
		status.playing_games = playing_games;
		status.frames_rendered += frames;
		status.sample_rate = rate;
		status.channels = channels;
		status.period_frames = period_frames;
		status.output_period_ms = static_cast<double>(period_frames) / static_cast<double>(rate) * 1000.0;
		clock += static_cast<double>(frames) / static_cast<double>(rate);
	}

};

Engine::Engine() : impl_(new Impl()) {
	ConfigureOutput(48000, 2, 480);
}

Engine::~Engine() {
	delete impl_;
}

void Engine::ConfigureOutput(uint32_t sample_rate, uint32_t channels, uint32_t period_frames) {
	impl_->Configure(sample_rate, channels, period_frames);
	status_ = EngineStatus();
	status_.sample_rate = impl_->rate;
	status_.channels = impl_->channels;
	status_.period_frames = impl_->period_frames;
	status_.output_period_ms = static_cast<double>(impl_->period_frames) / static_cast<double>(impl_->rate) * 1000.0;
	status_.target_wait_ms = 2.0 * status_.output_period_ms;
}

void Engine::Reset() {
	impl_->Reset();
	status_ = EngineStatus();
	status_.sample_rate = impl_->rate;
	status_.channels = impl_->channels;
	status_.period_frames = impl_->period_frames;
	status_.output_period_ms = static_cast<double>(impl_->period_frames) / static_cast<double>(impl_->rate) * 1000.0;
	status_.target_wait_ms = 2.0 * status_.output_period_ms;
}

void Engine::Render(const Config &config, PushRing *push, uint32_t frames, float *interleaved_out) {
	uint32_t done = 0;
	while (done < frames) {
		uint32_t chunk = std::min(kMaxBlock, frames - done);
		impl_->ProcessChunk(config, push, chunk, interleaved_out + static_cast<size_t>(done) * impl_->channels,
				status_);
		done += chunk;
	}
}

} // namespace xrs
