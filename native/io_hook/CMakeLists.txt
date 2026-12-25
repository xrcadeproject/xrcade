# XRCade I/O board hook
#   xrcade_io_hook   - DLL that XRCade loads into the program that reads the arcade USB I/O board. It adds
#                      XRCade's buttons, coins and analog values to the reports and copies the outputs.
#   io_test_app      - small console app that reads the board the way games do (not shipped).
#   io_test_emulator - a second, foreign board emulation for that app (not shipped).
#
# Build with build.ps1 (finds MSVC via vswhere, stages the DLL into bin/).
cmake_minimum_required(VERSION 3.20)
project(xrcade_io_hook VERSION 1.0.0 LANGUAGES C CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "The I/O board hook builds for Windows x64 only")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
# Static CRT: the DLL is loaded into foreign processes that may not ship our runtime.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

set(MINHOOK_DIR "" CACHE PATH "Local MinHook checkout (optional)")
if(MINHOOK_DIR)
  set(MINHOOK_SRC "${MINHOOK_DIR}")
else()
  include(FetchContent)
  # MinHook v1.3.4, the same commit as native/serial_hook.
  FetchContent_Declare(minhook GIT_REPOSITORY https://github.com/TsudaKageyu/minhook.git
                       GIT_TAG c3fcafdc10146beb5919319d0683e44e3c30d537 SOURCE_SUBDIR _none_)
  FetchContent_MakeAvailable(minhook)
  set(MINHOOK_SRC "${minhook_SOURCE_DIR}")
endif()

add_library(minhook STATIC
  ${MINHOOK_SRC}/src/buffer.c ${MINHOOK_SRC}/src/hook.c ${MINHOOK_SRC}/src/trampoline.c
  ${MINHOOK_SRC}/src/hde/hde64.c)
target_include_directories(minhook PUBLIC ${MINHOOK_SRC}/include)

add_compile_definitions(WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE _CRT_SECURE_NO_WARNINGS)
add_compile_options(/utf-8 /W4)

add_library(xrcade_io_hook SHARED src/dllmain.cpp src/hooks.cpp src/imports.cpp src/handles.cpp
  src/pending_reads.cpp src/reports.cpp src/virtual_board.cpp)
target_link_libraries(xrcade_io_hook PRIVATE minhook)
target_compile_definitions(xrcade_io_hook PRIVATE XRCADE_IO_HOOK_VERSION="${PROJECT_VERSION}")

add_executable(io_test_app tests/io_test_app.cpp)
target_link_libraries(io_test_app PRIVATE setupapi hid)
add_library(io_test_emulator SHARED tests/io_test_emulator.cpp)
