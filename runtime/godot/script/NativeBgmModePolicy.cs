// SPDX-License-Identifier: MIT
// Independently authored from retained Base music-mode caller/data observations.
// SOURCE CANDIDATE ONLY: no renderer, clock, audio, I/O or profile mutation.
using System;
using System.Collections.Generic;

/// <summary>
/// Ordinary two-page Base music policy. The host supplies the authenticated
/// 63 positive IDs in their exact retained table order; the original table's
/// final zero is padding, not a 64th ordinary track. Installation availability
/// is supplied separately; an arbitrary edited SYS/profile is not qualified.
/// </summary>
public static class NativeBgmModePolicy
{
    public const int CatalogCount = 63;
    public const int RowsPerPage = 32;
    public const string Source64CellSha256 =
        "608f2cbbc2fad72cb3cd73fd95e85875f23ae4343567703da52a77543673d046";

    // Exact original ordinal remap for page0 when both installation predicates
    // a730b4/a730b8 are zero. Current bundled Base supplies true instead.
    private static readonly int[] NonBundledPage0 = {
        1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14,
        15, 16, 17, 18, 19, 20, 22, 23, 24, 25, 26, 27, 28
    };

    public enum RowKind { Hidden, Locked, Earned }
    public enum CommandKind { None, Start, Stop }

    public readonly record struct RowState(RowKind Kind, int CatalogOrdinal, int CatalogId)
    {
        public bool Visible => Kind != RowKind.Hidden;
        public bool CanActivate => Kind == RowKind.Earned;
    }

    public readonly record struct Selection(int Page, int Row)
    {
        public static Selection None => new(-1, -1);
        public bool Exists => Page is 0 or 1 && Row is >= 0 and < RowsPerPage;
    }

    /// <summary>
    /// Source command request only. Start corresponds to M(id,duration,1,255,1,0)
    /// and Stop to406d00(duration); backend/helper equivalence is a separate gate.
    /// Apply NextSelection at the original pre-command position. An audio failure
    /// must remain visible; this class does not catch it or manufacture success.
    /// </summary>
    public readonly record struct Activation(
        CommandKind Kind, int PlaybackId, int RawDuration, Selection NextSelection);

    public readonly record struct PageRequest(int Page, int Direction);
    private static readonly RowState HiddenRow = new(RowKind.Hidden, -1, 0);

    public static bool SetupRequestsSys134(Func<int, int> readSys)
    {
        ArgumentNullException.ThrowIfNull(readSys);
        // Retained428453..428480 calls405320(134,1); the actual writer and
        // profile custody remain the host's responsibility, not this predicate.
        return readSys(104) != 0 && readSys(163) != 0;
    }

    public static int CatalogOrdinal(int page, int row, bool bundledIc)
    {
        if (page is < 0 or > 1 || row is < 0 or >= RowsPerPage) return -1;
        if (page == 0)
        {
            if (!bundledIc) return row < NonBundledPage0.Length ? NonBundledPage0[row] : -1;
            return row < 31 ? row : -1;
        }
        return 31 + row;
    }

    public static RowState ReadRow(IReadOnlyList<int> catalog, int page, int row,
        bool bundledIc, Func<int, int> readSys)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(readSys);
        int ordinal = CatalogOrdinal(page, row, bundledIc);
        if (ordinal < 0 || ordinal >= catalog.Count) return HiddenRow;
        // Source removes the last bundled first-page track entirely until134,
        // including its input and label, rather than drawing a locked row.
        if (bundledIc && page == 0 && row == 30 && readSys(134) == 0) return HiddenRow;
        int id = catalog[ordinal];
        if (id <= 0) return HiddenRow;
        bool earned = id == 21
            ? readSys(121) != 0 || readSys(135) != 0
            : readSys(100 + id) != 0;
        return new(earned ? RowKind.Earned : RowKind.Locked, ordinal, id);
    }

    public static int PlaybackId(int catalogId, Func<int, int> readSys)
    {
        ArgumentNullException.ThrowIfNull(readSys);
        return catalogId == 21 && readSys(135) != 0 ? 35 : catalogId;
    }

    public static Activation DecideActivation(IReadOnlyList<int> catalog, int page,
        int row, bool bundledIc, Func<int, int> readSys, Selection selected)
    {
        RowState target = ReadRow(catalog, page, row, bundledIc, readSys);
        if (!target.CanActivate) return new(CommandKind.None, -1, 0, selected);
        if (selected.Exists && selected.Page == page && selected.Row == row)
            return new(CommandKind.Stop, -1, 60, Selection.None);
        return new(CommandKind.Start, PlaybackId(target.CatalogId, readSys),
            selected.Exists ? 60 : 0, new(page, row));
    }

    public static int PreviewOrdinal(IReadOnlyList<int> catalog, int currentPage,
        int hoveredRow, bool bundledIc, Func<int, int> readSys, Selection selected)
    {
        RowState hover = ReadRow(catalog, currentPage, hoveredRow, bundledIc, readSys);
        if (hover.CanActivate) return hover.CatalogOrdinal;
        // Source uses the retained selected row/page as text fallback, even if
        // its page is not currently displayed. It is not the backend current ID.
        if (!selected.Exists) return -1;
        int ordinal = CatalogOrdinal(selected.Page, selected.Row, bundledIc);
        return ordinal >= 0 && ordinal < catalog.Count ? ordinal : -1;
    }

    public static int FooterOrdinal(IReadOnlyList<int> catalog, int currentPlaybackId)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (currentPlaybackId == -1) return -1; // source explicitly hides footer
        int wanted = currentPlaybackId == 35 ? 21 : currentPlaybackId;
        for (int i = 0; i < catalog.Count; i++)
            if (catalog[i] == wanted) return i;
        // Original helper4283c0 scans its padded64 table. Preserve its result
        // domain rather than silently treating an unknown current ID as row0.
        return wanted == 0 ? 63 : 64;
    }

    public static PageRequest PreviousPage(int page) => new(page == 0 ? 1 : 0, +1);
    public static PageRequest NextPage(int page) => new(page == 0 ? 1 : 0, -1);
}
