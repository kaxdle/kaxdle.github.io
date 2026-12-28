"""Puts the program into dist/SuaPDF-VERSION.zip, ready to be unpacked and started.

usage: package.py SuaPDF.exe pdfium.dll [OUT.zip]
"""
import os
import re
import struct
import sys
import zipfile

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")


def with_large_addresses(exe):
    """Lets the 32 bit program use 4 GB instead of 2 GB on 64 bit Windows, for very large files."""
    data = bytearray(exe)
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    assert data[pe:pe + 4] == b"PE\0\0"
    flags = struct.unpack_from("<H", data, pe + 22)[0]
    struct.pack_into("<H", data, pe + 22, flags | 0x20)
    return bytes(data)


def read(*path):
    with open(os.path.join(ROOT, *path), "rb") as f:
        return f.read()


def as_windows_text(data):
    """Notepad of early Windows 10 versions needs CR LF and a byte order mark."""
    return b"\xef\xbb\xbf" + data.decode("utf-8").replace("\r\n", "\n").replace("\n", "\r\n").encode("utf-8")


def main():
    exe, dll = sys.argv[1:3]
    version = re.search(r'AssemblyInformationalVersion\("([^"]+)"\)', read("src", "AssemblyInfo.cs").decode("utf-8")).group(1)
    out = sys.argv[3] if len(sys.argv) > 3 else os.path.join(ROOT, "dist", "SuaPDF-%s.zip" % version)
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    with open(exe, "rb") as f:
        exe = with_large_addresses(f.read())
    with open(dll, "rb") as f:
        dll = f.read()
    files = [
        ("SuaPDF/SuaPDF.exe", exe),
        ("SuaPDF/pdfium.dll", dll),
        ("SuaPDF/Huong dan.txt", as_windows_text(read("HUONG-DAN.txt"))),
        ("SuaPDF/licenses/PDFium.txt", as_windows_text(read("licenses", "PDFium.txt"))),
        ("SuaPDF/licenses/Adobe.txt", as_windows_text(read("licenses", "Adobe.txt"))),
    ]
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for name, data in files:
            i = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
            i.compress_type = zipfile.ZIP_DEFLATED
            i.create_system = 0
            z.writestr(i, data)
            print("%9d  %s" % (len(data), name))
    print("%9d  %s" % (os.path.getsize(out), os.path.normpath(out)))


if __name__ == "__main__":
    main()
