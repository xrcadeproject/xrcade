// The import tables of all loaded modules.
#pragma once

#include <windows.h>

namespace xio {

// Called for every import of a function that somebody redirected: the slot holds an address outside of
// the DLL that exports the function.
using FoundRedirect = void (*)(const char *function, void *target);

// Looks for these functions of the Windows I/O DLLs and setupapi. The caller holds the loader lock.
void find_redirects(const char *const *functions, size_t count, FoundRedirect found);

} // namespace xio
