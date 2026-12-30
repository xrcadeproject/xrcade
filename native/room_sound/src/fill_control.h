#pragma once

#include <algorithm>
#include <cmath>
#include <cstdint>

namespace xrs {

// Keeps one, two or three output periods queued. Two late wakeups within ten seconds raise
// the target one step; sixty seconds without a dry wakeup lower it one step.
class FillControl {
public:
	FillControl(uint32_t period_frames, uint32_t sample_rate) {
		period_ms_ = static_cast<double>(period_frames) * 1000.0 / static_cast<double>(sample_rate);
		if (!std::isfinite(period_ms_) || period_ms_ <= 0.0)
			period_ms_ = 10.0;
		max_periods_ = static_cast<uint32_t>(std::floor(20.0 / period_ms_));
		max_periods_ = std::clamp(max_periods_, 1u, 3u);
	}

	void Observe(double now_ms, double since_last_ms, uint32_t padding) {
		if (target_periods_ > 1 && last_dry_ms_ >= 0.0 && now_ms - last_dry_ms_ >= 60000.0) {
			--target_periods_;
			last_dry_ms_ = now_ms;
		}
		bool dry = padding == 0 && since_last_ms > 1.5 * period_ms_;
		if (!dry)
			return;
		if (last_dry_ms_ >= 0.0 && now_ms - last_dry_ms_ <= 10000.0 && target_periods_ < max_periods_)
			++target_periods_;
		last_dry_ms_ = now_ms;
	}

	uint32_t TargetPeriods() const { return target_periods_; }
	uint32_t MaxPeriods() const { return max_periods_; }
	double PeriodMs() const { return period_ms_; }

private:
	double period_ms_ = 10.0;
	double last_dry_ms_ = -1.0;
	uint32_t max_periods_ = 1;
	uint32_t target_periods_ = 1;
};

} // namespace xrs
