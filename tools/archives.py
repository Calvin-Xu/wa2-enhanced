#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# dependencies = []
# ///
"""Bounded KCAP and LAC readers."""
import struct
from media import safe_name


def lzss(data, size, initial_fill=0, history_reads=None):
    if size > 128 * 1024 * 1024:
        raise ValueError('Decoded sample exceeds safety cap')
    if initial_fill not in (0, 0x20):
        raise ValueError('Unmeasured LZSS history fill')
    ring, write, src, out = bytearray([initial_fill])*0xFEE+bytearray(18), 0xFEE, 0, bytearray()
    written = bytearray(4096) if history_reads is not None else None
    while len(out) < size:
        if src >= len(data):
            raise ValueError('Truncated controls')
        control = data[src]
        src += 1
        for bit in range(8):
            if len(out) == size:
                break
            if control & (1 << bit):
                if src >= len(data):
                    raise ValueError('Truncated literal')
                value = data[src]
                src += 1
                out.append(value)
                ring[write] = value
                if written is not None: written[write] = 1
                write = (write + 1) & 4095
            else:
                if src + 2 > len(data):
                    raise ValueError('Truncated match')
                lo, hi = data[src:src+2]
                src += 2
                read, count = lo | ((hi & 0xF0) << 4), (hi & 15) + 3
                if len(out) + count > size:
                    raise ValueError('Match overruns output')
                for _ in range(count):
                    if written is not None and not written[read]: history_reads.add(read)
                    value = ring[read]
                    read = (read + 1) & 4095
                    out.append(value)
                    ring[write] = value
                    if written is not None: written[write] = 1
                    write = (write + 1) & 4095
    if src != len(data):
        raise ValueError(f'Unconsumed compressed bytes: {len(data)-src}')
    return bytes(out)


def index(path):
    length, entries = path.stat().st_size, []
    with path.open('rb') as f:
        h = f.read(16)
        if h[:4] == b'KCAP':
            _, u1, u2, count = struct.unpack('<4sIII', h)
            kind, end = 'KCAP-16/44', 16 + count * 44
            if end > length:
                raise ValueError('Invalid KCAP count')
            for i in range(count):
                flag, name, u3, u4, offset, size = struct.unpack('<I24sIIII', f.read(44))
                entries.append(dict(index=i,path=safe_name(name),raw_name_hex=name.hex(),flag=flag,
                                    unknown28=u3,unknown32=u4,offset=offset,size=size))
        elif h[:4] == b'LAC\0':
            count = struct.unpack_from('<I', h, 4)[0]
            kind, end, u1, u2 = 'LAC-audio-8/40', 8 + count * 40, None, None
            if end > length:
                raise ValueError('Invalid audio LAC count')
            f.seek(8)
            for i in range(count):
                name, size, offset = struct.unpack('<32sII', f.read(40))
                decoded = bytes(x ^ 255 for x in name[:31].split(b'\0',1)[0])
                entries.append(dict(index=i,path=safe_name(decoded),raw_name_hex=name.hex(),flag=name[31],offset=offset,size=size))
        else:
            return None, []
    for e in entries:
        if e['offset'] != end or e['offset'] + e['size'] > length:
            raise ValueError(f'Noncontiguous/bad bounds {path}:{e["path"]}')
        if e['size'] and e['flag'] not in (0,1):
            raise ValueError('Unknown nonempty flag')
        end = e['offset'] + e['size']
    if end != length:
        raise ValueError(f'Trailing data in {path}')
    return dict(format=kind,count=count,header_unknown4=u1,header_unknown8=u2), entries


def read_entry(path, entry):
    if entry['size'] > 128 * 1024 * 1024:
        raise ValueError('Sample input exceeds safety cap')
    with path.open('rb') as f:
        f.seek(entry['offset'])
        b = f.read(entry['size'])
    if len(b) != entry['size']:
        raise EOFError(path)
    if not b or not entry['flag']:
        return b
    compressed, size = struct.unpack_from('<II', b)
    if compressed != len(b):
        raise ValueError('Compressed size header mismatch')
    return lzss(b[8:], size)
