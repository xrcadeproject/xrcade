#include "fill_control.h"

#include <cstdio>

namespace {

int failures = 0;

void Check(bool condition, const char *name) {
	if (!condition)
		++failures;
	std::printf("%s %s\n", condition ? "PASS" : "FAIL", name);
}

} // namespace

int main() {
	xrs::FillControl fast(64, 48000); // 1.333 ms periods, capped at three periods
	Check(fast.TargetPeriods() == 1 && fast.MaxPeriods() == 3, "starts at one period");
	fast.Observe(0.0, 2.1, 0);
	Check(fast.TargetPeriods() == 1, "one dry wakeup does not raise");
	fast.Observe(1000.0, 2.1, 0);
	Check(fast.TargetPeriods() == 2, "two dry wakeups within 10 s raise to two");
	fast.Observe(6000.0, 2.1, 0);
	Check(fast.TargetPeriods() == 3, "another dry wakeup raises to three");
	fast.Observe(6500.0, 2.1, 0);
	Check(fast.TargetPeriods() == 3, "never goes above three");
	fast.Observe(60000.0, 2.0, 128);
	Check(fast.TargetPeriods() == 3, "not dry with padding");
	fast.Observe(66500.0, 1.9, 0);
	Check(fast.TargetPeriods() == 2, "60 s without a dry wakeup lowers one step");

	xrs::FillControl ten_ms(480, 48000); // 10 ms periods, 20 ms cap gives two periods
	Check(ten_ms.MaxPeriods() == 2, "20 ms cap limits 10 ms periods to two");
	ten_ms.Observe(0.0, 16.0, 0);
	ten_ms.Observe(2000.0, 16.0, 0);
	Check(ten_ms.TargetPeriods() == 2, "raises to two");
	ten_ms.Observe(4000.0, 16.0, 0);
	Check(ten_ms.TargetPeriods() == 2, "stays at the 20 ms cap");
	ten_ms.Observe(10000.0, 14.0, 0);
	Check(ten_ms.TargetPeriods() == 2, "a wakeup before 1.5 periods is not dry");
	ten_ms.Observe(70000.0, 1.0, 480);
	Check(ten_ms.TargetPeriods() == 1, "decay lowers to one after 60 s");

	xrs::FillControl slow(960, 48000); // 20 ms periods already fill the 20 ms cap
	Check(slow.MaxPeriods() == 1, "20 ms period cannot raise");
	slow.Observe(0.0, 40.0, 0);
	slow.Observe(1000.0, 40.0, 0);
	Check(slow.TargetPeriods() == 1, "20 ms period stays at one");

	return failures == 0 ? 0 : 1;
}
