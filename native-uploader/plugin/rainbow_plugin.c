/*
 * Rainbow Analytics: the game plugin players get when a mod they install
 * lists Rainbow Analytics as a requirement. One source, one build per loader:
 *
 *   -DRAINBOW_SKSE     Skyrim SE / AE / VR (x64)      Data/SKSE/Plugins/RainbowAnalytics.dll
 *                      Skyrim LE (x86, same define)   Data/SKSE/Plugins/RainbowAnalytics.dll
 *   -DRAINBOW_F4SE     Fallout 4 OG / NG / VR (x64)   Data/F4SE/Plugins/RainbowAnalytics.dll
 *   -DRAINBOW_SFSE     Starfield (x64)                Data/SFSE/Plugins/RainbowAnalytics.dll
 *   -DRAINBOW_NVSE     Fallout: New Vegas (x86)       Data/NVSE/Plugins/RainbowAnalytics.dll
 *   -DRAINBOW_FOSE     Fallout 3 (x86)                Data/FOSE/Plugins/RainbowAnalytics.dll
 *   -DRAINBOW_OBSE     Oblivion (x86, xOBSE)          Data/OBSE/Plugins/RainbowAnalytics.dll
 *   -DRAINBOW_OBSE64   Oblivion Remastered (x64)      OblivionRemastered/Binaries/Win64/OBSE/Plugins/RainbowAnalytics.dll
 *   -DRAINBOW_RED4EXT  Cyberpunk 2077 (x64)           red4ext/plugins/RainbowAnalytics/RainbowAnalytics.dll
 *
 * All it does is start RainbowCrashReporter.exe (shipped beside it) as a
 * separate, windowless process when the game starts, passing the game's pid.
 * The reporter waits for the game to close and reads the crash files that
 * session left (see cmd/RainbowCrashReporter, game-session). Nothing runs
 * inside the game: no hooks, no game addresses or structures, no threads, so
 * it works on every game version and can't slow down or crash the game, or
 * get in the way of the game's crash logger.
 *
 * Plain C against the loaders' documented plugin ABIs (no CommonLib or
 * RED4ext.SDK needed); builds with MinGW-w64 (x86_64 or i686) or MSVC. The
 * x86 builds start the same 64-bit reporter: every PC that runs these games
 * today runs 64-bit Windows.
 */
#include <windows.h>
#include <stdint.h>
#include <stdbool.h>
#include <string.h>

#define RAINBOW_PLUGIN_NAME "RainbowAnalytics"
#define RAINBOW_VERSION_MAJOR 0
#define RAINBOW_VERSION_MINOR 2
#define RAINBOW_VERSION_PATCH 0

#define EXPORT __declspec(dllexport)

/* The folder this DLL is in, with a trailing backslash. */
static bool own_folder(wchar_t *out, DWORD size)
{
	HMODULE self = NULL;
	if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
			(LPCWSTR)(void *)&own_folder, &self))
		return false;
	DWORD n = GetModuleFileNameW(self, out, size);
	if (n == 0 || n >= size)
		return false;
	while (n > 0 && out[n - 1] != L'\\' && out[n - 1] != L'/')
		n--;
	out[n] = 0;
	return n > 0;
}

/* Starts the reporter for this game session. Never blocks, never fails the load. */
static void start_reporter(void)
{
	wchar_t folder[MAX_PATH * 2], exe[MAX_PATH * 2], ini[MAX_PATH * 2], game[MAX_PATH * 2];
	static wchar_t cmd[MAX_PATH * 8];
	if (!own_folder(folder, MAX_PATH * 2))
		return;
	DWORD n = GetModuleFileNameW(NULL, game, MAX_PATH * 2);
	if (n == 0 || n >= MAX_PATH * 2)
		return;

#if defined(RAINBOW_RED4EXT)
	/* red4ext/plugins/RainbowAnalytics/{RainbowAnalytics.dll, RainbowAnalytics.ini, RainbowCrashReporter.exe} */
	wsprintfW(exe, L"%sRainbowCrashReporter.exe", folder);
#else
	/* <SE>/Plugins/{RainbowAnalytics.dll, RainbowAnalytics.ini, RainbowAnalytics/RainbowCrashReporter.exe} */
	wsprintfW(exe, L"%sRainbowAnalytics\\RainbowCrashReporter.exe", folder);
#endif
	wsprintfW(ini, L"%sRainbowAnalytics.ini", folder);
	if (GetFileAttributesW(exe) == INVALID_FILE_ATTRIBUTES)
		return;
	wsprintfW(cmd, L"\"%s\" game-session --game-exe \"%s\" --pid %lu --ini \"%s\"", exe, game, GetCurrentProcessId(), ini);

	STARTUPINFOW si;
	PROCESS_INFORMATION pi;
	memset(&si, 0, sizeof si);
	memset(&pi, 0, sizeof pi);
	si.cb = sizeof si;
	/* No console window; below-normal priority so it never competes with the game while it waits */
	if (CreateProcessW(exe, cmd, NULL, NULL, FALSE, CREATE_NO_WINDOW | BELOW_NORMAL_PRIORITY_CLASS, NULL, folder, &si, &pi)) {
		CloseHandle(pi.hThread);
		CloseHandle(pi.hProcess);
	}
}

#if defined(RAINBOW_SKSE) || defined(RAINBOW_F4SE) || defined(RAINBOW_SFSE) || defined(RAINBOW_NVSE) || \
	defined(RAINBOW_FOSE) || defined(RAINBOW_OBSE) || defined(RAINBOW_OBSE64)
/* ---- ianpatt's script extenders (PluginAPI.h of SKSE, F4SE, SFSE, xNVSE, FOSE, xOBSE, OBSE64) ---- */

typedef struct {
	uint32_t infoVersion;
	const char *name;
	uint32_t version;
} PluginInfo;

/* The leading fields every one of their interfaces shares, except SFSE's (no editor fields) */
typedef struct {
	uint32_t seVersion;
	uint32_t runtimeVersion;
	uint32_t editorVersion;
	uint32_t isEditor;
} ScriptExtenderInterface;

#define PACKED_VERSION ((RAINBOW_VERSION_MAJOR << 24) | (RAINBOW_VERSION_MINOR << 16) | (RAINBOW_VERSION_PATCH << 4))

/* The newer loaders (Fallout 4 NG, Starfield, Oblivion Remastered) read exported version data instead of
 * calling Query; F4SE and OBSE64 share one layout, SFSE's lacks the reserved tail */
typedef struct {
	uint32_t dataVersion;
	uint32_t pluginVersion;
	char name[256];
	char author[256];
	uint32_t addressIndependence;
	uint32_t structureIndependence;
	uint32_t compatibleVersions[16];
	uint32_t seVersionRequired;
	uint32_t reservedNonBreaking;
	uint32_t reservedBreaking;
#if !defined(RAINBOW_SFSE)
	uint8_t reserved[512];
#endif
} NewPluginVersionData;

#if defined(RAINBOW_SFSE)
_Static_assert(sizeof(NewPluginVersionData) == 604, "SFSEPluginVersionData layout");
#else
_Static_assert(sizeof(NewPluginVersionData) == 1116, "F4SEPluginVersionData / OBSEPluginVersionData layout");
#endif

#if defined(RAINBOW_SFSE)
#define RESERVED_TAIL
#else
#define RESERVED_TAIL , { 0 }
#endif
#define NEW_VERSION_DATA(name) \
	EXPORT NewPluginVersionData name = { \
		1, PACKED_VERSION, RAINBOW_PLUGIN_NAME, "Chroma Golem", \
		1 << 0, /* kAddressIndependence_Signatures: no hardcoded addresses (we use none) */ \
		1 << 0, /* kStructureIndependence_NoStructs: no game structures at all */ \
		{ 0 }, 0, 0, 0 RESERVED_TAIL \
	}

/* Query + Load, for the loaders that call them (all but SFSE and OBSE64) */
#define QUERY_AND_LOAD(prefix) \
	EXPORT bool prefix##Plugin_Query(const ScriptExtenderInterface *se, PluginInfo *info) \
	{ \
		info->infoVersion = 1; \
		info->name = RAINBOW_PLUGIN_NAME; \
		info->version = PACKED_VERSION; \
		return !se->isEditor; \
	} \
	EXPORT bool prefix##Plugin_Load(const ScriptExtenderInterface *se) \
	{ \
		if (!se->isEditor) \
			start_reporter(); \
		return true; \
	}

#if defined(RAINBOW_SKSE)
/* Skyrim AE (1.6.x) reads this instead of calling Query; Skyrim SE 1.5.97, VR and LE call Query, then Load */
typedef struct {
	uint32_t dataVersion;
	uint32_t pluginVersion;
	char name[256];
	char author[256];
	char supportEmail[252];
	uint32_t versionIndependenceEx;
	uint32_t versionIndependence;
	uint32_t compatibleVersions[16];
	uint32_t seVersionRequired;
} SKSEPluginVersionData;

_Static_assert(sizeof(SKSEPluginVersionData) == 848, "SKSEPluginVersionData layout");

EXPORT SKSEPluginVersionData SKSEPlugin_Version = {
	1, PACKED_VERSION, RAINBOW_PLUGIN_NAME, "Chroma Golem", "",
	1 << 0, /* kVersionIndependentEx_NoStructUse: no game structures at all */
	1 << 1, /* kVersionIndependent_Signatures: no hardcoded addresses (we use none) */
	{ 0 }, 0
};
QUERY_AND_LOAD(SKSE)

#elif defined(RAINBOW_F4SE)
/* Fallout 4 NG / AE (1.10.980+) reads the version data; 1.10.163 and VR call Query, then Load */
NEW_VERSION_DATA(F4SEPlugin_Version);
QUERY_AND_LOAD(F4SE)

#elif defined(RAINBOW_SFSE)
/* Starfield: version data, then Load (SFSE has no Query and no editor) */
NEW_VERSION_DATA(SFSEPlugin_Version);
EXPORT bool SFSEPlugin_Load(const void *sfse)
{
	(void)sfse;
	start_reporter();
	return true;
}

#elif defined(RAINBOW_OBSE64)
/* Oblivion Remastered: version data, then Load */
NEW_VERSION_DATA(OBSEPlugin_Version);
EXPORT bool OBSEPlugin_Load(const ScriptExtenderInterface *obse)
{
	if (!obse->isEditor)
		start_reporter();
	return true;
}

#elif defined(RAINBOW_NVSE)
QUERY_AND_LOAD(NVSE)
#elif defined(RAINBOW_FOSE)
QUERY_AND_LOAD(FOSE)
#elif defined(RAINBOW_OBSE)
QUERY_AND_LOAD(OBSE)
#endif

#elif defined(RAINBOW_RED4EXT)
/* ---- RED4ext (RED4ext.SDK include/RED4ext/Api/v1) --------------------------------------------- */

typedef struct {
	uint8_t major;
	uint16_t minor;
	uint32_t patch;
	struct {
		uint32_t type;
		uint32_t number;
	} prerelease;
} SemVer;

typedef struct {
	uint16_t major, minor, build, revision;
} FileVer;

typedef struct {
	SemVer sdk;
	const wchar_t *name;
	const wchar_t *author;
	SemVer version;
	FileVer runtime;
} RED4extPluginInfo;

#include <stddef.h>
_Static_assert(sizeof(SemVer) == 16 && offsetof(RED4extPluginInfo, name) == 16 && offsetof(RED4extPluginInfo, version) == 32 &&
		offsetof(RED4extPluginInfo, runtime) == 48 && sizeof(RED4extPluginInfo) == 56, "RED4ext PluginInfo layout");

EXPORT void Query(RED4extPluginInfo *info)
{
	SemVer sdk = { 1, 0, 0, { 0, 0 } };
	SemVer version = { RAINBOW_VERSION_MAJOR, RAINBOW_VERSION_MINOR, RAINBOW_VERSION_PATCH, { 0, 0 } };
	FileVer any = { 0xFFFF, 0xFFFF, 0xFFFF, 0xFFFF }; /* RED4EXT_V1_RUNTIME_VERSION_INDEPENDENT: loader only */
	info->sdk = sdk;
	info->name = L"" RAINBOW_PLUGIN_NAME;
	info->author = L"Chroma Golem";
	info->version = version;
	info->runtime = any;
}

/* RED4EXT_API_VERSION_1 */
EXPORT uint32_t Supports(void)
{
	return 1;
}

/* aReason: 0 = Load, 1 = Unload */
EXPORT bool Main(void *handle, uint8_t reason, const void *sdk)
{
	(void)handle;
	(void)sdk;
	if (reason == 0)
		start_reporter();
	return true;
}
#else
#error "Build with -DRAINBOW_SKSE, _F4SE, _SFSE, _NVSE, _FOSE, _OBSE, _OBSE64 or _RED4EXT"
#endif

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
	(void)reserved;
	if (reason == DLL_PROCESS_ATTACH)
		DisableThreadLibraryCalls(instance);
	return TRUE;
}
