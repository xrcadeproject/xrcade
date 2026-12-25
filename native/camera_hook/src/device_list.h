// The system's list of video cameras with XRCade's cameras at its end.
#pragma once

#include <dshow.h>

namespace xcam {

// Takes over the reference to the system's list and returns the one to hand to the game.
ICreateDevEnum *extend_device_list(ICreateDevEnum *system);

} // namespace xcam
