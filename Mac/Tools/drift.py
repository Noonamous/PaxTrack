"""Shows which Windows files changed since their Mac counterparts were last matched.

    python Mac/Tools/drift.py            report changes, exit 1 if there are any
    python Mac/Tools/drift.py --accept   record the current Windows files as matched

Files that both systems share are compiled from Source and Tests directly, so they
need no tracking. Mac/PORTING.md holds the pairs and the SHA-256 of each Windows file.
"""
import hashlib, re, sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
RECORD = ROOT / "Mac/PORTING.md"
ROW = re.compile(r"^\| `([^`]+)` \| `([^`]+)` \| `([0-9a-f]{64}|-)` \|(.*)$", re.M)


def main():
    accept = sys.argv[1:] == ["--accept"]
    if sys.argv[1:] and not accept:
        return print(__doc__) or 2
    text, changed = RECORD.read_text("utf-8"), []

    def check(match):
        source, port, recorded, rest = match.groups()
        path = ROOT / source
        now = hashlib.sha256(path.read_bytes()).hexdigest() if path.is_file() else "missing"
        if not (ROOT / port).is_file():
            changed.append(f"{port} is missing")
        elif now != recorded:
            changed.append(f"{source} changed. Review {port}")
        return f"| `{source}` | `{port}` | `{now if accept and now != 'missing' else recorded}` |{rest}"

    updated = ROW.sub(check, text)
    paired = {m.group(1) for m in ROW.finditer(text)}
    # A new Windows desk file has no Mac counterpart until someone writes one.
    linked = {"Source/Desk/PlaybackLatency.cs"}
    for path in sorted([*(ROOT / "Source/Desk").iterdir(), *(ROOT / "Tests/Desk").iterdir()]):
        name = path.relative_to(ROOT).as_posix()
        if path.is_file() and name not in paired | linked:
            changed.append(f"{name} has no recorded Mac counterpart")
    if accept:
        RECORD.write_bytes(updated.encode())
    print("\n".join(changed) if changed else f"{len(paired)} Windows files match their Mac counterparts' record.")
    return 0 if accept or not changed else 1


if __name__ == "__main__":
    sys.exit(main())
