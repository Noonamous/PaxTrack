#!/usr/bin/env bash
# Run on a Mac. Gives PaxTrack.app an ad hoc signature for use on this computer.
#   Mac/Tools/sign-local.sh /path/to/PaxTrack.app
# No Apple account is involved. The result is not a Developer ID signature, is not
# notarized, and other Macs will still ask before opening it.
set -euo pipefail
[ "$(uname)" = Darwin ] || { echo "This needs a Mac." >&2; exit 2; }
app=${1:?Give the path of PaxTrack.app}
[ -x "$app/Contents/MacOS/PaxTrack" ] || { echo "Not a PaxTrack app: $app" >&2; exit 2; }
for library in "$app"/Contents/MacOS/*.dylib; do
  codesign --force --sign - --timestamp=none "$library"
done
codesign --force --sign - --timestamp=none "$app"
codesign --verify --strict --deep --verbose=2 "$app"
echo "Signed for this Mac: $app"
