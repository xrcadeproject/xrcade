# XRCade touch hook
#   xrcade_touch_hook  - DLL that XRCade loads into a running game. It gives the game's window
#                        touches as WM_TOUCH, WM_POINTER* or mouse messages.
#   touch_test_app     - small window that notes the input it receives (not shipped).
#   other_hook         - stands for another tool that hooks the same functions (not shipped).
#
# Build with build.ps1 (finds MSVC via vswhere, stages the DLL into bin/).
cmake_minimum_required(VERSION 3.20)
project(xrcade_touch_hook VERSION 1.0.0 LANGUAGES C CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "The touch hook builds for Windows x64 only")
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

add_library(xrcade_touch_hook SHARED src/dllmain.cpp src/answers.cpp src/frames.cpp src/worker.cpp)
target_link_libraries(xrcade_touch_hook PRIVATE minhook user32)
target_compile_definitions(xrcade_touch_hook PRIVATE XRCADE_TOUCH_HOOK_VERSION="${PROJECT_VERSION}")

add_executable(touch_test_app tests/touch_test_app.cpp)
target_link_libraries(touch_test_app PRIVATE user32)
add_library(other_hook SHARED tests/other_hook.cpp)
target_link_libraries(other_hook PRIVATE minhook user32)
