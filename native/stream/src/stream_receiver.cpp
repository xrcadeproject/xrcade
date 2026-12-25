#include "stream_receiver.h"

#include <godot_cpp/classes/image.hpp>
#include <godot_cpp/classes/rendering_server.hpp>
#include <godot_cpp/core/class_db.hpp>

#include <algorithm>

using namespace godot;
using namespace xrstream;

/// A frame that lost packets is shown when at least this share has arrived. The rest only gets blurred.
static constexpr float kEnough = 0.9f;

static RID black_texture(int width, int height) {
	return RenderingServer::get_singleton()->texture_2d_create(Image::create_empty(width, height, false, Image::FORMAT_RGBA8));
}

StreamTexture::StreamTexture() {
	rid = black_texture(16, 16);
}

// Godot makes and owns the texture, only its content is drawn here.
unsigned StreamTexture::resize(int p_width, int p_height) {
	auto *server = RenderingServer::get_singleton();
	server->texture_replace(rid, black_texture(p_width, p_height));
	width = p_width;
	height = p_height;
	return unsigned(server->texture_get_native_handle(rid));
}

StreamTexture::~StreamTexture() {
	if (auto *server = RenderingServer::get_singleton())
		server->free_rid(rid);
}

StreamReceiver::StreamReceiver() {
	WSADATA data;
	WSAStartup(MAKEWORD(2, 2), &data);
	texture.instantiate();
}

StreamReceiver::~StreamReceiver() {
	close();
	WSACleanup();
}

StreamReceiver::Pictures::~Pictures() {
	if (decoder)
		pyrowave_decoder_destroy(decoder);
}

void StreamReceiver::fail(const char *what) {
	std::lock_guard lock(problem_mutex);
	problem = what;
}

String StreamReceiver::open(const String &address, int port, int64_t p_token) {
	close();
	host = {};
	host.sin_family = AF_INET;
	host.sin_port = htons(u_short(port));
	if (inet_pton(AF_INET, address.utf8().get_data(), &host.sin_addr) != 1)
		return "'" + address + "' is not an IPv4 address";
	gpu = std::make_unique<Gpu>();
	std::string wrong = gpu->open();
	if (wrong.empty() && !(gpu->make_fence(decoded) && gpu->make_fence(drawn) && gpu->import_gl(decoded) && gpu->import_gl(drawn)))
		wrong = "a fence cannot be shared with OpenGL";
	if (!wrong.empty()) {
		close();
		return wrong.c_str();
	}
	token = uint64_t(p_token);
	socket_ = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
	int buffer = 16 << 20;
	DWORD timeout = 20;
	setsockopt(socket_, SOL_SOCKET, SO_RCVBUF, reinterpret_cast<char *>(&buffer), sizeof(buffer));
	setsockopt(socket_, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<char *>(&timeout), sizeof(timeout));
	problem.clear();
	running = true;
	network = std::thread(&StreamReceiver::run, this);
	return "";
}

void StreamReceiver::close() {
	running = false;
	if (network.joinable())
		network.join();
	if (socket_ != INVALID_SOCKET)
		closesocket(socket_);
	socket_ = INVALID_SOCKET;
	for (int i = 0; i < kMaxRegions; i++) {
		if (regions[i].pictures)
			retired.push_back(std::move(regions[i].pictures));
		if (shown[i].pictures)
			retired.push_back(std::move(shown[i].pictures));
		regions[i] = Region();
		shown[i] = {};
	}
	for (auto &pictures : retired)
		for (auto &slot : pictures->slots)
			for (auto &plane : slot.planes)
				Gpu::release_gl(plane);
	retired.clear();
	dead.clear();
	for (auto *fence : { &decoded, &drawn }) {
		if (gpu)
			Gpu::release_gl(*fence);
		if (fence->vk)
			pyrowave_sync_object_destroy(fence->vk);
		*fence = SharedFence();
	}
	if (composite)
		texture->resize(16, 16);
	composite = 0;
	full_width = full_height = 0;
	gpu.reset();
}

// ---- network thread ----------------------------------------------------------

void StreamReceiver::run() {
	SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
	std::string wrong = gpu->open_codec();
	if (wrong.empty() && !(gpu->import_vk(decoded) && gpu->import_vk(drawn)))
		wrong = "a fence cannot be shared with Vulkan";
	if (!wrong.empty())
		return fail(wrong.c_str());
	std::vector<uint8_t> packet(2048);
	uint64_t next_hello = 0, told_received = 0, told_lost = 0;
	while (running) {
		uint64_t now = now_us();
		if (now >= next_hello) {
			Hello hello;
			hello.token = token;
			hello.received = uint32_t(received - told_received);
			hello.lost = uint32_t(lost - told_lost);
			told_received = received;
			told_lost = lost;
			sendto(socket_, reinterpret_cast<char *>(&hello), sizeof(hello), 0, reinterpret_cast<sockaddr *>(&host), sizeof(host));
			next_hello = now + 200000;
		}
		{
			std::vector<std::shared_ptr<Pictures>> gone;
			std::lock_guard lock(mutex);
			gone.swap(dead);
		}
		sockaddr_in from = {};
		int size = sizeof(from);
		int length = recvfrom(socket_, reinterpret_cast<char *>(packet.data()), int(packet.size()), 0, reinterpret_cast<sockaddr *>(&from), &size);
		if (length <= int(sizeof(Data)) || from.sin_addr.s_addr != host.sin_addr.s_addr || from.sin_port != host.sin_port)
			continue;
		Data header;
		memcpy(&header, packet.data(), sizeof(header));
		if (header.magic != kMagic || header.kind != kData || header.token != token)
			continue;
		bytes += length;
		received++;
		take(header, packet.data() + sizeof(header), length - int(sizeof(header)));
	}
}

void StreamReceiver::take(const Data &header, const uint8_t *data, int size) {
	if (header.region >= kMaxRegions || !header.count || header.count > kMaxPackets || header.index >= header.count || header.width < 16
			|| header.height < 16 || header.width > kMaxSide || header.height > kMaxSide || (header.width | header.height) & 1
			|| !header.full_width || !header.full_height || header.full_width > kMaxSide || header.full_height > kMaxSide)
		return;
	Region &region = regions[header.region];
	int32_t ahead = int32_t(header.frame - region.header.frame);
	if (region.any && ahead < 0 && ahead > -1000)
		return; // late
	if (!region.any || ahead != 0) {
		if (region.any && !region.done) {
			lost += region.header.count - region.arrived;
			if (region.arrived >= region.header.count * kEnough) {
				partial++;
				decode(region);
			} else {
				dropped++;
			}
		}
		region.any = true;
		region.done = false;
		region.arrived = 0;
		region.header = header;
		region.packets.resize(header.count);
		for (auto &old : region.packets)
			old.clear();
	}
	if (region.done || header.count != region.header.count || !region.packets[header.index].empty())
		return;
	region.packets[header.index].assign(data, data + size);
	if (++region.arrived == region.header.count) {
		region.done = true;
		decode(region);
	}
}

void StreamReceiver::decode(Region &region) {
	const Data &header = region.header;
	uint64_t start = now_us();
	auto &pictures = region.pictures;
	if (!pictures || pictures->width != header.width || pictures->height != header.height || pictures->chroma444 != bool(header.chroma444)) {
		auto next = std::make_shared<Pictures>();
		next->width = header.width;
		next->height = header.height;
		next->chroma444 = header.chroma444;
		int cw = header.chroma444 ? header.width : header.width / 2, ch = header.chroma444 ? header.height : header.height / 2;
		for (auto &slot : next->slots)
			for (int p = 0; p < 3 && !next->failed; p++)
				next->failed = !gpu->make_texture(slot.planes[p], p ? cw : header.width, p ? ch : header.height, DXGI_FORMAT_R8_UNORM, true)
						|| !gpu->import_vk(slot.planes[p], true);
		pyrowave_decoder_create_info info = {};
		info.device = gpu->codec();
		info.width = header.width;
		info.height = header.height;
		info.chroma = header.chroma444 ? PYROWAVE_CHROMA_SUBSAMPLING_444 : PYROWAVE_CHROMA_SUBSAMPLING_420;
		next->failed = next->failed || pyrowave_decoder_create(&info, &next->decoder) != PYROWAVE_SUCCESS;
		if (next->failed)
			fail("the decoder cannot be created");
		pictures = std::move(next); // the old one is still held by `shown` until the new one is drawn
	}
	if (pictures->failed)
		return;
	Slot *slot = nullptr;
	{
		std::lock_guard lock(mutex);
		for (auto &candidate : pictures->slots)
			if (candidate.state == kFree)
				slot = &candidate;
		// Nothing free: the newest picture that was not drawn yet is replaced.
		for (auto &candidate : pictures->slots)
			if (!slot && candidate.state == kDecoded)
				slot = &candidate;
		if (!slot)
			return;
		slot->state = kShown; // out of reach for the render thread
	}
	pyrowave_decoder_clear(pictures->decoder);
	for (auto &data : region.packets)
		if (!data.empty() && pyrowave_decoder_push_packet(pictures->decoder, data.data(), data.size()) != PYROWAVE_SUCCESS)
			dropped++;
	pyrowave_gpu_external_reference from[3], to[3];
	pyrowave_gpu_buffers buffers = {};
	bool ok = true;
	for (int p = 0; p < 3; p++) {
		from[p] = { slot->planes[p].vk, VK_QUEUE_FAMILY_IGNORED };
		to[p] = { slot->planes[p].vk, VK_QUEUE_FAMILY_EXTERNAL };
		ok = ok && pyrowave_image_get_image_view(slot->planes[p].vk, VK_IMAGE_ASPECT_COLOR_BIT, VK_IMAGE_USAGE_STORAGE_BIT, &buffers.planes[p]) == PYROWAVE_SUCCESS;
	}
	uint64_t value = decoded.value + 1;
	pyrowave_gpu_sync_operation acquire = { from, 3, { slot->drawn ? pyrowave_sync_object_get_semaphore(drawn.vk) : VK_NULL_HANDLE, slot->drawn } };
	pyrowave_gpu_sync_operation release = { to, 3, { pyrowave_sync_object_get_semaphore(decoded.vk), value } };
	ok = ok && pyrowave_decoder_decode_gpu_buffer(pictures->decoder, &acquire, &release, &buffers) == PYROWAVE_SUCCESS;
	if (!ok) {
		fail("a frame cannot be decoded");
		std::lock_guard lock(mutex);
		slot->state = kFree;
		return;
	}
	decoded.value = value;
	uint64_t took = now_us() - start;
	decode_us = decode_us ? (decode_us * 15 + took) / 16 : took;
	std::lock_guard lock(mutex);
	slot->state = kDecoded;
	slot->decoded = value;
	slot->captured_us = header.captured_us;
	slot->frame = header.frame;
	auto &target = shown[header.region];
	if (target.pictures != pictures) {
		if (target.pictures)
			retired.push_back(std::move(target.pictures));
		target.pictures = pictures;
	}
	target.header = header;
}

// ---- render thread -------------------------------------------------------------

bool StreamReceiver::update() {
	if (!running)
		return false;
	std::lock_guard lock(mutex);
	for (auto &pictures : retired) {
		for (auto &slot : pictures->slots)
			for (auto &plane : slot.planes)
				Gpu::release_gl(plane);
		dead.push_back(std::move(pictures));
	}
	retired.clear();

	bool drawing = false;
	uint64_t oldest = 0;
	for (int i = 0; i < kMaxRegions; i++) {
		auto &region = shown[i];
		if (!region.pictures || region.pictures->failed)
			continue;
		Slot *newest = nullptr;
		for (auto &slot : region.pictures->slots) {
			if (slot.state != kDecoded)
				continue;
			if (newest && int32_t(slot.frame - newest->frame) < 0) {
				slot.state = kFree;
				continue;
			}
			if (newest)
				newest->state = kFree;
			newest = &slot;
		}
		if (!newest)
			continue;
		if (!region.pictures->imported) {
			region.pictures->imported = true;
			for (auto &slot : region.pictures->slots)
				for (auto &plane : slot.planes)
					if (!gpu->import_gl(plane)) {
						region.pictures->failed = true;
						fail("a texture cannot be shared with OpenGL");
					}
			if (region.pictures->failed)
				continue;
		}
		const Data &header = region.header;
		if (header.full_width != full_width || header.full_height != full_height) {
			if (drawing)
				draw.end();
			drawing = false;
			full_width = header.full_width;
			full_height = header.full_height;
			composite = texture->resize(full_width, full_height);
		}
		if (!drawing && !(drawing = draw.begin())) {
			fail("the picture cannot be drawn");
			return false;
		}
		GLuint planes[3];
		for (int p = 0; p < 3; p++)
			planes[p] = newest->planes[p].gl;
		gpu->gl_wait(decoded, newest->decoded, planes, 3);
		draw.yuv(planes, composite, full_width, full_height, { header.x / 65535.f, header.y / 65535.f, header.w / 65535.f, header.h / 65535.f });
		newest->drawn = ++drawn.value;
		gpu->gl_signal(drawn, newest->drawn, planes, 3);
		newest->state = kFree;
		region_frames[i]++;
		if (!oldest)
			oldest = newest->captured_us;
	}
	if (!drawing)
		return false;
	draw.end();
	glFlush();
	frames++;
	if (oldest) {
		int64_t age = int64_t(now_us() - oldest); // only meaningful when both run on one PC
		if (age >= 0)
			age_us = age_us ? (age_us * 15 + uint64_t(age)) / 16 : uint64_t(age);
	}
	return true;
}

Dictionary StreamReceiver::get_stats() {
	Dictionary stats;
	stats["frames"] = int64_t(frames);
	stats["bytes"] = int64_t(bytes);
	stats["received"] = int64_t(received);
	stats["lost"] = int64_t(lost);
	stats["partial"] = int64_t(partial);
	stats["dropped"] = int64_t(dropped);
	stats["decode_us"] = int64_t(decode_us);
	stats["age_us"] = int64_t(age_us);
	PackedInt64Array each;
	for (auto &count : region_frames)
		each.push_back(int64_t(count));
	stats["region_frames"] = each;
	std::lock_guard lock(problem_mutex);
	stats["problem"] = problem.c_str();
	return stats;
}

void StreamReceiver::_bind_methods() {
	ClassDB::bind_method(D_METHOD("open", "address", "port", "token"), &StreamReceiver::open);
	ClassDB::bind_method(D_METHOD("close"), &StreamReceiver::close);
	ClassDB::bind_method(D_METHOD("update"), &StreamReceiver::update);
	ClassDB::bind_method(D_METHOD("get_texture"), &StreamReceiver::get_texture);
	ClassDB::bind_method(D_METHOD("get_frame_size"), &StreamReceiver::get_frame_size);
	ClassDB::bind_method(D_METHOD("get_stats"), &StreamReceiver::get_stats);
}
