# PaxTrack 0.1.0: source, Windows preview and Mac alpha 1

PaxTrack plays a worship team’s own multitrack recordings. The Mac version: built and checked on Windows. **It has never been run on a Mac** by its makers unless its own release notes say so, and it has no Apple signature.

This adds the source for something already released. The released files haven't changed.

## What it's the source of

Release: [paxtrack-v0.1.0-windows-preview.1](https://github.com/Noonamous/Pax-Suite-Releases/releases/tag/paxtrack-v0.1.0-windows-preview.1)

| Released file | SHA-256 | Does this source make it? |
|---|---|---|
| `PaxTrack-0.1.0-preview-win-x64.zip` | `f796d362bd7361499ff282f490882b82702f0f3086b967eda66e93c78b6ab683` | Built again from this source’s ZIP: **all 259 program, library and notice files are the same**. The package’s own `START HERE.txt` and file list aren’t here. |

Release: [paxtrack-v0.1.0-macos-alpha.1](https://github.com/Noonamous/Pax-Suite-Releases/releases/tag/paxtrack-v0.1.0-macos-alpha.1)

| Released file | SHA-256 | Does this source make it? |
|---|---|---|
| `PaxTrack-0.1.0-alpha.1-macOS-arm64-trial.zip` | `8e6cf08bbfe1f42b7b24ed184b6e4cfc27c5eb20f548f9f0664f7a068e3fdbe4` | See below |
| `PaxTrack-0.1.0-alpha.1-macOS-x64-trial.zip` | `5febde082d7011ee417fcfaf5a87dbeb04f2e3b48b16804efb65e3c64ff48750` | See below |

For Mac, 27 of the 28 files in the original ZIP come out the same. The program itself isn’t identical: it holds the commit and the name of the folder it was built in, and its seal follows from those. With the original commit set (see *Build it*), only that folder name and what follows from it still differ. This was traced in the Apple silicon file; the Intel one differs in the same places. The released ZIPs hold the original app with two corrected guides beside it.

Original commit: `4f6b34198b15368b96ff3ec8507f640005d9b8e9`. That history stays private, so this starts with one commit.

## Build it

**Windows:** see `Docs/Build.md`. You need the .NET 10 SDK, PowerShell 7 and the Visual Studio C++ tools. Build from the ZIP, not from Git, to get the released files.

**Mac**, on Windows with Git Bash or on a Mac. On Windows, set `ZIG` to Zig’s program first.

```sh
bash Mac/Tools/build-native.sh
python Mac/Tools/package.py osx-arm64   # or osx-x64
```

The ZIPs go to `Build/Mac/Packages`. To write the original commit into the program in place of the new one, set the environment variable `SourceRevisionId` to it first.

## Check it

On Windows: `bash Mac/Tools/build-native.sh win-x64`, then `bash Mac/Tools/test.sh parts`. Result: all nine groups passed, 195 checks. The window tests (`test.sh desk`) and the Windows tests in `Docs/Build.md` were **not run** for this.

## Left out or changed

- `HANDOFF.md`

- `Docs/Build.md`: one sentence that named a folder on our computer.
- `Mac/README.md` mentions `MAC-HANDOFF.md`, an internal note that isn’t here.

Every other file is exactly the one in the original commit. `SOURCE-RELEASE.md` and `.gitattributes` are new.

## Licence

MIT: see `LICENSE`. The names Pax and PaxTrack, the dove, and the logos and icons aren't part of that permission. They're here so the app builds as released. Give a changed version its own name and picture. Parts made by others keep their own licences, which are in this source.
