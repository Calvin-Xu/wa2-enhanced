// SPDX-License-Identifier: MIT
// Resources are virtual handles into the user's archives, never exported pixels.
using Godot;
using System;

public partial class TrialResourceLoader : ResourceFormatLoader
{
    public override string[] _GetRecognizedExtensions() => new[] {"wa2tex", "wa2wav"};
    public override string _GetResourceType(string path) =>
        path.EndsWith(".wa2tex", StringComparison.OrdinalIgnoreCase) ? "Texture2D" :
        path.EndsWith(".wa2wav", StringComparison.OrdinalIgnoreCase) ? "AudioStreamWAV" : "";
    public override bool _HandlesType(StringName type) =>
        type == "Texture2D" || type == "ImageTexture" || type == "AudioStream" || type == "AudioStreamWAV" || type == "Resource";
    public override Variant _Load(string path, string originalPath, bool useSubThreads, int cacheMode)
    {
        try { return TrialAssets.Load(path); }
        catch (Exception ex) { GD.PushError($"Direct resource {path}: {ex}"); return (int)Error.FileCorrupt; }
    }
}
