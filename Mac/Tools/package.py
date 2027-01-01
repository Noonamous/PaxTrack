"""Builds PaxTrack.app and a zip archive for each Mac architecture.

    python3 Mac/Tools/package.py [osx-arm64] [osx-x64] [--no-build]

Runs on Windows, macOS and Linux with only the .NET 10 SDK and Python 3.9 or later.
Run Mac/Tools/build-native.sh first. Results go to Build/Mac/Packages. The app is
not signed with a Developer ID or notarized. Every check here reads files. None of
them runs the Mac app.
"""
import hashlib, json, os, plistlib, re, shutil, struct, subprocess, sys, zipfile, zlib
sys.dont_write_bytecode = True
from pathlib import Path
import macho

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "Build/Mac"
ARCH = {"osx-arm64": "arm64", "osx-x64": "x86_64"}
LABEL = {"osx-arm64": "macOS-arm64", "osx-x64": "macOS-x64"}
# Machine field of precompiled .NET code: the processor, combined with Apple's system mark.
MANAGED = {"osx-arm64": 0xAA64 ^ 0x4644, "osx-x64": 0x8664 ^ 0x4644}
MINIMUM = "12.0"  # What the code is built for. .NET 10 is supported on macOS 15 and later.
RELEASE = "alpha.1"
IDENTIFIER = "local.pax.paxtrack"  # Replace with one you own before Developer ID signing.
LIBRARIES = {"libAvaloniaNative.dylib", "libHarfBuzzSharp.dylib", "libSkiaSharp.dylib",
             "libPaxTrack.Mac.dylib", "libPaxTrack.Stretch.dylib"}
DATE = (2026, 12, 27, 0, 0, 0)


def need(condition, message):
    if not condition:
        raise SystemExit("Packaging stopped: " + message)


def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


# Icon -------------------------------------------------------------------------

def read_png(path):
    data = Path(path).read_bytes()
    at, packed = 8, b""
    while at < len(data):
        size, kind = struct.unpack(">I4s", data[at:at + 8])
        body = data[at + 8:at + 8 + size]
        if kind == b"IHDR":
            width, height, depth, colour, _, _, lace = struct.unpack(">IIBBBBB", body)
            need((depth, colour, lace) == (8, 6, 0), "the dove must be an 8-bit RGBA PNG")
        elif kind == b"IDAT":
            packed += body
        at += 12 + size
    raw, stride, rows, last = zlib.decompress(packed), width * 4, [], bytearray(width * 4)
    for y in range(height):
        mode, line = raw[y * (stride + 1)], bytearray(raw[y * (stride + 1) + 1:(y + 1) * (stride + 1)])
        for i in range(stride if mode else 0):
            left, up = line[i - 4] if i >= 4 else 0, last[i]
            if mode == 1: add = left
            elif mode == 2: add = up
            elif mode == 3: add = (left + up) >> 1
            else:
                corner = last[i - 4] if i >= 4 else 0
                guess = left + up - corner
                a, b, c = abs(guess - left), abs(guess - up), abs(guess - corner)
                add = left if a <= b and a <= c else up if b <= c else corner
            line[i] = line[i] + add & 255
        rows.append(line)
        last = line
    return width, height, rows


def write_png(size, pixels):
    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))
    raw = b"".join(b"\0" + pixels[y * size * 4:(y + 1) * size * 4] for y in range(size))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def icon():
    """The supplied dove, unaltered, on the desk's dark background in the usual Mac shape."""
    width, height, dove = read_png(ROOT / "Source/Brand/Dove.png")
    size, inset, radius, art = 1024, 100, 185, 560
    plate = (0x1B, 0x1D, 0x21)
    canvas = bytearray(size * size * 4)
    edge, start = size - inset, (size - art) // 2
    for y in range(inset, edge):
        for x in range(inset, edge):
            dx = max(inset + radius - x - .5, x + .5 - (edge - radius), 0)
            dy = max(inset + radius - y - .5, y + .5 - (edge - radius), 0)
            cover = min(max(radius + .5 - (dx * dx + dy * dy) ** .5, 0), 1) if dx and dy else 1
            colour = plate
            if start <= x < start + art and start <= y < start + art:
                # Average the source pixels under this one.
                x0, x1 = (x - start) * width // art, max((x - start + 1) * width // art, (x - start) * width // art + 1)
                y0, y1 = (y - start) * height // art, max((y - start + 1) * height // art, (y - start) * height // art + 1)
                total = [0, 0, 0, 0]
                for row in dove[y0:y1]:
                    for i in range(x0 * 4, x1 * 4, 4):
                        alpha = row[i + 3]
                        total[0] += row[i] * alpha; total[1] += row[i + 1] * alpha
                        total[2] += row[i + 2] * alpha; total[3] += alpha
                share = total[3] / (255 * (x1 - x0) * (y1 - y0))
                if share:
                    colour = tuple(round(total[k] / total[3] * share + plate[k] * (1 - share)) for k in range(3))
            canvas[(y * size + x) * 4:(y * size + x) * 4 + 4] = bytes((*colour, round(255 * cover)))
    images = {size: bytes(canvas)}
    while size > 32:
        last, half = images[size], size // 2
        small = bytearray(half * half * 4)
        for y in range(half):
            for x in range(half):
                at = [((2 * y + b) * size + 2 * x + a) * 4 for b in (0, 1) for a in (0, 1)]
                alpha = sum(last[i + 3] for i in at)
                pixel = [round(sum(last[i + k] * last[i + 3] for i in at) / alpha) if alpha else 0 for k in range(3)]
                small[(y * half + x) * 4:(y * half + x) * 4 + 4] = bytes((*pixel, round(alpha / 4)))
        size = half
        images[size] = bytes(small)
    png = {s: write_png(s, p) for s, p in images.items()}
    parts = [(b"ic11", 32), (b"ic12", 64), (b"ic07", 128), (b"ic13", 256),
             (b"ic08", 256), (b"ic14", 512), (b"ic09", 512), (b"ic10", 1024)]
    body = b"".join(tag + struct.pack(">I", len(png[s]) + 8) + png[s] for tag, s in parts)
    (OUT / "Icon.png").write_bytes(png[512])
    return b"icns" + struct.pack(">I", len(body) + 8) + body


# App --------------------------------------------------------------------------

def dotnet(*arguments):
    run = subprocess.run(["dotnet", *arguments, "--nologo"], cwd=ROOT, text=True, capture_output=True)
    if run.returncode:
        print(run.stdout[-4000:], run.stderr[-2000:], sep="\n")
    need(run.returncode == 0, "dotnet " + arguments[0] + " failed")
    warnings = sorted(set(re.findall(r"warning \w+", run.stdout)))
    need(not warnings, "unexpected build warnings: " + ", ".join(warnings))


def information(version):
    return plistlib.dumps({
        "CFBundleIdentifier": IDENTIFIER, "CFBundleName": "PaxTrack", "CFBundleDisplayName": "PaxTrack",
        "CFBundleExecutable": "PaxTrack", "CFBundleIconFile": "PaxTrack", "CFBundlePackageType": "APPL",
        "CFBundleShortVersionString": version, "CFBundleVersion": version,
        "CFBundleInfoDictionaryVersion": "6.0", "CFBundleDevelopmentRegion": "en",
        "CFBundleSupportedPlatforms": ["MacOSX"], "LSMinimumSystemVersion": MINIMUM,
        "LSApplicationCategoryType": "public.app-category.music", "NSPrincipalClass": "NSApplication",
        "NSHighResolutionCapable": True,
        # The desk must always get the chance to stop audio and save.
        "NSSupportsAutomaticTermination": False, "NSSupportsSuddenTermination": False,
        "NSHumanReadableCopyright": "Original code under the MIT License. See Guide and Licenses in the Help menu.",
    }, sort_keys=True)


def assemble(rid, version, icns, published):
    names = {p.name for p in published.iterdir()}
    need(names == LIBRARIES | {"PaxTrack"}, f"unexpected published files: {sorted(names ^ (LIBRARIES | {'PaxTrack'}))}")
    app = OUT / "Packages" / rid / "PaxTrack.app"
    if app.exists():
        shutil.rmtree(app)
    code, documents = app / "Contents/MacOS", app / "Contents/Resources/Documents"
    code.mkdir(parents=True)
    documents.mkdir(parents=True)
    for name in names:
        shutil.copyfile(published / name, code / name)
        os.chmod(code / name, 0o755)
    (app / "Contents/Info.plist").write_bytes(information(version))
    (app / "Contents/PkgInfo").write_bytes(b"APPL????")
    (app / "Contents/Resources/PaxTrack.icns").write_bytes(icns)
    papers = {"Guide.md": "Mac/README.md", "NOTICES.txt": "Mac/NOTICES.txt", "LICENSE.txt": "LICENSE",
              "Stage format.md": "Docs/Stage.md", "stage-v1.schema.json": "Docs/stage-v1.schema.json"}
    papers.update({f"Notices/{p.relative_to(ROOT / 'Mac/Notices').as_posix()}": p for p in (ROOT / "Mac/Notices").rglob("*.txt")})
    papers.update({f"Notices/Stretch/{n}": f"Notices/Stretch/{n}" for n in
                   ("Signalsmith-Linear-LICENSE.txt", "Signalsmith-Stretch-LICENSE.txt")})
    for name, source in papers.items():
        (documents / name).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / source, documents / name)
    return app


def bundled(path):
    """Files inside a .NET single-file executable, as {name: bytes}."""
    data = Path(path).read_bytes()
    mark = data.find(hashlib.sha256(b".net core bundle\n").digest())
    need(mark > 8, "the executable has no .NET bundle marker")
    at = struct.unpack("<q", data[mark - 8:mark])[0]
    need(0 < at < len(data), "the executable does not point to its .NET bundle")

    def text():
        nonlocal at
        size = shift = 0
        while True:
            byte = data[at]; at += 1
            size |= (byte & 127) << shift; shift += 7
            if byte < 128: break
        at += size
        return data[at - size:at].decode()

    major, _, count = struct.unpack("<IIi", data[at:at + 12]); at += 12
    need(major == 6, f"unexpected bundle version {major}")
    text(); at += 40
    files = {}
    for _ in range(count):
        offset, size, packed, _ = struct.unpack("<qqqB", data[at:at + 25]); at += 25
        need(packed == 0 and 0 < offset and offset + size <= len(data), "a bundled file lies outside the executable")
        files[text()] = data[offset:offset + size]
    return files


def machine(image):
    return struct.unpack("<H", image[struct.unpack("<I", image[60:64])[0] + 4:][:2])[0]


def launch(rid, code, version):
    """What the executable needs to start: the app, its runtime settings and .NET for this system."""
    files = bundled(code / "PaxTrack")
    config = json.loads(files["PaxTrack.runtimeconfig.json"])["runtimeOptions"]
    runtime = {f["name"]: f["version"] for f in config["includedFrameworks"]}
    need(runtime.get("Microsoft.NETCore.App"), "the .NET runtime is not included")
    need(json.loads(files["PaxTrack.deps.json"])["runtimeTarget"]["name"].endswith("/" + rid), "the runtime is for another system")
    for name in ("PaxTrack.dll", "Avalonia.Native.dll", "Avalonia.Skia.dll", "SkiaSharp.dll", "HarfBuzzSharp.dll"):
        need(name in files, name + " is not in the executable")
    need(machine(files["System.Private.CoreLib.dll"]) == MANAGED[rid], ".NET core library is for another system")
    built = ROOT / f"Mac/App/obj/Release/net10.0/{rid}/PaxTrack.dll"
    need(not built.is_file() or built.read_bytes() == files["PaxTrack.dll"], "the executable holds an older PaxTrack.dll")
    return f"{len(files)} files in the executable, .NET {runtime['Microsoft.NETCore.App']} for {rid} included"


def inspect(rid, app):
    """Structure, architecture, linkage and page hashes of all code in the app."""
    report, arch = [], ARCH[rid]
    code = app / "Contents/MacOS"
    for path in sorted(code.iterdir()):
        found = [i for i in macho.read(path.read_bytes()) if i["arch"] == arch]
        need(len(found) == 1, f"{path.name} has no {arch} code")
        info = found[0]
        need(info["kind"] == ("executable" if path.name == "PaxTrack" else "library"), f"{path.name} is a {info['kind']}")
        need(tuple(map(int, info["minimum"].split("."))) <= tuple(map(int, MINIMUM.split("."))), f"{path.name} needs macOS {info['minimum']}")
        need(info["signed"] or arch == "x86_64", f"{path.name} is unsigned, which Apple silicon refuses")
        odd = [x for x in info["links"] if not x.startswith(("/usr/lib/", "/System/Library/Frameworks/"))]
        need(not odd, f"{path.name} depends on {odd}")
        sign = f"{info['signed']}, {info['pages']} pages match" if info["signed"] else "none"
        report.append(f"{path.name:<28}{arch:<8}macOS {info['minimum']}+   signature {sign}   {digest(path)}")
    plist = plistlib.loads((app / "Contents/Info.plist").read_bytes())
    need((code / plist["CFBundleExecutable"]).is_file(), "the bundle names a missing executable")
    need(plist["LSMinimumSystemVersion"] == MINIMUM and plist["CFBundleIdentifier"] == IDENTIFIER, "Info.plist is incomplete")
    icon_data = (app / "Contents/Resources" / (plist["CFBundleIconFile"] + ".icns")).read_bytes()
    need(icon_data[:4] == b"icns" and struct.unpack(">I", icon_data[4:8])[0] == len(icon_data), "the icon is damaged")
    report.append(launch(rid, code, plist["CFBundleShortVersionString"]))
    return report


def archive(rid, version, app):
    folder = f"PaxTrack-{version}-{RELEASE}-{LABEL[rid]}"
    target = OUT / "Packages" / (folder + ".zip")
    files = {f"{folder}/{p.relative_to(app.parent).as_posix()}": p for p in app.rglob("*") if p.is_file()}
    files[f"{folder}/START HERE.txt"] = ROOT / "Mac/START HERE.txt"
    files[f"{folder}/RELEASE-NOTES.md"] = ROOT / "Mac/RELEASE-NOTES.md"
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as bundle:
        for name in sorted(files):
            entry = zipfile.ZipInfo(name, DATE)
            entry.create_system, entry.compress_type = 3, zipfile.ZIP_DEFLATED
            entry.external_attr = (0o100755 if "/MacOS/" in name else 0o100644) << 16
            bundle.writestr(entry, files[name].read_bytes())
    with zipfile.ZipFile(target) as bundle:
        need(bundle.testzip() is None and set(bundle.namelist()) == set(files), "the archive differs from the app")
        for entry in bundle.infolist():
            need(hashlib.sha256(bundle.read(entry)).hexdigest() == digest(files[entry.filename]), entry.filename + " changed in the archive")
            need(bool(entry.external_attr >> 16 & 0o111) == ("/MacOS/" in entry.filename), entry.filename + " has the wrong mode")
    return target, len(files)


def main():
    options = [a for a in sys.argv[1:] if a.startswith("--")]
    rids = [a for a in sys.argv[1:] if not a.startswith("--")] or list(ARCH)
    need(all(o == "--no-build" for o in options) and all(r in ARCH for r in rids), "use osx-arm64, osx-x64 or --no-build")
    version = re.search(r"<Version>([\d.]+)</Version>", (ROOT / "Mac/App/PaxTrack.csproj").read_text("utf-8")).group(1)
    (OUT / "Packages").mkdir(parents=True, exist_ok=True)
    project = "Mac/App/PaxTrack.csproj"
    if not options:
        dotnet("restore", project, "--configfile", "NuGet.Config", "--packages", "Build/NuGet", "--locked-mode")
    icns, lines = icon(), []
    for rid in rids:
        published = OUT / "App" / rid / "Release"
        if not options:
            if published.exists():
                shutil.rmtree(published)
            dotnet("publish", project, "-c", "Release", "-r", rid, "--no-restore", "-o", str(published))
        app = assemble(rid, version, icns, published)
        report = inspect(rid, app)
        target, count = archive(rid, version, app)
        lines += [f"{rid}   {count} files", *("  " + line for line in report),
                  f"  {digest(target)}  {target.name}  {target.stat().st_size} bytes", ""]
    sums = [f"{digest(p)}  {p.name}" for p in sorted((OUT / "Packages").glob(f"*-{RELEASE}-*.zip"))]
    (OUT / "Packages/SHA256SUMS.txt").write_bytes(("\n".join(sums) + "\n").encode())
    (OUT / "Packages/PACKAGES.txt").write_text("\n".join(lines), "utf-8", newline="\n") if sys.version_info >= (3, 10) else \
        (OUT / "Packages/PACKAGES.txt").write_bytes("\n".join(lines).encode())
    print("\n".join(lines) + "Built from files only. Not run on a Mac, not notarized.")


if __name__ == "__main__":
    main()
