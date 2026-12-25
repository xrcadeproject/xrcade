// Which handles of the program are the I/O board.
#pragma once

#include "io_block.h"

namespace xio {

using IoControl = decltype(&::DeviceIoControl);

void init_handles(IoControl real_io_control);
// A DeviceIoControl of another tool. Asked in its own words, an emulation says whether a handle is its board.
void add_io_control(IoControl theirs);

// kNoBoard for every other handle.
Mode board_mode(HANDLE h);
void add_board(HANDLE h, Mode mode);
// Call before the handle is closed.
void forget(HANDLE h);

bool is_board_path(const wchar_t *path);
bool is_board_path(const char *path);
// Could the handle be the board? False for files, pipes, serial ports and other USB devices.
bool can_be_board(HANDLE h);
// True for a real device, false for the made-up handle of an emulation.
bool is_real_device(HANDLE h);

// The board may have been opened before this DLL was loaded. These watch the traffic of handles that can
// be the board, without changing it, and return true once the handle is known to be the board.
bool watch_read(HANDLE h, OVERLAPPED *overlapped, void *buffer);
// data is null for the buffer of the read.
bool watch_result(HANDLE h, OVERLAPPED *overlapped, const void *data, size_t bytes);
bool watch_write(HANDLE h, const void *data, size_t bytes);

// Overlapped reads that are left to the program's own buffer; take_read hands the buffer back once.
void remember_read(HANDLE h, OVERLAPPED *overlapped, void *buffer);
void *take_read(HANDLE h, OVERLAPPED *overlapped);

} // namespace xio
