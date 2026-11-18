import struct,hashlib
src='GDCompanion-Linux-2.3.94-test1/GrimDawnBridge.dll'
d=bytearray(open(src,'rb').read())
log=[]
def p32(off,old,new):
    assert struct.unpack_from('<I',d,off)[0]==old,(hex(off),hex(old))
    struct.pack_into('<I',d,off,new); log.append((off,'32',old,new))
def p64(off,old,new):
    assert struct.unpack_from('<Q',d,off)[0]==old,(hex(off),hex(old))
    struct.pack_into('<Q',d,off,new); log.append((off,'64',old,new))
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
open('GrimDawnBridge.patched.dll','wb').write(d)
print(len(log),'patches; sha256',hashlib.sha256(d).hexdigest())

# --- optional, test11: switch off ERROR RESOURCE_CUSTOM_CAMPAIGN_REWARDS_UNVERIFIED (CharacterResource.h Capture, `cmp [rax+0x10],0 ; je skip`) ---
# file offset 0xB48F: 74 0C -> EB 0C (always skip the error return). Not applied above; see README of test11.
# --- optional, test12: Respec check 'devotionLimit > 100' (MasteryRespec.h): file offset 0xB98B, `cmp eax,0x64` imm8 64 -> FF (unsigned compare against 0xFFFFFFFF never fires); needed for GrindlessMax (limit 136) ---
# --- optional, test17: bookmarks in mod campaigns (PersistentBookmarks.h Capture, 'cmp [rax+0x10],0 ; jne CAMPAIGN_ONLY'): file offset 0xC096, 6 bytes 0F 85 A6 03 00 00 -> 90 x6 ---
# --- optional, test19: bookmarks, game mode check (mode != 0): file offset 0xC07F, 6 bytes 0F 85 BD 03 00 00 -> 90 x6 ---
