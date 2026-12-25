#include "stream_sender.h"

#include <godot_cpp/classes/rendering_server.hpp>
#include <godot_cpp/core/class_db.hpp>

#include <algorithm>
#include <cmath>

using namespace godot;
using namespace xrstream;

static constexpr uint64_t kSilentUs = 3000000;

StreamSender::StreamSender() {
	WSADATA data;
	WSAStartup(MAKEWORD(2, 2), &data);
}

StreamSender::~StreamSender() {
	close();
	WSACleanup();
}

StreamSender::Region::~Region() {
	if (encoder)
		pyrowave_encoder_destroy(encoder);
}

String StreamSender::open(int p_port) {
	close();
	gpu = std::make_unique<Gpu>();
	std::string wrong = gpu->open();
	if (wrong.empty() && (!gpu->make_fence(fence) || !gpu->import_gl(fence)))
		wrong = "a fence cannot be shared with OpenGL";
	socket_ = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
	sockaddr_in address = {};
	address.sin_family = AF_INET;
	address.sin_port = htons(u_short(p_port));
	if (wrong.empty() && bind(socket_, reinterpret_cast<sockaddr *>(&address), sizeof(address)))
		wrong = "UDP port " + std::to_string(p_port) + " is in use";
	if (!wrong.empty()) {
		close();
		return wrong.c_str();
	}
	int size = sizeof(address), buffer = 8 << 20;
	getsockname(socket_, reinterpret_cast<sockaddr *>(&address), &size);
	port = ntohs(address.sin_port);
	setsockopt(socket_, SOL_SOCKET, SO_SNDBUF, reinterpret_cast<char *>(&buffer), sizeof(buffer));
	DWORD timeout = 100;
	setsockopt(socket_, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<char *>(&timeout), sizeof(timeout));
	running = true;
	problem.clear();
	codec = std::thread(&StreamSender::run, this);
	network = std::thread(&StreamSender::listen, this);
	return "";
}

void StreamSender::close() {
	for (auto &region : regions)
		if (region)
			retire(std::move(region));
	running = false;
	wake.notify_all();
	if (codec.joinable())
		codec.join();
	if (network.joinable())
		network.join();
	if (socket_ != INVALID_SOCKET)
		closesocket(socket_);
	socket_ = INVALID_SOCKET;
	jobs.clear();
	if (gpu)
		Gpu::release_gl(fence);
	if (fence.vk)
		pyrowave_sync_object_destroy(fence.vk);
	fence = SharedFence();
	gpu.reset();
	port = 0;
	std::lock_guard lock(receivers_mutex);
	receivers.clear();
}

void StreamSender::allow(int64_t token) {
	std::lock_guard lock(receivers_mutex);
	receivers[uint64_t(token)];
}

void StreamSender::disallow(int64_t token) {
	std::lock_guard lock(receivers_mutex);
	receivers.erase(uint64_t(token));
}

// OpenGL objects go here on the render thread, the codec's objects with the last job on the codec thread.
void StreamSender::retire(std::shared_ptr<Region> region) {
	for (auto &slot : region->slots)
		Gpu::release_gl(slot);
	Job job;
	job.index = -1;
	job.region = std::move(region);
	std::lock_guard lock(mutex);
	jobs.push_back(std::move(job));
	wake.notify_one();
}

void StreamSender::set_region(int index, Rect2 source, Vector2i size, double fps, double megabits, bool chroma444) {
	ERR_FAIL_INDEX(index, kMaxRegions);
	if (!gpu)
		return;
	int width = std::clamp(size.x, 16, kMaxSide) & ~1, height = std::clamp(size.y, 16, kMaxSide) & ~1;
	auto &region = regions[index];
	if (!region || region->width != width || region->height != height || region->chroma444 != chroma444) {
		auto next = std::make_shared<Region>();
		next->width = width;
		next->height = height;
		next->chroma444 = chroma444;
		next->frame = region ? region->frame : 0;
		for (auto &slot : next->slots) {
			if (!gpu->make_texture(slot, width, height, DXGI_FORMAT_R8G8B8A8_UNORM, false) || !gpu->import_gl(slot)) {
				for (auto &made : next->slots)
					Gpu::release_gl(made);
				std::lock_guard lock(problem_mutex);
				problem = "a texture cannot be shared with OpenGL";
				return;
			}
		}
		if (region)
			retire(std::move(region));
		region = std::move(next);
	}
	region->source = source;
	region->fps = fps;
	region->megabits = megabits;
}

void StreamSender::remove_region(int index) {
	ERR_FAIL_INDEX(index, kMaxRegions);
	if (regions[index])
		retire(std::move(regions[index]));
}

void StreamSender::push(const Ref<Texture2D> &texture, const RID &source) {
	if (!running || texture.is_null())
		return;
	{
		std::lock_guard lock(receivers_mutex);
		uint64_t now = now_us();
		if (std::none_of(receivers.begin(), receivers.end(), [now](auto &r) { return r.second.heard_us + kSilentUs > now && r.second.heard_us; }))
			return;
	}
	GLuint from = GLuint(RenderingServer::get_singleton()->texture_get_native_handle(source.is_valid() ? source : texture->get_rid()));
	if (!from)
		return;
	uint64_t now = now_us();
	double seconds = now * 1e-6;
	bool drawing = false;
	std::vector<Job> made;
	std::vector<GLuint> textures;
	for (int i = 0; i < kMaxRegions; i++) {
		auto &region = regions[i];
		if (!region)
			continue;
		if (region->fps > 0) {
			// Half a frame early is nearer than a whole frame late.
			if (seconds + 0.002 < region->next)
				continue;
			region->next = std::max(region->next + 1 / region->fps, seconds);
		}
		int slot = 0;
		while (slot < kSlots && region->busy[slot])
			slot++;
		if (slot == kSlots) {
			skipped++;
			continue;
		}
		if (!drawing && !(drawing = draw.begin()))
			return;
		Rect2 s = region->source;
		draw.copy(from, { float(s.position.x), float(s.position.y), float(s.size.x), float(s.size.y) }, region->slots[slot].gl, region->width, region->height);
		region->busy[slot] = true;
		if (region->last_push)
			region->interval += (std::min((now - region->last_push) * 1e-6, 0.2) - region->interval) * 0.1;
		region->last_push = now;
		Job job;
		job.region = region;
		job.index = i;
		job.slot = slot;
		job.frame = ++region->frame;
		job.captured_us = now;
		job.source = s;
		job.full_width = texture->get_width();
		job.full_height = texture->get_height();
		job.bytes = size_t(std::clamp(region->megabits * 1e6 / 8 * region->interval, 4000.0, double(kPayload) * (kMaxPackets - 64)));
		made.push_back(job);
		textures.push_back(region->slots[slot].gl);
	}
	if (!drawing)
		return;
	draw.end();
	fence.value++;
	gpu->gl_signal(fence, fence.value, textures.data(), int(textures.size()));
	glFlush();
	std::lock_guard lock(mutex);
	for (auto &job : made) {
		job.fence = fence.value;
		jobs.push_back(std::move(job));
	}
	wake.notify_one();
}

void StreamSender::run() {
	SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
	std::string wrong = gpu->open_codec();
	if (wrong.empty() && !gpu->import_vk(fence))
		wrong = "a fence cannot be shared with Vulkan";
	if (!wrong.empty()) {
		std::lock_guard lock(problem_mutex);
		problem = wrong;
	}
	while (true) {
		Job job;
		{
			std::unique_lock lock(mutex);
			wake.wait(lock, [this] { return !jobs.empty() || !running; });
			if (jobs.empty())
				return;
			job = std::move(jobs.front());
			jobs.pop_front();
		}
		if (job.index < 0)
			continue; // the region's last reference goes with the job
		if (wrong.empty() && running)
			encode(job);
		job.region->busy[job.slot] = false;
	}
}

void StreamSender::encode(Job &job) {
	Region &region = *job.region;
	SharedTexture &slot = region.slots[job.slot];
	auto fail = [&](const char *what) {
		region.failed = true;
		std::lock_guard lock(problem_mutex);
		problem = what;
	};
	if (region.failed)
		return;
	uint64_t start = now_us();
	if (!region.encoder) {
		pyrowave_encoder_create_info info = {};
		info.device = gpu->codec();
		info.width = region.width;
		info.height = region.height;
		info.chroma = region.chroma444 ? PYROWAVE_CHROMA_SUBSAMPLING_444 : PYROWAVE_CHROMA_SUBSAMPLING_420;
		if (pyrowave_encoder_create(&info, &region.encoder) != PYROWAVE_SUCCESS)
			return fail("the encoder cannot be created");
	}
	if (!slot.vk && !gpu->import_vk(slot, false))
		return fail("a texture cannot be shared with Vulkan");

	pyrowave_scaled_encode_info picture = {};
	if (pyrowave_image_get_image_view(slot.vk, VK_IMAGE_ASPECT_COLOR_BIT, VK_IMAGE_USAGE_SAMPLED_BIT, &picture.view) != PYROWAVE_SUCCESS)
		return fail("a shared texture has the wrong format");
	picture.input_color_space = picture.output_color_space = VK_COLOR_SPACE_SRGB_NONLINEAR_KHR;
	picture.intermediate_plane_format = VK_FORMAT_R8_UNORM;
	picture.ycbcr_chroma_midpoint = 0.5f;
	picture.force_linear_filtering = true;
	pyrowave_gpu_external_reference image = { slot.vk, VK_QUEUE_FAMILY_EXTERNAL };
	pyrowave_gpu_sync_operation acquire = { &image, 1, { pyrowave_sync_object_get_semaphore(fence.vk), job.fence } };
	pyrowave_gpu_sync_operation release = { &image, 1, { VK_NULL_HANDLE, 0 } };
	pyrowave_rate_control rate = { job.bytes };
	if (pyrowave_encoder_encode_gpu_scaled(region.encoder, &acquire, &release, &picture, &rate) != PYROWAVE_SUCCESS)
		return fail("a frame cannot be encoded");
	size_t count = 0;
	if (pyrowave_encoder_compute_num_packets(region.encoder, kPayload, &count) != PYROWAVE_SUCCESS || !count || count > kMaxPackets)
		return;
	packets.resize(count);
	bitstream.resize(count * kPayload);
	if (pyrowave_encoder_packetize(region.encoder, packets.data(), kPayload, &count, bitstream.data(), bitstream.size()) != PYROWAVE_SUCCESS)
		return;
	uint64_t took = now_us() - start;
	encode_us = encode_us ? (encode_us * 15 + took) / 16 : took;

	std::vector<std::pair<uint64_t, sockaddr_in>> targets;
	{
		std::lock_guard lock(receivers_mutex);
		uint64_t now = now_us();
		for (auto &[token, receiver] : receivers)
			if (receiver.heard_us && receiver.heard_us + kSilentUs > now)
				targets.emplace_back(token, receiver.address);
	}
	auto part = [](double v) { return uint16_t(std::clamp(v, 0.0, 1.0) * 65535 + 0.5); };
	Data header;
	header.region = uint8_t(job.index);
	header.chroma444 = region.chroma444;
	header.count = uint16_t(count);
	header.frame = job.frame;
	header.captured_us = job.captured_us;
	header.width = uint16_t(region.width);
	header.height = uint16_t(region.height);
	header.full_width = uint16_t(job.full_width);
	header.full_height = uint16_t(job.full_height);
	header.x = part(job.source.position.x);
	header.y = part(job.source.position.y);
	header.w = part(job.source.size.x);
	header.h = part(job.source.size.y);
	for (auto &[token, address] : targets) {
		header.token = token;
		for (size_t i = 0; i < count; i++) {
			header.index = uint16_t(i);
			WSABUF parts[2] = { { sizeof(header), reinterpret_cast<char *>(&header) },
				{ ULONG(packets[i].size), reinterpret_cast<char *>(bitstream.data() + packets[i].offset) } };
			DWORD sent = 0;
			WSASendTo(socket_, parts, 2, &sent, 0, reinterpret_cast<sockaddr *>(&address), sizeof(address), nullptr, nullptr);
			bytes += sent;
		}
	}
	frames++;
}

void StreamSender::listen() {
	while (running) {
		Hello hello;
		sockaddr_in from = {};
		int size = sizeof(from);
		int length = recvfrom(socket_, reinterpret_cast<char *>(&hello), sizeof(hello), 0, reinterpret_cast<sockaddr *>(&from), &size);
		if (length != sizeof(hello) || hello.magic != kMagic || hello.kind != kHello)
			continue;
		std::lock_guard lock(receivers_mutex);
		auto found = receivers.find(hello.token);
		if (found == receivers.end())
			continue;
		found->second.address = from;
		found->second.heard_us = now_us();
		reported_received += hello.received;
		reported_lost += hello.lost;
	}
}

Dictionary StreamSender::get_stats() {
	Dictionary stats;
	stats["frames"] = int64_t(frames);
	stats["bytes"] = int64_t(bytes);
	stats["skipped"] = int64_t(skipped);
	stats["encode_us"] = int64_t(encode_us);
	stats["received"] = int64_t(reported_received);
	stats["lost"] = int64_t(reported_lost);
	std::lock_guard lock(problem_mutex);
	stats["problem"] = problem.c_str();
	return stats;
}

void StreamSender::_bind_methods() {
	ClassDB::bind_method(D_METHOD("open", "port"), &StreamSender::open);
	ClassDB::bind_method(D_METHOD("close"), &StreamSender::close);
	ClassDB::bind_method(D_METHOD("get_port"), &StreamSender::get_port);
	ClassDB::bind_method(D_METHOD("allow", "token"), &StreamSender::allow);
	ClassDB::bind_method(D_METHOD("disallow", "token"), &StreamSender::disallow);
	ClassDB::bind_method(D_METHOD("set_region", "index", "source", "size", "fps", "megabits", "chroma444"), &StreamSender::set_region);
	ClassDB::bind_method(D_METHOD("remove_region", "index"), &StreamSender::remove_region);
	ClassDB::bind_method(D_METHOD("push", "texture", "source"), &StreamSender::push, DEFVAL(RID()));
	ClassDB::bind_method(D_METHOD("get_stats"), &StreamSender::get_stats);
}
