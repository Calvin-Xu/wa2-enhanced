// SPDX-License-Identifier: MIT
// Original progress APIs return the completion last published by rendering.
// Keep parsing available to layout probes and immediate UI construction; the
// dialogue update path explicitly uses the presentation exchange instead.
public partial class Wa2Label
{
    private ulong presentationRevision;
    private ulong pendingRevision,drawnRevision;
    private int pendingSegment,drawnSegment;
    private TextParseResult pendingPresentation,drawnPresentation;

    private void ResetPresentation()
    {
        presentationRevision++;
        pendingPresentation=null;drawnPresentation=null;
    }
    private void StagePresentation(TextParseResult result)
    {
        pendingRevision=presentationRevision;pendingSegment=Segment;
        pendingPresentation=result;
    }
    private void PublishPresentation()
    {
        if(pendingPresentation==null||pendingRevision!=presentationRevision)return;
        drawnRevision=pendingRevision;drawnSegment=pendingSegment;
        drawnPresentation=pendingPresentation;
    }
    public TextParseResult SubmitProgress(int progress)
    {
        var result=drawnPresentation!=null&&drawnRevision==presentationRevision&&drawnSegment==Segment
            ? drawnPresentation : new TextParseResult();
        Update(progress);
        return result;
    }
}
