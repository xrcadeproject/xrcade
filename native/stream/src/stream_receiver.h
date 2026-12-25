#pragma once
#include "gpu.h"
#include "wire.h"

#include <godot_cpp/classes/ref_counted.hpp>
#include <godot_cpp/classes/texture2d.hpp>

#include <atomic>
#include <mutex>
#include <thread>
#include <vector>

namespace godot {

/// The received picture. One object for the receiver's whole life, whatever the size.
class StreamTexture : public Texture2D {
	GDCLASS(StreamTexture, Texture2D)

public:
	RID rid; // stays the same, so that materials keep it
	int width = 16, height = 16;
	StreamTexture();
	/// Makes it black. Returns the new OpenGL texture.
	unsigned resize(int width, int height);
	~StreamTexture();
	virtual RID _get_rid() const override { return rid; }
	virtual int32_t _get_width() const override { return width; }
	virtual int32_t _get_height() const override { return height; }
	virtual bool _has_alpha() const override { return false; }

protected:
	static void _bind_methods() {}
};

/// Receives the regions of a StreamSender, decodes them and puts them together into one texture of the
/// sender's size. Call update() once per frame. It never waits.
class StreamReceiver : public RefCounted {
	GDCLASS(StreamReceiver, RefCounted)

public:
	StreamReceiver();
	~StreamReceiver();
	/// Empty on success, else what is wrong.
	String open(const String &address, int port, int64_t token);
	void close();
	/// Shows what has arrived. True when the picture changed.
	bool update();
	Ref<Texture2D> get_texture() const { return texture; }
	Vector2i get_frame_size() const { return Vector2i(full_width, full_height); }
	Dictionary get_stats();

protected:
	static void _bind_methods();

private:
	static constexpr int kSlots = 3;
	enum State { kFree, kDecoded, kShown };
	struct Slot {
		xrstream::SharedTexture planes[3];
		State state = kFree;
		uint64_t decoded = 0; // fence value to wait for before drawing
		uint64_t drawn = 0; // fence value to wait for before decoding again
		uint64_t captured_us = 0;
		uint32_t frame = 0;
	};
	/// A region at one size. A new size makes a new one.
	struct Pictures {
		int width = 0, height = 0;
		bool chroma444 = false, imported = false, failed = false;
		pyrowave_decoder decoder = nullptr; // network thread
		Slot slots[kSlots];
		~Pictures();
	};
	struct Region {
		std::shared_ptr<Pictures> pictures; // with the mutex
		xrstream::Data header; // of the frame that is arriving
		std::vector<std::vector<uint8_t>> packets;
		int arrived = 0;
		bool any = false, done = true;
	};

	void run();
	void take(const xrstream::Data &header, const uint8_t *data, int size);
	void decode(Region &region);

	Ref<StreamTexture> texture;
	std::unique_ptr<xrstream::Gpu> gpu;
	xrstream::GlDraw draw;
	xrstream::SharedFence decoded, drawn;
	GLuint composite = 0;
	int full_width = 0, full_height = 0;

	SOCKET socket_ = INVALID_SOCKET;
	sockaddr_in host = {};
	uint64_t token = 0;
	std::thread network;
	std::atomic<bool> running{ false };
	Region regions[xrstream::kMaxRegions]; // network thread, except for pictures

	std::mutex mutex; // pictures, slots, retired, sizes
	struct Shown { std::shared_ptr<Pictures> pictures; xrstream::Data header; } shown[xrstream::kMaxRegions];
	std::vector<std::shared_ptr<Pictures>> retired; // OpenGL part still to be released
	std::vector<std::shared_ptr<Pictures>> dead; // codec part still to be released

	std::atomic<uint64_t> frames{ 0 }, bytes{ 0 }, received{ 0 }, lost{ 0 }, partial{ 0 }, dropped{ 0 }, decode_us{ 0 }, age_us{ 0 };
	std::atomic<uint64_t> region_frames[xrstream::kMaxRegions] = {};
	std::mutex problem_mutex;
	std::string problem;
	void fail(const char *what);
};

} // namespace godot
