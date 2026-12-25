// Reads the I/O board the way games do. Commands on stdin:
//   emulate            a foreign emulation takes over the imports of this program (io_test_emulator.dll)
//   theirs <buttons> <coins>   what the emulation reports; buttons: player 2 in the upper 16 bits, hex
//   nameless           the emulation no longer tells the product name of its board
//   open               looks for the board among the USB input devices and opens it
//   how <way>          event, poll, result, resultevent or sync: how the reads after this wait
//   dynamic            the reads after this use a ReadFile from GetProcAddress
//   read               one report: buttons 1 and 2, coins 1 and 2, analog, spinners, status, all hex
//   hidread            the same with HidD_GetInputReport
//   write <command> <bytes...>, hidwrite ...   one output report (hex); prints whether it arrived
//   ids                product string and vendor/product number
//   file <path>        reads a file that looks like reports, plain and overlapped
//   pipe               the same through a pipe
//   stress <ms> <theirs> <ours>   reads board and file as fast as possible, prints reports, wrong ones, file reads, wrong ones
//   speed <count>      microseconds per report
//   close, q
// Answers every command with one line on stdout.
#include <windows.h>

#include <hidsdi.h>
#include <setupapi.h>

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <iostream>
#include <sstream>
#include <string>
#include <thread>
#include <vector>

static HANDLE g_board = INVALID_HANDLE_VALUE;
static HMODULE g_emulator = nullptr;
static std::string g_how = "event";
static decltype(&::ReadFile) g_dynamic_read = nullptr;

static BOOL call_read(HANDLE h, void *buffer, DWORD bytes, DWORD *read, OVERLAPPED *overlapped) {
	return g_dynamic_read ? g_dynamic_read(h, buffer, bytes, read, overlapped) : ReadFile(h, buffer, bytes, read, overlapped);
}

static std::string open_board() {
	GUID hid;
	HidD_GetHidGuid(&hid);
	HDEVINFO list = SetupDiGetClassDevsW(&hid, nullptr, nullptr, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
	std::string answer = "no board";
	int boards = 0;
	SP_DEVICE_INTERFACE_DATA data = { sizeof data };
	for (DWORD i = 0; SetupDiEnumDeviceInterfaces(list, nullptr, &hid, i, &data); ++i) {
		alignas(8) uint8_t memory[1024];
		auto *detail = (SP_DEVICE_INTERFACE_DETAIL_DATA_W *)memory;
		detail->cbSize = sizeof *detail;
		if (!SetupDiGetDeviceInterfaceDetailW(list, &data, detail, sizeof memory, nullptr, nullptr)) continue;
		_wcslwr_s(detail->DevicePath, 256);
		if (!wcsstr(detail->DevicePath, L"vid_0ca3")) continue;
		++boards;
		g_board = CreateFileW(detail->DevicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
		answer = g_board == INVALID_HANDLE_VALUE ? "cannot open" : "ok";
	}
	SetupDiDestroyDeviceInfoList(list);
	return boards > 1 ? "several boards" : answer;
}

static bool read_report(uint8_t (&report)[64]) {
	static thread_local HANDLE event = CreateEventW(nullptr, FALSE, FALSE, nullptr); // emulations do not reset it
	memset(report, 0xEE, sizeof report);
	DWORD got = 0;
	if (g_how == "sync") return call_read(g_board, report, 64, &got, nullptr) && got == 64;
	// Not on the stack: a read that failed here may still complete.
	static thread_local OVERLAPPED overlapped;
	static thread_local uint8_t buffer[64];
	overlapped = {};
	memset(buffer, 0xEE, sizeof buffer);
	const auto finish = [&](bool ok) {
		memcpy(report, buffer, sizeof report);
		return ok && overlapped.Internal == 0 && overlapped.InternalHigh == 64;
	};
	if (g_how == "event" || g_how == "resultevent") overlapped.hEvent = event;
	if (!call_read(g_board, buffer, 64, nullptr, &overlapped) && GetLastError() != ERROR_IO_PENDING) return false;
	if (g_how == "event") return finish(WaitForSingleObject(event, 2000) == WAIT_OBJECT_0);
	if (g_how == "poll") {
		while (!HasOverlappedIoCompleted(&overlapped)) YieldProcessor();
		return finish(true);
	}
	return finish(GetOverlappedResult(g_board, &overlapped, &got, TRUE) && got == 64);
}

static std::string narrow(const wchar_t *text) {
	std::string result;
	for (; *text; ++text) result += (char)*text;
	return result;
}

static std::string print(const uint8_t *report) {
	const auto *words = (const uint16_t *)(report + 1);
	char text[200];
	int n = sprintf_s(text, "%04x %04x %04x %04x", words[14], words[15], words[12], words[13]);
	for (int i = 0; i < 12; ++i) n += sprintf_s(text + n, sizeof text - n, " %04x", words[i]);
	sprintf_s(text + n, sizeof text - n, " %02x", report[29 + 4]);
	return text;
}

static void fake_reports(uint8_t (&data)[64 * 16]) {
	for (int i = 0; i < 64 * 16; ++i) data[i] = i % 64 ? (uint8_t)(i * 7) : 1;
}

static bool check_file(const wchar_t *path) {
	uint8_t expected[64 * 16], got[64 * 16] = {};
	fake_reports(expected);
	HANDLE h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
	DWORD n = 0;
	bool ok = h != INVALID_HANDLE_VALUE;
	for (int i = 0; i < 16; ++i) ok = ok && ReadFile(h, got + 64 * i, 64, &n, nullptr) && n == 64;
	CloseHandle(h);
	ok = ok && !memcmp(expected, got, sizeof got);
	memset(got, 0, sizeof got);
	h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, nullptr);
	for (int i = 0; i < 16; ++i) {
		OVERLAPPED overlapped = {};
		overlapped.Offset = 64 * i;
		if (!ReadFile(h, got + 64 * i, 64, nullptr, &overlapped) && GetLastError() != ERROR_IO_PENDING) ok = false;
		ok = ok && GetOverlappedResult(h, &overlapped, &n, TRUE) && n == 64;
	}
	CloseHandle(h);
	return ok && !memcmp(expected, got, sizeof got);
}

static bool check_pipe() {
	uint8_t expected[64 * 16], got[64 * 16] = {};
	fake_reports(expected);
	HANDLE reader, writer;
	DWORD n = 0;
	if (!CreatePipe(&reader, &writer, nullptr, 4096)) return false;
	bool ok = WriteFile(writer, expected, sizeof expected, &n, nullptr);
	for (int i = 0; i < 16; ++i) ok = ok && ReadFile(reader, got + 64 * i, 64, &n, nullptr) && n == 64;
	CloseHandle(reader);
	CloseHandle(writer);
	return ok && !memcmp(expected, got, sizeof got);
}

static std::string stress(int ms, uint32_t theirs, uint32_t ours, const std::wstring &path) {
	std::atomic<bool> stop{ false };
	std::atomic<long> reports{ 0 }, wrong{ 0 }, files{ 0 }, wrong_files{ 0 };
	std::vector<std::thread> threads;
	for (int i = 0; i < 2; ++i) threads.emplace_back([&] {
		uint8_t report[64], blank[64];
		while (!stop) {
			bool ok = read_report(report);
			uint32_t buttons;
			memcpy(&buttons, report + 29, 4);
			memset(blank, 0, sizeof blank);
			ok = ok && (buttons == theirs || buttons == (theirs | ours)) && report[0] == 1 && !memcmp(report + 35, blank, 29);
			const auto *words = (const uint16_t *)(report + 1);
			for (int a = 0; a < 8; ++a) ok = ok && words[a] == 0x1000 * a + 7;
			++reports;
			if (!ok) ++wrong;
		}
	});
	threads.emplace_back([&] {
		while (!stop) {
			++files;
			if (!check_file(path.c_str()) || !check_pipe()) ++wrong_files;
		}
	});
	Sleep(ms);
	stop = true;
	for (auto &t : threads) t.join();
	std::ostringstream out;
	out << reports << " " << wrong << " " << files << " " << wrong_files;
	return out.str();
}

int main() {
	std::cout << "ready" << std::endl;
	std::string line;
	std::wstring file;
	uint8_t report[64];
	while (std::getline(std::cin, line) && line != "q") {
		std::istringstream in(line);
		std::string command;
		in >> command;
		std::ostringstream out;
		if (command == "emulate") {
			g_emulator = LoadLibraryW(L"io_test_emulator.dll");
			((void (*)())GetProcAddress(g_emulator, "Start"))();
			out << "ok";
		} else if (command == "theirs") {
			unsigned long buttons, coins = 0;
			in >> std::hex >> buttons >> coins;
			((void (*)(LONG, LONG))GetProcAddress(g_emulator, "Hold"))((LONG)buttons, (LONG)coins);
			out << "ok";
		} else if (command == "nameless") {
			((void (*)())GetProcAddress(g_emulator, "HideName"))();
			out << "ok";
		} else if (command == "open") {
			out << open_board();
		} else if (command == "close") {
			out << (CloseHandle(g_board) ? "ok" : "failed");
		} else if (command == "how") {
			in >> g_how;
			out << "ok";
		} else if (command == "dynamic") {
			g_dynamic_read = (decltype(g_dynamic_read))GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "ReadFile");
			out << "ok";
		} else if (command == "read") {
			out << (read_report(report) ? print(report) : "failed");
		} else if (command == "hidread") {
			memset(report, 0, sizeof report);
			report[0] = 1;
			out << (HidD_GetInputReport(g_board, report, 64) ? print(report) : "failed");
		} else if (command == "write" || command == "hidwrite") {
			memset(report, 0, sizeof report);
			report[0] = 0x10;
			unsigned value;
			for (int i = 1; i < 64 && in >> std::hex >> value; ++i) report[i] = (uint8_t)value;
			LONG sum = 0;
			for (uint8_t b : report) sum = sum * 31 + b;
			DWORD n = 0;
			OVERLAPPED overlapped = {};
			bool ok = command == "write" ? WriteFile(g_board, report, 64, &n, &overlapped) && n == 64 : HidD_SetOutputReport(g_board, report, 64);
			if (g_emulator) ok = ok && ((LONG(*)())GetProcAddress(g_emulator, "Written"))() == sum;
			out << (ok ? "arrived" : "lost");
		} else if (command == "ids") {
			wchar_t product[128] = {};
			HIDD_ATTRIBUTES ids = { sizeof ids };
			bool named = HidD_GetProductString(g_board, product, sizeof product), numbered = HidD_GetAttributes(g_board, &ids);
			out << (named ? narrow(product) : "no name") << " " << std::hex << (numbered ? ids.VendorID : 0) << ":" << ids.ProductID;
		} else if (command == "file") {
			std::string path;
			std::getline(in >> std::ws, path);
			file.assign(path.begin(), path.end());
			uint8_t data[64 * 16];
			fake_reports(data);
			DWORD n = 0;
			HANDLE h = CreateFileW(file.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
			WriteFile(h, data, sizeof data, &n, nullptr);
			CloseHandle(h);
			out << (check_file(file.c_str()) ? "unchanged" : "changed");
		} else if (command == "pipe") {
			out << (check_pipe() ? "unchanged" : "changed");
		} else if (command == "stress") {
			int ms;
			uint32_t theirs, ours;
			in >> ms >> std::hex >> theirs >> ours;
			out << stress(ms, theirs, ours, file);
		} else if (command == "speed") {
			int count;
			in >> count;
			LARGE_INTEGER f, t0, t1;
			QueryPerformanceFrequency(&f);
			QueryPerformanceCounter(&t0);
			for (int i = 0; i < count; ++i) read_report(report);
			QueryPerformanceCounter(&t1);
			out << (t1.QuadPart - t0.QuadPart) * 1e6 / f.QuadPart / count;
		} else {
			out << "?";
		}
		std::cout << out.str() << std::endl;
	}
	return 0;
}
