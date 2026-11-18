// GDCompanionExt.dll - small extension module for the Linux fork of GDCompanion, loaded into Grim Dawn next to the official bridge.
// It does NOT use any C++ type of the game (no std::string, no exceptions across the boundary), so it can be built with MinGW.
//
// Pets invincible: the game asks Character::IsInvincible (virtual, slot found at run time) before it subtracts life. Player overrides it (that is what the
// official Gameplay Assists hook), Pet inherits the base one. When switched on, the entry of the Pet object table is replaced by a function that answers "yes";
// switched off, the original entry is put back. Nothing in the game code is changed, only one table entry.
//
// Control: TCP 127.0.0.1:27632, one text line per command:   PING | STATUS | PETS 1 | PETS 0 | PROBE <vtable rva hex> | SHUTDOWN
//
// Map probe (read-only): PROBE looks through the committed memory of the game for objects whose first 8 bytes are the given table address (the game's map widget, whose
// table lies at exe base + rva) and prints some of their fields. Used to learn how the full map (M) differs from the minimap. It writes nothing and hooks nothing.
// Everything is looked up by exported name in Game.dll; if a name, the table layout or the slot does not match, nothing is patched and the answer says why.
//
// Build:  x86_64-w64-mingw32-g++ -shared -static -static-libgcc -static-libstdc++ -O2 -o GDCompanionExt.dll GDCompanionExt.cpp -lws2_32   (see build.sh)

#include <winsock2.h>
#include <windows.h>
#include <atomic>
#include <cstdio>
#include <cstring>
#include <cstdarg>
#include <cstdlib>

static const int kPort = 27632;
using IsInvincibleFn = bool(__fastcall*)(const void*);

static HMODULE g_self = nullptr;
static std::atomic<bool> g_stop{false};
static std::atomic<bool> g_enabled{false};
static void** g_slot = nullptr;        // address of the Pet table entry
static void* g_original = nullptr;     // Character::IsInvincible
static int g_slotIndex = -1;
static char g_initError[256] = "not initialised";
static bool g_ready = false;

static void Log(const char* format, ...)
{
    FILE* file = std::fopen("Z:\\tmp\\gdcompanion-ext.log", "a");
    if (!file) return;
    SYSTEMTIME t; GetLocalTime(&t);
    std::fprintf(file, "%02d:%02d:%02d ", t.wHour, t.wMinute, t.wSecond);
    va_list args; va_start(args, format); std::vfprintf(file, format, args); va_end(args);
    std::fputc('\n', file); std::fclose(file);
}

static bool __fastcall PetIsInvincible(const void* self)
{
    if (g_enabled.load(std::memory_order_relaxed)) return true;
    return reinterpret_cast<IsInvincibleFn>(g_original)(self);
}

static bool InImage(HMODULE module, const void* pointer)
{
    auto base = reinterpret_cast<const unsigned char*>(module);
    auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    auto p = reinterpret_cast<const unsigned char*>(pointer);
    return p >= base && p < base + nt->OptionalHeader.SizeOfImage;
}

static bool Init()
{
    HMODULE game = GetModuleHandleA("Game.dll");
    if (!game) { std::snprintf(g_initError, sizeof(g_initError), "Game.dll is not loaded"); return false; }
    void* characterInvincible = reinterpret_cast<void*>(GetProcAddress(game, "?IsInvincible@Character@GAME@@UEBA_NXZ"));
    void* playerInvincible = reinterpret_cast<void*>(GetProcAddress(game, "?IsInvincible@Player@GAME@@UEBA_NXZ"));
    void** petTable = reinterpret_cast<void**>(GetProcAddress(game, "??_7Pet@GAME@@6BObject@1@@"));
    void** playerTable = reinterpret_cast<void**>(GetProcAddress(game, "??_7Player@GAME@@6BObject@1@@"));
    if (!characterInvincible || !playerInvincible || !petTable || !playerTable)
    { std::snprintf(g_initError, sizeof(g_initError), "export missing (IsInvincible %p/%p, Pet table %p, Player table %p)", characterInvincible, playerInvincible, (void*)petTable, (void*)playerTable); return false; }
    int found = -1, count = 0;
    for (int i = 0; i < 700; ++i)
    {
        if (!InImage(game, petTable[i])) break;
        if (petTable[i] == characterInvincible) { found = i; ++count; }
    }
    if (count != 1) { std::snprintf(g_initError, sizeof(g_initError), "Pet table: Character::IsInvincible found %d times", count); return false; }
    if (playerTable[found] != playerInvincible) { std::snprintf(g_initError, sizeof(g_initError), "Player table slot %d does not hold Player::IsInvincible", found); return false; }
    g_slot = &petTable[found]; g_slotIndex = found; g_original = characterInvincible;
    std::snprintf(g_initError, sizeof(g_initError), "ok");
    Log("init ok: Pet table %p, slot %d, original %p", (void*)petTable, found, characterInvincible);
    return true;
}

static bool WriteSlot(void* value)
{
    DWORD old = 0;
    if (!VirtualProtect(g_slot, sizeof(void*), PAGE_READWRITE, &old)) return false;
    *reinterpret_cast<void* volatile*>(g_slot) = value;
    DWORD ignore = 0; VirtualProtect(g_slot, sizeof(void*), old, &ignore);
    return true;
}

static bool SetPets(bool on)
{
    if (!g_ready) return false;
    if (!WriteSlot(on ? reinterpret_cast<void*>(&PetIsInvincible) : g_original)) return false;
    g_enabled = on;
    Log("pets invincible: %s", on ? "ON" : "OFF");
    return true;
}

static void Reply(SOCKET client, const char* text);

// ---- map probe -------------------------------------------------------------------------------------------------------------------------------
static bool ReadMem(const void* from, void* to, size_t size)
{
    SIZE_T got = 0;
    return ReadProcessMemory(GetCurrentProcess(), from, to, size, &got) && got == size;
}

static void AppendDump(char* out, size_t cap, const unsigned char* object, size_t from, size_t to)
{
    for (size_t offset = from; offset + 4 <= to; offset += 4)
    {
        unsigned int raw = 0;
        if (!ReadMem(object + offset, &raw, 4)) continue;
        float f; std::memcpy(&f, &raw, 4);
        char item[64];
        if (raw == 0) continue;   // zeros are not interesting
        if (f > -1.0e7f && f < 1.0e7f && (f > 1.0e-4f || f < -1.0e-4f)) std::snprintf(item, sizeof(item), " %zx:%u/%g", offset, raw, f);
        else std::snprintf(item, sizeof(item), " %zx:%u", offset, raw);
        if (std::strlen(out) + std::strlen(item) + 2 < cap) std::strcat(out, item);
    }
}

static void Probe(SOCKET client, uintptr_t tableRva)
{
    HMODULE exe = GetModuleHandleA(nullptr);
    const uintptr_t table = reinterpret_cast<uintptr_t>(exe) + tableRva;
    char line[256];
    std::snprintf(line, sizeof(line), "PROBE exe=%p table=%p\n", (void*)exe, (void*)table); Reply(client, line);
    RECT rect{}; HWND window = GetForegroundWindow();
    if (window && GetClientRect(window, &rect)) { std::snprintf(line, sizeof(line), "WINDOW client=%ldx%ld\n", rect.right, rect.bottom); Reply(client, line); }
    SYSTEM_INFO info; GetSystemInfo(&info);
    unsigned char* address = static_cast<unsigned char*>(info.lpMinimumApplicationAddress);
    MEMORY_BASIC_INFORMATION region;
    int hits = 0; unsigned long long scanned = 0;
    static unsigned char chunk[1 << 20];
    while (address < static_cast<unsigned char*>(info.lpMaximumApplicationAddress) && VirtualQuery(address, &region, sizeof(region)) == sizeof(region))
    {
        const bool readable = region.State == MEM_COMMIT && !(region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) &&
            (region.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY));
        if (readable)
        {
            for (size_t done = 0; done < region.RegionSize; done += sizeof(chunk))
            {
                const size_t size = (region.RegionSize - done) < sizeof(chunk) ? region.RegionSize - done : sizeof(chunk);
                unsigned char* base = static_cast<unsigned char*>(region.BaseAddress) + done;
                if (!ReadMem(base, chunk, size)) continue;
                scanned += size;
                for (size_t i = 0; i + 8 <= size; i += 8)
                {
                    if (*reinterpret_cast<uintptr_t*>(chunk + i) != table) continue;
                    const unsigned char* object = base + i;
                    if (object >= chunk && object < chunk + sizeof(chunk)) continue;   // a copy of earlier data in our own buffer, not a game object
                    if (++hits > 12) break;
                    int mode = -1, camera = -1; unsigned char flag = 0xFF;
                    ReadMem(object + 0x38, &mode, 4); ReadMem(object + 0x161, &flag, 1); ReadMem(object + 0x170, &camera, 4);
                    std::snprintf(line, sizeof(line), "OBJ %p type=%s mode=%d flag=%u camera=%d\n", (void*)object,
                        region.Type == MEM_IMAGE ? "image" : region.Type == MEM_MAPPED ? "mapped" : "heap", mode, flag, camera);
                    Reply(client, line);
                    static char dump[6000];
                    dump[0] = 0; AppendDump(dump, sizeof(dump), object, 0x08, 0x80); Reply(client, "  A"); Reply(client, dump); Reply(client, "\n");
                    dump[0] = 0; AppendDump(dump, sizeof(dump), object, 0x160, 0x200); Reply(client, "  B"); Reply(client, dump); Reply(client, "\n");
                    dump[0] = 0; AppendDump(dump, sizeof(dump), object, 0xAA0, 0xB00); Reply(client, "  C"); Reply(client, dump); Reply(client, "\n");
                }
            }
        }
        address = static_cast<unsigned char*>(region.BaseAddress) + region.RegionSize;
    }
    std::snprintf(line, sizeof(line), "SCANNED %llu MB, objects found: %d\nEND\n", scanned >> 20, hits > 12 ? 12 : hits); Reply(client, line);
}

static void Reply(SOCKET client, const char* text) { send(client, text, static_cast<int>(std::strlen(text)), 0); }

static void Handle(SOCKET client, char* line)
{
    char answer[400];
    if (!std::strcmp(line, "PING") || !std::strcmp(line, "STATUS"))
    {
        if (!g_ready) { g_ready = Init(); }
        if (g_ready) std::snprintf(answer, sizeof(answer), "PONG EXT 1 slot=%d pets=%d\n", g_slotIndex, g_enabled.load() ? 1 : 0);
        else std::snprintf(answer, sizeof(answer), "PONG EXT 0 %s\n", g_initError);
    }
    else if (!std::strcmp(line, "PETS 1") || !std::strcmp(line, "PETS 0"))
    {
        if (!g_ready) g_ready = Init();
        if (!g_ready) std::snprintf(answer, sizeof(answer), "ERROR %s\n", g_initError);
        else if (!SetPets(line[5] == '1')) std::snprintf(answer, sizeof(answer), "ERROR PATCH_FAILED\n");
        else std::snprintf(answer, sizeof(answer), "OK PETS %c\n", line[5]);
    }
    else if (!std::strncmp(line, "PROBE ", 6))
    {
        const unsigned long long rva = std::strtoull(line + 6, nullptr, 16);
        if (rva == 0 || rva > 0x10000000ULL) std::snprintf(answer, sizeof(answer), "ERROR BAD_RVA\nEND\n");
        else { Probe(client, static_cast<uintptr_t>(rva)); return; }
    }
    else if (!std::strcmp(line, "SHUTDOWN"))
    {
        if (g_ready) SetPets(false);
        g_stop = true;
        std::snprintf(answer, sizeof(answer), "OK SHUTDOWN\n");
    }
    else std::snprintf(answer, sizeof(answer), "ERROR UNKNOWN_COMMAND\n");
    Reply(client, answer);
}

static DWORD WINAPI Server(LPVOID)
{
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return 1;
    SOCKET listener = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    int yes = 1; setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, reinterpret_cast<const char*>(&yes), sizeof(yes));
    sockaddr_in address{}; address.sin_family = AF_INET; address.sin_port = htons(kPort); address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    if (bind(listener, reinterpret_cast<sockaddr*>(&address), sizeof(address)) != 0 || listen(listener, 4) != 0)
    { Log("bind/listen failed: %d", WSAGetLastError()); closesocket(listener); WSACleanup(); return 2; }
    Log("listening on 127.0.0.1:%d", kPort);
    while (!g_stop)
    {
        fd_set set; FD_ZERO(&set); FD_SET(listener, &set);
        timeval timeout{0, 500000};
        if (select(0, &set, nullptr, nullptr, &timeout) <= 0) continue;
        SOCKET client = accept(listener, nullptr, nullptr);
        if (client == INVALID_SOCKET) continue;
        DWORD receiveTimeout = 2000; setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&receiveTimeout), sizeof(receiveTimeout));
        char buffer[128]; int length = recv(client, buffer, sizeof(buffer) - 1, 0);
        if (length > 0)
        {
            buffer[length] = 0;
            for (char* p = buffer; *p; ++p) if (*p == '\r' || *p == '\n') { *p = 0; break; }
            Handle(client, buffer);
        }
        closesocket(client);
    }
    closesocket(listener); WSACleanup();
    Log("server stopped; unloading");
    FreeLibraryAndExitThread(g_self, 0);
    return 0;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_self = instance;
        DisableThreadLibraryCalls(instance);
        HANDLE thread = CreateThread(nullptr, 0, Server, nullptr, 0, nullptr);   // all work happens in this thread, not under the loader lock
        if (thread) CloseHandle(thread);
    }
    return TRUE;
}
