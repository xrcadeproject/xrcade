// Opens files the way a game does. Commands on stdin:
//   w <path>   CreateFileW        a <path>   CreateFileA
//   m <path>   open a file that does not exist; the last error must be 2
//   b <count> <path>   opens the file <count> times and prints the time per open
//   load, unload   the LED driver, the way a game does; its function is looked up once per load
//   loadopen <board>   the same, then calls OpenLeds at once with no delay, printing its result
//   open <board>   calls OpenLeds and prints its result
//   calls, opencalls   how often the driver's SetLeds and OpenLeds ran
//   replaced   how often the replacement SetLeds and OpenLeds ran
//   replace    from now on GetProcAddress gives this program another SetLeds and OpenLeds, as some loaders do
//   led <n>    sends one LED frame that starts with byte n, prints the result and what arrived
//   leds <count>   sends that many frames of one byte each as fast as possible, prints the time per call
//   bad <n>    calls the function with a null and an unreadable buffer
//   lamps <command> <8 bytes>   calls the function that takes a command byte, with garbage in the unused
//              part of that register; prints whether call and result were passed on
//   nulllamps <command>   the same with a null buffer
//   wload      the DLL with the functions to watch
//   one <v>, unsigned <a> <b> <c> <d>, signed <a> <b> <c> <d>   one call, small arguments with garbage above them
//   lamp <id> <first>   64 bytes that start with <first>
//   say, long, edge, nulls, badptr   texts: plain, too long, ending at the last readable byte, null, unreadable
//   spam <threads> <count>   unsigned(thread, i, ~i, thread << 32 | i) from several threads at once
//   q          quit
// Answers every command with one line on stdout.
#include <windows.h>

#include <cstdint>
#include <cstring>
#include <iostream>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

static std::wstring wide(const std::string &s) {
	return std::wstring(s.begin(), s.end());
}

static HANDLE open_w(const std::string &path) {
	return CreateFileW(wide(path).c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
}

struct Frame {
	uint32_t count = 480;
	uint8_t leds[480 * 4];
};
using SetLeds = int (*)(int, const Frame *);
using OpenLeds = int (*)(int);

static HMODULE driver = nullptr;
static SetLeds set_leds = nullptr;
static OpenLeds open_leds = nullptr;
static int replaced_calls = 0;
static int replaced_open_calls = 0;
static decltype(&::GetProcAddress) real_get_proc_address = nullptr;

__declspec(noinline) static int replaced_set_leds(int board, const Frame *frame) {
	replaced_calls += frame ? 1 : 0;
	return board + 100;
}

__declspec(noinline) static int replaced_open_leds(int board) {
	replaced_open_calls++;
	return board < 0 ? 0 : 1;
}

static FARPROC WINAPI replaced_get_proc_address(HMODULE module, LPCSTR name) {
	if ((uintptr_t)name > 0xFFFF) {
		if (!strcmp(name, "SetLeds")) return (FARPROC)&replaced_set_leds;
		if (!strcmp(name, "OpenLeds")) return (FARPROC)&replaced_open_leds;
	}
	return real_get_proc_address(module, name);
}

// Points this program's import of GetProcAddress at the replacement.
static bool replace_import() {
	auto *base = (uint8_t *)GetModuleHandleW(nullptr);
	auto *nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
	const auto &table = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IAT];
	auto *slots = (void **)(base + table.VirtualAddress);
	void *wanted = (void *)GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "GetProcAddress");
	for (size_t i = 0; i < table.Size / sizeof(void *); ++i) {
		if (slots[i] != wanted) continue;
		DWORD old;
		if (!VirtualProtect(&slots[i], sizeof(void *), PAGE_READWRITE, &old)) return false;
		real_get_proc_address = (decltype(&::GetProcAddress))wanted;
		slots[i] = (void *)&replaced_get_proc_address;
		VirtualProtect(&slots[i], sizeof(void *), old, &old);
		return true;
	}
	return false;
}

static HMODULE watched = nullptr;

static uint64_t mix(uint64_t sum, uint64_t value) {
	return (sum ^ value) * 1099511628211ull;
}

// Wider arguments than the functions have, to decide about every bit of the registers.
using Wide = uint64_t (*)(uint64_t, uint64_t, uint64_t, uint64_t);
static Wide watched_function(const char *name) {
	return (Wide)GetProcAddress(watched, name);
}
static uint64_t garbage(uint64_t value, int bits) {
	return bits == 64 ? value : (value & ((1ull << bits) - 1)) | (0xA5A5A5A5A5A5A5A5ull << bits);
}

static bool call_unsigned(uint64_t a, uint64_t b, uint64_t c, uint64_t d) {
	static const Wide function = watched_function("Unsigned");
	uint64_t expected = mix(mix(mix(mix(2, (uint8_t)a), (uint16_t)b), (uint32_t)c), d);
	return function(garbage(a, 8), garbage(b, 16), garbage(c, 32), d) == expected;
}

static uint64_t say(const char *text, const wchar_t *wide, uint64_t tag) {
	uint64_t result = watched_function("Say")((uint64_t)text, (uint64_t)wide, tag, 0);
	return result == mix(mix(mix(5, (uint64_t)text), (uint64_t)wide), tag);
}

// A page that can be read with one that cannot behind it.
static uint8_t *edge_of_memory() {
	static uint8_t *pages = nullptr;
	if (!pages) {
		pages = (uint8_t *)VirtualAlloc(nullptr, 8192, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
		DWORD old;
		VirtualProtect(pages + 4096, 4096, PAGE_NOACCESS, &old);
	}
	return pages + 4096;
}

static std::string watch_command(const std::string &command, const std::string &rest) {
	std::istringstream in(rest);
	long long a = 0, b = 0, c = 0, d = 0;
	in >> a >> b >> c >> d;
	bool ok = true;
	if (command == "wload") {
		watched = LoadLibraryW(L"watch_test_driver.dll");
		return watched ? "ok" : "no library";
	} else if (command == "one") {
		ok = watched_function("One")(garbage(a, 32), 0, 0, 0) == mix(1, (uint32_t)a);
	} else if (command == "unsigned") {
		ok = call_unsigned(a, b, c, d);
	} else if (command == "signed") {
		uint64_t expected = mix(mix(mix(mix(3, (int8_t)a), (int16_t)b), (int32_t)c), (uint64_t)d);
		ok = watched_function("Signed")(garbage(a, 8), garbage(b, 16), garbage(c, 32), d) == expected;
	} else if (command == "lamp") {
		uint8_t data[64];
		uint64_t expected = mix(4, (uint8_t)a);
		for (int i = 0; i < 64; ++i) expected = mix(expected, data[i] = (uint8_t)(b + i));
		ok = watched_function("Lamp")(garbage(a, 8), (uint64_t)data, 64, 0) == expected;
	} else if (command == "say") {
		ok = say("h\xC3\xA9llo", L"w\u00EFde \u2603", 1) != 0;
	} else if (command == "long") {
		std::string text(300, 'a');
		std::wstring wide_text(300, L'b');
		ok = say(text.c_str(), wide_text.c_str(), 2) != 0;
	} else if (command == "edge") {
		// Terminated in the last readable bytes: nothing behind may be read.
		uint8_t *end = edge_of_memory();
		memcpy(end - 4, "end", 4);
		memcpy(end - 16, L"end", 8);
		ok = say((const char *)(end - 4), (const wchar_t *)(end - 16), 3) != 0;
	} else if (command == "nulls") {
		ok = say(nullptr, nullptr, 4) != 0 && watched_function("Lamp")(9, 0, 0, 0) == mix(4, 9);
	} else if (command == "badptr") {
		uint8_t *end = edge_of_memory();
		memset(end - 32, 'x', 32); // no terminating zero
		ok = say((const char *)(end - 32), (const wchar_t *)0x10000, 5) != 0
				&& watched_function("Lamp")(8, (uint64_t)(end - 32), 0, 0) == mix(4, 8); // 64 bytes, 32 readable
	} else if (command == "spam") {
		std::vector<std::thread> threads;
		volatile LONG wrong = 0;
		for (long long t = 0; t < a; ++t) {
			threads.emplace_back([t, b, &wrong] {
				for (long long i = 0; i < b; ++i)
					if (!call_unsigned(t, i, ~i, (uint64_t)t << 32 | (uint64_t)i)) InterlockedIncrement(&wrong);
			});
		}
		for (auto &thread : threads) thread.join();
		ok = !wrong;
	} else {
		return "?";
	}
	return ok ? "ok" : "lost";
}

template <typename Function>
static Function driver_function(const char *name) {
	return (Function)GetProcAddress(driver, name);
}

static void fill(Frame &frame, int first) {
	for (int i = 0; i < 480 * 4; ++i) frame.leds[i] = (uint8_t)(first + i * 7);
}

int main() {
	static Frame frame;
	std::cout << "ready" << std::endl;
	std::string line;
	while (std::getline(std::cin, line) && line != "q") {
		std::istringstream in(line);
		std::string command, path;
		int count = 1;
		in >> command;
		if (command == "b") in >> count;
		std::getline(in >> std::ws, path);
		if (command == "w" || command == "a" || command == "m") {
			HANDLE h = command == "a"
					? CreateFileA(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr)
					: open_w(path);
			DWORD error = GetLastError();
			if (h == INVALID_HANDLE_VALUE) {
				std::cout << "error " << error << std::endl;
			} else {
				CloseHandle(h);
				std::cout << "ok" << std::endl;
			}
		} else if (command == "b") {
			LARGE_INTEGER f, t0, t1;
			QueryPerformanceFrequency(&f);
			QueryPerformanceCounter(&t0);
			for (int i = 0; i < count; ++i) CloseHandle(open_w(path));
			QueryPerformanceCounter(&t1);
			std::cout << (t1.QuadPart - t0.QuadPart) * 1e6 / f.QuadPart / count << " us per open" << std::endl;
		} else if (command == "load") {
			driver = LoadLibraryW(L"led_test_driver.dll");
			set_leds = driver_function<SetLeds>("SetLeds");
			open_leds = driver_function<OpenLeds>("OpenLeds");
			std::cout << (set_leds ? "ok" : "no function") << std::endl;
		} else if (command == "loadopen") {
			int board = atoi(path.c_str());
			driver = LoadLibraryW(L"led_test_driver.dll");
			set_leds = driver_function<SetLeds>("SetLeds");
			open_leds = driver_function<OpenLeds>("OpenLeds");
			int result = open_leds ? open_leds(board) : -9999;
			std::cout << result << std::endl;
		} else if (command == "open") {
			int board = atoi(path.c_str());
			std::cout << (open_leds ? open_leds(board) : -9999) << std::endl;
		} else if (command == "calls") {
			auto fn = driver_function<int (*)()>("Calls");
			std::cout << (fn ? fn() : -1) << std::endl;
		} else if (command == "opencalls") {
			auto fn = driver_function<int (*)()>("OpenCalls");
			std::cout << (fn ? fn() : -1) << std::endl;
		} else if (command == "replaced") {
			std::cout << replaced_calls << " " << replaced_open_calls << std::endl;
		} else if (command == "unload") {
			set_leds = nullptr;
			open_leds = nullptr;
			std::cout << (FreeLibrary(driver) ? "ok" : "failed") << std::endl;
		} else if (command == "replace") {
			std::cout << (replace_import() ? "ok" : "failed") << std::endl;
		} else if (command == "led") {
			fill(frame, atoi(path.c_str()));
			int result = set_leds(0, &frame), failed = set_leds(-1, &frame);
			uint32_t sum = frame.count;
			for (uint8_t b : frame.leds) sum = sum * 31 + b;
			bool arrived = driver_function<uint32_t (*)()>("Sum")() == sum;
			std::cout << result << " " << failed << " " << (arrived ? "arrived" : "lost") << " " << replaced_calls << std::endl;
		} else if (command == "leds") {
			int calls = atoi(path.c_str());
			LARGE_INTEGER f, t0, t1;
			QueryPerformanceFrequency(&f);
			LONG64 spent = 0;
			for (int i = 0; i < calls; ++i) {
				memset(frame.leds, i, sizeof frame.leds);
				QueryPerformanceCounter(&t0);
				set_leds(0, &frame);
				QueryPerformanceCounter(&t1);
				spent += t1.QuadPart - t0.QuadPart;
			}
			std::cout << spent * 1e6 / f.QuadPart / calls << std::endl;
		} else if (command == "lamps" || command == "nulllamps") {
			// Wider arguments than the function has, to decide about every bit of the registers.
			using SetLamps = void *(*)(void *, uint64_t, const uint8_t *, uint64_t);
			std::istringstream values(path);
			int lamp_command = 0, value;
			uint8_t data[8] = {};
			values >> lamp_command;
			for (int i = 0; i < 8 && values >> value; ++i) data[i] = (uint8_t)value;
			uint32_t sum = (uint8_t)lamp_command;
			bool null = command == "nulllamps";
			for (int i = 0; i < 8 && !null; ++i) sum = sum * 31 + data[i];
			void *result = driver_function<SetLamps>("SetLamps")(&frame, 0xDEADBEEFCAFE1200u | (uint8_t)lamp_command,
					null ? nullptr : data, 0x5A5A5A5A00000008u);
			bool arrived = driver_function<uint32_t (*)()>("Lamps")() == sum;
			std::cout << (result == &frame && arrived ? "arrived" : "lost") << std::endl;
		} else if (command == "bad") {
			auto call = (int (*)(int, const void *))set_leds;
			// The replacement never reads the buffer, so only the hook touches the bad address.
			std::cout << call(0, nullptr) << " " << call(0, (const void *)0x10000) << std::endl;
		} else {
			std::cout << watch_command(command, path) << std::endl;
		}
	}
	return 0;
}
