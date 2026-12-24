# Working with the source

## Build the managed runtime

From the repository root, use the .NET 9 SDK. The [project](../runtime/godot/wa2.csproj) pins Godot.NET.Sdk 4.5.1 and YamlDotNet 18.1.2. The first build needs access to those packages through NuGet or an existing package cache.

```sh
dotnet build runtime/godot/wa2.csproj --configuration ExportRelease
```

This compiles the C# assembly with Godot's export configuration. It does not launch Godot, open a profile, or produce a macOS application. The public code includes the supporting C# classes and omits the development fixture launcher. The data validator compares header digests so the source does not embed the original binary headers.

## Run the artwork checks

On macOS, install [uv](https://docs.astral.sh/uv/) and run these commands from the root. Dependencies are declared in the scripts. The tests use synthetic fixtures in temporary directories. The inventory command separately validates the UI cropping catalogue.

```sh
uv run --python 3.12 tools/enhanced_art_store_check.py
uv run --python 3.12 tools/enhanced_art_store_usage_check.py
uv run --python 3.12 tools/enhanced_art_cache_reader_check.py
uv run --python 3.12 tools/enhanced_art_lazy_runtime_check.py
uv run --python 3.12 tools/enhanced_art_ui_inventory.py
```

The checks exercise pinning, eviction, corruption handling, read-only cache access, and delayed inference initialization. They do not measure inference quality, frame timing, or audio playback.

## Source map

| Area | Start here |
| --- | --- |
| Scenario execution and waits | [CoreScheduler.cs](../runtime/godot/script/CoreScheduler.cs), [Wa2EngineMain.cs](../runtime/godot/script/Wa2EngineMain.cs) |
| Profiles and restoration | [PlayerProfile.cs](../runtime/godot/script/PlayerProfile.cs), [Wa2GameSav.cs](../runtime/godot/script/Wa2GameSav.cs) |
| Game resources | [TrialAssets.cs](../runtime/godot/script/TrialAssets.cs), [TrialResourceLoader.cs](../runtime/godot/script/TrialResourceLoader.cs) |
| Artwork and text | [EnhancedArtwork.cs](../runtime/godot/script/EnhancedArtwork.cs), [EnhancedVectorText.cs](../runtime/godot/script/EnhancedVectorText.cs), [shaders](../runtime/godot/shader) |
| Lookup and study | [EnhancedLookup.cs](../runtime/godot/script/EnhancedLookup.cs), [lookup worker](../tools/enhanced_lookup_worker.py), [EnhancedAnki.cs](../runtime/godot/script/EnhancedAnki.cs) |
| Audio and movies | [48 kHz composer](../experiments/godot_audio), [rate adapter](../runtime/native/audio_rate_adapter), [WMV patch](../tools/wmv_packet_timebase.py) |
| Resource metadata | [route indexes](../runtime/godot/data), [upscaler and crop registries](../research/enhanced) |

## What a playable build still needs

The integrated app uses Godot 4.5.1 .NET on macOS arm64. This repository contains the runtime source. The following integration work and resources are outside the public build.

1. **Project and scenes.** The prepared Godot project, setup scene, main scene, animation resources, bus layout, and export presets are separate. The [pinned Godot source](https://github.com/dorakyuraduang/whitealbum2-Android/tree/4fc5a89274d9d0dcfcb2e39ead92353ef1422c4c) documents the starting layout. The Enhanced setup uses `NativePlayerSetup` to establish the session before loading the main scene. Prepared scenes use virtual `.wa2tex` and `.wa2wav` references that resolve through the archive loader.
2. **Native libraries.** The two audio extensions contain their own SCons build files and profiles. The integration uses godot-cpp at `27d9dd23c83871e0619fca5dc2cddfbfd69e926a`, separate Debug and Release bindings, and an external WMV addon with FFmpeg. The native build helpers expect separate dependency archives and generate local build records. A full application export also needs the matching binaries, extension selectors, signing, and packaging configuration.
3. **Game installation.** The original Japanese game archives and matching installation files are required at runtime. The resource catalogues contain identifiers, bounds, and validation hashes. Supply originals separately and keep them outside Git.
4. **Enhanced services.** The integrated build sets `wa2/enhanced`, `wa2/enhanced_workspace`, and `wa2/enhanced_uv` for its environment. Use local paths and provision the helpers' declared dependencies before offline use. Neural inference reads model weights and matching provenance records from local storage. Vector text, dictionary lookup, and English display require separately provisioned fonts, dictionaries and deconjugation data, or validated translation catalogues. The integrated packaging workflow also checks the English catalogues and native build records. Those inputs and the application packager are excluded.

## Local data and network use

The game keeps profiles, saves, settings, generated artwork, and screenshots under its application data directory by default. Dictionary lookup reads a local Memento database. Optional note creation uses a local AnkiConnect endpoint. If pronunciation audio is requested, the word and reading are sent to JapanesePod101. Treat note templates, database paths, API keys, media, and diagnostic logs as private.

Use a separate development profile when testing changes to save files or cache management. For bug reports, share a minimal reproduction and remove identifying details. Keep personal data and game resources out of commits and issue attachments.
