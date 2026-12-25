#pragma once
#include "gpu.h"
#include "wire.h"

#include <godot_cpp/classes/ref_counted.hpp>
#include <godot_cpp/classes/texture2d.hpp>

#include <atomic>
#include <condition_variable>
#include <deque>
#include <map>
#include <mutex>
#include <thread>
#include <vector>

namespace godot {

/// Cuts a texture into regions, codes each with PyroWave and sends them over UDP. Every region has its own
/// size, frame rate and share of the bandwidth. push() only draws and never waits.
class StreamSender : public RefCounted {
	GDCLASS(StreamSender, RefCounted)

public:
	StreamSender();
	~StreamSender();
	/// Port 0: any. Empty on success, else what is wrong.
	String open(int port);
	void close();
	int get_port() const { return port; }
	/// Receivers have to know the token. It is told to them over the control connection.
	void allow(int64_t token);
	void disallow(int64_t token);
	/// `source`: part of the texture, 0 to 1. The size is that of the coded picture. fps 0: every frame.
	void set_region(int index, Rect2 source, Vector2i size, double fps, double megabits, bool chroma444);
	void remove_region(int index);
	void push(const Ref<Texture2D> &texture, const RID &source);
	Dictionary get_stats();

protected:
	static void _bind_methods();

private:
	static constexpr int kSlots = 3;
	struct Region {
		Rect2 source;
		int width = 0, height = 0;
		double fps = 0, megabits = 0;
		bool chroma444 = false;
		double next = 0; // seconds
		double interval = 1.0 / 60;
		uint64_t last_push = 0;
		uint32_t frame = 0;
		xrstream::SharedTexture slots[kSlots];
		std::atomic<bool> busy[kSlots] = {};
		pyrowave_encoder encoder = nullptr; // codec thread
		bool failed = false;
		~Region();
	};
	struct Job {
		std::shared_ptr<Region> region;
		int index = 0, slot = 0;
		uint32_t frame = 0;
		uint64_t fence = 0, captured_us = 0;
		size_t bytes = 0;
		int full_width = 0, full_height = 0;
		Rect2 source;
	};
	struct Receiver {
		sockaddr_in address = {};
		uint64_t heard_us = 0;
	};

	void run();
	void encode(Job &job);
	void listen();
	void retire(std::shared_ptr<Region> region);

	std::unique_ptr<xrstream::Gpu> gpu;
	xrstream::GlDraw draw;
	xrstream::SharedFence fence;
	std::shared_ptr<Region> regions[xrstream::kMaxRegions];
	SOCKET socket_ = INVALID_SOCKET;
	int port = 0;

	std::thread codec, network;
	std::atomic<bool> running{ false };
	std::mutex mutex; // jobs, retired
	std::condition_variable wake;
	std::deque<Job> jobs;
	std::mutex receivers_mutex;
	std::map<uint64_t, Receiver> receivers;
	std::vector<uint8_t> bitstream;
	std::vector<pyrowave_packet> packets;

	std::atomic<uint64_t> frames{ 0 }, bytes{ 0 }, skipped{ 0 }, encode_us{ 0 }, reported_received{ 0 }, reported_lost{ 0 };
	std::mutex problem_mutex;
	std::string problem;
};

} // namespace godot
