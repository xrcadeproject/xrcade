#pragma once
#include "gpu.h"
#include "stream_receiver.h"

#include <condition_variable>
#include <deque>

#include <mfapi.h>
#include <mfidl.h>
#include <mftransform.h>

namespace xrstream {

/// Colour conversion and scaling between RGBA and NV12 on the graphics card.
class Converter {
public:
	bool open(ID3D11Device5 *device);
	bool convert(ID3D11Texture2D *from, UINT from_slice, int from_width, int from_height, ID3D11Texture2D *to, int to_width, int to_height, bool to_yuv);

private:
	ComPtr<ID3D11VideoDevice> device;
	ComPtr<ID3D11VideoContext1> context;
	ComPtr<ID3D11VideoProcessorEnumerator> kinds;
	ComPtr<ID3D11VideoProcessor> processor;
	int width_in = 0, height_in = 0, width_out = 0, height_out = 0;
};

} // namespace xrstream

namespace godot {

/// Codes a texture as H.264 with the encoder of the graphics card, or that of Windows when there is none.
/// For the internet, where a picture may only need a hundredth of what PyroWave takes. push() never waits.
class VideoSender : public RefCounted {
	GDCLASS(VideoSender, RefCounted)

public:
	~VideoSender();
	/// Empty on success, else what is wrong.
	String open(Vector2i size, int fps, double megabits);
	void close();
	void push(const Ref<Texture2D> &texture, const RID &source);
	/// Coded pictures since the last call, in order. Each one has to arrive, or request_key() is needed.
	Array read();
	/// The next picture can be decoded without the ones before, for somebody who just came.
	void request_key() { key_wanted = true; }
	void set_megabits(double megabits);
	Dictionary get_stats();

protected:
	static void _bind_methods();

private:
	static constexpr int kSlots = 3;
	struct Job { int slot = 0; uint64_t fence = 0, captured_us = 0; };

	void run();
	std::string start_encoder();
	bool feed(const Job &job);
	bool take();
	void fail(const std::string &what);

	std::unique_ptr<xrstream::Gpu> gpu;
	xrstream::GlDraw draw;
	xrstream::SharedFence fence;
	xrstream::SharedTexture slots[kSlots];
	std::atomic<bool> busy[kSlots] = {};
	int width = 0, height = 0, fps = 60;
	std::atomic<double> megabits{ 8 };

	std::thread thread;
	std::atomic<bool> running{ false }, key_wanted{ false }, rate_changed{ false };
	std::mutex mutex; // jobs, coded, problem
	std::condition_variable wake;
	std::deque<Job> jobs;
	std::vector<std::vector<uint8_t>> coded;
	std::string problem, encoder_name;

	// Encoder thread:
	xrstream::Converter converter;
	xrstream::ComPtr<IMFDXGIDeviceManager> manager;
	xrstream::ComPtr<IMFTransform> encoder;
	xrstream::ComPtr<IMFMediaEventGenerator> events; // null: the encoder answers at once
	std::vector<uint8_t> parameters; // needed in front of every picture that starts anew
	int wanted_inputs = 0;
	uint64_t fed = 0;

	std::atomic<uint64_t> frames{ 0 }, bytes{ 0 }, skipped{ 0 }, encode_us{ 0 };
};

/// Decodes what a VideoSender made.
class VideoReceiver : public RefCounted {
	GDCLASS(VideoReceiver, RefCounted)

public:
	VideoReceiver();
	~VideoReceiver();
	String open();
	void close();
	void push(const PackedByteArray &picture);
	/// Shows the newest picture. True when it changed.
	bool update();
	Ref<Texture2D> get_texture() const { return texture; }
	Vector2i get_frame_size() const { return shown_size; }
	Dictionary get_stats();

protected:
	static void _bind_methods();

private:
	static constexpr int kSlots = 3;
	struct Pictures {
		int width = 0, height = 0;
		bool imported = false;
		xrstream::SharedTexture slots[kSlots];
	};

	void run();
	std::string start_decoder();
	bool feed(const std::vector<uint8_t> &picture);
	bool take(int width, int height);
	void fail(const std::string &what);
	uint64_t drawn_value();

	Ref<StreamTexture> texture;
	Vector2i shown_size;
	unsigned composite = 0;
	std::unique_ptr<xrstream::Gpu> gpu;
	xrstream::GlDraw draw;
	xrstream::SharedFence decoded, drawn;

	std::thread thread;
	std::atomic<bool> running{ false };
	std::mutex mutex; // everything down to problem
	std::condition_variable wake;
	std::deque<std::vector<uint8_t>> waiting;
	std::shared_ptr<Pictures> pictures;
	std::vector<std::shared_ptr<Pictures>> retired;
	int newest = -1, drawing_from = -1;
	uint64_t newest_value = 0;
	std::string problem;

	// Decoder thread:
	xrstream::Converter converter;
	xrstream::ComPtr<IMFDXGIDeviceManager> manager;
	xrstream::ComPtr<IMFTransform> decoder;

	std::atomic<uint64_t> frames{ 0 }, received{ 0 }, decode_us{ 0 };
};

} // namespace godot
