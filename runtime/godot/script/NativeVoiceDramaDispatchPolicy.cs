// SPDX-License-Identifier: MIT
// Independently authored from retained Special source, not an audio service.
// SOURCE CANDIDATE ONLY: no I/O, engine, timer, profile, renderer or playback.
using System;

public static class NativeVoiceDramaDispatchPolicy
{
    // Exact signed DWORD table4beed0, authenticated24-byte retained packet.
    // These are public40f4f0 IDs, not filenames or a claim about chapter seek.
    private static readonly int[] GroupPublicIds = { 80, 81, 82, 83, 84, 85 };
    public const string GroupIdTableSha256 =
        "3c8b6ba84e263bb18be051fa881a8497ab021b75c201c71d0b1eac34f203634a";

    public enum RequestKind
    {
        StartGroup,
        StartLegacyCatalogNeedsResolution,
        RetireSelection
    }

    // Original current tuple is selected row4bf2d0 plus mode snapshot4bf32c.
    // It is NOT a (group,chapter) pair. Groupa6fde8 is fixed by the invocation.
    public readonly record struct Selection(int Chapter, int ModeSnapshot)
    {
        public static Selection None => new(-1, -1);
    }

    public readonly record struct Request(
        RequestKind Kind, int PublicId, int Group, int Chapter,
        int RawDuration, Selection NextSelection)
    {
        // Exact public40f4f0 call fields after ID/duration. They are caller
        // numbers only; writer, gain, loop and resource consumers need joins.
        public int RawArgument3 => 1;
        public int RawArgument4 => 255;
        public int RawArgument5 => 1;
        public int RawArgument6 => 0;
        public bool HasResolvedGroupId => Kind == RequestKind.StartGroup;
    }

    public static int PublicIdForGroup(int group)
    {
        if ((uint)group >= GroupPublicIds.Length)
            throw new ArgumentOutOfRangeException(nameof(group));
        return GroupPublicIds[group];
    }

    public static Request Decide(int group, int chapter, Selection current,
        int rawA6fffc, int raw4bf380, int rawA6fe70)
    {
        // Reuse separately authenticated6x7/24-row domain; no zero padding
        // becomes a valid chapter and no Japanese title is synthesized.
        _ = NativeVoiceDramaPolicy.ChapterAtlasRow(group, chapter);
        var next = new Selection(chapter, rawA6fe70);
        if (current.Chapter == -1)
        {
            // Exact42aaff..42ab2b admission; actual live initialization of
            // these globals remains a separate host/source qualification.
            if (rawA6fffc != 0 || raw4bf380 != 0 || rawA6fe70 != 0)
                return new(RequestKind.StartGroup, PublicIdForGroup(group),
                    group, chapter, 0, next);

            // The source instead traverses4beff8 then4beef8 here. Their
            // current Special tables are not admitted by this candidate.
            // PublicId=-1 is an unresolved marker, NEVER a playback request.
            return new(RequestKind.StartLegacyCatalogNeedsResolution, -1,
                group, chapter, 0, next);
        }

        // Exact42abd2 compares BOTH row and current mode snapshot. Merely
        // clicking the same chapter is insufficient for the retirement path.
        if (current.Chapter == chapter && current.ModeSnapshot == rawA6fe70)
            return new(RequestKind.RetireSelection, -1, group, chapter,
                60, Selection.None);

        // Exact42ac19..42ac32 jumps to the group table even if all three
        // raw admission globals above happen to be zero at this later request.
        return new(RequestKind.StartGroup, PublicIdForGroup(group),
            group, chapter, 60, next);
    }

    public static int ResolveQualifiedLegacyMappedId(int alreadyMappedId, int sys135)
    {
        // Exact caller42ab3b..42ab7c only. This does not qualify either raw
        // catalog table or prove that its branch occurs in a Voice invocation.
        return alreadyMappedId == 21 && sys135 != 0 ? 35 : alreadyMappedId;
    }

    // Setup4297f8 and cleanup42a104 call406a30(120). No seconds or mixer
    // interpretation is assigned; the current source packet has not joined it.
    public const int RawSetupRetirementArgument = 120;
    public const int RawCleanupRetirementArgument = 120;
}
