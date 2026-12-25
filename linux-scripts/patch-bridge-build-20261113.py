#!/usr/bin/env python3
"""Rebuilds the Linux fork's GrimDawnBridge.dll (the one shipped as test19) from the official bridge of GDCompanion 2.3.94.

Input: GrimDawnBridge.dll from GDCompanion-v2.3.94-win-x64.zip,
  https://github.com/BunniBranch/GDCompanion/releases/tag/v2.3.94   (zip sha256 8cd74ccc89cbb068c4ee3539a6be848a22e151d5f1b8f1ddeb22b83c62ff9bac)
  sha256 of the DLL ebcc0f3d6b3db7c6a7faf035291c6286c0961e9ff8bdeff617e9ed1fb0485ead
Its source is src/GrimDawnBridge of this repository (unchanged from the tag v2.3.94) plus the changes listed in this script.

  python3 patch-bridge-build-20261113.py <input GrimDawnBridge.dll> [output]   (output default: GrimDawnBridge.patched.dll next to the input)
  python3 patch-bridge-build-20261113.py <input> <output> --core-only          only the build adaptation (no optional patches)

Every patch checks the bytes it replaces; if one differs the input is not the expected file and nothing is written.
Result: sha256 2caff3abcafdf0fa55500d8e4c9f813b45ca9a8268d4c4d42567275d022fd187 = the shipped test19 bridge (the official file knows the earlier game build 1.3.1.1; this script adapts it to 1.3.1.2, the build of 2026-11-13).
Parts: core (build identification, gameplay assists, mastery UI, minimap) = test1..test10; optional = test11 (resource-limit error), test12 (respec devotion above 100),
test17 and test19 (bookmarks in mod campaigns, two checks). The optional ones are the 14 bytes that used to live only in comments.
"""
import os, struct, sys, hashlib, sys
args = [a for a in sys.argv[1:] if not a.startswith("--")]
core_only = "--core-only" in sys.argv
if not args:
    sys.exit(__doc__)
src = args[0]
out = args[1] if len(args) > 1 else src.rsplit("/", 1)[0] + "/GrimDawnBridge.patched.dll" if "/" in src else "GrimDawnBridge.patched.dll"
d = bytearray(open(src, 'rb').read())
log = []
def need(condition, what):
    # an explicit check (an assert would vanish under python3 -O and the patch would be written onto bytes it never verified)
    if not condition: sys.exit('patch refused: the file does not have the expected bytes at ' + str(what) + ' (already patched, or another build)')
def p32(off, old, new):
    need(struct.unpack_from('<I', d, off)[0] == old, (hex(off), hex(old)))
    struct.pack_into('<I', d, off, new); log.append((off, '32', old, new))
def p64(off, old, new):
    need(struct.unpack_from('<Q', d, off)[0] == old, (hex(off), hex(old)))
    struct.pack_into('<Q', d, off, new); log.append((off, '64', old, new))
def pbytes(off, old, new):
    old, new = bytes(old), bytes(new)
    need(bytes(d[off:off + len(old)]) == old, (hex(off), old.hex()))
    d[off:off + len(new)] = new; log.append((off, 'b', old.hex(), new.hex()))
# build identification (timestamp + size)
for off in (0x13b56,0x140a8): p32(off,0x6AC7F680,0x6AF77535)
for off in (0x13b63,0x140b1): p32(off,0x482000,0x485000)
for off in (0x14690,0x149e9): p32(off,0x6AC7F5F7,0x6AF7742E)
for off,so in ((0x134aa,0x134b4),(0x13558,0x13566),(0x1483e,0x1484c),(0x14dae,0x14db8),(0x19d00,0x19d0a)):
    p32(off,0x6AC7F64B,0x6AF774A6); p32(so,0xAE6000,0xAE5000)
# gameplay assists
p32(0x13822,0x3CE800,0x3CDE70); p32(0x1382a,0x4B72C206,0xF6DAF8F3); p32(0x13859,0x4916B0,0x490DA0)
# mastery game UI
p32(0x13b73,0x18CB40,0x18CDB0); p64(0x13b79,0x41B5985FF44476FF,0x23DD0DE210043C23)
p32(0x13b94,0x27C720,0x27D360); p32(0x13c11,0x27C720,0x27D360); p64(0x13b9a,0xA045AC06411D9023,0x6273DDC9F0D7A75B)
p32(0x13bb1,0x21B1F0,0x21B470); p32(0x13c06,0x21B1F0,0x21B470); p64(0x13bb7,0xE2231407770620D2,0xD3A693817C11ACD2 if False else 0xD3A693817C11AC62)
for off,old,new in ((0x13bcf,0x31A5B0,0x31B668),(0x13bda,0x31D8E8,0x31E990),(0x13be5,0x315DC8,0x316E60),(0x13bf0,0x31BD48,0x31CDE8),(0x13bfb,0x31A220,0x31B2C0)): p32(off,old,new)
# minimap projection
p32(0x140bd,0x1769A0,0x176C10); p32(0x140f8,0x1769A0,0x176C10); p64(0x140c3,0xD5B40342BE9C44E8,0xE1F7913DBFDD2586)
p32(0x140da,0x175D00,0x175F70); p64(0x140e0,0x3320F5C2728F21E0,0x34500D8D8917A636)
p32(0x14103,0x3159E0,0x316A90)

if not core_only:
    # test11: switch off ERROR RESOURCE_CUSTOM_CAMPAIGN_REWARDS_UNVERIFIED (CharacterResource.h Capture, `cmp [rax+0x10],0 ; je skip`): 74 0C -> EB 0C (always skip the error return)
    pbytes(0xB48F, [0x74], [0xEB])
    # test12: Respec check 'devotionLimit > 100' (MasteryRespec.h): `cmp eax,0x64` imm8 64 -> FF (unsigned compare against 0xFFFFFFFF never fires); needed for GrindlessMax-like mods
    pbytes(0xB98B, [0x64], [0xFF])
    # test17: bookmarks in mod campaigns (PersistentBookmarks.h Capture, 'cmp [rax+0x10],0 ; jne CAMPAIGN_ONLY'): 0F 85 A6 03 00 00 -> 6x NOP
    pbytes(0xC096, [0x0F, 0x85, 0xA6, 0x03, 0x00, 0x00], [0x90] * 6)
    # test19: bookmarks, game mode check (mode != 0): 0F 85 BD 03 00 00 -> 6x NOP
    pbytes(0xC07F, [0x0F, 0x85, 0xBD, 0x03, 0x00, 0x00], [0x90] * 6)
tmp = out + '.new'
open(tmp, 'wb').write(d)
os.replace(tmp, out)   # whole file or nothing
print(len(log), 'patches written to', out, '; sha256', hashlib.sha256(d).hexdigest())
