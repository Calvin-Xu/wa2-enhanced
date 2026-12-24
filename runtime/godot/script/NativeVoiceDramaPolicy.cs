// SPDX-License-Identifier: MIT
// Independently authored from exact retained Special selector/player source.
// SOURCE CANDIDATE ONLY. No renderer, clock, I/O, audio or profile mutation.
using System;

public static class NativeVoiceDramaPolicy
{
    public const int GroupCount = 6;
    public const int MaximumChaptersPerGroup = 7;
    public const int CaptionAtlasRow = 3;
    public const string BackgroundResource = "BG_VoiceDrama.tga";
    public const string GroupChapterTableSha256 =
        "426d1ca4bb4ef1d218196e62eadc9cadd890eaa3e35564a7e59c77e14082d5a2";

    // Exact 6x7 source table4bd208, including terminator and padding cells.
    // Padding zero after -1 is never a valid extra chapter.
    private static readonly int[,] ChapterRows = {
        { 0, 1, 2, 3, 4, 5, 6 },
        { 7, 8, 9, 10, 11, -1, 0 },
        { 12, 13, 14, 15, -1, 0, 0 },
        { 16, -1, 0, 0, 0, 0, 0 },
        { 17, 18, -1, 0, 0, 0, 0 },
        { 19, 20, 21, 22, 23, -1, 0 }
    };
    private static readonly int[] SelectorRows = { 14,15,16,17,18,19,22,23 };
    public readonly record struct HitRect(int X, int Y, int Width, int Height);
    public enum SelectorAction { OpenGroup, Options, ReturnToMain }
    public enum AudioRequestKind { None, StartChapter, RetireSelectionRequest }

    // Group is implicit and constant during one original player invocation.
    // A native host must reset this state on ordinary OpenGroup; no inherited
    // selection from a different player/menu may silently qualify as current.
    public readonly record struct Selection(int Group, int Chapter)
    {
        public static Selection None => new(-1,-1);
        public bool Exists => Group >= 0 && Group < GroupCount &&
            Chapter >= 0 && Chapter < ChapterCount(Group);
    }

    // These are source request fields ONLY, not an implemented audio service.
    // The six stream-id table, branch admission and selected-chapter seek
    // transformation must be separately qualified before a host can play it.
    // RetireSelectionRequest names the ID-reset+406a30(raw) caller request;
    // the callee audio/fade semantics are not independently decoded here.
    public readonly record struct AudioRequest(
        AudioRequestKind Kind, int Group, int Chapter, int RawDuration,
        Selection NextSelection);

    public static int ChapterCount(int group)
    {
        CheckGroup(group);
        int count=0;
        while (count < MaximumChaptersPerGroup && ChapterRows[group,count] != -1) count++;
        return count;
    }

    public static int ChapterAtlasRow(int group,int chapter)
    {
        CheckChapter(group,chapter);
        return ChapterRows[group,chapter];
    }

    public static string GroupArtwork(int group)
    {
        CheckGroup(group);
        // Exact42986a increment + literal VD%02d.tga. Not an audio filename.
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "VD{0:D2}.tga",group+1);
    }

    public static HitRect ChapterBounds(int group,int chapter)
    {
        CheckChapter(group,chapter);
        // Exact registration429ec7..42a012. Seven chapters stay first column;
        // do not compact/reflow them with an unrelated native layout manager.
        return new HitRect(40,88+32*chapter,400,32);
    }

    public static int SelectorAtlasRow(int index)
    {
        CheckSelector(index);
        return SelectorRows[index];
    }

    public static HitRect SelectorBounds(int index)
    {
        CheckSelector(index);
        return index == 7 ? new HitRect(608,592,65,32)
                          : new HitRect(445,312+40*index,390,32);
    }

    public static SelectorAction Action(int index)
    {
        CheckSelector(index);
        return index < GroupCount ? SelectorAction.OpenGroup
             : index == 6 ? SelectorAction.Options : SelectorAction.ReturnToMain;
    }

    public static AudioRequest DecideGroupAudioRequest(int group,int chapter,Selection selected)
    {
        CheckChapter(group,chapter);
        if (selected != Selection.None && (!selected.Exists || selected.Group != group))
            throw new ArgumentException("Player selection belongs to another invocation",nameof(selected));
        // Applies only to original42aba4 group-audio branch. The adapter must
        // prove that branch for the actual Special context. Never replace
        // that prerequisite with an unlock/profile fixture or guessed flag.
        if (selected.Exists && selected.Chapter == chapter)
            return new(AudioRequestKind.RetireSelectionRequest,group,chapter,60,Selection.None);
        return new(AudioRequestKind.StartChapter,group,chapter,
            selected.Exists ? 60 : 0,new(group,chapter));
    }

    private static void CheckGroup(int group)
    {
        if ((uint)group >= GroupCount) throw new ArgumentOutOfRangeException(nameof(group));
    }
    private static void CheckChapter(int group,int chapter)
    {
        CheckGroup(group);
        if (chapter < 0 || chapter >= ChapterCount(group))
            throw new ArgumentOutOfRangeException(nameof(chapter));
    }
    private static void CheckSelector(int index)
    {
        if ((uint)index >= SelectorRows.Length) throw new ArgumentOutOfRangeException(nameof(index));
    }
}
