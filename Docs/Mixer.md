# PaxTrack mixer

The engine has one transport cursor for every stem. The output host pulls interleaved 48 kHz floating-point frames. No device, clock timer or file decoder lives inside the mixer. There is no network or package dependency in this component.

## Working with a song

1. Prepare one mono or stereo PCM buffer per stem, in list order, with tempo and pitch processing already applied. Keep the arrays read-only while loaded. Short stems play silence after their last frame.
2. Call `Load(song, audio)` to validate and cue the first programmed step. A failed load leaves the previous session intact. Stop playback and disarm the output before replacing a show. Reload after editing source material, tempo ratio, pitch, stem order, sections or arrangement.
3. Call `Update(song)` after mix, BPM, count-in or click edits. These changes preserve the cursor. Mutating the original song without a call has no effect.
4. Start with `Play()`, or request the assigned count-in with `Play(true)`. Pause cancels a count-in. Stop returns to the first programmed step or the active range start. Ending the final programmed step stops the transport. A subsequent play starts from the cue.

`Position`, `Seek`, `SetRange` and section boundaries use original 48 kHz frame numbers. A rendered boundary is the nearest integer to the original frame divided by the tempo ratio, with midpoint ties rounded to even. When two adjacent source frames share a rendered sample, the region containing the rendered sample owns it. The transport still reports an explicitly sought source position before the next pull.

## Section behavior

| Action | Result |
| --- | --- |
| Play with an empty arrangement | Sections run once in ascending source order. |
| Use an arrangement | Each step plays its section between 1 and 32 times. Pass numbers begin at 1. |
| Seek | Keep the matching current step or select the first matching step. An omitted section has step index -1. At its end, resume at the next included section in source order or stop if there is none. |
| Jump | Move immediately to the selected zero-based step. A paused transport remains paused. |
| Queue | At the next section end, take the requested step before a hold or programmed repeat. Queue -1 cancels the request. A new request for the same step has its own identity. |
| Loop | Hold the current section, retaining its pass number. Releasing the hold allows normal progression at the next boundary. |
| A–B | Follow source audio from A inclusive to B exclusive. Ignore arrangement jumps and section hold. Setting a range clears pending jumps. Seeking or jumping outside exits the range. Clearing it restores the previous hold setting. |

The mixer samples the hold and queued destination at the start of each pull. A change to an already rendered boundary cannot alter frames previously handed to the host. A normal, noncontiguous splice has a 1.5 ms linear taper on either side. Contiguous boundaries remain transparent. Very short regions or ranges under 6 ms bypass the corresponding taper. `SmoothSplices = false` allows exact waveform comparisons. Tapers preserve duration and leave the metronome untouched.

## Routing and safety

- Stem output is a one-based mono channel or the first of two adjacent channels. Zero disables a route. A missing channel silences the entire send, including a stereo pair with one available channel. The internal limit is 32 channels. Only the host's available channels can be heard.
- Mono sources use constant-power stereo pan. Stereo sources keep unity balance at centre. A mono send averages stereo left and right. Mute wins over solo. A muted solo remains selected, so other unsoloed channels remain excluded.
- The generated click is independent of stem solos. The count-in can sound even when the ongoing click is off. Both use the assigned mono lane, click level and master. Lane zero skips the count-in. An unavailable assigned lane stays silent. Confirm that this lane goes only where intended.
- A fader at −60 dB or a non-finite level gates the signal completely. Maximum gain is +6 dB per stem and 0 dB for master and click. Live gain changes use a 3 ms ramp. Closing a gate takes effect without a fade. Non-finite PCM samples become silence, and individual values outside ±16 are bounded before summing.
- Peak meters are linear. Stem meters follow their send levels. Master and output peaks precede the final ±1 clamp. `Clipped` counts individual samples outside that limit. Lower levels if clips occur. `ResetClips()` clears the counter.
- A route closure or mute that reaches an in-progress pull can trigger one bounded recalculation from its original cursor and gain state. This keeps the other lanes continuous. A further competing closure or superseded transport causes silence for that block. Playback edits cannot recall endpoint buffers. Device disarm, panic and flushing queued audio are responsibilities of the host.
- One render consumer is supported. A concurrent pull or malformed buffer returns silence. `RebuiltBlocks`, `InterruptedBlocks`, `ConcurrentCallbacks`, `InvalidBuffers` and `Overruns` distinguish recalculation, stale blocks, concurrent access, malformed calls and compute deadline misses. Rendered-frame telemetry includes counts and work later suppressed by a control edit.

## Verification

Run in PowerShell from the project root with the .NET 10 SDK.

```powershell
. .\Tools\Environment.ps1
dotnet restore .\Tests\Mixer\Mixer.Tests.csproj
dotnet build .\Tests\Mixer\Mixer.Tests.csproj -c Release --no-restore
dotnet .\Tests\Mixer\bin\Release\net10.0-windows\Mixer.Tests.dll --soak
```

The default run simulates ten minutes. The soak simulates one hour. Both use the same unpaced, in-memory discard sink. The tests generate isolated pulses, plain test tones, metronome clicks and silence. They never open a physical audio endpoint.

[Build](../Evidence/Mixer/build.txt) · [Default run](../Evidence/Mixer/checks.txt) · [One-hour simulation](../Evidence/Mixer/soak.txt)

The suite checks simultaneous onset, seeks, overrun accounting, clipped and invalid inputs, missing routes, mute priority, count-in, click isolation, held and reordered sections, duplicate steps, 2,000 A–B trials over five tempo ratios and control races. The 4,000-edit concurrency test deliberately invalidates in-progress blocks while repeatedly reloading, jumping and muting. Its suppression count is expected. The steady-state benchmark separately measures warmed render time and per-thread managed allocations. These measurements cannot establish hardware latency, endpoint mapping, driver stability, venue routing or long wall-clock reliability.
