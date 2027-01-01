#!/usr/bin/env bash
# Makes the source ZIP that belongs with the app packages, from the committed files.
#   Mac/Tools/source.sh
# HANDOFF.md is left out. It describes one Windows computer's folders.
set -euo pipefail
cd "$(dirname "$0")/../.."
[ -z "$(git status --porcelain)" ] || { echo "Commit all changes first." >&2; exit 2; }
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Mac/App/PaxTrack.csproj)
release=$(sed -n 's/^RELEASE = "\(.*\)"/\1/p' Mac/Tools/package.py)
name=PaxTrack-$version-$release-macOS-source
mkdir -p Build/Mac/Packages
git -c core.autocrlf=false archive --format=zip --prefix="$name/" -o "Build/Mac/Packages/$name.zip" HEAD ':!HANDOFF.md'
cd Build/Mac/Packages
sha256() { if command -v sha256sum >/dev/null; then sha256sum "$@" | sed 's/ \*/  /'; else shasum -a 256 "$@"; fi; }
sha256 PaxTrack-"$version-$release"-*.zip | tee SHA256SUMS.txt
