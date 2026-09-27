// GrimDawnInjector.exe — standalone DLL injector for Wine/Proton
// Cross-compiled with MinGW-w64, runs inside Wine alongside Grim Dawn
// Usage: GrimDawnInjector.exe <dll_path>
//
// Finds the Grim Dawn process by name using ToolHelp32 snapshot,
// then injects the DLL via CreateRemoteThread + LoadLibraryW.

#include <windows.h>
#include <stdio.h>
#include <tlhelp32.h>

static DWORD FindProcessByName(const wchar_t* name)
{
    HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot == INVALID_HANDLE_VALUE) return 0;

    PROCESSENTRY32W pe{};
    pe.dwSize = sizeof(pe);
    DWORD pid = 0;

    if (Process32FirstW(snapshot, &pe))
    {
        do
        {
            if (wcsicmp(pe.szExeFile, name) == 0)
            {
                pid = pe.th32ProcessID;
                break;
            }
        } while (Process32NextW(snapshot, &pe));
    }

    CloseHandle(snapshot);
    return pid;
}

int main(int argc, char* argv[])
{
    if (argc < 2)
    {
        fprintf(stderr, "Usage: GrimDawnInjector.exe <dll_path>\n");
        return 1;
    }

    const char* dllPathC = argv[1];

    // Convert path to wide string
    wchar_t dllPathW[MAX_PATH];
    MultiByteToWideChar(CP_UTF8, 0, dllPathC, -1, dllPathW, MAX_PATH);

    // Find Grim Dawn process by name
    DWORD pid = FindProcessByName(L"Grim Dawn.exe");
    if (pid == 0)
    {
        fprintf(stderr, "Grim Dawn.exe not found in running processes\n");
        return 2;
    }

    printf("Found Grim Dawn.exe (PID: %lu)\n", pid);

    // Open the target process
    HANDLE process = OpenProcess(
        PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ,
        FALSE, pid);
    if (!process)
    {
        fprintf(stderr, "OpenProcess failed: %lu\n", GetLastError());
        return 3;
    }

    // Allocate memory in the target process for the DLL path
    SIZE_T pathSize = (wcslen(dllPathW) + 1) * sizeof(wchar_t);
    LPVOID remoteBuf = VirtualAllocEx(process, NULL, pathSize, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!remoteBuf)
    {
        fprintf(stderr, "VirtualAllocEx failed: %lu\n", GetLastError());
        CloseHandle(process);
        return 4;
    }

    // Write the DLL path into the target process
    SIZE_T written = 0;
    if (!WriteProcessMemory(process, remoteBuf, dllPathW, pathSize, &written))
    {
        fprintf(stderr, "WriteProcessMemory failed: %lu\n", GetLastError());
        VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
        CloseHandle(process);
        return 5;
    }

    // Get LoadLibraryW address from kernel32
    HMODULE kernel32 = GetModuleHandleW(L"kernel32.dll");
    FARPROC loadLibrary = GetProcAddress(kernel32, "LoadLibraryW");
    if (!loadLibrary)
    {
        fprintf(stderr, "GetProcAddress(LoadLibraryW) failed: %lu\n", GetLastError());
        VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
        CloseHandle(process);
        return 6;
    }

    // Create remote thread that calls LoadLibraryW(dllPath)
    HANDLE thread = CreateRemoteThread(process, NULL, 0,
        (LPTHREAD_START_ROUTINE)loadLibrary, remoteBuf, 0, NULL);
    if (!thread)
    {
        fprintf(stderr, "CreateRemoteThread failed: %lu\n", GetLastError());
        VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
        CloseHandle(process);
        return 7;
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
        return 8;
    }

    printf("DLL injected successfully (module handle: 0x%lx)\n", exitCode);

    CloseHandle(thread);
    VirtualFreeEx(process, remoteBuf, 0, MEM_RELEASE);
    CloseHandle(process);
    return 0;
}