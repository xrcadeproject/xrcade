// Overlapped reads of the board. The report has to be complete before the program can see that its read
// is done, and a program may notice that in many ways (event, GetOverlappedResult, polling). So the read
// goes on with a buffer and OVERLAPPED of our own, and the program's are filled in when it completes.
#pragma once

#include "io_block.h"

namespace xio {

using Read = decltype(&::ReadFile);

constexpr DWORD kMaxReadBytes = 256;

// Stands in for ReadFile with an OVERLAPPED. next is null for the virtual board.
BOOL begin_read(Read next, HANDLE h, void *buffer, DWORD bytes, DWORD *read, OVERLAPPED *overlapped);
// The OVERLAPPED that really runs for the program's one; the same one when it is not ours.
OVERLAPPED *running(OVERLAPPED *overlapped);

} // namespace xio
