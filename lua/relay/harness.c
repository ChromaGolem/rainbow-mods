/*
 * Windows test harness for the relay dlls (CI job lua_relay_windows): loads a built dll the way its
 * loader does, then checks it sends a request file through WinHTTP to a local test server and
 * writes the answer.
 *   relay-harness.exe ue4ss <game folder>   <game folder>\Mods\RainbowAnalytics\dlls\main.dll
 *   relay-harness.exe bg3 <dll path> <relay folder>
 * The caller writes the request file and settings (Server=) first; the harness waits up to 20 s
 * for <channel>.response and prints it.
 */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string.h>

int main(int argc, char **argv) {
    if (argc < 4) { fprintf(stderr, "usage: relay-harness ue4ss|bg3 <dll> <response file>\n"); return 2; }
    HMODULE dll = LoadLibraryA(argv[2]);
    if (!dll) { fprintf(stderr, "LoadLibrary failed: %lu\n", GetLastError()); return 1; }
    if (strcmp(argv[1], "ue4ss") == 0) {
        typedef void *(*start_fn)(void);
        start_fn start = (start_fn)GetProcAddress(dll, "start_mod");
        if (!start || !GetProcAddress(dll, "uninstall_mod")) { fprintf(stderr, "missing UE4SS exports\n"); return 1; }
        if (start() != NULL) { fprintf(stderr, "start_mod returned a mod object\n"); return 1; }
    } else {
        typedef void (*init_fn)(void);
        init_fn init = (init_fn)GetProcAddress(dll, "Init");
        if (!init) { fprintf(stderr, "missing Init export\n"); return 1; }
        init(); /* already started from DllMain; must be harmless */
    }
    for (int i = 0; i < 200; i++) {
        FILE *f = fopen(argv[3], "rb");
        if (f) {
            char buf[4096] = {0};
            fread(buf, 1, sizeof buf - 1, f);
            fclose(f);
            printf("%s\n", buf);
            return strstr(buf, "status: 200") ? 0 : 1;
        }
        Sleep(100);
    }
    fprintf(stderr, "no answer from the dll\n");
    return 1;
}
