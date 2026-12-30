# XRCade serial hook
#   xrcade_serial_hook  - DLL that XRCade loads into a running game. It hooks the game's COM port
#                         APIs and connects the ports XRCade claims to XRCade through named pipes.
#   serial_test_app     - small console app that opens COM ports the way games do (not shipped).
#
# Build with build.ps1 (finds MSVC via vswhere, stages the DLL into bin/), or from an
# "x64 Native Tools" prompt:
#   cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release
#   cmake --build build
cmake_minimum_required(VERSION 3.20)
project(xrcade_serial_hook VERSION 1.2.0 LANGUAGES C CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "The serial hook builds for Windows x64 only")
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
  # MinHook v1.3.4. Its own CMakeLists needs an old CMake policy level, so only the sources are used.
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
add_compile_options(/utf-8 /W3)

add_library(xrcade_serial_hook SHARED
  src/dllmain.cpp src/hooks.cpp src/enumeration.cpp src/real_port.cpp src/virtual_port.cpp src/log.cpp src/names.cpp
  src/number_format.cpp src/imports.cpp src/redirects.cpp src/settings.cpp)
target_link_libraries(xrcade_serial_hook PRIVATE minhook advapi32)
target_compile_definitions(xrcade_serial_hook PRIVATE
  XRCADE_SERIAL_HOOK_VERSION="${PROJECT_VERSION}")

add_executable(serial_test_app tests/serial_test_app.cpp tests/extended_io.cpp tests/baud_override.cpp
  tests/redirects.cpp tests/settings_test.cpp tests/pause_test.cpp)
target_link_libraries(serial_test_app PRIVATE minhook advapi32)
