# Third-party notices

## WA2 Godot port

Copyright 2026 WA2 Godot port contributors.

The porting code used here comes from the [Godot branch at revision 4fc5a89](https://github.com/dorakyuraduang/whitealbum2-Android/tree/4fc5a89274d9d0dcfcb2e39ead92353ef1422c4c). The scope of that version is recorded in [PORTING_CODE.md](runtime/godot/PORTING_CODE.md), its [NOTICE](runtime/godot/NOTICE), and the [Apache License, Version 2.0](runtime/godot/LICENSES/Apache-2.0.txt). Paths in the upstream scope refer to the upstream repository.

[UPSTREAM.json](runtime/godot/UPSTREAM.json) records original Git blob identifiers for the adapted files. Changes include Japanese resource loading, motion and shader behavior, save handling, menu controls, audio integration, presentation, and project configuration. Additional UI adapters marked Apache-2.0 retain that license. Godot-generated shader code is covered by the [Godot license](runtime/godot/LICENSES/Godot-MIT.txt).

## Native extensions and dependencies

The [WMV timestamp patch](tools/wmv_packet_timebase.py) includes a small portion of the [WMV addon](https://github.com/dorakyuraduang/whitealbum2-Android/tree/4fc5a89274d9d0dcfcb2e39ead92353ef1422c4c/addons/wmv_video) under its [MIT license](runtime/godot/LICENSES/WMV-addon-MIT.txt). The patch supplies the packet time base before decoder initialization.

Godot, godot-cpp, .NET, YamlDotNet, FFmpeg, Python packages, and separately obtained model weights have their own licenses. Check the applicable versions and distribution requirements before packaging binaries. Memento rule data imported locally remains subject to its own license. No dictionaries or rule data are bundled here.

## Game and demonstration image

The software licenses cover source code and applicable documentation. They grant no rights to the game, trademarks, scripts, translations, images, audio, movies, fonts, dictionaries, or other third-party content shown in the demonstration screenshot. The image illustrates in-game dictionary lookup. Obtain game and optional resources separately from authorized sources.
