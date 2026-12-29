// Import tables of all loaded modules, for CreateFile redirects installed by a loader.
#pragma once

#include <windows.h>

namespace xsh {

// Called for every import of a searched function that points outside kernel32/kernelbase.
using FoundRedirect = void (*)(const char *function, void *target);

// The caller holds the loader lock.
void find_redirects(const char *const *functions, size_t count, FoundRedirect found);

} // namespace xsh
