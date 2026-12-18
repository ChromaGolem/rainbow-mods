/*
 * rainbow_relay.c: Rainbow Analytics' small native helper for Lua mod runtimes that can't make
 * web requests (Script Extender in Baldur's Gate 3, UE4SS in Hogwarts Legacy).
 *
 * The Lua library writes one request file per channel into a relay folder; this helper sends
 * it to the Rainbow server and writes the answer beside it (format in core/rainbow_core.lua,
 * "File relay"). It only ever POSTs to <server>/v2/<rbm_ key>/events, where <server> comes from
 * its own settings file (default https://rainbowanalytics.gg), so no mod can use it to reach
 * anywhere else. It never downloads or runs code, and it sends on a background thread so the
 * game never waits for it.
 *
 * Builds (see build.sh):
 *   RAINBOW_BG3    bin/NativeMods/RainbowAnalytics.dll, loaded by Native Mod Loader (or any
 *                  loader that loads NativeMods plugins). Relay folder:
 *                  %LOCALAPPDATA%\Larian Studios\Baldur's Gate 3\Script Extender\RainbowAnalytics\relay
 *   RAINBOW_UE4SS  Mods\RainbowAnalytics\dlls\main.dll, loaded by UE4SS as a C++ mod. Relay
 *                  folder: Mods\RainbowAnalytics\relay. start_mod() starts the helper and returns
 *                  no mod object, so nothing here depends on UE4SS's C++ ABI or version. Shows the
 *                  one-time notice (a Windows message box) before the first report.
 *   RAINBOW_RELAY_CLI  a command line build for tests on Linux/macOS (plain http:// only):
 *                  rainbow-relay <relay folder> <server> [--once] [--consent on|off|ask]
 *
 * Source: lua/relay in https://github.com/ChromaGolem/rainbow-mods (MIT)
 */

#define RAINBOW_RELAY_VERSION "0.2.0"

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define UNICODE
#define _UNICODE
#include <windows.h>
#include <winhttp.h>
#include <shlobj.h>
#else
#include <dirent.h>
#include <netdb.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

#include <ctype.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#define MAX_BODY (4 * 1024 * 1024)
#define MAX_CHANNELS 128
#define MAX_PATH_BYTES 1024
#define MAX_REPLY 16384

static char g_dir[MAX_PATH_BYTES];              /* relay folder, UTF-8, ends with a separator */
static char g_server[512] = "https://rainbowanalytics.gg";
static char g_ini[MAX_PATH_BYTES];              /* the helper's own settings file */
static volatile int g_running = 0;
static int g_needs_notice = 0;                  /* UE4SS: ask the player once before sending */

static struct { char channel[96]; char id[64]; } g_done[MAX_CHANNELS];
static int g_done_count = 0;

/* ─── Files ─────────────────────────────────────────────── */

#ifdef _WIN32
static void to_wide(const char *s, wchar_t *out, int n) { MultiByteToWideChar(CP_UTF8, 0, s, -1, out, n); }
#endif

static char *read_file(const char *path, long *size_out) {
#ifdef _WIN32
    wchar_t w[MAX_PATH_BYTES]; to_wide(path, w, MAX_PATH_BYTES);
    FILE *f = _wfopen(w, L"rb");
#else
    FILE *f = fopen(path, "rb");
#endif
    if (!f) return NULL;
    fseek(f, 0, SEEK_END);
    long size = ftell(f);
    fseek(f, 0, SEEK_SET);
    if (size < 0 || size > MAX_BODY + 4096) { fclose(f); return NULL; }
    char *buf = (char *)malloc((size_t)size + 1);
    if (!buf) { fclose(f); return NULL; }
    long got = (long)fread(buf, 1, (size_t)size, f);
    fclose(f);
    buf[got] = 0;
    if (size_out) *size_out = got;
    return buf;
}

/* Written to a temporary name and renamed, so Lua never reads half a file */
static int write_file(const char *path, const char *data, size_t len) {
    char tmp[MAX_PATH_BYTES + 8];
    snprintf(tmp, sizeof tmp, "%s.tmp", path);
#ifdef _WIN32
    wchar_t wt[MAX_PATH_BYTES + 8], wp[MAX_PATH_BYTES];
    to_wide(tmp, wt, MAX_PATH_BYTES + 8); to_wide(path, wp, MAX_PATH_BYTES);
    FILE *f = _wfopen(wt, L"wb");
    if (!f) return 0;
    fwrite(data, 1, len, f);
    fclose(f);
    return MoveFileExW(wt, wp, MOVEFILE_REPLACE_EXISTING) != 0;
#else
    FILE *f = fopen(tmp, "wb");
    if (!f) return 0;
    fwrite(data, 1, len, f);
    fclose(f);
    return rename(tmp, path) == 0;
#endif
}

static void make_dirs(const char *path) {
    char buf[MAX_PATH_BYTES];
    snprintf(buf, sizeof buf, "%s", path);
    for (char *p = buf + 1; *p; p++) {
        if (*p == '/' || *p == '\\') {
            char c = *p; *p = 0;
#ifdef _WIN32
            wchar_t w[MAX_PATH_BYTES]; to_wide(buf, w, MAX_PATH_BYTES); CreateDirectoryW(w, NULL);
#else
            mkdir(buf, 0755);
#endif
            *p = c;
        }
    }
}

static void sleep_ms(int ms) {
#ifdef _WIN32
    Sleep((DWORD)ms);
#else
    struct timespec ts = { ms / 1000, (long)(ms % 1000) * 1000000L };
    nanosleep(&ts, NULL);
#endif
}

/* Reads "Name=value" from the helper's settings file (an .ini; sections are ignored) */
static int ini_value(const char *name, char *out, size_t n) {
    char *text = read_file(g_ini, NULL);
    if (!text) return 0;
    int found = 0;
    size_t nl = strlen(name);
    for (char *line = strtok(text, "\r\n"); line; line = strtok(NULL, "\r\n")) {
        while (*line == ' ' || *line == '\t') line++;
        if (strncmp(line, name, nl) == 0) {
            char *p = line + nl;
            while (*p == ' ') p++;
            if (*p != '=') continue;
            p++;
            while (*p == ' ') p++;
            char *end = p + strlen(p);
            while (end > p && (end[-1] == ' ' || end[-1] == '\t')) *--end = 0;
            snprintf(out, n, "%s", p);
            found = 1;
            break;
        }
    }
    free(text);
    return found;
}

/* ─── Consent (UE4SS build): consent.txt in the relay folder, read by the Lua side too ──── */

/* 1 = send, 0 = never, -1 = not asked yet */
static int consent_state(void) {
    char path[MAX_PATH_BYTES];
    snprintf(path, sizeof path, "%sconsent.txt", g_dir);
    char *text = read_file(path, NULL);
    if (!text) return -1;
    int on = strncmp(text, "on", 2) == 0 ? 1 : (strncmp(text, "off", 3) == 0 ? 0 : -1);
    free(text);
    return on;
}

static void set_consent(int on) {
    char path[MAX_PATH_BYTES];
    snprintf(path, sizeof path, "%sconsent.txt", g_dir);
    const char *text = on
        ? "on\nRainbow Analytics sends error reports from mods that use it. Change \"on\" to \"off\" to stop.\n"
        : "off\nRainbow Analytics sends nothing. Change \"off\" to \"on\" to send error reports to mod authors.\n";
    write_file(path, text, strlen(text));
}

#ifdef _WIN32
static const wchar_t NOTICE_TEXT[] =
    L"A mod you installed uses Rainbow Analytics to send its author error reports, so they can fix "
    L"the bugs you run into.\n\n"
    L"Sent when one of those mods hits an error: the error and where in the mod it happened, the game "
    L"and UE4SS versions, your list of installed mods, your Windows version, and a random id made for "
    L"this install. Mods may also send gameplay events they choose, like settings used.\n\n"
    L"Never sent: your name, Steam id, save files, or anything outside these mods.\n\n"
    L"OK sends reports from now on. Cancel turns them off. You can change this any time in "
    L"Mods\\RainbowAnalytics\\relay\\consent.txt (on / off).";
#endif

/* Asks once; returns the answer */
static int ask_player(void) {
#ifdef _WIN32
    int answer = MessageBoxW(NULL, NOTICE_TEXT, L"Rainbow Analytics: error reports for mod authors",
                             MB_OKCANCEL | MB_ICONINFORMATION | MB_TOPMOST | MB_SETFOREGROUND);
    int on = answer == IDOK;
#else
    int on = 1; /* the CLI build stands in for a player who pressed OK */
#endif
    set_consent(on);
    return on;
}

/* ─── HTTP ──────────────────────────────────────────────── */

typedef struct { int status; int retry_after; char body[MAX_REPLY]; } reply_t;

#ifdef _WIN32
static int http_post(const char *url, const char *body, size_t len, reply_t *r) {
    wchar_t wurl[1024]; to_wide(url, wurl, 1024);
    URL_COMPONENTS uc; memset(&uc, 0, sizeof uc); uc.dwStructSize = sizeof uc;
    wchar_t host[256], path[768];
    uc.lpszHostName = host; uc.dwHostNameLength = 256;
    uc.lpszUrlPath = path; uc.dwUrlPathLength = 768;
    if (!WinHttpCrackUrl(wurl, 0, 0, &uc)) return 0;
    HINTERNET s = WinHttpOpen(L"rainbow-relay/" RAINBOW_RELAY_VERSION, WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
                              WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!s) s = WinHttpOpen(L"rainbow-relay/" RAINBOW_RELAY_VERSION, WINHTTP_ACCESS_TYPE_DEFAULT_PROXY,
                            WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!s) return 0;
    WinHttpSetTimeouts(s, 10000, 10000, 15000, 15000);
    int ok = 0;
    HINTERNET c = WinHttpConnect(s, host, uc.nPort, 0);
    HINTERNET q = c ? WinHttpOpenRequest(c, L"POST", path, NULL, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES,
                                         uc.nScheme == INTERNET_SCHEME_HTTPS ? WINHTTP_FLAG_SECURE : 0) : NULL;
    if (q && WinHttpSendRequest(q, L"Content-Type: application/json\r\n", (DWORD)-1L, (LPVOID)body, (DWORD)len, (DWORD)len, 0) &&
        WinHttpReceiveResponse(q, NULL)) {
        DWORD status = 0, size = sizeof status;
        WinHttpQueryHeaders(q, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &status, &size, WINHTTP_NO_HEADER_INDEX);
        r->status = (int)status;
        DWORD retry = 0; size = sizeof retry;
        if (WinHttpQueryHeaders(q, WINHTTP_QUERY_RETRY_AFTER | WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_HEADER_NAME_BY_INDEX, &retry, &size, WINHTTP_NO_HEADER_INDEX))
            r->retry_after = (int)retry;
        DWORD got = 0, total = 0;
        while (total < MAX_REPLY - 1 && WinHttpReadData(q, r->body + total, MAX_REPLY - 1 - total, &got) && got > 0) total += got;
        r->body[total] = 0;
        ok = 1;
    }
    if (q) WinHttpCloseHandle(q);
    if (c) WinHttpCloseHandle(c);
    WinHttpCloseHandle(s);
    return ok;
}
#else
/* Plain http:// for the tests (the Windows builds use WinHTTP, with TLS) */
static int http_post(const char *url, const char *body, size_t len, reply_t *r) {
    if (strncmp(url, "http://", 7) != 0) return 0;
    char host[256] = {0}, port[8] = "80";
    const char *p = url + 7, *path = strchr(p, '/');
    if (!path) return 0;
    const char *colon = memchr(p, ':', (size_t)(path - p));
    size_t hl = (size_t)((colon ? colon : path) - p);
    if (hl >= sizeof host) return 0;
    memcpy(host, p, hl);
    if (colon) snprintf(port, sizeof port, "%.*s", (int)(path - colon - 1), colon + 1);
    struct addrinfo hints, *res;
    memset(&hints, 0, sizeof hints); hints.ai_socktype = SOCK_STREAM;
    if (getaddrinfo(host, port, &hints, &res) != 0) return 0;
    int fd = socket(res->ai_family, res->ai_socktype, res->ai_protocol);
    if (fd < 0 || connect(fd, res->ai_addr, res->ai_addrlen) != 0) { if (fd >= 0) close(fd); freeaddrinfo(res); return 0; }
    freeaddrinfo(res);
    char head[1024];
    int n = snprintf(head, sizeof head, "POST %s HTTP/1.1\r\nHost: %s:%s\r\nContent-Type: application/json\r\n"
                     "Content-Length: %zu\r\nConnection: close\r\nUser-Agent: rainbow-relay/" RAINBOW_RELAY_VERSION "\r\n\r\n", path, host, port, len);
    send(fd, head, (size_t)n, 0);
    for (size_t sent = 0; sent < len;) { ssize_t k = send(fd, body + sent, len - sent, 0); if (k <= 0) break; sent += (size_t)k; }
    static char in[MAX_REPLY * 2];
    size_t total = 0; ssize_t k;
    while (total < sizeof in - 1 && (k = recv(fd, in + total, sizeof in - 1 - total, 0)) > 0) total += (size_t)k;
    close(fd);
    in[total] = 0;
    if (sscanf(in, "HTTP/%*s %d", &r->status) != 1) return 0;
    char *end = strstr(in, "\r\n\r\n");
    if (!end) return 0;
    *end = 0;
    for (char *h = in; *h; h++) *h = (char)tolower((unsigned char)*h);
    char *ra = strstr(in, "\r\nretry-after:");
    if (ra) r->retry_after = atoi(ra + 14);
    char *b = end + 4;
    if (strstr(in, "transfer-encoding: chunked")) {
        size_t out = 0;
        for (;;) {
            long size = strtol(b, &b, 16);
            if (size <= 0) break;
            b = strstr(b, "\r\n"); if (!b) break; b += 2;
            if (out + (size_t)size >= MAX_REPLY) break;
            memcpy(r->body + out, b, (size_t)size); out += (size_t)size; b += size + 2;
        }
        r->body[out] = 0;
    } else {
        snprintf(r->body, MAX_REPLY, "%s", b);
    }
    return 1;
}
#endif

/* ─── Requests ──────────────────────────────────────────── */

static const char *header(const char *text, const char *name, char *out, size_t n) {
    char needle[40];
    snprintf(needle, sizeof needle, "\n%s:", name);
    const char *p = strstr(text, needle);
    const char *body = strstr(text, "\n\n");
    if (!p || (body && p > body)) return NULL;
    p += strlen(needle);
    while (*p == ' ') p++;
    size_t i = 0;
    while (*p && *p != '\n' && *p != '\r' && i + 1 < n) out[i++] = *p++;
    out[i] = 0;
    return out;
}

static int valid_key(const char *key) {
    if (strlen(key) != 36 || strncmp(key, "rbm_", 4) != 0) return 0;
    for (int i = 4; i < 36; i++) if (!isxdigit((unsigned char)key[i]) || isupper((unsigned char)key[i])) return 0;
    return 1;
}

static int valid_channel(const char *c) {
    if (!*c || strlen(c) >= 96) return 0;
    for (; *c; c++) if (!isalnum((unsigned char)*c) && *c != '-' && *c != '_') return 0;
    return 1;
}

static const char *last_id(const char *channel) {
    for (int i = 0; i < g_done_count; i++) if (strcmp(g_done[i].channel, channel) == 0) return g_done[i].id;
    return NULL;
}

static void remember(const char *channel, const char *id) {
    for (int i = 0; i < g_done_count; i++)
        if (strcmp(g_done[i].channel, channel) == 0) { snprintf(g_done[i].id, sizeof g_done[i].id, "%s", id); return; }
    if (g_done_count < MAX_CHANNELS) {
        snprintf(g_done[g_done_count].channel, sizeof g_done[0].channel, "%s", channel);
        snprintf(g_done[g_done_count].id, sizeof g_done[0].id, "%s", id);
        g_done_count++;
    }
}

static void write_response(const char *channel, const char *id, const reply_t *r) {
    char path[MAX_PATH_BYTES];
    snprintf(path, sizeof path, "%s%s.response", g_dir, channel);
    size_t blen = strlen(r->body);
    char *out = (char *)malloc(blen + 256);
    if (!out) return;
    int n = snprintf(out, blen + 256, "RAINBOW-RELAY 1\nid: %s\nstatus: %d\n", id, r->status);
    if (r->retry_after > 0) n += snprintf(out + n, blen + 256 - n, "retry-after: %d\n", r->retry_after);
    n += snprintf(out + n, blen + 256 - n, "\n%s", r->body);
    write_file(path, out, (size_t)n);
    free(out);
}

/* One request file: send it if it's whole, new and well-formed. Returns 1 if it sent. */
static int handle(const char *channel) {
    char path[MAX_PATH_BYTES];
    snprintf(path, sizeof path, "%s%s.request", g_dir, channel);
    long size = 0;
    char *text = read_file(path, &size);
    if (!text) return 0;
    int sent = 0;
    char id[64], key[64], length[24];
    const char *body = strstr(text, "\n\n");
    if (strncmp(text, "RAINBOW-RELAY 1", 15) == 0 && body && header(text, "id", id, sizeof id) &&
        header(text, "key", key, sizeof key) && header(text, "length", length, sizeof length)) {
        body += 2;
        long want = atol(length);
        const char *seen = last_id(channel);
        if ((!seen || strcmp(seen, id) != 0) && valid_key(key) && want == size - (long)(body - text) &&
            want > 0 && want <= MAX_BODY && body[0] == '[') {
            char url[700];
            size_t sl = strlen(g_server);
            while (sl > 0 && g_server[sl - 1] == '/') sl--;
            snprintf(url, sizeof url, "%.*s/v2/%s/events", (int)sl, g_server, key);
            reply_t *r = (reply_t *)calloc(1, sizeof(reply_t));
            if (r) {
                if (!http_post(url, body, (size_t)want, r)) { r->status = 0; r->body[0] = 0; }
                write_response(channel, id, r);
                remember(channel, id);
                free(r);
                sent = 1;
            }
        }
        /* A length that doesn't match yet means Lua is still writing: try again next pass */
    }
    free(text);
    return sent;
}

/* Seed the ids already answered (a restarted helper mustn't send a request twice) */
static void seed_from_response(const char *channel) {
    char path[MAX_PATH_BYTES], id[64];
    snprintf(path, sizeof path, "%s%s.response", g_dir, channel);
    char *text = read_file(path, NULL);
    if (text && header(text, "id", id, sizeof id)) remember(channel, id);
    free(text);
}

/* Every <channel>.request in the relay folder, once. Returns the number sent. */
static int pass(void) {
    char channels[MAX_CHANNELS][96];
    int count = 0;
#ifdef _WIN32
    wchar_t pattern[MAX_PATH_BYTES]; char pat[MAX_PATH_BYTES];
    snprintf(pat, sizeof pat, "%s*.request", g_dir);
    to_wide(pat, pattern, MAX_PATH_BYTES);
    WIN32_FIND_DATAW fd;
    HANDLE h = FindFirstFileW(pattern, &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            char name[MAX_PATH_BYTES];
            WideCharToMultiByte(CP_UTF8, 0, fd.cFileName, -1, name, sizeof name, NULL, NULL);
            size_t l = strlen(name);
            if (l > 8 && strcmp(name + l - 8, ".request") == 0 && count < MAX_CHANNELS) {
                name[l - 8] = 0;
                if (valid_channel(name)) snprintf(channels[count++], 96, "%s", name);
            }
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
#else
    DIR *d = opendir(g_dir);
    if (d) {
        struct dirent *e;
        while ((e = readdir(d)) && count < MAX_CHANNELS) {
            size_t l = strlen(e->d_name);
            if (l > 8 && strcmp(e->d_name + l - 8, ".request") == 0) {
                char name[256];
                snprintf(name, sizeof name, "%.*s", (int)(l - 8), e->d_name);
                if (valid_channel(name)) snprintf(channels[count++], 96, "%s", name);
            }
        }
        closedir(d);
    }
#endif
    if (count == 0) return 0;
    if (g_needs_notice) {
        int c = consent_state();
        if (c == -1) c = ask_player();
        if (c != 1) return 0; /* off: the Lua side reads consent.txt and stops queueing */
    }
    int sent = 0;
    for (int i = 0; i < count; i++) {
        if (!last_id(channels[i])) seed_from_response(channels[i]);
        sent += handle(channels[i]);
    }
    return sent;
}

/* ─── What the Lua side can't find out itself ───────────── */

static void write_host_info(void) {
    char path[MAX_PATH_BYTES], text[2048];
    char version[64] = "";
#ifdef _WIN32
    wchar_t exe[MAX_PATH];
    GetModuleFileNameW(NULL, exe, MAX_PATH);
    DWORD ignored = 0, size = GetFileVersionInfoSizeW(exe, &ignored);
    if (size > 0) {
        void *data = malloc(size);
        VS_FIXEDFILEINFO *info = NULL; UINT len = 0;
        if (data && GetFileVersionInfoW(exe, 0, size, data) && VerQueryValueW(data, L"\\", (LPVOID *)&info, &len) && info)
            snprintf(version, sizeof version, "%u.%u.%u.%u", HIWORD(info->dwFileVersionMS), LOWORD(info->dwFileVersionMS),
                     HIWORD(info->dwFileVersionLS), LOWORD(info->dwFileVersionLS));
        free(data);
    }
#endif
#ifdef RAINBOW_RELAY_CLI
    snprintf(version, sizeof version, "test");
#endif
    int n = snprintf(text, sizeof text, "RAINBOW-RELAY 1\nrelay: " RAINBOW_RELAY_VERSION "\ngame_version: %s\n", version);
    snprintf(path, sizeof path, "%shost.txt", g_dir);
    write_file(path, text, (size_t)n);
}

#ifdef RAINBOW_UE4SS
/* UE4SS Lua can't list folders: the helper lists the mods it can see for the mod list */
static void write_mod_list(const char *mods_dir, const char *paks_dir) {
    char out[32768]; size_t n = 0;
    n += (size_t)snprintf(out + n, sizeof out - n, "RAINBOW-RELAY 1\n\n");
    const char *dirs[2] = { mods_dir, paks_dir };
    for (int pass_i = 0; pass_i < 2; pass_i++) {
        char pat[MAX_PATH_BYTES]; wchar_t pattern[MAX_PATH_BYTES];
        snprintf(pat, sizeof pat, "%s*", dirs[pass_i]);
        to_wide(pat, pattern, MAX_PATH_BYTES);
        WIN32_FIND_DATAW fd;
        HANDLE h = FindFirstFileW(pattern, &fd);
        if (h == INVALID_HANDLE_VALUE) continue;
        do {
            char name[512];
            WideCharToMultiByte(CP_UTF8, 0, fd.cFileName, -1, name, sizeof name, NULL, NULL);
            if (name[0] == '.') continue;
            int is_dir = (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) != 0;
            if (pass_i == 0 && is_dir && strcmp(name, "shared") != 0 && n + 600 < sizeof out)
                n += (size_t)snprintf(out + n, sizeof out - n, "ue4ss %s\n", name);
            size_t l = strlen(name);
            if (pass_i == 1 && !is_dir && l > 4 && _stricmp(name + l - 4, ".pak") == 0 && n + 600 < sizeof out)
                n += (size_t)snprintf(out + n, sizeof out - n, "pak %.*s\n", (int)(l - 4), name);
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    char path[MAX_PATH_BYTES];
    snprintf(path, sizeof path, "%smods.txt", g_dir);
    write_file(path, out, n);
}
#endif

#ifdef _WIN32
static void relay_loop(void) {
    write_host_info();
    while (g_running) {
        int sent = pass();
        sleep_ms(sent ? 100 : 500);
    }
}
#endif

/* ─── Entry points ──────────────────────────────────────── */

#ifdef _WIN32
static volatile LONG g_started = 0;
static HMODULE g_module = NULL;

static void setup(void);

/* Everything past creating this thread happens here, outside the loader lock DllMain holds */
static DWORD WINAPI relay_thread(LPVOID unused) {
    (void)unused;
    setup();
    relay_loop();
    return 0;
}

static void dll_dir(char *out, size_t n) {
    wchar_t w[MAX_PATH];
    GetModuleFileNameW(g_module, w, MAX_PATH);
    wchar_t *slash = wcsrchr(w, L'\\');
    if (slash) slash[1] = 0;
    WideCharToMultiByte(CP_UTF8, 0, w, -1, out, (int)n, NULL, NULL);
}

static void start(void) {
    if (InterlockedCompareExchange(&g_started, 1, 0) != 0) return;
    g_running = 1;
    HANDLE t = CreateThread(NULL, 0, relay_thread, NULL, 0, NULL);
    if (t) CloseHandle(t);
}

static void setup(void) {
    char here[MAX_PATH_BYTES];
    dll_dir(here, sizeof here);
#if defined(RAINBOW_BG3)
    /* bin\NativeMods\RainbowAnalytics.ini; relay in the Script Extender folder Lua can write */
    snprintf(g_ini, sizeof g_ini, "%sRainbowAnalytics.ini", here);
    wchar_t *local = NULL;
    char base[MAX_PATH_BYTES] = "";
    if (SHGetKnownFolderPath(&FOLDERID_LocalAppData, 0, NULL, &local) == S_OK) {
        WideCharToMultiByte(CP_UTF8, 0, local, -1, base, sizeof base, NULL, NULL);
        CoTaskMemFree(local);
    }
    snprintf(g_dir, sizeof g_dir, "%s\\Larian Studios\\Baldur's Gate 3\\Script Extender\\RainbowAnalytics\\relay\\", base);
#elif defined(RAINBOW_UE4SS)
    /* Mods\RainbowAnalytics\dlls\main.dll -> Mods\RainbowAnalytics\ */
    char mod[MAX_PATH_BYTES];
    snprintf(mod, sizeof mod, "%s", here);
    size_t l = strlen(mod);
    if (l > 5 && _stricmp(mod + l - 5, "dlls\\") == 0) mod[l - 5] = 0;
    snprintf(g_ini, sizeof g_ini, "%ssettings.ini", mod);
    snprintf(g_dir, sizeof g_dir, "%srelay\\", mod);
    g_needs_notice = 1;
#endif
    char server[512];
    if (ini_value("Server", server, sizeof server) && strncmp(server, "http", 4) == 0) snprintf(g_server, sizeof g_server, "%s", server);
    make_dirs(g_dir);
#if defined(RAINBOW_UE4SS)
    {
        char mods_dir[MAX_PATH_BYTES], paks[MAX_PATH_BYTES], exe_dir[MAX_PATH_BYTES];
        snprintf(mods_dir, sizeof mods_dir, "%s", mod);
        size_t ml = strlen(mods_dir);
        if (ml > 1) { mods_dir[ml - 1] = 0; char *s = strrchr(mods_dir, '\\'); if (s) s[1] = 0; }
        wchar_t w[MAX_PATH];
        GetModuleFileNameW(NULL, w, MAX_PATH);
        WideCharToMultiByte(CP_UTF8, 0, w, -1, exe_dir, sizeof exe_dir, NULL, NULL);
        char *s = strrchr(exe_dir, '\\'); if (s) s[1] = 0;
        /* <Game>\Phoenix\Binaries\Win64\ -> <Game>\Phoenix\Content\Paks\~mods\ */
        snprintf(paks, sizeof paks, "%s..\\..\\Content\\Paks\\~mods\\", exe_dir);
        write_mod_list(mods_dir, paks);
    }
#endif
}

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = inst;
        DisableThreadLibraryCalls(inst);
#if defined(RAINBOW_BG3)
        /* Native Mod Loader only loads the dll; a new thread starts once loading is done */
        start();
#endif
    } else if (reason == DLL_PROCESS_DETACH) {
        g_running = 0;
    }
    return TRUE;
}

#if defined(RAINBOW_BG3)
/* Yet Another BG3 Native Mod Loader calls Init() after loading; Native Mod Loader doesn't */
__declspec(dllexport) void Init(void) { start(); }
#endif

#if defined(RAINBOW_UE4SS)
/* UE4SS C++ mod entry points. Returning no mod object keeps this dll independent of UE4SS's
 * C++ classes (and so of its version); UE4SS skips every callback for a mod it didn't get. */
__declspec(dllexport) void *start_mod(void) { start(); return NULL; }
__declspec(dllexport) void uninstall_mod(void *mod) { (void)mod; }
#endif

#endif /* _WIN32 */

#ifdef RAINBOW_RELAY_CLI
int main(int argc, char **argv) {
    if (argc < 3) {
        fprintf(stderr, "usage: rainbow-relay <relay folder> <server> [--once] [--consent ask|on|off]\n");
        return 2;
    }
    snprintf(g_dir, sizeof g_dir, "%s/", argv[1]);
    snprintf(g_ini, sizeof g_ini, "%s/../settings.ini", argv[1]);
    /* "-": the server named in settings.ini beside the relay folder, as the dlls read it */
    if (strcmp(argv[2], "-") != 0) snprintf(g_server, sizeof g_server, "%s", argv[2]);
    else ini_value("Server", g_server, sizeof g_server);
    int once = 0;
    for (int i = 3; i < argc; i++) {
        if (strcmp(argv[i], "--once") == 0) once = 1;
        if (strcmp(argv[i], "--consent") == 0 && i + 1 < argc) {
            const char *c = argv[++i];
            g_needs_notice = 1;
            if (strcmp(c, "on") == 0) set_consent(1);
            if (strcmp(c, "off") == 0) set_consent(0);
        }
    }
    make_dirs(g_dir);
    if (once) { write_host_info(); printf("sent %d\n", pass()); return 0; }
    /* Runs until <relay folder>/stop exists */
    char stop[MAX_PATH_BYTES];
    snprintf(stop, sizeof stop, "%sstop", g_dir);
    write_host_info();
    g_running = 1;
    for (;;) {
        FILE *f = fopen(stop, "rb");
        if (f) { fclose(f); remove(stop); break; }
        int sent = pass();
        sleep_ms(sent ? 20 : 100);
    }
    return 0;
}
#endif
