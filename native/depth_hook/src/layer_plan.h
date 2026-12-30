#pragma once
// Gives the draws of a flat game their layers. With rules each draw is decided by its own facts and
// whether the start of the frame was already drawn. Without rules the plan learns one split, keeps it,
// and only makes a new one when the screen changed. Header only, no Direct3D.

#include <cstdint>
#include <cstring>

namespace xdh {

// The draw facts the rules match. blend: 0 unknown, 1 opaque, 2 source alpha 5/6, 3 premultiplied 1/6.
struct DrawFacts {
	uint32_t blend = 0;
	uint32_t width = 0;
	uint32_t height = 0;
	uint32_t count = 0;
};

// One rule, the layout of xrcade::DepthRule in depth_block.h.
struct LayerRule {
	uint32_t blend = 0;
	uint32_t min_width = 0, max_width = 0;
	uint32_t min_height = 0, max_height = 0;
	uint32_t min_count = 0, max_count = 0;
	float min_ratio = 0.0f;
	uint32_t when = 0;
	int32_t layer = -1;
	uint32_t starts = 0;
};

class LayerPlan {
public:
	static constexpr int kMaxSignatures = 256;
	static constexpr int kMaxLayers = 16;
	static constexpr int kMaxRules = 16;
	static constexpr int kRuleLayers = 5;
	static constexpr uint64_t kForgetMs = 60000;
	static constexpr uint64_t kParticipateMs = 10000;
	static constexpr uint64_t kSplitMs = 500;
	static constexpr uint64_t kStartHoldMs = 500;
	static constexpr uint64_t kUsedMs = 2000;
	static constexpr uint64_t kReprobeMs = 2000;
	static constexpr uint64_t kRecountMs = 100; // the number of draws changed: measure again, but not every frame
	static constexpr uint64_t kBackgroundGoneMs = 100; // the split belongs to another screen
	static constexpr uint64_t kMeasureWaitMs = 1500; // longest wait for draws that are never measured
	static constexpr int kProbesPerFrame = 2;
	static constexpr int kSampleCount = 8; // probes are about two seconds apart
	static constexpr int kMaxOccurrences = 32; // draws of one signature in a frame
	// The background alone takes the far end. The play field and what is drawn on it stay close together,
	// otherwise hits drift away from their targets when seen from the side.
	static constexpr float kFrontShare = 0.4f;

	void begin_frame(uint64_t now_ms, int layer_limit);
	void set_rules(const LayerRule *rules, int count);
	int use(uint64_t signature, const DrawFacts &facts);
	int use(uint64_t signature) { return use(signature, DrawFacts()); }
	void set_two_halves(bool on);
	bool two_halves() const { return two_halves_; }
	void use_two(uint64_t signature, const DrawFacts &facts, int layer_out[2]);
	void use_two(uint64_t signature, int layer_out[2]) { use_two(signature, DrawFacts(), layer_out); }
	int layer_of(uint64_t signature) const;
	int layer_of(uint64_t signature, int half) const;
	bool is_veil(uint64_t signature) const;
	bool is_veil(uint64_t signature, int half) const;
	uint64_t next_probe();
	void set_coverage(uint64_t signature, float share, uint64_t now_ms);
	void set_coverage_halves(uint64_t signature, float left_share, float right_share, uint64_t now_ms);
	void set_coverage_occurrence(uint64_t signature, int occurrence, int occurrence_count, float left_share,
			float right_share, uint64_t now_ms);
	void drop_probe(uint64_t signature);
	void end_frame();
	int count() const;
	float depth(int layer) const;
	bool rules_active() const { return rules_active_; }
	bool two_halves_usable() const;
	uint32_t plan_id() const { return plan_id_; }
	void clear();

private:
	struct Sample {
		uint64_t time_ms;
		float share;
		float left_share;
		float right_share;
	};

	struct Entry {
		uint64_t signature = 0;
		uint64_t last_use_ms = 0;
		uint64_t last_use_frame = 0;
		uint64_t last_measure_ms = 0;
		uint64_t drop_frame = ~static_cast<uint64_t>(0);
		int sample_next = 0;
		int sample_count = 0;
		int layer = 0;
		bool ever_used = false;
		bool in_split = false;
		bool outstanding = false;
		uint16_t pad = 0;
		int half_layer[2] = {};
		bool half_in_split[2] = {};
		uint64_t half_last_use_ms[2] = {};
		uint64_t half_last_use_frame[2] = {};
		uint32_t half_order[2] = {};
		uint64_t half_order_frame[2] = { ~static_cast<uint64_t>(0), ~static_cast<uint64_t>(0) };
		float occ_left[kMaxOccurrences] = {};
		float occ_right[kMaxOccurrences] = {};
		uint64_t occ_time_ms = 0;
		uint64_t occ_frame = ~static_cast<uint64_t>(0);
		uint16_t occ_count = 0;
		uint16_t occ_index = 0;
		uint32_t occ_mask = 0;
		bool recount = false;
		Sample samples[kSampleCount] = {};
	};

	int find(uint64_t signature) const;
	void insert(uint64_t signature);
	void erase(int at);
	void evict_one();
	void forget_before(uint64_t now_ms);
	float coverage_of(const Entry &entry, uint64_t now_ms) const;
	float coverage_of_half(const Entry &entry, int half, uint64_t now_ms) const;
	bool occurrences_complete(const Entry &entry) const;
	bool occurrences_fresh(const Entry &entry, uint64_t now_ms) const;
	bool visible(const Entry &entry) const;
	bool visible(const Entry &entry, int half) const;
	int layer_without_rules(Entry &entry);
	int layer_without_rules(Entry &entry, int half);
	bool rule_matches(const LayerRule &rule, const DrawFacts &facts, bool started) const;
	void build_split();
	void build_split_both();
	bool split_should_change(uint64_t now_ms) const;
	bool split_should_change(int half) const;

	Entry entries_[kMaxSignatures];
	int entry_count_ = 0;
	int cursor_ = -1;
	int layer_limit_ = kMaxLayers;
	uint64_t now_ms_ = 0;
	uint64_t frame_ = 0;
	int probes_this_frame_ = 0;

	LayerRule rules_[kMaxRules];
	int rule_count_ = 0;
	bool rules_dirty_ = false;
	bool rules_active_ = false;
	bool has_start_ = false;
	uint64_t last_start_ms_ = 0;
	bool started_this_frame_ = false;
	int current_layer_ = 0;
	int frame_high_layer_ = 0;
	uint64_t frame_first_ = 0;
	uint64_t frame_first_visible_ = 0;

	bool split_ready_ = false;
	uint64_t bg_sig_ = 0;
	uint64_t bg_since_ms_ = 0;
	int split_layers_ = 1;
	int split_count_ = 0;

	bool two_halves_ = false;
	int half_current_layer_[2] = {};
	int half_frame_high_[2] = {};
	uint64_t half_frame_first_[2] = {};
	uint64_t half_frame_first_visible_[2] = {};
	bool half_split_ready_[2] = {};
	uint64_t half_bg_sig_[2] = {};
	uint64_t half_bg_since_ms_[2] = {};
	int half_split_count_[2] = {};
	uint32_t half_order_seq_[2] = {};
	uint64_t half_split_bg_[2] = {}; // first draw of the split
	uint64_t half_split_bg_ms_[2] = {}; // when it was drawn last
	uint64_t build_wanted_ms_ = 0;

	uint32_t plan_id_ = 0;
};

inline void LayerPlan::clear() {
	for (int i = 0; i < kMaxSignatures; ++i) entries_[i] = Entry();
	entry_count_ = 0;
	cursor_ = -1;
	layer_limit_ = kMaxLayers;
	now_ms_ = 0;
	frame_ = 0;
	probes_this_frame_ = 0;
	rule_count_ = 0;
	rules_dirty_ = false;
	rules_active_ = false;
	has_start_ = false;
	last_start_ms_ = 0;
	started_this_frame_ = false;
	current_layer_ = 0;
	frame_high_layer_ = 0;
	frame_first_ = 0;
	frame_first_visible_ = 0;
	split_ready_ = false;
	bg_sig_ = 0;
	bg_since_ms_ = 0;
	split_layers_ = 1;
	split_count_ = 0;
	half_current_layer_[0] = half_current_layer_[1] = 0;
	half_frame_high_[0] = half_frame_high_[1] = 0;
	half_frame_first_[0] = half_frame_first_[1] = 0;
	half_frame_first_visible_[0] = half_frame_first_visible_[1] = 0;
	half_split_ready_[0] = half_split_ready_[1] = false;
	half_bg_sig_[0] = half_bg_sig_[1] = 0;
	half_bg_since_ms_[0] = half_bg_since_ms_[1] = 0;
	half_split_count_[0] = half_split_count_[1] = 0;
	half_order_seq_[0] = half_order_seq_[1] = 0;
	half_split_bg_[0] = half_split_bg_[1] = 0;
	half_split_bg_ms_[0] = half_split_bg_ms_[1] = 0;
	build_wanted_ms_ = 0;
	plan_id_ = 0;
}

inline void LayerPlan::set_rules(const LayerRule *rules, int count) {
	if (count < 0) count = 0;
	if (count > kMaxRules) count = kMaxRules;
	if (count == rule_count_) {
		bool same = true;
		for (int i = 0; i < count && same; ++i)
			same = std::memcmp(&rules_[i], &rules[i], sizeof(LayerRule)) == 0;
		if (same) return;
	}
	for (int i = 0; i < count; ++i) rules_[i] = rules[i];
	rule_count_ = count;
	rules_dirty_ = true;
}

inline void LayerPlan::set_two_halves(bool on) {
	if (two_halves_ == on) return;
	two_halves_ = on;
	clear();
}

inline void LayerPlan::begin_frame(uint64_t now_ms, int layer_limit) {
	now_ms_ = now_ms;
	if (layer_limit < 2) layer_limit = 2;
	if (layer_limit > kMaxLayers) layer_limit = kMaxLayers;
	layer_limit_ = layer_limit;
	++frame_;
	cursor_ = -1;
	probes_this_frame_ = 0;
	forget_before(now_ms);
	if (split_ready_ && split_count_ == 0) {
		split_ready_ = false;
		bg_sig_ = 0;
	}
	started_this_frame_ = false;
	current_layer_ = 0;
	frame_high_layer_ = 0;
	frame_first_ = 0;
	frame_first_visible_ = 0;
	for (int h = 0; h < 2; ++h) {
		if (half_split_ready_[h] && half_split_count_[h] == 0) {
			half_split_ready_[h] = false;
			half_bg_sig_[h] = 0;
		}
		half_current_layer_[h] = 0;
		half_frame_high_[h] = 0;
		half_frame_first_[h] = 0;
		half_frame_first_visible_[h] = 0;
	}
	if (rules_dirty_) {
		rules_dirty_ = false;
		++plan_id_;
	}
	rules_active_ = rule_count_ > 0 && has_start_ && now_ms >= last_start_ms_
			&& now_ms - last_start_ms_ <= kStartHoldMs;
}

inline int LayerPlan::find(uint64_t signature) const {
	for (int i = 0; i < entry_count_; ++i) {
		if (entries_[i].signature == signature) return i;
	}
	return -1;
}

inline void LayerPlan::evict_one() {
	int victim = 0;
	for (int i = 1; i < entry_count_; ++i) {
		const Entry &a = entries_[i];
		const Entry &b = entries_[victim];
		bool better = false;
		if (a.last_use_frame != b.last_use_frame) {
			better = a.last_use_frame < b.last_use_frame;
		} else if (a.last_use_ms != b.last_use_ms) {
			better = a.last_use_ms < b.last_use_ms;
		} else {
			better = true; // same age, drop the later entry and keep the learned beginning
		}
		if (better) victim = i;
	}
	erase(victim);
}

inline void LayerPlan::insert(uint64_t signature) {
	if (entry_count_ >= kMaxSignatures) evict_one();
	int at = cursor_ + 1;
	if (at < 0) at = 0;
	if (at > entry_count_) at = entry_count_;
	for (int i = entry_count_; i > at; --i) entries_[i] = entries_[i - 1];
	entries_[at] = Entry();
	entries_[at].signature = signature;
	++entry_count_;
	cursor_ = at;
}

inline void LayerPlan::erase(int at) {
	if (at < 0 || at >= entry_count_) return;
	if (entries_[at].in_split && split_count_ > 0) --split_count_;
	for (int h = 0; h < 2; ++h) {
		if (entries_[at].half_in_split[h] && half_split_count_[h] > 0) --half_split_count_[h];
	}
	uint64_t removed = entries_[at].signature;
	for (int i = at; i + 1 < entry_count_; ++i) entries_[i] = entries_[i + 1];
	--entry_count_;
	entries_[entry_count_] = Entry();
	if (cursor_ >= at) --cursor_;
	if (bg_sig_ == removed) bg_sig_ = 0;
	if (half_bg_sig_[0] == removed) half_bg_sig_[0] = 0;
	if (half_bg_sig_[1] == removed) half_bg_sig_[1] = 0;
}

inline void LayerPlan::forget_before(uint64_t now_ms) {
	int i = 0;
	while (i < entry_count_) {
		const Entry &entry = entries_[i];
		bool old = entry.ever_used && now_ms >= entry.last_use_ms
				&& now_ms - entry.last_use_ms > kForgetMs;
		if (old) {
			erase(i);
		} else {
			++i;
		}
	}
}

inline float LayerPlan::coverage_of(const Entry &entry, uint64_t now_ms) const {
	float best = -1.0f;
	for (int i = 0; i < entry.sample_count; ++i) {
		const Sample &sample = entry.samples[i];
		if (now_ms >= sample.time_ms && now_ms - sample.time_ms <= kParticipateMs
				&& sample.share > best) {
			best = sample.share;
		}
	}
	return best;
}

inline float LayerPlan::coverage_of_half(const Entry &entry, int half, uint64_t now_ms) const {
	if (two_halves_ && occurrences_fresh(entry, now_ms)) {
		float best = 0.0f;
		for (int occ = 0; occ < entry.occ_count; ++occ) {
			float share = half == 0 ? entry.occ_left[occ] : entry.occ_right[occ];
			if (share > best) best = share;
		}
		return best;
	}
	float best = -1.0f;
	for (int i = 0; i < entry.sample_count; ++i) {
		const Sample &sample = entry.samples[i];
		if (now_ms >= sample.time_ms && now_ms - sample.time_ms <= kParticipateMs) {
			float share = half == 0 ? sample.left_share : sample.right_share;
			if (share > best) best = share;
		}
	}
	return best;
}

inline bool LayerPlan::occurrences_complete(const Entry &entry) const {
	if (entry.occ_count == 0 || entry.occ_count > kMaxOccurrences) return false;
	uint32_t full = entry.occ_count == kMaxOccurrences
			? 0xffffffffu : ((1u << entry.occ_count) - 1u);
	return (entry.occ_mask & full) == full;
}

inline bool LayerPlan::occurrences_fresh(const Entry &entry, uint64_t now_ms) const {
	return occurrences_complete(entry) && entry.occ_time_ms > 0 && now_ms >= entry.occ_time_ms
			&& now_ms - entry.occ_time_ms <= kParticipateMs;
}

// A draw that changes no pixel in the area does not take a layer. Until it was measured it counts as visible,
// so a new signature joins its neighbour at once.
inline bool LayerPlan::visible(const Entry &entry) const {
	return coverage_of(entry, now_ms_) != 0.0f;
}

inline bool LayerPlan::visible(const Entry &entry, int half) const {
	return coverage_of_half(entry, half, now_ms_) != 0.0f;
}

inline bool LayerPlan::rule_matches(const LayerRule &rule, const DrawFacts &facts, bool started) const {
	if (rule.when == 1 && started) return false;
	if (rule.when == 2 && !started) return false;
	if (rule.blend != 0 && rule.blend != facts.blend) return false;
	if (rule.min_width != 0 && facts.width < rule.min_width) return false;
	if (rule.max_width != 0 && facts.width > rule.max_width) return false;
	if (rule.min_height != 0 && facts.height < rule.min_height) return false;
	if (rule.max_height != 0 && facts.height > rule.max_height) return false;
	if (rule.min_count != 0 && facts.count < rule.min_count) return false;
	if (rule.max_count != 0 && facts.count > rule.max_count) return false;
	if (rule.min_ratio > 0.0f) {
		if (facts.height == 0) return false;
		if ((float)facts.width / (float)facts.height < rule.min_ratio) return false;
	}
	return true;
}

// Known signatures keep their own layer. A new one lies with the draw before it. Every visible draw is
// raised to the highest layer used so far in the frame, so a signature shared by several parts cannot put
// a later part behind an earlier one. The signature's own layer stays as the split made it.
// A draw that measured no change still runs in the frame, so it is raised too: a run that went back down
// would write the whole frame state into the lower tile, and the atlas would no longer compose to the frame.
inline int LayerPlan::layer_without_rules(Entry &entry) {
	int layer = 0;
	if (split_ready_ && visible(entry)) {
		if (!entry.in_split) {
			layer = current_layer_;
			if (layer < 0) layer = 0;
			if (layer >= split_layers_) layer = split_layers_ - 1;
			entry.layer = layer;
			entry.in_split = true;
			++split_count_;
		}
		layer = entry.layer;
	}
	if (layer < frame_high_layer_) layer = frame_high_layer_;
	frame_high_layer_ = layer;
	return layer;
}

inline int LayerPlan::layer_without_rules(Entry &entry, int half) {
	int layer = 0;
	if (half_split_ready_[half] && visible(entry, half)) {
		if (!entry.half_in_split[half]) {
			layer = half_current_layer_[half];
			if (layer < 0) layer = 0;
			if (layer >= split_layers_) layer = split_layers_ - 1;
			entry.half_layer[half] = layer;
			entry.half_in_split[half] = true;
			++half_split_count_[half];
		}
		layer = entry.half_layer[half];
	}
	if (layer < half_frame_high_[half]) layer = half_frame_high_[half];
	half_frame_high_[half] = layer;
	return layer;
}

inline void LayerPlan::use_two(uint64_t signature, const DrawFacts &facts, int layer_out[2]) {
	if (!two_halves_) {
		int layer = use(signature, facts);
		layer_out[0] = layer_out[1] = layer;
		return;
	}
	int at = find(signature);
	if (at < 0) {
		insert(signature);
		at = cursor_;
	} else if (at > cursor_) {
		cursor_ = at;
	}
	Entry &entry = entries_[at];
	entry.last_use_ms = now_ms_;
	entry.last_use_frame = frame_;
	entry.ever_used = true;

	bool started = started_this_frame_;
	const LayerRule *matched = nullptr;
	for (int i = 0; i < rule_count_ && !matched; ++i)
		if (rule_matches(rules_[i], facts, started)) matched = &rules_[i];

	if (rules_active_) {
		int layer = 0;
		if (matched) {
			layer = matched->layer < 0 ? current_layer_ : matched->layer;
		} else {
			layer = started ? 3 : 0;
		}
		if (layer < 0) layer = 0;
		if (layer >= kRuleLayers) layer = kRuleLayers - 1;
		if (matched && matched->starts != 0 && !started_this_frame_) {
			started_this_frame_ = true;
			has_start_ = true;
			last_start_ms_ = now_ms_;
		}
		current_layer_ = layer;
		entry.layer = layer;
		layer_out[0] = layer;
		layer_out[1] = layer;
		return;
	}

	if (entry.occ_frame != frame_) {
		entry.occ_frame = frame_;
		entry.occ_index = 0;
	}
	int occurrence = entry.occ_index;
	if (entry.occ_index < 0xffff) ++entry.occ_index;
	uint32_t mask = 3;
	if (occurrences_fresh(entry, now_ms_)) {
		// Until a changed number of draws is measured again, the old halves are the best guess: a note on a
		// neighbouring layer for a moment is hard to see, a picture that turns flat and back is not.
		int known = occurrence < entry.occ_count ? occurrence : entry.occ_count - 1;
		mask = 0;
		if (entry.occ_left[known] > 0.0f) mask |= 1u;
		if (entry.occ_right[known] > 0.0f) mask |= 2u;
	}

	for (int h = 0; h < 2; ++h) {
		if ((mask & (1u << h)) == 0) {
			layer_out[h] = -1;
			continue;
		}
		entry.half_last_use_ms[h] = now_ms_;
		if (signature == half_split_bg_[h]) half_split_bg_ms_[h] = now_ms_;
		entry.half_last_use_frame[h] = frame_;
		if (entry.half_order_frame[h] != frame_) {
			entry.half_order_frame[h] = frame_;
			entry.half_order[h] = ++half_order_seq_[h];
		}
		if (half_frame_first_[h] == 0) half_frame_first_[h] = signature;
		if (half_frame_first_visible_[h] == 0 && visible(entry, h))
			half_frame_first_visible_[h] = signature;
		int layer = layer_without_rules(entry, h);
		half_current_layer_[h] = layer;
		layer_out[h] = layer;
	}
}

inline int LayerPlan::use(uint64_t signature, const DrawFacts &facts) {
	int at = find(signature);
	if (at < 0) {
		insert(signature);
		at = cursor_;
	} else if (at > cursor_) {
		cursor_ = at;
	}
	Entry &entry = entries_[at];
	entry.last_use_ms = now_ms_;
	entry.last_use_frame = frame_;
	entry.ever_used = true;
	if (frame_first_ == 0) frame_first_ = signature;
	if (frame_first_visible_ == 0 && visible(entry)) frame_first_visible_ = signature;

	bool started = started_this_frame_;
	const LayerRule *matched = nullptr;
	for (int i = 0; i < rule_count_ && !matched; ++i)
		if (rule_matches(rules_[i], facts, started)) matched = &rules_[i];

	int layer = 0;
	if (rules_active_) {
		if (matched) {
			layer = matched->layer < 0 ? current_layer_ : matched->layer;
		} else {
			layer = started ? 3 : 0;
		}
		if (layer < 0) layer = 0;
		if (layer >= kRuleLayers) layer = kRuleLayers - 1;
	} else {
		layer = layer_without_rules(entry);
	}
	if (matched && matched->starts != 0 && !started_this_frame_) {
		started_this_frame_ = true;
		has_start_ = true;
		last_start_ms_ = now_ms_;
	}
	current_layer_ = layer;
	// Without rules layer_without_rules() owns entry.layer; the raised layer is only this draw's.
	if (rules_active_) entry.layer = layer;
	return layer;
}

inline void LayerPlan::build_split() {
	int participant[kMaxSignatures];
	int participant_count = 0;
	for (int i = 0; i < entry_count_; ++i) {
		const Entry &entry = entries_[i];
		if (entry.last_use_frame != frame_ || !visible(entry)) continue;
		participant[participant_count++] = i;
	}
	int old_layer[kMaxSignatures];
	bool old_in_split[kMaxSignatures];
	for (int i = 0; i < entry_count_; ++i) {
		old_layer[i] = entries_[i].layer;
		old_in_split[i] = entries_[i].in_split;
		entries_[i].in_split = false;
		entries_[i].layer = 0;
	}
	bool changed = !split_ready_;
	split_ready_ = true;
	split_count_ = participant_count;
	if (participant_count == 0) {
		split_layers_ = 1;
		if (changed) ++plan_id_;
		return;
	}
	int layers = layer_limit_ < participant_count ? layer_limit_ : participant_count;
	if (layers < 1) layers = 1;
	split_layers_ = layers;
	Entry &first = entries_[participant[0]];
	first.layer = 0;
	first.in_split = true;
	int rest = participant_count - 1;
	int span = layers - 2;
	for (int j = 0; j < rest; ++j) {
		Entry &entry = entries_[participant[j + 1]];
		int offset = 0;
		if (rest > 1 && span > 0)
			offset = (2 * j * span + rest - 1) / (2 * (rest - 1));
		entry.layer = 1 + offset;
		entry.in_split = true;
	}
	if (!changed) {
		for (int i = 0; i < entry_count_ && !changed; ++i) {
			if (!old_in_split[i]) continue;
			if (!entries_[i].in_split || entries_[i].layer != old_layer[i]) changed = true;
		}
	}
	if (changed) ++plan_id_;
}

inline void LayerPlan::build_split_both() {
	int participant[2][kMaxSignatures];
	int participant_count[2] = { 0, 0 };
	for (int h = 0; h < 2; ++h) {
		for (int i = 0; i < entry_count_; ++i) {
			const Entry &entry = entries_[i];
			if (entry.half_last_use_frame[h] != frame_ || !visible(entry, h)) continue;
			participant[h][participant_count[h]++] = i;
		}
		for (int a = 1; a < participant_count[h]; ++a) {
			int index = participant[h][a];
			uint32_t order = entries_[index].half_order[h];
			int b = a - 1;
			while (b >= 0 && entries_[participant[h][b]].half_order[h] > order) {
				participant[h][b + 1] = participant[h][b];
				--b;
			}
			participant[h][b + 1] = index;
		}
	}
	int old_layer[2][kMaxSignatures];
	bool old_in_split[2][kMaxSignatures];
	for (int h = 0; h < 2; ++h) {
		for (int i = 0; i < entry_count_; ++i) {
			old_layer[h][i] = entries_[i].half_layer[h];
			old_in_split[h][i] = entries_[i].half_in_split[h];
			entries_[i].half_in_split[h] = false;
			entries_[i].half_layer[h] = 0;
		}
	}
	bool changed = !half_split_ready_[0] || !half_split_ready_[1];
	int most = participant_count[0] > participant_count[1] ? participant_count[0] : participant_count[1];
	int layers = layer_limit_ < most ? layer_limit_ : most;
	if (layers < 1) layers = 1;
	split_layers_ = layers;
	for (int h = 0; h < 2; ++h) {
		half_split_ready_[h] = participant_count[h] > 0;
		half_split_count_[h] = participant_count[h];
		if (participant_count[h] == 0) continue;
		Entry &first = entries_[participant[h][0]];
		first.half_layer[h] = 0;
		first.half_in_split[h] = true;
		half_split_bg_[h] = first.signature;
		half_split_bg_ms_[h] = now_ms_;
		int rest = participant_count[h] - 1;
		int span = layers - 2;
		for (int j = 0; j < rest; ++j) {
			Entry &entry = entries_[participant[h][j + 1]];
			int offset = 0;
			if (rest > 1 && span > 0)
				offset = (2 * j * span + rest - 1) / (2 * (rest - 1));
			entry.half_layer[h] = 1 + offset;
			entry.half_in_split[h] = true;
		}
	}
	if (!changed) {
		for (int h = 0; h < 2 && !changed; ++h) {
			for (int i = 0; i < entry_count_ && !changed; ++i) {
				if (!old_in_split[h][i]) continue;
				if (!entries_[i].half_in_split[h] || entries_[i].half_layer[h] != old_layer[h][i])
					changed = true;
			}
		}
	}
	if (changed) ++plan_id_;
}

// A new split is made when the background is gone for half a second or fewer than half of the split's
// signatures were used in the last two seconds.
inline bool LayerPlan::split_should_change(uint64_t now_ms) const {
	if (!split_ready_ || split_count_ == 0) return false;
	const Entry *background = nullptr;
	int used = 0;
	for (int i = 0; i < entry_count_; ++i) {
		const Entry &entry = entries_[i];
		if (!entry.in_split) continue;
		if (entry.layer == 0) background = &entry;
		if (now_ms >= entry.last_use_ms && now_ms - entry.last_use_ms <= kUsedMs) ++used;
	}
	if (!background) return true;
	if (now_ms >= background->last_use_ms && now_ms - background->last_use_ms > kSplitMs) return true;
	return used * 2 < split_count_;
}

inline bool LayerPlan::split_should_change(int half) const {
	if (!half_split_ready_[half] || half_split_count_[half] == 0) return false;
	if (now_ms_ - half_split_bg_ms_[half] > kSplitMs) return true;
	int used = 0;
	for (int i = 0; i < entry_count_; ++i) {
		const Entry &entry = entries_[i];
		if (!entry.half_in_split[half]) continue;
		if (now_ms_ >= entry.half_last_use_ms[half]
				&& now_ms_ - entry.half_last_use_ms[half] <= kUsedMs)
			++used;
	}
	return used * 2 < half_split_count_[half];
}

inline void LayerPlan::end_frame() {
	// With rules every layer is a pure function of the facts, so the plan only changes when the rules
	// themselves change; plan_id_ already went up in begin_frame then.
	if (rules_active_) return;
	if (two_halves_) {
		bool measured = true;
		for (int i = 0; i < entry_count_; ++i) {
			Entry &entry = entries_[i];
			if (entry.last_use_frame != frame_) continue;
			uint32_t seen = entry.occ_index > (uint32_t)kMaxOccurrences
					? (uint32_t)kMaxOccurrences : (uint32_t)entry.occ_index;
			if (seen == 0) continue;
			if (seen != entry.occ_count) entry.recount = true;
			if (!occurrences_fresh(entry, now_ms_)) measured = false;
		}
		bool build = false;
		for (int h = 0; h < 2; ++h) {
			if (!half_split_ready_[h]) {
				uint64_t first = half_frame_first_visible_[h] != 0
						? half_frame_first_visible_[h] : half_frame_first_[h];
				if (first == 0) continue;
				if (first != half_bg_sig_[h]) {
					half_bg_sig_[h] = first;
					half_bg_since_ms_[h] = now_ms_;
				}
				if (now_ms_ >= half_bg_since_ms_[h] && now_ms_ - half_bg_since_ms_[h] >= kSplitMs)
					build = true;
			} else if (split_should_change(h)) {
				build = true;
			}
		}
		if (!build) {
			build_wanted_ms_ = 0;
			return;
		}
		if (build_wanted_ms_ == 0) build_wanted_ms_ = now_ms_ > 0 ? now_ms_ : 1;
		if (!measured && now_ms_ - build_wanted_ms_ < kMeasureWaitMs) return;
		build_wanted_ms_ = 0;
		build_split_both();
		return;
	}
	if (!split_ready_) {
		uint64_t first = frame_first_visible_ != 0 ? frame_first_visible_ : frame_first_;
		if (first == 0) return;
		if (first != bg_sig_) {
			bg_sig_ = first;
			bg_since_ms_ = now_ms_;
		}
		if (now_ms_ >= bg_since_ms_ && now_ms_ - bg_since_ms_ >= kSplitMs) build_split();
		return;
	}
	if (split_should_change(now_ms_)) build_split();
}

inline int LayerPlan::layer_of(uint64_t signature) const {
	for (int i = 0; i < entry_count_; ++i) {
		if (entries_[i].signature == signature) return entries_[i].layer;
	}
	return 0;
}

inline int LayerPlan::layer_of(uint64_t signature, int half) const {
	for (int i = 0; i < entry_count_; ++i) {
		if (entries_[i].signature == signature) return entries_[i].half_layer[half];
	}
	return 0;
}

inline bool LayerPlan::is_veil(uint64_t signature) const {
	if (rules_active_) return false;
	for (int i = 0; i < entry_count_; ++i) {
		if (entries_[i].signature != signature) continue;
		return entries_[i].layer != 0 && coverage_of(entries_[i], now_ms_) > 0.4f;
	}
	return false;
}

inline bool LayerPlan::is_veil(uint64_t signature, int half) const {
	if (rules_active_) return false;
	for (int i = 0; i < entry_count_; ++i) {
		const Entry &entry = entries_[i];
		if (entry.signature != signature) continue;
		return entry.half_layer[half] != 0 && coverage_of_half(entry, half, now_ms_) > 0.4f;
	}
	return false;
}

inline bool LayerPlan::two_halves_usable() const {
	if (!two_halves_) return true;
	if (rules_active_) return false;
	if (!half_split_ready_[0] || !half_split_ready_[1]) return false;
	if (split_layers_ < 2) return false;
	for (int h = 0; h < 2; ++h) {
		if (half_split_count_[h] < 2) return false;
		if (now_ms_ - half_split_bg_ms_[h] >= kBackgroundGoneMs) return false;
	}
	return true;
}

inline uint64_t LayerPlan::next_probe() {
	if (rules_active_) return 0;
	if (probes_this_frame_ >= kProbesPerFrame) return 0;
	int chosen = -1;
	if (two_halves_) {
		for (int pass = 0; pass < 2 && chosen < 0; ++pass) {
			if (frame_ == 0 && pass == 1) break;
			uint64_t wanted = frame_ == 0 ? 0 : (pass == 0 ? frame_ - 1 : frame_);
			for (int i = 0; i < entry_count_; ++i) {
				const Entry &entry = entries_[i];
				if (entry.signature == 0 || entry.outstanding) continue;
				if (entry.drop_frame != ~static_cast<uint64_t>(0)
						&& entry.last_use_frame <= entry.drop_frame) continue;
				if (entry.last_use_frame != wanted) continue;
				if (occurrences_complete(entry)) continue;
				chosen = i;
				break;
			}
		}
		if (chosen < 0) {
			uint64_t oldest = 0;
			for (int i = 0; i < entry_count_; ++i) {
				const Entry &entry = entries_[i];
				if (entry.signature == 0 || entry.outstanding || !entry.ever_used) continue;
				if (entry.drop_frame != ~static_cast<uint64_t>(0)
						&& entry.last_use_frame <= entry.drop_frame) continue;
				if (!occurrences_complete(entry)) continue;
				if (now_ms_ < entry.last_use_ms) continue;
				if (now_ms_ - entry.last_use_ms > kParticipateMs) continue;
				if (now_ms_ < entry.last_measure_ms) continue;
				bool stale = !occurrences_fresh(entry, now_ms_);
				uint64_t wait = entry.recount ? kRecountMs : kReprobeMs;
				if (!stale && now_ms_ - entry.last_measure_ms < wait) continue;
				if (chosen < 0 || entry.last_measure_ms < oldest) {
					chosen = i;
					oldest = entry.last_measure_ms;
				}
			}
		}
	} else {
		for (int pass = 0; pass < 2 && chosen < 0; ++pass) {
			if (frame_ == 0 && pass == 1) break;
			uint64_t wanted = frame_ == 0 ? 0 : (pass == 0 ? frame_ - 1 : frame_);
			for (int i = 0; i < entry_count_; ++i) {
				const Entry &entry = entries_[i];
				if (entry.signature == 0 || entry.outstanding) continue;
				if (entry.drop_frame != ~static_cast<uint64_t>(0)
						&& entry.last_use_frame <= entry.drop_frame) continue;
				if (entry.last_use_frame != wanted) continue;
				if (coverage_of(entry, now_ms_) >= 0.0f) continue;
				chosen = i;
				break;
			}
		}
		if (chosen < 0) {
			uint64_t oldest = 0;
			for (int i = 0; i < entry_count_; ++i) {
				const Entry &entry = entries_[i];
				if (entry.signature == 0 || entry.outstanding || !entry.ever_used) continue;
				if (entry.drop_frame != ~static_cast<uint64_t>(0)
						&& entry.last_use_frame <= entry.drop_frame) continue;
				if (now_ms_ < entry.last_use_ms) continue;
				if (now_ms_ - entry.last_use_ms > kParticipateMs) continue;
				if (coverage_of(entry, now_ms_) < 0.0f) continue;
				if (now_ms_ < entry.last_measure_ms) continue;
				if (now_ms_ - entry.last_measure_ms < kReprobeMs) continue;
				if (chosen < 0 || entry.last_measure_ms < oldest) {
					chosen = i;
					oldest = entry.last_measure_ms;
				}
			}
		}
	}
	if (chosen < 0) return 0;
	entries_[chosen].outstanding = true;
	++probes_this_frame_;
	return entries_[chosen].signature;
}

inline void LayerPlan::set_coverage(uint64_t signature, float share, uint64_t now_ms) {
	if (now_ms > now_ms_) now_ms_ = now_ms;
	int at = find(signature);
	if (at < 0) return;
	if (!(share > 0.0f)) share = 0.0f;
	if (share > 1.0f) share = 1.0f;
	Entry &entry = entries_[at];
	Sample &sample = entry.samples[entry.sample_next];
	sample.time_ms = now_ms;
	sample.share = share;
	sample.left_share = share;
	sample.right_share = share;
	entry.sample_next = (entry.sample_next + 1) % kSampleCount;
	if (entry.sample_count < kSampleCount) ++entry.sample_count;
	entry.last_measure_ms = now_ms;
	entry.outstanding = false;
}

inline void LayerPlan::set_coverage_halves(uint64_t signature, float left_share, float right_share,
		uint64_t now_ms) {
	int at = find(signature);
	int total = at >= 0 && entries_[at].occ_count > 0 ? entries_[at].occ_count : 1;
	for (int occurrence = 0; occurrence < total; ++occurrence)
		set_coverage_occurrence(signature, occurrence, total, left_share, right_share, now_ms);
}

inline void LayerPlan::set_coverage_occurrence(uint64_t signature, int occurrence, int occurrence_count,
		float left_share, float right_share, uint64_t now_ms) {
	if (now_ms > now_ms_) now_ms_ = now_ms;
	int at = find(signature);
	if (at < 0) return;
	int total = occurrence_count;
	if (total < 1) total = 1;
	if (total > kMaxOccurrences) total = kMaxOccurrences;
	Entry &entry = entries_[at];
	if (entry.occ_count == 0) {
		entry.occ_count = (uint16_t)total;
	} else if (entry.occ_count != total) {
		if (occurrence > 0) return;
		entry.occ_count = (uint16_t)total;
	}
	if (occurrence < 0) occurrence = 0;
	if (occurrence >= total) occurrence = total - 1;
	if (!(left_share > 0.0f)) left_share = 0.0f;
	if (left_share > 1.0f) left_share = 1.0f;
	if (!(right_share > 0.0f)) right_share = 0.0f;
	if (right_share > 1.0f) right_share = 1.0f;
	if (occurrence == 0) {
		for (int i = 0; i < kMaxOccurrences; ++i) {
			entry.occ_left[i] = 0.0f;
			entry.occ_right[i] = 0.0f;
		}
		entry.occ_mask = 0;
		entry.recount = false;
	}
	entry.occ_left[occurrence] = left_share;
	entry.occ_right[occurrence] = right_share;
	entry.occ_mask |= (1u << occurrence);
	entry.occ_time_ms = now_ms;
	if (!occurrences_complete(entry)) return;
	float left = 0.0f;
	float right = 0.0f;
	for (int i = 0; i < entry.occ_count; ++i) {
		if (entry.occ_left[i] > left) left = entry.occ_left[i];
		if (entry.occ_right[i] > right) right = entry.occ_right[i];
	}
	Sample &sample = entry.samples[entry.sample_next];
	sample.time_ms = now_ms;
	sample.share = left > right ? left : right;
	sample.left_share = left;
	sample.right_share = right;
	entry.sample_next = (entry.sample_next + 1) % kSampleCount;
	if (entry.sample_count < kSampleCount) ++entry.sample_count;
	entry.last_measure_ms = now_ms;
	entry.outstanding = false;
}

inline void LayerPlan::drop_probe(uint64_t signature) {
	int at = find(signature);
	if (at < 0) return;
	entries_[at].outstanding = false;
	entries_[at].drop_frame = frame_;
}

inline int LayerPlan::count() const {
	if (rules_active_) return kRuleLayers;
	return split_layers_ < 1 ? 1 : split_layers_;
}

inline float LayerPlan::depth(int layer) const {
	if (rules_active_) {
		static const float kDepths[kRuleLayers] = { 1.0f, 0.15f, 0.10f, 0.05f, 0.0f };
		if (layer < 0 || layer >= kRuleLayers) return 0.0f;
		return kDepths[layer];
	}
	if (two_halves_ && !two_halves_usable()) return 0.0f;
	if (layer < 0 || layer >= split_layers_) return 0.0f;
	if (split_layers_ <= 1) return 0.0f;
	if (layer == 0) return 1.0f;
	if (split_layers_ == 2) return 0.0f;
	return kFrontShare * static_cast<float>(split_layers_ - 1 - layer)
			/ static_cast<float>(split_layers_ - 2);
}

} // namespace xdh
