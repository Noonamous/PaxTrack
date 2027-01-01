# PaxTrack for Mac

A local multitrack player for worship teams. Build a set from your own licensed recordings, rehearse changes, and review one audio output before any sound can leave the computer. This is alpha 1 of the Windows 0.1.0 desk, ported to macOS.

**This alpha was built on Windows and has not yet run on a Mac.** It carries no Developer ID signature and is not notarized. Work through the acceptance tests in MAC-HANDOFF.md before relying on it.

## Open it

There is one download for Apple silicon (`macOS-arm64`) and one for Intel (`macOS-x64`). Use macOS 15 or later.

Follow **START HERE.txt** beside the app. macOS blocks an app without an Apple signature until you allow that one copy. Compare the SHA-256 of the download first.

PaxTrack asks for no microphone, network or automation permission. It has no sign-in, subscription, web service or bundled songs.

## First session

The first launch builds a four-item **Sunday rehearsal** set from a fixed test tone, pulses and the metronome, about 66 MiB. Playback starts stopped and disarmed.

1. Press **Space** to watch the waveforms, playhead and meters in silent rehearsal. Press **Home** (Fn + Left on a small keyboard) to stop and cue the beginning.
2. Open **Sets → New set**, then **Add song**. Enter the source tempo, beats per bar and any rehearsal notes.
3. In **Tracks**, choose **Import stems** or drop aligned files on the window. PaxTrack makes its own working copies. Keep your originals.
4. In **Mixer**, select a stem name for its role, label, gain, pan or file. Choose the strip's output for mono, an adjacent stereo pair or Off. Check every assignment by hand. Recognized guide and click files start with output Off. Unrecognized names can default to Music.
5. Press **M** at a stopped playhead to add a marker and a guide cue. In **Arrange**, set a pass count, append sections, or duplicate, omit or reorder steps. **Source order** restores one pass through the original timeline.
6. **Prepare set** holds prepared audio in memory for faster song changes in this session. It is optional.
7. Use **Sets → Export backup**, then import the backup once to check it.

## Controls

| Control | Result |
| --- | --- |
| Space, Home | Play or pause; stop and cue |
| Left or Right | Seek five source seconds. A focused slider uses arrows for its value. |
| Command + Left or Right | Select another song. A change while playing asks first. |
| Click or drag on a waveform | Seek, or loop a range |
| Command + scroll, or pinch | Zoom around the pointer |
| L, R | Hold a section; set A, set B and clear in turn |
| [ or ] | Choose the preceding or following step. During playback this queues the next boundary. |
| Select a play-order step | Queue it during playback. Select again to cancel. Shift-click jumps now. |
| C | Turn the independent metronome on or off |
| M | Add a marker while stopped and disarmed |
| Command + S, Z, Shift + Z | Save, undo, redo |
| Command + O, N, I | Sets, new song, import stems |
| 1 to 6, F1 | Tracks, Mixer, Arrange, Stage, Outputs, Sets; Help |
| Right-click or Control-click | Open a menu. With the keyboard, use Control + Return or Shift + F10. |
| Escape, or Command + Period | While armed or playing, stop and disarm. Then reset and review the output again. |

Function keys may need Fn. **Mute takes priority over solo.** The metronome is independent of stem mute and solo.

To move through buttons with Tab, no system setting is needed. VoiceOver reads each control's name, state and value.

## Audio

Prefer mono or stereo WAV or FLAC, exported from the same start point. MP3, M4A and AAC use the decoders in macOS and may include padding. **WMA is not supported on a Mac.** Convert those stems first.

Silent rehearsal uses no audio device, though the meters move. Physical output uses one selected CoreAudio device with 1 to 32 channels at 32 to 192 kHz. PaxTrack does not take exclusive control, change the device's rate or volume, or follow a change of the default output.

1. Isolate the venue mix and lower the console first. Keep an independent hardware mute.
2. Stop transport. Choose **Outputs**, select the device and check every route. Channel numbers follow the device's own order in Audio MIDI Setup.
3. Choose **Review and arm**. Resolve errors and read the warnings about shared guide or click channels.
4. Press **Arm output** only after the patch is confirmed. **Play** is a separate action. The arm is never saved.
5. Use **Disarm output** to return to silent rehearsal.

Sleep, locking the screen, switching users, logging out, unplugging the device or changing its format all stop and disarm output. Nothing restarts by itself.

Avoid Bluetooth and AirPlay outputs for performance. Their delay is long and can vary. An aggregate device made in Audio MIDI Setup appears as one device. It has not been tested.

## Stage window and shared cues

**Stage** shows the current section, cue, time remaining, beat and next section. Open a stage window, move it to the other display and press Control + Command + F. Full-screen windows move between displays only when full screen is off.

Sharing starts off. **Share cues** writes a short-lived, display-only file that only your account can read. The format is the same as on Windows (version 1).

## Where things are

| What | Where |
| --- | --- |
| Sets, audio and cue feed | `~/Library/Application Support/PaxTrack` |
| Results of the built-in checks | `~/Library/Logs/PaxTrack/Evidence` |
| Temporary data of those checks | `~/Library/Caches/PaxTrack/Diagnostics` |

In Finder, choose Go, then Go to Folder, and paste the path. Backups (`.paxtrack`) use the same format on Windows and Mac. They are not encrypted and contain your audio, so share them only with permission. Removing the app leaves this data in place.

Keep the library on the Mac's own disk. PaxTrack refuses network volumes, links and files that iCloud has not downloaded.

The MIT license covers the original code. The dove and product identity keep their separate rights. No musical content license is granted.
