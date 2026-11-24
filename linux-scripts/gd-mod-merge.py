#!/usr/bin/env python3
"""gd-mod-merge.py - read, check and MERGE Grim Dawn mod databases (.arz). Target 1.14 of the GDCompanion Linux quest.

  gd-mod-merge.py info   X.arz                       list sections, record count, checksum status
  gd-mod-merge.py verify X.arz [SOURCE.arz ...]      re-read X, check the four Adler32 values, and (with sources) that every record
                                                     of X is byte-identical in content to the same record in a source
  gd-mod-merge.py merge  --name NAME --out DIR A.arz B.arz [C.arz ...] [--resources DIR ...] [--prefer first|last]
                                                     build DIR/NAME/database/NAME.arz = the UNION of all records; a record that
                                                     exists in several inputs is a CONFLICT: the tool stops and lists them unless
                                                     --prefer says which input wins (the game itself lets the LAST file win WHOLE,
                                                     there is no field merge). --resources copies resources/ of mod folders
                                                     (e.g. GrindlessMax/resources/Quests.arc) unchanged.

Format (.arz v3, checked byte for byte against GrindlessMax 1.4 and Pet Patch 2.0.11):
  header 24 B   u32 0x00030002, u32 record_table_off, u32 record_table_size, u32 record_count, u32 string_table_off, u32 string_table_size
  record data   from byte 24, one raw LZ4 block per record, contiguous; decompresses to a tag stream
                (u16 dtype, u16 count, u32 key string id, count x u32 value)   dtype 0 int32, 1 float, 2 string id, 3 bool
  record table  per record: u32 path string id, u32 type length, type bytes (ascii, usually empty), u32 data offset (after the header),
                u32 compressed size, u32 decompressed size, u64 file time
  string table  u32 count, then count x (u32 length, utf-8 bytes); every string once
  trailer 16 B  four Adler32 values: [whole file before the trailer, string table, record data, record table]
The writer is our own code written from that description (own LZ4 coder, no code taken from other tools).
Whether the GAME accepts a written archive can only be proven in the game; this tool proves structure, checksums and content.
"""
import argparse
import os
import shutil
import struct
import sys
import zlib

HEADER = 24
MAGIC = 0x00030002


# ---------------------------------------------------------------- LZ4 (raw block) -------------------------------------------------
def lz4_decompress(data, expected):
    out = bytearray()
    i, n = 0, len(data)
    while i < n:
        token = data[i]; i += 1
        lit = token >> 4
        if lit == 15:
            while True:
                b = data[i]; i += 1; lit += b
                if b != 255:
                    break
        out += data[i:i + lit]; i += lit
        if i >= n:
            break
        off = data[i] | (data[i + 1] << 8); i += 2
        if off == 0 or off > len(out):
            raise ValueError("bad LZ4 offset")
        ml = token & 15
        if ml == 15:
            while True:
                b = data[i]; i += 1; ml += b
                if b != 255:
                    break
        ml += 4
        s = len(out) - off
        for k in range(ml):
            out.append(out[s + k])
    if len(out) != expected:
        raise ValueError("LZ4 size %d, expected %d" % (len(out), expected))
    return bytes(out)


def _emit(out, src, anchor, ip, off, mlen):
    lit = ip - anchor
    tok = (min(lit, 15) << 4) | (min(mlen - 4, 15) if mlen else 0)
    out.append(tok)
    if lit >= 15:
        r = lit - 15
        while r >= 255:
            out.append(255); r -= 255
        out.append(r)
    out += src[anchor:ip]
    if mlen:
        out += struct.pack("<H", off)
        if mlen - 4 >= 15:
            r = mlen - 4 - 15
            while r >= 255:
                out.append(255); r -= 255
            out.append(r)


def lz4_compress(src):
    """Greedy LZ4 block coder. Valid per the LZ4 block rules: last match starts >= 12 B before the end, last 5 B are literals."""
    n = len(src)
    out = bytearray()
    anchor = ip = 0
    table = {}
    mflimit, mend = n - 12, n - 5
    while ip < mflimit:
        key = src[ip:ip + 4]
        ref = table.get(key)
        table[key] = ip
        if ref is not None and ip - ref < 65536:
            m = 4
            while ip + m < mend and src[ref + m] == src[ip + m]:
                m += 1
            _emit(out, src, anchor, ip, ip - ref, m)
            ip += m
            anchor = ip
        else:
            ip += 1
    _emit(out, src, anchor, n, 0, 0)          # final literals only
    return bytes(out)


# ---------------------------------------------------------------- ARZ reader / writer ---------------------------------------------
class Record:
    __slots__ = ("path", "rtype", "filetime", "tags")

    def __init__(self, path, rtype, filetime, tags):
        self.path, self.rtype, self.filetime, self.tags = path, rtype, filetime, tags   # tags: [(dtype, key, [values])]; dtype 2 values are str, others raw u32

    def content(self):
        return (self.path, self.rtype, self.tags)


def adlers(d, rt_start, rt_size, st_start, st_size):
    return [zlib.adler32(d[:-16]) & 0xffffffff, zlib.adler32(d[st_start:st_start + st_size]) & 0xffffffff,
            zlib.adler32(d[HEADER:rt_start]) & 0xffffffff, zlib.adler32(d[rt_start:rt_start + rt_size]) & 0xffffffff]


def read_arz(path):
    d = open(path, "rb").read()
    if len(d) < HEADER + 16:
        raise ValueError("file too small")
    magic, rt_start, rt_size, rt_count, st_start, st_size = struct.unpack_from("<6I", d, 0)
    if magic != MAGIC or st_start != rt_start + rt_size or st_start + st_size != len(d) - 16:
        raise ValueError("not an .arz v3 with the expected layout")
    strs, pos = [], st_start + 4
    (cnt,) = struct.unpack_from("<I", d, st_start)
    for _ in range(cnt):
        (ln,) = struct.unpack_from("<I", d, pos); pos += 4
        strs.append(d[pos:pos + ln].decode("utf-8")); pos += ln
    if pos != st_start + st_size:
        raise ValueError("string table size mismatch")
    recs, pos = [], rt_start
    for _ in range(rt_count):
        pid, tl = struct.unpack_from("<II", d, pos); pos += 8
        rtype = d[pos:pos + tl].decode("ascii"); pos += tl
        off, comp, decomp = struct.unpack_from("<III", d, pos); pos += 12
        (ft,) = struct.unpack_from("<Q", d, pos); pos += 8
        raw = lz4_decompress(d[HEADER + off:HEADER + off + comp], decomp)
        tags, p = [], 0
        while p < len(raw):
            dt, vc, kid = struct.unpack_from("<HHI", raw, p); p += 8
            vals = list(struct.unpack_from("<%dI" % vc, raw, p)); p += 4 * vc
            if dt == 2:
                vals = [strs[v] for v in vals]
            tags.append((dt, strs[kid], vals))
        recs.append(Record(strs[pid], rtype, ft, tags))
    if pos != rt_start + rt_size:
        raise ValueError("record table size mismatch")
    stored = list(struct.unpack_from("<4I", d, len(d) - 16))
    return recs, stored == adlers(d, rt_start, rt_size, st_start, st_size), len(strs)


def write_arz(recs, path):
    strs, idx = [], {}

    def sid(s):
        i = idx.get(s)
        if i is None:
            i = idx[s] = len(strs); strs.append(s)
        return i
    data, table = bytearray(), bytearray()
    for r in recs:
        pid = sid(r.path)
        raw = bytearray()
        for dt, key, vals in r.tags:
            raw += struct.pack("<HHI", dt, len(vals), sid(key))
            raw += struct.pack("<%dI" % len(vals), *([sid(v) for v in vals] if dt == 2 else vals))
        comp = lz4_compress(bytes(raw))
        tb = r.rtype.encode("ascii")
        table += struct.pack("<II", pid, len(tb)) + tb + struct.pack("<IIIQ", len(data), len(comp), len(raw), r.filetime)
        data += comp
    st = bytearray(struct.pack("<I", len(strs)))
    for s in strs:
        b = s.encode("utf-8"); st += struct.pack("<I", len(b)) + b
    rt_start = HEADER + len(data)
    body = struct.pack("<6I", MAGIC, rt_start, len(table), len(recs), rt_start + len(table), len(st)) + bytes(data) + bytes(table) + bytes(st)
    trailer = struct.pack("<4I", zlib.adler32(body) & 0xffffffff, zlib.adler32(bytes(st)) & 0xffffffff,
                          zlib.adler32(bytes(data)) & 0xffffffff, zlib.adler32(bytes(table)) & 0xffffffff)
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    final_path, path = path, path + ".part"   # written beside the target and renamed at the end: a crash leaves no half file under the real name
    try:
        with open(path, "wb") as f:
            f.write(body + trailer); f.flush(); os.fsync(f.fileno())
        os.replace(path, final_path)
    finally:
        if os.path.exists(path): os.remove(path)   # a failed write leaves no .part behind
    return len(body) + 16, len(strs)


# ---------------------------------------------------------------- commands ---------------------------------------------------------
def cmd_info(a):
    recs, ok, ns = read_arz(a.file)
    print("%s: %d records, %d strings, checksums %s, %d bytes" % (a.file, len(recs), ns, "OK" if ok else "MISMATCH", os.path.getsize(a.file)))
    top = {}
    for r in recs:
        k = "/".join(r.path.split("/")[1:3])
        top[k] = top.get(k, 0) + 1
    for k, v in sorted(top.items(), key=lambda x: -x[1])[:12]:
        print("  %4d %s" % (v, k))
    return 0 if ok else 1


def cmd_verify(a):
    recs, ok, ns = read_arz(a.file)
    print("%s: %d records, %d strings, checksums %s" % (a.file, len(recs), ns, "OK" if ok else "MISMATCH"))
    bad = 0 if ok else 1
    if a.sources:
        ref = {}
        for s in a.sources:
            for r in read_arz(s)[0]:
                ref[r.path] = r
        if getattr(a, "expected", None) is not None: ref = a.expected   # the merge says which record it kept (--prefer first keeps the first input's)
        miss = [r.path for r in recs if r.path not in ref]
        diff = [r.path for r in recs if r.path in ref and r.content() != ref[r.path].content()]
        ft = [r.path for r in recs if r.path in ref and r.filetime != ref[r.path].filetime]
        covered = len(set(r.path for r in recs) & set(ref))
        print("  against %d source(s): %d of %d source records present, %d not in any source, %d content differences, %d file-time differences"
              % (len(a.sources), covered, len(ref), len(miss), len(diff), len(ft)))
        bad += len(miss) + len(diff) + len(ft) + (0 if covered == len(ref) else 1)
    return 1 if bad else 0


def cmd_merge(a):
    seen, order, conflicts = {}, [], []
    for n, f in enumerate(a.inputs):
        recs, ok, _ = read_arz(f)
        if not ok:
            print("input %s has wrong checksums, refusing" % f); return 2
        for r in recs:
            if r.path in seen:
                conflicts.append((r.path, seen[r.path][0], n, seen[r.path][1].content() == r.content()))
                if a.prefer == "last":
                    seen[r.path] = (n, r)
                continue
            seen[r.path] = (n, r); order.append(r.path)
    real = [c for c in conflicts if not c[3]]
    print("inputs: %s" % ", ".join("%s (%d records)" % (os.path.basename(f), sum(1 for p, (n, _) in seen.items() if n == i)) for i, f in enumerate(a.inputs)))
    print("overlap: %d record(s) in several inputs, %d of them with different content" % (len(conflicts), len(real)))
    for p, x, y, same in conflicts[:30]:
        print("  %s  input %d vs %d  %s" % (p, x + 1, y + 1, "identical" if same else "DIFFERENT"))
    if real and not a.prefer:
        print("CONFLICT: stopping. Use --prefer first|last to decide (the game takes the last file whole, no field merge).")
        return 3
    recs = [seen[p][1] for p in order]
    outdir = os.path.join(a.out, a.name)
    arz = os.path.join(outdir, "database", a.name + ".arz")
    for f in a.inputs:
        if os.path.exists(arz) and os.path.samefile(f, arz):
            print("the output file is also an input (%s): choose another --out or --name, nothing was written" % f); return 2
    size, ns = write_arz(recs, arz)
    print("wrote %s: %d records, %d strings, %d bytes" % (arz, len(recs), ns, size))
    copied_now = set()
    for rd in a.resources or []:
        src = os.path.join(rd, "resources") if os.path.isdir(os.path.join(rd, "resources")) else rd
        for root, _, files in os.walk(src):
            for fn in files:
                rel = os.path.relpath(os.path.join(root, fn), src)
                dst = os.path.join(outdir, "resources", rel)
                if dst in copied_now:
                    print("resource %s exists already from an earlier input, kept the first" % rel); continue
                if os.path.exists(dst) and os.path.samefile(os.path.join(root, fn), dst):
                    print("resource %s is the output's own file, left as it is" % rel); continue   # --resources pointing at the output folder
                replaced = os.path.exists(dst)   # left over from an earlier run: replaced by the input's file. Files of earlier runs that no input has stay.
                os.makedirs(os.path.dirname(dst), exist_ok=True); shutil.copy2(os.path.join(root, fn), dst); copied_now.add(dst)
                print("resource %s: %s" % ("replaced" if replaced else "copied", rel))
    rc = cmd_verify(argparse.Namespace(file=arz, sources=a.inputs, expected={p: seen[p][1] for p in order}))
    return rc


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sp = ap.add_subparsers(dest="cmd", required=True)
    p = sp.add_parser("info"); p.add_argument("file"); p.set_defaults(fn=cmd_info)
    p = sp.add_parser("verify"); p.add_argument("file"); p.add_argument("sources", nargs="*"); p.set_defaults(fn=cmd_verify)
    p = sp.add_parser("merge"); p.add_argument("--name", required=True); p.add_argument("--out", required=True)
    p.add_argument("--prefer", choices=["first", "last"]); p.add_argument("--resources", action="append")
    p.add_argument("inputs", nargs="+"); p.set_defaults(fn=cmd_merge)
    a = ap.parse_args()
    sys.exit(a.fn(a))


if __name__ == "__main__":
    main()
