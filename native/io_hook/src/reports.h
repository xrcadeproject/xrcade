// The board's 64-byte reports.
#pragma once

#include "io_block.h"

namespace xio {

constexpr DWORD kReportBytes = 64;
constexpr uint8_t kInputReport = 0x01, kOutputReport = 0x10;

#pragma pack(push, 1)
struct InputReport {
	uint8_t id;
	uint16_t analog[8];
	uint16_t spinners[4];
	uint16_t coins[2]; // the count is in the upper byte
	uint16_t buttons[2];
	uint8_t system_status;
	uint8_t usb_status;
	uint8_t unique[29];
};
#pragma pack(pop)
static_assert(sizeof(InputReport) == kReportBytes);

enum Command : uint8_t {
	kSetTimeout = 0x01,
	kSetSampling = 0x02,
	kClearStatus = 0x03,
	kSetGeneralOutput = 0x04,
	kSetPwmOutput = 0x05,
	kSetUniqueOutput = 0x41,
};

bool create_block();
bool looks_like_input(const void *data, size_t bytes);
bool looks_like_output(const void *data, size_t bytes);

// Adds XRCade's inputs to a report the program is about to get.
void merge(void *data, size_t bytes, Mode mode);
// Copies the outputs the program sends.
void note_output(const void *data, size_t bytes);

} // namespace xio
