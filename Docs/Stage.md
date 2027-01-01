# Local stage display, version 1

PaxTrack can publish a small status file for a local confidence display or a future PaxCue reader. The file is a one-way display contract. It has no channel for commands, acknowledgements, connections or remote control. There is no background service. PaxCue and other applications remain unchanged.

## Operator guide

1. Open a song in **Stage**. The built-in display and its optional stage window work without file sharing.
2. Review the song title, section names and guide text for the entire set. Only share material that local operators and displays may see. These are free-text fields, so a name or a private detail typed into a cue would also be shared.
3. Choose **Share cues**, review the scope and the full file location, then choose **Share locally**. The file appears at `Data\Stage\status-v1.json` under this copy of PaxTrack. A separate receiver needs its own operator approval and an explicit path to this file.
4. Choose **Stop sharing** to revoke the feed. Closing the app, changing sets or pressing Panic also revokes it. Playback pause and normal transport stop keep sharing enabled for the set and report stationary status. Every launch starts with sharing off.

Sharing never arms an output, starts a song, transmits audio, triggers a presentation or changes the mix. In a silent rehearsal, the frame clock and stage information still advance. A receiver can distinguish this using the `armed` flag.

## Access and failure behavior

The feed requires a local NTFS volume. PaxTrack creates the Stage directory with protected Windows permissions for the current user. It rejects UNC paths, links, offline placeholders, a folder with broad inherited access, an unrelated file occupying the output name or a second publisher. It leaves existing folder permissions unchanged. The account can share the file with its other local processes. This is neither encryption nor proof of who wrote a file. Use a trusted local folder and account. Do not sync or publish this directory.

The projection includes the current guide cue only. Set notes, rehearsal notes, source keys, stem names, audio, file references, device names, credentials and saved identifiers are excluded. The publisher uses a new random session token on each explicit enable. This identifier orders display samples and conveys no authority.

The desk samples the mixer's published cursor. A bounded, latest-only queue carries an immutable projection to a background worker. The worker writes UTF-8 without a byte-order mark to a new file in the same folder, closes it and renames it into place. Output updates are capped at eight per second. Unchanged status receives an approximately one-second heartbeat while the desk is running. Sequence gaps are allowed. Expiry is measured from observation time, so a delayed write cannot extend an old cue's lifetime. This feed is for human-readable displays. Its timing is unsuitable for sample-accurate synchronization.

On an I/O failure the feed stops and surfaces an error independently of audio playback. It never retries an enable on its own. A successful disable removes the active file. A crash or a file held by an incompatible reader may leave a stale status file or a temporary file. The two-second freshness rule prevents a conforming receiver from treating stale status as current. Expiration does not erase data. Ignore all temporary files. A later explicit enable with exclusive ownership clears a recognized previous v1 snapshot before providing new data.

## Contract

[JSON Schema](stage-v1.schema.json) describes the complete field list. [Example](stage-example.json) uses fixed, intentionally expired timestamps. The payload is a single object of up to 65,536 bytes. Each required field appears exactly once. Unknown fields and versions must be rejected. A breaking change requires a new protocol version and filename.

| Envelope field | Meaning |
|---|---|
| `protocol`, `version` | Exactly `paxtrack.stage` and integer `1` |
| `session`, `sequence` | A per-enable lowercase 32-hex UUID and a monotonically increasing positive integer |
| `observedAt`, `expiresAt` | UTC timestamps with milliseconds and a trailing Z, exactly two seconds apart |
| `display` | The following projection |

| Display fields | Meaning |
|---|---|
| `song`, `section`, `cue` | Current title, section name and plain guide text. Cue may be empty. |
| `nextSection`, `nextReason` | Predicted next region or null at the end. Reasons are described below. |
| `transport`, `armed` | One of `stationary`, `countIn`, `playing`, `ended`. Armed reports the host's output state independently of motion or signal level. |
| `sourceFrame`, `sourceFrames`, `sourceRate` | Position and original duration in 48,000 Hz source frames. Position can move backwards. Arrangement duration can differ from source duration. |
| `tempo`, `bpm`, `beatsPerBar`, `beat` | Playback speed ratio, adjusted beats per minute, meter and current one-based beat within a bar. A source interval in seconds is frames divided by 48,000. Divide again by tempo for its playback duration. |
| `countRemaining` | Count-in beats still to sound, including the beat in progress. Zero outside count-in. The source cursor waits during a count-in. |
| `step`, `pass`, `passes` | One-based program step, current pass and total passes for that step. Step is null while auditioning an omitted source section. |
| `queuedStep`, `sectionLoop` | One-based pending step or null and the effective section-hold state. A queued jump wins over hold and programmed repeats. |
| `rangeStartFrame`, `rangeEndFrame` | Both null or a half-open source range [A, B). While active it takes priority over section holds, jumps and arrangement order. |
| `wraps` | Completed wraps and programmed repeats since cue or reset |

The next-section preview shares its boundary logic with the mixer. The reason `order` advances the program, `repeat` replays a scheduled pass, `hold` stays on the current section, `queue` uses a requested jump and `return` rejoins the program after an omitted section. In A–B mode, `source` advances through an internal marker and `range` wraps to the start. The value `none` means no next section. After an arrangement ends at an intermediate source marker, `section` retains the completed section and `sourceFrame` is that section's exclusive end.

## Receiver example

The standalone [.NET 10 receiver](../Tests/Stage/ReadOnlyStage.cs) has no reference to PaxTrack or to an audio library. Poll the exact file on the operator's computer. Open it for read with `FileShare.ReadWrite | FileShare.Delete`, read one complete object, then close the handle. Accept only supported structure, bounds and cross-field relationships. Reject duplicate keys, unknown members and stale, future or regressing snapshots. Require `observedAt <= now < expiresAt` and a two-second validity interval. Refresh a repeated sequence only if its content is identical. Treat every text field as plain, untrusted display text.

```csharp
var receiver = new ExampleReceiver.ReadOnlyStage();
// On each UI timer tick, using the trusted local path explicitly selected by the operator.
var frame = receiver.Poll(selectedPath);
sectionLabel.Text = frame?.Section ?? "Stand by";
cueLabel.Text = frame?.Cue ?? "";
nextLabel.Text = frame?.NextSection ?? "";
```

Clear the view on null or after expiry, even if the last read looked valid. Never trigger an action, open a path or interpret markup from the file. No production PaxCue reader is included or assumed.

## Verification and references

Run `Tests\Stage\Verify.ps1` from the repository root with PowerShell 7.4 or later and the .NET 10 SDK. The checks use synthetic silence and the mixer's metronome in memory. They compare section predictions with actual rendered transitions at five tempo ratios, test consent and private ACLs, inject a receiver lock, poll during replacement and terminate a disposable publisher process to exercise restart and expiry. See [results](../Evidence/Stage/checks.txt) and the [captured synthetic snapshot](../Evidence/Stage/observed-v1.json). Physical audio, venue displays and an actual PaxCue receiver remain unverified.

The file uses [RFC 8259 JSON](https://www.rfc-editor.org/rfc/rfc8259), a UTC subset of [RFC 3339 timestamps](https://www.rfc-editor.org/rfc/rfc3339) and [JSON Schema 2020-12](https://json-schema.org/draft/2020-12). The implementation follows the .NET documentation for [private directory creation](https://learn.microsoft.com/en-us/dotnet/api/system.io.filesystemaclextensions.create?view=net-10.0), [protected access rules](https://learn.microsoft.com/en-us/dotnet/api/system.security.accesscontrol.objectsecurity.setaccessruleprotection?view=net-10.0), [bounded channels](https://learn.microsoft.com/en-us/dotnet/core/extensions/channels), [same-folder file moves](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.move?view=net-10.0) and [file sharing](https://learn.microsoft.com/en-us/dotnet/api/system.io.fileshare?view=net-10.0).
