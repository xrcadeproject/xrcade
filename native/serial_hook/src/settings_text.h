// Parses and applies the "Section/Key=Value" list XRCade publishes for a served port to an .ini
// file's bytes. No Windows types: every other byte of the file stays untouched.
#pragma once

#include <cstddef>
#include <string>
#include <utility>
#include <vector>

namespace xsh {

struct RequiredSetting {
	std::string section, key, value;
};

struct AppliedSetting {
	std::string section, key, value;
};

inline bool text_equal_ignore_case(const std::string &a, const std::string &b) {
	if (a.size() != b.size()) return false;
	for (size_t i = 0; i < a.size(); ++i) {
		unsigned char x = (unsigned char)a[i], y = (unsigned char)b[i];
		if (x >= 'A' && x <= 'Z') x = (unsigned char)(x + ('a' - 'A'));
		if (y >= 'A' && y <= 'Z') y = (unsigned char)(y + ('a' - 'A'));
		if (x != y) return false;
	}
	return true;
}

inline bool text_equal_ignore_case(const std::string &a, const char *b, size_t n) {
	if (a.size() != n) return false;
	for (size_t i = 0; i < a.size(); ++i) {
		unsigned char x = (unsigned char)a[i], y = (unsigned char)b[i];
		if (x >= 'A' && x <= 'Z') x = (unsigned char)(x + ('a' - 'A'));
		if (y >= 'A' && y <= 'Z') y = (unsigned char)(y + ('a' - 'A'));
		if (x != y) return false;
	}
	return true;
}

inline bool parse_required_setting(const std::string &line, RequiredSetting *out) {
	if (line.find('\0') != std::string::npos) return false;
	size_t slash = line.find('/');
	if (slash == std::string::npos || slash == 0) return false;
	size_t eq = line.find('=', slash + 1);
	if (eq == std::string::npos || eq == slash + 1) return false;
	out->section = line.substr(0, slash);
	out->key = line.substr(slash + 1, eq - slash - 1);
	out->value = line.substr(eq + 1);
	return !out->section.empty() && !out->key.empty();
}

inline std::vector<RequiredSetting> parse_required_settings(const char *text, size_t size) {
	std::vector<RequiredSetting> settings;
	if (!text) return settings;
	size_t pos = 0;
	while (pos < size) {
		size_t end = pos;
		while (end < size && text[end] != '\n' && text[end] != '\r') ++end;
		if (end > pos) {
			RequiredSetting s;
			if (parse_required_setting(std::string(text + pos, end - pos), &s)) settings.push_back(std::move(s));
		}
		if (end >= size) break;
		if (text[end] == '\r' && end + 1 < size && text[end + 1] == '\n') pos = end + 2;
		else pos = end + 1;
	}
	return settings;
}

// Returns true when at least one listed key existed in its section with a different value.
inline bool apply_required_settings(const std::string &in, const std::vector<RequiredSetting> &required,
		std::string *out, std::vector<AppliedSetting> *changed) {
	if (changed) changed->clear();
	if (required.empty()) return false;
	if (in.size() >= 2) {
		unsigned char a = (unsigned char)in[0], b = (unsigned char)in[1];
		if ((a == 0xFF && b == 0xFE) || (a == 0xFE && b == 0xFF)) return false;
	}
	if (in.find('\0') != std::string::npos) return false;

	size_t pos = 0;
	if (in.size() >= 3 && (unsigned char)in[0] == 0xEF && (unsigned char)in[1] == 0xBB &&
			(unsigned char)in[2] == 0xBF)
		pos = 3;

	std::string result;
	std::string section;
	size_t copy_from = 0;
	bool any = false;
	while (pos < in.size()) {
		size_t line_start = pos;
		size_t end = pos;
		while (end < in.size() && in[end] != '\r' && in[end] != '\n') ++end;
		size_t next = end;
		if (next < in.size()) {
			if (in[next] == '\r' && next + 1 < in.size() && in[next + 1] == '\n') next += 2;
			else next += 1;
		}
		size_t first = line_start;
		while (first < end && (in[first] == ' ' || in[first] == '\t')) ++first;
		size_t last = end;
		while (last > first && (in[last - 1] == ' ' || in[last - 1] == '\t')) --last;
		if (first < last) {
			char c = in[first];
			if (c != ';' && c != '#') {
				if (c == '[' && in[last - 1] == ']') {
					section.assign(in, first + 1, last - first - 2);
				} else {
					size_t eq = in.find('=', line_start);
					if (eq != std::string::npos && eq < end) {
						size_t key_last = eq;
						while (key_last > first && (in[key_last - 1] == ' ' || in[key_last - 1] == '\t')) --key_last;
						const RequiredSetting *match = nullptr;
						for (const auto &r : required) {
							if (!text_equal_ignore_case(r.section, section)) continue;
							if (!text_equal_ignore_case(r.key, in.data() + first, key_last - first)) continue;
							match = &r;
						}
						if (match) {
							size_t vfirst = eq + 1;
							while (vfirst < end && (in[vfirst] == ' ' || in[vfirst] == '\t')) ++vfirst;
							size_t vlast = end;
							while (vlast > vfirst && (in[vlast - 1] == ' ' || in[vlast - 1] == '\t')) --vlast;
							if (in.compare(vfirst, vlast - vfirst, match->value) != 0) {
								result.append(in, copy_from, vfirst - copy_from);
								result.append(match->value);
								copy_from = vlast;
								any = true;
								if (changed) changed->push_back({ match->section, match->key, match->value });
							}
						}
					}
				}
			}
		}
		if (next == end) break;
		pos = next;
	}
	if (!any) return false;
	result.append(in, copy_from, in.size() - copy_from);
	if (out) *out = std::move(result);
	return true;
}

} // namespace xsh
