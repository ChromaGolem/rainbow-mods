/* Stand-in RainbowCrashReporter.exe for the plugin harness: writes its command line to
 * reporter-args.txt next to itself and exits. */
#include <windows.h>
#include <stdio.h>

int main(void)
{
	char path[MAX_PATH];
	DWORD n = GetModuleFileNameA(NULL, path, MAX_PATH);
	while (n > 0 && path[n - 1] != '\\') n--;
	strcpy(path + n, "reporter-args.txt");
	FILE *f = fopen(path, "wb");
	if (!f) return 1;
	fputs(GetCommandLineA(), f);
	fclose(f);
	return 0;
}
