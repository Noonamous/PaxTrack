#!/usr/bin/env bash
# Builds both native components.
#   Mac/Tools/build-native.sh [osx-arm64] [osx-x64] [win-x64]
# With ZIG=/path/to/zig, uses Zig's bundled clang and Darwin libc stubs. This
# works on Windows (Git Bash), macOS and Linux. On a Mac, leave ZIG unset to use
# Apple's clang from the Command Line Tools.
# win-x64 is a development build of the same sources for tests on a Windows host.
set -euo pipefail
cd "$(dirname "$0")/../.."
minimum=${MACOS_MINIMUM:-12.0}
common=(-O3 -DNDEBUG -ffp-contract=off -fvisibility=hidden -Wall -Wextra)

build() { # rid, Zig target, Apple architecture
  local dir=Build/Mac/Native/$1 stretch mac c cpp link=()
  mkdir -p "$dir"
  if [ -n "${ZIG:-}" ]; then
    c=("$ZIG" cc -target "$2"); cpp=("$ZIG" c++ -target "$2")
  else
    c=(clang -arch "$3" "-mmacosx-version-min=$minimum"); cpp=(clang++ -arch "$3" "-mmacosx-version-min=$minimum")
  fi
  if [ "$1" = win-x64 ]; then
    stretch=$dir/PaxTrack.Stretch.dll; mac=$dir/PaxTrack.Mac.dll
  else
    stretch=$dir/libPaxTrack.Stretch.dylib; mac=$dir/libPaxTrack.Mac.dylib
    link=(-Wl,-headerpad_max_install_names -Wl,-S)
  fi
  name() { [ "${1##*.}" = dylib ] && echo "-Wl,-install_name,@rpath/$(basename "$1")" || true; }
  "${cpp[@]}" "${common[@]}" -std=c++17 -D_USE_MATH_DEFINES -IMac/Native/shim -isystem Source/Processing/vendor \
    -shared ${link[@]+"${link[@]}"} $(name "$stretch") -o "$stretch" Mac/Native/Stretch.cpp
  "${c[@]}" "${common[@]}" -std=c11 \
    -shared ${link[@]+"${link[@]}"} $(name "$mac") -o "$mac" Mac/Native/PaxMac.c
  echo "Built $stretch"; echo "Built $mac"
}

[ $# -gt 0 ] || set -- osx-arm64 osx-x64
for rid in "$@"; do case $rid in
  osx-arm64) build osx-arm64 "aarch64-macos.$minimum" arm64 ;;
  osx-x64)   build osx-x64 "x86_64-macos.$minimum" x86_64 ;;
  win-x64)   build win-x64 x86_64-windows-gnu x86_64 ;;
  *) echo "Unknown target: $rid" >&2; exit 2 ;;
esac; done
