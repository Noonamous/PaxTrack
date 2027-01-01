# Keeping the Mac port in step

The Windows project stays the source of truth. Nothing under `Source`, `Tests`, `Docs` or `Tools` was changed for the Mac, and the Mac build never writes there.

**Shared, compiled from the Windows files as they are:** `Source/Core`, `Source/Mixer`, `Source/Preflight`, `Source/Work`, `Source/Library` (except two files), `Source/Stage` (except one), `Source/Processing`, `Source/Audio/OutputRate.cs` and `Source/Desk/PlaybackLatency.cs`. `Mac/Core/Core.props` lists them. A change there reaches the Mac at the next build.

**Paired:** the files below have a Mac counterpart that was matched by hand to one exact Windows version. After updating the Windows sources, run

```
python Mac/Tools/drift.py
```

It names every Windows file that changed. Compare it with its counterpart, carry the change over, run `Mac/Tools/test.sh`, then record the new state with `--accept`. The desk files keep the Windows structure and names, so an ordinary diff of a pair shows only platform differences.

**Mac only:** `Mac/App/Desk/Compat.cs` (WPF names on Avalonia), `Mac/App/Desk/Menus.cs` (menu bar), `Mac/App/System/Cocoa.cs` (AppKit services), `Mac/App/Verification/MacChecks.cs` and `MacFixtures.cs`, `Mac/Core/MacNative.cs`, `Mac/Native/PaxMac.c` and `.h`, `Mac/Tests/Input`, `Mac/Tests/Audio/SimulatedAudio.cs`, `Mac/Tests/Library/PathRules.cs` and `Mac/Tools`.

| Windows file | Mac file | Windows SHA-256 | Difference |
| --- | --- | --- | --- |
| `Source/App.cs` | `Mac/App/App.axaml.cs` | `415dd84013fe833db13de77e43bbdd2be6abe9abb5e708f8b8b419d43e91dae9` | Paths, startup, exit codes, session notices |
| `Source/PaxTrack.csproj` | `Mac/App/PaxTrack.csproj` | `e878a5de6863e25397972e933a3701c93e9b5c4650ac0d490d0e69157b5844f7` |  |
| `Source/Desk/Theme.xaml` | `Mac/App/Desk/Theme.axaml` | `cea3f9d7c8949562a13927d9b6adb51c496677c2441edca758ac9c02c914e7e3` | Same styles in Avalonia selectors |
| `Source/Desk/Arrangement.cs` | `Mac/App/Desk/Arrangement.cs` | `86c8e7ad1c4c6213b64cbbff195aa8796b475627079de6259f9e33851e117b25` |  |
| `Source/Desk/ConsoleView.cs` | `Mac/App/Desk/ConsoleView.cs` | `d8ecb54a5723c9aa846dd76308db09f17f862675de7f19091a156867d2d669da` |  |
| `Source/Desk/Desk.cs` | `Mac/App/Desk/Desk.cs` | `8260d29db9628b9124a0e68765a4a3a0c725bd736f847181d3e77e4ec8cfc4ac` |  |
| `Source/Desk/Icons.cs` | `Mac/App/Desk/Icons.cs` | `c756318729adbf12c75aef9d1245351b0a349b607f9421a779f3031c168ad461` |  |
| `Source/Desk/OutputView.cs` | `Mac/App/Desk/OutputView.cs` | `16fcb11d408611bf04a3a3cc43166de631094c9f6ac8f360267d8727f9f9049a` | Mac wording |
| `Source/Desk/Panels.cs` | `Mac/App/Desk/Panels.cs` | `18f67af4f4628f01983042b1703665df07c999b5981575cd1f6ecfc4cc8651ac` | Focus after layout |
| `Source/Desk/Preparation.cs` | `Mac/App/Desk/Preparation.cs` | `f417ae06a8f6911546cbcd375e3197e732f0db78fe70505f5a65b6b2edd8caee` |  |
| `Source/Desk/Safety.cs` | `Mac/App/Desk/Safety.cs` | `52f508b1fd8d3873fd4cbc9faa44ac03e4e8175e3c0de5c60209cf7aad865ae4` |  |
| `Source/Desk/Session.cs` | `Mac/App/Desk/Session.cs` | `35d1ffbf718cdc08533d525e7c00df1e2c2c82ca0468bcdc8415dac4074a4f13` | Async file panels |
| `Source/Desk/SetsHelp.cs` | `Mac/App/Desk/SetsHelp.cs` | `9fce92041a15b1b6f14f5d6191fdeeda928fd06ec7fa215f9d63699ee57a9217` | Mac wording |
| `Source/Desk/Shell.cs` | `Mac/App/Desk/Shell.cs` | `ff598a6595dec0a13f1c0bb1afd36cd79e75c0da7e95c2ee514527d4e197653e` | Native window buttons, Command key, Finder drops |
| `Source/Desk/SignalViews.cs` | `Mac/App/Desk/SignalViews.cs` | `54ae95460a8e6420c6a490b8602489007a374015e1d5d5ac5b9ac265b5593362` |  |
| `Source/Desk/StageView.cs` | `Mac/App/Desk/StageView.cs` | `ce626850d2e65d59446735245638544e90afa44fc7180014b3fcbcd815d0b810` | Independent stage window, full screen |
| `Source/Desk/StemTools.cs` | `Mac/App/Desk/StemTools.cs` | `8cd631af909294f449f7002aa1993485725b97ff8047bd163f5416072a21654d` | Async file panels |
| `Source/Desk/Tracks.cs` | `Mac/App/Desk/Tracks.cs` | `d7da7b0b0315409522ea30126e37cb67af5ca832d03b700067a8f9abb74eb4f3` | Pinch zoom, Control-click |
| `Source/Desk/Transport.cs` | `Mac/App/Desk/Transport.cs` | `0a29fc74829053c95ab35c1938cd2c34dafe6f0c92f4e0d4d18dd156094b325c` |  |
| `Source/Desk/Ui.cs` | `Mac/App/Desk/Ui.cs` | `e03e803220d03eb63f652c338defd308d44a9fb0c7120663838c57674f7072ac` |  |
| `Tests/Desk/Scenarios.cs` | `Mac/App/Verification/Scenarios.cs` | `c25841dd0613f7cffee262aaf1c31b0964cbd38db82263def36928aa7cf715f6` |  |
| `Tests/Desk/Service.cs` | `Mac/App/Verification/Service.cs` | `4be65abf40e97752feccb6c54a37a34ef7e4241a3da70ed3894e944738eee29d` |  |
| `Tests/Desk/Timing.cs` | `Mac/App/Verification/Timing.cs` | `4646e7d88caccb3550630de955d28ace929b8192443e0b1c34bb24f70b390cfc` |  |
| `Tests/Desk/Verification.cs` | `Mac/App/Verification/Verification.cs` | `88336c3fa65105829b4cb8cc5677b2a9a11e0a2c974b55242b2db7b93828b37f` |  |
| `Tests/Desk/Views.cs` | `Mac/App/Verification/Views.cs` | `c601d84ae59f424e72c25f3a3ca04ca341d4ffb03a4df4bf7e9cc366b1b4577a` |  |
| `Source/Library/LocalFiles.cs` | `Mac/Core/LocalFiles.cs` | `b1a8c1bf66c0fd154b5137d926561f2e6308e3feceb4ebe8df4b54813d6f0143` | POSIX paths, links, volumes, owner-only modes |
| `Source/Library/MediaSources.cs` | `Mac/Core/MediaSources.cs` | `553de9851ddff92d056a1b41e1cc1be0365d3481641f4a00cc3e50e73400de76` | AudioToolbox instead of Media Foundation |
| `Source/Stage/StageFiles.cs` | `Mac/Core/StageFiles.cs` | `3769bd7c947e4531e8b2439fa2427dac0c56d18439172a33894f128b4d30102c` | Owner-only modes instead of NTFS access lists |
| `Source/Audio/AudioHost.cs` | `Mac/Core/AudioHost.cs` | `83fcd320334a128291795bd799d1bb679ff65540ada167952c28b914686a8a2b` | Same session rules. Real-time thread policy |
| `Source/Audio/DiscardSink.cs` | `Mac/Core/DiscardSink.cs` | `14952e61587079a4c00ef935de7ceab9e5aa906e27b4bb0967d69c1c28aa9167` | Plain timed wait instead of a waitable timer |
| `Source/Audio/WasapiSink.cs` | `Mac/Core/CoreAudioSink.cs` | `b4ec4f1aae8a3c215c598f58cd749fc75d9d891181d8452c14f49e9a7441b123` | CoreAudio IOProc with a lock-free queue |
| `Source/Audio/WasapiAbi.cs` | `Mac/Core/CoreAudio.cs` | `296898873a5b33df8adf9b6dc42e2e58707338fcb6969b508d921d3773de02d1` | CoreAudio property access |
| `Source/Audio/DeviceFormat.cs` | `Mac/Core/CoreAudio.cs` | `a3c14e2cf804e605c1854857624e5798c4049f5288557030cfeffe6a6235887c` | CoreAudio always takes 32-bit float |
| `Source/Processing/Bridge.cpp` | `Mac/Native/Stretch.cpp` | `de31d353db9b87f18c66ffee0fd57d3cfcb471b83b3136191ae1bc804d79ff80` | Includes the Windows file unchanged |
| `Tests/Audio/Program.cs` | `Mac/Tests/Audio/Program.cs` | `0bbe6dbfc94de9284c1bd7d8ab384b3f5f89cb0fafb5117a457c1547e8f6981c` | Simulated CoreAudio devices |
| `Tests/Stage/Program.cs` | `Mac/Tests/Stage/Program.cs` | `ec2466cfed8157ae3e7ea9599a8a03d492231c3198437752d470f9751d967de6` |  |
| `Tests/Stage/ReadOnlyStage.cs` | `Mac/Tests/Stage/ReadOnlyStage.cs` | `1a63c165f2457576ae27338ccc9b82e40077f23bfd00ea9496e508b63cd69c1c` |  |
| `Tests/Library/CompressedTests.cs` | `Mac/Tests/Library/CompressedMac.cs` | `17a95d56179153bdeb47d2cbb24704e697fcd5e0d14c841770810935254f5267` | AudioToolbox fixtures |
| `Tests/SetScale/Program.cs` | `Mac/Tests/SetScale/Program.cs` | `bc1501cd25246f63a72ac94903a1f3b74f0ab5b20543f31aae45e15831a55a7b` | Scratch path only |
