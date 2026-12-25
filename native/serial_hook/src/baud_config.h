// The experimental baud override of one port, as XRCade publishes it: a small shared memory block
// that XRCade creates while it serves the port ("-baud") or while an override for a real port is
// configured ("-realbaud"). Reading it is one memory load, so XRCade can change it at any time.
#pragma once

#include "common.h"

namespace xsh {

class BaudConfig {
public:
	~BaudConfig() { close(); }
	// (Re)opens the block by name; false (and value 0) when XRCade published none.
	bool open(const std::wstring &name);
	void close();
	// Baud rate, 0 = no override.
	DWORD value() const { return view_ ? view_->baud : 0; }

private:
	struct Shared {
		DWORD magic; // kMagic
		volatile DWORD baud;
	};
	static constexpr DWORD kMagic = 0x31425358; // "XSB1"
	const Shared *view_ = nullptr;
};

} // namespace xsh
