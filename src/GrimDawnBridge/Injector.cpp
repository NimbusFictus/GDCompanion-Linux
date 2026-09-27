// GrimDawnInjector.exe — standalone DLL injector for Wine/Proton
// Cross-compiled with MinGW-w64, runs inside Wine alongside Grim Dawn
// Usage: GrimDawnInjector.exe <pid> <dll_path>
//
// Finds the Grim Dawn process by PID, allocates memory in it, writes the DLL path,
// and creates a remote thread that calls LoadLibraryW to load the bridge DLL.

#include <windows.h>
#include <stdio.h>
#include <tlhelp32.h>

int main(int argc, char* argv[])
{
    if (argc < 3)
    {
        fprintf(stderr, "Usage: GrimDawnInjector.exe <pid> <dll_path>\n");
        return 1;
    }

    DWORD pid = (DWORD)atoi(argv[1]);
    const char* dllPathC = argv[2];

    // Convert path to wide string
    wchar_t dllPathW[MAX_PATH];
    MultiByteToWideChar(CP_UTF8, 0, dllPathC, -1, dllPathW, MAX_PATH);

    // Open the target process
    HANDLE process = OpenProcess(
        PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ,
        FALSE, pid);
    if (!process)
    {
        fprintf(stderr, "OpenProcess failed: %lu\n", GetLastError());
        return 2;
    }

    // Allocate memory in the target process for the DLL path
    SIZE_T pathSize = (wcslen(dllPathW) + 1) * sizeof(wchar_t);
    LPVOID remoteBuf = VirtualAllocEx(process, NULL, pathSize, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!remoteBuf)
    {
        fprintf(stderr, "VirtualAllocEx failed: %lu\n", GetLastError());
        CloseHandle(process);
        return 3;
    }

    // Write the DLL path into the target process
    SIZE_T written = 0;
    if (!WriteProcessMemory(process, remoteBuf, dllPathW, pathSize, &written))
    {
        fprintf(stderr, "WriteProcessMemory failed: %lu\n", GetLastError());
        VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
        CloseHandle(process);
        return 4;
    }

    // Get LoadLibraryW address from kernel32
    HMODULE kernel32 = GetModuleHandleW(L"kernel32.dll");
    FARPROC loadLibrary = GetProcAddress(kernel32, "LoadLibraryW");
    if (!loadLibrary)
    {
        fprintf(stderr, "GetProcAddress(LoadLibraryW) failed: %lu\n", GetLastError());
        VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
        CloseHandle(process);
        return 5;
    }

    // Create remote thread that calls LoadLibraryW(dllPath)
    HANDLE thread = CreateRemoteThread(process, NULL, 0,
        (LPTHREAD_START_ROUTINE)loadLibrary, remoteBuf, 0, NULL);
    if (!thread)
    {
        fprintf(stderr, "CreateRemoteThread failed: %lu\n", GetLastError());
        VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
        CloseHandle(process);
        return 6;
    }

    // Wait for the thread to complete
    WaitForSingleObject(thread, 10000);

    // Check the exit code (module handle — 0 means failure)
    DWORD exitCode = 0;
    GetExitCodeThread(thread, &exitCode);
    if (exitCode == 0)
    {
        fprintf(stderr, "LoadLibraryW returned NULL — DLL failed to load\n");
        CloseHandle(thread);
        VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
        CloseHandle(process);
        return 7;
    }

    printf("DLL injected successfully (module handle: 0x%lx)\n", exitCode);

    CloseHandle(thread);
    VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
    CloseHandle(process);
    return 0;
}