// GDCompanionExt.dll - small extension module for the Linux fork of GDCompanion, loaded into Grim Dawn next to the official bridge.
// It does NOT use any C++ type of the game (no std::string, no exceptions across the boundary), so it can be built with MinGW.
//
// Pets invincible: the game asks Character::IsInvincible (virtual, slot found at run time) before it subtracts life. Player overrides it (that is what the
// official Gameplay Assists hook), Pet inherits the base one. When switched on, the entry of the Pet object table is replaced by a function that answers "yes";
// switched off, the original entry is put back. Nothing in the game code is changed, only one table entry.
//
// Control: TCP 127.0.0.1:27632, one text line per command:   PING | STATUS | PETS 1 | PETS 0 | PROBE <vtable rva hex> | SHUTDOWN
//   ROLLS 1 | ROLLS 0 | ROLLS ?   | ROLLSTATS   (Perfect Rolls, see below; ROLLSTATS counts the calls of each patched function)
//   MAPWATCH <table rva> <render rva> | MAPWATCH 0 | MAPSTATS | MAPDRAW <pins 0/1> <cross 0/1> | MAPPINS <n> x,z,k;x,z,k;...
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
static unsigned char* g_rollAddress[kRollCount];
static bool g_rollsOn = false;

// Every patched function jumps to a small trampoline (allocated within +-2 GB of Game.dll so a 5-byte jump reaches it), which loads the address of our counting thunk
// into rax and jumps there; the thunk counts the call and forwards to the game's own maximum function (same registers: this, one float).
using MaxFn = void(__fastcall*)(void*, float);
static MaxFn g_rollMax[kRollCount];
static std::atomic<unsigned long long> g_rollHits[kRollCount];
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
    g_rollHits[I].fetch_add(1, std::memory_order_relaxed);
    const unsigned slot = g_rollLogCount.fetch_add(1, std::memory_order_relaxed) % 24;
    RollEntry e{ I, amount, 0, 0, 0 };
    float before = 0; const bool had = FirstValue(self, I, &before);
    g_rollMax[I](self, amount);
    float after = 0; if (had && FirstValue(self, I, &after)) { e.before = before; e.after = after; e.has = 1; }
    g_rollLog[slot] = e;
}
static void* const kRollThunks[kRollCount] = { (void*)&RollThunk<0>, (void*)&RollThunk<1>, (void*)&RollThunk<2>, (void*)&RollThunk<3>, (void*)&RollThunk<4>,
                                               (void*)&RollThunk<5>, (void*)&RollThunk<6>, (void*)&RollThunk<7>, (void*)&RollThunk<8>, (void*)&RollThunk<9> };
static_assert(kRollCount == 10, "the thunk table has ten entries");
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

/// Returns an error text or nullptr.
static const char* SetRolls(bool on, char* detail, size_t detailSize)
{
    detail[0] = 0;
    if (on == g_rollsOn) return nullptr;
    if (!on)
    {
        for (int i = 0; i < kRollCount; ++i)
            if (g_rollAddress[i] && !WriteCode8(g_rollAddress[i], kRollTargets[i].expected)) { std::snprintf(detail, detailSize, "could not restore %s", kRollTargets[i].label); return "RESTORE_FAILED"; }
        g_rollsOn = false; Log("perfect rolls OFF");
        return nullptr;
    }
    HMODULE game = GetModuleHandleA("Game.dll");
    if (!game) return "Game.dll is not loaded";
    unsigned char* add[kRollCount]; unsigned char* max[kRollCount];
    for (int i = 0; i < kRollCount; ++i)
    {
        add[i] = reinterpret_cast<unsigned char*>(GetProcAddress(game, kRollTargets[i].addName));
        max[i] = reinterpret_cast<unsigned char*>(GetProcAddress(game, kRollTargets[i].maxName));
        if (!add[i] || !max[i]) { std::snprintf(detail, detailSize, "%s: export not found (%s)", kRollTargets[i].label, add[i] ? "max" : "add"); return "EXPORT_MISSING"; }
        if (std::memcmp(add[i], kRollTargets[i].expected, 8) != 0) { std::snprintf(detail, detailSize, "%s: the function bytes differ from the known game build", kRollTargets[i].label); return "BUILD_DIFFERS"; }
        const long long distance = max[i] - (add[i] + 5);
        if (distance > 0x7fffffffLL || distance < -0x7fffffffLL) { std::snprintf(detail, detailSize, "%s: target out of jump range", kRollTargets[i].label); return "OUT_OF_RANGE"; }
    }
    if (!g_trampolines) g_trampolines = AllocNear(game);
    if (!g_trampolines) return "NO_MEMORY_NEAR_GAME";
    for (int i = 0; i < kRollCount; ++i)
    {
        unsigned char* t = g_trampolines + 16 * i;
        t[0] = 0x48; t[1] = 0xB8; void* thunk = kRollThunks[i]; std::memcpy(t + 2, &thunk, 8); t[10] = 0xFF; t[11] = 0xE0;   // mov rax, thunk ; jmp rax
        g_rollMax[i] = reinterpret_cast<MaxFn>(max[i]);
        const long long reach = t - (add[i] + 5);
        if (reach > 0x7fffffffLL || reach < -0x7fffffffLL) { std::snprintf(detail, detailSize, "%s: trampoline out of jump range", kRollTargets[i].label); return "OUT_OF_RANGE"; }
    }
    FlushInstructionCache(GetCurrentProcess(), g_trampolines, 16 * kRollCount);
    for (int i = 0; i < kRollCount; ++i) g_rollHits[i] = 0;
    g_rollLogCount = 0;
    int done = 0;
    for (int i = 0; i < kRollCount; ++i)
    {
        unsigned char patch[8]; std::memcpy(patch, kRollTargets[i].expected, 8);
        patch[0] = 0xE9; const int rel = static_cast<int>((g_trampolines + 16 * i) - (add[i] + 5)); std::memcpy(patch + 1, &rel, 4);   // jmp rel32 to the trampoline + the 3 unchanged bytes
        if (!WriteCode8(add[i], patch))
        {
            for (int j = 0; j < done; ++j) WriteCode8(add[j], kRollTargets[j].expected);   // undo what was written
            std::snprintf(detail, detailSize, "%s: write failed", kRollTargets[i].label); return "PATCH_FAILED";
        }
        g_rollAddress[i] = add[i]; ++done;
    }
    g_rollsOn = true; Log("perfect rolls ON (%d functions)", done);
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
struct Pin { float x, z; int kind; };
static Pin g_pins[800];
static int g_pinCount = 0;
static SRWLOCK g_pinLock = SRWLOCK_INIT;
struct MapStat { void* map; unsigned long long calls; float offset[2]; float trans[2]; int vw, vh, camera; float origin[2], extent[2]; };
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
    if (stat)
    {
        stat->calls++;
        stat->offset[0] = offset ? offset[0] : 0; stat->offset[1] = offset ? offset[1] : 0;
        std::memcpy(&stat->trans[0], m + 0xAC4, 4); std::memcpy(&stat->trans[1], m + 0xAC8, 4);
        std::memcpy(&stat->vw, m + 0x1D0, 4); std::memcpy(&stat->vh, m + 0x1D4, 4); std::memcpy(&stat->camera, m + 0x170, 4);
        std::memcpy(&stat->origin[0], m + 0x198, 4); std::memcpy(&stat->origin[1], m + 0x1A0, 4);
        std::memcpy(&stat->extent[0], m + 0x1A8, 4); std::memcpy(&stat->extent[1], m + 0x1AC, 4);
    }
    ReleaseSRWLockExclusive(&g_statLock);
}

static void DrawMarker(void* canvas, float x, float y, int kind)
{
    static const float colors[][4] = { {1.f,.82f,.35f,1.f}, {.20f,.88f,.79f,1.f}, {.67f,.50f,1.f,1.f}, {.30f,.67f,1.f,1.f}, {1.f,.60f,.32f,1.f}, {.95f,.77f,.40f,1.f}, {.8f,.86f,.94f,1.f}, {1.f,.15f,.15f,1.f} };
    static const float outline[4] = { .03f, .067f, .114f, 1.f };
    const float outer[4] = { x - 5, y - 5, 10, 10 }, inner[4] = { x - 3, y - 3, 6, 6 };
    g_rect(canvas, outer, outline); g_rect(canvas, inner, colors[kind < 0 || kind > 7 ? 1 : kind]);
}

static void __fastcall MapRenderWrapper(void* map, void* canvas, const float* offset)
{
    g_renderOriginal(map, canvas, offset);   // the game's own drawing (and the official radar's hook behind it) first
    Record(map, offset);
    if (!g_project || !g_rect || !canvas || !(g_drawPins.load(std::memory_order_relaxed) || g_drawCross.load(std::memory_order_relaxed))) return;
    const unsigned char* m = static_cast<const unsigned char*>(map);
    int camera = 0, vw = 0, vh = 0;
    std::memcpy(&camera, m + 0x170, 4); std::memcpy(&vw, m + 0x1D0, 4); std::memcpy(&vh, m + 0x1D4, 4);
    if (camera != 1 || vw < 300 || vh < 200 || vw > 8000 || vh > 8000) return;   // the big map only (the minimap viewport is about 150 px)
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
    if (g_drawPins.load(std::memory_order_relaxed))
    {
        AcquireSRWLockShared(&g_pinLock);
        for (int i = 0; i < g_pinCount; ++i)
        {
            const float world[3] = { g_pins[i].x, 0.f, g_pins[i].z }; float p[2] = { 0, 0 };
            g_project(cameraObject, p, world, viewport);
            if (!(p[0] >= 0 && p[1] >= 0 && p[0] <= vw && p[1] <= vh)) continue;
            DrawMarker(canvas, p[0] + tx + ox, p[1] + ty + oy, g_pins[i].kind);
            g_drawn++;
        }
        ReleaseSRWLockShared(&g_pinLock);
    }
}

/// Finds the render entry (the slot holding exe+renderRva) in the first slots of the map table and replaces it with the wrapper. Returns an error text or nullptr.
static const char* WatchMap(uintptr_t tableRva, uintptr_t renderRva, bool on)
{
    HMODULE exe = GetModuleHandleA(nullptr);
    if (!on)
    {
        if (g_renderSlot && g_renderOriginal) { DWORD old = 0; if (VirtualProtect(g_renderSlot, 8, PAGE_READWRITE, &old)) { *reinterpret_cast<void* volatile*>(g_renderSlot) = reinterpret_cast<void*>(g_renderOriginal); DWORD ig = 0; VirtualProtect(g_renderSlot, 8, old, &ig); } }
        g_renderSlot = nullptr; g_drawPins = false; g_drawCross = false;
        return nullptr;
    }
    if (g_renderSlot) return nullptr;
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

static void Reply(SOCKET client, const char* text) { send(client, text, static_cast<int>(std::strlen(text)), 0); }

static void Handle(SOCKET client, char* line)
{
    char answer[400];
    if (!std::strcmp(line, "PING") || !std::strcmp(line, "STATUS"))
    {
        if (!g_ready) { g_ready = Init(); }
        if (g_ready) std::snprintf(answer, sizeof(answer), "PONG EXT 1 slot=%d pets=%d rolls=%d\n", g_slotIndex, g_enabled.load() ? 1 : 0, g_rollsOn ? 1 : 0);
        else std::snprintf(answer, sizeof(answer), "PONG EXT 0 %s\n", g_initError);
    }
    else if (!std::strcmp(line, "PETS 1") || !std::strcmp(line, "PETS 0"))
    {
        if (!g_ready) g_ready = Init();
        if (!g_ready) std::snprintf(answer, sizeof(answer), "ERROR %s\n", g_initError);
        else if (!SetPets(line[5] == '1')) std::snprintf(answer, sizeof(answer), "ERROR PATCH_FAILED\n");
        else std::snprintf(answer, sizeof(answer), "OK PETS %c\n", line[5]);
    }
    else if (!std::strcmp(line, "ROLLS 1") || !std::strcmp(line, "ROLLS 0"))
    {
        char detail[200]; const char* error = SetRolls(line[6] == '1', detail, sizeof(detail));
        if (error) std::snprintf(answer, sizeof(answer), "ERROR %s %s\n", error, detail);
        else std::snprintf(answer, sizeof(answer), "OK ROLLS %c n=%d\n", line[6], kRollCount);
    }
    else if (!std::strcmp(line, "ROLLSTATS"))
    {
        char text[4000]; std::snprintf(text, sizeof(text), "ROLLSTATS on=%d\n", g_rollsOn ? 1 : 0);
        for (int i = 0; i < kRollCount; ++i) { char item[160]; std::snprintf(item, sizeof(item), "%s %llu\n", kRollTargets[i].label, g_rollHits[i].load()); std::strcat(text, item); }
        const unsigned total = g_rollLogCount.load(); const unsigned shown = total < 24 ? total : 24;
        std::strcat(text, "LOG (oldest first: label, percent given, first value before -> after)\n");
        for (unsigned k = 0; k < shown; ++k)
        {
            const RollEntry& e = g_rollLog[(total - shown + k) % 24]; char item[200];
            if (e.has) std::snprintf(item, sizeof(item), "%s pct=%g %g -> %g\n", kRollTargets[e.target].label, e.amount, e.before, e.after);
            else std::snprintf(item, sizeof(item), "%s pct=%g\n", kRollTargets[e.target].label, e.amount);
            if (std::strlen(text) + std::strlen(item) + 8 < sizeof(text)) std::strcat(text, item);
        }
        std::strcat(text, "END\n"); Reply(client, text); return;
    }
    else if (!std::strcmp(line, "ROLLS ?")) std::snprintf(answer, sizeof(answer), "ROLLS %d n=%d\n", g_rollsOn ? 1 : 0, kRollCount);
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
    else if (!std::strncmp(line, "MAPPINS ", 8))
    {
        int n = 0; const char* p = line + 8; n = static_cast<int>(std::strtol(p, const_cast<char**>(&p), 10));
        AcquireSRWLockExclusive(&g_pinLock);
        g_pinCount = 0;
        while (*p && g_pinCount < 800 && g_pinCount < n)
        {
            while (*p == ' ' || *p == ';') ++p;
            float x = 0, z = 0; int k = 1; int used = 0;
            if (std::sscanf(p, "%f,%f,%d%n", &x, &z, &k, &used) < 3 || used <= 0) break;
            g_pins[g_pinCount++] = { x, z, k }; p += used;
        }
        ReleaseSRWLockExclusive(&g_pinLock);
        std::snprintf(answer, sizeof(answer), "OK MAPPINS %d\n", g_pinCount);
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
    else if (!std::strncmp(line, "PROBE ", 6))
    {
        const unsigned long long rva = std::strtoull(line + 6, nullptr, 16);
        if (rva == 0 || rva > 0x10000000ULL) std::snprintf(answer, sizeof(answer), "ERROR BAD_RVA\nEND\n");
        else { Probe(client, static_cast<uintptr_t>(rva)); return; }
    }
    else if (!std::strcmp(line, "SHUTDOWN"))
    {
        if (g_ready) SetPets(false);
        { char ignore[64]; SetRolls(false, ignore, sizeof(ignore)); }
        WatchMap(0, 0, false);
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
        static char buffer[65536]; int length = 0;
        while (length < static_cast<int>(sizeof(buffer)) - 1)
        {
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
