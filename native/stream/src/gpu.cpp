#include "gpu.h"

#include <cstring>

namespace xrstream {

namespace {
constexpr GLenum GL_NUM_EXTENSIONS_ = 0x821D, GL_DEDICATED_ = 0x9581, GL_D3D11_IMAGE_ = 0x958B, GL_D3D12_FENCE_ = 0x9594,
		GL_FENCE_VALUE_ = 0x9595, GL_LAYOUT_GENERAL_ = 0x958D, GL_LUID_ = 0x9599, GL_R8_ = 0x8229, GL_RGBA8_ = 0x8058,
		GL_CLAMP_ = 0x812F, GL_TEXTURE0_ = 0x84C0, GL_ACTIVE_ = 0x84E0, GL_PROGRAM_ = 0x8B8D, GL_VAO_ = 0x85B5,
		GL_DRAW_FBO_ = 0x8CA9, GL_READ_FBO_ = 0x8CA8, GL_DRAW_FBO_BINDING_ = 0x8CA6, GL_READ_FBO_BINDING_ = 0x8CAA,
		GL_COLOR0_ = 0x8CE0, GL_VERTEX_ = 0x8B31, GL_FRAGMENT_ = 0x8B30, GL_COMPILED_ = 0x8B81, GL_LINKED_ = 0x8B82,
		GL_SAMPLER_BINDING_ = 0x8919, GL_SRGB_WRITE_ = 0x8DB9;
typedef char GLchar;
typedef unsigned long long GLu64;

#define GL_FUNCTIONS(X) \
	X(const GLubyte *, glGetStringi, (GLenum, GLuint)) \
	X(void, glGetUnsignedBytevEXT, (GLenum, GLubyte *)) \
	X(void, glCreateMemoryObjectsEXT, (GLsizei, GLuint *)) \
	X(void, glDeleteMemoryObjectsEXT, (GLsizei, const GLuint *)) \
	X(void, glMemoryObjectParameterivEXT, (GLuint, GLenum, const GLint *)) \
	X(void, glImportMemoryWin32HandleEXT, (GLuint, GLu64, GLenum, void *)) \
	X(void, glTexStorageMem2DEXT, (GLenum, GLsizei, GLenum, GLsizei, GLsizei, GLuint, GLu64)) \
	X(void, glGenSemaphoresEXT, (GLsizei, GLuint *)) \
	X(void, glDeleteSemaphoresEXT, (GLsizei, const GLuint *)) \
	X(void, glImportSemaphoreWin32HandleEXT, (GLuint, GLenum, void *)) \
	X(void, glSemaphoreParameterui64vEXT, (GLuint, GLenum, const GLu64 *)) \
	X(void, glWaitSemaphoreEXT, (GLuint, GLuint, const GLuint *, GLuint, const GLuint *, const GLenum *)) \
	X(void, glSignalSemaphoreEXT, (GLuint, GLuint, const GLuint *, GLuint, const GLuint *, const GLenum *)) \
	X(GLuint, glCreateShader, (GLenum)) \
	X(void, glShaderSource, (GLuint, GLsizei, const GLchar *const *, const GLint *)) \
	X(void, glCompileShader, (GLuint)) \
	X(void, glGetShaderiv, (GLuint, GLenum, GLint *)) \
	X(void, glDeleteShader, (GLuint)) \
	X(GLuint, glCreateProgram, ()) \
	X(void, glAttachShader, (GLuint, GLuint)) \
	X(void, glLinkProgram, (GLuint)) \
	X(void, glGetProgramiv, (GLuint, GLenum, GLint *)) \
	X(void, glDeleteProgram, (GLuint)) \
	X(void, glUseProgram, (GLuint)) \
	X(GLint, glGetUniformLocation, (GLuint, const GLchar *)) \
	X(void, glUniform1i, (GLint, GLint)) \
	X(void, glUniform4f, (GLint, GLfloat, GLfloat, GLfloat, GLfloat)) \
	X(void, glActiveTexture, (GLenum)) \
	X(void, glGenVertexArrays, (GLsizei, GLuint *)) \
	X(void, glDeleteVertexArrays, (GLsizei, const GLuint *)) \
	X(void, glBindVertexArray, (GLuint)) \
	X(void, glGenFramebuffers, (GLsizei, GLuint *)) \
	X(void, glDeleteFramebuffers, (GLsizei, const GLuint *)) \
	X(void, glBindFramebuffer, (GLenum, GLuint)) \
	X(void, glFramebufferTexture2D, (GLenum, GLenum, GLenum, GLuint, GLint)) \
	X(void, glBindSampler, (GLuint, GLuint)) \
	X(void, glGenSamplers, (GLsizei, GLuint *)) \
	X(void, glDeleteSamplers, (GLsizei, const GLuint *)) \
	X(void, glSamplerParameteri, (GLuint, GLenum, GLint))

struct Gl {
	bool tried = false;
	std::string problem;
#define X(result, name, arguments) result(APIENTRY *name) arguments = nullptr;
	GL_FUNCTIONS(X)
#undef X
	const std::string &load() {
		if (tried)
			return problem;
		tried = true;
#define X(result, name, arguments) \
	name = reinterpret_cast<decltype(name)>(wglGetProcAddress(#name)); \
	if (!name && problem.empty()) problem = std::string("the graphics driver has no ") + #name;
		GL_FUNCTIONS(X)
#undef X
		if (!problem.empty())
			return problem;
		bool memory = false, semaphore = false;
		GLint count = 0;
		glGetIntegerv(GL_NUM_EXTENSIONS_, &count);
		for (GLint i = 0; i < count; i++) {
			auto name = reinterpret_cast<const char *>(glGetStringi(GL_EXTENSIONS, i));
			memory |= name && !strcmp(name, "GL_EXT_memory_object_win32");
			semaphore |= name && !strcmp(name, "GL_EXT_semaphore_win32");
		}
		if (!memory || !semaphore)
			problem = "the graphics driver cannot share textures with OpenGL";
		return problem;
	}
} gl;

HANDLE share(IUnknown *object) {
	HANDLE handle = nullptr;
	ComPtr<IDXGIResource1> resource;
	ComPtr<ID3D11Fence> fence;
	if (SUCCEEDED(object->QueryInterface(IID_PPV_ARGS(&fence))))
		fence->CreateSharedHandle(nullptr, GENERIC_ALL, nullptr, &handle);
	else if (SUCCEEDED(object->QueryInterface(IID_PPV_ARGS(&resource))))
		resource->CreateSharedHandle(nullptr, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, nullptr, &handle);
	return handle;
}
} // namespace

uint64_t now_us() {
	static const LONGLONG frequency = [] { LARGE_INTEGER f; QueryPerformanceFrequency(&f); return f.QuadPart; }();
	LARGE_INTEGER t;
	QueryPerformanceCounter(&t);
	return uint64_t(t.QuadPart / frequency * 1000000 + t.QuadPart % frequency * 1000000 / frequency);
}

SharedTexture::~SharedTexture() {
	if (vk)
		pyrowave_image_destroy(vk);
	if (for_vulkan)
		CloseHandle(for_vulkan);
}

Gpu::~Gpu() {
	if (pyro)
		pyrowave_device_destroy(pyro);
}

std::string Gpu::open(bool video) {
	if (!wglGetCurrentContext())
		return "needs Godot's Compatibility renderer";
	if (auto &problem = gl.load(); !problem.empty())
		return problem;
	gl.glGetUnsignedBytevEXT(GL_LUID_, luid.luid);
	ComPtr<IDXGIFactory4> factory;
	ComPtr<IDXGIAdapter> adapter;
	LUID id;
	memcpy(&id, luid.luid, sizeof(id));
	if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) || FAILED(factory->EnumAdapterByLuid(id, IID_PPV_ARGS(&adapter))))
		return "Direct3D does not know Godot's graphics card";
	ComPtr<ID3D11Device> base;
	if (FAILED(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, video ? D3D11_CREATE_DEVICE_VIDEO_SUPPORT : 0, nullptr, 0, D3D11_SDK_VERSION, &base, nullptr, nullptr))
			|| FAILED(base.As(&device)))
		return "Direct3D 11.4 is missing";
	ComPtr<ID3D11Multithread> threads;
	// Encoder and decoder use the device from threads of their own.
	if (video && SUCCEEDED(device.As(&threads)))
		threads->SetMultithreadProtected(TRUE);
	return "";
}

std::string Gpu::open_codec() {
	uint32_t major = 0, minor = 0, patch = 0;
	pyrowave_get_api_version(&major, &minor, &patch);
	if (pyrowave_create_device_by_compat(0, 0, nullptr, nullptr, &luid, VK_QUEUE_GLOBAL_PRIORITY_MEDIUM, &pyro) != PYROWAVE_SUCCESS)
		return "PyroWave needs a graphics card and driver with Vulkan 1.3";
	if (!pyrowave_device_confirm_interop_support(pyro))
		return "the graphics driver cannot share textures with Vulkan";
	return "";
}

bool Gpu::make_texture(SharedTexture &t, int width, int height, DXGI_FORMAT format, bool written_by_vulkan) {
	D3D11_TEXTURE2D_DESC desc = {};
	desc.Width = width;
	desc.Height = height;
	desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
	desc.Format = format;
	desc.BindFlags = D3D11_BIND_SHADER_RESOURCE | (written_by_vulkan ? D3D11_BIND_UNORDERED_ACCESS : 0) | D3D11_BIND_RENDER_TARGET;
	desc.MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
	if (FAILED(device->CreateTexture2D(&desc, nullptr, &t.d3d)))
		return false;
	t.width = width;
	t.height = height;
	t.format = format;
	t.for_vulkan = share(t.d3d.Get());
	return t.for_vulkan != nullptr;
}

bool Gpu::make_fence(SharedFence &f) {
	return SUCCEEDED(device->CreateFence(0, D3D11_FENCE_FLAG_SHARED, IID_PPV_ARGS(&f.d3d)));
}

bool Gpu::import_gl(SharedTexture &t) {
	HANDLE handle = share(t.d3d.Get());
	if (!handle)
		return false;
	GLint before = 0;
	glGetIntegerv(GL_TEXTURE_BINDING_2D, &before);
	while (glGetError() != GL_NO_ERROR) {}
	bool one = t.format == DXGI_FORMAT_R8_UNORM;
	GLu64 raw = GLu64(t.width) * t.height * (one ? 1 : 4);
	// The driver checks the size of the allocation, which Direct3D 11 does not tell: try the usual roundings.
	auto rounded = [raw](GLu64 step) { return (raw + step - 1) / step * step; };
	bool ok = false;
	for (GLu64 bytes : { rounded(1 << 20), raw, rounded(1 << 16), rounded(2 << 20), raw * 2 }) {
		GLint dedicated = GL_TRUE;
		gl.glCreateMemoryObjectsEXT(1, &t.gl_memory);
		gl.glMemoryObjectParameterivEXT(t.gl_memory, GL_DEDICATED_, &dedicated);
		gl.glImportMemoryWin32HandleEXT(t.gl_memory, bytes, GL_D3D11_IMAGE_, handle);
		ok = glGetError() == GL_NO_ERROR;
		glGenTextures(1, &t.gl);
		glBindTexture(GL_TEXTURE_2D, t.gl);
		gl.glTexStorageMem2DEXT(GL_TEXTURE_2D, 1, one ? GL_R8_ : GL_RGBA8_, t.width, t.height, t.gl_memory, 0);
		ok = glGetError() == GL_NO_ERROR && ok;
		if (ok)
			break;
		release_gl(t);
	}
	glBindTexture(GL_TEXTURE_2D, before);
	CloseHandle(handle);
	return ok;
}

bool Gpu::import_gl(SharedFence &f) {
	HANDLE handle = share(f.d3d.Get());
	if (!handle)
		return false;
	while (glGetError() != GL_NO_ERROR) {}
	gl.glGenSemaphoresEXT(1, &f.gl);
	gl.glImportSemaphoreWin32HandleEXT(f.gl, GL_D3D12_FENCE_, handle);
	CloseHandle(handle);
	return glGetError() == GL_NO_ERROR;
}

static void layouts(GLenum (&out)[16]) {
	for (auto &layout : out)
		layout = GL_LAYOUT_GENERAL_;
}

void Gpu::gl_signal(SharedFence &f, uint64_t value, const GLuint *textures, int count) {
	GLenum layout[16];
	layouts(layout);
	GLu64 v = value;
	gl.glSemaphoreParameterui64vEXT(f.gl, GL_FENCE_VALUE_, &v);
	gl.glSignalSemaphoreEXT(f.gl, 0, nullptr, count, textures, layout);
}

void Gpu::gl_wait(SharedFence &f, uint64_t value, const GLuint *textures, int count) {
	GLenum layout[16];
	layouts(layout);
	GLu64 v = value;
	gl.glSemaphoreParameterui64vEXT(f.gl, GL_FENCE_VALUE_, &v);
	gl.glWaitSemaphoreEXT(f.gl, 0, nullptr, count, textures, layout);
}

void Gpu::release_gl(SharedTexture &t) {
	if (t.gl)
		glDeleteTextures(1, &t.gl);
	if (t.gl_memory)
		gl.glDeleteMemoryObjectsEXT(1, &t.gl_memory);
	t.gl = t.gl_memory = 0;
}

void Gpu::release_gl(SharedFence &f) {
	if (f.gl)
		gl.glDeleteSemaphoresEXT(1, &f.gl);
	f.gl = 0;
}

bool Gpu::import_vk(SharedTexture &t, bool written_by_vulkan) {
	VkImageCreateInfo image = { VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO };
	image.imageType = VK_IMAGE_TYPE_2D;
	image.extent = { uint32_t(t.width), uint32_t(t.height), 1u };
	image.mipLevels = image.arrayLayers = 1;
	image.flags = VK_IMAGE_CREATE_MUTABLE_FORMAT_BIT;
	image.usage = VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_TRANSFER_SRC_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT
			| (written_by_vulkan ? VK_IMAGE_USAGE_STORAGE_BIT : 0);
	image.format = t.format == DXGI_FORMAT_R8_UNORM ? VK_FORMAT_R8_UNORM : VK_FORMAT_R8G8B8A8_UNORM;
	image.samples = VK_SAMPLE_COUNT_1_BIT;
	image.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
	image.tiling = VK_IMAGE_TILING_OPTIMAL;
	pyrowave_image_create_info info = {};
	info.device = pyro;
	info.external_handle = pyrowave_os_handle(t.for_vulkan);
	info.handle_type = VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D11_TEXTURE_BIT;
	info.image_create_info = &image;
	if (pyrowave_image_create(&info, &t.vk) != PYROWAVE_SUCCESS)
		return false;
	t.for_vulkan = nullptr;
	return true;
}

bool Gpu::import_vk(SharedFence &f) {
	pyrowave_sync_object_create_info info = {};
	info.device = pyro;
	info.external_handle = pyrowave_os_handle(share(f.d3d.Get()));
	info.handle_type = VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_D3D12_FENCE_BIT;
	info.semaphore_type = VK_SEMAPHORE_TYPE_TIMELINE;
	return pyrowave_sync_object_create(&info, &f.vk) == PYROWAVE_SUCCESS;
}

// ---- drawing ----------------------------------------------------------------

static GLuint build(const char *fragment) {
	static const char *vertex = R"(#version 330
uniform vec4 rect;
out vec2 at;
void main() {
	vec2 corner = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
	at = rect.xy + corner * rect.zw;
	gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
})";
	GLuint program = gl.glCreateProgram();
	GLint ok = 1;
	for (auto [type, source] : { std::pair{ GL_VERTEX_, vertex }, std::pair{ GL_FRAGMENT_, fragment } }) {
		GLuint shader = gl.glCreateShader(type);
		gl.glShaderSource(shader, 1, &source, nullptr);
		gl.glCompileShader(shader);
		GLint compiled = 0;
		gl.glGetShaderiv(shader, GL_COMPILED_, &compiled);
		ok &= compiled;
		gl.glAttachShader(program, shader);
		gl.glDeleteShader(shader);
	}
	gl.glLinkProgram(program);
	GLint linked = 0;
	gl.glGetProgramiv(program, GL_LINKED_, &linked);
	if (ok && linked)
		return program;
	gl.glDeleteProgram(program);
	return 0;
}

bool GlDraw::begin() {
	if (!tried) {
		tried = true;
		copy_program = build(R"(#version 330
uniform sampler2D source;
in vec2 at;
out vec4 colour;
void main() { colour = vec4(texture(source, at).rgb, 1.0); })");
		yuv_program = build(R"(#version 330
uniform sampler2D plane_y;
uniform sampler2D plane_cb;
uniform sampler2D plane_cr;
in vec2 at;
out vec4 colour;
void main() {
	float y = texture(plane_y, at).r, cb = texture(plane_cb, at).r - 0.5, cr = texture(plane_cr, at).r - 0.5;
	// BT.709, full range: what PyroWave makes from RGB.
	colour = vec4(clamp(vec3(y + 1.5748 * cr, y - 0.187324 * cb - 0.468124 * cr, y + 1.8556 * cb), 0.0, 1.0), 1.0);
})");
		gl.glGenVertexArrays(1, &vao);
		gl.glGenFramebuffers(1, &fbo);
		gl.glGenSamplers(1, &sampler);
		for (GLenum filter : { GL_TEXTURE_MIN_FILTER, GL_TEXTURE_MAG_FILTER })
			gl.glSamplerParameteri(sampler, filter, GL_LINEAR);
		for (GLenum wrap : { GL_TEXTURE_WRAP_S, GL_TEXTURE_WRAP_T })
			gl.glSamplerParameteri(sampler, wrap, GL_CLAMP_);
		usable = copy_program && yuv_program;
	}
	if (!usable)
		return false;
	glGetIntegerv(GL_PROGRAM_, &saved.program);
	glGetIntegerv(GL_VAO_, &saved.vao);
	glGetIntegerv(GL_DRAW_FBO_BINDING_, &saved.draw_fbo);
	glGetIntegerv(GL_READ_FBO_BINDING_, &saved.read_fbo);
	glGetIntegerv(GL_ACTIVE_, &saved.active);
	glGetIntegerv(GL_VIEWPORT, saved.viewport);
	glGetBooleanv(GL_COLOR_WRITEMASK, saved.mask);
	saved.blend = glIsEnabled(GL_BLEND);
	saved.depth = glIsEnabled(GL_DEPTH_TEST);
	saved.cull = glIsEnabled(GL_CULL_FACE);
	saved.scissor = glIsEnabled(GL_SCISSOR_TEST);
	saved.stencil = glIsEnabled(GL_STENCIL_TEST);
	saved.srgb = glIsEnabled(GL_SRGB_WRITE_);
	for (int i = 0; i < 3; i++) {
		gl.glActiveTexture(GL_TEXTURE0_ + i);
		glGetIntegerv(GL_TEXTURE_BINDING_2D, &saved.texture[i]);
		glGetIntegerv(GL_SAMPLER_BINDING_, &saved.sampler[i]);
		gl.glBindSampler(i, sampler);
	}
	for (GLenum state : { GLenum(GL_BLEND), GLenum(GL_DEPTH_TEST), GLenum(GL_CULL_FACE), GLenum(GL_SCISSOR_TEST), GLenum(GL_STENCIL_TEST), GL_SRGB_WRITE_ })
		glDisable(state);
	glColorMask(1, 1, 1, 1);
	gl.glBindVertexArray(vao);
	gl.glBindFramebuffer(GL_DRAW_FBO_, fbo);
	return true;
}

void GlDraw::copy(GLuint from, Rect source, GLuint target, int width, int height) {
	gl.glFramebufferTexture2D(GL_DRAW_FBO_, GL_COLOR0_, GL_TEXTURE_2D, target, 0);
	glViewport(0, 0, width, height);
	gl.glUseProgram(copy_program);
	gl.glUniform1i(gl.glGetUniformLocation(copy_program, "source"), 0);
	gl.glUniform4f(gl.glGetUniformLocation(copy_program, "rect"), source.x, source.y, source.w, source.h);
	gl.glActiveTexture(GL_TEXTURE0_);
	glBindTexture(GL_TEXTURE_2D, from);
	glDrawArrays(GL_TRIANGLES, 0, 3);
}

void GlDraw::yuv(const GLuint planes[3], GLuint target, int width, int height, Rect place) {
	gl.glFramebufferTexture2D(GL_DRAW_FBO_, GL_COLOR0_, GL_TEXTURE_2D, target, 0);
	GLint x = GLint(place.x * width + 0.5f), y = GLint(place.y * height + 0.5f);
	glViewport(x, y, GLint((place.x + place.w) * width + 0.5f) - x, GLint((place.y + place.h) * height + 0.5f) - y);
	gl.glUseProgram(yuv_program);
	const char *names[] = { "plane_y", "plane_cb", "plane_cr" };
	for (int i = 0; i < 3; i++) {
		gl.glUniform1i(gl.glGetUniformLocation(yuv_program, names[i]), i);
		gl.glActiveTexture(GL_TEXTURE0_ + i);
		glBindTexture(GL_TEXTURE_2D, planes[i]);
	}
	gl.glUniform4f(gl.glGetUniformLocation(yuv_program, "rect"), 0, 0, 1, 1);
	glDrawArrays(GL_TRIANGLES, 0, 3);
}

void GlDraw::end() {
	gl.glFramebufferTexture2D(GL_DRAW_FBO_, GL_COLOR0_, GL_TEXTURE_2D, 0, 0);
	for (int i = 0; i < 3; i++) {
		gl.glActiveTexture(GL_TEXTURE0_ + i);
		glBindTexture(GL_TEXTURE_2D, saved.texture[i]);
		gl.glBindSampler(i, saved.sampler[i]);
	}
	gl.glActiveTexture(saved.active);
	gl.glBindFramebuffer(GL_DRAW_FBO_, saved.draw_fbo);
	gl.glBindFramebuffer(GL_READ_FBO_, saved.read_fbo);
	gl.glBindVertexArray(saved.vao);
	gl.glUseProgram(saved.program);
	glViewport(saved.viewport[0], saved.viewport[1], saved.viewport[2], saved.viewport[3]);
	glColorMask(saved.mask[0], saved.mask[1], saved.mask[2], saved.mask[3]);
	auto restore = [](GLenum state, GLboolean on) { on ? glEnable(state) : glDisable(state); };
	restore(GL_BLEND, saved.blend);
	restore(GL_DEPTH_TEST, saved.depth);
	restore(GL_CULL_FACE, saved.cull);
	restore(GL_SCISSOR_TEST, saved.scissor);
	restore(GL_STENCIL_TEST, saved.stencil);
	restore(GL_SRGB_WRITE_, saved.srgb);
}

GlDraw::~GlDraw() {
	if (!tried || !wglGetCurrentContext())
		return;
	gl.glDeleteProgram(copy_program);
	gl.glDeleteProgram(yuv_program);
	gl.glDeleteVertexArrays(1, &vao);
	gl.glDeleteFramebuffers(1, &fbo);
	gl.glDeleteSamplers(1, &sampler);
}

} // namespace xrstream
