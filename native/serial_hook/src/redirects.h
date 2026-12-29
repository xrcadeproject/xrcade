// CreateFileW/A/2 targets that a loader put into the program's import tables, hooked so XRCade
// still serves claimed ports and still applies required game settings.
#pragma once

namespace xsh {

// Hooks redirected targets found right now. The caller holds the loader lock (DllMain holds it).
void scan_redirects();

// Starts the worker that rescans on module loads and every 100 ms during the first 60 s.
void start_redirect_worker();

} // namespace xsh
