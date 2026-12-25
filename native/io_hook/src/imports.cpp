#include "imports.h"

#include <delayimp.h>
#include <psapi.h>

#include <cstdint>
#include <cstring>

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace xio {

namespace {

struct Range {
	uint8_t *begin, *end;
	bool holds(const void *address) const { return address >= begin && address < end; }
};

Range range_of(HMODULE module) {
	auto *base = (uint8_t *)module;
	if (!base) return {};
	auto *nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
	return { base, base + nt->OptionalHeader.SizeOfImage };
}

struct Search {
	const char *const *functions;
	size_t count;
	FoundRedirect found;
	Range system[3];
};

bool is_searched_dll(const char *name) {
	return !_stricmp(name, "kernel32.dll") || !_stricmp(name, "kernelbase.dll") || !_strnicmp(name, "api-ms-win-core-", 16)
			|| !_stricmp(name, "setupapi.dll");
}

void search_table(const Search &search, const Range &module, const IMAGE_THUNK_DATA *names, const IMAGE_THUNK_DATA *slots) {
	for (; names->u1.AddressOfData; ++names, ++slots) {
		if (IMAGE_SNAP_BY_ORDINAL(names->u1.Ordinal)) continue;
		auto *import = (const IMAGE_IMPORT_BY_NAME *)(module.begin + names->u1.AddressOfData);
		for (size_t i = 0; i < search.count; ++i) {
			if (strcmp(import->Name, search.functions[i])) continue;
			auto *target = (void *)slots->u1.Function;
			bool original = module.holds(target); // a delayed import that was not used yet
			for (const auto &system : search.system) original |= system.holds(target);
			if (!original) search.found(search.functions[i], target);
			break;
		}
	}
}

void search_module(const Search &search, HMODULE handle) {
	// Protected programs may have damaged headers.
	__try {
		const Range module = range_of(handle);
		auto *nt = (IMAGE_NT_HEADERS *)(module.begin + ((IMAGE_DOS_HEADER *)module.begin)->e_lfanew);
		const auto *directory = nt->OptionalHeader.DataDirectory;
		if (DWORD at = directory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress) {
			for (auto *dll = (IMAGE_IMPORT_DESCRIPTOR *)(module.begin + at); dll->Name; ++dll) {
				if (!dll->OriginalFirstThunk || !is_searched_dll((const char *)module.begin + dll->Name)) continue;
				search_table(search, module, (IMAGE_THUNK_DATA *)(module.begin + dll->OriginalFirstThunk),
						(IMAGE_THUNK_DATA *)(module.begin + dll->FirstThunk));
			}
		}
		if (DWORD at = directory[IMAGE_DIRECTORY_ENTRY_DELAY_IMPORT].VirtualAddress) {
			for (auto *dll = (ImgDelayDescr *)(module.begin + at); dll->rvaDLLName; ++dll) {
				if (!(dll->grAttrs & dlattrRva) || !is_searched_dll((const char *)module.begin + dll->rvaDLLName)) continue;
				search_table(search, module, (IMAGE_THUNK_DATA *)(module.begin + dll->rvaINT),
						(IMAGE_THUNK_DATA *)(module.begin + dll->rvaIAT));
			}
		}
	} __except (EXCEPTION_EXECUTE_HANDLER) {
	}
}

} // namespace

void find_redirects(const char *const *functions, size_t count, FoundRedirect found) {
	static HMODULE modules[1024];
	DWORD bytes = 0;
	if (!K32EnumProcessModules(GetCurrentProcess(), modules, sizeof modules, &bytes)) return;
	const size_t total = (bytes < sizeof modules ? bytes : sizeof modules) / sizeof(HMODULE);
	Search search = { functions, count, found,
		{ range_of(GetModuleHandleW(L"kernel32.dll")), range_of(GetModuleHandleW(L"kernelbase.dll")),
				range_of(GetModuleHandleW(L"setupapi.dll")) } };
	for (size_t i = 0; i < total; ++i)
		if (modules[i] != (HMODULE)&__ImageBase) search_module(search, modules[i]);
}

} // namespace xio
