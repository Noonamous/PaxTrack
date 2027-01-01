# PaxTrack

A local multitrack player for Windows x64. Build a set from your own licensed recordings, rehearse changes, and review a single Windows output before any sound can leave the computer. This is an unsigned 0.1.0 preview.

**Start with `Launch PaxTrack.cmd`** in a fully extracted, writable folder. Keep `Release` beside it. The win-x64 archive includes its runtime. The [source build](Docs/Build.md) needs developer tools. PaxTrack has no sign-in, subscription, web service or bundled songs.

[Open the offline screen review](Review.html) to browse the 21 captures. Select a screenshot for its full resolution.

![The running Tracks view with six synthetic signal lanes](Evidence/Screenshots/01-Tracks.png)

## First session

The first launch builds a four-item **Sunday rehearsal** set from a fixed-frequency test tone, simple pulses and the metronome. Initial disk use for the working audio is about 66 MiB. The first item sends reference signals to logical output 1 and monitor signals to 2. Playback starts stopped and disarmed.

1. Press **Space** to watch the waveforms, playhead and meters in silent rehearsal. Press **Home** to stop and cue the beginning. Try **Section jumps** to see a repeated step and two omitted regions.
2. Open **Sets → New set**, then **Add song**. Enter the source tempo, beats per bar and any rehearsal notes. A song without audio can run from its own length and click settings.
3. In **Tracks**, choose **Import stems** or drop aligned local files onto the window. Confirm the import. Use only material you may copy and perform. PaxTrack makes independent working copies. Keep your originals.
4. In **Mixer**, select a stem name for its role, label, gain, pan or file. Choose the strip's output for mono, an adjacent stereo pair or Off. Check every assignment by hand. The filename heuristic starts recognized guide and click files with output Off. Unrecognized names can default to Music.
5. Use **M** at a stopped playhead to add a marker and a guide cue. In **Arrange**, set a pass count, append sections or use the step menu to duplicate, omit or reorder them. **Source order** restores one pass through the original timeline.
6. For faster changes, use **Prepare set** in Sets or Outputs. This holds unique prepared audio in memory for the current session. It is optional and capped at the smaller of 3 GiB or a quarter of the memory available to .NET. Opening another set or changing the required audio releases the bank. Each song change waits for Play.
7. Use **Sets → Export backup**. Import the backup once to check it. Import creates a new set with its own copy of the referenced media.

## During rehearsal

| Control | Result |
| --- | --- |
| Space, Home | Play or pause, stop and cue. In dialogs Enter activates the focused action. |
| Left or Right | Seek five source seconds. A focused slider uses arrows to adjust its value. |
| Click or drag on a waveform | Seek immediately or loop an A–B selection. Ctrl and the wheel zoom around the pointer. |
| L, R | Hold a section, or set A, set B and clear the range in turn. |
| [ or ] | Choose the preceding or following arrangement step. During playback this queues the next boundary. |
| Select a play-order step | Queue it during playback. Select it again to cancel. Shift-click jumps now. The **Sections** column seeks immediately. |
| C | Toggle the independent metronome. Use the adjacent arrow to set channel, level and count-in. Count-in still uses this channel with click off. |
| M | Add a marker while stopped and disarmed. Right-click the section header to edit its cue. |
| Ctrl + Left or Right | Select another song. A change while playing asks before stopping. |
| Ctrl + S, Ctrl + Z, Ctrl + Y | Save, undo, redo. Undo and redo are in-session editing controls for a stopped, disarmed desk. |
| Ctrl + O, Ctrl + N, Ctrl + I | Sets, new song, import stems. |
| 1 through 6, F1 | Tracks, Mixer, Arrange, Stage, Outputs, Sets, Help. |
| Panic or Esc | While armed or playing, stop and disarm. Reset in Outputs, then explicitly review a device again. Esc can dismiss a form when idle and disarmed. |

**Mute takes priority over solo.** The metronome is independent of stem mute and solo. Use the master to control the full mix. Watch for selected solos and clipped samples. Check the saved mix before the next rehearsal.

The timeline and elapsed time show the source position at the selected speed. Repeats and jumps can move the position backwards or forwards. The play-order length includes arranged passes. A live hold or A–B loop can continue indefinitely.

## Audio and outputs

For aligned material, prefer mono or stereo PCM/float WAV. Use the same export start point for every stem. FLAC, MP3, AAC, M4A and WMA depend on installed Windows decoders. Encoded files may include padding. Check both ends of the set and any changes in alignment. [Import and storage details](Docs/Library.md)

**Song settings** supports 80–120% tempo across every stem and –5 through +5 semitones for Music. Rhythm, Guide and Click keep their pitch. The source key is a text label. Processing happens before playback and leaves the working source intact. Rehearse the result with your own material and check transients and phase. [Processing tests and limits](Docs/Processing.md)

Silent rehearsal uses a discard clock. **Meters can move with no audio device open.** Physical output uses one selected Windows WASAPI shared endpoint, 1–32 exposed channels, 32–192 kHz. The app does not combine interfaces or provide ASIO or exclusive mode.

1. Isolate the venue mix and lower the console first. Keep an independent hardware mute.
2. Stop transport. Choose **Outputs**, select the intended endpoint, and check all the song's routes. Windows speaker positions can differ from interface jack numbers.
3. Choose **Review and arm** to validate the entire set and its audio. Resolve errors. Read warnings about shared guide or click channels, silent routes, levels and solos. Splitting music to mono 1 and monitor to mono 2 is only suitable where the real patch keeps output 2 away from the audience.
4. Press **Arm output** only after the patch is confirmed. Shared monitor audio needs additional consent. **Play** is a separate operation. The arm applies to the reviewed set. It is never saved.
5. Use **Disarm output** to return to silent rehearsal. For an emergency, use Panic. After a fault, fix the cause, reset, rescan and review the device again.

The output view reports software timing, the Windows scheduling class and stream latency where available. Hover over **Late buffers** to see delayed pulls and slow renders. If the count increases, stop and investigate on an isolated rig. These figures do not measure the acoustic path. Physical hardware, listening quality, actual suspend or unplug events and venue safety are unverified. See [output details](Docs/Audio.md), [preflight](Docs/Preflight.md), [the mixer](Docs/Mixer.md) and [measured results](Docs/Verification.md).

## Stage and storage

**Stage** shows the current section, cue, time remaining, beat and next section. Open a stage window, move it to the intended display and press F11 there to toggle full screen. Sharing starts off. **Share cues → Share locally** creates a short-lived display-only file under `Data\Stage` on local NTFS. Use a trusted Windows account. Read the [version 1 contract](Docs/Stage.md) before approving a reader. No PaxCue, PaxLight or other app is modified or controlled.

Saved sets and audio live in `Data\Sets` beside this copy of PaxTrack. A local lock protects the folder from a second writer. Changed settings autosave. **Restore previous save** uses the preceding metadata revision. Up to twelve snapshots share the same working audio. Import and export show progress. Use Cancel to stop an unfinished transfer. A full `.paxtrack` backup contains the current set, referenced recordings and notes, without history or device permission. The archive is unencrypted. Transfer it only with appropriate rights. Rehearse from a writable local disk and keep a verified backup on a separate disk before updating.

## Project files

- [Rehearsal record and routing worksheet](Docs/Rehearsal.md)
- [Screens and operator checks](Docs/Verification.md) and [design and engineering references](Docs/References.md)
- [Build, verification and portable archive commands](Docs/Build.md)
- [MIT license for original code](LICENSE) and [third-party and identity notices](NOTICES.txt)

The supplied dove and product identity retain their separate rights. No musical content license is granted.
