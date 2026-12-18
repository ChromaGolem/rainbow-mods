/*
 * Loads a Rainbow Analytics plugin DLL the way its loader does and checks it:
 *
 *   harness.exe skse|f4se|red4ext <plugin dll>
 *
 * - SKSE / F4SE: reads the exported version data (as Skyrim AE / Fallout 4 NG
 *   loaders do), calls Query (as Skyrim SE 1.5.97 / VR and Fallout 4 OG do)
 *   with an editor and a game interface, then Load.
 * - RED4ext: calls Supports, Query and Main(Load).
 * Then waits for the RainbowCrashReporter.exe beside the plugin (a stand-in
 * built from fake_reporter.c) to write the command line it was started with.
 * Exits 0 when everything checks out.
 */
#include <windows.h>
#include <stdint.h>
#include <stdbool.h>
#include <stdio.h>
#include <string.h>
#include <wchar.h>

static int failures = 0;
#define CHECK(cond, ...) do { if (!(cond)) { printf("FAIL: " __VA_ARGS__); printf("\n"); failures++; } } while (0)

typedef struct { uint32_t infoVersion; const char *name; uint32_t version; } PluginInfo;
typedef struct { uint32_t seVersion, runtimeVersion, editorVersion, isEditor; void *query; } Iface;

typedef struct {
	uint32_t dataVersion, pluginVersion;
	char name[256], author[256], supportEmail[252];
	uint32_t versionIndependenceEx, versionIndependence, compatibleVersions[16], seVersionRequired;
} SKSEVersion;
typedef struct {
	uint32_t dataVersion, pluginVersion;
	char name[256], author[256];
	uint32_t addressIndependence, structureIndependence, compatibleVersions[16], seVersionRequired, reservedNonBreaking, reservedBreaking;
	uint8_t reserved[512];
} F4SEVersion;
typedef struct { uint8_t major; uint16_t minor; uint32_t patch; struct { uint32_t type, number; } pre; } SemVer;
typedef struct { uint16_t major, minor, build, revision; } FileVer;
typedef struct { SemVer sdk; const wchar_t *name, *author; SemVer version; FileVer runtime; } R4Info;

static void folder_of(const wchar_t *path, wchar_t *out)
{
	wcscpy(out, path);
	wchar_t *slash = wcsrchr(out, L'\\');
	if (slash) slash[1] = 0; else out[0] = 0;
}

int wmain(int argc, wchar_t **argv)
{
	if (argc != 3) {
		printf("usage: harness skse|f4se|red4ext <plugin.dll>\n");
		return 2;
	}
	wchar_t full[MAX_PATH], folder[MAX_PATH], marker[MAX_PATH];
	GetFullPathNameW(argv[2], MAX_PATH, full, NULL);
	folder_of(full, folder);
	bool red4ext = wcscmp(argv[1], L"red4ext") == 0, f4se = wcscmp(argv[1], L"f4se") == 0;
	/* The stand-in reporter writes its command line next to itself */
	swprintf(marker, MAX_PATH, red4ext ? L"%lsreporter-args.txt" : L"%lsRainbowAnalytics\\reporter-args.txt", folder);
	DeleteFileW(marker);

	HMODULE dll = LoadLibraryW(full);
	CHECK(dll != NULL, "LoadLibrary failed (%lu)", GetLastError());
	if (!dll) return 1;

	if (red4ext) {
		uint32_t (*supports)(void) = (void *)GetProcAddress(dll, "Supports");
		void (*query)(R4Info *) = (void *)GetProcAddress(dll, "Query");
		bool (*main_fn)(void *, uint8_t, const void *) = (void *)GetProcAddress(dll, "Main");
		CHECK(supports && query && main_fn, "missing RED4ext exports");
		if (!supports || !query || !main_fn) return 1;
		CHECK(supports() == 1, "Supports() = %u, want RED4EXT_API_VERSION_1", supports());
		R4Info info;
		memset(&info, 0xCC, sizeof info);
		query(&info);
		CHECK(info.sdk.major == 1 && info.sdk.minor == 0 && info.sdk.patch == 0, "sdk version");
		CHECK(info.name && wcscmp(info.name, L"RainbowAnalytics") == 0, "name");
		CHECK(info.runtime.major == 0xFFFF && info.runtime.revision == 0xFFFF, "runtime should be RED4EXT_V1_RUNTIME_VERSION_INDEPENDENT");
		CHECK(main_fn(dll, 0, NULL), "Main(Load) returned false");
	} else {
		const char *versionName = f4se ? "F4SEPlugin_Version" : "SKSEPlugin_Version";
		const char *queryName = f4se ? "F4SEPlugin_Query" : "SKSEPlugin_Query";
		const char *loadName = f4se ? "F4SEPlugin_Load" : "SKSEPlugin_Load";
		void *version = (void *)GetProcAddress(dll, versionName);
		bool (*query)(const Iface *, PluginInfo *) = (void *)GetProcAddress(dll, queryName);
		bool (*load)(const Iface *) = (void *)GetProcAddress(dll, loadName);
		CHECK(version && query && load, "missing %s exports", argv[1][0] == L'f' ? "F4SE" : "SKSE");
		if (!version || !query || !load) return 1;
		if (f4se) {
			F4SEVersion *v = version;
			CHECK(v->dataVersion == 1 && strcmp(v->name, "RainbowAnalytics") == 0, "F4SE version data");
			CHECK(v->addressIndependence == 1 && v->structureIndependence == 1, "F4SE independence flags");
		} else {
			SKSEVersion *v = version;
			CHECK(v->dataVersion == 1 && strcmp(v->name, "RainbowAnalytics") == 0, "SKSE version data");
			CHECK(v->versionIndependence == 2 && v->versionIndependenceEx == 1, "SKSE independence flags");
		}
		Iface editor = { 0x02000000, 0x01050610, 0, 1, NULL }, game = { 0x02000000, 0x01050610, 0, 0, NULL };
		PluginInfo info = { 0, NULL, 0 };
		CHECK(!query(&editor, &info), "Query should refuse the Creation Kit");
		CHECK(query(&game, &info) && info.infoVersion == 1 && strcmp(info.name, "RainbowAnalytics") == 0, "Query");
		CHECK(load(&game), "Load returned false");
	}

	/* The reporter was started with the game's pid and paths */
	char args[4096] = { 0 };
	for (int i = 0; i < 100 && args[0] == 0; i++) {
		Sleep(100);
		FILE *f = _wfopen(marker, L"rb");
		if (f) {
			fread(args, 1, sizeof args - 1, f);
			fclose(f);
		}
	}
	CHECK(args[0] != 0, "the reporter wasn't started");
	char pid[32];
	snprintf(pid, sizeof pid, "--pid %lu ", GetCurrentProcessId());
	CHECK(strstr(args, "game-session --game-exe ") != NULL, "command line: %s", args);
	CHECK(strstr(args, pid) != NULL, "pid missing: %s", args);
	CHECK(strstr(args, "RainbowAnalytics.ini") != NULL, "ini missing: %s", args);
	if (failures == 0)
		printf("ok %ls: %s\n", argv[1], args);
	return failures ? 1 : 0;
}
