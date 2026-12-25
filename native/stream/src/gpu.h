#pragma once
// Textures and fences that OpenGL (Godot) and Vulkan (PyroWave) both use. Direct3D 11 makes them, because
// every driver can import its handles on both sides.
#define NOMINMAX
#define VK_USE_PLATFORM_WIN32_KHR
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <d3d11_4.h>
#include <dxgi1_4.h>
#include <GL/gl.h>
#include <vulkan/vulkan.h>
#include <wrl/client.h>

#include <memory>
#include <string>

#include "pyrowave.h"

namespace xrstream {

using Microsoft::WRL::ComPtr;

uint64_t now_us();

/// A fence that one side signals and the other waits for, both on the GPU.
struct SharedFence {
	ComPtr<ID3D11Fence> d3d;
	GLuint gl = 0; // OpenGL semaphore, used on the render thread only
	pyrowave_sync_object vk = nullptr; // used on the codec thread only
	uint64_t value = 0; // last value that was or will be signalled
};

struct SharedTexture {
	ComPtr<ID3D11Texture2D> d3d;
	HANDLE for_vulkan = nullptr; // taken over by PyroWave
	GLuint gl = 0, gl_memory = 0;
	pyrowave_image vk = nullptr;
	int width = 0, height = 0;
	DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
	~SharedTexture();
};

/// The devices of one sender or receiver.
class Gpu {
public:
	~Gpu();
	/// Render thread. Empty on success, else what is missing.
	std::string open(bool video = false);
	ID3D11Device5 *d3d() const { return device.Get(); }

	// Any thread:
	bool make_texture(SharedTexture &t, int width, int height, DXGI_FORMAT format, bool written_by_vulkan);
	bool make_fence(SharedFence &f);

	// Render thread, with Godot's OpenGL context:
	bool import_gl(SharedTexture &t);
	bool import_gl(SharedFence &f);
	void gl_signal(SharedFence &f, uint64_t value, const GLuint *textures, int count);
	void gl_wait(SharedFence &f, uint64_t value, const GLuint *textures, int count);
	static void release_gl(SharedTexture &t);
	static void release_gl(SharedFence &f);

	// Codec thread:
	std::string open_codec();
	pyrowave_device codec() const { return pyro; }
	bool import_vk(SharedTexture &t, bool written_by_vulkan);
	bool import_vk(SharedFence &f);

private:
	ComPtr<ID3D11Device5> device;
	pyrowave_luid luid = {};
	pyrowave_device pyro = nullptr;
};

/// Draws textures with OpenGL and puts Godot's state back.
class GlDraw {
public:
	struct Rect { float x = 0, y = 0, w = 1, h = 1; };
	~GlDraw();
	bool begin(); // false: the shaders do not work here
	/// Copies `source` of a texture onto all of `target`.
	void copy(GLuint from, Rect source, GLuint target, int width, int height);
	/// Draws Y, Cb and Cr planes as RGB onto the part `place` of `target`.
	void yuv(const GLuint planes[3], GLuint target, int width, int height, Rect place);
	void end();

private:
	bool tried = false, usable = false;
	GLuint copy_program = 0, yuv_program = 0, vao = 0, fbo = 0, sampler = 0;
	GLint copy_rect = -1;
	struct {
		GLint program, vao, draw_fbo, read_fbo, active, texture[3], sampler[3], viewport[4];
		GLboolean blend, depth, cull, scissor, stencil, mask[4], srgb;
	} saved = {};
};

} // namespace xrstream
