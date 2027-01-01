# Before arming a set

Pause playback. In **Outputs**, select the interface and choose **Review and arm**. PaxTrack reviews every song against the selected channel count. It opens no device during the check. Fix errors, read the warnings, and repeat the check after changes. Arming and pressing Play are separate operator actions.

## What blocks arming

- An empty set, invalid set metadata, or a section so short that both boundaries would become the same frame at the selected tempo.
- A device outside the supported range of 1–32 channels. A stereo send needs both consecutive channels. Assigned routes must fit even if muted because the operator can unmute during playback.
- An enabled click or a nonzero count-in without an available channel. The count-in uses the click output even with the main click switched off.
- A missing, locked or changed asset, a malformed WAV, bad sample values or a failed fingerprint. Replace the affected stem or recover a known good backup. Checks leave originals and backups untouched.
- A song that exceeds the desk’s estimated preparation budget. Use shorter or fewer stems. This estimate includes each distinct audio file and pitch setting, its waveform and working buffers. The limit is the smaller of 6 GiB and half the memory available to the .NET runtime. Actual free memory can change before playback.

## Warnings to investigate

A guide, count-in or click that shares a music channel can reach the congregation. Check the interface patch, channel labels and console routing. Assign a separate monitor output wherever possible. Shared output requires explicit approval. Assigned sends stay in this comparison even when muted or hard-panned. A later fader or mute adjustment could make them audible.

Check disabled routes, solos, muted masters, silent channels, different stem lengths, samples over full scale, boosted stem faders and loud click levels. A shorter stem ends in silence. A longer stem stops at the end of the song. If a stereo file cancels when summed to mono, check its polarity or route it as a pair.

A peak check reads the original digital samples. It does not predict the sum of all stems, time or pitch processing, console gain, acoustic levels or downstream routing. Watch the master meter and confirm the venue patch during a controlled soundcheck.

## Implementation and evidence

`ShowCheck.Inspect(set, library, channels, ct)` accepts a stable set snapshot on a worker thread. It checks metadata before opening any asset, then streams each unique canonical WAV through the same reader used by playback. The reader checks each block, file boundaries and the full saved digest. Multiple uses of one damaged file generate a message for each affected song and stem. File and byte totals count verified unique WAVs including headers. The cache applies only to the current review.

The result exposes `Errors`, `Warnings`, `UniqueFiles`, `AudioBytes` and `SharedGuide`. Cancellation throws `OperationCanceledException` and discards the partial review. A failed or canceled check must leave output disarmed. The same `ShowCheck.PreparationProblem(song)` estimate is available to the loader.

From the source root on Windows with the .NET 10 SDK, run the following in PowerShell.

```powershell
. .\Tools\Environment.ps1
& .\Tests\Preflight\Verify.ps1
```

The runner writes `Evidence\Preflight\checks.txt` and `Evidence\Preflight\hashes.txt`. It uses temporary test data beneath `Tests\Preflight\Scratch`. Tests cover all channel counts, 256 seeded routing variations, damaged media, shared files, cancellation, memory estimates, silent output and a portable archive round-trip. They use only synthetic pulses, a fixed-frequency test signal and silence. The test project has no hardware output adapter.
