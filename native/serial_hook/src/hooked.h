// Shared by the hook files.
#pragma once

#include "common.h"

namespace xsh {

// Nested CreateFile* calls, such as a redirect target forwarding to Windows, are not handled twice.
extern __declspec(thread) int t_create_depth;

struct CreateScope {
	const bool outermost = t_create_depth++ == 0;
	~CreateScope() { --t_create_depth; }
};

// Hooks the export in kernelbase and, where kernel32 has code of its own, there too. Returns the
// number of functions hooked (0 when this Windows version lacks the export).
int hook_export(const char *name, void *detour, void **original);

// Opens COM<port> for the game when XRCade claims it. False: not claimed, open the real port.
bool open_virtual(int port, bool overlapped, HANDLE *out);

// enumeration.cpp: port lists (registry, QueryDosDevice, GetCommPorts) include claimed ports.
int install_enumeration_hooks();

// number_format.cpp: English numbers for the game, when XRCade asks for them (0 hooks otherwise).
int install_number_format_hooks();

} // namespace xsh
