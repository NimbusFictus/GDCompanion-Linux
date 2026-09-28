#!/usr/bin/env python3
"""
patch-pe-imports.py — Rewrite api-ms-win-crt-*.dll import names to ucrtbase.dll
in a PE32+ DLL so Wine can load it without API set resolution.

Usage: python3 patch-pe-imports.py <dll_path>
"""

import struct
import sys
import os

# Mapping: api-ms-win-crt-* stub → ucrtbase.dll
API_SET_REMAP = {}
for name in [
    "api-ms-win-crt-runtime-l1-1-0.dll",
    "api-ms-win-crt-stdio-l1-1-0.dll",
    "api-ms-win-crt-string-l1-1-0.dll",
    "api-ms-win-crt-heap-l1-1-0.dll",
    "api-ms-win-crt-convert-l1-1-0.dll",
    "api-ms-win-crt-environment-l1-1-0.dll",
    "api-ms-win-crt-filesystem-l1-1-0.dll",
    "api-ms-win-crt-locale-l1-1-0.dll",
    "api-ms-win-crt-math-l1-1-0.dll",
    "api-ms-win-crt-private-l1-1-0.dll",
    "api-ms-win-crt-time-l1-1-0.dll",
    "api-ms-win-crt-utility-l1-1-0.dll",
]:
    API_SET_REMAP[name.encode("ascii")] = b"ucrtbase.dll\x00"

# ucrtbase.dll is 13 bytes + null = 14 bytes
# api-ms-win-crt-*-l1-1-0.dll is ~33-36 bytes + null
# Since ucrtbase.dll is shorter, we can pad with nulls — the PE loader stops at the first null.

IMAGE_DOS_SIGNATURE = 0x5A4D
IMAGE_NT_SIGNATURE = 0x00004550
IMAGE_DIRECTORY_ENTRY_IMPORT = 1


def patch_dll(path):
    with open(path, "rb") as f:
        data = bytearray(f.read())

    # Parse DOS header
    if struct.unpack_from("<H", data, 0)[0] != IMAGE_DOS_SIGNATURE:
        print(f"Error: {path} is not a valid PE file (bad DOS signature)")
        return False

    e_lfanew = struct.unpack_from("<I", data, 0x3C)[0]

    # Parse NT headers
    if struct.unpack_from("<I", data, e_lfanew)[0] != IMAGE_NT_SIGNATURE:
        print(f"Error: {path} has bad NT signature")
        return False

    # File header
    file_header_off = e_lfanew + 4
    number_of_sections = struct.unpack_from("<H", data, file_header_off + 2)[0]
    size_of_optional_header = struct.unpack_from("<H", data, file_header_off + 16)[0]

    # Optional header
    opt_off = file_header_off + 20
    magic = struct.unpack_from("<H", data, opt_off)[0]
    if magic != 0x20B:  # PE32+
        print(f"Error: {path} is not PE32+ (magic=0x{magic:X})")
        return False

    # Data directories start at opt_off + 112 for PE32+
    data_dir_off = opt_off + 112
    import_rva = struct.unpack_from("<I", data, data_dir_off + IMAGE_DIRECTORY_ENTRY_IMPORT * 8)[0]
    import_size = struct.unpack_from("<I", data, data_dir_off + IMAGE_DIRECTORY_ENTRY_IMPORT * 8 + 4)[0]

    if import_rva == 0 or import_size == 0:
        print("No import directory found — nothing to patch")
        return True

    # Section headers
    section_off = opt_off + size_of_optional_header
    sections = []
    for i in range(number_of_sections):
        off = section_off + i * 40
        va = struct.unpack_from("<I", data, off + 12)[0]
        raw_size = struct.unpack_from("<I", data, off + 16)[0]
        raw_ptr = struct.unpack_from("<I", data, off + 20)[0]
        sections.append((va, raw_size, raw_ptr))

    def rva_to_offset(rva):
        for va, raw_size, raw_ptr in sections:
            if va <= rva < va + raw_size:
                return raw_ptr + (rva - va)
        return None

    # Walk the import directory
    import_offset = rva_to_offset(import_rva)
    if import_offset is None:
        print(f"Error: could not resolve import directory RVA 0x{import_rva:X}")
        return False

    patched_count = 0
    i = 0
    while True:
        desc_off = import_offset + i * 20
        if desc_off + 20 > len(data):
            break

        original_first_thunk = struct.unpack_from("<I", data, desc_off)[0]
        name_rva = struct.unpack_from("<I", data, desc_off + 12)[0]
        first_thunk = struct.unpack_from("<I", data, desc_off + 16)[0]

        if name_rva == 0 and first_thunk == 0:
            break  # terminator

        # Resolve name RVA to file offset
        name_off = rva_to_offset(name_rva)
        if name_off is None:
            print(f"Warning: could not resolve import name RVA 0x{name_rva:X}")
            i += 1
            continue

        # Read the current DLL name (null-terminated ASCII)
        end = name_off
        while end < len(data) and data[end] != 0:
            end += 1
        current_name = bytes(data[name_off:end])

        # Check if it needs remapping
        if current_name in API_SET_REMAP:
            new_name = API_SET_REMAP[current_name]
            # Write the new name, padded with nulls to original length
            old_len = end - name_off
            for j in range(old_len):
                if j < len(new_name):
                    data[name_off + j] = new_name[j]
                else:
                    data[name_off + j] = 0
            print(f"  Patched: {current_name.decode('ascii')} → ucrtbase.dll")
            patched_count += 1

        i += 1

    if patched_count == 0:
        print("No api-ms-win-crt-* imports found — DLL is already clean")
        return True

    # Write the patched DLL
    with open(path, "wb") as f:
        f.write(data)

    print(f"Patched {patched_count} import(s) in {path}")
    return True


if __name__ == "__main__":
    if len(sys.argv) != 2:
        print(f"Usage: {sys.argv[0]} <dll_path>")
        sys.exit(1)

    path = sys.argv[1]
    if not os.path.isfile(path):
        print(f"Error: {path} not found")
        sys.exit(1)

    print(f"Patching {path}...")
    if patch_dll(path):
        print("Done!")
    else:
        sys.exit(1)