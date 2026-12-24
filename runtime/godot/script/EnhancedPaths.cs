// SPDX-License-Identifier: MIT
// Generated artwork shares one store; retention is recorded per asset.
using Godot;
using System.IO;

public static class EnhancedPaths
{
    public static string DataRoot => Path.Combine(EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir(), "enhanced");
    public static string DefaultArtworkDirectory => Path.Combine(DataRoot, "artwork");
}
