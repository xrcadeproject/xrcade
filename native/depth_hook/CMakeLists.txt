# XRCade depth hook
#   xrcade_depth_hook - DLL that XRCade loads into a running Direct3D 11 game. It finds the depth
#                       buffer with the most draws per frame and sends its nearness through GPU
#                       Capture's shared textures.
#   depth_test_app    - small Direct3D 11 program that draws two depth buffers (not shipped).
#
# Build with build.ps1 (finds MSVC via vswhere, stages the DLL into bin/).
cmake_minimum_required(VERSION 3.20)
project(xrcade_depth_hook VERSION 1.0.0 LANGUAGES C CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "The depth hook builds for Windows x64 only")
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

# Shaders are compiled here, never at run time. vcvars64 sets WindowsSdkVerBinPath for fxc.
find_program(FXC_EXE fxc
  HINTS "$ENV{WindowsSdkVerBinPath}x64" "$ENV{WindowsSdkVerBinPath}"
  PATHS "C:/Program Files (x86)/Windows Kits/10/bin/10.0.26100.0/x64"
        "C:/Program Files (x86)/Windows Kits/10/bin/10.0.22621.0/x64"
  NO_DEFAULT_PATH)
if(NOT FXC_EXE)
  file(GLOB FXC_CANDIDATES "C:/Program Files (x86)/Windows Kits/10/bin/*/x64/fxc.exe")
  list(SORT FXC_CANDIDATES)
  list(REVERSE FXC_CANDIDATES)
  if(FXC_CANDIDATES)
    list(GET FXC_CANDIDATES 0 FXC_EXE)
  endif()
endif()
if(NOT FXC_EXE)
  message(FATAL_ERROR "fxc.exe not found. Run build.ps1 or pass -DCMAKE_ARGS with the Windows SDK")
endif()

set(DEPTH_CONVERT "${CMAKE_CURRENT_SOURCE_DIR}/src/convert.hlsl")
set(DEPTH_CS_HEADER "${CMAKE_CURRENT_BINARY_DIR}/depth_convert_cs.h")
add_custom_command(OUTPUT ${DEPTH_CS_HEADER}
  COMMAND ${FXC_EXE} /nologo /O3 /T cs_5_0 /E cs_main /Vn g_depth_convert_cs
          /Fh ${DEPTH_CS_HEADER} ${DEPTH_CONVERT}
  DEPENDS ${DEPTH_CONVERT} VERBATIM)
add_custom_target(depth_shaders DEPENDS ${DEPTH_CS_HEADER})

set(LAYERS_HLSL "${CMAKE_CURRENT_SOURCE_DIR}/src/layers.hlsl")
set(LAYER_HEADERS "")
foreach(ENTRY composite count fill)
  set(LAYER_HEADER "${CMAKE_CURRENT_BINARY_DIR}/layers_${ENTRY}_cs.h")
  add_custom_command(OUTPUT ${LAYER_HEADER}
    COMMAND ${FXC_EXE} /nologo /O3 /T cs_5_0 /E cs_${ENTRY} /Vn g_layers_${ENTRY}_cs
            /Fh ${LAYER_HEADER} ${LAYERS_HLSL}
    DEPENDS ${LAYERS_HLSL} VERBATIM)
  list(APPEND LAYER_HEADERS ${LAYER_HEADER})
endforeach()
add_custom_target(layer_shaders DEPENDS ${LAYER_HEADERS})

set(TEST_SHADERS "${CMAKE_CURRENT_SOURCE_DIR}/tests/test_shaders.hlsl")
set(TEST_DEPTH_VS "${CMAKE_CURRENT_BINARY_DIR}/test_depth_vs.h")
set(TEST_COLOR_VS "${CMAKE_CURRENT_BINARY_DIR}/test_color_vs.h")
set(TEST_COLOR_PS "${CMAKE_CURRENT_BINARY_DIR}/test_color_ps.h")
add_custom_command(OUTPUT ${TEST_DEPTH_VS}
  COMMAND ${FXC_EXE} /nologo /T vs_5_0 /E depth_vs /Vn g_test_depth_vs
          /Fh ${TEST_DEPTH_VS} ${TEST_SHADERS}
  DEPENDS ${TEST_SHADERS} VERBATIM)
add_custom_command(OUTPUT ${TEST_COLOR_VS}
  COMMAND ${FXC_EXE} /nologo /T vs_5_0 /E color_vs /Vn g_test_color_vs
          /Fh ${TEST_COLOR_VS} ${TEST_SHADERS}
  DEPENDS ${TEST_SHADERS} VERBATIM)
add_custom_command(OUTPUT ${TEST_COLOR_PS}
  COMMAND ${FXC_EXE} /nologo /T ps_5_0 /E color_ps /Vn g_test_color_ps
          /Fh ${TEST_COLOR_PS} ${TEST_SHADERS}
  DEPENDS ${TEST_SHADERS} VERBATIM)

set(SCENE_HEADERS "")
foreach(ENTRY scene_vs scene_bg_ps scene_veil_ps scene_sprite_ps scene_add_ps scene_mask_ps scene_blit_ps)
  if(ENTRY MATCHES "_vs$")
    set(PROFILE vs_5_0)
  else()
    set(PROFILE ps_5_0)
  endif()
  set(SCENE_HEADER "${CMAKE_CURRENT_BINARY_DIR}/test_${ENTRY}.h")
  add_custom_command(OUTPUT ${SCENE_HEADER}
    COMMAND ${FXC_EXE} /nologo /T ${PROFILE} /E ${ENTRY} /Vn g_test_${ENTRY}
            /Fh ${SCENE_HEADER} ${TEST_SHADERS}
    DEPENDS ${TEST_SHADERS} VERBATIM)
  list(APPEND SCENE_HEADERS ${SCENE_HEADER})
endforeach()
add_custom_target(test_shaders DEPENDS ${TEST_DEPTH_VS} ${TEST_COLOR_VS} ${TEST_COLOR_PS} ${SCENE_HEADERS})

add_library(xrcade_depth_hook SHARED
  src/depth_hook.cpp
  src/depth_capture.cpp
  src/layer_capture.cpp
  src/depth_sender.cpp)
add_dependencies(xrcade_depth_hook depth_shaders layer_shaders)
target_include_directories(xrcade_depth_hook PRIVATE ${CMAKE_CURRENT_BINARY_DIR})
target_link_libraries(xrcade_depth_hook PRIVATE minhook d3d11 dxgi)
target_compile_definitions(xrcade_depth_hook PRIVATE XRCADE_DEPTH_HOOK_VERSION="${PROJECT_VERSION}")

add_executable(depth_test_app tests/depth_test_app.cpp)
add_dependencies(depth_test_app test_shaders)
target_include_directories(depth_test_app PRIVATE ${CMAKE_CURRENT_BINARY_DIR})
target_link_libraries(depth_test_app PRIVATE d3d11 dxgi)

# Written together with src/layer_plan.h; the hook needs the same header.
if(EXISTS "${CMAKE_CURRENT_SOURCE_DIR}/tests/layer_plan_test.cpp")
  add_executable(layer_plan_test tests/layer_plan_test.cpp)
  target_include_directories(layer_plan_test PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/src)
endif()
