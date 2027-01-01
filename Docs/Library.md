# Sets, stems and recovery

## Before rehearsal

1. Choose audio you own or have permission to use. Export each mono or stereo stem from the same starting point. Keep leading silence. Leave the original recordings somewhere safe.
2. Prefer matched WAV files for timing-critical work. FLAC is also a good choice when the Windows decoder is available. Check the first and last transients before trusting alignment across files.
3. Import into the intended set. PaxTrack writes an independent working copy of every stem. Set the correct roles and monitor routes for guide and click, check mutes and review the arrangement before arming.
4. Export a fresh `.paxtrack` file after preparing the set. Store a copy on another local disk. Import it once as a separate set and check the audio before travelling. The package contains audio, mix settings and notes. Share it only where your permissions allow.

## Audio formats

The built-in reader accepts little-endian RIFF WAVE with one continuous data region, 8–192 kHz, one or two channels, and up to 30 minutes per stem. It reads 8-, 16-, 24- and 32-bit integer PCM and 32- or 64-bit float, including extensible WAV headers. RF64, surround files and compressed WAV need conversion before import. Non-finite samples and extreme values above 16 times full scale are rejected.

Local FLAC, MP3, M4A, AAC and WMA use available Windows Media Foundation decoders. Codec support varies by system, especially on Windows N editions. The app requests a local file byte stream with socket initialization disabled. No external converter or decoder is shipped. Lossy encoders and decoders can add lead-in and padding. In the synthetic tests, a one-second, 48,000-frame source returned 48,128 frames from AAC and 49,664 from WMA. Use matched PCM sources if precise starts and endings matter.

PCM is converted to 48 kHz interleaved 32-bit float. Both channels share one sample clock. For non-native rates, a windowed sinc filter limits aliasing and the result rounds to the nearest whole frame. The importer does not normalize gain, trim silence or align transients. The working copy requires about 11.52 MB per mono minute or 23.04 MB per stereo minute. Plan for working memory, processed audio, copies and backups.

## What is saved

The library uses one folder per set. Local files and folders on a standard Windows drive are supported. The tested volume was NTFS. Network shares, alternate data streams, links and offline placeholders are refused.

| Relative path | Purpose |
| --- | --- |
| `<set-id>/set.json` | UTF-8 `paxtrack.set/1` envelope containing the structured set and a SHA-256 checksum of its JSON payload. |
| `<set-id>/Audio/<sha256>.wav` | Managed PCM. The name covers the entire WAV, including the header. Repeated imports of identical data inside this set share one file. |
| `<set-id>/Backups/*.json` | Up to twelve recent metadata snapshots. The initial save includes a recovery copy. |
| `<set-id>/.writer` | A small file used for exclusive access during a commit. |

A set may hold up to 256 songs. A song may contain 64 stems, 512 section markers and 512 arrangement steps with 1–32 total passes each. Markers use original 48 kHz frame offsets, starting at zero and increasing strictly. A song can run up to 30 minutes before arrangement repeats. An individual set document is limited to 8 MiB. Saved settings include logical channel assignments. Opening a set never grants output, playback or integration permission.

## Recovery

Manual and automatic saves use the same procedure. The app flushes a temporary document to disk and replaces the committed document with a backup of the previous revision. An unchanged save consumes no history. Another writer changing the document after it was opened causes a conflict instead of silently overwriting that revision.

If the current document is missing or damaged, the newest readable backup is offered automatically on open. Check the recovery notice and save the recovered version. A newer, incompatible format stays intact. **Restore previous** loads the last different snapshot and saves the replaced revision to history. If no revision is readable, the library reports the damaged set and leaves it in place.

The snapshots share working audio. They cannot restore a deleted recording. Missing or damaged stems should be replaced from the originals, or recover the full set from a portable backup. Reimport of identical content can repair a damaged working file. The old bytes are retained as `.damaged-*.bin`. Removing a stem from a song does not erase its underlying audio. A process interruption may leave an ignored `.pending` file or `.import-*` folder. Keep a full backup before any manual cleanup.

## Portable format

A `.paxtrack` package is a single-disk ZIP containing the current `set.json` and exactly the referenced managed WAVs. It omits local history, device selection and source paths. Export uses a new filename and refuses to replace an existing file. Audio in one package is limited to 64 GiB before compression. For a set containing more than 512 MiB of unique WAVs, the player stores those WAV entries verbatim to keep export time and space predictable. For smaller sets it uses fast DEFLATE compression. Metadata stays compressed in both cases. Budget the full WAV size plus working space. On a drive that limits individual files to 4 GiB, a larger export will fail. Use a suitable local drive.

The transfer screen reports progress by uncompressed audio bytes and file count. Choose **Cancel** or press Esc to abandon an unfinished transfer. The worker checks cancellation between blocks, before replacing the temporary output with a finished archive, and before publishing a restored set. A current disk operation can finish first. Once a completed file or set has been committed, that output is kept. Existing backups and the source set remain intact.

Import validates the document, entry names, declared and actual lengths, WAV headers, sample data and fingerprints. Only expected asset names are written to a staging folder. Successful import publishes a fresh set identifier, so importing again makes a separate copy. The checksums detect damage. Packages are unencrypted and carry no proof of who created them.

## Verification and references

From the project root in PowerShell, run the library tests with the project environment. Temporary fixtures stay under `Tests/Library`. The tests generate only silence, impulses and isolated tones. They do not open audio endpoints.

```powershell
. .\Tools\Environment.ps1
dotnet run --project .\Tests\Library\Library.csproj -c Release
```

See [the recorded test run](../Evidence/Library/verification.txt). A test child exits during an actual save and a new library instance opens the result. This covers process interruption. The library tests include a small valid ZIP64 directory fixture and cancellation at the start, in the middle of a file and before commit. A [separate large-file test](../Evidence/SetScale/Large.txt) created and imported a physical 6.64 GB ZIP64 file with 144 distinct WAVs, then verified the restored samples and repetitions. Power loss, damaged disks, external-drive removal and the full 64 GiB limit remain unverified.

- The WAV reader follows Microsoft's [RIFF layout](https://learn.microsoft.com/en-us/windows/win32/xaudio2/resource-interchange-file-format--riff-) and [WAVEFORMATEXTENSIBLE definition](https://learn.microsoft.com/en-us/windows/win32/api/mmreg/ns-mmreg-waveformatextensible).
- The Windows decoder uses [MFCreateFile](https://learn.microsoft.com/en-us/windows/win32/api/mfapi/nf-mfapi-mfcreatefile), [MFStartup](https://learn.microsoft.com/en-us/windows/win32/api/mfapi/nf-mfapi-mfstartup) and the [Media Foundation source reader](https://learn.microsoft.com/en-us/windows/win32/api/mfreadwrite/nf-mfreadwrite-mfcreatesourcereaderfrombytestream). The FLAC fixture follows [RFC 9639](https://www.rfc-editor.org/rfc/rfc9639.html).
- Storage uses [.NET FileStream.Flush](https://learn.microsoft.com/en-us/dotnet/api/system.io.filestream.flush?view=net-10.0), [File.Replace](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.replace?view=net-10.0) and the [ZIP specification](https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT).
