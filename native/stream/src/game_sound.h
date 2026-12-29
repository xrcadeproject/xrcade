#pragma once
#include <godot_cpp/classes/ref_counted.hpp>
#include <godot_cpp/variant/packed_byte_array.hpp>

#include <atomic>
#include <mutex>
#include <thread>
#include <vector>

namespace godot {

/// Records what one running program and its child programs play, after the program's session volume.
/// 48 kHz, two channels, 32 bit float. Needs Windows 10 2004 or newer.
class GameSound : public RefCounted {
	GDCLASS(GameSound, RefCounted)

public:
	~GameSound() { close(); }
	void open(int process_id);
	void close();
	/// Everything recorded since the last call.
	PackedByteArray read();
	/// Empty while all is well.
	String get_problem();

protected:
	static void _bind_methods();

private:
	void run(int process_id);
	void fail(const char *step, long code);

	std::thread thread;
	std::atomic<bool> running{ false };
	std::mutex mutex;
	std::vector<uint8_t> recorded;
	String problem;
};

} // namespace godot
