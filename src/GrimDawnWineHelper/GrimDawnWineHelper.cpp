// GrimDawnWineHelper.exe: the only Windows-side piece of the Linux port.
// Runs inside the same Wine/Proton prefix as Grim Dawn (build: x86_64-w64-mingw32-g++, see build.sh).
// It does NOT touch any game structure: it loads GrimDawnBridge.dll (the official file with this fork's binary patches, see linux-scripts/patch-bridge-build-20261113.py) and forwards bytes.
//
//   GrimDawnWineHelper.exe status
//        prints "PID <n>" of Grim Dawn.exe and "BRIDGE loaded|not loaded"; exit 0 = game found, 2 = game not found.
//   GrimDawnWineHelper.exe inject <path-to-GrimDawnBridge.dll>
//        loads the DLL into Grim Dawn.exe (CreateRemoteThread + LoadLibraryW). Loading the bridge a second time is NOT harmless (the reference count goes to 2, a later unload leaves the DLL mapped
//        without its hooks and without a pipe until the game restarts), so for GrimDawnBridge*.dll the helper does nothing when the bridge is already loaded and exits with 10.
//   GrimDawnWineHelper.exe relay <tcp-port>
//        listens on 127.0.0.1:<port> and forwards every byte between the connecting Linux client and the
//        bridge's named pipe \\.\pipe\GrimDawnCompanion.<pid> (the official bridge speaks only that pipe).
//        One client at a time. Ends when Grim Dawn.exe is gone.
//
// Exit codes: 0 ok, 1 usage, 2 game not found, 3 OpenProcess, 4 VirtualAllocEx, 5 WriteProcessMemory,
//             6 LoadLibraryW address, 7 CreateRemoteThread, 8 LoadLibraryW failed, 9 socket error, 10 bridge already loaded (nothing done), 11 LoadLibraryW did not finish in 15 s,
//             12 module list of the game unreadable (nothing done), 13 the game is the 32-bit version (nothing done).

#include <winsock2.h>
#include <windows.h>
#include <tlhelp32.h>
#include <cstdio>
#include <cwchar>
#include <cstring>
#include <cstdlib>
#include <atomic>

static const wchar_t* kGameExe = L"Grim Dawn.exe";

static DWORD FindGamePid()
{
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return 0;
    PROCESSENTRY32W pe;
    std::memset(&pe, 0, sizeof(pe));
    pe.dwSize = sizeof(pe);
    DWORD pid = 0;
    if (Process32FirstW(snap, &pe))
    {
        do
        {
            if (_wcsicmp(pe.szExeFile, kGameExe) == 0) { pid = pe.th32ProcessID; break; }
        } while (Process32NextW(snap, &pe));
    }
    CloseHandle(snap);
    return pid;
}

// 1 = a bridge copy is in the game, 0 = none, -1 = the module list could not be read (the caller must NOT treat that as "not loaded": a second LoadLibrary can never be unloaded again)
static int BridgeLoaded(DWORD pid)
{
    HANDLE snap = INVALID_HANDLE_VALUE;
    for (int attempt = 0; attempt < 5; attempt++)
    {   // a game that just started can answer ERROR_PARTIAL_COPY for a moment
        snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (snap != INVALID_HANDLE_VALUE) break;
        Sleep(200);
    }
    if (snap == INVALID_HANDLE_VALUE) return -1;
    MODULEENTRY32W me;
    std::memset(&me, 0, sizeof(me));
    me.dwSize = sizeof(me);
    int found = 0;
    if (Module32FirstW(snap, &me))
    {
        do
        {
            if (_wcsnicmp(me.szModule, L"GrimDawnBridge", 14) == 0) { found = 1; break; }   // the client loads a copy named GrimDawnBridge_<pid>.dll from a spaceless path: match the prefix
        } while (Module32NextW(snap, &me));
    }
    else found = -1;
    CloseHandle(snap);
    return found;
}

static int Status()
{
    DWORD pid = FindGamePid();
    if (pid == 0) { std::fprintf(stderr, "Grim Dawn.exe not found\n"); return 2; }
    std::printf("PID %lu\nBRIDGE %s\n", pid, [&]{ int l = BridgeLoaded(pid); return l > 0 ? "loaded" : l == 0 ? "not loaded" : "unknown"; }());
    return 0;
}

static int Inject(const char* dllPathUtf8, bool skipLoadedCheck)
{
    wchar_t dllPath[MAX_PATH];
    if (MultiByteToWideChar(CP_UTF8, 0, dllPathUtf8, -1, dllPath, MAX_PATH) == 0) { std::fprintf(stderr, "bad path\n"); return 1; }

    DWORD pid = FindGamePid();
    if (pid == 0) { std::fprintf(stderr, "Grim Dawn.exe not found\n"); return 2; }
    std::printf("Found Grim Dawn.exe (PID %lu)\n", pid);
    {   // the bridge only once: a second LoadLibrary raises its reference count and it can never be unloaded again
        const wchar_t* name = std::wcsrchr(dllPath, L'\\'); name = name ? name + 1 : dllPath; const wchar_t* slash = std::wcsrchr(name, L'/'); if (slash) name = slash + 1;
        if (!skipLoadedCheck && _wcsnicmp(name, L"GrimDawnBridge", 14) == 0)   // skipLoadedCheck: the app read /proc/<pid>/maps itself and knows the bridge is not in the game
        {
            int loaded = BridgeLoaded(pid);
            if (loaded > 0) { std::printf("bridge already loaded, not loading it again\n"); return 10; }
            if (loaded < 0) { std::fprintf(stderr, "could not read the module list of the game, not loading the bridge (it might be loaded already)\n"); return 12; }
        }
    }

    HANDLE process = OpenProcess(PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ, FALSE, pid);
    if (!process) { std::fprintf(stderr, "OpenProcess failed: %lu\n", GetLastError()); return 3; }
    BOOL wow64 = FALSE;
    if (IsWow64Process(process, &wow64) && wow64)
    {   // the address of LoadLibraryW below is a 64-bit one: starting a thread there would crash the 32-bit game
        std::fprintf(stderr, "this is the 32-bit Grim Dawn (x86 Legacy): start the normal 64-bit version\n"); CloseHandle(process); return 13;
    }

    SIZE_T bytes = (std::wcslen(dllPath) + 1) * sizeof(wchar_t);
    void* remote = VirtualAllocEx(process, nullptr, bytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!remote) { std::fprintf(stderr, "VirtualAllocEx failed: %lu\n", GetLastError()); CloseHandle(process); return 4; }

    SIZE_T written = 0;
    if (!WriteProcessMemory(process, remote, dllPath, bytes, &written) || written != bytes)
    {
        std::fprintf(stderr, "WriteProcessMemory failed: %lu\n", GetLastError());
        VirtualFreeEx(process, remote, 0, MEM_RELEASE); CloseHandle(process); return 5;
    }

    FARPROC loadLibrary = GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "LoadLibraryW");
    if (!loadLibrary) { std::fprintf(stderr, "LoadLibraryW not found\n"); VirtualFreeEx(process, remote, 0, MEM_RELEASE); CloseHandle(process); return 6; }

    HANDLE thread = CreateRemoteThread(process, nullptr, 0, reinterpret_cast<LPTHREAD_START_ROUTINE>(loadLibrary), remote, 0, nullptr);
    if (!thread) { std::fprintf(stderr, "CreateRemoteThread failed: %lu\n", GetLastError()); VirtualFreeEx(process, remote, 0, MEM_RELEASE); CloseHandle(process); return 7; }

    if (WaitForSingleObject(thread, 15000) != WAIT_OBJECT_0)
    {   // not finished: GetExitCodeThread would give STILL_ACTIVE (259), which looks like a module handle. The remote string stays allocated on purpose, the thread may still read it.
        std::fprintf(stderr, "LoadLibraryW did not finish within 15 seconds: the DLL is not confirmed as loaded\n");
        CloseHandle(thread); CloseHandle(process); return 11;
    }
    DWORD exitCode = 0;
    GetExitCodeThread(thread, &exitCode);   // low 32 bits of the module handle; 0 = load failed
    CloseHandle(thread);
    VirtualFreeEx(process, remote, 0, MEM_RELEASE);
    CloseHandle(process);
    if (exitCode == 0) { std::fprintf(stderr, "LoadLibraryW returned NULL: the DLL did not load\n"); return 8; }
    std::printf("DLL loaded (module handle low bits 0x%lx), bridge %s\n", exitCode, BridgeLoaded(pid) > 0 ? "present" : "NOT listed");
    return 0;
}

// ---------------------------------------------------------------- relay

struct Bridge
{
    SOCKET client = INVALID_SOCKET;
    HANDLE pipe = INVALID_HANDLE_VALUE;
    std::atomic<bool> closing{false};
    std::atomic<bool> abandoned{false};   // Serve gave up waiting for the reader: the reader then closes the socket itself, nothing else touches this object
    std::atomic<int> refs{2};             // Serve and the reader thread; the last one to leave deletes the object (no shared_ptr: it would pull the C++ exception runtime into this small exe)
};
static Bridge* NewBridge()   // calloc, not new: operator new would pull the C++ exception runtime into this small exe
{
    Bridge* b = static_cast<Bridge*>(std::calloc(1, sizeof(Bridge)));
    if (!b) return nullptr;
    b->client = INVALID_SOCKET; b->pipe = INVALID_HANDLE_VALUE; b->closing.store(false); b->abandoned.store(false); b->refs.store(2);
    return b;
}
static void ReleaseBridge(Bridge* b) { if (b->refs.fetch_sub(1) == 1) std::free(b); }

static HANDLE OpenBridgePipe(DWORD pid)
{
    wchar_t name[96];
    _snwprintf(name, 96, L"\\\\.\\pipe\\GrimDawnCompanion.%lu", pid);
    // at most about 1.5 s: this runs inside the single accept loop, and the client gives up after 0.5 s anyway
    for (int attempt = 0; attempt < 4; ++attempt)
    {
        HANDLE pipe = CreateFileW(name, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
        if (pipe != INVALID_HANDLE_VALUE) return pipe;
        if (GetLastError() == ERROR_PIPE_BUSY) WaitNamedPipeW(name, 250); else Sleep(250);
    }
    return INVALID_HANDLE_VALUE;
}

// pipe -> socket
static DWORD WINAPI PipeToSocket(LPVOID param)
{
    Bridge* b = static_cast<Bridge*>(param);   // the object lives as long as this thread runs, even when Serve has long returned
    char buffer[8192];
    for (;;)
    {
        DWORD got = 0;
        if (!ReadFile(b->pipe, buffer, sizeof(buffer), &got, nullptr) || got == 0) break;
        int sent = 0;
        while (sent < static_cast<int>(got))
        {
            int n = send(b->client, buffer + sent, static_cast<int>(got) - sent, 0);
            if (n == SOCKET_ERROR) { sent = -1; break; }
            sent += n;
        }
        if (sent < 0) break;
    }
    b->closing = true;
    shutdown(b->client, SD_BOTH);   // wakes the socket->pipe loop
    if (b->abandoned) closesocket(b->client);
    ReleaseBridge(b);
    return 0;
}

// The app always starts with "PING\n". Anything else is not the app: a web page can make a browser send an HTTP request to this port, and the bridge would skip the headers and run the lines of the body.
static bool StartsWithPing(SOCKET client)
{
    static const char kHello[5] = { 'P', 'I', 'N', 'G', '\n' };
    char got[5]; int have = 0;
    DWORD limit = 1500; setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&limit), sizeof(limit));
    while (have < 5)
    {
        int n = recv(client, got + have, 5 - have, 0);
        if (n <= 0) return false;
        have += n;
        if (std::memcmp(got, kHello, static_cast<size_t>(have)) != 0) return false;
    }
    limit = 0; setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&limit), sizeof(limit));
    return true;
}

static void Serve(SOCKET client, DWORD pid)
{
    if (!StartsWithPing(client)) { closesocket(client); return; }
    Bridge* bridge = NewBridge();
    if (!bridge) { closesocket(client); return; }
    Bridge& b = *bridge;
    b.client = client;
    b.pipe = OpenBridgePipe(pid);
    if (b.pipe == INVALID_HANDLE_VALUE)
    {   // tell the client at once (it can tell "relay without bridge" from "no relay") instead of letting it time out
        std::fprintf(stderr, "bridge pipe not available (bridge not loaded or still starting)\n");
        static const char kNoBridge[] = "ERROR NO_BRIDGE\n"; send(client, kNoBridge, sizeof(kNoBridge) - 1, 0);
        closesocket(client); std::free(bridge); return;
    }

    HANDLE reader = CreateThread(nullptr, 0, PipeToSocket, bridge, 0, nullptr);
    if (!reader) ReleaseBridge(bridge);   // no reader thread: drop its reference
    char buffer[8192];
    DWORD hello = 0;
    if (!WriteFile(b.pipe, "PING\n", 5, &hello, nullptr)) b.closing = true;   // the line StartsWithPing has taken from the socket
    while (!b.closing)
    {
        int n = recv(client, buffer, sizeof(buffer), 0);
        if (n <= 0 || b.closing) break;
        DWORD written = 0;
        if (!WriteFile(b.pipe, buffer, static_cast<DWORD>(n), &written, nullptr)) break;
    }
    b.closing = true;
    if (reader) { CancelSynchronousIo(reader); }
    CloseHandle(b.pipe);               // the bridge sees the disconnect and waits for the next client
    if (reader)
    {
        if (WaitForSingleObject(reader, 3000) == WAIT_OBJECT_0) { CloseHandle(reader); closesocket(client); }
        else
        {   // the blocking pipe read did not end (Wine cancels synchronous pipe reads only in some versions): the reader keeps the object and closes the socket when it finally ends
            b.abandoned = true; shutdown(client, SD_BOTH); CloseHandle(reader);
        }
    }
    else closesocket(client);
    ReleaseBridge(bridge);
}

static int Relay(int port)
{
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) { std::fprintf(stderr, "WSAStartup failed\n"); return 9; }
    SOCKET listener = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (listener == INVALID_SOCKET) { std::fprintf(stderr, "socket failed\n"); return 9; }
    BOOL yes = TRUE;
    setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, reinterpret_cast<const char*>(&yes), sizeof(yes));
    sockaddr_in addr;
    std::memset(&addr, 0, sizeof(addr));
    addr.sin_family = AF_INET;
    addr.sin_port = htons(static_cast<u_short>(port));
    addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);   // local only
    if (bind(listener, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) != 0 || listen(listener, 1) != 0)
    {
        std::fprintf(stderr, "bind/listen on 127.0.0.1:%d failed (%d)\n", port, WSAGetLastError());
        return 9;
    }
    std::printf("relay listening on 127.0.0.1:%d\n", port);
    std::fflush(stdout);

    for (;;)
    {
        DWORD pid = FindGamePid();
        if (pid == 0) { std::printf("Grim Dawn.exe gone, relay ends\n"); break; }
        fd_set readable;
        FD_ZERO(&readable);
        FD_SET(listener, &readable);
        timeval wait;
        wait.tv_sec = 1;
        wait.tv_usec = 0;
        int ready = select(0, &readable, nullptr, nullptr, &wait);
        if (ready <= 0) continue;
        SOCKET client = accept(listener, nullptr, nullptr);
        if (client == INVALID_SOCKET) continue;
        Serve(client, pid);
    }
    closesocket(listener);
    WSACleanup();
    return 0;
}

int main(int argc, char** argv)
{
    if (argc >= 2 && std::strcmp(argv[1], "status") == 0) return Status();
    if (argc >= 3 && std::strcmp(argv[1], "inject") == 0) return Inject(argv[2], argc >= 4 && std::strcmp(argv[3], "nocheck") == 0);
    if (argc >= 3 && std::strcmp(argv[1], "relay") == 0) return Relay(std::atoi(argv[2]));
    std::fprintf(stderr, "usage: GrimDawnWineHelper.exe status | inject <dll> | relay <port>\n");
    return 1;
}
