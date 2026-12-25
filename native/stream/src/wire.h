#pragma once
// UDP format of the local picture stream. Little endian, no padding.
#include <cstdint>

namespace xrstream {

constexpr uint32_t kMagic = 0x31565258; // "XRV1"
constexpr int kMaxRegions = 8;
constexpr int kPayload = 1300; // below the usual MTU of 1500 with room for VPN headers
constexpr int kMaxPackets = 4096;
constexpr int kMaxSide = 8192;

enum Kind : uint8_t { kHello = 1, kData = 2 };

#pragma pack(push, 1)
// Receiver to sender, several times per second: keeps the way through firewalls open and reports losses.
struct Hello {
	uint32_t magic = kMagic;
	uint8_t kind = kHello;
	uint64_t token = 0; // given to the receiver over the control connection
	uint32_t received = 0; // packets since the last hello
	uint32_t lost = 0;
};

// Sender to receiver, followed by one PyroWave packet.
struct Data {
	uint32_t magic = kMagic;
	uint8_t kind = kData;
	uint64_t token = 0;
	uint8_t region = 0;
	uint8_t chroma444 = 0;
	uint16_t index = 0, count = 0;
	uint32_t frame = 0;
	uint64_t captured_us = 0; // sender's clock
	uint16_t width = 0, height = 0; // of the coded picture
	uint16_t full_width = 0, full_height = 0; // of the whole picture that the regions make up
	uint16_t x = 0, y = 0, w = 0, h = 0; // place of the region in it, 0 to 65535
};
#pragma pack(pop)

} // namespace xrstream
