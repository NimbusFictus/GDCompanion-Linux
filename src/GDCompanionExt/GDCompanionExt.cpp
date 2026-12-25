// GDCompanionExt.dll - small extension module for the Linux fork of GDCompanion, loaded into Grim Dawn next to the official bridge.
// It does NOT use any C++ type of the game (no std::string, no exceptions across the boundary), so it can be built with MinGW.
//
// Pets invincible: the game asks Character::IsInvincible (virtual, slot found at run time) before it subtracts life. Player overrides it (that is what the
// official Gameplay Assists hook), Pet inherits the base one. When switched on, the entry of the Pet object table is replaced by a function that answers "yes";
// switched off, the original entry is put back. Nothing in the game code is changed, only one table entry.
//
// Control: TCP 127.0.0.1:27632, one text line per command:   PING | STATUS | PETS 1 | PETS 0 | OUTLINE 1 | OUTLINE 0 | OUTLINE ? | PROBE <vtable rva hex> | SHUTDOWN
//   FREEPLUGIN <name>.asi   (Mods page: unloads a plugin that was loaded into the game)
//   ROLLS 1 | ROLLS 0 | ROLLS ?   | ROLLSTATS   (Perfect Rolls, see below; ROLLSTATS counts the calls of each patched function)
//   MAPWATCH <table rva> <render rva> | MAPWATCH 0 | MAPSTATS | MAPDRAW <pins 0/1> <cross 0/1> | MAPPINS <n> x,z,k[,name];x,z,k[,name];... | MAPNAMES <0 off|1 near the pointer|2 always>
//   HLSCAN <ClassName> | HLDIFF   (hover probe, read-only, see below)
//
// Map render watch/draw: replaces the render entry of the map widget's function table by a wrapper that calls the original (so the official radar hook keeps working), counts calls per map
// object, and - only when switched on - draws small markers on the big map (M) with the game's own canvas functions.
//
// Map probe (read-only): PROBE looks through the committed memory of the game for objects whose first 8 bytes are the given table address (the game's map widget, whose
// table lies at exe base + rva) and prints some of their fields. Used to learn how the full map (M) differs from the minimap. It writes nothing and hooks nothing.
// Everything is looked up by exported name in Game.dll; if a name, the table layout or the slot does not match, nothing is patched and the answer says why.
//
// Build:  x86_64-w64-mingw32-g++ -shared -static -static-libgcc -static-libstdc++ -O2 -o GDCompanionExt.dll GDCompanionExt.cpp -lws2_32   (see build.sh)

#include <winsock2.h>
#include <windows.h>
#include <tlhelp32.h>
#include <atomic>
#include <cstdio>
#include <cstring>
#include <cstdarg>
#include <cstdlib>
#include <cmath>
#include <initializer_list>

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
static bool ReadMem(const void* from, void* to, size_t size);

// Where the module writes its log and its probe files: /tmp of the machine under Wine (Proton), written Z:\tmp\ there, and the user's temp folder under Windows. The app shows the same folder.
static const char* TempPath(const char* file)
{
    static char buffers[8][MAX_PATH + 96]; static std::atomic<unsigned> next{0}; char* b = buffers[(next.fetch_add(1)) & 7];
    static int wine = -1;
    if (wine < 0) { HMODULE ntdll = GetModuleHandleA("ntdll.dll"); wine = ntdll && GetProcAddress(ntdll, "wine_get_version") ? 1 : 0; }
    if (wine) { std::snprintf(b, MAX_PATH + 96, "Z:\\tmp\\%s", file); return b; }
    const DWORD n = GetTempPathA(MAX_PATH, b);
    if (n == 0 || n > MAX_PATH) { std::snprintf(b, MAX_PATH + 96, "%s", file); return b; }
    std::snprintf(b + n, 96, "%s", file);
    return b;
}
static void Log(const char* format, ...)
{
    FILE* file = std::fopen(TempPath("gdcompanion-ext.log"), "a");
    if (!file) return;
    SYSTEMTIME t; GetLocalTime(&t);
    std::fprintf(file, "%02d:%02d:%02d ", t.wHour, t.wMinute, t.wSecond);
    va_list args; va_start(args, format); std::vfprintf(file, format, args); va_end(args);
    std::fputc('\n', file); std::fclose(file);
}

// Threads currently running inside one of our hooks (counted on entry, uncounted on exit). The unload waits until this is 0: a thread that is blocked deep inside the game's
// own render or roll code (and will return into the module) is invisible to an instruction-pointer check, the counter sees it.
static std::atomic<int> g_inflight{0};
// Manual enter/leave on purpose (no destructor): RAII would add exception-unwinding tables and pull the C++ exception runtime into this small module.
static inline void InFlightEnter() { g_inflight.fetch_add(1, std::memory_order_acq_rel); }
static inline void InFlightLeave() { g_inflight.fetch_sub(1, std::memory_order_acq_rel); }

static bool __fastcall PetIsInvincible(const void* self)
{
    InFlightEnter();
    const bool result = g_enabled.load(std::memory_order_relaxed) ? true : reinterpret_cast<IsInvincibleFn>(g_original)(self);
    InFlightLeave();
    return result;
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
        void* entry = nullptr;
        if (!ReadMem(&petTable[i], &entry, sizeof(entry))) break;   // never read past the end of the mapped table
        if (!InImage(game, entry)) break;
        if (entry == characterInvincible) { found = i; ++count; }
    }
    if (count != 1) { std::snprintf(g_initError, sizeof(g_initError), "Pet table: Character::IsInvincible found %d times", count); return false; }
    void* playerEntry = nullptr;
    if (!ReadMem(&playerTable[found], &playerEntry, sizeof(playerEntry)) || playerEntry != playerInvincible) { std::snprintf(g_initError, sizeof(g_initError), "Player table slot %d does not hold Player::IsInvincible", found); return false; }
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

static const char* g_petsFail = "";
static bool SetPets(bool on)
{
    if (!g_ready) return false;
    g_petsFail = "";
    if (!on && !g_enabled) return true;   // already off: the slot may hold someone else's hook now, leave it alone
    if (!on && g_enabled && *reinterpret_cast<void* volatile*>(g_slot) != reinterpret_cast<void*>(&PetIsInvincible))
    {   // something else replaced the entry after us: putting ours back would remove its hook, and its chain still points into this module
        g_petsFail = "the Pet table entry was hooked by something else after us; the module stays loaded";
        return false;
    }
    if (!WriteSlot(on ? reinterpret_cast<void*>(&PetIsInvincible) : g_original)) return false;
    g_enabled = on;
    Log("pets invincible: %s", on ? "ON" : "OFF");
    return true;
}


// ---- Perfect Rolls (own implementation, 1.18) -----------------------------------------------------------------------------------------------------
// Every random stat of an item (jitter of +-x percent around the base value) is rolled by the AddJitter function of the attribute class; the game itself also has a
// MaxJitter (AddMaxJitter) function per class that applies the highest value (used for the "max" range text). AddJitter is only reached through the virtual tables
// (checked: no direct call sites), so replacing the first 5 bytes of the ten AddJitter implementations by a jump to their MaxJitter counterpart gives maximum rolls
// for character, damage, defense and skill attributes (skill attributes include cooldown reduction). The names are looked up in the exports of Game.dll;
// before writing, the first 8 bytes of every target are compared with the bytes of the game build this was derived from, and nothing is written if one differs.
// Switched off, the original bytes are put back. No code of other tools is used; the targets were found in the exports and the disassembly of Game.dll.
struct RollTarget { const char* label; const char* addName; const char* maxName; unsigned char expected[8]; };
static const RollTarget kRollTargets[] = {
    { "CharAttribute",
      "?AddJitter@CharAttribute@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?MaxJitter@CharAttribute@GAME@@UEAAXM@Z",
      { 0x48, 0x89, 0x74, 0x24, 0x10, 0x57, 0x48, 0x83 } },
    { "CharAttributeValSpeed",
      "?AddJitter@CharAttributeValSpeed@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?MaxJitter@CharAttributeValSpeed@GAME@@UEAAXM@Z",
      { 0x48, 0x83, 0xec, 0x28, 0x0f, 0x28, 0xe1, 0x0f } },
    { "DamageAttributeAbs (and Dur)",
      "?AddJitter@DamageAttributeAbs@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?MaxJitter@DamageAttributeAbs@GAME@@UEAAXM@Z",
      { 0x48, 0x89, 0x74, 0x24, 0x10, 0x57, 0x48, 0x83 } },
    { "DamageAttributeAbsMod",
      "?AddJitter@DamageAttributeAbsMod@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?MaxJitter@DamageAttributeAbsMod@GAME@@UEAAXM@Z",
      { 0x48, 0x89, 0x74, 0x24, 0x10, 0x57, 0x48, 0x83 } },
    { "DamageAttributeDurMod",
      "?AddJitter@DamageAttributeDurMod@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?MaxJitter@DamageAttributeDurMod@GAME@@UEAAXM@Z",
      { 0x48, 0x89, 0x74, 0x24, 0x10, 0x57, 0x48, 0x83 } },
    { "DamageAttribute_Physical",
      "?AddJitter@DamageAttribute_Physical@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?MaxJitter@DamageAttribute_Physical@GAME@@UEAAXM@Z",
      { 0x48, 0x89, 0x74, 0x24, 0x10, 0x57, 0x48, 0x83 } },
    { "DefenseAttribute_Typical",
      "?AddJitter@DefenseAttribute_Typical@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?MaxJitter@DefenseAttribute_Typical@GAME@@UEAAXM@Z",
      { 0x48, 0x89, 0x74, 0x24, 0x10, 0x57, 0x48, 0x83 } },
    { "DefenseAttribute_BaseProtectionAbsorption",
      "?AddJitter@DefenseAttribute_BaseProtectionAbsorption@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?MaxJitter@DefenseAttribute_BaseProtectionAbsorption@GAME@@UEAAXM@Z",
      { 0x48, 0x89, 0x5c, 0x24, 0x08, 0x57, 0x48, 0x83 } },
    { "SkillAttribute",
      "?AddJitter@SkillAttribute@GAME@@UEAAXMPEAVRandomUniform@2@@Z",
      "?AddMaxJitter@SkillAttribute@GAME@@UEAAXM@Z",
      { 0x48, 0x89, 0x74, 0x24, 0x10, 0x57, 0x48, 0x83 } },
    { "SkillAttributeStore",
      "?AddJitter@SkillAttributeStore@GAME@@UEAAXM@Z",
      "?AddMaxJitter@SkillAttributeStore@GAME@@UEAAXM@Z",
      { 0x40, 0x57, 0x48, 0x83, 0xec, 0x30, 0x0f, 0x29 } },
};
static const int kRollCount = sizeof(kRollTargets) / sizeof(kRollTargets[0]);

// Direct-call Jitter functions (not exported, not reached through vtables): the Prefix/Suffix/Modifier table loaders call them directly, so AddJitter patches never see them.
// All are leaf functions: float f(void* this /*unused*/, float value /*xmm1*/, float pct /*xmm2*/, void* rng /*r9, unused by the max twin*/). Redirect = same ABI, no state.
// The RVAs are valid for ONE Game.dll build only (SizeOfImage 0xAE5000, TimeDateStamp 0x6AF774A6, file 11383296 bytes); both prologues are compared before writing.
struct JitterTarget { const char* label; unsigned rva, maxRva; unsigned char expected[8], maxExpected[8]; };
static const JitterTarget kJitterTargets[] = {
    { "CharAttribute::Jitter",   0x0CBF40, 0x0CC070, { 0x48,0x89,0x5c,0x24,0x08,0x0f,0x57,0xc0 }, { 0x0f,0x57,0xc0,0x0f,0x2e,0xc8,0x74,0x44 } },
    { "SkillAttribute::Jitter",  0x51E210, 0x18A930, { 0x0f,0x57,0xc0,0x4d,0x8b,0xd9,0x0f,0x2e }, { 0x0f,0x57,0xc0,0x0f,0x2e,0xc8,0x0f,0x28 } },
    { "DamageAttribute::Jitter", 0x18A810, 0x18A930, { 0x48,0x89,0x5c,0x24,0x08,0x0f,0x57,0xc0 }, { 0x0f,0x57,0xc0,0x0f,0x2e,0xc8,0x0f,0x28 } },
    // Item conversion store (ConversionAttributeStore, not exported): its Jitter multiplies every per-level value by 1 +- pct/100 (pct is a fixed 20 at all ten call sites,
    // called while the item is built); its Min/Max twins use the same register layout: this in rcx, pct in xmm1, void result. Entry 13: thunk is ConvThunk (void, one float).
    { "ConversionStore::Jitter", 0x17C4B0, 0x17C640, { 0x48,0x83,0xec,0x18,0x0f,0x57,0xdb,0x4d }, { 0x0f,0x57,0xd2,0x0f,0x2f,0xca,0x76,0x64 } },
};
static const int kJitterCount = sizeof(kJitterTargets) / sizeof(kJitterTargets[0]);
static const int kTotal = kRollCount + kJitterCount;   // indices >= kRollCount are Jitter targets
static const unsigned kGameSizeOfImage = 0xAE5000, kGameTimeStamp = 0x6AF774A6;
static const unsigned char* TargetBytes(int i) { return i < kRollCount ? kRollTargets[i].expected : kJitterTargets[i - kRollCount].expected; }
static const char* TargetLabel(int i) { return i < kRollCount ? kRollTargets[i].label : kJitterTargets[i - kRollCount].label; }
static unsigned char* g_rollAddress[kTotal];
static unsigned char g_patch[kTotal][8];   // the bytes we wrote (or tried to write) at each target: a restore only touches a target that still holds exactly these
static bool g_rollsOn = false;
static bool g_rollsPartial = false;   // a patch failed half way and its undo failed too: the jumps are live although not all targets are patched

// Every patched function jumps to a small trampoline (allocated within +-2 GB of Game.dll so a 5-byte jump reaches it), which loads the address of our counting thunk
// into rax and jumps there; the thunk counts the call and forwards to the game's own maximum function (same registers: this, one float).
using MaxFn = void(__fastcall*)(void*, float);
using JitFn = float(__fastcall*)(void*, float, float);
static void* g_rollMax[kTotal];
static std::atomic<unsigned long long> g_rollHits[kTotal];
struct RollEntry { int target; float amount; float before, after; int has; };
static RollEntry g_rollLog[24];
static std::atomic<unsigned> g_rollLogCount{0};
static bool ReadMem(const void* from, void* to, size_t size);
// first float of the value list of a Char* attribute (begin pointer at +0x10), for the log only
static bool FirstValue(void* self, int target, float* out)
{
    const size_t offset = target <= 1 ? 0x10 : (target <= 6 ? 0xB0 : 0);
    if (!offset) return false;
    void* begin = nullptr;
    return ReadMem(static_cast<unsigned char*>(self) + offset, &begin, 8) && begin && ReadMem(begin, out, 4);
}
template <int I> static void __fastcall RollThunk(void* self, float amount)
{
    InFlightEnter();
    g_rollHits[I].fetch_add(1, std::memory_order_relaxed);
    const unsigned slot = g_rollLogCount.fetch_add(1, std::memory_order_relaxed);
    if (slot >= 24) { reinterpret_cast<MaxFn>(g_rollMax[I])(self, amount); InFlightLeave(); return; }   // only the first 24 rolls after switching on are logged: no extra reads (Wine server calls) on loader threads afterwards
    RollEntry e{ I, amount, 0, 0, 0 };
    float before = 0; const bool had = FirstValue(self, I, &before);
    reinterpret_cast<MaxFn>(g_rollMax[I])(self, amount);
    float after = 0; if (had && FirstValue(self, I, &after)) { e.before = before; e.after = after; e.has = 1; }
    g_rollLog[slot] = e;
    InFlightLeave();
}
// Jitter thunk: counts, then returns the game's own max twin (same ABI; r9 is dropped on purpose). No log, no ReadMem: this runs on loader threads for every table entry.
template <int I> static float __fastcall JitterThunk(void* self, float value, float pct)
{
    InFlightEnter();
    g_rollHits[I].fetch_add(1, std::memory_order_relaxed);
    const float result = reinterpret_cast<JitFn>(g_rollMax[I])(self, value, pct);
    InFlightLeave();
    return result;
}
// Conversion thunk: Jitter(this, pct, rng) and its max twin MaxJitter(this, pct) both return nothing; the twin ignores r8 (rng). Counts, then forwards.
template <int I> static void __fastcall ConvThunk(void* self, float pct)
{
    InFlightEnter();
    g_rollHits[I].fetch_add(1, std::memory_order_relaxed);
    reinterpret_cast<MaxFn>(g_rollMax[I])(self, pct);
    InFlightLeave();
}
static void* const kRollThunks[kTotal] = { (void*)&RollThunk<0>, (void*)&RollThunk<1>, (void*)&RollThunk<2>, (void*)&RollThunk<3>, (void*)&RollThunk<4>,
                                           (void*)&RollThunk<5>, (void*)&RollThunk<6>, (void*)&RollThunk<7>, (void*)&RollThunk<8>, (void*)&RollThunk<9>,
                                           (void*)&JitterThunk<10>, (void*)&JitterThunk<11>, (void*)&JitterThunk<12>, (void*)&ConvThunk<13> };
static_assert(kRollCount == 10 && kJitterCount == 4, "the thunk table has fourteen entries");
static unsigned char* g_trampolines = nullptr;

static unsigned char* AllocNear(HMODULE module)
{
    auto base = reinterpret_cast<uintptr_t>(module);
    auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(module);
    auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    const uintptr_t end = base + nt->OptionalHeader.SizeOfImage;
    for (uintptr_t a = (end + 0xFFFF) & ~static_cast<uintptr_t>(0xFFFF); a < base + 0x60000000ULL; a += 0x10000)
    {
        void* p = VirtualAlloc(reinterpret_cast<void*>(a), 4096, MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE);
        if (p) return static_cast<unsigned char*>(p);
    }
    for (uintptr_t a = (base - 0x20000) & ~static_cast<uintptr_t>(0xFFFF); a > base - 0x60000000ULL && a > 0x10000; a -= 0x10000)
    {
        void* p = VirtualAlloc(reinterpret_cast<void*>(a), 4096, MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE);
        if (p) return static_cast<unsigned char*>(p);
    }
    return nullptr;
}

static bool WriteCode8(unsigned char* where, const unsigned char* eight)
{
    DWORD old = 0;
    if (!VirtualProtect(where, 8, PAGE_EXECUTE_READWRITE, &old)) return false;
    if ((reinterpret_cast<uintptr_t>(where) & 7) == 0)
    {   // one aligned 8-byte store: a thread that is just entering the function sees the old or the new bytes, never half of each
        unsigned long long value; std::memcpy(&value, eight, 8);
        InterlockedExchange64(reinterpret_cast<volatile LONG64*>(where), static_cast<LONG64>(value));
    }
    else std::memcpy(where, eight, 8);
    DWORD ignore = 0; VirtualProtect(where, 8, old, &ignore);
    FlushInstructionCache(GetCurrentProcess(), where, 8);
    return true;
}

// A 5-byte jmp overwrites bytes 0-4; CharAttributeValSpeed (48 83 ec 28 | 0f 28 e1), SkillAttributeStore (40 57 | 48 83 ec 30 | 0f 29) and SkillAttribute::Jitter
// (0f 57 c0 | 4d 8b d9) have an instruction boundary INSIDE those 5 bytes. A thread preempted at ip = target+1..+7 would resume into the new bytes. So: suspend every
// other thread, check Rip, retry if one is inside; only VirtualProtect/Interlocked/FlushInstructionCache between freeze and thaw (no heap, no Log: a frozen thread may hold the heap lock).
struct Frozen { HANDLE h[1024]; int n; };
static bool FreezeOthers(unsigned char* const* targets, int count, Frozen& f)
{
    f.n = 0;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) return false;
    THREADENTRY32 te{}; te.dwSize = sizeof(te); bool inside = false, failed = false;
    const DWORD pid = GetCurrentProcessId(), me = GetCurrentThreadId();
    for (BOOL ok = Thread32First(snap, &te); ok && !inside && !failed; ok = Thread32Next(snap, &te))
    {
        if (te.th32OwnerProcessID != pid || te.th32ThreadID == me) continue;
        HANDLE t = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT, FALSE, te.th32ThreadID);
        if (!t) { failed = true; break; }                       // cannot freeze this one: do not patch
        if (f.n >= 1024 || SuspendThread(t) == (DWORD)-1) { CloseHandle(t); failed = true; break; }
        f.h[f.n++] = t;
        CONTEXT c{}; c.ContextFlags = CONTEXT_CONTROL;
        if (!GetThreadContext(t, &c)) { failed = true; break; }
        for (int i = 0; i < count; ++i)
            if (c.Rip >= reinterpret_cast<DWORD64>(targets[i]) && c.Rip < reinterpret_cast<DWORD64>(targets[i]) + 8) inside = true;
    }
    CloseHandle(snap);
    return !inside && !failed;
}
static void Thaw(Frozen& f) { for (int i = 0; i < f.n; ++i) { ResumeThread(f.h[i]); CloseHandle(f.h[i]); } f.n = 0; }
static bool WriteAll(unsigned char* const* where, const unsigned char (*bytes)[8], int count, int* written)
{
    *written = 0;
    for (int attempt = 0; attempt < 100; ++attempt)
    {
        static Frozen f;   // static: 8 KB, keeps it off the thread stack
        if (FreezeOthers(where, count, f))
        {
            bool ok = true; *written = 0;
            for (int i = 0; i < count && ok; ++i) { ok = WriteCode8(where[i], bytes[i]); if (ok) ++*written; }
            Thaw(f);
            return ok;
        }
        Thaw(f); Sleep(2);
    }
    return false;
}

/// Returns an error text or nullptr.
static const char* SetRolls(bool on, char* detail, size_t detailSize)
{
    detail[0] = 0;
    if (on && g_rollsOn && g_rollsPartial) { const char* undo = SetRolls(false, detail, detailSize); if (undo) return undo; }   // a failed patch is still partly in the game: finish its restore first, then patch again (not "already on": only part of the functions were patched)
    if (on == g_rollsOn) return nullptr;
    if (!on)
    {
        unsigned char* w[kTotal]; unsigned char b[kTotal][8]; int n = 0;
        for (int i = 0; i < kTotal; ++i)
        {
            if (!g_rollAddress[i]) continue;
            if (std::memcmp(g_rollAddress[i], TargetBytes(i), 8) == 0) continue;   // already the original (an earlier partial restore got this one)
            if (std::memcmp(g_rollAddress[i], g_patch[i], 8) != 0)
            {   // neither ours nor the original: another tool hooked this function after us. Writing the original back would cut its hook, and its chain jumps into our trampoline.
                std::snprintf(detail, detailSize, "%s: hooked by something else after us; the module stays loaded", TargetLabel(i)); return "HOOKED_BY_OTHER";
            }
            w[n] = g_rollAddress[i]; std::memcpy(b[n], TargetBytes(i), 8); ++n;
        }
        int written = 0;
        if (n && !WriteAll(w, b, n, &written)) { std::snprintf(detail, detailSize, "could not restore (%d of %d)", written, n); return "RESTORE_FAILED"; }
        for (int i = 0; i < kTotal; ++i) g_rollAddress[i] = nullptr;
        g_rollsOn = false; g_rollsPartial = false; Log("perfect rolls OFF");
        return nullptr;
    }
    HMODULE game = GetModuleHandleA("Game.dll");
    if (!game) return "Game.dll is not loaded";
    unsigned char* add[kTotal]; unsigned char* max[kTotal];
    {
        const unsigned char* base = reinterpret_cast<const unsigned char*>(game);
        const auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base); const auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
        if (nt->OptionalHeader.SizeOfImage != kGameSizeOfImage || nt->FileHeader.TimeDateStamp != kGameTimeStamp)
        { std::snprintf(detail, detailSize, "Game.dll is not the build the jitter targets were derived from"); return "BUILD_DIFFERS"; }
    }
    for (int i = 0; i < kRollCount; ++i)
    {
        add[i] = reinterpret_cast<unsigned char*>(GetProcAddress(game, kRollTargets[i].addName));
        max[i] = reinterpret_cast<unsigned char*>(GetProcAddress(game, kRollTargets[i].maxName));
        if (!add[i] || !max[i]) { std::snprintf(detail, detailSize, "%s: export not found (%s)", kRollTargets[i].label, add[i] ? "max" : "add"); return "EXPORT_MISSING"; }
        if (std::memcmp(add[i], kRollTargets[i].expected, 8) != 0) { std::snprintf(detail, detailSize, "%s: the function bytes differ from the known game build", kRollTargets[i].label); return "BUILD_DIFFERS"; }
        const long long distance = max[i] - (add[i] + 5);
        if (distance > 0x7fffffffLL || distance < -0x7fffffffLL) { std::snprintf(detail, detailSize, "%s: target out of jump range", kRollTargets[i].label); return "OUT_OF_RANGE"; }
    }
    for (int i = kRollCount; i < kTotal; ++i)
    {
        const JitterTarget& j = kJitterTargets[i - kRollCount];
        add[i] = reinterpret_cast<unsigned char*>(game) + j.rva; max[i] = reinterpret_cast<unsigned char*>(game) + j.maxRva;
        if (std::memcmp(add[i], j.expected, 8) != 0 || std::memcmp(max[i], j.maxExpected, 8) != 0)
        { std::snprintf(detail, detailSize, "%s: the function bytes differ from the known game build", j.label); return "BUILD_DIFFERS"; }
    }
    if (!g_trampolines) g_trampolines = AllocNear(game);
    if (!g_trampolines) return "NO_MEMORY_NEAR_GAME";
    for (int i = 0; i < kTotal; ++i)
    {
        unsigned char* t = g_trampolines + 16 * i;
        t[0] = 0x48; t[1] = 0xB8; void* thunk = kRollThunks[i]; std::memcpy(t + 2, &thunk, 8); t[10] = 0xFF; t[11] = 0xE0;   // mov rax, thunk ; jmp rax
        g_rollMax[i] = max[i];
        const long long reach = t - (add[i] + 5);
        if (reach > 0x7fffffffLL || reach < -0x7fffffffLL) { std::snprintf(detail, detailSize, "%s: trampoline out of jump range", TargetLabel(i)); return "OUT_OF_RANGE"; }
    }
    FlushInstructionCache(GetCurrentProcess(), g_trampolines, 16 * kTotal);
    for (int i = 0; i < kTotal; ++i) g_rollHits[i] = 0;
    g_rollLogCount = 0;
    for (int i = 0; i < kTotal; ++i)
    {
        std::memcpy(g_patch[i], TargetBytes(i), 8);
        g_patch[i][0] = 0xE9; const int rel = static_cast<int>((g_trampolines + 16 * i) - (add[i] + 5)); std::memcpy(g_patch[i] + 1, &rel, 4);   // jmp rel32 to the trampoline + the 3 unchanged bytes
    }
    int done = 0;
    if (!WriteAll(add, g_patch, kTotal, &done))
    {
        static unsigned char orig[kTotal][8]; for (int i = 0; i < done; ++i) std::memcpy(orig[i], TargetBytes(i), 8);
        int undone = 0;
        if (done && !WriteAll(add, orig, done, &undone))
        {   // jumps stay live: remember them so ROLLS 0 / SHUTDOWN retry the restore and the trampolines are never freed under them
            for (int i = 0; i < done; ++i) g_rollAddress[i] = add[i];
            g_rollsOn = true; g_rollsPartial = true;
            std::snprintf(detail, detailSize, "patch failed after %d of %d and the undo failed too; restore pending, module stays loaded", done, kTotal);
            return "PATCH_FAILED_PARTIAL";
        }
        std::snprintf(detail, detailSize, "patch failed (a game thread stayed inside a target, or %d of %d written)", done, kTotal); return "PATCH_FAILED";
    }
    for (int i = 0; i < kTotal; ++i) g_rollAddress[i] = add[i];
    g_rollsOn = true; Log("perfect rolls ON (%d functions)", kTotal);
    return nullptr;
}

static void Reply(SOCKET client, const char* text);

// ---- map render watch and pins on the big map ---------------------------------------------------------------------------------------------------
using RenderFn = void(__fastcall*)(void*, void*, const float*);
using ProjectFn = float*(__fastcall*)(const void*, float*, const float*, const void*);
using RectFn = void(__fastcall*)(void*, const float*, const float*);
static RenderFn g_renderOriginal = nullptr;
static void** g_renderSlot = nullptr;
static ProjectFn g_project = nullptr;
static RectFn g_rect = nullptr;
static std::atomic<bool> g_drawPins{false}, g_drawCross{false};
static std::atomic<bool> g_pinsMini{false};   // the pins also on the minimap of the N modes (1 and 2) and on the outline map (3)
struct Pin { float x, z; int kind; char name[40]; };
static std::atomic<float> g_pinFrameX{0.f}, g_pinFrameZ{0.f};   // offset of the region the map shows: the map's camera counts in the region's own coordinates, the pins come in world coordinates
static const int kMaxPins = 3000;
static Pin g_pins[kMaxPins];
static Pin g_radarPins[600]; static std::atomic<int> g_radarCount{0};   // the In-Game Radar's markers (quest objectives, points of interest), world positions, drawn on the outline map
static std::atomic<int> g_pinCount{0};
static SRWLOCK g_pinLock = SRWLOCK_INIT;
struct MapStat { void* map; void* table; unsigned long long calls; float offset[2]; float trans[2]; int vw, vh, camera; float origin[2], extent[2]; };
static MapStat g_stats[8];
static int g_statCount = 0;
static SRWLOCK g_statLock = SRWLOCK_INIT;
static std::atomic<unsigned long long> g_drawn{0};

static void Record(void* map, const float* offset)
{
    const unsigned char* m = static_cast<const unsigned char*>(map);
    AcquireSRWLockExclusive(&g_statLock);
    MapStat* stat = nullptr;
    for (int i = 0; i < g_statCount; ++i) if (g_stats[i].map == map) { stat = &g_stats[i]; break; }
    if (!stat && g_statCount < 8) { stat = &g_stats[g_statCount++]; std::memset(stat, 0, sizeof(*stat)); stat->map = map; }
    // full: take over the place of a widget the game has thrown away meanwhile (its first field is no longer the class table it had)
    for (int i = 0; !stat && i < g_statCount; ++i) { void* table = nullptr; if (!ReadMem(g_stats[i].map, &table, 8) || table != g_stats[i].table) { stat = &g_stats[i]; std::memset(stat, 0, sizeof(*stat)); stat->map = map; } }
    if (stat)
    {
        stat->calls++; std::memcpy(&stat->table, m, 8);
        stat->offset[0] = offset ? offset[0] : 0; stat->offset[1] = offset ? offset[1] : 0;
        std::memcpy(&stat->trans[0], m + 0xAC4, 4); std::memcpy(&stat->trans[1], m + 0xAC8, 4);
        std::memcpy(&stat->vw, m + 0x1D0, 4); std::memcpy(&stat->vh, m + 0x1D4, 4); std::memcpy(&stat->camera, m + 0x170, 4);
        std::memcpy(&stat->origin[0], m + 0x198, 4); std::memcpy(&stat->origin[1], m + 0x1A0, 4);
        std::memcpy(&stat->extent[0], m + 0x1A8, 4); std::memcpy(&stat->extent[1], m + 0x1AC, 4);
    }
    ReleaseSRWLockExclusive(&g_statLock);
}


// ---- text on the canvas: pin names on the big map (1.12) ----
// GraphicsCanvas::RenderColoredText2d(x, y, const char* text, const std::string& style, const Color&, FontLayout) takes the font as the NAME OF A STYLE RECORD (a std::string). The engine looks the style up with
// StyleManager::GetStyle and reads the result without checking it (Engine.dll 0x9ee20 and 0x9f860: GetStyle is called and [rax+0x48..0x6c] read at once), so a wrong name would crash the game.
// The module therefore asks StyleManager::GetStyle itself first and draws text only when that gives a style. The std::string is built by hand in the MSVC x64 release layout
// (16 bytes of inline buffer or a pointer, size, capacity; a capacity of 16 or more means "pointer"), around a buffer of ours that stays alive; the engine only reads it.
static bool Readable(const void* p, size_t n);   // defined further down
static inline bool Readable(const void* p) { return Readable(p, 8); }
struct MsvcString { union { char buf[16]; char* ptr; }; unsigned long long size, cap; };
static std::atomic<int> g_pinNameMode{1};   // 0 off, 1 only next to the mouse pointer, 2 always
static MsvcString g_textStyle;
static bool g_textTried = false, g_textOk = false;
using TextFn = void(__fastcall*)(void*, int, int, const char*, const MsvcString*, const float*, int);
static TextFn g_text = nullptr;
static void TextInit()
{
    if (g_textTried) return;
    g_textTried = true;
    HMODULE engine = GetModuleHandleA("Engine.dll"); if (!engine) return;
    using GetMgrFn = void*(__fastcall*)(); using GetStyleFn = void*(__fastcall*)(void*, const MsvcString*);
    GetMgrFn getMgr = reinterpret_cast<GetMgrFn>(GetProcAddress(engine, "?Get@?$Singleton@VStyleManager@GAME@@@GAME@@SAPEAVStyleManager@2@XZ"));
    GetStyleFn getStyle = reinterpret_cast<GetStyleFn>(GetProcAddress(engine, "?GetStyle@StyleManager@GAME@@QEAAPEAUFontStyle@2@AEBV?$basic_string@DU?$char_traits@D@std@@V?$allocator@D@2@@std@@@Z"));
    g_text = reinterpret_cast<TextFn>(GetProcAddress(engine, "?RenderColoredText2d@GraphicsCanvas@GAME@@QEAAXHHPEBDAEBV?$basic_string@DU?$char_traits@D@std@@V?$allocator@D@2@@std@@AEBVColor@2@W4FontLayout@2@@Z"));
    if (!getMgr || !getStyle || !g_text) { Log("pin names: text functions not found in Engine.dll"); return; }
    static const char kName[] = "records/ui/styles/text/style_textwhite_sizen.dbr";   // the HUD's own font (hudFont in hud_mastertable.dbr), so it is loaded
    std::memset(&g_textStyle, 0, sizeof(g_textStyle));
    g_textStyle.ptr = const_cast<char*>(kName); g_textStyle.size = sizeof(kName) - 1; g_textStyle.cap = sizeof(kName) - 1;   // 49 characters: pointer form
    void* mgr = getMgr();
    if (!Readable(mgr, 8)) { Log("pin names: no style manager"); return; }
    void* style = getStyle(mgr, &g_textStyle);
    if (!Readable(style, 8) || !Readable(static_cast<unsigned char*>(style) + 0x60, 8)) { Log("pin names: the game has no style '%s' (GetStyle gave %p)", kName, style); return; }
    g_textOk = true; Log("pin names: text style found (%p)", style);
}

// canvas size in pixels (0 when unknown)
static bool CanvasSize(void* canvas, int* w, int* h)
{
    typedef int (__fastcall* DimFn)(void*);
    static DimFn cw = nullptr, ch = nullptr;
    if (!cw) { HMODULE engine = GetModuleHandleA("Engine.dll"); cw = reinterpret_cast<DimFn>(GetProcAddress(engine, "?GetWidth@GraphicsCanvas@GAME@@QEBAHXZ")); ch = reinterpret_cast<DimFn>(GetProcAddress(engine, "?GetHeight@GraphicsCanvas@GAME@@QEBAHXZ")); }
    if (!cw || !ch || !canvas) return false;
    *w = cw(canvas); *h = ch(canvas);
    return *w >= 100 && *h >= 100 && *w <= 16000 && *h <= 16000;
}

// where the mouse pointer is in canvas pixels (the canvas can be scaled against the window); false when unknown
static bool MouseInCanvas(void* canvas, float* mx, float* my)
{
    typedef int (__fastcall* DimFn)(void*);
    static DimFn cw = nullptr, ch = nullptr; static HWND win = nullptr;
    if (!cw) { HMODULE engine = GetModuleHandleA("Engine.dll"); cw = reinterpret_cast<DimFn>(GetProcAddress(engine, "?GetWidth@GraphicsCanvas@GAME@@QEBAHXZ")); ch = reinterpret_cast<DimFn>(GetProcAddress(engine, "?GetHeight@GraphicsCanvas@GAME@@QEBAHXZ")); }
    if (!cw || !ch) return false;
    if (!win || !IsWindow(win))
    {   // the biggest visible top-level window of this process is the game window
        struct Find { HWND best; long area; } f = { nullptr, 0 };
        EnumWindows([](HWND h, LPARAM l) -> BOOL { Find* f = reinterpret_cast<Find*>(l); DWORD pid = 0; GetWindowThreadProcessId(h, &pid); RECT r; if (pid == GetCurrentProcessId() && IsWindowVisible(h) && GetClientRect(h, &r)) { const long a = (r.right - r.left) * (r.bottom - r.top); if (a > f->area) { f->area = a; f->best = h; } } return TRUE; }, reinterpret_cast<LPARAM>(&f));
        win = f.best;
    }
    if (!win) return false;
    POINT pt; RECT rc; if (!GetCursorPos(&pt) || !ScreenToClient(win, &pt) || !GetClientRect(win, &rc) || rc.right < 100 || rc.bottom < 100) return false;
    const int W = cw(canvas), H = ch(canvas); if (W < 100 || H < 100 || W > 16000 || H > 16000) return false;
    *mx = pt.x * static_cast<float>(W) / rc.right; *my = pt.y * static_cast<float>(H) / rc.bottom;
    return true;
}

static const float kLinePresets[7][3] = { {0.55f, 0.88f, 1.0f}, {1.0f, 1.0f, 1.0f}, {1.0f, 0.84f, 0.45f}, {0.55f, 1.0f, 0.65f}, {1.0f, 0.55f, 0.55f}, {0.80f, 0.62f, 1.0f}, {1.0f, 0.72f, 0.35f} };   // ice blue, white, gold, green, red, violet, orange
static const int kPinKinds = 16;   // 0 spawn area, 1 regular, 2 hero, 4 champion, 7 boss or quest, 8 devotion shrine, 9 entrance (dungeon door, cave, boat; not on the big map), 10 lore note, 11 rift gate, 12 radar quest objective, 13 radar point of interest (3, 5, 6, 14 and 15 are free)
static std::atomic<bool> g_kindShow[kPinKinds] = { {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true}, {true} };
static std::atomic<int> g_kindColor[kPinKinds] = { {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1}, {-1} };   // -1 = the kind's own colour, else a preset of kLinePresets
static std::atomic<float> g_pinSize{1.f};
static std::atomic<bool> g_pinArrows{true};
static bool PinShown(int kind) { return kind < 0 || kind >= kPinKinds || g_kindShow[kind].load(std::memory_order_relaxed); }
static const float* PinColor(int kind)
{
    static const float c[kPinKinds][4] = { {1.f,.82f,.35f,1.f}, {.20f,.88f,.79f,1.f}, {.67f,.50f,1.f,1.f}, {.30f,.67f,1.f,1.f}, {1.f,.60f,.32f,1.f}, {.95f,.77f,.40f,1.f}, {.8f,.86f,.94f,1.f}, {1.f,.15f,.1f,1.f},
                                           {1.f,.92f,.45f,1.f}, {.85f,.95f,1.f,1.f}, {.55f,.80f,1.f,1.f}, {.80f,.55f,1.f,1.f},
                                           {1.f,.45f,.35f,1.f}, {.55f,.88f,1.f,1.f}, {.8f,.8f,.8f,1.f}, {.8f,.8f,.8f,1.f} };
    const int k = kind < 0 || kind >= kPinKinds ? 1 : kind;
    const int o = g_kindColor[k].load(std::memory_order_relaxed);
    static float custom[kPinKinds][4];
    if (o >= 0 && o < 7) { for (int i = 0; i < 3; ++i) custom[k][i] = kLinePresets[o][i]; custom[k][3] = 1.f; return custom[k]; }
    return c[k];
}
static void DrawMarker(void* canvas, float x, float y, int kind, float scale = 1.f)
{
    static const float outline[4] = { .03f, .067f, .114f, 1.f };
    const float h = 5.f * scale, hi = 3.f * scale;
    const float outer[4] = { x - h, y - h, 2 * h, 2 * h }, inner[4] = { x - hi, y - hi, 2 * hi, 2 * hi };
    g_rect(canvas, outer, outline); g_rect(canvas, inner, PinColor(kind));
}

// Opacity of the BIG map: the map widget keeps the opacity it draws its picture with at +0x1B70 (the colour {1,1,1,alpha} of the final quad, read in the render function at RVA 0x176EB5).
// The minimap gets its value from the HUD (see MAPALPHA below), the big map keeps 1.0; while a value below 1 is set it is written into the big map widget before every draw.
static std::atomic<bool> g_bigAlphaOn{false};
static std::atomic<float> g_bigAlpha{1.0f};

// Minimap modes (1.23): key N switches between 1 = the game's minimap and 2 = the same minimap showing more area. The minimap widget (flag byte +0x161 set, small viewport) keeps its zoom at +0xACC (the zoom
// in use, read by the render function) and +0xAD0 (the target); the game's update step sets both to 20 (small) or 30 (large, widget mode +0x38 == 4) every frame, so the value is written here, after that
// update and just before the drawing: base * factor. A bigger number shows more of the world. The key is only watched while MINIMAP switched it on.
static std::atomic<int> g_miniMode{1};
static std::atomic<bool> g_outlineEnabled{false};                 // mode 3 (outline map) takes part in the N cycle
static std::atomic<int> g_obsColor[4] = { {6}, {6}, {6}, {5} };   // colour preset of the obstacle boxes: decorations (1), breakables and containers (2), scripted objects (8), set pieces (16)
static std::atomic<bool> g_outFull{false};   // the outline map fills the whole screen (slower) instead of a circle of the chosen radius around the character
static std::atomic<int> g_drawnLines{0};   // lines the last frame of the outline map sent to the game (for the log)
static std::atomic<int> g_outWidth{1}, g_outColor{0}; static std::atomic<bool> g_outGlow{false};   // outline look: line width in pixels (1 to 3), colour preset, soft glow around the lines
static std::atomic<float> g_outAlpha{0.6f}, g_outScale{5.0f}, g_outRadius{60.0f};   // line opacity, pixels per world unit, world radius drawn around the player
static void NavDrawOutline(void* map, void* canvas, const float* offset);
static std::atomic<float> g_miniFactor{2.0f};
static std::atomic<bool> g_miniKeyOn{false};
static std::atomic<float> g_miniSize{1.7f};
// Window size of the minimap in mode 2: the game's own widget methods are called (Grim Dawn.exe + 0x175080 SetSize(widget, w, h): writes the size at +0xAA8/+0xAAC, destroys the picture surface so that the
// next drawing makes a new one of that size; + 0x175790 SetPosition(widget, vec2*): writes +0xAC4/+0xAC8). They are called from the minimap's own drawing call (same thread as the game's), the window keeps its
// right edge and top, so it grows to the left and downwards. What the game stores when it sets the mode itself is taken as the base size again.
using WidgetSetSizeFn = void(__fastcall*)(void*, int, int);
using WidgetSetPosFn = void(__fastcall*)(void*, const float*);
static void* g_miniWidget = nullptr;
static bool g_miniApplied = false;
static float g_miniBase[4] = {0, 0, 0, 0};       // x, y, w, h the game had set
static float g_miniNow[4] = {0, 0, 0, 0};        // x, y, w, h we set
static bool MiniWidgetCodeOk(uintptr_t* setSize, uintptr_t* setPos)
{
    const uintptr_t exe = reinterpret_cast<uintptr_t>(GetModuleHandleA(nullptr));
    static const unsigned char sizeHead[10] = { 0x48, 0x89, 0x5C, 0x24, 0x10, 0x48, 0x89, 0x6C, 0x24, 0x18 };
    static const unsigned char posHead[10] = { 0x40, 0x53, 0x48, 0x83, 0xEC, 0x40, 0xF2, 0x0F, 0x10, 0x02 };
    unsigned char a[10] = {0}, b[10] = {0};
    if (!ReadMem(reinterpret_cast<const void*>(exe + 0x175080), a, 10) || !ReadMem(reinterpret_cast<const void*>(exe + 0x175790), b, 10)) return false;
    if (std::memcmp(a, sizeHead, 10) != 0 || std::memcmp(b, posHead, 10) != 0) return false;
    *setSize = exe + 0x175080; *setPos = exe + 0x175790; return true;
}
// The silver ring (and the marker on it) around the minimap are two bitmap widgets inside the minimap widget (+0xBF8 and +0xC58). SetSize puts them into the middle of the window at their own size, so in the bigger
// window they would sit small in the middle. In mode 2 both are moved far outside the screen through their own SetPosition (vtable slot +0x90, the call the game makes in SetSize); back in mode 1 the SetSize
// of the base size puts them where they belong.
static void MiniHideFrames(unsigned char* w)
{
    const uintptr_t exe = reinterpret_cast<uintptr_t>(GetModuleHandleA(nullptr));
    const auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(exe); const auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(exe + dos->e_lfanew);
    const uintptr_t end = exe + nt->OptionalHeader.SizeOfImage;
    static const float away[2] = { -20000.f, -20000.f };
    for (const size_t offset : { static_cast<size_t>(0xBF8), static_cast<size_t>(0xC58) })
    {
        uintptr_t vtable = 0, fn = 0;
        if (!ReadMem(w + offset, &vtable, 8) || !vtable || !ReadMem(reinterpret_cast<const void*>(vtable + 0x90), &fn, 8) || fn < exe || fn >= end) continue;   // not what it should be: leave it
        reinterpret_cast<void(__fastcall*)(void*, const float*, int, bool)>(fn)(w + offset, away, 0, true);
    }
}
static bool g_mini3Hidden = false;
// Mode 3: first put the window as the game had it (if mode 2 had made it bigger), remember that as the base, then move the ring away; the return to mode 1 restores through MiniWindow(false).
static void MiniRingAway(unsigned char* w);
static void MiniWindow(unsigned char* w, bool on)
{
    uintptr_t setSize = 0, setPos = 0;
    if (!MiniWidgetCodeOk(&setSize, &setPos)) return;
    float cur[4]; std::memcpy(&cur[0], w + 0xAC4, 4); std::memcpy(&cur[1], w + 0xAC8, 4); std::memcpy(&cur[2], w + 0xAA8, 4); std::memcpy(&cur[3], w + 0xAAC, 4);
    if (!(cur[2] >= 40.f && cur[2] <= 1200.f && cur[3] >= 40.f && cur[3] <= 1200.f)) return;
    auto setBoth = [&](const float* r) { const float pos[2] = { r[0], r[1] }; reinterpret_cast<WidgetSetPosFn>(setPos)(w, pos); reinterpret_cast<WidgetSetSizeFn>(setSize)(w, static_cast<int>(r[2] + 0.5f), static_cast<int>(r[3] + 0.5f)); };
    if (!on)
    {
        if (g_miniApplied && w == g_miniWidget) { setBoth(g_miniBase); Log("minimap window back to %.0f x %.0f", g_miniBase[2], g_miniBase[3]); }
        g_miniApplied = false; return;
    }
    const bool ours = g_miniApplied && w == g_miniWidget && std::fabs(cur[2] - g_miniNow[2]) < 0.6f && std::fabs(cur[3] - g_miniNow[3]) < 0.6f;
    if (ours) return;   // already in place
    std::memcpy(g_miniBase, cur, sizeof(cur)); g_miniWidget = w;   // new or changed by the game: this is the base now
    const float k = g_miniSize.load(std::memory_order_relaxed);
    g_miniNow[2] = cur[2] * k; g_miniNow[3] = cur[3] * k;
    g_miniNow[0] = cur[0] + cur[2] - g_miniNow[2]; g_miniNow[1] = cur[1];   // right edge and top stay
    setBoth(g_miniNow); MiniHideFrames(w); g_miniApplied = true;
    Log("minimap window %.0f x %.0f -> %.0f x %.0f at %.0f,%.0f", cur[2], cur[3], g_miniNow[2], g_miniNow[3], g_miniNow[0], g_miniNow[1]);
}
static void MiniRingAway(unsigned char* w)
{
    if (g_miniApplied && w == g_miniWidget) MiniWindow(w, false);   // from mode 2: back to the base size first
    float cur[4]; std::memcpy(&cur[0], w + 0xAC4, 4); std::memcpy(&cur[1], w + 0xAC8, 4); std::memcpy(&cur[2], w + 0xAA8, 4); std::memcpy(&cur[3], w + 0xAAC, 4);
    if (!(cur[2] >= 40.f && cur[2] <= 1200.f && cur[3] >= 40.f && cur[3] <= 1200.f)) return;
    std::memcpy(g_miniBase, cur, sizeof(cur)); std::memcpy(g_miniNow, cur, sizeof(cur)); g_miniWidget = w;
    MiniHideFrames(w); g_miniApplied = true;
    Log("outline map: silver ring moved away (window %.0f x %.0f stays)", cur[2], cur[3]);
}
static void MapRenderBody(void* map, void* canvas, const float* offset);

// the pins on a map widget (the big map, or the minimap of the N modes): world position -> the widget's camera -> canvas. left/top = where the widget's picture starts on the canvas; a circular widget (the minimap)
// only shows pins inside the circle. Names: 0 none, 1 next to the mouse pointer, 2 always.
static void DrawPinsOnMap(void* canvas, const void* cameraObject, const void* viewport, float left, float top, float vw, float vh, bool circular, int nameMode, const Pin* pins, const std::atomic<int>& pinTotalRef)
{
    float mx = -1e6f, my = -1e6f; bool haveMouse = false;
    if (nameMode != 0) { TextInit(); if (g_textOk && nameMode == 1) haveMouse = MouseInCanvas(canvas, &mx, &my); }
    int hovered = 0;
    const float frameX = g_pinFrameX.load(std::memory_order_relaxed), frameZ = g_pinFrameZ.load(std::memory_order_relaxed);
    float charWidth = 0.f; { int cW = 0, cH = 0; if (nameMode != 0 && CanvasSize(canvas, &cW, &cH)) charWidth = 0.0102f * cH; }
    const float mapLeft = left, mapRight = left + vw, radius = (vw < vh ? vw : vh) * 0.5f;
    const float pinScale = g_pinSize.load(std::memory_order_relaxed);
    AcquireSRWLockShared(&g_pinLock);
    const int pinTotal = pinTotalRef.load(std::memory_order_relaxed);   // read inside the lock: a MAPPINS that shrinks the list cannot leave this frame with the old count
    for (int i = 0; i < pinTotal; ++i)
    {
        if (!PinShown(pins[i].kind) || (pins[i].kind == 9 && !circular && vw > 300.f)) continue;   // entrances are for the minimap and the outline map: the big map has the game's own door icons
        const float world[3] = { pins[i].x - frameX, 0.f, pins[i].z - frameZ }; float p[2] = { 0, 0 };
        g_project(cameraObject, p, world, viewport);
        if (!(p[0] >= 0 && p[1] >= 0 && p[0] <= vw && p[1] <= vh)) continue;
        if (circular) { const float dx = p[0] - vw * 0.5f, dy = p[1] - vh * 0.5f; if (dx * dx + dy * dy > radius * radius) continue; }
        const float sx = p[0] + left, sy = p[1] + top;
        DrawMarker(canvas, sx, sy, pins[i].kind, pinScale);
        g_drawn++;
        if (nameMode != 0 && g_textOk && pins[i].name[0])
        {
            const float dx = sx - mx, dy = sy - my;
            if (nameMode == 2 || (haveMouse && hovered < 8 && dx * dx + dy * dy <= 14.f * 14.f))
            {   // always: one label per pin; near the pointer: the labels of the pins under it, one below the other. A name that would run out of the map window on the right goes to the left of its pin
                // (the width is estimated: about one hundredth of the screen height per character)
                int tx0 = static_cast<int>(sx) + 9;
                if (charWidth > 0.f) { const float textWidth = static_cast<float>(std::strlen(pins[i].name)) * charWidth; if (sx + 9.f + textWidth > mapRight && sx - 9.f - textWidth > mapLeft) tx0 = static_cast<int>(sx - 9.f - textWidth); }
                g_text(canvas, tx0, static_cast<int>(sy) - 9 + (nameMode == 1 ? hovered * 16 : 0), pins[i].name, &g_textStyle, PinColor(pins[i].kind), 0);
                if (nameMode == 1) ++hovered;
            }
        }
    }
    ReleaseSRWLockShared(&g_pinLock);
}

static void __fastcall MapRenderWrapper(void* map, void* canvas, const float* offset)
{
    InFlightEnter();
    MapRenderBody(map, canvas, offset);
    InFlightLeave();
}
static void MapRenderBody(void* map, void* canvas, const float* offset)
{
    if (map)
    {
        unsigned char* w = static_cast<unsigned char*>(map);
        const int miniMode = g_miniMode.load(std::memory_order_relaxed);
        if (miniMode == 2)
        {
            if (g_mini3Hidden) { g_miniApplied = false; g_mini3Hidden = false; }   // from mode 3 (ring away, window as the game had it): mode 2 takes the current size as its base
            int mode = 0, vw = 0; float current = 0.f;
            std::memcpy(&mode, w + 0x38, 4); std::memcpy(&vw, w + 0x1D0, 4); std::memcpy(&current, w + 0xACC, 4);
            const bool isMini = w[0x161] == 1 && (w == g_miniWidget || (vw > 0 && vw < 300));   // the floating minimap (small viewport the first time; then known by its address)
            if (isMini && current >= 1.f && current <= 400.f)
            {
                MiniWindow(w, g_miniSize.load(std::memory_order_relaxed) > 1.001f);
                const float zoom = (mode == 4 ? 30.f : 20.f) * g_miniFactor.load(std::memory_order_relaxed);
                std::memcpy(w + 0xACC, &zoom, 4); std::memcpy(w + 0xAD0, &zoom, 4);
            }
        }
        else if (miniMode == 1 && g_miniApplied && w == g_miniWidget) { MiniWindow(w, false); g_mini3Hidden = false; }   // back to mode 1: size and position (and the silver ring) as the game had them
        if (miniMode == 1 && w[0x161] == 1) { int vw1 = 0; std::memcpy(&vw1, w + 0x1D0, 4); if (vw1 > 0 && vw1 < 300 && w != g_miniWidget) { g_miniWidget = w; g_miniApplied = false; } }   // remember the minimap window while it has its normal size
        if (miniMode == 3 && w[0x161] == 1 && w != g_miniWidget)
        {   // another character was loaded while mode 3 was on: the minimap window is a new object, recognised by its normal size
            int vw3 = 0; std::memcpy(&vw3, w + 0x1D0, 4);
            if (vw3 > 0 && vw3 < 300) { g_miniWidget = w; g_miniApplied = false; g_mini3Hidden = false; }
        }
        if (miniMode == 3 && w[0x161] == 1 && w == g_miniWidget)
        {   // mode 3: the minimap is not drawn, the outline map is drawn instead, and the silver ring around the minimap is moved away like in mode 2
            if (!g_mini3Hidden) { MiniRingAway(w); g_mini3Hidden = true; }
            NavDrawOutline(map, canvas, offset); return;
        }
        if (miniMode != 3) g_mini3Hidden = false;
    }
    if (g_bigAlphaOn.load(std::memory_order_relaxed) && map)
    {
        unsigned char* w = static_cast<unsigned char*>(map);
        int camera = 0, vw = 0, vh = 0; float current = -1.f;
        std::memcpy(&camera, w + 0x170, 4); std::memcpy(&vw, w + 0x1D0, 4); std::memcpy(&vh, w + 0x1D4, 4); std::memcpy(&current, w + 0x1B70, 4);
        if (camera == 1 && w[0x161] != 1 && vw >= 300 && vh >= 200 && vw <= 8000 && vh <= 8000 && current >= 0.f && current <= 1.0001f)   // the big map only (the minimap carries the flag at +0x161, also when mode 2 made it wider than 300 px), and only if the field looks like an opacity
        {
            const float alpha = g_bigAlpha.load(std::memory_order_relaxed);
            std::memcpy(w + 0x1B70, &alpha, 4);
            if (alpha >= 0.9999f) g_bigAlphaOn.store(false, std::memory_order_relaxed);   // 1.0 written once: the game's own value is back, nothing more to do
        }
    }
    g_renderOriginal(map, canvas, offset);   // the game's own drawing (and the official radar's hook behind it) first
    Record(map, offset);
    if (!g_project || !g_rect || !canvas || !(g_drawPins.load(std::memory_order_relaxed) || g_drawCross.load(std::memory_order_relaxed) || g_pinsMini.load(std::memory_order_relaxed) || g_radarCount > 0)) return;
    const unsigned char* m = static_cast<const unsigned char*>(map);
    int camera = 0, vw = 0, vh = 0;
    std::memcpy(&camera, m + 0x170, 4); std::memcpy(&vw, m + 0x1D0, 4); std::memcpy(&vh, m + 0x1D4, 4);
    const bool isMiniWidget = camera == 1 && m[0x161] == 1 && (m == g_miniWidget || (vw > 0 && vw < 300));   // by flag and address: width alone fails in mode 2 (the window grows up to 2.5 times)
    if (isMiniWidget && vw >= 50 && vw <= 1200 && vh >= 50 && vh <= 1200 && (g_miniMode.load(std::memory_order_relaxed) == 1 || g_miniMode.load(std::memory_order_relaxed) == 2))
    {   // the minimap (normal or with more area): the pins inside its circle, names only next to the mouse pointer; in the bigger minimap (mode 2) also the In-Game Radar's markers, because the radar of the bridge
        // does not draw there (its geometry check fails for the resized window); in mode 1 the radar draws itself
        float mtx = 0, mty = 0; std::memcpy(&mtx, m + 0xAC4, 4); std::memcpy(&mty, m + 0xAC8, 4);
        const float mox = offset ? offset[0] : 0.f, moy = offset ? offset[1] : 0.f;
        const int names = g_pinNameMode.load(std::memory_order_relaxed);
        if (g_pinsMini.load(std::memory_order_relaxed) && g_pinCount > 0)
            DrawPinsOnMap(canvas, m + 0x170, m + 0x1C8, mtx + mox, mty + moy, static_cast<float>(vw), static_cast<float>(vh), true, names > 1 ? 1 : names, g_pins, g_pinCount);
        if (g_miniMode.load(std::memory_order_relaxed) == 2 && g_radarCount > 0)
            DrawPinsOnMap(canvas, m + 0x170, m + 0x1C8, mtx + mox, mty + moy, static_cast<float>(vw), static_cast<float>(vh), true, names > 1 ? 1 : names, g_radarPins, g_radarCount);
        return;
    }
    if (camera != 1 || isMiniWidget || vw < 300 || vh < 200 || vw > 8000 || vh > 8000) return;   // the big map only (the minimap viewport is about 150 px, up to about 400 with more area)
    float tx = 0, ty = 0; std::memcpy(&tx, m + 0xAC4, 4); std::memcpy(&ty, m + 0xAC8, 4);
    const float ox = offset ? offset[0] : 0.f, oy = offset ? offset[1] : 0.f;
    const void* cameraObject = m + 0x170; const void* viewport = m + 0x1C8;
    if (g_drawCross.load(std::memory_order_relaxed))
    {
        float cx = 0, cz = 0; std::memcpy(&cx, m + 0x198, 4); std::memcpy(&cz, m + 0x1A0, 4);   // camera origin = the world point the map is centred on
        const float world[3] = { cx, 0.f, cz }; float p[2] = { 0, 0 };
        g_project(cameraObject, p, world, viewport);
        DrawMarker(canvas, p[0] + tx + ox, p[1] + ty + oy, 7);
        DrawMarker(canvas, tx + ox + vw * 0.5f, ty + oy + vh * 0.5f, 2);   // geometric centre of the map window for comparison
    }
    if (g_drawPins.load(std::memory_order_relaxed)) DrawPinsOnMap(canvas, cameraObject, viewport, tx + ox, ty + oy, static_cast<float>(vw), static_cast<float>(vh), false, g_pinNameMode.load(std::memory_order_relaxed), g_pins, g_pinCount);
}

/// Finds the render entry (the slot holding exe+renderRva) in the first slots of the map table and replaces it with the wrapper. Returns an error text or nullptr.
static const char* WatchMap(uintptr_t tableRva, uintptr_t renderRva, bool on)
{
    HMODULE exe = GetModuleHandleA(nullptr);
    if (!on)
    {
        g_drawPins = false; g_drawCross = false; g_miniKeyOn.store(false); g_miniMode.store(1);
        for (int i = 0; i < 40 && *reinterpret_cast<volatile bool*>(&g_miniApplied); ++i) Sleep(25);   // the minimap window is put back by the next drawing call (it must be done on the game's drawing thread)
   // the hook goes: nothing writes the minimap zoom any more, the game's own value is back next frame
        if (g_bigAlphaOn.exchange(false))
        {   // the game may not rewrite the opacity of the big map by itself: put 1.0 back into the big map widget(s) seen so far (a write that fails is just skipped)
            AcquireSRWLockShared(&g_statLock);
            for (int i = 0; i < g_statCount; ++i)
            {
                if (g_stats[i].camera != 1 || !g_stats[i].map) continue;
                unsigned char* w = static_cast<unsigned char*>(g_stats[i].map); float current = -1.f; const float one = 1.0f; SIZE_T written = 0;
                // the widget may be gone (another character was loaded) and its memory in use for something else: only write when it still is the same kind of object and still the big map
                void* table = nullptr; int camera = 0; unsigned char flag = 1;
                if (!ReadMem(w, &table, 8) || !table || table != g_stats[i].table || !ReadMem(w + 0x170, &camera, 4) || camera != 1 || !ReadMem(w + 0x161, &flag, 1) || flag == 1) continue;
                if (ReadMem(w + 0x1B70, &current, 4) && current >= 0.f && current <= 1.0001f) WriteProcessMemory(GetCurrentProcess(), w + 0x1B70, &one, 4, &written);
            }
            ReleaseSRWLockShared(&g_statLock);
        }
        if (g_renderSlot && g_renderOriginal)
        {
            // only put the original back when the slot still holds our wrapper (something else may have replaced it since); a failure is reported, the slot stays remembered
            if (*reinterpret_cast<void* volatile*>(g_renderSlot) != reinterpret_cast<void*>(&MapRenderWrapper))
                return "the map table slot was hooked by something else after us; the module stays loaded (a chain would call into freed memory)";
            {
                DWORD old = 0;
                if (!VirtualProtect(g_renderSlot, 8, PAGE_READWRITE, &old)) return "could not restore the map table slot (VirtualProtect failed)";
                *reinterpret_cast<void* volatile*>(g_renderSlot) = reinterpret_cast<void*>(g_renderOriginal);
                DWORD ig = 0; VirtualProtect(g_renderSlot, 8, old, &ig);
            }
        }
        g_renderSlot = nullptr;
        return nullptr;
    }
    if (g_renderSlot) return nullptr;
    {   // the numbers come over the control port: the table must lie in a non-executable section of the exe (all 24 slots), the render function in an executable one. Nothing is read or written otherwise.
        const unsigned char* base = reinterpret_cast<const unsigned char*>(exe);
        const auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base); const auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
        const IMAGE_SECTION_HEADER* sec = IMAGE_FIRST_SECTION(nt);
        auto inSection = [&](uintptr_t rva, uintptr_t size, bool wantCode)
        {
            for (int i = 0; i < nt->FileHeader.NumberOfSections; ++i)
            {
                const uintptr_t begin = sec[i].VirtualAddress, end = begin + (sec[i].Misc.VirtualSize ? sec[i].Misc.VirtualSize : sec[i].SizeOfRawData);
                const bool code = (sec[i].Characteristics & IMAGE_SCN_MEM_EXECUTE) != 0;
                const bool readable = (sec[i].Characteristics & IMAGE_SCN_MEM_READ) != 0, discardable = (sec[i].Characteristics & IMAGE_SCN_MEM_DISCARDABLE) != 0;
                if (rva >= begin && rva + size <= end) return code == wantCode && readable && !discardable;   // not .reloc or another discarded section
            }
            return false;
        };
        if (tableRva % 8 != 0 || !inSection(tableRva, 24 * 8, false)) return "the table address is not inside a data section of the game executable";
        if (!inSection(renderRva, 1, true)) return "the render address is not inside the code section of the game executable";
    }
    HMODULE engine = GetModuleHandleA("Engine.dll");
    if (!engine) return "Engine.dll is not loaded";
    g_project = reinterpret_cast<ProjectFn>(GetProcAddress(engine, "?Project@Camera@GAME@@QEBA?AVVec2@2@AEBVVec3@2@AEBVViewport@2@@Z"));
    g_rect = reinterpret_cast<RectFn>(GetProcAddress(engine, "?RenderRect@GraphicsCanvas@GAME@@QEAAXAEBVRect@2@AEBVColor@2@@Z"));
    if (!g_project || !g_rect) return "Camera::Project or GraphicsCanvas::RenderRect not found in Engine.dll";
    void** table = reinterpret_cast<void**>(reinterpret_cast<unsigned char*>(exe) + tableRva);
    void* render = reinterpret_cast<unsigned char*>(exe) + renderRva;
    int found = -1, count = 0;
    for (int i = 0; i < 24; ++i) if (table[i] == render) { found = i; ++count; }
    if (count != 1) return "the render function is not in the map table exactly once (the game build differs from the one the numbers were taken from)";
    g_renderOriginal = reinterpret_cast<RenderFn>(render);
    DWORD old = 0;
    if (!VirtualProtect(&table[found], 8, PAGE_READWRITE, &old)) return "VirtualProtect failed";
    *reinterpret_cast<void* volatile*>(&table[found]) = reinterpret_cast<void*>(&MapRenderWrapper);
    DWORD ig = 0; VirtualProtect(&table[found], 8, old, &ig);
    g_renderSlot = &table[found];
    Log("map watch on: table slot %d", found);
    return nullptr;
}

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


// ---- hover probe (read-only, 1.22) -----------------------------------------------------------------------------------------------------------------
// HLSCAN <Class> looks through the committed memory of the game for objects of that class (first 8 bytes = the class's Object table, looked up by exported name in
// Game.dll or Engine.dll, e.g. Destructible, FixedItemContainer, FixedItemBlastContainer, FixedItem) and keeps a copy of the first 0x500 bytes of up to 400 of them.
// HLDIFF reads them again and reports every object whose bytes changed since the last HLSCAN/HLDIFF (offset: old -> new), then keeps the new bytes as the base.
// Use: HLSCAN, put the mouse over one object (wall, chest, stump), HLDIFF, move the mouse away, HLDIFF. The hovered object shows which bytes the game sets for the
// highlight. Nothing is hooked, nothing is written; a read that fails is simply skipped.
static const int kHlMax = 400, kHlBytes = 0x500;
static unsigned char g_hlData[kHlMax][kHlBytes];
static uintptr_t g_hlAddr[kHlMax];
static int g_hlCount = 0;
static uintptr_t g_hlVtable = 0;
static char g_hlClass[96] = "";

static void* FindObjectTable(const char* cls)
{
    char name[200];
    const char* modules[] = { "Game.dll", "Engine.dll" };
    for (int m = 0; m < 2; ++m)
    {
        HMODULE module = GetModuleHandleA(modules[m]);
        if (!module) continue;
        std::snprintf(name, sizeof(name), "??_7%s@GAME@@6BObject@1@@", cls);
        if (void* p = reinterpret_cast<void*>(GetProcAddress(module, name))) return p;
        std::snprintf(name, sizeof(name), "??_7%s@GAME@@6B@", cls);
        if (void* p = reinterpret_cast<void*>(GetProcAddress(module, name))) return p;
    }
    return nullptr;
}

static void HlScan(SOCKET client, const char* cls)
{
    char line[300];
    for (const char* c = cls; *c; ++c) if (!((*c >= 'A' && *c <= 'Z') || (*c >= 'a' && *c <= 'z') || (*c >= '0' && *c <= '9') || *c == '_')) { Reply(client, "ERROR bad class name\nEND\n"); return; }
    void* table = FindObjectTable(cls); g_hlVtable = reinterpret_cast<uintptr_t>(table);
    if (!table) { std::snprintf(line, sizeof(line), "ERROR no object table exported for class %s\nEND\n", cls); Reply(client, line); return; }
    g_hlCount = 0; std::snprintf(g_hlClass, sizeof(g_hlClass), "%s", cls);
    SYSTEM_INFO info; GetSystemInfo(&info);
    unsigned char* address = static_cast<unsigned char*>(info.lpMinimumApplicationAddress);
    MEMORY_BASIC_INFORMATION region; unsigned long long scanned = 0; int total = 0;
    static unsigned char chunk[1 << 20];
    while (address < static_cast<unsigned char*>(info.lpMaximumApplicationAddress) && VirtualQuery(address, &region, sizeof(region)) == sizeof(region))
    {
        const bool readable = region.State == MEM_COMMIT && !(region.Protect & (PAGE_GUARD | PAGE_NOACCESS)) &&
            (region.Protect & (PAGE_READONLY | PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY));
        if (readable && region.Type != MEM_IMAGE)   // objects live on the heap; the vtable itself and code sit in the images
        {
            for (size_t done = 0; done < region.RegionSize; done += sizeof(chunk))
            {
                const size_t size = (region.RegionSize - done) < sizeof(chunk) ? region.RegionSize - done : sizeof(chunk);
                unsigned char* base = static_cast<unsigned char*>(region.BaseAddress) + done;
                if (!ReadMem(base, chunk, size)) continue;
                scanned += size;
                for (size_t i = 0; i + 8 <= size; i += 8)
                {
                    if (*reinterpret_cast<uintptr_t*>(chunk + i) != reinterpret_cast<uintptr_t>(table)) continue;
                    const unsigned char* object = base + i;
                    if (object >= chunk && object < chunk + sizeof(chunk)) continue;   // our own buffer
                    ++total;
                    if (g_hlCount < kHlMax && ReadMem(object, g_hlData[g_hlCount], kHlBytes)) g_hlAddr[g_hlCount++] = reinterpret_cast<uintptr_t>(object);
                }
            }
        }
        address = static_cast<unsigned char*>(region.BaseAddress) + region.RegionSize;
    }
    int flag474 = 0, flag475 = 0;
    for (int i = 0; i < g_hlCount; ++i) { if (g_hlData[i][0x474]) ++flag474; if (g_hlData[i][0x475]) ++flag475; }
    std::snprintf(line, sizeof(line), "HLSCAN class=%s table=%p found=%d kept=%d scanned=%llu MB, flag+0x474 set on %d, flag+0x475 set on %d\nEND\n",
                  cls, table, total, g_hlCount, scanned >> 20, flag474, flag475);
    Reply(client, line);
    Log("hover probe scan: %s found=%d kept=%d", cls, total, g_hlCount);
}

static void HlDiff(SOCKET client)
{
    char line[400];
    if (g_hlCount == 0) { Reply(client, "ERROR run HLSCAN <Class> first\nEND\n"); return; }
    int changedObjects = 0, unreadable = 0, shown = 0;
    static unsigned char now[kHlBytes];
    for (int i = 0; i < g_hlCount; ++i)
    {
        if (!ReadMem(reinterpret_cast<const void*>(g_hlAddr[i]), now, kHlBytes)) { ++unreadable; continue; }
        if (std::memcmp(now, g_hlData[i], kHlBytes) == 0) continue;
        ++changedObjects;
        if (shown < 12)
        {
            ++shown;
            std::snprintf(line, sizeof(line), "CHANGED %p (%s)", reinterpret_cast<void*>(g_hlAddr[i]), g_hlClass);
            char text[1400]; std::snprintf(text, sizeof(text), "%s\n", line);
            int listed = 0;
            for (int o = 0; o < kHlBytes && listed < 24; ++o)
                if (now[o] != g_hlData[i][o]) { char item[48]; std::snprintf(item, sizeof(item), "  +0x%X: %02X -> %02X\n", o, g_hlData[i][o], now[o]); if (std::strlen(text) + std::strlen(item) + 2 < sizeof(text)) std::strcat(text, item); ++listed; }
            Reply(client, text);
        }
        std::memcpy(g_hlData[i], now, kHlBytes);
    }
    // every call: which objects carry the highlight (+0x474) or outline (+0x475) byte right now, and whether the object is still alive (first qword unchanged since the scan)
    {
        char text[2000]; text[0] = 0; int on = 0;
        for (int i = 0; i < g_hlCount; ++i)
        {
            unsigned char cur[16];
            if (!ReadMem(reinterpret_cast<const void*>(g_hlAddr[i]), cur, 16)) continue;
            unsigned char f[2] = {0, 0};
            ReadMem(reinterpret_cast<const void*>(g_hlAddr[i] + 0x474), f, 2);
            bool alive = *reinterpret_cast<uintptr_t*>(cur) == g_hlVtable;
            if (f[0] || f[1] || !alive)
            {
                char item[96]; std::snprintf(item, sizeof(item), "FLAGS %p 474=%02X 475=%02X %s\n", reinterpret_cast<void*>(g_hlAddr[i]), f[0], f[1], alive ? "" : "(object gone: vtable overwritten)");
                if (std::strlen(text) + std::strlen(item) + 2 < sizeof(text)) std::strcat(text, item);
                ++on;
            }
        }
        if (on) Reply(client, text);
    }
    std::snprintf(line, sizeof(line), "HLDIFF class=%s objects=%d changed=%d (shown %d) unreadable=%d\nEND\n", g_hlClass, g_hlCount, changedObjects, shown, unreadable);
    Reply(client, line);
}

// ---- hover recorder (read-only, 1.22): Ctrl+Shift+F8 in the game window starts a recording of kRecSeconds; no Alt-Tab and no terminal needed ----
// The live object list comes from the game itself (ObjectManager::GetObjectList, called once per recording); only objects of the classes below are watched. Every 200 ms the first 0x500 bytes of each are
// compared with the sample before; the changes are kept as events and written to Z:\tmp\gdc-hover.log at the end, so the byte that toggles while you hover an object stands out
// (a byte that changes only a few times, at the moments you moved the mouse over/away) from animation noise (changes on every sample).
static const int kRecSeconds = 25, kRecMaxObjects = 4000, kRecMaxEvents = 30000;
static const char* const kRecClasses[] = { "Destructible", "FixedItemContainer", "FixedItemBlastContainer", "FixedItem", "FixedItemTeleport", "FixedItemShrine" };
static const int kRecClassCount = 6;
struct RecEvent { unsigned short obj; unsigned short off; unsigned char from, to; unsigned int ms; };
static bool g_recActive = false, g_recKeyDown = false;
static ULONGLONG g_recStart = 0, g_recLast = 0;
static int g_recCount = 0, g_recEvents = 0;
static uintptr_t g_recAddr[kRecMaxObjects];
static unsigned char g_recClass[kRecMaxObjects];
static unsigned char* g_recPrev = nullptr;      // kRecMaxObjects * kHlBytes
static unsigned char* g_recNow = nullptr;
static unsigned char* g_recFlips = nullptr;     // per object and byte: number of changes, saturating at 255
static RecEvent* g_recLog = nullptr;
static const int kRecFlagMax = 6000;
static RecEvent g_recFlagLog[kRecFlagMax];
static int g_recFlagCount = 0;

typedef void* (__fastcall* ObjMgrGetFn)();
typedef void (__fastcall* ObjMgrListFn)(void* self, void* vec);

static bool RecStart()
{
    HMODULE engine = GetModuleHandleA("Engine.dll");
    if (!engine) { Log("hover rec: Engine.dll not loaded"); return false; }
    ObjMgrGetFn get = reinterpret_cast<ObjMgrGetFn>(GetProcAddress(engine, "?Get@?$Singleton@VObjectManager@GAME@@@GAME@@SAPEAVObjectManager@2@XZ"));
    ObjMgrListFn list = reinterpret_cast<ObjMgrListFn>(GetProcAddress(engine, "?GetObjectList@ObjectManager@GAME@@QEBAXAEAV?$vector@PEBVObject@GAME@@@mem@@@Z"));
    typedef unsigned (__fastcall* CountFn)(void*);
    CountFn numObjects = reinterpret_cast<CountFn>(GetProcAddress(engine, "?GetNumObjects@ObjectManager@GAME@@QEBAIXZ"));
    if (!get || !list) { Log("hover rec: ObjectManager exports missing (get=%p list=%p)", reinterpret_cast<void*>(get), reinterpret_cast<void*>(list)); return false; }
    void* manager = get();
    if (!manager) { Log("hover rec: no ObjectManager instance (not in a game yet?)"); return false; }
    static unsigned char vec[64]; std::memset(vec, 0, sizeof(vec));
    list(manager, vec);   // fills a vector of Object* (a const getter); the buffer it allocates is left alone on purpose (one per recording)
    uintptr_t begin = *reinterpret_cast<uintptr_t*>(vec), end = *reinterpret_cast<uintptr_t*>(vec + 8);
    const unsigned expected = numObjects ? numObjects(manager) : 0;
    if (end < begin || (end - begin) % 8 != 0 || (end - begin) / 8 > 5000000) { Log("hover rec: the list has an unexpected layout (begin=%p end=%p expected %u objects)", reinterpret_cast<void*>(begin), reinterpret_cast<void*>(end), expected); return false; }
    const size_t total = (end - begin) / 8;
    uintptr_t tables[kRecClassCount];
    for (int c = 0; c < kRecClassCount; ++c) tables[c] = reinterpret_cast<uintptr_t>(FindObjectTable(kRecClasses[c]));
    if (!g_recPrev) g_recPrev = static_cast<unsigned char*>(VirtualAlloc(nullptr, (size_t)kRecMaxObjects * kHlBytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!g_recNow) g_recNow = static_cast<unsigned char*>(VirtualAlloc(nullptr, (size_t)kRecMaxObjects * kHlBytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!g_recFlips) g_recFlips = static_cast<unsigned char*>(VirtualAlloc(nullptr, (size_t)kRecMaxObjects * kHlBytes, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!g_recLog) g_recLog = static_cast<RecEvent*>(VirtualAlloc(nullptr, sizeof(RecEvent) * kRecMaxEvents, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!g_recPrev || !g_recNow || !g_recFlips || !g_recLog) { Log("hover rec: out of memory"); return false; }
    std::memset(g_recFlips, 0, (size_t)kRecMaxObjects * kHlBytes);
    g_recCount = 0; g_recEvents = 0; g_recFlagCount = 0;
    int perClass[kRecClassCount] = {0};
    for (size_t i = 0; i < total && g_recCount < kRecMaxObjects; ++i)
    {
        uintptr_t object = 0, vt = 0;
        if (!ReadMem(reinterpret_cast<const void*>(begin + i * 8), &object, 8) || !object) continue;
        if (!ReadMem(reinterpret_cast<const void*>(object), &vt, 8)) continue;
        for (int c = 0; c < kRecClassCount; ++c)
            if (tables[c] && vt == tables[c] && ReadMem(reinterpret_cast<const void*>(object), g_recPrev + (size_t)g_recCount * kHlBytes, kHlBytes))
            { g_recAddr[g_recCount] = object; g_recClass[g_recCount] = static_cast<unsigned char>(c); ++perClass[c]; ++g_recCount; break; }
    }
    Log("hover rec: START %d s. list has %zu objects (GetNumObjects says %u), watching %d: Destructible=%d FixedItemContainer=%d FixedItemBlastContainer=%d FixedItem=%d FixedItemTeleport=%d FixedItemShrine=%d",
        kRecSeconds, total, expected, g_recCount, perClass[0], perClass[1], perClass[2], perClass[3], perClass[4], perClass[5]);
    return g_recCount > 0;
}

static void RecFinish()
{
    g_recActive = false;
    FILE* f = std::fopen(TempPath("gdc-hover.log"), "a");
    if (!f) { Log("hover rec: cannot write gdc-hover.log"); return; }
    SYSTEMTIME t; GetLocalTime(&t);
    std::fprintf(f, "=== recording %02d:%02d:%02d, %d objects, %d change events, %d flag events%s ===\n", t.wHour, t.wMinute, t.wSecond, g_recCount, g_recEvents, g_recFlagCount, g_recEvents >= kRecMaxEvents ? " (log full)" : "");
    // per class: how many (object, byte) pairs changed often (noise) and how many only rarely (candidates)
    int noisy[kRecClassCount] = {0}, rare[kRecClassCount] = {0};
    for (int i = 0; i < g_recCount; ++i)
        for (int o = 0; o < kHlBytes; ++o) { unsigned char n = g_recFlips[(size_t)i * kHlBytes + o]; if (n > 8) ++noisy[g_recClass[i]]; else if (n > 0) ++rare[g_recClass[i]]; }
    for (int c = 0; c < kRecClassCount; ++c) std::fprintf(f, "class %s: noisy pairs=%d rare pairs=%d\n", kRecClasses[c], noisy[c], rare[c]);
    std::fprintf(f, "-- every change of +0x474 / +0x475 (highlight / outline byte), all objects --\n");
    for (int e = 0; e < g_recFlagCount; ++e)
    {
        const RecEvent& ev = g_recFlagLog[e];
        std::fprintf(f, "FLAG t=%5u ms %p %s +0x%X: %02X -> %02X\n", ev.ms, reinterpret_cast<void*>(g_recAddr[ev.obj]), kRecClasses[g_recClass[ev.obj]], ev.off, ev.from, ev.to);
    }
    std::fprintf(f, "-- all other rare changes --\n");
    int lines = 0;
    for (int i = 0; i < g_recCount && lines < 600; ++i)
    {
        bool header = false;
        for (int e = 0; e < g_recEvents && lines < 600; ++e)
        {
            const RecEvent& ev = g_recLog[e];
            if (ev.obj != i || g_recFlips[(size_t)i * kHlBytes + ev.off] > 8) continue;
            if (!header) { std::fprintf(f, "OBJECT %p %s\n", reinterpret_cast<void*>(g_recAddr[i]), kRecClasses[g_recClass[i]]); header = true; ++lines; }
            std::fprintf(f, "  t=%5u ms  +0x%03X: %02X -> %02X\n", ev.ms, ev.off, ev.from, ev.to); ++lines;
        }
    }
    std::fprintf(f, "=== end ===\n"); std::fclose(f);
    Log("hover rec: DONE, %d events, written to gdc-hover.log", g_recEvents);
    Beep(660, 150); Beep(660, 150);
}

// ---- Outline switch (1.22): the outline the game shows while you hover a destroyable or openable object (crates, barrels, jugs, chests, stumps, stone walls, ...), shown on all of them ----
// The game itself switches the outline on by calling the virtual function Actor::EnableOutline(true) on the hovered object (it sets the byte +0x475 and passes the value to the meshes) and off again
// when the mouse leaves. We call the same function for every live object of the classes below. Rules that keep it safe:
//  - the object list comes from the game (ObjectManager::GetObjectList) and is read again whenever GetNumObjects changes (objects added or removed while you walk or load) and every 3 s anyway;
//  - before every call the object's first qword is checked to still be the class vtable, and the vtable slot +0x338 must lead to the engine's own Actor::EnableOutline (an override is left alone);
//  - every second the call is repeated for all objects (an object whose meshes were rebuilt keeps the byte but loses the outline), in between only for objects whose byte is 0;
//  - switching off calls EnableOutline(false) for the same objects; SHUTDOWN and unloading switch it off first.
// Categories (the Companion's check boxes): 1 = loot containers, 2 = decoration (everything breakable: furniture, fences, barrels, walls, breakable doors). A class only takes part when its category is switched on (OUTLINE 1 <mask>).
static const char* const kOutlineClasses[] = { "Destructible", "FixedItemContainer", "FixedItemBlastContainer" };
static const int kOutlineClassCount = 3;
static const int kOutlineCat[kOutlineClassCount] = { 2, 1, 1 };
static std::atomic<int> g_outlineMask{3};
static bool g_forceOn = false;
static ULONGLONG g_forceListed = 0, g_forceLastAll = 0;
static int g_forceCount = 0, g_forceCalled = 0, g_forceSkipped = 0;
static unsigned g_forceNum = 0;
static const int kForceMax = 40000;
static uintptr_t g_forceAddr[kForceMax];
static uintptr_t g_forceVt[kOutlineClassCount] = {0, 0, 0};
static unsigned char g_forceVec[64];            // the game's own vector object; kept between calls so the game reuses its buffer instead of allocating a new one each time
static uintptr_t* g_forcePtrs = nullptr; static size_t g_forcePtrCap = 0;

static void* ObjectManagerInstance()
{
    HMODULE engine = GetModuleHandleA("Engine.dll"); if (!engine) return nullptr;
    ObjMgrGetFn get = reinterpret_cast<ObjMgrGetFn>(GetProcAddress(engine, "?Get@?$Singleton@VObjectManager@GAME@@@GAME@@SAPEAVObjectManager@2@XZ"));
    return get ? get() : nullptr;
}
static unsigned ObjectCount(void* manager)
{
    typedef unsigned (__fastcall* CountFn)(void*);
    static CountFn fn = nullptr;
    if (!fn) fn = reinterpret_cast<CountFn>(GetProcAddress(GetModuleHandleA("Engine.dll"), "?GetNumObjects@ObjectManager@GAME@@QEBAIXZ"));
    return fn && manager ? fn(manager) : 0;
}
static bool ForceList()
{
    HMODULE engine = GetModuleHandleA("Engine.dll"); if (!engine) return false;
    ObjMgrListFn list = reinterpret_cast<ObjMgrListFn>(GetProcAddress(engine, "?GetObjectList@ObjectManager@GAME@@QEBAXAEAV?$vector@PEBVObject@GAME@@@mem@@@Z"));
    void* manager = ObjectManagerInstance(); if (!list || !manager) return false;
    // GetObjectList APPENDS to the vector it is given (it reserves size()+count and push_backs): empty it first (end = begin, like clear(); the buffer is kept and reused),
    // otherwise the list grows by every object on each call, the old entries crowd out the new level and after a few minutes the size check fails (test79)
    *reinterpret_cast<uintptr_t*>(g_forceVec + 8) = *reinterpret_cast<uintptr_t*>(g_forceVec);
    list(manager, g_forceVec);
    uintptr_t begin = *reinterpret_cast<uintptr_t*>(g_forceVec), end = *reinterpret_cast<uintptr_t*>(g_forceVec + 8);
    if (end < begin || (end - begin) % 8 != 0 || (end - begin) / 8 > 5000000) { g_forceCount = 0; return false; }
    const size_t total = (end - begin) / 8;
    if (total > g_forcePtrCap)
    {
        if (g_forcePtrs) VirtualFree(g_forcePtrs, 0, MEM_RELEASE);
        g_forcePtrCap = total + 20000;
        g_forcePtrs = static_cast<uintptr_t*>(VirtualAlloc(nullptr, g_forcePtrCap * 8, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
        if (!g_forcePtrs) { g_forcePtrCap = 0; g_forceCount = 0; return false; }
    }
    if (total && !ReadMem(reinterpret_cast<const void*>(begin), g_forcePtrs, total * 8)) { g_forceCount = 0; return false; }
    for (int c = 0; c < kOutlineClassCount; ++c) g_forceVt[c] = (g_outlineMask.load() & kOutlineCat[c]) ? reinterpret_cast<uintptr_t>(FindObjectTable(kOutlineClasses[c])) : 0;
    g_forceCount = 0; g_forceNum = ObjectCount(manager);
    int over = 0;   // objects of the three classes beyond the capacity: they get no outline (counted so the log can say so)
    for (size_t i = 0; i < total; ++i)
    {
        const uintptr_t object = g_forcePtrs[i]; uintptr_t vt = 0;
        if (!object || !ReadMem(reinterpret_cast<const void*>(object), &vt, 8)) continue;
        for (int c = 0; c < kOutlineClassCount; ++c) if (g_forceVt[c] && vt == g_forceVt[c]) { if (g_forceCount < kForceMax) g_forceAddr[g_forceCount++] = object; else ++over; break; }
    }
    static int lastOver = 0;
    if (over != lastOver) { if (over > 0) Log("outline: LIMIT of %d objects reached, %d more objects of these classes get no outline", kForceMax, over); lastOver = over; }
    return true;
}
static void ForceApply(unsigned char value, bool all)
{
    static void* base = nullptr;
    if (!base) base = reinterpret_cast<void*>(GetProcAddress(GetModuleHandleA("Engine.dll"), "?EnableOutline@Actor@GAME@@UEAAX_N@Z"));
    int called = 0, skipped = 0;
    for (int i = 0; i < g_forceCount; ++i)
    {
        uintptr_t vt = 0, fn = 0; unsigned char cur = 0;
        if (!ReadMem(reinterpret_cast<const void*>(g_forceAddr[i]), &vt, 8)) continue;
        bool known = false; for (int c = 0; c < kOutlineClassCount; ++c) if (g_forceVt[c] && vt == g_forceVt[c]) known = true;
        if (!known) continue;   // freed or reused: leave it alone
        if (!ReadMem(reinterpret_cast<const void*>(vt + 0x338), &fn, 8) || !base) { ++skipped; continue; }
        {   // in Game.dll the slot is a one-instruction thunk "jmp qword ptr [rip+rel32]" (FF 25) into the import table: follow it to the engine function (a plain slot is taken as is)
            unsigned char code[6] = {0};
            if (ReadMem(reinterpret_cast<const void*>(fn), code, 6) && code[0] == 0xFF && code[1] == 0x25)
            {
                int rel = 0; std::memcpy(&rel, code + 2, 4); uintptr_t target = 0;
                if (!ReadMem(reinterpret_cast<const void*>(fn + 6 + rel), &target, 8)) { ++skipped; continue; }
                fn = target;
            }
        }
        if (fn != reinterpret_cast<uintptr_t>(base)) { ++skipped; continue; }
        if (!ReadMem(reinterpret_cast<const void*>(g_forceAddr[i] + 0x475), &cur, 1) || (cur == value && !all)) continue;
        reinterpret_cast<void (__fastcall*)(void*, bool)>(fn)(reinterpret_cast<void*>(g_forceAddr[i]), value != 0); ++called;
    }
    g_forceCalled = called; g_forceSkipped = skipped;
}
// OUTLINE 1 / 0: returns false with a reason when it cannot start
static bool OutlineSet(bool on, int mask, char* why, size_t whySize)
{
    if (!on)
    {
        if (g_forceOn) ForceApply(0, true);
        g_forceOn = false; Log("outline: OFF"); return true;
    }
    if (g_forceOn)
    {
        if (mask == g_outlineMask.load()) return true;
        ForceApply(0, true);   // categories changed while on: outlines off for the old set, new set listed and switched on
        g_outlineMask.store(mask);
        if (!ForceList()) { g_forceOn = false; std::snprintf(why, whySize, "OBJECT_LIST_FAILED"); return false; }
        ForceApply(1, true); Log("outline: categories %d, %d objects", mask, g_forceCount); return true;
    }
    g_outlineMask.store(mask);
    if (!ObjectManagerInstance()) { std::snprintf(why, whySize, "NO_OBJECT_MANAGER (is a game running?)"); return false; }
    if (!ForceList()) { std::snprintf(why, whySize, "OBJECT_LIST_FAILED"); return false; }
    g_forceOn = true; g_forceListed = g_forceLastAll = GetTickCount64();
    ForceApply(1, true);
    Log("outline: ON, %d objects, called %d, skipped %d", g_forceCount, g_forceCalled, g_forceSkipped);
    return true;
}
static void ForceTick()
{
    if (!g_forceOn) return;
    static ULONGLONG lastTick = 0; { const ULONGLONG t = GetTickCount64(); if (t - lastTick < 250) return; lastTick = t; }   // not on every 50 ms loop and every connection: each pass costs 2 to 5 ReadProcessMemory calls per object
    void* manager = ObjectManagerInstance();
    if (!manager) { g_forceCount = 0; return; }   // no game running right now (menu, loading): nothing to touch, the switch stays on and works again in the next level
    const ULONGLONG now = GetTickCount64();
    if (ObjectCount(manager) != g_forceNum || now - g_forceListed > 3000) { if (now - g_forceListed > 150) { ForceList(); g_forceListed = now; } }
    const bool all = now - g_forceLastAll > 1000; if (all) g_forceLastAll = now;
    ForceApply(1, all);
}


// ---- Map opacity (1.23 research): the game's HUD object holds the opacity of the floating map -------------------------------------------------------------------
// In the HUD record (hud_mastertable.dbr) floatingMapTransparency (default 0.65) is copied by the game into the HUD object at +0x67A4 and, when the map is switched to the floating modes 3 and 4,
// into +0x6780 (the value in use; modes 1 and 2 put 1.0 there). +0x67A0 holds floatingAreaNameY (6.0) and +0x67A8 the marker transparency (1.0). The object is found by that run of three floats.
// MAPALPHA ? reports what was found; MAPALPHA <0.05..1.0> writes the value into +0x6780 and +0x67A4 of the objects found. Nothing else is touched.
static uintptr_t g_hudAddr[4]; static int g_hudCount = 0; static float g_lastMapAlpha = 0.65f;
static bool FloatNear(float a, float b) { return a > b - 0.001f && a < b + 0.001f; }
static bool HudLooksRight(uintptr_t x)
{
    float f[3] = {0, 0, 0}, now[2] = {0, 0};
    if (!ReadMem(reinterpret_cast<const void*>(x + 0x67A0), f, 12) || !ReadMem(reinterpret_cast<const void*>(x + 0x6780), now, 8)) return false;
    return FloatNear(f[0], 6.f) && f[1] > 0.f && f[1] <= 1.0001f && FloatNear(f[2], 1.f) && now[0] > 0.f && now[0] <= 1.0001f && FloatNear(now[1], 1.f);
}
static int FindHud()
{
    g_hudCount = 0;
    const float want[3] = { 6.f, 0.65f, 1.f };
    SYSTEM_INFO info; GetSystemInfo(&info);
    unsigned char* address = static_cast<unsigned char*>(info.lpMinimumApplicationAddress);
    static unsigned char buffer[1 << 20];
    while (address < static_cast<unsigned char*>(info.lpMaximumApplicationAddress) && g_hudCount < 4)
    {
        MEMORY_BASIC_INFORMATION mbi;
        if (!VirtualQuery(address, &mbi, sizeof(mbi))) break;
        unsigned char* next = static_cast<unsigned char*>(mbi.BaseAddress) + mbi.RegionSize;
        if (mbi.State == MEM_COMMIT && mbi.Type == MEM_PRIVATE && mbi.Protect == PAGE_READWRITE)
            for (size_t offset = 0; offset < mbi.RegionSize && g_hudCount < 4; offset += sizeof(buffer) - 16)
            {
                const size_t chunk = (mbi.RegionSize - offset < sizeof(buffer)) ? mbi.RegionSize - offset : sizeof(buffer);
                if (!ReadMem(static_cast<unsigned char*>(mbi.BaseAddress) + offset, buffer, chunk)) break;
                for (size_t i = 0; i + 12 <= chunk && g_hudCount < 4; i += 4)
                    if (std::memcmp(buffer + i, want, 12) == 0)
                    {
                        const uintptr_t candidate = reinterpret_cast<uintptr_t>(mbi.BaseAddress) + offset + i - 0x67A0;
                        if (HudLooksRight(candidate)) g_hudAddr[g_hudCount++] = candidate;
                    }
                if (chunk < sizeof(buffer)) break;
            }
        if (next <= address) break;
        address = next;
    }
    Log("map opacity: %d HUD object(s) found", g_hudCount);
    return g_hudCount;
}


// ---- Walkability probe (1.23 mode 3, research): reads the engine's impassable grid around the player and writes it as text -----------------------------------------
// Only exported engine getters are called, every pointer is checked for readability first: player (from the object list) -> Entity::GetRegion -> Region::GetLevel -> Level::GetTerrain (a Terrain in open areas)
// -> TerrainBase::GetNumXSamples/GetNumYSamples, Terrain::GetTerrainVertex (cell size and position of a sample) and Terrain::IsImpassable(x, z). Writes Z:\tmp\gdc-navprobe.txt. Changes nothing in the game.
// Name of the real class of an object from its vtable (MSVC RTTI: vtable[-1] -> complete object locator -> type descriptor), for the probe's text only; "" when anything is unreadable
static void RttiName(const void* object, char* out, size_t cap)
{
    out[0] = 0;
    uintptr_t vt = 0, col = 0; int typeRva = 0, selfRva = 0;
    if (!ReadMem(object, &vt, 8) || !vt || !ReadMem(reinterpret_cast<const void*>(vt - 8), &col, 8) || !col) return;
    if (!ReadMem(reinterpret_cast<const void*>(col + 12), &typeRva, 4) || !ReadMem(reinterpret_cast<const void*>(col + 20), &selfRva, 4) || selfRva <= 0) return;
    const uintptr_t base = col - static_cast<uintptr_t>(selfRva);
    char name[96] = {0};
    if (!ReadMem(reinterpret_cast<const void*>(base + static_cast<uintptr_t>(typeRva) + 16), name, sizeof(name) - 1)) return;
    name[sizeof(name) - 1] = 0;
    for (size_t i = 0; i < cap - 1 && name[i]; ++i) { out[i] = name[i]; out[i + 1] = 0; }
}
static bool Readable(const void* p, size_t n) { unsigned char tmp[16]; return p && n <= sizeof(tmp) && ReadMem(p, tmp, n); }
static void NavProbe(float wx, float wz, char* answer, size_t cap)
{
    HMODULE engine = GetModuleHandleA("Engine.dll");
    FILE* out = std::fopen(TempPath("gdc-navprobe.txt"), "w");
    if (!engine || !out) { std::snprintf(answer, cap, "ERROR NO_ENGINE_OR_FILE\n"); if (out) std::fclose(out); return; }
    auto fail = [&](const char* why) { std::fprintf(out, "STOP: %s\n", why); std::fclose(out); std::snprintf(answer, cap, "ERROR NAVPROBE %s (details in gdc-navprobe.txt)\n", why); };
    typedef void*    (__fastcall* GetRegionFn)(void*);
    typedef void*    (__fastcall* GetLevelFn)(void*, bool);
    typedef void*    (__fastcall* GetTerrainFn)(void*);
    typedef unsigned (__fastcall* CountFn2)(void*);
    typedef void     (__fastcall* VertexFn)(void*, float*, unsigned, unsigned);
    typedef bool     (__fastcall* ImpFn)(void*, unsigned, unsigned);
    typedef const int* (__fastcall* OffsetFn)(void*);
    GetRegionFn getRegion = reinterpret_cast<GetRegionFn>(GetProcAddress(engine, "?GetRegion@Entity@GAME@@QEBAPEAVRegion@2@XZ"));
    GetLevelFn getLevel = reinterpret_cast<GetLevelFn>(GetProcAddress(engine, "?GetLevel@Region@GAME@@QEBAPEAVLevel@2@_N@Z"));
    GetTerrainFn getTerrain = reinterpret_cast<GetTerrainFn>(GetProcAddress(engine, "?GetTerrain@Level@GAME@@QEAAPEAVTerrainBase@2@XZ"));
    CountFn2 numX = reinterpret_cast<CountFn2>(GetProcAddress(engine, "?GetNumXSamples@TerrainBase@GAME@@QEBAIXZ"));
    CountFn2 numY = reinterpret_cast<CountFn2>(GetProcAddress(engine, "?GetNumYSamples@TerrainBase@GAME@@QEBAIXZ"));
    VertexFn vertex = reinterpret_cast<VertexFn>(GetProcAddress(engine, "?GetTerrainVertex@Terrain@GAME@@AEBAXAEAVVec3@2@II@Z"));
    ImpFn impassable = reinterpret_cast<ImpFn>(GetProcAddress(engine, "?IsImpassable@Terrain@GAME@@QEBA_NII@Z"));
    OffsetFn offsetFn = reinterpret_cast<OffsetFn>(GetProcAddress(engine, "?GetOffsetFromWorld@Region@GAME@@QEBAAEBVIntVec3@2@XZ"));
    std::fprintf(out, "exports: region=%d level=%d terrain=%d nx=%d ny=%d vertex=%d impassable=%d offset=%d\n", getRegion != nullptr, getLevel != nullptr, getTerrain != nullptr, numX != nullptr, numY != nullptr, vertex != nullptr, impassable != nullptr, offsetFn != nullptr);
    if (!getRegion || !getLevel || !getTerrain || !numX || !numY || !vertex || !impassable || !offsetFn) { fail("an engine function is missing"); return; }
    // the player: first object of class Player in the object list
    void* player = nullptr;
    {
        void* manager = ObjectManagerInstance(); void* playerVt = FindObjectTable("Player");
        ObjMgrListFn list = reinterpret_cast<ObjMgrListFn>(GetProcAddress(engine, "?GetObjectList@ObjectManager@GAME@@QEBAXAEAV?$vector@PEBVObject@GAME@@@mem@@@Z"));
        if (!manager || !playerVt || !list) { fail("no object manager or Player table (is a level loaded?)"); return; }
        static unsigned char vec[64];
        *reinterpret_cast<uintptr_t*>(vec + 8) = *reinterpret_cast<uintptr_t*>(vec);   // the call appends: empty it first
        list(manager, vec);
        const uintptr_t begin = *reinterpret_cast<uintptr_t*>(vec), end = *reinterpret_cast<uintptr_t*>(vec + 8);
        if (end < begin || (end - begin) % 8 != 0 || (end - begin) / 8 > 5000000) { fail("object list has an unexpected layout"); return; }
        const size_t total = (end - begin) / 8;
        uintptr_t* all = static_cast<uintptr_t*>(VirtualAlloc(nullptr, total * 8 + 8, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
        if (!all) { fail("out of memory"); return; }
        if (total && ReadMem(reinterpret_cast<const void*>(begin), all, total * 8))
            for (size_t i = 0; i < total && !player; ++i)
            {
                uintptr_t vt = 0;
                if (all[i] && ReadMem(reinterpret_cast<const void*>(all[i]), &vt, 8) && vt == reinterpret_cast<uintptr_t>(playerVt)) player = reinterpret_cast<void*>(all[i]);
            }
        VirtualFree(all, 0, MEM_RELEASE);
    }
    if (!player) { fail("no Player object found"); return; }
    std::fprintf(out, "player object %p, world position given: x=%.2f z=%.2f\n", player, wx, wz);
    void* region = getRegion(player);
    if (!Readable(region)) { fail("Entity::GetRegion gave no readable region"); return; }
    const int* off = offsetFn(region);
    int offset[3] = {0, 0, 0};
    if (!off || !ReadMem(off, offset, 12)) { fail("Region::GetOffsetFromWorld unreadable"); return; }
    void* level = getLevel(region, false);
    if (!Readable(level)) { fail("Region::GetLevel gave no readable level"); return; }
    // The level's saved navigation mesh (the data the game finds paths with): pointer at Level+0x5478, size at +0x5480 (read through the exported getters). Written as a file for offline analysis.
    {
        typedef const void* (__fastcall* NavDataFn)(void*); typedef unsigned (__fastcall* NavSizeFn)(void*);
        NavDataFn navData = reinterpret_cast<NavDataFn>(GetProcAddress(engine, "?GetNavigationData@Level@GAME@@QEBAPEBXXZ"));
        NavSizeFn navSize = reinterpret_cast<NavSizeFn>(GetProcAddress(engine, "?GetNavigationDataSize@Level@GAME@@QEBAIXZ"));
        if (navData && navSize)
        {
            const unsigned char* blob = static_cast<const unsigned char*>(navData(level)); const unsigned size = navSize(level);
            std::fprintf(out, "navigation data: %p, %u bytes\n", static_cast<const void*>(blob), size);
            if (blob && size >= 16 && size <= (64u << 20) && Readable(blob, 8) && Readable(blob + size - 8, 8))
            {
                FILE* bin = std::fopen(TempPath("gdc-navdata.bin"), "wb");
                if (bin)
                {
                    unsigned done = 0; static unsigned char chunk[1 << 16];
                    while (done < size) { const unsigned n = size - done < sizeof(chunk) ? size - done : static_cast<unsigned>(sizeof(chunk)); if (!ReadMem(blob + done, chunk, n)) break; std::fwrite(chunk, 1, n, bin); done += n; }
                    std::fclose(bin);
                    std::fprintf(out, "navigation data written to gdc-navdata.bin (%u of %u bytes)\n", done, size);
                }
                std::fprintf(out, "first bytes:");
                for (unsigned i = 0; i < 96 && i < size; ++i) { unsigned char b = 0; ReadMem(blob + i, &b, 1); std::fprintf(out, "%s%02x", i % 16 == 0 ? "\n  " : " ", b); }
                std::fputc('\n', out);
            }
        }
        // size of the player's region as the engine knows it, for the scale of the mesh
        std::fprintf(out, "player position given (world): %.2f, %.2f; region offset %d, %d, %d\n", wx, wz, offset[0], offset[1], offset[2]);
    }
    void* terrain = getTerrain(level);
    if (!Readable(terrain)) { fail("Level::GetTerrain gave no readable terrain (a level without terrain?)"); return; }
    uintptr_t vt = 0; ReadMem(terrain, &vt, 8);
    void* terrainVt = FindObjectTable("Terrain");
    char typeName[100]; RttiName(terrain, typeName, sizeof(typeName));
    std::fprintf(out, "region %p offset (%d, %d, %d), level %p, terrain %p vtable %p (Terrain class vtable %p), real class: %s\n", region, offset[0], offset[1], offset[2], level, terrain, reinterpret_cast<void*>(vt), terrainVt, typeName[0] ? typeName : "(unknown)");
    const bool isTerrain = (terrainVt && vt == reinterpret_cast<uintptr_t>(terrainVt)) || (std::strstr(typeName, "Terrain@GAME") && !std::strstr(typeName, "TerrainBase@GAME"));
    if (!isTerrain)
    {
        std::fprintf(out, "the level's terrain object is not a Terrain (the runtime terrain is a sibling class, its own methods are not exported): impassable grid not read\n");
        std::fclose(out);
        std::snprintf(answer, cap, "OK NAVPROBE navigation data dumped to gdc-navdata.bin, details gdc-navprobe.txt\n");
        return;
    }
    const unsigned nx = numX(terrain), nz = numY(terrain);
    std::fprintf(out, "samples: %u x %u\n", nx, nz);
    if (nx < 2 || nz < 2 || nx > 4096 || nz > 4096) { fail("sample counts look wrong"); return; }
    float v00[3] = {0}, v10[3] = {0}, v01[3] = {0}, vEnd[3] = {0};
    vertex(terrain, v00, 0, 0); vertex(terrain, v10, 1, 0); vertex(terrain, v01, 0, 1); vertex(terrain, vEnd, nx - 1, nz - 1);
    std::fprintf(out, "vertex(0,0)=(%.3f, %.3f, %.3f) vertex(1,0)=(%.3f, %.3f, %.3f) vertex(0,1)=(%.3f, %.3f, %.3f) vertex(last)=(%.3f, %.3f, %.3f)\n", v00[0], v00[1], v00[2], v10[0], v10[1], v10[2], v01[0], v01[1], v01[2], vEnd[0], vEnd[1], vEnd[2]);
    const float sx = v10[0] - v00[0], sz = v01[2] - v00[2];
    std::fprintf(out, "cell size: %.4f x %.4f\n", sx, sz);
    if (!(sx > 0.01f && sz > 0.01f)) { fail("cell size looks wrong"); return; }
    // player cell: try the position relative to the region offset first, then the plain world position
    int cx = -1, cz = -1;
    const float cands[2][2] = { { wx - static_cast<float>(offset[0]), wz - static_cast<float>(offset[2]) }, { wx, wz } };
    for (int k = 0; k < 2; ++k)
    {
        const int tx = static_cast<int>((cands[k][0] - v00[0]) / sx + 0.5f), tz = static_cast<int>((cands[k][1] - v00[2]) / sz + 0.5f);
        std::fprintf(out, "candidate %d (%s): local (%.2f, %.2f) -> cell (%d, %d)\n", k, k == 0 ? "world minus region offset" : "world as is", cands[k][0], cands[k][1], tx, tz);
        if (cx < 0 && tx >= 0 && tz >= 0 && tx < static_cast<int>(nx) && tz < static_cast<int>(nz)) { cx = tx; cz = tz; std::fprintf(out, "  -> used\n"); }
    }
    // the whole terrain, downsampled to at most ~110 columns: # = impassable, . = passable, P = the player's cell
    const unsigned step = (nx > nz ? nx : nz) / 110 + 1;
    unsigned blocked = 0, total = 0;
    std::fprintf(out, "\n-- whole terrain, one character per %u x %u cells (top row = low z) --\n", step, step);
    for (unsigned z = 0; z < nz; z += step)
    {
        for (unsigned x = 0; x < nx; x += step)
        {
            const bool p = cx >= 0 && static_cast<int>(x) <= cx && cx < static_cast<int>(x + step) && static_cast<int>(z) <= cz && cz < static_cast<int>(z + step);
            const bool b = impassable(terrain, x, z); ++total; if (b) ++blocked;
            std::fputc(p ? 'P' : (b ? '#' : '.'), out);
        }
        std::fputc('\n', out);
    }
    std::fprintf(out, "impassable samples: %u of %u (%.1f %%)\n", blocked, total, total ? 100.0 * blocked / total : 0.0);
    if (cx >= 0)
    {
        std::fprintf(out, "\n-- around the player, one character per cell (61 x 61, P = player) --\n");
        for (int z = cz - 30; z <= cz + 30; ++z)
        {
            for (int x = cx - 30; x <= cx + 30; ++x)
            {
                if (x < 0 || z < 0 || x >= static_cast<int>(nx) || z >= static_cast<int>(nz)) { std::fputc(' ', out); continue; }
                std::fputc((x == cx && z == cz) ? 'P' : (impassable(terrain, static_cast<unsigned>(x), static_cast<unsigned>(z)) ? '#' : '.'), out);
            }
            std::fputc('\n', out);
        }
    }
    std::fclose(out);
    std::snprintf(answer, cap, "OK NAVPROBE samples=%ux%u cell=%.3f player=%d,%d (gdc-navprobe.txt)\n", nx, nz, sx, cx, cz);
}


// ---- Outline map (mode 3): the level's navigation mesh drawn as lines --------------------------------------------------------------------------------------------
// The blob behind Level::GetNavigationData is a Recast-style tile cache: "PTHD" header, then tiles "RLTD" (version, tile x, tile z, layer, bounds min/max in WORLD coordinates, hmin/hmax u16, width and height u8 = 128,
// ...), each followed by three 128 x 128 byte planes (heights, areas, connections); a tile is 32 x 32 world units, a cell 0.25. Area 0 = not walkable. The walkable mask of all tiles is merged and the lines
// where walkable meets blocked are drawn with GraphicsCanvas::RenderLine around the player, instead of the minimap. Only the player's own level (4 x 4 tiles) is known; fog of war is not applied yet.
struct NavSeg { float x0, z0, x1, z1; };
// small growable array on VirtualAlloc (the module avoids the C++ container classes: they pull a lot of library code into a DLL that is loaded by hand)
template <typename T> struct RawArray
{
    T* data = nullptr; size_t size = 0, cap = 0;
    bool reserve(size_t n) { if (n <= cap) return true; size_t c = cap ? cap : 1024; while (c < n) c *= 2; T* p = static_cast<T*>(VirtualAlloc(nullptr, c * sizeof(T), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE)); if (!p) return false; if (data) { std::memcpy(p, data, size * sizeof(T)); VirtualFree(data, 0, MEM_RELEASE); } data = p; cap = c; return true; }
    bool push(const T& v) { if (size == cap && !reserve(size + 1)) return false; data[size++] = v; return true; }
    bool resizeZero(size_t n) { if (!reserve(n)) return false; std::memset(data, 0, n * sizeof(T)); size = n; return true; }
    ~RawArray() { if (data) VirtualFree(data, 0, MEM_RELEASE); }
};
static SRWLOCK g_navLock = SRWLOCK_INIT;
static NavSeg* g_navSegs = nullptr; static int g_navSegCount = 0;
static unsigned g_navSig = 0;
static ULONGLONG g_navLast = 0;
// the player: entity pointer (refreshed every 1.5 s) and where its position is stored (found once from the position the app gives: offset inside the WorldCoords that Entity::GetCoordsUnparented returns)
static std::atomic<void*> g_navPlayer{nullptr};   // written by the server thread, read by the game's drawing thread
static std::atomic<void*> g_navPlayerVt{nullptr};       // the Player class table (a plain global: a function-local static would pull the C++ exception runtime into the DLL)
static int g_posOffset = -1; static bool g_posRelative = false;
typedef const unsigned char* (__fastcall* CoordsFn)(void*);
typedef void* (__fastcall* RegionOfFn)(void*);
typedef const int* (__fastcall* RegionOffsetFn)(void*);
typedef void* (__fastcall* LevelOfFn)(void*, bool);
typedef const void* (__fastcall* ConnectedFn)(void*);
struct NavApi { CoordsFn coords; RegionOfFn region; RegionOffsetFn offset; LevelOfFn level; ConnectedFn connected; bool ok; };
static NavApi& Api()
{
    static NavApi api = {nullptr, nullptr, nullptr, nullptr, nullptr, false};
    if (!api.ok)
    {
        HMODULE engine = GetModuleHandleA("Engine.dll");
        if (!engine) return api;
        api.coords = reinterpret_cast<CoordsFn>(GetProcAddress(engine, "?GetCoordsUnparented@Entity@GAME@@QEBAAEBVWorldCoords@2@XZ"));
        api.region = reinterpret_cast<RegionOfFn>(GetProcAddress(engine, "?GetRegion@Entity@GAME@@QEBAPEAVRegion@2@XZ"));
        api.offset = reinterpret_cast<RegionOffsetFn>(GetProcAddress(engine, "?GetOffsetFromWorld@Region@GAME@@QEBAAEBVIntVec3@2@XZ"));
        api.level = reinterpret_cast<LevelOfFn>(GetProcAddress(engine, "?GetLevel@Region@GAME@@QEBAPEAVLevel@2@_N@Z"));
        api.connected = reinterpret_cast<ConnectedFn>(GetProcAddress(engine, "?GetConnectedRegions@Region@GAME@@QEBAAEBV?$vector@PEAVRegion@GAME@@@mem@@XZ"));
        api.ok = api.coords && api.region && api.offset && api.level && api.connected;
    }
    return api;
}

// Entity::GetRegion follows the parent pointer at +0x130 without any check and then reads the region at +0xD8 of the topmost parent: called on something that is not an entity it crashes the game (test101 did that
// for every object of the list). This reads the same fields with checked reads and gives nullptr instead.
static void* SafeRegionOf(void* entity)
{
    unsigned char* p = static_cast<unsigned char*>(entity);
    for (int i = 0; i < 16; ++i)
    {
        unsigned char* parent = nullptr;
        if (!ReadMem(p + 0x130, &parent, 8)) return nullptr;
        if (!parent) break;
        if (!Readable(parent)) return nullptr;
        p = parent;
    }
    void* region = nullptr;
    if (!ReadMem(p + 0xD8, &region, 8) || !Readable(region)) return nullptr;
    return region;
}

static unsigned NavSignature(const unsigned char* data, unsigned size)
{   // cheap fingerprint of a blob (size plus a stride through it), to notice a rebuilt mesh in the same memory
    unsigned h = size;
    for (unsigned i = 0; i < size; i += 997) h = h * 16777619u ^ data[i];
    return h;
}

struct NavTile { int blob; unsigned start, end; int tx, tz; };


// ---- contour simplification (test122): the raw outline is a staircase of 0.25 unit steps, thousands of tiny lines. They are chained into contours and simplified (Douglas-Peucker, tolerance 0.5 units, about
// three pixels at the default scale), long lines are cut to at most 8 units so the fog test still decides per piece. Far fewer RenderLine calls per frame; the look is smoother.
#ifndef SIMP_HARNESS
static const double kSimpTol = 0.5, kSimpMinLen = 3.0;   // units
#endif
struct SimpVert { unsigned long long key; int e[4]; unsigned char n; };
static bool NavSimplify(RawArray<NavSeg>& segs, float ox, float oz, float cell)
{
    const size_t N = segs.size; if (N < 64) return true;
    size_t cap = 1; while (cap < N * 4) cap <<= 1;
    RawArray<SimpVert> tab; if (!tab.resizeZero(cap)) return false;
    auto ik = [&](float v, float o) { return static_cast<long long>(std::floor((v - o) / cell + 0.5f)); };
    auto keyOf = [&](long long x, long long z) { return (static_cast<unsigned long long>(x + 4) << 24 | static_cast<unsigned long long>(z + 4)) + 1ull; };
    auto find = [&](unsigned long long k, bool create) -> SimpVert* { size_t i = static_cast<size_t>((k * 0x9E3779B97F4A7C15ull) >> 20) & (cap - 1); for (;;) { if (tab.data[i].key == k) return &tab.data[i]; if (tab.data[i].key == 0) { if (!create) return nullptr; tab.data[i].key = k; return &tab.data[i]; } i = (i + 1) & (cap - 1); } };
    for (size_t i = 0; i < N; ++i)
    {
        const NavSeg& g = segs.data[i];
        SimpVert* a = find(keyOf(ik(g.x0, ox), ik(g.z0, oz)), true); SimpVert* b = find(keyOf(ik(g.x1, ox), ik(g.z1, oz)), true);
        if (a->n < 4) { a->e[a->n++] = static_cast<int>(i); }
        if (b->n < 4) { b->e[b->n++] = static_cast<int>(i); }
    }
    RawArray<unsigned char> used; if (!used.resizeZero(N)) return false;
    RawArray<long long> chainX, chainZ; RawArray<unsigned char> keep;
    RawArray<NavSeg> out;
    auto pushPt = [&](long long x, long long z, bool front, RawArray<long long>& bx, RawArray<long long>& bz) { (void)front; bx.push(x); bz.push(z); };
    for (size_t first = 0; first < N; ++first)
    {
        if (used.data[first]) continue;
        // walk forward from the end of the first line, then backward from its start; the chain is built as (backward part reversed) + first + (forward part)
        RawArray<long long> fx, fz, bx, bz;
        used.data[first] = 1;
        const NavSeg& f0 = segs.data[first];
        long long sx = ik(f0.x0, ox), sz = ik(f0.z0, oz), ex = ik(f0.x1, ox), ez = ik(f0.z1, oz);
        long long cx = ex, cz = ez;
        for (;;)
        {
            SimpVert* v = find(keyOf(cx, cz), false); int nxt = -1; if (v) for (int k = 0; k < v->n; ++k) if (!used.data[v->e[k]]) { nxt = v->e[k]; break; }
            if (nxt < 0) break;
            used.data[nxt] = 1; const NavSeg& g = segs.data[nxt]; const long long ax = ik(g.x0, ox), az = ik(g.z0, oz), bx2 = ik(g.x1, ox), bz2 = ik(g.z1, oz);
            if (ax == cx && az == cz) { cx = bx2; cz = bz2; } else { cx = ax; cz = az; }
            pushPt(cx, cz, false, fx, fz);
        }
        cx = sx; cz = sz;
        for (;;)
        {
            SimpVert* v = find(keyOf(cx, cz), false); int nxt = -1; if (v) for (int k = 0; k < v->n; ++k) if (!used.data[v->e[k]]) { nxt = v->e[k]; break; }
            if (nxt < 0) break;
            used.data[nxt] = 1; const NavSeg& g = segs.data[nxt]; const long long ax = ik(g.x0, ox), az = ik(g.z0, oz), bx2 = ik(g.x1, ox), bz2 = ik(g.z1, oz);
            if (ax == cx && az == cz) { cx = bx2; cz = bz2; } else { cx = ax; cz = az; }
            pushPt(cx, cz, true, bx, bz);
        }
        chainX.size = 0; chainZ.size = 0;
        for (size_t i = bx.size; i-- > 0; ) { chainX.push(bx.data[i]); chainZ.push(bz.data[i]); }
        chainX.push(sx); chainZ.push(sz); chainX.push(ex); chainZ.push(ez);
        for (size_t i = 0; i < fx.size; ++i) { chainX.push(fx.data[i]); chainZ.push(fz.data[i]); }
        const size_t M = chainX.size; if (M < 2) continue;
        if (!keep.resizeZero(M)) return false;
        keep.data[0] = 1; keep.data[M - 1] = 1;
        // Douglas-Peucker with an explicit stack; a closed contour (first point = last point) is first split at its farthest point
        struct Span { size_t a, b; }; RawArray<Span> stack;
        auto dist2 = [&](size_t i, size_t a, size_t b) -> double {
            const double ax = static_cast<double>(chainX.data[a]), az = static_cast<double>(chainZ.data[a]), bx3 = static_cast<double>(chainX.data[b]), bz3 = static_cast<double>(chainZ.data[b]), px = static_cast<double>(chainX.data[i]), pz = static_cast<double>(chainZ.data[i]);
            const double dx = bx3 - ax, dz = bz3 - az, L2 = dx * dx + dz * dz;
            if (L2 < 1e-9) return (px - ax) * (px - ax) + (pz - az) * (pz - az);
            const double cross = dx * (pz - az) - dz * (px - ax); return cross * cross / L2; };
        // tiny contours (stones, tufts, single trees: shorter than kSimpMinLen units all round) are left out, they are most of the lines and hardly help to read the map
        { double chainLen = 0; for (size_t i = 1; i < M; ++i) chainLen += std::sqrt(static_cast<double>((chainX.data[i] - chainX.data[i - 1]) * (chainX.data[i] - chainX.data[i - 1]) + (chainZ.data[i] - chainZ.data[i - 1]) * (chainZ.data[i] - chainZ.data[i - 1]))) * cell; if (chainLen < kSimpMinLen) continue; }
        const double tol = kSimpTol / cell, tol2 = tol * tol;
        if (M > 3 && chainX.data[0] == chainX.data[M - 1] && chainZ.data[0] == chainZ.data[M - 1])
        {
            size_t farIdx = 1; double best = -1; for (size_t i = 1; i + 1 < M; ++i) { const double dx = static_cast<double>(chainX.data[i] - chainX.data[0]), dz = static_cast<double>(chainZ.data[i] - chainZ.data[0]); const double d = dx * dx + dz * dz; if (d > best) { best = d; farIdx = i; } }
            keep.data[farIdx] = 1; stack.push({ 0, farIdx }); stack.push({ farIdx, M - 1 });
        }
        else stack.push({ 0, M - 1 });
        while (stack.size)
        {
            const Span sp = stack.data[--stack.size]; if (sp.b <= sp.a + 1) continue;
            size_t farIdx = sp.a; double best = -1; for (size_t i = sp.a + 1; i < sp.b; ++i) { const double d = dist2(i, sp.a, sp.b); if (d > best) { best = d; farIdx = i; } }
            if (best > tol2) { keep.data[farIdx] = 1; stack.push({ sp.a, farIdx }); stack.push({ farIdx, sp.b }); }
        }
        size_t prev = 0;
        for (size_t i = 1; i < M; ++i)
        {
            if (!keep.data[i]) continue;
            float x0 = ox + chainX.data[prev] * cell, z0 = oz + chainZ.data[prev] * cell, x1 = ox + chainX.data[i] * cell, z1 = oz + chainZ.data[i] * cell;
            const float len = std::sqrt((x1 - x0) * (x1 - x0) + (z1 - z0) * (z1 - z0)); int parts = static_cast<int>(len / 8.f) + 1; if (parts > 64) parts = 64;
            for (int q = 0; q < parts; ++q) { const float t0 = static_cast<float>(q) / parts, t1 = static_cast<float>(q + 1) / parts; if (!out.push({ x0 + (x1 - x0) * t0, z0 + (z1 - z0) * t0, x0 + (x1 - x0) * t1, z0 + (z1 - z0) * t1 })) return false; }
            prev = i;
        }
    }
    if (out.size == 0) return false;
    segs.size = 0; if (!segs.reserve(out.size)) return false;
    std::memcpy(segs.data, out.data, out.size * sizeof(NavSeg)); segs.size = out.size;
    return true;
}

// blobs = the navigation data of the player's own level and of the connected levels; only tiles within 8 tiles of the anchor tile are used. Tiles carry their bounds in world coordinates, so the levels simply add up.
static bool NavBuildSegments(const unsigned char* const* blobs, const unsigned* sizes, int blobCount, int anchorTx, int anchorTz, NavSeg** outSegs, int* outCount)
{
    RawArray<NavTile> tiles;
    for (int b = 0; b < blobCount; ++b)
    {
        const unsigned char* d = blobs[b]; const unsigned size = sizes[b];
        const size_t first = tiles.size;
        for (unsigned p = 0; p + 64 < size; )
        {
            unsigned found = 0; bool ok = false;
            for (unsigned i = p; i + 64 < size; ++i)
                if (d[i] == 'R' && d[i + 1] == 'L' && d[i + 2] == 'T' && d[i + 3] == 'D' && d[i + 4] == 1 && d[i + 5] == 0 && d[i + 6] == 0 && d[i + 7] == 0)
                {
                    int tx = 0, tz = 0; float bx = 0, bz = 0; std::memcpy(&tx, d + i + 8, 4); std::memcpy(&tz, d + i + 12, 4); std::memcpy(&bx, d + i + 20, 4); std::memcpy(&bz, d + i + 28, 4);
                    if (std::fabs(bx - tx * 32.f) < 0.01f && std::fabs(bz - tz * 32.f) < 0.01f) { found = i; ok = true; break; }
                }
            if (!ok) break;
            NavTile t; t.blob = b; t.start = found; t.end = size; std::memcpy(&t.tx, d + found + 8, 4); std::memcpy(&t.tz, d + found + 12, 4);
            if (tiles.size > first) tiles.data[tiles.size - 1].end = found;
            if (!tiles.push(t)) return false;
            p = found + 49100;   // a tile is at least 49152 bytes: no need to look inside it
        }
    }
    int txMin = 1 << 30, txMax = -(1 << 30), tzMin = 1 << 30, tzMax = -(1 << 30); size_t used = 0;
    for (size_t q = 0; q < tiles.size; ++q)
    {
        const NavTile& t = tiles.data[q];
        if (t.tx < anchorTx - 8 || t.tx > anchorTx + 8 || t.tz < anchorTz - 8 || t.tz > anchorTz + 8) continue;
        txMin = t.tx < txMin ? t.tx : txMin; txMax = t.tx > txMax ? t.tx : txMax; tzMin = t.tz < tzMin ? t.tz : tzMin; tzMax = t.tz > tzMax ? t.tz : tzMax; ++used;
    }
    if (used == 0 || used > 2000) return false;
    const int tilesX = txMax - txMin + 1, tilesZ = tzMax - tzMin + 1;
    if (tilesX < 1 || tilesZ < 1 || tilesX > 17 || tilesZ > 17) return false;
    const int W = tilesX * 128, H = tilesZ * 128;
    RawArray<unsigned char> gridArr; if (!gridArr.resizeZero(static_cast<size_t>(W) * H)) return false;
    unsigned char* grid = gridArr.data;
    for (size_t q = 0; q < tiles.size; ++q)
    {
        const NavTile& t = tiles.data[q];
        if (t.tx < txMin || t.tx > txMax || t.tz < tzMin || t.tz > tzMax) continue;
        const unsigned char* d = blobs[t.blob];
        if (t.end <= t.start || t.end - t.start < 49152 + 48) continue;
        const unsigned hdr = t.end - t.start - 49152;
        if (hdr < 52 || hdr > 80 || d[t.start + 48] != 128 || d[t.start + 49] != 128) continue;   // width and height of the layer
        const unsigned char* areas = d + t.start + hdr + 16384;
        for (int z = 0; z < 128; ++z) for (int x = 0; x < 128; ++x)
            if (areas[z * 128 + x]) grid[static_cast<size_t>((t.tz - tzMin) * 128 + z) * W + (t.tx - txMin) * 128 + x] = 1;
    }
    RawArray<NavSeg> segs;
    const float ox = txMin * 32.f, oz = tzMin * 32.f, cell = 0.25f;
    auto at = [&](int x, int z) -> int { return (x < 0 || z < 0 || x >= W || z >= H) ? 0 : grid[static_cast<size_t>(z) * W + x]; };
    for (int z = 0; z <= H; ++z)   // edges along x between row z-1 and row z
    {
        int runStart = -1;
        for (int x = 0; x <= W; ++x)
        {
            const bool e = x < W && at(x, z - 1) != at(x, z);
            if (e && runStart < 0) runStart = x;
            if (!e && runStart >= 0) { if (!segs.push({ ox + runStart * cell, oz + z * cell, ox + x * cell, oz + z * cell })) return false; runStart = -1; }
        }
    }
    for (int x = 0; x <= W; ++x)   // edges along z between column x-1 and column x
    {
        int runStart = -1;
        for (int z = 0; z <= H; ++z)
        {
            const bool e = z < H && at(x - 1, z) != at(x, z);
            if (e && runStart < 0) runStart = z;
            if (!e && runStart >= 0) { if (!segs.push({ ox + x * cell, oz + runStart * cell, ox + x * cell, oz + z * cell })) return false; runStart = -1; }
        }
    }
    if (segs.size == 0 || segs.size > 600000) return false;
    const size_t before = segs.size; if (!NavSimplify(segs, ox, oz, cell)) return false;
    Log("outline map: %zu raw lines simplified to %zu", before, segs.size);
    NavSeg* out = static_cast<NavSeg*>(VirtualAlloc(nullptr, segs.size * sizeof(NavSeg), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!out) return false;
    std::memcpy(out, segs.data, segs.size * sizeof(NavSeg));
    *outSegs = out; *outCount = static_cast<int>(segs.size);
    return true;
}

// the player's entity: first object of class Player in the object list
static void* NavFindPlayer()
{
    HMODULE engine = GetModuleHandleA("Engine.dll"); if (!engine) return nullptr;
    static ObjMgrListFn list = nullptr;
    if (!list) list = reinterpret_cast<ObjMgrListFn>(GetProcAddress(engine, "?GetObjectList@ObjectManager@GAME@@QEBAXAEAV?$vector@PEBVObject@GAME@@@mem@@@Z"));
    void* manager = ObjectManagerInstance(); void* playerVt = FindObjectTable("Player");
    if (!list || !manager || !playerVt) return nullptr;
    static unsigned char vec[64];
    *reinterpret_cast<uintptr_t*>(vec + 8) = *reinterpret_cast<uintptr_t*>(vec);   // the call appends: empty it first
    list(manager, vec);
    const uintptr_t begin = *reinterpret_cast<uintptr_t*>(vec), end = *reinterpret_cast<uintptr_t*>(vec + 8);
    if (end < begin || (end - begin) % 8 != 0 || (end - begin) / 8 > 5000000) return nullptr;
    const size_t total = (end - begin) / 8;
    uintptr_t* all = static_cast<uintptr_t*>(VirtualAlloc(nullptr, total * 8 + 8, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!all) return nullptr;
    void* player = nullptr;
    if (total && ReadMem(reinterpret_cast<const void*>(begin), all, total * 8))
        for (size_t i = 0; i < total && !player; ++i) { uintptr_t vt = 0; if (all[i] && ReadMem(reinterpret_cast<const void*>(all[i]), &vt, 8) && vt == reinterpret_cast<uintptr_t>(playerVt)) player = reinterpret_cast<void*>(all[i]); }
    VirtualFree(all, 0, MEM_RELEASE);
    return player;
}

// the player entity, looked up again only when the remembered one no longer has the Player vtable or no region (every full scan of the object list costs one ReadProcessMemory per object, and two ticks used to scan every 1.5 s)
static void* NavFindPlayerCached()
{
    static void* cached = nullptr;
    void* playerVt = FindObjectTable("Player");
    if (cached && playerVt) { uintptr_t vt = 0; if (ReadMem(cached, &vt, 8) && vt == reinterpret_cast<uintptr_t>(playerVt) && SafeRegionOf(cached)) return cached; }
    cached = NavFindPlayer();
    return cached;
}

// the player's world position now (x, z), read from the entity every frame; false when the position is not calibrated or unreadable
static bool NavPlayerWorld(float* wx, float* wz)
{
    NavApi& api = Api();
    void* player = g_navPlayer.load(std::memory_order_acquire);
    if (!api.ok || !player || g_posOffset < 0) return false;
    // the player object may be gone (another character was loaded): the engine function follows its pointers unchecked, so look first
    void* const playerVt = g_navPlayerVt.load(std::memory_order_relaxed); void* vt = nullptr;
    if (!playerVt || !ReadMem(player, &vt, 8) || vt != playerVt) return false;
    void* region = SafeRegionOf(player); if (!region) return false;
    const unsigned char* c = api.coords(player);
    float v[3] = {0, 0, 0};
    if (!Readable(c) || !ReadMem(c + g_posOffset, v, 12)) return false;
    float x = v[0], z = v[2];
    if (g_posRelative)
    {
        const int* off = api.offset(region); int o[3] = {0, 0, 0};
        if (!off || !ReadMem(off, o, 12)) return false;
        x += static_cast<float>(o[0]); z += static_cast<float>(o[2]);
    }
    if (!(x > -1e6f && x < 1e6f && z > -1e6f && z < 1e6f)) return false;
    *wx = x; *wz = z; return true;
}

// Finds where the entity keeps its position by comparing with the position the app gives (from the bridge): a float pair (x, z) 8 bytes apart in the WorldCoords, either as world position or relative to the region offset.
static const char* NavCalibrate(float wx, float wz)
{
    NavApi& api = Api(); if (!api.ok) return "engine functions missing";
    void* player = NavFindPlayer(); if (!player) return "no player found";
    g_navPlayerVt = FindObjectTable("Player"); g_navPlayer = player;
    const unsigned char* c = api.coords(player); if (!Readable(c)) return "no coordinates";
    unsigned char buf[160]; if (!ReadMem(c, buf, sizeof(buf))) return "coordinates unreadable";
    void* region = SafeRegionOf(player); const int* off = Readable(region) ? api.offset(region) : nullptr; int o[3] = {0, 0, 0};
    if (!off || !ReadMem(off, o, 12)) return "region offset unreadable";
    // The entity's origin is a WorldVec3 (a region and a position RELATIVE to it): try "relative to the region offset" first. In a region whose offset is 0 (Devil's Crossing) both readings give the same
    // numbers; the relative one is the right one by the type, and taking the world reading there would put the map on Devil's Crossing again in every other region.
    for (int pass = 0; pass < 2; ++pass)
    {
        const int rel = pass == 0 ? 1 : 0;
        const float tx = rel ? wx - static_cast<float>(o[0]) : wx, tz = rel ? wz - static_cast<float>(o[2]) : wz;
        for (int k = 0; k + 12 <= static_cast<int>(sizeof(buf)); k += 4)
        {
            float a = 0, b = 0; std::memcpy(&a, buf + k, 4); std::memcpy(&b, buf + k + 8, 4);
            if (std::fabs(a - tx) < 1.5f && std::fabs(b - tz) < 1.5f) { g_posOffset = k; g_posRelative = rel == 1; Log("outline map: position found at +%d (%s)", k, rel ? "relative to the region" : "world"); return nullptr; }
        }
    }
    Log("outline map: position %.2f %.2f not found in the entity's coordinates (region offset %d %d)", wx, wz, o[0], o[2]);
    return "position not found in the entity";
}

// Objects that block the way at run time (the saved mesh does not know them: the game adds them to its path finder when they appear): destructibles, fixed items and doors near the player. Their footprints (the
// x/z extent of Entity::GetRegionBoundingBox plus the region offset) are drawn as boxes. Which of them really block is not checked: small ones are left out.
struct ObsRect { float x0, z0, x1, z1; int kind; };
static const int kMaxObs = 2000;
static ObsRect g_obs[kMaxObs]; static int g_obsCount = 0;
static std::atomic<int> g_obsMask{3};   // 1 = decorations the game places later, 2 = breakables and containers (doors are breakable walls), 8 = scripted objects and path blockers (off by default: it also marks signposts and other props), 16 = SetPiece areas (the game's prepared scenes, drawn in violet; off by default, research)
// SetPiece areas: which ones are drawn. g_spMode 0 = all of them, 1 = only those whose size (the longer side of the box, rounded to whole units) is in g_spSizes. The size is a stable key: the set pieces of one
// kind have one size (the burning piles are 10 x 10, bushes and ovens 1 x 1 to 6 x 6), and object pointers change whenever the game unloads and reloads a level.
static const int kMaxSp = 32;
static int g_spSizes[kMaxSp] = { 10, 6 }; static int g_spSizeCount = 2; static int g_spMode = 1;   // default: the sizes found so far to be barricades (10 x 10 burning piles, 6 x 6 wooden or metal barricades)
// SPLIST <radius> <x> <z>: the SetPiece objects around that point, nearest first: "SP <pointer> <centre x> <centre z> <size x> <size z> <distance>", then END
static void NavSetPieceList(SOCKET client, float radius, float px, float pz)
{
    NavApi& api = Api(); HMODULE engine = GetModuleHandleA("Engine.dll");
    typedef const float* (__fastcall* BoxFn)(void*, bool);
    BoxFn boxOf = engine ? reinterpret_cast<BoxFn>(GetProcAddress(engine, "?GetRegionBoundingBox@Entity@GAME@@QEBAAEBVABBox@2@_N@Z")) : nullptr;
    ObjMgrListFn list = engine ? reinterpret_cast<ObjMgrListFn>(GetProcAddress(engine, "?GetObjectList@ObjectManager@GAME@@QEBAXAEAV?$vector@PEBVObject@GAME@@@mem@@@Z")) : nullptr;
    void* manager = ObjectManagerInstance(); void* spVt = FindObjectTable("SetPiece");
    if (!api.ok || !boxOf || !list || !manager || !spVt) { Reply(client, "ERROR SPLIST engine functions or the SetPiece class missing\nEND\n"); return; }
    static unsigned char vec[64];
    *reinterpret_cast<uintptr_t*>(vec + 8) = *reinterpret_cast<uintptr_t*>(vec);
    list(manager, vec);
    const uintptr_t begin = *reinterpret_cast<uintptr_t*>(vec), end = *reinterpret_cast<uintptr_t*>(vec + 8);
    if (end < begin || (end - begin) % 8 != 0 || (end - begin) / 8 > 5000000) { Reply(client, "ERROR SPLIST object list unreadable\nEND\n"); return; }
    const size_t total = (end - begin) / 8;
    uintptr_t* all = static_cast<uintptr_t*>(VirtualAlloc(nullptr, total * 8 + 8, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!all || !ReadMem(reinterpret_cast<const void*>(begin), all, total * 8)) { if (all) VirtualFree(all, 0, MEM_RELEASE); Reply(client, "ERROR SPLIST object list unreadable\nEND\n"); return; }
    struct Item { float d, cx, cz, sx, sz; uintptr_t p; }; static Item items[40]; int count = 0;
    for (size_t i = 0; i < total; ++i)
    {
        uintptr_t vt = 0; if (!all[i] || !ReadMem(reinterpret_cast<const void*>(all[i]), &vt, 8) || vt != reinterpret_cast<uintptr_t>(spVt)) continue;
        void* e = reinterpret_cast<void*>(all[i]); void* region = SafeRegionOf(e); const int* off = region ? api.offset(region) : nullptr; int o[3] = {0, 0, 0}; float b[6];
        if (!off || !ReadMem(off, o, 12) || !ReadMem(boxOf(e, false), b, 24)) continue;
        const float cx = b[0] + o[0], cz = b[2] + o[2], dx = cx - px, dz = cz - pz, d = std::sqrt(dx * dx + dz * dz);
        if (d > radius) continue;
        int at = count; while (at > 0 && items[at - 1].d > d) --at;
        if (at < 40) { const int last = count < 40 ? count : 39; for (int k = last; k > at; --k) items[k] = items[k - 1]; items[at].d = d; items[at].cx = cx; items[at].cz = cz; items[at].sx = b[3] * 2; items[at].sz = b[5] * 2; items[at].p = all[i]; if (count < 40) ++count; }
    }
    VirtualFree(all, 0, MEM_RELEASE);
    static char text[40 * 120 + 64]; int len = 0; text[0] = 0;
    for (int k = 0; k < count; ++k) { const int w = std::snprintf(text + len, sizeof(text) - len, "SP %llx %.1f %.1f %.1f %.1f %.1f\n", static_cast<unsigned long long>(items[k].p), items[k].cx, items[k].cz, items[k].sx, items[k].sz, items[k].d); if (w < 0 || w >= static_cast<int>(sizeof(text)) - len) break; len += w; }   // (the length is clamped: a huge extent prints 40+ characters per field)
    std::snprintf(text + len, sizeof(text) - len, "END\n");
    Reply(client, text);
}

static void NavCollectObstacles(void* player, float px, float pz)
{
    NavApi& api = Api(); HMODULE engine = GetModuleHandleA("Engine.dll");
    typedef const float* (__fastcall* BoxFn)(void*, bool);
    static BoxFn boxOf = nullptr; static ObjMgrListFn list = nullptr;
    if (!boxOf) boxOf = reinterpret_cast<BoxFn>(GetProcAddress(engine, "?GetRegionBoundingBox@Entity@GAME@@QEBAAEBVABBox@2@_N@Z"));
    if (!list) list = reinterpret_cast<ObjMgrListFn>(GetProcAddress(engine, "?GetObjectList@ObjectManager@GAME@@QEBAXAEAV?$vector@PEBVObject@GAME@@@mem@@@Z"));
    void* manager = ObjectManagerInstance();
    struct Kind { const char* name; int cat; };
    static const Kind kinds[] = { { "Decoration", 1 }, { "Destructible", 2 }, { "FixedItem", 2 }, { "FixedItemContainer", 2 }, { "FixedItemBlastContainer", 2 },
        { "ScriptEntity", 8 }, { "NavBlocker", 8 }, { "SetPiece", 16 } };
    const int mask = g_obsMask.load();
    uintptr_t vts[16]; int cats[16]; const char* nm[16]; int n = 0;   // (cats: the kind of each class, kept for later use)
    for (const Kind& k : kinds) if ((mask & k.cat) && n < 16) if (void* v = FindObjectTable(k.name)) { vts[n] = reinterpret_cast<uintptr_t>(v); cats[n] = k.cat; nm[n] = k.name; ++n; }
    if (!api.ok || !boxOf || !list || !manager) return;
    static unsigned char vec[64];
    *reinterpret_cast<uintptr_t*>(vec + 8) = *reinterpret_cast<uintptr_t*>(vec);
    list(manager, vec);
    const uintptr_t begin = *reinterpret_cast<uintptr_t*>(vec), end = *reinterpret_cast<uintptr_t*>(vec + 8);
    if (end < begin || (end - begin) % 8 != 0 || (end - begin) / 8 > 5000000) return;
    const size_t total = (end - begin) / 8;
    uintptr_t* all = static_cast<uintptr_t*>(VirtualAlloc(nullptr, total * 8 + 8, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!all) return;
    static ObsRect tmp[kMaxObs]; int count = 0;
    if (n > 0 && total && ReadMem(reinterpret_cast<const void*>(begin), all, total * 8))
        for (size_t i = 0; i < total && count < kMaxObs; ++i)
        {
            uintptr_t vt = 0; if (!all[i] || !ReadMem(reinterpret_cast<const void*>(all[i]), &vt, 8)) continue;
            int k = -1; for (int q = 0; q < n; ++q) if (vt == vts[q]) { k = q; break; }
            if (k < 0) continue;
            unsigned char* e = reinterpret_cast<unsigned char*>(all[i]);
            float extra = 0.f;
            if (!std::strcmp(nm[k], "Decoration")) { unsigned char notPartOfLevel = 0; if (!ReadMem(e + 0x460, &notPartOfLevel, 1) || notPartOfLevel == 0) continue; }   // decorations of the level are in the saved mesh; the ones placed later (+0x460 set) are not
            else if (!std::strcmp(nm[k], "ScriptEntity")) { unsigned char occludes = 0; if (!ReadMem(e + 0x538, &occludes, 1) || occludes == 0) continue; }     // ScriptEntity::OccludesPathing
            else if (!std::strcmp(nm[k], "NavBlocker")) { if (!ReadMem(e + 0x558, &extra, 4) || !(extra > 0.f && extra < 40.f)) extra = 0.f; }                // NavBlocker::GetExtents
            void* region = SafeRegionOf(e); const int* off = region ? api.offset(region) : nullptr; int o[3] = {0, 0, 0};
            const float* box = boxOf(e, false); float b[6];
            if (!off || !ReadMem(off, o, 12) || !Readable(box) || !ReadMem(box, b, 24)) continue;
            // the box is a CENTRE (x, y, z) and HALF extents (x, y, z), relative to the region (checked: the player's centre plus the region offset is the position the bridge reports)
            if (cats[k] == 16 && g_spMode == 1)
            {   // only the set piece sizes ticked in the Companion
                const int key = static_cast<int>(2.f * (b[3] > b[5] ? b[3] : b[5]) + 0.5f); bool chosen = false;
                for (int q = 0; q < g_spSizeCount; ++q) if (g_spSizes[q] == key) chosen = true;
                if (!chosen) continue;
            }
            const float hx = b[3] > extra ? b[3] : extra, hz = b[5] > extra ? b[5] : extra;
            const float x0 = b[0] - hx + o[0], z0 = b[2] - hz + o[2], x1 = b[0] + hx + o[0], z1 = b[2] + hz + o[2];
            if (!(x1 > x0 && z1 > z0) || x1 - x0 > 40.f || z1 - z0 > 40.f || (x1 - x0 < 0.8f && z1 - z0 < 0.8f)) continue;   // implausible or too small to matter
            const float dx = (x0 + x1) * 0.5f - px, dz = (z0 + z1) * 0.5f - pz;
            if (dx * dx + dz * dz > 200.f * 200.f) continue;
            tmp[count].x0 = x0; tmp[count].z0 = z0; tmp[count].x1 = x1; tmp[count].z1 = z1; tmp[count].kind = cats[k]; ++count;
        }
    VirtualFree(all, 0, MEM_RELEASE);
    AcquireSRWLockExclusive(&g_navLock);
    std::memcpy(g_obs, tmp, sizeof(ObsRect) * count); g_obsCount = count;
    ReleaseSRWLockExclusive(&g_navLock);
}

// ---- Nearby objects (research): which classes the things around the player are, with their footprints -----------------------------------------------------------
// The class of an object comes from its vtable address matched with the exported vtable symbols ("??_7Name@GAME@@6B..."): the game has no run-time type names. Writes Z:\tmp\gdc-navobj.txt.
struct VtName { uintptr_t vt; const char* name; };
static VtName g_vtNames[3000]; static int g_vtCount = 0;
static void BuildVtNames()
{
    if (g_vtCount) return;
    const char* modules[] = { "Game.dll", "Engine.dll" };
    for (const char* mn : modules)
    {
        HMODULE module = GetModuleHandleA(mn); if (!module) continue;
        const uintptr_t base = reinterpret_cast<uintptr_t>(module);
        const auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base); const auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
        const IMAGE_DATA_DIRECTORY dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
        if (!dir.VirtualAddress) continue;
        const auto ex = reinterpret_cast<const IMAGE_EXPORT_DIRECTORY*>(base + dir.VirtualAddress);
        const DWORD* names = reinterpret_cast<const DWORD*>(base + ex->AddressOfNames); const WORD* ords = reinterpret_cast<const WORD*>(base + ex->AddressOfNameOrdinals); const DWORD* funcs = reinterpret_cast<const DWORD*>(base + ex->AddressOfFunctions);
        for (DWORD i = 0; i < ex->NumberOfNames && g_vtCount < 3000; ++i)
        {
            const char* nm = reinterpret_cast<const char*>(base + names[i]);
            if (nm[0] == '?' && nm[1] == '?' && nm[2] == '_' && nm[3] == '7' && (std::strstr(nm, "6BObject@1@@") || std::strstr(nm, "6B@")))
            { g_vtNames[g_vtCount].vt = base + funcs[ords[i]]; g_vtNames[g_vtCount].name = nm + 4; ++g_vtCount; }
        }
    }
}
static void VtClassName(uintptr_t vt, char* out, size_t cap)
{
    for (int i = 0; i < g_vtCount; ++i)
        if (g_vtNames[i].vt == vt) { size_t k = 0; for (const char* p = g_vtNames[i].name; *p && *p != '@' && k < cap - 1; ++p) out[k++] = *p; out[k] = 0; return; }
    std::snprintf(out, cap, "vtable_%llx", static_cast<unsigned long long>(vt & 0xFFFFFF));
}
static void NavObjects(float radius, float px, float pz, char* answer, size_t cap)
{
    NavApi& api = Api(); HMODULE engine = GetModuleHandleA("Engine.dll");
    typedef const float* (__fastcall* BoxFn)(void*, bool);
    BoxFn boxOf = engine ? reinterpret_cast<BoxFn>(GetProcAddress(engine, "?GetRegionBoundingBox@Entity@GAME@@QEBAAEBVABBox@2@_N@Z")) : nullptr;
    ObjMgrListFn list = engine ? reinterpret_cast<ObjMgrListFn>(GetProcAddress(engine, "?GetObjectList@ObjectManager@GAME@@QEBAXAEAV?$vector@PEBVObject@GAME@@@mem@@@Z")) : nullptr;
    void* manager = ObjectManagerInstance();
    FILE* out = std::fopen(TempPath("gdc-navobj.txt"), "w");
    if (!out || !api.ok || !boxOf || !list || !manager) { std::snprintf(answer, cap, "ERROR NAVOBJ engine functions or file missing\n"); if (out) std::fclose(out); return; }
    BuildVtNames();
    static unsigned char vec[64];
    *reinterpret_cast<uintptr_t*>(vec + 8) = *reinterpret_cast<uintptr_t*>(vec);
    list(manager, vec);
    const uintptr_t begin = *reinterpret_cast<uintptr_t*>(vec), end = *reinterpret_cast<uintptr_t*>(vec + 8);
    if (end < begin || (end - begin) % 8 != 0 || (end - begin) / 8 > 5000000) { std::fclose(out); std::snprintf(answer, cap, "ERROR NAVOBJ object list unreadable\n"); return; }
    const size_t total = (end - begin) / 8;
    uintptr_t* all = static_cast<uintptr_t*>(VirtualAlloc(nullptr, total * 8 + 8, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!all || !ReadMem(reinterpret_cast<const void*>(begin), all, total * 8)) { if (all) VirtualFree(all, 0, MEM_RELEASE); std::fclose(out); std::snprintf(answer, cap, "ERROR NAVOBJ object list unreadable\n"); return; }
    std::fprintf(out, "player (world) %.2f, %.2f, radius %.1f; %zu objects in the list; %d vtable names known\n", px, pz, radius, total, g_vtCount);
    std::fprintf(out, "class  x0 z0 x1 z1 (world)  y0 y1  size_x size_z  distance  object\n");
    int shown = 0, noVt = 0, noRegion = 0, noOffset = 0, noBox = 0, implausible = 0, tooFar = 0, valid = 0, samples = 0;
    struct Near { float d; char text[240]; }; static Near nearest[40]; int nearCount = 0;
    uintptr_t noRegionVt[60]; int noRegionCount[60]; int noRegionKinds = 0;
    for (size_t i = 0; i < total; ++i)
    {
        uintptr_t vt = 0; if (!all[i] || !ReadMem(reinterpret_cast<const void*>(all[i]), &vt, 8)) { ++noVt; continue; }
        void* e = reinterpret_cast<void*>(all[i]);
        void* region = SafeRegionOf(e);
        if (!region)
        {   // which classes have no region (most of the list): counted per vtable, printed at the end
            ++noRegion; bool seen = false;
            for (int k = 0; k < noRegionKinds; ++k) if (noRegionVt[k] == vt) { ++noRegionCount[k]; seen = true; break; }
            if (!seen && noRegionKinds < 60) { noRegionVt[noRegionKinds] = vt; noRegionCount[noRegionKinds] = 1; ++noRegionKinds; }
            continue;
        }
        const int* off = api.offset(region); int o[3] = {0, 0, 0}; float b[6];
        if (!off || !ReadMem(off, o, 12)) { ++noOffset; continue; }
        if (!ReadMem(boxOf(e, false), b, 24)) { ++noBox; continue; }
        const float x0 = b[0] - b[3] + o[0], z0 = b[2] - b[5] + o[2], x1 = b[0] + b[3] + o[0], z1 = b[2] + b[5] + o[2];   // centre +- half extents
        char cls[80]; VtClassName(vt, cls, sizeof(cls));
        if (samples < 12) { ++samples; std::fprintf(out, "sample: %s object %p region %p offset (%d,%d,%d) raw box %.2f %.2f %.2f / %.2f %.2f %.2f\n", cls, e, region, o[0], o[1], o[2], b[0], b[1], b[2], b[3], b[4], b[5]); }
        if (!(x1 >= x0 && z1 >= z0) || x1 - x0 > 200.f || z1 - z0 > 200.f) { ++implausible; continue; }
        ++valid;
        const float dx = (x0 + x1) * 0.5f - px, dz = (z0 + z1) * 0.5f - pz, d = std::sqrt(dx * dx + dz * dz);
        char flag[24] = ""; if (!std::strcmp(cls, "Decoration")) { unsigned char dyn = 0; if (ReadMem(static_cast<unsigned char*>(e) + 0x460, &dyn, 1)) std::snprintf(flag, sizeof(flag), " dyn=%d", dyn ? 1 : 0); }
        char line[240]; std::snprintf(line, sizeof(line), "%s%s  %.2f %.2f %.2f %.2f  y %.2f +- %.2f  size %.2f x %.2f  d=%.1f  %p\n", cls, flag, x0, z0, x1, z1, b[1], b[4], x1 - x0, z1 - z0, d, e);
        if (d <= radius && shown < 700) { std::fputs(line, out); ++shown; } else if (d > radius) ++tooFar;
        // the 40 nearest valid objects whatever the radius (to see whether the coordinates fit at all)
        int at = nearCount; while (at > 0 && nearest[at - 1].d > d) --at;
        if (at < 40) { const int last = nearCount < 40 ? nearCount : 39; for (int k = last; k > at; --k) nearest[k] = nearest[k - 1]; nearest[at].d = d; std::memcpy(nearest[at].text, line, sizeof(line)); if (nearCount < 40) ++nearCount; }
    }
    std::fprintf(out, "\ncounts: no vtable %d, no region %d, no region offset %d, no box %d, implausible box %d, valid %d (within radius %d, farther %d)\n", noVt, noRegion, noOffset, noBox, implausible, valid, shown, tooFar);
    std::fprintf(out, "-- classes without a readable region (count) --\n");
    for (int k = 0; k < noRegionKinds; ++k) { char cls[80]; VtClassName(noRegionVt[k], cls, sizeof(cls)); std::fprintf(out, "  %s %d\n", cls, noRegionCount[k]); }
    std::fprintf(out, "-- the 40 nearest valid objects, whatever the radius --\n");
    for (int k = 0; k < nearCount; ++k) std::fputs(nearest[k].text, out);
    VirtualFree(all, 0, MEM_RELEASE);
    std::fclose(out);
    std::snprintf(answer, cap, "OK NAVOBJ %d objects within %.0f units written to gdc-navobj.txt\n", shown, radius);
}

// control thread, every 50 ms: while mode 3 is on, look every 1.5 s whether the player's level or its neighbours (or their meshes) changed and rebuild the lines


// ---- explored cells: the game unloads a region when the character walks away; what was explored there stays drawn (like the automap of Path of Exile) ----
static const unsigned kExploredSlots = 1u << 20;   // 8 MB: about 730 000 cells of 2 x 2 units before it is cleared (a whole game area is far below that)
static unsigned long long g_explored[kExploredSlots]; static unsigned g_exploredCount = 0;
static unsigned long long ExploredKey(float wx, float wz) { const long long cx = static_cast<long long>(std::floor(wx * 0.5f)), cz = static_cast<long long>(std::floor(wz * 0.5f)); return (static_cast<unsigned long long>(cx + 100000) << 24 | static_cast<unsigned long long>(cz + 100000)) + 1ull; }
static unsigned ExploredSlot(unsigned long long k) { unsigned long long h = k * 0x9E3779B97F4A7C15ull; return static_cast<unsigned>(h >> 44) & (kExploredSlots - 1); }
static bool ExploredIs(float wx, float wz)
{
    const unsigned long long k = ExploredKey(wx, wz);
    for (unsigned i = ExploredSlot(k), n = 0; n < 64; i = (i + 1) & (kExploredSlots - 1), ++n) { if (g_explored[i] == k) return true; if (g_explored[i] == 0) return false; }
    return false;
}
static void ExploredMark(float wx, float wz)
{
    if (g_exploredCount > kExploredSlots / 10 * 7) { std::memset(g_explored, 0, sizeof(g_explored)); g_exploredCount = 0; }   // full: start again (the loaded regions mark themselves again within a second)
    const unsigned long long k = ExploredKey(wx, wz);
    for (unsigned i = ExploredSlot(k), n = 0; n < 64; i = (i + 1) & (kExploredSlots - 1), ++n) { if (g_explored[i] == k) return; if (g_explored[i] == 0) { g_explored[i] = k; ++g_exploredCount; return; } }
}
// the navigation meshes of levels the game has unloaded: kept so that the outline of what was explored stays (24 levels, the least recently seen is replaced)
struct NavMem { RawArray<unsigned char> data; unsigned sig = 0, size = 0; ULONGLONG seen = 0; };
static NavMem g_navMem[24];
static unsigned g_navFailedSig = 0;
static void NavForget()
{
    g_navFailedSig = 0;
    for (int i = 0; i < 24; ++i) { g_navMem[i].sig = 0; g_navMem[i].size = 0; g_navMem[i].data.size = 0; if (g_navMem[i].data.data) { VirtualFree(g_navMem[i].data.data, 0, MEM_RELEASE); g_navMem[i].data.data = nullptr; g_navMem[i].data.cap = 0; } }
    std::memset(g_explored, 0, sizeof(g_explored)); g_exploredCount = 0; g_navSig = 0; g_navLast = 0;
}

// ---- Fog of war for the outline map (1.23): lines and boxes in parts of the map the character has not explored are not drawn ----
// The game's own question FogOfWar::IsInFog(Vec3 region-relative) is asked for three points of every line (both ends and the middle) and for the centre of every obstacle box; a line is hidden only when all its points
// are in fog. Every region has its own FogOfWar (Region::GetFogOfWar), 18 x 18 cells covering the region's 144 x 144 units; a point is asked of the region that contains it, a point in no region counts as visible.
// Measured with the fog probe (test115): in a dungeon almost everything is fog, in the open world the explored part is one area.
static std::atomic<bool> g_fogHide{true};
static unsigned char* g_segFog = nullptr; static int g_segFogCount = 0;
static unsigned char g_obsFog[kMaxObs];
// Computes the fog flags of the lines and boxes and publishes them. With newSegs the new lines are published in the SAME locked step as their flags (audit: between a swap and the flags every line was drawn,
// so the unexplored map flashed on each level change); without it the flags are made for the lines that are current. Also refreshes the flags of the obstacle boxes (they change every 1.5 s).
static void NavApplyFog(void** regions, int regionCount, NavSeg* newSegs = nullptr, int newCount = 0, unsigned newSig = 0)
{
    typedef void* (__fastcall* FogOfRegionFn)(void*, bool);
    typedef bool  (__fastcall* InFogFn)(void*, const float*);
    static FogOfRegionFn getFog = nullptr; static InFogFn inFog = nullptr;
    if (!getFog) { HMODULE engine = GetModuleHandleA("Engine.dll"); getFog = reinterpret_cast<FogOfRegionFn>(GetProcAddress(engine, "?GetFogOfWar@Region@GAME@@QEAAPEAVFogOfWar@2@_N@Z")); inFog = reinterpret_cast<InFogFn>(GetProcAddress(engine, "?IsInFog@FogOfWar@GAME@@QEBA_NAEBVVec3@2@@Z")); }
    NavApi& api = Api();
    const NavSeg* base = newSegs ? newSegs : g_navSegs; const int n = newSegs ? newCount : g_navSegCount;
    // publishes the (new) lines with the flags (flags may be null = no fog information: every line is drawn) and the obstacle flags, in one locked step
    auto publish = [&](unsigned char* flags, const unsigned char* obs)
    {
        NavSeg* oldSegs = nullptr; unsigned char* oldFlags = nullptr;
        AcquireSRWLockExclusive(&g_navLock);
        if (newSegs) { oldSegs = g_navSegs; g_navSegs = newSegs; g_navSegCount = newCount; g_navSig = newSig; }
        oldFlags = g_segFog; g_segFog = flags; g_segFogCount = flags ? n : 0;
        if (obs) std::memcpy(g_obsFog, obs, sizeof(g_obsFog)); else std::memset(g_obsFog, 0, sizeof(g_obsFog));
        ReleaseSRWLockExclusive(&g_navLock);
        if (oldSegs) VirtualFree(oldSegs, 0, MEM_RELEASE);
        if (oldFlags) VirtualFree(oldFlags, 0, MEM_RELEASE);
    };
    if (!g_fogHide.load() || !getFog || !inFog || !api.ok) { publish(nullptr, nullptr); return; }
    struct FR { void* fog; int ox, oz; } rs[10]; int rc = 0;
    for (int i = 0; i < regionCount && rc < 10; ++i)
    {
        void* fog = getFog(regions[i], false); const int* off = api.offset(regions[i]); int o[3] = {0, 0, 0};
        if (!Readable(fog) || !off || !ReadMem(off, o, 12)) continue;
        rs[rc].fog = fog; rs[rc].ox = o[0]; rs[rc].oz = o[2]; ++rc;
    }
    if (rc == 0) { publish(nullptr, nullptr); return; }
    auto fogged = [&](float wx, float wz) -> bool {
        // a point in a region that is loaded now: the game's answer, and a point it calls explored is remembered (2 x 2 unit cells);
        // a point in no loaded region (the character walked away and the game unloaded it): explored if it was remembered
        for (int r = 0; r < rc; ++r)
        {
            const float rx = wx - rs[r].ox, rz = wz - rs[r].oz;
            if (rx >= 0.f && rx < 144.f && rz >= 0.f && rz < 144.f) { const float v[3] = { rx, 0.f, rz }; const bool f = inFog(rs[r].fog, v); if (!f) ExploredMark(wx, wz); return f; }
        }
        return !ExploredIs(wx, wz);
    };
    unsigned char* flags = nullptr;
    if (n > 0)
    {
        flags = static_cast<unsigned char*>(VirtualAlloc(nullptr, n, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
        if (!flags) { publish(nullptr, nullptr); return; }
        for (int i = 0; i < n; ++i)
        {
            const NavSeg& g = base[i];
            flags[i] = (fogged(g.x0, g.z0) && fogged(g.x1, g.z1) && fogged((g.x0 + g.x1) * 0.5f, (g.z0 + g.z1) * 0.5f)) ? 1 : 0;
        }
    }
    unsigned char obsFlags[kMaxObs]; std::memset(obsFlags, 0, sizeof(obsFlags));
    for (int i = 0; i < g_obsCount && i < kMaxObs; ++i) obsFlags[i] = fogged((g_obs[i].x0 + g_obs[i].x1) * 0.5f, (g_obs[i].z0 + g_obs[i].z1) * 0.5f) ? 1 : 0;
    publish(flags, obsFlags);
}

static void NavTick()
{
    if (g_miniMode.load(std::memory_order_relaxed) != 3) { g_navPlayer = nullptr; g_navLast = 0; return; }   // not remembered: the next start of mode 3 looks the player up again at once
    const ULONGLONG now = GetTickCount64();
    if (now - g_navLast < 1500) return;
    g_navLast = now;
    NavApi& api = Api(); if (!api.ok) return;
    void* player = NavFindPlayerCached(); if (!player) { g_navPlayer = nullptr; return; }
    g_navPlayerVt = FindObjectTable("Player"); g_navPlayer = player;
    void* region = SafeRegionOf(player); if (!Readable(region)) return;
    { float ox = 0, oz = 0; if (NavPlayerWorld(&ox, &oz)) NavCollectObstacles(player, ox, oz); }
    HMODULE engine = GetModuleHandleA("Engine.dll");
    typedef const void* (__fastcall* NavDataFn)(void*); typedef unsigned (__fastcall* NavSizeFn)(void*);
    NavDataFn navData = reinterpret_cast<NavDataFn>(GetProcAddress(engine, "?GetNavigationData@Level@GAME@@QEBAPEBXXZ"));
    NavSizeFn navSize = reinterpret_cast<NavSizeFn>(GetProcAddress(engine, "?GetNavigationDataSize@Level@GAME@@QEBAIXZ"));
    if (!navData || !navSize) return;
    // the regions: the player's own and the connected ones (a vector of Region pointers: begin and end at +0 and +8)
    void* regions[10]; int regionCount = 0; regions[regionCount++] = region;
    const void* connected = api.connected(region);
    uintptr_t cb = 0, ce = 0;
    if (Readable(connected, 16) && ReadMem(connected, &cb, 8) && ReadMem(static_cast<const unsigned char*>(connected) + 8, &ce, 8) && ce >= cb && (ce - cb) / 8 <= 16)
        for (uintptr_t p = cb; p < ce && regionCount < 10; p += 8) { uintptr_t r = 0; if (ReadMem(reinterpret_cast<const void*>(p), &r, 8) && r && Readable(reinterpret_cast<const void*>(r))) regions[regionCount++] = reinterpret_cast<void*>(r); }
    RawArray<unsigned char> store[10]; const unsigned char* blobs[10]; unsigned sizes[10]; int blobCount = 0; unsigned sig = 0;
    for (int i = 0; i < regionCount; ++i)
    {
        void* level = api.level(regions[i], false); if (!Readable(level)) continue;
        const unsigned char* blob = static_cast<const unsigned char*>(navData(level)); const unsigned size = navSize(level);
        if (!blob || size < 49152 + 64 || size > (64u << 20) || !Readable(blob, 8) || !Readable(blob + size - 8, 8)) continue;
        if (!store[blobCount].resizeZero(size) || !ReadMem(blob, store[blobCount].data, size)) continue;
        blobs[blobCount] = store[blobCount].data; sizes[blobCount] = size; sig = sig * 31 + NavSignature(blobs[blobCount], size); ++blobCount;
    }
    {   // a line in the log every few seconds: where the module thinks the player is (world), the region offset, how many levels
        static ULONGLONG lastLog = 0; float lx = 0, lz = 0; int o[3] = {0, 0, 0}; const int* off = api.offset(region); if (off) ReadMem(off, o, 12);
        if (now - lastLog > 5000) { lastLog = now; Log("outline map: player %s at %.1f, %.1f (region offset %d, %d), %d level(s) with mesh, %d lines (%d drawn in the last frame), %d obstacle boxes", NavPlayerWorld(&lx, &lz) ? "world" : "unknown", lx, lz, o[0], o[2], blobCount, g_navSegCount, g_drawnLines.load(), g_obsCount); }
    }
    if (blobCount == 0) { NavApplyFog(regions, regionCount); return; }   // (the obstacle boxes still need fresh fog flags)
    // remember the meshes seen now and add those remembered from levels that are not loaded any more
    const unsigned char* allBlobs[34]; unsigned allSizes[34]; int allCount = 0; unsigned allSig = 0;
    for (int i = 0; i < blobCount; ++i)
    {
        allBlobs[allCount] = blobs[i]; allSizes[allCount] = sizes[i]; ++allCount;
        unsigned bs = NavSignature(blobs[i], sizes[i]); int slot = -1, oldest = 0;
        for (int m = 0; m < 24; ++m) { if (g_navMem[m].size && g_navMem[m].sig == bs && g_navMem[m].size == sizes[i]) { slot = m; break; } if (g_navMem[m].seen < g_navMem[oldest].seen) oldest = m; }
        if (slot < 0) { slot = oldest; if (g_navMem[slot].data.resizeZero(sizes[i])) { std::memcpy(g_navMem[slot].data.data, blobs[i], sizes[i]); g_navMem[slot].sig = bs; g_navMem[slot].size = sizes[i]; } else g_navMem[slot].size = 0; }
        g_navMem[slot].seen = now;
    }
    for (int m = 0; m < 24 && allCount < 34; ++m)
    {
        if (!g_navMem[m].size) continue;
        bool loaded = false; for (int i = 0; i < blobCount; ++i) if (sizes[i] == g_navMem[m].size && NavSignature(blobs[i], sizes[i]) == g_navMem[m].sig) loaded = true;
        if (loaded) continue;
        allBlobs[allCount] = g_navMem[m].data.data; allSizes[allCount] = g_navMem[m].size; ++allCount;
    }
    for (int i = 0; i < allCount; ++i) allSig = allSig * 31 + NavSignature(allBlobs[i], allSizes[i]);
    sig = allSig;
    if (sig == g_navSig) { NavApplyFog(regions, regionCount); return; }   // the same meshes as before: only the fog changes
    // anchor: a tile of the player's own level
    int anchorTx = 0, anchorTz = 0; bool anchored = false;
    for (unsigned i = 0; i + 64 < sizes[0] && !anchored; ++i)
        if (blobs[0][i] == 'R' && blobs[0][i + 1] == 'L' && blobs[0][i + 2] == 'T' && blobs[0][i + 3] == 'D') { std::memcpy(&anchorTx, blobs[0] + i + 8, 4); std::memcpy(&anchorTz, blobs[0] + i + 12, 4); anchored = true; }
    if (!anchored) { NavApplyFog(regions, regionCount); return; }
    if (sig == g_navFailedSig) { NavApplyFog(regions, regionCount); return; }   // a build that failed for these meshes is not repeated (and logged) every 1.5 s (MAPFORGET clears it)
    NavSeg* segs = nullptr; int count = 0;
    if (!NavBuildSegments(allBlobs, allSizes, allCount, anchorTx, anchorTz, &segs, &count)) { Log("outline map: the navigation data of %d level(s) could not be read", allCount); g_navFailedSig = sig; NavApplyFog(regions, regionCount); return; }
    Log("outline map: %d lines from %d level(s) (%d loaded, the rest remembered)", count, allCount, blobCount);
    NavApplyFog(regions, regionCount, segs, count, sig);   // publishes the lines together with their fog flags
}


// render thread: draws the lines around the player. The direction of the map axes comes from the camera of the minimap window; the centre is the player's position (read from the entity each frame), or, if that
// is not known, the world point the minimap window is centred on.
static void NavDrawOutline(void* map, void* canvas, const float* offset)
{
    (void)offset;
    typedef void (__fastcall* LineFn)(void*, const float*, const float*, const float*);
    typedef int (__fastcall* DimFn)(void*);
    static LineFn line = nullptr; static DimFn canvasW = nullptr, canvasH = nullptr;
    if (!line) { HMODULE engine = GetModuleHandleA("Engine.dll"); line = reinterpret_cast<LineFn>(GetProcAddress(engine, "?RenderLine@GraphicsCanvas@GAME@@QEAAXAEBVVec2@2@0AEBVColor@2@@Z")); canvasW = reinterpret_cast<DimFn>(GetProcAddress(engine, "?GetWidth@GraphicsCanvas@GAME@@QEBAHXZ")); canvasH = reinterpret_cast<DimFn>(GetProcAddress(engine, "?GetHeight@GraphicsCanvas@GAME@@QEBAHXZ")); }
    if (!line || !canvasW || !canvasH || !g_project || !canvas || !map) return;
    const unsigned char* m = static_cast<const unsigned char*>(map);
    float cx = 0, cz = 0;
    bool centreIsWorld = true;
    if (!NavPlayerWorld(&cx, &cz) && g_posOffset >= 0) return;   // calibrated, but no player at the moment (mode 3 just switched on, a character loads): the camera origin would put the lines in a wrong place for some frames
    if (g_posOffset < 0) { std::memcpy(&cx, m + 0x198, 4); std::memcpy(&cz, m + 0x1A0, 4); centreIsWorld = false; }   // the camera origin is in the region's own coordinates
    if (!(cx > -1e6f && cx < 1e6f && cz > -1e6f && cz < 1e6f)) return;
    const void* camera = m + 0x170; const void* viewport = m + 0x1C8;
    float p0[2] = {0, 0}, p1[2] = {0, 0}, p2[2] = {0, 0};
    const float w0[3] = { cx, 0.f, cz }, w1[3] = { cx + 1.f, 0.f, cz }, w2[3] = { cx, 0.f, cz + 1.f };
    g_project(camera, p0, w0, viewport); g_project(camera, p1, w1, viewport); g_project(camera, p2, w2, viewport);
    float ex[2] = { p1[0] - p0[0], p1[1] - p0[1] }, ez[2] = { p2[0] - p0[0], p2[1] - p0[1] };
    const float len = std::sqrt(ex[0] * ex[0] + ex[1] * ex[1]);
    if (!(len > 1e-4f)) return;
    const float k = g_outScale.load(std::memory_order_relaxed) / len;
    ex[0] *= k; ex[1] *= k; ez[0] *= k; ez[1] *= k;
    const int W = canvasW(canvas), H = canvasH(canvas);
    if (W < 200 || H < 200 || W > 16000 || H > 16000) return;
    const float sx = W * 0.5f, sy = H * 0.5f;
    // circle of the chosen radius around the player (fast), or with MAPFULL 1 everything that falls on the screen (like the automap of Path of Exile, slower). In the second case the world distance used to skip far lines quickly is the screen's half diagonal
    // divided by the shorter of the two axis lengths (the view is foreshortened), so it never skips something that is on the screen.
    const float ezLen = std::sqrt(ez[0] * ez[0] + ez[1] * ez[1]), shortAxis = (ezLen < len * k ? ezLen : len * k);
    if (!(shortAxis > 1e-3f)) return;
    const float radius = g_outFull.load(std::memory_order_relaxed) ? std::sqrt(sx * sx + sy * sy) / shortAxis + 8.f : g_outRadius.load(std::memory_order_relaxed), r2 = radius * radius;
    auto onScreen = [&](const float* a, const float* b) { const float m = 40.f; return !((a[0] < -m && b[0] < -m) || (a[0] > W + m && b[0] > W + m) || (a[1] < -m && b[1] < -m) || (a[1] > H + m && b[1] > H + m)); };
    const int look = g_outColor.load(std::memory_order_relaxed), width = g_outWidth.load(std::memory_order_relaxed); const bool glow = g_outGlow.load(std::memory_order_relaxed);
    const float* pc = kLinePresets[look < 0 || look > 5 ? 0 : look];
    const float alpha = g_outAlpha.load(std::memory_order_relaxed);
    const float color[4] = { pc[0], pc[1], pc[2], alpha }, glowColor[4] = { pc[0], pc[1], pc[2], alpha * 0.28f };
    // a line of the chosen width (1 to 3 pixels: copies shifted by whole pixels) with an optional soft glow (dim copies two pixels away) underneath
    auto thickLine = [&](const float* a, const float* b)
    {
        if (glow) { static const float g[4][2] = { {2.f, 0.f}, {-2.f, 0.f}, {0.f, 2.f}, {0.f, -2.f} }; for (int k = 0; k < 4; ++k) { const float a2[2] = { a[0] + g[k][0], a[1] + g[k][1] }, b2[2] = { b[0] + g[k][0], b[1] + g[k][1] }; line(canvas, a2, b2, glowColor); } }
        const int lo = width == 3 ? -1 : 0, hi = width == 1 ? 0 : (width == 2 ? 1 : 1);
        for (int dy = lo; dy <= hi; ++dy) for (int dx = lo; dx <= hi; ++dx) { const float a2[2] = { a[0] + dx, a[1] + dy }, b2[2] = { b[0] + dx, b[1] + dy }; line(canvas, a2, b2, color); }
    };
    int drawn = 0;
    AcquireSRWLockShared(&g_navLock);
    for (int i = 0; i < g_navSegCount; ++i)
    {
        if (g_segFogCount == g_navSegCount && g_segFog && g_segFog[i]) continue;   // not explored yet
        const NavSeg& s = g_navSegs[i];
        const float ax = s.x0 - cx, az = s.z0 - cz, bx = s.x1 - cx, bz = s.z1 - cz;
        if (ax * ax + az * az > r2 && bx * bx + bz * bz > r2) continue;
        const float a[2] = { sx + ex[0] * ax + ez[0] * az, sy + ex[1] * ax + ez[1] * az }, b[2] = { sx + ex[0] * bx + ez[0] * bz, sy + ex[1] * bx + ez[1] * bz };
        if (onScreen(a, b)) { thickLine(a, b); ++drawn; }
    }
    const float obsColor[4] = { 1.0f, 0.72f, 0.35f, g_outAlpha.load(std::memory_order_relaxed) };
    for (int i = 0; i < g_obsCount; ++i)
    {   // footprints of objects that block the way: four lines each
        if (g_obsFog[i]) continue;   // not explored yet
        const ObsRect& r = g_obs[i];
        const int oc = g_obsColor[r.kind == 1 ? 0 : r.kind == 2 ? 1 : r.kind == 8 ? 2 : 3].load(std::memory_order_relaxed); const float* op = kLinePresets[oc < 0 || oc > 6 ? 6 : oc];
        float shown[4] = { op[0], op[1], op[2], obsColor[3] }; if (r.kind == 16 && shown[3] < 0.9f) shown[3] = 0.9f;   // set piece squares are drawn strong
        const float xs[4] = { r.x0, r.x1, r.x1, r.x0 }, zs[4] = { r.z0, r.z0, r.z1, r.z1 };
        const float cx0 = (r.x0 + r.x1) * 0.5f - cx, cz0 = (r.z0 + r.z1) * 0.5f - cz;
        { const float hx = (r.x1 - r.x0) * 0.5f, hz = (r.z1 - r.z0) * 0.5f; const float reach = __builtin_sqrtf(r2) + __builtin_sqrtf(hx * hx + hz * hz); if (cx0 * cx0 + cz0 * cz0 > reach * reach) continue; }   // the whole box counts, not only its centre: a large box half inside the circle keeps its lines
        {   // off screen only when ALL four corners lie beyond the same screen edge
            bool left = true, right = true, top = true, bottom = true;
            for (int c = 0; c < 4; ++c)
            {
                const float qx = xs[c] - cx, qz = zs[c] - cz, px = sx + ex[0] * qx + ez[0] * qz, py = sy + ex[1] * qx + ez[1] * qz;
                left = left && px < -100.f; right = right && px > W + 100.f; top = top && py < -100.f; bottom = bottom && py > H + 100.f;
            }
            if (left || right || top || bottom) continue;
        }
        for (int c = 0; c < 4; ++c)
        {
            const int d = (c + 1) & 3;
            const float ax = xs[c] - cx, az = zs[c] - cz, bx = xs[d] - cx, bz = zs[d] - cz;
            const float a[2] = { sx + ex[0] * ax + ez[0] * az, sy + ex[1] * ax + ez[1] * az }, b[2] = { sx + ex[0] * bx + ez[0] * bz, sy + ex[1] * bx + ez[1] * bz };
            line(canvas, a, b, shown);
            if (r.kind == 16) { const float a2[2] = { a[0] + 1.f, a[1] + 1.f }, b2[2] = { b[0] + 1.f, b[1] + 1.f }; line(canvas, a2, b2, shown); }   // two pixels wide
        }
    }
    g_drawnLines.store(drawn, std::memory_order_relaxed);
    ReleaseSRWLockShared(&g_navLock);
    if ((g_pinsMini.load(std::memory_order_relaxed) && g_pinCount > 0) || g_radarCount > 0)
    {   // the pins of the Drop Catalog (and the radar's markers) on the outline map: same world -> screen as the lines; names next to the mouse pointer, or always
        const int nameMode = g_pinNameMode.load(std::memory_order_relaxed);
        float mx = -1e6f, my = -1e6f; bool haveMouse = false;
        if (nameMode != 0) { TextInit(); if (g_textOk && nameMode == 1) haveMouse = MouseInCanvas(canvas, &mx, &my); }
        const float fx = centreIsWorld ? 0.f : g_pinFrameX.load(std::memory_order_relaxed), fz = centreIsWorld ? 0.f : g_pinFrameZ.load(std::memory_order_relaxed);
        int hovered = 0; const float charWidth = 0.0102f * H; const float pinScale = g_pinSize.load(std::memory_order_relaxed);
        const bool arrows = g_pinArrows.load(std::memory_order_relaxed); if (arrows) TextInit();
        int arrowPin[6]; float arrowDist[6]; int arrowCount = 0;   // the nearest pins that are not on the map (arrows at its edge)
        const bool userPins = g_pinsMini.load(std::memory_order_relaxed);   // the block also runs for the radar's markers alone
        AcquireSRWLockShared(&g_pinLock);
        for (int i = 0; userPins && i < g_pinCount; ++i)
        {
            if (!PinShown(g_pins[i].kind)) continue;
            const float ax = g_pins[i].x - fx - cx, az = g_pins[i].z - fz - cz;
            const float px = sx + ex[0] * ax + ez[0] * az, py = sy + ex[1] * ax + ez[1] * az;
            if (ax * ax + az * az > r2 || px < 0 || py < 0 || px > W || py > H)
            {
                if (arrows && g_pins[i].kind != 9)
                {   // keep the six nearest, sorted (entrances are too many for arrows)
                    const float d2 = ax * ax + az * az; int at = arrowCount < 6 ? arrowCount++ : (d2 < arrowDist[5] ? 5 : -1);
                    if (at >= 0) { arrowPin[at] = i; arrowDist[at] = d2; while (at > 0 && arrowDist[at] < arrowDist[at - 1]) { const float td = arrowDist[at]; arrowDist[at] = arrowDist[at - 1]; arrowDist[at - 1] = td; const int ti = arrowPin[at]; arrowPin[at] = arrowPin[at - 1]; arrowPin[at - 1] = ti; --at; } }
                }
                continue;
            }
            DrawMarker(canvas, px, py, g_pins[i].kind, pinScale);
            if (nameMode != 0 && g_textOk && g_pins[i].name[0])
            {
                const float dx = px - mx, dy = py - my;
                if (nameMode == 2 || (haveMouse && hovered < 8 && dx * dx + dy * dy <= 14.f * 14.f))
                {
                    int tx0 = static_cast<int>(px) + 9; const float tw = static_cast<float>(std::strlen(g_pins[i].name)) * charWidth;
                    if (px + 9.f + tw > W) tx0 = static_cast<int>(px - 9.f - tw);
                    g_text(canvas, tx0, static_cast<int>(py) - 9 + (nameMode == 1 ? hovered * 16 : 0), g_pins[i].name, &g_textStyle, PinColor(g_pins[i].kind), 0);
                    if (nameMode == 1) ++hovered;
                }
            }
        }
        // the In-Game Radar's markers on the outline map: quest objectives and points of interest as the radar would show them, as markers with names next to the mouse pointer
        for (int i = 0; i < g_radarCount; ++i)
        {
            if (!PinShown(g_radarPins[i].kind)) continue;
            const float ax = g_radarPins[i].x - fx - cx, az = g_radarPins[i].z - fz - cz;
            if (ax * ax + az * az > r2) continue;
            const float px = sx + ex[0] * ax + ez[0] * az, py = sy + ex[1] * ax + ez[1] * az;
            if (px < 0 || py < 0 || px > W || py > H) continue;
            DrawMarker(canvas, px, py, g_radarPins[i].kind, pinScale);
            if (nameMode != 0 && g_textOk && g_radarPins[i].name[0])
            {
                const float dx = px - mx, dy = py - my;
                if (nameMode == 2 || (haveMouse && hovered < 8 && dx * dx + dy * dy <= 14.f * 14.f))
                {
                    int tx0 = static_cast<int>(px) + 9; const float tw = static_cast<float>(std::strlen(g_radarPins[i].name)) * charWidth;
                    if (px + 9.f + tw > W) tx0 = static_cast<int>(px - 9.f - tw);
                    g_text(canvas, tx0, static_cast<int>(py) - 9 + (nameMode == 1 ? hovered * 16 : 0), g_radarPins[i].name, &g_textStyle, PinColor(g_radarPins[i].kind), 0);
                    if (nameMode == 1) ++hovered;
                }
            }
        }
        // arrows: at the edge of the circle (or of the screen with the full screen map) a short arrow points to each of the nearest pins that are not on the map, with the distance in world units next to it
        for (int a = 0; a < arrowCount; ++a)
        {
            const Pin& pn = g_pins[arrowPin[a]];
            const float ax = pn.x - fx - cx, az = pn.z - fz - cz, dist = std::sqrt(arrowDist[a]);
            if (!(dist > 1e-3f)) continue;
            float ux = ex[0] * ax + ez[0] * az, uy = ex[1] * ax + ez[1] * az; const float ul = std::sqrt(ux * ux + uy * uy);
            if (!(ul > 1e-3f)) continue;
            ux /= ul; uy /= ul;
            float tipX, tipY;
            if (g_outFull.load(std::memory_order_relaxed))
            {   // along the ray from the centre to the edge of the screen (36 pixels in)
                const float m = 36.f; float t = 1e9f;
                if (ux > 1e-4f) t = std::fmin(t, (W - m - sx) / ux); else if (ux < -1e-4f) t = std::fmin(t, (m - sx) / ux);
                if (uy > 1e-4f) t = std::fmin(t, (H - m - sy) / uy); else if (uy < -1e-4f) t = std::fmin(t, (m - sy) / uy);
                tipX = sx + ux * t; tipY = sy + uy * t;
            }
            else
            {   // on the circle of the chosen radius (a little inside it)
                const float wr = g_outRadius.load(std::memory_order_relaxed) * 0.93f, wx = ax / dist * wr, wz = az / dist * wr;
                tipX = sx + ex[0] * wx + ez[0] * wz; tipY = sy + ex[1] * wx + ez[1] * wz;
            }
            const float* pc = PinColor(pn.kind); const float col[4] = { pc[0], pc[1], pc[2], 1.f };
            const float tail[2] = { tipX - ux * 24.f, tipY - uy * 24.f }, tip[2] = { tipX, tipY };
            line(canvas, tail, tip, col);
            const float l1[2] = { tipX - ux * 11.f - uy * 6.f, tipY - uy * 11.f + ux * 6.f }, l2[2] = { tipX - ux * 11.f + uy * 6.f, tipY - uy * 11.f - ux * 6.f };
            line(canvas, tip, l1, col); line(canvas, tip, l2, col);
            const float t2[2] = { tipX - ux * 24.f + 1.f, tipY - uy * 24.f }, tp2[2] = { tipX + 1.f, tipY }; line(canvas, t2, tp2, col);   // a second line next to it: two pixels wide
            if (g_textOk)
            {
                char label[16]; std::snprintf(label, sizeof(label), "%d", static_cast<int>(dist + 0.5f));
                const float lx = tipX - ux * 40.f - 10.f, ly = tipY - uy * 40.f - 8.f;
                g_text(canvas, static_cast<int>(lx), static_cast<int>(ly), label, &g_textStyle, col, 0);
            }
        }
        ReleaseSRWLockShared(&g_pinLock);
    }
    DrawMarker(canvas, sx, sy, 7);   // the player
}


// ---- Fog of war probe (research for the outline map): reads the player's region fog object and writes what it finds to Z:\tmp\gdc-fogprobe.txt. Changes nothing in the game. ----
static void FogProbe(float wx, float wz, char* answer, size_t cap)
{
    HMODULE engine = GetModuleHandleA("Engine.dll");
    FILE* out = std::fopen(TempPath("gdc-fogprobe.txt"), "w");
    if (!engine || !out) { std::snprintf(answer, cap, "ERROR NO_ENGINE_OR_FILE\n"); if (out) std::fclose(out); return; }
    auto fail = [&](const char* why) { std::fprintf(out, "STOP: %s\n", why); std::fclose(out); std::snprintf(answer, cap, "ERROR FOGPROBE %s (details in gdc-fogprobe.txt)\n", why); };
    typedef void* (__fastcall* FogOfRegionFn)(void*, bool);
    typedef int   (__fastcall* SizeFn)(void*);
    typedef unsigned char* (__fastcall* DataFn)(void*);
    typedef bool  (__fastcall* InFogFn)(void*, const float*);
    FogOfRegionFn getFog = reinterpret_cast<FogOfRegionFn>(GetProcAddress(engine, "?GetFogOfWar@Region@GAME@@QEAAPEAVFogOfWar@2@_N@Z"));
    SizeFn xs = reinterpret_cast<SizeFn>(GetProcAddress(engine, "?GetXSize@FogOfWar@GAME@@QEBAHXZ")), ys = reinterpret_cast<SizeFn>(GetProcAddress(engine, "?GetYSize@FogOfWar@GAME@@QEBAHXZ"));
    DataFn getData = reinterpret_cast<DataFn>(GetProcAddress(engine, "?GetData@FogOfWar@GAME@@QEAAPEAEXZ"));
    InFogFn inFog = reinterpret_cast<InFogFn>(GetProcAddress(engine, "?IsInFog@FogOfWar@GAME@@QEBA_NAEBVVec3@2@@Z"));
    if (!getFog || !xs || !ys || !getData || !inFog) return fail("exports missing");
    NavApi& api = Api(); if (!api.ok) return fail("navigation API missing");
    void* player = NavFindPlayer(); if (!player) return fail("no player found");
    void* region = SafeRegionOf(player); if (!Readable(region)) return fail("no region");
    int o[3] = {0, 0, 0}; const int* off = api.offset(region); if (off) ReadMem(off, o, 12);
    std::fprintf(out, "player world %.2f %.2f, region offset %d %d %d, region %p\n", wx, wz, o[0], o[1], o[2], region);
    for (int pass = 0; pass < 2; ++pass)
    {
        void* fog = getFog(region, pass == 1);
        std::fprintf(out, "GetFogOfWar(region, create=%d) -> %p\n", pass, fog);
        if (!Readable(fog)) continue;
        const int nx = xs(fog), ny = ys(fog); unsigned char* data = getData(fog);
        float kScale = 0, kInv = 0, kVis = 0;
        { const void* a = reinterpret_cast<const void*>(GetProcAddress(engine, "?kScale@FogOfWar@GAME@@2MB")); if (a) ReadMem(a, &kScale, 4); a = reinterpret_cast<const void*>(GetProcAddress(engine, "?kInvScale@FogOfWar@GAME@@2MB")); if (a) ReadMem(a, &kInv, 4); a = reinterpret_cast<const void*>(GetProcAddress(engine, "?kVisibleRange@FogOfWar@GAME@@2MB")); if (a) ReadMem(a, &kVis, 4); }
        std::fprintf(out, "size %d x %d, data %p, kScale %.4f kInvScale %.4f kVisibleRange %.3f\n", nx, ny, data, kScale, kInv, kVis);
        if (nx > 0 && ny > 0 && nx <= 4096 && ny <= 4096 && Readable(data) && Readable(data + (size_t)nx * ny - 1))
        {
            unsigned hist[256] = {0}; const size_t total = (size_t)nx * ny;
            for (size_t i = 0; i < total; ++i) ++hist[data[i]];
            std::fprintf(out, "data bytes %zu, histogram of byte values (nonzero):", total);
            for (int v = 0; v < 256; ++v) if (hist[v]) std::fprintf(out, " %d:%u", v, hist[v]);
            std::fprintf(out, "\nwhole array, 1 char per block (0 = all bytes 0, # = all nonzero, + = mixed), at most 128 columns:\n");
            const int bx = nx > 128 ? (nx + 127) / 128 : 1, by = bx;
            for (int y0 = 0; y0 < ny; y0 += by)
            {
                for (int x0 = 0; x0 < nx; x0 += bx)
                {
                    int nz = 0, cnt = 0;
                    for (int y = y0; y < y0 + by && y < ny; ++y) for (int x = x0; x < x0 + bx && x < nx; ++x) { ++cnt; if (data[(size_t)y * nx + x]) ++nz; }
                    std::fputc(nz == 0 ? '0' : nz == cnt ? '#' : '+', out);
                }
                std::fputc('\n', out);
            }
        }
        // the game's own question: IsInFog at points around the player (region-relative position), 61 x 61 points, 2 units apart; '#' = in fog, '.' = explored, 'P' = the player's point
        std::fprintf(out, "IsInFog around the player (region-relative %.2f %.2f; rows = z from -60 to +60, columns = x from -60 to +60, step 2):\n", wx - o[0], wz - o[2]);
        int fogCount = 0, clearCount = 0;
        for (int iz = 30; iz >= -30; --iz)
        {
            for (int ix = -30; ix <= 30; ++ix)
            {
                float v[3] = { wx - o[0] + ix * 2.f, 0.f, wz - o[2] + iz * 2.f };
                if (!(v[0] >= 0.f && v[0] < 144.f && v[2] >= 0.f && v[2] < 144.f)) { ++clearCount; std::fputc(' ', out); continue; }   // outside the region: the game is not asked
                const bool f = inFog(fog, v); if (f) ++fogCount; else ++clearCount;
                std::fputc(ix == 0 && iz == 0 ? 'P' : (f ? '#' : '.'), out);
            }
            std::fputc('\n', out);
        }
        std::fprintf(out, "points in fog %d, explored %d\n", fogCount, clearCount);
    }
    std::fclose(out);
    std::snprintf(answer, cap, "OK FOGPROBE details in gdc-fogprobe.txt\n");
}

// the pins are world coordinates, the map's camera counts in the coordinates of the region the map shows (the player's region): every 1.5 s the offset of that region is read (the pins moved when the
// character crossed into another region, test127). In a region with offset 0 (Devil's Crossing) nothing changes.
static void PinFrameTick()
{
    if (!g_drawPins.load(std::memory_order_relaxed) && !g_pinsMini.load(std::memory_order_relaxed)) return;
    static ULONGLONG last = 0; const ULONGLONG now = GetTickCount64();
    if (now - last < 1500) return;
    last = now;
    NavApi& api = Api(); if (!api.ok) return;
    void* player = NavFindPlayerCached(); if (!player) return;
    void* region = SafeRegionOf(player); if (!Readable(region)) return;
    const int* off = api.offset(region); int o[3] = {0, 0, 0};
    if (!off || !ReadMem(off, o, 12)) return;
    if (static_cast<float>(o[0]) != g_pinFrameX.load() || static_cast<float>(o[2]) != g_pinFrameZ.load()) Log("pins: the map shows a region with offset %d %d", o[0], o[2]);
    g_pinFrameX.store(static_cast<float>(o[0])); g_pinFrameZ.store(static_cast<float>(o[2]));
}

/// <summary>True when the active window belongs to this process (or the system cannot tell: no foreground window, as under some Wayland setups).</summary>
static bool GameHasFocus()
{
    HWND foreground = GetForegroundWindow();
    if (!foreground) return true;
    DWORD pid = 0; GetWindowThreadProcessId(foreground, &pid);
    return pid == 0 || pid == GetCurrentProcessId();
}

// called every ~50 ms from the server loop
static void HoverTick()
{
    ForceTick();
    PinFrameTick();
    NavTick();
    if (g_miniKeyOn.load(std::memory_order_relaxed))
    {
        static bool nDown = false;
        const bool n = (GetAsyncKeyState('N') & 0x8000) != 0 && GameHasFocus();   // only while the game window is the active one (chat in another window or program must not switch the map)
        if (n && !nDown) { const int top = g_outlineEnabled.load() ? 3 : 2; const int next = g_miniMode.load() % top + 1; g_miniMode.store(next); Log("minimap mode %d (key N)", next); }
        nDown = n;
    }
    // the research recorder is a developer tool: it needs Ctrl+Shift+F8 in the game window, a plain F8 (a key players use for other things) must not start it
    const bool down = (GetAsyncKeyState(VK_F8) & 0x8000) != 0 && (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 && (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0 && GameHasFocus();
    if (down && !g_recKeyDown && !g_recActive)
    {
        if (RecStart()) { g_recActive = true; g_recStart = g_recLast = GetTickCount64(); Beep(880, 150); }
        else Beep(220, 300);
    }
    g_recKeyDown = down;
    if (!g_recActive) return;
    const ULONGLONG now = GetTickCount64();
    if (now - g_recLast < 200) return;
    g_recLast = now;
    for (int i = 0; i < g_recCount; ++i)
    {
        unsigned char* cur = g_recNow + (size_t)i * kHlBytes; unsigned char* prev = g_recPrev + (size_t)i * kHlBytes;
        if (!ReadMem(reinterpret_cast<const void*>(g_recAddr[i]), cur, kHlBytes)) continue;
        if (std::memcmp(cur, prev, kHlBytes) == 0) continue;
        for (int o = 0; o < kHlBytes; ++o)
            if (cur[o] != prev[o])
            {
                unsigned char& n = g_recFlips[(size_t)i * kHlBytes + o]; if (n < 255) ++n;
                if ((o == 0x474 || o == 0x475) && g_recFlagCount < kRecFlagMax) { RecEvent& fe = g_recFlagLog[g_recFlagCount++]; fe.obj = static_cast<unsigned short>(i); fe.off = static_cast<unsigned short>(o); fe.from = prev[o]; fe.to = cur[o]; fe.ms = static_cast<unsigned>(now - g_recStart); }
                if (n <= 8 && g_recEvents < kRecMaxEvents) { RecEvent& ev = g_recLog[g_recEvents++]; ev.obj = static_cast<unsigned short>(i); ev.off = static_cast<unsigned short>(o); ev.from = prev[o]; ev.to = cur[o]; ev.ms = static_cast<unsigned>(now - g_recStart); }
            }
        std::memcpy(prev, cur, kHlBytes);
    }
    if (now - g_recStart >= static_cast<ULONGLONG>(kRecSeconds) * 1000) RecFinish();
}

static void Reply(SOCKET client, const char* text)
{
    int left = static_cast<int>(std::strlen(text));
    while (left > 0) { const int sent = send(client, text, left, 0); if (sent <= 0) return; text += sent; left -= sent; }   // a send error ends the reply (the send timeout bounds the wait)
}

static void Handle(SOCKET client, char* line)
{
    char answer[400];
    if (!std::strcmp(line, "PING") || !std::strcmp(line, "STATUS"))
    {
        if (!g_ready) { g_ready = Init(); }
        if (g_ready) std::snprintf(answer, sizeof(answer), "PONG EXT 1 slot=%d pets=%d rolls=%d outline=%d\n", g_slotIndex, g_enabled.load() ? 1 : 0, g_rollsOn ? 1 : 0, g_forceOn ? 1 : 0);
        else std::snprintf(answer, sizeof(answer), "PONG EXT 0 %s\n", g_initError);
    }
    else if (!std::strcmp(line, "PETS 1") || !std::strcmp(line, "PETS 0"))
    {
        if (!g_ready) g_ready = Init();
        if (!g_ready) std::snprintf(answer, sizeof(answer), "ERROR %s\n", g_initError);
        else if (!SetPets(line[5] == '1')) std::snprintf(answer, sizeof(answer), "ERROR PATCH_FAILED %s\n", g_petsFail);
        else std::snprintf(answer, sizeof(answer), "OK PETS %c\n", line[5]);
    }
    else if (!std::strcmp(line, "ROLLS 1") || !std::strcmp(line, "ROLLS 0"))
    {
        char detail[200]; const char* error = SetRolls(line[6] == '1', detail, sizeof(detail));
        if (error) std::snprintf(answer, sizeof(answer), "ERROR %s %s\n", error, detail);
        else std::snprintf(answer, sizeof(answer), "OK ROLLS %c n=%d\n", line[6], kTotal);
    }
    else if (!std::strcmp(line, "ROLLSTATS"))
    {
        char text[4000]; std::snprintf(text, sizeof(text), "ROLLSTATS on=%d\n", g_rollsOn ? 1 : 0);
        for (int i = 0; i < kTotal; ++i) { char item[160]; std::snprintf(item, sizeof(item), "%s %llu\n", TargetLabel(i), g_rollHits[i].load()); std::strcat(text, item); }
        const unsigned total = g_rollLogCount.load(); const unsigned shown = total < 24 ? total : 24;
        std::strcat(text, "LOG (the first 24 rolls: label, percent given, first value before -> after)\n");
        for (unsigned k = 0; k < shown; ++k)
        {
            const RollEntry& e = g_rollLog[k]; char item[200];
            if (e.has) std::snprintf(item, sizeof(item), "%s pct=%g %g -> %g\n", kRollTargets[e.target].label, e.amount, e.before, e.after);
            else std::snprintf(item, sizeof(item), "%s pct=%g\n", kRollTargets[e.target].label, e.amount);
            if (std::strlen(text) + std::strlen(item) + 8 < sizeof(text)) std::strcat(text, item);
        }
        std::strcat(text, "END\n"); Reply(client, text); return;
    }
    else if (!std::strcmp(line, "ROLLS ?")) std::snprintf(answer, sizeof(answer), "ROLLS %d n=%d\n", g_rollsOn ? 1 : 0, kTotal);
    else if (!std::strncmp(line, "MAPWATCH ", 9))
    {
        unsigned long long t = 0, r = 0; const char* msg = nullptr;
        if (std::sscanf(line + 9, "%llx %llx", &t, &r) >= 1 && t == 0) msg = WatchMap(0, 0, false);
        else if (t == 0 || r == 0 || t > 0x10000000ULL || r > 0x10000000ULL) msg = "bad numbers";
        else msg = WatchMap(static_cast<uintptr_t>(t), static_cast<uintptr_t>(r), true);
        if (msg) std::snprintf(answer, sizeof(answer), "ERROR %s\n", msg); else std::snprintf(answer, sizeof(answer), "OK MAPWATCH\n");
    }
    else if (!std::strncmp(line, "MAPDRAW ", 8))
    {
        int pins = 0, cross = 0; std::sscanf(line + 8, "%d %d", &pins, &cross);
        if (!g_renderSlot) std::snprintf(answer, sizeof(answer), "ERROR MAPWATCH_FIRST\n");
        else { g_drawPins = pins != 0; g_drawCross = cross != 0; std::snprintf(answer, sizeof(answer), "OK MAPDRAW %d %d\n", pins, cross); }
    }
    else if (!std::strncmp(line, "MAPPINSN ", 9) && (line[9] == '0' || line[9] == '1'))
    {   // MAPPINSN 0/1: the pins also on the minimap (N modes 1 and 2) and on the outline map (mode 3)
        g_pinsMini.store(line[9] == '1'); Log("pins on the minimap and outline map: %s", line[9] == '1' ? "on" : "off"); std::snprintf(answer, sizeof(answer), "OK MAPPINSN %c\n", line[9]);
    }
    else if (!std::strncmp(line, "MAPPINSTYLE ", 12))
    {   // MAPPINSTYLE <marker size 1..3> <arrows 0/1> then for each of the 16 pin kinds: <shown 0/1> <colour -1..6>
        float size = 1.f; int arrows = 1; int sh[kPinKinds], co[kPinKinds]; const char* q = line + 12; bool ok = std::sscanf(q, "%f %d%n", &size, &arrows, &sh[0]) >= 2;
        int used = 0; if (ok) { std::sscanf(q, "%f %d%n", &size, &arrows, &used); q += used; }
        for (int k = 0; ok && k < kPinKinds; ++k) { int u = 0; if (std::sscanf(q, "%d %d%n", &sh[k], &co[k], &u) < 2 || u <= 0 || co[k] < -1 || co[k] > 6) ok = false; else q += u; }
        if (!ok || !(size >= 0.5f && size <= 4.f)) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (MAPPINSTYLE <size> <arrows> 16 x <shown> <colour>)\n");
        else { g_pinSize.store(size); g_pinArrows.store(arrows != 0); for (int k = 0; k < kPinKinds; ++k) { g_kindShow[k].store(sh[k] != 0); g_kindColor[k].store(co[k]); } Log("pin look: size %.1f arrows %d", size, arrows); std::snprintf(answer, sizeof(answer), "OK MAPPINSTYLE\n"); }
    }
    else if (!std::strncmp(line, "MAPNAMES ", 9) && line[9] >= '0' && line[9] <= '2')
    {   // MAPNAMES 0/1/2: names of the pins on the big map: off, only next to the mouse pointer, always
        g_pinNameMode.store(line[9] - '0'); Log("pin names: mode %d", line[9] - '0'); std::snprintf(answer, sizeof(answer), "OK MAPNAMES %c\n", line[9]);
    }
    else if (!std::strncmp(line, "MAPPINS ", 8) || !std::strncmp(line, "MAPRADAR ", 9))
    {
        // parse into a local list first (sscanf as before: msvcrt's, so no large float parser is linked in), then take the lock only for the copy:
        // the render thread must never wait for the parsing. MAPPINS = the pins of the Drop Catalog, MAPRADAR = the radar's markers for the outline map
        const bool radar = line[3] == 'R';
        int n = 0; const char* p = line + (radar ? 9 : 8); n = static_cast<int>(std::strtol(p, const_cast<char**>(&p), 10));
        const int cap = radar ? 600 : kMaxPins;
        static Pin tmp[kMaxPins]; int count = 0;
        while (*p && count < cap && count < n)
        {
            while (*p == ' ' || *p == ';') ++p;
            float x = 0, z = 0; int k = 1; int used = 0;
            if (std::sscanf(p, "%f,%f,%d%n", &x, &z, &k, &used) < 3 || used <= 0 || !(x > -1e7f && x < 1e7f && z > -1e7f && z < 1e7f)) break;   // (mingw's sscanf also reads nan, inf and 1e39)
            p += used;
            tmp[count] = { x, z, k, {0} };
            if (*p == ',')
            {   // the name: printable ASCII up to the next ';', at most 39 characters; the engine's colour markup characters are dropped
                ++p; int len = 0;
                while (*p && *p != ';') { const char c = *p++; if (len < 39 && c >= 32 && c < 127 && c != '^' && c != '{' && c != '}') tmp[count].name[len++] = c; }
                tmp[count].name[len] = 0;
            }
            ++count;
        }
        AcquireSRWLockExclusive(&g_pinLock);
        if (radar) { std::memcpy(g_radarPins, tmp, sizeof(Pin) * count); g_radarCount = count; }
        else { std::memcpy(g_pins, tmp, sizeof(Pin) * count); g_pinCount = count; }
        ReleaseSRWLockExclusive(&g_pinLock);
        std::snprintf(answer, sizeof(answer), "OK %s %d\n", radar ? "MAPRADAR" : "MAPPINS", count);
    }
    else if (!std::strcmp(line, "MAPSTATS"))
    {
        char text[2400]; text[0] = 0;
        AcquireSRWLockShared(&g_statLock);
        std::snprintf(text, sizeof(text), "MAPSTATS watch=%d drawPins=%d drawCross=%d drawn=%llu maps=%d\n", g_renderSlot ? 1 : 0, g_drawPins.load() ? 1 : 0, g_drawCross.load() ? 1 : 0, g_drawn.load(), g_statCount);
        for (int i = 0; i < g_statCount; ++i)
        {
            char item[300];
            std::snprintf(item, sizeof(item), "MAP %p calls=%llu camera=%d viewport=%dx%d offset=(%g,%g) trans=(%g,%g) origin=(%g,%g) extent=(%g,%g)\n", g_stats[i].map, g_stats[i].calls, g_stats[i].camera, g_stats[i].vw, g_stats[i].vh,
                g_stats[i].offset[0], g_stats[i].offset[1], g_stats[i].trans[0], g_stats[i].trans[1], g_stats[i].origin[0], g_stats[i].origin[1], g_stats[i].extent[0], g_stats[i].extent[1]);
            if (std::strlen(text) + std::strlen(item) + 8 < sizeof(text)) std::strcat(text, item);
        }
        ReleaseSRWLockShared(&g_statLock);
        std::strcat(text, "END\n"); Reply(client, text); return;
    }
    else if (!std::strncmp(line, "HLSCAN ", 7)) { HlScan(client, line + 7); return; }
    else if (!std::strcmp(line, "HLDIFF")) { HlDiff(client); return; }
    else if (!std::strncmp(line, "PROBE ", 6))
    {
        const unsigned long long rva = std::strtoull(line + 6, nullptr, 16);
        if (rva == 0 || rva > 0x10000000ULL) std::snprintf(answer, sizeof(answer), "ERROR BAD_RVA\nEND\n");
        else { Probe(client, static_cast<uintptr_t>(rva)); return; }
    }
    else if (!std::strncmp(line, "FREEPLUGIN ", 11))
    {   // removes a plugin (.asi) that was loaded into the game: FreeLibrary once. Only plain *.asi names, never a path and never another kind of module.
        const char* name = line + 11; const size_t length = std::strlen(name);
        if (length < 5 || length > 120 || _stricmp(name + length - 4, ".asi") != 0 || std::strpbrk(name, "\\/:")) std::snprintf(answer, sizeof(answer), "ERROR BAD_NAME\n");
        else
        {
            HMODULE plugin = GetModuleHandleA(name);
            if (!plugin) std::snprintf(answer, sizeof(answer), "ERROR NOT_LOADED\n");
            else
            {
                Log("freeing plugin %s", name);
                FreeLibrary(plugin);   // the plugin's own DllMain(DETACH) runs here; whether it removes its hooks cleanly is up to the plugin
                if (GetModuleHandleA(name)) std::snprintf(answer, sizeof(answer), "OK FREEPLUGIN still-loaded\n");   // another reference keeps it (for example a plugin loader)
                else std::snprintf(answer, sizeof(answer), "OK FREEPLUGIN unloaded\n");
            }
        }
    }
    else if (!std::strncmp(line, "OUTLINE ", 8) && (line[8] == '1' || line[8] == '0' || line[8] == '?'))
    {   // OUTLINE ? | OUTLINE 0 | OUTLINE 1 [<categories 1 loot containers + 2 decoration>, default 3]
        char why[160] = "";
        int mask = 3; if (line[8] == '1' && line[9] == ' ') { const int m = std::atoi(line + 10); if (m >= 1 && m <= 3) mask = m; }
        if (line[8] == '?') std::snprintf(answer, sizeof(answer), "OK OUTLINE %d n=%d called=%d skipped=%d mask=%d\n", g_forceOn ? 1 : 0, g_forceCount, g_forceCalled, g_forceSkipped, g_outlineMask.load());
        else if (!OutlineSet(line[8] == '1', mask, why, sizeof(why))) std::snprintf(answer, sizeof(answer), "ERROR %s\n", why);
        else std::snprintf(answer, sizeof(answer), "OK OUTLINE %c n=%d called=%d skipped=%d mask=%d\n", line[8], g_forceCount, g_forceCalled, g_forceSkipped, g_outlineMask.load());
    }
    else if (!std::strncmp(line, "MAPALPHA ", 9))
    {
        // MAPALPHA ?  |  MAPALPHA <0.05..1.0> (minimap, through the HUD)  |  MAPALPHA big <0.05..1.0> (big map, through the map widget; needs MAPWATCH)
        const bool big = !std::strncmp(line + 9, "big ", 4);
        if (line[9] != '?' && big)
        {
            char* end = nullptr; const float value = std::strtof(line + 13, &end);
            if (end == line + 13 || !(value >= 0.05f && value <= 1.0f)) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (0.05 to 1.0)\n");
            else if (!g_renderSlot) std::snprintf(answer, sizeof(answer), "ERROR MAPWATCH_FIRST\n");
            else { g_bigAlpha.store(value); g_bigAlphaOn.store(true); Log("map opacity: big map %.3f", value); std::snprintf(answer, sizeof(answer), "OK MAPALPHA big=%.3f\n", value); }
        }
        else
        {
            int alive = 0; for (int i = 0; i < g_hudCount; ++i) if (HudLooksRight(g_hudAddr[i])) g_hudAddr[alive++] = g_hudAddr[i];
            g_hudCount = alive;
            if (g_hudCount == 0) FindHud();
            if (g_hudCount == 0) std::snprintf(answer, sizeof(answer), "ERROR NO_HUD (start or load a game first)\n");
            else if (line[9] == '?')
            {
                float cfg = 0, now = 0, marker = 0; ReadMem(reinterpret_cast<const void*>(g_hudAddr[0] + 0x67A4), &cfg, 4); ReadMem(reinterpret_cast<const void*>(g_hudAddr[0] + 0x6780), &now, 4); ReadMem(reinterpret_cast<const void*>(g_hudAddr[0] + 0x67A8), &marker, 4);
                std::snprintf(answer, sizeof(answer), "OK MAPALPHA found=%d configured=%.3f inUse=%.3f marker=%.3f big=%d %.3f\n", g_hudCount, cfg, now, marker, g_bigAlphaOn.load() ? 1 : 0, g_bigAlpha.load());
            }
            else
            {
                char* end = nullptr; const float value = std::strtof(line + 9, &end);
                if (end == line + 9 || !(value >= 0.05f && value <= 1.0f)) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (0.05 to 1.0)\n");
                else
                {
                    int done = 0;
                    for (int i = 0; i < g_hudCount; ++i)
                    {
                        SIZE_T written = 0;
                        if (WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(g_hudAddr[i] + 0x67A4), &value, 4, &written) && written == 4)
                        {   // the value in use only while a floating mode (0.65 or less) is active; modes 1 and 2 keep 1.0
                            float now = 0; if (ReadMem(reinterpret_cast<const void*>(g_hudAddr[i] + 0x6780), &now, 4) && (now < 0.9999f || FloatNear(now, g_lastMapAlpha))) WriteProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(g_hudAddr[i] + 0x6780), &value, 4, &written);
                            ++done;
                        }
                    }
                    g_lastMapAlpha = value;
                    Log("map opacity: minimap %.3f on %d object(s)", value, done);
                    std::snprintf(answer, sizeof(answer), "OK MAPALPHA set=%.3f objects=%d\n", value, done);
                }
            }
        }
    }
    else if (!std::strncmp(line, "MINIMAP ", 8))
    {
        // MINIMAP ?  |  MINIMAP <key 0/1> <zoom factor 1.0..4.0> <window size factor 1.0..2.5> [mode 1/2]
        if (line[8] == '?') std::snprintf(answer, sizeof(answer), "OK MINIMAP key=%d zoom=%.2f size=%.2f mode=%d\n", g_miniKeyOn.load() ? 1 : 0, g_miniFactor.load(), g_miniSize.load(), g_miniMode.load());
        else
        {
            int key = 0, mode = 0; float factor = 0, size = 0; const int got = std::sscanf(line + 8, "%d %f %f %d", &key, &factor, &size, &mode);
            uintptr_t a1 = 0, a2 = 0;
            if (got < 3 || (key != 0 && key != 1) || !(factor >= 1.0f && factor <= 4.0f) || !(size >= 1.0f && size <= 2.5f)) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (key 0 or 1, zoom 1.0 to 4.0, size 1.0 to 2.5)\n");
            else if (key == 1 && !g_renderSlot) std::snprintf(answer, sizeof(answer), "ERROR MAPWATCH_FIRST\n");
            else if (key == 1 && size > 1.001f && !MiniWidgetCodeOk(&a1, &a2)) std::snprintf(answer, sizeof(answer), "ERROR BUILD_DIFFERS (the widget functions are not where this build has them)\n");
            else
            {
                g_miniFactor.store(factor); g_miniSize.store(size); g_miniKeyOn.store(key == 1);
                if (key == 0) g_miniMode.store(1); else if (got == 4 && (mode == 1 || mode == 2)) g_miniMode.store(mode);
                Log("minimap: key %d zoom %.2f size %.2f mode %d", key, factor, size, g_miniMode.load());
                std::snprintf(answer, sizeof(answer), "OK MINIMAP key=%d zoom=%.2f size=%.2f mode=%d\n", key, factor, size, g_miniMode.load());
            }
        }
    }
    else if (!std::strncmp(line, "NAVPROBE ", 9))
    {   // NAVPROBE <world x> <world z>: reads the walkability grid around the player into Z:\tmp\gdc-navprobe.txt (research, changes nothing)
        float x = 0, z = 0;
        if (std::sscanf(line + 9, "%f %f", &x, &z) != 2 || !(x > -1e7f && x < 1e7f && z > -1e7f && z < 1e7f)) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (NAVPROBE <x> <z>)\n");
        else NavProbe(x, z, answer, sizeof(answer));
    }
    else if (!std::strncmp(line, "FOGPROBE ", 9))
    {   // FOGPROBE <world x> <world z>: reads the fog of war of the player's region into Z:\tmp\gdc-fogprobe.txt (research, changes nothing)
        float x = 0, z = 0;
        if (std::sscanf(line + 9, "%f %f", &x, &z) != 2 || !(x > -1e7f && x < 1e7f && z > -1e7f && z < 1e7f)) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (FOGPROBE <x> <z>)\n");
        else FogProbe(x, z, answer, sizeof(answer));
    }
    else if (!std::strncmp(line, "MAPFOG ", 7) && (line[7] == '0' || line[7] == '1'))
    {   // MAPFOG 0/1: the outline map leaves out the parts of the map that are still in fog of war (default 1)
        g_fogHide.store(line[7] == '1'); g_navLast = 0; Log("outline map: fog of war %s", line[7] == '1' ? "hides unexplored parts" : "ignored");
        std::snprintf(answer, sizeof(answer), "OK MAPFOG %c\n", line[7]);
    }
    else if (!std::strncmp(line, "MAPLOOK ", 8))
    {   // MAPLOOK <line width 1..3> <glow 0/1> <colour preset 0..5>: how the outline map's lines look
        int w = 1, g = 0, c = 0;
        if (std::sscanf(line + 8, "%d %d %d", &w, &g, &c) != 3 || w < 1 || w > 3 || c < 0 || c > 5) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (MAPLOOK <1..3> <0|1> <0..5>)\n");
        else { g_outWidth.store(w); g_outGlow.store(g != 0); g_outColor.store(c); Log("outline map: look width %d glow %d colour %d", w, g, c); std::snprintf(answer, sizeof(answer), "OK MAPLOOK %d %d %d\n", w, g, c); }
    }
    else if (!std::strncmp(line, "MAPFORGET", 9))
    {   // MAPFORGET: forget the remembered outline (meshes of unloaded levels and the explored cells), e.g. after switching to another character
        NavForget(); Log("outline map: remembered outline forgotten"); std::snprintf(answer, sizeof(answer), "OK MAPFORGET\n");
    }
    else if (!std::strncmp(line, "MAPOBSCOL ", 10))
    {   // MAPOBSCOL <decorations> <breakables and containers> <scripted objects> <set pieces>: colour preset 0 ice blue, 1 white, 2 gold, 3 green, 4 red, 5 violet, 6 orange for each obstacle kind
        int c[4] = {0, 0, 0, 0};
        if (std::sscanf(line + 10, "%d %d %d %d", &c[0], &c[1], &c[2], &c[3]) != 4 || c[0] < 0 || c[1] < 0 || c[2] < 0 || c[3] < 0 || c[0] > 6 || c[1] > 6 || c[2] > 6 || c[3] > 6) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (MAPOBSCOL <0..6> x 4)\n");
        else { for (int i = 0; i < 4; ++i) g_obsColor[i].store(c[i]); Log("outline map: obstacle colours %d %d %d %d", c[0], c[1], c[2], c[3]); std::snprintf(answer, sizeof(answer), "OK MAPOBSCOL %d %d %d %d\n", c[0], c[1], c[2], c[3]); }
    }
    else if (!std::strncmp(line, "MAPFULL ", 8) && (line[8] == '0' || line[8] == '1'))
    {   // MAPFULL 0/1: the outline map fills the whole screen (1) or only a circle of the chosen radius (0, default, faster)
        g_outFull.store(line[8] == '1'); Log("outline map: %s", line[8] == '1' ? "whole screen" : "circle");
        std::snprintf(answer, sizeof(answer), "OK MAPFULL %c\n", line[8]);
    }
    else if (!std::strncmp(line, "MAPOUT ", 7))
    {   // MAPOUT <enabled 0/1> <opacity 0.1..1> <pixels per world unit 1..20> <radius 20..150> [<player world x> <player world z>]: the outline map as third mode of the N key
        int enabled = 0; float alpha = 0, scale = 0, radius = 0, px = 0, pz = 0;
        const int got = std::sscanf(line + 7, "%d %f %f %f %f %f", &enabled, &alpha, &scale, &radius, &px, &pz);
        if (got < 4 || (enabled != 0 && enabled != 1) || !(alpha >= 0.1f && alpha <= 1.0f) || !(scale >= 1.0f && scale <= 20.0f) || !(radius >= 20.0f && radius <= 150.0f) || (got >= 6 && !(px > -1e7f && px < 1e7f && pz > -1e7f && pz < 1e7f)))
            std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (MAPOUT 0/1 opacity 0.1-1 scale 1-20 radius 20-150 [x z])\n");
        else
        {
            g_outAlpha.store(alpha); g_outScale.store(scale); g_outRadius.store(radius); g_outlineEnabled.store(enabled == 1);
            if (enabled == 0 && g_miniMode.load() == 3) g_miniMode.store(1);
            const char* calib = (got == 6 && enabled == 1) ? NavCalibrate(px, pz) : (g_posOffset >= 0 ? nullptr : "no position given");
            Log("outline map: enabled %d opacity %.2f scale %.1f radius %.0f calibration: %s", enabled, alpha, scale, radius, calib ? calib : "ok");
            std::snprintf(answer, sizeof(answer), "OK MAPOUT enabled=%d position=%s\n", enabled, calib ? calib : "ok");
        }
    }
    else if (!std::strncmp(line, "NAVOBJ ", 7))
    {   // NAVOBJ <radius> <world x> <world z>: lists the objects around that point with their class and footprint into Z:\tmp\gdc-navobj.txt (research, changes nothing)
        float r = 0, x = 0, z = 0;
        if (std::sscanf(line + 7, "%f %f %f", &r, &x, &z) != 3 || !(r >= 1.f && r <= 200.f) || !(x > -1e7f && x < 1e7f && z > -1e7f && z < 1e7f)) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (NAVOBJ <radius 1-200> <x> <z>)\n");
        else NavObjects(r, x, z, answer, sizeof(answer));
    }
    else if (!std::strncmp(line, "MAPOBS ", 7))
    {   // MAPOBS <kinds: 1 decorations placed later + 2 breakables and containers + 4 doors + 8 scripted objects and blockers>: which obstacles the outline map draws as boxes
        const int m = std::atoi(line + 7);
        if (m < 0 || m > 31) std::snprintf(answer, sizeof(answer), "ERROR BAD_VALUE (MAPOBS 0-31: 1 decorations placed later, 2 breakables and containers, 8 scripted objects and blockers, 16 set piece areas)\n");
        else { g_obsMask.store(m); g_navLast = 0; Log("outline map: obstacle kinds %d", m); std::snprintf(answer, sizeof(answer), "OK MAPOBS %d\n", m); }
    }
    else if (!std::strncmp(line, "SPLIST ", 7))
    {   // SPLIST <radius> <world x> <world z>: set pieces around a point, one line each, then END
        float r = 0, x = 0, z = 0;
        if (std::sscanf(line + 7, "%f %f %f", &r, &x, &z) != 3 || !(r >= 5.f && r <= 400.f) || !(x > -1e7f && x < 1e7f && z > -1e7f && z < 1e7f)) { Reply(client, "ERROR BAD_VALUE (SPLIST <radius 5-400> <x> <z>)\nEND\n"); return; }
        NavSetPieceList(client, r, x, z); return;
    }
    else if (!std::strncmp(line, "SPSIZES", 7))
    {   // SPSIZES ALL | SPSIZES <size> <size> ...  (whole units): which set piece sizes the outline map draws
        const char* p = line + 7; while (*p == ' ') ++p;
        if (!std::strcmp(p, "ALL")) { g_spMode = 0; g_spSizeCount = 0; }
        else
        {
            g_spMode = 1; g_spSizeCount = 0;
            while (*p && g_spSizeCount < kMaxSp) { char* e = nullptr; const long v = std::strtol(p, &e, 10); if (e == p) break; g_spSizes[g_spSizeCount++] = static_cast<int>(v); p = e; while (*p == ' ') ++p; }
        }
        g_navLast = 0;
        std::snprintf(answer, sizeof(answer), "OK SPSIZES mode=%d sizes=%d\n", g_spMode, g_spSizeCount);
    }
    else if (!std::strcmp(line, "SHUTDOWN"))
    {
        { char d[8]; OutlineSet(false, 3, d, sizeof(d)); }
        // every switch must be put back before the module may go; a failure keeps it loaded (the others are already off, SHUTDOWN can be repeated)
        if (g_enabled && !SetPets(false)) { Reply(client, "ERROR PETS_RESTORE_FAILED (module stays loaded)\n"); return; }
        { char d[200]; if (SetRolls(false, d, sizeof(d))) { Reply(client, "ERROR ROLLS_RESTORE_FAILED (module stays loaded)\n"); return; } }
        if (WatchMap(0, 0, false)) { Reply(client, "ERROR MAPWATCH_RESTORE_FAILED (module stays loaded)\n"); return; }
        g_stop = true;
        std::snprintf(answer, sizeof(answer), "OK SHUTDOWN\n");
    }
    else std::snprintf(answer, sizeof(answer), "ERROR UNKNOWN_COMMAND\n");
    Reply(client, answer);
}

// Unload safety: after every hook is removed no thread can ENTER this module any more, but one may still be running inside it (a render pass in the map wrapper, a roll thunk,
// the pet check). FreeLibrary under such a thread would crash the game. True when no other thread has its instruction pointer inside this module or the trampoline block.
// (A thread that is deeper in a call that returns into the module later is covered by the wait before the check.)
static bool ModuleIdle()
{
    if (g_inflight.load(std::memory_order_acquire) != 0) return false;   // a thread is inside one of our hooks (possibly blocked in the game's code that returns here)
    const unsigned char* base = reinterpret_cast<const unsigned char*>(g_self);
    const auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base); const auto nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    const DWORD64 lo = reinterpret_cast<DWORD64>(base), hi = lo + nt->OptionalHeader.SizeOfImage;
    const DWORD64 tlo = reinterpret_cast<DWORD64>(g_trampolines), thi = tlo + 4096;
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) return false;
    THREADENTRY32 te{}; te.dwSize = sizeof(te); bool idle = true;
    const DWORD pid = GetCurrentProcessId(), me = GetCurrentThreadId();
    for (BOOL ok = Thread32First(snap, &te); ok && idle; ok = Thread32Next(snap, &te))
    {
        if (te.th32OwnerProcessID != pid || te.th32ThreadID == me) continue;
        HANDLE t = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT, FALSE, te.th32ThreadID);
        if (!t) { idle = false; break; }
        if (SuspendThread(t) == (DWORD)-1) { CloseHandle(t); idle = false; break; }
        CONTEXT c{}; c.ContextFlags = CONTEXT_CONTROL;
        if (!GetThreadContext(t, &c)) idle = false;
        else if ((c.Rip >= lo && c.Rip < hi) || (g_trampolines && c.Rip >= tlo && c.Rip < thi)) idle = false;
        else
        {   // a thread inside a call that RETURNS into the module later (roll thunk, map wrapper): look for return addresses on the top of its stack
            DWORD64 words[256]; SIZE_T got = 0;
            SIZE_T want = sizeof(words); const SIZE_T toPage = 4096 - (static_cast<SIZE_T>(c.Rsp) & 4095);
            if (want > toPage) want = toPage;   // never cross a page end: a read over the end of the stack mapping would fail as a whole
            if (ReadProcessMemory(GetCurrentProcess(), reinterpret_cast<const void*>(c.Rsp), words, want, &got))
                for (SIZE_T k = 0; k < got / 8 && idle; ++k)
                    if ((words[k] >= lo && words[k] < hi) || (g_trampolines && words[k] >= tlo && words[k] < thi)) idle = false;
        }
        ResumeThread(t); CloseHandle(t);
    }
    CloseHandle(snap);
    return idle;
}
/// Waits (up to about 2.5 s) until the module can be unloaded without a game thread still inside it.
static bool WaitUntilUnloadable()
{
    Sleep(300);   // lets a render pass or a roll that started before the hooks were removed finish
    for (int i = 0; i < 55; ++i) { if (ModuleIdle()) return true; Sleep(40); }
    return false;
}

static DWORD WINAPI Server(LPVOID)
{
    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return 1;
    SOCKET listener = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    int yes = 1; setsockopt(listener, SOL_SOCKET, SO_REUSEADDR, reinterpret_cast<const char*>(&yes), sizeof(yes));
    sockaddr_in address{}; address.sin_family = AF_INET; address.sin_port = htons(kPort); address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    if (bind(listener, reinterpret_cast<sockaddr*>(&address), sizeof(address)) != 0 || listen(listener, 4) != 0)
    {   // typically a second copy of the module: the first one already owns the port. Nothing is hooked yet, so this copy can go instead of staying loaded without a server.
        Log("bind/listen failed: %d (port in use or a second load): unloading this copy", WSAGetLastError()); closesocket(listener); WSACleanup();
        FreeLibraryAndExitThread(g_self, 2);
        return 2;
    }
    Log("listening on 127.0.0.1:%d", kPort);
    for (;;)
    {
        if (g_stop)
        {
            if (WaitUntilUnloadable()) break;
            Log("a game thread is still inside the module: staying loaded, shutdown can be repeated");
            g_stop = false;   // keep serving instead of leaving a loaded module that no longer answers
        }
        HoverTick();
        fd_set set; FD_ZERO(&set); FD_SET(listener, &set);
        timeval timeout{0, 50000};
        if (select(0, &set, nullptr, nullptr, &timeout) <= 0) continue;
        SOCKET client = accept(listener, nullptr, nullptr);
        if (client == INVALID_SOCKET) continue;
        DWORD receiveTimeout = 2000; setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&receiveTimeout), sizeof(receiveTimeout));
        DWORD sendTimeout = 3000; setsockopt(client, SOL_SOCKET, SO_SNDTIMEO, reinterpret_cast<const char*>(&sendTimeout), sizeof(sendTimeout));   // a client that never reads (PROBE) cannot stall the single server thread for long
        static char buffer[262144]; int length = 0;
        const ULONGLONG deadline = GetTickCount64() + 4000;   // one slow sender cannot hold the server for longer than this
        while (length < static_cast<int>(sizeof(buffer)) - 1 && GetTickCount64() < deadline)
        {
            { const ULONGLONG left = deadline - GetTickCount64(); DWORD t = left < 2000 ? static_cast<DWORD>(left) + 1 : 2000; setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&t), sizeof(t)); }   // a client that trickles bytes cannot hold the server for longer than the deadline
            const int got = recv(client, buffer + length, static_cast<int>(sizeof(buffer)) - 1 - length, 0);
            if (got <= 0) break;
            length += got;
            if (std::memchr(buffer, '\n', length)) break;
        }
        if (length > 0)
        {
            buffer[length] = 0;
            for (char* p = buffer; *p; ++p) if (*p == '\r' || *p == '\n') { *p = 0; break; }
            Handle(client, buffer);
        }
        closesocket(client);
    }
    closesocket(listener); WSACleanup();
    if (g_trampolines) { VirtualFree(g_trampolines, 0, MEM_RELEASE); g_trampolines = nullptr; }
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
