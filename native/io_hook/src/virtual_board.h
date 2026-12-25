// A board that XRCade answers itself, for programs that find neither a real board nor an emulation.
// Only when XRCade asks for it (event Local\xrcade-io-<pid>-virtual) before the DLL is loaded.
#pragma once

#include "io_block.h"

namespace xio {

// True when it was asked for.
bool init_virtual_board();
// Another tool answers the device search of this program: leave it to that one.
void retire_virtual_board();
// The device search functions of setupapi.dll, once the program has loaded it. Hooks them on success.
bool hook_device_search();

bool is_virtual_path(const wchar_t *path);
bool is_virtual_path(const char *path);

void virtual_report(void *data);
void virtual_write(const void *data, size_t bytes);
// Like DeviceIoControl.
BOOL virtual_control(DWORD code, void *in, DWORD in_bytes, void *out, DWORD out_bytes, DWORD *returned, OVERLAPPED *overlapped);

} // namespace xio
