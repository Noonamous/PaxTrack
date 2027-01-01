# Audio output

## Before a rehearsal

Leave output disarmed while building a set. The local discard clock runs the same mixer and meters without opening a Windows audio stream. It makes no sound. A moving meter alone does not establish a physical connection.

For an actual rehearsal, first isolate the venue mix and turn down the monitor chain. Stop transport. Check the selected endpoint, its available channels and every send. On a two-channel interface, a stereo music send occupies both channels. Independent click or guide monitoring requires a separate send. One possible split is mono music on 1 and click plus guide on 2, provided the console routes 2 only to the musicians. Keep both off if that separation is uncertain.

Confirm the downstream console, interface mixer, Windows speaker configuration and any enhancements before arming. A Windows speaker position can feed an LFE channel, a processed surround bus or a driver downmix. Channel numbers alone cannot establish which physical jacks are isolated. Confirm the path on an isolated rig at low level before using a venue system. Retain an independent hardware mute.

If the device disappears or stops accepting data, PaxTrack revokes output. Stop transport, fix the connection, rescan and check routing before a new arm. A system default output change never triggers an automatic move in PaxTrack. [Microsoft device invalidation guidance](https://learn.microsoft.com/en-us/windows/win32/coreaudio/recovering-from-an-invalid-device-error) and [endpoint selection](https://learn.microsoft.com/en-us/windows/win32/coreaudio/getting-the-default-device-endpoint-for-stream-routing).

## Supported choices

| Setting | Behavior |
| --- | --- |
| Output | One explicitly selected, active Windows render endpoint in WASAPI shared mode. No exclusive lock, aggregate devices, ASIO or network transport. |
| Channels | 1 to 32, addressed in the order the shared engine exposes. The channel mask may be unspecified. Stereo sends need both adjacent channels. |
| Shared format | 32–192 kHz at the exact Windows mix rate. IEEE 32-bit float or signed little-endian 16-, 24- or 32-bit PCM with at least 16 valid bits. Devices outside these bounds are omitted. |
| Engine | 48 kHz interleaved float. Native 48 kHz bypasses rate conversion. The final stage clears non-finite samples and clamps values to full scale. |
| Discovery | Reads the endpoint ID, friendly name, active state, data flow and mix format. A fresh check of identity, channel count, rate and speaker mask precedes opening. |

The adapter uses the reported mix format unchanged. It adds no automatic speaker mapping or Windows sample-rate converter. Device and system processing downstream still apply. [GetMixFormat](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-getmixformat) and [WAVEFORMATEXTENSIBLE](https://learn.microsoft.com/en-us/windows/win32/api/mmreg/ns-mmreg-waveformatextensible).

For other sample rates, a 96-tap windowed-sinc filter shares one rational sample cursor across all channels. Each channel has its own sample history. A four-term Blackman–Harris window and normalized phase coefficients reduce aliasing. Common rates use exact phases. Unusual ratios use at most 2,048 phase intervals. The converter adds 48.5 engine frames of delay, about 1.01 ms. [Window terminology](https://docs.scipy.org/doc/scipy/reference/generated/scipy.signal.windows.blackmanharris.html).

## Timing and faults

- **LatencyMs** reports the WASAPI stream maximum plus converter delay. Discard reports zero device latency and uses 10 ms scheduling intervals. Measure the complete signal path separately. [GetStreamLatency](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-getstreamlatency).
- **PeakRenderMs** measures the longest completed callback including rate conversion. It excludes device writes and wait time before the callback. Interruptions during a callback can raise the measured time.
- In **Outputs**, the scheduling label reports the current render thread's registration. **Pro Audio** is a Windows scheduling class. It requires no additional device or content service. **Standard scheduling** indicates that the Windows multimedia registration is unavailable. Hover over **Late buffers** to see delayed pulls and above-budget fills separately.
- **Dropouts** counts indications of pressure. A callback exceeded its packet duration, a device queue was empty after longer than one buffer plus 1 ms, or discard missed at least two 10 ms deadlines. A single packet contributes at most one such count. Audible glitches can occur without a count and a count can occur without a glitch. Check the separate fault message too.
- A live render decision taking over 250 ms, no endpoint progress for 500 ms, invalid padding or an audio error stops the session. A blocking driver can delay teardown. Output stays revoked and another session cannot take over until the owner thread exits.
- **Panic** revokes delivery and requests stop and reset. The worker checks again before releasing a pending packet and can mark it silent. Software cannot recall sound already in downstream hardware. [WASAPI reset behavior](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-reset).

When the runtime starts in Interactive mode, playback requests SustainedLowLatency for this process and returns to Interactive when playback stops or pauses. Existing non-interactive policies are left alone. This is a runtime hint. Windows can still suspend a thread and the runtime can still collect memory. No system-wide power, clock, volume or process-priority settings are changed.

The extended service test records elapsed callback times in preallocated 0.01 ms buckets. It logs any intervals over their audio duration, including the process-wide collection pause change across each interval. This timing is diagnostic only. The first 32 overruns can have detailed records, while all contribute to the total. A late wake-up before rendering can increase the host pressure count without making the render itself run long. A coincident collection does not by itself establish the cause of a delay.

## Implementation

`Source/Audio/AudioHost.cs` owns one render thread and one session. Construction is silent. The caller pauses transport before changing outputs. For a hard jump, pause, change position, call `Flush()` to clear the queue and filter history, then resume only if the session is healthy. User edits that change gains can update the mixer without stopping. For synchronous controls, never call the host from inside its render delegate.

The real endpoint receives a silent initial buffer and event-driven fills on the owner thread. Windows chooses the capacity. Each fill queries the queue depth before claiming space and pairs every successful buffer acquisition with one release. Every output worker requests the Windows Pro Audio multimedia scheduling class, including the private rehearsal timer and the in-memory test endpoint. A successful registration applies only to the worker, and that worker releases it when the session closes. If Windows declines, the normal priority fallback remains available. The desk retires the silent timer when rehearsal pauses, stops or reaches the end. A reviewed physical session stays open until disarmed, so changing songs cannot silently select a different device. [IAudioClient initialization](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient-initialize), [render buffers](https://learn.microsoft.com/en-us/windows/win32/coreaudio/rendering-a-stream) and [multimedia scheduling](https://learn.microsoft.com/en-us/windows/win32/api/avrt/nf-avrt-avsetmmthreadcharacteristicsw).

Discard uses a private [Windows waitable timer](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-createwaitabletimerexw). Short delays are caught up in bounded pulls. Pauses exceeding roughly a quarter second reset the scheduling deadline to prevent a burst of advances after sleep. No system timer settings, device levels or mute states are changed.

The optional timer comparison uses `& .\Tests\ClockProbe\Verify.ps1` in PowerShell 7 on Windows. The harness runs three threads with identical private timers and actual mixer work for ten minutes. The only requested scheduling differences are Normal, AboveNormal and Normal with a Pro Audio registration. It has no device factory or Windows audio sink implementation. [Run log](../Evidence/ClockProbe/Paired.txt)

All adapter logic is original C#. The COM identifiers, method order and native structure layouts describe Windows system interfaces. This component adds no third-party runtime package, SDK binary, audio driver or sample library.

## Reproduce the isolated checks

From the project root with the .NET 10 SDK on Windows, run the following in PowerShell.

```powershell
. .\Tools\Environment.ps1
.\Tests\Audio\Verify.ps1 -Scan -Extended
```

`-Scan` adds a read-only query of active endpoint metadata on two apartment types. Without it the suite skips Windows endpoint discovery. The only clients initialized and started are in-memory test doubles and the local discard clock. The test assembly connects these doubles to the same stream setup, packet, event, flush and teardown code as the application. The extended check also runs a 24-stem synthetic stereo load through the real mixer and the discard clock. It never arms a physical endpoint.

See [the extended run](../Evidence/Audio/Extended.txt) for raw timing, injected failures, real-time pressure counts and source hashes. These measurements describe this machine during that run. Hardware opening, physical channel isolation, actual unplug behavior, end-to-end latency, long services with an interface, wake behavior and venue acoustics remain unverified.
