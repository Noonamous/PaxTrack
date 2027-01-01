# Verification record

These measurements come from this Windows x64 workstation. They describe the specific builds, inputs and isolated software clocks below. All audio inputs were generated test tones, pulses, silence and metronome clicks. No venue output, microphone, remote music library, artist audio or song reconstruction was used.

## Desktop and transport

The self-contained package was built with [this publish record](../Evidence/Publish.txt). The GUI tests ran through `Launch PaxTrack.cmd` with its own .NET 10.0.16 runtime. The [launcher record](../Evidence/Launcher/Run.txt) identifies the application DLL and process exit codes.

| Scenario | Observation |
| --- | --- |
| [Desktop workflow](../Evidence/Launcher/verify.txt) | 107 checks. Fresh silent start, six waveforms, play and pause, seek, section hold, A–B wraps, fader and pan, mute, solo, routing, click validation, markers, repeated and skipped steps, cue sharing and revocation. |
| [Editing and backup](../Evidence/Launcher/verify.txt) | Three-file local import after consent, role detection, undo and redo, song duplication and reordering, portable export and fresh-ID import, metadata recovery, missing-asset lockout and restored playback. |
| [Arming and failure](../Evidence/Launcher/verify.txt) | Silent virtual arm before Play. Shared music and monitor sends needed additional consent. Invalid channels were blocked. Panic revoked packets. An injected device loss between UI ticks latched the stop. Windows session events were simulated. |
| [Interrupted process](../Evidence/Launcher/verify-crash.txt) and [restart](../Evidence/Launcher/verify-restart.txt) | A private playback session exited with expected code 86. A new process detected the interruption and restored the saved mute. The cursor returned to zero without arming, sharing or playing. |
| [Real-time discard test](../Evidence/Launcher/verify-soak.txt) | 5,776,800 output frames across 120.352 s and 20 range wraps while switching views. Zero late buffers, mixer overruns or clipped samples. Peak measured render time was 3.943 ms. The silent clock registered with Windows Pro Audio scheduling. |
| [Condensed service](../Evidence/Launcher/verify-service-quick.txt) | Six prepared 24-stem items on one eight-channel virtual endpoint. The 30 s of program audio contained exactly 1,440,000 frames and 24 wraps. All eight lanes had signal and each item stopped before the next explicit Play. One 30.184 ms wait exceeded the timer threshold and overlapped a 20.049 ms increase in process pause time. No slow fills, mixer overruns or clips. All 2,992 measured playing callbacks finished within budget, with a 99th percentile of 0.11 ms. |

The operator check runs the unmodified, no-argument launcher three times in a fresh extraction. The [smoke test](../Tools/Smoke.ps1) verifies the window owner, process path, bundled runtime, exclusive data lock, silent playback controls and a saved mute after a clean restart. The [operator workflow](../Tests/Operator/Workflow.ps1) creates a new set and song, opens the Windows file picker, imports three synthetic WAVs, checks the guide route, saves a cue and two passes, then exports and imports a backup through the native dialogs. The final archive and operator records are generated under `Evidence\Portable` in the packaging workspace after ZIP creation.

## Extended rehearsal

The [30-minute launcher run](../Evidence/Launcher/verify-service.txt) used the [identified release binary](../Evidence/Launcher/Endurance.txt). It ran separately from this project's builds and large-file tests. The test generated six five-minute arrangements. Each had 24 mono mix lanes drawn from six unique source signals, with a separate click, a dedicated guide channel, 20 section wraps and four programmed view changes per minute. Two items used different transpositions. The operator simulation loaded each prepared item in turn and issued a separate Play. There was no automatic advance. The Windows endpoint was replaced by a private eight-channel sink.

The run delivered exactly 86,400,000 frames in 1,800 seconds of program time. The total elapsed time was 1,801.431 seconds including explicit stops and settling. All eight channels carried signal. The 120 repeats and 120 view changes completed with no late pulls, slow fills, mixer overruns, invalid buffers, interrupted blocks, concurrent callbacks or clipped samples. The largest measured fill was 3.137 ms. Of 179,999 instrumented playing callbacks, the median was 0.04 ms and the 99th percentile was 0.09 ms. Reported percentiles round up to the next 0.01 ms bin.

The slowest transition between prepared items was 21.77 ms. The largest sampled managed heap was 256.0 MiB. Cumulative process garbage collection pause time was 299.150 ms. These measurements come from one execution of this binary on this computer. Other trials recorded delays, including the condensed service above.

The clock catches up in bounded packets when it wakes late. A wake-up at least two periods behind can count as a late buffer even when the mixer takes much less than 10 ms. A callback that takes longer than its audio duration is a separate mixer overrun. The [output guide](Audio.md#timing-and-faults) explains these counters. An exact frame total does not establish uninterrupted sound or hardware timing.

### Earlier runs and limits

Each earlier run rendered 86,400,000 frames, 120 wraps and no clips. Runs A through C overlapped other work, including builds or file transfers. Run D and the next long run were separate from other PaxTrack jobs. These measurements describe different builds and operating conditions.

| Run | Late buffers | Mixer overruns | Peak render time |
| --- | ---: | ---: | ---: |
| [Earlier build A](../Evidence/Endurance/BeforeLatencyA.txt) | 2 | 1 | 12.082 ms |
| [Earlier build B](../Evidence/Endurance/BeforeLatencyB.txt) | 5 | 1 | 10.267 ms |
| [Instrumented build C](../Evidence/Endurance/BeforeTransferC.txt) | 16 | 0 | 4.810 ms |
| [Before shared scheduling](../Evidence/Endurance/BeforeSchedulingD.txt) | 27 | 4 | 26.585 ms |
| [After scheduling, before view reuse](../Evidence/Endurance/BeforeViewsF.txt) | 6 | 0 | 3.301 ms |

Run D used the normal Windows thread priority in the isolated test endpoint. It observed 21 delayed timer wakes, five above-budget instrumented callbacks and four over-budget intervals inside the mixer. The host measures the complete fill, the timing wrapper surrounds the mixer, and the mixer itself uses a narrower interval. The counts overlap and should not be added. Each timing sample in the slow-callback log reported zero increase in process-wide garbage collection pause time.

A [ten-minute simultaneous comparison](../Evidence/ClockProbe/Paired.txt) ran identical 24-lane mixer work on three private 10 ms clocks without the desk. Each rendered 28,800,000 frames and 600 wraps. The test counted a delayed wake when the timer was at least two periods behind. Only the third thread registered with the Windows multimedia scheduler, and the registration was released on that same thread.

| Windows thread policy | Delayed wakes | Mix misses | 99.9th percentile render | Longest packet gap |
| --- | ---: | ---: | ---: | ---: |
| Normal | 70 | 6 | 1.915 ms | 71.306 ms |
| Above normal | 12 | 2 | 0.755 ms | 36.483 ms |
| Pro Audio | 0 | 0 | 0.253 ms | 11.160 ms |

PaxTrack now requests Pro Audio scheduling on the common render worker for physical, silent and injected output. It shows the active policy in Outputs. If the request fails, it continues at normal priority. This single comparison does not establish how a particular driver, venue computer or other workload will behave.

In the [previous scheduled build](../Evidence/Endurance/BeforeViewsF-build.txt), all six delayed wakes overlapped increases of 21.004 to 31.996 ms in the process pause counter. A [second extraction of that build](../Evidence/Endurance/BeforeViewsQuick-build.txt) logged [five late timer wakes in 30 seconds](../Evidence/Endurance/BeforeViewsQuick.txt), each overlapping 23.732 to 41.235 ms of additional reported pauses. There were also two unpaced misses in its [mixer stress test](../Evidence/Endurance/BeforeViewsMixer.txt) and three at 192 kHz in its [capacity test](../Evidence/Endurance/BeforeViewsCapacity.txt). The operator view test below was added to study how much memory the application requested during those transitions.

A [separate 30-second run of build C](../Evidence/Endurance/QuickC.txt) recorded a 10.479 ms playing callback across which the runtime reported a 10.420 ms increase in process-wide garbage collection pause time. The timings overlap. The logs do not prove a cause for any other late buffer. Verify that the equipment has adequate headroom under the intended workload before venue use.

## Changes between views

A [diagnostic on the previous view code](../Evidence/Endurance/ViewBaseline.txt) cycled through Tracks, Mixer, Arrange, Stage and Outputs twelve times each with 24 mono lanes playing to the same private eight-channel sink. The older implementation built new controls on each visit. It requested 651,123,304 bytes of managed memory in total during the 60 measured changes. The process reported 352.402 ms of cumulative collection pauses during the timed interval.

PaxTrack now keeps the active song's operating views while their content remains valid. It reuses the fader scale drawing and preserves the width of the song list when a wider view covers it. Hidden pages receive no display updates. Old button and slider events are ignored. Edits, a different song, layout changes, disarming or an emergency stop cause the necessary controls to be rebuilt. The output view can only be retained during an already reviewed session.

The [release run](../Evidence/Launcher/verify-views.txt) requested 36,343,920 bytes during the same measured workload, a 94.4% reduction from the baseline. Cumulative pauses during that interval were 16.653 ms. It logged no late buffers or over-budget playing callbacks. The time to dispatcher idle had one high outlier of 812.783 ms on Stage. This metric includes waiting for other work in the UI queue and can exceed the time until a view appears.

A [second run with the same application](../Evidence/Endurance/ViewsTrial.txt) measured 36,170,144 bytes, a 4.503 ms peak to dispatcher idle for Stage and one late timer wake. The wait coincided with a 25.024 ms increase in the process pause counter. Reducing allocations did not eliminate timing variation.

The test measures after a visit to each view, so initial construction is excluded. Managed allocation counts bytes allocated over time, including a 270 ms settling interval per switch. It is not a peak memory measurement. The switch timer stops at the first dispatcher idle after layout. Different machine load and process pauses can affect those numbers. The [diagnostic source](../Tests/Desk/Views.cs) also checks scroll restoration, fader and mute state, visibility, hidden input, a second song, the stage window, compact layout and panic. All use the private sink.

## Large set round trip

The [release DLL test](../Evidence/SetScale/Large.txt) generated six four-minute items. Each used 24 distinct mono files, a separate click bus and one repeated 60-second section. A physical ZIP64 backup held all 144 WAVs and the set document in 6,635,579,873 bytes. Reopening the imported copy produced a fresh ID and matching remaining metadata. Preflight checked 6,635,528,352 bytes before and after transfer. The unpaced restored mix delivered 86,400,000 frames and 4,320,000 exact sample comparisons, one per lane at the midpoint of each 10 ms block. There were zero clips. Three of 180,000 direct mixer calls exceeded the 10 ms block duration in this run. The harness invokes the mixer as fast as possible on its main thread, outside the scheduled audio worker. Two previous runs had [thirteen](../Evidence/SetScale/BeforeViews.txt) and [zero](../Evidence/SetScale/BeforeScheduling.txt) over-budget calls. This variation should be considered alongside the real-time measurements.

An [earlier test](../Evidence/SetScale/BeforeLarge.txt) produced a larger ZIP with DEFLATE for these signals and recorded eight over-budget calls during unpaced playback. Large backups now store WAVs without compression. Reusing cleared buffers reduced first-pass managed scan allocations from 47,918,488 to 10,429,688 bytes in the two runs. Each run removed only its own hash-verified test media after verification.

## Build and archive checks

A [separate source extraction](../Evidence/Rebuild/Suite.txt) passed the standard suite including read-only endpoint discovery. The [comparison](../Evidence/Rebuild/Compare.txt) matched 67 build inputs and all 244 release files byte for byte. The [dependency audit](../Evidence/Distribution/Inputs.txt) compared 239 unchanged runtime files with the selected entries in the pinned runtime packs, the upstream license copies, the native bridge and the source headers.

The independent build's [two-minute rehearsal](../Evidence/Rebuild/Realtime.txt) and [condensed six-item service](../Evidence/Rebuild/Condensed.txt) both ended with zero late buffers, slow renders and clips. Its [60 view changes](../Evidence/Rebuild/Views.txt) allocated 36,045,176 bytes in total and recorded zero late buffers. The [mixer](../Evidence/Rebuild/Mixer.txt) and [capacity checks](../Evidence/Rebuild/Capacity.txt) recorded no over-budget calls during unpaced rendering. The [adapter check](../Evidence/Rebuild/Adapter.txt) reported no unexpected pressure events on either 30-second discard run. These results coexist with the timing events in other runs on this workstation.

[Negative launcher cases](../Evidence/Distribution/Guard.txt) returned exit code 2 for a partial extraction and 64 for an unknown switch. A [manifest check](../Evidence/Distribution/PackageGuard.txt) rejected an additional file and a modified document in isolated fixtures. [Screen checks](../Evidence/Distribution/Screens.txt) cover the offline review and local guide references. The [evidence check](../Tools/Check-Evidence.ps1) cross-checks the included logs and screen digests against the release. It [rejected an earlier endurance result](../Evidence/Distribution/EvidenceGuard.txt) when the recorded application hash differed. The ZIP hashes and archive comparisons are generated in `Evidence\Portable` on the packaging workstation.

## Component measurements

| Test | Evidence |
| --- | --- |
| [Mixer](../Evidence/Mixer/soak.txt) | 15 groups. Sixteen synchronized stems and 2,000 seeded range trials. The unpaced one-hour simulation used 24 stems, click, 16 outputs, 337,500 pulls and 1,800 wraps. The warm render path had zero recorded allocations or budget misses. The measured 99th percentile was 0.1067 ms for 512 frames. |
| [Audio adapter](../Evidence/Audio/Extended.txt) | 21 checks. Discovery read seven eligible Windows endpoint formats without opening streams. A 24-stereo-stem, eight-output discard run delivered 1,440,000 frames in 30.004 s with zero pressure events or mixer overruns. Peak render time was 1.479 ms. An injected delay and empty queue produced one slow fill and one late pull. Other tests cover 44.1 and 96 kHz virtual clocks, invalidation, blocked startup, panic in flight and mute isolation. |
| [Capacity and response](../Evidence/Capacity/results.txt) | 64 stereo sources mixed to 16 identical stereo pairs. All 32 channels stayed aligned at seven sample rates from 32 to 192 kHz. Each rate ran 2,000 unpaced 10 ms pulls on the harness main thread, with zero warm allocations. One of 14,000 pulls exceeded 10 ms, reaching 13.1666 ms at 48 kHz. The 99th percentile was 0.4005 ms at 48 kHz and 1.4581 ms at 192 kHz. Another diagnostic was active during this test. |
| [Packet timing](../Evidence/Capacity/results.txt) | On a real-time 10 ms discard clock, 100 measurements per control gave median times of 10.155 ms from Play to the first active packet, 10.516 ms from muting one pair to its silence and 10.387 ms from Stop to silence. Panic returned in 0.558 ms with no later packets. These measurements exclude UI, drivers, hardware and acoustic delay. |
| [Library](../Evidence/Library/verification.txt) | 276 checks across 13 groups. Cancellation before work, during transfer and before commit in both directions. WAV format variants, malformed input, interrupted document commit, damaged backups, tampered archives, and four three-minute items with ten mono stems and 345.60 MB of unique PCM. This workstation decoded FLAC, MP3, M4A, AAC and WMA synthetic files. |
| [Pitch and tempo](../Evidence/Processing/Checks.txt) | 4,958 assertions. Worst frequency error on 220 isolated tones was 0.0009 cents. The largest peak displacement among 540 pulses was 13 source frames, about 0.27 ms at 48 kHz. These are signal measurements. Complex music and listening quality require a separate rehearsal. |
| [Set review](../Evidence/Preflight/checks.txt) | 1,134 assertions. A 17-song, 385-reference test scanned about 96 MiB of unique files using 641,760 bytes of managed allocations on the scanning thread. Also tested canceled scans and reopened handles. |
| [Stage status](../Evidence/Stage/checks.txt) | 867 assertions and JSON Schema checks, including 750 predictions compared with actual mixer boundaries, opt-in, local permissions, stale file rejection and forced publisher exit. The reference reader rejects unexpected command fields. |

The component harnesses ran on the installed .NET 10 runtime. Their individual logs record machine and runtime details. The integrated application uses the runtime it ships with.

## Screens

[Browse 21 screens offline](../Review.html). Files 01 through 17 and 21 are 96-DPI PNG renders of the running WPF visual trees from the isolated launcher tests. Files 18 through 20 are direct Windows captures from the [normal launcher pilot](../Evidence/Distribution/Operator.txt) in a fresh test copy of the same binary. All used synthetic signals and private endpoints. Each capture was limited to the application surface.

| Player view | Additional views |
| --- | --- |
| [Tracks](../Evidence/Screenshots/01-Tracks.png) | [1280 × 720](../Evidence/Screenshots/05-Laptop.png), [980 × 620](../Evidence/Screenshots/06-Compact.png), [1820 × 1024](../Evidence/Screenshots/07-Wide.png) |
| [Mixer](../Evidence/Screenshots/02-Mixer.png) | [Per-stem routing](../Evidence/Screenshots/13-Route.png) |
| [Arrangement](../Evidence/Screenshots/03-Arrange.png) | [Song settings](../Evidence/Screenshots/14-Settings.png) |
| [Stage](../Evidence/Screenshots/04-Stage.png) | [Separate confidence display](../Evidence/Screenshots/12-StageWindow.png) |
| [Output selection](../Evidence/Screenshots/08-Outputs.png) | [Arm confirmation](../Evidence/Screenshots/09-Review.png), [scheduled test output](../Evidence/Screenshots/21-Timing.png) |
| [Sets](../Evidence/Screenshots/10-Sets.png) | [Interruption recovery](../Evidence/Screenshots/11-Recovery.png) |
| [Marker and cue](../Evidence/Screenshots/15-Marker.png) | [Compact settings](../Evidence/Screenshots/16-CompactSettings.png), [840 x 520](../Evidence/Screenshots/17-SmallWindow.png) |
| [Normal launch](../Evidence/Screenshots/18-FirstOpen.png) | [Playing with a mute](../Evidence/Screenshots/19-Playing.png), [restored import](../Evidence/Screenshots/20-ImportedSet.png) |

## Boundaries

The clock and render measurements do not determine driver, converter, cable, speaker, monitor or acoustic latency. No physical Windows output was initialized, and no audible check was performed. A connected interface, unplugging real hardware, actual Windows suspend and recovery, multi-display placement, external-drive removal, power failure, the 64 GiB backup limit and a real PaxCue consumer remain unverified. Real musical material can expose time-stretch or phase artifacts absent from synthetic tests. The local status contract and reference reader provide a starting point for an independently approved receiver.

Keep a hardware mute and a fallback plan. Validate the equipment, check every output and rerun the intended set on the actual venue rig before relying on this preview.
