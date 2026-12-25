// The hooks on functions of game DLLs, named by the game's profile or by a cabinet. One thread waits
// for XRCade's requests and for modules that are not loaded yet; led_hook.cpp and watch_hook.cpp tell
// it what they want and get every call of a hooked function. A function wanted by several of them is
// hooked once. The call always goes on to the original function with its four register arguments.
#pragma once

#include "led_block.h"

namespace xst {

constexpr int kMaxHooks = 64; // distinct functions one game run can have hooked

// Hooks the function once. Its number is written to *slot before the first call can arrive.
// Returns kLedWaiting while the module is not loaded. Only for the hook thread.
LedState hook_function(const wchar_t *module, const char *function, volatile LONG *slot);

// Creates the shared memory blocks and the hook thread. Called from DllMain.
bool start_function_hooks();

// The two users of the hooks. open: creates the block and returns the event XRCade sets after it wrote
// a request. request and poll run on the hook thread, note on the game's threads.
HANDLE led_open();
void led_request();
bool led_poll(); // true: still waiting for a module
void led_note(LONG slot, const uint64_t (&arguments)[4]);

HANDLE watch_open();
void watch_request();
bool watch_poll();
void watch_note(LONG slot, const uint64_t (&arguments)[4]);

} // namespace xst
