"""Build the AXIS edition from the unmodified 76d47c7 Windows distribution."""
import hashlib
import importlib.util
import marshal
from pathlib import Path
import re
import struct
import sys
import types
import zlib

ROOT = Path(__file__).resolve().parent
SOURCE = ROOT / "USBPeripheralHub.exe"
VERSION = "845db6a4fb3334138a9483cb018acc8363a463691c411fb5b38695e4014de752"
COOKIE = struct.Struct("!8s4I64s")
ENTRY = struct.Struct("!4IBc")
STYLE = "app.ui.studio_theme"

# Several original widgets paint their own chrome or set local styles on refresh.
# Map those literal UI colors, preserving RGB choices and the keyboard canvas.
PALETTE = {
    "F9FAFA": "0B0C11 0F1117 10141D 11151E 141923 161B26 181B25",
    "E5E7E8": "1B2230 1E2638 202636 202737 182236 1D3557 1E2C47",
    "D0D3D5": "1B1E2A 232B3D 252C3D 283B5E 293349 2A3347 334155",
    "202224": "F1F5F9 F8FAFC E6EAF2 E2E8F0 CBD5E1",
    "5E6468": "64748B 696F86 8895B0 94A3B8 475569",
    "303439": "60A5FA 93C5FD 38BDF8 3B82F6 34D399 4ADE80 10B981 6EE7B7",
    "855613": "FBBF24 F59E0B FEF08A",
    "AE382D": "F87171 EF4444 FB7185 FCA5A5",
    "DDE9E4": "132824 17342E 1F473E",
    "F5E4E1": "3B1820",
}
COLORS = {old: "#" + new for new, group in PALETTE.items() for old in group.split()}


def recolor(name, code):
    def update(item):
        if isinstance(item, types.CodeType):
            return recolor(name, item)
        if isinstance(item, tuple) and code.co_name == "MetricCard":
            return tuple(map(update, item))
        if not isinstance(item, str) or "#" not in item:
            return item
        if name.endswith("per_key_widget") and ("paint" in code.co_name or ":" not in item):
            return item
        if name.endswith("tray_popup") and "paint" in code.co_name:
            return item
        if name.endswith("lighting_page") and ":" not in item:
            return item
        if name.endswith("traffic_page") and item in ("#38BDF8", "#34D399", "#A78BFA"):
            return {"#38BDF8": "#245991", "#34D399": "#167360", "#A78BFA": "#7656A6"}[item]
        return re.sub(r"#([0-9a-fA-F]{6})\b", lambda m: COLORS.get(m[1].upper(), m[0]), item)
    return code.replace(co_consts=tuple(map(update, code.co_consts)))


def modules(pyz):
    assert pyz[:8] == b"PYZ\0" + importlib.util.MAGIC_NUMBER
    offset, = struct.unpack_from("!I", pyz, 8)
    return {name: (kind, pyz[pos:pos+size])
            for name, (kind, pos, size) in marshal.loads(pyz[offset:])}


def new_pyz(pyz):
    source = (ROOT / "ui/studio_theme.py").read_text(encoding="utf8")
    qss = (ROOT / "ui/axis.qss").read_text(encoding="utf8")
    theme = compile(source.replace('"__AXIS_QSS__"', repr(qss)), "app/ui/studio_theme.py", "exec")
    archive = bytearray(pyz[:17])
    toc = []
    original = modules(pyz)
    assert STYLE in original
    for name, (kind, blob) in original.items():
        if name == STYLE:
            blob = zlib.compress(marshal.dumps(theme), 9)
        elif name.startswith("app.ui.") and name != "app.ui.theme":
            code = recolor(name, marshal.loads(zlib.decompress(blob)))
            blob = zlib.compress(marshal.dumps(code), 9)
        toc.append((name, (kind, len(archive), len(blob))))
        archive.extend(blob)
    struct.pack_into("!I", archive, 8, len(archive))
    archive.extend(marshal.dumps(toc))
    rewritten = modules(archive)
    assert original.keys() == rewritten.keys()
    for name, (_, blob) in rewritten.items():
        if not name.startswith("app.ui."):
            assert original[name][1] == blob
        else:
            assert isinstance(marshal.loads(zlib.decompress(blob)), types.CodeType)
    return archive


def locate(data):
    magic, size, offset, length, version, lib = COOKIE.unpack_from(data, -COOKIE.size)
    assert magic == b"MEI\x0c\x0b\x0a\x0b\x0e" and version == 312
    start = len(data) - size
    table = start + offset
    pos = table
    while pos < table + length:
        step, at, packed, unpacked, flag, kind = ENTRY.unpack_from(data, pos)
        if kind == b"z":
            # PYZ is the last member in the upstream CArchive.
            assert not flag and at + packed == offset and packed == unpacked
            return start + at, table, pos
        pos += step
    raise ValueError("Missing Python archive")


def build():
    if sys.version_info[:2] != (3, 12):
        raise SystemExit("Use CPython 3.12 to match the embedded runtime")
    import pefile
    data = SOURCE.read_bytes()
    if hashlib.sha256(data).hexdigest() != VERSION:
        raise SystemExit("Expected the original USBPeripheralHub.exe at commit 76d47c7")
    begin, table, entry = locate(data)
    archive = new_pyz(data[begin:table])
    delta = len(archive) - (table - begin)
    output = bytearray(data[:begin]) + archive + data[table:]
    struct.pack_into("!II", output, entry + delta + 8, len(archive), len(archive))
    size, offset = struct.unpack_from("!II", data, -COOKIE.size + 8)
    struct.pack_into("!II", output, -COOKIE.size + 8, size + delta, offset + delta)
    assert locate(output) == (begin, table + delta, entry + delta)
    pe = pefile.PE(data=bytes(output), fast_load=True)
    struct.pack_into("<I", output, pe.OPTIONAL_HEADER.get_field_absolute_offset("CheckSum"),
                     pe.generate_checksum())
    target = ROOT / "dist" / SOURCE.name
    target.parent.mkdir(exist_ok=True)
    target.write_bytes(output)
    print(target)


if __name__ == "__main__":
    build()
