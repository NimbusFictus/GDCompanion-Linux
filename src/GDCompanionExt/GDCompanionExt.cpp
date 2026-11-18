// GDCompanionExt.dll - small extension module for the Linux fork of GDCompanion, loaded into Grim Dawn next to the official bridge.
// It does NOT use any C++ type of the game (no std::string, no exceptions across the boundary), so it can be built with MinGW.
//
// Pets invincible: the game asks Character::IsInvincible (virtual, slot found at run time) before it subtracts life. Player overrides it (that is what the
// official Gameplay Assists hook), Pet inherits the base one. When switched on, the entry of the Pet object table is replaced by a function that answers "yes";
// switched off, the original entry is put back. Nothing in the game code is changed, only one table entry.
//
// Control: TCP 127.0.0.1:27632, one text line per command:   PING | STATUS | PETS 1 | PETS 0 | SHUTDOWN
// Everything is looked up by exported name in Game.dll; if a name, the table layout or the slot does not match, nothing is patched and the answer says why.
//
// Build:  x86_64-w64-mingw32-g++ -shared -static -static-libgcc -static-libstdc++ -O2 -o GDCompanionExt.dll GDCompanionExt.cpp -lws2_32   (see build.sh)

#include <winsock2.h>
#include <windows.h>
#include <atomic>
#include <cstdio>
#include <cstring>
#include <cstdarg>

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
