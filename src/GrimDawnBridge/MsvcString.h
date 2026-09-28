#pragma once
#include <cstdint>
#include <cstring>
#include <string>
#include <windows.h>

// MSVC x64 std::string layout (32 bytes, different from MinGW-w64 libstdc++):
//   offset  0-15: union { char* ptr; char buf[16]; }  -- SSO buffer or heap pointer
//   offset 16-23: size_t size                          -- string length
//   offset 24-31: size_t capacity                      -- >15 means large (heap)
// We use a raw buffer instead of std::string to avoid ABI mismatch when
// calling MSVC-compiled game functions from a MinGW-w64 cross-compiled DLL.
//
// IMPORTANT: After calling a game function that writes into MsvcString,
// you MUST call cleanup() to free any MSVC-heap-allocated memory.
// Without cleanup, large strings (>15 chars) leak memory and may cause
// the game's internal allocator to crash on subsequent calls.
struct MsvcString
{
    alignas(8) unsigned char data[32];

    MsvcString() { std::memset(data, 0, sizeof(data)); }
    // No destructor — we leak any MSVC-heap-allocated memory rather than
    // risk calling HeapFree on memory managed by MSVC's allocator.
    // The strings are short-lived and the leak is bounded (one per region/quest lookup).

    MsvcString(const MsvcString&) = delete;
    MsvcString& operator=(const MsvcString&) = delete;

    const char* chars() const
    {
        size_t capacity;
        std::memcpy(&capacity, data + 24, sizeof(capacity));
        if (capacity > 15)
        {
            const char* ptr;
            std::memcpy(&ptr, data, sizeof(ptr));
            return ptr;
        }
        return reinterpret_cast<const char*>(data);
    }
    size_t length() const
    {
        size_t sz;
        std::memcpy(&sz, data + 16, sizeof(sz));
        return sz;
    }
    bool empty() const { return length() == 0; }
    std::string str() const { const char* p = chars(); size_t n = length(); return n > 0 && n < 4096 ? std::string(p, n) : std::string(); }

    // Free MSVC-allocated heap memory. MSVC's std::string uses ucrtbase.dll's
    // free() to deallocate heap buffers. We resolve it lazily.
    void cleanup()
    {
        size_t capacity;
        std::memcpy(&capacity, data + 24, sizeof(capacity));
        if (capacity > 15)
        {
            void* ptr;
            std::memcpy(&ptr, data, sizeof(ptr));
            if (ptr)
            {
                // Use Windows HeapFree on the process default heap, which is what
                // ucrtbase.dll's free() ultimately calls.
                static HANDLE (*pGetProcessHeap)() = nullptr;
                static BOOL (*pHeapFree)(HANDLE, DWORD, void*) = nullptr;
                if (!pGetProcessHeap)
                {
                    HMODULE kernel32 = GetModuleHandleW(L"kernel32.dll");
                    if (kernel32)
                    {
                        pGetProcessHeap = reinterpret_cast<decltype(pGetProcessHeap)>(GetProcAddress(kernel32, "GetProcessHeap"));
                        pHeapFree = reinterpret_cast<decltype(pHeapFree)>(GetProcAddress(kernel32, "HeapFree"));
                    }
                }
                if (pGetProcessHeap && pHeapFree)
                    pHeapFree(pGetProcessHeap(), 0, ptr);
            }
        }
        std::memset(data, 0, sizeof(data));
    }
};

// MSVC x64 std::wstring: same 32-byte layout but wchar_t (2 bytes on Windows).
// SSO buffer holds 8 wchar_t (16 bytes), capacity >7 means large (heap).
struct MsvcWString
{
    alignas(8) unsigned char data[32];

    MsvcWString() { std::memset(data, 0, sizeof(data)); }
    // No destructor — leak MSVC-allocated memory rather than risk HeapFree crash.

    MsvcWString(const MsvcWString&) = delete;
    MsvcWString& operator=(const MsvcWString&) = delete;

    const wchar_t* wchars() const
    {
        size_t capacity;
        std::memcpy(&capacity, data + 24, sizeof(capacity));
        if (capacity > 7)
        {
            const wchar_t* ptr;
            std::memcpy(&ptr, data, sizeof(ptr));
            return ptr;
        }
        return reinterpret_cast<const wchar_t*>(data);
    }
    size_t length() const
    {
        size_t sz;
        std::memcpy(&sz, data + 16, sizeof(sz));
        return sz;
    }
    bool empty() const { return length() == 0; }
    std::wstring wstr() const { const wchar_t* p = wchars(); size_t n = length(); return n > 0 && n < 2048 ? std::wstring(p, n) : std::wstring(); }

    void cleanup()
    {
        size_t capacity;
        std::memcpy(&capacity, data + 24, sizeof(capacity));
        if (capacity > 7)
        {
            void* ptr;
            std::memcpy(&ptr, data, sizeof(ptr));
            if (ptr)
            {
                static HANDLE (*pGetProcessHeap)() = nullptr;
                static BOOL (*pHeapFree)(HANDLE, DWORD, void*) = nullptr;
                if (!pGetProcessHeap)
                {
                    HMODULE kernel32 = GetModuleHandleW(L"kernel32.dll");
                    if (kernel32)
                    {
                        pGetProcessHeap = reinterpret_cast<decltype(pGetProcessHeap)>(GetProcAddress(kernel32, "GetProcessHeap"));
                        pHeapFree = reinterpret_cast<decltype(pHeapFree)>(GetProcAddress(kernel32, "HeapFree"));
                    }
                }
                if (pGetProcessHeap && pHeapFree)
                    pHeapFree(pGetProcessHeap(), 0, ptr);
            }
        }
        std::memset(data, 0, sizeof(data));
    }
};