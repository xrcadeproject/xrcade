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
	static constexpr int kProbesPerFrame = 2;
	static constexpr int kSampleCount = 8; // probes are about two seconds apart
	// The background alone takes the far end. The play field and what is drawn on it stay close together,
	// otherwise hits drift away from their targets when seen from the side.
	static constexpr float kFrontShare = 0.4f;

	void begin_frame(uint64_t now_ms, int layer_limit);
	void set_rules(const LayerRule *rules, int count);
	int use(uint64_t signature, const DrawFacts &facts);
	int use(uint64_t signature) { return use(signature, DrawFacts()); }
	int layer_of(uint64_t signature) const;
	bool is_veil(uint64_t signature) const;
	uint64_t next_probe();
	void set_coverage(uint64_t signature, float share, uint64_t now_ms);
	void drop_probe(uint64_t signature);
	void end_frame();
	int count() const;
	float depth(int layer) const;
	bool rules_active() const { return rules_active_; }
	uint32_t plan_id() const { return plan_id_; }
	void clear();

private:
	struct Sample {
		uint64_t time_ms;
		float share;
		float pad;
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
		Sample samples[kSampleCount] = {};
	};

	int find(uint64_t signature) const;
	void insert(uint64_t signature);
	void erase(int at);
	void evict_one();
	void forget_before(uint64_t now_ms);
	float coverage_of(const Entry &entry, uint64_t now_ms) const;
	bool visible(const Entry &entry) const;
	int layer_without_rules(Entry &entry);
	bool rule_matches(const LayerRule &rule, const DrawFacts &facts, bool started) const;
	void build_split();
	bool split_should_change(uint64_t now_ms) const;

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
	uint64_t removed = entries_[at].signature;
	for (int i = at; i + 1 < entry_count_; ++i) entries_[i] = entries_[i + 1];
	--entry_count_;
	entries_[entry_count_] = Entry();
	if (cursor_ >= at) --cursor_;
	if (bg_sig_ == removed) bg_sig_ = 0;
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

// A draw that changes no pixel in the area does not take a layer. Until it was measured it counts as visible,
// so a new signature joins its neighbour at once.
inline bool LayerPlan::visible(const Entry &entry) const {
	return coverage_of(entry, now_ms_) != 0.0f;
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

inline void LayerPlan::end_frame() {
	// With rules every layer is a pure function of the facts, so the plan only changes when the rules
	// themselves change; plan_id_ already went up in begin_frame then.
	if (rules_active_) return;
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

inline bool LayerPlan::is_veil(uint64_t signature) const {
	if (rules_active_) return false;
	for (int i = 0; i < entry_count_; ++i) {
		if (entries_[i].signature != signature) continue;
		return entries_[i].layer != 0 && coverage_of(entries_[i], now_ms_) > 0.4f;
	}
	return false;
}

inline uint64_t LayerPlan::next_probe() {
	if (rules_active_) return 0;
	if (probes_this_frame_ >= kProbesPerFrame) return 0;
	int chosen = -1;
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
	if (layer < 0 || layer >= split_layers_) return 0.0f;
	if (split_layers_ <= 1) return 0.0f;
	if (layer == 0) return 1.0f;
	if (split_layers_ == 2) return 0.0f;
	return kFrontShare * static_cast<float>(split_layers_ - 1 - layer)
			/ static_cast<float>(split_layers_ - 2);
}

} // namespace xdh
