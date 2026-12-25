// A program that has loaded no network library except Winsock when the hook comes in.
#include <winsock2.h>
#include <windows.h>

int main() {
	WSADATA data;
	WSAStartup(0x202, &data);
	Sleep(3000);
	return 0;
}
