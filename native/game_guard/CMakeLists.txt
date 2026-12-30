# XRCade game guard
#   xrcade_game_guard - console helper that resumes a suspended game when XRCade ends.
#
# Build with build.ps1 (finds MSVC via vswhere, stages the EXE into bin/).
cmake_minimum_required(VERSION 3.20)
project(xrcade_game_guard VERSION 1.0.0 LANGUAGES CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "The game guard builds for Windows x64 only")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_compile_definitions(WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE _CRT_SECURE_NO_WARNINGS)
add_compile_options(/utf-8 /W4 /WX)

add_executable(xrcade_game_guard src/main.cpp)

add_executable(guard_contract_test tests/guard_contract_test.cpp)
