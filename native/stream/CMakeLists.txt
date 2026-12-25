# xrcade_stream: PyroWave pictures between two PCs, as a GDExtension. Build it with build.ps1.
# Dependencies are fetched at pinned commits unless *_DIR points at a local checkout.
cmake_minimum_required(VERSION 3.27)
project(xrcade_stream LANGUAGES C CXX)
if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
  message(FATAL_ERROR "Windows x64 only")
endif()
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_MSVC_RUNTIME_LIBRARY MultiThreaded)
set(CMAKE_POLICY_DEFAULT_CMP0091 NEW)

set(GODOT_CPP_DIR "" CACHE PATH "Local godot-cpp checkout")
set(PYROWAVE_DIR "" CACHE PATH "Local PyroWave checkout with Granite")
include(FetchContent)
if(GODOT_CPP_DIR)
  set(godotcpp_SOURCE_DIR "${GODOT_CPP_DIR}")
else()
  FetchContent_Populate(godotcpp GIT_REPOSITORY https://github.com/godotengine/godot-cpp.git
    GIT_TAG 7d69bf214ce5f4bd2a75ce9047f606bdd536e679)
endif()
if(PYROWAVE_DIR)
  set(pyrowave_SOURCE_DIR "${PYROWAVE_DIR}")
else()
  FetchContent_Populate(pyrowave GIT_REPOSITORY https://github.com/Themaister/pyrowave.git
    GIT_TAG a32b05e03d70826b19d4d11ff74fe166ed74371b)
  FetchContent_Populate(granite GIT_REPOSITORY https://github.com/Themaister/Granite.git
    GIT_TAG 53090429539bf3404250d18fe58db971f0907c04 SOURCE_DIR "${pyrowave_SOURCE_DIR}/Granite"
    GIT_SUBMODULES third_party/volk third_party/khronos/vulkan-headers)
endif()

# Otherwise the messages of godot-cpp and Granite carry the folders of the PC that built the DLL.
if(MSVC)
  foreach(folder "${CMAKE_BINARY_DIR}" "${CMAKE_CURRENT_SOURCE_DIR}" "${godotcpp_SOURCE_DIR}" "${pyrowave_SOURCE_DIR}")
    cmake_path(NATIVE_PATH folder NORMALIZE trimmed)
    add_compile_options("/d1trimfile:${trimmed}\\")
  endforeach()
endif()

set(GODOTCPP_TARGET template_release CACHE STRING "" FORCE)
set(GODOTCPP_API_VERSION 4.4 CACHE STRING "" FORCE)
add_subdirectory("${godotcpp_SOURCE_DIR}" godot-cpp EXCLUDE_FROM_ALL)

# What PyroWave sets for its own small library.
foreach(off VULKAN_SHADER_MANAGER_RUNTIME_COMPILER SHADER_COMPILER_OPTIMIZE VULKAN_SPIRV_CROSS VULKAN_SYSTEM_HANDLES
    RENDERER VULKAN_FOSSILIZE FFMPEG FFMPEG_VULKAN TOOLS INSTALL_TARGETS)
  set(GRANITE_${off} OFF CACHE BOOL "" FORCE)
endforeach()
set(GRANITE_POSITION_INDEPENDENT ON CACHE BOOL "" FORCE)
set(GRANITE_SHIPPING ON CACHE BOOL "" FORCE)
set(GRANITE_PLATFORM null CACHE STRING "" FORCE)
add_subdirectory("${pyrowave_SOURCE_DIR}/Granite" granite EXCLUDE_FROM_ALL)
add_subdirectory("${pyrowave_SOURCE_DIR}" pyrowave EXCLUDE_FROM_ALL)

add_library(xrcade_stream SHARED
  src/game_sound.cpp src/register_types.cpp src/gpu.cpp src/stream_sender.cpp src/stream_receiver.cpp src/video.cpp
  "${pyrowave_SOURCE_DIR}/pyrowave_c.cpp" "${pyrowave_SOURCE_DIR}/Granite/video/scaler.cpp")
target_include_directories(xrcade_stream PRIVATE "${pyrowave_SOURCE_DIR}" "${pyrowave_SOURCE_DIR}/shaders"
  "${pyrowave_SOURCE_DIR}/Granite/video" "${pyrowave_SOURCE_DIR}/Granite/third_party/khronos/vulkan-headers/include")
target_compile_definitions(xrcade_stream PRIVATE _CRT_SECURE_NO_WARNINGS)
target_compile_options(xrcade_stream PRIVATE /utf-8 /EHsc /wd4267 /wd4244 /wd4309 /wd4005)
target_link_libraries(xrcade_stream PRIVATE godot::cpp pyrowave granite-vulkan granite-math d3d11 mfplat mfuuid mf wmcodecdspuuid ole32 oleaut32 mmdevapi dxgi opengl32 ws2_32)
set_target_properties(xrcade_stream PROPERTIES OUTPUT_NAME xrcade_stream.windows.x86_64)

set(ADDON "${CMAKE_CURRENT_SOURCE_DIR}/../../addons/xrcade_stream")
add_custom_command(TARGET xrcade_stream POST_BUILD
  COMMAND ${CMAKE_COMMAND} -E make_directory "${ADDON}/bin"
  COMMAND ${CMAKE_COMMAND} -E copy_if_different $<TARGET_FILE:xrcade_stream> "${ADDON}/bin/")
