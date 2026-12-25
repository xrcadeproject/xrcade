#include "reports.h"

#include <cstdio>
#include <cstring>

namespace xio {

IoBlock *g_block = nullptr;

namespace {

volatile LONG g_writing_outputs = 0;

// GetTickCount64 from KUSER_SHARED_DATA. Loaders may hook the time functions of the program.
LONG64 tick_count_ms() {
	const auto multiplier = *(const volatile uint32_t *)0x7FFE0004;
	const auto ticks = *(const volatile uint64_t *)0x7FFE0320;
	return (LONG64)(((ticks & 0xFFFFFFFF) * multiplier >> 24) + ((ticks >> 32) * multiplier << 8));
}

} // namespace

bool create_block() {
	wchar_t name[64];
	swprintf_s(name, L"Local\\xrcade-io-%lu", GetCurrentProcessId());
	// Never closed: XRCade may come back while the program runs.
	HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(IoBlock), name);
	if (!mapping) return false;
	g_block = (IoBlock *)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(IoBlock));
	if (!g_block) return false;
	ZeroMemory(g_block, sizeof(IoBlock));
	g_block->version = kVersion;
	g_block->size = sizeof(IoBlock);
	g_block->pid = GetCurrentProcessId();
	return true;
}

bool looks_like_input(const void *data, size_t bytes) {
	return bytes == kReportBytes && *(const uint8_t *)data == kInputReport;
}

bool looks_like_output(const void *data, size_t bytes) {
	if (!data || bytes != kReportBytes) return false;
	const auto *report = (const uint8_t *)data;
	return report[0] == kOutputReport && ((report[1] >= kSetTimeout && report[1] <= kSetPwmOutput) || report[1] == kSetUniqueOutput);
}

void merge(void *data, size_t bytes, Mode mode) {
	auto *report = (InputReport *)data;
	if (bytes < offsetof(InputReport, unique) || report->id != kInputReport) return;
	const uint32_t before = report->buttons[0] | (uint32_t)report->buttons[1] << 16;

	const LONG64 now = tick_count_ms();
	const LONG64 heartbeat = g_block->heartbeat_ms;
	if (heartbeat && now - heartbeat < kHeartbeatTimeoutMs) {
		const auto buttons = (uint64_t)g_block->buttons;
		for (int i = 0; i < 2; ++i) {
			report->buttons[i] |= (uint16_t)(buttons >> (16 * i));
			report->buttons[i] &= (uint16_t) ~(buttons >> (32 + 16 * i));
		}
		const LONG claims = g_block->claims;
		for (int i = 0; i < 8; ++i)
			if (claims & (1 << i)) report->analog[i] = g_block->analog[i];
		for (int i = 0; i < 4; ++i)
			if (claims & (0x100 << i)) report->spinners[i] = g_block->spinners[i];
	}
	// Also without XRCade: a count that goes back would read as many new coins.
	for (int i = 0; i < 2; ++i) report->coins[i] = (uint16_t)(report->coins[i] + (g_block->coins[i] << 8));

	const uint32_t after = report->buttons[0] | (uint32_t)report->buttons[1] << 16;
	InterlockedExchange64(&g_block->seen_buttons, (LONG64)((uint64_t)after << 32 | before));
	InterlockedExchange64(&g_block->last_report_ms, now);
	InterlockedIncrement64(&g_block->reports);
	if (g_block->mode != mode) InterlockedExchange(&g_block->mode, mode);
}

void note_output(const void *data, size_t bytes) {
	const auto *report = (const uint8_t *)data;
	if (!report || bytes < 3 || report[0] != kOutputReport) return;
	int kind = report[1] == kSetGeneralOutput ? kGeneralOutput
			: report[1] == kSetPwmOutput ? kPwmOutput
			: report[1] == kSetUniqueOutput ? kUniqueOutput
											: -1;
	if (kind < 0) return;
	size_t length = bytes - 2 < 62 ? bytes - 2 : 62;
	while (InterlockedExchange(&g_writing_outputs, 1)) YieldProcessor();
	InterlockedIncrement64(&g_block->output_sequence);
	memcpy(g_block->outputs[kind], report + 2, length);
	InterlockedIncrement64(&g_block->output_sequence);
	InterlockedExchange(&g_writing_outputs, 0);
}

} // namespace xio
