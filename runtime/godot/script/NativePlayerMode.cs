// SPDX-License-Identifier: MIT
// Product entry-point switch; evaluation launchers leave this disabled.
using Godot;
using System;
using System.Collections;
using System.IO;

public static class NativePlayerMode
{
    public static bool Enabled { get; private set; }

    public static void Begin(PlayerProfile profile)
    {
        // An inherited experiment flag must never start capture, inject state,
        // replace commands or turn a normal player launch into a replay.
        foreach (DictionaryEntry variable in System.Environment.GetEnvironmentVariables())
            if (((string)variable.Key).StartsWith("WA2_", StringComparison.Ordinal))
                SetEnvironment((string)variable.Key, "");
        SetEnvironment("WA2_TRIAL_DATA", profile.DataPath);
        SetEnvironment("WA2_TRIAL_COMPONENT", profile.Component);
        SetEnvironment("WA2_TRIAL_SAVE", profile.SavePath);
        SetEnvironment("WA2_TRIAL_DIRECT_ASSETS", "1");
        SetEnvironment("WA2_NATIVE_PLAYER", "1");
        // Existing adapter plumbing uses these paths. Normal mode suppresses
        // recorder writes and creates neither a timestamped session nor media.
        SetEnvironment("WA2_TRIAL_STATE", profile.DirectoryPath);
        SetEnvironment("WA2_TRIAL_RUN", "diagnostics");
        Enabled = true;
    }

    private static void SetEnvironment(string name, string value)
    {
        // Both readers must agree after .NET has cached inherited variables.
        System.Environment.SetEnvironmentVariable(name, value);
        OS.SetEnvironment(name, value ?? "");
    }

    public static void FlushProfile()
    {
        if (!Enabled) return;
        var engine = Wa2EngineMain.Engine;
        engine?.Prefs?.Save();
        engine?.SysSav?.Flush();
    }
}
