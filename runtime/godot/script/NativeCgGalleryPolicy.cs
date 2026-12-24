// SPDX-License-Identifier: MIT
// Independently authored from the bounded Base gallery policy observations.
// Pure gallery policy: no renderer, animation, sound, I/O or profile writes.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;

/// <summary>
/// Policy for the authenticated Base 14-page CG catalog. Source-equivalent in
/// the normal domain where CG flag zero is zero; arbitrary edited/corrupt SYS
/// state is not qualified. This class does not decide title-mode admission.
/// </summary>
public static class NativeCgGalleryPolicy
{
    public const int PageCount = 14;
    public const int CardsPerPage = 12;
    public const int GroupCount = PageCount * CardsPerPage;
    public const int MaximumVariantsPerGroup = 10;
    public const string AuthenticatedCatalogSha256 =
        "3e11239c0de9698e40540bbdd824aa2137b736cf4fc07f000cff9ddde807eac9";

    public enum CardKind { Empty, Locked, Unlocked }
    public enum LockedChapter { Ic, Cc, Coda }

    /// <summary>A read-only snapshot; the supplied catalog and flags are untouched.</summary>
    public sealed record CardState(
        CardKind Kind, int ThumbnailId, IReadOnlyList<int> EligibleVariants)
    {
        public bool Visible => Kind != CardKind.Empty;
        public bool CanOpen => Kind == CardKind.Unlocked;
    }

    public readonly record struct PageWindow(int First, int Last)
    {
        public bool Contains(int page) => page >= First && page <= Last;
        public int Clamp(int page) => Math.Clamp(page, First, Last);
    }

    /// <summary>
    /// Direction is the original page-transition selector: previous +1,
    /// next -1 and a direct tab 0. It specifies no timing or visual equation.
    /// Changed false also means no page-change cue should be requested.
    /// </summary>
    public readonly record struct PageRequest(int Page, int Direction, bool Changed);

    private static readonly IReadOnlyList<int> NoVariants = Array.AsReadOnly(Array.Empty<int>());
    private static readonly CardState EmptyCard = new(CardKind.Empty, 0, NoVariants);
    private static readonly CardState LockedCard = new(CardKind.Locked, 0, NoVariants);

    /// <summary>
    /// Evidence-domain diagnostic only. Do not turn an edited nonzero flag0
    /// into a new per-frame UI exception. Original helpers scan padded zero
    /// cells too; positive-ID filtering below relies on the normal zero flag.
    /// </summary>
    public static bool IsSupportedFlagZero(byte flagZero) => flagZero == 0;

    /// <summary>
    /// Read a current authenticated group in its source table order.
    /// Group visibility follows the browser's first-cell check. A member is
    /// earned for any nonzero CG byte, including values other than one.
    /// </summary>
    public static CardState ReadCard(IReadOnlyList<int> group, Func<int, byte> readCgFlag)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(readCgFlag);
        if (group.Count == 0 || group[0] == 0) return EmptyCard;

        var eligible = new List<int>(group.Count);
        foreach (int id in group)
            if (id > 0 && readCgFlag(id) != 0)
                eligible.Add(id);
        if (eligible.Count == 0) return LockedCard;

        // The original browser uses the fixed first thumbnail for ordinary
        // groups, even if a later member is the one that earned the card.
        // Only these two exact first IDs select the first earned thumbnail.
        int thumbnail = group[0] is 210300 or 210400 ? eligible[0] : group[0];
        return new CardState(CardKind.Unlocked, thumbnail, Array.AsReadOnly(eligible.ToArray()));
    }

    /// <summary>Chapter category only; resource/atlas selection belongs to the caller.</summary>
    public static LockedChapter PlaceholderForPage(int page) =>
        page < 3 ? LockedChapter.Ic : page < 9 ? LockedChapter.Cc : LockedChapter.Coda;

    /// <summary>
    /// lowerPagesEnabled must be supplied from the separately qualified
    /// installation-plus-SYS0 predicate. Upper pages depend on SYS5 != 0;
    /// this helper does not rename that flag as a completion milestone.
    /// </summary>
    public static PageWindow EligiblePages(bool lowerPagesEnabled, int sys5) =>
        new(lowerPagesEnabled ? 0 : 3, sys5 != 0 ? 13 : 8);

    /// <summary>Direct current/ineligible tabs produce a no-op request.</summary>
    public static PageRequest SelectPage(int currentPage, int requestedPage, PageWindow pages)
    {
        int current = pages.Clamp(currentPage);
        if (!pages.Contains(requestedPage) || requestedPage == current)
            return new PageRequest(current, 0, false);
        return new PageRequest(requestedPage, 0, true);
    }

    public static PageRequest PreviousPage(int currentPage, PageWindow pages)
    {
        int current = pages.Clamp(currentPage);
        int previous = current == pages.First ? pages.Last : current - 1;
        return new PageRequest(previous, +1, previous != current);
    }

    public static PageRequest NextPage(int currentPage, PageWindow pages)
    {
        int current = pages.Clamp(currentPage);
        int next = current == pages.Last ? pages.First : current + 1;
        return new PageRequest(next, -1, next != current);
    }

    /// <summary>
    /// Optional startup/evidence validation, not a per-frame operation. The
    /// caller supplies the existing catalog; this class embeds no second one.
    /// Ten signed little-endian cells per row reproduce the retained original
    /// table, zero-padding the scaffold's shorter rows without sorting them.
    /// A false result is not permission to reinterpret an unfamiliar catalog.
    /// </summary>
    public static bool CatalogMatchesAuthenticated(IReadOnlyList<int[]> catalog)
    {
        if (catalog == null || catalog.Count != GroupCount) return false;
        var bytes = new byte[GroupCount * MaximumVariantsPerGroup * sizeof(int)];
        for (int group = 0; group < GroupCount; group++)
        {
            int[] row = catalog[group];
            if (row == null || row.Length > MaximumVariantsPerGroup) return false;
            for (int variant = 0; variant < row.Length; variant++)
            {
                if (row[variant] < 0) return false;
                int offset = (group * MaximumVariantsPerGroup + variant) * sizeof(int);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, sizeof(int)), row[variant]);
            }
        }
        return string.Equals(Convert.ToHexString(SHA256.HashData(bytes)),
            AuthenticatedCatalogSha256, StringComparison.OrdinalIgnoreCase);
    }
}
