# PaxTrack for Mac 0.1.0 alpha 1

**An untested alpha for people who can check it on an isolated rig.** It was built on Windows and has never run on a Mac or played through Mac audio hardware. It is not code signed with a Developer ID and not notarized. Do not use it for a service.

## What is in it

A port of the complete Windows 0.1.0 desk, for Apple silicon and Intel:

- Tracks with waveforms, sections, zoom, A–B loops and markers
- Mixer with roles, gain, pan, mute, solo, per-stem outputs and a separate metronome with count-in
- Arrangement with repeats, reordering and queued jumps
- Tempo and pitch changes, prepared song changes, sets, undo, autosave and backups that use the Windows format
- Output review, arming, disarming and Panic, for one CoreAudio device with up to 32 channels
- Stage window and optional local cue sharing
- A Mac menu bar, Command shortcuts, pinch to zoom, full screen and names for VoiceOver

## Requirements

- macOS 15 or later is recommended. The app is built for 12 and later, but .NET 10 no longer supports 12 to 14.
- About 110 MB for the app and 66 MB for the first soundcheck set. Nothing else to install.

## Known limits

- macOS blocks the download until you follow START HERE.txt.
- WMA files cannot be imported on a Mac.
- Real audio devices, sleep, unplugging, VoiceOver, displays and drawing on a Mac are all untested.
- The free space check reads the startup disk, even if your home folder is elsewhere.
- Command + Left and Right change songs but are not shown in the menu.
- Bluetooth, AirPlay and aggregate devices are untested. Avoid them.

## What was tested

The same desk code passed its checks on Windows with simulated Mac audio and generated tones. That does not show that it works on a Mac. MAC-HANDOFF.md in the source ZIP has the results and the full list of Mac acceptance tests.

No songs, stems or recordings are included. The code is under the MIT license. The Pax name and dove belong to their owner.
