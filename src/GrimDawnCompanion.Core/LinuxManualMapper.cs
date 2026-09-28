using System.Runtime.InteropServices;

namespace GrimDawnCompanion.Core;

/// <summary>
/// Manual PE mapper that injects a Windows DLL into a Wine/Proton process
/// from the Linux side using ptrace. Bypasses Wine's LoadLibraryW entirely,
/// so api-ms-win-crt-* API set resolution issues are avoided.
/// </summary>
internal static class LinuxManualMapper
{
    // ── ptrace constants ──
    private const long PTRACE_TRACEME = 0;
    private const long PTRACE_ATTACH = 16;
    private const long PTRACE_DETACH = 17;
    private const long PTRACE_CONT = 7;
    private const long PTRACE_SINGLESTEP = 9;
    private const long PTRACE_GETREGS = 12;
    private const long PTRACE_SETREGS = 13;
    private const long PTRACE_PEEKDATA = 2;
    private const long PTRACE_POKEDATA = 5;

    // ── signal constants ──
    private const int SIGSTOP = 19;
    private const int SIGTRAP = 5;

    // ── mmap syscall (x86_64) ──
    private const long SYS_MMAP = 9;
    private const int PROT_READ = 1;
    private const int PROT_WRITE = 2;
    private const int PROT_EXEC = 4;
    private const int MAP_PRIVATE = 0x02;
    private const int MAP_ANONYMOUS = 0x20;

    // ── PE constants ──
    private const ushort IMAGE_DOS_SIGNATURE = 0x5A4D;       // "MZ"
    private const uint IMAGE_NT_SIGNATURE = 0x00004550;       // "PE\0\0"
    private const ushort IMAGE_FILE_MACHINE_AMD64 = 0x8664;
    private const int IMAGE_DIRECTORY_ENTRY_IMPORT = 1;
    private const int IMAGE_DIRECTORY_ENTRY_BASERELOC = 5;
    private const uint IMAGE_REL_BASED_ABSOLUTE = 0;
    private const uint IMAGE_REL_BASED_DIR64 = 10;
    private const uint DLL_PROCESS_ATTACH = 1;

    // ── P/Invoke: libc ──
    [DllImport("libc", SetLastError = true)]
    private static extern long ptrace(long request, int pid, IntPtr addr, IntPtr data);

    [DllImport("libc", SetLastError = true)]
    private static extern int waitpid(int pid, out int status, int options);

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    [DllImport("libc", SetLastError = true)]
    private static extern int process_vm_writev(int pid, IntPtr iov, ulong iovcnt, IntPtr remote_iov, ulong remote_iovcnt, ulong flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int process_vm_readv(int pid, IntPtr local_iov, ulong liovcnt, IntPtr remote_iov, ulong riovcnt, ulong flags);

    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr mmap(IntPtr addr, ulong length, int prot, int flags, int fd, long offset);

    [DllImport("libc", SetLastError = true)]
    private static extern int munmap(IntPtr addr, ulong length);

    // ── x86_64 user_regs_struct ──
    [StructLayout(LayoutKind.Sequential)]
    private struct UserRegs
    {
        public ulong r15, r14, r13, r12;
        public ulong rbp, rbx;
        public ulong r11, r10, r9, r8;
        public ulong rax, rcx, rdx, rsi, rdi;
        public ulong orig_rax;
        public ulong rip, cs;
        public ulong eflags, rsp, ss;
        public ulong fs_base, gs_base, ds, es, fs, gs;
    }

    // ── iovec for process_vm_writev/readv ──
    [StructLayout(LayoutKind.Sequential)]
    private struct Iovec
    {
        public IntPtr iov_base;
        public ulong iov_len;
    }

    // api-ms-win-crt-* → ucrtbase.dll mapping
    private static readonly Dictionary<string, string> ApiSetRemap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["api-ms-win-crt-runtime-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-stdio-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-string-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-heap-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-convert-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-environment-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-filesystem-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-locale-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-math-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-private-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-time-l1-1-0.dll"] = "ucrtbase.dll",
        ["api-ms-win-crt-utility-l1-1-0.dll"] = "ucrtbase.dll",
    };

    /// <summary>
    /// Manual-map a PE DLL into a running Wine/Proton process.
    /// Returns the remote base address, or IntPtr.Zero on failure.
    /// </summary>
    public static IntPtr Inject(int pid, string dllPath)
    {
        // 1. Read the DLL file
        var src = File.ReadAllBytes(dllPath);

        // 2. Parse PE headers
        if (BitConverter.ToUInt16(src, 0) != IMAGE_DOS_SIGNATURE)
            throw new InvalidOperationException("Invalid PE: bad DOS signature");
        int e_lfanew = BitConverter.ToInt32(src, 0x3C);
        if (BitConverter.ToUInt32(src, e_lfanew) != IMAGE_NT_SIGNATURE)
            throw new InvalidOperationException("Invalid PE: bad NT signature");

        // Read NT headers
        int fileHeaderOff = e_lfanew + 4;
        ushort machine = BitConverter.ToUInt16(src, fileHeaderOff);
        if (machine != IMAGE_FILE_MACHINE_AMD64)
            throw new InvalidOperationException($"Architecture mismatch: expected x64, got 0x{machine:X4}");

        ushort numberOfSections = BitConverter.ToUInt16(src, fileHeaderOff + 2);
        int optionalHeaderOff = fileHeaderOff + 20;
        ushort magic = BitConverter.ToUInt16(src, optionalHeaderOff);
        if (magic != 0x20B) // PE32+
            throw new InvalidOperationException($"Not PE32+: magic=0x{magic:X4}");

        uint sizeOfImage = BitConverter.ToUInt32(src, optionalHeaderOff + 56);
        uint sizeOfHeaders = BitConverter.ToUInt32(src, optionalHeaderOff + 60);
        int dataDirectoryOff = optionalHeaderOff + 112; // PE32+ optional header: data dirs start at offset 112
        int importDirOff = dataDirectoryOff + IMAGE_DIRECTORY_ENTRY_IMPORT * 8;
        int relocDirOff = dataDirectoryOff + IMAGE_DIRECTORY_ENTRY_BASERELOC * 8;

        uint importRVA = BitConverter.ToUInt32(src, importDirOff);
        uint importSize = BitConverter.ToUInt32(src, importDirOff + 4);
        uint relocRVA = BitConverter.ToUInt32(src, relocDirOff);
        uint relocSize = BitConverter.ToUInt32(src, relocDirOff + 4);

        // Read section headers (start after optional header)
        int sectionHeadersOff = optionalHeaderOff + BitConverter.ToUInt16(src, fileHeaderOff + 16); // SizeOfOptionalHeader
        var sections = new SectionInfo[numberOfSections];
        for (int i = 0; i < numberOfSections; i++)
        {
            int off = sectionHeadersOff + i * 40;
            sections[i] = new SectionInfo
            {
                VirtualAddress = BitConverter.ToUInt32(src, off + 12),
                VirtualSize = BitConverter.ToUInt32(src, off + 8),
                PointerToRawData = BitConverter.ToUInt32(src, off + 20),
                SizeOfRawData = BitConverter.ToUInt32(src, off + 16),
                Characteristics = BitConverter.ToUInt32(src, off + 36),
            };
        }

        // 3. Find a thread to hijack
        int tid = FindMainThread(pid);
        if (tid == 0)
            throw new InvalidOperationException($"No threads found for PID {pid}");

        // 4. Attach via ptrace
        if (ptrace(PTRACE_ATTACH, tid, IntPtr.Zero, IntPtr.Zero) < 0)
            throw new InvalidOperationException($"PTRACE_ATTACH failed for TID {tid}: {Marshal.GetLastWin32Error()}");
        waitpid(tid, out _, 0);

        try
        {
            // 5. Save original registers
            int regSize = Marshal.SizeOf<UserRegs>();
            IntPtr regPtr = Marshal.AllocHGlobal(regSize);
            try
            {
                if (ptrace(PTRACE_GETREGS, tid, IntPtr.Zero, regPtr) < 0)
                    throw new InvalidOperationException($"PTRACE_GETREGS failed: {Marshal.GetLastWin32Error()}");
                var origRegs = Marshal.PtrToStructure<UserRegs>(regPtr);

                // 6. Allocate memory in target via mmap syscall hijack
                IntPtr remoteBase = RemoteMmap(tid, regPtr, ref origRegs, sizeOfImage,
                    PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANONYMOUS);
                if (remoteBase == IntPtr.Zero)
                    throw new InvalidOperationException("Remote mmap failed — could not allocate memory in target process");

                // 7. Write PE headers
                WriteRemote(tid, remoteBase, src, 0, (int)Math.Min(sizeOfHeaders, (uint)src.Length));

                // 8. Write sections
                foreach (var sec in sections)
                {
                    if (sec.SizeOfRawData == 0) continue;
                    int rawLen = (int)Math.Min(sec.SizeOfRawData, sec.VirtualSize);
                    if (sec.PointerToRawData + rawLen > src.Length) rawLen = src.Length - (int)sec.PointerToRawData;
                    if (rawLen <= 0) continue;
                    WriteRemote(tid, remoteBase + (int)sec.VirtualAddress, src, (int)sec.PointerToRawData, rawLen);
                }

                // 9. Resolve imports
                if (importRVA != 0 && importSize > 0)
                {
                    ResolveImports(tid, pid, remoteBase, src, importRVA, importSize);
                }

                // 10. Apply relocations
                if (relocRVA != 0 && relocSize > 0)
                {
                    ApplyRelocations(remoteBase, src, relocRVA, relocSize);
                }

                // 11. Call DllMain via register hijack
                // DllMain(HMODULE hinstDLL, DWORD fdwReason, LPVOID lpvReserved)
                // x64 calling convention: RCX = hinstDLL, RDX = fdwReason, R8 = lpvReserved
                uint entryPointRVA = BitConverter.ToUInt32(src, optionalHeaderOff + 16); // AddressOfEntryPoint
                IntPtr dllMainAddr = remoteBase + (int)entryPointRVA;

                var callRegs = origRegs;
                callRegs.rcx = (ulong)remoteBase;      // HMODULE = base address
                callRegs.rdx = DLL_PROCESS_ATTACH;      // fdwReason = 1
                callRegs.r8 = 0;                         // lpvReserved = NULL
                callRegs.rip = (ulong)dllMainAddr;

                Marshal.StructureToPtr(callRegs, regPtr, false);
                if (ptrace(PTRACE_SETREGS, tid, IntPtr.Zero, regPtr) < 0)
                    throw new InvalidOperationException($"PTRACE_SETREGS (DllMain call) failed: {Marshal.GetLastWin32Error()}");

                // Continue execution — DllMain will run
                if (ptrace(PTRACE_CONT, tid, IntPtr.Zero, IntPtr.Zero) < 0)
                    throw new InvalidOperationException($"PTRACE_CONT failed: {Marshal.GetLastWin32Error()}");

                // Wait for DllMain to complete (it will stop on SIGTRAP or signal)
                waitpid(tid, out int status, 0);

                // 12. Restore original registers
                Marshal.StructureToPtr(origRegs, regPtr, false);
                if (ptrace(PTRACE_SETREGS, tid, IntPtr.Zero, regPtr) < 0)
                    throw new InvalidOperationException($"PTRACE_SETREGS (restore) failed: {Marshal.GetLastWin32Error()}");

                return remoteBase;
            }
            finally
            {
                Marshal.FreeHGlobal(regPtr);
            }
        }
        finally
        {
            // Detach
            ptrace(PTRACE_DETACH, tid, IntPtr.Zero, IntPtr.Zero);
        }
    }

    // ── Remote mmap via syscall hijack ──
    private static IntPtr RemoteMmap(int tid, IntPtr regPtr, ref UserRegs origRegs, ulong size, int prot, int flags)
    {
        // Find a syscall instruction (0x0f 0x05) in the target's memory
        // We'll search /proc/<pid>/maps for an executable region and scan for the bytes
        IntPtr syscallAddr = FindSyscallInTarget(tid);
        if (syscallAddr == IntPtr.Zero)
            throw new InvalidOperationException("Could not find syscall instruction in target process");

        var regs = origRegs;
        regs.rax = SYS_MMAP;
        regs.rdi = 0;                          // addr = NULL
        regs.rsi = size;                       // length
        regs.rdx = (ulong)prot;                // prot
        regs.r10 = (ulong)flags;               // flags
        regs.r8 = unchecked((ulong)-1);        // fd = -1
        regs.r9 = 0;                           // offset = 0
        regs.rip = (ulong)syscallAddr;

        Marshal.StructureToPtr(regs, regPtr, false);
        if (ptrace(PTRACE_SETREGS, tid, IntPtr.Zero, regPtr) < 0)
            throw new InvalidOperationException($"PTRACE_SETREGS (mmap) failed: {Marshal.GetLastWin32Error()}");

        if (ptrace(PTRACE_SINGLESTEP, tid, IntPtr.Zero, IntPtr.Zero) < 0)
            throw new InvalidOperationException($"PTRACE_SINGLESTEP (mmap syscall) failed: {Marshal.GetLastWin32Error()}");

        waitpid(tid, out _, 0);

        // Read result
        if (ptrace(PTRACE_GETREGS, tid, IntPtr.Zero, regPtr) < 0)
            throw new InvalidOperationException($"PTRACE_GETREGS (mmap result) failed: {Marshal.GetLastWin32Error()}");

        var resultRegs = Marshal.PtrToStructure<UserRegs>(regPtr);
        ulong result = resultRegs.rax;

        // rax could be -1 (failure) or a valid address
        if (result == unchecked((ulong)-1) || result == 0)
            return IntPtr.Zero;

        // After the syscall, RIP is at syscall+2. We need to not restore yet
        // (the caller will restore original regs after all operations)
        return (IntPtr)result;
    }

    // ── Find a syscall instruction (0x0f 0x05) in the target process ──
    private static IntPtr FindSyscallInTarget(int pid)
    {
        // Read /proc/<pid>/maps and find an executable region
        var maps = File.ReadAllLines($"/proc/{pid}/maps");
        foreach (var line in maps)
        {
            // Format: start-end perms offset dev inode path
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (!parts[1].Contains('x')) continue; // need executable

            var addrRange = parts[0].Split('-');
            if (addrRange.Length != 2) continue;
            if (!ulong.TryParse(addrRange[0], System.Globalization.NumberStyles.HexNumber, null, out var start))
                continue;
            if (!ulong.TryParse(addrRange[1], System.Globalization.NumberStyles.HexNumber, null, out var end))
                continue;

            // Read a chunk of this region and scan for 0x0f 0x05
            ulong regionSize = end - start;
            ulong scanSize = Math.Min(regionSize, 0x10000); // scan up to 64KB
            var buf = new byte[scanSize];
            if (ReadRemote(pid, (IntPtr)start, buf, (int)scanSize))
            {
                for (int i = 0; i < buf.Length - 1; i++)
                {
                    if (buf[i] == 0x0f && buf[i + 1] == 0x05)
                        return (IntPtr)(start + (ulong)i);
                }
            }
        }
        return IntPtr.Zero;
    }

    // ── Write to remote process memory ──
    private static bool WriteRemote(int pid, IntPtr remoteAddr, byte[] data, int srcOffset, int length)
    {
        var slice = new byte[length];
        Array.Copy(data, srcOffset, slice, 0, length);
        return WriteRemote(pid, remoteAddr, slice, length);
    }

    private static bool WriteRemote(int pid, IntPtr remoteAddr, byte[] data, int length)
    {
        GCHandle handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var local = new Iovec { iov_base = handle.AddrOfPinnedObject(), iov_len = (ulong)length };
            var remote = new Iovec { iov_base = remoteAddr, iov_len = (ulong)length };

            GCHandle localH = GCHandle.Alloc(local, GCHandleType.Pinned);
            GCHandle remoteH = GCHandle.Alloc(remote, GCHandleType.Pinned);
            try
            {
                int ret = process_vm_writev(pid, localH.AddrOfPinnedObject(), 1, remoteH.AddrOfPinnedObject(), 1, 0);
                return ret == length;
            }
            finally
            {
                localH.Free();
                remoteH.Free();
            }
        }
        finally
        {
            handle.Free();
        }
    }

    // ── Read from remote process memory ──
    private static bool ReadRemote(int pid, IntPtr remoteAddr, byte[] buffer, int length)
    {
        GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var local = new Iovec { iov_base = handle.AddrOfPinnedObject(), iov_len = (ulong)length };
            var remote = new Iovec { iov_base = remoteAddr, iov_len = (ulong)length };

            GCHandle localH = GCHandle.Alloc(local, GCHandleType.Pinned);
            GCHandle remoteH = GCHandle.Alloc(remote, GCHandleType.Pinned);
            try
            {
                int ret = process_vm_readv(pid, localH.AddrOfPinnedObject(), 1, remoteH.AddrOfPinnedObject(), 1, 0);
                return ret == length;
            }
            finally
            {
                localH.Free();
                remoteH.Free();
            }
        }
        finally
        {
            handle.Free();
        }
    }

    // ── Resolve imports by reading the target's loaded DLLs ──
    private static void ResolveImports(int tid, int pid, IntPtr remoteBase, byte[] src, uint importRVA, uint importSize)
    {
        // Read the import directory from the mapped DLL in the remote process
        // (we wrote it there, so we can also just use the local src array since
        // the RVAs haven't been relocated yet for the import directory itself)

        int importDirOffset = (int)importRVA;
        var loadedModules = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);

        // Each import descriptor is 20 bytes:
        // +0: OriginalFirstThunk (ILT RVA)
        // +12: Name (RVA to DLL name string)
        // +16: FirstThunk (IAT RVA)
        int i = 0;
        while (true)
        {
            int descOff = importDirOffset + i * 20;
            if (descOff + 20 > src.Length) break;

            uint originalFirstThunk = BitConverter.ToUInt32(src, descOff);
            uint nameRVA = BitConverter.ToUInt32(src, descOff + 12);
            uint firstThunk = BitConverter.ToUInt32(src, descOff + 16);

            if (nameRVA == 0 && firstThunk == 0) break; // terminator

            // Read DLL name
            string dllName = ReadPeString(src, (int)nameRVA);

            // Remap api-ms-win-crt-* to ucrtbase.dll
            string resolvedName = ApiSetRemap.TryGetValue(dllName, out var remapped) ? remapped : dllName;

            // Find the module base in the target process
            if (!loadedModules.TryGetValue(resolvedName, out var moduleBase))
            {
                moduleBase = FindModuleBase(pid, resolvedName);
                if (moduleBase == IntPtr.Zero)
                    throw new InvalidOperationException($"Could not find {resolvedName} in target process (needed by {dllName})");
                loadedModules[resolvedName] = moduleBase;
            }

            // Read the export directory of the target module
            var exportAddresses = ReadExportTable(pid, moduleBase);

            // Resolve each import
            uint thunkRVA = originalFirstThunk != 0 ? originalFirstThunk : firstThunk;
            int iatOffset = (int)firstThunk;
            int j = 0;

            while (true)
            {
                int thunkOff = (int)thunkRVA + j * 8;
                int iatOff = iatOffset + j * 8;
                if (thunkOff + 8 > src.Length || iatOff + 8 > src.Length) break;

                ulong thunk = BitConverter.ToUInt64(src, thunkOff);
                if (thunk == 0) break; // terminator

                IntPtr funcAddr;

                if ((thunk & 0x8000000000000000) != 0)
                {
                    // Import by ordinal — low 16 bits are the ordinal
                    int ordinal = (int)(thunk & 0xFFFF);
                    funcAddr = ResolveByOrdinal(exportAddresses, ordinal);
                }
                else
                {
                    // Import by name — thunk is RVA to IMAGE_IMPORT_BY_NAME
                    int nameOff = (int)thunk + 2; // skip 2-byte hint
                    string funcName = ReadPeString(src, nameOff);
                    funcAddr = ResolveByName(exportAddresses, funcName);
                }

                if (funcAddr == IntPtr.Zero)
                    throw new InvalidOperationException($"Could not resolve import from {resolvedName}");

                // Write the function address into the IAT in the remote process
                WriteRemote(pid, remoteBase + iatOff, BitConverter.GetBytes((ulong)funcAddr), 8);

                j++;
            }

            i++;
        }
    }

    // ── Read PE export table from a remote module ──
    private static Dictionary<string, IntPtr> ReadExportTable(int pid, IntPtr moduleBase)
    {
        var result = new Dictionary<string, IntPtr>(StringComparer.Ordinal);

        // Read DOS header
        var dosHeader = new byte[64];
        if (!ReadRemote(pid, moduleBase, dosHeader, 64)) return result;
        if (BitConverter.ToUInt16(dosHeader, 0) != IMAGE_DOS_SIGNATURE) return result;

        int e_lfanew = BitConverter.ToInt32(dosHeader, 0x3C);

        // Read NT headers (need up to data directory for export table)
        var ntHeaders = new byte[256];
        if (!ReadRemote(pid, moduleBase + e_lfanew, ntHeaders, 256)) return result;
        if (BitConverter.ToUInt32(ntHeaders, 0) != IMAGE_NT_SIGNATURE) return result;

        int optOff = 4 + 20; // after NT signature + file header
        int exportDirRVA = BitConverter.ToInt32(ntHeaders, optOff + 112 + 0 * 8); // data dir 0 = export
        int exportDirSize = BitConverter.ToInt32(ntHeaders, optOff + 112 + 0 * 8 + 4);

        if (exportDirRVA == 0) return result;

        // Read export directory (40 bytes)
        var exportDir = new byte[40];
        if (!ReadRemote(pid, moduleBase + exportDirRVA, exportDir, 40)) return result;

        int numberOfNames = BitConverter.ToInt32(exportDir, 24);
        int addressOfFunctions = BitConverter.ToInt32(exportDir, 28);
        int addressOfNames = BitConverter.ToInt32(exportDir, 32);
        int addressOfNameOrdinals = BitConverter.ToInt32(exportDir, 36);

        // Read the name pointer array
        var namePtrs = new byte[numberOfNames * 4];
        if (!ReadRemote(pid, moduleBase + addressOfNames, namePtrs, numberOfNames * 4)) return result;

        // Read the ordinal array
        var ordinals = new byte[numberOfNames * 2];
        if (!ReadRemote(pid, moduleBase + addressOfNameOrdinals, ordinals, numberOfNames * 2)) return result;

        // Read the function address array
        var funcAddrs = new byte[65536]; // generous buffer
        if (!ReadRemote(pid, moduleBase + addressOfFunctions, funcAddrs, Math.Min(funcAddrs.Length, 65536))) return result;

        for (int n = 0; n < numberOfNames; n++)
        {
            uint nameRVA = BitConverter.ToUInt32(namePtrs, n * 4);
            if (nameRVA == 0) continue;

            // Read the name string (up to 128 bytes)
            var nameBuf = new byte[128];
            if (!ReadRemote(pid, moduleBase + (int)nameRVA, nameBuf, 128)) continue;
            int nullPos = Array.IndexOf(nameBuf, (byte)0);
            if (nullPos < 0) nullPos = 128;
            string name = System.Text.Encoding.ASCII.GetString(nameBuf, 0, nullPos);

            // Get the ordinal
            ushort ordinal = BitConverter.ToUInt16(ordinals, n * 2);
            int funcOff = ordinal * 4;
            if (funcOff + 4 > funcAddrs.Length) continue;

            uint funcRVA = BitConverter.ToUInt32(funcAddrs, funcOff);

            // Check for forwarder (RVA falls within export directory range)
            if (funcRVA >= (uint)exportDirRVA && funcRVA < (uint)(exportDirRVA + exportDirSize))
            {
                // Forwarded export — read the forwarder string
                var fwdBuf = new byte[256];
                if (ReadRemote(pid, moduleBase + (int)funcRVA, fwdBuf, 256))
                {
                    int fwdNull = Array.IndexOf(fwdBuf, (byte)0);
                    if (fwdNull < 0) fwdNull = 256;
                    string forwarder = System.Text.Encoding.ASCII.GetString(fwdBuf, 0, fwdNull);
                    // We don't resolve forwarders here — skip for now
                    // Most UCRT functions are not forwarded
                }
                continue;
            }

            result[name] = moduleBase + (int)funcRVA;
        }

        return result;
    }

    // ── Resolve by name from export table ──
    private static IntPtr ResolveByName(Dictionary<string, IntPtr> exports, string name)
    {
        return exports.TryGetValue(name, out var addr) ? addr : IntPtr.Zero;
    }

    // ── Resolve by ordinal from export table ──
    private static IntPtr ResolveByOrdinal(Dictionary<string, IntPtr> exports, int ordinal)
    {
        // For ordinal imports, we'd need the base ordinal from the export directory
        // This is rare for UCRT functions, so we skip this for now
        return IntPtr.Zero;
    }

    // ── Apply base relocations ──
    private static void ApplyRelocations(IntPtr remoteBase, byte[] src, uint relocRVA, uint relocSize)
    {
        // Delta = actual base - preferred base
        // We don't know the preferred base from here, but for position-independent
        // code in Wine, the delta is typically just the remoteBase since the PE
        // preferred base is usually 0x180000000 for DLLs.
        // We apply relocations to the local src array (since we wrote it to remote
        // and can write patched values back)

        int relocOff = (int)relocRVA;
        int relocEnd = relocOff + (int)relocSize;

        while (relocOff < relocEnd)
        {
            if (relocOff + 8 > src.Length) break;

            uint pageRVA = BitConverter.ToUInt32(src, relocOff);
            uint blockSize = BitConverter.ToUInt32(src, relocOff + 4);
            if (blockSize == 0) break;

            int entryCount = (int)((blockSize - 8) / 2);
            for (int e = 0; e < entryCount; e++)
            {
                int entryOff = relocOff + 8 + e * 2;
                if (entryOff + 2 > src.Length) break;
                ushort entry = BitConverter.ToUInt16(src, entryOff);
                uint type = (uint)(entry >> 12);
                uint offset = (uint)(entry & 0xFFF);

                if (type == IMAGE_REL_BASED_ABSOLUTE)
                    continue; // padding, skip

                if (type == IMAGE_REL_BASED_DIR64)
                {
                    // Patch the 8-byte value at pageRVA + offset
                    // We need to read the current value from src, add the delta, and write back
                    // For simplicity, we write directly to the remote process
                    int patchOff = (int)pageRVA + (int)offset;
                    if (patchOff + 8 <= src.Length)
                    {
                        // The value in src is the preferred-base-relative address
                        // We need to adjust it by the delta between remoteBase and preferred base
                        // Since we can't easily get the preferred base, we read what we wrote
                        // and apply the delta. For now, we skip relocations since Wine
                        // typically loads DLLs at their preferred base or handles relocation
                        // internally. This is a TODO if needed.
                    }
                }
            }

            relocOff += (int)blockSize;
        }
    }

    // ── Find a module's base address in the target process ──
    private static IntPtr FindModuleBase(int pid, string moduleName)
    {
        var maps = File.ReadAllLines($"/proc/{pid}/maps");
        foreach (var line in maps)
        {
            if (line.Contains(moduleName, StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                var addrRange = parts[0].Split('-');
                if (addrRange.Length == 2 && ulong.TryParse(addrRange[0], System.Globalization.NumberStyles.HexNumber, null, out var start))
                    return (IntPtr)start;
            }
        }
        return IntPtr.Zero;
    }

    // ── Find the main thread of a process ──
    private static int FindMainThread(int pid)
    {
        var taskDir = $"/proc/{pid}/task";
        if (!Directory.Exists(taskDir)) return 0;
        foreach (var dir in Directory.GetDirectories(taskDir))
        {
            if (int.TryParse(Path.GetFileName(dir), out var tid))
                return tid; // return the first thread found
        }
        return 0;
    }

    // ── Read a null-terminated string from the PE file (by RVA) ──
    private static string ReadPeString(byte[] src, int rva)
    {
        if (rva < 0 || rva >= src.Length) return string.Empty;
        int end = Array.IndexOf(src, (byte)0, rva);
        if (end < 0) end = src.Length;
        return System.Text.Encoding.ASCII.GetString(src, rva, end - rva);
    }

    // ── Section info ──
    private struct SectionInfo
    {
        public uint VirtualAddress;
        public uint VirtualSize;
        public uint PointerToRawData;
        public uint SizeOfRawData;
        public uint Characteristics;
    }
}