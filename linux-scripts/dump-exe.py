#!/usr/bin/env python3
"""Dumps the running Grim Dawn.exe image from memory (Steam DRM is already decrypted there). Read-only.
Usage: start the game, load a character, then:  python3 dump-exe.py   -> writes ./GrimDawn-exe-memory.bin"""
import os, re, struct, sys

def find_pid():
    for p in os.listdir('/proc'):
        if p.isdigit():
            try:
                if open(f'/proc/{p}/comm').read().strip().startswith('Grim Dawn'):
                    return int(p)
            except OSError: pass
    sys.exit('Grim Dawn.exe is not running (no process whose name starts with "Grim Dawn").')

pid = find_pid()
maps = open(f'/proc/{pid}/maps').read().splitlines()
bases = []
for l in maps:
    m = re.match(r'([0-9a-f]+)-([0-9a-f]+) \S+ \S+ \S+ \S+\s*(.*)', l)
    if m and m.group(3).lower().endswith('grim dawn.exe'):
        bases.append(int(m.group(1), 16))
if not bases: sys.exit('No mapping of Grim Dawn.exe found in /proc/%d/maps' % pid)
base = min(bases)
mem = open(f'/proc/{pid}/mem', 'rb', 0)
mem.seek(base); head = mem.read(0x1000)
if head[:2] != b'MZ': sys.exit('No PE header at %#x' % base)
pe = struct.unpack_from('<I', head, 0x3c)[0]
ts = struct.unpack_from('<I', head, pe + 8)[0]; size = struct.unpack_from('<I', head, pe + 24 + 56)[0]
print(f'pid {pid} base {base:#x} timestamp {ts:#x} size {size:#x}')
out = bytearray()
for off in range(0, size, 0x1000):
    try:
        mem.seek(base + off); page = mem.read(0x1000)
        out += page if len(page) == 0x1000 else page.ljust(0x1000, b'\0')
    except OSError:
        out += b'\0' * 0x1000
open('GrimDawn-exe-memory.bin', 'wb').write(out)
print('wrote GrimDawn-exe-memory.bin', len(out), 'bytes')
