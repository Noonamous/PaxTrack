# Build and verify on Windows x64

## Requirements

Use an isolated local directory with write access and adequate disk space. The desktop preview is self-contained. Building from the source archive uses the following tools.

- Windows x64 with the .NET 10 SDK. This build used SDK 10.0.403 and the pinned 10.0.16 self-contained runtime packs.
- Visual Studio 2022 C++ Build Tools, x64 MSVC and a Windows SDK. The script locates the standard Build Tools installation or accepts an initialized x64 Native Tools environment.
- PowerShell 7.4 or newer for Windows, running in STA mode. The full checks use Windows UI Automation, WPF, Test-Json and local NTFS permissions. Optional compressed audio tests depend on Windows Media Foundation.
- Initial restore uses the public NuGet feed listed in `NuGet.Config`. The source archive includes the required pitch-processing headers. The app itself does not use a package feed, online account or subscription.

## Build

Extract the archive into a separate directory. Open PowerShell **in the folder containing the launcher**. Environment changes below are local to the shell. The setup script directs transient files, SDK home, runtime downloads, scratch directories and package caches inside `Build`. Existing compilers and OS libraries can reside on a different drive.

```powershell
. .\Tools\Environment.ps1
& .\Tools\Publish.ps1
& '.\Launch PaxTrack.cmd'
```

Publish builds the native bridge with release static runtime, restores the Windows runtime packs and emits the self-contained WPF app in `Release`. The application project has no third-party managed package references. Its lock file tracks the target frameworks. The runtime package fingerprints are in [Notices/DotNet](../Notices/DotNet/SHA256SUMS.txt). The header and license digests are in [Notices/Stretch](../Notices/Stretch/SHA256SUMS.txt). No installer, service, device configuration or shell registration is required.

For subsequent offline builds with a populated cache and assets file, use `& .\Tools\Publish.ps1 -NoRestore`. Add `-SkipNative` only if the current native bridge has already been built. Use a clean working copy for release builds. Close a running player in that copy before rebuilding. Never overlay a live data folder with a release ZIP.

## Verification

From a source checkout, run the full standard suite with the following command. It rebuilds, checks the library, mixer, processing, output adapter, channel capacity, preflight and stage feed, then runs the launcher with isolated diagnostic switches. `-Scan` adds read-only endpoint discovery. Omit it to skip even the discovery step. Use `-Quick` to shorten timing tests and `-Service` for the extended 30-minute rehearsal in place of its condensed variant. Add `-Large` for a separate six-item, 144-file ZIP64 transfer using the release DLL. This large-file test requires at least 40 GiB of free disk space when it starts. It uses about 20 GB for temporary signal files, their archive and the restored copy. Its cleanup checks each generated blob's SHA-256 and leaves any changed file alone. Small test metadata and logs remain. Without `-Large` this part of the suite uses four-second fixtures.

To run only the large-file test after publishing, use `& .\Tests\SetScale\Verify.ps1 -Large`.

```powershell
. .\Tools\Environment.ps1
& .\Tools\Verify.ps1 -Scan
```

The standalone managed component harnesses use the installed .NET 10 runtime. The launcher always uses its bundled runtime. Each result records the version where applicable.

If you already have the win-x64 package, each of these commands also runs independently of the SDK. Test sessions and their audio live under `Build\Diagnostics`. The launcher diagnostics use private data and an injected memory endpoint or discard clock. They never request a physical audio stream. They overwrite corresponding logs and captures under `Evidence`, so retain the original ZIP if you need the original evidence.

```powershell
& '.\Launch PaxTrack.cmd' --verify
& '.\Launch PaxTrack.cmd' --verify-crash
# Expected exit code 86 from this diagnostic process only.
& '.\Launch PaxTrack.cmd' --verify-restart
& '.\Launch PaxTrack.cmd' --verify-views
& '.\Launch PaxTrack.cmd' --verify-soak
& '.\Launch PaxTrack.cmd' --verify-service-quick
& '.\Launch PaxTrack.cmd' --verify-service
```

The interruption and restart modes must be used in that order. `--verify-views` runs 60 view changes with a 24-lane item on the memory sink. It records the allocation and pause deltas after warm-up, then exercises hidden controls, changed faders, scroll positions, stage window closure, disarm, layout resizing, a song switch and Panic. Diagnostic flags never interrupt an existing operator session. Run only one copy of a given diagnostic at a time. The full service test includes six five-minute arrangements, so it consumes a little over 30 minutes of wall time. Let it finish without locking or suspending the machine. Existing Windows safety settings should stay in place. Additional test runs need disk space for private libraries and backups.

### Independent checks

From a complete build, the following scripts verify the restored dependency packs against the recorded SHA-256 values, compare the published dependencies with individual ZIP entries and check the license files. They also test the launcher's response to an incomplete extraction and an unknown argument.

```powershell
& .\Tools\Audit.ps1
& .\Tools\Check-Launcher.ps1
```

For independent reproduction, build a second, freshly extracted source copy with the same toolchain. In the first checkout run `& .\Tools\Compare-Build.ps1 -OtherRoot 'D:\path to second\PaxTrack'`. It compares application inputs and the entire publish output, reports managed code and resource hashes and calls out any full-file difference. For this preview require the last comparison to report an identical managed assembly. The input map covers the application, in-app diagnostics, launcher and build scripts. Documentation, operator scripts and test logs can change without changing the product.

## Package

```powershell
. .\Tools\Environment.ps1
& .\Tools\Package.ps1
```

The script creates a source archive and a full win-x64 archive under `Packages`. Every archive has a top-level `PaxTrack` directory and an adjacent SHA-256 sidecar. Both include code, tests, the operator guide, dependency notices, reference documents and selected evidence. Only the win-x64 archive includes `Release`. The packager uses an allowlist and the runtime dependency manifest. It excludes local sets, imported media, caches, intermediate binaries, local relocation records, private test folders and earlier packages.

The script extracts both archives into fresh paths containing spaces under `Build`, checks every file digest, then tests the unmodified no-argument launcher in the full extraction using Windows UI Automation. The test opens the player three times, scopes automation to the verified process and closes each session. It checks silent transport, persists a mute across a clean restart, creates a set, imports three synthetic WAV files through the Windows file picker, adds a section and cue, changes its pass count and tests a backup round trip through the native dialogs. All edits stay inside the extracted test folder. The script never navigates to Outputs. Review the new records in `Evidence\Portable` beside your working copy. These post-package checks are external to the archives they validate.

`-Candidate` puts a trial package under `Build\Candidates` and `-SourceOnly` produces only the source archive. Combine them to test a source export before a full release. `-WindowCapture` adds three direct captures of the normal application window using PrintWindow. This is optional because availability depends on the interactive Windows session. It reads only the verified private test window. `-SkipOperator` skips that entire window test. `-ReplaceGenerated` archives an existing output pair under `Build\Package history` only when the adjacent digest still agrees with the existing archive. An unrecognized file is preserved.

To verify an untouched extraction, run this in its top-level PaxTrack directory. First check that the ZIP's SHA-256 agrees with the independently retained sidecar. An internal manifest can detect corruption and accidental edits. It cannot establish who supplied an archive.

```powershell
& .\Tools\Check-Package.ps1 -Fresh
```

Use `& .\Tools\Check-Guide.ps1` to verify the local links and screenshot files in an extraction. In the unmodified full 0.1.0 player package, `& .\Tools\Check-Evidence.ps1` also cross-checks the application and launcher digests, service totals, operator logs, screenshot digests and rebuild results. It reads the included logs without replaying the tests. On the original packaging workstation use `& .\Tools\Compare-Packages.ps1` to compare both ZIPs with their sidecars and the corresponding checkout. The shared payload must be identical and the additional files must all be in `Release`.

After launching, omit `-Fresh` so extra data files are allowed. Running diagnostic modes updates the generated evidence and may cause those particular hashes to differ. The package is unsigned. Keep the source, MIT license, identity notice and all dependency notices with any copy you distribute.
