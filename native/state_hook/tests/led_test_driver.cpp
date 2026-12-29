// Stand-in for a game's LED driver: remembers what it was given, so the test can tell that the call arrived.
#include <windows.h>

#include <cstdint>

struct Frame {
	uint32_t count;
	uint8_t leds[480 * 4];
};

static volatile LONG g_calls = 0;
static volatile LONG g_opens = 0;
static volatile uint32_t g_sum = 0;
static volatile uint32_t g_lamps = 0;

// A board with a negative number is not there.
extern "C" __declspec(dllexport) int OpenLeds(int board) {
	InterlockedIncrement(&g_opens);
	return board < 0 ? -5 : board + 1;
}

extern "C" __declspec(dllexport) int OpenCalls() {
	return g_opens;
}

extern "C" __declspec(dllexport) int SetLeds(int board, const Frame *frame) {
	uint32_t sum = frame->count;
	for (uint8_t b : frame->leds) sum = sum * 31 + b;
	g_sum = sum;
	InterlockedIncrement(&g_calls);
	return board < 0 ? -5 : board + 7; // a negative board stands for "no board connected"
}

// One function for many devices: only one command carries colours.
extern "C" __declspec(dllexport) void *SetLamps(void *output, uint8_t command, const uint8_t *data, int size) {
	uint32_t sum = command;
	for (int i = 0; data && i < size; ++i) sum = sum * 31 + data[i];
	g_lamps = sum;
	return output;
}

extern "C" __declspec(dllexport) uint32_t Lamps() {
	return g_lamps;
}

extern "C" __declspec(dllexport) int Calls() {
	return g_calls;
}

extern "C" __declspec(dllexport) uint32_t Sum() {
	return g_sum;
}
