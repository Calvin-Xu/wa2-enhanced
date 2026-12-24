// SPDX-License-Identifier: MIT
// Independently authored from retained original Base42dac0 callers/data.
// Pure replay catalogue policy; no GUI/audio/clock/profile writes.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;

/// <summary>
/// Exact two-page/twelve-card Base replay policy. The existing native tuple's
/// unused title/script strings are deliberately not turned into direct entries.
/// The host supplies the separately qualified original IC availability predicate;
/// it is not a new SYS flag and is not inferred from the category number.
/// </summary>
public static class NativeSceneReplayPolicy
{
    public const int Pages = 2;
    public const int CardsPerPage = 12;
    public const int CardCount = Pages * CardsPerPage;
    public const string OriginalTable20ByteSha256 =
        "d211871723d0036d984091bff03c38e6e62308ae751a86e370abf2c745a25cea";
    public const string NumericProjectionSha256 = "ee54ffcc6c8d808eb94335ac8cd0d3430b9f7009b50a346e3f7151e399a0b274";
    public const string DispatcherScript = "9999";
    public const int SourceActivationReturn = 5;
    public const int SourceTitleGameKind = 3; //5-2, NOT the selected replay index.
    public const int SourceStopMusicRawDuration = 30;

    public enum CardKind { Empty, Locked, Unlocked }
    public readonly record struct CardState(int Ordinal, int Flag, int ThumbnailId,
        int Category, CardKind Kind, string TexturePath)
    {
        public bool Visible => Kind != CardKind.Empty;
        public bool CanOpen => Kind == CardKind.Unlocked;
        public int ReplayMode => CanOpen ? Ordinal + 1 : 0;
    }
    public readonly record struct PageRequest(int Page, int Direction, bool Changed);
    public readonly record struct EntryRequest(bool Start, int ReplayMode,
        string Script, int RawStopMusicDuration);

    public static bool ValidPage(int page) => page is >= 0 and < Pages;
    public static int Ordinal(int page, int slot) =>
        ValidPage(page) && slot is >= 0 and < CardsPerPage ? page * CardsPerPage + slot : -1;

    /// <summary>
    /// Original42e43a/42f355/42f90d sign-extend the table16-bit cell and test the
    /// returned SYS value for NONZERO. There is no exact-one or guessed bitmask.
    /// Original category0 additionally blocks input if both IC installation
    /// predicates are zero; category2's SYS5 check selects only locked artwork.
    /// </summary>
    public static CardState ReadCard(
        IReadOnlyList<(int, int, string, string, int)> catalog,
        int page, int slot, bool originalIcAvailable, Func<int, int> readSys)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(readSys);
        int ordinal = Ordinal(page, slot);
        if (ordinal < 0 || ordinal >= catalog.Count)
            return new(-1, 0, 0, 0, CardKind.Empty, null);
        var row = catalog[ordinal];
        int thumbnail = row.Item1, category = row.Item2, flag = row.Item5;
        if (thumbnail == 0) return new(ordinal, flag, 0, category, CardKind.Empty, null);
        if (category is < 0 or > 2 || flag is < short.MinValue or > short.MaxValue)
            throw new ArgumentException("Replay catalog is outside the qualified original table");
        bool earned = readSys(flag) != 0;
        bool admitted = earned && (category != 0 || originalIcAvailable);
        if (admitted)
            return new(ordinal, flag, thumbnail, category, CardKind.Unlocked,
                $"tv{thumbnail:D6}.tga");
        string placeholder = category switch {
            0 => "sys_05900.tga",
            1 => "sys_05901.tga",
            _ => readSys(5) != 0 ? "sys_05902.tga" : "sys_05903.tga"
        };
        return new(ordinal, flag, thumbnail, category, CardKind.Locked, placeholder);
    }

    public static PageRequest SelectPage(int current, int requested)
    {
        if (!ValidPage(current)) throw new ArgumentOutOfRangeException(nameof(current));
        return ValidPage(requested) && requested != current
            ? new(requested, 0, true) : new(current, 0, false);
    }
    public static PageRequest PreviousPage(int current)
    {
        if (!ValidPage(current)) throw new ArgumentOutOfRangeException(nameof(current));
        return new(1 - current, +1, true);
    }
    public static PageRequest NextPage(int current)
    {
        if (!ValidPage(current)) throw new ArgumentOutOfRangeException(nameof(current));
        return new(1 - current, -1, true);
    }
    public static EntryRequest Activate(CardState card) => card.CanOpen
        && card.Ordinal is >= 0 and < CardCount
        ? new(true, card.Ordinal + 1, DispatcherScript, SourceStopMusicRawDuration)
        : new(false, 0, null, 0);

    /// <summary>
    /// Required native entry preflight: join the inherited catalog to all24 original
    /// numeric rows without reproducing proprietary label/script string tables.
    /// This validates source values, not current profile, resources or rendering.
    /// </summary>
    public static bool CatalogMatchesOriginalNumericProjection(
        IReadOnlyList<(int, int, string, string, int)> catalog)
    {
        if (catalog == null || catalog.Count != CardCount) return false;
        var bytes = new byte[CardCount * 3 * sizeof(int)];
        for (int i = 0; i < CardCount; i++)
        {
            var row = catalog[i];
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 12, 4), row.Item5);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 12 + 4, 4), row.Item1);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 12 + 8, 4), row.Item2);
        }
        return string.Equals(Convert.ToHexString(SHA256.HashData(bytes)),
            NumericProjectionSha256, StringComparison.OrdinalIgnoreCase);
    }
}
