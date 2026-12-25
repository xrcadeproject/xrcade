// Experimental baud override for real COM ports. Only ports XRCade explicitly configured (a
// "-realbaud" block existed when the game opened the port) are tracked; all others never reach
// this code. The driver runs at the override, the game keeps reading the rate it set itself.
#pragma once

#include "common.h"

#include <memory>

namespace xsh {

class RealPort;

// Call after the game opened real COM<port> as h. Keeps the last error.
void track_real_port(int port, HANDLE h);
// The tracked port behind h, or null (always null inside with_driver()).
std::shared_ptr<RealPort> find_real_port(HANDLE h);
void forget_real_port(HANDLE h);
void alias_real_port(HANDLE h, HANDLE duplicate);

// Same results and error codes as the original functions.
BOOL real_set_comm_state(RealPort &p, HANDLE h, DCB *dcb);
BOOL real_get_comm_state(RealPort &p, HANDLE h, DCB *dcb);
BOOL real_set_comm_config(RealPort &p, HANDLE h, COMMCONFIG *cc, DWORD size);
BOOL real_get_comm_config(RealPort &p, HANDLE h, COMMCONFIG *cc, DWORD *size);
BOOL real_device_io_control(RealPort &p, HANDLE h, DWORD code, void *in, DWORD in_size, void *out, DWORD out_size,
		DWORD *returned, OVERLAPPED *ov);

} // namespace xsh
