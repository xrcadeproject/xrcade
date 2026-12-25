// The contacts of one moment for one window, and what the game's thread has fetched of them.
#pragma once
#include "touch_block.h"

#include <memory>
#include <vector>

namespace xth {

extern Block *g_block;

enum class Change { Down, Move, Up };

struct Contact {
	uint32_t id;
	POINT screen, client;
	LONG size;
	Change change;
	bool primary;
};

struct Frame {
	uint32_t id = 0;
	HWND window = nullptr;
	Way way = Way::Pointer;
	std::vector<Contact> contacts;
	POINT desktop = {}; // top left corner of the virtual screen
	DWORD time = 0;
	uint64_t counter = 0;
	bool started = false; // the game has fetched its first message
	bool skipped = false; // the game asked for the rest to be left out
};
using FramePtr = std::shared_ptr<Frame>;

// A pointer as the game's thread sees it now.
struct Seen {
	FramePtr frame;
	size_t index = 0;
};

// Sends the frame, or puts its positions into one of the same contacts that was not fetched yet, when both only have moves.
void send(const FramePtr &frame);
// Frames sent but not fetched. Bounds the backlog of a game that hangs.
int frames_waiting();
void forget_closed_windows();

// Around the GetMessage and PeekMessage calls of the game.
void game_fetches(bool fetching);
void game_fetched(MSG *message, bool removed);

bool find_pointer(uint32_t id, Seen *out);
void skip_frame(uint32_t pointer_id);
// Contacts behind an HTOUCHINPUT of ours; false when it is not ours or was closed.
bool is_touch_handle(HTOUCHINPUT handle);
bool read_touch(HTOUCHINPUT handle, UINT capacity, FramePtr *frame);
bool close_touch(HTOUCHINPUT handle);
// Most contacts the game takes in one WM_TOUCH.
size_t touch_batch();

// Serialises everything above with the changes send() makes to frames.
class Lock {
public:
	Lock();
	~Lock();
};

uint32_t install_answers(); // answers.cpp
void start_worker(); // worker.cpp

} // namespace xth
