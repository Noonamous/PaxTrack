# Offline pitch and tempo

PaxTrack prepares audio before playback. To keep a stem at its original pitch, assign a rhythm, guide or click role. Music stems follow the song's semitone setting. Every role uses the same tempo ratio. Check the changed mix and its peaks in rehearsal before arming a physical output.

## Supported material

The component accepts finite interleaved mono or stereo float PCM at 48,000 frames per second. Each input may be up to 30 minutes long. Tempo ranges from 80% through 120% of the original speed. Pitch ranges from −5 through +5 whole semitones. Tempo and pitch are independent.

At 100% and zero shift, the adapter makes a bit-exact copy. The desk can bypass this copy by using its decoded source directly. The original library asset is never overwritten. Higher levels, clipping risk and transient changes are possible after processing. A heavily processed or phase-sensitive mix may sound different. Check vocal timbre, drum attacks, bleed between multiple microphones and section joins against the original. Smaller changes generally preserve more detail.

## Rebuild and test

Use a Windows x64 machine with the .NET 10 SDK, Visual Studio 2022 C++ Build Tools and a Windows SDK. The build script uses the standard Build Tools location, or an already prepared x64 Visual Studio developer environment. No dependency download is needed to compile the native DLL. Run from the project root in PowerShell.

```powershell
. .\Tools\Environment.ps1
& .\Tools\Build-Stretch.cmd
& .\Tests\Processing\Verify.ps1
```

The verification script checks all five pinned third-party files, rebuilds the DLL, performs a non-incremental managed Release build, compares the test DLL with the output in `Build` and runs the synthetic tests. It is safe to run just the verification command after dot-sourcing the environment. The app build must include the resulting `Build\PaxTrack.Stretch.dll` beside `PaxTrack.dll`. Rebuild or republish the app after changing the native component.

The bridge uses the MSVC release static runtime, an x64 C ABI and a single versioned entry point. The tested binary imports only the standard Windows system library `KERNEL32.dll`. Keep [the upstream licenses and hashes](../Notices/Stretch/Origins.txt) with redistributions. Review the applicable [Microsoft build and redistribution terms](https://learn.microsoft.com/en-us/visualstudio/releases/2022/redistribution) when using another toolchain.

## Implementation details

The public entry point is `PaxTrack.Stretch.Render(Pcm source, double tempo, int semitones, CancellationToken ct)`. Pass the tempo ratio as a number between 0.8 and 1.2. For example, 0.9 indicates 90% speed. Run the method on a worker thread while the source remains read-only. No process-wide settings, audio endpoints or files are touched by the processing routine.

- The exact output length is `(int)Math.Round(source.Frames / tempo)`, with midpoint ties rounded to even, matching the mixer. Stereo channels are processed together. Exactly proportional channels are reconstructed from the stronger channel to preserve cancellation and silent lanes.
- A fixed-ratio reader uses a centred 128-tap windowed sinc filter, 1,024 fractional phases with interpolation and a gain-normalized Blackman–Harris window. It supplies the requested transposition while rejecting frequencies that would fold above Nyquist. The unity-pitch path bypasses the filter.
- [Signalsmith Stretch](https://github.com/Signalsmith-Audio/signalsmith-stretch/blob/1.4.0/README.md) and [Signalsmith Linear](https://github.com/Signalsmith-Audio/linear/tree/0.6.6) restore the requested duration. Each prepare uses its own processor, a 4,096-frame analysis window, 512-frame synthesis hops and a fixed seed. The analysis speed is the requested tempo divided by the pitch ratio.
- The processor primes the input and synthesis lookahead with `outputSeek`, extends past the source with zeros and retains exactly the requested number of frames. Absolute input boundaries are rounded to even-frame positions so each hop change is either zero or at least two frames. This avoids treating a one-sample difference as unity speed near matched ratios.
- Managed pointers are pinned only for the synchronous [native call](https://learn.microsoft.com/en-us/dotnet/standard/native-interop/best-practices). An atomic cancellation cell is polled during input validation and before each output hop. A canceled or failed render never returns a partial buffer. Missing or incompatible native code raises an explicit error. Reset pitch and tempo to their defaults to use the original asset.
- The adapter rejects malformed channel counts, partial frames, nonfinite values and amplitudes beyond 16. This guard permits float headroom. Leave headroom in the mix and check the master meter.

## Verification limits

See the [build record](../Evidence/Processing/Build.txt), [native imports and exports](../Evidence/Processing/Native-ABI.txt) and [test measurements](../Evidence/Processing/Checks.txt).

The CPU-only suite uses silence, isolated pulses and single-frequency sine tests. It covers short inputs, pulse locations at multiple speeds, frequency accuracy across all pitch settings, stereo phase and channel isolation, anti-alias filtering, parallel prepares, cancellation and long nonintegral ratios. The worst measured displacement among 540 isolated pulse peaks was 13 frames at 48 kHz, about 0.27 ms. The two three-minute pulse runs stayed within eight frames of the mapped anchors. These figures describe the test signals and are separate from device latency. Exact frame counts do not imply sample-identical transients after time processing.

The tests did not use artist recordings, a music catalog, microphones or physical outputs. They do not establish subjective musical quality or timing on a venue's hardware. Peak level, processing time, available memory and artifacts depend on the stems, workstation and settings.
