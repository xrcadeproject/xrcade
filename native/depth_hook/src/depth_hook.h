#pragma once
// Internals shared by the depth hook's files. depth_block.h is the interface XRCade sees.

#include <windows.h>
#include <d3d11.h>
#include <d3d11_1.h>
#include <d3d11_4.h>

#include <cstdint>
#include <cstdio>

#include "depth_block.h"

namespace xdh {

extern xrcade::DepthBlock *g_block;
extern HMODULE g_module;

uint64_t now_ms();
bool awake();
void log_line(const char *format, ...);
void report_failure(xrcade::DepthStatus status, const char *format, ...);
void set_status(xrcade::DepthStatus status);
bool start_depth_capture();

} // namespace xdh
