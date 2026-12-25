// Stand-in for a game's DLL with functions worth watching: each mixes what it was given into a sum,
// so the test can tell that the call arrived unchanged, and returns that sum.
#include <windows.h>

#include <cstdint>

static volatile LONG g_calls = 0;

static uint64_t mix(uint64_t sum, uint64_t value) {
	return (sum ^ value) * 1099511628211ull;
}

extern "C" __declspec(dllexport) uint64_t One(uint32_t value) {
	InterlockedIncrement(&g_calls);
	return mix(1, value);
}

extern "C" __declspec(dllexport) uint64_t Unsigned(uint8_t a, uint16_t b, uint32_t c, uint64_t d) {
	InterlockedIncrement(&g_calls);
	return mix(mix(mix(mix(2, a), b), c), d);
}

extern "C" __declspec(dllexport) uint64_t Signed(int8_t a, int16_t b, int32_t c, int64_t d) {
	InterlockedIncrement(&g_calls);
	return mix(mix(mix(mix(3, a), b), c), d);
}

// The buffer is only summed when the caller says how long it is.
extern "C" __declspec(dllexport) uint64_t Lamp(uint8_t id, const uint8_t *data, int size) {
	InterlockedIncrement(&g_calls);
	uint64_t sum = mix(4, id);
	for (int i = 0; data && i < size; ++i) sum = mix(sum, data[i]);
	return sum;
}

// Returns the pointers: the test also hands over ones that must not be read here.
extern "C" __declspec(dllexport) uint64_t Say(const char *text, const wchar_t *wide, uint64_t tag) {
	InterlockedIncrement(&g_calls);
	return mix(mix(mix(5, (uint64_t)text), (uint64_t)wide), tag);
}

extern "C" __declspec(dllexport) int WatchCalls() {
	return g_calls;
}
