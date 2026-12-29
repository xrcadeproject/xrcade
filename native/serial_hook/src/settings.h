// Required game settings: while XRCade serves a port, an .ini read in the game's folder or the
// current directory gets a temporary copy with only the listed values replaced.
#pragma once

#include "common.h"

namespace xsh {

// INVALID_HANDLE_VALUE means "no override, open the original file as usual".
HANDLE try_settings_override_w(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ);
HANDLE try_settings_override_a(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disposition,
		DWORD flags, HANDLE templ);
HANDLE try_settings_override_2(LPCWSTR name, DWORD access, DWORD share, DWORD disposition,
		LPCREATEFILE2_EXTENDED_PARAMETERS params);

} // namespace xsh
