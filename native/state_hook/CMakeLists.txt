# XRCade state hook
#   xrcade_state_hook  - DLL that XRCade loads into a running game. It notes which files the game
#                        opens in shared memory, from which XRCade tells the game's phase, and
#                        copies the LED frames when the game's profile names an LED function.
#   state_test_app     - small console app that opens files and sends LED frames the way games do (not shipped).
#   led_test_driver    - the LED driver DLL of that app (not shipped).
#   watch_test_driver  - a DLL of that app with functions to watch (not shipped).
#
# Build with build.ps1 (finds MSVC via vswhere, stages the DLL into bin/).
cmake_minimum_required(VERSION 3.20)
project(xrcade_state_hook VERSION 1.3.0 LANGUAGES C CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "The state hook builds for Windows x64 only")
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

add_library(xrcade_state_hook SHARED src/state_hook.cpp src/function_hooks.cpp src/led_hook.cpp src/watch_hook.cpp)
target_link_libraries(xrcade_state_hook PRIVATE minhook)
target_compile_definitions(xrcade_state_hook PRIVATE XRCADE_STATE_HOOK_VERSION="${PROJECT_VERSION}")

add_executable(state_test_app tests/state_test_app.cpp)
add_library(led_test_driver SHARED tests/led_test_driver.cpp)
add_library(watch_test_driver SHARED tests/watch_test_driver.cpp)
