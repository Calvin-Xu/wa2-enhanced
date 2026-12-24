// SPDX-License-Identifier: MIT
// The fixed legacy name is only a projection. Native interpreter snapshots
// validate complete names and resource hashes before this field is consumed.
using System;
using System.IO;

public static class SceneScriptIdentity
{
    public const int FieldBytes = 8;

    public static byte[] Encode(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64)
            throw new InvalidDataException("Scene script name extent");
        var field = new byte[FieldBytes];
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] == '\0' || name[i] > 127)
                throw new InvalidDataException("Scene script name encoding");
            if (i < FieldBytes) field[i] = (byte)name[i];
        }
        return field;
    }

    public static string Restore(byte[] field, string validatedName)
    {
        byte[] expected = Encode(validatedName);
        if (field == null || field.Length != FieldBytes)
            throw new InvalidDataException("Scene script field extent");
        for (int i = 0; i < FieldBytes; i++)
            if (field[i] != expected[i])
                throw new InvalidDataException("Scene script field disagrees with interpreter");
        // Never load a resource by a truncated name or choose a prefix match.
        return validatedName;
    }
}
