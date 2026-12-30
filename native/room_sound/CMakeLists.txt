# XRCade room sound:
#   xrcade_room_sound - C DLL that plays up to four cabinets' game sound in a room layout using WASAPI.
#   room_sound_loopback_probe - test helper that detects a quiet test burst through endpoint loopback.
#
# Build with build.ps1 (finds MSVC via vswhere and stages the DLL into bin/).
cmake_minimum_required(VERSION 3.20)
project(xrcade_room_sound VERSION 1.0.0 LANGUAGES CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "Room sound builds for Windows x64 only")
endif()

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_compile_definitions(WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE _CRT_SECURE_NO_WARNINGS)
add_compile_options(/utf-8 /W4 /permissive-)

add_library(xrcade_room_sound SHARED
  src/dsp.cpp
  src/room_sound.cpp
  src/wasapi_output.cpp)
target_include_directories(xrcade_room_sound PRIVATE src)
target_compile_definitions(xrcade_room_sound PRIVATE XRCADE_ROOM_SOUND_BUILD)
target_compile_definitions(xrcade_room_sound PRIVATE XRCADE_ROOM_SOUND_VERSION="${PROJECT_VERSION}")
target_link_libraries(xrcade_room_sound PRIVATE mmdevapi ole32 avrt)

add_executable(room_sound_loopback_probe tests/loopback_probe.cpp src/wasapi_output.cpp)
target_include_directories(room_sound_loopback_probe PRIVATE src)
target_link_libraries(room_sound_loopback_probe PRIVATE mmdevapi ole32)

add_executable(room_sound_fill_test tests/fill_control_test.cpp)
target_include_directories(room_sound_fill_test PRIVATE src)
