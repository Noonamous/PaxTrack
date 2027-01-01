"""Reads Mach-O files without Apple's tools, so a Windows or Linux build can be checked.

    python Mac/Tools/macho.py FILE [FILE ...]

Reports architecture, oldest supported macOS, linked libraries and run paths. It
also recomputes every page hash in the code signature: Apple silicon refuses to
run a file whose hashes do not match. This checks integrity only. It says nothing
about the identity of a signer, and it does not replace codesign or a real Mac.
"""
import hashlib, struct, sys

CPU = {0x0100000C: "arm64", 0x01000007: "x86_64"}
KIND = {2: "executable", 6: "library", 8: "bundle"}
LINKS = {0xC: "load", 0x80000018: "weak", 0x8000001F: "re-export", 0x80000023: "upward", 0x20: "lazy"}


def version(value):
    major, minor, patch = value >> 16, value >> 8 & 255, value & 255
    return f"{major}.{minor}" + (f".{patch}" if patch else "")


def slices(data):
    magic = struct.unpack(">I", data[:4])[0]
    if magic != 0xCAFEBABE:
        return [data]
    count = struct.unpack(">I", data[4:8])[0]
    found = []
    for index in range(count):
        _, _, offset, size, _ = struct.unpack(">5I", data[8 + 20 * index:28 + 20 * index])
        found.append(data[offset:offset + size])
    return found


def text(data, start, end):
    return data[start:end].split(b"\0", 1)[0].decode()


def signature(data, offset, size):
    """Returns (kind, identifier, pages) or raises ValueError when a hash differs."""
    blob = data[offset:offset + size]
    magic, _, count = struct.unpack(">3I", blob[:12])
    if magic != 0xFADE0CC0:
        raise ValueError("unknown signature container")
    entries = [struct.unpack(">2I", blob[12 + 8 * i:20 + 8 * i]) for i in range(count)]
    signed, name, checked = False, "", 0
    for slot, at in entries:
        kind, length = struct.unpack(">2I", blob[at:at + 8])
        if kind == 0xFADE0B01:
            signed = length > 8
        if kind != 0xFADE0C02:
            continue
        code = blob[at:at + length]
        _, _, _, flags, hashes, ident, special, pages, limit = struct.unpack(">9I", code[:36])
        width, algorithm, _, shift = struct.unpack(">4B", code[36:40])
        if algorithm not in (1, 2):
            raise ValueError(f"unexpected hash type {algorithm}")
        make = hashlib.sha1 if algorithm == 1 else hashlib.sha256
        name = text(code, ident, length)
        step = 1 << shift
        if limit > offset or pages != (limit + step - 1) // step:
            raise ValueError("signature does not cover the file")
        for page in range(pages):
            actual = make(data[page * step:min((page + 1) * step, limit)]).digest()[:width]
            if actual != code[hashes + page * width:hashes + (page + 1) * width]:
                raise ValueError(f"page {page} of {pages} does not match its signature")
        checked = max(checked, pages)
        adhoc = bool(flags & 2)
    if not checked:
        raise ValueError("no code directory")
    return ("ad hoc" if adhoc and not signed else "certificate"), name, checked


def read(data):
    results = []
    for part in slices(data):
        magic, cpu, _, kind, count = struct.unpack("<5I", part[:20])
        if magic != 0xFEEDFACF:
            raise ValueError("not a 64-bit Mach-O file")
        info = dict(arch=CPU.get(cpu, hex(cpu)), kind=KIND.get(kind, str(kind)), minimum=None, name=None,
                    links=[], paths=[], signed=None, identifier=None, pages=0)
        at = 32
        for _ in range(count):
            command, size = struct.unpack("<2I", part[at:at + 8])
            if command == 0x32:
                platform, low = struct.unpack("<2I", part[at + 8:at + 16])
                if platform == 1:
                    info["minimum"] = version(low)
            elif command == 0x24:
                info["minimum"] = version(struct.unpack("<I", part[at + 8:at + 12])[0])
            elif command == 0xD or command in LINKS:
                value = text(part, at + struct.unpack("<I", part[at + 8:at + 12])[0], at + size)
                if command == 0xD:
                    info["name"] = value
                else:
                    info["links"].append(value)
            elif command == 0x8000001C:
                info["paths"].append(text(part, at + struct.unpack("<I", part[at + 8:at + 12])[0], at + size))
            elif command == 0x1D:
                info["signed"], info["identifier"], info["pages"] = signature(part, *struct.unpack("<2I", part[at + 8:at + 16]))
            at += size
        results.append(info)
    return results


def describe(path):
    with open(path, "rb") as file:
        data = file.read()
    lines = []
    for info in read(data):
        sign = f"{info['signed']} signature, {info['pages']} pages match" if info["signed"] else "no signature"
        lines.append(f"{info['arch']:<7} {info['kind']:<10} macOS {info['minimum']}+   {sign}")
        lines += ["          " + link for link in info["links"]]
        lines += ["          run path " + value for value in info["paths"]]
    return lines


if __name__ == "__main__":
    for name in sys.argv[1:]:
        print(name)
        for line in describe(name):
            print("  " + line)
