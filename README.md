# WHITE ALBUM2 Enhanced

![Japanese dictionary lookup inside WHITE ALBUM2 Enhanced, with a second lookup open over the first definition](docs/images/japanese-dictionary-lookup.png)

An unofficial native runtime for the Japanese edition of **WHITE ALBUM2** on Apple silicon Macs. It uses Godot and C# to read the original game archives, with optional tools for studying Japanese and rendering artwork at higher resolutions.

**Source release.** You can compile the managed runtime and run the cache tests from this repository. Building a playable app still requires the prepared Godot scenes, native extensions, and additional integration data described in the [developer guide](docs/development.md). Game files must be supplied separately.

## Reading and playback

- **Japanese lookup.** Hold Shift over a word in the dialogue, backlog, or transcript. Look up a word inside a definition, as shown above, or send a card to Anki with the line, voice, and scene.
- **Transcript.** Follow the conversation in a separate window, replay lines, and display matching English text alongside Japanese when an English catalogue is configured.
- **High-resolution rendering.** Use vector text with ruby, Lanczos scaling, or neural upscaling. Background preparation and offline batches share the same artwork cache.
- **Screenshots.** Press **S** to save the scene and dialogue without the toolbars. Choose AVIF, HEIC, WebP, or PNG in Enhanced Settings with **⌘,**.
- **Story navigation.** Check read progress on a route chart across Introductory Chapter, Closing Chapter, Coda, and Extended Edition. The base game and Special Contents use separate save profiles.

The runtime also covers the digital novels, voice dramas, CG gallery, music room, and scene replay. Some original effects, timing, and route histories have only partial verification.

## Fonts for high-resolution Japanese text

**FOT-Seurat Pro M** is the closest match we found for the original Japanese dialogue. Enhanced renders glyphs from the outlines of two [Fontworks Seurat Pro (スーラ Pro)](https://lets.fontworks.co.jp/fonts/87) fonts while preserving the game's spacing, line breaks, and ruby placement.

| Use | Font | OpenType filename |
| --- | --- | --- |
| Dialogue | FOT-Seurat Pro M | `FOT-SeuratPro-M.otf` |
| Ruby (furigana) and most title menu labels | FOT-Seurat Pro DB | `FOT-SeuratPro-DB.otf` |

**Why Pro?** We compared six weights against 81 fullwidth characters from the game's bitmap fonts, keeping a common origin and baseline. M gave the closest match for dialogue. Some kanji have different shapes in **Pro** and **ProN**. Of 154 kanji we compared, 146 were closer to Pro, six were closer to ProN, and two tied. We got the same result in the base game and Special Contents. DB gave the best fit for ruby, though the original ruby weight remains uncertain.

**Setup on macOS.** Supply licensed copies of the fonts separately. The [renderer](runtime/godot/script/EnhancedVectorText.cs#L161-L206) checks `~/Library/Application Support/WA2 Native/enhanced/fonts/` first, then `~/Library/Fonts/`. Both tested files are version 1.200. The renderer checks the exact filenames and [SHA-256 hashes](runtime/godot/script/EnhancedGlyphStore.cs#L14-L17) and falls back to the original bitmap for unavailable glyphs.

[Generating the full glyph cache offline](runtime/godot/script/EnhancedVectorText.cs#L591-L598) also requires `WA2NumericReconstruction.otf` in the app's fonts folder. This separate custom font supplies dates, slot numbers, and the dialogue brackets `『』`. None of the font files are included here.

## Try the source

With the .NET 9 SDK installed, compile the C# library from the repository root.

```sh
dotnet build runtime/godot/wa2.csproj --configuration ExportRelease
```

For a quick check with [uv](https://docs.astral.sh/uv/), run the artwork store tests. They use temporary files and require no game installation, GPU, or model weights.

```sh
uv run --python 3.12 tools/enhanced_art_store_check.py
```

The [developer guide](docs/development.md) maps the code, lists the other checks, and explains which resources stay local.

## Credits and licensing

Based in part on the [WA2 Godot port](https://github.com/dorakyuraduang/whitealbum2-Android/tree/4fc5a89274d9d0dcfcb2e39ead92353ef1422c4c). Independent code is [MIT licensed](LICENSE). The covered Godot port files retain their [Apache 2.0 license](runtime/godot/LICENSES/Apache-2.0.txt). See [third-party notices](THIRD_PARTY_NOTICES.md) for attribution and scope.

WHITE ALBUM2 and its artwork belong to AQUAPLUS and their respective rights holders. The demonstration screenshot is excluded from the source licenses. This project has no affiliation with or endorsement from AQUAPLUS.
