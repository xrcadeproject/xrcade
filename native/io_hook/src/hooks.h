// The Windows functions through which a program talks to the board.
#pragma once

namespace xio {

// Hooks Windows' own functions. Call it under the loader lock.
bool install_hooks();
// Looks for functions that other tools have put into import tables since, and hooks them. Call both under
// the loader lock.
void look_for_redirects();
void hook_redirects();

} // namespace xio
