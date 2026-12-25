#!/usr/bin/env python3
"""Unpacks the DLLs in SimHub's program folder from its installer, without running it.

    python3 -I extract-simhub.py SimHub.<version>.zip OUTPUT_DIR

They are only needed as references to compile the plugin. SimHub ships as an Inno Setup installer.
This reads the layout of Inno Setup 6.4.3, which SimHub 9.13.2 uses, and stops on anything else. Each
file is checked against the SHA-256 that the installer holds for it.
"""
import hashlib
import lzma
import pathlib
import re
import struct
import sys
import zipfile
import zlib

LOADER_MAGIC = b"rDlPtS\xcd\xe6\xd7\x7b\x0b\x2a"
SETUP_ID = b"Inno Setup Setup Data (6.4.3)"
LOCATION = struct.Struct("<IIIqqq32sqIIB")
CALL_OPTIMIZED, ENCRYPTED, COMPRESSED = 1 << 2, 1 << 3, 1 << 4
APP_DLL = re.compile(r"\{app\}\\([A-Za-z0-9_][A-Za-z0-9_.\-]*\.dll)", re.IGNORECASE)
STEP = 1 << 20


def check(ok, what):
    if not ok:
        sys.exit("extract-simhub: " + what)


def read_block(data, pos):
    """A header block: CRC, stored size, compressed flag, then 4 KB pieces with a CRC each."""
    crc, size, compressed = struct.unpack_from("<IIB", data, pos)
    check(zlib.crc32(data[pos + 4:pos + 9]) == crc and compressed == 1, "unexpected header block")
    pos += 9
    end = pos + size
    raw = bytearray()
    while pos < end:
        crc, = struct.unpack_from("<I", data, pos)
        piece = data[pos + 4:min(pos + 4 + 4096, end)]
        check(zlib.crc32(piece) == crc, "damaged header block")
        raw += piece
        pos += 4 + len(piece)
    props, dict_size = struct.unpack_from("<BI", raw)
    lzma1 = {"id": lzma.FILTER_LZMA1, "dict_size": dict_size,
             "lc": props % 9, "lp": props // 9 % 5, "pb": props // 45}
    return lzma.LZMADecompressor(lzma.FORMAT_RAW, filters=[lzma1]).decompress(bytes(raw[5:])), end


def app_dlls(entries, locations):
    """Yields (name, location index) of every DLL that goes straight into SimHub's program folder.

    Other entries, such as old files to delete, also name DLLs but have no location in this place."""
    for m in re.finditer(re.escape("{app}\\".encode("utf-16le")), entries):
        pos = m.start() - 4
        length, = struct.unpack_from("<I", entries, pos)
        name = APP_DLL.fullmatch(entries[pos + 4:pos + 4 + length].decode("utf-16le", "replace")) if length < 1024 else None
        if not name:
            continue
        pos += 4 + length
        for _ in range(8):  # font name, assembly name, components, tasks, languages, checks
            length, = struct.unpack_from("<I", entries, pos)
            if length > 65536:
                break
            pos += 4 + length
        else:
            # Lowest Windows version (6.1), highest Windows version, location.
            _, lowest, _, index = struct.unpack_from("<II12sI", entries, pos)
            if lowest == 0x06010000 and index < locations:
                yield name.group(1), index


def undo_call_optimization(buf):
    """Inno Setup makes CALL and JMP targets absolute, per 64 KB, because that compresses better."""
    for base in range(0, len(buf), 0x10000):
        end = min(base + 0x10000, len(buf)) - 4
        i = base
        while i < end:
            if buf[i] not in (0xE8, 0xE9):
                i += 1
                continue
            i += 1
            if buf[i + 3] in (0x00, 0xFF):
                rel = (int.from_bytes(buf[i:i + 3], "little") - (i + 4)) & 0xFFFFFF
                if rel & 0x800000:
                    buf[i + 3] ^= 0xFF
                buf[i:i + 3] = rel.to_bytes(3, "little")
            i += 4


def main(archive, out_dir):
    with zipfile.ZipFile(archive) as z:
        exes = [n for n in z.namelist() if n.lower().endswith(".exe")]
        check(len(exes) == 1, "expected one installer in the zip")
        data = z.read(exes[0])

    loader = data.find(LOADER_MAGIC)
    check(loader >= 0, "not an Inno Setup installer")
    header_pos, data_pos = struct.unpack_from("<II", data, loader + 32)
    check(data[header_pos:header_pos + 64].rstrip(b"\0") == SETUP_ID, "not made with Inno Setup 6.4.3")
    entries, pos = read_block(data, header_pos + 64)
    locations, _ = read_block(data, pos)
    check(len(locations) % LOCATION.size == 0, "unexpected file table")

    wanted = {}
    for name, index in app_dlls(entries, len(locations) // LOCATION.size):
        loc = LOCATION.unpack_from(locations, index * LOCATION.size)
        check(loc[0] == loc[1] == 0 and loc[10] & COMPRESSED and not loc[10] & ENCRYPTED, "unsupported file " + name)
        wanted.setdefault(loc[2], []).append((loc[3], loc[4], loc[6], loc[10], name))
    check(wanted, "no DLLs found")

    out = pathlib.Path(out_dir)
    out.mkdir(parents=True)
    count = 0
    for chunk, files in wanted.items():
        src = data_pos + chunk
        check(data[src:src + 4] == b"zlb\x1a", "unexpected data chunk")
        bits = data[src + 4]  # LZMA2 dictionary size
        lzma2 = {"id": lzma.FILTER_LZMA2, "dict_size": (2 | bits & 1) << (bits // 2 + 11)}
        stream = lzma.LZMADecompressor(lzma.FORMAT_RAW, filters=[lzma2])
        src += 5
        buf, buf_pos = bytearray(), 0  # buf holds the unpacked data from buf_pos on
        for start, size, digest, flags, name in sorted(files):
            while buf_pos + len(buf) < start + size:
                check(not stream.eof and src < len(data), "data ends early")
                if buf_pos + len(buf) <= start:
                    buf_pos += len(buf)
                    buf.clear()
                buf += stream.decompress(data[src:src + STEP])
                src += STEP
            del buf[:max(0, start - buf_pos)]
            buf_pos = max(buf_pos, start)
            content = buf[start - buf_pos:start - buf_pos + size]
            if flags & CALL_OPTIMIZED:
                undo_call_optimization(content)
            check(hashlib.sha256(content).digest() == digest, "SHA-256 mismatch in " + name)
            (out / name).write_bytes(content)
            count += 1
    print(f"Unpacked {count} DLLs, SHA-256 of each checked.")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
