#!/usr/bin/env bash
# Runs the port's checks on this computer, in silence and without audio devices.
#   Mac/Tools/test.sh            component suites, then the desk
#   Mac/Tools/test.sh parts      component suites only
#   Mac/Tools/test.sh desk       desk only (opens windows for about five minutes)
# On a Mac, build with build-native.sh and package.py first. The desk checks then run
# the packaged app, including --verify-mac. On Windows (Git Bash) they run a
# development build of the same desk. That build never tests macOS itself.
# Logs and a summary go to Build/Mac/Results/<system>.
set -uo pipefail
cd "$(dirname "$0")/../.."
part=${1:-all}
case "$(uname -s)-$(uname -m)" in
  Darwin-arm64) rid=osx-arm64 ;;
  Darwin-*) rid=osx-x64 ;;
  *) rid=win-x64 ;;
esac
out=Build/Mac/Results/$rid; mkdir -p "$out"
summary=$out/SUMMARY.txt; : > "$summary"; bad=0
note() { echo "$1" | tee -a "$summary"; }
record() { # name, exit code, expected exit code, log
  local pass fail verdict=ok
  pass=$(grep -c -E '^( *[0-9.]+ s)? *PASS' "$4"); fail=$(grep -c -E '^( *[0-9.]+ s)? *FAIL' "$4")
  if [ "$2" != "$3" ] || [ "$fail" != 0 ]; then verdict=FAILED; bad=1; fi
  note "$(printf '%-24s exit %-3s PASS lines %-4s FAIL lines %-3s %s' "$1" "$2" "$pass" "$fail" "$verdict")"
}

if [ "$part" != desk ]; then
  for suite in Mixer Processing Preflight Capacity Library Stage Audio SetScale Input; do
    project=Mac/Tests/$suite/$suite.csproj; log=$out/$suite.txt
    if ! { dotnet restore "$project" --configfile NuGet.Config --packages Build/NuGet --nologo &&
           dotnet build "$project" -c Release --no-restore --nologo; } > "$out/$suite.build.txt" 2>&1; then
      note "$suite did not build. See $out/$suite.build.txt"; bad=1; continue
    fi
    arguments=()
    if [ $suite = SetScale ]; then mkdir -p Build/Mac/SetScale; arguments=("$PWD/Build/Mac/SetScale" Quick); fi
    dotnet run --project "$project" -c Release --no-build -- ${arguments[@]+"${arguments[@]}"} > "$log" 2>&1
    code=$?
    if [ $suite = Input ]; then
      if [ $rid = win-x64 ]; then from=Mac/Tests/Input/bin/Release/Evidence; else from=$HOME/Library/Logs/PaxTrack/Evidence; fi
      cp "$from/Launcher/input.txt" "$log"
    fi
    record "$suite" $code 0 "$log"
  done
fi

if [ "$part" != parts ]; then
  if [ $rid = win-x64 ]; then
    app=Build/Mac/App/win-x64/Release/PaxTrack.exe; logs=Build/Mac/App/win-x64/Evidence/Launcher; extra=()
    dotnet restore Mac/App/PaxTrack.csproj --configfile NuGet.Config --packages Build/NuGet --locked-mode --nologo > "$out/desk.build.txt" 2>&1 &&
      dotnet publish Mac/App/PaxTrack.csproj -c Release -r win-x64 --no-restore --nologo -o Build/Mac/App/win-x64/Release >> "$out/desk.build.txt" 2>&1 ||
      { note "The desk did not build. See $out/desk.build.txt"; exit 1; }
  else
    app=Build/Mac/Packages/$rid/PaxTrack.app/Contents/MacOS/PaxTrack; logs=$HOME/Library/Logs/PaxTrack/Evidence/Launcher; extra=(verify-mac)
    [ -x "$app" ] || { note "Run Mac/Tools/package.py $rid first."; exit 1; }
  fi
  for mode in verify verify-crash verify-restart verify-views verify-soak verify-service-quick ${extra[@]+"${extra[@]}"}; do
    "$app" --$mode; code=$?
    cp "$logs/$mode.txt" "$out/$mode.txt"
    expected=0; [ $mode = verify-crash ] && expected=86
    record "$mode" $code $expected "$out/$mode.txt"
  done
fi
note "$([ $bad = 0 ] && echo 'All checks passed on' || echo 'Some checks failed on') $rid."
exit $bad
