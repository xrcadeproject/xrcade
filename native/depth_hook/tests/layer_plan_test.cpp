#include "../src/layer_plan.h"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <random>
#include <vector>

namespace {

int g_checks = 0;
int g_failures = 0;

void check(bool condition, const char *name) {
	++g_checks;
	if (!condition) ++g_failures;
	std::printf("%s %s\n", condition ? "PASS" : "FAIL", name);
}

bool near(float a, float b) {
	return std::fabs(a - b) <= 1e-4f;
}

xdh::LayerRule rule(uint32_t blend, uint32_t min_width, uint32_t max_width, uint32_t min_height,
		uint32_t max_height, uint32_t min_count, uint32_t max_count, float min_ratio, uint32_t when,
		int32_t layer, uint32_t starts) {
	xdh::LayerRule value;
	value.blend = blend;
	value.min_width = min_width;
	value.max_width = max_width;
	value.min_height = min_height;
	value.max_height = max_height;
	value.min_count = min_count;
	value.max_count = max_count;
	value.min_ratio = min_ratio;
	value.when = when;
	value.layer = layer;
	value.starts = starts;
	return value;
}

// The nine rules of the washer cabinet, in their order.
std::vector<xdh::LayerRule> cabinet_rules() {
	return {
		rule(3, 900, 1200, 900, 1200, 100, 0, 0.0f, 1, 1, 1),
		rule(1, 0, 0, 0, 0, 0, 0, 0.0f, 2, -1, 0),
		rule(2, 0, 0, 0, 0, 0, 0, 0.0f, 2, 1, 0),
		rule(3, 2048, 0, 0, 0, 0, 0, 0.0f, 2, 1, 0),
		rule(3, 0, 0, 1500, 0, 0, 0, 0.0f, 2, 1, 0),
		rule(3, 900, 1200, 900, 1200, 100, 0, 0.0f, 2, 1, 0),
		rule(3, 900, 0, 900, 0, 0, 0, 0.0f, 2, 2, 0),
		rule(3, 0, 110, 0, 110, 0, 0, 0.0f, 2, 2, 0),
		rule(3, 0, 0, 0, 0, 0, 0, 1.5f, 2, 4, 0),
	};
}

void frame(xdh::LayerPlan &plan, uint64_t now_ms, int limit, const std::vector<uint64_t> &signatures) {
	plan.begin_frame(now_ms, limit);
	for (uint64_t signature : signatures) plan.use(signature);
	plan.end_frame();
}

void frame_with_coverage(xdh::LayerPlan &plan, uint64_t now_ms, int limit,
		const std::vector<uint64_t> &signatures, float share) {
	plan.begin_frame(now_ms, limit);
	for (uint64_t signature : signatures) {
		plan.use(signature);
		plan.set_coverage(signature, share, now_ms);
	}
	plan.end_frame();
}

// The 26 draw facts of the measured frames, no names: blend, width, height, vertex count.
const xdh::DrawFacts kFacts[26] = {
	{ 3, 1080, 1080, 6 }, { 1, 1280, 608, 6 }, { 3, 1080, 1080, 522 }, { 2, 337, 82, 6 },
	{ 2, 172, 71, 12 }, { 2, 103, 64, 6 }, { 2, 120, 48, 6 }, { 2, 172, 71, 6 },
	{ 3, 4096, 4096, 48 }, { 3, 1080, 1920, 12 }, { 3, 4096, 4096, 252 }, { 3, 4096, 4096, 90 },
	{ 3, 4096, 4096, 54 }, { 3, 4096, 4096, 72 }, { 3, 1080, 1080, 12 }, { 3, 180, 180, 36 },
	{ 3, 223, 82, 6 }, { 3, 180, 180, 18 }, { 3, 1080, 1080, 18 }, { 3, 180, 180, 54 },
	{ 3, 70, 94, 342 }, { 3, 180, 180, 15 }, { 3, 180, 180, 30 }, { 3, 1080, 1080, 24 },
	{ 3, 180, 180, 72 }, { 3, 223, 82, 12 },
};

// Fact 2 is the start. -1 means the pair does not occur in the recorded frames.
const int kExpected[26][2] = {
	{ 0, 2 }, { 0, -1 }, { 1, 1 }, { -1, 1 }, { -1, 1 }, { -1, 1 }, { -1, 1 }, { -1, 1 },
	{ -1, 1 }, { -1, 1 }, { -1, 1 }, { -1, 1 }, { -1, 1 }, { -1, 1 }, { -1, 2 }, { -1, 3 },
	{ -1, 4 }, { -1, 3 }, { -1, 2 }, { -1, 3 }, { -1, 2 }, { -1, 3 }, { -1, 3 }, { -1, 2 },
	{ -1, 3 }, { -1, 4 },
};

const std::vector<std::vector<int>> kFrames = {
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 16, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 16, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 14, 0, 0, 15, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 0, 0, 0, 17, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 18, 19, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 18, 19, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 0, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 17, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 17, 16, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 17, 16, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 14, 0, 0, 15, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 20, 21, 0, 21, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 20, 21, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 20, 21, 0, 21, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 20, 21, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 17, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 0, 17, 22, 17, 22, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 18, 19, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 18, 19, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 18, 19, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 14, 0, 15, 17, 16, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 23, 24, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 0, 0, 15, 17, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 18, 19, 25, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 14, 0, 14, 0, 0, 17, 24, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 23, 24, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 14, 0, 15, 17, 16, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 23, 24, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 14, 0, 15, 17, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 18, 19, 25, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 14, 0, 0, 15, 15, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
	{ 0, 1, 0, 0, 1, 0, 2, 3, 4, 5, 6, 7, 8, 7, 7, 7, 0, 14, 0, 15, 17, 16, 9, 10, 11, 12, 13, 13, 13, 10, 11, 12, 13, 13, 13 },
};

uint64_t signature_of(int fact) {
	return 0x1000u + (uint64_t)fact;
}

void test_rule_fixture() {
	xdh::LayerPlan plan;
	auto rules = cabinet_rules();
	plan.set_rules(rules.data(), (int)rules.size());

	// The first frame has no start behind it yet, so it learns the start; the rules run from the next frame.
	plan.begin_frame(0, 8);
	plan.use(signature_of(2), kFacts[2]);
	plan.end_frame();

	int seen[26][2];
	for (int f = 0; f < 26; ++f)
		for (int a = 0; a < 2; ++a) seen[f][a] = -1;

	bool active = true;
	bool expected_ok = true;
	bool stable = true;
	uint64_t now = 0;
	for (const std::vector<int> &draws : kFrames) {
		now += 16;
		plan.begin_frame(now, 8);
		active = active && plan.rules_active();
		bool started = false;
		for (int fact : draws) {
			int layer = plan.use(signature_of(fact), kFacts[fact]);
			int after = started ? 1 : 0;
			if (kExpected[fact][after] >= 0 && layer != kExpected[fact][after]) expected_ok = false;
			if (seen[fact][after] >= 0 && seen[fact][after] != layer) stable = false;
			seen[fact][after] = layer;
			if (fact == 2) started = true;
		}
		plan.end_frame();
	}
	check(active, "fixture: the rules stay active while a start is in every frame");
	check(expected_ok, "fixture: every draw gets the layer the cabinet rules give it");
	check(stable, "fixture: the same facts never get two layers");
	check(plan.count() == 5, "fixture: the rules plan always has five layers");
	check(near(plan.depth(0), 1.0f) && near(plan.depth(1), 0.15f) && near(plan.depth(2), 0.10f)
			&& near(plan.depth(3), 0.05f) && near(plan.depth(4), 0.0f),
			"fixture: depths are 1, 0.15, 0.10, 0.05 and 0");
}

void test_rule_start_window() {
	xdh::LayerPlan plan;
	auto rules = cabinet_rules();
	plan.set_rules(rules.data(), (int)rules.size());
	const xdh::DrawFacts start{ 3, 1080, 1080, 522 };
	const xdh::DrawFacts blob{ 0, 50, 50, 4 };
	const xdh::DrawFacts opaque{ 1, 50, 50, 4 };

	plan.begin_frame(0, 8);
	plan.use(1, start);
	plan.end_frame();
	check(!plan.rules_active(), "start window: the frame that finds the start is not ruled yet");

	plan.begin_frame(16, 8);
	check(plan.rules_active(), "start window: the rules run from the next frame");
	check(plan.use(2, blob) == 0, "start window: no match before the start is layer 0");
	check(plan.use(1, start) == 1, "start window: the start is layer 1");
	check(plan.use(3, blob) == 3, "start window: no match after the start is layer 3");
	check(plan.use(4, opaque) == 3, "start window: stay keeps the layer of the draw before");
	check(plan.use(5, opaque) == 3, "start window: stay keeps it for the next draw too");
	plan.end_frame();

	plan.begin_frame(517, 8);
	check(!plan.rules_active(), "start window: no start for 500 ms drops the rules");
	check(plan.count() != 5, "start window: the plan without rules is used again");
	plan.end_frame();
}

void test_rule_match_order() {
	xdh::LayerRule rules[4] = {
		rule(3, 1000, 1200, 1000, 1200, 100, 0, 0.0f, 1, 1, 1),
		rule(1, 0, 0, 0, 0, 0, 0, 0.0f, 2, 2, 0),
		rule(1, 0, 0, 0, 0, 0, 0, 0.0f, 2, 4, 0),
		rule(3, 0, 0, 0, 0, 0, 0, 1.5f, 2, 4, 0),
	};
	xdh::LayerPlan plan;
	plan.set_rules(rules, 4);
	plan.begin_frame(0, 8);
	plan.use(1, xdh::DrawFacts{ 3, 1080, 1080, 200 });
	plan.end_frame();
	plan.begin_frame(16, 8);
	plan.use(1, xdh::DrawFacts{ 3, 1080, 1080, 200 });
	check(plan.use(2, xdh::DrawFacts{ 1, 10, 10, 4 }) == 2,
			"match order: the first matching rule decides");
	plan.end_frame();

	xdh::LayerRule ratio_rules[2] = {
		rule(3, 1000, 1200, 1000, 1200, 100, 0, 0.0f, 1, 1, 1),
		rule(3, 0, 0, 0, 0, 0, 0, 1.5f, 2, 4, 0),
	};
	xdh::LayerPlan wide;
	wide.set_rules(ratio_rules, 2);
	wide.begin_frame(0, 8);
	wide.use(1, xdh::DrawFacts{ 3, 1080, 1080, 200 });
	wide.end_frame();
	wide.begin_frame(16, 8);
	wide.use(1, xdh::DrawFacts{ 3, 1080, 1080, 200 });
	check(wide.use(20, xdh::DrawFacts{ 3, 300, 100, 4 }) == 4, "match order: 3:1 passes a 1.5 ratio");
	check(wide.use(21, xdh::DrawFacts{ 3, 100, 100, 4 }) == 3, "match order: 1:1 fails it");
	wide.end_frame();
}

void test_rule_count_and_width_limits() {
	xdh::LayerRule rules[3] = {
		rule(3, 1000, 1200, 1000, 1200, 100, 0, 0.0f, 1, 1, 1),
		rule(2, 0, 0, 0, 0, 16, 32, 0.0f, 2, 2, 0),
		rule(3, 500, 600, 0, 0, 0, 0, 0.0f, 2, 4, 0),
	};
	xdh::LayerPlan plan;
	plan.set_rules(rules, 3);
	plan.begin_frame(0, 8);
	plan.use(1, xdh::DrawFacts{ 3, 1080, 1080, 200 });
	plan.end_frame();
	plan.begin_frame(16, 8);
	plan.use(1, xdh::DrawFacts{ 3, 1080, 1080, 200 });
	check(plan.use(2, xdh::DrawFacts{ 2, 1, 1, 16 }) == 2, "limits: the smallest count passes");
	check(plan.use(3, xdh::DrawFacts{ 2, 1, 1, 32 }) == 2, "limits: the largest count passes");
	check(plan.use(4, xdh::DrawFacts{ 2, 1, 1, 15 }) == 3, "limits: a count below the minimum does not");
	check(plan.use(5, xdh::DrawFacts{ 2, 1, 1, 33 }) == 3, "limits: a count above the maximum does not");
	check(plan.use(6, xdh::DrawFacts{ 3, 500, 10, 4 }) == 4, "limits: the smallest width passes");
	check(plan.use(7, xdh::DrawFacts{ 3, 600, 10, 4 }) == 4, "limits: the largest width passes");
	check(plan.use(8, xdh::DrawFacts{ 3, 601, 10, 4 }) == 3, "limits: a width above the maximum does not");
	plan.end_frame();
}

void test_rules_free_waits_for_background() {
	xdh::LayerPlan plan;
	const uint64_t a = 1, b = 2, c = 3, d = 4;
	const std::vector<uint64_t> signatures = { a, b, c, d };
	for (uint64_t t = 0; t < 500; t += 100) {
		frame(plan, t, 4, signatures);
		check(plan.count() == 1, "no rules: one layer while the background settles");
	}
	frame(plan, 500, 4, signatures);
	check(plan.count() == 4, "no rules: the split comes after 0.5 s");
	check(plan.layer_of(a) == 0 && plan.layer_of(b) == 1 && plan.layer_of(c) == 2
			&& plan.layer_of(d) == 3, "no rules: the split follows the draw order");
}

void test_rules_free_keeps_known_layers() {
	xdh::LayerPlan plan;
	std::vector<uint64_t> base = { 1, 2, 3, 4, 5, 6, 7, 8 };
	uint64_t now = 0;
	for (; now <= 500; now += 50) frame_with_coverage(plan, now, 16, base, 0.1f);
	check(plan.count() == 8, "stable: the split has eight layers");
	int layer[8];
	for (int i = 0; i < 8; ++i) layer[i] = plan.layer_of(base[(size_t)i]);
	check(layer[0] == 0 && layer[7] == 7, "stable: the split runs from 0 to 7");

	bool kept = true;
	bool neighbour_ok = true;
	uint64_t extra = 100;
	for (int f = 0; f < 200; ++f) {
		now += 16;
		const uint64_t new_one = extra++;
		std::vector<uint64_t> frame_signatures;
		for (int i = 0; i < 8; ++i) {
			if (i == 3) frame_signatures.push_back(new_one);
			frame_signatures.push_back(base[(size_t)i]);
		}
		plan.begin_frame(now, 16);
		int previous = -1;
		for (uint64_t signature : frame_signatures) {
			int got = plan.use(signature);
			if (signature == new_one && got != previous) neighbour_ok = false;
			previous = got;
		}
		plan.end_frame();
		for (int i = 0; i < 8; ++i)
			kept = kept && plan.layer_of(base[(size_t)i]) == layer[i];
	}
	check(kept, "stable: 200 frames of changing notes move no known layer");
	check(neighbour_ok, "stable: a new signature takes the layer of the draw before it");
}

void test_split_rebuilds() {
	{
		xdh::LayerPlan plan;
		const std::vector<uint64_t> first = { 1, 2, 3, 4 };
		for (uint64_t t = 0; t <= 500; t += 50) frame(plan, t, 4, first);
		check(plan.count() == 4, "rebuild: the first screen has four layers");
		uint32_t plan_id = plan.plan_id();
		const std::vector<uint64_t> second = { 10, 11 };
		for (uint64_t t = 550; t <= 1100; t += 50) frame(plan, t, 4, second);
		check(plan.count() == 2 && plan.layer_of(10) == 0 && plan.layer_of(11) == 1,
				"rebuild: a background gone for 0.5 s starts a new split");
		check(plan.plan_id() != plan_id, "rebuild: the new split goes up in plan_id");
	}
	{
		xdh::LayerPlan plan;
		const std::vector<uint64_t> all = { 1, 2, 3, 4 };
		for (uint64_t t = 0; t <= 500; t += 50) frame(plan, t, 4, all);
		check(plan.count() == 4, "rebuild: a screen with four draws");
		const std::vector<uint64_t> quiet = { 1 };
		for (uint64_t t = 550; t <= 2600; t += 50) frame(plan, t, 4, quiet);
		check(plan.count() == 1, "rebuild: fewer than half used for 2 s starts a new split");
	}
}

void test_rules_free_limits() {
	const int count = 20;
	std::vector<uint64_t> signatures;
	for (int i = 0; i < count; ++i) signatures.push_back(1000u + (uint64_t)i);
	{
		xdh::LayerPlan plan;
		for (uint64_t t = 0; t <= 500; t += 100) frame_with_coverage(plan, t, 1, signatures, 0.1f);
		check(plan.count() == 2, "limits: 1 clamps to 2");
		check(plan.layer_of(signatures.front()) == 0, "limits: the background is layer 0");
		check(plan.layer_of(signatures.back()) == 1, "limits: the rest shares layer 1");
	}
	{
		xdh::LayerPlan plan;
		for (uint64_t t = 0; t <= 500; t += 100) frame_with_coverage(plan, t, 100, signatures, 0.1f);
		check(plan.count() == 16, "limits: 100 clamps to 16");
		check(near(plan.depth(0), 1.0f), "limits: sixteen layers start at 1");
		check(near(plan.depth(15), 0.0f), "limits: layer 15 is 0");
		check(near(plan.depth(16), 0.0f), "limits: layer 16 is beyond count");
	}
	{
		xdh::LayerPlan plan;
		for (uint64_t t = 0; t <= 500; t += 100) frame_with_coverage(plan, t, -5, signatures, 0.1f);
		check(plan.count() == 2, "limits: a negative limit clamps to 2");
	}
	{
		xdh::LayerPlan plan;
		plan.begin_frame(0, 10);
		plan.end_frame();
		check(plan.count() == 1, "limits: nothing known is still one layer");
		check(near(plan.depth(0), 0.0f), "limits: an empty plan has depth 0");
	}
}

void test_zero_coverage() {
	const uint64_t a = 1, b = 2, u = 3, c = 4, d = 5;
	xdh::LayerPlan plan;
	const std::vector<uint64_t> signatures = { a, b, u, c, d };
	plan.begin_frame(0, 4);
	for (uint64_t signature : signatures) plan.use(signature);
	plan.set_coverage(a, 0.1f, 0);
	plan.set_coverage(b, 0.1f, 0);
	plan.set_coverage(u, 0.0f, 0);
	plan.set_coverage(c, 0.1f, 0);
	plan.set_coverage(d, 0.1f, 0);
	plan.end_frame();
	for (int f = 1; f <= 6; ++f) frame(plan, (uint64_t)f * 100, 4, signatures);
	check(plan.count() == 4, "coverage: a draw that changes nothing does not take a layer");
	check(plan.layer_of(u) == 0, "coverage: it stays at layer 0");
	check(plan.layer_of(a) == 0 && plan.layer_of(b) == 1 && plan.layer_of(c) == 2
			&& plan.layer_of(d) == 3, "coverage: the others keep their layers");
	check(!plan.is_veil(u), "coverage: a draw that changes nothing is no veil");
}

void test_zero_coverage_keeps_frame_order() {
	const uint64_t background = 1, panel = 2, hidden = 3;
	xdh::LayerPlan plan;
	for (uint64_t t = 0; t <= 1000; t += 100) {
		plan.begin_frame(t, 4);
		plan.use(background);
		plan.use(panel);
		plan.use(hidden);
		plan.set_coverage(background, 0.2f, t);
		plan.set_coverage(panel, 0.2f, t);
		plan.set_coverage(hidden, 0.0f, t);
		plan.end_frame();
	}
	check(plan.count() == 2, "zero coverage order: the hidden draw takes no layer");
	plan.begin_frame(1100, 4);
	int first = plan.use(background);
	int high = plan.use(panel);
	int late = plan.use(hidden);
	plan.end_frame();
	check(first == 0 && high == 1, "zero coverage order: the visible draws keep 0 and 1");
	check(late >= high, "zero coverage order: a later draw never drops below the frame's highest layer");
}

void test_probes() {
	xdh::LayerPlan plan;
	const uint64_t a = 1, b = 2;
	plan.begin_frame(0, 4);
	plan.use(a);
	plan.use(b);
	plan.end_frame();
	plan.begin_frame(16, 4);
	check(plan.next_probe() == a, "probes: the first unknown signature of the last frame");
	check(plan.next_probe() == b, "probes: the second unknown signature");
	check(plan.next_probe() == 0, "probes: at most two a frame");
	plan.begin_frame(32, 4);
	check(plan.next_probe() == 0, "probes: nothing that waits for its result");
	plan.set_coverage(a, 0.2f, 32);
	plan.set_coverage(b, 0.2f, 32);
	plan.begin_frame(48, 4);
	plan.use(a);
	plan.use(b);
	plan.end_frame();
	plan.begin_frame(2032, 4);
	check(plan.next_probe() == a, "probes: the oldest measurement comes first");
	plan.set_coverage(a, 0.2f, 2032);
	check(plan.next_probe() == b, "probes: round robin goes on with B");
	check(plan.next_probe() == 0, "probes: round robin stops after two");
	plan.set_coverage(b, 0.2f, 2032);
	plan.begin_frame(2200, 4);
	check(plan.next_probe() == 0, "probes: no repeat before 2 s");

	xdh::LayerPlan ruled;
	auto rules = cabinet_rules();
	ruled.set_rules(rules.data(), (int)rules.size());
	ruled.begin_frame(0, 8);
	ruled.use(1, xdh::DrawFacts{ 3, 1080, 1080, 522 });
	ruled.end_frame();
	ruled.begin_frame(16, 8);
	check(ruled.next_probe() == 0, "probes: no coverage probes while the rules run");
}

void test_plan_id() {
	xdh::LayerPlan plan;
	auto rules = cabinet_rules();
	plan.set_rules(rules.data(), (int)rules.size());
	plan.begin_frame(0, 8);
	plan.use(1, xdh::DrawFacts{ 3, 1080, 1080, 522 });
	plan.end_frame();
	plan.begin_frame(16, 8);
	plan.use(1, xdh::DrawFacts{ 3, 1080, 1080, 522 });
	uint32_t base = plan.plan_id();
	plan.end_frame();
	check(plan.plan_id() == base, "plan id: the same draws keep it");

	xdh::LayerRule counted[2] = {
		rule(3, 1000, 1200, 1000, 1200, 100, 0, 0.0f, 1, 1, 1),
		rule(3, 0, 0, 0, 0, 100, 0, 0.0f, 2, 2, 0),
	};
	plan.set_rules(counted, 2);
	plan.begin_frame(32, 8);
	check(plan.plan_id() > base, "plan id: a rule change goes up");
	uint32_t before = plan.plan_id();
	plan.use(1, xdh::DrawFacts{ 3, 1080, 1080, 522 });
	plan.use(2, xdh::DrawFacts{ 3, 64, 64, 50 });
	plan.end_frame();
	plan.begin_frame(48, 8);
	plan.use(1, xdh::DrawFacts{ 3, 1080, 1080, 522 });
	plan.use(2, xdh::DrawFacts{ 3, 64, 64, 150 });
	plan.end_frame();
	check(plan.plan_id() == before, "plan id: a draw that crosses a count rule keeps it");
}

void test_rules_plan_id_stable() {
	xdh::LayerPlan plan;
	auto rules = cabinet_rules();
	plan.set_rules(rules.data(), (int)rules.size());
	plan.begin_frame(0, 8);
	plan.use(signature_of(2), kFacts[2]);
	plan.end_frame();

	uint32_t base = plan.plan_id();
	std::vector<int> after_start;
	for (int fact = 0; fact < 26; ++fact)
		if (kExpected[fact][1] >= 0) after_start.push_back(fact);
	std::mt19937 rng(20261227u);
	bool stable = true;
	bool active = true;
	uint64_t now = 0;
	for (int f = 0; f < 300; ++f) {
		now += 16;
		plan.begin_frame(now, 8);
		active = active && plan.rules_active();
		plan.use(signature_of(2), kFacts[2]);
		for (int fact : after_start) {
			if (fact == 2) continue;
			if (rng() % 2u == 0) plan.use(signature_of(fact), kFacts[fact]);
		}
		plan.end_frame();
		if (plan.plan_id() != base) stable = false;
	}
	check(active, "plan id: the rules stay active for all 300 frames");
	check(stable, "plan id: 300 frames of other after-start draws keep it");
}

void test_no_rules_shared_signature() {
	xdh::LayerPlan plan;
	const uint64_t background = 1, shared = 2, middle = 3, panel = 4;
	for (uint64_t t = 0; t <= 500; t += 100)
		frame_with_coverage(plan, t, 8, { background, shared, middle, panel }, 0.1f);
	check(plan.count() == 4 && plan.layer_of(shared) == 1 && plan.layer_of(panel) == 3,
			"shared signature: the split puts the reused draw on 1 and the panel on 3");

	plan.begin_frame(600, 8);
	int first = plan.use(shared);
	int over = plan.use(panel);
	int again = plan.use(shared);
	plan.set_coverage(shared, 0.1f, 600);
	plan.set_coverage(panel, 0.1f, 600);
	plan.end_frame();
	check(first == 1 && over == 3 && again == 3,
			"shared signature: a later part rises to the highest layer so far (1, 3, 3)");
	check(plan.layer_of(shared) == 1, "shared signature: its own layer stays 1");
}

void test_two_halves_raise_per_half() {
	xdh::LayerPlan plan;
	plan.set_two_halves(true);
	const uint64_t background = 1;
	const uint64_t left[3] = { 10, 11, 12 };
	const uint64_t right[3] = { 20, 21, 22 };
	auto measure = [&](uint64_t t) {
		plan.set_coverage_halves(background, 0.9f, 0.9f, t);
		for (int i = 0; i < 3; ++i) {
			plan.set_coverage_halves(left[i], 0.1f, 0.0f, t);
			plan.set_coverage_halves(right[i], 0.0f, 0.1f, t);
		}
	};
	for (uint64_t t = 0; t <= 500; t += 100) {
		plan.begin_frame(t, 4);
		int layer[2];
		plan.use_two(background, layer);
		for (int i = 0; i < 3; ++i) plan.use_two(left[i], layer);
		for (int i = 0; i < 3; ++i) plan.use_two(right[i], layer);
		measure(t);
		plan.end_frame();
	}
	check(plan.count() == 4, "two halves: four layers from the background and three parts per half");
	check(plan.layer_of(background, 0) == 0 && plan.layer_of(background, 1) == 0,
			"two halves: the background is layer 0 on both sides");
	check(plan.layer_of(left[0], 0) == 1 && plan.layer_of(right[0], 1) == 1
			&& plan.layer_of(left[2], 0) == 3 && plan.layer_of(right[2], 1) == 3,
			"two halves: the same order gets the same layers on both sides");

	plan.begin_frame(600, 4);
	int layer[2];
	plan.use_two(background, layer);
	int left_layers[3][2];
	int right_layers[3][2];
	for (int i = 0; i < 3; ++i) plan.use_two(left[i], left_layers[i]);
	for (int i = 0; i < 3; ++i) plan.use_two(right[i], right_layers[i]);
	measure(600);
	plan.end_frame();
	check(left_layers[0][0] == 1 && left_layers[1][0] == 2 && left_layers[2][0] == 3,
			"two halves: the left half keeps its own order");
	check(right_layers[0][1] == 1 && right_layers[1][1] == 2 && right_layers[2][1] == 3,
			"two halves: the right half is raised only by draws of its own half");
	check(right_layers[0][0] < 0 && right_layers[1][0] < 0 && right_layers[2][0] < 0,
			"two halves: a draw that touches only the right half leaves the left half alone");
}

void test_two_halves_shared_signature_and_order() {
	xdh::LayerPlan plan;
	plan.set_two_halves(true);
	const uint64_t background = 1, x = 10, left_only = 11, right_only = 12;
	auto measure = [&](uint64_t t) {
		plan.set_coverage_halves(background, 0.9f, 0.9f, t);
		plan.set_coverage_halves(x, 0.5f, 0.1f, t);
		plan.set_coverage_halves(left_only, 0.1f, 0.0f, t);
		plan.set_coverage_halves(right_only, 0.0f, 0.1f, t);
	};
	for (uint64_t t = 0; t <= 500; t += 100) {
		plan.begin_frame(t, 8);
		int layer[2];
		plan.use_two(background, layer);
		plan.use_two(left_only, layer);
		plan.use_two(x, layer);
		plan.use_two(right_only, layer);
		measure(t);
		plan.end_frame();
	}
	check(plan.layer_of(background, 0) == 0 && plan.layer_of(left_only, 0) == 1
			&& plan.layer_of(x, 0) == 2,
			"two halves: the left half follows its own first-use order");
	check(plan.layer_of(background, 1) == 0 && plan.layer_of(x, 1) == 1
			&& plan.layer_of(right_only, 1) == 2,
			"two halves: the right half follows its own first-use order");
	check(plan.layer_of(x, 0) != plan.layer_of(x, 1),
			"two halves: one signature can have a different layer per half");
	check(plan.is_veil(x, 0) && !plan.is_veil(x, 1),
			"two halves: veil coverage is judged per half");
}

void test_two_halves_full_width_count_run() {
	xdh::LayerPlan plan;
	plan.set_two_halves(true);
	const uint64_t background = 1, left_a = 10, left_b = 11, right_a = 20, right_b = 21, full = 30;
	auto measure = [&](uint64_t t) {
		plan.set_coverage_halves(background, 0.9f, 0.9f, t);
		plan.set_coverage_halves(left_a, 0.1f, 0.0f, t);
		plan.set_coverage_halves(left_b, 0.1f, 0.0f, t);
		plan.set_coverage_halves(right_a, 0.0f, 0.1f, t);
		plan.set_coverage_halves(right_b, 0.0f, 0.1f, t);
		plan.set_coverage_halves(full, 0.5f, 0.5f, t);
	};
	for (uint64_t t = 0; t <= 500; t += 100) {
		plan.begin_frame(t, 8);
		int layer[2];
		plan.use_two(background, layer);
		plan.use_two(left_a, layer);
		plan.use_two(right_a, layer);
		plan.use_two(full, layer);
		plan.use_two(left_b, layer);
		plan.use_two(right_b, layer);
		measure(t);
		plan.end_frame();
	}
	check(plan.layer_of(full, 0) == 2 && plan.layer_of(full, 1) == 2,
			"two halves: a draw over both halves is in the same place on both sides");
	plan.begin_frame(600, 8);
	int layer[2];
	plan.use_two(background, layer);
	plan.use_two(left_a, layer);
	plan.use_two(full, layer);
	plan.use_two(left_b, layer);
	int right_after[2];
	plan.use_two(right_a, right_after);
	int right_last[2];
	plan.use_two(right_b, right_last);
	measure(600);
	plan.end_frame();
	check(right_after[1] == 2 && right_after[0] < 0,
			"two halves: a draw over both halves raises the right half to its own layer, not the left half's");
	check(right_last[1] == 3 && right_last[0] < 0,
			"two halves: the right half keeps its own order after the full draw");
}

void test_two_halves_flat_until_usable() {
	xdh::LayerPlan plan;
	plan.set_two_halves(true);
	const uint64_t bg = 1, a = 2, b = 3, new_bg = 4, new_a = 5, new_b = 6;
	auto measure_first = [&](uint64_t t) {
		plan.set_coverage_halves(bg, 0.9f, 0.9f, t);
		plan.set_coverage_halves(a, 0.1f, 0.1f, t);
		plan.set_coverage_halves(b, 0.1f, 0.1f, t);
	};
	for (uint64_t t = 0; t <= 500; t += 100) {
		plan.begin_frame(t, 5);
		int layer[2];
		plan.use_two(bg, layer);
		plan.use_two(a, layer);
		plan.use_two(b, layer);
		measure_first(t);
		plan.end_frame();
	}
	check(plan.count() == 3 && plan.two_halves_usable(),
			"two halves: a learned split with a measured background is usable");
	check(near(plan.depth(0), 1.0f) && near(plan.depth(2), 0.0f),
			"two halves: a usable split runs from depth 1 to 0");

	// A new screen before its probes return: the old split is still there, but it is not this screen's.
	plan.begin_frame(600, 5);
	int layer[2];
	plan.use_two(new_bg, layer);
	plan.use_two(new_a, layer);
	plan.use_two(new_b, layer);
	plan.end_frame();
	check(!plan.two_halves_usable(),
			"two halves: a new screen with an unmeasured background has no usable split");
	check(near(plan.depth(0), 0.0f),
			"two halves: no usable split has no full-depth layer");

	// Even with the new background measured at once, the stale split is not usable until it is rebuilt.
	plan.begin_frame(700, 5);
	plan.use_two(new_bg, layer);
	plan.use_two(new_a, layer);
	plan.use_two(new_b, layer);
	plan.set_coverage_halves(new_bg, 0.9f, 0.9f, 700);
	plan.set_coverage_halves(new_a, 0.1f, 0.1f, 700);
	plan.set_coverage_halves(new_b, 0.1f, 0.1f, 700);
	plan.end_frame();
	check(!plan.two_halves_usable() && near(plan.depth(0), 0.0f),
			"two halves: the stale split stays flat while the new draws are gathered in layer 0");

	for (uint64_t t = 800; t <= 1300; t += 100) {
		plan.begin_frame(t, 5);
		plan.use_two(new_bg, layer);
		plan.use_two(new_a, layer);
		plan.use_two(new_b, layer);
		plan.set_coverage_halves(new_bg, 0.9f, 0.9f, t);
		plan.set_coverage_halves(new_a, 0.1f, 0.1f, t);
		plan.set_coverage_halves(new_b, 0.1f, 0.1f, t);
		plan.end_frame();
	}
	check(plan.two_halves_usable(),
			"two halves: the rebuilt split is usable after the background stayed for half a second");
	check(plan.layer_of(new_bg, 0) == 0 && plan.layer_of(new_bg, 1) == 0
			&& plan.layer_of(new_a, 0) == 1 && plan.layer_of(new_a, 1) == 1
			&& plan.layer_of(new_b, 0) == 2 && plan.layer_of(new_b, 1) == 2,
			"two halves: the rebuilt split spreads each half's order the same way");
	check(near(plan.depth(0), 1.0f), "two halves: the rebuilt split gives layer 0 depth 1");
}

// The real two-player frame draws every signature once for the left player and then the same signature
// again for the right player. The two draws are separate occurrences, so the right player's draw must not
// inherit the layer the left player raised the signature to.
void test_two_halves_same_signatures_per_half() {
	xdh::LayerPlan plan;
	plan.set_two_halves(true);
	const uint64_t bg = 1, a = 2, b = 3;
	auto measure = [&](uint64_t t) {
		for (uint64_t sig : { bg, a, b }) {
			float share = sig == bg ? 0.9f : 0.1f;
			plan.set_coverage_occurrence(sig, 0, 2, share, 0.0f, t);
			plan.set_coverage_occurrence(sig, 1, 2, 0.0f, share, t);
		}
	};
	plan.begin_frame(0, 8);
	int layer[2];
	plan.use_two(bg, layer);
	plan.use_two(a, layer);
	plan.use_two(b, layer);
	plan.use_two(bg, layer);
	plan.use_two(a, layer);
	plan.use_two(b, layer);
	check(!plan.two_halves_usable() && near(plan.depth(0), 0.0f),
			"same signatures: two unmeasured halves stay flat");
	plan.end_frame();
	measure(0);
	for (uint64_t t = 100; t <= 600; t += 100) {
		plan.begin_frame(t, 8);
		plan.use_two(bg, layer);
		plan.use_two(a, layer);
		plan.use_two(b, layer);
		plan.use_two(bg, layer);
		plan.use_two(a, layer);
		plan.use_two(b, layer);
		plan.end_frame();
		measure(t);
	}
	check(plan.count() == 3, "same signatures: the same draws in both halves give three layers");
	check(plan.two_halves_usable(), "same signatures: both halves with the same parts are usable");
	plan.begin_frame(700, 8);
	int l_bg[2], l_a[2], l_b[2], r_bg[2], r_a[2], r_b[2];
	plan.use_two(bg, l_bg);
	plan.use_two(a, l_a);
	plan.use_two(b, l_b);
	plan.use_two(bg, r_bg);
	plan.use_two(a, r_a);
	plan.use_two(b, r_b);
	plan.end_frame();
	measure(700);
	check(l_bg[0] == 0 && l_a[0] == 1 && l_b[0] == 2,
			"same signatures: player 1 runs 0, 1, 2 on the left");
	check(r_bg[1] == 0 && r_a[1] == 1 && r_b[1] == 2,
			"same signatures: player 2 runs 0, 1, 2 on the right instead of inheriting 2");
	check(l_bg[1] < 0 && l_a[1] < 0 && l_b[1] < 0 && r_bg[0] < 0 && r_a[0] < 0 && r_b[0] < 0,
			"same signatures: every draw counts only for its own half");
}

// A card signature drawn twice in each half: occurrences 0 and 1 belong to the left, 2 and 3 to the right.
void test_two_halves_repeated_occurrences_in_half() {
	xdh::LayerPlan plan;
	plan.set_two_halves(true);
	const uint64_t bg = 1, card = 2, other = 3;
	auto measure = [&](uint64_t t) {
		plan.set_coverage_occurrence(bg, 0, 2, 0.9f, 0.0f, t);
		plan.set_coverage_occurrence(bg, 1, 2, 0.0f, 0.9f, t);
		plan.set_coverage_occurrence(card, 0, 4, 0.1f, 0.0f, t);
		plan.set_coverage_occurrence(card, 1, 4, 0.1f, 0.0f, t);
		plan.set_coverage_occurrence(card, 2, 4, 0.0f, 0.1f, t);
		plan.set_coverage_occurrence(card, 3, 4, 0.0f, 0.1f, t);
		plan.set_coverage_occurrence(other, 0, 2, 0.1f, 0.0f, t);
		plan.set_coverage_occurrence(other, 1, 2, 0.0f, 0.1f, t);
	};
	for (uint64_t t = 0; t <= 600; t += 100) {
		plan.begin_frame(t, 8);
		int layer[2];
		plan.use_two(bg, layer);
		plan.use_two(card, layer);
		plan.use_two(card, layer);
		plan.use_two(other, layer);
		plan.use_two(bg, layer);
		plan.use_two(card, layer);
		plan.use_two(card, layer);
		plan.use_two(other, layer);
		plan.end_frame();
		measure(t);
	}
	check(plan.count() == 3 && plan.two_halves_usable(),
			"repeated occurrences: two cards per half still make three layers and a usable split");
	check(plan.layer_of(card, 0) == 1 && plan.layer_of(card, 1) == 1,
			"repeated occurrences: the card holds the same layer on both sides");
	plan.begin_frame(700, 8);
	int layers[8][2];
	plan.use_two(bg, layers[0]);
	plan.use_two(card, layers[1]);
	plan.use_two(card, layers[2]);
	plan.use_two(other, layers[3]);
	plan.use_two(bg, layers[4]);
	plan.use_two(card, layers[5]);
	plan.use_two(card, layers[6]);
	plan.use_two(other, layers[7]);
	plan.end_frame();
	measure(700);
	check(layers[0][0] == 0 && layers[1][0] == 1 && layers[2][0] == 1 && layers[3][0] == 2,
			"repeated occurrences: the two left cards are on layer 1, the left other on 2");
	check(layers[4][1] == 0 && layers[5][1] == 1 && layers[6][1] == 1 && layers[7][1] == 2,
			"repeated occurrences: the two right cards are on layer 1, the right other on 2");
	check(layers[1][1] < 0 && layers[2][1] < 0 && layers[3][1] < 0 && layers[5][0] < 0
			&& layers[6][0] < 0 && layers[7][0] < 0,
			"repeated occurrences: cards of one half leave the other half alone");
}

// A busy screen without rules for two at 60 frames per second: the number of notes changes several times a second, coverage comes back
// two frames after a probe and at most two signatures are probed per frame, as in the hook.
void test_two_halves_busy() {
	xdh::LayerPlan plan;
	plan.set_two_halves(true);
	const uint64_t bg = 1, note = 2, ring = 3, text = 4;
	struct Pending { uint64_t signature; int due; int notes_left; int notes_right; };
	std::vector<Pending> pending;
	int usable = 0, frames = 0, changes = 0, wrong = 0, notes = 0;
	bool before = false;
	for (int f = 0; f < 900; ++f) {
		uint64_t t = 1000 + (uint64_t)f * 1000 / 60;
		int left = 1 + (f / 20) % 4, right = 1 + (f / 28) % 3;
		plan.begin_frame(t, 5);
		for (int i = 0; i < 2; ++i) {
			uint64_t signature = plan.next_probe();
			if (signature) pending.push_back({ signature, f + 2, left, right });
		}
		int layer[2];
		for (int h = 0; h < 2; ++h) {
			plan.use_two(bg, layer);
			for (int n = 0; n < (h == 0 ? left : right); ++n) {
				plan.use_two(note, layer);
				if (f >= 300) {
					++notes;
					if (layer[h] != plan.layer_of(note, h)) ++wrong;
				}
			}
			plan.use_two(ring, layer);
			plan.use_two(text, layer);
		}
		bool now = plan.two_halves_usable();
		plan.end_frame();
		if (f >= 300) {
			++frames;
			if (now) ++usable;
			if (f > 300 && now != before) ++changes;
		}
		before = now;
		for (size_t i = 0; i < pending.size();) {
			if (pending[i].due > f) { ++i; continue; }
			Pending p = pending[i];
			pending.erase(pending.begin() + i);
			int l = p.signature == note ? p.notes_left : 1, r = p.signature == note ? p.notes_right : 1;
			float share = p.signature == bg ? 0.9f : 0.05f;
			for (int o = 0; o < l + r; ++o)
				plan.set_coverage_occurrence(p.signature, o, l + r, o < l ? share : 0.0f, o < l ? 0.0f : share, t);
		}
	}
	printf("busy: 3D in %d of %d frames, %d changes between flat and 3D, %d of %d notes on another layer\n",
			usable, frames, changes, wrong, notes);
	check(usable == frames && changes == 0, "busy: the effect stays while the number of notes changes");
	check(wrong * 5 < notes, "busy: at most a fifth of the notes wait for their new half");
}

// When a signature starts being drawn a different number of times, the picture keeps its depth with the old
// halves until the new ones are measured.
void test_two_halves_occurrence_count_change() {
	xdh::LayerPlan plan;
	plan.set_two_halves(true);
	const uint64_t bg = 1, ui = 2, other = 3;
	auto measure = [&](uint64_t t, int ui_count) {
		plan.set_coverage_occurrence(bg, 0, 2, 0.9f, 0.0f, t);
		plan.set_coverage_occurrence(bg, 1, 2, 0.0f, 0.9f, t);
		if (ui_count == 2) {
			plan.set_coverage_occurrence(ui, 0, 2, 0.1f, 0.0f, t);
			plan.set_coverage_occurrence(ui, 1, 2, 0.0f, 0.1f, t);
		} else {
			plan.set_coverage_occurrence(ui, 0, 3, 0.1f, 0.0f, t);
			plan.set_coverage_occurrence(ui, 1, 3, 0.1f, 0.0f, t);
			plan.set_coverage_occurrence(ui, 2, 3, 0.0f, 0.1f, t);
		}
		plan.set_coverage_occurrence(other, 0, 2, 0.1f, 0.0f, t);
		plan.set_coverage_occurrence(other, 1, 2, 0.0f, 0.1f, t);
	};
	for (uint64_t t = 0; t <= 600; t += 100) {
		plan.begin_frame(t, 8);
		int layer[2];
		plan.use_two(bg, layer);
		plan.use_two(ui, layer);
		plan.use_two(other, layer);
		plan.use_two(bg, layer);
		plan.use_two(ui, layer);
		plan.use_two(other, layer);
		plan.end_frame();
		measure(t, 2);
	}
	check(plan.two_halves_usable(), "occurrence count: one ui draw per half is usable");

	plan.begin_frame(700, 8);
	int layer[2];
	plan.use_two(bg, layer);
	plan.use_two(ui, layer);
	plan.use_two(ui, layer);
	plan.use_two(other, layer);
	plan.use_two(bg, layer);
	plan.use_two(ui, layer);
	plan.use_two(other, layer);
	check(plan.two_halves_usable() && near(plan.depth(0), 1.0f),
			"occurrence count: a new draw count keeps the effect");
	plan.end_frame();

	plan.begin_frame(716, 8);
	plan.use_two(bg, layer);
	plan.use_two(ui, layer);
	plan.use_two(ui, layer);
	plan.use_two(other, layer);
	plan.use_two(bg, layer);
	plan.use_two(ui, layer);
	plan.use_two(other, layer);
	check(plan.two_halves_usable(), "occurrence count: also while the new halves are not measured");
	plan.end_frame();
	measure(716, 3);

	plan.begin_frame(732, 8);
	int l_bg[2], l_ui0[2], l_ui1[2], l_other[2], r_bg[2], r_ui[2], r_other[2];
	plan.use_two(bg, l_bg);
	plan.use_two(ui, l_ui0);
	plan.use_two(ui, l_ui1);
	plan.use_two(other, l_other);
	plan.use_two(bg, r_bg);
	plan.use_two(ui, r_ui);
	plan.use_two(other, r_other);
	check(plan.two_halves_usable(),
			"occurrence count: and with the new halves");
	plan.end_frame();
	check(l_ui0[0] == 1 && l_ui1[0] == 1 && l_ui0[1] < 0 && l_ui1[1] < 0,
			"occurrence count: both left ui draws stay on the left layer 1");
	check(r_ui[1] == 1 && r_ui[0] < 0,
			"occurrence count: the right ui draw uses the new right mask instead of the stale one");
}

void test_forgetting() {
	xdh::LayerPlan plan;
	const uint64_t a = 1, b = 2, c = 3;
	for (uint64_t t = 0; t <= 500; t += 100) frame(plan, t, 4, { a, b, c });
	check(plan.count() == 3, "forgetting: three layers");
	for (uint64_t t = 1000; t <= 59000; t += 1000) frame(plan, t, 4, { b, c });
	plan.begin_frame(59999, 4);
	plan.use(a);
	plan.use(b);
	plan.use(c);
	plan.end_frame();
	for (uint64_t t = 60099; t <= 60500; t += 100) frame(plan, t, 4, { a, b, c });
	check(plan.count() >= 1 && plan.layer_of(a) < plan.count(), "forgetting: a signature used near 60 s stays");
	plan.clear();
	check(plan.count() == 1 && plan.layer_of(a) == 0 && plan.next_probe() == 0,
			"forgetting: clear forgets everything");
}

void test_overflow() {
	const int count = 300;
	std::vector<uint64_t> signatures;
	for (int i = 0; i < count; ++i) signatures.push_back(2000u + (uint64_t)i);
	xdh::LayerPlan plan;
	for (uint64_t t = 0; t <= 600; t += 100) frame_with_coverage(plan, t, 16, signatures, 0.5f);
	check(plan.count() >= 2 && plan.count() <= 16, "overflow: layer count stays in range");
	bool in_range = true;
	for (uint64_t signature : signatures) {
		int layer = plan.layer_of(signature);
		if (layer < 0 || layer >= plan.count()) in_range = false;
	}
	check(in_range, "overflow: every layer index is in range");
}

void test_rules_free_random() {
	xdh::LayerPlan plan;
	const int count = 40;
	uint64_t signatures[40];
	std::vector<uint64_t> list;
	for (int i = 0; i < count; ++i) {
		signatures[i] = 3000u + (uint64_t)i;
		list.push_back(signatures[i]);
	}
	const std::vector<uint64_t> fixed(list);
	std::mt19937 rng(1234567u);
	uint64_t now = 0;
	plan.begin_frame(now, 10);
	for (int i = 0; i < count; ++i) {
		plan.use(signatures[i]);
		plan.set_coverage(signatures[i], i == 0 ? 0.3f : 0.05f, now);
	}
	plan.end_frame();

	bool ok = true;
	int fail_frame = 0;
	const char *fail_what = "";
	auto verify = [&](bool condition, int frame, const char *what) {
		if (!condition && ok) {
			ok = false;
			fail_frame = frame;
			fail_what = what;
		}
	};

	for (int f = 0; f < 10000; ++f) {
		now += 16u + static_cast<uint64_t>(rng() % 25u);
		if (rng() % 200u == 0) now += 600;
		int limit = 2 + static_cast<int>(rng() % 15u);
		if (rng() % 50u == 0) limit = static_cast<int>(rng() % 40u) - 10;
		plan.begin_frame(now, limit);
		for (int i = count - 1; i > 0; --i) {
			int j = static_cast<int>(rng() % static_cast<unsigned>(i + 1));
			std::swap(list[(size_t)i], list[(size_t)j]);
		}
		for (int i = 0; i < count; ++i) plan.use(list[(size_t)i]);
		plan.set_coverage(signatures[0], 0.3f, now);
		if (rng() % 3u == 0) {
			int k = static_cast<int>(rng() % static_cast<unsigned>(count));
			plan.set_coverage(signatures[k], static_cast<float>(rng() % 1001u) / 1000.0f, now);
		}
		uint64_t first = plan.next_probe();
		uint64_t second = plan.next_probe();
		verify(plan.next_probe() == 0, f, "third probe in one frame");
		verify(first == 0 || first != second, f, "the same probe handed out twice");
		plan.end_frame();

		int layers = plan.count();
		verify(layers >= 1 && layers <= 16, f, "count out of range");
		int previous = -1;
		for (int i = 0; i < count; ++i) {
			int layer = plan.layer_of(fixed[(size_t)i]);
			verify(layer >= 0 && layer < layers, f, "layer index out of range");
			if (previous >= 0) verify(previous <= layer, f, "layers decrease along the list");
			previous = layer;
		}
		verify(plan.layer_of(signatures[0]) == 0, f, "the first covering signature is not on 0");
		if (layers > 1) {
			verify(near(plan.depth(0), 1.0f), f, "depth 0 is not 1");
			verify(near(plan.depth(layers - 1), 0.0f), f, "the last depth is not 0");
		} else {
			verify(near(plan.depth(0), 0.0f), f, "a single layer does not have depth 0");
		}
		verify(near(plan.depth(layers), 0.0f), f, "depth beyond count is not 0");
		verify(near(plan.depth(-1), 0.0f), f, "negative depth is not 0");
	}
	++g_checks;
	if (ok) {
		std::printf("PASS random 10000 frames\n");
	} else {
		++g_failures;
		std::printf("FAIL random 10000 frames (frame %d: %s)\n", fail_frame, fail_what);
	}
}

} // namespace

int main() {
	test_rule_fixture();
	test_rule_start_window();
	test_rule_match_order();
	test_rule_count_and_width_limits();
	test_rules_free_waits_for_background();
	test_rules_free_keeps_known_layers();
	test_split_rebuilds();
	test_rules_free_limits();
	test_zero_coverage();
	test_zero_coverage_keeps_frame_order();
	test_probes();
	test_plan_id();
	test_rules_plan_id_stable();
	test_no_rules_shared_signature();
	test_two_halves_raise_per_half();
	test_two_halves_shared_signature_and_order();
	test_two_halves_full_width_count_run();
	test_two_halves_flat_until_usable();
	test_two_halves_same_signatures_per_half();
	test_two_halves_repeated_occurrences_in_half();
	test_two_halves_busy();
	test_two_halves_occurrence_count_change();
	test_forgetting();
	test_overflow();
	test_rules_free_random();
	std::printf("%d checks, %d failed\n", g_checks, g_failures);
	return g_failures == 0 ? 0 : 1;
}
