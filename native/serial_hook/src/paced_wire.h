// Bytes on a simulated serial line: each byte becomes available only once the line had the time to
// transmit it. Bytes keep their order and none are lost; they may come late, never early.
#pragma once

#include <windows.h>

#include <algorithm>
#include <vector>

namespace xsh {

class PacedWire {
public:
	bool empty() const { return head_ == data_.size(); }
	size_t size() const { return data_.size() - head_; }

	// Ticks (QueryPerformanceCounter) one byte takes; 0 = not paced.
	void set_byte_ticks(double ticks, LONGLONG now) {
		if (ticks == byte_ticks_) return;
		byte_ticks_ = ticks;
		// Whatever is still queued continues from here at the new rate.
		start_ = (double)now;
		sent_ = 0;
	}

	void push(const void *bytes, size_t n, LONGLONG now) {
		if (empty()) {
			data_.clear();
			head_ = 0;
			// A line that is still busy with the previous byte cannot start the next one yet.
			start_ = std::max<double>((double)now, start_ + sent_ * byte_ticks_);
			sent_ = 0;
		}
		auto *b = (const uint8_t *)bytes;
		data_.insert(data_.end(), b, b + n);
	}

	// Number of queued bytes whose transmission is complete.
	size_t due(LONGLONG now) const {
		if (byte_ticks_ <= 0) return size();
		double done = ((double)now - start_) / byte_ticks_ - sent_;
		return done < 1 ? 0 : std::min(size(), (size_t)done);
	}

	const uint8_t *data() const { return data_.data() + head_; }

	void pop(size_t n) {
		head_ += n;
		sent_ += (double)n;
		if (head_ > 65536 && head_ * 2 > data_.size()) {
			data_.erase(data_.begin(), data_.begin() + head_);
			head_ = 0;
		}
	}

	void clear() { head_ = data_.size(); }

	// Time at which the next byte is complete.
	double next_due() const { return start_ + (sent_ + 1) * byte_ticks_; }

private:
	std::vector<uint8_t> data_;
	size_t head_ = 0;
	double byte_ticks_ = 0;
	double start_ = 0; // when the current run of bytes started
	double sent_ = 0; // bytes of that run already taken
};

} // namespace xsh
