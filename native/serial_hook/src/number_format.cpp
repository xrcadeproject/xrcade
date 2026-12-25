// Lets the game see US English as the user's region, for this process only. Some games read their
// own data files with the user's number format: where the comma is the decimal separator,
// "120.000" becomes 120000 and loading a file with it never ends.
#include "hooked.h"

namespace xsh {
namespace {

constexpr LCID kEnglishUs = 0x0409;
constexpr wchar_t kEnglishUsName[] = L"en-US";

decltype(&::GetUserDefaultLCID) o_GetUserDefaultLCID;
decltype(&::GetThreadLocale) o_GetThreadLocale;
decltype(&::GetUserDefaultLocaleName) o_GetUserDefaultLocaleName;
decltype(&::GetLocaleInfoEx) o_GetLocaleInfoEx;
decltype(&::GetLocaleInfoW) o_GetLocaleInfoW;
decltype(&::GetLocaleInfoA) o_GetLocaleInfoA;

LCID resolve(LCID id) {
	return id == LOCALE_USER_DEFAULT || id == LOCALE_NEUTRAL ? kEnglishUs : id;
}

LCID WINAPI hook_GetUserDefaultLCID() { return kEnglishUs; }
LCID WINAPI hook_GetThreadLocale() { return kEnglishUs; }

int WINAPI hook_GetUserDefaultLocaleName(LPWSTR name, int size) {
	constexpr int needed = (int)std::size(kEnglishUsName);
	if (!name || size < needed) {
		SetLastError(ERROR_INSUFFICIENT_BUFFER);
		return 0;
	}
	wmemcpy(name, kEnglishUsName, needed);
	return needed;
}

int WINAPI hook_GetLocaleInfoEx(LPCWSTR name, LCTYPE type, LPWSTR data, int size) {
	return o_GetLocaleInfoEx(name ? name : kEnglishUsName, type, data, size);
}
int WINAPI hook_GetLocaleInfoW(LCID id, LCTYPE type, LPWSTR data, int size) {
	return o_GetLocaleInfoW(resolve(id), type, data, size);
}
int WINAPI hook_GetLocaleInfoA(LCID id, LCTYPE type, LPSTR data, int size) {
	return o_GetLocaleInfoA(resolve(id), type, data, size);
}

} // namespace

int install_number_format_hooks() {
	HANDLE wanted = OpenEventW(SYNCHRONIZE, FALSE, number_format_name().c_str());
	if (!wanted) return 0;
	g_orig.CloseHandle(wanted);
	int n = 0;
#define XSH_HOOK(name) n += hook_export(#name, (void *)&hook_##name, (void **)&o_##name)
	XSH_HOOK(GetUserDefaultLCID);
	XSH_HOOK(GetThreadLocale);
	XSH_HOOK(GetUserDefaultLocaleName);
	XSH_HOOK(GetLocaleInfoEx);
	XSH_HOOK(GetLocaleInfoW);
	XSH_HOOK(GetLocaleInfoA);
#undef XSH_HOOK
	logf("the game sees the English number format");
	return n;
}

} // namespace xsh
