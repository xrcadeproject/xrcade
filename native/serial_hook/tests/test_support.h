// Shared by the files of serial_test_app.
#pragma once

#include <windows.h>

#include <string>

extern int g_failures;
void check(bool ok, const char *name, const char *fmt = "", ...);
ULONGLONG now_ms();
double now_precise_ms();
bool wait_for_hook();

struct Port {
	HANDLE h = INVALID_HANDLE_VALUE;
	bool overlapped = false;
	HANDLE ev = nullptr;
	DWORD open_error = 0;

	~Port();
	bool open(const char *name, bool ov);
	void timeouts(DWORD interval, DWORD mult, DWORD constant);
	DWORD read(void *buf, DWORD n);
	bool write(const void *buf, DWORD n);
	bool write_str(const std::string &s) { return write(s.data(), (DWORD)s.size()); }
	std::string read_line(DWORD timeout_ms);
	// Sends a line and checks the answer of the harness.
	bool ask(const std::string &line, const std::string &answer) { return write_str(line + "\n") && read_line(3000) == answer; }
};

int run_extended(const char *name); // extended_io.cpp
int run_enumerate(int argc, char **argv);
int run_many();
int run_pace(const char *name, int baud, int bits_x2, int bytes); // baud_override.cpp
int run_pace_live(const char *name);
int run_pace_tail(const char *name);
int run_unpaced(const char *name);
int run_real(const char *real, const char *plain, const char *control);
void install_fake_driver();
int run_pause(const char *port);
int run_pause_timeout(const char *port);

// redirects.cpp / settings_test.cpp
void install_loader_redirect();
long loader_dummy_calls();
int run_redirect(const char *mode, const char *claimed, const char *unclaimed);
int run_settings(int argc, char **argv);
